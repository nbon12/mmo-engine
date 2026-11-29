using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Hashing;
using MmoEngine.SimCore.Math;

namespace MmoEngine.SimCore.Vehicles.Server;

/// <summary>
/// The vehicle test world (FR-007; specs/016-vehicle-physics-selection/data-model.md, Vehicle test world;
/// research R21), written to <c>simcore/vehicles/content/vehicle-world.mmcd</c> by <c>simcore vehicles content
/// generate</c> and kept apart from 015's <c>simcore/content/test-world.mmcd</c>. <see cref="Generate"/> returns
/// the same <see cref="CollisionData"/> on every call, every run and every machine: the layout is fixed, the
/// only randomness is the rolling terrain's wave parameters drawn from <see cref="Seed"/> through the core's
/// counter-based <see cref="SplitMix64"/>, and every height and vertex is computed with integer arithmetic,
/// correctly rounded <c>double</c> operations (<see cref="System.Math.Sqrt(double)"/> among them), the core's
/// bit-exact <see cref="SimMath.Sin(float)"/> and one conversion to <c>float</c>, never a platform's
/// transcendental.
/// </summary>
/// <remarks>
/// <para>
/// The heightfield spans x ∈ [0, 512] and z ∈ [0, 384] m with 2 m cells (257 × 193 samples) and an 8 m grid.
/// It is flat at y = 0 everywhere but the rolling terrain, x ∈ [120, 380], z ∈ [60, 180]: three sines, one
/// along X, one along Z and one along the diagonal, each with a wavelength of 20 to 60 m and a phase drawn
/// from the seed, faded to 0 over the 20 m band inside each edge by a smoothstep, and scaled so the largest
/// |height| in the zone is <see cref="RollingAmplitude"/>. Every sample on or outside the zone's edge is
/// exactly 0.
/// </para>
/// <para>
/// The meshes, in ascending ID: 1 the thin wall across the flat lane (x ∈ [430, 430.1], z ∈ [18, 38], 3 m
/// tall: 0.1 m thick and 20 m wide, its near face at x = 430); 2 the ramp in the ramp zone (x ∈ [420, 430],
/// z ∈ [87, 93], its top rising 1.6 m along +X to a vertical lip at x = 430, flat ground beyond); 3 to 6 the
/// enclosure, 3 m tall and 0.5 m thick, inside the heightfield along its border: 3 at x ∈ [0, 0.5] and 4 at
/// x ∈ [511.5, 512] (each the full z range), 5 at z ∈ [0, 0.5] and 6 at z ∈ [383.5, 384] (each x ∈ [0.5, 511.5],
/// between the other two). Each mesh is a box without its bottom face (the ramp a wedge), and the enclosure's
/// long faces are split into panels at every multiple of <see cref="PanelLength"/> m, so no triangle is
/// longer than a panel. No mesh triangle is degenerate. Every flat zone holds no mesh but the one named: the
/// lane the thin wall, the ramp zone the ramp.
/// </para>
/// </remarks>
public static class VehicleWorldGenerator
{
    /// <summary>The world's seed: ASCII <c>VEHIC16</c> and a zero byte.</summary>
    public const ulong Seed = 0x5645484943313600UL;

    /// <summary>The heightfield's extent along X, m.</summary>
    public const float SizeX = 512f;

    /// <summary>The heightfield's extent along Z, m.</summary>
    public const float SizeZ = 384f;

    /// <summary>The heightfield's sample spacing, m.</summary>
    public const float CellSize = 2f;

    /// <summary>The uniform grid's cell size, m.</summary>
    public const float GridCellSize = 8f;

    /// <summary>The rolling terrain's largest |height|, m (data-model.md: 0.5 to 1.5 m).</summary>
    public const double RollingAmplitude = 1.0;

    /// <summary>The length of the enclosure's wall panels, m.</summary>
    public const float PanelLength = 16f;

