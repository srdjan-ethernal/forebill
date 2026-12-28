# Forebill

The monthly cost of Terraform code, before you apply it. AWS only for now.

Try it in the browser: https://srdjan-ethernal.github.io/forebill/

- **A range, not one number.** What the code fixes is certain. What depends on traffic has a low, expected and high amount, and says where the assumption comes from.
- **Every price can be checked.** Each line shows quantity, unit price and the AWS SKU.
- **Fixes change the code.** The changed code is priced again, so the saving is calculated and not a rule of thumb.
- **Rules are free.** Budgets, required tags, allowed regions, forbidden sizes and your own prices live in `forebill.hcl`.
- **Nothing is left out in silence.** A resource without a price is listed with the reason.
- **Local.** The command line works offline. The web version runs inside the browser and uploads nothing.

## Run it

```
dotnet run --project src/Forebill.Cli -- estimate samples/shop --details
dotnet run --project src/Forebill.Cli -- diff samples/shop-before samples/shop
dotnet run --project src/Forebill.Cli -- fix samples/shop
dotnet run --project src/Forebill.Web          # http://localhost:5420
dotnet test
```

It reads `.tf` files directly. For remote modules, or values known only to Terraform, give it a plan:

```
terraform plan -out plan.out
terraform show -json plan.out > plan.json
forebill diff plan.json
```

Exit codes: 0 fine, 1 the input could not be read, 2 a rule blocks the change. `docs/github-action.yml` is an untested example for pull requests.

## forebill.hcl

```hcl
usage "aws_nat_gateway.main" {      # an address, or a type such as "aws_nat_gateway"
  data_gb = [200, 400, 900]         # low, expected, high. One number means you know it.
}

price "ec2/linux/*" { percent_off = 20 }     # keys: forebill prices find ec2/linux/m5
price "nat/hours"   { amount = 0.03 }

budget {
  monthly          = 2500
  increase         = 300
  increase_percent = 20
  compare          = "high"         # or "expected", which is the default
}

tags {
  required = ["Owner"]
  level    = "warn"                 # or "block", which is the default
}

deny "no-gpu" {
  type      = "aws_instance"
  attribute = "instance_type"
  matches   = "^(p|g)[0-9]"
}

allowed_regions = ["eu-central-1"]
```

Usage keys and their default assumptions are in `src/Forebill.Core/Estimation/Usage.cs`. They are assumptions, not measurements.

## Prices

Books for us-east-1, us-west-2, eu-west-1 and eu-central-1 ship with the program. `forebill prices update <region>` builds a fresh one from the public AWS price list. It needs no AWS account.

## Limits

- Linux and Windows on demand, shared tenancy. No Spot, Savings Plans or Reserved Instances; use `price` for your discount.
- No free tier, taxes or credits. Volume tiers are counted per resource, while AWS counts them per account.
- Not priced yet: Aurora I/O-Optimized, RDS for Oracle and SQL Server, MSK, Redshift, CloudFront and others. They are listed as not priced.

## Layout

`Forebill.Core` has the HCL reader, the loaders, prices, pricers, fixes and rules. `Forebill.Cli` and `Forebill.Web` (Blazor WebAssembly) only show its results.

For static hosting, publish `Forebill.Web`, serve `wwwroot`, and copy `index.html` to `404.html` so that `/estimate` opens directly.
