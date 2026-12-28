using System.Text.RegularExpressions;
using Forebill.Hcl;
using Forebill.Loading;
using Forebill.Pricing;

namespace Forebill.Estimation;

public static partial class Fixes
{
    /// <summary>Every built-in check. A check block in forebill.hcl turns one of them into a rule.</summary>
    public static readonly IReadOnlyDictionary<string, string> Catalog = new Dictionary<string, string>
    {
        ["newer"] = "A newer machine family with the same processor type costs less", ["arm"] = "The same size on ARM costs less", ["gp3"] = "gp2 disks that cost less as gp3", ["io-disk"] = "io1 and io2 disks whose speed gp3 also reaches",
        ["single-zone"] = "Standby copies outside production", ["replicas"] = "Extra copies outside production", ["one-nat"] = "More than one NAT gateway outside production", ["off-hours"] = "Machines outside production that run at night", ["spot"] = "Machines outside production at the full price",
        ["valkey"] = "Redis that costs less as Valkey", ["retention"] = "Logs that are kept forever", ["extended-support"] = "Versions past their support date, which cost extra",
        ["unused-ip"] = "IP addresses that nothing uses", ["unused-disk"] = "Disks that nothing uses", ["unused-balancer"] = "Load balancers without listeners",
        ["aurora-io"] = "Aurora storage in the wrong price model", ["dynamodb-mode"] = "DynamoDB tables in the wrong price model", ["glue-flex"] = "Glue jobs that can wait for spare capacity", ["ssm-tier"] = "Advanced parameters that fit the free tier", ["fewer-shards"] = "Kinesis streams that cost less on demand",
        ["plan-generation"] = "App Service plans of an old generation", ["disk-tier"] = "Premium disks outside production", ["replication"] = "Copies in a second region outside production", ["service-tier"] = "Paid tiers outside production", ["database-tier"] = "Business Critical databases outside production", ["storage-class"] = "Volumes in an old storage class",
    };

    sealed record Setting(string Type, string Path, string From, object? To, string Check, string Title, string Why);
    /// <summary>Settings that pay for guarantees a test environment seldom needs. The saving is still worked out from the changed code.</summary>
    static readonly Setting[] OutsideProduction =
    [
        new("aws_dms_replication_instance", "multi_az", "true", false, "single-zone", "One zone instead of two", "The standby copy doubles the price."),
        new("aws_fsx_windows_file_system", "deployment_type", "MULTI_AZ_1", "SINGLE_AZ_2", "single-zone", "One zone instead of two", "Files are stored twice. This change creates a new file system."),
        new("aws_fsx_ontap_file_system", "deployment_type", "MULTI_AZ_1", "SINGLE_AZ_1", "single-zone", "One zone instead of two", "Files are stored twice. This change creates a new file system."),
        new("aws_mq_broker", "deployment_mode", "ACTIVE_STANDBY_MULTI_AZ", "SINGLE_INSTANCE", "single-zone", "One broker instead of two", "The standby broker doubles the price. This change creates a new broker."),
        new("aws_mq_broker", "deployment_mode", "CLUSTER_MULTI_AZ", "SINGLE_INSTANCE", "single-zone", "One broker instead of three", "The cluster runs three brokers. This change creates a new broker."),
        new("azurerm_postgresql_flexible_server", "high_availability", "[]", new List<object?>(), "single-zone", "No standby server", "The standby server doubles the price."),
        new("azurerm_mysql_flexible_server", "high_availability", "[]", new List<object?>(), "single-zone", "No standby server", "The standby server doubles the price."),
        new("azurerm_kubernetes_cluster", "sku_tier", "Standard", "Free", "service-tier", "Free control plane", "The paid tier adds an uptime promise."),
        new("azurerm_kubernetes_cluster", "sku_tier", "Premium", "Free", "service-tier", "Free control plane", "The paid tier adds an uptime promise and long support."),
        new("azurerm_storage_account", "account_replication_type", "GRS", "LRS", "replication", "One region instead of two", "GRS keeps a second copy in another region."),
        new("azurerm_storage_account", "account_replication_type", "RAGRS", "LRS", "replication", "One region instead of two", "RA-GRS keeps a second copy in another region."),
        new("azurerm_storage_account", "account_replication_type", "ZRS", "LRS", "replication", "One zone instead of three", "ZRS keeps copies in three zones."),
        new("azurerm_container_registry", "sku", "Premium", "Basic", "service-tier", "Basic registry", "Premium adds private links and copies in other regions."),
        new("azurerm_container_registry", "sku", "Standard", "Basic", "service-tier", "Basic registry", "Standard adds space and speed."),
        new("azurerm_redis_cache", "sku_name", "Standard", "Basic", "service-tier", "Basic cache without a copy", "Standard runs two nodes. This change creates a new cache."),
        new("azurerm_firewall", "sku_tier", "Premium", "Standard", "service-tier", "Standard firewall", "Premium adds traffic inspection."),
        new("azurerm_bastion_host", "sku", "Standard", "Basic", "service-tier", "Basic bastion", "Standard adds tunnels and scaling."),
        new("azurerm_servicebus_namespace", "sku", "Premium", "Standard", "service-tier", "Standard messaging", "Premium reserves machines. This change creates a new namespace."),
        new("azurerm_managed_disk", "storage_account_type", "Premium_LRS", "StandardSSD_LRS", "disk-tier", "Standard SSD", "The disk becomes slower."),
        new("azurerm_linux_virtual_machine", "os_disk.0.storage_account_type", "Premium_LRS", "StandardSSD_LRS", "disk-tier", "Standard SSD", "The disk becomes slower."),
        new("azurerm_windows_virtual_machine", "os_disk.0.storage_account_type", "Premium_LRS", "StandardSSD_LRS", "disk-tier", "Standard SSD", "The disk becomes slower."),
        new("google_compute_disk", "type", "pd-ssd", "pd-balanced", "disk-tier", "Balanced disk", "The disk becomes slower."),
        new("azurerm_kubernetes_cluster_node_pool", "priority", "Regular", "Spot", "spot", "Spot nodes", "Azure can take spot machines back at short notice."),
        new("azurerm_linux_virtual_machine", "priority", "Regular", "Spot", "spot", "Spot machine", "Azure can take spot machines back at short notice."),
        new("aws_eks_node_group", "capacity_type", "ON_DEMAND", "SPOT", "spot", "Spot nodes", "AWS can take spot machines back with two minutes of notice."),
        new("google_container_node_pool", "node_config.0.spot", "false", true, "spot", "Spot nodes", "Google can take spot machines back at short notice."),
    ];

