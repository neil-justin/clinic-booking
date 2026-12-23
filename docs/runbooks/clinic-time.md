# Clinic time

Use this when slot availability or timestamps look wrong near midnight or a DST change.

## Configuration

- `Clinic:TimeZone` is the clinic's IANA time zone name; it defaults to `Asia/Manila` (UTC+8, no DST). An unknown name fails startup.
- `GET /v1/slots?date=YYYY-MM-DD` and the assistant's `search_slots` date are clinic-local calendar dates, not UTC dates.
- The date maps to the half-open UTC range `[startUtc, endUtc)`. A spring-forward day is 23 hours; a fall-back day is 25 hours.
- Stored instants stay UTC (`timestamp with time zone`); local time exists only when mapping a request date or displaying a time.
- `SameDayCutoff` uses the injected clock and remains an absolute UTC cutoff.
- Cache keys include `Clinic:TimeZone`, so changing zones cannot reuse another zone's cached date response.
- Application code reads current time through `TimeProvider` (`ClinicTime.UtcNow`); tests inject a fixed clock.

## Checks

```bash
dotnet test tests/ClinicApi.Tests --filter "FullyQualifiedName~ClinicTimeTests"
dotnet test tests/ClinicApi.IntegrationTests --filter "FullyQualifiedName~SameDayCutoffTests"
```

The integration checks seed `America/New_York` dates around 2027-03-14 and 2027-11-07 and assert the returned slots cross local midnight, not UTC midnight. They also fix the injected clock to prove the `SameDayCutoff` boundary.

## Limits

- One clinic time zone per service instance; multi-tenant or per-location zones are not modeled.
- Changing `Clinic:TimeZone` changes the meaning of existing `date=` requests; clients must send the clinic-local date.
- `BookingArchive` month partitions remain UTC months.
- The runtime image must include the zoneinfo database; use the `chiseled-extra` variant, because plain chiseled omits zoneinfo and fails startup with `TimeZoneNotFoundException`.
