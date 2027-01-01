using System.Globalization;
using System.Net;
using System.Text;
using Forebill.Estimation;
using Forebill.Loading;

namespace Forebill.Cli;

/// <summary>One file with every project under a folder: totals, history from git, open problems by area, accepted risks, savings and broken rules. It needs no server.</summary>
static class Dashboard
{
    public static string Build(string root, Options o)
    {
        var projects = Files.Projects(root); var open = Open(root, projects, o); if (projects.Count == 0 && open.Count == 0) throw new UserError($"no project was found under {root}. A project has a provider, a backend, a terragrunt.hcl or a git repository");
        static string H(string s) => WebUtility.HtmlEncode(s);
        var rows = new List<(string Name, Session S, List<Fix> Fixes, List<Violation> Rules, List<History.Entry> Past)>();
        foreach (var p in projects)
        {
            var s = Session.Open(p, o); var f = Fixes.Find(s.Estimate, s.Config, s.Files); List<History.Entry> past;
            try { past = History.Read(p, o.Count ?? 12, s.Region, s.Config); } catch (UserError) { past = []; }
            rows.Add((Path.GetRelativePath(root, p).Replace('\\', '/') is "." ? Path.GetFileName(Path.GetFullPath(root)) : Path.GetRelativePath(root, p).Replace('\\', '/'), s, f, Policy.Check(s.Estimate, s.Config, null, f), past));
        }
        Report.Use(Session.Settings(root, o));
        decimal total = rows.Sum(r => r.S.Estimate.Total.Expected), save = rows.Sum(r => Fixes.Pick(r.Fixes, Risk.Check) is var pick ? r.S.Estimate.Total.Expected - Estimator.Run(Fixes.Apply(r.S.Project, pick), r.S.Config).Total.Expected : 0);
        var b = new StringBuilder("<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>Projects</title><style>:root{color-scheme:light dark;--line:light-dark(#d9d7d0,#3b3e45);--dim:light-dark(#5d5f66,#a5a8b0);--ink:light-dark(#1f6f54,#6fcfa8)}body{font:15px/1.5 system-ui,sans-serif;max-width:72rem;margin:2rem auto;padding:0 1rem;background:light-dark(#fff,#16181d);color:light-dark(#1b1d22,#eceae4)}table{border-collapse:collapse;width:100%}th,td{text-align:left;padding:.5rem .8rem .5rem 0;border-bottom:1px solid var(--line);vertical-align:middle}.n{text-align:right;font-variant-numeric:tabular-nums;white-space:nowrap}h1{font-size:2rem;margin:0}h2{font-size:1.1rem;margin-top:2.2rem}.dim,small{color:var(--dim)}code{overflow-wrap:anywhere}svg{display:block}</style>");
        int problems = open.Sum(x => x.Found.Count), serious = open.Sum(x => x.Found.Count(Fixes.Serious));
        b.Append($"<h1>{(rows.Count == 0 ? "" : $"{Report.Usd(total)} a month, ")}{(problems == 1 ? "1 open problem" : $"{problems} open problems")}</h1>{(rows.Count == 0 ? "" : $"<p>{(rows.Count == 1 ? "1 project has" : $"{rows.Count} projects have")} a price. Up to {Report.Usd(save)} of that can be saved with changes that keep what the systems do.</p>")}");
        Problems(b, open);
        if (rows.Count > 0) b.Append("<h2>Cost</h2><table><tr><th>Project<th>Over time<th class=n>Expected<th class=n>Range<th>Rules");
        foreach (var r in rows.OrderByDescending(r => r.S.Estimate.Total.Expected))
        {
            var t = r.S.Estimate.Total; int blocks = r.Rules.Count(v => v.Blocks);
            string broken = r.S.Project.Diagnostics.FirstOrDefault(d => d.Severity == Severity.Error)?.Message ?? "";
            b.Append($"<tr><td><code>{H(r.Name)}</code><td>{Spark(r.Past)}<td class=n>{Report.Usd(t.Expected)}<td class=n>{H(Report.Range(t))}<td>{(broken != "" ? H(broken) : blocks > 0 ? $"{blocks} blocked" : r.Rules.Count > 0 ? $"{r.Rules.Count} warnings" : "")}");
        }
        if (rows.Count > 0) b.Append("</table>");
        var fixes = rows.SelectMany(r => r.Fixes.Select(f => (r.Name, f))).OrderByDescending(x => x.f.Saving.Expected).Take(20).ToList();
        if (fixes.Count > 0) { b.Append("<h2>Largest savings</h2><table>"); foreach (var (n, f) in fixes) b.Append($"<tr><td class=n>{Report.Usd(f.Saving.Expected)}<td><code>{H(n)}</code><td><code>{H(f.Address)}</code><td>{H(f.Title)}"); b.Append("</table>"); }
        var changes = rows.SelectMany(r => r.Past.Where(h => h.Change is not null && Math.Abs(h.Change.Delta.Expected) >= 1).Select(h => (r.Name, h))).OrderByDescending(x => x.h.Date).Take(20).ToList();
        if (changes.Count > 0) { b.Append("<h2>What changed the cost</h2><table>"); foreach (var (n, h) in changes) b.Append($"<tr><td>{h.Date}<td><code>{h.Commit}</code><td><code>{H(n)}</code><td>{H(h.Subject)}<td class=n>{Report.Signed(h.Change!.Delta.Expected)}"); b.Append("</table>"); }
        return b.Append($"<p><small>Made on {DateTime.Now:yyyy-MM-dd}. {(rows.Count == 0 ? "" : $"{H(Report.PriceNote(rows[0].S.Estimate))} History uses today's prices, so every step comes from the code.")}</small></p></html>").ToString();
    }

    sealed record Place(string Name, List<Fix> Found, Config Config, List<int> Past);

    /// <summary>The open problems of every project, and of the files around them such as pipelines and web servers. Each file counts once, for the nearest project.</summary>
    static List<Place> Open(string root, List<string> projects, Options o)
    {
        static string Full(string p) => Path.GetFullPath(p).TrimEnd('/', '\\'); static bool Under(string file, string dir) => file.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        string top = Full(root); var homes = projects.Select(Full).ToHashSet(StringComparer.OrdinalIgnoreCase); var repos = new List<string>(); Look(new DirectoryInfo(top), 0); if (repos.Count == 0 && !homes.Contains(top)) repos.Add(top);
        void Look(DirectoryInfo d, int depth)
        {
            if (!homes.Contains(d.FullName) && (Directory.Exists(Path.Combine(d.FullName, ".git")) || Directory.Exists(Path.Combine(d.FullName, ".github", "workflows")))) repos.Add(d.FullName);
            if (depth < 4) foreach (var x in d.EnumerateDirectories()) if (!x.Name.StartsWith('.') && x.LinkTarget is null && x.Name is not ("node_modules" or "bin" or "obj")) Look(x, depth + 1);
        }
        var all = homes.Concat(repos).ToList(); string Name(string p) => Path.GetRelativePath(top, p).Replace('\\', '/') is var n && n == "." ? Path.GetFileName(top) : n;
        bool Mine(string home, string file) => Path.GetFullPath(Path.Combine(home, file)) is var f && !all.Any(x => x.Length > home.Length && Under(x, home) && Under(f, x));
        var list = new List<Place>();
        List<int> Past(string p, string region, Config c, Func<Fix, bool> keep) { try { return [.. History.Problems(p, o.Count ?? 12, region, c, keep).Select(h => h.Open.Count)]; } catch (UserError) { return []; } }
        foreach (var p in homes) { var s = Session.Open(p, o); if (!s.Project.Diagnostics.Any(d => d.Severity == Severity.Error)) { bool Keep(Fix f) => !Fixes.IsText(f.Address) && !Fixes.IsPrivate(f.Address) || Mine(p, f.Address); list.Add(new(Name(p), [.. Fixes.Improve(s.Estimate, s.Config, s.Files).Where(Keep)], s.Config, Past(p, s.Region, s.Config, Keep))); } }
        foreach (var p in repos)
        {
            var c = Session.Settings(p, o); var files = Files.Read(p).Where(f => (Fixes.IsText(f.Key) || Fixes.KeptInGit(f.Key) is not null) && Mine(p, Fixes.KeptInGit(f.Key) ?? f.Key)).ToDictionary(f => f.Key, f => f.Value); if (files.Count == 0) continue;
            list.Add(new(Name(p) + (homes.Any(h => Under(h, p)) ? " (other files)" : ""), Fixes.Improve(Estimator.Run(Source.Load(files), c), c, files), c, Past(p, c.DefaultRegion ?? "us-east-1", c, f => (Fixes.IsText(f.Address) || Fixes.IsPrivate(f.Address)) && Mine(p, f.Address))));
        }
        return list;
    }

    static void Problems(StringBuilder b, List<Place> open)
    {
        static string H(string s) => WebUtility.HtmlEncode(s); var areas = Enum.GetValues<Area>().Where(a => a != Area.Cost).ToList();
        b.Append("<h2>Open problems by area</h2><div style=\"overflow-x:auto\"><table><tr><th>Project<th>Over time"); foreach (var a in areas) b.Append($"<th class=n>{a}"); b.Append("<th class=n>All<th class=n>Serious");
        foreach (var x in open.OrderByDescending(x => x.Found.Count(Fixes.Serious)).ThenByDescending(x => x.Found.Count))
        {
            b.Append($"<tr><td><code>{H(x.Name)}</code><td>{Line([.. x.Past.Select(n => (decimal)n)], x.Past.Count > 1 ? $"{x.Past[0]} to {x.Past[^1]} open problems" : "")}"); foreach (var a in areas) { int n = x.Found.Count(f => f.Area == a); b.Append($"<td class=n>{(n == 0 ? "" : x.Found.Any(f => f.Area == a && Fixes.Serious(f)) ? $"<b>{n}</b>" : n)}"); }
            b.Append($"<td class=n>{x.Found.Count}<td class=n>{x.Found.Count(Fixes.Serious)}");
        }
        b.Append("</table></div><p><small>Serious are the ones that the checks put first. Bold: at least one of them is serious. Savings are listed further down.</small></p>");
        var first = open.SelectMany(x => x.Found.Where(Fixes.Serious).Select(f => (x.Name, f))).ToList(); var rank = Brief.Rank(first.Select(x => x.f)).Select((f, i) => (f, i)).ToDictionary(x => x.f, x => x.i, ReferenceEqualityComparer.Instance as IEqualityComparer<Fix>);
        if (first.Count > 0) { b.Append("<h2>Solve these first</h2><table>"); foreach (var (n, f) in first.OrderBy(x => rank[x.f]).Take(20)) b.Append($"<tr><td>{f.Area}<td><code>{H(n)}</code><td><code>{H(f.Address)}</code><td>{H(f.Title)}<br><small>{H(f.Why)}</small><td>{(f.Edits.Count > 0 ? "Forebill can write it" : "By hand")}"); b.Append("</table>"); if (first.Count > 20) b.Append($"<p><small>{first.Count - 20} more are listed by forebill review.</small></p>"); }
        // What many projects have in common is solved once, in a template or a shared module.
        var shared = open.SelectMany(x => x.Found.Select(f => (x.Name, f))).GroupBy(x => x.f.Check).Select(g => (Check: g.Key, Names: g.Select(x => x.Name).Distinct().ToList(), Count: g.Count(), Write: g.Count(x => x.f.Edits.Count > 0))).Where(g => g.Names.Count > 1).OrderByDescending(g => Fixes.Improvements[g.Check].Weight == 1).ThenByDescending(g => g.Names.Count).ThenBy(g => g.Check, StringComparer.Ordinal).ToList();
        if (shared.Count > 0) { b.Append("<h2>The same in several projects</h2><p>Solve these once, in a template or a shared module, and then bring it to the others.</p><table><tr><th>What<th>Projects<th class=n>Places<th class=n>Forebill can write"); foreach (var g in shared.Take(12)) b.Append($"<tr><td>{H(Fixes.Improvements[g.Check].Text)}<br><small>{H(g.Check)}{(Fixes.Improvements[g.Check].Weight == 1 ? ", serious" : "")}</small><td>{string.Join(", ", g.Names.Take(5).Select(n => $"<code>{H(n)}</code>"))}{(g.Names.Count > 5 ? $" and {g.Names.Count - 5} more" : "")}<td class=n>{g.Count}<td class=n>{g.Write}"); b.Append("</table>"); if (shared.Count > 12) b.Append($"<p><small>{shared.Count - 12} more kinds are in several projects.</small></p>"); }
        var kept = open.SelectMany(x => x.Config.Exemptions.Select(e => (x.Name, E: e, Ended: e.Until < x.Config.Today))).OrderByDescending(x => x.Ended).ThenBy(x => x.E.Until ?? DateOnly.MaxValue).ToList();
        if (kept.Count > 0) { b.Append("<h2>Accepted risks</h2><table><tr><th>Project<th>Where<th>Check<th>Reason<th>Until"); foreach (var (n, e, ended) in kept) b.Append($"<tr><td><code>{H(n)}</code><td><code>{H(e.Match)}</code><td>{H(e.Rule ?? "all")}<td>{H(e.Reason)}<td>{(e.Until is { } d ? $"{d:yyyy-MM-dd}{(ended ? " <b>ended, so it counts again</b>" : "")}" : "no end date")}"); b.Append("</table>"); }
    }

    static string Spark(List<History.Entry> past)
    {
        var v = past.Select(p => p.Estimate.Total.Expected).ToList(); return Line(v, v.Count > 1 ? $"{Report.Usd(v[0])} to {Report.Usd(v[^1])}" : "");
    }

    static string Line(List<decimal> v, string label)
    {
        if (v.Count < 2) return "<small>no history</small>";
        decimal hi = Math.Max(1, v.Max()); var c = CultureInfo.InvariantCulture;
        string points = string.Join(" ", v.Select((x, i) => string.Create(c, $"{4 + i * 112m / (v.Count - 1):0.#},{28 - x / hi * 24:0.#}")));
        return $"<svg width=\"120\" height=\"32\" role=\"img\" aria-label=\"{label}\"><polyline points=\"{points}\" fill=\"none\" stroke=\"var(--ink)\" stroke-width=\"2\"/></svg>";
    }
}
