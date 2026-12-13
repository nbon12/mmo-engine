using System.Text.Json;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Fixture;
using MmoEngine.SimCore.Vehicles.Selection.Config;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Server.Checks;
using MmoEngine.SimCore.Vehicles.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Fixture;

/// <summary>
/// The fixture engine's fault table (FR-035; specs/016-vehicle-physics-selection/data-model.md, Fixture engine and
/// fault table; research R22; tasks.md T062, T073) and US1 scenario 13: "Given the fixture engine with one fault
/// from its fault table (FR-035), for example a drive force that overshoots the top speed by 3%, When the checks
/// run through the selection's harness, Then [...] Its reason gives the code for the check the fault targets, that
/// check's scenario and the measured value. For the overshoot the reason is <c>BehaviorCheckFailed</c>, US1
/// scenario 1, 3.0%. Every other check passes [...]." Each fault is designed to miss exactly its target, so with
/// one fault exactly one check fails, with the row's reason code and detail, and every other check passes.
/// </summary>
/// <remarks>
/// <para>
/// The committed table, <c>simcore/vehicles/fixtures/fault-table.json</c>, has the shape data-model.md defines under
/// the table (tasks.md T073 commits it): an object with exactly <c>formatVersion</c> (1) and <c>faults</c>, an array with one object per fault in
/// data-model.md's order, each with exactly the members <c>code</c>, <c>kind</c> (<c>model</c> for a fault of the
/// fixture's model, the two browser faults included, or <c>input</c> for a committed input or a declared stream
/// mutation), <c>identityPreserving</c>, <c>targets</c> (the check of US1 scenarios 1 to 11 it targets,
/// <c>US1.1</c> to <c>US1.11</c>, or else the reason code of the FR-037 status row it exists for, such as
/// <c>StepFaulted</c>), <c>status</c>, <c>reason</c> (the FR-037 reason code) and <c>detail</c> (data-model.md's
/// expected detail, as text). The table's US2.4, US2.9, US2.10 and US6.2 trace entries name the scenarios that use a
/// row and are not stored. <see cref="TheTableHasOneFaultPerCheckAndStatusRow"/> holds the file to data-model.md's
/// rows in that shape (<see cref="ExpectedTable"/>).
/// </para>
/// <para>
/// The checks are <c>VehicleChecks.Run</c>'s (<c>MmoEngine.SimCore.Vehicles.Server.Checks</c>, with the signature
/// <c>StreamsVerifyEngineTests</c> settles and the <c>CheckResult</c> of the check tests): US1 scenarios 1 to 11
/// and, once T092 wires it in, the coverage check of the generated streams. US1 scenario 12, the lock test, takes
/// no part: no fault of a model under the analyzer can take a lock, so the table has no <c>TakesLock</c> row
/// (data-model.md). A model fault enters the fixture's identity, so a faulted run reads streams recorded with the
/// same fault (contracts/vehicles-cli.md, Faults): the row's streams are recorded with <c>simcore streams record
/// --engine fixture --fault &lt;code&gt; --all --reason "…" --out &lt;temp&gt;</c> in a child process from the
/// repository root, and <c>VehicleChecks.Run</c> runs with that fault over them. The input row
/// <c>stale-expected-hash</c> is built at test time, never committed: the fixture's committed streams copied into a
/// temporary directory, <c>flat-accel-30hz</c>'s step 15 expected full hash flipped in its lowest bit by
/// <see cref="VehicleStreamBytes.WithExpectedHash"/>, checked with no fault.
/// </para>
/// <para>
/// The failure's details are those of the reason (contracts/selection-report.md, reason details), carried by the
/// check tests' <c>CheckFailure</c> (<c>Reason</c>, <c>Measured</c>, <c>Bound</c>, <c>Step</c>, <c>Stream</c>,
/// <c>RestartStep</c>, <c>Condition</c>), with two additions settled here: <c>Fault</c>, for <c>StepFaulted</c>
/// <c>{stream, step, fault}</c>, the fault as the runner's <c>StepFaultException</c> and the selection report's
/// <c>fault</c> detail write it, <c>&lt;StepFaultCode&gt; at &lt;field path&gt;</c> (<c>Stream</c> and <c>Step</c> name
/// the faulted stream and step); and <c>Seed</c>, an <c>int?</c>, for <c>CoverageNotMet</c> <c>{seed,
/// condition}</c>. The two
/// <c>StepFaulted</c> rows and <c>coverage-parked</c> target status rows, not a scenario, so their failing check
/// is not named: the assertion is that exactly one check fails, with the reason and detail. A step fault in a
/// named stream would fail every check that steps that stream and stop its recording, so those faults act only
/// where no check of US1 scenarios 1 to 11 steps, in the generated streams (data-model.md, the
/// <c>coverage-parked</c> row: "vehicles never move in generated streams").
/// </para>
/// <para>
/// Each row runs on the shortest committed stream that reaches its target check (tasks.md T133a; plan.md, T133a, round
/// 1's second cut), where the checks over every stream run: US1.8's two child <c>streams verify</c> runs read a temporary
/// folder holding only the row's stream (<see cref="ReproducibilityCheck"/>), and US1.10 restarts at every window start
/// of that stream (<see cref="ServerResetCheck"/>), as the full check does at every window start of each of the 14. The
/// nine checks that read fixed streams, US1 scenarios 1 to 7, 9 and 11, keep their streams, and the coverage check keeps
/// all 50 seeds, through <c>VehicleChecks.Run</c> (<see cref="FolderChecks"/>). The assertions hold over the union of the
/// eleven checks and the coverage check, exactly as over one <c>VehicleChecks.Run</c> of the whole catalog.
/// </para>
/// </remarks>
public sealed class FaultTableTests
{
    private const string Engine = EngineCatalog.Fixture;
    private const string Model = "model";
    private const string Input = "input";
    private const string StaleExpectedHash = "stale-expected-hash";

