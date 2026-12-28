using System.Text.Json;
using Forebill.Hcl;

namespace Forebill.Loading;

/// <summary>Reads the output of "terraform show -json plan.out" (or tofu). It also knows what is deployed now.</summary>
public static class PlanLoader
{
    public static bool LooksLikePlan(string text) => text.AsSpan().TrimStart().StartsWith("{") && (text.Contains("\"format_version\"") || text.Contains("\"terraform_version\"") && text.Contains("\"serial\""));

    public static Project Load(string json, string defaultRegion = "us-east-1")
    {
        var after = new Project(); var before = new Project(); after.Before = before;
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 256 }); }
        catch (JsonException e) { after.Diagnostics.Add(new(Severity.Error, $"the plan is not valid JSON: {e.Message}")); return after; }
        using (doc)
        {
            var root = doc.RootElement;
            if (!root.TryGetProperty("resource_changes", out var changes) || changes.ValueKind != JsonValueKind.Array)
            {
                if (State(root, after, defaultRegion)) { after.Before = null; TerraformLoader.FinishRegions(after); return after; }
                after.Diagnostics.Add(new(Severity.Error, "the file has no resource_changes. Create it with: terraform show -json plan.out"));
                return after;
            }
            string? region = ProviderRegion(root);
            if (region is null) after.Diagnostics.Add(new(Severity.Warning, $"the plan has no known provider region, {defaultRegion} is used"));
            var references = new Dictionary<string, Dictionary<string, string>>();
            if (root.TryGetProperty("configuration", out var cfg) && cfg.TryGetProperty("root_module", out var rm)) References(rm, "", references);

            foreach (var rc in changes.EnumerateArray())
            {
                if (rc.TryGetProperty("mode", out var mode) && mode.GetString() != "managed") continue;
                string address = rc.GetProperty("address").GetString()!, type = rc.GetProperty("type").GetString()!;
                var change = rc.GetProperty("change");
                var links = references.GetValueOrDefault(Resource.StripKeys(address));
                if (Convert(change, "before") is Dictionary<string, object?> old) before.Resources.Add(Make(address, type, old, region ?? defaultRegion));
                if (Convert(change, "after") is Dictionary<string, object?> now)
                {
                    if (change.TryGetProperty("after_unknown", out var unknown)) MarkUnknown(now, unknown, "", links);
                    after.Resources.Add(Make(address, type, now, region ?? defaultRegion));
                }
            }
        }
        TerraformLoader.FinishRegions(after); TerraformLoader.FinishRegions(before);
        return after;
    }

    /// <summary>State files hold what is deployed now: the output of "terraform show -json", or terraform.tfstate itself.</summary>
    static bool State(JsonElement root, Project into, string region)
    {
        void Read(JsonElement module)
        {
            if (module.TryGetProperty("resources", out var rs))
                foreach (var r in rs.EnumerateArray())
                    if (r.TryGetProperty("mode", out var m) && m.GetString() == "managed" && Convert(r, "values") is Dictionary<string, object?> v) into.Resources.Add(Make(r.GetProperty("address").GetString()!, r.GetProperty("type").GetString()!, v, region));
            if (module.TryGetProperty("child_modules", out var kids)) foreach (var k in kids.EnumerateArray()) Read(k);
        }
        if (root.TryGetProperty("values", out var values) && values.TryGetProperty("root_module", out var top)) { Read(top); return true; }
        if (!root.TryGetProperty("serial", out _) || !root.TryGetProperty("resources", out var list) || list.ValueKind != JsonValueKind.Array) return false;
        foreach (var r in list.EnumerateArray())
        {
            if (r.GetProperty("mode").GetString() != "managed") continue;
            string type = r.GetProperty("type").GetString()!, address = (r.TryGetProperty("module", out var mod) ? mod.GetString() + "." : "") + type + "." + r.GetProperty("name").GetString();
            foreach (var i in r.GetProperty("instances").EnumerateArray())
            {
                if (Convert(i, "attributes") is not Dictionary<string, object?> v) continue;
                string key = i.TryGetProperty("index_key", out var ik) ? ik.ValueKind == JsonValueKind.Number ? $"[{ik}]" : $"[\"{ik.GetString()}\"]" : "";
                into.Resources.Add(Make(address + key, type, v, region));
            }
        }
        return true;
    }

    static Resource Make(string address, string type, Dictionary<string, object?> values, string region)
    {
        if (!type.StartsWith("aws_")) region = TerraformLoader.RegionOf(type, values, region, "");
        else if (values.GetValueOrDefault("region") is string own && own != "") region = own;
        else if (values.GetValueOrDefault("arn") is string arn && arn.Split(':') is { Length: > 5 } p && p[3] != "") region = p[3];
        return new Resource { Address = address, Type = type, Region = region, Values = values };
    }

    static object? Convert(JsonElement parent, string name) => parent.TryGetProperty(name, out var e) ? Convert(e) : null;
    static object? Convert(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => e.EnumerateObject().ToDictionary(p => p.Name, p => Convert(p.Value)),
        JsonValueKind.Array => e.EnumerateArray().Select(Convert).ToList(),
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Number => e.TryGetDecimal(out var d) ? d : null,
        JsonValueKind.True => true, JsonValueKind.False => false, _ => null,
    };

    static void MarkUnknown(object? value, JsonElement unknown, string path, Dictionary<string, string>? links)
    {
        if (value is Dictionary<string, object?> d && unknown.ValueKind == JsonValueKind.Object)
            foreach (var p in unknown.EnumerateObject())
            {
                string full = path == "" ? p.Name : path + "." + p.Name;
                if (p.Value.ValueKind == JsonValueKind.True) d[p.Name] = new Unknown($"{full} is known only after apply", links?.GetValueOrDefault(full));
                else MarkUnknown(d.GetValueOrDefault(p.Name), p.Value, full, links);
            }
        else if (value is List<object?> l && unknown.ValueKind == JsonValueKind.Array)
        {
            int i = 0;
            foreach (var x in unknown.EnumerateArray())
            {
                if (i < l.Count) { if (x.ValueKind == JsonValueKind.True) l[i] = new Unknown($"{path} is known only after apply", links?.GetValueOrDefault(path)); else MarkUnknown(l[i], x, $"{path}.{i}", links); }
                i++;
            }
        }
    }

    static void References(JsonElement module, string path, Dictionary<string, Dictionary<string, string>> all)
    {
        if (module.TryGetProperty("resources", out var rs))
            foreach (var r in rs.EnumerateArray())
                if (r.TryGetProperty("expressions", out var ex))
                {
                    var d = all[path + r.GetProperty("address").GetString()] = [];
                    Collect(ex, "", path, d);
                }
        if (module.TryGetProperty("module_calls", out var calls))
            foreach (var c in calls.EnumerateObject())
                if (c.Value.TryGetProperty("module", out var m)) References(m, $"{path}module.{c.Name}.", all);
    }

    static void Collect(JsonElement e, string at, string module, Dictionary<string, string> d)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            if (e.TryGetProperty("references", out var refs) && refs.ValueKind == JsonValueKind.Array)
            {
                foreach (var r in refs.EnumerateArray())
                    if (r.GetString() is { } s && !(s.StartsWith("var.") || s.StartsWith("local.") || s.StartsWith("each.") || s.StartsWith("count.") || s.StartsWith("data.") || s.StartsWith("module.") || s.StartsWith("path.")) && s.Split('.') is { Length: >= 2 } p) { d.TryAdd(at, module + Resource.StripKeys(p[0] + "." + p[1])); break; }
                return;
            }
            foreach (var p in e.EnumerateObject()) Collect(p.Value, at == "" ? p.Name : at + "." + p.Name, module, d);
        }
        else if (e.ValueKind == JsonValueKind.Array) { int i = 0; foreach (var x in e.EnumerateArray()) Collect(x, $"{at}.{i++}", module, d); }
    }

    static string? ProviderRegion(JsonElement root)
    {
        if (!root.TryGetProperty("configuration", out var c) || !c.TryGetProperty("provider_config", out var pc) || !pc.TryGetProperty("aws", out var aws)
            || !aws.TryGetProperty("expressions", out var ex) || !ex.TryGetProperty("region", out var r)) return null;
        if (r.TryGetProperty("constant_value", out var v)) return v.GetString();
        if (r.TryGetProperty("references", out var refs))
            foreach (var x in refs.EnumerateArray())
                if (x.GetString() is { } s && s.StartsWith("var.") && root.TryGetProperty("variables", out var vars) && vars.TryGetProperty(s[4..], out var var) && var.TryGetProperty("value", out var vv) && vv.ValueKind == JsonValueKind.String) return vv.GetString();
        return null;
    }
}
