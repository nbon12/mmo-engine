using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Vehicles.Selection.Config;

namespace MmoEngine.SimCore.Vehicles.Server.Checks;

/// <summary>
/// US1 scenario 4's oracle (FR-011; specs/016-vehicle-physics-selection/research.md R20): "Given rolling heightfield
/// terrain, When a vehicle is driven across it at full throttle for 30 seconds, crossing heightfield triangle edges
/// and cell boundaries, Then the check passes only if the chassis and wheels never penetrate the terrain by more than
/// the configured contact tolerance, measured against the core's collision world, and the vehicle ends upright."
/// </summary>
/// <remarks>
/// It reads only the canonical states and <paramref name="world"/>, never the engine it is handed. Over every vehicle
/// and every committed step, <see cref="WorldPenetration"/> measures the wheels' and the chassis box's penetration of
/// the world's static triangles; <c>maxPenetration</c> is the largest (at most <c>contactTolerance</c>, the vehicle
/// configuration's; a failure, <c>penetration above the tolerance</c>, names the first step above it), and
/// <c>finalTiltDeg</c> is the largest tilt at the last committed step (at most <c>acceleration.maxTiltDeg</c>; a
/// failure, <c>not upright at the end</c>, names that step). Each failure is <c>BehaviorCheckFailed</c>.
/// </remarks>
public static class TerrainPenetrationCheck
{
    /// <summary>The scenario.</summary>
    public const string Scenario = "US1.4";

    /// <summary>The penetration clause's condition, the fault table's detail for <c>sinks-on-slopes</c>.</summary>
    public const string PenetrationCondition = "penetration above the tolerance";

    /// <summary>The final tilt clause's condition.</summary>
    public const string UprightCondition = "not upright at the end";

    /// <summary>
    /// Evaluates the run whose initial state and layout 2 records are given, over the collision world it ran on.
    /// <paramref name="engines"/> is the factory every check is handed; this oracle never uses it.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">The states are not a version 2 run with a vehicle.</exception>
    public static CheckResult Evaluate(
        ReadOnlySpan<byte> initialState,
        ReadOnlySpan<byte> records,
        CompiledVehicleConfig vehicles,
        SelectionConfig selection,
        CollisionWorld world,
        IVehicleEngineFactory engines)
    {
        ArgumentNullException.ThrowIfNull(vehicles);
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(engines);
        var track = CheckStates.Read(initialState, records);
        if (track.Initial.Vehicles.Length == 0)
        {
            throw new ArgumentException("The run holds no vehicle.", nameof(initialState));
        }

        var tolerance = (double)vehicles.ContactTolerance;
        var maxTilt = (double)selection.Acceleration.MaxTiltDeg;
        var penetration = new WorldPenetration(world, vehicles);
        var deepest = 0.0;
        uint? firstAbove = null;
        foreach (var frame in track.Steps)
        {
            foreach (var vehicle in frame.Vehicles)
            {
                var depth = penetration.Of(vehicle);
                deepest = System.Math.Max(deepest, depth);
                if (firstAbove is null && depth > tolerance)
                {
                    firstAbove = frame.Step;
                }
            }
        }

        var last = track.Steps.Count == 0 ? track.Initial : track.Steps[^1];
        var finalTilt = last.Vehicles.Max(vehicle => CheckGeometry.TiltDegrees(vehicle.Orientation));
        var measured = CheckValues.Of(("maxPenetration", deepest), ("finalTiltDeg", finalTilt));
        var bounds = Bounds(vehicles, selection);

        CheckFailure? failure = null;
        if (deepest > tolerance)
        {
            failure = CheckResults.Behavior(PenetrationCondition, deepest, tolerance, firstAbove);
        }
        else if (finalTilt > maxTilt)
        {
            failure = CheckResults.Behavior(UprightCondition, finalTilt, maxTilt, last.Step);
        }

        return CheckResults.Of(Scenario, measured, bounds, failure);
    }

    /// <summary>The check's bounds, each its configured value.</summary>
    internal static CheckValues Bounds(CompiledVehicleConfig vehicles, SelectionConfig selection)
    {
        ArgumentNullException.ThrowIfNull(vehicles);
        ArgumentNullException.ThrowIfNull(selection);
        return CheckValues.Of(("contactTolerance", (double)vehicles.ContactTolerance), ("maxTiltDeg", (double)selection.Acceleration.MaxTiltDeg));
    }
}
