# Contract: `simcore` commands for vehicles

A delta on 015's [simcore-cli.md](../../015-shared-simulation-core/contracts/simcore-cli.md). The `simcore`
executable (`src/MmoEngine.SimCore.Cli/`) keeps every 015 command, option, output and exit code; the
changes below are additive. Run it from the repository root, as in 015:

```bash
dotnet run --project src/MmoEngine.SimCore.Cli -- <command> [options]
```

015's settings hold: `DOTNET_ENVIRONMENT` is validated; logs are Serilog compact JSON on stderr; results
are plain text on stdout; every file is written atomically; an empty path option is a usage error (exit
2). Exit codes keep 015's meaning: 0 success, 1 a divergence or a validation failure, 2 a usage error,
an unreadable or refused input, a NotComparable stream, or a check that could not run, with the
selection-specific codes FR-037 sets (below).

**Engines.** `--engine` takes `bepu`, `jolt`, `rapier` or `fixture`. Native engines load their library
from `--native-dir`, default `$MMO_VEHICLE_NATIVE_DIR`. A Bepu command checks the vector pin first
(research R8) and exits 2 with the guard's message when it is missing. `rapier` has no engine factory
while its fit check fails (research R12): a command that would step it exits 2 with
`rapier: not built; its fit check failed criterion (c), see the selection report`.

**Faults.** `streams record`, `streams verify`, `vehicles checks`, `vehicles lockcount` and `vehicles
allocation` take `--fault <code>` with `--engine fixture` only. The code is `none` (the plain model: the fixture's identity and behavior with
no fault, as `fixture.json`'s committed `fault` gives them) or any model code (`kind` "model", the identity-preserving
ones included) of `simcore/vehicles/fixtures/fault-table.json`, and it replaces `fixture.json`'s `fault`. An input
code (`kind` "input") names a committed input or a stream mutation, not anything the fixture runs. A model
fault enters the fixture's identity ([engine-adapter.md](engine-adapter.md#engine-identity)). So a faulted run
reads streams recorded with the same `--fault`: for example, `streams record --engine fixture --fault
weak-brake --all --reason "<why>" --out <tmp>`, then `vehicles checks --engine fixture --fault weak-brake
--streams <tmp>`. The engine's committed folder `simcore/vehicles/streams/<engine>` holds the streams of the
identity its pin file gives, so `streams record` refuses, with exit 2 and nothing written, a `--fault` that
gives the fixture another identity (a model fault, for the committed `fault` `none`) when `--out` resolves to
or under that folder, the default included, both compared by their real paths as "Regenerations with
`--engine`" below says: `streams record: --fault <code>: it gives the fixture engine
another identity than its pin file's, so its streams cannot go in simcore/vehicles/streams/fixture, …`. An
identity-preserving fault keeps the fixture's identity and is inert on the server.
`agreement prepare --fault` takes only the identity-preserving browser faults, which it writes as
`injectedFault`. `--fault` with another engine is a usage error (exit 2), refused before any engine is built: the
command prints `<command>: --fault <code>: --fault takes --engine fixture only, not --engine <engine>` on stderr
(`agreement prepare --fault` without `--engine` prints `<command>: --fault <code>: --fault takes --engine fixture only,
and no --engine was given`). With the fixture, a code that is neither `none` nor a model code of the table (an input
code, a code the table does not hold, or text that is not a fault code, such as `Weak_Brake`) is a usage error (exit
2): the command prints `<command>: --fault <code>: "<code>" is not a model fault of the fixture engine's fault table;
…` on stderr.

## Changed 015 commands

