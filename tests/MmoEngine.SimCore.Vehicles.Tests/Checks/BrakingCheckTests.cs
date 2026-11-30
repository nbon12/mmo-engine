using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Config;
using MmoEngine.SimCore.Vehicles.Server.Checks;
using MmoEngine.SimCore.Vehicles.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Checks;

/// <summary>
/// US1 scenario 2's oracle (FR-011, specs/016-vehicle-physics-selection/research.md R20): "Given a vehicle
/// driven to its top speed on flat terrain, When the brake is held from step s onward, Then the check passes
/// only if the vehicle comes to rest (speed below 0.1 m/s) and stays upright. Its stopping distance must be at
/// most 120% of v² / (2b). Here v is its speed at the start of step s, and b is the configured braking
/// deceleration. The stopping distance is the path length of the chassis position, from the start of step s
/// to the first step at rest." Each row is a synthetic trajectory (<see cref="SyntheticTrajectories"/>) that
/// sets exactly the clause it decides; no engine steps it.
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contracts, settled here (tasks.md T050, T071), in
/// <c>MmoEngine.SimCore.Vehicles.Server.Checks</c>:
/// <c>BrakingCheck.Evaluate(ReadOnlySpan&lt;byte&gt; initialState, ReadOnlySpan&lt;byte&gt; records, CompiledVehicleConfig vehicles, SelectionConfig selection, uint brakeStep)</c>,
/// the shape of <c>AccelerationCheck.Evaluate</c> (see <see cref="AccelerationCheckTests"/>) with the step s
/// at which the brake is first held, which the caller reads from the stream's commands (the state holds no
/// command). It returns a <c>CheckResult</c> with <c>Scenario</c> <c>"US1.2"</c>, and on a failure a
/// <c>CheckFailure</c> whose <c>Reason</c> is <c>"BehaviorCheckFailed"</c> and whose <c>Measured</c> and
/// <c>Bound</c> are the failing clause's.
/// </para>
/// <para>
/// The clauses, computed in <see cref="double"/> from the states' <see cref="float"/> bits (research R20): v
/// is the horizontal centre-of-mass speed √(vx² + vz²) in the committed state step s starts from (step
/// s − 1's), and b is <c>vehicles.BrakeDeceleration</c>; "at rest" is the first step from s on whose speed is
/// below <c>braking.restSpeed</c>, and a vehicle that never gets there fails with its lowest speed from step s
/// on measured against <c>restSpeed</c>; the stopping distance is the summed three-dimensional distance between
/// consecutive chassis positions from step s − 1's state to the rest step's, measured as a fraction of
/// v² / (2b) against <c>braking.maxDistanceFraction</c> (at most); and upright is the tilt of
/// <see cref="AccelerationCheckTests"/> (the orientation normalised by |q|²), at most
/// <c>acceleration.maxTiltDeg</c>, the selection configuration's one tilt bound, at every step from s to rest.
/// </para>
/// <para>
/// Every trajectory accelerates along +Z from rest to exactly 20 m/s (the placeholders' top speed) over 3 s,
/// reaching z = 100 at step 3 × rate, so v is 20 m/s, b is 8 m/s² and v² / (2b) is 25 m; the brake is held
/// from step s = 3 × rate + 1. With D the row's stopping distance, the vehicle then slows at a constant rate
/// to 0 over 3 s, its position z = 100 + D(2u − u²) at u = j / (3 × rate) after j braking steps, rounded to
/// <see cref="float"/> (so exactly 100 + D at the rest step, every earlier braking step faster than 0.1 m/s),
/// and stays at rest for 1 s. The 30 m driven before step s are not part of the stopping distance, so a check
/// that measured from step 1, or from the end of step s, or took v from after step s, would fail a passing row
/// or pass a failing one. The rows run at 20, 30 and 60 Hz.
/// </para>
/// </remarks>
public sealed class BrakingCheckTests
{
    private const string Scenario = "US1.2";
    private const string BehaviorCheckFailed = "BehaviorCheckFailed";

    /// <summary>v, the speed at the start of step s: the placeholders' top speed, m/s.</summary>
    private const float BrakeFromSpeed = 20f;

    /// <summary>The placeholders' braking deceleration b, m/s².</summary>
    private const float BrakeDeceleration = 8f;

    /// <summary>v² / (2b), m.</summary>
    private const double IdealDistance = 25.0;

    private const double AccelerateSeconds = 3.0;
    private const double BrakeSeconds = 3.0;
    private const float StartZ = 70f;
    private const float BrakeStartZ = 100f;
    private const float LaneX = 100f;
    private const float CentreY = 0.89f;
    private const float Compression = 0.109f;

