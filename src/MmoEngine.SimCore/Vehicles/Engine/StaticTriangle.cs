using MmoEngine.SimCore.Geometry;

namespace MmoEngine.SimCore.Vehicles;

/// <summary>
/// One of the collision world's kept triangles as an engine adapter receives it
/// (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#interface, "Triangles"; FR-006):
/// <c>CollisionWorld.CopyStaticTriangles</c> gives every kept triangle in triangle-ID order, the
/// heightfield's wound so that (B − A) × (C − A) points up and the meshes' as stored, so every candidate's
/// static collision is exactly the core's. Two triangles are equal when their kinds are and their vertices'
/// components have the same bits.
/// </summary>
/// <param name="A">The first vertex, in metres.</param>
/// <param name="B">The second vertex.</param>
/// <param name="C">The third vertex.</param>
/// <param name="Kind">A heightfield triangle facing up, or a double-sided mesh triangle.</param>
public readonly record struct StaticTriangle(Vec3 A, Vec3 B, Vec3 C, StaticTriangleKind Kind);

/// <summary>Which part of the collision world a <see cref="StaticTriangle"/> comes from, and so how it collides.</summary>
public enum StaticTriangleKind : byte
{
    /// <summary>A heightfield triangle, wound so that (B − A) × (C − A) has y &gt; 0: terrain collides from above.</summary>
    HeightfieldUp = 0,

    /// <summary>A mesh triangle with its vertices in index order; it collides from both sides.</summary>
    MeshDoubleSided = 1,
}
