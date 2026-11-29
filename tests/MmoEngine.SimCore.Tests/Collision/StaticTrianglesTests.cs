using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles;

namespace MmoEngine.SimCore.Tests.Collision;

/// <summary>
/// The static triangles the core hands every engine adapter (FR-006,
/// specs/016-vehicle-physics-selection/contracts/engine-adapter.md#interface, "Triangles"; tasks.md T021):
/// <c>CollisionWorld.StaticTriangleCount</c> and <c>CollisionWorld.CopyStaticTriangles(Span&lt;StaticTriangle&gt;)</c>
/// give every kept triangle in triangle-ID order, the heightfield's first (IDs 0 to H − 1) and then the kept
/// mesh triangles, so every candidate's static collision is exactly the triangles the core's collision world
/// uses: the same heightfield split and vertices, mesh triangles as stored, and degenerate triangles dropped.
/// </summary>
/// <remarks>
/// <para>
/// The expected triangles are this test's own reading of the primary data
/// (<see cref="CollisionWorld.Data"/>, contracts/collision-data-format.md): heightfield sample (i, j) is
/// <c>(OriginX + (float)i*CellSize, heights[j*Columns + i], OriginZ + (float)j*CellSize)</c>, cell (i, j)
/// splits along its fixed v00 → v11 diagonal into triangle k = 0 (v00, v11, v10) and k = 1
/// (v00, v01, v11), with ID 2·(j·(Columns − 1) + i) + k; mesh triangle t of the meshes in file order is
/// (vertices[indices[3t]], vertices[indices[3t + 1]], vertices[indices[3t + 2]]), with ID H + its global
/// index. Vertices are compared by their bits (<see cref="Vec3"/> equality).
/// </para>
/// <para>
/// A heightfield triangle is accepted as given in the generated order or any cyclic rotation of it: the
/// contract asks only that it be wound so that (B − A) × (C − A) points up, and every rotation of the same
/// oriented triangle does. A mesh triangle must be exactly as stored: A, B and C in index order, never
/// re-wound, because it is double-sided.
/// </para>
/// </remarks>
public sealed class StaticTrianglesTests
{
    /// <summary>The most mismatches one assertion message lists.</summary>
    private const int MaxListed = 8;

    /// <summary>Every world the order and kind tests run on.</summary>
    public static TheoryData<string> Worlds =>
    [
        "tiny-world",
        "vehicle-flat",
        "vehicle-slope-30",
        "vehicle-side-slope-45",
        "vehicle-wall",
        "rough-with-meshes",
        "test-world",
    ];

    /// <summary>The worlds whose heightfield the winding test checks, steep and rough ones included.</summary>
    public static TheoryData<string> HeightfieldWorlds =>
    [
        "tiny-world",
        "vehicle-flat",
        "vehicle-slope-60",
        "vehicle-side-slope-45",
        "rough-with-meshes",
    ];

    /// <summary>The worlds with meshes, one of them holding a stored triangle that faces down.</summary>
    public static TheoryData<string> MeshWorlds =>
    [
        "tiny-world",
        "vehicle-wall",
        "rough-with-meshes",
        "test-world",
    ];

    /// <summary>One row per way a mesh triangle is degenerate and where it sits among the kept ones.</summary>
    public static TheoryData<string> DegenerateCases =>
    [
        "repeated-index-last",
        "collinear-in-the-middle",
        "coincident-vertices-first",
        "every-triangle-of-the-first-mesh",
    ];

    /// <summary>Destination lengths other than <c>StaticTriangleCount</c>.</summary>
    public static TheoryData<string> WrongLengths => ["one-short", "one-over", "empty", "double"];

