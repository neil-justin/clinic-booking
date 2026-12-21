#!/usr/bin/env python3
"""Fail when a ZAP API scan report contains a high-risk alert."""

import json
import sys
from pathlib import Path


def main() -> int:
    if len(sys.argv) < 2:
        print("usage: check-zap-reports.py <report.json>...", file=sys.stderr)
        return 2

    high = 0
    for name in sys.argv[1:]:
        report = json.loads(Path(name).read_text(encoding="utf-8"))
        alerts = [
            alert
            for site in report.get("site", [])
            for alert in site.get("alerts", [])
        ]
        report_high = [alert for alert in alerts if str(alert.get("riskcode")) == "3"]
        high += len(report_high)
        print(f"{name}: {len(alerts)} alert groups, {len(report_high)} high")
        for alert in report_high:
            print(
                f"  HIGH {alert.get('pluginid')} {alert.get('name')} "
                f"({alert.get('count')} instances)"
            )
    return 1 if high else 0


if __name__ == "__main__":
    raise SystemExit(main())
