using Forebill.Hcl;
using Forebill.Loading;
using Forebill.Pricing;

namespace Forebill.Estimation;

public static partial class Estimator
{
    static readonly Dictionary<string, Action<Context>> Pricers = new()
    {
        ["aws_instance"] = Instance, ["aws_autoscaling_group"] = ScalingGroup, ["aws_ebs_volume"] = Volume, ["aws_eip"] = c => c.Add("Public IPv4 address", "hours", Hours, "vpc/ipv4"),
        ["aws_nat_gateway"] = Nat, ["aws_lb"] = LoadBalancer, ["aws_alb"] = LoadBalancer, ["aws_elb"] = ClassicBalancer,
        ["aws_db_instance"] = Database, ["aws_rds_cluster"] = AuroraCluster, ["aws_rds_cluster_instance"] = AuroraInstance,
        ["aws_elasticache_cluster"] = CacheCluster, ["aws_elasticache_replication_group"] = CacheGroup,
        ["aws_lambda_function"] = Lambda, ["aws_s3_bucket"] = Bucket, ["aws_dynamodb_table"] = Dynamo,
        ["aws_eks_cluster"] = Eks,
        ["aws_eks_node_group"] = NodeGroup, ["aws_ecs_service"] = EcsService, ["aws_cloudwatch_log_group"] = LogGroup,
        ["aws_cloudwatch_metric_alarm"] = c => c.Add("Alarm", "alarms", 1, "cloudwatch/alarm"),
        ["aws_kms_key"] = c => { c.Add("Key", "keys", 1, "kms/key"); c.AddUsage("Requests", "requests", "requests_millions", "kms/requests", 1_000_000); },
        ["aws_secretsmanager_secret"] = c => c.Add("Secret", "secrets", 1, "secrets/secret"),
        ["aws_sqs_queue"] = c => c.AddUsage("Requests", "requests", "requests_millions", c.Flag("fifo_queue") ? "sqs/fifo" : "sqs/standard", 1_000_000),
        ["aws_efs_file_system"] = c => c.AddUsage("Storage", "GB-month", "storage_gb", "efs/storage", note: "Standard storage class. Throughput charges are not included."),
        ["aws_ecr_repository"] = c => c.AddUsage("Image storage", "GB-month", "storage_gb", "ecr/storage"),
        ["aws_vpc_endpoint"] = Endpoint, ["aws_route53_zone"] = c => c.Add("Hosted zone", "zones", 1, "route53/zone", note: "DNS queries are not included."),
        ["aws_opensearch_domain"] = OpenSearch,
    };

    static void Compute(Context c, string type, Quantity instances, Basis basis, string? usageKey = null)
    {
        bool windows = c.Config.TextOf(c.R, "os") == "windows" || c.R.Type == "aws_instance" && c.Flag("get_password_data");
        c.Add($"{type}, on demand{(windows ? ", Windows" : "")}", "hours", instances * Hours, $"ec2/{(windows ? "windows" : "linux")}/{type}", basis, usageKey);
        string family = type.Split('.')[0];
        if (family is "t3" or "t3a" or "t4g" && c.Has("ec2/credits/" + family) && c.Text("credit_specification.0.cpu_credits", "unlimited") == "unlimited")
            c.AddUsage("CPU credits above baseline", "vCPU-hours", "cpu_credit_hours", "ec2/credits/" + family);
    }

    static void SpotCompute(Context c, string type, Quantity n, Basis basis)
    {
        if (!c.Has("spot/ec2/linux/" + type)) { c.Note("There is no spot price for this type here, so the on-demand price is shown."); Compute(c, type, n, basis, "instances"); return; }
        c.Add($"{type}, spot", "hours", n * Hours, "spot/ec2/linux/" + type, basis, "instances", "The average spot price of the last month. It changes with demand.");
    }

