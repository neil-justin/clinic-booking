# 4. Branch protection and merge gates

- Status: accepted
- Date: 2026-12-10

## Context

`main` is the branch that produces a deployable image. The workflow already runs unit
and integration tests on every pull request and push. A red check is only useful if it
stops a merge; otherwise it is a notification. The repository has a single maintainer,
so requiring a second reviewer would block every change on a review that cannot happen.

## Decision

Protect `main` with:

- required status checks `unit`, `integration`, `lint`, `sast`, `secrets`,
  `dependencies`, `supply-chain`, and `coverage`, strict (the branch must be up to
  date);
- force pushes and branch deletion disabled;
- no required pull-request approvals for now;
- administrators may bypass the protection, so direct local pushes still work.

The settings live in GitHub and are represented in `terraform/github.tf`. This record and
that resource are how they are restored or changed deliberately.

## Consequences

- Pull requests cannot merge until the required checks pass on an up-to-date branch.
- A failing check is visible in the pull request and blocking, not just reported.
- The admin bypass is a deliberate hole: direct pushes by the maintainer skip the gate.
  It closes when a second maintainer or an automation account writes to `main`.
- Stale branches must be updated before merging, which adds a rebase or merge step.
- Revisit when the team grows: set `enforce_admins`, require one approval, and keep the
  same check names.
