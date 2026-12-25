# Traffic limits

Use this when callers see `429` or `503` responses, when tuning how much traffic one replica
accepts, or when checking whether a limit is shared across replicas.

## What is limited

Every `/v1` request passes through `TrafficLimitMiddleware` after authentication and before
authorization. Health endpoints and docs are not limited.

| Limit | Key | Default | Rejection |
| --- | --- | --- | --- |
| General API rate limit | authenticated `sub`, else remote address | 600 requests per 60 s | `429 rate_limited` |
| Assistant rate limit | same caller key, `/v1/assistant/messages` only | 10 requests per 60 s | `429 assistant_rate_limited` |
| In-flight concurrency | one service-wide pool | 64 live leases | `503 server_busy` |

Both `429` and `503` responses carry a `Retry-After` header in seconds. A request over the
concurrency limit waits briefly instead of failing at once: it can sit in the wait queue for
`QueueTimeoutMs`, and only a full queue or an expired wait returns `503`.

## Settings

| Setting | Meaning |
| --- | --- |
| `Traffic:RateLimit:Enabled` | false turns off the general API rate limit |
| `Traffic:RateLimit:PermitLimit` | requests allowed per window per caller (default 600) |
| `Traffic:RateLimit:WindowSeconds` | general window length in seconds (default 60) |
| `Assistant:RateLimit:Enabled` | false turns off the assistant rate limit |
| `Assistant:RateLimit:PermitLimit` | assistant requests per window per caller (default 10) |
| `Assistant:RateLimit:WindowSeconds` | assistant window length in seconds (default 60) |
| `Traffic:Concurrency:Enabled` | false turns off the in-flight limit and wait queue |
| `Traffic:Concurrency:PermitLimit` | live in-flight leases across the service (default 64) |
| `Traffic:Concurrency:QueueLimit` | waiters allowed per replica before `503` (default 16) |
| `Traffic:Concurrency:QueueTimeoutMs` | longest wait for a lease (default 2000) |
| `Traffic:Concurrency:PollMs` | Redis retry interval for a queued request (default 25) |
| `Traffic:Concurrency:LeaseSeconds` | lease expiry if a request never releases it (default 35) |

## How it works

- Rate limit counters live at `clinic:traffic:rate:<policy>:<caller>`. One Lua script
  increments the counter and sets the expiry when the key is created; expired counters are
  dropped by Redis.
- Concurrency leases live in the sorted set `clinic:traffic:concurrency:leases`, scored by
  expiry time. One Lua script removes expired members and adds the request token only while
  the set is below `PermitLimit`. The token is removed when the request finishes.
- If Redis is not configured or fails, the limiters use process-memory windows and a local
  semaphore. Limits then apply per replica instead of per service, and a restart clears them.
- With forwarded headers untrusted (the Render configuration), the caller key for anonymous
  requests is the proxy socket address, so those callers share one rate limit there.

## Checks

```bash
dotnet test tests/ClinicApi.Tests --nologo --filter "FullyQualifiedName~TrafficLimiterTests"
dotnet test tests/ClinicApi.IntegrationTests --nologo --filter "FullyQualifiedName~TrafficLimitTests"
```

## Limits

- Fixed windows allow up to twice `PermitLimit` requests across a window boundary.
- The wait queue is per instance. N replicas can hold up to N × `QueueLimit` waiters, and only
  the permits are shared through Redis.
- A killed process leaves its leases until `LeaseSeconds` expires, lowering capacity briefly.
- Each queued request polls Redis every `PollMs`; a large queue or many replicas multiplies
  that Redis traffic.
- Rate-limit and concurrency counters are not exported to metrics or dashboards yet.
- Kong is not deployed; the optional edge limiter is not configured on the live path.
- The CI load test disables the general API rate limit and concurrency limiter so k6 measures the slot-search path; the limit behavior is covered by the traffic limiter unit and integration tests.
