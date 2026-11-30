using System.Buffers.Binary;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Geometry;

namespace MmoEngine.SimCore.Vehicles.Server.Checks;

/// <summary>
/// The canonical version 2 states a check reads (specs/016-vehicle-physics-selection/contracts/vehicle-formats.md,
/// Layout and Step record version 2; research R20): the initial state and the run's layout 2 step records, each
/// state's vehicle part read at the contract's offsets into <see cref="CheckFrame"/>s. Every value is kept as its
/// <see cref="float"/> bits; the checks compute in <see cref="double"/> from them.
/// </summary>
internal static class CheckStates
{
    /// <summary>The step record layout of a version 2 stream's run.</summary>
    private const int RecordLayout = 2;

    private const int VehicleLength = 112;
    private const int WheelLength = 13;
    private const int ContactLength = 8;
    private const int RejectionLength = 5;
    private const int PositionOffset = 4;
    private const int OrientationOffset = 16;
    private const int LinearVelocityOffset = 32;
    private const int AngularVelocityOffset = 44;
    private const int WheelsOffset = 56;
    private const int LastSequenceOffset = 108;

    /// <summary>The initial state and every committed step's state of a run.</summary>
    /// <exception cref="ArgumentException">A state or a record is not a canonical version 2 state or a layout 2 record.</exception>
    public static CheckTrack Read(ReadOnlySpan<byte> initialState, ReadOnlySpan<byte> records)
    {
        var initial = Decode(initialState);
        var steps = new List<CheckFrame>();
        var offset = 0;
        while (offset < records.Length)
        {
            if (!StepRecord.TryRead(records[offset..], RecordLayout, out _, out var state, out _, out _, out var length))
            {
                throw new ArgumentException($"The layout {RecordLayout} record at byte {offset} runs past the end of the records.", nameof(records));
            }

            steps.Add(Decode(state));
            offset += length;
        }

        for (var i = 0; i < steps.Count; i++)
        {
            if (steps[i].Step != initial.Step + (uint)(i + 1))
            {
                throw new ArgumentException($"Record {i} is step {steps[i].Step}, not step {initial.Step + (uint)(i + 1)}: the records do not follow the initial state.", nameof(records));
            }
        }

        if (steps.Any(step => step.Vehicles.Length != initial.Vehicles.Length))
        {
            throw new ArgumentException("A committed state holds another number of vehicles than the initial state.", nameof(records));
        }

        return new CheckTrack(initial, steps);
    }

    /// <summary>
    /// Every layout 2 record of a run, in order: its step, its state's bytes and its full state hash, as
    /// <c>StreamRunner</c> returns them back to back.
    /// </summary>
    /// <exception cref="ArgumentException">A record runs past the end of <paramref name="records"/>.</exception>
    public static IReadOnlyList<RunRecord> ReadRecords(ReadOnlySpan<byte> records)
    {
        var list = new List<RunRecord>();
        var offset = 0;
        while (offset < records.Length)
        {
            if (!StepRecord.TryRead(records[offset..], RecordLayout, out var step, out var state, out var hash, out _, out var length))
            {
                throw new ArgumentException($"The layout {RecordLayout} record at byte {offset} runs past the end of the records.", nameof(records));
            }

            list.Add(new RunRecord(step, state.ToArray(), hash));
            offset += length;
        }

        return list;
    }

