# Data retention and audit trail

Use this when checking who accessed patient data, changing a retention window, or
investigating a retention purge. The policy below is the default live-path behaviour.

## What the audit log records

`AuditLogs` is an append-only table. A database trigger rejects every `UPDATE` and `DELETE`, so
a row stands as written until the database is restored from backup.

| Action | When it is written | Resource | Links to patient |
| --- | --- | --- | --- |
| `booking.created` | `POST /v1/bookings` commits | `Booking` | `PatientId` |
| `booking.viewed` | `GET /v1/bookings/{id}` returns a booking | `Booking` | `PatientId` |
| `booking.cancelled` | `DELETE /v1/bookings/{id}` commits | `Booking` | `PatientId` |
| `waitlist.joined` | `POST /v1/waitlist` commits | `WaitlistEntry` | `PatientId` |
| `retention.purged` | every retention run commits | `Retention` | none |

Each row carries `ActorId` (the token `sub`), `ActorRole` (`patient`, `staff`, or `system`),
`OccurredAtUtc`, `CorrelationId`, and optional `Details` JSON. `Details` holds identifiers,
counts, and cutoffs only: never a patient name, email, password, token, or clinical text.

Write audit rows are added to the same `DbContext` and transaction as the change. A rolled-back
booking or cancellation leaves no audit row. A booking view uses the writer connection only for
its audit row because `clinic_reader` cannot write.

## What retention removes

Defaults live in `src/ClinicApi/appsettings.json` under `Retention` and can be overridden by
environment variables with `__` separators, for example `Retention__BookingDays`.

| Setting | Default | Removes |
| --- | --- | --- |
| `Retention:WaitlistDays` | `30` | waitlist entries created more than 30 days ago |
| `Retention:BookingDays` | `365` | bookings whose slot started more than 365 days ago |
| `Retention:OutboxDays` | `7` | processed outbox messages older than 7 days; pending rows stay |
| `Retention:IntervalHours` | `24` | how often the background worker runs |
| `Retention:Enabled` | `true` | turns the worker off; manual `RetentionPurge` calls still work |

The purge runs as one transaction: take the retention advisory lock, delete eligible rows, insert
one `retention.purged` audit row with the counts and cutoffs, commit. If the audit insert fails,
the deletes roll back. Each run writes an audit row even when it removes zero rows, so an absent
row means the job did not run. Dead-letter outbox rows and `AuditLogs` rows are not purged.

Patient names and emails are not written to application logs; the waitlist notification log line
uses `PatientId`. Notification delivery still needs the email and name in the outbox payload
until dispatch, which is why processed outbox messages have a shorter retention window.

## Check the audit log

As the database owner:

```sql
SELECT "OccurredAtUtc", "ActorRole", "Action", "ResourceType", "ResourceId", "PatientId"
FROM "AuditLogs"
WHERE "PatientId" = '<patient-uuid>'
ORDER BY "OccurredAtUtc";

SELECT "OccurredAtUtc", "Details"
FROM "AuditLogs"
WHERE "Action" = 'retention.purged'
ORDER BY "OccurredAtUtc" DESC
LIMIT 10;
```

Try an update to confirm append-only behaviour; it must fail:

```sql
UPDATE "AuditLogs" SET "Action" = 'tampered' WHERE "Action" = 'retention.purged';
```

Expected error: `ERROR: AuditLogs is append-only`.

## Limits

- The trigger stops ordinary SQL updates and deletes, including from the owner. A database
  superuser can still drop the trigger or restore an older backup; ship audit rows to external
  append-only storage before claiming tamper evidence.
- There is no legal hold, per-patient erase, or export endpoint yet. Export lands in `m13l4`;
  booking partitioning and archive detach land in `m11l4`.
- Render free sleeps when idle. The worker runs when the service is awake and its first pass is
  at startup, not on a wall-clock schedule the platform guarantees.
- If several API replicas run at once, the advisory lock serialises purges, but each replica still
  writes a `retention.purged` row for its pass. Counts are exact per transaction, not per day.
