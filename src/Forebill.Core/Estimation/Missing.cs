using System.Text.RegularExpressions;

namespace Forebill.Estimation;

/// <summary>Files that a project should have. Forebill can write them, but never over a file that is there.</summary>
public static partial class Fixes
{
    /// <summary>Settings of the programs that keep packages up to date. Only their presence counts.</summary>
    public static bool IsUpdater(string path) => path is ".github/dependabot.yml" or ".github/dependabot.yaml" or "renovate.json" or "renovate.json5" or ".github/renovate.json" or ".github/renovate.json5" or ".renovaterc" or ".renovaterc.json";
    /// <summary>Files whose text is not read.</summary>
    public static bool IsMarker(string path) => IsLock(path) || IsUpdater(path);

    /// <summary>A whole new file, with the line endings of a file that is there.</summary>
    static Edit New(string path, string text, string like) => new(path, 1, 0, 0, "", like.Contains("\r\n") ? text.ReplaceLineEndings("\r\n") : text);

    /// <summary>The list of what stays out of an image, and where Docker looks for it.</summary>
    static Edit Ignore(string path, string text, IReadOnlyDictionary<string, string> files)
    {
        // Next to a Dockerfile in a deeper folder, the folder that is copied is not known. A list with the name of the Dockerfile counts for any folder.
        string folder = path[..^Name(path).Length], place = path == "Dockerfile" ? ".dockerignore" : path + ".dockerignore";
        var out_ = new List<string> { "**/.git", "**/.env", "**/.env.local", "**/*.pem", "**/*.key" }; bool Copied(string name) => Regex.IsMatch(text, $@"^\s*(COPY|ADD)\s+(?!--from).*\b{Regex.Escape(name)}\b", Ro | RegexOptions.Multiline, Limit);
        if (Regex.IsMatch(text, @"\b(node|npm|yarn|pnpm)\b", Ro, Limit)) out_.Add("**/node_modules"); if (Regex.IsMatch(text, @"\bdotnet\b", Ro, Limit)) out_.AddRange(["**/bin", "**/obj"]); if (Regex.IsMatch(text, @"\bpython|\bpip3?\b", Ro, Limit)) out_.AddRange(["**/__pycache__", "**/.venv"]);
        return New(place, "# These files stay out of the image.\n" + string.Concat(out_.Where(o => !Copied(o.TrimStart('*', '/', '.'))).Select(o => o + "\n")), text);
    }

    static readonly Regex Written = new(@"^[ \t]*""?([\w-]+)""?[ \t]*[=:][ \t]*""([^""\r\n]*)""", RegexOptions.CultureInvariant | RegexOptions.Multiline, TimeSpan.FromSeconds(1));
    static readonly Regex Variable = new(@"^variable[ \t]+""([^""]+)""[ \t]*\{(?:[^{}]*\n)?[ \t]*default[ \t]*=[ \t]*""([^""\r\n]*)""", RegexOptions.CultureInvariant | RegexOptions.Multiline, TimeSpan.FromSeconds(1));
    /// <summary>Passwords and keys in Terraform. A name of a secret, such as an ARN or a path, is not the secret.</summary>
    static void Secrets(IReadOnlyDictionary<string, string> files, Action<string, string, string, string, Risk, List<Edit>, string?> tell)
    {
        foreach (var (path, text) in files.Where(f => !Skipped(f.Key) && (f.Key.EndsWith(".tf") || f.Key.EndsWith(".tofu") || f.Key.EndsWith(".tfvars"))).OrderBy(f => f.Key, StringComparer.Ordinal))
            try
            {
                var names = Hidden(Written.Matches(text).Concat(Variable.Matches(text)).Select(m => (m.Groups[1].Value.Replace('-', '_'), m.Groups[2].Value)).Where(s => !Regex.IsMatch(s.Value, @"^(arn:|projects/|https?:|[\w.-]+/)|\s", RegexOptions.None, Limit)));
                if (names.Count > 0 || RealKey.IsMatch(text)) tell(path, "secret-in-code", "Take the secret out of the code", (names.Count > 0 ? $"{List(names)} {(names.Distinct().Count() > 1 ? "stand" : "stands")} in the file as readable text" : "The file contains a text with the shape of a real key") + ", also in the history of the project and in the state of Terraform.", Risk.Check, [], "Let the cloud make and keep the password, or read it from a secret store, and replace the old value");
            }
            catch (RegexMatchTimeoutException) { }
    }

    static void Updates(IReadOnlyDictionary<string, string> files, Action<string, string, string, string, Risk, List<Edit>, string?> tell)
    {
        // GitHub reads this file only at the top of a repository, and that is where the workflows are.
        if (!files.Keys.Any(k => k.StartsWith(".github/workflows/")) || files.Keys.Any(IsUpdater)) return;
        static string Folder(string p) => p.Contains('/') ? "/" + p[..p.LastIndexOf('/')] : "/";
        var own = files.Keys.Where(k => !Skipped(k)).ToList(); var list = new List<(string Kind, string Folder)> { ("github-actions", "/") };
        var locks = own.Where(k => IsLock(k)).Select(Folder).Distinct().ToList(); bool Under(string f) => locks.Any(l => l == "/" || f == l || f.StartsWith(l + "/"));
        list.AddRange(locks.Select(l => ("npm", l))); list.AddRange(own.Where(k => Name(k) == "package.json").Select(Folder).Where(f => !Under(f)).Select(f => ("npm", f)));
        list.AddRange(own.Where(k => Name(k).StartsWith("requirements") && IsPackages(k)).Select(k => ("pip", Folder(k)))); list.AddRange(own.Where(IsDockerfile).Select(k => ("docker", Folder(k)))); list.AddRange(own.Where(k => k.EndsWith(".tf")).Select(k => ("terraform", Folder(k))));
        var kinds = list.Distinct().Where(l => !l.Folder.Contains('"') && !l.Folder.Contains('\\')).GroupBy(l => l.Kind).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
        string text = "version: 2\nupdates:\n" + string.Concat(kinds.Select(g => $"  - package-ecosystem: \"{g.Key}\"\n    directories:\n{string.Concat(g.Select(l => l.Folder).Order(StringComparer.Ordinal).Select(f => $"      - \"{f}\"\n"))}    schedule:\n      interval: \"weekly\"\n    groups:\n      {g.Key}:\n        patterns: [\"*\"]\n"));
        tell(".github/dependabot.yml", "package-updates", "Get updates of packages by themselves", $"Nothing in the project says when a package has a known hole. GitHub can look once a week and open one pull request for each kind: {List(kinds.Select(g => g.Key))}. If you already use another service for this, keep it.", Risk.Check, [New(".github/dependabot.yml", text, files.First(f => f.Key.StartsWith(".github/workflows/")).Value)], null);
    }
}