    static void Disk(Context c, Resource from, string at, string label, string typeName, string sizeName, decimal defaultSize, Quantity n, Basis basis, string defaultType = "gp2")
    {
        string type = c.Text(from, at + typeName, defaultType);
        decimal size = c.Number(from, at + sizeName, defaultSize);
        c.Add($"{label}, {type}", "GB-month", n * size, "ebs/storage/" + type, basis);
        decimal iops = c.Number(from, at + "iops", type == "gp3" ? 3000 : 0);
        if (type is "io1" or "io2") c.Add($"{label}, IOPS", "IOPS-month", n * iops, "ebs/iops/" + type, basis);
        if (type != "gp3") return;
        c.Add($"{label}, IOPS above 3000", "IOPS-month", n * Math.Max(0, iops - 3000), "ebs/iops/gp3", basis);
        c.Add($"{label}, throughput above 125 MB/s", "MB/s-month", n * Math.Max(0, c.Number(from, at + "throughput", 125) - 125), "ebs/throughput/gp3", basis);
    }

    static void Instance(Context c)
    {
        string tenancy = c.Text("tenancy", "default");
        if (tenancy != "default") throw new NotPricedException($"tenancy {tenancy} is not supported");
        string? type = null;
        if (c.R.Get("instance_type") is null && Template(c, "launch_template.0") is { } lt) type = c.Need(lt, "instance_type");
        Compute(c, type ?? c.Need("instance_type"), 1, Basis.Code);
        Disk(c, c.R, "root_block_device.0.", "Root disk", "volume_type", "volume_size", 8, 1, Basis.Code);
        if (c.R.Get("root_block_device.0.volume_size") is null) c.Note("The root disk size comes from the image. 8 GB is assumed.");
        for (int i = 0; i < c.Count("ebs_block_device"); i++) Disk(c, c.R, $"ebs_block_device.{i}.", $"Disk {i + 1}", "volume_type", "volume_size", 8, 1, Basis.Code);
        if (c.Flag("associate_public_ip_address")) c.Add("Public IPv4 address", "hours", Hours, "vpc/ipv4");
    }

    static Resource? Template(Context c, string at) => c.Project.Linked(c.R.Get(at + ".id")) ?? c.Project.Linked(c.R.Get(at + ".name"));

    static (Quantity Q, Basis B) Scaling(Context c, string min, string desired, string max)
    {
        if (c.Config.UsageOf(c.R, "instances") is { } given) return (given, Basis.Given);
        decimal lo = c.Number(min, 1), d = c.Number(desired, lo), hi = Math.Max(c.Number(max, d), d);
        return (new(Math.Min(lo, d), d, hi), lo == hi ? Basis.Code : Basis.Scaling);
    }

    static void ScalingGroup(Context c)
    {
        var (q, basis) = Scaling(c, "min_size", "desired_capacity", "max_size");
        const string mixed = "mixed_instances_policy.0.launch_template.0.";
        var t = Template(c, "launch_template.0") ?? Template(c, mixed + "launch_template_specification.0") ?? c.Project.Linked(c.R.Get("launch_configuration"))
            ?? throw new NotPricedException("its launch template was not found");
        string type = c.R.Get(mixed + "override.0.instance_type") is string first ? first : c.Need(t, "instance_type");
        if (c.Count("mixed_instances_policy") > 0) c.Note($"Mixed instances: priced as {type} on demand. Spot capacity will cost less.");
        Compute(c, type, q, basis, "instances");
        if (t.Type == "aws_launch_configuration") Disk(c, t, "root_block_device.0.", "Root disk", "volume_type", "volume_size", 8, q, basis);
        else for (int i = 0; i < Math.Max(1, (t.Get("block_device_mappings") as List<object?>)?.Count ?? 0); i++)
            Disk(c, t, $"block_device_mappings.{i}.ebs.0.", $"Disk {i + 1}", "volume_type", "volume_size", 8, q, basis);
    }

    static void NodeGroup(Context c)
    {
        var (q, basis) = Scaling(c, "scaling_config.0.min_size", "scaling_config.0.desired_size", "scaling_config.0.max_size");
        var t = Template(c, "launch_template.0");
        string type = c.R.Get("instance_types.0") is string s ? s : t?.Get("instance_type") as string ?? "t3.medium";
        if (c.R.Get("instance_types") is Unknown u) throw new NotPricedException($"instance_types is not known: {u.Reason}");
        if (c.Text("capacity_type", "ON_DEMAND") == "SPOT") SpotCompute(c, type, q, basis);
        else Compute(c, type, q, basis, "instances");
        if (t?.Get("block_device_mappings.0.ebs") is not null) Disk(c, t, "block_device_mappings.0.ebs.0.", "Node disk", "volume_type", "volume_size", 20, q, basis);
        else c.Add("Node disk, gp2", "GB-month", q * c.Number("disk_size", 20), "ebs/storage/gp2", basis);
    }

