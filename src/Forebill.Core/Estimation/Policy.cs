using System.Text.RegularExpressions;
using Forebill.Hcl;
using Forebill.Loading;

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
    public static List<Violation> Check(Estimate e, Config c, Comparison? diff = null, IReadOnlyList<Fix>? fixes = null, IReadOnlyDictionary<string, string>? files = null)
    {
        var list = new List<(Violation V, Resource? R)>();
        void Add(bool block, string rule, Resource? r, string message) => list.Add((new(block, rule, r?.Address, message), r));
        var old = diff?.Before.Resources.Select(r => r.Resource.Address).ToHashSet();
        // Rules for new resources never stop work on what is already running.
        bool Applies(RuleScope s, Resource r) => (!s.OnlyNew || old?.Contains(r.Address) != true) && (s.Production is not { } p || p == c.IsProduction(r));

        foreach (var b in c.Budgets) CheckBudget(b, e, diff, Add);
        foreach (var r in e.Resources.Select(x => x.Resource))
        {
            bool global = r.Region == "" || r.Type is "aws_route53_zone" or "aws_cloudfront_distribution" or "aws_route53_health_check" || r.Type.StartsWith("aws_iam_") || r.Type.StartsWith("k8s_") || !r.Type.Contains('_');
            if (c.Regions.Count > 0 && !global && !c.Regions.Contains(r.Region)) Add(true, "regions", r, $"Region {r.Region} is not allowed.");
            foreach (var d in c.Deny.Where(d => (d.Type == "*" || Config.Matches(d.Type, r.Type)) && Applies(d.For, r)))
            {
                // "region" is not always written on the resource, but it is always known.
                var v = r.Get(d.Attribute) ?? (d.Attribute == "region" ? r.Region : null);
                if (v is null) continue;
                if (v is Unknown u) { Add(false, d.Name, r, $"{d.Attribute} is not known, so this rule was not checked: {u.Reason}"); continue; }
                bool hit;
                try { hit = d.Matches.IsMatch(d.Attribute is "instance_type" or "instance_class" or "size" && d.Matches.ToString().Contains(':') ? $"{r.Region}:{Evaluator.Text(v)}" : Evaluator.Text(v)); } catch (RegexMatchTimeoutException) { Add(true, d.Name, r, "The pattern took too long to check."); continue; }
                if (hit != d.Allow) Add(d.Block, d.Name, r, d.Message ?? $"{d.Attribute} = {Evaluator.Text(v)} is not allowed.");
            }
        }
        if (c.RequiredTags.Count + c.TagValues.Count > 0) Tags(e, c, Applies, Add);
        foreach (var f in fixes ?? [])
        {
            var rule = c.Checks.LastOrDefault(k => k.Id == f.Check) ?? c.Checks.LastOrDefault(k => k.Id == "*");
            if (rule?.Block is not { } block) continue;
            foreach (var r in f.Changes.Select(x => x.Address).Distinct().Select(a => e.Project.Resources.First(r => r.Address == a)).Where(r => Applies(rule.For, r)).Take(1))
                Add(block, f.Check, r, rule.Message ?? $"{f.Title} would save {Report.Usd(f.Saving.Expected)} a month. {f.Why}");
        }
        // Checks other than cost become rules only when they are named, so "*" keeps its old meaning.
        if (fixes is not null && c.Checks.Any(k => k.Block is not null && Fixes.Improvements.ContainsKey(k.Id)))
            foreach (var f in Fixes.Improve(e, c, files))
                if (c.Checks.LastOrDefault(k => k.Id == f.Check) is { Block: { } level } rule)
                {
                    var at = e.Project.Resources.FirstOrDefault(r => r.Declaration == f.Address);
                    if (at is null || Applies(rule.For, at)) list.Add((new(level, f.Check, at?.Address, rule.Message ?? $"{(at is null ? f.Address + ": " : "")}{f.Title}. {f.Why}"), at));
                }
        foreach (var x in c.Exemptions.Where(x => x.Until < c.Today)) Add(false, "ignore", null, $"The exception for {x.Match} ended on {x.Until:yyyy-MM-dd} and no longer counts: {x.Reason}");
        return [.. list.Where(x => !Exempt(c, x.V.Rule, x.R)).Select(x => x.V).OrderByDescending(v => v.Blocks)];
    }

    /// <summary>The settings with one more accepted risk. The reason stays in the repository, next to the code.</summary>
    public static string Accept(string settings, Fix f, string reason, DateOnly? until)
    {
        static string Q(string s) => "\"" + System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim().Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("${", "$${").Replace("%{", "%%{") + "\"";
        if (reason.Trim().Length < 5) throw new ArgumentException("write a reason, so that others understand it later");
        return $"{settings.TrimEnd()}{(settings.Trim() == "" ? "" : "\n\n")}ignore {Q(f.Address)} {{\n  rule   = {Q(f.Check)}\n  reason = {Q(reason)}\n{(until is { } d ? $"  until  = \"{d:yyyy-MM-dd}\"\n" : "")}}}\n";
    }

    public static bool Exempt(Config c, string rule, Resource? r) => r is not null && c.Exemptions.Any(x => !(x.Until < c.Today) && (x.Rule is null || x.Rule == rule) && Config.Matches(x.Match, r));

    static bool Within(Budget b, Resource r) =>
        (b.Match is null || Config.Matches(b.Match, r)) && (b.Module is null || Resource.StripKeys(r.Address).StartsWith($"module.{b.Module}.", StringComparison.Ordinal))
        && (b.Tag is null || r.Get("tags." + b.Tag[..b.Tag.IndexOf('=')]) is { } v and not Unknown && Evaluator.Text(v) == b.Tag[(b.Tag.IndexOf('=') + 1)..]);

    static void CheckBudget(Budget b, Estimate e, Comparison? diff, Action<bool, string, Resource?, string> add)
    {
        bool part = b.Match is not null || b.Module is not null || b.Tag is not null;
        Money Sum(Estimate x) => part ? x.Resources.Where(r => Within(b, r.Resource)).Aggregate(default(Money), (a, r) => a + r.Total) : x.Total;
        decimal Pick(Money m) => b.UseHigh ? m.High : m.Expected;
        string which = b.UseHigh ? "high" : "expected", rule = b.Name is null ? "budget" : $"budget {b.Name}"; var now = Pick(Sum(e));
        if (now > b.Monthly) add(b.Block, rule, null, $"The {which} monthly cost is {Report.Usd(now)}, above the budget of {Report.Usd(b.Monthly.Value)}.");
        if (diff is not null)
        {
            decimal from = Pick(Sum(diff.Before)), up = now - from;
            if (up > b.Increase) add(b.Block, rule, null, $"This change adds {Report.Usd(up)} a month, above the limit of {Report.Usd(b.Increase.Value)}.");
            if (from > 0 && up / from * 100 > b.IncreasePercent) add(b.Block, rule, null, $"This change adds {up / from * 100:0.#}%, above the limit of {b.IncreasePercent:0.#}%.");
        }
        int missing = e.NotPriced.Count(r => !part || Within(b, r.Resource));
        if (missing > 0) add(false, rule, null, missing == 1 ? "1 resource has no price, so the budget check does not include it." : $"{missing} resources have no price, so the budget check does not include them.");
        if (part && !e.Resources.Any(r => Within(b, r.Resource))) add(false, rule, null, "No resource belongs to this budget.");
    }

    static void Tags(Estimate e, Config c, Func<RuleScope, Resource, bool> applies, Action<bool, string, Resource?, string> add)
    {
        foreach (var x in e.Resources.Where(x => (c.TagTypes.Count > 0 ? c.TagTypes.Any(t => Config.Matches(t, x.Resource.Type)) : x.Lines.Count > 0 && x.Resource.Type != "aws_autoscaling_group") && applies(c.TagScope, x.Resource)))
        {
            var r = x.Resource; string name = r.Type.StartsWith("google_") ? "labels" : "tags";
            var tags = r.Get(name);
            if (tags is Unknown) { add(false, "tags", r, "Tags are not known, so they were not checked."); continue; }
            var have = Evaluator.Pairs(tags).Concat(Evaluator.Pairs(r.Get(name + "_all"))).GroupBy(p => Evaluator.Text(p.Key)).ToDictionary(g => g.Key, g => g.Last().Value);
            var missing = c.RequiredTags.Where(t => !have.ContainsKey(t) && !e.Project.DefaultTags.Contains(t)).ToList();
            if (missing.Count > 0) add(c.TagsBlock, "tags", r, $"Missing tags: {string.Join(", ", missing)}.");
            foreach (var (key, rx) in c.TagValues)
                if (have.TryGetValue(key, out var v) && v is not Unknown && !rx.IsMatch(Evaluator.Text(v))) add(c.TagsBlock, "tags", r, $"Tag {key} = {Evaluator.Text(v)} is not an allowed value.");
        }
    }
}
