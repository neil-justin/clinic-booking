# 5. Hosting and cost: Render free with Neon

- Status: accepted
- Date: 2026-12-12

## Context

The clinic booking API is a portfolio system built to learn production engineering. It runs
on one small instance, serves a single clinic's worth of traffic, and must cost nothing while
it does.

One constraint is absolute: the operator has no payment card, so no provider that requires
one at sign-up is available, including for a free tier. Azure, Fly.io, Railway's paid plans
and Google Cloud all fall out on that basis alone, before any technical comparison.

Two further constraints come from the system itself. The API is a .NET 10 process with a
PostgreSQL schema managed by EF Core migrations, so a host must run a container image rather
than a language-specific buildpack, and the database must be Postgres, not a proprietary
engine.

Availability is not a requirement of this phase, but being reachable is: later lessons
measure, alert on and break this deployment, so it must be a real deployment on the public
internet, not a local Compose stack with a different hostname.

## Decision

Deploy the API image to **Render's free web service plan**, pulling from the GitHub Container
Registry on each deploy. Run the database on **Neon's free plan**, in the same region
(Singapore), reached over the public internet with TLS required.

The image is published as a public GHCR package, so the host stores no registry credential.
The service is described in `render.yaml` and deployed by CI through a deploy hook, so the
running image always has a commit tag.

## Alternatives considered

- **Azure App Service or Container Apps.** The plan this project originally targeted. Free
  tiers exist, but account creation requires a payment card for identity verification, so
  the deployment could not be created at all.
- **Fly.io.** Small images and good regional coverage, but its free allowance now requires a
  card on file.
- **Railway.** Card required for anything beyond a short trial.
- **A cheap VPS (Hetzner, DigitalOcean).** Around $4–5 a month, which is both a card and a
  standing cost, plus the operational work this course is meant to teach but cannot practise
  on one box: no managed TLS, no managed backups, and a single point of failure that makes
  the restore drill in `m13` meaningless.
- **Cloudflare Workers plus D1 or Hyperdrive.** Attractive for latency and cost, but a .NET
  API cannot run there without a rewrite, and D1 is not PostgreSQL.
- **Render's own free Postgres.** Would keep one vendor and a private network between
  service and database, but the free instance expires 30 days after creation, which is a
  demo that dies, not a deployment.
- **Neon Free with Render.** Chosen. Both are card-free, the database persists, and the
  service and database can share a region.

## Consequences

- **Cost is $0.** Render Hobby includes 750 instance hours per workspace per month; one
  service that is always on uses about 744 in a 31-day month, and a spun-down service uses
  none. Neon Free includes 100 CU-hours and 1 GB of storage per project per month. A domain
  name is optional at roughly $10–15 a year.
- **Exhaustion is a hard stop, not an invoice.** Using up Render's instance hours suspends
  every free service in the workspace until the month resets. Using up Neon's compute hours
  or 5 GB of egress suspends that project's compute and returns `HTTP 402`; exceeding 1 GB of
  storage fails writes while reads continue. No limit deletes data.
- **The service sleeps.** Render spins down after 15 minutes without traffic and takes about
  a minute to wake; Neon suspends compute after 5 minutes idle. The first request after a
  quiet period is slow by design. No latency claim can be made from a cold service, and
  `m07l4` must warm it before measuring.
- **One instance, no redundancy.** There is no second copy of the data and no failover. A
  restart is downtime. Nothing in this deployment may be described as highly available.
- **The database is outside the host's private network.** Connections cross the public
  internet, so TLS is required and the connection string is a secret held by the host. This
  is why `sslmode=require` survives the URL conversion in `ClinicConnectionString`.
- **Backups are thin.** Neon Free keeps a 6-hour restore window and one manual snapshot.
  The restore drill in `m13` establishes what that is actually worth.
- **Not approved for real patient data.** Neon's SOC 2 and HIPAA offerings are Scale-plan
  features; the free tier has no SLA, no audit support and no compliance posture. This
  deployment models the production problem; it must not hold a real clinic's records.

## When to revisit

- A real clinic wants to use it: move to the first paid tier on both sides (about $30 a
  month), reassess compliance before any patient data moves, and accept that a single
  primary is still a single primary.
- Load testing in `m07l4` shows 0.1 CPU is the bottleneck rather than the database: raise the
  Render plan before adding caching.
- A second instance is needed for a zero-downtime deploy: the free plan does not provide one,
  and single-instance-safe migrations stop being sufficient at that point.
- Egress approaches 5 GB a month on either side: that is the first quota a real traffic
  pattern is likely to hit, and neither side bills it, it suspends.
