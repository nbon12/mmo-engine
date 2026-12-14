# Contract: Decision record, the decision rule and the staleness check

`simcore vehicles decide` reads a validated selection report ([selection-report.md](selection-report.md)),
applies the decision rule (FR-026) per build mode, and writes the decision record (FR-027). The committed
record, `simcore/vehicles/selection/decision.json`, is gate 9's decision for "Vehicle physics engine".
`simcore vehicles decision check-stale` keeps it true afterwards (FR-028), and
`simcore vehicles decision gate-plan` tells CI what the vehicle agreement job gates (FR-029).

## The rule, per mode

Inputs, for mode m: each real candidate's status in m (the fixtures and `fixtureInputs` never take part), its deciding cost
c = `browser[m].stepCost[chromium-worker, vehicles 1].meanMicros`, its added Brotli bytes
d = `browser[m].download.brotliBytes`, and, for Bepu, its divergence verdicts in m. c and d are
`System.Decimal`; band = the report's `tieBand`, the selection configuration's `decision.tieBand` when the run
started ([selection-report.md](selection-report.md#fields)), so `decide` reads the band from the report and never from the
repository. x **ties** with L when x ≤ (1 + band) × L.

1. **Qualified candidates exist.** Q = the Qualified candidates.
   1. L_c = min c over Q. T_c = { q ∈ Q : c_q ties with L_c }.
   2. If |T_c| = 1, its member wins.
   3. Else L_d = min d over T_c, and T_d = { q ∈ T_c : d_q ties with L_d }. If |T_d| = 1, its member wins.
   4. Else the member of T_d with the lowest c wins; among equal c, the fewest d; among equal c and d, the
      first in the order Bepu, Jolt, Rapier.
   5. Outcome **BitExact**.
2. **Otherwise, NonExact Bepu**, when both hold: Bepu's status in m is Diverged (so every reason is
   `RecordDiverged` or `ResetDiverged`, since validation holds a status to all its reasons
   ([selection-report.md](selection-report.md#what-validate-report-checks)), and every server-side check passed, server
   reset equivalence included), and its divergence is within bounds on every stream and required build of m: every divergence result of
   Bepu in m is `WithinBounds`, and on each of m's required builds (FR-018) Bepu has a result for at least one stream and
   for as many streams as that build compared, its status's `streams.named` plus `streams.generated` (a build or a stream
   with no result measured has nothing within bounds). Bepu wins with outcome **NonExact**, and the record is
   provisional. After the Diverged step, a mode in which the report holds no divergence result of Bepu at all ends with
   `the report holds no divergence result of bepu in <mode>, so none is within bounds`, before any verdict or build
   step. Otherwise the steps check the verdicts first (`bepu's divergence is BeyondBounds on <stream> (<build>)` ends
   the mode), then the builds in FR-018's order: the first that falls short ends the mode with `bepu has no divergence result
   on <build> in <mode>, so its divergence is not within bounds on every required build` or `bepu has divergence results
   on <build> in <mode> for <k> of the <n> streams compared there, so its divergence is not within bounds on every
   stream`; when none does, `bepu's divergence results in <mode> cover every stream compared on each required build:
   <build> <k>, …` precedes `bepu wins with NonExact`.
3. **Otherwise** the outcome is **None**, with no winner.

`conditional` is true when the outcome or the winner differs between any two modes.

A report the rule cannot decide fails as a report that fails validation does (exit 1, its `path: problem` lines, nothing
written): two or more Qualified candidates in a mode where one has no c (`candidates[i].browser: has no <mode> stepCost
meanMicros for chromium-worker at 1 vehicle, which the decision rule compares between Qualified candidates`), or a
cost-tied set of two or more where one has no d (`candidates[i].browser: has no <mode> download.brotliBytes, which the
decision rule compares between cost-tied candidates`); or a c or d the rule reads that it cannot compare, one below 0 or
outside `System.Decimal`'s range, or a lowest value L whose threshold (1 + band) × L is outside that range
(`candidates[i].browser: has <mode> stepCost meanMicros for chromium-worker at 1 vehicle <value>, which the decision rule
cannot compare: <why>`, or `has <mode> download.brotliBytes <value>, …`, with `<value>` as the report writes it and
`<why>` one of `it is below 0`, `it is outside System.Decimal's range` and `(1 + tieBand) × it is outside
System.Decimal's range`; a threshold's line names the first candidate at L). The rule reads c of every Qualified
candidate and d of every member of a cost-tied set of two or more; a lone qualifier's c, when it has one, is stated in its
steps, so it too must be one the rule can compare. The problems come in mode order, then the candidates' order. The rule
never guesses a value a measurement did not give, and never throws on a report the validator accepted; a lone qualifier
wins without its numbers. Validation already refuses a measurement below 0 or above `System.Decimal`'s range
([selection-report.md](selection-report.md#what-validate-report-checks)), so through `vehicles decide` a `cannot compare`
line arises only for a threshold outside the range; the rule's lines for a value below 0 or outside the range guard a
caller that skips validation.

## Record

Canonical JSON: members in the order below, arrays in the orders stated, numbers as the report gave them,
UTF-8, LF, two-space indentation, a final newline, no clock time. The same report gives the same bytes
(US3 scenario 7).

```json
{
  "formatVersion": 1,
  "decision": "Vehicle physics engine",
  "gate": 9,
  "rule": "specs/016-vehicle-physics-selection/spec.md#FR-026",
  "outcomes": [
    { "mode": "interp-prebuilt", "outcome": "BitExact", "winner": "jolt" },
    { "mode": "interp-relinked", "outcome": "BitExact", "winner": "jolt" },
    { "mode": "aot", "outcome": "BitExact", "winner": "jolt" }
  ],
  "conditional": false,
  "conditionalOn": null,
  "reasoning": [
    {
      "mode": "interp-prebuilt",
      "branch": "qualified",
      "qualified": ["bepu", "jolt"],
      "lowestCost": { "candidate": "jolt", "meanMicros": 41.250 },
      "costTied": ["jolt"],
      "lowestBrotli": null,
      "brotliTied": null,
      "tieBreak": null,
      "steps": ["Qualified: bepu, jolt", "lowest cost jolt 41.250 µs; ties up to 45.375 µs: jolt", "jolt wins"]
    }
  ],
  "candidates": [
    { "candidate": "bepu", "statuses": [ { "mode": "aot", "status": "NotBuilt", "reasons": [ { "code": "BuildFailed", "details": { "build": "browser-host aot", "step": "dotnet publish", "lastLines": ["…"] } } ] } ] },
    { "candidate": "rapier", "statuses": [ { "mode": "interp-prebuilt", "status": "NotTested", "reasons": [ { "code": "FitCheckFailed", "details": { "criterion": "c" } }, { "code": "LicenseNotAllowed", "details": { "component": "foldhash", "version": "0.2.0", "expression": "Zlib" } } ] } ] }
  ],
  "decidingNumbers": [
    { "mode": "interp-prebuilt", "candidate": "jolt", "meanMicros": 41.250, "brotliBytes": 402113, "divergence": null }
  ],
  "provenance": {
    "runnerClass": "gha-ubuntu-latest-x64",
    "commit": "0123456789abcdef0123456789abcdef01234567",
    "ciRun": "45066104551",
    "engines": [ { "engine": "jolt", "release": "v5.7.0", "fingerprint": "c0ffee0123456789" } ]
  },
  "fingerprint": {
    "engines": [ { "engine": "bepu", "fingerprint": "…" }, { "engine": "jolt", "fingerprint": "…" }, { "engine": "rapier", "fingerprint": "…" } ],
    "vehicleRulesRevision": 1,
    "vehicleConfig": "9a0b1c2d3e4f5061",
    "selectionConfig": "3c1f0e9a7b2d4856",
    "streams": [ { "path": "simcore/vehicles/streams/jolt/flat-accel-30hz.mmrs", "checksum": "…" } ]
  },
  "evidence": {
    "winnerLoadsExactlyOnServer": [ { "candidate": "jolt", "serverResetEquivalent": true } ],
    "parallelPhases": [ { "candidate": "bepu", "documented": false, "citation": null, "made": true, "threads": [1, 4], "sameHashes": true } ],
    "bepuVectorPin": "DOTNET_PreferredVectorBitWidth=128: …"
  },
  "provisional": null,
  "gate9": { "vehicleExitCriterionMet": true, "statement": "…" },
  "amendmentCandidates": [ { "component": "foldhash", "version": "0.2.0", "expression": "Zlib", "neededBy": "rapier" } ]
}
```

The values are placeholders that show the shape. Rules:

| Field | Rule |
| --- | --- |
| `outcomes[]` | one per mode, in the report's mode order |
| `conditional`, `conditionalOn` | when true, `conditionalOn` is `"gate 9's WebAssembly build-mode decision"` |
| `reasoning[]` | one per mode: `branch` (`qualified`, `nonExactBepu` or `none`), every set the rule formed, and `steps`, one sentence per comparison, in the rule's order, never empty, the last naming the winner (`<winner> wins`, `bepu wins with NonExact`) or saying `no winner`. The steps state each threshold the rule used (`lowest cost jolt 41.250 µs; ties up to 45.375 µs: jolt`, `fewest Brotli bytes jolt 402113; ties up to 442324.3: bepu, jolt`), the values as the report writes them and each threshold as the exact decimal with no trailing zero. `lowestCost` is `{candidate, meanMicros}` and `lowestBrotli` `{candidate, brotliBytes}`, the values as the report writes them; `lowestBrotli` and `brotliTied` are null when `costTied` has one member; `tieBreak` is non-null exactly when rule step 1.4 decides, and names the comparison that decided: `lowest cost`, `fewest Brotli bytes`, or `order` followed by the decided-over candidates in their order, `order bepu, jolt, rapier` (with `--fixtures`, `order fixture, fixture-perturbed`). The `nonExactBepu` and `none` branches form no set: `qualified` is `[]`, and `lowestCost`, `costTied`, `lowestBrotli`, `brotliTied` and `tieBreak` are null |
| `candidates[]` | every real candidate, every mode, every reason |
| `decidingNumbers[]` | per mode, every candidate that had a cost, Brotli bytes or divergence maxima, once, in the report's candidate order: `{mode, candidate, meanMicros, brotliBytes, divergence}`, the report's values, null where it has none; `divergence` is `{position, orientation, linearVelocity}`, each the largest `max` among the candidate's divergence results in the mode, as the report writes it; the maxima are compared as `double`, the type the measurement wrote them in, because validation admits any finite error at least 0, including one beyond `System.Decimal`'s range (tasks.md T113) |
| `provenance` | from the report: its `runnerClass`, `commit` and `ciRun`, and `engines`, each real candidate's `identity` in the report's order |
| `fingerprint` | the report's `fingerprint`, copied member for member ([selection-report.md](selection-report.md#fields)): the inputs below, as the selection run computed them from the repository when it started. `decide` never recomputes it or reads the repository, so the same report gives the same record |
| `evidence.winnerLoadsExactlyOnServer` | from each winner's US1 scenario 10 check in the report: each distinct winner once, as exactly `{candidate, serverResetEquivalent}`, true when that check's verdict is `Pass`; empty when every mode is None; Phase 2's merge and split callbacks need it |
| `evidence.parallelPhases` | per real candidate, in the report's order, `candidate` and then every member of its report `parallelEvidence` with the same value, `citation` included (FR-027); a run not made carries its reason and never `threads` or `sameHashes` |
| `evidence.bepuVectorPin` | Bepu's report `vectorPin`: the pin and its server-wide effect (research R8) |
| `provisional` | null, or for any NonExact mode `{ "flag": true, "condition": "vehicle correction distances under the 014 network profiles (harness/profiles/*.json) are not measured against stated bounds", "givesUp": "bit-exact agreement for every world that contains vehicles, including after vehicle–character interaction lands" }` |
| `gate9` | `vehicleExitCriterionMet` is true only when every mode's outcome is BitExact, whatever each mode's winner, because gate 9's build mode is open. The statement names the modes whose outcome is BitExact, each followed by its winner (before the next BitExact mode is named), in the report's mode order; when the criterion is not met and some mode is BitExact, it adds that the criterion "would be met once gate 9 picks" one of those modes. A NonExact mode never meets it by itself, and the statement says it "does not by itself meet gate 9's vehicle exit criterion" (FR-027); when every mode is None, the statement says "gate 9's vehicle exit criterion is not met" (US3 scenario 5) |
| `amendmentCandidates[]` | every `LicenseNotAllowed` component of any candidate, in any mode, whatever the candidate's status, once per (component, version, expression, candidate) as `{component, version, expression, neededBy}`: a NotTested Rapier's come from criterion (c)'s scan, which is its `license` entry |

## Exit codes and output

`simcore vehicles decide --report <file> --out <file>` exits 0 for every outcome, None included; 1 when the
report fails validation (its `path: problem` lines are printed and nothing is written); 2 on a usage
error or an unreadable input (FR-037). The report is read as `vehicles select validate-report` reads it, at most
16 MiB through `BoundedRead.ReadAtMost` and validated by `SelectionReportValidator.ValidateUtf8`, so a file that is not
JSON fails validation (exit 1, stdout exactly the validator's lines), while a file that is missing, a directory, or
larger than the limit is an unreadable input: exit 2, a `vehicles decide: <path>: …` line on stderr, nothing on
stdout. On exit 1 or 2 nothing is written: no record, no staged file, and a record already at `--out` keeps its bytes.
`--report` and `--out` are required, and an empty path is 015's empty-path usage error; an `--out` that cannot be written
is `vehicles decide: --out <file>: the file cannot be written (…)` on stderr, exit 2. Output: one line per mode,
`<mode>: <outcome> <winner|->`, then
`decision: <conditional|unconditional>; provisional: <yes|no>`. With `--fixtures`, it decides over the
report's fixture pair instead of the real candidates, which the selection's fixture self-check uses: the pair in its order
(`fixture`, `fixture-perturbed`) takes the candidates' place in the rule, `candidates[]`, `decidingNumbers[]`,
`provenance.engines`, `evidence.parallelPhases`, `amendmentCandidates[]` and `reasoning[].tieBreak`: rule step 1.4's
order is the pair's, so a tie it breaks gives `tieBreak` `order fixture, fixture-perturbed`. The NonExact branch, which
is Bepu's, does not apply (a mode without a qualifier is None); `evidence.bepuVectorPin` is still Bepu's.

## Staleness check

`simcore vehicles decision check-stale [--record simcore/vehicles/selection/decision.json]` recomputes
the fingerprint from the repository with `InputFingerprint.Compute`, the computation the selection run
made for the report, and compares it with the record's:

| Input | Recomputed from |
| --- | --- |
| each engine | `EngineIdentityFingerprint.Compute` over `simcore/vehicles/engines/<engine>.json` and its inputs, null while the pin file is not committed |
| `vehicleRulesRevision` | `SimCoreVersion.VehicleRulesRevision` |
| `vehicleConfig` | XxHash64 of the vehicle config block of `simcore/vehicles/config/default.json` |
| `selectionConfig` | `SelectionConfigFingerprint` of `simcore/vehicles/selection.json` |
| `streams` | every `simcore/vehicles/streams/*/*.mmrs`, by path, its trailer checksum; a stream added or removed counts |

Output: `stale: <input>: record <old>, repository <new>` per changed input, then `decision record: stale`
(exit 1), or `decision record: current` (exit 0); `provisional: <condition>` first when the record
carries the flag (FR-028). `<input>` is `engine <engine>`, `vehicleRulesRevision` (a decimal integer),
`vehicleConfig`, `selectionConfig` or `stream <path>`, each value as the fingerprint writes it, and `none` for a null
engine fingerprint or a stream on one side only (added or removed). The lines come in the fingerprint's order: the
engines in the record's order (then any engine only the repository names), the revision, the two configurations, then
the streams in ordinal path order. With no `--record` and no file at the default path, it prints
`decision record: none` and exits 0: nothing is committed to go stale, and the plan job then reaches
`gate-plan`'s `NoRecord` (the slice-2 pull request runs the gate jobs before its record is committed). A
record named with `--record` that does not exist, or any record that fails to parse or validate (no `fingerprint`, a
`formatVersion` other than 1), exits 2, prints no `decision record:` or `stale:` line, and names the record's file; a
named record that is missing never falls back to the default path. A record validates when it is a JSON object with
`formatVersion` 1, `outcomes[]` (each outcome `BitExact`, `NonExact` or `None`, a winner exactly when the outcome is not
None, and one entry per mode, in the order `interp-prebuilt`, `interp-relinked`, `aot`: `outcomes: modes are <modes>;
must be interp-prebuilt, interp-relinked, aot, each once, in that order`), `provisional` null or an object with a boolean
`flag` (and `condition` when it is true), the flag true exactly when some outcome is NonExact (a flag of false counts as
none: `provisional.flag: is <false|missing (provisional is null)>; must be true, since <mode> is NonExact`, or
`provisional.flag: is true; must be false or provisional null, since no mode is NonExact`), and a `fingerprint` of the
shape above. The refusal is `<command>: <file>: <problem>` on stderr. So the gate plan gates each mode once and never
drops a NonExact mode's flag. Once a record is read, a repository input the fingerprint cannot read or validate (the
vehicle configuration or the selection configuration that does not validate, a pin file `EngineIdentityFingerprint`
refuses, a stream shorter than its 8-byte trailer, or a file that cannot be read: `InputFingerprint.Compute`'s
`InvalidDataException`) also exits 2, with a `vehicles decision check-stale: ` line on stderr naming the input
(`vehicles decision check-stale: simcore/vehicles/selection.json: <problem>`) and nothing on stdout, so no `stale:` or
`decision record:` line: the repository's fingerprint is unknown, so the check can say neither current nor stale.
`gate-plan` reads only the record and never recomputes the fingerprint.

## Gate plan

`simcore vehicles decision gate-plan [--record …]` prints one JSON line for CI's matrix:
`{"gate":"BitExact"|"NonExact"|"None","legs":[{"mode":"interp-prebuilt","engine":"jolt","outcome":"BitExact","require":"node-interp,node-interp-nojit,chromium-worker"}],"provisional":false}`.
With no committed record it prints `{"gate":"NoRecord","legs":[],"provisional":false}`. A conditional
record yields each mode's own winner and outcome in its leg (FR-029: "A conditional record gates each mode's winner in
that mode"). The line has no whitespace, its members in that order, and ends with a line feed; it exits 0. Each leg's
`outcome` is its mode's, `BitExact` or `NonExact`, and the leg runs that outcome's gate ([ci-jobs.md](ci-jobs.md#vehicle-agreement)),
so a BitExact mode is gated on every divergent step even when another mode is NonExact. `gate` summarizes the legs:
`NonExact` when any mode is NonExact (the record is provisional, and the plan job prints the flag), else `BitExact` when
any mode is BitExact, else `None`. A record named with `--record` that does
not exist, or a record that fails to parse or validate, exits 2 as `check-stale` does. One leg per mode with a winner,
in the record's mode order (none when every mode is None), each `require` that mode's required builds (FR-018): `interp-prebuilt`
`node-interp,node-interp-nojit,chromium-worker`, `interp-relinked`
`node-interp-relinked,node-interp-relinked-nojit,chromium-worker-relinked`, `aot` `node-aot,chromium-worker-aot`.
`provisional` is the record's `provisional.flag`, false when it is null.

## API

In `MmoEngine.SimCore.Vehicles.Selection.Decision` (tasks.md T096 settles the names, T101 builds them):
`DecisionRecord.ConditionalOn`, `DecisionRecord.ProvisionalCondition` and `DecisionRecord.ProvisionalGivesUp`, string
constants holding the texts the record writes as `conditionalOn`, `provisional.condition` and `provisional.givesUp`.
In `MmoEngine.SimCore.Cli.Commands` (tasks.md T098 settles it, T102 builds it): `internal static int
VehiclesCommand.CheckStale(string? record, string repositoryRoot, Func<string, InputFingerprint> recompute, TextWriter
stdout, TextWriter stderr, ILogger logger)`, the whole of `vehicles decision check-stale` after option parsing:
`record` is `--record`, or null for the default path under `repositoryRoot`; `recompute(repositoryRoot)` gives the
repository's fingerprint; it prints the command's output and returns the exit code. The command calls it with the
working directory and `InputFingerprint.Compute`, and the tests reach `SimCoreVersion.VehicleRulesRevision`, which no
file holds, through it.

## Fixture reports

`simcore/vehicles/fixtures/decision/`, each `<case>.report.json` with its `<case>.expected.json`
record. `DecisionRuleTests.EachFixtureReportGivesItsExpectedRecord` decides each and compares bytes
(US3 scenarios 1 to 6, 10 and 11). The folder holds exactly the 24 cases below and no other
`<case>.report.json`, which `DecisionRuleTests.TheFixtureFolderHoldsExactlyTheNamedCases` checks:

| Case | Covers |
| --- | --- |
| `one-qualified` | US3.1 |
| `cheapest-wins` | US3.2 |
| `deciding-metric-distractors` | US3.2 and US3.3, the deciding values: Jolt is the cheapest on `chromium-worker` at 1 vehicle (`meanMicros`) but the dearest on `node`'s mean, on every `p99Micros` and at 16 and 64 vehicles, and the smallest on `brotliBytes` but the largest on `rawBytes` and `gzipBytes`; Jolt wins, and `reasoning[].steps` cite only those two values |
| `cost-tie-brotli-decides`, `both-tie-lowest-cost-wins`, `exact-equal-fixed-order` | US3.3, including Jolt 100 µs / 500 KB against Bepu 109 µs / 540 KB |
| `equal-cost-fewest-brotli-wins` | US3.3's third level (rule step 1.4): two qualifiers with exactly equal c and different d inside the band, so both tie on cost and on Brotli; the one with fewer d wins, and `tieBreak` names the Brotli comparison |
| `nonexact-bepu` | US3.4, with the provisional flag: Bepu's builds each compared one named and one generated stream, and Bepu has a `WithinBounds` result for both on every required build |
| `none-bepu-beyond-bound`, `none-bepu-failed`, `none-every-mode` | US3.5 |
| `none-bepu-notbuilt`, `none-bepu-licenseblocked` | US3.5's "any status but Diverged": no qualifier, Bepu NotBuilt (one required build `BuildNotRun`) or LicenseBlocked (`LicenseNotAllowed`), with `RecordDiverged` reasons and every divergence result `WithinBounds` (`none-bepu-licenseblocked` with a result for every stream each build compared); the outcome is still None. `none-bepu-licenseblocked`'s `amendmentCandidates` lists that component with `neededBy` `bepu` |
| `nottested-license-blocked` | FR-031's amendment candidate for a candidate that is not LicenseBlocked: Rapier NotTested in every mode with `FitCheckFailed` `{criterion: "c"}` and `LicenseNotAllowed` `{foldhash, 0.2.0, Zlib}`, Jolt Qualified; Jolt wins BitExact, and `amendmentCandidates` lists foldhash with `neededBy` `rapier` |
| `mixed-mode` | US3.6: no qualifier; Bepu within bounds in `aot` only, a result for each of the two streams each of its builds compared (NonExact in `aot`, None in the interpreted modes: the outcomes differ) |
| `mixed-winners` | US3.6 with different winners and one outcome: Bepu BitExact in `interp-prebuilt` and `interp-relinked`, Jolt BitExact in `aot`; `conditional` true with its `conditionalOn`, `gate9.vehicleExitCriterionMet` true, and the statement names each mode with its winner |
| `partial-bitexact` | the `gate9` rule: Jolt BitExact in `interp-prebuilt` and `interp-relinked`, None in `aot` (no qualifier, Bepu beyond a bound); `conditional` true, `vehicleExitCriterionMet` false, and the statement names the two BitExact modes with their winner |
| `cost-100-110`, `cost-100-110.01`, `cost-100-109-115`, `brotli-100-110`, `brotli-100-110.01`, `brotli-100-109-115` | US3.10, the band boundaries |
| `cheapest-diverged` | US3.11 |

The `simcore/vehicles/fixtures/decision/evidence/` cases (`evidence-made`, `evidence-not-made`,
`winner-server-reset`, `bepu-vector-pin`) pin the `evidence` block:
`DecisionRecordEvidenceTests.EvidenceBlockComesFromTheReport` decides each and requires every
`evidence` member to equal the report's values it is copied from (FR-027). Each row also decides a copy with
those values changed, through `vehicles decide`, except `winner-server-reset`'s: under FR-019 and FR-037 a
winner's `US1.10` is always `Pass` (a failed check makes the candidate Failed), so only a copy that keeps a winner
Qualified beside a failed `US1.10`, which no selection run writes, shows that `serverResetEquivalent` is copied.
`validate-report` does not cross-check `checks[]` against statuses, but the test does not rely on that: it decides
that copy with `DecisionRule.Decide` and writes it with `DecisionRecordWriter.Write`, after showing the two give
the committed report the command's bytes.

`DecisionRuleTests.TheRecordsFingerprintIsTheReports` decides a copy of each fixture report whose
`fingerprint` names values no repository has, and requires the record's `fingerprint` to equal the copy's.

`DecisionRuleTests.TheCommittedRecordComesFromTheCommittedReport` decides
`simcore/vehicles/selection/report.json` and compares with `decision.json` byte for byte, and
`StalenessTests` change each fingerprint input in a temporary copy and require the check to name it
(US3 scenarios 7 and 8, SC-003, SC-008).
