namespace Forebill.Estimation;

public sealed record UsageDefault(string Label, string Unit, Quantity Value);

/// <summary>Assumptions for usage that no code can tell. Each one is shown in the report and can be replaced in forebill.hcl.</summary>
public static class UsageDefaults
{
    static UsageDefault D(string label, string unit, decimal low, decimal expected, decimal high) => new(label, unit, new(low, expected, high));

    public static readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, UsageDefault>> All = new Dictionary<string, IReadOnlyDictionary<string, UsageDefault>>
    {
        ["aws_instance"] = Credits, ["aws_autoscaling_group"] = Credits, ["aws_eks_node_group"] = Credits,
        ["aws_nat_gateway"] = new Dictionary<string, UsageDefault> { ["data_gb"] = D("Data through the gateway", "GB", 10, 100, 1000) },
        ["aws_lb"] = new Dictionary<string, UsageDefault> { ["lcu"] = D("Capacity units used, on average", "LCU", 0.1m, 1, 5), ["egress_gb"] = D("Data sent to the internet", "GB", 10, 100, 1000) },
        ["aws_elb"] = new Dictionary<string, UsageDefault> { ["data_gb"] = D("Data processed", "GB", 10, 100, 1000), ["egress_gb"] = D("Data sent to the internet", "GB", 10, 100, 1000) },
        ["aws_db_instance"] = new Dictionary<string, UsageDefault> { ["extra_backup_gb"] = D("Backups above the free allowance", "GB", 0, 0, 100) },
        ["aws_rds_cluster"] = new Dictionary<string, UsageDefault> { ["storage_gb"] = D("Data stored", "GB", 10, 50, 500), ["io_millions"] = D("Storage requests", "million", 1, 20, 200) },
        ["aws_rds_cluster_instance"] = new Dictionary<string, UsageDefault>(),
        ["aws_lambda_function"] = new Dictionary<string, UsageDefault> { ["requests_millions"] = D("Requests", "million", 0.1m, 1, 10), ["duration_ms"] = D("Average duration", "ms", 100, 200, 500) },
        ["aws_s3_bucket"] = new Dictionary<string, UsageDefault> { ["storage_gb"] = D("Data stored", "GB", 10, 100, 1000), ["writes_millions"] = D("Write and list requests", "million", 0.01m, 0.1m, 1), ["reads_millions"] = D("Read requests", "million", 0.1m, 1, 10), ["egress_gb"] = D("Data sent to the internet", "GB", 0, 0, 100) },
        ["aws_dynamodb_table"] = new Dictionary<string, UsageDefault> { ["storage_gb"] = D("Data stored", "GB", 1, 10, 100), ["writes_millions"] = D("Write requests", "million", 0.1m, 1, 20), ["reads_millions"] = D("Read requests", "million", 1, 5, 100) },
        ["aws_cloudwatch_log_group"] = new Dictionary<string, UsageDefault> { ["ingest_gb"] = D("Logs written", "GB", 1, 10, 100) },
        ["aws_kms_key"] = new Dictionary<string, UsageDefault> { ["requests_millions"] = D("Requests", "million", 0, 0.1m, 2) },
        ["aws_sqs_queue"] = new Dictionary<string, UsageDefault> { ["requests_millions"] = D("Requests", "million", 0.1m, 1, 50) },
        ["aws_efs_file_system"] = new Dictionary<string, UsageDefault> { ["storage_gb"] = D("Data stored", "GB", 5, 50, 500) },
        ["aws_ecr_repository"] = new Dictionary<string, UsageDefault> { ["storage_gb"] = D("Images stored", "GB", 1, 5, 50) },
        ["aws_vpc_endpoint"] = new Dictionary<string, UsageDefault> { ["data_gb"] = D("Data processed", "GB", 10, 100, 1000) },
    };

    static Dictionary<string, UsageDefault> Credits => new() { ["cpu_credit_hours"] = D("Extra CPU credits of a T instance", "vCPU-hour", 0, 0, 100) };
}