    /// <summary>
    /// FR-006, contracts/engine-adapter.md#interface ("Triangles"): Given the row's collision world, When
    /// <c>CopyStaticTriangles</c> fills a span of exactly <c>StaticTriangleCount</c> elements, Then the count
    /// is the heightfield's triangles plus the kept mesh triangles (the file's mesh triangles minus the
    /// degenerate ones), and element k is the k-th kept triangle in triangle-ID order: every heightfield
    /// triangle, in ID order, with the vertices of the one sample expression and the v00 → v11 split and kind
    /// <c>HeightfieldUp</c>; then every kept mesh triangle, in ID order, with its stored vertices and kind
    /// <c>MeshDoubleSided</c>. A second copy gives the same elements: the copy reads no mutable state.
    /// </summary>
    [Theory]
    [MemberData(nameof(Worlds))]
    public void CopyStaticTrianglesGivesEveryKeptTriangleInTriangleIdOrder(string worldName)
    {
        var world = World(worldName);
        var expectedHeightfield = ExpectedHeightfieldTriangles(world.Data);
        var expectedMeshes = ExpectedKeptMeshTriangles(world);
        var expectedCount = world.HeightfieldTriangleCount + world.MeshTriangleCount - world.DegenerateTriangleCount;

        Assert.True(
            world.StaticTriangleCount == expectedCount,
            $"{worldName}: StaticTriangleCount is {world.StaticTriangleCount}, expected {world.HeightfieldTriangleCount} heightfield + "
                + $"{world.MeshTriangleCount} mesh − {world.DegenerateTriangleCount} degenerate = {expectedCount}");
        Assert.True(
            expectedHeightfield.Length + expectedMeshes.Length == expectedCount,
            $"{worldName}: this test's reading of the primary data gives {expectedHeightfield.Length} + {expectedMeshes.Length} triangles, "
                + $"expected {expectedCount}");

        var copy = Copy(world);

        var failures = new List<string>();
        for (var k = 0; k < expectedHeightfield.Length; k++)
        {
            var expected = expectedHeightfield[k];
            if (copy[k].Kind != StaticTriangleKind.HeightfieldUp || !SameOrientedTriangle(expected, copy[k]))
            {
                failures.Add($"[{k}] (heightfield triangle {k}) is {Describe(copy[k])}, expected {Describe(expected)} or a cyclic rotation of it");
            }
        }

        for (var m = 0; m < expectedMeshes.Length; m++)
        {
            var k = expectedHeightfield.Length + m;
            var (id, expected) = expectedMeshes[m];
            if (copy[k] != expected)
            {
                failures.Add($"[{k}] (mesh triangle {id}) is {Describe(copy[k])}, expected {Describe(expected)}");
            }
        }

        AssertNoFailures(worldName, failures);

        var again = Copy(world);
        Assert.True(copy.AsSpan().SequenceEqual(again), $"{worldName}: a second CopyStaticTriangles gave different elements");
    }

    /// <summary>
    /// FR-006 and engine-adapter.md ("heightfield triangles wound so that (B − A) × (C − A) points up"):
    /// Given the row's heightfield (flat, a 60° slope along +Z, a 45° slope along +X, tiny-world with its −0
    /// sample, and a rough non-square field with rises and falls in both directions), When the static
    /// triangles are copied, Then each of the first <c>HeightfieldTriangleCount</c> elements has kind
    /// <c>HeightfieldUp</c> and (B − A) × (C − A), computed in double from its float vertices, has y &gt; 0,
    /// whatever the terrain's slope.
    /// </summary>
    [Theory]
    [MemberData(nameof(HeightfieldWorlds))]
    public void HeightfieldTrianglesAreWoundToPointUp(string worldName)
    {
        var world = World(worldName);
        var copy = Copy(world);
        Assert.True(
            copy.Length >= world.HeightfieldTriangleCount,
            $"{worldName}: the copy holds {copy.Length} triangles, fewer than the {world.HeightfieldTriangleCount} heightfield triangles");

        var failures = new List<string>();
        for (var k = 0; k < world.HeightfieldTriangleCount; k++)
        {
            var normalY = CrossY(copy[k]);
            if (copy[k].Kind != StaticTriangleKind.HeightfieldUp || !(normalY > 0.0))
            {
                failures.Add($"[{k}] {Describe(copy[k])} has kind {copy[k].Kind} and ((B − A) × (C − A)).y = {normalY:R}, expected HeightfieldUp and y > 0");
            }
        }

        AssertNoFailures(worldName, failures);
    }

