using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Geometry;

namespace MmoEngine.SimCore.Tests.Support;

/// <summary>
/// Small in-process collision worlds for the core's vehicle tests (specs/016-vehicle-physics-selection,
/// tasks.md T011): flat ground, a slope and a wall. Each is built as <see cref="CollisionData"/> and passed
/// through <see cref="TestWorlds.Load"/> (<c>CollisionFile.Decode(CollisionFile.Encode(data))</c>), 015's
/// only way a world is built (FR-004); none reads the committed
/// <c>simcore/vehicles/content/vehicle-world.mmcd</c>. Every world shares one layout: a heightfield of
/// 129 × 129 samples 1 m apart from origin (−64, −64), so the playable area is [−64, 64] in X and in Z,
/// with 4 m grid cells; a vehicle starts at x = 0, z = 0, and every feature lies ahead of it along +Z
/// (a vehicle's forward axis, with the identity orientation). Geometry is computed in double and stored
/// as float. Every call returns a new world.
/// </summary>
public static class VehicleWorlds
{
    /// <summary>The playable area's lower bound in X and in Z.</summary>
    public const float MinCoordinate = -64f;

    /// <summary>The playable area's upper bound in X and in Z.</summary>
    public const float MaxCoordinate = 64f;

    /// <summary>The Z of <see cref="Wall"/>'s near face, the one facing the start: 16 m ahead.</summary>
    public const float WallZ = 16f;

    /// <summary>The height of <see cref="Wall"/>'s top face; its bottom is on the ground, y = 0.</summary>
    public const float WallHeight = 3f;

    /// <summary>Half the width, along X, of <see cref="Wall"/>: it spans x from −10 to 10 m.</summary>
    public const float WallHalfWidth = 10f;

    /// <summary>The ID of <see cref="Wall"/>'s one mesh.</summary>
    public const uint WallMeshId = 1;

    private const int Samples = 129;
    private const float CellSize = 1f;
    private const float GridCellSize = 4f;

    /// <summary>
    /// The 128 m square, every height 0, with no meshes. <see cref="VehicleWorld.Ground"/> is
    /// (0, 1, 0)·p = 0.
    /// </summary>
    public static VehicleWorld Flat() => Create(new float[Samples * Samples], [], new VehiclePlane(new Vec3(0f, 1f, 0f), 0f), []);

    /// <summary>
    /// A heightfield that rises at <paramref name="degrees"/> (θ) along +Z over the whole square, through
    /// the start: sample row j, at z = −64 + j, has height (float)(z·tan θ). <see cref="VehicleWorld.Ground"/>
    /// is n·p = 0 with n = (0, cos θ, −sin θ), facing up the slope's normal.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The angle is not in (0, 60] degrees.</exception>
    public static VehicleWorld Slope(float degrees)
    {
        var theta = Radians(degrees);
        return Create(
            Heights((_, z) => z * System.Math.Tan(theta)),
            [],
            new VehiclePlane(Direction(0.0, System.Math.Cos(theta), -System.Math.Sin(theta)), 0f),
            []);
    }

    /// <summary>
    /// A heightfield that rises at <paramref name="degrees"/> (θ) along +X over the whole square, through
    /// the start, so a vehicle with the identity orientation stands across it: sample column i, at
    /// x = −64 + i, has height (float)(x·tan θ). <see cref="VehicleWorld.Ground"/> is n·p = 0 with
    /// n = (−sin θ, cos θ, 0).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The angle is not in (0, 60] degrees.</exception>
    public static VehicleWorld SideSlope(float degrees)
    {
        var theta = Radians(degrees);
        return Create(
            Heights((x, _) => x * System.Math.Tan(theta)),
            [],
            new VehiclePlane(Direction(-System.Math.Sin(theta), System.Math.Cos(theta), 0.0), 0f),
            []);
    }

