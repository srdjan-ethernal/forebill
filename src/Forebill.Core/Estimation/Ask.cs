using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Forebill.Estimation;

public sealed class NoModelException(string message) : Exception(message);

/// <summary>
/// Turns a question into one Forebill command with two language models. A general model sorts the question into an area. Questions about
/// money go on to the Forebill model, which chooses the command. The models only choose: checks find the problems and every amount comes
/// from the price books. System must stay the same as the text that the Forebill model was trained with.
/// </summary>
public static class Ask
{
    const string System = """
        You turn a question about cloud costs into one Forebill command. Answer with one line of JSON and nothing else.
        {"command":"estimate"} cost of the project, or what costs the most
        {"command":"savings"} ways to pay less, without an amount
        {"command":"fit","budget":N} get under N US dollars a month
        {"command":"try","set":"<address>.<setting>=<value>[,<value>]"} cost with other values of one setting
        {"command":"forecast","growth":N} coming months, traffic grows N percent a month, 0 if not said
        {"command":"regions"} the same project in other regions
        {"command":"limits"} the highest possible bill
        {"command":"prices","text":"<type>","region":"<region>"} list price of one type, project region if not said
        {"command":"ask","about":"resource|value|budget"} something needed is missing or fits more than one resource
        {"command":"none"} anything else
        Never state a price yourself.
        """;

    /// <summary>For the general model. The same text is measured in route.py of the model project.</summary>
    const string Route = """
        Sort a question from someone who runs software in the cloud. Answer with JSON.
        money: the bill, prices, budget, savings, waste, trimming. Also every order to change the size, type, number or memory of a named machine, database or node group, such as "double the workers" or "run 3 of api", because the answer is what that costs
        speed: slow answers, bottlenecks, load, more visitors, scaling by itself
        network: routes, connections, private paths, latency between machines, VPC, TLS
        interface: web pages and the website as visitors see it, the browser, phones, images, front end, page load
        reliability: outages, backups, data loss, restore, deletion, uptime
        logs: monitoring, alarms, dashboards, flying blind, finding out that something broke
        security: attackers, locking down, open ports, encryption, audits, access
        delivery: pipelines, workflows, CI, builds, container images, releases, deploy steps
        everything: a check or improvement of the whole project with no topic, such as "how healthy is it" or "make this better"
        other: explain a word, draw, undo, open a pull request, write code, small talk
        If one topic fits, choose it and not everything.
        """;

    static readonly Dictionary<string, string[]> Settings = new()
    {
        ["aws_instance"] = ["instance_type", "root_block_device.volume_type", "root_block_device.volume_size"], ["aws_launch_template"] = ["instance_type"], ["aws_autoscaling_group"] = ["min_size", "desired_capacity", "max_size"],
        ["aws_db_instance"] = ["engine", "engine_version", "instance_class", "allocated_storage", "storage_type", "multi_az"], ["aws_ebs_volume"] = ["type", "size"], ["aws_elasticache_replication_group"] = ["node_type", "num_cache_clusters"],
        ["aws_eks_node_group"] = ["instance_types", "scaling_config.min_size", "scaling_config.desired_size", "scaling_config.max_size"], ["aws_lambda_function"] = ["memory_size"], ["aws_lb"] = ["load_balancer_type"],
    };

    public static string Describe(Estimate e, string fallback)
    {
        string region = e.Project.Resources.GroupBy(r => r.Region).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key ?? fallback; var text = $"Region: {region}";
        foreach (var g in e.Resources.GroupBy(r => r.Resource.Declaration))
        {
            var r = g.First().Resource; var shown = new List<string>();
            foreach (var path in Settings.GetValueOrDefault(r.Type, [])) if (Show(r.Get(path) ?? r.Get(path.Replace(".", ".0."))) is { } v) shown.Add($"{path}={v}");
            text += $"\n{g.Key} | {string.Join(' ', shown)} | ${g.Sum(x => x.Total.Expected).ToString("F0", CultureInfo.InvariantCulture)}";
        }
        return text;
    }

    static string? Show(object? v) => v switch
    {
        null or Forebill.Hcl.Unknown => null, bool b => b ? "true" : "false", string t => t, List<object?> l => "[" + string.Join(", ", l.Select(x => $"'{Show(x)}'")) + "]", IFormattable f => f.ToString("0.####", CultureInfo.InvariantCulture), _ => null,
    };

    static JsonObject Schema()
    {
        JsonObject One(string name, params (string Key, string Type)[] keys) => new()
        {
            ["type"] = "object", ["properties"] = new JsonObject([new("command", new JsonObject { ["const"] = name }), .. keys.Select(k => KeyValuePair.Create<string, JsonNode?>(k.Key, new JsonObject { ["type"] = k.Type }))]),
            ["required"] = new JsonArray([(JsonNode)"command", .. keys.Select(k => (JsonNode)k.Key)]), ["additionalProperties"] = false,
        };
        return new() { ["type"] = "object", ["oneOf"] = new JsonArray(One("estimate"), One("savings"), One("fit", ("budget", "number")), One("try", ("set", "string")), One("forecast", ("growth", "number")), One("regions"), One("limits"), One("prices", ("text", "string"), ("region", "string")), One("ask", ("about", "string")), One("none")) };
    }

