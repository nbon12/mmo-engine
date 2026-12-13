# Feature Specification: Shared Simulation Core

**Feature Branch**: `015-shared-simulation-core`

**Created**: 2026-11-14

**Status**: Implemented

**Input**: User description: "Phase 1, sub-spec 3 (nbon12/mmo-engine#12, section 'Sub-spec 3: Shared
simulation core'): One C# library that steps character movement, character collision (capsule sweeps
against heightfield terrain and static meshes), weapon timing (fire rate, seeded spread, recoil, ammo
and heat counters) and projectile flight (ballistic small arms and heavy projectiles) identically on
the server and bots (.NET 10, Linux x64) and in the browser (.NET WebAssembly build in a Web Worker).
It owns the formats for input commands, collision data and the agreement suite's recorded streams. A
Roslyn analyzer enforces the determinism rules on the core assembly. The agreement suite runs recorded
input streams through the server build and the WebAssembly build, and per-step state hashes must match
bit for bit, in CI on every change to the core. Phase 1 measures step cost on the server and in the
browser, WebAssembly download size and startup time. Vehicle physics engine selection (Bepu, Jolt,
Rapier) is a separate later slice of sub-spec 3."

## Clarifications

### Session 2026-11-14

Answered by the agent with the most defensible option. The run was unattended (Principle XIII): the
maintainer asked for Phase 1 to start once Pre-Phase 1 closed (#13 closed 2026-11-14, owner steps in
#61), and did not drive specify or clarify.

- Q: Which of the Phase 1 issue's proposed changes does this spec follow? → A: The three that affect
  this sub-spec and are not on the constitution's open-decision list: projectile flight joins the
  shared core; the core avoids `Vector<T>` and platform math and ships its own trigonometry; and the
  core is built to run client netcode in a Web Worker (this spec provides the batched step entry point;
  prediction and reconciliation are sub-spec 6). The Rapier proposal belongs to the vehicle-physics
  slice. None of them conflicts with the constitution or the architecture spec.
- Q: Does this spec include vehicle physics? → A: No. Vehicle physics engine selection is its own
  later slice of sub-spec 3, with its own spec, so this one stays completable (Principle X). This spec
  leaves an extension point for vehicles but builds none.
- Q: Which browsers run the agreement suite? → A: Every CI run executes the WebAssembly build in Node,
  with the jiterpreter on and off, and inside a dedicated Web Worker in headless Chromium. Firefox and
  WebKit run the same Worker suite in the same CI job, after the required runs, when Playwright
  installs them there; one that does not install is reported as not run, and one that installs and
  disagrees fails the job. WebAssembly arithmetic on non-NaN floats is fully specified, so engines
  can't legitimately disagree; running more than one engine catches a runtime or marshalling bug, not
  an arithmetic one.
- Q: Is the tick rate fixed at 30 Hz? → A: No. The step length is configuration, validated, and
  defaults to the constitution's 30 Hz starting target. Tests cover 20, 30 and 60 Hz. Open decision 3
  stays open.

## User Scenarios & Testing *(mandatory)*

The users are the engineers and agents who build the continent server (sub-spec 5), combat netcode
(sub-spec 6), the bots and the browser client (sub-spec 8). They need one implementation of movement,
collision, weapons and projectiles that gives the same answer, to the bit, wherever it runs. The players
are the indirect users: when the builds disagree, prediction drifts and players see rubber-banding.

### User Story 1 - A character moves the same way every time (Priority: P1)

An engineer steps a character through the shared core with a sequence of input commands, on the test
map's heightfield terrain and static meshes. The character walks, runs, crouches, jumps, falls, climbs
small steps, slides along walls and stops on slopes it can't climb. Stepping the same starting state
with the same inputs and the same collision data always gives the same state after every step, in
another process, on another day, at any configured step length.

**Why this priority**: Movement is the per-player cost the Phase 1 sweep measures first, and every
other sub-spec in Phase 1 calls it. Without a deterministic movement step there is nothing to agree on.

**Independent Test**: Step every committed recorded stream through the server build in two separate
processes and compare each step's state hash with the stream's committed expected hashes. Every hash
must match, and the named movement scenarios (wall slide, step-up, slope limit, landing, crouch
under a ledge) must meet the outcomes acceptance scenarios 2 to 6 state.

**Acceptance Scenarios**:

1. **Given** a character standing on flat terrain and a stream of forward inputs, **When** it is
   stepped for one simulated second from rest, **Then** it has moved Σₖ₌₁ᴺ min(k·a·dt, v)·dt along
   its aim heading, within 1e-4 m, and is still grounded, where N is the number of steps in one
   second, dt the step length, a the configured ground acceleration and v the configured run speed.
   That is the run speed times one second, less the distance lost while accelerating from rest:
   6.825 m at 20 Hz, 6.766667 m at 30 Hz and 6.708333 m at 60 Hz with a run speed of 7 m/s and a
   ground acceleration of 70 m/s².
2. **Given** a character walking into a wall at 45 degrees, **When** it is stepped, **Then** it never
   enters the wall, and it keeps moving along the wall at the component of its velocity parallel to
   the wall.
3. **Given** a stair whose rise is below the configured step height, **When** the character walks
   into it, **Then** it climbs onto the stair; **Given** a rise above the step height, **Then** it is
   blocked.
4. **Given** a slope steeper than the configured slope limit, **When** the character walks up it,
   **Then** it does not climb it; **Given** a slope below the limit, **Then** it climbs it and stays
   grounded.
5. **Given** a grounded character, **When** the jump button is pressed, **Then** it leaves the ground
   with the configured jump speed, follows gravity, and lands grounded on the terrain below without
   passing through it.
6. **Given** a character standing under a ledge lower than its standing height, **When** it is
   crouched and the crouch button is released, **Then** it stays crouched until there is room to
   stand.
7. **Given** any committed recorded stream, **When** it is stepped in two separate processes, **Then**
   the per-step state hashes are identical and equal the stream's committed expected hashes.
8. **Given** a step length of 20, 30 or 60 Hz, **When** a recorded stream made for that step length is
   stepped twice, **Then** both runs give identical per-step hashes.
9. **Given** an input command whose values are out of range (an aim outside the valid range, unknown
   button bits, a weapon slot outside the configured slots, a non-increasing sequence number),
   **When** it is offered to the step, **Then** it is rejected with a reason code and the
   character's state is unchanged by it.

---

### User Story 2 - The browser build agrees with the server bit for bit (Priority: P1)

An engineer changes the shared core and pushes. CI builds the core for the server and as a
WebAssembly build, and runs every committed recorded stream and generated streams from 50 seeds
through both. The server build checks each committed stream against its expected hashes, and
`agreement compare` compares every other build's per-step records, each step's state and hash, with
the server build's. The WebAssembly build runs in Node, with the jiterpreter on and off, and inside a
dedicated Web Worker in headless Chromium. Each run also drives the batched entry point that the
browser client will call once per frame, and checks it against stepping the same commands one at a
time. If one step disagrees, CI fails and names the stream, the first divergent step and the fields
that differ.

**Why this priority**: Bit-exact agreement is the reason the core exists. A single-bit difference
between builds is a prediction error on every player's screen.

**Independent Test**: The `agreement` job of `.github/workflows/simcore.yml` runs the agreement suite
over every committed stream and generated streams from seeds 1 to 50. Every step's record, its state
and hash, must match across the server build, the WebAssembly build in Node (jiterpreter on and off)
and the WebAssembly build in a dedicated Worker in headless Chromium, and `simcore agreement compare`
gates the job on it. Then a deliberate one-ulp change, `RunStream`'s perturbation of the first
character's `position.x` at step 15, must, in the WebAssembly build, agree with the server's records
before that step and differ at it. And `agreement compare`, given a build's records perturbed the same
way at step 15, must exit 1, naming step 15 as the first divergent step and `characters[0].position.x`
as the field that differs.

**Acceptance Scenarios**:

1. **Given** every committed recorded stream, **When** the agreement suite runs, **Then** the server
   build and the WebAssembly build in Node, with the jiterpreter on (`node-interp`) and off
   (`node-interp-nojit`), produce identical step records, and so identical state hashes, at every
   step.
2. **Given** the same streams, **When** the WebAssembly build runs inside a dedicated Web Worker in
   headless Chromium, **Then** it produces the same per-step records and hashes as the server build.
3. **Given** generated streams from 50 fixed seeds (`--seeds 1-50`) covering every input button and
   the full aim range, **When** the agreement suite runs, **Then** every step's hash matches across
   builds.
4. **Given** a build whose result differs at one step, **When** the agreement suite compares it,
   **Then** the suite fails, and its report names the stream, the first divergent step, and each
   state field that differs with both builds' values in exact bit form.
5. **Given** a stream recorded with a different core format version, **When** the suite loads it,
   **Then** it refuses the stream with a message naming both versions instead of reporting a
   divergence. Since feature 016, version 2 is a supported stream version, so the unknown version in
   this scenario's fixtures is 3, and the message reads
   `unsupported version 3; this reader supports versions 1 and 2`;
   `specs/016-vehicle-physics-selection/spec.md` prevails for version 2.
6. **Given** a frame that queues several input commands, **When** the batched step entry point is
   called once, on the server build (`BatchStepper.StepQueued`) or by the browser through the
   WebAssembly build's `StepQueued` export in a dedicated Worker, **Then** it steps each queued
   command in order and returns one state and hash per step, the same as stepping them one at a time.
7. **Given** a pull request that changes the shared core, its analyzer, its recorded streams, its
   runners or its build, **When** CI runs, **Then** the `SimCore` workflow's `agreement` job runs the
   agreement suite and fails on any divergent step, and its result gates the pull request: auto-merge
   waits for the workflow and does not merge while an `agreement` check run on the head commit has
   failed or is still queued or running.

---

### User Story 3 - The determinism rules are enforced by the build, not by review (Priority: P1)

An engineer, or an agent, writes code in the shared core that would make the builds disagree: a
`Vector<T>` operation, a call to platform math such as `MathF.Sin`, an explicit fused multiply-add, an
iteration over a hash-ordered collection, a read of the wall clock, or an unseeded random number. The
build fails on that line with a rule ID and a message that names the allowed alternative. The core's
own trigonometric functions stay within a documented error of the true value, and give the same bits
in every build for every input in their domain; where the server build's result is NaN, every build's
result is a NaN.

**Why this priority**: The agreement suite catches a divergence only on the paths the streams cover.
The analyzer catches the cause on every line, before any test runs.

**Independent Test**: Compile a set of small code samples against the analyzer, one per rule and one
allowed form per rule. Each violating sample must produce exactly its rule's diagnostic, and each
allowed sample none. Then build the core itself with the analyzer as an error.

**Acceptance Scenarios**:

1. **Given** core code that uses a `System.Numerics` vector, quaternion or matrix type (`Vector<T>`,
   whose width differs between builds, or `Vector2`, `Vector3`, `Vector4`, `Quaternion`,
   `Matrix4x4`, whose operations a compiler may reorder), or a horizontal `Vector128` operation
   (`Vector128.Sum`, `Vector128.Dot`), **When** it is built, **Then** the build fails with the vector
   rule's diagnostic.
2. **Given** core code that calls `Math` or `MathF` functions outside the allowed list, **When** it is
   built, **Then** the build fails with the platform-math rule's diagnostic naming the core's
   replacement.
3. **Given** core code that calls `MathF.FusedMultiplyAdd`, `Math.FusedMultiplyAdd`,
   `Vector128.FusedMultiplyAdd` or an `Fma` intrinsic, **When** it is built, **Then** the build fails
   with the fused-multiply-add rule's diagnostic, and with no other rule's diagnostic for the same call.
4. **Given** core code that enumerates a `Dictionary`, `HashSet` or other hash-ordered collection,
   **When** it is built, **Then** the build fails with the unordered-iteration rule's diagnostic.
5. **Given** core code that reads `DateTime.Now`, `DateTime.UtcNow`, `Stopwatch`,
   `Environment.TickCount` or `System.Random`, **When** it is built, **Then** the build fails with the
   ambient-time-and-randomness rule's diagnostic.
6. **Given** core code that takes a lock, waits on a task or uses another blocking primitive, **When**
   it is built, **Then** the build fails with the blocking-synchronization rule's diagnostic
   (constitution Principle II).
7. **Given** core code that computes in `double`, `Half`, `nint` or `NFloat`, converts a `float` to an
   integer outside the core's saturating helpers, converts a `ulong` to `float`, or takes a
   platform-dependent path (conditional compilation, an operating-system or runtime query,
   reflection), **When** it is built, **Then** the build fails with that rule's diagnostic.
8. **Given** each of the core's trigonometric and inverse-trigonometric functions, **When** they are
   evaluated over a fixed table of inputs spanning their domains, **Then** (a) on the server build
   every result is within the documented error bound of the true value, and (b) the server and
   WebAssembly builds return identical bits for every in-domain input, and a NaN wherever the
   server's result is NaN.

---

### User Story 4 - Weapons keep the same time and spread everywhere (Priority: P2)

A player holds the trigger. The shared core decides, step by step, when each shot fires from the
weapon's fire rate, where it goes from the seeded spread rule, how much the view kicks from recoil,
and when the weapon runs dry, reloads, overheats and cools. The client predicts the same shots the
server later replays, because both compute them from the same inputs and the same seed.

**Why this priority**: Hit claims (sub-spec 6) are replayed from the shooter's input and the seeded
spread. Weapon timing must agree before hit detection can, but movement and agreement come first.

**Independent Test**: Step a character holding the trigger for every weapon in the test content and
check each shot's step, direction, recoil and counters against the values the configuration implies
(US4-IT (a)). Then run the same weapon streams through the agreement suite (US4-IT (b)).

**Acceptance Scenarios**:

1. **Given** a weapon of 700 rounds per minute at 30 Hz (an interval of about 2.57 steps) and the
   trigger held for 3 seconds with enough ammunition, **When** it is stepped, **Then** exactly 35
   shots fire, and the fire times never drift from the configured interval by more than one step,
   even though the interval is not a whole number of steps.
2. **Given** the same match salt, player ID and shot counter, **When** spread is computed, **Then**
   the shot direction is identical to the bit every time on the server build (US4.2 (a)) and in every
   build (US4.2 (b)); **Given** a different shot counter,
   **Then** the direction changes, and over 20,000 consecutive shot counters every direction lies
   within the weapon's configured spread half-angle of the aim, and the directions are spread
   uniformly over that cone (uniform in solid angle: equally likely at every bearing around the aim
   and uniform in one minus the cosine of the angle from it), which a χ² test at the 0.1% level does
   not reject (with one fixed salt, a uniform hash misses a 5% level one time in twenty).
3. **Given** a magazine with 2 rounds and the trigger held, **When** it is stepped, **Then** 2 shots
   fire, the weapon reports empty, no further shot fires, and a reload restores the magazine from
   reserve after the configured reload time.
4. **Given** a heat weapon fired continuously, **When** its heat reaches the overheat threshold,
   **Then** it stops firing and resumes only after heat has fallen to the configured recovery level.
5. **Given** a burst of shots, **When** it is stepped, **Then** each shot adds the configured recoil
   kick to the aim offset, and the offset recovers at the configured rate once firing stops.
6. **Given** a fire input when the weapon can't fire (switching, reloading, empty, overheated),
   **When** it is stepped, **Then** no shot fires and the step reports the reason.

---

### User Story 5 - Projectiles fly the same path everywhere (Priority: P2)

A shot leaves the muzzle. The shared core flies it along its ballistic path, step by step, against the
terrain, the static meshes and the hitboxes of characters given to it, and reports what it hits, where
and at which step. The client's local hit detection and the server's replay of the same shot trace the
identical path, so a hit the client saw is a hit the server can confirm.

**Why this priority**: The Phase 1 issue moves projectile flight into the core because client hit
detection and server replay must trace identical paths. It depends on weapon timing for its inputs.

**Independent Test**: Fire projectiles of each class at targets placed at known distances on flat
terrain, behind walls and over ridges, and check the hit, its location and its step against the
closed-form ballistic path (US5-IT (a)). Then run the same shots through the agreement suite
(US5-IT (b)).

**Acceptance Scenarios**:

1. **Given** a projectile fired horizontally with no target in range, **When** it is stepped, **Then**
   its position at every step equals the closed-form ballistic position for that step, computed by the
   core's rules, and it hits the terrain at the step the path first meets it.
2. **Given** a target character standing in the path, **When** the projectile reaches it, **Then** the
   projectile reports a hit on that character, with the hitbox it struck (head, torso or legs), the
   impact point and the step.
3. **Given** a static mesh between the muzzle and a target, **When** the projectile is stepped,
   **Then** it hits the mesh and not the target.
4. **Given** a projectile that travels further than its configured maximum range or lifetime, **When**
   it is stepped, **Then** it expires without a hit at the step it passes that limit.
5. **Given** a character's position, orientation and stance, **When** its hitboxes are built,
   **Then** (a) on the server build the hitboxes match the configured layout for that stance, and (b)
   every build produces the same hitboxes to the bit.
6. **Given** a projectile so fast that it crosses a whole hitbox within one step, **When** it is
   stepped, **Then** it still reports the hit, because each step sweeps the full segment travelled.

---

### User Story 6 - The core's formats are versioned and fixed by golden fixtures (Priority: P3)

The input command, the collision data and the recorded stream each have one written format with a
version. A file or message in an unknown version, or one that is malformed, is refused with a clear
error, never half-read. Golden fixtures pin each format's bytes, so a change to a format is a visible,
deliberate change.

**Why this priority**: Recorded streams carry the agreement suite, and the input command later crosses
the network. The formats are needed from story 1, but versioning and refusal paths can follow the
first working movement.

**Independent Test**: Encode and decode every committed valid golden fixture and compare the bytes.
Then feed truncated, oversized and wrong-version inputs to each decoder and check the refusal.

**Acceptance Scenarios**:

1. **Given** each committed valid golden fixture, **When** it is decoded and re-encoded, **Then** the
   bytes are identical to the fixture.
2. **Given** an input command, a collision data file or a recorded stream with an unknown format
   version, **When** it is decoded, **Then** it is refused with an error naming the version found and
   the versions supported. Since feature 016, a recorded stream's supported versions are 1 and 2, so
   its unknown-version fixture is version 3; an input command's and a collision data file's are still
   version 1 alone. `specs/016-vehicle-physics-selection/spec.md` prevails for version 2.
3. **Given** a truncated, oversized or internally inconsistent file or message, **When** it is
   decoded, **Then** it is refused with an error naming the offset or field, and no partial result is
   returned.
4. **Given** collision data whose checksum doesn't match its contents, **When** it is loaded, **Then**
   it is refused.
5. **Given** a recorded stream that names collision data by checksum, **When** the matching collision
   data isn't supplied, **Then** the stream is refused before any step runs.

A refusal fixture is refused when it is decoded or opened, by design (scenarios 2 to 5), so it cannot
round-trip. Its bytes are its base fixture's bytes with its mutations applied (FR-023), and that is how
they are pinned.

---

### User Story 7 - Each build's cost is measured and recorded (Priority: P3)

An engineer runs the server benchmarks. They record the server build's cost per movement step, weapon
step and projectile step. The measurement job records the same server costs on the CI runner class,
and the WebAssembly build's download size, startup time and step cost for each build mode the
toolchain produced: the interpreted build on the prebuilt runtime, the interpreted build with the
relinked runtime, and the ahead-of-time compiled build. A mode it could not produce is recorded with
the reason. Every number is recorded as a measurement with its runner class. Steady-state steps
allocate no managed memory.

**Why this priority**: Gate 9 decides the WebAssembly build mode from these numbers, and the Phase 1
sweep needs per-player movement cost. Neither is needed to make the core correct.

**Independent Test**: Run the measurement job on a CI runner and check that its report holds every
listed measurement with units, the runner class and the build mode (`simcore measure
validate-report`). Check that the zero-allocation tests pass for every step function.

**Acceptance Scenarios**:

1. **Given** the server build, **When** the step benchmarks run, **Then** they report the mean and
   p99 cost of one movement step, one weapon step and one projectile step, labeled as measurements
   with the runner class.
2. **Given** the WebAssembly build, **When** the measurement job runs, **Then** its report records,
   for each build mode the toolchain produced, the download size (raw, Brotli and gzip), the time to
   the first completed step over 10 cold starts and the cost per step, each in Node and in a Chromium
   Worker, and names any mode it could not produce and why.
3. **Given** warmed-up movement, weapon and projectile steps, **When** a further 1,000 steps run,
   **Then** they allocate zero bytes of managed memory.

### Edge Cases

- A character exactly on a triangle edge or vertex, or wedged in a concave corner, never tunnels and
  never oscillates between two positions; the slide loop stops within its iteration limit.
- A step that would move a character further than its capsule radius is subdivided, so no wall thinner
  than the movement per step is passed through.
- A character pushed out of the heightfield's bounds is clamped to the playable area and reported, not
  left in undefined terrain.
- A collision mesh with degenerate (zero-area) triangles loads, and those triangles are ignored.
- Inputs that produce NaN or infinity anywhere in the state are impossible by validation; if one
  appears anyway, the step refuses to continue and reports the field, rather than hashing an
  undefined value.
- Negative zero and positive zero hash differently, so state that can become negative zero is
  canonicalised before hashing.
- A weapon whose fire interval is shorter than one step fires at most the configured maximum shots per
  step, and the rest of its timing accumulates without drift.
- A projectile that starts inside a hitbox (point-blank) reports that hit at its first step.
- Region merges, splits, portals and tick overruns: N/A. The core is a pure step function with no
  region data; the continent server (sub-spec 5) owns where its state lives. `SimWorld` is not region
  data: it is the composition the client Worker, the agreement suite, tests and bots use. The step
  rate is fixed for a `SimWorld`'s life. Weapon heat, fire wait, phase and delay counters, the step
  number and projectile launch steps are all stored in units of that rate, and each 20, 30 and 60 Hz
  stream runs at one rate throughout. A region that drops from 30 to 20 Hz needs its live state
  converted between rates before a 20 Hz configuration steps it. This feature provides no such
  conversion (Assumptions). It is a follow-up owned by the continent server (sub-spec 5), which may ask the core
  for a conversion API.

## Requirements *(mandatory)*

### Functional Requirements

**Movement and collision**

- **FR-001**: The core MUST provide a movement step: a pure function from a character's state, one
  input command, the movement configuration and the collision world to the character's next state.
  It MUST read no other input, no clock and no global state.
- **FR-002**: The movement step MUST support walking, running, crouching, jumping, falling under
  gravity, climbing steps up to the configured step height, sliding along walls and refusing slopes
  steeper than the configured slope limit.
- **FR-003**: Character collision MUST sweep the character's capsule against heightfield terrain and
  static triangle meshes, and MUST never leave the capsule overlapping either by more than the
  configured contact tolerance after a step.
- **FR-004**: The collision world MUST be built only from collision data files in the core's format,
  and the same file MUST give the same collision results every time and in every build.
- **FR-005**: Every loop in the movement step MUST have a fixed iteration limit, and the step's result
  MUST NOT depend on how long the step took to run.

**Weapons and projectiles**

- **FR-006**: The core MUST provide a weapon step that decides from the weapon's state, the input
  command and the weapon configuration whether shots fire at this step, and updates fire timing,
  recoil, ammunition, reload and heat.
- **FR-007**: Fire timing MUST accumulate the configured interval exactly, in integer units of time,
  so that the number of shots over any period never drifts from the configured rate by more than one.
- **FR-008**: Shot spread MUST be a function only of the match salt, the player ID, the shot counter
  and the weapon's spread configuration, and MUST give the same direction to the bit every time and in
  every build.
- **FR-009**: The core MUST provide a projectile step that advances small-arms and heavy projectiles
  along a ballistic path computed in closed form from the launch state and the step number, and
  sweeps the segment travelled in the step against terrain, static meshes and the hitboxes it is given.
- **FR-010**: A projectile hit MUST report the entity hit (or the terrain or mesh), the hitbox struck,
  the impact point and the step. Among several hits within one step, the earliest along the segment
  wins, with ties broken by entity ID.
- **FR-011**: The core MUST build a character's hitboxes from its position, orientation and stance,
  using a configured layout, so that the same pose gives the same hitboxes every time, and the same
  hitboxes to the bit in every build.

**Determinism**

- **FR-012**: The core MUST use only scalar `float` arithmetic or explicit lane-wise 128-bit vector
  operations. It MUST NOT use `System.Numerics` vector, quaternion or matrix types, horizontal
  vector operations, fused multiply-add, platform math functions outside an allowed list, iteration
  over hash-ordered collections, the wall clock, or unseeded randomness. It MUST NOT compute in
  `double` or platform-sized number types, convert a `float` to an integer except through the core's
  saturating helpers, convert a `ulong` to `float`, or take a different code path on different
  platforms.
- **FR-013**: The core MUST ship its own sine, cosine, tangent, arcsine, arccosine, arctangent and
  two-argument arctangent, each with a documented maximum error. Square root MAY use the platform's
  IEEE 754 correctly rounded operation, which is identical in every build by definition.
- **FR-014**: A Roslyn analyzer MUST enforce FR-012 and the constitution's no-blocking rule on the core
  assembly, and the build MUST fail on any of its diagnostics.
- **FR-015**: The step length MUST come from validated configuration, and the core MUST NOT accept a
  measured frame time. Supported step lengths are those of 20 to 60 Hz.
- **FR-016**: The core MUST produce a state hash for each step: a stable 64-bit hash of a canonical
  little-endian serialisation of the character, weapon and projectile state, with negative zero
  canonicalised to positive zero. This is canonical state serialisation version 1. Feature 016 adds
  version 2, version 1's bytes followed by the vehicles and their events, whose step records also
  carry the hash of the version 1 part; `specs/016-vehicle-physics-selection/spec.md` (FR-012, FR-015)
  prevails for vehicle state and for version 2, and version 1 is unchanged.
- **FR-017**: A step that would produce NaN or infinity in any state field MUST refuse to complete and
  report the field.

**Inputs and validation**

- **FR-018**: An input command MUST carry its sequence number, the client step it was made for, the
  buttons held and the aim for that step, with the aim as fixed-point angles, and the weapon slot it
  selects.
- **FR-019**: The core MUST validate each input command before it affects state: the aim within range,
  only known button bits set, the weapon slot below the configured slot count (`input.weaponSlots`),
  and the sequence number greater than the last one applied. An invalid
  command MUST be rejected with a reason code and leave the state unchanged.

**Formats**

- **FR-020**: The input command, the collision data file and the recorded stream MUST each have a
  documented binary format that begins with a format identifier and version, and MUST be decoded
  only through a decoder that refuses unknown versions, truncation, oversize and inconsistency
  without returning a partial result. The input command and the collision data file stay at
  version 1. Since feature 016, the recorded stream decoder accepts versions 1 and 2, running a
  version 1 stream under state serialisation version 1, and refuses any other version, naming the
  version found and the versions supported; `specs/016-vehicle-physics-selection/spec.md` (FR-014,
  FR-015) prevails for vehicle state and for version 2.
- **FR-021**: Collision data MUST carry a checksum of its contents, and a recorded stream MUST name the
  collision data it was recorded against by that checksum.
- **FR-022**: A recorded stream MUST hold its format version, the step length, the configurations
  used, the initial state, the seed and match salt, every input command in order, and the expected
  state hash after every step.
- **FR-023**: Each format MUST have committed golden fixtures that round-trip to identical bytes.

**Builds and agreement**

- **FR-024**: The core MUST build for the server (.NET 10 on Linux x64, in process) and as a .NET
  WebAssembly build (`src/MmoEngine.SimCore.Wasm`) that runs in Node and in a dedicated Web Worker.
- **FR-025**: The core MUST provide a batched step entry point (`BatchStepper`): one call steps every
  queued input command in order and returns each step's state and hash. The WebAssembly build MUST
  expose it (`SimCoreExports.StepQueued`, with the command and report buffers and the load and reset
  calls it needs).
- **FR-026**: The agreement suite MUST run every committed recorded stream and generated streams from
  at least 50 fixed seeds through the server build (`streams verify`, `agreement prepare`) and
  through the WebAssembly build (the Node and Worker runners in `tools/agreement/`), and `agreement
  compare` MUST fail on the first step whose hash differs from the server build's, reporting the
  stream, the step and each differing field in exact bit form.
- **FR-027**: The agreement suite MUST run in CI on every pull request that changes the core, its
  analyzer, its recorded streams or its build (the `SimCore` workflow,
  `.github/workflows/simcore.yml`), and its result MUST gate the pull request.
- **FR-028**: The committed expected hashes MUST change only through a committed regeneration that
  states why, never automatically during a test run.

**Configuration**

- **FR-029**: Movement, weapon, projectile and hitbox parameters MUST be configuration, validated
  before any step runs. An invalid configuration MUST be refused with an error naming each invalid
  field, on the server through the constitution's validated options, and in the browser build
  through an equivalent guard: `LoadConfig` runs the same `ConfigGuard` on the binary config block and
  refuses an invalid one with `ConfigInvalid` and one `path: message` line per error.

**Measurement**

- **FR-030**: The server build's movement, weapon and projectile steps MUST have benchmarks reporting
  mean and p99 cost per step, labeled as measurements with the runner class.
- **FR-031**: A measurement job MUST record the WebAssembly build's download size (raw and
  compressed), time to the first completed step and cost per step, for each interpreted build and for
  the ahead-of-time build where the toolchain produces one, and MUST name any mode it could not build
  and why.
