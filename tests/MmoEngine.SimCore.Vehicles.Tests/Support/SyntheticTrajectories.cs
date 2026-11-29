using System.Buffers.Binary;
using System.IO.Hashing;

namespace MmoEngine.SimCore.Vehicles.Tests.Support;

/// <summary>
/// Sequences of canonical version 2 states built from given positions, velocities, orientations and wheel
/// contacts, for the engine-free oracle tests of the checks (tasks.md T012, T049 to T055): no engine and
/// no world steps them, so a test sets exactly the trajectory a clause of a scenario is decided on.
/// </summary>
/// <remarks>
/// <para>
/// A trajectory is a list of <see cref="VehicleFrame"/>s: frame 0 is the initial (loaded) state at
/// <c>initialStep</c>, and frame k the committed state of step <c>initialStep + k</c>. Each frame is
/// written by <see cref="VehicleStates.Encode(uint, VehicleFrame)"/>, so its version 1 part has no
/// character, and each step's record is written in layout 2 with both hashes
/// (contracts/vehicle-formats.md#step-record-version-2). Values are written as given, never checked or
/// canonicalised, so a test can also build a state the core must refuse.
/// </para>
/// <para>
/// The orientation helpers compute in double and round once to float. A vehicle's forward axis is its
/// local +Z and its up axis local +Y (data-model.md, Conventions), so <see cref="Heading"/> 0 faces +Z and
/// 90 faces +X.
/// </para>
/// </remarks>
public static class SyntheticTrajectories
{
    /// <summary>The identity orientation (x, y, z, w) = (0, 0, 0, 1): upright, facing +Z.</summary>
    public static (float X, float Y, float Z, float W) Identity => (0f, 0f, 0f, 1f);

    /// <summary>
    /// A trajectory of <paramref name="frames"/> at <paramref name="stepHz"/>: frame 0 the initial state at
    /// <paramref name="initialStep"/>, frame k the committed state of step <paramref name="initialStep"/> + k.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The rate is outside [20, 60] Hz, or there are fewer than two frames.</exception>
    public static SyntheticTrajectory Build(int stepHz, uint initialStep, IReadOnlyList<VehicleFrame> frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        ArgumentOutOfRangeException.ThrowIfLessThan(stepHz, 20);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(stepHz, 60);
        ArgumentOutOfRangeException.ThrowIfLessThan(frames.Count, 2, nameof(frames));
        var initial = VehicleStates.Encode(initialStep, frames[0]);
        var steps = new SyntheticStep[frames.Count - 1];
        for (var k = 1; k < frames.Count; k++)
        {
            var step = checked(initialStep + (uint)k);
            var state = VehicleStates.Encode(step, frames[k]);
            steps[k - 1] = new SyntheticStep(step, state, VehicleStates.Hash(state), VehicleStates.V1PartHash(state));
        }

        return new SyntheticTrajectory(stepHz, initialStep, initial, steps);
    }

    /// <summary>
    /// A trajectory of <paramref name="stepCount"/> steps after the initial state, with the vehicles
    /// <paramref name="vehiclesAt"/> gives for each frame index (0 the initial state, k step
    /// <paramref name="initialStep"/> + k) and no vehicle event.
    /// </summary>
    public static SyntheticTrajectory Build(
        int stepHz,
        int stepCount,
        Func<int, IReadOnlyList<VehicleRecord>> vehiclesAt,
        uint initialStep = 0)
    {
        ArgumentNullException.ThrowIfNull(vehiclesAt);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stepCount);
        var frames = new VehicleFrame[stepCount + 1];
        for (var k = 0; k <= stepCount; k++)
        {
            frames[k] = new VehicleFrame(vehiclesAt(k));
        }

