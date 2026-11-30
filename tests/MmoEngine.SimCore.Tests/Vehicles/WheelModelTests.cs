using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Tests.Vehicles.Config;
using MmoEngine.SimCore.Vehicles;

namespace MmoEngine.SimCore.Tests.Vehicles;

/// <summary>
/// <c>WheelModel</c>, stage V2 of the vehicle step (FR-005, FR-008, FR-033; specs/016-vehicle-physics-selection/data-model.md,
/// Vehicle state and World step order; research R2; tasks.md T019): per vehicle and per substep, the core
/// casts each wheel's ray from its attach point along the chassis down axis through the core's
/// <c>CollisionWorld.SegmentQuery</c>, sets each wheel's compression, contact, spin and steering angle, and
/// applies the suspension and tire impulses to the chassis velocities it owns, the tires solved by
/// <c>vehicles.tireSolverIterations</c> Gauss–Seidel passes. Every test runs on <see cref="VehicleWorlds"/>'
/// flat ground and slopes (one row stands on the flat top of <see cref="VehicleWorlds.Wall"/>'s box), at 20,
/// 30 and 60 Hz, from the contract's placeholders (<see cref="VehicleConfigRuleTableTests.Placeholders"/>).
/// </summary>
/// <remarks>
/// <para>
/// <c>new WheelModel(CompiledVehicleConfig config, CollisionWorld collision)</c> is the world-owned stage: its
/// buffers are allocated once, when the world creates it. <c>Substep(ref VehicleState vehicle, Buttons buttons)</c>
/// runs one substep for one vehicle: it writes the vehicle's four <c>WheelState</c>s (front left, front right,
/// rear left, rear right) and its <c>LinearVelocity</c> and <c>AngularVelocity</c>, and nothing else (the
/// engine integrates the pose, stage V3), and returns a <c>WheelModelResult</c> counting the work done, as
/// 015's <c>MovementResult</c> does: <c>Rays</c>, the segment queries made (one per wheel), and
/// <c>TirePasses</c>, the Gauss–Seidel passes run over the four tires. The wheel state it is given holds the
/// previous substep's compression, which the damper reads as ṡ.
/// </para>
/// <para>
/// The expected values are this test's own: each wheel's ray is computed in double from the vehicle's pose,
/// start = position + R·attach and direction R·(0, −1, 0), <c>WheelRayLength</c> (rest + radius = 0.7 m) long,
/// then met either by the core's <c>SegmentQuery</c> (hit distance = T · length) or by the world's known
/// support plane. With hit distance d, the data model's compression is <c>rest − length</c> with
/// length = clamp(d − radius, rest − travel, rest): 0.35 − clamp(d − 0.35, 0, 0.35) m with the
/// placeholders; a ray that misses gives compression 0 and contact 0.
/// </para>
/// </remarks>
public sealed class WheelModelTests
{
    private const int WheelCount = 4;
    private const float WheelRadius = 0.35f;
    private const float RestLength = 0.35f;
    private const float Travel = 0.35f;
    private const float AttachY = -0.26f;
    private const float MassKg = 2000f;
    private const float DriveForce = 8000f;

    /// <summary>No button held: the neutral input.</summary>
    private const Buttons NoButtons = 0;

    /// <summary>The tolerance on a compression against this test's ray: a few float roundings of a 0.7 m ray.</summary>
    private const double CompressionTolerance = 1e-5;

    /// <summary>The tolerance between the two oracles, the core's query and the support plane.</summary>
    private const double OracleTolerance = 1e-4;

    /// <summary>The wheels' attach points in the chassis frame: front left, front right, rear left, rear right.</summary>
    private static readonly D3[] Attach =
    [
        new(-0.85f, AttachY, 1.4f),
        new(0.85f, AttachY, 1.4f),
        new(-0.85f, AttachY, -1.4f),
        new(0.85f, AttachY, -1.4f),
    ];

    private static readonly Lazy<VehicleWorld> FlatWorld = new(VehicleWorlds.Flat);
    private static readonly Lazy<VehicleWorld> Slope2World = new(() => VehicleWorlds.Slope(2f));
    private static readonly Lazy<VehicleWorld> Slope10World = new(() => VehicleWorlds.Slope(10f));
    private static readonly Lazy<VehicleWorld> SideSlope3World = new(() => VehicleWorlds.SideSlope(3f));
    private static readonly Lazy<VehicleWorld> SideSlope6World = new(() => VehicleWorlds.SideSlope(6f));
    private static readonly Lazy<VehicleWorld> SideSlope8World = new(() => VehicleWorlds.SideSlope(8f));
    private static readonly Lazy<VehicleWorld> SideSlope10World = new(() => VehicleWorlds.SideSlope(10f));
    private static readonly Lazy<VehicleWorld> WallTopWorld = new(() => VehicleWorlds.Wall(WallTopThickness));

    /// <summary><see cref="VehicleWorlds.Wall"/>'s thickest box, 4 m deep: its flat top (y = 3, z from 16 to 20) holds a whole chassis.</summary>
    private const float WallTopThickness = 4f;

    /// <summary>The poses whose rays the query test follows; each position is given the spawn centre height.</summary>
    private static readonly PoseRow[] RayRows =
    [
        new("flat-upright-at-spawn", "flat", h => new D3(0.0, h, 0.0), Rot.Identity),
        new("flat-pitched-nose-down-2", "flat", h => new D3(0.0, h, 0.0), Rot.AboutX(2.0)),
        new("flat-pitched-nose-down-6-front-bottomed-rear-misses", "flat", h => new D3(0.0, h, 0.0), Rot.AboutX(6.0)),
        new("flat-rolled-5", "flat", h => new D3(0.0, h, 0.0), Rot.AboutZ(5.0)),
        new("flat-yawed-30-pitched-nose-up-3", "flat", h => new D3(2.5, h, -1.5), Rot.AboutY(30.0).Then(Rot.AboutX(-3.0))),
        new("slope-2-upright", "slope-2", h => new D3(0.0, h, 0.0), Rot.Identity),
        new("slope-10-upright-front-bottomed-rear-misses", "slope-10", h => new D3(0.0, h, 0.0), Rot.Identity),
        new("slope-10-aligned-with-the-slope", "slope-10", h => SlopeNormal(10.0) * h, Rot.AboutX(-10.0)),
        new("slope-10-pitched-up-8-two-degrees-short-of-it", "slope-10", h => SlopeNormal(10.0) * h, Rot.AboutX(-8.0)),
        new("side-slope-3-yawed-30", "side-slope-3", h => new D3(0.0, h, 0.0), Rot.AboutY(30.0)),
        new("side-slope-8-yawed-90-uphill", "side-slope-8", h => new D3(0.0, h, 0.0), Rot.AboutY(90.0)),
        new("wall-top-all-four-on-the-mesh", "wall-top", h => new D3(0.0, VehicleWorlds.WallHeight + h, 18.0), Rot.Identity),
        new("wall-edge-front-on-the-mesh-rear-over-the-ground", "wall-top", h => new D3(0.0, VehicleWorlds.WallHeight + h, 15.5), Rot.Identity),
    ];

