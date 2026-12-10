# Project instructions

A clinic appointment and waitlist API, C#/.NET on Azure, from laptop to
production.

## Local overrides

If `AGENTS.local.md` exists in the repo root, read and follow it before acting. It is
gitignored.

## Commits

- Atomic: one logical change per commit. Scaffold, implementation, and docs
  land separately. If a commit needs two types, split it.
- Conventional Commits 1.0.0: https://www.conventionalcommits.org/en/v1.0.0/
  `<type>[optional scope]: <description>`, e.g. `feat(slot-search): add date filter`.
- Types: `feat`, `fix`, `docs`, `style`, `refactor`, `perf`, `test`, `build`, `ci`,
  `chore`, `revert`.
- Breaking change: `!` before the colon and/or a `BREAKING CHANGE:` footer.
- Description: imperative, lowercase, no trailing period. Body only when the why is
  not obvious.

## Dependencies

- Install the latest stable release. Do not reach for a pre-release, beta, or RC
  version unless the task needs one; say why in the commit body when it does.
- A version already pinned in the manifest stays pinned. Do not downgrade it to
  satisfy the rule above.
- New dependency: confirm it is needed before adding it. Prefer the standard
  library, then something already installed.

## Design

From *A Philosophy of Software Design* (Ousterhout). These constrain where code
goes, not how much of it to write.

- Prefer one module with a small interface over several thin ones. A wrapper or a
  getter that only re-exposes its inner call is not worth its layer; delete it.
- Each module owns a design decision. If two modules must agree on the same detail,
  the boundary is wrong; move the detail to one of them.
- Do not add a parameter or option to dodge a decision. Pick the behavior. Add a
  parameter only when a caller needs different behavior today.
- Define the error away: make the bad case unrepresentable, or return a benign
  result. Throw only for programmer error or unrecoverable state.
- Write the interface comment before the code: one sentence saying what the module
  guarantees and why. If it needs a paragraph, the interface is too complicated.
- Obvious beats clever: precise names, one pattern used everywhere, no one-liners
  that need decoding.

## Behavioral testing

Tests describe what the API does for a caller, not how the code is built. The
public types, methods, and HTTP endpoints are the test surface; a test that needs
private state is testing the wrong thing.

- One behavior per test, named as the guarantee: `ForDate_ExcludesBookedSlots`,
  not `TestFilter2`. A failure should read as a broken rule.
- Arrange, act, assert in that order. No assertions in setup or helpers.
- Assert only what a caller observes: return values, status codes, response
  bodies, persisted state. Not call counts, private fields, or log text.
- Mock only boundaries the project does not own: clock, network, database,
  payment. Never mock project types.
- Cover the edges alongside the happy path: empty input, midnight and day
  rollover, the error case, and the filter that matches nothing.
- Deterministic and independent: fixed clock and seeds, no shared mutable state,
  no reliance on test order.
- Every bug fix ships with a test that fails before the fix. Do not weaken an
  assertion to make a test pass.
- Run `dotnet test` before saying done. A skipped test is not a pass.
- Delegate test-only work to the `behavior-tester` subagent; it can edit `tests/`
  and run `dotnet test`, but not change `src/`.
