using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Config;
using MmoEngine.SimCore.Vehicles.Server.Checks;
using MmoEngine.SimCore.Vehicles.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Checks;

/// <summary>
/// US1 scenario 5's oracle (FR-011, specs/016-vehicle-physics-selection/research.md R20): "Given a ramp in the
/// static meshes, approached at the scenario's stated speed, When the vehicle drives up it, Then the check passes
/// only if the vehicle leaves the ramp's lip with all four wheels out of contact: the run of steps with no wheel
/// in contact starts within 4 steps of the step at which the chassis centre crosses the lip, because the rear
/// wheels leave it after the centre does and a step's wheel contacts are those of the rays cast at its start. It
/// must land beyond the lip without penetrating the terrain or meshes by more than the contact tolerance, measured
/// against the core's collision world. And it must be upright with
/// all four wheels in contact within 2 seconds of landing." Each row is a synthetic trajectory
/// (<see cref="SyntheticTrajectories"/>) over the committed vehicle world's ramp that sets exactly the clause it
/// decides; no engine steps it.
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contracts, settled here (tasks.md T053, T071), in
/// <c>MmoEngine.SimCore.Vehicles.Server.Checks</c>:
/// <c>RampJumpCheck.Evaluate(ReadOnlySpan&lt;byte&gt; initialState, ReadOnlySpan&lt;byte&gt; records, CompiledVehicleConfig vehicles, SelectionConfig selection, CollisionWorld world, uint rampMeshId)</c>,
/// the shape of <c>AccelerationCheck.Evaluate</c> (see <see cref="AccelerationCheckTests"/>) with the core
/// collision world and the ramp's mesh ID (2 in the vehicle world, data-model.md, Vehicle test world). It returns
/// a <c>CheckResult</c> with <c>Scenario</c> <c>"US1.5"</c>; <c>Measured</c> holding
/// <c>lipAirborneOffsetSteps</c>, <c>landingPastLipMetres</c>, <c>landingPenetration</c> and <c>settleSteps</c>
/// and <c>Bounds</c> holding <c>lipAirborneWithinSteps</c> (<c>landing.lipAirborneWithinSteps</c>),
/// <c>contactTolerance</c> (<c>vehicles.ContactTolerance</c>) and <c>maxSettleSteps</c>
/// (⌈<c>landing.settleSeconds</c> × rate⌉); and on a failure a <c>CheckFailure</c> whose <c>Reason</c> is
/// <c>"BehaviorCheckFailed"</c> and whose <c>Condition</c> names the clause: <c>"no airborne phase"</c> (the
/// fault table's detail for <c>sticks-to-ramp</c>), <c>"airborne late after the lip"</c>,
/// <c>"landed short of the lip"</c>, <c>"penetration above the tolerance"</c> or
/// <c>"not settled within the bound"</c>. <c>Condition</c> is an addition to the <c>CheckFailure</c> of
/// <see cref="AccelerationCheckTests"/>, as in <see cref="TerrainPenetrationCheckTests"/>.
/// </para>
/// <para>
/// The clauses, computed in <see cref="double"/> from the states' <see cref="float"/> bits (research R20), on
/// the first vehicle: the lip is the plane of the ramp mesh's axis-aligned bounds that is perpendicular to the
/// approach and farther along it, the approach being the horizontal axis, X or Z, along which the initial
/// state's chassis centre is farther from the bounds' centre, pointing toward the bounds (here x = 430, crossed
/// along +X). The crossing step is the first committed step whose chassis centre is past the lip plane. The
/// airborne run is the first maximal run of committed steps with all four wheels' <c>contact</c> 0 that starts
/// at or after the crossing step; none is <c>no airborne phase</c>, and its first step minus the crossing step,
/// <c>lipAirborneOffsetSteps</c>, is at most <c>lipAirborneWithinSteps</c>, read from the configuration. The
/// landing step is the first step after the run with a wheel in contact; its chassis centre's distance past the
/// lip plane, <c>landingPastLipMetres</c>, is above 0 (bound 0; a failure names the landing step). From the
/// landing step to the last step the chassis and wheel penetration of <see cref="TerrainPenetrationCheckTests"/>,
/// <c>landingPenetration</c>, is at most the tolerance (a failure names the first step above it). The settled
/// step is the first step at or after landing with all four wheels in contact and the tilt of
/// <see cref="TerrainPenetrationCheckTests"/> at most <c>acceleration.maxTiltDeg</c>; <c>settleSteps</c>, the
/// settled step minus the landing step, is at most <c>maxSettleSteps</c> (a failure names the landing step).
/// </para>
/// <para>
/// Every trajectory drives along +X at z = 90, the ramp's centre line, at 15 m/s (the stream's approach speed),
/// heading +X and level throughout unless the row tilts it. Its chassis centre crosses the lip half a step's travel
/// after the step before the crossing, so frame c (c = 1.5 s × rate) is the first past it. It rests at the
/// static-equilibrium height on the flat ground before the ramp; while over the ramp or in flight it is held 0.5 m
/// above the ramp's top, so no ray reaches the ramp and the chassis clears it, its wheels' contact flags saying
/// what the row says: all four before the crossing, the rear two from the crossing to the airborne run, none in the
/// run of 0.5 s, the rear two from landing until it settles, and all four from then on, at rest height on the flat
/// landing ground. A row changes one of these: the run's offset from the crossing, the configured bound (0 in place
/// of the committed 4), the run's flags (the rear wheels kept in contact), the landing's position (the flight
/// reversed so it lands before the lip, over the ramp), the landing's height (one wheel ray's penetration 0.001 m
/// past the tolerance on the flat ground), the settle time, or the chassis's tilt after landing (all four wheels in
/// contact from the landing step on, the chassis rolled about +X and held 0.5 m above rest height while tilted).
/// The configurations are the committed <c>simcore/vehicles/config/default.json</c> and
/// <c>simcore/vehicles/selection.json</c>, read-only, and the world is the committed
/// <c>simcore/vehicles/content/vehicle-world.mmcd</c>. The rows run at 20, 30 and 60 Hz.
/// </para>
/// </remarks>
public sealed class RampJumpCheckTests
{
    private const string Scenario = "US1.5";
    private const string BehaviorCheckFailed = "BehaviorCheckFailed";
    private const string NoAirborne = "no airborne phase";
    private const string LateAirborne = "airborne late after the lip";
    private const string LandedShort = "landed short of the lip";
    private const string Penetration = "penetration above the tolerance";
    private const string NotSettled = "not settled within the bound";