    /// <summary>The mesh ID of the thin wall.</summary>
    public const uint ThinWallMeshId = 1;

    /// <summary>The mesh ID of the ramp.</summary>
    public const uint RampMeshId = 2;

    private const int Columns = 257;
    private const int Rows = 193;

    private const float ThinWallNearX = 430f;
    private const float ThinWallThickness = 0.1f;
    private const float ThinWallMinZ = 18f;
    private const float ThinWallMaxZ = 38f;
    private const float WallHeight = 3f;

    private const float RampFootX = 420f;
    private const float RampLipX = 430f;
    private const float RampMinZ = 87f;
    private const float RampMaxZ = 93f;
    private const float RampRise = 1.6f;

    private const float EnclosureThickness = 0.5f;

    // The rolling terrain's extent and fade band, m.
    private const double RollingMinX = 120.0;
    private const double RollingMaxX = 380.0;
    private const double RollingMinZ = 60.0;
    private const double RollingMaxZ = 180.0;
    private const double FadeBand = 20.0;

    // The waves' wavelengths are drawn from [20, 60] m in whole metres.
    private const int MinWavelength = 20;
    private const int WavelengthChoices = 41;

    /// <summary>The waves' relative amplitudes, along X, along Z and along the diagonal, before the zone is scaled.</summary>
    private static readonly double[] WaveWeights = [0.5, 0.35, 0.25];

    private const double TwoPi = 2.0 * System.Math.PI;

    /// <summary>The vehicle world's collision data, the same on every call; each call returns new arrays.</summary>
    public static CollisionData Generate()
    {
        var waves = Waves();
        var raw = new double[Columns * Rows];
        var largest = 0.0;
        for (var j = 0; j < Rows; j++)
        {
            for (var i = 0; i < Columns; i++)
            {
                var value = Rolling(i * (double)CellSize, j * (double)CellSize, waves);
                raw[(j * Columns) + i] = value;
                largest = System.Math.Max(largest, System.Math.Abs(value));
            }
        }

        var scale = RollingAmplitude / largest;
        var heights = new float[Columns * Rows];
        for (var n = 0; n < heights.Length; n++)
        {
            heights[n] = raw[n] == 0.0 ? 0f : (float)(raw[n] * scale);
        }

        MeshData[] meshes =
        [
            ThinWall(),
            Ramp(),
            Enclosure(3, minX: 0f, maxX: EnclosureThickness, minZ: 0f, maxZ: SizeZ, alongX: false),
            Enclosure(4, minX: SizeX - EnclosureThickness, maxX: SizeX, minZ: 0f, maxZ: SizeZ, alongX: false),
            Enclosure(5, minX: EnclosureThickness, maxX: SizeX - EnclosureThickness, minZ: 0f, maxZ: EnclosureThickness, alongX: true),
            Enclosure(6, minX: EnclosureThickness, maxX: SizeX - EnclosureThickness, minZ: SizeZ - EnclosureThickness, maxZ: SizeZ, alongX: true),
        ];
        return new CollisionData(0f, 0f, CellSize, GridCellSize, Columns, Rows, heights, meshes);
    }

    /// <summary>One sine of the rolling terrain: its direction's unit components, its wave number and its phase.</summary>
    private readonly record struct Wave(double DirectionX, double DirectionZ, double WaveNumber, double Phase, double Weight);

    /// <summary>The three waves, their wavelengths and phases drawn from <see cref="Seed"/> (counters 0 to 5).</summary>
    private static Wave[] Waves()
    {
        var diagonal = 1.0 / System.Math.Sqrt(2.0);
        (double X, double Z)[] directions = [(1.0, 0.0), (0.0, 1.0), (diagonal, diagonal)];
        var waves = new Wave[directions.Length];
        for (var k = 0; k < waves.Length; k++)
        {
            var wavelength = MinWavelength + (int)(SplitMix64.At(Seed, (ulong)(2 * k)) % WavelengthChoices);
            var phase = TwoPi * ((SplitMix64.At(Seed, (ulong)((2 * k) + 1)) >> 11) / 9007199254740992.0);
            waves[k] = new Wave(directions[k].X, directions[k].Z, TwoPi / wavelength, phase, WaveWeights[k]);
        }

        return waves;
    }

