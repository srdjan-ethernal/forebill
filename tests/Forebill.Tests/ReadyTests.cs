using System.Net;
using System.Text.Json.Nodes;
using Forebill.Estimation;
using Forebill.Loading;

namespace Forebill.Tests;

public class ReadyTests
{
    static Dictionary<string, string> Files(params (string Path, string Text)[] f) => f.ToDictionary(x => x.Path, x => x.Text);
    static List<Fix> Find(Dictionary<string, string> f, Config? c = null) => Fixes.Improve(Estimator.Run(Source.Load(f)), c, f);
    static Ready Go(Dictionary<string, string> f, Config? c = null) => Ready.Of(Find(f, c), Estimator.Run(Source.Load(f)), c ?? new(), f);
    const string Docker = "FROM node:24\nWORKDIR /app\nCOPY . .\nRUN npm ci\nUSER node\nCMD [\"node\", \"a.js\"]\n";

    [Fact]
    public void Writes_files_that_are_missing()
    {
        var files = Files(("Dockerfile", Docker), ("api/Dockerfile", Docker)); var all = Find(files).Where(f => f.Check == "image-context").ToList(); var next = Fixes.Rewrite(files, all);
        Assert.Equal(["Dockerfile", "api/Dockerfile", ".dockerignore", "api/Dockerfile.dockerignore"], next.Keys); Assert.Contains("**/node_modules\n", next[".dockerignore"]); Assert.Contains("**/.env\n", next[".dockerignore"]); Assert.DoesNotContain("obj", next[".dockerignore"]);
        Assert.DoesNotContain(Find(next), f => f.Check == "image-context"); Assert.Equal(2, files.Count);
        // What the image needs is not left out.
        var needs = Files(("Dockerfile", "FROM mcr.microsoft.com/dotnet/aspnet:10.0\nCOPY . .\nCOPY bin/Release /app\nENTRYPOINT [\"dotnet\", \"a.dll\"]\n")); string list = Fixes.Rewrite(needs, Find(needs))[".dockerignore"]; Assert.DoesNotContain("**/bin", list); Assert.Contains("**/obj", list);
    }

    [Fact]
    public void Writes_the_settings_for_updates()
    {
        var files = Files((".github/workflows/ci.yml", "on: push\n"), ("package-lock.json", ""), ("web/package.json", "{}"), ("api/requirements.txt", "a==1\n"), ("api/Dockerfile", Docker), ("infra/main.tf", "")); var fix = Find(files).Single(f => f.Check == "package-updates"); string text = Fixes.Rewrite(files, [fix])[".github/dependabot.yml"];
        var y = (IDictionary<string, object?>)Tree.Yaml(text).Single()!; var updates = ((IEnumerable<object?>)y["updates"]!).Cast<IDictionary<string, object?>>().ToDictionary(u => (string)u["package-ecosystem"]!, u => string.Join(" ", ((IEnumerable<object?>)u["directories"]!)));
        Assert.Equal(["docker", "github-actions", "npm", "pip", "terraform"], updates.Keys.Order()); Assert.Equal("/", updates["npm"]); Assert.Equal("/api", updates["pip"]); Assert.Equal("/infra", updates["terraform"]);
        foreach (var there in new[] { ".github/dependabot.yml", "renovate.json" }) { files[there] = ""; Assert.DoesNotContain(Find(files), f => f.Check == "package-updates"); files.Remove(there); }
        files.Remove(".github/workflows/ci.yml"); Assert.DoesNotContain(Find(files), f => f.Check == "package-updates");
    }

    const string Properties = "# Shop\nspring.datasource.password=Tr0ub4dor-3x\nlogging.level.root = DEBUG\nspring.jpa.hibernate.ddl-auto=create\nmanagement.endpoints.web.exposure.include=*\nserver.error.include-stacktrace=always\n";
    const string Yaml = "spring:\n  datasource:\n    password: Tr0ub4dor-3x\n  jpa:\n    hibernate:\n      ddl-auto: create # for now\nlogging:\n  level:\n    root: DEBUG\nmanagement:\n  endpoints:\n    web:\n      exposure:\n        include: \"*\"\nserver:\n  error:\n    include-stacktrace: always\n";

