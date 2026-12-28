using System.Text;
using Forebill.Estimation;
using Forebill.Loading;
using Forebill.Pricing;

namespace Forebill.Tests;

public class EstimateTests
{
    const string Provider = "provider \"aws\" {\n  region = \"eu-central-1\"\n}\n";
    static Dictionary<string, string> Tf(string text) => new() { ["main.tf"] = Provider + text };
    static Estimate Run(string text, string config = "") => Estimator.Run(TerraformLoader.Load(Tf(text)), Config.Parse(config));
    static decimal P(string key) => PriceBook.ForRegion("eu-central-1")!.Find(key)!.First;

    [Fact]
    public void Shipped_prices_match_the_aws_price_list()
    {
        // Read by hand from the eu-central-1 files published in December 2026.
        Assert.Equal(0.052m, P("nat/hours"));
        Assert.Equal(0.0952m, P("ebs/storage/gp3"));
        Assert.Equal(0.0476m, P("ebs/throughput/gp3"));
        Assert.Equal(0.074m, P("rds/postgres/single/db.t4g.medium"));
        Assert.Equal(0.0288m, P("cache/valkey/cache.t4g.small"));
        Assert.Equal(0.306m, P("dynamodb/storage"));
        Assert.Equal(0.63m, P("logs/ingest"));
        Assert.Equal(4, PriceBook.ForRegion("eu-central-1")!.Find("transfer/out")!.Tiers.Length);
    }

    [Fact]
    public void Every_shipped_region_has_the_same_core_prices()
    {
        Assert.Equal(["eu-central-1", "eu-north-1", "eu-west-1", "us-east-1", "us-east-2", "us-west-2"], PriceBook.ShippedRegions.Where(r => Clouds.Of(r) == Cloud.Aws));
        foreach (var region in PriceBook.ShippedRegions.Where(r => Clouds.Of(r) == Cloud.Aws))
        {
            var book = PriceBook.ForRegion(region)!;
            foreach (var key in new[] { "ec2/linux/m5.large", "ec2/windows/m5.large", "ebs/storage/gp2", "ebs/storage/gp3", "ebs/storage/io1", "ebs/iops/gp3", "ebs/iops/io1", "ebs/iops/io2", "ebs/throughput/gp3", "nat/hours", "nat/gb",
                "vpc/ipv4", "elb/application/hours", "elb/application/lcu", "elb/network/lcu", "elb/classic/gb", "rds/postgres/single/db.m5.large", "rds/mysql/multi/db.m5.large", "rds/mariadb/single/db.m5.large", "rds/storage/gp2/single", "rds/storage/gp3/multi", "rds/iops/gp3/single", "rds/iops/io1/multi",
                "rds/backup", "aurora/storage", "aurora/io", "aurora/acu", "rds/aurora-postgresql/single/db.r6g.large", "lambda/gbs/arm64", "lambda/requests/x86_64", "s3/storage", "s3/write", "s3/read", "cache/redis/cache.m5.large", "cache/memcached/cache.m5.large",
                "dynamodb/write", "dynamodb/rcu", "dynamodb/wcu", "eks/cluster", "fargate/cpu/arm64", "fargate/memory/x86_64", "logs/ingest", "logs/storage", "cloudwatch/alarm", "kms/key", "kms/requests", "secrets/secret", "sqs/fifo", "efs/storage", "ecr/storage", "vpce/hours", "vpce/gb", "route53/zone", "opensearch/m5.large.search", "opensearch/storage/gp3", "transfer/out", "ec2/credits/t3" })
                Assert.True(book.Find(key) is { First: > 0 }, $"{region} has no {key}");
        }
    }

    [Fact]
    public void Tiers_are_charged_step_by_step()
    {
        var p = new Price("x", "s", [new(0, 1m), new(10, 0.5m)]);
        Assert.Equal(5m, p.Cost(5)); Assert.Equal(10m, p.Cost(10)); Assert.Equal(15m, p.Cost(20)); Assert.Equal(0, p.Cost(0));
    }