    /// <summary>The rolling terrain's unscaled height at (x, z): 0 on and outside the zone's edge.</summary>
    private static double Rolling(double x, double z, Wave[] waves)
    {
        if (x <= RollingMinX || x >= RollingMaxX || z <= RollingMinZ || z >= RollingMaxZ)
        {
            return 0.0;
        }

        var fade = Fade(System.Math.Min(x - RollingMinX, RollingMaxX - x)) * Fade(System.Math.Min(z - RollingMinZ, RollingMaxZ - z));
        var sum = 0.0;
        foreach (var wave in waves)
        {
            var argument = (wave.WaveNumber * ((wave.DirectionX * x) + (wave.DirectionZ * z))) + wave.Phase;
            sum += wave.Weight * SimMath.Sin((float)argument);
        }

        return fade * sum;
    }

    /// <summary>The smoothstep fade at <paramref name="distance"/> m inside an edge: 0 at the edge, 1 from <see cref="FadeBand"/> on.</summary>
    private static double Fade(double distance)
    {
        if (distance >= FadeBand)
        {
            return 1.0;
        }

        var u = distance / FadeBand;
        return u * u * (3.0 - (2.0 * u));
    }

    /// <summary>Mesh 1, the thin wall: a box without its bottom, x ∈ [430, 430.1], y ∈ [0, 3], z ∈ [18, 38].</summary>
    private static MeshData ThinWall()
    {
        var mesh = new MeshBuilder();
        mesh.Box(ThinWallNearX, 0f, ThinWallMinZ, ThinWallNearX + ThinWallThickness, WallHeight, ThinWallMaxZ, endsX: true, endsZ: true);
        return mesh.Build(ThinWallMeshId);
    }

    /// <summary>
    /// Mesh 2, the ramp: a wedge whose top rises from the ground at x = 420 to 1.6 m at x = 430, with a
    /// vertical lip face at x = 430 and a triangular face on each side, z ∈ [87, 93].
    /// </summary>
    private static MeshData Ramp()
    {
        var mesh = new MeshBuilder();
        mesh.Quad(
            new Vec3(RampFootX, 0f, RampMinZ),
            new Vec3(RampFootX, 0f, RampMaxZ),
            new Vec3(RampLipX, RampRise, RampMaxZ),
            new Vec3(RampLipX, RampRise, RampMinZ));
        mesh.Quad(
            new Vec3(RampLipX, 0f, RampMinZ),
            new Vec3(RampLipX, RampRise, RampMinZ),
            new Vec3(RampLipX, RampRise, RampMaxZ),
            new Vec3(RampLipX, 0f, RampMaxZ));
        mesh.Triangle(new Vec3(RampFootX, 0f, RampMinZ), new Vec3(RampLipX, RampRise, RampMinZ), new Vec3(RampLipX, 0f, RampMinZ));
        mesh.Triangle(new Vec3(RampFootX, 0f, RampMaxZ), new Vec3(RampLipX, 0f, RampMaxZ), new Vec3(RampLipX, RampRise, RampMaxZ));
        return mesh.Build(RampMeshId);
    }

