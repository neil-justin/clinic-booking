import copy
import json
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT))

from observability import audit_alerts  # noqa: E402

REPO_SLUG = "neil-justin/clinicq"


def load_alerts():
    return json.loads((ROOT / "observability/alerts.json").read_text(encoding="utf-8"))


def load_check():
    return json.loads((ROOT / "observability/synthetic-check.json").read_text(encoding="utf-8"))


class AuditTests(unittest.TestCase):
    def test_repository_alerts_pass(self):
        self.assertEqual(
            audit_alerts.audit(ROOT, load_alerts(), load_check(), REPO_SLUG),
            [],
        )

    def test_provision_dry_run_runs_the_audit(self):
        result = subprocess.run(
            [sys.executable, "observability/provision.py", "--dry-run"],
            cwd=ROOT,
            capture_output=True,
            text=True,
            check=False,
        )
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertIn("alert hygiene: pass", result.stdout)

    def test_stale_repository_link_is_rejected(self):
        alerts = load_alerts()
        url = alerts["alert_rules"][0]["annotations"]["runbook_url"]
        alerts["alert_rules"][0]["annotations"]["runbook_url"] = url.replace("clinicq", "clinic-booking")

        errors = audit_alerts.audit(ROOT, alerts, load_check(), REPO_SLUG)

        self.assertTrue(any("stale repository" in error for error in errors))

    def test_runbook_link_needs_an_existing_anchor(self):
        alerts = load_alerts()
        url = alerts["alert_rules"][0]["annotations"]["runbook_url"]
        alerts["alert_rules"][0]["annotations"]["runbook_url"] = url.split("#", 1)[0]
        alerts["alert_rules"][1]["annotations"]["runbook_url"] = url.split("#", 1)[0] + "#missing"

        errors = audit_alerts.audit(ROOT, alerts, load_check(), REPO_SLUG)

        self.assertTrue(any("section anchor" in error for error in errors))
        self.assertTrue(any("anchor #missing" in error for error in errors))

    def test_duplicate_uid_and_query_are_rejected(self):
        alerts = load_alerts()
        alerts["alert_rules"][1]["uid"] = alerts["alert_rules"][0]["uid"]
        alerts["alert_rules"][1]["data"] = copy.deepcopy(alerts["alert_rules"][0]["data"])

        errors = audit_alerts.audit(ROOT, alerts, load_check(), REPO_SLUG)

        self.assertTrue(any("duplicate alert uid" in error for error in errors))
        self.assertTrue(any("duplicates the query and threshold" in error for error in errors))

    def test_missing_telemetry_cannot_be_silenced_on_probe_and_outbox(self):
        alerts = load_alerts()
        for rule in alerts["alert_rules"]:
            if rule["uid"] in {"clinic-api-external-uptime", "clinic-api-outbox-lag"}:
                rule["noDataState"] = "OK"

        errors = audit_alerts.audit(ROOT, alerts, load_check(), REPO_SLUG)

        self.assertEqual(
            sum("noDataState OK hides" in error for error in errors),
            2,
            errors,
        )

    def test_unrouted_alert_is_rejected(self):
        alerts = load_alerts()
        alerts["notification_policy"]["routes"][0]["receiver"] = "nobody"

        errors = audit_alerts.audit(ROOT, alerts, load_check(), REPO_SLUG)

        self.assertTrue(any("not the contact point" in error for error in errors))

    def test_alert_label_slo_must_match_configured_objective(self):
        alerts = load_alerts()
        alerts["alert_rules"][0]["labels"]["slo"] = "uptime"

        errors = audit_alerts.audit(ROOT, alerts, load_check(), REPO_SLUG)

        self.assertTrue(any("not an objective in slo.yaml" in error for error in errors))

    def test_synthetic_check_must_be_queried_by_an_alert(self):
        check = load_check()
        check["job"] = "renamed-probe"

        errors = audit_alerts.audit(ROOT, load_alerts(), check, REPO_SLUG)

        self.assertTrue(any("no alert rule queries job=" in error for error in errors))

    def test_selfhosted_runbook_link_is_audited(self):
        with tempfile.TemporaryDirectory() as temporary:
            root = Path(temporary)
            shutil.copytree(ROOT / "docs/runbooks", root / "docs/runbooks")
            (root / "observability/selfhosted").mkdir(parents=True)
            shutil.copy(
                ROOT / "observability/selfhosted/alerts.yml",
                root / "observability/selfhosted/alerts.yml",
            )
            shutil.copy(ROOT / "observability/slo.yaml", root / "observability/slo.yaml")
            alerts_file = root / "observability/alerts.json"
            alerts_file.write_text(json.dumps(load_alerts()), encoding="utf-8")
            check_file = root / "observability/synthetic-check.json"
            check_file.write_text(json.dumps(load_check()), encoding="utf-8")
            selfhosted = root / "observability/selfhosted/alerts.yml"
            selfhosted.write_text(
                selfhosted.read_text(encoding="utf-8").replace("clinicq", "clinic-booking"),
                encoding="utf-8",
            )

            errors = audit_alerts.audit(root, load_alerts(), load_check(), REPO_SLUG)

        self.assertTrue(any("selfhosted" in error and "stale repository" in error for error in errors))


if __name__ == "__main__":
    unittest.main()
