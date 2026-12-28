using System.Text;
using System.Text.Json;
using Forebill.Hcl;
using YamlDotNet.RepresentationModel;

namespace Forebill.Loading;

/// <summary>YAML and JSON as dictionaries, lists, strings, numbers and booleans, the same shapes the HCL evaluator uses.</summary>
public static class Tree
{
    public static object? Json(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => e.EnumerateObject().GroupBy(p => p.Name).ToDictionary(g => g.Key, g => Json(g.Last().Value)),
        JsonValueKind.Array => e.EnumerateArray().Select(Json).ToList(),
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Number => e.TryGetDecimal(out var d) ? d : null,
        JsonValueKind.True => true, JsonValueKind.False => false, _ => null,
    };
    public static object? Json(string text) { using var d = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 256, CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }); return Json(d.RootElement); }

    /// <summary>Every document of a YAML file. Tags such as !Ref become {"Ref": ...}, the long form of CloudFormation.</summary>
    public static List<object?> Yaml(string text)
    {
        var y = new YamlStream(); y.Load(new StringReader(text));
        int nodes = 0;
        return [.. y.Documents.Select(d => Node(d.RootNode, 0, ref nodes))];
    }

    static object? Node(YamlNode n, int depth, ref int nodes)
    {
        // Aliases can make a small file expand without end.
        if (depth > 100 || ++nodes > 500_000) throw new InvalidDataException("the YAML file is nested too deep or is too large");
        object? v;
        switch (n)
        {
            case YamlMappingNode m:
                var d = new Dictionary<string, object?>();
                foreach (var (k, x) in m.Children) d[(k as YamlScalarNode)?.Value ?? k.ToString()] = Node(x, depth + 1, ref nodes);
                v = d; break;
            case YamlSequenceNode s:
                var l = new List<object?>(); foreach (var x in s.Children) l.Add(Node(x, depth + 1, ref nodes));
                v = l; break;
            case YamlScalarNode c:
                bool quoted = c.Style is not (YamlDotNet.Core.ScalarStyle.Plain or YamlDotNet.Core.ScalarStyle.Any);
                v = quoted ? c.Value : c.Value switch { null or "" or "~" or "null" => null, "true" or "True" => true, "false" or "False" => false, var t => Evaluator.Num(t) is { } num && !(t.Length > 1 && t[0] == '0' && t[1] != '.') && !t.StartsWith('+') ? num : t };
                break;
            default: v = null; break;
        }
        if (n.Tag.IsEmpty || !n.Tag.Value.StartsWith('!') || n.Tag.Value.Length < 2) return v;
        string tag = n.Tag.Value[1..];
        if (tag == "GetAtt" && v is string path) v = path.Split('.', 2).Cast<object?>().ToList();
        return new Dictionary<string, object?> { [tag is "Ref" or "Condition" ? tag : "Fn::" + tag] = v };
    }

    /// <summary>InstanceType and instanceType both become instance_type.</summary>
    public static string Snake(string s)
    {
        var b = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsUpper(s[i]) && i > 0 && (!char.IsUpper(s[i - 1]) || i + 1 < s.Length && char.IsLower(s[i + 1]))) b.Append('_');
            b.Append(char.ToLowerInvariant(s[i]));
        }
        return b.ToString();
    }

    /// <summary>Terraform writes a nested object as a block, which reads as a list with one item.</summary>
    public static object? AsBlocks(object? v, bool top = false) => v switch
    {
        Dictionary<string, object?> d => top ? d.ToDictionary(p => Snake(p.Key), p => IsMap(p.Key) ? p.Value : AsBlocks(p.Value)) : new List<object?> { d.ToDictionary(p => Snake(p.Key), p => IsMap(p.Key) ? p.Value : AsBlocks(p.Value)) },
        List<object?> l => l.Select(x => x is Dictionary<string, object?> d ? AsBlocks(d, true) : AsBlocks(x)).ToList(),
        _ => v,
    };
    static bool IsMap(string key) => key is "tags" or "tagsAll" or "labels";

    public static object? At(object? v, string path)
    {
        foreach (var p in path.Split('.'))
        {
            if (v is Unknown) return v;
            if (v is Dictionary<string, object?> d) v = d.GetValueOrDefault(p);
            else if (v is List<object?> l && int.TryParse(p, out int i)) v = i < l.Count ? l[i] : null;
            else return null;
        }
        return v;
    }

    /// <summary>Writes a value at a path such as "a.0.b", creating what is missing.</summary>
    public static void Put(Dictionary<string, object?> root, string path, object? value)
    {
        if (value is null) return;
        object at = root; var p = path.Split('.');
        for (int i = 0; i < p.Length; i++)
        {
            bool last = i == p.Length - 1, listNext = !last && int.TryParse(p[i + 1], out _);
            object? next = last ? value : listNext ? new List<object?>() : new Dictionary<string, object?>();
            if (at is Dictionary<string, object?> d) { if (last || d.GetValueOrDefault(p[i]) is null) d[p[i]] = next; at = d[p[i]]!; }
            else if (at is List<object?> l) { int n = int.Parse(p[i]); while (l.Count <= n) l.Add(null); if (last || l[n] is null) l[n] = next; at = l[n]!; }
        }
    }
}
