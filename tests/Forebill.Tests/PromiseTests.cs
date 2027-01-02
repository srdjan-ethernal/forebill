using System.Net;
using Forebill.Estimation;
using Forebill.Loading;

namespace Forebill.Tests;

public class PromiseTests
{
    static Dictionary<string, string> Files(params (string Path, string Text)[] f) => f.ToDictionary(x => x.Path, x => x.Text);
    static Promise Of(params (string Path, string Text)[] f) => Promise.Of(Source.Load(Files(f)), Files(f));
    static string Db(string more) => $"resource \"aws_db_instance\" \"a\" {{\n  engine = \"postgres\"\n  {more}\n}}\n";
    sealed class Model(string say) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = System.Text.Json.JsonSerializer.Serialize(new { say }) } } } })) });
    }
    static HttpClient Says(string s) => new(new Model(s));

    [Fact]
    public void Multiplies_what_the_provider_promises()
    {
        var p = Of(("main.tf", Db("backup_retention_period = 7") + "resource \"aws_lambda_function\" \"f\" {\n  function_name = \"f\"\n}\nresource \"aws_ecs_service\" \"s\" {\n  name = \"s\"\n}\n"));
        Assert.Equal(99.5m * 99.95m / 100, p.Total); Assert.Equal("99.45%", Promise.Percent(p.Total)); Assert.Equal(["aws_ecs_service.s"], p.Dark); Assert.Equal(99.95m * 99.95m / 100, p.Best);
        Assert.Contains("Do not promise 99.9%", p.Text(99.9m)); Assert.Contains("can reach it", p.Text(99.9m)); Assert.Contains("99.4% fits", p.Text(99.4m)); Assert.Contains("without the parts that have no number", p.Text(99.4m));
        Assert.Equal("99.99%", Promise.Percent(99.999m)); Assert.Equal("22 minutes", Promise.Long(Promise.Minutes(99.95m))); Assert.Contains("nobody can say", Of(("main.tf", "")).Text(99m));
    }

    [Fact]
    public void Knows_what_a_bad_day_takes()
    {
        Store One(string tf) => Assert.Single(Of(("main.tf", tf)).Stores);
        Assert.True(One(Db("")).All); Assert.True(One(Db("backup_retention_period = 0")).All); Assert.Contains("14 days", One(Db("backup_retention_period = 14")).Back); Assert.False(One("variable \"d\" {}\n" + Db("backup_retention_period = var.d")).All);
        const string bucket = "resource \"aws_s3_bucket\" \"b\" {\n  bucket = \"files\"\n}\n"; Assert.True(One(bucket).All);
        Assert.False(One(bucket + "resource \"aws_s3_bucket_versioning\" \"v\" {\n  bucket = aws_s3_bucket.b.id\n  versioning_configuration {\n    status = \"Enabled\"\n  }\n}\n").All);
        // CloudFormation keeps one day when nobody says anything.
        Assert.False(Assert.Single(Of(("template.yaml", "AWSTemplateFormatVersion: '2010-09-09'\nResources:\n  Db:\n    Type: AWS::RDS::DBInstance\n    Properties:\n      Engine: postgres\n      DBInstanceClass: db.t4g.micro\n")).Stores).All);
        var c = Of(("compose.yml", "services:\n  a:\n    image: postgres:18\n  b:\n    image: mysql:9\n    volumes: [\"d:/var/lib/mysql\"]\n  web:\n    image: shop:1\n")); Assert.Equal(["Everything, after docker compose down", "Everything, when the disk of the machine breaks"], c.Stores.Select(s => s.Lost)); Assert.Equal(3, c.Dark.Count); Assert.Empty(c.Links);
    }

    [Fact]
    public async Task A_model_may_not_promise_or_count()
    {
        var p = Of(("main.tf", Db("")));
        Assert.True((await p.InWords(Says("The database is the weakest part, and after a mistake its data would be gone."))).ByModel);
        foreach (var bad in new[] { "The database is up 99 of 100 days and loses nothing.", "We guarantee that the database never stops for you.", "short" }) Assert.False((await p.InWords(Says(bad))).ByModel);
    }

    static Twins Two(string a, string b, string file = "main.tf") => Twins.Of("staging", Source.Load(Files((file, a))), Files((file, a)), "production", Source.Load(Files((file, b))), Files((file, b)));

    [Fact]
    public async Task Finds_what_differs_between_two_environments()
    {
        string Make(string env, string engine, string size, string more) => $"resource \"aws_db_instance\" \"{env}_orders\" {{\n  identifier = \"{env}-orders\"\n  engine = \"postgres\"\n  engine_version = \"{engine}\"\n  instance_class = \"{size}\"\n  username = \"shop_{env}\"\n  password = \"hunter2hunter2\"\n}}\nresource \"aws_lambda_function\" \"api\" {{\n  function_name = \"api\"\n  environment {{\n    variables = {{ URL = \"https://{env}.example.com/x\", MODE = \"{(env == "staging" ? "on" : "off")}\"{more} }}\n  }}\n}}\n";
        var t = Two(Make("staging", "18", "db.t4g.micro", ""), Make("prod", "17", "db.m7g.large", ", MAIL_LOGIN = \"abc-private\"") + "resource \"aws_cloudwatch_metric_alarm\" \"a\" {\n  alarm_name = \"a\"\n}\nresource \"aws_sqs_queue\" \"q\" {\n  name = \"q\"\n}\n");
        Assert.Equal(["password", "engine_version", "environment.0.variables.MAIL_LOGIN", "environment.0.variables.MODE", "", "instance_class"], t.Gaps.Select(g => g.Setting)); Assert.Equal([Apart.Shared, Apart.Setting, Apart.Setting, Apart.Setting, Apart.Missing, Apart.Size], t.Gaps.Select(g => g.Kind)); Assert.Equal(1, t.Watching);
        string text = t.Text(); Assert.DoesNotContain("hunter2", text); Assert.DoesNotContain("abc-private", text); Assert.Contains("engine_version: 18 in staging, 17 in production", text);
        Assert.Contains("older version", (await t.InWords(Says("Production has an older version of the database, so a new query may fail there."))).Text()); Assert.Equal("", (await t.InWords(Says("The older version is the cause of the trouble."))).Say);
        string same = Make("staging", "18", "db.t4g.micro", ""); Assert.Equal([Apart.Shared], Two(same, same).Gaps.Select(g => g.Kind));
    }

    [Fact]
    public void Compares_services_of_Docker_Compose_without_values()
    {
        var t = Two("services:\n  web:\n    image: shop:2\n    environment:\n      A: one\n      NEW_KEY: secret-one\n", "services:\n  web:\n    image: shop:1\n    environment: [A=two]\n  db:\n    image: postgres:18\n", "compose.yml");
        Assert.Equal(["image", "environment NEW_KEY", ""], t.Gaps.Select(g => g.Setting)); Assert.DoesNotContain("secret-one", t.Text()); Assert.Empty(Two("services:\n  web:\n    image: shop:2\n", "services: [\n", "compose.yml").Gaps);
    }

    [Fact]
    public async Task Welcomes_a_new_colleague()
    {
        var f = Files(("compose.yml", "services:\n  web:\n    image: nginx:1.29\n    depends_on: [db]\n  db:\n    image: postgres:18\n"), (".env.example", "TOKEN=\nMODE=fast\n"), ("web/package.json", "{\"scripts\":{\"dev\":\"vite\",\"test\":\"vitest\"}}"), ("web/pnpm-lock.yaml", ""), (".github/workflows/out.yml", "name: Release\non:\n  push:\n    branches: [main]\n  workflow_dispatch:\njobs:\n  ship:\n    runs-on: ubuntu-latest\n    environment: production\n    steps: [{run: make}]\n"));
        var found = Fixes.Improve(Estimator.Run(Source.Load(f)), new Config(), f); string t = await Tour.Make("shop", Map.Of(Source.Load(f), f), found, f, false, null, new Dictionary<string, string> { ["compose.yml//db"] = "Ana" });
        foreach (var part in new[] { "# Welcome to shop", "**Where visitors come in**\n\n- web", "**Where data is kept**\n\n- db, in compose.yml at line 5. Ask Ana", "Ask for the values of TOKEN.", "docker compose up", "JavaScript program in web", "pnpm run dev\n   pnpm test", "Release (.github/workflows/out.yml) runs on a push to main and by hand: ship. It releases to production" }) Assert.Contains(part, t);
        Assert.Contains("name no parts", await Tour.Make("x", Map.Of(Source.Load(Files(("main.tf", ""))), null), [], null, false));
    }
}
