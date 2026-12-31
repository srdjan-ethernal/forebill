using Forebill.Hcl;
using Forebill.Loading;
using Forebill.Pricing;

namespace Forebill.Estimation;

public enum Risk
{
    /// <summary>Same performance, no restart, no data loss.</summary>
    Safe,
    /// <summary>Works after a check, such as a restart window or an ARM build.</summary>
    Check,
    /// <summary>Changes what the system guarantees. A person has to decide.</summary>
    Decide,
}

public sealed record Edit(string File, int Line, int Start, int End, string Old, string New);

/// <summary>One proposal. The saving is never a rule of thumb: the changed code is priced again.</summary>
public sealed record Fix(string Id, string Address, string Title, string Why, Risk Risk, Money Saving, IReadOnlyList<Edit> Edits, string? Manual, IReadOnlyList<(string Address, string Path, object? Value)> Changes)
{
    public Area Area { get; init; }
    /// <summary>The change also costs something for each GB or each machine that is used later.</summary>
    public bool Metered { get; init; }
    /// <summary>The name of the check that found it, see "forebill checks".</summary>
    public string Check => Area != Area.Cost ? Id[(Id.LastIndexOf('/') + 1)..] : Fixes.Catalog.Keys.OrderByDescending(k => k.Length).FirstOrDefault(k => Id[(Id.LastIndexOf('/') + 1)..].StartsWith(k, StringComparison.Ordinal)) ?? "";
    /// <summary>Fixes that touch the same setting exclude each other, and so do two kinds of the same step such as "newer" and "arm".</summary>
    public bool Conflicts(Fix other) => Changes.Any(c => other.Changes.Any(o => o.Address == c.Address && (o.Path == c.Path || o.Path == "_removed" || c.Path == "_removed")));
}

public static partial class Fixes
{
    sealed record Idea(string Kind, string Title, string Why, Risk Risk, List<(string Path, object? Value)> Changes, string? ByHand = null);

    public static List<Fix> Find(Estimate estimate, Config? config = null, IReadOnlyDictionary<string, string>? files = null)
    {
        config ??= new();
        var result = new List<Fix>();
        var costs = estimate.Resources.ToDictionary(r => r.Resource.Address, r => r.Total);
        foreach (var group in estimate.Project.Resources.GroupBy(r => r.Declaration))
        {
            var ideas = group.SelectMany(r => Ideas(r, estimate.Project, config).Concat(PriceBook.ForRegion(r.Region) is { } book ? MoreIdeas(r, estimate.Project, config, book) : []).Select(i => (r, i)))
                .Where(x => !Policy.Exempt(config, Catalog.Keys.OrderByDescending(k => k.Length).First(k => x.i.Kind.StartsWith(k)), x.r)).GroupBy(x => x.i.Kind);
            foreach (var g in ideas)
            {
                var list = g.ToList();
                var changes = list.SelectMany(x => x.i.Changes.Select(c => (x.r.Address, c.Path, c.Value))).ToList();
                var saving = Saving(estimate.Project, changes, costs, config);
                if (saving.Expected < 0.01m || saving.Low < 0) continue;
                var (edits, manual) = Edits([.. list.Select(x => (x.r, x.i))], group.Count(), files);
                var first = list[0].i;
                result.Add(new($"{group.Key}/{g.Key}", group.Key, first.Title, first.Why, first.Risk, saving, edits, manual, changes));
            }
        }
        // Two choices for the same setting: keep the cheaper of equal risk, show the rest.
        return [.. result.OrderByDescending(f => f.Saving.Expected).ThenBy(f => f.Risk)];
    }

    /// <summary>The largest set of fixes up to a risk level that do not exclude each other.</summary>
    public static List<Fix> Pick(IEnumerable<Fix> fixes, Risk upTo)
    {
        var picked = new List<Fix>();
        foreach (var f in fixes.Where(f => f.Risk <= upTo).OrderBy(f => f.Risk).ThenByDescending(f => f.Saving.Expected))
            if (!picked.Any(p => p.Conflicts(f))) picked.Add(f);
        return picked;
    }

