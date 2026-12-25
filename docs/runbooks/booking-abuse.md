# Booking flood and slot-sniping controls

Use this when changing per-patient booking limits, a client gets `429 booking_rate_limited`
or `429 cancellation_rate_limited`, or a released slot is refused with `409 slot_on_hold`.

## What is limited

| Control | Key | Default | Rejection |
| --- | --- | --- | --- |
| Booking attempts | patient | 5 per 60 s | `429 booking_rate_limited` |
| Active bookings | patient | 5 future bookings | `409 booking_limit_reached` |
| Cancellations | patient | 3 per 300 s | `429 cancellation_rate_limited` |
| Released-slot hold | slot | 60 s | `409 slot_on_hold` |

- A booking attempt is counted before the slot is claimed, so repeated attempts on an
  unavailable slot still use the window. Patient reschedules use the same window. An
  idempotent replay of an already completed booking returns its stored response before the
  window is checked.
- Cancellations by a patient use the cancellation window. Staff cancellations and staff
  reschedules are not counted in either patient window.
- Active bookings are rows in `Bookings` for that patient whose `SlotStartsAtUtc` is in the
  future at the injected clinic clock. The cap is checked when a booking is created and when
  a patient reschedules into a future slot, excluding the booking being moved. Moving a
  future booking to another future slot at the cap is allowed; moving a past booking into
  the future at the cap returns `409 booking_limit_reached`.
- Cancelling a booking or moving away from a slot sets `Slots.ReleasedAtUtc`. During the hold
  only a patient with a `Waitlist` row for that slot's doctor created before
  `Slots.ReleasedAtUtc` may claim the slot, on create or reschedule. Claiming clears
  `ReleasedAtUtc`. After the hold expires any patient may claim it. The hold applies even
  when nobody is on the waitlist, so it doubles as a cooldown for the patient who released
  the slot.
- `429` responses and `409 slot_on_hold` carry `Retry-After` in seconds.

## Settings

| Setting | Default | Meaning |
| --- | --- | --- |
| `BookingAbuse:MaxBookingAttempts` | `5` | booking attempts allowed per patient per window |
| `BookingAbuse:BookingWindowSeconds` | `60` | booking-attempt window length |
| `BookingAbuse:MaxActiveBookings` | `5` | future bookings allowed per patient |
| `BookingAbuse:MaxCancellations` | `3` | patient cancellations allowed per window |
| `BookingAbuse:CancellationWindowSeconds` | `300` | cancellation window length |
| `BookingAbuse:ReleasedSlotHoldSeconds` | `60` | how long a released slot is held for waitlisted patients; `0` turns the hold off |
| `Retention:BookingEventDays` | `7` | booking-abuse event rows older than this are removed by retention |

## How it works

- `BookingAbuseGuard` stores attempt and cancellation rows in `BookingEvents`, indexed by
  `(PatientId, Kind, OccurredAtUtc)` for window checks and `(OccurredAtUtc)` for retention.
  Both windows are sliding: a request counts events newer than `now - window`, and
  `Retry-After` points at the oldest event leaving the window.
- Recording an event, creating a booking, and patient reschedules take a transaction-scoped
  Postgres advisory lock keyed by patient id, so concurrent requests through different
  replicas see one window and one active-booking count. Limits survive restarts and do not
  depend on Redis.
- The active-booking count uses the existing `IX_Bookings_PatientId` index and filters on
  future `SlotStartsAtUtc`. The released-slot check runs inside the serializable create and
  reschedule transaction after re-reading the slot row, so a concurrent release cannot be
  missed.
- `RetentionPurge` deletes `BookingEvents` older than `Retention:BookingEventDays` and records
  the `bookingEvents` count and `bookingEventCutoff` in the `retention.purged` audit details.

## Checks

```bash
dotnet test tests/ClinicApi.IntegrationTests --nologo --filter "FullyQualifiedName~BookingAbuseTests"
dotnet test tests/ClinicApi.IntegrationTests --nologo --filter "FullyQualifiedName~BookingConcurrencyTests"
dotnet test tests/ClinicApi.IntegrationTests --nologo --filter "FullyQualifiedName~WaitlistApiTests"
```

## Limits

- The controls are per patient account. Many accounts can still coordinate to hoard slots;
  rate limiting per account and identity checks are separate controls.
- A waitlist row for the doctor created before the release is enough to pass the hold.
  Waitlist rows are not removed when a patient books, so a patient who joined once keeps
  that exemption for later releases until retention removes the row; joining after a release
  does not pass the hold.
- The hold also blocks the patient who released the slot unless they were already waitlisted
  before the release.
- Attempts count even when the slot does not exist or the patient is at the active cap, and an
  event row is committed even if the later booking transaction rolls back.
- Booking attempts and cancellations are checked in the database, so each booking write adds
  an event insert plus the booking transaction work. This path is not intended for every
  API request; general request rate limiting is a separate layer.
- No metrics, logs, or alerts are emitted for denials yet. Inspect `BookingEvents`, response
  codes, and the request traces when investigating abuse.