    /// <summary>Every measured value of a run that leaves the lip airborne and lands, in the check's order.</summary>
    private static readonly string[] AllMeasured =
        ["lipAirborneOffsetSteps", "landingPastLipMetres", "landingPenetration", "settleSteps", "airbornePhases", "landings"];

    /// <summary>The ramp's mesh ID in the vehicle world.</summary>
    private const uint RampMeshId = 2;

    /// <summary>The ramp's bounds (data-model.md, Vehicle test world): x ∈ [420, 430], rising 1.6 m to its lip at x = 430, z ∈ [87, 93].</summary>
    private const float RampFootX = 420f;
    private const float RampLipX = 430f;
    private const float RampRise = 1.6f;
    private const float RampMinZ = 87f;
    private const float RampMaxZ = 93f;

    /// <summary>The ramp's centre line, the trajectory's z.</summary>
    private const float LaneZ = 90f;

    /// <summary><c>ramp-jump</c>'s approach speed, m/s.</summary>
    private const double Speed = 15.0;

    /// <summary>How far the held pose's chassis centre is above the ramp's top plus the rest height, m.</summary>
    private const double HeldClearance = 0.5;

    /// <summary>How far before the ramp's foot a resting pose's centre must be: the chassis half-length and 0.5 m.</summary>
    private const double FootClearance = 2.75;

    /// <summary>How far past the tolerance the landing penetration row sits, m.</summary>
    private const double OverBy = 0.001;

    /// <summary>The row's landing penetration is measured within this, m: the flat ground's float pose and ray query resolve 0.2 µm.</summary>
    private const double PenetrationResolution = 1e-6;

    /// <summary>The committed vehicle world, decoded once.</summary>
    private static readonly Lazy<CollisionWorld> VehicleWorld = new(() => CollisionFile.Decode(VehicleRuns.ReadVehicleWorld()));

    /// <summary>The committed vehicle placeholders.</summary>
    private static readonly Lazy<VehicleConfig> Placeholders = new(LoadVehicleConfig);

    /// <summary>The committed selection configuration.</summary>
    private static readonly Lazy<SelectionConfig> Thresholds = new(LoadSelection);

