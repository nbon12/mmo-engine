# Research: Browser Client Rendering

Stack research for `017-browser-client-rendering`. It was written with the spec on 2026-12-09,
because the maintainer asked for the stack to be chosen then (spec, Input). `/speckit-plan` extends
this file with the plan's own unknowns and does not need to repeat a choice below unless a pin has
moved. Each item records the decision, why, what else was considered, and the risks. External
design sources are listed at the end (Principle VII).

**Evidence labels.** Four research threads read primary pages on 2026-12-09: engines; the two
graphics paths, browser testing and tools; 3D generation; and sound, texture and interface
generation. None edited the repository. **No prototype was run, so nothing here is measured by
this project.** The engine thread stopped at a usage limit after its findings were written and
before its source list was. Its sources at the end were rebuilt from the pages it had read, and
its own lean, toward three.js, is recorded in R1.

- **[source]**: read in a package's published files at the pinned version.
- **[registry]**: npm registry metadata.
- **[documentation]**: an engine's, a browser's or a standard's own documentation, release notes
  or issue tracker.
- **[vendor]**: a generation service's own page. These were read through a tool that summarises
  pages, so a price, limit or term must be read again on the cited page before money is spent.
- **[report]**: someone else's measurement, benchmark, survey or field report. The hardware and
  the method are theirs.
- **[estimate]**: reasoned, not measured.

**Open decisions.** None is settled here. The rendering engine is not on the constitution's list
(spec, Assumptions). Open decision 9 (browser anti-cheat) is untouched. Issue #12's proposed change
on skeletal animation stays reversible through the near-tier cap. The reference hardware and the
frame-time targets stay the maintainer's: R5 only proposes.

## The stack at a glance

| Layer | Choice | Pin | License | Item |
| --- | --- | --- | --- | --- |
| Engine | Babylon.js: `@babylonjs/core`, `loaders`, `ktx2decoder`, `addons` | 9.39.0, exact | Apache-2.0 | R1 |
| Graphics path | WebGPU when the browser gives a working device, otherwise WebGL2. One required feature set | n/a | n/a | R3 |
| Crowd animation | The engine's baked vertex animation on thin instances; the nearest characters are blended on the CPU | n/a | n/a | R2, R8 |
| Language | TypeScript, strict | 7.0.2 | Apache-2.0 | R6 |
| Build | Vite | 8.4.2 | MIT | R6 |
| Unit tests | Vitest, in Node | 5.1.2 | MIT | R6 |
| Browser tests and the frame-time job | Playwright | 1.65.2 | Apache-2.0 | R4, R5 |
| Drawing without a GPU in CI | Chromium on Mesa's software drivers, in one pinned container image | image digest | n/a | R4 |
| Crosshair, hit marker, overlay | Page elements. No interface framework | n/a | n/a | R11 |
| Sound | The browser's Web Audio API, used directly | n/a | n/a | R11 |
| Error reporting | `@sentry/browser` | 11.25.0 | MIT | R11 |
| Asset formats | GLB, meshopt geometry, KTX2 textures without Zstandard | see R12 | MIT, Apache-2.0 | R12 |
| Asset build | glTF-Transform, meshoptimizer, KTX-Software, glTF-Validator | see R12 | MIT, Apache-2.0 | R12 |
| Placeholder art and sound | Generators in this repository | n/a | n/a | R13 |
| 3D generation | Meshy by default, behind a provider interface | model version in config | hosted service | R14, R15 |
| Sound generation | Stable Audio 3 Small SFX | model version in config | hosted, or open weights | R16 |
| Style review | A vision model. Score only, never a gate | model in config | hosted service | R18 |

Every npm version is the latest on 2026-12-09 [registry]. Pins are exact, never ranges.

## R1. Engine: Babylon.js

**Decision**: The client renders with **Babylon.js 9.39.0** (published 2026-12-08, Apache-2.0),
pinned exactly [registry]. Its 9.0 shipped on 2026-03-26 [B1]. It is the engine issue #12 names.
A fresh comparison with three.js and the PlayCanvas engine keeps it. The comparison was close, and
three.js is the runner-up.

| | Babylon.js 9.39.0 | three.js r187 (npm 0.187.0) | PlayCanvas engine 2.24.4 |
| --- | --- | --- | --- |
| License | Apache-2.0 | MIT | MIT |
| Written in | TypeScript | JavaScript. Types come from the separate `@types/three`, with gaps in its shader language [T7] | JavaScript with JSDoc |
| WebGPU, in its own words | "complete and, besides a few exceptions, all features are available both in WebGPU and WebGL" [B2] | "still in an experimental state", "you will encounter missing features or a better performance with `WebGLRenderer`" [T1] | WebGL2 is the default; WebGPU on request [P3] |
| Both paths from one code base | Yes, one API | Yes, but only on the experimental renderer; the mature `WebGLRenderer` is WebGL2 only | Yes |
| Baked animation on instances, a clip per instance | In core, on both paths [source] | Not in core. A third-party library has it in a 1.0 beta tied to r187, from one maintainer [T8] | Example scripts outside the core, its types and its tests [P2] |
| World-scale coordinates | Built in since 9.0 [B7] | The application's job; the built-in option "doesn't work with instances or skinned" meshes [T4] | None found |
| Cascaded shadows, ambient occlusion, anti-aliasing | Built in | Add-ons | Built in |
| Custom shaders | WGSL and GLSL, or a node material [B4] | One source for both paths (TSL) [T1] | Paired GLSL and WGSL [P3] |
| API stability | "Backward compatibility is one of our pillars"; one breaking entry so far in 9.x [B2][B3] | No semantic versioning; a migration list with every release [T2] | An API-breaking v3 is being built [P1] |
| Runs in Node without a GPU | Yes, `NullEngine` [B8] | No null renderer | Yes |
| Size, gzip | About 675 kB for a PBR glTF scene [B9] | About 180 to 220 kB for its WebGPU build [T6] | About 800 kB, full [P5] |
| npm downloads, week to 2026-12-08 [G1] | 472k | 41.8M | 209k |
| Shipped browser shooters | Shell Shockers, by third-party accounts [B13] | Krunker.io, by community sources only [G2] | Venge.io and others, by its own list [P6] |

**Rationale**:

- **Both paths are first-class.** Gate 9 measures the same fight on WebGPU and on WebGL2, and FR-005
  allows no required behavior on one path only. Babylon.js calls its WebGPU engine complete and its
  WebGL2 engine is its oldest. three.js reaches both paths only through a renderer its own manual
  calls experimental, with an issue on its cost per draw open since 2025-02 [T3], and one user
  measured its WebGL2 fallback at 31% more CPU than the mature renderer for the same scene
  [report, T3].
- **The riskiest piece is already in the core, on both paths.** Baked vertex animation with a clip
  per instance exists in the GLSL and the WGSL shader sets at the pin (R2). With the tier design of
  issue #12, the crowd needs no custom vertex shader at all (R8). In three.js the same piece is a
  beta from one maintainer or code this project would own.
- **Agents write this code, and types catch their mistakes before a browser has to.** Babylon.js is
  written in TypeScript, so every call is checked by the compiler. Its API rarely breaks, so what a
  model learned about it is still true. three.js is far more widely used, and models know it
  better, but what they know best is its older renderer; its own agent guide has to steer models
  away from outdated patterns [T5].
- **World-scale coordinates are built in.** 015's frame runs to 8,192 m, where 32-bit floats step by
  about a millimetre. FR-013 needs camera-relative drawing, and 9.0 has it [B7] (R7).
- **Unit tests can run in Node.** `NullEngine` runs scenes, skeletons and animation with no GPU
  [B8], which keeps most tests out of the browser and fast.
- **Issue #12 already chose it**, and nothing found reverses that.

**The comparison was close.** The engine research thread leaned narrowly to three.js, for three
reasons: agents know it far better; its one shader source serves both paths; and its WebGPU work
moves fastest, with a smaller bundle. This record weighs the same facts differently for this
project, where both paths gate, agents maintain the code with no person in the loop, and the crowd
path is the named risk.

**What would reopen the choice**: three.js declaring its WebGPU renderer stable and closing the
per-draw cost issue; the first slice finding that baked animation or large-world drawing fails on
either path at the pin; or Babylon Lite gaining a WebGL2 path (below).

**Alternatives considered**:

- **three.js r187**: above. Second choice.
- **PlayCanvas engine 2.24.4**: a good renderer at the wrong moment. Version 3 will break the API
  [P1]; its baked-animation scripts are outside the core; rendering from a worker is not supported
  end to end [P4].
- **Babylon Lite** (`@babylonjs/lite`, announced 2026-06-17): the same team's WebGPU-only engine,
  with a blend of two clips per instance and GPU culling of instances. It is six months old, says
  its API "will keep evolving", and has no WebGL2 path [B9]. Worth a look in a year.
- **An own renderer on the raw interfaces**, as the conference slides that started this do (R22):
  a render-hardware layer, a shader toolchain and a renderer to write and keep, with nothing to
  gain at this scale.
- **A native engine exported to the web**: outside the constitution's TypeScript client. In the one
  report found, Unity 6's WebGPU frames took about twice as long as its WebGL frames [report, W18].

**Risks**:

- **Custom shaders exist twice**, in GLSL and in WGSL, or as node materials. The list is short
  (R9), and the golden images of both paths catch one drifting from the other.
- **Thin instances are drawn all or none** [B6]. The client culls on the CPU as it fills the
  instance buffers each frame, which it does anyway (R8).
- **Releases are weekly.** The pin is exact. A bump is one pull request that reruns the golden
  images and the re-check of R2.