    /// <summary>The creeping row's braking time to its creeping speed, s.</summary>
    private const double CreepBrakeSeconds = 2.5;

    /// <summary>The creeping row's lowest speed, above the 0.1 m/s rest speed, m/s.</summary>
    private const float CreepSpeed = 0.2f;

    /// <summary>The swerving row's sideways step at its middle braking step, m.</summary>
    private const float SwerveX = 0.5f;

    /// <summary>The rows, in order.</summary>
    private static readonly BrakingRow[] AllRows =
    [
        new("stops at exactly 120% of v²/(2b)", RowKind.Stops, 30.0, Outcome.Pass),
        new("stops at 120.01% of v²/(2b)", RowKind.Stops, 30.003, Outcome.DistanceFails),
        new("never drops below 0.1 m/s", RowKind.Creeps, 0.0, Outcome.RestFails),
        new("tilts past 10° while braking", RowKind.Tilts, 30.0, Outcome.TiltFails),
        new("a swerve makes the path 0.4 m longer than the 29.9 m displacement", RowKind.Swerves, 29.9, Outcome.DistanceFails),
    ];

    /// <summary>The committed selection configuration.</summary>
    private static readonly Lazy<SelectionConfig> Thresholds = new(LoadSelection);

    /// <summary>Each row at 20, 30 and 60 Hz.</summary>
    public static TheoryData<string, int> Cases => TestRates.WithRateLast(AllRows.Select(r => r.Name).ToArray());

