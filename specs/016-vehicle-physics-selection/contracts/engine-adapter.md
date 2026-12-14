# Contract: The engine adapter interface, native ABI, browser hosts and engine identity

Every candidate is driven through one engine-neutral interface by one harness (FR-003). The core owns the
vehicle model (research R2): an engine integrates rigid chassis bodies under gravity and resolves
chassis-against-static and chassis-against-chassis contacts, nothing else (FR-033). This document defines:

- the managed interface the core calls ([Interface](#interface));
- each adapter's settings and its history-free mode ([Adapters](#adapters));
- the byte ABI every native engine exports ([Native ABI](#native-abi)), its numbered engine settings
  ([Engine settings](#engine-settings)) and its JavaScript glue;
- the browser hosts and the runner changes ([Browser hosts](#browser-hosts), [Runners](#runners));
- the engine identity and pin files ([Engine identity](#engine-identity));
- the analyzer wiring per adapter ([Analyzer](#analyzer)).

## Interface

```csharp
// src/MmoEngine.SimCore/Vehicles/Engine/ (namespace MmoEngine.SimCore.Vehicles), analyzed
public interface IVehicleEngineFactory
{
    EngineIdentity Identity { get; }
    IVehicleEngine Create();                       // one engine instance per world
}

public interface IVehicleEngine : IDisposable
{
    EngineIdentity Identity { get; }

    // Once per world: the core's kept static triangles and the compiled vehicle configuration.
    // May allocate. Discards any bodies.
    EngineResult Load(ReadOnlySpan<StaticTriangle> triangles, CompiledVehicleConfig config);

    // At Reset: the world's vehicle IDs, ascending. May allocate. Every later Step passes exactly these.
    EngineResult Begin(ReadOnlySpan<uint> vehicleIds);

    // One substep (FR-009): bodies in ascending vehicle ID, written into the engine, integrated with
    // gravity, contacts resolved, read back. Allocates nothing; takes no lock (FR-025, FR-034).
    EngineResult Step(ReadOnlySpan<VehicleBody> bodiesIn, Span<VehicleBody> bodiesOut, float substepLength);

    // IDisposable.Dispose: by the instance's owner, once its world's last call is made (Ownership, below).
}

public readonly record struct EngineIdentity(EngineCode Engine, string Release, ulong Fingerprint);
public enum EngineCode : byte { Bepu = 1, Jolt = 2, Rapier = 3, Fixture = 255 }

public struct VehicleBody                          // 56 bytes on the wire (below)
{
    public uint Id;
    public Vec3 Position;                          // centre of mass
    public Quat Orientation;                       // x, y, z, w
    public Vec3 LinearVelocity;
    public Vec3 AngularVelocity;
}

public readonly record struct StaticTriangle(Vec3 A, Vec3 B, Vec3 C, StaticTriangleKind Kind);
public enum StaticTriangleKind : byte { HeightfieldUp = 0, MeshDoubleSided = 1 }

public readonly record struct EngineResult(EngineResultCode Code, int EngineDetail);
public enum EngineResultCode : byte { Ok = 0, Faulted = 1, LoadRefused = 2 }
```

- **Triangles.** `CollisionWorld.CopyStaticTriangles(Span<StaticTriangle>)` (new, core) gives every kept
  triangle in triangle-ID order: heightfield triangles wound so that (B − A) × (C − A) points up, mesh
  triangles as stored, double-sided. Degenerate triangles are already dropped (FR-006).
- **Release.** `EngineIdentity` checks `Release` when it is constructed and in `with`: 1 to 32 printable ASCII
  characters (0x21–0x7E), the version 2 header's `releaseLength` and `release` rule
  ([vehicle-formats.md](vehicle-formats.md#recorded-stream-version-2)), so every identity can be recorded and
  printed as one word; otherwise `ArgumentException` (`ArgumentNullException` for null). `default(EngineIdentity)`,
  which a version 1 stream decodes with, has a null release.
- **Faults.** `Step` returning `Faulted` stops the world step with `StepFault { EngineFault }`, the
  detail as the engine's code (`StepFault.EngineDetail`; the fault's `Path` is `engine`, so
  `StepFaultException` reads `step <n> faulted: EngineFault at engine (detail <code>)`); the core still applies
  its own non-finite check to the bodies read back, after every call. A `Load` that is not `Ok` makes the
  world's constructor throw `InvalidOperationException`; a `Begin` that is not `Ok` makes `Reset` throw it, the
  world keeping its state, and a later step with vehicles faults with `EngineFault` and Begin's detail. A world
  with no vehicle makes no `Step` call.
- **The core's use** (data-model.md, World step order V2–V3): per substep, after the wheel model updates
  the velocities, one `Step` call for all vehicles. K = 1 is one call per world step.
- **Ownership.** An engine instance belongs to one world; its world is its only caller (Principle II).
  The adapter keeps every buffer it needs from `Load` and `Begin`. The caller of
  `IVehicleEngineFactory.Create` owns the instance and disposes it once, after its world's last call, on
  every path: the run finished, a step faulted, or `Load`, `Begin`, the initial state or a later argument
  refused. `Dispose` releases what `Load` and `Begin` kept; it may be called more than once, it is never
  called from `Step`, and no other member is called after it. `SimWorld` does not own its engine, so 015's
  world API is unchanged. Bepu's adapter disposes its `Simulation` and clears its world-owned `BufferPool`,
  whose native memory no finalizer frees; the fixture releases nothing (it holds managed memory only), and
  neither do the native adapters, whose shim keeps no handle and whose next `veh_load` replaces the
  loaded world ([Native ABI](#native-abi)). `StreamRunner` creates the instance only after the vehicle
  configuration compiles and disposes it when the run or window ends, however it ends
  (`StreamRunnerEngineOwnershipTests`); the checks, `BatchStepper` and the selection runner dispose each
  instance they create the same way.

## Adapters

| Adapter | Project | Engine settings (in its pin file) | History-free mode (research R5) |
| --- | --- | --- | --- |
| Fixture | `src/MmoEngine.SimCore.Vehicles.Fixture/` | internal substeps from the configured top speed and contact tolerance (bounded at 64); `fault` | stateless by construction; every fault but `state-survives-reload`, `hidden-accumulator` and `rejected-command-applied` keeps it so |
| Bepu | `src/MmoEngine.SimCore.Vehicles.Bepu/` | `SolveDescription(velocityIterations 4, substeps 4)`; `ContinuousDetection.Continuous` on each chassis; contact `SpringSettings(30, 1)`, `MaximumRecoveryVelocity` 2 m/s; angular integration `Nonconserving`; no thread dispatcher; sleep threshold −1; no-op refinement schedulers | `Simulation.Clear()`, `PairCache.Mapping.Clear()`, re-add the statics (the cached `Mesh`) and the bodies in ascending ID, every substep |
| Jolt | `src/MmoEngine.SimCore.Vehicles.Jolt/` | `mNumVelocitySteps` 10, `mNumPositionSteps` 2, `mPenetrationSlop` 0.01, `mSpeculativeContactDistance` 0.02, `mConstraintWarmStart` false, `mUseBodyPairContactCache` false, `mDeterministicSimulation` true; 1 collision step per `Update`; `LinearCast`; sleeping off ([Engine settings](#engine-settings) rows 1 to 10) | persistent bodies created by `CreateBodyWithID(BodyID(id))` at `Begin`; every substep writes each body's pose and velocity through `GetBodyInterfaceNoLock()` before `Update` and reads them back |
| Rapier | `src/MmoEngine.SimCore.Vehicles.Rapier/` | `num_solver_iterations` 4, `max_ccd_substeps` 1, `ccd_enabled`, `can_sleep(false)`; friction combine `Average` ([Engine settings](#engine-settings) rows 1 to 5) | a fresh `PhysicsWorld` per substep (follow-up; research R12) |

Common to every engine: one chassis body per vehicle, a box with the configured half-extents and no
rounding (Jolt convex radius 0), offset vertically by `chassisOffsetY` with the centre of mass exactly at
the body origin; mass and diagonal inertia from `CompiledVehicleConfig`, never from the shape; friction
μ_c on every collider and restitution 0; gravity (0, −`gravity`, 0); bodies stepped on the calling thread.
Bepu's adapter passes angles only as vectors and quaternions and references only the Bepu members on its
committed allowlist (`BepuAllowlistTests`, research R7).

**Bepu's vector pin.** `BepuEngineFactory` is created only through `EngineCatalog` (server) or the Bepu
host (browser). On the server, `VectorWidthGuard.Require128()` runs first and, unless `Vector<float>.Count`
is 4, `Vector256` is not hardware-accelerated and `Vector128` is (the pinned vector state, with hardware
intrinsics on), throws
`InvalidOperationException("Bepu needs DOTNET_PreferredVectorBitWidth=128 with hardware intrinsics on: Vector<float>.Count is <count>, Vector256 is <hardware-accelerated|not hardware-accelerated> and Vector128 is <hardware-accelerated|not hardware-accelerated>")`
with the process's own values, which on a default x64 process reads
`Bepu needs DOTNET_PreferredVectorBitWidth=128 with hardware intrinsics on: Vector<float>.Count is 8, Vector256 is hardware-accelerated and Vector128 is hardware-accelerated`
(research R8). `DOTNET_EnableHWIntrinsic=0` gives 4 lanes and no `Vector256` too, with or without the pin,
but runs Bepu's software paths, which diverge from the committed streams, so the `Vector128` condition
refuses it. On a host without AVX2 an unpinned process is already in the pinned state and is admitted.
The commands print it and exit 2 ([vehicles-cli.md](vehicles-cli.md), Engines).

**Bepu's chassis.** Bepu integrates a body about its origin, so the chassis is a `Compound` with one `Box`
child (the configured half-extents as `HalfWidth`, `HalfHeight` and `HalfLength`) at (0, `chassisOffsetY`, 0)
with the identity orientation, never a box recentred by a compound builder. Unconstrained chassis are
integrated over the solver's substeps like constrained ones (`AllowSubstepsForUnconstrainedBodies` true), and
gravity is the pose integrator's only velocity change. `Load` releases any earlier `Simulation` and
`BufferPool` before it builds its own, so an instance loaded twice starts from nothing (US1 scenario 9). It then
ends with a sizing step (FR-025; research R17, tasks.md T105): one `Timestep` of `maxVehicles` chassis packed in a
lattice, each overlapping its neighbours, in four fixed orientations, then `Clear` and the pair cache's mapping
cleared, so the pool already holds the buffers a full world's step takes and only their capacities survive into the
first `Begin`. `Load` and `Begin` may allocate; `Step` never does.

## Native ABI

Jolt's shim (`src/MmoEngine.SimCore.Vehicles.Jolt/native/`, C++) exports these, and Rapier's follow-up
shim the same. Every function is `extern "C"`, returns `int32`, and takes byte buffers, each a pointer
with an `int32` length (`inLen`) or capacity (`outCap`); a negative return is an error code, with a UTF-8
message at the start of `out` when `outCap` allows.

| Function | In | Out | Return |
| --- | --- | --- | --- |
| `veh_abi_version()` | | | 1 |
| `veh_identity(out, outCap)` | | the shim's identity string, for example `jolt v5.7.0 cpd=1 blue=1 fpcontract=off obj16 emmalloc` | its length |
| `veh_load(in, inLen, out, outCap)` | the load payload (below) | an error message | 0, or −1 malformed, −2 too large, −3 engine refused |
| `veh_begin(in, inLen, out, outCap)` | `u32 count`, then `count` × `u32 id` ascending | an error message | 0, or −1 not loaded, −2 malformed |
| `veh_step(in, inLen, out, outCap)` | `u32 substepLengthBits`, `u32 count`, then `count` bodies | `u32 count`, then `count` bodies | the bytes written, or −1 not begun, −2 count or IDs differ from `Begin`, −3 `outCap` too small, −4 engine fault (then `out` holds `i32 engineCode`) |

**Results**: Rapier's adapter (`RapierEngine`) maps a negative return of `veh_load` or `veh_begin` to
`LoadRefused` and one of `veh_step` to `Faulted`, each with the returned code as `EngineDetail`, except
`veh_step`'s −4, whose detail is the `i32 engineCode` the shim wrote at the start of `out`. Its own
refusals and faults carry positive details, so they never collide with the shim's negative codes; they are
`RapierEngine`'s constants: `LoadRefused` 1 (`AbiVersionDetail`: `veh_abi_version()` is not 1) and 2
(`NativeIdentityDetail`: `veh_identity` is not `RapierSettings.NativeIdentity`), neither with a load payload
sent; and `Faulted` 3 (`NotLoadedDetail`: a step before a load succeeded), 4 (`BodiesDetail`: more bodies
than the load's `maxVehicles`, or a `bodiesOut` of another length), both with no `veh_step` call, and 5
(`ReplyDetail`: a reply whose length, `u32 count` or IDs differ from the step's), each leaving `bodiesOut`
unwritten (tasks.md T117, T118; `RapierEngineTests.IdentityMismatchIsLoadRefused` and
`AdapterRefusalsHaveTheirOwnDetails`).

**Body record (56 bytes)**: `u32 id`, then 13 `f32` as raw bits: position x, y, z; orientation x, y, z,
w; linear velocity x, y, z; angular velocity x, y, z. Little-endian, no padding. The adapter writes and
reads them with `BinaryPrimitives`; no float is converted.

**Load payload**: `"VEHL"`, `u16` version 1, `u16` reserved 0; the vehicle block (`u32 maxVehicles`,
then `f32` gravity, mass, the three inertia diagonals, the three half-extents, `chassisOffsetY`,
`chassisFriction`); the engine settings as `u16 count` and `{u16 id, u32 bits}` entries, in ascending ID,
one per row of the engine's [Engine settings](#engine-settings) table; `u32 triangleCount`; then each
triangle as 9 `f32` and a `u8` kind. With the vehicle world (about 98,000 triangles) the payload is about
3.6 MB.

### Engine settings

Each native engine's settings have one numbered table. The pin file's `engineSettings` holds one member
per row, under the row's name, and is the identity input. The adapter holds the same table and values as
constants in its own namespace (`JoltSettings`, `RapierSettings`, never shared, as `IVehicleEngineCalls`
is not), because the browser host has no pin file to read; a test holds the constants equal to the
committed pin file. The shim applies every entry and hardcodes none of these settings. The history-free
mode's fixed choices (chassis convex radius 0, `CreateBodyWithID`, writes through
`GetBodyInterfaceNoLock()`) are the shim's code, covered by `adapterRevision`.

`bits` encodes a `u32` as its value, a `bool` as 0 or 1, an `f32` as the IEEE 754 single's bits of the JSON
number read as `float` (`BitConverter.SingleToUInt32Bits`), and an enum as the number this table gives it,
which is not the engine's own. The shim refuses, with −1 (malformed), an unknown ID, a repeated ID, IDs
out of ascending order or a row of the table missing. It refuses the evidence-only ID with −3 (engine
refused) in every build but `evidence-threaded`.

Jolt:

| ID | Pin-file member | Jolt setting | Type | Pinned value | `bits` |
| --- | --- | --- | --- | --- | --- |
| 1 | `numVelocitySteps` | `PhysicsSettings::mNumVelocitySteps` | `u32` | 10 | `0x0000000A` |
| 2 | `numPositionSteps` | `PhysicsSettings::mNumPositionSteps` | `u32` | 2 | `0x00000002` |
| 3 | `penetrationSlop` | `PhysicsSettings::mPenetrationSlop` | `f32` | 0.01 | `0x3C23D70A` |
| 4 | `speculativeContactDistance` | `PhysicsSettings::mSpeculativeContactDistance` | `f32` | 0.02 | `0x3CA3D70A` |
| 5 | `constraintWarmStart` | `PhysicsSettings::mConstraintWarmStart` | `bool` | false | `0x00000000` |
| 6 | `bodyPairContactCache` | `PhysicsSettings::mUseBodyPairContactCache` | `bool` | false | `0x00000000` |
| 7 | `deterministicSimulation` | `PhysicsSettings::mDeterministicSimulation` | `bool` | true | `0x00000001` |
| 8 | `collisionSteps` | `PhysicsSystem::Update`'s `inCollisionSteps` | `u32` | 1 | `0x00000001` |
| 9 | `motionQuality` | each chassis's `BodyCreationSettings::mMotionQuality` | enum: `Discrete` 0, `LinearCast` 1 | `LinearCast` | `0x00000001` |
| 10 | `allowSleeping` | each chassis's `BodyCreationSettings::mAllowSleeping` | `bool` | false | `0x00000000` |
| 100 | none (evidence only) | the `JobSystemThreadPool` thread count of the `evidence-threaded` build | `u32` | 1 or 4, from the evidence phase | the count |

Entry 100 is written only by `JoltEngineFactory.ForEvidence(calls, identity, threads)`, which the
parallel-phase evidence phase alone builds ([selection-report.md](selection-report.md#how-the-report-is-produced),
phase 10); a gameplay factory writes rows 1 to 10.

Rapier:

| ID | Pin-file member | Rapier setting | Type | Pinned value | `bits` |
| --- | --- | --- | --- | --- | --- |
| 1 | `numSolverIterations` | `IntegrationParameters::num_solver_iterations` | `u32` | 4 | `0x00000004` |
| 2 | `maxCcdSubsteps` | `IntegrationParameters::max_ccd_substeps` | `u32` | 1 | `0x00000001` |
| 3 | `ccdEnabled` | each chassis's `RigidBodyBuilder::ccd_enabled` | `bool` | true | `0x00000001` |
| 4 | `canSleep` | each chassis's `RigidBodyBuilder::can_sleep` | `bool` | false | `0x00000000` |
| 5 | `frictionCombineRule` | each collider's `friction_combine_rule` | enum: `Average` 0, `Min` 1, `Multiply` 2, `Max` 3 | `Average` | `0x00000000` |

Bepu and the fixture take no payload: their settings are in their pin files and their managed adapters.

**Engine calls**: each native adapter declares its own binding interface, `IVehicleEngineCalls`, in its
own namespace (`MmoEngine.SimCore.Vehicles.Jolt`, `MmoEngine.SimCore.Vehicles.Rapier`), never a shared
one, so no adapter references another (fit-check criterion (d), `RapierIsolationTests`). It has one member
per export, over byte spans: `int AbiVersion()`, `int Identity(Span<byte> output)`,
`int Load(ReadOnlySpan<byte> input, Span<byte> output)`, `int Begin(ReadOnlySpan<byte> input,
Span<byte> output)` and `int Step(ReadOnlySpan<byte> input, Span<byte> output)`. It is public because the
factory's public constructor takes it and two hosts outside the adapter build the factory. The adapter's
native and browser bindings implement it, and so do its tests' fakes.

**Server binding**: `JoltNative` (`[LibraryImport("libmmo_vehicles_jolt")]`, `SetLastError = false`,
pointers from `fixed` spans), resolved by `NativeLibrary.SetDllImportResolver` from the directory the
engine catalog is given (`MMO_VEHICLE_NATIVE_DIR` in CI). `JoltEngine.Create` checks `veh_abi_version()`
and `veh_identity` against the pin file's `nativeIdentity` and refuses a mismatch with `LoadRefused`.

**Browser binding**: `JoltJs`, `[SupportedOSPlatform("browser")]`:

```csharp
[JSImport("step", "mmo-vehicle-engine")]
internal static partial int Step([JSMarshalAs<JSType.MemoryView>] Span<byte> input,
                                 [JSMarshalAs<JSType.MemoryView>] Span<byte> output);
```

and the same for `load`, `begin`, `abiVersion` and `identity`. The glue
(`src/MmoEngine.SimCore.Vehicles.Jolt/native/glue/jolt-glue.mjs`, shipped as `wwwroot/engine/jolt-glue.mjs`)
exports `async function instantiate(baseUrl, expectedSha256)`, which fetches the module files, checks
`jolt-engine.wasm`'s SHA-256 against `expectedSha256` (the runtime reads it from the host's
`engine/jolt-engine.sha256`, [Runners](#runners)) and refuses a mismatch,
instantiates the module with fixed input and output areas (8 MiB and 1 MiB, no memory growth), and
returns `{ load, begin, step, abiVersion, identity }`. Each function copies `inView` into the input area
with `inView.copyTo(...)`, calls the export, and copies the result back with `outView.set(...)` before it
returns, because a MemoryView is valid only during the call (research R14).

**Binding choice**: the adapter makes no platform query, because `OperatingSystem` stays at Error
under MMO1008 (FR-004). `JoltEngineFactory(IVehicleEngineCalls calls, EngineIdentity identity)` takes
its binding from the host that builds it, and each host knows its platform: the server's
`EngineCatalog` (`src/MmoEngine.SimCore.Vehicles.Server/`, not analyzed) passes `JoltNativeCalls`, and
the Jolt browser host's `Program.cs` (`src/MmoEngine.SimCore.Vehicles.Jolt.Wasm/`, not analyzed)
passes `JoltJsCalls`, which is `[SupportedOSPlatform("browser")]`. Rapier's adapter has the same shape
(`RapierNativeCalls`, `RapierJsCalls`); while Rapier is not built, no host constructs it. Its identity
check runs before the first load payload crosses, against `RapierSettings.NativeIdentity`, a constant
equal to `rapier.json`'s `nativeIdentity` (which starts `rapier 0.36.1`) for the reason the settings are
constants: `veh_abi_version()` must be 1 and `veh_identity` must return exactly that string, compared
ordinally, or the load is `LoadRefused` and no payload reaches the shim (tasks.md T117). The
marshalling (`JoltEngine`) is the same code in both builds.

## Browser hosts

One host per engine, each a `Microsoft.NET.Sdk.WebAssembly` project with 015's settings (`Exe`,
`AllowUnsafeBlocks`, `InvariantGlobalization` from `Directory.Build.props`, `Program.Main` returning 0):

| Host | Engine files under `wwwroot/engine/` |
| --- | --- |
| `src/MmoEngine.SimCore.Vehicles.Fixture.Wasm/` | none |
| `src/MmoEngine.SimCore.Vehicles.Bepu.Wasm/` | none (Bepu's assemblies are in `_framework/`) |
| `src/MmoEngine.SimCore.Vehicles.Jolt.Wasm/` | `jolt-engine.mjs`, `jolt-engine.wasm`, `jolt-glue.mjs`, `jolt-engine.sha256` (copied from the `vehicle-engines` artifact by an MSBuild item; a missing file fails the publish). `build.sh` writes all four into `<out>/jolt/browser/`. Emscripten writes the module and its loader (`-o jolt-engine.mjs`). The glue is copied from `native/glue/jolt-glue.mjs`. `jolt-engine.sha256` holds the 64 lowercase hex digits of `jolt-engine.wasm`'s SHA-256 and a newline |

Each host's exports, `VehicleExports`, are one-line delegations to a `BatchStepper` built with the
host's engine factory (`new BatchStepper(32, factory)`) and to `StreamRunner`:

| Export | Delegates to |
| --- | --- |
| `LoadCollision(byte[])`, `LoadConfig(byte[])`, `Reset(byte[], long)`, `CommandBuffer()`, `ReportBuffer()`, `StepQueued(int)` | `BatchStepper`, as 015 ([wasm-api.md](../../015-shared-simulation-core/contracts/wasm-api.md)) |
| `LoadVehicleConfig(byte[])` | `BatchStepper.LoadVehicleConfig` |
| `RunStream(byte[] stream, byte[] collision, int perturbStep)` | `StreamRunner.Run(stream, collision, factory, perturbStep)`, the collision file overload |
| `RunWindow(byte[] stream, byte[] collision, byte[] startState, int startStep, int count, int perturbStep)` | `StreamRunner.RunWindow`'s collision file overload with the host's factory; a negative `startStep` is an `ArgumentOutOfRangeException` before any step, and any other is passed as `(uint)startStep` ([vehicle-formats.md](vehicle-formats.md#api)) |
| `EngineIdentity()` | the factory's identity as `u8 engine, u8 releaseLength, release, u64 fingerprint` |

`BatchStepper`'s changes: a vehicle configuration loaded with `LoadVehicleConfig` makes `Reset` read a
version 2 state; `StepQueued` then applies each queued command to the first vehicle (lowest ID) and the
neutral input to every other vehicle and character; its records use the version 2 record layout. With no
vehicle configuration it behaves exactly as in 015. The hosts call `LoadVehicleConfig` after `LoadConfig`, since the
guard checks the block at the configuration's step rate; like every load call it discards the world, so after a
refused block (`ConfigInvalid`, one `path: message` line per error) `StepQueued` returns `NotReady` until the next
loads and `Reset`. `LoadConfig` discards a loaded vehicle configuration, which was checked at the previous rate, and
`LoadVehicleConfig` returns `NotReady` (text length 0) when no configuration is loaded or the stepper has no engine
factory. `BatchStepper` owns the engine of each world it builds: it disposes the previous one when it builds
a new world (and the new one when that world's constructor refuses it), and is `IDisposable` to dispose the last
(Ownership above; `BatchStepperVehicleTests`); after `Dispose` the load calls throw `ObjectDisposedException`. An
engine that refuses `Load` or `Begin` makes `Reset` throw `InvalidOperationException`, as `SimWorld` does, leaving
no world to step.

**The `fixture-perturbed` candidate** (fault `browser-perturb-step-15`, identity-preserving) is the
fixture engine whose browser builds perturb `vehicles[0].position.x` by one ulp at step 15 of
`flat-accel-30hz` (US2 scenario 9). `simcore agreement prepare --engine fixture --fault
browser-perturb-step-15` writes `"injectedFault": { "fault": "browser-perturb-step-15", "stream":
"flat-accel-30hz", "step": 15 }` into its manifest, and the runners pass that step as `perturbStep` to every
`RunStream` of that stream (never to `RunWindow`), while the server records stay unperturbed; so every
required build of every mode is Diverged (`RecordDiverged`) at step 15 and the windowed runs still match.
`--fault browser-hidden-accumulator` writes `{ "fault": "browser-hidden-accumulator", "stream":
"flat-accel-30hz", "step": 16 }`, and the runners pass that step to every `RunWindow` of that stream (never
to `RunStream`): the records match and the window restarted at step 15 differs from step 16 on, so every
required build is Diverged (`ResetDiverged`). The selection's fixture pair uses the first fault; the second
is a fault-table input of the selection tests and the runner tests.

## Runners

Additive changes in `tools/agreement/` (research R15):

| File | Change |
| --- | --- |
| `lib/runtime.mjs` | `bootRuntime(url, { jiterpreter, assembly, exportsPath, engineGlue, engineSha256 })`; the defaults are 015's assembly and exports path and no glue; with `engineGlue`, it reads the hash file `engineSha256` names (the manifest's `host.engineSha256`), imports the glue, awaits `instantiate(baseUrl, <that hash>)`, and calls `runtime.setModuleImports('mmo-vehicle-engine', imports)` before returning; no engine's file name is written in the runner; `readRecords(bytes, layout = 1)` reads layout 2 records too |
| `lib/server.mjs` | `GET /engine/*` from `<app>/engine/`; `WORKER_BUILDS` adds `chromium-worker-relinked` and `chromium-worker-aot`; the PUT rule also accepts `<stream>.windows` and `<stream>.windows.error.txt` |
| `node/agreement.test.mjs` | `NODE_BUILDS` adds `node-interp-relinked-nojit`; with a manifest version 2 it boots the manifest's host assembly and glue, runs `RunStream` per stream, the batch check, the perturbation check, the refusal checks and the windowed runs (`<build>/<stream>.windows`), passing the manifest's `injectedFault` step as `perturbStep` to `RunStream` for `browser-perturb-step-15` and to `RunWindow` for `browser-hidden-accumulator`, and `-1` otherwise |
| `specs/worker.spec.mjs` | the Worker build name is `chromium-worker`, `chromium-worker-relinked` or `chromium-worker-aot` from `AGREEMENT_MODE` (`interp-prebuilt` when unset); with a manifest version 2, the same checks as Node |
| `web/worker.mjs` | keeps `addEventListener('message', …)` and never sets `self.onmessage` before importing `dotnet.js` |
| `lib/measure-vehicles.mjs` (new) | the vehicle measurement: download, cold starts and step costs per candidate and mode ([selection-report.md](selection-report.md#measurements)) |

A `.windows` file is, per window in order, `u32 startStep | u32 recordCount | records (layout 2)`. The server's,
`server/<stream>.windows`, is its records cut into windows of the stream's `windowSteps` from its initial step S₀ (start
steps S₀, S₀ + W, …, the last window shorter when W does not divide the step count).

## Engine identity

`simcore/vehicles/engines/<engine>.json`, one per engine (`bepu`, `jolt`, `rapier`, `fixture`):

```json
{
  "formatVersion": 1,
  "engine": "jolt",
  "release": "v5.7.0",
  "adapterRevision": 1,
  "sources": {
    "repository": "https://github.com/jrouwe/JoltPhysics",
    "commit": "cf16769bb0ede9c45d57d06068ff0689e9702f5c",
    "tree": "47f0b9a2d9a830c64c3a729b372e0c951a4c1daa",
    "paths": ["Jolt/", "Build/CMakeLists.txt", "LICENSE"]
  },
  "toolchains": {
    "nativeCompiler": "clang version 18.1.3",
    "emscripten": {
      "version": "3.1.56",
      "packages": [
        { "id": "Microsoft.NET.Runtime.Emscripten.3.1.56.Sdk.linux-x64", "version": "10.0.15", "sha512": "<from the restore>" },
        { "id": "Microsoft.NET.Runtime.Emscripten.3.1.56.Cache.linux-x64", "version": "10.0.15", "sha512": "<from the restore>" },
        { "id": "Microsoft.NET.Runtime.Emscripten.3.1.56.Node.linux-x64", "version": "10.0.15", "sha512": "<from the restore>" }
      ]
    }
  },
  "buildSettings": {
    "cmake": ["-DCROSS_PLATFORM_DETERMINISTIC=ON", "-DCMAKE_BUILD_TYPE=Distribution", "-DOBJECT_LAYER_BITS=16"],
    "defines": ["JPH_PLATFORM_BLUE", "JPH_CROSS_PLATFORM_DETERMINISTIC", "JPH_OBJECT_LAYER_BITS=16"],
    "flags": ["-ffp-contract=off", "-fno-exceptions", "-fno-rtti"],
    "browserFlags": ["-O3", "-msimd128", "-sMALLOC=emmalloc", "-sALLOW_MEMORY_GROWTH=0"]
  },
  "engineSettings": { "numVelocitySteps": 10, "numPositionSteps": 2, "penetrationSlop": 0.01, "speculativeContactDistance": 0.02, "constraintWarmStart": false, "bodyPairContactCache": false, "deterministicSimulation": true, "collisionSteps": 1, "motionQuality": "LinearCast", "allowSleeping": false },
  "historyFreeMode": "persistent-bodies-state-written-each-substep",
  "nativeIdentity": "jolt v5.7.0 cpd=1 blue=1 fpcontract=off obj16 emmalloc",
  "identityInputs": [
    "src/MmoEngine.SimCore.Vehicles.Jolt/native/build.sh",
    "src/MmoEngine.SimCore.Vehicles.Jolt/native/CMakeLists.txt",
    "src/MmoEngine.SimCore.Vehicles.Jolt/native/include/Jolt/Core/PlatformBlue.h"
  ]
}
```

The block above is illustrative: the `sha512` values are written by the implementing task from the
restore's `.nupkg.sha512` files. Bepu's pin file names `BepuPhysics` and `BepuUtilities` 2.5.0-beta.33
with their nupkg SHA-256s, its `packages.lock.json` as an identity input, its engine settings, its history-free
mode and `vectorPin: "DOTNET_PreferredVectorBitWidth=128"`. The fixture's names its fault and its model
settings.

**Fingerprint** (`EngineIdentityFingerprint.Compute`, `src/MmoEngine.SimCore.Vehicles.Server/`):
XxHash64 (seed 0) over the pin file's canonical JSON (members in file order, no whitespace between tokens,
numbers and strings as the file writes them, then one LF) followed,
for each path in `identityInputs` in order, by the path's UTF-8 bytes, a zero byte and the file's SHA-256.
For the fixture, the canonical JSON leaves out the pin file's `fault` member. The fault in effect follows,
as its code's UTF-8 bytes and a zero byte, unless it is `none` or identity-preserving. The fault in effect
is `--fault` when given, else that member. So a model fault changes the fixture's identity, while
`fixture-perturbed` keeps `fixture`'s identity and its streams.
`simcore vehicles identity --engine <engine>` prints `<engine> <release> <fingerprint>`. CI uses it as
the cache key and passes the fingerprint to `build.sh` and `publish-host.sh` (`--fingerprint`), which
record it in each build outcome. The selection checks every `Built` artifact's recorded fingerprint
against it. A mismatch is `BuildFailed` at step `fingerprint`
([selection-report.md](selection-report.md#build-outcome-files)).

## Analyzer

The determinism analyzer (015's MMO1001–MMO1009) is attached to every adapter project and to the fixture
engine with 015's wiring (`OutputItemType="Analyzer" ReferenceOutputAssembly="false"`), every rule at
Error, with one declared exemption per adapter (FR-004). The exemption is an MSBuild property in the
adapter's project file, `<MmoDeterminismExemption>`, made visible to the analyzer with
`<CompilerVisibleProperty Include="MmoDeterminismExemption" />` and read from
`build_property.MmoDeterminismExemption`. Its value names one rule and the members it admits, for example
`MMO1008:interop`. 015's suppression rules still hold: an exemption is not a suppression, `.editorconfig`
severities and `[SuppressMessage]` still hide nothing from the backstop, and the core and the fixture
declare none (an architecture test reads every project file and allows the property only in the three
adapters, with exactly these values).

| Project | `MmoDeterminismExemption` | Members admitted |
| --- | --- | --- |
| `MmoEngine.SimCore.Vehicles.Fixture` | none | |
| `MmoEngine.SimCore.Vehicles.Bepu` | `MMO1001:system-numerics` | `System.Numerics.Vector3`, `Quaternion` and `Vector<T>` as types, wherever Bepu's API and callbacks use them, the lanes of BepuUtilities' wide types (`Vector3Wide`, `QuaternionWide`, `BodyVelocityWide`) included, and only the members of those types in the [member allowlist](#numerics-member-allowlist) below; the wide types are not MMO1001 types themselves, and no other System.Numerics type or System.Runtime.Intrinsics member is admitted |
| `MmoEngine.SimCore.Vehicles.Jolt`, `.Rapier` | `MMO1008:interop` | `extern` and `[LibraryImport]` declarations, `NativeLibrary`, `Marshal`, and in the browser build `[JSImport]` declarations with the generator's `JSFunctionBinding` and `JSMarshalerArgument` code and, only in the JSImport generator's own output (the tree whose path ends `Microsoft.Interop.JavaScript.JSImportGenerator/JSImports.g.cs`), its `Unsafe.SkipInit` calls (FR-004: "the interop code their generator emits"); `Unsafe` stays at Error in every other tree; no platform query (`OperatingSystem` stays at Error, and the hosts pass the binding in, [Native ABI](#native-abi)) |

MMO1006 (locks) is never exempt. A `[JSImport]` declaration is MMO1008 without the exemption, beside
`[LibraryImport]` (016 adds `JSImportAttribute` to the platform-path attributes; the core declares none).
The analyzer's backstop test compiles each adapter's sources and requires zero diagnostics outside its
declared exemption, suppressed ones included (`AdapterBackstopTests`,
`tests/MmoEngine.SimCore.Analyzers.Tests/`). It compiles as the build does: against the core (compiled in
memory from its committed sources) and the adapter's package references (Bepu's two assemblies), with the
project's options (`AllowUnsafeBlocks` for Jolt and Rapier), and with the interop source generators run,
so their output is analyzed too. The wasm hosts stay outside the
analyzer, as 015's host does.

### Numerics member allowlist

`MMO1001:system-numerics` admits a member of `Vector3`, `Quaternion` or `Vector<T>` only when it is listed
here, by name with every overload (`Tables.SystemNumericsAdmittedMembers`). The list mirrors the
[Vector128 allowlist](../../015-shared-simulation-core/contracts/analyzer-rules.md#vector128-allowlist-mmo1001):
data carriers and lane-wise exact arithmetic.

| Type | Admitted members |
| --- | --- |
| `Vector3` | constructors, `Create`, `X`, `Y`, `Z`, `Zero`, `One`, `UnitX`, `UnitY`, `UnitZ`, the indexer (`Item`), the operators `+`, `-`, `*`, `/`, unary `-`, unary `+`, `==`, `!=`, and `Add`, `Subtract`, `Multiply`, `Divide`, `Negate`, `Abs`, `SquareRoot` |
| `Quaternion` | constructors, `Create`, `X`, `Y`, `Z`, `W`, `Zero`, `Identity`, the indexer (`Item`), the operators `+`, `-`, unary `-`, `==`, `!=`, and `Add`, `Subtract`, `Negate`, `Conjugate` |
| `Vector<T>` | constructors, `Zero`, `One`, `AllBitsSet`, `Count` (Bepu's vector pin fixes it at 4, research R8), the indexer (`Item`), and the operators `+`, `-`, `*`, `/`, unary `-`, unary `+`, `&`, `\|`, `^`, `~`, `==`, `!=` |

Every other member of these types reports MMO1001 under the exemption, as without it (and the fused
members, `FusedMultiplyAdd` and `MultiplyAddEstimate`, MMO1003). That includes the members whose .NET 10
bodies reach `MultiplyAddEstimate`, which is fused on x64 with FMA and unfused in WebAssembly
(`Quaternion`'s quaternion `*` and `Multiply`, `Concatenate`, `Divide`, `/` and `Lerp`; `Vector3.Transform`,
`TransformNormal`, `Reflect` and `Lerp`), the ones that reach platform trigonometry or polynomials
(`Slerp`, `CreateFromAxisAngle`, `CreateFromYawPitchRoll`, `Vector3.Sin`, `Cos`, `SinCos`, `Exp`, `Log`,
`Log2`, `Hypot`), the horizontal ones (`Dot`, `Cross`, `Length`, `LengthSquared`, `Normalize`,
`Distance`, `DistanceSquared`, `Inverse`), the float `Min`, `Max` and `Clamp`, the instance `Equals`,
`GetHashCode` and `ToString`, and every member a later runtime adds. `Quaternion`'s `*` and `Multiply` are
not admitted even by a scalar, because their quaternion overloads are not lane-wise. A member of an
admitted type whose signature names another vector type (`new Vector3(Vector2, float)`) still reports for
that type. A conversion is checked by its target type, so `Vector<T>`'s explicit reinterpreting
conversions are admitted with the type. `NumericsAllowlistTests`
(`tests/MmoEngine.SimCore.Analyzers.Tests/`) pins the list against this table, shows each entry admitted
and the other members reported, and scans every listed member's IL in the running runtime: a listed
member that reaches a fused, estimated, transcendental, horizontal or float minimum or maximum operation
fails it, so a runtime upgrade cannot reopen the gap.
