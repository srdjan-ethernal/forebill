using System.Text.RegularExpressions;
using Forebill.Hcl;

namespace Forebill.Loading;

/// <summary>Reads CloudFormation templates in YAML or JSON. AWS CDK ("cdk synth") and SAM produce or use the same format.</summary>
public sealed partial class CloudFormationLoader
{
    readonly Dictionary<string, object?> _root, _resources; readonly Dictionary<string, object?> _parameters = []; readonly Project _project; readonly string _region, _prefix; readonly HashSet<string> _busy = [];

    CloudFormationLoader(Dictionary<string, object?> root, Project project, string region, string prefix, IReadOnlyDictionary<string, object?>? given)
    {
        _root = root; _project = project; _region = region; _prefix = prefix; _resources = root.GetValueOrDefault("Resources") as Dictionary<string, object?> ?? [];
        foreach (var (name, p) in root.GetValueOrDefault("Parameters") as Dictionary<string, object?> ?? [])
            _parameters[name] = given is not null && given.TryGetValue(name, out var g) ? g : p is Dictionary<string, object?> d && d.TryGetValue("Default", out var def) ? def : new Unknown($"parameter {name} has no default value");
    }

    public static bool Looks(object? tree) => tree is Dictionary<string, object?> d && d.GetValueOrDefault("Resources") is Dictionary<string, object?> r && r.Values.Any(x => x is Dictionary<string, object?> v && v.GetValueOrDefault("Type") is string t && (t.StartsWith("AWS::") || t.StartsWith("Custom::")));

    public static void Load(object tree, string file, Project into, string region, string prefix = "", IReadOnlyDictionary<string, object?>? parameters = null)
    {
        var l = new CloudFormationLoader((Dictionary<string, object?>)tree, into, region, prefix, parameters);
        var made = new List<(Resource R, Dictionary<string, object?> Props)>();
        foreach (var (id, value) in l._resources)
        {
            if (value is not Dictionary<string, object?> r || r.GetValueOrDefault("Type") is not string type) continue;
            if (r.GetValueOrDefault("Condition") is string cond && l.Condition(cond) is false) continue;
            var props = l.Eval(r.GetValueOrDefault("Properties")) as Dictionary<string, object?> ?? [];
            string tf = Map.TryGetValue(type, out var m) ? m.Type : "cfn:" + type;
            if (!Map.ContainsKey(type) && Free.Any(f => type.StartsWith(f, StringComparison.Ordinal))) tf = "aws_iam_" + type;
            if (type == "AWS::Lambda::Permission") tf = "aws_lambda_permission";
            var res = new Resource { Address = prefix + id, Type = tf, Region = region, Values = Values(type, props), Origin = (file, 0), Native = type };
            into.Resources.Add(res); made.Add((res, props));
            // A SAM table or database instance with a subset of names needs no more than this.
            if (type == "AWS::EC2::Instance") l.Disks(res, props.GetValueOrDefault("BlockDeviceMappings"), "ebs_block_device");
            if (type == "AWS::EC2::LaunchTemplate") l.Template(res, Tree.At(props, "LaunchTemplateData"));
        }
    }

