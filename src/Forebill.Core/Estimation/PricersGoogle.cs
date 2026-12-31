using Forebill.Hcl;
using Forebill.Loading;

namespace Forebill.Estimation;

public static partial class Estimator
{
    static readonly Dictionary<string, Action<Context>> Google = new()
    {
        ["google_compute_instance"] = c =>
        {
            string type = c.Need("machine_type"); bool spot = c.Text("scheduling.0.provisioning_model", "STANDARD") == "SPOT" || c.Flag("scheduling.0.preemptible");
            c.Add($"{type}{(spot ? ", spot" : "")}", "hours", Hours, (spot ? "spot/" : "") + "gcp/vm/" + type);
            string image = c.R.Get("boot_disk.0.initialize_params.0.image") as string ?? ""; if (image.Contains("windows")) c.Add("Windows license", "hours", Hours, "gcp/windows/" + type);
            GoogleDisk(c, c.R, "Boot disk", "boot_disk.0.initialize_params.0.", 1);
            c.Add("Local SSD", "GB-month", c.Count("scratch_disk") * 375, "gcp/disk/local");
            if (c.Count("network_interface.0.access_config") > 0) c.Add("Public IP address", "hours", Hours, "gcp/ip/vm");
        },
        ["google_compute_instance_group_manager"] = GoogleGroup, ["google_compute_region_instance_group_manager"] = GoogleGroup,
        ["google_compute_disk"] = c => c.Add($"Disk, {c.Text("type", "pd-standard")}", "GB-month", c.Number("size", 10), GoogleDiskKey(c.Text("type", "pd-standard"))),
        ["google_compute_region_disk"] = c => c.Add($"Disk in two zones, {c.Text("type", "pd-standard")}", "GB-month", c.Number("size", 10), GoogleDiskKey(c.Text("type", "pd-standard")) + "-replicated"),
        ["google_compute_address"] = c => { if (c.Text("address_type", "EXTERNAL") == "EXTERNAL") c.Add("Reserved IP address", "hours", Hours, "gcp/ip/vm", note: "An address that nothing uses costs twice as much."); },
        ["google_compute_router_nat"] = c => { c.Add("Gateway, highest hourly price", "hours", Hours, "gcp/nat/hours", note: "Fewer than 32 machines behind the gateway cost less."); c.AddUsage("Data processed", "GB", "data_gb", "gcp/nat/gb"); },
        ["google_compute_vpn_tunnel"] = c => c.Add("VPN tunnel", "hours", Hours, "gcp/vpn/hours"),
        ["google_storage_bucket"] = c => { string k = c.Text("storage_class", "STANDARD").ToLowerInvariant(); c.AddUsage($"Storage, {k}", "GB-month", "storage_gb", "gcp/bucket/" + k); c.AddUsage("Data sent to the internet", "GB", "egress_gb", "gcp/transfer/out"); c.Note("Requests are not included, the price file does not have them."); },
        ["google_container_node_pool"] = c =>
        {
            GoogleNodes(c, "node_config.0.", "node_count", "autoscaling.0.min_node_count", "autoscaling.0.max_node_count");
        },
        ["google_container_cluster"] = c =>
        {
            if (c.Flag("enable_autopilot")) throw new NotPricedException("Autopilot is not in the price data. Add price \"gcp/gke/autopilot\" to forebill.hcl, or price the pods with a Kubernetes manifest");
            c.Add("Cluster management", "hours", Hours, "gcp/gke/cluster");
            if (!c.Flag("remove_default_node_pool")) GoogleNodes(c, "node_config.0.", "initial_node_count", "", "");
        },
    };

    static readonly string[] GoogleFree =
    [
        "google_compute_network", "google_compute_subnetwork", "google_compute_firewall", "google_compute_route", "google_project", "google_service_account", "google_storage_bucket_", "google_compute_instance_template", "google_compute_region_instance_template", "google_compute_instance_iam", "google_compute_autoscaler", "google_compute_region_autoscaler",
        "google_compute_health_check", "google_monitoring_alert_policy", "google_monitoring_dashboard", "google_monitoring_notification_channel", "google_compute_attached_disk", "google_iam_", "google_organization_", "google_folder", "google_secret_manager_secret_iam", "google_compute_backend_", "google_compute_url_map", "google_compute_target_", "google_compute_ssl_", "google_compute_managed_ssl", "google_service_networking",
    ];

