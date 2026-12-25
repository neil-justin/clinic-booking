#!/usr/bin/env python3
"""Audit alert rules against their runbooks, routes, SLOs, and synthetic checks."""

from __future__ import annotations

import argparse
import json
import os
import re
import sys
from pathlib import Path
from urllib.parse import urlparse

DEFAULT_REPO_SLUG = "neil-justin/clinicq"
SEVERITIES = {"critical", "warning", "info"}
NO_DATA_STATES = {"Alerting", "OK", "NoData"}
EXEC_ERROR_STATES = {"Alerting", "Error", "OK"}
DURATION_RE = re.compile(r"(\d+)([smhdw])")
DURATION_UNITS = {"s": 1, "m": 60, "h": 3600, "d": 86400, "w": 604800}
UID_RE = re.compile(r"[a-z0-9][a-z0-9-]*")


def heading_slug(text: str) -> str:
    """Approximate GitHub's heading anchor slug for a runbook section."""
    slug = re.sub(r"[^\w\s-]", "", text.strip().lower())
    return re.sub(r"\s+", "-", slug)


def duration_seconds(value: object) -> int | None:
    if not isinstance(value, str) or not value:
        return None
    position = 0
    total = 0
    for match in DURATION_RE.finditer(value):
        if match.start() != position:
            return None
        total += int(match.group(1)) * DURATION_UNITS[match.group(2)]
        position = match.end()
    return total if position == len(value) else None


def heading_slugs(path: Path) -> set[str]:
    slugs: set[str] = set()
    for line in path.read_text(encoding="utf-8").splitlines():
        match = re.match(r"^#{1,6}\s+(.+?)\s*#*$", line)
        if match:
            slugs.add(heading_slug(match.group(1)))
    return slugs


def check_runbook_link(
    url: object,
    repo_root: Path,
    repo_slug: str,
    anchors_cache: dict[Path, set[str]],
) -> list[str]:
    if not isinstance(url, str) or not url.strip():
        return ["runbook_url is required"]
    parsed = urlparse(url)
    if parsed.scheme != "https" or parsed.netloc != "github.com":
        return [f"runbook_url must be an https://github.com link: {url}"]
    parts = [part for part in parsed.path.split("/") if part]
    if len(parts) < 7 or parts[2:4] != ["blob", "main"]:
        return [f"runbook_url must point at blob/main/docs/runbooks/*.md: {url}"]
    errors: list[str] = []
    owner_repo = f"{parts[0]}/{parts[1]}"
    if owner_repo != repo_slug:
        errors.append(f"runbook_url uses stale repository {owner_repo}; expected {repo_slug}: {url}")
    relative = "/".join(parts[4:])
    docs_root = (repo_root / "docs/runbooks").resolve()
    target = (repo_root / relative).resolve()
    if not relative.startswith("docs/runbooks/") or docs_root not in target.parents:
        return [f"runbook_url must stay under docs/runbooks/: {url}"]
    if not target.is_file():
        return [f"runbook_url target does not exist: {relative}"]
    if not parsed.fragment:
        errors.append(f"runbook_url needs a section anchor to the alert runbook: {url}")
    else:
        anchors = anchors_cache.setdefault(target, heading_slugs(target))
        if parsed.fragment not in anchors:
            errors.append(f"runbook_url anchor #{parsed.fragment} has no heading in {relative}")
    return errors


def normalize_expr(expr: str) -> str:
    return re.sub(r"\s+", " ", expr).strip()


def load_slo_summary(repo_root: Path) -> tuple[str | None, set[str]]:
    path = repo_root / "observability/slo.yaml"
    if not path.is_file():
        return None, set()
    text = path.read_text(encoding="utf-8")
    service = re.search(r"^service:\s*(\S+)\s*$", text, re.M)
    objectives = re.findall(r"^\s*-\s*name:\s*(\S+)\s*$", text, re.M)
    return (service.group(1) if service else None), set(objectives)


