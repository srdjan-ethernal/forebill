# Forebill

AI that improves your DevOps. Forebill reads infrastructure code, pipelines, Dockerfiles, Docker Compose files, nginx files, database migrations and web pages, finds what is slow, fragile, unsafe or too expensive, and writes the change into the code. You see the effect on the bill before you apply it.

Prices cover AWS, Azure, Google Cloud and Kubernetes. The checks for speed, network, reliability, logs and security go deepest for AWS in Terraform. Azure covers databases, web apps, storage, Redis, key vaults, clusters and open ports. Google Cloud covers Cloud SQL, storage, networks, load balancers, machine groups and open ports. Kubernetes covers rights, secrets, images, memory, copies, maintenance and open services. Pipelines are read for GitHub, GitLab and Azure DevOps. For GitLab, Forebill writes a cache for npm and pip and lets jobs that only build or test be stopped. For Azure DevOps it writes the cache. Docker Compose covers open database ports, secrets, moving versions, restarts, logs that fill the disk, databases without a place for their data and databases that nobody asks whether they are ready. When Docker Compose asks for settings that no list names, Forebill writes them into `.env.example`, without values. In git it finds private keys, the state of Terraform and .env files, by their names and without reading them. In the settings of Django it finds keys and passwords, pages that show errors to visitors, and programs that answer to any name or any web page. In Dockerfiles, Forebill turns the order of copying and installing around, switches to a user without rights for Node and .NET images, and lets the program hear the stop signal. It also finds images that start a server made for development. In `appsettings.json` it finds passwords, debug logs, detailed errors and database connections that accept any certificate, and in `package.json` and `requirements.txt` packages without a version and programs without a lock file. For Java it reads `application.properties` and `application.yml` of Spring: open management pages, programs that change or delete tables when they start, passwords, debug logs. Settings for development are left alone. Forebill also adds files that are missing, a list of what stays out of an image and `.github/dependabot.yml`, and never writes over a file that is there. In Terraform it finds passwords that stand in the code. For nginx, Forebill writes compression, HTTP/2, newer encryption and three security fixes. Migrations in SQL are only read, because a file that has run must not change: it warns about deleted data, changes without `WHERE`, locks on large tables, columns that break the release and names that the running program still uses.

Try it in the browser: https://srdjan-ethernal.github.io/forebill/ (with a one-minute film)

- **AI first.** Ask in plain words. Two language models on your own computer work out what you mean: a general one sorts the question into an area, and our own picks the command for questions about money. Built-in checks find the problems, and the amounts come from the price lists. Our model is not a public download yet.
- **Eight areas.** Cost, speed, network, interface, reliability, logs, security and delivery. `forebill review` lists what to improve and `--apply` writes it.
- **It adds what is missing.** Logs, alarms and one dashboard for your own databases, load balancers and applications, in AWS, Azure and Google Cloud. The dashboards for Azure and Google Cloud pass `terraform validate`, but have not been opened in a real account.
- **Every change is logged.** `forebill log` shows what was written, where and when. The web version can undo it.
- **A range, not one number.** What the code fixes is certain. What depends on traffic has a low, expected and high amount, and says where the assumption comes from.
- **Every price can be checked.** Each line shows quantity, unit price and the SKU of the provider.
- **Savings change the code.** 26 kinds of savings. The changed code is priced again, so the saving is calculated and not a rule of thumb.
- **It looks ahead.** The bill with more traffic, the highest bill the code allows, known price rises, and the changes that reach a budget.
- **Rules are free.** Budgets, tags, sizes, regions, schedules and your own prices live in `forebill.hcl`.
- **Nothing is left out in silence.** A resource without a price is listed with the reason.
- **Local.** No account. Prices ship with the program. The web version runs inside the browser and uploads nothing.

## Run it

Needs the .NET 10 SDK.

```
dotnet publish src/Forebill.Cli -c Release -o out
out/forebill estimate samples/shop --details
out/forebill diff samples/shop --since HEAD~1
out/forebill fix samples/shop
dotnet run --project src/Forebill.Web          # http://localhost:5420
dotnet test tests/Forebill.Tests
```

