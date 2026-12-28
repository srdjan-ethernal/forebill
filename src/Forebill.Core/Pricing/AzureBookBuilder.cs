using System.Text.Json;

namespace Forebill.Pricing;

/// <summary>Builds a price book from the public Azure Retail Prices API. No Azure account is needed.</summary>
public static class AzureBookBuilder
{
    const string Root = "https://prices.azure.com/api/retail/prices?api-version=2023-01-01-preview&$filter=";
    public static readonly string[] Regions =
    [
        "eastus", "eastus2", "westus", "westus2", "westus3", "centralus", "southcentralus", "northeurope", "westeurope", "uksouth", "ukwest", "francecentral", "germanywestcentral", "swedencentral", "switzerlandnorth",
        "norwayeast", "italynorth", "polandcentral", "spaincentral", "canadacentral", "brazilsouth", "australiaeast", "southeastasia", "eastasia", "japaneast", "koreacentral", "centralindia", "southafricanorth", "uaenorth",
    ];

    static readonly string[] Services =
    [
        "Virtual Machines", "Storage", "Virtual Network", "Azure Kubernetes Service", "Azure Database for PostgreSQL", "Azure Database for MySQL", "Azure App Service", "Redis Cache", "Container Registry", "Key Vault",
        "Log Analytics", "SQL Database", "Functions", "Application Gateway", "Bandwidth", "Azure Cosmos DB", "Azure Container Apps", "Service Bus", "Event Hubs", "VPN Gateway", "Azure Firewall", "Container Instances", "Azure Bastion", "ExpressRoute",
    ];

    public static async Task<PriceBook> BuildAsync(HttpClient http, string region, Action<string>? log = null)
    {
        if (!Regions.Contains(region)) throw new ArgumentException($"Azure region {region} is not supported. Supported: {string.Join(", ", Regions)}");
        var found = new Dictionary<string, (string Sku, SortedDictionary<decimal, decimal> Tiers)>();
        string newest = "";
        var filters = Services.Select(s => (Name: s, Filter: $"serviceName eq '{s}' and armRegionName eq '{region}' and priceType eq 'Consumption'"))
            .Append(("NAT Gateway", "productName eq 'NAT Gateway' and armRegionName eq 'Global'"))
            .Append(("Load Balancer", "productName eq 'Load Balancer' and armRegionName eq 'Global'"));
        foreach (var (name, filter) in filters)
        {
            int before = found.Count;
            for (string? url = Root + Uri.EscapeDataString(filter); url is not null;)
            {
                using var doc = await GetAsync(http, url, log);
                foreach (var i in doc.RootElement.GetProperty("Items").EnumerateArray())
                {
                    string S(string k) => i.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
                    if (S("type") != "Consumption") continue;
                    if (Map(S("serviceName"), S("productName"), S("skuName"), S("meterName"), S("armSkuName"), S("unitOfMeasure"), out decimal divide) is not { } key) continue;
                    string day = S("effectiveStartDate"); if (day.Length >= 10 && string.CompareOrdinal(day[..10], newest) > 0) newest = day[..10];
                    decimal from = i.GetProperty("tierMinimumUnits").GetDecimal() * divide, price = i.GetProperty("retailPrice").GetDecimal() / divide;
                    if (!found.TryGetValue(key, out var e)) found[key] = e = (S("meterId"), []);
                    if (e.Sku == S("meterId")) e.Tiers.TryAdd(from, price);
                    if (key.StartsWith("az/vm/linux/") && i.TryGetProperty("savingsPlan", out var plans))
                        foreach (var p in plans.EnumerateArray())
                            if (p.GetProperty("term").GetString() == "1 Year") found["ri1/" + key] = (S("meterId"), new() { [0] = p.GetProperty("retailPrice").GetDecimal() });
                }
                url = doc.RootElement.TryGetProperty("NextPageLink", out var next) ? next.GetString() : null;
            }
            log?.Invoke($"{name}: {found.Count - before} prices");
        }
        var list = new List<Price>();
        foreach (var (key, (sku, tiers)) in found)
        {
            var t = tiers.Select(x => new Tier(x.Key, x.Value)).ToList();
            if (t.Count > 1 && t[0].Price == 0) t.RemoveAt(0);
            if (t.All(x => x.Price == 0)) continue;
            t[0] = t[0] with { From = 0 };
            list.Add(new(key, sku, [.. t]));
        }
        return new(region, DateTime.UtcNow.ToString("yyyy-MM-dd"), list);
    }

