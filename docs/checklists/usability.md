# Usability and accessibility checklist

Use when adding or changing a UI, client screen, label, help text, or user-facing
flow (Angular web, Flutter Android, generated API docs UI, error messages). For
API-only changes with no user-visible behavior, mark this checklist not applicable
and say so in the pre-release checklist.

Based on DS-930 1.6.7 and the user-centered activities in DS-670.1. AI must not
replace evaluation with real users or assistive-technology users.

## Needs and context

- [ ] Target users and usage context are stated before implementation (not inferred
      from what was built).
- [ ] Diverse users are considered: age, disability, language/cultural background,
      digital literacy, device and connectivity constraints.
- [ ] Accessibility needs are identified, including likely assistive-technology use
      (screen reader, keyboard-only, zoom, captions, etc.).
- [ ] Fact-finding/user research was done or the lack of it is explicitly recorded;
      desk assumptions are not presented as facts.

## Requirements and design

- [ ] Quality-in-use targets were set during planning, not relaxed after seeing output.
- [ ] Accessibility is a generation condition/harness item, not an afterthought
      (WCAG/JIS X 8341-3 target agreed for the project).
- [ ] Screen/spec proposals use the project/Digital Agency design system and were
      evaluated before production adoption.
- [ ] Error prevention is designed: input validation, confirmation before destructive
      actions, clear recovery, understandable error messages.
- [ ] If the system embeds generative AI, fallback behavior and limits are defined
      when the feature cannot answer or fails.

## Evaluation and records

- [ ] A person outside the implementation (ideally an intended user) completes the
      main flow without explanation; failure pauses release.
- [ ] Keyboard, screen-reader, zoom, contrast, and automated accessibility checks are
      performed where applicable; visual checks include meaning not conveyed by color
      or placement alone.
- [ ] User and assistive-technology evaluation results are recorded; "AI tested it"
      is not accepted as user evaluation.
- [ ] Quality-in-use results after release are measured and fed into improvements.
- [ ] For embedded AI, usage trends, failures, costs, and evaluations are reviewed
      continuously, not once.

## Evidence to record

- Target users/context:
- Accessibility target and checks run:
- Evaluation participants/method:
- Findings and fixes:
- Quality-in-use result and follow-up:
