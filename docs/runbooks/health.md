# Health checks

Use this when a load balancer removes an instance, a deploy never becomes ready, or readiness reports a degraded dependency.

## Endpoints

| Endpoint | Meaning | Typical caller |
| --- | --- | --- |
| `GET /health` or `GET /health/live` | Process is alive; always `200` while the API responds | Render liveness and deploy health check, CI startup wait |
| `GET /health/ready` | Required dependencies are usable; `200` ready or `503` not ready | ALB target group, external synthetic check |

`/health/ready` returns each dependency under `dependencies` with its status, whether it is required, breaker state, probe latency, and database pool load. Liveness never checks the database, so a database outage does not cause the process to be restarted.

## Readiness fields

| Field or setting | Meaning |
| --- | --- |
| `status` | `ready` when every required dependency is healthy; otherwise `not_ready` |
| `dependencies.database` | Required; probes writer and read-only `SELECT 1` queries |
| `dependencies.redis` | Optional cache; `healthy`, `degraded`, or `disabled`; never makes readiness fail |
| `breaker` | `closed`, `open`, or `half_open`; open skips probes until `Health:BreakerBreakMs` expires, then one probe is half-open |
| `pools.writer` / `pools.reader` | `busy`, `max`, `saturation`, and `saturated` from EF connection leases |
| `Resilience:DatabasePoolMaxSize` | Npgsql maximum pool size for each role (default 20) |
| `Resilience:DatabasePoolSaturationRatio` | Busy/max ratio that marks a pool saturated (default 0.8) |
| `Health:ProbeTimeoutMs` | Total probe budget (default 2000) |
| `Health:BreakerFailureThreshold` | Failed probes before the breaker opens (default 2) |
| `Health:BreakerBreakMs` | Open duration before a half-open probe (default 5000) |

Database pool saturation returns `503` with `database.status = degraded`, `detail = connection pool saturated`, and `breaker = closed`. Connection failures or probe timeouts return `database.status = unhealthy` and advance the breaker.

## Routing

- `render.yaml` and `terraform/render.tf`: Render health check path stays `/health` until the new image is deployed, then moves to `/health/ready` in a follow-up apply.
- `infra/aws/network.yaml`: ALB target group health check path is `/health/ready`.
- `observability/synthetic-check.json`: external production probe targets `/health/ready`.
- Liveness remains `/health` for process checks and CI startup.

## Limits

- The breaker is local to one API process and gates readiness probes, not normal request traffic.
- Pool accounting sees connections opened through EF Core; direct Npgsql connections outside the app are not counted.
- Readiness proves the database accepts a trivial query and that capacity is available. It does not run the slot-search plan or call Redis for correctness.
- A failed optional Redis probe leaves the API ready because slot search falls back to Postgres.