    public static Project Apply(Project project, IEnumerable<Fix> fixes)
    {
        var byAddress = fixes.SelectMany(f => f.Changes).GroupBy(c => c.Address).ToDictionary(g => g.Key, g => g.Select(c => (c.Path, c.Value)));
        var next = new Project();
        next.Resources.AddRange(project.Resources.Select(r => byAddress.TryGetValue(r.Address, out var c) ? r.With(c) : r));
        next.Diagnostics.AddRange(project.Diagnostics);
        return next;
    }

    static Money Saving(Project project, List<(string Address, string Path, object? Value)> changes, Dictionary<string, Money> costs, Config config)
    {
        var changed = Apply(project, [new("", "", "", "", Risk.Safe, default, [], null, changes)]);
        var touched = changes.Select(c => Resource.StripKeys(c.Address)).ToHashSet();
        Money before = default, after = default;
        foreach (var r in changed.Resources)
        {
            // Groups and services take their size from another resource, so they are priced again too.
            if (!touched.Contains(r.Declaration) && r.Type is not ("aws_autoscaling_group" or "aws_eks_node_group" or "aws_ecs_service" or "aws_instance" or "aws_rds_cluster_instance" or "aws_db_instance" or "google_compute_instance_group_manager" or "google_compute_region_instance_group_manager")) continue;
            before += costs[r.Address]; after += Estimator.Price(changed, r, config).Total;
        }
        return before - after;
    }

    static readonly Dictionary<string, string[]> SameChip = new() { ["t2"] = ["t3"], ["m3"] = ["m6a"], ["m4"] = ["m6a"], ["m5"] = ["m6a"], ["c4"] = ["c6a"], ["c5"] = ["c6a"], ["r4"] = ["r6a"], ["r5"] = ["r6a"], ["t3"] = ["t3a"] };
    static readonly Dictionary<string, string[]> Arm = new()
    {
        ["t2"] = ["t4g"], ["t3"] = ["t4g"], ["t3a"] = ["t4g"],
        ["m4"] = ["m7g", "m6g"], ["m5"] = ["m7g", "m6g"], ["m5a"] = ["m7g", "m6g"], ["m6i"] = ["m7g", "m6g"], ["m6a"] = ["m7g", "m6g"], ["m7i"] = ["m7g", "m6g"],
        ["c4"] = ["c7g", "c6g"], ["c5"] = ["c7g", "c6g"], ["c5a"] = ["c7g", "c6g"], ["c6i"] = ["c7g", "c6g"], ["c6a"] = ["c7g", "c6g"], ["c7i"] = ["c7g", "c6g"],
        ["r4"] = ["r7g", "r6g"], ["r5"] = ["r7g", "r6g"], ["r5a"] = ["r7g", "r6g"], ["r6i"] = ["r7g", "r6g"], ["r6a"] = ["r7g", "r6g"], ["r7i"] = ["r7g", "r6g"],
    };

    /// <summary>The same size in another family, if that size is sold in the region and is cheaper.</summary>
    static string? Swap(string type, Dictionary<string, string[]> map, PriceBook book, string prefix, string lead = "")
    {
        var p = type[lead.Length..].Split('.');
        if (!type.StartsWith(lead) || p.Length != 2 || !map.TryGetValue(p[0], out var options) || book.Find(prefix + type) is not { } now) return null;
        return options.Select(o => $"{lead}{o}.{p[1]}").FirstOrDefault(t => book.Find(prefix + t) is { } x && x.First < now.First);
    }

