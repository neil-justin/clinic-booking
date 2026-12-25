import json
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]


def lint(migrations: Path) -> subprocess.CompletedProcess:
    return subprocess.run(
        [sys.executable, ".github/scripts/lint-migrations.py", "--migrations-dir", str(migrations)],
        cwd=ROOT,
        capture_output=True,
        text=True,
        check=False,
    )


class MigrationLintTests(unittest.TestCase):
    def test_repository_migrations_pass(self):
        result = subprocess.run(
            [sys.executable, ".github/scripts/lint-migrations.py"],
            cwd=ROOT,
            capture_output=True,
            text=True,
            check=False,
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn("migration lint: pass", result.stdout)

    def test_drop_column_in_up_is_rejected(self):
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / "20260101000000_DropEmail.cs"
            path.write_text(
                """public partial class DropEmail : Migration
                {
                    protected override void Up(MigrationBuilder migrationBuilder)
                    {
                        migrationBuilder.DropColumn(name: "Email", table: "Patients");
                    }
                    protected override void Down(MigrationBuilder migrationBuilder) { }
                }""",
                encoding="utf-8",
            )
            result = lint(Path(temp))
        self.assertEqual(result.returncode, 1)
        self.assertIn("DropColumn", result.stdout)

    def test_drop_table_in_down_is_allowed(self):
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / "20260101000000_AddThing.cs"
            path.write_text(
                """public partial class AddThing : Migration
                {
                    protected override void Up(MigrationBuilder migrationBuilder)
                    {
                        migrationBuilder.CreateTable(name: "Things");
                    }
                    protected override void Down(MigrationBuilder migrationBuilder)
                    {
                        migrationBuilder.DropTable(name: "Things");
                    }
                }""",
                encoding="utf-8",
            )
            result = lint(Path(temp))
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_destructive_sql_is_rejected_but_legacy_cleanup_is_allowed(self):
        body = """public partial class Change : Migration
        {
            protected override void Up(MigrationBuilder migrationBuilder)
            {
                migrationBuilder.Sql("DROP TABLE \\"Bookings_legacy\\";");
                %s
            }
            protected override void Down(MigrationBuilder migrationBuilder) { }
        }"""
        allowed = body % 'migrationBuilder.Sql("ALTER TABLE \\"Doctors\\" ALTER COLUMN \\"Name\\" DROP NOT NULL;");'
        rejected = body % 'migrationBuilder.Sql("ALTER TABLE \\"Patients\\" DROP COLUMN \\"Phone\\";");'
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / "20260101000000_Change.cs"
            path.write_text(allowed, encoding="utf-8")
            self.assertEqual(lint(Path(temp)).returncode, 0)
            path.write_text(rejected, encoding="utf-8")
            result = lint(Path(temp))
            self.assertEqual(result.returncode, 1)
            self.assertIn("destructive SQL DROP COLUMN", result.stdout)


class FlagExpiryTests(unittest.TestCase):
    def run_check(self, root: Path, today: str = "2026-12-25") -> subprocess.CompletedProcess:
        return subprocess.run(
            [sys.executable, ".github/scripts/check-flag-expiry.py", "--root", str(root), "--today", today],
            cwd=ROOT,
            capture_output=True,
            text=True,
            check=False,
        )

    def write_config(self, root: Path, payload: dict) -> None:
        path = root / "src" / "ClinicApi" / "appsettings.json"
        path.parent.mkdir(parents=True)
        path.write_text(json.dumps(payload), encoding="utf-8")

    def test_repository_flags_have_future_expiry(self):
        result = subprocess.run(
            [sys.executable, ".github/scripts/check-flag-expiry.py", "--today", "2026-12-25"],
            cwd=ROOT,
            capture_output=True,
            text=True,
            check=False,
        )
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)

    def test_expired_flag_is_rejected(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            self.write_config(root, {"Features": {"Old": {"Enabled": True, "ExpiresOn": "2026-12-24"}}})
            result = self.run_check(root)
        self.assertEqual(result.returncode, 1)
        self.assertIn("expired", result.stdout)

    def test_missing_expiry_is_rejected(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            self.write_config(root, {"Features": {"NoDate": {"Enabled": True}}})
            result = self.run_check(root)
        self.assertEqual(result.returncode, 1)
        self.assertIn("missing ExpiresOn", result.stdout)

    def test_flag_expiring_today_passes(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            self.write_config(root, {"Features": {"Today": {"Enabled": True, "ExpiresOn": "2026-12-25"}}})
            result = self.run_check(root)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