- **Models know it less well.** The engine publishes its documentation as Markdown with an
  `llms.txt` index [B10]; agents working on the client load it.
- **The full engine carries CPU overhead.** In its team's own comparison, the new Babylon Lite
  spends three to four times less CPU time per frame than Babylon.js on the same scenes [B9]. The
  design keeps the number of meshes small (R8), and the frame-time job watches the cost.
- **No engine has shipped a browser shooter near this scale.** Every shipped example found is a
  small arena [B13][P6]. The frame-time job is how this project finds out.

## R2. Baked vertex animation: the re-check issue #86 asks for

**Decision**: The crowd tier uses the engine's baked vertex animation on thin instances, with one
settings vector per instance. What it cannot do (blend, interpolate) is the near tier's job.

**What 9.39.0 does** [source, the files of `@babylonjs/core@9.39.0`]:

- Both shader sets have it: `Shaders/ShadersInclude/bakedVertexAnimation.js` (GLSL, the WebGL2
  path) and `ShadersWGSL/ShadersInclude/bakedVertexAnimation.js` (WGSL, the WebGPU path).
- Each instance carries one vector, `bakedVertexAnimationSettingsInstanced`: start frame, end
  frame, offset and speed. The manager has one `time` for the mesh.
- The frame is `floor`ed in both shader sets, and there is one settings vector per instance. So it
  still **cannot interpolate between two frames and cannot blend two clips**. Issue #12's
  statement, from a 2023 forum post, holds at this pin.
- The baker's texture is `(bones + 1) × 4` texels wide with one row per frame, RGBA, as floats or
  half-floats (`VertexAnimationBaker.bakeVertexDataSync(ranges, halfFloat)`).
- An instance whose start and end frame are equal and whose speed is 0 stays on that one row: the
  shader's frame number reduces to the start frame. R8 uses this.

**Rationale**: It is in the core, it is the same on both paths, and it costs the CPU nothing per
character. A team member reported 60 frames a second with 20,000 low-poly instances on a high-end
desktop card in 2022 [report, B5].

**Consequences**:

- Crowd animation steps at the rate it was baked at. The starting value is 30 frames a second
  (R20).
- Memory is small: a 32-bone class with 600 baked frames is `33 × 4 × 600` texels, about 0.6 MB as
  half-floats [estimate].

**Alternatives considered**: a custom skinning shader with two clips per instance (what Babylon
Lite and the three.js library do): better motion in the crowd, at the cost of owning a vertex
shader in two languages. Not needed while the near tier covers the characters a player looks at.

**Risks**: The re-check is tied to the pin. Each engine bump reruns it as a test: the build's baked
rows are compared with the engine's own baker on the placeholder character (R12).

## R3. Two paths: WebGPU preferred, WebGL2 by detection, one required feature set

**Decision**: The client draws on WebGPU when the browser gives it a working device and on WebGL2
otherwise. Everything the spec requires works on both (FR-005). A capability only WebGPU has may
come later as an enhancement listed in the path-differences table.

**Where WebGPU is on by default** [documentation, W1][W8][W9]:

| Browser and platform | Since | Gaps on 2026-12-09 |
| --- | --- | --- |
| Chrome and Edge on Windows, macOS, ChromeOS | 113 (2023-05) | Windows on ARM64 is behind a flag |
| Chrome on Android | 121 (2024-01) | Some GPU families not yet |
| Chrome on Linux | 144 (2026-01), Intel; 147, NVIDIA on Wayland | AMD, older Intel and NVIDIA on X11: flag only |
| Safari on macOS, iOS, iPadOS | 26.0 (2025-09) | Only on OS 26 or later |
| Firefox on Windows | 141 (2025-07) | |
| Firefox on macOS | 145 to 147 | Apple silicon only |
| Firefox on Linux and Android | Not shipped | |

**How many browsers have each** [report]:

| Source | WebGPU | WebGL2 |
| --- | --- | --- |
| caniuse, global usage [W2] | 86.74% full | 97.26% |
| web3dsurvey, all reports [W11] | 83.24% | 97.79% |
| web3dsurvey: Windows, macOS, Linux | 88.2%, 90.4%, 18.6% | 99.0%, 97.3%, 83.5% |
| web3dsurvey: Firefox | 61.1% | 96% or more |

web3dsurvey samples visitors to 3D developer sites and states no sample size, so it is indicative.

**Rationale**:

- **WebGPU only** would turn away between a tenth and a sixth of browsers today, most of Linux and
  about four in ten Firefox users, with no dated commitment for Firefox on Linux [W10].
- **WebGL2 only** reaches nearly everyone, but compute shaders, storage buffers and indirect draws
  exist only in WebGPU [W12], and new browser work is happening there [W3].
- **WebGPU gives no speed for free.** No controlled benchmark was found in which it beats WebGL2
  on a scene of many instances. A three.js test of 100,000 instances measured 20.26 frames a second
  on WebGL and 20.15 on WebGPU [report, W15], and Chrome's own guide says that for many copies of
  one mesh "WebGPU isn't faster" [W12]. This client is built on instancing (R8), so it loses
  little by needing nothing that only WebGPU has.
- **One feature set, not a reduced fallback.** The paths research thread recommended "WebGPU first,
  with a deliberately reduced WebGL2 fallback". This record does not take the second half. Gate 9
  measures the same 1,000-bot fight on both paths, and two feature sets would double what agents
  must keep working. The thread's main risk, carrying two backends, is real, and FR-005 is the
  guard: a difference between the paths must be written down, and none may touch a requirement.
- **Staying off the newest WebGPU features stays clear of this month's bugs.** Safari 27.2 fixed "a
  severe frame rate drop" with render bundles and indirect draws, and the 27.3 beta fixes a GPU
  hang on repeated indirect draws and a stall in asynchronous pipeline creation [W9].

**Detection**: `navigator.gpu` exists, `requestAdapter()` returns an adapter, and `requestDevice()`
succeeds; anything else is WebGL2, and the boot record keeps which step failed (FR-003). Chrome
returns no adapter when the GPU is blocklisted, hardware acceleration is off or the GPU process has
crashed repeatedly [W20].

**When WebGL2 can go** is not decided here. It needs the share of real players on each path. The
reporter tags errors with the path (FR-081); a count of sessions per path needs client telemetry,
which is a later feature.

**Risks**:

- Two paths mean two shader languages for custom shaders and a test matrix twice the size.
- On WebGL2, shaders compile in parallel only where `KHR_parallel_shader_compile` exists: 76.5% of
  reports overall and 1.3% of Firefox reports [W11]. Loading takes longer there. FR-006 holds
  either way, because the compiling is in the loading state.
- WebGPU correctness fixes were still landing in Safari and Firefox in December 2026 [W9][W10].

The same thread recorded which browsers have pointer lock, raw mouse input, fullscreen keyboard
lock, `SharedArrayBuffer` and WebTransport. That belongs to sub-spec 8a and is in its sources
[W7][W37].

## R4. Browser tests with no GPU

**Decision**: The browser tests run in Chromium inside **one pinned container image** that holds
the browser build, Mesa's software drivers and the fonts. WebGPU runs on Mesa's software Vulkan
driver (lavapipe) and WebGL2 on a software GL backend. Golden images are drawn there and nowhere
else. Firefox and WebKit run the tests that compare no image, on whichever paths they start.

**Rationale**:

- **A working recipe exists.** three.js runs its WebGPU examples on GitHub runners with no GPU:
  `mesa-vulkan-drivers` and `xvfb`, Chrome with a window under `xvfb-run`, `VK_DRIVER_FILES`
  pointing at lavapipe, and the flags `--enable-unsafe-webgpu --enable-features=Vulkan
  --disable-vulkan-surface --ignore-gpu-blocklist --disable-gpu-driver-bug-workarounds
  --disable-gpu-watchdog --no-sandbox` (file changed 2026-12-08) [W23].
- **Everything that draws must be pinned together.** When GitHub's `ubuntu-latest` moved from 24.04
  to 26.04, the new lavapipe and fonts shifted 11 of three.js's screenshots by 0.1% to 0.8%; that
  project tolerates 0.1% of pixels differing [report, W27]. A container image pinned by digest
  fixes the browser, Mesa and the fonts in one place, and moving it regenerates the golden images
  in the same change (spec, Edge Cases).
- Playwright 1.65 bundles Chromium 158, Firefox 159 and WebKit 27.2, and its WebKit has WebGPU on
  macOS [W26][W21]. `tools/agreement` pins Playwright 1.63.0 today; the plan decides whether the
  two move together.

**Not verified, for the first slice to settle**: whether a WebGPU canvas can be captured with no
display at all; whether Playwright's default headless shell starts WebGPU, or the full browser
(`channel: 'chromium'`) is needed [W26]; the exact flags for software WebGL2; and whether
Chromium's own `--use-webgpu-adapter=swiftshader` [W24] is steadier than lavapipe. A path that
cannot be started is reported "not run", never passed (FR-074).

**Alternatives considered**:

- **Dawn for Node** (the `webgpu` npm package, 0.6.2) [W29]: WebGPU with no browser. It would not
  test the page the player loads.
- **Golden images in three browsers**: three sets of images that each move with their own browser
  and driver. One pinned browser is enough to pin the look; the others prove the client boots.

**Risks**:

- **Software WebGPU is not fully steady.** three.js reports that its WebGPU runs "still fail from
  time to time" with a lost device, while WebGL runs are "more consistent" [report, W22]. The
  constitution allows no retries. The first slice boots the client some hundreds of times on each
  path in the image and records the failure rate. If WebGPU's is above zero with the watchdog off
  and one worker, its correctness tests move to the runner with a GPU, and standard runners report
  that path "not run".
