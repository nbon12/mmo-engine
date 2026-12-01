using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Config;
using MmoEngine.SimCore.Vehicles.Server.Checks;
using MmoEngine.SimCore.Vehicles.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Checks;

/// <summary>
/// US1 scenario 1's oracle (FR-011, specs/016-vehicle-physics-selection/research.md R20): "Given a vehicle at
/// rest on flat terrain and the throttle held for 10 seconds, When it is stepped at 30 Hz, Then the check
/// passes only if the vehicle reaches at least 95% of the configured top speed, never exceeds the top speed
/// by more than 2%, stays upright (the chassis up axis within 10 degrees of world up), and has all four
/// wheels in contact with the ground at every step after the first second." The check reads only canonical
/// states, so each row is a synthetic trajectory (<see cref="SyntheticTrajectories"/>) that sets exactly the
/// clause it decides and keeps every other clause holding; no engine steps it.
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contracts, settled here (tasks.md T049, T071; the other check tests
/// call the same shapes): in <c>MmoEngine.SimCore.Vehicles.Server.Checks</c>,
/// <c>AccelerationCheck.Evaluate(ReadOnlySpan&lt;byte&gt; initialState, ReadOnlySpan&lt;byte&gt; records, CompiledVehicleConfig vehicles, SelectionConfig selection)</c>
/// reads the initial canonical version 2 state and the run's layout 2 step records packed back to back
/// (contracts/vehicle-formats.md#step-record-version-2, what <c>StreamRunner.Run</c> returns), takes the rate
/// from <c>vehicles.StepRateHz</c>, the top speed from <c>vehicles.TopSpeed</c> and the thresholds from
/// <c>selection.Acceleration</c>, and checks vehicle 0 over the first ⌈<c>durationSeconds</c> × rate⌉ steps. It
/// returns a <c>CheckResult</c>: <c>Scenario</c> (<c>"US1.1"</c>); <c>Verdict</c>, a <c>CheckVerdict</c>
/// (<c>Pass</c>, <c>Fail</c>, and <c>NotRun</c> for checks that did not run); <c>Measured</c> and
/// <c>Bounds</c>, each an <c>IReadOnlyDictionary&lt;string, double&gt;</c> keyed by the selection report's
/// names (contracts/selection-report.md, the <c>checks[]</c> example: measured <c>fractionOfTopSpeed</c>,
/// <c>overshootFraction</c> and <c>maxTiltDeg</c>, bounds <c>minFractionOfTopSpeed</c>,
/// <c>maxOvershootFraction</c> and <c>maxTiltDeg</c>); and <c>Failure</c>, null when the verdict is
/// <c>Pass</c>, otherwise a <c>CheckFailure</c> for the failing clause: <c>Reason</c> (the FR-037 reason code
/// as text, <c>"BehaviorCheckFailed"</c>), <c>Measured</c> and <c>Bound</c> (the <c>BehaviorCheckFailed</c>
/// detail <c>{scenario, measured, bound}</c> with the result's <c>Scenario</c>), and <c>Step</c>, the step
/// the clause failed at where it names one, else null.
/// </para>
/// <para>
/// The clauses, computed in <see cref="double"/> from the states' <see cref="float"/> bits (research R20):
/// the speed is the horizontal centre-of-mass speed √(vx² + vz²); the fraction is the largest speed over the
/// top speed (bound <c>minFractionOfTopSpeed</c>, at least); the overshoot is max(0, largest speed − top
/// speed) over the top speed (bound <c>maxOvershootFraction</c>, at most); the tilt is the angle between the
/// chassis up axis and world up, the orientation normalised by |q|², as
/// <see cref="SyntheticTrajectories.TiltDegrees"/> computes it (bound <c>maxTiltDeg</c>, at most; the largest
/// over the steps is measured); and every step after the first ⌈<c>wheelContactAfterSeconds</c> × rate⌉ steps
/// (30 at 30 Hz, so from step 31) has all four wheels' <c>contact</c> 1, a failure measuring the fewest
/// wheels in contact at such a step with bound 4 and naming the first such step.
/// </para>
/// <para>
/// Every row is 10 s at 30 Hz (300 steps after the initial state at step 0). The vehicle starts at rest,
/// upright, its four wheels in contact; it gains 4 m/s² along +Z until its row's peak speed and holds it to
/// the end. The placeholders' top speed is 20 m/s, so 95% is 19 m/s and 2% over is 20.4 m/s; the peak is
/// 19.6 m/s (98%) unless the row sets the speed. A tilt is applied about +X at step 150 only, and a wheel out
/// of contact is the front left wheel at the one step its row names. The configurations are the committed
/// <c>simcore/vehicles/config/default.json</c> and <c>simcore/vehicles/selection.json</c>, read-only.
/// </para>
/// </remarks>
public sealed class AccelerationCheckTests
{
    private const int Hz = 30;
    private const int Steps = 300;
    private const string Scenario = "US1.1";
    private const string BehaviorCheckFailed = "BehaviorCheckFailed";

    /// <summary>The placeholder top speed every row's speeds are fractions of, m/s.</summary>
    private const float TopSpeed = 20f;

    /// <summary>The rows' acceleration until their peak, m/s².</summary>
    private const double Acceleration = 4.0;

    /// <summary>The peak of the rows that do not set the speed: 98% of top speed.</summary>
    private const float BasePeak = 19.6f;

    /// <summary>The only step a row's tilt is applied at.</summary>
    private const int TiltStep = 150;

    /// <summary>Every wheel's compression, m: about the placeholders' static-equilibrium compression.</summary>
    private const float Compression = 0.109f;

    private const float LaneX = 100f;
    private const float StartZ = 20f;
    private const float CentreY = 0.89f;

    /// <summary>The rows, in order; each sets one clause at or just past its bound.</summary>
    private static readonly AccelerationRow[] AllRows =
    [
        new("reaches exactly 95% of top speed", 19f)
        {
            Reported = new("fractionOfTopSpeed", 19.0 / 20.0, "minFractionOfTopSpeed", 0.95, 1e-12),
        },
        new("reaches 94.99% of top speed", 18.998f)
        {
            Fails = new((double)18.998f / 20.0, 0.95, 1e-12),
        },
        new("2.00% over top speed", 20.4f)
        {
            Reported = new("overshootFraction", ((double)20.4f - 20.0) / 20.0, "maxOvershootFraction", 0.02, 1e-9),
        },
        new("2.01% over top speed", 20.402f)
        {
            Fails = new(((double)20.402f - 20.0) / 20.0, 0.02, 1e-9),
        },
        new("the up axis 10.0° from world up", BasePeak)
        {
            TiltDeg = 10.0,
            Reported = new("maxTiltDeg", SyntheticTrajectories.TiltDegrees(SyntheticTrajectories.AxisAngle(1.0, 0.0, 0.0, 10.0)), "maxTiltDeg", 10.0, 1e-6),
        },
        new("the up axis 10.01° from world up", BasePeak)
        {
            TiltDeg = 10.01,
            Fails = new(SyntheticTrajectories.TiltDegrees(SyntheticTrajectories.AxisAngle(1.0, 0.0, 0.0, 10.01)), 10.0, 1e-6),
        },
        new("one wheel out of contact at step 31, after the first second", BasePeak)
        {
            WheelOutStep = 31,
            Fails = new(3.0, 4.0, 0.0, 31u),
        },
        new("one wheel out of contact at step 32", BasePeak)
        {
            WheelOutStep = 32,
            Fails = new(3.0, 4.0, 0.0, 32u),
        },
        new("one wheel out of contact at step 30, the last step of the first second", BasePeak)
        {
            WheelOutStep = 30,
        },
        new("one wheel out of contact at step 29, within the first second", BasePeak)
        {
            WheelOutStep = 29,
        },
    ];

    /// <summary>The committed vehicle placeholders, compiled at 30 Hz.</summary>
    private static readonly Lazy<CompiledVehicleConfig> Vehicles = new(() => Compile(Hz));

    /// <summary>The committed selection configuration.</summary>
    private static readonly Lazy<SelectionConfig> Thresholds = new(LoadSelection);

    /// <summary>One row per case, by name.</summary>
    public static TheoryData<string> Cases => [.. AllRows.Select(r => r.Name)];

    /// <summary>
    /// US1 scenario 1, each clause at its bound and just past it: Given the row's trajectory at 30 Hz for 10 s
    /// (300 steps) with the committed placeholders and selection configuration, When
    /// <c>AccelerationCheck.Evaluate</c> reads it, Then the verdict is <c>Pass</c> exactly when every clause
    /// holds: reaching exactly 95% of top speed passes (measured fraction 0.95, bound 0.95) and 94.99% fails;
    /// 2.00% over top speed passes and 2.01% fails; the up axis 10.0° from world up passes and 10.01° fails;
    /// one wheel out of contact at step 31, the first step after the first second, or at step 32 fails, naming
    /// that step, and at step 30, the first second's last step, or at step 29 passes. Each failure is
    /// <c>BehaviorCheckFailed</c> for scenario US1.1 with the exact measured value and bound (the fraction
    /// against 0.95, the overshoot against 0.02, the tilt against 10, and 3 wheels in contact against 4 at
    /// step 31 or 32).
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void PassesOnlyWhenEveryClauseHolds(string row)
    {
        var definition = AllRows.Single(r => r.Name == row);
        var vehicles = Vehicles.Value;
        Assert.Equal(TopSpeed, vehicles.TopSpeed);
        Assert.Equal(Hz, vehicles.StepRateHz);
        var trajectory = Trajectory(definition);
        Assert.Equal(Steps, trajectory.Steps.Count);

        var result = AccelerationCheck.Evaluate(trajectory.InitialState, trajectory.Records, vehicles, Thresholds.Value);

        Assert.Equal(Scenario, result.Scenario);
        if (definition.Fails is not { } expected)
        {
            Assert.True(result.Verdict == CheckVerdict.Pass, $"{row}: the verdict is {result.Verdict} ({result.Failure}), not Pass");
            Assert.Null(result.Failure);
            if (definition.Reported is { } reported)
            {
                Close(reported.Measured, Assert.Contains(reported.MeasuredName, result.Measured), reported.Tolerance, $"{row}: measured {reported.MeasuredName}");
                Assert.Equal(reported.Bound, Assert.Contains(reported.BoundName, result.Bounds));
            }

            return;
        }

        Assert.True(result.Verdict == CheckVerdict.Fail, $"{row}: the verdict is {result.Verdict}, not Fail");
        var failure = Assert.IsType<CheckFailure>(result.Failure);
        Assert.Equal(BehaviorCheckFailed, failure.Reason);
        Close(expected.Measured, failure.Measured, expected.Tolerance, $"{row}: the failure's measured value");
        Assert.Equal(expected.Bound, failure.Bound);
        if (expected.Step is { } step)
        {
            Assert.Equal(step, failure.Step);
        }
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>The row's trajectory: frame 0 at rest, then 4 m/s² along +Z to the row's peak, held to step 300.</summary>
    private static SyntheticTrajectory Trajectory(AccelerationRow row)
    {
        var tilt = SyntheticTrajectories.AxisAngle(1.0, 0.0, 0.0, row.TiltDeg);
        var frames = new VehicleFrame[Steps + 1];
        var z = (double)StartZ;
        for (var k = 0; k <= Steps; k++)
        {
            var speed = SpeedAt(k, row.PeakSpeed);
            if (k > 0)
            {
                z += ((double)SpeedAt(k - 1, row.PeakSpeed) + speed) / 2.0 / Hz;
            }

            frames[k] = new VehicleFrame(
            [
                new VehicleRecord
                {
                    Id = 1,
                    Position = (LaneX, CentreY, (float)z),
                    Orientation = row.TiltDeg != 0.0 && k == TiltStep ? tilt : SyntheticTrajectories.Identity,
                    LinearVelocity = (0f, 0f, speed),
                    Wheels = k == row.WheelOutStep
                        ? SyntheticTrajectories.Wheels(frontLeft: false, frontRight: true, rearLeft: true, rearRight: true, compression: Compression)
                        : SyntheticTrajectories.Wheels(contact: 1, compression: Compression),
                },
            ]);
        }

        return SyntheticTrajectories.Build(Hz, 0, frames);
    }

    /// <summary>The speed at frame <paramref name="k"/>: 0 at rest, then 4 m/s² until <paramref name="peak"/>, exactly <paramref name="peak"/> once reached.</summary>
    private static float SpeedAt(int k, float peak) => k == 0 ? 0f : (float)System.Math.Min(peak, Acceleration * k / Hz);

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

    /// <summary>
    /// One row: its name, its peak speed, the tilt applied at step 150 (0 for none), the step its front left
    /// wheel is out of contact at (−1 for none), and either the failure it expects or, for a passing row,
    /// the measured value and bound it expects the result to report.
    /// </summary>
    private sealed record AccelerationRow(string Name, float PeakSpeed)
    {
        public double TiltDeg { get; init; }

        public int WheelOutStep { get; init; } = -1;

        public ExpectedFailure? Fails { get; init; }

        public ExpectedReport? Reported { get; init; }
    }

    /// <summary>A failure's measured value, its bound, the tolerance on the measured value relative to its size, and its step when the clause names one.</summary>
    private sealed record ExpectedFailure(double Measured, double Bound, double Tolerance, uint? Step = null);

    /// <summary>A passing result's measured value and bound, by their report names.</summary>
    private sealed record ExpectedReport(string MeasuredName, double Measured, string BoundName, double Bound, double Tolerance);
}
