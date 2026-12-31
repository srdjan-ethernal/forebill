using System.Reflection;
using Forebill.Estimation;
using Forebill.Hcl;
using Forebill.Loading;

namespace Forebill.Web;

public sealed record Entry(DateTime Time, string Area, string Address, string Title, string Where, decimal Cost);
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
    /// <summary>Everything that can be improved, also what is not about the price.</summary>
    public List<Fix> All { get; private set; } = [];
    public List<Violation> Violations { get; private set; } = [];
    public Comparison? Diff { get; private set; }
    public string? ConfigError { get; private set; }
    public Estimate? Baseline { get; private set; }
    /// <summary>The code cannot be read right now, so Result still shows the last version that could.</summary>
    public bool Stale { get; private set; }
    public List<Diagnostic> Diagnostics { get; private set; } = [];

    public static readonly (string Id, string Name)[] Samples = [("shop", "Shop on AWS"), ("azure", "Azure"), ("google", "Google Cloud"), ("cloudformation", "CloudFormation"), ("kubernetes", "Kubernetes")];
    static readonly Dictionary<string, string> SampleRegion = new() { ["cloudformation"] = "eu-central-1", ["kubernetes"] = "eu-central-1" };

    public static Dictionary<string, string> Sample(string id = "shop")
    {
        var all = Assembly.GetExecutingAssembly().GetManifestResourceNames().Where(n => n.StartsWith(id + "/")).ToDictionary(n => n[(id.Length + 1)..], n => { using var r = new StreamReader(Assembly.GetExecutingAssembly().GetManifestResourceStream(n)!); return r.ReadToEnd().Replace("\r\n", "\n"); });
        if (SampleRegion.TryGetValue(id, out var region)) all[Config.FileName] = $"default_region = \"{region}\"\n";
        return all;
    }
    static bool IsPlan(string path, string text) => path.EndsWith(".tfstate") || path.EndsWith(".json") && (PlanLoader.LooksLikePlan(text) || text.Contains("\"urn:pulumi:"));

    public void OpenSample(string id = "shop") { Reset(); Files = Sample(id); Current = Files.Keys.OrderBy(k => k.Contains('/')).First(k => k != Config.FileName); Run(); }

    public void Open(IReadOnlyList<OpenFile> files)
    {
        Reset();
        if (!files.Any(f => IsCode(f.Path)) && files.FirstOrDefault(f => IsPlan(f.Path, f.Text)) is { } plan) (Plan, PlanName) = (plan.Text, plan.Path);
        foreach (var f in files) if (!IsPlan(f.Path, f.Text) && (IsCode(f.Path) || f.Path.EndsWith(".tfvars") || f.Path.EndsWith(".hcl") || f.Path.EndsWith("modules.json") || Estimation.Fixes.IsText(f.Path) || f.Path.EndsWith(".dockerignore") || Estimation.Fixes.IsMarker(f.Path) || Source.IsCode(f.Text, f.Path))) Files[f.Path] = f.Text;
        var folders = Folders;
        Root = folders.Contains("") ? "" : folders.OrderBy(f => f.Count(c => c == '/')).ThenBy(f => f.Contains("module")).FirstOrDefault() ?? "";
        Current = Files.Keys.Where(k => IsCode(k) || Folders.Count == 0 && !k.EndsWith(".hcl")).OrderBy(k => FolderOf(k) != Root).ThenBy(k => !k.EndsWith("main.tf")).FirstOrDefault() ?? Files.Keys.FirstOrDefault();
        Run();
    }

    static bool IsCode(string path) => (path.EndsWith(".tf") || path.EndsWith(".tofu") || path.EndsWith("terragrunt.hcl")) && !path.StartsWith(".terraform/") && !path.StartsWith(".forebill/");
    public string PlanName { get; private set; } = "";
    public string Currency { get; private set; } = "";
    public void SetCurrency(string code) { Currency = code; Run(); }
    public Config Settings => _config;
    public Dictionary<string, string>? View => Plan is null ? _view : null;
    public List<(string Address, string Text)> Advice { get; private set; } = [];
    /// <summary>Changes with every new result, so that panels know when to work again.</summary>
    public int Version { get; private set; }

    void Reset() { Files = []; Plan = null; Root = ""; Current = null; Typed.Clear(); Baseline = null; Result = null; Log.Clear(); _undo.Clear(); }

    static string FolderOf(string path) => path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
    public List<string> Folders => [.. Files.Keys.Where(IsCode).Select(FolderOf).Distinct().Order()];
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

    /// <summary>The way back: a path that the root module sees, as it is in the opened folder.</summary>
    string Whole(string path)
    {
        var at = Root == "" ? [] : Root.Split('/').ToList();
        foreach (var p in path.Split('/')) if (p == "..") at.RemoveAt(at.Count - 1); else at.Add(p);
        return string.Join('/', at);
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
        if (Currency != "" && Currency != _config.Currency) { _config.Currency = Currency; _config.Rate = null; }
        try { Report.Use(_config); } catch (ArgumentException e) { ConfigError = e.Message; _config.Currency = "USD"; Report.Use(_config); }
        var project = Source.Load(Plan is not null ? new Dictionary<string, string> { [PlanName.Split('/')[^1]] = Plan } : _view, region);
        Diagnostics = project.Diagnostics;
        Stale = Result is not null && Diagnostics.Any(d => d.Severity == Severity.Error && d.File is not null && d.File != Config.FileName && project.Resources.Count < Result.Resources.Count);
        // Fixes point at positions in the text, so they are not offered for text that changed since.
        if (Stale) { Fixes = []; All = []; return; }
        Result = Estimator.Run(project, _config);
        Fixes = Estimation.Fixes.Find(Result, _config, Plan is null ? _view : null);
        All = [.. Estimation.Fixes.Improve(Result, _config, Plan is null ? _view : null), .. Around(region), .. Fixes];
        var before = Plan is not null ? project.Before is null ? null : Estimator.Run(project.Before, _config) : Baseline;
        Diff = before is null ? null : Comparison.Of(before, Result);
        Violations = Policy.Check(Result, _config, Diff, Fixes, Plan is null ? _view : null); Advice = Estimation.Fixes.Advice(project, _config); Version++;
    }

    /// <summary>Pages, images and settings next to the infrastructure. The root module does not see them, but they belong to the same project.</summary>
    IEnumerable<Fix> Around(string region)
    {
        if (Root == "" || Plan is not null) return [];
        bool Outside(string path) => Relative(path, Root).StartsWith("..");
        return Estimation.Fixes.Improve(Estimator.Run(Source.Load(Files, region), _config), _config, Files).Where(f => (Estimation.Fixes.IsText(f.Address) || Files.ContainsKey(f.Address)) && Outside(f.Address))
            .Select(f => f with { Edits = [.. f.Edits.Select(e => e with { File = Relative(e.File, Root) })] });
    }

    /// <summary>What was changed in this tab, newest first.</summary>
    public List<Entry> Log { get; } = [];
    /// <summary>Files that differ from what was opened.</summary>
    public IEnumerable<string> Changed => _undo.Count == 0 ? [] : Files.Where(f => _undo.Last().Files.GetValueOrDefault(f.Key) != f.Value).Select(f => f.Key);
    public bool CanUndo => _undo.Count > 0;
    readonly Stack<(Dictionary<string, string> Files, string? Current)> _undo = [];

    public void Undo()
    {
        if (!_undo.TryPop(out var last)) return;
        decimal from = Result?.Total.Expected ?? 0; (Files, Current) = last; Run();
        Log.Insert(0, new(DateTime.Now, "Undone", "", "The last change was taken back", "", (Result?.Total.Expected ?? 0) - from));
    }

    public void Apply(IReadOnlyList<Fix> fixes)
    {
        if (fixes.Count == 0) return;
        _undo.Push((new(Files), Current));
        foreach (var f in fixes) Log.Insert(0, new(DateTime.Now, f.Area.ToString(), f.Address, f.Title, string.Join(", ", f.Edits.Select(e => $"{e.File}:{e.Line}").Distinct()), -f.Saving.Expected));
        var next = Estimation.Fixes.Rewrite(_view, fixes);
        foreach (var path in Files.Keys.ToList()) Files[path] = next[Relative(path, Root)];
        foreach (var (path, text) in next.Where(n => !_view.ContainsKey(n.Key))) Files[Whole(path)] = text;
        if (fixes.SelectMany(f => f.Edits).FirstOrDefault() is { } e) Current = Files.Keys.First(k => Relative(k, Root) == e.File);
        Run();
    }

    /// <summary>Keeps a problem on purpose. The reason is written into forebill.hcl of the open project.</summary>
    public void Accept(Fix f, string reason, DateOnly? until)
    {
        string path = Root == "" ? Config.FileName : Root + "/" + Config.FileName, next = Policy.Accept(Files.GetValueOrDefault(path) ?? "", f, reason, until);
        _undo.Push((new(Files), Current)); Files[path] = next; Log.Insert(0, new(DateTime.Now, "Accepted", f.Address, f.Title, path, 0)); Run();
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
