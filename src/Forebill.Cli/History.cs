using System.Diagnostics;
using System.Text;
using Forebill.Estimation;
using Forebill.Loading;

namespace Forebill.Cli;

/// <summary>Prices old versions of the code straight from git, without touching the working copy.</summary>
static class History
{
    public sealed record Entry(string Commit, string Date, string Subject, Estimate Estimate, Comparison? Change);

    internal static string Git(string dir, params string[] args)
    {
        var p = new ProcessStartInfo("git") { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, UseShellExecute = false };
        foreach (var a in args) p.ArgumentList.Add(a);
        try
        {
            using var run = Process.Start(p)!; var errors = run.StandardError.ReadToEndAsync(); string text = run.StandardOutput.ReadToEnd(); run.WaitForExit();
            return run.ExitCode == 0 ? text : throw new UserError("git: " + errors.Result.Trim().Split('\n')[0]);
        }
        catch (System.ComponentModel.Win32Exception) { throw new UserError("git is not installed"); }
    }

    // Most files are the same in every version, so each text is read from git once.
    static readonly Dictionary<string, string> Blobs = [];
    static string Blob(string root, string hash) => Blobs.TryGetValue(hash, out var text) ? text : Blobs[hash] = Git(root, "cat-file", "blob", hash);
    static bool Ours(string f) => Fixes.IsUpdater(f) || f.StartsWith(".github/workflows/") && f.Count(c => c == '/') == 2 || f.StartsWith(".azure-pipelines/") || !f.Split('/')[..^1].Any(d => d is "node_modules" or "bin" or "obj" || d.StartsWith('.') && d != "..");

    public sealed record Quality(string Commit, string Date, string Subject, List<Fix> Open, Drift? Change);
    /// <summary>The open problems of the last versions, oldest first. Migrations are left out, because each one is an event and not a state.</summary>
    public static List<Quality> Problems(string folder, int count, string region, Config config, Func<Fix, bool>? keep = null)
    {
        var list = new List<Quality>();
        foreach (var c in Git(folder, "log", $"-{count}", "--format=%H%x1f%ad%x1f%s", "--date=short", "--", ".").Split('\n', StringSplitOptions.RemoveEmptyEntries).Reverse().Select(l => l.Split('\x1f')))
        {
            Files.Loaded v; try { v = Load(folder, c[0], region); } catch (Hcl.HclException) { continue; }
            if (v.Project.Diagnostics.Any(d => d.Severity == Severity.Error)) continue;
            var open = Fixes.Improve(Estimator.Run(v.Project, config), config, v.Files).Where(f => !Fixes.IsMigration(f.Address) && keep?.Invoke(f) != false).ToList();
            list.Add(new(c[0][..8], c[1], c[2], open, list.Count == 0 ? null : Drift.Of(list[^1].Open, open)));
        }
        return list;
    }

    /// <summary>Two versions side by side: the cost, the problems, and the files of both.</summary>
    static (Comparison Diff, Drift Drift, List<Fix> Open, Dictionary<string, string> Old, Dictionary<string, string> Now) Both(Session s, string since)
    {
        if (s.Files is null) throw new UserError("this needs a folder in git");
        var from = Load(s.Path, since, s.Region); if (from.Project.Diagnostics.Concat(s.Project.Diagnostics).FirstOrDefault(d => d.Severity == Severity.Error) is { } wrong) throw new UserError(wrong.Message);
        var was = Estimator.Run(from.Project, s.Config); s.Config.WholeHistory = true; var open = Fixes.Improve(s.Estimate, s.Config, s.Files);
        return (Comparison.Of(was, s.Estimate), Drift.Of(Fixes.Improve(was, s.Config, from.Files), open), open, from.Files!, s.Files);
    }
    /// <summary>What changed since a commit, with the facts for people who approve it.</summary>
    public static Tell Since(Session s, string since) { var b = Both(s, since); return Tell.Compare(b.Diff, b.Drift, b.Old, b.Now); }
    /// <summary>How to release what changed since a commit.</summary>
    public static Release Release(Session s, string since) { var b = Both(s, since); return Estimation.Release.Plan(b.Diff, b.Drift, b.Open, b.Old, b.Now, Git(s.Path, "rev-parse", "--short", since + "^{commit}").Trim()); }

