#!/usr/bin/env python3
"""Fail when a configured feature flag has no expiry or has passed its expiry date."""

import argparse
import json
import sys
from datetime import date
from pathlib import Path


def check_config(path: Path, today: date) -> list[str]:
    try:
        config = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError) as error:
        return [f"{path}: cannot read config: {error}"]

    features = config.get("Features")
    if not isinstance(features, dict):
        return []

    errors: list[str] = []
    for name, settings in features.items():
        if not isinstance(settings, dict):
            continue
        expires_on = settings.get("ExpiresOn")
        if not isinstance(expires_on, str) or not expires_on:
            errors.append(f"{path}: Features:{name} is missing ExpiresOn")
            continue
        try:
            expiry = date.fromisoformat(expires_on)
        except ValueError:
            errors.append(f"{path}: Features:{name} ExpiresOn must be YYYY-MM-DD")
            continue
        if expiry < today:
            errors.append(f"{path}: Features:{name} expired on {expiry} (today {today})")
    return errors


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument(
        "--root",
        type=Path,
        default=Path("."),
    )
    parser.add_argument("--today", type=date.fromisoformat, default=date.today())
    args = parser.parse_args()

    files = sorted(args.root.glob("src/ClinicApi/appsettings*.json"))
    if not files:
        print("flag expiry: no appsettings files found", file=sys.stderr)
        return 2

    errors = [error for path in files for error in check_config(path, args.today)]
    if errors:
        for error in errors:
            print(error)
        return 1
    print(f"flag expiry: pass ({len(files)} config files)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