        return Build(stepHz, initialStep, frames);
    }

    /// <summary>One vehicle's trajectory: <see cref="Build(int, int, Func{int, IReadOnlyList{VehicleRecord}}, uint)"/> with one vehicle per frame.</summary>
    public static SyntheticTrajectory Build(int stepHz, int stepCount, Func<int, VehicleRecord> vehicleAt, uint initialStep = 0)
    {
        ArgumentNullException.ThrowIfNull(vehicleAt);
        return Build(stepHz, stepCount, k => [vehicleAt(k)], initialStep);
    }

    /// <summary>
    /// The rotation by <paramref name="degrees"/> about the axis (<paramref name="axisX"/>,
    /// <paramref name="axisY"/>, <paramref name="axisZ"/>), normalised, as (x, y, z, w) = (sin(θ/2)·axis,
    /// cos(θ/2)), computed in double; −0 components are written as +0.
    /// </summary>
    /// <exception cref="ArgumentException">The axis has length 0.</exception>
    public static (float X, float Y, float Z, float W) AxisAngle(double axisX, double axisY, double axisZ, double degrees)
    {
        var length = System.Math.Sqrt((axisX * axisX) + (axisY * axisY) + (axisZ * axisZ));
        if (length == 0.0)
        {
            throw new ArgumentException("The rotation axis has length 0.", nameof(axisX));
        }

        var half = degrees * System.Math.PI / 360.0;
        var sin = System.Math.Sin(half) / length;
        return Canonical(axisX * sin, axisY * sin, axisZ * sin, System.Math.Cos(half));
    }

    /// <summary>The yaw about +Y by <paramref name="degrees"/>: 0 faces +Z, 90 faces +X.</summary>
    public static (float X, float Y, float Z, float W) Heading(double degrees) => AxisAngle(0.0, 1.0, 0.0, degrees);

    /// <summary>
    /// The Hamilton product <paramref name="a"/>·<paramref name="b"/> (rotate by <paramref name="b"/>, then by
    /// <paramref name="a"/>), computed in double from the floats' values.
    /// </summary>
    public static (float X, float Y, float Z, float W) Multiply((float X, float Y, float Z, float W) a, (float X, float Y, float Z, float W) b)
    {
        double ax = a.X, ay = a.Y, az = a.Z, aw = a.W, bx = b.X, by = b.Y, bz = b.Z, bw = b.W;
        return Canonical(
            (aw * bx) + (ax * bw) + (ay * bz) - (az * by),
            (aw * by) - (ax * bz) + (ay * bw) + (az * bx),
            (aw * bz) + (ax * by) - (ay * bx) + (az * bw),
            (aw * bw) - (ax * bx) - (ay * by) - (az * bz));
    }

    /// <summary>The angle in degrees between the vehicle's up axis (local +Y rotated by <paramref name="orientation"/>) and world up, in double.</summary>
    public static double TiltDegrees((float X, float Y, float Z, float W) orientation)
    {
        double x = orientation.X, y = orientation.Y, z = orientation.Z, w = orientation.W;
        var n = (x * x) + (y * y) + (z * z) + (w * w);
        var upY = 1.0 - (2.0 * ((x * x) + (z * z)) / n);
        return System.Math.Acos(System.Math.Clamp(upY, -1.0, 1.0)) * 180.0 / System.Math.PI;
    }

    /// <summary>Four wheels with the same <paramref name="contact"/> (0 or 1), <paramref name="compression"/> and spin, steering 0.</summary>
    public static IReadOnlyList<WheelRecord> Wheels(byte contact = 1, float compression = 0f, float spin = 0f) =>
        [
            new WheelRecord { Contact = contact, Compression = compression, Spin = spin },
            new WheelRecord { Contact = contact, Compression = compression, Spin = spin },
            new WheelRecord { Contact = contact, Compression = compression, Spin = spin },
            new WheelRecord { Contact = contact, Compression = compression, Spin = spin },
        ];

    /// <summary>
    /// Four wheels in the record's order (front left, front right, rear left, rear right) with the given
    /// contacts, each wheel in contact at <paramref name="compression"/> and each other one at 0, steering 0.
    /// </summary>
    public static IReadOnlyList<WheelRecord> Wheels(bool frontLeft, bool frontRight, bool rearLeft, bool rearRight, float compression = 0f) =>
        [
            Wheel(frontLeft, compression),
            Wheel(frontRight, compression),
            Wheel(rearLeft, compression),
            Wheel(rearRight, compression),
        ];

    private static WheelRecord Wheel(bool contact, float compression) =>
        contact ? new WheelRecord { Contact = 1, Compression = compression } : new WheelRecord();

    private static (float X, float Y, float Z, float W) Canonical(double x, double y, double z, double w) =>
        ((float)(x + 0.0), (float)(y + 0.0), (float)(z + 0.0), (float)(w + 0.0));
}

