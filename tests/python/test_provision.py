import subprocess
import sys
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))

from observability import provision  # noqa: E402


class FakeClient:
    def __init__(self, existing):
        self.existing = list(existing)
        self.calls = []

    def call(self, method, path, body=None, base=None, token=None, allow_404=False):
        self.calls.append((method, path))
        if method == "GET":
            return list(self.existing)
        return None


class PruneStaleAlertRulesTests(unittest.TestCase):
    def test_removes_only_stale_rules_in_the_managed_folder(self):
        client = FakeClient([
            {"uid": "clinic-api-availability-fast-burn", "folderUID": "clinic-booking"},
            {"uid": "old-capacity-rule", "folderUID": "clinic-booking"},
            {"uid": "other-folder-rule", "folderUID": "some-other-folder"},
            {"uid": "old-folder-uid-rule", "folderUid": "clinic-booking"},
        ])

        pruned = provision.prune_stale_alert_rules(
            client,
            [{"uid": "clinic-api-availability-fast-burn"}],
            "clinic-booking",
        )

        self.assertEqual(pruned, ["old-capacity-rule", "old-folder-uid-rule"])
        self.assertEqual(
            client.calls,
            [
                ("GET", "/api/v1/provisioning/alert-rules"),
                ("DELETE", "/api/v1/provisioning/alert-rules/old-capacity-rule"),
                ("DELETE", "/api/v1/provisioning/alert-rules/old-folder-uid-rule"),
            ],
        )

    def test_no_stale_rules_makes_no_delete_calls(self):
        client = FakeClient([
            {"uid": "clinic-api-availability-fast-burn", "folderUID": "clinic-booking"},
        ])

        pruned = provision.prune_stale_alert_rules(
            client,
            [{"uid": "clinic-api-availability-fast-burn"}],
            "clinic-booking",
        )

        self.assertEqual(pruned, [])
        self.assertEqual(client.calls, [("GET", "/api/v1/provisioning/alert-rules")])

    def test_dry_run_plan_reports_prune_mode(self):
        result = subprocess.run(
            [sys.executable, "observability/provision.py", "--dry-run", "--prune-stale"],
            cwd=ROOT,
            capture_output=True,
            text=True,
            check=False,
        )

        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("prune stale alert rules: enabled", result.stdout)
        self.assertIn("alert hygiene: pass", result.stdout)


if __name__ == "__main__":
    unittest.main()