    [Fact]
    public void Instance_with_disk()
    {
        var e = Run("resource \"aws_instance\" \"a\" {\n instance_type = \"m5.large\"\n root_block_device {\n volume_type = \"gp3\"\n volume_size = 100\n iops = 4000\n throughput = 225\n }\n}");
        Assert.Equal(730 * P("ec2/linux/m5.large") + 100 * P("ebs/storage/gp3") + 1000 * P("ebs/iops/gp3") + 100 * P("ebs/throughput/gp3"), e.Total.Expected);
        Assert.Equal(e.Total.Low, e.Total.High);
    }

    [Fact]
    public void Count_and_for_each_and_modules()
    {
        var files = Tf("module \"a\" {\n source = \"./disk\"\n for_each = toset([\"x\", \"y\"])\n size = each.key == \"x\" ? 10 : 20\n}\nresource \"aws_ebs_volume\" \"v\" {\n count = 3\n type = \"gp3\"\n size = 10 * (count.index + 1)\n}");
        files["disk/main.tf"] = "variable \"size\" {}\nresource \"aws_ebs_volume\" \"v\" {\n type = \"gp3\"\n size = var.size\n}";
        var e = Estimator.Run(TerraformLoader.Load(files));
        Assert.Equal(90 * P("ebs/storage/gp3"), e.Total.Expected);
        Assert.Contains(e.Resources, r => r.Resource.Address == "module.a[\"y\"].aws_ebs_volume.v");
        Assert.All(e.Resources, r => Assert.Equal("eu-central-1", r.Resource.Region));
    }

    [Fact]
    public void Scaling_limits_become_the_range()
    {
        var e = Run("resource \"aws_launch_template\" \"t\" {\n instance_type = \"m5.large\"\n}\nresource \"aws_autoscaling_group\" \"g\" {\n min_size = 1\n desired_capacity = 2\n max_size = 10\n launch_template {\n id = aws_launch_template.t.id\n }\n}");
        var line = e.Resources.Single(r => r.Resource.Type == "aws_autoscaling_group").Lines[0];
        Assert.Equal((730m, 1460m, 7300m), (line.Quantity.Low, line.Quantity.Expected, line.Quantity.High));
        Assert.Equal(Basis.Scaling, line.Basis);
    }

    [Theory]
    [InlineData("resource \"aws_instance\" \"a\" {\n instance_type = var.size\n}\nvariable \"size\" {}", "variable size has no value")]
    [InlineData("resource \"aws_msk_connector\" \"a\" {\n}", "not supported yet")]
    [InlineData("resource \"aws_instance\" \"a\" {\n instance_type = \"m99.huge\"\n}", "no price for ec2/linux/m99.huge")]
    [InlineData("resource \"google_compute_instance\" \"a\" {\n}", "machine_type is not set")]
    [InlineData("resource \"aws_db_instance\" \"a\" {\n engine = \"db2-se\"\n instance_class = \"db.m5.large\"\n}", "db2-se is not supported")]
    public void What_cannot_be_priced_is_named(string tf, string reason)
    {
        var r = Assert.Single(Run(tf).NotPriced);
        Assert.Contains(reason, r.Reason);
    }

    [Fact]
    public void Remote_modules_are_reported() =>
        Assert.Contains(TerraformLoader.Load(Tf("module \"vpc\" {\n source = \"terraform-aws-modules/vpc/aws\"\n}")).Diagnostics, d => d.Message.Contains("not in this estimate"));

    [Fact]
    public void Given_usage_replaces_the_assumption_and_specific_wins()
    {
        const string nat = "resource \"aws_nat_gateway\" \"n\" {\n count = 2\n}";
        var e = Run(nat, "usage \"aws_nat_gateway\" {\n data_gb = 100\n}\nusage \"aws_nat_gateway.n[1]\" {\n data_gb = [0, 50, 200]\n}");
        Assert.Equal(new Quantity(100, 100, 100), e.Resources[0].Lines[1].Quantity);
        Assert.Equal(new Quantity(0, 50, 200), e.Resources[1].Lines[1].Quantity);
        Assert.Equal(Basis.Given, e.Resources[0].Lines[1].Basis);
        Assert.Equal(Basis.Assumed, Run(nat).Resources[0].Lines[1].Basis);
    }

