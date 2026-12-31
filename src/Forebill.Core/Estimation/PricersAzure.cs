using Forebill.Hcl;
using Forebill.Loading;

namespace Forebill.Estimation;

public static partial class Estimator
{
    static readonly Dictionary<string, Action<Context>> Azure = new()
    {
        ["azurerm_linux_virtual_machine"] = c => AzureVm(c, "linux"), ["azurerm_windows_virtual_machine"] = c => AzureVm(c, "windows"),
        ["azurerm_virtual_machine"] = c =>
        {
            string size = c.Need("vm_size"); string os = c.Count("os_profile_windows_config") > 0 ? "windows" : "linux";
            c.Add($"{size}, {os}", "hours", Hours, $"az/vm/{os}/{size}");
            AzureDisk(c, "OS disk", c.Text("storage_os_disk.0.managed_disk_type", "Standard_LRS"), c.Number("storage_os_disk.0.disk_size_gb", os == "windows" ? 127 : 30), 1);
            for (int i = 0; i < c.Count("storage_data_disk"); i++) AzureDisk(c, $"Data disk {i + 1}", c.Text($"storage_data_disk.{i}.managed_disk_type", "Standard_LRS"), c.Number($"storage_data_disk.{i}.disk_size_gb", 32), 1);
        },
        ["azurerm_linux_virtual_machine_scale_set"] = c => AzureSet(c, "linux"), ["azurerm_windows_virtual_machine_scale_set"] = c => AzureSet(c, "windows"),
        ["azurerm_managed_disk"] = c => AzureDisk(c, "Disk", c.Need("storage_account_type"), c.Number("disk_size_gb", 0), 1),
        ["azurerm_snapshot"] = c => c.Add("Snapshot", "GB-month", c.Number("disk_size_gb", 0), "az/snapshot"),
        ["azurerm_public_ip"] = c => { string s = c.Text("sku", "Standard").ToLowerInvariant(); c.Add($"Public IP, {s}", "hours", Hours, "az/ip/" + s); },
        ["azurerm_nat_gateway"] = c => { c.Add("Gateway", "hours", Hours, "az/nat/hours"); c.AddUsage("Data processed", "GB", "data_gb", "az/nat/gb"); },
        ["azurerm_lb"] = c =>
        {
            if (c.Text("sku", "Standard") == "Basic") return;
            int rules = c.Project.Resources.Count(r => r.Type is "azurerm_lb_rule" or "azurerm_lb_outbound_rule" && c.Project.Linked(r.Get("loadbalancer_id")) == c.R);
            if (rules == 0) { c.Note("A load balancer without rules is free."); return; }
            c.Add("First 5 rules", "hours", Hours, "az/lb/rules"); c.Add("More rules", "rule-hours", Hours * Math.Max(0, rules - 5), "az/lb/extra-rule"); c.AddUsage("Data processed", "GB", "data_gb", "az/lb/gb");
        },
        ["azurerm_application_gateway"] = c =>
        {
            string sku = c.Need("sku.0.name"); if (!sku.EndsWith("_v2")) throw new NotPricedException($"{sku} is not supported yet");
            string k = sku.StartsWith("WAF") ? "waf" : "standard"; c.Add($"Gateway, {sku}", "hours", Hours, $"az/appgw/{k}/hours");
            if (c.R.Get("autoscale_configuration.0.min_capacity") is not null) { decimal lo = c.Number("autoscale_configuration.0.min_capacity", 0), hi = c.Number("autoscale_configuration.0.max_capacity", 10); c.Add("Capacity", "unit-hours", new Quantity(lo, lo + (hi - lo) / 4, hi) * (10 * Hours), $"az/appgw/{k}/units", Basis.Scaling, note: "One instance counts as 10 capacity units."); }
            else c.Add("Capacity", "unit-hours", c.Number("sku.0.capacity", 2) * 10 * Hours, $"az/appgw/{k}/units", note: "One instance counts as 10 capacity units.");
        },
        ["azurerm_kubernetes_cluster"] = c =>
        {
            string tier = c.Text("sku_tier", "Free");
            if (tier != "Free") c.Add($"Control plane, {tier}", "hours", Hours, "az/aks/standard");
            if (tier == "Premium") c.Add("Long-term support", "hours", Hours, "az/aks/lts");
            AzureNodes(c, "default_node_pool.0.");
        },
        ["azurerm_kubernetes_cluster_node_pool"] = c => AzureNodes(c, ""),
        ["azurerm_postgresql_flexible_server"] = c => AzureDb(c, "postgres", c.Number("storage_mb", 32768) / 1024),
        ["azurerm_mysql_flexible_server"] = c => AzureDb(c, "mysql", c.Number("storage.0.size_gb", 20)),
        ["azurerm_mssql_database"] = AzureSql,
        ["azurerm_service_plan"] = c =>
        {
            string sku = c.Need("sku_name").ToUpperInvariant(); if (sku is "F1" or "Y1" or "D1" or "FC1") { c.Note($"Plan {sku} has no fixed price."); return; }
            string os = c.Text("os_type", "Linux") == "Windows" ? "windows" : "linux";
            c.Add($"Plan, {sku}, {os}", "hours", Hours * c.Number("worker_count", 1), $"az/app/{os}/{sku}");
        },
        ["azurerm_linux_function_app"] = AzureFunction, ["azurerm_windows_function_app"] = AzureFunction,
        ["azurerm_storage_account"] = c =>
        {
            string rep = c.Text("account_replication_type", "LRS").ToLowerInvariant().Replace("ragrs", "ra-grs").Replace("ragzrs", "ra-gzrs"), tier = c.Text("access_tier", "Hot").ToLowerInvariant();
            if (c.Text("account_tier", "Standard") == "Premium") throw new NotPricedException("premium storage accounts are not supported yet");
            c.AddUsage($"Blob storage, {tier}, {rep.ToUpperInvariant()}", "GB-month", "storage_gb", $"az/blob/{tier}/{rep}"); c.AddUsage("Write operations", "operations", "writes_millions", "az/blob/writes", M); c.AddUsage("Read operations", "operations", "reads_millions", "az/blob/reads", M); c.AddUsage("Data sent to the internet", "GB", "egress_gb", "az/transfer/out");
        },
        ["azurerm_redis_cache"] = c => { string sku = c.Need("sku_name").ToLowerInvariant(), size = c.Need("family").ToLowerInvariant() + c.Number("capacity", 1).ToString("0"); c.Add($"Redis, {sku} {size.ToUpperInvariant()}", "hours", Hours * Math.Max(1, c.Number("shard_count", 1)), $"az/redis/{sku}/{size}"); },
        ["azurerm_container_registry"] = c => { string s = c.Need("sku").ToLowerInvariant(); c.Add($"Registry, {s}", "hours", Hours, "az/acr/" + s); },
        ["azurerm_key_vault"] = c => c.AddUsage("Operations", "operations", "operations_millions", "az/keyvault/operations", M),
        ["azurerm_log_analytics_workspace"] = c => { c.AddUsage("Logs written", "GB", "ingest_gb", "az/logs/ingest"); decimal extra = Math.Max(0, c.Number("retention_in_days", 30) - 31) / 30; var (gb, b) = c.Usage("ingest_gb"); c.Add("Logs kept after 31 days", "GB-month", gb * extra, "az/logs/retention", b, "ingest_gb"); },
        ["azurerm_cosmosdb_sql_database"] = AzureCosmos, ["azurerm_cosmosdb_sql_container"] = AzureCosmos, ["azurerm_cosmosdb_mongo_database"] = AzureCosmos, ["azurerm_cosmosdb_mongo_collection"] = AzureCosmos,
        ["azurerm_container_app"] = c =>
        {
            decimal cpu = c.Number("template.0.container.0.cpu", 0.25m), mem = Evaluator.Num(c.Text("template.0.container.0.memory", "0.5Gi").Replace("Gi", "")) ?? 0.5m, lo = c.Number("template.0.min_replicas", 0), hi = Math.Max(lo, c.Number("template.0.max_replicas", 10));
            var n = new Quantity(lo, Math.Max(lo, Math.Min(1, hi)), hi) * (Hours * 3600);
            c.Add("CPU", "vCPU-seconds", n * cpu, "az/aca/cpu", Basis.Scaling); c.Add("Memory", "GiB-seconds", n * mem, "az/aca/memory", Basis.Scaling, note: "Idle replicas cost less than shown.");
        },
        ["azurerm_container_group"] = c => { for (int i = 0; i < Math.Max(1, c.Count("container")); i++) { c.Add($"Container {i + 1}, CPU", "vCPU-hours", Hours * c.Number($"container.{i}.cpu", 1), "az/aci/cpu"); c.Add($"Container {i + 1}, memory", "GB-hours", Hours * c.Number($"container.{i}.memory", 1.5m), "az/aci/memory"); } },
        ["azurerm_servicebus_namespace"] = c => { string s = c.Need("sku").ToLowerInvariant(); if (s != "basic") c.Add($"Namespace, {s}", "hours", Hours * (s == "premium" ? c.Number("capacity", 1) : 1), "az/servicebus/" + s); if (s != "premium") c.AddUsage("Operations", "operations", "operations_millions", "az/servicebus/operations", M); },
        ["azurerm_eventhub_namespace"] = c => { string s = c.Need("sku").ToLowerInvariant(); decimal lo = c.Number("capacity", 1), hi = Math.Max(lo, c.Number("maximum_throughput_units", lo)); c.Add($"Throughput, {s}", "unit-hours", new Quantity(lo, lo, hi) * Hours, "az/eventhub/" + s, lo == hi ? Basis.Code : Basis.Scaling); if (s != "premium") c.AddUsage("Events", "events", "events_millions", "az/eventhub/events", M); },
        ["azurerm_virtual_network_gateway"] = c => { string s = c.Need("sku").ToLowerInvariant(); c.Add($"VPN gateway, {s}", "hours", Hours, "az/vpn/" + s); },
        ["azurerm_firewall"] = c => { string s = c.Text("sku_tier", "Standard").ToLowerInvariant(); c.Add($"Firewall, {s}", "hours", Hours, $"az/firewall/{s}/hours"); c.AddUsage("Data processed", "GB", "data_gb", $"az/firewall/{s}/gb"); },
        ["azurerm_bastion_host"] = c => { string s = c.Text("sku", "Basic").ToLowerInvariant(); c.Add($"Bastion, {s}", "hours", Hours, "az/bastion/" + s); },
    };

