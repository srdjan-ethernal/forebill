using System.Globalization;
using System.Text;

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
    ];

    public static async Task<PriceBook> BuildAsync(HttpClient http, string region, Action<string>? log = null)
    {
        if (!Prefixes.ContainsKey(region)) throw new ArgumentException($"Region {region} is not supported. Supported: {string.Join(", ", Prefixes.Keys)}");
        var parts = await Task.WhenAll(Services.Select(s => LoadAsync(http, s, region, log)).Append(LoadAsync(http, "AmazonRoute53", region, log)));
        return new(region, parts.Max(p => p.Published)!, parts.SelectMany(p => p.Prices));
    }

    static async Task<(string Published, List<Price> Prices)> LoadAsync(HttpClient http, string service, string region, Action<string>? log)
    {
        string url = Root + service + "/current/" + (service == "AmazonRoute53" ? "" : region + "/") + "index.csv";
        // Save the whole file first. Parsing while downloading is slow enough that the server drops the connection.
        string temp = Path.GetTempFileName();
        try
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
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
            // Reserved rows are most of the EC2 file, so skip them before splitting.
            if (!line.Contains("\"OnDemand\"", StringComparison.Ordinal)) continue;
            var f = Split(line);
            string C(string name) => ix.TryGetValue(name, out int i) && i < f.Length ? f[i] : "";
            if (C("TermType") != "OnDemand") continue;
            string usage = C("usageType");
            if (usage.StartsWith("Global-", StringComparison.Ordinal)) continue;
            usage = StripRegion(usage, region);
            if (Map(service, usage, C, out decimal divide) is not { } key) continue;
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
                    "EBS:VolumeP-IOPS.piops" => "ebs/iops/io1", "EBS:VolumeP-IOPS.gp3" => "ebs/iops/gp3", "EBS:VolumeP-IOPS.io2" => "ebs/iops/io2",
                    "NatGateway-Hours" when op == "NatGateway" => "nat/hours", "NatGateway-Bytes" when op == "NatGateway" => "nat/gb",
                    _ => null,
                };
            case "AmazonRDS":
            {
                string engine = c("Database Engine") switch { "PostgreSQL" => "postgres", "MySQL" => "mysql", "MariaDB" => "mariadb", "Aurora PostgreSQL" => "aurora-postgresql", "Aurora MySQL" => "aurora-mysql", "Any" => "any", _ => "" };
                if (engine == "") return null;
                if (u.StartsWith("InstanceUsage:db.") && engine != "any") return $"rds/{engine}/single/{u[14..]}";
                if (u.StartsWith("Multi-AZUsage:db.") && engine != "any") return $"rds/{engine}/multi/{u[14..]}";
                if (u is "Aurora:StorageUsage") return "aurora/storage";
                if (u is "Aurora:StorageIOUsage") return "aurora/io";
                if (u is "Aurora:ServerlessV2Usage") return "aurora/acu";
                if (!u.StartsWith("RDS:")) return null;
                string az = u.StartsWith("RDS:Multi-AZ-") ? "multi" : "single";
                return u[4..].Replace("Multi-AZ-", "") switch
                {
                    "GP2-Storage" => $"rds/storage/gp2/{az}", "GP3-Storage" => $"rds/storage/gp3/{az}", "PIOPS-Storage" => $"rds/storage/io1/{az}",
                    "PIOPS-Storage-IO2" => $"rds/storage/io2/{az}", "StorageUsage" => $"rds/storage/standard/{az}",
                    "GP3-PIOPS" => $"rds/iops/gp3/{az}", "PIOPS" => $"rds/iops/io1/{az}", "IO2-PIOPS" => $"rds/iops/io2/{az}",
                    "ChargedBackupUsage" => "rds/backup", _ => null,
                };
            }
            case "AWSLambda":
                return u switch { "Lambda-GB-Second" => "lambda/gbs/x86_64", "Lambda-GB-Second-ARM" => "lambda/gbs/arm64", "Request" => "lambda/requests/x86_64", "Request-ARM" => "lambda/requests/arm64", _ => null };
            case "AmazonS3":
                return u switch { "TimedStorage-ByteHrs" => "s3/storage", "Requests-Tier1" when op == "" => "s3/write", "Requests-Tier2" when op == "" => "s3/read", _ => null };
            case "AWSELB":
            {
                string kind = op switch { "LoadBalancing:Application" => "application", "LoadBalancing:Network" => "network", "LoadBalancing:Gateway" => "gateway", "LoadBalancing" => "classic", _ => "" };
                if (kind == "") return null;
                return u switch { "LoadBalancerUsage" => $"elb/{kind}/hours", "LCUUsage" => $"elb/{kind}/lcu", "DataProcessing-Bytes" => $"elb/{kind}/gb", _ => null };
            }
            case "AmazonElastiCache":
                return u.StartsWith("NodeUsage:") && c("Cache Engine") is "Redis" or "Valkey" or "Memcached" ? u.StartsWith("NodeUsage:") ? $"cache/{c("Cache Engine").ToLowerInvariant()}/{u[10..]}" : null : null;
            case "AmazonDynamoDB":
                return u switch { "WriteRequestUnits" => "dynamodb/write", "ReadRequestUnits" => "dynamodb/read", "TimedStorage-ByteHrs" => "dynamodb/storage", "ReadCapacityUnit-Hrs" => "dynamodb/rcu", "WriteCapacityUnit-Hrs" => "dynamodb/wcu", _ => null };
            case "AmazonVPC":
                return u switch { "PublicIPv4:InUseAddress" => "vpc/ipv4", "VpcEndpoint-Hours" => "vpce/hours", "VpcEndpoint-Bytes" => "vpce/gb", _ => null };
            case "AmazonEKS": return u == "AmazonEKS-Hours:perCluster" ? "eks/cluster" : null;
            case "AmazonECS":
                return u switch { "Fargate-vCPU-Hours:perCPU" => "fargate/cpu/x86_64", "Fargate-GB-Hours" => "fargate/memory/x86_64", "Fargate-ARM-vCPU-Hours:perCPU" => "fargate/cpu/arm64", "Fargate-ARM-GB-Hours" => "fargate/memory/arm64", _ => null };
            case "AmazonCloudWatch":
                return u switch { "DataProcessing-Bytes" when op == "PutLogEvents" => "logs/ingest", "TimedStorage-ByteHrs" => "logs/storage", "CW:AlarmMonitorUsage" => "cloudwatch/alarm", _ => null };
            case "awskms": return u switch { "KMS-Keys" => "kms/key", "KMS-Requests" => "kms/requests", _ => null };
            case "AWSSecretsManager": return u == "AWSSecretsManager-Secrets" ? "secrets/secret" : null;
            case "AWSQueueService": return u switch { "Requests-Tier1" or "Requests-RBP" => "sqs/standard", "Requests-FIFO-Tier1" or "Requests-FIFO-RBP" => "sqs/fifo", _ => null };
            case "AmazonEFS": return u == "TimedStorage-ByteHrs" ? "efs/storage" : null;
            case "AmazonES":
                if (c("Instance Type").EndsWith(".search") && u.StartsWith("ESInstance:")) return "opensearch/" + c("Instance Type");
                return u switch { "ES:GP3-Storage" => "opensearch/storage/gp3", "ES:GP2-Storage" => "opensearch/storage/gp2", _ => null };
            case "AWSDataTransfer": return u == "DataTransfer-Out-Bytes" ? "transfer/out" : null;
            case "AmazonECR": return u == "TimedStorage-ByteHrs" ? "ecr/storage" : null;
            case "AmazonRoute53": return u == "HostedZone" ? "route53/zone" : null;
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
