#!/usr/bin/env python3
"""Verify a deployed Clinicq API with smoke checks and roll back on failure."""

from __future__ import annotations

import argparse
import os
import re
import sys
import time
from pathlib import Path
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen

ROOT = Path(__file__).resolve().parents[1]
if str(ROOT) not in sys.path:
    sys.path.insert(0, str(ROOT))

from scripts import ops  # noqa: E402

COMMIT_SHA = re.compile(r"^[0-9a-f]{40}$")


class DeployError(RuntimeError):
    pass


def ready_version(base_url: str, timeout: float = 10.0) -> tuple[int, object, object]:
    base = base_url.rstrip("/")
    status, _, body = ops.request_json("GET", f"{base}/health/ready", timeout=timeout)
    if not isinstance(body, dict):
        raise ops.OpsError(f"readiness response is not an object: HTTP {status}")
    return status, body.get("status"), body.get("version")


def wait_for_version(
    base_url: str,
    expected_version: str,
    timeout: float = 600.0,
    interval: float = 5.0,
    emit=print,
) -> bool:
    if not COMMIT_SHA.fullmatch(expected_version):
        raise DeployError(f"expected version is not a commit SHA: {expected_version}")
    deadline = time.monotonic() + timeout
    attempt = 0
    while True:
        attempt += 1
        try:
            status, ready, version = ready_version(base_url)
            emit(f"attempt {attempt}: status={status} ready={ready} version={version}")
            if status == 200 and ready == "ready" and version == expected_version:
                return True
        except ops.OpsError as error:
            emit(f"attempt {attempt}: {error}")
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            emit(f"version {expected_version} not observed within {timeout:g}s")
            return False
        time.sleep(min(interval, remaining))


def run_smoke(base_url: str, time_zone: str, emit=print) -> None:
    report = ops.check_health(base_url)
    emit(ops.format_health(report))
    date_text = ops.resolve_date(None, time_zone).isoformat()
    slots = ops.check_slots(base_url, date_text=date_text)
    emit(ops.format_slots(slots))


def redeploy(deploy_hook: str, image: str, timeout: float = 30.0) -> int:
    if not deploy_hook:
        raise DeployError("RENDER_DEPLOY_HOOK is not set")
    separator = "&" if "?" in deploy_hook else "?"
    request = Request(f"{deploy_hook}{separator}imgURL={image}", method="GET")
    try:
        with urlopen(request, timeout=timeout) as response:
            status = response.status
            response.read()
    except HTTPError as error:
        raise DeployError(f"deploy hook rejected {image}: HTTP {error.code}") from error
    except (URLError, TimeoutError) as error:
        reason = getattr(error, "reason", error)
        raise DeployError(f"deploy hook failed for {image}: {reason}") from error
    if status >= 400:
        raise DeployError(f"deploy hook returned HTTP {status} for {image}")
    return status


def verify_deploy(
    base_url: str,
    new_version: str,
    previous_version: str,
    image_repository: str,
    deploy_hook: str,
    timeout: float = 600.0,
    interval: float = 5.0,
    time_zone: str = ops.DEFAULT_TIME_ZONE,
    emit=print,
) -> None:
    if not COMMIT_SHA.fullmatch(new_version):
        raise DeployError(f"new version is not a commit SHA: {new_version}")
    if not COMMIT_SHA.fullmatch(previous_version):
        raise DeployError(f"previous version is not a commit SHA: {previous_version}")
    if not deploy_hook:
        raise DeployError("RENDER_DEPLOY_HOOK is not set")
    if not image_repository:
        raise DeployError("image repository is required")

    failure = None
    if wait_for_version(base_url, new_version, timeout, interval, emit):
        try:
            run_smoke(base_url, time_zone, emit)
            emit(f"post-deploy smoke passed on {new_version}")
            return
        except ops.OpsError as error:
            failure = f"post-deploy smoke failed: {error}"
    else:
        failure = f"new version {new_version} did not become ready"
    emit(failure)

    image = f"{image_repository.rstrip(':')}:{previous_version}"
    emit(f"redeploying previous image {image}")
    redeploy(deploy_hook, image)
    if not wait_for_version(base_url, previous_version, timeout, interval, emit):
        raise DeployError(
            f"{failure}; rollback to {previous_version} did not become ready"
        )
    raise DeployError(
        f"{failure}; rolled back to {previous_version} and failed the deploy"
    )


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        description="Verify a deployed Clinicq API and roll back a failed deploy."
    )
    subparsers = parser.add_subparsers(dest="command", required=True)

    verify = subparsers.add_parser("verify", help="wait, run smoke, and roll back on failure")
    verify.add_argument("--base-url", required=True)
    verify.add_argument("--new-version", required=True)
    verify.add_argument("--previous-version", required=True)
    verify.add_argument("--image-repository", required=True)
    verify.add_argument("--timeout", type=float, default=600.0)
    verify.add_argument("--interval", type=float, default=5.0)
    verify.add_argument(
        "--time-zone",
        default=os.environ.get("CLINIC_TIMEZONE", ops.DEFAULT_TIME_ZONE),
    )

    wait = subparsers.add_parser("wait", help="wait until /health/ready reports a version")
    wait.add_argument("--base-url", required=True)
    wait.add_argument("--version", required=True)
    wait.add_argument("--timeout", type=float, default=600.0)
    wait.add_argument("--interval", type=float, default=5.0)

    return parser


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    try:
        if args.command == "verify":
            verify_deploy(
                args.base_url,
                args.new_version,
                args.previous_version,
                args.image_repository,
                os.environ.get("RENDER_DEPLOY_HOOK", ""),
                timeout=args.timeout,
                interval=args.interval,
                time_zone=args.time_zone,
            )
        elif args.command == "wait":
            if not wait_for_version(args.base_url, args.version, args.timeout, args.interval):
                return 1
    except (DeployError, ops.OpsError) as error:
        print(f"error: {error}", file=sys.stderr)
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main())