    /// <summary>Upright vehicles whose attach points are the row's distance d above the ground under the vehicle's origin.</summary>
    private static readonly (string Name, string World, double Clearance)[] CompressionRows =
    [
        ("flat-ray-misses", "flat", 0.75),
        ("flat-ray-almost-full-length", "flat", 0.69),
        ("flat-spawn-compression", "flat", 0.591),
        ("flat-half-travel", "flat", 0.525),
        ("flat-full-travel", "flat", 0.35),
        ("flat-bottomed-out", "flat", 0.30),
        ("flat-deeply-bottomed-out", "flat", 0.20),
        ("slope-2-front-more-compressed", "slope-2", 0.591),
        ("slope-10-front-bottomed-out-rear-misses", "slope-10", 0.591),
        ("side-slope-6-right-more-compressed", "side-slope-6", 0.591),
    ];

    /// <summary>The contact rows: the pose and the contact each wheel must report.</summary>
    private static readonly (PoseRow Pose, byte[] Contacts)[] ContactRows =
    [
        (new("flat-reaches", "flat", _ => new D3(0.0, 0.69 - AttachY, 0.0), Rot.Identity), new byte[] { 1, 1, 1, 1 }),
        (new("flat-just-short", "flat", _ => new D3(0.0, 0.71 - AttachY, 0.0), Rot.Identity), new byte[] { 0, 0, 0, 0 }),
        (new("slope-10-front-hits-rear-misses", "slope-10", h => new D3(0.0, h, 0.0), Rot.Identity), new byte[] { 1, 1, 0, 0 }),
        (new("side-slope-10-right-hits-left-misses", "side-slope-10", h => new D3(0.0, h, 0.0), Rot.Identity), new byte[] { 0, 1, 0, 1 }),
        (new("roof-down-rays-point-up", "flat", _ => new D3(0.0, 0.5, 0.0), Rot.AboutZ(180.0)), new byte[] { 0, 0, 0, 0 }),
        (new("on-its-side-rays-are-level", "flat", _ => new D3(0.0, 1.0, 0.0), Rot.AboutZ(90.0)), new byte[] { 0, 0, 0, 0 }),
        (new("wall-top-all-four", "wall-top", h => new D3(0.0, VehicleWorlds.WallHeight + h, 18.0), Rot.Identity), new byte[] { 1, 1, 1, 1 }),
        (new("wall-edge-front-only", "wall-top", h => new D3(0.0, VehicleWorlds.WallHeight + h, 15.5), Rot.Identity), new byte[] { 1, 1, 0, 0 }),
    ];

    public static TheoryData<string, int> RayCases => TestRates.WithRateLast<string>([.. RayRows.Select(r => r.Name)]);

    public static TheoryData<string, int> CompressionCases => TestRates.WithRateLast<string>([.. CompressionRows.Select(r => r.Name)]);

    public static TheoryData<string, int> ContactCases => TestRates.WithRateLast<string>([.. ContactRows.Select(r => r.Pose.Name)]);

    /// <summary>
    /// Rows <c>(rest length, travel, whether rest − (rest − travel) rounds above the travel in float, hz)</c>: the two
    /// pairs the review measured overshooting, the placeholders before tasks.md T074 (0.35/0.25 m; today's 0.35/0.35 m
    /// subtracts 0 and cannot round) and a pair that rounds below, at every rate.
    /// </summary>
    public static TheoryData<float, float, bool, int> BottomedOutCases
    {
        get
        {
            (float RestLength, float SuspensionTravel, bool RoundsAbove)[] pairs = [(0.1f, 0.02f, true), (0.35f, 0.12f, true), (0.35f, 0.25f, false), (0.3f, 0.1f, false)];
            var data = new TheoryData<float, float, bool, int>();
            foreach (var (rest, travel, roundsAbove) in pairs)
            {
                foreach (var hz in TestRates.Hz)
                {
                    data.Add(rest, travel, roundsAbove, hz);
                }
            }

            return data;
        }
    }

    public static TheoryData<string, int> SpinCases => TestRates.WithRateLast(
        "rolling-forward",
        "rolling-backward",
        "facing-plus-x",
        "sliding-sideways",
        "airborne-holds-every-spin",
        "front-on-the-wall-rear-airborne-holds-the-rear",
        "never-read-by-a-force");

    public static TheoryData<string, int> SteeringButtonCases => TestRates.WithRateLast("left", "right", "forward-and-left", "back-and-right");

    public static TheoryData<int, int> RatesAndSubsteps => TestRates.With(1, 2);

    public static TheoryData<int, int> SpawnRatesAndSubsteps => TestRates.With(1, 2, 8);

    public static TheoryData<int, int> PassCases => TestRates.WithRateLast(1, 2, 4, 16);

    /// <summary>
    /// research R2 ("Cast each wheel's segment from its attachment point along the chassis down axis, rest
    /// length plus radius long, with the core's <c>CollisionWorld.SegmentQuery</c>"): Given a vehicle in the
    /// row's pose (upright, pitched 2° and 6°, rolled, yawed and pitched on flat ground; upright on a 2° and a 10°
    /// slope, aligned with the 10° slope and pitched 2° short of it; yawed across a 3° and an 8° side slope; on
    /// the box top of the wall world, whose stored triangles face down so only a double-sided query meets them
    /// from above; and half on it), When one substep runs, Then it makes
    /// exactly 4 ray queries, and each wheel's contact and compression are those of the core's
    /// <c>SegmentQuery</c> over that wheel's own ray, from its attach point along R·(0, −1, 0), 0.7 m long,
    /// within 1e-5 m; the support plane's closed form agrees with the query.
    /// </summary>
    [Theory]
    [MemberData(nameof(RayCases))]
    public void RaysUseTheCoreSegmentQueryFromEachAttachPoint(string caseName, int hz)
    {
        var row = RayRows.Single(r => r.Name == caseName);
        var config = Compiled(hz);
        var world = World(row.WorldName);
        var position = Rounded(row.Position(SpawnCentre(config)));
        var vehicle = Vehicle(position, row.Orientation, default, default, SpawnWheels(config));
        var model = new WheelModel(config, world.World);

        var result = model.Substep(ref vehicle, Buttons.Forward);

        var label = $"{caseName} at {hz} Hz";
        Assert.True(result.Rays == WheelCount, $"{label}: the substep made {result.Rays} ray queries, expected one per wheel ({WheelCount})");
        var wheels = WheelsOf(vehicle);
        for (var w = 0; w < WheelCount; w++)
        {
            var (start, direction) = WheelRay(position, row.Orientation, w);
            var query = QueryOracle(world.World, start, direction, config.WheelRayLength);
            var plane = PlaneOracle(SupportPlane(row.WorldName, start), start, direction, config.WheelRayLength);
            Assert.True(
                query.Hit == plane.Hit && System.Math.Abs(query.Compression - plane.Compression) <= OracleTolerance,
                $"{label}, wheel {w}: the test's oracles disagree, query {query} and plane {plane}");

            AssertWheel(wheels[w], query, $"{label}, wheel {w} (ray from {start} along {direction})");
        }
    }

