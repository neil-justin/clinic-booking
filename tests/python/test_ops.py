import json
import sys
import threading
import unittest
from contextlib import contextmanager
from datetime import date, datetime
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from unittest import mock
from urllib.parse import parse_qs, urlparse

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))

from scripts import ops  # noqa: E402


@contextmanager
def fake_api(handler):
    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            handler(self, "GET")

        def do_POST(self):
            handler(self, "POST")

        def log_message(self, format, *args):
            return

    server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    try:
        yield f"http://127.0.0.1:{server.server_port}"
    finally:
        server.shutdown()
        server.server_close()


def reply(handler, status, body):
    raw = json.dumps(body).encode()
    handler.send_response(status)
    handler.send_header("Content-Type", "application/json")
    handler.send_header("Content-Length", str(len(raw)))
    handler.end_headers()
    handler.wfile.write(raw)


READY_OK = {
    "status": "ready",
    "version": "abc123",
    "dependencies": {
        "database": {
            "status": "healthy",
            "required": True,
            "breaker": "closed",
            "latencyMs": 1.2,
            "pools": {"writer": {"busy": 1, "max": 20, "saturation": 0.05, "saturated": False}},
        },
        "redis": {
            "status": "healthy",
            "required": False,
            "breaker": "closed",
            "latencyMs": 0.8,
        },
    },
}


class HealthTests(unittest.TestCase):
    def test_ready_api_reports_dependencies(self):
        def handler(request, method):
            if request.path == "/health/live":
                reply(request, 200, {"status": "ok", "version": "abc123"})
            elif request.path == "/health/ready":
                reply(request, 200, READY_OK)

        with fake_api(handler) as base:
            report = ops.check_health(base)

        self.assertEqual(report["status"], "ready")
        self.assertEqual(report["version"], "abc123")
        formatted = ops.format_health(report)
        self.assertIn("database: healthy (required, breaker closed, 1.2 ms)", formatted)
        self.assertIn("pool writer: 1/20", formatted)

    def test_not_ready_api_raises_with_degraded_dependency(self):
        degraded = {
            "status": "not_ready",
            "version": "abc123",
            "dependencies": {
                "database": {
                    "status": "degraded",
                    "required": True,
                    "breaker": "closed",
                    "latencyMs": 2.0,
                    "detail": "connection pool saturated",
                    "pools": {
                        "writer": {"busy": 2, "max": 2, "saturation": 1.0, "saturated": True}
                    },
                }
            },
        }

        def handler(request, method):
            if request.path == "/health/live":
                reply(request, 200, {"status": "ok"})
            elif request.path == "/health/ready":
                reply(request, 503, degraded)

        with fake_api(handler) as base:
            with self.assertRaises(ops.OpsError) as raised:
                ops.check_health(base)

        message = str(raised.exception)
        self.assertIn("readiness check failed", message)
        self.assertIn("database: degraded", message)
        self.assertIn("connection pool saturated", message)
        self.assertIn("pool writer: 2/2", message)

    def test_dead_process_fails_liveness_before_readiness(self):
        def handler(request, method):
            reply(request, 503, {"status": "down"})

        with fake_api(handler) as base:
            with self.assertRaises(ops.OpsError) as raised:
                ops.check_health(base)

        self.assertIn("liveness check failed", str(raised.exception))


class SlotTests(unittest.TestCase):
    def test_slot_search_reports_totals_for_requested_date(self):
        seen = []
        body = {
            "items": [{"id": "00000000-0000-0000-0000-000000000001"}],
            "page": 1,
            "pageSize": 20,
            "total": 1,
        }

        def handler(request, method):
            parsed = urlparse(request.path)
            seen.append(parse_qs(parsed.query).get("date"))
            reply(request, 200, body)

        with fake_api(handler) as base:
            result = ops.check_slots(base, date_text="2027-01-15")

        self.assertEqual(result["date"], "2027-01-15")
        self.assertEqual(result["total"], 1)
        self.assertEqual(seen, [["2027-01-15"]])

    def test_slot_search_rejects_unexpected_body(self):
        def handler(request, method):
            reply(request, 200, {"slots": []})

        with fake_api(handler) as base:
            with self.assertRaises(ops.OpsError) as raised:
                ops.check_slots(base, date_text="2027-01-15")

        self.assertIn("slot search failed", str(raised.exception))

    def test_date_default_is_tomorrow_in_clinic_zone(self):
        class FrozenDatetime(datetime):
            @classmethod
            def now(cls, tz=None):
                return datetime(2026, 12, 25, 23, 30, tzinfo=tz)

        with mock.patch.object(ops, "datetime", FrozenDatetime):
            resolved = ops.resolve_date(None, "Asia/Manila")

        self.assertEqual(resolved, date(2026, 12, 26))

    def test_invalid_date_is_rejected(self):
        with self.assertRaises(ops.OpsError):
            ops.resolve_date("15-01-2027", "Asia/Manila")


