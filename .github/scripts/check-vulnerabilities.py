#!/usr/bin/env python3
"""Fail when dotnet list package --vulnerable reports any package vulnerabilities."""

import json
import sys
from pathlib import Path


def walk(value, findings):
    if isinstance(value, dict):
        package_id = value.get("id") or value.get("packageId")
        version = value.get("resolvedVersion") or value.get("version")
        vulnerabilities = value.get("vulnerabilities")
        if package_id and isinstance(vulnerabilities, list) and vulnerabilities:
            for vulnerability in vulnerabilities:
                findings.append(
                    {
                        "package": package_id,
                        "version": version,
                        "severity": vulnerability.get("severity", "unknown"),
                        "advisory": vulnerability.get("advisoryurl")
                        or vulnerability.get("advisoryUrl")
                        or "",
                    }
                )
        for child in value.values():
            walk(child, findings)
    elif isinstance(value, list):
        for child in value:
            walk(child, findings)


def main() -> int:
    if len(sys.argv) != 2:
        print("usage: check-vulnerabilities.py <dotnet-list-json>", file=sys.stderr)
        return 2

    path = Path(sys.argv[1])
    try:
        report = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError) as error:
        print(f"cannot read vulnerability report {path}: {error}", file=sys.stderr)
        return 2

    findings = []
    walk(report, findings)
    if not findings:
        print("No vulnerable packages reported.")
        return 0

    for finding in findings:
        print(
            f"{finding['severity']}: {finding['package']} {finding['version']} "
            f"{finding['advisory']}".rstrip()
        )
    return 1


if __name__ == "__main__":
    raise SystemExit(main())
