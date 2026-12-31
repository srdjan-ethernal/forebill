using System.Globalization;
using Forebill.Hcl;

namespace Forebill.Loading;

/// <summary>Reads Kubernetes manifests, also the output of "helm template" and "kustomize build".</summary>
public static class KubernetesLoader
{
    static readonly HashSet<string> Workloads = ["Deployment", "StatefulSet", "DaemonSet", "ReplicaSet", "Job", "CronJob", "Pod"];
    public static bool Looks(object? tree) => tree is Dictionary<string, object?> d && d.GetValueOrDefault("apiVersion") is string && d.GetValueOrDefault("kind") is string;

    public static void Load(IReadOnlyList<(object? Tree, string File)> documents, Project into, string region)
    {
        var all = documents.SelectMany(d => Tree.At(d.Tree, "kind") is "List" && Tree.At(d.Tree, "items") is List<object?> items ? items.Select(i => (Tree: i, d.File)) : [d]).ToList();
        var scalers = all.Where(d => Tree.At(d.Tree, "kind") is "HorizontalPodAutoscaler").ToList();
        foreach (var (t, file) in all)
        {
            string kind = Tree.At(t, "kind") as string ?? "", name = Evaluator.Text(Tree.At(t, "metadata.name")), space = Tree.At(t, "metadata.namespace") as string ?? "default";
            Dictionary<string, object?> Labels() => Tree.At(t, "metadata.labels") as Dictionary<string, object?> ?? [];
            void Add(string type, Dictionary<string, object?> v, string? address = null) { v["tags"] = Labels(); into.Resources.Add(new Resource { Address = address ?? $"{kind}/{space}/{name}", Type = type, Region = region, Values = v, Origin = (file, 0), Native = kind }); }
            if (Workloads.Contains(kind))
            {
                string at = kind switch { "Pod" => "spec", "CronJob" => "spec.jobTemplate.spec.template.spec", _ => "spec.template.spec" };
                decimal cpu = 0, memory = 0, cpuLimit = 0, memoryLimit = 0; bool missing = false, probe = false;
                foreach (var c in (Tree.At(t, at + ".containers") as List<object?>) ?? [])
                {
                    var (q, m) = (Cpu(Tree.At(c, "resources.requests.cpu") ?? Tree.At(c, "resources.limits.cpu")), Bytes(Tree.At(c, "resources.requests.memory") ?? Tree.At(c, "resources.limits.memory")));
                    if (q is null && m is null) missing = true;
                    if (Tree.At(c, "readinessProbe") is null && Tree.At(c, "ports") is not null) probe = true;
                    cpu += q ?? 0; memory += m ?? 0; cpuLimit += Cpu(Tree.At(c, "resources.limits.cpu")) ?? q ?? 0; memoryLimit += Bytes(Tree.At(c, "resources.limits.memory")) ?? m ?? 0;
                }
                var v = new Dictionary<string, object?> { ["kind"] = kind, ["cpu"] = cpu, ["memory_gb"] = memory, ["cpu_limit"] = cpuLimit, ["memory_limit_gb"] = memoryLimit, ["missing_requests"] = missing, ["missing_probe"] = probe, ["replicas"] = Tree.At(t, "spec.replicas") ?? 1m, ["schedule"] = Tree.At(t, "spec.schedule") };
                if (scalers.Select(s => s.Tree).FirstOrDefault(s => Tree.At(s, "spec.scaleTargetRef.name") as string == name && Tree.At(s, "spec.scaleTargetRef.kind") as string == kind && (Tree.At(s, "metadata.namespace") as string ?? "default") == space) is { } hpa) { v["min_replicas"] = Tree.At(hpa, "spec.minReplicas") ?? 1m; v["max_replicas"] = Tree.At(hpa, "spec.maxReplicas"); }
                Add("k8s_workload", v);
                if (kind == "StatefulSet") foreach (var claim in Tree.At(t, "spec.volumeClaimTemplates") as List<object?> ?? []) Add("k8s_volume_claim", new() { ["gb"] = Bytes(Tree.At(claim, "spec.resources.requests.storage")), ["storage_class"] = Tree.At(claim, "spec.storageClassName"), ["count"] = Tree.At(t, "spec.replicas") ?? 1m }, $"{kind}/{space}/{name}/{Evaluator.Text(Tree.At(claim, "metadata.name"))}");
            }
            else if (kind == "PersistentVolumeClaim") Add("k8s_volume_claim", new() { ["gb"] = Bytes(Tree.At(t, "spec.resources.requests.storage")), ["storage_class"] = Tree.At(t, "spec.storageClassName"), ["count"] = 1m });
            else if (kind == "Service" && Tree.At(t, "spec.type") is "LoadBalancer") Add("k8s_load_balancer", []);
            else if (kind != "HorizontalPodAutoscaler") Add("k8s_other", []);
        }
    }

    public static decimal? Cpu(object? v) => v switch { null => null, string s when s.EndsWith('m') => Evaluator.Num(s[..^1]) / 1000, _ => Evaluator.Num(v) };
    /// <summary>Reads 512Mi, 2Gi and so on, and gives GB (1024 based, as clouds bill it).</summary>
    public static decimal? Bytes(object? v)
    {
        if (v is null) return null;
        string s = Evaluator.Text(v); int i = 0; while (i < s.Length && (char.IsAsciiDigit(s[i]) || s[i] == '.')) i++;
        if (!decimal.TryParse(s[..i], NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return null;
        const decimal g = 1024m * 1024 * 1024;
        return s[i..] switch { "" => n / g, "k" => n * 1000 / g, "M" => n * 1_000_000 / g, "G" => n * 1_000_000_000 / g, "T" => n * 1_000_000_000_000 / g, "Ki" => n / 1024 / 1024, "Mi" => n / 1024, "Gi" => n, "Ti" => n * 1024, "m" => n / 1000 / g, _ => null };
    }
}