    static void Volume(Context c)
    {
        if (c.R.Get("size") is null) throw new NotPricedException("size is not set");
        Disk(c, c.R, "", "Storage", "type", "size", 0, 1, Basis.Code);
    }

    static void Nat(Context c)
    {
        c.Add("Gateway", "hours", Hours, "nat/hours");
        c.AddUsage("Data processed", "GB", "data_gb", "nat/gb");
    }

    static void LoadBalancer(Context c)
    {
        string kind = c.Text("load_balancer_type", "application");
        c.Add($"Load balancer, {kind}", "hours", Hours, $"elb/{kind}/hours");
        c.AddUsage("Capacity units", "LCU-hours", "lcu", $"elb/{kind}/lcu", Hours);
        if (c.Flag("internal") || kind == "gateway") return;
        int zones = Math.Max(c.Count("subnets"), c.Count("subnet_mapping"));
        c.Add("Public IPv4 addresses", "hours", Hours * Math.Max(2, zones), "vpc/ipv4", note: zones < 2 ? "Two zones are assumed." : null);
        c.AddUsage("Data sent to the internet", "GB", "egress_gb", "transfer/out");
    }

    static void ClassicBalancer(Context c)
    {
        c.Add("Load balancer, classic", "hours", Hours, "elb/classic/hours");
        c.AddUsage("Data processed", "GB", "data_gb", "elb/classic/gb");
        if (!c.Flag("internal")) c.AddUsage("Data sent to the internet", "GB", "egress_gb", "transfer/out");
    }

    static void Database(Context c)
    {
        var source = c.Project.Linked(c.R.Get("replicate_source_db")) ?? c.R;
        string engine = c.Need(source, "engine").ToLowerInvariant();
        if (engine is not ("postgres" or "mysql" or "mariadb" or "sqlserver-ex" or "sqlserver-web" or "sqlserver-se" or "sqlserver-ee" or "oracle-se2" or "oracle-ee")) throw new NotPricedException($"engine {engine} is not supported yet");
        string az = c.Flag("multi_az") ? "multi" : "single", type = c.Need("instance_class");
        c.Add($"{engine} {type}{(az == "multi" ? ", two zones" : "")}", "hours", Hours, $"rds/{engine}/{az}/{type}");
        Extended(c, source, engine, type, az == "multi" ? 2 : 1);
        decimal size = c.Number(c.R.Get("allocated_storage") is null ? source : c.R, "allocated_storage", 0);
        if (size == 0) { c.Note("Storage size is not set, so storage is not included."); return; }
        string kind = c.Text("storage_type", c.R.Get("iops") is null ? "gp2" : "io1");
        decimal most = Math.Max(size, c.Number("max_allocated_storage", size));
        c.Add($"Storage, {kind}", "GB-month", new Quantity(size, size, most), $"rds/storage/{kind}/{az}", most > size ? Basis.Scaling : Basis.Code, note: most > size ? $"Storage may grow by itself to {most:0} GB." : null);
        if (kind is "io1" or "io2") c.Add("Provisioned IOPS", "IOPS-month", c.Number("iops", 1000), $"rds/iops/{kind}/{az}");
        if (kind == "gp3") { decimal free = size >= 400 ? 12000 : 3000; c.Add($"IOPS above {free:0}", "IOPS-month", Math.Max(0, c.Number("iops", free) - free), $"rds/iops/gp3/{az}"); decimal speed = size >= 400 ? 500 : 125; c.Add($"Throughput above {speed:0} MB/s", "MB/s-month", Math.Max(0, c.Number("storage_throughput", speed) - speed), $"rds/throughput/gp3/{az}"); }
        c.AddUsage("Extra backup storage", "GB-month", "extra_backup_gb", "rds/backup");
    }