    /// <summary>
    /// data-model.md, WheelState (<c>Compression</c>: "<c>rest − length</c> in [0, <c>suspensionTravel</c>], where
    /// length = (ray hit distance − radius) clamped to [rest − travel, rest], and 0 when the ray misses"): Given
    /// an upright vehicle whose attach points stand the row's distance above the ground under its origin (on
    /// flat ground from beyond the ray's 0.7 m to 0.2 m, so that the length runs from rest to past full travel;
    /// on a 2° and a 10° slope along its heading and a 6° slope across it, so each wheel's ground differs),
    /// When one substep runs, Then each wheel's compression is 0.35 − clamp(d − 0.35, 0, 0.35) m for its own
    /// vertical hit distance d (the attach point's height above the heightfield under it) within 1e-5 m, is
    /// 0 when d exceeds 0.7 m, and is never below 0 or above the 0.35 m travel, bottomed out included.
    /// </summary>
    [Theory]
    [MemberData(nameof(CompressionCases))]
    public void CompressionIsRestMinusLengthClampedToTravel(string caseName, int hz)
    {
        var row = CompressionRows.Single(r => r.Name == caseName);
        var config = Compiled(hz);
        var world = World(row.World);
        var position = Rounded(new D3(0.0, world.GroundHeight(0f, 0f) + row.Clearance - AttachY, 0.0));
        var vehicle = Vehicle(position, Rot.Identity, default, default, SpawnWheels(config));
        var model = new WheelModel(config, world.World);

        model.Substep(ref vehicle, NoButtons);

        var label = $"{caseName} at {hz} Hz";
        var wheels = WheelsOf(vehicle);
        for (var w = 0; w < WheelCount; w++)
        {
            var (start, _) = WheelRay(position, Rot.Identity, w);
            var distance = start.Y - world.GroundHeight((float)start.X, (float)start.Z);
            var expected = distance >= 0.0 && distance <= config.WheelRayLength ? (true, CompressionAt(distance)) : (false, 0.0);
            var wheelLabel = $"{label}, wheel {w} (attach point {distance:R} m above the ground)";
            AssertWheel(wheels[w], expected, wheelLabel);
            Assert.True(
                wheels[w].Compression >= 0f && wheels[w].Compression <= Travel,
                $"{wheelLabel}: compression {wheels[w].Compression:R} m is outside [0, {Travel}]");
        }
    }

    /// <summary>
    /// data-model.md, WheelState (<c>Compression</c> "in [0, <c>suspensionTravel</c>]", capped at the travel): Given a
    /// configuration with the row's rest length and travel (each valid, travel ≤ rest) and an upright vehicle on
    /// flat ground whose attach points stand radius + (rest − travel) / 2 above it, so every wheel is bottomed out
    /// (its length clamped to rest − travel), When one substep runs, Then every wheel is in contact with a
    /// compression of at most the travel: where float rounding makes rest − (rest − travel) one step above the
    /// travel (0.1/0.02 and 0.35/0.12 m), the compression is the travel, bit for bit; elsewhere (0.35/0.25 m, the
    /// placeholders before tasks.md T074, and 0.3/0.1 m, which rounds one step below), it is rest − (rest − travel),
    /// bit for bit, which the cap leaves unchanged.
    /// </summary>
    [Theory]
    [MemberData(nameof(BottomedOutCases))]
    public void ABottomedOutWheelsCompressionIsAtMostTheTravel(float rest, float travel, bool roundsAboveTravel, int hz)
    {
        var shortest = rest - travel;
        var uncapped = rest - shortest;
        Assert.True(
            (uncapped > travel) == roundsAboveTravel,
            $"rest {rest:R} and travel {travel:R}: rest - (rest - travel) is {uncapped:R}, so the row's roundsAboveTravel must be {uncapped > travel}");

        var vehicles = VehicleConfigRuleTableTests.Placeholders();
        vehicles.SuspensionRestLength = rest;
        vehicles.SuspensionTravel = travel;
        var config = CompiledVehicleConfig.Create(vehicles, hz);
        var world = World("flat");
        var clearance = WheelRadius + ((double)shortest / 2.0);
        var position = Rounded(new D3(0.0, world.GroundHeight(0f, 0f) + clearance - AttachY, 0.0));
        var vehicle = Vehicle(position, Rot.Identity, default, default, SpawnWheels(config));
        var model = new WheelModel(config, world.World);

        model.Substep(ref vehicle, NoButtons);

        var expected = roundsAboveTravel ? travel : uncapped;
        var wheels = WheelsOf(vehicle);
        for (var w = 0; w < WheelCount; w++)
        {
            var label = $"rest {rest:R}, travel {travel:R} at {hz} Hz, wheel {w}";
            Assert.True(wheels[w].Contact == 1, $"{label}: the bottomed-out wheel is out of contact");
            Assert.True(
                wheels[w].Compression <= travel,
                $"{label}: compression {wheels[w].Compression:R} (0x{Bits(wheels[w].Compression):x8}) is above the travel {travel:R} (0x{Bits(travel):x8})");
            Assert.True(
                Bits(wheels[w].Compression) == Bits(expected),
                $"{label}: compression {wheels[w].Compression:R} (0x{Bits(wheels[w].Compression):x8}), expected {expected:R} (0x{Bits(expected):x8})");
        }
    }

