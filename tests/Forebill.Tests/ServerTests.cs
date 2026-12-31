using System.Net;
using System.Text.Json.Nodes;
using Forebill.Estimation;
using Forebill.Loading;

namespace Forebill.Tests;

public class ServerTests
{
    static List<Fix> Find(Dictionary<string, string> f, Config? c = null) => Fixes.Improve(Estimator.Run(Source.Load(f)), c, f);
    static List<Fix> Find(string text, string path) => Find(new Dictionary<string, string> { [path] = text });
    static string[] Of(string text, string path = "nginx.conf") => [.. Find(text, path).Select(f => f.Check).Order(StringComparer.Ordinal)];
    static string[] Sql(string text) => Of(text, "db/migrations/V2__x.sql");

    const string Bad = """
        # The shop
        upstream app { server app:8080; }
        server {
            listen 80;
            server_name shop.example;
            location / { proxy_pass http://app; }
        }
        server {
            listen 443 ssl;
            server_name shop.example;
            ssl_protocols TLSv1 TLSv1.2;
            access_log off;
            add_header X-Frame-Options DENY;
            root /var/www;
            location /files { alias /data/files/; autoindex on; }
            location /old { return 301 https://$host$uri; }
            location /api { add_header X-Kind api; proxy_pass http://app; }
            location /go { proxy_pass http://$arg_to; }
        }

        """;

    [Theory, InlineData("\n"), InlineData("\r\n")]
    public void Finds_problems_of_a_web_server(string nl)
    {
        string text = Bad.ReplaceLineEndings(nl); const string path = "deploy/nginx/shop.conf"; var all = Find(text, path);
        Assert.Equal(["browser-cache", "compression", "folder-listing", "http2", "lost-headers", "old-tls", "open-proxy", "path-escape", "plain-http", "redirect-text", "server-version", "site-logs", "upstream-connections"], all.Select(f => f.Check).Order(StringComparer.Ordinal));
        string next = Fixes.Rewrite(new Dictionary<string, string> { [path] = text }, all)[path]; Assert.DoesNotContain(Find(next, path), f => f.Edits.Count > 0);
        foreach (var part in new[] { "listen 443 ssl http2;", "ssl_protocols TLSv1.2 TLSv1.3;", "autoindex off;", "location /files/ {", "https://$host$request_uri;", "# The shop", $"server {{{nl}    " }) Assert.Contains(part, next);
        Assert.Equal(nl == "\n" ? 0 : next.Count(c => c == '\n'), next.Count(c => c == '\r'));
    }

    [Fact]
    public void Leaves_good_and_foreign_files_alone()
    {
        const string main = "http {\n  gzip on;\n  server_tokens off;\n  include conf.d/*.conf;\n}\n", site = "server {\n  listen 443 ssl;\n  http2 on;\n  location / { proxy_pass http://app; }\n}\n";
        Assert.Empty(Find(new Dictionary<string, string> { ["nginx.conf"] = main, ["conf.d/a.conf"] = site }));
        Assert.Empty(Of("{% if x %} server { listen 80; } {% endif %}")); Assert.Empty(Of("server { listen 80;")); Assert.Empty(Of("server { } }")); Assert.Empty(Of("")); Assert.Empty(Of(Bad, "apache.conf"));
        Assert.Empty(Of("server {\n  listen 80;\n  return 301 https://$host$request_uri;\n}\n"));
        // A folder that is set but never used, because everything goes to the application.
        Assert.DoesNotContain("browser-cache", Of("server {\n  root /var/www;\n  location / { proxy_pass http://x; }\n}\n"));
        // Brackets in quotes, variables and scripts are not blocks.
        Assert.Equal(["compression", "server-version"], Of("server {\n  listen ${PORT};\n  set $a \"}\";\n  content_by_lua_block { if x then y({}) end }\n  location ~ \"^/a{2}$\" { proxy_pass http://x; }\n}\n"));
        Assert.DoesNotContain("path-escape", Of("server { location ~ /files { alias /data/; } location = /a { alias /b/; } location /c { alias /d; } }"));
        var told = Find("server { location / { proxy_set_header X-Api-Key abcd1234efgh; proxy_pass http://x; } }", "nginx.conf").Single(f => f.Check == "secret-in-code"); Assert.DoesNotContain("abcd1234", told.Why + told.Manual);
    }

    [Fact]
    public void Finds_dangerous_database_changes()
    {
        Assert.Equal(["data-loss"], Sql("ALTER TABLE users DROP COLUMN phone;")); Assert.Equal(["data-loss"], Sql("DROP TABLE IF EXISTS \"public\".\"users\";")); Assert.Equal(["whole-table"], Sql("UPDATE users SET active = true;")); Assert.Equal(["whole-table"], Sql("delete from users;"));
        Assert.Equal(["required-column"], Sql("ALTER TABLE users ADD COLUMN age int NOT NULL;")); Assert.Equal(["rename-in-use"], Sql("ALTER TABLE users RENAME COLUMN a TO b;")); Assert.Equal(["secret-in-code"], Sql("CREATE USER shop WITH PASSWORD 'hunter2-long';"));
        Assert.Equal(["table-lock"], Sql("CREATE EXTENSION citext;\nCREATE INDEX i ON users (a);")); Assert.Equal(["table-lock"], Sql("ALTER TABLE users ADD COLUMN x jsonb;\nALTER TABLE users ADD CONSTRAINT f FOREIGN KEY (a) REFERENCES b (id);")); Assert.Equal(["table-lock"], Sql("ALTER TABLE `users` MODIFY COLUMN `a` bigint;"));
        Assert.All(Find("DROP TABLE users;", "db/migrations/V2__x.sql"), f => Assert.Empty(f.Edits));
    }

