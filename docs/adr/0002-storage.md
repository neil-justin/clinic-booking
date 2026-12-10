# 2. Storage: relational Postgres

- Status: accepted
- Date: 2026-12-10

## Context

The service is a clinic appointment API. The access patterns that matter:

1. search open slots by doctor and UTC day, ordered by start time;
2. claim exactly one slot for one patient, exactly once;
3. list waitlist entries per patient and per doctor, joined to both;
4. later, booking history and simple counts.

The data is strongly related: patients, doctors, services, slots, bookings and waitlist
entries reference each other. Correctness rules span rows: a booking must point at an
existing slot and patient, and a slot may have at most one booking. Traffic is modest
for a single clinic and reads dominate writes.

The initial migration already implements this schema in Postgres. This record captures
why, so later changes have a baseline.

## Decision

Use PostgreSQL as the system of record, accessed with EF Core through Npgsql. Enforce
invariants in the database: foreign keys, a unique index on `Bookings.SlotId`, and UTC
timestamps.

## Alternatives considered

- **Document store (Cosmos DB).** Flexible schema is not a problem this domain has, and
  the shared entities would have to be duplicated or referenced by id. "One booking per
  slot" would rely on application code or partition-scoped unique keys, and
  cross-partition transactions are not available. The free tier is real, but
  request-unit cost for a query-heavy slot search is harder to predict.
- **Key-value store (Redis, Table Storage).** No joins and no constraints; every rule
  moves into application code.
- **SQL Server.** Capable, but licensing cost is a poor fit for a portfolio project
  where Postgres is free and open source.
- **SQLite.** Good for a single process and tests, but not the right production store
  for concurrent instances and managed backups.
- **In-memory only.** Not durable.

## Consequences

- Schema changes ship as reviewed migrations, never ad-hoc DDL.
- The unique index prevents double booking under concurrency, not just in the happy
  path.
- Joins and aggregates over bookings and waitlist are cheap; indexes for slot search
  can be added when query volume justifies them.
- Postgres-specific types such as `timestamptz` become part of the contract.
- Production on Azure Database for PostgreSQL is a paid service and is time-boxed and
  torn down outside active work; local Docker is free.
- If the data becomes document-shaped, or write volume outgrows one primary, revisit
  this decision. Keeping persistence behind EF Core limits the blast radius.
