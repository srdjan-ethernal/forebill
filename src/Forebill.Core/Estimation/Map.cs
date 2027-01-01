using System.Text;
using System.Text.RegularExpressions;
using Forebill.Hcl;
using Forebill.Loading;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Forebill.Estimation;

/// <summary>One part of the system: a resource, or a service in Docker Compose or Kubernetes.</summary>
public sealed record Part(string Name, string Type, Resource? Resource);

/// <summary>Which part needs which other part, as far as the code names it. A connection that a program makes by itself is not in the code.</summary>
public sealed class Map
{
    public IReadOnlyList<Part> Parts { get; }
    readonly Dictionary<string, HashSet<string>> _needs, _users;
    Map(List<Part> parts, HashSet<(string From, string To)> links)
    {
        Parts = parts; Dictionary<string, HashSet<string>> Side(Func<(string From, string To), string> key, Func<(string From, string To), string> value) => links.GroupBy(key).ToDictionary(g => g.Key, g => g.Select(value).ToHashSet());
        _needs = Side(l => l.From, l => l.To); _users = Side(l => l.To, l => l.From);
    }
    public IReadOnlyCollection<string> Needs(string name) => _needs.GetValueOrDefault(name) ?? [];
    public IReadOnlyCollection<string> Users(string name) => _users.GetValueOrDefault(name) ?? [];
    /// <summary>Everything that needs this part, also through others, nearest first.</summary>
    public List<(string Name, int Steps)> Reach(string name)
    {
        var seen = new HashSet<string> { name }; var list = new List<(string, int)>(); var now = new List<string> { name };
        for (int i = 1; now.Count > 0; i++) { now = [.. now.SelectMany(Users).Where(seen.Add).Order(StringComparer.Ordinal)]; list.AddRange(now.Select(n => (n, i))); }
        return list;
    }