def audit_grafana_rule(
    rule: dict,
    index: int,
    ctx: dict,
) -> list[str]:
    errors: list[str] = []
    uid = rule.get("uid")
    title = rule.get("title")
    label = uid if isinstance(uid, str) and uid else f"rule[{index}]"
    if not isinstance(uid, str) or not UID_RE.fullmatch(uid):
        errors.append(f"{label}: uid must use lowercase letters, digits and hyphens")
    elif uid in ctx["uids"]:
        errors.append(f"{label}: duplicate alert uid")
    else:
        ctx["uids"].add(uid)
    if not isinstance(title, str) or not title.strip():
        errors.append(f"{label}: title is required")
    elif title in ctx["titles"]:
        errors.append(f"{label}: duplicate alert title {title!r}")
    else:
        ctx["titles"].add(title)

    labels = rule.get("labels") or {}
    service = labels.get("service")
    if not service:
        errors.append(f"{label}: labels.service is required")
    elif service != ctx["service"]:
        errors.append(f"{label}: labels.service {service!r} does not match SLO service {ctx['service']!r}")
    severity = labels.get("severity")
    if severity not in SEVERITIES:
        errors.append(f"{label}: labels.severity must be one of {sorted(SEVERITIES)}")
    slo_label = labels.get("slo")
    if slo_label is not None and slo_label not in ctx["objectives"]:
        errors.append(f"{label}: labels.slo {slo_label!r} is not an objective in slo.yaml")

    annotations = rule.get("annotations") or {}
    summary = annotations.get("summary")
    if not isinstance(summary, str) or not summary.strip():
        errors.append(f"{label}: annotations.summary is required")
    for error in check_runbook_link(
        annotations.get("runbook_url"), ctx["repo_root"], ctx["repo_slug"], ctx["anchors"]
    ):
        errors.append(f"{label}: {error}")

    debounce = duration_seconds(rule.get("for"))
    if debounce is None or debounce <= 0:
        errors.append(f"{label}: for must be a positive duration, got {rule.get('for')!r}")
    no_data = rule.get("noDataState")
    if no_data not in NO_DATA_STATES:
        errors.append(f"{label}: noDataState must be one of {sorted(NO_DATA_STATES)}")
    expects_data = labels.get("sli") == "uptime" or "outbox" in (uid or "")
    if expects_data and no_data == "OK":
        errors.append(
            f"{label}: noDataState OK hides a missing probe or worker metric; use Alerting"
        )
    exec_error = rule.get("execErrState")
    if exec_error not in EXEC_ERROR_STATES:
        errors.append(f"{label}: execErrState must be one of {sorted(EXEC_ERROR_STATES)}")
    if rule.get("isPaused") is not False:
        errors.append(f"{label}: isPaused must be false; unpause or remove the stale rule")

    data = rule.get("data")
    refs: list[str] = []
    expressions: list[str] = []
    thresholds: list[tuple[str, tuple]] = []
    if not isinstance(data, list) or not data:
        errors.append(f"{label}: at least one query is required")
    else:
        for query in data:
            if not isinstance(query, dict):
                errors.append(f"{label}: each query must be an object")
                continue
            ref = query.get("refId")
            if not ref:
                errors.append(f"{label}: query is missing refId")
            elif ref in refs:
                errors.append(f"{label}: duplicate refId {ref!r}")
            else:
                refs.append(ref)
            model = query.get("model") or {}
            expr = model.get("expr")
            if "expr" in model:
                if not isinstance(expr, str) or not expr.strip():
                    errors.append(f"{label}: query {ref} has an empty expr")
                else:
                    expressions.append(normalize_expr(expr))
            for condition in model.get("conditions") or []:
                evaluator = condition.get("evaluator") or {}
                if evaluator.get("type") in {"gt", "lt", "gte", "lte"} and evaluator.get("params"):
                    thresholds.append((evaluator["type"], tuple(evaluator["params"])))
        condition_ref = rule.get("condition")
        if condition_ref not in refs:
            errors.append(f"{label}: condition {condition_ref!r} is not a query refId")
        if not expressions:
            errors.append(f"{label}: needs an expression query")
        if not thresholds:
            errors.append(f"{label}: needs a threshold condition")
        if expressions:
            signature = (tuple(expressions), tuple(thresholds))
            if signature in ctx["signatures"]:
                errors.append(
                    f"{label}: duplicates the query and threshold of {ctx['signatures'][signature]}"
                )
            else:
                ctx["signatures"][signature] = uid

    route = next(
        (
            candidate
            for candidate in ctx["routes"]
            if any(
                len(matcher) == 3
                and matcher[0] == "service"
                and matcher[1] == "="
                and matcher[2] == service
                for matcher in candidate.get("object_matchers", [])
            )
        ),
        None,
    )
    if service and route is None:
        errors.append(f"{label}: no notification policy route matches service={service}")
    elif route is not None and route.get("receiver") != ctx["contact_point"]:
        errors.append(
            f"{label}: route receiver {route.get('receiver')!r} is not the contact point {ctx['contact_point']!r}"
        )
    return errors


