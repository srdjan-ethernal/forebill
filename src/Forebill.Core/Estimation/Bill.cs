using System.Globalization;
using System.Text;

namespace Forebill.Estimation;

/// <summary>
/// Learns from a real bill. It reads the AWS Cost and Usage Report and the FOCUS format (AWS, Azure, Google Cloud), as CSV. The bill names
/// the same SKUs as the price list, so the two can be compared line by line.
/// </summary>
public static class RealBill
{
    public sealed record Item(string Sku, string Service, string Resource, decimal Quantity, decimal Paid, decimal List);
    public sealed record Learned(string Address, string Declaration, string Key, decimal Assumed, decimal Real);
    public sealed record Result(decimal Paid, decimal List, decimal Months, IReadOnlyList<Learned> Usage, IReadOnlyList<(string Service, decimal Paid)> NotInCode, decimal Matched)
    {
        public decimal Discount => List > 0 ? Math.Max(0, (List - Paid) / List * 100) : 0;
    }

    public static (List<Item> Items, decimal Months) Read(TextReader r)
    {
        var head = Row(r) ?? throw new FormatException("the bill is empty");
        var at = head.Select((h, i) => (h.Trim('\uFEFF').Replace("_", "").Replace("/", "").ToLowerInvariant(), i)).GroupBy(x => x.Item1).ToDictionary(g => g.Key, g => g.First().i);
        int Col(params string[] names) => names.Where(at.ContainsKey).Select(n => at[n]).DefaultIfEmpty(-1).First();
        int sku = Col("productsku", "skuid"), qty = Col("lineitemusageamount", "consumedquantity", "pricingquantity"), paid = Col("effectivecost", "lineitemunblendedcost", "billedcost"), list = Col("listcost", "pricingpublicondemandcost"), service = Col("servicename", "lineitemproductcode"), res = Col("resourceid", "lineitemresourceid"), day = Col("lineitemusagestartdate", "chargeperiodstart"), kind = Col("lineitemlineitemtype", "chargecategory");
        if (sku < 0 || qty < 0 || paid < 0) throw new FormatException("this is not a bill in a known format. Use a CSV from AWS Cost and Usage Reports or a FOCUS export, with columns for the SKU, quantity and cost");
        var sums = new Dictionary<(string, string, string), (decimal Q, decimal P, decimal L)>(); DateTime? first = null, last = null;
        while (Row(r) is { } c)
        {
            string G(int i) => i >= 0 && i < c.Count ? c[i] : "";
            decimal N(int i) => decimal.TryParse(G(i), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
            if (kind >= 0 && G(kind) is not ("Usage" or "DiscountedUsage" or "SavingsPlanCoveredUsage" or "")) continue;
            if (DateTime.TryParse(G(day), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)) { if (first is null || d < first) first = d; if (last is null || d > last) last = d; }
            var key = (G(sku), G(service), G(res)); var s = sums.GetValueOrDefault(key);
            sums[key] = (s.Q + N(qty), s.P + N(paid), s.L + (list >= 0 ? N(list) : N(paid)));
        }
        decimal months = first is null || last is null ? 1 : Math.Max(1m / 30, (decimal)((last.Value.Date - first.Value.Date).TotalDays + 1) / 30.4m);
        return ([.. sums.Select(s => new Item(s.Key.Item1, s.Key.Item2, s.Key.Item3, s.Value.Q, s.Value.P, s.Value.L))], months);
    }

    public static Result Compare(Estimate e, IReadOnlyList<Item> bill, decimal months)
    {
        var bySku = bill.Where(b => b.Sku != "").GroupBy(b => b.Sku).ToDictionary(g => g.Key, g => (Q: g.Sum(b => b.Quantity) / months, P: g.Sum(b => b.Paid) / months));
        var lines = e.Resources.SelectMany(r => r.Lines.Select(l => (r, l))).ToList(); var learned = new List<Learned>();
        foreach (var g in lines.GroupBy(x => x.l.Price.Sku))
        {
            if (!bySku.TryGetValue(g.Key, out var real)) continue;
            decimal guess = g.Sum(x => x.l.Quantity.Expected); if (guess <= 0) continue;
            // Several resources can share a SKU. Their share of the estimate decides how the real amount is divided.
            foreach (var (r, l) in g.Where(x => x.l.Basis == Basis.Assumed && x.l.UsageKey is not null and not "duration_ms"))
                if (UsageDefaults.For(r.Resource.Type, l.UsageKey!) is { Value.Expected: > 0 } d)
                    learned.Add(new(r.Resource.Address, r.Resource.Declaration, l.UsageKey!, d.Value.Expected, Math.Round(d.Value.Expected * real.Q / guess, 3)));
        }
        var known = lines.Select(x => x.l.Price.Sku).ToHashSet();
        var other = bill.Where(b => !known.Contains(b.Sku) && b.Paid > 0).GroupBy(b => b.Service == "" ? b.Sku : b.Service).Select(g => (g.Key, g.Sum(b => b.Paid) / months)).Where(g => g.Item2 >= 0.01m).OrderByDescending(g => g.Item2).ToList();
        return new(bill.Sum(b => b.Paid) / months, bill.Sum(b => b.List) / months, months, [.. learned.DistinctBy(l => (l.Address, l.Key))], other, bySku.Where(b => known.Contains(b.Key)).Sum(b => b.Value.P));
    }

    /// <summary>The result as blocks for forebill.hcl.</summary>
    public static string ToConfig(Result r)
    {
        var s = new StringBuilder("# Learned from a real bill\n"); var c = CultureInfo.InvariantCulture;
        if (r.Discount >= 1) s.Append(c, $"discount \"aws\" {{\n  percent_off = {r.Discount:0.#}\n}}\n\n");
        foreach (var g in r.Usage.GroupBy(u => u.Address)) { s.Append(c, $"usage \"{g.Key.Replace("\"", "\\\"")}\" {{\n"); foreach (var u in g) s.Append(c, $"  {u.Key} = {u.Real:0.###}\n"); s.Append("}\n\n"); }
        return s.ToString();
    }

    static List<string>? Row(TextReader r)
    {
        int ch = r.Read(); if (ch < 0) return null;
        var row = new List<string>(); var cell = new StringBuilder(); bool quoted = false;
        for (; ch >= 0; ch = r.Read())
        {
            char c = (char)ch;
            if (quoted) { if (c != '"') cell.Append(c); else if (r.Peek() == '"') { cell.Append('"'); r.Read(); } else quoted = false; }
            else if (c == '"') quoted = true;
            else if (c == ',') { row.Add(cell.ToString()); cell.Clear(); }
            else if (c == '\n') break;
            else if (c != '\r') cell.Append(c);
        }
        row.Add(cell.ToString()); return row;
    }
}