    [GeneratedRegex(@"^Standard_([DE])(\d+)(a?)(d?)s?_v([2345])$")] private static partial Regex AzureFamily();

    /// <summary>The first offer that exists in the region and costs less.</summary>
    static string? Cheaper(PriceBook book, string prefix, string now, params string[] offers) =>
        book.Find(prefix + now) is { } n ? offers.Where(o => o != now && book.Find(prefix + o) is { } x && x.First < n.First).OrderBy(o => book.Find(prefix + o)!.First).FirstOrDefault() : null;

    static IEnumerable<(string Check, string To, string Why)> OtherClouds(string type, PriceBook book, bool google)
    {
        if (google)
        {
            var p = type.Split('-'); if (p.Length != 3) yield break;
            string shape = $"{p[1]}-{p[2]}";
            if (p[0] is "n1" or "n2" && Cheaper(book, "gcp/vm/", type, "n2d-" + shape, "e2-" + shape) is { } x) yield return ("newer", x, "The same number of processors and about the same memory. E2 machines do not have the same steady speed, so check the load.");
            if (p[0] is "n1" or "n2" or "n2d" or "c3" && Cheaper(book, "gcp/vm/", type, "c4a-" + shape, "t2a-" + shape) is { } a) yield return ("arm", a, "The same size on ARM. The image and your software must have an ARM build.");
            yield break;
        }
        if (AzureFamily().Match(type) is not { Success: true } m) yield break;
        string lead = $"Standard_{m.Groups[1].Value}{m.Groups[2].Value}";
        if (Cheaper(book, "az/vm/linux/", type, lead + "s_v5", lead + "as_v5", lead + "as_v6") is { } y) yield return ("newer", y, "The same processors and memory in a newer or AMD series. The machine has to stop once to change.");
        if (Cheaper(book, "az/vm/linux/", type, lead + "ps_v5", lead + "ps_v6") is { } z) yield return ("arm", z, "The same size on ARM. The image and your software must have an ARM build.");
    }

