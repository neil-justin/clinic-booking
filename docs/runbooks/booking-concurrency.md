# Booking concurrency and optimistic updates

Use this when booking or rescheduling conflicts appear, a client gets `409`, `412`, or `428`, or
the retry counter/logs need checking.

## Invariants

- A slot has at most one booking: `Bookings.SlotId` is unique and slot claiming uses one
  conditional update inside a transaction.
- A client update must name the version it read: `GET /v1/bookings/{id}` returns an `ETag`, and
  `PATCH /v1/bookings/{id}` requires `If-Match` with that value.
- A booking update increments `Bookings.Version` in the same statement that moves the slot.

## Status codes

| Status | Code | Meaning |
| --- | --- | --- |
| `409` | `slot_unavailable` | another request claimed the slot first; retry with a different slot |
| `412` | `version_mismatch` | the booking changed after the client fetched its ETag; fetch and retry |
| `428` | `precondition_required` | `PATCH` omitted `If-Match` |
| `400` | `invalid_if_match` | `If-Match` is not a strong booking ETag such as `"2"` |
| `409` | `idempotency_conflict` | the idempotency key was reused for a different booking body |

`GET /v1/bookings/{id}`, `POST /v1/bookings`, and `PATCH /v1/bookings/{id}` return the current
ETag. `PATCH` also increments the slot-search cache version and returns `X-Slot-Version`.

## Transactions and isolation

Create booking and reschedule use `IsolationLevel.Serializable`. Postgres may reject a competing
transaction with SQLSTATE `40001` (`serialization_failure`); a deadlock uses `40P01`. `TransactionRetry`
retries those two codes up to `TransactionRetry.DefaultMaxAttempts` times, clears the EF
change tracker between attempts, and lets all other errors surface. The conditional slot update
and unique index remain the primary double-booking guard; isolation handles cross-row anomalies.

Reschedule order inside one transaction: claim the new slot conditionally, update the booking
where `Version = expected` and increment it, free the old slot, write the audit row, commit. Any
failure rolls back every step, so the old slot stays booked and the new slot stays free.

## Limits

- Retry is bounded and in-process; it is not a distributed lock. A client that still gets
  `409` or `412` must re-read and choose again.
- `If-Match` uses a simple strong ETag (`"<version>"`), not a weak comparison and not multiple
  tags. Proxies may weaken ETags; send the exact current value returned by the API.
- Cancellation does not require `If-Match`; it is already guarded by ownership and a transaction.
- Serializable isolation can abort more under heavy contention; that is why the retry exists.
  Watch Postgres logs for `40001`/`40P01` if retry pressure grows.
- Slot search cache versioning is separate from `Bookings.Version`; both increment on booking
  changes for different consumers.
