# Slot search cache

Use this when slot-search latency or cache behaviour changes. The cache is best-effort: Postgres
remains the source of truth.

## Keys and configuration

| Key or setting | Meaning |
| --- | --- |
| `clinic:slots:search:<zone>:<date>:<doctor|all>:<page>:<pageSize>` | one cached response body, ETag, version, and fetch time; date is clinic-local |
| `clinic:slots:version` | global slot version, incremented after booking, cancellation, or slot creation |
| `ConnectionStrings:Redis` | Redis URL (`redis://` or `rediss://`, including password) or `host:port,password=...`; missing or failing Redis means bypass |
| `Cache:Enabled` | false turns the cache off for reads |
| `Cache:FreshSeconds` | age under which an entry is served as `HIT` (default 5) |
| `Cache:StaleSeconds` | Redis expiry and stale window (default 60) |

`compose.yaml` starts a local `redis:7.4-alpine` service and passes
`ConnectionStrings__Redis=redis:6379`. For the live path use Layerbase's free Redis plan: it
provides two databases on one account, so create one for staging and one for production. Put each
database's `rediss://` TLS URL in that Render service's `ConnectionStrings__Redis` variable:
`clinic-booking-api-staging` gets the staging URL, `clinic-booking-api` gets the production URL.
`render.yaml` declares `ConnectionStrings__Redis` with `sync: false`. Layerbase free databases
sleep after 15 minutes idle and archive after 14 days idle (7 if never connected); waking or
restoring makes the next read slower or a cache miss.

## Response headers

- `ETag` is a strong SHA-256 hash of the response body. Send `If-None-Match` to get `304`.
- `X-Slot-Version` is the version that produced the response. Send it as `minVersion` on the next
  slot search after a write to require a response at or above that version.
- `X-Cache` is `HIT`, `STALE`, `MISS`, or `BYPASS`.
- `Cache-Control` advertises `max-age` and `stale-while-revalidate` matching the settings.
- `CDN-Cache-Control` uses a shorter edge policy (`public, max-age=5`, no
  `stale-while-revalidate`) so an edge entry cannot outlive a Redis version bump by more than the
  fresh window; other `/v1` responses send `Cache-Control: no-store` and no edge cache header.
- Successful public GET/HEAD responses compress with Brotli or gzip when `Accept-Encoding`
  allows it and send `Vary: Accept-Encoding`; authenticated responses stay uncompressed.

Booking, cancellation, and slot creation return `X-Slot-Version` with the new version. A cached
entry from an older version is never served; a global version bump invalidates every cached
search key logically, and old keys expire by `Cache:StaleSeconds`.

## Refresh and failure behaviour

- Fresh entry: return it immediately.
- Stale entry: return it immediately with `X-Cache: STALE`, then refresh once in the background.
- Cold key: one in-process task loads Postgres; concurrent callers for the same key wait for that
  task. The `clinic.slotsearch.db_loads` counter records one database load.
- Redis unavailable or `Cache:Enabled=false`: query Postgres directly with `X-Cache: BYPASS`.
- `SameDayCutoff` flag on: bypass the cache because the cutoff depends on the current time from the injected clock.
- `Clinic:TimeZone` is part of the key: a local date in one time zone never reads another zone's cached response.
- Redis flush or restart: version resets and old entries vanish; the next read reloads from
  Postgres. Version is not durable across Redis loss.

## Cloudflare edge

The public edge is a Cloudflare Worker config in `cloudflare/wrangler.jsonc`, deployed on the
free `workers.dev` subdomain at `https://clinicq-api-edge.clinicq.workers.dev`. It forwards to
`https://clinic-booking-api-q5yu.onrender.com`, caches only successful GET/HEAD `/v1/slots`
responses, and forces `Cache-Control: no-store` on every other response so Workers Cache cannot
store health, docs, auth, or booking traffic.

Workers Cache is enabled in Wrangler and honours `CDN-Cache-Control`. The edge fresh window is
`max-age=5` with no `stale-while-revalidate`, so a Redis version bump is not hidden longer than
the fresh window. `Vary: Accept-Encoding` keeps Brotli and gzip variants separate.

Check both cache layers: `Cf-Cache-Status` is `MISS` then `HIT` on public slot search and
`BYPASS` on another route, while `X-Cache` reports the origin Redis result (`HIT`, `STALE`,
`MISS`, or `BYPASS`).

Deploy and test the edge:

```bash
node --test cloudflare/worker.test.mjs
npx wrangler@latest deploy --config cloudflare/wrangler.jsonc
```

## Limits

- A write invalidates all slot-search dates, not only the booked date.
- Single-flight is per API process; two replicas can each load the same cold key once.
- The cache stores availability responses, not patient data. Do not put patient-specific search
  or booking responses in this key space.
- The Cloudflare Worker cache holds public slot-search responses for at most 5 seconds; a write's
  Redis version bump is not pushed to an already cached edge entry. See
  [traffic-limits.md](traffic-limits.md) for the Redis-backed rate and concurrency limits.
