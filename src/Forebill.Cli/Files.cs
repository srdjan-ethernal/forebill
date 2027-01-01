using System.Text.RegularExpressions;
using Forebill.Loading;

namespace Forebill.Cli;

sealed class UserError(string message) : Exception(message);

/// <summary>Reads infrastructure code from disk. Links are never followed, and sizes are limited, because the code may come from a stranger.</summary>
static class Files
{
    const int MaxFiles = 20_000; const long MaxBytes = 50_000_000;

    public sealed record Loaded(Project Project, Dictionary<string, string>? Files);

    public static Loaded Load(string path, string region, IReadOnlyList<string> varFiles)
    {
        if (File.Exists(path))
        {
            if (new FileInfo(path).Length > 500_000_000) throw new UserError($"{path} is too large");
            string text = File.ReadAllText(path), name = Path.GetFileName(path);
            if (!Source.IsCode(text, name) || name.EndsWith(".tf")) throw new UserError($"{path} is not a plan, a state file or a template that Forebill can read. For Terraform code give the folder, or create a plan with: terraform show -json plan.out > plan.json");
            return new(Source.Load(new Dictionary<string, string> { [name] = text }, region), null);
        }
        var files = Read(path);
        foreach (var v in varFiles) files[v] = File.Exists(v) ? File.ReadAllText(v) : throw new UserError($"{v} does not exist");
        return new(Source.Load(files, region, varFiles), files);
    }

    public static Dictionary<string, string> Read(string path)
    {
        if (!Directory.Exists(path)) throw new UserError($"{path} does not exist");
        var files = new Dictionary<string, string>(); long size = 0;
        int pages = 0; Walk(path, "", true);
        if (Directory.Exists(Path.Combine(path, ".github", "workflows"))) Walk(Path.Combine(path, ".github", "workflows"), ".github/workflows/", false);
        foreach (var name in new[] { "dependabot.yml", "dependabot.yaml", "renovate.json", "renovate.json5" }) if (File.Exists(Path.Combine(path, ".github", name))) files[".github/" + name] = "";
        if (Directory.Exists(Path.Combine(path, ".azure-pipelines"))) Walk(Path.Combine(path, ".azure-pipelines"), ".azure-pipelines/", true);
        foreach (var dir in new[] { ".terraform/modules", ".forebill/modules" })
            if (Directory.Exists(Path.Combine(path, dir))) Walk(Path.Combine(path, dir), dir + "/", true);
        // Git says which private files it keeps. A file that git ignores is where it belongs.
        try { foreach (var f in History.Git(path, "ls-files", "-z").Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(Estimation.Fixes.IsPrivate)) files[Estimation.Fixes.InGit(f)] = ""; } catch (UserError) { }
        // In a repository with several programs the lock file often stands at the top.
        if (files.Keys.Any(k => k.EndsWith("package.json")) && !File.Exists(Path.Combine(path, ".git")) && !Directory.Exists(Path.Combine(path, ".git")))
        {
            var found = new List<string>(); string up = ""; bool git = false;
            for (var at = new DirectoryInfo(Path.GetFullPath(path)).Parent; at is not null && !git; at = at.Parent) { up += "../"; found.AddRange(at.EnumerateFiles().Where(f => Estimation.Fixes.IsLock(f.Name)).Select(f => up + f.Name)); git = Directory.Exists(Path.Combine(at.FullName, ".git")) || File.Exists(Path.Combine(at.FullName, ".git")); }
            if (git) foreach (var f in found) files[f] = "";
        }
        // Terragrunt looks for shared settings in the folders above.
        if (files.ContainsKey("terragrunt.hcl"))
        {
            string up = ""; var at = new DirectoryInfo(Path.GetFullPath(path)).Parent;
            for (int i = 0; i < 6 && at is not null; i++, at = at.Parent) { up += "../"; foreach (var f in at.EnumerateFiles("*.hcl")) Add(f.FullName, up + f.Name); if (Directory.Exists(Path.Combine(at.FullName, ".git"))) break; }
        }
        // Modules above the folder, such as ../modules/network, are read when the code names them.
        for (bool more = true; more;)
        {
            more = false;
            foreach (var (name, text) in files.ToList())
                foreach (Match m in Regex.Matches(text, @"source\s*=\s*""(\.[^""]*)"""))
                {
                    string at = name.Contains('/') ? name[..name.LastIndexOf('/')] : "";
                    string rel = Path.GetRelativePath(path, Path.GetFullPath(Path.Combine(path, at, m.Groups[1].Value.Replace("//", "/")))).Replace('\\', '/');
                    if (!rel.StartsWith("..") || files.Keys.Any(k => k.StartsWith(rel + "/") && k.EndsWith(".tf")) || !Directory.Exists(Path.Combine(path, rel))) continue;
                    int count = files.Count; Walk(Path.Combine(path, rel), rel + "/", false); more |= files.Count > count;
                }
        }
        return files;

        void Add(string full, string name)
        {
            var info = new FileInfo(full);
            if (info.LinkTarget is not null) return; if (Estimation.Fixes.IsMarker(name)) { files[name] = ""; return; }
            if (info.Length > 30_000_000) return;
            // Folders with generated documentation can hold thousands of pages. They must not stop the reading of the code.
            if (Estimation.Fixes.IsPage(name) && (info.Length > 1_000_000 || info.Name.StartsWith("forebill-") || pages++ >= 200)) return;
            if (Estimation.Fixes.IsText(name) && info.Length > 2_000_000) return;
            if (files.Count >= MaxFiles || (size += info.Length) > MaxBytes) throw new UserError("the folder has too many files. Give a smaller folder");
            files[name] = File.ReadAllText(full);
        }
        void Walk(string dir, string prefix, bool deep)
        {
            foreach (var f in Directory.EnumerateFiles(dir)) if (Source.Wants(prefix + Path.GetFileName(f)) && Path.GetFileName(f) != "forebill.hcl") Add(f, prefix + Path.GetFileName(f));
            if (!deep) return;
            foreach (var d in new DirectoryInfo(dir).EnumerateDirectories())
                if (!d.Name.StartsWith('.') && d.LinkTarget is null && d.Name is not ("node_modules" or "bin" or "obj")) Walk(d.FullName, prefix + d.Name + "/", true);
        }
    }

    /// <summary>Folders that can be priced on their own: they have a provider, a backend or a terragrunt.hcl.</summary>
    public static List<string> Projects(string root)
    {
        var found = new List<string>(); Look(new DirectoryInfo(root), 0); return found;
        void Look(DirectoryInfo d, int depth)
        {
            if (depth > 8) return;
            var tf = d.EnumerateFiles().Where(f => f.Name.EndsWith(".tf") || f.Name.EndsWith(".tofu")).ToList();
            if (File.Exists(Path.Combine(d.FullName, "terragrunt.hcl")) && (depth > 0 || !d.EnumerateDirectories().Any(x => File.Exists(Path.Combine(x.FullName, "terragrunt.hcl")))) || tf.Any(f => f.Length < 5_000_000 && Regex.IsMatch(File.ReadAllText(f.FullName), @"(?m)^\s*(provider\s+""|backend\s+""|cloud\s*\{)"))) { found.Add(d.FullName); }
            foreach (var x in d.EnumerateDirectories()) if (!x.Name.StartsWith('.') && x.LinkTarget is null && x.Name is not ("modules" or "node_modules" or "examples")) Look(x, depth + 1);
        }
    }
}
