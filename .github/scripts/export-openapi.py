#!/usr/bin/env python3
"""Run the API in Development mode and save its OpenAPI document."""

import argparse
import json
import os
import socket
import subprocess
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path


def free_port() -> int:
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return sock.getsockname()[1]


def start_api(dll: Path, port: int) -> subprocess.Popen:
    env = os.environ.copy()
    env.update(
        {
            "ASPNETCORE_ENVIRONMENT": "Development",
            "ASPNETCORE_URLS": f"http://127.0.0.1:{port}",
            "Database__MigrateOnStartup": "false",
            "Auth__SigningKey": "openapi-export-signing-key-at-least-32-bytes",
            "Outbox__Enabled": "false",
            "Retention__Enabled": "false",
            "Archive__Enabled": "false",
            "Traffic__RateLimit__Enabled": "false",
            "Traffic__Concurrency__Enabled": "false",
        }
    )
    return subprocess.Popen(
        ["dotnet", str(dll)],
        env=env,
        stdin=subprocess.DEVNULL,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
    )


def fetch_document(process: subprocess.Popen, url: str, timeout: float) -> dict:
    deadline = time.monotonic() + timeout
    last_error: Exception | None = None
    while time.monotonic() < deadline:
        if process.poll() is not None:
            output = process.stdout.read() if process.stdout else ""
            raise RuntimeError(f"API exited with {process.returncode}:\n{output}")
        try:
            with urllib.request.urlopen(url, timeout=5) as response:
                return json.loads(response.read().decode("utf-8"))
        except (urllib.error.URLError, TimeoutError, json.JSONDecodeError) as error:
            last_error = error
            time.sleep(0.5)
    raise RuntimeError(f"timed out waiting for {url}: {last_error}")


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", required=True, type=Path)
    parser.add_argument(
        "--dll",
        type=Path,
        default=Path("src/ClinicApi/bin/Debug/net10.0/ClinicApi.dll"),
    )
    parser.add_argument("--timeout", type=float, default=60.0)
    args = parser.parse_args()

    if not args.dll.is_file():
        print(f"missing API build: {args.dll}; run dotnet build first", file=sys.stderr)
        return 2

    port = free_port()
    process = start_api(args.dll.resolve(), port)
    try:
        document = fetch_document(process, f"http://127.0.0.1:{port}/openapi/v1.json", args.timeout)
    except Exception as error:
        print(error, file=sys.stderr)
        return 1
    finally:
        process.terminate()
        try:
            process.wait(timeout=10)
        except subprocess.TimeoutExpired:
            process.kill()

    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(document, indent=2) + "\n", encoding="utf-8")
    print(f"wrote {args.output} ({len(document.get('paths', {}))} paths)")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
