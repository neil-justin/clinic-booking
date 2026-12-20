# Review checklist

Use this for every non-trivial change, especially AI-generated code. The reviewer
reads the change in a context separate from the implementation and records
findings by severity. The author fixes findings before merge, or records the risk,
reason, and human approval when accepting one.

## How to review

- Read `AGENTS.md`, the linked ADR or specification, and the changed files.
- Review the diff and tests against the checklist below.
- Run the relevant build and tests when practical. Report actual results.
- Classify findings as **Critical** (must fix before release), **Action required**,
  or **Minor**. Include `path:line` evidence and a concrete failure scenario.
- Exclude wording and personal-preference comments unless they hide a real defect.

## Functional correctness

- Does the change do what the specification or issue requires, including edge cases?
- Are expected values derived from requirements and accepted decisions, not from the
  current implementation?
- Are deprecated APIs, nonexistent libraries, swallowed exceptions, or altered
  specifications disguised as fixes absent?
- Are behavior changes covered by tests that fail before the fix?

## Security

- Is external input validated at system boundaries?
- Are authentication and authorization enforced on every protected endpoint?
- Can a patient reach another patient's data or a staff-only operation?
- Are SQL and EF queries parameterized? Is output escaped?
- Are secrets, connection strings, and personal data absent from code, logs,
  errors, and test fixtures?
- Are cryptographic primitives standard and current? No MD5, SHA-1, or custom
  cryptography.
- Are SAST and secret-scanning findings fixed or explicitly risk-accepted?
- Does an AI feature treat external content as data, not instructions, and avoid
  excessive tool permissions or unverified output use?

## Performance

- Are there unnecessary loops, repeated queries, N+1 access patterns, or unbounded
  result sets?
- Does the change add avoidable allocations, blocking calls, or memory retention?
- For slot search or measured paths, does the change preserve the benchmark/SLO
  behavior or include a measurement?

## Readability and design

- Does the module have one clear responsibility and a small interface?
- Are names and patterns consistent with the surrounding code?
- Are important decisions recorded in `docs/adr/` with context and consequences?
- Is AI usage stated in the ADR's `Use of AI` section when relevant?

## Dependencies and licenses

- Is each new dependency needed, approved, pinned, and free of known
  vulnerabilities?
- Is the license compatible with the project and recorded?
- Are lockfiles and CI action pins consistent with the existing policy?

## Data, schema, and migrations

- Are schema changes compatible with existing data and rolling deploys?
- Are data loss, duplication, identifier uniqueness, and referential integrity
  checked?
- Is there a migration rehearsal and rollback or recovery path for irreversible
  changes?
- Are migrations safe under the startup advisory lock and concurrent instances?

## Configuration and secrets

- Are new settings documented in `README.md` or the runbook?
- Are defaults safe for local, test, staging, and production?
- Is anything confidential hardcoded or logged?
- Are feature flags and rollback paths present for risky behavior?

## Operability and maintenance

- Are logs, metrics, alerts, and traces sufficient to diagnose failure?
- Are failure paths visible and not silently swallowed?
- Is the runbook or dashboard updated when alerts or SLOs change?
- Are inference or external-service costs bounded and monitored when applicable?

## Tests

- Does each test describe a caller-visible guarantee and contain meaningful
  assertions?
- Are expected values specific and independent of the implementation?
- Are edges covered: empty input, boundaries, rollback, error cases, and no-match?
- Are tests deterministic and independent of order? Any use of wall-clock time,
  sleeps, random seeds, or shared state justified?
- Would the test fail if the behavior regressed? Use mutation testing or a
  deliberately broken implementation where the risk warrants it.
- Is independent verification complete (reviewer subagent or separate session), and
  did a human make the final acceptance decision?