    /// <summary>A canonical version 2 state's step and vehicle part.</summary>
    /// <exception cref="ArgumentException">A count or record runs past the end of the state, or bytes are left after its last list.</exception>
    public static CheckFrame Decode(ReadOnlySpan<byte> state)
    {
        var offset = StateSerializer.V1PartLength(state);
        var vehicleCount = ReadCount(state, ref offset, VehicleLength, "vehicles");
        var vehicles = new VehiclePose[vehicleCount];
        for (var v = 0; v < vehicleCount; v++)
        {
            vehicles[v] = ReadVehicle(state.Slice(offset, VehicleLength));
            offset += VehicleLength;
        }

        var contactCount = ReadCount(state, ref offset, ContactLength, "events.vehicleContacts");
        var contacts = new (uint Lower, uint Higher)[contactCount];
        for (var k = 0; k < contactCount; k++)
        {
            contacts[k] = (BinaryPrimitives.ReadUInt32LittleEndian(state[offset..]), BinaryPrimitives.ReadUInt32LittleEndian(state[(offset + 4)..]));
            offset += ContactLength;
        }

        var rejectionCount = ReadCount(state, ref offset, RejectionLength, "events.vehicleInputRejections");
        var rejections = new (uint VehicleId, byte Reason)[rejectionCount];
        for (var k = 0; k < rejectionCount; k++)
        {
            rejections[k] = (BinaryPrimitives.ReadUInt32LittleEndian(state[offset..]), state[offset + 4]);
            offset += RejectionLength;
        }

        if (offset != state.Length)
        {
            throw new ArgumentException($"The state is {state.Length} bytes; its last list ends at byte {offset}.", nameof(state));
        }

        return new CheckFrame(BinaryPrimitives.ReadUInt32LittleEndian(state), vehicles, contacts, rejections);
    }

    private static int ReadCount(ReadOnlySpan<byte> state, ref int offset, int recordLength, string list)
    {
        if (offset + 2 > state.Length)
        {
            throw new ArgumentException($"The state ends before the count of {list}.", nameof(state));
        }

        int count = BinaryPrimitives.ReadUInt16LittleEndian(state[offset..]);
        offset += 2;
        if ((long)offset + ((long)count * recordLength) > state.Length)
        {
            throw new ArgumentException($"The state's {count} {list} run past its end.", nameof(state));
        }

        return count;
    }

    private static VehiclePose ReadVehicle(ReadOnlySpan<byte> record)
    {
        var wheels = new WheelPose[4];
        for (var w = 0; w < 4; w++)
        {
            var wheel = record.Slice(WheelsOffset + (WheelLength * w), WheelLength);
            wheels[w] = new WheelPose(
                BinaryPrimitives.ReadSingleLittleEndian(wheel),
                BinaryPrimitives.ReadSingleLittleEndian(wheel[4..]),
                BinaryPrimitives.ReadSingleLittleEndian(wheel[8..]),
                wheel[12]);
        }

        return new VehiclePose(
            BinaryPrimitives.ReadUInt32LittleEndian(record),
            ReadVector(record[PositionOffset..]),
            new Quat(
                BinaryPrimitives.ReadSingleLittleEndian(record[OrientationOffset..]),
                BinaryPrimitives.ReadSingleLittleEndian(record[(OrientationOffset + 4)..]),
                BinaryPrimitives.ReadSingleLittleEndian(record[(OrientationOffset + 8)..]),
                BinaryPrimitives.ReadSingleLittleEndian(record[(OrientationOffset + 12)..])),
            ReadVector(record[LinearVelocityOffset..]),
            ReadVector(record[AngularVelocityOffset..]),
            wheels,
            BinaryPrimitives.ReadUInt32LittleEndian(record[LastSequenceOffset..]));
    }

    private static Vec3 ReadVector(ReadOnlySpan<byte> source) => new(
        BinaryPrimitives.ReadSingleLittleEndian(source),
        BinaryPrimitives.ReadSingleLittleEndian(source[4..]),
        BinaryPrimitives.ReadSingleLittleEndian(source[8..]));
}

/// <summary>One layout 2 record of a run: its step, its state and its full state hash.</summary>
internal sealed record RunRecord(uint Step, byte[] State, ulong Hash);

