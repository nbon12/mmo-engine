# Implementation Plan: Vehicle Physics Engine Selection

**Branch**: `016-vehicle-physics-selection` | **Date**: 2026-11-23 | **Spec**: [spec.md](spec.md)

**Input**: Feature specification from `/specs/016-vehicle-physics-selection/spec.md`

## Summary

This builds Phase 1 sub-spec 3 (nbon12/mmo-engine#12), vehicle physics slice: choose the vehicle physics
engine among BepuPhysics2, Jolt and Rapier with an agreement-and-cost test, and record the result as gate
9's "Vehicle physics engine" decision. It reuses feature 015's shared core, formats, analyzer, agreement
runners, `simcore` CLI and `SimCore` workflow.

- **One vehicle model, owned by the core.** A raycast-wheel model in `src/MmoEngine.SimCore/Vehicles/`,
  under the full analyzer: command mapping, steering, wheel rays through the core's `SegmentQuery`,
  suspension and tire impulses, contact events, the bounds fault and the canonical state. Each engine
  holds only one rigid chassis box per vehicle and resolves its contacts (research R2). The engines'
  own vehicle layers were measured to be different vehicles, and Jolt's carries hidden state.
- **History-free stepping.** Each adapter runs its engine so that nothing but the canonical state
  carries over between steps: Bepu clears and rebuilds every step, Jolt writes the canonical state into
  persistent bodies with warm starting and the pair cache off, Rapier would build a fresh world (R5).
  Reset equivalence is then a property of the engine-neutral canonical state.
- **Formats.** Canonical state version 2 (version 1's bytes, then vehicles), stream version 2 (engine
  identity, vehicle rules revision, a vehicle config block, both hashes per step) and step record
  version 2; version 1 and its 19 streams are untouched and pinned by a committed SHA-256 manifest.
- **Adapters and builds.** Bepu runs in process on the .NET runtime in both builds, its server pinned to
  128-bit vectors. Jolt is our C++ shim over pinned Jolt v5.7.0 with cross-platform determinism and a
  no-lock single-threaded platform header: a `.so` through `[LibraryImport]` on the server, and its own
  Emscripten module through `[JSImport]` with byte MemoryViews in the browser, in all three build modes.
  Rapier fails the license scan at its latest release (foldhash, Zlib), so it is NotTested
  (`FitCheckFailed`, c) and its shim is not built (R12).
- **A fixture engine** with a committed fault table tests every check, status, the divergence measurement
  and the orchestration on `main`, whatever the real engines do (FR-035).
- **The selection** (`simcore vehicles select run`, a 120-minute CI job) evaluates every candidate on
  every required build of every mode, measures costs and download sizes, and writes a validated report;
  `simcore vehicles decide` applies FR-026 per mode and writes the decision record, which an agent
  commits; a staleness check and a per-mode vehicle agreement gate keep it true.

The six research threads prototyped every hard part ([research.md](research.md)): cross-build agreement
for Bepu (interpreted modes) and Jolt (all modes), the Bepu AOT crash, history-free reset equivalence in
all three engines, the vector-width settings, Jolt's lock count with and without the platform header,
the `[JSImport]` crossing and engine-module loading in every mode, the vehicle model's flat checks, and
the license scan's collectors and classifier.

## Technical Context

**Language/Version**:

- C# on .NET 10 (`global.json` 10.0.100, `rollForward: latestPatch`).
- C++17 for the Jolt shim: clang 18 (server), Emscripten 3.1.56 from the .NET 10.0.15 packs (browser).
- JavaScript ES modules on Node 22 (runners, engine glue). Bash for build and CI scripts.
- Python 3 for the workflow tests and the Emscripten license-table generator.
- Rust 1.97.0 is pinned in Rapier's manifest-only crate; no Rust is compiled (research R12).

**Primary Dependencies**:

- New, shipped: `BepuPhysics` and `BepuUtilities` **2.5.0-beta.33** (Apache-2.0), referenced only by the
  Bepu adapter (research R1); **Jolt Physics v5.7.0** (MIT), built in CI from a pinned commit, never
  vendored.
- New, tooling only: `Mono.Cecil` **0.11.6** (MIT), referenced only by `MmoEngine.SimCore.Vehicles.Selection`
  for the managed lock test (R16); the Emscripten 3.1.56 packs `Microsoft.NET.Runtime.Emscripten.3.1.56.{Sdk,Cache,Node}.linux-x64`
  **10.0.15** (MIT, from nuget.org), a toolchain whose linked libraries are scanned (R18, R19).
- Declared, never built: `rapier3d` =0.36.1 (Apache-2.0) in a manifest whose graph includes `foldhash
  0.2.0` (Zlib), which Principle VII does not allow without a PATCH amendment.
- Existing: `System.IO.Hashing`, FluentValidation, System.CommandLine, Serilog, xunit.v3, CsCheck,
  coverlet, BenchmarkDotNet 0.15.8, `Microsoft.CodeAnalysis.CSharp` 5.0.0, `@playwright/test` 1.63.0.

**Storage**: N/A. Committed files under `simcore/vehicles/` and `simcore/baseline/`: the vehicle
configuration, selection configuration, engine pin files, the vehicle test world, each engine's streams,
fixtures, the selection report and the decision record.

**Testing**:

- xUnit v3 Theories over each candidate, scenario, step rate (20, 30, 60 Hz), required build, build
  mode, status row, fixture fault and each branch and band boundary of the decision rule.
- Golden-fixture round trips and refusals for the version 2 formats; the version 1 baseline manifest.
- Zero-allocation tests for every candidate's vehicle step (FR-025); the lock test (FR-034), native and
  managed, each with its own self-test.
- Roslyn backstop compiles of each adapter with its declared exemption only.
- Native: `ctest` with clang source-based coverage (LCOV) for the Jolt shim; `tests/MmoEngine.SimCore.Vehicles.Native.Tests`
  (outside the solution) in the `vehicle-engines` job.
- `node:test` and Playwright agreement runs per build and mode; Python `unittest` for the workflow.
- Every test is in process except the fresh-process runs, the native and wasm builds and the browser runs,
  which use unique temporary directories and dynamic ports (Principle VIII).

**Target Platform**: The server build in process on Linux x64 (.NET 10, the continent server's
platform); the browser build as .NET WebAssembly in a dedicated Web Worker and in Node 22, in the three
modes `interp-prebuilt`, `interp-relinked` and `aot`; CI on GitHub-hosted `ubuntu-latest`
(`gha-ubuntu-latest-x64`).

**Project Type**: Shared gameplay library extensions (core vehicle model and formats), engine adapters
and browser hosts, and tooling (CLI, selection, runners, benchmarks, CI jobs).

**Components Touched**: The shared simulation core and its tooling. No running component changes; the
continent server (sub-spec 5), combat netcode (sub-spec 6) and the browser client (sub-spec 8) consume
the chosen engine later, and gate 9 (sub-spec 9) reads the record.

**Roadmap Phase**: Phase 1 (one region per server), sub-spec 3, vehicle physics slice.

**Performance Goals**:

- The vehicle step stays well inside the region tick (Tick Budget below): with 64 vehicles an estimated
  0.5–2 ms of the 33 ms budget, depending on the engine.
- The deciding number, one predicted vehicle per browser frame in a Chromium Worker, is measured and
  recorded, never gated (Principle VI).
- The chosen engine's vehicle agreement job finishes in under 15 minutes per mode, and the selection run
  in under 120 minutes (SC-007); each job's `timeout-minutes` enforces it.

**Constraints**:

- 015's determinism rules and analyzer for every managed line of the vehicle step; the engines' own
  determinism settings (Bepu single-threaded with the 128-bit pin, Jolt cross-platform deterministic,
  `-ffp-contract=off`) for the rest, checked by the agreement suite.
- Zero managed allocation per step after warm-up (FR-025); the native shims allocate from a per-world
  arena (R17).
- No lock or blocking synchronization in any candidate's step (Principle II, FR-034), shown by the lock
  test.
- Engines step on the calling thread, sleeping off, history-free (R5); the chassis is an unrounded box;
  statics are exactly the core's triangles (FR-006, R4).
- Version 1 formats, streams and `RulesRevision` unchanged (FR-015); 015's `agreement` and `measure`
  jobs unchanged (FR-029).

**Scale/Scope**:

- Up to 256 vehicles per world (`vehicles.maxVehicles`); streams use up to 8, benchmarks 1, 16, 64 and
  256.
- Per engine: 14 committed named streams plus 50 generated seeds of 8 vehicles for 20 s.
- Three real candidates and the fixture engine (plus its perturbed browser variant) in the selection.
- New projects: 9 in `src/`, 3 test projects, 1 benchmark project; one C++ shim; four folders in
  `tools/vehicles/`.

## Constitution Check

*GATE: passed before Phase 0 research; re-checked after Phase 1 design (below, all pass; the justified
items are in Complexity Tracking).*

- **Component and stack fit** (I, XII, Web Surfaces): Passes. The work extends the shared simulation
  library that continent servers and the browser client run: C#/.NET on the server, .NET WebAssembly in a
  Web Worker in the browser. Jolt is a C++ library linked in process through P/Invoke and run as its own
  WebAssembly module beside the .NET runtime, which keeps the one-process-per-continent model (I): no
  service, no network hop. No web surface is added (XII), and the real-time path adopts no web-hosting
  choice.
- **Region ownership and single writer** (II, III): Passes, with the native engines' mechanical check in
  Complexity Tracking. The core still owns no state between steps; a vehicle world, the engine's world
  included, has one writer: the region that owns the vehicles (sub-spec 5) or the client Worker that
  predicts its own vehicle. Effects within a step apply in a fixed order: vehicles in ascending ID, wheels
  in fixed order, contact events by ascending pair (data-model.md, World step order). No lock: MMO1006
  holds in the core, the fixture and every adapter with no exemption; the engines step on the calling
  thread with no job system; Jolt's platform header removes its 31 lock calls per step without changing
  its sources (R10); the lock test counts what the native and Bepu code actually takes (R16). No
  cross-region work is added.
- **Interaction classes and claims** (III, Architecture Constraints): Passes. Vehicle-to-vehicle and
  vehicle-to-terrain collisions are instant interactions resolved by the owning region inside its tick.
  No claim, claim radius, portal or bridging change; the ground-vehicle claim radius stays the
  simulator's (013).
- **Regionizer invariants** (Architecture Constraints): N/A for this slice, which defines no region
  data: `SimWorld` is the composition for tests, the agreement suite and the client Worker. Phase 2's
  merge and split callbacks will need to load a vehicle exactly into another world; every winner must
  pass server reset equivalence (US1 scenario 10), the record states it (FR-027), and Jolt's body IDs are
  a function of the vehicle ID so a merge keeps them (R5, R11).
- **Tick budget and performance** (VI): Passes. Costs are stated and labelled in Tick Budget and Evidence.
  The vehicle step allocates nothing after warm-up, tested per candidate; buffers are world-owned and
  sized from the configured maxima; the per-vehicle state is fixed-size arrays that a region's
  structure-of-arrays storage can hold. Benchmarks (FR-023) and zero-allocation tests (FR-025) are
  planned. No blocking I/O. Degradation: the step runs at the configured rate, 20 Hz included; a live
  rate change is out of scope, as in 015.
- **Authority, netcode and trust** (IV): Passes. The server stays authoritative; the client runs the same
  engine to predict its own vehicle. Every vehicle command is decoded with 015's strict length and
  version checks and validated by 015's rules before it affects state (FR-008); streams, states,
  configurations and collision files are untrusted, decoded with bounded counts and no partial result;
  the native and JavaScript boundaries check every length and count before anything crosses. Wire size
  and rate limits stay with sub-specs 4 and 7.
- **Persistence and ownership** (V): N/A. Nothing is persisted; every artifact is a committed file.
- **Contracts and protocols** (Engineering Standards): Passes. The version 2 formats begin with the
  container's identifier and version, have golden fixtures and refusal fixtures
  ([contracts/vehicle-formats.md](contracts/vehicle-formats.md)), and version 1 stays readable beside
  them (version tolerance). The input command and collision formats stay at version 1. The engine ABI,
  the selection report, the decision record, the selection configuration and the status table have
  documented, validated shapes ([contracts/](contracts/)).
- **Licensing and clean room** (VII): Passes, with the platform-runtime reading in Complexity Tracking.
  Every new shipped dependency is MIT or Apache-2.0 (Bepu, Jolt, Mono.Cecil as a tool); every component a
  candidate adds is scanned (FR-031, [contracts/license-scan.md](contracts/license-scan.md)); Rapier's
  graph includes foldhash (Zlib), so Rapier is never built or linked and foldhash is reported as a PATCH
  amendment candidate (R12). Jolt is fetched by commit and only `Jolt/` is compiled; its LGPL-3.0 assets
  are never copied. No GPL, LGPL or AGPL code was read; design sources are in
  [research.md](research.md#design-sources).
- **Evidence and open decisions** (VI, Architecture Constraints): Passes. No tuning value is set: vehicle
  values are placeholders in the validated vehicle configuration, thresholds are placeholders in the
  validated selection configuration, and every cost is a measurement with its runner class, build mode
  and engine identity, or a labelled estimate. Open decision 3 (tick rate) stays open: vehicles step at
  the configured rate, tested at 20, 30 and 60 Hz. Open decision 5 is untouched (projectiles do not hit
  vehicles); 4 and 9 are untouched. Gate 9's WebAssembly build mode stays open (the rule runs per mode
  and a mixed result is conditional), and so do parallel phases (engines are single-threaded; the record
  carries FR-027's evidence). The vehicle physics engine is not an open decision (spec Clarifications).
- **Operations** (Engineering Standards): Passes for a library and tools. The vehicle configuration is
  validated by the core's rule table on every build and by FluentValidation on the server (fail fast);
  the selection configuration by FluentValidation; `simcore` validates its options and
  `DOTNET_ENVIRONMENT` as in 015, logs Serilog compact JSON to stderr, and refuses to start a Bepu
  command without the vector pin. Sentry, OpenTelemetry, Agones and health endpoints are N/A: no service
  runs. The vehicle step logs nothing.
- **Security** (Engineering Standards): Passes. Decoders bound every count before allocating and never
  return a partial result; engine sources and toolchains are pinned by commit, version and checksum
  (FR-002); the CI jobs run with `contents: read` and SHA-pinned actions; the engine module is checked
  against its SHA-256 before it is instantiated (R14). Authentication and authorization are N/A for a
  library and tools.
- **Testing discipline** (VIII, Testing Standards): Passes. Tests are written first (tasks.md orders each
  red test before its green task). Simulation tests step a fixed rate and seed and advance the steps each
  scenario implies (the contact event's step, the landing's window, the window restarts). Data variations
  are Theories. Tests are parallel- and rerun-safe (unique temporary directories, dynamic ports, child
  processes with their own work directories). Persistence and Testcontainers are N/A. Parallel
  equivalence is N/A: no parallel phase is added; FR-027's thread runs are evidence, never a status.
- **CI/CD and documentation**: Passes. The .NET workflow builds, formats and tests every new project in
  the solution, with the 95% changed-file coverage gate; the Jolt shim's C++ is covered by its own
  toolchain's coverage in the `vehicle-engines` job, which reads LCOV through an additive change to
  `tools/coverage_gate.py` (R28). The `SimCore` workflow gains six jobs and keeps 015's two unchanged
  ([contracts/ci-jobs.md](contracts/ci-jobs.md)). A patch-notes entry ships with each pull request. Sonar
  and Codecov still wait on the owner's accounts, as before.
- **Executable and living specs** (IX): Passes at each merge. Every acceptance scenario and Independent
  Test maps to a named automated test in `tasks.md`; real engines' verdicts are evidence in the committed
  report, and the checks, statuses and orchestration are tested on the fixture engine and fixture
  inputs, with the winner's checks a real test on `main` (US1 scenario 14, the `vehicle-winner-checks`
  job). Slice 1's spec.md lists the slice-2-only items under "Planned for slice 2: not yet built, no test
  on main", as 015 did, and slice 2 moves them back. The implementing pull requests update spec.md where
  this plan departs from its text (Decisions below) and 015's spec.md where its text names only
  version 1.
- **Spec independence and parallelism** (X): Passes. One hard dependency, already met: 015's core,
  formats, runners, CLI and workflow, merged on `main`. No sibling of sub-specs 4 to 9 must land first.
  Sub-spec 6 depends on this record only if it is NonExact (the provisional flag names its missing
  correction-distance measurement); that dependency is documented here and must be documented in
  sub-spec 6's `plan.md` when it is written. Gate 9 reads the record.
- **Incremental delivery** (XI): Passes. A focused Phase 1 slice in two pull requests (Delivery below),
  with region-ready code: the vehicle step's state in and state out, one writer, no locks.
- **Autonomous delivery** (XIII): Passes. Every check is a test or a CI job; the selection runs in CI;
  the decision is computed by a command and committed by an agent; expected hashes change only through
  `simcore streams record --reason`; nothing is assigned to a person. Questions only the maintainer can
  settle (the platform-runtime reading of Principle VII, a foldhash amendment, upstream bug reports) are
  patch-notes follow-ups that never block the merge.

## Tick Budget and Evidence

Sandbox numbers are from the research threads (4-vCPU Xeon at 2.1 GHz, .NET SDK 10.0.115, Node 22),
labelled as measurements on the sandbox, not on the runner class. The selection run's report replaces
them with runner-class measurements (FR-023, FR-024).

| Work item | Estimate or measurement | Source | Share of the region tick budget (33 ms) or frame (16.7 ms) |
|-----------|-------------------------|--------|------------------------------------------------------------|
| Core wheel model per vehicle per substep (4 segment queries, impulses, 4 tire passes) | estimate: 1–3 µs x64 | estimate, from 015's segment-query class of cost | 64 vehicles: 64–192 µs, 0.2–0.6% |
| Bepu engine step, clear-rebuild | measurement (sandbox): one box persistent 20 µs; two demo cars (10 bodies, 32 joints) clear-rebuild 245 µs. estimate for one chassis body per vehicle: 30–60 µs at 1 vehicle, 0.5–1.5 ms at 64 | research R5, R9 | 64 vehicles: 1.5–4.5% (estimate) |
| Jolt engine step (rigid chassis only) | measurement (sandbox): 7.1 µs mean for 1 vehicle with Jolt's own vehicle constraint, 212–225 µs for 16 through P/Invoke; estimate without the constraint: lower | research R10, R24 | 64 vehicles: estimate 0.3–0.9 ms, 1–3% |
| Rapier history-free step (follow-up only) | measurement (sandbox): 11.4 µs at 1 vehicle, 301 µs at 64, with its raycast controller | research R5 | not built |
| Server crossing (P/Invoke) per substep | measurement (sandbox): about 30 ns per call | research R14 (N2) | negligible |
| Contact derivation, all pairs | estimate: bounding-sphere reject then a box SAT test; 64 vehicles (2,016 pairs) about 10 µs, 256 (32,640 pairs) about 150 µs | estimate | 256: 0.5% |
| State hash, version 2 | estimate: 015's 129 ns per 512 B, so +30 ns per vehicle | estimate from 015 R13 | negligible |
| Browser: one predicted vehicle per frame | measurement (sandbox, engine step only, no core wheel model): Jolt 16–20 µs in Node prebuilt; Bepu 330 µs (one box, persistent) in Node prebuilt and 470 µs in a Chromium Worker | research R14, R9 | Jolt about 0.1%, Bepu about 2–3% of a frame, before the wheel model |
| Browser crossing (`[JSImport]`, two MemoryViews) | measurement (sandbox): 1.5–2.0 µs per call | research R14 | about 0.01% |

- **Allocations**: every buffer is world-owned and sized at world creation from `vehicles.maxVehicles`
  and the static triangles: the vehicle arrays, the next-state copy, the body crossing buffers, the
  contact and rejection event buffers (capacity 8 × and 1 × the maximum), Bepu's `BufferPool`, and the
  native arena. `Load` and `Begin` may allocate; `Step` never does. Zero-allocation tests run ten
  windows of 1,000 steps after warm-up for each candidate's vehicle step, each window 0 bytes, with
  015's one rerun rule (FR-025, SC-005).
- **Degradation**: no Delivery work. The step runs at the configured rate, 20 Hz included, with the
  configured substeps; a live 30 to 20 Hz change needs a state conversion, out of scope as in 015
  (sub-spec 5).
- **Metrics**: none added. The step returns its vehicle contacts, rejections and faults in its events and
  report for sub-spec 5 to count and export. Contact derivation is O(n²) over a world's vehicles; a
  spatial index for large regions is sub-spec 5's follow-up.

## Project Structure

### Documentation (this feature)

```text
specs/016-vehicle-physics-selection/
├── plan.md
├── research.md
├── data-model.md
├── quickstart.md
├── contracts/
│   ├── vehicle-formats.md        # state v2, stream v2, step record v2, golden fixtures, baseline manifest
│   ├── vehicle-config.md         # the vehicle configuration's rule table and block
│   ├── engine-adapter.md         # IVehicleEngine, adapters, native ABI, hosts, runners, identity, analyzer
│   ├── selection-config.md       # tolerances, window, tie band, window check
│   ├── selection-report.md       # the report, statuses, measurements, fit check, validation
│   ├── decision-record.md        # the rule, the record, staleness, gate plan, fixture reports
│   ├── license-scan.md           # collectors, boundary, classifier
│   ├── vehicles-cli.md           # simcore command changes and the vehicles commands
│   └── ci-jobs.md                # the SimCore workflow's vehicle jobs
├── checklists/requirements.md
└── tasks.md                      # /speckit-tasks; not created by this plan
```

### Source Code (repository root)

```text
src/MmoEngine.SimCore/                         # the core (analyzed); additions only
├── SimCoreVersion.cs                          # + VehicleRulesRevision = 1; RulesRevision stays 1
├── Vehicles/
│   ├── Config/                                # VehicleConfig, VehicleConfigFields, VehicleConfigRelations,
│   │                                          #   VehicleConfigGuard, VehicleConfigBlock, CompiledVehicleConfig
│   ├── Engine/                                # IVehicleEngine, IVehicleEngineFactory, EngineIdentity, EngineCode,
│   │                                          #   VehicleBody, StaticTriangle, EngineResult
│   ├── VehicleState.cs, WheelState.cs, Quat.cs
│   ├── VehicleCommands.cs                     # command mapping, steering rate, reverse rule
│   ├── WheelModel.cs                          # rays, suspension, tire impulses, Gauss-Seidel passes
│   ├── ChassisBox.cs                          # oriented-box separation and penetration (SAT)
│   ├── VehicleContacts.cs                     # contact-event derivation
│   └── VehicleStep.cs                         # stages V1-V5 (data-model.md)
├── Collision/CollisionWorld.StaticTriangles.cs   # CopyStaticTriangles for the adapters
├── Formats/                                   # RecordedStream v1+v2, StateSerializer v2 layout rows, ClearEvents,
│                                              #   FormatErrorCode + VehicleRulesRevisionMismatch, EngineIdentityMismatch, EngineMissing
├── World/                                     # SimWorld with vehicles; StepFaultCode + VehicleOutOfBounds, EngineFault
└── Batch/                                     # BatchStepper.LoadVehicleConfig, StreamRunner.Run/RunWindow, StepRecord v2
src/MmoEngine.SimCore.Analyzers/               # + the per-assembly exemption (build_property.MmoDeterminismExemption)
src/MmoEngine.SimCore.Vehicles.Fixture/        # FixtureEngine, FaultTable model (analyzed, no exemption)
src/MmoEngine.SimCore.Vehicles.Bepu/           # BepuEngine, callbacks, no-op refinement scheduler (analyzed, MMO1001),
│                                              #   BepuEvidenceEngineFactory (FR-027's threaded evidence run only)
src/MmoEngine.SimCore.Vehicles.Jolt/           # IVehicleEngineCalls (its own), JoltEngine, JoltSettings, JoltNativeCalls,
│                                              #   JoltJsCalls, JoltNative, JoltJs (MMO1008 interop)
│   └── native/                                # CMakeLists.txt, build.sh, src/*.cpp (shim, ExactTriangleGridShape, arena),
│                                              #   include/Jolt/Core/PlatformBlue.h, exports.map, glue/jolt-glue.mjs, tests/
src/MmoEngine.SimCore.Vehicles.Rapier/         # IVehicleEngineCalls (its own), RapierEngine, RapierSettings and bindings
│                                              #   over the shared ABI (analyzed, MMO1008 interop)
│   └── native/                                # Cargo.toml, Cargo.lock, rust-toolchain.toml, src/lib.rs (empty): manifest only
src/MmoEngine.SimCore.Vehicles.Fixture.Wasm/   # browser hosts (not analyzed, as 015's host): VehicleExports, Program.cs
src/MmoEngine.SimCore.Vehicles.Bepu.Wasm/
src/MmoEngine.SimCore.Vehicles.Jolt.Wasm/      #   + wwwroot/engine/ from the vehicle-engines artifact
src/MmoEngine.SimCore.Vehicles.Server/         # server-only: EngineCatalog, VectorWidthGuard, EngineIdentityFingerprint,
│                                              #   VehicleWorldGenerator, VehicleScenarioCatalog, VehicleStreamGenerator,
│                                              #   SteadyStateSource (lock and allocation tests), SelectionConfig
│                                              #   (the record, which the checks read; T071 decision),
│                                              #   Checks/ (oracles, US1.1-11), DivergenceMeasurement, Coverage
src/MmoEngine.SimCore.Vehicles.Selection/      # Config/ (validator, fingerprint, WindowCheck), License/, FitCheck/,
│                                              #   Locks/ (BepuLockSites via Mono.Cecil), Allocation/ (AllocationCount,
│                                              #   the allocation evidence's window; T105), Orchestration/ (SelectionRun,
│                                              #   StatusTable, StreamMutation), Report/ (model, validator, InputFingerprint), Decision/ (rule, record,
│                                              #   staleness, gate plan)
src/MmoEngine.SimCore.Cli/Commands/            # + VehiclesCommand and sub-commands; --engine on streams and agreement
src/MmoEngine.SimCore.Cli/Agreement/           # BuildNames.VehicleRequired; manifest v2 + modes; windows compare
tests/MmoEngine.SimCore.Tests/                 # + Vehicles/ (config, wheel model, box SAT, contacts), Formats/ (v2 golden,
│                                              #   baseline manifest), World/, Batch/ (v2 records, RunWindow), Collision/,
│                                              #   Config/, Agreement/ (NotComparable), Cli/ (prepare, compare), Allocation/,
│                                              #   Architecture/ (core dependencies, stream writers); Support/SimcoreCli.cs
│                                              #   gains a RunInFreshProcess overload (working directory, environment);
│                                              #   coverage.runsettings (coverlet's SingleHit when a run collects
│                                              #   coverage, T133a)
tests/MmoEngine.SimCore.Vehicles.Tests/        # Fixture/, Checks/, Scenarios/, Bepu/ (server tests, allowlist, vector guard),
│                                              #   Allocation/, Locks/, Engines/, Architecture/ (engine neutrality),
│                                              #   Selection/, License/, FitCheck/, Decision/, Divergence/, Support/,
│                                              #   Cli/ (QuickstartTests); slice 2 adds Jolt/ and Benchmarks/;
│                                              #   links 015's Support/ helpers; references Vehicles.Server, Vehicles.Selection,
│                                              #   the CLI and, from slice 2, the benchmarks;
│                                              #   vehicles.runsettings (DOTNET_PreferredVectorBitWidth=128;
│                                              #   coverlet's SingleHit when a run collects coverage, T133a)
tests/MmoEngine.SimCore.Vehicles.Wasm.Tests/   # the hosts' exports called as plain methods (coverage)
tests/MmoEngine.SimCore.Vehicles.Native.Tests/ # outside MmoEngine.sln; real Jolt, lock-counter self-test (vehicle-engines job)
tests/MmoEngine.SimCore.Analyzers.Tests/       # + AdapterBackstopTests, exemption Theories; the harness gains the exemption
│                                              #   option, the interop generators and in-memory core and Bepu references
tests/workflows/test_simcore_workflow.py       # + the vehicle jobs; fixtures/simcore-015-jobs.json
tests/workflows/test_jolt_build.py             # build.sh's recorded outcomes: failure, timeout, fingerprint, seconds,
│                                              #   compiler (stub tools)
tests/workflows/test_publish_host.py           # publish-host.sh's recorded outcomes (stub dotnet)
tests/workflows/test_gen_emscripten_table.py   # the Emscripten license table generator
tests/workflows/test_coverage_gate.py          # + LCOV input
benchmarks/MmoEngine.SimCore.Vehicles.Benchmarks/  # world steps at 1, 16, 64, 256 vehicles per engine
tools/agreement/                               # lib/runtime.mjs, lib/server.mjs, web/worker.mjs, node/agreement.test.mjs,
│                                              #   specs/worker.spec.mjs (additive changes); node/runtime.test.mjs,
│                                              #   node/server.test.mjs (extended); lib/measure-vehicles.mjs and
│                                              #   node/measure-vehicles.test.mjs (new)
tools/vehicles/
├── ci/                                        # changed-paths.sh, publish-host.sh
├── emsdk/emsdk.proj                           # PackageDownload of the pinned Emscripten packs
├── lockcount/                                 # lockcount.c (interposer), locktestlib.c, build.sh
└── license/gen_emscripten_table.py
tools/coverage_gate.py                         # + LCOV input (additive)
simcore/baseline/015-65112ab.sha256            # FR-015's manifest
simcore/golden/stream/                         # + v2-* cases; unsupported-version moves to version 3
simcore/vehicles/
├── config/default.json                        # 015's placeholders + the vehicles section
├── selection.json                             # the selection configuration
├── content/vehicle-world.mmcd
├── engines/{bepu,jolt,rapier,fixture}.json    # pin files (engine identity)
├── streams/{fixture,bepu,jolt}/*.mmrs, REGENERATIONS.md
├── license/                                   # boundary.json, overrides.json, emscripten-3.1.56.json
├── fixtures/                                  # fault-table.json, decision/ (with evidence/), fitcheck/, license/
│                                              #   (inventories and expected results, nuget/ and, slice 2, cargo/
│                                              #   trees), statuses/ (one folder per FR-037 row input with its
│                                              #   expected.json; a stream fault holds a stream-mutation.json, never
│                                              #   stream bytes), divergence/ (record pairs with known offsets, US5),
│                                              #   check-fixtures/ (slice 2: reports for select check-fixtures)
└── selection/                                 # report.json, decision.json (slice 2)
.github/workflows/simcore.yml                  # + six vehicle jobs, workflow_dispatch (slice 2)
Directory.Packages.props                       # + BepuPhysics, BepuUtilities, Mono.Cecil
```

**Structure Decision**: The vehicle model and formats are core code, so they live in
`src/MmoEngine.SimCore/` under the full analyzer and ship in every build; the core still references only
the BCL and `System.IO.Hashing` (015's architecture test), and engines are reached only through
`IVehicleEngine`. Each engine's adapter is its own analyzed assembly with one declared exemption, so an
engine's API never leaks into the core and the license scan can attribute every added file to one
candidate. Each engine has its own browser host, so its download is measured alone and 015's host and
`agreement` job stay unchanged. Server-only tools are split in two: `Vehicles.Server` (what sub-spec 5 can
reuse: the engine catalog, content, scenarios, checks) and `Vehicles.Selection` (the selection's own
machinery, with Mono.Cecil confined to it). Native shims live inside their adapter's folder, so 015's
`src/MmoEngine.SimCore*/**` workflow filter and the changed-file coverage rule reach them.

### Decisions made during design

The spec leaves these open, or the research changed a premise. Each is decided here (with its research
item) so `tasks.md` and the implementation follow one answer.

**Integration architecture, per engine and per build mode**

| Engine | Server build | `interp-prebuilt` | `interp-relinked` | `aot` | Expected status [estimate] |
| --- | --- | --- | --- | --- | --- |
| Fixture | in process, managed | in the .NET runtime | in the .NET runtime | in the .NET runtime | Qualified (no fault) |
| Bepu 2.5.0-beta.33 | in process, managed, `DOTNET_PreferredVectorBitWidth=128` | in the .NET runtime | in the .NET runtime | NotBuilt (`BuildFailed`: mono-aot-cross assertion) | Qualified or Diverged in the interpreted modes |
| Jolt v5.7.0 | `.so` via `[LibraryImport]`, BLUE, CPD | own Emscripten module via `[JSImport]` | the same module | the same module | Qualified |
| Rapier 0.36.1 | not built | not built | not built | not built | NotTested (`FitCheckFailed`: c) |

- **Vehicle model**: one core-owned raycast-wheel model (R2); engines hold one rigid chassis body per
  vehicle. FR-005's "solver substeps" is the core's K (R3). The four wheels are solved with
  `tireSolverIterations` Gauss–Seidel passes.
- **History-free stepping** per engine is part of its identity (R5).
- **Statics**: exactly the core's triangles in every engine; Jolt through an exact-triangle user shape,
  so FR-006 holds without patching Jolt (R4).
- **One byte ABI** for native engines, one adapter with two bindings, the host passing one into the
  adapter's factory (R13, as revised below); a separate engine module per native engine in the browser,
  loaded by the runner and registered with `setModuleImports` (R14).
- **Bepu's AOT failure is reported, not worked around**: no Bepu patch, no internal force-interpret item
  (R9).

**Spec readings**

- **FR-034, Bepu**: "the methods the step reaches" are the methods the step executes, measured on an
  instrumented copy of Bepu's assemblies over the 1,000-step window; the static site list is evidence
  (R16). A static reachability scan would fail Bepu by construction.
- **FR-034, native allocation**: the shims allocate from per-world arenas whose own tests require zero
  system-allocator fallbacks; the lock test's allocator count is evidence, not a status (R17).
- **FR-030, the fit check**: criteria in the order c, b, d, f, a, e; a criterion that cannot be evaluated
  without linking a component (c) rejected is a fail with `notEvaluated` and its reason (R12). FR-001's
  "C API" for Rapier is our shim's C ABI, and FR-030 (a)'s "published C API" is Rapier's published crate
  interfaces.
- **FR-031, the boundary**: read at the component level, with glibc, the GCC runtime and libstdc++ as
  boundary packages listed in the report (R18).
- **FR-013 and US2 scenario 4**: the browser restarts at every window start and steps one window; the
  windows tile the stream, and the same runs feed the divergence measurement. The server restarts at
  every window start and steps to the end (R23).
- **FR-020**: `StepQueued` drives the first vehicle (lowest ID) when the state has vehicles, else the first
  character, as in 015.
- **FR-018**: Firefox and WebKit, optional in 015, are not run for vehicles; the required builds are the
  spec's eight.
- **FR-026**: costs are decimals with three places (µs) and bytes are integers, compared in
  `System.Decimal` (R25). FR-027's gate 9 statement: the vehicle exit criterion is met only when every
  mode is BitExact, because the build mode is open.
- **FR-027, parallel phases**: an evidence run at 1 and 4 threads for every engine that can step with
  threads and its determinism setting on, with whether it documents thread-count independence (R27).
- **US1 scenario 6's first clause** tests the core's contact derivation, not the engine; the report says
  so (R20).
- **US1 scenario 9** ("stepped twice on one engine instance") reloads one engine instance for the second
  run; every other check uses a fresh instance, so a fault aimed at one check reaches no other (R22).
  US1 scenario 8's two processes are two child `simcore streams verify --engine <e>` runs, each passing
  only when every step matches the committed hashes (contracts/vehicles-cli.md).
- **The fixture pair** (`fixture`, `fixture-perturbed`) runs through the real harness in every selection
  run and is checked by `select check-fixtures`; it never takes part in the real decision (R22).

**Formats and versioning**

- Canonical state version 2 is version 1's bytes followed by the vehicle part, so the version 1 part hash
  is a hash of the prefix (R6). Step record version 2 appends `v1PartHash`.
- Stream version 2 has a 116-byte header with the engine identity (`engine`, `release`, `fingerprint`)
  and `vehicleRulesRevision`, 015's config block unchanged, a separate vehicle config block (sections 8
  and 9), and both expected hashes per step.
- `SimCoreVersion.RulesRevision` stays 1; `VehicleRulesRevision` starts at 1; each engine's
  `adapterRevision` in its pin file is bumped by any adapter or shim change that can change results; any
  identity change makes that engine's streams NotComparable until recorded again with a reason.
- The agreement manifest goes to version 2 for vehicle work directories only; 015's work directories
  stay version 1 and `compare` prints exactly 015's lines for them.
- 015's `unsupported-version` refusal fixture moves to version 3 (FR-016).
- Vehicle IDs are in [1, 65535]; a step's begun contacts are capped at 8 × `maxVehicles`, beyond which
  the step faults with `QueryCapacityExceeded`.

**CI shape** ([contracts/ci-jobs.md](contracts/ci-jobs.md)): `vehicle-changes` (job-level path
selection), `vehicle-engines` (pinned native builds, each bounded at 15 minutes, cached by identity;
shim tests and coverage; native .NET tests), `vehicle-agreement-plan` (staleness and matrix),
`vehicle-agreement` (one 15-minute leg per mode the record names a winner for; the prebuilt leg installs
no workload), `vehicle-winner-checks` (US1 scenario 14 on `main`) and `vehicle-selection` (120 minutes,
every candidate and the fixture pair in one job on one runner class). 015's jobs are pinned unchanged by
the workflow test.

**Deviations from the spec's text, fixed in the implementing pull requests**

- "Engine releases: latest stable release": Bepu is pinned to 2.5.0-beta.33, its latest release, a
  prerelease, because 2.4.0 lacks the refinement-schedule hook (R1). The spec's assumption gains that
  sentence.
- "License scan boundary": one sentence naming the system linker's startup objects and
  header-instantiated runtime-library code as part of the boundary (R18).
- "Browser integration of Jolt and Rapier": Rapier cannot be linked statically with .NET 10's
  Emscripten on stable Rust at all (R14); the conclusion, a separate module, is unchanged.
- 015's `spec.md`: where it names only version 1 (FR-016, FR-020, the unknown-version examples).
- **FR-027, gate 9's exit criterion**: the record meets gate 9's vehicle exit criterion only when every
  build mode's outcome is BitExact, whatever each mode's winner, because gate 9's build mode is open;
  otherwise its statement names the modes whose outcome is BitExact (contracts/decision-record.md,
  `gate9`). FR-027 says only that a NonExact record does not meet it by itself; the spec gains the
  sentence in slice 1 (tasks.md T137), tested by the `partial-bitexact` and `mixed-winners` fixtures.
- **FR-034, managed path**: "A scan of the Bepu assembly … covers the methods the step reaches" becomes
  the test this plan builds: the methods the step executes are counted on a Mono.Cecil-instrumented
  copy of Bepu's assemblies over 1,000 steps after warm-up, any executed site that acquires or waits on
  MMO1006's blocking list (the T077 decision) is `TakesLock`, and the static site list is evidence, not the verdict (R16). Read statically, the text
  would fail Bepu by construction. The spec's FR-034 managed bullet and its "Adapters under the
  analyzer" assumption take the reworded text in slice 1 (tasks.md T137), with the instrumentation's
  self-test named and Mono.Cecil 0.11.6 (MIT, tooling only) listed under Licensing.
- **FR-037, `BuildNotRun`**: "a required build of it did not run" means a build the run tried and could
  not run. A required build that the agreement phase never started, because an earlier status already
  decided every mode, is `NotRun` with the reason `skipped: <status> decides every mode` and adds no
  reason (contracts/selection-report.md, Statuses). Otherwise every LicenseBlocked or Failed candidate
  whose agreement phase is skipped would become NotBuilt, against US2 scenario 10. FR-037 gains that
  sentence in slice 1 (tasks.md T137), tested by `StatusTableTests.ASkippedAgreementPhaseAddsNoReason`.

**Follow-ups for the patch notes** (the spec's four, plus what the research found; none blocks a
merge). Each is stated once (Principle XIII): slice 1's entry carries 1, 5, 6 and 7, which are known
before any selection runs; slice 2's entry points to it and adds 2 and 3 when a mode is NonExact and
4 when the crossing decided the outcome:

1. How Principle VII treats platform and toolchain runtime libraries and licenses with exceptions
   (PATCH amendment, the maintainer's call).
2. For a NonExact record: measuring vehicle correction distances under the network profiles (sub-spec 6's
   dependency on this record).
3. For a NonExact record: the cost to sub-specs 5 and 6 once vehicles and characters interact.
4. Static linking of a native engine into the .NET module, if the crossing decided the outcome.
5. A PATCH amendment naming `foldhash` (Zlib) would make Rapier a candidate; the follow-up then writes
   Rapier's shim (R12, R13) and reruns the selection.
6. `DOTNET_EnableAVX512F=0` is a no-op on .NET 10 (R8); `DOTNET_EnableAVX512=0` is the effective knob for
   015's and 014's workflows, a change to their runner-class definition.
7. Candidate upstream reports: Bepu's `Simulation.Clear()` pair-cache bug (R5) and Mono AOT's
   `TriangleCylinderTester` assertion (R9).

## Delivery

The work ships as two vertical slices, each a pull request that leaves `main` green.

1. **Formats, the vehicle model, the fixture engine, Bepu on the server, and the selection machinery** on
   `016-vehicle-physics-selection-slice-1`, cut from `main` at 514baf0. The spec artifacts already merged
   in PR #77 from `016-vehicle-physics-selection`, which is closed and takes no further commit. The slice
   holds US7 (formats, golden fixtures, baseline manifest); the core vehicle model; the vehicle world and
   scenario catalog; the fixture engine with its fault table and streams; US1 on the fixture engine and
   on Bepu's server build (with the vector guard, the member allowlist, Bepu's streams, the managed lock
   test and the zero-allocation tests); the selection configuration and window check (US5 scenario 6);
   the status table, decision rule, record, staleness check and gate plan on fixture reports (US3
   scenarios 1 to 8, 10, 11); the license classifier and the NuGet collector (US2 scenario 10 on fixture
   inputs); the fit check on fixtures and the Rapier C# adapter and manifest (US6 scenarios 2 and 3); the
   divergence measurement on committed record pairs (US5 scenarios 2 to 5); and the CLI commands. The
   existing .NET workflow runs it all; the one guarded path touched is that workflow's `timeout-minutes`
   (the CI time budget below). Its pull request also starts
   `simcore.yml` (015's `agreement` and `measure` jobs, through `src/MmoEngine.SimCore*/**`, `simcore/**`,
   `tools/agreement/**` and `Directory.Packages.props`) and `harness.yml` (`src/**`), and every one must
   pass, so 015's tests that used stream version 2 as the unknown version move to version 3 in Phase 2,
   beside the decoder change that makes version 2 decode (tasks.md T029a, T043a), and 015's rows that used
   manifest version 2 as the unknown version move to version 3 in Phase 4 beside T091 (T082a). **CI time
   budget**: on the maintainer's decision of 2026-12-07 that the `.NET` job may run up to an hour, slice 1
   raises the `dotnet` job's `timeout-minutes` in `.github/workflows/dotnet.yml` from 30 to 60, and the job
   keeps a 25% margin under it, about 45 minutes. Its last successful run on `main` (514baf0) took 15 min
   12 s, 13 min 13 s of it in its test step, so slice 1 adds at most 30 minutes (1,800 s) of test time on 4
   cores, measured with coverage, as CI runs it, and recorded in the PR body by tasks.md T133a, which also
   lists the ways to cut time without dropping a test. Measured after T133a's cuts, it adds -239 s, so the
   job is projected at about 11 min 13 s. That timeout line is a guarded path, the PR's only one, so the
   pull request merges through tasks.md T143's guarded-path branch, as slice 2 does: the independent
   automated review, then, since `auto-merge.yml` declines a guarded path (and the more than 300 files the
   pull request is expected to change), the session's own squash-merge through the REST API once
   merge-policy rules 1 to 6 hold, and one push notification. spec.md lists the slice-2-only items
   under "Planned for slice 2: not yet built, no test on main". The slice-1 patch-notes entry carries the
   maintainer follow-ups (1, 5, 6 and 7 of "Follow-ups for the patch notes" above).
2. **Jolt, the browser builds, the CI jobs and the decision**, on a new branch off `main` after slice 1
   merges: Jolt's adapter, shim, builds and native tests; the three browser hosts and the runner changes;
   the browser halves of US2, US4 and US5; the server benchmarks; the cargo, source, Emscripten and
   OS-toolchain collectors on real builds; the six `SimCore` jobs and their workflow tests; the selection
   run in CI; the parallel-phase evidence run; the committed report and decision record (US3 scenario 9,
   US1 scenario 14, SC-008); the patch-notes entry, which points to slice 1's for follow-ups 1, 5, 6 and 7
   and adds only the outcome-dependent 2 to 4; and the spec.md updates above. It touches `.github/`, so
   it gets the independent automated review before the session merges it.

`tasks.md` covers both slices.

## Complexity Tracking

| Violation | Why Needed | Simpler Alternative Rejected Because |
|-----------|------------|-------------------------------------|
| **Analyzer exemption: MMO1001 in the Bepu adapter** (FR-004) for the `System.Numerics` vector types | Bepu's API and its callbacks (`INarrowPhaseCallbacks`, `IPoseIntegratorCallbacks`) take and return `Vector3`, `Quaternion` and `Vector<float>`-wide bundles; the adapter cannot call Bepu without them | Converting at the core boundary still needs the types in the adapter; a reflection wrapper breaks MMO1008. Every other rule, MMO1006 included, stays at Error, the exemption admits only the three types' data-carrier members and lane-wise arithmetic ([engine-adapter.md](contracts/engine-adapter.md#numerics-member-allowlist)), the backstop compiles the adapter with only this exemption, and a member allowlist test bans Bepu's vendor-dependent and double-trig members (R7) |
| **Analyzer exemption: MMO1008's native-interop members in the Jolt and Rapier adapters** (FR-004) | The adapters must call native code (`[LibraryImport]`, `NativeLibrary`) on the server and `[JSImport]` in the browser; the hosts choose the binding and pass it in, so no platform query is admitted. The JSImport generator's own output calls `Unsafe.SkipInit`, which is admitted in that generated tree only | Putting the interop in an unanalyzed assembly would move the marshalling, which must be deterministic, outside every rule. The exemption admits only the interop members; time, randomness, hash order, `double`, FMA and locks stay at Error |
| **Native engine code on the tick path is not analyzed** (Principle II asks gameplay assemblies to enforce the no-lock rule mechanically) | Jolt is C++ and no Roslyn analyzer can read it | The mechanical check is the lock test (FR-034): an interposer counts every pthread lock, condition-variable, semaphore and futex call from the engine library over 1,000 steps, its own count is tested on a library that takes one mutex per step, and the shipped library's imported lock symbols must be none. Bepu's assemblies are checked the same way, by instrumented execution (R16) |
| **Jolt built for a single-threaded platform (`JPH_PLATFORM_BLUE` with our no-op lock header)** | Stock Jolt takes 31 uncontended locks per step in `PhysicsSystem::Update` whatever the job system, which Principle II forbids (R10) | Patching Jolt changes its sources and identity; accepting Failed (`TakesLock`) would remove the fallback engine on a technicality the header removes; interposing no-op locks would hide locks from the test. The header is Jolt's documented hook, recorded in the identity, and the lock test plus the linked-symbol check prove it |
| **Licensing: the platform-runtime reading of Principle VII** | Every `.so` the system linker builds contains GCC's `crtbeginS.o`/`crtendS.o` and glibc's startup objects, and the Jolt shim contains header-instantiated libstdc++ code (`GPL-3.0-or-later WITH GCC-exception-3.1`); the core-only .NET server already loads those libraries (R18) | A file-level reading would make every native candidate LicenseBlocked by the platform's own linker, which the spec rejects as "None by construction". A static libc++ build (Apache-2.0 WITH LLVM-exception) would remove the libstdc++ header code but not the startup objects, and is unverified. The component-level reading is the spec's; it decides nothing about Principle VII, and the question goes to the maintainer as patch-notes follow-up 1 |

### Decisions made during implementation

- **Pre-implementation analysis**: slice 1's planned section in spec.md (tasks.md T137) now holds every
  statement that only slice 2 can test: besides the original list, SC-001; FR-001's Jolt clause and its
  browser builds; FR-020's browser export; FR-022's browser loading; FR-027's 1- and 4-thread evidence
  run and committed-record sentence; FR-031's real browser scan, its non-NuGet collectors and its
  emmalloc bullet; FR-035's browser build; the native half of US1 scenario 12; the Jolt halves of US2
  scenario 12, US4 scenario 4 and SC-005; the measurement half of US4 scenario 5; the first sentence of
  the US6 Independent Test; SC-002's "Match in every required build" and 10-minute bound (its pinning
  test is T177); SC-003's committed-record sentence; the module-memory Edge Case; the shim clause of
  Quality gates; and the "Executable and living spec" sentence on committing the record and report.
  The ones beyond the review's list came from the index check, which reads scenarios from the
  Scenario coverage rows that name a slice-2 task (so a cross-reference such as T185's "US3 scenario
  5" is not taken for coverage) and FR and SC citations from the slice-2 task text. FR-027's record
  evidence members stay current in slice 1, because T100a tests them on fixture reports. T149's Jolt
  test gained a coverage entry so the Jolt half of US2 scenario 12 has a test.
- **Pre-implementation analysis**: each follow-up is told to the maintainer once. Slice 1's
  patch-notes entry (T140) carries plan follow-ups 1, 5, 6 and 7, with the two PATCH amendments (1
  and 5) stated with what is needed and the exact text; slice 2's entry (T198) links to it and adds
  only 2 and 3 when a mode is NonExact and 4 when the crossing decided. spec.md's Licensing bullet and
  its "Follow-ups for the patch notes" assumption now say which entry carries what.
- **Pre-implementation analysis**: the slice-1 refusal text change reaches 015's Node runner:
  `tools/agreement/node/agreement.test.mjs` checks the manifest's `unsupported-version` text, so T122
  and T127 update its `EXPECTED_REFUSALS` in slice 1, or 015's `agreement` job would fail on slice 1's
  pull request. T140 lists that change, `GoldenJson`'s stream versions 1 and 2, and `BuildNames`'
  three builds for version 2 work directories only.
- **Pre-implementation analysis**: slice 1's work branch is `016-vehicle-physics-selection-slice-1`,
  cut from `main` at 514baf0, because PR #77 merged and closed `016-vehicle-physics-selection`. tasks.md
  and this plan's Delivery say so directly rather than through T137, since the tasks header, Phase 10's
  goal and T139 are read before T137 runs. The plan's and spec's `Branch` headers keep the Spec Kit
  feature name, which is also the `specs/` directory.
- **Pre-implementation analysis**: FR-034's managed path is instrumented execution, as R16 has it.
  It is listed under "Deviations from the spec's text", and T137 rewrites the FR-034 managed bullet
  and the "Adapters under the analyzer" assumption at the slice-1 merge, naming the self-test and
  Mono.Cecil (MIT, tooling only). The spec keeps its current text until then because spec.md states
  built behavior at each merge.
- **Pre-implementation analysis**: US1 scenario 9 now says "on one engine instance, reloaded from the
  initial state between the runs", edited in spec.md now because it sharpens the scenario T057 tests
  rather than describing built behavior. `vehicles checks` names its two exceptions (scenario 9 on one
  instance, scenario 8 in two child `streams verify` processes). No `--hashes-out` option was added:
  two processes that each print `match` for every stream both equal the committed hashes, so they equal
  each other. `VehiclesChecksCommandTests.StateSurvivesReloadFailsOnlyUs19ThroughTheCommand` proves the
  command keeps the one-instance reload.
- **Pre-implementation analysis**: the MMO1008 exemption admits no platform query. The hosts pass the
  binding into the adapter's factory (`EngineCatalog` the native one, the Jolt browser host the
  `[JSImport]` one), so FR-004's "Every other member of MMO1008 stays at Error" holds and `OperatingSystem`
  is not admitted; T013 now expects MMO1008 on `OperatingSystem.IsBrowser()`, and the binding-choice
  tests moved to the hosts (T147, T161). MMO1001's exemption admits exactly `Vector3`, `Quaternion` and
  `Vector<T>`: BepuUtilities' wide types are not MMO1001 types, and their lanes are `Vector<T>`, so
  naming them admitted nothing FR-004 does not; T013 gained rows showing `Vector4`, `Matrix4x4` and
  `Vector256<float>` still report. FR-004's text needed no change, so the review's alternative (amending
  it) was not taken.
- **Pre-implementation analysis**: FR-027's evidence has an owner in both slices. Slice 1 writes each
  candidate's top-level `vectorPin` (Bepu's from its pin file) and `parallelEvidence` with `made: false`
  and the reason that the run is not built yet (FR-027: "Where it was not made, the record states
  why"), validates both (T089, T094, T095), and copies them and each winner's US1.10 verdict into the
  record's `evidence` block (T100a, T101). Slice 2 adds the run (T180a, T183a) in Phase 17, before the
  selection run of T184: Bepu through an evidence-only factory in its analyzed adapter (so it takes no
  lock itself), never built by the gameplay catalog; Jolt on the `evidence-threaded` build with its
  thread count in an engine-settings entry only that build reads; Rapier and the fixtures not made,
  with reasons. T187 checks the committed report carries no placeholder reason.
- **Pre-implementation analysis**: the lock and allocation tests step a generated steady-state source
  (`SteadyStateSource`, `steady-<n>`, data-model.md), not committed streams, which are too short and
  would repeat sequence numbers. A position governor keeps the vehicles in the flat arena, every
  command is valid, and each test asserts its counted window (1,000 steps, or ten windows of 1,000)
  had no rejection; `vehicles lockcount` exits 2 if one did. The source lives in
  `MmoEngine.SimCore.Vehicles.Server` beside the other generators, is implemented by T077 (the first
  task that needs it) and is tested by `SteadyStateSourceTests` in T060.
- **Pre-implementation analysis**: the decision fixtures grow from 17 to 23 named cases
  (contracts/decision-record.md, Fixture reports): `deciding-metric-distractors`,
  `equal-cost-fewest-brotli-wins` (rule step 1.4's equal-cost level), `none-bepu-notbuilt`,
  `none-bepu-licenseblocked` (which also asserts `amendmentCandidates`), `mixed-winners` and
  `partial-bitexact`. T101 commits exactly the table's cases, and
  `DecisionRuleTests.TheFixtureFolderHoldsExactlyTheNamedCases` refuses an unnamed one, which removes the
  old 17-against-19 mismatch. The `gate9` rule now says the criterion is met only when every mode is
  BitExact, whatever each winner, and the statement names the BitExact modes with their winners; FR-027
  gains that sentence through T137 and the deviations list. No Bepu NotTested case was added:
  `FitCheckFailed` is the fit-check row of FR-030, which only Rapier has, so Bepu cannot be NotTested.
- **Pre-implementation analysis**: Bepu's vector pin is a step-level `env` on each CI step that runs a
  Bepu server command (`agreement prepare`, `streams verify`, `vehicles checks`, `vehicles lockcount`),
  under `if:` the engine is `bepu`, with a twin step for other engines, and never job- or
  workflow-wide. An expression that sets an empty value for other engines was not used, since the plan
  does not rely on how the runtime reads an empty `DOTNET_` variable. T177's renamed test checks the
  YAML; the new `SelectionRunServerPhaseTests.OnlyBepusChildProcessesGetTheVectorPin` covers the
  selection run's child processes.
- **Pre-implementation analysis**: with no record at the default path, `vehicles decision check-stale`
  prints `decision record: none` and exits 0 (the review's option a); a record named with `--record`
  that is missing, or any invalid record, exits 2. This keeps the plan job's order (staleness, then the
  plan) and makes gate-plan's `NoRecord` row reachable on slice 2's first run. Option b would have made
  the staleness step depend on the plan's output.
- **Pre-implementation analysis**: `BuildNames.Known` stays 015's seven builds, which 015's
  `QuickstartTests` pins; `BuildNames.VehicleRequired` maps each mode to its required builds; manifest
  version 2 gains `modes`, written by `agreement prepare --modes` (default all three), and the
  vehicle-agreement legs pass their own mode. The review proposed a `--require` that accepts all ten
  names; instead `--require` is read against the builds the work directory reports (version 1: `Known`,
  015's refusal unchanged; version 2: its modes' required builds, also the default), so a version 1
  compare never takes a build it cannot hold. The one-sentence notes in 015's `simcore-cli.md` (build
  names, the manifest example's refusal text) are steps of T091 and T043a, beside the code they
  describe, because this pass edits only 016's documents.
- **Pre-implementation analysis**: 015's tests that wrote stream version 2 as the unknown version move to
  version 3 in Phase 2 (new T029a and T043a, next to T043), not in Phase 9, so the Phase 2 checkpoint and
  the slice-1 pull request's `.NET`, `SimCore` and `harness` workflows stay green. Re-checking the
  review's list found more rows of the same cause, now in T029a and T043a: `AgreementCommandTests`'
  `not-comparable` row; `ManifestFormats`, which must keep recorded stream 1 for a version 1 manifest or
  015's `agreement prepare` would write 2 and its own work directories would become NotComparable;
  `FormatError`'s detail, which names both versions for streams only (input, collision and cross-build
  tables stay at version 1); and `GoldenJson`'s stream versions. T122 keeps its ID and becomes the grep
  check that no stream refusal still expects the version 1 reader.
- **Pre-implementation analysis**: slice 1 has a CI time budget of 6 added minutes on 4 cores (T133a),
  because the `.NET` job runs about 21 of its 30 minutes on `main`. Over budget, tests share recorded
  runs and Bepu's check catalog through fixtures and run each fault on the shortest stream that reaches
  its check, without dropping a row, an assertion, a rate or a window; if that is not enough, slice 1
  raises the job's timeout and takes the guarded-path review (T136, T143). Moving Bepu's full check runs
  to slice 2, which the review also offered, was not taken: it would move a slice-1 Independent Test
  (`BepuServerChecksTests`) into the planned section, and the shared fixture saves the same time.
- **Pre-implementation analysis**: the version 2 golden cases carry `tiny-world`'s checksum
  `9224e3fa3b3fca9c`, not the generated vehicle world's. `v2-one-vehicle` keeps its vehicle at (64.0,
  0.85, 28.0), outside `tiny-world`'s playable area, because every open case is refused at open checks 3
  to 7, before `SimWorld.Reset` checks positions; `v2-rejected-vehicle-command`'s rejection is shown by
  stepping its decoded command on a `VehicleWorlds` flat ground (T120). The JSON shape also names
  `vehicleConfigLength`, matching 015's length members, and the refusal for another version keeps 015's
  wording: `$.formatVersion: 3 is not 1 or 2, the stream format's versions`.
- **Pre-implementation analysis**: the fault table gains `drives-out-of-bounds` (Failed `StepFaulted`,
  `VehicleOutOfBounds`) and `browser-hidden-accumulator` (Diverged `ResetDiverged`), so FR-035's one fault
  per status row holds. A browser host takes no fault configuration, so the second fault acts, like
  `browser-perturb-step-15`, through the manifest's `injectedFault`, which gains a `fault` member, and
  through a new `perturbStep` on `StreamRunner.RunWindow` and the hosts' `RunWindow` export: only the
  windowed runs are perturbed, at step 16, the first step after the restart at step 15. That is what an
  accumulator kept outside the canonical state shows from outside: full runs match and a restarted run
  differs.
- **Pre-implementation analysis**: Rapier's criterion (c) scan is its report `license` entry for both
  targets. The fit check writes it (T119 from the fixture input, T175 from `CargoCollector`), so
  `StatusTable` adds a `LicenseNotAllowed` reason for each blocked component beside `FitCheckFailed`. The
  status stays NotTested, and `amendmentCandidates`, read from every `LicenseNotAllowed` reason whatever
  the status, lists foldhash with `neededBy` `rapier`. Without this, the contract's rule that a phase is
  skipped once an earlier status decides every mode would skip Rapier's license phase, and FR-031's
  amendment candidate would be lost. The license phase does not scan Rapier a second time. New:
  `FitCheckOrchestrationTests.CriterionCsBlockedComponentsAreRapiersLicenseResult`, a
  `StatusTableTests` row, and a 24th decision fixture, `nottested-license-blocked`.
- **Pre-implementation analysis**: the report half of the US1 Independent Test and SC-001's stream counts
  now have a validator rule and a committed-report proof. `checks[]` holds exactly one entry per US1
  scenario 1 to 12. A check that did not run is `NotRun` with its reason. The contract used to say "one
  per scenario that ran", and a validator cannot find a missing entry under that rule. Each required
  build's result gains `streams: {named, generated}`, because the report held no stream count and SC-001
  could not be asserted on it. `SelectionReportValidatorTests` gains the rows.
  `CommittedReportFixtureTests.EveryBuiltCandidateHasOneVerdictPerCheckAndItsStreamCounts` asserts 12
  verdicts, coverage, the lock evidence, and 14 named plus 50 generated streams per required build.
  Those are the catalog's exact counts, which meet SC-001's "at least 12".
- **Pre-implementation analysis**: `build.sh`'s recorded failure and timeout outcomes have their own
  test, `tests/workflows/test_jolt_build.py`. It is T149a, next to T149 in Phase 12, because T151 makes it
  pass. It puts stub `git`, `cmake`, `emcmake` and `emcc` on `PATH` and lowers the bound through
  `MMO_NATIVE_BUILD_TIMEOUT`, as `test_publish_host.py` does with `MMO_PUBLISH_TIMEOUT`. The failing case
  asserts exactly the last 50 of 120 lines.
- **Pre-implementation analysis**: the US2 Independent Test's denial scenarios 10 and 11 run through the
  real harness in the `vehicle-selection` job, which is the review's second option. After the fixture
  pair, `vehicles select run` takes the fixture engine through each committed status-row input with the
  production runners. The results go into a new report member, `fixtureInputs[]`, which the decision
  never reads, and `check-fixtures` holds each input to its `expected.json`.
  `CommittedReportFixtureTests.EveryStatusInputEndedAsExpectedThroughTheRealHarness` proves it on the
  committed report. The review's first option was a test that runs `select run` as a child process with
  the production runners. It was not taken: the `.NET` job has no published hosts or Chromium, and each
  run would also take Bepu and Jolt through their phases. To bound the job's time, an input's agreement
  phase runs `flat-accel-30hz` only, since the fixture pair already runs every stream, and most inputs are
  decided before that phase. The run skips the `FitCheckFailed` input, because the fit check is Rapier's
  phase, and the `TakesLock` input, because no analyzed fixture can take a lock. The committed report
  shows both rows through Rapier's real fit check and every candidate's lock test. The machinery lands in
  slice 1 (T094, T095, `SelectionRunInputTests.StatusInputsLandInFixtureInputs` and
  `TheDecisionNeverReadsFixtureInputs`),
  and the real-harness halves of US2 scenarios 10 and 11 join slice 1's planned section (T137). The
  quickstart's local selection run now says that `check-fixtures` exits 1 when only the prebuilt mode
  was published. That was already true of the fixture pair.
- **Pre-implementation analysis**: the report carries a `fingerprint` member, which
  `InputFingerprint.Compute` computes over the repository when the run starts. The record copies it. So
  `vehicles decide` reads only the report, and the committed fixture records do not go stale when a
  stream is re-recorded. `InputFingerprint` moves from T101 to T094 (`Report/`), because T095's run needs
  it in Phase 4. The staleness check recomputes the fingerprint with the same code. The top-level
  `selectionConfigFingerprint`, `vehicleConfigFingerprint` and `vehicleRulesRevision` stay, and the
  validator requires `fingerprint` to agree with them and with each candidate's identity. New tests:
  `SelectionRunInputTests.TheReportCarriesTheRepositorysInputFingerprint`,
  `DecisionRuleTests.TheRecordsFingerprintIsTheReports` and a validator row.
- **Pre-implementation analysis**: `--fault <code>` (fixture only, any fault-table code) is on `streams
  record`, `streams verify`, `vehicles checks` and `vehicles lockcount`. `agreement prepare --fault`
  stays limited to the two identity-preserving browser faults. The fixture's fingerprint leaves the pin
  file's `fault` member out of the canonical JSON, then appends the fault in effect unless it is `none` or
  identity-preserving. So a model fault gives the same new identity whether it comes from the pin file or
  from `--fault`, and `fixture-perturbed` keeps `fixture`'s identity and streams. Because a model fault
  changes the identity, a faulted `vehicles checks` reads streams recorded with the same `--fault` into a
  temporary directory (T068). The status inputs run their model faults the same way. New:
  `EngineIdentityFingerprintTests.AModelFaultChangesTheFixtureFingerprintAndAnIdentityPreservingOneDoesNot`
  and `VehiclesChecksCommandTests.FaultOnAnotherEngineOrAnUnknownCodeExitsTwo`.
- **Pre-implementation analysis**: each native adapter declares its own `IVehicleEngineCalls` in its own
  namespace: T118 for Rapier, and T150 adds Jolt's. Its members are `AbiVersion`, `Identity`, `Load`,
  `Begin` and `Step`, over byte spans. There is no shared interface, so `RapierIsolationTests` and
  fit-check criterion (d) hold. It is public, not internal as the review proposed, because
  `JoltEngineFactory`'s public constructor takes it and two hosts outside the adapter (`EngineCatalog`
  and the Jolt browser host) build the factory. An internal interface would need `InternalsVisibleTo` for
  both hosts and two test projects. Moving it into the core was not taken either: it is a detail of the
  native bindings, and the core references no adapter.
