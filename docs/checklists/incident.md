# Incident response checklist

Use when AI misuse, credential leakage, suspicious agent activity, an unapproved
MCP/integration, a harmful AI-generated change, or a possible personal-data
incident occurs or is suspected. The repository owner is incident commander; if
employer or third-party data may be involved, notify the employer's security and
legal contacts too.

## Immediate action

- [ ] Stop the AI tool/session and any running agent work.
- [ ] Suspend affected accounts, API keys, tokens, and external integrations.
- [ ] Preserve evidence: do not delete or alter sessions, prompts, outputs, logs,
      `.opencode/audit.log`, CI logs, or git history.
- [ ] Disconnect any affected external integration or MCP server.

## Assess and notify

- [ ] Identify what leaked: code, credentials, personal data, production data, or
      only public information.
- [ ] If employer/org information is involved, report through that organization's
      incident procedure.
- [ ] If personal data or a reportable event is confirmed, consult the relevant
      privacy/legal process before notifying affected people.
- [ ] For an exposed cloud-service secret, request provider investigation/reporting.

## Contain and rotate

- [ ] Rotate every potentially exposed credential, including:
  - GitHub tokens (`RELEASE_PLEASE_TOKEN`, `TF_GITHUB_TOKEN`, personal tokens)
  - Neon database credentials and `.env.local`/`.neon` values
  - Render API key and `RENDER_DEPLOY_HOOK`
  - Groq API key (`GROQ_API_KEY`)
  - Grafana/observability tokens and AWS lab credentials
  - OpenCode credentials and global MCP tokens (`~/.config/opencode/*`)
- [ ] Revoke unnecessary sessions, deploy hooks, and registry access.
- [ ] Check CI artefacts, GHCR packages, and production/staging for unauthorized changes.
- [ ] If a secret was committed, rotate first; rewriting history does not undo exposure.

## Investigate and recover

- [ ] Review git history, CI runs, provider logs, OpenCode sessions, and
      `.opencode/audit.log` for scope and entry point.
- [ ] Fix the root cause, add or update guardrails/tests, and verify with CI.
- [ ] Resume AI use or deploy only after the fix is confirmed and the owner agrees.
- [ ] Record the incident, cause, actions, and follow-up in `docs/ai-use.md` or a
      linked postmortem; update ADRs/runbooks/guardrails as needed.
