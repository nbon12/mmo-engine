# Slice 1 pause: where work stopped on 2026-12-14

Work on slice 1 (T001-T143, issue #80) paused again on 2026-12-14 at the maintainer's request, ahead
of a weekly usage limit. This folder is how the next session picks it up. **Delete this folder in the
PR before marking it ready**; it is scratch state, not part of the feature.

## Files here

- `polish-workflow.js`: the Phase 10 workflow script (T130-T142) that was running. Its `SCRATCH`
  constant (line 22) points at the old session's scratchpad. Point it at the new session's scratchpad
  and copy the two files below into `<SCRATCH>/pr/` before running it. Its Quickstart, Budget, Spec,
  Audit, Review, Verify and Fix phases are done (see below), so a fresh run should start at Gates.
- `pr-body.md`: the PR description so far, including the "CI time budget (T133a)" section.
- `implementation-record.md`: the record of every phase, review round and checkpoint. The PR phase
  builds the description from it.

## Done since the 2026-12-07 pause

- Merged `main`'s nightly hygiene commit (107738f).
- **T133a is done.** Four cuts landed (51e9bb7, 2175846, d3e844a, 64383d1) without dropping a row,
  assertion, rate or window. Re-measured on 4 cores with coverage, every test passing:
  `tests/MmoEngine.SimCore.Vehicles.Tests` takes 643 s and `tests/MmoEngine.SimCore.Tests` 192 s,
  against 1074 s for `main`'s `tests/MmoEngine.SimCore.Tests`. The slice is well inside the 1800 s
  budget. The dotnet job's `timeout-minutes` is 60 (9742680), per the maintainer's 2026-12-07
  decision, recorded in plan.md, tasks.md and `pr-body.md`.
- T137-T138 spec artifacts (5779af4); T135-T136 audits (6671251).
- Whole-slice review: 12 findings fixed (ef79d10, 9004b6e).

## Where it stopped

T133/T134, the Phase 10 gates. The gates step was topping up coverage to the 95% gate when it was
stopped. Its partial work is in the commit that adds this folder: new tests across both test
projects, `src/MmoEngine.SimCore.Cli/CommandContext.cs`, and `tests/MmoEngine.SimCore.Tests/Cli/ProgramEntryTests.cs`.
It builds with `-warnaserror` (0 warnings, 0 errors). The tests were not run to completion after
these edits, so treat it as unverified.

## What's left, in order

1. **T133/T134:** run the whole suite with coverage (`--collect:"XPlat Code Coverage"`), run
   `tools/coverage_gate.py` against `main`, top up any changed `src/MmoEngine.SimCore*` file below
   95.00%, and record the gate table in `pr-body.md`. Skip `tests/MmoEngine.Harness.Tests` when no
   Docker daemon runs, and say so in the PR body.
2. **T139-T140:** delete this folder, add the `docs/patch-notes.md` entry, push, and open the draft PR
   ("Part of #80") from `pr-body.md` via `gh api` REST.
3. **T141:** spec-test review in a fresh subagent given only the PR link.
4. **T142:** the human-steps audit.
5. **T143:** the guarded-path merge. The PR touches `.github/workflows/dotnet.yml`, so it needs an
   independent automated review, then the session's squash merge via `gh api`, a comment saying why,
   and a push notification to the maintainer. Then comment on #80 and tick its slice-1 box.
