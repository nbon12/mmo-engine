# Feature Specification: Browser Client Rendering

**Feature Branch**: `017-browser-client-rendering`

**Created**: 2026-12-09

**Status**: Draft

**Input**: User description: "Phase 1, sub-spec 8b (issue #86; design in issue #12, 'Sub-spec 8:
Browser client', its rendering half): build the main thread's rendering, UI and audio. It reads render
transforms from the network Worker's ring (sub-spec 8a, issue #85) and draws a 1,000-player fight
smoothly on WebGPU and WebGL2. It owns gate 9's frame-time measurement, run in CI to catch
regressions. Crowds use baked vertex animation on instances. The nearest characters use skeletal
animation with blending, capped by a tunable that starts at the attention-set size, and switch with
hysteresis and a crossfade. Distance first lowers the animation rate, then swaps in LOD meshes, then
impostors, and crowd summaries render as impostors. Per-frame budgets cap particles, decals and audio
voices, and battle audio in big fights is aggregated from each cell's firing intensity. Shaders
compile and pipelines warm during loading. The UI is a crosshair, a hit marker and the debug overlay
that draws 8a's numbers. The scene loads collision data in 015's format, so sub-spec 5's test map
drops in. Tunables are configuration behind the client's boot-time guard. Rendering starts from
recorded or seeded synthetic transforms behind one reader interface and switches to 8a's ring. The
maintainer's direction in this session (2026-12-09): 'I want you to choose a candidate stack. It needs
to be highly performant. Importantly, it looks good but also is entirely possible to be built with AI
alone. Meaning, a user like me doesn't have to create assets by hand. Go and find the best tools now
and compile a spec. Also you can make the decision on webgl vs GPU etc.' Gate 9 exit criterion it
owns: 'Frame time with 1,000 replicated bots on screen is measured on both the WebGPU and WebGL2
paths.'"

## Clarifications

### Session 2026-12-09

The maintainer drove specify in this session and delegated the choices below to the agent
(Principle XIII, "Unless otherwise specified"). Each answer is recorded in full under Assumptions.

- Q: Which stack? → A: The engine issue #12 names, Babylon.js, kept after a fresh comparison with
  three.js and the PlayCanvas engine on 2026-12-09. The comparison was close, with three.js second.
  The engine is pinned exactly, and it is Apache-2.0 (Principle VII). `research.md` records the
  comparison, what would reopen it, the pinned version, the rest of the stack (build and test
  tools, asset pipeline tools, generation services) and the sources.
- Q: WebGPU or WebGL2? → A: Both, as issue #12 has it. The client prefers WebGPU and uses WebGL2 when
  capability detection at startup finds no working WebGPU. Everything this spec requires works on
  both paths, so no player-visible feature depends on a WebGPU-only capability. WebGPU only would
  turn away the browsers and devices that issue #12 lists: between a tenth and a sixth of browsers
  today, by two public surveys. WebGL2 only would give up the interface that browsers are still
  extending. The research found no speed that WebGPU gives for free, so nothing here counts on
  one. Gate 9's criterion measures both.
- Q: What does "built with AI alone" require of this feature? → A: Every asset the client ships is
  the output of one scripted pipeline, and every input to that pipeline is something a script or an
  agent produces: generator code in the repo, a design page, or a file a generation service returned
  for a recorded prompt. No step needs a person to model, sculpt, unwrap, rig, animate, paint, record
  or edit anything (US6, US7). A generation service needs an account, which only the maintainer can
  create. So the feature is complete without one: the placeholder set is built by generators in the
  repo, and generation reports "not run" until credentials exist.
- Q: What does "looks good" mean when no person reviews the result? → A: Three things an automated
  test can hold. The look is defined: sunlight with shadows, sky light, ambient occlusion, fog, a
  drawn sky, anti-aliasing and tone mapping, with the stylized shading the style guide points to
  (US5). Golden images and image probes pin it on both paths. And generated art is scored against the
  style guide by an automated review, whose score is recorded and never gates (US7).
- Q: Does "highly performant" set a frame-time target? → A: Not an absolute one. The reference laptop
  and the minimum spec are the maintainer's open question in issue #12, and this spec does not
  answer it. It requires what makes the fight cheap whatever the hardware: character draw calls
  that do not grow with the number of characters, zero shader compiles after loading, and hard
  per-frame budgets. It measures frame time on both paths and fails a regression against a committed
  baseline. `research.md` proposes targets, labeled as estimates.
- Q: Is generated art part of gate 9? → A: No. The gate criterion this feature owns is the frame-time
  measurement (US3, US9). US6 fills the asset template's budgets and gives every placeholder a design
  page, which issue #86 asks for. US7 goes beyond the issue at the maintainer's request and
  contributes to no gate 9 criterion.
- Q: Does this settle an open decision? → A: No. Open decision 9 (browser anti-cheat) is called out:
  this feature hardens nothing. Issue #12's proposed change "the nearest characters use skeletal
  animation; baked animation covers the rest" stays reversible: the near-tier cap is a setting, and
  a cap of 0 is baked-only, as v2 has it. The style guide's **Decide** lines stay open: every choice
  they name is a look setting.
- Q: Phones and tablets? → A: The client boots wherever a path starts, which is what capability
  detection is for. This feature sets no layout or frame-time requirement for phone-sized screens.
  The game client is not a web surface, so the web-surface rule on phone, tablet and desktop widths
  does not apply to it.

## User Scenarios & Testing *(mandatory)*

The users are players, who see and hear the fight; the engineers and agents who build the network
Worker (sub-spec 8a) and gate 9 (sub-spec 9), who need a page that draws what the Worker writes and a
frame-time number they can trust; and the maintainer and the agents who add art, who need an asset to
go from a page of text to the screen with nobody modelling it by hand.

Terms used below:

- A **path** is the graphics interface the client draws through: WebGPU or WebGL2.
- A **render frame** is what rendering reads for one displayed frame: every visible entity's
  transform, class, faction and animation state, the crowd summaries, each cell's firing intensity,
  and the events since the last frame.
- A **transform source** supplies render frames: `synthetic` (a seeded generator), `recorded` (a
  committed file of frames) or `ring` (8a's Worker).
- The **near tier** draws a character with skeletal animation. The **crowd tier** draws it as an
  instance with baked animation. The **impostor tier** draws it as a flat stand-in.
- A **preset** is a named set of look settings: `low`, `medium`, `high`, and `test` for software
  rendering.
- A **raw output** is the file a generation service returns. The **intake** turns it into an
  **accepted source**, which is committed and which the build reads.
- **Software rendering** is a browser drawing without a GPU, as on a standard CI runner.
- The **placeholder set** is the assets made for this repository by generators in it.

Numbers in the scenarios are defaults of the client configuration (FR-009). They are placeholders,
not tuned values (Assumptions, "Defaults are placeholders").

### User Story 1 - The client boots on the best available path and draws the test world (Priority: P1)

A player opens the client. It checks its whole configuration before it draws anything, picks WebGPU
when the browser offers a working one and WebGL2 otherwise, loads the test world from collision data,
compiles everything it will need, and then draws 1,000 entities from the synthetic source. The
overlay names the path it chose and why.

**Why this priority**: Every other story draws through this boot and this path choice. A client
that silently draws on the wrong path, or half-starts on a bad setting, makes every later
measurement worthless.

**Independent Test**: Start the client in a browser with software rendering, once per
forced path and once with the path left to detection, on `simcore/content/test-world.mmcd` and the
synthetic source with a fixed seed. Read the boot record and the statistics interface (FR-080), and
compare the drawn transforms with the source's. Start it again with each invalid configuration from
a table and require the refusal that names the key.

**Acceptance Scenarios**:

1. **Given** a browser with a working WebGPU device and the path left to detection, **When** the
   client boots, **Then** it draws on WebGPU, and the boot record names the path, the adapter and
   whether the adapter is software.
2. **Given** a browser in which WebGPU is absent, returns no adapter or fails to create a device,
   **When** the client boots with the path left to detection, **Then** it draws on WebGL2, and the
   boot record names the reason WebGPU was not used.
3. **Given** a configuration that forces a path, **When** that path cannot start, **Then** the client
   stops with an error naming the path and the reason, and it does not draw on the other path.
4. **Given** a browser with neither path, **When** the client boots, **Then** it shows an
   unsupported-browser screen naming what is missing, reports one error and draws nothing.
5. **Given** a configuration with a missing key, an unknown key, an unknown environment name or a
   value outside its range (one case per tunable), **When** the client boots, **Then** it refuses to
   start, the error names the key and the rule it broke, and no drawing surface is created.
6. **Given** `simcore/content/test-world.mmcd`, **When** the world loads, **Then** the drawn terrain's
   height at each of 64 seeded sample points equals the file's height there within 1 mm, and every
   static mesh is drawn at its position.
7. **Given** a camera at the origin with yaw 0 and an entity at (+10, 0, +20), **When** the frame is
   drawn on either path, **Then** the entity appears left of the screen's centre, as 015's frame
   requires (yaw 0 faces +Z, and +X is to the left).
8. **Given** a collision data file that 015's rules refuse (one case per refusal in 015's golden
   fixtures), **When** the client boots, **Then** it stops with that refusal's reason.
