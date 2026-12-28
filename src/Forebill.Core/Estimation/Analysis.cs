using Forebill.Hcl;
using Forebill.Loading;
using Forebill.Pricing;

namespace Forebill.Estimation;

/// <summary>Questions about the future that a plain estimate does not answer.</summary>
public static class Analysis
{
    // ---- growth
    public sealed record GrowthStep(decimal Factor, decimal Total, decimal? PerUser, IReadOnlyList<string> AtLimit);

    /// <summary>
    /// The bill when traffic grows. Lines that depend on usage grow with it and pass through volume tiers. Machines grow only up to the
    /// limit in the code, and everything else stays as it is.
    /// </summary>
    public static List<GrowthStep> Grow(Estimate e, IEnumerable<decimal> factors, decimal? users = null) => [.. factors.Select(f =>
    {
        decimal total = 0; var full = new List<string>();
        foreach (var r in e.Resources)
            foreach (var l in r.Lines)
            {
                decimal q = l.Quantity.Expected;
                if (l.UsageKey is "instances" or "tasks" or "pods" or "acu" || l.Basis == Basis.Scaling)
                {
                    decimal want = q * f; q = l.Basis == Basis.Scaling ? Math.Clamp(want, l.Quantity.Low, l.Quantity.High) : q;
                    if (want > l.Quantity.High && l.Quantity.High > l.Quantity.Low) full.Add(r.Resource.Address);
                }
                else if (l.UsageKey is not null and not "duration_ms") q *= f;
                else if (l.UsageKey == "duration_ms") q *= f; // The number of requests is part of this quantity.
                total += l.Price.Cost(q);
            }
        return new GrowthStep(f, total, users is > 0 ? total / (users * f) : null, [.. full.Distinct()]);
    })];

    // ---- regions
    public sealed record RegionCost(string Region, Money Total, int Missing);

    /// <summary>The same project in every region of the same cloud that has prices.</summary>
    public static List<RegionCost> Regions(Project project, Config config, IEnumerable<string>? regions = null)
    {
        var list = new List<RegionCost>();
        var clouds = project.Resources.Where(r => r.Region != "").Select(r => Clouds.Of(r.Region)).Distinct().ToList();
        if (clouds.Count != 1) return list;
        foreach (var region in regions ?? PriceBook.ShippedRegions)
        {
            if (Clouds.Of(region) != clouds[0] || PriceBook.ForRegion(region) is null) continue;
            var moved = new Project(); moved.Resources.AddRange(project.Resources.Select(r => { var c = r.With([]); c.Region = region; return c; })); 
            var e = Estimator.Run(moved, config); list.Add(new(region, e.Total, e.NotPriced.Count()));
        }
        return [.. list.OrderBy(r => r.Missing).ThenBy(r => r.Total.Expected)];
    }

    // ---- commitments
    public sealed record Commitment(string Address, string Name, decimal Units, decimal OnDemand, decimal Committed, decimal MonthsToPayBack)
    {
        public decimal Saving => OnDemand - Committed;
    }

    /// <summary>
    /// What a one-year commitment without upfront payment would save, for the machines that run even at the lowest point. A commitment for
    /// capacity that is sometimes off is a loss, so nothing above that point is offered.
    /// </summary>
    public static List<Commitment> Commitments(Estimate e, Config config)
    {
        var list = new List<Commitment>();
        foreach (var r in e.Resources.Where(r => config.ScheduleOf(r.Resource) is null && config.IsProduction(r.Resource)))
            foreach (var l in r.Lines.Where(l => l.Unit == "hours" && l.Quantity.Low >= Estimator.Hours * 0.999m))
            {
                if (PriceBook.ForRegion(r.Resource.Region)?.Find("ri1/" + l.Price.Key) is not { } ri || ri.First >= l.Price.First || l.Price.Sku == "forebill.hcl") continue;
                decimal units = Math.Floor(l.Quantity.Low / Estimator.Hours + 0.001m);
                // An agreement percentage applies to both prices only for savings plans; the list price is used here so the saving is never too high.
                decimal now = Math.Min(l.Price.First, PriceBook.ForRegion(r.Resource.Region)!.Find(l.Price.Key)?.First ?? l.Price.First) * units * Estimator.Hours, then = ri.First * units * Estimator.Hours;
                if (then < now) list.Add(new(r.Resource.Address, l.Name, units, now, then, then / now * 12));
            }
        return [.. list.OrderByDescending(c => c.Saving)];
    }

    // ---- fit a budget
    public sealed record FitResult(bool Reached, decimal Before, decimal After, IReadOnlyList<Fix> Steps);