    // Type names whose resources cost nothing themselves.
    static readonly string[] Free = ["AWS::IAM::", "AWS::EC2::VPC", "AWS::EC2::Subnet", "AWS::EC2::Route", "AWS::EC2::SecurityGroup", "AWS::EC2::InternetGateway", "AWS::EC2::EgressOnly", "AWS::EC2::NetworkAcl", "AWS::S3::BucketPolicy", "AWS::SNS::Subscription", "AWS::SNS::TopicPolicy", "AWS::SQS::QueuePolicy", "AWS::ElasticLoadBalancingV2::Listener", "AWS::ElasticLoadBalancingV2::TargetGroup", "AWS::CDK::Metadata", "Custom::", "AWS::CloudFormation::", "AWS::Lambda::EventSourceMapping", "AWS::Lambda::Version", "AWS::Lambda::Alias", "AWS::Lambda::LayerVersion", "AWS::Events::Rule", "AWS::ApplicationAutoScaling::ScalingPolicy", "AWS::RDS::DBSubnetGroup", "AWS::RDS::DBParameterGroup", "AWS::RDS::DBClusterParameterGroup", "AWS::ElastiCache::SubnetGroup", "AWS::ECS::Cluster", "AWS::CertificateManager::", "AWS::Route53::RecordSet", "AWS::KMS::Alias", "AWS::ApiGateway::Method", "AWS::ApiGateway::Resource", "AWS::ApiGateway::Deployment", "AWS::ApiGateway::Account", "AWS::ApiGatewayV2::Route", "AWS::ApiGatewayV2::Integration", "AWS::ApiGatewayV2::Stage", "AWS::ServiceDiscovery::", "AWS::AutoScaling::ScalingPolicy", "AWS::EFS::MountTarget", "AWS::EFS::AccessPoint", "AWS::SecretsManager::SecretTargetAttachment", "AWS::CloudFront::OriginAccess", "AWS::CloudFront::CloudFront", "AWS::SSM::Parameter", "AWS::Logs::SubscriptionFilter", "AWS::ECR::RepositoryPolicy"];

