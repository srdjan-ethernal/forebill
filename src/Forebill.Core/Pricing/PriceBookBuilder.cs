using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Forebill.Pricing;

/// <summary>Builds a price book from the public AWS price list CSV files. No AWS account or key is needed.</summary>
public static class PriceBookBuilder
{
    const string Root = "https://pricing.us-east-1.amazonaws.com/offers/v1.0/aws/";

    public static readonly IReadOnlyDictionary<string, string> Prefixes = new Dictionary<string, string>
    {
        ["us-east-1"] = "USE1", ["us-east-2"] = "USE2", ["us-west-1"] = "USW1", ["us-west-2"] = "USW2",
        ["eu-west-1"] = "EUW1", ["eu-west-2"] = "EUW2", ["eu-west-3"] = "EUW3", ["eu-central-1"] = "EUC1",
        ["eu-north-1"] = "EUN1", ["eu-south-1"] = "EUS1", ["ca-central-1"] = "CAN1", ["sa-east-1"] = "SAE1",
        ["ap-south-1"] = "APS3", ["ap-southeast-1"] = "APS1", ["ap-southeast-2"] = "APS2",
        ["ap-northeast-1"] = "APN1", ["ap-northeast-2"] = "APN2",
    };

    static readonly string[] Services =
    [
        "AmazonEC2", "AmazonRDS", "AWSLambda", "AmazonS3", "AWSELB", "AmazonElastiCache", "AmazonDynamoDB", "AmazonVPC", "AmazonEKS",
        "AmazonECS", "AmazonCloudWatch", "awskms", "AWSSecretsManager", "AWSQueueService", "AmazonEFS", "AmazonES", "AWSDataTransfer", "AmazonECR",
        "AmazonSNS", "AmazonStates", "AmazonApiGateway", "AmazonKinesis", "AmazonKinesisFirehose", "AmazonMSK", "AmazonRedshift", "AmazonDocDB", "AmazonNeptune", "awswaf", "AWSNetworkFirewall", "AmazonFSx",
        "AmazonMQ", "AWSGlue", "AWSDatabaseMigrationSvc", "AWSCloudTrail", "AWSConfig", "AWSSystemsManager", "AmazonAthena", "AWSBackup", "AWSEvents", "AmazonMWAA", "AWSTransfer", "CodeBuild", "AmazonSageMaker",
        "AmazonMemoryDB", "AmazonDAX", "AWSCertificateManager", "AWSDirectConnect", "AmazonCognito", "AWSAppSync", "AWSAppRunner", "CloudHSM", "AmazonPrometheus", "AmazonGrafana", "AmazonLightsail", "ElasticMapReduce", "AWSDataSync",
    ];
    /// <summary>Services with one file for the whole world.</summary>
    static readonly string[] Global = ["AmazonRoute53", "AmazonCloudFront", "AWSGlobalAccelerator"];
    const string SpotUrl = "https://spot-bid-advisor.s3.amazonaws.com/spot-advisor-data.json";

    public static async Task<PriceBook> BuildAsync(HttpClient http, string region, Action<string>? log = null)
    {
        if (!Prefixes.ContainsKey(region)) throw new ArgumentException($"Region {region} is not supported. Supported: {string.Join(", ", Prefixes.Keys)}");
        var parts = await Task.WhenAll(Services.Concat(Global).Select(s => LoadAsync(http, s, region, log)));
        var prices = parts.SelectMany(p => p.Prices).ToList();
        prices.AddRange(Spot(await http.GetStringAsync(SpotUrl), region, prices));
        return new(region, parts.Max(p => p.Published)!, prices);
    }

