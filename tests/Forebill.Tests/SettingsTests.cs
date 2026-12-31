using System.Net;
using System.Text.Json.Nodes;
using Forebill.Estimation;
using Forebill.Loading;

namespace Forebill.Tests;

public class SettingsTests
{
    static List<Fix> Find(params (string Path, string Text)[] f) { var d = f.ToDictionary(x => x.Path, x => x.Text); return Fixes.Improve(Estimator.Run(Source.Load(d)), null, d); }
    static string[] Checks(params (string Path, string Text)[] f) => [.. Find(f).Select(x => x.Check).Order(StringComparer.Ordinal)];

    const string Bad = """
        {
          // The default for all machines.
          "ConnectionStrings": { "Shop": "Server=db.example.com;User=app;Password=Tr0ub4dor-3x;TrustServerCertificate=True" },
          "Logging": { "LogLevel": { "Microsoft": "Warning", "Default": "Debug" } },
          "DetailedErrors": true,
        }
        """;

    [Fact]
    public void Finds_settings_that_do_not_belong_in_production()
    {
        Assert.Equal(["debug-logs", "error-details", "secret-in-code", "unchecked-certificate"], Checks(("api/appsettings.json", Bad))); Assert.Equal(4, Checks(("appsettings.Production.json", Bad)).Length);
        var files = new Dictionary<string, string> { ["appsettings.json"] = Bad }; string next = Fixes.Rewrite(files, Find(("appsettings.json", Bad)))["appsettings.json"];
        Assert.Equal(Bad.Replace("\"Debug\"", "\"Information\"").Replace("true,", "false,"), next); Assert.DoesNotContain(Find(("appsettings.json", Bad)), f => f.Why.Contains("Tr0ub4dor") || f.Title.Contains("Tr0ub4dor"));
        Assert.Contains(Find(("appsettings.json", """{ "Serilog": { "MinimumLevel": { "Default": "Verbose" } } }""")), f => f.Check == "debug-logs" && f.Edits.Count == 1); Assert.Equal(["debug-logs"], Checks(("appsettings.json", """{ "Serilog": { "MinimumLevel": "Debug" } }""")));
    }

    [Fact]
    public void Leaves_good_settings_alone()
    {
        Assert.Empty(Checks(("appsettings.Development.json", Bad))); Assert.Empty(Checks(("appsettings.json", "not json"))); Assert.Empty(Checks(("other.json", Bad)));
        Assert.Empty(Checks(("appsettings.json", """{ "ConnectionStrings": { "A": "Server=localhost;Password=Tr0ub4dor-3x;TrustServerCertificate=True", "B": "Server=db;Password=${DB_PASSWORD}" }, "Logging": { "LogLevel": { "Default": "Information", "Shop": "Debug" } } }""")));
        Assert.Empty(Checks(("appsettings.json", "{ \"Logging\": { \"LogLevel\": {\n  // \"Default\": \"Debug\"\n} } }")));
        const string debug = """{ "Logging": { "LogLevel": { "Default": "Debug" } } }"""; Assert.Empty(Checks(("appsettings.json", debug), ("appsettings.Production.json", debug.Replace("Debug", "Warning"))));
        Assert.Equal(["secret-in-code"], Checks(("appsettings.Development.json", "{ \"Key\": \"AKIA" + "ABCDEFGHIJKLMNOP\" }")));
    }

    [Fact]
    public void Checks_lists_of_packages()
    {
        const string program = """{ "private": true, "dependencies": { "a": "^1.2.0", "b": "latest", "c": "*", "d": "workspace:*" }, "devDependencies": { "e": ">=2" } }""";
        Assert.Equal(["lock-file", "loose-version"], Checks(("web/package.json", program))); Assert.Contains("b, c, e can", Find(("web/package.json", program)).Single(f => f.Check == "loose-version").Why);
        foreach (var there in new[] { "web/yarn.lock", "package-lock.json", "../pnpm-lock.yaml" }) Assert.Equal(["loose-version"], Checks(("web/package.json", program), (there, "")));
        Assert.Contains("lock-file", Checks(("web/package.json", program), ("other/package-lock.json", ""))); Assert.Contains("lock-file", Checks(("web/package.json", program), ("webshop/yarn.lock", "")));
        Assert.Empty(Checks(("package.json", """{ "name": "library", "dependencies": { "a": "^1.0.0" } }"""))); Assert.Empty(Checks(("package.json", """{ "private": true }""")));
        const string python = "# web\nflask\nrequests[socks]>=2.0  # http\ndjango==5.2\nnumpy>=2,<3\n-r base.txt\ngit+https://example.com/x.git\nuvicorn~=0.30\n";
        Assert.Contains("flask, requests can", Find(("requirements.txt", python)).Single().Why); Assert.Empty(Checks(("requirements-dev.txt", python)));
    }

