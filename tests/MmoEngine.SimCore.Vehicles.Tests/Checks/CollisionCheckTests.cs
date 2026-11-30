using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Config;
using MmoEngine.SimCore.Vehicles.Server.Checks;
using MmoEngine.SimCore.Vehicles.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Checks;

/// <summary>
/// US1 scenario 6's oracle (FR-011, FR-012, specs/016-vehicle-physics-selection/research.md R20): "Given two
/// vehicles coasting into each other head-on, side-on or rear-on at the scenario's stated speeds, When they
/// meet, Then the check passes only if three things hold. First, the vehicle contact event for the pair appears
/// exactly at the first step at which their chassis' oriented-box separation, computed from the canonical state
/// (FR-011), is at most the contact tolerance. Second, their penetration depth, by the same computation, is at
/// most the contact tolerance at every step. Third, within 3 steps of the contact event, their closing speed is
/// at most 10% of what it was the step before the event." Each row is a synthetic trajectory
/// (<see cref="SyntheticTrajectories"/>) of two vehicles that sets exactly the clause it decides; no engine steps
/// it. The first clause tests the core's derivation of the event (research R20), the other two the engine.
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contracts, settled here (tasks.md T054, T071), in
/// <c>MmoEngine.SimCore.Vehicles.Server.Checks</c>:
/// <c>CollisionCheck.Evaluate(ReadOnlySpan&lt;byte&gt; initialState, ReadOnlySpan&lt;byte&gt; records, CompiledVehicleConfig vehicles, SelectionConfig selection)</c>,
/// the shape of <c>AccelerationCheck.Evaluate</c> (see <see cref="AccelerationCheckTests"/>). It returns a
/// <c>CheckResult</c> with <c>Scenario</c> <c>"US1.6"</c>; <c>Measured</c> holding
/// <c>contactEventOffsetSteps</c>, <c>maxPenetration</c> (m) and <c>closingSpeedFraction</c>, and
/// <c>Bounds</c> holding <c>contactEventOffsetSteps</c> (0), <c>contactTolerance</c>
/// (<c>vehicles.ContactTolerance</c>) and <c>maxClosingSpeedFraction</c>
/// (<c>collision.maxClosingSpeedFraction</c>); and on a failure a <c>CheckFailure</c> whose <c>Reason</c> is
/// <c>"BehaviorCheckFailed"</c> and whose <c>Condition</c> is
/// <c>"contact event not at the first step within the tolerance"</c>,
/// <c>"penetration above the tolerance"</c> (the fault table's detail for <c>vehicles-pass-through</c>) or
/// <c>"closing speed above the bound"</c>, the first that fails in that order. <c>Condition</c> is an addition
/// to the <c>CheckFailure</c> of <see cref="AccelerationCheckTests"/>, as in
/// <see cref="TerrainPenetrationCheckTests"/>.
/// </para>
/// <para>
/// The clauses, for every pair of vehicles (A the lower ID, B the higher), over the committed steps: the
/// separation is the core's <c>ChassisBox.Separation</c> of the two committed poses (centres of mass,
/// orientations, the configured half-extents and offset; the separating-axis test the core derives the events
/// with), and the penetration is max(0, −separation). The first step within the tolerance, s*, is the first
/// committed step whose separation is at most <c>vehicles.ContactTolerance</c>; the event step e* is the first
/// committed step whose <c>events.vehicleContacts</c> holds the pair; <c>contactEventOffsetSteps</c> is
/// e* − s*, which must be 0 (a failure names s*; a missing event fails too). <c>maxPenetration</c> is the
/// largest penetration at any step, at most the tolerance (a failure names the first step above it). The closing
/// speed at step k is (v_A − v_B)·u, with u the unit vector from A's centre of mass to B's, all from step k's
/// committed state; <c>closingSpeedFraction</c> is the least closing speed over steps e* to
/// e* + <c>collision.withinSteps</c> (inclusive) over the closing speed at step e* − 1, at most
/// <c>collision.maxClosingSpeedFraction</c> (a failure names e*). The check reads every step the trajectory
/// holds, which runs 15 steps past the event, so the window has committed before anything is asserted.
/// </para>
/// <para>
/// Every row runs at 30 Hz for 30 steps, the pair closing at 10 m/s in the arena: head-on (A heading +Z at
/// 5 m/s, B heading −Z at 5 m/s), side-on (A heading +X at 10 m/s into B's left side, B at rest heading +Z) and
/// rear-on (both heading +Z, A at 12.5 m/s behind B at 2.5 m/s). Their separation is 0.2 m at step 14 and
/// −0.01 m at step 15, the first step within the tolerance, which carries the pair's contact event; it is minus
/// the tolerance at step 16, −0.02, −0.015 and then −0.01 m. Their closing speed is 6, 4 and 3 m/s at steps 15
/// to 17 and 1 m/s, exactly 10% of the 10 m/s before the event, at step 18, then 0. A row moves one of these:
/// the event one step early, one step late or missing; step 16's penetration 2⁻¹⁰ m past the tolerance; step 18's
/// closing speed 10.01% of the speed before the event; or 10% reached only at step 19. The rows compile a contact
/// tolerance of 2⁻⁵ m (0.03125, inside the field's bounds), as tasks.md T020's tie rows do, so the head-on and
/// rear-on penetrations along Z are exact (282.46875 − 278 − 4.5 = −0.03125): their measured penetration equals
/// the tolerance bit for bit. The side-on pair's heading of 90° is not exact in float, so its at-tolerance step
/// sits 20 µm inside the tolerance and is measured within 10 µm. The configurations are the committed
/// <c>simcore/vehicles/config/default.json</c> (with that tolerance) and <c>simcore/vehicles/selection.json</c>,
/// read-only.
/// </para>
/// </remarks>
public sealed class CollisionCheckTests
{
    private const string Scenario = "US1.6";
    private const string BehaviorCheckFailed = "BehaviorCheckFailed";
    private const string EventCondition = "contact event not at the first step within the tolerance";
    private const string PenetrationCondition = "penetration above the tolerance";
    private const string ClosingCondition = "closing speed above the bound";

