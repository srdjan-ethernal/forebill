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
    /// <summary>All prices, or the ones that were asked for when the book is read in place.</summary>
    Dictionary<string, Price>? _prices;
    readonly byte[] _text = []; readonly int _start; readonly ConcurrentDictionary<string, Price?> _asked = new(StringComparer.Ordinal);

    public string Region { get; }
    /// <summary>Publication date of the newest source file.</summary>
    public string Published { get; }
    public int Count => Everything.Count;

    public PriceBook(string region, string published, IEnumerable<Price> prices)
    {
        Region = region; Published = published;
        _prices = prices.ToDictionary(p => p.Key, StringComparer.Ordinal);
    }

    PriceBook(string region, string published, byte[] text, int start) { Region = region; Published = published; _text = text; _start = start; }

    Dictionary<string, Price> Everything => _prices ??= Parse(_text).ToDictionary(p => p.Key, StringComparer.Ordinal);
    public Price? Find(string key) => _prices is { } all ? all.GetValueOrDefault(key) : _asked.GetOrAdd(key, Search);
    public IEnumerable<Price> All => Everything.Values;

    /// <summary>A book has thousands of prices and a project needs a few dozen. The keys are in order, so each one is found by halves, without reading the rest.</summary>
    Price? Search(string key)
    {
        int low = _start, high = _text.Length;
        while (low < high)
        {
            // An entry begins with a quote after "],", and the list itself begins with one. This takes the first entry that begins at the middle or later.
            int middle = (low + high) / 2, at = low;
            if (middle > low + 2) { int next = _text.AsSpan(middle - 2).IndexOf("],\""u8); if (next >= 0 && middle + next < high) at = middle + next; }
            if (_text[at] != '"') return null; var r = new Utf8JsonReader(_text.AsSpan(at)); r.Read();
            // A name is followed by a colon, so it is read as a text of its own.
            string name = r.GetString()!; int order = string.CompareOrdinal(name, key), body = at + (int)r.BytesConsumed + 1;
            if (order == 0) { int end = _text.AsSpan(body).IndexOf((byte)']'); using var one = JsonDocument.Parse(_text.AsMemory(body, end + 1)); return One(name, one.RootElement); }
            if (order > 0) { if (at == low) return null; high = middle; }
            else { int end = _text.AsSpan(body).IndexOf("],\""u8); if (end < 0) return null; low = body + end + 2; }
        }
        return null;
    }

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
        using var z = new GZipStream(gz, CompressionMode.Decompress); using var m = new MemoryStream(); z.CopyTo(m); var text = m.ToArray();
        // Write makes this beginning, with the prices last and in order.
        var r = new Utf8JsonReader(text); string region = "", published = "";
        if (Is(ref r, JsonTokenType.StartObject) && Is(ref r, JsonTokenType.PropertyName) && r.ValueTextEquals("region"u8) && Is(ref r, JsonTokenType.String) && (region = r.GetString()!) != ""
            && Is(ref r, JsonTokenType.PropertyName) && r.ValueTextEquals("published"u8) && Is(ref r, JsonTokenType.String) && (published = r.GetString()!) != ""
            && Is(ref r, JsonTokenType.PropertyName) && r.ValueTextEquals("prices"u8) && Is(ref r, JsonTokenType.StartObject)) return new(region, published, text, (int)r.BytesConsumed);
        using var doc = JsonDocument.Parse(text); return new(doc.RootElement.GetProperty("region").GetString()!, doc.RootElement.GetProperty("published").GetString()!, Parse(text));
        static bool Is(ref Utf8JsonReader r, JsonTokenType t) => r.Read() && r.TokenType == t;
    }

    static List<Price> Parse(byte[] text) { using var doc = JsonDocument.Parse(text); return [.. doc.RootElement.GetProperty("prices").EnumerateObject().Select(p => One(p.Name, p.Value))]; }

    /// <summary>[sku, from, price, from, price, ...]</summary>
    static Price One(string key, JsonElement a)
    {
        var tiers = new Tier[(a.GetArrayLength() - 1) / 2];
        for (int i = 0; i < tiers.Length; i++) tiers[i] = new(a[1 + 2 * i].GetDecimal(), a[2 + 2 * i].GetDecimal());
        return new(key, a[0].GetString()!, tiers);
    }

    public void Write(Stream target)
    {
        using var z = new GZipStream(target, CompressionLevel.SmallestSize);
        using var w = new Utf8JsonWriter(z);
        w.WriteStartObject(); w.WriteString("region", Region); w.WriteString("published", Published);
        w.WriteStartObject("prices");
        foreach (var p in Everything.Values.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            w.WriteStartArray(p.Key); w.WriteStringValue(p.Sku);
            foreach (var t in p.Tiers) { w.WriteNumberValue(t.From); w.WriteNumberValue(t.Price); }
            w.WriteEndArray();
        }
        w.WriteEndObject(); w.WriteEndObject();
    }
}
