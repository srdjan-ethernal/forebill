using Forebill.Hcl;

namespace Forebill.Loading;

/// <summary>One resource instance, in the same shape whether it came from .tf files or a plan.</summary>
public sealed class Resource
{
    public required string Address { get; init; }
    public required string Type { get; init; }
    public required string Region { get; init; }
    public required Dictionary<string, object?> Values { get; init; }
    /// <summary>Where each attribute is written, by path such as "root_block_device.0.volume_type". Empty for plans.</summary>
    public Dictionary<string, Attr> Source { get; init; } = [];
    /// <summary>Position right after the opening brace of each block, by path. "" is the resource itself.</summary>
    public Dictionary<string, (Span Span, int Inside)> Openings { get; init; } = [];
    public Span? Declared { get; init; }

    /// <summary>The address without instance keys: aws_instance.web[0] and [1] share one declaration.</summary>
    public string Declaration => StripKeys(Address);

    public static string StripKeys(string address)
    {
        var sb = new System.Text.StringBuilder(); bool quoted = false; int depth = 0;
        foreach (char c in address)
        {
            if (c == '"') quoted = !quoted;
            if (!quoted && c == '[') { depth++; continue; }
            if (!quoted && c == ']') { depth--; continue; }
            if (depth == 0) sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>Reads "a.0.b" style paths. A missing part gives null; an unknown part gives Unknown.</summary>
    public object? Get(string path)
    {
        object? v = Values;
        foreach (var part in path.Split('.'))
        {
            if (v is Unknown) return v;
            if (v is Dictionary<string, object?> d) v = d.GetValueOrDefault(part);
            else if (v is List<object?> l && int.TryParse(part, out int i)) v = i < l.Count ? l[i] : null;
            else return null;
        }
        return v;
    }

    /// <summary>A copy with some values replaced, so a fix can be priced before it is written.</summary>
    public Resource With(IEnumerable<(string Path, object? Value)> changes)
    {
        var copy = (Dictionary<string, object?>)Clone(Values)!;
        foreach (var (path, value) in changes)
        {
            object cur = copy; var parts = path.Split('.');
            for (int i = 0; i < parts.Length - 1; i++)
                cur = cur is Dictionary<string, object?> d ? d[parts[i]]! : ((List<object?>)cur)[int.Parse(parts[i])]!;
            ((Dictionary<string, object?>)cur)[parts[^1]] = value;
        }
        return new Resource { Address = Address, Type = Type, Region = Region, Values = copy, Source = Source, Openings = Openings, Declared = Declared };
    }

    static object? Clone(object? v) => v switch
    {
        Dictionary<string, object?> d => d.ToDictionary(p => p.Key, p => Clone(p.Value)),
        List<object?> l => l.Select(Clone).ToList(),
        _ => v,
    };
}

public enum Severity { Info, Warning, Error }
public sealed record Diagnostic(Severity Severity, string Message, string? File = null, int? Line = null);

public sealed class Project
{
    public List<Resource> Resources { get; } = [];
    public List<Diagnostic> Diagnostics { get; } = [];
    public HashSet<string> DefaultTags { get; } = [];
    /// <summary>Resources as they are deployed now. Only a plan knows this.</summary>
    public Project? Before { get; set; }
    public Resource? Linked(object? value) => value is Unknown { Ref: { } r } ? Resources.FirstOrDefault(x => x.Address == r || x.Declaration == r) : null;
}