    static readonly string[] AzureFree =
    [
        "azurerm_resource_group", "azurerm_virtual_network", "azurerm_subnet", "azurerm_network_", "azurerm_route", "azurerm_role_", "azurerm_user_assigned_identity", "azurerm_lb_", "azurerm_key_vault_", "azurerm_storage_container", "azurerm_storage_blob", "azurerm_storage_share", "azurerm_storage_queue", "azurerm_storage_table",
        "azurerm_private_dns_a", "azurerm_policy_", "azurerm_management_", "azurerm_mssql_server", "azurerm_mssql_firewall", "azurerm_postgresql_flexible_server_", "azurerm_mysql_flexible_server_", "azurerm_mysql_flexible_database", "azurerm_linux_web_app", "azurerm_windows_web_app", "azurerm_monitor_diagnostic_setting", "azurerm_servicebus_", "azurerm_eventhub",
        "azurerm_container_app_environment", "azurerm_cosmosdb_account", "azurerm_virtual_machine_data_disk_attachment", "azurerm_availability_set", "azurerm_proximity", "azurerm_monitor_autoscale_setting", "azurerm_monitor_metric_alert", "azurerm_portal_dashboard", "azurerm_monitor_action_group", "azurerm_resource_provider", "azurerm_subscription", "azurerm_federated_identity", "azurerm_nat_gateway_", "azurerm_subnet_",
        "azurerm_managed_", "azurerm_application_security_group", "azurerm_app_service_", "azurerm_dns_a", "azurerm_consumption_budget",
    ];