    [Fact]
    public void Own_prices()
    {
        const string tf = "resource \"aws_nat_gateway\" \"n\" {\n}";
        Assert.Equal(P("nat/hours") * 730 * 0.8m, Run(tf, "price \"nat/*\" {\n percent_off = 20\n}").Resources[0].Lines[0].Cost.Expected);
        Assert.Equal(7.3m, Run(tf, "price \"nat/hours\" {\n amount = 0.01\n}").Resources[0].Lines[0].Cost.Expected);
    }

    [Theory]
    [InlineData("budgett {\n}")]
    [InlineData("budget {\n monthly = \"many\"\n}")]
    [InlineData("usage \"x\" {\n data_gb = [5, 1]\n}")]
    [InlineData("deny \"x\" {\n type = \"a\"\n attribute = \"b\"\n matches = \"(\"\n}")]
    [InlineData("budget {\n mothly = 5\n}")]
    public void Mistakes_in_the_config_are_errors(string text) => Assert.Throws<Forebill.Hcl.HclException>(() => Config.Parse(text));

    [Fact]
    public void Rules()
    {
        const string tf = "resource \"aws_instance\" \"a\" {\n instance_type = \"p4d.24xlarge\"\n tags = { Team = \"x\" }\n}";
        var config = Config.Parse("allowed_regions = [\"us-east-1\"]\nbudget {\n monthly = 10\n level = \"warn\"\n}\ntags {\n required = [\"Owner\"]\n}\ndeny \"gpu\" {\n type = \"aws_instance\"\n attribute = \"instance_type\"\n matches = \"^p\"\n}");
        var v = Policy.Check(Estimator.Run(TerraformLoader.Load(Tf(tf)), config), config);
        Assert.Equal(["gpu", "regions", "tags"], v.Where(x => x.Blocks).Select(x => x.Rule).Order());
        Assert.Equal("budget", v.Single(x => !x.Blocks).Rule);
    }

    [Fact]
    public void A_fix_edits_only_its_own_value_and_the_saving_is_real()
    {
        var files = Tf("# keep me\nresource \"aws_ebs_volume\" \"v\" {\n  size = 2000 # big\n  type = \"gp2\"\n}\n");
        var before = Estimator.Run(TerraformLoader.Load(files));
        var fix = Assert.Single(Fixes.Find(before, null, files));
        var next = Fixes.Rewrite(files, [fix]);
        Assert.Equal(Provider + "# keep me\nresource \"aws_ebs_volume\" \"v\" {\n  throughput = 250\n  iops = 6000\n  size = 2000 # big\n  type = \"gp3\"\n}\n", next["main.tf"]);
        var after = Estimator.Run(TerraformLoader.Load(next));
        Assert.Equal(before.Total.Expected - after.Total.Expected, fix.Saving.Expected);
        Assert.Equal(Risk.Safe, fix.Risk);
    }

    [Fact]
    public void A_fix_on_a_template_saves_in_its_group()
    {
        var files = new Dictionary<string, string> { ["main.tf"] = File.ReadAllText(Sample("shop/main.tf")) };
        var before = Estimator.Run(TerraformLoader.Load(files));
        var all = Fixes.Find(before, null, files);
        Assert.Contains(all, f => f.Address == "aws_launch_template.web" && f.Saving.Expected > 0);
        var picked = Fixes.Pick(all, Risk.Check);
        var next = Fixes.Rewrite(files, picked);
        var after = Estimator.Run(TerraformLoader.Load(next));
        Assert.Empty(after.NotPriced);
        Assert.Equal(Estimator.Run(Fixes.Apply(before.Project, picked)).Total, after.Total);
        Assert.True(after.Total.Expected < before.Total.Expected);
        Assert.Empty(Fixes.Pick(Fixes.Find(after, null, next), Risk.Safe));
    }

    [Fact]
    public void A_value_from_a_variable_is_not_edited()
    {
        var files = Tf("variable \"t\" {\n default = \"gp2\"\n}\nresource \"aws_ebs_volume\" \"v\" {\n size = 100\n type = var.t\n}");
        var fix = Assert.Single(Fixes.Find(Estimator.Run(TerraformLoader.Load(files)), null, files));
        Assert.Empty(fix.Edits);
        Assert.Contains("var.t", fix.Manual);
    }

