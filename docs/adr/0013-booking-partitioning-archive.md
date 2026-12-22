# 13. Monthly booking partitions and online archive

- Status: accepted
- Date: 2026-12-22

## Context

`Bookings` grows without bound on the free path. The retention purge deletes old rows in one
transaction, which takes locks proportional to the deleted set and gives the operator no
progress signal. A single table also makes every old row compete with current appointments for
the same indexes and vacuum work.

Postgres partitioned tables require primary keys and unique indexes to include the partition
key. Bookings are retained by appointment date, and two bookings for the same slot must share a
partition so the unique slot rule remains enforceable per partition.

## Decision

Partition `Bookings` by range on `SlotStartsAtUtc` in monthly child tables named
`Bookings_YYYY_MM`. Use composite primary key `(Id, SlotStartsAtUtc)` and unique index
`IX_Bookings_SlotId` on `(SlotId, SlotStartsAtUtc)`. Backfill `SlotStartsAtUtc` from `Slots`
during migration, update it on reschedule, and pre-create the current month plus twelve months
ahead at startup. Keep active reads and writes on the partitioned parent.

The retention purge stops deleting booking rows. It removes stale waitlist and processed outbox
rows as before, and queues one `BookingArchiveJobs` row per closed monthly partition older than
`Retention:BookingDays`. A background `BookingArchiveWorker` detaches the partition from
`Bookings`, then copies rows to `BookingsArchive` in batches of `Archive:BatchSize`, updating
`MovedRows` in the job row. When the detached table is empty it is dropped and the job becomes
`completed`; failures are recorded as `failed` with the error text.

Staff can start a pass with `POST /v1/bookings/archive` and read job progress with
`GET /v1/bookings/archive/jobs/{id}`. Both return `202`/`200` JSON with status, total rows,
moved rows, and timestamps. Patients cannot reach either endpoint.

## Alternatives considered

- **Keep deleting old bookings in one transaction.** Simple, but long locks grow with the
  deleted set, and there is no progress or recovery record.
- **Partition by `CreatedAtUtc`.** Natural for insert time, but the retention rule is based on
  appointment date; a future appointment created long ago could be detached early.
- **A unique index on `SlotId` alone.** Impossible on a partitioned table unless `SlotId` is the
  partition key. Making the unique index include `SlotStartsAtUtc` is safe because a slot has
  one start time, so duplicate bookings for that slot land in the same partition.
- **Move archives to object storage.** Keeps Postgres smaller, but adds an account, credentials,
  and an unqueryable copy before volume requires it. `BookingsArchive` in the same database is
  enough for this scale.

## Consequences

- Positive: old months are detached without deleting rows, archive moves happen in bounded
  batches while the API stays online, progress is durable, and queries filtering on
  `SlotStartsAtUtc` can prune partitions.
- Negative: lookups by `Id` alone scan every active partition; `BookingsArchive` still lives in
  the same Postgres database and still consumes storage; an archive job can pause between
  batches and resume from its job row, but it has no automatic retry after `failed`.
- Unresolved items: archived rows have no separate retention window; job scheduling relies on
  the API process being awake; partition creation beyond the pre-created twelve-month window is
  not automatic per request.

## Use of AI

- Tools/models: OpenCode with DeepSeek V4.1 Flash 1214.
- What AI influenced: drafting the partition migration, archive service and worker, progress
  endpoints, retention purge integration, tests, runbook, and this record.
- Human verification: format, warnings-as-error build, unit and integration tests were run
  locally; repository owner review is still required before merge.

## When to revisit

- Booking volume makes archive-in-Postgres storage or batch time visible.
- Queries need reliable pruning by booking id or patient without scanning all partitions.
- The archive needs a separate retention, hold, or external storage policy.
