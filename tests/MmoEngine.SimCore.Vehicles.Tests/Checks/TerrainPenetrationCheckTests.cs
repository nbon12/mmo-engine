using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Config;
using MmoEngine.SimCore.Vehicles.Server.Checks;
using MmoEngine.SimCore.Vehicles.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Checks;

/// <summary>
/// US1 scenario 4's oracle (FR-011, specs/016-vehicle-physics-selection/research.md R20): "Given rolling
/// heightfield terrain, When a vehicle is driven across it at full throttle for 30 seconds, crossing
/// heightfield triangle edges and cell boundaries, Then the check passes only if the chassis and wheels never
/// penetrate the terrain by more than the configured contact tolerance, measured against the core's collision
/// world, and the vehicle ends upright." Each row is a synthetic trajectory (<see cref="SyntheticTrajectories"/>)
/// over a <see cref="VehicleWorlds"/> slope or the committed vehicle world's rolling zone, so a row sets exactly
/// the penetration or the final tilt it decides; no engine steps it, and the engine factory the check is handed
/// throws if it is used.
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contracts, settled here (tasks.md T052, T071), in
/// <c>MmoEngine.SimCore.Vehicles.Server.Checks</c>:
/// <c>TerrainPenetrationCheck.Evaluate(ReadOnlySpan&lt;byte&gt; initialState, ReadOnlySpan&lt;byte&gt; records, CompiledVehicleConfig vehicles, SelectionConfig selection, CollisionWorld world, IVehicleEngineFactory engines)</c>,
/// the shape of <c>AccelerationCheck.Evaluate</c> (see <see cref="AccelerationCheckTests"/>) with the core
/// collision world the stream ran on and the engine factory every check is handed. The oracle reads only the
/// canonical states and <c>world</c>: it never calls <c>engines</c>, which these tests hand a
/// factory that throws and counts its calls. It returns a <c>CheckResult</c> with <c>Scenario</c>
/// <c>"US1.4"</c>, <c>Measured</c> holding <c>maxPenetration</c> (m) and <c>finalTiltDeg</c>, <c>Bounds</c>
/// holding <c>contactTolerance</c> (<c>vehicles.ContactTolerance</c>) and <c>maxTiltDeg</c>
/// (<c>acceleration.maxTiltDeg</c>, the selection configuration's one tilt bound), and on a failure a
/// <c>CheckFailure</c> whose <c>Reason</c> is <c>"BehaviorCheckFailed"</c>, whose <c>Condition</c> is
/// <c>"penetration above the tolerance"</c> (the fault table's detail for <c>sinks-on-slopes</c>) or
/// <c>"not upright at the end"</c>, and whose <c>Measured</c>, <c>Bound</c> and <c>Step</c> are the failing
/// clause's. <c>Condition</c> is an addition to the <c>CheckFailure</c> of <see cref="AccelerationCheckTests"/>.
/// </para>
/// <para>
/// The clauses, computed in <see cref="double"/> from the states' <see cref="float"/> bits (research R20), over
/// every vehicle and every committed step: a wheel's penetration is max(0, (rest − travel) − (d − radius)),
/// where d is the distance to the first static triangle its ray meets, cast from its attach point
/// (position + R·attach) along the chassis down axis for <c>WheelRayLength</c> through the core's
/// <c>CollisionWorld.SegmentQuery</c>; the chassis penetration is the oriented box's (centre position +
/// R·(0, offsetY, 0), the configured half-extents) penetration depth against the world's static triangles by
/// the separating-axis test, the largest over the triangles; <c>maxPenetration</c> is the largest of both over
/// the run, and a failure names the first step above the tolerance. The tilt is the angle between the chassis
/// up axis and world up, the orientation normalised by |q|², as <see cref="SyntheticTrajectories.TiltDegrees"/>
/// computes it, at the last committed step, which a failure names.
/// </para>
/// <para>
/// Every row runs at 30 Hz for 30 steps (the oracle reads steps, not time). At every step but one the vehicle is
/// upright 3 m above the ground (no wheel ray reaches it and the chassis is clear); at step 15, a penetration row
/// holds its probe pose, built from a probe triangle T: a <see cref="VehicleWorlds"/> world's triangle under
/// (0.25, 0.5), or the rolling zone's first heightfield triangle, in ID order, whose centroid is in
/// x ∈ [150, 250), z ∈ [90, 128) and whose normal is at least 4° from vertical. A wheel probe aligns the chassis
/// up axis with T's normal (and, on the rolling zone, pitches and rolls it 5° more toward the front left wheel)
/// and puts the front left wheel's ray through the probe point at the distance that gives the row's
/// penetration; a chassis probe turns the vehicle onto its roof (its wheel rays point away from the ground),
/// aligned with T's plane on a <see cref="VehicleWorlds"/> slope and, on the rolling zone, tipped 25° and 20°
/// more so that one roof corner is lowest, and puts the lowest point the row's depth below T's plane at T's
/// centroid. The horizontal position is rounded to float first and the height is then solved in double, so the
/// pose's own depth is within half its resolution of the target. A test-side reference (ray against triangles
/// and box against triangle, both in double over the world's static triangles) confirms each arrangement
/// before the check runs, so a wrong arrangement fails as such.
/// </para>
/// <para>
/// "Exactly the tolerance": no float pose puts a slope's depth exactly at a float tolerance, so a row's
/// resolution is the depth its float coordinates and the core's float ray query resolve (0.2 µm on flat ground,
/// 0.5 µm on a slope near the origin, 4 µm in the rolling zone near x = 150 m), and its at-tolerance pose sits
/// two resolutions inside the tolerance. The flat-ground chassis rows compile a contact tolerance of 2⁻⁵ m
/// (0.03125, inside the field's bounds), as tasks.md T020's tie rows do, because there the roof's depth
/// 1 − 0.96875 is exact: that row's measured penetration equals its bound bit for bit, so "at most" is tested
/// on its edge. Every other row uses the committed placeholder, 0.03 m. The 0.001 m rows sit 0.001 m past the
/// tolerance.
/// </para>
/// </remarks>
public sealed class TerrainPenetrationCheckTests
{
    private const string Scenario = "US1.4";
    private const string BehaviorCheckFailed = "BehaviorCheckFailed";
    private const string PenetrationCondition = "penetration above the tolerance";
    private const string UprightCondition = "not upright at the end";

