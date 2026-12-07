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