    /// <summary>
    /// data-model.md, WheelState (<c>Contact</c>: "1 when the wheel's ray hit, else 0") and the spec's Edge Cases (a
    /// vehicle on its roof or side stays valid): Given a vehicle in the row's pose, When one substep runs with
    /// <c>Forward</c> held, Then each wheel's contact is exactly the row's 1 or 0, which is whether the core's
    /// query meets its ray: all four 0.69 m above flat ground, none 0.71 m above it, the front two only on a 10°
    /// slope and on the wall's edge, the right two only across a 10° side slope, none when the chassis is on its
    /// roof (rays point up) or its side (rays are level), all four on the wall's top. A wheel out of contact has
    /// compression 0; and when no wheel is in contact the chassis velocities are unchanged, bit for bit, even
    /// with the throttle held.
    /// </summary>
    [Theory]
    [MemberData(nameof(ContactCases))]
    public void ContactIsOneOnlyWhenTheRayHit(string caseName, int hz)
    {
        var (pose, contacts) = ContactRows.Single(r => r.Pose.Name == caseName);
        var config = Compiled(hz);
        var world = World(pose.WorldName);
        var position = Rounded(pose.Position(SpawnCentre(config)));
        var linear = new Vec3(1f, -2f, 3f);
        var angular = new Vec3(0.1f, 0.2f, -0.3f);
        var vehicle = Vehicle(position, pose.Orientation, linear, angular, SpawnWheels(config));
        var model = new WheelModel(config, world.World);

        model.Substep(ref vehicle, Buttons.Forward);

        var label = $"{caseName} at {hz} Hz";
        var wheels = WheelsOf(vehicle);
        for (var w = 0; w < WheelCount; w++)
        {
            var (start, direction) = WheelRay(position, pose.Orientation, w);
            var query = QueryOracle(world.World, start, direction, config.WheelRayLength);
            Assert.True(
                query.Hit == (contacts[w] == 1),
                $"{label}, wheel {w}: the row expects contact {contacts[w]} but the core's query {(query.Hit ? "meets" : "misses")} the ray");
            Assert.True(wheels[w].Contact == contacts[w], $"{label}, wheel {w}: contact {wheels[w].Contact}, expected exactly {contacts[w]}");
            if (contacts[w] == 0)
            {
                Assert.True(wheels[w].Compression == 0f, $"{label}, wheel {w}: compression {wheels[w].Compression:R} m with no contact, expected 0");
            }
        }

        if (contacts.All(c => c == 0))
        {
            Assert.True(vehicle.LinearVelocity.Equals(linear), $"{label}: no wheel in contact, yet the linear velocity went from {linear} to {vehicle.LinearVelocity}");
            Assert.True(vehicle.AngularVelocity.Equals(angular), $"{label}: no wheel in contact, yet the angular velocity went from {angular} to {vehicle.AngularVelocity}");
        }
    }

    /// <summary>
    /// data-model.md, WheelState (<c>Spin</c>: "rad/s: forward contact speed / radius in contact, held while
    /// airborne; never read by a force"): Given a vehicle at spawn compression on flat ground with no button
    /// held, When one substep runs, Then every wheel in contact spins at its forward contact speed over the
    /// 0.35 m radius: 10 m/s forward gives 28.57 rad/s, 3 m/s backward −8.57 rad/s, 6 m/s along +X with the
    /// chassis facing +X 17.14 rad/s (the chassis's forward axis, not the world's), and sliding sideways 0
    /// (within 1e-4 relative, 1e-3 rad/s for 0); Given every wheel out of contact (3 m up, or the rear two beyond
    /// the wall's edge), Then each such wheel keeps its spin bit for bit while the front two on the wall's top
    /// spin at about 5 m/s / 0.35 m; and Given three vehicles that differ only in their wheels' spins (0,
    /// ±500 and ±250, and −1000 to 1000), When each runs one substep with <c>Forward</c> and <c>Right</c> held,
    /// Then their velocities, positions, steering angles, compressions, contacts and new spins are identical,
    /// bit for bit: no force reads the spin.
    /// </summary>
    [Theory]
    [MemberData(nameof(SpinCases))]
    public void SpinIsForwardContactSpeedOverRadiusAndHeldWhileAirborne(string caseName, int hz)
    {
        var config = Compiled(hz);
        var label = $"{caseName} at {hz} Hz";
        var spawn = SpawnCentre(config);
        switch (caseName)
        {
            case "rolling-forward":
                AssertRollingSpin(config, Rot.Identity, new Vec3(0f, 0f, 10f), 10.0, label);
                return;
            case "rolling-backward":
                AssertRollingSpin(config, Rot.Identity, new Vec3(0f, 0f, -3f), -3.0, label);
                return;
            case "facing-plus-x":
                AssertRollingSpin(config, Rot.AboutY(90.0), new Vec3(6f, 0f, 0f), 6.0, label);
                return;
            case "sliding-sideways":
                AssertRollingSpin(config, Rot.Identity, new Vec3(2f, 0f, 0f), 0.0, label);
                return;
            case "airborne-holds-every-spin":
                {
                    float[] held = [12.5f, -4f, 0.75f, 30f];
                    var vehicle = Vehicle(new D3(0.0, 3.0, 0.0), Rot.Identity, new Vec3(0f, 0f, 10f), default, SpinningWheels(held));
                    new WheelModel(config, FlatWorld.Value.World).Substep(ref vehicle, NoButtons);
                    var wheels = WheelsOf(vehicle);
                    for (var w = 0; w < WheelCount; w++)
                    {
                        Assert.True(wheels[w].Contact == 0, $"{label}, wheel {w}: contact {wheels[w].Contact} 3 m above the ground, expected 0");
                        Assert.True(Bits(wheels[w].Spin) == Bits(held[w]), $"{label}, wheel {w}: spin {wheels[w].Spin:R} rad/s while airborne, expected {held[w]:R} held");
                    }

                    return;
                }

            case "front-on-the-wall-rear-airborne-holds-the-rear":
                {
                    float[] held = [1f, 2f, 3f, 4f];
                    var vehicle = Vehicle(new D3(0.0, VehicleWorlds.WallHeight + spawn, 15.5), Rot.Identity, new Vec3(0f, 0f, 5f), default, SpinningWheels(held));
                    new WheelModel(config, WallTopWorld.Value.World).Substep(ref vehicle, NoButtons);
                    var wheels = WheelsOf(vehicle);
                    var rolling = 5.0 / WheelRadius;
                    for (var w = 0; w < 2; w++)
                    {
                        Assert.True(wheels[w].Contact == 1, $"{label}, wheel {w}: contact {wheels[w].Contact} on the wall's top, expected 1");
                        Assert.True(
                            System.Math.Abs(wheels[w].Spin - rolling) <= 0.05 * rolling,
                            $"{label}, wheel {w}: spin {wheels[w].Spin:R} rad/s in contact at 5 m/s, expected 5 / 0.35 = {rolling:R} within 5%");
                    }

                    for (var w = 2; w < WheelCount; w++)
                    {
                        Assert.True(wheels[w].Contact == 0, $"{label}, wheel {w}: contact {wheels[w].Contact} past the wall's edge, expected 0");
                        Assert.True(Bits(wheels[w].Spin) == Bits(held[w]), $"{label}, wheel {w}: spin {wheels[w].Spin:R} rad/s while airborne, expected {held[w]:R} held");
                    }

                    return;
                }

            case "never-read-by-a-force":
                AssertSpinIsNeverRead(config, spawn, label);
                return;
            default:
                throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown case.");
        }
    }

