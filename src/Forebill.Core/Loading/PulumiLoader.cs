using Forebill.Hcl;

namespace Forebill.Loading;

/// <summary>Reads "pulumi preview --json" and "pulumi stack export". Most Pulumi providers are built from the Terraform ones, so names map back.</summary>
public static class PulumiLoader
{
    public static bool Looks(object? tree) => tree is Dictionary<string, object?> d && (d.GetValueOrDefault("steps") is List<object?> s && s.Any(x => Tree.At(x, "urn") is string) || Tree.At(d, "deployment.resources") is List<object?>);

    // The names that do not follow the rule <cloud>_<name>.
    static readonly Dictionary<string, string> Special = new()
    {
        ["aws:rds/instance"] = "aws_db_instance", ["aws:rds/cluster"] = "aws_rds_cluster", ["aws:rds/clusterInstance"] = "aws_rds_cluster_instance", ["aws:lambda/function"] = "aws_lambda_function", ["aws:s3/bucketV2"] = "aws_s3_bucket", ["aws:s3/bucket"] = "aws_s3_bucket", ["aws:dynamodb/table"] = "aws_dynamodb_table",
        ["aws:elasticache/cluster"] = "aws_elasticache_cluster", ["aws:elasticache/replicationGroup"] = "aws_elasticache_replication_group", ["aws:eks/cluster"] = "aws_eks_cluster", ["aws:eks/nodeGroup"] = "aws_eks_node_group", ["aws:ecs/service"] = "aws_ecs_service", ["aws:ecs/taskDefinition"] = "aws_ecs_task_definition", ["aws:ecs/cluster"] = "aws_ecs_cluster",
        ["aws:lb/loadBalancer"] = "aws_lb", ["aws:alb/loadBalancer"] = "aws_lb", ["aws:elb/loadBalancer"] = "aws_elb", ["aws:autoscaling/group"] = "aws_autoscaling_group", ["aws:ec2/launchTemplate"] = "aws_launch_template", ["aws:cloudwatch/logGroup"] = "aws_cloudwatch_log_group", ["aws:cloudwatch/metricAlarm"] = "aws_cloudwatch_metric_alarm",
        ["aws:kms/key"] = "aws_kms_key", ["aws:secretsmanager/secret"] = "aws_secretsmanager_secret", ["aws:sqs/queue"] = "aws_sqs_queue", ["aws:sns/topic"] = "aws_sns_topic", ["aws:efs/fileSystem"] = "aws_efs_file_system", ["aws:ecr/repository"] = "aws_ecr_repository", ["aws:route53/zone"] = "aws_route53_zone", ["aws:opensearch/domain"] = "aws_opensearch_domain",
        ["aws:ebs/volume"] = "aws_ebs_volume", ["aws:sfn/stateMachine"] = "aws_sfn_state_machine", ["aws:apigateway/restApi"] = "aws_api_gateway_rest_api", ["aws:apigatewayv2/api"] = "aws_apigatewayv2_api", ["aws:kinesis/stream"] = "aws_kinesis_stream", ["aws:msk/cluster"] = "aws_msk_cluster", ["aws:redshift/cluster"] = "aws_redshift_cluster", ["aws:docdb/cluster"] = "aws_docdb_cluster", ["aws:docdb/clusterInstance"] = "aws_docdb_cluster_instance",
        ["aws:cloudfront/distribution"] = "aws_cloudfront_distribution", ["aws:wafv2/webAcl"] = "aws_wafv2_web_acl", ["aws:mq/broker"] = "aws_mq_broker", ["aws:appautoscaling/target"] = "aws_appautoscaling_target",
        ["azure:compute/linuxVirtualMachine"] = "azurerm_linux_virtual_machine", ["azure:compute/windowsVirtualMachine"] = "azurerm_windows_virtual_machine", ["azure:containerservice/kubernetesCluster"] = "azurerm_kubernetes_cluster", ["azure:containerservice/kubernetesClusterNodePool"] = "azurerm_kubernetes_cluster_node_pool", ["azure:storage/account"] = "azurerm_storage_account", ["azure:network/publicIp"] = "azurerm_public_ip", ["azure:compute/managedDisk"] = "azurerm_managed_disk",
        ["azure:postgresql/flexibleServer"] = "azurerm_postgresql_flexible_server", ["azure:mysql/flexibleServer"] = "azurerm_mysql_flexible_server", ["azure:mssql/database"] = "azurerm_mssql_database", ["azure:appservice/servicePlan"] = "azurerm_service_plan", ["azure:redis/cache"] = "azurerm_redis_cache", ["azure:containerservice/registry"] = "azurerm_container_registry",
        ["gcp:compute/instance"] = "google_compute_instance", ["gcp:compute/disk"] = "google_compute_disk", ["gcp:storage/bucket"] = "google_storage_bucket", ["gcp:container/cluster"] = "google_container_cluster", ["gcp:container/nodePool"] = "google_container_node_pool", ["gcp:compute/address"] = "google_compute_address",
    };

