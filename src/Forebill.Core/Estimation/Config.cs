using System.Text.RegularExpressions;
using Forebill.Hcl;
using Forebill.Loading;

namespace Forebill.Estimation;

public sealed record PriceRule(string Pattern, decimal? Amount, decimal? PercentOff);
/// <summary>Which resources a rule is for. Empty means all.</summary>
public sealed record RuleScope(bool OnlyNew, bool? Production);
/// <summary>A deny rule objects when the value matches. An allow rule objects when it does not.</summary>
public sealed record DenyRule(string Name, string Type, string Attribute, Regex Matches, string? Message, bool Block, bool Allow, RuleScope For);
public sealed record Budget(string? Name, decimal? Monthly, decimal? Increase, decimal? IncreasePercent, bool UseHigh, bool Block, string? Match, string? Module, string? Tag);
/// <summary>The level of one of the built-in checks.</summary>
public sealed record CheckRule(string Id, bool? Block, string? Message, RuleScope For);
/// <summary>An exception with a reason, and usually an end date, so it does not live forever.</summary>
public sealed record Exemption(string Match, string? Rule, string Reason, DateOnly? Until);
public sealed record Schedule(string Match, decimal HoursPerWeek);
public sealed record NodeType(string? Type, decimal? Cpu, decimal? Memory);

