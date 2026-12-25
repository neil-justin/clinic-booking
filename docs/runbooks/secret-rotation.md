# Secret rotation

Use this when a credential is exposed or on a regular schedule. This is the manual interim
procedure; see **Cadence and record** and **Overlap and downtime** for its limits. Never
paste a secret into the repo, an issue, a log, or a chat. Rotate in the source system, then
update the consumer.

## Where the secrets live

| Secret | Source of truth | Consumer |
| --- | --- | --- |
| `ConnectionStrings__Clinic` | Neon role password | Render env var; migrations and writes through `ClinicDbContext` |
| `ConnectionStrings__ClinicReadOnly` | Neon `clinic_reader` role password | Render env var; every read through `ClinicReadDbContext`: `GET /v1/slots`, `POST /v1/auth/token`, `GET /v1/bookings/{id}`, assistant lookups |
| `Auth__SigningKey` | random 32+ byte value | Render env var, signs bearer tokens |
| `Groq__ApiKey` | Groq console | Render env var |
| `OTEL_EXPORTER_OTLP_HEADERS` | Grafana Cloud token | Render env var |
| `RENDER_DEPLOY_HOOK` | Render deploy hook | GitHub Actions secret |
| `PG_CONN_STR`, `RENDER_API_KEY`, `TF_GITHUB_TOKEN` | Neon, Render, GitHub | GitHub Actions secrets for Terraform |

Local defaults in `compose.yaml` and `appsettings.json` are development values only.

There are two live environments. Do every rotation on staging first, verify, then repeat on
production with fresh values.

| Environment | Neon branch | Render service |
| --- | --- | --- |
| Staging | `staging` | `clinic-booking-api-staging` |
| Production | `production` | `clinic-booking-api` |

Neon roles belong to one branch, so `clinic_reader` must be created or rotated on each
branch. Render environment variables belong to one service, so each service needs its own
values.

## Cadence and record

Pick one owner and a calendar schedule, for example every 90 days, and rotate immediately
after a suspected exposure or a staff change. Nothing in the code enforces the schedule; the
reminder and the record are the control.

Keep a log in the change or incident record. Never put a secret value in it.

| Date (UTC) | Secret | Rotated by | Old value rejected (evidence) | Notes |
| --- | --- | --- | --- | --- |
| YYYY-MM-DD | e.g. `Auth__SigningKey` | name | old token returns `401` | scheduled |

## Overlap and downtime

With one login per database role and one signing key, rotation is **not** zero-downtime.
Changing the database password can fail requests until Render finishes redeploying the
service with the new value. Rotating `Auth__SigningKey` signs every existing user out.

To avoid that later:

- **Database password:** create a temporary role with the same grants, deploy the app with
  the temporary login, verify it, then revoke the old role. For `clinic_reader` this is a
  second read-only login. For the owner role, keep schema ownership straight.
- **Signing key:** use a key ring with a key ID (`kid`). Sign with the new key while still
  accepting tokens signed by the old one until they expire.

Neither overlap mechanism is built here. For now, rotate outside peak traffic and accept
one short failure window or a forced sign-in.

## Rotate the database password

1. In the Neon Console (<https://console.neon.tech>), select project
   `clinic-booking-db` and the branch (`production` or `staging`) from the branch menu at
   the top of the sidebar.
2. Under **Postgres database → Roles**, open the owner role's menu and choose **Reset
   password**, then **Reset**. Copy the new password from the dialog.
3. Click **Connect**, choose the same branch, database `neondb`, and the owner role, with
   **Connection pooling** off. Copy the new connection string.
4. In the Render Dashboard (<https://dashboard.render.com>), select the service
   (`clinic-booking-api` or `clinic-booking-api-staging`). Open **Environment**, click
   **Edit**, replace `ConnectionStrings__Clinic`, and choose **Save and deploy**.
5. In **Events**, wait for the deploy to be live. In **Logs**, check for `28P01` (password
   authentication failed) and confirm `/health/ready` and `GET /v1/slots?date=<tomorrow>` return
   `200`.
6. Prove the old password is dead: try `psql` with the old string; it must fail with
   `28P01`. Never record the new string in the repo.

Rotate `ConnectionStrings__ClinicReadOnly` the same way on each branch. Run the role file
as the branch owner with the new reader password first:

```bash
psql "$NEON_OWNER_URL" \
  -v reader_password="$NEW_READER_PASSWORD" \
  -v database_name=neondb \
  -f infra/postgres/reader-role.sql
```

Then set `ConnectionStrings__ClinicReadOnly` on that environment's Render service with the
reader login and choose **Save and deploy**. A missing value logs
`ConnectionStrings:ClinicReadOnly is not configured; using the writer login.` after the
first read request; check **Logs** after calling `/v1/slots`.

## Rotate the token signing key

1. Save a token issued by the old key if a test login exists in that environment. If not,
   create a temporary account, then delete it after the check.
2. Generate a new key for this environment of at least 32 bytes. Keep it out of shell
   history if the machine is shared.
3. In Render, open **Environment**, click **Edit**, replace `Auth__SigningKey`, and choose
   **Save and deploy**. The service redeploys immediately; this is not gated by the GitHub
   `production` approval.
4. Every token issued with the old key now returns `401`. Sign in again with
   `POST /v1/auth/token` and confirm the new token reaches a protected route.
5. Token lifetime is 60 minutes by default, so clients still holding an old token must
   sign in again. That is the intended effect of rotating the signing key.

## When to adopt a secrets manager

A secrets manager such as Infisical or Vault stores secrets centrally, controls who can
read them, keeps an audit trail, and can run scheduled rotation. Infisical supports
automatic PostgreSQL credential rotation. It does not replace the database role split or
the old-value checks: Postgres still enforces what each login can do.

Adopt one when there are several services or environments, more than one operator, or an
audit and approval requirement that a Render dashboard plus a runbook cannot satisfy. It
also adds an external dependency and a bootstrap identity, because the app or CI still
needs a credential to reach the secret manager. This single-service deployment keeps the
Render env vars and manual runbook for now.

## Local drill

The same steps run against Compose with `AUTH_SIGNING_KEY` and `CLINIC_DB_PASSWORD` set in
`.env.local`. `docker compose up -d --force-recreate api` restarts the API with the new
values. The change record captures one run of this drill.