    private const int Hz = 30;
    private const int Steps = 30;

    /// <summary>The step a penetration row's probe pose is committed at.</summary>
    private const int ProbeStep = 15;

    /// <summary>The flat-ground chassis rows' tolerance, 2⁻⁵ m: the roof's depth at it is exact.</summary>
    private const float DyadicTolerance = 0.03125f;

    /// <summary>How far past the tolerance the failing penetration rows sit, m.</summary>
    private const double OverBy = 0.001;

    /// <summary>The clear pose's height above the ground under it, m: no wheel ray reaches the ground.</summary>
    private const float ClearHeight = 3f;

    /// <summary>The probe triangle's point a <see cref="VehicleWorlds"/> row looks under.</summary>
    private const float ProbeX = 0.25f;
    private const float ProbeZ = 0.5f;

    /// <summary>The rolling zone's interior the probe triangle is found in, clear of the zone's 20 m fade bands.</summary>
    private const float RollingMinX = 150f;
    private const float RollingMaxX = 250f;
    private const float RollingMinZ = 90f;
    private const float RollingMaxZ = 128f;
    private const double RollingMinTiltDeg = 4.0;

    /// <summary>The rolling zone's wheel probe's extra pitch and roll toward the front left wheel, and its chassis probe's tip.</summary>
    private const double WheelLeanDeg = 5.0;
    private const double RoofPitchDeg = 25.0;
    private const double RoofRollDeg = 20.0;

    /// <summary>A barycentric coordinate this far outside [0, 1] still meets the triangle: rays aimed at an edge or a vertex.</summary>
    private const double EdgeSlack = 1e-9;

    /// <summary>The probed wheel: front left.</summary>
    private const int ProbeWheel = 0;

    /// <summary>Upside down: a half turn about the forward axis, exact.</summary>
    private static readonly (float X, float Y, float Z, float W) UpsideDown = (0f, 0f, 1f, 0f);

    /// <summary>The committed vehicle world, decoded once.</summary>
    private static readonly Lazy<CollisionWorld> VehicleWorld = new(() => CollisionFile.Decode(VehicleRuns.ReadVehicleWorld()));

    /// <summary>The committed vehicle placeholders.</summary>
    private static readonly Lazy<VehicleConfig> Placeholders = new(LoadVehicleConfig);

    /// <summary>The committed selection configuration.</summary>
    private static readonly Lazy<SelectionConfig> Thresholds = new(LoadSelection);