/// <summary>A run as a check reads it: the initial (loaded) state, then each committed step's state, in order.</summary>
internal sealed record CheckTrack(CheckFrame Initial, IReadOnlyList<CheckFrame> Steps)
{
    /// <summary>The state step <paramref name="index"/> started from: the initial state for index 0, else the step before.</summary>
    public CheckFrame Before(int index) => index == 0 ? Initial : Steps[index - 1];
}

/// <summary>One canonical state's step, its vehicles in ascending ID, and its two vehicle event lists.</summary>
internal sealed record CheckFrame(uint Step, VehiclePose[] Vehicles, (uint Lower, uint Higher)[] Contacts, (uint VehicleId, byte Reason)[] Rejections);

/// <summary>A vehicle record of the canonical state, its floats as stored.</summary>
internal sealed record VehiclePose(uint Id, Vec3 Position, Quat Orientation, Vec3 LinearVelocity, Vec3 AngularVelocity, WheelPose[] Wheels, uint LastSequence)
{
    /// <summary>The number of wheels whose <c>contact</c> is 1.</summary>
    public int WheelsInContact => Wheels.Count(wheel => wheel.Contact != 0);
}

/// <summary>A wheel of a vehicle record.</summary>
internal readonly record struct WheelPose(float SteeringAngle, float Spin, float Compression, byte Contact);

/// <summary>A vector in <see cref="double"/>, for the checks' arithmetic.</summary>
internal readonly record struct D3(double X, double Y, double Z)
{
    public static D3 operator +(D3 a, D3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);

    public static D3 operator -(D3 a, D3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);

    public static D3 operator -(D3 a) => new(-a.X, -a.Y, -a.Z);

    public static D3 operator *(D3 a, double s) => new(a.X * s, a.Y * s, a.Z * s);

    /// <summary>A float vector's values.</summary>
    public static D3 Of(Vec3 v) => new(v.X, v.Y, v.Z);

    public static double Dot(D3 a, D3 b) => (a.X * b.X) + (a.Y * b.Y) + (a.Z * b.Z);

    public static D3 Cross(D3 a, D3 b) => new((a.Y * b.Z) - (a.Z * b.Y), (a.Z * b.X) - (a.X * b.Z), (a.X * b.Y) - (a.Y * b.X));

    public static double Length(D3 a) => System.Math.Sqrt(Dot(a, a));

    /// <summary>The component on axis 0 (X), 1 (Y) or 2 (Z).</summary>
    public double this[int axis] => axis switch
    {
        0 => X,
        1 => Y,
        2 => Z,
        _ => throw new ArgumentOutOfRangeException(nameof(axis), axis, "An axis is 0, 1 or 2."),
    };

    /// <summary><paramref name="a"/> divided by its length, component by component, so an axis-aligned vector stays exact.</summary>
    public static D3 Normalised(D3 a)
    {
        var length = Length(a);
        return new D3(a.X / length, a.Y / length, a.Z / length);
    }

    /// <summary>The vector rounded to float.</summary>
    public Vec3 ToFloat() => new((float)X, (float)Y, (float)Z);
}

/// <summary>
/// The checks' geometry, in <see cref="double"/> from the states' float bits (research R20): a vehicle's axes (its
/// orientation normalised by |q|², local +X right, +Y up, +Z forward), its tilt, heading and speed.
/// </summary>
internal static class CheckGeometry
{
    /// <summary>The chassis axes: right, up and forward, from the orientation normalised by |q|².</summary>
    public static (D3 Right, D3 Up, D3 Forward) Axes(Quat q)
    {
        double x = q.X, y = q.Y, z = q.Z, w = q.W;
        var s = 2.0 / ((x * x) + (y * y) + (z * z) + (w * w));
        return (
            new D3(1.0 - (s * ((y * y) + (z * z))), s * ((x * y) + (z * w)), s * ((x * z) - (y * w))),
            new D3(s * ((x * y) - (z * w)), 1.0 - (s * ((x * x) + (z * z))), s * ((y * z) + (x * w))),
            new D3(s * ((x * z) + (y * w)), s * ((y * z) - (x * w)), 1.0 - (s * ((x * x) + (y * y)))));
    }

