using System.Net;
using System.Text.Json.Nodes;
using Forebill.Estimation;
using Forebill.Loading;

namespace Forebill.Tests;

public class ChangeTests
{
    static Estimate Run(Dictionary<string, string> f) => Estimator.Run(Source.Load(f));
    static List<Fix> Find(Dictionary<string, string> f) => Fixes.Improve(Run(f), null, f);
    static List<Fix> Docker(string text, params string[] more) { var f = new Dictionary<string, string> { ["Dockerfile"] = text }; foreach (var m in more) f[m] = ""; return Find(f); }
    static string Write(string text) => Fixes.Rewrite(new Dictionary<string, string> { ["Dockerfile"] = text }, Docker(text))["Dockerfile"];

    [Theory, InlineData("\n"), InlineData("\r\n")]
    public void Writes_changes_for_a_Dockerfile(string nl)
    {
        string N(string s) => s.ReplaceLineEndings(nl); string text = N("# Shop\nFROM node:24-alpine\nWORKDIR /app\nCOPY . .\nRUN npm ci --omit=dev && npm run build\nEXPOSE 3000\nCMD node server.js\n");
        Assert.Equal(["image-context", "image-layers", "image-stop", "image-user"], Docker(text).Select(f => f.Check).Order(StringComparer.Ordinal));
        string next = Write(text); Assert.Equal(N("# Shop\nFROM node:24-alpine\nWORKDIR /app\nCOPY package*.json ./\nRUN npm ci --omit=dev\nCOPY . .\nRUN npm run build\nEXPOSE 3000\nUSER node\nCMD [\"node\", \"server.js\"]\n"), next); Assert.DoesNotContain(Docker(next, ".dockerignore"), f => f.Edits.Count > 0);
        Assert.Contains($"COPY requirements.txt ./{nl}RUN pip install --no-cache-dir -r requirements.txt{nl}COPY . .{nl}", Write(N("FROM python:3.14\nCOPY . .\nRUN pip install --no-cache-dir -r requirements.txt\nCMD [\"python\", \"a.py\"]\n")));
        Assert.Contains("USER $APP_UID", Write("FROM mcr.microsoft.com/dotnet/aspnet:10.0\nCOPY out /app\nENTRYPOINT [\"dotnet\", \"/app/a.dll\"]"));
    }

    [Fact]
    public void Leaves_unclear_Dockerfiles_to_a_person()
    {
        const string head = "FROM node:24\nCOPY . .\n";
        foreach (var t in new[] { "FROM node:24\nEXPOSE 80\nCMD [\"node\", \"a.js\"]\n", "FROM ruby:3.4\nCMD [\"ruby\", \"a.rb\"]\n", head + "RUN <<EOF\nnpm ci\nEOF\nCMD node a.js\n" }) Assert.Empty(Docker(t).Single(f => f.Check == "image-user").Edits);
        foreach (var t in new[] { head + "RUN npm ci && \\\n  npm run build\n", head + "ENV A=1\nRUN npm ci\n", head + "RUN pnpm install\n" }) Assert.Empty(Docker(t).Single(f => f.Check == "image-layers").Edits);
        foreach (var t in new[] { "FROM a:1\nCMD node a.js && echo $X\n", "FROM a:1\nCMD A=1 node a.js\n", "FROM a:1\nENTRYPOINT [\"/run\"]\nCMD start\n", "FROM a:1\nCMD [\"node\"]\n" }) Assert.DoesNotContain(Docker(t), f => f.Check == "image-stop");
        Assert.DoesNotContain(Docker(head, ".dockerignore"), f => f.Check == "image-context"); Assert.DoesNotContain(Docker(head, "Dockerfile.dockerignore"), f => f.Check == "image-context");
        Assert.Contains(Docker(head, "other/.dockerignore"), f => f.Check == "image-context"); Assert.DoesNotContain(Docker("FROM a:1\nCOPY --from=b . .\nCOPY src /app\n"), f => f.Check == "image-context");
    }