    /// <summary>The rows, in order: each penetration at its tolerance and 0.001 m past it, then the final tilt either side of 10°.</summary>
    private static readonly PenetrationRow[] AllRows =
    [
        new("flat ground, the roof exactly at the tolerance", Ground.Flat) { Probe = Part.Chassis, Tolerance = DyadicTolerance },
        new("flat ground, the roof 0.001 m past the tolerance", Ground.Flat) { Probe = Part.Chassis, Tolerance = DyadicTolerance, Over = true },
        new("flat ground, a wheel at the tolerance", Ground.Flat) { Probe = Part.Wheel },
        new("flat ground, a wheel 0.001 m past the tolerance", Ground.Flat) { Probe = Part.Wheel, Over = true },
        new("a 5° slope along the heading, the roof at the tolerance", Ground.Slope) { Probe = Part.Chassis },
        new("a 5° slope along the heading, the roof 0.001 m past the tolerance", Ground.Slope) { Probe = Part.Chassis, Over = true },
        new("a 5° slope along the heading, a wheel at the tolerance", Ground.Slope) { Probe = Part.Wheel },
        new("a 5° slope along the heading, a wheel 0.001 m past the tolerance", Ground.Slope) { Probe = Part.Wheel, Over = true },
        new("an 8° slope across the heading, the roof at the tolerance", Ground.SideSlope) { Probe = Part.Chassis },
        new("an 8° slope across the heading, the roof 0.001 m past the tolerance", Ground.SideSlope) { Probe = Part.Chassis, Over = true },
        new("an 8° slope across the heading, a wheel at the tolerance", Ground.SideSlope) { Probe = Part.Wheel },
        new("an 8° slope across the heading, a wheel 0.001 m past the tolerance", Ground.SideSlope) { Probe = Part.Wheel, Over = true },
        new("the rolling zone, a roof corner at the tolerance", Ground.Rolling) { Probe = Part.Chassis },
        new("the rolling zone, a roof corner 0.001 m past the tolerance", Ground.Rolling) { Probe = Part.Chassis, Over = true },
        new("the rolling zone, a wheel at the tolerance inside a triangle", Ground.Rolling) { Probe = Part.Wheel, Hit = Hit.Interior },
        new("the rolling zone, a wheel 0.001 m past the tolerance inside a triangle", Ground.Rolling) { Probe = Part.Wheel, Hit = Hit.Interior, Over = true },
        new("the rolling zone, a wheel at the tolerance on a cell's diagonal edge", Ground.Rolling) { Probe = Part.Wheel, Hit = Hit.DiagonalEdge },
        new("the rolling zone, a wheel 0.001 m past the tolerance on a cell's diagonal edge", Ground.Rolling) { Probe = Part.Wheel, Hit = Hit.DiagonalEdge, Over = true },
        new("the rolling zone, a wheel at the tolerance on a cell boundary", Ground.Rolling) { Probe = Part.Wheel, Hit = Hit.CellEdge },
        new("the rolling zone, a wheel 0.001 m past the tolerance on a cell boundary", Ground.Rolling) { Probe = Part.Wheel, Hit = Hit.CellEdge, Over = true },
        new("the rolling zone, a wheel at the tolerance on a heightfield vertex", Ground.Rolling) { Probe = Part.Wheel, Hit = Hit.Vertex },
        new("the rolling zone, a wheel 0.001 m past the tolerance on a heightfield vertex", Ground.Rolling) { Probe = Part.Wheel, Hit = Hit.Vertex, Over = true },
        new("a 5° slope along the heading, ending tilted 9.99°", Ground.Slope) { FinalTiltDeg = 9.99 },
        new("a 5° slope along the heading, ending tilted 10.01°", Ground.Slope) { FinalTiltDeg = 10.01 },
        new("the rolling zone, ending tilted 10.01°", Ground.Rolling) { FinalTiltDeg = 10.01 },
    ];

    private enum Ground
    {
        /// <summary><see cref="VehicleWorlds.Flat"/>.</summary>
        Flat,

        /// <summary><see cref="VehicleWorlds.Slope"/> at 5°, rising along +Z, the vehicle's heading.</summary>
        Slope,

        /// <summary><see cref="VehicleWorlds.SideSlope"/> at 8°, rising along +X, across the heading.</summary>
        SideSlope,

        /// <summary>The committed vehicle world's rolling zone.</summary>
        Rolling,
    }

    private enum Part
    {
        Chassis,
        Wheel,
    }

    /// <summary>Where a wheel probe's ray meets the probe triangle T.</summary>
    private enum Hit
    {
        /// <summary>T's centroid.</summary>
        Interior,

        /// <summary>The midpoint of the cell's diagonal v00 → v11, shared by its two triangles.</summary>
        DiagonalEdge,

        /// <summary>The midpoint of T's edge on its cell's boundary, shared with the neighbouring cell.</summary>
        CellEdge,

        /// <summary>T's vertex off the diagonal, shared by six triangles.</summary>
        Vertex,
    }

    /// <summary>One row per case, by name.</summary>
    public static TheoryData<string> Cases => [.. AllRows.Select(r => r.Name)];