| Command | What it answers |
|---|---|
| `review --area security` | What can be better? Without `--area` it covers all eight areas |
| `review --apply` | Writes the safe improvements into the code. `--risk check` also writes those you should check first |
| `review --since main` | What does this change add or solve? Older problems are only counted. `--strict` ends with code 2 when it adds one, so a pipeline can stop it |
| `brief` | What should I do first? A general language model on port 8081 picks three of the problems that the checks found and says why in plain words. Without a model you get the order of the checks. What you decided before counts: kinds of changes that you usually write come sooner, and those that you usually keep on purpose come later |
| `ready .` | Can it go live? Eight questions, such as whether the data comes back after a mistake, answered from the code. What the code does not show is said to be unknown and never counted as good. `--strict` stops a pipeline when an answer is no |
| `steps .` | How do I get through all of it? Everything that was found, divided into steps that fit into one pull request each, with the command that writes each step. What is serious and needs a person comes first. The text has boxes to tick, so it can become an issue |
| `tell . --since main` | What does this change do, in words that someone who approves it understands? Forebill compares both versions. A general language model on port 8081 puts the facts into sentences, and the list of facts stands below them |
| `release . --since v1.4` | How do I bring this change to the customers? What to prepare, which migration runs before the new program and which after it, what to watch, and whether there is a way back. It compares the code of both versions and does not see the running system |
| `age .` | Since when is each problem there? The commit that brought it, its date and its title, oldest first |
| `impact . db` | What stops when this part stops? Everything that needs it, also through others, and what would make it worse. Without a name it lists the parts that most others need. It reads Terraform, CloudFormation, Docker Compose and Kubernetes, and only knows connections that the code names. `--format mermaid` writes a drawing that GitHub shows by itself |
| `suspect . db` | What changed before it stopped? The last commits to this part, to everything it needs and to the rules around it. `--since` takes a version that still worked. A general language model on port 8081 may say where to look first, and never that a change is the cause |
| `promise . 99.9` | May I promise this to a customer? It multiplies what AWS promises for each part, in its agreements as read on 2027-01-02, shows what would raise the result, and says how much data a bad day can take. Azure and Google parts are listed without a number |
| `twins staging production` | Why does it work there and not here? Settings, parts and versions that differ between two environments. Names, addresses and tags are left out, and settings of programs are named without their values. Also one folder with two `--var-file` |
| `tour .` | What does a new colleague need to know? The parts, how to start them, how a change gets out, whom to ask, and a small first change. It is Markdown |
| `who .` | Whom do I ask? The people who changed each part, from git, and the parts that only one person ever touched. The names stay on your computer |
| `runbook . --out night.md` | What do I do when something stops at night? One page with the order to look in, commands that only look and change nothing, how each part comes back, and what is not protected. A general language model on port 8081 may write the first lines, which say what the system is |
| `progress .` | Does the project get better? Open problems in each of the last commits, and how many each one added or solved |
| `explain . open-port` | What does this one problem mean? A general language model on port 8081 says what it is, what can happen, and what to look at after the change. Code next to a secret is not sent to it |
| `accept . compose.yml/open-port --reason "..." --until 2027-06-30` | How do I keep something on purpose? The reason and the end date are written into `forebill.hcl`. After that day the problem counts again |
| `log` | What did Forebill change in this folder? |
| `estimate`, `top` | What does it cost, and what costs most? Group with `--by module`, `service`, `region`, `file` or `tag:Team` |
| `diff` | What does this change do to the bill? Two folders, a plan, or `--since <commit>` |
| `history` | Which commit made it more expensive? |
| `dashboard` | One web page for all projects under a folder: open problems by area and over time, what to solve first, what several projects have in common, accepted risks with their reason and end date, and the cost |
| `fix --apply` | Cheaper settings, written into the code |
| `fit --budget 1000` | Which are the least risky changes that reach this amount? |
| `commit` | Which one-year commitments make sense? Only machines that run at the lowest point count |
| `regions` | What would it cost elsewhere? |
| `try --set aws_instance.web.instance_type=m7g.large,m7i.large` | What would other values cost? The code stays as it is |
| `ask ./infra "is Ireland cheaper"` | Language models on your own computer choose the command. Start llama-server with any general model on port 8081 (or set `FOREBILL_GENERAL_MODEL`) and ask about speed, security, logs and the other areas. Questions about money need the Forebill model on port 8080 (or `FOREBILL_MODEL`), which is not part of this repository |
| `forecast --growth 5` | What will each of the next 12 months cost, and when is the budget passed? |
| `grow --users 10000` | What happens at 2, 5, 10 and 100 times the traffic? |
| `limits` | How high can the bill go, and what has no limit? |
| `calendar` | Which price rises are already known? |
| `learn --bill bill.csv` | What does a real AWS (CUR) or FOCUS bill say about usage and discounts? |
| `init`, `checks`, `supported`, `doctor` | Setup and help |

Formats: text, Markdown, JSON, HTML, CSV, JUnit, SARIF, Slack, and `targets` for `terraform plan -target`. Any currency of the European Central Bank with `--currency EUR`.

Exit codes: 0 fine, 1 the input could not be read, 2 a rule blocks the change.

## What it reads

| Source | How |
|---|---|
| Terraform, OpenTofu | The folder, a plan (`terraform show -json plan.out > plan.json`) or a state file |
| Public modules | `forebill modules fetch <folder>`, or run `terraform init` first |
| Terragrunt | The folder with `terragrunt.hcl` |
| CloudFormation, SAM | The template |
| CDK | `cdk synth`, then the `cdk.out` folder |
| ARM, Bicep | The template. For Bicep run `bicep build` first |
| Pulumi | `pulumi preview --json > preview.json` |
| nginx | `nginx.conf`, `default.conf`, and files in `conf.d`, `sites-enabled` or an `nginx` folder. Checks only |
| Database migrations | `.sql` files in a `migrations`, `migrate`, `flyway` or `changelog` folder, `V1__name.sql` and `.up.sql`. `review` reads the newest file, `review --since` all new ones |
| Docker Compose | `compose.yml`, `docker-compose.yml` and files that add to them. Checks only, no price |
| Kubernetes | Manifests. For Helm run `helm template` first. The cost is the share of a node, set in `forebill.hcl` |