    static void AzureVm(Context c, string os)
    {
        string size = c.Need("size"); bool spot = c.Text("priority", "Regular") == "Spot" && os == "linux" && c.Has("spot/az/vm/linux/" + size);
        c.Add($"{size}, {os}{(spot ? ", spot" : "")}", "hours", Hours, $"{(spot ? "spot/" : "")}az/vm/{os}/{size}");
        AzureDisk(c, "OS disk", c.Text("os_disk.0.storage_account_type", "Premium_LRS"), c.Number("os_disk.0.disk_size_gb", os == "windows" ? 127 : 30), 1);
    }

    static void AzureSet(Context c, string os)
    {
        string size = c.Need("sku"); Quantity n = c.Number("instances", 1); var basis = Basis.Code;
        if (c.Config.UsageOf(c.R, "instances") is { } given) { n = given; basis = Basis.Given; }
        else if (c.Project.Resources.FirstOrDefault(r => r.Type == "azurerm_monitor_autoscale_setting" && c.Project.Linked(r.Get("target_resource_id")) == c.R) is { } scale)
        { decimal lo = c.Number(scale, "profile.0.capacity.0.minimum", n.Low), hi = c.Number(scale, "profile.0.capacity.0.maximum", n.High); n = new(lo, Math.Clamp(n.Expected, lo, Math.Max(lo, hi)), Math.Max(lo, hi)); basis = Basis.Scaling; }
        c.Add($"{size}, {os}", "hours", n * Hours, $"az/vm/{os}/{size}", basis, "instances");
        AzureDisk(c, "OS disks", c.Text("os_disk.0.storage_account_type", "Premium_LRS"), c.Number("os_disk.0.disk_size_gb", os == "windows" ? 127 : 30), n, basis);
    }

