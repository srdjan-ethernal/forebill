using System.Globalization;
using static Forebill.Hcl.Evaluator;

namespace Forebill.Hcl;

/// <summary>The Terraform functions that commonly decide sizes and counts. The rest return Unknown.</summary>
static class Functions
{
    const int MaxItems = 5000;

    public static object? Invoke(Call c, Scope s, Frame f)
    {
        if (c.Name == "try")
        {
            object? last = new Unknown("try() has no usable value");
            foreach (var x in c.Args) { last = Eval(x, s, f); if (last is not Unknown) return last; }
            return last;
        }
        if (c.Name == "can") return c.Args.Count == 1 && Eval(c.Args[0], s, f) is not Unknown;
        var a = c.Args.Select(x => Eval(x, s, f)).ToList();
        if (c.Expand && a.Count > 0) { if (a[^1] is not List<object?> tail) return a[^1] as Unknown ?? new Unknown("'...' needs a list"); a.RemoveAt(a.Count - 1); a.AddRange(tail); }
        if (c.Name == "coalesce")
        {
            foreach (var x in a) if (x is Unknown || x is not null && !(x is string t && t == "")) return x;
            return new Unknown("coalesce() has no usable value");
        }
        if (c.Name == "length" && a is [List<object?> known]) return (decimal)known.Count;
        if (a.OfType<Unknown>().FirstOrDefault() is { } u) return u;
        try { return Run(c.Name, a) ?? (c.Name is "lookup" or "element" or "one" ? null : new Unknown($"{c.Name}() is not evaluated")); }
        catch (Exception ex) when (ex is InvalidCastException or ArgumentException or InvalidOperationException or FormatException) { return new Unknown($"{c.Name}() has wrong arguments"); }
    }

    static List<object?> L(object? v) => (List<object?>)v!;
    static Dictionary<string, object?> M(object? v) => (Dictionary<string, object?>)v!;
    static decimal N(object? v) => Num(v) ?? throw new ArgumentException("number");
    static List<object?> Distinct(IEnumerable<object?> items) { var r = new List<object?>(); foreach (var x in items) if (!r.Any(y => Same(x, y))) r.Add(x); return r; }

    static object? Run(string name, List<object?> a)
    {
        switch (name)
        {
            case "length": return a[0] switch { Dictionary<string, object?> d => (decimal)d.Count, string s => (decimal)s.Length, _ => null };
            case "concat": return a.SelectMany(L).ToList();
            case "merge": { var r = new Dictionary<string, object?>(); foreach (var d in a) if (d is not null) foreach (var (k, v) in M(d)) r[k] = v; return r; }
            case "lookup": return M(a[0]).TryGetValue(Text(a[1]), out var got) ? got : a.Count > 2 ? a[2] : new Unknown($"key {Text(a[1])} does not exist");
            case "toset": return Distinct(a[0] is List<object?> l0 ? l0 : throw new ArgumentException()).OrderBy(Text, StringComparer.Ordinal).ToList();
            case "tolist": return L(a[0]);
            case "tomap" or "nonsensitive" or "sensitive": return a[0];
            case "tonumber": return N(a[0]);
            case "tostring": return Text(a[0]);
            case "tobool": return Truth(a[0]);
            case "keys": return M(a[0]).Keys.Order(StringComparer.Ordinal).Cast<object?>().ToList();
            case "values": return M(a[0]).OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Value).ToList();
            case "element": { var l = L(a[0]); return l.Count == 0 ? new Unknown("the list is empty") : l[(int)(N(a[1]) % l.Count)]; }
            case "one": { var l = L(a[0]); return l.Count == 0 ? null : l[0]; }
            case "slice": { int from = (int)N(a[1]); return L(a[0]).GetRange(from, (int)N(a[2]) - from); }
            case "range":
            {
                decimal from = a.Count > 1 ? N(a[0]) : 0, to = N(a.Count > 1 ? a[1] : a[0]), step = a.Count > 2 ? N(a[2]) : to < from ? -1 : 1;
                if (step == 0 || Math.Abs((to - from) / step) > MaxItems) return new Unknown("range() is too long");
                var r = new List<object?>(); for (var i = from; step > 0 ? i < to : i > to; i += step) r.Add(i); return r;
            }
            case "max": return a.Max(N);
            case "min": return a.Min(N);
            case "ceil": return Math.Ceiling(N(a[0]));
            case "floor": return Math.Floor(N(a[0]));
            case "abs": return Math.Abs(N(a[0]));
            case "join": return string.Join(Text(a[0]), a.Skip(1).SelectMany(L).Select(Text));
            case "split": return Text(a[1]).Split(Text(a[0])).Cast<object?>().ToList();
            case "lower": return Text(a[0]).ToLowerInvariant();
            case "upper": return Text(a[0]).ToUpperInvariant();
            case "title": return CultureInfo.InvariantCulture.TextInfo.ToTitleCase(Text(a[0]));
            case "trimspace": return Text(a[0]).Trim();
            case "trimprefix": return Text(a[0]).StartsWith(Text(a[1]), StringComparison.Ordinal) ? Text(a[0])[Text(a[1]).Length..] : a[0];
            case "trimsuffix": return Text(a[0]).EndsWith(Text(a[1]), StringComparison.Ordinal) ? Text(a[0])[..^Text(a[1]).Length] : a[0];
            case "replace": return Text(a[1]).StartsWith('/') ? null : Text(a[0]).Replace(Text(a[1]), Text(a[2]), StringComparison.Ordinal);
            case "startswith": return Text(a[0]).StartsWith(Text(a[1]), StringComparison.Ordinal);
            case "endswith": return Text(a[0]).EndsWith(Text(a[1]), StringComparison.Ordinal);
            case "contains": return L(a[0]).Any(x => Same(x, a[1]));
            case "flatten": return Flat(L(a[0])).ToList();
            case "distinct": return Distinct(L(a[0]));
            case "compact": return L(a[0]).Where(x => x is not null && Text(x) != "").ToList();
            case "reverse": return Enumerable.Reverse(L(a[0])).ToList();
            case "sort": return L(a[0]).OrderBy(Text, StringComparer.Ordinal).ToList();
            case "zipmap": return L(a[0]).Zip(L(a[1])).ToDictionary(p => Text(p.First), p => p.Second);
            case "setproduct": return a.Select(L).Aggregate(new List<object?> { new List<object?>() }, (acc, l) =>
                acc.Count * (long)l.Count > MaxItems ? throw new ArgumentException() : acc.SelectMany(p => l.Select(x => (object?)L(p).Append(x).ToList())).ToList());
            case "format":
            {
                string t = Text(a[0]); int i = 1; var sb = new System.Text.StringBuilder();
                for (int p = 0; p < t.Length; p++)
                {
                    if (t[p] != '%') { sb.Append(t[p]); continue; }
                    if (++p >= t.Length) return null;
                    if (t[p] == '%') sb.Append('%');
                    else if (t[p] is 's' or 'd' or 'v' && i < a.Count) sb.Append(Text(a[i++]));
                    else return null;
                }
                return sb.ToString();
            }
        }
        return null;
    }

    static IEnumerable<object?> Flat(List<object?> l) => l.SelectMany(x => x is List<object?> i ? Flat(i) : [x]);
}
