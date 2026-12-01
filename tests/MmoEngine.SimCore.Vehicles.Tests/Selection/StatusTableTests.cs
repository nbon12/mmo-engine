using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.License;
using MmoEngine.SimCore.Vehicles.Selection.Locks;
using MmoEngine.SimCore.Vehicles.Selection.Orchestration;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Server.Checks;

namespace MmoEngine.SimCore.Vehicles.Tests.Selection;

/// <summary>
/// FR-037's status table over every row (specs/016-vehicle-physics-selection/spec.md; contracts/selection-report.md#statuses
/// and its reason details; tasks.md T087). US2 scenario 11: "Given a fixture input for each row of FR-037's status table,
/// When the selection runs on it, Then the candidate ends that build mode with that row's status and reason code. Where
/// several rows hold at once, it takes the first status in the table's order, and the report lists every reason." SC-009:
/// "every row of FR-037's status table give[s] their stated result. [...] Each fault or fixture input produces exactly its
/// targeted status and reason code." And contracts/selection-report.md#statuses: "A server-side condition (fit check,
/// license, US1 checks, coverage, reproducibility, server reset, lock, step faults) holds in every mode; a build, agreement or
/// browser-reset condition holds only in its mode. A required build that did not run is <c>NotRun</c> and makes the mode
/// NotBuilt (<c>BuildNotRun</c>), except when the agreement phase was skipped because an earlier status already decided
/// every mode: then each result is <c>NotRun</c> with the reason <c>skipped: &lt;status&gt; decides every mode</c> and adds no
/// reason, so a LicenseBlocked or Failed candidate keeps its status (US2 scenario 10)."
/// </summary>
/// <remarks>
/// <para>
/// <see cref="EachRowGivesItsStatusAndReason"/> runs over the committed status inputs, one folder per FR-037 row under
/// <c>simcore/vehicles/fixtures/statuses/</c> (tasks.md T095 commits them), named by the fault table's code where it has
/// one (<c>simcore/vehicles/fixtures/fault-table.json</c>): <c>fit-b</c>, <c>build-failed</c>, <c>build-timed-out</c>,
/// <c>mode-not-produced</c>, <c>build-not-run</c>, <c>license-gpl-transitive</c>, <c>overshoot-top-speed</c>,
/// <c>stale-expected-hash</c>, <c>hidden-accumulator</c>, <c>rejected-command-applied</c>, <c>takes-lock</c>,
/// <c>non-finite-velocity</c>, <c>other-identity-stream</c>, <c>coverage-parked</c>, <c>browser-perturb-step-15</c>,
/// <c>browser-hidden-accumulator</c> and <c>none</c> (no fault). Each input's <c>expected.json</c> is read as
/// <c>{"statuses": [{"mode", "status", "reasons": [{"code", "details"}]}]}</c>, the shape of a report
/// <c>fixtureInputs[]</c> entry's <c>statuses</c> (any other member is not read), with <c>@fixture-identity</c> standing for
/// the fixture's identity line, <c>fixture fixture-1 &lt;fingerprint&gt;</c>, which this test computes as
/// <c>vehicles identity --engine fixture</c> does. The test holds the input to its row: its reasons are all of the row's
/// code, with exactly the contract's detail members and the values the contract, the fault table or the input's own
/// definition pins; a server-side row holds in every mode. Then it builds the candidate result that holds exactly those
/// conditions, from the input's values, and holds <c>StatusTable.Decide</c> to the input's status and reasons in every
/// mode. The other tests build their candidates from the values they state.
/// </para>
/// <para>
/// The API these tests call beyond the contracts, settled here (tasks.md T095 implements it), in
/// <c>MmoEngine.SimCore.Vehicles.Selection.Orchestration</c>; T078's <c>CandidateResult</c>, <c>ModeStatus</c>,
/// <c>StatusReason</c> and <c>CandidateStatus</c> stay as they are, and gain members:
/// </para>
/// <list type="bullet">
/// <item><c>CandidateResult.FailedCriteria</c>, <c>IReadOnlyList&lt;string&gt;</c> (default empty): Rapier's fit-check
/// criteria that failed, in evaluation order (<c>c</c>, <c>b</c>, <c>d</c>, <c>f</c>, <c>a</c>, <c>e</c>), each a
/// <c>FitCheckFailed</c> <c>{criterion}</c> reason in every mode (tasks.md T119 fills it from its fit check).</item>
/// <item><c>CandidateResult.Builds</c>, <c>IReadOnlyList&lt;BuildOutcome&gt;</c> (default empty), the report's
/// <c>builds[]</c>: <c>BuildOutcome</c> with <c>required string Build</c> (the outcome file's <c>build</c>, which the
/// reason names), <c>required string Target</c> (<c>server</c>, <c>browser-module</c> or <c>browser-host</c>), <c>string?
/// Mode</c> (null for a build every mode uses, so its condition holds in every mode), <c>required BuildOutcomeKind
/// Outcome</c> (<c>Built</c>, <c>BuildFailed</c>, <c>BuildTimedOut</c>, <c>BuildNotRun</c>), <c>string? Step</c>,
/// <c>IReadOnlyList&lt;string&gt; LastLines</c> (default empty), <c>double? Seconds</c> and <c>string? Reason</c> (a build
/// that did not run). <c>BuildFailed</c> and <c>BuildTimedOut</c> give <c>{build, step, lastLines}</c>, <c>BuildNotRun</c>
/// gives <c>{build, reason}</c>, in the outcome's mode, or in every mode when its <c>Mode</c> is null.</item>
/// <item><c>CandidateResult.UnproducedModes</c>, <c>IReadOnlyList&lt;UnproducedMode&gt;</c> (default empty):
/// <c>UnproducedMode(string Mode, string Build, string Reason)</c>, a mode the toolchain did not produce, giving
/// <c>ModeNotProduced</c> <c>{build, reason}</c> in that mode.</item>
/// <item><c>CandidateResult.License</c>, <c>IReadOnlyDictionary&lt;string, LicenseResult&gt;</c> by target (<c>server</c>,
/// <c>browser</c>; default empty), the report's <c>license</c>, each a <c>LicenseClassifier.Classify</c> result
/// (<c>ClassifierGoldenTests</c>): every blocked component of any target is a <c>LicenseNotAllowed</c>
/// <c>{component, version, expression}</c> reason in every mode, one per component however many targets block it. A
/// target with no result adds nothing.</item>
/// <item><c>CandidateResult.Agreement</c>, <c>IReadOnlyList&lt;BuildResult&gt;</c>, and <c>CandidateResult.Reset</c>,
/// <c>IReadOnlyList&lt;ResetResult&gt;</c> (default empty): the agreement phase's result per mode and required build.
/// <c>BuildResult</c> has <c>required string Mode</c>, <c>required string Build</c>, <c>required PerBuildResult
/// Result</c> (the enum <c>Match</c>, <c>Diverged</c>, <c>NotRun</c>), <c>string? Reason</c> (a <c>NotRun</c>'s),
/// <c>StreamCounts Streams</c> (<c>StreamCounts(int Named, int Generated)</c>, a record struct) and <c>RecordDivergence?
/// Divergence</c> (<c>RecordDivergence(string Stream, uint Step, IReadOnlyList&lt;string&gt; Fields)</c>, a
/// <c>Diverged</c> build's first divergence, giving <c>RecordDiverged</c> <c>{build, stream, step, fields}</c> in its mode).
/// <c>ResetResult</c> has <c>required string Mode</c>, <c>required string Build</c>, <c>required PerBuildResult
/// Result</c>, <c>string? Reason</c> and <c>ResetDivergence? Divergence</c> (<c>ResetDivergence(string Stream, uint
/// RestartStep, uint FirstDifferingStep)</c>, giving <c>ResetDiverged</c> <c>{build, stream, restartStep,
/// firstDifferingStep}</c> in its mode).</item>
/// <item><c>CandidateResult.SkippedPhases</c>, a <c>SelectionPhases</c> (default <c>None</c>): the phases the run skipped
/// because an earlier status decided every mode.</item>
/// <item><c>ModeStatus.Builds</c>, <c>IReadOnlyList&lt;BuildResult&gt;</c>: one result per required build of the mode, in
/// FR-018's order: the agreement phase's result for it, or, when it has none, <c>NotRun</c> with
/// <c>Streams</c> (0, 0) and a reason, which adds <c>BuildNotRun</c> <c>{build, reason}</c>, unless the
/// <c>SkippedPhases</c> hold <c>Agreement</c>: then the reason is <c>skipped: &lt;status&gt; decides every mode</c>, the
/// status being the one the other reasons decide, and no reason is added. A recorded <c>NotRun</c> adds
/// <c>BuildNotRun</c> with its own reason. <c>ModeStatus.Reset</c> is the mode's <c>ResetResult</c>s.</item>
/// </list>
/// </remarks>
public sealed class StatusTableTests
{
    private const string FitCheckFailed = "FitCheckFailed";
    private const string BuildFailed = "BuildFailed";
    private const string BuildTimedOut = "BuildTimedOut";
    private const string ModeNotProduced = "ModeNotProduced";
    private const string BuildNotRun = "BuildNotRun";
    private const string LicenseNotAllowed = "LicenseNotAllowed";
    private const string BehaviorCheckFailed = "BehaviorCheckFailed";
    private const string ServerNotReproducible = "ServerNotReproducible";
    private const string ResetNotEquivalent = "ResetNotEquivalent";
    private const string RejectionNotNeutral = "RejectionNotNeutral";
    private const string TakesLock = "TakesLock";
    private const string StepFaulted = "StepFaulted";
    private const string StreamNotComparable = "StreamNotComparable";
    private const string CoverageNotMet = "CoverageNotMet";
    private const string RecordDiverged = "RecordDiverged";
    private const string ResetDiverged = "ResetDiverged";

