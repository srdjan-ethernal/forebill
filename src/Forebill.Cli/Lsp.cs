using System.Text;
using System.Text.Json.Nodes;
using Forebill.Estimation;
using Forebill.Loading;

namespace Forebill.Cli;

/// <summary>
/// Language server: the cost above each resource, price lines on hover, broken rules as problems, and savings as quick fixes.
/// Unsaved text counts, so the price follows the typing.
/// </summary>
static class Lsp
{
    static readonly Dictionary<string, string> Open = new(StringComparer.OrdinalIgnoreCase);
    static Stream _out = Stream.Null;

    public static int Run()
    {
        using var input = Console.OpenStandardInput(); _out = Console.OpenStandardOutput();
        while (Read(input) is { } m)
        {
            string method = m["method"]?.GetValue<string>() ?? ""; var id = m["id"]; var p = m["params"]; JsonNode? result = null;
            if (method == "exit") return 0;
            try
            {
                switch (method)
                {
                    case "initialize":
                        result = new JsonObject { ["capabilities"] = new JsonObject { ["textDocumentSync"] = new JsonObject { ["openClose"] = true, ["change"] = 1, ["save"] = true }, ["codeLensProvider"] = new JsonObject(), ["hoverProvider"] = true, ["codeActionProvider"] = true }, ["serverInfo"] = new JsonObject { ["name"] = "forebill" } }; break;
                    case "textDocument/didOpen": Open[File(p!["textDocument"]!["uri"]!)] = p["textDocument"]!["text"]!.GetValue<string>(); Problems(File(p["textDocument"]!["uri"]!)); break;
                    case "textDocument/didChange": Open[File(p!["textDocument"]!["uri"]!)] = p["contentChanges"]!.AsArray()[^1]!["text"]!.GetValue<string>(); break;
                    case "textDocument/didSave": Problems(File(p!["textDocument"]!["uri"]!)); break;
                    case "textDocument/didClose": Open.Remove(File(p!["textDocument"]!["uri"]!)); break;
                    case "textDocument/codeLens": result = Lenses(File(p!["textDocument"]!["uri"]!)); break;
                    case "textDocument/hover": result = Hover(File(p!["textDocument"]!["uri"]!), p["position"]!["line"]!.GetValue<int>()); break;
                    case "textDocument/codeAction": result = Actions(File(p!["textDocument"]!["uri"]!), p["range"]!["start"]!["line"]!.GetValue<int>(), p["range"]!["end"]!["line"]!.GetValue<int>()); break;
                }
            }
            // Half-typed code is normal in an editor. The last good answer stays on screen.
            catch (Exception e) when (e is Hcl.HclException or UserError or IOException or UnauthorizedAccessException or ArgumentException or FormatException or NullReferenceException or InvalidOperationException) { Console.Error.WriteLine(e.Message); }
            if (id is not null) Write(new() { ["jsonrpc"] = "2.0", ["id"] = id.DeepClone(), ["result"] = result });
        }
        return 0;
    }

    static string File(JsonNode uri) => Path.GetFullPath(new Uri(Uri.UnescapeDataString(uri.GetValue<string>())).LocalPath.TrimStart('/') is var w && OperatingSystem.IsWindows() ? w : new Uri(uri.GetValue<string>()).LocalPath);

    static (Session S, string Name, Estimate E)? Price(string file)
    {
        string dir = Path.GetDirectoryName(file)!; if (file.EndsWith(".hcl") && !file.EndsWith("terragrunt.hcl")) return null;
        var o = new Options(); var config = Session.Settings(dir, o); string region = config.DefaultRegion ?? "us-east-1"; var files = Files.Read(dir);
        foreach (var (path, text) in Open) { string rel = Path.GetRelativePath(dir, path).Replace('\\', '/'); if (files.ContainsKey(rel)) files[rel] = text; }
        var project = Source.Load(files, region); Report.Use(config); var e = Estimator.Run(project, config);
        return (new(dir, project, files, config, region, e), Path.GetFileName(file), e);
    }

    static JsonObject Line(int line) => Range(line, 0, line, 1000);
    static JsonObject Range(int l1, int c1, int l2, int c2) => new() { ["start"] = new JsonObject { ["line"] = l1, ["character"] = c1 }, ["end"] = new JsonObject { ["line"] = l2, ["character"] = c2 } };
    static JsonObject Range(string text, int start, int end)
    {
        (int, int) At(int i) { int line = 0, from = 0; for (int k = 0; k < i; k++) if (text[k] == '\n') { line++; from = k + 1; } return (line, i - from); }
        var (a, b) = At(start); var (c, d) = At(end); return Range(a, b, c, d);
    }

