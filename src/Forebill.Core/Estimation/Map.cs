using System.Text;
using System.Text.RegularExpressions;
using Forebill.Hcl;
using Forebill.Loading;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Forebill.Estimation;

/// <summary>One part of the system: a resource, or a service in Docker Compose or Kubernetes.</summary>
public sealed record Part(string Name, string Type, Resource? Resource);
/// <summary>Where a part is written. Without lines it is the whole file, or the folder with the program.</summary>
public readonly record struct Place(string File, int From = 0, int To = 0);

/// <summary>Which part needs which other part, as far as the code names it. A connection that a program makes by itself is not in the code.</summary>
public sealed class Map
{
    public IReadOnlyList<Part> Parts { get; }
    readonly Dictionary<string, HashSet<string>> _needs, _users; readonly HashSet<(string From, string To)> _all; readonly Dictionary<string, HashSet<Place>> _places;
    Map(List<Part> parts, HashSet<(string From, string To)> links, HashSet<(string From, string To)> all, Dictionary<string, HashSet<Place>> places)
    {
        Parts = parts; _all = all; _places = places; Dictionary<string, HashSet<string>> Side(Func<(string From, string To), string> key, Func<(string From, string To), string> value) => links.GroupBy(key).ToDictionary(g => g.Key, g => g.Select(value).ToHashSet());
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

    /// <summary>What names this part in any way, also rules and settings that stand beside it.</summary>
    public IEnumerable<string> Beside(string name) => _all.Where(l => l.To == name).Select(l => l.From);
    public IReadOnlyCollection<Place> Places(string name) => _places.GetValueOrDefault(name) ?? [];
    /// <summary>Everything that can stop this part: itself, what it needs, and the rules and rights around those, with the number of steps.</summary>
    public List<(string Name, int Steps)> Behind(string name)
    {
        var seen = new HashSet<string> { name }; var list = new List<(string, int)> { (name, 0) }; var now = new List<string> { name };
        for (int i = 1; now.Count > 0; i++)
        {
            now = [.. now.SelectMany(n => Needs(n).Concat(_all.Where(l => l.From == n).Select(l => l.To)).Concat(_all.Where(l => l.To == n && Rules.IsMatch(l.From)).Select(l => l.From))).Where(seen.Add).Order(StringComparer.Ordinal)]; list.AddRange(now.Select(n => (n, i)));
        }
        return list;
    }
    // They point at another part and decide who may reach it.
    static readonly Regex Rules = new(@"_rule\.|_policy|policy_|_attachment\.|_association\.|_permission\.|firewall|parameter_group", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    // These look at another part or give it rights. They do not stop when it stops.
    static readonly Regex Aside = new(@"alarm|metric|_permission|_attachment$|_association$|dashboard|log_group|diagnostic|monitor|alert|iam_|role|policy|security_group|firewall|backup|lifecycle|versioning|public_access|tag|random_|null_|resource_group$|k8s_other|budget", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    public static bool Counts(string type) => !Aside.IsMatch(type);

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
        var places = new Dictionary<string, HashSet<Place>>(); void At(string n, Place p) { if (!places.TryGetValue(n, out var set)) places[n] = set = []; set.Add(p); }
        foreach (var r in project.Resources.Where(r => !r.Type.StartsWith("k8s_")))
            if (r.Declared is { } d && files?.GetValueOrDefault(d.File) is { } text && d.End <= text.Length) At(r.Declaration, new(d.File, d.Line, d.Line + text[d.Start..d.End].Count(c => c == '\n'))); else if (r.Where is { } w && w.File != "") At(r.Declaration, new(w.File));
        if (files is not null) { var (more, between, where) = Fixes.Services(files); parts.AddRange(more.Where(m => counted.Add(m.Name))); links.UnionWith(between); foreach (var (n, p) in where) At(n, p); }
        return new(parts, links, raw, places);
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
    /// <summary>The linked parts as columns, from the door inwards.</summary>
    List<List<string>> Columns()
    {
        List<List<string>> all = [.. Parts.Select(p => p.Name).Where(n => Needs(n).Count + Users(n).Count > 0).GroupBy(n => Reach(n).Select(r => r.Steps).DefaultIfEmpty(0).Max()).OrderBy(g => g.Key).Select(g => g.Order(StringComparer.Ordinal).ToList())];
        // Each part stands beside the ones that need it, so that fewer lines cross.
        var row = new Dictionary<string, double>();
        for (int i = 0; i < all.Count; i++) { all[i] = [.. all[i].OrderBy(n => Users(n).Where(row.ContainsKey).Select(u => row[u]).DefaultIfEmpty(0).Average())]; for (int j = 0; j < all[i].Count; j++) row[all[i][j]] = (j + .5) / all[i].Count; }
        return all;
    }

    /// <summary>A drawing that GitHub and GitLab show by themselves in a text. Empty when nothing is linked.</summary>
    public string Mermaid(IReadOnlyList<Fix> found)
    {
        var names = Columns().SelectMany(c => c).ToList(); if (names.Count == 0) return ""; var s = new StringBuilder("flowchart LR\n"); string Id(string n) => $"p{names.IndexOf(n)}";
        foreach (var n in names) s.Append($"  {Id(n)}[\"{Plain(n).Replace("\"", "'").Replace("#", "")}\"]\n"); foreach (var n in names) foreach (var to in Needs(n).Order(StringComparer.Ordinal)) s.Append($"  {Id(n)} --> {Id(to)}\n");
        var weak = names.Where(n => Weak(n, found).Any(Fixes.Serious)).ToList(); if (weak.Count > 0) s.Append($"  classDef weak stroke:#c0392b,stroke-width:3px\n  class {string.Join(',', weak.Select(Id))} weak\n");
        return s.ToString();
    }

    /// <summary>The same drawing as a picture for a page. Empty when nothing is linked.</summary>
    public string Svg(IReadOnlyList<Fix> found)
    {
        var columns = Columns(); if (columns.Count == 0) return ""; const int w = 210, h = 40, gapX = 70, gapY = 18; var at = new Dictionary<string, (int X, int Y)>(); int tall = columns.Max(c => c.Count) * (h + gapY) - gapY;
        for (int i = 0; i < columns.Count; i++) for (int j = 0; j < columns[i].Count; j++) at[columns[i][j]] = (i * (w + gapX) + 2, 2 + (tall - (columns[i].Count * (h + gapY) - gapY)) / 2 + j * (h + gapY));
        int wide = columns.Count * (w + gapX) - gapX + 4; static string Safe(string t) => System.Net.WebUtility.HtmlEncode(t); var s = new StringBuilder($"<svg viewBox=\"0 0 {wide} {tall + 4}\" width=\"{wide}\" height=\"{tall + 4}\" role=\"img\" aria-label=\"Which part needs which\"><defs><marker id=\"tip\" viewBox=\"0 0 8 8\" refX=\"8\" refY=\"4\" markerWidth=\"8\" markerHeight=\"8\" orient=\"auto\"><path d=\"M0 0 8 4 0 8z\"/></marker></defs>");
        foreach (var (n, a) in at) foreach (var to in Needs(n)) { var b = at[to]; bool back = b.X <= a.X; int x1 = back ? a.X : a.X + w, x2 = back ? b.X + w : b.X, y1 = a.Y + h / 2, y2 = b.Y + h / 2, mid = (x1 + x2) / 2; s.Append($"<path class=\"line\" marker-end=\"url(#tip)\" d=\"M{x1} {y1}C{mid} {y1} {mid} {y2} {x2} {y2}\"/>"); }
        foreach (var (n, a) in at) { string name = Plain(n), cut = name.Length > 24 ? "..." + name[^21..] : name; s.Append($"<g{(Weak(n, found).Any(Fixes.Serious) ? " class=\"weak\"" : "")}><title>{Safe(name)}</title><rect x=\"{a.X}\" y=\"{a.Y}\" width=\"{w}\" height=\"{h}\" rx=\"3\"/><text x=\"{a.X + 10}\" y=\"{a.Y + 25}\">{Safe(cut)}</text></g>"); }
        return s.Append("</svg>").ToString();
    }

    public const string Note = "\nOnly connections that the code names are here. A program can also call something that no file mentions.\n";
}