    /// <summary>The least risky set of changes that brings the expected cost under a target.</summary>
    public static FitResult Fit(Estimate e, Config config, decimal target, IReadOnlyDictionary<string, string>? files = null)
    {
        decimal before = e.Total.Expected, now = before; var picked = new List<Fix>();
        decimal Total(IEnumerable<Fix> f) => Estimator.Run(Fixes.Apply(e.Project, f), config).Total.Expected;
        foreach (var f in Fixes.Find(e, config, files).OrderBy(f => f.Risk).ThenByDescending(f => f.Saving.Expected))
        {
            if (now <= target) break;
            // A riskier choice for the same setting replaces an earlier one only when it is still needed and saves more.
            var next = picked.Where(p => !p.Conflicts(f)).Append(f).ToList();
            decimal total = Total(next); if (total >= now) continue;
            picked = next; now = total;
        }
        // The last step may have made earlier, riskier ones unnecessary.
        if (now <= target)
            foreach (var f in picked.OrderByDescending(f => f.Risk).ThenBy(f => f.Saving.Expected).ToList())
                if (Total(picked.Where(p => p != f)) is var without && without <= target) { picked.Remove(f); now = without; }
        return new(now <= target, before, now, picked);
    }

    // ---- the worst bill
    public sealed record Exposed(string Address, string Name, decimal? Most, string Why);

    /// <summary>The highest cost that the code allows, and the parts that the code does not limit at all.</summary>
    public static (decimal Limited, List<Exposed> Items) Exposure(Estimate e)
    {
        decimal limited = 0; var items = new List<Exposed>();
        foreach (var r in e.Resources)
        {
            if (r.Resource.Type == "aws_lambda_function" && r.Lines.Count > 0)
            {
                decimal? own = Evaluator.Num(r.Resource.Get("reserved_concurrent_executions")) is >= 0 and var k ? k : null; decimal runs = own ?? 1000, gb = (Evaluator.Num(r.Resource.Get("memory_size")) ?? 128) / 1024;
                if (r.Lines.FirstOrDefault(l => l.Price.Key.StartsWith("lambda/gbs/")) is { } run)
                {
                    decimal most = run.Price.Cost(runs * gb * Estimator.Hours * 3600); limited += most;
                    items.Add(new(r.Resource.Address, "Run time", most, own is null ? "No limit in the code. This is the cost if it fills the usual account limit of 1,000 runs at once, all month." : $"All {own:0} allowed runs at once, all month."));
                    continue;
                }
            }
            foreach (var l in r.Lines)
            {
                if (l.Basis is Basis.Code || l.UsageKey is null && l.Basis is Basis.Scaling) { limited += l.Cost.High; if (l.Cost.High > l.Cost.Expected * 1.5m && l.Cost.High - l.Cost.Expected > 1) items.Add(new(r.Resource.Address, l.Name, l.Cost.High, "The scaling limit in the code.")); }
                else if (l.UsageKey is "instances" or "tasks" or "pods" or "acu") { limited += l.Cost.High; if (l.Cost.High - l.Cost.Expected > 1) items.Add(new(r.Resource.Address, l.Name, l.Cost.High, "The scaling limit in the code.")); }
                else if (l.Price.First > 0) items.Add(new(r.Resource.Address, l.Name, null, "Nothing in the code limits this."));
            }
        }
        return (limited, [.. items.OrderByDescending(i => i.Most ?? -1)]);
    }

    // ---- price rises that are already known
    public sealed record Rise(DateOnly From, string Address, string What, decimal PerMonth);

    /// <summary>Dates on which the same code starts to cost more, because a version leaves standard support.</summary>
    public static List<Rise> Calendar(Project project, Config config, int months = 24)
    {
        var list = new List<Rise>(); var keep = config.Today;
        try
        {
            var dates = Lifecycle.All.Select(v => (v.Name, v.Ends, What: "leaves standard support")).Concat(Lifecycle.All.Where(v => v.Engine != "eks").Select(v => (v.Name, Ends: v.Ends.AddYears(2), What: "starts its third year of extended support")));
            foreach (var life in dates.Where(v => v.Ends > keep && v.Ends <= keep.AddMonths(months)).OrderBy(v => v.Ends))
            {
                config.Today = life.Ends.AddDays(-1); var before = Estimator.Run(project, config).Resources;
                config.Today = life.Ends.AddDays(1); var after = Estimator.Run(project, config).Resources;
                for (int i = 0; i < after.Count; i++)
                    if (after[i].Total.Expected - before[i].Total.Expected is > 0.005m and var up && list.All(x => x.From != life.Ends.AddDays(1) || x.Address != after[i].Resource.Address)) list.Add(new(life.Ends.AddDays(1), after[i].Resource.Address, $"{life.Name} {life.What}", up));
            }
        }
        finally { config.Today = keep; }
        return list;
    }

    // ---- the next months
    public sealed record Month(DateOnly First, decimal Total, decimal Growth, IReadOnlyList<string> Events);