    /// <summary>The stream and step the <c>stale-expected-hash</c> input changes.</summary>
    private const string StaleStream = "flat-accel-30hz";
    private const uint StaleStep = 15;

    /// <summary>The members of every row of the table, in order.</summary>
    private static readonly string[] RowMembers = ["code", "kind", "identityPreserving", "targets", "status", "reason", "detail"];

    /// <summary>
    /// The fault table of data-model.md, Fixture engine and fault table, row for row in the committed file's shape
    /// that section defines (<c>targets</c> the US1 check or else the FR-037 reason code, the grouped <c>build-*</c> and
    /// <c>fit-*</c> rows one row per code): one fault per check of US1
    /// scenarios 1 to 11 and one per FR-037 status row a vehicle model can cause (<c>StepFaulted</c>'s non-finite and
    /// out-of-bounds halves, <c>CoverageNotMet</c>, <c>RecordDiverged</c>, <c>ResetDiverged</c>), then the input rows
    /// for the status rows no deterministic model under the analyzer can cause, <c>fit-*</c> as one row per criterion a
    /// to f.
    /// </summary>
    private static readonly FaultRow[] ExpectedTable =
    [
        new("overshoot-top-speed", Model, false, "US1.1", "Failed", "BehaviorCheckFailed", "US1 scenario 1, overshoot 3.0%"),
        new("weak-brake", Model, false, "US1.2", "Failed", "BehaviorCheckFailed", "US1 scenario 2, distance above 120%"),
        new("under-steer", Model, false, "US1.3", "Failed", "BehaviorCheckFailed", "US1 scenario 3, radius error above 35%"),
        new("sinks-on-slopes", Model, false, "US1.4", "Failed", "BehaviorCheckFailed", "US1 scenario 4, penetration above the tolerance"),
        new("sticks-to-ramp", Model, false, "US1.5", "Failed", "BehaviorCheckFailed", "US1 scenario 5, no airborne phase"),
        new("vehicles-pass-through", Model, false, "US1.6", "Failed", "BehaviorCheckFailed", "US1 scenario 6, penetration above the tolerance"),
        new("no-continuous-collision", Model, false, "US1.7", "Failed", "BehaviorCheckFailed", "US1 scenario 7, past the far face"),
        new("stale-expected-hash", Input, false, "US1.8", "Failed", "ServerNotReproducible", "the stream and step"),
        new("state-survives-reload", Model, false, "US1.9", "Failed", "ServerNotReproducible", "the stream and step of the second run"),
        new("hidden-accumulator", Model, false, "US1.10", "Failed", "ResetNotEquivalent", "the stream, restart step and first differing step"),
        new("rejected-command-applied", Model, false, "US1.11", "Failed", "RejectionNotNeutral", "the stream and step"),
        new("non-finite-velocity", Model, false, "StepFaulted", "Failed", "StepFaulted", "NonFinite at vehicles[0].linearVelocity.y"),
        new("drives-out-of-bounds", Model, false, "StepFaulted", "Failed", "StepFaulted", "VehicleOutOfBounds at vehicles[0].position.x"),
        new("coverage-parked", Model, false, "CoverageNotMet", "Failed", "CoverageNotMet", "the seed and condition"),
        new("browser-perturb-step-15", Model, true, "RecordDiverged", "Diverged", "RecordDiverged", "the stream, step 15, the build, vehicles[0].position.x"),
        new("browser-hidden-accumulator", Model, true, "ResetDiverged", "Diverged", "ResetDiverged", "the build, the stream, restart step 15 and first differing step 16"),
        new("other-identity-stream", Input, false, "StreamNotComparable", "Failed", "StreamNotComparable", "the stream and both identities"),
        new("build-failed", Input, false, "BuildFailed", "NotBuilt", "BuildFailed", "the matching code, the build and the reason"),
        new("build-timed-out", Input, false, "BuildTimedOut", "NotBuilt", "BuildTimedOut", "the matching code, the build and the reason"),
        new("mode-not-produced", Input, false, "ModeNotProduced", "NotBuilt", "ModeNotProduced", "the matching code, the build and the reason"),
        new("build-not-run", Input, false, "BuildNotRun", "NotBuilt", "BuildNotRun", "the matching code, the build and the reason"),
        new("license-gpl-transitive", Input, false, "LicenseNotAllowed", "LicenseBlocked", "LicenseNotAllowed", "the component and GPL-3.0-only"),
        new("fit-a", Input, false, "FitCheckFailed", "NotTested", "FitCheckFailed", "that criterion"),
        new("fit-b", Input, false, "FitCheckFailed", "NotTested", "FitCheckFailed", "that criterion"),
        new("fit-c", Input, false, "FitCheckFailed", "NotTested", "FitCheckFailed", "that criterion"),
        new("fit-d", Input, false, "FitCheckFailed", "NotTested", "FitCheckFailed", "that criterion"),
        new("fit-e", Input, false, "FitCheckFailed", "NotTested", "FitCheckFailed", "that criterion"),
        new("fit-f", Input, false, "FitCheckFailed", "NotTested", "FitCheckFailed", "that criterion"),
    ];