    private const int Hz = 30;
    private const int Steps = 30;

    /// <summary>The first step within the tolerance, which carries the contact event.</summary>
    private const int EventStep = 15;

    /// <summary>The step whose penetration is the run's largest.</summary>
    private const int DeepestStep = EventStep + 1;

    /// <summary>The rows' contact tolerance, 2⁻⁵ m: the head-on and rear-on penetrations along Z at it are exact.</summary>
    private const float Tolerance = 0.03125f;

    /// <summary>How far past the tolerance the penetration row's step 16 sits, m: 2⁻¹⁰, exact on the arena's float grid.</summary>
    private const double OverBy = 0.0009765625;

    /// <summary>The side-on pair's step 16 sits this far inside the tolerance, and its penetration is measured within half of it, m.</summary>
    private const double SideInside = 2e-5;
    private const double SideResolution = 1e-5;

    /// <summary>The closing speed before the event, m/s.</summary>
    private const double ClosingBefore = 10.0;

    /// <summary>The pair's separation before the event, at step 14, m, and at the event, m.</summary>
    private const double GapBefore = 0.2;
    private const double GapAtEvent = -0.01;

    /// <summary>The arena point the pairs meet at.</summary>
    private const float ArenaX = 100f;
    private const float ArenaZ = 280f;
    private const float StopZ = 278f;

    /// <summary>Heading −Z: a half turn about +Y, exact.</summary>
    private static readonly (float X, float Y, float Z, float W) HeadingBack = (0f, 1f, 0f, 0f);

    /// <summary>The committed vehicle placeholders.</summary>
    private static readonly Lazy<VehicleConfig> Placeholders = new(LoadVehicleConfig);

    /// <summary>The committed selection configuration.</summary>
    private static readonly Lazy<SelectionConfig> Thresholds = new(LoadSelection);