    /// <summary>
    /// FR-006 and engine-adapter.md ("mesh triangles as stored, double-sided"): Given the row's world with
    /// meshes (tiny-world's wall quad, the vehicle wall box of 12 triangles, a rough field with a down-facing
    /// quad and a wall, and 015's generated test world), When the static triangles are copied, Then every
    /// element after the heightfield's has kind <c>MeshDoubleSided</c> and is the kept mesh triangle of its
    /// position with A, B and C bit for bit the stored vertices in index order; in the vehicle wall and the
    /// rough field, the stored triangles whose (B − A) × (C − A) points down are among them unflipped.
    /// </summary>
    [Theory]
    [MemberData(nameof(MeshWorlds))]
    public void MeshTrianglesAreAsStoredAndDoubleSided(string worldName)
    {
        var world = World(worldName);
        var expectedMeshes = ExpectedKeptMeshTriangles(world);
        Assert.True(expectedMeshes.Length > 0, $"{worldName}: the row's world must hold a kept mesh triangle");
        var copy = Copy(world);
        var heightfield = world.HeightfieldTriangleCount;
        Assert.True(
            copy.Length == heightfield + expectedMeshes.Length,
            $"{worldName}: the copy holds {copy.Length} triangles, expected {heightfield} heightfield + {expectedMeshes.Length} kept mesh");

        var failures = new List<string>();
        var downFacing = 0;
        for (var m = 0; m < expectedMeshes.Length; m++)
        {
            var (id, expected) = expectedMeshes[m];
            var actual = copy[heightfield + m];
            if (actual.Kind != StaticTriangleKind.MeshDoubleSided)
            {
                failures.Add($"[{heightfield + m}] (mesh triangle {id}) has kind {actual.Kind}, expected MeshDoubleSided");
            }

            if (!actual.A.Equals(expected.A) || !actual.B.Equals(expected.B) || !actual.C.Equals(expected.C))
            {
                failures.Add($"[{heightfield + m}] (mesh triangle {id}) is {Describe(actual)}, expected as stored {Describe(expected)}");
            }

            if (CrossY(expected) < 0.0)
            {
                downFacing++;
            }
        }

        AssertNoFailures(worldName, failures);
        if (worldName is "vehicle-wall" or "rough-with-meshes")
        {
            Assert.True(downFacing > 0, $"{worldName}: the row's world must hold a stored mesh triangle that faces down");
        }
    }

    /// <summary>
    /// FR-006 ("degenerate triangles dropped") and engine-adapter.md ("Degenerate triangles are already
    /// dropped"): Given a heightfield with meshes in which one or more triangles have zero area (a repeated
    /// index as the last triangle, a collinear triangle between two kept ones, three distinct indices on one
    /// point as the first triangle, and a first mesh whose every triangle is degenerate before a mesh with one
    /// kept triangle), When the static triangles are copied, Then <c>StaticTriangleCount</c> is the
    /// heightfield's triangles plus exactly the row's kept mesh triangles, the elements after the
    /// heightfield's are exactly those kept triangles in ID order, the degenerate triangles are absent, and no
    /// element has zero area.
    /// </summary>
    [Theory]
    [MemberData(nameof(DegenerateCases))]
    public void DegenerateTrianglesAreDropped(string caseName)
    {
        var (data, kept, dropped) = DegenerateCase(caseName);
        var world = TestWorlds.Load(data);
        var heightfield = world.HeightfieldTriangleCount;

        Assert.True(
            world.DegenerateTriangleCount == dropped.Length,
            $"{caseName}: the world dropped {world.DegenerateTriangleCount} triangles, expected {dropped.Length}");
        Assert.True(
            world.StaticTriangleCount == heightfield + kept.Length,
            $"{caseName}: StaticTriangleCount is {world.StaticTriangleCount}, expected {heightfield} heightfield + {kept.Length} kept mesh");

        var copy = Copy(world);
        var meshPart = copy[heightfield..];
        var expectedMeshPart = kept.Select(t => new StaticTriangle(t.A, t.B, t.C, StaticTriangleKind.MeshDoubleSided)).ToArray();
        Assert.True(
            meshPart.AsSpan().SequenceEqual(expectedMeshPart),
            $"{caseName}: the mesh part is [{string.Join(", ", meshPart.Select(Describe))}], expected [{string.Join(", ", expectedMeshPart.Select(Describe))}]");

        foreach (var (a, b, c) in dropped)
        {
            Assert.DoesNotContain(copy, t => t.A.Equals(a) && t.B.Equals(b) && t.C.Equals(c));
        }

        Assert.DoesNotContain(copy, t => CrossLengthSquared(t) == 0.0);
    }

