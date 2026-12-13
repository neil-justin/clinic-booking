# 6. AWS as a second deploy target: one stack, and what it cost

**Status:** accepted
**Date:** 2026-12-13

## Context

The production path is Render + Neon + Cloudflare Pages, chosen for a zero budget. A temporary AWS
account exists to prove the same system on a mainstream cloud, in a form an interviewer can read:
identity without a stored key, a network with one entry point, compute running the same image, a
database with credentials that are never printed.

The account is a free-plan project account. It closes about six months after sign-up, or when credits
run out, and its data is deleted 90 days later. Anything the live app needs therefore stays on Render.

## Decision

Build the AWS target as **one CloudFormation stack of nested stacks** (`infra/aws/environment.yaml`),
deployed and deleted with one command each, after `aws cloudformation package` uploads the children to a
versioned S3 bucket.

Rejected: three stacks deployed by hand in order. It works, but the order, the parameter passing and the
teardown live in someone's memory, and a forgotten stack bills while nobody watches. Rejected: a shell
script orchestrating the three stacks. It encodes the same knowledge in a second language that no linter
checks. Rejected: clicking in the console. It cannot be reviewed, replayed or deleted as a unit.

## Consequences

- One `deploy` creates identity, network, data and compute in dependency order; one `delete` removes them
  in reverse, so the hourly bill stops with a single command.
- The stack is reproducible from the repo alone, which is the portfolio claim the track is making.
- CI runs `cfn-lint` and `checkov` on every push; W3002 is ignored because the parent template points at
  local children until packaging rewrites them.
- The account still expires. The decision buys reproducibility, not permanence.

## Cost snapshot

Measured with `aws ce get-cost-and-usage`, grouped by service, over 2026-12-10 → 2026-12-13: the window
in which the network, compute and data stacks existed for a few hours each.

| Service | Window | Amount (USD) | Notes |
| --- | --- | --- | --- |
| Elastic Load Balancing | 2026-12-13 | 0.00 | two short-lived ALBs, hours not days |
| ECS / Fargate | 2026-12-13 | 0.00 | one 0.25 vCPU / 0.5 GB task per run |
| RDS | 2026-12-13 | 0.00 | `db.t4g.micro`, deleted within the hour |
| ECR | 2026-12-11 → 12-13 | −0.0000000036 | a rounding credit; the only non-zero line returned |
| CloudWatch Logs | 2026-12-13 | 0.00 | 7-day retention, kilobytes |
| S3 (packaged templates) | 2026-12-13 | 0.00 | four files under 20 KB |
| **Total** | | **0.00** | |

Billed to the learner: **$0.00**. The budget alarm (`clinic-monthly`, $1 limit, 80% threshold) never
fired, because it would take $0.80 of net spend to trigger and there was none.

Two things this table does not say, and they matter:

- **$0 is an accounting fact, not a property of the design.** The account runs on free-plan credits and a
  three-day window. At list price the same shape left running for a month is roughly $30–40: the ALB, the
  Fargate task and the `db.t4g.micro` instance all bill by the hour whether or not they serve traffic.
  That estimate is arithmetic on published rates, not a measurement, which is why it is not in the total.
- **The figure is only as good as the teardown.** Cost you cannot see is cost you did not measure; the
  discipline is `delete-stack` at the end of every session, and the snapshot is evidence that it happened.