    /// <summary>
    /// data-model.md, WheelState (<c>SteeringAngle</c>: "0 on the rear wheels"): Given a vehicle at spawn compression
    /// on flat ground, When the row's buttons (<c>Left</c>, <c>Right</c>, <c>Forward</c> with <c>Left</c>,
    /// <c>Back</c> with <c>Right</c>) are held for 2 s of substeps, the chassis falling under gravity between
    /// them, Then after every substep both rear wheels' steering angle is 0, while the front wheels' is not 0
    /// from the first substep on.
    /// </summary>
    [Theory]
    [MemberData(nameof(SteeringButtonCases))]
    public void RearSteeringAnglesAreZero(string caseName, int hz)
    {
        var buttons = caseName switch
        {
            "left" => Buttons.Left,
            "right" => Buttons.Right,
            "forward-and-left" => Buttons.Forward | Buttons.Left,
            "back-and-right" => Buttons.Back | Buttons.Right,
            _ => throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown case."),
        };
        var config = Compiled(hz);
        var vehicle = Vehicle(new D3(0.0, SpawnCentre(config), 0.0), Rot.Identity, default, default, SpawnWheels(config));
        var model = new WheelModel(config, FlatWorld.Value.World);

        var substeps = 2 * hz;
        for (var k = 1; k <= substeps; k++)
        {
            model.Substep(ref vehicle, buttons);
            var wheels = WheelsOf(vehicle);
            var label = $"{caseName} at {hz} Hz, substep {k}";
            Assert.True(wheels[2].SteeringAngle == 0f, $"{label}: rear left steering angle {wheels[2].SteeringAngle:R} rad, expected 0");
            Assert.True(wheels[3].SteeringAngle == 0f, $"{label}: rear right steering angle {wheels[3].SteeringAngle:R} rad, expected 0");
            Assert.True(
                wheels[0].SteeringAngle != 0f && wheels[1].SteeringAngle != 0f,
                $"{label}: front steering angles {wheels[0].SteeringAngle:R} and {wheels[1].SteeringAngle:R} rad with a steering button held, expected both non-zero");
            FallUnderGravity(ref vehicle, config);
        }
    }

    /// <summary>
    /// data-model.md, WheelState (<c>SteeringAngle</c>: "radians, within ±<c>MaxSteerAngle</c>") and FR-008 (steering
    /// at the configured rate): Given a vehicle at spawn compression on flat ground with K = 1 or 2 substeps,
    /// When <c>Right</c> is held for 1 s of substeps, then <c>Left</c> for 1 s, then neither for 1 s, Then after
    /// every substep both front wheels' angle is within ±<c>MaxSteerAngle</c> (35°) and has moved by at most
    /// <c>SteerRatePerSubstep</c> (90°/s over one substep); and each phase ends with both exactly at its target:
    /// +<c>MaxSteerAngle</c>, −<c>MaxSteerAngle</c>, then 0.
    /// </summary>
    [Theory]
    [MemberData(nameof(RatesAndSubsteps))]
    public void SteeringStaysWithinTheMaximum(int hz, int substeps)
    {
        var config = Compiled(hz, substeps);
        var vehicle = Vehicle(new D3(0.0, SpawnCentre(config), 0.0), Rot.Identity, default, default, SpawnWheels(config));
        var model = new WheelModel(config, FlatWorld.Value.World);
        var max = config.MaxSteerAngle;
        var rate = config.SteerRatePerSubstep;
        var perPhase = hz * substeps;
        (string Name, Buttons Held, float Target)[] phases = [("right", Buttons.Right, max), ("left", Buttons.Left, -max), ("neither", NoButtons, 0f)];
        float[] previous = [0f, 0f];

        foreach (var phase in phases)
        {
            for (var k = 1; k <= perPhase; k++)
            {
                model.Substep(ref vehicle, phase.Held);
                var wheels = WheelsOf(vehicle);
                for (var w = 0; w < 2; w++)
                {
                    var angle = wheels[w].SteeringAngle;
                    var label = $"{hz} Hz, {substeps} substeps, {phase.Name} held, substep {k}, front wheel {w}";
                    Assert.True(System.MathF.Abs(angle) <= max, $"{label}: steering angle {angle:R} rad is outside ±MaxSteerAngle {max:R}");
                    Assert.True(
                        System.Math.Abs((double)angle - previous[w]) <= (rate * (1.0 + 1e-6)) + 1e-7,
                        $"{label}: the angle moved from {previous[w]:R} to {angle:R} rad, more than SteerRatePerSubstep {rate:R}");
                    previous[w] = angle;
                }

                FallUnderGravity(ref vehicle, config);
            }

            var end = WheelsOf(vehicle);
            for (var w = 0; w < 2; w++)
            {
                Assert.True(
                    end[w].SteeringAngle == phase.Target,
                    $"{hz} Hz, {substeps} substeps, front wheel {w}: after {phase.Name} for 1 s the angle is {end[w].SteeringAngle:R} rad, expected exactly {phase.Target:R}");
            }
        }
    }

