using System.Net;
using System.Text.Json.Nodes;
using Forebill.Estimation;
using Forebill.Loading;

namespace Forebill.Tests;

public class ComposeTests
{
    static List<Fix> Find(string text, string path = "docker-compose.yml") { var f = new Dictionary<string, string> { [path] = text }; return Fixes.Improve(Estimator.Run(Source.Load(f)), null, f); }
    static string[] Of(string text, string path = "docker-compose.yml") => [.. Find(text, path).Select(f => f.Check).Order(StringComparer.Ordinal)];
    const string Bad = "# Shop\nservices:\n  web:\n    build: .\n    environment:\n      - API_TOKEN=abc-very-secret\n      - DB_PASSWORD=${DB_PASSWORD}\n    volumes: [\"/var/run/docker.sock:/var/run/docker.sock\"]\n  db:\n    image: postgres\n    ports:\n      - \"5432:5432\"\n      - 0.0.0.0:6379:6379\n      - \"8080:80\"\n";

    [Theory, InlineData("\n"), InlineData("\r\n")]
    public void Finds_problems_and_writes_what_is_clear(string nl)
    {
        string text = Bad.ReplaceLineEndings(nl); var all = Find(text); Assert.Equal(["container-logs", "database-files", "health-check", "image-tag", "memory-limit", "open-port", "pod-privileged", "restart-policy", "secret-in-code"], all.Select(f => f.Check).Order(StringComparer.Ordinal));
        var told = all.Single(f => f.Check == "secret-in-code"); Assert.Contains("API_TOKEN", told.Why); Assert.DoesNotContain("DB_PASSWORD", told.Why); Assert.DoesNotContain("abc-very", told.Why + told.Manual);
        var write = all.Where(f => f.Edits.Count > 0).ToList(); Assert.Equal(["container-logs", "health-check", "open-port", "restart-policy"], write.Select(f => f.Check).Order(StringComparer.Ordinal));
        string next = Fixes.Rewrite(new Dictionary<string, string> { ["docker-compose.yml"] = text }, write)["docker-compose.yml"]; Assert.DoesNotContain(Find(next), f => f.Edits.Count > 0); var t = Tree.Yaml(next)[0];
        Assert.Contains("\"127.0.0.1:5432:5432\"", next); Assert.Contains("- 127.0.0.1:6379:6379", next); Assert.Contains("\"8080:80\"", next); Assert.Contains("# Shop", next); Assert.Equal("unless-stopped", Tree.At(t, "services.web.restart")); Assert.Contains("pg_isready -U $${POSTGRES_USER:-postgres}", next); Assert.Equal("10s", Tree.At(t, "services.db.healthcheck.interval")); Assert.Equal("10m", Tree.At(t, "services.db.logging.options.max-size"));
        Assert.Equal(nl == "\n" ? 0 : next.Count(c => c == '\n'), next.Count(c => c == '\r'));
    }

    [Fact]
    public void Leaves_good_and_unclear_files_alone()
    {
        const string good = "services:\n  db:\n    image: postgres:18\n    healthcheck: { test: [CMD, pg_isready] }\n    restart: always\n    mem_limit: 1g\n    logging: { driver: local }\n    volumes: [data:/var/lib/postgresql]\n    ports: [\"127.0.0.1:5432:5432\"]\nvolumes:\n  data:\n"; Assert.Empty(Of(good));
        // A second file only adds to the first, so what is missing there is not a problem.
        Assert.Equal(["open-port"], Of("services:\n  db:\n    ports: [\"5432:5432\"]\n", "compose.prod.yml")); Assert.Empty(Of("services: [\n")); Assert.Empty(Of(Bad, "other.yml"));
        Assert.DoesNotContain("restart-policy", Of("services:\n  migrate:\n    image: shop:1\n  once:\n    image: shop:1\n  web:\n    image: shop:1\n    restart: always\n    depends_on:\n      once: { condition: service_completed_successfully }\n"));
        Assert.Empty(Find("services:\n  a: { image: \"a:1\" }\n").SelectMany(f => f.Edits)); Assert.Empty(Find("services:\n  db:\n    image: x:1\n    ports:\n      - target: 5432\n        published: 5432\n").Single(f => f.Check == "open-port").Edits);
    }

    [Fact]
    public void A_change_shows_only_what_it_adds_and_solves()
    {
        const string old = "services:\n  db:\n    image: postgres\n", now = "services:\n  db:\n    image: postgres:18\n    ports: [\"5432:5432\"]\n"; var d = Drift.Of(Find(old), Find(now)); Assert.Equal(["open-port"], d.Added.Select(f => f.Check)); Assert.Equal(["image-tag"], d.Solved.Select(f => f.Check)); Assert.True(d.Stayed > 0);
        string text = Report.Change(d); Assert.Contains("This change adds", text); Assert.Contains("still open", text); Assert.Contains("adds no problem", Report.Change(Drift.Of([], [])));
        // One more of the same kind in a file is new, one less is not.
        const string flow = ".github/workflows/a.yml"; string One(int n) => "on: push\npermissions: {}\njobs:\n  a:\n    runs-on: x\n    timeout-minutes: 5\n    steps:\n" + string.Concat(Enumerable.Range(0, n).Select(i => $"      - uses: some/a{i}@v1\n"));
        Assert.Equal(["action-version"], Drift.Of(Find(One(1), flow), Find(One(2), flow)).Added.Select(f => f.Check)); Assert.Empty(Drift.Of(Find(One(2), flow), Find(One(1), flow)).Added);
        var f2 = new Dictionary<string, string> { ["compose.yml"] = now }; var e = Estimator.Run(Source.Load(f2)); string md = Report.Markdown(e, [], [], null, d); Assert.Contains("**This change adds 1 problem**", md); Assert.Contains("**It solves 1:**", md); Assert.DoesNotContain("problem", Report.Markdown(e, [], [], null));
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
    public async Task The_model_only_chooses_among_what_was_found()
    {
        var all = Find(Bad); var order = Brief.Rank(all).DistinctBy(f => f.Check).ToList();
        var m = new Model("{\"first\":[{\"number\":3,\"why\":\"A stranger could walk in and take the customer list.\"},{\"number\":2,\"why\":\"This will cost you $90000 next month for sure.\"},{\"number\":3,\"why\":\"The same one a second time, please.\"}]}");
        var r = await Brief.Make(all, new HttpClient(m)); Assert.Equal(3, r.Count); Assert.Equal(3, r.Select(x => x.Fix).Distinct().Count()); Assert.Same(order[2], r[0].Fix); Assert.True(r[0].ByModel); Assert.Equal(order[1].Why, r[1].Why); Assert.False(r[1].ByModel);
        Assert.DoesNotContain("abc-very", m.Sent); Assert.Contains("language model", Brief.Text(r, all.Count));
        foreach (var broken in new[] { null, "nonsense", "[]", "{\"first\":[{\"number\":99,\"why\":\"x\"}]}", "{\"first\":[{\"number\":\"a\"}]}" }) { var p = await Brief.Make(all, new HttpClient(new Model(broken))); Assert.Equal(order.Take(3), p.Select(x => x.Fix)); Assert.Contains("No language model", Brief.Text(p, all.Count)); }
        Assert.Contains("Nothing to improve", Brief.Text(await Brief.Make([], new HttpClient(m)), 0));
    }
}