    /// <summary>Terraform type and the attributes whose names differ. Everything else is only renamed to snake_case.</summary>
    static readonly Dictionary<string, (string Type, string[] Names)> Map = new()
    {
        ["AWS::EC2::Instance"] = ("aws_instance", ["CreditSpecification.CPUCredits=credit_specification.0.cpu_credits", "LaunchTemplate.LaunchTemplateId=launch_template.0.id", "NetworkInterfaces.0.AssociatePublicIpAddress=associate_public_ip_address"]),
        ["AWS::EC2::LaunchTemplate"] = ("aws_launch_template", []), ["AWS::EC2::Volume"] = ("aws_ebs_volume", ["VolumeType=type"]), ["AWS::EC2::EIP"] = ("aws_eip", []), ["AWS::EC2::NatGateway"] = ("aws_nat_gateway", []),
        ["AWS::EC2::VPCEndpoint"] = ("aws_vpc_endpoint", ["VpcEndpointType=vpc_endpoint_type"]), ["AWS::EC2::TransitGateway"] = ("aws_ec2_transit_gateway", []), ["AWS::EC2::TransitGatewayAttachment"] = ("aws_ec2_transit_gateway_vpc_attachment", []), ["AWS::EC2::VPNConnection"] = ("aws_vpn_connection", []),
        ["AWS::AutoScaling::AutoScalingGroup"] = ("aws_autoscaling_group", ["LaunchTemplate.LaunchTemplateId=launch_template.0.id", "MixedInstancesPolicy.LaunchTemplate.LaunchTemplateSpecification.LaunchTemplateId=mixed_instances_policy.0.launch_template.0.launch_template_specification.0.id", "MixedInstancesPolicy.LaunchTemplate.Overrides=mixed_instances_policy.0.launch_template.0.override"]),
        ["AWS::ElasticLoadBalancingV2::LoadBalancer"] = ("aws_lb", ["Type=load_balancer_type"]), ["AWS::ElasticLoadBalancing::LoadBalancer"] = ("aws_elb", []),
        ["AWS::RDS::DBInstance"] = ("aws_db_instance", ["DBInstanceClass=instance_class", "MultiAZ=multi_az", "SourceDBInstanceIdentifier=replicate_source_db", "DBClusterIdentifier=cluster_identifier"]),
        ["AWS::RDS::DBCluster"] = ("aws_rds_cluster", ["ServerlessV2ScalingConfiguration=serverlessv2_scaling_configuration"]),
        ["AWS::ElastiCache::CacheCluster"] = ("aws_elasticache_cluster", ["CacheNodeType=node_type"]), ["AWS::ElastiCache::ReplicationGroup"] = ("aws_elasticache_replication_group", ["CacheNodeType=node_type"]), ["AWS::ElastiCache::ServerlessCache"] = ("aws_elasticache_serverless_cache", []),
        ["AWS::Lambda::Function"] = ("aws_lambda_function", []), ["AWS::Serverless::Function"] = ("aws_lambda_function", []), ["AWS::Serverless::Api"] = ("aws_api_gateway_rest_api", []), ["AWS::Serverless::HttpApi"] = ("aws_apigatewayv2_api", []), ["AWS::Serverless::SimpleTable"] = ("aws_dynamodb_table", ["_=billing_mode:PAY_PER_REQUEST"]),
        ["AWS::S3::Bucket"] = ("aws_s3_bucket", []), ["AWS::DynamoDB::Table"] = ("aws_dynamodb_table", ["ProvisionedThroughput.ReadCapacityUnits=read_capacity", "ProvisionedThroughput.WriteCapacityUnits=write_capacity", "PointInTimeRecoverySpecification.PointInTimeRecoveryEnabled=point_in_time_recovery.0.enabled"]),
        ["AWS::EKS::Cluster"] = ("aws_eks_cluster", []), ["AWS::EKS::Nodegroup"] = ("aws_eks_node_group", []), ["AWS::ECS::Service"] = ("aws_ecs_service", []), ["AWS::ECS::TaskDefinition"] = ("aws_ecs_task_definition", []),
        ["AWS::ApplicationAutoScaling::ScalableTarget"] = ("aws_appautoscaling_target", []), ["AWS::Logs::LogGroup"] = ("aws_cloudwatch_log_group", []), ["AWS::CloudWatch::Alarm"] = ("aws_cloudwatch_metric_alarm", []), ["AWS::KMS::Key"] = ("aws_kms_key", []), ["AWS::SecretsManager::Secret"] = ("aws_secretsmanager_secret", []),
        ["AWS::SQS::Queue"] = ("aws_sqs_queue", []), ["AWS::SNS::Topic"] = ("aws_sns_topic", []), ["AWS::EFS::FileSystem"] = ("aws_efs_file_system", []), ["AWS::ECR::Repository"] = ("aws_ecr_repository", []), ["AWS::Route53::HostedZone"] = ("aws_route53_zone", []), ["AWS::OpenSearchService::Domain"] = ("aws_opensearch_domain", ["ClusterConfig.DedicatedMasterEnabled=cluster_config.0.dedicated_master_enabled", "EBSOptions.EBSEnabled=ebs_options.0.ebs_enabled"]),
        ["AWS::StepFunctions::StateMachine"] = ("aws_sfn_state_machine", ["StateMachineType=type"]), ["AWS::Serverless::StateMachine"] = ("aws_sfn_state_machine", []), ["AWS::ApiGateway::RestApi"] = ("aws_api_gateway_rest_api", []), ["AWS::ApiGateway::Stage"] = ("aws_api_gateway_stage", []), ["AWS::ApiGatewayV2::Api"] = ("aws_apigatewayv2_api", []),
        ["AWS::Kinesis::Stream"] = ("aws_kinesis_stream", []), ["AWS::KinesisFirehose::DeliveryStream"] = ("aws_kinesis_firehose_delivery_stream", []), ["AWS::MSK::Cluster"] = ("aws_msk_cluster", ["BrokerNodeGroupInfo.StorageInfo.EBSStorageInfo.VolumeSize=broker_node_group_info.0.storage_info.0.ebs_storage_info.0.volume_size"]), ["AWS::Redshift::Cluster"] = ("aws_redshift_cluster", []),
        ["AWS::DocDB::DBCluster"] = ("aws_docdb_cluster", []), ["AWS::DocDB::DBInstance"] = ("aws_docdb_cluster_instance", ["DBInstanceClass=instance_class"]), ["AWS::Neptune::DBCluster"] = ("aws_neptune_cluster", []), ["AWS::Neptune::DBInstance"] = ("aws_neptune_cluster_instance", ["DBInstanceClass=instance_class"]),
        ["AWS::WAFv2::WebACL"] = ("aws_wafv2_web_acl", ["Rules=rule"]), ["AWS::CloudFront::Distribution"] = ("aws_cloudfront_distribution", []), ["AWS::CloudTrail::Trail"] = ("aws_cloudtrail", ["EventSelectors=event_selector"]), ["AWS::AmazonMQ::Broker"] = ("aws_mq_broker", []), ["AWS::Glue::Job"] = ("aws_glue_job", []), ["AWS::CodeBuild::Project"] = ("aws_codebuild_project", []), ["AWS::Transfer::Server"] = ("aws_transfer_server", []),
    };

