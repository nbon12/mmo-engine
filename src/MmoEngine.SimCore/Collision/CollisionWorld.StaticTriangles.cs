using System;
using MmoEngine.SimCore.Vehicles;

namespace MmoEngine.SimCore.Collision;

/// <summary>
/// The static triangles the core hands every vehicle engine (FR-006,
/// specs/016-vehicle-physics-selection/contracts/engine-adapter.md#interface, "Triangles"), so every
/// candidate collides with exactly the triangles the core's own queries use.
/// </summary>
public sealed partial class CollisionWorld
{
    /// <summary>
    /// The number of kept triangles: every heightfield triangle plus the mesh triangles not dropped as
    /// degenerate, <c>HeightfieldTriangleCount + MeshTriangleCount − DegenerateTriangleCount</c>.
    /// </summary>
    public int StaticTriangleCount => Heightfield.TriangleCount + (Meshes.TriangleCount - Meshes.DegenerateTriangleCount);

    /// <summary>
    /// Writes every kept triangle into <paramref name="destination"/> in triangle-ID order: the heightfield's
    /// (IDs 0 to H − 1) by the one sample expression and the fixed v00 → v11 split, wound (v00, v11, v10) and
    /// (v00, v01, v11) so that (B − A) × (C − A) points up, with kind <see cref="StaticTriangleKind.HeightfieldUp"/>;
    /// then the kept mesh triangles with their stored vertices in index order, never re-wound, with kind
    /// <see cref="StaticTriangleKind.MeshDoubleSided"/>. Degenerate mesh triangles are absent. It allocates
    /// nothing and reads only the immutable world.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// <paramref name="destination"/> does not hold exactly <see cref="StaticTriangleCount"/> elements; no
    /// element is written.
    /// </exception>
    public void CopyStaticTriangles(Span<StaticTriangle> destination)
    {
        if (destination.Length != StaticTriangleCount)
        {
            throw new ArgumentException("The destination must hold exactly StaticTriangleCount triangles.", nameof(destination));
        }

        var heightfieldCount = Heightfield.TriangleCount;
        for (var id = 0; id < heightfieldCount; id++)
        {
            Heightfield.GetTriangle(id, out var a, out var b, out var c);
            destination[id] = new StaticTriangle(a, b, c, StaticTriangleKind.HeightfieldUp);
        }

        var next = heightfieldCount;
        var meshCount = Meshes.TriangleCount;
        for (var index = 0; index < meshCount; index++)
        {
            if (!Meshes.IsKept(index))
            {
                continue;
            }

            ref readonly var triangle = ref Meshes.TriangleAt(index);
            destination[next] = new StaticTriangle(triangle.A, triangle.B, triangle.C, StaticTriangleKind.MeshDoubleSided);
            next++;
        }
    }
}
