# Data Model: Vehicle Physics Engine Selection

The entities this feature adds to feature 015's shared core and tooling. 015's entities
([../015-shared-simulation-core/data-model.md](../015-shared-simulation-core/data-model.md)) are unchanged
unless a section below says it extends one. Byte layouts are in
[contracts/vehicle-formats.md](contracts/vehicle-formats.md); JSON shapes are in the other contracts.

## Conventions

- 015's frame: Y up, metres, seconds, radians inside the core; yaw 0 faces +Z. A vehicle's forward axis
  is its local +Z, its up axis local +Y and its right axis local +X.
- Every float in core state is IEEE 754 binary32, finite and never −0 once committed (015 FR-016,
  FR-017). Tool code (checks, divergence, decision) computes in `double` or `decimal` from those bits.
- Vehicle IDs are `u32` in [1, 65535], unique within a world, strictly ascending in every list.
- Every core loop has a fixed bound (015 FR-005). The vehicle step allocates nothing after the world is
  created (FR-025).
- "Core" means `src/MmoEngine.SimCore/` under the full analyzer; "tool code" means the server-only
  assemblies `MmoEngine.SimCore.Vehicles.Server`, `MmoEngine.SimCore.Vehicles.Selection` and the CLI.

## Ownership

| State | Owner | Writer |
| --- | --- | --- |
| Vehicle state in a world | the world (`SimWorld`) | `SimWorld.Step`, `SimWorld.Reset` |
| Engine world (bodies, statics) | the adapter instance the world was created with | the adapter, inside `Load` and `Step` only |
| Vehicle configuration | the compiled configuration (`CompiledVehicleConfig`) | built once from a validated block |
| Committed vehicle streams | `simcore/vehicles/streams/<engine>/` | `simcore streams record --engine <engine> --reason` only |
| Selection report, decision record | `simcore/vehicles/selection/` | committed by an agent from the `vehicle-selection` artifact and `simcore vehicles decide` |

In the continent server (sub-spec 5) the region that owns the vehicles owns the world and its engine; in
the client, the Worker that predicts its own vehicle. Engines step on the calling thread only, so in a
parallel Movement phase a region's whole vehicle world is one worker's slice.

## Vehicle configuration