    /// <summary>
    /// US1 scenario 4: Given the row's 30-step trajectory over its world (a <see cref="VehicleWorlds"/> slope or
    /// flat ground, or the committed vehicle world's rolling zone, with probes inside a triangle, on a diagonal
    /// edge, on a cell boundary and on a vertex), the committed placeholders (or the 2⁻⁵ m tolerance of the
    /// flat-ground chassis rows) and the committed selection configuration, When
    /// <c>TerrainPenetrationCheck.Evaluate</c> reads it with the world and a factory that throws if called, Then
    /// a chassis or wheel penetration of exactly the contact tolerance passes, with <c>maxPenetration</c> at the
    /// tolerance (equal to it on flat ground), and one 0.001 m more fails <c>BehaviorCheckFailed</c> for US1.4,
    /// condition <c>penetration above the tolerance</c>, measured that penetration, bound the tolerance, naming
    /// step 15; ending tilted 9.99° passes and 10.01° fails, condition <c>not upright at the end</c>, measured
    /// the tilt, bound 10, naming the last step; and the factory is never called.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void PenetrationIsMeasuredAgainstTheCoreWorld(string row)
    {
        var definition = AllRows.Single(r => r.Name == row);
        var world = WorldOf(definition.Ground);
        var triangles = StaticTriangles(world);
        var config = Placeholders.Value.Clone();
        if (definition.Tolerance is { } tolerance)
        {
            config.ContactTolerance = tolerance;
        }

        var vehicles = CompiledVehicleConfig.Create(config, Hz);
        var selection = Thresholds.Value;
        var bound = (double)vehicles.ContactTolerance;
        var arranged = Arrange(definition, world, vehicles);
        var trajectory = SyntheticTrajectories.Build(Hz, 0, arranged.Frames);
        Assert.Equal(Steps, trajectory.Steps.Count);

        // The arrangement: the probe step's reference depth is the target; every other step is clear (steps 1
        // to 29 but the probe step hold frame 0's pose, so frame 0, the probe step and the last step are all
        // the distinct poses).
        foreach (var k in new[] { 0, ProbeStep, Steps })
        {
            var vehicle = arranged.Frames[k].Vehicles[0];
            var depth = ReferenceDepth(vehicle, vehicles, triangles);
            if (k == ProbeStep && definition.Probe is not null)
            {
                Assert.True(
                    System.Math.Abs(depth - arranged.Target) <= arranged.Resolution / 2.0,
                    $"{row}: the probe pose's reference depth is {depth:R}, not {arranged.Target:R} within {arranged.Resolution / 2.0}");
            }
            else
            {
                Assert.True(depth == 0.0, $"{row}: frame {k}'s reference depth is {depth:R}; only the probe step may touch the ground");
            }
        }

        var engines = new ThrowingEngineFactory();
        var result = TerrainPenetrationCheck.Evaluate(trajectory.InitialState, trajectory.Records, vehicles, selection, world, engines);

        Assert.Equal(0, engines.Calls);
        Assert.Equal(Scenario, result.Scenario);
        Assert.Equal(bound, Assert.Contains("contactTolerance", result.Bounds));
        Assert.Equal((double)selection.Acceleration.MaxTiltDeg, Assert.Contains("maxTiltDeg", result.Bounds));
        var finalTilt = SyntheticTrajectories.TiltDegrees(arranged.Frames[Steps].Vehicles[0].Orientation);
        Close(finalTilt, Assert.Contains("finalTiltDeg", result.Measured), 1e-6, $"{row}: measured finalTiltDeg");
        var maxPenetration = Assert.Contains("maxPenetration", result.Measured);

        if (definition.FinalTiltDeg is { } tilt)
        {
            Assert.Equal(0.0, maxPenetration);
            Close(tilt, finalTilt, 1e-4, $"{row}: the arranged final tilt");
            if (tilt <= 10.0)
            {
                AssertPass(row, result);
                return;
            }

            var upright = AssertFailure(row, result, UprightCondition);
            Close(finalTilt, upright.Measured, 1e-6, $"{row}: the failure's measured tilt");
            Assert.Equal((double)selection.Acceleration.MaxTiltDeg, upright.Bound);
            Assert.Equal((uint)Steps, upright.Step);
            return;
        }

        if (arranged.Exact)
        {
            Assert.Equal(bound, maxPenetration);
        }
        else
        {
            Close(arranged.Target, maxPenetration, arranged.Resolution, $"{row}: measured maxPenetration");
        }

        if (!definition.Over)
        {
            Assert.True(maxPenetration <= bound, $"{row}: measured maxPenetration {maxPenetration:R} is above the bound {bound:R}");
            AssertPass(row, result);
            return;
        }

        var failure = AssertFailure(row, result, PenetrationCondition);
        Close(arranged.Target, failure.Measured, arranged.Resolution, $"{row}: the failure's measured penetration");
        Assert.Equal(bound, failure.Bound);
        Assert.Equal((uint)ProbeStep, failure.Step);
    }

    // ---------------------------------------------------------------- arrangement

    /// <summary>
    /// The row's frames (0 the initial state, k step k), its target depth, its resolution and whether the target
    /// is exact.
    /// </summary>
    private static Arrangement Arrange(PenetrationRow row, CollisionWorld world, CompiledVehicleConfig vehicles)
    {
        var probeTriangle = row.Ground == Ground.Rolling ? RollingProbeTriangle(world) : TriangleUnder(world, ProbeX, ProbeZ);
        world.Heightfield.GetTriangle(probeTriangle, out var a, out var b, out var c);
        var normal = Normal(a, b, c);
        var resolution = row.Ground switch
        {
            Ground.Flat => 2e-7,
            Ground.Rolling => 4e-6,
            _ => 5e-7,
        };
        var tolerance = (double)vehicles.ContactTolerance;
        var exact = row.Ground == Ground.Flat && row.Probe == Part.Chassis && !row.Over;
        var target = row.Over ? tolerance + OverBy : exact ? tolerance : tolerance - (2.0 * resolution);

        var centroid = (D3.Of(a) + D3.Of(b) + D3.Of(c)) * (1.0 / 3.0);
        var clearAt = ((float)centroid.X, (float)centroid.Z);
        var frames = new VehicleFrame[Steps + 1];
        for (var k = 0; k <= Steps; k++)
        {
            var orientation = k == Steps && row.FinalTiltDeg is { } tilt
                ? SyntheticTrajectories.AxisAngle(1.0, 0.0, 0.0, tilt)
                : SyntheticTrajectories.Identity;
            frames[k] = new VehicleFrame([Clear(world, clearAt, orientation)]);
        }

        if (row.Probe is { } part)
        {
            var probe = part == Part.Wheel
                ? WheelProbe(row, vehicles, a, b, c, probeTriangle, normal, target)
                : ChassisProbe(row, vehicles, a, centroid, normal, target);
            frames[ProbeStep] = new VehicleFrame([probe]);
        }

        return new Arrangement(frames, target, resolution, exact);
    }

