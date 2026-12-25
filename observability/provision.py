#!/usr/bin/env python3
"""Apply the dashboard, alert rules, contact point and optional synthetic check from this directory."""

import argparse
import json
import os
import re
import sys
import urllib.error
import urllib.request
from pathlib import Path

try:
    from . import audit_alerts
except ImportError:
    import audit_alerts

HERE = Path(__file__).resolve().parent

SELECTOR = re.compile(r"([A-Za-z_:][A-Za-z0-9_:]*)\s*\{([^}]*)\}")
MATCHER = re.compile(r'([A-Za-z_][A-Za-z0-9_]*)\s*(=~|!~|!=|=)\s*"([^"]*)"')


def load_slo() -> dict:
    """Read the small SLO YAML subset into service, window and objectives."""
    service = window = None
    objectives: list[dict] = []
    current = None
    lines = (HERE / "slo.yaml").read_text().splitlines()
    i = 0
    while i < len(lines):
        line = lines[i]
        stripped = line.strip()
        if not stripped or stripped.startswith("#"):
            i += 1
            continue
        if line.startswith("service:"):
            service = stripped.split(":", 1)[1].strip()
        elif line.startswith("window:"):
            window = stripped.split(":", 1)[1].strip()
        elif line.startswith("  - name:"):
            current = {"name": stripped.split(":", 1)[1].strip()}
            objectives.append(current)
        elif current is not None and line.startswith("    ") and ":" in stripped:
            key, value = stripped.split(":", 1)
            value = value.strip()
            if value == ">":
                block = []
                i += 1
                while i < len(lines) and (lines[i].startswith("      ") or not lines[i].strip()):
                    block.append(lines[i].strip())
                    i += 1
                current[key] = " ".join(part for part in block if part)
                continue
            current[key] = float(value) if key == "target" else value.strip("\"'")
        elif not line.startswith("objectives:"):
            raise SystemExit(f"Unexpected line in slo.yaml: {line}")
        i += 1
    if not service or not window or not objectives:
        raise SystemExit("slo.yaml needs service, window and at least one objective.")
    return {"service": service, "window": window, "objectives": objectives}


def selectors(expr: str, service: str) -> set[tuple[str, tuple]]:
    found = set()
    for metric, body in SELECTOR.findall(expr):
        labels = {}
        for key, op, value in MATCHER.findall(body):
            if key == "service_name" and value in ("$service", "${service}", service):
                op, value = "=", service
            labels[key] = (op, value)
        found.add((metric, tuple(sorted(labels.items()))))
    return found


def bad_selector(good: tuple, total: tuple) -> tuple | None:
    good_metric, good_labels = good
    total_metric, total_labels = total
    if good_metric != total_metric:
        return None
    extra = dict(good_labels)
    for key, _ in total_labels:
        extra.pop(key, None)
    if extra == {"http_response_status_code": ("!~", "5..")}:
        status = ("http_response_status_code", ("=~", "5.."))
        return total_metric, tuple(sorted([*total_labels, status]))
    return None


