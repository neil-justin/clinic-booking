#!/usr/bin/env python3
"""Runbook checks and actions for a deployed Clinicq API."""

from __future__ import annotations

import argparse
import json
import os
import sys
import time
from datetime import date, datetime, timedelta
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen
from zoneinfo import ZoneInfo, ZoneInfoNotFoundError

DEFAULT_BASE_URL = "http://localhost:18080"
DEFAULT_TIME_ZONE = "Asia/Manila"
TERMINAL_STATUSES = {"completed", "failed"}


class OpsError(RuntimeError):
    pass


def request_json(
    method: str,
    url: str,
    token: str | None = None,
    timeout: float = 10.0,
) -> tuple[int, dict[str, str], object]:
    headers = {"Accept": "application/json"}
    if token:
        headers["Authorization"] = f"Bearer {token}"
    request = Request(url, method=method, headers=headers)
    try:
        with urlopen(request, timeout=timeout) as response:
            status = response.status
            response_headers = dict(response.headers.items())
            raw = response.read()
    except HTTPError as error:
        status = error.code
        response_headers = dict(error.headers.items()) if error.headers else {}
        raw = error.read()
    except (URLError, TimeoutError) as error:
        reason = getattr(error, "reason", error)
        raise OpsError(f"{method} {url} failed: {reason}") from error
    if not raw:
        return status, response_headers, None
    try:
        return status, response_headers, json.loads(raw)
    except json.JSONDecodeError as error:
        raise OpsError(f"{method} {url} returned non-JSON: {raw[:200]!r}") from error


def describe_dependencies(dependencies: dict) -> list[str]:
    lines: list[str] = []
    for name in sorted(dependencies):
        dependency = dependencies[name] or {}
        kind = "required" if dependency.get("required") else "optional"
        line = (
            f"{name}: {dependency.get('status')} "
            f"({kind}, breaker {dependency.get('breaker')}, {dependency.get('latencyMs')} ms)"
        )
        if dependency.get("detail"):
            line += f" - {dependency['detail']}"
        lines.append(line)
        for pool_name in sorted(dependency.get("pools") or {}):
            pool = dependency["pools"][pool_name] or {}
            lines.append(
                f"  pool {pool_name}: {pool.get('busy')}/{pool.get('max')} "
                f"(saturation {pool.get('saturation')}, saturated={pool.get('saturated')})"
            )
    return lines


def format_health(report: dict) -> str:
    lines = [
        f"live: {report.get('live')} ok",
        f"ready: {report.get('ready')} {report.get('status')} "
        f"(version {report.get('version', 'unknown')})",
    ]
    lines.extend(describe_dependencies(report.get("dependencies") or {}))
    return "\n".join(lines)


def check_health(base_url: str, timeout: float = 10.0) -> dict:
    base = base_url.rstrip("/")
    live_status, _, live_body = request_json("GET", f"{base}/health/live", timeout=timeout)
    if live_status != 200 or not isinstance(live_body, dict) or live_body.get("status") != "ok":
        raise OpsError(f"liveness check failed: HTTP {live_status} {live_body}")
    ready_status, _, ready_body = request_json("GET", f"{base}/health/ready", timeout=timeout)
    if not isinstance(ready_body, dict):
        raise OpsError(f"readiness response is not an object: HTTP {ready_status}")
    report = {
        "live": live_status,
        "ready": ready_status,
        "status": ready_body.get("status"),
        "version": ready_body.get("version"),
        "dependencies": ready_body.get("dependencies") or {},
    }
    if ready_status != 200 or report["status"] != "ready":
        raise OpsError("readiness check failed:\n" + format_health(report))
    return report


def resolve_date(date_text: str | None, time_zone: str) -> date:
    if date_text:
        try:
            return date.fromisoformat(date_text)
        except ValueError as error:
            raise OpsError(f"date must be yyyy-MM-dd: {date_text}") from error
    try:
        zone = ZoneInfo(time_zone)
    except ZoneInfoNotFoundError as error:
        raise OpsError(f"unknown time zone: {time_zone}") from error
    return datetime.now(zone).date() + timedelta(days=1)


def check_slots(
    base_url: str,
    date_text: str | None = None,
    time_zone: str = DEFAULT_TIME_ZONE,
    timeout: float = 10.0,
) -> dict:
    day = resolve_date(date_text, time_zone).isoformat()
    base = base_url.rstrip("/")
    status, _, body = request_json("GET", f"{base}/v1/slots?date={day}", timeout=timeout)
    if status != 200 or not isinstance(body, dict) or not isinstance(body.get("items"), list):
        raise OpsError(f"slot search failed for {day}: HTTP {status} {body}")
    return {
        "date": day,
        "total": body.get("total", len(body["items"])),
        "items": len(body["items"]),
        "page": body.get("page"),
        "pageSize": body.get("pageSize"),
    }


def format_slots(result: dict) -> str:
    return (
        f"slots: {result['date']} (total {result['total']}, "
        f"page {result.get('page')} with {result['items']} items)"
    )