    static Dictionary<string, object?> Values(string type, Dictionary<string, object?> props)
    {
        if (!Map.TryGetValue(type, out var m)) return props;
        // Tags are a list of keys and values here, and a plain map in Terraform.
        var tags = props.GetValueOrDefault("Tags");
        var v = (Dictionary<string, object?>)Tree.AsBlocks(props.Where(p => p.Key != "Tags").ToDictionary(), true)!;
        if (tags is List<object?> list) v["tags"] = list.OfType<Dictionary<string, object?>>().Where(t => t.GetValueOrDefault("Key") is string).GroupBy(t => (string)t["Key"]!).ToDictionary(g => g.Key, g => g.Last().GetValueOrDefault("Value"));
        else if (tags is not null) v["tags"] = tags;
        foreach (var n in m.Names)
        {
            var (from, to) = (n[..n.IndexOf('=')], n[(n.IndexOf('=') + 1)..]);
            if (from == "_") Tree.Put(v, to.Split(':')[0], to.Split(':')[1]);
            else if (Tree.At(props, from) is { } x) Tree.Put(v, to, Tree.AsBlocks(x));
        }
        if (type == "AWS::RDS::DBInstance" && v.GetValueOrDefault("engine") is string e && e.StartsWith("aurora")) v["_aurora"] = true;
        if (type == "AWS::EC2::VPCEndpoint" && v.GetValueOrDefault("vpc_endpoint_type") is null) v["vpc_endpoint_type"] = "Gateway";
        if (type == "AWS::ElasticLoadBalancingV2::LoadBalancer" && v.GetValueOrDefault("scheme") is "internal") v["internal"] = true;
        return v;
    }

    void Disks(Resource r, object? mappings, string name)
    {
        if (mappings is not List<object?> l) return;
        var disks = l.Select(x => Tree.At(x, "Ebs")).OfType<Dictionary<string, object?>>().Select(e => (Dictionary<string, object?>)Tree.AsBlocks(e, true)!).ToList();
        if (disks.Count > 0) r.Values["root_block_device"] = new List<object?> { disks[0] };
        r.Values[name] = disks.Skip(1).Cast<object?>().ToList();
    }

    void Template(Resource r, object? data)
    {
        if (data is not Dictionary<string, object?> d) return;
        foreach (var (k, v) in (Dictionary<string, object?>)Tree.AsBlocks(d, true)!) r.Values[k] = v;
    }

    bool? Condition(string name)
    {
        if (!_busy.Add("if:" + name)) return null;
        var v = Eval((_root.GetValueOrDefault("Conditions") as Dictionary<string, object?>)?.GetValueOrDefault(name)); _busy.Remove("if:" + name);
        return v is bool b ? b : null;
    }