    /// <summary><paramref name="local"/> in the world frame of <paramref name="q"/>, relative to the centre of mass.</summary>
    public static D3 Rotate(Quat q, D3 local)
    {
        var (right, up, forward) = Axes(q);
        return (right * local.X) + (up * local.Y) + (forward * local.Z);
    }

    /// <summary>The angle in degrees between the chassis up axis and world up.</summary>
    public static double TiltDegrees(Quat q)
    {
        double x = q.X, y = q.Y, z = q.Z, w = q.W;
        var n = (x * x) + (y * y) + (z * z) + (w * w);
        var upY = 1.0 - (2.0 * ((x * x) + (z * z)) / n);
        return System.Math.Acos(System.Math.Clamp(upY, -1.0, 1.0)) * 180.0 / System.Math.PI;
    }

    /// <summary>The forward axis's angle in the horizontal plane, degrees: 0 faces +Z, 90 faces +X.</summary>
    public static double HeadingDegrees(Quat q)
    {
        var (_, _, forward) = Axes(q);
        return System.Math.Atan2(forward.X, forward.Z) * 180.0 / System.Math.PI;
    }

    /// <summary>The horizontal centre-of-mass speed √(vx² + vz²).</summary>
    public static double HorizontalSpeed(VehiclePose vehicle)
    {
        double vx = vehicle.LinearVelocity.X, vz = vehicle.LinearVelocity.Z;
        return System.Math.Sqrt((vx * vx) + (vz * vz));
    }

    /// <summary>The distance between two positions.</summary>
    public static double Distance(Vec3 a, Vec3 b) => D3.Length(D3.Of(b) - D3.Of(a));

    /// <summary>⌈<paramref name="seconds"/> × <paramref name="stepHz"/>⌉ steps, in decimal (research R20).</summary>
    public static int Steps(decimal seconds, int stepHz) => (int)decimal.Ceiling(seconds * stepHz);

    /// <summary>The chassis box's eight corners in the world frame: position + R·(±hx, offsetY ± hy, ±hz).</summary>
    public static D3[] Corners(VehiclePose vehicle, CompiledVehicleConfig vehicles)
    {
        var (right, up, forward) = Axes(vehicle.Orientation);
        var position = D3.Of(vehicle.Position);
        var half = vehicles.ChassisHalfExtents;
        var corners = new D3[8];
        var i = 0;
        foreach (var sx in (ReadOnlySpan<double>)[-1.0, 1.0])
        {
            foreach (var sy in (ReadOnlySpan<double>)[-1.0, 1.0])
            {
                foreach (var sz in (ReadOnlySpan<double>)[-1.0, 1.0])
                {
                    double lx = sx * half.X, ly = vehicles.ChassisOffsetY + (sy * half.Y), lz = sz * half.Z;
                    corners[i++] = position + ((right * lx) + (up * ly) + (forward * lz));
                }
            }
        }

        return corners;
    }
}