/// <summary>
/// A built trajectory: its rate, the initial state at <see cref="InitialStep"/> and one
/// <see cref="SyntheticStep"/> per step after it, in order.
/// </summary>
public sealed record SyntheticTrajectory(int StepHz, uint InitialStep, byte[] InitialState, IReadOnlyList<SyntheticStep> Steps)
{
    /// <summary>Every step's state, in order.</summary>
    public IReadOnlyList<byte[]> States => [.. Steps.Select(s => s.State)];

    /// <summary>Every step's full state hash, in order: what a stream's expected hashes would hold.</summary>
    public IReadOnlyList<ulong> ExpectedHashes => [.. Steps.Select(s => s.Hash)];

    /// <summary>Every step's record in layout 2, back to back, as a version 2 stream's <c>.records</c> file holds them.</summary>
    public byte[] Records
    {
        get
        {
            var records = new byte[Steps.Sum(s => VehicleStates.RecordOverheadLength + s.State.Length)];
            var offset = 0;
            foreach (var step in Steps)
            {
                offset += VehicleStates.WriteRecord(step, records.AsSpan(offset));
            }

            return records;
        }
    }

    /// <summary>The initial state and then every step's state, decoded.</summary>
    public IReadOnlyList<VehicleStateRecord> Decoded =>
        [VehicleStates.Decode(InitialState), .. Steps.Select(s => VehicleStates.Decode(s.State))];
}

/// <summary>One step of a <see cref="SyntheticTrajectory"/>: its number, its state and the state's full and version 1 part hashes.</summary>
public sealed record SyntheticStep(uint Step, byte[] State, ulong Hash, ulong V1PartHash);

/// <summary>
/// The vehicle part of one canonical version 2 state: the vehicles in the order given (the core writes
/// them in ascending ID) and the two vehicle event lists.
/// </summary>
public sealed record VehicleFrame(
    IReadOnlyList<VehicleRecord> Vehicles,
    IReadOnlyList<VehicleContactRecord>? Contacts = null,
    IReadOnlyList<VehicleRejectionRecord>? Rejections = null)
{
    /// <summary>The vehicle contact events; empty when none was given.</summary>
    public IReadOnlyList<VehicleContactRecord> ContactEvents => Contacts ?? [];

    /// <summary>The vehicle input-rejection events; empty when none was given.</summary>
    public IReadOnlyList<VehicleRejectionRecord> RejectionEvents => Rejections ?? [];
}

/// <summary>
/// A vehicle record of contracts/vehicle-formats.md#vehicle-record-112-bytes. The defaults are vehicle 1
/// at the origin, upright (the identity orientation), at rest, four wheels with no contact, and
/// <c>lastSequence</c> 0.
/// </summary>
public sealed record VehicleRecord
{
    /// <summary>The vehicle ID, [1, 65535].</summary>
    public uint Id { get; init; } = 1;

    /// <summary>The centre of mass, world frame.</summary>
    public (float X, float Y, float Z) Position { get; init; }

    /// <summary>The orientation (x, y, z, w).</summary>
    public (float X, float Y, float Z, float W) Orientation { get; init; } = SyntheticTrajectories.Identity;

    /// <summary>The linear velocity in m/s, world frame.</summary>
    public (float X, float Y, float Z) LinearVelocity { get; init; }

    /// <summary>The angular velocity in rad/s, world frame.</summary>
    public (float X, float Y, float Z) AngularVelocity { get; init; }

    /// <summary>The four wheels: front left, front right, rear left, rear right.</summary>
    public IReadOnlyList<WheelRecord> Wheels { get; init; } = SyntheticTrajectories.Wheels(contact: 0);

    /// <summary>The sequence of the last applied command.</summary>
    public uint LastSequence { get; init; }
}

