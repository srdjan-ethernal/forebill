using Forebill.Hcl;

namespace Forebill.Loading;

/// <summary>Reads .tf files directly. It does not need Terraform, cloud credentials or a network.</summary>
public sealed partial class TerraformLoader
{
    const int MaxInstances = 1000;
    readonly IReadOnlyDictionary<string, string> _files;
    readonly string _defaultRegion;
    readonly Project _project = new();

    TerraformLoader(IReadOnlyDictionary<string, string> files, string defaultRegion) { _files = files; _defaultRegion = defaultRegion; }

    /// <param name="files">Path with forward slashes, relative to the root module, and the text of each file.</param>
    public static Project Load(IReadOnlyDictionary<string, string> files, string defaultRegion = "us-east-1", IEnumerable<string>? varFiles = null)
    {
        var l = new TerraformLoader(files, defaultRegion);
        var values = new Dictionary<string, object?>();
        var tfvars = files.Keys.Where(k => k == "terraform.tfvars").Concat(files.Keys.Where(k => !k.Contains('/') && k.EndsWith(".auto.tfvars")).Order()).Concat(varFiles ?? []);
        foreach (var name in tfvars)
        {
            if (!files.TryGetValue(name, out var text)) { l.Say(Severity.Error, $"variable file {name} does not exist"); continue; }
            if (l.TryParse(text, name) is { } body)
                foreach (var a in body.Attributes.Values) values[a.Name] = Evaluator.Eval(a.Value, new Scope(), Frame.Empty);
        }
        l.ReadManifests();
        if (files.ContainsKey("terragrunt.hcl") && !files.Keys.Any(k => !k.Contains('/') && (k.EndsWith(".tf") || k.EndsWith(".tofu")))) l.Terragrunt(values);
        else l.Module("", "", values, null, 0);
        l.FinishRegions();
        if (l._project.Resources.Count == 0 && l._project.Diagnostics.Count == 0) l.Say(Severity.Warning, "no resources were found");
        return l._project;
    }

    void Say(Severity s, string m, Span? at = null)
    {
        if (!_project.Diagnostics.Any(d => d.Message == m)) _project.Diagnostics.Add(new(s, m, at?.File, at?.Line));
    }

    Body? TryParse(string text, string file)
    {
        try { return Parser.Parse(text, file); }
        catch (HclException e) { _project.Diagnostics.Add(new(Severity.Error, e.Message, e.File, e.Line)); return null; }
    }

    static string Join(string dir, string rel)
    {
        var parts = new List<string>(dir.Split('/', StringSplitOptions.RemoveEmptyEntries));
        foreach (var p in rel.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (p == ".") continue;
            if (p == ".." && parts.Count > 0 && parts[^1] != "..") parts.RemoveAt(parts.Count - 1);
            else parts.Add(p);
        }
        return string.Join('/', parts);
    }

    Scope Module(string dir, string path, Dictionary<string, object?> inputs, Dictionary<string, string>? parentRegions, int depth)
    {
        var scope = new Scope { ModulePath = path };
        var bodies = _files.Where(f => (f.Key.EndsWith(".tf") || f.Key.EndsWith(".tofu")) && (f.Key.Contains('/') ? f.Key[..f.Key.LastIndexOf('/')] : "") == dir)
            .OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => TryParse(f.Value, f.Key)).OfType<Body>().ToList();
        var blocks = bodies.SelectMany(b => b.Blocks).ToList();

        foreach (var b in blocks)
        {
            if (b.Type == "variable" && b.Labels.Count == 1)
            {
                string name = b.Labels[0];
                if (inputs.TryGetValue(name, out var given)) scope.Variables[name] = given;
                else if (b.Body.Attributes.TryGetValue("default", out var def)) scope.Variables[name] = Evaluator.Eval(def.Value, scope, Frame.Empty);
                else scope.Variables[name] = new Unknown($"variable {name} has no value");
            }
            else if (b.Type == "locals") foreach (var a in b.Body.Attributes.Values) scope.Locals[a.Name] = a.Value;
            else if (b.Type == "output" && b.Labels.Count == 1 && b.Body.Attributes.TryGetValue("value", out var v)) scope.Outputs[b.Labels[0]] = v.Value;
            else if (b.Type == "resource" && b.Labels.Count == 2) scope.Resources[b.Labels[0] + "." + b.Labels[1]] = b;
        }

