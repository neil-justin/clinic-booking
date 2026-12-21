# 11. Versioned Redis cache for slot search

- Status: accepted
- Date: 2026-12-22

## Context

`GET /v1/slots` is a public read-heavy endpoint. After the partial indexes from ADR 0010, the
database is fast, but identical requests for one date and page still repeat the same query. The
free path has one API instance and sleeps when idle, so the cache also needs to share state with
the next wake cycle without keeping correctness in process memory. Clients need a way to ask for
a copy that is not older than the booking they just made, and conditional requests should avoid
resending an unchanged body.

## Decision

Cache slot-search responses in Redis with query-shaped keys
(`[<prefix>:]clinic:slots:search:<date>:<doctor|all>:<page>:<pageSize>`). `Cache:KeyPrefix` namespaces
keys and the version key so staging and production can share one free Render Key Value instance.
Each entry stores the JSON body, a SHA-256 strong ETag, and a global slot version. A Redis
counter `[<prefix>:]clinic:slots:version` is
incremented after a successful booking, cancellation, or slot creation. Entries from older
versions are ignored, which invalidates all slot-search keys without scanning Redis.

Responses include `ETag`, `X-Slot-Version`, `X-Cache`, and `Cache-Control` with
`stale-while-revalidate`. A fresh entry is returned directly. A stale entry is returned
immediately while one background task refreshes it from Postgres. Concurrent misses for the same
key share one in-process single-flight load, which also increments the
`clinic.slotsearch.db_loads` metric once. Clients may send `minVersion`; an entry older than that
is bypassed and reloaded from the database.

When `ConnectionStrings:Redis` is missing or Redis errors, slot search bypasses the cache and
queries Postgres directly. When the `SameDayCutoff` feature flag is active the response depends
on the current time, so that request also bypasses the cache.

## Alternatives considered

- **In-memory cache only.** Fastest and no dependency, but lost on every Render restart and not
  shared once there are two replicas. Redis is already the planned shared cache and limiter.
- **Delete cache keys on every write.** Precise invalidation needs an index of keys per date and
  doctor and races with in-flight fills. A monotonic version is one atomic counter and cannot
  miss a stale entry.
- **Cache responses in the CDN only.** CDN caching is `m12l3`; it protects the edge but does not
  help internal callers or replace a database-side cache, and invalidation still needs a version.
- **Cross-instance single-flight lock in Redis.** Useful when many replicas take the same cold
  key, but adds lock expiry and retry handling before there is more than one instance.

## Consequences

- Positive: repeated slot searches avoid Postgres, stale entries do not block the response path,
  conditional GETs return `304`, and a client can require a version at or above its own write.
- Negative: any slot write invalidates every cached search version, not only the affected date;
  the cache is best-effort during a Redis outage; stale responses can be served for at most the
  stale window; in-process single-flight is per replica; sharing one Key Value across
  environments relies on every service setting a distinct `Cache:KeyPrefix`.
- Unresolved items: targeted date/doctor invalidation, cross-replica single-flight, and Redis
  rate limiting/concurrency limits are future work.

## Use of AI

- Tools/models: OpenCode with DeepSeek V4.1 Flash 1214.
- What AI influenced: drafting the cache service, endpoint headers, Redis wiring, integration
  tests, runbook, and this record.
- Human verification: format, warning-as-error build, unit and integration tests were run
  locally; cache behaviour is covered against a real Redis container; repository owner review is
  still required before merge.

## When to revisit

- Multiple API replicas make per-process single-flight or global invalidation expensive.
- Slot writes become frequent enough that global version bumps hurt hit rate.
- Edge caching in `m12l3` takes over fresh/stale delivery or requires a shared cache contract.