    static async Task<JsonDocument> GetAsync(HttpClient http, string url, Action<string>? log)
    {
        for (int attempt = 1; ; attempt++)
        {
            using var r = await http.GetAsync(url);
            // The service limits how fast it can be asked, so wait and ask again.
            if ((int)r.StatusCode is 429 or >= 500 && attempt < 8) { log?.Invoke("the price service is busy, waiting"); await Task.Delay(TimeSpan.FromSeconds(5 * attempt)); continue; }
            r.EnsureSuccessStatusCode();
            return JsonDocument.Parse(await r.Content.ReadAsStringAsync());
        }
    }

    static string? Map(string service, string product, string sku, string meter, string arm, string unit, out decimal divide)
    {
        divide = unit switch { "10K" => 10_000, "10" => 10, "1K" => 1_000, "100K" => 100_000, "1M" => 1_000_000, "1/Day" => 24, _ => 1 };
        bool P(string x) => product.Contains(x, StringComparison.Ordinal); bool M(string x) => meter.Contains(x, StringComparison.Ordinal);
        switch (service)
        {
            case "Virtual Machines":
                if (P("CloudServices") || P("Cloud Services") || P("Dedicated") || arm == "" || meter.Contains("Low Priority") || sku.Contains("Low Priority")) return null;
                string os = P("Windows") ? "windows" : "linux";
                return sku.EndsWith("Spot") || M("Spot") ? os == "linux" ? "spot/az/vm/linux/" + arm : null : $"az/vm/{os}/{arm}";
            case "Storage":
                if (product.EndsWith("Managed Disks") && meter == sku + " Disk") return "az/disk/" + sku.Replace(' ', '/');
                if (product == "Premium SSD v2 Managed Disks" || product == "Azure Premium SSD v2") return null;
                if (product == "General Block Blob v2" && unit == "1 GB/Month" && M("Data Stored")) return "az/blob/" + sku.ToLowerInvariant().Replace(' ', '/');
                if (product == "General Block Blob v2" && sku == "Hot LRS") return M("Write Operations") ? "az/blob/writes" : M("Read Operations") ? "az/blob/reads" : null;
                if (product == "Files v2" && sku == "Hot LRS" && M("Data Stored")) return "az/files/hot";
                return product == "Standard HDD Managed Disks" && M("Snapshots") && sku == "Snapshots LRS" ? "az/snapshot" : null;
            case "Virtual Network": return meter switch { "Standard IPv4 Static Public IP" => "az/ip/standard", "Basic IPv4 Static Public IP" => "az/ip/basic", "Standard Private Endpoint" => "az/privatelink/hours", _ => null };
            case "NAT Gateway": return meter switch { "Standard Gateway" => "az/nat/hours", "Standard Data Processed" => "az/nat/gb", _ => null };
            case "Load Balancer": return meter switch { "Standard Included LB Rules and Outbound Rules" => "az/lb/rules", "Standard Overage LB Rules and Outbound Rules" => "az/lb/extra-rule", "Standard Data Processed" => "az/lb/gb", _ => null };
            case "Azure Kubernetes Service": return meter switch { "Standard Uptime SLA" => "az/aks/standard", "Standard Long Term Support" => "az/aks/lts", _ => null };
            case "Azure Database for PostgreSQL" or "Azure Database for MySQL":
            {
                if (!P("Flexible Server") && product != "Azure Database for PostgreSQL Flex Server Storage") return null;
                string db = service.EndsWith("MySQL") ? "az/mysql/" : "az/postgres/";
                if (P("Backup")) return meter == "Backup Storage LRS Data Stored" ? db + "backup" : null;
                if (meter == "Storage Data Stored") return db + "storage";
                if (P("Burstable BS")) return db + sku.Replace("Standard_", "").ToUpperInvariant().Replace("MS2", "MS");
                // One price for each vCore of a series, such as Ddsv5.
                var at = System.Text.RegularExpressions.Regex.Match(product, @"(?:General Purpose|Business Critical|Memory Optimized) (\w+?) Series");
                return at.Success && sku is "1 vCore" or "vCore" && !P("Zone") ? $"{db}vcore/{at.Groups[1].Value.ToLowerInvariant()}" : null;
            }
            case "Azure App Service": return P("Plan") && !P("Isolated") && !M("Stamp") && unit == "1 Hour" ? $"az/app/{(P("Linux") ? "linux" : "windows")}/{sku.Replace(" ", "").ToUpperInvariant()}" : null;
            case "Redis Cache": return product is "Azure Redis Cache Basic" or "Azure Redis Cache Standard" or "Azure Redis Cache Premium" && meter == sku + " Cache" ? $"az/redis/{product[18..].ToLowerInvariant()}/{sku.ToLowerInvariant()}" : null;
            case "Container Registry": return meter.EndsWith("Registry Unit") && !M("Replication") ? "az/acr/" + sku.ToLowerInvariant() : meter == "Data Stored" && sku == "Standard" ? "az/acr/storage" : null;
            case "Key Vault": return (sku, meter) == ("Standard", "Operations") ? "az/keyvault/operations" : null;
            case "Log Analytics": return meter switch { "Analytics Logs Data Ingestion" => "az/logs/ingest", "Analytics Logs Data Retention" => "az/logs/retention", _ => null };
            case "SQL Database":
                if (product.StartsWith("SQL Database Single ") && meter.EndsWith(" DTU") && !sku.Contains("Secondary")) return "az/sql/" + sku.ToLowerInvariant();
                if (product == "SQL Database Single Standard" && meter.EndsWith("DTUs") && !sku.Contains(' ')) return "az/sql/" + sku.ToLowerInvariant();
                if (P("General Purpose") && P("Compute Gen5") && !P("Serverless") && sku is "1 vCore" or "vCore") return "az/sql/gp/vcore";
                if (P("Business Critical") && P("Compute Gen5") && sku is "1 vCore" or "vCore") return "az/sql/bc/vcore";
                if (P("General Purpose") && P("Serverless") && P("Gen5") && (sku, meter) == ("1 vCore", "vCore")) return "az/sql/serverless/vcore";
                return P("General Purpose") && P("Storage") && meter.EndsWith("Data Stored") && !M("Free") ? "az/sql/gp/storage" : null;
            case "Functions": return product == "Functions" ? meter switch { "Standard Execution Time" => "az/functions/gbs", "Standard Total Executions" => "az/functions/requests", _ => null } : null;
            case "Application Gateway": return (product, meter) switch { ("Application Gateway Standard v2", "Standard Fixed Cost") => "az/appgw/standard/hours", ("Application Gateway Standard v2", "Standard Capacity Units") => "az/appgw/standard/units", ("Application Gateway WAF v2", "Standard Fixed Cost") => "az/appgw/waf/hours", ("Application Gateway WAF v2", "Standard Capacity Units") => "az/appgw/waf/units", _ => null };
            case "Bandwidth": return product.StartsWith("Rtn Preference") && meter == "Standard Data Transfer Out" ? "az/transfer/out" : null;
            case "Azure Cosmos DB": return (product, meter) switch { ("Azure Cosmos DB", "100 RU/s") => "az/cosmos/ru", ("Azure Cosmos DB autoscale", "AP1 100 RUs") => "az/cosmos/autoscale", ("Azure Cosmos DB serverless", "1M RUs") => "az/cosmos/serverless", ("Azure Cosmos DB", "Data Stored") when sku == "RUs" => "az/cosmos/storage", _ => null };
            case "Azure Container Apps": return meter switch { "Standard vCPU Active Usage" => "az/aca/cpu", "Standard Memory Active Usage" => "az/aca/memory", "Standard Requests" => "az/aca/requests", _ => null };
            case "Service Bus": return meter switch { "Premium Messaging Unit" => "az/servicebus/premium", "Standard Base Unit" when unit == "1/Hour" => "az/servicebus/standard", "Standard Messaging Operations" => "az/servicebus/operations", _ => null };
            case "Event Hubs": return meter switch { "Basic Throughput Unit" => "az/eventhub/basic", "Standard Throughput Unit" => "az/eventhub/standard", "Premium Processing Unit" => "az/eventhub/premium", "Standard Ingress Events" => "az/eventhub/events", _ => null };
            case "VPN Gateway": return meter == sku || meter == "Basic Gateway" ? "az/vpn/" + sku.ToLowerInvariant() : null;
            case "Azure Firewall": return product == "Azure Firewall" ? meter switch { "Standard Deployment" => "az/firewall/standard/hours", "Standard Data Processed" => "az/firewall/standard/gb", "Premium Deployment" => "az/firewall/premium/hours", "Premium Data Processed" => "az/firewall/premium/gb", "Basic Deployment" => "az/firewall/basic/hours", "Basic Data Processed" => "az/firewall/basic/gb", _ => null } : null;
            case "Container Instances": return meter switch { "Standard vCPU Duration" => "az/aci/cpu", "Standard Memory Duration" => "az/aci/memory", _ => null };
            case "Azure Bastion": return meter switch { "Basic Gateway" => "az/bastion/basic", "Standard Gateway" => "az/bastion/standard", _ => null };
        }
        return null;
    }
}