- A test that silently lands on WebGL2 proves nothing about WebGPU. Every browser test forces its
  path and asserts the boot record (FR-004).

## R5. The frame-time job's runner and the reference hardware: proposals

**Decision**: None. Both are the maintainer's (issue #88, issue #12's open questions). Until they
exist, every frame-time row reads "not run". What follows is proposed so that the answer can be a
yes. All of it is [estimate].

- **Runner.** GitHub's GPU runners (a Tesla T4, about $0.05 to $0.10 a minute) are only for
  organizations on the Team or Enterprise Cloud plans [W28]. The cheapest real GPU is a self-hosted
  runner on a machine the maintainer already owns. This repository is public, so such a runner must
  never run code from a pull request: the frame-time workflow runs only on `main`, on a schedule
  and when started by hand.
- **Reference laptop**: a laptop with integrated graphics from 2022 or later, for example an
  Apple M2 MacBook Air or a Windows laptop with a Radeon 680M-class or Intel Arc integrated GPU.
  Proposed target: p95 frame time of 16.7 ms at `medium`, 1920 × 1080.
- **Minimum spec**: integrated graphics from about 2019 (Intel UHD 620 class). Proposed target: p95
  of 33.3 ms at `low` with adaptive resolution.
- **First baseline class**: whatever machine hosts the runner. A baseline is only ever compared
  with rows from the same runner class (FR-070).

**Notes for the job**:

- A browser normally draws at the display's rate, so every frame under 16.7 ms looks like 16.7 ms.
  FR-069 records the refresh cap and asks for it to be off where the browser allows. Chromium has
  switches for this; the exact ones are confirmed in the plan. Safari has none, and its 120 Hz
  behavior is a setting [W31].
- Frame time comes from the page's own clock, which is fine-grained under cross-origin isolation.
  Chrome rounds WebGPU's GPU timers to 100 µs [W13], so per-pass GPU times are coarse.

## R6. Language, build and test tools

**Decision**:

| Tool | Pin | License | Note |
| --- | --- | --- | --- |
| TypeScript, strict | 7.0.2 | Apache-2.0 | The native compiler: full builds 8 to 12 times faster [W33] |
| Vite | 8.4.2 | MIT | Dev server and production bundle. Serves the cross-origin isolation headers in development |
| Vitest | 5.1.2 | MIT | Unit tests in Node, with the engine's `NullEngine`. Needs Node 22.12 or later |
| Playwright | 1.65.2 | Apache-2.0 | Browser tests and the frame-time job (constitution: game-client tests are unit tests plus Playwright) |
| Node | 22 | n/a | What `.github/workflows/simcore.yml` already uses |

Versions and licenses [registry]. The constitution leaves the client's unit-test runner to its
first plan; this proposes Vitest, and the plan confirms it. The lint tool is the plan's choice:
typed linting with ESLint still needs TypeScript 6 beside 7, while Biome 2.6 and Oxlint run on 7
[W36].

**Rationale**:

- Vitest is the runner made for Vite projects. Its parametrized tests are the client's form of a
  Theory, and its coverage report feeds the 95% rule.
- Most client logic (tiers, budgets, configuration, the reader interface, decoders, statistics) is
  plain TypeScript that never touches a GPU, so it is tested in Node in milliseconds. Only what
  must be seen runs in a browser.
- Fast, typed builds matter more when agents iterate without a person.

**Alternatives considered**: Vitest's browser mode (stable since 4.0, with screenshot matching
[W35]): a second browser driver beside the one the constitution names. Jest: slower, and not
Vite-native.

**Risks**: TypeScript 7 is five months old and has no programmatic API until 7.1 [W33]. If the
engine's declarations or a tool need the old compiler, 6.0.3 is the fallback, and the choice is
recorded in the plan.

## R7. The scene's frame and world-scale coordinates

**Decision**: The scene is right-handed (`scene.useRightHandedSystem`), which is 015's frame and
glTF's, so no axis is swapped anywhere. Drawing is camera-relative through the engine's large-world
rendering.

**Rationale**:

- 015 fixes yaw 0 as facing +Z with +X to the left, in a right-handed, Y-up frame in metres
  ([../015-shared-simulation-core/research.md](../015-shared-simulation-core/research.md), R2).
  FR-011 tests known poses on both paths, because the engine's default is left-handed.
- At 8,192 m, a 32-bit float steps by `2^13 × 2^-23`, about 1 mm, and a chain of matrix products
  loses more. Next to the camera that shows as shaking. Subtracting the camera's position in
  64-bit arithmetic before anything reaches the GPU removes it, and 9.0 builds that in as
  `useLargeWorldRendering` [B7].

**Risks**: Whether large-world rendering covers thin instances with baked animation at the pin is
**not verified**. FR-013's test settles it in the first slice. The fallback is small: the client
already writes every instance matrix each frame, so it can write them relative to the camera
itself.

## R8. Character tiers: a candidate design for the plan

Nothing here was prototyped. It shows that the spec's tiers fit the engine without a custom vertex
shader, and it is the plan's to confirm or replace.

- **Crowd tier.** One mesh per class and LOD, drawn as thin instances with the baked-animation
  texture of R2. Per instance: a world matrix, the settings vector (clip range, phase, speed) and a
  colour for the faction. One draw call per class and LOD, however many characters.
- **Near tier.** The class's most detailed mesh, also drawn as thin instances, with a **small
  animation texture that the client rewrites every frame**: one row per near-tier character. The
  client blends that character's clips on the CPU and writes the resulting bone matrices into its
  row; the instance's settings pin it to that row (R2). Blending 24 skeletons of about 24 bones is
  a few hundred matrix products a frame.
- **Crossfade.** Because the near tier's pose is computed by the client, the change between tiers
  can blend poses: the near tier starts from the baked pose at the crowd tier's phase and moves to
  the blended pose over the crossfade time. FR-020 allows this or a blend of two drawn images.
- **Impostor tier and crowd summaries.** One instanced quad per class, with an atlas of the class's
  views. The shader picks the view from the angle between the instance's heading and the camera,
  and tints by faction.
- **Culling.** The client tests each entity against the view before it writes instance buffers.
  For 2,048 entities that is negligible, and it makes up for thin instances being all or none.
- **Draw calls.** About four per class (near, two crowd LODs, impostor), repeated for each shadow
  cascade and the depth pass: some tens for all characters, whatever their number (FR-025).

**The "lower animation rate" step.** Issue #12 orders distance as: a lower animation rate, then LOD
meshes, then impostors, and FR-022 keeps that order. With baked animation the vertex shader does
the same work at any rate, so the step saves nothing in the crowd tier. Its real saving is in the
near tier's CPU blending. The thresholds are settings, and the guard accepts the rate threshold
equal to the first LOD threshold, so the frame-time job can show whether the step earns its place.

**Risks**: A texture rewritten every frame, read through the baked-animation path on both shader
sets, is the piece to prove first. If it fails, the near tier falls back to ordinary skinned
meshes, one draw call per character, which the near-tier cap still bounds (FR-025).

## R9. The look

**Decision**: The look of FR-037 uses engine features that exist on both paths, plus three small
custom shaders.

| Part of the look | How |
| --- | --- |
| Sunlight and shadows | A directional light with the engine's cascaded shadow maps. Cascades are snapped to shadow texels so edges do not crawl (FR-037) |
| Sky light | A hemispheric light with sky and ground colours |
| Ambient occlusion | The engine's screen-space ambient occlusion pass |
| Fog | Scene fog toward the sky's horizon colour |
| Sky | The engine's physically based atmosphere add-on (9.0, both paths) [B11]. No image |
| Anti-aliasing | Multisampling at `high`, a fast post-process filter at `medium` |
| Tone mapping | The engine's ACES or Khronos Neutral curve [B12] |
| Shading bands | **Custom**: a material plug-in that quantises the diffuse term into the configured number of bands |
| Outlines | **Custom**: a post-process on depth and normals, so it works for instances and baked animation alike |
| Impostors | **Custom**: the instanced quad of R8 |

Each custom shader is written in GLSL and in WGSL, or as a node material where one can express it.

**A frame at `high`** is about six passes: shadow cascades; a depth and normal pass; the opaque
scene (terrain, static meshes, characters); the sky; particles and decals; and the post-process
chain (ambient occlusion, outline, tone mapping, anti-aliasing). The page draws the crosshair and
overlay on top. Lower presets drop passes.

**Proposed preset table** [estimate; the committed table of FR-040 replaces it]:

| | `low` | `medium` | `high` | `test` |
| --- | --- | --- | --- | --- |
| Shadows | 1 cascade, 1,024 | 2 cascades, 2,048 | 4 cascades, 2,048 | 1 cascade, 512 |
| Ambient occlusion | off | off | on | off |
| Anti-aliasing | off | post-process | multisampling ×4 | off |
| Bands and outline | bands only | both | both | both |
| Resolution | adaptive, 50% to 100% | adaptive, 70% to 100% | 100% | fixed, small |

**Rationale**: Every row of the first table is a stock feature on both paths except the three
marked, so the look costs little custom code. A stylized look also forgives plain placeholder
shapes and uneven generated textures better than a realistic one.

**Alternatives considered**: temporal anti-aliasing (in the engine; it needs motion vectors, which
baked animation makes awkward); physically based materials everywhere (heavier, and at odds with
the style guide); the engine's per-mesh outline renderer (not for instances).

**Risks**: Outline and band defaults are the maintainer's taste to change. They are look settings
(FR-039), and the style guide's **Decide** lines stay open.

## R10. No compiles after loading

