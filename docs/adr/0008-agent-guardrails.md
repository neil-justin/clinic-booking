# 8. Agent guardrails and limits

- Status: superseded by ADR-0010
- Date: 2026-12-21

## Context

OpenCode agents work with host filesystem and shell authority. The repository had
only subagent-level restrictions plus prose rules in `AGENTS.md`. The guidebook
requires least privilege, credential protection, production isolation, and
execution records. OpenCode explicitly does not provide an OS sandbox; its
permission system is a UX control, not isolation.

## Decision

- Add project permissions in `.opencode/opencode.jsonc`:
  - deny reads/edits of credentials, `.env*`, `.neon`, Terraform state/tfvars,
    keys, secrets, and home credential directories;
  - deny editing `.opencode/**` so the agent cannot relax its own guardrails;
  - ask for infrastructure, CI, deployment, migrations, dependencies, and lock files;
  - default shell to `ask`, allow narrow local build/test/format/restore and
    read-only git commands, deny push, destructive operations, network downloads,
    deployment mutations, and secret/env dumps;
  - ask for web access and external directories;
  - allow only `behavior-tester` and `reviewer` subagents;
  - deny non-repo MCP servers (`tutor_*` and others); allow `context7_*`.
- Add a local OpenCode plugin `.opencode/plugins/index.js` that records write/edit
  paths and shell commands to ignored `.opencode/audit.log` and hard-blocks the
  same dangerous command/write set. Logging failure never breaks a tool call.
- Keep the existing subagents; update `AGENTS.md` to point at
  `docs/ai-guardrails.md` and forbid weakening guardrails.

## Alternatives considered

- Rely on `AGENTS.md` prose: not technically enforced and easy to drift.
- Treat OpenCode permissions as a sandbox: false security; they can be bypassed
  from shell or by launching outside the repo.
- Add a devcontainer now: stronger isolation, but not part of the current lesson
  workflow. Document the limitation and revisit if agents touch risky operations.
- Block all MCP: `context7` is useful for current library docs and is explicitly
  allowed; all other configured servers are denied in this repository.

## Consequences

- Agents running from the repository root cannot read/overwrite secrets or weaken
  their own config through normal tools; shell patterns remain bypassable by
  design, so host isolation is still the real boundary.
- Some useful actions (infra edits, workflow edits, dependency changes, deploys)
  require explicit human approval or human action.
- `.opencode/audit.log` is local-only, gitignored, and not tamper-proof.
- Tutor sessions started from the outer directory do not load this repository's
  project config.

## Use of AI

- Tools/models: OpenCode with DeepSeek V4.1 Flash 1214.
- What AI influenced: drafting permissions, plugin hooks, and documentation.
- Human verification: local plugin guard test and OpenCode config/plugin load
  checks ran; owner review is required before merge.

## When to revisit

- When a devcontainer/VM workflow or organization-managed settings are available.
- If a new MCP server or subagent is needed for a task.
- If shell permission prompts become a bottleneck; adjust narrow rules rather than
  disabling guardrails.
