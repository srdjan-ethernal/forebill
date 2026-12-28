using System.Text.RegularExpressions;
using Forebill.Hcl;
using Forebill.Loading;

namespace Forebill.Estimation;

public sealed record PriceRule(string Pattern, decimal? Amount, decimal? PercentOff);
public sealed record DenyRule(string Name, string Type, string Attribute, Regex Matches, string? Message, bool Block);
public sealed record Budget(decimal? Monthly, decimal? Increase, decimal? IncreasePercent, bool UseHigh, bool Block);

/// <summary>forebill.hcl: known usage, your own prices, budgets and rules. It lives in the repository next to the code.</summary>
public sealed class Config
{
    public const string FileName = "forebill.hcl";
    public Dictionary<string, Dictionary<string, object?>> Usage { get; } = [];
    public List<PriceRule> Prices { get; } = [];
    public List<DenyRule> Deny { get; } = [];
    public Budget? Budget { get; set; }
    public List<string> RequiredTags { get; } = [];
    public bool TagsBlock { get; set; } = true;
    public List<string> Regions { get; } = [];
    public string? DefaultRegion { get; set; }

    static bool IsBlock(Dictionary<string, object?> v) => v.GetValueOrDefault("level") switch { null or "block" => true, "warn" => false, var x => throw new FormatException($"level must be \"block\" or \"warn\", not {Evaluator.Text(x)}") };

    public static Config Parse(string text, string file = FileName)
    {
        var c = new Config();
        var body = Parser.Parse(text, file);
        foreach (var b in body.Blocks)
        {
            var v = b.Body.Attributes.Values.ToDictionary(a => a.Name, a => Evaluator.Eval(a.Value, new Scope(), Frame.Empty));
            HclException Bad(string m) => new(m, file, b.Span.Line);
            decimal? N(string k) => v.TryGetValue(k, out var x) ? Evaluator.Num(x) ?? throw Bad($"{k} must be a number") : null;
            void Only(params string[] names) { foreach (var k in v.Keys) if (!names.Contains(k)) throw Bad($"{b.Type} does not have a setting {k}. Known settings: {string.Join(", ", names)}"); }
            string Label() => b.Labels.Count == 1 ? b.Labels[0] : throw Bad($"{b.Type} needs one name in quotes");
            try
            {
                switch (b.Type)
                {
                    case "usage":
                        foreach (var (k, x) in v) if (k != "os" && Read(x) is null) throw Bad($"{k} must be a number, [low, high] or [low, expected, high]");
                        c.Usage[Label()] = v; break;
                    case "price":
                        Only("amount", "percent_off");
                        if (N("amount") is null == N("percent_off") is null) throw Bad("price needs either amount or percent_off");
                        if (N("amount") < 0 || N("percent_off") is < 0 or > 100) throw Bad("price is out of range");
                        c.Prices.Add(new(Label(), N("amount"), N("percent_off"))); break;
                    case "budget":
                        Only("monthly", "increase", "increase_percent", "compare", "level");
                        c.Budget = new(N("monthly"), N("increase"), N("increase_percent"), v.GetValueOrDefault("compare") switch { null or "expected" => false, "high" => true, _ => throw Bad("compare must be \"expected\" or \"high\"") }, IsBlock(v)); break;
                    case "tags":
                        Only("required", "level");
                        if (v.GetValueOrDefault("required") is not List<object?> tags) throw Bad("tags needs required = [...]");
                        c.RequiredTags.AddRange(tags.Select(Evaluator.Text)); c.TagsBlock = IsBlock(v); break;
                    case "deny":
                        Only("type", "attribute", "matches", "message", "level");
                        if (v.GetValueOrDefault("type") is not string type || v.GetValueOrDefault("attribute") is not string attr || v.GetValueOrDefault("matches") is not string rx) throw Bad("deny needs type, attribute and matches");
                        c.Deny.Add(new(Label(), type, attr, new Regex(rx, RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200)), v.GetValueOrDefault("message") as string, IsBlock(v))); break;
                    default: throw Bad($"unknown block {b.Type}. Known blocks: usage, price, budget, tags, deny");
                }
            }
            catch (FormatException e) { throw Bad(e.Message); }
            catch (RegexParseException e) { throw Bad($"matches is not a valid pattern: {e.Message}"); }
        }
        foreach (var a in body.Attributes.Values)
        {
            var x = Evaluator.Eval(a.Value, new Scope(), Frame.Empty);
            if (a.Name == "allowed_regions" && x is List<object?> l) c.Regions.AddRange(l.Select(Evaluator.Text));
            else if (a.Name == "default_region" && x is string r) c.DefaultRegion = r;
            else throw new HclException($"unknown setting {a.Name}. Known settings: allowed_regions, default_region", file, a.Span.Line);
        }
        return c;
    }

    static Quantity? Read(object? x)
    {
        if (Evaluator.Num(x) is { } one) return one >= 0 ? one : null;
        if (x is not List<object?> { Count: 2 or 3 } l) return null;
        var n = l.Select(Evaluator.Num).ToList();
        if (n.Any(v => v is null or < 0)) return null;
        var q = l.Count == 3 ? new Quantity(n[0]!.Value, n[1]!.Value, n[2]!.Value) : new Quantity(n[0]!.Value, (n[0]!.Value + n[1]!.Value) / 2, n[1]!.Value);
        return q.Low <= q.Expected && q.Expected <= q.High ? q : null;
    }

    /// <summary>The most specific entry wins: the exact address, then the declaration, then the resource type.</summary>
    public Quantity? UsageOf(Resource r, string key)
    {
        foreach (var name in new[] { r.Address, r.Declaration, r.Type })
            if (Usage.TryGetValue(name, out var v) && v.TryGetValue(key, out var x)) return Read(x);
        return null;
    }
    public string? TextOf(Resource r, string key)
    {
        foreach (var name in new[] { r.Address, r.Declaration, r.Type })
            if (Usage.TryGetValue(name, out var v) && v.GetValueOrDefault(key) is string s) return s;
        return null;
    }

    public PriceRule? PriceFor(string key) => Prices.LastOrDefault(p => p.Pattern.EndsWith('*') ? key.StartsWith(p.Pattern[..^1], StringComparison.Ordinal) : key == p.Pattern);
}