9. **Given** the synthetic source with a fixed seed and 1,000 entities, **When** the client draws 600
   frames from a stepped clock, **Then** the set of drawn entity IDs and each one's drawn transform
   at frame 600 equal the source's.
10. **Given** loading has finished, **When** a scripted 60-second run visits every tier, class,
    animation state and effect of the current preset, **Then** the count of shader and pipeline
    compiles since loading finished is zero, on each path.
11. **Given** a running client, **When** the test destroys the graphics device or context, **Then**
    exactly one error is reported, and the client either draws again after restarting on the same
    path or shows a message naming the loss. No error is reported per frame.
12. **Given** the client served with cross-origin isolation headers, **When** it boots and runs the
    scripted run, **Then** every request it makes goes to its own origin.
13. **Given** the `test` preset, **When** the scripted run of scenario 10 ends, **Then** the count of
    graphics errors is zero on each path, and a run with a deliberately invalid draw (a test hook)
    counts one error and reports it once.

---

### User Story 2 - A 1,000-character fight animates in tiers (Priority: P1)

A player stands in a fight of 1,000 characters. The few nearest move with full skeletal animation
and blend between motions. The crowd behind them plays baked animation as instances. Farther out,
characters animate less often, then become simpler meshes, then flat stand-ins. Where the server
sends only a count for a distant crowd, the client draws that many stand-ins. Nothing pops as a
character moves between tiers.

**Why this priority**: This is the risk the architecture names: "the browser client can't render a
1,000-player fight". The tiers are what make it drawable, and the frame-time measurement means
nothing without them.

**Independent Test**: Drive the client from the synthetic source with scripted scenes on a stepped
clock, with software rendering, on each path. Read tier membership, instance counts, draw calls and
each entity's animation state from the statistics interface, and check them against the scene.

**Acceptance Scenarios**:

1. **Given** 1,000 infantry in view, 200 of them within the near range, and a near-tier cap of 24,
   **When** a frame is drawn, **Then** exactly the 24 nearest are in the near tier, and every other
   one is in the crowd tier or the impostor tier.
2. **Given** a near-tier cap of 0, **When** any scene is drawn, **Then** no character is in the near
   tier.
3. **Given** a character whose distance swings back and forth across the near range by less than the
   hysteresis margin, **When** 300 frames are drawn, **Then** it changes tier at most once.
4. **Given** a character that enters the near tier, **When** the crossfade runs, **Then** the change
   is spread over the configured crossfade time with an outgoing and an incoming weight that sum
   to one, only the skeletal animation drives it afterwards, and at the first frame its limbs are
   within 5 cm of where the baked animation had them.
5. **Given** a crossfade in progress, **When** the character leaves the near range again before it
   ends, **Then** the weights turn back from their current values without a jump.
6. **Given** the same class mix at 500 and at 1,000 entities, **When** each is drawn, **Then** the
   number of character draw calls is the same.
7. **Given** an entity whose animation state changes in a render frame (one case per state of each
   class), **When** the next frame is drawn, **Then** a crowd-tier instance plays the clip mapped to
   the new state, and a near-tier character blends to it over the configured blend time.
8. **Given** an animation state the client's mapping does not hold, **When** it is drawn, **Then** the
   entity plays its class's idle clip, and one warning is reported for that state value.
9. **Given** characters at increasing distances, **When** a frame is drawn, **Then** past the first
   threshold they animate at the lower rate, past the next they use the next LOD mesh, and past the
   last they are impostors, in that order for every class.
10. **Given** a crowd summary of 40 infantry of one faction in a cell, **When** frames are drawn,
    **Then** 40 impostors in that faction's colour are drawn inside the cell, and their positions do
    not change while the summary does not.
11. **Given** 10,000 cycles of entities entering and leaving the source, **When** the run ends with
    no entities, **Then** the instance and skeleton counts are back at their starting values.
12. **Given** ground vehicles and aircraft, **When** they are drawn, **Then** each is a rigid instance
    with the distance order of scenario 9, and none is in the near tier.
13. **Given** one scene and one seed, **When** it is drawn on each path, **Then** every entity's tier,
    LOD and animation clip are the same on both.

---

### User Story 3 - Frame time is measured on both paths, and a regression fails (Priority: P1)

An engineer, or gate 9, needs to know how long a frame takes with 1,000 characters on screen, on
WebGPU and on WebGL2, on named hardware. A job draws the same scripted fight on each path, records
the frame times with everything needed to compare runs, and stores them where the harness's rules
read them. A path the runner cannot start is "not run", never a pass.

**Why this priority**: It is the gate 9 criterion this feature owns, and the only evidence for
"highly performant".

**Independent Test**: Run the frame-time job on a standard runner. Its report must hold one row per
path with status "not run" and a reason, because the adapter is software. Run the percentile and
rule logic on committed fixture frame times and require the stated values and verdicts. On a runner
with a GPU, the same job must produce rows with numbers and every tag.

**Acceptance Scenarios**:

1. **Given** a runner whose GPU starts a path, **When** the frame-time job runs the 1,000-entity
   scenario on that path, **Then** it records p50, p95 and p99 frame time with the browser and its
   version, the path, the adapter, the preset, the transform source, the runner class, the build,
   the seed, the scenario parameters and the refresh cap.
2. **Given** a runner on which a path cannot start, or starts only on a software adapter, **When**
   the job runs, **Then** that path's row has status "not run" with the reason and no frame time.
3. **Given** a row whose tags have no committed baseline, **When** the rules run, **Then** the
   frame-time rule passes with the note "no baseline (report only)".
4. **Given** a committed baseline for a row's tags and a p95 more than the allowed regression above
   it, **When** the rules run, **Then** the frame-time rule fails and names both values.
5. **Given** rows from the synthetic source only, **When** the gate report is generated, **Then**
   gate 9's frame-time criterion is reported as not met, with the reason that no row came through
   8a's Worker.
6. **Given** a fixture of 10,000 frame times with known percentiles, **When** the job's statistics
   run on it, **Then** p50, p95 and p99 equal the known values.
7. **Given** a standard runner, **When** the correctness run draws the 1,000-entity scenario at the
   `test` preset with software rendering, **Then** it finishes inside its time bound with every
   entity drawn on each path that starts, and a path that does not start is reported "not run".
8. **Given** a job whose page stops producing frames, **When** its time bound passes, **Then** the job
   fails and its report says how many frames were drawn.

---

### User Story 4 - Budgets bound the worst frame (Priority: P2)

A player is in the densest moment of a fight: hundreds of weapons firing at once. Effects and sound
stay inside fixed limits, so the frame does not stretch. The player still hears the battle: beyond
the nearest shots, each busy area gives one blended battle sound whose loudness follows how much
firing is happening there.

**Why this priority**: Without limits, the frame time of US3 holds only for a quiet crowd. It comes
after the tiers because the fight is drawable without effects.

**Independent Test**: Feed scripted bursts of events and firing intensities from the synthetic
source on a stepped clock, and read the live counts of particles, decals and voices from the
statistics interface every frame.

**Acceptance Scenarios**:

1. **Given** fire events arriving at ten times what the particle budget can show, **When** 600 frames
   are drawn, **Then** the number of live particles never exceeds the budget, and the events that
   got no particles are the farthest from the camera.
