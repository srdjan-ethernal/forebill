using System.Reflection;
using Forebill.Estimation;
using Forebill.Hcl;
using Forebill.Loading;

namespace Forebill.Web;

public sealed record OpenFile(string Path, string Text);

/// <summary>Everything the estimate page works on. It stays in this browser tab.</summary>
public sealed class Workbench
{
    public Dictionary<string, string> Files { get; private set; } = [];
    public string? Plan { get; private set; }
    public string Root { get; private set; } = "";
    public string? Current { get; set; }
    /// <summary>Usage typed into the bill, by address and key.</summary>
    public Dictionary<(string Address, string Key), decimal> Typed { get; } = [];

    public Estimate? Result { get; private set; }
    public List<Fix> Fixes { get; private set; } = [];
    public List<Violation> Violations { get; private set; } = [];
    public Comparison? Diff { get; private set; }
    public string? ConfigError { get; private set; }
    public Estimate? Baseline { get; private set; }
    /// <summary>The code cannot be read right now, so Result still shows the last version that could.</summary>
    public bool Stale { get; private set; }
    public List<Diagnostic> Diagnostics { get; private set; } = [];

    public static Dictionary<string, string> Sample()
    {
        string Read(string n) { using var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream("shop/" + n)!); return r.ReadToEnd().Replace("\r\n", "\n"); }
        return new() { ["main.tf"] = Read("main.tf"), [Config.FileName] = Read(Config.FileName) };
    }

    public void OpenSample() { Reset(); Files = Sample(); Current = "main.tf"; Run(); }

    public void Open(IReadOnlyList<OpenFile> files)
    {
        Reset();
        if (files.FirstOrDefault(f => f.Path.EndsWith(".json") && PlanLoader.LooksLikePlan(f.Text)) is { } plan) Plan = plan.Text;
        foreach (var f in files) if (!f.Path.EndsWith(".json")) Files[f.Path] = f.Text;
        var folders = Folders;
        Root = folders.Contains("") ? "" : folders.OrderBy(f => f.Count(c => c == '/')).ThenBy(f => f.Contains("module")).FirstOrDefault() ?? "";
        Current = Files.Keys.Where(k => k.EndsWith(".tf")).OrderBy(k => FolderOf(k) != Root).ThenBy(k => !k.EndsWith("main.tf")).FirstOrDefault() ?? Files.Keys.FirstOrDefault();
        Run();
    }

    void Reset() { Files = []; Plan = null; Root = ""; Current = null; Typed.Clear(); Baseline = null; Result = null; }

    static string FolderOf(string path) => path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
    public List<string> Folders => [.. Files.Keys.Where(k => k.EndsWith(".tf")).Select(FolderOf).Distinct().Order()];
    public void SetRoot(string root) { Root = root; Baseline = null; Run(); }
    public void SetText(string path, string text) { Files[path] = text; Run(); }
    public void SetUsage(string address, string key, decimal? value) { if (value is { } v) Typed[(address, key)] = v; else Typed.Remove((address, key)); Run(); }
    public void SetBaseline(bool on) { Baseline = on ? Result : null; Run(); }

    /// <summary>File paths as the chosen root module sees them.</summary>
    static string Relative(string path, string root)
    {
        if (root == "") return path;
        var a = root.Split('/'); var b = path.Split('/'); int same = 0;
        while (same < a.Length && same < b.Length - 1 && a[same] == b[same]) same++;
        return string.Join('/', Enumerable.Repeat("..", a.Length - same).Concat(b.Skip(same)));
    }

    Config _config = new();
    Dictionary<string, string> _view = [];

    public void Run()
    {
        ConfigError = null;
        _view = Files.ToDictionary(f => Relative(f.Key, Root), f => f.Value);
        _config = new();
        if (_view.TryGetValue(Config.FileName, out var text)) try { _config = Config.Parse(text); } catch (HclException e) { ConfigError = e.Message; }
        foreach (var ((address, key), value) in Typed)
        {
            // Start from the wider entries, so that typing one value does not drop the others.
            if (!_config.Usage.TryGetValue(address, out var u))
            {
                string declaration = Resource.StripKeys(address), type = declaration.Split('.').Reverse().Skip(1).FirstOrDefault() ?? "";
                u = new(_config.Usage.GetValueOrDefault(declaration) ?? _config.Usage.GetValueOrDefault(type) ?? []);
                _config.Usage[address] = u;
            }
            u[key] = value;
        }
        string region = _config.DefaultRegion ?? "us-east-1";
        var project = Plan is not null ? PlanLoader.Load(Plan, region) : TerraformLoader.Load(_view, region);
        Diagnostics = project.Diagnostics;
        Stale = Result is not null && Diagnostics.Any(d => d.Severity == Severity.Error && d.File is not null && d.File != Config.FileName && project.Resources.Count < Result.Resources.Count);
        // Fixes point at positions in the text, so they are not offered for text that changed since.
        if (Stale) { Fixes = []; return; }
        Result = Estimator.Run(project, _config);
        Fixes = Estimation.Fixes.Find(Result, _config, Plan is null ? _view : null);
        var before = Plan is not null ? Estimator.Run(project.Before!, _config) : Baseline;
        Diff = before is null ? null : Comparison.Of(before, Result);
        Violations = Policy.Check(Result, _config, Diff);
    }

    public void Apply(IReadOnlyList<Fix> fixes)
    {
        var next = Estimation.Fixes.Rewrite(_view, fixes);
        foreach (var path in Files.Keys.ToList()) Files[path] = next[Relative(path, Root)];
        if (fixes.SelectMany(f => f.Edits).FirstOrDefault() is { } e) Current = Files.Keys.First(k => Relative(k, Root) == e.File);
        Run();
    }

    /// <summary>forebill.hcl with the typed usage added, ready to commit.</summary>
    public string ConfigText()
    {
        string own = _view.GetValueOrDefault(Config.FileName) ?? "";
        var s = new System.Text.StringBuilder(own.TrimEnd());
        foreach (var g in Typed.GroupBy(t => t.Key.Address))
        {
            s.Append(s.Length > 0 ? "\n\n" : "").Append($"usage \"{g.Key.Replace("\\", "\\\\").Replace("\"", "\\\"")}\" {{\n");
            foreach (var (k, v) in _config.Usage[g.Key]) s.Append($"  {k} = {(v is string t ? "\"" + t + "\"" : v is List<object?> l ? "[" + string.Join(", ", l.Select(Evaluator.Text)) + "]" : Evaluator.Text(v))}\n");
            s.Append('}');
        }
        return s.Append('\n').ToString();
    }
}