- **FR-032**: After warm-up, the movement, weapon and projectile steps MUST allocate no managed memory,
  verified by zero-allocation tests in CI.

### Key Entities

- **Character state**: one character's position, velocity, aim, stance, grounded flag and contact
  state, plus the last input sequence applied. The movement step's input and output.
- **Input command**: one step's input from a player: sequence number, client step, buttons, aim and
  weapon slot.
- **Movement configuration**: step length, speeds, accelerations, gravity, jump speed, step height,
  slope limit, capsule dimensions per stance and the contact tolerance.
- **Collision world**: the heightfield terrain and static triangle meshes loaded from one collision
  data file, with the spatial index used to query them, identified by the file's checksum.
- **Weapon configuration and state**: fire interval, spread, recoil, magazine, reserve, reload time and
  heat parameters; and per weapon, the fire-time accumulator, shot counter, recoil offset, ammunition,
  reload progress and heat.
- **Projectile**: launch step, origin, velocity, class (small arms or heavy), gravity factor, maximum
  range and lifetime, and its owner. Its position at any step follows from these in closed form.
- **Hitbox layout and hitboxes**: the configured capsules per stance (head, torso, legs) and the
  hitboxes built from a pose.
- **Recorded stream**: a header (format version, step length, configurations, collision data checksum,
  seed and match salt, initial state), the input commands in order, and the expected hash after each
  step. This is version 1; feature 016's version 2 adds the vehicles (its spec prevails for it).