2. **Given** impacts arriving faster than the decal budget, **When** frames are drawn, **Then** the
   number of live decals never exceeds the budget, and the oldest are removed first.
3. **Given** more sounds requested than the voice budget, **When** frames are drawn, **Then** the
   number of playing voices never exceeds the budget, and the player's own shots always get one.
4. **Given** a cell 150 m away whose firing intensity is above the aggregation threshold, **When**
   frames are drawn, **Then** exactly one battle voice plays for that cell, placed at its centre,
   and no single-shot voice plays for events in it.
5. **Given** two cells that differ only in firing intensity, **When** their battle voices play,
   **Then** the busier cell's voice is the louder.
6. **Given** a cell whose firing intensity falls to zero, **When** the configured fade time has
   passed, **Then** its battle voice has stopped and its voice is free.
7. **Given** a budget set to 0, **When** events arrive, **Then** nothing of that kind is drawn or
   played, and no error is reported.
8. **Given** a browser that blocks sound until the player acts, **When** events arrive before any
   input, **Then** no sound plays and no error is reported, and sound starts with the first input.

---

### User Story 5 - The fight looks good, and the look is pinned (Priority: P2)

A player sees a lit world, not a debug view: the sun casts shadows from characters and terrain, the
sky lights what the sun does not, creases darken, distance fades into fog under a drawn sky, edges
are smooth, and bright areas do not burn out. Characters and props carry the stylized shading the
style guide points to. A player on weaker hardware picks a lower preset, or lets the client lower
its drawing resolution, and keeps a smooth frame.

**Why this priority**: The maintainer asked for a client that looks good. It follows the tiers and
budgets because a look that only holds for an empty scene is no use.

**Independent Test**: Draw the look test scene (fixed camera, sun and seed) at every preset on each
path with software rendering. Compare each image with its committed golden image, and run the image
probes of the scenarios below.

**Acceptance Scenarios**:

1. **Given** the look test scene at each preset, **When** it is drawn on each path with software
   rendering, **Then** the image matches that preset's and path's committed golden image within the
   stated tolerance.
2. **Given** the `high` preset, **When** the scene is drawn, **Then** a point in a character's shadow
   is darker than the same ground lit, a crease is darker than open ground under the same light,
   and far terrain is closer to the fog colour than near terrain.
3. **Given** two surfaces, one twice and one eight times brighter than white, **When** the scene is
   drawn, **Then** the brighter one is still the brighter in the image, and no pixel of the image
   before tone mapping is NaN or infinite.
4. **Given** a high-contrast straight edge, **When** it is drawn at `medium` or `high`, **Then** the
   pixels along it take intermediate values.
5. **Given** the look setting for shading bands at 0 and at 2, **When** a lit sphere is drawn,
   **Then** its shading is a smooth ramp at 0 and exactly two tones at 2.
6. **Given** the look setting for outline width at 0 and above 0, **When** a character is drawn,
   **Then** it has no outline at 0 and an outline of the set width otherwise.
7. **Given** each preset, **When** the client boots with it, **Then** the features it enables are
   exactly those of the committed preset table.
8. **Given** adaptive resolution and a frame time held above the target for the configured time,
   **When** frames are drawn, **Then** the drawing resolution steps down to no less than the
   preset's lower bound, and it steps back up after the frame time has stayed below the target for
   the configured time.
9. **Given** an asset that fails to load, **When** the scene is drawn, **Then** a visible stand-in is
   drawn in its place, and one error is reported for that asset.
10. **Given** an impostor of each faction at the impostor distance, **When** it is drawn, **Then** its
    average colour lies within that faction's colour range.

---

### User Story 6 - Every asset is built from text by one pipeline (Priority: P2)

The maintainer, or an agent, wants a new thing on screen. They write its design page. One command
builds every asset from what is in the repository: generator code, design pages and recorded
generation outputs. It produces the meshes at each level of detail, the baked animation, the flat
stand-ins and the compressed textures, checks each against its budget, and writes a manifest. No
step opens a modelling tool, and nothing in the build needs the network or an account.

**Why this priority**: The maintainer will not make assets by hand, so a pipeline that needs a hand
anywhere blocks all art. It is P2 because the first two stories can start on a few hard-coded
shapes.

**Independent Test**: Run the asset build twice from a clean checkout with the network disabled, and
compare the two manifests and outputs. Run it on fixture sources that each break one rule, and
require the failure that names the asset and the rule.

**Acceptance Scenarios**:

1. **Given** a clean checkout and no network, **When** the asset build runs, **Then** it produces
   every asset in the manifest and exits successfully.
2. **Given** the same sources and tool versions, **When** the build runs twice, **Then** the two
   manifests are identical byte for byte.
3. **Given** a source whose built asset exceeds one budget (one case per budget), **When** the build
   runs, **Then** it fails and names the asset, the budget and the measured value.
4. **Given** an asset with no design page, or a page that lacks a required property, **When** the
   build runs, **Then** it fails and names the asset and what is missing.
5. **Given** the built infantry character, **When** it is inspected, **Then** it has every configured
   LOD with strictly fewer triangles at each step, baked animation for every animation state of its
   class, and impostor views for every configured angle, and the format validator reports no
   errors.
6. **Given** a binary source file with no provenance record, **When** the build runs, **Then** it
   fails and names the file.
7. **Given** a built manifest, **When** the client loads an asset whose bytes do not match the
   manifest's hash, **Then** the client refuses the asset, draws the stand-in and reports one error.
8. **Given** the asset page template and the placeholder set, **When** the design check runs, **Then**
   the template has a value for every budget, each labeled an estimate or a measurement, and every
   placeholder asset has a page whose budgets equal the build's.
9. **Given** a built asset, **When** the build finishes, **Then** a preview sheet showing each LOD and
   the impostor is written beside the asset's design page, and the build report lists the asset's
   triangles per LOD, its bytes and its use of each budget.

---

### User Story 7 - Generated art replaces a placeholder with no hand work (Priority: P3)

The maintainer wants the soldier to stop being a placeholder. They, or an agent, write the look
into the soldier's design page and run the generation command. A generation service returns a model.
The pipeline turns it into the same kind of asset the placeholder was: the right size and facing,
inside the budgets, on the class's shared skeleton with the shared animations, with its levels of
detail and stand-ins. An automated review scores it against the style guide. The client draws the
new soldier with no change to its code. With no account configured, the command says so and
changes nothing.

**Why this priority**: It is what "built with AI alone" means for real art. It is P3 because
nothing in gate 9 needs it, and the placeholder set keeps every other story complete.

**Independent Test**: Run the intake on fixture raw outputs and require assets that pass the same
checks as placeholders. Run the generation command with no credentials and require "not run" for
every asset and no change to the repository. Run it against a stand-in service with a fixture
response and require the cached output and its provenance record.

**Acceptance Scenarios**:

1. **Given** a design page and a fixture raw output for a character, **When** the intake runs and
   the asset is built, **Then** it has the page's stated height, faces +Z, stands on the origin, fits
   every budget of its class, uses the class's shared skeleton and plays every animation state.
2. **Given** an accepted generated asset, **When** the client boots, **Then** it draws that asset
   wherever the placeholder with the same asset ID was drawn, and the tests of US2 pass unchanged.
3. **Given** no generation credentials, **When** the generation command runs, **Then** it reports "not
   run" with the reason for every asset, exits successfully and writes nothing.
4. **Given** credentials for a stand-in service and a page marked for generation, **When** the
   command runs, **Then** it keeps the returned file in its cache by content hash and writes a
   provenance record: the service, the model version, the prompt, the hashes of any input images
   and of the returned file, the date and the terms of use that applied.
5. **Given** a page whose generation inputs have not changed since its accepted source was made,
   **When** the command runs again, **Then** it makes no request for that page.
6. **Given** a run that would make more requests than the request cap, or cost more than the cost
   cap by the service's stated prices, **When** the command runs, **Then** it makes no request, and
   it names the cap and the amount asked for.
7. **Given** raw outputs that the intake cannot bring inside the budgets or onto the shared
   skeleton, **When** the configured number of tries for that asset is used up, **Then** the command
   stops trying, each rejection is recorded with its reason, and the placeholder stays in the
   manifest.