**Decision**: Loading draws every combination the preset can produce, once, into the real render
targets, and waits for every shader and pipeline to finish before the first visible frame. A
counter on the engine's shader and pipeline creation feeds the statistics interface (FR-006,
FR-080).

**Rationale**:

- A cold compile is long enough to see: issue #12 cites over 200 ms for WebGPU, and one three.js
  report measured a first frame of 167 ms on WebGPU against 32 ms on WebGL [report, W16].
- An engine compiles a material's shader the first time a mesh needs that variant, and a WebGPU
  pipeline also depends on the render target and the blend and depth state. So the only dependable
  warm-up is to draw each class, LOD, tier, effect and pass as the real frame will, off screen.
- WebGPU has `createRenderPipelineAsync()` for compiling without blocking [W19]. WebGL2 compiles in
  parallel only with an extension that Firefox mostly lacks (R3).

**Risks**: A variant nobody listed compiles in mid-fight. The scripted 60-second run of US1 visits
every tier, class, animation state and effect, and fails on any compile.

## R11. Crosshair, overlay, sound and error reporting

**Decision**:

- **Crosshair, hit marker and overlay** are page elements over the drawing surface, with no
  interface framework. The game client is not a web surface (Principle XII), and these three need
  none. The overlay reads the statistics interface a few times a second.
- **Sound** uses the Web Audio API directly, behind a small voice allocator that enforces the voice
  budget (FR-032). The audio context starts on the first input (FR-035).
- **Errors** go to `@sentry/browser` 11.25.0 (MIT), as the constitution asks of every browser app.
  With no address configured it sends nothing (FR-081).

**Rationale**: Text drawn by the page is sharp at any pixel ratio and costs the renderer nothing.
A voice allocator of our own is a few dozen lines that unit tests can drive; an engine audio layer
would hide the count the budget needs.

**Alternatives considered**: the engine's canvas interface library (`@babylonjs/gui`): draw calls
and blurrier text for no gain. The engine's audio engine: not needed for point sources and loops.

**Risks**: Error reports go to another origin once an address is configured. That is allowed:
FR-008 is about code and assets, and the tests run with no address.

## R12. Asset formats and build tools

**Decision**:

| Purpose | Choice | Pin | License | Where it runs |
| --- | --- | --- | --- | --- |
| Model container | glTF 2.0 binary (GLB), read by `@babylonjs/loaders` | 9.39.0 | Apache-2.0 | client |
| Geometry compression | meshopt, written as `EXT_meshopt_compression`; decoder from `meshoptimizer` | 1.3.0 | MIT | client (decoder), build (encoder) |
| Texture compression | KTX2 with Basis Universal, **without** Zstandard: ETC1S for colour, UASTC for normal maps and impostor views; transcoder `@babylonjs/ktx2decoder` | 9.39.0 | Apache-2.0 | client (transcoder), build (encoder) |
| Texture encoder | KTX-Software (`ktx`), a separate process | 4.4.2 | Apache-2.0, with BSD parts | build only |
| Model processing: weld, simplify to LODs, join, palette, prune, resample | glTF-Transform, as a library | 4.5.1 | MIT | build only |
| LOD simplifier | `meshoptimizer` simplifier, through glTF-Transform | 1.3.0 | MIT | build only |
| Format validator | Khronos glTF-Validator (`gltf-validator`) | 2.0.0-dev.3.10 | Apache-2.0 | build only |
| Baked animation | Own code: evaluate every clip on the class skeleton, write the engine's layout (R2) as half-floats | n/a | n/a | build only |
| Impostor views and preview sheets | Drawn by the client's own renderer in the pinned headless browser, committed with their input hash (FR-054) | n/a | n/a | build only |
| Sound | Placeholder: PCM WAV written by generator code. Generated: Opus where every pinned browser decodes it, else WAV. The browser decodes | n/a | n/a | client |

Versions and licenses are npm registry metadata read on 2026-12-09 [registry], except KTX-Software
and the validator's release, which are from their release pages [A24].

**Rationale**:

- **GLB is what every generation service returns** [A3][A12], what the engine loads without a
  conversion, and what 015's frame already matches: right-handed, Y up, metres
  ([../015-shared-simulation-core/research.md](../015-shared-simulation-core/research.md), R2).
- **The engine's decoders load from a CDN unless told otherwise.** In 9.39.0,
  `MeshoptCompression.Configuration.decoder.url` defaults to the Babylon CDN, and
  `KhronosTextureContainer2.URLConfig.jsDecoderModule` defaults to
  `https://cdn.babylonjs.com/babylon.ktx2Decoder.js` [source]. Both must be set to files served from
  the client's own origin, or FR-008 fails. The Draco decoder has the same default and is not used.
- **No Zstandard.** The Zstandard decoder the KTX2 path would load is `zstddec`, licensed "MIT AND
  BSD-3-Clause" [registry]. BSD is outside Principle VII, and a PATCH amendment is the maintainer's
  to make. `URLConfig.wasmZSTDDecoder` is a separate file that the decoder loads "only if necessary"
  [source], so textures written without Zstandard never load it. The license scan of the bundle
  (SC-010) and the same-origin test catch a mistake. UASTC without Zstandard is larger on disk;
  HTTP compression at the host makes up most of it [estimate].
- **`EXT_meshopt_compression`, not the newer `KHR_` form.** 9.39.0's glTF loader has
  `EXT_meshopt_compression` and no `KHR_meshopt_compression` [source: the package's extension
  files]. glTF-Transform writes the `EXT_` form. gltfpack has written the `KHR_` form since its
  1.0 [A24], so it is not the encoder here.
- **Compressed textures stay compressed on the GPU.** A KTX2 texture transcodes to whichever of
  BC7, ASTC or ETC2 the device has, and to RGBA when it has none, which is the spec's "no
  compressed-texture format in common" edge case. WebP or AVIF textures download smaller but
  decode to full RGBA in GPU memory, four to eight times more [documentation].
- **Baked animation is written by the build, not at load.** The engine's `VertexAnimationBaker` can
  bake in the browser, but that costs load time on every boot. The layout is simple and stable
  (R2), so the build writes it and a test compares the build's rows with the engine's own baker on
  the placeholder character.
- **Impostors: no off-the-shelf tool.** There is no standard command-line impostor baker, and the
  one three.js library for octahedral impostors is, by its author's account, not production-ready
  [A25]. Drawing the views with the client's own renderer makes an impostor match the look by
  construction. Software rendering does not promise the same bytes on every machine, which is why
  FR-054 commits these images with the hash of their inputs.

**Alternatives considered**:

- **Draco** (Apache-2.0): a larger decoder, and it compresses no animation data.
- **gltfpack** (MIT): one fast binary, but it writes the extension form the pinned loader lacks.
- **Blender, headless** (GPL): allowed as an unmodified separate process in development and CI
  (Principle VII), and Blender 5.3 ships as `bpy` on PyPI [A27]. It is held in reserve for intake
  steps glTF-Transform cannot do (remeshing, baking a high-poly normal map). Nothing in the
  placeholder set needs it.
- **An own software rasterizer for impostors**: the same bytes everywhere, but a second
  implementation of the look that would drift from the first.
- **Baking animation at load time**: no build step, but seconds of load on every boot.

**Risks**:

- ETC1S bands smooth gradients. The sky is procedural (R9), and flat-coloured stylized textures
  suffer least; the budget check measures file size, not quality, so a probe on the look test scene
  is the guard.
- Opus decoding through `decodeAudioData` is not confirmed for every pinned browser [estimate]. A
  browser test decodes one Opus file per engine; a failure switches generated sounds to WAV.

## R13. The placeholder set: generators in the repository

**Decision**: Every placeholder asset is written by TypeScript generator code in the asset tool
package, from numbers in its design page. No file is drawn, modelled, recorded or downloaded.

| Asset | How the generator makes it |
| --- | --- |
| Infantry character | A low-poly humanoid assembled from primitive shapes on the class skeleton, with skin weights assigned by bone distance |
| Infantry clips | One clip per animation state in the class table: joint rotations from closed-form curves (a gait cycle is a few sines) |
| Ground vehicle, aircraft | Rigid bodies from boxes, wedges and cylinders |
| Terrain surface | A procedural material: noise, blended by height and slope. No image |
| Sky | Procedural (R9). No image |
| Muzzle flash, tracer, impact, decal | Small textures computed by code (radial falloff and noise) |
| Shot, impact and battle sounds | Synthesized: noise bursts and tones through envelopes and filters, written as PCM WAV, then brought to the target loudness |
| Crosshair, hit marker | Page elements (R11) |

**Rationale**:

- It is the only route with **no account, no network and no third-party license**, which is what
  makes US1 to US6 and US8 complete on any machine (FR-055, FR-057) and what issue #86 asks of the
  placeholder assets.
- Generators are pure functions of committed numbers, so the build is byte-identical on every
  machine (FR-054) except for the drawn images.
- A procedural set is the permanent fallback. When a generated asset is rejected, the placeholder
  stays in the manifest (FR-065), so art can arrive one asset at a time.

**Alternatives considered**:

- **CC0 asset packs** (Kenney, KayKit, Quaternius [S16]): better looking on day one, and CC0 has no
  conditions. They are files a person made, so they would be `authored` sources, which the
  maintainer's direction rules out as a requirement. They remain a legitimate `authored` source for
  later.
- **Generated placeholders**: would make the feature depend on an account.

**Risks**: The placeholder set looks plain. The look of US5 (light, shadow, fog, sky, shading
bands) has to carry the picture until generated art lands, and the golden images pin that.

## R14. Generation services: 3D models

