# 16. Replicas, shared assistant budget, and trusted forwarded headers

- Status: accepted; the per-process rate limiter is superseded by [ADR 0017](0017-rate-and-concurrency-limits.md)
- Date: 2026-12-24

## Context

The API can run as several processes behind one load balancer, all using the same Postgres
database and Redis. State kept only inside one process is invisible to the other replicas and
disappears on deploy. The assistant daily token budget was an in-process dictionary, so each
replica allowed every caller the full daily allowance, and a deploy reset the count.

Requests also arrive through a balancer that terminates TLS and adds `X-Forwarded-For` and
`X-Forwarded-Proto`. Without processing those headers, the app sees the balancer's address
and the wrong scheme. Accepting them from any peer lets a caller spoof the client address or
scheme.

## Decision

- Store assistant token spend in Postgres table `AssistantDailyUsage`, keyed by
  `(Caller, DayUtc)`, and increment it with one atomic `INSERT ... ON CONFLICT` upsert.
  `AssistantBudget` is scoped to the request and writes through `ClinicDbContext`.
- Install forwarded-header processing only when `ForwardedHeaders:KnownProxies` or
  `ForwardedHeaders:KnownNetworks` names a trusted peer or network. Clear the framework's
  loopback defaults, accept `X-Forwarded-For` and `X-Forwarded-Proto` with `ForwardLimit` 1,
  and do not add the middleware when both lists are empty. The AWS lab task definition trusts
  the two public subnet CIDRs that hold ALB nodes. The Render service configures no trusted
  proxy because its ingress addresses are not fixed in this repo.
- Keep shared domain state in Postgres and Redis: bookings, idempotency records and audit rows
  in Postgres; the slot-search cache and version in Redis; outbox leases, retention, archive
  runs and startup migrations coordinated by Postgres locks. Readiness breakers, outbound
  circuit breakers, single-flight coalescing, database pool counters and the assistant request
  rate limiter stay per process. (Superseded by ADR 0017: API and assistant request rate
  limits and the concurrency limit now use Redis.)

## Alternatives considered

- **Redis counter for the assistant budget.** Fast and shared, but Redis is an optional cache
  that may be unavailable or flushed; losing spend accounting resets the daily allowance. The
  budget belongs in durable storage.
- **Sticky sessions or one replica.** Avoids some shared-state changes but still resets the
  budget on deploy and prevents load sharing or zero-downtime replacement.
- **Trust every forwarded header.** Simple, and matches enabling framework defaults, but any
  caller can set the client IP or scheme. Empty trust lists also make the framework middleware
  fall back to trusting every peer, so the middleware must not be installed at all.
- **Read the leftmost forwarded address or remove `ForwardLimit`.** A caller-supplied chain
  could then choose the address the app records.

## Consequences

- Positive: assistant spend is shared across replicas and survives deploys; forwarded client
  address and scheme are used only when the socket peer is a configured balancer; a booking
  or idempotent retry behaves the same through any replica.
- Negative: each replica keeps its own assistant rate-limit window, readiness breaker state
  and connection pools. With `Resilience:DatabasePoolMaxSize` 20 per role, N replicas can open
  up to N × 40 database connections.
- Unresolved items: the assistant request rate limiter is still per process; Render forwarded
  headers stay untrusted until a fixed ingress proxy address is configured; budget usage has
  no alert or dashboard yet.

## Use of AI

- Tools/models: OpenCode / DeepSeek V4.1 Flash 1214.
- What AI influenced: drafting the shared budget storage and migration, forwarded-header
  trust configuration, cross-instance tests, runbook and this record.
- Human verification: format check, warnings-as-error build, 82 unit tests, and 14 targeted
  integration tests (`AssistantApiTests`, `ReplicaTests`); full local integration suite not
  rerun in this session; repository owner review is still required before merge.

## When to revisit

- A shared, Redis-backed rate limiter or concurrency limit replaces the per-process limiter.
- Render publishes fixed ingress proxy ranges, or another deployment can name its balancer.
- Connection count per database reaches its limit across replicas.
- Budget or limiter usage needs alerting or operator reporting.
