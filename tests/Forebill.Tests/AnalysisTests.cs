using Forebill.Estimation;
using Forebill.Loading;
using Forebill.Pricing;

namespace Forebill.Tests;

public class AnalysisTests
{
    const string Provider = "provider \"aws\" {\n region = \"eu-central-1\"\n}\n";
    static decimal P(string key) => PriceBook.ForRegion("eu-central-1")!.Find(key)!.First;
    static Estimate Run(string tf, Config? c = null) => Estimator.Run(Source.Load(new Dictionary<string, string> { ["main.tf"] = Provider + tf }), c);
    static string Res(string type, string name, string body) => $"resource \"{type}\" \"{name}\" {{\n{body}\n}}\n";
    static readonly DateOnly Day = new(2026, 12, 28);
    const string Group = "resource \"aws_launch_template\" \"t\" {\n instance_type = \"m5.large\"\n}\nresource \"aws_autoscaling_group\" \"g\" {\n min_size = 2\n max_size = 8\n desired_capacity = 3\n launch_template {\n id = aws_launch_template.t.id\n }\n}\n";

    [Fact]
    public void Growth_stops_at_the_scaling_limit_and_usage_goes_through()
    {
        var e = Run(Group); var g = Analysis.Grow(e, [1, 100]);
        Assert.Equal(e.Total.Expected, g[0].Total); Assert.Equal(e.Total.High, g[1].Total); Assert.Equal(["aws_autoscaling_group.g"], g[1].AtLimit);
        var nat = Run(Res("aws_nat_gateway", "n", "")); Assert.Equal(730 * P("nat/hours") + 1000 * P("nat/gb"), Analysis.Grow(nat, [10])[0].Total);
    }

    [Fact]
    public void Commitments_cover_only_what_always_runs()
    {
        var c = Assert.Single(Analysis.Commitments(Run(Group), new()));
        Assert.Equal(2, c.Units); Assert.Equal(2 * 730 * (P("ec2/linux/m5.large") - P("ri1/ec2/linux/m5.large")), c.Saving);
        Assert.Empty(Analysis.Commitments(Run(Res("aws_instance", "dev", "instance_type = \"m5.large\"")), new()));
    }

    [Fact]
    public void Fit_takes_safe_changes_first_and_nothing_extra()
    {
        var e = Run(Res("aws_ebs_volume", "v", "type = \"gp2\"\nsize = 100") + Res("aws_instance", "a", "instance_type = \"m5.xlarge\"")); var config = new Config();
        var one = Analysis.Fit(e, config, e.Total.Expected - 1); Assert.True(one.Reached); Assert.Equal(Risk.Safe, Assert.Single(one.Steps).Risk);
        var all = Analysis.Fit(e, config, 0.01m); Assert.False(all.Reached); Assert.Equal(Estimator.Run(Fixes.Apply(e.Project, all.Steps), config).Total.Expected, all.After);
        Assert.Empty(Analysis.Fit(e, config, 100000).Steps);
    }

    [Fact]
    public void Extended_support_is_charged_and_foreseen()
    {
        string Db(string v) => Res("aws_db_instance", "d", $"engine = \"postgres\"\nengine_version = \"{v}\"\ninstance_class = \"db.m5.large\"\nallocated_storage = 20\nstorage_type = \"gp3\"");
        var c = new Config { Today = Day };
        Assert.Equal(2 * 730 * P("rds/extended/postgres13"), Run(Db("13.4"), c).Total.Expected - Run(Db("16.4"), c).Total.Expected);
        Assert.Equal(2 * 730 * P("rds/extended/yr3/postgres11"), Run(Db("11.22"), c).Total.Expected - Run(Db("16.4"), c).Total.Expected);
        var rise = Assert.Single(Analysis.Calendar(Run(Db("14.9")).Project, c)); Assert.Equal(new DateOnly(2027, 3, 1), rise.From); Assert.True(rise.PerMonth > 0); Assert.Equal(Day, c.Today);
    }

    [Fact]
    public void Lambda_can_cost_as_much_as_its_concurrency_allows()
    {
        var (most, _) = Analysis.Exposure(Run(Res("aws_lambda_function", "f", "memory_size = 1024\nreserved_concurrent_executions = 10")));
        Assert.Equal(PriceBook.ForRegion("eu-central-1")!.Find("lambda/gbs/x86_64")!.Cost(10 * 730 * 3600), most);
    }