    /// <summary>The 14 named streams the fixture's folder commits (data-model.md, Vehicle scenarios).</summary>
    private static readonly string[] NamedStreams =
    [
        "flat-accel-20hz",
        "flat-accel-30hz",
        "flat-accel-60hz",
        "brake-to-stop",
        "turning-circle",
        "rolling-terrain",
        "ramp-jump",
        "collide-head-on",
        "collide-side",
        "collide-rear",
        "pile-up",
        "thin-wall",
        "rejected-commands",
        "characters-and-vehicles",
    ];

    private static readonly string[] FlatAcceleration = ["flat-accel-20hz", "flat-accel-30hz", "flat-accel-60hz"];

    /// <summary>
    /// The checks <see cref="EachFaultFailsExactlyItsTargetCheck"/> runs through <c>VehicleChecks.Run</c> over the row's
    /// folder: every check of US1 scenarios 1 to 11 that reads fixed streams (all but US1.8 and US1.10, which read every
    /// stream and run on the row's stream instead, <see cref="RowStreams"/>), in scenario order, and the coverage check.
    /// </summary>
    private static readonly string[] FolderChecks =
    [
        .. VehicleChecks.Scenarios.Where(scenario => scenario is not (ReproducibilityCheck.Scenario or ServerResetCheck.Scenario)),
        CoverageCheck.Scenario,
    ];

    /// <summary>
    /// The committed stream each row's US1.8 and US1.10 run on (tasks.md T133a): the shortest committed stream that reaches
    /// the row's target check, by its steps. For a check of US1 scenarios 1 to 7, 9 and 11, the shortest stream that check
    /// reads, the first in its order on a tie: <c>flat-accel-20hz</c> (200 steps) for US1.1 and US1.9, the first of US1.6's
    /// four 150-step streams, and the only stream of each other check. For US1.8, the stream whose expected hash the input
    /// row makes stale. For US1.10, the shortest stream whose reset check <c>hidden-accumulator</c> fails, found by running
    /// the check on each of the 14 with the fault: <c>thin-wall</c> (90 steps), since <c>rejected-commands</c> (60 steps at
    /// 30 Hz) ends at 2 s, before the accumulator's 2 s are passed. For the rows whose fault acts only in the generated
    /// streams, which no committed stream reaches, the shortest committed stream, <c>rejected-commands</c>.
    /// </summary>
    private static readonly Dictionary<string, string> RowStreams = new(StringComparer.Ordinal)
    {
        ["overshoot-top-speed"] = "flat-accel-20hz",
        ["weak-brake"] = "brake-to-stop",
        ["under-steer"] = "turning-circle",
        ["sinks-on-slopes"] = "rolling-terrain",
        ["sticks-to-ramp"] = "ramp-jump",
        ["vehicles-pass-through"] = "collide-head-on",
        ["no-continuous-collision"] = "thin-wall",
        [StaleExpectedHash] = StaleStream,
        ["state-survives-reload"] = "flat-accel-20hz",
        ["hidden-accumulator"] = "thin-wall",
        ["rejected-command-applied"] = "rejected-commands",
        ["non-finite-velocity"] = "rejected-commands",
        ["drives-out-of-bounds"] = "rejected-commands",
        ["coverage-parked"] = "rejected-commands",
    };

