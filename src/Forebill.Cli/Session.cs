using System.Globalization;
using Forebill.Estimation;
using Forebill.Loading;
using Forebill.Pricing;

namespace Forebill.Cli;

sealed record Options
{
    public List<string> Rest { get; } = []; public List<string> VarFiles { get; } = []; public List<string> Sets { get; } = [];
    public string Format { get; set; } = "text"; public string Region { get; set; } = ""; public string Risk { get; set; } = "safe"; public string Platform { get; set; } = ""; public string Repo { get; set; } = ""; public string Pr { get; set; } = ""; public string Tag { get; set; } = "default";
    public string Area { get; set; } = "all"; public string? Config { get; set; } public string? Out { get; set; } public string? By { get; set; } public string? Currency { get; set; } public string? Since { get; set; } public string? Bill { get; set; }
    public decimal? Budget { get; set; } public decimal? Users { get; set; } public decimal Growth { get; set; } public int? Count { get; set; } public string? Reason { get; set; } public DateOnly? Until { get; set; }
    public bool Details { get; set; } public bool Apply { get; set; } public bool Strict { get; set; } public bool Untrusted { get; set; } public bool Help { get; set; }

    /// <summary>The same options with one file of values.</summary>
    public Options With(string values) { var o = new Options { Region = Region, Config = Config, Currency = Currency, Untrusted = Untrusted }; o.VarFiles.Add(values); return o; }

    public static Options Read(string[] args)
    {
        var o = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            string Value() => ++i < args.Length ? args[i] : throw new UserError($"{args[i - 1]} needs a value");
            decimal Number() => decimal.TryParse(Value(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && n > 0 ? n : throw new UserError($"{args[i - 1]} needs a number above 0");
            switch (args[i])
            {
                case "--format": o.Format = Value(); if (o.Format != "mermaid" && !Report.Formats.Contains(o.Format)) throw new UserError($"--format must be one of {string.Join(", ", Report.Formats)}, or mermaid for impact"); break;
                case "--out": o.Out = Value(); break; case "--area": o.Area = Value(); break; case "--by": o.By = Value(); break; case "--config": o.Config = Value(); break; case "--var-file": o.VarFiles.Add(Value()); break;
                case "--region": o.Region = Value(); break; case "--currency": o.Currency = Value().ToUpperInvariant(); break; case "--since": o.Since = Value(); break; case "--bill": o.Bill = Value(); break; case "--reason": o.Reason = Value(); break;
                case "--until": o.Until = DateOnly.TryParseExact(Value(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : throw new UserError("--until needs a date such as 2027-06-30"); break;
                case "--risk": o.Risk = Value(); if (o.Risk is not ("safe" or "check")) throw new UserError("--risk must be safe or check"); break;
                case "--budget": o.Budget = Number(); break; case "--growth": o.Growth = Number(); break; case "--set": o.Sets.Add(Value()); break; case "--users": o.Users = Number(); break; case "--count" or "--months": o.Count = (int)Math.Min(500, Number()); break;
                case "--platform": o.Platform = Value(); break; case "--repo": o.Repo = Value(); break; case "--pr": o.Pr = Value(); break; case "--tag": o.Tag = Value(); break;
                case "--details": o.Details = true; break; case "--apply": o.Apply = true; break; case "--strict": o.Strict = true; break; case "--untrusted": o.Untrusted = true; break; case "-h" or "--help": o.Help = true; break;
                case ['-', ..]: throw new UserError($"unknown option {args[i]}. Try --help");
                default: o.Rest.Add(args[i]); break;
            }
        }
        return o;
    }
}

/// <summary>One project with its settings and its price.</summary>
sealed record Session(string Path, Project Project, Dictionary<string, string>? Files, Config Config, string Region, Estimate Estimate)
{
    public static Config Settings(string target, Options o)
    {
        string path = o.Config ?? (Directory.Exists(target) ? System.IO.Path.Combine(target, Estimation.Config.FileName) : Estimation.Config.FileName);
        if (o.Config is not null && !File.Exists(path)) throw new UserError($"{path} does not exist");
        var c = File.Exists(path) && !(o.Untrusted && o.Config is null) ? Estimation.Config.Parse(File.ReadAllText(path), path) : new Config();
        if (o.Currency is not null && o.Currency != c.Currency) { c.Currency = o.Currency; c.Rate = null; }
        return c;
    }

    public static Session Open(string target, Options o)
    {
        var config = Settings(target, o); string region = o.Region != "" ? o.Region : config.DefaultRegion ?? "us-east-1";
        var (project, files) = Cli.Files.Load(target, region, o.VarFiles);
        return new(target, project, files, config, region, Estimator.Run(project, config));
    }
}

static class Region
{
    /// <summary>Shipped regions and the ones that were fetched on this machine.</summary>
    public static List<string> All() => [.. PriceBook.ShippedRegions.Concat(Directory.Exists(PriceBook.UserFolder) ? Directory.EnumerateFiles(PriceBook.UserFolder, "*.json.gz").Select(f => System.IO.Path.GetFileName(f)[..^".json.gz".Length]) : []).Distinct().Where(r => PriceBook.ForRegion(r) is not null).Order()];
}