8. **Given** an accepted generated asset and review credentials for a stand-in reviewer, **When** the
   style review runs, **Then** a score against the style guide's rubric is recorded with the asset,
   and a low score does not fail the build.
9. **Given** a design page for a sound and a fixture raw output for it, **When** the intake runs,
   **Then** the built sound is at the target loudness, trimmed of leading silence and inside its
   size budget.

---

### User Story 8 - The player sees a crosshair, hit markers and the overlay (Priority: P2)

A player aims with a crosshair and sees a marker when the server confirms a hit. An engineer turns
on the overlay and reads the same numbers the bots log, next to the renderer's own: the path, the
frame time, the draw calls, how many characters are in each tier and how much of each budget is in
use.

**Why this priority**: The overlay is how people and bots compare what they see, and gate 9's work
depends on that. The crosshair and hit marker are the least a shooter needs on screen.

**Independent Test**: Drive the client from the synthetic source, which carries scripted hit
confirmations and overlay numbers, and read the page: the crosshair's position, the marker's
lifetime and the overlay's text.

**Acceptance Scenarios**:

1. **Given** any window size and pixel ratio from a table, **When** the client draws, **Then** the
   crosshair's centre is within one pixel of the drawing surface's centre.
2. **Given** an accepted hit confirmation in a render frame, **When** frames are drawn, **Then** the
   hit marker is visible for the configured time and then gone.
3. **Given** a rejected hit confirmation, **When** frames are drawn, **Then** no hit marker appears.
4. **Given** a source that supplies 8a's numbers, **When** the overlay is on, **Then** it shows round
   trip, loss, input buffer depth, corrections, staleness per tier and bytes per second, equal to
   the source's values.
5. **Given** a source that does not supply 8a's numbers, **When** the overlay is on, **Then** each of
   those fields reads "n/a", never zero.
6. **Given** the overlay on, **When** frames are drawn, **Then** it shows the path, the adapter, the
   preset, frame time p50, p95 and p99 over the last window, draw calls, the count in each tier,
   the use of each budget and the compiles since loading, each equal to the statistics interface's
   value.
7. **Given** the overlay off, **When** frames are drawn, **Then** no overlay element is in the page.

---

### User Story 9 - Rendering reads 8a's ring unchanged (Priority: P3)

The network Worker lands. The page stops reading synthetic transforms and reads the Worker's ring.
Nothing in rendering changes, because rendering only ever read render frames through one
interface. The frame-time job then measures 1,000 bots that really came through the Worker, which
is what closes gate 9's criterion.

**Why this priority**: It is the last step of the criterion, and it cannot start before 8a's ring
contract exists (Constitution Requirements, "Spec independence").

**Independent Test**: Decode 8a's golden ring fixtures through the ring source and compare the
render frames with the fixtures' expected contents. Run the tests of US1, US2, US4 and US8 with the
ring source fed by a fixture writer.

**Acceptance Scenarios**:

1. **Given** 8a's golden ring fixtures, **When** the ring source reads each, **Then** the render frame
   equals the fixture's expected entities, summaries, intensities and events.
2. **Given** a ring whose layout version the client does not support, **When** the client boots with
   the ring source, **Then** it stops with an error naming both versions.
3. **Given** a writer that updates the ring while the reader reads it, **When** 100,000 frames are
   read, **Then** every render frame equals one that the writer completed.
4. **Given** a Worker that stops writing, **When** frames are drawn, **Then** the last complete render
   frame stays on screen, the overlay shows its age, and one warning is reported.
5. **Given** the ring source fed by a fixture writer with the synthetic scenes, **When** the tests of
   US1, US2, US4 and US8 run, **Then** they pass with no change to rendering code or to the tests'
   assertions.
6. **Given** 8a's Worker playing a recorded feed of 1,000 bots, **When** the frame-time job runs,
   **Then** its rows carry the transform source "ring, recorded feed", and the gate report counts
   them toward gate 9's criterion.

---

### Edge Cases

- **No entities, and too many.** An empty render frame draws the world alone. Entities beyond the
  client's capacity are not drawn; they are counted, and the count is reported at most once a
  second.
- **Everyone is near.** With 1,000 characters inside the near range, the cap still holds. The nearest
  win, and equal distances are ordered by entity ID, so the choice is the same on every run.
- **A teleport.** An entity that jumps across the map changes tier at once, with no crossfade from
  the old place.
- **A hidden tab, and a long frame.** When the browser stops calling the client, or a frame takes
  far longer than usual, animation and effects advance by a clamped step. There is no burst of
  catch-up work when the tab returns.
- **Resize, pixel ratio and full screen.** The drawing surface follows the window. A change
  causes no shader compile and keeps the crosshair centred.
- **Far from the origin.** An entity 8,192 m from the origin, the limit of 015's frame, is drawn as
  steadily as one at the origin (FR-013).
- **A software adapter.** The client boots on it and says so in the boot record, because tests need
  it. The frame-time job reports it "not run".
- **No compressed-texture format in common.** The client picks, per device, a format the device
  supports. If it supports none, textures load uncompressed and the boot record says so.
- **An unknown class.** An entity whose class has no asset is drawn as the stand-in, with one
  warning for that class.
- **A preset change while running.** The client returns to its loading state, compiles what the new
  preset needs, and only then draws again, so the zero-compile rule holds outside loading.
- **Sound is unavailable.** With no audio device, or sound blocked for the whole session, the client
  runs silently and reports nothing per frame.
- **A browser update changes software rendering.** Golden images are tied to the pinned browser
  build and the pinned software renderer. A script regenerates them in the same change that moves
  either pin.
- **A generation service returns something odd.** The wrong up axis or scale, several loose meshes,
  huge textures, no materials: the intake corrects what it can measure and rejects the rest with a
  reason.
- **A generation service changes its terms.** Each stored output keeps the terms that applied when
  it was generated. Outputs already stored are not regenerated.
- **Region merges, splits, portals and tick overruns.** N/A. Rendering reads render frames only,
  and those come from Delivery through 8a's Worker. A closed portal hides entities before a render
  frame ever holds them.

## Requirements *(mandatory)*

### Functional Requirements

**Boot, configuration and path choice**

- **FR-001**: The client MUST validate its whole configuration before it creates a drawing surface.
  On a missing key, an unknown key or a value outside its range, it MUST refuse to start, show a
  full-page error that names the key and the rule it broke, report the error once and draw nothing.
- **FR-002**: The configuration MUST name its environment, and the guard MUST refuse a name outside
  the constitution's set: `Development`, `Dev`, `Test`, `Staging` and `Production`.
- **FR-003**: With the path left to detection, the client MUST draw on WebGPU when the browser gives
  it a working device, and on WebGL2 otherwise. With neither, it MUST show an unsupported-browser
  screen that names what is missing. The boot record MUST state the path, the adapter, whether the
  adapter is software, and the reason a preferred path was not used.
- **FR-004**: The configuration MAY force a path. A forced path that cannot start MUST stop the
  client with an error naming the path and the reason. The client MUST NOT fall back from a forced
  path.
- **FR-005**: Every behavior this spec requires MUST work on both paths. A committed
  path-differences table lists each difference between the paths. It MUST have no row for a
  required behavior, and a test MUST fail when a test of a required behavior is skipped on one path.
- **FR-006**: The client MUST compile every shader and pipeline that any tier, class, animation
  state, effect and feature of the current preset can use while it loads. After loading finishes,
  the count of compiles MUST stay at zero for as long as the preset does not change. A preset
  change MUST return the client to its loading state.
- **FR-007**: When the graphics device or context is lost, the client MUST report it once, then
  either restart on the same path, at most the configured number of times, or show a message
  naming the loss. It MUST NOT report an error per frame.
- **FR-008**: The client MUST request code and assets only from its own origin, the engine's
  decoders and workers included, so that it runs under the cross-origin isolation that sub-spec 8a
  requires. A test MUST fail on any request to another origin.
- **FR-009**: Every tunable MUST live in the client configuration, with a validator and a committed
  default: the path, the preset, the transform source and its parameters, the near-tier cap and
  range, the hysteresis margin and minimum stay, the crossfade and blend times, the distance
  thresholds per class, the capacity, each budget, the audio aggregation threshold and fade time,
  the look settings, the resolution bounds and target, the hit-marker time, and the frame-time
  job's scenario. No tunable is a constant in code.
