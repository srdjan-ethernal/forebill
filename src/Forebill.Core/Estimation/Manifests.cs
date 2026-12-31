using System.Text.RegularExpressions;
using Forebill.Hcl;
using Forebill.Loading;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Forebill.Estimation;

/// <summary>Checks of Kubernetes manifests. They read the text itself, so a change keeps the comments and the order of the file.</summary>
public static partial class Fixes
{
    sealed record Manifest(string File, string Text, YamlMappingNode Root, string Kind, string Name, string Space)
    {
        public string Address => $"{Kind}/{Space}/{Name}";
        public YamlMappingNode? Pod => Kind switch { "Pod" => Map(Root, "spec"), "CronJob" => Map(Root, "spec.jobTemplate.spec.template.spec"), "Deployment" or "StatefulSet" or "DaemonSet" or "ReplicaSet" or "Job" => Map(Root, "spec.template.spec"), _ => null };
        public List<YamlMappingNode> Containers => [.. new[] { "initContainers", "containers" }.SelectMany(n => Items(Pod, n)).OfType<YamlMappingNode>().Where(c => Str(c, "image") != "")];
    }

    static YamlNode? Node(YamlNode? n, string path) { foreach (var p in path.Split('.')) { n = n is YamlMappingNode m ? m.Children.FirstOrDefault(c => c.Key is YamlScalarNode k && k.Value == p).Value : null; if (n is null) return null; } return n; }
    static YamlMappingNode? Map(YamlNode? n, string path) => Node(n, path) as YamlMappingNode;
    static IEnumerable<YamlNode> Items(YamlNode? n, string path) => Node(n, path) is YamlSequenceNode s ? s.Children : [];
    static string Str(YamlNode? n, string path) => (Node(n, path) as YamlScalarNode)?.Value ?? "";
    static Dictionary<string, string> Pairs(YamlNode? n, string path) => Map(n, path) is { } m ? m.Children.Where(c => c.Key is YamlScalarNode && c.Value is YamlScalarNode).GroupBy(c => ((YamlScalarNode)c.Key).Value ?? "").ToDictionary(g => g.Key, g => ((YamlScalarNode)g.First().Value).Value ?? "") : [];

    static readonly HashSet<int> Private = [22, 23, 1433, 2379, 3306, 3389, 5432, 6379, 9200, 10250, 11211, 27017];

    static List<Manifest> Manifests(IReadOnlyDictionary<string, string> files)
    {
        var all = new List<Manifest>();
        foreach (var (file, text) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            if (file.StartsWith("..") || !(file.EndsWith(".yaml") || file.EndsWith(".yml")) || !text.Contains("apiVersion:") || !text.Contains("kind:")) continue;
            var y = new YamlStream(); try { y.Load(new StringReader(text)); } catch (Exception e) when (e is YamlException or ArgumentException) { continue; }
            foreach (var d in y.Documents.Select(d => d.RootNode).OfType<YamlMappingNode>().SelectMany(r => Str(r, "kind") == "List" ? Items(r, "items").OfType<YamlMappingNode>() : [r]))
                if (Str(d, "apiVersion") != "" && Str(d, "metadata.name") is { Length: > 0 } name) all.Add(new(file, text, d, Str(d, "kind"), name, Str(d, "metadata.namespace") is { Length: > 0 } s ? s : "default"));
        }
        return all;
    }