    /// <summary>The committed fault table, read once.</summary>
    private static readonly Lazy<IReadOnlyList<FaultRow>> Table = new(ReadTable);

    /// <summary>The committed <c>simcore/vehicles/selection.json</c>, checked.</summary>
    private static readonly Lazy<SelectionConfig> Thresholds = new(LoadSelection);

    /// <summary>The committed vehicle placeholders, compiled at 30 Hz: the contact tolerance the bounds name.</summary>
    private static readonly Lazy<CompiledVehicleConfig> Vehicles = new(() => Compile(30));

    /// <summary>The content's collision worlds, every <c>*.mmcd</c> in ordinal name order as <c>VehicleChecks.Run</c> reads them, each opened read-only.</summary>
    private static readonly Lazy<IReadOnlyList<CollisionWorld>> Worlds = new(ReadWorlds);

    /// <summary>
    /// The rows of <see cref="EachFaultFailsExactlyItsTargetCheck"/>: every row of the table that targets US1.1 to
    /// US1.11, <c>StepFaulted</c> or <c>CoverageNotMet</c>, in table order. <see cref="TheTableHasOneFaultPerCheckAndStatusRow"/>
    /// holds the committed table to these rows.
    /// </summary>
    public static TheoryData<string> Faults => [.. ExpectedTable.Where(IsChecked).Select(row => row.Code)];

    /// <summary>The committed vehicle content: <c>simcore/vehicles/content</c>.</summary>
    private static string Content => RepoPaths.Combine("simcore", "vehicles", "content");

