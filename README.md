# Clinicq

Appointment booking and waitlist for a single clinic. A .NET API, an Angular web
client and a Flutter Android client, all deployed from a push to `main`.

Status: the API and its deployment path are in place. The web client, the Android
client and the remaining operational tooling are still being added.

## What it does

- Search open slots by clinic-local date; calendar-day boundaries stay correct across DST.
- Create a booking. The request is idempotent, so a retry cannot double-book.
- Reschedule a booking with an `If-Match` ETag; stale updates get `412`.
- Limit booking floods and slot sniping: per-patient attempt and cancellation windows,
  an active-booking cap, and a short waitlist hold on released slots.
- Offer cancelled slots to a waitlist from a background dispatcher, once per
  patient.
- Keep staff and patient roles apart. A patient sees only their own bookings.
- Revoke a user's tokens immediately with a token version, and throttle repeated login
  attempts per email with `Retry-After`.
- Answer booking questions in plain language, using a function-calling model
  grounded in the clinic's own rules.
- Limit each caller's request rate and cap in-flight requests across replicas, with
  `429` or `503` and `Retry-After` when a limit is reached.
- Serve two clients from one API contract: an Angular web app, and a Flutter APK
  attached to a GitHub release.

## Tech stack

| Layer | Stack |
| --- | --- |
| API | C# on .NET 10, ASP.NET Core minimal APIs, Entity Framework Core, Npgsql, OpenAPI + Scalar, JWT bearer auth |
| Data | PostgreSQL with pgvector (Neon in production), Redis 7.4 for the slot-search cache, version counters, rate limits and concurrency leases |
| AI | Groq `openai/gpt-oss-20b` with tool calling, pgvector-backed clinic knowledge |
| Clients | Angular web app on Cloudflare Pages, Flutter Android APK on GitHub Releases (in progress) |
| Delivery | Docker, Compose, GitHub Actions, Render, Terraform, AWS ECS Fargate with RDS and CloudFormation, kind with Helm and ArgoCD |
| Observability and tests | OpenTelemetry, Serilog, Grafana Cloud, Prometheus, Grafana, Jaeger, xUnit, Testcontainers, BenchmarkDotNet, k6, OWASP ZAP |

## Architecture

```mermaid
---
config:
  theme: base
  themeVariables:
    primaryColor: "#e6edf3"
    primaryTextColor: "#1f2328"
    primaryBorderColor: "#57606a"
    secondaryColor: "#e6edf3"
    lineColor: "#57606a"
    textColor: "#1f2328"
    edgeLabelBackground: "#f6f8fa"
    clusterBkg: "#d0d7de"
    clusterBorder: "#8c959f"
    titleColor: "#1f2328"
---
flowchart LR
  subgraph Clients
    Web["Angular web<br/>Cloudflare Pages"]
    Apk["Flutter APK<br/>GitHub Releases"]
  end

  subgraph Edge
    Cdn["Cloudflare Worker edge cache<br/>GET /v1/slots"]
  end

  subgraph "Render: N stateless replicas"
    Lb["Load balancer<br/>health check on /health/ready"]
    Api["ASP.NET Core API<br/>/v1/slots · /v1/bookings<br/>/v1/assistant/messages"]
    Outbox["Outbox worker<br/>lease and fencing token"]
    Purge["Retention worker"]
  end

  subgraph "Neon: PostgreSQL"
    Db[("Slots, Bookings,<br/>OutboxMessages, AuditLogs")]
    Dlx[("OutboxDeadLetters")]
  end

  Redis[("Redis<br/>slot cache, version,<br/>rate and concurrency limits")]
  Groq["Groq<br/>openai/gpt-oss-20b"]
  Grafana["Grafana Cloud<br/>traces, metrics, alerts"]
  Logs["Structured JSON logs"]

  Web -->|"GET /v1/slots"| Cdn
  Web -->|"other API calls"| Lb
  Apk --> Lb
  Cdn -->|"cache miss"| Lb
  Lb --> Api
  Api -->|"read, write,<br/>audit + outbox row"| Db
  Api -->|"slot cache, version,<br/>rate and concurrency limits"| Redis
  Api -->|"tool calls"| Groq
  Api -.->|"OTLP"| Grafana
  Api --> Logs
  Outbox -->|"FOR UPDATE<br/>SKIP LOCKED"| Db
  Outbox -->|"waitlist notification"| Logs
  Outbox -->|"park failure"| Dlx
  Purge -->|"expired rows +<br/>retention.purged"| Db
  Purge -.->|"OTLP"| Grafana
```

