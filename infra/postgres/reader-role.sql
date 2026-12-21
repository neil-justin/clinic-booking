-- Creates or updates clinic_reader, a login that can read every table in the public
-- schema and write none. Run as the database owner:
--   psql "$DATABASE_URL" -v reader_password='...' -v database_name='...' -f reader-role.sql
SELECT format('CREATE ROLE clinic_reader LOGIN PASSWORD %L', :'reader_password')
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'clinic_reader')
\gexec

SELECT format('ALTER ROLE clinic_reader WITH LOGIN PASSWORD %L', :'reader_password')
\gexec

ALTER ROLE clinic_reader NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT;
GRANT CONNECT ON DATABASE :"database_name" TO clinic_reader;
GRANT USAGE ON SCHEMA public TO clinic_reader;
GRANT SELECT ON ALL TABLES IN SCHEMA public TO clinic_reader;
GRANT SELECT ON ALL SEQUENCES IN SCHEMA public TO clinic_reader;
ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT ON TABLES TO clinic_reader;
ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT ON SEQUENCES TO clinic_reader;
REVOKE INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER
    ON ALL TABLES IN SCHEMA public FROM clinic_reader;
