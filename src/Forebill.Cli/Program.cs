using Forebill.Estimation;
using Forebill.Hcl;
using Forebill.Loading;
using Forebill.Pricing;

// Exit codes: 0 fine, 1 the input could not be read, 2 a rule in forebill.hcl blocks the change.
const string Help = """
    forebill: the cost of Terraform code, before you apply it

      forebill estimate <folder | plan.json>          what it will cost each month
      forebill diff <old folder> <new folder>         what a change does to the cost
      forebill diff plan.json                         the same, from one plan
      forebill fix <folder> [--apply]                 cheaper settings, written into the code
      forebill prices update <region>                 fetch fresh AWS list prices
      forebill prices find <text> [--region <region>] look up a price and its SKU

    Options
      --format text|md|json   output format (default text)
      --details               every price line with its SKU
      --config <file>         default: forebill.hcl in the folder
      --var-file <file>       variable values, can be repeated
      --region <region>       used when the code does not name one
      --risk safe|check       how far "fix --apply" may go (default safe)

    Prices ship with the program. Only "prices update" uses the network.
    """;

try { return await Execute(args); }
catch (HclException e) { return Fail(e.Message); }
catch (UserError e) { return Fail(e.Message); }
catch (IOException e) { return Fail(e.Message); }
catch (UnauthorizedAccessException e) { return Fail(e.Message); }
catch (HttpRequestException e) { return Fail($"prices could not be downloaded: {e.Message}"); }

static int Fail(string m) { Console.Error.WriteLine("error: " + m); return 1; }

static async Task<int> Execute(string[] args)
{
    var rest = new List<string>(); var varFiles = new List<string>();
    string format = "text", region = "", risk = "safe"; string? configPath = null; bool details = false, apply = false;
    for (int i = 0; i < args.Length; i++)
    {
        string Value() => ++i < args.Length ? args[i] : throw new UserError($"{args[i - 1]} needs a value");
        switch (args[i])
        {
            case "--format": format = Value(); if (format is not ("text" or "md" or "json")) throw new UserError("--format must be text, md or json"); break;
            case "--config": configPath = Value(); break;
            case "--var-file": varFiles.Add(Value()); break;
            case "--region": region = Value(); break;
            case "--risk": risk = Value(); if (risk is not ("safe" or "check")) throw new UserError("--risk must be safe or check"); break;
            case "--details": details = true; break;
            case "--apply": apply = true; break;
            case "-h" or "--help": Console.WriteLine(Help); return 0;
            case ['-', ..]: throw new UserError($"unknown option {args[i]}. Try --help");
            default: rest.Add(args[i]); break;
        }
    }
    if (rest.Count == 0) { Console.WriteLine(Help); return 0; }

    if (rest[0] == "prices") return await Prices(rest, region == "" ? "us-east-1" : region);
    if (rest.Count < 2) throw new UserError($"{rest[0]} needs a folder or a plan file. Try --help");

    string target = rest[^1];
    configPath ??= Directory.Exists(target) ? Path.Combine(target, Config.FileName) : Config.FileName;
    bool explicitConfig = args.Contains("--config");
    if (explicitConfig && !File.Exists(configPath)) throw new UserError($"{configPath} does not exist");
    var config = File.Exists(configPath) ? Config.Parse(File.ReadAllText(configPath), configPath) : new Config();
    if (region == "") region = config.DefaultRegion ?? "us-east-1";

    var (project, files) = Load(target, region, varFiles);
    var estimate = Estimator.Run(project, config);

    switch (rest[0])
    {
        case "estimate" or "diff":
        {
            Comparison? diff = null;
            if (rest[0] == "diff")
            {
                var before = rest.Count >= 3 ? Load(rest[1], region, varFiles).Project : project.Before ?? throw new UserError("diff needs two folders, or one plan file");
                if (before.Diagnostics.FirstOrDefault(d => d.Severity == Severity.Error) is { } broken) throw new UserError($"{rest[1]}: {broken.Message}");
                diff = Comparison.Of(Estimator.Run(before, config), estimate);
            }
            var fixes = Fixes.Find(estimate, config, files);
            var violations = Policy.Check(estimate, config, diff);
            Console.Write(format switch { "md" => Report.Markdown(estimate, fixes, violations, diff), "json" => Report.Json(estimate, fixes, violations, diff), _ => Report.Text(estimate, fixes, violations, diff, details) });
            // A file that could not be read means the total is wrong, so this must not pass a pipeline.
            if (project.Diagnostics.Any(d => d.Severity == Severity.Error)) return 1;
            return violations.Any(v => v.Blocks) ? 2 : 0;
        }
        case "fix":
        {
            if (files is null) throw new UserError("fix needs a folder with .tf files");
            if (project.Diagnostics.FirstOrDefault(d => d.Severity == Severity.Error) is { } broken) throw new UserError(broken.Message);
            var all = Fixes.Find(estimate, config, files);
            foreach (var f in all)
            {
                Console.WriteLine($"{Report.Usd(f.Saving.Expected),9} a month  {f.Address}: {f.Title}  [{f.Risk.ToString().ToLowerInvariant()}]\n           {f.Why}");
                foreach (var e in f.Edits) Console.WriteLine($"           {e.File}:{e.Line}  {(e.Old == "" ? "add" : e.Old + " ->")} {e.New.Trim()}");
                if (f.Manual is not null) Console.WriteLine($"           {f.Manual}");
            }
            if (all.Count == 0) { Console.WriteLine("Nothing cheaper was found."); return 0; }
            var picked = Fixes.Pick(all.Where(f => f.Edits.Count > 0), risk == "check" ? Risk.Check : Risk.Safe);
            if (!apply) { Console.WriteLine($"\nNothing was changed. --apply writes {picked.Count} of {all.Count} ({risk})."); return 0; }
            var updated = Fixes.Rewrite(files, picked);
            var after = Estimator.Run(TerraformLoader.Load(updated, region, varFiles), config);
            foreach (var (name, text) in updated.Where(u => files[u.Key] != u.Value)) { File.WriteAllText(Path.Combine(target, name), text); Console.WriteLine($"\nwrote {name}"); }
            Console.WriteLine($"{picked.Count} changes. Expected cost: {Report.Usd(estimate.Total.Expected)} -> {Report.Usd(after.Total.Expected)} a month.");
            return 0;
        }
        default: throw new UserError($"unknown command {rest[0]}. Try --help");
    }
}

