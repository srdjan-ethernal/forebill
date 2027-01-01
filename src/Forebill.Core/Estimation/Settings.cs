using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Forebill.Estimation;

/// <summary>Checks of the settings of .NET applications and of the package lists of Node and Python.</summary>
public static partial class Fixes
{
    static string Name(string path) => path.Split('/')[^1];
    public static bool IsSettings(string path) => Regex.IsMatch(Name(path), @"^appsettings(\.[\w-]+)?\.json$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    public static bool IsPackages(string path) => Name(path) is "package.json" || Regex.IsMatch(Name(path), @"^requirements[\w.-]*\.txt$", RegexOptions.CultureInvariant);
    /// <summary>Lists of exact versions. Only their presence counts, so their text is not read.</summary>
    public static bool IsLock(string path) => Name(path) is "package-lock.json" or "npm-shrinkwrap.json" or "yarn.lock" or "pnpm-lock.yaml" or "bun.lock" or "bun.lockb";

    static JsonObject? Json(string text) { try { return JsonNode.Parse(text, null, new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject; } catch (Exception e) when (e is JsonException or ArgumentException) { return null; } }
    static IEnumerable<(string Key, string Value)> Texts(JsonNode? n, string at = "") => n switch
    {
        JsonObject o => o.SelectMany(p => Texts(p.Value, at == "" ? p.Key : $"{at}:{p.Key}")), JsonArray a => a.SelectMany((x, i) => Texts(x, $"{at}:{i}")),
        JsonValue v when v.TryGetValue<string>(out var s) => [(at, s)], _ => [],
    };

    // "LogLevel": { "Default": "Debug" } of .NET, and "MinimumLevel" of Serilog.
    static readonly Regex Chatty = new(@"""(?:LogLevel""\s*:\s*\{[^{}]*?""Default|MinimumLevel""\s*:\s*\{[^{}]*?""Default|MinimumLevel)""\s*:\s*""(Debug|Trace|Verbose)""", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    static readonly Regex Told = new(@"""DetailedErrors""\s*:\s*(true)\b", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    static readonly Regex Near = new(@"(server|data source|host)\s*=\s*(tcp:)?(localhost|127\.0\.0\.1|\.|\(local(db)?\))", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));

    static void Settings(string path, string text, IReadOnlyDictionary<string, string> files, Found put, Func<int, int, string, Edit> at)
    {
        if (Json(text) is not { } json) return;
        string kind = Regex.Match(Name(path), @"^appsettings\.([\w-]+)\.json$", Ro, Limit).Groups[1].Value; bool desk = Regex.IsMatch(kind, "^(dev|local|test|debug|sample|example|template)", Ro, Limit); var all = Texts(json).ToList();
        // Settings for one's own machine may be open and talkative. Only a real key counts there.
        var secrets = desk ? [] : all.Where(s => Hidden([(s.Key.Split(':')[^1], s.Value)]).Count > 0 || !Near.IsMatch(s.Value) && Regex.Match(s.Value, @"(?:^|;)\s*(?:password|pwd|accountkey|sharedaccesskey)\s*=\s*([^;]+)", Ro, Limit) is { Success: true } m && Hidden([("password", m.Groups[1].Value.Trim())]).Count > 0).Select(s => s.Key).Distinct().ToList();
        if (secrets.Count > 0 || RealKey.IsMatch(text)) put("secret-in-code", "Take the secret out of the code", (secrets.Count > 0 ? $"{List(secrets)} {(secrets.Distinct().Count() > 1 ? "stand" : "stands")} in the file as readable text" : "The file contains a text with the shape of a real key") + ", also in the history of the project.", Risk.Check, [], "Keep it in a secret store or an environment variable, for example ConnectionStrings__Default, and replace the old value");
        if (desk) return;
        // A line that starts with // is a comment.
        Group? Live(Regex r) => r.Match(text) is { Success: true } m && !text[(text.LastIndexOf('\n', m.Groups[1].Index) + 1)..m.Groups[1].Index].TrimStart().StartsWith("//") ? m.Groups[1] : null;
        // The general file also counts for production, unless a file for production says something else.
        bool replaced = kind == "" && files.Any(f => f.Key.Equals(path[..^".json".Length] + ".Production.json", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(f.Value, @"""Default""\s*:\s*""(Information|Warning|Error)""|""MinimumLevel""\s*:\s*""", Ro, Limit));
        if (!replaced && Live(Chatty) is { } level) put("debug-logs", "Write fewer log lines in production", $"The level is {level.Value}, so every small step of the program becomes a line. That slows the program down, fills the log and can write private data into it.", Risk.Check, [at(level.Index, level.Index + level.Length, "Information")], null);
        if (Live(Told) is { } errors) put("error-details", "Do not show the inside of the program", "With DetailedErrors a visitor who meets an error sees names of files and parts of the code. Turn it on only in the settings for development.", Risk.Check, [at(errors.Index, errors.Index + errors.Length, "false")], null);
        var blind = all.Where(s => !Near.IsMatch(s.Value) && Regex.IsMatch(s.Value, @"trust\s?server\s?certificate\s*=\s*(true|yes)", Ro, Limit)).Select(s => s.Key).ToList();
        if (blind.Count > 0) put("unchecked-certificate", "Make sure that it is really your database", $"{List(blind)} accepts any certificate. Someone between the program and the database can pretend to be the database and read everything.", Risk.Check, [], "Give the database a certificate that the program trusts, then remove TrustServerCertificate");
    }

    static void Packages(string path, string text, IReadOnlyDictionary<string, string> files, Found put)
    {
        var loose = new List<string>();
        if (Name(path) == "package.json")
        {
            if (Json(text) is not { } json) return;
            var needs = new[] { "dependencies", "devDependencies" }.SelectMany(k => json[k] as JsonObject ?? []).Select(p => (p.Key, Value: p.Value is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "?")).ToList(); if (needs.Count == 0) return;
            loose = [.. needs.Where(n => n.Value is "" or "*" or "x" or "latest" || Regex.IsMatch(n.Value, @"^>=?\s*[\d.]+$", Ro, Limit)).Select(n => n.Key)];
            // A library is tested against many versions, so only programs need the list.
            bool program = json["private"] is JsonValue p && p.TryGetValue<bool>(out var yes) && yes || json["scripts"]?["start"] is not null; string folder = path[..^"package.json".Length];
            if (program && !files.Keys.Any(k => IsLock(k) && k[..^Name(k).Length] is var there && (folder.StartsWith(there) || Regex.IsMatch(there, @"^(\.\./)+$"))))
                put("lock-file", "Keep the exact versions of the packages", "No lock file was found next to package.json or in a folder above it. Two builds of the same code can then get different packages, and one bad release of a package reaches you without a change of yours.", Risk.Check, [], "Run npm install once and commit package-lock.json");
        }
        else if (!Regex.IsMatch(Name(path), "dev|test|doc|lint", Ro, Limit))
            loose = [.. text.Split('\n').Select(l => Regex.Replace(l, @"(^|\s)#.*$", "", RegexOptions.None, Limit).Trim()).Select(l => Regex.Match(l, @"^([A-Za-z0-9][\w.-]*)(\[[^\]]*\])?\s*(>=?\s*[\w.]+)?\s*(;.*)?$", RegexOptions.None, Limit)).Where(m => m.Success).Select(m => m.Groups[1].Value)];
        if (loose.Count > 0) put("loose-version", $"Name the version of {Some(loose.Count, "package", "packages")}", $"{List(loose)} can become any newer version, also one that no longer fits your code.", Risk.Check, [], Name(path) == "package.json" ? "Write the version that you use now, such as ^5.2.0. npm ls shows it" : "Write the version that you use now, such as flask==3.1.2. pip freeze shows it");
    }
}