    /// <summary>AWS adds a charge for each vCPU once a database version is past its end of standard support.</summary>
    static void Extended(Context c, Resource source, string engine, string type, int copies)
    {
        string version = source.Get("engine_version") as string ?? c.R.Get("engine_version") as string ?? "";
        if (Lifecycle.Find(engine, version) is not { } life) return;
        if (life.Ends > c.Config.Today) { if (life.Ends < c.Config.Today.AddMonths(12)) c.Note($"{life.Name} leaves standard support on {life.Ends:yyyy-MM-dd}. After that AWS adds a charge for each vCPU."); return; }
        if (Lifecycle.Cpus(type) is not { } cpus) { c.Note($"{life.Name} is past its standard support. AWS adds a charge for each vCPU that is not included here."); return; }
        // The third year costs twice as much. A version whose support has not ended yet is not in the price list, so its predecessor stands in.
        bool third = c.Config.Today > life.Ends.AddYears(2); string lead = third ? "rds/extended/yr3/" : "rds/extended/", name = life.PriceKey["rds/extended/".Length..];
        string? key = new[] { name }.Concat(Lifecycle.All.Where(v => v.Engine == engine).OrderByDescending(v => v.Ends).Select(v => v.PriceKey["rds/extended/".Length..])).Select(n => lead + n).FirstOrDefault(c.Has);
        if (key is null) { c.Note($"{life.Name} is past its standard support, but there is no price for the extra charge."); return; }
        c.Add($"Extended support for {life.Name}{(third ? ", third year" : "")}", "vCPU-hours", Hours * cpus * copies, key, note: $"Standard support ended on {life.Ends:yyyy-MM-dd}. Upgrading the database removes this charge.");
    }

    static void Eks(Context c)
    {
        c.Add("Control plane", "hours", Hours, "eks/cluster");
        if (c.R.Get("version") is not { } v || Lifecycle.Find("eks", Evaluator.Text(v)) is not { } life) return;
        if (life.Ends > c.Config.Today) { if (life.Ends < c.Config.Today.AddMonths(12)) c.Note($"{life.Name} leaves standard support on {life.Ends:yyyy-MM-dd}. After that the control plane costs six times as much."); }
        else if (c.Text("upgrade_policy.0.support_type", "EXTENDED") == "EXTENDED") c.Add($"Extended support for {life.Name}", "hours", Hours, "eks/extended", note: $"Standard support ended on {life.Ends:yyyy-MM-dd}. Upgrading removes this charge.");
    }

    static void AuroraCluster(Context c)
    {
        string engine = c.Text("engine", "aurora-mysql");
        if (!engine.StartsWith("aurora")) throw new NotPricedException($"a Multi-AZ cluster with engine {engine} is not supported yet");
        if (c.Text("storage_type", "") == "aurora-iopt1") { c.AddUsage("Storage, I/O-Optimized", "GB-month", "storage_gb", "aurora/storage-iopt"); return; }
        c.AddUsage("Storage", "GB-month", "storage_gb", "aurora/storage");
        c.AddUsage("Storage requests", "requests", "io_millions", "aurora/io", 1_000_000);
    }

    static void AuroraInstance(Context c)
    {
        var cluster = c.Project.Linked(c.R.Get("cluster_identifier"));
        string engine = c.R.Get("engine") is string e ? e : cluster?.Get("engine") as string ?? "aurora-mysql";
        string type = c.Need("instance_class");
        bool fast = cluster?.Get("storage_type") is "aurora-iopt1"; string acuKey = fast ? "aurora/acu-iopt" : "aurora/acu";
        if (type != "db.serverless") { c.Add($"{engine} {type}{(fast ? ", I/O-Optimized" : "")}", "hours", Hours, $"rds/{engine}/{(fast ? "iopt" : "single")}/{type}"); Extended(c, cluster ?? c.R, engine, type, 1); return; }
        if (c.Config.UsageOf(c.R, "acu") is { } acu) { c.Add("Serverless capacity", "ACU-hours", acu * Hours, acuKey, Basis.Given, "acu"); return; }
        if (cluster?.Get("serverlessv2_scaling_configuration.0") is null) throw new NotPricedException("the scaling limits of its cluster were not found");
        decimal lo = c.Number(cluster, "serverlessv2_scaling_configuration.0.min_capacity", 0.5m), hi = c.Number(cluster, "serverlessv2_scaling_configuration.0.max_capacity", 1);
        c.Add("Serverless capacity", "ACU-hours", new Quantity(lo, lo + (hi - lo) / 4, hi) * Hours, acuKey, Basis.Scaling, "acu", "Expected is one quarter of the way from the minimum to the maximum.");
    }

