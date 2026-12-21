# Slot search cache

Use this when slot-search latency or cache behaviour changes. The cache is best-effort: Postgres
remains the source of truth.

## Keys and configuration

| Key or setting | Meaning |
| --- | --- |
| `[<prefix>:]<clinic:slots:search:<date>:<doctor|all>:<page>:<pageSize>>` | one cached response body, ETag, version, and fetch time |
| `[<prefix>:]<clinic:slots:version>` | global slot version, incremented after booking, cancellation, or slot creation |
| `ConnectionStrings:Redis` | Redis URL (`redis://` or `rediss://`, including password) or `host:port,password=...`; missing or failing Redis means bypass |
| `Cache:Enabled` | false turns the cache off for reads |
| `Cache:FreshSeconds` | age under which an entry is served as `HIT` (default 5) |
| `Cache:StaleSeconds` | Redis expiry and stale window (default 60) |
| `Cache:KeyPrefix` | optional namespace prefix, for example `staging` or `prod`; empty by default |

`compose.yaml` starts a local `redis:7.4-alpine` service and passes
`ConnectionStrings__Redis=redis:6379`. Render allows one free Key Value instance per account, so
use one shared instance for staging and production and give each service its own
`Cache__KeyPrefix`: `staging` on `clinic-booking-api-staging`, `prod` on `clinic-booking-api`.
Put the Key Value internal URL in both services' `ConnectionStrings__Redis` variable. If no
internal URL is shown, use the external URL, which starts with `rediss://`. `render.yaml` declares
`ConnectionStrings__Redis` with `sync: false`; add `Cache__KeyPrefix` in the dashboard or as a
plain `render.yaml` value per service.

## Response headers

- `ETag` is a strong SHA-256 hash of the response body. Send `If-None-Match` to get `304`.
- `X-Slot-Version` is the version that produced the response. Send it as `minVersion` on the next
  slot search after a write to require a response at or above that version.
- `X-Cache` is `HIT`, `STALE`, `MISS`, or `BYPASS`.
- `Cache-Control` advertises `max-age` and `stale-while-revalidate` matching the settings.

Booking, cancellation, and slot creation return `X-Slot-Version` with the new version. A cached
entry from an older version is never served; a global version bump invalidates every cached
search key logically, and old keys expire by `Cache:StaleSeconds`.

## Refresh and failure behaviour

- Fresh entry: return it immediately.
- Stale entry: return it immediately with `X-Cache: STALE`, then refresh once in the background.
- Cold key: one in-process task loads Postgres; concurrent callers for the same key wait for that
  task. The `clinic.slotsearch.db_loads` counter records one database load.
- Redis unavailable or `Cache:Enabled=false`: query Postgres directly with `X-Cache: BYPASS`.
- `SameDayCutoff` flag on: bypass the cache because the cutoff depends on current UTC time.
- Redis flush or restart: version resets and old entries vanish; the next read reloads from
  Postgres. Version is not durable across Redis loss.

## Limits

- A write invalidates all slot-search dates, not only the booked date.
- Single-flight is per API process; two replicas can each load the same cold key once.
- The cache stores availability responses, not patient data. Do not put patient-specific search
  or booking responses in this key space.
- Edge/CDN caching is `m12l3`; Redis-backed rate limiting is `m12l4`.
