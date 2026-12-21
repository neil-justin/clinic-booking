# 9. Append-only audit log and retention purge

- Status: accepted
- Date: 2026-12-21

## Context

The API stores patient bookings, waitlist entries, and notification payloads, but nothing records
who read or changed a booking. Old waitlist entries and past bookings stay forever, and processed
outbox messages keep patient names and emails longer than delivery needs. Logs are not an audit
trail: they have short retention, are not transactional with writes, and must not carry personal
data.

The free path runs one API instance on Render with Neon Postgres. A compliance platform is out of
scope for this single service, but the guarantees need to be visible in the schema and tests.

## Decision

Add an `AuditLogs` table with identifiers and action metadata only. Patient-data writes and
booking views add an audit row to the same `DbContext` and transaction as the operation, so a
rolled-back change leaves no row and a committed change cannot lack one. A Postgres trigger
rejects every `UPDATE` and `DELETE` on `AuditLogs`.

Run a background retention purge once at startup and then on an interval. It deletes waitlist
entries older than 30 days, bookings whose slot started more than 365 days ago, and processed
outbox messages older than 7 days. The deletes and one `retention.purged` audit row commit in one
transaction, under an advisory lock. Windows are configuration values.

Keep patient names and emails out of application logs; the waitlist log line uses the patient id.
The outbox payload still carries delivery fields until dispatch, covered by the outbox window.

## Alternatives considered

- **Use application logs as the audit trail.** Cheap, but logs are not queryable by patient,
  expire quickly, are not transactional with writes, and are the wrong place for identifiers
  tied to health data.
- **Database triggers on patient tables.** Capture every change regardless of application path,
  but attribution (actor, role, correlation id) has to be passed through session settings, and
  triggers are harder to test and evolve than one explicit boundary in the write handlers.
- **A managed compliance or SIEM service.** Gives external tamper evidence and retention policy
  controls, but adds an account, cost, and a credential to ship audit events. It becomes worth it
  when an audit requirement or multiple services justify it.

## Consequences

- Positive: every patient-data write and booking view has a durable, append-only row tied to
  the same transaction; retention runs are themselves auditable; old personal data is bounded.
- Negative: booking lookup now writes one row through the writer connection; audit storage grows
  without a cleanup policy of its own; the trigger is not a substitute for external tamper
  evidence.
- Unresolved items: legal hold, per-patient erase/export, audit export to external storage, and
  partitioning are deferred; see the retention runbook.

## Use of AI

- Tools/models: OpenCode with DeepSeek V4.1 Flash 1214.
- What AI influenced: drafting the audit entity and migration trigger, endpoint audit calls,
  retention purge and worker, log minimisation change, tests, runbook, and this record.
- Human verification: format, warning-as-error build, unit and integration tests were run
  locally; repository owner review is still required before merge.

## When to revisit

- An audit or regulatory requirement needs tamper-evident external storage or a formal retention
  schedule.
- Several services or replicas write patient data, or patients need erase/export workflows.
- Booking volume makes a single audit table or row-by-row purge operationally expensive.
