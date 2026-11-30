using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Vehicles.Selection.Config;

namespace MmoEngine.SimCore.Vehicles.Server.Checks;

/// <summary>
/// US1 scenario 7's oracle (FR-011; specs/016-vehicle-physics-selection/research.md R20): "Given a vehicle driven at
/// top speed into a static wall thinner than its travel in one step, When it is stepped, Then the check passes only if
/// the vehicle never passes through the wall: its chassis never ends a step past the wall's far face, measured against
/// the core's collision world."
/// </summary>
/// <remarks>
/// It reads only the canonical states and <paramref name="world"/>, in <see cref="double"/> from their float bits.
/// The wall is the axis-aligned bounds of mesh <c>wallMeshId</c>'s vertices; its far face is the bounds' face
/// perpendicular to the approach and farther along it (<see cref="MeshBounds.ApproachFrom"/>, from vehicle 0's
/// initial position), and its extent is the bounds' range, inclusive, on Y and the other horizontal axis. A chassis
/// corner is one of the oriented box's eight (<see cref="CheckGeometry.Corners"/>). <c>maxPastFarFace</c> is the
/// largest signed distance past the far-face plane of any vehicle's corner inside the extent over the committed steps
/// (negative when none passes it; when no corner is ever inside the extent, the largest of any corner's, at most 0),
/// at most <c>maxPastFarFace</c>, 0. A failure, <c>BehaviorCheckFailed</c> with the condition <c>past the far face</c>,
/// names the first step a corner inside the extent ends past the plane and measures how far past it that step's
/// farthest such corner is.
/// </remarks>
public static class ThinWallCheck
{
    /// <summary>The scenario.</summary>
    public const string Scenario = "US1.7";

    /// <summary>The condition, the fault table's detail for <c>no-continuous-collision</c>.</summary>
    public const string PastFarFaceCondition = "past the far face";

    /// <summary>Evaluates the run whose initial state and layout 2 records are given, over the collision world it ran on and its wall mesh.</summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">The states are not a version 2 run with a vehicle, or the world holds no mesh <paramref name="wallMeshId"/>.</exception>
    public static CheckResult Evaluate(
        ReadOnlySpan<byte> initialState,
        ReadOnlySpan<byte> records,
        CompiledVehicleConfig vehicles,
        SelectionConfig selection,
        CollisionWorld world,
        uint wallMeshId)
    {
        ArgumentNullException.ThrowIfNull(vehicles);
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(world);
        var track = CheckStates.Read(initialState, records);
        if (track.Initial.Vehicles.Length == 0)
        {
            throw new ArgumentException("The run holds no vehicle.", nameof(initialState));
        }

        var wall = MeshBounds.Of(world, wallMeshId);
        var approach = wall.ApproachFrom(track.Initial.Vehicles[0].Position);
        var inside = double.NegativeInfinity;
        var any = double.NegativeInfinity;
        uint? failedStep = null;
        var failedBy = 0.0;
        foreach (var frame in track.Steps)
        {
            var stepInside = double.NegativeInfinity;
            foreach (var vehicle in frame.Vehicles)
            {
                foreach (var corner in CheckGeometry.Corners(vehicle, vehicles))
                {
                    var past = approach.Past(corner);
                    any = System.Math.Max(any, past);
                    if (wall.WithinExtent(corner, approach))
                    {
                        stepInside = System.Math.Max(stepInside, past);
                    }
                }
            }

            inside = System.Math.Max(inside, stepInside);
            if (failedStep is null && stepInside > 0.0)
            {
                failedStep = frame.Step;
                failedBy = stepInside;
            }
        }

        var maxPast = double.IsNegativeInfinity(inside) ? System.Math.Min(0.0, double.IsNegativeInfinity(any) ? 0.0 : any) : inside;
        var failure = failedStep is null ? null : CheckResults.Behavior(PastFarFaceCondition, failedBy, 0.0, failedStep);
        return CheckResults.Of(Scenario, CheckValues.Of(("maxPastFarFace", maxPast)), Bounds(vehicles, selection), failure);
    }

    /// <summary>The check's bound: no corner past the far face.</summary>
    internal static CheckValues Bounds(CompiledVehicleConfig vehicles, SelectionConfig selection)
    {
        ArgumentNullException.ThrowIfNull(vehicles);
        ArgumentNullException.ThrowIfNull(selection);
        return CheckValues.Of(("maxPastFarFace", 0.0));
    }
}