static (Project Project, Dictionary<string, string>? Files) Load(string path, string region, List<string> varFiles)
{
    if (File.Exists(path))
    {
        string text = File.ReadAllText(path);
        if (!PlanLoader.LooksLikePlan(text)) throw new UserError($"{path} is not a plan. Create one with: terraform show -json plan.out > plan.json");
        return (PlanLoader.Load(text, region), null);
    }
    if (!Directory.Exists(path)) throw new UserError($"{path} does not exist");
    var files = new Dictionary<string, string>();
    Read(path, "", true);
    foreach (var v in varFiles) files[v] = File.Exists(v) ? File.ReadAllText(v) : throw new UserError($"{v} does not exist");
    return (TerraformLoader.Load(files, region, varFiles), files);

    void Read(string dir, string prefix, bool own)
    {
        foreach (var f in Directory.EnumerateFiles(dir)) if (f.EndsWith(".tf") || f.EndsWith(".tfvars")) files[prefix + Path.GetFileName(f)] = File.ReadAllText(f);
        foreach (var d in own ? Directory.EnumerateDirectories(dir) : []) if (!Path.GetFileName(d).StartsWith('.') && Path.GetFileName(d) != "node_modules") Read(d, prefix + Path.GetFileName(d) + "/", true);
        // Modules above the folder, such as ../modules/network, are read when the code names them.
        for (bool more = own && prefix == ""; more;)
        {
            more = false;
            foreach (var (name, text) in files.ToList())
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"source\s*=\s*""(\.[^""]*)"""))
                {
                    string at = name.Contains('/') ? name[..name.LastIndexOf('/')] : "";
                    string rel = Path.GetRelativePath(path, Path.GetFullPath(Path.Combine(path, at, m.Groups[1].Value))).Replace('\\', '/');
                    if (!rel.StartsWith("..") || files.Keys.Any(k => k.StartsWith(rel + "/")) || !Directory.Exists(Path.Combine(path, rel))) continue;
                    int count = files.Count; Read(Path.Combine(path, rel), rel + "/", false); more |= files.Count > count;
                }
        }
    }
}

static async Task<int> Prices(List<string> rest, string region)
{
    if (rest is ["prices", "update", var r])
    {
        if (!PriceBookBuilder.Prefixes.ContainsKey(r)) throw new UserError($"region {r} is not supported. Supported: {string.Join(", ", PriceBookBuilder.Prefixes.Keys)}");
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(20) };
        Console.WriteLine("Reading the public AWS price list. The EC2 file is large, so this takes a few minutes.");
        var book = await PriceBookBuilder.BuildAsync(http, r, m => Console.WriteLine("  " + m));
        Directory.CreateDirectory(PriceBook.UserFolder);
        string path = Path.Combine(PriceBook.UserFolder, r + ".json.gz"), temp = path + ".tmp";
        using (var f = File.Create(temp)) book.Write(f);
        File.Move(temp, path, true);
        Console.WriteLine($"{book.Count} prices, published {book.Published}, saved to {path}");
        return 0;
    }
    if (rest is ["prices", "find", var text])
    {
        var book = PriceBook.ForRegion(region) ?? throw new UserError($"there are no prices for {region}. Run: forebill prices update {region}");
        foreach (var p in book.All.Where(p => p.Key.Contains(text)).OrderBy(p => p.Key).Take(60)) Console.WriteLine($"{p.Key,-44} {Report.UnitPrice(p.First),-16} SKU {p.Sku}");
        return 0;
    }
    throw new UserError("use: prices update <region>, or prices find <text>");
}

sealed class UserError(string message) : Exception(message);