    /// <summary>The rows, in order.</summary>
    private static readonly RampRow[] AllRows =
    [
        new("airborne from the lip-crossing step", Offset: 0) { Passes = true },
        new("airborne from exactly 4 steps after the crossing", Offset: 4) { Passes = true },
        new("airborne from 5 steps after the crossing", Offset: 5) { Fails = LateAirborne },
        new("lipAirborneWithinSteps 0, airborne from the crossing step", Offset: 0) { LipBound = 0m, Passes = true },
        new("lipAirborneWithinSteps 0, airborne from 1 step after the crossing", Offset: 1) { LipBound = 0m, Fails = LateAirborne },
        new("lipAirborneWithinSteps 0, airborne from 3 steps after the crossing", Offset: 3) { LipBound = 0m, Fails = LateAirborne },
        new("no step with all four wheels out of contact", Offset: 2) { RearWheelsStayDown = true, Fails = NoAirborne },
        new("lands short of the lip", Offset: 2) { LandsShort = true, Fails = LandedShort },
        new("lands with a wheel 0.001 m past the contact tolerance", Offset: 2) { LandingOver = true, Fails = Penetration },
        new("settles exactly ⌈2 s × rate⌉ steps after landing", Offset: 2) { Settle = SettleTime.AtBound, Passes = true },
        new("settles one step after ⌈2 s × rate⌉", Offset: 2) { Settle = SettleTime.PastBound, Fails = NotSettled },
        new("four wheels down from landing, tilted 10.01° until one step after ⌈2 s × rate⌉", Offset: 2) { Tilt = TiltTime.PastBound, TiltDeg = 10.01, Fails = NotSettled },
        new("four wheels down from landing, tilted 10.0° throughout", Offset: 2) { Tilt = TiltTime.Throughout, TiltDeg = 10.0, Passes = true },
    ];

    /// <summary>When a tilted row's chassis is tilted, from the landing step on (it is upright otherwise).</summary>
    private enum TiltTime
    {
        /// <summary>Never: the chassis is upright at every step.</summary>
        None,

        /// <summary>From landing to landing + ⌈settleSeconds × rate⌉ inclusive, upright from the step after.</summary>
        PastBound,

        /// <summary>From landing to the last step.</summary>
        Throughout,
    }

    private enum SettleTime
    {
        /// <summary>0.5 s after landing.</summary>
        Quick,

        /// <summary>Exactly ⌈settleSeconds × rate⌉ steps after landing.</summary>
        AtBound,

        /// <summary>One step later.</summary>
        PastBound,
    }

    /// <summary>One row per case and rate, by name.</summary>
    public static TheoryData<string, int> Cases => TestRates.WithRateLast(AllRows.Select(r => r.Name).ToArray());