    [Theory, InlineData("CMD [\"npm\", \"run\", \"dev\"]", true), InlineData("CMD [\"python\", \"manage.py\", \"runserver\", \"0.0.0.0:8000\"]", true), InlineData("CMD [\"uvicorn\", \"app:app\", \"--reload\"]", true), InlineData("ENTRYPOINT [\"dotnet\", \"run\"]", true)]
    [InlineData("CMD [\"npm\", \"run\", \"dev:prod\"]", false), InlineData("CMD [\"uvicorn\", \"app:app\"]", false), InlineData("CMD [\"dotnet\", \"run.dll\"]", false), InlineData("CMD [\"gunicorn\", \"app\"]", false)]
    public void Finds_servers_made_for_development(string start, bool bad)
    {
        Assert.Equal(bad, Checks(("Dockerfile", $"FROM a:1\n{start}\n")).Contains("dev-server")); Assert.DoesNotContain("dev-server", Checks(("Dockerfile.dev", $"FROM a:1\n{start}\n")));
    }

    sealed class Model(string answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["content"] = answer } }) }.ToJsonString()) });
    }

    [Fact]
    public async Task Divides_the_work_into_steps()
    {
        var all = Find(("appsettings.json", Bad), ("Dockerfile", "FROM node:24\nCOPY . .\nRUN npm ci\nCMD [\"node\", \"a.js\"]\n"), ("index.html", "<html lang=\"en\"><head><title>a</title></head><body></body></html>")); var list = Piece.Of(all, "my shop");
        Assert.Equal(all.Count, list.Sum(p => p.Fixes.Count)); Assert.Equal(all.Count, list.SelectMany(p => p.Fixes).Distinct().Count());
        Assert.Equal("Serious ones by hand", list[0].Name); Assert.StartsWith("Interface", list[1].Name); Assert.Equal("forebill review \"my shop\" --area interface --risk check --apply", list[1].Command); Assert.Contains(list, p => p.Name == "Serious ones by hand" && p.Fixes.Single().Check == "secret-in-code");
        // Every command writes exactly what its step says.
        foreach (var p in list.Where(p => p.Command is not null)) Assert.Equal(Fixes.Pick(all.Where(f => f.Edits.Count > 0 && f.Area == p.Fixes[0].Area), Risk.Check).Select(f => f.Id).Order(), p.Fixes.Select(f => f.Id).Order());
        string Goals(Func<int, string> say) => new JsonObject { ["goals"] = new JsonArray([.. list.Select((_, i) => (JsonNode)say(i))]) }.ToJsonString();
        var told = await Piece.InWords(list, new HttpClient(new Model(Goals(i => i == 0 ? "Visitors on phones can read the page." : "Saves you $900 a month at once.")))); Assert.Equal("Visitors on phones can read the page.", told[0].Goal); Assert.Equal(list.Skip(1).Select(p => p.Goal), told.Skip(1).Select(p => p.Goal)); Assert.Contains("language model", Piece.Text(told));
        foreach (var bad in new[] { "x", "{}", "{\"goals\":[\"Only one sentence here.\"]}" }) Assert.Equal(list, await Piece.InWords(list, new HttpClient(new Model(bad)))); Assert.Contains("Nothing", Piece.Text(Piece.Of([], ".")));
    }

    [Fact]
    public void Comment_starts_with_the_advice()
    {
        var e = Estimator.Run(Source.Load(new Dictionary<string, string>())); var added = Find(("appsettings.json", Bad)); var drift = Drift.Of([], added); var diff = Comparison.Of(e, e); var tell = Tell.Compare(diff, drift, new Dictionary<string, string>(), new Dictionary<string, string> { ["appsettings.json"] = Bad });
        string plain = Report.Markdown(e, [], [], diff, drift, tell); Assert.Contains("**Look at this first:** Take the secret out", plain); Assert.DoesNotContain(tell.Summary, plain); Assert.DoesNotContain("Tr0ub4dor", plain);
        string told = Report.Markdown(e, [], [], diff, drift, tell with { Summary = "New settings <b>arrive</b>.", ByModel = true }); Assert.Contains("New settings &lt;b>", told); Assert.Contains("language model", told); Assert.DoesNotContain("Look at this first", Report.Markdown(e, [], [], diff, Drift.Of([], []), Tell.Compare(diff, Drift.Of([], []), new Dictionary<string, string>(), new Dictionary<string, string> { ["a.sql"] = "x" })));
    }
}
