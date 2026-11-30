using MmoEngine.SimCore.Vehicles.Selection.Config;

namespace MmoEngine.SimCore.Vehicles.Server.Checks;

/// <summary>
/// US1 scenario 6's oracle (FR-011, FR-012; specs/016-vehicle-physics-selection/research.md R20): "Given two vehicles
/// coasting into each other head-on, side-on or rear-on at the scenario's stated speeds, When they meet, Then the
/// check passes only if three things hold. First, the vehicle contact event for the pair appears exactly at the first
/// step at which their chassis' oriented-box separation, computed from the canonical state (FR-011), is at most the
/// contact tolerance. Second, their penetration depth, by the same computation, is at most the contact tolerance at
/// every step. Third, within 3 steps of the contact event, their closing speed is at most 10% of what it was the step
/// before the event." The first clause tests the core's derivation of the event, the other two the engine.
/// </summary>
/// <remarks>
/// <para>
/// It reads only the canonical states, for every pair of vehicles (A the lower ID, B the higher), over the committed
/// steps. The separation is the core's <c>ChassisBox.Separation</c>
/// of the two committed poses, and the penetration max(0, −separation). A pair meets when a step's separation is at
/// most <c>vehicles.ContactTolerance</c> (s*, the first such step) or a step's <c>events.vehicleContacts</c> holds it
/// (e*, the first such step). The closing speed at a step is (v_A − v_B)·u, u the unit vector from A's centre of mass
/// to B's, all from that step's state.
/// </para>
/// <para>
/// The clauses, in the order they fail, each <c>BehaviorCheckFailed</c>: some pair meets (<c>contactPairs</c>, at
/// least <c>minContactPairs</c>, 1; else <c>no contact</c>); for each pair that meets, in pair order, e* − s* is 0
/// (<c>contactEventOffsetSteps</c>; else <c>contact event not at the first step within the tolerance</c>, naming s*,
/// or e* when no step is within the tolerance; a missing step counts as one past the last); the largest penetration
/// of any pair at any step (<c>maxPenetration</c>) is at most <c>contactTolerance</c> (else
/// <c>penetration above the tolerance</c>, naming the first step above it); and, in a run of exactly two vehicles, the
/// scenario's Given, when the pair has an event and was closing the step before it, the least closing speed over steps
/// e* to e* + <c>collision.withinSteps</c> over the closing speed at e* − 1 (<c>closingSpeedFraction</c>, 0 when it
/// does not apply) is at most <c>collision.maxClosingSpeedFraction</c> (else <c>closing speed above the bound</c>,
/// naming e*).
/// </para>
/// <para>
/// The closing-speed clause is not applied to a run of more vehicles, such as <c>pile-up</c>: its vehicles meet in a
/// pinwheel, each front against a neighbour's side, and slide past one another, so the centre-to-centre closing speed of
/// a pair need not fall even when every contact is resolved (plan.md, the T072 decision). The event and penetration
/// clauses hold for every pair of every run.
/// </para>
/// </remarks>
public static class CollisionCheck
{
    /// <summary>The scenario.</summary>
    public const string Scenario = "US1.6";

    /// <summary>The condition when no pair of vehicles meets.</summary>
    public const string NoContactCondition = "no contact";

    /// <summary>The condition when the contact event is not at the first step within the tolerance.</summary>
    public const string EventCondition = "contact event not at the first step within the tolerance";

    /// <summary>The condition when a pair penetrates by more than the tolerance: the fault table's detail for <c>vehicles-pass-through</c>.</summary>
    public const string PenetrationCondition = "penetration above the tolerance";

    /// <summary>The condition when the closing speed does not fall within the window.</summary>
    public const string ClosingCondition = "closing speed above the bound";

