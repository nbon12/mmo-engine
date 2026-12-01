using MmoEngine.SimCore.Hashing;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Config;
using MmoEngine.SimCore.Vehicles.Server.Checks;
using MmoEngine.SimCore.Vehicles.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Checks;

/// <summary>
/// US1 scenario 3's oracle (FR-011, specs/016-vehicle-physics-selection/research.md R20): "Given a vehicle on
/// flat terrain at 5 m/s with full steering held, When it is stepped for up to 15 seconds, Then the check
/// passes only if four things hold: its heading turns in one direction only; it completes 360 degrees of
/// heading change within the 15 seconds; its speed stays within 5 ± 0.5 m/s; and the turn's radius is within
/// 35% of the configured wheelbase divided by the tangent of the configured maximum steering angle. The radius
/// is that of the least-squares circle through the chassis positions over that turn, in the horizontal
/// plane." Each row is a synthetic trajectory (<see cref="SyntheticTrajectories"/>) that sets exactly the
/// clause it decides; no engine steps it.
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contracts, settled here (tasks.md T051, T071), in
/// <c>MmoEngine.SimCore.Vehicles.Server.Checks</c>:
/// <c>TurningCheck.Evaluate(ReadOnlySpan&lt;byte&gt; initialState, ReadOnlySpan&lt;byte&gt; records, CompiledVehicleConfig vehicles, SelectionConfig selection)</c>,
/// the shape of <c>AccelerationCheck.Evaluate</c> (see <see cref="AccelerationCheckTests"/>), returning a
/// <c>CheckResult</c> with <c>Scenario</c> <c>"US1.3"</c>, and on a failure a <c>CheckFailure</c> whose
/// <c>Reason</c> is <c>"BehaviorCheckFailed"</c>; and
/// <c>TurningCheck.LeastSquaresCircle(IReadOnlyList&lt;(double X, double Z)&gt; points)</c>, returning the
/// least-squares circle through the points as <c>(double CentreX, double CentreZ, double Radius)</c>.
/// </para>
/// <para>
/// The clauses, computed in <see cref="double"/> from the states' <see cref="float"/> bits over the first
/// ⌈<c>turning.maxSeconds</c> × rate⌉ steps (research R20): the heading is the forward axis's angle in the
/// horizontal plane, and its change from one step to the next (wrapped to (−180°, 180°]) has one sign over
/// the turn, a step whose change has the other sign failing the check and named as its <c>Step</c>; the
/// summed heading change reaches 360° by then, a failure measuring the heading change reached, in degrees,
/// against the bound 360; the horizontal speed √(vx² + vz²) is within <c>turning.speedBand</c> of
/// <c>turning.targetSpeed</c> at every step, inclusive, a failure measuring the largest |speed −
/// targetSpeed| against <c>speedBand</c> and naming the first step outside the band; and the least-squares
/// circle through the chassis positions' (x, z) has a radius within <c>turning.maxRadiusError</c> of the ideal
/// <c>vehicles.Wheelbase</c> / tan(<c>vehicles.MaxSteerAngle</c>), a failure measuring |radius − ideal| /
/// ideal against <c>maxRadiusError</c>.
/// </para>
/// <para>
/// Every trajectory is 15 s at the row's rate. The chassis positions run on a circle of the row's radius (the
/// ideal radius, 4.0 m with the placeholders, unless the row sets it) at 5 m/s, starting at (70, 90) and
/// facing +Z, turning right (or left, where the row says), its velocity along the path. The heading follows
/// the path except where a row sets it apart: the heading rate of the two 360° rows, and the one step at
/// which the reversing row's heading turns back by 1°. The speed rows change one step's velocity to the row's
/// speed along +Z, exactly representable, so the band's edges are tested exactly. Each clause is read from its
/// own quantity, so a row that moves one leaves the others holding. The rows run at 20, 30 and 60 Hz.
/// </para>
/// </remarks>
public sealed class TurningCheckTests
{
    private const string Scenario = "US1.3";
    private const string BehaviorCheckFailed = "BehaviorCheckFailed";

