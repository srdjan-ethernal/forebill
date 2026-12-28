using System.Text.Json;

namespace Forebill.Pricing;

/// <summary>Exchange rates of the European Central Bank, as units of a currency for one US dollar.</summary>
public static class Rates
{
    static readonly Lazy<(string Date, Dictionary<string, decimal> All)> Shipped = new(() =>
    {
        string mine = Path.Combine(PriceBook.UserFolder, "rates.json");
        using var s = !OperatingSystem.IsBrowser() && File.Exists(mine) ? File.OpenRead(mine) : typeof(Rates).Assembly.GetManifestResourceStream(typeof(Rates).Assembly.GetManifestResourceNames().First(n => n.EndsWith("rates.json")))!;
        using var d = JsonDocument.Parse(s);
        return (d.RootElement.GetProperty("date").GetString()!, d.RootElement.GetProperty("rates").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetDecimal()));
    });
    public static string Date => Shipped.Value.Date;
    public static IEnumerable<string> Names => Shipped.Value.All.Keys;
    public static decimal? Of(string currency) => currency == "USD" ? 1 : Shipped.Value.All.TryGetValue(currency, out var r) ? r : null;

    public static async Task<string> DownloadAsync(HttpClient http)
    {
        var x = System.Xml.Linq.XDocument.Parse(await http.GetStringAsync("https://www.ecb.europa.eu/stats/eurofxref/eurofxref-daily.xml"));
        var cubes = x.Descendants().Where(e => e.Name.LocalName == "Cube").ToList();
        var eur = cubes.Where(e => e.Attribute("currency") is not null).ToDictionary(e => e.Attribute("currency")!.Value, e => decimal.Parse(e.Attribute("rate")!.Value, System.Globalization.CultureInfo.InvariantCulture));
        decimal usd = eur["USD"]; eur["EUR"] = 1; eur.Remove("USD");
        return JsonSerializer.Serialize(new { date = cubes.First(e => e.Attribute("time") is not null).Attribute("time")!.Value, source = "European Central Bank", rates = eur.ToDictionary(p => p.Key, p => Math.Round(p.Value / usd, 6)) });
    }
}