/// <summary>A wheel of a <see cref="VehicleRecord"/> (13 bytes). The defaults are all 0: no contact.</summary>
public sealed record WheelRecord
{
    /// <summary>The steering angle in radians.</summary>
    public float SteeringAngle { get; init; }

    /// <summary>The spin in rad/s.</summary>
    public float Spin { get; init; }

    /// <summary>The suspension compression in metres.</summary>
    public float Compression { get; init; }

    /// <summary>1 when the wheel's ray hit, else 0.</summary>
    public byte Contact { get; init; }
}

/// <summary>A vehicle contact event (8 bytes): the pair's lower and higher vehicle ID.</summary>
public readonly record struct VehicleContactRecord(uint LowerId, uint HigherId);

/// <summary>A vehicle input-rejection event (5 bytes): the vehicle ID and 015's <c>InputRejection</c> code.</summary>
public readonly record struct VehicleRejectionRecord(uint VehicleId, byte Reason);

/// <summary>
/// A canonical version 2 state read by <see cref="VehicleStates.Decode"/>: its step, the version 1 part's
/// length and character count, and the vehicle part.
/// </summary>
public sealed record VehicleStateRecord(
    uint Step,
    int V1PartLength,
    int CharacterCount,
    IReadOnlyList<VehicleRecord> Vehicles,
    IReadOnlyList<VehicleContactRecord> Contacts,
    IReadOnlyList<VehicleRejectionRecord> Rejections);

/// <summary>
/// Canonical version 2 states (contracts/vehicle-formats.md#canonical-state-version-2), written and read
/// with <see cref="BinaryPrimitives"/> at the contract's offsets, independent of the core's
/// <c>StateSerializer</c>, so a test reads a run's states through a second, separate reading of the
/// contract. <see cref="Encode(uint, VehicleFrame)"/> checks no value; <see cref="Decode"/> checks only the
/// structure (every count and record inside the state, no byte left over).
/// </summary>
public static class VehicleStates
{
    /// <summary>A vehicle record's length.</summary>
    public const int VehicleLength = 112;

    /// <summary>A wheel's length inside the vehicle record.</summary>
    public const int WheelLength = 13;

    /// <summary>A vehicle contact event's length.</summary>
    public const int ContactLength = 8;

    /// <summary>A vehicle input-rejection event's length.</summary>
    public const int RejectionLength = 5;

    /// <summary>A layout 2 step record's bytes besides the state: <c>u32 step | u32 stateLength | … | u64 hash | u64 v1PartHash</c>.</summary>
    public const int RecordOverheadLength = 24;

    /// <summary>The version 1 part with no character, projectile or event: the 12-byte header and six zero <c>u16</c> counts.</summary>
    public const int EmptyV1PartLength = 24;

    /// <summary>The offset of <c>id</c> in a vehicle record.</summary>
    public const int IdOffset = 0;

    /// <summary>The offset of <c>position.x</c> in a vehicle record.</summary>
    public const int PositionOffset = 4;

    /// <summary>The offset of <c>orientation.x</c> in a vehicle record.</summary>
    public const int OrientationOffset = 16;

    /// <summary>The offset of <c>linearVelocity.x</c> in a vehicle record.</summary>
    public const int LinearVelocityOffset = 32;

    /// <summary>The offset of <c>angularVelocity.x</c> in a vehicle record.</summary>
    public const int AngularVelocityOffset = 44;

    /// <summary>The offset of <c>wheels[0]</c> in a vehicle record.</summary>
    public const int WheelsOffset = 56;

    /// <summary>The offset of <c>lastSequence</c> in a vehicle record.</summary>
    public const int LastSequenceOffset = 108;

    private const int V1HeaderLength = 12;
    private const int CharacterFixedLength = 52;
    private const int WeaponLength = 30;
    private const int ProjectileLength = 49;
    private const int ShotLength = 25;
    private const int HitLength = 26;
    private const int SmallEventLength = 5;