    static IEnumerable<Idea> Ideas(Resource r, Project project, Config config)
    {
        if (PriceBook.ForRegion(r.Region) is not { } book) yield break;
        bool windows = config.TextOf(r, "os") == "windows" || r.Get("get_password_data") is true;

        if (r.Type is "aws_instance" or "aws_launch_template" or "aws_launch_configuration" && r.Get("instance_type") is string type && !windows)
        {
            if (Swap(type, SameChip, book, "ec2/linux/") is { } newer)
                yield return new("newer", $"{type} to {newer}", "The same size with the same x86 processor type, at a lower price. The instance has to stop once to change.", Risk.Check, [("instance_type", newer)]);
            if (Swap(type, Arm, book, "ec2/linux/") is { } arm)
                yield return new("arm", $"{type} to {arm}", "The same size on AWS Graviton. The machine image and your software must have an ARM build.", Risk.Check, [("instance_type", arm)]);
        }
        foreach (var (at, typeKey, sizeKey) in Disks(r))
        {
            string kind = r.Get(at + typeKey) as string ?? (r.Get(at + typeKey) is null ? "gp2" : "");
            if (kind != "gp2" || Evaluator.Num(r.Get(at + sizeKey)) is not { } size) continue;
            // gp2 gives 3 IOPS per GB and up to 250 MB/s above 170 GB. Buy the same from gp3 where its base is lower.
            var same = new List<(string, object?)> { (at + typeKey, "gp3") };
            if (size * 3 > 3000) same.Add((at + "iops", Math.Min(16000, size * 3)));
            if (size > 170) same.Add((at + "throughput", 250m));
            var parity = new Idea("gp3" + at, "gp2 disk to gp3", "Same or better speed for less. AWS changes the type while the disk is in use.", Risk.Safe, same);
            if (same.Count == 1 || Total(r, project, config) - Total(r.With(same), project, config) > 0.01m) yield return parity;
            else yield return parity with { Risk = Risk.Check, Changes = [(at + typeKey, "gp3")], Why = $"The base speed of gp3 is 3000 IOPS and 125 MB/s. This {size:0} GB disk can briefly reach 250 MB/s today, so check that it does not need that." };
        }
        if (r.Type == "aws_db_instance")
        {
            string engine = r.Get("engine") as string ?? "", az = r.Get("multi_az") is true ? "multi" : "single";
            if (r.Get("instance_class") is string cls && Swap(cls, Arm, book, $"rds/{engine}/{az}/", "db.") is { } g)
                yield return new("arm", $"{cls} to {g}", "The same size on Graviton. RDS runs the database, so nothing has to be rebuilt. It needs one restart.", Risk.Check, [("instance_class", g)]);
            if (az == "multi" && !config.IsProduction(r))
                yield return new("single-zone", "One zone instead of two", "The name or tags say this is not production. The standby copy doubles the price.", Risk.Decide, [("multi_az", false)]);
        }
        if (r.Type is "aws_elasticache_replication_group" or "aws_elasticache_cluster" && r.Get("node_type") is string node)
        {
            string engine = r.Get("engine") as string ?? "redis";
            if (Swap(node, Arm, book, $"cache/{engine}/", "cache.") is { } g)
                yield return new("arm", $"{node} to {g}", "The same size on Graviton. Clients do not notice the difference.", Risk.Check, [("node_type", g)]);
            if (engine == "redis" && r.Type == "aws_elasticache_replication_group" && book.Find("cache/valkey/" + node) is not null)
                yield return new("valkey", "Redis to Valkey", "Valkey is the open source successor and works with Redis clients. AWS sells it for less.", Risk.Check, [("engine", "valkey")],
                    r.Get("engine_version") is null && r.Get("parameter_group_name") is null ? null : "Set engine = \"valkey\" together with a Valkey engine_version and parameter group.");
        }
        if (r.Type == "aws_lambda_function" && (r.Get("architectures.0") ?? "x86_64") is "x86_64")
            yield return new("arm", "Run on ARM", "Same memory at a lower price per second. Packages with native code need an ARM build.", Risk.Check, [("architectures", new List<object?> { "arm64" })]);
        if (r.Type == "aws_cloudwatch_log_group" && (r.Get("retention_in_days") is null || Evaluator.Num(r.Get("retention_in_days")) == 0))
            yield return new("retention", "Delete logs after 30 days", "No retention is set, so every log line is stored and paid for forever.", Risk.Decide, [("retention_in_days", 30m)]);
    }

    static decimal Total(Resource r, Project p, Config c)
    {
        if (r.Type is not ("aws_launch_template" or "aws_launch_configuration")) return Estimator.Price(p, r, c).Total.Expected;
        // A template costs nothing by itself, so price its first disk as a volume.
        string at = r.Type == "aws_launch_template" ? "block_device_mappings.0.ebs.0." : "root_block_device.0.";
        var v = new Dictionary<string, object?> { ["type"] = r.Get(at + "volume_type"), ["size"] = r.Get(at + "volume_size"), ["iops"] = r.Get(at + "iops"), ["throughput"] = r.Get(at + "throughput") };
        return Estimator.Price(p, new Resource { Address = "aws_ebs_volume.x", Type = "aws_ebs_volume", Region = r.Region, Values = v }, c).Total.Expected;
    }