    /// <summary>
    /// The wheel probe: the chassis up axis along T's normal (leaned 5° toward the front left wheel on the
    /// rolling zone), the front left wheel's ray through the hit point at distance (rest − travel + radius) − target,
    /// the horizontal position rounded to float and the height solved against T's plane.
    /// </summary>
    private static VehicleRecord WheelProbe(
        PenetrationRow row,
        CompiledVehicleConfig vehicles,
        Vec3 a,
        Vec3 b,
        Vec3 c,
        int probeTriangle,
        D3 normal,
        double target)
    {
        var align = Align(normal);
        var lean = SyntheticTrajectories.Multiply(
            SyntheticTrajectories.AxisAngle(0.0, 0.0, 1.0, WheelLeanDeg),
            SyntheticTrajectories.AxisAngle(1.0, 0.0, 0.0, WheelLeanDeg));
        var orientation = row.Ground == Ground.Rolling ? SyntheticTrajectories.Multiply(align, lean) : align;
        var (_, up, _) = D3.Axes(orientation);
        var reach = WheelReach(vehicles) - target;
        var hit = HitPoint(row.Hit, a, b, c, probeTriangle);
        var attach = D3.Of(vehicles.WheelAttach[ProbeWheel]);
        var position = hit + (up * reach) - D3.Rotate(orientation, attach);
        var x = (float)position.X;
        var z = (float)position.Z;

        // The ray from A = (x, y, z) + R·attach along −up meets T's plane after t = n·(A − a) / (n·up), which
        // grows by n.y / (n·up) per metre of y: solve t = reach.
        var rotated = D3.Rotate(orientation, attach);
        var along = D3.Dot(normal, up);
        double RayLength(double height) => D3.Dot(normal, new D3(x, height, z) + rotated - D3.Of(a)) / along;
        var y = (float)(position.Y + ((reach - RayLength(position.Y)) * along / normal.Y));

        var travel = vehicles.SuspensionTravel;
        return new VehicleRecord
        {
            Id = 1,
            Position = (x, y, z),
            Orientation = orientation,
            Wheels = SyntheticTrajectories.Wheels(contact: 1, compression: travel),
        };
    }

    /// <summary>
    /// The chassis probe: the vehicle on its roof (aligned with T's plane on a <see cref="VehicleWorlds"/> slope;
    /// tipped 25° and 20° more on the rolling zone, so one roof corner is lowest), its lowest box corner placed
    /// target below T's plane at T's centroid, the horizontal position rounded to float and the height solved.
    /// </summary>
    private static VehicleRecord ChassisProbe(PenetrationRow row, CompiledVehicleConfig vehicles, Vec3 a, D3 centroid, D3 normal, double target)
    {
        var align = Align(normal);
        var tip = SyntheticTrajectories.Multiply(
            SyntheticTrajectories.AxisAngle(0.0, 0.0, 1.0, RoofRollDeg),
            SyntheticTrajectories.AxisAngle(1.0, 0.0, 0.0, RoofPitchDeg));
        var orientation = row.Ground == Ground.Rolling
            ? SyntheticTrajectories.Multiply(align, SyntheticTrajectories.Multiply(UpsideDown, tip))
            : SyntheticTrajectories.Multiply(align, UpsideDown);

        // The lowest corner along T's normal; on the rolling zone it must be the only one near the ground.
        var corners = BoxCorners(vehicles)
            .Select(local => (Local: local, Height: D3.Dot(normal, D3.Rotate(orientation, local))))
            .OrderBy(p => p.Height)
            .ToArray();
        if (row.Ground == Ground.Rolling)
        {
            var apart = corners[1].Height - corners[0].Height;
            Assert.True(apart > 0.1, $"{row.Name}: the tipped roof's two lowest corners are {apart:R} m apart along T's normal, not more than 0.1 m");
        }

        var lowest = D3.Rotate(orientation, corners[0].Local);
        var position = centroid - (normal * target) - lowest;
        var x = (float)position.X;
        var z = (float)position.Z;

        // The lowest corner's depth below T's plane, −n·(C − a), falls by n.y per metre of y: solve it to target.
        double Depth(double height) => -D3.Dot(normal, new D3(x, height, z) + lowest - D3.Of(a));
        var y = (float)(position.Y + ((Depth(position.Y) - target) / normal.Y));
        return new VehicleRecord
        {
            Id = 1,
            Position = (x, y, z),
            Orientation = orientation,
            Wheels = SyntheticTrajectories.Wheels(contact: 0),
        };
    }

    /// <summary>The clear pose: upright 3 m above the ground under <paramref name="at"/>, no wheel in contact.</summary>
    private static VehicleRecord Clear(CollisionWorld world, (float X, float Z) at, (float X, float Y, float Z, float W) orientation) => new()
    {
        Id = 1,
        Position = (at.X, world.HeightAt(at.X, at.Z) + ClearHeight, at.Z),
        Orientation = orientation,
        Wheels = SyntheticTrajectories.Wheels(contact: 0),
    };

