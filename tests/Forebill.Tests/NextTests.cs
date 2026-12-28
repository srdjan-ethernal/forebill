using Forebill.Estimation;
using Forebill.Loading;
using Forebill.Pricing;

namespace Forebill.Tests;

public class NextTests
{
    const string Provider = "provider \"aws\" {\n region = \"eu-central-1\"\n}\n";
    static decimal P(string key) => PriceBook.ForRegion("eu-central-1")!.Find(key)!.First;
    static Project Load(string tf) => Source.Load(new Dictionary<string, string> { ["main.tf"] = Provider + tf });
    static string Res(string type, string name, string body) => $"resource \"{type}\" \"{name}\" {{\n{body}\n}}\n";
    static decimal Cost(string type, string body) { var e = Estimator.Run(Load(Res(type, "x", body))); Assert.Empty(e.NotPriced); return e.Total.Expected; }

    [Fact]
    public void New_aws_types_cost_what_their_price_list_says()
    {
        Assert.Equal(730 * 4 * P("memorydb/valkey/db.r7g.large") + 100 * P("memorydb/written/valkey"), Cost("aws_memorydb_cluster", "node_type = \"db.r7g.large\"\nengine = \"valkey\"\nnum_shards = 2"));
        Assert.Equal(730 * 3 * P("dax/dax.r5.large"), Cost("aws_dax_cluster", "node_type = \"dax.r5.large\"\nreplication_factor = 3"));
        Assert.Equal(400 + 7.5m, Cost("aws_acmpca_certificate_authority", "type = \"ROOT\""));
        Assert.Equal(730 * 0.3m, Cost("aws_dx_connection", "bandwidth = \"1Gbps\"\nlocation = \"EqFA5\""));
        Assert.Equal(1000 * P("cognito/essentials"), Cost("aws_cognito_user_pool", "name = \"a\""));
        Assert.Equal(1000 * P("cognito/lite"), Cost("aws_cognito_user_pool", "name = \"a\"\nuser_pool_tier = \"LITE\""));
        Assert.Equal(730 * 0.025m, Cost("aws_globalaccelerator_accelerator", "name = \"a\""));
        Assert.Equal(730 * 0.03225m, Cost("aws_lightsail_instance", "bundle_id = \"medium_3_0\""));
        Assert.Equal(730 * 4 * P("apprunner/memory") + 200 * 2 * P("apprunner/cpu"), Cost("aws_apprunner_service", "instance_configuration {\n cpu = \"2048\"\n memory = \"4 GB\"\n}"));
        Assert.Equal(730 * (P("ec2/linux/m5.xlarge") + P("emr/m5.xlarge")) * 3, Cost("aws_emr_cluster", "master_instance_group {\n instance_type = \"m5.xlarge\"\n}\ncore_instance_group {\n instance_type = \"m5.xlarge\"\n instance_count = 2\n}"));
        Assert.Equal(730 * P("cloudhsm/hsm1.medium"), Cost("aws_cloudhsm_v2_hsm", "subnet_id = \"a\""));
        Assert.Equal(730 * P("appsync/cache/12.3GB"), Cost("aws_appsync_api_cache", "type = \"LARGE\""));
        Assert.Equal(5 * 9 + 5 * 5, Cost("aws_grafana_workspace", "account_access_type = \"CURRENT_ACCOUNT\""));
        Assert.True(Cost("aws_appsync_graphql_api", "name = \"a\"") > 0 && Cost("aws_prometheus_workspace", "alias = \"a\"") > 0 && Cost("aws_datasync_task", "name = \"a\"") > 0 && Cost("aws_prometheus_scraper", "") > 0);
        Assert.True(Estimator.IsKnownFree("aws_memorydb_subnet_group")); Assert.False(Estimator.IsKnownFree("aws_dx_hosted_connection"));
    }

    [Fact]
    public void Forecast_grows_and_knows_price_rises()
    {
        var today = new DateOnly(2026, 12, 28); var c = new Config { Today = today };
        var p = Load(Res("aws_db_instance", "d", "engine = \"postgres\"\nengine_version = \"14.9\"\ninstance_class = \"db.m5.large\"\nallocated_storage = 20\nstorage_type = \"gp3\"") + Res("aws_nat_gateway", "n", ""));
        var flat = Analysis.Forecast(p, c, 4);
        Assert.Equal(new DateOnly(2027, 1, 1), flat[0].First); Assert.Equal(flat[0].Total, flat[1].Total);
        Assert.Equal(2 * 730 * P("rds/extended/postgres13"), flat[2].Total - flat[1].Total); Assert.Single(flat[2].Events); Assert.Empty(flat[3].Events);
        var grown = Analysis.Forecast(p, c, 2, 10); Assert.Equal(10 * P("nat/gb"), Math.Round(grown[1].Total - grown[0].Total, 6)); Assert.Equal(today, c.Today);
    }

    [Fact]
    public void Trying_values_leaves_the_code_alone()
    {
        var p = Load(Res("aws_instance", "web", "count = 2\ninstance_type = \"m5.large\"\nroot_block_device {\n volume_type = \"gp2\"\n volume_size = 100\n}")); var c = new Config(); decimal now = Estimator.Run(p, c).Total.Expected;
        var t = Analysis.Try(p, c, ["aws_instance.web.instance_type=m7g.large,m5.xlarge,nonsense"]);
        Assert.Equal(2 * 730 * (P("ec2/linux/m5.xlarge") - P("ec2/linux/m5.large")), t[1].Estimate.Total.Expected - now); Assert.Equal(["m7g.large", "m5.xlarge", "nonsense"], t.Select(x => x.Label)); Assert.NotEmpty(t[2].Estimate.NotPriced);
        Assert.Equal(200 * (P("ebs/storage/gp3") - P("ebs/storage/gp2")), Analysis.Try(p, c, ["aws_instance.*.root_block_device.volume_type=gp3"])[0].Estimate.Total.Expected - now);
        Assert.Equal(730 * (P("ec2/linux/m5.xlarge") - P("ec2/linux/m5.large")), Analysis.Try(p, c, ["aws_instance.web[0].instance_type=m5.xlarge"])[0].Estimate.Total.Expected - now);
        Assert.Equal(now, Estimator.Run(p, c).Total.Expected);
        Assert.Throws<ArgumentException>(() => Analysis.Try(p, c, ["aws_instance.api.instance_type=m5.large"])); Assert.Throws<ArgumentException>(() => Analysis.Try(p, c, ["oops"]));
    }

    [Fact]
    public void Large_databases_have_a_price_in_every_region()
    {
        foreach (var region in new[] { "us-east-1", "us-east-2", "us-west-2", "eu-central-1", "eu-west-1", "eu-north-1" })
        {
            var book = PriceBook.ForRegion(region)!;
            Assert.DoesNotContain(book.All, p => System.Text.RegularExpressions.Regex.IsMatch(p.Key, @"\.\d*xl$"));
            foreach (var type in new[] { "db.m6g", "db.r6g" }) foreach (var kind in new[] { "single", "multi" })
                Assert.Equal((double)book.Find($"rds/postgres/{kind}/{type}.large")!.First * 2, (double)book.Find($"rds/postgres/{kind}/{type}.xlarge")!.First, 2);
        }
        Assert.Equal(730 * 0.424m + 100 * P("rds/storage/gp3/single"), Estimator.Run(Load(Res("aws_db_instance", "x", "engine = \"postgres\"\nengine_version = \"16.4\"\ninstance_class = \"db.m5.xlarge\"\nallocated_storage = 100\nstorage_type = \"gp3\"")), new Config()).Total.Low);
    }
}