**Decision**: The default provider behind the generation interface (FR-060) is **Meshy**, through
its API on a paid plan. **Tripo** is the first alternate, once its output terms have been read.
**Rodin** is an alternate for hard-surface hero assets. The model version is configuration, pinned
per run and written into every provenance record.

| Service | Latest (2026-12-09) | Poly control | Price, textured model | Output terms | Role |
| --- | --- | --- | --- | --- | --- |
| Meshy | 7.5 (2026-12-04) | `target_polycount`, `topology`, `add_low_poly` with baked normals | 30 to 40 credits, $0.60 to $0.80 on Pro | Paid plans: the customer owns the output. Free plan: CC BY 4.0, no API | **Default** |
| Tripo | H3.1; P2 quads (2026-08); H3.5 preview (2026-11) | `face_limit`, `quad`, `smart_low_poly` 500 to 20k triangles | $0.30 (H3.1), $0.40 (H3.5) | **Not verified**: the terms page refused the fetch | Alternate |
| Rodin | Gen-2.5 (2026-05-19) | Quads 4k to 50k | About $0.29 in plan; API needs the $120 a month plan | Not reviewed | Alternate, hard surface |
| Hunyuan3D (open weights) | 2.1 | Decimation only | Self-hosted | License **excludes the EU, the UK and South Korea** | Excluded |
| TRELLIS.2 | 2025-12 | Decimation, remesh | $0.25 to $0.35 hosted | MIT, but some dependencies are restricted | Excluded as a default |

All rows [vendor], from [A1] to [A16].

**Rationale**:

- **Terms first.** FR-063 rejects an output without commercial and redistribution rights, and this
  repository is public. Meshy's paid plans state that the customer owns the output [A9]. Tripo's
  terms could not be read, so it cannot be the default yet, whatever its scores.
- **One account covers the whole character route.** Meshy's API has image-to-3D with an A-pose
  option, low-poly targets, retexturing from a style image, rigging onto a fixed skeleton
  template, a library of 680 animation clips and text-to-motion [A4] to [A8]. An account is the one
  thing only the maintainer can create, so fewer is better.
- **Quality is in the leading group.** In the Top3D blind arena this season: Tripo H3.5 preview
  1103, Tripo v3.1 1083, Meshy 7.5 1076, Hunyuan 3.6 1053, Rodin Gen-2.5 975, TRELLIS.2 889. With
  about 130 votes per model the margins are wide, and most textured categories end in statistical
  ties. Tripo leads geometry and low-poly; Meshy leads the "game assets" category [A17]. The arena
  is run by one person who also sells courses, so it is evidence, not proof.
- **It matches the plan the maintainer already has.** The 2026-12-07 handoff chose Meshy behind a
  provider interface with a spend cap of 300 credits (about $6), three tries per asset and a dry
  run; FR-062 keeps all three.
- **Agents can drive it.** Meshy and Tripo both publish a command-line tool and an MCP server
  [A10][A12].

**How a model is made** (the route FR-060 to FR-064 describe):

1. The design page's brief and the style guide's shared prompt give one **reference image** in the
   project's stored style (R17). The style is set in this picture: 3D generators follow the image
   they are given [A18].
2. Image-to-3D with a low-poly target near the class's LOD0 budget.
3. The command downloads the result at once and caches it by content hash. Download links expire
   after 3 days at Meshy and 7 at Tripo [A3][A12].
4. The intake (FR-064) fixes what it can measure: axis, scale, origin, loose parts, texture size,
   material count. It then builds LODs, compresses, validates and checks every budget. Anything it
   cannot bring inside the rules is rejected with a reason, and the next try starts.

**Alternatives considered**:

- **Tripo as the default**: best geometry and low-poly scores and a lower price [A11][A17]. Blocked
  only by the unread terms. Its P2 quad meshes are not proof of deformation-ready topology [A19].
- **Self-hosted open models**: TRELLIS.2 needs Linux and a 24 GB NVIDIA GPU; on an Apple Silicon
  Mac one port took 75 to 229 minutes to bake a texture and the result was unusable [A16].
  Hunyuan3D 2.1 needs 29 GB of VRAM and its license excludes three territories [A15].
- **Text-to-3D with no reference image**: one step fewer, but the style drifts from asset to asset
  [A18].

**Risks**:

- **Most raw outputs are not usable as they come.** One studio reports discarding 80% to 90% of
  batch image-to-3D outputs (2026-06) [A18]. In a self-selected survey, 49% would use AI 3D in
  production but only 31% without manual fixes [A17]. This is why the intake rejects by measurable
  rules, why tries are capped, and why the placeholder stays until an output passes.
- **Vendors replace models every few months.** Meshy 7 retires on 2026-12-31; Tripo retired v2.5 on
  2026-12-01 [A1][A12]. A style can shift with a model version. The provenance record keeps the
  version, and accepted sources are never regenerated just because a model changed.
- **Raw outputs are heavy.** Meshy 7.5 files are two to three times larger than before [A1]. The
  size limit on accepted sources (FR-064) and the budgets are the guard.

## R15. Generation services: characters, rigs and animation

**Decision**: A character class has **one skeleton**: a plain humanoid of about 24 bones with the
standard names. A generated character is made in an A-pose, rigged by the same service onto a
**fixed skeleton template**, and bound to the class skeleton **by bone name**. The class's clips
come either from the repository's generators or from the same service and template as the rig.
Nothing is retargeted between different skeletons. Factions share one body and differ by colour.

**Rationale**:

- **Retargeting is where automated character pipelines break.** Tools that predict a rig per mesh
  (UniRig, SkinTokens) give every mesh a different skeleton, so they cannot feed a shared one
  [A20]. Engine-side retargeting misbehaves when proportions differ [A21]. Binding by name needs no
  retargeting when the bones match.
- **A fixed template exists.** Meshy's rigging takes a `skeleton_template` (its own 24-bone rig,
  Mixamo, and others), costs 5 credits, and falls back to its own rig when a mesh fails another
  template [A5]. Starting from that 24-bone rig means the fallback is the target.
- **Fewer bones are cheaper everywhere**: a narrower baked-animation texture (R2) and less skinning
  in the near tier. Fingers are not needed in third person; the first-person weapon model is out
  of scope.
- **One body per class** keeps mesh, weights and skeleton identical across factions, so baked
  animation, LODs and impostors are built once [A8].

**Clip coverage**: Meshy's library lists idle, sprint, crouch-walk, jump, run-and-shoot, walk with
a gun, rifle aim turns, standing reload, death and hit reactions, in mixed styles, and no rifle
aim-idle was seen. Text-to-motion (2 to 10 seconds) fills gaps [A6][A7]. A state with no clip plays
idle and is reported (FR-021), so a missing clip never blocks.

**Alternatives considered**:

- **Tripo rigging** (v3.0, $0.25): only 11 preset animations, with no crouch, reload or death, and
  no custom clips [A12].
- **Mixamo**: no official API; its terms forbid redistributing raw files, and whether scripted
  downloads are allowed is unverified [A22]. Not used.
- **Uthana** text-to-motion ($0.10 a second) [A23] and the CC0 Quaternius animation library [S16]:
  alternates for clips.
- **A character-creation application** (the 2026-12-07 plan): a hand step. A file made that way is
  still accepted as an `authored` source.

**Risks**: **This is the weakest link of the whole route**, and the maintainer should expect it.

- No independent account was found of a shipped game whose rigged characters were made entirely
  this way. One studio calls image-to-3D topology "still unusable for animation" and keeps its
  characters human-made [A18].
- Bad skin weights do not show in a still picture, and vision models cannot see them [A26]. The
  intake therefore plays every clip and applies measurable checks (how far triangles stretch, how
  far a vertex moves from its bones), and the style review looks at animated frames.
- The fallback is designed in: a rejected character leaves the procedural one in place, and the
  near-tier cap, baked animation and impostors work the same on either.

## R16. Generation services: sound

**Decision**: This feature needs sound effects only. The default provider is **Stable Audio 3
Small SFX**. ElevenLabs sound effects are an alternate that cannot supply a committed source while
this repository is public.

| Service | Price | Terms that matter here |
| --- | --- | --- |
| Stable Audio 3 Small SFX (open weights; hosted too) | About $0.02 a clip hosted, clips up to 120 s; $0 run locally | You own the outputs. The weights are free under $1M annual revenue. Training data is licensed (AudioSparx) and CC-licensed (Freesound) |
| ElevenLabs sound effects v3 (2026-10-29) | About $0.12 a minute | Paid plans only for commercial use; usable in a game "combined with other material", **never as isolated files** |
| Meta AudioGen | n/a | Weights are CC-BY-NC: not usable |

All rows [vendor], from [S1] to [S6].

**Rationale**: FR-063 and the public repository decide it (spec, "Committing publishes"). A sound
file committed here is an isolated file, which the ElevenLabs terms of 2026-10-09 do not allow
[S2]. Stable Audio's terms give the outputs to the user [S4]. No independent blind benchmark of
sound-effect generators was found; the roundups that favour ElevenLabs are weak evidence [S7].

**Later features, recorded so they are not researched twice** [vendor]:

- **Music**: Stable Audio 3 Large ($0.08 a generation, instrumental, up to 6:20) or Google Lyria
  3.5 ($0.08 a song). ElevenLabs Music excludes non-indie games on self-serve plans. Suno has no
  public API, and Udio has no downloads [S8].
- **Voice**: ElevenLabs v4 ($0.08 per 1,000 characters), or Kokoro and Qwen3-TTS run locally
  (Apache-2.0). OpenAI's text-to-speech models shut down on 2027-01-06 [S9].

**Risks**: Looping is not dependable: ElevenLabs' own pages disagree on whether v3 loops [S1], and
no vendor documents seamless loops. The battle loop is therefore checked by the intake (the join
of end and start is measured), and the synthesized placeholder loop stays as the fallback.

