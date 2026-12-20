# AI-readable documents checklist

Use for files that AI agents, reviewers, or future maintainers will read. See
DS-930 AI-Ready principles and `docs/adr/README.md` for the ADR template.

## Common

- [ ] Purpose and positioning are stated in one or two sentences at the top.
- [ ] Structure uses headings, tables, types, or labelled fields rather than prose
      that depends on position or color.
- [ ] Context says what, why, and when; items that are not true or no longer current
      are explicitly marked.
- [ ] Single authoritative source for each fact; derivatives record their source/version.
- [ ] Requirements/design/tests are traceable with IDs or explicit links.
- [ ] Undecided items are marked unresolved; AI guesswork is not presented as fact.

## Code and configuration

- [ ] Public API/return-value meanings and error types are documented.
- [ ] Test names/descriptions state the behavior or requirement being verified.
- [ ] Names are precise and machine-readable (`UserId`, `ISODateString`, etc.).
- [ ] Important architecture decisions are recorded as ADRs.
- [ ] `AGENTS.md` stays under ~200 lines; path rules/Skills hold directory- or
      procedure-specific instructions.
- [ ] AI agent config, prompts, and evaluation criteria are version-controlled where
      they are project deliverables.
- [ ] Design decisions and "why" are recorded in config/ADR/handover notes.

## Office documents (when created)

- [ ] Document ID, version, owner, approval status, and related documents are stated.
- [ ] Word: standard heading styles; avoid complex cell merges/nested tables;
      supplement figure-only details in text.
- [ ] Excel: one record per row; explicit column names/units/IDs; avoid merged cells
      in data ranges; formulas and calculation conditions are clear.
- [ ] PowerPoint: clear slide titles/themes; legends for colors/arrows/boundaries;
      assumptions and references in notes.
- [ ] Important meaning is not conveyed by color/placement alone; unresolved items
      are marked undecided.
- [ ] Confirm the content can be read accurately in the AI environment actually used.

See also `docs/checklists/pre-release.md` and `docs/handover-template.md`.