## Prerequisites

- .NET 10 SDK. `global.json` pins the 10.0.4xx band.
- Docker with Compose, for the local database and the integration tests.
- Node.js for the Angular client, Flutter SDK for the Android client.

## Run locally

```bash
docker compose up --build
curl localhost:18080/health/live    # {"status":"ok","version":"dev"}
curl localhost:18080/health/ready   # dependencies and readiness
```

Compose starts Postgres, Redis, and the API on port 18080; migrations run at startup. In
development the API serves docs at `/scalar/v1` from `/openapi/v1.json`.

## Test

```bash
dotnet test                                     # both projects
dotnet test tests/ClinicApi.IntegrationTests    # needs Docker
```

The unit suite needs nothing but the SDK. The integration suite starts its own
Postgres through Testcontainers and calls the API in process.

Delivery gates catch client and data breaks before merge:

- OpenAPI breaking-change diff against [`docs/openapi/v1.json`](docs/openapi/v1.json)
- EF migration drift check and destructive-migration lint
- feature flag expiry check for `Features:<name>:ExpiresOn`
- PII-in-logs test, architecture fitness tests, token revocation, and login throttle tests

Update `docs/openapi/v1.json` with
`python3 .github/scripts/export-openapi.py --output docs/openapi/v1.json` when a contract
change is intentional.

Property-based tests (FsCheck) check that clinic days partition the calendar and that
slot queries return exactly the expected day range. Stryker mutation testing targets
booking retry and time logic in nightly CI and uploads the report; see
[`docs/mutation-testing.md`](docs/mutation-testing.md) and ADR 0020.

`.github/workflows/ci.yml` runs on pull requests and pushes; its production deploy waits
for the new version, runs post-deploy smoke, and redeploys the previous image when smoke
fails. `.github/workflows/nightly.yml` is the scheduled workflow for the HTTP booking
journey, 10-minute soak and 60-VU spike load profiles, mutation report, and security scans.
See ADR 0019 and [`docs/runbooks/auth.md`](docs/runbooks/auth.md) for token revocation and
login throttle.

Enable the local hooks once per clone:

```bash
git config core.hooksPath .githooks
```

The pre-commit hook runs gitleaks on staged changes; gitleaks uses the local binary
or the pinned Docker image when Docker is available. Full formatting checks stay in
CI.

## Operate

Start at [`docs/runbooks/operations.md`](docs/runbooks/operations.md) for the deployed API:
service map, first response, alert-to-runbook table, rollback, and scripted checks. Supporting
procedures:

- [`docs/runbooks/alert-hygiene.md`](docs/runbooks/alert-hygiene.md): alert rule audit, record,
  and Grafana Cloud apply workflow.
- [`docs/runbooks/chaos-calendar.md`](docs/runbooks/chaos-calendar.md): weekly database-kill and
  dependency-blackhole drills in `.github/workflows/chaos.yml`.
- `.github/workflows/observability.yml`: applies the Grafana config from the observability
  files on `main` (or by manual dispatch) through the `observability` environment.

Run the scripted runbook checks against an environment:

```bash
python3 scripts/ops.py health --base-url http://localhost:18080
python3 scripts/ops.py smoke --base-url http://localhost:18080
python3 scripts/ops.py archive --base-url http://localhost:18080 --token "$STAFF_TOKEN"
python3 observability/provision.py --dry-run   # SLO and alert hygiene audit, no credentials
```

## Also here

The same API is deployed to AWS as a lab: ECS Fargate behind an ALB, RDS for
Postgres, and one CloudFormation command that creates the stack and one that
deletes it. A smaller lab runs the image on kind with Helm and ArgoCD. Production
stays on Render.

## Contributing

Open an issue for a bug or a question. Pull requests are welcome for fixes; for
anything larger, open an issue first so we can agree on the approach.

## License

UNLICENSED. There is no `LICENSE` file yet, so no rights are granted beyond
reading the code.