    sealed class Model(string? answer) : HttpMessageHandler
    {
        public string Sent = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c)
        {
            Sent = await r.Content!.ReadAsStringAsync(c); if (answer is null) throw new HttpRequestException("off");
            return new(HttpStatusCode.OK) { Content = new StringContent(new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["content"] = answer } }) }.ToJsonString()) };
        }
    }

    [Fact]
    public async Task Tells_what_a_change_does_and_nothing_else()
    {
        const string disk = "provider \"aws\" { region = \"us-east-1\" }\nresource \"aws_ebs_volume\" \"a\" {\n  availability_zone = \"us-east-1a\"\n  size = 100\n  type = \"gp3\"\n}\n";
        var old = new Dictionary<string, string> { ["main.tf"] = disk }; var now = new Dictionary<string, string> { ["main.tf"] = disk + disk.Split('\n', 2)[1].Replace("\"a\"", "\"b\""), ["compose.yml"] = "services:\n  db:\n    image: x:1\n    ports: [\"5432:5432\"]\n" };
        var diff = Comparison.Of(Run(old), Run(now)); var tell = Tell.Compare(diff, Drift.Of(Find(old), Find(now)), old, now);
        Assert.Contains("2 files", tell.Summary); Assert.Contains("adds 1 resource", tell.Summary); Assert.Contains("goes up by $8", tell.Summary); Assert.Contains(tell.Facts, f => f == "New: aws_ebs_volume.b"); Assert.Contains("database port", tell.Watch);
        static string Say(string s, string w) => new JsonObject { ["summary"] = s, ["watch"] = w }.ToJsonString(); const string fine = "The project gets a second disk, and a database is added.", look = "The database can be reached from outside.";
        var m = new Model(Say(fine, look)); var good = await tell.InWords(new HttpClient(m)); Assert.True(good.ByModel); Assert.Equal((fine, look), (good.Summary, good.Watch)); Assert.Contains("aws_ebs_volume.b", m.Sent); Assert.Contains("language model on this computer wrote", good.Text());
        // Each part is checked alone. A new problem cannot be talked away, and an amount must be among the facts.
        var half = await tell.InWords(new HttpClient(new Model(Say(fine, "Nothing stands out in this change.")))); Assert.Equal((fine, tell.Watch), (half.Summary, half.Watch));
        half = await tell.InWords(new HttpClient(new Model(Say("The bill goes up by $5,000 a month.", look)))); Assert.Equal((tell.Summary, look), (half.Summary, half.Watch));
        foreach (var bad in new[] { null, "x", "[]", "{}" }) Assert.False((await tell.InWords(new HttpClient(new Model(bad)))).ByModel);
        var same = Tell.Compare(Comparison.Of(Run(old), Run(old)), Drift.Of([], []), old, old); Assert.Empty(same.Facts); Assert.Contains("Nothing changed", (await same.InWords(new HttpClient(m))).Text());
    }

    [Fact]
    public void Earlier_decisions_change_the_order()
    {
        var c = Config.Parse(string.Concat(Enumerable.Range(0, 3).Select(i => $"ignore \"f{i}\" {{\n  rule = \"open-port\"\n  reason = \"because\"\n}}\n"))); var h = Habits.Of(["image-tag", "image-tag", "restart-policy"], c);
        Assert.Equal((-1, 1, 0, 0), (h.Lean("image-tag"), h.Lean("open-port"), h.Lean("restart-policy"), h.Lean("memory-limit"))); Assert.Equal("", Habits.None.Tips()); Assert.Contains("2 times", h.Say("image-tag"));
        // The written advice is a valid setting.
        Assert.Null(Config.Parse(h.Tips().Split("hcl: ")[1]).Checks.Single().Block);
        var all = Find(new() { ["compose.yml"] = "services:\n  db:\n    image: postgres\n    ports: [\"5432:5432\"]\n" }); Assert.True(Brief.Rank(all).FindIndex(f => f.Check == "open-port") < Brief.Rank(all).FindIndex(f => f.Check == "image-tag"));
        var ranked = Brief.Rank(all, h); Assert.Equal("image-tag", ranked[0].Check); Assert.True(ranked.FindIndex(f => f.Check == "open-port") > ranked.FindIndex(f => f.Check == "database-files")); Assert.Equal(all.Count, ranked.Count);
    }
}
