using System.Globalization;

namespace Forebill.Pricing;

/// <summary>
/// Builds a price book for Google Cloud. Google's own price service needs an API key, so this uses the open price file of
/// github.com/Cyclenerd/google-cloud-pricing-cost-calculator (Apache License 2.0), which is generated from it.
/// </summary>
public static class GoogleBookBuilder
{
    public const string Url = "https://raw.githubusercontent.com/Cyclenerd/google-cloud-pricing-cost-calculator/master/pricing.yml";

    public static async Task<PriceBook> BuildAsync(HttpClient http, string region, Action<string>? log = null)
    {
        log?.Invoke("reading the Google Cloud price file");
        return Parse(new StringReader(await http.GetStringAsync(Url)), region) is { Count: > 0 } b ? b : throw new ArgumentException($"Google Cloud region {region} is not in the price file");
    }

    /// <summary>The file is a tree of names with two spaces for each level. Only that part of YAML is read.</summary>
    public static PriceBook Parse(TextReader reader, string region)
    {
        var path = new List<string>(); var found = new Dictionary<string, List<Tier>>(); string published = "";
        while (reader.ReadLine() is { } line)
        {
            int indent = 0; while (indent < line.Length && line[indent] == ' ') indent++;
            int colon = line.IndexOf(':', indent);
            if (colon < 0 || line[indent] == '-') continue;
            int depth = indent / 2; if (depth > path.Count) continue;
            path.RemoveRange(depth, path.Count - depth); path.Add(line[indent..colon]);
            string value = line[(colon + 1)..].Trim();
            if (value == "") continue;
            if (path is ["about", "timestamp"] && long.TryParse(value, out long s)) published = DateTimeOffset.FromUnixTimeSeconds(s).ToString("yyyy-MM-dd");
            if (!decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var price) || price == 0) continue;
            foreach (var (key, from) in Map(path, region))
            {
                if (!found.TryGetValue(key, out var t)) found[key] = t = [];
                t.Add(new(from, key.StartsWith("ri1/") ? Math.Round(price / 730, 8) : price));
            }
        }
        return new(region, published, found.Select(f => new Price(f.Key, "google-cloud-pricing-file", [.. f.Value.OrderBy(t => t.From)])));
    }

    static IEnumerable<(string, decimal)> Map(List<string> p, string region)
    {
        bool here = p.Contains(region); string last = p[^1];
        if (p is ["compute", "license", var machine, "cost", "windows", "hour"]) yield return ("gcp/windows/" + machine, 0);
        if (!here) yield break;
        if (p is ["compute", "instance", var type, "cost", _, _])
        {
            if (last == "hour") yield return ("gcp/vm/" + type, 0);
            if (last == "hour_spot") yield return ("spot/gcp/vm/" + type, 0);
            if (last == "month_1y") yield return ("ri1/gcp/vm/" + type, 0);
        }
        if (p is ["compute", "storage", var disk, "cost", _, "month"]) yield return ("gcp/disk/" + disk, 0);
        if (p is ["compute", "network", "ip", var ip, "cost", _, "hour"]) yield return ("gcp/ip/" + ip, 0);
        if (p is ["compute", "network", "nat", "gateway", "cost", _, "hour"]) yield return ("gcp/nat/hours", 0);
        if (p is ["compute", "network", "nat", "data", "cost", _, "month"]) yield return ("gcp/nat/gb", 0);
        if (p is ["compute", "network", "vpn", "tunnel", "cost", _, "hour"]) yield return ("gcp/vpn/hours", 0);
        if (p is ["compute", "network", "traffic", "egress", "internet", "cost", var step, _, "month"]) yield return ("gcp/transfer/out", step switch { "0-1" => 0, "1-10" => 1024, _ => 10240 });
        if (p is ["storage", "bucket", var cls, "cost", _, "month"]) yield return ("gcp/bucket/" + (cls == "archiv" ? "archive" : cls), 0);
    }
}