/// <summary>
/// The axis-aligned bounds of one mesh of the collision world, from its vertices, and the approach to it: the
/// horizontal axis, X or Z, along which a point is farther from the bounds' centre, pointing toward the bounds
/// (RampJumpCheck's lip, ThinWallCheck's far face).
/// </summary>
internal sealed record MeshBounds(D3 Min, D3 Max)
{
    /// <summary>The bounds of mesh <paramref name="meshId"/>'s vertices.</summary>
    /// <exception cref="ArgumentException">The world holds no mesh <paramref name="meshId"/>, or it has no vertex.</exception>
    public static MeshBounds Of(CollisionWorld world, uint meshId)
    {
        ArgumentNullException.ThrowIfNull(world);
        var mesh = world.Data.Meshes.FirstOrDefault(m => m.MeshId == meshId)
            ?? throw new ArgumentException($"The collision world holds no mesh {meshId}.", nameof(meshId));
        var vertices = mesh.Vertices;
        if (vertices.Length < 3)
        {
            throw new ArgumentException($"Mesh {meshId} has no vertex.", nameof(meshId));
        }

        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, minZ = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity, maxZ = double.NegativeInfinity;
        for (var v = 0; v + 2 < vertices.Length; v += 3)
        {
            minX = System.Math.Min(minX, vertices[v]);
            maxX = System.Math.Max(maxX, vertices[v]);
            minY = System.Math.Min(minY, vertices[v + 1]);
            maxY = System.Math.Max(maxY, vertices[v + 1]);
            minZ = System.Math.Min(minZ, vertices[v + 2]);
            maxZ = System.Math.Max(maxZ, vertices[v + 2]);
        }

        return new MeshBounds(new D3(minX, minY, minZ), new D3(maxX, maxY, maxZ));
    }

    /// <summary>
    /// The approach from <paramref name="from"/>: along X when the point is at least as far from the bounds' centre
    /// along X as along Z, else along Z, toward the bounds (+1 when the point is not past the centre).
    /// </summary>
    public Approach ApproachFrom(Vec3 from)
    {
        var centreX = (Min.X + Max.X) / 2.0;
        var centreZ = (Min.Z + Max.Z) / 2.0;
        var dx = centreX - from.X;
        var dz = centreZ - from.Z;
        var axis = System.Math.Abs(dx) >= System.Math.Abs(dz) ? 0 : 2;
        var direction = (axis == 0 ? dx : dz) >= 0.0 ? 1.0 : -1.0;
        var far = direction > 0.0 ? Max[axis] : Min[axis];
        return new Approach(axis, direction, far, axis == 0 ? 2 : 0);
    }

    /// <summary>Whether <paramref name="point"/> lies within the bounds on Y and on the horizontal axis other than the approach's, inclusive.</summary>
    public bool WithinExtent(D3 point, Approach approach) =>
        point.Y >= Min.Y && point.Y <= Max.Y
        && point[approach.CrossAxis] >= Min[approach.CrossAxis] && point[approach.CrossAxis] <= Max[approach.CrossAxis];
}

/// <summary>
/// An approach to a mesh: the horizontal axis (0 X, 2 Z), its direction (+1 or −1), the far plane's coordinate on
/// that axis and the other horizontal axis.
/// </summary>
internal readonly record struct Approach(int Axis, double Direction, double FarPlane, int CrossAxis)
{
    /// <summary>The signed distance of <paramref name="point"/> past the far plane, along the approach.</summary>
    public double Past(D3 point) => Direction * (point[Axis] - FarPlane);
}

/// <summary>
/// A vehicle pose's penetration of the core collision world's static triangles (research R20; US1 scenarios 4 and 5):
/// the largest of each wheel's penetration, max(0, (rest − travel) − (d − radius)), d the distance along the
/// chassis down axis from the wheel's attach point to the first triangle its ray meets, and the chassis box's
/// separating-axis penetration depth against each triangle near it. The ray's first triangle is the one the core's
/// <see cref="CollisionWorld.SegmentQuery"/> returns for the ray rounded to float, <c>WheelRayLength</c> long; d is
/// its plane's distance along the ray, in double. The box's triangles are those <see cref="CollisionWorld.QueryBox"/>
/// returns for the box's horizontal extent at every height.
/// </summary>
internal sealed class WorldPenetration
{
    /// <summary>How far the box query's horizontal extent reaches past the box's, m.</summary>
    private const double QueryMargin = 0.01;

    /// <summary>A cross product of a triangle edge and a box axis shorter than this, relative to the edge, is no separating axis.</summary>
    private const double ParallelTolerance = 1e-9;

    private readonly CollisionWorld _world;
    private readonly CompiledVehicleConfig _vehicles;
    private readonly double _reach;
    private readonly double _rayLength;
    private int[] _candidates = new int[64];