- **Step report**: the result of one step: the new state, its hash, the shots fired and projectile
  hits, and any rejected input with its reason code.

### Constitution Requirements *(mandatory when applicable)*

- **Component and surface**: A shared library used by the continent server, the bots and the browser
  client. It adds no running service, no web surface and no network endpoint.
- **State ownership**: The core owns no state. Each step function takes state in and returns state
  out. In the continent server (sub-spec 5), the region that owns an entity is its single writer,
  keeps the entity in its own storage and calls the core's per-entity steps inside its tick. On the
  client, the Worker owns the predicted copy.
- **Interaction class**: Movement and collision are instant interactions resolved by the owning region.
  Projectile flight provides the trace that both close-range instant hits and deferred projectile
  hand-overs use; this spec adds no claim, portal or bridging behavior, and a projectile claims no
  sections (constitution, Projectiles).
- **Authority and disclosure**: The server stays authoritative (Principle IV): the core is the same
  code on both sides, so the client predicts its own movement and weapons with the server's rules.
  Every input command is validated for value ranges, known bits, weapon slot and sequencing before it
  affects state (FR-019). Size and rate limits on the wire belong to the transport and edge (sub-specs
  4 and 7).
  The core discloses nothing; what each client sees is Delivery's job.
- **Persistence and write policy**: N/A. The core persists nothing; recorded streams and collision data
  are committed test fixtures and content files.
