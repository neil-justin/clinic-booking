# 20. Mutation testing, property tests, and automatic rollback

- Status: accepted
- Date: 2026-12-26

## Context

The unit suite had fixed examples for DST and retry behaviour, but no property checks
that the clinic-day partition and slot-search rules hold for arbitrary dates, zones, and
slot sets. Nothing measured whether the tests would notice a bug in booking race or time
logic. The load check ran one 10-second profile, production deploys were not smoke-checked
after switching images, and rollback was a manual workflow with no version confirmation or
rehearsal path outside production.

## Decision

- **Property-based invariants.** `FsCheck.Xunit` tests in `ClinicApi.Tests` check that
  consecutive `ClinicTime.DayRangeUtc` days meet exactly, last 23–25 hours, and assign every
  UTC instant to a single clinic day across Manila, New York, London, Lord Howe, Santiago,
  Havana, and Beirut; `SlotSearch.ForDate`, `OnDate`, and `NotBefore` are checked against
  in-memory filters including half-open boundary instants. Fixed tests cover midnight DST
  transitions where the local day is skipped or repeated.
- **Mutation testing.** `dotnet-stryker` 5.2.0 is pinned in `.config/dotnet-tools.json`
  and configured in `tests/ClinicApi.Tests/stryker-config.json` to mutate `ClinicTime`,
  `SlotSearch`, and `TransactionRetry` against the unit suite. The nightly `mutation` job
  runs it, fails below a score of 60, and uploads the HTML/JSON report as an artifact.
  Baseline and survivor notes are in `docs/mutation-testing.md`.
- **Soak and spike load.** `load/slot-search.js` selects `load`, `soak`, or `spike` by
  `LOAD_PROFILE`. Pull-request CI keeps the short `load` profile; the nightly `load` job runs
  a 10-minute soak and a 60-VU ramp spike against the API with Postgres.
- **Post-deploy smoke and auto-rollback.** The production job in `ci.yml` captures the live
  version before deploying, waits for the pushed SHA to report ready, runs
  `scripts/ops.py` health and slot smoke through `scripts/deploy_check.py`, and on a failed
  smoke or readiness check redeploys the previous SHA through the Render deploy hook,
  waits for that version, and still fails the job. It requires a `PRODUCTION_URL`
  repository or production-environment variable.
- **Rehearsable rollback.** `rollback.yml` accepts `environment` (`production` default,
  or `staging`), verifies the target tag exists, redeploys it, and waits for
  `/health/ready` to report that version. `docs/runbooks/operations.md` defines the
  quarterly staging rollback drill and records its results; production stays manual.

## Alternatives considered

- **Run Stryker on every pull request.** The scoped mutation run takes about 1.5 minutes
  locally and would add another slow job to every PR; nightly keeps the feedback loop
  while still catching suite regressions.
- **Mutate endpoint and integration code too.** The booking-race endpoint tests need
  Postgres/Testcontainers and are nondeterministic under mutation; mutating the pure time and
  retry logic gives a stable score, and the integration race tests stay the behavioural proof.
- **Separate k6 scripts per profile.** Repeating the request and checks in three files drifts;
  one script with an explicit `LOAD_PROFILE` keeps the same request surface.
- **Manual rollback only.** A runbook step can be missed during an incident; automated rollback
  on smoke failure is bounded by the same deploy hook already used for deploy and rollback.
- **Rehearse rollback on production.** Production drills risk patient-facing traffic; staging
  uses the same workflow and tag checks without disturbing production.

## Consequences

- `FsCheck.Xunit` 3.6.0 is a new direct test dependency; lockfiles and license checks include it.
- `dotnet tool restore` is needed before `dotnet stryker`; the nightly job downloads the tool
  and uploads the report artifact.
- The production deploy job can run up to 25 minutes when waiting and rolling back; it fails
  when `PRODUCTION_URL` is unset rather than skipping verification.
- The nightly load job runs for about 10 minutes on every scheduled run; spike thresholds
  assume the single local instance stays within its 64-request concurrency permit.
- One mutation survivor remains in `TransactionRetry` (`20 / tries`); it changes backoff timing
  rather than retry correctness and is recorded in the mutation report.
- A rollback ack by Render does not prove the previous version serves; the workflow now waits
  on `/health/ready` and fails if the version does not appear.

## Use of AI

- Tools/models: Command Code.
- What AI influenced: property and mutation tests, Stryker and k6 configuration, deploy
  verification and rollback script, workflow changes, runbook updates, and this record.
- Human verification: local format check, warnings-as-error build, unit tests, Python tests,
  scoped Stryker run (97.83%), and workflow YAML review; staging rollback rehearsal and CI
  workflow runs are pending the repository owner.

## When to revisit

- Mutation runtime grows past the nightly budget or a second project needs mutation coverage.
- A queue or rate-limit change makes the spike profile's 60-VU target inconsistent with the
  deployed concurrency permit.
- Rollback needs to cover database migrations or more than an image tag; a single previous
  SHA redeploy is no longer sufficient.