class ArchiveTests(unittest.TestCase):
    def test_archive_polls_started_job_until_completed(self):
        job_id = "11111111-1111-1111-1111-111111111111"
        polls = {"count": 0}
        seen = []

        def handler(request, method):
            seen.append((method, request.path, request.headers.get("Authorization")))
            if method == "POST" and request.path == "/v1/bookings/archive":
                reply(request, 202, {"jobs": [{
                    "id": job_id, "status": "pending", "totalRows": 2, "movedRows": 0,
                    "error": None,
                }]})
            elif method == "GET" and request.path == f"/v1/bookings/archive/jobs/{job_id}":
                polls["count"] += 1
                if polls["count"] == 1:
                    reply(request, 200, {
                        "id": job_id, "status": "running", "totalRows": 2, "movedRows": 1,
                        "error": None,
                    })
                else:
                    reply(request, 200, {
                        "id": job_id, "status": "completed", "totalRows": 2, "movedRows": 2,
                        "error": None,
                    })

        output = []
        with fake_api(handler) as base:
            jobs = ops.archive(
                base, "staff-token", interval=0.01, timeout=5, emit=output.append
            )

        self.assertEqual(jobs[0]["status"], "completed")
        self.assertEqual(jobs[0]["movedRows"], 2)
        self.assertEqual(seen[0][0:2], ("POST", "/v1/bookings/archive"))
        self.assertTrue(all(item[2] == "Bearer staff-token" for item in seen))
        self.assertTrue(any("completed 2/2 rows" in line for line in output))

    def test_failed_job_raises(self):
        job_id = "22222222-2222-2222-2222-222222222222"

        def handler(request, method):
            if method == "POST":
                reply(request, 202, {"jobs": [{
                    "id": job_id, "status": "pending", "totalRows": 1, "movedRows": 0,
                    "error": None,
                }]})
            else:
                reply(request, 200, {
                    "id": job_id, "status": "failed", "totalRows": 1, "movedRows": 0,
                    "error": "detach failed",
                })

        with fake_api(handler) as base:
            with self.assertRaises(ops.OpsError) as raised:
                ops.archive(base, "staff-token", interval=0.01, timeout=5, emit=lambda _: None)

        self.assertIn("detach failed", str(raised.exception))

    def test_watch_existing_job_does_not_queue(self):
        job_id = "33333333-3333-3333-3333-333333333333"
        methods = []

        def handler(request, method):
            methods.append(method)
            reply(request, 200, {
                "id": job_id, "status": "completed", "totalRows": 1, "movedRows": 1,
                "error": None,
            })

        with fake_api(handler) as base:
            jobs = ops.archive(base, "staff-token", job_id=job_id, emit=lambda _: None)

        self.assertEqual(methods, ["GET"])
        self.assertEqual(jobs[0]["status"], "completed")

    def test_no_eligible_jobs_returns_empty(self):
        def handler(request, method):
            reply(request, 202, {"jobs": []})

        output = []
        with fake_api(handler) as base:
            jobs = ops.archive(base, "staff-token", emit=output.append)

        self.assertEqual(jobs, [])
        self.assertEqual(output, ["archive: no eligible jobs"])

    def test_missing_token_is_rejected(self):
        with self.assertRaises(ops.OpsError):
            ops.archive("http://127.0.0.1:1", "")


if __name__ == "__main__":
    unittest.main()
