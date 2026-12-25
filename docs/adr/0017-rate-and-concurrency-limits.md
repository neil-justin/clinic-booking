# 17. Rate and concurrency limits shared through Redis

- Status: accepted
- Date: 2026-12-25

## Context

The assistant request limiter used fixed windows held in process memory. With N replicas a
caller got N windows, and a deploy reset them. The API also had no cap on concurrent
requests: a burst of slow calls could fill every database pool and request thread until
callers timed out with `504` instead of being turned away early. Limits need to be cheap
enough to run on every `/v1` request and shared by every replica.

## Decision

- Apply rate limits and a concurrency limit to every `/v1` request in
  `TrafficLimitMiddleware`, after authentication and before authorization. Callers are keyed
  by the authenticated `sub` claim, falling back to the remote address. Anonymous `GET` or
  `HEAD` `/v1/slots` requests are exempt from the general rate limit because Render provides
  no trusted forwarded-header proxy address and every public caller would share one bucket;
  the concurrency limit and edge cache still apply, and authenticated slot-search callers
  keep their per-subject limit.
- Rate limits are fixed windows. The general API policy is `Traffic:RateLimit` (default 600
  requests per 60 seconds); the assistant endpoint keeps its own `Assistant:RateLimit` policy
  (default 10 per 60 seconds) so its limit stays separate. Redis increments the counter and
  sets the window expiry in one Lua script. A rejected request gets `429`, `Retry-After`, and
  problem code `rate_limited` or `assistant_rate_limited`.
- The concurrency limit is a Redis sorted set of in-flight leases scored by expiry. One Lua
  script removes expired leases and admits a request only when fewer than
  `Traffic:Concurrency:PermitLimit` leases are live (default 64). Each request gets a random
  token with a `Traffic:Concurrency:LeaseSeconds` expiry (default 35 seconds, longer than the
  assistant request deadline). Releasing the request removes the token; a crashed process
  leaves a lease that expires on its own.
- Requests over the concurrency limit wait in a bounded queue: at most
  `Traffic:Concurrency:QueueLimit` waiters per instance (default 16), each for at most
  `Traffic:Concurrency:QueueTimeoutMs` (default 2000 ms), polling Redis every `PollMs`
  (default 25 ms). A full queue or an expired wait returns `503` with `Retry-After: 1` and
  problem code `server_busy`.
- When Redis is not configured or returns a Redis error, both limiters fall back to
  process-memory fixed windows and a local semaphore. Limits then apply per replica, which
  matches the existing optional-cache posture for Redis.
- Kong stays optional and is not deployed on the live path; an edge configuration can
  enforce the same public limit once a gateway exists in front of the API.

## Alternatives considered

- **ASP.NET Core's built-in rate limiter.** Its fixed-window and concurrency limiters keep
  state in the process. A custom distributed store would still be needed for shared windows.
- **Postgres counters for rate limits.** Durable like the assistant token budget, but it puts
  a write on every request and makes rate limiting fail when the database is the stressed
  dependency.
- **Redis token bucket instead of fixed window.** Smoother at window boundaries, but more
  script state and no practical difference at the request limits here. The fixed window can
  allow up to twice the limit across a boundary, which is recorded below.
- **Unbounded queue or long wait.** Turns overload into client timeouts and ties up requests
  that are likely to be abandoned; a short bounded wait absorbs small bursts and sheds the
  rest.
- **Approximate counters outside a script.** Separate `INCR` and `EXPIRE` calls can leave a
  counter without a TTL if the process dies between them; the script keeps both atomic.

## Consequences

- Positive: limits count the whole service, not one replica; a deploy no longer resets the
  assistant or API window; overload returns a fast `503` with `Retry-After` instead of a
  `504` after the request deadline; the same code works with or without Redis.
- Negative: the fixed window allows a burst up to twice the limit across a window boundary;
  every `/v1` request adds one or two Redis operations, and the concurrency limit adds a
  sorted-set update plus a release script. The wait queue is bounded per instance, so N
  replicas can hold up to N × `QueueLimit` waiters. A lease left by a crashed process
  reduces capacity until its expiry.
- Unresolved items: with forwarded headers untrusted on Render, remote-address keys for
  non-public anonymous requests are the proxy socket, so those callers share one IP-based
  rate-limit key there; Kong or another edge limiter is not configured yet; rate-limit and
  concurrency counters have no dashboard or alert.

## Use of AI

- Tools/models: OpenCode / DeepSeek V4.1 Flash 1214.
- What AI influenced: drafting the Redis scripts, limiter classes, middleware wiring,
  configuration, unit and integration tests, runbook, and this record.
- Human verification: format check, warnings-as-error build, unit tests, and integration
  tests passed; repository owner review is still required before merge.

## When to revisit

- Redis becomes required for availability, or per-request Redis load shows up in latency.
- A gateway such as Kong is deployed and can enforce the same public limit at the edge.
- Traffic needs burst-tolerant shaping instead of fixed windows.
- The queue needs to be shared across replicas or the limit needs weighted per-endpoint costs.
