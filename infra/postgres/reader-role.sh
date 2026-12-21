#!/bin/sh
# Local Compose entrypoint: create the read-only login before the API starts.
set -eu

psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" \
    -v reader_password="${CLINIC_READER_PASSWORD:-clinic_reader}" \
    -v database_name="$POSTGRES_DB" \
    -f /opt/clinic/reader-role.sql