def start_archive(base_url: str, token: str, timeout: float = 10.0) -> list[dict]:
    base = base_url.rstrip("/")
    status, _, body = request_json(
        "POST", f"{base}/v1/bookings/archive", token=token, timeout=timeout
    )
    if status != 202 or not isinstance(body, dict) or not isinstance(body.get("jobs"), list):
        raise OpsError(f"archive request failed: HTTP {status} {body}")
    return body["jobs"]


def get_archive_job(base_url: str, token: str, job_id: str, timeout: float = 10.0) -> dict:
    base = base_url.rstrip("/")
    status, _, body = request_json(
        "GET", f"{base}/v1/bookings/archive/jobs/{job_id}", token=token, timeout=timeout
    )
    if status != 200 or not isinstance(body, dict):
        raise OpsError(f"archive job {job_id} lookup failed: HTTP {status} {body}")
    return body


def format_job(job: dict) -> str:
    message = (
        f"archive job {job.get('id')}: {job.get('status')} "
        f"{job.get('movedRows')}/{job.get('totalRows')} rows"
    )
    if job.get("error"):
        message += f" - {job['error']}"
    return message


def archive(
    base_url: str,
    token: str,
    job_id: str | None = None,
    interval: float = 5.0,
    timeout: float = 600.0,
    wait: bool = True,
    emit=print,
) -> list[dict]:
    if not token:
        raise OpsError("set --token or STAFF_TOKEN with a staff bearer token")
    if job_id:
        current = {job_id: get_archive_job(base_url, token, job_id)}
        emit(format_job(current[job_id]))
    else:
        current = {job["id"]: job for job in start_archive(base_url, token)}
        if not current:
            emit("archive: no eligible jobs")
            return []
        for job in current.values():
            emit(format_job(job))
    if not wait:
        return list(current.values())

    deadline = time.monotonic() + timeout
    reported = {identifier: format_job(job) for identifier, job in current.items()}
    while True:
        for identifier, job in list(current.items()):
            if job.get("status") in TERMINAL_STATUSES:
                continue
            job = get_archive_job(base_url, token, identifier)
            current[identifier] = job
            message = format_job(job)
            if reported.get(identifier) != message:
                emit(message)
                reported[identifier] = message
        failed = [
            job for job in current.values() if job.get("status") == "failed"
        ]
        if failed:
            raise OpsError("\n".join(format_job(job) for job in failed))
        if all(job.get("status") == "completed" for job in current.values()):
            return list(current.values())
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            pending = "; ".join(format_job(job) for job in current.values())
            raise OpsError(f"archive jobs did not finish within {timeout:g}s: {pending}")
        time.sleep(min(interval, remaining))


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="Run runbook checks and actions against a Clinicq API."
    )
    subparsers = parser.add_subparsers(dest="command", required=True)

    def add_base_url(subparser: argparse.ArgumentParser) -> None:
        subparser.add_argument(
            "--base-url",
            default=os.environ.get("BASE_URL", DEFAULT_BASE_URL),
            help="API base URL (default: BASE_URL or http://localhost:18080)",
        )
        subparser.add_argument("--timeout", type=float, default=10.0)

    health = subparsers.add_parser("health", help="check liveness and readiness")
    add_base_url(health)

    slots = subparsers.add_parser("slots", help="check public slot search for a date")
    add_base_url(slots)
    slots.add_argument("--date", help="yyyy-MM-dd; default is tomorrow in the clinic time zone")
    slots.add_argument(
        "--time-zone",
        default=os.environ.get("CLINIC_TIMEZONE", DEFAULT_TIME_ZONE),
    )

    smoke = subparsers.add_parser("smoke", help="run the health and slot-search checks")
    add_base_url(smoke)
    smoke.add_argument("--date")
    smoke.add_argument(
        "--time-zone",
        default=os.environ.get("CLINIC_TIMEZONE", DEFAULT_TIME_ZONE),
    )

    archive_parser = subparsers.add_parser(
        "archive", help="queue or watch a staff booking archive job"
    )
    add_base_url(archive_parser)
    archive_parser.add_argument(
        "--token",
        default=os.environ.get("STAFF_TOKEN"),
        help="staff bearer token (default: STAFF_TOKEN)",
    )
    archive_parser.add_argument("--job-id", help="watch an existing job instead of queuing one")
    archive_parser.add_argument("--interval", type=float, default=5.0)
    archive_parser.add_argument("--wait-timeout", type=float, default=600.0)
    archive_parser.add_argument(
        "--no-wait", action="store_true", help="print started jobs and exit"
    )
    return parser


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    try:
        if args.command == "health":
            print(format_health(check_health(args.base_url, args.timeout)))
        elif args.command == "slots":
            result = check_slots(args.base_url, args.date, args.time_zone, args.timeout)
            print(format_slots(result))
        elif args.command == "smoke":
            print(format_health(check_health(args.base_url, args.timeout)))
            result = check_slots(args.base_url, args.date, args.time_zone, args.timeout)
            print(format_slots(result))
        elif args.command == "archive":
            archive(
                args.base_url,
                args.token,
                job_id=args.job_id,
                interval=args.interval,
                timeout=args.wait_timeout,
                wait=not args.no_wait,
            )
    except OpsError as error:
        print(f"error: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
