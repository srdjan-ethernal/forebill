using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Forebill.Estimation;

public static partial class Report
{
    static readonly CultureInfo C = CultureInfo.InvariantCulture;
    // One report uses one currency. The amounts inside stay in dollars, the currency of the price lists.
    static readonly AsyncLocal<(string Code, decimal Rate)?> Shown = new();
    // A browser tab has one user, and there an AsyncLocal would be gone before the page is drawn.
    static (string Code, decimal Rate)? _tab;
    static (string Code, decimal Rate)? Now => OperatingSystem.IsBrowser() ? _tab : Shown.Value;
    public static string Currency => Now?.Code ?? "USD";
    public static decimal Rate => Now?.Rate ?? 1;
    public static void Use(Config c)
    {
        if (c.Rate is null && Pricing.Rates.Of(c.Currency) is null) throw new ArgumentException($"there is no exchange rate for {c.Currency}. Set currency_rate in forebill.hcl, or use one of: USD, {string.Join(", ", Pricing.Rates.Names)}");
        Shown.Value = _tab = (c.Currency, c.Rate ?? Pricing.Rates.Of(c.Currency)!.Value);
    }
    static string Symbol => Currency switch { "USD" => "$", "EUR" => "€", "GBP" => "£", "JPY" => "¥", var x => x + " " };
    /// <summary>An amount in dollars, written in the chosen currency.</summary>
    public static string Usd(decimal v) { v *= Rate; return (v < 0 ? "-" : "") + Symbol + Math.Abs(v).ToString(Math.Abs(v) >= 1000 ? "#,0" : "0.00", C); }
    public static string PriceNote(Estimate e) => $"{(e.Clouds == "" ? "Cloud" : e.Clouds)} list prices published {e.PricesPublished ?? "(none used)"}. No taxes, credits or free tier.{(Currency == "USD" ? "" : $" 1 USD = {Rate:0.####} {Currency}.")}";
    public static string Signed(decimal v) => v > 0 ? "+" + Usd(v) : Usd(v);
    public static string Range(Money m) => Usd(m.Low) == Usd(m.High) ? Usd(m.Expected) : $"{Usd(m.Low)} to {Usd(m.High)}";
    public static string Amount(Quantity q) => q.IsExact ? Short(q.Expected) : $"{Short(q.Low)} / {Short(q.Expected)} / {Short(q.High)}";
    public static string Short(decimal v) => v >= 1_000_000 ? (v / 1_000_000).ToString("#,0.##", C) + "M" : v.ToString("#,0.##", C);
    public static string UnitPrice(decimal p) => Symbol + (p * Rate).ToString("0.00########", C);
    public static string BasisName(Basis b) => b switch { Basis.Code => "from code", Basis.Scaling => "scaling limits in code", Basis.Given => "your usage", _ => "assumed" };

    public static string Text(Estimate e, IReadOnlyList<Fix> fixes, IReadOnlyList<Violation> violations, Comparison? diff, bool details)
    {
        var s = new StringBuilder();
        foreach (var d in e.Project.Diagnostics) s.AppendLine($"{d.Severity.ToString().ToLowerInvariant()}: {(d.File is not null && !d.Message.StartsWith(d.File) ? $"{d.File}:{d.Line}: " : "")}{d.Message}");
        if (s.Length > 0) s.AppendLine();
        int w = Math.Clamp(e.Resources.Select(r => r.Resource.Address.Length).DefaultIfEmpty(20).Max(), 24, 60);
        s.AppendLine($"{$"Monthly cost, {Currency}".PadRight(w)}  {"low",12}{"expected",12}{"high",12}");
        foreach (var r in e.Resources.Where(r => r.Lines.Count > 0).OrderByDescending(r => r.Total.Expected))
        {
            s.AppendLine($"{r.Resource.Address.PadRight(w)}  {Usd(r.Total.Low),12}{Usd(r.Total.Expected),12}{Usd(r.Total.High),12}");
            if (!details) continue;
            foreach (var l in r.Lines) s.AppendLine($"  {l.Name}: {Amount(l.Quantity)} {l.Unit} x {UnitPrice(l.Price.First)} = {Range(l.Cost)}  [{BasisName(l.Basis)}, SKU {l.Price.Sku}]");
            foreach (var n in r.Notes) s.AppendLine($"  note: {n}");
        }
        s.AppendLine(new string('-', w + 38));
        s.AppendLine($"{"Total".PadRight(w)}  {Usd(e.Total.Low),12}{Usd(e.Total.Expected),12}{Usd(e.Total.High),12}");
        if (diff is not null)
        {
            s.AppendLine($"{"Change".PadRight(w)}  {Signed(diff.Delta.Low),12}{Signed(diff.Delta.Expected),12}{Signed(diff.Delta.High),12}").AppendLine();
            foreach (var c in diff.Changes) s.AppendLine($"  {c.Kind,-8} {c.Address}  {Signed(c.Delta.Expected)}");
        }
        var missing = e.NotPriced.ToList();
        if (missing.Count > 0) { s.AppendLine().AppendLine($"Not in this total ({missing.Count}):"); foreach (var r in missing) s.AppendLine($"  {r.Resource.Address}: {r.Reason}"); }
        var drivers = e.Drivers.Take(3).ToList();
        if (drivers.Count > 0) { s.AppendLine().AppendLine("What moves the total most:"); foreach (var (r, l) in drivers) s.AppendLine($"  {r.Resource.Address}, {l.Name.ToLowerInvariant()}: {Range(l.Cost)}{(l.UsageKey is null ? "" : $"  (usage key {l.UsageKey})")}"); }
        if (fixes.Count > 0) { s.AppendLine().AppendLine("Ways to pay less:"); foreach (var f in fixes) s.AppendLine($"  {Usd(f.Saving.Expected),9}  {f.Address}: {f.Title}  [{f.Risk.ToString().ToLowerInvariant()}]{(f.Manual is null ? "" : "  " + f.Manual)}"); }
        if (violations.Count > 0) { s.AppendLine().AppendLine("Rules:"); foreach (var v in violations) s.AppendLine($"  {(v.Blocks ? "BLOCK" : "warn ")} {v.Rule}: {(v.Address is null ? "" : v.Address + ": ")}{v.Message}"); }
        s.AppendLine().AppendLine(PriceNote(e));
        return s.ToString();
    }

    /// <summary>What a change does to the bill, in words.</summary>
    public static string Effect(Fix f)
    {
        decimal v = -f.Saving.Expected; if (f.Edits.Count == 0 && f.Area != Area.Cost && f.Check != "secret-in-code" && !Fixes.IsText(f.Address) && Math.Abs(v) < 0.005m) return "price depends on how you do it";
        string later = f.Metered ? (Math.Abs(v) < 0.005m ? "costs only what is used" : ", more with use") : "";
        return Math.Abs(v) < 0.005m ? f.Metered ? later : "no extra cost" : (v > 0 ? $"costs {Usd(v)} a month" : $"saves {Usd(-v)} a month") + later;
    }

    /// <summary>Everything that can be improved, grouped by area.</summary>
    public static string Review(IReadOnlyList<Fix> all, bool details = true)
    {
        var s = new StringBuilder(); if (all.Count == 0) return "Nothing to improve was found.\n";
        foreach (var g in all.GroupBy(f => f.Area).OrderBy(g => g.Key))
        {
            s.Append($"{g.Key} ({g.Count()})\n");
            foreach (var f in g)
            {
                s.Append($"  {f.Address}: {f.Title}  [{f.Risk.ToString().ToLowerInvariant()}, {Effect(f)}]\n");
                if (details) s.Append($"      {f.Why}\n      {(f.Edits.Count > 0 ? string.Join("\n      ", f.Edits.Select(e => $"{e.File}:{e.Line}  {(e.Old != "" ? $"{e.Old} -> {e.New.Trim()}" : e.New.Trim().Split('\n') is { Length: > 1 } l ? $"add {l.Length} lines: {l[0].Trim().TrimEnd('{', ' ')}" : "add " + e.New.Trim())}")) : "By hand: " + f.Manual)}\n");
            }
            s.Append('\n');
        }
        int ready = all.Count(f => f.Edits.Count > 0); s.Append(all.Count == 1 ? $"1 improvement. {(ready == 1 ? "Forebill can write it into the code." : "It has to be made by hand.")}\n" : $"{all.Count} improvements. Forebill can write {ready} of them into the code.\n");
        return s.ToString();
    }

    /// <summary>What a change adds and solves.</summary>
    public static string Change(Drift d)
    {
        var s = new StringBuilder();
        if (d.Added.Count > 0) s.Append("This change adds\n\n").Append(Review(d.Added));
        if (d.Solved.Count > 0) s.Append($"{(s.Length > 0 ? "\n" : "")}This change solves\n").Append(string.Concat(d.Solved.Select(f => $"  {f.Address}: {f.Title}  [{f.Area.ToString().ToLowerInvariant()}]\n")));
        if (s.Length == 0) s.Append("This change adds no problem and solves none.\n");
        return s.Append(d.Stayed == 0 ? "" : $"\n{(d.Stayed == 1 ? "1 older one is" : $"{d.Stayed} older ones are")} still open. See {(d.Stayed == 1 ? "it" : "them")} without --since.\n").ToString();
    }

    static string Cell(string s) => s.Replace("|", "\\|").Replace("\n", " ").Replace("<", "&lt;");

    /// <summary>The text of a pull request comment.</summary>
    public static string Markdown(Estimate e, IReadOnlyList<Fix> fixes, IReadOnlyList<Violation> violations, Comparison? diff, Drift? drift = null, Tell? tell = null)
    {
        var s = new StringBuilder("<!-- forebill -->\n");
        if (diff is not null) s.Append($"### This change: {Signed(diff.Delta.Expected)} a month\n\nNew total: **{Usd(e.Total.Expected)}** a month, {Range(e.Total)} depending on usage.\n");
        else s.Append($"### Expected cost: {Usd(e.Total.Expected)} a month\n\n{Range(e.Total)} depending on usage.\n");
        // Without a language model the numbers below say the same, so only the advice is written.
        if (tell is { ByModel: true }) s.Append($"\n{Cell(tell.Summary)}\n"); if (tell is { Watch.Length: > 0 } && (tell.ByModel || drift is { Added.Count: > 0 })) s.Append($"\n**Look at this first:** {Cell(tell.Watch)}\n");
        foreach (var v in violations) s.Append($"\n- {(v.Blocks ? "**Blocked**" : "Warning")} ({Cell(v.Rule)}): {(v.Address is null ? "" : $"`{v.Address}` ")}{Cell(v.Message)}");
        if (violations.Count > 0) s.Append('\n');
        if (drift is { Added.Count: > 0 })
        {
            s.Append($"\n**This change adds {(drift.Added.Count == 1 ? "1 problem" : $"{drift.Added.Count} problems")}**\n");
            foreach (var f in Brief.Rank(drift.Added).Take(12)) s.Append($"\n- {f.Area}: `{Cell(f.Address)}`, {Cell(f.Title)}. {Cell(f.Why)}{(f.Edits.Count > 0 ? "" : $" {Cell(f.Manual ?? "")}.")}");
            s.Append(drift.Added.Count > 12 ? $"\n\n{drift.Added.Count - 12} more are listed by `forebill review --since`.\n" : "\n");
        }
        if (drift is { Solved.Count: > 0 }) s.Append($"\n**It solves {drift.Solved.Count}:** {string.Join(", ", drift.Solved.Take(8).Select(f => $"{Cell(f.Title)} (`{Cell(f.Address)}`)"))}{(drift.Solved.Count > 8 ? " and more" : "")}\n");
        if (diff is { Changes.Count: > 0 })
        {
            s.Append("\n| Resource | | Before | After | Change |\n|---|---|--:|--:|--:|\n");
            foreach (var c in diff.Changes.Take(30)) s.Append($"| `{Cell(c.Address)}` | {c.Kind} | {Usd(c.Before.Expected)} | {Usd(c.After.Expected)} | {Signed(c.Delta.Expected)} |\n");
            if (diff.Changes.Count > 30) s.Append($"\n{diff.Changes.Count - 30} smaller changes are not shown.\n");
        }
        if (diff is null)
        {
            s.Append("\n| Resource | Low | Expected | High |\n|---|--:|--:|--:|\n");
            foreach (var r in e.Resources.Where(r => r.Lines.Count > 0).OrderByDescending(r => r.Total.Expected).Take(30)) s.Append($"| `{Cell(r.Resource.Address)}` | {Usd(r.Total.Low)} | {Usd(r.Total.Expected)} | {Usd(r.Total.High)} |\n");
        }
        if (fixes.Count > 0) { s.Append("\n**Ways to pay less**\n"); foreach (var f in fixes.Take(8)) s.Append($"\n- {Usd(f.Saving.Expected)} a month: `{f.Address}`, {Cell(f.Title)}. {Cell(f.Why)}"); s.Append('\n'); }
        var missing = e.NotPriced.ToList();
        if (missing.Count > 0) { s.Append($"\n**Not in this total: {missing.Count}**\n"); foreach (var r in missing.Take(20)) s.Append($"\n- `{Cell(r.Resource.Address)}`: {Cell(r.Reason!)}"); s.Append('\n'); }
        s.Append($"\n<sub>{PriceNote(e)}{(tell is { ByModel: true } ? " A language model wrote the text at the top from the facts below it." : "")}</sub>\n");
        return s.ToString();
    }

    public static string Json(Estimate e, IReadOnlyList<Fix> fixes, IReadOnlyList<Violation> violations, Comparison? diff)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            void M(string name, Money m) { w.WriteStartObject(name); w.WriteNumber("low", Math.Round(m.Low * Rate, 4)); w.WriteNumber("expected", Math.Round(m.Expected * Rate, 4)); w.WriteNumber("high", Math.Round(m.High * Rate, 4)); w.WriteEndObject(); }
            w.WriteStartObject(); w.WriteString("currency", Currency); w.WriteString("prices_published", e.PricesPublished); M("monthly", e.Total);
            if (diff is not null) { M("change", diff.Delta); w.WriteStartArray("changes"); foreach (var c in diff.Changes) { w.WriteStartObject(); w.WriteString("address", c.Address); w.WriteString("kind", c.Kind); M("before", c.Before); M("after", c.After); w.WriteEndObject(); } w.WriteEndArray(); }
            w.WriteStartArray("resources");
            foreach (var r in e.Resources)
            {
                w.WriteStartObject(); w.WriteString("address", r.Resource.Address); w.WriteString("type", r.Resource.Type); if (r.Resource.Where is { } at) { w.WriteString("file", at.File); w.WriteNumber("line", at.Line); } w.WriteString("region", r.Resource.Region); w.WriteString("state", r.State switch { State.Priced => "priced", State.Free => "free", _ => "not_priced" });
                if (r.Reason is not null) w.WriteString("reason", r.Reason);
                M("monthly", r.Total); w.WriteStartArray("lines");
                foreach (var l in r.Lines) { w.WriteStartObject(); w.WriteString("name", l.Name); w.WriteString("unit", l.Unit); w.WriteString("sku", l.Price.Sku); w.WriteNumber("unit_price", l.Price.First * Rate); w.WriteString("basis", l.Basis.ToString().ToLowerInvariant()); if (l.UsageKey is not null) w.WriteString("usage_key", l.UsageKey); M("cost", l.Cost); w.WriteEndObject(); }
                w.WriteEndArray(); w.WriteStartArray("notes"); foreach (var n in r.Notes) w.WriteStringValue(n); w.WriteEndArray(); w.WriteEndObject();
            }
            w.WriteEndArray(); w.WriteStartArray("fixes");
            foreach (var f in fixes) { w.WriteStartObject(); w.WriteString("id", f.Id); w.WriteString("check", f.Check); w.WriteString("address", f.Address); w.WriteString("how", f.Manual); w.WriteString("title", f.Title); w.WriteString("why", f.Why); w.WriteString("risk", f.Risk.ToString().ToLowerInvariant()); w.WriteBoolean("automatic", f.Edits.Count > 0); M("saving", f.Saving); w.WriteEndObject(); }
            w.WriteEndArray(); w.WriteStartArray("violations");
            foreach (var v in violations) { w.WriteStartObject(); w.WriteBoolean("blocks", v.Blocks); w.WriteString("rule", v.Rule); w.WriteString("address", v.Address); w.WriteString("message", v.Message); w.WriteEndObject(); }
            w.WriteEndArray(); w.WriteStartArray("diagnostics"); foreach (var d in e.Project.Diagnostics) { w.WriteStartObject(); w.WriteString("severity", d.Severity.ToString().ToLowerInvariant()); w.WriteString("message", d.Message); w.WriteEndObject(); } w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
