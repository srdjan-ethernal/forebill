using System.Net;
using Forebill.Estimation;
using Forebill.Loading;

namespace Forebill.Tests;

public class MapTests
{
    static Dictionary<string, string> Files(params (string Path, string Text)[] f) => f.ToDictionary(x => x.Path, x => x.Text);
    static List<Fix> Find(Dictionary<string, string> f) => Fixes.Improve(Estimator.Run(Source.Load(f)), new Config(), f);
    static Map Of(Dictionary<string, string> f) => Map.Of(Source.Load(f), f);
    static List<string> Reach(Map m, string name) => [.. m.Reach(name).Select(r => $"{r.Steps} {Map.Plain(r.Name)}")];

    const string Terraform = """
        locals { host = aws_db_instance.orders.address }
        resource "aws_db_instance" "orders" {
          identifier              = "orders"
          engine                  = "postgres"
          instance_class          = "db.t4g.micro"
          allocated_storage       = 20
          backup_retention_period = 0
        }
        resource "aws_lambda_function" "bill" {
          function_name = "bill"
          environment { variables = { DB = "postgres://${local.host}/x" } }
        }
        resource "aws_lambda_event_source_mapping" "feed" { function_name = aws_lambda_function.bill.arn }
        resource "aws_cloudwatch_metric_alarm" "a" { dimensions = { Id = aws_db_instance.orders.identifier } }
        """;

    [Fact]
    public void Follows_Terraform()
    {
        var m = Of(Files(("main.tf", Terraform))); Assert.Equal(["1 aws_lambda_function.bill", "2 aws_lambda_event_source_mapping.feed"], Reach(m, "aws_db_instance.orders")); Assert.DoesNotContain(m.Parts, p => p.Type.Contains("alarm")); Assert.Equal("aws_db_instance.orders", m.Find("orders")!.Name);
        var inside = Of(Files(("main.tf", "module \"a\" { source = \"./a\" }\n"), ("a/main.tf", Terraform))); Assert.Contains("1 module.a.aws_lambda_function.bill", Reach(inside, "module.a.aws_db_instance.orders"));
    }

    const string Compose = "services:\n  web:\n    image: shop:1.0\n    environment:\n      - API=http://api:8080/v1\n  api:\n    image: api:1.0\n    depends_on: [db]\n    environment: { CACHE: \"redis://cache:6379\", MODE: webby }\n  db:\n    image: postgres:18\n  cache:\n    image: redis:8.2\n";

    [Fact]
    public void Follows_Compose_and_Kubernetes()
    {
        var m = Of(Files(("compose.yml", Compose))); Assert.Equal(["1 api", "2 web"], Reach(m, m.Find("db")!.Name)); Assert.Equal(["1 api", "2 web"], Reach(m, m.Find("cache")!.Name)); Assert.Empty(Reach(m, m.Find("web")!.Name));
        string Work(string name, string env) => $"apiVersion: apps/v1\nkind: Deployment\nmetadata: {{ name: {name}, namespace: s }}\nspec:\n  template:\n    metadata: {{ labels: {{ app: {name} }} }}\n    spec:\n      containers:\n        - {{ name: a, image: 'a:1', env: [{env}] }}\n---\napiVersion: v1\nkind: Service\nmetadata: {{ name: {name}, namespace: s }}\nspec: {{ selector: {{ app: {name} }} }}\n---\n";
        var k = Of(Files(("all.yaml", Work("web", "{ name: API, value: 'http://api.s.svc.cluster.local:80' }") + Work("api", "")))); Assert.Equal(["1 Service/s/api", "2 Deployment/s/web", "3 Service/s/web"], Reach(k, "Deployment/s/api"));
        // Two services that need each other do not turn in circles.
        var round = Of(Files(("compose.yml", "services:\n  a:\n    image: x:1\n    depends_on: [b]\n  b:\n    image: y:1\n    environment: [\"A=http://a\"]\n"))); Assert.Equal(["1 b"], Reach(round, round.Find("a")!.Name));
    }

    sealed class Model(string say) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = System.Text.Json.JsonSerializer.Serialize(new { say }) } } } })) });
    }

    [Fact]
    public async Task Writes_a_page_for_the_night()
    {
        var files = Files(("main.tf", Terraform), ("compose.yml", Compose)); var map = Of(files); string page = await Runbook.Make(map, Find(files), false);
        Assert.Contains("--source-identifier orders", page); Assert.Contains("nothing to restore", page); Assert.Contains("docker compose -f compose.yml logs --tail 100 api", page); Assert.True(page.IndexOf(". web\n") < page.IndexOf(". api\n") && page.IndexOf(". api\n") < page.IndexOf(". db\n"));
        // Nobody may copy a command at night that changes something.
        Assert.DoesNotMatch(@"(?m)^(aws|az|gcloud|kubectl|docker) .*\b(delete|rm|restart|stop|start|restore|reboot|apply|down|undo)\b", page);
        Assert.Contains("The shop runs on one database.", await Runbook.Make(map, [], true, new HttpClient(new Model("The shop runs on one database. Most other parts need it.")))); Assert.DoesNotContain("language model", await Runbook.Make(map, [], true, new HttpClient(new Model("It costs $500 and has 99 servers that never fail."))));
        Assert.Contains("names no part", await Runbook.Make(Of([]), [], false));
    }

    [Fact]
    public void Finds_private_files_in_git_by_name()
    {
        foreach (var bad in new[] { ".env", "api/.env.production", "infra/terraform.tfstate", "terraform.tfstate.backup", "keys/id_ed25519", "a/site.pfx" }) Assert.Equal(bad, Find(Files((Fixes.InGit(bad), ""))).Single(f => f.Check is "private-files" or "env-file").Address);
        foreach (var good in new[] { ".env.example", "env.ts", "tests/.env", "id_ed25519.pub", "site.pem", "samples/a/terraform.tfstate" }) Assert.Empty(Find(Files((Fixes.InGit(good), ""))));
        // A file that is on the disk, but not in git, is where it belongs.
        Assert.Empty(Find(Files((".env", "PASSWORD=Tr0ub4dor-3x"))));
    }
}
