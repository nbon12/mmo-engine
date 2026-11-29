using System;
using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Globalization;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Movement;
using MmoEngine.SimCore.Projectiles;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.Weapons;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Formats;

/// <summary>
/// Canonical state version 2 (016, FR-012, specs/016-vehicle-physics-selection/contracts/vehicle-formats.md#canonical-state-version-2):
/// the version 1 part, byte for byte what 015's version 1 <c>Write</c>
/// writes, then <c>u16 vehicleCount</c>, the 112-byte vehicle records in ascending ID and the two vehicle event
/// lists. A state carries no version of its own: the caller says which it holds.
/// </summary>
public static partial class StateSerializer
{
    /// <summary>A vehicle record, its four wheels included.</summary>
    public const int VehicleLength = 112;

    /// <summary>A wheel record inside the vehicle record.</summary>
    public const int WheelLength = 13;

    /// <summary>The offset of <c>wheels[0]</c> in the vehicle record.</summary>
    public const int VehicleWheelsOffset = 56;

    /// <summary>The offset of <c>lastSequence</c> in the vehicle record.</summary>
    public const int VehicleLastSequenceOffset = 108;

    /// <summary>A vehicle contact event: <c>u32 lowerId</c>, <c>u32 higherId</c>.</summary>
    public const int VehicleContactLength = 8;

    /// <summary><c>vehicleCount</c> and the two vehicle event counts, three <c>u16</c>.</summary>
    public const int VehicleCountsLength = 6;

    /// <summary>The most vehicles a state can hold, the largest <c>vehicles.maxVehicles</c>.</summary>
    public const int MaxVehicleCount = 256;

    /// <summary>The begun contacts one step may list per configured vehicle: the capacity is this × <c>vehicles.maxVehicles</c>.</summary>
    public const int VehicleContactsPerVehicle = 8;

    /// <summary>The largest <c>compression</c> a loaded state's wheel may hold before the configuration is known.</summary>
    private const float MaxLoadedCompression = 8192f;

