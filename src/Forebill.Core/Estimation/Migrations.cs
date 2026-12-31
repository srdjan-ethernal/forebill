using System.Text.RegularExpressions;

namespace Forebill.Estimation;

/// <summary>
/// Checks of database changes that wait in SQL files. A file that has already run must never be changed, so nothing is written here,
/// and without a comparison only the newest file of each folder is read.
/// </summary>
public static partial class Fixes
{
    static readonly Regex MigrationPath = new(@"(^|/)([^/]*migrations?|migrate|flyway|changelogs?)/(.*/)?[^/]+\.sql$|(^|/)V\d[\d._]*__[^/]+\.sql$|\.up\.sql$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    static readonly Regex Backwards = new(@"([._-]down|rollback|undo|revert)[^/]*\.sql$|(^|/)(down|undo|rollback|seeds?)/|(^|/)U\d[\d._]*__", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    /// <summary>A file with changes for a database, such as the ones of Flyway, Prisma, golang-migrate and dbmate.</summary>
    public static bool IsMigration(string path) => MigrationPath.IsMatch(path) && !Backwards.IsMatch(path);

    enum Database { Unknown, Postgres, MySql, SqlServer, Sqlite }
    static readonly (Database Kind, Regex Sign)[] Signs =
    [
        (Database.Postgres, Sign(@"\b(concurrently|bigserial|serial|timestamptz|jsonb|plpgsql|bytea|citext|tsvector|uuid_generate_v4|gen_random_uuid|create extension)\b|::\w+|\$\$")), (Database.MySql, Sign(@"`\w+`|\bengine\s*=|\bauto_increment\b|\bunsigned\b")),
        (Database.SqlServer, Sign(@"\[dbo\]|\bdbo\.|\bnvarchar\b|\bidentity\s*\(|^\s*go\s*$")), (Database.Sqlite, Sign(@"\bautoincrement\b|\bpragma\b")),
    ];
    static Regex Sign(string s) => new(s, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Multiline, TimeSpan.FromSeconds(1));

    /// <summary>The same text with comments, texts and function bodies replaced by spaces, so that words in them do not count.</summary>
    static string Bare(string sql) => Regex.Replace(sql, @"--[^\n]*|/\*.*?\*/|'(?:[^']|'')*'|\$(\w*)\$.*?\$\1\$", m => m.Value[0] == '\'' ? "'" + new string(' ', m.Length - 2) + "'" : new string(' ', m.Length), RegexOptions.Singleline | RegexOptions.CultureInvariant, Limit);

    /// <summary>The order in which migrations run: by the number in front, then by name.</summary>
    static (string Folder, string Order) Turn(string path)
    {
        var parts = path.Split('/'); int at = Array.FindLastIndex(parts, parts.Length - 2, p => Regex.IsMatch(p, "migrat|flyway|changelog", Ro, Limit)); if (at < 0) at = parts.Length - 2;
        return (string.Join('/', parts.Take(at + 1)), Regex.Replace(string.Join('/', parts.Skip(at + 1)), @"\d+", m => m.Value.PadLeft(20, '0'), RegexOptions.None, Limit));
    }

    static void Migrations(IReadOnlyDictionary<string, string> files, bool whole, Action<string, string, string, string, Risk, List<Edit>, string?> tell)
    {
        var mine = files.Where(f => IsMigration(f.Key) && !Skipped(f.Key)).ToList(); if (mine.Count == 0) return;
        foreach (var folder in mine.GroupBy(f => Turn(f.Key).Folder).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var bare = new Dictionary<string, string>(); foreach (var f in folder) try { bare[f.Key] = Bare(f.Value); } catch (RegexMatchTimeoutException) { }
            var votes = Signs.Select(s => (s.Kind, Count: folder.Count(f => s.Sign.IsMatch(f.Value)))).OrderByDescending(v => v.Count).ToList(); var kind = votes[0].Count > 0 && votes[0].Count > votes[1].Count ? votes[0].Kind : Database.Unknown;
            var order = bare.OrderBy(f => Turn(f.Key).Order, StringComparer.Ordinal).ToList();
            foreach (var (path, sql) in whole ? order : order.TakeLast(1)) try { Migration(path, files[path], sql, kind, tell); } catch (RegexMatchTimeoutException) { }
        }
    }

    static void Migration(string path, string text, string sql, Database kind, Action<string, string, string, string, Risk, List<Edit>, string?> tell)
    {
        void Put(string check, string title, string why, Risk risk, string manual) => tell(path, check, title, why, risk, [], manual);
        static string Clean(string name) => name.Trim('"', '`', '[', ']').Split('.')[^1].Trim('"', '`', '[', ']').ToLowerInvariant();
        static string List(IEnumerable<string> names) { var l = names.Distinct().ToList(); return string.Join(", ", l.Take(4)) + (l.Count > 4 ? $" and {l.Count - 4} more" : ""); }
        const string name = @"((?:[""`\[]?\w+[""`\]]?\.)?[""`\[]?\w+[""`\]]?)";
        var steps = (kind == Database.SqlServer ? Regex.Replace(sql, @"^\s*go\s*$", ";", Ro | RegexOptions.Multiline, Limit) : sql).Split(';').Select(s => Regex.Replace(s, @"\s+", " ", RegexOptions.None, Limit).Trim()).Where(s => s != "").ToList();
        List<string> Of(string pattern, Func<string, bool>? also = null) => [.. steps.Select(s => (s, m: Regex.Match(s, pattern, Ro, Limit))).Where(x => x.m.Success && (also is null || also(x.s))).Select(x => Clean(x.m.Groups[1].Value))];
        // A table that this file makes is empty, so nobody waits for it and nothing in it can be lost.
        var made = Of($@"^create (?:(?:global |local )?temp(?:orary)? |unlogged )?table (?:if not exists )?{name}").ToHashSet(); made.UnionWith(Of($@"\binto (#\w+)"));
        // A copy that takes the place of the old table is how SQLite and Prisma change a table.
        made.UnionWith(Of($@"^alter table (?:only )?{name} rename to", s => Regex.Match(s, $@"rename to {name}", Ro, Limit) is { Success: true } m && steps.Any(o => Regex.IsMatch(o, $@"^drop table (if exists )?[""`\[]?{Regex.Escape(Clean(m.Groups[1].Value))}\b", Ro, Limit))));
        var swapped = steps.Select(s => Regex.Match(s, $@"^alter table (?:only )?{name} rename to {name}", Ro, Limit)).Where(m => m.Success && made.Contains(Clean(m.Groups[1].Value))).Select(m => Clean(m.Groups[2].Value)).ToHashSet();
        bool Old(string t) => !made.Contains(t) && !swapped.Contains(t);
        List<string> Change(string pattern) => [.. Of($@"^alter table (?:if exists )?(?:only )?{name}", s => Regex.IsMatch(s, pattern, Ro, Limit)).Where(Old)];

        var gone = Of($@"^drop table (?:if exists )?{name}").Where(Old).Concat(Of($@"^truncate (?:table )?(?:only )?{name}").Where(Old)).ToList(); var column = Change(@"\bdrop (column\b|(?!constraint|index|primary|foreign|default|not null|check|key|partition|trigger|expression|identity)[""`\[]?\w+[""`\]]?\s*(,|$|cascade))");
        if (gone.Count + column.Count > 0) Put("data-loss", "Make sure that this data may go", $"{(gone.Count > 0 ? $"All of {List(gone)} is deleted. " : "")}{(column.Count > 0 ? $"A column of {List(column)} is deleted. " : "")}Going back to the old version of the program does not bring it back, and the old version fails while the release runs.", Risk.Decide, "Release the program that no longer uses it first. Delete the data in a later release, after a backup that you have tried");

        var whole = Of($@"^delete from (?:only )?{name}", s => !Regex.IsMatch(s, @"\b(where|using|join|limit)\b", Ro, Limit)).Where(Old).ToList(); var every = Of($@"^update (?:only )?{name}(?: (?:as )?\w+)? set\b", s => !Regex.IsMatch(s, @"\b(where|from|join|limit)\b", Ro, Limit)).Where(Old).ToList();
        if (whole.Count + every.Count > 0) Put("whole-table", "Limit the change to the rows that need it", $"There is no WHERE, so every row of {List(whole.Concat(every))} is {(every.Count == 0 ? "deleted" : whole.Count == 0 ? "changed" : "deleted or changed")}. On a large table the rows stay locked until it ends, and the site waits.", Risk.Decide, every.Count == 0 ? "Add WHERE, or say in a comment that the table is meant to be empty" : "Add WHERE, and change a large table in parts of a few thousand rows");

        if (kind != Database.MySql && kind != Database.Sqlite)
        {
            var need = Change(@"\badd (column )?(if not exists )?(?!constraint|primary|foreign|unique|check|index|key)\S+ (?:(?!, add |, alter |, drop ).)*\bnot null\b(?!(?:(?!, add ).)*\b(default|generated|identity|serial)\b)").Where(t => !steps.Any(s => Regex.IsMatch(s, $@"^alter table .*\b{Regex.Escape(t)}\b.*\b(default|generated|identity|(big)?serial)\b.*not null", Ro, Limit))).ToList();
            if (need.Count > 0) Put("required-column", "Give the new column a value for old rows", $"{List(need)} gets a column that may not be empty, without a default. If the table has rows, the change fails and the release stops halfway.", Risk.Check, "Add a DEFAULT, or add the column as optional, fill it, and then make it required");
        }
        var other = Change(@"\brename (column |to )").Concat(kind == Database.SqlServer ? Of(@"^(?:exec(?:ute)? )?(sp_rename)\b") : []).Concat(kind == Database.MySql ? Change(@"\bchange (column )?[`]?(\w+)[`]? [`]?(?!\2\b)\w+") : []).ToList();
        if (other.Count > 0) Put("rename-in-use", "Rename in two steps", $"The program that runs now asks for the old name of {(other.All(o => o == "sp_rename") ? "this table or column" : $"something in {List(other)}")}. Between this change and the end of the release its requests fail.", Risk.Check, "Add the new name next to the old one, release the program that uses it, and remove the old name later");

        if (kind == Database.Postgres)
        {
            var index = Of($@"^create (?:unique )?index (?!concurrently).*?\bon (?:only )?{name}").Where(Old).ToList(); var check = Change(@"\badd (constraint \S+ )?(foreign key|check)\b(?!.*\bnot valid\b)"); var type = Change(@"\balter (column )?\S+ (set data )?type\b"); var must = Change(@"\bset not null\b"); var list = new List<string>();
            if (index.Count > 0) list.Add($"The new index stops every write to {List(index)} until it is ready."); if (type.Count > 0) list.Add($"A new column type usually writes all of {List(type)} again, and nobody can read or write it meanwhile.");
            if (check.Count > 0) list.Add($"The new rule reads all of {List(check)} while writes wait."); if (must.Count > 0) list.Add($"NOT NULL reads all of {List(must)} while everyone waits.");
            var how = new List<string>(); if (index.Count > 0) how.Add("Use CREATE INDEX CONCURRENTLY in a file of its own, outside a transaction"); if (check.Count > 0) how.Add("Add the rule with NOT VALID, and run VALIDATE CONSTRAINT afterwards"); if (type.Count > 0) how.Add("Add a new column, copy the data in parts, and switch over"); if (must.Count > 0) how.Add("Add CHECK (... IS NOT NULL) NOT VALID, validate it, and then set NOT NULL");
            if (list.Count > 0) Put("table-lock", "Change the table without stopping the site", string.Join(" ", list) + " On a small table this takes a moment, on a large one minutes.", Risk.Check, string.Join(". ", how));
        }
        else if (kind == Database.MySql && Change(@"\b(modify|change) (column )?") is { Count: > 0 } heavy) Put("table-lock", "Change the table without stopping the site", $"MySQL usually copies all of {List(heavy)} for a new column type, and writes wait until it ends. On a small table this takes a moment, on a large one minutes.", Risk.Check, "Add ALGORITHM=INPLACE, LOCK=NONE so that it stops at once if it would block, or use gh-ost or pt-online-schema-change");

        // The text inside quotes is blank in the bare version, so the places come from there and the words from the file.
        bool secret = Regex.Matches(sql, @"\b(password|identified by)\s*=?\s*'( *)'", Ro, Limit).Any(m => m.Groups[2] is { Length: >= 4 } g && text.Substring(g.Index, g.Length) is var v && !v.Contains('$') && !v.Contains("{{") && !v.StartsWith(':'));
        if (secret || RealKey.IsMatch(text)) Put("secret-in-code", "Take the secret out of the code", secret ? "The password of a database user stands in the file as readable text, also in the history of the project." : "The file contains a text with the shape of a real key, also in the history of the project.", Risk.Check, "Create the user outside the migrations, or pass the password in as a variable, and replace the old value");
    }
}