def audit_synthetic_check(check: dict, alerts: dict, rules: list[dict], ctx: dict) -> list[str]:
    errors: list[str] = []
    job = check.get("job")
    if not isinstance(job, str) or not job.strip():
        return ["synthetic check: job is required"]
    parsed = urlparse(str(check.get("target", "")))
    if parsed.scheme != "https" or not parsed.path.endswith("/health/ready"):
        errors.append("synthetic check: target must be an https URL to /health/ready")
    if check.get("enabled") is not True:
        errors.append("synthetic check: enabled must be true")
    frequency = check.get("frequency")
    timeout = check.get("timeout")
    if not isinstance(frequency, int) or frequency <= 0:
        errors.append("synthetic check: frequency must be a positive millisecond value")
    if not isinstance(timeout, int) or timeout <= 0:
        errors.append("synthetic check: timeout must be a positive millisecond value")
    elif isinstance(frequency, int) and timeout > frequency:
        errors.append("synthetic check: timeout must not exceed frequency")
    folder = alerts.get("folder") or {}
    if check.get("folderUid") != folder.get("uid"):
        errors.append("synthetic check: folderUid must match the alerts folder uid")
    labels = {
        item.get("name"): item.get("value")
        for item in check.get("labels") or []
        if isinstance(item, dict)
    }
    if labels.get("service") != ctx["service"]:
        errors.append("synthetic check: label service must match the SLO service")
    referenced = False
    for rule in rules:
        for query in rule.get("data") or []:
            model = query.get("model") or {}
            expr = model.get("expr")
            if isinstance(expr, str) and f'job="{job}"' in expr:
                referenced = True
    if not referenced:
        errors.append(f"synthetic check: no alert rule queries job={job!r}")
    return errors


def selfhosted_rules(text: str) -> list[tuple[str, str]]:
    rules: list[tuple[str, list[str]]] = []
    for line in text.splitlines():
        match = re.match(r"\s*-\s+alert:\s*(.+?)\s*$", line)
        if match:
            rules.append((match.group(1).strip("\"'"), []))
        elif rules:
            rules[-1][1].append(line)
    return [(name, "\n".join(body)) for name, body in rules]


def yaml_scalar(block: str, key: str) -> str | None:
    match = re.search(rf"^\s*{re.escape(key)}:\s*(.+?)\s*$", block, re.M)
    if not match:
        return None
    value = match.group(1).strip()
    if len(value) >= 2 and value[0] == value[-1] and value[0] in "\"'":
        value = value[1:-1]
    return value


