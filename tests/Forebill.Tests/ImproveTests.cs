using Forebill.Estimation;
using Forebill.Loading;

namespace Forebill.Tests;

public class ImproveTests
{
    const string Provider = "provider \"aws\" {\n  region = \"eu-central-1\"\n}\n";
    static List<Fix> Find(Dictionary<string, string> files, string config = "") { var c = Config.Parse(config); return Fixes.Improve(Estimator.Run(Source.Load(files), c), c, files); }
    static List<Fix> Find(string tf, string config = "") => Find(new Dictionary<string, string> { ["main.tf"] = Provider + tf }, config);
    static Dictionary<string, string> Shop()
    {
        string root = AppContext.BaseDirectory; while (!Directory.Exists(Path.Combine(root, "samples"))) root = Path.GetDirectoryName(root)!; root = Path.Combine(root, "samples", "shop");
        return new[] { "main.tf", "web/index.html", "web/Dockerfile", ".github/workflows/deploy.yml" }.ToDictionary(n => n, n => File.ReadAllText(Path.Combine(root, n)).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Every_check_is_described_once()
    {
        Assert.Empty(Fixes.Improvements.Keys.Intersect(Fixes.Catalog.Keys)); Assert.DoesNotContain(Fixes.Improvements.Values, v => v.Area == Area.Cost);
        Assert.True(Fixes.TryArea("Security", out var a) && a == Area.Security && Fixes.TryArea("all", out var all) && all is null); Assert.False(Fixes.TryArea("money", out _)); Assert.False(Fixes.TryArea("1", out _));
    }

    [Theory, InlineData("\n"), InlineData("\r\n")]
    public void What_is_written_can_be_read_and_is_not_offered_again(string ending)
    {
        var files = Shop().ToDictionary(f => f.Key, f => f.Value.ReplaceLineEndings(ending)); var first = Find(files); var ready = first.Where(f => f.Edits.Count > 0).ToList();
        Assert.Equal(Enum.GetValues<Area>().Where(a => a != Area.Cost), first.Select(f => f.Area).Distinct().Order()); Assert.True(ready.Count > 12);
        var next = Fixes.Rewrite(files, ready); var project = Source.Load(next); Assert.Empty(project.Diagnostics);
        Assert.Empty(Find(next).Where(f => f.Edits.Count > 0).Select(f => f.Id));
        Assert.Contains(project.Resources, r => r.Type == "aws_cloudwatch_dashboard"); Assert.Equal(4, project.Resources.Count(r => r.Type == "aws_cloudwatch_metric_alarm"));
        if (ending == "\r\n") Assert.All(next.Values, t => Assert.DoesNotContain("\n", t.Replace("\r\n", "")));
    }

    [Fact]
    public void The_cost_of_an_improvement_is_the_difference_between_two_estimates()
    {
        var files = new Dictionary<string, string> { ["main.tf"] = Provider + "resource \"aws_db_instance\" \"d\" {\n  engine = \"postgres\"\n  instance_class = \"db.m7g.large\"\n  allocated_storage = 100\n}\n" };
        var standby = Find(files).Single(f => f.Check == "database-standby"); Assert.Equal(Risk.Decide, standby.Risk);
        decimal Total(IReadOnlyDictionary<string, string> f) => Estimator.Run(Source.Load(f)).Total.Expected;
        Assert.Equal(Math.Round(Total(Fixes.Rewrite(files, [standby])) - Total(files), 6), Math.Round(-standby.Saving.Expected, 6)); Assert.True(standby.Saving.Expected < 0);
    }

    [Fact]
    public void Dangerous_changes_are_never_written()
    {
        // These make Terraform delete the data, so there is only advice.
        var all = Find("resource \"aws_db_instance\" \"d\" {\n  engine = \"postgres\"\n  instance_class = \"db.m7g.large\"\n  allocated_storage = 100\n}\nresource \"aws_ebs_volume\" \"v\" {\n  size = 10\n}\n").Where(f => f.Check == "encryption").ToList();
        Assert.Equal(2, all.Count); Assert.All(all, f => { Assert.Empty(f.Edits); Assert.NotNull(f.Manual); });
    }

    [Fact]
    public void Good_or_unknown_settings_are_left_alone()
    {
        string good = "resource \"aws_db_instance\" \"d\" {\n  engine = \"postgres\"\n  instance_class = \"db.m7g.large\"\n  allocated_storage = 100\n  storage_type = \"gp3\"\n  backup_retention_period = 14\n  max_allocated_storage = 500\n  multi_az = true\n  deletion_protection = true\n  storage_encrypted = true\n  enabled_cloudwatch_logs_exports = [\"postgresql\"]\n}\n";
        Assert.All(Find(good), f => Assert.Contains(f.Check, new[] { "alarm", "dashboard" }));
        Assert.DoesNotContain(Find(good.Replace("backup_retention_period = 14", "backup_retention_period = var.days") + "variable \"days\" {}\n"), f => f.Check == "database-backup");
        // Templates in other formats are read for their price, so a missing setting there says nothing.
        Assert.Empty(Find(new Dictionary<string, string> { ["t.yaml"] = "Resources:\n  D:\n    Type: AWS::RDS::DBInstance\n    Properties:\n      Engine: postgres\n      DBInstanceClass: db.m7g.large\n      AllocatedStorage: 20\n" }));
        Assert.DoesNotContain(Find("resource \"aws_security_group\" \"w\" {\n  ingress {\n    from_port = 443\n    to_port = 443\n    protocol = \"tcp\"\n    cidr_blocks = [\"0.0.0.0/0\"]\n  }\n}\n"), f => f.Check == "open-port");
        Assert.Single(Find("resource \"aws_security_group\" \"w\" {\n  ingress {\n    from_port = 0\n    to_port = 65535\n    protocol = \"tcp\"\n    cidr_blocks = [\"0.0.0.0/0\"]\n  }\n}\n"), f => f.Check == "open-port");
    }

    [Fact]
    public void Rules_and_exceptions_work_for_the_new_checks()
    {
        const string db = "resource \"aws_db_instance\" \"d\" {\n  engine = \"postgres\"\n  instance_class = \"db.m7g.large\"\n  allocated_storage = 100\n}\n"; var files = new Dictionary<string, string> { ["main.tf"] = Provider + db };
        List<Violation> Rules(string config) { var c = Config.Parse(config); var e = Estimator.Run(Source.Load(files), c); return Policy.Check(e, c, null, Fixes.Find(e, c, files), files); }
        Assert.True(Assert.Single(Rules("check \"database-backup\" {}"), v => v.Rule == "database-backup").Blocks); Assert.DoesNotContain(Rules("check \"*\" {}"), v => v.Rule == "database-backup");
        Assert.DoesNotContain(Find(db, "check \"database-backup\" {\n  level = \"off\"\n}"), f => f.Check == "database-backup");
        Assert.DoesNotContain(Find(db, "ignore \"aws_db_instance.d\" {\n  rule = \"database-backup\"\n  reason = \"copied elsewhere\"\n}"), f => f.Check == "database-backup");
    }

    [Fact]
    public void Pages_and_pipelines_are_changed_in_the_right_place()
    {
        var files = new Dictionary<string, string>
        {
            ["a.html"] = "<html lang=\"en\"><head><meta name=\"viewport\" content=\"w\"><!-- <script src=\"no.js\"></script> --><script src=\"a.js\"></script><script defer src=\"b.js\"></script><script>var x = '<script src=\"c.js\">';</script></head><body></body></html>",
            [".github/workflows/x.yml"] = "permissions: {}\njobs:\n  a:\n    timeout-minutes: 5\n    runs-on: ubuntu-latest\n    steps: []\n  b:\n    runs-on: ubuntu-latest\n    steps: []\n", ["renovate.json"] = "",
        };
        var all = Find(files); Assert.Equal(["job-timeout", "page-scripts"], all.Select(f => f.Check).Order()); var next = Fixes.Rewrite(files, all);
        Assert.Contains("<script defer src=\"a.js\">", next["a.html"]); Assert.Contains("<!-- <script src=\"no.js\">", next["a.html"]); Assert.Contains("'<script src=\"c.js\">'", next["a.html"]);
        Assert.Equal(files[".github/workflows/x.yml"].Replace("  b:\n    runs-on: ubuntu-latest\n", "  b:\n    runs-on: ubuntu-latest\n    timeout-minutes: 30\n"), next[".github/workflows/x.yml"]);
    }

    [Fact]
    public void Every_example_folder_can_be_reviewed()
    {
        string root = AppContext.BaseDirectory; while (!Directory.Exists(Path.Combine(root, "samples"))) root = Path.GetDirectoryName(root)!;
        foreach (var folder in Directory.GetDirectories(Path.Combine(root, "samples")))
        {
            var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Where(f => f.EndsWith(".tf") || f.EndsWith(".yaml") || f.EndsWith(".yml") || f.EndsWith(".json")).ToDictionary(f => Path.GetRelativePath(folder, f).Replace('\\', '/'), File.ReadAllText);
            if (files.Count > 0) Find(files);
        }
        string pod = "apiVersion: apps/v1\nkind: Deployment\nmetadata:\n  name: web\nspec:\n  replicas: 1\n  template:\n    spec:\n      containers:\n        - name: web\n          image: web:1\n          ports:\n            - containerPort: 80\n          resources:\n            requests:\n              cpu: 500m\n              memory: 512Mi\n";
        Assert.Contains(Find(new Dictionary<string, string> { ["web.yaml"] = pod }), f => f.Check == "health-check");
    }
}