    static IEnumerable<(string At, string Type, string Size)> Disks(Resource r)
    {
        int N(string p) => (r.Get(p) as List<object?>)?.Count ?? 0;
        if (r.Type == "aws_ebs_volume") yield return ("", "type", "size");
        if (r.Type is "aws_instance" or "aws_launch_configuration")
        {
            if (N("root_block_device") > 0) yield return ("root_block_device.0.", "volume_type", "volume_size");
            for (int i = 0; i < N("ebs_block_device"); i++) yield return ($"ebs_block_device.{i}.", "volume_type", "volume_size");
        }
        if (r.Type == "aws_launch_template")
            for (int i = 0; i < N("block_device_mappings"); i++) if (N($"block_device_mappings.{i}.ebs") > 0) yield return ($"block_device_mappings.{i}.ebs.0.", "volume_type", "volume_size");
    }

    static string Render(object? v) => v switch { string s => "\"" + s + "\"", List<object?> l => "[" + string.Join(", ", l.Select(Render)) + "]", _ => Evaluator.Text(v) };

    /// <summary>Edits are offered only where the value is written literally and every instance wants the same change.</summary>
    static (List<Edit>, string?) Edits(List<(Resource R, Idea I)> items, int instances, IReadOnlyDictionary<string, string>? files)
    {
        string byHand = string.Join(", ", items[0].I.Changes.Select(c => $"{c.Path.Replace(".0", "")} = {Render(c.Value)}"));
        if (items[0].I.ByHand is { } hand) return ([], hand);
        if (files is null || items[0].R.Declared is null) return ([], $"Set {byHand}");
        if (items.Count != instances || items.Any(x => !x.I.Changes.Select(c => c.Path + Render(c.Value)).SequenceEqual(items[0].I.Changes.Select(c => c.Path + Render(c.Value)))))
            return ([], $"Instances differ, so change this by hand where it applies: {byHand}");
        var r = items[0].R;
        var edits = new List<Edit>();
        foreach (var (path, value) in items[0].I.Changes)
        {
            string text = Render(value);
            if (r.Source.TryGetValue(path, out var attr))
            {
                var s = attr.Span; string old = files[s.File][s.Start..s.End];
                if (attr.Value is not (Literal or ListExpr)) return ([], $"The value comes from {old}. Set it there: {byHand}");
                edits.Add(new(s.File, s.Line, s.Start, s.End, old, text));
                continue;
            }
            int dot = path.LastIndexOf('.'); string parent = dot < 0 ? "" : path[..dot];
            if (!r.Openings.TryGetValue(parent, out var open)) return ([], $"Set {byHand}");
            string src = files[open.Span.File]; int eol = src.IndexOf('\n', open.Inside);
            if (eol < 0 || src[open.Inside..eol].Trim() != "") return ([], $"Add {byHand}");
            int from = open.Span.Start; while (from > 0 && src[from - 1] != '\n') from--;
            string indent = new([.. src[from..open.Span.Start].TakeWhile(char.IsWhiteSpace)]);
            string nl = eol > 0 && src[eol - 1] == '\r' ? "\r\n" : "\n";
            edits.Add(new(open.Span.File, open.Span.Line, open.Inside, open.Inside, "", $"{nl}{indent}  {path[(dot + 1)..]} = {text}"));
        }
        return (edits, null);
    }

    /// <summary>Writes the edits into the files. Edits that overlap an earlier one are left out.</summary>
    public static Dictionary<string, string> Rewrite(IReadOnlyDictionary<string, string> files, IEnumerable<Fix> fixes)
    {
        var result = files.ToDictionary(f => f.Key, f => f.Value);
        foreach (var g in fixes.SelectMany(f => f.Edits).Distinct().GroupBy(e => e.File))
        {
            string text = files.GetValueOrDefault(g.Key) ?? ""; int limit = text.Length + 1;
            foreach (var e in g.OrderByDescending(e => e.Start).ThenByDescending(e => e.End))
            {
                if (e.End > limit) continue;
                text = text[..e.Start] + e.New + text[e.End..]; limit = e.Start == e.End ? e.Start + 1 : e.Start;
            }
            result[g.Key] = text;
        }
        return result;
    }
}
