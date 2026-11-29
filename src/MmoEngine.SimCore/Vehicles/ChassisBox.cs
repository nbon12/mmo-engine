using System;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Math;

namespace MmoEngine.SimCore.Vehicles;

/// <summary>
/// The oriented-box oracle of FR-011 and FR-012 (specs/016-vehicle-physics-selection/data-model.md#world-step-order-extends-015,
/// contracts/vehicle-formats.md#vehicle-events): the separation and the penetration depth of two chassis
/// boxes by the separating-axis test, computed from the canonical positions (each the centre of mass), the
/// orientations and the configured half-extents and vertical offset only, never from an engine. The core
/// derives vehicle contact events from it, and the fixture engine resolves box against box with it.
/// </summary>
/// <remarks>
/// <para>
/// A box's centre is its position plus <c>Quat.Rotate(orientation, (0, offsetY, 0))</c>, its axes are
/// <see cref="Quat.Axes"/> and both boxes have the same half-extents. The test runs over the 15 axes of
/// two oriented boxes, in a fixed order: A's right, up and forward axes, then B's, then the nine cross
/// products A<sub>i</sub> × B<sub>j</sub> (i outer, j inner), each normalised by <c>SimMath.Sqrt</c>. A cross
/// product with |L|² below <see cref="MinCrossAxisLengthSquared"/> comes from two parallel edges, which a
/// face axis already covers, so it is skipped. Along a unit axis L the gap is
/// <c>|T·L| − (r<sub>A</sub> + r<sub>B</sub>)</c>, with T the centre of B minus the centre of A and
/// r = <c>((h.X * |a0·L|) + (h.Y * |a1·L|)) + (h.Z * |a2·L|)</c>; the separation is the largest gap, the
/// first axis in the order winning a tie. When the boxes overlap it is minus the penetration depth, the
/// least overlap over the axes; when they are apart it is the largest separating gap, which is the
/// distance whenever the closest features are a face and a vertex or two edges (and never more than it).
/// </para>
/// <para>
/// Every operation is in float with the parenthesisation written here, every loop has a fixed bound, and
/// nothing is allocated, so every build gives the same bits.
/// </para>
/// </remarks>
public static class ChassisBox
{
    /// <summary>
    /// A cross-product axis with |A<sub>i</sub> × B<sub>j</sub>|² below this is skipped: its edges are
    /// parallel to within 0.06°, so its normalisation would magnify rounding, and a face axis covers it.
    /// </summary>
    public const float MinCrossAxisLengthSquared = 1e-6f;

    /// <summary>
    /// The boxes' signed separation, in metres: the gap when they are apart, 0 when they touch, and minus
    /// the penetration depth when they overlap.
    /// </summary>
    public static float Separation(Vec3 positionA, Quat orientationA, Vec3 positionB, Quat orientationB, Vec3 halfExtents, float offsetY) =>
        Separation(positionA, orientationA, positionB, orientationB, halfExtents, offsetY, out _);

    /// <summary>
    /// The boxes' signed separation, in metres, as <see cref="Separation(Vec3, Quat, Vec3, Quat, Vec3, float)"/>,
    /// and its axis: the unit axis of the largest gap, pointing from A's centre toward B's (along which an
    /// impulse separates them).
    /// </summary>
    public static float Separation(Vec3 positionA, Quat orientationA, Vec3 positionB, Quat orientationB, Vec3 halfExtents, float offsetY, out Vec3 axis)
    {
        Quat.Axes(orientationA, out var a0, out var a1, out var a2);
        Quat.Axes(orientationB, out var b0, out var b1, out var b2);
        var centreA = positionA + (a1 * offsetY);
        var centreB = positionB + (b1 * offsetY);
        var t = centreB - centreA;

        var best = float.NegativeInfinity;
        axis = a0;
        for (var i = 0; i < 3; i++)
        {
            Consider(Pick(i, a0, a1, a2), t, a0, a1, a2, b0, b1, b2, halfExtents, ref best, ref axis);
        }

        for (var j = 0; j < 3; j++)
        {
            Consider(Pick(j, b0, b1, b2), t, a0, a1, a2, b0, b1, b2, halfExtents, ref best, ref axis);
        }

        for (var i = 0; i < 3; i++)
        {
            var ai = Pick(i, a0, a1, a2);
            for (var j = 0; j < 3; j++)
            {
                var cross = Vec3.Cross(ai, Pick(j, b0, b1, b2));
                var lengthSquared = Vec3.LengthSquared(cross);
                if (!(lengthSquared >= MinCrossAxisLengthSquared))
                {
                    continue;
                }

                var length = SimMath.Sqrt(lengthSquared);
                var unit = new Vec3(cross.X / length, cross.Y / length, cross.Z / length);
                Consider(unit, t, a0, a1, a2, b0, b1, b2, halfExtents, ref best, ref axis);
            }
        }

        return best;
    }

    /// <summary>
    /// The boxes' penetration depth, in metres: minus <see cref="Separation(Vec3, Quat, Vec3, Quat, Vec3, float)"/>
    /// when they overlap, and +0 when they touch or are apart.
    /// </summary>
    public static float Penetration(Vec3 positionA, Quat orientationA, Vec3 positionB, Quat orientationB, Vec3 halfExtents, float offsetY)
    {
        var depth = -Separation(positionA, orientationA, positionB, orientationB, halfExtents, offsetY, out _);
        return depth > 0f ? depth : 0f;
    }

    /// <summary>
    /// The gap along the unit <paramref name="unit"/>, <c>|T·L| − (r<sub>A</sub> + r<sub>B</sub>)</c>; when it
    /// is above <paramref name="best"/> it becomes the best, and <paramref name="axis"/> the unit axis turned
    /// to point from A toward B.
    /// </summary>
    private static void Consider(
        Vec3 unit,
        Vec3 t,
        Vec3 a0,
        Vec3 a1,
        Vec3 a2,
        Vec3 b0,
        Vec3 b1,
        Vec3 b2,
        Vec3 halfExtents,
        ref float best,
        ref Vec3 axis)
    {
        var along = Vec3.Dot(t, unit);
        var radiusA = Radius(unit, a0, a1, a2, halfExtents);
        var radiusB = Radius(unit, b0, b1, b2, halfExtents);
        var gap = MathF.Abs(along) - (radiusA + radiusB);
        if (gap > best)
        {
            best = gap;
            axis = along < 0f ? new Vec3(-unit.X, -unit.Y, -unit.Z) : unit;
        }
    }

    /// <summary>A box's half-width along the unit <paramref name="unit"/>: <c>((h.X * |e0·L|) + (h.Y * |e1·L|)) + (h.Z * |e2·L|)</c>.</summary>
    private static float Radius(Vec3 unit, Vec3 e0, Vec3 e1, Vec3 e2, Vec3 halfExtents) =>
        ((halfExtents.X * MathF.Abs(Vec3.Dot(e0, unit))) + (halfExtents.Y * MathF.Abs(Vec3.Dot(e1, unit))))
        + (halfExtents.Z * MathF.Abs(Vec3.Dot(e2, unit)));

    /// <summary>Axis <paramref name="index"/> (0 to 2) of a box's three.</summary>
    private static Vec3 Pick(int index, Vec3 e0, Vec3 e1, Vec3 e2) => index switch
    {
        0 => e0,
        1 => e1,
        _ => e2,
    };
}