- **Contracts**: Three versioned binary formats (input command, collision data, recorded stream) with
  golden fixtures. The input command is a future wire message: its single source of truth is the
  core's C# definition, which the browser client also runs (in WebAssembly), and the golden fixtures
  are the shared reference that a TypeScript decoder, if the fallback is ever needed, is verified
  against. Packet framing and protocol-version negotiation stay with the transport and Delivery.
- **Performance and evidence**: Every step function is tick-path code: zero-allocation tests and
  benchmarks are required (FR-030, FR-032). The server step costs, and the WebAssembly download size,
  startup time and step cost that the measurement job records, are measurements, each with its runner
  class and, for WebAssembly, its build mode (FR-031, SC-007). v2's 11–33 ms per tick
  at 1,000 players stays an estimate until the gate-9 sweep replaces it. This feature sets no tuning
  value: movement, weapon and hitbox values are placeholders until game design supplies them.
- **Security and abuse controls**: Input commands are untrusted and validated (FR-019). Decoders refuse
  malformed, oversized and unknown-version data without partial results (FR-020). No authentication or
  authorization: the core is a library.
- **Observability**: N/A for the library: it does no I/O and logs nothing on the tick path. Step
  reports carry rejection reason codes for the caller to log. The `simcore` CLI logs Serilog compact
  JSON on stderr and writes its results on stdout; the server benchmarks write their export as a file.
  The measurement job writes its report as a file, shows it in the job log and the job summary once
  `validate-report` passes, and uploads it as the `simcore-measurement` artifact, and
  the agreement job's `agreement compare` writes its summary to the job summary and, on a failure, its
  divergence reports as an artifact.