    static IEnumerable<Idea> MoreIdeas(Resource r, Project project, Config config, PriceBook book)
    {
        bool test = !config.IsProduction(r);
        string T(string path) => r.Get(path) as string ?? "";

        // ---- machines
        string? sizeAt = r.Type switch
        {
            "azurerm_linux_virtual_machine" => "size", "azurerm_linux_virtual_machine_scale_set" => "sku", "azurerm_kubernetes_cluster" => "default_node_pool.0.vm_size", "azurerm_kubernetes_cluster_node_pool" => "vm_size",
            "google_compute_instance" or "google_compute_instance_template" or "google_compute_region_instance_template" => "machine_type", "google_container_node_pool" or "google_container_cluster" => "node_config.0.machine_type", _ => null,
        };
        if (sizeAt is not null && T(sizeAt) is { Length: > 0 } size)
            foreach (var (check, to, why) in OtherClouds(size, book, r.Type.StartsWith("google_")))
                yield return new(check, $"{size} to {to}", why, Risk.Check, [(sizeAt, to)]);
        if (r.Type == "aws_eks_node_group")
        {
            string now = r.Get("instance_types.0") as string ?? "t3.medium";
            if (r.Get("launch_template") is null && Swap(now, SameChip, book, "ec2/linux/") is { } n) yield return new("newer", $"{now} to {n}", "The same size with the same x86 processor type, at a lower price. Nodes are replaced one by one.", Risk.Check, [("instance_types", new List<object?> { n })]);
            if (r.Get("launch_template") is null && Swap(now, Arm, book, "ec2/linux/") is { } a) yield return new("arm", $"{now} to {a}", "The same size on Graviton. Container images must have an ARM build, and ami_type must be an ARM one.", Risk.Check, [("instance_types", new List<object?> { a })]);
        }
        if (r.Type is "aws_docdb_cluster_instance" or "aws_neptune_cluster_instance" && Swap(T("instance_class"), Arm, book, (r.Type.Contains("docdb") ? "docdb/" : "neptune/"), "db.") is { } dg)
            yield return new("arm", $"{T("instance_class")} to {dg}", "The same size on Graviton. AWS runs the database, so nothing has to be rebuilt. It needs one restart.", Risk.Check, [("instance_class", dg)]);
        if (r.Type == "aws_rds_cluster_instance" && Swap(T("instance_class"), Arm, book, $"rds/{(T("engine") == "" ? "aurora-postgresql" : T("engine"))}/single/", "db.") is { } ag)
            yield return new("arm", $"{T("instance_class")} to {ag}", "The same size on Graviton. AWS runs the database, so nothing has to be rebuilt. It needs one restart.", Risk.Check, [("instance_class", ag)]);
        if (r.Type == "aws_msk_cluster" && Swap(T("broker_node_group_info.0.instance_type"), Arm, book, "msk/", "kafka.") is { } mg)
            yield return new("arm", $"{T("broker_node_group_info.0.instance_type")} to {mg}", "The same size on Graviton. Brokers are replaced one by one.", Risk.Check, [("broker_node_group_info.0.instance_type", mg)]);
        if (r.Type == "aws_opensearch_domain" && T("cluster_config.0.instance_type").Split('.') is [var of, var os, "search"])
            foreach (var to in (Arm.GetValueOrDefault(of) ?? []).Select(f => $"{f}.{os}.search").Where(t => book.Find("opensearch/" + t) is { } x && x.First < book.Find($"opensearch/{of}.{os}.search")?.First).Take(1))
                yield return new("arm", $"{of}.{os}.search to {to}", "The same size on Graviton. The domain is copied to new nodes while it runs.", Risk.Check, [("cluster_config.0.instance_type", to)]);
        if (r.Type == "aws_opensearch_domain" && Evaluator.Num(r.Get("ebs_options.0.volume_size")) > 0 && (r.Get("ebs_options.0.volume_type") ?? "gp2") is "gp2")
            yield return new("gp3", "gp2 disks to gp3", "Same or better speed for less.", Risk.Check, [("ebs_options.0.volume_type", "gp3")]);
        if (r.Type == "aws_ecs_task_definition" && (r.Get("runtime_platform.0.cpu_architecture") ?? "X86_64") is "X86_64" && (r.Get("requires_compatibilities") as List<object?>)?.Contains("FARGATE") == true)
            yield return new("arm", "Run on ARM", "The same size at a lower price. Container images must have an ARM build.", Risk.Check, [("runtime_platform", new List<object?> { new Dictionary<string, object?> { ["cpu_architecture"] = "ARM64" } })], "Add runtime_platform { cpu_architecture = \"ARM64\" }");
        if (r.Type == "aws_codebuild_project" && T("environment.0.type") == "LINUX_CONTAINER" && T("environment.0.compute_type") is "BUILD_GENERAL1_SMALL" or "BUILD_GENERAL1_LARGE")
            yield return new("arm", "Build on ARM", "The same size at a lower price. The build image must have an ARM version.", Risk.Check, [("environment.0.type", "ARM_CONTAINER")]);
        if (r.Type == "azurerm_service_plan" && T("sku_name") is { Length: > 0 } plan)
        {
            string[] offers = plan.ToUpperInvariant() switch { "P1V2" or "S1" => ["P0V3"], "P2V2" or "S2" => ["P1V3"], "P3V2" or "S3" => ["P2V3"], _ => [] };
            if (Cheaper(book, T("os_type") == "Windows" ? "az/app/windows/" : "az/app/linux/", plan.ToUpperInvariant(), offers) is { } v3) yield return new("plan-generation", $"{plan} to {v3}", "The newer generation gives at least the same processors and memory for less.", Risk.Check, [("sku_name", v3)]);
        }

        // ---- disks
        foreach (var (at, typeKey, sizeKey) in Disks(r))
            if (r.Get(at + typeKey) is "io1" or "io2" && Evaluator.Num(r.Get(at + "iops")) is <= 16000 and var iops)
                yield return new("io-disk" + at, $"{r.Get(at + typeKey)} disk to gp3", "gp3 reaches the same number of operations and is far cheaper. io2 answers faster and lasts longer, so check that the workload does not need it.", Risk.Check, [(at + typeKey, "gp3"), (at + "iops", Math.Max(3000, iops)), (at + "throughput", 500m)]);
        if (r.Type == "aws_db_instance" && r.Get("storage_type") is "io1" or "io2" && Evaluator.Num(r.Get("iops")) is <= 12000)
            yield return new("io-disk", $"{T("storage_type")} storage to gp3", "From 400 GB up, gp3 includes 12,000 operations a second. Answers can be a little slower, so check the load.", Risk.Check, [("storage_type", "gp3"), ("iops", null)], "Set storage_type = \"gp3\" and remove iops");
        if (r.Type == "k8s_volume_claim" && Clouds.Of(r.Region) == Cloud.Aws && !T("storage_class").Contains("gp3") && (T("storage_class") == "" || T("storage_class").Contains("gp2")))
            yield return new("storage-class", "gp2 volume to gp3", "Same or better speed for less. The cluster needs a gp3 storage class.", Risk.Check, [("storage_class", "gp3")], "Set storageClassName: gp3");

        // ---- support that has ended
        string engine = r.Type switch { "aws_eks_cluster" => "eks", "aws_db_instance" or "aws_rds_cluster" => T("engine"), _ => "" }, versionAt = engine == "eks" ? "version" : "engine_version";
        if (engine != "" && r.Get(versionAt) is { } ver && ver is not Unknown && Lifecycle.Find(engine, Evaluator.Text(ver)) is { } life && life.Ends <= config.Today)
        {
            string to = engine switch { "eks" => Lifecycle.All.First(v => v.Engine == "eks" && v.Ends > config.Today.AddMonths(6)).Number, "postgres" or "aurora-postgresql" => "16", _ => "8.4" };
            if (engine == "aurora-mysql") to = "8.0.mysql_aurora.3.08.0";
            yield return new("extended-support", $"{life.Name} to {(engine == "aurora-mysql" ? "Aurora MySQL 3" : to)}", $"Standard support ended on {life.Ends:yyyy-MM-dd} and AWS now adds a charge. {(engine == "eks" ? "Kubernetes moves one version at a time." : "Test the application with the new version first.")}", Risk.Decide, [(versionAt, to)], $"Upgrade to {to} step by step, then set {versionAt} = \"{to}\"");
        }

        // ---- things nobody uses. Only when the whole project is visible, so not for single parts of a stack.
        bool Used(params string[] types) => project.Resources.Any(o => types.Contains(o.Type) && Refers(o.Values, r));
        if (r.Type == "aws_eip" && r.Get("instance") is null && r.Get("network_interface") is null && !Used("aws_nat_gateway", "aws_eip_association", "aws_lb", "aws_instance"))
            yield return new("unused-ip", "Remove an address that nothing uses", "Nothing in this code uses the address, and AWS charges for it all the same.", Risk.Decide, [("_removed", true)], "Remove the resource, or attach it");
        if (r.Type == "aws_ebs_volume" && project.Resources.Any(o => o.Type is "aws_instance" or "aws_launch_template" or "aws_autoscaling_group") && !Used("aws_volume_attachment", "aws_dlm_lifecycle_policy"))
            yield return new("unused-disk", "Remove a disk that nothing uses", "Nothing in this code attaches the disk. Make a snapshot first if the data matters.", Risk.Decide, [("_removed", true)], "Remove the resource, or attach it");
        if (r.Type == "azurerm_managed_disk" && project.Resources.Any(o => o.Type.EndsWith("virtual_machine")) && !Used("azurerm_virtual_machine_data_disk_attachment", "azurerm_virtual_machine"))
            yield return new("unused-disk", "Remove a disk that nothing uses", "Nothing in this code attaches the disk. Make a snapshot first if the data matters.", Risk.Decide, [("_removed", true)], "Remove the resource, or attach it");
        if (r.Type is "aws_lb" or "aws_alb" && r.Native is null && !Used("aws_lb_listener", "aws_alb_listener"))
            yield return new("unused-balancer", "Remove a load balancer without listeners", "It cannot receive traffic, because no listener in this code uses it.", Risk.Decide, [("_removed", true)], "Remove the resource, or add a listener");

        // ---- price models
        if (r.Type == "aws_rds_cluster" && T("engine").StartsWith("aurora") && config.UsageOf(r, "io_millions") is not null)
        {
            bool fast = T("storage_type") == "aurora-iopt1";
            yield return new("aurora-io", fast ? "Standard storage" : "I/O-Optimized storage", $"With the usage you gave, {(fast ? "paying for each request costs less" : "a fixed price without request charges costs less")}.", Risk.Check, [("storage_type", fast ? "" : "aurora-iopt1")]);
        }
        if (r.Type == "aws_dynamodb_table" && T("billing_mode") != "PAY_PER_REQUEST" && config.UsageOf(r, "writes_millions") is not null)
            yield return new("dynamodb-mode", "Pay for each request", "With the usage you gave, reserved capacity costs more than single requests.", Risk.Check, [("billing_mode", "PAY_PER_REQUEST")]);
        if (r.Type == "aws_glue_job" && T("execution_class") != "FLEX")
            yield return new("glue-flex", "Run on spare capacity", "FLEX jobs can start later and take longer. That suits nightly jobs.", Risk.Check, [("execution_class", "FLEX")]);
        if (r.Type == "aws_ssm_parameter" && T("tier") == "Advanced" && r.Get("value") is string { Length: < 4096 } && r.Get("policies") is null)
            yield return new("ssm-tier", "Standard parameter", "The value fits in 4 KB, so the free tier is enough. AWS needs the parameter to be created again.", Risk.Check, [("tier", "Standard")]);
        if (r.Type == "aws_kinesis_stream" && Evaluator.Num(r.Get("shard_count")) > 1)
            yield return new("fewer-shards", "On-demand stream", "At the expected amount of data, paying for the data costs less than keeping the shards.", Risk.Check, [("stream_mode_details", new List<object?> { new Dictionary<string, object?> { ["stream_mode"] = "ON_DEMAND" } })], "Add stream_mode_details { stream_mode = \"ON_DEMAND\" } and remove shard_count");

        if (!test) yield break;
        const string lead = "The name or tags say this is not production. ";
        foreach (var s in OutsideProduction.Where(s => s.Type == r.Type))
        {
            object? now = r.Get(s.Path);
            bool hit = s.From == "[]" ? now is List<object?> { Count: > 0 } : now is null ? s.From is "Regular" or "ON_DEMAND" or "false" : now is not Unknown && Evaluator.Text(now) == s.From;
            if (hit) yield return new(s.Check, s.Title, lead + s.Why, Risk.Decide, [(s.Path, s.To)], s.From == "[]" ? "Remove the high_availability block" : null);
        }
        if (r.Type == "azurerm_mssql_database" && T("sku_name").StartsWith("BC_")) yield return new("database-tier", "General Purpose database", lead + "Business Critical runs several copies on fast disks.", Risk.Decide, [("sku_name", "GP" + T("sku_name")[2..])]);
        if (r.Type == "aws_elasticache_replication_group" && Evaluator.Num(r.Get("num_cache_clusters")) > 1) yield return new("replicas", "One cache node", lead + "Each extra node costs as much as the first.", Risk.Decide, [("num_cache_clusters", 1m)], r.Get("automatic_failover_enabled") is true ? "Set num_cache_clusters = 1 and automatic_failover_enabled = false" : null);
        if (r.Type == "k8s_workload" && r.Get("kind") is "Deployment" && Evaluator.Num(r.Get("replicas")) > 1 && r.Get("max_replicas") is null) yield return new("replicas", "One pod", lead + "Each extra pod reserves the same share of a node.", Risk.Decide, [("replicas", 1m)]);
        if (r.Type == "aws_nat_gateway" && project.Resources.Where(o => o.Type == "aws_nat_gateway" && o.Region == r.Region && !config.IsProduction(o)).ToList() is { Count: > 1 } nats && nats[0] != r && r.Get("vpc_id") is null)
            yield return new("one-nat", "Share one NAT gateway", lead + "One gateway can serve all zones. If its zone fails, the others lose access to the internet.", Risk.Decide, [("_removed", true)], "Keep one gateway and point the other route tables to it");
        if (config.ScheduleOf(r) is null && r.Type is "aws_instance" or "aws_db_instance" or "aws_rds_cluster_instance" or "aws_docdb_cluster_instance" or "azurerm_linux_virtual_machine" or "azurerm_windows_virtual_machine" or "azurerm_postgresql_flexible_server" or "azurerm_mysql_flexible_server" or "google_compute_instance" or "aws_sagemaker_notebook_instance" or "aws_autoscaling_group" or "aws_eks_node_group")
            yield return new("off-hours", "Switch off at night and on weekends", lead + "12 hours on 5 days is 60 of 168 hours. Disks are still paid for.", Risk.Decide, [("_schedule", 60m)], "Stop it with a scheduler, then add schedule \"" + r.Declaration + "\" { hours_per_week = 60 } to forebill.hcl");
    }