    /// <summary>Where the probe's ray meets T, by the row's <see cref="Hit"/>.</summary>
    private static D3 HitPoint(Hit hit, Vec3 a, Vec3 b, Vec3 c, int probeTriangle)
    {
        // Triangle k = 0 is (v00, v11, v10), k = 1 is (v00, v01, v11) (contracts/collision-data-format.md).
        var lower = (probeTriangle & 1) == 0;
        var v11 = lower ? b : c;
        return hit switch
        {
            Hit.Interior => (D3.Of(a) + D3.Of(b) + D3.Of(c)) * (1.0 / 3.0),
            Hit.DiagonalEdge => (D3.Of(a) + D3.Of(v11)) * 0.5,
            Hit.CellEdge => lower ? (D3.Of(b) + D3.Of(c)) * 0.5 : (D3.Of(a) + D3.Of(b)) * 0.5,
            _ => lower ? D3.Of(c) : D3.Of(b),
        };
    }

    /// <summary>
    /// The rotation that turns world up onto <paramref name="normal"/> about the horizontal axis up × n: the
    /// identity for a vertical normal.
    /// </summary>
    private static (float X, float Y, float Z, float W) Align(D3 normal)
    {
        if (normal.X == 0.0 && normal.Z == 0.0)
        {
            return SyntheticTrajectories.Identity;
        }

        return SyntheticTrajectories.AxisAngle(normal.Z, 0.0, -normal.X, System.Math.Acos(normal.Y) * 180.0 / System.Math.PI);
    }

    /// <summary>
    /// The rolling zone's probe triangle: the first heightfield triangle, in ID order, whose centroid is inside
    /// x ∈ [150, 250), z ∈ [90, 128) and whose normal is at least 4° from vertical.
    /// </summary>
    private static int RollingProbeTriangle(CollisionWorld world)
    {
        for (var id = 0; id < world.HeightfieldTriangleCount; id++)
        {
            world.Heightfield.GetTriangle(id, out var a, out var b, out var c);
            var centroid = (D3.Of(a) + D3.Of(b) + D3.Of(c)) * (1.0 / 3.0);
            if (!(centroid.X >= RollingMinX && centroid.X < RollingMaxX && centroid.Z >= RollingMinZ && centroid.Z < RollingMaxZ))
            {
                continue;
            }

            if (System.Math.Acos(Normal(a, b, c).Y) * 180.0 / System.Math.PI >= RollingMinTiltDeg)
            {
                return id;
            }
        }

        Assert.Fail($"The rolling zone holds no heightfield triangle in x ∈ [{RollingMinX}, {RollingMaxX}), z ∈ [{RollingMinZ}, {RollingMaxZ}) tilted {RollingMinTiltDeg}° or more.");
        return -1;
    }

    /// <summary>The heightfield triangle under (x, z) by the format's fixed diagonal rule (triangle k = 0 where u ≥ w).</summary>
    private static int TriangleUnder(CollisionWorld world, float x, float z)
    {
        var heightfield = world.Heightfield;
        var i = (int)System.Math.Floor((x - heightfield.OriginX) / heightfield.CellSize);
        var j = (int)System.Math.Floor((z - heightfield.OriginZ) / heightfield.CellSize);
        var u = (x - (heightfield.OriginX + (i * heightfield.CellSize))) / heightfield.CellSize;
        var w = (z - (heightfield.OriginZ + (j * heightfield.CellSize))) / heightfield.CellSize;
        return (2 * ((j * (heightfield.Columns - 1)) + i)) + (u >= w ? 0 : 1);
    }

    private static CollisionWorld WorldOf(Ground ground) => ground switch
    {
        Ground.Flat => VehicleWorlds.Flat().World,
        Ground.Slope => VehicleWorlds.Slope(5f).World,
        Ground.SideSlope => VehicleWorlds.SideSlope(8f).World,
        _ => VehicleWorld.Value,
    };

    // ---------------------------------------------------------------- the test-side reference

    /// <summary>
    /// The pose's reference depth: the largest of the four wheels' penetrations (each ray against every static
    /// triangle) and the chassis box's separating-axis penetration (against every static triangle), in double.
    /// </summary>
    private static double ReferenceDepth(VehicleRecord vehicle, CompiledVehicleConfig vehicles, StaticTriangle[] triangles)
    {
        var (right, up, forward) = D3.Axes(vehicle.Orientation);
        var position = new D3(vehicle.Position.X, vehicle.Position.Y, vehicle.Position.Z);
        var deepest = 0.0;
        var down = up * -1.0;
        var length = (double)vehicles.WheelRayLength;
        for (var w = 0; w < 4; w++)
        {
            var origin = position + D3.Rotate(vehicle.Orientation, D3.Of(vehicles.WheelAttach[w]));
            if (FirstHit(origin, down, length, triangles) is { } distance)
            {
                deepest = System.Math.Max(deepest, System.Math.Max(0.0, WheelReach(vehicles) - distance));
            }
        }

        var half = D3.Of(vehicles.ChassisHalfExtents);
        var centre = position + (up * vehicles.ChassisOffsetY);
        var axes = new[] { right, up, forward };
        var reach = new D3(
            (System.Math.Abs(right.X) * half.X) + (System.Math.Abs(up.X) * half.Y) + (System.Math.Abs(forward.X) * half.Z),
            (System.Math.Abs(right.Y) * half.X) + (System.Math.Abs(up.Y) * half.Y) + (System.Math.Abs(forward.Y) * half.Z),
            (System.Math.Abs(right.Z) * half.X) + (System.Math.Abs(up.Z) * half.Y) + (System.Math.Abs(forward.Z) * half.Z));
        foreach (var triangle in triangles)
        {
            if (!Overlaps(centre - reach, centre + reach, triangle))
            {
                continue;
            }

            deepest = System.Math.Max(deepest, BoxTrianglePenetration(centre, axes, half, triangle));
        }

        return deepest;
    }

