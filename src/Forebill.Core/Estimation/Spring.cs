using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Forebill.Estimation;

/// <summary>Checks of the settings of Java applications that use Spring Boot, in .properties and in YAML.</summary>
public static partial class Fixes
{
    static readonly Regex SpringName = new(@"^application(-[\w-]+)?\.(properties|ya?ml)$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    // Build folders hold copies of the same files.
    public static bool IsSpring(string path) => SpringName.IsMatch(Name(path)) && !Regex.IsMatch("/" + path, "/(target|build|out)/", RegexOptions.CultureInvariant);

    /// <summary>One setting with the place of its value, quotes included.</summary>
    sealed record SpringValue(string Key, string Value, int Start, int End);

    static List<List<SpringValue>> Spring(string path, string text)
    {
        if (path.EndsWith(".properties"))
        {
            // "#---" divides one file into parts for different profiles.
            var parts = new List<List<SpringValue>> { new() }; int at = 0;
            foreach (var line in text.Split('\n'))
            {
                if (Regex.IsMatch(line, @"^[#!]---\s*$")) parts.Add([]);
                else if (Regex.Match(line, @"^\s*([^\s#!=:][^\s=:]*)\s*[=:]\s*(.*?)\s*$", RegexOptions.None, Limit) is { Success: true } m && !m.Groups[2].Value.EndsWith('\\')) parts[^1].Add(new(m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Value, at + m.Groups[2].Index, at + m.Groups[2].Index + m.Groups[2].Length));
                at += line.Length + 1;
            }
            return parts;
        }
        var y = new YamlStream(); try { y.Load(new StringReader(text)); } catch (Exception e) when (e is YamlException or ArgumentException) { return []; }
        int nodes = 0; return [.. y.Documents.Select(d => Walk(d.RootNode, "").ToList())];
        IEnumerable<SpringValue> Walk(YamlNode n, string key)
        {
            // Aliases can make a small file expand without end.
            if (++nodes > 20_000) yield break;
            if (n is YamlScalarNode s) yield return new(key.ToLowerInvariant(), s.Value ?? "", (int)s.Start.Index, (int)s.End.Index);
            else foreach (var (k, v) in Entries(n)) foreach (var x in Walk(v, key == "" ? k : $"{key}.{k}")) yield return x;
        }
    }

    static void Spring(string path, string text, IReadOnlyDictionary<string, string> files, Found put, Func<int, int, string, Edit> at)
    {
        static bool Desk(string profile) => Regex.IsMatch(profile, @"(^|[\s,-])(dev|local|test|it\b|debug|sample|example|h2)", Ro, Limit);
        bool own = Desk(Regex.Match(Name(path), @"^application-([\w-]+)\.").Groups[1].Value) || ("/" + path).Contains("/src/test/"); var parts = Spring(path, text);
        var all = own ? [] : parts.Where(p => !p.Any(s => s.Key is "spring.config.activate.on-profile" or "spring.profiles" && Desk(s.Value))).SelectMany(p => p).ToList();
        var secrets = Hidden(all.Select(s => (s.Key.Replace('-', '_'), s.Value)));
        if (secrets.Count > 0 || RealKey.IsMatch(text)) put("secret-in-code", "Take the secret out of the code", (secrets.Count > 0 ? $"{List(secrets.Select(s => s.Replace('_', '-')))} {(secrets.Distinct().Count() > 1 ? "stand" : "stands")} in the file as readable text" : "The file contains a text with the shape of a real key") + ", also in the history of the project.", Risk.Check, [], "Read it from the environment, such as ${DB_PASSWORD}, and replace the old value");
        List<Edit> Turn(IEnumerable<SpringValue> which, string to) => [.. which.Select(s => at(s.Start, s.End, to))];

        var loud = all.Where(s => s.Key == "logging.level.root" && Regex.IsMatch(s.Value, "^(debug|trace)$", Ro, Limit)).ToList(); var sql = all.Where(s => s.Key == "spring.jpa.show-sql" && s.Value == "true").ToList();
        if (loud.Count + sql.Count > 0) put("debug-logs", "Write fewer log lines in production", (loud.Count > 0 ? $"The level is {loud[0].Value.ToUpperInvariant()}, so every small step of the program becomes a line." : "Every question to the database becomes a line.") + " That slows the program down, fills the log and can write private data into it.", Risk.Check, [.. Turn(loud, "INFO"), .. Turn(sql, "false")], null);
        var trace = all.Where(s => s.Key is "server.error.include-stacktrace" or "spring.web.error.include-stacktrace" && s.Value == "always").ToList();
        if (trace.Count > 0) put("error-details", "Do not show the inside of the program", "A visitor who meets an error sees names of files and parts of the code.", Risk.Check, Turn(trace, "never"), null);
        var wide = all.Where(s => s.Key == "management.endpoints.web.exposure.include" && s.Value.Trim() == "*").ToList();
        if (wide.Count > 0) put("open-management", "Close the pages for managing the program", "All management pages of Spring answer over the web. One of them gives out a copy of the memory, with passwords and data of customers in it. Add the pages that your monitoring reads, such as prometheus.", Risk.Check, Turn(wide, "health,info"), null);
        // A database in memory is empty after each start anyway.
        var makes = all.Where(s => s.Key is "spring.jpa.hibernate.ddl-auto" or "spring.jpa.properties.hibernate.hbm2ddl.auto" && s.Value is "update" or "create" or "create-drop").ToList();
        if (makes.Count > 0 && !all.Any(s => s.Key == "spring.datasource.url" && s.Value.Contains(":mem:")))
        {
            bool wipes = makes.Any(m => m.Value != "update"), steps = files.Keys.Any(IsMigration);
            put("auto-schema", "Do not let the program change the tables", (wipes ? "Each start deletes the tables and makes them again, with all data in them." : "Each start changes the tables without anyone reading the change first, and there is no way back.") + (steps ? " The project already has migrations. With validate the program only checks that the tables fit." : ""), Risk.Check, steps ? Turn(makes, "validate") : [], steps ? null : "Write the changes of tables as migrations, for example with Flyway, and set ddl-auto to validate");
        }
    }
}