    static bool Refers(object? v, Resource to) => v switch
    {
        Unknown u => u.Ref is { } x && (x == to.Address || x == to.Declaration),
        Dictionary<string, object?> d => d.Values.Any(i => Refers(i, to)), List<object?> l => l.Any(i => Refers(i, to)), _ => false,
    };

    /// <summary>Things worth knowing that have no exact price, so no number is given.</summary>
    public static List<(string Address, string Text)> Advice(Project project, Config config)
    {
        var list = new List<(string, string)>();
        var res = project.Resources; bool Any(string type) => res.Any(r => r.Type == type);
        if (Any("aws_nat_gateway") && !res.Any(r => r.Type == "aws_vpc_endpoint" && (r.Get("vpc_endpoint_type") ?? "Gateway") is "Gateway") && (Any("aws_s3_bucket") || Any("aws_dynamodb_table")))
            list.Add((res.First(r => r.Type == "aws_nat_gateway").Declaration, "Traffic to S3 and DynamoDB may pass the NAT gateway and is paid for by the GB. A gateway endpoint is free."));
        foreach (var r in res.DistinctBy(r => r.Declaration))
        {
            bool Has(string type) => res.Any(o => o.Type == type && Refers(o.Values, r));
            if (r.Type == "aws_s3_bucket" && r.Native is null && !Has("aws_s3_bucket_lifecycle_configuration") && r.Get("lifecycle_rule") is null) list.Add((r.Declaration, "No lifecycle rule: old objects and unfinished uploads are kept and paid for forever."));
            if (r.Type == "aws_ecr_repository" && !Has("aws_ecr_lifecycle_policy") && r.Get("lifecycle_policy") is null) list.Add((r.Declaration, "No lifecycle policy: every old image is kept and paid for."));
            if (r.Type == "aws_elb") list.Add((r.Declaration, "Classic load balancers are the old generation. An application load balancer costs a little less for each hour."));
            if (r.Type == "aws_lambda_function" && r.Get("reserved_concurrent_executions") is null && !config.IsProduction(r)) list.Add((r.Declaration, "No concurrency limit: a loop in a test function can use the limit of the whole account."));
            if (r.Type == "k8s_workload" && r.Get("missing_requests") is true) list.Add((r.Declaration, "Some containers set no CPU or memory requests, so nobody can tell what they cost."));
            if (r.Type == "k8s_workload" && Evaluator.Num(r.Get("cpu_limit")) is > 0 and var lim && Evaluator.Num(r.Get("cpu")) is > 0 and var req && lim >= req * 10) list.Add((r.Declaration, "The CPU limit is ten times the request or more. The node can run out of CPU before the scheduler notices."));
        }
        return list;
    }
}