    private const double Seconds = 15.0;
    private const double TargetSpeed = 5.0;
    private const double StartX = 70.0;
    private const double StartZ = 90.0;
    private const float CentreY = 0.89f;
    private const float Compression = 0.109f;

    /// <summary>When the reversing row's heading turns back and the speed rows' speed changes, s.</summary>
    private const double EventSeconds = 2.0;

    /// <summary>How far the reversing row's heading turns back at its one step, degrees.</summary>
    private const double ReversalDeg = 1.0;

    /// <summary>The rows, in order.</summary>
    private static readonly TurningRow[] AllRows =
    [
        new("a steady right turn at the ideal radius"),
        new("a steady left turn at the ideal radius") { Direction = -1.0 },
        new("the heading reverses once") { Reverses = true, Fails = Failing.Reversal },
        new("360° completed at 14.9 s") { HeadingSecondsPerTurn = 14.9 },
        new("360° not completed by 15 s") { HeadingSecondsPerTurn = 15.1, Fails = Failing.Heading },
        new("the speed at 5.5 m/s at one step") { EventSpeed = 5.5f },
        new("the speed at 4.5 m/s at one step") { EventSpeed = 4.5f },
        new("the speed at 5.51 m/s at one step") { EventSpeed = 5.51f, Fails = Failing.Speed },
        new("the speed at 4.49 m/s at one step") { EventSpeed = 4.49f, Fails = Failing.Speed },
        new("a radius 34.99% above the ideal") { RadiusFactor = 1.3499 },
        new("a radius 34.99% below the ideal") { RadiusFactor = 0.6501 },
        new("a radius 35.01% above the ideal") { RadiusFactor = 1.3501, Fails = Failing.Radius },
        new("a radius 35.01% below the ideal") { RadiusFactor = 0.6499, Fails = Failing.Radius },
    ];

    /// <summary>The committed selection configuration.</summary>
    private static readonly Lazy<SelectionConfig> Thresholds = new(LoadSelection);

    /// <summary>Each row at 20, 30 and 60 Hz.</summary>
    public static TheoryData<string, int> Cases => TestRates.WithRateLast(AllRows.Select(r => r.Name).ToArray());

    /// <summary>The circle-fit rows: the radial noise's amplitude (m) and how close the fit must come (m).</summary>
    public static TheoryData<double, double> NoiseCases => new()
    {
        { 0.0, 1e-6 },
        { 0.01, 0.005 },
    };

