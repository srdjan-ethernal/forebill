using Forebill.Estimation;
using Forebill.Loading;
using Forebill.Pricing;

namespace Forebill.Tests;

public class FormatTests
{
    static decimal P(string key, string region = "eu-central-1") => PriceBook.ForRegion(region)!.Find(key)!.First;
    static Estimate Run(string name, string text, string region = "eu-central-1", string config = "") => Estimator.Run(Source.Load(new Dictionary<string, string> { [name] = text }, region), Config.Parse(config));
    static decimal Of(Estimate e, string address) => e.Resources.Single(r => r.Resource.Address == address).Total.Expected;

    [Fact]
    public void CloudFormation_with_parameters_conditions_and_short_tags()
    {
        var e = Run("t.yaml", """
            Parameters: { Size: { Type: String, Default: m5.large }, Stage: { Type: String, Default: test } }
            Conditions: { Prod: !Equals [!Ref Stage, prod] }
            Resources:
              Web: { Type: "AWS::EC2::Instance", Properties: { InstanceType: !Ref Size, BlockDeviceMappings: [{ DeviceName: a, Ebs: { VolumeType: gp3, VolumeSize: 50 } }] } }
              Extra: { Type: "AWS::EC2::NatGateway", Condition: Prod }
              Db: { Type: "AWS::RDS::DBInstance", Properties: { Engine: postgres, DBInstanceClass: db.m5.large, AllocatedStorage: "20", StorageType: gp3, MultiAZ: !If [Prod, true, false] } }
              Role: { Type: "AWS::IAM::Role" }
              Odd: { Type: "AWS::Chime::Bot" }
            """);
        Assert.Equal(730 * P("ec2/linux/m5.large") + 50 * P("ebs/storage/gp3"), Of(e, "Web"));
        Assert.Equal(730 * P("rds/postgres/single/db.m5.large") + 20 * P("rds/storage/gp3/single"), Of(e, "Db"));
        Assert.DoesNotContain(e.Resources, r => r.Resource.Address == "Extra");
        Assert.Equal(["Odd"], e.NotPriced.Select(r => r.Resource.Address));
    }

    [Fact]
    public void Kubernetes_pod_pays_for_the_larger_share_of_a_node()
    {
        var e = Run("k.yaml", "apiVersion: apps/v1\nkind: Deployment\nmetadata: { name: web }\nspec:\n  replicas: 2\n  template: { spec: { containers: [{ name: a, resources: { requests: { cpu: 500m, memory: 4Gi } } }] } }\n");
        // m6i.large has 2 CPU and 8 GB, so memory decides: 4 of 8.
        Assert.Equal(2 * 730 * 0.5m * P("ec2/linux/m6i.large"), e.Total.Expected);
    }

    [Fact]
    public void A_pod_without_requests_is_not_priced() => Assert.Single(Run("k.yaml", "apiVersion: v1\nkind: Pod\nmetadata: { name: a }\nspec: { containers: [{ name: a }] }\n").NotPriced);

    [Fact]
    public void Arm_template_with_parameters_and_variables()
    {
        var e = Run("a.json", """
            {"$schema":"https://schema.management.azure.com/schemas/2019-04-01/deploymentTemplate.json#","parameters":{"size":{"type":"string","defaultValue":"Standard_D2s_v5"},"location":{"type":"string","defaultValue":"westeurope"}},
             "variables":{"name":"[concat('web','-1')]"},
             "resources":[{"type":"Microsoft.Compute/virtualMachines","name":"[variables('name')]","location":"[parameters('location')]","properties":{"hardwareProfile":{"vmSize":"[parameters('size')]"},"storageProfile":{"osDisk":{"diskSizeGB":128,"managedDisk":{"storageAccountType":"Premium_LRS"}}}}}]}
            """, "eastus");
        Assert.Equal(730 * P("az/vm/linux/Standard_D2s_v5", "westeurope") + P("az/disk/P10/LRS", "westeurope"), Of(e, "virtualMachines/web-1"));
    }

    [Fact]
    public void Pulumi_preview_has_before_and_after()
    {
        var p = Source.Load(new Dictionary<string, string> { ["p.json"] = """
            {"config":{"aws:region":"eu-central-1"},"steps":[{"op":"update","urn":"urn:pulumi:dev::shop::aws:ec2/instance:Instance::web",
             "oldState":{"type":"aws:ec2/instance:Instance","urn":"urn:pulumi:dev::shop::aws:ec2/instance:Instance::web","inputs":{"instanceType":"m5.large"}},
             "newState":{"type":"aws:ec2/instance:Instance","urn":"urn:pulumi:dev::shop::aws:ec2/instance:Instance::web","inputs":{"instanceType":"m5.xlarge"}}}]}
            """ });
        var d = Comparison.Of(Estimator.Run(p.Before!), Estimator.Run(p));
        Assert.Equal(730 * (P("ec2/linux/m5.xlarge") - P("ec2/linux/m5.large")), d.Delta.Expected);
    }