    public sealed record Aged(Fix Fix, Quality? Came);
    /// <summary>The open problems of the last version with the commit that brought each one, oldest first. Without a commit it is older than what was read.</summary>
    public static (List<Aged> List, int Read) Ages(string folder, int count, string region, Config config)
    {
        var past = Problems(folder, count, region, config); if (past.Count == 0) throw new UserError("no version in git could be read");
        var ids = past.Select(p => p.Open.Select(f => f.Id).ToHashSet()).ToList(); bool whole = past.Count < count;
        return ([.. past[^1].Open.Select(f => { int i = past.Count - 1; while (i > 0 && ids[i - 1].Contains(f.Id)) i--; return (At: i, Aged: new Aged(f, i == 0 && !whole ? null : past[i])); }).OrderBy(x => x.At).ThenBy(x => Fixes.Serious(x.Aged.Fix) ? 0 : 1).Select(x => x.Aged)], past.Count);
    }

    /// <summary>The files of a folder as they were in a commit, with the modules above it.</summary>
    public static Dictionary<string, string> At(string folder, string commit)
    {
        string root = Git(folder, "rev-parse", "--show-toplevel").Trim(), here = Git(folder, "rev-parse", "--show-prefix").Trim();
        if (commit.StartsWith('-')) throw new UserError($"{commit} is not a commit");
        var files = new Dictionary<string, string>();
        var listed = Git(root, "ls-tree", "-r", "-z", commit).Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(l => l.StartsWith("100")).Select(l => l.Split('\t', 2)).Select(l => (Name: l[1], Hash: l[0].Split(' ')[2])).ToList();
        foreach (var n in listed.Where(n => n.Name.StartsWith(here) && Fixes.IsPrivate(n.Name[here.Length..]))) files[Fixes.InGit(n.Name[here.Length..])] = "";
        var names = listed.Where(n => Source.Wants(n.Name) && !n.Name.EndsWith("forebill.hcl")).ToList();
        void Take(string prefix) { foreach (var n in names.Where(n => n.Name.StartsWith(prefix))) { string rel = Path.GetRelativePath("/x/" + here, "/x/" + n.Name).Replace('\\', '/'); if (!files.ContainsKey(rel) && Ours(rel)) files[rel] = Fixes.IsMarker(rel) ? "" : Blob(root, n.Hash); } }
        Take(here);
        if (files.Keys.Any(k => k.EndsWith("package.json"))) foreach (var n in names.Where(n => Fixes.IsLock(n.Name) && n.Name[..(n.Name.LastIndexOf('/') + 1)] is var top && top.Length < here.Length && here.StartsWith(top))) files[Path.GetRelativePath("/x/" + here, "/x/" + n.Name).Replace('\\', '/')] = "";
        for (bool more = true; more;)
        {
            more = false;
            foreach (var (name, text) in files.ToList())
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"source\s*=\s*""(\.\.[^""]*)"""))
                {
                    string at = Path.GetRelativePath(Path.GetFullPath("/x"), Path.GetFullPath("/x/" + here + (name.Contains('/') ? name[..name.LastIndexOf('/')] : "") + "/" + m.Groups[1].Value)).Replace('\\', '/').TrimEnd('/') + "/";
                    int count = files.Count; if (!at.StartsWith("..")) Take(at); more |= files.Count > count;
                }
        }
        return files;
    }

    /// <summary>An older version, with the same files that are read from disk today.</summary>
    public static Files.Loaded Load(string folder, string commit, string region)
    {
        var files = At(folder, commit);
        return new(Source.Load(files, region), files);
    }

    public static List<Entry> Read(string folder, int count, string region, Config config)
    {
        var log = Git(folder, "log", $"-{count}", "--format=%H%x1f%ad%x1f%s", "--date=short", "--", ".").Split('\n', StringSplitOptions.RemoveEmptyEntries).Reverse().Select(l => l.Split('\x1f')).ToList();
        var list = new List<Entry>(); Estimate? last = null;
        foreach (var c in log)
        {
            Estimate e; try { e = Estimator.Run(Source.Load(At(folder, c[0]), region), config); } catch (Hcl.HclException) { continue; }
            if (e.Project.Diagnostics.Any(d => d.Severity == Severity.Error)) continue;
            list.Add(new(c[0][..8], c[1], c[2], e, last is null ? null : Comparison.Of(last, e))); last = e;
        }
        return list;
    }
}