        var regions = new Dictionary<string, string>(parentRegions ?? []);
        foreach (var b in blocks.Where(b => b.Type == "provider" && b.Labels is ["google"] or ["google-beta"] && !b.Body.Attributes.ContainsKey("alias")))
            if (b.Body.Attributes.TryGetValue("region", out var gr) && Evaluator.Eval(gr.Value, scope, Frame.Empty) is string google) regions["google"] = google;
        foreach (var b in blocks.Where(b => b.Type == "provider" && b.Labels is ["aws"]))
        {
            foreach (var dt in b.Body.Blocks.Where(x => x.Type == "default_tags"))
                if (dt.Body.Attributes.TryGetValue("tags", out var ta) && Evaluator.Eval(ta.Value, scope, Frame.Empty) is Dictionary<string, object?> tags)
                    foreach (var k in tags.Keys) _project.DefaultTags.Add(k);
            string alias = b.Body.Attributes.TryGetValue("alias", out var al) ? "aws." + Evaluator.Text(Evaluator.Eval(al.Value, scope, Frame.Empty)) : "aws";
            object? r = b.Body.Attributes.TryGetValue("region", out var ra) ? Evaluator.Eval(ra.Value, scope, Frame.Empty) : null;
            if (r is string known) regions[alias] = known;
            else { regions[alias] = _defaultRegion; Say(Severity.Warning, $"provider {alias} has no known region, {_defaultRegion} is used", b.Span); }
        }

        scope.Region = regions.GetValueOrDefault("aws") ?? _defaultRegion;

        // A module that uses the output of another one is read after it.
        foreach (var b in InOrder(blocks.Where(b => b.Type == "module" && b.Labels.Count == 1).ToList()))
            foreach (var (key, frame) in Instances(b, scope, $"{path}module.{b.Labels[0]}"))
            {
                string name = b.Labels[0], address = $"{path}module.{name}{key}";
                var src = b.Body.Attributes.TryGetValue("source", out var sa) ? Evaluator.Eval(sa.Value, scope, Frame.Empty) as string : null;
                string? childDir = src is null ? null : src.StartsWith('.') ? Join(dir, src) : Remote(src, b.Body.Attributes.TryGetValue("version", out var va) ? Evaluator.Text(Evaluator.Eval(va.Value, scope, Frame.Empty)) : "", $"{path}module.{name}");
                if (childDir is null) { if (src is not null) _project.MissingModules.Add((src, b.Body.Attributes.TryGetValue("version", out var vb) ? Evaluator.Text(Evaluator.Eval(vb.Value, scope, Frame.Empty)) : "")); Say(Severity.Warning, $"module.{name} comes from {src ?? "an unknown source"} and is not in this estimate. Run: forebill modules fetch, or terraform init, or use a plan file.", b.Span); continue; }
                if (depth > 15) { Say(Severity.Error, "modules are nested too deep", b.Span); continue; }
                if (!_files.Keys.Any(k => k.StartsWith(childDir + "/") && (k.EndsWith(".tf") || k.EndsWith(".tofu")))) { Say(Severity.Warning, $"module.{name}: no .tf files in {src}, so it is not in this estimate", b.Span); continue; }
                var args = b.Body.Attributes.Values.Where(a => a.Name is not ("source" or "version" or "count" or "for_each" or "providers" or "depends_on")).ToDictionary(a => a.Name, a => Evaluator.Eval(a.Value, scope, frame));
                var pass = new Dictionary<string, string>(); if (regions.TryGetValue("aws", out var main)) pass["aws"] = main; if (regions.TryGetValue("google", out var gmain)) pass["google"] = gmain;
                if (b.Body.Attributes.TryGetValue("providers", out var pa) && pa.Value is ObjectExpr po)
                    foreach (var (k, v) in po.Items) if (Dotted(k) is { } to && Dotted(v) is { } fromAlias && regions.TryGetValue(fromAlias, out var rr)) pass[to] = rr;
                scope.Modules[name] = Module(childDir, address + ".", args, pass, depth + 1);
            }