    static string GoogleDiskKey(string type) => "gcp/disk/" + type switch { "pd-standard" => "hdd", "pd-ssd" => "ssd", "pd-balanced" => "balanced", "pd-extreme" => "extreme", _ => throw new NotPricedException($"disk type {type} is not in the price data") };
    static void GoogleDisk(Context c, Resource from, string label, string at, Quantity n, Basis basis = Basis.Code, decimal size = 10)
    {
        string type = c.Text(from, at + (from.Get(at + "disk_type") is not null ? "disk_type" : "type"), "pd-standard");
        c.Add($"{label}, {type}", "GB-month", n * c.Number(from, at + (from.Get(at + "disk_size_gb") is not null ? "disk_size_gb" : "size"), size), GoogleDiskKey(type), basis);
    }

    static void GoogleGroup(Context c)
    {
        var t = c.Project.Linked(c.R.Get("version.0.instance_template")) ?? throw new NotPricedException("its instance template was not found");
        Quantity n = c.Number("target_size", 1); var basis = Basis.Code;
        if (c.Config.UsageOf(c.R, "instances") is { } given) { n = given; basis = Basis.Given; }
        else if (c.Project.Resources.FirstOrDefault(r => r.Type is "google_compute_autoscaler" or "google_compute_region_autoscaler" && c.Project.Linked(r.Get("target")) == c.R) is { } s)
        { decimal lo = c.Number(s, "autoscaling_policy.0.min_replicas", 1), hi = Math.Max(lo, c.Number(s, "autoscaling_policy.0.max_replicas", lo)); n = new(lo, Math.Clamp(n.Expected, lo, hi), hi); basis = Basis.Scaling; }
        string type = c.Need(t, "machine_type"); bool spot = c.Text(t, "scheduling.0.provisioning_model", "STANDARD") == "SPOT";
        c.Add($"{type}{(spot ? ", spot" : "")}", "hours", n * Hours, (spot ? "spot/" : "") + "gcp/vm/" + type, basis, "instances");
        for (int i = 0; i < ((t.Get("disk") as List<object?>)?.Count ?? 0); i++) GoogleDisk(c, t, $"Disk {i + 1}", $"disk.{i}.", n, basis);
    }

    static void GoogleNodes(Context c, string at, string count, string min, string max)
    {
        // A regional cluster runs the count in every zone.
        decimal zones = c.Count("node_locations") is > 0 and var k ? k : (c.R.Get("location") as string ?? "a-b-c").Split('-').Length == 2 ? 3 : 1;
        Quantity n = c.Number(count, 1) * zones; var basis = Basis.Code;
        if (c.Config.UsageOf(c.R, "instances") is { } given) { n = given; basis = Basis.Given; }
        else if (max != "" && c.R.Get(max) is not null) { decimal lo = c.Number(min, 0) * zones, hi = Math.Max(lo, c.Number(max, 1) * zones); n = new(lo, Math.Clamp(n.Expected, lo, hi), hi); basis = Basis.Scaling; }
        if (zones > 1) c.Note($"The node count applies to each of {zones:0} zones.");
        string type = c.Text(at + "machine_type", "e2-medium"); bool spot = c.Flag(at + "spot") || c.Flag(at + "preemptible");
        c.Add($"Nodes, {type}{(spot ? ", spot" : "")}", "hours", n * Hours, (spot ? "spot/" : "") + "gcp/vm/" + type, basis, "instances");
        c.Add("Node disks", "GB-month", n * c.Number(at + "disk_size_gb", 100), GoogleDiskKey(c.Text(at + "disk_type", "pd-balanced")), basis);
    }
}