- **FR-010**: The client has one configuration and one guard, shared with sub-spec 8a. Whichever of
  this feature and sub-spec 8a merges first creates the client package, the configuration and the
  guard, and the other extends them.

**Scene and transform source**

- **FR-011**: The scene MUST use 015's frame: right-handed, Y up, metres, yaw 0 facing +Z and
  positive yaw turning toward +X, positive pitch looking up. A test MUST check known poses on both
  paths.
- **FR-012**: The client MUST build the world it draws from a collision data file in 015's format
  version 1: the terrain from the heightfield, and the static meshes. Its decoder MUST give 015's
  result on every one of 015's golden collision fixtures, refusals included.
- **FR-013**: Drawing MUST stay steady across 015's whole coordinate range. For an entity 8,192 m
  from the origin, the drawn position MUST differ by less than one pixel, at 1920 × 1080, from the
  same scene moved to the origin.
- **FR-014**: Rendering MUST read render frames through one reader interface with three sources:
  `synthetic`, `recorded` and `ring`. The synthetic source MUST be deterministic from its seed and
  MUST be able to supply at least 1,000 entities of every class in every animation state, crowd
  summaries, firing intensities, and fire, impact and hit-confirmation events. Rendering code MUST
  NOT branch on which source is in use.
- **FR-015**: A render frame MUST hold what rendering needs, and nothing rendering reads may come
  from elsewhere: the view (camera position and look); per entity, a stable ID, class, faction,
  position, orientation, aim pitch, animation state and the time that state began; per crowd
  summary, its cell and the count per class and faction; per cell, its firing intensity; the fire,
  impact and hit-confirmation events since the last frame; and, when the source has them, 8a's
  overlay numbers. A field missing from 8a's ring is a versioned change to that contract.
- **FR-016**: Animation, effects and sound MUST advance from one frame clock that tests can step.
  The step MUST be clamped, so a hidden tab or a long frame causes no burst of catch-up work.

**Characters: tiers and distance**

- **FR-017**: The crowd tier MUST draw each character as an instance of its class's mesh with baked
  animation, each instance with its own clip and phase.
- **FR-018**: The near tier MUST draw a character with skeletal animation and blending. At most the
  near-tier cap of characters are in it (default 24, allowed 0 to 64): the nearest to the camera
  inside the near range, with equal distances ordered by entity ID. A cap of 0 MUST leave every
  character in the crowd and impostor tiers.
- **FR-019**: A character MUST change between the near and crowd tiers only when it is past the
  boundary by the hysteresis margin and has stayed in its tier for the minimum stay.
- **FR-020**: A change between the near and crowd tiers MUST crossfade over the configured time,
  with an outgoing and an incoming weight that sum to one. The weights may blend the two tiers'
  poses or their two drawn images; either way the character is never drawn at full weight twice
  and never missing. The incoming tier starts at the outgoing one's animation phase. A crossfade
  interrupted by another change MUST continue from its current weights.
- **FR-021**: A committed table MUST map every animation state of every class to a clip, in both
  tiers. A state missing from the table plays the class's idle clip and is reported once per state
  value.
- **FR-022**: With distance, a character MUST first animate at a lower rate, then use LOD meshes,
  then become an impostor, at thresholds configured per class. The guard MUST refuse thresholds
  that are out of that order.
- **FR-023**: The impostor tier MUST draw a flat stand-in from the asset's impostor views, choosing
  the view by the angle to the camera, tinted with the faction's colour.
- **FR-024**: Each crowd summary MUST be drawn as impostors, as many as its counts say, up to the
  configured cap per cell. Their places inside the cell MUST depend only on the cell and the
  impostor's index, so they do not move between frames.
- **FR-025**: Character draw calls MUST NOT grow with the number of entities. The crowd and impostor
  tiers use a number that depends only on the classes, LODs and tiers in view. The near tier uses
  at most a fixed number per character in it, so the near-tier cap bounds its total.
- **FR-026**: The client MUST draw at least its configured capacity of entities (default 2,048, at
  least 1,000). Entities beyond the capacity are not drawn, and their count is reported at most
  once a second.
- **FR-027**: Ground vehicles and aircraft MUST be drawn as rigid instances with LOD meshes and
  impostors under FR-022. They are never in the near tier.
- **FR-028**: Entities that leave MUST free their instances and skeletons. After any sequence of
  entities entering and leaving that ends with none, every count MUST be back at its starting
  value.
- **FR-029**: Tier, LOD and clip selection MUST NOT depend on the path.

**Budgets, effects and sound**

- **FR-030**: Live particles MUST never exceed the particle budget. When events ask for more, the
  events farthest from the camera get none, and the player's own shots come first.
- **FR-031**: Live decals MUST never exceed the decal budget. The oldest are removed first.
- **FR-032**: Playing voices MUST never exceed the voice budget. The player's own shots always get a
  voice; other sounds are ordered by distance.
- **FR-033**: A cell whose firing intensity is at or above the aggregation threshold, and whose
  events get no voices of their own, MUST play one looping battle voice at the cell's centre. Its
  loudness MUST rise with the intensity, and it MUST fade out and free its voice within the fade
  time once the intensity is zero. Battle voices count against the voice budget.
- **FR-034**: The client MUST handle at most the configured number of events per frame. It drops
  the rest and counts them.
- **FR-035**: The client MUST play no sound before the player's first input, MUST report no error
  when sound is blocked or absent, and MUST start sound with the first input.
- **FR-036**: A budget of 0 MUST switch that kind of effect or sound off without error. The use of
  every budget MUST be readable from the statistics interface.

**The look and presets**

- **FR-037**: At the `high` preset the client MUST draw: sunlight with shadows cast by terrain,
  static meshes and characters; ambient light from the sky; ambient occlusion; distance fog; a sky
  drawn without an image asset; anti-aliasing; and tone mapping to the display's range. Shadow
  edges MUST NOT crawl as the camera moves: a camera step smaller than one shadow texel leaves the
  shadow map unchanged.
- **FR-038**: No NaN or infinite value may reach the display. A test reads the image before tone
  mapping in the look test scene and in the 1,000-entity scenario.
- **FR-039**: The look MUST have settings for every choice the style guide leaves open that
  rendering can express: the number of shading bands (0 is smooth), the outline width (0 is none)
  and its colour mode, the highlight style, the colour saturation and the faction colours. Each has
  a committed default.
- **FR-040**: The presets `low`, `medium`, `high` and `test` MUST each enable exactly the features
  of a committed preset table. The `test` preset MUST be deterministic under software rendering.
- **FR-041**: The drawing resolution MUST be either fixed or adaptive. When adaptive, it moves
  between the preset's bounds toward the configured target frame time, with a minimum time between
  steps in each direction. It is fixed in the `test` preset.
- **FR-042**: The look MUST be pinned by a committed golden image per preset and path, drawn with
  software rendering from the look test scene, and by the image probes of US5. A script regenerates
  the golden images, and a change to them is a change to this feature's committed files.
- **FR-043**: An asset that is missing, fails to load or fails its hash check MUST be drawn as a
  visible stand-in and reported once per asset.
- **FR-044**: A faction's colour MUST stay readable at the impostor distance: an impostor's average
  colour lies inside its faction's configured colour range.

**Crosshair, hit marker and overlay**

- **FR-045**: The client MUST draw a crosshair whose centre is within one pixel of the drawing
  surface's centre at every window size and pixel ratio.
- **FR-046**: An accepted hit confirmation in a render frame MUST show a hit marker for the
  configured time. A rejected one shows nothing.
- **FR-047**: The overlay MUST show 8a's numbers from the render frame: round trip, loss, input
  buffer depth, corrections, staleness per tier and bytes per second. A number the source does not
  supply reads "n/a".
- **FR-048**: The overlay MUST show rendering's own numbers from the statistics interface: the path,
  the adapter, the preset, frame time p50, p95 and p99 over the last window, draw calls, the count
  in each tier, the use of each budget, the drawing resolution and the compiles since loading. With
  the overlay off, none of its elements is in the page.