## R17. Generation services: textures, sky, interface art and reference images

**Decision**:

| Need | Choice | Alternate |
| --- | --- | --- |
| Sky | Procedural, in the engine (R9). No service | A generated panorama later; its service's terms are unclear today [S13] |
| Terrain and prop materials | Procedural for the placeholder set. Generated tileable sets from PATINA, about $0.08 per 1,024-pixel set | CC0 libraries (ambientCG, Poly Haven) as `authored` sources with the license recorded [S12] |
| Reference images for 3D generation | One stored style, from the 3D service's own image endpoint | Recraft V4.1, which keeps a reusable style from up to 10 reference images ($0.035 an image; API users own the assets) [S14] |
| Crosshair, hit marker | Page elements, no asset (R11) | n/a |
| Icons, later | Recraft V4.1 vector output with one stored style | Kenney (CC0) [S16] |
| Overlay text | The system font stack. No font asset | A brand font later; most Google Fonts families are SIL OFL, checked per family |

All service rows [vendor].

**Rationale**:

- **Style lives in the 2D input.** One stored style and palette, the same model, size and prompt
  suffix for every asset, is what keeps a set coherent [A18][S14].
- **PATINA's output license is not stated** on the pages read [S11]. Under FR-063 its outputs are
  rejected until the terms are read and recorded, which is why the placeholder terrain is
  procedural.
- **Transparency is unreliable in image models.** One benchmark scored 23 of 26 models zero on real
  alpha [S15]. The intake checks alpha itself and removes a background when it must.

**Risks**: Research-only or non-commercial models look attractive and are unusable: Ubisoft's CHORD
(research-only copyleft) is the example [S10].

## R18. The style review

**Decision**: The style review (FR-066) draws six oblique views of an accepted asset in one grid,
plus frames from its animation for a character, and asks a vision model to score them against a
checklist taken from `design/style-guide.md`. The reviewer sits behind an interface like the
generation service. The score and the reasons are recorded with the asset. It never fails a build.

**Rationale**:

- Six oblique views in one grid plus a rubric checklist was the best default in a 2026 benchmark of
  vision models as 3D judges. The same benchmark is why the score cannot gate: the best judges
  reached only 0.30 (geometry) and 0.41 (texture) correlation with experts. A second protocol
  found that 26% of pairwise verdicts flip with the order of presentation [A26].
- The checks that gate are the deterministic ones: budgets, the validator, the skeleton, the
  stretch measurements.
- The model and its price are read from the provider's documentation when the plan is written, not
  from this file. Agents here already run on Claude, so that is the default reviewer; without
  credentials the review reports "not run" (FR-061).

**Alternatives considered**: a person looking at pictures (ruled out by Principle XIII), and
pairwise comparison between candidates (order-sensitive, as above).

## R19. Rights, terms and disclosure

These are facts for the maintainer, not legal advice.

- **Committing publishes.** The repository is public, so every accepted source is a published file.
  A service whose terms allow its output only inside a game cannot supply one (R16).
- **Generated assets are probably not protected by copyright.** The US Copyright Office's report of
  2025-01-29 says prompts alone do not make a human author, and the Supreme Court declined to hear
  *Thaler v. Perlmutter* on 2026-03-02. A Munich court (2026-02-13) denied protection where the
  creative choices were left to the AI [L1][L2]. Others may copy an individual generated asset.
  The code, the design pages and the selection and arrangement are a separate question.
- **Stores ask for disclosure.** Steam requires disclosing generated content that players see
  [L3]. Article 50 of the EU AI Act has applied since 2026-08-02, and marking falls on the
  providers [L4]. The provenance records (FR-063) hold what a disclosure needs: service, model,
  prompt and date.
- **Revenue thresholds.** Stability's community license is free under $1M of annual revenue [S4].
  ElevenLabs Music is limited to "indie" games on self-serve plans [S8].
- **Excluded on terms**: Hunyuan3D open weights (territories), AudioGen (non-commercial), CHORD
  (research only), raw Mixamo files (no redistribution), and any free plan whose output is CC BY
  or non-commercial.
- **Model churn is a terms risk too.** Six model shutdowns fall between 2026-12-15 and 2027-03-15
  across the audio and image vendors [S9]. Each stored output keeps the terms that applied when it
  was made (spec, Edge Cases).

## R20. Proposed starting values

Every number below is an [estimate] and a default of the client configuration (FR-009) or a budget
(FR-052). None is tuned, and none is one of Principle VI's tuning values. The frame-time job
replaces them where they matter. The triangle budgets are the ones the 2026-12-07 handoff proposed.

| Budget, per class | Infantry | Ground vehicle | Aircraft | Prop |
| --- | --- | --- | --- | --- |
| Triangles: most detailed, then each LOD | 15,000 / 5,000 / 1,500 | 20,000 / 6,000 / 2,000 | 20,000 / 6,000 / 2,000 | 5,000 / 1,500 / 500 |
| Bones | 32 | 0 | 0 | 0 |
| Texture size, pixels | 1,024 | 1,024 | 1,024 | 512 |
| Materials | 1 | 2 | 2 | 1 |
| Baked animation | 30 frames a second, 600 frames in all | n/a | n/a | n/a |
| Impostor views | 8 around, at 2 heights, 64 × 128 each | 8 around, at 2 heights, 128 × 64 each | 8 around, at 3 heights, 128 × 64 each | 8 around, 64 × 64 each |
| Accepted source size | 5 MB | 5 MB | 5 MB | 2 MB |

| Sound budget | Value |
| --- | --- |
| Shot and impact | 0.5 s, 60 kB |
| Battle loop | 4 s, 400 kB |

| Client setting | Default |
| --- | --- |
| Near-tier cap, range | 24 characters, 30 m |
| Hysteresis margin, minimum stay | 3 m, 0.5 s |
| Crossfade, blend time | 0.25 s, 0.15 s |
| Lower animation rate beyond | 40 m (to 15 frames a second) |
| Second crowd LOD beyond | 80 m |
| Impostors beyond | 160 m |
| Capacity | 2,048 entities |
| Impostors per crowd-summary cell | 64 |
| Live particles | 2,000 |
| Live decals | 256 |
| Voices | 32 |
| Events handled per frame | 512 |
| Battle-voice fade time | 1 s |
| Hit-marker time | 0.2 s |
| Golden-image tolerance | 0.1% of pixels |
| Frame-time regression allowed | 10% of the baseline's p95 |
| Generation: tries per asset, cost cap | 3 tries, 300 credits (about $6) |

At these values a full fight is about 24 × 15,000 triangles in the near tier and one to two
million in the crowd tier, which should be within reach of a current integrated GPU [estimate].
The first measured rows will say whether the LOD distances should move in.

## R21. Frame-time rows in the harness

**Decision**: Frame-time rows are stored in 014's store as a run kind of their own, and judged by a
rule file like any other.

- 014's rule files select runs with `applies_to`, whose kinds today are `simulator`, `sweep-cell`,
  `probe`, `bot` and `golden`
  ([rule-file.md](../014-telemetry-test-harness/contracts/rule-file.md)). This feature adds one
  kind for frame-time runs, and 014's spec and contract are updated in the same pull request
  (spec, Constitution Requirements).
- 014's baselines are keyed by rule and profile. A frame-time row's profile is its tag set:
  browser, path, adapter, preset, transform source and runner class. So a baseline from one GPU is
  never compared with a row from another.
- The rule on p95 frame time is in baseline mode: it reports only until a baseline is committed
  (FR-070). A fixed-mode rule appears only when the maintainer sets a target (FR-073).

**Alternatives considered**: a JSON file as a CI artifact (no history, and no rules); the error
reporter's performance product (a hosted service's numbers, outside the harness that gate 9
reads).

## R22. What the conference slides transfer

This spec began with the maintainer's question about two slides: "GPU foundations" (a
render-hardware layer over Vulkan, one shader language compiled for every backend, bindings
grouped by update rate, validation as a test oracle, quality presets, explicit failure) and "The
scene renderer: eleven passes per view". The slides describe a native engine that owns its
renderer. A browser client does not need most of that machinery, but the ideas carry over.

| Idea on the slides | Here |
| --- | --- |
| A thin layer over the graphics hardware | The engine is that layer: one API over WebGPU and WebGL2 (R1) |
| One shader source for every backend | The engine ships its shaders in GLSL and WGSL. Our three custom shaders are written in both (R9) |
| Bindings grouped by how often they change | The engine already separates per-scene, per-material and per-mesh data. Our per-instance data is one buffer written once a frame (R8) |
| Validation as a test oracle | Adopted as FR-082: every graphics error is counted, and a browser test fails on any |
| Quality presets | FR-040, and the table in R9 |
| Explicit failure | FR-001, FR-003, FR-004 and FR-007: refuse to start, never fall back silently, report a lost device once |
| Eleven passes per view | About six at `high` (R9). A browser game that must run on integrated graphics cannot afford eleven |

## R23. What generation costs

All figures are [estimate], built from the vendors' listed prices. None was charged.

- **This feature's tests cost nothing.** They use fixture files and a stand-in service (FR-061).
- **Proving US7 on real services**: inside the default cap of 300 credits, about $6, for a
  character, a vehicle and a few props, plus a few dollars of sound.
- **The art for a first playable**, from the two generation threads' own assumptions:
  - About 150 3D assets at three tries each (six for characters): $350 to $500.
  - Sound effects, materials and icons: $85 to $365, depending on plans.
  - Roughly **$450 to $900 in all**, once, across one or two months of paid plans. Doubling the
    tries roughly doubles it.