    // These look at another part or give it rights. They do not stop when it stops.
    static readonly Regex Beside = new(@"alarm|metric|_permission|_attachment$|_association$|dashboard|log_group|diagnostic|monitor|alert|iam_|role|policy|security_group|firewall|backup|lifecycle|versioning|public_access|tag|random_|null_|resource_group$|k8s_other|budget", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    public static bool Counts(string type) => !Beside.IsMatch(type);

    public static Map Of(Project project, IReadOnlyDictionary<string, string>? files)
    {
        var parts = project.Resources.Where(r => !r.Type.StartsWith("k8s_") && r.Get("_removed") is not true && Counts(r.Type)).GroupBy(r => r.Declaration).Select(g => new Part(g.Key, g.First().Type, g.First())).ToList();
        var known = project.Resources.Select(r => r.Declaration).ToHashSet(); var raw = new HashSet<(string, string)>();
        foreach (var r in project.Resources.Where(r => !r.Type.StartsWith("k8s_")))
        {
            string tail = r.Type + "." + r.Declaration.Split('.')[^1], module = r.Declaration.EndsWith(tail) ? r.Declaration[..^tail.Length] : "";
            void Link(string? to) { if (to is null) return; to = Resource.StripKeys(to); while (!known.Contains(to)) { int dot = to.LastIndexOf('.'); if (dot < 0) return; to = to[..dot]; } if (to != r.Declaration) raw.Add((r.Declaration, to)); }
            void Values(object? v, int depth) { if (depth > 20) return; if (v is Unknown u) Link(u.Ref); else if (v is Dictionary<string, object?> d) foreach (var x in d.Values) Values(x, depth + 1); else if (v is List<object?> l) foreach (var x in l) Values(x, depth + 1); }
            Values(r.Values, 0); foreach (var a in r.Source.Values) foreach (var t in Traversals(a.Value)) if (t.Steps.Count > 0 && t.Steps[0].Name is { } n) Link($"{module}{t.Root}.{n}");
        }
        // A rule or a policy in the middle passes the need on: web needs the group, and the group needs nothing that could stop.
        var counted = parts.Select(p => p.Name).ToHashSet(); var links = raw.Where(l => counted.Contains(l.Item1) && counted.Contains(l.Item2)).ToHashSet();
        if (files is not null) { var (more, between) = Fixes.Services(files); parts.AddRange(more.Where(m => counted.Add(m.Name))); links.UnionWith(between); }
        return new(parts, links);
    }

    static IEnumerable<Traversal> Traversals(Expr? e) => e switch
    {
        null => [], Traversal t => t.Steps.SelectMany(s => Traversals(s.Index)).Prepend(t), Template t => t.Parts.SelectMany(Traversals), Access a => Traversals(a.Target).Concat(a.Steps.SelectMany(s => Traversals(s.Index))), Call c => c.Args.SelectMany(Traversals), ListExpr l => l.Items.SelectMany(Traversals),
        ObjectExpr o => o.Items.SelectMany(i => Traversals(i.Value)), ForExpr f => new[] { f.Source, f.Key, f.Value, f.Condition }.SelectMany(Traversals), Conditional c => new[] { c.Test, c.Yes, c.No }.SelectMany(Traversals), Binary b => Traversals(b.Left).Concat(Traversals(b.Right)), Unary u => Traversals(u.Operand), _ => [],
    };

    // Problems that decide what happens when one part stops.
    static readonly HashSet<string> Fragile = ["database-backup", "database-standby", "cache-failover", "restore-point", "database-lock", "single-copy", "restart-policy", "database-files", "health-check", "pod-disruption", "alarm", "rollback", "file-versions"];
    public static List<Fix> Weak(string name, IEnumerable<Fix> found) => [.. found.Where(f => Fragile.Contains(f.Check) && Resource.StripKeys(f.Address) == name)];
    public static string Plain(string name) => name.Contains("//") ? name.Split("//")[^1] : name;

    /// <summary>The parts in the order of how much depends on them.</summary>
    public List<(Part Part, int Users, List<Fix> Weak)> Ranked(IReadOnlyList<Fix> found) => [.. Parts.Select(p => (Part: p, Users: Reach(p.Name).Count, Weak: Weak(p.Name, found))).OrderByDescending(x => x.Users).ThenByDescending(x => x.Weak.Count).ThenBy(x => x.Part.Name, StringComparer.Ordinal)];

    public Part? Find(string name) => Parts.FirstOrDefault(p => p.Name == Resource.StripKeys(name)) ?? (Parts.Where(p => p.Name.EndsWith("." + name) || p.Name.EndsWith("/" + name)).Take(2).ToList() is [var one] ? one : null);

    public string Text(string name, IReadOnlyList<Fix> found)
    {
        var reach = Reach(name); var s = new StringBuilder($"If {Plain(name)} stops\n\n"); var weak = Weak(name, found);
        if (reach.Count == 0) s.Append("Nothing else in the code names it.\n"); else { s.Append($"{(reach.Count == 1 ? "1 part needs" : $"{reach.Count} parts need")} it, as far as the code shows:\n"); foreach (var (n, steps) in reach) s.Append($"  - {Plain(n)}{(steps > 1 ? $", through {string.Join(" and ", Needs(n).Where(x => x == name || reach.Any(r => r.Name == x && r.Steps < steps)).Select(Plain).Order(StringComparer.Ordinal).Take(3))}" : "")}\n"); }
        if (Needs(name).Count > 0) s.Append($"\nIt needs {string.Join(", ", Needs(name).Select(Plain).Order(StringComparer.Ordinal))}.\n");
        if (weak.Count > 0) s.Append("\nThis would make it worse:\n").Append(string.Concat(weak.Select(f => $"  - {f.Title}. {f.Why}\n")));
        return s.Append(Note).ToString();
    }
    public const string Note = "\nOnly connections that the code names are here. A program can also call something that no file mentions.\n";
}

public static partial class Fixes
{
    /// <summary>Services of Docker Compose and workloads of Kubernetes, and which of them name each other.</summary>
    internal static (List<Part> Parts, HashSet<(string, string)> Links) Services(IReadOnlyDictionary<string, string> files)
    {
        var parts = new List<Part>(); var links = new HashSet<(string, string)>();
        // A name counts as an address after "//" or "@", before a port, or when it is the whole value.
        static bool Calls(string value, string host) => value.Length < 4000 && Regex.IsMatch(value, $@"(^|//|@|,\s*){Regex.Escape(host)}(:\d+|/|$|\?|,)", Ro, Limit);
        static IEnumerable<string> Told(YamlNode? n) => n is null ? [] : Nodes(n).OfType<YamlScalarNode>().Select(v => v.Value ?? "").SelectMany(v => v.Contains('=') ? new[] { v, v[(v.IndexOf('=') + 1)..] } : [v]);
        foreach (var (path, text) in files.Where(f => IsCompose(f.Key) && !Skipped(f.Key)).OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            var y = new YamlStream(); try { y.Load(new StringReader(text)); } catch (Exception e) when (e is YamlException or ArgumentException) { continue; }
            if (y.Documents.Count != 1) continue; var all = Entries(Node(y.Documents[0].RootNode, "services")).Where(s => s.Value is YamlMappingNode).ToList(); string Full(string s) => $"{path}//{s}";
            parts.AddRange(all.Select(s => new Part(Full(s.Key), "compose:" + Str(s.Value, "image").Split('/')[^1], null)));
            foreach (var s in all)
            {
                var after = Node(s.Value, "depends_on") is YamlMappingNode m ? Entries(m).Select(e => e.Key) : Items(s.Value, "depends_on").OfType<YamlScalarNode>().Select(v => v.Value ?? ""); var said = Told(Node(s.Value, "environment")).Concat(Told(Node(s.Value, "command"))).ToList();
                foreach (var o in all.Where(o => o.Key != s.Key)) try { if (after.Contains(o.Key) || said.Any(v => Calls(v, o.Key))) links.Add((Full(s.Key), Full(o.Key))); } catch (RegexMatchTimeoutException) { }
            }
        }
        var kube = Manifests(files); var work = kube.Where(m => m.Pod is not null).ToList(); var doors = kube.Where(m => m.Kind == "Service").ToList(); var ways = kube.Where(m => m.Kind == "Ingress").ToList(); var disks = kube.Where(m => m.Kind == "PersistentVolumeClaim").ToList();
        foreach (var m in work.Concat(doors).Concat(ways).Concat(disks)) parts.Add(new(m.Address, "k8s:" + m.Kind, null));
        foreach (var d in doors) if (Pairs(d.Root, "spec.selector") is { Count: > 0 } pick) foreach (var w in work.Where(w => w.Space == d.Space && Pairs(w.Root, w.Kind == "Pod" ? "metadata.labels" : w.Kind == "CronJob" ? "spec.jobTemplate.spec.template.metadata.labels" : "spec.template.metadata.labels") is var l && pick.All(p => l.GetValueOrDefault(p.Key) == p.Value))) links.Add((d.Address, w.Address));
        foreach (var w in ways) foreach (var d in doors.Where(d => d.Space == w.Space && Nodes(w.Root).Any(n => Str(n, "service.name") == d.Name || Str(n, "serviceName") == d.Name))) links.Add((w.Address, d.Address));
        foreach (var w in work)
        {
            foreach (var c in disks.Where(c => c.Space == w.Space && Items(w.Pod, "volumes").Any(v => Str(v, "persistentVolumeClaim.claimName") == c.Name))) links.Add((w.Address, c.Address));
            var maps = w.Containers.SelectMany(c => Items(c, "envFrom").Select(e => Str(e, "configMapRef.name")).Concat(Items(c, "env").Select(e => Str(e, "valueFrom.configMapKeyRef.name")))).ToHashSet();
            var said = w.Containers.SelectMany(c => Told(Node(c, "env")).Concat(Told(Node(c, "args"))).Concat(Told(Node(c, "command")))).Concat(kube.Where(k => k.Kind == "ConfigMap" && k.Space == w.Space && maps.Contains(k.Name)).SelectMany(k => Told(Node(k.Root, "data")))).ToList();
            foreach (var d in doors) try { if (new[] { d.Space == w.Space ? d.Name : "", $"{d.Name}.{d.Space}", $"{d.Name}.{d.Space}.svc", $"{d.Name}.{d.Space}.svc.cluster.local" }.Any(h => h != "" && said.Any(v => Calls(v, h)))) links.Add((w.Address, d.Address)); } catch (RegexMatchTimeoutException) { }
        }
        // The same name in two files of Kubernetes is one part.
        return ([.. parts.DistinctBy(p => p.Name)], links);
    }
}