    static void CacheCluster(Context c)
    {
        if (c.R.Get("replication_group_id") is not null) return;
        c.Add($"{c.Text("engine", "redis")} {c.Need("node_type")}", "node-hours", Hours * c.Number("num_cache_nodes", 1), $"cache/{c.Text("engine", "redis")}/{c.Need("node_type")}");
    }

    static void CacheGroup(Context c)
    {
        decimal nodes = c.R.Get("num_node_groups") is not null || c.R.Get("replicas_per_node_group") is not null
            ? c.Number("num_node_groups", 1) * (1 + c.Number("replicas_per_node_group", 0)) : c.Number("num_cache_clusters", 1);
        string engine = c.Text("engine", "redis");
        c.Add($"{engine} {c.Need("node_type")}", "node-hours", Hours * nodes, $"cache/{engine}/{c.Need("node_type")}");
    }

    static void Lambda(Context c)
    {
        string arch = c.R.Get("architectures.0") as string ?? "x86_64";
        decimal memory = c.Number("memory_size", 128) / 1024;
        var (req, b1) = c.Usage("requests_millions"); var (ms, b2) = c.Usage("duration_ms");
        decimal timeout = c.Number("timeout", 3) * 1000;
        if (b2 == Basis.Assumed) ms = new(Math.Min(ms.Low, timeout), Math.Min(ms.Expected, timeout), Math.Min(ms.High, timeout));
        c.Add("Requests", "requests", req * 1_000_000, "lambda/requests/" + arch, b1, "requests_millions");
        c.Add($"Compute, {memory * 1024:0} MB, {arch}", "GB-seconds", req * ms * (1000 * memory), "lambda/gbs/" + arch, b1 == Basis.Assumed || b2 == Basis.Assumed ? Basis.Assumed : Basis.Given, "duration_ms");
    }

    static void Bucket(Context c)
    {
        c.AddUsage("Storage, Standard", "GB-month", "storage_gb", "s3/storage");
        c.AddUsage("Write and list requests", "requests", "writes_millions", "s3/write", 1_000_000);
        c.AddUsage("Read requests", "requests", "reads_millions", "s3/read", 1_000_000);
        c.AddUsage("Data sent to the internet", "GB", "egress_gb", "transfer/out");
    }

    static void Dynamo(Context c)
    {
        if (c.Text("billing_mode", "PROVISIONED") == "PAY_PER_REQUEST")
        {
            c.AddUsage("Write requests", "requests", "writes_millions", "dynamodb/write", 1_000_000);
            c.AddUsage("Read requests", "requests", "reads_millions", "dynamodb/read", 1_000_000);
        }
        else
        {
            if (c.Project.Resources.Any(x => x.Type == "aws_appautoscaling_target" && x.Get("service_namespace") is "dynamodb" && x.Get("resource_id") is Unknown u && u.Ref == c.R.Declaration)) c.Note("This table scales by itself. The capacity in the code is priced.");
            decimal read = c.Number("read_capacity", 1), write = c.Number("write_capacity", 1);
            for (int i = 0; i < c.Count("global_secondary_index"); i++) { read += c.Number($"global_secondary_index.{i}.read_capacity", 1); write += c.Number($"global_secondary_index.{i}.write_capacity", 1); }
            c.Add("Read capacity", "RCU-hours", read * Hours, "dynamodb/rcu"); c.Add("Write capacity", "WCU-hours", write * Hours, "dynamodb/wcu");
        }
        c.AddUsage("Storage", "GB-month", "storage_gb", "dynamodb/storage");
        if (c.Flag("point_in_time_recovery.0.enabled")) c.AddUsage("Point-in-time backup", "GB-month", "storage_gb", "dynamodb/pitr");
    }

