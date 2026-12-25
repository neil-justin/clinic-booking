# Architecture Decision Records

Accepted decisions that constrain the code, deployment, and review process. Read a
record before changing a choice it covers.

## Records

1. [Testing strategy](0001-testing-strategy.md)
2. [Storage: relational Postgres](0002-storage.md)
3. [Identifiers: UUIDv7](0003-identifiers.md)
4. [Branch protection and merge gates](0004-branch-protection.md)
5. [Hosting and cost: Render free with Neon](0005-hosting.md)
6. [AWS as a second deploy target](0006-aws-platform.md)
7. [CI security and supply-chain gates](0007-ci-security-gates.md)
8. [Agent guardrails and limits](0008-agent-guardrails.md) (superseded by 10)
9. [Append-only audit log and retention purge](0009-audit-trail-and-retention.md)
10. [Partial indexes for slot search](0010-slot-search-indexes.md)
11. [Versioned Redis cache for slot search](0011-slot-search-cache.md)
12. [Booking concurrency: conditional writes and row versions](0012-booking-concurrency.md)
13. [Monthly booking partitions and online archive](0013-booking-partitioning-archive.md)
14. [Clinic time zone and DST-safe availability](0014-clinic-time-and-dst.md)
15. [Health liveness, readiness, and dependency breakers](0015-health-liveness-readiness.md)
16. [Replicas, shared assistant budget, and trusted forwarded headers](0016-replicas-shared-state-and-client-ip.md)
17. [Rate and concurrency limits shared through Redis](0017-rate-and-concurrency-limits.md)
18. [Booking flood and slot-sniping controls](0018-booking-abuse-controls.md)
19. [Delivery gates and auth hardening](0019-delivery-gates.md)
20. [Mutation testing, property tests, and automatic rollback](0020-proof-tests-and-rollback.md)
10. [Relax agent permissions to config-file protection only](0010-relax-agent-permissions.md)

## Adding a record

1. Copy the template below to the next number, for example `0007-ai-assistance.md`.
2. Use a short title in the heading and a status of `proposed`, `accepted`,
   `deprecated`, or `superseded by ADR-XXX`.
3. Record the context, decision, alternatives considered, consequences, and when to
   revisit the decision.
4. Complete `Use of AI`: state whether AI was used, which tool/model, what it
   influenced, and how a human verified it. Write "None" when no AI was used.
5. Update the index above and any ADR whose status changes.

## Template

```markdown
# N. Title

- Status: proposed | accepted | deprecated | superseded by ADR-XXX
- Date: YYYY-MM-DD

## Context

Why is this decision needed? Background, constraints, and forces at play.

## Decision

What was chosen, in one or two sentences.

## Alternatives considered

What else was considered and why it lost.

## Consequences

- Positive: ...
- Negative: ...
- Unresolved items: ...

## Use of AI

- Tools/models: ...
- What AI influenced: ...
- Human verification: ...
- If none: "None"

## When to revisit

What signal, scale, cost, or requirement would trigger a new decision.
```