    /// <summary>
    /// engine-adapter.md#interface (<c>CopyStaticTriangles(Span&lt;StaticTriangle&gt;)</c> takes a span of
    /// exactly the count): Given tiny-world (10 static triangles) and a destination one shorter, one longer,
    /// empty or twice as long, When <c>CopyStaticTriangles</c> is called, Then it throws an
    /// <see cref="ArgumentException"/> and writes no element of the destination; and Given a destination of
    /// exactly <c>StaticTriangleCount</c>, the same call succeeds.
    /// </summary>
    [Theory]
    [MemberData(nameof(WrongLengths))]
    public void ASpanOfTheWrongLengthIsRefused(string caseName)
    {
        var world = TestWorlds.Load(TestWorlds.TinyWorld());
        var count = world.StaticTriangleCount;
        Assert.True(count == 10, $"tiny-world has {count} static triangles, expected 8 heightfield + 2 kept mesh = 10");
        var length = caseName switch
        {
            "one-short" => count - 1,
            "one-over" => count + 1,
            "empty" => 0,
            "double" => 2 * count,
            _ => throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown case."),
        };

        var sentinel = new StaticTriangle(new Vec3(7f, 7f, 7f), new Vec3(8f, 7f, 7f), new Vec3(7f, 7f, 8f), StaticTriangleKind.MeshDoubleSided);
        var destination = Enumerable.Repeat(sentinel, length).ToArray();

        Assert.ThrowsAny<ArgumentException>(() => world.CopyStaticTriangles(destination));
        Assert.All(destination, t => Assert.Equal(sentinel, t));

        var exact = new StaticTriangle[count];
        world.CopyStaticTriangles(exact);
        Assert.DoesNotContain(exact, t => t == default);
    }