    /// <summary>
    /// US1 scenario 2: Given a vehicle at 20 m/s at the start of step s with the brake held from s, b = 8 m/s²
    /// and the committed selection configuration, at the row's rate, When <c>BrakingCheck.Evaluate</c> reads the
    /// row's trajectory with step s, Then a path length of exactly 120% of v² / (2b) (30 m) from the start of
    /// step s to the first step below 0.1 m/s passes; 120.01% fails with the measured fraction of v² / (2b) and
    /// bound 1.2; never dropping below 0.1 m/s fails with the lowest speed (0.2 m/s) and bound 0.1; tilting
    /// 10.01° at one braking step fails with that tilt and bound 10; and a path whose displacement is 29.9 m
    /// but whose length, with a 0.5 m swerve, is above 30 m fails with the path length's fraction, because the
    /// distance is the path length of the chassis position, not its displacement. Each failure is
    /// <c>BehaviorCheckFailed</c> for scenario US1.2.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void PassesOnlyWhenItStopsWithinTheIdealDistanceBand(string row, int hz)
    {
        var definition = AllRows.Single(r => r.Name == row);
        var vehicles = Compile(hz);
        Assert.Equal(BrakeFromSpeed, vehicles.TopSpeed);
        Assert.Equal(BrakeDeceleration, vehicles.BrakeDeceleration);
        var selection = Thresholds.Value;
        var built = Build(definition, hz);

        var result = BrakingCheck.Evaluate(built.Trajectory.InitialState, built.Trajectory.Records, vehicles, selection, built.BrakeStep);

        Assert.Equal(Scenario, result.Scenario);
        var label = $"{row} at {hz} Hz";
        if (definition.Expected == Outcome.Pass)
        {
            Assert.True(result.Verdict == CheckVerdict.Pass, $"{label}: the verdict is {result.Verdict} ({result.Failure}), not Pass");
            Assert.Null(result.Failure);
            return;
        }

        Assert.True(result.Verdict == CheckVerdict.Fail, $"{label}: the verdict is {result.Verdict}, not Fail");
        var failure = Assert.IsType<CheckFailure>(result.Failure);
        Assert.Equal(BehaviorCheckFailed, failure.Reason);
        var (measured, bound) = definition.Expected switch
        {
            Outcome.DistanceFails => (built.PathLength / IdealDistance, (double)selection.Braking.MaxDistanceFraction),
            Outcome.RestFails => ((double)CreepSpeed, (double)selection.Braking.RestSpeed),
            _ => (SyntheticTrajectories.TiltDegrees(SyntheticTrajectories.AxisAngle(1.0, 0.0, 0.0, 10.01)), (double)selection.Acceleration.MaxTiltDeg),
        };
        Assert.True(
            System.Math.Abs(failure.Measured - measured) <= 1e-9 * System.Math.Max(1.0, measured),
            $"{label}: the failure's measured value is {failure.Measured:R}, not {measured:R}");
        Assert.Equal(bound, failure.Bound);
        if (definition.Expected == Outcome.DistanceFails)
        {
            Assert.True(built.PathLength > 30.0, $"{label}: the row's path is {built.PathLength} m, not above 120% of 25 m");
        }
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// The row's trajectory at <paramref name="hz"/>, the step s the brake is held from, and the path length
    /// from the start of step s to the rest step (0 for the creeping row, which never rests).
    /// </summary>
    private static BuiltRow Build(BrakingRow row, int hz)
    {
        var accelerate = (int)(AccelerateSeconds * hz);
        var frames = new List<VehicleRecord>();
        for (var k = 0; k <= accelerate; k++)
        {
            var u = (double)k / accelerate;
            frames.Add(Vehicle(LaneX, k == accelerate ? BrakeStartZ : (float)(StartZ + (30.0 * u * u)), k == accelerate ? BrakeFromSpeed : (float)(BrakeFromSpeed * u)));
        }

        var brakeFrom = frames.Count - 1;
        var restAt = -1;
        if (row.Kind == RowKind.Creeps)
        {
            var braking = (int)(CreepBrakeSeconds * hz);
            var end = 0f;
            for (var j = 1; j <= braking; j++)
            {
                var u = (double)j / braking;
                var z = (float)(BrakeStartZ + (CreepBrakeSeconds * ((BrakeFromSpeed * u) - ((BrakeFromSpeed - CreepSpeed) * u * u / 2.0))));
                frames.Add(Vehicle(LaneX, z, j == braking ? CreepSpeed : (float)(BrakeFromSpeed - ((BrakeFromSpeed - CreepSpeed) * u))));
                end = z;
            }

            for (var j = 1; j <= hz; j++)
            {
                frames.Add(Vehicle(LaneX, (float)(end + ((double)CreepSpeed * j / hz)), CreepSpeed));
            }
        }
        else
        {
            var braking = (int)(BrakeSeconds * hz);
            var middle = braking / 2;
            var tilt = SyntheticTrajectories.AxisAngle(1.0, 0.0, 0.0, 10.01);
            for (var j = 1; j <= braking; j++)
            {
                var u = (double)j / braking;
                var z = j == braking ? (float)(BrakeStartZ + row.Distance) : (float)(BrakeStartZ + (row.Distance * ((2.0 * u) - (u * u))));
                var x = row.Kind == RowKind.Swerves && j == middle ? LaneX + SwerveX : LaneX;
                var vehicle = Vehicle(x, z, j == braking ? 0f : (float)(BrakeFromSpeed * (1.0 - u)));
                frames.Add(row.Kind == RowKind.Tilts && j == middle ? vehicle with { Orientation = tilt } : vehicle);
            }

            restAt = frames.Count - 1;
            var rest = frames[^1];
            for (var j = 1; j <= hz; j++)
            {
                frames.Add(rest);
            }
        }

        var path = 0.0;
        for (var k = brakeFrom + 1; k <= restAt; k++)
        {
            var (ax, ay, az) = frames[k - 1].Position;
            var (bx, by, bz) = frames[k].Position;
            path += System.Math.Sqrt(Square((double)bx - ax) + Square((double)by - ay) + Square((double)bz - az));
        }

        var trajectory = SyntheticTrajectories.Build(hz, 0, [.. frames.Select(f => new VehicleFrame([f]))]);
        return new BuiltRow(trajectory, checked((uint)(brakeFrom + 1)), path);
    }

    /// <summary>Vehicle 1 upright and facing +Z at (<paramref name="x"/>, 0.89, <paramref name="z"/>), moving +Z at <paramref name="speed"/>, four wheels in contact.</summary>
    private static VehicleRecord Vehicle(float x, float z, float speed) => new()
    {
        Id = 1,
        Position = (x, CentreY, z),
        LinearVelocity = (0f, 0f, speed),
        Wheels = SyntheticTrajectories.Wheels(contact: 1, compression: Compression),
    };

    private static double Square(double value) => value * value;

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

    private enum RowKind
    {
        /// <summary>Brakes to rest over <see cref="BrakingRow.Distance"/> m.</summary>
        Stops,

        /// <summary>Brakes to 0.2 m/s and creeps on for 1 s, never at rest.</summary>
        Creeps,

        /// <summary><see cref="Stops"/>, tilted 10.01° about +X at the middle braking step.</summary>
        Tilts,

        /// <summary><see cref="Stops"/>, 0.5 m to the side at the middle braking step.</summary>
        Swerves,
    }

    private enum Outcome
    {
        Pass,
        DistanceFails,
        RestFails,
        TiltFails,
    }

    /// <summary>A row: its name, its kind, its stopping displacement D (m) and the outcome it expects.</summary>
    private sealed record BrakingRow(string Name, RowKind Kind, double Distance, Outcome Expected);

    /// <summary>A built row: the trajectory, the step s the brake is held from, and the path length from the start of s to rest.</summary>
    private sealed record BuiltRow(SyntheticTrajectory Trajectory, uint BrakeStep, double PathLength);
}
