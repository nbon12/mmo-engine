using MmoEngine.SimCore.Vehicles.Selection.Config;

namespace MmoEngine.SimCore.Vehicles.Server.Checks;

/// <summary>
/// US1 scenario 1's oracle (FR-011; specs/016-vehicle-physics-selection/research.md R20): "Given a vehicle at rest on
/// flat terrain and the throttle held for 10 seconds, When it is stepped at 30 Hz, Then the check passes only if the
/// vehicle reaches at least 95% of the configured top speed, never exceeds the top speed by more than 2%, stays
/// upright (the chassis up axis within 10 degrees of world up), and has all four wheels in contact with the ground
/// at every step after the first second."
/// </summary>
/// <remarks>
/// It reads only the canonical states, in <see cref="double"/> from their float bits, over vehicle 0's first
/// ⌈<c>acceleration.durationSeconds</c> × rate⌉ committed steps: the speed is the horizontal centre-of-mass speed;
/// <c>fractionOfTopSpeed</c> is the largest speed over the top speed (at least <c>minFractionOfTopSpeed</c>);
/// <c>overshootFraction</c> is max(0, largest speed − top speed) over the top speed (at most
/// <c>maxOvershootFraction</c>); <c>maxTiltDeg</c> is the largest angle between the chassis up axis and world up (at
/// most <c>acceleration.maxTiltDeg</c>); and <c>wheelsInContact</c> is the fewest wheels in contact at a step after
/// the first ⌈<c>acceleration.wheelContactAfterSeconds</c> × rate⌉ steps (at least <c>minWheelsInContact</c>, 4).
/// The clauses fail in that order, each <c>BehaviorCheckFailed</c>; a failure names the first step its clause
/// fails at, except the top speed fraction, which no one step decides.
/// </remarks>
public static class AccelerationCheck
{
    /// <summary>The scenario.</summary>
    public const string Scenario = "US1.1";

    /// <summary>The wheels a vehicle has, all of which must be in contact after the first second.</summary>
    private const double AllWheels = 4.0;

    /// <summary>Evaluates the run whose initial state and layout 2 records are given.</summary>
    /// <exception cref="ArgumentNullException">A configuration is null.</exception>
    /// <exception cref="ArgumentException">The states are not a version 2 run with a vehicle.</exception>
    public static CheckResult Evaluate(ReadOnlySpan<byte> initialState, ReadOnlySpan<byte> records, CompiledVehicleConfig vehicles, SelectionConfig selection)
    {
        ArgumentNullException.ThrowIfNull(vehicles);
        ArgumentNullException.ThrowIfNull(selection);
        var track = CheckStates.Read(initialState, records);
        if (track.Initial.Vehicles.Length == 0)
        {
            throw new ArgumentException("The run holds no vehicle.", nameof(initialState));
        }

        var settings = selection.Acceleration;
        var hz = vehicles.StepRateHz;
        var window = System.Math.Min(CheckGeometry.Steps(settings.DurationSeconds, hz), track.Steps.Count);
        var contactAfter = CheckGeometry.Steps(settings.WheelContactAfterSeconds, hz);
        var topSpeed = (double)vehicles.TopSpeed;
        var minFraction = (double)settings.MinFractionOfTopSpeed;
        var maxOvershoot = (double)settings.MaxOvershootFraction;
        var maxTilt = (double)settings.MaxTiltDeg;

        var fastest = 0.0;
        var tilt = 0.0;
        var wheels = AllWheels;
        uint? overshootStep = null;
        uint? tiltStep = null;
        uint? wheelStep = null;
        for (var k = 1; k <= window; k++)
        {
            var frame = track.Steps[k - 1];
            var vehicle = frame.Vehicles[0];
            var speed = CheckGeometry.HorizontalSpeed(vehicle);
            fastest = System.Math.Max(fastest, speed);
            if (overshootStep is null && Overshoot(speed, topSpeed) > maxOvershoot)
            {
                overshootStep = frame.Step;
            }

            var stepTilt = CheckGeometry.TiltDegrees(vehicle.Orientation);
            tilt = System.Math.Max(tilt, stepTilt);
            if (tiltStep is null && stepTilt > maxTilt)
            {
                tiltStep = frame.Step;
            }

            if (k > contactAfter && vehicle.WheelsInContact < AllWheels)
            {
                wheels = System.Math.Min(wheels, vehicle.WheelsInContact);
                wheelStep ??= frame.Step;
            }
        }

        var fraction = fastest / topSpeed;
        var overshoot = Overshoot(fastest, topSpeed);
        var measured = CheckValues.Of(
            ("fractionOfTopSpeed", fraction),
            ("overshootFraction", overshoot),
            ("maxTiltDeg", tilt),
            ("wheelsInContact", wheels));
        var bounds = Bounds(vehicles, selection);

        CheckFailure? failure = null;
        if (fraction < minFraction)
        {
            failure = Behavior("below the top speed fraction", fraction, minFraction, null);
        }
        else if (overshoot > maxOvershoot)
        {
            failure = Behavior("overshoot above the bound", overshoot, maxOvershoot, overshootStep);
        }
        else if (tilt > maxTilt)
        {
            failure = Behavior("tilted past the bound", tilt, maxTilt, tiltStep);
        }
        else if (wheels < AllWheels)
        {
            failure = Behavior("a wheel out of contact after the first second", wheels, AllWheels, wheelStep);
        }

        return CheckResults.Of(Scenario, measured, bounds, failure);
    }

    /// <summary>The check's bounds, each its configured value.</summary>
    internal static CheckValues Bounds(CompiledVehicleConfig vehicles, SelectionConfig selection)
    {
        ArgumentNullException.ThrowIfNull(vehicles);
        ArgumentNullException.ThrowIfNull(selection);
        return CheckValues.Of(
            ("minFractionOfTopSpeed", (double)selection.Acceleration.MinFractionOfTopSpeed),
            ("maxOvershootFraction", (double)selection.Acceleration.MaxOvershootFraction),
            ("maxTiltDeg", (double)selection.Acceleration.MaxTiltDeg),
            ("minWheelsInContact", AllWheels));
    }

    private static double Overshoot(double speed, double topSpeed) => System.Math.Max(0.0, speed - topSpeed) / topSpeed;

    private static CheckFailure Behavior(string condition, double measured, double bound, uint? step) =>
        CheckResults.Behavior(condition, measured, bound, step);
}
