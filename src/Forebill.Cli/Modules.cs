using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Forebill.Loading;

namespace Forebill.Cli;

/// <summary>Downloads the modules a project names, so they can be priced without Terraform. Nothing from a module is ever run.</summary>
static partial class Modules
{
    [GeneratedRegex(@"^(?:(?<host>[a-z0-9.-]+\.[a-z]+)/)?(?<ns>[\w-]+)/(?<name>[\w-]+)/(?<provider>[\w-]+)(?://(?<sub>[\w./-]+))?$")] private static partial Regex Registry();
    [GeneratedRegex(@"^(?:git::)?(?:https://|ssh://git@|git@)?github\.com[/:](?<owner>[\w.-]+)/(?<repo>[\w.-]+?)(?:\.git)?(?://(?<sub>[\w./-]+))?(?:\?(?<query>.*))?$")] private static partial Regex GitHub();

    public static async Task<int> Fetch(string path, string region, IReadOnlyList<string> varFiles)
    {
        string store = Path.Combine(path, ".forebill", "modules"); Directory.CreateDirectory(store);
        string index = Path.Combine(store, "modules.json");
        var known = File.Exists(index) ? JsonSerializer.Deserialize<Index>(File.ReadAllText(index))! : new([]);
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) }; http.DefaultRequestHeaders.UserAgent.ParseAdd("forebill");
        int got = 0; var failed = new HashSet<(string, string)>();
        // Modules can name other modules, so look again after each round.
        for (int round = 0; round < 8; round++)
        {
            var missing = Files.Load(path, region, varFiles).Project.MissingModules.Where(m => !failed.Contains(m)).ToList();
            if (missing.Count == 0) break;
            foreach (var m in missing)
            {
                try
                {
                    string dir = await Get(http, m.Source, m.Version, store);
                    known.Modules.Add(new(m.Source + "|" + m.Version, ".forebill/modules/" + dir)); got++;
                    Console.WriteLine($"  {m.Source} {m.Version}");
                }
                catch (Exception e) when (e is UserError or HttpRequestException or InvalidDataException or JsonException) { failed.Add(m); Console.Error.WriteLine($"  {m.Source}: {e.Message}"); }
            }
            File.WriteAllText(index, JsonSerializer.Serialize(known));
        }
        Console.WriteLine($"{got} modules saved in {store}.{(failed.Count > 0 ? $" {failed.Count} could not be fetched." : "")} Add .forebill/ to .gitignore.");
        return failed.Count > 0 ? 1 : 0;
    }

    sealed record Index(List<Entry> Modules);
    sealed record Entry(string Key, string Dir);

    static async Task<string> Get(HttpClient http, string source, string version, string store)
    {
        string sub = "";
        if (!source.Contains("::") && Registry().Match(source) is { Success: true } r && !source.StartsWith("github.com"))
        {
            sub = r.Groups["sub"].Value; string host = r.Groups["host"].Success ? r.Groups["host"].Value : "registry.terraform.io", name = $"{r.Groups["ns"]}/{r.Groups["name"]}/{r.Groups["provider"]}";
            if (host is not ("registry.terraform.io" or "registry.opentofu.org")) throw new UserError($"private registry {host} is not supported. Run terraform init instead");
            using var list = JsonDocument.Parse(await http.GetStringAsync($"https://registry.terraform.io/v1/modules/{name}/versions"));
            var all = list.RootElement.GetProperty("modules")[0].GetProperty("versions").EnumerateArray().Select(v => v.GetProperty("version").GetString()!).ToList();
            string pick = Best(all, version) ?? throw new UserError($"no version fits \"{version}\"");
            using var answer = await http.GetAsync($"https://registry.terraform.io/v1/modules/{name}/{pick}/download"); answer.EnsureSuccessStatusCode();
            source = answer.Headers.TryGetValues("X-Terraform-Get", out var to) ? to.First() : throw new UserError("the registry gave no address");
        }
        var g = GitHub().Match(source); if (!g.Success) throw new UserError("only the public registry and GitHub can be read directly. Run terraform init instead");
        if (g.Groups["sub"].Success && g.Groups["sub"].Value != "") sub = sub == "" ? g.Groups["sub"].Value : g.Groups["sub"].Value.TrimEnd('/') + "/" + sub;
        string reference = Regex.Match(g.Groups["query"].Value, @"(?:^|&)ref=([\w./-]+)") is { Success: true } q ? q.Groups[1].Value : "HEAD";
        if (sub.Split('/').Contains("..") || reference.Contains("..")) throw new UserError("the address is not valid");

        string folder = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{g.Groups["owner"]}/{g.Groups["repo"]}@{reference}")))[..16], target = Path.Combine(store, folder);
        if (!Directory.Exists(target))
        {
            using var answer = await http.GetAsync($"https://codeload.github.com/{g.Groups["owner"]}/{g.Groups["repo"]}/zip/{reference}", HttpCompletionOption.ResponseHeadersRead);
            if (!answer.IsSuccessStatusCode) throw new UserError($"GitHub answered {(int)answer.StatusCode}. A private repository needs terraform init");
            using var zip = new ZipArchive(new MemoryStream(await Limited(answer))); long total = 0;
            string temp = target + ".tmp"; if (Directory.Exists(temp)) Directory.Delete(temp, true);
            foreach (var e in zip.Entries.Where(e => e.Name.EndsWith(".tf") || e.Name.EndsWith(".tofu")))
            {
                string rel = e.FullName[(e.FullName.IndexOf('/') + 1)..], full = Path.GetFullPath(Path.Combine(temp, rel));
                if (!full.StartsWith(Path.GetFullPath(temp) + Path.DirectorySeparatorChar) || (total += e.Length) > 50_000_000) throw new UserError("the archive is not safe to unpack");
                Directory.CreateDirectory(Path.GetDirectoryName(full)!); e.ExtractToFile(full);
            }
            if (!Directory.Exists(temp)) throw new UserError("the archive has no Terraform files");
            Directory.Move(temp, target);
        }
        return sub == "" ? folder : folder + "/" + sub.Trim('/');
    }

    static async Task<byte[]> Limited(HttpResponseMessage a)
    {
        using var s = await a.Content.ReadAsStreamAsync(); using var m = new MemoryStream(); var buffer = new byte[81920]; int n;
        while ((n = await s.ReadAsync(buffer)) > 0) { m.Write(buffer, 0, n); if (m.Length > 200_000_000) throw new UserError("the archive is too large"); }
        return m.ToArray();
    }

    /// <summary>The newest version that meets every part of a constraint such as "~> 5.1, != 5.4.0".</summary>
    internal static string? Best(IEnumerable<string> versions, string constraint)
    {
        static Version? P(string s) => Version.TryParse(s.Split('.').Length switch { 1 => s + ".0.0", 2 => s + ".0", _ => s }, out var v) ? v : null;
        bool Fits(Version v)
        {
            foreach (var part in constraint.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var m = Regex.Match(part, @"^(~>|>=|<=|!=|>|<|=)?\s*v?([\d.]+)$"); if (!m.Success || P(m.Groups[2].Value) is not { } c) return false;
                int n = v.CompareTo(c);
                bool ok = m.Groups[1].Value switch { ">=" => n >= 0, "<=" => n <= 0, ">" => n > 0, "<" => n < 0, "!=" => n != 0, "~>" => n >= 0 && (m.Groups[2].Value.Split('.').Length >= 3 ? v.Major == c.Major && v.Minor == c.Minor : v.Major == c.Major), _ => n == 0 };
                if (!ok) return false;
            }
            return true;
        }
        return versions.Select(s => (s, V: P(s))).Where(x => x.V is not null && Fits(x.V)).OrderByDescending(x => x.V).Select(x => x.s).FirstOrDefault();
    }
}
