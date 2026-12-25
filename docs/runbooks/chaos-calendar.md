# Recurring chaos calendar

Use this when scheduling, running, or reviewing a controlled failure drill. The drills run on
the local/CI path; they do not pause Neon or Render production services. A production incident
still follows [operations.md](operations.md) and the alert runbooks.

## Schedule

| Cadence | Drill | Trigger | Passes when |
| --- | --- | --- | --- |
| Every Monday 04:41 UTC | Database kill | `.github/workflows/chaos.yml` job `database-kill`; cron `41 4 * * 1` | Liveness stays `200`, readiness becomes `503` with an open breaker, later probes skip while open, and readiness recovers after the database returns |
| Every Monday 04:41 UTC | Dependency blackhole | `.github/workflows/chaos.yml` job `dependency-blackhole`; same cron | A blackholed database connection is cut off with `504` inside the request deadline instead of hanging |
| On demand | One drill or both | `gh workflow run chaos.yml -f drill=all`, `drill=database-kill`, or `drill=dependency-blackhole` | The selected job passes |
| Quarterly | Calendar review | Calendar reminder | Both drills still match the current dependencies, pass locally, and are assigned a next review date |

The first scheduled run is the first Monday after this workflow merges. No secret is required;
Testcontainers uses the GitHub runner's Docker.

## Database kill drill

The workflow runs:

```bash
dotnet test tests/ClinicApi.IntegrationTests --nologo \
  --filter "FullyQualifiedName~Health_DatabaseOutage_StaysLiveThenRecovers"
```

The test starts the API with a 1-failure breaker threshold, a 250 ms break, and a 1 s probe
timeout, then pauses the Postgres container mid-test. It proves:

- `/health/live` remains `200` because liveness never probes the database.
- `/health/ready` becomes `503 not_ready`, `database.status = unhealthy`, `breaker = open`.
- The next readiness probe is skipped while the breaker is open.
- After Postgres resumes, readiness returns to `200 ready` with `database.status = healthy` and
  `breaker = closed`.

A timeout or a failed recovery is a failure. Do not increase the recovery waits to make it
pass; find out why the breaker did not close or the pool did not reconnect.

## Dependency blackhole drill

The workflow runs:

```bash
dotnet test tests/ClinicApi.IntegrationTests --nologo \
  --filter "FullyQualifiedName~RequestDeadlineTests"
```

A local TCP listener accepts connections and never answers, while the API points its writer
connection at that port with a 1 s request timeout and a 1 s database timeout. After a warm-up
request, the timed request must return `504 Gateway Timeout` with security headers and finish
between 300 ms and 3000 ms. It proves the deadline, Npgsql timeout, and exception mapping
stop a hung dependency instead of holding the request.

The local `compose.yaml` Toxiproxy service remains available for manual latency or blackhole
experiments against Postgres. This scheduled drill uses the in-process listener so the runner
does not depend on an extra container.

## Local run before a change

Run the same two filters locally before changing health, breaker, timeout, or pool code, and
record the result in the log below when a scheduled or manual drill finds a regression:

```bash
dotnet test tests/ClinicApi.IntegrationTests --nologo \
  --filter "FullyQualifiedName~Health_DatabaseOutage_StaysLiveThenRecovers|FullyQualifiedName~RequestDeadlineTests"
```

## Abort and escalate

- Stop if a baseline `/health/ready` is already failing before the drill starts; fix the
  environment first.
- Stop if a drill fails, and do not rerun it repeatedly hoping for a pass. Capture the failing
  test name, breaker and dependency output, and the recent change.
- Never point these drills at live production. A real production disruption is handled as an
  incident, not a scheduled job.
- After an incident that exposed a missing failure mode, add or extend a drill here and record
  it.

## Drill log

| Date (UTC) | Drill | Trigger | Result | Record |
| --- | --- | --- | --- | --- |
| 2026-12-25 | Database kill and dependency blackhole (local verification run) | Local `dotnet test` filtered command above | Passed: 2 passed, 0 failed, 16 s | `Health_DatabaseOutage_StaysLiveThenRecovers` and `RequestDeadlineTests` both green locally; scheduled workflow run pending merge |

Next calendar review: 2027-03-25.