    /// <summary>A measure over <paramref name="world"/> with the vehicle geometry of <paramref name="vehicles"/>.</summary>
    public WorldPenetration(CollisionWorld world, CompiledVehicleConfig vehicles)
    {
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(vehicles);
        _world = world;
        _vehicles = vehicles;
        _reach = ((double)vehicles.SuspensionRestLength - vehicles.SuspensionTravel) + vehicles.WheelRadius;
        _rayLength = vehicles.WheelRayLength;
    }

    /// <summary>The pose's penetration, m: 0 when nothing penetrates.</summary>
    public double Of(VehiclePose vehicle) => System.Math.Max(Wheels(vehicle), Chassis(vehicle));

    /// <summary>The deepest wheel penetration.</summary>
    public double Wheels(VehiclePose vehicle)
    {
        var (right, up, forward) = CheckGeometry.Axes(vehicle.Orientation);
        var position = D3.Of(vehicle.Position);
        var down = -up;
        var deepest = 0.0;
        for (var w = 0; w < 4; w++)
        {
            var attach = _vehicles.WheelAttach[w];
            var origin = position + ((right * attach.X) + (up * attach.Y) + (forward * attach.Z));
            var end = origin + (down * _rayLength);
            if (!_world.SegmentQuery(origin.ToFloat(), end.ToFloat(), out var hit))
            {
                continue;
            }

            var distance = PlaneDistance(origin, down, hit.TriangleId) ?? (hit.T * _rayLength);
            deepest = System.Math.Max(deepest, _reach - distance);
        }

        return deepest;
    }

    /// <summary>The chassis box's deepest separating-axis penetration of a static triangle.</summary>
    public double Chassis(VehiclePose vehicle)
    {
        var (right, up, forward) = CheckGeometry.Axes(vehicle.Orientation);
        D3[] axes = [right, up, forward];
        var half = D3.Of(_vehicles.ChassisHalfExtents);
        var centre = D3.Of(vehicle.Position) + (up * _vehicles.ChassisOffsetY);
        var reach = new D3(
            (System.Math.Abs(right.X) * half.X) + (System.Math.Abs(up.X) * half.Y) + (System.Math.Abs(forward.X) * half.Z),
            (System.Math.Abs(right.Y) * half.X) + (System.Math.Abs(up.Y) * half.Y) + (System.Math.Abs(forward.Y) * half.Z),
            (System.Math.Abs(right.Z) * half.X) + (System.Math.Abs(up.Z) * half.Y) + (System.Math.Abs(forward.Z) * half.Z));
        var min = centre - reach;
        var max = centre + reach;
        var width = (float)System.Math.Max(max.X - min.X, max.Z - min.Z) + (float)(2.0 * QueryMargin);
        var capacity = _world.MaxQueryCandidates(width);
        if (_candidates.Length < capacity)
        {
            _candidates = new int[capacity];
        }

        var count = _world.QueryBox(
            (float)(min.X - QueryMargin),
            float.MinValue,
            (float)(min.Z - QueryMargin),
            (float)(max.X + QueryMargin),
            float.MaxValue,
            (float)(max.Z + QueryMargin),
            _candidates);
        if (count < 0)
        {
            throw new InvalidOperationException("The box query's candidates did not fit the buffer its width sizes.");
        }

        var deepest = 0.0;
        for (var i = 0; i < count; i++)
        {
            Triangle(_candidates[i], out var a, out var b, out var c);
            if (System.Math.Max(System.Math.Max(a.Y, b.Y), c.Y) < min.Y || System.Math.Min(System.Math.Min(a.Y, b.Y), c.Y) > max.Y)
            {
                continue;
            }

            deepest = System.Math.Max(deepest, BoxTriangle(centre, axes, half, a, b, c));
        }

        return deepest;
    }