    [Fact]
    public void Schedule_and_discount_and_rules()
    {
        string tf = Res("aws_instance", "dev", "instance_type = \"m5.large\"\nroot_block_device {\n volume_type = \"gp3\"\n volume_size = 10\n}\ntags = { Env = \"dev\", Team = \"x\" }"); decimal hour = P("ec2/linux/m5.large"), disk = 10 * P("ebs/storage/gp3");
        Assert.Equal(Math.Round(730 * 84m / 168 * hour + disk, 6), Math.Round(Run(tf, Config.Parse("schedule \"aws_instance.dev\" {\n hours_per_week = 84\n}")).Total.Expected, 6));
        Assert.Equal((730 * hour + disk) * 0.9m, Run(tf, Config.Parse("discount \"aws\" {\n percent_off = 10\n}")).Total.Expected);
        List<Violation> Check(string config) { var c = Config.Parse(config); c.Today = Day; var e = Run(tf, c); return Policy.Check(e, c, null, Fixes.Find(e, c)); }
        Assert.Contains(Check("tags {\n values = { Team = [\"a\", \"b\"] }\n}"), v => v.Blocks && v.Message.Contains("Team = x"));
        Assert.Single(Check("allow \"sizes\" {\n type = \"aws_instance\"\n attribute = \"instance_type\"\n matches = \"^t3\"\n}"));
        Assert.Empty(Check("allow \"sizes\" {\n type = \"aws_instance\"\n attribute = \"instance_type\"\n matches = \"^t3\"\n only = \"production\"\n}"));
        Assert.Contains(Check("check \"arm\" {\n level = \"block\"\n}"), v => v.Blocks && v.Rule == "arm");
        Assert.Empty(Check("check \"arm\" {}\nignore \"aws_instance.*\" {\n rule = \"arm\"\n reason = \"no ARM build\"\n until = \"2027-01-31\"\n}"));
        Assert.Contains(Check("check \"arm\" {}\nignore \"aws_instance.*\" {\n reason = \"old\"\n until = \"2026-01-31\"\n}"), v => v.Rule == "arm");
        Assert.Contains(Check("budget \"x\" {\n tag = \"Team=x\"\n monthly = 1\n}"), v => v.Rule == "budget x" && v.Blocks);
        Assert.Throws<Forebill.Hcl.HclException>(() => Config.Parse("usage \"a.b\" {\n data_gbb = 1\n}"));
    }

    [Fact]
    public void Real_bill_gives_usage_discount_and_what_is_missing()
    {
        var e = Run(Res("aws_nat_gateway", "n", "")); var nat = e.Resources[0].Lines.Single(l => l.UsageKey == "data_gb");
        string csv = "SkuId,ServiceName,ResourceId,ConsumedQuantity,EffectiveCost,ListCost,ChargePeriodStart,ChargeCategory\n" + $"{nat.Price.Sku},EC2,nat-1,250,9,10,2026-11-01T00:00:00Z,Usage\n{nat.Price.Sku},EC2,nat-1,250,9,10,2026-11-30T00:00:00Z,Usage\nXYZ,\"Other, service\",r,1,18,20,2026-11-10T00:00:00Z,Usage\n,Tax,,1,99,99,2026-11-10T00:00:00Z,Tax\n";
        var (items, months) = RealBill.Read(new StringReader(csv)); var r = RealBill.Compare(e, items, 1);
        Assert.InRange(months, 0.9m, 1.1m); Assert.Equal(500, Assert.Single(r.Usage).Real); Assert.Equal(10, r.Discount); Assert.Equal("Other, service", Assert.Single(r.NotInCode).Service);
        var learned = Config.Parse(RealBill.ToConfig(r)); Assert.Equal(500, learned.UsageOf(e.Resources[0].Resource, "data_gb")!.Value.Expected);
    }

    [Fact]
    public void Reports_escape_what_comes_from_the_code()
    {
        var e = Run(Res("aws_ebs_volume", "v", "for_each = { \"=<script>\" = 1 }\ntype = \"gp2\"\nsize = 100")); var f = Fixes.Find(e);
        Assert.DoesNotContain("<script>", Report.As("html", e, f, [], null));
        System.Text.Json.JsonDocument.Parse(Report.As("sarif", e, f, [], null)); System.Text.Json.JsonDocument.Parse(Report.As("slack", e, f, [], null));
        System.Xml.Linq.XDocument.Parse(Report.As("junit", e, f, [new(true, "a<b", "x\"y", "1 < 2 & 3")], null));
    }

    [Fact]
    public void Every_check_has_a_name_and_every_free_type_has_no_price()
    {
        Assert.All(Estimator.Supported.Values.SelectMany(v => v), t => Assert.False(Estimator.IsKnownFree(t)));
        Assert.False(Estimator.IsKnownFree("aws_msk_serverless_cluster")); Assert.False(Estimator.IsKnownFree("azurerm_managed_redis"));
    }
}
