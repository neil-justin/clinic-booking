# 7. CI security and supply-chain gates

- Status: accepted
- Date: 2026-12-21

## Context

AI-generated code is high volume, and review alone cannot reliably catch changed
dependencies, leaked credentials, weak crypto, or vulnerable base images. The
repository already had unit and integration tests, CloudFormation linting and policy
checks, Terraform plan drift checks, Dependabot, and Actions pinned to commit SHAs.
It lacked C# linting, SAST, secret scanning, a CI vulnerability gate, license
checking, coverage enforcement, container scanning, and SBOM generation.

## Decision

Add the following gates to `.github/workflows/ci.yml`, and make the image/deploy jobs
depend on them:

- Format and warning gate: `dotnet format --verify-no-changes` and
  `dotnet build -warnaserror`.
- SAST: CodeQL for C#, uploading results to GitHub code scanning on every PR and push.
  Periodic scheduled scans run in `.github/workflows/nightly.yml`.
- Secret scanning: gitleaks across repository history. `.gitleaks.toml` allowlists
  only the fixed non-production signing key in `tests/ClinicApi.IntegrationTests/TestAuth.cs`.
- Dependency vulnerability gate: parse `dotnet list package --vulnerable
  --include-transitive --format json` and fail on any finding.
- Supply chain: `nuget-license` against `.github/allowed-licenses.json` (permissive
  licenses only; xunit's URL mapped to MIT), plus Syft generating CycloneDX and SPDX
  SBOM artifacts.
- Coverage: merge unit and integration Cobertura reports with ReportGenerator and
  enforce minimum line 80% and branch 55% thresholds in `.netconfig`. The initial
  measured baseline was 89.5% line and 56.8% branch.
- Container scanning: Trivy scans the built image for fixable HIGH/CRITICAL
  vulnerabilities before the image is pushed to GHCR.
- Baseline web scan: OWASP ZAP baseline runs against the public slot endpoint on a
  running Production-mode image. `.zap/rules.tsv` marks high-impact passive rules as
  `FAIL`; `-i` makes unlisted rules informational. Reports are retained as the
  `zap-baseline` artifact.
- Full API scan: ZAP API scan imports `/openapi/v1.json` from a Development-mode
  instance and runs active scanning as anonymous, patient and staff against a
  disposable seeded Postgres database. `.github/scripts/seed-scan-users.py` creates
  the throwaway accounts; `.github/scripts/check-zap-reports.py` fails on any high-risk
  finding. Reports and console output are retained as the `zap-api` artifact.
- Image signing: cosign signs the pushed image digest with GitHub OIDC (keyless)
  and verifies the signature identity and issuer before the job succeeds. The
  `image` job has `id-token: write`.
- Local pre-commit hook: `.githooks/pre-commit` runs gitleaks on staged changes;
  enable it with `git config core.hooksPath .githooks`. gitleaks runs from PATH or
  the pinned Docker image, including from linked worktrees. Formatting stays in CI
  because loading the solution with `dotnet format` took minutes on every commit,
  including docs-only changes.
- Reproducibility: commit `packages.lock.json` files and restore with
  `--locked-mode`; pin Actions to commit SHAs and Docker base/CI images to digests.
- Deployment order: image promotion waits for lint, SAST, secrets, dependency,
  supply-chain, coverage, and ZAP gates; staging waits for the load test to pass.

CBOM generation is not enabled yet because no selected generator handles C#/.NET
dependencies usefully. CodeQL's C# crypto queries and the review checklist cover
MD5/SHA-1/weak-crypto checks until a suitable generator exists.

## Alternatives considered

- GitHub dependency review action instead of a custom vulnerability parser: useful
  for PRs but does not cover the whole lockfile on every push and schedule. The
  `dotnet list` parser is deterministic and runs with the same SDK as the build.
- Trivy for filesystem vulnerability and license scanning: good for containers and
  infrastructure, but `dotnet list` and `nuget-license` give clearer NuGet results.
- Relying only on Dependabot: Dependabot updates packages but does not block a merge
  or push that introduces a known-vulnerable transitive dependency.
- A coverage threshold of 80% branch as shown in the guidebook example: the current
  branch baseline is 56.8%; forcing 80% now would require unrelated tests. Raise the
  threshold as branches are covered.

## Consequences

- PR checks take longer (additional jobs, CodeQL build, image scan on main).
- License allowlist, coverage thresholds, and tool versions must be reviewed when
  dependencies or tools change.
- Gitleaks allowlist is narrow and must not be widened without a stated reason.
- Trivy will fail on fixable HIGH/CRITICAL image vulnerabilities; update the base
  image or record an exception.
- ZAP rules must be tuned deliberately; widening `FAIL`, ignoring a high rule, or
  changing the report checker needs the same review as a gitleaks allowlist change.
- The three role API scans run in parallel with a per-scan timeout; they add a few
  minutes to PR checks and may need policy tuning as the API grows.
- Cosign keyless signing depends on GitHub OIDC and the public transparency log;
  a signed digest proves which workflow signed it, not that the image is bug-free.
- The local pre-commit hook is opt-in per clone (`core.hooksPath`); CI remains the
  authoritative gate.
- SBOMs are retained as workflow artifacts on every run, not committed.

## Use of AI

- Tools/models: OpenCode with DeepSeek V4.1 Flash 1214.
- What AI influenced: drafting the workflow, helper script, configuration, ZAP
  rules, pre-commit hook, cosign steps, and this record.
- Human verification: restore, format, warning-as-error build, tests, coverage,
  gitleaks, license check, Syft, and Trivy were run locally; the pre-commit hook was
  exercised locally; repository owner review is still required before merge.
- Added later on 2026-12-21: ZAP baseline, cosign keyless signing, and the pre-commit
  hook; owner approval recorded in the working session.
- Updated on 2026-12-24: OpenCode with DeepSeek V4.1 Flash 1214 removed the
  full-solution `dotnet format` check from the hook and fixed gitleaks Docker git
  access in linked worktrees; verified hook pass and staged secret block locally.

## When to revisit

- When a mature .NET CBOM generator is available.
- If CI time becomes a bottleneck or the repository gains a second maintainer.
- When coverage rises enough to raise the `.netconfig` thresholds.