    /// <summary>015's six event lists in layout order, each with its record length.</summary>
    private static readonly (string Name, int Length)[] V1EventLists =
    [
        ("events.shots", ShotLength),
        ("events.hits", HitLength),
        ("events.expiries", SmallEventLength),
        ("events.inputRejections", SmallEventLength),
        ("events.fireBlocks", SmallEventLength),
        ("events.movementOutcomes", SmallEventLength),
    ];

    /// <summary>The version 1 part of a state at <paramref name="step"/> with no character, projectile or event, <c>nextProjectileId</c> 1.</summary>
    public static byte[] EmptyV1Part(uint step)
    {
        var part = new byte[EmptyV1PartLength];
        BinaryPrimitives.WriteUInt32LittleEndian(part, step);
        BinaryPrimitives.WriteUInt32LittleEndian(part.AsSpan(8), 1u);
        return part;
    }

    /// <summary>A state at <paramref name="step"/>: <see cref="EmptyV1Part"/> then <paramref name="frame"/>'s vehicle part.</summary>
    public static byte[] Encode(uint step, VehicleFrame frame) => Encode(EmptyV1Part(step), frame);

    /// <summary><paramref name="v1Part"/> as given, then <paramref name="frame"/>'s vehicle part.</summary>
    public static byte[] Encode(ReadOnlySpan<byte> v1Part, VehicleFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var vehicles = frame.Vehicles;
        var contacts = frame.ContactEvents;
        var rejections = frame.RejectionEvents;
        var state = new byte[v1Part.Length + 6 + (VehicleLength * vehicles.Count) + (ContactLength * contacts.Count) + (RejectionLength * rejections.Count)];
        var span = state.AsSpan();
        v1Part.CopyTo(span);
        var offset = v1Part.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], checked((ushort)vehicles.Count));
        offset += 2;
        foreach (var vehicle in vehicles)
        {
            WriteVehicle(span.Slice(offset, VehicleLength), vehicle);
            offset += VehicleLength;
        }

        BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], checked((ushort)contacts.Count));
        offset += 2;
        foreach (var contact in contacts)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(span[offset..], contact.LowerId);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(offset + 4)..], contact.HigherId);
            offset += ContactLength;
        }

        BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], checked((ushort)rejections.Count));
        offset += 2;
        foreach (var rejection in rejections)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(span[offset..], rejection.VehicleId);
            span[offset + 4] = rejection.Reason;
            offset += RejectionLength;
        }

        return state;
    }

    /// <summary>
    /// The length P of a state's version 1 part (015's contracts/state-serialization.md#layout): the header,
    /// each character (52 + 30·its <c>weaponCount</c>), each projectile, and the six event lists.
    /// </summary>
    /// <exception cref="ArgumentException">A count or record runs past the end of the state.</exception>
    public static int V1PartLength(ReadOnlySpan<byte> state)
    {
        Require(state, 0, V1HeaderLength, "header");
        var characters = BinaryPrimitives.ReadUInt16LittleEndian(state[4..]);
        var projectiles = BinaryPrimitives.ReadUInt16LittleEndian(state[6..]);
        var offset = V1HeaderLength;
        for (var i = 0; i < characters; i++)
        {
            Require(state, offset, CharacterFixedLength, $"characters[{i}]");
            var length = CharacterFixedLength + (WeaponLength * state[offset + 51]);
            Require(state, offset, length, $"characters[{i}].weapons");
            offset += length;
        }

        Require(state, offset, ProjectileLength * projectiles, "projectiles");
        offset += ProjectileLength * projectiles;
        foreach (var (name, length) in V1EventLists)
        {
            Require(state, offset, 2, $"{name}.count");
            var count = BinaryPrimitives.ReadUInt16LittleEndian(state[offset..]);
            offset += 2;
            Require(state, offset, length * count, name);
            offset += length * count;
        }

        return offset;
    }

    /// <summary>Reads a canonical version 2 state's step, its version 1 part's length and character count, and its vehicle part.</summary>
    /// <exception cref="ArgumentException">A count or record runs past the end, or bytes are left after the last list.</exception>
    public static VehicleStateRecord Decode(ReadOnlySpan<byte> state)
    {
        var offset = V1PartLength(state);
        var v1PartLength = offset;
        Require(state, offset, 2, "vehicleCount");
        var vehicleCount = BinaryPrimitives.ReadUInt16LittleEndian(state[offset..]);
        offset += 2;
        Require(state, offset, VehicleLength * vehicleCount, "vehicles");
        var vehicles = new VehicleRecord[vehicleCount];
        for (var v = 0; v < vehicleCount; v++)
        {
            vehicles[v] = ReadVehicle(state.Slice(offset, VehicleLength));
            offset += VehicleLength;
        }

        Require(state, offset, 2, "events.vehicleContacts.count");
        var contactCount = BinaryPrimitives.ReadUInt16LittleEndian(state[offset..]);
        offset += 2;
        Require(state, offset, ContactLength * contactCount, "events.vehicleContacts");
        var contacts = new VehicleContactRecord[contactCount];
        for (var k = 0; k < contactCount; k++)
        {
            contacts[k] = new VehicleContactRecord(
                BinaryPrimitives.ReadUInt32LittleEndian(state[offset..]),
                BinaryPrimitives.ReadUInt32LittleEndian(state[(offset + 4)..]));
            offset += ContactLength;
        }

        Require(state, offset, 2, "events.vehicleInputRejections.count");
        var rejectionCount = BinaryPrimitives.ReadUInt16LittleEndian(state[offset..]);
        offset += 2;
        Require(state, offset, RejectionLength * rejectionCount, "events.vehicleInputRejections");
        var rejections = new VehicleRejectionRecord[rejectionCount];
        for (var k = 0; k < rejectionCount; k++)
        {
            rejections[k] = new VehicleRejectionRecord(BinaryPrimitives.ReadUInt32LittleEndian(state[offset..]), state[offset + 4]);
            offset += RejectionLength;
        }

        if (offset != state.Length)
        {
            throw new ArgumentException($"The state is {state.Length} bytes; its last list ends at {offset}.", nameof(state));
        }

        return new VehicleStateRecord(
            BinaryPrimitives.ReadUInt32LittleEndian(state),
            v1PartLength,
            BinaryPrimitives.ReadUInt16LittleEndian(state[4..]),
            vehicles,
            contacts,
            rejections);
    }

    /// <summary>The offset of <c>vehicles[index]</c> in a state whose version 1 part is <paramref name="v1PartLength"/> bytes.</summary>
    public static int VehicleOffset(int v1PartLength, int index) => v1PartLength + 2 + (VehicleLength * index);

    /// <summary>The full state hash: XxHash64 (seed 0) of the whole state.</summary>
    public static ulong Hash(ReadOnlySpan<byte> state) => XxHash64.HashToUInt64(state, 0);

    /// <summary>The version 1 part hash: XxHash64 (seed 0) of the state's first <see cref="V1PartLength"/> bytes.</summary>
    public static ulong V1PartHash(ReadOnlySpan<byte> state) => XxHash64.HashToUInt64(state[..V1PartLength(state)], 0);

    /// <summary>Writes <paramref name="step"/>'s layout 2 record at the start of <paramref name="destination"/> and returns its length.</summary>
    public static int WriteRecord(SyntheticStep step, Span<byte> destination)
    {
        ArgumentNullException.ThrowIfNull(step);
        var length = RecordOverheadLength + step.State.Length;
        var record = destination[..length];
        BinaryPrimitives.WriteUInt32LittleEndian(record, step.Step);
        BinaryPrimitives.WriteUInt32LittleEndian(record[4..], (uint)step.State.Length);
        step.State.CopyTo(record[8..]);
        BinaryPrimitives.WriteUInt64LittleEndian(record[(8 + step.State.Length)..], step.Hash);
        BinaryPrimitives.WriteUInt64LittleEndian(record[(16 + step.State.Length)..], step.V1PartHash);
        return length;
    }

    private static void WriteVehicle(Span<byte> record, VehicleRecord vehicle)
    {
        if (vehicle.Wheels.Count != 4)
        {
            throw new ArgumentException($"Vehicle {vehicle.Id} has {vehicle.Wheels.Count} wheels; a record holds exactly 4.", nameof(vehicle));
        }

        BinaryPrimitives.WriteUInt32LittleEndian(record[IdOffset..], vehicle.Id);
        WriteVector(record[PositionOffset..], vehicle.Position);
        BinaryPrimitives.WriteSingleLittleEndian(record[OrientationOffset..], vehicle.Orientation.X);
        BinaryPrimitives.WriteSingleLittleEndian(record[(OrientationOffset + 4)..], vehicle.Orientation.Y);
        BinaryPrimitives.WriteSingleLittleEndian(record[(OrientationOffset + 8)..], vehicle.Orientation.Z);
        BinaryPrimitives.WriteSingleLittleEndian(record[(OrientationOffset + 12)..], vehicle.Orientation.W);
        WriteVector(record[LinearVelocityOffset..], vehicle.LinearVelocity);
        WriteVector(record[AngularVelocityOffset..], vehicle.AngularVelocity);
        for (var w = 0; w < 4; w++)
        {
            var wheel = record.Slice(WheelsOffset + (WheelLength * w), WheelLength);
            BinaryPrimitives.WriteSingleLittleEndian(wheel, vehicle.Wheels[w].SteeringAngle);
            BinaryPrimitives.WriteSingleLittleEndian(wheel[4..], vehicle.Wheels[w].Spin);
            BinaryPrimitives.WriteSingleLittleEndian(wheel[8..], vehicle.Wheels[w].Compression);
            wheel[12] = vehicle.Wheels[w].Contact;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(record[LastSequenceOffset..], vehicle.LastSequence);
    }

    private static VehicleRecord ReadVehicle(ReadOnlySpan<byte> record)
    {
        var wheels = new WheelRecord[4];
        for (var w = 0; w < 4; w++)
        {
            var wheel = record.Slice(WheelsOffset + (WheelLength * w), WheelLength);
            wheels[w] = new WheelRecord
            {
                SteeringAngle = BinaryPrimitives.ReadSingleLittleEndian(wheel),
                Spin = BinaryPrimitives.ReadSingleLittleEndian(wheel[4..]),
                Compression = BinaryPrimitives.ReadSingleLittleEndian(wheel[8..]),
                Contact = wheel[12],
            };
        }

        return new VehicleRecord
        {
            Id = BinaryPrimitives.ReadUInt32LittleEndian(record[IdOffset..]),
            Position = ReadVector(record[PositionOffset..]),
            Orientation = (
                BinaryPrimitives.ReadSingleLittleEndian(record[OrientationOffset..]),
                BinaryPrimitives.ReadSingleLittleEndian(record[(OrientationOffset + 4)..]),
                BinaryPrimitives.ReadSingleLittleEndian(record[(OrientationOffset + 8)..]),
                BinaryPrimitives.ReadSingleLittleEndian(record[(OrientationOffset + 12)..])),
            LinearVelocity = ReadVector(record[LinearVelocityOffset..]),
            AngularVelocity = ReadVector(record[AngularVelocityOffset..]),
            Wheels = wheels,
            LastSequence = BinaryPrimitives.ReadUInt32LittleEndian(record[LastSequenceOffset..]),
        };
    }

    private static void WriteVector(Span<byte> destination, (float X, float Y, float Z) vector)
    {
        BinaryPrimitives.WriteSingleLittleEndian(destination, vector.X);
        BinaryPrimitives.WriteSingleLittleEndian(destination[4..], vector.Y);
        BinaryPrimitives.WriteSingleLittleEndian(destination[8..], vector.Z);
    }

    private static (float X, float Y, float Z) ReadVector(ReadOnlySpan<byte> source) => (
        BinaryPrimitives.ReadSingleLittleEndian(source),
        BinaryPrimitives.ReadSingleLittleEndian(source[4..]),
        BinaryPrimitives.ReadSingleLittleEndian(source[8..]));

    private static void Require(ReadOnlySpan<byte> state, int offset, int length, string field)
    {
        if ((long)offset + length > state.Length)
        {
            throw new ArgumentException($"state {field} at offset {offset}: {length} bytes run past the state's end at {state.Length}.", nameof(state));
        }
    }
}