    const string Money = @"(?<![\w.])[$€]?\d|\b(?:db\.|cache\.)?[a-z]{1,4}\d+[a-z]{0,4}(?:\.\w+)?\b(?<!\bs3)(?<!\bec2)(?<!\bhttp2)(?<!\bhttp3)(?<!\bipv4)(?<!\bipv6)|\b(?:three|four|five|six|seven|eight|nine|ten|twelve|doubl\w+|tripl\w+|halve\w*|twice|tenth|regions?|frankfurt|ireland|dublin|virginia|ohio|oregon|stockholm|london|paris|europe)\b";
    static readonly string[] Kinds = ["money", "speed", "network", "interface", "reliability", "logs", "security", "delivery", "everything", "other"];
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(2) };
    static string Own => Environment.GetEnvironmentVariable("FOREBILL_MODEL") ?? "http://127.0.0.1:8080";
    internal static string General => Environment.GetEnvironmentVariable("FOREBILL_GENERAL_MODEL") ?? "http://127.0.0.1:8081";

    /// <summary>The command line that answers the question, or a text for the person when there is none.</summary>
    public static async Task<(string[]? Command, string? Say)> Choose(string path, string context, string question, HttpClient? client = null)
    {
        // An amount, a number, a machine type or a region is always about money. The same rule is in route.py.
        if (!Regex.IsMatch(question, Money, RegexOptions.IgnoreCase))
        {
            string kind = "";
            try { kind = (JsonNode.Parse(await Complete(General, Route, $"Question: {question}", new() { ["type"] = "object", ["properties"] = new JsonObject { ["about"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. Kinds.Select(k => (JsonNode)k)]) } }, ["required"] = new JsonArray("about"), ["additionalProperties"] = false }, client)) as JsonObject)?["about"]?.GetValue<string>() ?? ""; }
            // Without the general model, questions about money still work.
            catch (Exception e) when (e is HttpRequestException or JsonException or InvalidOperationException or TaskCanceledException) { }
            if (kind == "everything") return (["review", path, "--area", "all"], null);
            if (Kinds.Contains(kind) && kind is not ("money" or "other")) return (["review", path, "--area", kind], null);
        }
        string text;
        try { text = await Complete(Own, System, $"{context}\n\nQuestion: {question}", Schema(), client); }
        catch (HttpRequestException e) { throw new NoModelException($"the model at {Own} does not answer ({e.Message}). Start llama-server with the Forebill model, or set FOREBILL_MODEL"); }
        try { return Read(path, JsonNode.Parse(text) as JsonObject ?? []); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { return (null, "The model gave no usable answer. Ask in other words."); }
    }

    /// <summary>A sentence or two about a list of facts, or nothing: when no model runs, or when it names what the facts do not.</summary>
    internal static async Task<string> Say(string task, string given, HttpClient? client, int most = 360)
    {
        try
        {
            var schema = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["say"] = new JsonObject { ["type"] = "string", ["maxLength"] = most } }, ["required"] = new JsonArray("say"), ["additionalProperties"] = false };
            string say = Regex.Replace((JsonNode.Parse(await Complete(General, task, given, schema, client, 200)) as JsonObject)?["say"]?.GetValue<string>() ?? "", @"\s+", " ").Trim(); return Explain.Honest(say, given) ? say : "";
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidOperationException or TaskCanceledException) { return ""; }
    }

    internal static async Task<string> Complete(string server, string system, string user, JsonObject schema, HttpClient? client, int length = 120)
    {
        var body = new JsonObject
        {
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = system.ReplaceLineEndings("\n") }, new JsonObject { ["role"] = "user", ["content"] = user }),
            ["temperature"] = 0, ["max_tokens"] = length, ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false },
            ["response_format"] = new JsonObject { ["type"] = "json_schema", ["json_schema"] = new JsonObject { ["name"] = "command", ["schema"] = schema } },
        };
        using var answer = await (client ?? Http).PostAsync(server.TrimEnd('/') + "/v1/chat/completions", new StringContent(body.ToJsonString(), global::System.Text.Encoding.UTF8, "application/json"));
        answer.EnsureSuccessStatusCode(); return (await answer.Content.ReadFromJsonAsync<JsonNode>())?["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? "";
    }

    public static (string[]? Command, string? Say) Read(string path, JsonObject a)
    {
        string S(string k) => a[k]?.GetValue<string>() is { Length: > 0 } v && v[0] != '-' ? v : throw new FormatException(k);
        decimal N(string k) => a[k]?.GetValue<decimal>() ?? throw new FormatException(k); string T(decimal d) => d.ToString(CultureInfo.InvariantCulture);
        return S("command") switch
        {
            "estimate" => (["estimate", path], null), "savings" => (["fix", path, "--risk", "check"], null), "review" => Fixes.TryArea(S("area"), out _) ? (["review", path, "--area", S("area")], null) : throw new FormatException("area"), "regions" => (["regions", path], null), "limits" => (["limits", path], null),
            "fit" => (["fit", path, "--budget", T(N("budget"))], null), "try" => (["try", path, "--set", S("set")], null),
            "forecast" => (N("growth") > 0 ? ["forecast", path, "--growth", T(N("growth"))] : ["forecast", path], null), "prices" => (["prices", "find", S("text"), "--region", S("region")], null),
            "ask" => (null, S("about") switch { "budget" => "Which amount a month? Ask again with a number.", "value" => "Which value? Ask again with a size or a type.", _ => "More than one resource fits. Ask again with its name." }),
            _ => (null, "Forebill answers questions about the cost, speed, safety and upkeep of this project only."),
        };
    }
}