    /// <summary>Writes a setting under a neighbour that takes one line. Nothing comes back when the text has another shape, such as { a: 1 }.</summary>
    static Edit? Under(Manifest m, YamlMappingNode? map, string text, string? after = null)
    {
        if (map is null || map.Style == YamlDotNet.Core.Events.MappingStyle.Flow) return null;
        foreach (var (k, v) in map.Children)
        {
            if (k is not YamlScalarNode key || after is not null && key.Value != after || v is not YamlScalarNode { Style: not (ScalarStyle.Literal or ScalarStyle.Folded) } value || value.Start.Line != key.Start.Line || value.End.Line != key.Start.Line) continue;
            int at = m.Text.IndexOf('\n', (int)value.End.Index); string nl = m.Text.Contains("\r\n") ? "\r\n" : "\n"; if (at < 0) at = m.Text.Length; else if (at > 0 && m.Text[at - 1] == '\r') at--;
            string pad = new(' ', (int)key.Start.Column - 1);
            return new(m.File, (int)key.Start.Line, at, at, "", string.Concat(text.Split('\n').Select(l => nl + pad + l)));
        }
        return null;
    }
    /// <summary>Writes a new document at the end of the file.</summary>
    static Edit? After(Manifest m, string text)
    {
        if (m.Text.TrimEnd().EndsWith("\n...")) return null;
        string nl = m.Text.Contains("\r\n") ? "\r\n" : "\n"; return new(m.File, m.Text.Count(c => c == '\n') + 1, m.Text.Length, m.Text.Length, "", (m.Text.EndsWith('\n') ? "" : nl) + "---" + nl + text.Trim().ReplaceLineEndings(nl) + nl);
    }
    static Edit? Change(Manifest m, YamlNode? n, string to) => n is YamlScalarNode { Style: ScalarStyle.Plain } s && m.Text[(int)s.Start.Index..(int)s.End.Index] is { } old && old == s.Value ? new(m.File, (int)s.Start.Line, (int)s.Start.Index, (int)s.End.Index, old, to) : null;

    delegate void Cluster(Manifest m, string check, string title, string why, Risk risk, IReadOnlyList<Edit?> edits, string manual, List<(string, string, object?)>? changes = null);

