using MmoEngine.SimCore.Vehicles.Selection.Config;

namespace MmoEngine.SimCore.Vehicles.Server.Checks;

/// <summary>
/// US1 scenario 2's oracle (FR-011; specs/016-vehicle-physics-selection/research.md R20): "Given a vehicle driven to
/// its top speed on flat terrain, When the brake is held from step s onward, Then the check passes only if the
/// vehicle comes to rest (speed below 0.1 m/s) and stays upright. Its stopping distance must be at most 120% of
/// v² / (2b). Here v is its speed at the start of step s, and b is the configured braking deceleration. The stopping
/// distance is the path length of the chassis position, from the start of step s to the first step at rest."
/// </summary>
/// <remarks>
/// It reads only the canonical states, in <see cref="double"/> from their float bits, for vehicle 0: v is the
/// horizontal centre-of-mass speed in the state step s starts from, b <c>vehicles.BrakeDeceleration</c>; the rest
/// step is the first step from s on whose speed is below <c>braking.restSpeed</c>, and <c>speedAtRest</c> is its
/// speed (with no rest step, the lowest speed from s on, and the check fails <c>not at rest</c>);
/// <c>distanceFraction</c> is the summed distance between consecutive positions from the state before s to the rest
/// step (to the last step when there is none) over v² / (2b), at most <c>braking.maxDistanceFraction</c>; and
/// <c>maxTiltDeg</c> is the largest tilt from s to the rest step (to the last step when there is none), at most
/// <c>acceleration.maxTiltDeg</c>, the selection configuration's one tilt bound. The clauses fail in that order, each
/// <c>BehaviorCheckFailed</c>; the distance names the rest step and the tilt the first step past its bound. Step s is
/// the caller's: the first step whose command holds the brake, which the stream's commands give and the state does not.
/// </remarks>
public static class BrakingCheck
{
    /// <summary>The scenario.</summary>
    public const string Scenario = "US1.2";

    /// <summary>Evaluates the run whose initial state and layout 2 records are given, the brake held from <paramref name="brakeStep"/>.</summary>
    /// <exception cref="ArgumentNullException">A configuration is null.</exception>
    /// <exception cref="ArgumentException">The states are not a version 2 run with a vehicle.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="brakeStep"/> is not a committed step of the run.</exception>
    public static CheckResult Evaluate(ReadOnlySpan<byte> initialState, ReadOnlySpan<byte> records, CompiledVehicleConfig vehicles, SelectionConfig selection, uint brakeStep)
    {
        ArgumentNullException.ThrowIfNull(vehicles);
        ArgumentNullException.ThrowIfNull(selection);
        var track = CheckStates.Read(initialState, records);
        if (track.Initial.Vehicles.Length == 0)
        {
            throw new ArgumentException("The run holds no vehicle.", nameof(initialState));
        }

        var first = (long)brakeStep - track.Initial.Step - 1;
        if (first < 0 || first >= track.Steps.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(brakeStep), brakeStep, "The brake step is not a committed step of the run.");
        }

        var restSpeed = (double)selection.Braking.RestSpeed;
        var maxFraction = (double)selection.Braking.MaxDistanceFraction;
        var maxTilt = (double)selection.Acceleration.MaxTiltDeg;
        var start = track.Before((int)first).Vehicles[0];
        var v = CheckGeometry.HorizontalSpeed(start);
        var ideal = (v * v) / (2.0 * vehicles.BrakeDeceleration);

        var path = 0.0;
        var previous = start.Position;
        var lowest = double.PositiveInfinity;
        var tilt = 0.0;
        uint? tiltStep = null;
        uint? restStep = null;
        var speedAtRest = 0.0;
        for (var i = (int)first; i < track.Steps.Count; i++)
        {
            var frame = track.Steps[i];
            var vehicle = frame.Vehicles[0];
            path += CheckGeometry.Distance(previous, vehicle.Position);
            previous = vehicle.Position;
            var stepTilt = CheckGeometry.TiltDegrees(vehicle.Orientation);
            tilt = System.Math.Max(tilt, stepTilt);
            if (tiltStep is null && stepTilt > maxTilt)
            {
                tiltStep = frame.Step;
            }

            var speed = CheckGeometry.HorizontalSpeed(vehicle);
            lowest = System.Math.Min(lowest, speed);
            if (speed < restSpeed)
            {
                restStep = frame.Step;
                speedAtRest = speed;
                break;
            }
        }

        var fraction = ideal > 0.0 ? path / ideal : path > 0.0 ? double.MaxValue : 0.0;
        var measured = CheckValues.Of(
            ("distanceFraction", fraction),
            ("speedAtRest", restStep is null ? lowest : speedAtRest),
            ("maxTiltDeg", tilt));
        var bounds = Bounds(vehicles, selection);

        CheckFailure? failure = null;
        if (restStep is null)
        {
            failure = CheckResults.Behavior("not at rest", lowest, restSpeed, null);
        }
        else if (fraction > maxFraction)
        {
            failure = CheckResults.Behavior("distance above the bound", fraction, maxFraction, restStep);
        }
        else if (tilt > maxTilt)
        {
            failure = CheckResults.Behavior("tilted past the bound", tilt, maxTilt, tiltStep);
        }

        return CheckResults.Of(Scenario, measured, bounds, failure);
    }

    /// <summary>The check's bounds, each its configured value.</summary>
    internal static CheckValues Bounds(CompiledVehicleConfig vehicles, SelectionConfig selection)
    {
        ArgumentNullException.ThrowIfNull(vehicles);
        ArgumentNullException.ThrowIfNull(selection);
        return CheckValues.Of(
            ("maxDistanceFraction", (double)selection.Braking.MaxDistanceFraction),
            ("restSpeed", (double)selection.Braking.RestSpeed),
            ("maxTiltDeg", (double)selection.Acceleration.MaxTiltDeg));
    }
}
