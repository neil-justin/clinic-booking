#!/usr/bin/env python3
"""Run a booking critical path over HTTP: login, search, book, read, cancel."""

import argparse
import json
import sys
import urllib.error
import urllib.request
import uuid
from datetime import date, timedelta


def call(method: str, url: str, body: dict | None = None, headers: dict[str, str] | None = None) -> tuple[int, object]:
    request_headers = {"Accept": "application/json"}
    request_headers.update(headers or {})
    data = None
    if body is not None:
        data = json.dumps(body).encode("utf-8")
        request_headers["Content-Type"] = "application/json"
    request = urllib.request.Request(url, data=data, method=method, headers=request_headers)
    try:
        with urllib.request.urlopen(request, timeout=15) as response:
            raw = response.read()
            status = response.status
    except urllib.error.HTTPError as error:
        raw = error.read()
        status = error.code
    parsed = json.loads(raw.decode("utf-8")) if raw else None
    return status, parsed


def expect(status: int, wanted: int, action: str, body: object) -> object:
    if status != wanted:
        raise RuntimeError(f"{action} returned HTTP {status}, expected {wanted}: {body}")
    return body


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--base-url", required=True)
    parser.add_argument("--email", required=True)
    parser.add_argument("--password", required=True)
    parser.add_argument("--patient-id", required=True)
    parser.add_argument("--date", help="yyyy-MM-dd; default is seven days from today UTC")
    args = parser.parse_args()

    base = args.base_url.rstrip("/")
    day = args.date or (date.today() + timedelta(days=7)).isoformat()

    status, login = call("POST", f"{base}/v1/auth/token", {"email": args.email, "password": args.password})
    token = expect(status, 200, "login", login)["token"]
    auth = {"Authorization": f"Bearer {token}"}

    status, slots = call("GET", f"{base}/v1/slots?date={day}&pageSize=100", headers=auth)
    items = expect(status, 200, "slot search", slots)["items"]
    if not items:
        raise RuntimeError(f"no open slots on {day}; seed the day before booking")
    slot_id = items[0]["id"]

    status, booking = call(
        "POST",
        f"{base}/v1/bookings",
        {"slotId": slot_id, "patientId": args.patient_id},
        {**auth, "Idempotency-Key": str(uuid.uuid4())},
    )
    booking_id = expect(status, 201, "booking", booking)["id"]

    status, read = call("GET", f"{base}/v1/bookings/{booking_id}", headers=auth)
    expect(status, 200, "booking read", read)

    status, cancel = call("DELETE", f"{base}/v1/bookings/{booking_id}", headers=auth)
    expect(status, 204, "booking cancel", cancel)

    print(f"e2e booking: pass (slot {slot_id}, booking {booking_id})")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
