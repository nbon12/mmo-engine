using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Config;
using MmoEngine.SimCore.Vehicles.Server.Checks;
using MmoEngine.SimCore.Vehicles.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Checks;

/// <summary>
/// US1 scenario 7's oracle (FR-011, specs/016-vehicle-physics-selection/research.md R20): "Given a vehicle driven
/// at top speed into a static wall thinner than its travel in one step, When it is stepped, Then the check passes
/// only if the vehicle never passes through the wall: its chassis never ends a step past the wall's far face,
/// measured against the core's collision world." Each row is a synthetic trajectory
/// (<see cref="SyntheticTrajectories"/>) along the committed vehicle world's flat lane toward its thin wall (0.1 m
/// thick, less than the 0.67 m a step travels at 20 m/s and 30 Hz) that sets exactly where the chassis corners end
/// each step; no engine steps it.
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contracts, settled here (tasks.md T055, T071), in
/// <c>MmoEngine.SimCore.Vehicles.Server.Checks</c>:
/// <c>ThinWallCheck.Evaluate(ReadOnlySpan&lt;byte&gt; initialState, ReadOnlySpan&lt;byte&gt; records, CompiledVehicleConfig vehicles, SelectionConfig selection, CollisionWorld world, uint wallMeshId)</c>,
/// the shape of <c>AccelerationCheck.Evaluate</c> (see <see cref="AccelerationCheckTests"/>) with the core
/// collision world and the wall's mesh ID (1 in the vehicle world, data-model.md, Vehicle test world). It returns a
/// <c>CheckResult</c> with <c>Scenario</c> <c>"US1.7"</c>, <c>Measured</c> holding <c>maxPastFarFace</c> (m) and
/// <c>Bounds</c> holding <c>maxPastFarFace</c> (0), and on a failure a <c>CheckFailure</c> whose <c>Reason</c> is
/// <c>"BehaviorCheckFailed"</c>, whose <c>Condition</c> is <c>"past the far face"</c> (the fault table's detail for
/// <c>no-continuous-collision</c>), whose <c>Measured</c> is how far past the far face the step's farthest corner
/// inside the wall's extent ends, whose <c>Bound</c> is 0 and whose <c>Step</c> is the first such step.
/// <c>Condition</c> is an addition to the <c>CheckFailure</c> of <see cref="AccelerationCheckTests"/>, as in
/// <see cref="TerrainPenetrationCheckTests"/>.
/// </para>
/// <para>
/// The clause, computed in <see cref="double"/> from the states' <see cref="float"/> bits and the world's mesh
/// (research R20): the wall is the axis-aligned bounds of mesh <c>wallMeshId</c>'s vertices in the collision world;
/// its far face is the bounds' face perpendicular to the approach and farther along it, the approach being the
/// horizontal axis, X or Z, along which the initial state's chassis centre is farther from the bounds' centre,
/// pointing toward the bounds (as <see cref="RampJumpCheckTests"/>' lip); and the wall's extent is the bounds'
/// range, inclusive, on the other two axes. A chassis corner is one of the oriented box's eight (centre position +
/// R·(0, offsetY, 0), ± the configured half-extents along its axes, the orientation normalised by |q|²). A step
/// fails when a corner inside the extent ends it past the far-face plane; <c>maxPastFarFace</c> is the largest
/// signed distance past that plane of any corner inside the extent over the run (negative when none passes it).
/// </para>
/// <para>
/// The vehicle world's thin wall is mesh 1, x ∈ [430, 430.1], y ∈ [0, 3], z ∈ [18, 38], across the lane, so its far
/// face is x = 430.1 (430.1f) for a vehicle coming from the lane's start. Every row runs at 30 Hz for 60 steps,
/// heading +X at 20 m/s (the placeholders' top speed) along the lane at z = 28 and rest height, its front corners
/// 0.25 m before the near face at step 29. At step 30 its chassis ends where the row puts it: its front corners
/// 0.001 m past the far face (then back before the wall), the same beside the wall's end with its nearest corner at
/// z = 38.001 or just inside it at z = 37.999 (then driving on), over the wall with every corner above its top
/// (then driving on), stopped 0.01 m before the near face, or stopped pressed 0.05 m into the wall but short of its
/// far face. The front corner's x is set in double from the float heading's rotation and the centre then rounded to
/// float (2⁻¹⁵ m at x ≈ 428), so each arranged distance is within 20 µm of its row's and the check's is asserted
/// against the arranged one. The oracle reads steps, not time, so the rows run at the stream's 30 Hz. The
/// configurations are the committed <c>simcore/vehicles/config/default.json</c> and
/// <c>simcore/vehicles/selection.json</c>, read-only, and the world is the committed
/// <c>simcore/vehicles/content/vehicle-world.mmcd</c>.
/// </para>
/// </remarks>
public sealed class ThinWallCheckTests
{
    private const string Scenario = "US1.7";
    private const string BehaviorCheckFailed = "BehaviorCheckFailed";
    private const string PastFarFace = "past the far face";

