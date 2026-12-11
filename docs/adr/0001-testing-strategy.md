# 1. Testing strategy

- Status: accepted
- Date: 2026-12-10

## Context

The service is a clinic appointment API. Today it is a domain library with no HTTP
layer and no database; it will gain both, in production. The suite must stay fast enough to
run on every push while still proving the database contract and the booking journey.

## Decision

Tests are chosen by the lowest level that can catch the failure.

- **Unit** — pure rules with no I/O, for example `SlotSearch.ForDate`. Runs on every
  push. No mocks of project types.
- **Integration** — our code against a real Postgres in a container via Testcontainers.
  No in-memory provider: it cannot enforce Postgres constraints. Added with the first
  database-backed rule, one test per query or schema contract a unit test cannot prove.
  Runs on every push in its own CI job.
- **End-to-end** — HTTP against a running API and containerised database. Booking
  critical paths only, such as search then book. Runs on pull requests, not every push.

Mocking stops at boundaries the project does not own: clock, network, payment. Project
types are used for real.

One test project for now (`tests/ClinicApi.Tests`). It splits into `ClinicApi.UnitTests`
and `ClinicApi.IntegrationTests` when the first integration test is written, so the
solution carries no empty projects.

## Consequences

- A failure points at one layer: rule (unit), persistence contract (integration), or
  wiring (e2e).
- Testcontainers is not a dependency yet. Adding it before there is a query to test
  would add weight without evidence.
- Integration and end-to-end tests need Docker locally. CI already provides it.
- The suite stays fast because I/O tests remain the minority.
