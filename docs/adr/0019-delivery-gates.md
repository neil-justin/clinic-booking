# 19. Delivery gates and auth hardening

- Status: accepted
- Date: 2026-12-25

## Context

The API already has unit and integration tests, CI security scans, and OpenAPI generation,
but a pull request can still change behaviour without a gate noticing. An OpenAPI schema
change can break clients silently, a hand-edited DbContext can drift from the committed
migrations, a destructive migration can ship without review, feature flags can stay on
after their rollout ends, and patient values can leak into logs. Tokens also had no
revocation path, and the login endpoint had no credential-stuffing throttle.

## Decision

- **OpenAPI breaking-change gate.** Commit the generated contract at `docs/openapi/v1.json`.
  CI starts the API in Development with migrations off, exports `/openapi/v1.json`, and
  runs a pinned `oasdiff breaking --fail-on ERR` against the baseline. Contract changes
  that intentionally break callers require updating the baseline and a version decision.
- **Migration drift and destructive lint.** CI installs a pinned `dotnet-ef` and runs
  `migrations has-pending-model-changes` against `ClinicDbContext`. A Python lint scans
  every migration `Up()` method for `DropTable`, `DropColumn`, `DeleteData`, `AlterColumn`,
  raw `DROP TABLE`/`DROP COLUMN`/`TRUNCATE`, and similar data-loss operations; drops of
  temporary `*_legacy`/`*_old`/`*_backup` staging tables stay allowed.
- **Feature flag expiry.** Flags under `Features:<name>` carry `ExpiresOn` in
  `appsettings*.json`; CI fails when it is missing, malformed, or in the past.
  `FeatureFlags.IsOn` also treats an expired or malformed expiry as off, so a stale rollout
  cannot outlive its date.
- **PII-in-logs and architecture tests.** The integration suite exercises login, booking,
  waitlist, and the notification sender, then asserts the captured log messages contain no
  patient name, email, password, or token. Unit tests keep the Domain layer free of
  infrastructure and framework references and require production code to read the clock
  through the injected `ClinicTime` provider, not `DateTime.UtcNow`.
- **Token revocation and login throttle.** `Users.TokenVersion` is included as a `ver` claim
  in login tokens and checked on every validated token; `POST /v1/auth/revoke` increments
  the caller's version so earlier tokens get `401`. Login attempts are limited per normalized
  email through the existing Redis-backed fixed-window limiter (in-process fallback),
  returning `429 login_rate_limited` with `Retry-After`.
- **Nightly workflow.** `.github/workflows/nightly.yml` is the single scheduled owner and
  runs an HTTP booking journey against a migrated API with Postgres, plus dependency, secret,
  CodeQL, and Trivy image scans. `ci.yml` runs on pull requests and pushes only.

## Alternatives considered

- **Regenerate OpenAPI on every change and compare text.** Any formatting or ordering
  change trips the check; a semantic breaking-change diff only fails on real client breaks.
- **Scan only changed migration files for destructive operations.** Misses a stale branch
  that changes an older migration and makes local runs inconsistent; scanning all `Up()`
  bodies with a narrow staging-table exception is simpler.
- **In-memory login counters.** A per-replica count is bypassed across replicas and resets
  on deploy; reusing the shared limiter matches the traffic and abuse controls already in
  place.
- **Short-lived tokens only.** Lifetime limits exposure but cannot invalidate a stolen
  session before expiry; a token version gives an immediate revocation path without a
  denylist.

## Consequences

- Pull requests carry an additional contract export, EF tool install, and migration lint
  step in the existing `lint` job; unit and integration suites cover the new tests.
- Any intentional breaking contract change needs the baseline updated in the same pull
  request.
- Verification of a versioned token costs one indexed user read; legacy tokens without a
  `ver` claim stay valid only until their existing one-hour expiry.
- Login throttling is keyed by email, so a sustained attack can block a legitimate user
  for the configured window; the general IP limit still applies at the edge.
- The contract baseline and flag expiries need occasional maintenance.

## Use of AI

- Tools/models: Command Code.
- What AI influenced: drafting the gate scripts, workflow changes, token versioning,
  login throttle, tests, and this record.
- Human verification: `dotnet format`, warnings-as-error build, unit tests, targeted
  integration tests, Python tests, OpenAPI export/diff, EF drift check, and migration
  lint were run locally; repository owner review is pending.

## When to revisit

- A second API version or client generation flow requires contract baselines per version.
- Flag count or rollout cadence makes static expiry dates impractical.
- Token traffic or revocation frequency justifies checking versions in Redis instead of
  Postgres.