    /// <summary>How the pair meets.</summary>
    public enum Kind
    {
        HeadOn,
        Side,
        Rear,
    }

    /// <summary>Which clause a row moves off its bound; <see cref="Case.Baseline"/> moves none.</summary>
    public enum Case
    {
        /// <summary>Every clause at its bound: the event at s*, step 16's penetration at the tolerance, 10% at step 18.</summary>
        Baseline,
        EventOneStepEarly,
        EventOneStepLate,
        NoEvent,
        PenetrationPastTheTolerance,
        ClosingSpeedTenPointZeroOnePercent,
        ClosingSpeedTenPercentOnlyAtFourSteps,
    }

    /// <summary>One row per kind and case.</summary>
    public static TheoryData<Kind, Case> Cases
    {
        get
        {
            var data = new TheoryData<Kind, Case>();
            foreach (var kind in Enum.GetValues<Kind>())
            {
                foreach (var row in Enum.GetValues<Case>())
                {
                    data.Add(kind, row);
                }
            }

            return data;
        }
    }

    /// <summary>
    /// US1 scenario 6: Given the row's head-on, side-on or rear-on trajectory at 30 Hz, the committed placeholders
    /// with a 2⁻⁵ m contact tolerance and the committed selection configuration, When
    /// <c>CollisionCheck.Evaluate</c> reads it, Then the state's contact event at exactly the first step whose
    /// oriented-box separation is at most the tolerance passes, and one step early or late, or none, fails
    /// <c>BehaviorCheckFailed</c> for US1.6 naming that step (measured offset −1 or +1, bound 0); a penetration
    /// by the same computation of at most the tolerance at every step passes (measured at the tolerance), and one
    /// above it fails, measured that penetration, bound the tolerance, naming its step; and a closing speed within
    /// 3 steps of the event of at most 10% of the step before the event passes (measured 0.1), while 10.01%, or
    /// 10% reached only at the fourth step, fails, measured the least fraction in the window, bound 0.1, naming the
    /// event step.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void ContactEventPenetrationAndClosingSpeedEachDecide(Kind kind, Case row)
    {
        var config = Placeholders.Value.Clone();
        config.ContactTolerance = Tolerance;
        var vehicles = CompiledVehicleConfig.Create(config, Hz);
        var selection = Thresholds.Value;
        var within = (int)selection.Collision.WithinSteps;
        Assert.Equal(3, within);
        var bound = (double)vehicles.ContactTolerance;
        var exact = kind != Kind.Side;
        var deepest = row == Case.PenetrationPastTheTolerance ? bound + OverBy : exact ? bound : bound - SideInside;

        var frames = Frames(kind, row, vehicles, deepest);
        AssertTheArrangement(kind, row, frames, vehicles, deepest, within);
        var trajectory = SyntheticTrajectories.Build(Hz, 0, frames);
        Assert.Equal(Steps, trajectory.Steps.Count);

        var result = CollisionCheck.Evaluate(trajectory.InitialState, trajectory.Records, vehicles, selection);

        var label = $"{kind} {row}";
        Assert.Equal(Scenario, result.Scenario);
        Assert.Equal(0.0, Assert.Contains("contactEventOffsetSteps", result.Bounds));
        Assert.Equal(bound, Assert.Contains("contactTolerance", result.Bounds));
        Assert.Equal((double)selection.Collision.MaxClosingSpeedFraction, Assert.Contains("maxClosingSpeedFraction", result.Bounds));
        var maxPenetration = Assert.Contains("maxPenetration", result.Measured);
        if (exact)
        {
            Assert.Equal(deepest, maxPenetration);
        }
        else
        {
            Close(deepest, maxPenetration, SideResolution, $"{label}: measured maxPenetration");
        }

        var fraction = ClosingAt(kind, row, EventStep + within) / ClosingBefore;
        switch (row)
        {
            case Case.Baseline:
                Assert.True(result.Verdict == CheckVerdict.Pass, $"{label}: the verdict is {result.Verdict} ({result.Failure}), not Pass");
                Assert.Null(result.Failure);
                Assert.Equal(0.0, Assert.Contains("contactEventOffsetSteps", result.Measured));
                Assert.Equal(0.1, Assert.Contains("closingSpeedFraction", result.Measured));
                Assert.True(maxPenetration <= bound, $"{label}: measured maxPenetration {maxPenetration:R} is above the bound {bound:R}");
                break;
            case Case.EventOneStepEarly:
            case Case.EventOneStepLate:
                {
                    var failure = AssertFailure(label, result, EventCondition);
                    Assert.Equal(row == Case.EventOneStepEarly ? -1.0 : 1.0, failure.Measured);
                    Assert.Equal(0.0, failure.Bound);
                    Assert.Equal((uint)EventStep, failure.Step);
                    break;
                }

            case Case.NoEvent:
                {
                    var failure = AssertFailure(label, result, EventCondition);
                    Assert.Equal(0.0, failure.Bound);
                    Assert.Equal((uint)EventStep, failure.Step);
                    break;
                }

            case Case.PenetrationPastTheTolerance:
                {
                    var failure = AssertFailure(label, result, PenetrationCondition);
                    if (exact)
                    {
                        Assert.Equal(deepest, failure.Measured);
                    }
                    else
                    {
                        Close(deepest, failure.Measured, SideResolution, $"{label}: the failure's measured penetration");
                    }

                    Assert.Equal(bound, failure.Bound);
                    Assert.Equal((uint)DeepestStep, failure.Step);
                    break;
                }

            default:
                {
                    var failure = AssertFailure(label, result, ClosingCondition);
                    var least = row == Case.ClosingSpeedTenPercentOnlyAtFourSteps ? 0.15 : fraction;
                    Assert.True(least > 0.1, $"{label}: the arranged least fraction {least:R} is not above 10%");
                    Close(least, failure.Measured, 1e-12, $"{label}: the failure's measured closing-speed fraction");
                    Assert.Equal((double)selection.Collision.MaxClosingSpeedFraction, failure.Bound);
                    Assert.Equal((uint)EventStep, failure.Step);
                    break;
                }
        }
    }