def validate_slo(slo: dict, dashboard: dict, alerts: dict) -> None:
    """Fail when dashboard panels or alert rules no longer implement slo.yaml."""
    errors = []
    dashboard_exprs = [
        target.get("expr", "")
        for panel in dashboard.get("panels", [])
        for target in panel.get("targets", [])
    ]
    rules_by_slo = {}
    for rule in alerts.get("alert_rules", []):
        name = rule.get("labels", {}).get("slo")
        if name:
            rules_by_slo.setdefault(name, []).append(rule)

    for objective in slo["objectives"]:
        name = objective["name"]
        target = float(objective["target"])
        if not 0 < target < 1:
            errors.append(f"{name}: target {target} must be between 0 and 1")
        for field in ("good_query", "total_query"):
            if f"[{slo['window']}]" not in objective.get(field, ""):
                errors.append(f"{name}: {field} must use the {slo['window']} window")
        good = selectors(objective["good_query"], slo["service"])
        total = selectors(objective["total_query"], slo["service"])
        if len(good) != 1 or len(total) != 1:
            errors.append(f"{name}: good_query and total_query need one metric selector each")
            continue
        good, total = next(iter(good)), next(iter(total))
        bad = bad_selector(good, total)
        allowed = 1 - target

        if not any(
            good in selectors(expr, slo["service"])
            and total in selectors(expr, slo["service"])
            and f"[{slo['window']}]" in expr
            for expr in dashboard_exprs
        ):
            errors.append(f"{name}: no dashboard panel computes the {slo['window']} SLO")
        if name == "availability":
            has_budget_panel = False
            for expr in dashboard_exprs:
                divisor = re.search(r"/\s*([0-9.]+)\s*$", expr)
                if "1 -" in expr and divisor and abs(float(divisor.group(1)) - allowed) < 1e-9:
                    has_budget_panel = True
            if not has_budget_panel:
                errors.append(f"{name}: dashboard error-budget panel must divide by {allowed:g}")

        rules = rules_by_slo.get(name, [])
        if not rules:
            errors.append(f"{name}: no alert rule has labels.slo={name}")
        for rule in rules:
            rule_selectors = set()
            for query in rule.get("data", []):
                model = query.get("model", {})
                if "expr" in model:
                    rule_selectors |= selectors(model["expr"], slo["service"])
            if total not in rule_selectors or (good not in rule_selectors and (bad is None or bad not in rule_selectors)):
                errors.append(f"{rule['uid']}: expression does not use the {name} SLO selectors")
            thresholds = [
                float(condition["evaluator"]["params"][0])
                for query in rule.get("data", [])
                for condition in query.get("model", {}).get("conditions", [])
                if condition.get("evaluator", {}).get("type") in ("gt", "lt")
                and condition["evaluator"].get("params")
            ]
            summary = rule.get("annotations", {}).get("summary", "")
            match = re.search(r"burn rate > ([0-9.]+)", summary)
            if not thresholds or not match:
                errors.append(f"{rule['uid']}: needs a threshold and 'burn rate > N' in its summary")
                continue
            expected = float(match.group(1)) * allowed
            if abs(thresholds[0] - expected) > 1e-9:
                errors.append(
                    f"{rule['uid']}: threshold {thresholds[0]:g} does not match burn rate {match.group(1)} x budget {allowed:g}"
                )

    if errors:
        raise SystemExit("SLO check failed:\n" + "\n".join(f"- {error}" for error in errors))


def load_json(name: str, env: dict[str, str], dry_run: bool) -> dict:
    text = (HERE / name).read_text()
    def replace(match: re.Match) -> str:
        key = match.group(1)
        value = env.get(key)
        if value:
            return value
        if dry_run:
            return f"<{key}>"
        raise SystemExit(f"Set {key} before applying {name}.")
    return json.loads(re.sub(r"\$\{([A-Z0-9_]+)\}", replace, text))


class Client:
    def __init__(self, base: str, token: str):
        self.base = base.rstrip("/")
        self.token = token

    def call(self, method: str, path: str, body=None, base=None, token=None, allow_404=False):
        url = (base or self.base).rstrip("/") + path
        data = json.dumps(body).encode() if body is not None else None
        request = urllib.request.Request(
            url,
            data=data,
            method=method,
            headers={
                "Authorization": f"Bearer {token or self.token}",
                "Content-Type": "application/json",
                "Accept": "application/json",
            },
        )
        try:
            with urllib.request.urlopen(request, timeout=30) as response:
                raw = response.read()
                return json.loads(raw) if raw else None
        except urllib.error.HTTPError as error:
            if error.code == 404 and allow_404:
                return None
            detail = error.read().decode(errors="replace")
            raise SystemExit(f"{method} {url} failed: {error.code} {detail}")


def ensure_folder(client: Client, folder: dict) -> None:
    if client.call("GET", f"/api/folders/{folder['uid']}", allow_404=True) is None:
        client.call("POST", "/api/folders", {"uid": folder["uid"], "title": folder["title"]})


def apply_dashboard(client: Client, dashboard: dict, folder_uid: str) -> None:
    client.call(
        "POST",
        "/api/dashboards/db",
        {"dashboard": dashboard, "folderUid": folder_uid, "overwrite": True},
    )


def apply_contact_point(client: Client, contact_point: dict) -> None:
    existing = client.call("GET", "/api/v1/provisioning/contact-points") or []
    match = next((item for item in existing if item.get("name") == contact_point["name"]), None)
    payload = {
        "name": contact_point["name"],
        "type": contact_point["type"],
        "settings": contact_point["settings"],
        "disableResolveMessage": contact_point.get("disableResolveMessage", False),
    }
    if match:
        client.call("PUT", f"/api/v1/provisioning/contact-points/{match['uid']}", payload)
    else:
        client.call("POST", "/api/v1/provisioning/contact-points", payload)


def apply_policy(client: Client, policy: dict) -> None:
    client.call("PUT", "/api/v1/provisioning/policies", policy)


