using System.Text.Json;
using System.Text.Json.Nodes;
using Forebill.Estimation;
using Forebill.Pricing;

namespace Forebill.Cli;

/// <summary>Model Context Protocol over standard input and output, one JSON message on each line. The tools only read files.</summary>
static class Mcp
{
    static JsonObject Tool(string name, string about, params (string Name, string Type, string About, bool Required)[] input) => new()
    {
        ["name"] = name, ["description"] = about, ["annotations"] = new JsonObject { ["readOnlyHint"] = true, ["openWorldHint"] = false },
        ["inputSchema"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject(input.Select(i => KeyValuePair.Create<string, JsonNode?>(i.Name, new JsonObject { ["type"] = i.Type, ["description"] = i.About }))), ["required"] = new JsonArray([.. input.Where(i => i.Required).Select(i => (JsonNode)i.Name)]) },
    };
    static readonly (string, string, string, bool) PathInput = ("path", "string", "Folder with infrastructure code, or a plan, state or template file", true);
    static readonly JsonArray Tools =
    [
        Tool("estimate", "Monthly cost of infrastructure code, with low, expected and high amounts, savings and broken rules. Use it after writing or changing Terraform, CloudFormation, Kubernetes or similar code.", PathInput, ("details", "boolean", "Show every price line with its SKU", false)),
        Tool("diff", "What a change does to the monthly cost.", ("old", "string", "The old folder", true), ("new", "string", "The new folder", true)),
        Tool("savings", "Cheaper settings for infrastructure code, with the exact edit and the risk of each.", PathInput),
        Tool("review", "What to improve besides the price: speed, network, interface, reliability, logs, security and delivery, with the exact edit, the risk and the cost of each. Use it after writing or changing infrastructure code, pipelines, Dockerfiles or web pages.", PathInput, ("area", "string", "all, cost, speed, network, interface, reliability, logs, security or delivery. Default: all", false), ("since", "string", "A git commit or branch. Shows only what changed since then: problems that were added and solved", false)),
        Tool("what_first", "The most serious problems first, in the order that the checks and the earlier decisions of this project give. Use it when the user asks where to start.", PathInput, ("count", "number", "How many. Default: 5", false)),
        Tool("ready_to_release", "Eight questions before a release, such as whether data comes back after a mistake, answered from the code. What the code does not show is said to be unknown. Do not call something ready when an answer is no.", PathInput),
        Tool("work_steps", "Everything that can be improved, divided into steps that fit into one pull request each, with the command that writes each step.", PathInput),
        Tool("describe_change", "The facts about a change since a commit: files, resources, cost, problems that were added and solved. Use it to write the text of a pull request, and add nothing that is not in the facts.", PathInput, ("since", "string", "A git commit or branch", true)),
        Tool("release_plan", "How to release what changed since a commit: what to prepare, the order of migrations and program, what to watch, and whether there is a way back. Give since the version that runs now.", PathInput, ("since", "string", "A git commit, tag or branch", true)),
        Tool("problem_age", "Since when each open problem is there, and which commit brought it, oldest first.", PathInput, ("count", "number", "How many commits to read. Default: 50", false)),
        Tool("impact", "What stops when one part of the system stops, from the connections that the code names. Without part it lists all parts, with the ones that most others need first.", PathInput, ("part", "string", "An address such as aws_db_instance.orders, or the name of a service", false)),
        Tool("suspect_changes", "A part stopped: the last commits to it, to everything it needs and to the rules around it, newest first. Use it before guessing at the cause.", PathInput, ("part", "string", "An address such as aws_db_instance.orders, or the name of a service", true), ("since", "string", "A commit that still worked", false), ("count", "number", "How many commits. Default: 10", false)),
        Tool("what_to_promise", "How much uptime the provider promises for all parts together, what would raise it, and how much data can be lost. The numbers come from the agreements of AWS and from the code.", PathInput),
        Tool("compare_environments", "What differs between two environments that should behave the same, such as staging and production. Use it when something works in one and not in the other.", ("old", "string", "Folder of the first environment", true), ("new", "string", "Folder of the second environment", true)),
        Tool("introduction", "A page for somebody new: the parts of the system, how to start it, how a change gets out and what to be careful with. Read it first in an unknown project.", PathInput),
        Tool("runbook", "A page for the night when something stops: where to look and in which order, with commands that only look, and how each part comes back.", PathInput),
        Tool("progress", "The number of open problems in each of the last commits.", PathInput, ("count", "number", "How many commits. Default: 10", false)),
        Tool("fit_budget", "The least risky changes that bring the code under a monthly budget.", PathInput, ("budget", "number", "US dollars a month", true)),
        Tool("find_price", "List prices with their SKU. Use it before choosing a machine or service instead of remembering a price.", ("text", "string", "Part of a price key, such as m7g.large, az/postgres or gcp/vm/e2", true), ("region", "string", "Such as us-east-1, westeurope or us-central1", true)),
        Tool("compare_regions", "The cost of the same project in other regions.", PathInput),
        Tool("try_values", "Prices other values for one setting without changing the code. Use it to choose a size.", PathInput, ("set", "string", "Such as aws_instance.web.instance_type=m7g.large,m7i.large", true)),
        Tool("forecast", "The bill of each of the next 12 months, with known price rises.", PathInput, ("growth", "number", "Growth of the traffic in percent a month", false)),
        Tool("limits", "The highest monthly bill that the code allows, and the parts without a limit.", PathInput),
    ];

