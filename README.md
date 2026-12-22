# Clinic Booking Platform

Appointment booking and waitlist for a single clinic. A .NET API, an Angular web
client and a Flutter Android client, all deployed from a push to `main`.

Status: the API and its deployment path are in place. The web client, the Android
client and the operational tooling are still being added.

## What it does

- Search open slots by date. Results come from the database, then a Redis cache
  and the CDN edge.
- Create a booking. The request is idempotent, so a retry cannot double-book.
- Reschedule a booking with an `If-Match` ETag; stale updates get `412`.
- Offer cancelled slots to a waitlist from a background dispatcher, once per
  patient.
- Keep staff and patient roles apart. A patient sees only their own bookings.
- Answer booking questions in plain language, using a function-calling model
  grounded in the clinic's own rules.
- Serve two clients from one API contract: an Angular web app, and a Flutter APK
  attached to a GitHub release.

## Architecture

```mermaid
flowchart LR
  subgraph Clients
    Web["Angular web<br/>Cloudflare Pages"]
    Apk["Flutter APK<br/>GitHub Releases"]
  end

  subgraph Edge
    Cdn["Cloudflare CDN<br/>cached GET /v1/slots"]
  end

  subgraph "Render: N stateless replicas"
    Lb["Load balancer<br/>health check on /health"]
    Api["ASP.NET Core API<br/>/v1/slots, /v1/bookings"]
    Dispatcher["Outbox dispatcher<br/>lease and fencing token"]
  end

  subgraph "Neon: PostgreSQL"
    Db[("bookings, partitioned<br/>by month")]
    Dlx[("dead letters")]
  end

  Redis[("Redis<br/>slot cache, rate limits")]
  Groq["Groq<br/>tool calling"]
  Mail["Email provider"]
  Grafana["Grafana Cloud<br/>traces, metrics, alerts"]

  Web --> Cdn --> Lb
  Apk --> Lb
  Lb --> Api
  Api -->|"read, write,<br/>outbox row"| Db
  Api -->|"cache, counter"| Redis
  Api -->|"function calls"| Groq
  Api -.->|"OTLP"| Grafana
  Dispatcher -->|"FOR UPDATE<br/>SKIP LOCKED"| Db
  Dispatcher -->|"book or cancel"| Mail
  Dispatcher -->|"park failure"| Dlx
```

The API holds no session state, so any replica can serve any request. Rate limits
and the slot cache live in Redis, which makes both per service instead of per
replica. Schema migrations run at startup under a Postgres advisory lock, and a
second instance starting at the same moment waits for the first instead of racing
it.

A booking writes its row and its outbox message in one transaction. The dispatcher
claims due rows with `FOR UPDATE SKIP LOCKED`, so two replicas never send the same
email, and a lease with a fencing token stops a paused dispatcher from writing
after it wakes. A message that fails repeatedly moves to the dead-letter table,
where it can be replayed.

## Prerequisites

- .NET 10 SDK. `global.json` pins the 10.0.4xx band.
- Docker with Compose, for the local database and the integration tests.
- Node.js for the Angular client, Flutter SDK for the Android client.

## Run locally

