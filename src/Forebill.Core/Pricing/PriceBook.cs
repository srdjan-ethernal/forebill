using System.Collections.Concurrent;
using System.IO.Compression;
using System.Reflection;
using System.Text.Json;

namespace Forebill.Pricing;

/// <summary>One volume tier. From is the usage at which the price starts to apply.</summary>
public readonly record struct Tier(decimal From, decimal Price);

public sealed record Price(string Key, string Sku, Tier[] Tiers)
{
    public decimal First => Tiers[0].Price;

    public decimal Cost(decimal quantity)
    {
        decimal total = 0;
        for (int i = 0; i < Tiers.Length && quantity > Tiers[i].From; i++)
        {
            decimal upper = i + 1 < Tiers.Length ? Math.Min(quantity, Tiers[i + 1].From) : quantity;
            total += (upper - Tiers[i].From) * Tiers[i].Price;
        }
        return total;
    }
}

/// <summary>AWS list prices for one region, built from the public AWS price list files.</summary>
public sealed class PriceBook
{
    static readonly ConcurrentDictionary<string, PriceBook?> Cache = new();
    readonly Dictionary<string, Price> _prices;

    public string Region { get; }
    /// <summary>Publication date of the newest source file.</summary>
    public string Published { get; }
    public int Count => _prices.Count;

    public PriceBook(string region, string published, IEnumerable<Price> prices)
    {
        Region = region; Published = published;
        _prices = prices.ToDictionary(p => p.Key, StringComparer.Ordinal);
    }

    public Price? Find(string key) => _prices.GetValueOrDefault(key);
    public IEnumerable<Price> All => _prices.Values;

    /// <summary>User books in ~/.forebill/books win over the ones shipped with the program.</summary>
    public static PriceBook? ForRegion(string region) => Cache.GetOrAdd(region, r =>
    {
        if (!r.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')) return null;
        if (!OperatingSystem.IsBrowser())
        {
            string own = Path.Combine(UserFolder, r + ".json.gz");
            if (File.Exists(own)) { using var f = File.OpenRead(own); return Read(f); }
        }
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("books." + r + ".json.gz");
        return s is null ? null : Read(s);
    });

    public static string UserFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".forebill", "books");

    public static IReadOnlyList<string> ShippedRegions { get; } = Assembly.GetExecutingAssembly().GetManifestResourceNames()
        .Where(n => n.StartsWith("books.") && n.EndsWith(".json.gz")).Select(n => n["books.".Length..^".json.gz".Length]).Order().ToList();

    public static PriceBook Read(Stream gz)
    {
        using var z = new GZipStream(gz, CompressionMode.Decompress);
        using var doc = JsonDocument.Parse(z);
        var root = doc.RootElement;
        var list = new List<Price>();
        foreach (var p in root.GetProperty("prices").EnumerateObject())
        {
            // [sku, from, price, from, price, ...]
            var a = p.Value; var tiers = new Tier[(a.GetArrayLength() - 1) / 2];
            for (int i = 0; i < tiers.Length; i++) tiers[i] = new(a[1 + 2 * i].GetDecimal(), a[2 + 2 * i].GetDecimal());
            list.Add(new(p.Name, a[0].GetString()!, tiers));
        }
        return new(root.GetProperty("region").GetString()!, root.GetProperty("published").GetString()!, list);
    }

    public void Write(Stream target)
    {
        using var z = new GZipStream(target, CompressionLevel.SmallestSize);
        using var w = new Utf8JsonWriter(z);
        w.WriteStartObject(); w.WriteString("region", Region); w.WriteString("published", Published);
        w.WriteStartObject("prices");
        foreach (var p in _prices.Values.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            w.WriteStartArray(p.Key); w.WriteStringValue(p.Sku);
            foreach (var t in p.Tiers) { w.WriteNumberValue(t.From); w.WriteNumberValue(t.Price); }
            w.WriteEndArray();
        }
        w.WriteEndObject(); w.WriteEndObject();
    }
}
