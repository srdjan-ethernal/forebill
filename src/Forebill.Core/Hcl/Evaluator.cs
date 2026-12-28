using System.Globalization;
using System.Text;

namespace Forebill.Hcl;

/// <summary>What names mean inside one module.</summary>
public sealed class Scope
{
    public string ModulePath { get; init; } = "";
    /// <summary>The AWS region, for data sources that only repeat it.</summary>
    public string Region { get; set; } = "";
    public Dictionary<string, object?> Variables { get; } = [];
    public Dictionary<string, Expr> Locals { get; } = [];
    public Dictionary<string, Block> Resources { get; } = [];
    public Dictionary<string, Expr> Outputs { get; } = [];
    public Dictionary<string, Scope> Modules { get; } = [];
    internal Dictionary<string, object?> LocalCache { get; } = [];
    internal HashSet<string> Busy { get; } = [];
}

/// <summary>Names that exist only for one resource instance or one loop pass.</summary>
public sealed record Frame(Frame? Parent, Dictionary<string, object?> Names)
{
    public static readonly Frame Empty = new(null, []);
    public bool TryGet(string name, out object? value)
    {
        for (var f = this; f is not null; f = f.Parent) if (f.Names.TryGetValue(name, out value)) return true;
        value = null; return false;
    }
    public Frame With(params (string, object?)[] names) => new(this, names.ToDictionary(n => n.Item1, n => n.Item2));
}

/// <summary>Evaluates expressions. Anything that needs the cloud becomes Unknown, never a guess.</summary>
public static class Evaluator
{
    [ThreadStatic] static int _depth;

    public static object? Eval(Expr e, Scope s, Frame f)
    {
        if (_depth > 200) return new Unknown("the expression refers to itself or is too deep");
        _depth++;
        try { return EvalCore(e, s, f); }
        catch (OverflowException) { return new Unknown("a number is out of range"); }
        finally { _depth--; }
    }

    static object? EvalCore(Expr e, Scope s, Frame f)
    {
        switch (e)
        {
            case Literal l: return l.Value;
            case Template t:
            {
                var sb = new StringBuilder();
                Unknown? unknown = null;
                foreach (var p in t.Parts) { var v = Eval(p, s, f); if (v is Unknown u) unknown ??= u; else sb.Append(Text(v)); }
                return (object?)unknown ?? sb.ToString();
            }
            case Traversal t: return EvalTraversal(t, s, f);
            case Access a: return Walk(Eval(a.Target, s, f), a.Steps, 0, s, f);
            case ListExpr l: return l.Items.Select(i => Eval(i, s, f)).ToList();
            case ObjectExpr o:
            {
                var d = new Dictionary<string, object?>();
                foreach (var (k, v) in o.Items) { var key = Eval(k, s, f); if (key is Unknown u) return u; d[Text(key)] = Eval(v, s, f); }
                return d;
            }
            case Conditional c:
            {
                var test = Eval(c.Test, s, f);
                return test is Unknown ? test : Eval(Truth(test) ? c.Yes : c.No, s, f);
            }
            case Unary u:
            {
                var v = Eval(u.Operand, s, f);
                if (v is Unknown) return v;
                return u.Op == '!' ? !Truth(v) : Num(v) is { } n ? -n : new Unknown("not a number");
            }
            case Binary b: return EvalBinary(b, s, f);
            case ForExpr x: return EvalFor(x, s, f);
            case Call c: return Functions.Invoke(c, s, f);
        }
        return new Unknown("expression is not supported");
    }

    static object? EvalBinary(Binary b, Scope s, Frame f)
    {
        var l = Eval(b.Left, s, f);
        if (b.Op == "&&" && l is false) return false;
        if (b.Op == "||" && l is true) return true;
        var r = Eval(b.Right, s, f);
        if (b.Op == "&&" && r is false) return false;
        if (b.Op == "||" && r is true) return true;
        if (l is Unknown) return l;
        if (r is Unknown) return r;
        if (b.Op is "&&") return Truth(l) && Truth(r);
        if (b.Op is "||") return Truth(l) || Truth(r);
        if (b.Op is "==") return Same(l, r);
        if (b.Op is "!=") return !Same(l, r);
        if (Num(l) is not { } x || Num(r) is not { } y) return new Unknown($"'{b.Op}' needs numbers");
        if (b.Op is "/" or "%" && y == 0) return new Unknown("division by zero");
        return b.Op switch { "+" => x + y, "-" => x - y, "*" => x * y, "/" => x / y, "%" => x % y, "<" => x < y, ">" => x > y, "<=" => x <= y, _ => (object)(x >= y) };
    }

    static object? EvalFor(ForExpr x, Scope s, Frame f)
    {
        var src = Eval(x.Source, s, f);
        if (src is Unknown) return src;
        var list = new List<object?>(); var map = new Dictionary<string, object?>();
        foreach (var (k, v) in Pairs(src))
        {
            var inner = x.KeyVar is null ? f.With((x.ValueVar, v)) : f.With((x.KeyVar, k), (x.ValueVar, v));
            if (x.Condition is not null) { var c = Eval(x.Condition, s, inner); if (c is Unknown) return c; if (!Truth(c)) continue; }
            var value = Eval(x.Value, s, inner);
            if (!x.IsObject) { list.Add(value); continue; }
            var key = Eval(x.Key!, s, inner); if (key is Unknown) return key;
            if (!x.Grouped) map[Text(key)] = value;
            else if (map.TryGetValue(Text(key), out var g)) ((List<object?>)g!).Add(value);
            else map[Text(key)] = new List<object?> { value };
        }
        return x.IsObject ? map : list;
    }

