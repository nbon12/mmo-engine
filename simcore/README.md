# simcore: the shared simulation core's committed content

This folder holds the files the shared simulation core
([specs/015-shared-simulation-core](../specs/015-shared-simulation-core/spec.md)) reads and checks: a
configuration example, the test world, the recorded streams with their expected hashes, and the golden
fixtures of the three versioned formats. Every file here is either hand-edited or written by one
`simcore` command, and each section below names which. The commands are in
[contracts/simcore-cli.md](../specs/015-shared-simulation-core/contracts/simcore-cli.md); run them from
the repository root.

The vehicle physics selection
([specs/016-vehicle-physics-selection](../specs/016-vehicle-physics-selection/spec.md)) adds `vehicles/`,
`baseline/` and the version 2 stream cases of `golden/stream/`. Its commands are in
[contracts/vehicles-cli.md](../specs/016-vehicle-physics-selection/contracts/vehicles-cli.md).

## config/

`default.json` is the configuration example of
[contracts/config-rules.md](../specs/015-shared-simulation-core/contracts/config-rules.md), and the
base configuration `streams record` and `agreement prepare` build every stream from. It is edited by
hand and checked by `simcore config check`:

```bash
dotnet run --project src/MmoEngine.SimCore.Cli -- config check simcore/config/default.json
```

The command prints nothing and exits 0 for a valid file. An invalid file prints one `path: message`
line per error and exits 1.

## content/

`test-world.mmcd` is the deterministic test world, in the collision data format of
[contracts/collision-data-format.md](../specs/015-shared-simulation-core/contracts/collision-data-format.md).
Only `simcore content generate` writes it, and it reproduces the committed file byte for byte:

```bash
dotnet run --project src/MmoEngine.SimCore.Cli -- content generate --out simcore/content/test-world.mmcd
```

Every stream names the world's checksum, so when the world changes, run this first and then
regenerate the streams.

## streams/

The 19 named `.mmrs` streams, in the recorded stream format, and `REGENERATIONS.md`, the log of
every regeneration. Both are written only by `simcore streams record`, which requires a reason:

```bash
dotnet run --project src/MmoEngine.SimCore.Cli -- streams record --all --reason "Explain why the expected hashes change"
```

The regeneration rule (FR-028): the expected hashes change only through this command, and the changed
streams are committed together with the `REGENERATIONS.md` entry it appends, which gives the reason and
the old and new hashes. A run that changes nothing appends no entry. `simcore streams verify` runs
every stream through the server build and checks every expected hash, writing nothing:

```bash
dotnet run --project src/MmoEngine.SimCore.Cli -- streams verify
```

It prints one `<name>: match, <steps> steps, final <hash>` line per stream and
`streams verify: 19 streams, 19 match, 0 diverged, 0 not comparable, 0 refused`, and exits 0.

## golden/

The golden fixtures of the three formats, one folder each: `input/` (the input command format),
`collision/` (the collision data format) and `stream/` (the recorded stream format). Each case is a
`.json` and a `.bin` with the same name. Each `.json` is hand-written; each `.bin` is written only by
`simcore golden write`, from its `.json` (FR-023):

```bash
dotnet run --project src/MmoEngine.SimCore.Cli -- golden write --dir simcore/golden
```

It prints one `<format>/<case>: unchanged, <bytes> bytes` line per case and a total. After a
deliberate format change, the changed `.bin` files are committed with their `.json`.

