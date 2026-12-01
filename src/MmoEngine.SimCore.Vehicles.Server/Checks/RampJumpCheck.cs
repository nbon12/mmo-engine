using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Vehicles.Selection.Config;

namespace MmoEngine.SimCore.Vehicles.Server.Checks;

/// <summary>
/// US1 scenario 5's oracle (FR-011; specs/016-vehicle-physics-selection/research.md R20): "Given a ramp in the static
/// meshes, approached at the scenario's stated speed, When the vehicle drives up it, Then the check passes only if the
/// vehicle leaves the ramp's lip with all four wheels out of contact: the run of steps with no wheel in contact starts
/// within 4 steps of the step at which the chassis centre crosses the lip, because the rear wheels leave it after the
/// centre does and a step's wheel contacts are those of the rays cast at its start. It must land beyond the lip
/// without penetrating the terrain or meshes by more than the contact tolerance, measured against the core's
/// collision world. And it must be upright with all four wheels in contact
/// within 2 seconds of landing."
/// </summary>
/// <remarks>
/// <para>
/// It reads only the canonical states and <paramref name="world"/>, for vehicle 0, its chassis centre being the
/// state's position. The lip is the plane of the ramp mesh's axis-aligned bounds that is perpendicular to the
/// approach and farther along it (<see cref="MeshBounds.ApproachFrom"/>, from the initial state's position). The
/// crossing step is the first committed step whose centre is past the lip; the airborne run is the first maximal run
/// of committed steps from the crossing step on with all four wheels' <c>contact</c> 0; the landing step is the first
/// step after the run with a wheel in contact; and the settled step is the first step from landing on with all four
/// wheels in contact and a tilt of at most <c>acceleration.maxTiltDeg</c>.
/// </para>
/// <para>
/// The clauses, in the order they fail, each <c>BehaviorCheckFailed</c>: an airborne run exists
/// (<c>airbornePhases</c> at least <c>minAirbornePhases</c>, 1; else <c>no airborne phase</c>, which a vehicle that
/// never crosses the lip also fails); it starts within <c>landing.lipAirborneWithinSteps</c> of the crossing
/// (<c>lipAirborneOffsetSteps</c>; else <c>airborne late after the lip</c>, naming the run's first step); the vehicle
/// lands before the stream ends (<c>landings</c> at least <c>minLandings</c>, 1; else <c>no landing</c>); it lands
/// past the lip (<c>landingPastLipMetres</c> above 0; else <c>landed short of the lip</c>, naming the landing step);
/// from the landing step to the last, its <see cref="WorldPenetration"/> is at most <c>contactTolerance</c>
/// (<c>landingPenetration</c>; else <c>penetration above the tolerance</c>, naming the first step above it); and it
/// settles within <c>maxSettleSteps</c> = ⌈<c>landing.settleSeconds</c> × rate⌉ steps of landing (<c>settleSteps</c>,
/// the settled step minus the landing step, or the steps from landing to past the last step when it never settles;
/// else <c>not settled within the bound</c>, naming the landing step).
/// </para>
/// <para>
/// A failed check still reports every value the run reached (contracts/selection-report.md#check-values): the
/// landing and settling values are left out only when the vehicle never lands (<c>landings</c> 0), and every value
/// but <c>airbornePhases</c> only when it never leaves the ramp airborne. So a late airborne run that lands reports
/// all six values, its failure still the late clause.
/// </para>
/// </remarks>
public static class RampJumpCheck
{
    /// <summary>The scenario.</summary>
    public const string Scenario = "US1.5";

    /// <summary>The condition when no step from the lip crossing on has all four wheels out of contact: the fault table's detail for <c>sticks-to-ramp</c>.</summary>
    public const string NoAirborneCondition = "no airborne phase";

    /// <summary>The condition when the airborne run starts too late after the crossing.</summary>
    public const string LateCondition = "airborne late after the lip";

    /// <summary>The condition when the vehicle is still airborne at the stream's last step.</summary>
    public const string NoLandingCondition = "no landing";

    /// <summary>The condition when the vehicle lands before the lip.</summary>
    public const string ShortCondition = "landed short of the lip";

    /// <summary>The condition when the landing penetrates by more than the tolerance.</summary>
    public const string PenetrationCondition = "penetration above the tolerance";

    /// <summary>The condition when the vehicle does not settle in time.</summary>
    public const string NotSettledCondition = "not settled within the bound";

    private const int AllWheels = 4;

