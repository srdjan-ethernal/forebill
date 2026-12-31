using Forebill.Hcl;
using Forebill.Loading;

namespace Forebill.Estimation;

/// <summary>AWS services beyond the common ones.</summary>
public static partial class Estimator
{
    static void Emr(Context c, string label, string type, decimal n)
    {
        c.Add($"{label}, {type}", "hours", Hours * n, "ec2/linux/" + type); c.Add($"EMR charge, {type}", "hours", Hours * n, "emr/" + type);
    }

    static readonly Dictionary<string, Action<Context>> MoreAws = new()
    {
        ["aws_sns_topic"] = c => { c.AddUsage("Messages published", "requests", "requests_millions", "sns/requests", M); c.AddUsage("HTTP deliveries", "deliveries", "http_millions", "sns/http", M); c.AddUsage("Emails", "emails", "emails_thousands", "sns/email", 1000); },
        ["aws_sfn_state_machine"] = c =>
        {
            if (c.Text("type", "STANDARD") == "STANDARD") { c.AddUsage("State transitions", "transitions", "transitions_thousands", "sfn/transitions", 1000); return; }
            c.AddUsage("Requests", "requests", "transitions_thousands", "sfn/express", 1000);
            c.Note("Run time of express workflows is not included.");
        },
        ["aws_api_gateway_rest_api"] = c => c.AddUsage("Requests, REST", "requests", "requests_millions", "apigw/rest", M),
        ["aws_apigatewayv2_api"] = c => c.AddUsage(c.Text("protocol_type", "HTTP") == "HTTP" ? "Requests, HTTP" : "Messages, WebSocket", "requests", "requests_millions", c.Text("protocol_type", "HTTP") == "HTTP" ? "apigw/http" : "apigw/messages", M),
        ["aws_api_gateway_stage"] = c => { if (c.Flag("cache_cluster_enabled")) c.Add($"Cache, {c.Text("cache_cluster_size", "0.5")} GB", "hours", Hours, "apigw/cache/" + c.Text("cache_cluster_size", "0.5")); },
        ["aws_kinesis_stream"] = c =>
        {
            if (c.Text("stream_mode_details.0.stream_mode", "PROVISIONED") == "ON_DEMAND") { c.Add("Stream, on demand", "hours", Hours, "kinesis/stream"); c.AddUsage("Data written", "GB", "data_gb", "kinesis/in"); c.AddUsage("Data read", "GB", "data_gb", "kinesis/out"); return; }
            c.Add("Shards", "shard-hours", Hours * c.Number("shard_count", 1), "kinesis/shard"); c.AddUsage("Data written", "25 KB units", "data_gb", "kinesis/put", 1024m * 1024 / 25);
        },
        ["aws_kinesis_firehose_delivery_stream"] = c => c.AddUsage("Data delivered", "GB", "data_gb", "firehose/gb"),
        ["aws_msk_cluster"] = c =>
        {
            decimal n = c.Number("number_of_broker_nodes", 3); string t = c.Need("broker_node_group_info.0.instance_type");
            c.Add($"Brokers, {t}", "hours", n * Hours, "msk/" + t.ToLowerInvariant());
            decimal gb = c.Number("broker_node_group_info.0.storage_info.0.ebs_storage_info.0.volume_size", 0);
            c.Add("Broker storage", "GB-month", n * gb, "msk/storage");
        },
        ["aws_redshift_cluster"] = c =>
        {
            string t = c.Need("node_type"); c.Add($"Nodes, {t}", "hours", Hours * c.Number("number_of_nodes", 1), "redshift/" + t);
            if (t.StartsWith("ra3")) c.AddUsage("Managed storage", "GB-month", "storage_gb", "redshift/storage");
        },
        ["aws_redshiftserverless_workgroup"] = c => c.AddUsage($"Compute at {c.Number("base_capacity", 128):0} RPU", "RPU-hours", "active_hours", "redshift/rpu", c.Number("base_capacity", 128)),
        ["aws_memorydb_cluster"] = c =>
        {
            string t = c.Need("node_type"), e = c.Text("engine", "redis"); decimal shards = c.Number("num_shards", 1), copies = c.Number("num_replicas_per_shard", 1) + 1;
            c.Add($"Nodes, {t}", "hours", Hours * shards * copies, $"memorydb/{e}/{t}"); c.AddUsage("Data written", "GB", "data_gb", "memorydb/written/" + e);
        },
        ["aws_dax_cluster"] = c => { string t = c.Need("node_type"); c.Add($"Nodes, {t}", "hours", Hours * c.Number("replication_factor", 1), "dax/" + t); },
        ["aws_globalaccelerator_accelerator"] = c => { c.Add("Accelerator", "hours", Hours, "accelerator/hours"); c.Note("The extra charge for each GB depends on both ends of the traffic and is not included."); },
        // The price list has no key for this in our books: 3 dollars a month in every region, the first three of an account are free.
        ["aws_cloudwatch_dashboard"] = c => c.Note("The first three dashboards of an account are free. Each one after that costs 3 US dollars a month."),
        ["aws_acmpca_certificate_authority"] = c =>
        {
            string kind = c.Text("usage_mode", "GENERAL_PURPOSE") == "SHORT_LIVED_CERTIFICATE" ? "short" : "general";
            c.Add("Private certificate authority", "months", 1, "acmpca/" + kind); c.AddUsage("Certificates", "certificates", "certificates", "acmpca/certificate/" + kind);
        },
        ["aws_dx_connection"] = c => { string b = c.Need("bandwidth"); c.Add($"Port, {b}", "hours", Hours, "dx/" + b.Replace("bps", "")); c.Note("Data sent out over the connection and the line of your provider are not included."); },
        ["aws_cognito_user_pool"] = c => { string tier = c.Text("user_pool_tier", "ESSENTIALS").ToLowerInvariant(); c.AddUsage($"Monthly users, {tier}", "users", "users_thousands", "cognito/" + tier, 1000); },
        ["aws_appsync_graphql_api"] = c => { c.AddUsage("Requests", "requests", "requests_millions", "appsync/requests", M); c.AddUsage("Live updates", "messages", "updates_millions", "appsync/updates", M); },
        ["aws_appsync_api_cache"] = c =>
        {
            string t = c.Need("type"); string gb = t switch { "SMALL" or "T2_SMALL" => "1.55", "MEDIUM" or "T2_MEDIUM" => "3.22", "LARGE" or "R4_LARGE" => "12.3", "XLARGE" or "R4_XLARGE" => "25.05", "LARGE_2X" or "R4_2XLARGE" => "50.47", "LARGE_4X" or "R4_4XLARGE" => "101.38", "LARGE_8X" or "R4_8XLARGE" => "203.26", "LARGE_12X" => "317.77", _ => throw new NotPricedException($"cache type {t} is not known") };
            c.Add($"Cache, {gb} GB", "hours", Hours, $"appsync/cache/{gb}GB");
        },
        ["aws_apprunner_service"] = c =>
        {
            // Memory is paid while the service exists, processors only while it answers requests.
            decimal Units(string path, decimal fallback) => decimal.TryParse(c.Text(path, "").Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture, out var n) && n > 0 ? n >= 128 ? n / 1024 : n : fallback;
            c.Add("Memory of one instance", "GB-hours", Hours * Units("instance_configuration.0.memory", 2), "apprunner/memory"); c.AddUsage("Processors while active", "vCPU-hours", "active_hours", "apprunner/cpu", Units("instance_configuration.0.cpu", 1));
        },
        ["aws_cloudhsm_v2_hsm"] = c =>
        {
            string t = (c.Project.Linked(c.R.Get("cluster_id"))?.Get("hsm_type") as string) ?? "hsm1.medium"; c.Add($"Security module, {t}", "hours", Hours, "cloudhsm/" + t);
        },
        ["aws_prometheus_workspace"] = c => { c.AddUsage("Samples stored", "samples", "samples_millions", "prometheus/samples", M); c.AddUsage("Storage", "GB-month", "storage_gb", "prometheus/storage"); },
        ["aws_prometheus_scraper"] = c => { c.Add("Collector", "hours", Hours, "prometheus/collector"); c.Note("The collected samples are not included."); },
        ["aws_grafana_workspace"] = c => { c.AddUsage("Editors", "users", "editors", "grafana/editor"); c.AddUsage("Viewers", "users", "viewers", "grafana/viewer"); },
        ["aws_lightsail_instance"] = c =>
        {
            var p = c.Need("bundle_id").Split('_'); string gb = p[0] switch { "nano" => "0.5", "micro" => "1", "small" => "2", "medium" => "4", "large" => "8", "xlarge" => "16", "2xlarge" => "32", "4xlarge" => "64", _ => throw new NotPricedException($"bundle {string.Join('_', p)} is not known") };
            c.Add($"Instance, {gb} GB", "hours", Hours, $"lightsail/{gb}GB{(p.Contains("win") ? "_win" : "")}{(p.Contains("ipv6") ? "_IPv6" : "")}");
        },
        ["aws_emr_cluster"] = c =>
        {
            Emr(c, "Main node", c.Need("master_instance_group.0.instance_type"), c.Number("master_instance_group.0.instance_count", 1));
            if (c.Count("core_instance_group") > 0) Emr(c, "Core nodes", c.Need("core_instance_group.0.instance_type"), c.Number("core_instance_group.0.instance_count", 1));
            c.Note("Disks are not included. The cluster is priced as if it runs all month.");
        },
        ["aws_emr_instance_group"] = c => Emr(c, "Task nodes", c.Need("instance_type"), c.Number("instance_count", 1)),
        ["aws_datasync_task"] = c => c.AddUsage("Data copied", "GB", "data_gb", "datasync/gb"),
        ["aws_docdb_cluster"] = c => { c.AddUsage("Storage", "GB-month", "storage_gb", "docdb/storage"); c.AddUsage("Storage requests", "requests", "io_millions", "docdb/io", M); },
        ["aws_docdb_cluster_instance"] = c => c.Add(c.Need("instance_class"), "hours", Hours, "docdb/" + c.Need("instance_class")),
        ["aws_neptune_cluster"] = c => { c.AddUsage("Storage", "GB-month", "storage_gb", "neptune/storage"); c.AddUsage("Storage requests", "requests", "io_millions", "neptune/io", M); },
        ["aws_neptune_cluster_instance"] = c => c.Add(c.Need("instance_class"), "hours", Hours, "neptune/" + c.Need("instance_class")),
        ["aws_wafv2_web_acl"] = c => { c.Add("Web ACL", "ACLs", 1, "waf/acl"); c.Add("Rules", "rules", c.Count("rule"), "waf/rule"); c.AddUsage("Requests checked", "requests", "requests_millions", "waf/requests", M); },
        ["aws_networkfirewall_firewall"] = c => { c.Add("Endpoints", "hours", Hours * Math.Max(1, c.Count("subnet_mapping")), "netfw/hours"); c.AddUsage("Data processed", "GB", "data_gb", "netfw/gb"); },
        ["aws_ec2_transit_gateway"] = c => c.Note("A transit gateway is paid for by its attachments."),
        ["aws_ec2_transit_gateway_vpc_attachment"] = c => { c.Add("Attachment", "hours", Hours, "tgw/hours"); c.AddUsage("Data processed", "GB", "data_gb", "tgw/gb"); },
        ["aws_vpn_connection"] = c => c.Add("Site-to-Site VPN", "hours", Hours, "vpn/hours"),
        ["aws_ec2_client_vpn_network_association"] = c => c.Add("Client VPN association", "hours", Hours, "clientvpn/hours", note: "Connected users cost extra."),
        ["aws_cloudfront_distribution"] = c => { c.AddUsage("Data sent to visitors", "GB", "data_gb", "cloudfront/gb/eu", note: "Prices for Europe and North America. Other places cost more."); c.AddUsage("HTTPS requests", "requests", "requests_millions", "cloudfront/requests/eu", M); },
        ["aws_route53_health_check"] = c => c.Add("Health check", "checks", 1, "route53/health"),
        ["aws_fsx_lustre_file_system"] = c =>
        {
            decimal gb = c.Number("storage_capacity", 1200), speed = c.Number("per_unit_storage_throughput", 0); string disk = c.Text("storage_type", "SSD");
            c.Add($"Storage, {disk}", "GB-month", gb, speed == 0 ? "fsx/lustre/Storage" : $"fsx/lustre/Storage.{disk}.{speed:0}");
        },
        ["aws_fsx_windows_file_system"] = c =>
        {
            bool two = c.Text("deployment_type", "SINGLE_AZ_1") == "MULTI_AZ_1", hdd = c.Text("storage_type", "SSD") == "HDD";
            c.Add($"Storage, {(hdd ? "HDD" : "SSD")}", "GB-month", c.Number("storage_capacity", 32), "fsx/windows/Storage" + (two ? hdd ? ".MultiAZ:HDD" : ".MultiAZ:SSD" : hdd ? ":HDD" : ""));
            c.Add("Throughput", "MB/s-month", c.Number("throughput_capacity", 8), "fsx/windows/ThroughputCapacity" + (two ? ".MultiAZ" : ""));
        },
        ["aws_fsx_ontap_file_system"] = c =>
        {
            string at = c.Text("deployment_type", "SINGLE_AZ_1") switch { "MULTI_AZ_1" => "MAZ", "MULTI_AZ_2" => "MAZ2", "SINGLE_AZ_2" => "SAZ_2N2", _ => "SAZ_2N" };
            c.Add("Storage, SSD", "GB-month", c.Number("storage_capacity", 1024), $"fsx/ontap/Storage.{at}:SSD"); c.Add("Throughput", "MB/s-month", c.Number("throughput_capacity", 128), "fsx/ontap/ThroughputCapacity." + at);
        },
        ["aws_fsx_openzfs_file_system"] = c =>
        {
            string at = c.Text("deployment_type", "SINGLE_AZ_1") switch { "MULTI_AZ_1" => "MAZ", "SINGLE_AZ_2" => "SAZ2", "SINGLE_AZ_HA_1" => "SAZ_HA", "SINGLE_AZ_HA_2" => "SAZ_HA2", _ => "SAZ" };
            c.Add("Storage, SSD", "GB-month", c.Number("storage_capacity", 64), $"fsx/openzfs/Storage.{at}:SSD"); c.Add("Throughput", "MB/s-month", c.Number("throughput_capacity", 64), "fsx/openzfs/ThroughputCapacity." + at);
        },
        ["aws_mq_broker"] = c =>
        {
            string t = c.Need("host_instance_type"), mode = c.Text("deployment_mode", "SINGLE_INSTANCE"); bool rabbit = c.Need("engine_type").Equals("RabbitMQ", StringComparison.OrdinalIgnoreCase);
            string kind = rabbit ? mode == "CLUSTER_MULTI_AZ" ? "rabbitmq/cluster" : "rabbitmq/single" : mode == "SINGLE_INSTANCE" ? "activemq/single" : "activemq/multi";
            c.Add($"Broker, {t}", "hours", Hours, $"mq/{kind}/{t}"); c.AddUsage("Storage", "GB-month", "storage_gb", $"mq/{(rabbit ? "rabbitmq" : "activemq")}/storage");
        },
        ["aws_glue_job"] = c => c.AddUsage("Job runs", "DPU-hours", "active_hours", c.Text("execution_class", "STANDARD") == "FLEX" ? "glue/flex" : "glue/job", c.R.Get("number_of_workers") is not null ? c.Number("number_of_workers", 10) * (c.Text("worker_type", "G.1X") switch { "G.025X" => 0.25m, "G.2X" => 2, "G.4X" => 4, "G.8X" => 8, _ => 1 }) : c.Number("max_capacity", 10)),
        ["aws_glue_crawler"] = c => c.AddUsage("Crawler runs", "DPU-hours", "active_hours", "glue/crawler", 2),
        ["aws_dms_replication_instance"] = c =>
        {
            string t = c.Need("replication_instance_class"), at = c.Flag("multi_az") ? "multi" : "single";
            c.Add(t, "hours", Hours, $"dms/{at}/{t}"); c.Add("Storage above the included 50 GB", "GB-month", Math.Max(0, c.Number("allocated_storage", 50) - 50), "dms/storage/" + at);
        },
        ["aws_cloudtrail"] = c => { if (c.Count("event_selector") + c.Count("advanced_event_selector") > 0) c.AddUsage("Data events", "events", "events_millions", "trail/data", M); else c.Note("The first copy of management events is free."); },
        ["aws_config_configuration_recorder"] = c => c.AddUsage("Items recorded", "items", "items_thousands", "config/items", 1000),
        ["aws_config_config_rule"] = c => c.AddUsage("Rule checks", "checks", "checks_thousands", "config/rules", 1000),
        ["aws_ssm_parameter"] = c => { if (c.Text("tier", "Standard") == "Advanced") c.Add("Advanced parameter", "hours", Hours, "ssm/advanced"); },
        ["aws_athena_workgroup"] = c => c.AddUsage("Data scanned", "TB", "scanned_tb", "athena/tb"),
        ["aws_backup_vault"] = c => c.AddUsage("Backups stored", "GB-month", "storage_gb", "backup/warm", note: "Priced as EFS backups. Other sources differ slightly."),
        ["aws_ebs_snapshot"] = c => c.Add("Snapshot", "GB-month", c.Number("volume_size", c.Project.Linked(c.R.Get("volume_id")) is { } v ? c.Number(v, "size", 0) : 0), "ebs/snapshot"),
        ["aws_mwaa_environment"] = c =>
        {
            string size = c.Text("environment_class", "mw1.small").Replace("mw1.", ""); c.Add($"Environment, {size}", "hours", Hours, $"mwaa/{size}environment");
            decimal lo = Math.Max(0, c.Number("min_workers", 1) - 1), hi = Math.Max(lo, c.Number("max_workers", 10) - 1);
            if (size != "micro") c.Add("Extra workers", "hours", new Quantity(lo, lo, hi) * Hours, $"mwaa/{size}worker", lo == hi ? Basis.Code : Basis.Scaling);
        },
        ["aws_transfer_server"] = c => { c.Add("Protocols", "hours", Hours * Math.Max(1, c.Count("protocols")), "transferfamily/hours"); c.AddUsage("Data moved", "GB", "data_gb", "transferfamily/gb"); },
        ["aws_codebuild_project"] = c =>
        {
            string size = c.Text("environment.0.compute_type", "BUILD_GENERAL1_SMALL").Replace("BUILD_GENERAL1_", "").ToLowerInvariant(), os = c.Text("environment.0.type", "LINUX_CONTAINER") switch { "ARM_CONTAINER" => "arm", "WINDOWS_SERVER_2019_CONTAINER" or "WINDOWS_SERVER_2022_CONTAINER" => "windows", "LINUX_GPU_CONTAINER" => "linuxgpu", _ => "linux" };
            c.AddUsage($"Build time, {os} {size}", "minutes", "build_minutes", $"codebuild/{os}:g1.{size}");
        },
        ["aws_sagemaker_notebook_instance"] = c => c.Add(c.Need("instance_type"), "hours", Hours, "sagemaker/notebook/" + c.Need("instance_type"), note: "Priced as always on. Stop it when nobody uses it."),
        ["aws_sagemaker_endpoint_configuration"] = c => { for (int i = 0; i < c.Count("production_variants"); i++) if (c.R.Get($"production_variants.{i}.instance_type") is not null) { string t = c.Need($"production_variants.{i}.instance_type"); c.Add($"Endpoint, {t}", "hours", Hours * c.Number($"production_variants.{i}.initial_instance_count", 1), "sagemaker/host/" + t); } },
        ["aws_elasticache_serverless_cache"] = c =>
        {
            string engine = c.Need("engine").ToLowerInvariant();
            c.AddUsage("Data stored", "GB-hours", "storage_gb", "cache-serverless/" + engine, Hours); c.AddUsage("Requests", "units", "units_millions", "cache-serverless/units/" + engine, M);
        },
        ["aws_opensearchserverless_collection"] = c =>
        {
            decimal least = c.Text("standby_replicas", "ENABLED") == "DISABLED" ? 0.5m : 1;
            c.Add("Indexing, smallest size", "OCU-hours", Hours * least, "opensearch/ocu/index", note: "This minimum is paid even without traffic. Collections with the same key share it."); c.Add("Search, smallest size", "OCU-hours", Hours * least, "opensearch/ocu/search");
        },
        ["aws_cloudwatch_event_bus"] = c => c.AddUsage("Custom events", "events", "events_millions", "events/custom", M),
        ["aws_spot_instance_request"] = c => Compute(c, c.Need("instance_type"), 1, Basis.Code),
    };
    const decimal M = 1_000_000;
}