## What only the maintainer can do

Each of these ships inert and blocks nothing (Principle XIII). They are listed once here, in the
patch-notes follow-ups, and on issue #88. Reading Tripo's and PATINA's terms (R14, R17) is not on
this list: an agent can do it once those pages can be read.

| Item | What it unlocks | Until then | Proposed answer |
| --- | --- | --- | --- |
| An account and API key for 3D generation | US7 on real art | Generation reports "not run" | Meshy, a paid plan with API access (R14) |
| Sound generation | Generated sound effects | Synthesized placeholders | Stable Audio 3 Small SFX, hosted or run locally (R16) |
| Style-review credentials | A recorded style score | The review reports "not run" | The reviewer the agents already run on (R18) |
| An error-reporting address | Errors from real players | The reporter sends nothing | A Sentry project for the game client (R11) |
| A runner with a GPU | Frame-time numbers, gate 9's criterion | Rows read "not run" | A self-hosted runner limited to `main` (R5) |
| Reference hardware and targets | Absolute frame-time targets | Regression rules only | The proposals in R5 |
| The style guide's **Decide** lines | The final look | Defaults: two bands, a thin outline | Decide after seeing the first generated set |

## Design sources

Pages were read on 2026-12-09 unless a date is given. A date in brackets is the page's own.

### This project

- Issue #12, "Sub-spec 8: Browser client", the design this feature implements; issue #86, this
  sub-spec's scope; issue #85, sub-spec 8a; issue #88, the owner's steps.
- The handoff "AI 3D asset samples" from the maintainer's session of 2026-12-07: the provider
  interface, the spend cap, the tries, the dry run, what is committed, and the starting triangle
  budgets.
- Two photographed conference slides the maintainer supplied on 2026-12-09, "GPU foundations" and
  "The scene renderer: eleven passes per view". The talk was not identified. What was taken from
  them is in R22.
- `design/style-guide.md` and issue #18, for the style references.
- [../015-shared-simulation-core/research.md](../015-shared-simulation-core/research.md), R2, and
  015's collision data format; 014's rule-file contract.

### Read by this project in package files

- `@babylonjs/core@9.39.0`, from `https://cdn.jsdelivr.net/npm/@babylonjs/core@9.39.0/`:
  `Shaders/ShadersInclude/bakedVertexAnimation.js`,
  `ShadersWGSL/ShadersInclude/bakedVertexAnimation.js`,
  `BakedVertexAnimation/vertexAnimationBaker.js`,
  `BakedVertexAnimation/bakedVertexAnimationManager.js`,
  `Meshes/Compression/meshoptCompression.js`, `Meshes/Compression/dracoCompression.js` and
  `Misc/khronosTextureContainer2.js`.
- `@babylonjs/loaders@9.39.0`: the file list under `glTF/2.0/Extensions/`.
- The npm registry, for every version and license in a table above.

### Engines

- [B1] Babylon.js 9.0 announcement [2026-03-26]:
  https://blogs.windows.com/windowsdeveloper/2026/03/26/announcing-babylon-js-9-0/
- [B2] Babylon.js documentation, WebGPU support and status:
  https://doc.babylonjs.com/setup/support/webGPU and
  https://doc.babylonjs.com/setup/support/webGPU/webGPUStatus
- [B3] Babylon.js documentation, breaking changes: https://doc.babylonjs.com/breaking-changes
- [B4] Babylon.js documentation, shaders on WebGPU:
  https://doc.babylonjs.com/setup/support/webGPU/webGPUWGSL
- [B5] Babylon.js documentation, baked texture animations:
  https://doc.babylonjs.com/features/featuresDeepDive/animation/baked_texture_animations ; forum,
  "Baked animation performance" [2022]:
  https://forum.babylonjs.com/t/baked-animation-performance/32023 ; the forum post issue #12 cites
  [2023-08]:
  https://forum.babylonjs.com/t/baked-texture-animations-to-reduce-cpu-usage-with-many-concurrent-animations/43244/3
- [B6] Babylon.js documentation, thin instances:
  https://doc.babylonjs.com/features/featuresDeepDive/mesh/copies/thinInstances
- [B7] Babylon.js documentation, large world rendering:
  https://doc.babylonjs.com/features/featuresDeepDive/scene/large_world
- [B8] Babylon.js documentation, running without a GPU:
  https://doc.babylonjs.com/setup/support/serverSide
- [B9] "Introducing Babylon Lite", Babylon.js forum [2026-06-17]:
  https://forum.babylonjs.com/t/introducing-babylon-lite/63648 ;
  https://github.com/BabylonJS/Babylon-Lite
- [B10] Babylon.js documentation index for agents: https://doc.babylonjs.com/llms.txt
- [B11] Babylon.js documentation, atmosphere add-on: https://doc.babylonjs.com/addons/atmosphere
- [B12] Babylon.js source, tone-mapping modes:
  https://github.com/BabylonJS/Babylon.js/blob/master/packages/dev/core/src/Materials/imageProcessingConfiguration.ts
- [B13] Third-party accounts found by a web search (an engine guide and a forum post). Not checked
  on a primary page.
- [T1] three.js manual, "WebGPURenderer", at r187: https://threejs.org/manual/en/webgpurenderer.html
- [T2] three.js migration guide: https://github.com/mrdoob/three.js/wiki/Migration-Guide
- [T3] three.js issue 30560 [opened 2025-02-19, open, last comment 2026-09-15]:
  https://github.com/mrdoob/three.js/issues/30560
- [T4] three.js `highPrecision` in `src/renderers/common/Renderer.js` at r187, and issue 30955:
  https://github.com/mrdoob/three.js/issues/30955
- [T5] three.js guides for agents: https://threejs.org/docs/llms.txt and
  https://threejs.org/docs/llms-full.txt
- [T6] three.js bundle-size report, posted by its CI on pull requests:
  https://github.com/mrdoob/three.js/pulls
- [T7] three.js type declarations: https://github.com/three-types/three-ts-types
- [T8] InstancedMesh2, branch `webgpu`, npm `@three.ez/instanced-mesh` 1.0.0-beta.1 [2026-11-04]:
  https://github.com/agargaro/instanced-mesh
- [P1] PlayCanvas engine, version 3 tracking issue: https://github.com/playcanvas/engine/issues/10083
- [P2] PlayCanvas engine, the pull request that added `scripts/esm/vat` and its measurements
  [2026-07-27]: https://github.com/playcanvas/engine/pulls?q=is%3Apr+VAT
- [P3] PlayCanvas manual, graphics and shaders:
  https://developer.playcanvas.com/user-manual/graphics/
- [P4] PlayCanvas engine issue 2481, OffscreenCanvas [open since 2020-10-20]:
  https://github.com/playcanvas/engine/issues/2481
- [P5] PlayCanvas manual, bundle size:
  https://developer.playcanvas.com/user-manual/engine/bundle-size/
- [P6] PlayCanvas's list of projects: https://github.com/playcanvas/awesome-playcanvas
- [G1] npm download counts: https://api.npmjs.org/downloads/point/last-week/three (and the same
  address for `@babylonjs/core` and `playcanvas`)
- [G2] Krunker: https://en.wikipedia.org/wiki/Krunker

### The two paths, browser testing and tools

- [W1] WebGPU implementation status [edited 2026-10-02]:
  https://github.com/gpuweb/gpuweb/wiki/Implementation-Status
- [W2] caniuse: https://caniuse.com/webgpu and https://caniuse.com/webgl2
- [W3] Chrome, "What's New in WebGPU": https://developer.chrome.com/docs/web-platform/webgpu/news
- [W7] MDN browser-compat-data [commit of 2026-12-09]: https://github.com/mdn/browser-compat-data
- [W8] Firefox release notes, 141 to 162:
  https://developer.mozilla.org/en-US/docs/Mozilla/Firefox/Releases/162
- [W9] Safari release notes, 26 to the 27.3 beta [2026-12-07]:
  https://developer.apple.com/documentation/safari-release-notes/safari-27_2-release-notes and
  https://developer.apple.com/documentation/safari-release-notes/safari-27_3-release-notes
- [W10] Mozilla Bugzilla, WebGPU on Linux and the performance meta bug:
  https://bugzilla.mozilla.org/show_bug.cgi?id=2006676 and
  https://bugzilla.mozilla.org/show_bug.cgi?id=1713185
- [W11] web3dsurvey: https://web3dsurvey.com/webgpu , https://web3dsurvey.com/webgl2 and
  https://web3dsurvey.com/webgl2/extensions/KHR_parallel_shader_compile
- [W12] Chrome guide, "Rendering scenes with thousands of different objects" [undated]:
  https://developer.chrome.com/docs/modern-web-guidance/guides/performance/large-scene-rendering
- [W13] Chrome 120 on WebGPU timestamp quantisation:
  https://developer.chrome.com/blog/new-in-webgpu-120
- [W15] three.js forum, instancing benchmark [2026-10-22]:
  https://discourse.threejs.org/t/three-js-plant-instancing-benchmark-240-desktop-samples-csv-json-and-a-standalone-harness/95719
- [W16] three.js forum, first-frame and CPU report [2026-05-29]:
  https://discourse.threejs.org/t/webgpurenderer-2x-slower-cpu-and-5-10x-slower-first-frame-than-webglrenderer-on-many-mesh-scenes-r183-same-on-both-backends/91904
- [W18] Unity Discussions, WebGPU and WebGL frame cost [2025-06-11]:
  https://discussions.unity.com/t/unexpected-high-frame-cost-in-unity-6-webgpu-vs-webgl-questions-on-bindgroup/1653892