`stream/` also holds the vehicle selection's version 2 cases, `v2-*`
([contracts/vehicle-formats.md](../specs/016-vehicle-physics-selection/contracts/vehicle-formats.md#golden-fixtures)),
which the same command writes. 015's `unsupported-version` case now writes version 3, the first version
no reader supports.

## vehicles/

The vehicle physics selection's committed content. Each folder is either hand-edited or written by one
`simcore` command, and each section below names which. A command that steps Bepu needs
`DOTNET_PreferredVectorBitWidth=128` in its environment; without it, the command exits 2 naming the
variable.

### vehicles/config/ and vehicles/selection.json

`config/default.json` is the vehicle configuration: 015's configuration with the `vehicles` section of
[contracts/vehicle-config.md](../specs/016-vehicle-physics-selection/contracts/vehicle-config.md).
`streams record --engine`, `agreement prepare --engine` and the coverage check of `vehicles checks`
build from it. `selection.json` is the selection configuration of
[contracts/selection-config.md](../specs/016-vehicle-physics-selection/contracts/selection-config.md): the
behavior checks' bounds, the divergence window and bounds, and the decision's tie band. Both are
hand-edited and checked by a command that writes nothing:

```bash
dotnet run --project src/MmoEngine.SimCore.Cli -- config check simcore/vehicles/config/default.json
dotnet run --project src/MmoEngine.SimCore.Cli -- vehicles selection-config check simcore/vehicles/selection.json --profiles harness/profiles
```

Each prints nothing on stdout and exits 0 for a valid file. The second also checks the divergence window
against every network profile in `harness/profiles`.

### vehicles/content/

`vehicle-world.mmcd` is the vehicle test world (FR-007), in 015's collision data format. Only
`simcore vehicles content generate` writes it, and it reproduces the committed file byte for byte:

```bash
dotnet run --project src/MmoEngine.SimCore.Cli -- vehicles content generate --out simcore/vehicles/content/vehicle-world.mmcd
```

Every vehicle stream names the world's checksum, so when the world changes, run this first and then
record every engine's streams again.

### vehicles/engines/

One pin file per engine, `<engine>.json`: its release, sources, build and engine settings and identity
inputs ([contracts/engine-adapter.md](../specs/016-vehicle-physics-selection/contracts/engine-adapter.md#engine-identity)).
They are hand-edited. `simcore vehicles identity --engine <engine>` prints the identity a pin file gives,
`<engine> <release> <fingerprint>`, writing nothing. The fingerprint covers the pin file and the files its
`identityInputs` name, and every stream of the engine records it, so a change to either makes that
engine's committed streams not comparable until they are recorded again.

### vehicles/streams/

One folder per engine, `streams/<engine>/`, with the engine's 14 named streams in recorded stream format
version 2 and its own `REGENERATIONS.md`. Only `simcore streams record --engine <engine>` writes them,
under 015's regeneration rule, and it requires a reason:

```bash
dotnet run --project src/MmoEngine.SimCore.Cli -- streams record --engine fixture --all --reason "Explain why the expected hashes change"
DOTNET_PreferredVectorBitWidth=128 dotnet run --project src/MmoEngine.SimCore.Cli -- streams record --engine bepu --all --reason "Explain why the expected hashes change"
```

`simcore streams verify --engine <engine>` runs every stream of the engine's folder through its server
build and checks both expected hashes of every step, writing nothing. `streams record` without
`--engine` refuses an `--out` under `simcore/vehicles/streams/`, and with `--engine` one under
`simcore/streams/` or under another engine's folder, so neither catalog's `--all` removes the other's
streams.

### vehicles/license/

`boundary.json` and `overrides.json`, the license scan's boundary and its NuGet license overrides
([contracts/license-scan.md](../specs/016-vehicle-physics-selection/contracts/license-scan.md)). They are
hand-edited, and `simcore vehicles license scan` and `simcore vehicles license classify` read them.

### vehicles/fixtures/

The committed inputs of the vehicle tests: `fault-table.json` (the fixture engine's faults), `decision/`
(selection reports, each with the decision record `simcore vehicles decide` must write from it, byte for
byte), `divergence/` (record pairs with a known offset), `fitcheck/` (the fit check's evidence per
criterion), `license/` (inventories with their expected results, and a NuGet package tree) and
`statuses/` (one folder per status input, with its `expected.json`). No `simcore` command writes them.
They are hand-written, except `divergence/`, which only the test-support writer `DivergenceFixtures.Write`
writes and `DivergenceFixtureTests.CommittedPairsReproduce` holds to it byte for byte.

### vehicles/selection/

The selection report `report.json` and the decision record `decision.json`
([contracts/decision-record.md](../specs/016-vehicle-physics-selection/contracts/decision-record.md)).
Only the agent's commit after a selection run writes them: it downloads the `vehicle-selection` artifact
of the pull request's run, copies `report.json` here, runs `simcore vehicles decide` to write
`decision.json`, and commits both in that pull request
([contracts/ci-jobs.md](../specs/016-vehicle-physics-selection/contracts/ci-jobs.md#after-the-selection-run)).
Slice 2 adds the run and commits them. Until then the folder holds only `.gitkeep`, and
`simcore vehicles decision check-stale` prints `decision record: none`.

## baseline/

`015-65112ab.sha256` is the version 1 baseline manifest (FR-015,
[contracts/vehicle-formats.md](../specs/016-vehicle-physics-selection/contracts/vehicle-formats.md#the-version-1-baseline-manifest-fr-015)):
the SHA-256 of 015's 19 committed streams and of `content/test-world.mmcd` at commit `65112ab`, one
`<sha256>  <path>` line each, in path order. It was written once, from `git show 65112ab:<path> | sha256sum`,
and no command writes it. `Version1BaselineTests.TheVersion1FilesMatchTheBaseline` compares it with the
files and pins the manifest's own SHA-256, so neither a version 1 file nor the manifest can change
without an edit to that test.

## How the tests use this folder

Tests open everything here read-only. Tests of the writing commands (`content generate`,
`vehicles content generate`, `golden write` and `streams record`, with and without `--engine`) run on
copies in a temporary directory, so no test writes here. `.gitattributes` marks `*.mmcd`, `*.mmrs`,
`simcore/golden/**/*.bin` and the `*.records` and `*.windows` files under `simcore/vehicles/fixtures/`
as binary, so git never converts their line endings or diffs and merges them as text.