**Assets and the build pipeline**

- **FR-049**: One build command MUST produce every asset the client loads, and a manifest, from
  sources in the repository. The client MUST load no asset that is not in the manifest.
- **FR-050**: An asset's source MUST be `procedural` (generator code in the repository), `generated`
  (a file the intake accepted from a generation service's output, FR-064) or `authored` (a file a
  person made or licensed). Every source file that is not code MUST have a provenance record
  (FR-063), and the build MUST fail on one without. Nothing this feature requires has an `authored`
  source.
- **FR-051**: Every asset MUST have a design page under `design/` with the template's properties.
  The build MUST fail on an asset with no page or a page that lacks a required property.
- **FR-052**: Every class MUST have budgets in validated configuration: triangles per LOD, bones,
  texture size, materials, baked animation length, impostor views and size, and, for sounds,
  length and bytes. The asset page template MUST carry the same values, each labeled an estimate
  or a measurement. An asset over a budget MUST fail the build with the asset, the budget and the
  measured value.
- **FR-053**: The build MUST give each character class its LOD meshes, baked animation for every
  animation state of the class and impostor views; each rigid class its LOD meshes and impostor
  views; and compressed textures and geometry for all of them. Each output MUST pass the asset
  format's validator with no errors.
- **FR-054**: The build MUST be repeatable: the same sources and pinned tools give the same manifest
  byte for byte, on any machine. A stage that draws images, such as the impostor views and the
  preview sheets, cannot promise the same bytes on every machine. Its output is therefore committed
  with the hash of its inputs, the build reuses it while that hash is unchanged, and a check draws
  it again and requires a match within a stated image tolerance.
- **FR-055**: The build MUST need neither the network nor any credential.
- **FR-056**: The manifest MUST have a version and, per asset, the ID, class, content hash, size,
  source kind, generator or provenance record, and license. The client MUST refuse a manifest whose
  version it does not support, and MUST treat an asset whose bytes do not match its hash as
  failed (FR-043). The build MUST also write a report of every asset's triangles per LOD, bytes
  and use of each budget, and a preview sheet beside each asset's design page.
- **FR-057**: The placeholder set MUST cover everything this spec draws or plays: one infantry
  character, one ground vehicle and one aircraft, usable by every faction through its colour; the
  terrain surface and the sky; the muzzle flash, tracer, impact and decal; the shot, impact and
  battle sounds; and the crosshair and hit marker. Every item's source is `procedural`.
- **FR-058**: Assets MUST ship in open formats whose decoders are licensed under Principle VII, and
  the decoders MUST be served from the client's own origin (FR-008).
- **FR-059**: Placeholder sounds MUST be synthesized by code in the repository and brought to the
  target loudness by the build.

**Generated art**

- **FR-060**: A generation command MUST, for each design page marked for generation, send the page's
  brief and reference images to the configured generation service, keep the returned file in a
  cache by its content hash, write its provenance record and run the intake on it (FR-064). The
  service sits behind one interface, so that another can replace it without a change elsewhere.
- **FR-061**: Without credentials for a service, the generation command and the style review MUST
  report "not run" with the reason for each asset, exit successfully and change nothing. No test
  may need real credentials.
- **FR-062**: The generation command MUST make no request for a page whose generation inputs have
  not changed since its accepted source was made. Before making any request, it MUST refuse a run
  that would exceed the configured cap on requests or on cost at the service's stated prices. It
  MUST make at most the configured number of tries per asset. It MUST offer a dry run that lists
  what it would request and what that would cost, and every run MUST record what it requested and
  spent.
- **FR-063**: A provenance record for a `generated` source MUST hold the service, the model and its
  version, the prompt, the hashes of any input images and of the returned file, the date, and the
  terms of use that applied, with where and when they were read. For an `authored` source it MUST
  hold the author and the license. It MUST NOT hold a credential. A source whose terms do not allow
  commercial use and redistribution MUST be rejected.
- **FR-064**: The intake MUST turn a raw output into an accepted source that builds under the same
  rules as a placeholder: the design page's stated size, 015's frame with the model facing +Z and
  standing on the origin, every budget of its class, the look's material model and, for a
  character, the class's shared skeleton and animation set. The accepted source MUST be inside the
  committed size limit per asset. An output the intake cannot bring inside these rules MUST be
  rejected with the reason.
- **FR-065**: An accepted generated asset MUST take the asset ID of the placeholder it replaces, so
  that the client draws it with no change to client code. A rejected one MUST leave the placeholder
  in the manifest.
- **FR-066**: The style review MUST draw each accepted generated asset from fixed angles, score the
  images against a committed rubric taken from the style guide, and record the score and the
  reviewer's reasons with the asset. The score MUST NOT fail the build.
- **FR-067**: Generated sounds MUST pass through the same command and intake: target loudness,
  leading silence trimmed, and the size budget.

**Frame-time measurement**

- **FR-068**: A frame-time job MUST draw the committed 1,000-entity scenario (seed, class mix, camera
  route, preset, warm-up and length) on each path and record the time of every frame after
  warm-up, with p50, p95 and p99.
- **FR-069**: Every row MUST carry the browser and its version, the path, the adapter, the preset,
  the transform source, the runner class, the build, the seed, the scenario parameters and the
  refresh cap: off, or the display rate that capped the frames. The job MUST run with the cap off
  where the browser allows it, because a capped frame hides every time below the cap.
- **FR-070**: The rows MUST be stored where the harness's rules read them, as a run kind of their
  own. A baseline-mode rule on p95 frame time MUST report only until a baseline exists for a row's
  browser, path, adapter, preset, transform source and runner class, and MUST fail a row that
  regresses from its baseline by more than the rule allows.
- **FR-071**: A path that cannot start on the runner, or that starts only on a software adapter,
  MUST be reported "not run" with the reason. "Not run" is never a pass and never carries a frame
  time.
- **FR-072**: A gate report MUST state, for each path, whether gate 9's frame-time criterion is met.
  Only rows whose transform source is 8a's Worker playing a recorded feed count. Rows from the
  synthetic and recorded sources never do.
- **FR-073**: This feature MUST set no absolute frame-time target. Targets are configuration keyed
  by runner class, empty until the reference hardware is named, and a fixed-mode rule applies only
  where one is set.
- **FR-074**: The correctness tests MUST run on standard runners with software rendering, on each
  path that starts there, inside a stated time bound. A path that does not start there is
  reported "not run".
- **FR-075**: The job MUST also record, and never gate on, the bytes of assets downloaded per
  preset, the growth of the script heap per frame after warm-up, and the time from navigation to
  the first drawn frame of the scenario.

**The ring source**

- **FR-076**: The ring source MUST read 8a's ring layout at the contract's version, give the
  expected render frame for every one of 8a's golden fixtures, and stop the client with an error
  naming both versions when the ring's version is not supported.
- **FR-077**: The ring source MUST only ever return a render frame that the writer completed.
- **FR-078**: When the Worker stops writing, the client MUST keep drawing the last complete render
  frame, show its age in the overlay and report one warning.
- **FR-079**: Switching to the ring source MUST need no change to rendering code. The tests of US1,
  US2, US4 and US8 MUST pass with the ring source fed by a fixture writer.

**Statistics and error reporting**

- **FR-080**: One statistics interface MUST be the only source for the overlay, the tests and the
  frame-time job: the boot record, compiles since loading, graphics errors, draw calls, the count
  in each tier and LOD, instances and skeletons, the use of each budget, dropped events, undrawn
  entities, the drawing resolution and frame times.
- **FR-081**: Errors and warnings MUST go through one reporter that tags each with the environment,
  the release and the path, sends each cause once, and sends nothing that identifies a player. With no
  reporting address configured it sends nothing; the guard allows that only in `Development` and
  `Test`.
- **FR-082**: The graphics interface's own validation is a test oracle. The client MUST count every
  error the path reports (a WebGPU validation or out-of-memory error, a WebGL error) and send each
  cause through the reporter once. In the `test` preset it MUST check for errors every frame on
  both paths, and every browser test MUST fail when the count is not zero at its end.

### Key Entities

- **Path**: WebGPU or WebGL2, chosen at boot by detection or forced by configuration.
- **Boot record**: the path, the adapter, whether it is software, the preset, the manifest version
  and the reason a preferred path was not used.
