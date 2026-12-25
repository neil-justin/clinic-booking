import json
import sys
import threading
import unittest
from contextlib import contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))

from scripts import deploy_check  # noqa: E402

NEW_SHA = "b" * 40
PREVIOUS_SHA = "a" * 40
IMAGE_REPOSITORY = "ghcr.io/neil-justin/clinic-booking"


@contextmanager
def fake_server(handler):
    class Handler(BaseHTTPRequestHandler):
        def do_GET(self):
            handler(self, "GET")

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


def ready(version):
    return {
        "status": "ready",
        "version": version,
        "dependencies": {
            "database": {
                "status": "healthy",
                "required": True,
                "breaker": "closed",
                "latencyMs": 1.0,
            }
        },
    }


class WaitTests(unittest.TestCase):
    def test_waits_until_expected_version_is_ready(self):
        state = {"version": PREVIOUS_SHA, "polls": 0}

        def handler(request, method):
            if request.path == "/health/ready":
                state["polls"] += 1
                if state["polls"] >= 3:
                    state["version"] = NEW_SHA
                reply(request, 200, ready(state["version"]))

        output = []
        with fake_server(handler) as base:
            found = deploy_check.wait_for_version(
                base, NEW_SHA, timeout=2, interval=0.01, emit=output.append
            )

        self.assertTrue(found)
        self.assertEqual(state["polls"], 3)
        self.assertTrue(any(f"version={NEW_SHA}" in line for line in output))

    def test_times_out_when_version_never_matches(self):
        def handler(request, method):
            reply(request, 200, ready(PREVIOUS_SHA))

        output = []
        with fake_server(handler) as base:
            found = deploy_check.wait_for_version(
                base, NEW_SHA, timeout=0.05, interval=0.01, emit=output.append
            )

        self.assertFalse(found)
        self.assertTrue(any("not observed within" in line for line in output))

    def test_rejects_non_commit_version(self):
        with self.assertRaises(deploy_check.DeployError):
            deploy_check.wait_for_version("http://127.0.0.1:1", "not-a-sha", timeout=0)


class VerifyTests(unittest.TestCase):
    def test_passing_smoke_does_not_roll_back(self):
        calls = []

        def handler(request, method):
            calls.append(request.path)
            if request.path == "/health/live":
                reply(request, 200, {"status": "ok"})
            elif request.path == "/health/ready":
                reply(request, 200, ready(NEW_SHA))
            elif request.path.startswith("/v1/slots"):
                reply(request, 200, {"items": [], "total": 0, "page": 1, "pageSize": 20})

        output = []
        with fake_server(handler) as base:
            deploy_check.verify_deploy(
                base,
                NEW_SHA,
                PREVIOUS_SHA,
                IMAGE_REPOSITORY,
                f"{base}/deploy-hook?token=secret",
                timeout=1,
                interval=0.01,
                emit=output.append,
            )

        self.assertNotIn("/deploy-hook?token=secret", calls)
        self.assertTrue(any("post-deploy smoke passed" in line for line in output))

    def test_failed_smoke_redeploys_previous_image_and_fails(self):
        state = {"version": NEW_SHA, "hooks": []}

        def handler(request, method):
            if request.path.startswith("/deploy-hook"):
                state["hooks"].append(request.path)
                state["version"] = PREVIOUS_SHA
                reply(request, 200, {"deploy": {"id": "rollback-deploy"}})
            elif request.path == "/health/live":
                reply(request, 200, {"status": "ok"})
            elif request.path == "/health/ready":
                reply(request, 200, ready(state["version"]))
            elif request.path.startswith("/v1/slots"):
                reply(request, 200, {"slots": []})

        output = []
        with fake_server(handler) as base:
            with self.assertRaises(deploy_check.DeployError) as raised:
                deploy_check.verify_deploy(
                    base,
                    NEW_SHA,
                    PREVIOUS_SHA,
                    IMAGE_REPOSITORY,
                    f"{base}/deploy-hook?token=secret",
                    timeout=1,
                    interval=0.01,
                    emit=output.append,
                )

        message = str(raised.exception)
        self.assertIn("rolled back to", message)
        self.assertIn(PREVIOUS_SHA, message)
        self.assertEqual(
            state["hooks"],
            [f"/deploy-hook?token=secret&imgURL={IMAGE_REPOSITORY}:{PREVIOUS_SHA}"],
        )
        self.assertTrue(any("post-deploy smoke failed" in line for line in output))

    def test_unready_version_rolls_back_even_before_smoke(self):
        state = {"version": NEW_SHA, "hooks": []}

        def handler(request, method):
            if request.path.startswith("/deploy-hook"):
                state["hooks"].append(request.path)
                state["version"] = PREVIOUS_SHA
                reply(request, 200, {"deploy": {"id": "rollback-deploy"}})
            elif request.path == "/health/ready":
                reply(request, 200, ready(PREVIOUS_SHA))

        output = []
        with fake_server(handler) as base:
            with self.assertRaises(deploy_check.DeployError) as raised:
                deploy_check.verify_deploy(
                    base,
                    NEW_SHA,
                    PREVIOUS_SHA,
                    IMAGE_REPOSITORY,
                    f"{base}/deploy-hook",
                    timeout=0.05,
                    interval=0.01,
                    emit=output.append,
                )

        self.assertIn(f"new version {NEW_SHA} did not become ready", str(raised.exception))
        self.assertEqual(len(state["hooks"]), 1)
        self.assertIn(f"imgURL={IMAGE_REPOSITORY}:{PREVIOUS_SHA}", state["hooks"][0])

    def test_rollback_not_restored_is_reported(self):
        def handler(request, method):
            if request.path.startswith("/deploy-hook"):
                reply(request, 200, {"deploy": {"id": "rollback-deploy"}})
            elif request.path == "/health/live":
                reply(request, 200, {"status": "ok"})
            elif request.path == "/health/ready":
                reply(request, 200, ready(NEW_SHA))
            elif request.path.startswith("/v1/slots"):
                reply(request, 200, {"slots": []})

        with fake_server(handler) as base:
            with self.assertRaises(deploy_check.DeployError) as raised:
                deploy_check.verify_deploy(
                    base,
                    NEW_SHA,
                    PREVIOUS_SHA,
                    IMAGE_REPOSITORY,
                    f"{base}/deploy-hook",
                    timeout=0.05,
                    interval=0.01,
                    emit=lambda _: None,
                )

        message = str(raised.exception)
        self.assertIn("rollback", message)
        self.assertIn("did not become ready", message)

    def test_missing_deploy_hook_is_rejected_before_waiting(self):
        with self.assertRaises(deploy_check.DeployError):
            deploy_check.verify_deploy(
                "http://127.0.0.1:1",
                NEW_SHA,
                PREVIOUS_SHA,
                IMAGE_REPOSITORY,
                "",
                timeout=0,
                emit=lambda _: None,
            )


if __name__ == "__main__":
    unittest.main()
