using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Forebill.Cli;

/// <summary>
/// Turns a question into one Forebill command with a small language model on this computer. The model only chooses the command:
/// every amount comes from the price books. The texts here must stay the same as the ones that the model was trained with.
/// </summary>
static class Ask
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

    static readonly Dictionary<string, string[]> Settings = new()
    {
        ["aws_instance"] = ["instance_type", "root_block_device.volume_type", "root_block_device.volume_size"], ["aws_launch_template"] = ["instance_type"], ["aws_autoscaling_group"] = ["min_size", "desired_capacity", "max_size"],
        ["aws_db_instance"] = ["engine", "engine_version", "instance_class", "allocated_storage", "storage_type", "multi_az"], ["aws_ebs_volume"] = ["type", "size"], ["aws_elasticache_replication_group"] = ["node_type", "num_cache_clusters"],
        ["aws_eks_node_group"] = ["instance_types", "scaling_config.min_size", "scaling_config.desired_size", "scaling_config.max_size"], ["aws_lambda_function"] = ["memory_size"], ["aws_lb"] = ["load_balancer_type"],
    };

    public static string Describe(Session s)
    {
        string region = s.Project.Resources.GroupBy(r => r.Region).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key ?? s.Region; var text = $"Region: {region}";
        foreach (var g in s.Estimate.Resources.GroupBy(r => r.Resource.Declaration))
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

    /// <summary>The command line that answers the question, or a text for the person when there is none.</summary>
    public static async Task<(string[]? Command, string? Say)> Choose(string path, string context, string question)
    {
        string server = Environment.GetEnvironmentVariable("FOREBILL_MODEL") ?? "http://127.0.0.1:8080";
        var body = new JsonObject
        {
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "system", ["content"] = System.ReplaceLineEndings("\n") }, new JsonObject { ["role"] = "user", ["content"] = $"{context}\n\nQuestion: {question}" }),
            ["temperature"] = 0, ["max_tokens"] = 120, ["chat_template_kwargs"] = new JsonObject { ["enable_thinking"] = false },
            ["response_format"] = new JsonObject { ["type"] = "json_schema", ["json_schema"] = new JsonObject { ["name"] = "command", ["schema"] = Schema() } },
        };
        string text;
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) }; using var answer = await http.PostAsync(server.TrimEnd('/') + "/v1/chat/completions", new StringContent(body.ToJsonString(), global::System.Text.Encoding.UTF8, "application/json"));
            answer.EnsureSuccessStatusCode(); text = (await answer.Content.ReadFromJsonAsync<JsonNode>())?["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? "";
        }
        catch (HttpRequestException e) { throw new UserError($"the model at {server} does not answer ({e.Message}). Start llama-server with the Forebill model, or set FOREBILL_MODEL"); }
        try { return Read(path, JsonNode.Parse(text) as JsonObject ?? []); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException) { return (null, "The model gave no usable answer. Ask in other words."); }
    }

    public static (string[]? Command, string? Say) Read(string path, JsonObject a)
    {
        string S(string k) => a[k]?.GetValue<string>() is { Length: > 0 } v && v[0] != '-' ? v : throw new FormatException(k);
        decimal N(string k) => a[k]?.GetValue<decimal>() ?? throw new FormatException(k); string T(decimal d) => d.ToString(CultureInfo.InvariantCulture);
        return S("command") switch
        {
            "estimate" => (["estimate", path], null), "savings" => (["fix", path, "--risk", "check"], null), "regions" => (["regions", path], null), "limits" => (["limits", path], null),
            "fit" => (["fit", path, "--budget", T(N("budget"))], null), "try" => (["try", path, "--set", S("set")], null),
            "forecast" => (N("growth") > 0 ? ["forecast", path, "--growth", T(N("growth"))] : ["forecast", path], null), "prices" => (["prices", "find", S("text"), "--region", S("region")], null),
            "ask" => (null, S("about") switch { "budget" => "Which amount a month? Ask again with a number.", "value" => "Which value? Ask again with a size or a type.", _ => "More than one resource fits. Ask again with its name." }),
            _ => (null, "Forebill answers questions about the cost of this project only."),
        };
    }
}
