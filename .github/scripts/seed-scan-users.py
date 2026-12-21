#!/usr/bin/env python3
"""Create disposable patient and staff scan accounts and print SQL with PBKDF2 hashes."""

import argparse
import base64
import hashlib
import secrets
from pathlib import Path

ITERATIONS = 100_000
PATIENT_ID = "33333333-3333-3333-3333-333333333333"
PATIENT_EMAIL = "scan-patient@example.test"
STAFF_ID = "44444444-4444-4444-4444-444444444444"
STAFF_EMAIL = "scan-staff@example.test"


def hash_password(password: str) -> str:
    salt = secrets.token_bytes(16)
    digest = hashlib.pbkdf2_hmac("sha256", password.encode(), salt, ITERATIONS, dklen=32)
    return (
        f"pbkdf2-sha256${ITERATIONS}$"
        f"{base64.b64encode(salt).decode()}$"
        f"{base64.b64encode(digest).decode()}"
    )


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--sql", default="-", help="SQL output path, or - for stdout")
    parser.add_argument("--env-file", help="append scan credentials to this file")
    args = parser.parse_args()

    patient_password = secrets.token_urlsafe(24)
    staff_password = secrets.token_urlsafe(24)
    sql = f"""INSERT INTO "Patients" ("Id", "Name", "Email")
VALUES ('{PATIENT_ID}', 'Scan Patient', '{PATIENT_EMAIL}')
ON CONFLICT ("Id") DO NOTHING;

INSERT INTO "Users" ("Id", "Email", "Role", "PatientId", "PasswordHash")
VALUES
  ('{PATIENT_ID}', '{PATIENT_EMAIL}', 'patient', '{PATIENT_ID}', '{hash_password(patient_password)}'),
  ('{STAFF_ID}', '{STAFF_EMAIL}', 'staff', NULL, '{hash_password(staff_password)}')
ON CONFLICT ("Id") DO UPDATE SET
  "Email" = EXCLUDED."Email",
  "Role" = EXCLUDED."Role",
  "PatientId" = EXCLUDED."PatientId",
  "PasswordHash" = EXCLUDED."PasswordHash";
"""
    if args.sql == "-":
        print(sql)
    else:
        Path(args.sql).write_text(sql, encoding="utf-8")

    if args.env_file:
        with open(args.env_file, "a", encoding="utf-8") as handle:
            handle.write(f"SCAN_PATIENT_EMAIL={PATIENT_EMAIL}\n")
            handle.write(f"SCAN_PATIENT_PASSWORD={patient_password}\n")
            handle.write(f"SCAN_STAFF_EMAIL={STAFF_EMAIL}\n")
            handle.write(f"SCAN_STAFF_PASSWORD={staff_password}\n")


if __name__ == "__main__":
    main()