    /// <summary>(rest − travel) + radius, in double: a wheel's penetration is this minus its ray's hit distance.</summary>
    private static double WheelReach(CompiledVehicleConfig vehicles) =>
        ((double)vehicles.SuspensionRestLength - vehicles.SuspensionTravel) + vehicles.WheelRadius;

    /// <summary>The distance along the unit <paramref name="direction"/> to the first triangle within <paramref name="length"/>, or null.</summary>
    private static double? FirstHit(D3 origin, D3 direction, double length, StaticTriangle[] triangles)
    {
        var end = origin + (direction * length);
        var min = D3.Min(origin, end);
        var max = D3.Max(origin, end);
        double? best = null;
        foreach (var triangle in triangles)
        {
            if (!Overlaps(min, max, triangle))
            {
                continue;
            }

            var a = D3.Of(triangle.A);
            var edge1 = D3.Of(triangle.B) - a;
            var edge2 = D3.Of(triangle.C) - a;
            var p = D3.Cross(direction, edge2);
            var determinant = D3.Dot(edge1, p);
            if (System.Math.Abs(determinant) < 1e-15)
            {
                continue;
            }

            var s = origin - a;
            var u = D3.Dot(s, p) / determinant;
            var q = D3.Cross(s, edge1);
            var v = D3.Dot(direction, q) / determinant;
            if (u < -EdgeSlack || v < -EdgeSlack || u + v > 1.0 + EdgeSlack)
            {
                continue;
            }

            var t = D3.Dot(edge2, q) / determinant;
            if (t >= 0.0 && t <= length && (best is null || t < best))
            {
                best = t;
            }
        }

        return best;
    }

    /// <summary>
    /// The separating-axis penetration depth of the oriented box (centre, unit axes, half-extents) and the
    /// triangle, in double: the least overlap over the triangle's normal, the box's three axes and the nine
    /// products of a triangle edge and a box axis (those shorter than 1e-9 skipped); 0 when an axis separates them.
    /// </summary>
    private static double BoxTrianglePenetration(D3 centre, D3[] axes, D3 half, StaticTriangle triangle)
    {
        var vertices = new[] { D3.Of(triangle.A), D3.Of(triangle.B), D3.Of(triangle.C) };
        var candidates = new List<D3> { D3.Normalised(D3.Cross(vertices[1] - vertices[0], vertices[2] - vertices[0])) };
        candidates.AddRange(axes);
        for (var e = 0; e < 3; e++)
        {
            var edge = vertices[(e + 1) % 3] - vertices[e];
            foreach (var axis in axes)
            {
                var cross = D3.Cross(edge, axis);
                if (D3.Length(cross) > 1e-9)
                {
                    candidates.Add(D3.Normalised(cross));
                }
            }
        }

        var least = double.PositiveInfinity;
        foreach (var axis in candidates)
        {
            var middle = D3.Dot(centre, axis);
            var radius = (half.X * System.Math.Abs(D3.Dot(axes[0], axis))) + (half.Y * System.Math.Abs(D3.Dot(axes[1], axis))) + (half.Z * System.Math.Abs(D3.Dot(axes[2], axis)));
            var low = vertices.Min(v => D3.Dot(v, axis));
            var high = vertices.Max(v => D3.Dot(v, axis));
            var overlap = System.Math.Min(middle + radius - low, high - (middle - radius));
            if (overlap <= 0.0)
            {
                return 0.0;
            }

            least = System.Math.Min(least, overlap);
        }

        return least;
    }

    /// <summary>The box's eight corners in the chassis frame: (±hx, offsetY ± hy, ±hz).</summary>
    private static IEnumerable<D3> BoxCorners(CompiledVehicleConfig vehicles)
    {
        var half = vehicles.ChassisHalfExtents;
        foreach (var sx in new[] { -1.0, 1.0 })
        {
            foreach (var sy in new[] { -1.0, 1.0 })
            {
                foreach (var sz in new[] { -1.0, 1.0 })
                {
                    yield return new D3(sx * half.X, vehicles.ChassisOffsetY + (sy * half.Y), sz * half.Z);
                }
            }
        }
    }

    private static bool Overlaps(D3 min, D3 max, StaticTriangle triangle) =>
        !(System.Math.Max(System.Math.Max(triangle.A.X, triangle.B.X), triangle.C.X) < min.X
            || System.Math.Min(System.Math.Min(triangle.A.X, triangle.B.X), triangle.C.X) > max.X
            || System.Math.Max(System.Math.Max(triangle.A.Y, triangle.B.Y), triangle.C.Y) < min.Y
            || System.Math.Min(System.Math.Min(triangle.A.Y, triangle.B.Y), triangle.C.Y) > max.Y
            || System.Math.Max(System.Math.Max(triangle.A.Z, triangle.B.Z), triangle.C.Z) < min.Z
            || System.Math.Min(System.Math.Min(triangle.A.Z, triangle.B.Z), triangle.C.Z) > max.Z);