    /// <summary>The bill of each coming month, with traffic that grows by a percentage a month and the price rises that are already known.</summary>
    public static List<Month> Forecast(Project project, Config config, int months = 12, decimal growPercent = 0)
    {
        var list = new List<Month>(); var keep = config.Today; decimal factor = 1; var full = new HashSet<string>();
        try
        {
            var rises = Calendar(project, config, months + 1); var first = new DateOnly(keep.Year, keep.Month, 1);
            for (int i = 1; i <= months; i++)
            {
                var day = first.AddMonths(i); config.Today = day; var step = Grow(Estimator.Run(project, config), [factor])[0];
                var events = rises.Where(r => r.From > day.AddMonths(-1) && r.From <= day).Select(r => $"{r.Address}: {r.What}").ToList();
                events.AddRange(step.AtLimit.Where(full.Add).Select(a => $"{a}: reaches the scaling limit"));
                list.Add(new(day, step.Total, factor, events)); factor *= 1 + growPercent / 100;
            }
        }
        finally { config.Today = keep; }
        return list;
    }

    // ---- try a value without changing the code
    public sealed record Trial(string Label, Estimate Estimate);

    /// <summary>
    /// Prices other values for settings, such as "aws_instance.web.instance_type=m7g.large". A list of values separated by commas gives one
    /// result for each. The address may leave out instance keys, or name all resources of a type: "aws_ebs_volume.*.type=gp3".
    /// </summary>
    public static List<Trial> Try(Project project, Config config, IReadOnlyList<string> sets)
    {
        var fixedOnes = new List<(string, string, object?)>(); (string Text, List<(string Address, string Path)> At, string[] Values)? many = null;
        foreach (var set in sets)
        {
            int eq = set.IndexOf('='); if (eq < 1 || eq == set.Length - 1) throw new ArgumentException($"{set} is not a setting. Write <address>.<setting>=<value>");
            string left = set[..eq].Trim(); var values = set[(eq + 1)..].Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries); var at = new List<(string, string)>();
            foreach (var r in project.Resources)
                if (new[] { r.Address, r.Declaration, r.Type + ".*" }.FirstOrDefault(n => left.StartsWith(n + ".", StringComparison.Ordinal)) is { } name) at.Add((r.Address, Indexed(r, left[(name.Length + 1)..])));
            if (at.Count == 0) throw new ArgumentException($"no resource matches {left}");
            if (values.Length > 1) { if (many is not null) throw new ArgumentException("only one setting can have more than one value"); many = (left, at, values); }
            else fixedOnes.AddRange(at.Select(a => (a.Item1, a.Item2, Value(values[0]))));
        }
        Trial Run(string label, IEnumerable<(string, string, object?)> changes) => new(label, Estimator.Run(Fixes.Apply(project, [new("", "", "", "", Risk.Safe, default, [], null, [.. changes])]), config));
        return many is { } m ? [.. m.Values.Select(v => Run(v, fixedOnes.Concat(m.At.Select(a => (a.Address, a.Path, Value(v))))))] : [Run(string.Join(", ", sets.Select(s => s[(s.IndexOf('=') + 1)..])), fixedOnes)];
    }

    static object? Value(string s) => s switch { "true" => true, "false" => false, "null" => null, _ when decimal.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) => n, _ => s };

    /// <summary>Lets people write root_block_device.volume_type for the first block of that name.</summary>
    static string Indexed(Resource r, string path)
    {
        string done = "";
        foreach (var part in path.Split('.')) { if (done != "" && r.Get(done) is List<object?> && !int.TryParse(part, out _)) done += ".0"; done += (done == "" ? "" : ".") + part; }
        return done;
    }

    // ---- totals by module, service or tag
    public static List<(string Name, Money Total)> Group(Estimate e, string by) => [.. e.Resources.Where(r => r.Lines.Count > 0).GroupBy(r => by switch
    {
        "module" => Resource.StripKeys(r.Resource.Address) is var a && a.LastIndexOf(".module.", StringComparison.Ordinal) is var _ && a.StartsWith("module.") ? string.Join('.', a.Split('.')[..^2]) : "(root)",
        "service" => r.Resource.Type, "region" => r.Resource.Region, "file" => r.Resource.Where?.File ?? "(plan)",
        _ when by.StartsWith("tag:") => r.Resource.Get((r.Resource.Type.StartsWith("google_") ? "labels." : "tags.") + by[4..]) is { } v and not Unknown ? Evaluator.Text(v) : "(no tag)",
        _ => throw new ArgumentException("group by module, service, region, file or tag:<name>"),
    }).Select(g => (g.Key, g.Aggregate(default(Money), (m, r) => m + r.Total))).OrderByDescending(g => g.Item2.Expected)];
}
