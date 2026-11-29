using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Vehicles;

namespace MmoEngine.SimCore.Tests.Vehicles;

/// <summary>
/// <c>ChassisBox</c>, the oriented-box oracle of FR-011 and FR-012 (specs/016-vehicle-physics-selection/spec.md,
/// US1 scenario 6; tasks.md T037): the separation and the penetration depth of two chassis boxes by the
/// separating-axis test over 15 axes, computed from the canonical positions (each the centre of mass),
/// orientations and the configured half-extents and vertical offset only. Every case is checked against
/// its closed form, computed here in double.
/// </summary>
/// <remarks>
/// <c>ChassisBox.Separation(positionA, orientationA, positionB, orientationB, halfExtents, offsetY)</c> is
/// signed: the gap when the boxes are apart, 0 when they touch, and minus the penetration depth when they
/// overlap. <c>ChassisBox.Penetration</c>, with the same arguments, is the depth: 0 unless they overlap. A
/// box's centre is its position plus the orientation applied to (0, <c>offsetY</c>, 0). Orientations are
/// unit quaternions (x, y, z, w) rotating a vector v to q v q⁻¹, the convention of every candidate engine;
/// the rows below that rotate the offset pin that convention. The half-extents are the placeholders,
/// (1.0, 0.75, 2.25) m.
/// </remarks>
public sealed class ChassisBoxTests
{
    private const double HalfX = 1.0;
    private const double HalfY = 0.75;
    private const double HalfZ = 2.25;
    private const float PlaceholderOffsetY = 0.25f;

    /// <summary>The tolerance for boxes whose axes are the world's.</summary>
    private const double AxisAlignedTolerance = 1e-5;

    /// <summary>The tolerance once a rotation's float sines and cosines enter the projections.</summary>
    private const double RotatedTolerance = 1e-4;

    private static readonly Vec3 HalfExtents = new((float)HalfX, (float)HalfY, (float)HalfZ);
    private static readonly Quat Identity = new(0f, 0f, 0f, 1f);
    private static readonly double Sqrt2 = System.Math.Sqrt(2.0);

    public static TheoryData<string> Cases =>
    [
        "axis-aligned-apart-by-1m",
        "axis-aligned-touching",
        "axis-aligned-overlapping-by-0.2m",
        "rotated-45-about-y-apart",
        "rotated-45-about-y-overlapping",
        "edge-to-edge",
        "corner-to-face",
        "upright-stack-offset-cancels",
        "flipped-stack-offset-applied",
        "flipped-stack-overlapping-by-0.2m",
        "rolled-90-about-z-offset-turns-horizontal",
    ];

    /// <summary>
    /// Given two chassis boxes with the placeholder half-extents, placed as the row says, When their
    /// separation and penetration are computed, Then the separation is the row's closed-form value and the
    /// penetration is 0 when it is positive or 0, and minus it when it is negative:
    /// <list type="bullet">
    /// <item><description>axis-aligned boxes 1.0 m apart along X: separation 1.0; touching along Z: 0;
    /// overlapping by 0.2 m along X: penetration 0.2;</description></item>
    /// <item><description>one rotated 45° about Y, its near vertical edge facing the other's +X face:
    /// dx − h_x − (h_x + h_z)/√2, apart and overlapping;</description></item>
    /// <item><description>edge to edge: one rotated 45° about Y and the other 45° about Z, so a vertical edge
    /// meets a crossed horizontal edge: dx − (h_x + h_z)/√2 − (h_x + h_y)/√2 along their cross axis;</description></item>
    /// <item><description>corner to face: one rotated by 30° about Z after 45° about Y, placed so its nearest
    /// corner lies on the other's face normal through the face centre: dx − h_x − Σ|R_xj| h_j;</description></item>
    /// <item><description>the offset applied: two upright boxes stacked 2.5 m apart are 1.0 m apart (the
    /// offset moves both alike); with the upper one rolled onto its roof the offset moves its box down, so
    /// 2.5 − 2d − 2h_y = 0.5 m, and 1.8 m apart overlap by 0.2 m; rolled 90° about Z, a box's offset turns
    /// horizontal, (0, d, 0) to (−d, 0, 0), so 3 m apart along X leave 3 − d − h_y − h_x = 1.0 m.</description></item>
    /// </list>
    /// Swapping the two boxes gives the same values, and the same inputs give the same bits.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void SeparationAndPenetrationMatchTheClosedForm(string caseName)
    {
        var row = Case(caseName);

        var separation = ChassisBox.Separation(row.PositionA, row.OrientationA, row.PositionB, row.OrientationB, HalfExtents, row.OffsetY);
        var penetration = ChassisBox.Penetration(row.PositionA, row.OrientationA, row.PositionB, row.OrientationB, HalfExtents, row.OffsetY);
        var expectedPenetration = System.Math.Max(0.0, -row.Separation);

        Assert.True(
            System.Math.Abs(separation - row.Separation) <= row.Tolerance,
            $"{caseName}: separation {separation:R} m, expected {row.Separation:R} m within {row.Tolerance}");
        Assert.True(
            System.Math.Abs(penetration - expectedPenetration) <= row.Tolerance,
            $"{caseName}: penetration {penetration:R} m, expected {expectedPenetration:R} m within {row.Tolerance}");
        Assert.True(penetration >= 0f, $"{caseName}: penetration {penetration:R} m is negative");

        // The pair is unordered, and the oracle is a pure function of its inputs.
        var swapped = ChassisBox.Separation(row.PositionB, row.OrientationB, row.PositionA, row.OrientationA, HalfExtents, row.OffsetY);
        Assert.True(
            System.Math.Abs(swapped - separation) <= row.Tolerance,
            $"{caseName}: separation with the boxes swapped {swapped:R} m, with them in order {separation:R} m");
        var again = ChassisBox.Separation(row.PositionA, row.OrientationA, row.PositionB, row.OrientationB, HalfExtents, row.OffsetY);
        Assert.Equal(BitConverter.SingleToUInt32Bits(separation), BitConverter.SingleToUInt32Bits(again));
    }