    /// <summary>
    /// The longest version 2 state for the given maxima (contracts/vehicle-formats.md#maximum-length):
    /// <see cref="MaxLength"/> + 6 + 112·V + 8·(8·V) + 5·V, every vehicle with its 8 begun contacts and one
    /// input rejection.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">An argument is negative.</exception>
    public static int MaxLengthV2(int maxCharacters, int maxProjectiles, int weaponSlots, int maxShotsPerStep, int maxVehicles)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maxVehicles);
        var perVehicle = VehicleLength + (VehicleContactLength * VehicleContactsPerVehicle) + SmallEventLength;
        return checked(MaxLength(maxCharacters, maxProjectiles, weaponSlots, maxShotsPerStep) + VehicleCountsLength + (maxVehicles * perVehicle));
    }

    /// <summary>The vehicle part's length, <c>6 + 112·n + 8·c + 5·r</c>.</summary>
    public static long VehiclePartLength(int vehicles, int contacts, int rejections) =>
        VehicleCountsLength + ((long)vehicles * VehicleLength) + ((long)contacts * VehicleContactLength) + ((long)rejections * SmallEventLength);

    /// <summary>
    /// The length P of a state's version 1 part, read from the state's own counts: the header, each
    /// character's record and its <c>weaponCount</c> weapons, the projectiles and the six event lists. For a
    /// version 1 state it is the state's length; for a version 2 state the vehicle part starts there.
    /// </summary>
    /// <exception cref="ArgumentException">The state ends before its version 1 part does.</exception>
    public static int V1PartLength(ReadOnlySpan<byte> state)
    {
        var offset = EventListsOffset(state);
        offset = SkipList(state, offset, ShotLength);
        offset = SkipList(state, offset, HitLength);
        for (var list = 0; list < 4; list++)
        {
            offset = SkipList(state, offset, SmallEventLength);
        }

        return offset;
    }

    /// <summary>
    /// A loadable copy of a committed state (contracts/vehicle-formats.md#canonicalisation-hashes-and-loading,
    /// research R23): the same bytes with every event count written as 0 and every event record dropped,
    /// version 1's six lists and, for <paramref name="stateVersion"/> 2, the two vehicle lists. Events are
    /// outputs, so the next step from the copy is the same. A state with no event comes back unchanged.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stateVersion"/> is not 1 or 2.</exception>
    /// <exception cref="ArgumentException">The state ends before a part its counts announce.</exception>
    public static byte[] ClearEvents(ReadOnlySpan<byte> state, int stateVersion)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(stateVersion, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(stateVersion, 2);
        var events = EventListsOffset(state);
        var length = events + EventCountsLength;
        var vehicles = 0;
        var p = 0;
        if (stateVersion == 2)
        {
            p = V1PartLength(state);
            Require(state, p, 2);
            vehicles = BinaryPrimitives.ReadUInt16LittleEndian(state[p..]);
            Require(state, p + 2, vehicles * VehicleLength);
            length += 2 + (vehicles * VehicleLength) + 4;
        }

        var cleared = new byte[length];
        state[..events].CopyTo(cleared);
        if (stateVersion == 2)
        {
            state.Slice(p, 2 + (vehicles * VehicleLength)).CopyTo(cleared.AsSpan(events + EventCountsLength));
        }

        return cleared;
    }

    /// <summary>
    /// Stage 6 of a world with vehicles (016): 015's version 1 <c>Write</c>'s
    /// version 1 part, then the vehicle part, canonicalising and checking every float of the whole state in
    /// layout order: a NaN or infinity stops the write with <see cref="StepFaultCode.NonFinite"/> naming the
    /// field (a wheel field's element is the vehicle index × 4 + the wheel), and −0 is written as +0 and rewritten
    /// in the source vehicle. On success <paramref name="length"/> is the state's length and
    /// <paramref name="v1PartLength"/> its version 1 part's, P; after a fault both are 0. It allocates nothing.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A list is longer than a <c>u16</c> count holds, or the version 1 writer's.</exception>
    /// <exception cref="ArgumentException">The destination is shorter than the state, or the version 1 writer's.</exception>
    public static StepFault Write(
        uint step,
        uint nextProjectileId,
        int weaponSlots,
        Span<CharacterState> characters,
        ReadOnlySpan<WeaponState> weapons,
        Span<Projectile> projectiles,
        Span<ShotEvent> shots,
        Span<ProjectileHit> hits,
        ReadOnlySpan<ExpiryEvent> expiries,
        ReadOnlySpan<InputRejectionEvent> inputRejections,
        ReadOnlySpan<FireBlockEvent> fireBlocks,
        ReadOnlySpan<MovementOutcomeEvent> movementOutcomes,
        Span<VehicleState> vehicles,
        ReadOnlySpan<VehicleContactEvent> vehicleContacts,
        ReadOnlySpan<VehicleInputRejectionEvent> vehicleInputRejections,
        Span<byte> destination,
        out int length,
        out int v1PartLength)
    {
        RequireCount(vehicles.Length, nameof(vehicles));
        RequireCount(vehicleContacts.Length, nameof(vehicleContacts));
        RequireCount(vehicleInputRejections.Length, nameof(vehicleInputRejections));
        var v1Length = Length(
            characters.Length,
            weaponSlots,
            projectiles.Length,
            shots.Length,
            hits.Length,
            expiries.Length,
            inputRejections.Length,
            fireBlocks.Length,
            movementOutcomes.Length);
        if (destination.Length < v1Length + VehiclePartLength(vehicles.Length, vehicleContacts.Length, vehicleInputRejections.Length))
        {
            throw new ArgumentException("The destination is shorter than the state.", nameof(destination));
        }

        length = 0;
        v1PartLength = 0;
        var fault = Write(step, nextProjectileId, weaponSlots, characters, weapons, projectiles, shots, hits, expiries, inputRejections, fireBlocks, movementOutcomes, destination, out var p);
        if (fault.Code != StepFaultCode.None)
        {
            return fault;
        }

        var offset = p;
        BinaryPrimitives.WriteUInt16LittleEndian(destination[offset..], (ushort)vehicles.Length);
        offset += 2;
        for (var v = 0; v < vehicles.Length; v++)
        {
            ref var vehicle = ref vehicles[v];
            var record = destination.Slice(offset, VehicleLength);
            var (bad, element) = WriteVehicle(record, ref vehicle, v);
            if (bad != NoFault)
            {
                return new StepFault(StepFaultCode.NonFinite, bad, element);
            }

            offset += VehicleLength;
        }

        BinaryPrimitives.WriteUInt16LittleEndian(destination[offset..], (ushort)vehicleContacts.Length);
        offset += 2;
        foreach (ref readonly var contact in vehicleContacts)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(destination[offset..], contact.LowerId);
            BinaryPrimitives.WriteUInt32LittleEndian(destination[(offset + 4)..], contact.HigherId);
            offset += VehicleContactLength;
        }

        BinaryPrimitives.WriteUInt16LittleEndian(destination[offset..], (ushort)vehicleInputRejections.Length);
        offset += 2;
        foreach (ref readonly var rejection in vehicleInputRejections)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(destination[offset..], rejection.VehicleId);
            destination[offset + 4] = (byte)rejection.Reason;
            offset += SmallEventLength;
        }

        length = offset;
        v1PartLength = p;
        return default;
    }

    /// <summary>
    /// Reads a version 2 state being loaded (<c>SimWorld.Reset</c> for a world with vehicles, or a version 2
    /// stream's initial state): <see cref="ReadLoaded(ReadOnlySpan{byte}, in StateErrorContext)"/>'s checks on the
    /// version 1 part, then the vehicle part's byte-only checks of
    /// contracts/vehicle-formats.md#canonicalisation-hashes-and-loading in layout order: <c>vehicleCount</c> at
    /// most 256; every record and count present and no byte left after the last list; IDs in [1, 65535] and
    /// strictly ascending; every float finite and none −0; positions within ±8192 m, |q|² in [0.998, 1.002],
    /// <c>contact</c> 0 or 1, <c>compression</c> in [0, 8192]; and both vehicle event counts 0.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stateVersion"/> is not 1 or 2.</exception>
    /// <exception cref="CoreFormatException">The bytes break a byte-only rule.</exception>
    public static StateSnapshot ReadLoaded(ReadOnlySpan<byte> state, in StateErrorContext context, int stateVersion)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(stateVersion, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(stateVersion, 2);
        var reader = new Reader(state, context, loaded: true, stateVersion);
        return reader.Read();
    }

    /// <summary>
    /// Reads a committed state of <paramref name="stateVersion"/>, as <see cref="ReadCommitted(ReadOnlySpan{byte})"/>
    /// does for version 1, decoding the vehicle event lists of a version 2 state too.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stateVersion"/> is not 1 or 2.</exception>
    /// <exception cref="CoreFormatException">The bytes break a byte-only rule.</exception>
    internal static StateSnapshot ReadCommitted(ReadOnlySpan<byte> state, int stateVersion)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(stateVersion, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(stateVersion, 2);
        var reader = new Reader(state, StateErrorContext.State, loaded: false, stateVersion);
        return reader.Read();
    }

    /// <summary>The offset of the six event lists: past the header, each character with its weapons, and the projectiles.</summary>
    private static int EventListsOffset(ReadOnlySpan<byte> state)
    {
        Require(state, 0, HeaderLength);
        var characters = BinaryPrimitives.ReadUInt16LittleEndian(state[4..]);
        var projectiles = BinaryPrimitives.ReadUInt16LittleEndian(state[6..]);
        var offset = HeaderLength;
        for (var i = 0; i < characters; i++)
        {
            Require(state, offset, CharacterFixedLength);
            offset += CharacterFixedLength + (WeaponLength * state[offset + 51]);
        }

        offset += ProjectileLength * projectiles;
        Require(state, 0, offset);
        return offset;
    }

    /// <summary>The offset past a list at <paramref name="offset"/>: its <c>u16</c> count and its records.</summary>
    private static int SkipList(ReadOnlySpan<byte> state, int offset, int recordLength)
    {
        Require(state, offset, 2);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(state[offset..]);
        var end = offset + 2 + (recordLength * count);
        Require(state, 0, end);
        return end;
    }

    private static void Require(ReadOnlySpan<byte> state, int offset, int length)
    {
        if (offset < 0 || length < 0 || state.Length - offset < length)
        {
            throw new ArgumentException("The state ends before the part its counts announce.", nameof(state));
        }
    }

    /// <summary>
    /// Writes one vehicle record, canonicalising its floats in layout order and rewriting −0 to +0 in
    /// <paramref name="vehicle"/>. Returns the first non-finite field's ordinal and element index, writing the
    /// record no further, or <see cref="NoFault"/>.
    /// </summary>
    private static (int Ordinal, int Element) WriteVehicle(Span<byte> record, ref VehicleState vehicle, int index)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(record, vehicle.Id);
        var vector = vehicle.Position;
        var bad = WriteVector(record[4..], ref vector, VehiclePositionXField);
        if (bad != NoFault)
        {
            return (bad, index);
        }

        vehicle.Position = vector;
        var orientation = vehicle.Orientation;
        bad = WriteQuat(record[16..], ref orientation);
        if (bad != NoFault)
        {
            return (bad, index);
        }

        vehicle.Orientation = orientation;
        vector = vehicle.LinearVelocity;
        bad = WriteVector(record[32..], ref vector, LinearVelocityXField);
        if (bad != NoFault)
        {
            return (bad, index);
        }

        vehicle.LinearVelocity = vector;
        vector = vehicle.AngularVelocity;
        bad = WriteVector(record[44..], ref vector, AngularVelocityXField);
        if (bad != NoFault)
        {
            return (bad, index);
        }

        vehicle.AngularVelocity = vector;
        var wheels = vehicle.Wheels;
        for (var w = 0; w < VehicleWheels.WheelCount; w++)
        {
            var wheel = wheels[w];
            var wheelRecord = record.Slice(VehicleWheelsOffset + (WheelLength * w), WheelLength);
            var steering = wheel.SteeringAngle;
            var spin = wheel.Spin;
            var compression = wheel.Compression;
            if (!WriteFloat(wheelRecord, ref steering))
            {
                return (SteeringAngleField, (index * VehicleWheels.WheelCount) + w);
            }

            if (!WriteFloat(wheelRecord[4..], ref spin))
            {
                return (SpinField, (index * VehicleWheels.WheelCount) + w);
            }

            if (!WriteFloat(wheelRecord[8..], ref compression))
            {
                return (CompressionField, (index * VehicleWheels.WheelCount) + w);
            }

            wheelRecord[12] = wheel.Contact;
            wheel.SteeringAngle = steering;
            wheel.Spin = spin;
            wheel.Compression = compression;
            wheels[w] = wheel;
        }

        vehicle.Wheels = wheels;
        BinaryPrimitives.WriteUInt32LittleEndian(record[VehicleLastSequenceOffset..], vehicle.LastSequence);
        return (NoFault, 0);
    }

    /// <summary>Writes an orientation's four floats as <see cref="WriteVector"/> writes three. Returns the first non-finite component's ordinal, or <see cref="NoFault"/>.</summary>
    private static int WriteQuat(Span<byte> destination, ref Quat value)
    {
        var x = BitConverter.SingleToUInt32Bits(value.X);
        var y = BitConverter.SingleToUInt32Bits(value.Y);
        var z = BitConverter.SingleToUInt32Bits(value.Z);
        var w = BitConverter.SingleToUInt32Bits(value.W);
        if (IsNonFinite(x))
        {
            return OrientationXField;
        }

        if (IsNonFinite(y))
        {
            return OrientationXField + 1;
        }

        if (IsNonFinite(z))
        {
            return OrientationXField + 2;
        }

        if (IsNonFinite(w))
        {
            return OrientationXField + 3;
        }

        if (x == NegativeZeroBits || y == NegativeZeroBits || z == NegativeZeroBits || w == NegativeZeroBits)
        {
            x = x == NegativeZeroBits ? 0u : x;
            y = y == NegativeZeroBits ? 0u : y;
            z = z == NegativeZeroBits ? 0u : z;
            w = w == NegativeZeroBits ? 0u : w;
            value = new Quat(BitConverter.UInt32BitsToSingle(x), BitConverter.UInt32BitsToSingle(y), BitConverter.UInt32BitsToSingle(z), BitConverter.UInt32BitsToSingle(w));
        }

        BinaryPrimitives.WriteUInt32LittleEndian(destination, x);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[4..], y);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[8..], z);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[12..], w);
        return NoFault;
    }

    /// <summary>Writes one float, −0 as +0 (also in <paramref name="value"/>); false, writing nothing, when it is not finite.</summary>
    private static bool WriteFloat(Span<byte> destination, ref float value)
    {
        var bits = BitConverter.SingleToUInt32Bits(value);
        if (IsNonFinite(bits))
        {
            return false;
        }

        if (bits == NegativeZeroBits)
        {
            bits = 0u;
            value = 0f;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(destination, bits);
        return true;
    }

    /// <summary>A version 2 state's vehicles and vehicle event lists, as the reader decodes them.</summary>
    private readonly record struct VehiclePart(
        ImmutableArray<VehicleState> Vehicles,
        ImmutableArray<VehicleContactEvent> Contacts,
        ImmutableArray<VehicleInputRejectionEvent> Rejections)
    {
        public static VehiclePart Empty => new([], [], []);
    }

    private ref partial struct Reader
    {
        /// <summary>
        /// The vehicle part, from the reader's position after the version 1 part, in layout order
        /// (contracts/vehicle-formats.md#canonicalisation-hashes-and-loading).
        /// </summary>
        private VehiclePart ReadVehiclePart()
        {
            var countOffset = _position;
            var count = U16(VehicleCountField, 0);
            if (count > MaxVehicleCount)
            {
                throw Error(FormatErrorCode.Oversized, VehicleCountField, 0, countOffset, Above(count, MaxVehicleCount));
            }

            var vehicles = ImmutableArray.CreateBuilder<VehicleState>(count);
            for (var v = 0; v < count; v++)
            {
                vehicles.Add(ReadVehicle(v, v == 0 ? 0u : vehicles[v - 1].Id));
            }

            var contacts = ImmutableArray.CreateBuilder<VehicleContactEvent>(Capacity(VehicleContactCountField, VehicleContactLength, out var contactCount));
            for (var k = 0; k < contactCount; k++)
            {
                contacts.Add(new VehicleContactEvent { LowerId = U32(VehicleContactLowerIdField, k), HigherId = U32(VehicleContactHigherIdField, k) });
            }

            var rejections = ImmutableArray.CreateBuilder<VehicleInputRejectionEvent>(Capacity(VehicleInputRejectionCountField, SmallEventLength, out var rejectionCount));
            for (var k = 0; k < rejectionCount; k++)
            {
                rejections.Add(new VehicleInputRejectionEvent
                {
                    VehicleId = U32(VehicleInputRejectionVehicleIdField, k),
                    Reason = (InputRejection)U8(VehicleInputRejectionReasonField, k),
                });
            }

            return new VehiclePart(vehicles.DrainToImmutable(), contacts.DrainToImmutable(), rejections.DrainToImmutable());
        }

        private VehicleState ReadVehicle(int v, uint previousId)
        {
            var idOffset = _position;
            var id = U32(VehicleIdField, v);
            if (!VehicleState.IsValidId(id))
            {
                throw Error(FormatErrorCode.OutOfRange, VehicleIdField, v, idOffset, string.Create(CultureInfo.InvariantCulture, $"id {id} is outside [{VehicleState.MinId}, {VehicleState.MaxId}]"));
            }

            if (v > 0 && id <= previousId)
            {
                throw Error(FormatErrorCode.Inconsistent, VehicleIdField, v, idOffset, string.Create(CultureInfo.InvariantCulture, $"id {id} is not above {previousId}"));
            }

            var position = Vector(VehiclePositionXField, v, ranged: true);
            var orientationOffset = _position;
            var orientation = new Quat(
                Float(OrientationXField, v, ranged: false),
                Float(OrientationXField + 1, v, ranged: false),
                Float(OrientationXField + 2, v, ranged: false),
                Float(OrientationXField + 3, v, ranged: false));
            if (!VehicleState.IsLoadableOrientation(orientation))
            {
                throw Error(
                    FormatErrorCode.OutOfRange,
                    OrientationXField,
                    v,
                    orientationOffset,
                    string.Create(CultureInfo.InvariantCulture, $"|q|² {Quat.LengthSquared(orientation):R} is outside [{VehicleState.MinOrientationLengthSquared:R}, {VehicleState.MaxOrientationLengthSquared:R}]"));
            }

            var linear = Vector(LinearVelocityXField, v, ranged: false);
            var angular = Vector(AngularVelocityXField, v, ranged: false);
            var wheels = default(VehicleWheels);
            for (var w = 0; w < VehicleWheels.WheelCount; w++)
            {
                var element = (v * VehicleWheels.WheelCount) + w;
                var steering = Float(SteeringAngleField, element, ranged: false);
                var spin = Float(SpinField, element, ranged: false);
                var compressionOffset = _position;
                var compression = Float(CompressionField, element, ranged: false);
                if (compression < 0f || compression > MaxLoadedCompression)
                {
                    throw Error(
                        FormatErrorCode.OutOfRange,
                        CompressionField,
                        element,
                        compressionOffset,
                        FormatDetail.OutOfRangeFloat,
                        BitConverter.SingleToUInt32Bits(compression),
                        0u,
                        BitConverter.SingleToUInt32Bits(MaxLoadedCompression));
                }

                var contactOffset = _position;
                var contact = U8(ContactField, element);
                if (contact > WheelState.InContact)
                {
                    throw Error(FormatErrorCode.OutOfRange, ContactField, element, contactOffset, string.Create(CultureInfo.InvariantCulture, $"{contact} is outside [0, 1]"));
                }

                wheels[w] = new WheelState { SteeringAngle = steering, Spin = spin, Compression = compression, Contact = contact };
            }

            return new VehicleState
            {
                Id = id,
                Position = position,
                Orientation = orientation,
                LinearVelocity = linear,
                AngularVelocity = angular,
                Wheels = wheels,
                LastSequence = U32(VehicleLastSequenceField, v),
            };
        }
    }
}