- **Pre-implementation analysis**: `build.sh` writes all four browser files into `<out>/jolt/browser/`.
  Emscripten's `-o jolt-engine.mjs` gives the module and its loader, the glue is copied, and
  `jolt-engine.sha256` holds the module's 64 hex digits. `JoltNativeTests.BrowserModuleShipsItsFourFilesAndTheirHash`
  checks them. The runner gets the hash through a new manifest member, `host.engineSha256`, and a new
  `bootRuntime` option, `engineSha256`. The review proposed reading `engine/jolt-engine.sha256` by name,
  which was not taken: that would write an engine's file name into the shared runner (FR-003's engine
  neutrality). The hash comes from the build, not from a pin-file member as research R14 first said,
  because the module is a build output. New: `'bootRuntime passes the host engineSha256 to instantiate'`.
- **Pre-implementation analysis**: the status inputs exposed a contradiction in the selection-report
  contract. A phase is skipped once an earlier status decides every mode, but a required build that did
  not run made the mode NotBuilt. Read together, a LicenseBlocked or Failed candidate whose agreement
  phase was skipped would end NotBuilt, against US2 scenario 10. The contract now says a build that a
  skipped phase never started is `NotRun` with the skip as its reason and adds no `BuildNotRun`. This is
  listed under "Deviations from the spec's text" for FR-037 and tested by
  `StatusTableTests.ASkippedAgreementPhaseAddsNoReason`. Running every phase for every status was the
  alternative. It was not taken, because each LicenseBlocked or Failed status input would then also run
  eight browser builds.
- **Pre-implementation analysis**: every build outcome records `seconds` and the fingerprint its script
  was given. `build.sh` and `publish-host.sh` take `--fingerprint` from their caller, the CI identity step
  or `simcore vehicles identity`, and do not compute it, so neither script needs .NET and their stub-tool
  tests stay fast; `Core`, the download baseline, records null. The selection compares only `Built`
  outcomes, each against its engine's pin file with no `--fault`, which for every fixture build is
  `fixture`'s, because a fault enters only at run time. A mismatch, or a missing fingerprint, is
  `BuildFailed` at step `fingerprint`. That is FR-037's failed-build row, so FR-037's table gains no row
  and the spec's text is unchanged. A status input that replaces outcome files holds failed or timed-out
  ones only, so no committed input goes stale when the fixture's identity changes. Re-checking found a
  second gap of the same kind: research R19 says the native build records `clang --version` and fails on
  a version other than the pin file's, and no task did. T151 now records it as `compiler` and fails the
  `server` and `evidence-threaded` builds at step `compiler`, and T149a tests it. New:
  `SelectionRunInputTests.AnArtifactWithAnotherFingerprintIsNotBuilt`, validator rows for `seconds`, two
  outcome tests in each script's test file, and a workflow test that the CI steps pass the fingerprint.
- **Pre-implementation analysis**: `RecordedStream.FormatVersion` is 2, as the contract says, and the
  version 1 encoder writes a new `FormatVersionV1 = 1`. The decoder checks `SupportedVersions`, so no
  version 1 write reads `FormatVersion`. `RecordedStreamV2Tests.TheVersion1EncoderWritesVersion1` and
  `StreamsVersionTests.StreamsRecordWithoutEngineStillWritesVersion1` pin it. Re-checking found three
  more 015 rows that use version 2 as the unknown version, this time of the manifest:
  `AgreementCommandTests`' `manifest-format`, `manifest-format-reshaped` and `manifest-format-and-rules`.
  T091 makes manifest version 2 readable, so they move to version 3 in the new T082a, in Phase 4 beside
  T091, as T029a does for streams in Phase 2. `compare` checks each manifest's formats against its own
  version, `{1, 1, 1}` for version 1 and the five formats for version 2. So 015's
  `recorded-stream-format` row keeps its text, and any other manifest version names `versions 1 and 2`
  (`AgreementPrepareVehicleTests.CompareChecksEachManifestAgainstItsOwnVersionsFormats`).
