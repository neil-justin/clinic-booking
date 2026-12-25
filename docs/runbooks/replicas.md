# Replicas and shared state

Use this when the API runs more than one instance behind a load balancer, a limit resets on
deploy, or the client address looks like the balancer's.

## What is shared

| State | Where it lives | Shared across replicas |
| --- | --- | --- |
| Assistant daily token budget | Postgres `AssistantDailyUsage`, keyed by `(Caller, DayUtc)` | Yes; atomic upsert per reply |
| Bookings, slots, idempotency records, audit | Postgres | Yes |
| Slot-search cache and version | Redis | Yes |
| API and assistant rate limits, in-flight concurrency leases | Redis keys and sorted set | Yes; process-memory fallback when Redis is unavailable |
| Outbox claim, retention, archive, startup migrations | Postgres leases, locks | Yes; coordination happens in the database |
| Readiness breakers, outbound circuit breakers, database pool counters, single-flight coalescing | Process memory | No; local to one replica |

The assistant budget caller key is the authenticated `sub` claim. The fallback for a request
without a subject uses the remote address after forwarded-header processing. Rate limits
use the same caller key, and their settings and rejection behaviour are in
[traffic-limits.md](traffic-limits.md).

## Forwarded headers

| Setting | Meaning |
| --- | --- |
| `ForwardedHeaders:KnownProxies` | IP addresses allowed to set client address and scheme headers |
| `ForwardedHeaders:KnownNetworks` | CIDR ranges allowed to set those headers |
| `ForwardedHeaders:ForwardLimit` | Number of rightmost proxy entries processed (default `1`) |

With both trust lists empty, the middleware is not added and the app ignores
`X-Forwarded-For` and `X-Forwarded-Proto`. The framework middleware trusts every peer if it is
installed with empty lists, so an empty configuration must not install it. Invalid entries
fail startup.

The AWS compute stack sets `KnownNetworks` to the two public subnet CIDRs that hold ALB nodes.
The Render service leaves both lists unset because its ingress proxy addresses are not fixed
in this repo; requests there use the proxy socket address and `http`.

## Checks

```bash
dotnet test tests/ClinicApi.Tests --nologo --filter "FullyQualifiedName~ForwardedHeadersTests|FullyQualifiedName~TrafficLimiterTests"
dotnet test tests/ClinicApi.IntegrationTests --nologo --filter "FullyQualifiedName~ReplicaTests|FullyQualifiedName~AssistantApiTests|FullyQualifiedName~TrafficLimitTests"
```

## Limits

- When Redis is unavailable, rate limits and the in-flight limit fall back to process memory:
  each replica allows the full configured amount and a restart clears it.
- The concurrency wait queue is per instance; permits are shared through Redis.
- Each replica opens its own writer and reader database pools, each up to
  `Resilience:DatabasePoolMaxSize` (default 20). N replicas can open up to N × 40 connections;
  size this against the database connection limit.
- Readiness breaker state is per replica; one instance can report not ready while another is
  ready.
- Single-flight coalescing is per process; two replicas can each load the same cold cache key
  once.
- Render forwarded headers remain untrusted until a fixed ingress proxy address is
  configured.
