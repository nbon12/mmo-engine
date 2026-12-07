# Slice 1 pause: where work stopped on 2026-12-07

Work on slice 1 (T001-T143, issue #80) paused on 2026-12-07 at the maintainer's request, ahead of a
usage limit. This folder is how the next session picks it up. **Delete this folder in the PR before
marking it ready**; it is scratch state, not part of the feature.

## Files here

- `polish-workflow.js`: the Phase 10 workflow script (T130-T142) that was running. Its `SCRATCH`
  constant (line 22) points at the old session's scratchpad. Point it at the new session's scratchpad
  and copy the two files below into `<SCRATCH>/pr/` before running it.
- `pr-body.md`: the PR description so far. Its "CI time budget (T133a)" section has the coverage
  measurements below.
- `implementation-record.md`: the record of every phase, review round and checkpoint. The PR phase
  builds the description from it.

## Done

- Phases 1-9 are implemented, reviewed and green without coverage.
- Phase 10:
  - T130-T132 (quickstart test and docs): commits up to df5239e.
  - T133a part 1, tests pass under coverage: commits 461675d and 9d19c22.
    - Children and assembly scans now use each project's own build output, not the
      coverlet-instrumented copies beside the tests.
    - `SingleHit` is on in both test projects' runsettings, only when a run collects coverage.
    - Two review rounds found nothing further.

## Where it stopped

T133a part 2, the time budget. The first profiling round was running and was stopped. The
measurements already taken, on 4 cores with coverage and every test passing, are in `pr-body.md`:

| Project | Without coverage | With coverage |
|---|---:|---:|
| `tests/MmoEngine.SimCore.Tests`, `main` | | 17 min 54 s |
| `tests/MmoEngine.SimCore.Tests`, this branch | 11 min 49 s | 32 min 13 s |
| `tests/MmoEngine.SimCore.Vehicles.Tests`, this branch | 56 min 50 s | 1 h 50 min 38 s |

**The budget is a maintainer decision from 2026-12-07:** the .NET CI job may take up to an hour.

- The dotnet job's `timeout-minutes` goes from 30 to 60, in `.github/workflows/dotnet.yml` line 19,
  and only that line. `tests/workflows/test_dotnet_workflow.py` already allows up to 60.
- The job keeps a 25% margin, so it must finish in about 45 minutes. The last green run on `main`
  took 15 min 12 s, so the slice may add at most 1800 s of test time, with coverage on 4 cores.
- The slice adds far more than that today: the vehicle project alone takes 1 h 50 min with
  coverage. Cutting must address every heavy class in `pr-body.md`'s tables:
  - `FaultTableTests`, `SelectionRunServerPhaseTests`, `SelectionRunInputTests` and
    `SteadyStateSourceTests` cost the most.
  - In 015's project, `VehicleStageAllocationTests` costs the most.
- T133a's rule for cuts still holds: never drop a row, an assertion, a rate or a window. Share
  setup, shrink inputs, run once instead of per case, or move work in process.
- Record the budget decision in plan.md ("Decisions made during implementation"), in tasks.md
  (T133a) and in the PR body. The workflow's "T133a timeout" step does this.

## What's left, in order

1. **T133a:** profile with coverage, cut until within budget, then raise the timeout to 60. This is
   the rest of the workflow's Budget phase.
2. **The rest of the workflow's phases:**
   - T137-T138 spec artifacts
   - T135-T136 audits
   - whole-slice review in six lenses, then verify and fix
   - T133/T134 gates with coverage
   - T139-T140 draft PR and patch notes
   - T141 fresh spec-test review
   - T142 final audit
3. **T143, the merge.** The PR touches a guarded path (`.github/workflows/dotnet.yml`) and has about
   530 files, so auto-merge declines it.
   - An independent automated review runs at `high` and its findings are fixed.
   - The PR is marked ready and self-merged by squash through `gh api`.
   - The maintainer gets a push notification naming the guarded path.
4. **After the merge:**
   - comment on #80 and tick its slice-1 checkbox;
   - slice 2 starts on `016-vehicle-physics-selection-slice-2` in a fresh session.

## How to resume

- **Same session, container still alive:** resume the workflow run `wf_ba747dee-163` from its saved
  script. Cached steps replay and it continues at the first profiling round.
- **Otherwise:** in a new session on this branch, edit `polish-workflow.js` as above, and remove the
  steps that are done: the Quickstart phase, and in the Budget phase the coverage audit, fix and
  review steps. Then run it from its profiling loop on.
- **Before running tests:** delete both test projects' `bin/` and `obj/` and rebuild. A killed
  coverage run leaves those binaries instrumented.
