# Clinicq API alerts runbook

Use this when a Grafana alert fires or a smoke check fails. Start with
[operations.md](operations.md) for the first-response flow and the runbook index, and
[alert-hygiene.md](alert-hygiene.md) when changing or auditing these rules.

Alert rules deep-link to the sections below. Keep the heading text stable when renaming one,
because the GitHub anchors in `observability/alerts.json` are checked by
`observability/audit_alerts.py`.

## Clinicq API availability fast burn

Means more than 5% of `/v1` requests returned `5xx` over 5 minutes (burn rate above 10
against the 99.5% 13-day SLO).

1. Open the **Clinicq API** dashboard and check which route and service failed.
2. In Grafana Explore, query logs for `{service_name="clinic-booking-api"} | StatusCode=~"5.."` and open one trace by its `TraceId`.
3. Check Render deploy events and logs, then Neon status.
4. If the failure started with the latest deploy, roll back with the previous image tag (`rollback.yml`).
5. Record when the error ratio returns below the threshold and note whether the error budget was spent.

## Clinicq API availability slow burn

Means more than 1% of `/v1` requests returned `5xx` over 1 hour (burn rate above 2).

Check whether it is the same failing route over time; inspect logs and traces for the top
error before rolling back. Spend error budget deliberately: freeze risky feature deploys
until the rolling ratio recovers.

## Clinicq API slot search latency burn

Means more than 10% of successful `/v1/slots` requests took longer than 500 ms over 15
minutes.

1. Check the **Slot search p95 latency** panel and whether traffic came after a cold start.
2. Open a slow trace in Tempo and compare the HTTP span with the `postgresql` child spans.
3. Check Render CPU/memory and Neon compute status. If the query is the problem, inspect the query plan before adding an index.
4. If a deploy caused the regression, roll back; otherwise follow the error-budget policy and prioritise the latency fix.

## Clinicq API external uptime failure

Means the external Singapore probe cannot get a valid TLS `200` from
`https://clinic-booking-api-q5yu.onrender.com/health/ready` (success rate below 90% over 10 minutes).

1. Open Render and check whether the service is sleeping, suspended or failed to deploy.
2. Curl `/health/ready` from your machine; inspect `dependencies`, `breaker`, and `pools` before
   checking `/health/live` to separate a dead process from an unavailable dependency.
3. Check Render logs for the latest deploy and confirm the service is listening on `PORT`.
4. If a deploy broke it, roll back; if the free service slept, confirm whether the check
   frequency is keeping it awake as intended.

## Clinicq API waitlist outbox lag

Means the oldest pending waitlist outbox row has waited more than 60 seconds, so a released
slot's notification is stuck behind a slow sender, a paused worker, or a poison message.

1. Check the `clinic.outbox.lag` panel and confirm the outbox worker is enabled
   (`Outbox:Enabled` is not `false`; `Outbox:PollSeconds` defaults to 2).
2. In Grafana Explore, search the API logs for `Waitlist outbox dispatch failed.` and open
   one trace by its `TraceId`; compare the `waitlist.notify` span with the notification
   sender.
3. Against Neon, inspect pending and dead-letter rows:

   ```sql
   SELECT "Id", "Attempts", "CreatedAtUtc", "LockedUntilUtc"
   FROM "OutboxMessages"
   WHERE "ProcessedAtUtc" IS NULL
   ORDER BY "CreatedAtUtc"
   LIMIT 20;

   SELECT "Id", "Attempts", "FailedAtUtc", "LastError"
   FROM "OutboxDeadLetters"
   ORDER BY "FailedAtUtc" DESC
   LIMIT 20;
   ```

4. Replay a poisoned row by id with a staff token:
   `POST /v1/outbox/dead-letters/{id}/replay` returns `204` and re-queues it with a fresh
   attempt count. If rows are pending behind a paused worker or a replica lease, restart the
   service or wait for `Outbox:LeaseSeconds` (default 30) to expire.
5. Record the lag, pending count, dead-letter count, and whether any message was lost. Do not
   copy payloads or error text that contain patient contact details into the incident record.

## Security or AI incident

If a credential leaks, AI tool misuse, suspicious agent command, unapproved
integration, or unexpected production change is suspected:

1. Stop the AI tool/agent and any affected integration.
2. Preserve logs and evidence; do not delete sessions or audit records.
3. Rotate exposed credentials (GitHub, Neon, Render, Groq, Grafana, AWS, OpenCode).
4. Follow `docs/checklists/incident.md` for notification, investigation, recovery,
   and recording.

See also `docs/ai-guardrails.md`.

## Error budget policy

- When the 13-day error budget is exhausted, stop risky feature deploys and allow reliability fixes or rollbacks only.
- Document any exception in the incident or change record; revisit the target only after a measured baseline.
- The external synthetic check (`clinic-booking-api-uptime`) catches Render sleep, DNS, TLS and network failures that do not reach the in-app HTTP metric.