    static void EcsService(Context c)
    {
        bool fargate = c.Text("launch_type", "") == "FARGATE" || (c.R.Get("capacity_provider_strategy.0.capacity_provider") as string)?.StartsWith("FARGATE") == true;
        if (!fargate) { c.Note("Tasks run on EC2 instances, which are priced on their own."); return; }
        var task = c.Project.Linked(c.R.Get("task_definition")) ?? throw new NotPricedException("its task definition was not found");
        string arch = (task.Get("runtime_platform.0.cpu_architecture") as string) == "ARM64" ? "arm64" : "x86_64";
        decimal cpu = Evaluator.Num(c.Need(task, "cpu")) ?? throw new NotPricedException("task cpu is not a number"), memory = Evaluator.Num(c.Need(task, "memory")) ?? throw new NotPricedException("task memory is not a number");
        Quantity tasks = c.Number("desired_count", 1); var basis = Basis.Code;
        if (c.Config.UsageOf(c.R, "tasks") is { } given) { tasks = given; basis = Basis.Given; }
        else if (c.Project.Resources.FirstOrDefault(x => x.Type == "aws_appautoscaling_target" && x.Get("resource_id") switch { Unknown u => u.Ref == c.R.Declaration, string id => c.R.Get("name") is string name && id.EndsWith("/" + name), _ => false }) is { } scale)
        {
            decimal lo = c.Number(scale, "min_capacity", tasks.Low), hi = c.Number(scale, "max_capacity", tasks.High);
            tasks = new(lo, Math.Clamp(tasks.Expected, lo, Math.Max(lo, hi)), Math.Max(lo, hi)); basis = Basis.Scaling;
        }
        c.Add("Fargate CPU", "vCPU-hours", tasks * (cpu / 1024 * Hours), "fargate/cpu/" + arch, basis, "tasks");
        c.Add("Fargate memory", "GB-hours", tasks * (memory / 1024 * Hours), "fargate/memory/" + arch, basis, "tasks");
    }

    static void LogGroup(Context c)
    {
        var (gb, basis) = c.Usage("ingest_gb");
        c.Add("Logs written", "GB", gb, "logs/ingest", basis, "ingest_gb");
        decimal days = c.Number("retention_in_days", 0);
        // AWS bills archived logs after compression; its pricing page uses 0.15 as the compressed size.
        decimal months = days == 0 ? 12 : Math.Min(12, days / 30);
        c.Add("Logs kept", "GB-month", gb * (months * 0.15m), "logs/storage", basis, "ingest_gb", days == 0 ? "Logs are never deleted. The amount after 12 months is shown, and it keeps growing." : null);
    }

    static void Endpoint(Context c)
    {
        string kind = c.Text("vpc_endpoint_type", "Gateway");
        if (kind == "Gateway") return;
        if (kind != "Interface") throw new NotPricedException($"endpoint type {kind} is not supported yet");
        c.Add("Interface endpoint", "hours", Hours * Math.Max(1, c.Count("subnet_ids")), "vpce/hours");
        c.AddUsage("Data processed", "GB", "data_gb", "vpce/gb");
    }

    static void OpenSearch(Context c)
    {
        string type = c.Text("cluster_config.0.instance_type", "m4.large.search"); decimal n = c.Number("cluster_config.0.instance_count", 1);
        c.Add(type, "hours", Hours * n, "opensearch/" + type);
        if (c.Flag("cluster_config.0.dedicated_master_enabled"))
        {
            string master = c.Text("cluster_config.0.dedicated_master_type", type);
            c.Add($"Master nodes, {master}", "hours", Hours * c.Number("cluster_config.0.dedicated_master_count", 3), "opensearch/" + master);
        }
        if (!c.Flag("ebs_options.0.ebs_enabled")) return;
        string disk = c.Text("ebs_options.0.volume_type", "gp2");
        c.Add($"Storage, {disk}", "GB-month", n * c.Number("ebs_options.0.volume_size", 10), "opensearch/storage/" + disk);
    }
}
