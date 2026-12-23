# 14. Clinic time zone and DST-safe availability

- Status: accepted
- Date: 2026-12-23

## Context

The clinic schedules appointments on a local calendar day, while the database stores UTC
instants. The API previously treated the `date` query as a UTC day and called `DateTime.UtcNow`
directly in endpoints and audit code. That makes the date wrong for a clinic outside UTC, makes
DST days the wrong length, and prevents tests from controlling the current time. The clinic can
operate in a zone with daylight saving transitions, and a day may be 23 or 25 hours long.

## Decision

Represent clinic time with a `ClinicTime` service built from the injected `TimeProvider` and the
IANA time zone in `Clinic:TimeZone` (default `Asia/Manila`, UTC+8 with no DST; invalid names fail startup). Persist instants
in UTC and treat API dates as clinic-local dates. The runtime image uses the `chiseled-extra`
variant because the base chiseled image omits the zoneinfo database. `ClinicTime.DayRangeUtc` maps a local date to
the half-open UTC interval from the first instant of that date to the first instant of the next
date, handling skipped and repeated local midnights. Slot search uses this range for both the
database query and the in-memory rule; the assistant uses the same rule. Current time comes from
`ClinicTime.UtcNow` or the injected `TimeProvider`, including cutoffs, audit rows, cache freshness,
and archive requests. Cache keys include the time zone ID.

## Alternatives considered

- **Keep UTC dates.** Simple, but a clinic-local day shifts when the clinic is not in UTC, and
  the API cannot express the calendar day a patient means.
- **Use the server's local time zone.** The deployment host controls it and different
  environments can disagree; it is not a clinic setting.
- **Store a fixed UTC offset.** Works until the next DST transition, then schedules are off by
  an hour for half the year.
- **Store local wall-clock times.** Repeated fall-back times are ambiguous and skipped spring
  times do not exist; UTC instants avoid both.
- **Use a separate per-clinic time zone store.** Useful for multi-clinic tenancy, but this system
  serves one clinic; a configuration value is enough until that changes.

## Consequences

- Positive: local-date queries stay correct across DST, tests can fix the clock, and all
  timestamps remain unambiguous UTC instants.
- Negative: `date` semantics change from UTC to the configured clinic zone; the deployment must
  set `Clinic:TimeZone` for its location; a zone change requires client coordination and cache
  keys are zone-scoped.
- Unresolved items: per-location zones, client-supplied time zones, and historical zone-rule
  changes are not modeled. Booking archive partitions remain UTC months.

## Use of AI

- Tools/models: OpenCode with DeepSeek V4.1 Flash 1214.
- What AI influenced: drafting `ClinicTime`, slot-search/query and endpoint clock injection,
  DST tests, runbook, and this record.
- Human verification: format, warnings-as-error build, 75 unit tests, and 6 targeted
  `SameDayCutoffTests` pass; the full local integration run had transient 504 timeouts under
  parallel container load, and failed cases passed when rerun; repository owner review is still
  required before merge.

## When to revisit

- More than one clinic or location needs its own calendar day.
- Clients need to send a user time zone or a clinic changes time zones.
- A DST rule change or timezone database update affects existing appointments.
