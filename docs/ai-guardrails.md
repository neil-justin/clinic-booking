# AI agent guardrails

Project guardrails for OpenCode live in:

- `.opencode/opencode.jsonc`: denied reads and edits for config and secret files.
- `.opencode/plugins/index.js`: local pre-tool audit log and hard blocks for protected
  config-file writes.
- `.opencode/agents/`: `behavior-tester` (tests only) and `reviewer` (read-only).
- `AGENTS.md`: working rules and stop conditions.

Project config is loaded when OpenCode starts in this directory or below. Launch it
from the repository root so the guardrails apply. The outer
`clinic-appointment/` directory, which also contains the private tutor material,
does not load this config.

## What is blocked or asked

- Reads/edits are denied for `.env*`, `.neon`, Terraform state/tfvars, keys and
  certificates, secret directories, home credential directories, and `.opencode/**`.
- Everything else is allowed by default: shell commands, infrastructure/CI/docs
  edits, web access, external directories, subagents, and configured MCP servers.
  The `behavior-tester` and `reviewer` agent files keep their own narrower scopes.
- The plugin mirrors the protected-write blocks and appends tool audit records to
  `.opencode/audit.log` (gitignored). It logs tool name, agent, session, shell
  command, or edited path — not file contents. Delete or rotate the file locally
  when it is no longer needed; it is not an organization-managed log.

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
