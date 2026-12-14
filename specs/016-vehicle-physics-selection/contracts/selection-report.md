# Contract: Selection report

One selection run writes one JSON report: every candidate's statuses, behavior results, costs, download
sizes, startup times, divergence results and fit-check verdicts, with the runner class and the commit
(spec Key Entities). The `vehicle-selection` job writes it, validates it, shows it in the job log and
summary, and uploads it as the `vehicle-selection` artifact; an agent commits the run's report as
`simcore/vehicles/selection/report.json` beside the decision record made from it (spec, Executable and
living spec). Every number is a measurement on the named runner class and build mode, never a threshold
in CI (Principle VI); the decision reads the numbers, CI never fails on one.

## How the report is produced

`simcore vehicles select run` ([vehicles-cli.md](vehicles-cli.md#vehicles-select-run)) drives the phases
below for each candidate (`bepu`, `jolt`, `rapier`) and for the fixture pair (`fixture`,
`fixture-perturbed`), in this order. A phase that fails records its reason and the run goes on with the
next candidate (FR-021); a phase is skipped only when an earlier phase's status already decides every
mode, and the skipped phases are listed. A server-side phase whose child crashes, cannot be read or runs
past its timeout is that phase's reason, never the run's: its checks are `NotRun` with that reason, and the
candidate gets `BuildNotRun` `{build: "server", reason: "<phase>: <what happened>"}` in every mode, so it is
NotBuilt rather than judged on checks that did not run (tasks.md T078). The zero-allocation evidence (phase 6)
is the exception: it decides no status, so its child's failure is only the evidence's reason (tasks.md T105).

1. **Fit check** (Rapier only, FR-030; [Fit check](#fit-check)). Criterion (c)'s scan is written to
   Rapier's `license` entry, so its blocked components are LicenseNotAllowed reasons too. A Rapier whose
   fit check did not pass all six criteria, or did not run, is NotTested in every mode, and no later phase
   runs for it but, when phase 1 did not run, phase 3's scan in place of criterion (c)'s.
2. **Build outcomes**: the native builds from the `vehicle-engines` artifact's outcome files and each host
   publish's outcome, per target and mode (`Built`, `BuildFailed`, `BuildTimedOut`, with the build, the
   failing step and the last 50 lines), each with its `seconds`. Every `Built` outcome's recorded
   `fingerprint` is compared with the one `simcore vehicles identity --engine <engine>` prints for the
   build's engine, which is its pin file with no `--fault` ([Build outcome files](#build-outcome-files)).
3. **License scan** per target ([license-scan.md](license-scan.md)). Rapier's is criterion (c)'s scan from
   phase 1, not a second scan, unless phase 1 did not run.
4. **Server checks**, in a child process per candidate with the candidate's environment (Bepu's vector
   pin), each check on a fresh engine instance (research R22): US1 scenarios 1 to 7 on the committed
   streams; scenario 8 by `simcore streams verify --engine <engine>` in two more child processes;
   scenario 9 on one engine instance reloaded; scenario 10 at every window start; scenario 11; coverage
   of the generated streams (FR-010).
5. **Lock test** (scenario 12): `simcore vehicles lockcount` in a child process, under `LD_PRELOAD` for a
   native engine, on the instrumented copy for Bepu (research R16).
6. **Zero-allocation evidence**: the managed bytes per 1,000 warmed steps, per candidate (FR-025; the
   gating test is the vehicles test project's): `simcore vehicles allocation --engine <engine>`, with the
   candidate's `--fault`, in a child process with the candidate's environment, one window of 1,000 steps of
   `steady-8` at 30 Hz after 300 warm-up steps on the engine's server build
   ([vehicles-cli.md](vehicles-cli.md#vehicles-commands)), read into `allocation.bytesPer1000Steps` (the count
   scaled to 1,000 steps, rounded up). FR-037 has no allocation row, so this phase never decides a status: a
   step fault (`allocation evidence: steady-8 step <s> faulted: <code> at <path>`), or a child that exits
   otherwise than 0 or 1, cannot be read or runs past 15 minutes (`allocation evidence: <what happened>`),
   makes `allocation` `{bytesPer1000Steps: null, reason}` and nothing else (tasks.md T105).
7. **Agreement per mode**: `simcore agreement prepare --engine`, the required builds' runners, and
   `simcore agreement compare` with that mode's `--require` set.
8. **Windowed runs and divergence** per required build and mode (US5, research R23). Each required build's
   windowed runs are the `<build>/<stream>.windows` files its runner wrote in phase 7: one `IAgreementRunner` run per
   mode and build writes its `.records` and its `.windows`, so this phase starts no runner of its own. For each mode with
   a build whose agreement result is `Match` or `Diverged`, `simcore vehicles divergence --work <work>/<candidate>/agreement
   --require <those builds>` runs in a child process with the candidate's environment and a 15-minute timeout, and its
   `report/divergence.json` is read into `divergence[]`: one result per build and stream of the manifest, which are the
   streams the build compared. A child that exits otherwise than 0 or 1 (a `.windows` file missing or not whole, as a
   build whose windowed run faulted leaves it, or the server's not tiling its stream), runs past its timeout or writes a
   file that cannot be read gives that mode no result, which the decision rule reads as not within bounds, so the mode
   is never NonExact ([decision-record.md](decision-record.md#the-rule-per-mode)); the phase decides no status. It runs
   once the agreement ran, even when the agreement leaves no Qualified mode, and for the candidates and the fixture pair
   only: a status input's entry holds only its statuses (tasks.md T113).
9. **Measurements**: the server benchmarks (one process per candidate) and `lib/measure-vehicles.mjs`
   per mode.
10. **Parallel-phase evidence** (FR-027; research R27), outside every status: Bepu's committed streams
    with `Simulation.Deterministic = true` and a `ThreadDispatcher` of 1 and then 4 threads, through an
    evidence-only factory that the gameplay catalog never builds; Jolt's committed streams on the
    `evidence-threaded` build at 1 and 4 threads; Rapier and the fixture pair not made, each with its
    reason.
11. **Statuses**: FR-037's table, per candidate and mode.

Before phase 1, the run computes the report's `fingerprint` with `InputFingerprint.Compute` over the
repository it runs in, the same computation the staleness check makes
([decision-record.md](decision-record.md#staleness-check)), so `vehicles decide` copies the record's
fingerprint from the report and never reads the repository.

The run also evaluates the fixture engine once per **status input** in `--status-inputs` (default
`simcore/vehicles/fixtures/statuses/`), through the same phase runners as every candidate: child-process server
phases, the real collectors and, from slice 2, `NodeAndPlaywrightRunner`. The inputs are scheduled in the same pool
as the candidates and the fixture pair, `MaxParallelCandidates` at once, each input in its own work folder and
reading no result of the fixture pair, so an input may run before the pair has finished; its lines and its
`fixtureInputs[]` entry come after the candidates' and the fixtures'.
A model-fault input first records the fixture's streams with `streams record --engine fixture --fault
<code>` into its work directory, and its server phases read them. A record that stops at a step fault (exit 1
with 015's `streams record: <stream>: step <n> faulted: <code> at <path>` line) is not a crash: every check
that steps that stream (scenario 8 and 10 step them all) is Fail `StepFaulted` `{stream, step, fault}` and the
others `NotRun`, so the input is Failed as a step fault in the checks makes it (tasks.md T078). An input's agreement phase runs
`flat-accel-30hz` only, because the fixture pair runs every stream through every build. A
stream-fault input (`stale-expected-hash`, `other-identity-stream`) holds no stream bytes: its
`stream-mutation.json`, `{ "base": "flat-accel-30hz", "mutation": "expected-hash", "stepIndex": 14 }` (the
step's expected full hash with its lowest bit flipped) or `{ "base": "flat-accel-30hz", "mutation":
"engine-fingerprint", "fingerprint": "0000000000000000" }`, is applied by `StreamMutation` to a copy of the
fixture's committed streams in the input's folder under `--work`, the trailer rewritten, before its server
phases run. So a revision or identity change, which re-records the committed stream, never leaves a stale
input behind. In an input's `expected.json`, the string `@fixture-identity` stands for the fixture's identity
line, `fixture fixture-1 <fingerprint>`, computed at run time with no fault (`other-identity-stream`'s
`StreamNotComparable` `expected` detail), and `check-fixtures` and the tests replace it before comparing.
The run refuses an input whose mutation changes nothing (a declared fingerprint equal to the fixture's) with
exit 2. Each result goes into `fixtureInputs[]`, which the decision never reads (US2 Independent Test). The folder
holds one input per FR-037 row, named by the fault table's code where it has one, and `none`, the fixture with no
fault, for the table's last row (Qualified): 17 inputs, each with its `expected.json`, `{ "statuses": [ { "mode",
"status", "reasons": [ { "code", "details" } ] } ] }` with one status per mode in mode order (tasks.md T087). The run
skips two of them. The `FitCheckFailed` input is skipped
because the fit check is Rapier's own phase 1. The `TakesLock` input is skipped because no fixture under
the analyzer can take a lock (data-model.md). The committed report shows both rows through Rapier's real
fit check and every candidate's lock test.

*Settled in implementation (tasks.md T095):* an input's files replace the run's. Its `engines/` and `publish/`
folders overlay `--engines` and `--publish` file by file, so `build-failed` and `build-timed-out` each hold the
fixture host's `publish/Fixture/<mode>/outcome.json` for every mode, failed or timed out with its step and 50 lines.
Its `license/<target>.inventory.json` replaces that target's scanned inventory, which the real classifier then
reads: `license-gpl-transitive` holds a server inventory with one `GPL-3.0-only` component. The two NotBuilt rows that
no failed or timed-out outcome file can give are declared in a `build-mutation.json`. `{ "mutation": "unpublished",
"modes": [ … ] }` withholds the fixture host's outcome file of each listed mode, so each mode is `ModeNotProduced`
as an unpublished mode is (`mode-not-produced`, every mode). `{ "mutation": "runner-not-run", "build":
"chromium-worker-aot" }` withholds that build's runner, so the build is `NotRun` and its mode NotBuilt
(`BuildNotRun`, `build-not-run`, `aot` only). An input's agreement phase prepares with `--streams` holding only the
fixture's `flat-accel-30hz` and `--seeds none`, and its folder under `--work` is `<work>/inputs/<input>/`.

*Settled in implementation (tasks.md T095), the phases:*

- **Build outcomes.** A mode with no `<Host>/<mode>/outcome.json` under `--publish` was not published:
  `ModeNotProduced` `{build: "browser-host <mode>", reason: "--publish holds no <Host>/<mode>/outcome.json, so the
  mode was not published"}`, and its `builds[]` entry is `BuildNotRun` with that reason. The host is the engine's
  name capitalised (`Fixture`, `Bepu`, `Jolt`). A native engine (Jolt, Rapier) with no `<engine>/outcomes.json`
  under `--engines` has its `server` build `BuildNotRun`.
- **License.** The server target's outputs are `<engines>/<engine>/server/` when it holds a deps file, and the
  browser target's `<publish>/<Host>/interp-prebuilt/` when it holds the assets file and the boot manifest, wherever
  `--engines` and `--publish` lie: the scan writes its runtime-pack origins from `<inputs>`
  ([license-scan.md](license-scan.md#inventory)). A target with no outputs adds no component, so its result is Pass
  with 0 components. A scan that cannot run is `BuildNotRun` naming the target, with the reason `license scan: <what
  happened>`, in every mode, and that target's `license` member is null, so the decision never reads a result that was
  not made.
- **Skipping.** The license scan always runs, since each target's result is a member the report needs. The
  server-side phases, as one group, are skipped when the build outcomes and the license already decide every mode,
  and the agreement phase when the phases before it do. A skipped check is `NotRun` with the reason `skipped:
  <status> decides every mode` (with modes of several statuses, `skipped: NotBuilt and Failed decide every mode`).
- **Agreement.** `agreement prepare --engine <engine>` writes `<work>/<candidate>/agreement`, with the candidate's
  browser fault as `--fault`. Then each required build runs through the `IAgreementRunner`, given the candidate's
  environment as every child of the candidate is, except the builds of a mode whose host publish did not build: each
  of those is `NotRun`, naming why, which is `BuildNotRun`. Until slice 2's Node and Playwright runner, `vehicles
  select run`'s runner is the child-process one: `simcore agreement run-build --work <dir> --build <build>` (the
  in-process runner in a child, [vehicles-cli.md](vehicles-cli.md#vehicles-select-run)) with the candidate's
  environment, so Bepu's builds step under its vector pin whatever environment the run itself has, once per work
  directory, its files copied to each later build. A child that fails makes the builds of its work directory `NotRun`
  with its last message. Then `agreement compare --require <the builds that ran>`
  runs, read back from `report/agreement.json`. A build whose records diverged is `Diverged`, with its first
  divergence and the fields its divergence report lists. One whose windows diverged after a restart has a `Diverged`
  reset result. One whose comparison names no stream, because its cross-build tables differed, is `Diverged` on the
  stream `tables` at step 0, with the tables' first mismatch as its one field. A failed prepare or compare child
  makes the builds it covers `NotRun` with its reason. Each build that ran compared the manifest's named and generated
  streams.
- **Identity and evidence.** A candidate whose pin file is not committed (Jolt in slice 1) has `identity.release`
  and `identity.fingerprint` null, as its `fingerprint.engines[]` entry is. Until tasks.md T183a adds the evidence
  run, `parallelEvidence` is `made: false` with the reason `the parallel-phase evidence run is not built yet`.
  `documented` follows research R27, before T183a and after it: true for Rapier, with its citation, and false for
  Bepu, Jolt and the fixture (Bepu documents determinism with threads and Jolt's `Docs/Architecture.md`, Deterministic
  Simulation, determinism across platforms, neither of them independence from the thread count); the evidence run
  sets `made`, `threads` and `sameHashes`, never `documented`.
  Bepu's `vectorPin` is its pin file's `vectorPin` followed by `: every vector in the server process is 128 bits wide,
  the core's and every other library's included (research R8)`.

### Build outcome files

`src/MmoEngine.SimCore.Vehicles.Jolt/native/build.sh --out <dir> --fingerprint <fingerprint>` writes
`<dir>/<engine>/outcomes.json`, one entry per native build, and `tools/vehicles/ci/publish-host.sh <host>
<mode> <dir> --fingerprint <fingerprint>` writes `<dir>/<host>/<mode>/outcome.json`, one entry. The caller
passes the third field of `simcore vehicles identity --engine <engine>`. `Core`, 015's host, takes no
`--fingerprint` and records `null`, because it is the download baseline and no candidate's build.

```json
{ "build": "server", "outcome": "Built", "step": null, "lastLines": [], "seconds": 41.2,
  "fingerprint": "c0ffee0123456789", "compiler": "Ubuntu clang version 18.1.3 (1ubuntu1)" }
```

The run copies an entry's `step` and `lastLines` into its reasons as the report may hold them (What `validate-report`
checks: no absolute path and no clock time in any string): `--work`, `--engines`, `--publish`, `--status-inputs`, NuGet's
packages folder and the repository are written as `<work>`, `<engines>`, `<publish>`, `<status-inputs>`, `<nuget>` and
`<repository>`; any other absolute path, as far as the next space, quote, bracket, colon, comma or semicolon, as
`<path>`; and any clock time as `<time>` (`/build/agent-7/src/Host/Program.cs(3,1): error CS1002: ; expected` as
`<path>(3,1): error CS1002: ; expected`, `Time Elapsed 00:00:41.23` as `Time Elapsed <time>`). The lines keep their
number (at most 50) and order, and the outcome files keep the raw lines. Every reason the run builds from a child's
output or an exception's message is written the same way (`ReportText.Scrub`).

`seconds` is the build's wall time, from its first step to its last. `compiler` is the first line of
`clang --version`, on the native `server` and `evidence-threaded` builds only. `build.sh` fails such a
build at step `compiler` when that line does not contain the pin file's `toolchains.nativeCompiler`, and
its `lastLines` name both versions (research R19). An entry's `build` is the name a reason gives it: a native entry its build's (`server`, `browser-module`, `evidence-threaded`), a host's `browser-host <mode>`; the report's `builds[]` entry is `{target, mode, outcome, seconds}` with its target and mode from the file's place (`mode` null for a native build). The selection compares only `Built` outcomes. Every
fixture build, `fixture-perturbed`'s and the status inputs' included, is checked against `fixture`'s
identity, because a fault enters only at run time. A status input that replaces outcome files holds
failed or timed-out ones only. A `Built` outcome whose `fingerprint` differs, or is missing, is recorded
as `BuildFailed` with step `fingerprint` and `lastLines` `["recorded <fingerprint or none>; the pin
file's is <fingerprint>"]`. That is FR-037's failed-build row, so the build's modes are NotBuilt and an
artifact built from other inputs, a stale cache hit for example, is never evaluated under the pinned
identity.

## Example (abridged)

```json
{
  "formatVersion": 1,
  "runnerClass": "gha-ubuntu-latest-x64",
  "commit": "0123456789abcdef0123456789abcdef01234567",
  "ciRun": "45066104551",
  "vehicleRulesRevision": 1,
  "selectionConfigFingerprint": "3c1f0e9a7b2d4856",
  "vehicleConfigFingerprint": "9a0b1c2d3e4f5061",
  "tieBand": 0.1,
  "modes": ["interp-prebuilt", "interp-relinked", "aot"],
  "fingerprint": {
    "engines": [ { "engine": "bepu", "fingerprint": "…" }, { "engine": "jolt", "fingerprint": "c0ffee0123456789" }, { "engine": "rapier", "fingerprint": "…" } ],
    "vehicleRulesRevision": 1,
    "vehicleConfig": "9a0b1c2d3e4f5061",
    "selectionConfig": "3c1f0e9a7b2d4856",
    "streams": [ { "path": "simcore/vehicles/streams/jolt/flat-accel-30hz.mmrs", "checksum": "…" } ]
  },
  "candidates": [
    {
      "candidate": "jolt",
      "identity": { "engine": "jolt", "release": "v5.7.0", "fingerprint": "c0ffee0123456789" },
      "fitCheck": null,
      "builds": [
        { "target": "server", "mode": null, "outcome": "Built", "seconds": 41.2 },
        { "target": "browser-module", "mode": null, "outcome": "Built", "seconds": 38.0 },
        { "target": "browser-host", "mode": "aot", "outcome": "Built", "seconds": 71.5 }
      ],
      "license": {
        "server": { "verdict": "Pass", "blocked": [],
          "boundary": [ { "component": "libstdc++6", "expression": "GPL-3.0-or-later WITH GCC-exception-3.1", "evidence": "mapped by the core-only server process" } ],
          "componentCount": 440 },
        "browser": { "verdict": "Pass", "blocked": [], "boundary": [], "componentCount": 211 }
      },
      "checks": [
        { "scenario": "US1.1", "stream": "flat-accel-30hz", "verdict": "Pass",
          "measured": { "fractionOfTopSpeed": 0.998, "overshootFraction": 0.0, "maxTiltDeg": 1.4 },
          "bounds": { "minFractionOfTopSpeed": 0.95, "maxOvershootFraction": 0.02, "maxTiltDeg": 10 } }
      ],
      "lock": { "verdict": "Pass", "counted": [], "linkedLockSymbols": [], "nativeAllocations": 0 },
      "allocation": { "bytesPer1000Steps": 0 },
      "coverage": { "verdict": "Pass", "misses": [] },
      "statuses": [
        {
          "mode": "interp-prebuilt", "status": "Qualified", "reasons": [],
          "builds": [
            { "build": "node-interp", "result": "Match", "streams": { "named": 14, "generated": 50 } },
            { "build": "node-interp-nojit", "result": "Match", "streams": { "named": 14, "generated": 50 } },
            { "build": "chromium-worker", "result": "Match", "streams": { "named": 14, "generated": 50 } }
          ],
          "reset": [ { "build": "chromium-worker", "result": "Match" } ]
        }
      ],
      "divergence": [
        { "mode": "interp-prebuilt", "build": "chromium-worker", "stream": "vseed-001", "windowSteps": 10,
          "position": { "max": 0.0, "p99": 0.0, "step": null, "vehicle": null },
          "orientation": { "max": 0.0, "p99": 0.0, "step": null, "vehicle": null },
          "linearVelocity": { "max": 0.0, "p99": 0.0, "step": null, "vehicle": null },
          "verdict": "WithinBounds" }
      ],
      "server": {
        "label": "measurement",
        "vehicleCounts": [
          { "vehicles": 1, "worldStep": { "meanNs": 9800, "p99Ns": 14100 }, "vehicleStep": { "meanNs": 9800, "p99Ns": 14100 } }
        ]
      },
      "serverReason": null,
      "browser": [
        {
          "mode": "interp-prebuilt", "produced": true, "reason": null,
          "download": { "rawBytes": 1612034, "brotliBytes": 402113, "gzipBytes": 530982 },
          "startup": { "coldStarts": 10, "totalMs": { "median": 210.4, "p90": 233.1 } },
          "stepCost": [
            { "runtime": "chromium-worker", "vehicles": 1, "meanMicros": 41.250, "p99Micros": 77.500 },
            { "runtime": "node", "vehicles": 1, "meanMicros": 36.875, "p99Micros": 70.125 }
          ]
        }
      ],
      "parallelEvidence": { "documented": false, "citation": null, "made": true, "threads": [1, 4], "sameHashes": true },
      "vectorPin": null
    }
  ],
  "fixtures": [ ],
  "fixtureInputs": [
    { "input": "license-gpl-transitive", "statuses": [ { "mode": "interp-prebuilt", "status": "LicenseBlocked", "reasons": [ { "code": "LicenseNotAllowed", "details": { "component": "…", "version": "…", "expression": "GPL-3.0-only" } } ],
      "builds": [ { "build": "node-interp", "result": "NotRun", "reason": "skipped: LicenseBlocked decides every mode", "streams": { "named": 0, "generated": 0 } } ], "reset": [ ] } ] }
  ]
}
```

The numbers above are placeholders that show the shape, not results. Jolt's `parallelEvidence` shows the shape after
tasks.md T183a's run (`made`, `threads` and `sameHashes`); its `documented` is research R27's, as before that run.

## Fields

| Field | Rule |
| --- | --- |
| `formatVersion` | 1 |
| `runnerClass` | `MMO_RUNNER_CLASS`; the run refuses to start without it (exit 2) |
| `commit`, `ciRun` | `GITHUB_SHA` and `GITHUB_RUN_ID`, or `local` for both outside CI |
| `tieBand` | the selection configuration's `decision.tieBand` when the run started, a number from 0 to 1, read as `System.Decimal`: the band `vehicles decide` applies, so the decision reads it from the report and never from the repository ([decision-record.md](decision-record.md#the-rule-per-mode)) |
| `modes` | exactly the three modes, in this order |
| `candidates` | exactly `bepu`, `jolt`, `rapier`, in this order (the order Bepu, Jolt, Rapier of FR-026) |
| `fixtures` | exactly `fixture` and `fixture-perturbed`, the same shape as a candidate |
| `fingerprint` | the decision record's fingerprint inputs as they were when the run started, computed by `InputFingerprint.Compute` over the repository: `engines` (`bepu`, `jolt`, `rapier`, each its `EngineIdentityFingerprint`), `vehicleRulesRevision`, `vehicleConfig`, `selectionConfig`, and `streams`, every `simcore/vehicles/streams/*/*.mmrs` by path with its trailer checksum, in path order. An engine whose pin file is not committed has a null fingerprint. Its `vehicleRulesRevision`, `vehicleConfig` and `selectionConfig` equal the top-level `vehicleRulesRevision`, `vehicleConfigFingerprint` and `selectionConfigFingerprint`, and each engine's equals that candidate's `identity.fingerprint`. The record copies it ([decision-record.md](decision-record.md#record)) |
| `identity` | from the candidate's pin file (`release` and `fingerprint` null when it is not committed); every `Built` artifact's recorded fingerprint must equal its engine's, else the build is `BuildFailed` at step `fingerprint` ([Build outcome files](#build-outcome-files)) |
| `fitCheck` | null except for Rapier: `{ order: ["c","b","d","f","a","e"], criteria: { "a": {verdict, notEvaluated, evidence}, … } }` |
| `builds[]` | phase 2's outcomes: one per target (`server`, `browser-module` for native engines, `browser-host` per mode), with `outcome` and `seconds` from its outcome file (`BuildFailed` for a fingerprint mismatch); a build that did not run is `BuildNotRun` with its reason and `seconds` null. Empty for an entry phase 2 did not run for: a Rapier whose fit check failed or did not run, since phase 1 decides every mode before phase 2 and a `BuildNotRun` entry would add a reason beside its `FitCheckFailed` ones, and every entry of a run whose phases leave out phase 2 (tasks.md T119) |
| `license` | per target (`server`, `browser`), the shape of [license-scan.md](license-scan.md#output): `verdict`, `blocked[]` items `{component, version, expression, reason}`, `boundary[]` items `{component, expression, evidence}` (every boundary component the target's builds use, listed, never only counted; research R18) and `componentCount`; or null for a target whose scan could not run, only beside a `BuildNotRun` reason `{build: <target>, reason: "license scan: …"}` in every mode; for Rapier, criterion (c)'s scan of both targets, written by the fit check when phase 1 ran, otherwise phase 3's scan of its build outputs ([Fit check](#fit-check)) |
| `checks[]` | exactly one per US1 scenario 1 to 12, in scenario order (`US1.1` to `US1.12`). A check that ran has `verdict` `Pass` or `Fail`, the stream, the measured values and the bounds ([Check values](#check-values)); a check that did not run has `verdict` `NotRun` and its `reason`, for example a candidate NotTested or NotBuilt in every mode |
| `allocation` | phase 6's zero-allocation evidence (FR-025): `{bytesPer1000Steps}`, the count of `simcore vehicles allocation`'s window scaled to 1,000 steps and rounded up, at least 0; `{bytesPer1000Steps: null, reason}` when the evidence run failed, `reason` `allocation evidence: <what happened>`; null when phase 6 did not run, because the run did not select it or because the server-side phases were skipped (an earlier status decides every mode, as the checks' `skipped: <status> decides every mode` reason says). It decides no status: FR-037 has no allocation row (phase 6; tasks.md T105) |
| `coverage` | the generated streams' coverage check (FR-010; `CoverageCheck`, named `coverage` among the server checks' results, after US1 scenarios 1 to 11): `verdict` and `misses[]`, each `{seed, condition}`, in seed order, a seed's `every vehicle travels at least 50 m` before its `at least one vehicle contact event`, and last, when no seed of the run has a vehicle with all four wheels out of contact, `at least one seed has a vehicle with all four wheels out of contact` naming the last seed evaluated; a `Fail` with a miss is `CoverageNotMet` with the first miss's seed and condition (tasks.md T083), and a step that faults while a seed's stream is generated is `StepFaulted` `{stream, step, fault}` naming that `vseed-<nnn>` (the first faulting seed in order), with no miss; null for a candidate whose checks did not run |
| `statuses[]` | one per mode: the status (FR-037), every reason `{code, details}`, one result per required build of the mode (`Match`, `Diverged` or `NotRun`, a `NotRun` with its `reason`) with the streams compared on that build (`streams: {named, generated}`, both 0 for `NotRun`; SC-001), and the browser reset result per required build |
| `divergence[]` | per mode, required build and stream: maxima, p99s, their step and vehicle, the window in steps, and the verdict; one result for each stream the build compared (its `streams.named` plus `streams.generated`), since the decision rule's NonExact branch requires a result for every stream compared on every required build. Each entry is `vehicles divergence`'s ([vehicles-cli.md](vehicles-cli.md#vehicles-commands)), in mode order, then the mode's required builds in order, then the manifest's stream order. A mode whose divergence child failed has no result, and the array is empty for an entry whose agreement did not run (phase 8) |
| `server` | the benchmarks at 1, 16, 64 and 256 vehicles, `label: "measurement"`; Bepu's carries `vectorPin`; null for a candidate or fixture whose benchmarks did not run (Rapier NotTested, or every mode decided before the measurement phase), beside its `serverReason` |
| `serverReason` | why `server` is null, so a candidate whose benchmarks did not run is named with the reason (US4 scenario 5, FR-024): a non-blank string beside a null `server`, for example `skipped: <status> decides every mode`, the measurement phase's reason for a benchmark run that failed, or `the measurement phase gave no server result` when the run names none; null beside a measured one |
| `browser[]` | per mode: `produced` and its `reason`; download added (raw, Brotli, gzip); startup over 10 cold starts; step cost in `node` and `chromium-worker` at 1, 16 and 64 vehicles, `meanMicros` and `p99Micros` with three decimals; a produced mode's `reason` is null; an unmeasured mode is `produced` false with its `reason`, `download` and `startup` null and `stepCost` empty (or null); every member is present in both; a mode the run has no measurement of is unmeasured with `the measurement phase gave no result for this mode`. Until tasks.md T170 adds the measurement phase, `select run` writes `server` null and every mode unmeasured with `the measurement phase is not built yet`, or with `skipped: <status> decides every mode` when the phases before it, 2 to 7, decide every mode: the build outcomes, the license and the server-side phases before the agreement, or the agreement once it ran (a candidate it leaves with no Qualified mode has no cost the decision reads; the windowed runs still run, since a Diverged Bepu's divergence is the NonExact branch's input). That reason is the `serverReason` too |
| `parallelEvidence` | FR-027's evidence, for every candidate and fixture: `documented` (with its `citation`), `made`, and when made `threads` [1, 4] and `sameHashes`, else the `reason` it was not made; the record copies it into `evidence.parallelPhases` |
| `vectorPin` | Bepu only: the setting from its pin file and its server-wide effect (research R8); null for every other candidate and the fixtures; the record copies it into `evidence.bepuVectorPin` |
| `fixtureInputs[]` | one per status input the run evaluated, in name order: `{input, statuses}`, `statuses` shaped as a candidate's; empty when the run was given none. `vehicles select check-fixtures` compares each with its input's `expected.json`; the decision never reads it |

Reason details, per code (FR-037): `FitCheckFailed` `{criterion}`; `BuildFailed`/`BuildTimedOut`
`{build, step, lastLines}`; `ModeNotProduced`/`BuildNotRun` `{build, reason}`; `LicenseNotAllowed`
`{component, version, expression}`; `BehaviorCheckFailed` `{scenario, measured, bound}`;
`ServerNotReproducible` `{stream, step}`; `ResetNotEquivalent` `{stream, restartStep, firstDifferingStep}`;
`RejectionNotNeutral` `{stream, step}`; `TakesLock` `{function}`; `StepFaulted` `{stream, step, fault}`;
`StreamNotComparable` `{stream, found, expected}`; `CoverageNotMet` `{seed, condition}`; `RecordDiverged`
`{build, stream, step, fields}`; `ResetDiverged` `{build, stream, restartStep, firstDifferingStep}`.

### Check values

Each `checks[]` entry's `measured` and `bounds` use these names, which `vehicles checks` prints too
([vehicles-cli.md](vehicles-cli.md#vehicles-commands)); every bound is its configured value:

| Scenario | Measured | Bounds |
| --- | --- | --- |
| US1.1 | `fractionOfTopSpeed` (at least), `overshootFraction` (at most), `maxTiltDeg` (at most), `wheelsInContact` (the fewest after the first second, at least) | `minFractionOfTopSpeed`, `maxOvershootFraction`, `maxTiltDeg`, `minWheelsInContact` (4) |
| US1.2 | `distanceFraction` (at most), `speedAtRest` (below), `maxTiltDeg` (at most) | `maxDistanceFraction`, `restSpeed`, `maxTiltDeg` |
| US1.3 | `headingChangeDeg` (at least), `headingReversals`, `maxSpeedError`, `radiusError` (at most) | `minHeadingChangeDeg` (360), `maxHeadingReversals` (0), `speedBand`, `maxRadiusError` |
| US1.4 | `maxPenetration`, `finalTiltDeg` (at most) | `contactTolerance`, `maxTiltDeg` |
| US1.5 | `lipAirborneOffsetSteps`, `landingPenetration`, `settleSteps` (at most); `landingPastLipMetres` (above 0); `airbornePhases`, `landings` (at least) | `lipAirborneWithinSteps`, `contactTolerance`, `maxSettleSteps` (⌈`settleSeconds` × rate⌉), `minAirbornePhases` (1), `minLandings` (1) |
| US1.6 | `contactEventOffsetSteps` (exactly), `maxPenetration`, `closingSpeedFraction` (at most), `contactPairs` (at least) | `contactEventOffsetSteps` (0), `contactTolerance`, `maxClosingSpeedFraction`, `minContactPairs` (1) |
| US1.7 | `maxPastFarFace` (at most) | `maxPastFarFace` (0) |
| US1.8 to US1.11 | `differingSteps` (at most); US1.8 also `processes`, the child `streams verify` runs (2) | `maxDifferingSteps` (0) |
| US1.12 | `lockCalls` (at most), over the lock test's counted window of `steady-8`, the entry's `stream` | `maxLockCalls` (0) |
| `coverage` | `seeds` (the seeds evaluated), `shortestPathMetres` (the shortest path of any vehicle of any seed, at least), `fewestContactEvents` (the fewest vehicle contact events of any seed, at least), `airborneSeeds` (the seeds with a vehicle whose four wheels are out of contact, at least); these are `vehicles checks`' line and `--json` entry, while the report's `coverage` member carries the verdict and the misses | `minPathMetres` (50), `minContactEvents` (1), `minAirborneSeeds` (1), FR-010's, not configured |

A measured value a failed check could not reach is left out: US1.5's offset, landing and settling values when the
vehicle never leaves the ramp airborne (`airbornePhases` 0) or never lands (`landings` 0), and every value of a check
whose step faulted (`StepFaulted`) or whose stream is not comparable (`StreamNotComparable`). `airbornePhases`,
`landings` and `contactPairs` count what the scenario needs to happen at all (an airborne run after the lip, a landing
after it, a pair of vehicles that meet), so a run in which it never happens fails on its own clause (`no airborne
phase`, `no landing`, `no contact`) rather than passing vacuously. US1.6's `closingSpeedFraction` is measured on the
two-vehicle collision streams only, and is 0 for `pile-up` (plan.md, the T072 decision). US1.12's `TakesLock`
failure adds one reason per counted site, each `{function}` naming `<member> in <method>` (tasks.md T078).

## Statuses

`StatusTable.Decide(candidateResult, mode)` applies FR-037's table: every condition that holds adds its
reason, and the status is the first of NotTested, NotBuilt, LicenseBlocked, Failed, Diverged in that
order, else Qualified. A server-side condition (fit check, license, US1 checks, coverage, reproducibility,
server reset, lock, step faults) holds in every mode; a build, agreement or browser-reset condition holds
only in its mode. A required build that did not run is `NotRun` and makes the mode NotBuilt
(`BuildNotRun`), except when the agreement phase was skipped because an earlier status already decided
every mode: then each result is `NotRun` with the reason `skipped: <status> decides every mode` and
adds no reason, so a LicenseBlocked or Failed candidate keeps its status (US2 scenario 10).

## Measurements

- **Server** (FR-023): `benchmarks/MmoEngine.SimCore.Vehicles.Benchmarks`, BenchmarkDotNet 0.15.8,
  run once per candidate in its own process (`--engine <engine>`); a world step of n vehicles in the
  arena, every vehicle driving seeded commands; `vehicleStep` is the world step divided by n.
- **Browser** (FR-024), by `tools/agreement/lib/measure-vehicles.mjs` with 015's method
  ([measurement-report.md](../../015-shared-simulation-core/contracts/measurement-report.md#how-each-number-is-measured)):
  download from the boot manifest plus the host's `engine/` files and their `.br` and `.gz` siblings,
  minus 015's `MmoEngine.SimCore.Wasm` download in the same mode; 10 cold starts to the first committed
  vehicle step, each checked against the server's first record of `flat-accel-30hz`; step cost over
  3,008 timed steps after 512 warm-up steps in 16-command batches, in worlds of 1, 16 and 64 vehicles
  (vehicle 0 driven, the others parked).
- A mode or candidate that could not be measured has `produced: false` and its reason (FR-024).

## Fit check

`FitCheck.Evaluate` (`src/MmoEngine.SimCore.Vehicles.Selection/FitCheck/`) runs the criteria in the
order c, b, d, f, a, e (research R12). Each criterion's verdict is `pass` or `fail`, with `notEvaluated`
true when it was not evaluated, and its evidence or, when not evaluated, its reason. A criterion is not
evaluated when it could not be evaluated without linking a component (c) rejected ((a) and (e) after (c)
fails), when its evidence was not collected ((a) or (e) with (c) passing and no evidence in the input), or
when phase 1 did not run (below); a criterion not evaluated is always a fail, never a pass:

| Criterion | Evaluated by |
| --- | --- |
| (c) | the license scan of the Rapier manifest's `cargo metadata` for both targets |
| (b) | the manifest, read as the TOML subset a dependency entry uses: an exact `=MAJOR.MINOR.PATCH` version, `enhanced-determinism` on, `simd8` off (and no other `simd` feature, since the pin file's identity says `simd=off`), with `rapier3d` required in `[dependencies]` alone (not also under a `[target.…]`, `[dev-dependencies]`, `[build-dependencies]` or `[workspace]` dependency table, whose features Cargo would unify with it) and no feature of the manifest's own `[features]` table turning on a SIMD feature of `rapier3d` (`rapier3d/simd…`); strings read in both TOML styles, basic (`"…"`, escapes read) and literal (`'…'`), and arrays and inline tables member by member, so a string's quotes, brackets, braces and `#` are its own text; what it cannot read fails (b), never passes: an unreadable header, a string that is unterminated or holds an escape TOML does not have, a multi-line string (three quotes of either style), and a `rapier3d` entry, feature list or `[features]` value that is not the shape Cargo reads; no `[patch]` or `[replace]` in any TOML spelling (spaced, quoted or escaped headers, or dotted keys at the root), nor in the crate folder's own Cargo config (`.cargo/config.toml` or `.cargo/config`, which may also not replace a source or set `paths`), nor through a build command's `--config`; a `Cargo.lock` with a checksum per crate, every crate but the crate itself (a path crate has none); and every build command with `--locked` (or `--frozen`, which implies it): any word of a `.sh` build script in the crate folder outside `target/` naming cargo, `$CARGO` included, wherever it stands in a command, its comments dropped and continued lines joined, counts unless it only prints cargo's version or help. With no build script holding such a command, as while the crate is manifest-only in slice 1 (research R12), the lock rule has nothing to check: (b) is decided by the rest, and its evidence says `no cargo command in a build script of the crate, so none to lock` (tasks.md T119) |
| (d) | `IsolationCriterion`'s static check, the one `RapierIsolationTests` holds (no file of the scenarios, formats, runners, `IVehicleEngine` or the other adapters references Rapier's library, namespace or adapter types; the runners include the selection's own `src/MmoEngine.SimCore.Vehicles.Selection/Orchestration/AgreementRunner.cs`, while the hosts that name every engine are not shared files: the server project's project file, which references every adapter (tasks.md T006), its `EngineCatalog`, and the rest of the selection project, whose fit check reads Rapier's adapter and crate), and the adapter's committed project and declarations, read rather than compiled, since the selection has no compiler: its project references the core and, as an analyzer only, the determinism analyzer, with no package or other assembly, and `RapierEngine` and `RapierEngineFactory` declare `IVehicleEngine` and `IVehicleEngineFactory`, read in the adapter's code alone, its comments and string and character literals blanked: each type declared exactly once, as a class whose base list holds the interface as an entry of its own (bare or qualified with `MmoEngine.SimCore.Vehicles`, not a type argument of another entry), and no adapter file declaring a type or `using` alias named `IVehicleEngine` or `IVehicleEngineFactory`, which would hide the core's (with none, a bare name binds to the core's interface, since the adapter's namespace sits inside `MmoEngine.SimCore.Vehicles` and its project compiles against the core alone). The build and `RapierIsolationTests.TheRapierAdapterCompilesAgainstIVehicleEngine` compile it (tasks.md T119) |
| (f) | the non-blank lines of `src/MmoEngine.SimCore.Vehicles.Rapier/**` (C#, Rust, scripts, glue), at most 1,500; when no Rust file holds a non-blank line, as for the manifest-only crate of slice 1, the evidence ends `; the shim is not written` (research R12) |
| (a) | the shim building against the crates.io API with no patch, with every `IVehicleEngine` operation exported |
| (e) | each build within 15 minutes, and `flat-accel-30hz` run to completion on the server build and the `interp-prebuilt` browser build |

Rapier is a full candidate only when all six pass. Otherwise it is NotTested (`FitCheckFailed`) in every
mode, with every failed criterion listed and the first one in the order as the status's criterion. A
criterion not evaluated is a fail, so a fit check that did not run (below) passed none of the six.
When phase 1 runs, criterion (c)'s scan of both targets is Rapier's `license` entry, so each component it blocks also adds a
`LicenseNotAllowed` reason, and the decision record lists it in `amendmentCandidates` (FR-031). The
committed fit-check fixtures in `simcore/vehicles/fixtures/fitcheck/` (one failing per criterion, one all
passing) drive the orchestration in tests (US6 scenarios 2 and 3); with all passing, the orchestrator's
plan schedules Rapier for every phase Bepu and Jolt get, and its report entry has their shape.

Phase 1 reads the fit-check input that `SelectionRunOptions.FitCheckInput` names (a fixture in tests,
`vehicles fitcheck`'s output from tasks.md T175): `{"order", "criteria", "license"}`, where `order` and
`criteria` are this report's `fitCheck` member and `license` is criterion (c)'s scan as `server` and
`browser`, each in [license-scan.md](license-scan.md#output)'s output shape. The orchestration takes the
verdicts as given. An input that cannot be read, or is not that shape (the order not c, b, d, f, a, e,
criteria other than a to f, a verdict other than `pass` or `fail`, a criterion not evaluated that
passes, blank evidence, a member outside that shape, a target that is not a license result, or criterion
(c) not `fail` exactly when a `license` target is `Blocked`, since `license` is (c)'s scan), stops the
run before its first phase (exit 2), with the line `vehicles select run: the fit-check input <path> cannot
be read: <problem>` on stderr; a path the file system cannot open (empty, or holding a NUL) is such an input,
and each control character of the path and problem is written `\uXXXX`, so the refusal stays one line.
With no input, or with phase 1 left out of the run's phases, phase 1 does not run: Rapier's `fitCheck`
holds each criterion as `fail`, `notEvaluated` true, with why. That fit check passed none of the six, so
Rapier is NotTested in every mode with the six `FitCheckFailed` reasons in the order, criterion c the
status's (FR-030). No criterion (c) scan stands in for phase 3, so its `license` is
phase 3's scan of its build outputs when the run has phase 3; nothing else runs for it (tasks.md T119).
`fail-<x>.json` fails exactly criterion x and passes the other five, so `fail-c.json`'s
(a) and (e) pass, and only `fail-c.json`'s `license` blocks a component (`foldhash` `0.2.0` `Zlib` on both
targets). `SelectionRunResult.Plan` is one entry per candidate, made after phase 1 and before phase 2 and
derived from the run's phases by the rules the phases follow; a Rapier whose fit check failed plans phase
1 alone, and one whose phase 1 did not run the run's phases 1 and 3. Slice 1 checks the plan's scenario and
agreement halves against the children and agreement runner calls the run makes; its measurements have no
run to check until the measurement phase exists (tasks.md T170, T168a). `FitCheckOrchestrationTests`'
remarks give the plan's members and rules (tasks.md T114, T115, T119).

## What `validate-report` checks

`simcore vehicles select validate-report <file>` prints one `path: problem` line per problem and exits
0 valid, 1 invalid, 2 unreadable, with 015's `measure validate-report` conventions (strict UTF-8, one line
per problem, a bounded read through `BoundedRead.ReadAtMost`), except that the limit is 16 MiB, because a
report with every divergence result is larger than a measurement report. It checks:

- every field above present with its type and unit, and every enumerated value known;
- exactly the three candidates and the two fixtures, each with exactly one status per mode;
- each status's required builds exactly the mode's (FR-018), each with one result;
- each status consistent with all its reasons and results under the table's order: the reasons in FR-037's row
  order, the order `StatusTable.Decide` lists them (a row's codes in the order the table names them;
  `candidates[0].statuses[0].reasons[1].code: is BehaviorCheckFailed, which FR-037's table lists before RecordDiverged
  (reasons[0]); reasons are in the table's row order`), and the status the first reason's row gives, which is then the
  first in precedence order over every reason (`… .status: is "Failed"; its first reason RecordDiverged gives
  Diverged`); a Qualified status with no reason and every `builds[]` and `reset[]` result `Match`, FR-019
  (`… .builds[2].result: is "Diverged"; must be Match when the status is Qualified (FR-019)`); every `Diverged` build
  result with a `RecordDiverged` reason whose `details.build` is that build, and every `Diverged` reset result with a
  `ResetDiverged` one (`… .builds[2]: is Diverged, but no RecordDiverged reason names build "chromium-worker"`); and
  every `NotRun` build result whose `reason` does not start `skipped: ` with a `BuildNotRun` reason naming its build
  (`… .builds[1]: is NotRun and not skipped, but no BuildNotRun reason names build "chromium-worker-aot"`);
- every measurement labelled with the runner class, the build mode and the engine identity; a missing
  measurement has a reason (US4 scenario 5; tasks.md T104 settles the lines, T106 adds the rules): `server` is
  present, null or an object; one that is not null has `label: "measurement"`, a benchmark at each of 1, 16, 64 and
  256 vehicles and no other count, each once
  (`candidates[i].server.vehicleCounts: has no benchmark at 1 vehicle`, `… at 16 vehicles`), each benchmark's
  `worldStep` and `vehicleStep` `meanNs` and `p99Ns` at least 0, and Bepu's its `vectorPin`
  (`candidates[0].server.vectorPin: is required for bepu`; absent or null for every other entry); `serverReason` is
  present, a non-blank string beside a null `server` (`candidates[i].serverReason: is required when server is null`)
  and null beside a measured one (`candidates[i].serverReason: must be null when server is measured`); `browser[]` is
  present (`candidates[i].browser: is required`, `fixtures[i].browser: is required`), with an entry for every mode,
  once each and in mode order
  (`candidates[i].browser: has no aot entry`, one line per mode missing), each with its `mode` and `produced`;
  a produced mode has a `reason` member that is null (`candidates[i].browser[j].reason: is required`,
  `candidates[i].browser[j].reason: must be null when produced is true`), its `download` and `startup`
  (`candidates[i].browser[j].download: is required when produced is true`), the download's `rawBytes`, `brotliBytes` and `gzipBytes` (`… .download.gzipBytes: is required`), startup's
  `coldStarts` exactly 10 (`… .startup.coldStarts: is required`, `… .startup.coldStarts: is 9; must be 10`), and a
  `stepCost[]` entry for each runtime and vehicle count (`candidates[i].browser[j].stepCost: has no node cost at
  16 vehicles`, one line per runtime and count missing; no other runtime or count, each once); an unmeasured mode
  (`produced` false) has its `reason` (`candidates[i].browser[j].reason: is required when produced is false`), a
  `download` and `startup` present and null and a `stepCost` present and empty or null (`… .download: is required`
  for a missing member, `… .download: must be null when produced is false`, `… .stepCost: must be empty or null when
  produced is false`). So every candidate and fixture holds each measurement or names why it does not (tasks.md
  T106, Phase 6 review);
- every reason's details present for its code;
- every `license` target with `verdict`, `blocked[]`, `boundary[]` and `componentCount`
  (`candidates[i].license.server: missing boundary`), or null when every mode's status has a `BuildNotRun` reason
  whose `build` is that target and whose `reason` starts `license scan: ` (`candidates[i].license.server: is null,
  but not every mode has a BuildNotRun reason with build "server" and a reason starting "license scan: "`);
- the fit check present for Rapier with six criteria, and Rapier's statuses agreeing with it (FR-030): when a
  criterion fails, every mode's first reason is `FitCheckFailed` naming the first failed criterion in the order
  (`candidates[2].statuses[1].reasons: must start with FitCheckFailed naming criterion "c", the first criterion
  fitCheck fails (FR-030)`), so no mode of a Rapier whose fit check did not pass is anything but NotTested, no
  `FitCheckFailed` reason names a criterion that passed (`candidates[2].statuses[2].reasons[1].details.criterion:
  is "b"; must name a criterion fitCheck fails`), and its `builds[]` is empty, since phase 2 does not run for it
  (`candidates[2].builds: must be empty when fitCheck fails a criterion: phase 1 decides every mode, so phase 2 does
  not run (FR-030)`);
- exactly one `checks[]` entry per US1 scenario 1 to 12 for every candidate and fixture, each with a
  verdict, and a `reason` when it is `NotRun` (`candidates[i].checks: missing US1.n`);
- `streams` on every required build's result;
- a non-negative `seconds` on every `builds[]` entry that ran, and null on one that did not;
- every `browser[]` measurement a produced mode gives at least 0: each `stepCost[]` entry's `meanMicros` and
  `p99Micros`, `download.rawBytes`, `brotliBytes` and `gzipBytes`, and `startup.totalMs.median` and `p90`
  (`candidates[i].browser[j].download.brotliBytes: is -1; must be at least 0`; tasks.md T106 adds it with the
  `browser[]` members, and the decision rule also refuses a value below 0 it reads, decision-record.md);
- every measurement, those `browser[]` values and each server benchmark's `meanNs` and `p99Ns`, at most
  `System.Decimal`'s largest value, 79228162514264337593543950335, since the decision rule reads the report's numbers
  as `System.Decimal` (research R25), so a JSON number such as `1e30`, or `1e400`, which is not even a finite double,
  fails (`candidates[i].browser[j].stepCost[k].meanMicros: is 1e30; must be at most 79228162514264337593543950335`);
  and every download size a whole number (`candidates[i].browser[j].download.rawBytes: is 1.5; must be a whole
  number`). So a cost c or Brotli byte count d the rule reads is one it can compare; the rule's own guard stays for a
  lowest value whose threshold (1 + band) × L is outside that range, which a valid report can hold (decision-record.md;
  Phase 6 review);
- every `stepCost[]` `meanMicros` and `p99Micros` with at most three decimals, read from its value and not its text, so
  `41.2500` and `7.9e28` pass (`candidates[i].browser[j].stepCost[k].meanMicros: is 12.34567; must have at most three
  decimals`; Phase 6 review);
- `allocation` null, or an object whose `bytesPer1000Steps` is a number at least 0, or null beside a non-empty `reason`
  (`candidates[i].allocation.bytesPer1000Steps: is -1; must be at least 0, or null with a reason`,
  `candidates[i].allocation.reason: is required`, `candidates[i].allocation.reason: is ""; must not be empty`;
  Phase 6 review);
- `divergence[]` present on every candidate and fixture, an array (`candidates[i].divergence: is required`), each
  result an object with its `mode`, a `build` required in that mode (`candidates[i].divergence[j].build: is "node-aot";
  must be node-interp, node-interp-nojit or chromium-worker`), a non-empty `stream`, a positive whole `windowSteps`,
  `position`, `orientation` and `linearVelocity` each with `max` and `p99` finite numbers at least 0
  (`candidates[i].divergence[j].position.max: is 1e400; must be a finite number at least 0`), `p99` at most `max`
  (`… .position.p99: is 0.05; must be at most max, 0.031`), and `step` and `vehicle` whole numbers from 0 to 4294967295
  naming the maximum, null exactly when `max` is 0 (`… .position.step: is required when max is above 0`,
  `… .orientation.vehicle: must be null when max is 0`), and a `verdict` `WithinBounds` or `BeyondBounds`; each mode,
  build and stream at most once (`candidates[i].divergence[j]: repeats the result of interp-prebuilt chromium-worker
  flat-accel-30hz`); and no build with results on more streams than its status compared
  (`candidates[i].divergence: has results on chromium-worker in interp-prebuilt for 2 streams; its status compared 1`).
  A build may have fewer, or none: a mode whose divergence child failed has no result, and the decision rule reads a
  build or stream with no result as not within bounds ([decision-record.md](decision-record.md#the-rule-per-mode);
  tasks.md T113);
- `fingerprint` present, consistent with the top-level fingerprints and each candidate's identity, its
  streams in path order;
- `tieBand` present, a number from 0 to 1 (`tieBand: is <value>; must be a number from 0 to 1`);
- `fixtureInputs[]` in name order, each with one status per mode;
- no absolute path and no clock time in any string.

## Tests

In `tests/MmoEngine.SimCore.Vehicles.Tests/Selection/`: a valid fixture report passing; one Theory row per
rule failing on a fixture with that defect; `StatusTable` over a fixture input for every row of FR-037
and for combined rows (US2 scenario 11); the orchestration on fixture inputs for every fault and input
fault (US1 scenario 13, US2 scenarios 9 to 11, US6 scenarios 2 and 3), each exiting 0. On the committed
report, `CommittedReportFixtureTests` checks that the status inputs went through the real harness and ended
as their `expected.json` states (US2 Independent Test). It also checks that every built candidate has one
verdict per check and the stream counts SC-001 names (US1 Independent Test).
