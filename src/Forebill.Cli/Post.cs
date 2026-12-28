using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Forebill.Cli;

/// <summary>Writes the report into a pull request, or replaces the one it wrote before. Tokens come from the environment, never from arguments.</summary>
static class Post
{
    public static async Task Comment(string platform, string repo, string number, string tag, string body)
    {
        static string Env(params string[] names) => names.Select(Environment.GetEnvironmentVariable).FirstOrDefault(v => !string.IsNullOrEmpty(v)) ?? throw new UserError($"set the environment variable {names[0]}");
        if (platform == "") platform = Environment.GetEnvironmentVariable("GITHUB_ACTIONS") is not null ? "github" : Environment.GetEnvironmentVariable("GITLAB_CI") is not null ? "gitlab" : Environment.GetEnvironmentVariable("BITBUCKET_BUILD_NUMBER") is not null ? "bitbucket" : Environment.GetEnvironmentVariable("TF_BUILD") is not null ? "azure" : throw new UserError("comment needs --platform github, gitlab, bitbucket or azure");
        if (!tag.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/')) throw new UserError("--tag may only have letters, digits and - _ . /");
        string mark = $"<!-- forebill:{tag} -->"; body = mark + "\n" + body;
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(60) }; http.DefaultRequestHeaders.UserAgent.ParseAdd("forebill");
        async Task<JsonElement> Call(HttpMethod m, string url, object? data = null)
        {
            using var q = new HttpRequestMessage(m, url); if (data is not null) q.Content = new StringContent(JsonSerializer.Serialize(data), Encoding.UTF8, "application/json"); // with a length, which some proxies require
            using var a = await http.SendAsync(q); string text = await a.Content.ReadAsStringAsync();
            if (!a.IsSuccessStatusCode) throw new UserError($"{platform} answered {(int)a.StatusCode} {a.ReasonPhrase}. Check the token and its permission to write comments");
            return text == "" ? default : JsonDocument.Parse(text).RootElement.Clone();
        }
        string E(string s) => Uri.EscapeDataString(s);
        switch (platform)
        {
            case "github":
            {
                string api = Environment.GetEnvironmentVariable("GITHUB_API_URL") ?? "https://api.github.com";
                if (repo == "") repo = Env("GITHUB_REPOSITORY");
                if (number == "") number = Event("number") ?? throw new UserError("comment needs --pr <number>");
                http.DefaultRequestHeaders.Authorization = new("Bearer", Env("GITHUB_TOKEN", "GH_TOKEN")); string at = $"{api}/repos/{repo}/issues";
                for (int page = 1; page <= 20; page++)
                {
                    var list = await Call(HttpMethod.Get, $"{at}/{E(number)}/comments?per_page=100&page={page}");
                    foreach (var c in list.EnumerateArray()) if (c.GetProperty("body").GetString()?.StartsWith(mark) == true) { await Call(HttpMethod.Patch, $"{at}/comments/{c.GetProperty("id")}", new { body }); return; }
                    if (list.GetArrayLength() < 100) break;
                }
                await Call(HttpMethod.Post, $"{at}/{E(number)}/comments", new { body }); return;
            }
            case "gitlab":
            {
                string api = Environment.GetEnvironmentVariable("CI_API_V4_URL") ?? "https://gitlab.com/api/v4";
                if (repo == "") repo = Env("CI_PROJECT_ID"); if (number == "") number = Env("CI_MERGE_REQUEST_IID");
                http.DefaultRequestHeaders.Add("PRIVATE-TOKEN", Env("GITLAB_TOKEN")); string at = $"{api}/projects/{E(repo)}/merge_requests/{E(number)}/notes";
                foreach (var c in (await Call(HttpMethod.Get, at + "?per_page=100")).EnumerateArray()) if (c.GetProperty("body").GetString()?.StartsWith(mark) == true) { await Call(HttpMethod.Put, $"{at}/{c.GetProperty("id")}", new { body }); return; }
                await Call(HttpMethod.Post, at, new { body }); return;
            }
            case "bitbucket":
            {
                if (repo == "") repo = Env("BITBUCKET_REPO_FULL_NAME"); if (number == "") number = Env("BITBUCKET_PR_ID");
                http.DefaultRequestHeaders.Authorization = new("Bearer", Env("BITBUCKET_TOKEN")); string at = $"https://api.bitbucket.org/2.0/repositories/{repo}/pullrequests/{E(number)}/comments";
                // Bitbucket shows HTML comments as text, so the mark is a plain last line.
                string own = $"forebill:{tag}", text = body[(mark.Length + 1)..].Replace("<!-- forebill -->\n", "").Replace("<sub>", "").Replace("</sub>", "") + $"\n\n{own}";
                foreach (var c in (await Call(HttpMethod.Get, at + "?pagelen=100")).GetProperty("values").EnumerateArray()) if (c.GetProperty("content").GetProperty("raw").GetString()?.TrimEnd().EndsWith(own) == true && !(c.TryGetProperty("deleted", out var gone) && gone.GetBoolean())) { await Call(HttpMethod.Put, $"{at}/{c.GetProperty("id")}", new { content = new { raw = text } }); return; }
                await Call(HttpMethod.Post, at, new { content = new { raw = text } }); return;
            }
            case "azure":
            {
                string root = Env("SYSTEM_COLLECTIONURI").TrimEnd('/'), project = Env("SYSTEM_TEAMPROJECT"); if (repo == "") repo = Env("BUILD_REPOSITORY_ID"); if (number == "") number = Env("SYSTEM_PULLREQUEST_PULLREQUESTID");
                http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes(":" + Env("SYSTEM_ACCESSTOKEN")))); string at = $"{root}/{E(project)}/_apis/git/repositories/{E(repo)}/pullRequests/{E(number)}/threads";
                foreach (var t in (await Call(HttpMethod.Get, at + "?api-version=7.1")).GetProperty("value").EnumerateArray())
                    foreach (var c in t.GetProperty("comments").EnumerateArray()) if (c.TryGetProperty("content", out var x) && x.GetString()?.StartsWith(mark) == true) { await Call(HttpMethod.Patch, $"{at}/{t.GetProperty("id")}/comments/{c.GetProperty("id")}?api-version=7.1", new { content = body }); return; }
                await Call(HttpMethod.Post, at + "?api-version=7.1", new { comments = new[] { new { parentCommentId = 0, content = body, commentType = 1 } }, status = 1 }); return;
            }
            default: throw new UserError("--platform must be github, gitlab, bitbucket or azure");
        }
    }

    static string? Event(string key)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_EVENT_PATH") is not { } p || !File.Exists(p)) return null;
        using var d = JsonDocument.Parse(File.ReadAllText(p)); return d.RootElement.TryGetProperty(key, out var v) ? v.ToString() : null;
    }

    /// <summary>Slack and Teams: a webhook address from the environment.</summary>
    public static async Task Notify(string json)
    {
        string url = Environment.GetEnvironmentVariable("FOREBILL_WEBHOOK") ?? throw new UserError("set the environment variable FOREBILL_WEBHOOK to the address of your Slack or Teams webhook");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != "https") throw new UserError("the webhook address must start with https://");
        if (!u.Host.EndsWith("slack.com"))
        {
            using var d = JsonDocument.Parse(json); string text = d.RootElement.GetProperty("blocks")[0].GetProperty("text").GetProperty("text").GetString()!;
            json = JsonSerializer.Serialize(new { type = "message", attachments = new[] { new { contentType = "application/vnd.microsoft.card.adaptive", content = new { type = "AdaptiveCard", version = "1.4", body = new[] { new { type = "TextBlock", wrap = true, text = text.Replace("*", "**").Replace("\n", "\n\n") } } } } } });
        }
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) }; using var a = await http.PostAsync(u, new StringContent(json, Encoding.UTF8, "application/json"));
        if (!a.IsSuccessStatusCode) throw new UserError($"the webhook answered {(int)a.StatusCode}");
    }
}