- [W19] MDN, `createRenderPipelineAsync()`:
  https://developer.mozilla.org/en-US/docs/Web/API/GPUDevice/createRenderPipelineAsync
- [W20] Chrome, WebGPU troubleshooting [2025-10-17]:
  https://developer.chrome.com/docs/web-platform/webgpu/troubleshooting-tips
- [W21] Playwright issues 44434 and 39762:
  https://github.com/microsoft/playwright/issues/44434
- [W22] three.js issue 33559, lost devices in CI [opened 2026-05-11, open]:
  https://github.com/mrdoob/three.js/issues/33559
- [W23] three.js CI [2026-12-08]: https://github.com/mrdoob/three.js/blob/dev/test/e2e/puppeteer.js
  and https://github.com/mrdoob/three.js/blob/dev/.github/workflows/ci.yml
- [W24] Chromium source, GPU switches:
  https://chromium.googlesource.com/chromium/src/+/main/gpu/config/gpu_switches.cc
- [W26] Playwright release notes, 1.65 [2026-11-05]: https://playwright.dev/docs/release-notes
- [W27] three.js pull request 35548, screenshots after a runner image change [2026-11-16]:
  https://github.com/mrdoob/three.js/pull/35548
- [W28] GitHub Docs, larger runners and their prices:
  https://docs.github.com/en/actions/reference/runners/larger-runners
- [W29] npm registry: https://registry.npmjs.org/webgpu
- [W31] WebKit bug 173434, 120 Hz animation frames: https://bugs.webkit.org/show_bug.cgi?id=173434
- [W33] TypeScript 7.0 announcement [2026-07-08]:
  https://devblogs.microsoft.com/typescript/announcing-typescript-7-0/
- [W35] Vitest 5 [2026-09-03] and 4 [2025-10-22]: https://vitest.dev/blog/vitest-5
- [W36] Oxc, type-aware linting [2026-07-22]:
  https://oxc.rs/blog/2026-07-22-type-aware-linting-stable
- [W37] WebKit blog, Safari 26.4 [2026-03-24]:
  https://webkit.org/blog/17862/webkit-features-for-safari-26-4/

### 3D generation and the asset tools

- [A1] Meshy API changelog: https://docs.meshy.ai/api/changelog.md
- [A2] Meshy API pricing: https://docs.meshy.ai/api/pricing.md
- [A3] Meshy API index, with rate limits and retention: https://docs.meshy.ai/llms.txt
- [A4] Meshy, image to 3D: https://docs.meshy.ai/en/api/image-to-3d
- [A5] Meshy, rigging: https://docs.meshy.ai/en/api/rigging-and-animation
- [A6] Meshy, animation and its library: https://docs.meshy.ai/en/api/animation and
  https://docs.meshy.ai/en/api/animation-library
- [A7] Meshy, text to motion: https://docs.meshy.ai/en/api/text-to-motion
- [A8] Meshy, retexture: https://docs.meshy.ai/en/api/retexture
- [A9] Meshy plans and output license: https://www.meshy.ai/pricing and
  https://help.meshy.ai/en/articles/9992001-can-i-use-my-generated-assets-for-commercial-projects
- [A10] Meshy MCP server: https://docs.meshy.ai/en/api/remote-mcp
- [A11] Tripo API pricing: https://developers.tripo3d.ai/en/pricing
- [A12] Tripo API documentation (models and versions, parameters, rigging, retargeting, limits,
  command line and MCP): https://developers.tripo3d.ai/en/docs/introduction
- [A13] Tripo's license, from its blog only; the terms page refused the fetch:
  https://www.tripo3d.ai/blog/ai-3d-commercial-use-license
- [A14] Rodin: https://docs.hyper3d.ai/ and https://hyper3d.ai/pricing?lang=en
- [A15] Hunyuan3D-2.1 and its license [2025-06-13]:
  https://github.com/Tencent-Hunyuan/Hunyuan3D-2.1
- [A16] TRELLIS.2: https://github.com/microsoft/TRELLIS.2 ; on an Apple M1 Max [2026-04-21]:
  https://lilting.ch/en/articles/trellis2-m1-max-hands-on
- [A17] Top3D leaderboards and first-year report [results to 2026-10-31]:
  https://top3d.ai/leaderboard and https://top3d.ai/year-one
- [A18] Althera Games on its asset pipeline [2026-06-18]:
  https://altheragames.com/en/blog/ai-asset-pipeline-stable-diffusion-ue5 ; Layer, on style:
  https://layer.ai/docs
- [A19] Digital Production on Tripo P2.0 [2026-09-29]:
  https://digitalproduction.com/2026/09/29/tripo-p2-0-put-quad-mesh-generation-to-the-test/
- [A20] UniRig and SkinTokens: https://github.com/VAST-AI-Research/UniRig and
  https://github.com/VAST-AI-Research/SkinTokens
- [A21] three.js forum on retargeting:
  https://discourse.threejs.org/t/fixing-skeletonutils-retarget-and-retargetclip-functions/65149
- [A22] Mixamo additional terms [2021-06-23]:
  https://wwwimages2.adobe.com/content/dam/cc/en/legal/servicetou/Mixamo-Addl-Terms-en_US-20210623.pdf
- [A23] Uthana pricing: https://uthana.com/pricing
- [A24] glTF-Transform: https://gltf-transform.dev/cli ; meshoptimizer and gltfpack:
  https://github.com/zeux/meshoptimizer/releases ; KTX-Software:
  https://github.com/KhronosGroup/KTX-Software/releases ; glTF-Validator:
  https://github.com/KhronosGroup/glTF-Validator/releases
- [A25] three.js forum, octahedral impostors:
  https://discourse.threejs.org/t/octahedral-impostors-for-three-js/80318
- [A26] Vision models as 3D judges: 3D-DefectBench, https://arxiv.org/abs/2607.10826 ; a
  cross-model protocol, https://arxiv.org/abs/2606.18451
- [A27] Blender 5.3 [2026-11-10] and `bpy` on PyPI: https://pypi.org/project/bpy/

### Sound, textures and interface art

- [S1] ElevenLabs models, changelog and sound-effects pages:
  https://elevenlabs.io/docs/overview/models and
  https://elevenlabs.io/docs/overview/capabilities/sound-effects
- [S2] ElevenLabs sound-effects terms [2026-10-09]: https://elevenlabs.io/sound-effects-terms
- [S3] ElevenLabs API pricing: https://elevenlabs.io/pricing/api
- [S4] Stability AI, Stable Audio 3 [2026-05-20] and its license:
  https://stability.ai/news-updates/meet-stable-audio-3-the-model-family-built-for-artistic-experimentation-with-open-weight-models
  and https://stability.ai/license
- [S5] Stable Audio 3 Small SFX, model card and a hosted endpoint:
  https://huggingface.co/stabilityai/stable-audio-3-small-sfx and
  https://fal.ai/models/fal-ai/stable-audio-3/small/sfx/text-to-audio/llms.txt
- [S6] Meta AudioCraft: https://github.com/facebookresearch/audiocraft
- [S7] Sound-effect roundups, seen as search results only:
  https://pixverse.ai/en/blog/best-ai-sound-effect-generator
- [S8] Music: ElevenLabs Music terms [2026-10-09],
  https://elevenlabs.io/eleven-music-model-specific-terms ; Google's music generation,
  https://aistudio.google.com/docs/music-generation.md.txt ; Suno's terms update [2026-08-10],
  https://suno.com/blog/suno-updates-tos
- [S9] Shutdown notices: OpenAI API deprecations,
  https://developers.openai.com/api/docs/deprecations ; ElevenLabs models [S1]; Google's pricing
  page, https://aistudio.google.com/docs/pricing
- [S10] Ubisoft CHORD: https://huggingface.co/Ubisoft/ubisoft-laforge-chord
- [S11] PATINA [2026-04-10]: https://blog.fal.ai/introducing-patina and
  https://fal.ai/models/fal-ai/patina/material/llms.txt
- [S12] CC0 material libraries: https://docs.ambientcg.com/license/ and
  https://polyhaven.com/license
- [S13] Blockade Labs, plans and terms [2026-08-18]: https://skybox.blockadelabs.com/plans and
  https://www.blockadelabs.com/tos
- [S14] Recraft, pricing, endpoints and developer terms [2026-10-20]:
  https://www.recraft.ai/docs/api-reference/pricing and
  https://www.recraft.ai/legal/developer-terms
- [S15] Transparency benchmark [undated]: https://img.ly/ai-benchmarks/findings/transparency/
- [S16] CC0 asset libraries: https://kenney.nl/support ,
  https://kaylousberg.itch.io/kaykit-adventurers and https://quaternius.com/faq.html

### Rights and disclosure

- [L1] US Copyright Office, report on copyrightability [2025-01-29]:
  https://www.copyright.gov/newsnet/2025/1060.html ; on *Thaler v. Perlmutter* [2026-03]:
  https://www.hklaw.com/en/insights/publications/2026/03/the-final-word-supreme-court-refuses-to-hear-case-on-ai-authorship
- [L2] DLA Piper on AI output and copyright in the EU [2026-04-28]:
  https://www.dlapiper.com/en-us/insights/publications/2026/04/ai-and-copyright-major-issues-and-direction-of-travel-in-the-uk-eu-and-china-in-q2-2026/can-ai-generated-content-be-protected-by-copyright
- [L3] Valve, Steamworks content survey:
  https://partner.steamgames.com/doc/gettingstarted/contentsurvey
- [L4] Gibson Dunn on the EU AI Act [2026-05-27]:
  https://www.gibsondunn.com/eu-ai-act-omnibus-agreement-postponed-high-risk-deadlines-and-other-key-changes/