    // ---------------------------------------------------------------- the trajectories

    /// <summary>The row's frames: frame 0 the initial state, frame k step k, two vehicles each.</summary>
    private static VehicleFrame[] Frames(Kind kind, Case row, CompiledVehicleConfig vehicles, double deepest)
    {
        var restHeight = (float)((double)-vehicles.WheelAttach[0].Y + vehicles.SuspensionRestLength + vehicles.WheelRadius - vehicles.SpawnCompression);
        var eventFrame = row switch
        {
            Case.EventOneStepEarly => EventStep - 1,
            Case.EventOneStepLate => EventStep + 1,
            Case.NoEvent => -1,
            _ => EventStep,
        };
        var frames = new VehicleFrame[Steps + 1];
        for (var k = 0; k <= Steps; k++)
        {
            var gap = Gap(k, deepest);
            var (speedA, speedB) = Speeds(kind, row, k);
            VehicleRecord a;
            VehicleRecord b;
            switch (kind)
            {
                case Kind.HeadOn:
                    {
                        // Along Z: the separation is (zB − zA) − 4.5; A stops at z = 278 from the event on.
                        var zA = k < EventStep ? StopZ - ((EventStep - k) * 5.0 / Hz) : StopZ;
                        a = Vehicle(1, (ArenaX, restHeight, (float)zA), SyntheticTrajectories.Identity, (0f, 0f, speedA));
                        b = Vehicle(2, (ArenaX, restHeight, (float)(zA + 4.5 + gap)), HeadingBack, (0f, 0f, speedB));
                        break;
                    }

                case Kind.Side:
                    {
                        // Along X: A's front (half-length 2.25) meets B's left side (half-width 1); B stays at x = 100.
                        a = Vehicle(1, ((float)(ArenaX - 3.25 - gap), restHeight, ArenaZ), SyntheticTrajectories.Heading(90.0), (speedA, 0f, 0f));
                        b = Vehicle(2, (ArenaX, restHeight, ArenaZ), SyntheticTrajectories.Identity, (speedB, 0f, 0f));
                        break;
                    }

                default:
                    {
                        // Along Z: A behind B; A moves 0.125 m a step from the event on, so every pose stays exact.
                        var zA = k < EventStep ? StopZ - ((EventStep - k) * 12.5 / Hz) : StopZ + ((k - EventStep) * 0.125);
                        a = Vehicle(1, (ArenaX, restHeight, (float)zA), SyntheticTrajectories.Identity, (0f, 0f, speedA));
                        b = Vehicle(2, (ArenaX, restHeight, (float)(zA + 4.5 + gap)), SyntheticTrajectories.Identity, (0f, 0f, speedB));
                        break;
                    }
            }

            frames[k] = new VehicleFrame([a, b], k == eventFrame ? new[] { new VehicleContactRecord(1, 2) } : null);
        }

        return frames;
    }