/// <summary>forebill.hcl: known usage, your own prices, budgets and rules. It lives in the repository next to the code.</summary>
public sealed class Config
{
    public const string FileName = "forebill.hcl";
    public Dictionary<string, Dictionary<string, object?>> Usage { get; } = [];
    public List<PriceRule> Prices { get; } = [];
    public List<DenyRule> Deny { get; } = [];
    public List<Budget> Budgets { get; } = [];
    public List<CheckRule> Checks { get; } = [];
    public List<Exemption> Exemptions { get; } = [];
    public List<Schedule> Schedules { get; } = [];
    public Dictionary<string, decimal> Discounts { get; } = [];
    public Dictionary<string, Regex> TagValues { get; } = [];
    public List<string> TagTypes { get; } = [];
    public RuleScope TagScope { get; set; } = new(false, null);
    public NodeType? Node { get; set; }
    public string Currency { get; set; } = "USD";
    public decimal? Rate { get; set; }
    public Regex? Production { get; set; }
    /// <summary>The date used for support deadlines and exceptions. Tests and the price calendar set another one.</summary>
    public DateOnly Today { get; set; } = DateOnly.FromDateTime(DateTime.Today);
    /// <summary>Read every migration, not only the newest. Used when two versions of a project are compared.</summary>
    public bool WholeHistory { get; set; }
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
            RuleScope For() => new(v.GetValueOrDefault("only_new") is true, v.GetValueOrDefault("only") switch { null => null, "production" => true, "other" => false, _ => throw Bad("only must be \"production\" or \"other\"") });
            Regex Rx(object? x, string k) { try { return new(x as string ?? throw Bad($"{k} must be text"), RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200)); } catch (RegexParseException e) { throw Bad($"{k} is not a valid pattern: {e.Message}"); } }
            string Label() => b.Labels.Count == 1 ? b.Labels[0] : throw Bad($"{b.Type} needs one name in quotes");
            try
            {
                switch (b.Type)
                {
                    case "usage":
                        foreach (var (k, x) in v) if (k != "os" && !UsageDefaults.Keys.Contains(k)) throw Bad($"there is no usage key {k}. Known keys: {string.Join(", ", UsageDefaults.Keys)}"); else if (k != "os" && Read(x) is null) throw Bad($"{k} must be a number, [low, high] or [low, expected, high]");
                        c.Usage[Label()] = v; break;
                    case "price":
                        Only("amount", "percent_off");
                        if (N("amount") is null == N("percent_off") is null) throw Bad("price needs either amount or percent_off");
                        if (N("amount") < 0 || N("percent_off") is < 0 or > 100) throw Bad("price is out of range");
                        c.Prices.Add(new(Label(), N("amount"), N("percent_off"))); break;
                    case "budget":
                        Only("monthly", "increase", "increase_percent", "compare", "level", "match", "module", "tag");
                        if (v.GetValueOrDefault("tag") is string t && !t.Contains('=')) throw Bad("tag must look like \"Team=payments\"");
                        c.Budgets.Add(new(b.Labels.Count == 1 ? b.Labels[0] : null, N("monthly"), N("increase"), N("increase_percent"), v.GetValueOrDefault("compare") switch { null or "expected" => false, "high" => true, _ => throw Bad("compare must be \"expected\" or \"high\"") }, IsBlock(v), v.GetValueOrDefault("match") as string, v.GetValueOrDefault("module") as string, v.GetValueOrDefault("tag") as string)); break;
                    case "tags":
                        Only("required", "level", "values", "types", "only_new", "only");
                        if (v.GetValueOrDefault("required") is List<object?> tags) c.RequiredTags.AddRange(tags.Select(Evaluator.Text));
                        if (v.GetValueOrDefault("types") is List<object?> types) c.TagTypes.AddRange(types.Select(Evaluator.Text));
                        if (v.GetValueOrDefault("values") is Dictionary<string, object?> values) foreach (var (k, x) in values) c.TagValues[k] = Rx(x is List<object?> l ? "^(" + string.Join("|", l.Select(i => Regex.Escape(Evaluator.Text(i)))) + ")$" : x, k);
                        if (c.RequiredTags.Count + c.TagValues.Count == 0) throw Bad("tags needs required = [...] or values = {...}");
                        c.TagsBlock = IsBlock(v); c.TagScope = For(); break;
                    case "deny" or "allow":
                        Only("type", "attribute", "matches", "message", "level", "only_new", "only");
                        if (v.GetValueOrDefault("type") is not string type || v.GetValueOrDefault("attribute") is not string attr || v.GetValueOrDefault("matches") is null) throw Bad($"{b.Type} needs type, attribute and matches");
                        c.Deny.Add(new(Label(), type, attr, Rx(v["matches"], "matches"), v.GetValueOrDefault("message") as string, IsBlock(v), b.Type == "allow", For())); break;
                    case "check":
                        Only("level", "message", "only_new", "only");
                        if (Label() != "*" && !Fixes.Catalog.ContainsKey(Label()) && !Fixes.Improvements.ContainsKey(Label())) throw Bad($"there is no check {Label()}. See: forebill checks");
                        c.Checks.Add(new(Label(), v.GetValueOrDefault("level") is "off" ? null : IsBlock(v), v.GetValueOrDefault("message") as string, For())); break;
                    case "ignore":
                        Only("rule", "reason", "until");
                        if (v.GetValueOrDefault("reason") is not string { Length: > 0 } reason) throw Bad("ignore needs a reason");
                        DateOnly? until = null;
                        if (v.GetValueOrDefault("until") is { } u) until = DateOnly.TryParseExact(u as string, "yyyy-MM-dd", out var day) ? day : throw Bad("until must be a date such as \"2027-03-31\"");
                        c.Exemptions.Add(new(Label(), v.GetValueOrDefault("rule") as string, reason, until)); break;
                    case "schedule":
                        Only("hours_per_week");
                        if (N("hours_per_week") is not (>= 0 and <= 168)) throw Bad("schedule needs hours_per_week, from 0 to 168");
                        c.Schedules.Add(new(Label(), N("hours_per_week")!.Value)); break;
                    case "discount":
                        Only("percent_off");
                        if (Label() is not ("aws" or "azure" or "google") || N("percent_off") is not (>= 0 and <= 100)) throw Bad("discount needs a name (aws, azure or google) and percent_off from 0 to 100");
                        c.Discounts[Label()] = N("percent_off")!.Value; break;
                    case "kubernetes":
                        Only("node_type", "cpu", "memory_gb");
                        c.Node = new(v.GetValueOrDefault("node_type") as string, N("cpu"), N("memory_gb")); break;
                    default: throw Bad($"unknown block {b.Type}. Known blocks: usage, price, discount, budget, tags, deny, allow, check, ignore, schedule, kubernetes");
                }
            }
            catch (FormatException e) { throw Bad(e.Message); }
        }
        foreach (var a in body.Attributes.Values)
        {
            var x = Evaluator.Eval(a.Value, new Scope(), Frame.Empty);
            if (a.Name == "allowed_regions" && x is List<object?> l) c.Regions.AddRange(l.Select(Evaluator.Text));
            else if (a.Name == "default_region" && x is string r) c.DefaultRegion = r;
            else if (a.Name == "currency" && x is string cur && cur.Length == 3) c.Currency = cur.ToUpperInvariant();
            else if (a.Name == "currency_rate" && Evaluator.Num(x) is > 0 and { } rate) c.Rate = rate;
            else if (a.Name == "production" && x is string prod) { try { c.Production = new(prod, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200)); } catch (RegexParseException e) { throw new HclException($"production is not a valid pattern: {e.Message}", file, a.Span.Line); } }
            else throw new HclException($"unknown setting {a.Name}, or a value of the wrong kind. Known settings: allowed_regions, default_region, currency, currency_rate, production", file, a.Span.Line);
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

    public decimal? CreditFor(string region) => Discounts.TryGetValue(Pricing.Clouds.Of(region) switch { Pricing.Cloud.Aws => "aws", Pricing.Cloud.Azure => "azure", _ => "google" }, out var d) ? d : null;

    /// <summary>A name with * for any text: "module.shop.*" or "aws_instance.web".</summary>
    public static bool Matches(string pattern, string name) => pattern == name || pattern.Contains('*') && Regex.IsMatch(name, "^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
    public static bool Matches(string pattern, Resource r) => Matches(pattern, r.Address) || Matches(pattern, r.Declaration) || pattern == r.Type;

    public decimal? ScheduleOf(Resource r) => Evaluator.Num(r.Get("_schedule")) ?? Schedules.LastOrDefault(s => Matches(s.Match, r))?.HoursPerWeek;

    static readonly HashSet<string> TestWords = ["dev", "development", "test", "testing", "qa", "staging", "stage", "sandbox", "nonprod", "preview", "demo"];
    /// <summary>By name or tags. The production setting decides when it is given.</summary>
    public bool IsProduction(Resource r)
    {
        var words = new List<string> { r.Address };
        foreach (var k in new[] { "Environment", "environment", "Env", "env", "Stage", "stage" }) if (r.Get("tags." + k) is string s) words.Add(s);
        if (r.Get("name") is string n) words.Add(n);
        if (Production is not null) return words.Any(Production.IsMatch);
        return !words.Any(w => w.ToLowerInvariant().Split('.', '_', '-', '/', '"', '[', ']', ' ').Any(TestWords.Contains));
    }

    public PriceRule? PriceFor(string key) => Prices.LastOrDefault(p => p.Pattern.EndsWith('*') ? key.StartsWith(p.Pattern[..^1], StringComparison.Ordinal) : key == p.Pattern);
}
