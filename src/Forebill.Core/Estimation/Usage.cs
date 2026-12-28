namespace Forebill.Estimation;

public sealed record UsageDefault(string Label, string Unit, Quantity Value);

/// <summary>Assumptions for usage that no code can tell. Each one is shown in the report and can be replaced in forebill.hcl.</summary>
public static class UsageDefaults
{
    static UsageDefault D(string label, string unit, decimal low, decimal expected, decimal high) => new(label, unit, new(low, expected, high));

    // What a key means when a type does not say otherwise.
    static readonly Dictionary<string, UsageDefault> Common = new()
    {
        ["data_gb"] = D("Data processed", "GB", 10, 100, 1000), ["egress_gb"] = D("Data sent to the internet", "GB", 10, 100, 1000), ["storage_gb"] = D("Data stored", "GB", 10, 100, 1000), ["ingest_gb"] = D("Logs written", "GB", 1, 10, 100),
        ["requests_millions"] = D("Requests", "million", 0.1m, 1, 10), ["writes_millions"] = D("Write and list requests", "million", 0.01m, 0.1m, 1), ["reads_millions"] = D("Read requests", "million", 0.1m, 1, 10), ["io_millions"] = D("Storage requests", "million", 1, 20, 200), ["events_millions"] = D("Events", "million", 0.1m, 1, 10),
        ["operations_millions"] = D("Operations", "million", 0, 0.1m, 2), ["duration_ms"] = D("Average duration", "ms", 100, 200, 500), ["extra_backup_gb"] = D("Backups above the free allowance", "GB", 0, 0, 100), ["cpu_credit_hours"] = D("Extra CPU credits of a T instance", "vCPU-hour", 0, 0, 100),
        ["active_hours"] = D("Hours it runs", "hour", 1, 30, 300), ["http_millions"] = D("HTTP deliveries", "million", 0, 0, 1), ["emails_thousands"] = D("Emails", "thousand", 0, 0, 10), ["transitions_thousands"] = D("State transitions", "thousand", 1, 100, 1000), ["items_thousands"] = D("Configuration changes", "thousand", 0.5m, 2, 20),
        ["checks_thousands"] = D("Rule checks", "thousand", 0.1m, 1, 10), ["scanned_tb"] = D("Data scanned", "TB", 0.01m, 0.1m, 2), ["build_minutes"] = D("Build time", "minute", 50, 500, 5000), ["units_millions"] = D("Processing units", "million", 1, 10, 200),
        ["instances"] = D("Machines running", "machine", 1, 1, 1), ["tasks"] = D("Tasks running", "task", 1, 1, 1), ["pods"] = D("Pods running", "pod", 1, 1, 1), ["acu"] = D("Capacity units used", "ACU", 0.5m, 0.5m, 0.5m), ["lcu"] = D("Capacity units used, on average", "LCU", 0.1m, 1, 5),
    };

    static readonly Dictionary<(string Type, string Key), UsageDefault> Own = new()
    {
        [("aws_nat_gateway", "data_gb")] = D("Data through the gateway", "GB", 10, 100, 1000),
        [("aws_rds_cluster", "storage_gb")] = D("Data stored", "GB", 10, 50, 500), [("aws_docdb_cluster", "storage_gb")] = D("Data stored", "GB", 10, 50, 500), [("aws_neptune_cluster", "storage_gb")] = D("Data stored", "GB", 10, 50, 500),
        [("aws_s3_bucket", "egress_gb")] = D("Data sent to the internet", "GB", 0, 0, 100), [("azurerm_storage_account", "egress_gb")] = D("Data sent to the internet", "GB", 0, 0, 100), [("google_storage_bucket", "egress_gb")] = D("Data sent to the internet", "GB", 0, 0, 100),
        [("aws_dynamodb_table", "storage_gb")] = D("Data stored", "GB", 1, 10, 100), [("aws_dynamodb_table", "writes_millions")] = D("Write requests", "million", 0.1m, 1, 20), [("aws_dynamodb_table", "reads_millions")] = D("Read requests", "million", 1, 5, 100),
        [("aws_cognito_user_pool", "users_thousands")] = D("People who sign in", "thousand", 0, 1, 50), [("aws_grafana_workspace", "editors")] = D("People who edit", "user", 1, 5, 10), [("aws_grafana_workspace", "viewers")] = D("People who only look", "user", 0, 5, 50),
        [("aws_prometheus_workspace", "samples_millions")] = D("Samples stored", "million", 10, 100, 5000), [("aws_acmpca_certificate_authority", "certificates")] = D("Certificates issued", "certificate", 0, 10, 1000), [("aws_apprunner_service", "active_hours")] = D("Hours it answers requests", "hour", 10, 200, 730),
        [("aws_appsync_graphql_api", "updates_millions")] = D("Live updates", "million", 0, 0, 5),
        [("aws_kms_key", "requests_millions")] = D("Requests", "million", 0, 0.1m, 2), [("aws_sqs_queue", "requests_millions")] = D("Requests", "million", 0.1m, 1, 50),
        [("aws_efs_file_system", "storage_gb")] = D("Data stored", "GB", 5, 50, 500), [("aws_ecr_repository", "storage_gb")] = D("Images stored", "GB", 1, 5, 50), [("aws_mq_broker", "storage_gb")] = D("Data stored", "GB", 1, 5, 200), [("aws_elasticache_serverless_cache", "storage_gb")] = D("Data stored", "GB", 1, 1, 20),
    };

    public static UsageDefault? For(string type, string key) => Own.GetValueOrDefault((type, key)) ?? Common.GetValueOrDefault(key);
    public static IEnumerable<string> Keys => Common.Keys;
}