- **Licensing and design sources**: No new code dependency beyond MIT or Apache-2.0 packages
  (System.IO.Hashing is already used). Slice 1 adds two MIT packages: the Roslyn analyzer SDK
  (`Microsoft.CodeAnalysis.CSharp` 5.0.0) and `Basic.Reference.Assemblies.Net100` 1.8.14 for the
  analyzer tests. Slice 2 adds `@playwright/test` 1.63.0 (Apache-2.0, the agreement and measurement
  runners' only npm package, used in CI and tests only); the .NET WebAssembly SDK is MIT.
  Design sources (Rapier's determinism guide, the .NET vectorization guidelines, .NET on Web Workers,
  the IEEE 754 and WebAssembly floating-point specifications, and the published algorithms the core's
  math functions follow) are recorded in `research.md`.
- **Accessibility**: N/A. No web surface.
- **Quality gates**: 95% line coverage for changed `src/` files. Theories cover each step length,
  each stance, each button, each analyzer rule, each format's refusal reasons, each weapon and each
  projectile class. Tests are pure and in-process except the `simcore` runs in a fresh child process
  (`SimcoreCli.RunInFreshProcess`, as US1.7 needs), the analyzer's throwaway build (`BuildTests`) and
  the WebAssembly runs in `tools/agreement/`. Those use unique temporary directories (and the
  WebAssembly runs dynamic ports), so they are safe in parallel and against leftovers. Only the
  zero-allocation tests, the benchmark dry run and the WebAssembly host's export tests are serial,
  each for its stated reason (the export tests share the host's one static `BatchStepper`).
  Zero-allocation tests cover every step function.
- **Executable and living spec**: Every acceptance scenario maps to an automated test named in
  `tasks.md`. At each merge, every scenario, requirement and success criterion this spec states as
  current behavior has a test that passes on `main`. Slice 1 kept the items only slice 2 built (the
  WebAssembly build, its runners, the SimCore workflow and the measurement job) in a section marked
  as planned, with no test on `main` yet, and slice 2 moved them back with their tests (`tasks.md`
  T264 and T316). This spec and `tasks.md` are updated before each PR.
- **Spec independence and parallelism**: No hard dependency. The core needs nothing from sub-specs 4
  to 9; they depend on it. The vehicle-physics slice depends on this spec's collision world and
  agreement suite and is specified separately.
- **Open decisions**: None is settled. Open decision 3 (tick rate) stays open: the step length is
  configuration and tests cover 20 to 60 Hz. Open decision 5 (hit detection) stays open: projectile
  flight and hitboxes serve both server-simulated shots and client-reported hits, and this spec
  implements neither claims nor their validation. Open decisions 4 and 9 are untouched.
- **Autonomous delivery (XIII)**: Every check is an automated test or a CI job. Nothing is assigned to
  a person. Every ambiguity is recorded below as an assumption.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: Every committed recorded stream, at least 10 named movement, weapon and projectile
  scenarios (19 are committed), plus generated streams from 50 seeds, gives identical per-step hashes
  in the server build, the WebAssembly build in Node and the WebAssembly build in a browser Worker:
  zero divergent steps.
- **SC-002**: A deliberate one-ulp change in one build is reported at its first divergent step, never
  only at the end of a stream.
- **SC-003**: Every analyzer rule fails the build on its violating sample and stays silent on its
  allowed sample, and the core builds with zero analyzer diagnostics.
- **SC-004**: Each of the core's trigonometric functions stays within its documented error bound over
  its whole test table on the server build, and agrees to the bit across builds on every in-domain
  row, with a NaN on every row where the server gives one.
- **SC-005**: Steady-state movement, weapon and projectile steps allocate zero bytes after warm-up.
- **SC-006**: The agreement suite, including the browser Worker run, completes in under 10 minutes on
  a CI runner: the `agreement` job's 10-minute bound fails any run that does not.
- **SC-007**: The measurement report records the server step costs, and the WebAssembly download size,
  startup time and step cost for each build mode produced, each with its runner class.

## Assumptions

- **Every configuration leaf field is required.** No spec text said whether a JSON configuration may
  omit a scalar field; omitted ones bound as 0 or `Auto` and passed rules whose minimum is 0. Every
  leaf field is now required, matching the recorded-stream config block and the map loader, and an
  omitted one is refused as `<path>: is required` (issue #71, `contracts/config-rules.md#shape`).
- **Scope of this slice.** This spec covers character movement, character collision, weapon timing,
  projectile flight, hitboxes, the three formats, the analyzer, the agreement suite and the
  measurements. Vehicle physics (choosing Bepu, Jolt or Rapier by agreement and cost) is the next
  slice of sub-spec 3, with its own spec. Client prediction and reconciliation, hit claims and their
  validation are sub-spec 6; the client's Worker plumbing and rendering are sub-spec 8.
- **Server target.** The agreement reference is .NET 10 on Linux x64. RyuJIT on x64 compiles scalar
  `float` arithmetic to SSE single-precision instructions and doesn't contract multiply-add, so x64
  results don't vary by CPU model. Other server architectures (Arm64 developer machines) can run the
  suite, but aren't the reference.
- **WebAssembly build.** The browser build is the .NET WebAssembly runtime. A probe on 2026-11-14
  (`float` multiply-add over a million iterations) gave identical bits in the interpreted WebAssembly
  build under Node and on x64, which is consistent with WebAssembly's fully specified `f32`
  arithmetic. The `agreement` job tests the interpreted build on the prebuilt runtime pack, published
  without the `wasm-tools` workload (and with `-p:UsingBrowserRuntimeWorkload=false`, so a runner
  image that has the workload cannot relink it). The relinked interpreted build and the ahead-of-time
  build need the workload. The `measure` job installs it; where it can't be installed, or a publish
  fails or overruns its bound, the report records that mode as not produced, with the reason
  (FR-031), and the prebuilt interpreted build is still measured.
- **Square root.** IEEE 754 requires square root to be correctly rounded, and WebAssembly's `f32.sqrt`
  and x64's `sqrtss` both are, so the core may use the platform square root. Every other
  transcendental function is the core's own.
- **Input aim.** Aim is carried as fixed-point angles (16 bits per axis), so every build sees the same
  bits for the same aim; the movement and weapon steps convert them with the core's own trigonometry.
- **Spread rule.** v2's seed rule (match salt, player ID, shot counter) is implemented as a stateless
  64-bit hash of those three values, mixed with SplitMix64's finaliser, giving two uniform numbers for
  the spread cone. It needs no shared random stream, so shots can be replayed in any order.
  Directions are uniform in solid angle over the cone. The distribution is fixed by the design, and
  only the half-angle is configuration. US4.2's uniformity check runs at the 0.1% χ² level: with the
  test's fixed salt 0x0015_5EED_0000_0004 and shot counters 0 to 19,999, the hash puts the bearing's
  20,000 values in 16 bins with χ² 27.78, above the 5% level's 25.0, although the hash is uniform. The
  salt is kept rather than changed until a 5% level passes, which would choose the data to fit the
  bound (plan.md, Decisions made during implementation).
- **Step rate of a live world.** Changing the step rate of a live world is not supported in this
  feature. A world's step rate is fixed when it is created, its state is stored in units of that rate,
  and the core provides no conversion of a live state between rates (Edge Cases). A region that
  degrades from 30 to 20 Hz (constitution, degradation order) needs that conversion, which is a
  follow-up for the continent server (sub-spec 5).
- **Ballistics.** Projectiles follow gravity only (no drag) in Phase 1; drag can be added as
  configuration later without changing the format's version rules. The position at step *k* is
  computed in closed form from the launch state, so client and server can evaluate any step directly.
- **Test content.** Collision data for the agreement suite is generated by a deterministic tool from a
  fixed seed and committed: a heightfield with slopes on both sides of the slope limit, a ridge and a
  cliff, and static meshes with a wall, stairs of two rises, a low ledge, a concave corner and a
  thin wall. It stands in for the Phase 1 test map until level design supplies one.
- **Placeholder values.** Movement, weapon, recoil, heat and hitbox values are placeholders in the
  range of a modern infantry shooter (run speed 7 m/s, the simulator's infantry ceiling; capsule
  0.4 m radius and 1.8 m standing height; one automatic small arm at 600 rounds per minute; one heavy
  launcher). Game design replaces them; they are configuration, so replacing them changes no code.
- **Browsers in CI.** Headless Chromium runs the Worker suite on every CI run, and Node runs the
  WebAssembly build on every run, with the jiterpreter on and off. Firefox and WebKit run the Worker
  suite in the same job, after the required runs, when Playwright can install them there and the
  optional browsers' shared deadline, 7 minutes after the job's first step, leaves time to install and
  run them; otherwise `agreement compare` reports them as not run, which does not fail the job.
- **Expected hashes.** The expected hashes in recorded streams are generated by the server build with a
  committed regeneration command (`simcore streams record --reason`), and `simcore streams verify`
  checks the server build against them. The agreement suite checks the WebAssembly builds against
  both the server's live result and the committed hashes: `agreement prepare` checks the server
  build's run of every committed stream against its expected hashes before it writes anything, and
  every WebAssembly build's records must equal the server build's byte for byte.
- **What the WebAssembly host, runners and workflow settle (slice 2).** Where the built slice differs
  from the text slice 1 kept as planned, the text above now states what was built:
  - *The batched entry point (US2 narrative, US2.6).* The runners run every stream through the
    `RunStream` export, which gives the per-step records `agreement compare` reads. They drive
    `StepQueued`, the entry point the client will call once per frame, on every batchable stream (one
    command per step, for the first character), in batches of 1, 3 and 16, and require its records
    to equal `RunStream`'s. `StepQueued` applies its commands to the first character only, as the
    client's Worker predicts its own character, so the multi-character streams cannot go through it.
  - *The one-ulp change (US2 Independent Test).* It is a runtime perturbation, `RunStream`'s
    `perturbStep`, which moves the first character's `position.x` up by one ulp as step 15 commits,
    so step 15's record is the first that differs. It is not a patched build: the publish output is
    checked by SHA-256 integrity, so a patched file would fail to load
    (contracts/wasm-api.md#streamrunner). The WebAssembly build's perturbed run is checked in the Node
    runner, which compares it with the server's records in process and writes no records.
    `agreement compare`'s report at step 15 is checked on records perturbed the same way by the
    server's `StreamRunner` and placed under a build's folder, because no build in the work directory
    carries perturbed records (contracts/wasm-api.md#node; `'perturbation diverges at exactly its
    step'`, `DivergenceReportTests.PerturbedRecordsReportTheFirstStepAndField`,
    `AgreementCommandTests.CompareExitsOneOnADivergedBuildAndWritesItsReport`).
  - *The gate (US2.7, FR-027).* The `SimCore` workflow runs on every pull request that touches the
    core's projects, their tests and benchmarks, the runners, the content and streams, or the build
    files, and its `agreement` job fails on any divergent step, table mismatch or required build that
    did not run. The pull request is gated through auto-merge, which waits for the workflow and holds a
    pull request whose registered `agreement` check run failed or is pending. It is not a required branch-protection
    check: that is an admin-only setting, and it first needs a check that reports on every pull
    request, which the path filter rules out. While auto-merge's `REQUIRE_CHECKS` is off, it also does
    not wait for a check run that has not registered on the head commit yet, as for `Workflow tests`
    before it (the next Assumption). Both stay open follow-ups.
  - *The records compared (SC-001, US2.1, US2.2).* Every build's whole step record, state and hash,
    is compared byte for byte, which is stronger than the hashes alone, because `agreement compare`
    needs the state to name the fields that differ (US2.4).
  - *The NaN rows (US3 narrative, US3.8 (b), SC-004).* The cross-build tables accept any NaN from a
    build where the server's result is NaN, because NaN sign and payload bits are not portable: AOT
    folds `0f/0f` to `7FC00000` where x64 gives `FFC00000`, and WebAssembly leaves NaN payloads
    nondeterministic (research.md R4). Every in-domain math row has a finite result and is compared
    bit for bit, and so is every pose row (contracts/wasm-api.md#cross-build-tables). A NaN never
    reaches the state (FR-017), so the step records are still compared byte for byte.
  - *The build modes (US7, US7.2, FR-031).* There are three modes, not two: the interpreted build on
    the prebuilt runtime (what the `agreement` job tests), the interpreted build with the runtime
    relinked by the workload, and the ahead-of-time build. With the workload installed every publish
    relinks the runtime, so the first two are different binaries with different download sizes, and
    each is measured as its own mode for gate 9 to choose from (research.md R17). The compressed size
    is recorded as Brotli and gzip, the two siblings `dotnet publish` writes beside every file; startup
    and step cost are each measured in Node and in a Chromium Worker. The
    relinked and AOT builds' Node agreement with the server gates the `measure` job; no measured
    number gates.
  - *The time bound (SC-006).* "Under 10 minutes" is the `agreement` job's `timeout-minutes: 10`, so
    a run that takes longer fails. Each step after the toolchain setup has its own bound, so a step
    that hangs fails on its own (a failure, not a cancel), and a failed required step skips the steps
    after it up to `agreement compare`. The optional Firefox and WebKit installs continue on error,
    though, so the job carries on past a hung install, and the four optional steps' bounds alone
    (3 minutes each) could pass the 10 minutes and cancel the job before compare. They therefore share
    one deadline, 7 minutes after the job's first step, which sets it before checkout and the toolchain
    setup, so however long those take the deadline does not move: an install or run that cannot finish
    by then does not start, and one that would run past it is stopped. With GitHub's job set-up before
    that first step taking up to 30 seconds, compare, which takes seconds, can then still use all of
    its own 1-minute bound and reports inside the 10 minutes, and the failure upload after it, which
    runs when compare fails or reaches that bound, can still use all of its own minute (580 of the 600
    seconds). The cost is that Firefox and WebKit run only when the required steps leave them time.
  - *The Quality gates bullet.* The WebAssembly host's export tests are a third serial group, beside
    the zero-allocation tests and the benchmark dry run, because every export shares one static
    `BatchStepper`.
- **An `agreement` check run that has not registered (US2.7).** After a push to a ready pull request,
  auto-merge can read the head commit's check runs before GitHub has registered the SimCore workflow's
  `agreement` check run on that commit. With `REQUIRE_CHECKS` `"false"`, no check counts as missing,
  so in that window auto-merge can merge a commit the agreement suite never ran on. The window is older
  than this feature and holds for every check auto-merge waits for, `Workflow tests` included, and this
  feature's change to `auto-merge.yml` is the one `"SimCore"` `workflow_run` entry (T291), so
  `auto-merge.yml` is not changed here and US2 scenario 7 states only what is built: auto-merge waits
  for the workflow and holds the pull request while a registered `agreement` check run has failed or
  is still queued or running. The scenario says nothing of a check run that has not registered: this
  Assumption records that auto-merge does not wait for one while `REQUIRE_CHECKS` is `"false"`, and no
  test claims it does. What closes the window: the check first has to report on every pull
  request (the path filter skips the workflow on one that does not touch the core, and a required
  check that never reports would hold that pull request for good), then it is made a required check
  in branch protection, an admin-only setting, and `REQUIRE_CHECKS` is set to `"true"`, so a required
  check that has not registered counts as missing and is waited for. That stays an open follow-up.
- **Older specs.** `specs/013-regionizer-simulator/spec.md` and
  `specs/014-telemetry-test-harness/spec.md` were checked against this feature, and neither has a
  statement it supersedes. The `simcore` CLI's environment check (`SimEnvironment`, in
  `src/MmoEngine.SimCore.Server/SimEnvironment.cs`) keeps the simulator's environment names, so 013's
  configuration stays as written. The regionizer keeps its own determinism checks, including its
  regex banned-API scan (plan.md), and 013's FR-019 (hashes match on the same machine and build)
  still governs the regionizer simulator: this spec's cross-machine agreement covers the shared core
  only. Where the two specs touch, as in the determinism rules each states for its own code, each
  prevails for its own code.
- **Other specs and the SimCore workflow.** The specs were checked again against
  `.github/workflows/simcore.yml` and the `"SimCore"` entry in `auto-merge.yml`'s `workflow_run`
  list. `specs/001-claude-mention-agent/spec.md` describes `auto-merge.yml` without naming the
  workflows it waits for, and what it says still holds: a head commit from `claude[bot]` is never
  merged, and the `claude` check is ignored. Its FR-010, though, asked the spec that brings
  application code to add the matching toolchains and build and test commands to `claude.yml`. Specs
  013 and 014 brought .NET code and this one adds the Node runners without doing so, and this feature
  changes only `simcore.yml` and `auto-merge.yml` under `.github/`. FR-010 now states the current
  behavior: the Claude workflow still installs no toolchain and allows no build command, and adding
  them is an open follow-up. This spec prevails for what CI runs on the core; 001 keeps the rule for
  `claude.yml`. In 014 the SimCore jobs use its runner class name `gha-ubuntu-latest-x64` and pinned
  intrinsic settings, as the Harness workflow does, and Playwright here runs the agreement Worker, not
  014's deferred browser load clients, so neither 013 nor 014 has a statement the workflow
  contradicts. The merge policy (`.routines/merge-policy.md`) still says CI covers only
  `Workflow tests`; it is not a spec and is outside this feature's write scope, and the workflow
  files describe the current CI.