    private const string Prebuilt = "interp-prebuilt";
    private const string Relinked = "interp-relinked";
    private const string Aot = "aot";

    private const string ServerTarget = "server";
    private const string BrowserTarget = "browser";
    private const string BrowserModule = "browser-module";
    private const string BrowserHost = "browser-host";

    private const string FlatAccel = "flat-accel-30hz";
    private const string PositionX = "vehicles[0].position.x";
    private const string FixtureIdentityToken = "@fixture-identity";

    /// <summary>The three build modes, in the report's order (FR-018).</summary>
    private static readonly string[] Modes = [Prebuilt, Relinked, Aot];

    /// <summary>Each mode's required builds, in order (FR-018; data-model.md, Candidate statuses and results).</summary>
    private static readonly Dictionary<string, string[]> RequiredBuilds = new(StringComparer.Ordinal)
    {
        [Prebuilt] = ["node-interp", "node-interp-nojit", "chromium-worker"],
        [Relinked] = ["node-interp-relinked", "node-interp-relinked-nojit", "chromium-worker-relinked"],
        [Aot] = ["node-aot", "chromium-worker-aot"],
    };

    /// <summary>contracts/selection-report.md's reason details, per code: exactly these members.</summary>
    private static readonly Dictionary<string, string[]> DetailMembers = new(StringComparer.Ordinal)
    {
        [FitCheckFailed] = ["criterion"],
        [BuildFailed] = ["build", "step", "lastLines"],
        [BuildTimedOut] = ["build", "step", "lastLines"],
        [ModeNotProduced] = ["build", "reason"],
        [BuildNotRun] = ["build", "reason"],
        [LicenseNotAllowed] = ["component", "version", "expression"],
        [BehaviorCheckFailed] = ["scenario", "measured", "bound"],
        [ServerNotReproducible] = ["stream", "step"],
        [ResetNotEquivalent] = ["stream", "restartStep", "firstDifferingStep"],
        [RejectionNotNeutral] = ["stream", "step"],
        [TakesLock] = ["function"],
        [StepFaulted] = ["stream", "step", "fault"],
        [StreamNotComparable] = ["stream", "found", "expected"],
        [CoverageNotMet] = ["seed", "condition"],
        [RecordDiverged] = ["build", "stream", "step", "fields"],
        [ResetDiverged] = ["build", "stream", "restartStep", "firstDifferingStep"],
    };

    /// <summary>FR-037's server-side rows: each holds in every mode (contracts/selection-report.md#statuses).</summary>
    private static readonly HashSet<string> ServerSideCodes = new(StringComparer.Ordinal)
    {
        FitCheckFailed, LicenseNotAllowed, BehaviorCheckFailed, ServerNotReproducible, ResetNotEquivalent, RejectionNotNeutral,
        TakesLock, StepFaulted, StreamNotComparable, CoverageNotMet,
    };

    /// <summary>
    /// One row per FR-037 row and the "none of the above" row: the status input, the row's reason code (null for none) and
    /// its status.
    /// </summary>
    public static TheoryData<string, string?, CandidateStatus> Rows => new()
    {
        { "fit-b", FitCheckFailed, CandidateStatus.NotTested },
        { "build-failed", BuildFailed, CandidateStatus.NotBuilt },
        { "build-timed-out", BuildTimedOut, CandidateStatus.NotBuilt },
        { "mode-not-produced", ModeNotProduced, CandidateStatus.NotBuilt },
        { "build-not-run", BuildNotRun, CandidateStatus.NotBuilt },
        { "license-gpl-transitive", LicenseNotAllowed, CandidateStatus.LicenseBlocked },
        { "overshoot-top-speed", BehaviorCheckFailed, CandidateStatus.Failed },
        { "stale-expected-hash", ServerNotReproducible, CandidateStatus.Failed },
        { "hidden-accumulator", ResetNotEquivalent, CandidateStatus.Failed },
        { "rejected-command-applied", RejectionNotNeutral, CandidateStatus.Failed },
        { "takes-lock", TakesLock, CandidateStatus.Failed },
        { "non-finite-velocity", StepFaulted, CandidateStatus.Failed },
        { "other-identity-stream", StreamNotComparable, CandidateStatus.Failed },
        { "coverage-parked", CoverageNotMet, CandidateStatus.Failed },
        { "browser-perturb-step-15", RecordDiverged, CandidateStatus.Diverged },
        { "browser-hidden-accumulator", ResetDiverged, CandidateStatus.Diverged },
        { "none", null, CandidateStatus.Qualified },
    };

    /// <summary>The rows of <see cref="SeveralRowsTakeTheFirstStatusInOrderAndListEveryReason"/>.</summary>
    public static TheoryData<string> Combinations => ["license-and-record", "fit-and-license"];

    /// <summary>The rows of <see cref="ASkippedAgreementPhaseAddsNoReason"/>.</summary>
    public static TheoryData<string> DecidedEarlier => ["license-blocked", "failed-server-side"];