    /// <summary>
    /// US1 scenario 3: Given the row's 15 s trajectory at the row's rate with the committed placeholders (ideal
    /// radius Wheelbase / tan(MaxSteerAngle), 4.0 m) and selection configuration, When
    /// <c>TurningCheck.Evaluate</c> reads it, Then the verdict is <c>Pass</c> exactly when all four clauses hold:
    /// a steady turn either way at the ideal radius passes; a heading that reverses once fails ("heading
    /// reversed"), measuring 1 reversal against 0 and naming the step it reverses at; 360° completed at 14.9 s passes, and not completed by 15 s fails with the heading
    /// change reached (360 × 15 / 15.1 degrees) against 360; a speed of 5.5 or 4.5 m/s at one step passes and
    /// 5.51 or 4.49 m/s fails with |speed − 5| against 0.5, naming that step; and a least-squares radius
    /// 34.99% above or below the ideal passes, and 35.01% above or below fails with the radius error 0.3501
    /// against 0.35 (<c>turning.maxRadiusError</c>, 0.25 until tasks.md T074). Each failure is
    /// <c>BehaviorCheckFailed</c> for scenario US1.3.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void PassesOnlyWhenAllFourClausesHold(string row, int hz)
    {
        var definition = AllRows.Single(r => r.Name == row);
        var vehicles = Compile(hz);
        var ideal = (double)vehicles.Wheelbase / System.Math.Tan(vehicles.MaxSteerAngle);
        Assert.True(System.Math.Abs(ideal - 4.0) < 0.01, $"the placeholders' ideal radius is {ideal} m, not 4.0 m");
        var selection = Thresholds.Value;
        Assert.Equal(0.35m, selection.Turning.MaxRadiusError);
        var eventStep = (int)System.Math.Ceiling(EventSeconds * hz);
        var trajectory = Trajectory(definition, hz, ideal, eventStep);
        Assert.Equal((int)(Seconds * hz), trajectory.Steps.Count);

        var result = TurningCheck.Evaluate(trajectory.InitialState, trajectory.Records, vehicles, selection);

        Assert.Equal(Scenario, result.Scenario);
        var label = $"{row} at {hz} Hz";
        if (definition.Fails == Failing.None)
        {
            Assert.True(result.Verdict == CheckVerdict.Pass, $"{label}: the verdict is {result.Verdict} ({result.Failure}), not Pass");
            Assert.Null(result.Failure);
            return;
        }

        Assert.True(result.Verdict == CheckVerdict.Fail, $"{label}: the verdict is {result.Verdict}, not Fail");
        var failure = Assert.IsType<CheckFailure>(result.Failure);
        Assert.Equal(BehaviorCheckFailed, failure.Reason);
        switch (definition.Fails)
        {
            case Failing.Reversal:
                // The one step at eventStep whose heading change has the other sign: one reversal against none allowed.
                Assert.Equal("heading reversed", failure.Condition);
                Assert.Equal(1.0, failure.Measured);
                Assert.Equal(0.0, failure.Bound);
                Assert.Equal((uint)eventStep, failure.Step);
                break;
            case Failing.Heading:
                Assert.Equal("heading change below 360 degrees", failure.Condition);
                Close(360.0 * Seconds / definition.HeadingSecondsPerTurn!.Value, failure.Measured, 1e-5, $"{label}: the heading change reached by 15 s, degrees");
                Assert.Equal(360.0, failure.Bound);
                break;
            case Failing.Speed:
                Assert.Equal("speed outside the band", failure.Condition);
                Close(System.Math.Abs((double)definition.EventSpeed!.Value - TargetSpeed), failure.Measured, 1e-12, $"{label}: |speed − 5|");
                Assert.Equal((double)selection.Turning.SpeedBand, failure.Bound);
                Assert.Equal((uint)eventStep, failure.Step);
                break;
            default:
                Assert.Equal("radius error above the bound", failure.Condition);
                Close(System.Math.Abs(definition.RadiusFactor - 1.0), failure.Measured, 1e-5, $"{label}: the radius error");
                Assert.Equal((double)selection.Turning.MaxRadiusError, failure.Bound);
                break;
        }
    }