    /// <summary>
    /// The separating-axis penetration depth of the oriented box and the triangle: the least overlap over the
    /// triangle's normal, the box's three axes and each product of a triangle edge and a box axis; 0 when an axis
    /// separates them. Each axis is normalised by division, so an axis-aligned axis stays exact.
    /// </summary>
    public static double BoxTriangle(D3 centre, D3[] axes, D3 half, D3 a, D3 b, D3 c)
    {
        ArgumentNullException.ThrowIfNull(axes);
        var least = double.PositiveInfinity;
        var normal = D3.Cross(b - a, c - a);
        if (D3.Length(normal) > 0.0 && !Overlap(D3.Normalised(normal), centre, axes, half, a, b, c, ref least))
        {
            return 0.0;
        }

        foreach (var axis in axes)
        {
            if (!Overlap(axis, centre, axes, half, a, b, c, ref least))
            {
                return 0.0;
            }
        }

        D3[] edges = [b - a, c - b, a - c];
        foreach (var edge in edges)
        {
            var edgeLength = D3.Length(edge);
            foreach (var axis in axes)
            {
                var cross = D3.Cross(edge, axis);
                if (D3.Length(cross) <= ParallelTolerance * edgeLength)
                {
                    continue;
                }

                if (!Overlap(D3.Normalised(cross), centre, axes, half, a, b, c, ref least))
                {
                    return 0.0;
                }
            }
        }

        return double.IsPositiveInfinity(least) ? 0.0 : least;
    }

    /// <summary>False when <paramref name="axis"/> separates the box and the triangle; otherwise lowers <paramref name="least"/> to their overlap on it.</summary>
    private static bool Overlap(D3 axis, D3 centre, D3[] axes, D3 half, D3 a, D3 b, D3 c, ref double least)
    {
        var middle = D3.Dot(centre, axis);
        var radius = (half.X * System.Math.Abs(D3.Dot(axes[0], axis))) + (half.Y * System.Math.Abs(D3.Dot(axes[1], axis))) + (half.Z * System.Math.Abs(D3.Dot(axes[2], axis)));
        double da = D3.Dot(a, axis), db = D3.Dot(b, axis), dc = D3.Dot(c, axis);
        var low = System.Math.Min(System.Math.Min(da, db), dc);
        var high = System.Math.Max(System.Math.Max(da, db), dc);
        var overlap = System.Math.Min(middle + radius - low, high - (middle - radius));
        if (overlap <= 0.0)
        {
            return false;
        }

        least = System.Math.Min(least, overlap);
        return true;
    }

    /// <summary>The distance along the unit <paramref name="direction"/> from <paramref name="origin"/> to triangle <paramref name="id"/>'s plane, or null when the ray runs along it.</summary>
    private double? PlaneDistance(D3 origin, D3 direction, int id)
    {
        Triangle(id, out var a, out var b, out var c);
        var normal = D3.Cross(b - a, c - a);
        var along = D3.Dot(normal, direction);
        if (along == 0.0)
        {
            return null;
        }

        return D3.Dot(normal, a - origin) / along;
    }

    /// <summary>Triangle <paramref name="id"/>'s vertices: a heightfield triangle's generated, a kept mesh triangle's stored.</summary>
    private void Triangle(int id, out D3 a, out D3 b, out D3 c)
    {
        if (id < _world.HeightfieldTriangleCount)
        {
            _world.Heightfield.GetTriangle(id, out var va, out var vb, out var vc);
            (a, b, c) = (D3.Of(va), D3.Of(vb), D3.Of(vc));
            return;
        }

        if (!_world.Meshes.TryGetMeshTriangle(id, out var triangle))
        {
            throw new InvalidOperationException($"A query returned triangle {id}, which the world does not keep.");
        }

        (a, b, c) = (D3.Of(triangle.A), D3.Of(triangle.B), D3.Of(triangle.C));
    }
}