    /// <summary>
    /// US1 scenario 13 for each fault aimed at a check or a check-side status row: Given the fixture engine with the
    /// row's fault (a model fault, its streams recorded with the same <c>--fault</c>; or, for
    /// <c>stale-expected-hash</c>, the committed streams with <c>flat-accel-30hz</c>'s step 15 expected hash
    /// flipped), When every check runs through <c>VehicleChecks.Run</c>, Then exactly one check fails, with the row's
    /// reason code and detail: <c>overshoot-top-speed</c> fails US1.1 <c>BehaviorCheckFailed</c> with the measured
    /// overshoot 3.0% to one decimal place against 0.02; <c>weak-brake</c>, <c>under-steer</c>,
    /// <c>sinks-on-slopes</c>, <c>sticks-to-ramp</c>, <c>vehicles-pass-through</c> and
    /// <c>no-continuous-collision</c> fail US1.2 to US1.7 with the clause the table names;
    /// <c>stale-expected-hash</c> fails US1.8 <c>ServerNotReproducible</c> at <c>flat-accel-30hz</c> step 15;
    /// <c>state-survives-reload</c> fails US1.9 <c>ServerNotReproducible</c> naming a flat-acceleration stream and
    /// the step; <c>hidden-accumulator</c> fails US1.10 <c>ResetNotEquivalent</c> naming the stream, the restart
    /// step and a later first differing step; <c>rejected-command-applied</c> fails US1.11
    /// <c>RejectionNotNeutral</c> at a step of <c>rejected-commands</c>; <c>non-finite-velocity</c> fails with
    /// <c>StepFaulted</c>, <c>NonFinite</c> at <c>vehicles[0].linearVelocity.y</c>; <c>drives-out-of-bounds</c>
    /// with <c>StepFaulted</c>, <c>VehicleOutOfBounds</c> at <c>vehicles[0].position.x</c>; and
    /// <c>coverage-parked</c> with <c>CoverageNotMet</c> naming seed 1, the first seed, and the condition. Every
    /// other check passes. US1.8 and US1.10 run on the row's stream (<see cref="RowStreams"/>, tasks.md T133a): US1.8's
    /// two children verify a folder holding only that stream, and US1.10 restarts at every window start of it; the other
    /// checks run on their own streams and the coverage check on all 50 seeds (<see cref="FolderChecks"/>).
    /// </summary>
    [Theory]
    [MemberData(nameof(Faults))]
    public void EachFaultFailsExactlyItsTargetCheck(string code)
    {
        var expected = Assert.Single(ExpectedTable, row => row.Code == code);
        var row = Assert.Single(Table.Value, r => r.Code == code);
        Assert.Equal(expected, row);
        var stream = RowStreams[code];
        if (row.Targets.StartsWith("US1.", StringComparison.Ordinal))
        {
            Assert.Contains(stream, VehicleChecks.NamedStreamsOf(row.Targets));
        }

        using var streams = row.Kind == Input ? StaleExpectedHashStreams(code) : RecordedWithFault(code);
        var fault = row.Kind == Input ? null : code;

        var results = VehicleChecks.Run(Engine, RepoPaths.Root, streams.Path, Content, Thresholds.Value, fault, FolderChecks, seeds: null, simcore: SimcoreCli.ShippedSimcore).ToList();
        results.Add(Reproducible(code, streams, stream, fault));
        results.Add(ServerResetCheck.Evaluate(stream, File.ReadAllBytes(streams.Combine(stream + ".mmrs")), Worlds.Value, EngineCatalog.Create(Engine, RepoPaths.Root, fault), Thresholds.Value));
        results.Sort((a, b) => Order(a.Scenario).CompareTo(Order(b.Scenario)));

        for (var n = 1; n <= 11; n++)
        {
            var scenario = $"US1.{n}";
            Assert.Single(results, r => r.Scenario == scenario);
        }

        var failing = results.Where(r => r.Verdict != CheckVerdict.Pass).ToList();
        Assert.True(failing.Count == 1, $"{code}: {failing.Count} checks did not pass, not exactly 1: {Describe(results)}");
        var failed = failing[0];
        Assert.True(failed.Verdict == CheckVerdict.Fail, $"{code}: the check that did not pass is {failed.Verdict}, not Fail: {Describe(results)}");
        if (row.Targets.StartsWith("US1.", StringComparison.Ordinal))
        {
            Assert.Equal(row.Targets, failed.Scenario);
        }

        var failure = Assert.IsType<CheckFailure>(failed.Failure);
        Assert.Equal(row.Reason, failure.Reason);
        AssertDetail(code, failure);
    }