- **Pre-implementation analysis**: the engine settings have one numbered table per native engine
  (contracts/engine-adapter.md#engine-settings, IDs, pin-file names, types and `u32` encodings). The
  review did not say how the values reach the adapter, whose factory takes no pin file and whose browser
  host has none to read. So each adapter holds the table and values as constants (`JoltSettings`,
  `RapierSettings`, never shared), and `SettingsAreTheTableAndEqualThePinFile` holds them equal to the
  committed pin file, which stays the identity input. Passing the pin file's settings into the factory
  was the alternative. It was not taken because the Jolt browser host would need the pin file embedded.
  Jolt's table also has `collisionSteps`, `motionQuality` and `allowSleeping`, which the Adapters table
  already listed as pin-file settings but the example omitted, so the shim hardcodes none of them. The
  chassis convex radius, `CreateBodyWithID` and the no-lock body interface are the history-free mode's
  code, covered by `adapterRevision`. The evidence run's thread count is entry 100. Only
  `JoltEngineFactory.ForEvidence` writes it, and every build but `evidence-threaded` refuses it with −3.
- **Pre-implementation analysis**: a probe on SDK 10.0.115 confirmed the MMO1008 gap. With today's
  analyzer, the JSImport generator's `JSImports.g.cs` for two `[JSImport]` partials reports MMO1008 at
  seven `Unsafe.SkipInit` calls, while `LibraryImports.g.cs` reports only its `__PInvoke` extern, which
  the exemption admits. T030 admits `Unsafe.SkipInit` only in the tree whose path ends
  `Microsoft.Interop.JavaScript.JSImportGenerator/JSImports.g.cs`, and the backstop asserts that no
  committed source has that path segment. FR-004 already admits "the interop code their generator emits",
  so the spec needed no change. The same probe showed that 015's analyzer does not report a `[JSImport]`
  declaration at all, although T013 expected MMO1008 on one when no exemption is declared. FR-004 lists
  `[JSImport]` declarations among MMO1008's interop members, so T030 adds `JSImportAttribute` to the
  platform-path attributes and notes it in 015's analyzer-rules.md. The core declares none, so 015's
  results do not change. New: `ExemptionTests.InteropGeneratorOutputIsAdmittedOnlyUnderTheExemption`.
- **Pre-implementation analysis**: the analyzer harness gains the exemption option, the two interop
  generators and adapter compilations in a new test-support task, T012a, in Phase 2, because T013 needs
  them before T066. The core is compiled in memory from its committed sources and referenced through
  `ToMetadataReference()`, not through a project reference, so the backstop still reads no build output.
  Bepu comes through package references on the analyzer test project, and T002's comment now says so.
  The generators are loaded from the reference pack of the running runtime. Each backstop row also
  requires zero compiler errors, so a missing reference cannot pass as a clean analysis.
- **Pre-implementation analysis**: this session's GitHub access refuses GraphQL, so every PR step uses
  REST: T139, T142 and T143, and slice 2's T197 and T202, which re-checking found had the same
  commands. That covers creating the PR, reading its body, polling check runs, reading review threads,
  marking it ready and the squash merge through `PUT .../merge` or the GitHub MCP tool. Slice 1 is
  expected to change more than 300 files, which `auto-merge.yml` declines, so Phase 10's goal and T143
  now expect the session to merge it itself after re-checking rules 1 to 4 and 6.
- **Pre-implementation analysis**: where `docker info` fails, T133 runs `dotnet test` on each test
  project but `tests/MmoEngine.Harness.Tests` (014's Testcontainers tests) and records the exclusion,
  its reason and the PR's `harness` run in the PR body, as merge-policy rule 1 asks. It starts `dockerd`
  first where the session may. The Phase 2 checkpoint, the Phase 10 and 19 Independent Tests and the
  quickstart's prerequisites say the same. The coverage gate is unaffected, because slice 1 changes no
  file that only those tests cover.
- **Pre-implementation analysis**: the root filesystem had 2.7 GB free when this was written. The new
  T001a checks for 4 GB before the first build. When short, it removes only what the session made and no
  task reads (its own earlier scratch outputs, and `bin/` and `obj/` under `src/`, `tests/` and
  `benchmarks/`), never a toolchain or package cache. T133's coverage goes into the scratchpad and is
  deleted after T134's last gate run. This docs-only pass deleted nothing. The Rust 1.97.0 toolchain that
  an earlier probe installed stays, and T118 runs `cargo generate-lockfile` under the toolchain file, so
  that toolchain writes the lock file and nothing more is downloaded.
- **Pre-implementation analysis**: whether the fixture engine meets the generated streams' coverage in a
  flat arena (a contact in every seed, 50 m per vehicle, one airborne vehicle over 50 seeds) was never
  measured, and upright boxes at equal height meet along a horizontal axis, so nothing lifts a vehicle
  there. The spike the finding asked for is T047a, at the end of Phase 2 rather than just before T083:
  it needs only the fixture engine and the vehicle world, and running it before T074 records the first
  stream means a changed arena regenerates the world before any stream depends on it. The command rule is
  changed first (held spans, a turn-toward-centre governor), and the arena only if no vehicle is ever
  airborne. Research R21 and data-model.md say the conditions are unmeasured until then.
- **Pre-implementation analysis**: manifest version 2's refusals are built from `flat-accel-30hz`, not
  015's `flat-run-30hz`, and are five, in this order: `unsupported-version`, `rules-revision`,
  `vehicle-rules-revision`, `engine-identity` and `collision-missing`, with the version 2 header's
  offsets (8, 12, 22 and 84). `engine-identity` flips the lowest bit of `engineFingerprint`. Prepare exits
  2 when `--streams` lacks `flat-accel-30hz.mmrs` or `--content` lacks `vehicle-world.mmcd`, as 015's
  does for its own files. A version 2 stream is batchable when every step carries exactly one vehicle
  command, for vehicle index 0, and no character command; its batch inputs add `vehicle-config.bin`,
  because `LoadVehicleConfig` must run before `Reset`, which the finding's text left out. New tests in
  T081; 015's JavaScript refusal test reads the expected set by manifest version (T156).
- **Pre-implementation analysis**: a version 2 stream opened without an engine factory is now Refused
  with the new `EngineMissing` (13) at offset 22, field `engine`, not NotComparable, because it is a
  missing input like `CollisionDataMissing`. Decode check 8 no longer range-checks
  `vehicleRulesRevision`, so 0 is refused at open check 3, as 015 refuses `rulesRevision` 0. New golden
  case `v2-engine-missing` (T121) and test `AVehicleStreamOpenedWithoutAnEngineIsRefusedNotNotComparable`
  (T082). The finding asked to edit 015's recorded-stream-format.md Outcomes table now; it is a living
  contract of merged code, so T043 makes that edit when the codes land, as T043a and T091 already do for
  015's simcore-cli.md, and vehicle-formats.md says so.
- **Pre-implementation analysis**: `streams record --engine` regenerations: each entry adds `Vehicle rules
  revision` and `Engine` lines (with `(was …)` as 015's revision line has), the final state hash is the
  full hash, and the first changed step is the first step where either expected hash differs, or `none`.
  The `--engine` path uses 015's single `StreamFiles` call sites, so `StreamWriterTests` holds unchanged.
  `--out` is refused under the other catalog's folder, and, beyond the finding, under another engine's
  vehicle folder, so `--all` or a mistyped `--out` cannot overwrite or prune another engine's streams.
  T070's "writes only under" became "defaults to". T070 had no red test of its own, so new T068a
  (`StreamsRecordEngineTests`) holds these rules.
- **Pre-implementation analysis**: the input faults `stale-expected-hash` and `other-identity-stream` are
  no longer committed hand-mutated binaries. Tests build them at test time with the new
  `VehicleStreamBytes` helper (T012) from the committed `flat-accel-30hz`, and the selection's status
  inputs hold a `stream-mutation.json` that `StreamMutation` applies to a copy in `--work` (T095). The
  mutated fingerprint is the fixed `0000000000000000`, and `expected.json` writes the fixture's own
  identity as `@fixture-identity`, replaced at run time, so no committed file depends on a fingerprint;
  a mutation that changes nothing is refused. The golden-fixture alternative was not taken, because
  neither stream is a format refusal.
- **Pre-implementation analysis**: the roof-or-side Edge Case now has tests: T024's
  `AnInvertedVehicleKeepsSteppingWithoutAFault`, T125's `ARoofDownOrSideOnStateLoads` and T028's
  `AVehicleOnItsSideOrRoofKeepsSteppingAndStaysFinite`, which runs on the vehicle world's flat lane
  because `VehicleWorlds` is not shared with the vehicles test project. Each asserts no step fault, and
  the load and fixture tests also that the state stays valid.
- **Pre-implementation analysis**: Jolt's allocation test is its own method,
  `JoltAllocationTests.JoltVehicleStepAllocatesNothingAfterWarmUp` (T168), because a Theory in the vehicles
  test project cannot gain a row from the native test project. The US4.4, US7.3 and US7-IT coverage rows
  now name exact methods: 015's `GoldenRefusalTests.UnknownVersionIsRefusedNamingTheVersionFoundAndSupported`,
  `NotComparableTests.AnotherFormatVersionOrRulesRevisionIsNotComparableNotDiverged`,
  `GoldenFixtureTests.EachValidFixtureRoundTripsToItsBytes`, `GoldenFixtureTests.EveryContractCaseIsCommitted`
  and `GoldenRefusalTests.MalformedBytesAreRefusedAtTheirOffsetAndFieldWithNoResult`, so the `grep -F`
  index checks cannot match the wrong test.
- **Pre-implementation analysis**: the ramp check's 3-step tolerance from the lip crossing to the airborne
  run decides a Failed status, so it is now the validated selection value `landing.lipAirborneWithinSteps`
  (an integer, 0 to 60, placeholder 3) in FR-036, contracts/selection-config.md, data-model.md, research
  R20 and T026, with its reason under the spec's tolerance assumption. Requiring all four wheels out of
  contact at the crossing step itself was not taken: the rear wheels clear the lip about 2.8 steps later
  at the ramp stream's speed, so no correct model could pass it. US1 scenario 5 now states the 3 steps,
  and T053 adds the failing boundary row (4 steps: `BehaviorCheckFailed`, measured 4, bound 3) and a row
  with the bound at 0.
- **Pre-implementation analysis**: a selection report's `license` target lists its boundary components
  as `boundary[]` (`{component, expression, evidence}`), the shape license-scan.md's Output gives, so the
  selection-report example no longer shows a `boundaryCount`. The Fields table, the `validate-report`
  rules and T089's Theory (a target without `boundary`) say so, and T094 writes that shape. A count was
  not kept beside the list, because research R18 requires every boundary component to be listed.
- **Pre-implementation analysis**: the CLI contract's untested items now have red tests. T068a, which
  T070 already turns green, gains `EachHeaderCarriesTheEngineIdentityAndVehicleRulesRevision` and
  `WithoutOutItWritesOnlyUnderItsEnginesFolder`, rather than a second `StreamsRecordEngineTests` task;
  new T086a (`VehiclesLicenseCommandTests.ScanAndClassifyExitCodes`) covers `vehicles license scan` and
  `classify` exits 0, 1 and 2 before T093; and T082 gains compare's `in the work directory`
  NotComparable lines for another vehicle rules revision or engine. The contract's `vehicles checks`
  wording on US1 scenarios 8 and 9 already matched T056 and T072 from an earlier round, so it is
  unchanged.
- **Pre-implementation analysis**: the Source Code tree and the Path Conventions now list every folder
  and file the tasks create (the vehicles tests' `Architecture/`, `Support/`, slice 2's `Jolt/` and
  `Benchmarks/`; the core tests' `Agreement/`, `Architecture/`, `Collision/`, `Config/`; `tools/agreement/lib/`
  and `web/worker.mjs`; the new workflow tests; `fixtures/check-fixtures/` and the license trees). T145
  adds the slice-2 references that EngineCatalog's `jolt` entry and `VehicleBenchmarkDryRunTests` need:
  Vehicles.Server to the Jolt adapter, and the vehicles tests to the benchmarks project with
  `BenchmarkDotNet`, as 015's tests do. No committed `fixtures/streams/` folder is added: T073 builds
  the input-fault streams at test time since an earlier round.
- **Pre-implementation analysis**: the vehicles test project compiles as T008 and T009 describe it. The CLI
  grants `InternalsVisibleTo` to `MmoEngine.SimCore.Vehicles.Tests` (the linked `SimcoreCli.Run` and T130
  call internal `Program` members), and so do the new server-only Vehicles.Server and Vehicles.Selection.
  The core and 015's server project grant nothing new: a vehicle test that needs their internals belongs
  in `tests/MmoEngine.SimCore.Tests`, which has their grants. T008 takes 015's full test package set and
  `Microsoft.CodeAnalysis.CSharp` with `Basic.Reference.Assemblies.Net100` for T060, and links
  `GlobalUsings.cs` (its `global using Xunit;`) and `QuickstartSections.cs`. `QuickstartSections`' slice
  lists stay 015's, rather than moving to a per-document parameter, because its readers already take a
  document's text and a heading and 015's `QuickstartTests` pins `SliceTwo`; 016's test holds its own
  lists. T012's `RunInFreshProcess` overload takes a working directory as well as environment overrides
  and removals, because T056's children each need their own working directory and T068a's runs need a
  temporary repository layout, which the fixed `RepoPaths.Root` cannot give. The quickstart's mixed
  sections split into `Decide from the decision fixtures` and `Classify a license input` (slice 1) and
  `Decide from the committed report` and `Check Rapier's fit` (slice 2), so T130, T138 and T193 name
  whole sections.
- **Pre-implementation analysis**: T056 asserts the committed streams match in two processes for the
  fixture only. For Bepu, `BepuRecordsOneOutcomePerCommittedStreamInTwoFreshProcesses` asserts one
  outcome per stream and an exit code that agrees with them, never which outcome, under the spec's
  "A fixture engine for the checks" assumption: Bepu's streams are recorded on one machine and verified on
  CI's runners, so a match assertion would tie slice 1's merge to whether Bepu reproduces across CPUs.
  Listing US1 scenario 8 as an exception to the convention was not taken: it states the engine's
  reproducibility, which is evidence, and once a record names Bepu the NonExact gate's
  `streams verify --engine bepu` makes it a real test on `main`.
- **Pre-implementation analysis**: T070 adds only `--engine` and `--fault` to `streams record` and
  `streams verify` and reuses their existing `--out`, `--content`, `--config` and `--dir`, whose defaults
  follow `--engine`. `verify` gains no `--config`: the contract's row has none, and a stream carries its
  own configuration.
- **Pre-implementation analysis**: vehicle-formats.md's API now covers 015's callers and the hosts: 015's
  `RecordedStream` constructor (version 1) beside a version 2 one, `RecordedStep`'s three-argument
  constructor for 015's eight call sites, collision file overloads of `StreamRunner.Run` and `RunWindow`
  for the hosts (open checks 2 to 4 before the file is decoded, as in 015), the hosts' `int startStep`
  refused when negative and passed as `uint`, `StepRecord.TryRead` with a layout, and `StateFieldReader`
  and `DivergenceReport` taking the state version from the manifest's `recordLayout`. Decode check 8 lists
  its codes in offset order and states that a non-printable release byte is `OutOfRange` at 24 + k, field
  `release`. Beyond the finding, that rule gets its golden refusal case, `v2-release-non-printable`
  (T121), and T127's count of refusal cases is corrected from 22 to 24 (the table already had 23 rows).
- **Pre-implementation analysis**: US7 scenario 3 is about a stream only, because a canonical state has no
  version of its own; its stream's version decides it. The US7 Independent Test's "unknown-version ...
  states", the same untestable claim, now reads "unknown-version vehicle streams", and the coverage row
  says so.
- T014: built at Phase 1's checkpoint, ahead of Phase 2, because T003-T005 attach the analyzer to the
  fixture engine and the adapters, so 015's `WiringTests.OnlyTheCoreAttachesTheAnalyzer` failed and the
  whole suite must pass at every checkpoint; replacing it is the fix the design names, not a weakened
  test. Its red was confirmed on 1576f7f, the tree before T003-T005 (18 of the 32 `WiringTests` rows
  failed). The tests read project files only, so they need T003-T005 but not T030; the red lines of T014
  and T030 now say so. `AnalyzerIsAttachedToTheCoreTheFixtureAndEachAdapter` also applies 015's
  rule-at-Error checks (no `RunAnalyzers`, MMO `NoWarn` or `WarningsNotAsErrors`, `<Compile Remove>`, and
  `ImplicitUsings` `disable`) to each analyzed project, which T003's "every rule at Error" needs, and
  `OnlyTheAdaptersDeclareAnExemptionWithTheirValues` reads `Directory.Build.props` with the project files
  and requires each adapter's `CompilerVisibleProperty` item, because a property set there, or one the
  analyzer cannot see, would change what the build analyzes. 015's analyzer-rules.md names both tests
  and the vehicle projects' wiring.
- T012a: the root of the running .NET is three directories above
  `RuntimeEnvironment.GetRuntimeDirectory()`, not two as the task said, because that directory is
  `<root>/shared/Microsoft.NETCore.App/<version>/` (on this runner `/usr/lib/dotnet/shared/Microsoft.NETCore.App/10.0.15/`,
  so the generators are read from `/usr/lib/dotnet/packs/Microsoft.NETCore.App.Ref/10.0.15/analyzers/dotnet/cs/`);
  two levels up is `shared/`, which holds no `packs/`. The harness runs every C# generator of the two
  assemblies, as the build does, so `Microsoft.Interop.JavaScript.JSImportGenerator.dll`'s
  `JSExportGenerator` runs beside `JSImportGenerator` (it emits nothing for code without `[JSExport]`).
  The member samples' class is now `public static partial class C`, so a bodiless `[LibraryImport]` or
  `[JSImport]` member sample compiles once the generators add its body; no 015 sample changes. A generator
  that throws (CS8784, CS8785, which Roslyn reports as warnings) counts as a compiler error with the
  generators' errors, and `AdapterCompilation` refuses a project directory with no committed source, so an
  empty adapter cannot pass its backstop row as a clean analysis. 015's analyzer-rules.md Harness
  paragraph now describes the options provider, the generator step and the `partial` sample class.
- T016: data-model.md's `Track` read "left x − right x", which is −1.7 m with +X right, while T016 asserts
  1.7 m; it now reads "right x − left x, positive with +X right", which the test pins. T016 also creates the
  compiled configuration as `CompiledVehicleConfig.Create(VehicleConfig, int stepRateHz)`, since VR07 and the
  substep length need the rate, so vehicle-formats.md's open check 7 names the rate too.
- T020: `MoreThanEightTimesMaxVehiclesBegunContactsFaultTheStep` asserts the fault's path
  `events.vehicleContacts.count`, which `StepFault.Path` formats from `StateSerializer.Layout`, so T040 now
  depends on T042's layout rows as well as T037; "T040 makes T020 pass" did not hold in the old order.
- T022: a `CompiledConfig` holds no vehicle configuration, and 015's `MaxStateLength` and
  `MaxStepRecordLength` must stay version 1's (91,672 and 91,688 with 015's placeholders) for version 1
  streams, so the version 2 maxima are `CompiledConfig.MaxStateLengthV2(int maxVehicles)` and
  `MaxStepRecordLengthV2(int maxVehicles)`, from `StateSerializer.MaxLengthV2(..., maxVehicles)`, as T022
  pins. vehicle-formats.md's Maximum length paragraph and T042 name them.
- T024: data-model.md's stage V4 named a `.y` fault without a rule. It now states the rule T024 pins: x or z
  outside the heightfield's X–Z extent (015's playable area, edges inside) or |y| above 8192 m, the bound
  every position field already has; x, then z, then y within a vehicle, and the lowest index first.
- T025: `EveryCommittedPinFileHasTheRequiredMembers` had a `rapier` row, but `simcore/vehicles/engines/rapier.json`
  and the identity inputs it names land with the Rapier adapter (T118, Phase 8), so the row could not pass
  at Phase 2's checkpoint. The row moves to T117, Phase 8's red task, and T025 covers `fixture.json` and
  `bepu.json`, the files T044 commits. The contract's canonical pin JSON, "no whitespace, LF", is read as
  no whitespace between tokens and one final LF, as the test computes it; engine-adapter.md says so, and
  selection-config.md's fingerprint uses the same words so both canonical forms agree.
- T028: the fixture engine's world tests run a version 2 stream through `StreamRunner` on the committed
  vehicle world and the identity test runs `vehicles identity`, so T047 now also depends on T033, T043, T044
  and T045, all in Phase 2.
- T029: `EngineNeutralityTests.AdaptersHoldOnlyEngineCallsAndMarshalling` finds the adapters as the projects
  declaring `MmoDeterminismExemption` and requires a listed-helper row for each, so slice 2's Jolt project
  would fail it from T145 on; T145 now adds Jolt's row with T150's marshalling helpers.
- T032: data-model.md said the relations make `Track` unique, but VR03 only orders each axle's x, so the
  two axles' tracks may differ; `Track` is the front axle's, and data-model.md says so. vehicle-formats.md's
  `vehicleConfig.<path>` and its open check 7's `vehicles.<path>` read `<path>` two ways, so vehicle-config.md
  now names a missing block field by its rule-table path (`vehicleConfig.vehicles.wheels[3].attach.z` in a
  stream), as 015's block does. `CompiledVehicleConfig` also carries every field's value (T011's
  `FakeVehicleEngine` reads `Gravity`), and `Create` refuses a non-positive rate with
  `ArgumentOutOfRangeException`, since the rate comes from a validated `CompiledConfig`.
- T033: `simcore config check` now passes the bound `vehicles` section to
  `SimConfigValidator.Errors(config, vehicleConfig)`, because vehicle-config.md and vehicles-cli.md say it
  checks the section while T033 named only the binder and the validator; T033's text names the change and
  `ConfigCommandTests.ConfigCheckAlsoValidatesTheVehiclesSection` pins it. `SimConfigLoad` gains
  `VehicleConfig` as a third positional member that defaults to null, so 015's constructions stand;
  `"vehicles": null` reads as no section, and the section's binding errors are keyed under `vehicles.`.
- T034: T034 and data-model.md gave `EngineIdentity.Release` as "ASCII, ≤ 32 bytes", but the version 2 header
  carries 1 to 32 printable bytes (0x21–0x7E) and `vehicles identity` prints the release as one word, so an
  empty or spaced release could be constructed and never recorded. The constructor and `with` check the
  header's rule and throw `ArgumentException` (`ArgumentNullException` for null); `default(EngineIdentity)`,
  a version 1 stream's, keeps a null release. T025, T034, data-model.md and engine-adapter.md say so.
- T037: the contracts called the contact quantity "the oriented-box separation", which reads as the distance.
  `ChassisBox.Separation` is the separating-axis test's largest gap over the 15 axes (cross products with
  \|L\|² below 1e-6 skipped as parallel edges): the distance when a face and a vertex or two crossing edges are
  closest, less when two parallel edges are (two upright chassis corner to corner), minus the depth when they
  overlap. vehicle-formats.md now defines it so. An overload also returns the axis of the largest gap, from A
  toward B, for the fixture's box-against-box impulse (T047).
- T039: research R2 left three details of the wheel model open; `WheelModel` settles them. Every wheel is
  driven: the drive (or reverse) impulse is `(driveForce · dt) / 4` per wheel in contact, so a wheel off the
  ground transmits nothing, as the per-wheel brake cap `m·b·dt/4` already assumed. The suspension impulse acts
  along the hit triangle's normal, turned to face against the ray, at the ray's hit point. The spin is read
  from the velocities the substep starts from, `((v + ω × r)·rolling) / radius`: with the damper reading the
  compression change as ṡ, a wheel landing from the air takes a large first impulse (about 30 kN at 60 Hz with
  the placeholders), and the contact speed after it would make `SpinIsForwardContactSpeedOverRadiusAndHeldWhileAirborne`'s
  wall-edge row spin 6% to 8% fast, past its 5% band. No force reads the spin, so the choice moves no state but
  the output itself.
- T040, T041, T042: T042 ran before T040 in this pass, because T040's capacity fault names its path through
  T042's layout rows (see T020) and T041's `Reset` and stage 6 read and write canonical state version 2. The
  version 2 load reader, `StateSerializer.ReadLoaded(state, context, stateVersion)`, which no task named,
  came with T042's serializer, in the partial file `src/MmoEngine.SimCore/Formats/StateSerializer.Vehicles.cs`;
  `SimWorld`'s own vehicle checks (count against `maxVehicles`, the playable area, `suspensionTravel` and the
  steering limits) came with T041. `StateFieldReader`'s table of rows by record kind is now sized by the
  last vehicle kind, since the new `StateRecordKind` values would have overrun it.