    /// <summary>
    /// US2 scenario 11, SC-009 and FR-037, row by row. Given the row's committed status input, whose <c>expected.json</c>
    /// lists all three modes in order, each either the row's status with reasons all of the row's code, each with exactly
    /// the contract's detail members, or Qualified with none, the row's status in at least one mode and, for a server-side
    /// row, the same reasons in every mode, with the values the contract, the fault table and the input pin
    /// (<c>fit-b</c>: criterion <c>b</c>; <c>license-gpl-transitive</c>: expression <c>GPL-3.0-only</c>;
    /// <c>overshoot-top-speed</c>: US1.1, bound 0.02, measured 0.030; <c>stale-expected-hash</c>: <c>flat-accel-30hz</c> step
    /// 15; <c>other-identity-stream</c>: <c>flat-accel-30hz</c>, found <c>fixture fixture-1 0000000000000000</c>, expected the
    /// fixture's identity; <c>coverage-parked</c>: a seed of 1 to 50 and <c>every vehicle travels at least 50 m</c>;
    /// <c>non-finite-velocity</c>: <c>NonFinite at vehicles[0].linearVelocity.y</c>; <c>browser-perturb-step-15</c>: each
    /// required build of each mode, <c>flat-accel-30hz</c>, step 15, fields <c>vehicles[0].position.x</c>;
    /// <c>browser-hidden-accumulator</c>: each required build, <c>flat-accel-30hz</c>, restart step 15, first differing step
    /// 16; <c>build-failed</c> and <c>build-timed-out</c>: a step and at most 50 last lines; <c>none</c>: Qualified in every
    /// mode), When <c>StatusTable.Decide</c> decides each mode of the candidate result that holds exactly those conditions,
    /// Then it gives the input's status, its reason codes in its order and its reasons' details, in every mode.
    /// </summary>
    [Theory]
    [MemberData(nameof(Rows))]
    public void EachRowGivesItsStatusAndReason(string input, string? code, CandidateStatus status)
    {
        var identity = FixtureIdentity();
        var expected = ReadExpected(input, identity);

        // The input is its row's, and only its row's (SC-009).
        Assert.Equal(Modes, expected.Select(m => m.Mode));
        foreach (var mode in expected)
        {
            if (mode.Reasons.Count == 0)
            {
                Assert.True(mode.Status == CandidateStatus.Qualified, $"{input} {mode.Mode}: expected.json says {mode.Status} with no reason");
            }
            else
            {
                Assert.True(code is not null && mode.Status == status, $"{input} {mode.Mode}: expected.json says {mode.Status} {Describe(mode.Reasons)}; the row is {code ?? "none"}, {status}");
                Assert.All(mode.Reasons, reason => Assert.True(reason.Code == code, $"{input} {mode.Mode}: expected.json lists {Describe([reason])}; the row's code is {code}"));
            }

            Assert.All(mode.Reasons, reason => AssertDetailMembers(input, reason));
        }

        if (code is null)
        {
            Assert.All(expected, mode => Assert.Empty(mode.Reasons));
        }
        else
        {
            Assert.Contains(expected, mode => mode.Status == status);
            if (ServerSideCodes.Contains(code))
            {
                Assert.All(expected, mode => Assert.True(
                    mode.Status == status && SameReasons(mode.Reasons, expected[0].Reasons),
                    $"{input}: {code} is a server-side row and holds in every mode; {mode.Mode} has {mode.Status} {Describe(mode.Reasons)}, {expected[0].Mode} {Describe(expected[0].Reasons)}"));
            }
        }

        AssertRowValues(input, expected, identity);

        var candidate = FromExpected(input, expected);

        foreach (var mode in expected)
        {
            var actual = StatusTable.Decide(candidate, mode.Mode);

            Assert.Equal(mode.Mode, actual.Mode);
            Assert.True(
                actual.Status == mode.Status,
                $"{input} {mode.Mode}: StatusTable.Decide gives {actual.Status} {Describe(actual.Reasons)}; expected.json says {mode.Status} {Describe(mode.Reasons)}");
            Assert.True(
                actual.Reasons.Select(r => r.Code).SequenceEqual(mode.Reasons.Select(r => r.Code), StringComparer.Ordinal) && SameReasons(actual.Reasons, mode.Reasons),
                $"{input} {mode.Mode}: StatusTable.Decide gives the reasons {Describe(actual.Reasons)}; expected.json says {Describe(mode.Reasons)}");
            Assert.All(actual.Reasons, reason => AssertDetailMembers(input, reason));
        }
    }

    /// <summary>
    /// US2 scenario 11's "Where several rows hold at once, it takes the first status in the table's order, and the report
    /// lists every reason". <c>license-and-record</c>: Given a candidate whose server license scan blocks
    /// <c>copyleft-transitive</c> 1.2.3 (<c>GPL-3.0-only</c>) and whose Chromium build of each mode diverged at step 15 of
    /// <c>flat-accel-30hz</c> on <c>vehicles[0].position.x</c>, everything else Qualified, When each mode is decided, Then it
    /// is LicenseBlocked with exactly two reasons, <c>LicenseNotAllowed</c> <c>{component: "copyleft-transitive", version:
    /// "1.2.3", expression: "GPL-3.0-only"}</c> then that mode's <c>RecordDiverged</c> <c>{build, stream: "flat-accel-30hz",
    /// step: 15, fields: ["vehicles[0].position.x"]}</c>. <c>fit-and-license</c> (FR-031, contracts/license-scan.md#output):
    /// Given Rapier's fit check failing criterion (c) and its scan blocking <c>foldhash</c> 0.2.0 (<c>Zlib</c>) on both
    /// targets, When each mode is decided, Then it is NotTested with exactly two reasons, <c>FitCheckFailed</c>
    /// <c>{criterion: "c"}</c> then <c>LicenseNotAllowed</c> <c>{component: "foldhash", version: "0.2.0", expression:
    /// "Zlib"}</c>, listed once although both targets block it.
    /// </summary>
    [Theory]
    [MemberData(nameof(Combinations))]
    public void SeveralRowsTakeTheFirstStatusInOrderAndListEveryReason(string row)
    {
        var builder = new CandidateBuilder();
        switch (row)
        {
            case "license-and-record":
                builder.Blocked(ServerTarget, "copyleft-transitive", "1.2.3", "GPL-3.0-only");
                foreach (var mode in Modes)
                {
                    builder.Agreement(mode, Chromium(mode), PerBuildResult.Diverged, divergence: new RecordDivergence(FlatAccel, 15, [PositionX]));
                }

                break;
            case "fit-and-license":
                builder.FailCriterion("c");
                builder.Blocked(ServerTarget, "foldhash", "0.2.0", "Zlib");
                builder.Blocked(BrowserTarget, "foldhash", "0.2.0", "Zlib");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(row), row, "Unknown row.");
        }

        var candidate = builder.Build();

