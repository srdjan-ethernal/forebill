using Forebill.Hcl;
using Forebill.Pricing;

namespace Forebill.Estimation;

public static partial class Estimator
{
    /// <summary>
    /// A pod is paid for as its share of a node: the larger of its share of CPU and of memory. That is what it takes away from other pods.
    /// The node type is a setting, because a manifest does not say where it runs.
    /// </summary>
    static readonly Dictionary<string, Action<Context>> Kubernetes = new()
    {
        ["k8s_workload"] = c =>
        {
            string kind = c.Text("kind", ""); decimal cpu = c.Number("cpu", 0), gb = c.Number("memory_gb", 0);
            if (cpu == 0 && gb == 0) throw new NotPricedException("its containers set no CPU or memory requests, so its size is not known");
            if (c.Flag("missing_requests")) c.Note("Some containers set no requests and are not included.");
            var (type, cores, memory, key) = Node(c);
            decimal share = Math.Max(cpu / cores, gb / memory);
            decimal n = c.Number("replicas", 1); Quantity pods = n; var basis = Basis.Code;
            if (c.Config.UsageOf(c.R, "pods") is { } given) { pods = given; basis = Basis.Given; }
            else if (c.R.Get("max_replicas") is not null) { decimal lo = c.Number("min_replicas", 1), hi = Math.Max(lo, c.Number("max_replicas", lo)); pods = new(lo, Math.Clamp(n, lo, hi), hi); basis = Basis.Scaling; }
            else if (kind == "DaemonSet") { pods = new(1, 3, 10); basis = Basis.Assumed; c.Note("One pod runs on every node. 3 nodes are assumed. Set pods in forebill.hcl."); }
            Quantity hours = Hours;
            if (kind is "Job" or "CronJob") { (hours, basis) = c.Config.UsageOf(c.R, "active_hours") is { } h ? (h, Basis.Given) : (new Quantity(1, 30, 730), Basis.Assumed); c.Note("The hours it runs each month are assumed. Set active_hours in forebill.hcl."); }
            c.Add($"{cpu:0.###} CPU and {gb:0.###} GB in each pod, on {type}", "node-hours", pods * hours * share, key, basis, kind is "Job" or "CronJob" ? "active_hours" : "pods", "The share of a node that the requests reserve.");
        },
        ["k8s_volume_claim"] = c =>
        {
            decimal gb = c.Number("gb", 0) * c.Number("count", 1); string cls = c.Text("storage_class", "");
            if (gb == 0) throw new NotPricedException("its size is not set");
            string key = Clouds.Of(c.R.Region) switch { Cloud.Aws => "ebs/storage/" + (cls.Contains("gp3") ? "gp3" : cls.Contains("io2") ? "io2" : cls.Contains("st1") ? "st1" : "gp2"), Cloud.Google => "gcp/disk/" + (cls.Contains("premium") || cls.Contains("ssd") ? "ssd" : "balanced"), _ => "" };
            if (key == "") { AzureDisk(c, "Disk", cls.Contains("premium") ? "Premium_LRS" : "StandardSSD_LRS", c.Number("gb", 0), c.Number("count", 1)); return; }
            c.Add($"Disk, {key.Split('/')[^1]}", "GB-month", gb, key);
        },
        ["k8s_load_balancer"] = c =>
        {
            switch (Clouds.Of(c.R.Region))
            {
                case Cloud.Aws: c.Add("Load balancer", "hours", Hours, "elb/network/hours", note: "Priced as a network load balancer. Traffic costs extra."); break;
                case Cloud.Azure: c.Add("Load balancer rules", "hours", Hours, "az/lb/rules"); c.Add("Public IP", "hours", Hours, "az/ip/standard"); break;
                default: throw new NotPricedException("load balancers are not in the Google Cloud price data");
            }
        },
    };

    static (string Type, decimal Cpu, decimal Memory, string Key) Node(Context c)
    {
        var k = c.Config.Node;
        string type = k?.Type ?? Clouds.Of(c.R.Region) switch { Cloud.Aws => "m6i.large", Cloud.Azure => "Standard_D2s_v5", _ => "n2-standard-2" };
        string key = Clouds.Of(c.R.Region) switch { Cloud.Aws => "ec2/linux/", Cloud.Azure => "az/vm/linux/", _ => "gcp/vm/" } + type;
        if (k is { Cpu: { } cpu, Memory: { } mem }) return (type, cpu, mem, key);
        if (Sizes.Of(type) is { } s) return (type, s.Cpu, s.Memory, key);
        throw new NotPricedException($"the size of node {type} is not known. Set cpu and memory in the kubernetes block of forebill.hcl");
    }
}

/// <summary>vCPU and memory of machine types that follow the naming rules of their cloud.</summary>
public static class Sizes
{
    public static (decimal Cpu, decimal Memory)? Of(string type)
    {
        if (type.Split('.') is [var family, var size] && family.Length > 1)
        {
            decimal? cpu = size switch { "medium" => 1, "large" => 2, "xlarge" => 4, _ => size.EndsWith("xlarge") && int.TryParse(size[..^6], out int n) ? n * 4 : null };
            if (family[0] == 't' && size is "medium") return (2, 4);
            if (family[0] == 't' && size is "small") return (2, 2);
            if (family[0] == 't' && size is "large" or "xlarge" or "2xlarge") return (cpu!.Value, cpu.Value * 4);
            decimal? ratio = family[0] switch { 'm' => 4, 'c' => 2, 'r' => 8, _ => null };
            return cpu is { } c && ratio is { } r && char.IsAsciiDigit(family[1]) && family[1] >= '5' ? (c, c * r) : null;
        }
        if (type.Split('-') is [_, var shape, var cores] && int.TryParse(cores, out int k) && type[0] is 'e' or 'n' or 'c') return shape switch { "standard" => (k, k * 4), "highmem" => (k, k * 8), "highcpu" when type.StartsWith("e2") || type.StartsWith("n2") => (k, k), _ => null };
        var az = System.Text.RegularExpressions.Regex.Match(type, @"^Standard_([DEF])(\d+)[a-z]*_v[3-6]$");
        return az.Success && int.Parse(az.Groups[2].Value) is var z ? az.Groups[1].Value switch { "D" => (z, z * 4), "E" => (z, z * 8), _ => (z, z * 2) } : null;
    }
}