    /// <summary>
    /// FR-035's table, exactly: Given the committed <c>simcore/vehicles/fixtures/fault-table.json</c>, Then its rows
    /// are data-model.md's in the shape data-model.md defines for the file (<see cref="ExpectedTable"/>), in order: one row per check of US1 scenarios 1 to
    /// 11, and one per FR-037 status row a vehicle model can cause, <c>StepFaulted</c>'s non-finite and
    /// out-of-bounds halves by <c>non-finite-velocity</c> and <c>drives-out-of-bounds</c>, <c>CoverageNotMet</c> by
    /// <c>coverage-parked</c>, <c>RecordDiverged</c> by <c>browser-perturb-step-15</c> and <c>ResetDiverged</c> by
    /// <c>browser-hidden-accumulator</c>. Every model fault is one the fixture holds (<see cref="FaultCodes"/>), and
    /// it changes the fixture's identity unless it is <c>identityPreserving</c>; both browser faults are; and the
    /// codes of the rows with <c>identityPreserving</c> true, in table order, equal
    /// <see cref="EngineIdentityFingerprint.IdentityPreservingFaults"/>, which T044 hard-codes, so a row marked
    /// <c>identityPreserving</c> that the fingerprint does not treat as such fails here.
    /// </summary>
    [Fact]
    public void TheTableHasOneFaultPerCheckAndStatusRow()
    {
        var table = Table.Value;
        Assert.Equal(ExpectedTable, table);

        for (var n = 1; n <= 11; n++)
        {
            var scenario = $"US1.{n}";
            Assert.Single(table, row => row.Targets == scenario);
        }

        Assert.Equal(new[] { "non-finite-velocity", "drives-out-of-bounds" }, Codes(table, "StepFaulted"));
        Assert.Equal(new[] { "coverage-parked" }, Codes(table, "CoverageNotMet"));
        Assert.Equal(new[] { "browser-perturb-step-15" }, Codes(table, "RecordDiverged"));
        Assert.Equal(new[] { "browser-hidden-accumulator" }, Codes(table, "ResetDiverged"));
        Assert.All(table.Where(row => row.Code.StartsWith("browser-", StringComparison.Ordinal)), row => Assert.True(row.IdentityPreserving, $"{row.Code} is a browser fault, so identity-preserving"));

        Assert.Equal(
            EngineIdentityFingerprint.IdentityPreservingFaults.ToArray(),
            table.Where(row => row.IdentityPreserving).Select(row => row.Code).ToArray());

        var unfaulted = EngineCatalog.Create(Engine, RepoPaths.Root).Identity;
        foreach (var row in table)
        {
            Assert.True(
                EngineIdentityFingerprint.PreservesIdentity(row.Code) == row.IdentityPreserving,
                $"{row.Code}: identityPreserving is {row.IdentityPreserving}, but the fingerprint treats it as {(row.IdentityPreserving ? "identity-changing" : "identity-preserving")}");
            if (row.Kind != Model)
            {
                Assert.False(row.IdentityPreserving, $"{row.Code} is an input, which never runs as the fixture's fault");
                continue;
            }

            Assert.True(FaultCodes.TryParse(row.Code, out var parsed), $"{row.Code} is not a fault the fixture holds");
            Assert.Equal(row.Code, FaultCodes.Code(parsed));
            var faulted = EngineCatalog.Create(Engine, RepoPaths.Root, row.Code).Identity;
            Assert.Equal(unfaulted.Engine, faulted.Engine);
            Assert.Equal(unfaulted.Release, faulted.Release);
            if (row.IdentityPreserving)
            {
                Assert.True(faulted.Fingerprint == unfaulted.Fingerprint, $"{row.Code} is identity-preserving, but its fingerprint {faulted.Fingerprint:x16} is not the fixture's {unfaulted.Fingerprint:x16}");
            }
            else
            {
                Assert.True(faulted.Fingerprint != unfaulted.Fingerprint, $"{row.Code} is a model fault, but it keeps the fixture's fingerprint {unfaulted.Fingerprint:x16}");
            }
        }
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Whether <see cref="EachFaultFailsExactlyItsTargetCheck"/> runs <paramref name="row"/>: it targets US1.1 to US1.11, StepFaulted or CoverageNotMet.</summary>
    private static bool IsChecked(FaultRow row) =>
        row.Targets.StartsWith("US1.", StringComparison.Ordinal) || row.Targets is "StepFaulted" or "CoverageNotMet";

    /// <summary>The codes of the rows of <paramref name="table"/> that exist for the status row <paramref name="reason"/>, in order.</summary>
    private static string[] Codes(IReadOnlyList<FaultRow> table, string reason) =>
        [.. table.Where(row => row.Targets == reason).Select(row => row.Code)];

    /// <summary>The row's detail, as data-model.md's fault table states it, on the one failing check's failure.</summary>
    private static void AssertDetail(string code, CheckFailure failure)
    {
        var selection = Thresholds.Value;
        var tolerance = (double)Vehicles.Value.ContactTolerance;
        switch (code)
        {
            case "overshoot-top-speed":
                Assert.Equal(3.0, System.Math.Round(failure.Measured * 100.0, 1, MidpointRounding.AwayFromZero));
                Assert.Equal((double)selection.Acceleration.MaxOvershootFraction, failure.Bound);
                break;
            case "weak-brake":
                Assert.Equal((double)selection.Braking.MaxDistanceFraction, failure.Bound);
                Assert.True(failure.Measured > failure.Bound, $"{code}: the distance fraction {failure.Measured} is not above {failure.Bound}");
                break;
            case "under-steer":
                Assert.Equal((double)selection.Turning.MaxRadiusError, failure.Bound);
                Assert.True(failure.Measured > failure.Bound, $"{code}: the radius error {failure.Measured} is not above {failure.Bound}");
                break;
            case "sinks-on-slopes":
            case "vehicles-pass-through":
                Assert.Equal("penetration above the tolerance", failure.Condition);
                Assert.Equal(tolerance, failure.Bound);
                Assert.True(failure.Measured > failure.Bound, $"{code}: the penetration {failure.Measured} m is not above the tolerance {failure.Bound} m");
                break;
            case "sticks-to-ramp":
                Assert.Equal("no airborne phase", failure.Condition);
                break;
            case "no-continuous-collision":
                Assert.Equal("past the far face", failure.Condition);
                Assert.True(failure.Measured > 0.0, $"{code}: the chassis ended {failure.Measured} m past the far face, not past it");
                Assert.NotNull(failure.Step);
                break;
            case StaleExpectedHash:
                Assert.Equal(StaleStream, failure.Stream);
                Assert.Equal(StaleStep, failure.Step);
                break;
            case "state-survives-reload":
                Assert.NotNull(failure.Stream);
                Assert.Contains(failure.Stream, FlatAcceleration);
                Assert.NotNull(failure.Step);
                break;
            case "hidden-accumulator":
                Assert.NotNull(failure.Stream);
                Assert.Contains(failure.Stream, NamedStreams);
                Assert.NotNull(failure.RestartStep);
                Assert.NotNull(failure.Step);
                Assert.True(failure.Step > failure.RestartStep, $"{code}: the first differing step {failure.Step} is not after the restart step {failure.RestartStep}");
                break;
            case "rejected-command-applied":
                Assert.Equal("rejected-commands", failure.Stream);
                Assert.NotNull(failure.Step);
                break;
            case "non-finite-velocity":
                AssertStepFault(failure, "NonFinite at vehicles[0].linearVelocity.y");
                break;
            case "drives-out-of-bounds":
                AssertStepFault(failure, "VehicleOutOfBounds at vehicles[0].position.x");
                break;
            case "coverage-parked":
                Assert.Equal(1, failure.Seed);
                Assert.False(string.IsNullOrEmpty(failure.Condition), $"{code}: CoverageNotMet names no condition");
                break;
            default:
                Assert.Fail($"{code} has no detail assertion");
                break;
        }
    }

    /// <summary><c>StepFaulted</c> <c>{stream, step, fault}</c>: the faulted stream and step, and the fault code at its field.</summary>
    private static void AssertStepFault(CheckFailure failure, string fault)
    {
        Assert.Equal(fault, failure.Fault);
        Assert.False(string.IsNullOrEmpty(failure.Stream), $"StepFaulted {fault} names no stream");
        Assert.NotNull(failure.Step);
    }

    /// <summary>
    /// The fixture's 14 streams recorded with <paramref name="code"/> into a new temporary directory, by
    /// <c>simcore streams record --engine fixture --fault &lt;code&gt; --all</c> in a child process from the
    /// repository root (contracts/vehicles-cli.md, Faults); only the temporary directory is written.
    /// </summary>
    private static TempDirectory RecordedWithFault(string code)
    {
        var streams = TempDirectories.Create("fault-" + code);
        try
        {
            var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(
                "streams", "record", "--engine", Engine, "--fault", code, "--all", "--reason", "FaultTableTests " + code, "--out", streams.Path);
            Assert.True(exit == 0, $"streams record --fault {code} exited {exit}, not 0; stdout: {stdout}; stderr: {stderr}");
            foreach (var name in NamedStreams)
            {
                Assert.True(File.Exists(streams.Combine(name + ".mmrs")), $"streams record --fault {code} wrote no {name}.mmrs");
            }

            return streams;
        }
        catch
        {
            streams.Dispose();
            throw;
        }
    }

    /// <summary>
    /// US1 scenario 8 on <paramref name="stream"/> of <paramref name="streams"/>, the row's folder: its two child
    /// <c>streams verify</c> runs, started from the shipped <c>simcore.dll</c> with <paramref name="fault"/> when one is
    /// given, over a new temporary folder holding only a copy of that stream.
    /// </summary>
    private static CheckResult Reproducible(string code, TempDirectory streams, string stream, string? fault)
    {
        using var folder = TempDirectories.Create("fault-" + code + "-us1.8");
        File.Copy(streams.Combine(stream + ".mmrs"), folder.Combine(stream + ".mmrs"));
        return ReproducibilityCheck.Evaluate(Engine, RepoPaths.Root, folder.Path, Content, fault, SimcoreCli.ShippedSimcore);
    }

    /// <summary>A result's place in <c>VehicleChecks.Run</c>'s order: US1 scenarios 1 to 11 in order, then the coverage check.</summary>
    private static int Order(string scenario) =>
        VehicleChecks.Scenarios.IndexOf(scenario) is var index and >= 0 ? index : VehicleChecks.Scenarios.Length;

    /// <summary>Every <c>*.mmcd</c> of the committed content, decoded, in ordinal name order; each opened read-only.</summary>
    private static IReadOnlyList<CollisionWorld> ReadWorlds()
    {
        var paths = Directory.GetFiles(Content, "*.mmcd").Order(StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(paths);
        return [.. paths.Select(path =>
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var bytes = new byte[file.Length];
            file.ReadExactly(bytes);
            return CollisionFile.Decode(bytes);
        })];
    }

    /// <summary>
    /// The <c>stale-expected-hash</c> input: the fixture's committed streams copied into a new temporary directory,
    /// with <c>flat-accel-30hz</c>'s step 15 expected full hash flipped in its lowest bit, the trailer rewritten.
    /// </summary>
    private static TempDirectory StaleExpectedHashStreams(string code)
    {
        Assert.Equal(StaleExpectedHash, code);
        var streams = TempDirectories.CopyOf(VehicleRuns.StreamsDirectory(Engine), code);
        try
        {
            var path = streams.Combine(StaleStream + ".mmrs");
            var bytes = File.ReadAllBytes(path);
            var index = VehicleStreamBytes.StepIndex(bytes, StaleStep);
            var stale = VehicleStreamBytes.WithExpectedHash(bytes, index, VehicleStreamBytes.ExpectedHash(bytes, index) ^ 1UL);
            File.WriteAllBytes(path, stale);
            return streams;
        }
        catch
        {
            streams.Dispose();
            throw;
        }
    }

    private static string Describe(IReadOnlyList<CheckResult> results) =>
        string.Join("; ", results.Select(r => $"{r.Scenario} {r.Stream}: {r.Verdict}{(r.Failure is { } failure ? " " + failure.Reason : string.Empty)}"));

    /// <summary>The committed fault table, its shape checked: exactly <c>formatVersion</c> 1 and <c>faults</c>, each row with exactly <see cref="RowMembers"/>.</summary>
    private static IReadOnlyList<FaultRow> ReadTable()
    {
        using var document = JsonDocument.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "fixtures", "fault-table.json"));
        var root = document.RootElement;
        Assert.Equal(JsonValueKind.Object, root.ValueKind);
        Assert.Equal(new[] { "formatVersion", "faults" }, root.EnumerateObject().Select(member => member.Name).ToArray());
        Assert.Equal(1, root.GetProperty("formatVersion").GetInt32());
        var faults = root.GetProperty("faults");
        Assert.Equal(JsonValueKind.Array, faults.ValueKind);
        var rows = new List<FaultRow>();
        foreach (var item in faults.EnumerateArray())
        {
            Assert.Equal(JsonValueKind.Object, item.ValueKind);
            Assert.Equal(RowMembers, item.EnumerateObject().Select(member => member.Name).ToArray());
            var preserving = item.GetProperty("identityPreserving");
            Assert.True(preserving.ValueKind is JsonValueKind.True or JsonValueKind.False, $"row {rows.Count}: identityPreserving is not a boolean");
            rows.Add(new FaultRow(
                Text(item, "code"),
                Text(item, "kind"),
                preserving.GetBoolean(),
                Text(item, "targets"),
                Text(item, "status"),
                Text(item, "reason"),
                Text(item, "detail")));
        }