    private const int Hz = 30;
    private const int Steps = 60;

    /// <summary>The step a row's chassis ends where the row puts it.</summary>
    private const int DecidingStep = 30;

    /// <summary>The thin wall's mesh ID in the vehicle world.</summary>
    private const uint WallMeshId = 1;

    /// <summary>The thin wall (data-model.md, Vehicle test world): x ∈ [430, 430.1], y ∈ [0, 3], z ∈ [18, 38].</summary>
    private const float NearFaceX = 430f;
    private const float FarFaceX = 430.1f;
    private const float WallTop = 3f;
    private const float WallMinZ = 18f;
    private const float WallMaxZ = 38f;

    /// <summary>The lane's centre line.</summary>
    private const float LaneZ = 28f;

    /// <summary>The placeholders' top speed, m/s.</summary>
    private const double TopSpeed = 20.0;

    /// <summary>The front corners' x at step 29: 0.25 m before the near face.</summary>
    private const double ApproachFrontX = 429.75;

    /// <summary>How far past the far face the passing rows' front corners end step 30, m.</summary>
    private const double PastBy = 0.001;

    /// <summary>How far from the wall's end the beside rows' nearest corner is, m.</summary>
    private const double BesideBy = 0.001;

    /// <summary>The over-the-wall row's lowest corner, m above the wall's top.</summary>
    private const double OverTheTopBy = 0.1;

    /// <summary>The arranged distance is within this of the row's, m: the float centre near x = 428 resolves 2⁻¹⁵ m.</summary>
    private const double Arrangement = 2e-5;

    /// <summary>The check's measured distance is within this of the arranged one, m: whether it normalises the orientation or not.</summary>
    private const double Measurement = 1e-6;

    /// <summary>The committed vehicle world, decoded once.</summary>
    private static readonly Lazy<CollisionWorld> VehicleWorld = new(() => CollisionFile.Decode(VehicleRuns.ReadVehicleWorld()));

    /// <summary>The committed vehicle placeholders, compiled at 30 Hz.</summary>
    private static readonly Lazy<CompiledVehicleConfig> Vehicles = new(Compile);

    /// <summary>The committed selection configuration.</summary>
    private static readonly Lazy<SelectionConfig> Thresholds = new(LoadSelection);

    /// <summary>The rows, in order.</summary>
    private static readonly WallRow[] AllRows =
    [
        new("a corner ends one step 0.001 m past the far face inside the wall's extent", FrontX: FarFaceX + PastBy, Then.BackBeforeTheWall) { FailsAtTheDecidingStep = true },
        new("corners 0.001 m past the far face beside the wall's end (nearest corner at z = 38.001)", FrontX: FarFaceX + PastBy, Then.DriveOn) { NearestCornerZ = WallMaxZ + BesideBy },
        new("corners 0.001 m past the far face just inside the wall's end (nearest corner at z = 37.999)", FrontX: FarFaceX + PastBy, Then.DriveOn) { NearestCornerZ = WallMaxZ - BesideBy, FailsAtTheDecidingStep = true },
        new("corners past the far face over the wall, every corner above its top", FrontX: FarFaceX + PastBy, Then.DriveOn) { OverTheTop = true },
        new("stops 0.01 m before the wall's near face", FrontX: NearFaceX - 0.01, Then.Stay) { MeasuresStop = true },
        new("stops pressed 0.05 m into the wall, short of its far face", FrontX: NearFaceX + 0.05, Then.Stay) { MeasuresStop = true },
    ];