    /// <summary>
    /// Spawn equilibrium (data-model.md, CompiledVehicleConfig: <c>SpawnCompression</c> = m·g / (4k), "the
    /// static-equilibrium compression the scenario builders spawn with"): Given a vehicle at rest, upright on flat
    /// ground, its wheels at <c>SpawnCompression</c> both in its state and by its rays (0.109 m with the
    /// placeholders), When one substep of length dt (1 / (rate · K), K = 1, 2 and 8) runs with no button held,
    /// Then the net vertical impulse on the chassis, m · Δv_y, is within 1% of m·g·dt, the impulse that holds the
    /// weight over the substep; no horizontal velocity or rotation is added (within 1e-6 m/s and 1e-5 rad/s); the
    /// four wheels are in contact at the spawn compression (within 1e-5 m); and the pose is unchanged.
    /// </summary>
    [Theory]
    [MemberData(nameof(SpawnRatesAndSubsteps))]
    public void AtSpawnCompressionTheSuspensionHoldsTheWeight(int hz, int substeps)
    {
        var config = Compiled(hz, substeps);
        var position = new D3(0.0, SpawnCentre(config), 0.0);
        var vehicle = Vehicle(position, Rot.Identity, default, default, SpawnWheels(config));
        var positionBefore = vehicle.Position;
        var model = new WheelModel(config, FlatWorld.Value.World);

        model.Substep(ref vehicle, NoButtons);

        var label = $"{hz} Hz, {substeps} substeps";
        var dt = (double)config.SubstepLength;
        var weightImpulse = MassKg * (double)config.Gravity * dt;
        var verticalImpulse = MassKg * (double)vehicle.LinearVelocity.Y;
        Assert.True(
            System.Math.Abs(verticalImpulse - weightImpulse) <= 0.01 * weightImpulse,
            $"{label}: the net vertical impulse over the substep is {verticalImpulse:R} N·s, expected m·g·dt = {weightImpulse:R} N·s within 1%");
        Assert.True(
            System.MathF.Abs(vehicle.LinearVelocity.X) <= 1e-6f && System.MathF.Abs(vehicle.LinearVelocity.Z) <= 1e-6f,
            $"{label}: the substep added a horizontal velocity {vehicle.LinearVelocity}");
        var omega = vehicle.AngularVelocity;
        Assert.True(
            System.MathF.Abs(omega.X) <= 1e-5f && System.MathF.Abs(omega.Y) <= 1e-5f && System.MathF.Abs(omega.Z) <= 1e-5f,
            $"{label}: the substep added an angular velocity {omega}");
        var wheels = WheelsOf(vehicle);
        for (var w = 0; w < WheelCount; w++)
        {
            Assert.True(wheels[w].Contact == 1, $"{label}, wheel {w}: contact {wheels[w].Contact} at spawn, expected 1");
            Assert.True(
                System.Math.Abs(wheels[w].Compression - config.SpawnCompression) <= CompressionTolerance,
                $"{label}, wheel {w}: compression {wheels[w].Compression:R} m, expected SpawnCompression {config.SpawnCompression:R}");
        }

        Assert.True(vehicle.Position.Equals(positionBefore), $"{label}: the wheel model moved the chassis from {positionBefore} to {vehicle.Position}");
    }

    /// <summary>
    /// research R2 ("The four wheels are solved with a fixed number of Gauss–Seidel passes
    /// (<c>vehicles.tireSolverIterations</c>), each pass updating the chassis velocity it reads"): Given
    /// <c>tireSolverIterations</c> N (1, 2, 4 and 16) and a vehicle at spawn compression on flat ground, When one
    /// substep runs, Then it reports exactly N tire passes; the passes solve the tire impulses rather than
    /// repeat them, so <c>Forward</c> held from rest adds exactly the drive impulse once, Δv_forward = driveForce · dt
    /// / m within 0.5% whatever N; and the passes are real: with the front wheels steered to 35° while the chassis
    /// creeps forward and yaws, so the four tires' lateral impulses are coupled through the chassis, the
    /// chassis velocities after N ≥ 2 passes differ from those after 1 pass.
    /// </summary>
    [Theory]
    [MemberData(nameof(PassCases))]
    public void TirePassesRunTireSolverIterationsTimes(int iterations, int hz)
    {
        var config = Compiled(hz, substeps: 1, tireSolverIterations: iterations);
        var label = $"{iterations} passes at {hz} Hz";
        var spawn = new D3(0.0, SpawnCentre(config), 0.0);

        var driving = Vehicle(spawn, Rot.Identity, default, default, SpawnWheels(config));
        var drive = new WheelModel(config, FlatWorld.Value.World).Substep(ref driving, Buttons.Forward);
        Assert.True(drive.TirePasses == iterations, $"{label}: the substep ran {drive.TirePasses} tire passes, expected tireSolverIterations {iterations}");
        var expectedDv = DriveForce * (double)config.SubstepLength / MassKg;
        Assert.True(
            System.Math.Abs(driving.LinearVelocity.Z - expectedDv) <= 0.005 * expectedDv,
            $"{label}: Forward from rest added {driving.LinearVelocity.Z:R} m/s forward, expected driveForce · dt / m = {expectedDv:R} m/s once, within 0.5%");

        var coupled = CoupledSlide(config, out var coupledResult);
        Assert.True(coupledResult.TirePasses == iterations, $"{label}: the coupled substep ran {coupledResult.TirePasses} tire passes, expected {iterations}");
        if (iterations >= 2)
        {
            var once = CoupledSlide(Compiled(hz, substeps: 1, tireSolverIterations: 1), out _);
            Assert.False(
                coupled.LinearVelocity.Equals(once.LinearVelocity) && coupled.AngularVelocity.Equals(once.AngularVelocity),
                $"{label}: the coupled tires end at linear {coupled.LinearVelocity} and angular {coupled.AngularVelocity}, the same bits as after 1 pass");
        }
    }

    /// <summary>The placeholders with K substeps and N tire passes, compiled at <paramref name="hz"/>.</summary>
    private static CompiledVehicleConfig Compiled(int hz, int substeps = 1, int tireSolverIterations = 4)
    {
        var vehicles = VehicleConfigRuleTableTests.Placeholders();
        vehicles.Substeps = substeps;
        vehicles.TireSolverIterations = tireSolverIterations;
        return CompiledVehicleConfig.Create(vehicles, hz);
    }

    /// <summary>The upright centre-of-mass height over flat ground at y = 0 with the wheels at <c>SpawnCompression</c> (0.851 m).</summary>
    private static float SpawnCentre(CompiledVehicleConfig config) =>
        VehicleWorlds.RestingCentreHeight(0f, AttachY, RestLength, WheelRadius, config.SpawnCompression);

    private static VehicleWorld World(string name) => name switch
    {
        "flat" => FlatWorld.Value,
        "slope-2" => Slope2World.Value,
        "slope-10" => Slope10World.Value,
        "side-slope-3" => SideSlope3World.Value,
        "side-slope-6" => SideSlope6World.Value,
        "side-slope-8" => SideSlope8World.Value,
        "side-slope-10" => SideSlope10World.Value,
        "wall-top" => WallTopWorld.Value,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown world."),
    };

    /// <summary>
    /// The plane a ray from <paramref name="start"/> meets in the row's world: the wall box's top (y = 3) over its
    /// footprint, otherwise the world's ground plane.
    /// </summary>
    private static VehiclePlane SupportPlane(string worldName, D3 start)
    {
        var world = World(worldName);
        if (worldName == "wall-top"
            && System.Math.Abs(start.X) <= VehicleWorlds.WallHalfWidth
            && start.Z >= VehicleWorlds.WallZ
            && start.Z <= VehicleWorlds.WallZ + WallTopThickness)
        {
            return new VehiclePlane(new Vec3(0f, 1f, 0f), VehicleWorlds.WallHeight);
        }

        return world.Ground;
    }

