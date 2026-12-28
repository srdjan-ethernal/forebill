using System.Globalization;
using System.Net;
using System.Text;
using Forebill.Estimation;
using Forebill.Loading;

namespace Forebill.Cli;

/// <summary>One file with every project under a folder: totals, history from git, savings and broken rules. It needs no server.</summary>
static class Dashboard
{
    public static string Build(string root, Options o)
    {
        var projects = Files.Projects(root); if (projects.Count == 0) throw new UserError($"no project was found under {root}. A project has a provider, a backend or a terragrunt.hcl");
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
        var b = new StringBuilder("<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>Cloud cost</title><style>:root{color-scheme:light dark;--line:light-dark(#d9d7d0,#3b3e45);--dim:light-dark(#5d5f66,#a5a8b0);--ink:light-dark(#1f6f54,#6fcfa8)}body{font:15px/1.5 system-ui,sans-serif;max-width:72rem;margin:2rem auto;padding:0 1rem;background:light-dark(#fff,#16181d);color:light-dark(#1b1d22,#eceae4)}table{border-collapse:collapse;width:100%}th,td{text-align:left;padding:.5rem .8rem .5rem 0;border-bottom:1px solid var(--line);vertical-align:middle}.n{text-align:right;font-variant-numeric:tabular-nums;white-space:nowrap}h1{font-size:2rem;margin:0}h2{font-size:1.1rem;margin-top:2.2rem}.dim,small{color:var(--dim)}code{overflow-wrap:anywhere}svg{display:block}</style>");
        b.Append($"<h1>{Report.Usd(total)} a month</h1><p>{rows.Count} projects. Up to {Report.Usd(save)} of that can be saved with changes that keep what the systems do.</p><table><tr><th>Project<th>Over time<th class=n>Expected<th class=n>Range<th>Rules");
        foreach (var r in rows.OrderByDescending(r => r.S.Estimate.Total.Expected))
        {
            var t = r.S.Estimate.Total; int blocks = r.Rules.Count(v => v.Blocks);
            string broken = r.S.Project.Diagnostics.FirstOrDefault(d => d.Severity == Severity.Error)?.Message ?? "";
            b.Append($"<tr><td><code>{H(r.Name)}</code><td>{Spark(r.Past)}<td class=n>{Report.Usd(t.Expected)}<td class=n>{H(Report.Range(t))}<td>{(broken != "" ? H(broken) : blocks > 0 ? $"{blocks} blocked" : r.Rules.Count > 0 ? $"{r.Rules.Count} warnings" : "")}");
        }
        b.Append("</table>");
        var fixes = rows.SelectMany(r => r.Fixes.Select(f => (r.Name, f))).OrderByDescending(x => x.f.Saving.Expected).Take(20).ToList();
        if (fixes.Count > 0) { b.Append("<h2>Largest savings</h2><table>"); foreach (var (n, f) in fixes) b.Append($"<tr><td class=n>{Report.Usd(f.Saving.Expected)}<td><code>{H(n)}</code><td><code>{H(f.Address)}</code><td>{H(f.Title)}"); b.Append("</table>"); }
        var changes = rows.SelectMany(r => r.Past.Where(h => h.Change is not null && Math.Abs(h.Change.Delta.Expected) >= 1).Select(h => (r.Name, h))).OrderByDescending(x => x.h.Date).Take(20).ToList();
        if (changes.Count > 0) { b.Append("<h2>What changed the cost</h2><table>"); foreach (var (n, h) in changes) b.Append($"<tr><td>{h.Date}<td><code>{h.Commit}</code><td><code>{H(n)}</code><td>{H(h.Subject)}<td class=n>{Report.Signed(h.Change!.Delta.Expected)}"); b.Append("</table>"); }
        return b.Append($"<p><small>Made on {DateTime.Now:yyyy-MM-dd}. {H(Report.PriceNote(rows[0].S.Estimate))} History uses today's prices, so every step comes from the code.</small></p></html>").ToString();
    }

    static string Spark(List<History.Entry> past)
    {
        if (past.Count < 2) return "<small>no history</small>";
        var v = past.Select(p => p.Estimate.Total.Expected).ToList(); decimal hi = Math.Max(1, v.Max()); var c = CultureInfo.InvariantCulture;
        string points = string.Join(" ", v.Select((x, i) => string.Create(c, $"{4 + i * 112m / (v.Count - 1):0.#},{28 - x / hi * 24:0.#}")));
        return $"<svg width=\"120\" height=\"32\" role=\"img\" aria-label=\"{Report.Usd(v[0])} to {Report.Usd(v[^1])}\"><polyline points=\"{points}\" fill=\"none\" stroke=\"var(--ink)\" stroke-width=\"2\"/></svg>";
    }
}
