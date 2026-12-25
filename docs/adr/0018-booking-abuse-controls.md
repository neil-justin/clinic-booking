# 18. Booking flood and slot-sniping controls

- Status: accepted
- Date: 2026-12-25

## Context

A request rate limit caps total traffic but does not stop an authenticated patient from
hoarding every open slot, firing repeated booking or reschedule attempts to win a scarce
slot, or cancelling and rebooking to churn the schedule. When a patient cancels, the slot is
offered to the waitlist through the background outbox, which leaves a window where a
non-waitlisted sniper can claim it first.

These rules must agree across replicas and survive a restart. Redis is an optional cache and
may be absent or flushed; process memory is per replica and resets on deploy.

## Decision

- Record booking attempts and patient cancellations in `BookingEvents` in Postgres, indexed
  by `(PatientId, Kind, OccurredAtUtc)` for window checks and `(OccurredAtUtc)` for
  retention. Each is a sliding window checked while holding a transaction-scoped advisory
  lock keyed by patient id, so concurrent requests share one window. Rejected requests
  return `429` with `Retry-After` and a problem code (`booking_rate_limited` or
  `cancellation_rate_limited`).
- Cap each patient at a configured number of future bookings in `Bookings`. The count uses
  the existing `IX_Bookings_PatientId` index and is checked inside the create and reschedule
  transactions while holding the same patient lock. On reschedule the moving booking is
  excluded, and the cap applies when the target slot is in the future. Exceeding it returns
  `409 booking_limit_reached`. Patient reschedules count as booking attempts; staff
  reschedules and cancellations do not count in either patient window.
- On cancellation or when a reschedule frees the old slot, set `Slots.ReleasedAtUtc`. During
  `BookingAbuse:ReleasedSlotHoldSeconds` only a patient with a waitlist row for that doctor
  that was created before `ReleasedAtUtc` may claim the slot, on create or reschedule;
  others get `409 slot_on_hold` with `Retry-After`. Claiming the slot clears
  `ReleasedAtUtc`. The hold is checked inside the serializable transaction after re-reading
  the slot row.
- Delete `BookingEvents` older than `Retention:BookingEventDays` in the retention purge and
  include the count and cutoff in its audit row.

Defaults are 5 booking attempts per 60 seconds, 5 active bookings, 3 cancellations per 300
seconds, a 60 second released-slot hold, and 7 day event retention.

## Alternatives considered

- **In-process counters.** Simple, but each replica has its own window and a deploy resets
  them, so the limit is weak under the multi-replica setup.
- **Redis counters.** Fast and shared, but Redis is optional and a flush or outage would silently
  drop abuse state. Domain writes are rare enough for Postgres.
- **Only cap active bookings.** Stops hoarding but not repeated failed sniping attempts or
  cancel-and-rebook churn.
- **No hold on reschedule.** Leaves an obvious bypass: book any slot, then reschedule into a
  freshly released one.
- **Hold forever or require staff approval.** Blocks legitimate patients once the waitlist is
  notified and adds an operator step. A short hold gives the waitlist time to act.

## Consequences

- Positive: abuse state is shared by every replica and durable; booking and cancellation
  windows count failed attempts; released slots go to waitlisted patients first; denials tell
  clients when to retry.
- Negative: each booking or cancellation write adds a `BookingEvents` insert and a second
  short transaction; the hold also blocks the patient who released the slot unless they are
  waitlisted; attempts are recorded even when the later booking transaction rolls back.
- Unresolved items: controls are per patient account, so many accounts can still coordinate;
  a waitlist row created before a release permanently exempts that patient from all later
  holds until retention removes it; denials have no metrics or alerts yet.

## Use of AI

- Tools/models: OpenCode / DeepSeek V4.1 Flash 1214.
- What AI influenced: drafting the abuse guard, schema migration, endpoint guards and status
  codes, integration tests, runbook, and this record.
- Human verification: formatting, warnings-as-error build, unit and integration tests were run
  locally; repository owner review is still required before merge.

## When to revisit

- Many-account coordination or resale abuse appears, requiring identity or device controls.
- Waitlist exemption or hold length needs tuning or a real reservation with expiry.
- Denial rates need metrics, dashboards, or alerts.
- Booking write volume makes the extra event transaction visible.
