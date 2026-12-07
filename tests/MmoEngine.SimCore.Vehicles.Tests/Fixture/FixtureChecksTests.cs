using System.Globalization;
using System.Text.RegularExpressions;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Config;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Server.Checks;

namespace MmoEngine.SimCore.Vehicles.Tests.Fixture;

/// <summary>
/// US1's Independent Test on the fixture engine (FR-035, SC-009; specs/016-vehicle-physics-selection/spec.md;
/// tasks.md T061): "Run the checks of scenarios 1 to 12 on the fixture engine with no fault, and require every
/// check to pass." The fixture is the engine whose outcomes are known, so a check that fails here is a defect of
/// the check or of the fixture, never a finding about an engine. Each row is one scenario: its verdict is
/// <c>Pass</c>, it carries no failure, and each of its measured values lies inside its bound (for US1.1, the
/// fraction of top speed at least 0.95, the overshoot at most 0.02 and the tilt at most 10°).
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contracts, in <c>MmoEngine.SimCore.Vehicles.Server.Checks</c> (tasks.md
/// T061, T071, T072): <c>VehicleChecks.Run(string engine, string repositoryRoot, string streamsDirectory, string
/// contentDirectory, SelectionConfig selection, string? fault = null, IReadOnlyCollection&lt;string&gt;? scenarios =
/// null)</c>, as <c>StreamsVerifyEngineTests</c> settles it: the checks of <c>simcore vehicles checks</c>
/// (contracts/vehicles-cli.md) on the engine's server build over the committed streams of
/// <c>streamsDirectory</c>, returning one <c>CheckResult</c> per scenario, in scenario order. The
/// <c>CheckResult</c> and <c>CheckFailure</c> are those of the check tests (<c>AccelerationCheckTests</c>,
/// <c>RepeatRunCheckTests</c>), with one addition settled here: <c>CheckResult.Stream</c>, the stream the
/// check's measured values come from, which the selection report's <c>checks[]</c> entry names
/// (contracts/selection-report.md, the <c>checks[]</c> example; tasks.md T067, "its stream"). A check over one
/// stream names that stream; a check over several names one of them (data-model.md, Vehicle scenarios, the
/// "Backs" column): US1.1 and US1.9 a flat-acceleration stream, US1.6 a collision stream, US1.8 and US1.10 any
/// committed stream.
/// </para>
/// <para>
/// <c>VehicleChecks.Run</c> gives US1 scenarios 1 to 11: <c>vehicles checks</c> runs "US1 scenarios 1 to 11 and
/// the coverage check" (contracts/vehicles-cli.md), and T067 reads "one entry per US1 scenario 1 to 11" from it.
/// Scenario 12, the lock test, is <c>simcore vehicles lockcount</c> (FR-034, research R16): the lock machinery is
/// the selection library's (<c>MmoEngine.SimCore.Vehicles.Selection</c>, Mono.Cecil), which the server library
/// that holds the checks cannot reference. So the US1.12 row runs <c>vehicles lockcount --engine fixture</c> in a
/// child process from the repository root and reads its verdict from the command's contract: exit 0 and the line
/// <c>fixture: 0 lock calls over 1000 steps of steady-8 after 300 warm-up steps, 0 rejections</c>, the measured
/// value being the lock calls (0) against the bound 0. The checks run once for the class: the Theory's rows read
/// one shared run.
/// </para>
/// <para>
/// The measured values and bounds, keyed as the selection report's <c>checks[]</c> keys them, each bound with its
/// expected value from the committed <c>simcore/vehicles/selection.json</c> and
/// <c>simcore/vehicles/config/default.json</c>. Where a sibling check test settles the names they are its names:
/// US1.1 (<c>AccelerationCheckTests</c>, the contract's example), US1.4 (<c>TerrainPenetrationCheckTests</c>),
/// US1.5 (<c>RampJumpCheckTests</c>), US1.6 (<c>CollisionCheckTests</c>) and US1.7 (<c>ThinWallCheckTests</c>).
/// The names of the rest are settled here, in the same pattern (a measured <c>x</c> against a bound <c>maxX</c> or
/// <c>minX</c>, or the configuration member's own name): US1.2 measures <c>distanceFraction</c> (the stopping
/// distance over v² / (2b)) against <c>maxDistanceFraction</c>, <c>speedAtRest</c> (the speed of the first step
/// at rest) below <c>restSpeed</c>, and <c>maxTiltDeg</c> against <c>maxTiltDeg</c>; US1.3 measures
/// <c>headingChangeDeg</c> against <c>minHeadingChangeDeg</c> (360), <c>headingReversals</c> against
/// <c>maxHeadingReversals</c> (0), <c>maxSpeedError</c> (the largest |speed − targetSpeed|) against
/// <c>speedBand</c>, and <c>radiusError</c> against <c>maxRadiusError</c>; US1.8 to US1.11 each measure
/// <c>differingSteps</c> (the steps whose hashes, or whose neutral-input state for US1.11, differ) against
/// <c>maxDifferingSteps</c> (0).
/// </para>
/// </remarks>
public sealed partial class FixtureChecksTests
{
    private const string Engine = EngineCatalog.Fixture;

    /// <summary>The lock test's scenario, run by <c>vehicles lockcount</c>.</summary>
    private const string LockScenario = "US1.12";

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

    private static readonly string[] Collisions = ["collide-head-on", "collide-side", "collide-rear", "pile-up"];

    /// <summary>The committed <c>simcore/vehicles/selection.json</c>, checked.</summary>
    private static readonly Lazy<SelectionConfig> Thresholds = new(LoadSelection);

    /// <summary>The committed vehicle placeholders, compiled at 30 Hz, the rate of every single-rate stream.</summary>
    private static readonly Lazy<CompiledVehicleConfig> Vehicles = new(() => Compile(30));

    /// <summary>
    /// US1 scenarios 1 to 11 on the fixture's committed streams, run once for the class; scenario 8's children run the
    /// shipped <c>simcore</c> (<see cref="SimcoreCli.ShippedSimcore"/>).
    /// </summary>
    private static readonly Lazy<IReadOnlyList<CheckResult>> Results = new(() => VehicleChecks.Run(
        Engine,
        RepoPaths.Root,
        RepoPaths.Combine("simcore", "vehicles", "streams", Engine),
        RepoPaths.Combine("simcore", "vehicles", "content"),
        Thresholds.Value,
        fault: null,
        scenarios: null,
        seeds: null,
        simcore: SimcoreCli.ShippedSimcore));

    /// <summary>US1 scenario 12 on the fixture: <c>vehicles lockcount --engine fixture</c> in a child process, run once.</summary>
    private static readonly Lazy<(int Exit, string Stdout, string Stderr)> LockCount =
        new(() => SimcoreCli.RunInFreshProcess("vehicles", "lockcount", "--engine", Engine));

    private enum Relation
    {
        /// <summary>The measured value is at least the bound.</summary>
        AtLeast,

        /// <summary>The measured value is at most the bound.</summary>
        AtMost,

        /// <summary>The measured value is strictly below the bound.</summary>
        Below,

        /// <summary>The measured value equals the bound.</summary>
        EqualTo,
    }

    /// <summary>One row per US1 scenario 1 to 12.</summary>
    public static TheoryData<string> Scenarios =>
        ["US1.1", "US1.2", "US1.3", "US1.4", "US1.5", "US1.6", "US1.7", "US1.8", "US1.9", "US1.10", "US1.11", "US1.12"];

    /// <summary>
    /// US1's Independent Test, scenario by scenario: Given the fixture engine with no fault and its committed
    /// streams under <c>simcore/vehicles/streams/fixture/</c>, When the checks of US1 scenarios 1 to 11 run through
    /// <c>VehicleChecks.Run</c> and scenario 12 through <c>vehicles lockcount --engine fixture</c>, Then the row's
    /// scenario has exactly one result, its verdict is <c>Pass</c> with no failure, it names one of the streams that
    /// back the scenario, and every measured value lies inside its bound, each bound being the selection
    /// configuration's (or the vehicle configuration's) value.
    /// </summary>
    [Theory]
    [MemberData(nameof(Scenarios))]
    public void EveryCheckPassesWithNoFault(string scenario)
    {
        if (scenario == LockScenario)
        {
            AssertTheLockTestPasses();
            return;
        }

        var results = Results.Value;
        var result = Assert.Single(results, r => r.Scenario == scenario);
        Assert.True(
            result.Verdict == CheckVerdict.Pass,
            $"{scenario}: the verdict is {result.Verdict} ({result.Failure}), not Pass; every result: {Describe(results)}");
        Assert.Null(result.Failure);

        var stream = result.Stream;
        Assert.NotNull(stream);
        Assert.Contains(stream, BackingStreams(scenario));

        foreach (var bounded in Expectations(scenario))
        {
            var measured = Assert.Contains(bounded.Measured, result.Measured);
            var bound = Assert.Contains(bounded.Bound, result.Bounds);
            Assert.True(
                bound == bounded.Expected,
                $"{scenario}: bound {bounded.Bound} is {bound.ToString("R", CultureInfo.InvariantCulture)}, not the configured {bounded.Expected.ToString("R", CultureInfo.InvariantCulture)}");
            Assert.True(
                Holds(measured, bounded.Relation, bound),
                $"{scenario} on {stream}: measured {bounded.Measured} {measured.ToString("R", CultureInfo.InvariantCulture)} is not {bounded.Relation} {bounded.Bound} {bound.ToString("R", CultureInfo.InvariantCulture)}");
        }

        if (scenario == "US1.5")
        {
            // Landing beyond the lip has no configured bound: it is beyond when the distance past the lip is positive.
            var pastLip = Assert.Contains("landingPastLipMetres", result.Measured);
            Assert.True(pastLip > 0.0, $"US1.5 on {stream}: the landing is {pastLip.ToString("R", CultureInfo.InvariantCulture)} m past the lip, not beyond it");
        }
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// US1 scenario 12's row: <c>vehicles lockcount --engine fixture</c> exits 0 and prints exactly its summary
    /// line, 0 lock calls over exactly 1,000 counted steps of <c>steady-8</c> after 300 warm-up steps with no
    /// rejection, and no counted site: the measured lock calls, 0, lie inside the bound 0.
    /// </summary>
    private static void AssertTheLockTestPasses()
    {
        var (exit, stdout, stderr) = LockCount.Value;
        Assert.True(exit == 0, $"vehicles lockcount --engine fixture exited {exit}, not 0; stdout: {stdout}; stderr: {stderr}");
        var line = Assert.Single(Lines(stdout));
        var summary = LockSummary().Match(line);
        Assert.True(summary.Success, $"the lock count's line is \"{line}\", not the contract's summary for {Engine}");
        var lockCalls = long.Parse(summary.Groups["calls"].Value, CultureInfo.InvariantCulture);
        const long MaxLockCalls = 0;
        Assert.True(lockCalls <= MaxLockCalls, $"US1.12: {lockCalls} lock calls, bound {MaxLockCalls}");
        Assert.Equal("fixture: 0 lock calls over 1000 steps of steady-8 after 300 warm-up steps, 0 rejections", line);
    }

    /// <summary>The streams that back <paramref name="scenario"/> (data-model.md, Vehicle scenarios, "Backs").</summary>
    private static string[] BackingStreams(string scenario) => scenario switch
    {
        "US1.1" or "US1.9" => FlatAcceleration,
        "US1.2" => ["brake-to-stop"],
        "US1.3" => ["turning-circle"],
        "US1.4" => ["rolling-terrain"],
        "US1.5" => ["ramp-jump"],
        "US1.6" => Collisions,
        "US1.7" => ["thin-wall"],
        "US1.8" or "US1.10" => NamedStreams,
        "US1.11" => ["rejected-commands"],
        _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Not a scenario VehicleChecks.Run gives."),
    };

    /// <summary>The measured values of <paramref name="scenario"/>, each with its bound's key, relation and configured value.</summary>
    private static Bounded[] Expectations(string scenario)
    {
        var selection = Thresholds.Value;
        var tolerance = (double)Vehicles.Value.ContactTolerance;
        var maxTilt = (double)selection.Acceleration.MaxTiltDeg;
        return scenario switch
        {
            "US1.1" =>
            [
                new("fractionOfTopSpeed", "minFractionOfTopSpeed", Relation.AtLeast, (double)selection.Acceleration.MinFractionOfTopSpeed),
                new("overshootFraction", "maxOvershootFraction", Relation.AtMost, (double)selection.Acceleration.MaxOvershootFraction),
                new("maxTiltDeg", "maxTiltDeg", Relation.AtMost, maxTilt),
            ],
            "US1.2" =>
            [
                new("distanceFraction", "maxDistanceFraction", Relation.AtMost, (double)selection.Braking.MaxDistanceFraction),
                new("speedAtRest", "restSpeed", Relation.Below, (double)selection.Braking.RestSpeed),
                new("maxTiltDeg", "maxTiltDeg", Relation.AtMost, maxTilt),
            ],
            "US1.3" =>
            [
                new("headingChangeDeg", "minHeadingChangeDeg", Relation.AtLeast, 360.0),
                new("headingReversals", "maxHeadingReversals", Relation.AtMost, 0.0),
                new("maxSpeedError", "speedBand", Relation.AtMost, (double)selection.Turning.SpeedBand),
                new("radiusError", "maxRadiusError", Relation.AtMost, (double)selection.Turning.MaxRadiusError),
            ],
            "US1.4" =>
            [
                new("maxPenetration", "contactTolerance", Relation.AtMost, tolerance),
                new("finalTiltDeg", "maxTiltDeg", Relation.AtMost, maxTilt),
            ],
            "US1.5" =>
            [
                new("lipAirborneOffsetSteps", "lipAirborneWithinSteps", Relation.AtMost, (double)selection.Landing.LipAirborneWithinSteps),
                new("landingPenetration", "contactTolerance", Relation.AtMost, tolerance),

                // ⌈settleSeconds × rate⌉ at ramp-jump's 30 Hz.
                new("settleSteps", "maxSettleSteps", Relation.AtMost, System.Math.Ceiling((double)selection.Landing.SettleSeconds * 30.0)),
            ],
            "US1.6" =>
            [
                new("contactEventOffsetSteps", "contactEventOffsetSteps", Relation.EqualTo, 0.0),
                new("maxPenetration", "contactTolerance", Relation.AtMost, tolerance),
                new("closingSpeedFraction", "maxClosingSpeedFraction", Relation.AtMost, (double)selection.Collision.MaxClosingSpeedFraction),
            ],
            "US1.7" => [new("maxPastFarFace", "maxPastFarFace", Relation.AtMost, 0.0)],
            "US1.8" or "US1.9" or "US1.10" or "US1.11" => [new("differingSteps", "maxDifferingSteps", Relation.AtMost, 0.0)],
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Not a scenario VehicleChecks.Run gives."),
        };
    }

    private static bool Holds(double measured, Relation relation, double bound) => relation switch
    {
        Relation.AtLeast => measured >= bound,
        Relation.AtMost => measured <= bound,
        Relation.Below => measured < bound,
        Relation.EqualTo => measured == bound,
        _ => throw new ArgumentOutOfRangeException(nameof(relation), relation, "Not a relation."),
    };

    private static string Describe(IReadOnlyList<CheckResult> results) =>
        string.Join("; ", results.Select(r => $"{r.Scenario} {r.Stream}: {r.Verdict}{(r.Failure is { } failure ? " " + failure.Reason : string.Empty)}"));

    /// <summary>The non-empty lines of <paramref name="text"/>, without line ends.</summary>
    private static string[] Lines(string text) =>
        [.. text.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0)];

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

    /// <summary>The fixture's <c>vehicles lockcount</c> summary line (contracts/vehicles-cli.md, <c>vehicles lockcount</c>).</summary>
    [GeneratedRegex(@"^fixture: (?<calls>[0-9]+) lock calls over 1000 steps of steady-8 after 300 warm-up steps, 0 rejections$")]
    private static partial Regex LockSummary();

    /// <summary>A measured value of a check, the key of the bound it lies inside, the relation and the bound's configured value.</summary>
    private sealed record Bounded(string Measured, string Bound, Relation Relation, double Expected);
}