    static void Review(List<Manifest> all, Func<Manifest, Resource?> find, Func<Resource?, bool> production, Cluster put)
    {
        foreach (var m in all.Where(m => m.Space != "kube-system"))
        {
            var pod = m.Pod; var containers = m.Containers;
            if (pod is not null && containers.Count > 0) Workload(m, pod, containers);
            if (m.Kind == "Service" && Str(m.Root, "spec.type") == "LoadBalancer")
            {
                var notes = Pairs(m.Root, "metadata.annotations"); bool inside = notes.Any(a => a.Key.Contains("internal") && a.Value == "true" || a.Value is "internal" or "Internal") || Str(m.Root, "spec.loadBalancerClass") == "service.k8s.aws/nlb" && !notes.ContainsValue("internet-facing");
                var ranges = Items(m.Root, "spec.loadBalancerSourceRanges").OfType<YamlScalarNode>().Select(r => r.Value).ToList();
                var open = Items(m.Root, "spec.ports").Select(p => int.TryParse(Str(p, "port"), out int n) ? n : 0).Where(Private.Contains).ToList();
                if (!inside && open.Count > 0 && (ranges.Count == 0 || ranges.Contains("0.0.0.0/0")))
                    put(m, "open-port", $"Close port {string.Join(", ", open)} to the internet", "This service gets a public address, and programs look for this kind of port all day.", Risk.Check, [], "Use type: ClusterIP, or list the allowed addresses in loadBalancerSourceRanges");
            }
            if (m.Kind == "Ingress" && Map(m.Root, "spec") is not null && !Items(m.Root, "spec.tls").Any() && !Pairs(m.Root, "metadata.annotations").Any(a => Regex.IsMatch(a.Key + " " + a.Value, "cert|ssl|tls|https", Ro, Limit)))
                put(m, "plain-http", "Serve the site over HTTPS", "Passwords and pages travel as readable text.", Risk.Check, [], "Add tls with the host and the secret of its certificate");
            if (m.Kind == "Secret" && Node(m.Root, "sops") is null && Pairs(m.Root, "data").Concat(Pairs(m.Root, "stringData")).Any(v => v.Value != "" && !v.Value.StartsWith('<') && !v.Value.StartsWith('$')))
                put(m, "secret-in-code", "Take the secret out of the code", "Base64 is not encryption. Everyone who can read the project can read this secret, also in its history.", Risk.Decide, [], "Keep it in a secret store, for example with External Secrets, Sealed Secrets or SOPS, and replace the old value");
            if (m.Kind is "ClusterRoleBinding" && Str(m.Root, "roleRef.name") == "cluster-admin" && Items(m.Root, "subjects").Any(s => Str(s, "kind") == "ServiceAccount" && Str(s, "namespace") != "kube-system"))
                put(m, "cluster-rights", "Do not give a program all rights", "A break-in to this program would own the whole cluster.", Risk.Decide, [], "Bind a role that names only what the program needs");
            if (m.Kind is "Role" or "ClusterRole" && Items(m.Root, "rules").Any(r => new[] { "verbs", "resources", "apiGroups" }.All(k => Items(r, k).OfType<YamlScalarNode>().Any(v => v.Value == "*"))))
                put(m, "cluster-rights", "Name the rights one by one", "This role may do everything with everything, also with what is added later.", Risk.Decide, [], "Replace \"*\" with the groups, resources and verbs that are needed");
        }

        void Workload(Manifest m, YamlMappingNode pod, List<YamlMappingNode> containers)
        {
            var r = find(m); bool live = production(r); string Names(IEnumerable<YamlMappingNode> c) => string.Join(", ", c.Select(x => Str(x, "name")).Distinct());
            bool True(YamlNode n, string p) => Str(n, p) == "true"; var main = containers.Where(c => Items(pod, "containers").Contains(c)).ToList();
            var strong = containers.Where(c => True(c, "securityContext.privileged")).ToList(); var host = new[] { "hostNetwork", "hostPID", "hostIPC" }.Where(h => True(pod, h)).ToList();
            if (strong.Count > 0 || host.Count > 0 && m.Kind != "DaemonSet")
                put(m, "pod-privileged", "Keep the container away from the machine", $"{(strong.Count > 0 ? Names(strong) + " runs with all rights of the machine" : string.Join(", ", host) + " opens the machine to this pod")}. A break-in would reach every other pod on it.", Risk.Decide, [], strong.Count > 0 ? "Remove privileged, and add only the capabilities that are needed" : $"Remove {string.Join(", ", host)}");
            string Own(YamlNode c, string p) => Str(c, "securityContext." + p) is { Length: > 0 } s ? s : Str(pod, "securityContext." + p);
            var root = containers.Where(c => !strong.Contains(c) && Own(c, "runAsNonRoot") != "true" && Own(c, "runAsUser") is "" or "0").ToList();
            if (root.Count > 0)
                put(m, "pod-root", "Do not run as root", $"Nothing stops {Names(root)} from running as root.", Risk.Check, [], "Set runAsNonRoot: true and a runAsUser that the image supports, under securityContext");
            var rise = containers.Where(c => !strong.Contains(c) && Str(c, "securityContext.allowPrivilegeEscalation") == "" && !Items(c, "securityContext.capabilities.add").Any()).ToList();
            if (rise.Count > 0)
                put(m, "pod-rights", "Keep a program from gaining rights", $"A program in {Names(rise)} may become root while it runs. This breaks only images that use sudo or something like it.", Risk.Check,
                    [.. rise.Select(c => Node(c, "securityContext") is null ? Under(m, c, "securityContext:\n  allowPrivilegeEscalation: false", "image") : Under(m, Map(c, "securityContext"), "allowPrivilegeEscalation: false"))], "Set allowPrivilegeEscalation: false under securityContext of each container");
            var moving = containers.Where(c => Str(c, "image") is var i && !i.Contains('@') && !i.Contains('$') && i.Split('/')[^1] is var t && (!t.Contains(':') || t.EndsWith(":latest"))).ToList();
            if (moving.Count > 0)
                put(m, "pod-image", "Name the version of the image", $"{string.Join(", ", moving.Select(c => Str(c, "image")).Distinct())} can be a different program after the next restart, and there is nothing to go back to.", Risk.Check, [], "Write a version after the name, such as web:1.4.2");
            var told = containers.SelectMany(c => Items(c, "env")).Where(e => Regex.IsMatch(Str(e, "name"), "(password|passwd|secret|token|api_?key|private_?key|access_?key)$", Ro, Limit) && Str(e, "value") is { Length: >= 4 } v && v[0] is not ('/' or '$' or '<') && v is not ("true" or "false")).Select(e => Str(e, "name")).Distinct().ToList();
            if (told.Count > 0)
                put(m, "secret-in-code", "Take the secret out of the code", $"{string.Join(", ", told)} stands in the manifest as readable text.", Risk.Check, [], "Keep it in a Secret, read it with secretKeyRef, and replace the old value");
            var free = main.Where(c => Str(c, "resources.limits.memory") == "").ToList();
            if (free.Count > 0)
                put(m, "memory-limit", "Limit the memory", $"{Names(free)} can take all memory of the machine, and then other pods are stopped too.", Risk.Check, [], "Set resources.limits.memory above the highest normal use");

            if (m.Kind == "CronJob" && Str(m.Root, "spec.concurrencyPolicy") == "")
                put(m, "job-overlap", "Do not start a job twice", "When a run takes longer than the schedule, the next one starts next to it. Leave it when the runs do not touch the same data.", Risk.Check, [Under(m, Map(m.Root, "spec"), "concurrencyPolicy: Forbid", "schedule")], "Set concurrencyPolicy: Forbid");
            if (m.Kind is not ("Deployment" or "StatefulSet")) return;

            var labels = Pairs(m.Root, "spec.template.metadata.labels"); var select = Pairs(m.Root, "spec.selector.matchLabels");
            decimal copies = Evaluator.Num(Str(m.Root, "spec.replicas") is { Length: > 0 } n ? n : "1") ?? 1; bool scaled = r?.Get("max_replicas") is not null; decimal least = scaled ? Evaluator.Num(r!.Get("min_replicas")) ?? 1 : copies;
            string Meta() => $"metadata:\n  name: {m.Name}\n{(Str(m.Root, "metadata.namespace") is { Length: > 0 } s ? $"  namespace: {s}\n" : "")}";
            bool Plain(string s) => Regex.IsMatch(s, @"^[A-Za-z][\w./-]*$", RegexOptions.CultureInvariant, Limit) && s.ToLowerInvariant() is not ("true" or "false" or "yes" or "no" or "on" or "off" or "null" or "y" or "n");
            bool guarded = all.Any(p => p.Kind == "PodDisruptionBudget" && (Pairs(p.Root, "spec.selector.matchLabels") is { Count: 0 } || Pairs(p.Root, "spec.selector.matchLabels").All(l => labels.GetValueOrDefault(l.Key) == l.Value)));
            if (live && least >= 2 && !guarded && select.Count > 0 && select.All(l => labels.GetValueOrDefault(l.Key) == l.Value))
                put(m, "pod-disruption", "Keep copies running during maintenance", "When machines are updated, Kubernetes may stop all copies at the same time. This lets it stop one at a time.", Risk.Safe,
                    [select.All(l => Plain(l.Key)) ? After(m, $"apiVersion: policy/v1\nkind: PodDisruptionBudget\n{Meta()}spec:\n  maxUnavailable: 1\n  selector:\n    matchLabels:\n{string.Join("\n", select.Select(l => $"      {l.Key}: {(Plain(l.Value) ? l.Value : $"\"{l.Value}\"")}"))}") : null], "Add a PodDisruptionBudget with maxUnavailable: 1");
            if (m.Kind != "Deployment") return;
            bool disk = Items(pod, "volumes").Any(v => Node(v, "persistentVolumeClaim") is not null);
            if (live && least == 1)
                put(m, "single-copy", "Run two copies", "Each restart and each node update stops the service for a while." + (disk ? " It uses a disk, so first make sure that two copies can share it." : " The program must not keep data inside the container."), Risk.Check,
                    [disk || scaled ? null : Node(m.Root, "spec.replicas") is { } old ? Change(m, old, "2") : null], scaled ? "Set minReplicas to 2 or more" : "Set replicas to 2 or more", disk || scaled ? null : [(m.Address, "replicas", 2m)]);
            if (!scaled && !disk && copies > 0)
            {
                bool sized = main.All(c => Str(c, "resources.requests.cpu") != ""); decimal low = live ? Math.Max(2, copies) : copies;
                put(m, "pod-scaling", "Grow with the traffic", $"The number of copies is fixed, so a busy hour makes every request slower. This adds copies when the CPU passes 70% of what is reserved, up to {low * 3:0}. The cluster needs the metrics server. Remove replicas from the Deployment later, or each release sets the number back.", Risk.Check,
                    [sized ? After(m, $"apiVersion: autoscaling/v2\nkind: HorizontalPodAutoscaler\n{Meta()}spec:\n  scaleTargetRef:\n    apiVersion: apps/v1\n    kind: Deployment\n    name: {m.Name}\n  minReplicas: {low:0}\n  maxReplicas: {low * 3:0}\n  metrics:\n    - type: Resource\n      resource:\n        name: cpu\n        target:\n          type: Utilization\n          averageUtilization: 70") : null],
                    sized ? "Add a HorizontalPodAutoscaler" : "Set resources.requests.cpu, then add a HorizontalPodAutoscaler", [(m.Address, "min_replicas", low), (m.Address, "max_replicas", low * 3)]);
            }
        }
    }
}
