# Mutation testing and property tests

Use this when changing clinic time, slot availability, or database retry logic, or when
reading the nightly `mutation-report` artifact.

## Scope

Stryker mutates three source files against the unit suite:

- `src/ClinicApi/Domain/ClinicTime.cs`
- `src/ClinicApi/Domain/SlotSearch.cs`
- `src/ClinicApi/Data/TransactionRetry.cs`

The tool is pinned to 5.2.0 in `.config/dotnet-tools.json`; configuration lives in
`tests/ClinicApi.Tests/stryker-config.json`. Reporters are `progress`, `html`, and `json`;
thresholds are high 85, low 75, and break 60. A score below 60 fails the nightly job.
The integration concurrency tests remain the proof for Postgres race behaviour and are not
mutation targets.

Property-based tests use FsCheck 3.6.0:

- `tests/ClinicApi.Tests/ClinicTimePropertyTests.cs`: consecutive days partition the
  clinic calendar, day length stays 23–25 hours, and every UTC instant belongs to exactly
  one local day across six IANA zones, including midnight DST transitions.
- `tests/ClinicApi.Tests/SlotSearchPropertyTests.cs`: `ForDate` returns exactly the
  unbooked slots inside the half-open clinic-day range for the requested doctor, sorted by
  start time; `OnDate` and `NotBefore` match the in-memory filter including boundary
  instants.

## Run

```bash
dotnet tool restore
dotnet test tests/ClinicApi.Tests
cd tests/ClinicApi.Tests && dotnet stryker
```

Reports land under `tests/ClinicApi.Tests/StrykerOutput/<timestamp>/reports/` and are
gitignored. The nightly workflow writes them to `$RUNNER_TEMP/stryker-report` and uploads
that folder as the `mutation-report` workflow artifact. A failing property prints an FsCheck replay seed; add it
with `Replay` to the `[Property]` attribute when reproducing a failure locally.

## Baseline (2026-12-26)

Command: `cd tests/ClinicApi.Tests && dotnet stryker --output /tmp/clinic-stryker-final`

Result: 46 mutants tested after the mutate filter; 44 killed, 1 timeout, 1 survived;
final mutation score 97.83% (exit 0 against the 60 break threshold).

- **Timeout:** removing the `try` block in `TransactionRetry.RunAsync` stops calling the
  attempt and loops forever; the test timeout detects it.
- **Survivor:** `TransactionRetry.cs` line 24, `20 * tries` mutated to `20 / tries`. The
  retry count and reset behaviour are unchanged; only the 20 ms/40 ms backoff timing differs.
  Tests assert retry correctness and cancellation, not wall-clock backoff duration.

## Limits

- Mutants in infrastructure and endpoint code are outside these three files; the score is
  not a whole-project mutation score.
- The mutation run takes a few minutes and runs nightly, not on every pull request.
- Medians for time zones come from the runner's IANA database; a tzdata update can add a
  new transition day and the property tests will explore it.