    /// <summary>
    /// The least-squares circle of US1 scenario 3: Given 360 points at 1° spacing on a circle of radius 4 m
    /// centred at (70, 90), each moved radially by the row's known noise (amplitude A times a uniform draw in
    /// [−1, 1] from <see cref="SplitMix64"/> with a fixed seed), When <c>TurningCheck.LeastSquaresCircle</c>
    /// fits them, Then the radius and both centre coordinates are within the row's tolerance of 4 m and (70,
    /// 90): 10⁻⁶ m with no noise, and half the noise amplitude with 1 cm of noise.
    /// </summary>
    [Theory]
    [MemberData(nameof(NoiseCases))]
    public void LeastSquaresCircleRecoversAKnownRadius(double noise, double tolerance)
    {
        const ulong NoiseSeed = 0x0016_C1C1_E000_0003UL;
        const double Radius = 4.0;
        var points = new List<(double X, double Z)>();
        for (var i = 0; i < 360; i++)
        {
            var draw = (SplitMix64.At(NoiseSeed, (ulong)i) >> 11) / 9007199254740992.0;
            var r = Radius + (noise * ((2.0 * draw) - 1.0));
            var angle = i * System.Math.PI / 180.0;
            points.Add((StartX + (r * System.Math.Cos(angle)), StartZ + (r * System.Math.Sin(angle))));
        }

        var (centreX, centreZ, radius) = TurningCheck.LeastSquaresCircle(points);

        Assert.True(System.Math.Abs(radius - Radius) <= tolerance, $"noise {noise} m: the fitted radius is {radius:R}, not {Radius} within {tolerance}");
        Assert.True(System.Math.Abs(centreX - StartX) <= tolerance, $"noise {noise} m: the fitted centre's x is {centreX:R}, not {StartX} within {tolerance}");
        Assert.True(System.Math.Abs(centreZ - StartZ) <= tolerance, $"noise {noise} m: the fitted centre's z is {centreZ:R}, not {StartZ} within {tolerance}");
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// The row's trajectory at <paramref name="hz"/>: 15 s of positions on a circle of radius
    /// <see cref="TurningRow.RadiusFactor"/> × <paramref name="ideal"/> at 5 m/s from (70, 90) facing +Z, the
    /// heading and the speed at <paramref name="eventStep"/> as the row sets them.
    /// </summary>
    private static SyntheticTrajectory Trajectory(TurningRow row, int hz, double ideal, int eventStep)
    {
        var radius = row.RadiusFactor * ideal;
        var pathRate = TargetSpeed / radius;
        var steps = (int)(Seconds * hz);
        var frames = new VehicleFrame[steps + 1];
        for (var k = 0; k <= steps; k++)
        {
            var t = (double)k / hz;
            var along = row.Direction * pathRate * t;
            var heading = row.HeadingSecondsPerTurn is { } perTurn ? row.Direction * 2.0 * System.Math.PI * t / perTurn : along;
            if (row.Reverses && k >= eventStep)
            {
                heading -= row.Direction * ((pathRate / hz) + (ReversalDeg * System.Math.PI / 180.0));
            }

            // The centre lies on the side the vehicle turns to; p(θ) = c − σρ·right(θ), right(θ) = (cos θ, 0, −sin θ).
            var centreX = StartX + (row.Direction * radius);
            var x = centreX - (row.Direction * radius * System.Math.Cos(along));
            var z = StartZ + (row.Direction * radius * System.Math.Sin(along));
            var velocity = k == eventStep && row.EventSpeed is { } speed
                ? (0f, 0f, speed)
                : ((float)(TargetSpeed * System.Math.Sin(along)), 0f, (float)(TargetSpeed * System.Math.Cos(along)));
            frames[k] = new VehicleFrame(
            [
                new VehicleRecord
                {
                    Id = 1,
                    Position = ((float)x, CentreY, (float)z),
                    Orientation = SyntheticTrajectories.Heading(heading * 180.0 / System.Math.PI),
                    LinearVelocity = velocity,
                    Wheels = SyntheticTrajectories.Wheels(contact: 1, compression: Compression),
                },
            ]);
        }

        return SyntheticTrajectories.Build(hz, 0, frames);
    }

    private static void Close(double expected, double actual, double tolerance, string what) =>
        Assert.True(
            System.Math.Abs(actual - expected) <= tolerance * System.Math.Max(1.0, System.Math.Abs(expected)),
            $"{what} is {actual:R}, not {expected:R} (within {tolerance})");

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

    /// <summary>The clause a row fails, or <see cref="None"/>.</summary>
    private enum Failing
    {
        None,
        Reversal,
        Heading,
        Speed,
        Radius,
    }

    /// <summary>
    /// A row: its name; the turn's direction (1 right, −1 left); its radius as a fraction of the ideal; the
    /// seconds its heading takes per turn when it is set apart from the path (null to follow the path);
    /// whether the heading turns back by 1° at the event step; the speed at the event step (null for 5 m/s
    /// along the path); and the clause it fails.
    /// </summary>
    private sealed record TurningRow(string Name)
    {
        public double Direction { get; init; } = 1.0;

        public double RadiusFactor { get; init; } = 1.0;

        public double? HeadingSecondsPerTurn { get; init; }

        public bool Reverses { get; init; }

        public float? EventSpeed { get; init; }

        public Failing Fails { get; init; }
    }
}