    /// <summary>The row's world: decoded from its encoded file, as every world is built (015 FR-004).</summary>
    private static CollisionWorld World(string name) => name switch
    {
        "tiny-world" => TestWorlds.Load(TestWorlds.TinyWorld()),
        "vehicle-flat" => VehicleWorlds.Flat().World,
        "vehicle-slope-30" => VehicleWorlds.Slope(30f).World,
        "vehicle-slope-60" => VehicleWorlds.Slope(60f).World,
        "vehicle-side-slope-45" => VehicleWorlds.SideSlope(45f).World,
        "vehicle-wall" => VehicleWorlds.Wall().World,
        "rough-with-meshes" => TestWorlds.Load(RoughWithMeshes()),
        "test-world" => TestWorlds.TestWorld,
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "Unknown world."),
    };

    /// <summary>
    /// A non-square heightfield (9 × 7 samples, 0.75 m cells, origin (3.5, −2.25)) whose heights rise and fall
    /// in both directions, with two meshes in ascending ID: mesh 3, a vertical wall at z = 0 whose middle
    /// triangle is collinear (degenerate), and mesh 7, a horizontal quad at y = 5 whose two triangles are
    /// stored facing down.
    /// </summary>
    private static CollisionData RoughWithMeshes()
    {
        const int columns = 9;
        const int rows = 7;
        var heights = new float[columns * rows];
        for (var j = 0; j < rows; j++)
        {
            for (var i = 0; i < columns; i++)
            {
                heights[(j * columns) + i] = (float)((1.2 * System.Math.Sin((0.9 * i) + 0.3)) - (0.8 * System.Math.Cos(1.3 * j)) + (0.15 * i * j) - 2.0);
            }
        }

        return new CollisionData(
            OriginX: 3.5f,
            OriginZ: -2.25f,
            CellSize: 0.75f,
            GridCellSize: 1.5f,
            Columns: columns,
            Rows: rows,
            Heights: heights,
            Meshes:
            [
                new MeshData(
                    MeshId: 3,
                    Vertices:
                    [
                        5f, -3f, 0f,
                        8f, -3f, 0f,
                        8f, 2f, 0f,
                        5f, 2f, 0f,
                        6.5f, -3f, 0f,
                    ],
                    Indices:
                    [
                        0, 1, 2,
                        0, 4, 1,
                        0, 2, 3,
                    ]),
                new MeshData(
                    MeshId: 7,
                    Vertices:
                    [
                        4f, 5f, -1f,
                        4f, 5f, 1f,
                        6f, 5f, 1f,
                        6f, 5f, -1f,
                    ],
                    Indices:
                    [
                        0, 2, 1,
                        0, 3, 2,
                    ]),
            ]);
    }

    /// <summary>
    /// The row's world data, its kept mesh triangles in ID order and its degenerate ones, each on tiny-world's
    /// 3 × 3 heightfield (8 triangles) and inside it: <c>repeated-index-last</c> is tiny-world itself (its wall
    /// quad, then (0, 0, 1)); <c>collinear-in-the-middle</c> is a kept triangle, three points on one line, and
    /// a kept triangle; <c>coincident-vertices-first</c> is three distinct indices whose vertices are one point,
    /// then two kept triangles; <c>every-triangle-of-the-first-mesh</c> is a mesh of a repeated index and a
    /// collinear triangle, then a mesh of one kept triangle.
    /// </summary>
    private static (CollisionData Data, (Vec3 A, Vec3 B, Vec3 C)[] Kept, (Vec3 A, Vec3 B, Vec3 C)[] Dropped) DegenerateCase(string caseName)
    {
        var p0 = new Vec3(-0.5f, 0f, 0.5f);
        var p1 = new Vec3(0.5f, 0f, 0.5f);
        var p2 = new Vec3(0.5f, 1f, 0.5f);
        var p3 = new Vec3(-0.5f, 1f, 0.5f);
        var onLine = new Vec3(0f, 0f, 0.5f);
        var basis = TestWorlds.HeightfieldOnly();
        switch (caseName)
        {
            case "repeated-index-last":
                return (TestWorlds.TinyWorld(), new[] { (p0, p1, p2), (p0, p2, p3) }, new[] { (p0, p0, p1) });
            case "collinear-in-the-middle":
                return (
                    basis with { Meshes = [Mesh(1, [p0, p1, p2, p3, onLine], [0, 1, 2, 0, 4, 1, 0, 2, 3])] },
                    new[] { (p0, p1, p2), (p0, p2, p3) },
                    new[] { (p0, onLine, p1) });
            case "coincident-vertices-first":
                var point = new Vec3(0.25f, 0.5f, -0.25f);
                return (
                    basis with { Meshes = [Mesh(1, [p0, p1, p2, p3, point, point, point], [4, 5, 6, 0, 1, 2, 0, 2, 3])] },
                    new[] { (p0, p1, p2), (p0, p2, p3) },
                    new[] { (point, point, point) });
            case "every-triangle-of-the-first-mesh":
                return (
                    basis with
                    {
                        Meshes =
                        [
                            Mesh(1, [p0, p1, onLine], [0, 0, 1, 0, 2, 1]),
                            Mesh(2, [p0, p2, p3], [0, 1, 2]),
                        ],
                    },
                    new[] { (p0, p2, p3) },
                    new[] { (p0, p0, p1), (p0, onLine, p1) });
            default:
                throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown case.");
        }
    }

    private static MeshData Mesh(uint id, Vec3[] vertices, uint[] indices) =>
        new(id, [.. vertices.SelectMany(v => new[] { v.X, v.Y, v.Z })], indices);

    /// <summary>A copy of the world's static triangles into a span of exactly <c>StaticTriangleCount</c>.</summary>
    private static StaticTriangle[] Copy(CollisionWorld world)
    {
        var copy = new StaticTriangle[world.StaticTriangleCount];
        world.CopyStaticTriangles(copy);
        return copy;
    }

    /// <summary>
    /// The heightfield triangles in ID order, from the primary data by the one sample expression and the fixed
    /// v00 → v11 split, with kind <c>HeightfieldUp</c>.
    /// </summary>
    private static StaticTriangle[] ExpectedHeightfieldTriangles(CollisionData data)
    {
        var cellsX = data.Columns - 1;
        var cellsZ = data.Rows - 1;
        var triangles = new StaticTriangle[2 * cellsX * cellsZ];
        for (var j = 0; j < cellsZ; j++)
        {
            for (var i = 0; i < cellsX; i++)
            {
                var v00 = Sample(data, i, j);
                var v10 = Sample(data, i + 1, j);
                var v01 = Sample(data, i, j + 1);
                var v11 = Sample(data, i + 1, j + 1);
                var id = 2 * ((j * cellsX) + i);
                triangles[id] = new StaticTriangle(v00, v11, v10, StaticTriangleKind.HeightfieldUp);
                triangles[id + 1] = new StaticTriangle(v00, v01, v11, StaticTriangleKind.HeightfieldUp);
            }
        }

        return triangles;
    }

    private static Vec3 Sample(CollisionData data, int i, int j) =>
        new(data.OriginX + ((float)i * data.CellSize), data.Heights[(j * data.Columns) + i], data.OriginZ + ((float)j * data.CellSize));

    /// <summary>
    /// The kept mesh triangles in ID order with their IDs, from the primary data as stored (A, B, C in index
    /// order), with kind <c>MeshDoubleSided</c>. Which IDs are kept is the world's own degenerate rule (015's,
    /// tested by <c>CollisionWorldBuildTests</c>); this test checks only that the copy holds exactly those.
    /// </summary>
    private static (int Id, StaticTriangle Triangle)[] ExpectedKeptMeshTriangles(CollisionWorld world)
    {
        var data = world.Data;
        var kept = new List<(int, StaticTriangle)>();
        var id = world.HeightfieldTriangleCount;
        foreach (var mesh in data.Meshes)
        {
            for (var t = 0; t < mesh.Indices.Length / 3; t++)
            {
                if (world.Meshes.TryGetMeshTriangle(id, out _))
                {
                    var a = Vertex(mesh, mesh.Indices[3 * t]);
                    var b = Vertex(mesh, mesh.Indices[(3 * t) + 1]);
                    var c = Vertex(mesh, mesh.Indices[(3 * t) + 2]);
                    kept.Add((id, new StaticTriangle(a, b, c, StaticTriangleKind.MeshDoubleSided)));
                }

                id++;
            }
        }

        return [.. kept];
    }

    private static Vec3 Vertex(MeshData mesh, uint index)
    {
        var v = checked((int)index * 3);
        return new Vec3(mesh.Vertices[v], mesh.Vertices[v + 1], mesh.Vertices[v + 2]);
    }

    /// <summary>True when <paramref name="actual"/> has the vertices of <paramref name="expected"/> in its order or a cyclic rotation of it.</summary>
    private static bool SameOrientedTriangle(StaticTriangle expected, StaticTriangle actual) =>
        (actual.A.Equals(expected.A) && actual.B.Equals(expected.B) && actual.C.Equals(expected.C))
        || (actual.A.Equals(expected.B) && actual.B.Equals(expected.C) && actual.C.Equals(expected.A))
        || (actual.A.Equals(expected.C) && actual.B.Equals(expected.A) && actual.C.Equals(expected.B));

    /// <summary>((B − A) × (C − A)).y in double from the float vertices.</summary>
    private static double CrossY(StaticTriangle t)
    {
        var (abx, abz) = ((double)t.B.X - t.A.X, (double)t.B.Z - t.A.Z);
        var (acx, acz) = ((double)t.C.X - t.A.X, (double)t.C.Z - t.A.Z);
        return (abz * acx) - (abx * acz);
    }

    /// <summary>|(B − A) × (C − A)|² in double from the float vertices.</summary>
    private static double CrossLengthSquared(StaticTriangle t)
    {
        var ab = (X: (double)t.B.X - t.A.X, Y: (double)t.B.Y - t.A.Y, Z: (double)t.B.Z - t.A.Z);
        var ac = (X: (double)t.C.X - t.A.X, Y: (double)t.C.Y - t.A.Y, Z: (double)t.C.Z - t.A.Z);
        var x = (ab.Y * ac.Z) - (ab.Z * ac.Y);
        var y = (ab.Z * ac.X) - (ab.X * ac.Z);
        var z = (ab.X * ac.Y) - (ab.Y * ac.X);
        return (x * x) + (y * y) + (z * z);
    }

    private static string Describe(StaticTriangle t) => $"{{{t.A}, {t.B}, {t.C}, {t.Kind}}}";

    private static void AssertNoFailures(string label, List<string> failures) =>
        Assert.True(
            failures.Count == 0,
            $"{label}: {failures.Count} triangles differ; the first: {string.Join("; ", failures.Take(MaxListed))}");
}