    /// <summary>Evaluates the run whose initial state and layout 2 records are given.</summary>
    /// <exception cref="ArgumentNullException">A configuration is null.</exception>
    /// <exception cref="ArgumentException">The states are not a version 2 run.</exception>
    public static CheckResult Evaluate(ReadOnlySpan<byte> initialState, ReadOnlySpan<byte> records, CompiledVehicleConfig vehicles, SelectionConfig selection)
    {
        ArgumentNullException.ThrowIfNull(vehicles);
        ArgumentNullException.ThrowIfNull(selection);
        var track = CheckStates.Read(initialState, records);
        var tolerance = (double)vehicles.ContactTolerance;
        var within = (int)selection.Collision.WithinSteps;
        var maxClosing = (double)selection.Collision.MaxClosingSpeedFraction;
        var bounds = Bounds(vehicles, selection);

        var steps = track.Steps;
        var count = track.Initial.Vehicles.Length;
        var pastLast = steps.Count == 0 ? track.Initial.Step + 1 : steps[^1].Step + 1;
        var contactPairs = 0;
        CheckFailure? eventFailure = null;
        var eventOffset = 0.0;
        var deepest = 0.0;
        uint? firstAbove = null;
        var worstClosing = 0.0;
        uint? closingStep = null;
        for (var a = 0; a < count; a++)
        {
            for (var b = a + 1; b < count; b++)
            {
                var pair = Pair(track, a, b, vehicles, tolerance, within, closingApplies: count == 2);
                deepest = System.Math.Max(deepest, pair.Deepest);
                if (pair.FirstAbove is { } above && (firstAbove is null || above < firstAbove))
                {
                    firstAbove = above;
                }

                if (pair.Within is null && pair.Event is null)
                {
                    continue;
                }

                contactPairs++;
                if (eventFailure is null && pair.Within != pair.Event)
                {
                    eventOffset = (double)(pair.Event ?? pastLast) - (pair.Within ?? pastLast);
                    eventFailure = CheckResults.Behavior(EventCondition, eventOffset, 0.0, pair.Within ?? pair.Event);
                }

                if (pair.ClosingFraction is { } fraction && (closingStep is null || fraction > worstClosing))
                {
                    worstClosing = fraction;
                    closingStep = pair.Event;
                }
            }
        }

        var measured = CheckValues.Of(
            ("contactEventOffsetSteps", eventOffset),
            ("maxPenetration", deepest),
            ("closingSpeedFraction", worstClosing),
            ("contactPairs", contactPairs));
        CheckFailure? failure;
        if (contactPairs == 0)
        {
            failure = CheckResults.Behavior(NoContactCondition, 0.0, 1.0, null);
        }
        else if (eventFailure is not null)
        {
            failure = eventFailure;
        }
        else if (deepest > tolerance)
        {
            failure = CheckResults.Behavior(PenetrationCondition, deepest, tolerance, firstAbove);
        }
        else if (worstClosing > maxClosing)
        {
            failure = CheckResults.Behavior(ClosingCondition, worstClosing, maxClosing, closingStep);
        }
        else
        {
            failure = null;
        }

        return CheckResults.Of(Scenario, measured, bounds, failure);
    }

    /// <summary>The check's bounds, each its configured value.</summary>
    internal static CheckValues Bounds(CompiledVehicleConfig vehicles, SelectionConfig selection)
    {
        ArgumentNullException.ThrowIfNull(vehicles);
        ArgumentNullException.ThrowIfNull(selection);
        return CheckValues.Of(
            ("contactEventOffsetSteps", 0.0),
            ("contactTolerance", (double)vehicles.ContactTolerance),
            ("maxClosingSpeedFraction", (double)selection.Collision.MaxClosingSpeedFraction),
            ("minContactPairs", 1.0));
    }

    /// <summary>One pair's s*, e*, deepest penetration and its first step above the tolerance, and its closing-speed fraction when <paramref name="closingApplies"/>.</summary>
    private static PairOutcome Pair(CheckTrack track, int a, int b, CompiledVehicleConfig vehicles, double tolerance, int within, bool closingApplies)
    {
        var steps = track.Steps;
        uint? withinStep = null;
        int eventIndex = -1;
        var deepest = 0.0;
        uint? firstAbove = null;
        for (var i = 0; i < steps.Count; i++)
        {
            var frame = steps[i];
            var first = frame.Vehicles[a];
            var second = frame.Vehicles[b];
            var separation = (double)ChassisBox.Separation(
                first.Position,
                first.Orientation,
                second.Position,
                second.Orientation,
                vehicles.ChassisHalfExtents,
                vehicles.ChassisOffsetY);
            var penetration = System.Math.Max(0.0, -separation);
            deepest = System.Math.Max(deepest, penetration);
            if (firstAbove is null && penetration > tolerance)
            {
                firstAbove = frame.Step;
            }

            if (withinStep is null && separation <= tolerance)
            {
                withinStep = frame.Step;
            }

            if (eventIndex < 0 && frame.Contacts.Contains((first.Id, second.Id)))
            {
                eventIndex = i;
            }
        }

        double? fraction = null;
        if (closingApplies && eventIndex >= 0)
        {
            var before = Closing(track.Before(eventIndex), a, b);
            if (before > 0.0)
            {
                var least = double.PositiveInfinity;
                for (var i = eventIndex; i <= System.Math.Min(eventIndex + within, steps.Count - 1); i++)
                {
                    least = System.Math.Min(least, Closing(steps[i], a, b));
                }

                fraction = least / before;
            }
        }

        return new PairOutcome(withinStep, eventIndex < 0 ? null : steps[eventIndex].Step, deepest, firstAbove, fraction);
    }

    /// <summary>The pair's closing speed in <paramref name="frame"/>: (v_A − v_B)·u, u the unit vector from A's centre of mass to B's.</summary>
    private static double Closing(CheckFrame frame, int a, int b)
    {
        var first = frame.Vehicles[a];
        var second = frame.Vehicles[b];
        var apart = D3.Of(second.Position) - D3.Of(first.Position);
        if (D3.Length(apart) == 0.0)
        {
            return 0.0;
        }

        return D3.Dot(D3.Of(first.LinearVelocity) - D3.Of(second.LinearVelocity), D3.Normalised(apart));
    }

    private sealed record PairOutcome(uint? Within, uint? Event, double Deepest, uint? FirstAbove, double? ClosingFraction);
}