    /// <summary>Evaluates the run whose initial state and layout 2 records are given, over the collision world it ran on and its ramp mesh.</summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">The states are not a version 2 run with a vehicle, or the world holds no mesh <paramref name="rampMeshId"/>.</exception>
    public static CheckResult Evaluate(
        ReadOnlySpan<byte> initialState,
        ReadOnlySpan<byte> records,
        CompiledVehicleConfig vehicles,
        SelectionConfig selection,
        CollisionWorld world,
        uint rampMeshId)
    {
        ArgumentNullException.ThrowIfNull(vehicles);
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentNullException.ThrowIfNull(world);
        var track = CheckStates.Read(initialState, records);
        if (track.Initial.Vehicles.Length == 0)
        {
            throw new ArgumentException("The run holds no vehicle.", nameof(initialState));
        }

        var lipWithin = (double)selection.Landing.LipAirborneWithinSteps;
        var tolerance = (double)vehicles.ContactTolerance;
        var maxTilt = (double)selection.Acceleration.MaxTiltDeg;
        var maxSettle = CheckGeometry.Steps(selection.Landing.SettleSeconds, vehicles.StepRateHz);
        var bounds = Bounds(vehicles, selection);

        var steps = track.Steps;
        var approach = MeshBounds.Of(world, rampMeshId).ApproachFrom(track.Initial.Vehicles[0].Position);
        var crossing = IndexOf(steps, 0, frame => approach.Past(D3.Of(frame.Vehicles[0].Position)) > 0.0);
        var airborne = crossing < 0 ? -1 : IndexOf(steps, crossing, frame => frame.Vehicles[0].WheelsInContact == 0);
        if (airborne < 0)
        {
            return Failed(CheckValues.Of(("airbornePhases", 0.0)), bounds, NoAirborneCondition, 0.0, 1.0, null);
        }

        var offset = (double)(airborne - crossing);
        var late = offset > lipWithin
            ? CheckResults.Behavior(LateCondition, offset, lipWithin, steps[airborne].Step)
            : null;
        var landing = IndexOf(steps, airborne, frame => frame.Vehicles[0].WheelsInContact > 0);
        if (landing < 0)
        {
            return CheckResults.Of(
                Scenario,
                CheckValues.Of(("lipAirborneOffsetSteps", offset), ("airbornePhases", 1.0), ("landings", 0.0)),
                bounds,
                late ?? CheckResults.Behavior(NoLandingCondition, 0.0, 1.0, null));
        }

        var pastLip = approach.Past(D3.Of(steps[landing].Vehicles[0].Position));
        var penetration = new WorldPenetration(world, vehicles);
        var deepest = 0.0;
        uint? firstAbove = null;
        var settled = -1;
        for (var i = landing; i < steps.Count; i++)
        {
            var vehicle = steps[i].Vehicles[0];
            var depth = penetration.Of(vehicle);
            deepest = System.Math.Max(deepest, depth);
            if (firstAbove is null && depth > tolerance)
            {
                firstAbove = steps[i].Step;
            }

            if (settled < 0 && vehicle.WheelsInContact == AllWheels && CheckGeometry.TiltDegrees(vehicle.Orientation) <= maxTilt)
            {
                settled = i;
            }
        }

        var settleSteps = (double)((settled < 0 ? steps.Count : settled) - landing);
        var measured = CheckValues.Of(
            ("lipAirborneOffsetSteps", offset),
            ("landingPastLipMetres", pastLip),
            ("landingPenetration", deepest),
            ("settleSteps", settleSteps),
            ("airbornePhases", 1.0),
            ("landings", 1.0));

        // The late clause fails first, but a run that landed still reports every value it reached.
        var failure = late ?? LandedFailure(pastLip, deepest, tolerance, firstAbove, settled, settleSteps, maxSettle, steps[landing].Step);
        return CheckResults.Of(Scenario, measured, bounds, failure);
    }

    /// <summary>The check's bounds, each its configured value; <c>maxSettleSteps</c> at the vehicles' rate.</summary>
    internal static CheckValues Bounds(CompiledVehicleConfig vehicles, SelectionConfig selection)
    {
        ArgumentNullException.ThrowIfNull(vehicles);
        ArgumentNullException.ThrowIfNull(selection);
        return CheckValues.Of(
            ("lipAirborneWithinSteps", (double)selection.Landing.LipAirborneWithinSteps),
            ("contactTolerance", (double)vehicles.ContactTolerance),
            ("maxSettleSteps", CheckGeometry.Steps(selection.Landing.SettleSeconds, vehicles.StepRateHz)),
            ("minAirbornePhases", 1.0),
            ("minLandings", 1.0));
    }

    /// <summary>
    /// The first failing clause of a run that left the lip in time and landed: short of the lip (naming the landing
    /// step), the penetration (naming the first step above the tolerance), then settling (naming the landing step).
    /// </summary>
    private static CheckFailure? LandedFailure(
        double pastLip,
        double deepest,
        double tolerance,
        uint? firstAbove,
        int settled,
        double settleSteps,
        double maxSettle,
        uint landingStep)
    {
        if (!(pastLip > 0.0))
        {
            return CheckResults.Behavior(ShortCondition, pastLip, 0.0, landingStep);
        }

        if (deepest > tolerance)
        {
            return CheckResults.Behavior(PenetrationCondition, deepest, tolerance, firstAbove);
        }

        return settled < 0 || settleSteps > maxSettle
            ? CheckResults.Behavior(NotSettledCondition, settleSteps, maxSettle, landingStep)
            : null;
    }

    private static CheckResult Failed(CheckValues measured, CheckValues bounds, string condition, double value, double bound, uint? step) =>
        CheckResults.Of(Scenario, measured, bounds, CheckResults.Behavior(condition, value, bound, step));

    /// <summary>The index of the first step at or after <paramref name="from"/> that <paramref name="holds"/>, or −1.</summary>
    private static int IndexOf(IReadOnlyList<CheckFrame> steps, int from, Func<CheckFrame, bool> holds)
    {
        for (var i = from; i < steps.Count; i++)
        {
            if (holds(steps[i]))
            {
                return i;
            }
        }

        return -1;
    }
}