- T041: engine-adapter.md said only that a faulted `Step` stops the step with `EngineFault`. The fault's
  `Path` is `engine` and its `EngineDetail` the engine's code, so `StepFaultException` reads `step <n> faulted:
  EngineFault at engine (detail <code>)`. A `Load` that is not `Ok` makes the world's constructor throw
  `InvalidOperationException`; a refused `Begin` makes `Reset` throw it, the world keeping its state, and a
  later step with vehicles then faults with `EngineFault` and Begin's detail. A world with no vehicle makes no
  engine call, the core checks the bodies read back after every call (so a NaN names the field the engine
  returned, whatever K), and a vehicle configuration compiled at another rate than the world's is refused
  with `ArgumentException`. engine-adapter.md's Faults bullet says so. 015's `ReasonCodeTests` pinned
  `StepFaultCode` at 3 members, so it now pins `VehicleOutOfBounds` = 3, `EngineFault` = 4 and 5 members,
  data-model.md's Reason and outcome codes table giving both values; T041's text and Phase 2's Independent Test
  say so.
- T022: `StateLengthIsPPlusSixPlusTheRecords`' eight-vehicle row gave vehicle 0 a `linearVelocity.z` of
  `-0.25f * 0`, which is −0: the writer commits it as +0, as the contract says, while the row's independent
  oracle wrote −0's bits, so the row failed on canonicalisation rather than layout. The row now computes
  `0f - (0.25f * f)`, the same values with +0 for vehicle 0; `CanonicalisationTests` covers −0.
- T043: `RecordedStream.SupportedVersions` is `ImmutableArray<ushort>`, not the contract's `ushort[]`, because
  the decoder reads it and a public static array can be written by any caller; T023's
  `Assert.Equal(new ushort[] { 1, 2 }, …)` holds and vehicle-formats.md's API says so. The stream's
  unknown-version detail is a new two-version template, `FormatDetail.UnsupportedVersions`, from the first and
  last supported version, built here rather than in T043a because T023's
  `UnsupportedVersionNamesTheVersionsSupported` needs it; the input, collision and cross-build-table formats keep
  the one-version template. Decode check 5 refuses both entity counts 0 after the `stepCount` check, the table's
  order, which the contract now states. Open check 4 names an identity as `<engine> <release> <fingerprint>`, the
  engine being its `EngineCode` member in lower case, so the core names no engine (FR-003). The contract left
  `RunWindow`'s arguments open: it opens the stream with all eight checks, the reset from the initial state
  included, then requires `startStep` to be the initial state's step or a step before the last and `count` to
  be 1 to the entries left (`ArgumentOutOfRangeException`), resets from the start state as format `state`, and
  requires that state's own step to be `startStep` (`ArgumentException`); a version 1 stream runs through it too,
  with layout 1 records. A stream with no vehicle perturbs `characters[0].position.x`, as 015 does; an engine
  factory given with a version 1 stream is not used; and the version 2 constructor refuses `default(EngineIdentity)`
  with `ArgumentException`. 015's `ReasonCodeTests` pinned `FormatErrorCode` at 11 members, so it now pins the three
  new codes and 14 members, and data-model.md's Reason and outcome codes table gains their row.
- T043a: `GoldenJson` also requires a stream case's `formatVersion` to equal the version of the stream its members
  build (015's members build version 1), so a `formatVersion` 2 case cannot be encoded as version 1 before T127
  adds the version 2 shape. The `unsupported-version` case is only its JSON, which `golden write` builds like every
  case, so no code under `src/MmoEngine.SimCore.Server/Golden/` or in `GoldenCommand.cs` changed; T043a's text now
  says so, and `golden write` rewrote exactly that case's `.json` and `.bin`. Because the committed case now writes
  version 3, 015's recorded-stream-format.md also changes its `unsupported-version` refusal row, the decode check 2
  row and the first decoding example, beyond the Outcomes edit T043 names, each noting that 016 prevails.
- T044: `EngineCatalog.Create` throws `EngineNotBuiltException` (an `InvalidOperationException` whose message is
  the line a command prints before it exits 2) for `rapier` and `jolt` with the contract's texts, and for
  `fixture` and `bepu`, naming T047 and T075, until those tasks add the factories; T047's text now names the
  `fixture` entry, as T075's names Bepu's. `PinFile` requires the members T025 checks, keeps every other member
  (`toolchains`, `vectorPin`, `nativeIdentity`) in the canonical JSON, refuses a repeated top-level member, a
  repeated or non-relative identity input, and a `fault` member in any pin file but the fixture's, where it is
  required; a refusal is an `InvalidDataException` reading `<path>: <member>: <reason>`. The identity-preserving
  faults are `EngineIdentityFingerprint.IdentityPreservingFaults` (the two browser faults), since the fault table
  lands with T073, which keeps its `identityPreserving` rows equal to that list and T062's
  `TheTableHasOneFaultPerCheckAndStatusRow` checks it; `--fault` with another engine, or a
  code that is not lowercase letters, digits and single hyphens, is `ArgumentException`. The committed pin files'
  identity inputs are the adapter's project file and, for Bepu, its `packages.lock.json`; changes to the adapter's
  or the fixture model's code are covered by `adapterRevision`, as the contract says of the shims.
  `vehicles identity` reads the pin file and inputs under the working directory and, with no pin file (Jolt and
  Rapier in slice 1), exits 2 with `vehicles identity: <engine>: <reason>`.
- T045: data-model.md's Vehicle test world left the generator's details open; `VehicleWorldGenerator` settles them
  and data-model.md now lists them: an 8 m grid; the thin wall's near face at x = 430 (x ∈ [430, 430.1],
  z ∈ [18, 38]); the ramp centred in its zone (z ∈ [87, 93]); the enclosure inside the heightfield, the X sides
  over the full Z range and the Z sides between them, split into 16 m panels so no triangle spans a whole side;
  and the rolling terrain as three sines (along X, Z and the diagonal, wavelengths drawn from the seed in whole
  metres from 20 to 60, phases from the seed), faded by a smoothstep over the 20 m inside each edge and scaled to
  a 1.0 m peak. The sines are the core's bit-exact `SimMath.Sin`, so the file is the same on every machine. The
  committed world is 223,612 bytes, checksum `44e663605077e68c`, with 98,304 heightfield and 696 mesh triangles.
- T046: selection-config.md names the rules, not their wording; `SelectionConfigValidator` uses the messages T026
  pins in 015's vocabulary, reports a problem with the whole file at `config`, as 015's configuration does, and
  stops at binding errors (a missing, unknown, repeated or non-number member) before any rule runs. A rule whose
  bound names another field runs only when that field passes its own rule. `SelectionConfigValidator.Load(path)`
  reads a file of at most 1 MiB for the commands that take one. selection-config.md's Rules now say so.
- T047: research R22 had the fixture's corners meet "the core world" by box query and segment sweep, but
  `IVehicleEngine.Load` hands an engine only the kept triangles, so `FixtureModel` indexes those triangles
  on its own uniform grid (4 m cells, at most 1,024 a side) with the core's box-query rules: inclusive
  bounds, each face kept only in the cell of its reference point, IDs ascending. The geometry is the core's
  bit for bit. Gravity lowers each velocity once per `Step` call, before the internal substeps. Applied per
  internal substep, it would leave a chassis that the wheel model holds up with exactly gravity × dt
  committing a downward velocity of gravity × dt × (n − 1) / 2n at every step: 0.16 m/s at 30 Hz and
  0.24 m/s at 20 Hz, against T028's 0.1 m/s rest bound. A corner whose sweep meets nothing is also tested on
  the segment from the box's centre to the corner's end, so a corner left a few ulps behind a surface is
  pushed out (at most 1 m/s) instead of sinking. Chassis against chassis is a linear impulse at the centres
  of mass. Four contact passes per internal substep. A chassis whose box query passes 4,096 candidates
  faults the step (`EngineFault`, the fixture's detail 7). `fixture.json`'s `engineSettings` name the
  gravity rule, the passes and the recovery. `EngineCatalog.Create("fixture", root, fault)` refuses a fault
  the fixture does not hold with `ArgumentException`; only `none` exists until T073. R22 says so.
- T047a: the measured run (research R21, Measured on the fixture) changed the generated streams' command
  rule to "lanes, then roam" (data-model.md, Vehicle scenarios); the arena is unchanged. Its two governors
  read the committed state, so a generated stream's commands now depend on the engine, as
  `turning-circle`'s do: `VehicleStreamGenerator` (T091; its coverage check T092) steps a server world
  with the candidate's engine factory while it generates, and contracts/vehicles-cli.md says so beside the
  named streams that build their commands while recording. The run also found that the placeholder vehicle tips onto its side in a
  full-lock turn at 7 m/s and when struck broadside at 6 m/s (its static stability factor, about 1.0, is
  below `tireGrip` 1.2); R21's Risks note what that means for `collide-side`, whose 8 m/s strike is above
  it.
- T030: the Phase 2 review measured that admitting `Vector3`, `Quaternion` and `Vector<T>` whole let Bepu's
  adapter call members whose .NET 10 bodies reach `MultiplyAddEstimate` (fused on x64 with FMA, unfused in
  WebAssembly: `Quaternion`'s product, `Concatenate`, `Divide` and `Lerp`, `Vector3.Transform`,
  `TransformNormal`, `Reflect` and `Lerp`) or platform trigonometry (`Slerp`, `CreateFromAxisAngle`,
  `CreateFromYawPitchRoll`, `Vector3.Sin` and its relatives) with no diagnostic, because the analyzer sees
  only the call site. The exemption now admits the three types wherever they appear and only a fail-closed
  list of their members (`Tables.SystemNumericsAdmittedMembers`, contracts/engine-adapter.md#numerics-member-allowlist),
  the data carriers and the lane-wise exact arithmetic, as 015's Vector128 allowlist does, so a member a
  later runtime adds stays banned. A member not on the list reports MMO1001 under the exemption, exactly as
  without it (015's fused members keep MMO1003 by name). The review proposed MMO1003 and MMO1002 for the
  estimate and transcendental members; that was not taken, because the member is reported for being outside
  the admitted set, which is MMO1001's own rule, and one rule keeps a single table that the IL scan pins
  rather than two classification tables a runtime upgrade could make wrong. The horizontal members (`Dot`,
  `Length`, `Normalize`, `Cross`) are left out as 015 leaves out `Vector128.Sum` and `Dot`: the IL scan
  reads the managed body, not the order a JIT's expansion sums lanes in. `Vector<T>.Count` is admitted,
  since Bepu's vector pin fixes it at 4 (R8), and a conversion is still checked by its target type.
  `NumericsAllowlistTests` pins the table to the contract, shows each entry admitted and 50 other members
  reported, and scans each listed member's IL in the running CoreLib; its own Theory shows the scan finds
  the 19 members the review measured, a horizontal one and a minimum. FR-004, the Bepu row of Complexity Tracking and 015's
  analyzer-rules.md MMO1001 row say so. The member list for the adapter is a minimum: T075 adds a member
  only if it is lane-wise and exact, and the scan then checks it.
- T020: the tie rows compile a contact tolerance of 0.03125 m, not the placeholder's 0.03 m, because no
  float placement puts the separation at exactly 0.03 m; 2⁻⁵ is inside the field's [0.001, 0.5] bounds and the
  separation at x = 2.03125 m is exact, which `TheTieRowsPosesSitExactlyAtAndOneUlpPastTheTolerance` pins so
  a change to the box arithmetic cannot quietly weaken the rows. They pin both sides of the rule: exactly at
  the tolerance at the end of the step begins a contact, and exactly at it at the end of the step before
  means already in contact.
- T024: `TheFirstStepAfterAResetDerivesContactsFromTheLoadedPoses` takes the "loaded state's poses for the
  first step after a load" from the standalone stage to the world: a history apart then a reset in contact
  begins nothing, and a history in contact then a reset apart still begins the contact the step brings, each
  equal byte for byte to a fresh world.
- T039: float rounding of rest − (rest − travel) can put a bottomed-out wheel's compression one step above the
  travel (6,646 of the 44,850 two-decimal pairs, 0.1/0.02 and 0.35/0.12 m among them, though not the
  placeholders), which the world then committed and refused on reload (`SimWorld.CheckVehicleFits`), so the
  record could not seed a window (R23). `WheelModel` caps the result, `Min(rest − Clamp(…), travel)`, which
  leaves every value already in range bit for bit, so no committed stream or golden changes;
  `Clamp(rest − (d − radius), 0, travel)` was not used because it rounds in-range values differently.
  data-model.md's `Compression` row says so; `WheelModelTests.ABottomedOutWheelsCompressionIsAtMostTheTravel`
  and `SimWorldVehicleTests.ABottomedOutWheelsCommittedStateReloads` test it.
- T034, T043: `IVehicleEngine` is `IDisposable`, and the caller of `IVehicleEngineFactory.Create` owns the
  instance and disposes it once on every path (contracts/engine-adapter.md#interface, Ownership). The review
  found that `StreamRunner` dropped one engine per run and per window, and Bepu's world-owned `BufferPool`
  allocates native memory that no finalizer frees. A finalizer in the Bepu adapter, the other option, was
  not taken: its timing is not deterministic and the collector cannot see the native memory's pressure.
  `SimWorld` does not own the engine, so 015's world API is unchanged; `StreamRunner` creates the instance
  after the vehicle configuration compiles, disposes it in a `finally` around the run and in a `catch` when
  the world's constructor or `Reset` refuses, and `StreamRunnerEngineOwnershipTests` holds both collision
  overloads of `Run` and `RunWindow` to one `Dispose` per path. T072, T075, T090, T118 and T150 now say how
  their engines are disposed.
- T043a: 015's `state-serialization.md` (Divergence report) and `wasm-api.md` (the agreement runner's refusal
  check) still showed stream version 2 as the unknown version after T043 made it decode; both now show
  `unsupported version 3; this reader supports versions 1 and 2` with the same "016 prevails" note, and
  T043a names them. The task's list of 015 contract edits had missed them.
- T042, T043: the Phase 2 review found two more 015 contracts that still described version 1 only.
  `recorded-stream-format.md`'s API block showed `FormatVersion = 1` and the three-member `RecordedStep`; it
  now shows `FormatVersion = 2`, `FormatVersionV1` and `SupportedVersions` with "016 prevails" notes and links
  to vehicle-formats.md#api for the rest, rather than copying 016's API a second time.
  `state-serialization.md` gave `StateSerializer.Layout` as 74 rows; it now says version 2 appends 26 vehicle
  rows (ordinals 74-99) and states the wheel's element index (vehicle index × 4 + the wheel). T042 and T043
  now name these edits. No code changed.
- T052, T054: "a penetration of exactly the tolerance passes" is tested bit for bit only where a float pose can
  sit on the bound: T052's flat-ground roof row and T054's head-on and rear rows. Those compile a 2⁻⁵ m
  tolerance as T020's tie rows do (T052 for its flat-ground roof rows, T054 for every row).
  Elsewhere no float pose puts a slope's or a rotated box's depth on a float tolerance, so those at-tolerance
  rows sit two of their geometry's float resolutions inside it (0.2 µm to 20 µm, each file's remarks give the
  values), and every failing row sits 0.001 m past it. T052's and T054's text says so.
- T061: the US1.12 row runs `simcore vehicles lockcount --engine fixture` in a child process, not
  `VehicleChecks.Run`. The lock check is the Selection library's Mono.Cecil instrumentation (research R16),
  which the Server library holding `VehicleChecks` cannot reference, since Selection references Server, and
  `vehicles checks` runs US1 scenarios 1 to 11 (contracts/vehicles-cli.md). The selection run takes US1.12
  from its lock phase, as T063 asserts. T061's text and the US1.12 coverage row say so.
- T062, T063: `non-finite-velocity`, `drives-out-of-bounds` and `coverage-parked` act only in the generated
  streams. A step fault in a named stream would stop `streams record --fault` and fail every check that steps
  that stream, US1.8's two `streams verify` runs included, so it could not fail exactly one check (research
  R22, "Each check runs in isolation"). Their rows of `FaultTableTests` and `SelectionRunServerPhaseTests`
  therefore pass once T092 wires the generated streams' coverage check into `VehicleChecks`, not at T073 and
  T078. T073, T078 and T092 say which task makes which rows pass, Phase 3's checkpoint names the exception
  and Phase 4's checkpoint runs both classes.
- T066: the test compiles today, because T012a landed `AdapterCompilation` and the Bepu package references,
  so it is red at run time: the Bepu row fails while `src/MmoEngine.SimCore.Vehicles.Bepu` holds no committed
  source (T075 adds them) and the fixture row already passes on T047's engine. T066's "Red:" text says so.
- T067: the counting callback is `BepuEngine.BeforeTimestep`, an `Action<Simulation>` that `Step` calls once
  immediately before each `Timestep` and `Load` and `Begin` never call; a delegate keeps the adapter's type
  set as it was, so `EngineNeutralityTests` is unchanged, and T075 now lists it. The static mesh holds H + 2M
  triangles for the core's H heightfield and M mesh triangles, not `CopyStaticTriangles`' count, because
  research R4 emits each mesh triangle in both windings; T067's text says so.
- T068: the tests settle the check line's parts, which the contract named without spelling them: measured
  values and bounds as `<name>=<value>` pairs with the report's names, `step=<n>` on a `fail` line whose
  failure names a step, `processes=2` on scenario 8's line, and the total `vehicles checks: <n> checks, <p>
  pass, <f> fail`; and `vehicles lockcount`'s managed site line `<member> in <method>: <count>`.
  contracts/vehicles-cli.md records both, and contracts/selection-report.md gains a Check values table with
  every scenario's measured and bound names, the ones `FixtureChecksTests`, `BepuServerChecksTests` and
  `VehiclesChecksCommandTests` share. The refusal rows (`FaultOnAnotherEngineOrAnUnknownCodeExitsTwo`,
  `MissingStreamsExitTwo`) also assert stderr holds no parse error: 015's parser exits 2 and names every
  unknown token, the refused option, code and folder included, so without it those rows passed before
  `--engine`, `--fault`, `--streams` and `vehicles checks` existed.
- T048: the tests settle how `VehicleScenarioCatalog` reads data-model.md's recorded rows, which T069 implements.
  Every governor and phase switch reads the horizontal centre-of-mass speed √(vx² + vz²), in `double`, from
  the committed state before the step. `turning-circle` holds `Right` on every step and `Forward` exactly on
  the steps that start below 5 m/s. `brake-to-stop` holds `Forward` alone until the first step that starts at
  or above 0.99 × top speed, `Back` alone from that step through the first step that ends below 0.1 m/s, and
  ends exactly ⌈1 s × rate⌉ steps later with no `Forward` in that second. `ramp-jump`'s "`Forward` until
  15 m/s, then held" holds the speed, as research R20's "the stream's 15 m/s" at the lip reads: `Forward`
  alone on exactly the steps that start below 15 m/s and no button on the others, switching before the centre
  reaches the lip at x = 430, for 8 s. `rolling-terrain` starts at x ≤ 120 with z in (60, 180) facing +X and
  holds `Forward` without `Back` for its first 30 s, steering allowed: 30 s along +X at about 20 m/s would
  leave the 512 m world, so the diagonal pass has to come within those 30 s, and T069 lays the course. A
  distance to a feature ("40 m apart", "30 m before the wall") is accepted from the centre or the chassis
  face, "aimed at" allows 0.1°, a missing command holds no button, and the spawn height is asserted only
  where the ground under the four wheels is level (`ramp-jump`'s start, 60 m before the lip at x = 370, lies
  on the rolling terrain's fading edge).
- T068, T068a: the two files compile on their own, since they name this phase's new types only in comments,
  so their red is at run time once the project compiles: `streams record --engine`, `--fault` and `vehicles
  checks` are unknown to 015's parser (exit 2) until T070 and T072. Their "Red:" text says so; the project as
  a whole does not compile until T069 to T078 add the types the other red files name.
- T069: data-model.md's rows left the places, lengths and two phases open; `VehicleScenarioCatalog` settles
  them, and data-model.md's Vehicle scenarios now lists them. `rolling-terrain`'s course runs along z = 85
  across the zone, then round a 130 m circle about (245, 215), whose first quarter is the diagonal pass, so a
  faster or slower engine only ends elsewhere on the circle and never reaches a wall. It is steered by pulses
  toward a point 30 m ahead, pressing a steering button only while the front wheels are steered less than
  4.5° that way. A 0/3° pulse alone was measured first: on the fixture a one-step 3° pulse at 20 m/s turned
  the vehicle by only about 0.34°, so the course drifted to a 225 m radius and ended 10 m from the north wall;
  with the 6° cap it holds the circle, at most 12.4° of tilt, and ends upright on the flat ground north of the
  zone. `brake-to-stop`'s last second holds no button, because `Back` at rest engages reverse, so "`Back` until
  at rest plus 1 s" now reads "then 1 s with no button"; each of its phases ends after 15 s at the latest, so
  an engine that never reaches 99% of top speed or never stops still records a stream (whose check then
  fails) rather than refusing to record. Every step carries a command for every vehicle, the coasting ones
  holding no button, so `rejected-commands`' invalid commands, each holding `Back` and `Left`, sit between
  valid ones. A recording reads the committed vehicles at the vehicle record's offsets rather than through the
  loader, so an engine's state that a reload would refuse still records.
- T070: `streams verify --engine` reports a step whose version 1 part hash differs with 015's `DIVERGED` line
  and a `  v1PartHash  expected <x16>  server <x16>` line (after the `  hash` line when the full hash differs
  too), which the contract had not spelled; the line is built in `StreamsCommand`, so 015's `DivergenceReport`
  is unchanged. `--fault` without `--engine fixture` is refused before the engine is built and before any
  folder is read, so `verify`'s refusal names the fault even when the engine's folder is empty or absent. An
  engine that is not built prints `EngineNotBuiltException`'s own line (`rapier: not built; …`), as T044
  intended. With `--engine`, `record` refuses a configuration with no `vehicles` section (exit 2), which
  contracts/vehicles-cli.md now says. The vehicle streams' folder is the constant
  `StreamsCommand.VehicleStreamsRoot`, and `StreamWriterTests.TheVehicleStreamsFolderIsWrittenOnlyThroughStreamFiles`
  requires every `src/` file to name it through that constant and `StreamsCommand.cs` to write no file but
  through `StreamFiles`, beside the unchanged exactly-once rule, so later commands that default to an
  engine's streams (`vehicles checks`, `agreement prepare --engine`) take it from `StreamsCommand`.
  `StreamFiles.cs`, which T070 names, needed no change: its three calls take any folder and stream.
- T071: the checks live in the server library, as the plan places them, but take the `SelectionConfig` record
  of T046, which lived in the selection library, and the selection library references the server library. So
  the record (with `SelectionConfigLoad` and its setting records) moved to
  `src/MmoEngine.SimCore.Vehicles.Server/SelectionConfig.cs`, keeping its namespace
  `MmoEngine.SimCore.Vehicles.Selection.Config`, so every caller and test is unchanged; the validator and the
  fingerprint, with FluentValidation, stay in the selection library, which reaches the record's internal
  `FromLeaves` through the server library's `InternalsVisibleTo`. The states' reading, the double geometry and
  the penetration measure the seven oracles share are in `Checks/CheckStates.cs`. Where a sibling test left a
  detail open, the checks settle it: a clause names the first step it fails at (the top speed fraction and the
  heading change name none); braking with no rest step measures its lowest speed and its path to the last step;
  turning's direction is the sign of the summed heading changes, and points on one line give the largest finite
  radius error; a wheel's distance d is the plane distance, in double, of the triangle the core's
  `SegmentQuery` returns for the float ray, and the chassis box meets the triangles `QueryBox` returns for its
  horizontal extent at every height; the ramp's and wall's chassis centre is the state's position. A clause that
  needs something to happen at all (an airborne run, a landing, a pair that meets, every wheel down) has its own
  measured count and bound (`airbornePhases`/`minAirbornePhases`, `landings`/`minLandings`,
  `contactPairs`/`minContactPairs`, `wheelsInContact`/`minWheelsInContact`) and condition (`no airborne
  phase`, `no landing`, `no contact`), so such a run fails rather than passing vacuously; contracts/selection-report.md's
  Check values table lists them.
- T072: US1.6's closing-speed clause applies to runs of exactly two vehicles, the scenario's Given ("two vehicles
  coasting into each other"), so to `collide-head-on`, `collide-side` and `collide-rear`; `pile-up` is held to the
  event and penetration clauses for every pair. Its four vehicles meet in a pinwheel, each front against a
  neighbour's side, and slide past one another, so a pair's centre-to-centre closing speed need not fall however
  well the contacts are resolved (the fixture measured 0.51 of the speed before the event, three steps on).
  `VehicleChecks` runs a scenario's streams side by side, each in its own worlds on its own engine instances, and
  reads them in order, so its result is the one running them one by one gives (US1.10 over the 14 streams took
  69 s one by one in a Debug build, 20 s of it `rolling-terrain`'s 60 reloads). Its scenarios over several
  streams give the first failing stream's result, else the first stream's; a step fault is the check's
  `StepFaulted` failure and a stream the build cannot compare its `StreamNotComparable` failure, and anything
  else that stops a check (a missing folder or stream, a refused stream, an engine that will not load, a child
  that cannot run) is `VehicleChecksException`, which `vehicles checks` exits 2 for. `vehicles checks` gains
  `--seeds` with the coverage check (T092). Measured on the fixture's 14 streams recorded in the scratchpad
  (`streams record --engine fixture --all`, not committed), every check passes but three, which fail against the
  committed placeholders, not through the checks: US1.3's least-squares radius is 5.12 m against the ideal 4.0 m
  (radius error 0.279 against 0.25); US1.4's front right and rear right wheels bottom out on the rolling
  terrain's crests during the circle, the ray from the attach point reaching the ground 0.154 m inside the
  bottomed-out wheel at step 399 (the chassis box never touches it); and US1.5's airborne run starts 4 steps after
  the lip crossing against `lipAirborneWithinSteps` 3, because with `substeps` 1 each committed state's wheel
  contacts are those of the rays cast at the start of its step, one step behind its pose, which research R20's
  2.8-step estimate did not count. T061's row for each, and T068's two unfaulted rows, pass once T074 resolves them
  in the fixture, the placeholders or the bound, with the tests and contracts that state those values.
- T073: an engine sees only the chassis bodies (contracts/engine-adapter.md#interface), never a command, a wheel or a
  stream's name, so no fault could be written as "apply the rejected command" or "only in the generated streams".
  Each model fault acts on what its target looks like from the bodies and keeps to what only its target's stream
  reaches, measured on the fixture with `vehicles checks` over streams recorded with the fault: exactly the
  targeted check fails and the other ten pass, for all ten check faults. The rules (data-model.md, Fixture engine
  and fault table; the remarks of `FixtureModel` and `FixtureEngine`): `overshoot-top-speed` adds the drive
  difference of a 3% higher top speed (measured 2.9999%, 3.0% to one place); `weak-brake` gives back half of b in
  [0.8, 0.99) of top speed (distance 1.588 of v²/2b); `under-steer` takes 15% of the yaw rate out at 4 to 6 m/s
  (radius error 0.506, speed error 0.279; taking half out scrubbed the speed to 4.1 m/s, so the speed clause failed
  first); `sinks-on-slopes` adds 4 g down over a non-level heightfield triangle, and only at half the top speed or
  more, because `ramp-jump` starts from rest on the rolling terrain's fading edge and dragged its chassis there
  without the speed gate, failing US1.5 too; `sticks-to-ramp` cancels the horizontal velocity over a sloped mesh
  face, so the vehicle never crosses the lip and the check reports `no airborne phase`; `vehicles-pass-through`
  makes no pair contact; `no-continuous-collision` drops only the meshes' sweep and meets a mesh only with a corner
  already behind it at a step's first internal substep, because one internal substep for everything (the first
  draft) also failed US1.5's landing and US1.6's side-on penetration; `state-survives-reload` keeps a step count
  across `Load`; `hidden-accumulator` acts after 2 s since `Begin`, so `rejected-commands`' one-step worlds (its
  last rejected step is 1.33 s in) still match; `rejected-command-applied` keeps two steps of history and brakes
  when the core's drive stops at 0.5 to 4.5 m/s, which in the named streams happens only at `rejected-commands`'
  rejected steps 10, 20, 30 and 40, none one or two steps after a window start, so US1.10 is unchanged.
  `non-finite-velocity`, `drives-out-of-bounds` and `coverage-parked` act in worlds of more than four vehicles, so
  in the generated streams and also in the steady-state source's `steady-8`: SelectionRunServerPhaseTests lets the
  lock check fail with that `StepFaulted` for the first two, and a parked `steady-8` takes no lock, so T077's
  `vehicles lockcount` reports a step fault as the lock check's `StepFaulted` failure. Their `FaultTableTests` rows
  still pass only once T092 wires the coverage check in (the `SelectionRunServerPhaseTests` rows of the first two
  pass at T078, the T078 decision); a scratch probe stepping the engine directly showed each acting with eight
  bodies and not with four. The no-fault model is bit for bit T047's, so `fixture.json` and `adapterRevision` are unchanged.
- T074: the three checks the fixture failed on its first run (the T072 decision) were the placeholders' and the
  defaults', not the fixture's, so T074 changed those and not the model. US1.4: with 0.25 m of travel, 0.109 m of
  it taken at rest, the wheels bottomed out on the rolling terrain's crests at full throttle and the ray reached
  0.154 m into the bottomed-out wheel; 0.30 m still sank 0.061 m and 0.32 m 0.021 m, so the placeholder is 0.35 m,
  the whole rest length (largest compression 0.338 m, no penetration), with the damping unchanged (5,000 N·s/m would
  also have worked, but one placeholder changes less). US1.3: the turning circle stayed 27.9% over L/tan δ with 16
  tire passes, 4 substeps or μ = 3, so it is the core model's geometry, not slip (research R2, Risks: the turn
  follows the outer front wheel, 26% over at the placeholders), and `turning.maxRadiusError` is 0.35, which the
  spec's tolerance assumption allows as a bad default shown by a check (US1 scenario 3's text and its reason
  updated). A smaller steering limit was the other option (25° gave 17.4%); it was not taken because it moves the
  vehicle every stream drives and research R21's tipping limits, where the bound moves only the check. US1.5: a
  committed step's wheel contacts come from the rays cast at its start, so the airborne run starts 3 or 4 steps
  after the crossing at 15 m/s and 30 Hz; `landing.lipAirborneWithinSteps` is 4 (US1 scenario 5's text and its
  reason updated). Every other measured value was unchanged by the travel, and research R21's coverage still holds
  (re-measured: 32 seeds with a vehicle's four wheels out of contact, 3 in flight, shortest path 60.9 m). The tests
  that state those values follow: T051's rows are 34.99%/35.01%, T053's 4 and 5 steps, `SelectionConfigValidatorTests`'
  committed values, the contract placeholder transcription in `VehicleConfigRuleTableTests` and the `WheelModelTests`
  compression rows (half travel 0.525 m, full travel 0.35 m, bottomed out 0.30 m above the ground); the fault
  table's `under-steer` detail reads "radius error above 35%". With the streams recorded, `vehicles checks --engine
  fixture` passes all eleven checks: US1.5's landing penetration is 0.0226 m against 0.03 m, the closest margin.
- T075: the contract gave the vector guard's message as one fixed text, `…Vector<float>.Count is 8 and Vector256 is
  hardware-accelerated`, which is false for a process that fails the guard another way (`MaxVectorTBitWidth=128`
  gives a count of 4 with `Vector256` still accelerated). `VectorWidthGuard.Require128()` names the process's own
  count and acceleration in the same sentence, which on a default x64 process is exactly the contract's text;
  contracts/engine-adapter.md and T075's text say so, and `VectorWidthGuardTests` matches only the sentence's
  start, as before. The commands print it and exit 2: `StreamsCommand.TryCreateEngine` catches the catalog's
  `InvalidOperationException`s (the not-built refusals and the guard, the only two `EngineCatalog.Create` throws),
  and `VehicleChecks.Run` turns the guard's refusal into `VehicleChecksException`, which `vehicles checks` exits 2
  for. The adapter settles what the contract left open: the chassis is a `Compound` with one `Box` child at
  (0, `chassisOffsetY`, 0), since Bepu integrates about the body origin and a compound builder would recentre the
  child; unconstrained chassis are integrated over the solver's substeps like constrained ones, so a chassis that
  meets the ground mid-step was integrated one way; `Load` releases any earlier `Simulation` and `BufferPool`
  first, since US1 scenario 9 loads one instance twice; a world with no triangle has no static; and `Step` faults
  with its own detail 7 on a substep length that is not positive and finite, which Bepu's `Timestep` would throw
  on. The allowlist holds exactly the 67 members and 17 types the built adapter references.
- T076: Bepu's 14 streams were recorded at identity `bepu 2.5.0-beta.33 eb60ee52c10d1405` in 7 s, and a second
  recording into a scratch folder gave the same file hashes. On this machine (x64, the vector pin) `vehicles
  checks --engine bepu` gives 9 pass and 2 fail: US1.5's landing penetration is 0.0372 m and US1.6's `pile-up`
  penetration 0.0497 m, against the 0.03 m contact tolerance; US1.8 to US1.11 pass, so the history-free mode holds
  reset equivalence on the committed streams. These verdicts are evidence the selection records (tasks.md, "Real
  engines' verdicts"), so no test asserts them and the adapter's settings, which the pin file fixes (research R7),
  were not tuned to them.
- T077: data-model.md's steady-state source left its facing, its draw rule and its speed open, and with
  `Forward` drawn three steps in four a vehicle reaches top speed in seconds, where a turn back from the arena
  governor's 40 m would leave the arena or tip it. `SteadyStateSource` spawns the ring facing the centre, so the
  first contacts begin within seconds; draws one `SplitMix64.At(seed, 1 + n·k + i)` per vehicle and step (drive
  `Forward` 6 in 8, `Back` 1 in 8; steer `Left`, `Right` or neither); and adds a speed governor that drops
  `Forward` at 5 m/s and above, before the arena governor. data-model.md's rows say so. `vehicles lockcount` runs
  the managed count in process (`ManagedLockCount`): the engine's assemblies instrumented into a new temporary
  directory and loaded with the adapter in their own `AssemblyLoadContext`, every other assembly shared, so the
  copy's engine is the core's `IVehicleEngine` and its sites count in `LockSiteCounter`'s slots, one block per
  assembly. A site is a call to a member of MMO1006's blocking types that acquires or waits, by name
  (`BepuLockSites.AcquiringMembers`), one of MMO1006's blocking members, or any member of PLINQ's types
  (`ParallelEnumerable`, `ParallelQuery`), every one of which runs on worker threads the caller waits for;
  releases, signals, constructors and state reads are not, so Bepu's constructors and `SpinLock.IsHeld` never
  count as locks. The blocking list is copied from the analyzer, which is a compiler
  plug-in, and `LockSitesTests` keeps the copy equal to `Tables.cs`. Bepu's static list is 11 sites (five in
  `BepuPhysics.dll`: `IslandAwakener`'s `SpinLock.Enter`, `ConstraintRemover`'s `lock`, `LocalSpinWait`'s and the
  solver's spins and yield; six in `BepuUtilities.dll`: the thread dispatcher's waits and join, the task stack's
  spins); on this machine its counted window took 0 lock calls, as research R16 measured for clear-rebuild mode,
  which is evidence and not asserted. A step that faults ends the count with
  `<engine>: steady-<n> step <s> faulted: <code> at <path>` and exit 1, the lock check's `StepFaulted` (the T073
  decision), since the contract's exit 2 would make it a crash; vehicles-cli.md's row says so.
- T078: the server-checks child is `vehicles checks --json <file>`, a new option, because the check line drops
  what the status details need (which clause failed, the restart step, the fault, a not-comparable refusal's
  values); `CheckResultJson` writes the results with every failure's members and reads them back bit for bit.
  A fixture candidate whose fault changes its identity has its streams recorded first, `streams record --engine
  fixture --fault <code> --all` into `<work>/<candidate>/streams`, as a model-fault status input's are, since the
  committed streams carry the unfaulted identity. A server-side phase that crashes, cannot be read or runs past its
  timeout is `BuildNotRun` `{build: "server", reason}` in every mode, its checks `NotRun` with that reason
  (`CheckResult.NotRunReason`): FR-037 has no crash row, and NotBuilt keeps such a candidate from being judged, or
  Qualified, on checks that did not run; slice 1's Jolt and Rapier, which have no server factory, end NotBuilt this
  way in a server-side run. US1.12's check is `lockCalls` against `maxLockCalls` 0 on `steady-8`, and a lock adds one
  `TakesLock` reason per counted site; `StreamNotComparable`'s `found` and `expected` are read from the refusal's
  detail. The run prints `report none` until T094 and T095 add the report. Two candidates' server-side phases run
  at once by default (`MaxParallelCandidates`), since each child has its own environment and files and none of these
  phases is timed: a `SelectionRunServerPhaseTests` row (two fixture candidates) took 81 s one at a time and 53 s
  two at a time on 4 cores, so the class's 13 rows take about 12 minutes rather than 17. Its `non-finite-velocity`
  and `drives-out-of-bounds` rows already pass, through the lock check's `steady-8` (the T073 decision); only
  `coverage-parked` waits for T092. selection-report.md and vehicles-cli.md say so.
- T060, T077 (Phase 3 review): US1.12's denial runs through the production window. `ManagedLockCount.Count`
  (internal) is the counted window, which `Run` calls once the instrumented copy is loaded, and
  `VehiclesCommand.WriteLockCount` (internal) is the command's output and exit code, split out of `Lockcount`.
  `AnEngineWhoseStepTakesALockIsFailedTakesLockByTheLockCount` hands `Count` a test engine that wraps the fixture and
  calls the Roslyn-compiled assembly's instrumented `Stepper.Step` once per `Step`, so the count is 1,000 ×
  `substeps` (the core calls the engine once per substep), which shows the 300 warm-up steps' locks left out;
  `SelectionRunServerPhaseTests.ALockTakenIsFailedTakesLockInEveryMode` feeds `WriteLockCount`'s output to the run
  through a scripted launcher. A whole `IVehicleEngine` compiled with Roslyn was not needed: the test project is
  not analyzed, so a test engine may take the lock through the already instrumented assembly, and `Count` is the
  code `Run` runs.
- T067 (Phase 3 review): a Bepu `Fail` row is checked as far as the contract fixes it. A failed check may leave
  out values it could not reach (selection-report.md, Check values), so the test does not require every name: it
  requires the recorded values to be the scenario's, finite, with at least one outside its configured bound, and the
  failure's own value outside a configured bound of the scenario under that bound's relation. The expectations gain
  the contract's count values (`wheelsInContact`, `airbornePhases`, `landings`, `contactPairs`) and US1.5's
  `landingPastLipMetres` (above 0, a bound the contract fixes and the check does not list), so every failing clause
  has a bound to break. On this machine that covers US1.5's 0.0372 m and US1.6's 0.0497 m penetrations.
- T070, T073 (Phase 3 review): `--fault` and the fixture pin file's `fault` take only the fault table's model
  codes, the identity-preserving ones included, which narrows the pre-implementation bullet's "any fault-table
  code". An input code (`stale-expected-hash`, `other-identity-stream`, the build, license and fit inputs) names
  committed data or a stream mutation that the tests and the selection run build, not anything the fixture runs,
  so it is refused like an unknown code: exit 2 with `"<code>" is not a model fault of the fixture engine's fault
  table; …`. The fault refusals throw `ArgumentException` without a parameter name, so the printed line carries no
  `(Parameter 'fault')` suffix.
- T072 (Phase 3 review): US1.8 leaves `differingSteps` and `processes` out when a child reports a step fault or a
  stream that is not comparable, as selection-report.md's Check values already required and as the other checks'
  `CheckResults.StepFaulted` and `NotComparable` do; its line then reads `fail StreamNotComparable (bound
  maxDifferingSteps=0)` or `fail step=<n> (bound …)`. vehicles-cli.md's "scenario 8's adds `processes=2`" now reads
  "when it measured".
- T070, T073 (Phase 3 second review): `--fault none` is accepted and runs the plain model, though `none` is not a
  row of the fault table: it is the value `fixture.json`'s `fault` member commits and that data-model.md and
  engine-adapter.md#engine-identity already name, so refusing it would make the committed default a usage error.
  vehicles-cli.md's Faults now says the code is `none` or a model code, and
  `VehiclesChecksCommandTests.FaultNoneIsTheFixtureWithNoFault` holds it. The input codes keep the single "not a
  model fault of the fault table" refusal of the earlier review bullet, which already names the reason they are
  refused.
- T056, T072 (Phase 3 second review): US1.8's setup errors are the check's "cannot run", not a crash.
  `ReproducibilityCheck.Evaluate` turns an `IOException`, `UnauthorizedAccessException`, `InvalidDataException` or
  `Win32Exception` while it lays out the work directories or starts the children into `VehicleChecksException`
  (`US1.8: the child streams verify runs cannot be set up (<reason>)`), so `vehicles checks` exits 2 with nothing
  written instead of 1 with an unhandled-exception trace; the started children are still stopped and the work
  directories deleted. A trajectory check's `ArgumentException` (a run it cannot read) is converted as a stepping
  check's already was. The children are started through an internal `IChildLauncher`, the process launcher in
  production, so `ReproducibilityCheckTests` records each launch and asserts two children with the same arguments
  in two distinct work directories that hold the engine's identity files; `processes` is now the count of child
  runs whose output the check collected rather than the constant, and `ChecksScenarioEightRunsTwoChildProcesses`
  stays the end-to-end check of the line through real processes. The launcher is local to the check rather than
  the selection's `IChildProcessLauncher`, because that one runs a child to its end and US1.8 runs both at once
  and stops the first when the second cannot start.
- T073 (Phase 3 third review): the committed `fault-table.json` stores `targets` as the US1 check (`US1.1` to
  `US1.11`) or else the FR-037 reason code of the status row the fault exists for, not data-model.md's trace
  entries (US2.4, US2.9, US2.10, US6.2, "FR-037 row"), because `FaultTableTests` and the selection pick rows by that
  code and "FR-037 row" cannot tell `StepFaulted`, `CoverageNotMet` and `StreamNotComparable` apart. The browser
  faults are `kind` `model` with `identityPreserving` true, and `build-*` and `fit-*` are one JSON row per code.
  data-model.md now defines the file's shape under the table, its browser rows' Kind reads "model,
  identity-preserving, browser builds only", and T062 and T073 say the rows follow data-model.md in that shape. The
  file and the tests are unchanged.
- T068, T072 (Phase 3 third review): a check that measured nothing prints its reason code before `step=<n>`, so a
  step fault reads `fail StepFaulted, step=<n> (bound …)` rather than the earlier review bullet's
  `fail step=<n> (bound …)`, which shows a step and a bound with no value and does not say the step faulted.
  `VehiclesCommand.CheckLine` looks at the measured values before it adds the step; vehicles-cli.md says so, and
  `CheckLineTests` holds the step-fault, not-comparable, diverged, behavior-failure and pass lines. A
  not-comparable line names no step and is unchanged.
- T071 (Phase 3 third review): US1.5's late-airborne failure reports every value the run reached.
  `RampJumpCheck` returned on the late clause before it measured the landing, so a late run that landed reported
  `landings` 1 with no landing or settling value, while selection-report.md's Check values leaves those out only
  for `airbornePhases` 0 or `landings` 0. The late clause is judged first and stays the failure; the landing
  clauses decide only when it holds; a late run that never lands still fails late, with `landings` 0. The late
  rows of `RampJumpCheckTests` assert all six values.
- T072 (Phase 3 fourth review): `vehicles checks` writes `--out` and `--json` together or not at all, as the
  contract's "exit 2 … with nothing written" requires. It wrote `--out` first, so a `--json` that failed left a
  written `--out` behind an exit 2. A directory, or a file whose directory does not exist, is now refused before
  the checks run, which also spares a long Bepu run whose results could not be saved; once they ran, both files are
  staged beside their targets (`AtomicFile.Stage`) and only then renamed into place, so a later failure deletes the
  staged files and leaves every target as it was, an earlier `--out` included. `VehiclesChecksCommandTests` holds
  both orders of a missing directory and a `--json` whose temporary file name is too long, which fails only after
  the checks ran.
- T070 (Phase 3 fourth review): `streams record --engine` refuses a `--fault` that gives the engine another
  identity than its pin file's when `--out` resolves to or under the engine's committed folder, the default
  included. Without the refusal, `--fault weak-brake --all` with no `--out` replaced the 14 committed fixture
  streams with streams that the unfaulted fixture cannot compare and appended a faulted entry to their log. The
  rule compares the recorded identity with the pin file's own rather than refusing every model fault, so a pin
  file that commits a fault still records into its folder and `--fault none` or an identity-preserving fault is
  accepted there. The refusal comes after the engine is built, where the identity is known, and before anything is
  read or recorded.
- T070 (Phase 3 fourth review): the `--out` refusals compare folders without regard to letter case on every
  platform. On a case-insensitive file system (APFS, NTFS) `--out simcore/vehicles/streams/Bepu` with `--engine
  fixture` reached Bepu's committed streams past the ordinal comparison. Every guarded folder name is lowercase, so
  refusing a case-only variant on a case-sensitive host costs nothing, and the rule and its test rows are the same
  on every host.
- T078 (Phase 3 fourth review): a faulted fixture's `streams record` child that stops at a step fault is that
  stream's `StepFaulted` `{stream, step, fault}`, not `BuildNotRun`. FR-037 makes a step fault Failed, and the
  T062/T063 decision already said a named-stream step fault "fails every check that steps that stream". The run
  reads 015's `streams record: <stream>: step <n> faulted: …` line from an exit 1, fails each check whose streams
  (`VehicleChecks.NamedStreamsOf`, which US1.8 and US1.10 give as all 14) hold that stream, and marks the others
  NotRun, since the record stopped before their streams existed. No check measured anything, so these results carry
  no values or bounds. A timeout, any other exit, or an exit 1 without that line stays the phase's failure. No fault
  of the table reaches this today; `SelectionRunServerPhaseTests` drives it through a scripted launcher.
- T064 (Phase 3 fourth review): `ABepuCommandWithoutThePinExitsTwoNamingTheVariable` takes its expectation from
  the hardware. Its Given is a host whose default vector width exceeds 128 bits: there an unpinned process has
  8-lane `Vector<float>` with `Vector256` accelerated, and the guard refuses. On ARM64 or an x64 without AVX2 an
  unpinned process is already in the pinned state and the guard rightly admits it. The test reads
  `Avx2.IsSupported`, which research R8 measured as unchanged by the pin, and asserts the refusal when it is true
  and, otherwise, a child that ran past the guard to the verify total line. Nothing is skipped on either host.
- T077 (Phase 3 fourth review): `LockCountResult.Rejections` is the vehicle input-rejection events of the counted
  steps, one per rejected vehicle command, as `ManagedLockCount` counts them and the `<r> rejections` line reads;
  its doc comment said "the counted steps that had" one. The doc comment and vehicles-cli.md now say events; the
  exit 2 rule, any rejection in the counted window, is the same either way.
- T079, T080, T081 (Phase 4 red check): the tests settle details the contracts left open, which the contracts now
  hold. `agreement compare` prints a reset divergence as `RESET DIVERGED stream <stream>, build <build>, restart step
  <r>, first differing step <s>`, in the shape of 015's `DIVERGED` header, and lists the build `Diverged` in
  `agreement.json` with `diverged[]` holding record divergences only; `--compare v1-part` prints 015's `DIVERGED` report
  over the version 1 part. `engine/identity.json` is `{engine, release, fingerprint}`, the server's `.windows` are its
  records cut from S₀ every `windowSteps`, the fixture host is `MmoEngine.SimCore.Vehicles.Fixture.Wasm`, and `--fault`
  and `--modes` are refused before anything is built or written (vehicles-cli.md, engine-adapter.md). Every prepare
  generates `vseed-<nnn>`, so T091 depends on T092 as well as T090. `StreamRunnerVehicleTests`,
  `CompareOnA015WorkDirectoryPrintsExactly015sSevenBuildLines`, the version 1 rows of
  `CompareChecksEachManifestAgainstItsOwnVersionsFormats` and `WithoutAVehicleConfigurationItBehavesAs015` pass once
  their files compile: they pin what T043 or 015 built and T090 and T091 must keep, so their tasks' Red text says so.
- T082: `agreement compare` on a version 2 work directory first opens each `streams[]` file of its manifest as `streams
  verify` does, and one of another format version, vehicle rules revision or engine identity is `NOT COMPARABLE stream
  <name>: <detail>`, then `agreement: not comparable`, exit 2, nothing written. US2 scenario 7 asks for `compare` to
  exit 2 on such a stream, and no contract said how compare sees one; this reuses the open checks' detail, so the
  verify and compare lines are the same. The file names only existing types, so it is red at run time: its
  `EngineMissing` test and its `streams verify --engine` half already pass on T043 and T070, and the rest waits for
  T091's `agreement prepare --engine`.
- T083: the coverage check's misses are in seed order, a seed's path miss before its contact miss, and the airborne
  miss last, naming the last seed evaluated, since no single seed owes it; the failure is the first miss. With one
  reason per failed check, `StatusTable` then reports T063's `coverage-parked` row with the path condition and
  `FaultTableTests` with seed 1, unchanged. selection-report.md's `coverage` row (new in the Fields table) and
  data-model.md give the order and the three condition texts; `CheckResult.Misses` is empty for every other check.
- T084: `PlusAndLicenseRefFail` adds the contract's failing forms its table does not list (`+` and `LicenseRef-*`,
  alone, under `AND` and under `OR`), so every rule of the classifier's step 2 has a test.
- T086a, T089: a refusal row asserts the command's own refusal, not only exit 2: 015's parser exits 2 too and names
  every unknown token, the path included, so the scan refusals and `validate-report`'s `missing` and `over-16-mib`
  rows passed before the commands existed. A refusal row now asserts a `vehicles license scan: ` or `vehicles license
  classify: ` line (for the empty `--out`, 015's empty-path usage error, which every path option gives at parse time)
  and no `Unrecognized command or argument`. T086a's file names no new type, so it is red at run time.
- T084 to T086: license-scan.md gains an API section with the names the tests settle (`SpdxExpression`,
  `LicenseFailure`, `Inventory.Parse` and `ToJson`, `Boundary.Parse`, `Empty` and `ServerLibraries`, `LicenseResult`,
  `LicenseOverrides` and its file's shape, the two `NuGetCollector` methods, the `basis` and `origin` values and the
  browser rule matching a runtime asset to a boot-manifest assembly by file name without its extension), and
  vehicles-cli.md the scan's `--inputs` layout and `NUGET_PACKAGES`.
- T087, T088: the status-inputs folder holds 17 inputs, one per FR-037 row and `none` for the table's last row
  (Qualified), named by the fault table's code where it has one. T095's "one per FR-037 row" read as 16; the
  Qualified row needs its input too, as US2 scenario 11 covers every row. An outcome entry's `build` names it in a
  reason (`server`, `browser-host <mode>`), and a report `builds[]` entry is `{target, mode, outcome, seconds}`.
- T088: the decision half of the status-inputs test is its own test, `TheDecisionNeverReadsFixtureInputs`, and the
  rest is `StatusInputsLandInFixtureInputs`. `vehicles decide` (T101, Phase 5) validates the report first, and the shared
  run's report validates only once Rapier's entry carries its fit check (T119, Phase 8), so that half cannot pass at
  Phase 4's checkpoint. T119 now makes it pass, Phase 4's checkpoint names it as the exception, and Phase 8's runs it.
- T090: `BatchStepper`'s vehicle path fills what the contract left open. `LoadConfig` discards a loaded vehicle
  configuration, since the guard checked it at the previous configuration's rate; `LoadVehicleConfig` returns
  `NotReady` with no text when no configuration is loaded or the stepper has no engine factory; the stepper disposes
  the previous world's engine when it builds the next world, and the new one when the world's constructor refuses it;
  `Dispose` unloads everything and later load calls throw `ObjectDisposedException`; and an engine that refuses `Load`
  or `Begin` makes `Reset` throw `InvalidOperationException`, as `SimWorld` does, since 015's return codes have none
  for it and the fixture and Bepu never refuse. engine-adapter.md#browser-hosts says so.
- T091: T091 depends on T092's generator (every `prepare --engine` writes `vseed-<nnn>`), but the work order puts
  T092 after it, so T091 adds `VehicleStreamGenerator` (`NameFor`, `RateFor`, `Build`) to data-model.md's "lanes, then
  roam" design and T083's API, sharing `VehicleScenario`'s spawn, initial-state and state-reading helpers. On the
  fixture it reproduces T047a's measurements (every path at least 60.9 m, 5 to 17 contact events per seed, 32 seeds
  with a vehicle's four wheels out of contact, all four rejections). T092 keeps `CoverageCheck`, its wiring into
  `VehicleChecks`, `vehicles checks --seeds` and T083's tests. `prepare --engine` generates the seeds in parallel,
  each with its own engine instances, and reports them in seed order.
- T091: a manifest of an unknown version compares only its `rulesRevision`, not its `formats`: 015's rows
  (`manifest-format-and-rules`) still need the rules revision line, and T081's `manifest-version-3` row, a version 2
  manifest relabelled 3, must give the one manifest line, which comparing its formats with either version's would
  break. 015's simcore-cli.md and vehicles-cli.md say so. For a version 2 manifest the NotComparable lines run rules
  revision, vehicle rules revision, the five formats, then the engine; `--require` is parsed after them, since a
  version 2 work directory's builds come from its manifest's modes, while a version 1 work directory keeps 015's
  order, `--require` first.
- T091: a reset divergence's `RESET DIVERGED` line is printed after the build's first record report, if it has one,
  and is also written to `report/divergences/<build>/<stream>.windows.txt`; `agreement.json` gains `resetDiverged[]`
  for version 2 work directories only, so version 1's report is 015's byte for byte; a build whose records match but
  whose windows differ is listed `<build>: diverged after a restart in <n> of <m> streams; first: …`; a build with no
  `.windows` file, or its error file, diverges at the first window; and `--compare v1-part` compares the windows over
  the version 1 part too and cannot run on a version 1 work directory. It projects each layout 2 record to a layout 1
  record of its version 1 part and `v1PartHash` and uses 015's `CompareBuild`, so its report is 015's over that part.
- T092: `CoverageCheck.Evaluate` measures the states the generating run commits, through an internal observer on
  `VehicleStreamGenerator.Build`, so no seed is stepped twice; the seeds run side by side, each on its own engine
  instance, and are read back in the order given. Beyond its verdict and misses the check records measured values
  for `vehicles checks`' line (`seeds`, `shortestPathMetres`, `fewestContactEvents`, `airborneSeeds`) against FR-010's
  fixed bounds (`minPathMetres` 50, `minContactEvents` 1, `minAirborneSeeds` 1), since 015's line shape needs
  `name=value` pairs; its stream is the first miss's seed's, else the first seed's, and a step that faults while a
  seed is generated is its `StepFaulted` failure on the first faulting seed, with no miss. On the fixture it measures
  50 seeds, a shortest path of 60.86 m, at least 5 contact events per seed and 32 airborne seeds (17 s of a 56 s
  Debug `vehicles checks --engine fixture`). `VehicleChecks.Run` takes `seeds` (default 1 to 50) and runs the
  coverage check last, on the committed `simcore/vehicles/config/default.json` under the repository root and the
  content directory's `vehicle-world.mmcd`, unless a `scenarios` filter leaves it out (`coverage` is a name the
  filter accepts); `--json` entries gain `misses[]`; `vehicles checks --seeds` parses as `agreement prepare` does.
  selection-report.md's Check values and vehicles-cli.md say so.
- T092: `vehicles-pass-through` now acts only in a world of at most four vehicles (every named stream). Wiring the
  coverage check in made T062's `vehicles-pass-through` row fail two checks: with no chassis contact in the generated
  streams no vehicle tips onto its side, so no seed has an airborne vehicle and the coverage check fails its airborne
  condition as well as US1.6, while US1 scenario 13 needs exactly the targeted check to fail. The fault keeps failing
  US1.6 on the collision streams, mirroring the three faults that act only in the generated streams; the fixture's
  identity inputs do not cover the model's source, and its unfaulted behaviour is unchanged, so no committed stream
  changes. data-model.md's fault rules and `FixtureModel`'s remarks say so.
- T092: `VehiclesChecksCommandTests.AStreamThatIsNotComparableLeavesEveryMeasuredValueOut` (T068) counted every check
  line failed, which held while the command ran US1 scenarios 1 to 11 only. Its `--fault weak-brake` makes each
  committed stream not comparable, but the coverage check reads no committed stream: it generates its own on the
  faulted fixture and passes. The test now asserts the eleven `StreamNotComparable` lines, then exactly one coverage
  `pass` line, and a total of 12 checks, 1 pass, 11 fail.
- T093: the boundary file is keyed by source package as research R18 asks, each package covering components by
  ecosystem and name, where `*` stands for any run of characters (`libgcc-*-dev`, `Microsoft.NETCore.App.Runtime.*`),
  the first covering package in file order giving the evidence; a boundary component's expression is its own
  declared one, else its package's. The runtime-pack collector names the pack, not each of its assemblies: on the
  server each framework of the publish's `<app>.runtimeconfig.json` and each deps library of `"type": "runtimepack"`,
  on the browser the assets file's `Microsoft.NETCore.App.Runtime.*` download dependency, each `MIT` with basis
  `owner-default` and a `<repo>` origin, which the boundary covers; the committed NuGet tree gains
  `simcore.runtimeconfig.json` so the scan exercises it. `LicenseOverrides` lives in `NuGetCollector.cs` beside its
  one reader; `overrides.json` commits no override, since no candidate package needs one yet (Bepu's two declare
  `Apache-2.0`). The scan reads nuspecs from `NUGET_PACKAGES`, else `~/.nuget/packages`, refuses a missing nuspec and a
  path under neither named root rather than guessing, and `Inventory.Parse` refuses a member the contract does not
  name and an origin not relative to a named root. `vehicles license classify` prints a verdict line, then one
  `blocked` and one `boundary` line per entry. The golden expected results were written from the contract's rules
  by a script, independently of the classifier. license-scan.md and vehicles-cli.md say so.
- T094: the validator's API is `SelectionReportValidator.ValidateUtf8` and `Validate`, as T089 settles them, with 015's
  conventions, and its problem wording is the one T089's rows pin. Where a row could break a second rule (a candidate
  removed is also one out of place), both lines are printed. A candidate whose pin file is not committed (Jolt in slice
  1) has `identity.release` and `identity.fingerprint` null, and its `fingerprint.engines[]` entry null. The report must
  name every real candidate before Jolt's slice 2 lands, and the staleness check must keep working when the pin file
  appears. `InputFingerprint.Compute` reads the vehicle configuration's `vehicles` section and hashes its vehicle
  config block, and reads every stream file read-only. The writer leaves out the members T106 and T113 add, and writes
  Rapier's `fitCheck` as null until T119, so the run's report validates from T119 on, as T088's decision says.
  selection-report.md's Fields and decision-record.md's staleness table say so.
- T095: FR-037's table reads "in the table's order", so `StatusTable.Decide` now lists the reasons by row, those of one
  row in the order found. T078 sorted them by status, which gives the same order for every Phase 3 case. A required
  build with no agreement result is `NotRun` and `BuildNotRun`, unless the run skipped the agreement phase. So the run
  marks the agreement phase skipped whenever the phases before it decide every mode, whether or not the agreement
  phase was asked for. That keeps a `ServerSide` run's faulted fixture Failed with its server-side reasons only, as
  T063's tests require. The server-side phases, as one group, are skipped when the build outcomes and the license
  already decide every mode. They do not stop after the server checks, since US1 scenario 13 needs every other check
  to have run. The license scan always runs, since each target's result is a member the report needs.
- T095: no outcome file can give `ModeNotProduced` or an agreement-level `BuildNotRun`, and T095 lets an input that
  replaces outcome files hold failed or timed-out ones only. So `mode-not-produced` and `build-not-run` each declare a
  `build-mutation.json`, as the stream faults declare `stream-mutation.json`. `unpublished` withholds the host's
  outcome files of its modes, which takes the production path of a mode with no publish. `runner-not-run` withholds
  one build's runner. `license-gpl-transitive` holds the inventory that replaces its server scan, since T088's test
  reads the component from the input's JSON files. `build-failed`, `build-timed-out` and `mode-not-produced` act in
  every mode: a mode whose host did not build has its required builds `NotRun` with a `BuildNotRun` each, as the
  validator's valid report shows. An input that failed one mode only would list `BuildNotRun` beside its own code, and
  T087 holds each input to its row's code alone. An input's agreement phase needs a manifest of `flat-accel-30hz`
  alone (T088: one named stream and no generated one per build), so `agreement prepare --engine` gains `--seeds none`.
  vehicles-cli.md says so.
- T095: the agreement phase runs `agreement prepare` and `agreement compare` as child processes, the contract's
  commands, and reads `report/agreement.json`. It reads a diverged build's fields from the divergence report that file
  names. The in-process runner computes a work directory's records and windows once and copies them to each later
  build, since every build of one work directory runs the same managed code in this process. `vehicles select run`
  uses that runner until T162. `parallelEvidence.documented` follows research R27 (Rapier true, the others false)
  until T183a. selection-report.md's "How the report is produced" gains the settled phases, and vehicles-cli.md the
  command's layout.
- T093 (Phase 4 review): the runtime-pack components' origins are written from a new named root, `<inputs>`, the
  scanned build-output folder, instead of `<repo>`. The `vehicle-selection` job writes its builds under `$RUNNER_TEMP`,
  outside the repository, and `<repo>`-only origins made every scan of a CI build refuse its deps or assets file, so
  every candidate with outputs would have been NotBuilt (`BuildNotRun`) in every mode; the tests' publish folders held
  no outputs, so none saw it. `NuGetCollector.CollectServerRuntimePacks` and `CollectBrowserRuntimePacks` take the
  inputs folder in place of the repository, `Inventory.Roots` holds `<inputs>`, and the same outputs give the same
  inventory wherever they lie. Nuspecs keep `<nuget>`. The committed NuGet tree's assets file gains its WebAssembly
  runtime pack download dependency, so the browser scan lists one, and the two committed classifier inventories that
  carried a `<repo>/…/simcore.runtimeconfig.json` origin now carry `<inputs>/simcore.runtimeconfig.json` (their
  expected results are unchanged). The browser scan reads the host's `project.assets.json`, which `dotnet publish` does
  not write, so slice 2's `publish-host.sh` (T164) copies it from the host's `obj/` into `<dir>/<host>/<mode>/`.
  license-scan.md, selection-report.md and vehicles-cli.md say so.
- T088 (Phase 4 review): the shared `SelectionRunInputTests` run now writes its report (`ReportPath`), so every
  "exits 0" assertion checks the production exit path rather than a run that validates nothing. Until T119 gives Rapier
  its fit check, a full run's report has exactly one problem, `candidates[2].fitCheck: is required for rapier`, and
  exits 1 for it; the tests hold the written report's problems to exactly that list (`ProblemsUntilT119`), with the
  run printing them and `validate-report` agreeing, and the exit code to 0 when the list is empty, else 1. Every other
  rule of the report, one status per entry and mode and one result per required build among them, is so checked on the
  real run's report now, and T119 empties the list, after which the run must exit 0. The skipped `FitCheckFailed` and
  `TakesLock` rows left `EachStatusRowFixtureEndsWithItsStatusAndExitsZero`, which they passed without any selection
  outcome; `TheFitCheckAndLockInputsAreNotRun` holds the skip, and the US2.11 coverage row cites the tests that reach
  both statuses through a run (`ALockTakenIsFailedTakesLockInEveryMode`, and T114's).
- T094, T095 (Phase 4 review): a license target whose scan cannot run is written null, and the validator accepts the
  null only when every mode's status has a `BuildNotRun` reason whose `build` is that target and whose reason starts
  `license scan: `. The writer already wrote null, which the validator refused, so such a run exited 1 where FR-037 asks
  for 0. Null keeps the decision from reading a made-up Pass, and the reason carries what happened. A `NotRun`
  verdict object was not taken, since it would add a verdict to license-scan.md's set that the classifier never gives.
  The license phase also catches the JSON and member exceptions a collector can throw, so they become that reason
  instead of ending the run.
- T095 (Phase 4 review): every string the run copies from an outcome file, a child or an exception goes through
  `ReportText.Scrub`. It writes `--work`, `--engines`, `--publish`, `--status-inputs`, NuGet's packages folder and the
  repository by name, longest first and only where the path stands whole, masks any other absolute path as `<path>`
  (up to the next space, quote, bracket, colon, comma or semicolon, so a compiler line keeps its position and message)
  and any clock time as `<time>`. The report rule forbids both, and a real failed build's last lines hold compiler
  paths and MSBuild's `Time Elapsed`, so such a run's report would not validate. The validator and the cleaning share
  `ReportText.AbsolutePath()` and `ClockTime()`, so they cannot drift apart. The outcome files keep the raw lines.
  `build-failed`'s committed `interp-prebuilt` outcome now ends with such a line and `Time Elapsed 00:00:41.23`, and
  its `expected.json` gives them as the report does.
- T095 (Phase 4 review): `vehicles select run`'s agreement runner is now `ChildProcessAgreementRunner`, and it is also
  `SelectionRun`'s default. The in-process runner built Bepu's server factory inside the run's own process, which never
  carries Bepu's vector pin, so the guard refused and Bepu would have been NotBuilt in every mode even with every
  build passing; the tests hid it because their process is pinned. The runner starts `simcore agreement run-build --work
  <dir> --build <build>`, a new subcommand that runs `InProcessAgreementRunner.RunBuild` and checks the pin first for a
  Bepu work directory, through the run's launcher with the candidate's environment, which `AgreementRunRequest` now
  carries. Like the in-process runner it computes a work directory once, in one child, and copies the files to each
  later build. The tests still name the in-process runner, in their pinned process; `ChildProcessAgreementRunnerTests`
  shows Bepu's child gets the pin and no other candidate's does, and that a real child's environment, not the caller's,
  decides whether a Bepu build runs. vehicles-cli.md documents the subcommand.
- T095 (Phase 4 third review): the status inputs run in the candidates' pool, not after the fixture pair. One
  `Parallel.For` capped at `MaxParallelCandidates` takes the candidates, the fixture pair and the inputs, so an input
  can start before the pair has finished; only their lines and `fixtureInputs[]` come after the candidates'. Sharing
  the pool is safe, since each input runs in its own work folder from committed streams and reads nothing of the
  pair's results, and it saves wall time against the selection job's timeout; two pools would only make the inputs
  wait. `MaxParallelCandidates` (the T078 decision) so counts candidates and status inputs alike. selection-report.md,
  vehicles-cli.md and T095 said "after the fixture pair" and now say "reported after the fixture pair".
- T095 (Phase 4 third review): `parallelEvidence.documented` is research R27's before T183a's run and after it, never
  set by the run: true for Rapier, false for Bepu, Jolt and the fixture. Jolt's `Docs/Architecture.md` (v5.7.0),
  Deterministic Simulation, documents determinism for the same API call order and binary, and across platforms with
  `CROSS_PLATFORM_DETERMINISTIC`, but not independence from the thread count, which R27 only infers from its CI. The
  contract's example showed Jolt `documented: true` with that citation; it now shows `documented: false` and a null
  citation beside the post-T183a `made`, `threads` and `sameHashes`, and the validator tests' valid report gives Jolt
  and Rapier R27's values (their citation rows moved to Rapier).
- T095 (Phase 4 third review): the in-process runner's streams run in a `Parallel.For` that keeps each stream's failure
  and rethrows the first, in manifest order, unwrapped. `Parallel.ForEach` wrapped a stream's `IOException` (a work
  directory file that cannot be read) or the `InvalidDataException` of a server `.windows` file that is not whole
  records in an `AggregateException`, which no filter caught, so it escaped `Run`, the agreement phase and the selection
  run's own loop and stopped the whole `vehicles select run` (in `agreement run-build`, an unhandled exception), where
  FR-021 wants the build `NotRun` with its reason and the run to go on. Those failures stay the work directory's, so
  the build is `NotRun` rather than given a `.windows.error.txt`, which `compare` would report as the build's reset
  divergence. The `Lazy` keeps caching the failure, so every build of that work directory is `NotRun` with the same
  reason, as it would get the same files.
- T091 (Phase 4 third review): `agreement prepare --engine` refuses a `--streams` file of recorded stream format
  version 1 before any stream runs, exit 2 with an `agreement prepare: --streams` line. Such a stream has no vehicles
  and ran to layout 1 records, so prepare crashed with an unhandled `InvalidOperationException` when it cut the server's
  windows. And `agreement compare` now reports a version 2 work directory's stream of a supported version other than its
  manifest's `formats.recordedStream` as NOT COMPARABLE, `recorded stream format version <v> in the stream; the work
  directory's manifest names version <m>`, as vehicles-cli.md's "another format version … than the work directory's
  (its manifest's …)" already said; it reached the comparison and stopped as `cannot run` with a record-count message.
  No open check gives this detail, since both versions are supported, so the line names the manifest's version as the
  other value. Prepare never writes such a directory now, so only a hand-edited one reaches it.
- T091 (Phase 4 third review): a build's `.windows` file with stray bytes after its last whole window, too few for a
  window's 8-byte head, is reset-diverged at the step after the last record of the server's last window, the step the
  "ends late" case already names. `CompareWindows` dropped the parser's "whole" flag, so up to 7 stray bytes counted as
  a match while the same bytes in a `.records` file diverged.
- T094 (Phase 4 third review): `validate-report` checks a license `blocked[]` item's `reason` against `LicenseFailure`'s
  names and a coverage miss's `condition` against `CoverageCheck`'s three conditions, both taken from the code rather
  than copied, and a miss's `seed` as a whole number from 1 to 999, the range `--seeds` takes; the contract's "every
  enumerated value known" covered them, but only the members were checked. data-model.md's build outcome set now names
  `BuildNotRun`, which the report's `builds[]` uses for a build that did not run and no outcome file holds.
- T094, T095 (Phase 4 checkpoint): the whole suite's `StreamWriterTests.TheVehicleStreamsFolderIsWrittenOnlyThroughStreamFiles`
  failed, because `InputFingerprint`, `StatusInputs.BaseStreamPath` and the stream-fault inputs' copy in `SelectionRun`
  named `simcore/vehicles/streams` themselves: T070 made `StreamsCommand.VehicleStreamsRoot` the one naming site, but the
  selection library sits below the CLI and cannot reach it. The folder is now named once, by `EngineCatalog.StreamsRoot`
  in the server library, which both reference, beside the pin file paths it already maps; `EngineCatalog.StreamsFolder(engine,
  root)` gives an engine's folder, refusing an engine the catalog does not hold and an empty root, and
  `StreamsCommand.VehicleStreamsRoot` and `InputFingerprint.StreamsFolder` are that constant. The test now requires the
  catalog to be the only naming file and to hold no file-writing text, and `StreamsCommand.cs` to take its constant from
  the catalog, beside its unchanged rule that `StreamsCommand.cs` writes only through `StreamFiles.WriteCommitted`, once;
  vehicles-cli.md says so, and `EngineCatalogStreamsTests` covers the new member.
- T096, T097 (Phase 5 red check): the tests settle what the contract left open, and decision-record.md now says it.
  `DecisionRecord.ConditionalOn`, `ProvisionalCondition` and `ProvisionalGivesUp` (in
  `MmoEngine.SimCore.Vehicles.Selection.Decision`) hold the record's fixed texts, so the tests compare the constants
  with the contract's text rather than only the file. A `reasoning[]` entry's `lowestBrotli` is `{candidate,
  brotliBytes}`; `lowestBrotli` and `brotliTied` are null when the cost band holds one candidate; `tieBreak` is non-null
  exactly when rule step 1.4 decides; the `nonExactBepu` and `none` branches form no set. `gate9.statement` names each
  BitExact mode followed by its winner and uses three fixed phrases, so a test can check it without matching a whole
  sentence. `provenance.engines` is each candidate's `identity`, `decidingNumbers[]` has one entry per mode and
  candidate, and `amendmentCandidates[]` one per component, version, expression and candidate that needs it. The rule
  tests run `decide` in a fresh child process at the repository root, and `TheRecordsFingerprintIsTheReports` gives
  each report fingerprint values no repository has, so a `decide` that recomputed the fingerprint would fail it.
- T098 (Phase 5 red check): `SimCoreVersion.VehicleRulesRevision` is a constant no file holds, so the revision row goes
  through a seam, `VehiclesCommand.CheckStale(record, repositoryRoot, recompute, stdout, stderr, logger)`, the command
  after option parsing with the recomputation passed in; every other row runs the real command in a child process
  whose working directory is a repository copy. A `stale:` line's `<input>` follows the fingerprint's members
  (`engine <engine>`, `vehicleRulesRevision`, `vehicleConfig`, `selectionConfig`, `stream <path>`), with `none` for a
  null engine fingerprint or a stream on one side only, in the fingerprint's order. An invalid record is one that
  does not parse, has no `fingerprint` or has a `formatVersion` other than 1; a named record that is missing never
  falls back to the default path, which its row checks by putting a current record there.
- T099, T100, T100a (Phase 5 red check): these files name no new type, so they are red at run time: `vehicles
  decide` and `vehicles decision` are unknown to 015's parser, and the fixtures are not committed. `decide` reads its
  report as `validate-report` does (16 MiB, `SelectionReportValidator.ValidateUtf8`), so a file that is not JSON is a
  report that fails validation (exit 1) and a missing, directory or oversized file is unreadable (exit 2, a `vehicles
  decide: ` line), and an exit-2 row asserts that refusal and no `Unrecognized command or argument`. The gate plan's
  line has no whitespace and its `require` values are FR-018's required builds per mode.
- T100a (Phase 5 red check): an `evidence.parallelPhases` entry is `candidate` followed by every member of that
  candidate's `parallelEvidence`, `citation` included, as the rule table says; the record example showed a `note` member
  and no `citation`, and now follows the table. A `winnerLoadsExactlyOnServer` entry is exactly `{candidate,
  serverResetEquivalent}`, one per distinct winner. Each evidence row also decides a changed copy, which may differ
  from the first record only in that row's `evidence` member, so the rule is shown never to read a check, the evidence
  run or the pin.
- T096-T100a (Phase 5 checkpoint, red check): the checkpoint's filter was `FullyQualifiedName~Decision`, which also matches Phase 4's
  `SelectionRunInputTests.TheDecisionNeverReadsFixtureInputs`; that test runs the whole selection over the status inputs
  and passes only from T119, so Phase 5's checkpoint could not pass. The filter now names the `Decision` folder's
  namespace, `FullyQualifiedName~Vehicles.Tests.Decision.`, beside `VehiclesDecideCommand`.
- T101: the band now travels in the report. The contract said `decide` takes `decision.tieBand` from the selection
  configuration and also that it never reads the repository, and `VehiclesDecideCommandTests` and
  `DecisionRecordEvidenceTests` run it in process, away from the repository root. So the selection run writes the
  configuration's band as the report's top-level `tieBand` (after `vehicleConfigFingerprint`), `SelectionReport`,
  `SelectionReportWriter` and `SelectionRun` carry it, `validate-report` requires it as a number from 0 to 1 (three new
  `SelectionReportValidatorTests` defect rows), and `decide` reads the band from the report alone, which keeps "the same
  report gives the same record". selection-report.md, decision-record.md and data-model.md say so.
- T101: the rule settles what the contract left open. Bepu's NonExact branch needs at least one divergence result in the
  mode, every one `WithinBounds`: a mode with none measured (the slice-1 report has no `divergence[]` until T113) has
  nothing within bounds, so it is None. Two or more Qualified candidates where one has no cost c, or a cost-tied set of
  two or more where one has no Brotli bytes d, is a report the rule cannot decide: exit 1 with `path: problem` lines and
  nothing written, as for a report that fails validation; a lone qualifier wins without its numbers (the fixture
  self-check's `decide --fixtures` on a slice-1 report, which has no `browser[]` yet). `decidingNumbers[].divergence` is
  `{position, orientation, linearVelocity}`, each the largest `max` among the candidate's results in the mode.
  `tieBreak` is `lowest cost`, `fewest Brotli bytes` or `order bepu, jolt, rapier` (`order fixture, fixture-perturbed`
  with `--fixtures`); the steps state each threshold as
  the exact decimal with no trailing zero and end with `<winner> wins`, `bepu wins with NonExact` or `no winner`. With
  `--fixtures` the pair takes the candidates' place everywhere but `evidence.bepuVectorPin`, and the NonExact branch,
  Bepu's, does not apply.
- T101: the 28 fixture reports are committed data in the contract's report shape, `server`, `browser[]` and
  `divergence[]` included, though the validator reads those only from T106 and T113 (which must keep the fixtures valid
  when they add their rules). Each `<case>.expected.json` is what `simcore vehicles decide --report <case>.report.json
  --out <case>.expected.json` wrote, and `DecisionRuleTests` checks it against its own reference of the rule.
- T096 (T101's green run): two assertions of `DecisionRuleTests` were wrong and are fixed. `AssertGate9` built its
  failure message with `bitExact[i + 1]` eagerly, so it threw `IndexOutOfRangeException` on the last BitExact mode of
  every record; and `TheFixtureFolderHoldsExactlyTheNamedCases` sorted the file names before removing their suffixes, so
  `brotli-100-110.01` came before `brotli-100-110`; it now sorts the case names.
- T102: `gate-plan`'s `gate` is `NonExact` when any mode is NonExact, else `BitExact` when any mode is BitExact, else
  `None`; the line has one leg per mode with a winner, each carrying its own mode's `outcome` (Phase 5 review), so a record
  mixing BitExact and NonExact modes gates each leg by its own outcome and `gate` only summarizes. `gate-plan` refuses a named record that is missing or any invalid record with
  exit 2, as `check-stale` does. A record is valid when it is an object with `formatVersion` 1, `outcomes[]` (a known mode
  and outcome, a winner exactly when the outcome is not None), `provisional` null or an object with a boolean `flag`, and
  a `fingerprint` of the report's shape (`CommittedDecisionRecord`).
- T102 (Phase 5 review): the gate plan gave a record one gate, so a conditional record with BitExact Jolt in two modes and
  NonExact Bepu in `aot` would have run the NonExact gate on the Jolt legs too, accepting divergence a BitExact mode must
  fail on. Each leg now carries its own mode's `outcome` and the agreement job branches on `matrix.leg.outcome`
  (contracts/ci-jobs.md, T178's `test_each_leg_is_gated_by_its_own_outcome`); `gate` is kept as the summary the plan job
  prints and the None or NoRecord check reads. `GatePlanTests` gained the `partial-bitexact` (two won modes beside None)
  and `mixed-mode` (NonExact beside None) rows and `EachModeIsGatedByItsOwnOutcome`.
- T101 (Phase 5 review): the NonExact branch accepted Bepu when every divergence result it had was `WithinBounds`, so a
  required build with no result, or with results for fewer streams than it compared, passed as "within bounds on every
  stream and required build". The branch now also requires, on each required build of the mode, a result for every stream
  the build compared (`streams.named` plus `streams.generated` in Bepu's status), and states that coverage as a step
  before `bepu wins with NonExact`; a gap ends the mode None with a step naming the build. The fixtures `nonexact-bepu`,
  `mixed-mode` and `none-bepu-licenseblocked` held two results per build beside a status counting 14 named and 50
  generated streams, so Bepu's stream counts there are now 1 and 1, matching their results; the first two expected
  records gained only the coverage step, and `none-bepu-licenseblocked`'s is unchanged. The check runs after the
  beyond-bounds scan, so the steps of the beyond-bound fixtures are unchanged. T113 is told to write one result per
  stream compared.
- T096/T098/T100 (Phase 5 review): `DecisionRuleTests`' reference rule read the band from `selection.json`, which would
  pass a `decide` that ignored the report's `tieBand`; it now reads each report's `tieBand`, and
  `TheBandIsTheReportsTieBand` decides band boundary copies with 0.05 and 0.2, while
  `SelectionRunTieBandTests.TheReportsTieBandIsTheSelectionConfigurations` shows the run writes `selection.json`'s
  `decision.tieBand` (a copy with 0.125 and 0.05 included). `StalenessTests` gained a six-input change in an order unlike
  the fingerprint's and an in-process `StalenessCheck.Compare` case covering every kind of input, and its repository copy
  moved to `Support/RepositoryCopies.cs` for both classes. The refusal of a report the rule cannot decide is tested at the
  command (`AReportTheRuleCannotDecideExitsOneAndWritesNothing`) and at the rule
  (`AReportTheRuleCannotDecideGivesItsProblemsAndNoRecord`), and a lone qualifier without numbers by
  `ALoneQualifierWinsWithoutItsNumbers`. The command-level copies leave a mode unmeasured (`produced` false with its
  reason and null measurements) instead of dropping a member, so T106's validation rules keep accepting them; the
  rule-level rows that drop the 1-vehicle Chromium Worker cost or the Brotli bytes call `DecisionRule.Decide` directly,
  since a valid report under T106 cannot lack them.
- T101 (Phase 5 review, second round): the rule threw on two reports `validate-report` accepts, because nothing checks
  `browser[]` numbers until T106: a negative cost left the cost-tied set empty and `Min` threw, and a cost near
  `decimal.MaxValue` overflowed (1 + band) × L, so `decide` exited 1 with a stack trace and no `path: problem` line. The
  rule now refuses, as it refuses a missing value, a c or d it reads that is below 0 or outside `System.Decimal`'s range,
  and a lowest value whose threshold is outside it (`candidates[i].browser: has <mode> <measure> <value>, which the
  decision rule cannot compare: <why>`), and states the threshold it computed. A lone qualifier's c is stated in its
  steps, so it is checked too; with no c it still wins without its numbers. T106 now adds "at least 0" rules for every
  `browser[]` cost and byte count (selection-report.md), and the rule's guard stays as defense in depth, since the
  validator sets no upper bound (until Phase 6 review's second round, which bounds every measurement by
  `System.Decimal`'s range: see the T106 bullet at the end of this list). Tests: `DecisionRuleTests.AValueTheRuleCannotCompareGivesItsProblemsAndNoRecord` (seven
  rows at the rule) and `VehiclesDecideCommandTests.AValueTheRuleCannotCompareExitsOneAndWritesNothing` (the overflow at
  the command, the one such report that stays valid under T106).
- T102 (Phase 5 review, second round): `CommittedDecisionRecord` accepted `outcomes` that repeated a mode, left one out or
  reordered them, and a NonExact mode without the provisional flag, so `gate-plan` could gate a mode twice, leave one
  ungated, or print `provisional: false` for a NonExact gate. A record now validates only with one outcome per mode in the
  order `interp-prebuilt`, `interp-relinked`, `aot`, and with `provisional.flag` true exactly when a mode is NonExact (a
  flag of false counts as none); the refusal names the member, as decision-record.md#staleness-check now says. Tests:
  `GatePlanTests.AnInvalidRecordExitsTwo` and two new `StalenessTests.ANamedMissingOrAnInvalidRecordExitsTwo` defects.
- T096/T100 (Phase 5 review, second round): the reference rule in `DecisionRuleTests` refused a report whose Bepu had no
  divergence result in a Diverged mode instead of treating the mode as None, which the contract and the T101 bullet
  promise; it now gives None, and `BepuWithNoDivergenceResultInTheModeIsNone` decides copies of `nonexact-bepu` and
  `mixed-mode` with a mode's results removed. `AUsageErrorOrUnreadableInputExitsTwo` gained an `--out` whose folder does
  not exist and an `--out` that is a directory (exit 2, the contract's `--out` line). Not done: a command-level row for a
  cost-tied candidate without Brotli bytes, since a report T106 accepts cannot hold one (a produced mode has its download,
  an unmeasured one has no cost either); the rule-level rows cover that line. Findings 9 and 12 of this round (the band
  read from the report) were already fixed in the first round (`TheBandIsTheReportsTieBand`,
  `SelectionRunTieBandTests`).
- T096/T098/T100/T100a (Phase 5 review, third round): test-only; the code already did what the contract says, so no
  production, contract or fixture change. `DecisionRuleTests`' reference rule now names the comparison that decided rule
  step 1.4 and requires the record's `tieBreak` to be that name (`lowest cost`, `fewest Brotli bytes` or `order bepu,
  jolt, rapier`), a `nonExactBepu` or `none` branch's `qualified` to be exactly `[]` (it accepted null), and the last
  step to be `<winner> wins`, `bepu wins with NonExact` or `no winner`. Every fixture case's `evidence` now goes through
  `EvidenceAssertions.AssertEvidenceIsTheReports`, the comparison `DecisionRecordEvidenceTests` made, moved to a shared
  helper instead of keeping a weaker copy that compared only `documented` and `made`.
  `FixturesFlagDecidesOverTheFixturePair` is a Theory with the slice-1 self-check's shape (no fixture `browser[]`: the
  lone qualifier wins without its numbers) and a `fixture` Diverged in `aot` beside a NonExact Bepu (None under
  `--fixtures`, NonExact without it). `gate-plan`'s exit 2 on a missing, unparseable or invalid record is asserted in
  `StalenessTests.ANamedMissingOrAnInvalidRecordExitsTwo`, which runs both commands on each record, at the default path
  and named, rather than in a new `GatePlanTests` theory, so the default-path case CI relies on is covered too; and
  `CommittedDecisionRecordTests` covers each validity rule at `CommittedDecisionRecord.Parse`, the reader both commands
  share, rather than one repository copy per rule. Finding 13 of this round (a Diverged Bepu with no divergence result
  in a mode) was already fixed in the second round (`BepuWithNoDivergenceResultInTheModeIsNone`); that test and
  `BepuWithoutAResultOnEveryStreamAndRequiredBuildIsNone` now also compare stdout with the reference rule's lines.
- T101 (Phase 5 review, fourth round): the `evidence-made` fixture gave a NotTested Rapier a parallel-phase run that was
  made (`threads` [1, 4], `sameHashes` false), which contracts/selection-report.md's phase 10 and research R27 rule out:
  Rapier's run is never made. T101's Given said every run in the case was made, so it contradicted the report contract.
  Now Bepu's and Jolt's runs are made, Bepu's with `sameHashes` true and Jolt's false so both values are still copied, and
  Rapier's is not made with the reason `rapier is NotTested in every mode: its fit check failed criterion (f)`;
  `evidence-made.expected.json` is rewritten by `vehicles decide`. `DecisionRecordEvidenceTests` checks that Given
  (Rapier NotTested in every mode and not made, the two made runs' `sameHashes` differing), and its changed copy extends
  Rapier's reason as well as negating the made runs' `sameHashes`, so Rapier's entry is shown to be copied. The T101 bullet
  above says T106 and T113 must keep the 28 fixture reports valid; those tasks now say so, and the Phase 6 and Phase 7
  checkpoints add Phase 5's decision filters, so the checkpoints run that guard.
- T102 (Phase 5 review, fourth round): `check-stale` already exited 2 when `InputFingerprint.Compute` refused a repository
  input (a configuration that does not validate, a refused pin file, a stream shorter than its trailer, a file that cannot
  be read), but neither contract said so and no test covered it. Exit 2, like a record that cannot be read, is kept: the
  repository's fingerprint is unknown, so the check can say neither current nor stale, and the plan job fails instead of
  passing. decision-record.md#staleness-check and the `check-stale` row of vehicles-cli.md now name it (a `vehicles
  decision check-stale: ` line naming the input, nothing on stdout), and
  `StalenessTests.ARepositoryInputTheFingerprintCannotReadExitsTwo` runs it end to end, with `gate-plan`, which never
  recomputes, still giving the record's plan. The `decide` row of vehicles-cli.md now also lists the T101 exits: 1 for a
  report the rule cannot decide, 2 for an `--out` that cannot be written. The finding that `CommittedDecisionRecord`
  accepted repeated or out-of-order modes and a NonExact mode without the flag had already been fixed in the second round.
- T101 (Phase 5 review, fifth round): with `--fixtures`, rule step 1.4's order is the fixture pair's, so an exact tie of
  the pair gives `tieBreak` `order fixture, fixture-perturbed`, a value neither decision-record.md's `reasoning[]` row
  (which listed only `order bepu, jolt, rapier`) nor its `--fixtures` paragraph named. The code already wrote it, and it is
  the defensible reading (`tieBreak` names the comparison, here the order of the candidates decided over), so the docs
  changed, not the code: the `reasoning[]` row says `order` followed by the decided-over candidates in their order, the
  `--fixtures` paragraph adds `reasoning[].tieBreak` to what the pair replaces, and the T101 bullet above lists the value.
  `VehiclesDecideCommandTests.FixturesFlagBreaksAnExactTieInThePairsOrder` pins it.
- T096 (Phase 5 review, fifth round): test-only. `AssertDecidingNumbers` checked only `meanMicros` and `brotliBytes`, and in
  every fixture report each quantity's largest divergence `max` was the mode's last result, with orientation's and linear
  velocity's on position's result, so a `decide` that took the last result, or position's result for all three, passed.
  It now requires exactly the contract's entries in order (a candidate with only divergence results in a mode included)
  and recomputes each of `position`, `orientation` and `linearVelocity` as that quantity's largest `max`, and
  `EachDivergenceMaximumIsTheLargestOfItsQuantity` decides a copy of `nonexact-bepu` that spreads the maxima over Bepu's
  `interp-prebuilt` results and leaves its `aot` browser build unmeasured. The copy's spread maxima sit on the
  `chromium-worker` build, the one its status already counts as Diverged, and stay within `selection.json`'s bounds
  (0.05 m, 1°), so every verdict stays `WithinBounds`. No committed fixture changed, so the 28 records stay byte for byte
  what `vehicles decide` writes.
- T100a (Phase 5 review, fifth round): the `winner-server-reset` changed copy turns each winner's `US1.10` to `Fail` and
  keeps it Qualified, which FR-037 rules out (a failed check makes the candidate Failed), and it was decided through
  `vehicles decide` only because `validate-report` does not cross-check `checks[]` against statuses. That report is the
  only way to show `serverResetEquivalent` is copied rather than always true, so it stays, documented as deliberately
  inconsistent, and is decided in process by `DecisionRule.Decide` and written by `DecisionRecordWriter.Write`, which the
  row first shows give the committed report the command's bytes. No validator rule was added: mapping each failed check
  to its FR-037 reason (a check that fails on a step fault gives `StepFaulted`, not the check's own reason) is a rule of
  its own, beyond this finding, and the decision only reads statuses, which the validator holds to all their reasons and
  to their build and reset results (T094, Phase 10 review; until then it held a status to its first reason only).
  contracts/decision-record.md#fixture-reports and T100a say so. The finding that `GatePlanTests` lacked the
  `partial-bitexact` and `mixed-mode` rows and any `gate-plan` exit-2 row needed no change: the rows were added in the
  first round, and exit 2 for a missing, unparseable or invalid record is asserted by
  `StalenessTests.ANamedMissingOrAnInvalidRecordExitsTwo` (third round, both commands) and `GatePlanTests.AnInvalidRecordExitsTwo`.
- T103: the task gave the vehicle step test's red as "does not compile", and the only thing that kept it from compiling
  was 015's `ZeroAllocation` and `ZeroAllocationMeasurement`, which no green task links; a project that does not compile
  would also hide T104's run-time red, which lives in the same project. The vehicles test project links those two files
  now (not 015's `ZeroAllocationCollection`: a collection definition belongs to the assembly whose tests name it, so
  `VehicleStepAllocationTests.cs` defines the project's own, under the same name, with parallelization off). With them
  linked, all 12 rows pass when written: the fixture's and Bepu's steps through `SteadyStateSource` allocate 0 bytes in
  every window on `steady-4` and `steady-8` at 20, 30 and 60 Hz, so research R17's 5 B per step did not survive the
  one-body-per-vehicle design, as R17 expected (for Bepu only through 015's one rerun: the first T105 bullet below
  supersedes this "0 bytes in every window"). The core's `WheelModelContactsAndSerializationAllocateNothing` passes too,
  on Phase 2's world-owned buffers. Both stay as guards, and T105 keeps them green while it adds the allocation evidence
  phase. Neither is vacuous: an 8-byte array added to `SteadyStateSource.Step` failed every window of a fixture row, and
  one added to every 5,000th `FakeVehicleEngine.Step` failed a 64-vehicle row with two non-zero windows. In Debug the
  vehicles rows take 8 to 43 s each and the core's 256-vehicle rows about 70 s each.
- T104: contracts/selection-report.md said only that a missing measurement has a reason, so T104's rows settle the problem
  lines, which the contract's "What `validate-report` checks" now lists: `<entry>.server.vehicleCounts: has no benchmark
  at <n> vehicle(s)`, `<entry>.browser: has no <mode> entry`, `<mode entry>.download: is required when produced is
  true` (and `.startup`), `<mode entry>.reason: is required when produced is false`, `<mode entry>.stepCost: has no
  <runtime> cost at <n> vehicle(s)`, `startup.coldStarts: is 9; must be 10`, and `is required` for a missing member.
  Beyond the task's list the rows cover what the contract implies: a null or absent `reason` on an unmeasured mode, a
  candidate with `browser: []`, a produced mode without its download, startup or step costs, and raw and gzip bytes below
  0. The valid report keeps a null `server` for Rapier (NotTested) and for the fixture whose license scan could not run,
  as the 28 decision fixture reports do, and no row makes an absent `browser` a problem, so
  `VehiclesDecideCommandTests`' `no fixture browser` row stays valid unless T106 requires the member; T106's text says
  what follows if it does (it does since Phase 6 review: see the T106 bullets at the end of this list).
- T105: Bepu's step did allocate after warm-up, so the T103 bullet's "0 bytes in every window" held for Bepu only
  through 015's one rerun. Over 10,000 steps after the 300 warm-up steps, `steady-8` at 30 Hz allocated 280 B in three
  steps (326, 622 and 1000), and five of the six rows allocated in one or two steps: Bepu's `BufferPool` grew its own
  managed bookkeeping, a power's `byte*[]` block table doubling when a new 128 KB block was needed and its free-slot
  `int[]` doubling, when a step's solver first held a new combination of solver batch and contact type, each type
  batch taking 32 to 64 KB buffers for its 512-constraint capacity. Research R17 sizes the pool "at world creation for
  the configured maximum vehicles and contacts", so `BepuEngine.Load` now ends with a sizing step: one `Timestep` of
  `maxVehicles` chassis packed in a lattice at 1.5 half-extents per axis, so every neighbour overlaps, in four fixed
  orientations (the identity and 45 degrees about X, Y and Z, no trigonometry), then `Clear`. The pool keeps what that
  step took (32.5 MB rather than 26.5 MB at the committed 64 vehicles), and all six rows then allocate 0 bytes over
  10,000 steps. The history-free rebuild leaves nothing but capacities, so Bepu's 14 committed streams still match and
  the 015 streams still verify. Rejected: reserving fixed bytes per power (the powers Bepu's type batches use follow
  `ConstraintsPerTypeBatch` and Bepu's internals), and a smaller type-batch capacity (it changes the simulation's
  sizes). The sizing bounds a packed world of `maxVehicles`, not every reachable world; a step that needs more still
  grows the pool, which `VehicleStepAllocationTests` would catch (only in the `steady-4` and `steady-8` worlds it
  runs: see the Phase 6 review T105 bullet at the end of this list). The fixture's direction and contact arrays
  (`FixtureModel`) and its ID, velocity and drive arrays (`FixtureEngine`), which `Begin` allocated, are now sized for
  `maxVehicles` at `Load`, as are Bepu's IDs and body handles.
- T105: the allocation evidence is a child process, as the lock test is, so it measures the engine's server build in a
  process the run's own JIT and threads do not touch: a new command, `simcore vehicles allocation` (contracts/vehicles-cli.md),
  counts one window of 1,000 steps of `steady-8` at 30 Hz after 300 warm-up steps with
  `GC.GetAllocatedBytesForCurrentThread`, the lock test's window on the catalog's engine rather than an instrumented
  copy, and `bytesPer1000Steps` is that count scaled to 1,000 steps and rounded up, so a window that allocated is never
  0. The task did not say what a failed evidence run makes; FR-037 has no allocation row, so phase 6 decides no status:
  a step fault, a crash, unreadable output or a timeout makes `allocation` `{bytesPer1000Steps: null, reason}` with an
  `allocation evidence: ...` reason and is never a phase failure, unlike phases 4 and 5, whose failures are `BuildNotRun`
  (contracts/selection-report.md now says so). `vehicles lockcount` and `vehicles allocation` share the loading of
  the steady-state inputs, with each command's name in its messages, so `vehicles lockcount`'s output is unchanged.
- T106: the measurement members are records beside `SelectionReport` (`ServerMeasurement`, `ServerBenchmark`,
  `StepTime`, `BrowserMeasurement`, `DownloadSize`, `StartupTime`, `StepCost`), and `CandidateResult` carries them as
  `Server` (null when the benchmarks did not run) and `Browser`. The writer writes `browser[]` with one entry per mode
  in mode order, as the result holds it, so `validate-report` catches a produced mode without its numbers rather than
  the writer hiding it; a mode the result has no entry for is unmeasured with `the measurement phase gave no result for
  this mode`, and the costs are written with exactly three decimals. Until T170 adds phase 9, `select run` writes
  `server` null and every mode unmeasured with `the measurement phase is not built yet`, or with the run's
  `skipped: <status> decides every mode` reason when the earlier phases decide every mode, as the valid report's fixture
  whose license scan could not run has it. The rules follow T104's lines and keep what T104 settled: `server` is
  required (present, null or an object), `browser` has no rule when absent, so `FixturesFlagDecidesOverTheFixturePair`'s
  `no fixture browser` row is unchanged (superseded by the Phase 6 review bullets below: `browser` is required and a
  null `server` names its reason), and an unmeasured mode's `stepCost` may be empty or null. Beyond the task's
  list, the rules also check what the contract's "every field above present with its type" implies: `label:
  "measurement"`; only the listed vehicle counts and runtimes, each once; the modes once each and in mode order;
  server step times and startup's `totalMs` at least 0; Bepu's `server.vectorPin` present and every other entry's absent
  or null; and an unmeasured mode's `download` and `startup` null and no step cost (contracts/selection-report.md now
  lists them). All 28 committed decision fixture reports already had every member these rules require, so none changed
  and no `<case>.expected.json` was rewritten.
- T106 (Phase 6 review): an entry without `browser` passed validation, so a candidate could leave all three modes
  unmeasured with no reason, which US4 scenario 5 ("validation fails on a candidate or mode that is missing without
  one") and FR-024 rule out, and the contract's "every field above present" did too. `browser` is now required
  (`<entry>.browser: is required`, read like every other required member). The writer always wrote it, so only
  `VehiclesDecideCommandTests`' `no fixture browser` row changed, to `fixture pair unmeasured`: every mode of both
  fixtures `produced` false with a reason, which still makes `fixture` the lone qualifier without its numbers.
  `DecisionRule` keeps its own handling of an absent `browser`, since `DecisionRuleTests` call it without validation.
- T106 (Phase 6 review): a null `server` passed validation beside any status, so a candidate Qualified and measured in
  every browser mode could drop its server benchmarks with no reason anywhere (US4 scenario 5, FR-024: "A mode or
  candidate that could not be measured MUST be named with the reason"). The report has a new member, `serverReason`,
  written right after `server`: a non-blank reason beside a null `server` and null beside a measured one
  (`<entry>.serverReason: is required when server is null`, `<entry>.serverReason: must be null when server is
  measured`, and `is required` when absent, like every member). `CandidateResult.ServerReason` carries it; `SelectionRun`
  gives it `MeasurementsNotBuilt` or the skip, as it gives each `browser[]` mode, and the writer falls back to `the
  measurement phase gave no server result`, as it does for a mode with no browser result. Rejected: accepting a null
  `server` only when no browser mode is produced. It names no reason, and T170's server benchmarks and browser
  measurements are separate runs, so a failed benchmark run beside measured browser modes could not be reported. The 28
  decision fixture reports gained the member (Rapier's null `server` with its browser modes' reason); the decision does
  not read `server`, so every `<case>.expected.json` is unchanged, as `vehicles decide` over each confirmed.
- T106 (Phase 6 review): the rules T106 added beyond T104's rows had no failing row, though contracts/selection-report.md's
  Tests asks for one per rule. `SelectionReportValidatorTests.AMeasurementRuleFails` now holds 22 rows (`server` absent
  or not an object, `label` other than `"measurement"`, a `serverReason` beside a measured `server`, Bepu's
  `server.vectorPin` absent or null and another entry's set, a benchmark twice or at 32 vehicles, `browser` not an
  array, modes out of order, twice, unknown or without `produced`, a produced mode's `stepCost` null, a cost in an
  unknown runtime, at 256 vehicles or twice, and an unmeasured mode with a download, a startup or step costs), and
  `ANegativeMeasurementFails` gained startup's median and p90 and a server benchmark's mean and p99. Every row passed
  on T106's rules except the `serverReason` one, which the bullet above adds.
- T105 (Phase 6 review): tasks.md's T105 text still said T103 passed when written because nothing allocated per step,
  which the first T105 bullet above contradicts, and it named none of what T105 built. It now describes the sizing
  step, the buffers moved from `Begin` to `Load`, `simcore vehicles allocation` and the evidence phase that never
  fails a phase; the T103 bullet says the T105 bullet supersedes it, and research R17's Risks give the outcome.
- T106 (Phase 6 review, second round): the measurement rules bounded values below by 0 only, so a report holding a
  cost of `1e30`, or `1e400`, which is not even a finite double (`JsonElement.GetDouble` gives +Infinity), passed
  `validate-report`, and `vehicles decide` then refused it with the rule's `cannot compare` line; tasks.md T100 said a
  valid report could not hold one. A byte count of 1.5 passed too, though research R25 makes byte counts integers and
  `DownloadSize` holds them as `long`. Every measurement (step costs, download sizes, startup times and server step
  times) is now a number `System.Decimal` holds, `<path>: is <value>; must be at most
  79228162514264337593543950335`, read with `JsonElement.TryGetDecimal` as the rule reads it, and every download size a
  whole number, `<path>: is <value>; must be a whole number`; a value below 0, `-1e30` included, keeps T104's `must be
  at least 0` line. Rejected: keeping the validator lenient and correcting T100's text, since a report no writer can
  produce and no reader can hold would then validate, and the selection report's own types are `decimal` and `long`.
  The rule keeps its guard for a caller that skips validation and for a threshold (1 + band) × L outside the range,
  which a valid report can still hold (`AValueTheRuleCannotCompareExitsOneAndWritesNothing`'s 7.9e28 is below the
  largest value). Tests: seven `AMeasurementRuleFails` rows and one `ANegativeMeasurementFails` row, and
  `VehiclesDecideCommandTests.ACostOutsideSystemDecimalsRangeFailsValidationBeforeTheRule` (the review's copy of
  `cheapest-wins` at 1e30 and 1e400: exit 1 with the validator's line from `validate-report` and `vehicles decide`).
  The 28 decision fixture reports still validate. The same round found the measurement rules of the first Phase 6
  bullets already had their rows, except Bepu's blank `server.vectorPin`, which gained one; the coverage table's US4.1
  row now cites the validator's pin rows (the report's half of "the report says so"), and its US4.5 row the writer's
  tests in `SelectionReportMeasurementTests`, which T106's text now names.
- T103 (Phase 6 review, second round): nothing showed that `VehicleStepAllocationTests`' counted steps ran the
  vehicle-contact path, where Bepu's pool grew before T105's sizing; only `SteadyStateSourceTests` counted begun
  contacts, on the fixture and over the warm-up too. The Theory now counts each window's `vehicleContacts` events
  (a span length, read inside the window, allocating nothing) and asserts at least one over the counted steps of each
  row. Per run, not per window: the review measured correct runs with windows that begin none (Bepu's `steady-8` at
  60 Hz among them), while every row's counted steps begin at least one.
- T105 (Phase 6 review, second round): the T105 bullet's "a step that needs more still grows the pool, which
  `VehicleStepAllocationTests` would catch" overstated the guard: the Theory runs real engines on `steady-4` and
  `steady-8` only, and `VehicleStageAllocationTests` covers 64 and 256 vehicles with `FakeVehicleEngine` only, so
  slice 1 gates no Bepu growth at 16, 64 or 256 vehicles; the slice-2 benchmarks' allocation column reports a number
  without asserting it. The bullet now says so. As evidence, not a gate, `simcore vehicles allocation --steps 10000`
  with the 128-bit pin gave 0 bytes over 10,000 steps after 300 warm-up steps, with 0 rejections, for Bepu and the
  fixture on both `steady-16` and `steady-64`. Rejected: a `steady-16` row per engine and rate
  (six rows of about a minute each in the serialized zero-allocation collection, plus their `SteadyStateSourceTests`
  rows, and still not the 64 vehicles the sizing is for).
- T106 (Phase 6 review, third round): the validator let a `browser[]` entry leave out members the contract's Fields
  list: an unmeasured mode without `download`, `startup` or `stepCost`, and a produced mode without `reason` or with a
  reason, all passed. Now a missing member is `<entry>.<member>: is required` (015's convention for a missing field),
  an unmeasured mode's `download` and `startup` stay null and its `stepCost` empty or null, and a produced mode's
  `reason` is null (`<entry>.reason: must be null when produced is true`). The writer, the test helpers and the 28
  decision fixture reports already write every member, so none changed. Tests: five `AMeasurementRuleFails` rows.
- T106 (Phase 6 review, third round): the Fields row's "`meanMicros` and `p99Micros` with three decimals" was a writer
  rule only, so a report with a cost of 12.34567 validated. It is now a `validate-report` rule too, checked on the value
  as `System.Decimal` reads it (`v == decimal.Round(v, 3)`), not on the JSON text:
  `<path>: is 12.34567; must have at most three decimals`. Rejected: counting digits in the raw text, which would
  refuse `41.2500` and handle the exponent form `7.9e28` that `AValueTheRuleCannotCompareExitsOneAndWritesNothing`
  needs to validate inconsistently; and leaving it a writer rule, since every other format the Fields table states
  (a whole download size, the decimal range) is a validation rule. Tests: two `AMeasurementRuleFails` rows.
- T106 (Phase 6 review, third round): the selection run checked whether the earlier phases decide every mode only
  before the agreement, so a candidate the agreement left with no Qualified mode (`fixture-perturbed`, Diverged in every
  mode) still had `the measurement phase is not built yet` as its `server` and `browser[]` reason, though the contract
  skips the measurement phase "when the earlier phases decide every mode". `SelectionRun` now checks again after the
  agreement, with its results as they are (not as a skipped agreement, whose missing results add no reason), and gives
  `server` null and every mode the reason `skipped: <status> decides every mode`, adding `Measurements` to the skipped
  phases. The windowed runs (phase 8) are not skipped there: a Diverged Bepu's divergence results are the decision
  rule's NonExact input. The check runs only when the agreement ran, so a run that does not select it keeps the
  not-built reason. Tests: `SelectionReportMeasurementTests.TheRunWritesNoServerAndEveryModeUnmeasuredWithItsReason`'s
  new row (the agreement's prepare child crashes: NotBuilt in every mode by the agreement) and
  `SelectionRunInputTests.AnAgreementThatDecidesEveryModeSkipsTheMeasurements` (the shared run's `fixture-perturbed`,
  `skipped: Diverged decides every mode`, beside `fixture`'s not-built reason).
- T105 (Phase 6 review, third round): contracts/selection-report.md's Fields table had no `allocation` row and its
  validation list no `allocation` rule, though the validator checks one and the writer writes a bare null when the
  server-side phases are skipped. The Fields table now has the row (`{bytesPer1000Steps}`, `{bytesPer1000Steps: null,
  reason}` for a failed evidence run, null when phase 6 did not run), the validation list the rule and its lines, and
  the validator five `AMeasurementRuleFails` rows for them. A skipped phase 6 stays a bare null: the checks beside it
  already carry the skip's reason, and the record never reads `allocation`.
- T105 (Phase 6 review, third round): `AllocationCountResult.PerThousandSteps` checked only its multiplication, so a
  count such as 9,223,372,036,854,775 bytes over 1,000 steps passed `SelectionRun`'s guard (`bytes > long.MaxValue /
  1000`) and its rounding addition wrapped to a negative `bytesPer1000Steps`; and `AllocationCount.Count` accepted 0
  steps, giving a result whose `BytesPer1000Steps` (and so its `ToString`) threw. The whole expression is now checked
  (`OverflowException`), `AllocationCountResult.ScalesPerThousandSteps` states the exact bound
  (`bytes × 1000 + steps − 1` at most `long.MaxValue`) and is the guard `SelectionRun` uses, so such a line is `its output
  is not the allocation count's`, and `Count` refuses fewer than 1 step or vehicle, as the command already did. Tests:
  `VehiclesAllocationCommandTests.ACountTooLargeToScaleThrowsInsteadOfWrapping`, `ACountOfNoStepOrNoVehicleIsOutOfRange`,
  and two `SelectionRunAllocationEvidenceTests` rows at the bound.
- T105 (Phase 6 review, third round): contracts/engine-adapter.md described Bepu's `Load` without the sizing step T105
  added; it now says that `Load` ends with one `Timestep` of `maxVehicles` packed chassis, then `Clear` and the
  pair-cache mapping's clear. tasks.md's T105 text and research.md R17's Risks already said so (the second round).
- T107, T108: US5 scenario 5's "every error is exactly 0" does not hold with research R23's orientation formula as
  written. For a float quaternion whose |q|² in double is not 1, 2·acos(min(1, |q·q|)) of the quaternion with itself is
  not 0: a 90° yaw in float, (0, 0.70710677, 0, 0.70710677), gives 0.03°, and dividing the dot product by both norms still
  leaves 1.7e-6°. Real engines write such quaternions, so `IdenticalRecordsGiveExactlyZero` (the fixture's `pile-up`,
  Bepu's `turning-circle` and a synthetic set with |q|² below and above 1), `QAndMinusQAreTheSameOrientation` and the
  identical vehicles of `AKnownOffsetIsReportedWithinItsTolerance` hold `DivergenceMeasurement` to an orientation error
  of exactly 0 for equal and sign-flipped quaternions. T111 computes the angle of conj(q₁) ⊗ q₂ as 2·atan2(|v|, |w|),
  with v's components grouped so each pair cancels (x = (w₁x₂ − w₂x₁) − (y₁z₂ − z₁y₂), likewise y and z;
  w = w₁w₂ + (x₁x₂ + y₁y₂ + z₁z₂)): it equals R23's formula for unit quaternions, is unchanged by either quaternion's
  scale, and gives v = 0 exactly for q₂ = ±q₁. Summed left to right, as the general Hamilton product is, v leaves about
  1e-15° for a general quaternion. Every nonzero orientation the tests measure is held within 1e-3°, which R23's form
  meets too. Rejected: a bitwise equal-or-negated check before R23's formula, which is exact for those two cases but
  leaves a non-unit pair a few ulps apart about 0.03° apart, 3% of the 1° bound. The tests settle the rest of the API
  T111's task text now lists (`WindowSteps`, `Errors`, `Summarize`, `Measure`, `DivergenceSample`, `DivergenceResult`,
  `DivergenceStatistic` with null step and vehicle when its maximum is 0, `DivergenceVerdict`, nearest-rank p99, bounds
  inclusive); scenario 4's rows give `Summarize` the samples, since float32 states cannot hold an error of exactly
  0.05 m or 1°. The committed `known-offset` pair is three vehicles at 30 Hz, steps 1 to 45, vehicle 2 offset by
  (0.02, 0.01, 0.02) m and to an orientation 0.5° from the server's within 2e-8° in R23's, the normalised and the atan2
  form, at steps 16 to 30 (`DivergenceFixtures`). During the red check a scratch implementation of this form and of
  `WindowCheck`, with the pair `DivergenceFixtures.Write` writes, passed all 29 rows of `DivergenceMeasurementTests`,
  `DivergenceFixtureTests`, `TheWindowCoversEveryCommittedProfile` and
  `AProfileOneStepOverTheWindowFailsNamingProfileRateAndSpans`; it was deleted and nothing of it is committed.
- T109: contracts/vehicles-cli.md gave `vehicles divergence` one line, so `VehiclesDivergenceCommandTests` settles the
  rest, which the contract's row now states: it reads the manifest's `modes` and each `streams[]` entry's `name` and
  `windowSteps`, and the `.windows` files, never a stream or a `.records` file (so the `known-offset` pair can stand in
  for `flat-accel-30hz`'s windows while its `.mmrs` is the real stream); `--require` is read against the manifest modes'
  required builds as `agreement compare` reads it; every file is checked before any is measured, and a missing
  `.windows` file of the server or of a required build exits 2 with nothing on stdout, no `report/divergence.json` and a
  `vehicles divergence: ` line naming its work-relative path; `report/divergence.json` is `{ "divergence": [ … ] }`, each
  entry the report's `divergence[]` entry with its members in the contract's order, in mode, then required build, then
  manifest stream order. The test runs the command in a fresh process from the repository root, so its default
  `--selection-config` resolves. The work directory's windows are written by `InProcessAgreementRunner.RunBuild`, whose
  windowed runs are `StreamRunner.RunWindow`, as T109 asks.
- T110: contracts/vehicles-cli.md gave `vehicles selection-config check` no output and an unqualified exit 2, so
  `WindowCheckTests.SelectionConfigCheckExitCodes` settles them, which the contract's row now states: an invalid
  configuration prints its `<path>: <message>` lines on stdout and the window check does not run (it has no window); a
  valid one prints the window check's failure lines, or nothing when covered (quickstart.md's "no output and exit 0");
  exit 2, with nothing on stdout and a `vehicles selection-config check: ` line naming the file, for a configuration file
  that does not exist, a `--profiles` folder that does not exist or holds no `*.json` (a check over no profile shows
  nothing, so it never passes), and a profile that is not JSON or lacks a member the check reads. contracts/selection-config.md
  now names `WindowCheck`'s result (`Pairs` in ordinal file-name order at 20, 30 and 60 Hz, `Failures` in pair order,
  `Covered`) and reads profile numbers as `System.Decimal`, so Poor's 350 / 1000 × 20 is exactly 7.
- T111: `DivergenceMeasurement` settles what T107 and T108 left open. A statistic's maximum names the first sample holding
  it in sample order (step, then vehicle ID), which `BoundsGiveWithinOrBeyond`'s ties allow; the bounds are compared as
  the doubles nearest their decimals (parsed from the invariant text, so 0.05 is the double 0.05), inclusive; and
  `Errors` pairs each build record with the server record of its step and refuses (`ArgumentException`) a repeated server
  step, a build step the server lacks or another vehicle ID set. The `.windows` reader and the `divergence[]` entry's JSON
  are shared pieces in the server library, `DivergenceWindows` (as `agreement compare` reads them, a window holds at
  least one record; a build's windows must restart at the server's steps with its record counts) and
  `DivergenceResultJson` (`report/divergence.json`, which T113's phase reads back), because the selection library cannot
  reference the CLI. contracts/vehicles-cli.md's `vehicles divergence` row now states its stdout (one line per result,
  then the total), `--summary`'s section, and the other cannot-run cases (a `.windows` file that is not whole windows,
  restarts elsewhere or holds states that cannot be paired, a missing or invalid selection configuration, a manifest that
  is missing or not version 2, an unknown `--require` build), each exit 2 with nothing on stdout and one line on stderr.
  It checks no engine identity (the windows were compared by `agreement compare`), so `VehiclesDivergenceCommandTests`'
  remark that it does was corrected. The committed pair was written by running `DivergenceFixtures.Write` from the built
  test assembly, and `CommittedPairsReproduce` holds it to that writer.
- T112: `WindowCheck.Run` reports a check it cannot run as `InvalidDataException`, its message naming the folder or file,
  which `vehicles selection-config check` prints as its exit-2 line. A profile's `name` must be a string and its three
  numbers JSON numbers, else it lacks that member. The command reads the configuration itself through `BoundedRead`
  before `SelectionConfigValidator.Check`, so a file that cannot be read or holds more than 1 MiB is exit 2 (a file it
  cannot check) rather than `SelectionConfigValidator.Load`'s root-path error line and exit 1; the contract row says so.
- T113: The windowed runs are the `.windows` files each required build's `IAgreementRunner` run writes in phase 7
  beside its `.records` (the runner's contract writes both), so phase 8 starts no second runner; it runs
  `simcore vehicles divergence` once per mode, `--require` the mode's builds whose agreement result is `Match` or
  `Diverged`, in a child process with the candidate's environment and a 15-minute timeout, and reads
  `report/divergence.json` back. One child per mode, not one per candidate, so a build whose windows cannot be measured
  (its `<stream>.windows.error.txt` in place of the windows makes `vehicles divergence` exit 2) costs only its own mode's
  results; a mode with no result is None under the decision rule, never NonExact, and the phase decides no status, since
  FR-037 has no divergence row. The phase runs for the candidates and the fixture pair, not for the status inputs, whose
  `fixtureInputs[]` entries hold only statuses. `validate-report` requires `divergence[]` and checks each result's
  members and types, a build required in its mode, `p99` at most `max`, `step` and `vehicle` null exactly when `max` is
  0, no repeated mode, build and stream, and no build with results on more streams than its status compared. It does not
  require one result per compared stream: a run whose divergence child failed must still give a valid report, and the
  decision rule's coverage check is what turns fewer results into None. `max` and `p99` must be finite but need not fit
  `System.Decimal`, so a blown-up build's large error still validates; `DecisionRule`'s divergence maxima are therefore
  compared as `double`, the type the measurement wrote, rather than skipping a value `decimal` cannot hold. The 28
  committed decision fixture reports already satisfy these rules, so neither they nor their `<case>.expected.json`
  changed.
- T111 (Phase 7 review): `vehicles divergence` could report `WithinBounds` and exit 0 over an empty pair (both
  `.windows` files 0 bytes: no sample, so maxima of 0) or a pair cut short at a window boundary, which `agreement
  compare` refuses or misses, and the NonExact branch would count such a result as covering its stream. So
  `DivergenceMeasurement.Summarize` now refuses no sample (a measurement over nothing shows nothing, the rule
  `WindowCheck` follows for a check over no profile); `DivergenceWindows.Read` refuses a file with no window (as
  `agreement compare` refuses the server's) and a window record that is not the step after the one before; and the
  command holds the server's windows to the manifest's stream through `DivergenceWindows.TilingProblem` (contiguous
  windows of `windowSteps` records, the last at most that, `steps` records in all: research R23's "the windows tile the
  stream"), which needs only the manifest, so the command still reads no stream; a build's windows are then held to the
  server's by the existing heads check. `agreement compare` is not changed: it refuses the empty server file already,
  and a build's windows past a truncated server file make that build reset-diverged ("a window the server does not
  have"), so it is left as it is. The command also removes any
  earlier `report/divergence.json` before anything else, and the report it wrote when `--summary` cannot be appended,
  so that its contract's "exit 2 leaves no `report/divergence.json`" holds on every path (before, a failed summary left
  the new report and a missing file left an earlier one); the selection run's own delete before each child stays.
  `VehiclesDivergenceCommandTests`' work directory gives the manifest's `flat-accel-30hz` entry the `known-offset`
  pair's 45 steps, since the pair stands in for that stream's windows.
- T113 (Phase 7 review): T113's task text now states what plan.md's T113 bullet records (phase 8 starts no runner, one
  `vehicles divergence` child per mode, a failed mode without results, `divergence[]` holding at most one result per
  compared stream) and the `double` comparison of the decision record's divergence maxima, which
  contracts/decision-record.md now states too; `DecisionRuleTests.ADivergenceMaximumBeyondDecimalsRangeIsStillTheLargest`
  holds `DecisionRule` to it with a 1e30 maximum, which a `decimal` comparison skips.
- T111 (Phase 7 second review): An invalid `--selection-config` makes `vehicles divergence` print one
  `vehicles divergence: <file>: <path>: <message>` line per validation error, where the contract row and the T111
  bullet above said one line. The code is kept and the contract row now says so. `vehicles checks` prints an invalid
  configuration the same way, and one line per invalid field is FR-036's own form. Printing only the first error would
  hide the rest.
- T111 (Phase 7 second review): A problem in the server's own windows was reported under a build's file. The
  measurement's `ArgumentException` on `serverRecords` was caught while that build was measured, so the line named
  `node-interp/<stream>.windows` and carried .NET's " (Parameter 'serverRecords')". The command now measures the
  server's records against themselves while it checks the server's files, before it reads any build's file. A state that
  does not decode or is not its record's step, records with no vehicle, or a value that is not finite each exit 2 naming
  `server/<stream>.windows`. These would otherwise fail every build's measurement. `DivergenceMeasurement` keeps its
  `ArgumentException`s and the command prints the reason without the parameter suffix. It removes the suffix exactly as
  the runtime writes it, taking it from an exception with an empty message and the same parameter. Each build is
  measured as its file is checked, and nothing is written until every build is measured, so exit 2 still writes nothing.
- T112 (Phase 7 second review): `SelectionConfigCheckExitCodes` pins the 1 MiB bound from both sides with the committed
  configuration padded by spaces: exactly 1 MiB exits 0 and one byte more exits 2. The contract's "cannot be read" case
  has no row. The tests run as root, so file permissions cannot stop a read, and a directory path lands in "does not
  exist".
- T113 (Phase 7 second review): Phase 8's branches for status inputs, for a skipped agreement and for an unreadable
  `report/divergence.json` now have tests. The unreadable file is tested in a small run whose test launcher gives the
  candidate's `agreement prepare` child one stream (`--streams`, `--seeds none`), so the run costs seconds rather than
  another full agreement. The phase itself is unchanged.
- T113 (Phase 7 third review): Phase 8's read-back of a `vehicles divergence` child that exits 1 (beyond a bound) now
  has a test, `SelectionRunDivergenceTests.ABeyondBoundsDivergenceChildKeepsItsResults`. It uses the one-stream run
  rather than making a mode of the shared 64-stream run beyond bounds, so the shared run's tests keep the committed
  bounds and the new case costs seconds. Its test launcher appends `--selection-config` with a 1e-12 m position bound to
  the `interp-relinked` child only, so the same windows are `WithinBounds` in the other modes. The phase is unchanged.
- T114 (Phase 8 red check): each `fail-<x>.json` fit-check fixture fails exactly criterion x and passes the other five,
  so `fail-c.json`'s (a) and (e) pass, unlike research R12's expected real verdicts (not evaluated after (c) fails).
  That is US6 scenario 2's Given ("one criterion fails"), and the orchestration takes the input's verdicts as given.
  `FitCheck.Evaluate`'s own rule, (a) and (e) not evaluated when (c) fails, is tested by T116.
- T117 (Phase 8 red check): Rapier's adapter checks the shim's ABI version and identity before its first load payload
  crosses, not in `Create`, so a mismatch is `LoadRefused` with no payload sent. It compares against
  `RapierSettings.NativeIdentity`, a constant held equal to `rapier.json`'s `nativeIdentity`, for the reason the
  settings are constants: the browser host has no pin file. The engine-adapter contract states this.
- T118: `RapierNative`'s `[LibraryImport]` methods take each buffer as a byte pointer from a `fixed` span with an `int32`
  length or capacity, which the contract's "takes byte buffers" left open; contracts/engine-adapter.md#native-abi now
  says so. `RapierJsCalls` hands the load, begin and step input to its `[JSMarshalAs<JSType.MemoryView>] Span<byte>`
  imports as a `MemoryMarshal.CreateSpan` view of the read-only span, since the generator marshals a MemoryView from
  `Span<byte>`; the glue only reads it.
- T118: besides the shim's negative codes, `RapierEngine` gives its own details: `LoadRefused` 1 (ABI version not 1) and
  2 (identity not `RapierSettings.NativeIdentity`), `Faulted` 3 (a step before a load), 4 (more bodies than the load's
  `maxVehicles`, or an output span of another length) and 5 (a reply whose length, count or IDs differ from the step's).
  Its step buffers are sized at each load from `maxVehicles`, so a step allocates nothing. `rapier.json`'s
  `nativeIdentity` is `rapier 0.36.1 enhanced-determinism=1 simd=off f32 libm=0.2.16`, and its identity inputs are the
  crate's manifest, lock file and toolchain file and the adapter's project. The lock file was generated with Rust
  1.97.0 (61 packages); nothing is built.
- T119 (replaced by the Phase 8 review): `FitCheckOrchestrationTests` left a null `SelectionRunOptions.FitCheckInput`
  to T119. With no input, or with phase 1 left out of the run's phases, phase 1 does not run: Rapier's `fitCheck` is
  each criterion `fail`, `notEvaluated` true, with why (`FitCheckResult.NotRun`, `SelectionRun.FitCheckNoInput` or
  `SelectionRun.FitCheckNotRun`). Each of those criteria is a `FitCheckFailed` reason, so Rapier is NotTested in every
  mode with criterion c the status's, as a failed fit check makes it. T119 first had them add no reason and sent Rapier
  on to phase 2, but that let a Rapier with no passing fit check be scheduled and, with its builds present, become
  Qualified and win, against FR-030 ("a full candidate only if all six pass. Otherwise it is NotTested"), T119's task
  text and the contract's own sentence; and until T175's `vehicles fitcheck` writes the input, `vehicles select run`
  names none, so every real run took that path. With no criterion (c) scan to stand in for phase 3, Rapier's `license`
  is phase 3's scan of its build outputs (the report needs a license result or a scan's `BuildNotRun` beside a null
  target), and nothing else runs for it: its plan is the run's phases 1 and 3 with empty lists. An input that cannot be
  read or is not the contract's shape stops the run before its first phase (exit 2), as the other inputs the run cannot
  read do. The selection-report contract states both.
- T119: the input's license targets are read back with a new `LicenseResult.FromJson`, the inverse of `ToJson`, so the
  report's `license` equals the input's member for member. A Rapier whose fit check failed has every later phase in its
  `SkippedPhases`, its checks `NotRun` and its measurements unmeasured with `skipped: NotTested decides every mode`, and
  no build outcome, so its reasons are exactly the failed criteria and criterion (c)'s blocked components.
- T119: the Selection project has no compiler, so criterion (d)'s second half reads the adapter's committed project (the
  core and the analyzer only, no package or assembly) and its `RapierEngine` and `RapierEngineFactory` declarations
  rather than compiling them; the build and `RapierIsolationTests.TheRapierAdapterCompilesAgainstIVehicleEngine` compile
  them. Criterion (b) reads the manifest as the TOML subset a dependency entry uses, fails any `simd`-prefixed feature,
  not only `simd8`, since the pin file's identity says `simd=off`, and takes a build command to be a `cargo` line of a
  `.sh` script in `native/` that resolves the crate graph, `--frozen` counting as locked (both readings amended by the
  Phase 8 review below). Criteria (a) and (e) with (c) passing and no evidence collected are a fail, not evaluated,
  never a pass.
- T119 (Phase 8 review): `validate-report` now holds FR-030's gate as well, so `vehicles decide`, which validates
  first, never reads a Rapier that passed no fit check as a candidate: with a criterion failed, every mode's first
  reason must be `FitCheckFailed` naming the first failed criterion in the order, and no `FitCheckFailed` reason may
  name a criterion that passed. It does not require every failed criterion to be listed, though the run lists them
  all: the committed `nottested-license-blocked` decision fixture and the validator's base report list only criterion
  c beside the not-evaluated (a) and (e), and the gate needs only the first.
- T115 (Phase 8 review): `SelectionRunResult.Plan` is derived from the run's phases by the rules they follow, and
  `RunCandidate` never reads it, so a plan-only comparison holds by construction. US6 scenario 3's scenario and
  agreement halves are also checked against the children and agreement runner calls the run makes, but slice 1 has no
  measurement phase, so its measurement half has nothing to run: it moves to spec.md's planned section (T137) as the
  measurement half of US6 scenario 3, with a slice-2 test task, T168a
  (`SelectionRunMeasurementTests.RapierIsMeasuredLikeBepuAndJolt`), that T170 makes pass. Making the run iterate the
  plan would not make the slice-1 claim true either, since no measurement runs yet.
- T116, T119 (Phase 8 review): criterion (d)'s adapter half and the fit-check input's refusals had no failing test.
  `RapierIsolationTests.IsolationCriterionFailsWhenTheAdapterLeavesTheInterface` changes a copy's adapter one way per
  row, and `FitCheckOrchestrationTests.AMalformedFitCheckInputIsRefusedWithItsProblem` and
  `AMalformedFitCheckInputStopsTheRunBeforeItsFirstPhase` give each shape rule its exact message, through
  `FitCheckFile.Read` and once end to end through `SelectionRun`; there is no CLI row because `vehicles select run`
  takes no fit-check input until T175. The contract now also lists a member outside the input's shape among the
  refusals, which `FitCheckFile.Read` already refused.
- T119 (Phase 8 review): a Rapier its fit check decides (failed, or not run) has an empty `builds[]`, though the
  contract's row said one entry per target with `BuildNotRun` for a build that did not run, and the committed decision
  fixtures gave it five such entries. Phase 1 decides every mode before phase 2, and `StatusTable` turns every
  `BuildNotRun` entry into a reason, so writing them would add reasons beside the exact `FitCheckFailed` (and
  `LicenseNotAllowed`) ones the contract and US6 scenario 2 require; synthesizing them only in the writer would make
  the report disagree with its own statuses. The contract's row now says `builds[]` holds phase 2's outcomes and is
  empty when phase 2 did not run for the entry, the decision fixtures and the validator's base report drop Rapier's
  entries (`vehicles decide` never reads them, so no record changes), and `validate-report` holds it: a `builds[]`
  entry beside a failed criterion is a problem.
- T116, T119 (Phase 8 review): criterion (b) read only a header that starts with the literal `[patch`, and only a
  line that starts with `cargo <lowercase subcommand>`, so a spaced, quoted or escaped `[patch]` header, a root-level
  dotted `patch.…` key, `[replace]`, an override in the crate's `.cargo/config.toml`, and a cargo command after
  `cd … &&`, in a subshell, after a global option, a quoted assignment, `time` or `env`, or run as `"$CARGO"` all
  passed. It now reads headers and keys as TOML dotted keys (bare, quoted or escaped parts) and fails a `patch` or
  `replace` table or root key; reads the crate folder's own `.cargo/config.toml` and `.cargo/config` (which Cargo honours
  when it runs there) for those and for `paths` and a source's `replace-with`; fails a header it cannot read; and
  requires a lock checksum for every crate but the crate itself, since a path crate (what a path override leaves in the
  lock) has neither source nor checksum. Build scripts are read as shell: comments dropped, continued lines joined, any
  word naming cargo (by basename, or `$CARGO`) is a command up to the next separator, its subcommand found past the
  global options, and it fails closed: every cargo command but one that only prints cargo's version or help counts and
  needs `--locked` or `--frozen`, an alias or a missing subcommand included, and a `--config` that patches a crate
  fails. A Cargo config outside the crate folder (the repository's or `CARGO_HOME`'s) is out of reach of a static
  check of the crate; the lock rule catches the path crate any of them would leave. No Rapier build script exists yet,
  so the rule binds the one slice 2 adds.
- T117, T118 (Phase 8 review): `RapierEngine`'s own refusal details had no test, and two `NegativeReturns` rows get
  their −2 from the fake's `Begin` check, as the task asks. Those rows stay; Theory
  `RapierEngineTests.AdapterRefusalsHaveTheirOwnDetails` drives the adapter's own checks (`NotLoadedDetail` 3 before
  any successful load, `BodiesDetail` 4 with no `veh_step` call, `ReplyDetail` 5 for a reply of another count, length
  or IDs, each leaving `bodiesOut` unwritten), and `IdentityMismatchIsLoadRefused` asserts the detail (1 or 2) and
  that a shim that passed is not asked again.
- T116, T119 (Phase 8 review): with no cargo command in a build script, as for the manifest-only crate of slice 1,
  criterion (b) still passes on the rest of its rule rather than failing or being not evaluated: research R12 expects
  (b) to pass for that crate, and the lock rule binds the build script slice 2 adds. Its evidence now ends
  `ManifestCriterion.NoBuildCommand` instead of counting "0 cargo commands, each --locked", which read as if
  something had been checked. The criteria table of contracts/selection-report.md#fit-check now states the readings
  the T119 bullet above records: (b)'s build commands and `--frozen`, (d)'s adapter half read from the committed
  project and declarations, and `notEvaluated` also for (a) or (e) with no evidence and for a fit check that did not
  run. The `license` row, license-scan.md and the data model now say that Rapier's `license` is criterion (c)'s scan
  only when phase 1 ran, and phase 3's otherwise.
- T118 (Phase 8 review): `RapierEngine`'s own result details (`LoadRefused` 1 and 2, `Faulted` 3, 4 and 5) were named
  only by the T118 bullet above; contracts/engine-adapter.md#native-abi now states how the adapter maps the shim's
  returns and its own positive details, which never collide with the shim's negative codes, and the tests that hold
  them.
- T119 (Phase 8 review): criterion (f)'s evidence ends `; the shim is not written` (`LineCountCriterion.ShimNotWritten`)
  when no counted Rust file holds a non-blank line, as research R12's expected verdicts state: a count without the shim
  says little about the fit. The six passing fit-check fixtures carry the note; `fail-f.json` describes an adapter with
  Rust lines and does not.
- T119 (Phase 8 review): criterion (d)'s shared set now includes the selection's own agreement runner
  (`src/MmoEngine.SimCore.Vehicles.Selection/Orchestration/AgreementRunner.cs`), which FR-030's "runners" covers. The
  server project's project file keeps its Rapier reference, which T006 asks for and which the hosts that build every
  adapter's factory need once Rapier is built (contracts/engine-adapter.md, Binding choice); it, `EngineCatalog` and
  the rest of the selection project, whose fit check reads Rapier's adapter and crate, are hosts that name every engine
  and are not shared files. The (d) row of contracts/selection-report.md#fit-check now says so.
- T119 (Phase 8 review): `FitCheckFile.Read` let an empty path, or one the file system rejects (a NUL in it), escape as
  an `ArgumentException`, so the run ended with an unhandled exception instead of exit 2. Every path that cannot be
  opened is now the input's refusal, and the refusal writes each control character of the path and problem as `\uXXXX`
  so it stays the contract's one stderr line. A null path is still an `ArgumentNullException`, a caller's error, since
  `SelectionRun` passes the input only when it is set.
- T119 (Phase 8 review): criterion (b) read only double-quoted strings, so a SIMD feature written as a TOML literal
  string (`'simd-stable'`) or with an escape (`"simd8"`) passed it, a valid `version = '=0.36.1'` failed it, and a
  literal string holding a `"` threw off the comment and bracket tracking so that a later `[patch]` header was swallowed.
  `ManifestCriterion` now reads strings of both styles everywhere (values, arrays, inline tables member by member,
  comments, brackets), escapes decoded, and fails (b) on what it cannot read: a multi-line string (a line reader cannot
  follow one), an unterminated string or an escape TOML lacks, or a `rapier3d` entry or feature list that is not the
  shape Cargo reads. The same rule had two more ways around it, which (b) now closes: a SIMD feature of `rapier3d`
  turned on through the manifest's own `[features]` table, and a second `rapier3d` entry under a target, dev, build or
  workspace dependency table, whose features Cargo unifies with the checked one.
- T119 (Phase 8 review): a fit-check input's criterion (c) verdict was taken as given beside its own `license` scans, so
  (c) `pass` with a Blocked target scheduled Rapier for every phase and then found it LicenseBlocked, and (c) `fail` with
  both targets Pass left it NotTested with no amendment candidate. `license` is (c)'s scan (license-scan.md) and
  `FitCheck.Evaluate` passes (c) exactly when no target is Blocked, so `FitCheckFile.Read` now refuses an input whose
  (c) disagrees with its scans (exit 2, the message naming both targets' verdicts). The report validator gets no
  matching rule: phase 1 writes Rapier's `fitCheck` and `license` from one input that already holds it.
- T119 (Phase 8 review): criterion (d)'s adapter half matched `class RapierEngine : … IVehicleEngine` anywhere in the
  adapter's text, so a comment or string spelling it, an entry naming the interface only as a type argument, a second
  `RapierEngine` in another namespace, or an adapter interface named `IVehicleEngine` (which the bare name would then
  bind to) satisfied it. `IsolationCriterion` now reads the declarations in code alone (comments and string and
  character literals of every C# form blanked, interpolation holes kept), requires each type declared exactly once as
  a class whose base list holds the interface as an entry of its own, and fails on any adapter type or `using` alias
  named `IVehicleEngine` or `IVehicleEngineFactory`. It does not require a `using MmoEngine.SimCore.Vehicles` or a
  qualified base type: the adapter's namespace sits inside that namespace and its project compiles against the core
  alone, so with no shadow the bare name binds to the core's interface, as the committed adapter has it.
- T124: the task had `FakeVehicleEngine` return −0 in every vehicle `f32`, but an engine returns only the 13 body
  floats; the 12 wheel floats (`steeringAngle`, `spin`, `compression` of four wheels) are the core's own state and
  never cross to it (contracts/engine-adapter.md#interface), so no engine can leave a −0 there. The body rows still
  set the field through `FakeVehicleEngine.EditBodies` in the step's last engine call; the 24 wheel rows write the
  bits into the next state after the vehicle stages, before stage 6, through the internal
  `SimWorld.StepWithInjectedBits`, as 015's `CanonicalisationTests` reach the character floats, the element index the
  vehicle index × 4 + the wheel. T127 extends that test-only hook to wheel fields; T124's and T127's text says so.
- T127: the 28 version 2 cases sit in `simcore/golden/stream/` beside 015's 32, so 015's golden Theory sources in
  `tests/MmoEngine.SimCore.Tests/Support/GoldenFixtures.cs` (`ValidCases`, `RefusalCases`, `DecodeRefusalCases`,
  `OtherDecodeRefusals`, `OpenRefusals`, `ValidCaseNames`) now list only the cases with `formatVersion` 1: their tests
  read 015's JSON shape and hold 015's rows (T218's 43 decode rows, the two no-mutation open cases, one `fieldId` per
  config entry), while the version 2 cases have Theories of their own (T120, T121). `GoldenFixtures` gains 016's
  table as `Version2StreamCaseNames` and `EveryValidCase`; `GoldenFixtureTests.EveryContractCaseIsCommitted` checks
  `stream/` against both tables (version 1 for 015's, 2 for 016's), `GoldenCommandTests` counts 120 cases, and
  `DecoderPropertyTests` runs over `EveryValidCase`, so the version 2 valid cases are truncated and flipped too.
  `golden write` also refuses a refusal case whose `formatVersion` is not its base's, the contract's "A refusal
  case's version equals its base's", with a `GoldenCommandTests` row. The contract leaves
  `v2-characters-and-vehicles`' second vehicle open: vehicle 7 is at (72, 0.85, 36), turned 90° about Y, moving at
  (2.5, 0, −1.25) and turning at 0.5 rad/s, with its front wheels steered 0.25 rad, mixed compressions, one wheel out
  of contact and `lastSequence` 3, so its one step carries a character command and commands for both vehicles.
- T121 (Phase 9 review): the refusal rows bounded every decode refusal's allocation by `HostileHeaderTests`' 64 KiB,
  and claimed that showed "nothing allocated past the bounded header". That bound fits 015's hostile counts, whose
  count-sized buffers are megabytes, not these 1.3 KB fixtures: a full decode of `v2-one-vehicle` allocates about
  33 KB, so a decoder that built the whole stream before refusing passed every row, and a buffer for
  `v2-too-many-vehicles`' 257 vehicle records (28,784 bytes) would have passed too. Each decode row now carries the
  decode check that refuses it, and the bound is that check's stage's: checks 2 to 8 read only the header and the
  file's length, measure 0.8 to 1.2 KB (the exception and its message), and must stay under 4 KiB; checks 9 to 13
  must decode every block before the one they refuse (about 30 KB here) to find the error, so for them "nothing past
  the header" cannot hold, and they keep 64 KiB only as a guard against a buffer sized from a block's limit, with
  "no partial result" being `RecordedStream.Decode` returning nothing. Comparing them against their base's full
  decode was not chosen: the margin is 1.1 to 4 KB and moves with any change to how the decoded stream is built,
  which is not a contract property. The count rule at a scale 64 KiB measures moved to two version 2 rows of
  `HostileHeaderTests`, `v2-huge-blocks` and `v2-step-count-beyond-block`, which mirror 015's two stream rows. The
  rows of T120 and T121 also come from the committed fixtures' own JSON now (`GoldenFixtures.Version2ValidCaseNames`,
  `Version2RefusalCaseNames`, `Version2OpenRefusalCaseNames`), with a Fact each tying them to the contract's table,
  so a version 2 case committed to `stream/` cannot miss its Theory, as 015's T127 narrowing would otherwise allow.
- T124 (Phase 9 review): `ANonFiniteFieldStopsTheStepNamingIt` ran over the 26 body floats only, so the wheel
  fields' finite check, its element index (vehicle × 4 + wheel) and the rollback of an injected wheel value had no
  failing row, though FR-012's finite check covers every `f32` and the contract asks for "a Theory over every vehicle
  float field for the −0 and non-finite rules". It now runs over all 50 floats of both vehicles, 150 rows, the wheel
  rows injected as the −0 Theory injects them, and asserts the element index each kind of field gives.
- T125 (Phase 9 review): the load rows asserted only the message's prefix, so where two checks share a code, field
  and offset (a position beyond ±8192 m and one outside the playable area; a compression below 0 and one above
  `suspensionTravel`) a row could not show which check refused it. Every row now asserts its whole message, and a
  `position-z-above-8192` row joins the y and x rows, so the byte-only range check is shown on each axis. Pinning the
  messages showed a rear wheel's refusal naming its range as `[-0, 0]`, the −0 a canonical state never holds coming
  from negating the rear limit 0; `SimWorld.CheckVehicleFits` now gives a rear wheel the bounds +0 and +0, so the
  message names `[0, 0]`. Which angles it refuses is unchanged, since x < −0 and x < +0 agree for every float.
- T124 (Phase 9 review, second round): contracts/vehicle-formats.md listed US7 scenario 6's Theory among the tests in
  `tests/MmoEngine.SimCore.Tests/Formats/`, but T124 put both of its Theories in
  `tests/MmoEngine.SimCore.Tests/World/VehicleCanonicalisationTests.cs`, beside 015's `CanonicalisationTests`, since
  the −0 and finite rules are a step's, not a decoder's. The contract now names that file and what each Theory covers
  (every vehicle `f32`, wheel fields injected); the tests do not move.
- T120 (Phase 9 review, second round): `GoldenJsonTests` had no row for four of the version 2 reading rules
  T127 added (a version 2 open case with no `engine`, an engine name that is none, a `release` `EngineIdentity`
  refuses, a `vehicleConfig` path that is not its field's), and `ParsesTheVersion2Shape` never read a refusal's
  `Engine`, so any of them could be dropped with every test passing. Each rule now has rows asserting its whole
  message, the two engine-name messages (an open case's allows null, a valid case's does not) each with their own,
  and the parse test reads `Engine` on a decode, an open and a `"engine": null` refusal. 015's `golden write`
  example total in `specs/015-shared-simulation-core/contracts/simcore-cli.md` now reads 120 cases, the count the
  command prints since T127, with a "016 prevails" note.
- T123 (Phase 9 review, third round): `TheVersion1FilesMatchTheBaseline` pinned the manifest's 20 paths but not
  its hashes, so a commit that changed a version 1 stream and rewrote `simcore/baseline/015-65112ab.sha256` to
  match passed. The test now also pins the manifest's own SHA-256 as the literal `ManifestSha256` (each of the
  manifest's 20 lines re-checked against `git show 65112ab:<path> | sha256sum` before pinning), checked last so a
  changed file with an unchanged manifest still reports the file by name. One hash pins all 20 pairs with less
  literal text than the pairs themselves. vehicle-formats.md's version 1 baseline section and T123 say so. 015's
  `golden write` step 1 in `simcore-cli.md` now also quotes the `formatVersion` refusal's message, which
  vehicles-cli.md already named.
- T130: `QuickstartTests.EverySliceOneQuickstartCommandParses` passed at its first run rather than failing
  as the task predicted, because Phases 1-9 had already registered every command its thirteen lines parse,
  and every slice-1 quickstart line already matched contracts/vehicles-cli.md. Its red was shown by taking
  the `vehicles selection-config` registration out of `VehiclesCommand.Create`, which fails the filter with
  `Unrecognized command or argument 'selection-config'`, and then restoring it. So T131 changed no command
  line or definition. It corrected two quickstart statements: "Check the configurations" said "no output",
  but each command logs one Serilog event on stderr, as 015's settings say, so it now says nothing on
  stdout, as the contract does; and the opening paragraph said the test checks every command, path,
  build name and script of the page, which only holds once T193 adds the slice-2 sections, so it now
  names the sections each test reads. The test also pins the 17 distinct paths the sections name (bash
  words, backticked prose paths and relative links), so the path check cannot pass by finding none, and
  requires the vector pin on the Bepu line and on no other.
- T133a: slice 1's tests failed under coverage, which is how CI's `.NET` job runs them (`dotnet test MmoEngine.sln
  --collect:"XPlat Code Coverage"`), and no checkpoint had run them that way. The first measurement of
  `tests/MmoEngine.SimCore.Vehicles.Tests` with coverage ran for over 3 hours without finishing, at a load average
  near 19 on 4 cores, and 7 tests failed in its first 33 minutes. There were two causes, each fixed where it arises.
  No timeout, assertion, row or test changed.
  - **Instrumented children and scans.** `coverlet.collector` instruments, in place, every test-output assembly that
    has local sources: `simcore.dll`, the core, the server helpers, and the vehicle server, selection, fixture, Bepu
    and Rapier assemblies. So every child process the tests started from `<AppContext.BaseDirectory>/simcore.dll` ran
    instrumented code. That covers `SimcoreCli.RunInFreshProcess`, `BoundaryTests`, the production
    `ChildProcessLauncher` and US1.8's launcher, and the grandchildren they start. Six `VehiclesChecksCommandTests`
    children passed the 5-minute `FreshProcessTimeout` and were killed. Separately,
    `FixtureEngineTests.StepsOnTheCallingThread`'s metadata scan of the test-output fixture assembly found the
    `Thread.Sleep` that coverlet's injected tracker calls. The fix follows 015's `BuildTests`: the tests run and read
    each project's own build output, `src/<project>/bin/<configuration>/<framework>/`, with the configuration and
    framework taken from the tests' own output folder, through the linked `RepoPaths.BuildOutput` and
    `SimcoreCli.ShippedSimcore`. Both fail with the coverlet reason when the file is missing. In detail:
    - Every child runs `src/MmoEngine.SimCore.Cli/bin/<configuration>/<framework>/simcore.dll`, whose own
      grandchildren then start from that folder too.
    - Each test that builds a production `ChildProcessLauncher` that starts children passes it that path. The three
      that start none keep the default constructor.
    - The fixture and Bepu adapter scans read their projects' outputs and first check that the file is the loaded
      assembly by full name.
    - US1.8 runs in the test process through `VehicleChecks.Run`, so `VehicleChecks.Run` and
      `ReproducibilityCheck.Evaluate` gained internal overloads that take the `simcore.dll` US1.8's two children run.
      The four in-process callers (`FixtureChecksTests`, `BepuServerChecksTests`, `FaultTableTests` and
      `StreamsVerifyEngineTests.AStaleExpectedHashIsServerNotReproducible`) pass the shipped one. The public overloads
      pass `ReproducibilityCheck.RunningSimcore` (`<AppContext.BaseDirectory>/simcore.dll`), so production behavior,
      `vehicles checks`, `vehicles lockcount` and `vehicles select run` are unchanged.
  - **Contended hit counters in process.** With the children fixed, the in-process steps were still far slower:
    `FixtureChecksTests` alone took 692 s under coverage against 49 s without, its in-process US1.1-US1.11 and
    coverage run 11 min 16 s against 38 s. A stack dump showed all four test threads inside coverlet's `RecordHit`.
    Coverlet's default probe is an interlocked increment of the location's counter, and these tests step the engines
    on every core at once (`CoverageCheck`'s and the agreement runner's `Parallel.For`), so the four cores contend
    for the same counters' cache lines. `vehicles.runsettings` now sets coverlet's `SingleHit`, so a probe writes its
    counter once and then only reads it: the same class takes 167 s. Its collector entry is `enabled="false"`, so a
    run without `--collect` still collects nothing, and CI's `--collect:"XPlat Code Coverage"` turns it on with that
    configuration (both checked: no report without the option, and every line's hit count at most 5 with it, where the
    default reaches `int.MaxValue`). A line counts as covered under either mode, and `tools/coverage_gate.py` reads only
    whether a line was hit, so the gate's result cannot change. 015's `tests/MmoEngine.SimCore.Tests` gets the same
    setting from its own `coverage.runsettings`. A first version of this fix measured only the four 015 classes it
    touched and left that project on coverlet's default, which missed slice 1's `VehicleStageAllocationTests` there:
    its serial zero-allocation windows of 64 and 256 vehicles take about 33 minutes under the default (the review's
    measurement), 21 min 8 s with first hits only and 6 min 49 s without coverage.
  - **Time over whole projects.** That first version also timed only the classes it touched (26 vehicle classes:
    48 min 16 s without coverage, 81 min 7 s with it; 4 of 015's: 2 min 54 s and 3 min 43 s), which left out several
    of the slowest classes. Timed as T133a asks, each whole project on 4 cores (`taskset -c 0-3`), every test passing in
    every run: `tests/MmoEngine.SimCore.Tests` takes 32 min 13 s with coverage and 11 min 49 s without, against
    17 min 54 s with coverage on `origin/main` (coverlet's default there); `tests/MmoEngine.SimCore.Vehicles.Tests` takes
    1 h 50 min 38 s with coverage and 56 min 50 s without. So under coverage the slice adds 14 min 18 s to 015's project
    and the whole of the vehicle project's 1 h 50 min 38 s, against T133a's budget of 6 minutes, and 015's project
    alone now runs past the `.NET` job's 30-minute timeout. The PR body holds the per-class times. T133a's cuts must
    address every heavy class of those runs, not only the four first named (`FaultTableTests`,
    `SelectionRunInputTests`, `SelectionRunServerPhaseTests` and `SelectionRunDivergenceTests`, which run the fixture
    through whole check catalogs and selection runs). By summed test time under coverage: `FaultTableTests` 74 min,
    `SelectionRunServerPhaseTests` 52 min, `SelectionRunInputTests` 50 min, `SteadyStateSourceTests` 48 min,
    `SelectionRunDivergenceTests` 25 min, `VehicleStageAllocationTests` 21 min (serial, in 015's project),
    `VehicleStepAllocationTests` 17 min (serial), `VehicleStreamGeneratorTests` and `VehiclesChecksCommandTests` 10 min
    each, and `FixtureChecksTests` 7 min.
  - **Coverage that only children recorded.** Every child now runs the uninstrumented shipped `simcore.dll`, so code
    the tests reach only through a `simcore` child process records no hit, and `tools/coverage_gate.py` counts it as
    uncovered. The two projects' reports, merged as the gate merges them, show which paths those are, by command:
    `vehicles checks` (`VehiclesCommand.Checks`, `Outputs`, `OutputProblem` and `WriteTogether`; `AtomicFile.Stage`
    and `AtomicFile.Staged`; the public `VehicleChecks.Run` and `ReproducibilityCheck.Evaluate` overloads and
    `ReproducibilityCheck.RunningSimcore`); `vehicles lockcount` (`VehiclesCommand.Lockcount`; `ManagedLockCount.Run`,
    `Instrument`, `CreateFactory`, `TryDelete`, `CopyLoadContext` and `IsManaged`, about half of `ManagedLockCount.cs`,
    whose only in-process caller is `ManagedLockCheckTests`' call of `Count`); `vehicles allocation`
    (`VehiclesCommand.Allocation` and `TryLoadSteadyStateInputs`; `AllocationCount.Count` past its argument checks);
    `vehicles divergence` (`VehiclesCommand.Divergence` and its helpers, and all of `DivergenceWindows.cs`);
    `vehicles license scan` and `classify` (`VehiclesCommand.LicenseScan`, `LicenseClassify`, `LicenseLines` and
    `TryReadLicenseFile`); the success paths of `vehicles identity` and `vehicles select run` (`VehiclesCommand.Identity`
    and `SelectRun`); `streams record --engine` and `streams verify --engine` (`StreamsCommand.RecordVehicles`,
    `TrySelectVehicles`, `VehicleStreams` and `TryCreateEngine`); `agreement prepare --engine` (`AgreementCommand.PrepareVehicles`
    and the helpers only it calls, `AgreementManifest.WriteVehicles`, `BuildNames.TryParseModes` and `RequiredFor`);
    `agreement run-build` (`AgreementCommand.RunBuild` past its refusals); `agreement compare` on a version 2 work
    directory (`AgreementManifest.ReadVehicles`, `AgreementComparison.CompareWindows`, `ParseWindows` and `V1Parts`); and
    the refusal of `VectorWidthGuard.Require128`, which only a child started without the pin reaches. The files they sit
    in measured, from those two reports: `DivergenceWindows.cs` 0%, `ManagedLockCount.cs` 27.7%, `AllocationCount.cs`
    30.2%, `VehiclesCommand.cs` 42.3%, `VehiclesCommand.Allocation.cs` and `AtomicFile.cs` 45.0%, `AgreementCommand.cs`
    48.4%, `AgreementComparison.cs` 51.3%, `BuildNames.cs` 56.5%, `AgreementManifest.cs` 68.0%, `VectorWidthGuard.cs`
    70.0% and `StreamsCommand.cs` 71.3%, each far below the gate's 95%. T134 gives each of these paths an in-process
    test; T133's gate table stays the list it works from.
- T133a (round 1, first cut): four cuts aimed at the three selection-run classes, which the whole-project run under
  coverage put at 3,130 s (`SelectionRunServerPhaseTests`), 2,970 s (`SelectionRunInputTests`) and 1,495 s
  (`SelectionRunDivergenceTests`) of summed test time, 2,913 s, 1,911 s and 519 s without coverage. No row, assertion,
  rate, window or test was dropped: `dotnet test tests/MmoEngine.SimCore.Vehicles.Tests --list-tests` lists the same 1,441
  test cases before and after, and no test moved between classes.
  - **Optimized simulation core (A).** CI builds Debug, so every step ran unoptimized: in process, and in every
    `simcore` child the selection runs start (`streams record --fault`, `vehicles checks` with US1.10's resets at every
    window start and the 50-seed coverage check, `lockcount`, `allocation`). Profiled on 4 cores, the fixture's check
    catalog without US1.8 took 30.4 s Debug against 5.8 s optimized, and one 8-vehicle fixture step 3.25 ms against
    0.88 ms. `Directory.Build.props` now sets `<Optimize>true</Optimize>` for every `src/MmoEngine.SimCore*` project in
    every configuration (Release already had it), and for no test, benchmark or other project. It is set there and
    never in a project file, because the fixture's, Bepu's and Rapier's project files are identity inputs of their
    engines (`simcore/vehicles/engines/*.json`); `Directory.Build.props` is no engine's identity input. Optimizing
    changes no simulated value, which the committed content proves: `streams verify` prints 19 streams, 19 match;
    `streams verify --engine fixture` and `--engine bepu` (with the vector pin) 14 streams, 14 match each; `vehicles
    content generate` writes the same 223,612-byte world (checksum 44e663605077e68c); `golden write` writes 0 of 120;
    and `git diff --exit-code simcore/` is clean after all of them. Two consequences: the zero-allocation windows
    (`VehicleStepAllocationTests`, 015's `VehicleStageAllocationTests`) and the allocation and lock evidence now measure
    the optimized code the server runs, as a published server build is; and `tools/coverage_gate.py`'s table, which
    T133 makes and T134 works from, is rerun on this optimized build, since coverlet instruments the optimized
    assemblies through their PDBs and a line counts as covered exactly as before.
  - **One server-phase run for the fault rows (C).** Each of
    `SelectionRunServerPhaseTests.AFixtureFaultIsFailedInEveryModeAndOthersAreStillEvaluated`'s 13 rows ran its own
    `SelectionRun` of two candidates, the faulted fixture and the unfaulted one, so the unfaulted fixture's identical
    server-side phases ran 13 times. The class now has an `IClassFixture`, `SelectionRunServerPhaseRun`, that runs the
    server-side phases once over 14 candidates, the fixture with each row's fault (`fixture-<code>`, in table order)
    and then the unfaulted `fixture`, through the production launcher, two candidates at a time as before
    (`MaxParallelCandidates` unchanged): 14 candidate runs instead of 26. Each candidate's phases run in their own
    children under their own work folder, so every row reads the same checks, statuses and reasons for its candidate and
    for `fixture` that its own run gave, and keeps every assertion. The row's "exactly two candidates" check becomes the
    run's exact candidate list plus "its candidate and `fixture` are among the run's candidates, in that order"; the
    Theory's doc comment and T063's text say so.
  - **The reset test reads the divergence run (D).**
    `SelectionRunInputTests.ABrowserResetFaultIsResetDivergedInEveryMode` started its own selection run of the fixture
    with `--fault browser-hidden-accumulator` through the build-outcome and agreement phases, which
    `SelectionRunDivergenceRun` already runs (with the windowed phase after them, which decides no status:
    `StatusTable.Decide` never reads `CandidateResult.Divergence`). It now reads that run, keeps every assertion, reads
    the candidate name from it (`SelectionRunDivergenceRun.Candidate`) and adds one: the candidate's fault is
    `browser-hidden-accumulator`. The proposal was a collection fixture both classes share; the run is an xUnit
    assembly fixture instead (`[assembly: AssemblyFixture(typeof(SelectionRunDivergenceRun))]`), because a test
    collection runs its classes one after the other, which would have chained `SelectionRunInputTests`' 40 tests and the
    divergence class's 5 into the project's longest serial run; an assembly fixture is made once per test run, runs on
    first use behind its `Lazy`, and lets both classes run in parallel.
  - **The fixture's segment test (F).** `FixtureModel.SegmentTriangle`, which every corner sweep and surface probe calls
    for every candidate triangle, computed all three signed volumes and the triangle's plane before deciding. It now
    returns false as soon as two volumes have strictly opposite signs, or the three are mixed, and reads the plane
    (B − A) × (C − A) from `Face.Plane`, which `Face.Create` already computed for the normal. A triangle it now rules
    out early is one the full test also rules out, and the plane is the same float operations on the same values, so
    every result and every t is bit for bit the old one; the commands above, whose fixture streams step these contacts
    throughout, prove it. On the optimized build the steady 8-vehicle fixture step fell from 0.80-0.89 ms to 0.43-0.60
    ms over 4,000 steps.
  - **Times after the four cuts**, on 4 cores (`taskset -c 0-3`), every test passing in every run. The three classes,
    run alone with a filter: 290 s wall with coverage and 217 s without; summed test time with coverage 211 s
    (`SelectionRunServerPhaseTests`), 276 s (`SelectionRunInputTests`) and 173 s (`SelectionRunDivergenceTests`),
    without it 181 s, 210 s and 98 s. Each whole project with coverage, as CI runs it: `tests/MmoEngine.SimCore.Vehicles.Tests`
    takes 11 min 6 s (666 s, against 1 h 50 min 38 s before; the three classes sum 188 s, 213 s and 131 s of it, and
    `FaultTableTests` 351 s against 4,454 s), and `tests/MmoEngine.SimCore.Tests` 3 min 37 s (217 s, against 32 min 13 s
    before and 17 min 54 s on `origin/main`, whose core is unoptimized too). So under coverage the slice now adds
    666 s - 857 s = -191 s of test time to the `.NET` job, inside T133a's budget, and A, which speeds 015's own tests
    as well, gives most of that: the in-process steps under coverlet ran about ten times faster optimized, more than the
    children's five. The other test projects (all but `tests/MmoEngine.Harness.Tests`, which needs Docker) pass
    unchanged.
- T133a (round 1, second cut): the profile's cuts for `FaultTableTests` and 015's `VehicleStageAllocationTests`, each cause
  checked in the code first. No row, assertion, rate, window or test was dropped: `dotnet test
  tests/MmoEngine.SimCore.Vehicles.Tests --list-tests` lists the same 1,441 test cases before and after, and no test moved
  between classes. No production code changed, and `vehicles content generate` (the same 223,612-byte world), `golden
  write` (0 of 120 written), `streams verify` (19 match), `streams verify --engine fixture` and `--engine bepu` (14 match
  each) leave `git diff --exit-code simcore/` clean.
  - **The fault-table rows on their shortest streams (B).** Each of
    `FaultTableTests.EachFaultFailsExactlyItsTargetCheck`'s 14 rows, which run one after another in their class, ran the
    whole check catalog in one `VehicleChecks.Run`, so US1.8's two `streams verify` children verified all 14 recorded
    streams and US1.10 restarted at every window start of all 14, a cost that grows with the square of a stream's length
    (`rolling-terrain`'s 900 steps took 10.9 s of the profiled Debug catalog's 14.9 s for US1.10). As T133a lists, each row
    now runs US1.8 and US1.10 on the shortest committed stream that reaches its target check: US1.8 through the internal
    `ReproducibilityCheck.Evaluate` overload, its two children started from the shipped `simcore.dll` over a temporary folder
    holding only that stream, and US1.10 through `ServerResetCheck.Evaluate` on that stream, which still restarts at every
    window start of it. The nine checks that read fixed streams (US1 scenarios 1 to 7, 9 and 11) keep their streams and the
    coverage check keeps all 50 seeds, through `VehicleChecks.Run` with those scenarios (`FaultTableTests.FolderChecks`).
    The assertions are unchanged and hold over the union of the eleven checks and the coverage check, sorted into
    `VehicleChecks.Run`'s order; each row also asserts that its stream is one its target check reads. The streams
    (`FaultTableTests.RowStreams`), by step count, the first in the check's order on a tie: `flat-accel-20hz` (200 steps)
    for US1.1 and US1.9, the first of US1.6's four 150-step streams (`collide-head-on`), and the only stream of US1.2 to
    US1.5, US1.7 and US1.11; `flat-accel-30hz` for `stale-expected-hash`, the stream its stale hash is in; for
    `hidden-accumulator`, found by running US1.10 with that fault on each of the 14, `thin-wall` (90 steps), since every
    stream but `rejected-commands` fails it at its first restart after the initial state (at 30 Hz, restart step 15 and
    first differing step 61) and `rejected-commands` (60 steps at 30 Hz) ends at 2 s, before the accumulator's 2 s have
    passed; and for the three rows whose fault acts only in the
    generated streams, which no committed stream reaches, the shortest committed stream, `rejected-commands`. The
    proposal's other part, recording only the streams a row's checks read, did not work out: `streams record` takes one
    `--scenario` or `--all`, one `--all` child records all 14 in about 1.5 s on the optimized build, and the only stream
    no check of a row now reads is `characters-and-vehicles` (150 steps), so 13 `--scenario` children would cost more than
    they save. The rows keep one `--all` recording and its assertion that all 14 streams were written. The lines this
    class no longer reaches in process (789, mostly the character, weapon and state-serialisation code
    `characters-and-vehicles` steps, and `VehicleChecks`' US1.8 and US1.10 arms) are all hit elsewhere in the vehicle
    project's report, by `FixtureChecksTests` and `BepuServerChecksTests` among others. The proposal's A and F, the
    optimized core and the fixture's segment test, are round 1's first cut and were already in.
  - **The stage allocation windows (A).** `VehicleStageAllocationTests` runs 6 rows, each 2 warm-up passes and ten
    windows of 1,000 steps of 64 or 256 vehicles, in the serial `ZeroAllocationCollection`, alone on one core after the
    parallel tests. Its cut is A only, which round 1's first cut made (`Directory.Build.props`): no row, window, rerun
    rule or collection changed, the windows still count `GC.GetAllocatedBytesForCurrentThread` over the same steps, and
    they now measure the optimized code the server ships. The optional allocation-free broadphase in
    `VehicleContacts.Derive` was not made: the budget holds without it, and it would change production code for about a
    quarter of the 256-vehicle rows' time.
  - **Times**, on 4 cores (`taskset -c 0-3`), every test passing in every run. `FaultTableTests` alone: 197 s wall with
    coverage and 97 s without before this cut, 118 s and 57 s after (summed test time 181 s and 87 s before, 104 s and
    45 s after). `VehicleStageAllocationTests` alone, unchanged by this cut: 128 s with coverage and 68 s without (21 min
    8 s and 6 min 49 s before round 1). The whole vehicle project with coverage, as CI runs it, takes 10 min 14 s (614 s,
    against 666 s after the first cut), `FaultTableTests` about 210 s of its summed time against about 350 s. 015's
    project is unchanged by this cut (217 s with coverage after the first cut), so under coverage the slice now adds
    614 s + 217 s - 1,074 s = -243 s of test time to the `.NET` job.
- T133a (round 1, third cut): the profile's cuts for the serial `VehicleStepAllocationTests` and for
  `SelectionRunDivergenceTests`' shared run were A, D and F, all three made by the first cut, so this cut changed no
  code, row, window, warm-up, collection or test. Each cause was checked in the code first. `dotnet test
  tests/MmoEngine.SimCore.Vehicles.Tests --list-tests` lists the same 1,441 test cases, and `vehicles content
  generate` (the same 223,612-byte world), `golden write` (0 of 120 written), `streams verify` (19 match), `streams
  verify --engine fixture` and `--engine bepu` (14 match each) leave `git diff --exit-code simcore/` clean.
  - **The step allocation windows (A, F).** Each of
    `VehicleStepAllocationTests.EachCandidatesVehicleStepAllocatesNothingAfterWarmUp`'s 12 rows (the fixture and Bepu,
    `steady-4` and `steady-8`, 20, 30 and 60 Hz) steps 300 warm-up steps and ten windows of 1,000 in the serial
    `ZeroAllocationCollection`, alone on one core after the parallel tests. Each row already warms
    one world once, and warm-up is 3% of a row, so T133a's "one warmed world per engine and rate" held and the class
    did not change. The time was the fixture's unoptimized step under coverlet (one 8-vehicle step at 20 Hz: 20.6 ms
    on the Debug build, 1.94 ms optimized), which the optimized core (A) and the fixture's segment test (F) address.
    Bepu's rows gain less, because its package was already optimized.
  - **The shared divergence run (A, D, F).** `SelectionRunDivergenceRun` runs one selection run of the fixture with
    `browser-hidden-accumulator` through the build-outcome, agreement and windowed phases: an `agreement prepare`
    child, the in-process agreement runner over the work directory's streams and their windows, then the divergence
    children of two modes. Its time was mostly in-process Debug stepping under coverlet, which A addresses, with F
    speeding the fixture's contacts in process and in the children. D is the first cut's: the run is the assembly
    fixture that `SelectionRunInputTests.ABrowserResetFaultIsResetDivergedInEveryMode` also reads, rather than the
    collection fixture the profile proposed, for the reason the first cut gives. The divergence class's run and
    assertions are unchanged.
  - **Times**, on 4 cores (`taskset -c 0-3`), every test passing in every run. Before round 1, in the whole vehicle
    project's run with coverage (6,638 s), `VehicleStepAllocationTests` summed 993 s (fixture rows 873 s, Bepu rows
    120 s) and 309 s without coverage; `SelectionRunDivergenceTests` 1,493 s and 517 s; and
    `ABrowserResetFaultIsResetDivergedInEveryMode`, then its own selection run, 446 s and 147 s. Now, the two classes
    and the reset test run alone with a filter take 192 s wall with coverage and 133 s without:
    `VehicleStepAllocationTests` 126 s (fixture 53 s, Bepu 73 s) and 97 s (fixture 26 s, Bepu 71 s),
    `SelectionRunDivergenceTests` 49 s and 25 s, and the reset test 47 s and 24 s, the two waiting on the one shared
    run. In the whole vehicle project with coverage after the second cut (614 s), `VehicleStepAllocationTests` sums
    132 s and `SelectionRunDivergenceTests` 134 s, the reset test 6 ms. The time the slice adds under coverage is still
    the second cut's, -243 s.
- T133a (round 1, fourth cut): the profile's cuts for `SteadyStateSourceTests` and
  `VehicleStreamGeneratorTests.EverySeedOnTheFixtureEngineMeetsItsCoverage`, each cause checked in the code first. No
  row, step count, seed, assertion or test was dropped: `dotnet test tests/MmoEngine.SimCore.Vehicles.Tests
  --list-tests` lists the same 1,441 test cases before and after, and no test moved between classes. No production code
  changed, and `vehicles content generate` (the same 223,612-byte world, checksum 44e663605077e68c), `golden write` (0
  of 120 written), `streams verify` (19 match), `streams verify --engine fixture` and `--engine bepu` (14 match each)
  leave `git diff --exit-code simcore/` clean.
  - **Each row's run shared by the class's two tests (E, with A and F).** Each of
    `SteadyStateSourceTests.CommandsAreValidAndVehiclesStayInTheArena`'s 6 rows stepped its own `steady-<n>` source
    10,300 steps on one thread and decoded every committed state, and each of `SourceIsDeterministic`'s 6 rows stepped
    two more sources of the same row 1,300 steps each, so a row stepped 12,900 steps, all in one class, whose tests run
    one after another. The class now has an `IClassFixture`, `SteadyStateRuns`, that records each row's run once, on the
    row's first use, behind its own `Lazy`, so a failure to build or step a row fails that row's tests and no other: one
    source on its own fixture engine instance, stepped through the warm-up and the ten counted windows (300 + 10 × 1,000
    steps), or up to and including its first faulted step, where the old test stopped, with each step's number, fault,
    hash, canonical state bytes, begun vehicle contacts, vehicle input rejections and commands copied out of the world's
    buffers (`SteadyStateStep`), and the source's name and vehicle count. `CommandsAreValidAndVehiclesStayInTheArena`
    makes every one of its checks on that recording. `SourceIsDeterministic` steps only its second source, on a new
    engine instance from the fixture's factory, and compares it with the recording's first 1,300 steps (no fault on
    either side, the step number, the commands, the state bytes and the hash), so a row now steps 11,600 steps. Each
    test also asserts that the recording reaches the step it reads. The six recordings hold about 60 MB until the class
    ends (measured: 22 MB for the three `steady-4` rows and 38 MB for the three `steady-8` rows, whose states are
    478-494 and 926-950 bytes). Two temporary mutations, both reverted, showed the tests still read the recording:
    recording the 20 Hz rows at 30 Hz failed both 20 Hz `SourceIsDeterministic` rows (the states differ at step 1), and
    dropping one vehicle's command from every recorded step after step 5,000 failed both 60 Hz
    `CommandsAreValidAndVehiclesStayInTheArena` rows. The proposal's A and F, the optimized core and the fixture's
    segment test, are round 1's first cut and were already in.
  - **The 50 generated seeds (A, F).** `EverySeedOnTheFixtureEngineMeetsItsCoverage` builds seeds 1 to 50 (8 vehicles
    for 20 s each) in process with `Parallel.For` and steps each again on a fresh fixture: under coverlet in CI,
    instrumented stepping of the fixture, the same generation `CoverageCheck` performs. Its cut is A and F, which the
    first cut made, so the test, its seeds and its assertions did not change.
  - **Times**, on 4 cores (`taskset -c 0-3`), the two classes run alone with a filter (17 tests), every test passing in
    every run. Before this cut: 64 s wall with coverage and 19 s without; `SteadyStateSourceTests` summed 56.1 s with
    coverage (`CommandsAreValidAndVehiclesStayInTheArena` 42.1 s, `SourceIsDeterministic` 14.0 s) and 16.1 s without,
    and `EverySeedOnTheFixtureEngineMeetsItsCoverage` took 10.1 s and 4.5 s. After it: 59 s and 17 s wall;
    `SteadyStateSourceTests` summed 51.1 s with coverage and 14.2 s without, the first test of each row,
    `SourceIsDeterministic` in these runs, taking the recording (50.7 s with coverage) and
    `CommandsAreValidAndVehiclesStayInTheArena` reading it in 0.5 s; the seed test took 10.3 s and 4.3 s. Before round
    1, in the whole vehicle project's run with coverage (6,638 s), the class summed 2,900 s (761 s without) and the seed
    test 487 s (132 s without), so A and F, already in, gave almost all of the saving, as the profile estimated (for the
    class A 161 s and E and F 4 s, for the seed test A 97 s and F 2 s). In the whole vehicle project with coverage after
    the second cut (614 s), the class summed 130 s and the seed test 37 s. The whole projects were not rerun for this
    cut: the time the slice adds under coverage, -243 s after the second cut, falls by about the 5 s this cut takes off
    the class.
- T133a: the budget and the timeout. On 2026-12-07 the maintainer decided that the `.NET` job may run up to an hour,
  so slice 1 raises the `dotnet` job's `timeout-minutes` in `.github/workflows/dotnet.yml` from 30 to 60. It is the
  one line of that file the slice changes and the slice's only guarded path; `tests/workflows/test_dotnet_workflow.py`
  already allowed 1 to 60 and passes unchanged. The job keeps a 25% margin under the new limit, about 45 minutes. Its
  last successful run on `main` (514baf0, Actions run 45809661546) took 15 min 12 s, 13 min 13 s of it in "Test with
  coverage" and 1 min 13 s in "Check formatting", so T133a's budget became at most 1,800 s (30 minutes) of added test
  time on 4 cores, measured with coverage, as CI runs it. That replaces the 6 minutes under a 30-minute timeout, with
  about 21 minutes on `main`, that the plan first assumed; the Pre-implementation analysis bullet keeps those numbers
  as they were written then. The raise is now the plan, not a fallback: tasks.md's T133a no longer has its "if the
  budget still cannot be met" sentence, T136's scope check prints exactly `.github/workflows/dotnet.yml`, and the pull
  request merges through T143's guarded-path branch (the independent automated review, the session's squash-merge
  through REST, and one push notification), as Delivery now says.
  - **Before the cuts**, each whole project on 4 cores (`taskset -c 0-3`) with coverage, every test passing:
    `tests/MmoEngine.SimCore.Vehicles.Tests` 1 h 50 min 38 s (6,638 s) and `tests/MmoEngine.SimCore.Tests` 32 min 13 s
    (1,933 s), against 17 min 54 s (1,074 s) on `origin/main`, so the slice added 7,497 s, 4.2 times the budget. That
    was after the coverage fix in the first T133a bullet above (children and assembly scans use the projects' own build
    outputs, not the copies coverlet instruments, and both projects record first hits only); before it the vehicle
    project did not finish in over 3 hours and failed 7 tests.
  - **The cuts**, in round 1's four cuts above, none dropping a row, an assertion, a rate, a window or a test (1,441
    vehicle test cases before and after) and each leaving every committed stream, golden case and output byte-identical:
    A, the `src/MmoEngine.SimCore*` projects compiled optimized through `Directory.Build.props`; B, each
    `FaultTableTests` row's US1.8 and US1.10 on its shortest committed stream; C, one shared selection run for
    `SelectionRunServerPhaseTests`' rows; D, the shared divergence run as an assembly fixture; E, each
    `SteadyStateSourceTests` row's run recorded once; F, the fixture's early-exit segment test with each face's plane
    computed once. G (`AgreementPrepareVehicleTests`' shared `agreement prepare` children) was not made. Summed test
    seconds with coverage, in the whole-project runs before and after: `FaultTableTests` 4,454 to 231,
    `SelectionRunServerPhaseTests` 3,130 to 193, `SelectionRunInputTests` 2,970 to 178, `SteadyStateSourceTests` 2,900
    to 135, `SelectionRunDivergenceTests` 1,495 to 140, 015's serial `VehicleStageAllocationTests` 1,268 to 101, the
    serial `VehicleStepAllocationTests` 998 to 145, `VehicleStreamGeneratorTests` 618 to 54,
    `VehiclesChecksCommandTests` 613 to 109 and `FixtureChecksTests` 443 to 31.
  - **After the cuts** (commit 64383d1, both test projects' `bin/` deleted and rebuilt, each whole project run once
    with coverage on 4 cores and nothing else running): the vehicle project takes 643 s (10 min 43 s), all 1,441 tests
    passing, and 015's project 192 s (3 min 12 s), 5,584 passing and its 9 `ExhaustiveSweepTests` not executed, as on
    `main`. So the slice adds 643 + (192 - 1,074) = -239 s, 2,039 s inside the budget, and the job is projected at
    15 min 12 s - 239 s, about 11 min 13 s: 48 min 47 s under the 60-minute limit and 33 min 47 s under the 45 minutes
    the margin allows. Counting none of 015's project's speed-up, the whole vehicle project on top of `main`'s job gives 25 min
    55 s, still 19 min 5 s under 45 minutes. The analyzer and WebAssembly test projects, which the slice also changes,
    take 22 s and 3 s in all without coverage and are not part of T133a's measurement.
- T137: an item moved into spec.md's planned section leaves a one-line pointer at its place, so the acceptance
  scenarios keep their numbers (a Markdown list renumbers a gap) and slice 2's T196 knows where each item returns; the
  planned section holds each item's text, a half as the half's own sentence. Two items join the list T137 gave.
  FR-011's committed-report half, because T186 cites FR-011 for the committed report's verdicts and the index check
  requires every FR a slice-2 task cites in the planned section; slice 1's run already writes `checks[]`, so FR-011's
  own sentence stays. And the Quality gates bullet's last sentence now notes that Jolt's allocation and lock tests are
  planned with US4 scenario 4 and US1 scenario 12. US4's Independent Test named `simcore measure validate-report`,
  015's command for its own report; the selection report's validator is `simcore vehicles select validate-report`, so
  the planned text names that. What the implementation settled differently from the spec's text, from this list and
  the phase records, is one Assumptions bullet, "Settled in slice 1's implementation", each item with its task ID,
  rather than edits scattered through the requirements, so the text T196 moves back is the text the spec held before
  slice 1 was built. No test in the Scenario coverage table was renamed: every slice-1 `Class.Method` there is in
  `dotnet test --list-tests` of its project, and the 27 that are not are slice 2's.
- T135: the audit's collection clause reads "the only `DisableParallelization = true` collections are the
  zero-allocation ones", but 015's `BenchmarkDryRunCollection` in `tests/MmoEngine.SimCore.Tests` also disables
  parallelization, with its reason: BenchmarkDotNet's in-process toolchain times the benchmarks on the test thread
  and raises its priority. It is 015's, unchanged on this branch, and removing it would let parallel tests land in
  the dry run's timings, so the clause now covers the collections slice 1 adds or joins: the vehicle project's own
  `ZeroAllocationCollection` and 015's, which `VehicleStageAllocationTests` joins. The two `Path.GetTempPath` hits
  in the vehicle tests are fixed through the linked helper rather than by narrowing what they name:
  `NuGetCollectorTests.InventoryIsCanonical` still holds the inventory to never naming the system's temporary
  folder, which it now reads from `TempDirectories.SystemTemp`, a new member of 015's helper that `Create` also
  uses, so every temporary path of both test projects goes through that one file.
- T121 (slice 1 review): the version 2 golden open cases are opened with a `FixtureEngineFactory` of the golden
  cases' own identity (`fixture`, `fixture-1`, `0123456789abcdef`, as in `v2-one-vehicle`'s header), not
  `EngineCatalog`'s fixture. The catalog fingerprint is computed from the fixture's pin file and identity inputs
  (currently `73bca96019d4618c`), so it follows the build and committed golden bytes cannot carry it; a
  catalog-built engine would refuse `v2-collision-missing` and `v2-vehicle-config-invalid` at open check 4
  (`EngineIdentityMismatch`) before checks 5 and 7. The test already did this; vehicle-formats.md#golden-fixtures
  and T121 now state the identity.
- T070 (slice 1 review): the `streams record` `--out` refusals compare real paths. They compared
  `Path.GetFullPath` forms, which follow no symbolic link, so an `--out` reached through a link (a link to
  `simcore/streams`, or an absolute path typed through a symlinked repository root, a shell's logical `$PWD`) was
  accepted, and `--all` would then have deleted committed streams of 015's catalog or another engine. Both sides now
  go through `StreamsCommand.RealPath`: `Path.GetFullPath` first, because .NET's file APIs fold `..` lexically the
  same way before they open, so that is where the command writes; then every existing component's link followed as
  the kernel follows it (an absolute target restarts at its root, a relative one and its `..` continue from the
  link's real parent), at most 40 links, and the components that do not exist yet appended as given. The real paths
  of `--out` and of every guarded folder are resolved once, before any engine is built, so a path that cannot be
  resolved is refused at that one place with exit 2 (`streams record: --out <out>: it cannot be resolved to a real
  path (…)`) before anything is written. The letter-case rule is unchanged.
- T075 (slice 1 review): the vector guard also requires `Vector128.IsHardwareAccelerated`. R8's
  `DOTNET_EnableHWIntrinsic=0` gives the same `Vector<float>.Count` (4) and `Vector256` state (not accelerated) as
  the pin, so it passed the old two-condition check with or without the pin, and Bepu then runs its software paths:
  measured on this branch without the pin, `streams verify --engine bepu` diverged `ramp-jump` at step 199 against
  the committed stream (13 of 14 match), while the fixture and 015's 19 streams stayed bit-exact. The guard now admits
  exactly the pinned vector state with hardware intrinsics on, and its message names all three facts
  (`… with hardware intrinsics on: Vector<float>.Count is <n>, Vector256 is … and Vector128 is …`); its start
  `Bepu needs DOTNET_PreferredVectorBitWidth=128` is unchanged, so the callers that match it do too. The guard still
  reads the vector state rather than the variable itself: on a host without AVX2 the unpinned state is the pinned
  one, and the pin with `DOTNET_EnableAVX2=0`, which it admits, matched all 14 committed Bepu streams.
- T095 (slice 1 review): `agreement run-build`'s in-process runner wrote `<build>/<stream>.records`, `.windows`,
  their `.error.txt` files and `tables.bin` with plain `File.WriteAllBytes`, and never removed an output's other
  form, against 015's settings (every file written atomically) and its runners' rule that an error file never sits
  beside the output it stands in place of. A rerun into an existing build folder then left an earlier
  `<stream>.error.txt` beside fresh records, so `agreement compare` reported the build diverged, and a stale
  `.windows` beside a fresh `.windows.error.txt` was measured by `vehicles divergence` while `compare` counted the
  error. Each output is now written through `<file>.<guid>.tmp`, flushed and renamed into place, and its other form
  then deleted (`InProcessAgreementRunner.WriteReplacing`); `CopyBuild`, which both runners use for a work
  directory's later builds, copies through a temporary file and then removes every output file the source build
  does not hold. `vehicles divergence` also refuses a `.windows` file with a `.windows.error.txt` beside it, with
  `<build>/<stream>.windows: the build wrote <error> instead, so the file is an earlier run's`, the rule
  `AgreementComparison.CompareWindows` already applied. And `InProcessAgreementRunner.Run` now returns `NotRun`
  (`the files of <build> cannot be copied to <build>: …`) when `CopyBuild` fails, as `ChildProcessAgreementRunner`
  already did, instead of letting the `IOException` escape the agreement phase.
- T070 (Phase 10 review): contracts/vehicles-cli.md's Faults paragraph quoted one refusal line for `--fault` with
  another engine and for a fixture code outside the table's model codes, but the commands printed two others: a
  malformed fixture code (`Weak_Brake`, or an empty `--fault ""`) gave `EngineIdentityFingerprint.FaultInEffect`'s
  `"<code>" is not a fault code (lowercase letters, digits and single hyphens).`, and another engine gave
  `StreamsCommand.FaultProblem`'s `--fault takes --engine fixture only, not --engine <engine>`. The malformed case
  now prints the table's line, since a code of another shape is never one of its model codes and only the fixture
  reaches that check (`FaultInEffect` refuses every other engine first); the shape check stays, because it keeps the
  hashed fault bytes free of a zero byte. The other-engine line stays as it was and the contract now quotes it, with
  `agreement prepare --fault`'s `…, and no --engine was given`: the contract's single line would be false for a
  model code such as `weak-brake` given to Bepu. `FaultOnAnotherEngineOrAnUnknownCodeExitsTwo` now asserts each row's
  exact stderr line and gains a `Weak_Brake` row for each of the five commands (T068).
- T094 (Phase 10 review): `validate-report` held a status only to its first reason, so a report whose Diverged
  status also held a `BehaviorCheckFailed` after its `RecordDiverged` validated, and `vehicles decide` chose NonExact
  Bepu from it with the step "each of its reasons is RecordDiverged or ResetDiverged", which was false; a Qualified
  status with a Diverged build or reset result validated too. The validator now holds each status to all its reasons
  and results: the reasons in FR-037's row order (`StatusTable.RowOf`, the order `StatusTable.Decide` lists them),
  so the first reason's row, which it already checked, is the first in precedence order over every reason; a
  Qualified status with every build and reset result `Match` (FR-019); every `Diverged` build or reset result with
  its `RecordDiverged` or `ResetDiverged` reason naming the build; and every `NotRun` build whose reason does not start
  `skipped: ` (`StatusTable.SkippedReasonStart`) with its `BuildNotRun`. `StatusTable.Decide` already gives every
  report that shape, and all 28 committed fixture reports keep validating, so no committed file changed; the
  `SelectionRun` reports, which the run validates before writing, keep passing too. contracts/decision-record.md
  step 2's "so every reason is RecordDiverged or ResetDiverged" and the T100a bullet's claim are now true. T089 gains
  six defect rows and T100 `ADivergedStatusWithAFailedCheckIsRefusedAndWritesNothing`.
- T096 (Phase 10 review): contracts/decision-record.md rule step 2 now names the step for a Diverged Bepu with no
  divergence result in the mode (`the report holds no divergence result of bepu in <mode>, so none is within
  bounds`), before any verdict or build step. The code and `BepuWithNoDivergenceResultInTheModeIsNone` have given it
  since Phase 5's second round, but the contract's step sequence would have given the first required build's `has no
  divergence result on <build>` line. The outcome, None, is the same either way.
- T141 (Phase 10 review): spec.md stated slice-2 behavior as current outside its planned section: the Constitution
  Requirements' "Executable and living spec" (the winner's checks on `main`, US1 scenario 14), "Persistence and write
  policy" (the committed decision record), "Performance and evidence" (the benchmarks, FR-023), "Observability" (the
  selection job's files, log, summary and artifacts) and "Autonomous delivery (XIII)" (the decision computed from CI
  evidence and committed by an agent) bullets; the "A fixture engine for the checks" assumption (US1 scenario 14, and
  a native test library as the lock test's own check, where slice 1's is the Roslyn-compiled assembly of
  `ManagedLockCheckTests`); and the US1, US3 and US4 narratives (the winner passing every check, the committed record
  and the CI gate on its streams, and every measurement in one CI job). Each slice-2 clause moved to the planned
  section, under its Constitution Requirements, a new Assumptions subsection or User stories, with a pointer in its
  place, and T196 restores them. What stays current is what slice 1 tests: the zero-allocation and lock tests, the
  `simcore` commands' logging, `vehicles decide` on a validated report, the staleness check, and the report's
  measurement members with each unmeasured candidate's or mode's reason.
- T140 (Phase 10 review): the patch-notes entry's contract list now also names `FormatErrorCode` 13 `EngineMissing`
  (added in the pre-implementation analysis), `StepFaultCode` 3 and 4, and the `dotnet` job's 60-minute
  `timeout-minutes`, and gains an "Assumptions that no longer hold" section for T133a's optimized simulation core in
  every configuration and the first-hit-only coverage settings of both SimCore test projects. T140 was written before
  those changes and had left them out, though other agents rely on the entry to catch up.
