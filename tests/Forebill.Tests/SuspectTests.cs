using System.Net;
using Forebill.Estimation;
using Forebill.Loading;

namespace Forebill.Tests;

public class SuspectTests
{
    static Dictionary<string, string> Files(params (string Path, string Text)[] f) => f.ToDictionary(x => x.Path, x => x.Text);
    static List<Fix> Find(Dictionary<string, string> f) => Fixes.Improve(Estimator.Run(Source.Load(f)), new Config(), f);
    static Map Of(Dictionary<string, string> f) => Map.Of(Source.Load(f), f);
    const string Compose = "services:\n  web:\n    image: shop:1.0\n    environment:\n      API: http://api:8080\n\n  api:\n    build: ./api\n    depends_on: [db]\n\n  db:\n    image: postgres:18\n    command:\n      - postgres\n";

    [Fact]
    public void Knows_where_each_part_is_written()
    {
        foreach (var t in new[] { Compose, Compose.Replace("\n", "\r\n") })
        {
            var m = Of(Files(("app/compose.yml", t))); Assert.Equal([new Place("app/compose.yml", 2, 5)], m.Places("app/compose.yml//web")); Assert.Equal([new Place("app/compose.yml", 7, 9), new Place("app/api")], m.Places("app/compose.yml//api")); Assert.Equal([new Place("app/compose.yml", 11, 14)], m.Places("app/compose.yml//db"));
        }
        var tf = Of(Files(("main.tf", "locals {}\n\nresource \"aws_sqs_queue\" \"a\" {\n  name = \"a\"\n}\n"))); Assert.Equal([new Place("main.tf", 3, 5)], tf.Places("aws_sqs_queue.a"));
    }

    [Fact]
    public void Rules_around_a_part_can_stop_it()
    {
        var m = Of(Files(("main.tf", "resource \"aws_security_group\" \"db\" {\n  name = \"db\"\n}\nresource \"aws_security_group_rule\" \"in\" {\n  security_group_id = aws_security_group.db.id\n}\nresource \"aws_db_instance\" \"orders\" {\n  vpc_security_group_ids = [aws_security_group.db.id]\n}\nresource \"aws_cloudwatch_metric_alarm\" \"a\" {\n  dimensions = { Id = aws_db_instance.orders.id }\n}\n")));
        Assert.Equal([("aws_db_instance.orders", 0), ("aws_security_group.db", 1), ("aws_security_group_rule.in", 2)], m.Behind("aws_db_instance.orders"));
    }

    sealed class Model(int number, string why) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { choices = new[] { new { message = new { content = System.Text.Json.JsonSerializer.Serialize(new { number, why }) } } } })) });
    }

    [Fact]
    public async Task Lists_changes_and_never_calls_one_the_cause()
    {
        var m = Of(Files(("compose.yml", Compose))); const string p = "compose.yml//"; var s = Suspects.Of(m, p + "api", [(p + "db", "aaa", "2027-01-01", 3, "newer database"), (p + "api", "bbb", "2027-01-01", 2, "faster totals"), (p + "api", "ccc", "2026-12-01", 1, "start"), (p + "db", "ccc", "2026-12-01", 1, "start"), (p + "web", "ddd", "2027-01-01", 4, "new look")], 10);
        Assert.Equal(["aaa", "bbb", "ccc"], s.List.Select(x => x.Commit)); Assert.Equal(1, s.First); Assert.Contains("Look first at bbb", s.Text()); Assert.Contains("db, one step away", s.Text());
        async Task<Suspects> Ask(int n, string why) => await s.InWords(new HttpClient(new Model(n, why)));
        var good = await Ask(1, "The database that api needs got a newer version."); Assert.True(good.ByModel); Assert.Equal(0, good.First); Assert.Contains("language model", good.Text());
        Assert.False((await Ask(1, "The newer database was the cause of it.")).ByModel); Assert.False((await Ask(9, "The database that api needs got a newer version.")).ByModel); Assert.False((await Ask(1, "It loses 5000 orders every single hour.")).ByModel);
        Assert.Contains("Look outside the code", Suspects.Of(m, p + "web", [], 10).Text());
    }

    [Fact]
    public void Draws_the_system()
    {
        var files = Files(("compose.yml", Compose)); var m = Of(files); string text = m.Mermaid([]), svg = m.Svg([]); Assert.Contains("p0[\"web\"]", text); Assert.Contains("p0 --> p1\n  p1 --> p2", text);
        var y = System.Xml.Linq.XDocument.Parse(svg); Assert.Equal(3, y.Descendants("rect").Count()); Assert.Equal(2, y.Descendants("path").Count(e => e.Attribute("class")?.Value == "line"));
        string order = Of(Files(("compose.yml", "services:\n  a:\n    image: x:1\n    depends_on: [z]\n  b:\n    image: x:1\n    depends_on: [y]\n  y:\n    image: x:1\n  z:\n    image: x:1\n"))).Svg([]); Assert.True(order.IndexOf(">z</text>") < order.IndexOf(">y</text>"));
        var odd = Of(Files(("compose.yml", "services:\n  \"a<b>\":\n    image: x:1\n    depends_on: [c]\n  c:\n    image: y:1\n"))); Assert.DoesNotContain("<b>", odd.Svg([])); Assert.Equal("", Of(Files(("compose.yml", "services:\n  a:\n    image: x:1\n"))).Svg([]));
    }

    const string Needs = "services:\n  web:\n    image: shop:1.0\n    environment:\n      TOKEN: ${API_TOKEN}\n      MODE: ${MODE:-fast}\n      KEY: $SMTP_KEY\n      PRICE: $$5\n      # OLD: ${OLD_ONE}\n";

    [Fact]
    public void Writes_down_settings_that_a_project_needs()
    {
        List<Fix> Open(Dictionary<string, string> f) => [.. Find(f).Where(x => x.Check == "unwritten-setting")];
        var files = Files(("compose.yml", Needs)); string made = Fixes.Rewrite(files, Open(files))[".env.example"]; Assert.EndsWith("out of git.\nAPI_TOKEN=\nSMTP_KEY=\n", made); files[".env.example"] = made; Assert.Empty(Open(files));
        foreach (var nl in new[] { "\n", "\r\n" }) { var some = Files(("compose.yml", Needs), (".env.example", $"A=1{nl}SMTP_KEY=")); Assert.Equal($"A=1{nl}SMTP_KEY={nl}API_TOKEN={nl}", Fixes.Rewrite(some, Open(some))[".env.example"]); }
        Assert.Empty(Open(Files(("compose.yml", "services:\n  a:\n    image: x:1\n    environment: { A: \"${ONE}\" }\n"))));
    }
}