    /// <summary>What the vehicle does after the deciding step.</summary>
    private enum Then
    {
        /// <summary>Back to step 29's pose, stopped: the step's excursion past the far face is the only one.</summary>
        BackBeforeTheWall,

        /// <summary>On along +X at top speed.</summary>
        DriveOn,

        /// <summary>Stays at the deciding step's pose, stopped.</summary>
        Stay,
    }

    /// <summary>One row per case, by name.</summary>
    public static TheoryData<string> Cases => [.. AllRows.Select(r => r.Name)];

    /// <summary>
    /// US1 scenario 7: Given the row's trajectory toward the committed vehicle world's thin wall at 30 Hz and the
    /// committed placeholders and selection configuration, When <c>ThinWallCheck.Evaluate</c> reads it with the
    /// world and the wall's mesh ID, Then a trajectory whose chassis corner ends one step 0.001 m past the far-face
    /// plane inside the wall's extent fails <c>BehaviorCheckFailed</c> for US1.7, condition
    /// <c>past the far face</c>, measured that distance, bound 0, naming the step (and so does one whose nearest
    /// corner is 0.001 m inside the wall's end); corners past the plane outside the extent (beside the wall's end,
    /// or over its top) pass; and stopping before the wall, or pressed into its near face short of the far face,
    /// passes, measured how far short of the far face its front corners stopped.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void ChassisNeverEndsAStepPastTheFarFace(string row)
    {
        var definition = AllRows.Single(r => r.Name == row);
        var world = VehicleWorld.Value;
        AssertTheWallIsWhereTheRowsDriveAtIt(world);
        var vehicles = Vehicles.Value;
        Assert.Equal((float)TopSpeed, vehicles.TopSpeed);
        var selection = Thresholds.Value;
        var built = Build(definition, vehicles);
        Assert.Equal(Steps, built.Trajectory.Steps.Count);

        // The arrangement: the deciding step's front corners end where the row puts them, its nearest corner where the row says.
        Close(definition.FrontX - (double)FarFaceX, built.PastFarFace, Arrangement, $"{row}: the arranged distance past the far face");
        if (definition.NearestCornerZ is { } nearest)
        {
            Close(nearest, built.NearestCornerZ, Arrangement, $"{row}: the arranged nearest corner's z");
        }

        var result = ThinWallCheck.Evaluate(built.Trajectory.InitialState, built.Trajectory.Records, vehicles, selection, world, WallMeshId);

        Assert.Equal(Scenario, result.Scenario);
        Assert.Equal(0.0, Assert.Contains("maxPastFarFace", result.Bounds));
        if (!definition.FailsAtTheDecidingStep)
        {
            Assert.True(result.Verdict == CheckVerdict.Pass, $"{row}: the verdict is {result.Verdict} ({result.Failure}), not Pass");
            Assert.Null(result.Failure);
            if (definition.MeasuresStop)
            {
                var measured = Assert.Contains("maxPastFarFace", result.Measured);
                Assert.True(measured < 0.0, $"{row}: measured maxPastFarFace {measured:R} is not short of the far face");
                Close(built.PastFarFace, measured, Measurement, $"{row}: measured maxPastFarFace");
            }

            return;
        }

        Assert.True(result.Verdict == CheckVerdict.Fail, $"{row}: the verdict is {result.Verdict}, not Fail");
        var failure = Assert.IsType<CheckFailure>(result.Failure);
        Assert.Equal(BehaviorCheckFailed, failure.Reason);
        Assert.Equal(PastFarFace, failure.Condition);
        Close(built.PastFarFace, failure.Measured, Measurement, $"{row}: the failure's measured distance past the far face");
        Assert.Equal(0.0, failure.Bound);
        Assert.Equal((uint)DecidingStep, failure.Step);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// The row's trajectory: heading +X at top speed, the front corners at 429.75 at step 29, the row's pose at step
    /// 30, then what the row does; with the deciding step's arranged distance past the far face and its nearest
    /// corner's z, both from the float pose in double.
    /// </summary>
    private static BuiltWall Build(WallRow row, CompiledVehicleConfig vehicles)
    {
        var heading = SyntheticTrajectories.Heading(90.0);
        var corners = Corners(heading, vehicles);
        var front = corners.Max(c => c.X);
        var side = corners.Min(c => c.Z);
        var rest = (float)((double)-vehicles.WheelAttach[0].Y + vehicles.SuspensionRestLength + vehicles.WheelRadius - vehicles.SpawnCompression);
        var lowest = corners.Min(c => c.Y);
        var y = row.OverTheTop ? (float)(WallTop + OverTheTopBy - lowest) : rest;
        var z = row.NearestCornerZ is { } nearest ? (float)(nearest - side) : LaneZ;
        var stepTravel = TopSpeed / Hz;
        var decidingX = (float)(row.FrontX - front);
        var approachX = ApproachFrontX - front;

        var frames = new VehicleFrame[Steps + 1];
        for (var k = 0; k <= Steps; k++)
        {
            float x;
            float speed;
            if (k < DecidingStep)
            {
                x = (float)(approachX - ((DecidingStep - 1 - k) * stepTravel));
                speed = (float)TopSpeed;
            }
            else if (k == DecidingStep || row.After == Then.Stay)
            {
                x = decidingX;
                speed = k == DecidingStep && row.After != Then.Stay ? (float)TopSpeed : 0f;
            }
            else if (row.After == Then.DriveOn)
            {
                x = (float)(decidingX + ((k - DecidingStep) * stepTravel));
                speed = (float)TopSpeed;
            }
            else
            {
                x = (float)approachX;
                speed = 0f;
            }

            frames[k] = new VehicleFrame(
            [
                new VehicleRecord
                {
                    Id = 1,
                    Position = (x, y, z),
                    Orientation = heading,
                    LinearVelocity = (speed, 0f, 0f),
                    Wheels = row.OverTheTop ? SyntheticTrajectories.Wheels(contact: 0) : SyntheticTrajectories.Wheels(contact: 1, compression: vehicles.SpawnCompression),
                },
            ]);
        }

        var deciding = Corners(heading, vehicles).Select(c => (X: decidingX + c.X, Z: z + c.Z)).ToArray();
        return new BuiltWall(
            SyntheticTrajectories.Build(Hz, 0, frames),
            deciding.Max(c => c.X) - FarFaceX,
            deciding.Min(c => c.Z));
    }

    /// <summary>The chassis box's eight corners relative to the centre of mass, in double: R·((±hx, ±hy, ±hz) + (0, offsetY, 0)), the orientation normalised by |q|².</summary>
    private static (double X, double Y, double Z)[] Corners((float X, float Y, float Z, float W) q, CompiledVehicleConfig vehicles)
    {
        double x = q.X, y = q.Y, z = q.Z, w = q.W;
        var s = 2.0 / ((x * x) + (y * y) + (z * z) + (w * w));
        (double X, double Y, double Z) right = (1.0 - (s * ((y * y) + (z * z))), s * ((x * y) + (z * w)), s * ((x * z) - (y * w)));
        (double X, double Y, double Z) up = (s * ((x * y) - (z * w)), 1.0 - (s * ((x * x) + (z * z))), s * ((y * z) + (x * w)));
        (double X, double Y, double Z) forward = (s * ((x * z) + (y * w)), s * ((y * z) - (x * w)), 1.0 - (s * ((x * x) + (y * y))));
        var half = vehicles.ChassisHalfExtents;
        var corners = new List<(double X, double Y, double Z)>();
        foreach (var sx in new[] { -1.0, 1.0 })
        {
            foreach (var sy in new[] { -1.0, 1.0 })
            {
                foreach (var sz in new[] { -1.0, 1.0 })
                {
                    double lx = sx * half.X, ly = vehicles.ChassisOffsetY + (sy * half.Y), lz = sz * half.Z;
                    corners.Add((
                        (right.X * lx) + (up.X * ly) + (forward.X * lz),
                        (right.Y * lx) + (up.Y * ly) + (forward.Y * lz),
                        (right.Z * lx) + (up.Z * ly) + (forward.Z * lz)));
                }
            }
        }

        return [.. corners];
    }

    /// <summary>The wall mesh's bounds are data-model.md's, so its far face along +X is x = 430.1 and its extent y ∈ [0, 3], z ∈ [18, 38].</summary>
    private static void AssertTheWallIsWhereTheRowsDriveAtIt(CollisionWorld world)
    {
        var wall = Assert.Single(world.Data.Meshes, m => m.MeshId == WallMeshId);
        var count = wall.Vertices.Length / 3;
        Assert.Equal(NearFaceX, Enumerable.Range(0, count).Min(v => wall.Vertices[3 * v]));
        Assert.Equal(FarFaceX, Enumerable.Range(0, count).Max(v => wall.Vertices[3 * v]));
        Assert.Equal(0f, Enumerable.Range(0, count).Min(v => wall.Vertices[(3 * v) + 1]));
        Assert.Equal(WallTop, Enumerable.Range(0, count).Max(v => wall.Vertices[(3 * v) + 1]));
        Assert.Equal(WallMinZ, Enumerable.Range(0, count).Min(v => wall.Vertices[(3 * v) + 2]));
        Assert.Equal(WallMaxZ, Enumerable.Range(0, count).Max(v => wall.Vertices[(3 * v) + 2]));
    }

    private static void Close(double expected, double actual, double tolerance, string what) =>
        Assert.True(System.Math.Abs(actual - expected) <= tolerance, $"{what} is {actual:R}, not {expected:R} within {tolerance}");

    /// <summary>The committed <c>simcore/vehicles/config/default.json</c>'s vehicle section, compiled at 30 Hz.</summary>
    private static CompiledVehicleConfig Compile()
    {
        var load = SimConfigJson.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "config", "default.json"));
        Assert.Empty(load.Errors);
        return CompiledVehicleConfig.Create(Assert.IsType<VehicleConfig>(load.VehicleConfig), Hz);
    }

    /// <summary>The committed <c>simcore/vehicles/selection.json</c>, checked.</summary>
    private static SelectionConfig LoadSelection()
    {
        var load = SelectionConfigValidator.Check(RepoPaths.ReadAllText("simcore", "vehicles", "selection.json"));
        Assert.Empty(load.Errors);
        return Assert.IsType<SelectionConfig>(load.Config);
    }

    /// <summary>
    /// One row: its name, where its front corners end the deciding step (x), and what it does after; with its nearest
    /// corner's z when not on the lane's centre line, whether it flies over the wall, whether it fails at the deciding
    /// step, and whether its pass measures how far short of the far face it stopped.
    /// </summary>
    private sealed record WallRow(string Name, double FrontX, Then After)
    {
        public double? NearestCornerZ { get; init; }

        public bool OverTheTop { get; init; }

        public bool FailsAtTheDecidingStep { get; init; }

        public bool MeasuresStop { get; init; }
    }

    /// <summary>A row's trajectory, and its deciding step's arranged distance past the far face and nearest corner's z.</summary>
    private sealed record BuiltWall(SyntheticTrajectory Trajectory, double PastFarFace, double NearestCornerZ);
}