    static void AzureNodes(Context c, string at)
    {
        string size = c.Text(at + "vm_size", "Standard_D2s_v5"); Quantity n = c.Number(at + "node_count", 1); var basis = Basis.Code;
        if (c.Config.UsageOf(c.R, "instances") is { } given) { n = given; basis = Basis.Given; }
        else if (c.R.Get(at + "max_count") is not null) { decimal lo = c.Number(at + "min_count", 1), hi = Math.Max(lo, c.Number(at + "max_count", lo)); n = new(lo, Math.Clamp(n.Expected, lo, hi), hi); basis = Basis.Scaling; }
        bool spot = c.Text(at + "priority", "Regular") == "Spot" && c.Has("spot/az/vm/linux/" + size);
        c.Add($"Nodes, {size}{(spot ? ", spot" : "")}", "hours", n * Hours, (spot ? "spot/" : "") + "az/vm/linux/" + size, basis, "instances");
        if (c.Text(at + "os_disk_type", "Managed") == "Managed") AzureDisk(c, "Node disks", "Premium_LRS", c.Number(at + "os_disk_size_gb", 128), n, basis);
    }

    /// <summary>Azure sells disks in fixed sizes, so a 100 GB disk is paid as 128 GB.</summary>
    static void AzureDisk(Context c, string label, string type, decimal gb, Quantity n, Basis basis = Basis.Code)
    {
        if (gb <= 0) { c.Note("The disk size is not set, so the disk is not included."); return; }
        var p = type.Split('_'); string letter = p[0] switch { "Premium" => "P", "StandardSSD" => "E", "Standard" => "S", _ => throw new NotPricedException($"disk type {type} is not supported yet") };
        (int Gb, int Tier)[] sizes = [(4, 1), (8, 2), (16, 3), (32, 4), (64, 6), (128, 10), (256, 15), (512, 20), (1024, 30), (2048, 40), (4096, 50), (8192, 60), (16384, 70), (32767, 80)];
        var fit = sizes.FirstOrDefault(s => s.Gb >= gb && (letter != "S" || s.Tier >= 4)); if (fit.Gb == 0) throw new NotPricedException($"a disk of {gb:0} GB is larger than Azure sells");
        c.Add($"{label}, {letter}{fit.Tier} ({fit.Gb} GB)", "disks", n, $"az/disk/{letter}{fit.Tier}/{(p.Length > 1 ? p[1] : "LRS")}", basis);
    }

