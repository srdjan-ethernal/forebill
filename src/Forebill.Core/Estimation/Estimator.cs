using Forebill.Hcl;
using Forebill.Loading;
using Forebill.Pricing;

namespace Forebill.Estimation;

sealed class NotPricedException(string reason) : Exception(reason);

public static partial class Estimator
{
    public const decimal Hours = 730;

    public static Estimate Run(Project project, Config? config = null)
    {
        config ??= new();
        return new Estimate { Project = project, Resources = project.Resources.Select(r => Price(project, r, config)).ToList() };
    }

    public static ResourceCost Price(Project project, Resource r, Config config)
    {
        var cost = new ResourceCost { Resource = r };
        if (!r.Type.StartsWith("aws_"))
        {
            cost.State = LocalProviders.Any(p => r.Type.StartsWith(p)) || r.Type == "terraform_data" ? State.Free : State.NotPriced;
            if (cost.State == State.NotPriced) cost.Reason = $"only AWS resources are supported, not {r.Type}";
            return cost;
        }
        if (IsFree(r.Type)) { cost.State = State.Free; return cost; }
        if (!Pricers.TryGetValue(r.Type, out var pricer)) { cost.State = State.NotPriced; cost.Reason = $"{r.Type} is not supported yet"; return cost; }
        if (PriceBook.ForRegion(r.Region) is not { } book) { cost.State = State.NotPriced; cost.Reason = $"there are no prices for region {r.Region}. Run: forebill prices update {r.Region}"; return cost; }
        try { pricer(new Context(project, r, config, book, cost)); }
        catch (NotPricedException e) { cost.Lines.Clear(); cost.State = State.NotPriced; cost.Reason = e.Message; }
        catch (OverflowException) { cost.Lines.Clear(); cost.State = State.NotPriced; cost.Reason = "a quantity is out of range"; }
        if (cost.State == State.Priced && cost.Lines.Count == 0) cost.State = State.Free;
        return cost;
    }

    static readonly string[] LocalProviders = ["random_", "null_", "tls_", "time_", "local_", "template_", "archive_"];

    static bool IsFree(string type) => Free.Contains(type) || FreePrefixes.Any(p => type.StartsWith(p, StringComparison.Ordinal));
    static readonly string[] FreePrefixes =
    [
        "aws_iam_", "aws_security_group", "aws_vpc_security_group_", "aws_route_table", "aws_network_acl", "aws_s3_bucket_", "aws_lb_listener", "aws_lb_target_group",
        "aws_alb_listener", "aws_alb_target_group", "aws_acm_", "aws_autoscaling_policy", "aws_autoscaling_attachment", "aws_appautoscaling_", "aws_lambda_permission", "aws_ecr_repository_policy", "aws_ecr_lifecycle_policy",
        "aws_vpc_endpoint_", "aws_cloudwatch_event_", "aws_db_parameter", "aws_db_subnet", "aws_db_option", "aws_rds_cluster_parameter", "aws_elasticache_parameter", "aws_elasticache_subnet", "aws_vpc_dhcp", "aws_default_",
    ];
    static readonly HashSet<string> Free =
    [
        "aws_vpc", "aws_subnet", "aws_internet_gateway", "aws_egress_only_internet_gateway", "aws_route", "aws_main_route_table_association", "aws_key_pair", "aws_launch_template", "aws_launch_configuration",
        "aws_placement_group", "aws_eip_association", "aws_volume_attachment", "aws_network_interface", "aws_network_interface_attachment", "aws_ecs_cluster", "aws_ecs_task_definition", "aws_ecs_cluster_capacity_providers",
        "aws_ecs_capacity_provider", "aws_lambda_alias", "aws_lambda_layer_version", "aws_lambda_event_source_mapping", "aws_kms_alias", "aws_kms_grant", "aws_secretsmanager_secret_version", "aws_secretsmanager_secret_policy",
        "aws_sqs_queue_policy", "aws_sqs_queue_redrive_policy", "aws_sns_topic_policy", "aws_sns_topic_subscription", "aws_route53_record", "aws_eks_addon", "aws_eks_access_entry", "aws_eks_access_policy_association", "aws_eks_pod_identity_association",
        "aws_efs_mount_target", "aws_efs_access_point", "aws_efs_file_system_policy", "aws_cloudwatch_log_stream", "aws_cloudwatch_log_subscription_filter", "aws_cloudwatch_log_resource_policy", "aws_dynamodb_table_item", "aws_vpc_peering_connection", "aws_vpc_peering_connection_accepter",
        "aws_service_discovery_service", "aws_resourcegroups_group", "aws_budgets_budget", "aws_opensearch_domain_policy", "aws_s3_object", "aws_s3_account_public_access_block", "aws_vpc_ipv4_cidr_block_association", "aws_ebs_encryption_by_default",
    ];
}

