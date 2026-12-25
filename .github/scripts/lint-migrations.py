#!/usr/bin/env python3
"""Fail on destructive operations in EF Core migration Up() methods."""

import argparse
import re
import sys
from pathlib import Path

EF_DESTRUCTIVE = re.compile(
    r"migrationBuilder\s*\.\s*(DropTable|DropColumn|DropSchema|DeleteData|DropSequence"
    r"|DropCheckConstraint|DropForeignKey|DropUniqueConstraint|AlterColumn)\s*\("
)
SQL_DESTRUCTIVE = re.compile(
    r"\b(DROP\s+(?:TABLE|COLUMN|SCHEMA|SEQUENCE|DATABASE)|TRUNCATE(?:\s+TABLE)?)\b",
    re.IGNORECASE,
)
STAGING_TABLE = re.compile(
    r"""(?i)\bDROP\s+TABLE\s+(?:IF\s+EXISTS\s+)?(?:\\?")?[\w.]*(?:_legacy|_old|_backup)(?:\\?")?\b"""
)
STAGING_EF = re.compile(r"""name:\s*"[^"]*(?:_legacy|_old|_backup)"\s*[,)]""")


def up_method(source: str) -> tuple[str, int]:
    match = re.search(r"protected\s+override\s+void\s+Up\s*\(", source)
    if not match:
        return "", 1
    start = match.start()
    down = re.search(r"protected\s+override\s+void\s+Down\s*\(", source[start:])
    end = start + down.start() if down else len(source)
    return source[start:end], source.count("\n", 0, start) + 1


def lint_file(path: Path) -> list[str]:
    source = path.read_text(encoding="utf-8-sig")
    body, start_line = up_method(source)
    if not body:
        return []

    findings: list[str] = []
    for match in EF_DESTRUCTIVE.finditer(body):
        operation = match.group(1)
        line = start_line + body.count("\n", 0, match.start())
        if operation == "DropTable":
            call_end = body.find(")", match.end())
            call = body[match.start() : call_end + 1 if call_end != -1 else len(body)]
            if STAGING_EF.search(call):
                continue
        findings.append(f"{path.name}:{line}: destructive EF operation {operation}")

    for match in SQL_DESTRUCTIVE.finditer(body):
        snippet = body[match.start() : match.end() + 160]
        if STAGING_TABLE.search(snippet):
            continue
        line = start_line + body.count("\n", 0, match.start())
        operation = " ".join(match.group(1).split()).upper()
        findings.append(f"{path.name}:{line}: destructive SQL {operation}")

    return findings


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument(
        "--migrations-dir",
        type=Path,
        default=Path("src/ClinicApi/Data/Migrations"),
    )
    args = parser.parse_args()

    if not args.migrations_dir.is_dir():
        print(f"migrations directory not found: {args.migrations_dir}", file=sys.stderr)
        return 2

    files = sorted(
        path
        for path in args.migrations_dir.glob("*.cs")
        if not path.name.endswith(".Designer.cs")
        and path.name != "ClinicDbContextModelSnapshot.cs"
    )
    findings = [finding for path in files for finding in lint_file(path)]
    if findings:
        for finding in findings:
            print(finding)
        return 1
    print(f"migration lint: pass ({len(files)} migrations)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
