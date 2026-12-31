using Forebill.Hcl;

namespace Forebill.Loading;

/// <summary>Finds out what kind of infrastructure code the files are, and reads all of it into one project.</summary>
public static class Source
{
    static readonly string[] Wanted = [".tf", ".tofu", ".tfvars", ".hcl", ".json", ".yaml", ".yml", ".template", ".tfstate"];
    /// <summary>Files worth reading from disk, by their path in the project.</summary>
    public static bool Wants(string name) => (Wanted.Any(w => name.EndsWith(w, StringComparison.OrdinalIgnoreCase)) || Estimation.Fixes.IsText(name) || name.EndsWith(".dockerignore")) && !name.EndsWith("package-lock.json") && !name.EndsWith(".terraform.lock.hcl");

    public static bool IsCode(string text, string name) => name.EndsWith(".tf") || name.EndsWith(".tofu") || name.EndsWith("terragrunt.hcl") || name.EndsWith(".tfstate")
        || name.EndsWith(".json") && (PlanLoader.LooksLikePlan(text) || text.Contains("\"AWS::") || text.Contains("deploymentTemplate", StringComparison.OrdinalIgnoreCase) || text.Contains("\"urn:pulumi:") || text.Contains("\"apiVersion\"") && text.Contains("\"kind\""))
        || (name.EndsWith(".yaml") || name.EndsWith(".yml") || name.EndsWith(".template")) && (text.Contains("AWS::") || text.Contains("apiVersion:") && text.Contains("kind:"));

    public static Project Load(IReadOnlyDictionary<string, string> files, string defaultRegion = "us-east-1", IEnumerable<string>? varFiles = null)
    {
        bool tf = files.Keys.Any(k => !k.Contains('/') && (k.EndsWith(".tf") || k.EndsWith(".tofu") || k == "terragrunt.hcl"));
        var project = tf ? TerraformLoader.Load(files, defaultRegion, varFiles) : new Project();
        // Without Terraform the files of the whole folder count. Next to Terraform only plan files are left out.
        var pods = new List<(object?, string)>();
        void Say(Severity s, string m, string file) => project.Diagnostics.Add(new(s, m, file, 1));
        foreach (var (name, text) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (tf || name.StartsWith(".terraform/") || name.StartsWith(".forebill/") || !IsCode(text, name) || name.EndsWith(".tf") || name.EndsWith(".tofu") || name.EndsWith(".hcl")) continue;
            if (name.EndsWith(".tfstate") || name.EndsWith(".json") && PlanLoader.LooksLikePlan(text)) { Add(project, PlanLoader.Load(text, defaultRegion)); continue; }
            List<object?> trees;
            try { trees = name.EndsWith(".json") || text.AsSpan().TrimStart().StartsWith("{") ? [Tree.Json(text)] : Tree.Yaml(text); }
            catch (Exception e) when (e is System.Text.Json.JsonException or YamlDotNet.Core.YamlException or InvalidDataException or ArgumentException)
            {
                if (text.Contains("{{")) Say(Severity.Warning, "this looks like a Helm template and is left out. Render it first with: helm template", name);
                else Say(Severity.Error, $"{name}: {e.Message}", name);
                continue;
            }
            foreach (var t in trees)
            {
                if (CloudFormationLoader.Looks(t)) CloudFormationLoader.Load(t!, name, project, defaultRegion, files.Count(f => IsCode(f.Value, f.Key)) > 1 ? Stack(name) : "");
                else if (ArmLoader.Looks(t)) ArmLoader.Load(t!, name, project, defaultRegion);
                else if (PulumiLoader.Looks(t)) PulumiLoader.Load(t!, project, defaultRegion);
                else if (KubernetesLoader.Looks(t)) pods.Add((t, name));
            }
        }
        if (pods.Count > 0) KubernetesLoader.Load(pods, project, defaultRegion);
        if (files.Keys.Any(k => k.EndsWith(".bicep")) && !files.Keys.Any(k => k.EndsWith(".json"))) Say(Severity.Warning, "Bicep files are read after: bicep build main.bicep", files.Keys.First(k => k.EndsWith(".bicep")));
        // Addresses must be unique, because comparisons and fixes use them as keys.
        foreach (var g in project.Resources.GroupBy(r => r.Address).Where(g => g.Count() > 1).ToList()) { int i = 0; foreach (var r in g) if (i++ > 0) r.Address += $"#{i}"; }
        if (project.Resources.Count == 0 && project.Diagnostics.Count == 0) project.Diagnostics.Add(new(Severity.Warning, "no resources were found"));
        return project;
    }

    static string Stack(string name) => name.Split('/')[^1].Split('.')[0] + ".";
    static void Add(Project into, Project from)
    {
        into.Resources.AddRange(from.Resources); into.Diagnostics.AddRange(from.Diagnostics);
        if (from.Before is { } b) into.Before = PulumiLoader.Merge(into.Before, b);
    }
}
