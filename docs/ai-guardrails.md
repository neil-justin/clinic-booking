# AI agent guardrails

Project guardrails for OpenCode live in:

- `.opencode/opencode.jsonc`: permissions, subagent allowlist, MCP restrictions.
- `.opencode/plugins/index.js`: local pre-tool audit log and hard blocks for
  destructive/deploy/secret-read shell commands and protected file writes.
- `.opencode/agents/`: `behavior-tester` (tests only) and `reviewer` (read-only).
- `AGENTS.md`: working rules and stop conditions.

Project config is loaded when OpenCode starts in this directory or below. Launch it
from the repository root so the guardrails apply. The outer
`clinic-appointment/` directory, which also contains the private tutor material,
does not load this config.

## What is blocked or asked

- Reads/edits denied for `.env*`, `.neon`, Terraform state/tfvars, keys/certificates,
  secret directories, and home credential directories.
- Edits denied for `.opencode/**`; edits to `.github/**`, `.gitleaks.toml`,
  `.netconfig`, `infra/**`, `terraform/**`, `render.yaml`, `Dockerfile`,
  `compose.yaml`, migrations, project files, and lock files ask for approval.
- Shell defaults to `ask`; safe local commands (`dotnet build/test/format/restore`,
  read-only git inspection) are allowed.
- Shell denies git push, destructive git/reset/clean, recursive delete,
  `curl`/`wget`, Terraform apply/destroy, mutating kubectl, CloudFormation
  deploy/delete, Docker push, secret-file reads, and `printenv`.
- Web fetch/search and external directories ask.
- Only `behavior-tester` and `reviewer` subagents are allowed.
- MCP: `context7_*` is allowed; `tutor_*` and known non-repo servers are denied.

The plugin mirrors the dangerous-command and protected-write blocks and appends
tool audit records to `.opencode/audit.log` (gitignored). It logs tool name, agent,
session, shell command, or edited path — not file contents. Delete or rotate the
file locally when it is no longer needed; it is not an organization-managed log.

## Limits

OpenCode does **not** sandbox the agent. Permissions and the plugin are UX
guardrails and may be bypassed by shell tricks or by starting OpenCode outside the
repository. They are not a security boundary.

- For real isolation, run OpenCode inside a Docker container or VM with only the
  repository mounted and no production credentials.
- `.env.local` exists on this machine with database connection values; keep
  production credentials out of local development and rotate anything exposed.
- Do not enable new MCP servers on the global config without reviewing their
  permissions and data destination.
- Do not disable hooks, permissions, or the plugin to get a task done. Change the
  rule deliberately in a human-reviewed commit.