    [Fact]
    public void State_file_is_what_runs_now()
    {
        var e = Run("terraform.tfstate", """{"version":4,"terraform_version":"1.9.0","serial":3,"resources":[{"mode":"managed","type":"aws_ebs_volume","name":"a","instances":[{"index_key":0,"attributes":{"type":"gp3","size":10,"availability_zone":"eu-central-1a"}}]}]}""");
        Assert.Equal(10 * P("ebs/storage/gp3"), Of(e, "aws_ebs_volume.a[0]"));
    }

    [Fact]
    public void Terragrunt_reads_the_module_inputs_and_generated_provider()
    {
        var e = Estimator.Run(Source.Load(new Dictionary<string, string>
        {
            ["terragrunt.hcl"] = "include \"root\" {\n path = find_in_parent_folders(\"root.hcl\")\n}\nterraform {\n source = \"../modules/app\"\n}\ninputs = {\n gb = 30\n}\n",
            ["../root.hcl"] = "generate \"p\" {\n path = \"p.tf\"\n contents = <<EOF\nprovider \"aws\" {\n region = \"eu-central-1\"\n}\nEOF\n}\n",
            ["../modules/app/main.tf"] = "variable \"gb\" {}\nresource \"aws_ebs_volume\" \"a\" {\n type = \"gp3\"\n size = var.gb\n}\n",
        }));
        Assert.Equal(30 * P("ebs/storage/gp3"), e.Total.Expected);
    }

    [Fact]
    public void Downloaded_registry_modules_are_used()
    {
        var files = new Dictionary<string, string> { ["main.tf"] = "module \"disk\" {\n source = \"acme/disk/aws\"\n version = \"1.0.0\"\n}\n", };
        Assert.Contains(("acme/disk/aws", "1.0.0"), Source.Load(files).MissingModules);
        files[".terraform/modules/modules.json"] = """{"Modules":[{"Key":"","Dir":"."},{"Key":"disk","Source":"registry.terraform.io/acme/disk/aws","Dir":".terraform/modules/disk"}]}""";
        files[".terraform/modules/disk/main.tf"] = "resource \"aws_ebs_volume\" \"a\" {\n type = \"gp3\"\n size = 10\n}\n";
        Assert.Equal("module.disk.aws_ebs_volume.a", Assert.Single(Source.Load(files).Resources).Address);
    }

    [Fact]
    public void Azure_disk_is_paid_as_the_next_size_up()
    {
        var e = Run("main.tf", "resource \"azurerm_managed_disk\" \"d\" {\n location = \"West Europe\"\n storage_account_type = \"Premium_LRS\"\n disk_size_gb = 100\n}");
        Assert.Equal(P("az/disk/P10/LRS", "westeurope"), e.Total.Expected);
    }

    [Fact]
    public void Google_regional_nodes_count_for_every_zone()
    {
        var e = Run("main.tf", "resource \"google_container_node_pool\" \"p\" {\n location = \"europe-west1\"\n node_count = 1\n node_config {\n machine_type = \"e2-standard-4\"\n disk_size_gb = 100\n disk_type = \"pd-balanced\"\n }\n}");
        Assert.Equal(3 * (730 * P("gcp/vm/e2-standard-4", "europe-west1") + 100 * P("gcp/disk/balanced", "europe-west1")), e.Total.Expected);
    }

    [Theory]
    [InlineData("a: &a [x,x,x,x,x,x,x,x,x,x]\nb: &b [*a,*a,*a,*a,*a,*a,*a,*a,*a,*a]\nc: &c [*b,*b,*b,*b,*b,*b,*b,*b,*b,*b]\nd: &d [*c,*c,*c,*c,*c,*c,*c,*c,*c,*c]\ne: &e [*d,*d,*d,*d,*d,*d,*d,*d,*d,*d]\nf: [*e,*e,*e,*e,*e,*e,*e,*e,*e,*e]\napiVersion: v1\nkind: Pod\n")]
    [InlineData("apiVersion: v1\nkind: [oops\n")]
    public void Hostile_or_broken_yaml_is_an_error(string text) => Assert.Contains(Source.Load(new Dictionary<string, string> { ["x.yaml"] = text }).Diagnostics, d => d.Severity == Severity.Error);
}
