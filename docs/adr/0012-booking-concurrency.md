# 12. Booking concurrency: conditional writes and row versions

- Status: accepted
- Date: 2026-12-22

## Context

Two patients can try to book the same slot at the same time. `Bookings.SlotId` already has a
unique index and `POST /v1/bookings` claims a slot with a transaction, but the race needed an
explicit concurrent test. There was also no way for a client to safely reschedule a booking:
two staff sessions or a stale patient page could overwrite each other's slot change.

The API has one Postgres primary and no distributed lock. Conflict responses are part of the
public contract, so they need stable codes and clear statuses.

## Decision

Keep the database as the arbiter. Booking creation stays a transaction that conditionally updates
`Slots.IsBooked` and relies on the unique `Bookings.SlotId` index as a backstop; losers get
`409 slot_unavailable`. Add `Bookings.Version` as a row version, expose it as a strong ETag on
booking reads and writes, and add `PATCH /v1/bookings/{id}` with a required `If-Match` header.
A stale version returns `412 version_mismatch`; a missing header returns `428
precondition_required`. Reschedule claims the new slot, updates the booking only where the
version matches and increments it, frees the old slot, and writes an audit row in one
transaction.

Run booking creation and reschedule at `IsolationLevel.Serializable` and retry SQLSTATE `40001`
(serialization failure) and `40P01` (deadlock) up to three attempts through
`TransactionRetry.RunAsync`, clearing the EF change tracker between attempts. All other errors
surface immediately.

## Alternatives considered

- **Pessimistic `SELECT ... FOR UPDATE` only.** Clear locking, but holds row locks across the
  whole request and still needs a client-level stale-write rule.
- **Last-write-wins updates.** Simple, but silently loses one of two legitimate reschedules.
  Row version plus `If-Match` makes the conflict explicit.
- **Distributed lock in Redis.** Adds another failure domain and lock expiry before multiple
  API replicas need coordination. Postgres row locks and serializable retries are enough here.
- **Retry every failed update.** Retrying `409`/`412` hides the need for a client decision and
  can repeat non-idempotent work. Retry only serialization and deadlock failures.

## Consequences

- Positive: concurrent double booking is proved to yield one `201` and one `409`; stale
  reschedules cannot overwrite newer state; clients can branch on `409`, `412`, and `428`.
- Negative: serializable transactions can abort under contention and incur retry work;
  clients must store and send ETags for updates; `Books` gains a version column and migration.
- Unresolved items: no ETag requirement on cancellation; retry policy is fixed in code rather
  than configuration; retry attempts are not exposed as a metric yet.

## Use of AI

- Tools/models: OpenCode with DeepSeek V4.1 Flash 1214.
- What AI influenced: drafting the version migration, reschedule endpoint, retry helper, tests,
  runbook, and this record.
- Human verification: format, warning-as-error build, unit and integration tests were run
  locally; repository owner review is still required before merge.

## When to revisit

- Booking contention makes serializable aborts or retries operationally visible.
- Multiple API replicas need coordinated booking locks or an explicit conflict metric.
- Cancellation or bulk operations need the same optimistic concurrency rule.
