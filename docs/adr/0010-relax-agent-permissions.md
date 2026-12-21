# 10. Relax agent permissions to config-file protection only

- Status: accepted
- Date: 2026-12-21

## Context

ADR 0008 configured a broad permission list: shell defaults, allowlists, denials
for destructive commands, MCP allow/deny rules, subagent allowlists, and
external-directory prompts. The narrow shell denials blocked legitimate
background work such as the Understand-Anything post-commit updater, and most
rules duplicated OpenCode defaults. The repository still needs config and secret
files protected from agent reads and writes.

## Decision

- Keep only `read` and `edit` deny rules in `.opencode/opencode.jsonc` for
  `.env*`, `.neon`, Terraform state/tfvars, keys/certificates, `secrets/**`,
  home credential directories, and `.opencode/**`.
- Remove all allow/ask rules for shell, edits, web access, external directories,
  subagents, MCP servers, and the background updater. OpenCode's default allow
  policy applies to everything else.
- Reduce `.opencode/plugins/index.js` to audit logging plus protected
  config-file write blocks; remove shell command blocks.

## Alternatives considered

- Keep the narrow shell allowlist and denials: blocked legitimate automation
  such as the post-commit knowledge-graph updater without adding real isolation.
- Remove the plugin entirely: audit records and protected-write checks are still
  useful and do not conflict with the config-only denies.
- Rely on OS sandboxing: stronger, but not part of the current local workflow.

## Consequences

- Agents can run shell commands, edit infrastructure/CI files, use any configured
  MCP server or subagent, and access external directories without a project
  prompt; ADR 0008 controls are superseded.
- Config and secret files remain denied by OpenCode permissions and protected
  against normal write/edit tools by the plugin. Shell tools are not a security
  boundary.
- `docs/ai-guardrails.md` describes the reduced guardrail set.

## Use of AI

- Tools/models: OpenCode with DeepSeek V4.1 Flash 1214.
- What AI influenced: drafting the reduced permissions, plugin update, and docs.
- Human verification: owner requested the relaxation; local JSON/JS validity
  checked; owner review required before merge.

## When to revisit

- If a stricter sandbox, organization policy, or new secret-handling rule is
  required.
- If the background updater or other automation needs additional denied paths.