    /// <summary>A row's two poses, the offset, the closed-form separation and its tolerance.</summary>
    private static BoxCase Case(string caseName) => caseName switch
    {
        // B's -X face 1.0 m beyond A's +X face: 3 − 2·h_x.
        "axis-aligned-apart-by-1m" => new(new Vec3(0f, 0f, 0f), Identity, new Vec3(3f, 0f, 0f), Identity, PlaceholderOffsetY, 1.0, AxisAlignedTolerance),

        // Face to face along Z: 4.5 − 2·h_z.
        "axis-aligned-touching" => new(new Vec3(0f, 0f, 0f), Identity, new Vec3(0f, 0f, 4.5f), Identity, PlaceholderOffsetY, 0.0, AxisAlignedTolerance),

        // 1.8 − 2·h_x; every other axis overlaps by more.
        "axis-aligned-overlapping-by-0.2m" => new(new Vec3(0f, 0f, 0f), Identity, new Vec3(1.8f, 0f, 0f), Identity, PlaceholderOffsetY, -0.2, AxisAlignedTolerance),

        // B's extent along X turned 45° about Y is (h_x + h_z)/√2; rotation about Y leaves the offset vertical.
        "rotated-45-about-y-apart" => new(
            new Vec3(0f, 0f, 0f),
            Identity,
            new Vec3(5f, 0f, 0f),
            AxisAngle(0.0, 1.0, 0.0, 45.0),
            PlaceholderOffsetY,
            5.0 - HalfX - ((HalfX + HalfZ) / Sqrt2),
            RotatedTolerance),
        "rotated-45-about-y-overlapping" => new(
            new Vec3(0f, 0f, 0f),
            Identity,
            new Vec3(3f, 0f, 0f),
            AxisAngle(0.0, 1.0, 0.0, 45.0),
            PlaceholderOffsetY,
            3.0 - HalfX - ((HalfX + HalfZ) / Sqrt2),
            RotatedTolerance),

        // A's +X feature is a vertical edge, B's -X feature an edge along Z; Y × Z = X is their axis.
        "edge-to-edge" => new(
            new Vec3(0f, 0f, 0f),
            AxisAngle(0.0, 1.0, 0.0, 45.0),
            new Vec3(5f, 0f, 0f),
            AxisAngle(0.0, 0.0, 1.0, 45.0),
            0f,
            5.0 - ((HalfX + HalfZ) / Sqrt2) - ((HalfX + HalfY) / Sqrt2),
            RotatedTolerance),

        "corner-to-face" => CornerToFace(5.0),

        // Both upright: the offset lifts both boxes alike, 2.5 − 2·h_y.
        "upright-stack-offset-cancels" => new(new Vec3(0f, 0f, 0f), Identity, new Vec3(0f, 2.5f, 0f), Identity, PlaceholderOffsetY, 1.0, AxisAlignedTolerance),

        // B rolled 180° about X: its box centre is 2.5 − d, so 2.5 − 2d − 2·h_y.
        "flipped-stack-offset-applied" => new(
            new Vec3(0f, 0f, 0f),
            Identity,
            new Vec3(0f, 2.5f, 0f),
            AxisAngle(1.0, 0.0, 0.0, 180.0),
            PlaceholderOffsetY,
            2.5 - (2.0 * PlaceholderOffsetY) - (2.0 * HalfY),
            RotatedTolerance),
        "flipped-stack-overlapping-by-0.2m" => new(
            new Vec3(0f, 0f, 0f),
            Identity,
            new Vec3(0f, 1.8f, 0f),
            AxisAngle(1.0, 0.0, 0.0, 180.0),
            PlaceholderOffsetY,
            -0.2,
            RotatedTolerance),

        // B rolled +90° about Z: (0, d, 0) turns to (−d, 0, 0) and B's local Y lies along world X.
        "rolled-90-about-z-offset-turns-horizontal" => new(
            new Vec3(0f, 0f, 0f),
            Identity,
            new Vec3(3f, 0f, 0f),
            AxisAngle(0.0, 0.0, 1.0, 90.0),
            PlaceholderOffsetY,
            3.0 - PlaceholderOffsetY - HalfY - HalfX,
            RotatedTolerance),

        _ => throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown case."),
    };