def audit_selfhosted(repo_root: Path, service: str | None, ctx: dict) -> list[str]:
    path = repo_root / "observability/selfhosted/alerts.yml"
    if not path.is_file():
        return ["selfhosted alerts.yml is missing"]
    rules = selfhosted_rules(path.read_text(encoding="utf-8"))
    if not rules:
        return ["selfhosted alerts.yml has no alert rules"]
    errors: list[str] = []
    names: set[str] = set()
    for name, block in rules:
        if name in names:
            errors.append(f"selfhosted {name}: duplicate alert name")
        names.add(name)
        severity = yaml_scalar(block, "severity")
        if severity not in SEVERITIES:
            errors.append(f"selfhosted {name}: severity must be one of {sorted(SEVERITIES)}")
        summary = yaml_scalar(block, "summary")
        if not summary:
            errors.append(f"selfhosted {name}: summary is required")
        debounce = duration_seconds(yaml_scalar(block, "for"))
        if debounce is None or debounce <= 0:
            errors.append(f"selfhosted {name}: for must be a positive duration")
        if service and f'service_name="{service}"' not in block:
            errors.append(f"selfhosted {name}: expr must select service_name=\"{service}\"")
        if service and not re.search(rf"^\s*service:\s*{re.escape(service)}\s*$", block, re.M):
            errors.append(f"selfhosted {name}: labels.service must be {service}")
        for error in check_runbook_link(
            yaml_scalar(block, "runbook_url"), repo_root, ctx["repo_slug"], ctx["anchors"]
        ):
            errors.append(f"selfhosted {name}: {error}")
    return errors


def audit(
    repo_root: Path,
    alerts: dict,
    check: dict,
    repo_slug: str | None = None,
) -> list[str]:
    repo_root = Path(repo_root)
    repo_slug = repo_slug or os.environ.get("GITHUB_REPOSITORY", DEFAULT_REPO_SLUG)
    service, objectives = load_slo_summary(repo_root)
    errors: list[str] = []
    if not service:
        errors.append("observability/slo.yaml is missing service")
    if not objectives:
        errors.append("observability/slo.yaml is missing objectives")

    folder = alerts.get("folder") or {}
    if not folder.get("uid") or not folder.get("title"):
        errors.append("alerts.json folder needs uid and title")
    contact_point = alerts.get("contact_point") or {}
    contact_name = contact_point.get("name")
    if not contact_name:
        errors.append("alerts.json contact_point.name is required")
    if not contact_point.get("type"):
        errors.append("alerts.json contact_point.type is required")
    addresses = (contact_point.get("settings") or {}).get("addresses")
    if not addresses:
        errors.append("alerts.json contact_point.settings.addresses is required")
    policy = alerts.get("notification_policy") or {}
    routes = policy.get("routes") or []
    if not routes:
        errors.append("alerts.json notification_policy needs at least one route")
    for index, route in enumerate(routes):
        receiver = route.get("receiver")
        if receiver != contact_name:
            errors.append(
                f"alerts.json route[{index}]: receiver {receiver!r} is not the contact point {contact_name!r}"
            )

    ctx = {
        "repo_root": repo_root,
        "repo_slug": repo_slug,
        "service": service,
        "objectives": objectives,
        "uids": set(),
        "titles": set(),
        "signatures": {},
        "routes": routes,
        "contact_point": contact_name,
        "anchors": {},
    }
    rules = alerts.get("alert_rules") or []
    if not rules:
        errors.append("alerts.json has no alert_rules")
    for index, rule in enumerate(rules):
        errors.extend(audit_grafana_rule(rule, index, ctx))

    covered = {
        (rule.get("labels") or {}).get("slo")
        for rule in rules
        if isinstance(rule, dict)
    }
    for objective in sorted(objectives):
        if objective not in covered:
            errors.append(f"slo objective {objective} has no alert rule with labels.slo={objective}")

    errors.extend(audit_synthetic_check(check, alerts, rules, ctx))
    errors.extend(audit_selfhosted(repo_root, service, ctx))
    return errors


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--root", type=Path, default=Path(__file__).resolve().parent.parent)
    parser.add_argument("--repo", default=None, help="GitHub owner/repo expected in runbook URLs")
    args = parser.parse_args()
    root = args.root.resolve()
    alerts = json.loads((root / "observability/alerts.json").read_text(encoding="utf-8"))
    check = json.loads((root / "observability/synthetic-check.json").read_text(encoding="utf-8"))
    errors = audit(root, alerts, check, args.repo)
    if errors:
        print("alert hygiene: FAIL")
        for error in errors:
            print(f"- {error}")
        sys.exit(1)
    print("alert hygiene: pass")


if __name__ == "__main__":
    try:
        main()
    except (OSError, json.JSONDecodeError) as error:
        print(error, file=sys.stderr)
        sys.exit(1)