    public static string? TypeOf(string pulumi)
    {
        var p = pulumi.Split(':'); if (p.Length < 3) return null;
        if (p[0] is "pulumi") return null;
        string path = p[0] + ":" + p[1];
        if (Special.TryGetValue(path, out var known)) return known;
        string lead = p[0] switch { "aws" => "aws_", "azure" => "azurerm_", "gcp" => "google_", var x => x + "_" };
        string name = Tree.Snake(p[1].Split('/')[^1]), group = Tree.Snake(p[1].Split('/')[0]);
        return p[0] == "aws" && group is "ec2" or "vpc" ? lead + name : $"{lead}{group}_{name}";
    }

    public static void Load(object tree, Project into, string region)
    {
        var root = (Dictionary<string, object?>)tree; var before = new Project();
        string aws = Tree.At(root, "config.aws:region") as string ?? region;
        if (root.GetValueOrDefault("steps") is List<object?> steps)
        {
            foreach (var s in steps)
            {
                string op = Tree.At(s, "op") as string ?? "same";
                if (op is not ("create" or "read" or "import") && Make(Tree.At(s, "oldState"), aws) is { } old) before.Resources.Add(old);
                if (op is not ("delete" or "delete-replaced") && Make(Tree.At(s, "newState"), aws) is { } now && into.Resources.All(r => r.Address != now.Address)) into.Resources.Add(now);
            }
            into.Before = Merge(into.Before, before);
        }
        else foreach (var r in (List<object?>)Tree.At(root, "deployment.resources")!) if (Make(r, aws) is { } x) into.Resources.Add(x);
    }

    public static Project Merge(Project? a, Project b) { a ??= new(); foreach (var r in b.Resources) if (a.Resources.All(x => x.Address != r.Address)) a.Resources.Add(r); return a; }

    static Resource? Make(object? state, string region)
    {
        if (Tree.At(state, "type") is not string type || Tree.At(state, "urn") is not string urn || TypeOf(type) is not { } tf) return null;
        var inputs = (Tree.At(state, "inputs") ?? Tree.At(state, "outputs")) as Dictionary<string, object?> ?? [];
        var values = (Dictionary<string, object?>)Tree.AsBlocks(Clean(inputs), true)!;
        foreach (var k in values.Keys.ToList()) if (values[k] is null) values.Remove(k);
        // Pulumi drops the list around a single block in some places and keeps it in others; AsBlocks has made both the same.
        return new Resource { Address = $"{tf}.{urn.Split("::")[^1]}", Type = tf, Region = TerraformLoader.RegionOf(tf, values, region, region), Values = values, Native = type };
    }

    /// <summary>Pulumi writes a fixed id in place of outputs that are not known yet.</summary>
    static object? Clean(object? v) => v switch
    {
        "04da6b54-80e4-46f7-96ec-b56ff0331ba9" => new Unknown("known only after the update"),
        Dictionary<string, object?> d => d.Where(p => !p.Key.StartsWith("__")).ToDictionary(p => p.Key, p => Clean(p.Value)),
        List<object?> l => l.Select(Clean).ToList(), _ => v,
    };
}