    /// <summary>
    /// B is rotated 45° about Y and then 30° about Z, so every entry of its rotation matrix's first row is
    /// non-zero and its least-X feature is one corner, v = −Σ sign(R_xj) h_j e_j in its own frame. B's
    /// position puts that corner at (dx − Σ|R_xj| h_j, 0, 0), on the normal of A's +X face through the face's
    /// centre, so the closest features are that corner and that face: the gap is dx − h_x − Σ|R_xj| h_j. The
    /// rotation matrix is computed in double from the float quaternion the oracle is given. The offset is 0.
    /// </summary>
    private static BoxCase CornerToFace(double dx)
    {
        var orientation = Multiply(AxisAngle(0.0, 0.0, 1.0, 30.0), AxisAngle(0.0, 1.0, 0.0, 45.0));
        var r = Matrix(orientation);
        double[] half = [HalfX, HalfY, HalfZ];
        var corner = new double[3];
        var reach = 0.0;
        for (var j = 0; j < 3; j++)
        {
            Assert.True(System.Math.Abs(r[0, j]) > 0.1, $"corner-to-face: R_x{j} is {r[0, j]}, so the least-X feature is not one corner");
            reach += System.Math.Abs(r[0, j]) * half[j];
            var local = -System.Math.Sign(r[0, j]) * half[j];
            for (var i = 0; i < 3; i++)
            {
                corner[i] += r[i, j] * local;
            }
        }

        return new BoxCase(
            new Vec3(0f, 0f, 0f),
            Identity,
            new Vec3((float)dx, (float)-corner[1], (float)-corner[2]),
            orientation,
            0f,
            dx - HalfX - reach,
            RotatedTolerance);
    }

    /// <summary>The unit quaternion of a right-handed rotation of <paramref name="degrees"/> about the axis (x, y, z), computed in double.</summary>
    private static Quat AxisAngle(double x, double y, double z, double degrees)
    {
        var length = System.Math.Sqrt((x * x) + (y * y) + (z * z));
        var half = degrees * System.Math.PI / 360.0;
        var sin = System.Math.Sin(half) / length;
        return new Quat((float)(x * sin), (float)(y * sin), (float)(z * sin), (float)System.Math.Cos(half));
    }

    /// <summary>The Hamilton product a·b (b applied first, then a), computed in double from the floats.</summary>
    private static Quat Multiply(Quat a, Quat b)
    {
        double ax = a.X, ay = a.Y, az = a.Z, aw = a.W;
        double bx = b.X, by = b.Y, bz = b.Z, bw = b.W;
        return new Quat(
            (float)((aw * bx) + (ax * bw) + (ay * bz) - (az * by)),
            (float)((aw * by) - (ax * bz) + (ay * bw) + (az * bx)),
            (float)((aw * bz) + (ax * by) - (ay * bx) + (az * bw)),
            (float)((aw * bw) - (ax * bx) - (ay * by) - (az * bz)));
    }

    /// <summary>The rotation matrix of q, v ↦ q v q⁻¹, computed in double from the float components.</summary>
    private static double[,] Matrix(Quat q)
    {
        double x = q.X, y = q.Y, z = q.Z, w = q.W;
        return new double[,]
        {
            { 1.0 - (2.0 * ((y * y) + (z * z))), 2.0 * ((x * y) - (z * w)), 2.0 * ((x * z) + (y * w)) },
            { 2.0 * ((x * y) + (z * w)), 1.0 - (2.0 * ((x * x) + (z * z))), 2.0 * ((y * z) - (x * w)) },
            { 2.0 * ((x * z) - (y * w)), 2.0 * ((y * z) + (x * w)), 1.0 - (2.0 * ((x * x) + (y * y))) },
        };
    }

    /// <summary>Two chassis poses (centre of mass and orientation), the vertical offset, the closed-form separation and its tolerance.</summary>
    private sealed record BoxCase(Vec3 PositionA, Quat OrientationA, Vec3 PositionB, Quat OrientationB, float OffsetY, double Separation, double Tolerance);
}