    /// <summary>
    /// US1 scenario 5: Given the row's trajectory over the committed vehicle world's ramp at the row's rate, the
    /// committed placeholders and selection configuration (<c>landing.lipAirborneWithinSteps</c> 4, 3 until tasks.md
    /// T074, or 0 where the row says), When <c>RampJumpCheck.Evaluate</c> reads it, Then an airborne run starting at
    /// the lip-crossing step, and one starting exactly 4 steps after it, pass (measured offset 0 and 4, bound 4); one
    /// starting 5 steps after it fails <c>BehaviorCheckFailed</c> for US1.5, measured offset 5, bound 4; with
    /// <c>lipAirborneWithinSteps</c> 0 only the run starting at the crossing step passes (1 and 3 steps after it
    /// fail with bound 0), so the bound is read from the configuration; no step with all four wheels out of
    /// contact fails <c>no airborne phase</c>; landing short of the lip fails, measured the landing centre's
    /// distance past the lip (negative), bound 0, naming the landing step; a landing penetration 0.001 m above the
    /// tolerance fails, measured that penetration, bound the tolerance, naming the landing step; and settled (four
    /// contacts, upright) exactly ⌈2 s × rate⌉ steps after landing passes while one step later fails, measured
    /// ⌈2 s × rate⌉ + 1, bound ⌈2 s × rate⌉, naming the landing step. The upright half is decided alone: with all four
    /// wheels in contact from the landing step on, a chassis tilted 10.01° about the travel axis (past
    /// <c>acceleration.maxTiltDeg</c> 10) until ⌈2 s × rate⌉ steps after landing and upright from the next step fails
    /// the same way, while one tilted 10.0° throughout passes with <c>settleSteps</c> 0. A late airborne run's failure
    /// names the run's first step, and since that run still lands past the lip and settles, the result reports all six
    /// measured values (offset, distance past the lip, penetration 0, settle steps, one airborne phase, one landing).
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void LeavesTheLipAirborneLandsBeyondItAndSettlesWithinTwoSeconds(string row, int hz)
    {
        var definition = AllRows.Single(r => r.Name == row);
        var world = VehicleWorld.Value;
        AssertTheRampIsWhereTheRowsDriveIt(world);
        var vehicles = CompiledVehicleConfig.Create(Placeholders.Value, hz);
        var committed = Thresholds.Value;
        Assert.Equal(4m, committed.Landing.LipAirborneWithinSteps);
        var selection = definition.LipBound is { } lipBound
            ? committed with { Landing = committed.Landing with { LipAirborneWithinSteps = lipBound } }
            : committed;
        var lipWithin = (double)selection.Landing.LipAirborneWithinSteps;
        var maxSettleSteps = (int)decimal.Ceiling(selection.Landing.SettleSeconds * hz);
        var tolerance = (double)vehicles.ContactTolerance;

        var built = Build(definition, hz, vehicles, maxSettleSteps);
        var result = RampJumpCheck.Evaluate(built.Trajectory.InitialState, built.Trajectory.Records, vehicles, selection, world, RampMeshId);

        var label = $"{row} at {hz} Hz";
        Assert.Equal(Scenario, result.Scenario);
        Assert.Equal(lipWithin, Assert.Contains("lipAirborneWithinSteps", result.Bounds));
        Assert.Equal(tolerance, Assert.Contains("contactTolerance", result.Bounds));
        Assert.Equal((double)maxSettleSteps, Assert.Contains("maxSettleSteps", result.Bounds));
        if (definition.Passes)
        {
            Assert.True(result.Verdict == CheckVerdict.Pass, $"{label}: the verdict is {result.Verdict} ({result.Failure}), not Pass");
            Assert.Null(result.Failure);
            Assert.Equal((double)definition.Offset, Assert.Contains("lipAirborneOffsetSteps", result.Measured));
            Assert.Equal((double)built.SettleSteps, Assert.Contains("settleSteps", result.Measured));
            Assert.Equal(0.0, Assert.Contains("landingPenetration", result.Measured));
            Close((double)built.LandingX - RampLipX, Assert.Contains("landingPastLipMetres", result.Measured), 1e-9, $"{label}: measured landingPastLipMetres");
            return;
        }

        Assert.True(result.Verdict == CheckVerdict.Fail, $"{label}: the verdict is {result.Verdict}, not Fail");
        var failure = Assert.IsType<CheckFailure>(result.Failure);
        Assert.Equal(BehaviorCheckFailed, failure.Reason);
        Assert.Equal(definition.Fails, failure.Condition);
        switch (definition.Fails)
        {
            case LateAirborne:
                Assert.Equal((double)definition.Offset, failure.Measured);
                Assert.Equal(lipWithin, failure.Bound);
                Assert.Equal(built.AirborneStep, failure.Step);

                // The late run still lands past the lip and settles, so every value it reached is reported
                // (contracts/selection-report.md#check-values leaves them out only for airbornePhases 0 or landings 0).
                Assert.Equal(AllMeasured, result.Measured.Keys);
                Assert.Equal((double)definition.Offset, result.Measured["lipAirborneOffsetSteps"]);
                Close((double)built.LandingX - RampLipX, result.Measured["landingPastLipMetres"], 1e-9, $"{label}: measured landingPastLipMetres");
                Assert.Equal(0.0, result.Measured["landingPenetration"]);
                Assert.Equal((double)built.SettleSteps, result.Measured["settleSteps"]);
                Assert.Equal(1.0, result.Measured["airbornePhases"]);
                Assert.Equal(1.0, result.Measured["landings"]);
                break;
            case LandedShort:
                Assert.True(built.LandingX < RampLipX, $"{label}: the arranged landing is at x = {built.LandingX}, not before the lip");
                Close((double)built.LandingX - RampLipX, failure.Measured, 1e-9, $"{label}: the failure's measured distance past the lip");
                Assert.Equal(0.0, failure.Bound);
                Assert.Equal(built.LandingStep, failure.Step);
                break;
            case Penetration:
                Close(tolerance + OverBy, failure.Measured, PenetrationResolution, $"{label}: the failure's measured penetration");
                Assert.Equal(tolerance, failure.Bound);
                Assert.Equal(built.LandingStep, failure.Step);
                break;
            case NotSettled:
                Assert.Equal((double)(maxSettleSteps + 1), failure.Measured);
                Assert.Equal((double)maxSettleSteps, failure.Bound);
                Assert.Equal(built.LandingStep, failure.Step);
                break;
            default:
                // no airborne phase: the condition is the whole detail; it names no step of the run.
                Assert.Equal(NoAirborne, definition.Fails);
                break;
        }
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// The row's trajectory at <paramref name="hz"/>: frame c = 1.5 s × rate is the first past the lip, the airborne
    /// run starts at c + the row's offset and lasts 0.5 s, the landing step L follows it, and the vehicle settles
    /// after the row's settle time and holds for 0.5 s more.
    /// </summary>
    private static BuiltRamp Build(RampRow row, int hz, CompiledVehicleConfig vehicles, int maxSettleSteps)
    {
        var stepTravel = Speed / hz;
        var crossing = (3 * hz) / 2;
        var airborneStart = crossing + row.Offset;
        var airborneSteps = hz / 2;
        var landing = airborneStart + airborneSteps;
        var settle = row.Tilt != TiltTime.None
            ? 0
            : row.Settle switch
            {
                SettleTime.AtBound => maxSettleSteps,
                SettleTime.PastBound => maxSettleSteps + 1,
                _ => hz / 2,
            };
        var settled = landing + settle;
        var uprightFrom = row.Tilt == TiltTime.PastBound ? landing + maxSettleSteps + 1 : settled;
        var last = System.Math.Max(settled, uprightFrom) + (hz / 2);

        var attach = vehicles.WheelAttach[0];
        var restHeight = (double)-attach.Y + vehicles.SuspensionRestLength + vehicles.WheelRadius - vehicles.SpawnCompression;
        var heldHeight = (float)(RampRise + restHeight + HeldClearance);
        var rest = (float)restHeight;
        var reach = ((double)vehicles.SuspensionRestLength - vehicles.SuspensionTravel) + vehicles.WheelRadius;
        var heading = SyntheticTrajectories.Heading(90.0);
        var compression = vehicles.SpawnCompression;

        // A tilted row rolls the chassis about the travel axis, world +X, so its heading stays +X and only its tilt
        // changes; tilted, it is held HeldClearance above rest height, so no wheel ray or chassis corner reaches the
        // flat landing ground and the penetration clause cannot decide the row.
        var tilted = SyntheticTrajectories.Multiply(SyntheticTrajectories.AxisAngle(1.0, 0.0, 0.0, row.TiltDeg), heading);
        var maxTilt = (double)Thresholds.Value.Acceleration.MaxTiltDeg;
        if (row.Tilt == TiltTime.PastBound)
        {
            Assert.True(SyntheticTrajectories.TiltDegrees(tilted) > maxTilt, $"{row.Name}: the tilt {SyntheticTrajectories.TiltDegrees(tilted):R}° must be past maxTiltDeg {maxTilt}");
        }
        else if (row.Tilt == TiltTime.Throughout)
        {
            Assert.True(SyntheticTrajectories.TiltDegrees(tilted) <= maxTilt, $"{row.Name}: the tilt {SyntheticTrajectories.TiltDegrees(tilted):R}° must be within maxTiltDeg {maxTilt}");
        }

        var frames = new VehicleFrame[last + 1];
        var landingX = 0f;
        for (var k = 0; k <= last; k++)
        {
            // Along +X, crossing the lip half a step's travel into frame c; a short landing reverses the flight.
            var along = row.LandsShort && k >= airborneStart
                ? (airborneStart - crossing + 0.5) - (System.Math.Min(k, landing) - airborneStart)
                : k - crossing + 0.5;
            var x = (float)(RampLipX + (along * stepTravel));
            var onLandingGround = k >= landing && !row.LandsShort;
            var held = !onLandingGround && x >= RampFootX - FootClearance;
            var isTilted = row.Tilt != TiltTime.None && k >= landing && k < (row.Tilt == TiltTime.PastBound ? uprightFrom : last + 1);
            var y = held ? heldHeight : isTilted ? (float)(restHeight + HeldClearance) : rest;
            if (k == landing && row.LandingOver)
            {
                // One wheel ray's distance to the flat ground is reach − (tolerance + 0.001); on flat ground all four are.
                y = (float)(-attach.Y + reach - ((double)vehicles.ContactTolerance + OverBy));
            }

            if (k == landing)
            {
                landingX = x;
            }

            frames[k] = new VehicleFrame(
            [
                new VehicleRecord
                {
                    Id = 1,
                    Position = (x, y, LaneZ),
                    Orientation = isTilted ? tilted : heading,
                    LinearVelocity = (row.LandsShort && k >= airborneStart && k < landing ? -(float)Speed : (float)Speed, 0f, 0f),
                    Wheels = WheelsAt(k, crossing, airborneStart, landing, settled, row.RearWheelsStayDown, compression),
                },
            ]);
        }

        // The crossing: frame c − 1 before the lip, frame c past it.
        Assert.True(frames[crossing - 1].Vehicles[0].Position.X < RampLipX && frames[crossing].Vehicles[0].Position.X > RampLipX, $"{row.Name} at {hz} Hz: frame {crossing} is not the first past the lip");
        return new BuiltRamp(SyntheticTrajectories.Build(hz, 0, frames), (uint)airborneStart, (uint)landing, landingX, settle);
    }

    /// <summary>The contact flags of frame <paramref name="k"/>: all four, then the rear two, then none in the run, the rear two, and all four once settled.</summary>
    private static IReadOnlyList<WheelRecord> WheelsAt(int k, int crossing, int airborneStart, int landing, int settled, bool rearStayDown, float compression)
    {
        if (k < crossing || k >= settled)
        {
            return SyntheticTrajectories.Wheels(contact: 1, compression: compression);
        }

        var airborne = k >= airborneStart && k < landing && !rearStayDown;
        return airborne
            ? SyntheticTrajectories.Wheels(contact: 0)
            : SyntheticTrajectories.Wheels(frontLeft: false, frontRight: false, rearLeft: true, rearRight: true, compression: compression);
    }

    /// <summary>The ramp mesh's bounds are data-model.md's, so its far bound along +X, the lip, is at x = 430.</summary>
    private static void AssertTheRampIsWhereTheRowsDriveIt(CollisionWorld world)
    {
        var ramp = Assert.Single(world.Data.Meshes, m => m.MeshId == RampMeshId);
        var xs = Enumerable.Range(0, ramp.Vertices.Length / 3).Select(v => ramp.Vertices[3 * v]).ToArray();
        var ys = Enumerable.Range(0, ramp.Vertices.Length / 3).Select(v => ramp.Vertices[(3 * v) + 1]).ToArray();
        var zs = Enumerable.Range(0, ramp.Vertices.Length / 3).Select(v => ramp.Vertices[(3 * v) + 2]).ToArray();
        Assert.Equal(RampFootX, xs.Min());
        Assert.Equal(RampLipX, xs.Max());
        Assert.Equal(0f, ys.Min());
        Assert.Equal(RampRise, ys.Max());
        Assert.Equal(RampMinZ, zs.Min());
        Assert.Equal(RampMaxZ, zs.Max());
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

    /// <summary>
    /// One row: its name, the airborne run's offset from the crossing step, and what it changes (the configured
    /// bound, the run's flags, the landing's position or height, the settle time, or the tilt after landing and how
    /// long it lasts), then whether it passes or the condition it fails.
    /// </summary>
    private sealed record RampRow(string Name, int Offset)
    {
        public decimal? LipBound { get; init; }

        public bool RearWheelsStayDown { get; init; }

        public bool LandsShort { get; init; }

        public bool LandingOver { get; init; }

        public SettleTime Settle { get; init; } = SettleTime.Quick;

        public TiltTime Tilt { get; init; } = TiltTime.None;

        public double TiltDeg { get; init; }

        public bool Passes { get; init; }

        public string? Fails { get; init; }
    }

    /// <summary>
    /// A row's trajectory, the airborne run's first step, its landing step and the landing's chassis x, and its settle
    /// time in steps.
    /// </summary>
    private sealed record BuiltRamp(SyntheticTrajectory Trajectory, uint AirborneStep, uint LandingStep, float LandingX, int SettleSteps);
}