    static JsonArray Lenses(string file)
    {
        var list = new JsonArray(); if (Price(file) is not { } p) return list;
        foreach (var g in p.E.Resources.Where(r => r.State != State.Free && r.Resource.Where?.File == p.Name).GroupBy(r => r.Resource.Where!.Value.Line))
        {
            var sum = g.Aggregate(default(Money), (a, r) => a + r.Total); int n = g.Count();
            string title = g.First().State == State.NotPriced ? "no price: " + g.First().Reason : $"{Report.Usd(sum.Expected)} a month{(sum.Low == sum.High ? "" : $" ({Report.Range(sum)})")}{(n > 1 ? $" for {n}" : "")}";
            list.Add(new JsonObject { ["range"] = Range(g.Key - 1, 0, g.Key - 1, 0), ["command"] = new JsonObject { ["title"] = title, ["command"] = "" } });
        }
        return list;
    }

    static JsonNode? Hover(string file, int line)
    {
        if (Price(file) is not { } p || p.E.Resources.FirstOrDefault(r => r.Resource.Where is { } w && w.File == p.Name && w.Line == line + 1) is not { Lines.Count: > 0 } r) return null;
        var b = new StringBuilder($"**{Report.Usd(r.Total.Expected)} a month**\n\n");
        foreach (var l in r.Lines) b.Append($"- {l.Name}: {Report.Amount(l.Quantity)} {l.Unit} at {Report.UnitPrice(l.Price.First)} = {Report.Range(l.Cost)} ({Report.BasisName(l.Basis)})\n");
        foreach (var n in r.Notes) b.Append($"\n{n}\n");
        return new JsonObject { ["contents"] = new JsonObject { ["kind"] = "markdown", ["value"] = b.ToString() } };
    }

    static JsonArray Actions(string file, int from, int to)
    {
        var list = new JsonArray(); if (Price(file) is not { } p) return list;
        foreach (var f in Fixes.Find(p.E, p.S.Config, p.S.Files).Concat(Fixes.Improve(p.E, p.S.Config, p.S.Files)).Where(f => f.Edits.Count > 0 && f.Edits.All(e => p.S.Files?.ContainsKey(e.File) == true)))
        {
            var where = p.E.Project.Resources.FirstOrDefault(r => r.Declaration == f.Address)?.Where; if (where?.File != p.Name) continue;
            if (!f.Edits.Any(e => e.File == p.Name && e.Line - 1 >= from && e.Line - 1 <= to) && !(where.Value.Line - 1 >= from && where.Value.Line - 1 <= to)) continue;
            var changes = new JsonObject();
            foreach (var g in f.Edits.GroupBy(e => e.File)) changes[new Uri(Path.GetFullPath(Path.Combine(p.S.Path, g.Key))).AbsoluteUri] = new JsonArray([.. g.Select(e => (JsonNode)new JsonObject { ["range"] = Range(p.S.Files![e.File], e.Start, e.End), ["newText"] = e.New })]);
            list.Add(new JsonObject { ["title"] = $"{f.Title}: {Report.Effect(f)} ({f.Risk.ToString().ToLowerInvariant()})", ["kind"] = "quickfix", ["edit"] = new JsonObject { ["changes"] = changes } });
        }
        return list;
    }

    static void Problems(string file)
    {
        if (Price(file) is not { } p) return;
        var list = new JsonArray();
        foreach (var v in Policy.Check(p.E, p.S.Config, null, Fixes.Find(p.E, p.S.Config, p.S.Files), p.S.Files))
            if (v.Address is not null && p.E.Project.Resources.First(r => r.Address == v.Address).Where is { } w && w.File == p.Name) list.Add(new JsonObject { ["range"] = Line(Math.Max(0, w.Line - 1)), ["severity"] = v.Blocks ? 1 : 2, ["source"] = "forebill", ["code"] = v.Rule, ["message"] = v.Message });
        Write(new() { ["jsonrpc"] = "2.0", ["method"] = "textDocument/publishDiagnostics", ["params"] = new JsonObject { ["uri"] = new Uri(file).AbsoluteUri, ["diagnostics"] = list } });
    }

    static JsonObject? Read(Stream s)
    {
        int length = 0; var line = new StringBuilder();
        while (true)
        {
            int c = s.ReadByte(); if (c < 0) return null;
            if (c == '\n') { string h = line.ToString().Trim(); line.Clear(); if (h == "") break; if (h.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)) length = int.Parse(h[15..]); }
            else line.Append((char)c);
        }
        if (length is <= 0 or > 50_000_000) return null;
        var b = new byte[length]; s.ReadExactly(b); return JsonNode.Parse(b) as JsonObject;
    }

    static void Write(JsonObject m) { var b = Encoding.UTF8.GetBytes(m.ToJsonString()); _out.Write(Encoding.ASCII.GetBytes($"Content-Length: {b.Length}\r\n\r\n")); _out.Write(b); _out.Flush(); }
}
