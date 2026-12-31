using System.Diagnostics;
using System.Text;
using Forebill.Estimation;
using Forebill.Loading;

namespace Forebill.Cli;

/// <summary>Prices old versions of the code straight from git, without touching the working copy.</summary>
static class History
{
    public sealed record Entry(string Commit, string Date, string Subject, Estimate Estimate, Comparison? Change);

    static string Git(string dir, params string[] args)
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

    /// <summary>The files of a folder as they were in a commit, with the modules above it.</summary>
    public static Dictionary<string, string> At(string folder, string commit)
    {
        string root = Git(folder, "rev-parse", "--show-toplevel").Trim(), here = Git(folder, "rev-parse", "--show-prefix").Trim();
        if (commit.StartsWith('-')) throw new UserError($"{commit} is not a commit");
        var files = new Dictionary<string, string>();
        var names = Git(root, "ls-tree", "-r", "--name-only", "-z", commit).Split('\0', StringSplitOptions.RemoveEmptyEntries).Where(n => Source.Wants(n.Split('/')[^1]) && !n.EndsWith("forebill.hcl")).ToList();
        void Take(string prefix) { foreach (var n in names.Where(n => n.StartsWith(prefix))) { string rel = Path.GetRelativePath("/x/" + here, "/x/" + n).Replace('\\', '/'); if (!files.ContainsKey(rel)) files[rel] = Git(root, "show", $"{commit}:{n}"); } }
        Take(here);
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
        var files = At(folder, commit).Where(f => f.Key.StartsWith(".github/workflows/") && f.Key.Count(c => c == '/') == 2 || f.Key.StartsWith(".azure-pipelines/") || !f.Key.Split('/')[..^1].Any(d => d is "node_modules" or "bin" or "obj" || d.StartsWith('.') && d != "..")).ToDictionary(f => f.Key, f => f.Value);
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