    static object? EvalTraversal(Traversal t, Scope s, Frame f)
    {
        if (f.TryGet(t.Root, out var local)) return Walk(local, t.Steps, 0, s, f);
        string? first = t.Steps.Count > 0 ? t.Steps[0].Name : null;
        switch (t.Root)
        {
            case "var" when first is not null:
                return s.Variables.TryGetValue(first, out var v) ? Walk(v, t.Steps, 1, s, f) : new Unknown($"variable {first} is not declared");
            case "local" when first is not null:
                if (s.LocalCache.TryGetValue(first, out var cached)) return Walk(cached, t.Steps, 1, s, f);
                if (!s.Locals.TryGetValue(first, out var expr)) return new Unknown($"local {first} is not declared");
                if (!s.Busy.Add(first)) return new Unknown($"local {first} refers to itself");
                var value = Eval(expr, s, Frame.Empty);
                s.Busy.Remove(first); s.LocalCache[first] = value;
                return Walk(value, t.Steps, 1, s, f);
            case "module" when first is not null:
            {
                int i = 1; while (i < t.Steps.Count && t.Steps[i].Name is null) i++;
                if (i < t.Steps.Count && s.Modules.TryGetValue(first, out var child) && child.Outputs.TryGetValue(t.Steps[i].Name!, out var output))
                    return Walk(Eval(output, child, Frame.Empty), t.Steps, i + 1, s, f);
                return new Unknown($"module.{first} is known only after apply");
            }
            // Zones are named after the region, so a module that counts them can be read without the cloud.
            case "data" when first == "aws_availability_zones" && s.Region != "" && t.Steps.Count > 2: return Walk(new Dictionary<string, object?> { ["names"] = new List<object?> { s.Region + "a", s.Region + "b", s.Region + "c" } }, t.Steps, 2, s, f);
            case "data" when first == "aws_region" && s.Region != "" && t.Steps.Count > 2: return Walk(new Dictionary<string, object?> { ["name"] = s.Region, ["id"] = s.Region, ["region"] = s.Region }, t.Steps, 2, s, f);
            case "data" when first == "aws_partition" && t.Steps.Count > 2: return Walk(new Dictionary<string, object?> { ["partition"] = "aws", ["dns_suffix"] = "amazonaws.com", ["id"] = "aws" }, t.Steps, 2, s, f);
            case "data": return new Unknown($"data.{first} is read from the cloud");
            case "terraform": return "default";
            case "path": return ".";
            case "each" or "count" or "self": return new Unknown($"{t.Root} is not known here");
        }
        if (first is not null && s.Resources.TryGetValue(t.Root + "." + first, out var res))
        {
            string address = s.ModulePath + t.Root + "." + first;
            int i = 1; bool splat = false;
            while (i < t.Steps.Count && t.Steps[i].Name is null) { splat |= t.Steps[i].Splat; i++; }
            if (!splat && i < t.Steps.Count && res.Body.Attributes.TryGetValue(t.Steps[i].Name!, out var attr))
            {
                var got = Eval(attr.Value, s, Frame.Empty);
                if (got is not Unknown) return Walk(got, t.Steps, i + 1, s, f);
            }
            return new Unknown($"{address} is known only after apply", address);
        }
        return new Unknown($"{t.Root}{(first is null ? "" : "." + first)} is not declared");
    }

    static object? Walk(object? v, List<Step> steps, int from, Scope s, Frame f)
    {
        for (int i = from; i < steps.Count; i++)
        {
            if (v is Unknown) return v;
            var st = steps[i];
            if (st.Splat)
            {
                var items = v is List<object?> l ? l : v is null ? [] : [v];
                if (!st.NamesOnly) return items.Select(x => Walk(x, steps, i + 1, s, f)).ToList();
                int end = i + 1; while (end < steps.Count && steps[end].Name is not null) end++;
                var names = steps.GetRange(i + 1, end - i - 1);
                v = items.Select(x => Walk(x, names, 0, s, f)).ToList(); i = end - 1;
                continue;
            }
            object? key = st.Name ?? Eval(st.Index!, s, f);
            if (key is Unknown) return key;
            if (v is List<object?> list && Num(key) is { } n) v = n >= 0 && n < list.Count ? list[(int)n] : new Unknown("list index is out of range");
            else if (v is Dictionary<string, object?> d) v = d.TryGetValue(Text(key), out var x) ? x : new Unknown($"key {Text(key)} does not exist");
            else return new Unknown($"{Text(key)} does not exist");
        }
        return v;
    }

    public static IEnumerable<(object? Key, object? Value)> Pairs(object? v) => v switch
    {
        List<object?> l => l.Select((x, i) => ((object?)(decimal)i, x)),
        Dictionary<string, object?> d => d.Select(p => ((object?)p.Key, p.Value)),
        _ => [],
    };

    public static bool Truth(object? v) => v is true || v is string s && s == "true";
    public static decimal? Num(object? v) => v switch
    {
        decimal d => d,
        string s when decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => d,
        _ => null,
    };
    public static string Text(object? v) => v switch
    {
        null => "", bool b => b ? "true" : "false", decimal d => d.ToString("0.############", CultureInfo.InvariantCulture), string s => s, _ => "(complex value)",
    };
    public static bool Same(object? a, object? b)
    {
        if (a is List<object?> x && b is List<object?> y) return x.Count == y.Count && x.Zip(y).All(p => Same(p.First, p.Second));
        if (a is Dictionary<string, object?> m && b is Dictionary<string, object?> n) return m.Count == n.Count && m.All(p => n.TryGetValue(p.Key, out var o) && Same(p.Value, o));
        if (a is null || b is null) return a is null && b is null;
        if (a is List<object?> or Dictionary<string, object?> || b is List<object?> or Dictionary<string, object?>) return false;
        return Text(a) == Text(b);
    }
}