    /// <summary>The pair's designed separation at frame k, m: closing at 10 m/s to 0.2 at step 14, −0.01 at step 15, minus the deepest at 16, then −0.02, −0.015, −0.01.</summary>
    private static double Gap(int k, double deepest) => k switch
    {
        < EventStep => GapBefore + ((EventStep - 1 - k) * ClosingBefore / Hz),
        EventStep => GapAtEvent,
        DeepestStep => -deepest,
        EventStep + 2 => -0.02,
        EventStep + 3 => -0.015,
        _ => -0.01,
    };

    /// <summary>A's and B's speeds along the axis of approach at frame k, each a float.</summary>
    private static (float A, float B) Speeds(Kind kind, Case row, int k)
    {
        // The closing speed: 10 before the event, then 6, 4, 3, the row's step-18 value, and 0 (1 at step 19 for the late row).
        var late = row == Case.ClosingSpeedTenPercentOnlyAtFourSteps;
        var tenPointZeroOne = row == Case.ClosingSpeedTenPointZeroOnePercent;
        return kind switch
        {
            Kind.HeadOn => k switch
            {
                < EventStep => (5f, -5f),
                EventStep => (3f, -3f),
                EventStep + 1 => (2f, -2f),
                EventStep + 2 => (1.5f, -1.5f),
                EventStep + 3 => late ? (0.75f, -0.75f) : tenPointZeroOne ? (0.5005f, -0.5005f) : (0.5f, -0.5f),
                EventStep + 4 when late => (0.5f, -0.5f),
                _ => (0f, 0f),
            },
            Kind.Side => k switch
            {
                < EventStep => (10f, 0f),
                EventStep => (7f, 1f),
                EventStep + 1 => (6f, 2f),
                EventStep + 2 => (5.5f, 2.5f),
                EventStep + 3 => late ? (5.75f, 4.25f) : tenPointZeroOne ? (5.501f, 4.5f) : (5.5f, 4.5f),
                EventStep + 4 when late => (5.5f, 4.5f),
                _ => (5f, 5f),
            },
            _ => k switch
            {
                < EventStep => (12.5f, 2.5f),
                EventStep => (8f, 2f),
                EventStep + 1 => (7f, 3f),
                EventStep + 2 => (6.5f, 3.5f),
                EventStep + 3 => late ? (5.75f, 4.25f) : tenPointZeroOne ? (5.501f, 4.5f) : (5.5f, 4.5f),
                EventStep + 4 when late => (5.5f, 4.5f),
                _ => (5f, 5f),
            },
        };
    }

    /// <summary>The closing speed at frame k, (v_A − v_B) along the axis of approach, in double from the floats.</summary>
    private static double ClosingAt(Kind kind, Case row, int k)
    {
        var (a, b) = Speeds(kind, row, k);
        return (double)a - b;
    }