| Command | Change |
| --- | --- |
| `config check <file>` | also validates the optional `vehicles` section ([vehicle-config.md](vehicle-config.md)) |
| `golden write [--dir simcore/golden]` | also writes the version 2 stream cases; 015's `unsupported-version` now writes version 3; and refuses (exit 2, nothing written) a refusal case whose `formatVersion` is not its base's, with `golden write: refused, <format>/<case>.json: formatVersion <v> is not base "<base>"'s, <b>` ([vehicle-formats.md](vehicle-formats.md#golden-fixtures)) |
| `streams record --engine <engine> (--scenario <name> \| --all) --reason "<why>" [--out simcore/vehicles/streams/<engine>] [--content simcore/vehicles/content] [--config simcore/vehicles/config/default.json] [--fault <code>]` | records the engine's vehicle streams (FR-017) from `VehicleScenarioCatalog`, with the engine's identity and `VehicleRulesRevision` in each header; appends to `<out>/REGENERATIONS.md`; the configuration must hold a valid `vehicles` section (exit 2 otherwise); a `--fault` that gives the engine another identity than its pin file's records only into another folder than the engine's committed one (exit 2 otherwise, Faults above); without `--engine`, exactly 015's behavior |
| `streams verify --engine <engine> [--dir simcore/vehicles/streams/<engine>] [--content simcore/vehicles/content] [--fault <code>]` | runs the engine's committed streams and checks both expected hashes per step; a step whose version 1 part hash differs is reported with 015's `DIVERGED` line and `  v1PartHash  expected <x16>  server <x16>` (after 015's `  hash` line when the full hash differs too); NotComparable for another identity or vehicle rules revision (exit 2); without `--engine`, 015's |
| `agreement prepare --engine <engine> --work <dir> [--modes interp-prebuilt,interp-relinked,aot] [--seeds 1-50] [--streams simcore/vehicles/streams/<engine>] [--content simcore/vehicles/content] [--config simcore/vehicles/config/default.json] [--selection-config simcore/vehicles/selection.json] [--fault <code>]` | writes a [vehicle work directory](#vehicle-work-directory) with manifest version 2 and its `modes` (default all three; a mode not in the list, a repeated mode or one out of order is a usage error, exit 2): the committed streams, generated streams `vseed-<nnn>` (none with `--seeds none`, which writes the manifest's `seeds` as the empty range `{ first: 1, last: 0 }`: the selection's status inputs prepare `flat-accel-30hz` alone so), server records (layout 2), server windows, batch inputs, refusals; `--fault` (fixture only, an identity-preserving browser fault, as Faults above says) writes `injectedFault`; `--fault` and `--modes` are checked before any engine is built or anything written, a refusal printing one `agreement prepare: ` line that names the option and leaving no work directory; a `--streams` file of recorded stream format version 1, which has no vehicles and runs to layout 1 records, is refused before any stream runs with `agreement prepare: --streams <dir>: <file>: recorded stream format version 1; --engine prepares version 2 streams only`, exit 2, nothing written; without `--engine`, 015's, and `--modes`, `--selection-config` or `--fault` without `--engine` is a usage error (exit 2) |
| `agreement compare --work <dir> [--require <builds>] [--summary <file>] [--compare full\|v1-part]` | reads manifest version 1 or 2; `--compare v1-part` (version 2 only) compares only the version 1 part bytes and `v1PartHash` per step (the NonExact gate, FR-029), its report 015's `DIVERGED` report over the version 1 part, which never names a `vehicles[…]` field, the windows compared the same way, and on a version 1 work directory it cannot run (exit 2); for version 2 it also compares each build's `.windows` file with the server's `server/<stream>.windows` (US2 scenario 4): a window that differs after its restart (its start step, a record, or its record count), bytes after its last whole window (a window the server does not have, at the step after its start, or stray bytes too few for a window's head, at the step after the last record of the server's last window), or a build that wrote no `.windows` file or `<stream>.windows.error.txt` instead (then at the first window), makes the build Diverged and prints one `RESET DIVERGED stream <stream>, build <build>, restart step <r>, first differing step <s>` line, after the build's first record report when it has one; a build whose records all match is listed as `<build>: diverged after a restart in <n> of <m> streams; first: <stream> restart step <r> at step <s>; tables <status>`; the line is also written to `report/divergences/<build>/<stream>.windows.txt`, and `report/agreement.json` lists the build `Diverged`, its `diverged[]` holding record divergences only and its `resetDiverged[]` (`{stream, restartStep, firstDifferingStep, report}`, version 2 only) the reset divergences; before comparing a version 2 work directory it opens each `streams[]` file of the manifest as `streams verify` does, and one of another format version, vehicle rules revision or engine identity than the work directory's (its manifest's, this build's) prints `NOT COMPARABLE stream <name>: <detail>` (the open check's detail, naming both values: for a version this build does not support `unsupported version <v>; this reader supports versions 1 and 2`, and for a supported version other than the manifest's `formats.recordedStream`, such as a version 1 stream, which `agreement prepare --engine` refuses and so never writes, `recorded stream format version <v> in the stream; the work directory's manifest names version <m>`), then `agreement: not comparable`, exit 2, with no build line and nothing written (tasks.md T082) |
| `agreement run-build --work <dir> --build <build>` | new: runs one required build of a prepared [vehicle work directory](#vehicle-work-directory) (manifest version 2) in this process, the in-process runner (each manifest stream's records by `StreamRunner.Run` and windows by `StreamRunner.RunWindow` on the manifest engine's server factory, the manifest's `injectedFault` step as `perturbStep`, and the cross-build tables), writing `<dir>/<build>/` and printing `<build>: <n> streams run`; each file is written to a temporary file beside it and renamed into place, and once it is in place its other form is removed (`<stream>.error.txt` for `<stream>.records`, `<stream>.windows.error.txt` for `<stream>.windows`, `tables.error.txt` for `tables.bin`, and the reverse), as 015's runners do, so a rerun over a build folder never leaves an error file beside the output it stands in place of, and a build copied from another holds exactly that build's outputs; a Bepu work directory checks the vector pin first (Engines above) and prints the guard's message; the selection run's agreement phase starts it in a child process with the candidate's environment ([`vehicles select run`](#vehicles-select-run)); exit 0 ran, 2 cannot run (`agreement run-build: --build <build>: give one of <the modes' required builds>`, `agreement run-build: --work <dir>: manifest.json cannot be read (…)` or `… is not a vehicle work directory's (manifest format version 2)`, the guard's line, or `agreement run-build: <build>: <reason>` for an engine or file it cannot use: a work directory file that cannot be read, or a server `.windows` file that is not whole records, stops the build with that line, never an unhandled exception, while a stream whose own run fails gets its `<stream>.error.txt` or `<stream>.windows.error.txt`, which `agreement compare` reports) |

`streams record` with `--engine` prints 015's line shapes. `turning-circle`, `brake-to-stop` and
`ramp-jump` build their commands while recording (the recording governor of US1 scenario 3 and the
speed-triggered phases), by stepping the engine, so their commands differ between engines; recording is
deterministic, so each stream verifies like any other. The generated streams `vseed-<nnn>` that
`agreement prepare` and `vehicles checks` build are made the same way: their governors read the committed
state ([data-model.md](../data-model.md#vehicle-scenarios), Vehicle scenarios; added by tasks.md T047a), so
each engine's generated commands are its own.

**Regenerations with `--engine`.** 015's rules for `streams record` and `REGENERATIONS.md`
([simcore-cli.md](../../015-shared-simulation-core/contracts/simcore-cli.md#regenerationsmd)) hold, with
these additions for version 2 streams:

- Each entry of `<out>/REGENERATIONS.md` has, after 015's `- Rules revision: <n>` line, `- Vehicle rules
  revision: <n>` and `- Engine: <engine> <release> <fingerprint>`, each showing the old value as `(was
  <old>)` when any changed stream carried another one, as 015's rules revision line does.
- The final state hash, in the output line and in the table, is the last step's expected full state
  hash; the version 1 part hash is not shown.
- "First changed step" is the first step at which either expected hash, the full hash or the version 1
  part hash, differs from the old file's, or `none` when every expected hash of both kinds is the same
  (a change outside the hashes, such as the engine identity or a revision).
- The `--engine` path writes, removes and logs through the same single calls to
  `StreamFiles.WriteCommitted`, `StreamFiles.RemoveCommitted` and `StreamFiles.AppendRegenerations` in
  `StreamsCommand.cs` as 015's path, so 015's `StreamWriterTests.OnlyTheRecordCommandWritesStreamFiles`
  (each call exactly once in `src/`) still holds. The folder `simcore/vehicles/streams` is named in `src/` code
  only by `EngineCatalog.StreamsRoot` (`src/MmoEngine.SimCore.Vehicles.Server/EngineCatalog.cs`, which writes no
  file), which the commands and the selection library reach (`StreamsCommand.VehicleStreamsRoot`,
  `EngineCatalog.StreamsFolder(engine, root)`); `StreamWriterTests.TheVehicleStreamsFolderIsWrittenOnlyThroughStreamFiles`
  checks both.
- `streams record` refuses, with exit 2 and nothing written, an `--out` that resolves to or under
  `simcore/vehicles/streams/` of the working directory without `--engine`, one that resolves to or under
  `simcore/streams/` with `--engine`, and one under `simcore/vehicles/streams/<other>/` for another engine
  than `--engine`. The folders are compared without regard to letter case on every platform, so a
  differently cased `--out` that a case-insensitive file system (APFS, NTFS) resolves to a guarded folder
  is refused too. `--out` and the guarded folders are compared by their real paths, every symbolic link
  followed, the working directory's included, so an `--out` reached through a link, or typed through a
  symlinked path to the working directory (a shell's logical `$PWD`), is refused like the folder it
  resolves to; an `--out` that cannot be resolved (a link loop, a component that cannot be read) is
  refused with exit 2 too, before anything is written. So `--all`, which deletes the `.mmrs` files in
  `<out>` whose scenario left its catalog, never removes the other catalog's or another engine's streams. Any other `--out`, a temporary
  directory included, is allowed, except the engine's own folder for a `--fault` that changes its identity
  (Faults above).

### Build names

015's table gains three builds and a mode column:

| Build | Mode | Runs |
| --- | --- | --- |
| `node-interp` | `interp-prebuilt` | Node, prebuilt runtime, jiterpreter on |
| `node-interp-nojit` | `interp-prebuilt` | Node, prebuilt runtime, jiterpreter off |
| `chromium-worker` | `interp-prebuilt` | a dedicated Worker in headless Chromium |
| `firefox-worker`, `webkit-worker` | `interp-prebuilt` | 015's optional Workers; not run for vehicles |
| `node-interp-relinked` | `interp-relinked` | Node, relinked runtime, jiterpreter on |
| `node-interp-relinked-nojit` | `interp-relinked` | Node, relinked runtime, jiterpreter off (new) |
| `chromium-worker-relinked` | `interp-relinked` | a Chromium Worker on the relinked build (new) |
| `node-aot` | `aot` | Node, AOT |
| `chromium-worker-aot` | `aot` | a Chromium Worker on the AOT build (new) |

Required builds per mode (FR-018): `interp-prebuilt` `node-interp,node-interp-nojit,chromium-worker`;
`interp-relinked` `node-interp-relinked,node-interp-relinked-nojit,chromium-worker-relinked`; `aot`
`node-aot,chromium-worker-aot`.

In code, `BuildNames.Known` stays 015's seven builds in 015's order: 015's
`QuickstartTests.EverySliceTwoQuickstartCommandAndPathIsReal` pins it, and for a manifest version 1 work
directory `compare` reports exactly these, so 015's output and job summary do not change.
`BuildNames.VehicleRequired` maps each mode to its required builds in the order above, and holds the three
new builds. For a manifest version 2 work directory, `compare` reports the required builds of the
manifest's `modes`, in mode order. `--require` is read against the builds the work directory reports: for
version 1, `BuildNames.Known`, with 015's refusal unchanged; for version 2, those required builds, with
the same refusal listing them (exit 2), and its default is all of them.

## Vehicle work directory

015's layout ([agreement work directory](../../015-shared-simulation-core/contracts/simcore-cli.md#agreement-work-directory)),
plus:

```text
<work>/
├── manifest.json                      formatVersion 2
├── streams/<stream>.mmrs              version 2 streams
├── server/<stream>.records            layout 2 records
├── server/<stream>.windows            the server's records cut into windows of windowSteps from the initial step (the reference)
├── engine/identity.json               the engine identity the work directory was prepared for: engine, release, fingerprint
├── <build>/<stream>.records           each build's records
├── <build>/<stream>.windows           each build's windowed runs
└── report/                            agreement.json, divergences/, divergence.json
```

### Manifest version 2

015's members, with these changes:

| Field | Rule |
| --- | --- |
| `formatVersion` | 2 |
| `formats` | `{ "inputCommand": 1, "collisionData": 1, "recordedStream": 2, "stateSerialization": 2, "vehicleConfig": 1 }` |
| `modes` | the build modes whose required builds `compare` reports, from `agreement prepare --modes`: a non-empty subset of `interp-prebuilt`, `interp-relinked`, `aot`, in that order |
| `vehicleRulesRevision` | `SimCoreVersion.VehicleRulesRevision`; compare refuses a mismatch as NotComparable |
| `engine` | `{ "engine": "jolt", "release": "v5.7.0", "fingerprint": "…" }`; a build that reports another identity through `EngineIdentity()` writes `<stream>.error.txt` |
| `host` | `{ "assembly": "MmoEngine.SimCore.Vehicles.Jolt.Wasm.dll", "exportsPath": "MmoEngine.SimCore.Vehicles.Jolt.Wasm.VehicleExports", "engineGlue": "engine/jolt-glue.mjs", "engineSha256": "engine/jolt-engine.sha256" }` (null glue and null `engineSha256` for managed engines; the fixture's host is `MmoEngine.SimCore.Vehicles.Fixture.Wasm.dll` with `MmoEngine.SimCore.Vehicles.Fixture.Wasm.VehicleExports`); the runners pass both to `bootRuntime` ([engine-adapter.md](engine-adapter.md#runners)) |
| `recordLayout` | 2 |
| `windows` | `{ "seconds": 0.5 }`; each stream entry gains `windowSteps` |
| `perturbation` | `{ "stream": "flat-accel-30hz", "step": 15, "field": "vehicles[0].position.x" }` |
| `streams[].vehicles` | the stream's vehicle count, beside `characters` |
| `refusals[]` | built from `flat-accel-30hz` (prepare exits 2 with `agreement prepare: --streams holds no flat-accel-30hz.mmrs (the perturbation and the refusals are built from it)` when `--streams` lacks it, and with `agreement prepare: --content holds no vehicle-world.mmcd (the generated streams run on it)` when `--content` lacks the vehicle world), each refused before step 0 by every build with an error message containing `expected`, in this order: `unsupported-version` (its version set to 3: `unsupported version 3; this reader supports versions 1 and 2`), `rules-revision` (its `rulesRevision` raised by one, trailer rewritten: `rulesRevision at offset 8`), `vehicle-rules-revision` (its `vehicleRulesRevision` raised by one, trailer rewritten: `vehicleRulesRevision at offset 12`), `engine-identity` (its `engineFingerprint` with the lowest bit flipped, trailer rewritten: `engine at offset 22`) and `collision-missing` (the stream itself, paired with a small collision file whose checksum it does not name: `collisionChecksum at offset 84`). The offsets are the version 2 header's ([vehicle-formats.md](vehicle-formats.md#header-116-bytes)); 015's three members and their version 1 offsets stay as they are in a version 1 manifest |
| `batch` | a version 2 stream is batchable when every step carries exactly one vehicle command, for vehicle index 0, and no character command (`BatchStepper.StepQueued` drives the first vehicle, [engine-adapter.md](engine-adapter.md#browser-hosts)); its `batch/<stream>/` inputs are 015's `config.bin` and `initial-state.bin` (a version 2 state), `vehicle-config.bin` (the stream's vehicle config block, which the runners pass to `LoadVehicleConfig` before `Reset`; the manifest's `batch` gains its path as `vehicleConfig`) and `commands.bin`, which holds those vehicle commands, 17 bytes per step; every other stream's `batch` is null |
| `injectedFault` | null, or `{ "fault", "stream", "step" }` for a fixture prepared with `--fault`: for `browser-perturb-step-15` (the `fixture-perturbed` candidate), the runners pass `step` as `perturbStep` to that stream's `RunStream` only; for `browser-hidden-accumulator`, to that stream's `RunWindow` runs only, so the window that holds the step differs after its restart while the full records match ([data-model.md](../data-model.md#fixture-engine-and-fault-table)) |

NotComparable lines gain `vehicle rules revision <m> in the work directory; this core implements vehicle
rules revision <c>` and `engine <identity> in the work directory; this build is <identity>`. For a version 2
manifest the lines come in this order: the rules revision, the vehicle rules revision, the five formats
(`<input command | collision data | recorded stream | state serialization | vehicle config> format version <m>
in the work directory; this reader supports version <c>`), then the engine, "this build" being the identity
`vehicles identity --engine <engine>` prints for the manifest's engine (`engine <identity> in the work directory;
this build has no engine <engine>` for a name `--engine` does not take). For version 2, `--require` is read after
these checks, against the manifest's modes' required builds.

**Manifest version 1** (`agreement prepare` without `--engine`) is 015's manifest, field for field, with
`formatVersion` 1 and `formats` `{ "inputCommand": 1, "collisionData": 1, "recordedStream": 1 }`. Which
formats a manifest must name is chosen by its own version. `compare` accepts `formatVersion` 1 or 2 and
checks each manifest against its version's formats, so a version 1 manifest naming recorded stream 2 is
still NotComparable with 015's line, `recorded stream format version 2 in the work directory; this reader
supports version 1`, and a version 2 manifest naming recorded stream 1 is `recorded stream format version
1 in the work directory; this reader supports version 2`. Any other manifest version is NotComparable as
`manifest format version <m> in the work directory; this reader supports versions 1 and 2`. Of its other
members only `rulesRevision` is read, and compared when it is a whole number, as in 015; its `formats` are not
read, since no format set belongs to an unknown version (so a version 2 manifest relabelled version 3 gives the
one manifest line). 015's rows that used manifest version 2 as the unknown version move to
version 3 (tasks.md T082a).

## `vehicles` commands

| Command | Purpose | Exit codes |
| --- | --- | --- |
| `vehicles content generate [--out simcore/vehicles/content/vehicle-world.mmcd]` | writes the vehicle test world (FR-007); output `<path>: <bytes> bytes, checksum <hash>` | 0; 2 |
| `vehicles identity --engine <engine>` | prints `<engine> <release> <fingerprint>` from the pin file and its inputs | 0; 2 |
| `vehicles selection-config check [<file>] [--profiles harness/profiles]` | validates the selection configuration (default `simcore/vehicles/selection.json`) and runs the window check ([selection-config.md](selection-config.md#window-check-us5-scenario-6-fr-022)) over every `*.json` directly in `--profiles`, both defaults read from the working directory; an invalid configuration prints its `<path>: <message>` lines on stdout and the window check does not run (it has no window); a valid one prints the window check's failure lines (`profile <name> at <rate> Hz: reconciliation span <n> steps, window <w> steps`) in pair order, and nothing when every pair is covered (tasks.md T110) | 0 valid and covered, nothing on stdout; 1 invalid or a profile not covered; 2 a file it cannot check, with nothing on stdout and one `vehicles selection-config check: ` line on stderr naming it: a configuration file that does not exist, cannot be read or holds more than 1 MiB (tasks.md T112), a `--profiles` folder that does not exist or holds no `*.json` (a check over no profile shows nothing, so it never passes), or a profile that cannot be read, is not JSON, or lacks `name` (a string), `roundTripMs`, `jitterMs` or `lossPercent` (numbers) |
| `vehicles checks --engine <engine> [--streams simcore/vehicles/streams/<engine>] [--content simcore/vehicles/content] [--selection-config simcore/vehicles/selection.json] [--seeds 1-50] [--out <file>] [--json <file>] [--fault <code>]` | runs US1 scenarios 1 to 11 and the coverage check on the engine's server build, each check on a fresh engine instance, with two exceptions: scenario 9 loads one instance twice, from the stream's initial state each time (so state kept across `Load` fails it); scenario 8 runs `simcore streams verify --engine <engine> --dir <its --streams> --content <its --content>` (and its `--fault`) in two child processes, each in its own work directory, and passes when both exit 0 (each `match` line means every step equals the committed expected hashes, so the two runs equal each other); one `<scenario> <stream>: pass\|fail <measured> (bound <bound>)` line each, in scenario order, `<stream>` the stream the check's values come from and `<measured>` and `<bound>` its values as `<name>=<value>` pairs joined by `, `, with the selection report's `checks[]` names ([selection-report.md](selection-report.md#check-values)) in invariant round-trip form; a `fail` line's measured part adds `step=<n>` when its failure names a step, and scenario 8's line, when it measured, adds `processes=2`, the child runs whose exit and output it collected; a check that measured nothing (a step fault or a stream not comparable, [selection-report.md](selection-report.md#check-values)) prints its reason code in place of the values, then `step=<n>` when its failure names a step (`fail StepFaulted, step=<n>`, `fail StreamNotComparable`); then the total `vehicles checks: <n> checks, <p> pass, <f> fail`, which `--out` also receives, written atomically; `--json` receives the results as `{ "checks": [ … ] }`, each entry the report's `checks[]` entry (`scenario`, `stream`, `verdict`, `measured`, `bounds`) with its failing clause as `failure` (`reason`, `condition`, `measured`, `bound`, `step`, `stream`, `restartStep`, `fault`, `seed`, `function`; null on a pass) and a `NotRun` entry's `reason`, also written atomically, which the selection run's server-checks phase reads (`CheckResultJson`, tasks.md T078); `--out` and `--json` are written together or not at all, each staged beside its target before either replaces it; after scenario 11 comes the coverage check ([selection-report.md](selection-report.md#fields), `coverage`), which builds `vseed-<nnn>` for each seed of `--seeds` (`<first>-<last>` or one number, 1 to 999, default `1-50`, as `agreement prepare` takes it) on a fresh engine instance from the committed `simcore/vehicles/config/default.json` on its `--content`'s `vehicle-world.mmcd`, reading no committed stream, and prints `coverage <stream>: pass\|fail seeds=<n>, shortestPathMetres=<m>, fewestContactEvents=<c>, airborneSeeds=<a> (bound minPathMetres=50, minContactEvents=1, minAirborneSeeds=1)`, `<stream>` the first miss's seed's stream, else the first seed's, or `fail StepFaulted, step=<n>` in place of the values when a generated stream's step faulted; its `--json` entry carries its misses as `misses[]`, each `{seed, condition}` (every other entry an empty `misses`) | 0 every check passed; 1 any failed; 2 cannot run (a refused `--engine`, `--fault` or `--seeds` (`vehicles checks: --seeds <value>: give <first>-<last> or one number, with 1 <= first <= last <= 999`), a `--selection-config` that does not validate, a configuration or a `vehicle-world.mmcd` the coverage check cannot read (a `vehicles checks: coverage: ` line), an `--out` or `--json` that cannot be written, which prints `vehicles checks: --out\|--json <file>: the file cannot be written (<reason>)`: a directory, or a file whose directory does not exist, refused before the checks run, any other write failure once they ran, a missing `--streams` folder, an empty one or one without a named stream a check reads, or a stream or child process the checks cannot run, such as scenario 8's work directories that cannot be laid out or a dotnet host that cannot start, which print a `vehicles checks: US1.8: ` line), with nothing written |
| `vehicles lockcount --engine <engine> [--steps 1000] [--warmup 300] [--vehicles 8] [--fault <code>]` | steps the steady-state source `steady-<n>` at 30 Hz ([data-model.md](../data-model.md#steady-state-stepping-source)): `--warmup` steps, then exactly `--steps` counted steps of valid commands; reports lock calls counted by the interposer (native) or the instrumented sites (Bepu) as `<engine>: <c> lock calls over <steps> steps of steady-<n> after <warmup> warm-up steps, <r> rejections` (`<r>` the vehicle input-rejection events of the counted steps, one per rejected vehicle command), then one line per counted function or site, a managed site as `<member> in <method>: <count>` (the called member as `System.Threading.Monitor.Enter`, the calling method as `<namespace>.<type>.<method>` with nested types joined by `+`); a step of the source that faults ends the run with the one line `<engine>: steady-<n> step <s> faulted: <code> at <path>`, the lock check's `StepFaulted` failure; Bepu and the fixture are counted in process on their instrumented copies (`ManagedLockCount`), a native engine through the interposer, run by the selection under `LD_PRELOAD` | 0 none taken; 1 a lock taken, or a step faulted; 2 the counter is missing (a native engine without the interposer), a counted step had a rejection, or it cannot run |
| `vehicles allocation --engine <engine> [--steps 1000] [--warmup 300] [--vehicles 8] [--fault <code>]` | the zero-allocation evidence (FR-025; [selection-report.md](selection-report.md#how-the-report-is-produced), phase 6; tasks.md T105): the engine's server build from the catalog, not an instrumented copy, steps the steady-state source `steady-<n>` at 30 Hz as `vehicles lockcount` does, `--warmup` steps and then exactly `--steps` counted steps, across which `GC.GetAllocatedBytesForCurrentThread` counts the managed bytes the stepping thread allocates (`AllocationCount`); reports `<engine>: <b> bytes over <steps> steps of steady-<n> after <warmup> warm-up steps, <r> rejections`; a step of the source that faults ends the run with the one line `<engine>: steady-<n> step <s> faulted: <code> at <path>`. The gate is the vehicles test project's zero-allocation test; this count is the report's `allocation.bytesPer1000Steps` | 0 no byte counted; 1 a byte counted, or a step faulted; 2 a counted step had a rejection, or it cannot run |
| `vehicles divergence --work <dir> [--require <builds>] [--selection-config simcore/vehicles/selection.json] [--summary <file>]` | measures the windowed errors of every required build's `<build>/<stream>.windows` against the server's `server/<stream>.windows` (US5, research R23), record by record, through `DivergenceMeasurement` (tasks.md T111); it first removes any `report/divergence.json` an earlier run left; it reads the manifest's `modes` and each `streams[]` entry's `name`, `steps` and `windowSteps`, and the `.windows` files (each window `u32 startStep \| u32 recordCount \| records (layout 2)`, its records the steps after `startStep`, in order), never a stream or a `.records` file; the server's windows must tile its stream: each window starts at the step where the one before it ended, every window but the last holds `windowSteps` records and the last at most that many, and they hold the stream's `steps` records in all; `--require` is read against the required builds of the manifest's modes, as `agreement compare` reads it, and defaults to all of them; every file it reads is checked before any is measured; it writes `report/divergence.json` as `{ "divergence": [ … ] }`, each entry the selection report's `divergence[]` entry ([selection-report.md](selection-report.md#fields)) with its members in the order `mode`, `build`, `stream`, `windowSteps`, `position`, `orientation`, `linearVelocity`, `verdict`, each quantity `{ max, p99, step, vehicle }` (an all-zero quantity has `max` and `p99` 0 and a null `step` and `vehicle`), one entry per mode, required build and stream, in mode order, then the mode's required builds in order, then the manifest's stream order; the bounds are the selection configuration's `divergence.maxPositionErrorMetres` and `divergence.maxOrientationErrorDeg` (tasks.md T109); it prints one `<mode> <build> <stream>: <verdict>, position <max> (p99 <p99>, step <s>, vehicle <v>), orientation …, linearVelocity …` line per result in that order (the step and vehicle left out of a quantity whose maximum is 0, numbers in invariant round-trip form), then `vehicles divergence: <n> results, <w> within bounds, <b> beyond bounds`, and `--summary` appends, after what the file holds, a `## Vehicle divergence` section with that line and a table (`Mode`, `Build`, `Stream`, `Window steps`, the position, orientation and linear velocity maxima, `Verdict`) of one row per result (tasks.md T111) | 0 every result `WithinBounds`; 1 a result `BeyondBounds`; 2 cannot run, with nothing on stdout, no `report/divergence.json` and one `vehicles divergence: ` line on stderr: a missing `.windows` file of the server or of a required build, named by its work-relative path (`<build>/<stream>.windows`, `/`-separated); a `.windows` file with a `<stream>.windows.error.txt` beside it, which the build wrote instead, so the `.windows` file is an earlier run's (`<build>/<stream>.windows: the build wrote <build>/<stream>.windows.error.txt instead, so the file is an earlier run's`), as `agreement compare` counts the error file whether or not a `.windows` file is there; a `.windows` file that is not whole windows of whole layout 2 records (an empty file holds no window; a window's record that is not the step after the one before); a server's whose windows do not tile its stream (an empty or truncated pair is never measured) or whose states the measurement cannot read (a state that does not decode or is not its record's step, no vehicle at all, a value that is not finite), checked before any build's file is read (`server/<stream>.windows: the records cannot be measured (<why>)`); or a build's whose windows do not restart at the server's steps with the server's record counts, or whose states the measurement cannot pair with the server's (a state that does not decode or is not its record's step, a step the server has no record of, other vehicle IDs, a value that is not finite; `<build>/<stream>.windows: the records cannot be measured against the server's (<why>)`); each named by its own path, the reason without a .NET parameter name; a selection configuration that does not exist (`vehicles divergence: --selection-config <file>: the file does not exist`); a manifest that does not exist, cannot be read or is not version 2 (`vehicles divergence: --work <dir>: manifest.json …`); an unknown `--require` build; or a `report/divergence.json` or `--summary` file that cannot be written (`vehicles divergence: the report cannot be written (<message>)`), the report it wrote then removed; and an invalid selection configuration, which prints one `vehicles divergence: <file>: <path>: <message>` line per validation error, in the validator's order, as `vehicles checks` does (tasks.md T111) |
| `vehicles license scan --engine <engine> --target server\|browser --inputs <dir> --out <inventory>` | runs the collectors of slice 1 (NuGet and runtime pack) on a build's outputs: for `server` the one `*.deps.json` directly in `--inputs` and the `<app>.runtimeconfig.json` beside it when there is one, for `browser` its `project.assets.json` and the boot manifest `wwwroot/_framework/dotnet.js`; each package's `.nuspec` from NuGet's global packages folder (`NUGET_PACKAGES` when set, else `~/.nuget/packages`) and the overrides of `simcore/vehicles/license/overrides.json` ([license-scan.md](license-scan.md#api)); writes the inventory atomically and prints `<out>: <n> components (<k> nuget, <r> runtime-pack)`; `--inputs` may lie anywhere, since the runtime-pack origins are written from `<inputs>` ([license-scan.md](license-scan.md#inventory)), so the same outputs give the same inventory wherever they were written; a refusal (a `--target` other than `server` or `browser`, a missing `--inputs` or input file, a missing nuspec, an `--out` that cannot be written) prints a `vehicles license scan: ` line and writes nothing | 0; 2 |
| `vehicles license classify --inventory <file> [--boundary simcore/vehicles/license/boundary.json]` | classifies an inventory; prints the license result: `<verdict>: <n> components, <b> blocked, <k> boundary`, then `blocked <component> <version>: <reason>, expression <expression or none>` per blocked component and `boundary <component>: <expression> (<evidence>)` per boundary component, in the result's order; a missing or unreadable inventory or boundary prints a `vehicles license classify: ` line and nothing on stdout | 0 Pass; 1 Blocked; 2 |
| `vehicles fitcheck --engine rapier [--out <file>]` | evaluates FR-030's criteria (research R12) | 0 all pass; 1 a criterion failed; 2 cannot run |
| `vehicles select run --work <dir> --engines <dir> --publish <dir> --out <report> [--status-inputs simcore/vehicles/fixtures/statuses]` | the selection run ([selection-report.md](selection-report.md#how-the-report-is-produced)) | 0 every candidate has a status in every mode; 1 the report fails validation; 2 cannot run (FR-037) |
| `vehicles select validate-report <file>` | validates a selection report | 0; 1; 2 |
| `vehicles select check-fixtures <report> [--status-inputs simcore/vehicles/fixtures/statuses]` | the fixture self-check: `fixture` Qualified and `fixture-perturbed` Diverged (`RecordDiverged`, step 15, `vehicles[0].position.x`) in every mode, `decide --fixtures` giving `fixture` with BitExact, and one `fixtureInputs[]` entry per status input of the folder that the run does not skip ([selection-report.md](selection-report.md#how-the-report-is-produced)), each equal to that input's `expected.json` (status, reason codes and details per mode) | 0; 1 a fixture or status input ended otherwise or is missing, naming it and what it ended as; 2 |
| `vehicles decide --report <file> --out <file> [--fixtures]` | the decision ([decision-record.md](decision-record.md)) | 0 every outcome; 1 the report fails validation, or the rule cannot decide it: two or more Qualified candidates in a mode where one has no cost c, a cost-tied set of two or more where one has no Brotli bytes d, or a c or d the rule reads that it cannot compare ([decision-record.md](decision-record.md#the-rule-per-mode)), its `path: problem` lines on stdout and nothing written; 2 usage, an unreadable report, or an `--out` that cannot be written (`vehicles decide: --out <file>: the file cannot be written (…)`), nothing written |
| `vehicles decision check-stale [--record simcore/vehicles/selection/decision.json]` | the staleness check (FR-028); with no `--record` and no file at the default path, `decision record: none` ([decision-record.md](decision-record.md#staleness-check)) | 0 current, or no record at the default path; 1 stale; 2 a named record missing, an invalid record, or a repository input the fingerprint cannot read or validate (the vehicle or selection configuration, a pin file or a stream, which only a record to compare reaches: a `vehicles decision check-stale: ` line on stderr naming the input, nothing on stdout, so no `stale:` or `decision record:` line; [decision-record.md](decision-record.md#staleness-check)) |
| `vehicles decision gate-plan [--record simcore/vehicles/selection/decision.json]` | the vehicle agreement job's plan as one JSON line | 0; 2 |

### `vehicles select run`

- `--work` must not exist or be empty; each candidate gets `<work>/<candidate>/` for its agreement work
  directory and logs.
- `--engines` is the unpacked `vehicle-engines` artifact: `<engine>/server/`, `<engine>/browser/`, and
  `<engine>/outcomes.json` with one build outcome per native build.
- `--publish` holds `<host>/<mode>/` publish outputs and `<host>/<mode>/outcome.json` per host and mode,
  written by the job's publish steps ([ci-jobs.md](ci-jobs.md#vehicle-selection)).
- Every outcome carries its `seconds` and the `fingerprint` its script was given; a `Built` outcome whose
  fingerprint is not its engine's is `BuildFailed` at step `fingerprint`
  ([selection-report.md](selection-report.md#build-outcome-files)).
- Each candidate's server-side phases run in child processes of this command with the candidate's
  environment and a timeout per phase; a crash or timeout is that phase's reason, never the run's.
- The browser runners are `node --test tools/agreement/node/agreement.test.mjs` and `npx playwright test
  --project chromium` in `tools/agreement`, with `AGREEMENT_APP`, `AGREEMENT_WORK`, `AGREEMENT_BUILD` and
  `AGREEMENT_MODE` set per build.
- The fixture engine also runs once per status input of `--status-inputs`, through the same phase runners,
  into the report's `fixtureInputs[]`, reported after the fixture pair
  ([selection-report.md](selection-report.md#how-the-report-is-produced)). The inputs are scheduled in the
  candidates' pool, `MaxParallelCandidates` (2) at once with the candidates and the fixture pair, each in its own
  work folder and reading no result of the pair, so an input can run before the pair has finished; only their
  lines and their `fixtureInputs[]` come after the candidates'. Each input is a folder
  `<input>/` holding the files it replaces, or for a stream fault a `stream-mutation.json` applied to a
  copy of the fixture's committed streams, and its `expected.json`.
- Output: one line per candidate and mode, `<candidate> <mode>: <status> <first reason>`, then one line
  per status input and mode, `input <input> <mode>: <status> <first reason>`, then
  `selection: <n> candidates, <m> status inputs, report <path>`.
- `MMO_RUNNER_CLASS` is required (exit 2 without it).
- *Settled in implementation (tasks.md T095):* the command runs in the repository of its working directory, and
  `--engines`, `--publish` and `--status-inputs` must be existing directories (exit 2 naming the option). Each
  candidate's files go in `<work>/<candidate>/` (its agreement work directory `agreement/`), and each status input's
  in `<work>/inputs/<input>/`. Until tasks.md T162 adds the Node and Playwright runners, the agreement phase's runner
  runs each candidate's builds in a child process, `simcore agreement run-build --work <work>/<candidate>/agreement
  --build <build>` (the in-process runner: each build's records and windows from `StreamRunner.Run` and `RunWindow`),
  started like every other child of the candidate with the candidate's environment, so Bepu's builds carry its vector
  pin and no other candidate's do, whatever environment `vehicles select run` itself has. One child computes a work
  directory, for its first required build, and the run copies those files to each later build; a child that exits
  otherwise than 0 or runs past 30 minutes leaves the work directory's builds `NotRun` with its last message. *Settled in
  implementation (tasks.md T113):* the windowed runs are the `.windows` files those runs write, and the divergence phase
  runs `simcore vehicles divergence --work <work>/<candidate>/agreement --require <builds>` once per mode, for the mode's
  builds that ran, in a child process with the candidate's environment and a 15-minute timeout, for the candidates and
  the fixture pair, never a status input; a mode whose child exits otherwise than 0 or 1 has no `divergence[]` result
  ([selection-report.md](selection-report.md#how-the-report-is-produced), phase 8). The report is
  written atomically. When it fails validation, its `path: problem` lines follow the summary line on stdout and the
  run exits 1, the report left in place. `vehicles select validate-report` prints a `vehicles select
  validate-report: <file>: ` line on stderr for a file it cannot read or one over 16 MiB, and `vehicles decide`, which
  reads its `--report` the same way, a `vehicles decide: <file>: ` line ([decision-record.md](decision-record.md#exit-codes-and-output)).

## Tests

In `tests/MmoEngine.SimCore.Tests/Cli/` and `tests/MmoEngine.SimCore.Vehicles.Tests/Cli/`: each command's
options and exit codes; `streams record --engine fixture` on a temporary copy appending to its
`REGENERATIONS.md`; `streams verify --engine fixture` in two child processes, each in its own work
directory (US1 scenario 8); `vehicles checks` with `state-survives-reload` failing only US1 scenario 9;
`vehicles lockcount` counting exactly `--steps` steps of `steady-<n>` with no rejection; `vehicles allocation`
printing the fixture's 0 bytes, Bepu's count with its exit code, and a faulted step's line; `--fault` with a
model fault recording and checking a faulted fixture, and refused with another engine, an input code or an
unknown code; `vehicles checks` over a folder of another identity leaving every measured value out;
`agreement prepare --engine fixture` writing manifest version 2; `agreement compare` on records from
`StreamRunner.Run(…, perturbStep: 15)` exiting 1 and naming step 15 and `vehicles[0].position.x` (US2
Independent Test, SC-004); `agreement compare` on a 015 work directory printing exactly 015's seven
build lines; `vehicles decide` and `check-stale` on the fixture reports.