    /// <summary>
    /// <see cref="Flat"/> ground with a wall across the heading: a closed box (mesh
    /// <see cref="WallMeshId"/>, 12 triangles, its bottom face included) spanning x in
    /// ±<see cref="WallHalfWidth"/>, y in [0, <see cref="WallHeight"/>] and z from <see cref="WallZ"/> to
    /// <see cref="WallZ"/> + <paramref name="thickness"/>. <see cref="VehicleWorld.Faces"/> holds the near
    /// face (normal (0, 0, −1), facing the start) and then the far face (normal (0, 0, 1)); the box is on
    /// both faces' negative side.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The thickness is not in [0.05, 4] m.</exception>
    public static VehicleWorld Wall(float thickness = 0.5f)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(thickness, 0.05f);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(thickness, 4f);
        var far = WallZ + thickness;
        var vertices = new List<float>();
        var indices = new List<uint>();
        Box(vertices, indices, -WallHalfWidth, 0f, WallZ, WallHalfWidth, WallHeight, far);
        return Create(
            new float[Samples * Samples],
            [new MeshData(WallMeshId, [.. vertices], [.. indices])],
            new VehiclePlane(new Vec3(0f, 1f, 0f), 0f),
            [new VehiclePlane(new Vec3(0f, 0f, -1f), -WallZ), new VehiclePlane(new Vec3(0f, 0f, 1f), far)]);
    }

    /// <summary>
    /// The height of an upright vehicle's centre of mass when each wheel's ray, cast down from its attach
    /// point (<paramref name="attachY"/> relative to the centre of mass, in the chassis frame), meets ground
    /// at <paramref name="groundHeight"/> with <paramref name="compression"/>: by the data model's wheel
    /// rule the hit distance is <c>restLength + wheelRadius − compression</c>, so the centre is at
    /// <c>groundHeight − attachY + restLength + wheelRadius − compression</c>, computed in double. With the
    /// placeholders (attach y −0.26, rest 0.35, radius 0.35) and the spawn compression 0.109 m it is
    /// 0.851 m above the ground.
    /// </summary>
    public static float RestingCentreHeight(float groundHeight, float attachY, float restLength, float wheelRadius, float compression) =>
        (float)((double)groundHeight - attachY + restLength + wheelRadius - compression);

    private static VehicleWorld Create(float[] heights, MeshData[] meshes, VehiclePlane ground, VehiclePlane[] faces)
    {
        var data = new CollisionData(MinCoordinate, MinCoordinate, CellSize, GridCellSize, Samples, Samples, heights, meshes);
        return new VehicleWorld(TestWorlds.Load(data), ground, faces);
    }

    /// <summary>Every sample's height from its (x, z), row-major (j along Z outer, i along X inner), stored as float.</summary>
    private static float[] Heights(Func<double, double, double> height)
    {
        var heights = new float[Samples * Samples];
        for (var j = 0; j < Samples; j++)
        {
            for (var i = 0; i < Samples; i++)
            {
                heights[(j * Samples) + i] = (float)(height(MinCoordinate + (i * (double)CellSize), MinCoordinate + (j * (double)CellSize)) + 0.0);
            }
        }

        return heights;
    }

    /// <summary>An axis-aligned box's six faces, each as two triangles.</summary>
    private static void Box(List<float> vertices, List<uint> indices, float minX, float minY, float minZ, float maxX, float maxY, float maxZ)
    {
        Quad(vertices, indices, new Vec3(minX, maxY, minZ), new Vec3(maxX, maxY, minZ), new Vec3(maxX, maxY, maxZ), new Vec3(minX, maxY, maxZ));
        Quad(vertices, indices, new Vec3(minX, minY, minZ), new Vec3(maxX, minY, minZ), new Vec3(maxX, minY, maxZ), new Vec3(minX, minY, maxZ));
        Quad(vertices, indices, new Vec3(minX, minY, minZ), new Vec3(maxX, minY, minZ), new Vec3(maxX, maxY, minZ), new Vec3(minX, maxY, minZ));
        Quad(vertices, indices, new Vec3(minX, minY, maxZ), new Vec3(maxX, minY, maxZ), new Vec3(maxX, maxY, maxZ), new Vec3(minX, maxY, maxZ));
        Quad(vertices, indices, new Vec3(minX, minY, minZ), new Vec3(minX, minY, maxZ), new Vec3(minX, maxY, maxZ), new Vec3(minX, maxY, minZ));
        Quad(vertices, indices, new Vec3(maxX, minY, minZ), new Vec3(maxX, minY, maxZ), new Vec3(maxX, maxY, maxZ), new Vec3(maxX, maxY, minZ));
    }

    /// <summary>The quad a, b, c, d as the triangles (a, b, c) and (a, c, d).</summary>
    private static void Quad(List<float> vertices, List<uint> indices, Vec3 a, Vec3 b, Vec3 c, Vec3 d)
    {
        var first = (uint)(vertices.Count / 3);
        Vertex(vertices, a);
        Vertex(vertices, b);
        Vertex(vertices, c);
        Vertex(vertices, d);
        indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
    }

    private static void Vertex(List<float> vertices, Vec3 vertex)
    {
        vertices.Add(vertex.X);
        vertices.Add(vertex.Y);
        vertices.Add(vertex.Z);
    }

    private static double Radians(float degrees)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(degrees);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(degrees, 60f);
        return degrees * System.Math.PI / 180.0;
    }

    /// <summary>The unit vector along (x, y, z), with any −0 component written as +0.</summary>
    private static Vec3 Direction(double x, double y, double z)
    {
        var length = System.Math.Sqrt((x * x) + (y * y) + (z * z));
        return new Vec3((float)((x / length) + 0.0), (float)((y / length) + 0.0), (float)((z / length) + 0.0));
    }
}

/// <summary>
/// A plane n·p = <see cref="Offset"/> with unit normal n. A ground plane faces up, so a vehicle above it
/// is on its positive side; a wall face faces away from the wall.
/// </summary>
public readonly record struct VehiclePlane(Vec3 Normal, float Offset)
{
    /// <summary>n·p − offset in double: positive on the side the normal points to.</summary>
    public double SignedDistance(Vec3 point) =>
        ((double)Normal.X * point.X) + ((double)Normal.Y * point.Y) + ((double)Normal.Z * point.Z) - Offset;
}

/// <summary>
/// A <see cref="VehicleWorlds"/> world: the decoded <see cref="CollisionWorld"/>, its ground plane, and the
/// faces a builder names (empty when it has none). The start is (0, ground, 0) for every world.
/// </summary>
public sealed record VehicleWorld(CollisionWorld World, VehiclePlane Ground, IReadOnlyList<VehiclePlane> Faces)
{
    /// <summary>The ground height under (x, z), from the world's heightfield.</summary>
    public float GroundHeight(float x, float z) => World.HeightAt(x, z);
}