def apply_alert_rules(client: Client, rules: list[dict], folder_uid: str) -> None:
    existing = client.call("GET", "/api/v1/provisioning/alert-rules") or []
    known = {rule.get("uid") for rule in existing}
    for rule in rules:
        payload = {**rule, "folderUID": folder_uid}
        if rule["uid"] in known:
            client.call("PUT", f"/api/v1/provisioning/alert-rules/{rule['uid']}", payload)
        else:
            client.call("POST", "/api/v1/provisioning/alert-rules", payload)


def prune_stale_alert_rules(client: Client, rules: list[dict], folder_uid: str) -> list[str]:
    """Delete rules the repo no longer defines, limited to the managed folder."""
    existing = client.call("GET", "/api/v1/provisioning/alert-rules") or []
    desired = {rule["uid"] for rule in rules}
    pruned = []
    for existing_rule in existing:
        uid = existing_rule.get("uid")
        folder = existing_rule.get("folderUID") or existing_rule.get("folderUid")
        if not uid or uid in desired or folder != folder_uid:
            continue
        client.call("DELETE", f"/api/v1/provisioning/alert-rules/{uid}")
        pruned.append(uid)
    return pruned


def apply_synthetic_check(client: Client, check: dict, sm_url: str, sm_token: str) -> None:
    existing = client.call("GET", "/api/v1/check", base=sm_url, token=sm_token) or []
    match = next((item for item in existing if item.get("job") == check["job"]), None)
    if match:
        payload = {**check, "id": match["id"]}
        client.call("POST", f"/api/v1/check/{match['id']}", payload, base=sm_url, token=sm_token)
    else:
        client.call("POST", "/api/v1/check", check, base=sm_url, token=sm_token)


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--dry-run", action="store_true", help="validate files and print the plan")
    parser.add_argument(
        "--prune-stale",
        action="store_true",
        help="delete alert rules in the managed Grafana folder that are absent from alerts.json",
    )
    args = parser.parse_args()

    env = dict(os.environ)
    slo = load_slo()
    dashboard = load_json("dashboard.json", env, args.dry_run)
    alerts = load_json("alerts.json", env, args.dry_run)
    check = load_json("synthetic-check.json", env, args.dry_run)
    validate_slo(slo, dashboard, alerts)
    hygiene_errors = audit_alerts.audit(HERE.parent, alerts, check)
    if hygiene_errors:
        raise SystemExit(
            "Alert hygiene check failed:\n" + "\n".join(f"- {error}" for error in hygiene_errors)
        )

    plan = [
        f"slo: {slo['service']} {slo['window']} ({', '.join(o['name'] for o in slo['objectives'])})",
        "alert hygiene: pass",
        f"folder: {alerts['folder']['uid']}",
        f"dashboard: {dashboard['title']} (uid {dashboard['uid']})",
        f"contact point: {alerts['contact_point']['name']} ({alerts['contact_point']['type']})",
        f"notification policy: route service=clinic-booking-api to {alerts['contact_point']['name']}",
        f"alert rules: {', '.join(rule['uid'] for rule in alerts['alert_rules'])}",
        f"prune stale alert rules: {'enabled' if args.prune_stale else 'disabled'}",
        f"synthetic check: {check['job']} -> {check['target']}",
    ]
    print("\n".join(plan))
    if args.dry_run:
        return

    base = env.get("GRAFANA_URL")
    token = env.get("GRAFANA_TOKEN")
    if not base or not token:
        raise SystemExit("Set GRAFANA_URL and GRAFANA_TOKEN.")
    if not env.get("ALERT_EMAIL"):
        raise SystemExit("Set ALERT_EMAIL for the alert contact point.")

    client = Client(base, token)
    ensure_folder(client, alerts["folder"])
    apply_dashboard(client, dashboard, alerts["folder"]["uid"])
    apply_contact_point(client, alerts["contact_point"])
    apply_policy(client, alerts["notification_policy"])
    apply_alert_rules(client, alerts["alert_rules"], alerts["folder"]["uid"])
    if args.prune_stale:
        pruned = prune_stale_alert_rules(client, alerts["alert_rules"], alerts["folder"]["uid"])
        if pruned:
            print("Deleted stale alert rules: " + ", ".join(pruned))

    sm_url = env.get("SYNTHETICS_API_URL")
    sm_token = env.get("SYNTHETICS_TOKEN")
    if sm_url and sm_token:
        apply_synthetic_check(client, check, sm_url, sm_token)
        print("Applied dashboard, alerts and synthetic check.")
    else:
        print("Applied dashboard and alerts; synthetic check skipped (set SYNTHETICS_API_URL and SYNTHETICS_TOKEN).")


if __name__ == "__main__":
    try:
        main()
    except (OSError, json.JSONDecodeError) as error:
        print(error, file=sys.stderr)
        sys.exit(1)
