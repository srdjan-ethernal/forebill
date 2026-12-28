namespace Forebill.Pricing;

public enum Cloud { Aws, Azure, Google }

public static class Clouds
{
    /// <summary>Region names never overlap between the three clouds.</summary>
    public static Cloud Of(string region) => AzureBookBuilder.Regions.Contains(region) ? Cloud.Azure : PriceBookBuilder.Prefixes.ContainsKey(region) ? Cloud.Aws : System.Text.RegularExpressions.Regex.IsMatch(region, @"^[a-z]+-[a-z]+\d+$") ? Cloud.Google : Cloud.Aws;
    public static string Name(this Cloud c) => c switch { Cloud.Aws => "AWS", Cloud.Azure => "Azure", _ => "Google Cloud" };
    public static Task<PriceBook> BuildAsync(HttpClient http, string region, Action<string>? log = null) => Of(region) switch
    {
        Cloud.Azure => AzureBookBuilder.BuildAsync(http, region, log),
        Cloud.Google => GoogleBookBuilder.BuildAsync(http, region, log),
        _ => PriceBookBuilder.BuildAsync(http, region, log),
    };
}