    object? Eval(object? v)
    {
        if (v is List<object?> list) return list.Select(Eval).Where(x => x is not Skip).ToList();
        if (v is not Dictionary<string, object?> d) return v;
        if (d.Count == 1)
        {
            var (fn, arg) = d.First();
            switch (fn)
            {
                case "Ref": return arg is string name ? Ref(name) : new Unknown("Ref is not a name");
                case "Condition" when arg is string c: return Condition(c) is { } known ? known : new Unknown($"condition {c} is not known");
                case "Fn::GetAtt": { string id = arg is List<object?> g && g.Count > 0 ? Evaluator.Text(g[0]) : Evaluator.Text(arg).Split('.')[0]; return new Unknown($"{id} is known only after it is created", _prefix + id); }
                case "Fn::Sub":
                {
                    string text = arg is List<object?> { Count: 2 } two ? Evaluator.Text(two[0]) : Evaluator.Text(arg); var local = arg is List<object?> { Count: 2 } t2 ? Eval(t2[1]) as Dictionary<string, object?> : null; Unknown? un = null;
                    string done = Names().Replace(text, m => { string n = m.Groups[1].Value; var x = local is not null && local.TryGetValue(n, out var lv) ? lv : n.Contains('.') ? new Unknown($"{n} is known only after it is created", _prefix + n.Split('.')[0]) : Ref(n); if (x is Unknown u) { un ??= u; return ""; } return Evaluator.Text(x); });
                    return un is null ? done : un;
                }
                case "Fn::Join" when Eval(arg) is List<object?> { Count: 2 } j && j[1] is List<object?> parts: return parts.OfType<Unknown>().FirstOrDefault() is { } bad ? bad : string.Join(Evaluator.Text(j[0]), parts.Select(Evaluator.Text));
                case "Fn::Select" when Eval(arg) is List<object?> { Count: 2 } s: return s[1] is List<object?> from && Evaluator.Num(s[0]) is { } i && i < from.Count ? from[(int)i] : new Unknown("Fn::Select has no such item");
                case "Fn::Split" when Eval(arg) is List<object?> { Count: 2 } sp: return sp[1] is string whole ? whole.Split(Evaluator.Text(sp[0])).Cast<object?>().ToList() : sp[1];
                case "Fn::If" when arg is List<object?> { Count: 3 } f: return Condition(Evaluator.Text(f[0])) is { } yes ? Eval(f[yes ? 1 : 2]) : new Unknown($"condition {f[0]} is not known");
                case "Fn::FindInMap" when Eval(arg) is List<object?> { Count: >= 3 } fm: return fm.OfType<Unknown>().FirstOrDefault() ?? Tree.At(_root.GetValueOrDefault("Mappings"), $"{Evaluator.Text(fm[0])}.{Evaluator.Text(fm[1])}.{Evaluator.Text(fm[2])}") ?? new Unknown("Fn::FindInMap has no such value");
                case "Fn::Equals" when Eval(arg) is List<object?> { Count: 2 } eq: return eq.OfType<Unknown>().FirstOrDefault() is { } ue ? ue : Evaluator.Same(eq[0], eq[1]);
                case "Fn::Not" when Eval(arg) is List<object?> { Count: 1 } no: return no[0] is bool nb ? !nb : no[0];
                case "Fn::And" when Eval(arg) is List<object?> a: return a.Contains(false) ? false : a.OfType<Unknown>().FirstOrDefault() ?? (object)true;
                case "Fn::Or" when Eval(arg) is List<object?> o: return o.Contains(true) ? true : o.OfType<Unknown>().FirstOrDefault() ?? (object)false;
                case "Fn::GetAZs": return new List<object?> { _region + "a", _region + "b", _region + "c" };
                case "Fn::Base64": return Eval(arg);
            }
            if (fn.StartsWith("Fn::")) return new Unknown($"{fn} is worked out by AWS");
        }
        return d.Select(p => (p.Key, Value: Eval(p.Value))).Where(p => p.Value is not Skip).ToDictionary(p => p.Key, p => p.Value);
    }

    sealed class Skip { public static readonly Skip It = new(); }
    object? Ref(string name) => name switch
    {
        "AWS::Region" => _region, "AWS::NoValue" => Skip.It, "AWS::Partition" => "aws", "AWS::StackName" => "stack", "AWS::URLSuffix" => "amazonaws.com",
        _ when _parameters.TryGetValue(name, out var p) => p,
        _ when _resources.ContainsKey(name) => new Unknown($"{name} is known only after it is created", _prefix + name),
        _ => new Unknown($"{name} is not known"),
    };

    [GeneratedRegex(@"\$\{([^!}]+)\}")] private static partial Regex Names();
}
