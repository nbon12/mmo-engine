## CI time budget (T133a)

- Tests under coverage (CI's `dotnet test --collect:"XPlat Code Coverage"`): the first coverage run of `tests/MmoEngine.SimCore.Vehicles.Tests` did not finish in over 3 hours and failed 7 tests: six `VehiclesChecksCommandTests` children were killed at the 5-minute `FreshProcessTimeout`, and `FixtureEngineTests.StepsOnTheCallingThread` found the `Thread.Sleep` that coverlet's tracker adds. Cause: coverlet instruments the assemblies beside the tests in place, and the tests' child processes and assembly scans used those copies. Fix: every child now runs the CLI project's own build output (`SimcoreCli.ShippedSimcore`), every scan reads its project's own build output (`RepoPaths.BuildOutput`), and US1.8's in-process children get that path through internal `VehicleChecks.Run`/`ReproducibilityCheck.Evaluate` overloads; production is unchanged. A second cause, coverlet's interlocked hit counters contended by the engines stepping on every core in process, is fixed by `SingleHit` in `vehicles.runsettings` (enabled only when a run collects coverage): `FixtureChecksTests` alone took 49 s without coverage, 692 s with coverlet's default counting, and 167 s with `SingleHit`. No timeout, assertion, row or test changed (plan.md, T133a).

- Review fixes: 015's `tests/MmoEngine.SimCore.Tests` now gets the same `SingleHit` setting from its own `coverage.runsettings` (enabled only when a run collects coverage; checked at project and solution level: no report without the option, every line's hit count at most 6 with it). Slice 1's serial `VehicleStageAllocationTests` there took about 33 minutes under coverlet's default; it takes 21 min 8 s with `SingleHit` and 6 min 49 s without coverage. Every timing below is of a whole test project, as T133a asks; the first measurement had timed only the classes the fix touched. Code that tests reach only through a `simcore` child process now records no coverage hit, because every child runs the uninstrumented shipped build; plan.md (T133a) lists those paths by command and T134 covers them in process.
- Whole projects on 4 cores (`taskset -c 0-3`), `dotnet test <project> --no-build [--collect:"XPlat Code Coverage"]`, every test passing in each run (015's 9 skips are its `ExhaustiveSweepTests`):

| Project | Tests | Without coverage | With coverage |
|---|---:|---:|---:|
| `tests/MmoEngine.SimCore.Tests` on `origin/main` (coverlet's default) | 4,307 | | 17 min 54 s |
| `tests/MmoEngine.SimCore.Tests` on this branch | 5,593 | 11 min 49 s | 32 min 13 s |
| `tests/MmoEngine.SimCore.Vehicles.Tests` on this branch | 1,441 | 56 min 50 s | 1 h 50 min 38 s |

- Under coverage the slice adds 14 min 18 s to 015's project and 1 h 50 min 38 s in the vehicle project, against a 6-minute budget; 015's project alone now runs past the `.NET` job's 30-minute timeout. The slice is over budget, and T133a's cuts, or its timeout fallback, follow; they must address every heavy class below, not only the four first named.

Summed test seconds per class, `tests/MmoEngine.SimCore.Tests` (classes over 20 s in any run; the zero-allocation classes run serially, after the others):

| Class | Tests | `main`, with coverage | Without coverage | With coverage |
|---|---:|---:|---:|---:|
| `VehicleStageAllocationTests` | 6 |  | 409 | 1268 |
| `MovementPropertyTests` | 12 | 719 | 161 | 420 |
| `AgreementCommandTests` | 50 | 228 | 29 | 76 |
| `AgreementPrepareVehicleTests` | 28 |  | 169 | 195 |
| `MovementAllocationTests` | 9 | 122 | 31 | 86 |
| `StepAllocationTests` | 21 | 113 | 27 | 81 |
| `AgreementCompareVehicleTests` | 9 |  | 80 | 89 |
| `BatchAllocationTests` | 6 | 49 | 12 | 32 |
| `StreamsCommandTests` | 51 | 44 | 9 | 14 |
| `StepCaseTests` | 43 | 34 | 3 | 10 |
| `ProjectileScenarioTests` | 48 | 28 | 3 | 6 |
| `WorldAllocationTests` | 6 | 22 | 5 | 14 |

Summed test seconds per class, `tests/MmoEngine.SimCore.Vehicles.Tests` (classes over 20 s in either run; `VehicleStepAllocationTests` runs serially, after the others):

| Class | Tests | Without coverage | With coverage |
|---|---:|---:|---:|
| `FaultTableTests` | 15 | 1651 | 4454 |
| `SelectionRunServerPhaseTests` | 17 | 2913 | 3130 |
| `SelectionRunInputTests` | 40 | 1911 | 2970 |
| `SteadyStateSourceTests` | 12 | 761 | 2900 |
| `SelectionRunDivergenceTests` | 5 | 519 | 1495 |
| `VehicleStepAllocationTests` | 12 | 316 | 998 |
| `VehicleStreamGeneratorTests` | 5 | 178 | 618 |
| `VehiclesChecksCommandTests` | 33 | 581 | 613 |
| `FixtureChecksTests` | 12 | 122 | 443 |
| `ServerResetCheckTests` | 9 | 73 | 270 |
| `BepuServerChecksTests` | 14 | 184 | 207 |
| `FixtureEngineTests` | 27 | 27 | 159 |
| `VehicleScenarioCatalogTests` | 31 | 15 | 82 |
| `DecisionRuleTests` | 77 | 59 | 71 |
| `ManagedLockCheckTests` | 5 | 47 | 71 |
| `StreamsVerifyEngineTests` | 3 | 50 | 40 |
| `RepeatRunCheckTests` | 6 | 11 | 48 |
| `StreamsRecordEngineTests` | 23 | 47 | 32 |
| `RejectionCheckTests` | 5 | 9 | 46 |
| `InProcessAgreementRunnerTests` | 2 | 24 | 45 |
| `VehiclesAllocationCommandTests` | 21 | 36 | 35 |
| `VehiclesDivergenceCommandTests` | 27 | 17 | 32 |
| `StalenessTests` | 29 | 23 | 31 |

### Measurement round 1 (2026-12-13): the budget and where the time goes

- Budget: on 2026-12-07 the maintainer raised the `.NET` job's `timeout-minutes` from 30 to 60, with the job keeping a 25% margin under it (about 45 minutes). The last successful `dotnet` run on `main` (514baf0, Actions run 45809661546) took 15 min 12 s, 13 min 13 s of it in "Test with coverage" and 1 min 13 s in "Check formatting". So the slice may add at most 1,800 s of test time on 4 cores with coverage, as CI runs it: `added = vehicles + (SimCore on this branch - SimCore on main)`, all with coverage.
- The measurement is the whole-project runs above (commit 9d19c22; since then only documents and `main`'s hygiene commit 1bacaaf, 21 lines of dead code, changed), each on 4 cores (`taskset -c 0-3`) with nothing else running. No test was rerun for this round. Test cases from `--list-tests`, matching the trx files.

| Project | Test cases | Without coverage | With coverage | Failed |
|---|---:|---:|---:|---:|
| `tests/MmoEngine.SimCore.Vehicles.Tests` | 1,441 | 3,410 s (56 min 50 s) | 6,638 s (1 h 50 min 38 s) | 0 |
| `tests/MmoEngine.SimCore.Tests`, this branch | 5,593 | 709 s (11 min 49 s) | 1,933 s (32 min 13 s) | 0 |
| `tests/MmoEngine.SimCore.Tests`, `origin/main` | 4,307 | | 1,074 s (17 min 54 s) | 0 |

- Added: 6,638 + (1,933 - 1,074) = **7,497 s (2 h 4 min 57 s), 4.2 times the 1,800 s budget, 5,697 s over.** No test failed in any run (015's 9 not-executed cases are its `ExhaustiveSweepTests`).
- Load: in the vehicle project 4 tests ran at once for 3,169 s, 3 for 690 s, 2 for 1,338 s and 1 for 1,430 s, 998 s of which is the serial `VehicleStepAllocationTests` alone on one core; the tests summed 18,854 s in 6,638 s of wall. A stopped rerun of the same commit sampled a load average of 14 to 21 on the 4 cores, with 2 to 6 `simcore` children, for its first 50 minutes: the parallel phase is CPU-bound, because the checks, the coverage check and the agreement runner each run `Parallel.For` over every core and the selection runs keep two candidates' children going at once. In 015's project the parallel phase ends at 442 s on this branch (766 s on `main`) and the serial zero-allocation collection then runs on one core to 1,929 s, `VehicleStageAllocationTests` 1,268 s of it.
- Slowest cases with coverage: `SelectionRunInputTests.AnAgreementThatDecidesEveryModeSkipsTheMeasurements` 2,520 s (the class's shared selection run), `SelectionRunDivergenceTests.EachMeasuredModeHasAResultPerRequiredBuildAndStreamItCompared` 1,460 s (its shared run), `SteadyStateSourceTests.CommandsAreValidAndVehiclesStayInTheArena(8, 20)` 852 s and `(8, 30)` 562 s, `VehicleStreamGeneratorTests.EverySeedOnTheFixtureEngineMeetsItsCoverage` 487 s, the 14 `FaultTableTests` rows 209 to 450 s each, `SelectionRunInputTests.ABrowserResetFaultIsResetDivergedInEveryMode` 446 s, `FixtureChecksTests` (its shared catalog) 435 s, `VehicleStageAllocationTests` 256-vehicle rows about 350 s each, the 13 `SelectionRunServerPhaseTests` fault rows 172 to 292 s each, `VehicleStepAllocationTests` fixture rows 61 to 304 s.
- Profiles (a scratch harness over the built assemblies, 4 cores, nothing else running; coverlet.console 10.1.1 with `--single-hit`, as `vehicles.runsettings` collects): the fixture's whole check catalog, US1.8 aside, takes 30.4 s on the Debug build (US1.10 14.9 s, the coverage check 13.1 s, the other nine checks 2.5 s; the reset check is quadratic in a stream's length: `rolling-terrain` takes 10.9 s against 0.29 s for one run of it) and 5.8 s on an optimized build. One 8-vehicle fixture step at 20 Hz takes 4.34 ms on the Debug build and 20.6 ms under coverlet, against 0.84 ms and 1.94 ms optimized; Bepu's takes 2.24 ms and 1.46 ms under coverlet (its own package is already optimized). `VehicleStageAllocationTests`' 64-vehicle 30 Hz row takes 64.1 s under coverlet on the Debug build and 7.2 s with the core optimized (the test assembly left Debug). 80% of a fixture step's stack samples are in `FixtureModel.StaticContacts`, 55% in `FirstHit` and `SegmentTriangle`. CI builds and tests the Debug configuration (`.github/workflows/dotnet.yml`), so every engine step the tests take runs unoptimized code, three to five times slower again under coverage.
- How seconds were converted to wall time: a processor-sharing model of each trx. Each case gets a thread demand (1 for a single-threaded test, 4 for one that runs `Parallel.For` over the cores or a child that does, 8 for a selection run with two candidates at once); its CPU work is its share of the 4 cores over its measured interval, and the model replays the run (collections in their measured order on 4 xUnit slots, the serial collection last, alone) with each cut's CPU factor. It reproduces the measured runs (6,628 s against 6,638 s, 1,918 s against 1,933 s, 1,064 s against 1,074 s). A class's saving in a parallel phase is that phase's modelled saving split in proportion to the CPU each class loses (the phases stay CPU-bound after the cuts, so the split adds up); a serial class's saving is its own wall time. Treating every test as one thread instead raises the projected totals by 10 to 27%.

The cuts, none of which drops a row, an assertion, a rate or a window:

- **A. Optimize the simulation assemblies in the Debug configuration**: `<Optimize>true</Optimize>` in `Directory.Build.props` for the `MmoEngine.SimCore*` projects under `src/` (never in a project file: the fixture's, Bepu's and Rapier's project files are identity inputs of their pin files under `simcore/vehicles/engines/`, so changing one would change that engine's fingerprint and stale its committed streams; `Directory.Build.props` is no engine's identity input, and `WiringTests` reads it only for settings that turn the analyzer off or silence a rule). Same code, same inputs: the outputs must stay byte-identical, checked by `streams verify`, `streams verify --engine fixture`, `streams verify --engine bepu`, `vehicles content generate` and `golden write` with `git diff --exit-code simcore/`. To settle in plan.md: the zero-allocation windows then measure the optimized code the server runs (an allocation the JIT removes is not counted, as in production), coverlet records an optimized build's sequence points (the coverage gate is rerun on them), and these assemblies debug as optimized code.
- **B.** `FaultTableTests`: each row runs US1.8's children and US1.10 on the shortest committed stream that reaches its target check (the reset check still restarting at every window start of that stream), and records only the streams its checks read.
- **C.** `SelectionRunServerPhaseTests`: one class-fixture selection run of the 13 faulted fixtures and one unfaulted fixture, which every row reads, instead of 13 runs that each run the unfaulted fixture's server phases again.
- **D.** `SelectionRunInputTests.ABrowserResetFaultIsResetDivergedInEveryMode` reads `SelectionRunDivergenceTests`' shared run, the same candidate (the fixture with `browser-hidden-accumulator`) through the same build-outcome and agreement phases, through a fixture both classes share.
- **E.** `SteadyStateSourceTests`: one recorded run per row in a class fixture; `SourceIsDeterministic` steps only its second source against the first 1,300 steps of it.
- **F.** `FixtureModel.StaticContacts`: `SegmentTriangle` stops at the first signed volume that rules a triangle out and reads each face's plane normal, computed once from the same floats; the same values, so byte-identical. Estimated at 15% of a fixture step.
- **G.** `AgreementPrepareVehicleTests` (015's project): one `agreement prepare` child per distinct command line, in a class fixture, for the tests that only read the work directory it writes, instead of one child per test.

| Area (classes) | With coverage, s | Cuts | Estimated saving, s |
|---|---:|---|---:|
| `SelectionRunInputTests` (its shared run, `ABrowserResetFaultIsResetDivergedInEveryMode`) | 1,937 | A, D, F | 1,540 |
| `SelectionRunServerPhaseTests` | 1,444 | A, C, F | 1,239 |
| `FaultTableTests` | 1,232 | A, B, F | 1,157 |
| `VehicleStageAllocationTests` (015's project, serial) | 1,268 | A | 1,126 |
| `VehicleStepAllocationTests` (serial) | 998 | A, F | 848 |
| `SelectionRunDivergenceTests` | 339 | A, D, F | 280 |
| `SteadyStateSourceTests` | 183 | A, E, F | 165 |
| `VehicleStreamGeneratorTests` | 109 | A, F | 99 |
| `VehiclesChecksCommandTests` | 133 | A, F | 98 |
| `AgreementPrepareVehicleTests` (015's project) | 154 | A, G | 96 |
| `FixtureChecksTests` | 104 | A, F | 95 |
| **Listed** | | | **6,743** |

- "With coverage, s" is a parallel class's CPU share over 4 cores, or a serial class's wall time. `AgreementPrepareVehicleTests`' phase is bound by 015's `MovementPropertyTests` rather than by CPU, so its saving is the modelled total with and without its cuts. Cut A alone accounts for most of each saving (5,167 s of the vehicle project's 5,600; 1,126 s of `VehicleStageAllocationTests`); B, C and D save 419, 666 and 429 s on their own but 44, 200 and 64 s after A. `SteadyStateSourceTests` is single-threaded: left out of the cuts, it would become the parallel phase's longest chain and cost 512 s, not 165 s.
- Projection: the vehicle project from 6,638 s to about 1,030 s (1,460 s with A alone; 1,450 s with every cut if the child-process-heavy classes' CPU falls only to half rather than to the modelled 30%), and 015's project on this branch from 1,933 s to about 290 s, because A speeds 015's own classes as well. Added: about 1,030 + (290 - 1,074) = 250 s. Leaving 015's own classes at their `main` times, the slice's own classes come to about 1,230 s (about 1,660 s with A alone), still under 1,800 s. Round 2 implements and measures these.

### Measurement round 2 (2026-12-13): after round 1's cuts

- What ran: commit 64383d1, which holds round 1's cuts A to F (G, the `agreement prepare` class fixture, was not made). `tests/MmoEngine.SimCore.Vehicles.Tests/bin` and `tests/MmoEngine.SimCore.Tests/bin` were deleted, `dotnet build MmoEngine.sln -warnaserror` exited 0 with 0 warnings, then each project ran once, one at a time, with nothing else running: `taskset -c 0-3 dotnet test <project> --no-build --collect:"XPlat Code Coverage" --results-directory <new dir> --logger "trx;LogFileName=<name>.trx" --logger "console;verbosity=normal"`, timed from date stamps before and after. 015's project on `origin/main` is round 1's run, reused. Test cases are counted by `--list-tests` and match the trx files.

| Project | Test cases | With coverage, 4 cores | Failed |
|---|---:|---:|---:|
| `tests/MmoEngine.SimCore.Vehicles.Tests` | 1,441 | 643 s (10 min 43 s), finished | 0 |
| `tests/MmoEngine.SimCore.Tests`, this branch | 5,593 | 192 s (3 min 12 s) | 0 |
| `tests/MmoEngine.SimCore.Tests`, `origin/main` (round 1) | 4,307 | 1,074 s (17 min 54 s) | 0 |

- Added: 643 + (192 - 1,074) = **-239 s, 2,039 s inside the 1,800 s budget.** Every test passed (015's 9 not-executed cases are its `ExhaustiveSweepTests`, skipped on `main` too). Round 1 projected about 1,030 s and 290 s. 015's project is faster than on `main` because A optimizes the core its own tests step.
- Where the vehicle project's 643 s go: the parallel phase runs to 495 s, then the serial `ZeroAllocationCollection` (`VehicleStepAllocationTests`) runs alone on one core to 640 s. Four tests ran at once for 317 s, three for 13 s, two for 14 s and one for 288 s: the serial collection's 145 s and the last 143 s of the parallel phase, in which `SelectionRunInputTests`' shared run (started at 315 s) ran alone. The load average rose to 14-16.7 from 80 s to 200 s and stayed at 8-11 until 483 s, with up to 6 `simcore` children at once, so the parallel phase is CPU-bound to its end. The tests summed 1,622 s.
- Where 015's project's 192 s go: the parallel phase ends at 67 s (its last class is slice 1's `AgreementPrepareVehicleTests`), the serial `ZeroAllocationCollection` (11 classes) runs 67-183 s, `VehicleStageAllocationTests` 101 s of it, then `BenchmarkDryRunCollection` to 190 s. The load average stayed under 3.6.

Summed test seconds per class with coverage (classes over 20 s; each is its own xUnit collection except the serial `ZeroAllocationCollection`). "Alone" is the class run alone with a filter, with coverage, on 4 cores: wall seconds, and the CPU seconds of the run and every child process (about 10 s and 15 CPU s of it is `dotnet test`'s own start-up).

| Project | Class | Tests | Sum in the run, s | Alone: wall / CPU, s |
|---|---|---:|---:|---:|
| Vehicles | `FaultTableTests` | 15 | 231 | 110 / 278 |
| Vehicles | `SelectionRunServerPhaseTests` | 17 | 193 | 100 / 297 |
| Vehicles | `SelectionRunInputTests` | 40 | 178 | 203 / 642 |
| Vehicles | `VehicleStepAllocationTests` (serial) | 12 | 145 | 129 / 137 |
| Vehicles | `SelectionRunDivergenceTests` | 5 | 140 | 59 / 159 |
| Vehicles | `SteadyStateSourceTests` | 12 | 135 | 76 / 83 |
| Vehicles | `BepuServerChecksTests` | 14 | 116 | 78 / 178 |
| Vehicles | `VehiclesChecksCommandTests` | 33 | 109 | 51 / 115 |
| Vehicles | `VehicleStreamGeneratorTests` | 5 | 54 | 23 / 60 |
| Vehicles | `DecisionRuleTests` | 77 | 47 | |
| Vehicles | `StreamsRecordEngineTests` | 23 | 35 | |
| Vehicles | `StalenessTests` | 29 | 32 | |
| Vehicles | `FixtureChecksTests` | 12 | 31 | |
| Vehicles | `StreamsVerifyEngineTests` | 3 | 28 | |
| Vehicles | `ManagedLockCheckTests` | 5 | 21 | |
| Vehicles | `ServerResetCheckTests` | 9 | 21 | |
| 015's | `VehicleStageAllocationTests` (serial) | 6 | 101 | 112 / 120 |
| 015's | `MovementPropertyTests` | 12 | 40 | |
| 015's | `AgreementPrepareVehicleTests` | 28 | 30 | 46 / 69 |
| 015's | `AgreementCompareVehicleTests` | 9 | 21 | 29 / 39 |

- Slowest cases: `SelectionRunServerPhaseTests.AFixtureFaultIsFailedInEveryModeAndOthersAreStillEvaluated("no-continuous-collision")` 192 s (the class fixture's shared run), `SelectionRunInputTests.AnAgreementThatDecidesEveryModeSkipsTheMeasurements` 176 s (its shared run), `SelectionRunDivergenceTests.EachMeasuredModeHasAResultPerRequiredBuildAndStreamItCompared` 129 s (the assembly fixture's run), `BepuServerChecksTests` `US1.6` 115 s (the class's one catalog run), `SteadyStateSourceTests.SourceIsDeterministic(8, 20)` 56 s (that row's recording), `VehicleStreamGeneratorTests.EverySeedOnTheFixtureEngineMeetsItsCoverage` 40 s, 015's three 256-vehicle `VehicleStageAllocationTests` rows 27-28 s each, the `FaultTableTests` rows 4 to 28 s, `VehicleStepAllocationTests` rows 5 to 24 s.
- Where the time goes inside them (stack samples of the test process, a micro-benchmark of the built assemblies, and the test process's own CPU against its children's): the vehicle world has 99,000 static triangles, and every fixture `Load` builds `FixtureModel`'s face list and grid over all of them (`FixtureModel.cs` constructor, from `FixtureEngine.Load`): 12.1 ms, and 25.9 ms under coverlet, while a 15-step window's steps take about 2 ms. Every 0.5 s agreement window (`InProcessAgreementRunner.Windows` through `StreamRunner.RunWindow`, 2,245 windows per fixture work directory) and every US1.10 restart (`ServerResetCheck`, 245 per catalog) opens a new world and pays that `Load`. In `SelectionRunInputTests` alone, 342 of its 691 CPU seconds were the test process's own, and 15 of 25 of its running stack samples were in that constructor; in `SelectionRunDivergenceTests`' run 4 of 4, in `FaultTableTests` 5 of 8. Bepu's step re-adds the 99,000-triangle mesh static every call, as its pinned history-free mode `clear-and-readd-every-substep` does: 31 of 40 samples of its `VehicleStepAllocationTests` rows were in Bepu's `Mesh.ComputeBounds` under `BepuEngine.ClearAndAddShapes`. In 015's `VehicleStageAllocationTests` 256-vehicle rows, 28 of 46 samples were in the wheel model and 15 in `VehicleContacts.Derive`, 12 of those in `ChassisBox.Separation`.
- No cut is needed for the budget. If time must come off later, these keep every row, assertion, rate and window, and every committed stream, golden case and output byte-identical:
  - **Build the fixture's static triangle index once per factory** (production, pure performance): `FixtureEngineFactory` keeps the face list and grid of the triangle set it last indexed and every instance it creates shares it read-only, so `Load` only confirms the triangles are that set and sizes the per-body buffers; and `InProcessAgreementRunner.Windows` decodes each stream and collision world once per stream (`StreamRunner.RunWindow`'s overload that takes decoded worlds). The index is a pure function of the triangles, so results are bit for bit the same, which `streams verify --engine fixture` and the content commands prove. Estimated at about 410 CPU seconds over the project, so about 100 s of its CPU-bound parallel phase: about 58 s in `SelectionRunInputTests`, 15 s in `SelectionRunDivergenceTests`, 14 s in `SelectionRunServerPhaseTests`' `vehicles checks` children, 7 s in `FaultTableTests`, 6 s in `VehiclesChecksCommandTests`.
  - **One child per identical request in `SelectionRunInputTests`' shared run** (test only): its 5 candidates and 17 status inputs run, two at a time, 3 identical `vehicles checks --engine fixture` children, 2 identical `--fault browser-perturb-step-15` ones, 5 identical `vehicles lockcount` and 3 identical `vehicles allocation` ones; its launcher could run each once and give every request its outputs, the requests still recorded. About 65 CPU seconds, so about 16 s.
  - **`VehicleContacts.Within` stops at the first axis past the tolerance** (production, the core): it only asks whether `ChassisBox.Separation`, the largest of 15 axis gaps, is at most the tolerance, which is false as soon as one gap is above it; a test that returns there, on the same gaps in the same order, gives the same answer and the same events, and a pair of side-by-side neighbours 7 m apart, most of the pairs inside the bounding sphere in that test's grid, is ruled out by its first axis instead of all 15, nine of them with a square root. `ChassisBox.Separation` itself, which other callers read as a value, is unchanged. About 16 s of the serial `VehicleStageAllocationTests`.
  - **Round 1's G** (`AgreementPrepareVehicleTests`, one `agreement prepare` child per distinct command line): it is the last class of 015's parallel phase; about 5 s.
  - Nothing within T133a's rules is left in `VehicleStepAllocationTests` (145 s alone on one core: its Bepu rows' cost is the pinned history-free rebuild, its fixture rows' the instrumented step), `BepuServerChecksTests` (its catalog already runs once per test run) or `SteadyStateSourceTests` (E already shares each row's recording).
- The coverage directories of these runs were deleted once read. No file under `simcore/` or anywhere in the repository changed.

### The budget, the timeout and the result (2026-12-13)

- **The budget changed.** On 2026-12-07 the maintainer decided that the `.NET` job may run up to an hour. The slice therefore raises the `dotnet` job's `timeout-minutes` in `.github/workflows/dotnet.yml` from 30 to 60, and the job keeps a 25% margin under the new limit, about 45 minutes. The old budget was 6 added minutes under a 30-minute timeout, based on about 21 minutes for the job on `main`. The new one is at most 1,800 s (30 minutes) of added test time on 4 cores, measured with coverage, as CI runs it. `tasks.md` T133a, T136 and T143, the Phase 10 goal and the Delivery table, and `plan.md`'s Delivery and its "T133a:" decision bullet now say so.
- **`main`'s job.** The last successful `dotnet` run on `main` (514baf0, Actions run 45809661546) took 15 min 12 s (912 s): 13 min 13 s in "Test with coverage" and 1 min 13 s in "Check formatting".
- **The coverage finding and its fix.** No checkpoint before T133a had run the vehicle tests with coverage, and CI always does (`dotnet test MmoEngine.sln --no-build --collect:"XPlat Code Coverage"`). `coverlet.collector` instruments the assemblies beside the tests in place. As a result, the tests' `simcore` child processes ran instrumented code and their assembly scans saw coverlet's tracker. The first coverage run did not finish in over 3 hours and failed 7 tests: six `VehiclesChecksCommandTests` children were killed at the 5-minute timeout, and `FixtureEngineTests.StepsOnTheCallingThread` found coverlet's `Thread.Sleep`. Every child now runs the CLI project's own build output (`SimcoreCli.ShippedSimcore`), and every scan reads its project's own build output (`RepoPaths.BuildOutput`). Both test projects also record first hits only, set in `vehicles.runsettings` and `coverage.runsettings`. No timeout, assertion, row or test changed.
- **The cuts and their times.** None drops a row, an assertion, a rate, a window or a test: the vehicle project lists the same 1,441 test cases before and after. Each cut leaves every committed stream, golden case and output byte-identical: `streams verify` (19 match), `--engine fixture` and `--engine bepu` (14 match each), `vehicles content generate` and `golden write` all leave `git diff --exit-code simcore/` clean.
  - **A.** The `src/MmoEngine.SimCore*` projects compile optimized, set in `Directory.Build.props`.
  - **B.** Each `FaultTableTests` row runs US1.8 and US1.10 on its shortest committed stream.
  - **C.** One shared selection run serves `SelectionRunServerPhaseTests`' rows.
  - **D.** The shared divergence run is an assembly fixture.
  - **E.** Each `SteadyStateSourceTests` row's run is recorded once.
  - **F.** The fixture's segment test exits early and computes each face's plane once.
  - **G** was not made.

  Summed test seconds with coverage, in the whole-project runs:

| Class | Cuts | Before (round 1) | After (round 2) |
|---|---|---:|---:|
| `FaultTableTests` | A, B, F | 4,454 | 231 |
| `SelectionRunServerPhaseTests` | A, C, F | 3,130 | 193 |
| `SelectionRunInputTests` | A, D, F | 2,970 | 178 |
| `SteadyStateSourceTests` | A, E, F | 2,900 | 135 |
| `SelectionRunDivergenceTests` | A, D, F | 1,495 | 140 |
| `VehicleStageAllocationTests` (015's project, serial) | A | 1,268 | 101 |
| `VehicleStepAllocationTests` (serial) | A, F | 998 | 145 |
| `VehicleStreamGeneratorTests` | A, F | 618 | 54 |
| `VehiclesChecksCommandTests` | A, F | 613 | 109 |
| `FixtureChecksTests` | A, F | 443 | 31 |

Whole projects with coverage on 4 cores, every test passing in each run:

| Project | Before the cuts | After the cuts |
|---|---:|---:|
| `tests/MmoEngine.SimCore.Vehicles.Tests` | 6,638 s (1 h 50 min 38 s) | 643 s (10 min 43 s) |
| `tests/MmoEngine.SimCore.Tests`, this branch | 1,933 s (32 min 13 s) | 192 s (3 min 12 s) |
| `tests/MmoEngine.SimCore.Tests`, `origin/main` | 1,074 s (17 min 54 s) | 1,074 s |
| Added: vehicles + (branch - `main`) | 7,497 s | **-239 s** |

- **Projected job time.** `main`'s 912 s plus the -239 s the slice adds gives 673 s, about 11 min 13 s. That is 48 min 47 s under the 60-minute timeout and 33 min 47 s under the 45 minutes the 25% margin allows.
  - **A conservative bound.** It counts none of 015's project's speed-up and adds the whole vehicle project to `main`'s job: 912 + 643 = 1,555 s, 25 min 55 s. That is still 19 min 5 s under 45 minutes. The bound covers the gap between these local 4-core times and CI's runner.
  - **What is not counted.** The analyzer and WebAssembly test projects, which the slice also changes, take 22 s and 3 s in all without coverage. They are not part of T133a's measurement.
- **The `dotnet.yml` change.** `git diff origin/main -- .github/` changes one line: `timeout-minutes: 30` becomes `timeout-minutes: 60` in the `dotnet` job. It is the slice's only guarded path. `tests/workflows/test_dotnet_workflow.py` already accepts 1 to 60, and `python3 -m unittest discover -s tests/workflows -v` passes (207 tests). The pull request therefore merges through T143's guarded-path branch: the independent automated review, then the session's squash-merge through REST, since `auto-merge.yml` declines a guarded path and 300 or more changed files, then one push notification.

## Spec artifacts (T137, T138)

`spec.md`'s status is "Slice 1 implemented; slice 2 (Jolt, browser builds, CI jobs, decision) pending".
Every item only slice 2 can test is in its new section "Planned for slice 2: not yet built, no test on
main", with its ID; its place in the text keeps a one-line pointer, so the scenarios keep their numbers.
plan.md's "Deviations from the spec's text" are applied (Bepu's prerelease pin, the linker startup objects
and header-instantiated runtime-library code, Rapier's static linking, FR-027's gate 9 sentence, FR-037's
skipped-phase sentence, FR-034's managed path with `ManagedLockCheckTests`' self-test, Mono.Cecil 0.11.6
under Licensing), and the Assumptions bullet "Settled in slice 1's implementation" records each behavior,
message and name the implementation settled differently from the text. 015's `spec.md` notes version 2
where it named only version 1 (FR-016, FR-020, US2 scenario 5, US6 scenario 2, Recorded stream). Each
slice-2 section of `quickstart.md` opens with "Planned for slice 2, not on main yet."

| Check | Command | Result |
| --- | --- | --- |
| Phase 1-9 tasks checked off | `sed -n 120,450p tasks.md \| grep -c '^- \[X\] T'`; the same with `'^- \[ \]'` | 138 checked; the unchecked grep exits 1 |
| Build before listing | `dotnet build MmoEngine.sln -warnaserror` | exit 0, 0 warnings, 0 errors |
| Test listings | `dotnet test tests/<project> --no-build --list-tests` for `MmoEngine.SimCore.Vehicles.Tests`, `MmoEngine.SimCore.Tests`, `MmoEngine.SimCore.Analyzers.Tests`, `MmoEngine.SimCore.Wasm.Tests` | each exit 0 |
| Every slice-1 `Class.Method` of the Scenario coverage table is listed | `grep -F <Class.Method> <listings>` per name | 140 exit 0; the 27 that exit 1 are all slice 2's (Jolt, committed report, browser exports, benchmarks, winner checks, fit-check command, measurement and parallel-evidence runs); no test renamed |
| Each row naming a slice-2 task has its scenario in the planned section | `grep -F "<USn scenario m>"` or `"<USn Independent Test>"` on the section, 28 rows | each exit 0 |
| Each FR and SC a slice-2 task cites is in the planned section | `grep -F <id>` for FR-001, 011, 020-025, 027, 029, 031, 034, 035, SC-001-003, 005-008 | each exit 0 |
| FR-034's managed bullet | `grep -F "instrumented copy"` on the bullet | exit 0 |
| The old managed text is gone | `grep -F "covers the methods the step reaches" spec.md` | exit 1 |
| T130's test after the edits | `dotnet test tests/MmoEngine.SimCore.Vehicles.Tests --no-build --filter "FullyQualifiedName~QuickstartTests"` | Passed 1, Failed 0 |

## Audits (T135, T136)

T135 audits slice 1's tests and fixes every hit at its cause. It found two `Path.GetTempPath` calls in the vehicle
tests. `EngineCatalogStreamsTests.EachEngineHasItsFolderUnderTheStreamsRoot` now takes its root from
`TempDirectories.Create`. `NuGetCollectorTests.InventoryIsCanonical` still holds the inventory to never naming the
system's temporary folder, and now reads that folder from `TempDirectories.SystemTemp`, a new member of 015's linked
helper that `Create` also uses. No assertion changed. 015's benchmark dry-run collection also disables
parallelization. It is 015's, unchanged here, and it keeps its reason, so T135's collection clause now covers the
collections slice 1 adds or joins (`plan.md`, "T135:").

| Task | Command | Exit | Summary |
| --- | --- | --- | --- |
| T135 | `grep -rnE "Skip *=\|Assert\.Skip\|SkipUnless\|SkipWhen" tests/MmoEngine.SimCore.Vehicles.Tests tests/MmoEngine.SimCore.Tests tests/MmoEngine.SimCore.Analyzers.Tests --include=*.cs` | 0 | One line: 015's `tests/MmoEngine.SimCore.Tests/Math/ExhaustiveSweepTests.cs:80`, the opt-in exhaustive sweep |
| T135 | `grep -rn "Path.GetTempPath" tests/MmoEngine.SimCore.Vehicles.Tests` | 1 | Prints nothing after the fix. Before it, two lines: `Engines/EngineCatalogStreamsTests.cs:24` and `License/NuGetCollectorTests.cs:162` |
| T135 | `grep -rln "Path.GetTempPath" tests/MmoEngine.SimCore.Tests` | 0 | Only `Support/TempDirectories.cs`, the helper the vehicle project links |
| T135 | `grep -rnE "\.Sample\b" tests/MmoEngine.SimCore.Vehicles.Tests tests/MmoEngine.SimCore.Tests tests/MmoEngine.SimCore.Analyzers.Tests --include=*.cs` | 0 | One CsCheck `Sample`: 015's `DecoderPropertyTests`, seeded per iteration with `new PCG(i, Seed)` from its `const` `Seed`. The other hits are `Heightfield.Sample`, not CsCheck. The vehicle tests call no CsCheck `Sample` |
| T135 | `grep -rn "DisableParallelization *= *true" tests/MmoEngine.SimCore.Vehicles.Tests tests/MmoEngine.SimCore.Tests tests/MmoEngine.SimCore.Analyzers.Tests --include=*.cs` | 0 | Three collections, each with its reason: the vehicle project's `ZeroAllocationCollection` (slice 1's, for `VehicleStepAllocationTests`), 015's `ZeroAllocationCollection` (which slice 1's `VehicleStageAllocationTests` joins) and 015's `BenchmarkDryRunCollection` (unchanged) |
| T135 | `dotnet build MmoEngine.sln -warnaserror` | 0 | 0 warnings, 0 errors |
| T135 | `dotnet format MmoEngine.sln --verify-no-changes` | 0 | No changes |
| T135 | `dotnet test tests/MmoEngine.SimCore.Vehicles.Tests`, run 1 | 0 | Passed 1,441, Failed 0, Skipped 0 (7 min 6 s, 435 s wall) |
| T135 | `git status --porcelain simcore/ specs/` after run 1 | 0 | Empty |
| T135 | `dotnet test tests/MmoEngine.SimCore.Vehicles.Tests`, run 2 | 0 | Passed 1,441, Failed 0, Skipped 0 (7 min 12 s, 442 s wall) |
| T135 | `git status --porcelain simcore/ specs/` after run 2 | 0 | Empty |
| T136 | `git diff --name-only --no-renames origin/main...HEAD \| grep -E '^\.github/\|^\.routines/\|^\.claude/\|^\.specify/memory/constitution\.md$\|(^\|/)CLAUDE\.md$\|^docs/architecture/server-architecture\.md$\|^infra/'` | 0 | Exactly `.github/workflows/dotnet.yml`, T133a's change |
| T136 | `git diff origin/main...HEAD -- .github/` | 0 | One line in the `dotnet` job: `timeout-minutes: 30` becomes `timeout-minutes: 60` |
| T136 | `git diff origin/main...HEAD -- Directory.Packages.props` | 0 | T002's comment plus three `PackageVersion` lines: `BepuPhysics` 2.5.0-beta.33, `BepuUtilities` 2.5.0-beta.33, `Mono.Cecil` 0.11.6. No existing version changed |
| T136 | `grep -E "<license\|<id>\|<version>" ~/.nuget/packages/{bepuphysics,bepuutilities}/2.5.0-beta.33/*.nuspec ~/.nuget/packages/mono.cecil/0.11.6/mono.cecil.nuspec` | 0 | `BepuPhysics` and `BepuUtilities` `<license type="expression">Apache-2.0</license>`; `Mono.Cecil` `<license type="expression">MIT</license>`. Matches research.md R1 (Bepu, Apache-2.0) and R16 (Mono.Cecil 0.11.6, MIT) |
| T136 | `sha256sum ~/.nuget/packages/{bepuphysics,bepuutilities}/2.5.0-beta.33/*.nupkg` | 0 | `9c1db047…3f1d03` and `d1cf1bb2…122c26ea`, the hashes research.md R1 records |
| T136 | `git diff --name-only origin/main...HEAD -- '*package.json' '*package-lock.json'` | 0 | Prints nothing: no npm manifest changes |
| T136 | `git diff --name-only --no-renames origin/main...HEAD \| wc -l` | 0 | 539 changed files, counted on the pushed commit |