    [Fact]
    public void Leaves_harmless_database_changes_alone()
    {
        foreach (var ok in new[]
        {
            "CREATE TABLE a (id serial NOT NULL, b jsonb);\nCREATE INDEX i ON a (b);\nINSERT INTO a (b) VALUES ('{}');\nUPDATE a SET b = '1';", "-- DROP TABLE users;\n/* DELETE FROM users; */ SELECT 'DROP TABLE x; DELETE FROM y;';", "CREATE INDEX CONCURRENTLY i ON users (a);",
            "ALTER TABLE users ADD COLUMN x timestamptz NOT NULL DEFAULT now();", "ALTER TABLE users ADD COLUMN x int;", "DELETE FROM users WHERE id = 1;\nUPDATE users SET a = 1 WHERE b = 2;", "ALTER TABLE users DROP CONSTRAINT c;", "ALTER TABLE users ALTER COLUMN a DROP NOT NULL;", "ALTER TABLE users ALTER COLUMN a DROP DEFAULT;",
            "DO $$ BEGIN DELETE FROM users; END $$;", "PRAGMA foreign_keys=OFF;\nCREATE TABLE \"new_User\" (id int);\nINSERT INTO \"new_User\" SELECT id FROM \"User\";\nDROP TABLE \"User\";\nALTER TABLE \"new_User\" RENAME TO \"User\";", "CREATE USER a WITH PASSWORD '${PASSWORD}';", "ALTER TABLE users ADD CONSTRAINT c CHECK (a > 0) NOT VALID, ADD COLUMN j jsonb;",
        }) Assert.True(Sql(ok).Length == 0, ok + " -> " + string.Join(",", Sql(ok)));
        Assert.Empty(Of("DROP TABLE a;", "db/migrations/2.down.sql")); Assert.Empty(Of("DROP TABLE a;", "reports/a.sql"));
    }

    [Fact]
    public void Reads_the_newest_migration_and_all_new_ones_in_a_comparison()
    {
        var f = new Dictionary<string, string> { ["m/migrations/V9__a.sql"] = "DROP TABLE a;", ["m/migrations/V10__b.sql"] = "DROP TABLE b;" }; Assert.Equal(["m/migrations/V10__b.sql"], Find(f).Select(x => x.Address));
        var all = new Config { WholeHistory = true }; var next = new Dictionary<string, string>(f) { ["m/migrations/V11__c.sql"] = "DROP TABLE c;", ["m/migrations/V12__d.sql"] = "SELECT 1;" }; var d = Drift.Of(Find(f, all), Find(next, all));
        Assert.Equal(["m/migrations/V11__c.sql"], d.Added.Select(x => x.Address)); Assert.Empty(d.Solved); Assert.Equal(0, d.Stayed);
    }

    [Fact]
    public void An_accepted_risk_is_quiet_until_its_day()
    {
        var f = new Dictionary<string, string> { ["db/migrations/1.sql"] = "DROP TABLE a;", ["compose.yml"] = "services:\n  db:\n    image: x:1\n    ports: [\"5432:5432\"]\n" }; var hit = Find(f).Single(x => x.Check == "data-loss"); var day = new DateOnly(2027, 1, 10);
        string text = Policy.Accept("currency = \"EUR\"\n", hit, "Nobody uses \"a\" ${x} \\ any more", day); var c = Config.Parse(text); Assert.Equal("EUR", c.Currency); Assert.Equal("Nobody uses \"a\" ${x} \\ any more", c.Exemptions[0].Reason);
        c.Today = day; Assert.DoesNotContain(Find(f, c), x => x.Check == "data-loss"); Assert.Contains(Find(f, c), x => x.Check == "open-port"); c.Today = day.AddDays(1); Assert.Contains(Find(f, c), x => x.Check == "data-loss"); Assert.Throws<ArgumentException>(() => Policy.Accept("", hit, " no ", null));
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
    public async Task An_explanation_says_only_what_is_known()
    {
        var files = new Dictionary<string, string> { ["nginx.conf"] = Bad }; var e = Estimator.Run(Source.Load(files)); var all = Fixes.Improve(e, null, files); var f = all.Single(x => x.Check == "folder-listing"); string code = Explain.Code(f, e, files); Assert.Contains("autoindex on", code);
        string Say(string harm) => new JsonObject { ["what"] = "Anyone who opens /files sees all the names.", ["harm"] = harm, ["after"] = "Open the folder and look for an error page." }.ToJsonString();
        var m = new Model(Say("A stranger could find a private file.")); var good = await Explain.Make(f, code, new HttpClient(m)); Assert.True(good.ByModel); Assert.Contains("A stranger", Explain.Text(f, good)); Assert.Contains("autoindex", m.Sent);
        foreach (var bad in new[] { null, "x", "[]", "{}", Say("It will cost 90000 dollars next month."), Say("See https://bad.example for more."), Say("The secret_table is open to all people."), Say("short") }) { var p = await Explain.Make(f, code, new HttpClient(new Model(bad))); Assert.False(p.ByModel); Assert.Equal(f.Why, p.What); }
        // Code next to a secret never leaves the program.
        var hidden = new Dictionary<string, string> { ["nginx.conf"] = "server {\n  proxy_set_header X-Api-Key abcd1234efgh;\n  location /a { autoindex on; }\n}\n" }; var h = Estimator.Run(Source.Load(hidden)); Assert.All(Fixes.Improve(h, null, hidden), x => Assert.Equal("", Explain.Code(x, h, hidden)));
    }
}