The optional `vehicles` section of the simulation configuration JSON
(`simcore/vehicles/config/default.json` holds 015's sections plus this one). A configuration without it
is valid and means no vehicles (FR-005). In a recorded stream it travels as the **vehicle config block**,
separate from 015's config block, whose field table stays as stream version 1 pins it. The rule table
(field IDs, kinds, ranges, placeholders, relations) is [contracts/vehicle-config.md](contracts/vehicle-config.md).

| Group | Fields |
| --- | --- |
| World | `maxVehicles`, `gravity` |
| Chassis | `massKg`, `chassisHalfExtents.{x,y,z}`, `chassisOffsetY`, `chassisFriction` |
| Wheels | `wheels[0..3].attach.{x,y,z}` (front left, front right, rear left, rear right), `wheelRadius` |
| Suspension | `suspensionRestLength`, `suspensionTravel`, `suspensionStiffness`, `suspensionDamping` |
| Tires | `tireGrip`, `tireSolverIterations` |
| Drive | `driveForce`, `topSpeed`, `driveCutbackFraction`, `reverseDriveForce`, `reverseTopSpeed`, `reverseEngageSpeed`, `brakeDeceleration` |
| Steering | `maxSteerAngleDeg`, `steerRateDegPerSecond` |
| Solver | `substeps` (K), `contactTolerance` |

### CompiledVehicleConfig

Built by `VehicleConfigGuard.Check` then `CompiledVehicleConfig.Create(vehicleConfig, stepRateHz)`, once
per world. The vehicle step reads only this. Besides the derived values below it carries every field's value
as validated (`Gravity`, `MassKg`, `ChassisHalfExtents`, `WheelAttach` for the four wheels and so on), the rate
it was compiled at, and `Config`, a deep copy of the configuration for recorders.

| Field | Derivation |
| --- | --- |
| `SubstepLength` | `1f / stepRateHz / substeps` (015's step length divided by K) |
| `Inertia` (diagonal, kg·m²) | the box about its centre (m/12 · (h_y² + h_z²)·4 and so on) plus the parallel-axis term m·d² on the X and Z axes for the vertical offset d |
| `InverseInertia` | the reciprocal of each diagonal entry |
| `MaxSteerAngle`, `SteerRatePerSubstep` | from degrees through `SimMath` (015's angle rules) |
| `WheelRayLength` | `suspensionRestLength + wheelRadius` |
| `Wheelbase`, `Track` | front z − rear z (VR01 makes each axle's z unique); the front axle's right x − left x, positive with +X right |
| `SpawnCompression` | m·g / (4k): the static-equilibrium compression the scenario builders spawn with |

## Engine identity

| Field | Type | Rule |
| --- | --- | --- |
| `Engine` | `u8` code | 1 Bepu, 2 Jolt, 3 Rapier, 255 Fixture |
| `Release` | printable ASCII (0x21–0x7E), 1 to 32 bytes | the pinned release, for example `2.5.0-beta.33`, `v5.7.0`, `0.36.1`, `fixture-1`; checked when an identity is constructed, the version 2 header's rule |
| `Fingerprint` | `u64` | XxHash64 over the pin file and its listed build inputs ([contracts/engine-adapter.md](contracts/engine-adapter.md#engine-identity)); for the fixture, over its pin file without its `fault` member, then the fault in effect (`--fault` or that member) unless it is `none` or identity-preserving |

Two identities are equal when all three fields are. Every vehicle stream carries the identity it was
recorded with; a stream whose identity differs from the build's is NotComparable (FR-014).

## Vehicle state

One vehicle, inside canonical state version 2 (FR-012).

| Field | Type | Real state or output | Rule |
| --- | --- | --- | --- |
| `Id` | `u32` | identity | [1, 65535], strictly ascending |
| `Position` | 3 × `f32` | real | the centre of mass, world frame; inside the playable area, else the step faults (`VehicleOutOfBounds`) |
| `Orientation` | 4 × `f32` (x, y, z, w) | real | the engine's own bits; \|q\|² within [0.998, 1.002] on load (contracts/vehicle-formats.md) |
| `LinearVelocity` | 3 × `f32` | real | m/s, world frame |
| `AngularVelocity` | 3 × `f32` | real | rad/s, world frame |
| `Wheels[4]` | `WheelState` | | front left, front right, rear left, rear right |
| `LastSequence` | `u32` | real | the sequence of the last applied command; 0 before the first |

`WheelState`:

| Field | Type | Real state or output | Rule |
| --- | --- | --- | --- |
| `SteeringAngle` | `f32` | real | radians, within ±`MaxSteerAngle`; 0 on the rear wheels |
| `Spin` | `f32` | output | rad/s: forward contact speed / radius in contact, held while airborne; never read by a force |
| `Compression` | `f32` | real | `rest − length` capped at `suspensionTravel`, so in [0, `suspensionTravel`], where length = (ray hit distance − radius) clamped to [rest − travel, rest], and 0 when the ray misses (the cap catches a bottomed-out wheel's rest − (rest − travel), which float rounding can put one step above the travel, and leaves every other value's bits unchanged); the next substep's damping reads its change as ṡ |
| `Contact` | `u8` | output | 1 when the wheel's ray hit, else 0 |

A vehicle that rolls onto its roof or side stays valid and keeps stepping (spec Edge Cases).

## Vehicle body (the adapter's crossing)

What the core hands an adapter and reads back each substep, in ascending vehicle ID
([contracts/engine-adapter.md](contracts/engine-adapter.md)):

| Field | Type |
| --- | --- |
| `Id` | `u32` |
| `Position` | 3 × `f32` (centre of mass) |
| `Orientation` | 4 × `f32` |
| `LinearVelocity` | 3 × `f32` |
| `AngularVelocity` | 3 × `f32` |

The wheel state never crosses: it is the core's.

## Vehicle commands

Each vehicle is driven by 015's input command version 1 (17 bytes), validated by 015's rules (015 FR-019)
against the vehicle's `LastSequence` and `input.weaponSlots` before it affects state (FR-008). A rejected
command is recorded with 015's `InputRejection` code in the vehicle input-rejection events, and the vehicle
steps with the neutral input.

| Buttons held | Effect |
| --- | --- |
| `Forward` | throttle: drive force forward, cut back over the last `driveCutbackFraction` of `topSpeed`, split equally over the four wheels, each wheel in contact transmitting its quarter |
| `Back` | brake while the forward speed is above `reverseEngageSpeed`; reverse drive (up to `reverseTopSpeed`, split over the wheels as `Forward`'s) once it is at or below it |
| `Forward` and `Back` | brake (Back wins) |
| `Left` / `Right` | steering target −/+`MaxSteerAngle` (both or neither: 0), approached at `steerRateDegPerSecond` |
| any other bit | no effect on a vehicle |

## World step order (extends 015)

`SimWorld.Step(commands)` for a world created with a vehicle configuration and an engine. 015's stages 1
to 5 run first, unchanged and independent of vehicles (characters and vehicles do not interact in this
slice). Then:

| # | Stage | Reads | Writes |
| --- | --- | --- | --- |
| V1 | Validate vehicle commands, ascending vehicle ID | vehicle commands, each `LastSequence`, `input.weaponSlots` | per vehicle the accepted or neutral input; vehicle input-rejection events |
| V2 | For each substep k = 1..K: wheel model, ascending vehicle ID | vehicle bodies and wheels, inputs, `CompiledVehicleConfig`, the collision world (`SegmentQuery`) | steering angles, compression, contact, spin; chassis velocities after the tire and suspension impulses |
| V3 | For each substep: engine step | the bodies after V2 | the bodies after integration and contacts (`IVehicleEngine.Step`) |
| V4 | Bounds | the bodies after the last substep | `VehicleOutOfBounds` fault naming `vehicles[i].position.x` (or `.z`, `.y`): x or z outside the heightfield's X–Z extent (015's playable area, its edges inside), or \|y\| above 8192 m; within a vehicle x, then z, then y, and the lowest vehicle index first |
| V5 | Vehicle contacts, ascending (lower ID, higher ID) | the previous and the next vehicle poses, chassis dimensions, `contactTolerance` | vehicle contact events |

015's stage 6 (canonicalise, check, serialise, hash) then covers the version 2 state, and stage 7 commits.
A fault at any stage, an engine fault included (`EngineFault`, with the engine's code), commits nothing.

## Step events and faults (extends 015)

| List | Record | Order |
| --- | --- | --- |
| `events.vehicleContacts` | lower vehicle ID, higher vehicle ID | ascending pair |
| `events.vehicleInputRejections` | vehicle ID, `InputRejection` code | ascending vehicle ID |

`StepFaultCode` gains `VehicleOutOfBounds` and `EngineFault`; 015's `None`, `NonFinite` and
`QueryCapacityExceeded` are unchanged.

## Version 2 formats (summary)

| Format | Version | Changes from 015 |
| --- | --- | --- |
| Canonical state | 2 | version 1's bytes, then the vehicle part ([contracts/vehicle-formats.md](contracts/vehicle-formats.md#canonical-state-version-2)) |
| Version 1 part hash | — | XxHash64 (seed 0) of the version 1 prefix |
| Step record | 2 (version 2 streams only) | `u32 step | u32 stateLength | state | u64 hash | u64 v1PartHash` |
| Recorded stream | 2 | a 116-byte header with the engine identity and the vehicle rules revision; a vehicle config block; the initial state in version 2; commands to characters and vehicles; both expected hashes per step |
| Vehicle config block | 1 | 015's entry encoding, sections 8 and 9 |
| Agreement manifest | 2 | the engine, the vehicle rules revision, the modes and their builds, windows |
| Input command, collision data | 1 | unchanged |

`SimCoreVersion.RulesRevision` stays 1. `SimCoreVersion.VehicleRulesRevision` (`u32`, starts at 1) names
the vehicle rules: the command mapping, the wheel model, contact derivation and the bounds fault.

## Vehicle test world

`simcore/vehicles/content/vehicle-world.mmcd`, `MMCD` version 1, generated by `VehicleWorldGenerator`
(`src/MmoEngine.SimCore.Vehicles.Server/`) from seed `0x5645484943313600` and reproduced byte for byte by
`simcore vehicles content generate`. Placeholder layout (research R21):

| Zone | Extent (x, z in metres; the heightfield spans x ∈ [0, 512], z ∈ [0, 384]) | Terrain | Meshes | Used by |
| --- | --- | --- | --- | --- |
| Flat lane | x ∈ [40, 440], z ∈ [16, 40] | flat at y = 0 | the thin wall: 0.1 m thick, 3 m tall, 20 m wide, across the lane at x = 430 | flat runs, braking, `thin-wall` |
| Turning pad | x ∈ [40, 100], z ∈ [60, 120] | flat | none | `turning-circle` |
| Rolling terrain | x ∈ [120, 380], z ∈ [60, 180] | sum of sines, 0.5–1.5 m amplitude, 20–60 m wavelengths, blending to flat at the edges | none | `rolling-terrain` |
| Ramp | x ∈ [400, 500], z ∈ [60, 120] | flat | a ramp 10 m long, 6 m wide, rising 1.6 m to a sharp lip at x = 430, flat landing beyond | `ramp-jump` |
| Arena | x ∈ [40, 160], z ∈ [220, 340] | flat | none | collisions, `pile-up`, generated streams, benchmarks |
| Enclosure | the heightfield's border | | 3 m walls, 0.5 m thick, around the whole world | every stream |

Every flat zone has no mesh within its extent except the one named, so the ideals of US1 scenarios 1 to 3
are not disturbed by terrain.

The generator settles what the table leaves open (plan.md, T045): 2 m cells (257 × 193 samples) and an 8 m
grid; ground flat at y = 0 outside the rolling terrain; the thin wall's near face at x = 430 (x ∈ [430, 430.1],
z ∈ [18, 38]); the ramp centred in its zone (x ∈ [420, 430], z ∈ [87, 93]), a vertical face at its lip; the
enclosure inside the heightfield along its border, the X sides over the full Z range and the Z sides between
them, its long faces split into 16 m panels; and the rolling terrain as three sines, along X, Z and the
diagonal, with wavelengths drawn from the seed in whole metres from 20 to 60 and phases from the seed, faded by
a smoothstep over the 20 m inside each edge and scaled to a 1.0 m peak, using the core's bit-exact `SimMath.Sin`.
Mesh IDs: 1 the thin wall, 2 the ramp, 3 to 6 the enclosure sides x = 0, x = 512, z = 0 and z = 384.

## Vehicle scenarios

`VehicleScenarioCatalog` (`src/MmoEngine.SimCore.Vehicles.Server/`) defines the named streams; each is
recorded per candidate. Speeds and steps are placeholders. Every vehicle spawns at its static-equilibrium
compression (`SpawnCompression`), upright, unless the row says otherwise.

| Stream | Rate | Vehicles and commands | Backs |
| --- | --- | --- | --- |
| `flat-accel-20hz`, `flat-accel-30hz`, `flat-accel-60hz` | 20, 30, 60 Hz | one vehicle at rest in the lane; `Forward` for 10 s | US1.1, US1.9 |
| `brake-to-stop` | 30 Hz | one vehicle; `Forward` until it is within 1% of top speed (recorded), then `Back` until at rest, then 1 s with no button | US1.2 |
| `turning-circle` | 30 Hz | one vehicle at 5 m/s on the pad; `Right` held 15 s; `Forward` on exactly the steps that start below 5 m/s (the recording governor, US1.3) | US1.3 |
| `rolling-terrain` | 30 Hz | one vehicle; `Forward` 30 s, steered across the rolling zone along +X, then round a circle whose first quarter crosses it diagonally | US1.4 |
| `ramp-jump` | 30 Hz | one vehicle starting 60 m before the lip; `Forward` until 15 m/s (recorded), then held; 8 s | US1.5 |
| `collide-head-on` | 30 Hz | two vehicles 40 m apart in the arena, facing, coasting at 8 m/s each | US1.6 |
| `collide-side` | 30 Hz | one at rest broadside; one coasting at 8 m/s into its side | US1.6 |
| `collide-rear` | 30 Hz | two in line, coasting at 12 and 4 m/s | US1.6 |
| `pile-up` | 30 Hz | four vehicles converging on the arena centre at 8 m/s | US1.6 (its event and penetration clauses; the closing-speed clause is the two-vehicle streams', plan.md's T072 decision), FR-010 |
| `thin-wall` | 30 Hz | one vehicle at top speed 30 m before the wall; `Forward` held | US1.7 |
| `rejected-commands` | 30 Hz | one vehicle; commands with unknown button bits, pitch out of range, a slot outside `input.weaponSlots` and a repeated sequence, between valid ones | US1.11 |
| `characters-and-vehicles` | 30 Hz | two characters from 015's flat-run start set on the vehicle world, and two vehicles in the arena | US7.7 |

The catalog settles what the table leaves open (plan.md, T069). Every step carries one command per vehicle:
valid, its sequence one more than the vehicle's last applied one, the step number as the client step, yaw,
pitch and slot 0, and no button for a coasting vehicle. The lane runs (`flat-accel-*`, `brake-to-stop`,
`rejected-commands`) start at rest at (60, 28) facing +X. `brake-to-stop` switches to `Back` at the first step
that starts at 0.99 × top speed or more and holds it through the first step that ends below 0.1 m/s; its last
second holds no button, since `Back` at rest engages reverse; and each phase ends after 15 s at the latest, so
an engine that never reaches the speed or never stops still records a stream whose check fails.
`turning-circle` starts on the pad at (70, 90) facing +Z. `rolling-terrain` starts at rest at (110, 85) facing
+X; its course follows z = 85 until x = 245 and then the circle of radius 130 m about (245, 215), anticlockwise
seen from above, steered toward a point 30 m ahead with a 1° dead band, a steering button being pressed only
while the front wheels are steered less than 4.5° to that side (so at most 6° at 30 Hz). `ramp-jump` starts at
(370, 90). The collision streams last 5 s in the arena: head-on from (100, 260) facing +Z and (100, 300) facing
−Z; side-on with the struck vehicle at the centre facing +Z and the striker at (120, 280) facing −X; rear-on
with vehicles facing +Z at (100, 240), 12 m/s, and (100, 260), 4 m/s; and the pile-up from 24 m on the
centre's four axes. `thin-wall` starts at (400, 28) and lasts 3 s. `rejected-commands` holds `Forward` for 2 s,
its invalid commands at steps 10, 20, 30 and 40 (a reserved button bit, pitch 16385, slot `input.weaponSlots`,
a repeated sequence), each holding `Back` and `Left`. `characters-and-vehicles` lasts 5 s: its characters
stand at 015's flat-run start (4, 0.01, 16) and 4 m to its +X side, facing +Z and holding `Forward`, and its
vehicles at (80, 240) and (120, 240) facing +Z hold `Forward`.

Generated streams `vseed-001` to `vseed-050` (research R21): 8 vehicles in the arena, 20 s of simulated
time (20 × rate steps), the rate `{20, 30, 60}[seed % 3]` Hz, every draw `SplitMix64.At(seed, counter)`.
*Changed in the pre-implementation analysis (tasks.md T047a; research R21, Measured on the fixture):* the
command rule is "lanes, then roam":

| Item | Rule |
| --- | --- |
| Vehicles | IDs 1 to 8, upright at `SpawnCompression`, at rest, wheels in contact. Vehicle index i (0 to 7) is in lane x = 55 + 30 × (i mod 4); indexes 0 to 3 start at z = 222.25 heading +Z (orientation (0, 0, 0, 1)), indexes 4 to 7 at z = 337.75 heading −Z (orientation (0, 1, 0, 0)), so each lane's two face each other from the arena's Z edges |
| Draws | counter 0: the match salt. The command of step k (0-based) to vehicle index i uses counters c = 1 + 4 × (8k + i) to c + 3: validity, span length, drive, steer. The last three are read only when a span starts |
| Drive-out | steps k < 6 × rate: `Forward` alone. Each lane's pair meets head-on on the centre line, z = 280, after about 55 m each |
| Roam | from step 6 × rate, each vehicle's buttons are held over spans. A span starts at the vehicle's first roam step and when its last ends: it lasts ⌈(1000 + 3d) × rate / 2000⌉ steps (0.5 to 2 s), d = span draw % 1001; its drive is `Forward` for drive draw % 8 in 0 to 5, `Back` for 6, neither for 7; its steer is `Left` for steer draw % 3 = 0, `Right` for 1, neither for 2 |
| Arena governor | roam only. With (dx, dz) = (100, 280) − the committed position's (x, z) and f the committed forward axis (`Quat.Forward`), all in float: when dx² + dz² > 25², the span's steer is replaced by `Right` if f.z × dx − f.x × dz > 0, else `Left` |
| Cornering governor | roam only, after the arena governor: a vehicle that steers while its committed forward speed v · f is above 5 m/s holds `Back` alone that step |
| Invalid | a validity draw with `draw % 64 == 0` makes the command invalid, cycling 015's four rejections as `StreamGenerator` does, over the stream's invalid commands in order: the sequence repeated; a reserved button bit `0x0200 << ((draw / 64) % 7)` added; pitch ±(16385 + draw % 16383), positive when the draw's top bit is 0; slot `weaponSlots + draw % (256 − weaponSlots)`. The vehicle then steps with the neutral input |
| Valid commands | sequence `lastSequence + 1`, the step number, yaw 0, pitch 0, slot 0 |

The governors read the committed state of the step before, so the generator steps a server world with
the candidate's engine while it generates, as `turning-circle`'s recording governor does, and each
candidate's commands are its own. The coverage conditions (FR-010): every seed has at least one vehicle
contact event and every vehicle travels at least 50 m (path length, the summed distance between
consecutive committed centres of mass); at least one seed has a vehicle with all four wheels out of
contact. `CoverageCheck` reports each miss as `{seed, condition}`, in the order and with the condition texts of
[selection-report.md](contracts/selection-report.md#fields)'s `coverage` row (tasks.md T083). On the fixture every seed meets them, with 5 to 17 contact events per seed, every path at least
60.9 m, and 32 seeds with a vehicle's four wheels out of contact, mostly vehicles tipped onto their sides
(research R21, Risks; 34 with the 0.25 m suspension travel before tasks.md T074).

## Steady-state stepping source

`SteadyStateSource` (`src/MmoEngine.SimCore.Vehicles.Server/`) drives the lock test (US1 scenario 12,
FR-034, `simcore vehicles lockcount`), the zero-allocation tests (US4 scenario 4, FR-025, SC-005) and the
selection's allocation evidence (`simcore vehicles allocation`, tasks.md T105).
Those need more warmed steps than any committed stream holds: `flat-accel-30hz` is 300 steps, and
holding `Forward` for 1,300 would run it into the thin wall at x = 430; a generated stream is at most
1,200 steps. Replaying a stream's commands would repeat their sequence numbers, so every repeated
command would be rejected and the rejection path would run instead of the steady state. The source is
generated in process while it steps, and is never committed or recorded.

| Item | Rule |
| --- | --- |
| World | `steady-<n>`: n vehicles (4 and 8 in the tests, at most `vehicles.maxVehicles`) in the arena of the vehicle test world, spawned at rest, upright at `SpawnCompression`, evenly spaced on a 20 m ring around the arena centre (100, 280): vehicle i (ID i + 1) at θ = 2π i / n from +X toward +Z, facing the centre (a rotation about +Y by −θ − π/2, with the core's `SimMath.Sin` and `SimMath.Cos`); no character; seed `0x5354454144590000 + n`, match salt `SplitMix64.At(seed, 0)` |
| Commands | per vehicle and step, buttons drawn from `SplitMix64.At(seed, counter)` among `Forward`, `Back`, `Left` and `Right` only, with a fixed seed per n: step k (0-based) gives vehicle index i the draw d at counter 1 + n·k + i, its drive `Forward` for d % 8 in 0 to 5, `Back` for 6 and neither for 7, its steer `Left` for (d / 8) % 3 = 0, `Right` for 1 and neither for 2; sequence numbers strictly increase from 1, the step number is the client step, and yaw, pitch and slot are 0, so every command is valid and none is rejected |
| Governors | in float, from the committed state before the step: the speed governor drops `Forward` while the forward speed v · f is at least 5 m/s, so the vehicles turn well inside the tipping limit; then the arena governor, with (dx, dz) = (100, 280) − the centre of mass's (x, z) and f its forward axis (`Quat.Forward`), replaces the steer by `Right` when f.z × dx − f.x × dz > 0, else `Left`, whenever dx² + dz² > 40², so the vehicles stay on the arena's flat ground, with no wall in reach. They write into a command buffer allocated with the source, and the source allocates nothing per step (*changed in implementation*, plan.md, the T077 decision: the speed governor, the facing and the draw rule were left open) |
| Steps | `--warmup` steps (300) first; then the counted window: exactly 1,000 steps for the lock test and the allocation evidence, and ten windows of exactly 1,000 for the zero-allocation tests |
| Rate | 30 Hz for `vehicles lockcount` and `vehicles allocation`; 20, 30 and 60 Hz in the zero-allocation tests |

`SteadyStateSourceTests` checks on the fixture engine, at each rate, that every command is accepted,
sequences strictly increase, every vehicle stays inside the arena's extent at every step, at least one
vehicle contact begins, and two runs are identical. The lock and allocation tests each assert that
their counted window held exactly the steps above with no `vehicleInputRejections` event, and the
zero-allocation tests also that their counted steps hold at least one vehicle contact that began, on
each engine (Phase 6 review).

## Selection configuration

`simcore/vehicles/selection.json`, validated by `SelectionConfigValidator` (FluentValidation, server
side), kept out of every stream (FR-036). Shape and rules: [contracts/selection-config.md](contracts/selection-config.md).

| Group | Fields (placeholder) |
| --- | --- |
| `acceleration` | `minFractionOfTopSpeed` 0.95, `maxOvershootFraction` 0.02, `durationSeconds` 10, `maxTiltDeg` 10, `wheelContactAfterSeconds` 1 |
| `braking` | `restSpeed` 0.1, `maxDistanceFraction` 1.20 |
| `turning` | `targetSpeed` 5, `speedBand` 0.5, `maxSeconds` 15, `maxRadiusError` 0.35 |
| `landing` | `settleSeconds` 2, `lipAirborneWithinSteps` 4 |
| `collision` | `withinSteps` 3, `maxClosingSpeedFraction` 0.10 |
| `divergence` | `windowSeconds` 0.5, `maxPositionErrorMetres` 0.05, `maxOrientationErrorDeg` 1 |
| `decision` | `tieBand` 0.10 |

## Fixture engine and fault table

`FixtureEngine` (`src/MmoEngine.SimCore.Vehicles.Fixture/`) implements `IVehicleEngine` with the model in
research R22. Its configuration is the vehicle configuration plus `fault` (a model fault code or `none`), read
from `simcore/vehicles/engines/fixture.json`, or from `--fault` on the commands that take it
([contracts/vehicles-cli.md](contracts/vehicles-cli.md), Faults). The fault table, `simcore/vehicles/fixtures/fault-table.json`:

| Code | Kind | Targets | Status | Reason code: expected detail |
| --- | --- | --- | --- | --- |
| `overshoot-top-speed` | model | US1.1 | Failed | `BehaviorCheckFailed`: US1 scenario 1, overshoot 3.0% |
| `weak-brake` | model | US1.2 | Failed | `BehaviorCheckFailed`: US1 scenario 2, distance above 120% |
| `under-steer` | model | US1.3 | Failed | `BehaviorCheckFailed`: US1 scenario 3, radius error above 35% |
| `sinks-on-slopes` | model | US1.4 | Failed | `BehaviorCheckFailed`: US1 scenario 4, penetration above the tolerance |
| `sticks-to-ramp` | model | US1.5 | Failed | `BehaviorCheckFailed`: US1 scenario 5, no airborne phase |
| `vehicles-pass-through` | model | US1.6 | Failed | `BehaviorCheckFailed`: US1 scenario 6, penetration above the tolerance |
| `no-continuous-collision` | model | US1.7 | Failed | `BehaviorCheckFailed`: US1 scenario 7, past the far face |
| `stale-expected-hash` | input | US1.8 | Failed | `ServerNotReproducible`: the stream and step |
| `state-survives-reload` | model | US1.9 | Failed | `ServerNotReproducible`: the stream and step of the second run |
| `hidden-accumulator` | model | US1.10 | Failed | `ResetNotEquivalent`: the stream, restart step and first differing step |
| `rejected-command-applied` | model | US1.11 | Failed | `RejectionNotNeutral`: the stream and step |
| `non-finite-velocity` | model | FR-037 row | Failed | `StepFaulted`: `NonFinite` at `vehicles[0].linearVelocity.y` |
| `drives-out-of-bounds` | model | FR-037 row (its out-of-bounds half) | Failed | `StepFaulted`: `VehicleOutOfBounds` at `vehicles[0].position.x` |
| `coverage-parked` | model | FR-037 row | Failed | `CoverageNotMet`: the seed and condition |
| `browser-perturb-step-15` | model, identity-preserving, browser builds only (the manifest's `injectedFault`) | US2.9 | Diverged | `RecordDiverged`: the stream, step 15, the build, `vehicles[0].position.x` |
| `browser-hidden-accumulator` | model, identity-preserving, browser builds only (the manifest's `injectedFault`) | US2.4, FR-037's `ResetDiverged` row | Diverged | `ResetDiverged`: the build, the stream, restart step 15 and first differing step 16 |
| `other-identity-stream` | input | FR-037 row | Failed | `StreamNotComparable`: the stream and both identities |
| `build-failed`, `build-timed-out`, `mode-not-produced`, `build-not-run` | input | FR-037 rows | NotBuilt | the matching code, the build and the reason |
| `license-gpl-transitive` | input | US2.10 | LicenseBlocked | `LicenseNotAllowed`: the component and `GPL-3.0-only` |
| `fit-*` (one per criterion a to f) | input | US6.2 | NotTested | `FitCheckFailed`: that criterion |

The committed file is an object with exactly `formatVersion` (1) and `faults`, one object per row above in table
order, the grouped rows expanded to one object per code (`build-failed`, `build-timed-out`, `mode-not-produced`,
`build-not-run`; `fit-a` to `fit-f`). Each object has exactly `code`, `kind`, `identityPreserving`, `targets`,
`status`, `reason` and `detail`. `kind` is `model` for a fault of the fixture's model, the two browser faults
included, or `input` for a committed input or a declared stream mutation, and `identityPreserving` is true for the
two browser faults only. `targets` is the US1 check the row targets (`US1.1` to `US1.11`), or else the FR-037 reason
code of the status row it exists for (`StepFaulted` for both of its halves, `CoverageNotMet`, `RecordDiverged`,
`ResetDiverged`, `StreamNotComparable`, the four build codes, `LicenseNotAllowed`, `FitCheckFailed`), because the
tests and the selection pick rows by that code. The Targets column's US2.4, US2.9, US2.10 and US6.2 entries name the
scenarios that use a row; they are not stored in the file. `status` and `reason` are the Status column and the
reason code, and `detail` is the expected detail as plain text, without its code formatting (plan.md, the T073
fault-table decision).

A lock cannot be written under the analyzer, so the `TakesLock` row is tested on the native lock test
library and the instrumented fixture assembly instead (research R16).

*Settled in implementation (tasks.md T073):* an engine sees only the chassis bodies, never a command, a wheel or
a stream's name, so each model fault acts on what its target looks like from there and keeps to what only its
target's stream reaches. `overshoot-top-speed` adds the drive difference of a top speed 3% higher with the same
cut-back band; `weak-brake` gives back half the braking deceleration for a forward speed in [0.8, 0.99) of top
speed; `under-steer` takes 15% of the yaw rate out at forward speeds of 4 to 6 m/s; `sinks-on-slopes` adds
4 g downward at a forward speed of at least half the top speed over a heightfield triangle whose normal is not
vertical; `sticks-to-ramp` cancels the horizontal velocity over a sloped mesh face (the ramp's top), so the
vehicle never crosses the lip; `vehicles-pass-through` makes no chassis-against-chassis contact in a world of at
most four vehicles, every named stream (*changed in the implementation, tasks.md T092*: in the generated streams'
eight the vehicles still collide, since without collisions no generated vehicle tips over and the coverage check's
airborne condition would fail as well as US1 scenario 6);
`no-continuous-collision` sweeps no corner against the meshes, which only a corner already behind one meets at a
step's first internal substep; `state-survives-reload` keeps the instance's step count across `Load` and nudges
every body after a `Load` that finds it nonzero; `hidden-accumulator` counts the seconds since `Begin` and
nudges every body once they pass 2 s (after `rejected-commands`' last rejected step, at 1.33 s);
`rejected-command-applied` keeps two steps of history and, when the drive the core applied stops at a forward
speed between 0.5 and 4.5 m/s, applies the rejected command's brake. `non-finite-velocity`,
`drives-out-of-bounds` and `coverage-parked` act only in a world of more than four vehicles, the generated
streams' eight (no named stream holds more than four), the steady-state source's `steady-8` included. The
code's remarks (`FixtureModel`, `FixtureEngine`) give each rule.

The two stream input faults are never committed as stream bytes. `stale-expected-hash` is the fixture's
committed `flat-accel-30hz` with one expected hash flipped in its lowest bit, and `other-identity-stream` is
the same stream with `engineFingerprint` `0000000000000000`, each with its trailer rewritten. The tests
build them with `VehicleStreamBytes` and the selection with `StreamMutation` from a `stream-mutation.json`
([contracts/selection-report.md](contracts/selection-report.md#how-the-report-is-produced)).

The two browser-only faults act through the agreement manifest's `injectedFault`
(`{ "fault", "stream", "step" }`, [contracts/vehicles-cli.md](contracts/vehicles-cli.md#manifest-version-2)),
because a browser host takes no fault configuration. `browser-perturb-step-15` perturbs the full runs
(`RunStream`) of `flat-accel-30hz` at step 15, so the records diverge and the windows still match.
`browser-hidden-accumulator` perturbs only the windowed runs (`RunWindow`) of that stream at step 16, the
first step after the restart at step 15 (a window is 15 steps at 30 Hz), which is what an accumulator
kept outside the canonical state does: a full run is unchanged and a run restarted from a loaded state
differs. Its records still match, so the status is Diverged with `ResetDiverged` alone.

## Candidate statuses and results

Per candidate and build mode, exactly one status from FR-037's table, chosen by the order NotTested,
NotBuilt, LicenseBlocked, Failed, Diverged, Qualified, with every reason listed. Per required build of the
mode, one result: Match, Diverged or NotRun.

| Build mode | Required builds |
| --- | --- |
| `interp-prebuilt` | `node-interp`, `node-interp-nojit`, `chromium-worker` |
| `interp-relinked` | `node-interp-relinked`, `node-interp-relinked-nojit`, `chromium-worker-relinked` |
| `aot` | `node-aot`, `chromium-worker-aot` |

**Candidate result** (one per candidate in the selection report): identity; fit check (Rapier); build
outcomes per target and mode; license per target (for Rapier, criterion (c)'s scan when the fit check ran, otherwise phase 3's); behavior checks
(exactly one entry per US1 scenario 1 to 12: a verdict with the measured value and bound, or `NotRun`
with its reason); reproducibility; server reset; coverage; per mode the status, reasons, per-build
results with the named and generated streams compared on each build, and reset results; divergence results; server costs; browser costs, startup
and download per mode; lock evidence; parallel-phase evidence; the vector pin (Bepu). The JSON shape is
[contracts/selection-report.md](contracts/selection-report.md).

**Divergence result** (per candidate, stream, required build and mode): for position (m), orientation (°)
and linear velocity (m/s), the maximum with its step and vehicle, and the p99; the window size in steps;
the bound verdict (`WithinBounds` or `BeyondBounds`, naming the stream, step, vehicle and value).

**Fit check result** (Rapier): six criteria a to f, each `{verdict: pass | fail, notEvaluated, evidence}`,
and the evaluation order.

**License result** (per candidate and target): `verdict` Pass or Blocked, the blocked components with
their expressions and reasons, the boundary components with their evidence, and the component count
([contracts/license-scan.md](contracts/license-scan.md)).

## Selection report

`simcore/vehicles/selection/report.json` (committed) and the `vehicle-selection` artifact: the format
version, runner class, commit, CI run, the selection configuration's fingerprint and its tie band (which the
decision applies), the decision record's input `fingerprint` computed when the run started (which the record
copies), every candidate result,
the fixture pair's results in a separate `fixtures` member, and each status input's results in
`fixtureInputs` (the fixture engine on the status-row inputs, through the same runners; never decided). Validated by
`simcore vehicles select validate-report`; a candidate or mode missing without a reason fails validation.

## Decision record

`simcore/vehicles/selection/decision.json`, written by `simcore vehicles decide` from a validated report
([contracts/decision-record.md](contracts/decision-record.md)):

| Field | Holds |
| --- | --- |
| `outcomes` | per mode: `BitExact`, `NonExact` or `None`, and the winner or null |
| `conditional` | true when the winners or outcomes differ between modes |
| `reasoning` | per mode: the rule branch taken, each tied set, and the comparisons made |
| `candidates` | every candidate's status and reasons per mode |
| `decidingNumbers` | per mode: browser costs, added Brotli bytes, divergence maxima |
| `provenance` | each engine's identity, the runner class, the commit and the CI run measured |
| `fingerprint` | the input fingerprint (FR-028), copied from the report |
| `evidence` | server reset equivalence of the winner; parallel-phase evidence per engine; Bepu's vector pin effect |
| `provisional` | for NonExact: the flag and its exact condition text |
| `gate9` | whether the record meets gate 9's vehicle exit criterion, and why not |
| `amendmentCandidates` | components a PATCH amendment would have to name (for example foldhash, Zlib) |

State transitions of the record: none in place. A new selection run and decision produce a new record
that replaces the old one in a pull request; the staleness check fails between an input change and that
replacement.

## Reason and outcome codes

| Code set | Values |
| --- | --- |
| Status | `Qualified`, `Diverged`, `Failed`, `NotBuilt`, `NotTested`, `LicenseBlocked` |
| Reason | `FitCheckFailed`, `BuildFailed`, `BuildTimedOut`, `ModeNotProduced`, `BuildNotRun`, `LicenseNotAllowed`, `BehaviorCheckFailed`, `ServerNotReproducible`, `ResetNotEquivalent`, `RejectionNotNeutral`, `TakesLock`, `StepFaulted`, `StreamNotComparable`, `CoverageNotMet`, `RecordDiverged`, `ResetDiverged` |
| Per-build result | `Match`, `Diverged`, `NotRun` |
| Outcome | `BitExact`, `NonExact`, `None` |
| License failure | `LicenseNotAllowed`, `NoLicense`, `UnparseableExpression` |
| Build outcome | `Built`, `BuildFailed`, `BuildTimedOut` in an outcome file; the report's `builds[]` adds `BuildNotRun`, for a build that did not run (with its reason and `seconds` null), which no outcome file holds; `builds[]` is empty for an entry phase 2 did not run for, such as a Rapier its fit check decided (contracts/selection-report.md, Fields) |
| Step fault (added) | `VehicleOutOfBounds` = 3, `EngineFault` = 4, after 015's `None` = 0, `NonFinite` = 1 and `QueryCapacityExceeded` = 2 |
| Format error (added) | `VehicleRulesRevisionMismatch` = 11 and `EngineIdentityMismatch` = 12 (NotComparable), `EngineMissing` = 13 (Refused), after 015's ten codes ending with `RulesRevisionMismatch` = 10 ([vehicle-formats.md](contracts/vehicle-formats.md#opening-a-version-2-stream-to-run)) |
| Engine result (adapter) | `Ok`, `Faulted` (with the engine's code), `LoadRefused` |
