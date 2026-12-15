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

HERE = Path(__file__).resolve().parent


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
    args = parser.parse_args()

    env = dict(os.environ)
    dashboard = load_json("dashboard.json", env, args.dry_run)
    alerts = load_json("alerts.json", env, args.dry_run)
    check = load_json("synthetic-check.json", env, args.dry_run)

    plan = [
        f"folder: {alerts['folder']['uid']}",
        f"dashboard: {dashboard['title']} (uid {dashboard['uid']})",
        f"contact point: {alerts['contact_point']['name']} ({alerts['contact_point']['type']})",
        f"notification policy: route service=clinic-booking-api to {alerts['contact_point']['name']}",
        f"alert rules: {', '.join(rule['uid'] for rule in alerts['alert_rules'])}",
        f"synthetic check: {check['job']} -> {check['target']}",
    ]
    if args.dry_run:
        print("\n".join(plan))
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
