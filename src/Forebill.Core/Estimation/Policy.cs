using System.Text.RegularExpressions;
using Forebill.Hcl;

namespace Forebill.Estimation;

public sealed record Violation(bool Blocks, string Rule, string? Address, string Message);

public sealed record Change(string Address, string Kind, Money Before, Money After) { public Money Delta => After - Before; }

public sealed class Comparison
{
    public required Estimate Before { get; init; }
    public required Estimate After { get; init; }
    public required List<Change> Changes { get; init; }
    public Money Delta => After.Total - Before.Total;

    public static Comparison Of(Estimate before, Estimate after)
    {
        var a = before.Resources.ToDictionary(r => r.Resource.Address); var b = after.Resources.ToDictionary(r => r.Resource.Address);
        var list = new List<Change>();
        foreach (var key in a.Keys.Union(b.Keys))
        {
            var x = a.GetValueOrDefault(key); var y = b.GetValueOrDefault(key);
            var (m, n) = (x?.Total ?? default, y?.Total ?? default);
            if (m == n) continue;
            list.Add(new(key, x is null ? "added" : y is null ? "removed" : "changed", m, n));
        }
        return new() { Before = before, After = after, Changes = [.. list.OrderByDescending(c => Math.Abs(c.Delta.Expected))] };
    }
}

public static class Policy
{
    public static List<Violation> Check(Estimate e, Config c, Comparison? diff = null)
    {
        var list = new List<Violation>();
        if (c.Budget is { } b)
        {
            decimal Pick(Money m) => b.UseHigh ? m.High : m.Expected;
            string which = b.UseHigh ? "high" : "expected";
            if (Pick(e.Total) > b.Monthly) list.Add(new(b.Block, "budget", null, $"The {which} monthly cost is {Report.Usd(Pick(e.Total))}, above the budget of {Report.Usd(b.Monthly.Value)}."));
            if (diff is not null)
            {
                decimal up = Pick(diff.After.Total) - Pick(diff.Before.Total), from = Pick(diff.Before.Total);
                if (up > b.Increase) list.Add(new(b.Block, "budget", null, $"This change adds {Report.Usd(up)} a month, above the limit of {Report.Usd(b.Increase.Value)}."));
                if (from > 0 && up / from * 100 > b.IncreasePercent) list.Add(new(b.Block, "budget", null, $"This change adds {up / from * 100:0.#}%, above the limit of {b.IncreasePercent:0.#}%."));
            }
            if (e.NotPriced.Any()) list.Add(new(false, "budget", null, $"{e.NotPriced.Count()} resources have no price, so the budget check does not include them."));
        }
        foreach (var r in e.Resources.Select(x => x.Resource))
        {
            if (c.Regions.Count > 0 && r.Type.StartsWith("aws_") && !c.Regions.Contains(r.Region)) list.Add(new(true, "regions", r.Address, $"Region {r.Region} is not allowed."));
            foreach (var d in c.Deny.Where(d => d.Type == r.Type || d.Type == "*"))
            {
                var v = r.Get(d.Attribute);
                if (v is null) continue;
                if (v is Unknown u) { list.Add(new(false, d.Name, r.Address, $"{d.Attribute} is not known, so this rule was not checked: {u.Reason}")); continue; }
                bool hit;
                try { hit = d.Matches.IsMatch(Evaluator.Text(v)); } catch (RegexMatchTimeoutException) { list.Add(new(true, d.Name, r.Address, "The pattern took too long to check.")); continue; }
                if (hit) list.Add(new(d.Block, d.Name, r.Address, d.Message ?? $"{d.Attribute} = {Evaluator.Text(v)} is not allowed."));
            }
        }
        foreach (var x in c.RequiredTags.Count == 0 ? [] : e.Resources.Where(x => x.Lines.Count > 0 && x.Resource.Type != "aws_autoscaling_group"))
        {
            var tags = x.Resource.Get("tags"); var all = x.Resource.Get("tags_all");
            if (tags is Unknown) { list.Add(new(false, "tags", x.Resource.Address, "Tags are not known, so they were not checked.")); continue; }
            var have = Evaluator.Pairs(tags).Concat(Evaluator.Pairs(all)).Select(p => Evaluator.Text(p.Key)).Concat(e.Project.DefaultTags).ToHashSet();
            var missing = c.RequiredTags.Where(t => !have.Contains(t)).ToList();
            if (missing.Count > 0) list.Add(new(c.TagsBlock, "tags", x.Resource.Address, $"Missing tags: {string.Join(", ", missing)}."));
        }
        return [.. list.OrderByDescending(v => v.Blocks)];
    }
}
