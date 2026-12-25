# 10. Partial indexes for slot search

- Status: accepted
- Date: 2026-12-21

## Context

`GET /v1/slots` filters on `NOT "IsBooked"`, a UTC day range on `StartsAtUtc`, and an optional
`DoctorId`, then orders by `StartsAtUtc` and pages the result. `Slots` had only the
`IX_Slots_DoctorId` foreign-key index. On a local 288,000-row synthetic table (216,000 available
slots), the no-doctor query used a parallel sequential scan over 2730 buffers and took 29.9 ms.
The one-doctor query used the old index, scanned 1447 buffers, sorted the rows, and took 8.0 ms.
The same no-doctor query under pgbench with four clients reached 20.9 tps.

## Decision

Add two partial indexes matching the query shape:

- `IX_Slots_Available_StartsAtUtc` on `Slots ("StartsAtUtc") WHERE NOT "IsBooked"`, for date
  ranges without a doctor filter and ordered paging.
- `IX_Slots_Available_DoctorId_StartsAtUtc` on `Slots ("DoctorId", "StartsAtUtc") WHERE NOT
  "IsBooked"`, for a single doctor's day. It replaces the single-column `IX_Slots_DoctorId`
  index, which is a prefix of the composite index.

After the indexes, the no-doctor plan used the first index (3 buffers, 0.48 ms), the one-doctor
plan used the second (18 buffers, 1.4 ms), and pgbench reached 5573 tps. The integration suite
asserts both plan shapes with `EXPLAIN` and `enable_seqscan = off` so the test does not depend
on table size.

## Alternatives considered

- **A non-partial index on `StartsAtUtc`.** Simpler, but stores booked slots too, making the
  index larger and its scans longer as booking density grows. The query always filters out booked
  slots, so the predicate belongs in the index.
- **Only the composite `(DoctorId, StartsAtUtc)` index.** Serves one-doctor searches but does not
  help the no-doctor date query, because `DoctorId` is the leading column.
- **A covering index with `INCLUDE ("Id", "DoctorId")`.** Avoids heap fetches for the slot list,
  but widens every index entry and makes writes more expensive; revisit if heap fetches dominate
  the plan after real traffic.
- **Caching slot search first.** A later cache change sits in front of this query, but a cache
  in front of a slow sequential scan only hides the database cost on misses and write
  invalidation. Fix the access path first.
- **Partitioning `Slots`.** Month partitioning is separate work; it is a larger operational
  change and unnecessary for the current free-tier data volume.

## Consequences

- Positive: date-only and per-doctor slot searches avoid sequential scans and touch a small
  number of pages; booked slots are absent from the indexes.
- Negative: slot create, book, and cancel now maintain two indexes instead of one; partial
  predicates must match new query shapes; startup migration builds indexes non-concurrently.
- Unresolved items: validate plans on production-size data and consider `CONCURRENTLY` or an
  `INCLUDE` covering index when volume or write rate justifies it.

## Use of AI

- Tools/models: OpenCode with DeepSeek V4.1 Flash 1214.
- What AI influenced: drafting the model index definitions, migration, plan test, runbook, and
  this record.
- Human verification: format, warning-as-error build, unit and integration tests were run
  locally; the EXPLAIN, pgbench, pg_stat_statements, pg_stat_activity, and pg_locks drill was run
  on a local synthetic database; repository owner review is still required before merge.

## When to revisit

- Slot search p95 or `pg_stat_statements` shows another scan or sort after traffic changes.
- Booked slots stop being the majority or query predicates change.
- `Slots` grows enough that startup index creation or write amplification becomes a problem.