        return rows;
    }

    private static string Text(JsonElement item, string member)
    {
        var value = item.GetProperty(member);
        Assert.True(value.ValueKind == JsonValueKind.String, $"{member} is {value.ValueKind}, not a string");
        return value.GetString() ?? string.Empty;
    }

    /// <summary>The committed <c>simcore/vehicles/config/default.json</c>'s vehicle section, compiled at <paramref name="hz"/>.</summary>
    private static CompiledVehicleConfig Compile(int hz)
    {
        var load = SimConfigJson.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "config", "default.json"));
        Assert.Empty(load.Errors);
        return CompiledVehicleConfig.Create(Assert.IsType<VehicleConfig>(load.VehicleConfig), hz);
    }

    /// <summary>The committed <c>simcore/vehicles/selection.json</c>, checked.</summary>
    private static SelectionConfig LoadSelection()
    {
        var load = SelectionConfigValidator.Check(RepoPaths.ReadAllText("simcore", "vehicles", "selection.json"));
        Assert.Empty(load.Errors);
        return Assert.IsType<SelectionConfig>(load.Config);
    }

    /// <summary>One row of the fault table, as data-model.md states it and the committed file holds it.</summary>
    private sealed record FaultRow(string Code, string Kind, bool IdentityPreserving, string Targets, string Status, string Reason, string Detail);
}