    private static VehicleRecord Vehicle(uint id, (float X, float Y, float Z) position, (float X, float Y, float Z, float W) orientation, (float X, float Y, float Z) velocity) => new()
    {
        Id = id,
        Position = position,
        Orientation = orientation,
        LinearVelocity = velocity,
        Wheels = SyntheticTrajectories.Wheels(contact: 1, compression: 0.109f),
    };

    /// <summary>
    /// The arrangement, through the core's <c>ChassisBox</c>: every step before 15 is more than the tolerance
    /// apart (0.1 m more at step 14), every step from 15 on within it, step 16 the deepest at the row's
    /// penetration, the closing speed before the event 10 m/s, and the window's speeds the row's.
    /// </summary>
    private static void AssertTheArrangement(Kind kind, Case row, VehicleFrame[] frames, CompiledVehicleConfig vehicles, double deepest, int within)
    {
        var tolerance = (double)vehicles.ContactTolerance;
        var penetrations = new double[Steps + 1];
        for (var k = 0; k <= Steps; k++)
        {
            var a = frames[k].Vehicles[0];
            var b = frames[k].Vehicles[1];
            var separation = (double)ChassisBox.Separation(
                new Vec3(a.Position.X, a.Position.Y, a.Position.Z),
                new Quat(a.Orientation.X, a.Orientation.Y, a.Orientation.Z, a.Orientation.W),
                new Vec3(b.Position.X, b.Position.Y, b.Position.Z),
                new Quat(b.Orientation.X, b.Orientation.Y, b.Orientation.Z, b.Orientation.W),
                vehicles.ChassisHalfExtents,
                vehicles.ChassisOffsetY);
            penetrations[k] = System.Math.Max(0.0, -separation);
            if (k < EventStep)
            {
                Assert.True(separation > tolerance + (k == EventStep - 1 ? 0.1 : 0.0), $"{kind} {row}: frame {k}'s separation {separation:R} is not apart");
            }
            else
            {
                Assert.True(separation <= tolerance, $"{kind} {row}: frame {k}'s separation {separation:R} is above the tolerance {tolerance:R}");
            }
        }

        Assert.Equal(DeepestStep, Array.IndexOf(penetrations, penetrations.Max()));
        if (kind == Kind.Side)
        {
            Close(deepest, penetrations[DeepestStep], SideResolution / 2.0, $"{kind} {row}: the arranged deepest penetration");
        }
        else
        {
            Assert.Equal(deepest, penetrations[DeepestStep]);
        }

        Assert.Equal(ClosingBefore, ClosingAt(kind, row, EventStep - 1));
        Assert.True(within + 1 < Steps - EventStep, $"{kind} {row}: the trajectory ends before the closing-speed window has committed");
    }

    // ---------------------------------------------------------------- assertions and configuration

    private static CheckFailure AssertFailure(string label, CheckResult result, string condition)
    {
        Assert.True(result.Verdict == CheckVerdict.Fail, $"{label}: the verdict is {result.Verdict}, not Fail");
        var failure = Assert.IsType<CheckFailure>(result.Failure);
        Assert.Equal(BehaviorCheckFailed, failure.Reason);
        Assert.Equal(condition, failure.Condition);
        return failure;
    }

    private static void Close(double expected, double actual, double tolerance, string what) =>
        Assert.True(System.Math.Abs(actual - expected) <= tolerance, $"{what} is {actual:R}, not {expected:R} within {tolerance}");

    /// <summary>The committed <c>simcore/vehicles/config/default.json</c>'s vehicle section, bound.</summary>
    private static VehicleConfig LoadVehicleConfig()
    {
        var load = SimConfigJson.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "config", "default.json"));
        Assert.Empty(load.Errors);
        return Assert.IsType<VehicleConfig>(load.VehicleConfig);
    }

    /// <summary>The committed <c>simcore/vehicles/selection.json</c>, checked.</summary>
    private static SelectionConfig LoadSelection()
    {
        var load = SelectionConfigValidator.Check(RepoPaths.ReadAllText("simcore", "vehicles", "selection.json"));
        Assert.Empty(load.Errors);
        return Assert.IsType<SelectionConfig>(load.Config);
    }
}
