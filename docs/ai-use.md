# AI usage record

Record AI-assisted work per task or pull request (DS-930 1.4.3 / FAQ Q3). Keep it
short: which tool/model, what phase, purpose, what was adopted, and how a human
verified it. Do not paste secrets, personal data, or confidential content.

Conversation history and OpenCode tool logs stay local/ignored; see
`docs/ai-guardrails.md`. This file is a project record, not an organization-managed
audit log. Backfill earlier work when its details are known.

| Date | Phase/area | Tool/model | Purpose | Adopted scope | Verification / human check |
| --- | --- | --- | --- | --- | --- |
| 2026-12-21 | Agent harness and review process | OpenCode / DeepSeek V4.1 Flash 1214 | Codify AGENTS rules, review checklist, reviewer subagent, ADR template | Docs and agent config in commits `29374b2`, `f84399b`, `cb72aef`, `0ffc023` | Local format/build checks; owner review pending |
| 2026-12-21 | CI and supply chain | OpenCode / DeepSeek V4.1 Flash 1214 | Add security, license, SBOM, coverage, and pinned-image gates | Workflow/config/lockfiles/docs in commits `f41dab3`, `c20fb3a`, `a5272a1` | Locked restore, format, build, tests, coverage, license, gitleaks, Trivy, Syft checks; owner review pending |
| 2026-12-21 | Agent guardrails | OpenCode / DeepSeek V4.1 Flash 1214 | Add project permissions, local audit/guard plugin, guardrail docs | Config/plugin/docs in commits `d84b23e`, `f19c078` | Plugin guard test and config/plugin load check; owner review pending |
| 2026-12-21 | CI security gates | OpenCode / DeepSeek V4.1 Flash 1214 | Add ZAP baseline and role-based full API scans, cosign keyless signing, local pre-commit hooks, and OpenAPI auth contract | Workflow, `.zap/rules.tsv`, `.github/scripts/seed-scan-users.py`, `.github/scripts/check-zap-reports.py`, `.githooks/pre-commit`, OpenAPI contract, branch-protection terraform, README and ADR updates | Format, warnings-as-error build, unit and integration tests, actionlint, local ZAP baseline and API scans, and hook block/pass checks; owner review pending |
| 2026-12-21 | Least privilege and secrets | OpenCode / DeepSeek V4.1 Flash 1214 | Split all database reads onto a read-only Postgres login and document secret rotation limits | `ClinicReadDbContext`, read-only connection registration and read endpoints, `infra/postgres/reader-role.sql`, Compose/Render config, integration test, `.env.example`, `docs/runbooks/secret-rotation.md` (cadence, overlap limits, secret-manager triggers), README | Format, warnings-as-error build, 63 unit and 51 integration tests, local Compose role check plus database-password and signing-key rotation drill; owner review pending |
| 2026-12-21 | Audit trail and health-data handling | OpenCode / DeepSeek V4.1 Flash 1214 | Add append-only patient-data audit trail, log minimisation, and retention purge with audit row | `AuditLogs` entity and migration trigger, endpoint audit calls, `RetentionPurge` and worker, outbox cleanup, waitlist log minimisation, integration tests, `docs/runbooks/data-retention.md`, ADR 0009, README | Format, warnings-as-error build, 63 unit and 55 integration tests; local retention and audit drill; owner review pending |
| 2026-12-21 | Query performance and indexes | OpenCode / DeepSeek V4.1 Flash 1214 | Add partial slot-search indexes and record the query and lock drill | Slot index migration and model, plan integration test, `docs/runbooks/query-performance.md`, ADR 0010, README | Format, warnings-as-error build, unit and integration tests; local EXPLAIN, pgbench, pg_stat_statements, pg_stat_activity, and pg_locks drill; owner review pending |
| 2026-12-22 | Slot search cache | OpenCode / DeepSeek V4.1 Flash 1214 | Add Redis slot-search cache with invalidation, stale-while-revalidate, ETag, minVersion gate, and single-flight | `SlotSearchCache`, Redis URL parser, endpoint headers and version invalidation, Redis config in Compose/Render, cache metrics and tests, `docs/runbooks/slot-cache.md`, ADR 0011, README | Format, warnings-as-error build, 66 unit and 61 integration tests; local Compose cache drill; owner review pending |
| 2026-12-22 | Booking concurrency | OpenCode / DeepSeek V4.1 Flash 1214 | Add optimistic booking reschedule with If-Match/version, serializable retry, and race tests | `Booking.Version` migration, `PATCH /v1/bookings/{id}`, `TransactionRetry`, concurrency and retry tests, `docs/runbooks/booking-concurrency.md`, ADR 0012, README | Format, warnings-as-error build, 69 unit and integration tests; owner review pending |
| 2026-12-22 | Booking partitioning and archive | OpenCode / DeepSeek V4.1 Flash 1214 | Partition bookings by month and archive closed months in batches with progress | `Bookings` partition migration, `BookingArchive` service and worker, staff archive endpoints, retention purge integration, archive tests, `docs/runbooks/data-retention.md`, ADR 0013 | Format, warnings-as-error build, 69 unit and 68 integration tests; owner review pending |
| 2026-12-23 | Clinic time and DST | OpenCode / DeepSeek V4.1 Flash 1214 | Inject the clinic clock, default to Asia/Manila, map local dates across DST, and share the availability rule | `ClinicTime`, `Clinic:TimeZone`, `SlotSearch` date range, endpoint/audit/cache clock wiring, `chiseled-extra` runtime image for tzdata, DST unit and integration tests, `docs/runbooks/clinic-time.md`, ADR 0014 | Format, warnings-as-error build, 76 unit tests, 6 targeted `SameDayCutoffTests`, and local image build plus zoneinfo check; full local integration run 69/71 with unrelated 504 timeouts under parallel container load (failed cases pass when rerun); owner review pending |
| 2026-12-23 | Health liveness and readiness | OpenCode / DeepSeek V4.1 Flash 1214 | Split liveness from readiness, report dependency breakers and pool saturation, and route health checks to readiness | `HealthEndpoints`, `DependencyReadiness`, `DatabasePoolMonitor`, health integration tests, Render/Terraform/AWS routing, synthetic check and alerts, `docs/runbooks/health.md`, ADR 0015 | Format, warnings-as-error build, 78 unit tests, 7 `ObservabilityTests`; full local integration suite not rerun in this session; owner review pending |
| 2026-12-24 | Replicas and shared state | OpenCode / DeepSeek V4.1 Flash 1214 | Share the assistant daily token budget across instances, trust forwarded headers only from a configured balancer, and prove bookings and idempotent replays work across two hosts | `AssistantDailyUsage` entity and migration, async `AssistantBudget`, `ForwardedHeadersSetup` and pipeline wiring, AWS task forwarded-header trust, `ReplicaTests` and assistant budget integration tests, `docs/runbooks/replicas.md`, ADR 0016 | Format, warnings-as-error build, 82 unit tests, 14 targeted integration tests (`AssistantApiTests`, `ReplicaTests`); full local integration suite not rerun in this session; owner review pending |
| 2026-12-21 | Agent permissions | OpenCode / DeepSeek V4.1 Flash 1214 | Relax project guardrails to config-file read/edit denies only | `.opencode/opencode.jsonc`, `.opencode/plugins/index.js`, `docs/ai-guardrails.md`, ADR 0008/0010 and ADR index, `docs/ai-use.md` | JSON/JS syntax and plugin guard checks; owner requested change and review pending |
| 2026-12-24 | Observability operations | OpenCode / DeepSeek V4.1 Flash 1214 | Point production uptime check at Render's actual service hostname | `observability/synthetic-check.json`, `docs/runbooks/clinic-api.md`, `docs/ai-use.md` | Render service URL and endpoint checks, `provision.py --dry-run`; owner review pending |

## Adding a row

1. Use today's date and the phase/area (planning, requirements, design,
   implementation, testing, quality confirmation, release, operations).
2. Name the tool and model used.
3. Summarize the purpose and the adopted scope (files/commits/PRs).
4. State the tests/reviews/commands that verified it and who accepted it.

## Entry template

| Date | Phase/area | Tool/model | Purpose | Adopted scope | Verification / human check |
| --- | --- | --- | --- | --- | --- |
| YYYY-MM-DD | phase | tool / model | short purpose | files/commits | commands/results; owner |
