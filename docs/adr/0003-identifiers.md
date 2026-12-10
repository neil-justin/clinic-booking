# 3. Identifiers: UUIDv7

- Status: accepted
- Date: 2026-12-10

## Context

Every table uses a `Guid` primary key (`uuid` in Postgres). The database stores them,
but something has to create them. The choice affects insert locality, sort order and
how much a key reveals.

## Decision

Create identifiers in one place, `ClinicId.New()`, as UUIDv7. UUIDv7 puts a 48-bit
millisecond timestamp first and 74 random bits after it, so values sort by creation time
while staying unguessable.

## Alternatives considered

- **UUIDv4.** 122 random bits. Unique, but inserts land at random points in a B-tree,
  which causes page splits and makes `ORDER BY id` meaningless.
- **Snowflake.** 64-bit: timestamp, machine id and sequence. Smaller and ordered, but
  requires coordinated machine ids and clock discipline, and it exposes sequencing. The
  benefit over UUIDv7 does not pay for that coordination here.
- **Database-generated integer identity.** Compact and ordered, but guessable, leaks
  volume, and requires a round trip before the key exists.

## Consequences

- New rows append near the end of the index instead of scattering, so inserts stay
  cheaper as tables grow.
- Sorting by `id` sorts by creation time, which is useful for keyset pagination later.
- The creation time is visible in the identifier. That is acceptable here; identifiers
  are not secrets.
- Two identifiers created in the same millisecond are ordered randomly within that
  millisecond. Do not use `id` as the only ordering for a strict sequence.
- The identifier is generated in the application, so it exists before the insert and can
  be returned without a database round trip.
- Keys stay 16 bytes; the format is not smaller than v4.