    /// <summary>The position as the vehicle state holds it, each coordinate rounded to float, for the test's rays.</summary>
    private static D3 Rounded(D3 position) => D3.From(position.ToVec3());

    /// <summary>The unit normal of <see cref="VehicleWorlds.Slope"/>(θ): (0, cos θ, −sin θ).</summary>
    private static D3 SlopeNormal(double degrees)
    {
        var theta = degrees * System.Math.PI / 180.0;
        return new D3(0.0, System.Math.Cos(theta), -System.Math.Sin(theta));
    }

    /// <summary>Wheel <paramref name="w"/>'s ray: from position + R·attach along R·(0, −1, 0).</summary>
    private static (D3 Start, D3 Direction) WheelRay(D3 position, Rot orientation, int w) =>
        (position + orientation.Rotate(Attach[w]), orientation.Rotate(new D3(0.0, -1.0, 0.0)));

    /// <summary>The data model's compression for a ray that met the ground <paramref name="distance"/> m from its attach point.</summary>
    private static double CompressionAt(double distance) =>
        RestLength - System.Math.Clamp(distance - WheelRadius, (double)RestLength - Travel, RestLength);

    /// <summary>The core's <c>SegmentQuery</c> over the ray's float end points, and the compression its hit distance gives.</summary>
    private static (bool Hit, double Compression) QueryOracle(CollisionWorld world, D3 start, D3 direction, float length)
    {
        var end = start + (direction * length);
        return world.SegmentQuery(start.ToVec3(), end.ToVec3(), out var hit)
            ? (true, CompressionAt(hit.T * (double)length))
            : (false, 0.0);
    }

    /// <summary>The ray met by <paramref name="plane"/> in closed form: t = (n·start − offset) / (−n·direction), a hit for 0 ≤ t ≤ length.</summary>
    private static (bool Hit, double Compression) PlaneOracle(VehiclePlane plane, D3 start, D3 direction, float length)
    {
        var normal = D3.From(plane.Normal);
        var facing = -D3.Dot(normal, direction);
        if (facing <= 1e-9)
        {
            return (false, 0.0);
        }

        var t = (D3.Dot(normal, start) - plane.Offset) / facing;
        return t >= 0.0 && t <= length ? (true, CompressionAt(t)) : (false, 0.0);
    }

    private static void AssertWheel(WheelState wheel, (bool Hit, double Compression) expected, string label)
    {
        Assert.True(
            wheel.Contact == (expected.Hit ? 1 : 0),
            $"{label}: contact {wheel.Contact}, expected {(expected.Hit ? 1 : 0)} (the ray {(expected.Hit ? "meets" : "misses")} the world)");
        Assert.True(
            System.Math.Abs(wheel.Compression - expected.Compression) <= CompressionTolerance,
            $"{label}: compression {wheel.Compression:R} m, expected {expected.Compression:R} m within {CompressionTolerance}");
    }

    /// <summary>
    /// One substep with no button held at spawn compression on flat ground, the chassis turned by
    /// <paramref name="orientation"/> and moving at <paramref name="velocity"/>: every wheel is in contact and
    /// spins at <paramref name="forwardSpeed"/> / radius.
    /// </summary>
    private static void AssertRollingSpin(CompiledVehicleConfig config, Rot orientation, Vec3 velocity, double forwardSpeed, string label)
    {
        var vehicle = Vehicle(new D3(0.0, SpawnCentre(config), 0.0), orientation, velocity, default, SpawnWheels(config));
        new WheelModel(config, FlatWorld.Value.World).Substep(ref vehicle, NoButtons);

        var expected = forwardSpeed / WheelRadius;
        var tolerance = expected == 0.0 ? 1e-3 : 1e-4 * System.Math.Abs(expected);
        var wheels = WheelsOf(vehicle);
        for (var w = 0; w < WheelCount; w++)
        {
            Assert.True(wheels[w].Contact == 1, $"{label}, wheel {w}: contact {wheels[w].Contact} at spawn, expected 1");
            Assert.True(
                System.Math.Abs(wheels[w].Spin - expected) <= tolerance,
                $"{label}, wheel {w}: spin {wheels[w].Spin:R} rad/s, expected forward contact speed {forwardSpeed:R} m/s / {WheelRadius} m = {expected:R}");
        }
    }

    /// <summary>Three vehicles that differ only in their wheels' input spins end one driven, steered substep identical.</summary>
    private static void AssertSpinIsNeverRead(CompiledVehicleConfig config, float spawn, string label)
    {
        float[][] spins = [[0f, 0f, 0f, 0f], [500f, -500f, 250f, -250f], [-1000f, 1000f, -1f, 1f]];
        var results = new VehicleState[spins.Length];
        for (var v = 0; v < spins.Length; v++)
        {
            var wheels = SpinningWheels(spins[v]);
            for (var w = 0; w < WheelCount; w++)
            {
                wheels[w] = wheels[w] with { Compression = config.SpawnCompression, Contact = 1 };
            }

            var vehicle = Vehicle(new D3(0.0, spawn, 0.0), Rot.Identity, new Vec3(0f, 0f, 4f), default, wheels);
            new WheelModel(config, FlatWorld.Value.World).Substep(ref vehicle, Buttons.Forward | Buttons.Right);
            results[v] = vehicle;
        }

        var first = WheelsOf(results[0]);
        for (var v = 1; v < results.Length; v++)
        {
            var other = WheelsOf(results[v]);
            Assert.True(
                results[v].LinearVelocity.Equals(results[0].LinearVelocity) && results[v].AngularVelocity.Equals(results[0].AngularVelocity),
                $"{label}: with input spins [{string.Join(", ", spins[v])}] the chassis ends at linear {results[v].LinearVelocity} and angular "
                    + $"{results[v].AngularVelocity}, with zero spins at {results[0].LinearVelocity} and {results[0].AngularVelocity}");
            Assert.True(results[v].Position.Equals(results[0].Position), $"{label}: the position depends on the input spins");
            for (var w = 0; w < WheelCount; w++)
            {
                Assert.True(
                    Bits(other[w].SteeringAngle) == Bits(first[w].SteeringAngle)
                        && Bits(other[w].Compression) == Bits(first[w].Compression)
                        && other[w].Contact == first[w].Contact
                        && Bits(other[w].Spin) == Bits(first[w].Spin),
                    $"{label}, wheel {w}: with input spins [{string.Join(", ", spins[v])}] the wheel ends {Describe(other[w])}, with zero spins {Describe(first[w])}");
            }
        }
    }

