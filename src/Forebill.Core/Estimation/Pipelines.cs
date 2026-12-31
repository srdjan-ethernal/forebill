using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Forebill.Estimation;

/// <summary>Checks of pipelines for GitHub, GitLab and Azure DevOps. They read the text and never run it.</summary>
public static partial class Fixes
{
    static bool IsYaml(string path) => path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase);
    static bool IsGitHub(string path) => path.Contains(".github/workflows/") && IsYaml(path);
    static bool IsGitLab(string path) => IsYaml(path) && path.Split('/')[^1].StartsWith(".gitlab-ci.");
    static bool IsAzure(string path) => IsYaml(path) && (path.Contains(".azure-pipelines/") || path.Split('/')[^1].StartsWith("azure-pipelines"));
    /// <summary>A pipeline of GitHub, GitLab or Azure DevOps.</summary>
    public static bool IsPipeline(string path) => IsGitHub(path) || IsGitLab(path) || IsAzure(path);

    static readonly Regex SecretName = new("(password|passwd|secret|token|api_?key|private_?key|access_?key)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    // The shapes of real keys. The example key of the AWS documentation is not one.
    static readonly Regex RealKey = new(@"\b(?!AKIAIOSFODNN7EXAMPLE)AKIA[A-Z0-9]{16}\b|\bgh[pousr]_[A-Za-z0-9]{36,}\b|\bglpat-[\w-]{20,}|\bxox[abp]-[\w-]{20,}|-----BEGIN [A-Z ]*PRIVATE KEY-----", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    static readonly Regex Install = new(@"\b(npm (ci|install)|yarn install|pnpm (i|install)|pip3? install|mvn |gradlew? |dotnet restore|bundle install|composer install)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
    // What a stranger can write into an issue or a pull request.
    static readonly Regex Outside = new(@"\$\{\{[^}]*\bgithub\.(head_ref|event\.(issue|pull_request|discussion)\.(title|body)|event\.pull_request\.head\.(ref|label)|event\.(comment|review|review_comment)\.body|event\.(head_commit|commits)[^}]*\.(message|name|email))", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    static IEnumerable<(string Key, YamlNode Value)> Entries(YamlNode? n) => n is YamlMappingNode m ? m.Children.Where(c => c.Key is YamlScalarNode).Select(c => (((YamlScalarNode)c.Key).Value ?? "", c.Value)) : [];
    static IEnumerable<YamlNode> Nodes(YamlNode n) => n switch { YamlMappingNode m => m.Children.SelectMany(c => Nodes(c.Value)).Prepend(n), YamlSequenceNode s => s.Children.SelectMany(Nodes).Prepend(n), _ => [n] };

    static void Flow(string path, string text, Found put)
    {
        var y = new YamlStream(); try { y.Load(new StringReader(text)); } catch (Exception e) when (e is YamlException or ArgumentException) { return; }
        var root = y.Documents.Select(d => d.RootNode).OfType<YamlMappingNode>().LastOrDefault(); if (root is null) return;
        // Aliases can make a small file expand without end.
        int count = 0; foreach (var _ in Nodes(root)) if (++count > 100_000) return;
        if (IsGitHub(path)) GitHub(); else if (IsGitLab(path)) GitLab(); else Azure();
        return;

        void Secrets(IEnumerable<(string Key, string Value)> set)
        {
            var told = set.Where(s => SecretName.IsMatch(s.Key) && s.Value.Length >= 8 && !s.Value.Contains('$') && s.Value[0] is not ('/' or '<') && !Regex.IsMatch(s.Value, "^(postgres|password|passw0rd|changeme|example|dummy|fake|test|placeholder|not-?a)", Ro, Limit)).Select(s => s.Key).Distinct().ToList();
            if (told.Count == 0 && !RealKey.IsMatch(text)) return;
            put("secret-in-code", "Take the secret out of the code", (told.Count > 0 ? $"{string.Join(", ", told)} stands in the pipeline as readable text" : "The pipeline contains a text with the shape of a real key") + ", also in the history of the project.", Risk.Check, [], $"Keep it in the {(IsGitHub(path) ? "secrets of the repository" : IsGitLab(path) ? "masked CI/CD variables" : "secret variables or a key vault")}, and replace the old value");
        }
        static string Value(YamlNode v) => v is YamlScalarNode s ? s.Value ?? "" : Str(v, "value");
        void Moving(IEnumerable<string> images)
        {
            var list = images.Where(i => i != "" && !i.Contains('$') && !i.Contains('@') && i.Split('/')[^1] is var t && (!t.Contains(':') || t.EndsWith(":latest"))).Distinct().ToList();
            if (list.Count > 0) put("pipeline-image", "Name the version of the build image", $"{string.Join(", ", list.Take(4))} can be a different image tomorrow, so a build that worked can fail without a change in your code.", Risk.Check, [], "Write a version after the name, such as node:24");
        }

        void GitHub()
        {
            var jobs = Entries(Node(root, "jobs")).ToList(); if (jobs.Count == 0) return;
            var steps = jobs.SelectMany(j => Items(j.Value, "steps")).ToList(); var uses = steps.Select(s => Str(s, "uses")).Concat(jobs.Select(j => Str(j.Value, "uses"))).Where(u => u != "" && !u.StartsWith("./") && !u.StartsWith("docker://")).Distinct().ToList();
            var on = Node(root, "on"); var events = on switch { YamlScalarNode s => [s.Value ?? ""], YamlSequenceNode s => s.Children.OfType<YamlScalarNode>().Select(x => x.Value ?? "").ToHashSet(), _ => Entries(on).Select(e => e.Key).ToHashSet() };

            var all = jobs.Where(j => Str(j.Value, "permissions") == "write-all").Select(j => j.Key).ToList(); if (Str(root, "permissions") == "write-all") all = ["every job"];
            if (all.Count > 0) put("pipeline-rights", "Give the pipeline fewer rights", $"The key of {string.Join(", ", all)} may change everything in the repository. One bad package could use it.", Risk.Check, [], "Replace write-all with the rights that are needed, such as contents: read");
            else if (Node(root, "permissions") is null && jobs.Any(j => Node(j.Value, "permissions") is null))
            {
                // Actions take the key of the run by themselves, so only a workflow with well known ones is changed.
                bool reads = uses.All(u => Regex.IsMatch(u, @"^actions/(checkout|setup-[\w-]+|cache|upload-artifact|download-artifact)@", Ro, Limit)) && jobs.All(j => Str(j.Value, "uses") == "") && !steps.Any(s => Str(s, "uses").StartsWith("./")) && !Regex.IsMatch(text, @"GITHUB_TOKEN|github\.token|\bgit push\b|\bgh \w|ghcr\.io", Ro, Limit);
                put("pipeline-rights", "Give the pipeline fewer rights", "The workflow does not say what its key may do, so the setting of the repository decides, and that can be everything." + (reads ? " This one only reads the code." : ""), Risk.Check, reads ? [Before("jobs", "permissions:\n  contents: read\n")] : [], reads ? null : "Add permissions with contents: read, and give more only to the jobs that need it");
            }
            var loose = uses.Where(u => u.Split('/')[0].ToLowerInvariant() is not ("actions" or "github") && !Regex.IsMatch(u, "@[0-9a-f]{40}$", Ro, Limit)).ToList();
            if (loose.Count > 0) put("action-version", $"Pin {Some(loose.Count, "action", "actions")} of others", $"{string.Join(", ", loose.Take(4))}{(loose.Count > 4 ? " and more" : "")}. The owner, or someone who took over the account, can change what stands behind this name, and it runs with your keys.", Risk.Check, [], "Write the full commit after the @ and the version in a comment. Dependabot keeps both current");

            if (events.Contains("pull_request") && !events.Contains("workflow_call") && Node(root, "concurrency") is null && jobs.All(j => Node(j.Value, "concurrency") is null))
                put("old-runs", "Stop runs that nobody waits for", "Each new commit in a pull request starts a run, and the old ones go on. This stops them. Other runs, such as releases, are not touched.", Risk.Check, [Before("jobs", "concurrency:\n  group: ${{ github.workflow }}-${{ github.event.pull_request.number || github.run_id }}\n  cancel-in-progress: true\n")], null);

            var open = steps.Any(s => Outside.IsMatch(Str(s, "run")) || Str(s, "uses").StartsWith("actions/github-script@") && Outside.IsMatch(Str(s, "with.script")));
            bool stranger = events.Contains("pull_request_target") && steps.Any(s => Str(s, "uses").StartsWith("actions/checkout@") && Regex.IsMatch(Str(s, "with.ref"), @"head\.(sha|ref)|head_ref|refs/pull", Ro, Limit));
            if (open) put("pipeline-input", "Do not run text from strangers", "A title, a comment or a branch name is put into a script. Anyone who can open a pull request or an issue can write commands there.", Risk.Check, [], "Put the value into env, and use it in the script as \"$NAME\"");
            else if (stranger) put("pipeline-input", "Do not run code from strangers with your keys", "pull_request_target has your secrets, and this workflow checks out the code of the pull request.", Risk.Decide, [], "Use pull_request, or split the work: build without secrets, and publish in a second workflow");

            Secrets(new[] { root }.Concat(jobs.Select(j => j.Value)).Concat(steps).SelectMany(n => Entries(Node(n, "env"))).Select(e => (e.Key, Value(e.Value))));
            Moving(jobs.Select(j => Node(j.Value, "container") is { } c ? c is YamlScalarNode s ? s.Value ?? "" : Str(c, "image") : ""));
        }

        void GitLab()
        {
            var jobs = Entries(root).Where(e => e.Value is YamlMappingNode m && (Node(m, "script") is not null || Node(m, "extends") is not null)).ToList(); if (jobs.Count == 0) return;
            string Image(YamlNode n) => Node(n, "image") is YamlScalarNode s ? s.Value ?? "" : Str(n, "image.name");
            Moving(jobs.Select(j => Image(j.Value)).Prepend(Image(root)).Append(Node(root, "default") is { } d ? Image(d) : ""));
            Secrets(new[] { root }.Concat(jobs.Select(j => j.Value)).SelectMany(n => Entries(Node(n, "variables"))).Select(e => (e.Key, Value(e.Value))));
            bool Said(string key) => Nodes(root).Any(n => Node(n, key) is not null); bool shared = Said("include");
            if (!shared && !Said("cache") && Install.IsMatch(text)) put("job-cache", "Keep downloaded packages between runs", "Every run downloads the same packages again.", Risk.Check, [], "Add cache with the folder of the packages, and the lock file as key");
            if (!shared && !Said("interruptible") && !Said("auto_cancel")) put("old-runs", "Stop runs that nobody waits for", "Each new commit starts a run, and the old ones go on. GitLab stops them only when a job says that it may be stopped.", Risk.Check, [], "Add interruptible: true to the jobs that build and test, not to those that publish");
        }

        void Azure()
        {
            var steps = Nodes(root).OfType<YamlMappingNode>().Where(n => new[] { "task", "script", "bash", "pwsh", "powershell", "checkout" }.Any(k => Node(n, k) is not null)).ToList(); if (steps.Count == 0) return;
            Secrets(Nodes(root).Where(n => Node(n, "variables") is not null).SelectMany(n => Node(n, "variables") is YamlSequenceNode s ? s.Children.Select(v => (Str(v, "name"), Str(v, "value"))) : Entries(Node(n, "variables")).Select(e => (e.Key, Value(e.Value)))));
            if (steps.Any(s => Str(s, "persistCredentials") == "true")) put("pipeline-rights", "Do not leave the key of the code on the machine", "persistCredentials keeps the key for the repository where every later step can read it.", Risk.Check, [], "Remove persistCredentials, or keep it only in a job that has to push");
            Moving(Nodes(root).Where(n => Node(n, "container") is not null).Select(n => Node(n, "container") is YamlScalarNode s ? s.Value ?? "" : Str(n, "container.image")).Where(i => i.Contains('/') || i.Contains(':')));
            if (!steps.Any(s => Str(s, "task").StartsWith("Cache@")) && Node(root, "extends") is null && !steps.Any(s => Node(s, "template") is not null) && Install.IsMatch(text)) put("job-cache", "Keep downloaded packages between runs", "Every run downloads the same packages again.", Risk.Check, [], "Add the task Cache@2 before the packages are installed");
        }

        Edit Before(string key, string block)
        {
            var k = root.Children.Keys.OfType<YamlScalarNode>().First(c => c.Value == key); int at = (int)k.Start.Index; string nl = text.Contains("\r\n") ? "\r\n" : "\n";
            return new(path, (int)k.Start.Line, at, at, "", (block + "\n").ReplaceLineEndings(nl));
        }
    }
}
