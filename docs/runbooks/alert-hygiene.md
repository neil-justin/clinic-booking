# Alert hygiene audit

Use this when adding, changing, muting, or deleting an alert, changing an SLO or runbook
heading, or doing the quarterly alert review. Run the commands; the passing output is the
audit record.

## Run the audit

```bash
python3 observability/audit_alerts.py
python3 observability/provision.py --dry-run
python3 observability/provision.py --dry-run --prune-stale
python3 -m unittest discover -s tests/python -v
```

`provision.py --dry-run` runs the same audit before it prints the apply plan, so a dead runbook
link or silent missing-data rule fails before anything reaches Grafana. CI runs the audit,
dry-run, and Python tests in the `lint` job. `audit_alerts.py` formats the rules; it reads
`observability/alerts.json`, `observability/selfhosted/alerts.yml`, `observability/slo.yaml`,
and `observability/synthetic-check.json`.

## What the audit enforces

- Every Grafana rule has a unique lowercase hyphenated `uid`, a unique title, a summary, a
  `severity` of `critical`, `warning`, or `info`, and `labels.service` equal to the SLO service.
- A rule may label `slo` only with an objective defined in `slo.yaml`; every objective has at
  least one rule. Use `sli` for an indicator without an SLO target, such as the external uptime
  probe.
- Every `runbook_url` is an `https://github.com/neil-justin/clinicq/blob/main/docs/runbooks/`
  link to a checked-in file, with a `#anchor` that matches a heading in that file.
- `for` is a positive duration, `execErrState` and `noDataState` use valid Grafana values,
  `isPaused` is `false`, and an uptime probe or outbox alert uses `noDataState: Alerting`
  because missing metric data is itself a failure.
- Each rule has an expression query, a threshold condition, a `condition` that names a
  `refId`, and no duplicate expression-plus-threshold across rules.
- Each rule's service has a notification policy route whose receiver is the declared contact
  point, and the contact point has an address.
- The synthetic check is enabled, targets `https://.../health/ready`, has a timeout no longer
  than its frequency, lives in the alert folder, carries the service label, and its `job` is
  queried by at least one alert rule.
- The selfhosted Prometheus rules pass the same severity, summary, positive `for`, service
  selector, label, and runbook-link checks.

## Apply to Grafana Cloud

The `.github/workflows/observability.yml` workflow runs
`python3 observability/provision.py --prune-stale` from `main` when one of the applied files
changes (`alerts.json`, `dashboard.json`, `slo.yaml`, `synthetic-check.json`, `provision.py`,
or `audit_alerts.py`), and manually through `workflow_dispatch`. It does not trigger on
`observability/selfhosted/**` or on the rest of `docs/runbooks/`.

The job uses the GitHub environment `observability`. Configure:

- environment secret `GRAFANA_TOKEN`: a dedicated Grafana service account token for this job
- environment variables `GRAFANA_URL` and `ALERT_EMAIL`
- optional environment variable `SYNTHETICS_API_URL` and secret `SYNTHETICS_TOKEN`; leave both
  unset to skip the synthetic check

Require a reviewer on the `observability` environment for the first few runs. Remove the
approval after the workflow stays green. Rollback is a revert of the config commit on `main`;
the next run applies the previous dashboard and rules again. The prune step deletes alert rules
whose uid is absent from `alerts.json`, only inside the managed `clinic-booking` folder, so
rules in other folders are not touched. Manual edits in the Grafana UI are overwritten by the
next run.

To apply from a terminal instead, export the same variables and run
`python3 observability/provision.py --prune-stale`.

## Audit record

| Date (UTC) | Reviewer | Result | Findings and changes | Next review |
| --- | --- | --- | --- | --- |
| 2026-12-25 | Command Code (owner review pending) | pass | Fixed stale `clinic-booking` runbook URLs and added deep anchors in Grafana and selfhosted rules; added the missing outbox-lag runbook section and anchor; changed `noDataState` to `Alerting` on the external uptime and outbox-lag alerts; relabelled the probe from `slo: uptime` to `sli: uptime` because `slo.yaml` has no uptime objective. The audit failed on that last label before the fix and passed afterwards | 2027-03-25 |

No duplicate alert uid, title, or expression-plus-threshold pair was present. All five alert
rules had a matching route to the email contact point, and all SLO objectives had an alert.

## Limits

- The audit checks the files in this repo; it cannot confirm what Grafana Cloud currently has
  provisioned until `provision.py` runs with credentials. The apply workflow's log records what
  it updated and which stale rules it deleted.
- Pruning is limited to alert rules in the `clinic-booking` folder. Contact points, policies,
  dashboards, and rules in other folders are updated by name or uid but not deleted.
- Manual changes made in the Grafana UI stay until the next apply, which overwrites the
  dashboard and every rule it manages.
- `noDataState: OK` remains intentional on the request-rate availability and latency rules:
  no requests means no error ratio to burn. The external probe and outbox gauge always emit
  while the service and exporter are alive, so missing data means broken observability.
- The local Prometheus rule fires without a custom no-data state because Prometheus has no
  equivalent alert state for an absent series; the Grafana Cloud rules are the live paging
  path.
