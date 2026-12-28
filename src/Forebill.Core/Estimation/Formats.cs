using System.Net;
using System.Text;
using System.Text.Json;

namespace Forebill.Estimation;

/// <summary>Reports for other programs and people.</summary>
public static partial class Report
{
    public static readonly string[] Formats = ["text", "md", "json", "html", "csv", "junit", "sarif", "slack", "targets"];

    public static string As(string format, Estimate e, IReadOnlyList<Fix> fixes, IReadOnlyList<Violation> violations, Comparison? diff, bool details = false) => format switch
    {
        "text" => Text(e, fixes, violations, diff, details), "md" => Markdown(e, fixes, violations, diff), "json" => Json(e, fixes, violations, diff), "html" => Html(e, fixes, violations, diff), "csv" => Csv(e), "junit" => JUnit(violations), "sarif" => Sarif(e, fixes, violations), "slack" => Slack(e, violations, diff),
        "targets" => string.Concat(e.Resources.Where(r => r.Lines.Count > 0).OrderByDescending(r => r.Total.Expected).Select(r => $"-target='{r.Resource.Address}'\n")),
        _ => throw new ArgumentException($"--format must be one of {string.Join(", ", Formats)}"),
    };

    static string N(decimal v) => (v * Rate).ToString("0.####", C);
    static string Csv(Estimate e)
    {
        // A cell that starts with = + - @ would run as a formula in a spreadsheet.
        static string Q(string? s) { s ??= ""; if (s.Length > 0 && "=+-@\t\r".Contains(s[0])) s = "'" + s; return "\"" + s.Replace("\"", "\"\"") + "\""; }
        var b = new StringBuilder($"address,type,region,line,unit,sku,unit_price,basis,low_{Currency},expected_{Currency},high_{Currency},reason\n");
        foreach (var r in e.Resources)
        {
            string head = $"{Q(r.Resource.Address)},{Q(r.Resource.Type)},{Q(r.Resource.Region)}";
            foreach (var l in r.Lines) b.Append(C, $"{head},{Q(l.Name)},{Q(l.Unit)},{Q(l.Price.Sku)},{(l.Price.First * Rate).ToString("0.##########", C)},{l.Basis.ToString().ToLowerInvariant()},{N(l.Cost.Low)},{N(l.Cost.Expected)},{N(l.Cost.High)},\n");
            if (r.Lines.Count == 0) b.Append(C, $"{head},,,,,,,,,{Q(r.State == State.Free ? "free" : r.Reason)}\n");
        }
        return b.ToString();
    }

    static string JUnit(IReadOnlyList<Violation> violations)
    {
        static string X(string s) => WebUtility.HtmlEncode(new string([.. s.Where(c => c >= ' ')]));
        var b = new StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n"); var blocks = violations.Count(v => v.Blocks);
        b.Append($"<testsuites><testsuite name=\"forebill\" tests=\"{Math.Max(1, violations.Count)}\" failures=\"{blocks}\">\n");
        if (violations.Count == 0) b.Append("  <testcase classname=\"forebill\" name=\"rules\"/>\n");
        foreach (var v in violations) b.Append($"  <testcase classname=\"forebill.{X(v.Rule)}\" name=\"{X(v.Address ?? "project")}\">{(v.Blocks ? $"<failure message=\"{X(v.Message)}\"/>" : $"<system-out>{X(v.Message)}</system-out>")}</testcase>\n");
        return b.Append("</testsuite></testsuites>\n").ToString();
    }