- **Client configuration**: every tunable with its validator and default, one object for the whole
  client (FR-009, FR-010).
- **Render frame**: the view, the entities, the crowd summaries, the firing intensities and the
  events that rendering reads for one displayed frame (FR-015).
- **Transform source**: the synthetic generator, a recorded file or 8a's ring, behind one reader
  interface.
- **Tier**: near, crowd or impostor, per character, with the LOD inside the crowd tier.
- **Crowd summary**: a cell and its counts per class and faction, drawn as impostors.
- **Budget**: a cap on live particles, live decals, playing voices or events per frame.
- **Battle voice**: one looping sound for a cell, driven by that cell's firing intensity.
- **Preset**: `low`, `medium`, `high` or `test`, each a row of the preset table.
- **Look settings**: the stylized-shading choices the style guide leaves open, with defaults.
- **Golden image**: the committed picture of the look test scene for one preset and path.
- **Asset**: one thing the client loads, with its ID, class, source kind, budgets and design page.
- **Design page**: the page under `design/` that states what an asset is, its size, its budgets and,
  for generation, its brief and reference images.
- **Provenance record**: where a generated file came from and under which terms (FR-063).
- **Manifest**: the versioned list of built assets with their hashes, sizes, sources and licenses.
- **Placeholder set**: the procedural assets that make the client complete with no generation.
- **Style review**: an automated score of a generated asset against the style guide's rubric.
- **Frame-time row**: one path's result from one run of the frame-time job: percentiles and tags, or
  "not run" and a reason.
- **Statistics interface**: the one place the overlay, the tests and the job read the client's
  numbers.

### Constitution Requirements *(mandatory when applicable)*

- **Component and surface**: The browser client's main thread (rendering, crosshair, hit marker,
  overlay and sound), its asset build and generation commands, the frame-time job, the harness's
  new run kind and rule, and pages under `design/`. It is part of the game client, not a web
  surface. No server component, endpoint or wire message is added.
- **State ownership**: The client owns no game state. A render frame is a read-only copy whose
  single writer is 8a's Worker; the synthetic and recorded sources stand in for it. Presentation
  state (tiers, crossfades, particles, decals, voices) has one writer, the main thread's frame
  loop. The manifest is written only by the build, and accepted sources and their provenance
  records only by the generation command.
- **Interaction class**: N/A. Rendering adds no interaction and affects no claim, portal or region.
  It presents state that Delivery already sent.
- **Authority and disclosure**: The server stays authoritative (Principle IV). The client draws only
  what a render frame holds and decides nothing. The hit marker shows the server's confirmation,
  never the client's own guess. A crowd summary is drawn from its counts alone. The overlay shows
  only numbers the client already has.
- **Persistence and write policy**: N/A. Nothing is persisted. Configuration, golden images, design
  pages, provenance records and fixtures are committed files; built assets are build outputs.
- **Contracts**: Consumed: 015's collision data format version 1, verified on 015's golden fixtures
  (FR-012), and 8a's ring layout, verified on 8a's golden fixtures (FR-076). Defined here, each with
  a documented, validated shape: the client configuration, the manifest, the provenance record, the
  design page's properties, the preset table and the frame-time row. Extended: 014's rule files
  gain a run kind for frame-time runs, and 014's `spec.md` and contract are updated in the same
  pull request. No game wire message changes.
- **Performance and evidence**: Frame times are measurements, each with its tags (FR-069). This spec
  states no frame-time target (FR-073), and the targets `research.md` proposes are estimates. What
  it requires of cost is structural and testable without a GPU: FR-006, FR-025 and the budgets.
  Numbers measured on a GPU never fail CI except through a committed baseline (FR-070). Every
  default in the client configuration is a placeholder. This feature sets no tuning value of
  Principle VI.
- **Security and abuse controls**: Collision data, manifests, assets, ring contents and generation
  outputs are untrusted input: decoded with bounded counts and sizes, and never
  executed. The client loads nothing from another origin (FR-008). Generation credentials come only
  from the environment or a secret store, and never appear in the repository, a log, a provenance
  record or the client bundle. The generation command is bounded by its request cap, its dry run
  and its provenance trail (FR-062, FR-063). Authentication is not part of this feature: joining is
  sub-spec 4's and 8a's.
- **Observability**: The boot record, the statistics interface, the overlay and the frame-time rows.
  Errors and warnings go through one reporter, tagged with environment and release, once per cause
  (FR-081). Reports hold no player identity, chat, token or credential. The build and generation
  commands log what they did per asset.
- **Licensing and design sources**: The engine is Apache-2.0. Every package bundled into the client
  MUST be MIT or Apache-2.0, checked by a license scan of the bundle in CI; a package outside those
  would need a PATCH amendment, which no automation makes, so it is not used. Build and test tools
  run as separate processes in development and CI. Generation services are hosted services, not
  code dependencies; the terms that applied to each output are recorded, and an output without
  commercial and redistribution rights is rejected (FR-063). Design sources are recorded in
  `research.md`.
- **Accessibility**: N/A. The game client is not a web surface.
- **Quality gates**: 95% line coverage for changed client, build and generation source files.
  Parametrized tests, the client runner's form of a Theory, cover each path, preset, class,
  animation state, budget, tunable, refusal and percentile fixture. Tests run on a stepped clock
  with seeded sources, take dynamic ports and unique temporary directories, and assume other tests
  and leftovers from earlier runs. Browser tests run on software rendering on both paths. The
  frame-time job is the load test of this feature and runs on a runner with a GPU.
- **Executable and living spec**: Every acceptance scenario maps to an automated test named in
  `tasks.md`. What a GPU would measure is stated as the job's behavior (it records, or it reports
  "not run"), not as a number, so every statement here is true on a standard runner. US9's
  scenarios run on 8a's fixtures and Worker and are implemented when those exist. Where this feature
  makes a statement of 014 incomplete (its run kinds), 014's `spec.md` is updated in the same pull
  request.