    /// <summary>AWS publishes the average spot discount of the last month for each type, and how often it takes the machine back.</summary>
    public static IEnumerable<Price> Spot(string json, string region, IEnumerable<Price> onDemand)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.GetProperty("spot_advisor").TryGetProperty(region, out var r) || !r.TryGetProperty("Linux", out var linux)) yield break;
        var list = onDemand.Where(p => p.Key.StartsWith("ec2/linux/")).ToDictionary(p => p.Key[10..], p => p.First);
        foreach (var t in linux.EnumerateObject())
            if (list.TryGetValue(t.Name, out var full)) yield return new("spot/ec2/linux/" + t.Name, $"interruption-level-{t.Value.GetProperty("r").GetInt32()}", [new(0, Math.Round(full * (100 - t.Value.GetProperty("s").GetInt32()) / 100, 6))]);
    }

    static async Task<(string Published, List<Price> Prices)> LoadAsync(HttpClient http, string service, string region, Action<string>? log)
    {
        // A folder with files that were downloaded before, laid out as <region>/<service>.csv.
        if (Environment.GetEnvironmentVariable("FOREBILL_PRICE_FILES") is { } local && Path.Combine(local, region, service + ".csv") is var have && File.Exists(have)) { using var r = new StreamReader(have, Encoding.UTF8); return Parse(r, service, region); }
        string url = Root + service + "/current/" + (Global.Contains(service) ? "" : region + "/") + "index.csv";
        // Save the whole file first. Parsing while downloading is slow enough that the server drops the connection.
        string temp = Path.GetTempFileName();
        try
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
                    // Not every service exists in every region.
                    if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) { log?.Invoke($"{service}: not offered in {region}"); return ("", []); }
                    resp.EnsureSuccessStatusCode();
                    await using var file = File.Create(temp);
                    await resp.Content.CopyToAsync(file);
                    break;
                }
                catch (Exception e) when (attempt < 3 && e is (IOException or HttpRequestException { StatusCode: null }))
                {
                    log?.Invoke($"{service}: the connection was lost, trying again");
                    await Task.Delay(2000 * attempt);
                }
            }
            if (Environment.GetEnvironmentVariable("FOREBILL_PRICE_FILES") is { } keep) { Directory.CreateDirectory(Path.Combine(keep, region)); File.Copy(temp, Path.Combine(keep, region, service + ".csv"), true); }
            using var reader = new StreamReader(temp, Encoding.UTF8);
            var result = Parse(reader, service, region);
            log?.Invoke($"{service}: {result.Prices.Count} prices");
            return result;
        }
        finally { File.Delete(temp); }
    }

    public static (string Published, List<Price> Prices) Parse(TextReader reader, string service, string region)
    {
        string published = "";
        string[]? header = null;
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var f = Split(line);
            if (f[0] == "Publication Date") published = f[1][..10];
            if (f[0] == "SKU") { header = f; break; }
        }
        if (header is null) throw new InvalidDataException($"{service}: the price file has no header row");
        var ix = new Dictionary<string, int>();
        for (int i = 0; i < header.Length; i++) ix.TryAdd(header[i], i);
        var found = new Dictionary<string, (string Sku, List<Tier> Tiers)>();
        while ((line = reader.ReadLine()) is not null)
        {
            // Reserved rows are most of the EC2 file, so skip the ones that are not used before splitting.
            bool reserved = line.Contains("\"Reserved\"", StringComparison.Ordinal);
            if (reserved && !(service is "AmazonEC2" or "AmazonRDS" or "AmazonElastiCache" && line.Contains("\"1yr\"", StringComparison.Ordinal) && line.Contains("\"No Upfront\"", StringComparison.Ordinal))) continue;
            var f = Split(line);
            string C(string name) => ix.TryGetValue(name, out int i) && i < f.Length ? f[i] : "";
            if (C("TermType") != (reserved ? "Reserved" : "OnDemand")) continue;
            if (reserved && C("OfferingClass") is not ("standard" or "")) continue;
            string usage = C("usageType");
            if (usage.StartsWith("Global-", StringComparison.Ordinal) && !Global.Contains(service)) continue;
            if (!Global.Contains(service)) usage = StripRegion(usage, region);
            if (Map(service, usage, C, out decimal divide) is not { } key) continue;
            // Some price lists write db.m5.2xl for the type that everything else calls db.m5.2xlarge.
            key = System.Text.RegularExpressions.Regex.Replace(key, @"\.(\d*)xl$", ".$1xlarge");
            if (reserved) { if (!(key.StartsWith("ec2/linux/") || key.StartsWith("rds/") && !key.StartsWith("rds/storage") || key.StartsWith("cache/"))) continue; key = "ri1/" + key; }
            if (!decimal.TryParse(C("PricePerUnit"), NumberStyles.Float, CultureInfo.InvariantCulture, out var price)) continue;
            decimal.TryParse(C("StartingRange"), NumberStyles.Float, CultureInfo.InvariantCulture, out var from);
            string sku = C("SKU");
            if (!found.TryGetValue(key, out var e)) found[key] = e = (sku, []);
            if (e.Sku == sku) e.Tiers.Add(new(from, price / divide));
        }
        var list = new List<Price>();
        foreach (var (key, (sku, tiers)) in found)
        {
            tiers.Sort((a, b) => a.From.CompareTo(b.From));
            // CloudFront and event prices list the same row twice for some regions.
            for (int i = tiers.Count - 1; i > 0; i--) if (tiers[i].From == tiers[i - 1].From) tiers.RemoveAt(i);
            // A free first tier is an account-wide allowance, not something each resource gets.
            if (tiers.Count > 1 && tiers[0].Price == 0) tiers.RemoveAt(0);
            if (tiers.All(t => t.Price == 0)) continue;
            tiers[0] = tiers[0] with { From = 0 };
            list.Add(new(key, sku, [.. tiers]));
        }
        return (published, list);
    }

    static string StripRegion(string usage, string region)
    {
        foreach (var p in new[] { Prefixes[region] + "-", region + "-", region == "eu-west-1" ? "EU-" : "\0" })
            if (usage.StartsWith(p, StringComparison.Ordinal)) return usage[p.Length..];
        return usage;
    }

    static string? Map(string service, string u, Func<string, string> c, out decimal divide)
    {
        divide = 1;
        string op = c("operation");
        switch (service)
        {
            case "AmazonEC2":
                if (u.StartsWith("BoxUsage:"))
                {
                    if (c("CapacityStatus") != "Used" || c("Pre Installed S/W") != "NA" || c("Tenancy") != "Shared") return null;
                    return op switch { "RunInstances" => "ec2/linux/", "RunInstances:0002" => "ec2/windows/", _ => null } is { } os ? os + u[9..] : null;
                }
                if (u.StartsWith("CPUCredits:") && !op.StartsWith("Windows")) return "ec2/credits/" + u[11..];
                if (u == "EBS:VolumeP-Throughput.gp3") { divide = 1024; return "ebs/throughput/gp3"; }
                return u switch
                {
                    "EBS:VolumeUsage" => "ebs/storage/standard", "EBS:VolumeUsage.piops" => "ebs/storage/io1",
                    "EBS:VolumeUsage.gp2" or "EBS:VolumeUsage.gp3" or "EBS:VolumeUsage.io2" or "EBS:VolumeUsage.st1" or "EBS:VolumeUsage.sc1" => "ebs/storage/" + u[16..],
                    "EBS:SnapshotUsage" => "ebs/snapshot", "EBS:VolumeP-IOPS.piops" => "ebs/iops/io1", "EBS:VolumeP-IOPS.gp3" => "ebs/iops/gp3", "EBS:VolumeP-IOPS.io2" => "ebs/iops/io2",
                    "NatGateway-Hours" when op == "NatGateway" => "nat/hours", "NatGateway-Bytes" when op == "NatGateway" => "nat/gb",
                    _ => null,
                };
            case "AmazonRDS":
            {
                string engine = c("Database Engine") switch { "PostgreSQL" => "postgres", "MySQL" => "mysql", "MariaDB" => "mariadb", "Aurora PostgreSQL" => "aurora-postgresql", "Aurora MySQL" => "aurora-mysql", "Any" => "any",
                    "SQL Server" when c("License Model") == "License included" => c("Database Edition") switch { "Express" => "sqlserver-ex", "Web" => "sqlserver-web", "Standard" => "sqlserver-se", "Enterprise" => "sqlserver-ee", _ => "" },
                    "Oracle" when (c("Database Edition"), c("License Model")) == ("Standard Two", "License included") => "oracle-se2",
                    "Oracle" when (c("Database Edition"), c("License Model"), op) == ("Enterprise", "Bring your own license", "CreateDBInstance:0005") => "oracle-ee",
                    _ => "" };
                if (u.StartsWith("ExtendedSupport:Yr1-Yr2:")) return "rds/extended/" + u[24..].ToLowerInvariant().Replace("postgresql", "postgres");
                if (u.StartsWith("ExtendedSupport:Yr3:")) return "rds/extended/yr3/" + u[20..].ToLowerInvariant().Replace("postgresql", "postgres");
                if (engine == "") return null;
                if (u.StartsWith("InstanceUsage:db.") && engine != "any") return $"rds/{engine}/single/{u[14..]}";
                if (u.StartsWith("Multi-AZUsage:db.") && engine != "any") return $"rds/{engine}/multi/{u[14..]}";
                if (u.StartsWith("InstanceUsageIOOptimized:db.") && engine != "any") return $"rds/{engine}/iopt/{u[25..]}";
                if (u is "Aurora:IO-OptimizedStorageUsage") return "aurora/storage-iopt";
                if (u is "Aurora:IO-OptimizedServerlessV2Usage" or "Aurora:ServerlessV2IOOptimizedUsage") return "aurora/acu-iopt";
                if (u is "Aurora:StorageUsage") return "aurora/storage";
                if (u is "Aurora:StorageIOUsage") return "aurora/io";
                if (u is "Aurora:ServerlessV2Usage") return "aurora/acu";
                if (!u.StartsWith("RDS:")) return null;
                string az = u.StartsWith("RDS:Multi-AZ-") ? "multi" : "single";
                return u[4..].Replace("Multi-AZ-", "") switch
                {
                    "GP2-Storage" => $"rds/storage/gp2/{az}", "GP3-Storage" => $"rds/storage/gp3/{az}", "PIOPS-Storage" => $"rds/storage/io1/{az}",
                    "PIOPS-Storage-IO2" => $"rds/storage/io2/{az}", "StorageUsage" => $"rds/storage/standard/{az}",
                    "GP3-Throughput" => $"rds/throughput/gp3/{az}", "GP3-PIOPS" => $"rds/iops/gp3/{az}", "PIOPS" => $"rds/iops/io1/{az}", "IO2-PIOPS" => $"rds/iops/io2/{az}",
                    "ChargedBackupUsage" => "rds/backup", _ => null,
                };
            }
            case "AWSLambda":
                return u switch { "Lambda-GB-Second" => "lambda/gbs/x86_64", "Lambda-GB-Second-ARM" => "lambda/gbs/arm64", "Request" => "lambda/requests/x86_64", "Request-ARM" => "lambda/requests/arm64", "Lambda-Provisioned-Concurrency" => "lambda/provisioned/x86_64", "Lambda-Provisioned-Concurrency-ARM" => "lambda/provisioned/arm64", _ => null };
            case "AmazonS3":
                return u switch { "TimedStorage-ByteHrs" => "s3/storage", "TimedStorage-SIA-ByteHrs" => "s3/storage/ia", "TimedStorage-ZIA-ByteHrs" => "s3/storage/onezone", "TimedStorage-GIR-ByteHrs" => "s3/storage/glacier-ir", "TimedStorage-GlacierByteHrs" => "s3/storage/glacier",  "Requests-Tier1" when op == "" => "s3/write", "Requests-Tier2" when op == "" => "s3/read", _ => null };
            case "AWSELB":
            {
                string kind = op switch { "LoadBalancing:Application" => "application", "LoadBalancing:Network" => "network", "LoadBalancing:Gateway" => "gateway", "LoadBalancing" => "classic", _ => "" };
                if (kind == "") return null;
                return u switch { "LoadBalancerUsage" => $"elb/{kind}/hours", "LCUUsage" => $"elb/{kind}/lcu", "DataProcessing-Bytes" => $"elb/{kind}/gb", _ => null };
            }
            case "AmazonElastiCache":
                if (u.StartsWith("CachedData:")) return "cache-serverless/" + u[11..].ToLowerInvariant();
                if (u.StartsWith("ElastiCacheProcessingUnits:")) return "cache-serverless/units/" + u[27..].ToLowerInvariant();
                return u.StartsWith("NodeUsage:") && c("Cache Engine") is "Redis" or "Valkey" or "Memcached" ? u.StartsWith("NodeUsage:") ? $"cache/{c("Cache Engine").ToLowerInvariant()}/{u[10..]}" : null : null;
            case "AmazonDynamoDB":
                return u switch { "WriteRequestUnits" => "dynamodb/write", "ReadRequestUnits" => "dynamodb/read", "TimedStorage-ByteHrs" => "dynamodb/storage", "TimedPITRStorage-ByteHrs" => "dynamodb/pitr", "ReadCapacityUnit-Hrs" => "dynamodb/rcu", "WriteCapacityUnit-Hrs" => "dynamodb/wcu", _ => null };
            case "AmazonVPC":
                return u switch { "PublicIPv4:InUseAddress" => "vpc/ipv4", "VpcEndpoint-Hours" => "vpce/hours", "VpcEndpoint-Bytes" => "vpce/gb", "TransitGateway-Hours" when op == "TransitGatewayVPC" => "tgw/hours", "TransitGateway-Bytes" when op == "TransitGatewayVPC" => "tgw/gb", "VPN-Usage-Hours:ipsec.1" => "vpn/hours", "ClientVPN-EndpointHours" => "clientvpn/hours", _ => null };
            case "AmazonEKS": return u switch { "AmazonEKS-Hours:perCluster" => "eks/cluster", "AmazonEKS-Hours:extendedSupport" => "eks/extended", _ => null };
            case "AmazonECS":
                return u switch { "Fargate-vCPU-Hours:perCPU" => "fargate/cpu/x86_64", "Fargate-GB-Hours" => "fargate/memory/x86_64", "Fargate-ARM-vCPU-Hours:perCPU" => "fargate/cpu/arm64", "Fargate-ARM-GB-Hours" => "fargate/memory/arm64", _ => null };
            case "AmazonCloudWatch":
                return u switch { "DataProcessing-Bytes" when op == "PutLogEvents" => "logs/ingest", "TimedStorage-ByteHrs" => "logs/storage", "CW:AlarmMonitorUsage" => "cloudwatch/alarm", "CW:MetricMonitorUsage" => "cloudwatch/metric", _ => null };
            case "awskms": return u switch { "KMS-Keys" => "kms/key", "KMS-Requests" => "kms/requests", _ => null };
            case "AWSSecretsManager": return u == "AWSSecretsManager-Secrets" ? "secrets/secret" : null;
            case "AWSQueueService": return u switch { "Requests-Tier1" or "Requests-RBP" => "sqs/standard", "Requests-FIFO-Tier1" or "Requests-FIFO-RBP" => "sqs/fifo", _ => null };
            case "AmazonEFS": return u == "TimedStorage-ByteHrs" ? "efs/storage" : null;
            case "AmazonES":
                if (c("Instance Type").EndsWith(".search") && u.StartsWith("ESInstance:")) return "opensearch/" + c("Instance Type");
                return u switch { "ES:GP3-Storage" => "opensearch/storage/gp3", "ES:GP2-Storage" => "opensearch/storage/gp2", "SearchOCU" => "opensearch/ocu/search", "IndexingOCU" => "opensearch/ocu/index", _ => null };
            case "AWSDataTransfer": return u switch { "DataTransfer-Out-Bytes" => "transfer/out", "DataTransfer-Regional-Bytes" => "transfer/zone", _ => null };
            case "AmazonECR": return u == "TimedStorage-ByteHrs" ? "ecr/storage" : null;
            case "AmazonRoute53": return u switch { "HostedZone" => "route53/zone", "DNS-Queries" => "route53/queries", "Health-Check-AWS" => "route53/health", _ => null };
            case "AmazonCloudFront": return u switch { "EU-DataTransfer-Out-Bytes" => "cloudfront/gb/eu", "US-DataTransfer-Out-Bytes" => "cloudfront/gb/us", "EU-Requests-Tier2-HTTPS" => "cloudfront/requests/eu", "US-Requests-Tier2-HTTPS" => "cloudfront/requests/us", _ => null };
            case "AmazonSNS": return u switch { "Requests-Tier1" => "sns/requests", "DeliveryAttempts-HTTP" => "sns/http", "DeliveryAttempts-SMTP" => "sns/email", _ => null };
            case "AmazonStates": return u switch { "StateTransition" => "sfn/transitions", "StepFunctions-Request" => "sfn/express", "StepFunctions-GB-Second" => "sfn/express-gbs", _ => null };
            case "AmazonApiGateway":
                if (u.StartsWith("ApiGatewayCacheUsage:")) return "apigw/cache/" + u[21..^2];
                return u switch { "ApiGatewayRequest" => "apigw/rest", "ApiGatewayHttpRequest" => "apigw/http", "ApiGatewayMessage" => "apigw/messages", "ApiGatewayMinute" => "apigw/minutes", _ => null };
            case "AmazonKinesis": return u switch { "Storage-ShardHour" => "kinesis/shard", "PutRequestPayloadUnits" => "kinesis/put", "OnDemand-StreamHour" => "kinesis/stream", "OnDemand-BilledIncomingBytes" => "kinesis/in", "OnDemand-BilledOutgoingBytes" => "kinesis/out", _ => null };
            case "AmazonKinesisFirehose": return u is "DirectPUT-no-rounding-BilledBytes" or "BilledBytes" && op is "PutRecord" ? "firehose/gb" : null;
            case "AmazonMSK": return op == "RunBroker" && u.StartsWith("Kafka.") ? "msk/" + u.ToLowerInvariant() : op == "RunBroker" && u.StartsWith("Express.") ? "msk/" + u.ToLowerInvariant() : u == "Kafka.Storage.GP2" ? "msk/storage" : null;
            case "AmazonRedshift": return u.StartsWith("Node:") ? "redshift/" + u[5..] : u == "RMS:ra3.4xlarge" ? "redshift/storage" : u == "Redshift:ServerlessUsage" ? "redshift/rpu" : null;
            case "AmazonDocDB" or "AmazonNeptune":
            {
                string db = service == "AmazonDocDB" ? "docdb/" : "neptune/";
                return u.StartsWith("InstanceUsage:") ? db + u[14..] : u switch { "StorageUsage" => db + "storage", "StorageIOUsage" => db + "io", _ => null };
            }
            case "awswaf": return u switch { "WebACLV2" or "WebACL" => "waf/acl", "RuleV2" => "waf/rule", "RequestV2-Tier1" => "waf/requests", _ => null };
            case "AWSNetworkFirewall": return u switch { "Endpoint-Hour" => "netfw/hours", "Traffic-GB-Processed" => "netfw/gb", _ => null };
            case "AmazonFSx": return op.StartsWith("CreateFileSystem:") && (u.StartsWith("Storage") || u.StartsWith("ThroughputCapacity")) ? $"fsx/{op[17..].ToLowerInvariant()}/{u}" : null;
            case "AWSGlobalAccelerator": return u == "Global-Accelerator-fixed-fee" ? "accelerator/hours" : null;
            case "AmazonMemoryDB": return u.StartsWith("NodeUsage:") ? (u.EndsWith(":Valkey") ? "memorydb/valkey/" + u[10..^7] : "memorydb/redis/" + u[10..]) : u switch { "DataWritten" => "memorydb/written/redis", "DataWritten:Valkey" => "memorydb/written/valkey", _ => null };
            case "AmazonDAX": return u.StartsWith("NodeUsage:") ? "dax/" + u[10..] : null;
            case "AWSCertificateManager": return u switch { "PaidPrivateCA" => "acmpca/general", "ShortLivedCertificatePrivateCA" => "acmpca/short", "PrivateCertificatesIssued" => "acmpca/certificate/general", "ShortLivedCertificatesIssued" => "acmpca/certificate/short", _ => null };
            case "AWSDirectConnect": return u.IndexOf("-PortUsage:", StringComparison.Ordinal) is > 0 and var port ? "dx/" + u[(port + 11)..] : null;
            case "AmazonCognito": return u switch { "CognitoLiteMAU" => "cognito/lite", "CognitoEssentialsMAU" => "cognito/essentials", "CognitoPlusMAU" => "cognito/plus", _ => null };
            case "AWSAppSync": return u.StartsWith("AppSyncCacheUsage:") ? "appsync/cache/" + u[18..] : u switch { "GraphQLInvocation" => "appsync/requests", "GraphQLNotification" => "appsync/updates", _ => null };
            case "AWSAppRunner": return u switch { "AppRunner-vCPU-hours" => "apprunner/cpu", "AppRunner-Provisioned-GB-hours" => "apprunner/memory", _ => null };
            case "CloudHSM": return u switch { "CloudHSMv2Usage" => "cloudhsm/hsm1.medium", "CloudHSMv2Usage-hsm2m.m" => "cloudhsm/hsm2m.medium", _ => null };
            case "AmazonPrometheus": return u switch { "AMP:MetricSampleCount" => "prometheus/samples", "AMP:MetricStorageByteHrs" => "prometheus/storage", "AMP:CollectorHours" => "prometheus/collector", _ => null };
            case "AmazonGrafana": return u switch { "Grafana:EditorUser" => "grafana/editor", "Grafana:ViewerUser" => "grafana/viewer", _ => null };
            case "AmazonLightsail": return u.StartsWith("BundleUsage:") ? "lightsail/" + u[12..] : null;
            case "ElasticMapReduce": return u.StartsWith("BoxUsage:") ? "emr/" + u[9..] : null;
            case "AWSDataSync": return u == "Transferred-Bytes" ? "datasync/gb" : null;
            case "AmazonMQ":
                foreach (var (lead, kind) in new[] { ("Single-AZUsage:", "activemq/single"), ("Multi-AZUsage:", "activemq/multi"), ("RabbitMQ-Single-InstanceUsage:", "rabbitmq/single"), ("RabbitMQ-3-InstanceUsage:", "rabbitmq/cluster") }) if (u.StartsWith(lead)) return $"mq/{kind}/{u[lead.Length..]}";
                return u switch { "TimedStorage-ByteHrs" => "mq/activemq/storage", "TimedStorage-RabbitMQ-ByteHrs" => "mq/rabbitmq/storage", _ => null };
            case "AWSGlue": return u switch { "ETL-DPU-Hour" => "glue/job", "ETL-Flex-DPU-Hour" => "glue/flex", "Crawler-DPU-Hour" => "glue/crawler", _ => null };
            case "AWSDatabaseMigrationSvc": return u.StartsWith("InstanceUsg:") ? "dms/single/" + u[12..] : u.StartsWith("Multi-AZUsg:") ? "dms/multi/" + u[12..] : u switch { "DMS:GP2-Storage" => "dms/storage/single", "DMS:Multi-AZ-GP2-Storage" => "dms/storage/multi", _ => null };
            case "AWSCloudTrail": return u switch { "DataEventsRecorded" => "trail/data", "PaidEventsRecorded" => "trail/management", _ => null };
            case "AWSConfig": return u switch { "ConfigurationItemRecorded" => "config/items", "ConfigRuleEvaluations" => "config/rules", _ => null };
            case "AWSSystemsManager": return u == "PS-Advanced-Param-Tier1" ? "ssm/advanced" : null;
            case "AmazonAthena": return u == "DataScannedInTB" ? "athena/tb" : null;
            case "AWSBackup": return u switch { "WarmStorage-ByteHrs-EFS" => "backup/warm", _ => null };
            case "AWSEvents": return u == "Event-64K-Chunks" && op == "PutEvents" ? "events/custom" : null;
            case "AmazonMWAA": return u.StartsWith("Airflow-") && (u.EndsWith("Environment") || u.EndsWith("Worker")) ? "mwaa/" + u[8..].ToLowerInvariant() : null;
            case "AWSTransfer": return u == "ProtocolHours" ? "transferfamily/hours" : u == "UPLOAD" ? "transferfamily/gb" : null;
            case "CodeBuild": return u.StartsWith("Build-Min:") && !u.Contains("Reserved") ? "codebuild/" + u[10..].ToLowerInvariant() : null;
            case "AmazonSageMaker": return u.StartsWith("Host:ml.") ? "sagemaker/host/" + u[5..] : u.StartsWith("Notebk:ml.") ? "sagemaker/notebook/" + u[7..] : null;
        }
        return null;
    }

    static string[] Split(string line)
    {
        var list = new List<string>(100);
        int i = 0;
        while (i <= line.Length)
        {
            if (i < line.Length && line[i] == '"')
            {
                int e = i + 1; bool escaped = false;
                while (e < line.Length && (line[e] != '"' || e + 1 < line.Length && line[e + 1] == '"')) { if (line[e] == '"') { e++; escaped = true; } e++; }
                e = Math.Min(e, line.Length);
                string v = line[(i + 1)..e]; list.Add(escaped ? v.Replace("\"\"", "\"") : v); i = e + 2;
            }
            else { int e = line.IndexOf(',', i); if (e < 0) e = line.Length; list.Add(line[i..e]); i = e + 1; }
        }
        return [.. list];
    }
}