        foreach (var mode in Modes)
        {
            var status = StatusTable.Decide(candidate, mode);
            if (row == "license-and-record")
            {
                AssertReasons(row, status, CandidateStatus.LicenseBlocked, License("copyleft-transitive", "1.2.3", "GPL-3.0-only"), Record(Chromium(mode), FlatAccel, 15, PositionX));
            }
            else
            {
                AssertReasons(row, status, CandidateStatus.NotTested, new StatusReason(FitCheckFailed, new JsonObject { ["criterion"] = "c" }), License("foldhash", "0.2.0", "Zlib"));
            }
        }
    }

    /// <summary>
    /// contracts/selection-report.md#statuses ("A server-side condition [...] holds in every mode; a build, agreement or
    /// browser-reset condition holds only in its mode") and the build outcome files ("so the build's modes are NotBuilt").
    /// Given a candidate whose US1.1 check failed (<c>BehaviorCheckFailed</c> <c>{scenario: "US1.1", measured: 0.03, bound:
    /// 0.02}</c>), whose <c>aot</c> browser host failed to build at step <c>publish</c>, whose
    /// <c>chromium-worker-relinked</c> diverged at step 15 of <c>flat-accel-30hz</c> and whose <c>node-interp</c> reloaded
    /// from the server's state at step 15 first differed at step 16, When each mode is decided, Then
    /// <c>interp-prebuilt</c> is Failed with <c>BehaviorCheckFailed</c> then that <c>ResetDiverged</c>, <c>interp-relinked</c>
    /// Failed with <c>BehaviorCheckFailed</c> then that <c>RecordDiverged</c>, and <c>aot</c> NotBuilt with that
    /// <c>BuildFailed</c> then <c>BehaviorCheckFailed</c>; the diverged build is <c>Diverged</c> in its mode's results only and
    /// the reloaded one in its mode's reset results only. Given a second candidate whose server build timed out (a build
    /// every mode uses) and whose <c>node-interp-relinked</c> diverged, Then every mode is NotBuilt with that
    /// <c>BuildTimedOut</c>, and only <c>interp-relinked</c> also lists the <c>RecordDiverged</c>.
    /// </summary>
    [Fact]
    public void ServerConditionsHoldInEveryModeAndBuildConditionsOnlyInTheirs()
    {
        string[] aotLines = ["error NETSDK1004: Assets file not found.", "Build FAILED."];
        var check = new StatusReason(BehaviorCheckFailed, new JsonObject { ["scenario"] = "US1.1", ["measured"] = 0.03, ["bound"] = 0.02 });
        var first = new CandidateBuilder()
            .FailCheck("US1.1", new CheckFailure { Reason = BehaviorCheckFailed, Measured = 0.03, Bound = 0.02, Condition = "overshoot above the bound" })
            .Outcome(new BuildOutcome { Build = BrowserHost, Target = BrowserHost, Mode = Aot, Outcome = BuildOutcomeKind.BuildFailed, Step = "publish", LastLines = aotLines, Seconds = 12.5 })
            .Agreement(Relinked, "chromium-worker-relinked", PerBuildResult.Diverged, divergence: new RecordDivergence(FlatAccel, 15, [PositionX]))
            .Reset(Prebuilt, "node-interp", new ResetDivergence(FlatAccel, 15, 16))
            .Build();

        var prebuilt = StatusTable.Decide(first, Prebuilt);
        var relinked = StatusTable.Decide(first, Relinked);
        var aot = StatusTable.Decide(first, Aot);

        AssertReasons("server and mode conditions", prebuilt, CandidateStatus.Failed, check, ResetReason("node-interp", FlatAccel, 15, 16));
        AssertReasons("server and mode conditions", relinked, CandidateStatus.Failed, check, Record("chromium-worker-relinked", FlatAccel, 15, PositionX));
        AssertReasons("server and mode conditions", aot, CandidateStatus.NotBuilt, BuildReason(BuildFailed, BrowserHost, "publish", aotLines), check);
        Assert.Equal(
            ["node-interp-relinked Match", "node-interp-relinked-nojit Match", "chromium-worker-relinked Diverged"],
            relinked.Builds.Select(b => $"{b.Build} {b.Result}"));
        Assert.All(new[] { prebuilt, aot }, status => Assert.All(status.Builds, b => Assert.Equal(PerBuildResult.Match, b.Result)));
        Assert.Equal(["node-interp Diverged", "node-interp-nojit Match", "chromium-worker Match"], prebuilt.Reset.Select(r => $"{r.Build} {r.Result}"));
        Assert.All(new[] { relinked, aot }, status => Assert.All(status.Reset, r => Assert.Equal(PerBuildResult.Match, r.Result)));

        string[] serverLines = ["[ 97%] Building CXX object Jolt/CMakeFiles/Jolt.dir/Physics/PhysicsSystem.cpp.o", "build.sh: the build ran past its 15-minute bound"];
        var second = new CandidateBuilder()
            .Outcome(new BuildOutcome { Build = ServerTarget, Target = ServerTarget, Mode = null, Outcome = BuildOutcomeKind.BuildTimedOut, Step = "cmake --build", LastLines = serverLines, Seconds = 900.0 })
            .Agreement(Relinked, "node-interp-relinked", PerBuildResult.Diverged, divergence: new RecordDivergence(FlatAccel, 15, [PositionX]))
            .Build();
        var timedOut = BuildReason(BuildTimedOut, ServerTarget, "cmake --build", serverLines);

        AssertReasons("server build timed out", StatusTable.Decide(second, Prebuilt), CandidateStatus.NotBuilt, timedOut);
        AssertReasons("server build timed out", StatusTable.Decide(second, Relinked), CandidateStatus.NotBuilt, timedOut, Record("node-interp-relinked", FlatAccel, 15, PositionX));
        AssertReasons("server build timed out", StatusTable.Decide(second, Aot), CandidateStatus.NotBuilt, timedOut);
    }

    /// <summary>
    /// FR-037's row "The toolchain did not produce the mode, or a required build of it did not run" (NotBuilt,
    /// <c>BuildNotRun</c>: the build and the reason) and contracts/selection-report.md#statuses ("A required build that did
    /// not run is <c>NotRun</c> and makes the mode NotBuilt"). Given a candidate that is otherwise Qualified, whose
    /// <c>node-interp-relinked-nojit</c> result is <c>NotRun</c> with the reason <c>the runner exited 2 before its first
    /// stream</c> and which has no result at all for <c>chromium-worker-aot</c>, When each mode is decided, Then
    /// <c>interp-prebuilt</c> is Qualified with no reason and every build <c>Match</c>; <c>interp-relinked</c> is NotBuilt
    /// with exactly <c>BuildNotRun</c> <c>{build: "node-interp-relinked-nojit", reason: "the runner exited 2 before its first
    /// stream"}</c> and that build's result <c>NotRun</c> with that reason and no streams; and <c>aot</c> is NotBuilt with
    /// exactly one <c>BuildNotRun</c> naming <c>chromium-worker-aot</c> with a reason, its result <c>NotRun</c> with the same
    /// reason and no streams, and <c>node-aot</c> <c>Match</c>.
    /// </summary>
    [Fact]
    public void ARequiredBuildThatDidNotRunIsNotRunAndMakesTheModeNotBuilt()
    {
        const string Exited = "the runner exited 2 before its first stream";
        var candidate = new CandidateBuilder()
            .Agreement(Relinked, "node-interp-relinked-nojit", PerBuildResult.NotRun, reason: Exited)
            .RemoveAgreement(Aot, "chromium-worker-aot")
            .Build();

        var prebuilt = StatusTable.Decide(candidate, Prebuilt);
        var relinked = StatusTable.Decide(candidate, Relinked);
        var aot = StatusTable.Decide(candidate, Aot);

        AssertReasons("build did not run", prebuilt, CandidateStatus.Qualified);
        Assert.Equal(RequiredBuilds[Prebuilt], prebuilt.Builds.Select(b => b.Build));
        Assert.All(prebuilt.Builds, b => Assert.Equal(PerBuildResult.Match, b.Result));

        AssertReasons("build did not run", relinked, CandidateStatus.NotBuilt, new StatusReason(BuildNotRun, new JsonObject { ["build"] = "node-interp-relinked-nojit", ["reason"] = Exited }));
        Assert.Equal(RequiredBuilds[Relinked], relinked.Builds.Select(b => b.Build));
        var notRun = relinked.Builds[1];
        Assert.Equal(PerBuildResult.NotRun, notRun.Result);
        Assert.Equal(Exited, notRun.Reason);
        Assert.Equal(new StreamCounts(0, 0), notRun.Streams);
        Assert.Equal(PerBuildResult.Match, relinked.Builds[0].Result);
        Assert.Equal(PerBuildResult.Match, relinked.Builds[2].Result);

        Assert.True(aot.Status == CandidateStatus.NotBuilt, $"aot is {aot.Status}, not NotBuilt: {Describe(aot.Reasons)}");
        var reason = Assert.Single(aot.Reasons);
        Assert.Equal(BuildNotRun, reason.Code);
        AssertDetailMembers("build did not run", reason);
        Assert.Equal("chromium-worker-aot", reason.Details["build"]!.GetValue<string>());
        var why = reason.Details["reason"]!.GetValue<string>();
        Assert.False(string.IsNullOrWhiteSpace(why), "the missing build's BuildNotRun gives no reason");
        Assert.Equal(RequiredBuilds[Aot], aot.Builds.Select(b => b.Build));
        Assert.Equal(PerBuildResult.Match, aot.Builds[0].Result);
        Assert.Equal(PerBuildResult.NotRun, aot.Builds[1].Result);
        Assert.Equal(why, aot.Builds[1].Reason);
        Assert.Equal(new StreamCounts(0, 0), aot.Builds[1].Streams);
    }

    /// <summary>
    /// contracts/selection-report.md#statuses ("except when the agreement phase was skipped because an earlier status already
    /// decided every mode: then each result is <c>NotRun</c> with the reason <c>skipped: &lt;status&gt; decides every mode</c>
    /// and adds no reason, so a LicenseBlocked or Failed candidate keeps its status (US2 scenario 10)"). Given a candidate
    /// LicenseBlocked in every mode by <c>copyleft-transitive</c> 1.2.3 (<c>GPL-3.0-only</c>) (<c>license-blocked</c>), or
    /// Failed in every mode by a server-side row, <c>ServerNotReproducible</c> on <c>flat-accel-30hz</c> step 3 from US1.9
    /// (<c>failed-server-side</c>), with no agreement or reset result because the run skipped its agreement phase, When each
    /// mode is decided, Then its status and reasons are exactly those it has when every required build matched (LicenseBlocked
    /// with that <c>LicenseNotAllowed</c>, or Failed with that <c>ServerNotReproducible</c>), with no <c>BuildNotRun</c>, and
    /// each of the mode's required builds is <c>NotRun</c> with the reason <c>skipped: LicenseBlocked decides every mode</c>
    /// (or <c>skipped: Failed decides every mode</c>) and no streams. Without the skip, the same missing results would each
    /// be a <c>BuildNotRun</c> and make every mode NotBuilt.
    /// </summary>
    [Theory]
    [MemberData(nameof(DecidedEarlier))]
    public void ASkippedAgreementPhaseAddsNoReason(string row)
    {
        CandidateBuilder Decided()
        {
            var builder = new CandidateBuilder();
            return row switch
            {
                "license-blocked" => builder.Blocked(ServerTarget, "copyleft-transitive", "1.2.3", "GPL-3.0-only"),
                "failed-server-side" => builder.FailCheck("US1.9", new CheckFailure { Reason = ServerNotReproducible, Stream = FlatAccel, Step = 3 }),
                _ => throw new ArgumentOutOfRangeException(nameof(row), row, "Unknown row."),
            };
        }

        var (status, reason) = row == "license-blocked"
            ? (CandidateStatus.LicenseBlocked, License("copyleft-transitive", "1.2.3", "GPL-3.0-only"))
            : (CandidateStatus.Failed, new StatusReason(ServerNotReproducible, new JsonObject { ["stream"] = FlatAccel, ["step"] = 3 }));
        var skipped = Decided().WithoutAgreement();
        skipped.SkippedPhases = SelectionPhases.Agreement;
        var skippedCandidate = skipped.Build();
        var matchedCandidate = Decided().Build();
        var unskippedCandidate = Decided().WithoutAgreement().Build();

        foreach (var mode in Modes)
        {
            var decided = StatusTable.Decide(skippedCandidate, mode);

            AssertReasons(row, decided, status, reason);
            AssertReasons(row + " (every build matched)", StatusTable.Decide(matchedCandidate, mode), status, reason);
            Assert.Equal(RequiredBuilds[mode], decided.Builds.Select(b => b.Build));
            Assert.All(decided.Builds, build =>
            {
                Assert.Equal(PerBuildResult.NotRun, build.Result);
                Assert.Equal($"skipped: {status} decides every mode", build.Reason);
                Assert.Equal(new StreamCounts(0, 0), build.Streams);
            });

            var unskipped = StatusTable.Decide(unskippedCandidate, mode);
            Assert.True(unskipped.Status == CandidateStatus.NotBuilt, $"{row} {mode}: without the skip the missing results leave it {unskipped.Status}, not NotBuilt: {Describe(unskipped.Reasons)}");
            Assert.Equal(
                RequiredBuilds[mode].Order(StringComparer.Ordinal),
                unskipped.Reasons.Where(r => r.Code == BuildNotRun).Select(r => r.Details["build"]!.GetValue<string>()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        }
    }

    // ---------------------------------------------------------------- the status inputs

    /// <summary>The fixture's identity line, <c>fixture fixture-1 &lt;fingerprint&gt;</c>, as <c>vehicles identity --engine fixture</c> prints it.</summary>
    private static string FixtureIdentity()
    {
        var identity = EngineCatalog.Identity(EngineCatalog.Fixture, RepoPaths.Root);
        return string.Create(CultureInfo.InvariantCulture, $"{EngineCatalog.Fixture} {identity.Release} {identity.Fingerprint:x16}");
    }

    /// <summary>
    /// The input's <c>expected.json</c>: per mode, in the file's order, its status and reasons, with
    /// <c>@fixture-identity</c> replaced by <paramref name="identity"/>.
    /// </summary>
    private static ExpectedMode[] ReadExpected(string input, string identity)
    {
        var text = RepoPaths.ReadAllText("simcore", "vehicles", "fixtures", "statuses", input, "expected.json");
        var root = Assert.IsType<JsonObject>(JsonNode.Parse(text));
        var statuses = Assert.IsType<JsonArray>(root["statuses"]);
        var modes = new List<ExpectedMode>();
        foreach (var node in statuses)
        {
            var entry = Assert.IsType<JsonObject>(node);
            var mode = entry["mode"]!.GetValue<string>();
            var statusText = entry["status"]!.GetValue<string>();
            Assert.True(
                Enum.TryParse<CandidateStatus>(statusText, ignoreCase: false, out var status) && status.ToString() == statusText,
                $"{input}/expected.json: {mode}'s status \"{statusText}\" is not one of FR-037's statuses");
            var reasons = Assert.IsType<JsonArray>(entry["reasons"]).Select(item =>
            {
                var reason = Assert.IsType<JsonObject>(item);
                var details = Assert.IsType<JsonObject>(WithIdentity(Assert.IsType<JsonObject>(reason["details"]), identity));
                return new StatusReason(reason["code"]!.GetValue<string>(), details);
            }).ToArray();
            modes.Add(new ExpectedMode(mode, status, reasons));
        }

        return [.. modes];
    }

    /// <summary>A copy of <paramref name="node"/> with every <c>@fixture-identity</c> in its strings replaced by <paramref name="identity"/>.</summary>
    private static JsonNode? WithIdentity(JsonNode? node, string identity) => node switch
    {
        JsonObject json => new JsonObject(json.Select(p => KeyValuePair.Create(p.Key, WithIdentity(p.Value, identity)))),
        JsonArray array => new JsonArray(array.Select(item => WithIdentity(item, identity)).ToArray()),
        JsonValue value when value.GetValueKind() == JsonValueKind.String =>
            JsonValue.Create(value.GetValue<string>().Replace(FixtureIdentityToken, identity, StringComparison.Ordinal)),
        _ => node?.DeepClone(),
    };

    /// <summary>The values the contract, the fault table or the input's own definition pins, per input.</summary>
    private static void AssertRowValues(string input, ExpectedMode[] expected, string identity)
    {
        var reasons = expected.SelectMany(m => m.Reasons.Select(r => (m.Mode, r.Details))).ToArray();
        switch (input)
        {
            case "fit-b":
                Assert.All(reasons, r => Assert.Equal("b", Text(r.Details, "criterion")));
                break;
            case "license-gpl-transitive":
                Assert.All(reasons, r =>
                {
                    Assert.Equal("GPL-3.0-only", Text(r.Details, "expression"));
                    Assert.False(string.IsNullOrEmpty(Text(r.Details, "component")), $"{input}: the reason names no component");
                    Assert.False(string.IsNullOrEmpty(Text(r.Details, "version")), $"{input}: the reason names no version");
                });
                break;
            case "overshoot-top-speed":
                Assert.All(reasons, r =>
                {
                    Assert.Equal("US1.1", Text(r.Details, "scenario"));
                    Assert.Equal(0.02, Number(r.Details, "bound"));
                    Assert.Equal(0.030, Number(r.Details, "measured"), 3);
                });
                break;
            case "stale-expected-hash":
                Assert.All(reasons, r =>
                {
                    Assert.Equal(FlatAccel, Text(r.Details, "stream"));
                    Assert.Equal(15u, Step(r.Details, "step"));
                });
                break;
            case "other-identity-stream":
                Assert.All(reasons, r =>
                {
                    Assert.Equal(FlatAccel, Text(r.Details, "stream"));
                    Assert.Equal("fixture fixture-1 0000000000000000", Text(r.Details, "found"));
                    Assert.Equal(identity, Text(r.Details, "expected"));
                });
                break;
            case "coverage-parked":
                Assert.All(reasons, r =>
                {
                    Assert.Equal("every vehicle travels at least 50 m", Text(r.Details, "condition"));
                    Assert.InRange(r.Details["seed"]!.GetValue<int>(), 1, 50);
                });
                break;
            case "non-finite-velocity":
                Assert.All(reasons, r =>
                {
                    Assert.Equal("NonFinite at vehicles[0].linearVelocity.y", Text(r.Details, "fault"));
                    Assert.False(string.IsNullOrEmpty(Text(r.Details, "stream")), $"{input}: the reason names no stream");
                });
                break;
            case "hidden-accumulator":
                Assert.All(reasons, r => Assert.True(
                    Step(r.Details, "firstDifferingStep") > Step(r.Details, "restartStep"),
                    $"{input}: the first differing step must follow the restart step: {r.Details.ToJsonString()}"));
                break;
            case "browser-perturb-step-15":
            case "browser-hidden-accumulator":
                foreach (var mode in expected)
                {
                    Assert.Equal(
                        RequiredBuilds[mode.Mode].Order(StringComparer.Ordinal).ToArray(),
                        mode.Reasons.Select(r => Text(r.Details, "build")).Order(StringComparer.Ordinal).ToArray());
                }

                Assert.All(reasons, r =>
                {
                    Assert.Equal(FlatAccel, Text(r.Details, "stream"));
                    if (input == "browser-perturb-step-15")
                    {
                        Assert.Equal(15u, Step(r.Details, "step"));
                        Assert.Equal([PositionX], r.Details["fields"]!.AsArray().Select(f => f!.GetValue<string>()));
                    }
                    else
                    {
                        Assert.Equal(15u, Step(r.Details, "restartStep"));
                        Assert.Equal(16u, Step(r.Details, "firstDifferingStep"));
                    }
                });
                break;
            case "build-failed":
            case "build-timed-out":
                Assert.All(reasons, r =>
                {
                    Assert.False(string.IsNullOrEmpty(Text(r.Details, "build")), $"{input}: the reason names no build");
                    Assert.False(string.IsNullOrEmpty(Text(r.Details, "step")), $"{input}: the reason names no step");
                    var lines = r.Details["lastLines"]!.AsArray();
                    Assert.InRange(lines.Count, 1, 50);
                    Assert.All(lines, line => Assert.Equal(JsonValueKind.String, line!.GetValueKind()));
                });
                break;
            case "mode-not-produced":
            case "build-not-run":
                Assert.All(reasons, r =>
                {
                    Assert.False(string.IsNullOrEmpty(Text(r.Details, "build")), $"{input}: the reason names no build");
                    Assert.False(string.IsNullOrEmpty(Text(r.Details, "reason")), $"{input}: the reason gives no reason");
                });
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// The candidate result that holds exactly the conditions of <paramref name="expected"/>'s reasons, with their values: a
    /// server-side reason once; a build outcome listed with the same details in every mode as a build every mode uses, else
    /// in its mode; an agreement, reset or unproduced-mode reason in its mode; everything else Qualified.
    /// </summary>
    private static CandidateResult FromExpected(string input, ExpectedMode[] expected)
    {
        var builder = new CandidateBuilder();
        var applied = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mode in expected)
        {
            foreach (var reason in mode.Reasons)
            {
                var d = reason.Details;
                var key = reason.Code + " " + Canonical(d);
                var everyMode = expected.All(m => m.Reasons.Any(r => r.Code == reason.Code && Canonical(r.Details) == Canonical(d)));
                var once = applied.Add(key);
                switch (reason.Code)
                {
                    case FitCheckFailed when once:
                        builder.FailCriterion(Text(d, "criterion"));
                        break;
                    case LicenseNotAllowed when once:
                        builder.Blocked(ServerTarget, Text(d, "component"), Text(d, "version"), d["expression"]?.GetValue<string>());
                        break;
                    case BehaviorCheckFailed when once:
                        builder.FailCheck(Text(d, "scenario"), new CheckFailure { Reason = reason.Code, Measured = Number(d, "measured"), Bound = Number(d, "bound") });
                        break;
                    case ServerNotReproducible when once:
                        builder.FailCheck("US1.8", new CheckFailure { Reason = reason.Code, Stream = Text(d, "stream"), Step = Step(d, "step") });
                        break;
                    case ResetNotEquivalent when once:
                        builder.FailCheck("US1.10", new CheckFailure { Reason = reason.Code, Stream = Text(d, "stream"), RestartStep = Step(d, "restartStep"), Step = Step(d, "firstDifferingStep") });
                        break;
                    case RejectionNotNeutral when once:
                        builder.FailCheck("US1.11", new CheckFailure { Reason = reason.Code, Stream = Text(d, "stream"), Step = Step(d, "step") });
                        break;
                    case TakesLock when once:
                        builder.TakeLock(Text(d, "function"));
                        break;
                    case StepFaulted when once:
                        builder.FailCoverage(new CheckFailure { Reason = reason.Code, Stream = Text(d, "stream"), Step = Step(d, "step"), Fault = Text(d, "fault") });
                        break;
                    case StreamNotComparable when once:
                        builder.FailCheck("US1.1", new CheckFailure
                        {
                            Reason = reason.Code,
                            Stream = Text(d, "stream"),
                            Condition = $"engine {Text(d, "found")} in the stream; this build is {Text(d, "expected")}",
                        });
                        break;
                    case CoverageNotMet when once:
                        builder.FailCoverage(new CheckFailure { Reason = reason.Code, Seed = d["seed"]!.GetValue<int>(), Condition = Text(d, "condition") });
                        break;
                    case BuildFailed or BuildTimedOut:
                        var kind = reason.Code == BuildFailed ? BuildOutcomeKind.BuildFailed : BuildOutcomeKind.BuildTimedOut;
                        var lastLines = d["lastLines"]!.AsArray().Select(l => l!.GetValue<string>()).ToArray();
                        if (!everyMode || once)
                        {
                            var build = Text(d, "build");
                            builder.Outcome(new BuildOutcome
                            {
                                Build = build,
                                Target = everyMode ? (build == ServerTarget ? ServerTarget : BrowserModule) : BrowserHost,
                                Mode = everyMode ? null : mode.Mode,
                                Outcome = kind,
                                Step = Text(d, "step"),
                                LastLines = lastLines,
                            });
                        }

                        break;
                    case ModeNotProduced:
                        builder.Unproduced(mode.Mode, Text(d, "build"), Text(d, "reason"));
                        break;
                    case BuildNotRun:
                        var notRun = Text(d, "build");
                        if (RequiredBuilds[mode.Mode].Contains(notRun, StringComparer.Ordinal))
                        {
                            builder.Agreement(mode.Mode, notRun, PerBuildResult.NotRun, reason: Text(d, "reason"));
                        }
                        else if (!everyMode || once)
                        {
                            builder.Outcome(new BuildOutcome
                            {
                                Build = notRun,
                                Target = everyMode ? (notRun == ServerTarget ? ServerTarget : BrowserModule) : BrowserHost,
                                Mode = everyMode ? null : mode.Mode,
                                Outcome = BuildOutcomeKind.BuildNotRun,
                                Reason = Text(d, "reason"),
                            });
                        }

                        break;
                    case RecordDiverged:
                        builder.Agreement(
                            mode.Mode,
                            Text(d, "build"),
                            PerBuildResult.Diverged,
                            divergence: new RecordDivergence(Text(d, "stream"), Step(d, "step"), [.. d["fields"]!.AsArray().Select(f => f!.GetValue<string>())]));
                        break;
                    case ResetDiverged:
                        builder.Reset(mode.Mode, Text(d, "build"), new ResetDivergence(Text(d, "stream"), Step(d, "restartStep"), Step(d, "firstDifferingStep")));
                        break;
                    default:
                        Assert.True(
                            DetailMembers.ContainsKey(reason.Code) && !once,
                            $"{input}: {reason.Code} is not a reason code of FR-037's table");
                        break;
                }
            }
        }

        return builder.Build();
    }

    // ---------------------------------------------------------------- expectations

    /// <summary><c>LicenseNotAllowed</c> <c>{component, version, expression}</c>.</summary>
    private static StatusReason License(string component, string version, string expression) =>
        new(LicenseNotAllowed, new JsonObject { ["component"] = component, ["version"] = version, ["expression"] = expression });

    /// <summary><c>RecordDiverged</c> <c>{build, stream, step, fields}</c> with one field.</summary>
    private static StatusReason Record(string build, string stream, uint step, string field) =>
        new(RecordDiverged, new JsonObject { ["build"] = build, ["stream"] = stream, ["step"] = step, ["fields"] = new JsonArray(field) });

    /// <summary><c>ResetDiverged</c> <c>{build, stream, restartStep, firstDifferingStep}</c>.</summary>
    private static StatusReason ResetReason(string build, string stream, uint restartStep, uint firstDifferingStep) =>
        new(ResetDiverged, new JsonObject { ["build"] = build, ["stream"] = stream, ["restartStep"] = restartStep, ["firstDifferingStep"] = firstDifferingStep });

    /// <summary><c>BuildFailed</c> or <c>BuildTimedOut</c> <c>{build, step, lastLines}</c>.</summary>
    private static StatusReason BuildReason(string code, string build, string step, string[] lastLines) =>
        new(code, new JsonObject { ["build"] = build, ["step"] = step, ["lastLines"] = new JsonArray(lastLines.Select(l => (JsonNode?)JsonValue.Create(l)).ToArray()) });

    /// <summary>The Chromium build that each mode requires.</summary>
    private static string Chromium(string mode) => RequiredBuilds[mode][^1];

    /// <summary>
    /// <paramref name="actual"/> is <paramref name="status"/> with exactly <paramref name="reasons"/>, in that order, each
    /// with exactly its code's detail members and these values.
    /// </summary>
    private static void AssertReasons(string what, ModeStatus actual, CandidateStatus status, params StatusReason[] reasons)
    {
        Assert.True(
            actual.Status == status,
            $"{what} {actual.Mode}: StatusTable.Decide gives {actual.Status} {Describe(actual.Reasons)}, not {status} {Describe(reasons)}");
        Assert.True(
            actual.Reasons.Count == reasons.Length && actual.Reasons.Zip(reasons).All(p => p.First.Code == p.Second.Code && Same(p.First.Details, p.Second.Details)),
            $"{what} {actual.Mode}: StatusTable.Decide gives the reasons {Describe(actual.Reasons)}, not {Describe(reasons)}");
        Assert.All(actual.Reasons, reason => AssertDetailMembers(what, reason));
    }

    /// <summary>The reason's details have exactly its code's members (contracts/selection-report.md, reason details).</summary>
    private static void AssertDetailMembers(string what, StatusReason reason)
    {
        Assert.True(DetailMembers.TryGetValue(reason.Code, out var members), $"{what}: {reason.Code} is not a reason code of FR-037's table");
        Assert.True(
            members.Order(StringComparer.Ordinal).SequenceEqual(reason.Details.Select(p => p.Key).Order(StringComparer.Ordinal), StringComparer.Ordinal),
            $"{what}: {Describe([reason])} does not have exactly the details {string.Join(", ", members)}");
    }

    /// <summary>The same reasons, in any order within one code.</summary>
    private static bool SameReasons(IReadOnlyList<StatusReason> left, IReadOnlyList<StatusReason> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        var unmatched = right.ToList();
        foreach (var reason in left)
        {
            var match = unmatched.FindIndex(other => other.Code == reason.Code && Same(other.Details, reason.Details));
            if (match < 0)
            {
                return false;
            }

            unmatched.RemoveAt(match);
        }

        return true;
    }

    /// <summary>Equal JSON values: the same members in any order, numbers by value.</summary>
    private static bool Same(JsonNode? left, JsonNode? right)
    {
        using var a = JsonDocument.Parse(left?.ToJsonString() ?? "null");
        using var b = JsonDocument.Parse(right?.ToJsonString() ?? "null");
        return JsonElement.DeepEquals(a.RootElement, b.RootElement);
    }

    /// <summary><paramref name="node"/> as JSON text with every object's members in ordinal order.</summary>
    private static string Canonical(JsonNode? node) => Sorted(node)?.ToJsonString() ?? "null";

    private static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject json => new JsonObject(json.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, Sorted(p.Value)))),
        JsonArray array => new JsonArray(array.Select(Sorted).ToArray()),
        _ => node?.DeepClone(),
    };

    private static string Text(JsonObject details, string member) => details[member]?.GetValue<string>() ?? string.Empty;

    private static double Number(JsonObject details, string member) => details[member]!.GetValue<double>();

    private static uint Step(JsonObject details, string member) => details[member]!.GetValue<uint>();

    /// <summary>Reasons as <c>code {details}</c>, joined by <c>; </c>, for failure messages.</summary>
    private static string Describe(IEnumerable<StatusReason> reasons)
    {
        var text = string.Join("; ", reasons.Select(r => $"{r.Code} {r.Details.ToJsonString()}"));
        return text.Length == 0 ? "(no reason)" : text;
    }

    /// <summary>One mode of an input's <c>expected.json</c>.</summary>
    private sealed record ExpectedMode(string Mode, CandidateStatus Status, IReadOnlyList<StatusReason> Reasons);

    /// <summary>
    /// A candidate result of the fixture engine that is Qualified in every mode until a condition is added: every check of
    /// US1 scenarios 1 to 12 and the coverage check passing, the server build and each mode's browser host built, both
    /// license targets passing, and every required build of every mode matching, in its records over 14 named and 50
    /// generated streams and in its reset results.
    /// </summary>
    private sealed class CandidateBuilder
    {
        /// <summary>The scenarios and the stream each reads its values from (contracts/selection-report.md, Check values).</summary>
        private static readonly (string Scenario, string Stream)[] CheckStreams =
        [
            ("US1.1", "flat-accel-30hz"), ("US1.2", "brake-to-stop"), ("US1.3", "turning-circle"), ("US1.4", "rolling-terrain"),
            ("US1.5", "ramp-jump"), ("US1.6", "collide-head-on"), ("US1.7", "thin-wall"), ("US1.8", "flat-accel-30hz"),
            ("US1.9", "flat-accel-30hz"), ("US1.10", "flat-accel-30hz"), ("US1.11", "rejected-commands"), ("US1.12", "steady-8"),
        ];

        private readonly List<CheckResult> _checks;
        private readonly List<CheckResult> _additional = [Pass("coverage", "vseed-001")];
        private readonly List<string> _criteria = [];
        private readonly List<string> _locks = [];
        private readonly List<BuildOutcome> _outcomes;
        private readonly List<UnproducedMode> _unproduced = [];
        private readonly Dictionary<string, List<(string Name, string Version, string? Expression)>> _blocked = new(StringComparer.Ordinal)
        {
            [ServerTarget] = [],
            [BrowserTarget] = [],
        };

        private readonly List<BuildResult> _agreement;
        private readonly List<ResetResult> _reset;

        public CandidateBuilder()
        {
            _checks = [.. CheckStreams.Select(c => Pass(c.Scenario, c.Stream))];
            _outcomes =
            [
                new BuildOutcome { Build = ServerTarget, Target = ServerTarget, Mode = null, Outcome = BuildOutcomeKind.Built, Seconds = 30.0 },
                .. Modes.Select(mode => new BuildOutcome { Build = BrowserHost, Target = BrowserHost, Mode = mode, Outcome = BuildOutcomeKind.Built, Seconds = 60.0 }),
            ];
            _agreement =
            [
                .. Modes.SelectMany(mode => RequiredBuilds[mode].Select(build => new BuildResult
                {
                    Mode = mode,
                    Build = build,
                    Result = PerBuildResult.Match,
                    Streams = new StreamCounts(14, 50),
                })),
            ];
            _reset =
            [
                .. Modes.SelectMany(mode => RequiredBuilds[mode].Select(build => new ResetResult { Mode = mode, Build = build, Result = PerBuildResult.Match })),
            ];
        }

        /// <summary>The phases the run skipped.</summary>
        public SelectionPhases SkippedPhases { get; set; }

        /// <summary><paramref name="scenario"/>'s check fails with <paramref name="failure"/>; a second failure of one check is another check result.</summary>
        public CandidateBuilder FailCheck(string scenario, CheckFailure failure)
        {
            var index = _checks.FindIndex(c => c.Scenario == scenario);
            Assert.True(index >= 0, $"{scenario} is not a check of US1 scenarios 1 to 12");
            var failed = Fail(scenario, failure.Stream ?? _checks[index].Stream, failure);
            if (_checks[index].Verdict == CheckVerdict.Pass)
            {
                _checks[index] = failed;
            }
            else
            {
                _additional.Add(failed);
            }

            return this;
        }

        /// <summary>The coverage check of the generated streams fails with <paramref name="failure"/>.</summary>
        public CandidateBuilder FailCoverage(CheckFailure failure)
        {
            var failed = Fail("coverage", failure.Stream ?? "vseed-001", failure);
            if (_additional[0].Verdict == CheckVerdict.Pass)
            {
                _additional[0] = failed;
            }
            else
            {
                _additional.Add(failed);
            }

            return this;
        }

        /// <summary>The lock test counted a lock at <paramref name="function"/>, <c>&lt;member&gt; in &lt;method&gt;</c>.</summary>
        public CandidateBuilder TakeLock(string function)
        {
            _locks.Add(function);
            return this;
        }

        /// <summary>Rapier's fit check failed <paramref name="criterion"/>.</summary>
        public CandidateBuilder FailCriterion(string criterion)
        {
            _criteria.Add(criterion);
            return this;
        }

        /// <summary><paramref name="target"/>'s license scan blocks the component.</summary>
        public CandidateBuilder Blocked(string target, string name, string version, string? expression)
        {
            _blocked[target].Add((name, version, expression));
            return this;
        }

        /// <summary>The build outcome, in place of the one of the same target and mode.</summary>
        public CandidateBuilder Outcome(BuildOutcome outcome)
        {
            _outcomes.RemoveAll(o => o.Target == outcome.Target && o.Mode == outcome.Mode);
            _outcomes.Add(outcome);
            return this;
        }

        /// <summary>The toolchain did not produce <paramref name="mode"/>; its browser host has no outcome.</summary>
        public CandidateBuilder Unproduced(string mode, string build, string reason)
        {
            _outcomes.RemoveAll(o => o.Target == BrowserHost && o.Mode == mode);
            _unproduced.Add(new UnproducedMode(mode, build, reason));
            return this;
        }

        /// <summary><paramref name="build"/>'s agreement result in <paramref name="mode"/>, in place of its match.</summary>
        public CandidateBuilder Agreement(string mode, string build, PerBuildResult result, string? reason = null, RecordDivergence? divergence = null)
        {
            Assert.True(RequiredBuilds[mode].Contains(build, StringComparer.Ordinal), $"{build} is not a required build of {mode}");
            var index = _agreement.FindIndex(r => r.Mode == mode && r.Build == build);
            var entry = new BuildResult
            {
                Mode = mode,
                Build = build,
                Result = result,
                Reason = reason,
                Divergence = divergence,
                Streams = result == PerBuildResult.NotRun ? new StreamCounts(0, 0) : new StreamCounts(14, 50),
            };
            if (index >= 0)
            {
                _agreement[index] = entry;
            }
            else
            {
                _agreement.Add(entry);
            }

            return this;
        }

        /// <summary><paramref name="build"/> has no result of its records in <paramref name="mode"/> (its reset result stays).</summary>
        public CandidateBuilder RemoveAgreement(string mode, string build)
        {
            _agreement.RemoveAll(r => r.Mode == mode && r.Build == build);
            return this;
        }

        /// <summary><paramref name="build"/>, reloaded with the server's state in <paramref name="mode"/>, differed.</summary>
        public CandidateBuilder Reset(string mode, string build, ResetDivergence divergence)
        {
            Assert.True(RequiredBuilds[mode].Contains(build, StringComparer.Ordinal), $"{build} is not a required build of {mode}");
            var index = _reset.FindIndex(r => r.Mode == mode && r.Build == build);
            _reset[index] = new ResetResult { Mode = mode, Build = build, Result = PerBuildResult.Diverged, Divergence = divergence };
            return this;
        }

        /// <summary>No agreement or reset result in any mode.</summary>
        public CandidateBuilder WithoutAgreement()
        {
            _agreement.Clear();
            _reset.Clear();
            return this;
        }

        /// <summary>The candidate result.</summary>
        public CandidateResult Build()
        {
            var checks = _checks.ToArray();
            LockCountResult? counted = null;
            if (_locks.Count > 0)
            {
                var sites = _locks.Select(function =>
                {
                    var split = function.IndexOf(" in ", StringComparison.Ordinal);
                    return split < 0 ? new LockSite(function, string.Empty) : new LockSite(function[..split], function[(split + 4)..]);
                }).ToArray();
                counted = LockCountResult.FromCounts(EngineCatalog.Fixture, "steady-8", 300, 1000, 0, sites, [.. sites.Select(_ => 1000L)]);
                checks[^1] = new CheckResult
                {
                    Scenario = "US1.12",
                    Stream = "steady-8",
                    Verdict = CheckVerdict.Fail,
                    Measured = CheckValues.Of(("lockCalls", 1000.0 * sites.Length)),
                    Bounds = CheckValues.Of(("maxLockCalls", 0.0)),
                    Failure = new CheckFailure { Reason = TakesLock, Measured = 1000.0 * sites.Length, Bound = 0.0, Function = _locks[0] },
                };
            }

            return new CandidateResult
            {
                Candidate = EngineCatalog.Fixture,
                Engine = EngineCatalog.Fixture,
                Checks = checks,
                AdditionalChecks = [.. _additional],
                Lock = counted,
                FailedCriteria = [.. _criteria],
                Builds = [.. _outcomes],
                UnproducedModes = [.. _unproduced],
                License = new Dictionary<string, LicenseResult>(StringComparer.Ordinal)
                {
                    [ServerTarget] = LicenseOf(ServerTarget, _blocked[ServerTarget]),
                    [BrowserTarget] = LicenseOf(BrowserTarget, _blocked[BrowserTarget]),
                },
                Agreement = [.. _agreement],
                Reset = [.. _reset],
                SkippedPhases = SkippedPhases,
            };
        }

        /// <summary>
        /// The classifier's result for <paramref name="target"/>'s inventory: one MIT crate, and each blocked component as a
        /// crate with its expression, classified with no boundary.
        /// </summary>
        private static LicenseResult LicenseOf(string target, List<(string Name, string Version, string? Expression)> blocked)
        {
            var components = new JsonArray();
            foreach (var (name, version, expression) in blocked.Append((Name: "fixture-allowed", Version: "1.0.0", Expression: (string?)"MIT")).OrderBy(c => c.Name, StringComparer.Ordinal))
            {
                components.Add(new JsonObject
                {
                    ["basis"] = "cargo-license",
                    ["ecosystem"] = "cargo",
                    ["expression"] = expression,
                    ["name"] = name,
                    ["origin"] = $"<cargo>/{name}-{version}/Cargo.toml",
                    ["version"] = version,
                });
            }

            var inventory = new JsonObject
            {
                ["candidate"] = EngineCatalog.Fixture,
                ["components"] = components,
                ["formatVersion"] = 1,
                ["target"] = target,
            };
            return LicenseClassifier.Classify(Inventory.Parse(inventory.ToJsonString() + "\n"), Boundary.Empty);
        }

        private static CheckResult Pass(string scenario, string stream) =>
            new() { Scenario = scenario, Stream = stream, Verdict = CheckVerdict.Pass };

        private static CheckResult Fail(string scenario, string? stream, CheckFailure failure) =>
            new() { Scenario = scenario, Stream = stream, Verdict = CheckVerdict.Fail, Failure = failure };
    }
}