/// <summary>What one pricer needs: attributes, prices and usage of a single resource.</summary>
sealed class Context(Project project, Resource r, Config config, PriceBook book, ResourceCost cost)
{
    public Project Project => project;
    public Resource R => r;
    public Config Config => config;

    public string Need(string path) => Need(r, path);
    public string Need(Resource from, string path) => from.Get(path) switch
    {
        Unknown u => throw new NotPricedException($"{path} is not known: {u.Reason}"),
        null => throw new NotPricedException($"{path} is not set"),
        var v => Evaluator.Text(v),
    };
    public string Text(string path, string fallback) => Text(r, path, fallback);
    public string Text(Resource from, string path, string fallback)
    {
        var v = from.Get(path);
        if (v is Unknown u) { Note($"{path} is not known ({u.Reason}), {(fallback == "" ? "it is ignored" : fallback + " is assumed")}"); return fallback; }
        return v is null || v is string { Length: 0 } ? fallback : Evaluator.Text(v);
    }
    public decimal Number(string path, decimal fallback) => Number(r, path, fallback);
    public decimal Number(Resource from, string path, decimal fallback)
    {
        var v = from.Get(path);
        if (v is Unknown u) { Note($"{path} is not known ({u.Reason}), {fallback:0.##} is assumed"); return fallback; }
        return Evaluator.Num(v) is { } n and >= 0 ? n : fallback;
    }
    public bool Flag(string path) => Evaluator.Truth(r.Get(path)) || r.Get(path) is Unknown && Off(path);
    bool Off(string path) { Note($"{path} is not known, false is assumed"); return false; }
    public int Count(string path) => (r.Get(path) as List<object?>)?.Count ?? 0;
    public void Note(string text) { if (!cost.Notes.Contains(text)) cost.Notes.Add(text); }

    public bool Has(string key) => book.Find(key) is not null;

    public (Quantity Value, Basis Basis) Usage(string key)
    {
        if (config.UsageOf(r, key) is { } given) return (given, Basis.Given);
        string type = r.Type == "aws_alb" ? "aws_lb" : r.Type;
        return (UsageDefaults.All[type][key].Value, Basis.Assumed);
    }

    public void Add(string name, string unit, Quantity q, string priceKey, Basis basis = Basis.Code, string? usageKey = null, string? note = null)
    {
        var price = book.Find(priceKey) ?? throw new NotPricedException($"there is no price for {priceKey} in {r.Region}");
        if (config.PriceFor(priceKey) is { } rule)
            price = price with { Tiers = rule.Amount is { } fixedPrice ? [new(0, fixedPrice)] : [.. price.Tiers.Select(t => t with { Price = t.Price * (1 - rule.PercentOff!.Value / 100) })] };
        if (q.High == 0) return;
        cost.Lines.Add(new(name, unit, q, price, new(price.Cost(q.Low), price.Cost(q.Expected), price.Cost(q.High)), basis, usageKey, note));
    }
    public void AddUsage(string name, string unit, string usageKey, string priceKey, decimal scale = 1, string? note = null)
    {
        var (q, basis) = Usage(usageKey);
        Add(name, unit, q * scale, priceKey, basis, usageKey, note);
    }
}