```bash
docker compose up --build
curl localhost:18080/health    # {"status":"ok"}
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

Enable the local hooks once per clone:

```bash
git config core.hooksPath .githooks
```

The pre-commit hook runs `dotnet format --verify-no-changes` and gitleaks on staged
changes; gitleaks uses the local binary or the pinned Docker image when Docker is
available.

## CI and supply-chain gates

`.github/workflows/ci.yml` runs on pull requests, pushes to `main`, and weekly:

- unit and integration tests with locked NuGet restore (`packages.lock.json`);
- `dotnet format --verify-no-changes` and build with warnings as errors;
- CodeQL C# SAST, gitleaks secret scanning, and a NuGet vulnerability gate;
- coverage merged from both suites, with 80% line and 55% branch thresholds in `.netconfig`;
- license allowlist check, CycloneDX and SPDX SBOM artifacts, and Trivy image scan;
- OWASP ZAP baseline scan against the running API, plus full OpenAPI scans as anonymous, patient and staff with high-risk findings failing the job;
- cosign keyless image signing and verification after push;
- CloudFormation lint/policy checks and Terraform plan drift checks.

Image promotion and deployment wait for the security, supply-chain, coverage, ZAP,
and load gates. See ADR 0007. CBOM generation is not enabled yet; CodeQL crypto
queries and review cover weak-crypto checks.

## Repository layout

- `src/ClinicApi/` — the API, one project: `Api/` endpoints, `Domain/` entities,
  `Data/` DbContext and migrations, `Platform/` observability and resilience.
- `tests/` — unit and integration suites. `benchmarks/` — slot-search baseline.
- `render.yaml` — production (ADR 0005). `terraform/` imports the live GitHub and
  Render resources; CI plans them on every push to catch drift. `infra/aws/` —
  secondary AWS lab target (ADR 0006), not the live deployment.
- `observability/`, `load/` — Grafana Cloud dashboards/alerts/SLOs, the k6 load
  test, and `observability/selfhosted/` (local Prometheus, Grafana, Jaeger and
  OpenTelemetry Collector).
- `docs/` — ADRs, review checklist, AI guardrails and usage record, checklists, and
  runbooks.

## Deploy

CI publishes `ghcr.io/neil-justin/clinic-booking`, and Render's free plan pulls
that image and checks `/health`. The service definition lives in `render.yaml`;
the Neon connection string is set in the Render dashboard. A release is gated on
staging through a GitHub environment, rolls back by image tag, and can be turned
off with a feature flag. Traces, metrics and alerts go to Grafana Cloud, and the
alerts point at a runbook in `docs/`.

Production runs on free tiers: Render for the API, Neon for Postgres, Cloudflare
Pages for the web client, and GitHub Releases for the APK.

## Secrets and database roles

Production uses two Neon logins: the owner login in `ConnectionStrings__Clinic` for
migrations and writes, and a `SELECT`-only `clinic_reader` login in
`ConnectionStrings__ClinicReadOnly` for every read (slot search, token issue, booking
lookup, and assistant lookups). When the read-only connection is missing the app logs a
warning and falls back to the writer. Two logins is the minimum split; the writer login
also owns the schema. Create or update the role with `infra/postgres/reader-role.sql`;
rotate credentials with `docs/runbooks/secret-rotation.md`, which also records the manual
cadence, overlap limits, and when a secrets manager earns its place. `.env.example` lists
the local Compose variables.

## Audit trail and data retention

Patient-data writes (`booking.created`, `booking.cancelled`, `waitlist.joined`) and booking views
(`booking.viewed`) add a row to `AuditLogs` in the same transaction as the change. Audit rows hold
actor, action, resource and patient identifiers plus a correlation id; they never hold names,
emails, or clinical text. A Postgres trigger rejects updates and deletes, so the table is
append-only.

A background worker purges waitlist entries older than 30 days, bookings whose slot started more
than 365 days ago, and processed outbox messages older than 7 days. Each purge run commits one
`retention.purged` audit row with its counts and cutoffs in the same transaction. Windows and the
interval are configuration values under `Retention`. Waitlist log lines use the patient id, not
the email. See `docs/runbooks/data-retention.md` and ADR 0009 for the policy and its limits.

## Query performance

Slot search uses two partial indexes on `Slots`, limited to unbooked rows, for date-only and
per-doctor searches. The old single-column doctor index is replaced by the composite
`(DoctorId, StartsAtUtc)` index. Plans, `pg_stat_statements`, `pgbench` numbers, and a lock-wait
check are in `docs/runbooks/query-performance.md`; see ADR 0010 for the trade-offs.

## Slot search cache

`GET /v1/slots` responses are cached in Redis per date, doctor, page, and page size. The cache
serves fresh entries, serves stale entries while one background task refreshes them, returns a
strong `ETag` (and `304` on `If-None-Match`), and includes `X-Slot-Version` and `Cache-Control`.
Clients can send `minVersion` to refuse a response older than a write they made. Bookings,
cancellations, and slot creation increment the global slot version, so older cached entries are
ignored; the version is also returned as `X-Slot-Version` on those writes. Cold misses for the
same key share one in-process database load. Redis is configured with `ConnectionStrings:Redis`;
without it the endpoint bypasses the cache and reads Postgres directly. The live path uses one
free Layerbase Redis database per environment. See `docs/runbooks/slot-cache.md` and ADR 0011.

## Booking concurrency

Slot claiming uses a conditional update inside a transaction plus the unique index on
`Bookings.SlotId`; concurrent bookings for one slot yield one `201` and one `409`. Booking
creation and reschedule run at serializable isolation and retry Postgres `40001`/`40P01` up to
three times. Bookings carry a row `Version`; `GET` and writes return it as a strong `ETag`, and
`PATCH /v1/bookings/{id}` requires `If-Match`. A stale ETag gets `412 version_mismatch`, a
missing one `428 precondition_required`, and a taken target slot `409 slot_unavailable`. See
`docs/runbooks/booking-concurrency.md` and ADR 0012.

## API

The generated OpenAPI document is served at `/openapi/v1.json` in development,
with a Scalar UI alongside it. It declares the bearer authentication scheme and
the `Idempotency-Key` header. The web and Android clients generate their typed
HTTP layers from that document.

Setting `Api:Sunset` to a timestamp adds `Deprecation` and `Sunset` headers to
every `/v1` response, so clients can see a version being retired before it goes
away.

## Decisions

Storage, identifiers, hosting, testing and the AWS deployment each have a record
in `docs/adr/`. Read those before changing a choice they cover.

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