    public static async Task<int> Run()
    {
        using var input = new StreamReader(Console.OpenStandardInput()); using var output = new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true, NewLine = "\n" };
        while (await input.ReadLineAsync() is { } line)
        {
            if (line.Trim() == "") continue;
            JsonNode? id = null; JsonObject answer = new() { ["jsonrpc"] = "2.0" };
            try
            {
                var q = JsonNode.Parse(line) as JsonObject ?? throw new JsonException("not an object"); id = q["id"]?.DeepClone(); string method = q["method"]?.GetValue<string>() ?? "";
                if (id is null) continue;
                JsonNode? result = method switch
                {
                    "initialize" => new JsonObject { ["protocolVersion"] = q["params"]?["protocolVersion"]?.GetValue<string>() ?? "2025-06-18", ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() }, ["serverInfo"] = new JsonObject { ["name"] = "forebill", ["version"] = typeof(Mcp).Assembly.GetName().Version?.ToString(3) } },
                    "ping" => new JsonObject(), "tools/list" => new JsonObject { ["tools"] = Tools.DeepClone() },
                    "tools/call" => Call(q["params"]?["name"]?.GetValue<string>() ?? "", q["params"]?["arguments"] as JsonObject ?? []), _ => null,
                };
                if (result is null) answer["error"] = new JsonObject { ["code"] = -32601, ["message"] = $"unknown method {method}" }; else answer["result"] = result;
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException) { answer["error"] = new JsonObject { ["code"] = -32700, ["message"] = "the message could not be read" }; }
            answer["id"] = id; await output.WriteLineAsync(answer.ToJsonString());
        }
        return 0;
    }

    static JsonObject Call(string name, JsonObject a)
    {
        string text; bool failed = false;
        try
        {
            string S(string k) => a[k]?.GetValue<string>() ?? throw new UserError($"{k} is missing");
            var o = new Options(); int Count(int usual) => (int)Math.Clamp(a["count"]?.GetValue<decimal>() ?? usual, 1, 100); static bool Use(Config c) { Report.Use(c); return true; }
            string Full(string path) { var s = Session.Open(path, o); Report.Use(s.Config); var f = Fixes.Find(s.Estimate, s.Config, s.Files); return Report.Text(s.Estimate, f, Policy.Check(s.Estimate, s.Config, null, f), null, a["details"]?.GetValue<bool>() ?? false); }
            text = name switch
            {
                "estimate" => Full(S("path")),
                "diff" => Diff(S("old"), S("new"), o),
                "savings" => Savings(Session.Open(S("path"), o)),
                "review" => Review(Session.Open(S("path"), o), a["area"]?.GetValue<string>() ?? "all", a["since"]?.GetValue<string>()),
                "what_first" => First(Session.Open(S("path"), o), Count(5)),
                "ready_to_release" => Session.Open(S("path"), o) is var y ? Ready.Of(All(y), y.Estimate, y.Config, y.Files).Text() : "",
                "work_steps" => Session.Open(S("path"), o) is var w ? Piece.Text(Piece.Of(All(w), w.Path, Habits.Of(Journal.Checks(w.Path), w.Config))) : "",
                "describe_change" => Session.Open(S("path"), o) is var c ? Use(c.Config) ? string.Join("\n", History.Since(c, S("since")) is { Facts.Count: > 0 } t2 ? t2.Facts.Append($"Look at this first: {t2.Watch}") : ["Nothing changed in the files that Forebill reads."]) : "" : "",
                "release_plan" => Session.Open(S("path"), o) is var z && Use(z.Config) ? History.Release(z, S("since")).Text() : "",
                "problem_age" => Session.Open(S("path"), o) is var g ? string.Join("\n", History.Ages(g.Path, Count(50), g.Region, g.Config).List.Select(x => $"{(x.Came is { } c2 ? $"{c2.Date} {c2.Commit} ({c2.Subject})" : "older than what was read")}: {x.Fix.Title} ({x.Fix.Address}){(Fixes.Serious(x.Fix) ? ", serious" : "")}").DefaultIfEmpty("No problem is open in the last commit.")) : "",
                "impact" => Session.Open(S("path"), o) is var j && Map.Of(j.Project, j.Files) is var map && (a["part"]?.GetValue<string>() ?? "") is var part ? part == "" ? string.Join("\n", map.Ranked(Fixes.Improve(j.Estimate, j.Config, j.Files)).Select(x => $"{Map.Plain(x.Part.Name)}: needed by {x.Users}{(x.Weak.Count > 0 ? $", weak: {string.Join(", ", x.Weak.Select(f => f.Check))}" : "")}").DefaultIfEmpty("The code names no parts of a system.")) : map.Find(part) is { } hit ? map.Text(hit.Name, Fixes.Improve(j.Estimate, j.Config, j.Files)) : $"{part} is not one part of this project." : "",
                "suspect_changes" => Trail.Suspect(Session.Open(S("path"), o), S("part"), a["since"]?.GetValue<string>(), Count(10), false).Result,
                "what_to_promise" => Session.Open(S("path"), o) is var pr ? Promise.Of(pr.Project, pr.Files).Text() : "",
                "compare_environments" => Session.Open(S("old"), o) is var ea && Session.Open(S("new"), o) is var eb ? Twins.Of(S("old"), ea.Project, ea.Files, S("new"), eb.Project, eb.Files).Text() : "",
                "introduction" => Session.Open(S("path"), o) is var tr ? Tour.Make(Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(tr.Path))), Map.Of(tr.Project, tr.Files), Fixes.Improve(tr.Estimate, tr.Config, tr.Files), tr.Files, false).Result : "",
                "runbook" => Session.Open(S("path"), o) is var k ? Runbook.Make(Map.Of(k.Project, k.Files), Fixes.Improve(k.Estimate, k.Config, k.Files), false).Result : "",
                "progress" => Session.Open(S("path"), o) is var h ? string.Join("\n", History.Problems(h.Path, Count(10), h.Region, h.Config).Select(q => $"{q.Commit} {q.Date}: {q.Open.Count} open, {q.Open.Count(Fixes.Serious)} serious{(q.Change is { } d ? $", {d.Added.Count} added, {d.Solved.Count} solved" : "")}")) : "",
                "fit_budget" => Fit(Session.Open(S("path"), o), a["budget"]?.GetValue<decimal>() ?? throw new UserError("budget is missing")),
                "find_price" => PriceBook.ForRegion(S("region")) is { } b ? string.Join("\n", b.All.Where(p => p.Key.Contains(S("text"), StringComparison.OrdinalIgnoreCase)).OrderBy(p => p.Key).Take(40).Select(p => $"{p.Key}: ${p.First} (SKU {p.Sku})").Append($"Published {b.Published}. For each unit: hour, GB-month or request.")) : throw new UserError($"there are no prices for {S("region")}. Shipped regions: {string.Join(", ", PriceBook.ShippedRegions)}"),
                "compare_regions" => string.Join("\n", Analysis.Regions(Session.Open(S("path"), o).Project, new Config(), Region.All()).Select(r => $"{r.Region}: {Report.Usd(r.Total.Expected)}{(r.Missing > 0 ? $", {r.Missing} resources without a price" : "")}")),
                "try_values" => Session.Open(S("path"), o) is var t ? $"now: {Report.Usd(t.Estimate.Total.Expected)} a month\n" + string.Join("\n", Analysis.Try(t.Project, t.Config, [S("set")]).Select(x => $"{x.Label}: {Report.Usd(x.Estimate.Total.Expected)} a month{(x.Estimate.NotPriced.Count() > t.Estimate.NotPriced.Count() ? ", but it has no price" : "")}")) : "",
                "forecast" => Session.Open(S("path"), o) is var m ? string.Join("\n", Analysis.Forecast(m.Project, m.Config, 12, Math.Clamp(a["growth"]?.GetValue<decimal>() ?? 0, 0, 1000)).Select(x => $"{x.First:yyyy-MM}: {Report.Usd(x.Total)}{(x.Events.Count > 0 ? ". " + string.Join("; ", x.Events) : "")}")) : "",
                "limits" => Limits(Session.Open(S("path"), o)), _ => throw new UserError($"unknown tool {name}"),
            };
        }
        catch (Exception e) when (e is UserError or IOException or UnauthorizedAccessException or ArgumentException or FormatException or Hcl.HclException or InvalidOperationException) { text = e.Message; failed = true; }
        return new() { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }), ["isError"] = failed };
    }

    static string Diff(string old, string now, Options o) { var s = Session.Open(now, o); Report.Use(s.Config); var d = Comparison.Of(Estimator.Run(Files.Load(old, s.Region, []).Project, s.Config), s.Estimate); return Report.Text(s.Estimate, [], Policy.Check(s.Estimate, s.Config, d), d, false); }
    static List<Fix> All(Session s) { Report.Use(s.Config); return [.. Fixes.Improve(s.Estimate, s.Config, s.Files), .. Fixes.Find(s.Estimate, s.Config, s.Files)]; }
    static string First(Session s, int count) { var all = All(s); return all.Count == 0 ? "Nothing to improve was found." : string.Join("\n", Brief.Rank(all, Habits.Of(Journal.Checks(s.Path), s.Config)).Take(count).Select((f, i) => $"{i + 1}. {f.Title} ({f.Address}, check {f.Check}, {f.Area.ToString().ToLowerInvariant()}). {f.Why} {(f.Edits.Count > 0 ? "Forebill can write this change" : f.Manual)}.")) + $"\n{all.Count} in all."; }
    static string One(Fix f) => $"{Report.Usd(f.Saving.Expected)} a month, {f.Address}: {f.Title} [{f.Risk.ToString().ToLowerInvariant()}]. {f.Why} {string.Join("; ", f.Edits.Select(e => $"{e.File}:{e.Line} {(e.Old == "" ? "add" : e.Old + " ->")} {e.New.Trim()}"))}{f.Manual}";
    static string Savings(Session s) => Fixes.Find(s.Estimate, s.Config, s.Files) is { Count: > 0 } f ? string.Join("\n", f.Select(One)) : "Nothing cheaper was found.";
    static string Review(Session s, string name, string? since)
    {
        if (!Fixes.TryArea(name, out var area)) throw new UserError($"there is no area {name}"); Report.Use(s.Config); s.Config.WholeHistory = since is not null;
        var all = Fixes.Improve(s.Estimate, s.Config, s.Files).Concat(Fixes.Find(s.Estimate, s.Config, s.Files)).Where(f => area is null || f.Area == area).ToList();
        string text = "";
        if (since is not null)
        {
            var old = History.Load(s.Path, since, s.Region); var was = Estimator.Run(old.Project, s.Config);
            var drift = Drift.Of([.. Fixes.Improve(was, s.Config, old.Files).Concat(Fixes.Find(was, s.Config, old.Files)).Where(f => area is null || f.Area == area)], all); all = drift.Added; text = Report.Change(drift);
        }
        else text = Report.Review(all);
        // An assistant gets the whole text of each edit, so that it can write it.
        return text + string.Concat(all.SelectMany(f => f.Edits).Where(e => e.New.Trim().Contains('\n')).Select(e => $"\n{e.File}:{e.Line} add:\n{e.New.Trim()}\n"));
    }
    static string Fit(Session s, decimal budget) { var r = Analysis.Fit(s.Estimate, s.Config, budget, s.Files); return $"{Report.Usd(r.Before)} -> {Report.Usd(r.After)} a month. {(r.Reached ? "The budget is met." : "The budget is not met.")}\n{string.Join("\n", r.Steps.Select(One))}"; }
    static string Limits(Session s) { var (most, items) = Analysis.Exposure(s.Estimate); return $"At most {Report.Usd(most)} a month for the parts with a limit.\n" + string.Join("\n", items.Select(i => $"{i.Address}, {i.Name}: {(i.Most is { } m ? Report.Usd(m) : "no limit")}. {i.Why}")); }
}