    /// <summary>
    /// One side of the enclosure: a 3 m box without its bottom over the given X–Z extent, its faces along
    /// the side split into panels at every multiple of <see cref="PanelLength"/>. <paramref name="alongX"/> is
    /// true for the sides z = 0 and z = 384, which run along X between the other two and so have no end faces.
    /// </summary>
    private static MeshData Enclosure(uint id, float minX, float maxX, float minZ, float maxZ, bool alongX)
    {
        var mesh = new MeshBuilder();
        var start = alongX ? minX : minZ;
        var end = alongX ? maxX : maxZ;
        var from = start;
        while (from < end)
        {
            var to = System.MathF.Min(end, (System.MathF.Floor(from / PanelLength) + 1f) * PanelLength);
            if (alongX)
            {
                mesh.Box(from, 0f, minZ, to, WallHeight, maxZ, endsX: false, endsZ: true);
            }
            else
            {
                mesh.Box(minX, 0f, from, maxX, WallHeight, to, endsX: true, endsZ: false);
            }

            from = to;
        }

        if (!alongX)
        {
            mesh.Quad(new Vec3(minX, 0f, minZ), new Vec3(minX, WallHeight, minZ), new Vec3(maxX, WallHeight, minZ), new Vec3(maxX, 0f, minZ));
            mesh.Quad(new Vec3(minX, 0f, maxZ), new Vec3(maxX, 0f, maxZ), new Vec3(maxX, WallHeight, maxZ), new Vec3(minX, WallHeight, maxZ));
        }

        return mesh.Build(id);
    }

    /// <summary>Collects one mesh's vertices and index triples.</summary>
    private sealed class MeshBuilder
    {
        private readonly List<float> _vertices = [];
        private readonly List<uint> _indices = [];

        /// <summary>The triangle a, b, c.</summary>
        public void Triangle(Vec3 a, Vec3 b, Vec3 c)
        {
            var first = (uint)(_vertices.Count / 3);
            Vertex(a);
            Vertex(b);
            Vertex(c);
            _indices.AddRange([first, first + 1, first + 2]);
        }

        /// <summary>The quad a, b, c, d (in order around its edge) as the triangles (a, b, c) and (a, c, d).</summary>
        public void Quad(Vec3 a, Vec3 b, Vec3 c, Vec3 d)
        {
            var first = (uint)(_vertices.Count / 3);
            Vertex(a);
            Vertex(b);
            Vertex(c);
            Vertex(d);
            _indices.AddRange([first, first + 1, first + 2, first, first + 2, first + 3]);
        }

        /// <summary>
        /// The axis-aligned box's top and its faces normal to X (when <paramref name="endsX"/> is false, those at
        /// <paramref name="minX"/> and <paramref name="maxX"/> are left out) and to Z (likewise with
        /// <paramref name="endsZ"/>); never its bottom.
        /// </summary>
        /// <remarks>
        /// A box with <paramref name="endsX"/> false is a panel of a wall running along X, whose faces at x = min
        /// and x = max adjoin the next panel; and likewise along Z.
        /// </remarks>
        public void Box(float minX, float minY, float minZ, float maxX, float maxY, float maxZ, bool endsX, bool endsZ)
        {
            Quad(new Vec3(minX, maxY, minZ), new Vec3(minX, maxY, maxZ), new Vec3(maxX, maxY, maxZ), new Vec3(maxX, maxY, minZ));
            if (endsX)
            {
                Quad(new Vec3(minX, minY, minZ), new Vec3(minX, minY, maxZ), new Vec3(minX, maxY, maxZ), new Vec3(minX, maxY, minZ));
                Quad(new Vec3(maxX, minY, minZ), new Vec3(maxX, maxY, minZ), new Vec3(maxX, maxY, maxZ), new Vec3(maxX, minY, maxZ));
            }

            if (endsZ)
            {
                Quad(new Vec3(minX, minY, minZ), new Vec3(minX, maxY, minZ), new Vec3(maxX, maxY, minZ), new Vec3(maxX, minY, minZ));
                Quad(new Vec3(minX, minY, maxZ), new Vec3(maxX, minY, maxZ), new Vec3(maxX, maxY, maxZ), new Vec3(minX, maxY, maxZ));
            }
        }

        public MeshData Build(uint id) => new(id, [.. _vertices], [.. _indices]);

        private void Vertex(Vec3 v) => _vertices.AddRange([v.X, v.Y, v.Z]);
    }
}