        foreach (var b in blocks.Where(b => b.Type == "resource" && b.Labels.Count == 2))
        {
            string type = b.Labels[0];
            foreach (var (key, frame) in Instances(b, scope, $"{path}{type}.{b.Labels[1]}"))
            {
                string region = regions.GetValueOrDefault("aws") ?? "";
                if (b.Body.Attributes.TryGetValue("provider", out var p) && Dotted(p.Value) is { } alias && regions.TryGetValue(alias, out var ar)) region = ar;
                if (b.Body.Attributes.TryGetValue("region", out var own) && Evaluator.Eval(own.Value, scope, frame) is string direct) region = direct;
                if (region == "") { region = _defaultRegion; if (type.StartsWith("aws_")) Say(Severity.Warning, $"no provider region is set, {_defaultRegion} is used"); }
                var res = new Resource { Address = $"{path}{type}.{b.Labels[1]}{key}", Type = type, Region = region, Values = [], Declared = b.Span };
                Fill(b.Body, "", res.Values, res, scope, frame, b);
                res.Region = RegionOf(type, res.Values, region, regions.GetValueOrDefault("google") ?? "");
                _project.Resources.Add(res);
            }
        }
        return scope;
    }

    /// <summary>West Europe and westeurope are the same place.</summary>
    public static string AzureName(string location) => location.Replace(" ", "").ToLowerInvariant();

    public static string RegionOf(string type, Dictionary<string, object?> values, string aws, string google)
    {
        if (type.StartsWith("azurerm_")) return values.GetValueOrDefault("location") is string l ? AzureName(l) : "";
        if (!type.StartsWith("google_")) return aws;
        string where = (values.GetValueOrDefault("region") ?? values.GetValueOrDefault("zone") ?? values.GetValueOrDefault("location")) as string ?? google;
        where = where.ToLowerInvariant();
        return where.Split('-') is { Length: 3 } z ? z[0] + "-" + z[1] : where;
    }

    /// <summary>Parts of an Azure service have no location of their own. They are where the rest of the project is.</summary>
    void FinishRegions() => FinishRegions(_project);
    public static void FinishRegions(Project p)
    {
        foreach (var cloud in new[] { "azurerm_", "google_" })
        {
            var missing = p.Resources.Where(r => r.Region == "" && r.Type.StartsWith(cloud)).ToList(); if (missing.Count == 0) continue;
            string where = p.Resources.Where(r => r.Region != "" && r.Type.StartsWith(cloud)).GroupBy(r => r.Region).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key ?? (cloud == "azurerm_" ? "eastus" : "us-central1");
            if (missing.Count == p.Resources.Count(r => r.Type.StartsWith(cloud)) && missing.Any(r => !Estimation.Estimator.IsKnownFree(r.Type))) p.Diagnostics.Add(new(Severity.Warning, $"no {(cloud == "azurerm_" ? "Azure location" : "Google Cloud region")} is known, {where} is used"));
            foreach (var r in missing) r.Region = where;
        }
    }

    readonly Dictionary<string, string> _remote = [];
    /// <summary>Modules that "terraform init" or "forebill modules fetch" has already downloaded.</summary>
    void ReadManifests()
    {
        foreach (var file in new[] { ".terraform/modules/modules.json", ".forebill/modules/modules.json" })
        {
            if (!_files.TryGetValue(file, out var text)) continue;
            try
            {
                if (Tree.At(Tree.Json(text), "Modules") is not List<object?> list) continue;
                foreach (var m in list)
                    if (Tree.At(m, "Key") is string key && Tree.At(m, "Dir") is string folder) _remote.TryAdd(key, folder.Replace('\\', '/').TrimEnd('/'));
            }
            catch (System.Text.Json.JsonException) { Say(Severity.Warning, $"{file} is not valid and is ignored"); }
        }
    }
    string? Remote(string source, string version, string address)
    {
        // Terraform names nested modules "vpc.subnets"; Forebill's own store uses source and version.
        string key = string.Join('.', Resource.StripKeys(address).Split('.').Where((p, i) => i % 2 == 1));
        return _remote.GetValueOrDefault(key) ?? _remote.GetValueOrDefault(source + "|" + version);
    }

    void Terragrunt(Dictionary<string, object?> values)
    {
        if (TryParse(_files["terragrunt.hcl"], "terragrunt.hcl") is not { } body) return;
        var scope = new Scope { Region = _defaultRegion }; var bodies = new List<Body>();
        foreach (var inc in body.Blocks.Where(b => b.Type == "include"))
        {
            // find_in_parent_folders() gives the closest file above; the command line reads those files too.
            string? wanted = inc.Body.Attributes.TryGetValue("path", out var pa) ? pa.Value is Call { Name: "find_in_parent_folders" } call ? call.Args.Count > 0 ? Evaluator.Eval(call.Args[0], scope, Frame.Empty) as string : "terragrunt.hcl" : Evaluator.Eval(pa.Value, scope, Frame.Empty) as string : null;
            string? found = wanted is null ? null : _files.Keys.Where(k => k == wanted || k.StartsWith("../") && k.Split('/')[^1] == wanted.Split('/')[^1] && k.Split('/').SkipLast(1).All(x => x == "..")).OrderBy(k => k.Length).FirstOrDefault();
            if (found is null) { Say(Severity.Warning, $"the included file {wanted ?? "(not known)"} was not found", inc.Span); continue; }
            if (TryParse(_files[found], found) is { } parent) bodies.Add(parent);
        }
        bodies.Add(body);
        foreach (var b in bodies.SelectMany(b => b.Blocks))
            if (b.Type == "locals") foreach (var a in b.Body.Attributes.Values) scope.Locals[a.Name] = a.Value;
        var deps = new Dictionary<string, object?>();
        foreach (var d in bodies.SelectMany(b => b.Blocks).Where(b => b.Type == "dependency" && b.Labels.Count == 1))
            deps[d.Labels[0]] = new Dictionary<string, object?> { ["outputs"] = d.Body.Attributes.TryGetValue("mock_outputs", out var mock) ? Evaluator.Eval(mock.Value, scope, Frame.Empty) : new Unknown($"dependency {d.Labels[0]} is known only after apply") };
        var frame = Frame.Empty.With(("dependency", deps));
        string? source = null; Span at = default; var regions = new Dictionary<string, string>();
        foreach (var b in bodies)
        {
            if (b.Attributes.TryGetValue("inputs", out var inputs) && Evaluator.Eval(inputs.Value, scope, frame) is Dictionary<string, object?> given) foreach (var (k, v) in given) values[k] = v;
            foreach (var t in b.Blocks.Where(x => x.Type == "terraform")) if (t.Body.Attributes.TryGetValue("source", out var sa)) { source = Evaluator.Eval(sa.Value, scope, frame) as string; at = t.Span; }
            foreach (var g in b.Blocks.Where(x => x.Type == "generate"))
                if (g.Body.Attributes.TryGetValue("contents", out var ca) && Evaluator.Eval(ca.Value, scope, frame) is string contents && contents.Contains("provider") && TryParse(contents, "generated.tf") is { } made)
                    foreach (var pr in made.Blocks.Where(x => x.Type == "provider" && x.Labels.Count == 1))
                        if (pr.Body.Attributes.TryGetValue("region", out var ra) && Evaluator.Eval(ra.Value, scope, frame) is string region) regions[pr.Labels[0]] = region;
        }
        if (source is null) { Say(Severity.Warning, "this terragrunt.hcl names no module, so there is nothing to price", null); return; }
        string? folder = source.StartsWith('.') ? Join("", source.Replace("//", "/")) : Remote(source, "", "module.");
        if (folder is null || !_files.Keys.Any(k => k.StartsWith(folder + "/"))) { if (!source.StartsWith('.')) _project.MissingModules.Add((source, "")); Say(Severity.Warning, $"the module {source} is not here, so it is not in this estimate. Run: forebill modules fetch", at); return; }
        Module(folder, "", values, regions, 1);
    }

    IEnumerable<Block> InOrder(List<Block> modules)
    {
        var uses = modules.ToDictionary(b => b, b => ModuleRef().Matches(_files[b.Span.File][b.Span.Start..b.Span.End]).Select(m => m.Groups[1].Value).ToHashSet());
        while (modules.Count > 0)
        {
            var next = modules.FirstOrDefault(b => !modules.Any(o => o != b && uses[b].Contains(o.Labels[0]))) ?? modules[0];
            modules.Remove(next);
            yield return next;
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\bmodule\.([\w-]+)")]
    private static partial System.Text.RegularExpressions.Regex ModuleRef();

    static string? Dotted(Expr e) => e switch { Traversal t => string.Join('.', t.Steps.Select(s => s.Name).Prepend(t.Root)), Literal { Value: string s } => s, _ => null };

    IEnumerable<(string Key, Frame Frame)> Instances(Block b, Scope scope, string address)
    {
        if (b.Body.Attributes.TryGetValue("count", out var c))
        {
            var v = Evaluator.Eval(c.Value, scope, Frame.Empty);
            if (Evaluator.Num(v) is not { } n)
            {
                Say(Severity.Warning, $"{address}: count is not known ({(v as Unknown)?.Reason ?? "not a number"}), one instance is assumed", c.Span);
                n = 1;
            }
            if (n > MaxInstances) { Say(Severity.Error, $"{address}: count is {n:0}, more than the limit of {MaxInstances}. It is not in this estimate.", c.Span); yield break; }
            for (int i = 0; i < n; i++) yield return ($"[{i}]", Frame.Empty.With(("count", new Dictionary<string, object?> { ["index"] = (decimal)i })));
        }
        else if (b.Body.Attributes.TryGetValue("for_each", out var fe))
        {
            var v = Evaluator.Eval(fe.Value, scope, Frame.Empty);
            if (v is not (List<object?> or Dictionary<string, object?>))
            {
                Say(Severity.Warning, $"{address}: for_each is not known ({(v as Unknown)?.Reason ?? "not a map or set"}), one instance is assumed", fe.Span);
                yield return ("[\"?\"]", Frame.Empty.With(("each", new Unknown("for_each is not known")))); yield break;
            }
            var pairs = Evaluator.Pairs(v).ToList();
            if (pairs.Count > MaxInstances) { Say(Severity.Error, $"{address}: for_each has {pairs.Count} items, more than the limit of {MaxInstances}. It is not in this estimate.", fe.Span); yield break; }
            foreach (var (k, value) in pairs)
            {
                object? key = v is List<object?> ? value : k;
                yield return ($"[\"{Evaluator.Text(key)}\"]", Frame.Empty.With(("each", new Dictionary<string, object?> { ["key"] = key, ["value"] = value })));
            }
        }
        else yield return ("", Frame.Empty);
    }

    void Fill(Body body, string path, Dictionary<string, object?> target, Resource res, Scope scope, Frame frame, Block block)
    {
        res.Openings[path] = (block.Span, block.BodyStart);
        string at = path == "" ? "" : path + ".";
        foreach (var a in body.Attributes.Values)
        {
            if (path == "" && a.Name is "count" or "for_each" or "provider" or "depends_on") continue;
            target[a.Name] = Evaluator.Eval(a.Value, scope, frame);
            res.Source[at + a.Name] = a;
        }
        foreach (var b in body.Blocks)
        {
            if (b.Type is "lifecycle" or "provisioner" or "connection" or "timeouts") continue;
            string name = b.Type; Body content = b.Body; Block owner = b; var frames = new List<Frame> { frame };
            if (b.Type == "dynamic" && b.Labels.Count == 1)
            {
                name = b.Labels[0];
                var inner = b.Body.Blocks.FirstOrDefault(x => x.Type == "content");
                if (inner is null || !b.Body.Attributes.TryGetValue("for_each", out var fe)) continue;
                content = inner.Body; owner = inner;
                var v = Evaluator.Eval(fe.Value, scope, frame);
                string iterator = b.Body.Attributes.TryGetValue("iterator", out var it) && it.Value is Traversal t ? t.Root : name;
                if (v is Unknown u) { Say(Severity.Warning, $"{res.Address}: dynamic {name} is not known ({u.Reason}) and is left out", b.Span); continue; }
                frames = Evaluator.Pairs(v).Select(p => frame.With((iterator, new Dictionary<string, object?> { ["key"] = p.Key, ["value"] = p.Value }))).ToList();
            }
            foreach (var f in frames)
            {
                if (target.GetValueOrDefault(name) is not List<object?> list) target[name] = list = [];
                var child = new Dictionary<string, object?>(); list.Add(child);
                Fill(content, $"{at}{name}.{list.Count - 1}", child, res, scope, f, owner);
            }
        }
    }
}
