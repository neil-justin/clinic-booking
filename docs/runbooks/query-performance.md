# Query performance and slot search indexes

Use this when slot search slows down, a lock waits, or the schema changes. The two indexes below
cover the live `GET /v1/slots` query shape; measure before adding another one.

## Indexes

| Index | Columns | Predicate | Serves |
| --- | --- | --- | --- |
| `IX_Slots_Available_StartsAtUtc` | `StartsAtUtc` | `WHERE NOT "IsBooked"` | date range without a doctor filter, ordered by start time |
| `IX_Slots_Available_DoctorId_StartsAtUtc` | `DoctorId, StartsAtUtc` | `WHERE NOT "IsBooked"` | date range with `doctorId`, ordered by start time |

Both are partial indexes: booked slots are excluded from the index entirely. The composite index
also covers the old single-column `IX_Slots_DoctorId` foreign-key index, so the migration drops
that duplicate.

The predicate is written `NOT "IsBooked"` on purpose. Postgres only uses a partial index when the
query predicate matches the index predicate. A query without `NOT "IsBooked"` will not use these
indexes.

## Find a slow query

`pg_stat_statements` aggregates calls and timings. On a local throwaway database, start Postgres
with `-c shared_preload_libraries=pg_stat_statements` and run `CREATE EXTENSION IF NOT EXISTS
pg_stat_statements;`. On Neon, enable the extension for the branch if it is not already present.

```sql
SELECT calls,
       round(total_exec_time::numeric, 1) AS total_ms,
       round(mean_exec_time::numeric, 2) AS mean_ms,
       rows,
       left(query, 80) AS query
FROM pg_stat_statements
WHERE query ILIKE '%FROM "Slots"%'
ORDER BY total_exec_time DESC
LIMIT 10;
```

`total_exec_time` tells you where total database time goes; `mean_exec_time` tells you the cost
one call pays. `SELECT pg_stat_statements_reset();` starts a fresh measurement window.

## Read one plan

```sql
EXPLAIN (ANALYZE, BUFFERS)
SELECT "Id", "DoctorId", "StartsAtUtc"
FROM "Slots"
WHERE NOT "IsBooked"
  AND "StartsAtUtc" >= TIMESTAMPTZ '2027-01-15 00:00:00+00'
  AND "StartsAtUtc" < TIMESTAMPTZ '2027-01-16 00:00:00+00'
ORDER BY "StartsAtUtc"
LIMIT 20;
```

- **Seq Scan** reads every row. `Rows Removed by Filter` shows how much work the filter threw
  away.
- **Index Scan** walks the index in order; good when the query needs a small ordered slice.
- **Bitmap Heap Scan** gathers matching row locations first, then sorts them; good for a
  narrow filter such as one doctor on one day but it does not preserve index order by itself.
- **Buffers** counts pages touched. Fewer buffers means less I/O and less cache pressure.
- **`ANALYZE "Slots"`** refreshes planner statistics after a bulk load; without it the planner
  may still choose the old plan.

After the two indexes exist, the no-doctor query becomes an `Index Scan using
"IX_Slots_Available_StartsAtUtc"`, and the one-doctor query becomes a `Bitmap Index Scan on
"IX_Slots_Available_DoctorId_StartsAtUtc"`.

## Measure under load

Use `pgbench` with a script that runs the same query repeatedly, before and after the index:

```bash
pgbench -h 127.0.0.1 -U clinic -d clinic -n -c 4 -j 2 -T 5 -f slot-search.sql
```

On a local 288,000-row synthetic table (216,000 available slots, 90 days, 200 doctors), the
measured result was:

| Measurement | Before indexes | After indexes |
| --- | --- | --- |
| No-doctor `EXPLAIN ANALYZE` | `Parallel Seq Scan`, 2730 buffers, 29.9 ms | `Index Scan`, 3 buffers, 0.48 ms |
| One-doctor `EXPLAIN ANALYZE` | old `IX_Slots_DoctorId` bitmap, 1447 buffers, 8.0 ms | partial composite bitmap, 18 buffers, 1.4 ms |
| pgbench, 4 clients, 5 s | 20.9 tps, 191 ms average latency | 5573 tps, 0.72 ms average latency |

These are local synthetic numbers, not production promises. Run the same benchmark on your data
before claiming an improvement.

## Explain a lock wait

Session A updates a slot and stays open; session B updates the same slot and waits. While both
are open, inspect live sessions and locks:

```sql
SELECT pid, state, wait_event_type, wait_event, left(query, 60) AS query
FROM pg_stat_activity
WHERE datname = 'clinic' AND pid <> pg_backend_pid()
ORDER BY pid;

SELECT pid, locktype, mode, granted, relation::regclass AS relation, transactionid
FROM pg_locks
WHERE pid <> pg_backend_pid()
  AND locktype IN ('transactionid', 'tuple', 'relation')
ORDER BY granted, pid, locktype;
```

The waiter shows `wait_event_type = Lock`, `wait_event = transactionid`, and a `pg_locks` row with
`locktype = transactionid`, `mode = ShareLock`, `granted = false`. The holder has the same
transaction id as `transactionid`, `mode = ExclusiveLock`, `granted = true`. Row updates also take
`RowExclusiveLock` on the table and its indexes. Long-held transactions block everyone else on the
same row; keep writes short and use `lock_timeout` or `statement_timeout` on jobs that can wait.

## Limits

- The indexes are for the current predicates. A new filter, sort, or status column needs a new
  measurement and possibly a different index.
- Each index adds write work on slot create, book, and cancel. Do not add indexes that no query
  shape uses.
- The migration creates indexes inside the startup migration transaction. `CREATE INDEX
  CONCURRENTLY` cannot run inside a transaction; for a large live table use a separate migration
  path with concurrent index builds later.
- Statistics are sampled. After a bulk load run `ANALYZE`; after major data changes watch
  `pg_stat_statements` again.
- This is still one Postgres instance. Cache behaviour is in `slot-cache.md`; partitioning is
  in `data-retention.md`.
