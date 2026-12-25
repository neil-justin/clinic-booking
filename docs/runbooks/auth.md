# Auth, revocation, and login throttling

Use this when a token needs to be invalidated or a login flood is reported.

## Tokens

- Login: `POST /v1/auth/token` with `{ "email", "password" }`. The response carries a
  short-lived HMAC bearer token (`Auth:TokenLifetimeMinutes`, default 60 minutes).
- Login tokens include a `ver` claim equal to `Users.TokenVersion`. On every validated
  token the API reads the user's current version; a mismatch returns `401` with
  `unauthenticated`.
- Tokens issued before versioning existed have no `ver` claim and stay valid until they
  expire.

## Revoke

A signed-in user can invalidate all of their tokens immediately:

```bash
curl -i -X POST "$BASE_URL/v1/auth/revoke" -H "Authorization: Bearer $TOKEN"
```

Expected: `204 No Content`; the token and any earlier tokens for that user return `401`.
Logging in again issues a token with the incremented version.

To revoke from SQL during an incident, increment `"TokenVersion"` for the user row. There
is no unaudited admin endpoint for revoking another account.

## Brute-force throttle

`POST /v1/auth/token` counts attempts per normalized email in a fixed window through the
shared Redis limiter, falling back to an in-process window when Redis is unavailable.
Above the limit the endpoint returns `429` with `Retry-After` and problem code
`login_rate_limited`, even when the password is correct.

| Setting | Default | Effect |
| --- | --- | --- |
| `Auth:LoginRateLimit:Enabled` | `true` | turn the per-email login window on or off |
| `Auth:LoginRateLimit:PermitLimit` | `10` | attempts allowed per email per window |
| `Auth:LoginRateLimit:WindowSeconds` | `60` | window length |

The general request rate limit still applies per caller IP.

## Verify

```bash
dotnet test tests/ClinicApi.IntegrationTests --nologo \
  --filter "FullyQualifiedName~AuthApiTests"
```