- **Spec independence and parallelism**: US1 to US8 are completable now, from the synthetic and
  recorded sources. Two hard dependencies are already met: 015 (the collision data format, the
  frame and the test world) and 014 (the harness's store, rules and baselines). Two are not, and
  both belong to US9 only: 8a's ring layout contract with its golden fixtures and stub Worker, and
  8a's Worker playing sub-spec 7's recorded feed, which gate 9's criterion needs. The split could
  not remove them, because "replicated bots" means transforms that came through the Worker.
  `plan.md` records both, as issue #85 asks 8a's plan to. The client package is shared with 8a
  (FR-010), and neither feature waits for the other to create it.
- **Open decisions**: None is settled. Open decision 9 (browser anti-cheat) is untouched: this
  feature hardens nothing and hides nothing. Open decisions 3, 4 and 5 are untouched: a render
  frame is the same whatever the tick rate, the transport and the way hits are decided. Issue #12's
  proposed change on skeletal animation stays reversible through the near-tier cap (FR-018). The
  reference hardware of issue #12's open questions stays unset (FR-073). The style guide's
  **Decide** lines stay open as look settings (FR-039).
- **Autonomous delivery (XIII)**: Every check is an automated test or a CI job. Nothing here asks a
  person to look at a picture: golden images, image probes and the style review take the place of
  a visual sign-off, and the style review never gates. Accounts with generation services and an
  error-reporting service, a runner with a GPU and the reference hardware are things only the
  maintainer can provide. The feature is complete without each: generation and review report "not
  run", the reporter sends nothing, and frame-time rows report "not run". They are reported once,
  in the patch-notes follow-ups and on issue #88, and none blocks a merge.

## Success Criteria *(mandatory)*

### Measurable Outcomes

- **SC-001**: On each path that starts on a standard runner, the 1,000-entity scenario draws every
  entity, the number of character draw calls is the same at 500 and at 1,000 entities, and the
  60-second scripted run ends with zero compiles since loading and zero graphics errors.
- **SC-002**: With a cap of 24, exactly 24 characters are in the near tier; with a cap of 0, none.
  A character swinging inside the hysteresis margin changes tier at most once in 300 frames. One
  scene and seed give every entity the same tier, LOD and clip on both paths.
- **SC-003**: With events arriving at ten times each budget for 600 frames, live particles, live
  decals and playing voices never exceed their budgets.
- **SC-004**: Every run of the frame-time job ends with, for each path, either p50, p95 and p99 with
  every tag of FR-069, or "not run" with a reason. On the fixture frame times, the percentiles
  equal the known values.
- **SC-005**: The gate report states gate 9's frame-time criterion as met only when both paths have
  a row from 8a's Worker playing a recorded feed of 1,000 bots.
- **SC-006**: The golden image of every preset on every path matches within the stated tolerance on
  software rendering, and every image probe of US5 passes.
- **SC-007**: From a clean checkout with the network disabled, two asset builds give byte-identical
  manifests. Every asset in the manifest has a design page, a generator or provenance record and a
  license, and is inside every budget of its class.
- **SC-008**: With no credentials configured, the generation command and the style review report
  "not run" for every asset, and the whole test suite passes.
- **SC-009**: A fixture raw output for a character passes the intake into an asset that meets every
  check the placeholder character meets, and the tests of US2 pass with it in place.
- **SC-010**: The client makes no request to another origin in any test, and the license scan of
  its bundle lists only MIT and Apache-2.0.
- **SC-011**: The browser tests on software rendering finish in under 15 minutes per path on a
  standard CI runner, and the asset build of the placeholder set in under 10 minutes. Each job's
  time bound fails a run that does not.

## Assumptions

- **The maintainer drove specify.** The maintainer asked for this spec in a session on 2026-12-09
  and delegated the stack, and the choice between WebGPU and WebGL2, to the agent. Their words are
  quoted in the Input. Everything after specify is hands-off (Principle XIII).
- **The engine is not an open decision.** The constitution's Open decisions list (1 to 10) was
  checked: section and claim sizes, fight size, tick rate, browser transport, hit detection,
  designed boundaries, Orleans, Nakama, anti-cheat and game-database hosting. The rendering engine
  is not on it. Issue #12 names Babylon.js, and the comparison in `research.md` keeps it, so no
  amendment is needed or made. The comparison was close: three.js came second, and `research.md`
  says what would reopen the choice. The spec's requirements are written so that they do not
  depend on the engine's names for things.
- **Both paths, one feature set.** Issue #12 and gate 9 ask for WebGPU and WebGL2. This spec adds
  the rule that makes two paths affordable for agents to keep working: nothing required may exist
  on one path only (FR-005). A capability only WebGPU has may be used later for an enhancement that
  the path-differences table lists, never for something a requirement here depends on.
- **Defaults are placeholders.** The scenarios use the client configuration's defaults: a near-tier
  cap of 24, inside the 16 to 32 that issue #12 gives for the attention set; a capacity of 2,048;
  a 60-second scripted run; 600-frame and 300-frame test runs; a 5 cm limb tolerance at a
  crossfade; a 1 mm terrain tolerance. None is a tuned value, and none is one of Principle VI's
  listed tuning values. The frame-time job's measurements replace them where they matter.
- **No absolute frame-time target.** Issue #12 leaves "Reference client hardware for frame-time
  tests" open and assigns it to the maintainer, and issue #86 says absolute targets stay unset
  until then. `research.md` proposes a reference laptop, a minimum spec and targets for each, all
  labeled estimates, so that the maintainer can answer with a yes.
- **What "built with AI alone" covers.** It covers the client's code, every asset and every check.
  It does not cover creating accounts or paying for a generation service, which only the maintainer
  can do, or choosing among the style guide's **Decide** lines, which stay the maintainer's.
  Writing a design page's brief is text, which an agent or the maintainer can write.
- **What "looks good" covers.** The look of FR-037 to FR-044 on the placeholder set, pinned by golden
  images and probes, and a recorded style score for generated art. Whether the maintainer likes
  the result arrives as feedback after it merges, as new look settings or design pages.
- **Stylized by default.** The style guide says "anime-inspired", and issue #18 names Flyff,
  MapleStory, Arcane, Final Fantasy, Skies of Arcadia and Xenoblade Chronicles. The defaults of the
  look settings are two shading bands and a thin outline on characters. They are defaults only:
  the **Decide** lines on outline, shading and colour are not edited by this feature.
- **The placeholder set is plain on purpose.** Its shapes are simple and its animation clips are
  made by code. It exists so that every story is complete and testable with no generation service,
  and so that no third-party license comes up, as issue #86 asks. Three factions are assumed, each
  told apart by colour.
- **Generated art is outside gate 9.** US7 is here because the maintainer asked that the client be
  buildable with no hand-made assets. It adds to issue #86's scope and contributes to no gate 9
  criterion.
- **Generation services are hosted services.** Under Principle VII's last rule they are not code
  dependencies. Which services are used is recorded in `research.md` with their terms. The spec
  names none, so that a better one can replace another without a spec change.
- **One shared skeleton per character class.** Baked animation and shared clips need every
  character of a class to use the same bones. A generated character is fitted to that skeleton or
  rejected. Characters with other body plans are a later feature.
- **What is committed.** A generation service's raw output stays in a cache outside version
  control, because it is large. The intake's accepted source is committed, inside a size limit per
  asset, with its provenance record, so the build reads only the checkout. Git LFS stays off, as
  `design/README.md` has it. The tests use small fixture raw outputs.
- **Committing publishes.** This repository is public, so a committed source is a published file.
  That is why FR-063 asks for redistribution rights as well as commercial use: a service whose
  terms allow its output only inside a shipped game, and not as a file on its own, cannot supply a
  committed source. `research.md` marks each service on this point.
- **Characters are generated too.** A session on 2026-12-07 planned sample assets with the player
  character made by hand in a character-creation application. The maintainer now asks for no
  hand-made assets, so a character goes through the same generation and intake as everything else.
  A file a person made is still accepted as an `authored` source, and nothing requires one.
  Character customization (parts, sliders) is a later feature; the shared skeleton and the faction
  colour are what it will build on.
- **The camera and input are 8a's.** Issue #85 gives 8a input capture and camera look on the main
  thread. This feature draws from the view in the render frame. With the synthetic and recorded
  sources, the view follows a scripted route.
- **What a render frame holds.** FR-015 lists what rendering needs, taken from issue #86: "transform,
  class and animation state per entity, crowd summaries, and per-cell firing intensity and fire
  events". Faction, aim pitch, impact events and hit confirmations are added here because the
  impostor tint, the upper-body aim, decals and the hit marker need them. If 8a's ring lacks one,
  that is a versioned change to 8a's contract, as the issue says.
- **The near tier is chosen by distance.** Issue #12 starts the cap at the attention-set size but
  does not say the ring marks the attention set. If it later does, using that mark is a versioned
  addition.
- **Crowd summaries and firing intensity.** Sub-spec 7 defines both. This spec assumes a summary is
  a cell with counts per class and faction, and an intensity is one non-negative number per cell.
- **The overlay and the HUD are page elements.** The crosshair, the hit marker and the overlay are
  drawn by the page over the drawing surface, without the web-surface stack, because the game
  client is not a web surface (Principle XII). Menus, the map, chat and settings are later
  features, and where one is a web-app-like feature it is a web surface.
- **Out of scope.** The first-person weapon model, name plates, the minimap, vegetation, water,
  weather, a day and night cycle, a settings menu, saved player settings and any client hardening.
  The sun's direction and the preset are configuration.
- **Software rendering starts both paths on standard runners.** The correctness tests assume a
  browser can start WebGPU and WebGL2 on a runner with no GPU. `research.md` records a setup that
  does this for one browser engine today. Where a browser cannot start a path, that path's tests
  report "not run", never a pass (FR-074), and the gap is a patch-notes follow-up. Golden images
  are drawn in one pinned browser only.
- **The harness gains a run kind.** Frame-time rows are stored as their own kind of run, so that
  014's rule files and baselines work unchanged in shape. A baseline's profile is the row's tag
  set.
- **Phones.** The client boots on any browser where a path starts. This feature sets no layout or
  frame-time requirement for phone-sized screens.
- **Follow-ups for the patch notes.** Reported once, with exact steps, and blocking nothing: the
  generation and review accounts, the error-reporting address, a runner with a GPU, the reference
  hardware, and the style guide's **Decide** lines.