    [Fact]
    public void Valkey_is_not_written_when_a_redis_version_is_pinned()
    {
        var files = Tf("resource \"aws_elasticache_replication_group\" \"c\" {\n  node_type = \"cache.t4g.small\"\n  engine_version = \"7.1\"\n}");
        var fix = Assert.Single(Fixes.Find(Estimator.Run(TerraformLoader.Load(files)), null, files));
        Assert.Empty(fix.Edits);
        Assert.Contains("engine_version", fix.Manual);
    }

    [Fact]
    public void Plan_file_gives_before_and_after_and_follows_links()
    {
        const string plan = """
        {"format_version":"1.2","configuration":{"provider_config":{"aws":{"expressions":{"region":{"references":["var.region"]}}}},
          "root_module":{"resources":[{"address":"aws_autoscaling_group.g","expressions":{"launch_template":[{"id":{"references":["aws_launch_template.t.id","aws_launch_template.t"]}}]}}]}},
         "variables":{"region":{"value":"eu-central-1"}},
         "resource_changes":[
          {"address":"aws_launch_template.t","mode":"managed","type":"aws_launch_template","change":{"before":null,"after":{"instance_type":"m5.large"},"after_unknown":{"id":true}}},
          {"address":"aws_autoscaling_group.g","mode":"managed","type":"aws_autoscaling_group","change":{"before":null,"after":{"min_size":1,"max_size":1,"launch_template":[{"version":"1"}]},"after_unknown":{"launch_template":[{"id":true}]}}},
          {"address":"aws_ebs_volume.v","mode":"managed","type":"aws_ebs_volume","change":{"before":{"size":10,"type":"gp3"},"after":{"size":30,"type":"gp3"},"after_unknown":{}}},
          {"address":"aws_nat_gateway.old","mode":"managed","type":"aws_nat_gateway","change":{"before":{},"after":null,"after_unknown":{}}}]}
        """;
        var p = PlanLoader.Load(plan);
        var d = Comparison.Of(Estimator.Run(p.Before!), Estimator.Run(p));
        Assert.Empty(d.After.NotPriced);
        Assert.Equal(20 * P("ebs/storage/gp3"), d.Changes.Single(c => c.Kind == "changed").Delta.Expected);
        Assert.Equal("aws_nat_gateway.old", d.Changes.Single(c => c.Kind == "removed").Address);
        Assert.True(d.Changes.Single(c => c.Kind == "added").After.Expected > 730 * P("ec2/linux/m5.large"));
    }

    [Fact]
    public void Broken_plan_is_an_error() => Assert.Contains(PlanLoader.Load("{\"format_version\":").Diagnostics, d => d.Severity == Severity.Error);

    [Fact]
    public void Price_file_parser_skips_reserved_and_free_tier()
    {
        const string csv = "\"Publication Date\",\"2026-12-01T00:00:00Z\"\n\"SKU\",\"TermType\",\"StartingRange\",\"PricePerUnit\",\"usageType\",\"operation\"\n"
            + "\"A\",\"OnDemand\",\"25\",\"0.25\",\"TimedStorage-ByteHrs\",\"\"\n\"A\",\"OnDemand\",\"0\",\"0\",\"TimedStorage-ByteHrs\",\"\"\n\"A\",\"Reserved\",\"0\",\"0.01\",\"TimedStorage-ByteHrs\",\"\"\n\"B\",\"OnDemand\",\"0\",\"0.1\",\"IA-TimedStorage-ByteHrs\",\"\"\n";
        var (published, prices) = PriceBookBuilder.Parse(new StringReader(csv), "AmazonDynamoDB", "us-east-1");
        Assert.Equal("2026-12-01", published);
        var p = Assert.Single(prices);
        Assert.Equal([new Tier(0, 0.25m)], p.Tiers);
        using var ms = new MemoryStream(); new PriceBook("us-east-1", published, prices).Write(ms);
        Assert.Equal(0.25m, PriceBook.Read(new MemoryStream(ms.ToArray())).Find("dynamodb/storage")!.First);
    }

    static string Sample(string name)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(d.FullName, "Forebill.slnx")) && !File.Exists(Path.Combine(d.FullName, "Forebill.sln"))) d = d.Parent!;
        return Path.Combine(d.FullName, "samples", name);
    }
}