public static partial class Fixes
{
    /// <summary>Services of Docker Compose and workloads of Kubernetes, and which of them name each other.</summary>
    internal static (List<Part> Parts, HashSet<(string, string)> Links, List<(string, Place)> Places) Services(IReadOnlyDictionary<string, string> files)
    {
        var parts = new List<Part>(); var links = new HashSet<(string, string)>(); var places = new List<(string, Place)>();
        // A block does not know its own end, so the last thing inside gives it.
        static IEnumerable<YamlNode> Ends(YamlNode n) => n is YamlMappingNode m ? m.Children.SelectMany(c => Ends(c.Value).Append(c.Key)).Append(n) : n is YamlSequenceNode q ? q.Children.SelectMany(Ends).Append(n) : [n];
        static Place Lines(string file, string text, YamlNode from, YamlNode to) { int end = Math.Min((int)Ends(to).Max(n => n.End.Index), text.Length); while (end > (int)from.Start.Index && char.IsWhiteSpace(text[end - 1])) end--; int first = (int)from.Start.Line; return new(file, first, first + text[(int)from.Start.Index..end].Count(c => c == '\n')); }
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
                places.Add((Full(s.Key), Lines(path, text, ((YamlMappingNode)Node(y.Documents[0].RootNode, "services")!).Children.Keys.First(k => (k as YamlScalarNode)?.Value == s.Key), s.Value)));
                // The program itself stands in the folder that the image is built from.
                string build = Str(s.Value, "build") is { Length: > 0 } b ? b : Str(s.Value, "build.context"); if (build != "" && !build.Contains(':') && !build.Contains('$')) places.Add((Full(s.Key), new(Folder(path, build))));
                var after = Node(s.Value, "depends_on") is YamlMappingNode m ? Entries(m).Select(e => e.Key) : Items(s.Value, "depends_on").OfType<YamlScalarNode>().Select(v => v.Value ?? ""); var said = Told(Node(s.Value, "environment")).Concat(Told(Node(s.Value, "command"))).ToList();
                foreach (var o in all.Where(o => o.Key != s.Key)) try { if (after.Contains(o.Key) || said.Any(v => Calls(v, o.Key))) links.Add((Full(s.Key), Full(o.Key))); } catch (RegexMatchTimeoutException) { }
            }
        }
        var kube = Manifests(files); var work = kube.Where(m => m.Pod is not null).ToList(); var doors = kube.Where(m => m.Kind == "Service").ToList(); var ways = kube.Where(m => m.Kind == "Ingress").ToList(); var disks = kube.Where(m => m.Kind == "PersistentVolumeClaim").ToList();
        foreach (var m in work.Concat(doors).Concat(ways).Concat(disks)) parts.Add(new(m.Address, "k8s:" + m.Kind, null));
        foreach (var m in work.Concat(doors).Concat(ways).Concat(disks)) places.Add((m.Address, Lines(m.File, m.Text, m.Root, m.Root)));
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
        return ([.. parts.DistinctBy(p => p.Name)], links, places);
    }
    static string Folder(string file, string to)
    {
        var at = file.Split('/').SkipLast(1).ToList(); foreach (var p in to.Split('/', '\\')) if (p is "" or ".") continue; else if (p == ".." && at.Count > 0 && at[^1] != "..") at.RemoveAt(at.Count - 1); else at.Add(p);
        return at.Count == 0 ? "." : string.Join('/', at);
    }
}
