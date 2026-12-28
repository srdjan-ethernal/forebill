---
name: cloud-cost
description: Price infrastructure code (Terraform, OpenTofu, Terragrunt, CloudFormation, CDK, ARM, Pulumi, Kubernetes) and find cheaper settings. Use after writing or changing such code, when choosing a machine or database size, or when asked what something will cost.
---

Needs the `forebill` program on the PATH. Never state a cloud price from memory; look it up.

1. Before choosing a size: `forebill prices find m7g.large --region eu-central-1`, or the `find_price` tool.
2. After changing code: `forebill estimate <folder> --details`. For a change against the last commit: `forebill diff <folder> --since HEAD`.
3. Report the expected amount together with the range, and name what is not in the total. An estimate with resources listed under "Not in this total" is incomplete, so say so.
4. For savings: `forebill fix <folder>`. "safe" needs no downtime. "check" needs the condition in the text to be true. "decide" gives up a guarantee, so ask the user and do not apply it yourself.
5. For a target: `forebill fit <folder> --budget <amount>`.

Lines marked "assumed" are not measurements. Ask the user for the real usage and put it into `forebill.hcl`. Exit code 2 means a rule in `forebill.hcl` blocks the change: fix the code, do not weaken the rule.
