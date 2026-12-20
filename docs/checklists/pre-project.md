# Pre-project checklist

Use at the start of a feature, tool change, or new phase. Checked by the repository
owner (personal project).

## Scope and data

- [ ] The work stays within a public portfolio project; no real patient data,
      employer-confidential information, or production credentials are used.
- [ ] Information classification is clear (public portfolio; ADR 0005 says the free
      tier is not approved for real patient data).
- [ ] If real personal data becomes necessary, stop and apply the organization/legal
      rules and DS-920/DS-930 requirements first.

## Tools and model

- [ ] The AI tool and model are chosen deliberately; no unapproved external tool is
      connected from the project.
- [ ] Account, token, retention, and training-use terms are understood for any
      external service used.
- [ ] No production credentials or `.env.local` values are pasted into prompts or
      committed.
- [ ] MCP servers used for the task are listed and approved; `docs/ai-guardrails.md`
      rules are active from the repository root.

## Repository and CI

- [ ] Organization-managed/personal repository access is correct; `main` protection
      and required checks follow ADR 0004.
- [ ] Secrets are gitignored; `.env.example` documents needed configuration.
- [ ] CI gates (format, SAST, secrets, dependencies, supply chain, coverage, tests)
      are expected to pass; new gates are added to `.github/workflows/ci.yml`.
- [ ] Dependencies are locked in `packages.lock.json`; container images and Actions
      remain pinned.
- [ ] `AGENTS.md`, relevant ADRs, and guardrails are current.
- [ ] Non-trivial work has a plan using `docs/change-plan-template.md`.

## Records

- [ ] An entry is planned in `docs/ai-use.md` for AI-assisted work.
- [ ] The verification method and human acceptance owner are clear.
- [ ] A handover note is planned if the session may pause.