    static readonly System.Text.RegularExpressions.Regex AzureSize = new(@"^(?:GP|MO|B)_Standard_([A-Z])(\d+)([a-z]*)_?(v\d)?$");
    static void AzureDb(Context c, string engine, decimal storage)
    {
        string sku = c.Need("sku_name"); int copies = c.Count("high_availability") > 0 ? 2 : 1;
        if (sku.StartsWith("B_")) c.Add($"{engine} {sku[11..]}", "hours", Hours * copies, $"az/{engine}/{sku[11..].ToUpperInvariant()}");
        else
        {
            var m = AzureSize.Match(sku); if (!m.Success) throw new NotPricedException($"server size {sku} is not supported yet");
            c.Add($"{engine} {sku[3..]}{(copies == 2 ? ", with a standby" : "")}", "vCore-hours", Hours * copies * int.Parse(m.Groups[2].Value), $"az/{engine}/vcore/{(m.Groups[1].Value + m.Groups[3].Value + m.Groups[4].Value).ToLowerInvariant()}");
        }
        c.Add("Storage", "GB-month", storage * copies, $"az/{engine}/storage"); c.AddUsage("Extra backup storage", "GB-month", "extra_backup_gb", $"az/{engine}/backup");
    }

    static void AzureSql(Context c)
    {
        string sku = c.Text("sku_name", "GP_S_Gen5_2"); var p = sku.Split('_');
        if (p.Length == 1) { c.Add($"SQL {sku}", "hours", Hours, "az/sql/" + (sku == "Basic" ? "b" : sku.ToLowerInvariant())); return; }
        decimal cores = Evaluator.Num(p[^1]) ?? throw new NotPricedException($"database size {sku} is not supported yet");
        if (sku.StartsWith("GP_S_"))
        {
            decimal min = c.Number("min_capacity", 0.5m); bool sleeps = c.Number("auto_pause_delay_in_minutes", 60) > 0;
            c.Add($"Serverless, up to {cores:0} vCores", "vCore-hours", new Quantity(sleeps ? 0 : min * Hours, min * Hours, cores * Hours), "az/sql/serverless/vcore", Basis.Scaling);
        }
        else if (sku.StartsWith("GP_Gen5") || sku.StartsWith("BC_Gen5")) c.Add($"SQL {sku}", "vCore-hours", Hours * cores, sku.StartsWith("GP") ? "az/sql/gp/vcore" : "az/sql/bc/vcore", note: "License included.");
        else throw new NotPricedException($"database size {sku} is not supported yet");
        if (sku.StartsWith("GP")) c.Add("Storage", "GB-month", c.Number("max_size_gb", 32), "az/sql/gp/storage");
    }

    static void AzureFunction(Context c)
    {
        if (c.Project.Linked(c.R.Get("service_plan_id")) is { } plan && plan.Get("sku_name") is string s && s != "Y1") { c.Note("Runs on a plan that is priced on its own."); return; }
        var (req, b1) = c.Usage("requests_millions"); var (ms, _) = c.Usage("duration_ms");
        c.Add("Executions", "executions", req * M, "az/functions/requests", b1, "requests_millions"); c.Add("Run time at 512 MB", "GB-seconds", req * ms * 500, "az/functions/gbs", b1, "duration_ms");
    }

    static void AzureCosmos(Context c)
    {
        if (c.R.Get("autoscale_settings.0.max_throughput") is not null) { decimal hi = c.Number("autoscale_settings.0.max_throughput", 1000); c.Add("Throughput, autoscale", "100 RU/s-hours", new Quantity(hi / 10, hi / 4, hi) * (Hours / 100), "az/cosmos/autoscale", Basis.Scaling); }
        else if (c.R.Get("throughput") is not null) c.Add("Throughput", "100 RU/s-hours", c.Number("throughput", 400) / 100 * Hours, "az/cosmos/ru");
        else { c.Note("Throughput is set on another level or the account is serverless."); }
        c.AddUsage("Storage", "GB-month", "storage_gb", "az/cosmos/storage");
    }
}
