# Pre-release checklist

Use before merging a non-trivial change or releasing. Performed by the developer
and confirmed by the repository owner. See also `docs/review-checklist.md`.

## Code review

- [ ] AI-generated code was reviewed by a human, with a separate session or
      `reviewer` subagent for non-trivial changes.
- [ ] Design decisions, security, dependencies, configuration changes, and
      non-diff work (migrations, wiring) are understood by the person adopting them.
- [ ] Deprecated APIs and nonexistent libraries are absent.
- [ ] Third-party licenses comply with `.github/allowed-licenses.json` and ADR 0007.
- [ ] No confidential information, API keys, or connection strings are hardcoded.

## Tests and quality

- [ ] All mandatory CI checks pass: format/warnings, unit, integration, lint, SAST,
      secret scan, dependency vulnerabilities, supply chain, coverage, infra, and
      Terraform where applicable.
- [ ] Unit and integration tests pass; coverage meets `.netconfig` thresholds
      (line 80%, branch 55%).
- [ ] AI-generated tests contain meaningful assertions and specific expected values.
- [ ] No false-positive tests that always pass or verify nothing remain.
- [ ] Test data contains only dummy/synthetic data; no real patient information.
- [ ] Duplicate functions or dead code are absent; compiler/analyzer warnings are fixed.
- [ ] AI-proposed changes over roughly 10 files or 300 lines were split or given
      extra review.
- [ ] Correct-answer data/actual-data reconciliation is done where available.
- [ ] Data migrations or schema changes were rehearsed with rollback/recovery checked.
- [ ] Logic errors are checked with property tests, bug hunting, or independent review.

## Security

- [ ] SAST (including AI-based findings where available) and secret-scanning findings
      are fixed, or risk is recorded with owner approval.
- [ ] Auth/authz, patient isolation, validation, escaping, parameterized queries, and
      error-message hygiene are checked.
- [ ] Crypto uses standard current algorithms; no MD5/SHA-1/custom crypto.
- [ ] Image scan passes (no fixable HIGH/CRITICAL vulnerabilities).
- [ ] `.env*`, `.neon`, state files, tfvars, and private keys are not tracked.

## Usability and accessibility

Complete `docs/checklists/usability.md` when UI/client/screen/help changes; mark
not applicable otherwise.

- [ ] If UI, screen, label, or help text changed: a third party can complete the
      main flow without explanation, or release is paused.
- [ ] Input validation, pre-execution confirmation, and understandable error/fallback
      behavior are present.
- [ ] Automated and visual accessibility checks pass; screen-reader main flow checked
      where applicable.
- [ ] Quality-in-use results are recorded in project records.

## AI-generated web app/tool check (if applicable)

- [ ] Authentication and authorization prevent unintended access.
- [ ] Tenant isolation prevents cross-user/team visibility.
- [ ] No unintended internet-reachable endpoints are exposed.
- [ ] If any of the three fails, stop release and address with the security owner.

## Deliverables and records

- [ ] All deliverables are committed and version-controlled (not local-only).
- [ ] `docs/ai-use.md` records the tool/model, purpose, adopted scope, and human
      verification for AI-assisted work.
- [ ] Relevant ADR/runbook/README updates are included.
- [ ] Release/rollback path is understood; the owner approves the release.
