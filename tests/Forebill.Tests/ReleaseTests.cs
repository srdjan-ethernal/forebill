using Forebill.Estimation;
using Forebill.Loading;

namespace Forebill.Tests;

public class ReleaseTests
{
    static Dictionary<string, string> Files(params (string Path, string Text)[] f) => f.ToDictionary(x => x.Path, x => x.Text);
    static List<Fix> Find(Dictionary<string, string> f) => Fixes.Improve(Estimator.Run(Source.Load(f)), new Config { WholeHistory = true }, f);
    static Release Plan(Dictionary<string, string> old, Dictionary<string, string> now) { var open = Find(now); return Release.Plan(Comparison.Of(Estimator.Run(Source.Load(old)), Estimator.Run(Source.Load(now))), Drift.Of(Find(old), open), open, old, now, "v1"); }
    const string Compose = "services:\n  web:\n    image: shop:1.0\n";

    [Fact]
    public void Puts_migrations_around_the_program()
    {
        var old = Files(("compose.yml", Compose), ("db/migration/V1__a.sql", "CREATE TABLE users (id serial, name text);"));
        var now = new Dictionary<string, string>(old) { ["compose.yml"] = Compose.Replace("1.0", "2.0") + "    environment:\n      KEY: ${API_KEY}\n      MODE: ${MODE:-fast}\n", ["db/migration/V2__b.sql"] = "CREATE TABLE orders (id serial);", ["db/migration/V3__c.sql"] = "ALTER TABLE users DROP COLUMN name;" };
        var r = Plan(old, now); var order = r.Order.ToList();
        int make = order.FindIndex(o => o.Contains("V2__b")), start = order.FindIndex(o => o.StartsWith("Start")), drop = order.FindIndex(o => o.Contains("V3__c")); Assert.True(make >= 0 && make < start && start < drop, string.Join('\n', order));
        Assert.True(r.OneWay); Assert.Contains(r.Before, b => b.Contains("API_KEY") && !b.Contains("MODE")); Assert.Contains(r.Before, b => b.Contains("backup")); Assert.Contains("without a way back", r.Say); Assert.Contains("- [ ] ", r.Text());

        now.Remove("db/migration/V3__c.sql"); var easy = Plan(old, now); Assert.False(easy.OneWay); Assert.DoesNotContain(easy.Before, b => b.Contains("backup"));
        now["db/migration/V1__a.sql"] += "\n-- more\nCREATE TABLE z (id int);"; Assert.Contains(Plan(old, now).Before, b => b.Contains("V1__a") && b.Contains("as it was"));
        Assert.True(Plan(old, old).Empty); Assert.True(Plan(old, old.ToDictionary(f => f.Key, f => f.Value.Replace("\n", "\r\n"))).Empty);
    }

    [Fact]
    public void Knows_a_removed_database_from_a_renamed_one()
    {
        const string db = "resource \"aws_db_instance\" \"main\" {\n  engine = \"postgres\"\n  instance_class = \"db.t4g.micro\"\n  allocated_storage = 20\n}\n"; var old = Files(("main.tf", db));
        var gone = Plan(old, Files(("main.tf", "locals {}\n"))); Assert.True(gone.OneWay); Assert.Contains(gone.Before, b => b.Contains("the removal of aws_db_instance.main"));
        var moved = Plan(old, Files(("main.tf", db.Replace("\"main\"", "\"shop\"") + "moved {\n  from = aws_db_instance.main\n  to = aws_db_instance.shop\n}\n"))); Assert.False(moved.OneWay);
        Assert.Contains(Plan(old, Files(("main.tf", db + "variable \"token\" {\n  type = string\n}\nvariable \"size\" {\n  default = 1\n}\n"))).Before, b => b.Contains("var.token") && !b.Contains("var.size"));
    }

    [Fact]
    public void Stops_at_a_new_security_problem()
    {
        var old = Files(("shop/settings.py", "ALLOWED_HOSTS = ['a.example.com']\n")); var now = Files(("shop/settings.py", "ALLOWED_HOSTS = ['*']\n"));
        var r = Plan(old, now); Assert.Contains(r.Before, b => b.StartsWith("Solve this first") && b.Contains("shop/settings.py")); Assert.Contains("must be corrected", r.Say); Assert.Empty(Plan(now, old).Before);
    }

    const string Settings = "import os\nSECRET_KEY = 'django-insecure-9f8a7b6c5d4e'\nDEBUG = True\nALLOWED_HOSTS = ['*']\nINSTALLED_APPS = ['django.contrib.auth']\nCORS_ALLOW_ALL_ORIGINS = True\nDATABASES = {'default': {'PASSWORD': 'Tr0ub4dor-3x'}}\n";

    [Fact]
    public void Checks_settings_of_Django()
    {
        List<string> Checks(Dictionary<string, string> f, string path) => [.. Find(f).Where(x => x.Address == path).Select(x => x.Check).Order(StringComparer.Ordinal)];
        foreach (var t in new[] { Settings, Settings.Replace("\n", "\r\n") })
        {
            var files = Files(("shop/settings.py", t)); Assert.Equal(["any-host", "any-origin", "error-details", "secret-in-code"], Checks(files, "shop/settings.py"));
            string next = Fixes.Rewrite(files, Find(files))["shop/settings.py"]; Assert.Equal(t.Replace("DEBUG = True", "DEBUG = os.environ.get(\"DEBUG\") == \"1\""), next); Assert.DoesNotContain("error-details", Checks(Files(("shop/settings.py", next)), "shop/settings.py"));
        }
        // Another file with settings turns it off, a file for one computer is open on purpose, and other programs have a settings.py too.
        Assert.DoesNotContain("error-details", Checks(Files(("shop/settings/base.py", Settings), ("shop/settings/production.py", "from .base import *\nDEBUG = False\n")), "shop/settings/base.py"));
        Assert.Empty(Checks(Files(("shop/settings/local.py", Settings)), "shop/settings/local.py")); Assert.Empty(Checks(Files(("bot/settings.py", "DEBUG = True\n")), "bot/settings.py"));
        Assert.Empty(Checks(Files(("shop/settings.py", "import os\nSECRET_KEY = os.environ['KEY']\nDEBUG = False\nALLOWED_HOSTS = ['shop.example.com']\nDATABASES = {'default': {'PASSWORD': os.environ['DB']}}\n")), "shop/settings.py"));
    }
}