    /// <summary>SARIF shows findings on the changed lines in GitHub code scanning and in editors.</summary>
    static string Sarif(Estimate e, IReadOnlyList<Fix> fixes, IReadOnlyList<Violation> violations)
    {
        object Result(string rule, string level, string text, string? address)
        {
            var where = address is null ? null : e.Project.Resources.FirstOrDefault(r => r.Address == address || r.Declaration == address)?.Where;
            object[] at = where is { } w ? [new { physicalLocation = new { artifactLocation = new { uri = w.File }, region = new { startLine = Math.Max(1, w.Line) } } }] : [];
            return new { ruleId = rule, level, message = new { text = address is null ? text : $"{address}: {text}" }, locations = at };
        }
        var results = violations.Select(v => Result(v.Rule, v.Blocks ? "error" : "warning", v.Message, v.Address)).Concat(fixes.Where(f => violations.All(v => v.Rule != f.Check || v.Address is null || Loading.Resource.StripKeys(v.Address) != Loading.Resource.StripKeys(f.Address))).Select(f => Result(f.Check, "note", $"{f.Title}: saves {Usd(f.Saving.Expected)} a month. {f.Why}", f.Address))).ToList();
        var rules = violations.Select(v => v.Rule).Concat(fixes.Select(f => f.Check)).Distinct().Select(id => new { id, shortDescription = new { text = Fixes.Catalog.GetValueOrDefault(id) ?? id } });
        var root = new Dictionary<string, object> { ["$schema"] = "https://json.schemastore.org/sarif-2.1.0.json", ["version"] = "2.1.0", ["runs"] = new[] { new { tool = new { driver = new { name = "forebill", informationUri = "https://github.com/srdjan-ethernal/forebill", rules } }, results } } };
        return JsonSerializer.Serialize(root, new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>The body of a Slack message. Teams reads the "text" part.</summary>
    static string Slack(Estimate e, IReadOnlyList<Violation> violations, Comparison? diff)
    {
        static string S(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
        string head = diff is null ? $"Expected cost: {Usd(e.Total.Expected)} a month" : $"This change: {Signed(diff.Delta.Expected)} a month";
        var b = new StringBuilder($"*{head}*\n{(diff is null ? "" : $"New total {Usd(e.Total.Expected)}. ")}{Range(e.Total)} depending on usage.");
        foreach (var v in violations.Take(10)) b.Append($"\n{(v.Blocks ? "Blocked" : "Warning")}: {(v.Address is null ? "" : $"`{S(v.Address)}` ")}{S(v.Message)}");
        foreach (var c in diff?.Changes.Take(8) ?? []) b.Append($"\n`{S(c.Address)}` {c.Kind}, {Signed(c.Delta.Expected)}");
        string text = b.ToString(); if (text.Length > 2900) text = text[..2900] + "\n(shortened)";
        return JsonSerializer.Serialize(new { text = head, blocks = new[] { new { type = "section", text = new { type = "mrkdwn", text } } } });
    }

    static string Html(Estimate e, IReadOnlyList<Fix> fixes, IReadOnlyList<Violation> violations, Comparison? diff)
    {
        static string H(string? s) => WebUtility.HtmlEncode(s ?? "");
        var b = new StringBuilder();
        b.Append("<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\"><title>Forebill report</title><style>:root{color-scheme:light dark;--line:light-dark(#d9d7d0,#3b3e45);--dim:light-dark(#5d5f66,#a5a8b0)}body{font:15px/1.5 system-ui,sans-serif;max-width:64rem;margin:2rem auto;padding:0 1rem;background:light-dark(#fff,#16181d);color:light-dark(#1b1d22,#eceae4)}table{border-collapse:collapse;width:100%}th,td{text-align:left;padding:.4rem .6rem .4rem 0;border-bottom:1px solid var(--line);vertical-align:top}.n{text-align:right;font-variant-numeric:tabular-nums;white-space:nowrap}code{font-size:.9em;overflow-wrap:anywhere}small,.dim{color:var(--dim)}h1{font-size:1.8rem;margin-bottom:.2rem}h2{font-size:1.1rem;margin-top:2rem}summary{cursor:pointer}</style>");
        b.Append(diff is null ? $"<h1>{Usd(e.Total.Expected)} a month</h1>" : $"<h1>{Signed(diff.Delta.Expected)} a month</h1><p>New total: {Usd(e.Total.Expected)}</p>").Append($"<p>{H(Range(e.Total))} depending on usage.</p>");
        if (violations.Count > 0) { b.Append("<h2>Rules</h2><ul>"); foreach (var v in violations) b.Append($"<li><b>{(v.Blocks ? "Blocked" : "Warning")}</b> {H(v.Rule)}: {(v.Address is null ? "" : $"<code>{H(v.Address)}</code> ")}{H(v.Message)}</li>"); b.Append("</ul>"); }
        if (diff is not null) { b.Append("<h2>What changes</h2><table>"); foreach (var c in diff.Changes) b.Append($"<tr><td><code>{H(c.Address)}</code><td>{c.Kind}<td class=n>{Usd(c.Before.Expected)}<td class=n>{Usd(c.After.Expected)}<td class=n>{Signed(c.Delta.Expected)}"); b.Append("</table>"); }
        b.Append("<h2>Resources</h2><table><tr><th>Resource<th class=n>Low<th class=n>Expected<th class=n>High");
        foreach (var r in e.Resources.Where(r => r.Lines.Count > 0).OrderByDescending(r => r.Total.Expected))
        {
            b.Append($"<tr><td><details><summary><code>{H(r.Resource.Address)}</code></summary>");
            foreach (var l in r.Lines) b.Append($"<div><small>{H(l.Name)}: {H(Amount(l.Quantity))} {H(l.Unit)} at {UnitPrice(l.Price.First)}, {H(Range(l.Cost))} ({BasisName(l.Basis)}, SKU {H(l.Price.Sku)})</small></div>");
            foreach (var n in r.Notes) b.Append($"<div><small>{H(n)}</small></div>");
            b.Append($"</details><td class=n>{Usd(r.Total.Low)}<td class=n>{Usd(r.Total.Expected)}<td class=n>{Usd(r.Total.High)}");
        }
        b.Append("</table>");
        if (fixes.Count > 0) { b.Append("<h2>Ways to pay less</h2><table>"); foreach (var f in fixes) b.Append($"<tr><td class=n>{Usd(f.Saving.Expected)}<td><code>{H(f.Address)}</code><br>{H(f.Title)}. <span class=dim>{H(f.Why)}</span>"); b.Append("</table>"); }
        var missing = e.NotPriced.ToList(); if (missing.Count > 0) { b.Append($"<h2>Not in this total ({missing.Count})</h2><ul>"); foreach (var r in missing) b.Append($"<li><code>{H(r.Resource.Address)}</code>: {H(r.Reason)}</li>"); b.Append("</ul>"); }
        return b.Append($"<p><small>{H(PriceNote(e))}</small></p></html>").ToString();
    }
}