    /// <summary>The unit normal (B − A) × (C − A), in double: up for a heightfield triangle.</summary>
    private static D3 Normal(Vec3 a, Vec3 b, Vec3 c) => D3.Normalised(D3.Cross(D3.Of(b) - D3.Of(a), D3.Of(c) - D3.Of(a)));

    /// <summary>The world's kept static triangles, the ones the core hands an engine.</summary>
    private static StaticTriangle[] StaticTriangles(CollisionWorld world)
    {
        var triangles = new StaticTriangle[world.StaticTriangleCount];
        world.CopyStaticTriangles(triangles);
        return triangles;
    }

    // ---------------------------------------------------------------- assertions and configuration

    private static void AssertPass(string row, CheckResult result)
    {
        Assert.True(result.Verdict == CheckVerdict.Pass, $"{row}: the verdict is {result.Verdict} ({result.Failure}), not Pass");
        Assert.Null(result.Failure);
    }

    private static CheckFailure AssertFailure(string row, CheckResult result, string condition)
    {
        Assert.True(result.Verdict == CheckVerdict.Fail, $"{row}: the verdict is {result.Verdict}, not Fail");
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

    /// <summary>
    /// One row: its name and world, then either a probe (the part, where a wheel's ray meets T, whether it sits
    /// 0.001 m past the tolerance, and the tolerance when not the committed placeholder) or a final tilt.
    /// </summary>
    private sealed record PenetrationRow(string Name, Ground Ground)
    {
        public Part? Probe { get; init; }

        public Hit Hit { get; init; } = Hit.Interior;

        public bool Over { get; init; }

        public float? Tolerance { get; init; }

        public double? FinalTiltDeg { get; init; }
    }

    /// <summary>A row's frames, the depth its probe step is arranged at, the depth its coordinates resolve, and whether that depth is exact.</summary>
    private sealed record Arrangement(VehicleFrame[] Frames, double Target, double Resolution, bool Exact);

    /// <summary>A vector in double, for the arrangement and the test-side reference.</summary>
    private readonly record struct D3(double X, double Y, double Z)
    {
        public static D3 operator +(D3 a, D3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

        public static D3 operator -(D3 a, D3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

        public static D3 operator *(D3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);

        public static D3 Of(Vec3 v) => new(v.X, v.Y, v.Z);

        public static double Dot(D3 a, D3 b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);

        public static D3 Cross(D3 a, D3 b) => new((a.Y * b.Z) - (a.Z * b.Y), (a.Z * b.X) - (a.X * b.Z), (a.X * b.Y) - (a.Y * b.X));

        public static double Length(D3 a) => System.Math.Sqrt(Dot(a, a));

        public static D3 Normalised(D3 a) => a * (1.0 / Length(a));

        public static D3 Min(D3 a, D3 b) => new(System.Math.Min(a.X, b.X), System.Math.Min(a.Y, b.Y), System.Math.Min(a.Z, b.Z));

        public static D3 Max(D3 a, D3 b) => new(System.Math.Max(a.X, b.X), System.Math.Max(a.Y, b.Y), System.Math.Max(a.Z, b.Z));

        /// <summary>The rotation's axes in double from the float bits, normalised by |q|² as the core's <c>Quat.Axes</c> is.</summary>
        public static (D3 Right, D3 Up, D3 Forward) Axes((float X, float Y, float Z, float W) q)
        {
            double x = q.X, y = q.Y, z = q.Z, w = q.W;
            var s = 2.0 / ((x * x) + (y * y) + (z * z) + (w * w));
            return (
                new D3(1.0 - (s * ((y * y) + (z * z))), s * ((x * y) + (z * w)), s * ((x * z) - (y * w))),
                new D3(s * ((x * y) - (z * w)), 1.0 - (s * ((x * x) + (z * z))), s * ((y * z) + (x * w))),
                new D3(s * ((x * z) + (y * w)), s * ((y * z) - (x * w)), 1.0 - (s * ((x * x) + (y * y)))));
        }

        public static D3 Rotate((float X, float Y, float Z, float W) q, D3 v)
        {
            var (right, up, forward) = Axes(q);
            return (right * v.X) + (up * v.Y) + (forward * v.Z);
        }
    }

    /// <summary>An engine factory the oracle must never use: every member throws, and every call is counted.</summary>
    private sealed class ThrowingEngineFactory : IVehicleEngineFactory
    {
        public int Calls { get; private set; }

        public EngineIdentity Identity
        {
            get
            {
                Calls++;
                throw new InvalidOperationException("US1.4's oracle read the engine factory's identity; it must read only canonical states and the collision world.");
            }
        }

        public IVehicleEngine Create()
        {
            Calls++;
            throw new InvalidOperationException("US1.4's oracle created an engine; it must read only canonical states and the collision world.");
        }
    }
}