    [Theory, InlineData("src/main/resources/application.properties", Properties), InlineData("application-prod.yml", Yaml)]
    public void Checks_settings_of_Spring(string path, string text)
    {
        foreach (var t in new[] { text, text.Replace("\n", "\r\n") })
        {
            var files = Files((path, t), ("db/migration/V1__a.sql", "CREATE TABLE a (id int);")); var all = Find(files).Where(f => f.Address == path).ToList(); Assert.Equal(["auto-schema", "debug-logs", "error-details", "open-management", "secret-in-code"], all.Select(f => f.Check).Order(StringComparer.Ordinal)); Assert.DoesNotContain(all, f => f.Why.Contains("Tr0ub4dor"));
            string next = Fixes.Rewrite(files, all)[path]; Assert.Equal(t.Replace("DEBUG", "INFO").Replace("create", "validate").Replace("\"*\"", "health,info").Replace("=*", "=health,info").Replace("always", "never"), next); Assert.Equal(["secret-in-code"], Find(Files((path, next))).Select(f => f.Check));
        }
        Assert.Empty(Find(Files((path, text))).Single(f => f.Check == "auto-schema").Edits);
        foreach (var own in new[] { "application-dev.yml", "src/test/resources/application.yml", "target/classes/application.yml" }) if (path.EndsWith(".yml")) Assert.Empty(Find(Files((own, text))));
    }

    [Fact]
    public void Leaves_good_Spring_settings_alone()
    {
        Assert.Empty(Find(Files(("application.properties", "spring.datasource.password=${DB_PASSWORD}\nspring.jpa.hibernate.ddl-auto=validate\nlogging.level.root=INFO\n#---\nspring.config.activate.on-profile=dev\nlogging.level.root=DEBUG\n"))));
        Assert.Empty(Find(Files(("application.yml", "spring:\n  datasource:\n    url: jdbc:h2:mem:a\n  jpa:\n    hibernate:\n      ddl-auto: create\n---\nspring:\n  config:\n    activate:\n      on-profile: local\nlogging:\n  level:\n    root: debug\n")))); Assert.Empty(Find(Files(("application.yml", ": : bad"))));
    }

    sealed class Model(string say) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = new JsonObject { ["content"] = new JsonObject { ["say"] = say }.ToJsonString() } }) }.ToJsonString()) });
    }

    [Fact]
    public async Task Says_what_stands_in_the_way()
    {
        var bad = Go(Files(("application.properties", Properties), ("Dockerfile", Docker))); Answer Of(Ready r, string word) => r.Questions.Single(q => q.Text.Contains(word)).Answer;
        Assert.True(bad.Blocked); Assert.StartsWith("Not yet.", bad.Say); Assert.Equal(Answer.No, Of(bad, "strangers")); Assert.Equal(Answer.No, Of(bad, "passwords")); Assert.Equal(Answer.No, Of(bad, "data come back")); Assert.Equal(Answer.Unknown, Of(bad, "bad release")); Assert.Equal(Answer.Unknown, Of(bad, "many people")); Assert.Equal(Answer.Unknown, Of(bad, "one part fails")); Assert.Contains("says nothing about", bad.Say);
        // Silence is not a yes, and what was switched off or accepted is said.
        var none = Go([]); Assert.All(none.Questions, q => Assert.Equal(Answer.Unknown, q.Answer)); Assert.False(none.Blocked);
        var c = Config.Parse("check \"open-management\" { level = \"off\" }\nignore \"application.properties\" {\n  rule = \"secret-in-code\"\n  reason = \"only a test\"\n}\n"); string text = Go(Files(("application.properties", Properties)), c).Text(); Assert.Contains("not checked: open-management", text); Assert.Contains("1 kept on purpose", text);
        const string good = "Strangers can reach the management pages. Bad releases can be taken back."; var told = await bad.InWords(new HttpClient(new Model(good))); Assert.Equal(good, told.Say); Assert.Contains("Not yet.", told.Text());
        foreach (var lie in new[] { "The software is ready for customers now.", "Nothing stands in the way of the release.", "There are 17 holes in the software here.", "" }) Assert.Equal(bad.Say, (await bad.InWords(new HttpClient(new Model(lie)))).Say);
    }

    [Fact]
    public void Finds_secrets_in_Terraform()
    {
        const string text = "variable \"db_password\" {\n  type    = string\n  default = \"Tr0ub4dor-3x\"\n}\nresource \"x\" \"a\" {\n  master_password = \"Tr0ub4dor-4y\"\n  api_token = var.token\n  client_secret = \"arn:aws:secretsmanager:x\"\n  user = \"shop-admin\"\n}\n";
        var one = Find(Files(("main.tf", text))).Single(f => f.Check == "secret-in-code"); Assert.Contains("master_password, db_password stand in", one.Why); Assert.DoesNotContain("Tr0ub4dor", one.Why); Assert.Equal("no extra cost", Report.Effect(one));
        Assert.DoesNotContain(Find(Files(("main.tf", text.Replace("Tr0ub4dor-3x", "").Replace("\"Tr0ub4dor-4y\"", "random_password.db.result")))), f => f.Check == "secret-in-code");
    }

    [Fact]
    public void Questions_name_only_checks_that_exist() => Assert.All(Ready.Known, c => Assert.True(Fixes.Improvements.ContainsKey(c), c));
}
