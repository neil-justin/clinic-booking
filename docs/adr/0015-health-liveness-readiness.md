# 15. Health liveness, readiness, and dependency breakers

- Status: accepted
- Date: 2026-12-23

## Context

`/health` returned `200` unconditionally. A load balancer could not stop sending traffic to an instance whose database was unreachable or whose connection pool was exhausted. Adding a database check to the liveness path would be worse: a dependency outage would look like a dead process and trigger restarts while the process is healthy. Readiness also needs to show which dependency failed, whether probes are suppressed by a breaker, and whether database capacity is saturated.

## Decision

Split health endpoints:

- `/health` and `/health/live` report liveness with no dependency checks.
- `/health/ready` probes each dependency, reports per-dependency status and breaker state, and returns `200` only when required dependencies are healthy.
- Database probes run `SELECT 1` through both writer and read-only contexts under `Health:ProbeTimeoutMs`. A connection-lease interceptor tracks EF pool usage per role; busy/max above `Resilience:DatabasePoolSaturationRatio` reports `degraded` with `503` before a new connection blocks.
- Each dependency has a small readiness probe breaker. Repeated failures open it for `Health:BreakerBreakMs`; after expiry one half-open probe is allowed, and success closes it. Redis is optional and reports `degraded` without blocking readiness.
- Routing config uses `/health/ready` for the AWS target group and the external synthetic check. Render's health check stays on `/health` until the new image is deployed, then moves to `/health/ready` in a follow-up apply. Liveness stays `/health` for process and startup checks.
- Pool size is bounded by `Resilience:DatabasePoolMaxSize` (default 20) in the Npgsql connection string.

## Alternatives considered

- **One `/health` that checks the database.** Simple, but a database outage fails liveness and invites restarts, and it gives the load balancer no separate signal.
- **Probe only the database.** Misses Redis state, pool saturation, and breaker visibility; leaves operators guessing why readiness changed.
- **Read Npgsql internal pool statistics.** Accurate, but the statistics API is internal in Npgsql 10; depending on it would be brittle. An EF connection-lease interceptor uses public hooks and counts what the application actually checks out.
- **Use one shared pool for read and write roles.** Simpler accounting, but gives up the read-only database login that prevents a query bug from writing.
- **Keep `/health` everywhere and rely on 5xx rates.** Too slow for routing and does not gate a deploy on whether the new instance can reach its dependencies.

## Consequences

- Positive: liveness stays green during a dependency outage; readiness removes the instance from rotation and reports the failing dependency, breaker state, and pool saturation; deploys route only to instances that can query Postgres.
- Negative: each readiness check can issue two short database queries and one Redis ping; probe state is per instance; direct Npgsql connections outside EF are not reflected in pool counters.
- Unresolved items: per-instance breaker state is not shared across replicas; proactive pool metrics in Grafana and an alert on sustained degradation can build on this endpoint.

## Use of AI

- Tools/models: OpenCode with DeepSeek V4.1 Flash 1214.
- What AI influenced: drafting health endpoints, pool lease monitor, readiness probes and breaker tests, routing updates, runbook, and this record.
- Human verification: format, warnings-as-error build, 78 unit tests, and 7 targeted readiness/pool/outage integration tests; full local integration suite was not rerun in this session; repository owner review is still required before merge.

## When to revisit

- Multiple replicas need a shared dependency-state view or per-instance routing decisions.
- Redis becomes required for a request path instead of an optional cache.
- Probes add measurable database load at production health-check frequency.