## Where you work

- **Pull requests.** `forebill comment` writes one comment with the cost, the problems that the change adds and those it solves, says what to look at first, and keeps it current on GitHub, GitLab, Bitbucket and Azure DevOps. See `docs/github-action.yml` and `docs/other-pipelines.md`. `docs/github-autofix.yml` opens a weekly pull request with safe savings.
- **Slack and Teams.** `forebill notify`.
- **AI assistants.** `forebill mcp` is an MCP server. Assistants can ask what to do first, get the work in steps, and get the facts for the text of a pull request. In Claude Code: `claude mcp add forebill -- forebill mcp`. This repository is also a Claude Code plugin with a skill.
- **Editors.** `forebill lsp` is a language server: the cost above each resource, details on hover, and savings as quick fixes. A small VS Code extension is in `editors/vscode`.

Tested on this machine: the command line, the website, the MCP server and the language server. The code that Forebill writes passes `terraform validate` in eight test projects (2026-12-31, Terraform 1.17.3 with the AWS 6.75, Azure 5.16 and Google 8.12 providers). It has not been applied to a real cloud account. Not run yet on the real services: the GitHub action, the other pipelines, the container image, the release workflow and the VS Code extension.

## forebill.hcl

`forebill init <folder>` writes a first version.

```hcl
usage "aws_nat_gateway.main" {      # an address, or a type such as "aws_nat_gateway"
  data_gb = [200, 400, 900]         # low, expected, high. One number means you know it.
}

price "nat/hours" { amount = 0.03 }          # keys: forebill prices find nat/
discount "aws"    { percent_off = 12 }

budget {
  monthly          = 2500
  increase         = 300
  increase_percent = 20
  compare          = "high"         # or "expected", which is the default
}
budget "search team" {              # a part of the project: match, module or tag
  tag     = "Team=search"
  monthly = 400
}

tags {
  required = ["Owner"]
  values   = { Environment = ["dev", "test", "production"] }
  level    = "warn"                 # or "block", which is the default
}

deny "no-gpu" {                     # allow works the other way round
  type      = "aws_instance"
  attribute = "instance_type"
  matches   = "^(p|g)[0-9]"
}

check "gp3" { level = "block" }     # names: forebill checks

ignore "aws_instance.legacy" {
  rule   = "arm"
  reason = "No ARM build of this program"
  until  = "2027-06-30"
}

schedule "aws_instance.dev" { hours_per_week = 50 }

kubernetes { node_type = "m6i.large" }

allowed_regions = ["eu-central-1"]
currency        = "EUR"             # for reports. Amounts in this file stay in USD
```

Usage keys and their default assumptions are in `src/Forebill.Core/Estimation/Usage.cs`. They are assumptions, not measurements. Use `--untrusted` for code from strangers: it ignores the `forebill.hcl` in that folder.

## Prices

Inside the program: AWS us-east-1, us-east-2, us-west-2, eu-west-1, eu-central-1, eu-north-1. Azure eastus, westeurope, northeurope. Google Cloud us-central1, us-east1, europe-west1, europe-west3. `forebill prices update <region>` builds any other region from public lists, without a cloud account.

Google Cloud prices come from [google-cloud-pricing-cost-calculator](https://github.com/Cyclenerd/google-cloud-pricing-cost-calculator) by Nils Knieling, Apache License 2.0. See `NOTICE`.

## Limits

- The changes for nginx were checked by reading the file again, not by running nginx. Run `nginx -t` before you use them. The changes for Dockerfiles were not built, so build the image once before you release it. The SQL checks read the text and do not know how large a table is.
- 141 resource types have prices: 92 AWS, 35 Azure, 11 Google Cloud, 3 Kubernetes. Infracost has more than 1,100. The others are listed as not priced.
- Google Cloud is basic: machines, disks, GKE nodes, addresses, NAT, VPN and buckets. Cloud SQL and Cloud Run have no price yet.
- Machines are priced on demand. No free tier, taxes or credits. Volume tiers are counted per resource, while providers count them per account.
- No hosted service, no sign-in for teams and no Rego rules.
- Support dates for database and Kubernetes versions are a list inside the program and need updates.

## Layout

`Forebill.Core` has the readers, prices, pricers, savings, analyses and rules. `Forebill.Cli` and `Forebill.Web` (Blazor WebAssembly) show its results.

`docs/video` makes the film: `python make.py say`, then `film`.

For static hosting, publish `Forebill.Web`, serve `wwwroot`, and copy `index.html` to `404.html` so that `/estimate` opens directly.