    /// <summary>
    /// One substep with <c>Right</c> held of a vehicle at spawn compression on flat ground, its front wheels already
    /// at the 35° maximum, creeping forward at 0.05 m/s and yawing at 0.02 rad/s: every tire's lateral contact
    /// speed is a few centimetres per second, well inside the friction circle, and the front and rear lateral
    /// impulses act on the same chassis velocity, so each later pass changes what the earlier ones solved.
    /// </summary>
    private static VehicleState CoupledSlide(CompiledVehicleConfig config, out WheelModelResult result)
    {
        var wheels = SpawnWheels(config);
        wheels[0] = wheels[0] with { SteeringAngle = config.MaxSteerAngle };
        wheels[1] = wheels[1] with { SteeringAngle = config.MaxSteerAngle };
        var vehicle = Vehicle(new D3(0.0, SpawnCentre(config), 0.0), Rot.Identity, new Vec3(0f, 0f, 0.05f), new Vec3(0f, 0.02f, 0f), wheels);
        result = new WheelModel(config, FlatWorld.Value.World).Substep(ref vehicle, Buttons.Right);
        return vehicle;
    }

    /// <summary>One substep of the engine's part as <see cref="FakeVehicleEngine"/> does it: gravity, then the position (semi-implicit Euler).</summary>
    private static void FallUnderGravity(ref VehicleState vehicle, CompiledVehicleConfig config)
    {
        var dt = config.SubstepLength;
        var velocity = vehicle.LinearVelocity;
        velocity = new Vec3(velocity.X, velocity.Y - (config.Gravity * dt), velocity.Z);
        vehicle.LinearVelocity = velocity;
        vehicle.Position = vehicle.Position + (velocity * dt);
    }

    /// <summary>Four wheels at <c>SpawnCompression</c>, in contact, with no spin or steering.</summary>
    private static WheelState[] SpawnWheels(CompiledVehicleConfig config) =>
        [.. Enumerable.Range(0, WheelCount).Select(_ => new WheelState { SteeringAngle = 0f, Spin = 0f, Compression = config.SpawnCompression, Contact = 1 })];

    /// <summary>Four wheels with the given spins, no compression or steering, out of contact.</summary>
    private static WheelState[] SpinningWheels(float[] spins) =>
        [.. spins.Select(s => new WheelState { SteeringAngle = 0f, Spin = s, Compression = 0f, Contact = 0 })];

    /// <summary>Vehicle 1 in the given pose and velocities with the given wheels, before any command (<c>LastSequence</c> 0).</summary>
    private static VehicleState Vehicle(D3 position, Rot orientation, Vec3 linearVelocity, Vec3 angularVelocity, WheelState[] wheels)
    {
        var vehicle = new VehicleState
        {
            Id = 1,
            Position = position.ToVec3(),
            Orientation = orientation.ToQuat(),
            LinearVelocity = linearVelocity,
            AngularVelocity = angularVelocity,
            LastSequence = 0,
        };
        var states = vehicle.Wheels;
        for (var w = 0; w < WheelCount; w++)
        {
            states[w] = wheels[w];
        }

        vehicle.Wheels = states;
        return vehicle;
    }

    /// <summary>The vehicle's four wheel states, front left, front right, rear left, rear right.</summary>
    private static WheelState[] WheelsOf(VehicleState vehicle)
    {
        var states = vehicle.Wheels;
        var wheels = new WheelState[WheelCount];
        for (var w = 0; w < WheelCount; w++)
        {
            wheels[w] = states[w];
        }

        return wheels;
    }

    private static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    private static string Describe(WheelState wheel) =>
        $"{{steering {wheel.SteeringAngle:R}, spin {wheel.Spin:R}, compression {wheel.Compression:R}, contact {wheel.Contact}}}";

    /// <summary>A pose row: the world, the position given the spawn centre height, and the orientation.</summary>
    private sealed record PoseRow(string Name, string WorldName, Func<float, D3> Position, Rot Orientation);

    /// <summary>A vector in double, for this test's own ray geometry.</summary>
    private readonly record struct D3(double X, double Y, double Z)
    {
        public static D3 operator +(D3 a, D3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

        public static D3 operator *(D3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);

        public static double Dot(D3 a, D3 b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);

        public static D3 Cross(D3 a, D3 b) => new((a.Y * b.Z) - (a.Z * b.Y), (a.Z * b.X) - (a.X * b.Z), (a.X * b.Y) - (a.Y * b.X));

        public static D3 From(Vec3 v) => new(v.X, v.Y, v.Z);

        public Vec3 ToVec3() => new((float)X, (float)Y, (float)Z);

        public override string ToString() => FormattableString.Invariant($"({X:R}, {Y:R}, {Z:R})");
    }

    /// <summary>A unit quaternion (x, y, z, w) in double rotating v to q v q⁻¹, the convention of every candidate engine.</summary>
    private readonly record struct Rot(double X, double Y, double Z, double W)
    {
        public static Rot Identity => new(0.0, 0.0, 0.0, 1.0);

        public static Rot AboutX(double degrees) => About(new D3(1.0, 0.0, 0.0), degrees);

        public static Rot AboutY(double degrees) => About(new D3(0.0, 1.0, 0.0), degrees);

        public static Rot AboutZ(double degrees) => About(new D3(0.0, 0.0, 1.0), degrees);

        /// <summary>This rotation applied after <paramref name="inner"/>: this ⊗ inner.</summary>
        public Rot Then(Rot inner) => new(
            (W * inner.X) + (X * inner.W) + (Y * inner.Z) - (Z * inner.Y),
            (W * inner.Y) - (X * inner.Z) + (Y * inner.W) + (Z * inner.X),
            (W * inner.Z) + (X * inner.Y) - (Y * inner.X) + (Z * inner.W),
            (W * inner.W) - (X * inner.X) - (Y * inner.Y) - (Z * inner.Z));

        /// <summary>q v q⁻¹, as v + 2w(u × v) + 2u × (u × v) with u the vector part.</summary>
        public D3 Rotate(D3 v)
        {
            var u = new D3(X, Y, Z);
            var t = D3.Cross(u, v) * 2.0;
            return v + (t * W) + D3.Cross(u, t);
        }

        public Quat ToQuat() => new((float)X, (float)Y, (float)Z, (float)W);

        private static Rot About(D3 axis, double degrees)
        {
            var half = degrees * System.Math.PI / 360.0;
            var s = System.Math.Sin(half);
            return new Rot(axis.X * s, axis.Y * s, axis.Z * s, System.Math.Cos(half));
        }
    }
}
