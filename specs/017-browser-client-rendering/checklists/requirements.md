# Specification Quality Checklist: Browser Client Rendering

**Purpose**: Validate specification completeness and quality before proceeding to planning
**Created**: 2026-12-09
**Feature**: [spec.md](../spec.md)

## Content Quality

- [x] No implementation details (languages, frameworks, APIs)
- [x] Focused on user value and business needs
- [x] Written for non-technical stakeholders
- [x] All mandatory sections completed

## Requirement Completeness

- [x] No [NEEDS CLARIFICATION] markers remain
- [x] Requirements are testable and unambiguous
- [x] Success criteria are measurable
- [x] Success criteria are technology-agnostic (no implementation details)
- [x] All acceptance scenarios are defined
- [x] Edge cases are identified
- [x] Scope is clearly bounded
- [x] Dependencies and assumptions identified

## Feature Readiness

- [x] All functional requirements have clear acceptance criteria
- [x] User scenarios cover primary flows
- [x] Feature meets measurable outcomes defined in Success Criteria
- [x] No implementation details leak into specification

## Notes

- The feature is the browser client's rendering, and issue #12 fixes its subject: two named graphics
  paths (WebGPU and WebGL2), 015's collision data format and frame, 8a's ring, and the harness's
  rules and baselines. The spec names those because gate 9's criterion is stated in them. It names
  the engine only where the constitution needs it named: the Clarifications, the licensing line and
  the Assumptions. The requirements use their own terms (near tier, crowd tier, impostor tier,
  baked animation, instance), so they hold whatever the engine calls them. Specs 013 to 016 follow
  the same convention.
- Code-level choices are left to `plan.md` and `research.md`: the engine's version and packages,
  the build and test tools, the asset pipeline's tools and commands, the generation services, the
  file formats' names, the configuration's file layout, how the shadow, fog and outline are drawn,
  and where the frame-time rows are stored. `research.md` already records the stack, because the
  maintainer asked for it to be chosen during specify.
- Success criteria name the two paths, software rendering and runner classes because drawing on
  them is the outcome. They state no implementation of how the fight is made cheap to draw.
- Every user story has Given/When/Then acceptance scenarios and an Independent Test that an
  automated test can run on a standard runner. Nothing needs a GPU to pass: a path or a job that a
  runner cannot start is stated as "not run", never as a number. Nothing needs a person to judge a
  picture: golden images, image probes and a recorded style score take that place.
- Nothing needs an account: the generation command and the style review are tested against
  stand-in services and fixture raw outputs, and without credentials they report "not run".
- US9 is the one story that cannot be implemented yet. Its tests need 8a's ring contract, golden
  fixtures and Worker (issue #85), which the spec records as a hard dependency under Principle X.
- No open decision of the constitution is settled. The spec checks the list (Assumptions, "The
  engine is not an open decision") and calls out decision 9, issue #12's proposed change on
  skeletal animation, the reference hardware and the style guide's **Decide** lines.
- No `[NEEDS CLARIFICATION]` marker was needed. The maintainer drove specify and delegated the
  stack and the choice of paths, and the remaining ambiguities are recorded as Assumptions.
- The spec was validated again after the stack research landed. The research changed these parts:
  the Clarifications on the stack and the paths (the engine comparison was close, and no speed is
  assumed from WebGPU); FR-020 and FR-025 (the crossfade and the draw-call rule no longer assume
  how they are drawn); FR-054 (drawn images are committed with their input hash); FR-069 (the
  refresh cap is recorded); FR-081 (reports carry the path); FR-082 and US1 scenario 13 (graphics
  errors as a test oracle); and the assumption "Committing publishes" (the repository is public).
