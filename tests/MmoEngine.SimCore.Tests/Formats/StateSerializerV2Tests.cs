using System.Buffers.Binary;
using System.IO.Hashing;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Hashing;
using MmoEngine.SimCore.Hitboxes;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Movement;
using MmoEngine.SimCore.Projectiles;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.Weapons;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Tests.Formats;

/// <summary>
/// The canonical state, serialisation version 2 (FR-012,
/// specs/016-vehicle-physics-selection/contracts/vehicle-formats.md#canonical-state-version-2): the version 1
/// part, byte for byte what version 1 writes for the same characters, weapons and projectiles, then
/// <c>u16 vehicleCount</c>, the 112-byte vehicle records in ascending ID and the two vehicle event lists. Its
/// length is <c>P + 6 + 112·n + 8·c + 5·r</c>; its full hash covers every byte and its version 1 part hash
/// the first P; the layout table gains the vehicle rows after 015's 74; the maximum length grows by
/// <c>6 + 112·V + 8·(8·V) + 5·V</c>; and <c>ClearEvents</c> turns a committed state into a loadable one.
/// </summary>
/// <remarks>
/// <para>
/// Every expected byte comes from <see cref="ExpectedState"/>, which writes the version 1 part with
/// <see cref="TestStates.Build"/> and the vehicle part with <see cref="BinaryPrimitives"/> at the contract's
/// offsets, independently of <see cref="StateSerializer"/>, so the core is compared with a second, separate
/// reading of the contract. Every vehicle field of the states here has its own value, so a field written at
/// another offset shows.
/// </para>
/// <para>
/// The core API these tests call (tasks.md T035, T041, T042): <see cref="VehicleState"/> (<c>Id</c>,
/// <c>Position</c>, <c>Orientation</c> as a <see cref="Quat"/>, <c>LinearVelocity</c>,
/// <c>AngularVelocity</c>, <c>Wheels</c> indexed 0 to 3, <c>LastSequence</c>) and <see cref="WheelState"/>
/// (<c>SteeringAngle</c>, <c>Spin</c>, <c>Compression</c>, <c>Contact</c>); the step events
/// <see cref="VehicleContactEvent"/> (<c>LowerId</c>, <c>HigherId</c>) and
/// <see cref="VehicleInputRejectionEvent"/> (<c>VehicleId</c>, <c>Reason</c>); the version 2
/// <c>StateSerializer.Write</c> overload, which takes 015's spans, then the vehicles and the two vehicle event
/// lists, and reports the state's <c>length</c> and its version 1 part's <c>v1PartLength</c>;
/// <c>StateSerializer.V1PartLength(state)</c>, P read from a state's own counts;
/// <c>StateSerializer.ClearEvents(state, stateVersion)</c> (1 or 2, as <c>StateFieldReader.Read</c> takes a
/// state version, since a state carries none); <c>StateSerializer.MaxLengthV2</c>; and
/// <c>CompiledConfig.MaxStateLengthV2(maxVehicles)</c> and <c>MaxStepRecordLengthV2(maxVehicles)</c>. The
/// version 1 part hash is the one hash function every caller uses, <see cref="StateHash.Compute"/>, over the
/// first P bytes.
/// </para>
/// </remarks>
public sealed class StateSerializerV2Tests
{
    /// <summary>A vehicle record.</summary>
    private const int VehicleLength = 112;

    /// <summary>A wheel inside the vehicle record.</summary>
    private const int WheelLength = 13;

    /// <summary>A vehicle contact event: <c>u32 lowerId</c>, <c>u32 higherId</c>.</summary>
    private const int ContactLength = 8;

    /// <summary>A vehicle input-rejection event: <c>u32 vehicleId</c>, <c>u8 reason</c>.</summary>
    private const int RejectionLength = 5;

    /// <summary><c>vehicleCount</c> and the two vehicle event counts, three <c>u16</c>.</summary>
    private const int VehicleCountsLength = 6;

    /// <summary>The wheels of a vehicle: front left, front right, rear left, rear right.</summary>
    private const int WheelCount = 4;

    /// <summary>The offset of <c>wheels[0]</c> in the vehicle record.</summary>
    private const int WheelsOffset = 56;

    /// <summary>The offset of <c>lastSequence</c> in the vehicle record.</summary>
    private const int LastSequenceOffset = 108;

    /// <summary>015's layout rows.</summary>
    private const int Version1RowCount = 74;

    /// <summary>015's 74 rows and the contract's 26 vehicle rows.</summary>
    private const int Version2RowCount = 100;

    /// <summary>The version 1 part of a state with no character, projectile or event: the header and the six counts.</summary>
    private const int EmptyV1PartLength = 24;

    /// <summary>015's <c>MaxStateLength</c> with the placeholders (contracts/state-serialization.md#maximum-length).</summary>
    private const int Version1MaxStateLength = 91_672;

    /// <summary>How much longer than the state the writer's destination is: the world's buffer is the maximum length.</summary>
    private const int Slack = 64;

    private const string NoCharacters = "no-characters";
    private const string WorkedExample = "worked-example";
    private const string EveryList = "characters-projectile-and-every-event";
    private const string NoVehicles = "no-characters-no-vehicles";
    private const string EightVehicles = "eight-vehicles-every-pair";

    /// <summary>
    /// A vehicle with its own value in every field: ID 3, a tilted orientation with |q|² = 1, moving and
    /// turning, front wheels steered, the rear left wheel off the ground.
    /// </summary>
    private static readonly VehicleRow VehicleA = new(
        3,
        (64.5f, 0.85f, 28.25f),
        (0.1f, 0.2f, 0.3f, (float)System.Math.Sqrt(0.86)),
        (1.5f, -2.25f, 3.125f),
        (0.5f, -0.75f, 1.25f),
        [new(0.25f, 10.5f, 0.109f, 1), new(0.2f, 11.5f, 0.1f, 1), new(0f, 12.5f, 0.05f, 0), new(0f, 13.5f, 0.125f, 1)],
        42);

    /// <summary>A second vehicle, ID 9, yawed 45° about +Y, with values unlike <see cref="VehicleA"/>'s.</summary>
    private static readonly VehicleRow VehicleB = new(
        9,
        (70f, 0.875f, 30.5f),
        (0f, 0.38268343f, 0f, 0.9238795f),
        (-4f, 0.125f, 2f),
        (0.0625f, 2.5f, -0.125f),
        [new(-0.3f, -1.5f, 0.2f, 1), new(-0.25f, -2.5f, 0.15f, 1), new(0f, -3.5f, 0.0625f, 1), new(0f, -4.5f, 0.03125f, 0)],
        7);

    /// <summary>A third vehicle, ID 11, upright and at rest at spawn compression.</summary>
    private static readonly VehicleRow VehicleC = new(
        11,
        (80f, 0.851f, 32f),
        (0f, 0f, 0f, 1f),
        (0f, 0f, 0f),
        (0f, 0f, 0f),
        [new(0f, 0f, 0.109f, 1), new(0f, 0f, 0.109f, 1), new(0f, 0f, 0.109f, 1), new(0f, 0f, 0.109f, 1)],
        0);

    /// <summary>The worked example's character: character 1 standing at (0.5, 0, −0.5), grounded, yaw 16384.</summary>
    private static readonly CharacterRecord WorkedExampleCharacter = new() { Id = 1, Position = (0.5f, 0f, -0.5f), AimYaw = 16384 };

    /// <summary>The states the tests write, by name.</summary>
    private static readonly Dictionary<string, V2Case> Cases = new(StringComparer.Ordinal)
    {
        // characterCount 0: the version 1 part is the 12-byte header and six zero counts.
        [NoCharacters] = new(7, [], [], EventRecords.None, [VehicleA, VehicleB], [(3, 9)], [(9, 2)]),

        // The worked example's version 1 part (136 bytes) with two vehicles and both vehicle event lists.
        [WorkedExample] = new(0, [WorkedExampleCharacter], [], EventRecords.None, [VehicleA, VehicleB], [(3, 9)], [(3, 1), (9, 4)]),

        // Two characters, a projectile and one event in each of 015's six lists, with three vehicles.
        [EveryList] = new(
            12,
            [
                TestStates.StandingCharacter(1, 0.5f, 0.5f) with { AimYaw = 16384, AimPitch = -512, LastSequence = 5, ActiveSlot = 1 },
                TestStates.StandingCharacter(4, 4.5f, 0.5f),
            ],
            [TestStates.FlyingProjectile with { LaunchStep = 12 }],
            new EventRecords
            {
                Shots = [new ShotRecord(1, 0, 3, 1, (0.6f, -0.8f, 0.25f))],
                Hits = [new HitRecord(1, 2, 4, 1, (1.5f, 2.25f, -3.5f), 0.5f)],
                Expiries = [new SmallEventRecord(1, 1)],
                InputRejections = [new SmallEventRecord(4, 2)],
                FireBlocks = [new SmallEventRecord(1, 1)],
                MovementOutcomes = [new SmallEventRecord(4, 1)],
            },
            [VehicleA, VehicleB, VehicleC],
            [(3, 9), (3, 11), (9, 11)],
            [(11, 3)]),

        // A version 2 state with no vehicle: P and the three zero counts.
        [NoVehicles] = new(3, [], [], EventRecords.None, [], [], []),

        // Eight vehicles, all 28 pairs in contact and every vehicle's command rejected.
        [EightVehicles] = new(5, [], [], EventRecords.None, EightVehicleRows(), EveryPair(EightVehicleRows()), EightVehicleRows().Select(v => (VehicleId: v.Id, Reason: (byte)1)).ToArray()),
    };

    /// <summary>Rows of <see cref="StateLengthIsPPlusSixPlusTheRecords"/>.</summary>
    public static TheoryData<string> LengthCases => [NoVehicles, NoCharacters, WorkedExample, EveryList, EightVehicles];

    /// <summary>Rows of the version 1 part tests: characterCount 0, the worked example, and every 015 list.</summary>
    public static TheoryData<string> Version1PartCases => [NoCharacters, WorkedExample, EveryList];

    /// <summary>
    /// Rows of <see cref="FullHashCoversTheWholeState"/>: each changes one value of the <see cref="EveryList"/>
    /// state, a vehicle field or vehicle event (outside the version 1 part) or a character field (inside it).
    /// </summary>
    public static TheoryData<string> HashVariants =>
    [
        "vehicles[0].position.x",
        "vehicles[1].orientation.w",
        "vehicles[1].wheels[3].spin",
        "vehicles[2].wheels[0].contact",
        "vehicles[2].lastSequence",
        "events.vehicleContacts.count",
        "events.vehicleInputRejections[0].reason",
        "characters[0].velocity.x",
    ];

    /// <summary>Rows <c>(maxVehicles, maxStateLength)</c> of <see cref="MaxStateLengthMatchesTheContract"/>, with 015's placeholders.</summary>
    public static TheoryData<int, int> MaxLengthCases => new()
    {
        { 1, 91_859 },
        { 64, 103_262 },
        { 256, 138_014 },
    };

    /// <summary>Rows <c>(case, stateVersion)</c> of <see cref="ClearEventsZeroesEveryEventCountAndDropsTheRecords"/>.</summary>
    public static TheoryData<string, int> ClearEventsCases => new()
    {
        { "v2-every-event-list", 2 },
        { "v2-no-events", 2 },
        { "v1-every-event-list", 1 },
        { "v1-no-events", 1 },
    };

    /// <summary>
    /// The vehicle record (contracts/vehicle-formats.md#vehicle-record-112-bytes): Given two vehicles (IDs 3
    /// and 9) with a distinct value in every field and no character, When the version 2 writer serialises
    /// them, Then each record is 112 bytes, the second starting 112 bytes after the first, with <c>id</c> at 0,
    /// <c>position</c> at 4, <c>orientation</c> (x, y, z, w) at 16, <c>linearVelocity</c> at 32,
    /// <c>angularVelocity</c> at 44, the four wheels at 56 as 4 × 13 bytes (<c>steeringAngle</c> 0,
    /// <c>spin</c> 4, <c>compression</c> 8, <c>contact</c> 12) and <c>lastSequence</c> at 108, every float as
    /// its exact bits; the event counts follow the last record; and the whole state equals the contract's
    /// layout written independently.
    /// </summary>
    [Fact]
    public void VehicleRecordIs112BytesAtTheContractOffsets()
    {
        var state = Cases[NoCharacters];

        var bytes = WriteV2(state, NoCharacters, out var v1PartLength);

        Assert.Equal(EmptyV1PartLength, v1PartLength);
        Assert.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(v1PartLength)));
        var first = v1PartLength + 2;
        for (var v = 0; v < state.Vehicles.Count; v++)
        {
            var row = state.Vehicles[v];
            var label = $"vehicles[{v}] (ID {row.Id})";
            var record = bytes.AsSpan(first + (VehicleLength * v), VehicleLength);
            Assert.True(BinaryPrimitives.ReadUInt32LittleEndian(record) == row.Id, $"{label}.id at offset 0");
            AssertF32(record, 4, row.Position.X, $"{label}.position.x");
            AssertF32(record, 8, row.Position.Y, $"{label}.position.y");
            AssertF32(record, 12, row.Position.Z, $"{label}.position.z");
            AssertF32(record, 16, row.Orientation.X, $"{label}.orientation.x");
            AssertF32(record, 20, row.Orientation.Y, $"{label}.orientation.y");
            AssertF32(record, 24, row.Orientation.Z, $"{label}.orientation.z");
            AssertF32(record, 28, row.Orientation.W, $"{label}.orientation.w");
            AssertF32(record, 32, row.LinearVelocity.X, $"{label}.linearVelocity.x");
            AssertF32(record, 36, row.LinearVelocity.Y, $"{label}.linearVelocity.y");
            AssertF32(record, 40, row.LinearVelocity.Z, $"{label}.linearVelocity.z");
            AssertF32(record, 44, row.AngularVelocity.X, $"{label}.angularVelocity.x");
            AssertF32(record, 48, row.AngularVelocity.Y, $"{label}.angularVelocity.y");
            AssertF32(record, 52, row.AngularVelocity.Z, $"{label}.angularVelocity.z");
            for (var w = 0; w < WheelCount; w++)
            {
                var wheel = row.Wheels[w];
                var at = WheelsOffset + (WheelLength * w);
                AssertF32(record, at, wheel.SteeringAngle, $"{label}.wheels[{w}].steeringAngle");
                AssertF32(record, at + 4, wheel.Spin, $"{label}.wheels[{w}].spin");
                AssertF32(record, at + 8, wheel.Compression, $"{label}.wheels[{w}].compression");
                Assert.True(record[at + 12] == wheel.Contact, $"{label}.wheels[{w}].contact at offset {at + 12} is {record[at + 12]}, expected {wheel.Contact}");
            }

            Assert.True(
                BinaryPrimitives.ReadUInt32LittleEndian(record[LastSequenceOffset..]) == row.LastSequence,
                $"{label}.lastSequence at offset {LastSequenceOffset}");
        }

        // The contact list follows the last record: one contact (3, 9), then one rejection (9, UnknownButtons).
        var events = first + (VehicleLength * state.Vehicles.Count);
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(events)));
        Assert.Equal(3u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(events + 2)));
        Assert.Equal(9u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(events + 6)));
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(events + 2 + ContactLength)));
        Assert.Equal(9u, BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(events + 4 + ContactLength)));
        Assert.Equal((byte)InputRejection.UnknownButtons, bytes[events + 8 + ContactLength]);
        Assert.Equal(events + 4 + ContactLength + RejectionLength, bytes.Length);

        AssertSameBytes(ExpectedState(state), bytes, NoCharacters);
    }

    /// <summary>
    /// <c>stateLength(v2) = P + 6 + 112·n + 8·c + 5·r</c> (contracts/vehicle-formats.md#layout): Given a
    /// state of each row (no vehicle; two vehicles with no character; the worked example's character with two
    /// vehicles; two characters, a projectile and every 015 event list with three vehicles; and eight vehicles
    /// with all 28 pairs in contact and eight rejections), When the version 2 writer serialises it, Then its
    /// length is exactly P (what 015's writer gives for the same characters, weapons, projectiles and events)
    /// + 6 + 112 per vehicle + 8 per contact + 5 per rejection, it reports P as <c>v1PartLength</c>,
    /// <c>V1PartLength</c> reads the same P back from the bytes, and the bytes are the contract's layout.
    /// </summary>
    [Theory]
    [MemberData(nameof(LengthCases))]
    public void StateLengthIsPPlusSixPlusTheRecords(string caseName)
    {
        var state = Cases[caseName];
        var p = WriteV1(state, caseName).Length;
        Assert.Equal(V1Expected(state).Length, p);

        var bytes = WriteV2(state, caseName, out var v1PartLength);

        var expected = p + VehicleCountsLength + (VehicleLength * state.Vehicles.Count)
            + (ContactLength * state.Contacts.Count) + (RejectionLength * state.Rejections.Count);
        Assert.True(
            bytes.Length == expected,
            $"{caseName}: {bytes.Length} bytes; P {p} + 6 + 112·{state.Vehicles.Count} + 8·{state.Contacts.Count} + 5·{state.Rejections.Count} is {expected}");
        Assert.Equal(p, v1PartLength);
        Assert.Equal(p, StateSerializer.V1PartLength(bytes));
        AssertSameBytes(ExpectedState(state), bytes, caseName);
    }

    /// <summary>
    /// The version 1 part (FR-015, contracts/vehicle-formats.md#layout): Given the same characters, weapons,
    /// projectiles and events with vehicles and vehicle events beside them (no character at all; the worked
    /// example's character; two characters, a projectile and one event in each of 015's six lists), When the
    /// version 2 writer and 015's version 1 writer serialise them, Then the version 2 state's first P bytes are
    /// byte for byte the version 1 state, which is the contract's version 1 layout (the worked example's 136
    /// bytes for that row, and a header with <c>characterCount</c> 0 and six zero counts for the first), and
    /// P is the version 1 state's length.
    /// </summary>
    [Theory]
    [MemberData(nameof(Version1PartCases))]
    public void TheVersion1PartIsByteForByteVersion1(string caseName)
    {
        var state = Cases[caseName];
        var version1 = WriteV1(state, caseName);
        AssertSameBytes(V1Expected(state), version1, $"{caseName}, version 1");

        var version2 = WriteV2(state, caseName, out var v1PartLength);

        Assert.Equal(version1.Length, v1PartLength);
        AssertSameBytes(version1, version2.AsSpan(0, v1PartLength).ToArray(), $"{caseName}, the version 2 state's first {v1PartLength} bytes");
        switch (caseName)
        {
            case NoCharacters:
                Assert.Equal(EmptyV1PartLength, v1PartLength);
                Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(version2.AsSpan(4)));
                Assert.Equal(new byte[EmptyV1PartLength - 12], version2.AsSpan(12, EmptyV1PartLength - 12).ToArray());
                break;
            case WorkedExample:
                AssertSameBytes(TestStates.WorkedExample, version2.AsSpan(0, v1PartLength).ToArray(), "the worked example's version 1 part");
                break;
            default:
                break;
        }
    }

    /// <summary>
    /// The version 1 part hash (contracts/vehicle-formats.md#canonicalisation-hashes-and-loading): Given each
    /// row's version 2 state, When its version 1 part hash is taken over the first
    /// <c>StateSerializer.V1PartLength(state)</c> bytes with <see cref="StateHash.Compute"/>, Then it is
    /// <c>XxHash64(seed 0)</c> of the version 1 state for the same characters, weapons and projectiles, which
    /// is that state's own version 1 hash; it differs from the full hash, since the state has vehicles; and
    /// the same characters with other vehicles give the same version 1 part hash.
    /// </summary>
    [Theory]
    [MemberData(nameof(Version1PartCases))]
    public void V1PartHashIsXxHash64OfThePrefix(string caseName)
    {
        var state = Cases[caseName];
        var version1 = V1Expected(state);
        var bytes = WriteV2(state, caseName, out _);

        var p = StateSerializer.V1PartLength(bytes);
        var v1PartHash = StateHash.Compute(bytes.AsSpan(0, p));

        Assert.Equal(version1.Length, p);
        Assert.Equal(XxHash64.HashToUInt64(version1, 0), v1PartHash);
        Assert.Equal(StateHash.Compute(WriteV1(state, caseName)), v1PartHash);
        Assert.NotEqual(StateHash.Compute(bytes), v1PartHash);

        var otherVehicles = state with { Vehicles = [VehicleC], Contacts = [], Rejections = [] };
        var other = WriteV2(otherVehicles, $"{caseName} with other vehicles", out var otherP);
        Assert.Equal(p, otherP);
        Assert.Equal(v1PartHash, StateHash.Compute(other.AsSpan(0, StateSerializer.V1PartLength(other))));
        Assert.NotEqual(StateHash.Compute(bytes), StateHash.Compute(other));
    }

    /// <summary>
    /// The full state hash (contracts/vehicle-formats.md#canonicalisation-hashes-and-loading): Given the
    /// <see cref="EveryList"/> state and a copy with one value changed, When both are written and hashed,
    /// Then each full hash is <c>XxHash64(stateBytes[0, stateLength), seed 0)</c> and the two differ for every
    /// row; a change to a vehicle field or a vehicle event leaves the first P bytes, and so the version 1 part
    /// hash, exactly as they were, while a change to a character changes both hashes.
    /// </summary>
    [Theory]
    [MemberData(nameof(HashVariants))]
    public void FullHashCoversTheWholeState(string variant)
    {
        var baseline = Cases[EveryList];
        var changed = Changed(baseline, variant);
        var baseBytes = WriteV2(baseline, EveryList, out var baseP);

        var bytes = WriteV2(changed, $"{EveryList} with {variant} changed", out var p);

        var baseHash = StateHash.Compute(baseBytes);
        var hash = StateHash.Compute(bytes);
        Assert.Equal(XxHash64.HashToUInt64(baseBytes, 0), baseHash);
        Assert.Equal(XxHash64.HashToUInt64(bytes, 0), hash);
        Assert.True(baseHash != hash, $"{variant}: the full hash {hash:x16} did not change");
        Assert.NotEqual(StateHash.Compute(baseBytes.AsSpan(0, baseP)), baseHash);

        var baseV1Part = StateHash.Compute(baseBytes.AsSpan(0, baseP));
        var v1Part = StateHash.Compute(bytes.AsSpan(0, p));
        if (variant.StartsWith("characters[", StringComparison.Ordinal))
        {
            Assert.True(baseV1Part != v1Part, $"{variant}: the version 1 part hash {v1Part:x16} did not change");
        }
        else
        {
            Assert.Equal(baseP, p);
            AssertSameBytes(baseBytes.AsSpan(0, baseP).ToArray(), bytes.AsSpan(0, p).ToArray(), $"{variant}: the version 1 part");
            Assert.Equal(baseV1Part, v1Part);
        }
    }

    /// <summary>
    /// The layout table (contracts/vehicle-formats.md#field-paths): Given <see cref="StateSerializer.Layout"/>,
    /// Then 015's 74 rows keep their places (ordinal 0 is <c>step</c>, 73 is
    /// <c>events.movementOutcomes[k].flags</c>) and the contract's 26 vehicle rows follow them, in byte order:
    /// <c>vehicleCount</c>; the vehicle record's <c>id</c>, <c>position.x</c> … <c>.z</c>,
    /// <c>orientation.x</c> … <c>.w</c>, <c>linearVelocity.x</c> … <c>.z</c>, <c>angularVelocity.x</c> …
    /// <c>.z</c>; the wheel record's <c>steeringAngle</c>, <c>spin</c>, <c>compression</c> and <c>contact</c>;
    /// the vehicle record's <c>lastSequence</c>; then each vehicle event list's count and record. Each row has
    /// its contract offset in its record, size and type; the vehicle record's rows and four wheels add up to
    /// 112 bytes, a contact to 8 and a rejection to 5. A wheel field's element index is the vehicle index × 4
    /// + the wheel, so <c>FieldPath</c> and <c>TryFindField</c> map <c>vehicles[2].wheels[3].spin</c> to and
    /// from element 11, and a wheel of 4 or more names no field.
    /// </summary>
    [Fact]
    public void LayoutGainsTheVehicleRowsAfter015s74()
    {
        var layout = StateSerializer.Layout;

        Assert.Equal(Version2RowCount, layout.Length);
        for (var i = 0; i < layout.Length; i++)
        {
            Assert.True(layout[i].Ordinal == i, $"row {i} has ordinal {layout[i].Ordinal}");
        }

        Assert.Equal("step", StateSerializer.FieldPath(0, 0));
        Assert.Equal("events.movementOutcomes[2].flags", StateSerializer.FieldPath(Version1RowCount - 1, 2));

        // (ordinal, path at element 1 or for its own index, offset in its record, type), in the contract's order.
        (int Ordinal, string Path, int Offset, StateFieldType Type)[] rows =
        [
            (74, "vehicleCount", 0, StateFieldType.U16),
            (75, "vehicles[1].id", 0, StateFieldType.U32),
            (76, "vehicles[1].position.x", 4, StateFieldType.F32),
            (77, "vehicles[1].position.y", 8, StateFieldType.F32),
            (78, "vehicles[1].position.z", 12, StateFieldType.F32),
            (79, "vehicles[1].orientation.x", 16, StateFieldType.F32),
            (80, "vehicles[1].orientation.y", 20, StateFieldType.F32),
            (81, "vehicles[1].orientation.z", 24, StateFieldType.F32),
            (82, "vehicles[1].orientation.w", 28, StateFieldType.F32),
            (83, "vehicles[1].linearVelocity.x", 32, StateFieldType.F32),
            (84, "vehicles[1].linearVelocity.y", 36, StateFieldType.F32),
            (85, "vehicles[1].linearVelocity.z", 40, StateFieldType.F32),
            (86, "vehicles[1].angularVelocity.x", 44, StateFieldType.F32),
            (87, "vehicles[1].angularVelocity.y", 48, StateFieldType.F32),
            (88, "vehicles[1].angularVelocity.z", 52, StateFieldType.F32),
            (89, "vehicles[0].wheels[1].steeringAngle", 0, StateFieldType.F32),
            (90, "vehicles[0].wheels[1].spin", 4, StateFieldType.F32),
            (91, "vehicles[0].wheels[1].compression", 8, StateFieldType.F32),
            (92, "vehicles[0].wheels[1].contact", 12, StateFieldType.U8),
            (93, "vehicles[1].lastSequence", 108, StateFieldType.U32),
            (94, "events.vehicleContacts.count", 0, StateFieldType.U16),
            (95, "events.vehicleContacts[1].lowerId", 0, StateFieldType.U32),
            (96, "events.vehicleContacts[1].higherId", 4, StateFieldType.U32),
            (97, "events.vehicleInputRejections.count", 0, StateFieldType.U16),
            (98, "events.vehicleInputRejections[1].vehicleId", 0, StateFieldType.U32),
            (99, "events.vehicleInputRejections[1].reason", 4, StateFieldType.U8),
        ];
        Assert.Equal(Version2RowCount - Version1RowCount, rows.Length);
        foreach (var (ordinal, path, offset, type) in rows)
        {
            var field = layout[ordinal];
            Assert.True(field.Offset == offset, $"row {ordinal} ({path}) has offset {field.Offset}, the contract's is {offset}");
            Assert.True(field.Type == type, $"row {ordinal} ({path}) has type {field.Type}, the contract's is {type}");
            Assert.True(field.Size == SizeOf(type), $"row {ordinal} ({path}) has size {field.Size}, its type's is {SizeOf(type)}");
            Assert.True(StateSerializer.TryFindField(path, out var found, out var element), $"TryFindField does not know {path}");
            Assert.True(found == ordinal, $"{path} is row {found}, the contract's order puts it at {ordinal}");
            Assert.Equal(path, StateSerializer.FieldPath(found, element));
        }

        // The vehicle record's rows, the wheel record's rows and the event records share their record kind, and each
        // group's sizes add up to the contract's record length: 15 vehicle rows and 4 wheels make 112 bytes.
        int[] vehicleRows = [75, 76, 77, 78, 79, 80, 81, 82, 83, 84, 85, 86, 87, 88, 93];
        int[] wheelRows = [89, 90, 91, 92];
        Assert.Single(vehicleRows.Select(o => layout[o].Record).Distinct());
        Assert.Single(wheelRows.Select(o => layout[o].Record).Distinct());
        Assert.NotEqual(layout[75].Record, layout[89].Record);
        Assert.Equal(VehicleLength, vehicleRows.Sum(o => layout[o].Size) + (WheelCount * wheelRows.Sum(o => layout[o].Size)));
        Assert.Equal(WheelLength, wheelRows.Sum(o => layout[o].Size));
        Assert.Equal(ContactLength, layout[95].Size + layout[96].Size);
        Assert.Equal(RejectionLength, layout[98].Size + layout[99].Size);
        Assert.Equal(layout[95].Record, layout[96].Record);
        Assert.Equal(layout[98].Record, layout[99].Record);

        // A wheel field's element index is the vehicle index × 4 + the wheel.
        Assert.True(StateSerializer.TryFindField("vehicles[2].wheels[3].spin", out var spin, out var spinElement), "TryFindField does not know vehicles[2].wheels[3].spin");
        Assert.Equal(90, spin);
        Assert.Equal((2 * WheelCount) + 3, spinElement);
        Assert.Equal("vehicles[2].wheels[3].spin", StateSerializer.FieldPath(90, 11));
        Assert.Equal("vehicles[0].wheels[0].contact", StateSerializer.FieldPath(92, 0));
        Assert.Equal("vehicles[1].wheels[0].compression", StateSerializer.FieldPath(91, 4));
        Assert.Equal("vehicles[5].lastSequence", StateSerializer.FieldPath(93, 5));
        Assert.Equal("events.vehicleContacts.count", StateSerializer.FieldPath(94, 7));
        Assert.Equal("vehicles[0].angularVelocity.y", StateSerializer.FieldPath(87, 0));
        Assert.False(StateSerializer.TryFindField("vehicles[0].wheels[4].spin", out _, out _), "a fifth wheel named a field");
        Assert.False(StateSerializer.TryFindField("vehicles[0].wheels[0].position.x", out _, out _), "a wheel has no position");
    }

    /// <summary>
    /// The maximum length (contracts/vehicle-formats.md#maximum-length): Given 015's placeholders (64
    /// characters, 1,024 projectiles, 2 weapon slots, 1 shot per step), whose version 1 maximum is 91,672
    /// bytes, When the maximum is taken for <paramref name="maxVehicles"/> vehicles, Then it is
    /// <c>MaxStateLength(v1) + 6 + 112·V + 8·(8·V) + 5·V</c>: 103,262 bytes at V = 64 and 138,014 at V = 256;
    /// <c>CompiledConfig</c> gives the same value and a version 2 step record maximum 24 bytes above it, while
    /// its version 1 <c>MaxStateLength</c> and <c>MaxStepRecordLength</c> stay 91,672 and 91,688.
    /// </summary>
    [Theory]
    [MemberData(nameof(MaxLengthCases))]
    public void MaxStateLengthMatchesTheContract(int maxVehicles, int maxStateLength)
    {
        Assert.Equal(Version1MaxStateLength + 6 + (112 * maxVehicles) + (8 * 8 * maxVehicles) + (5 * maxVehicles), maxStateLength);

        Assert.Equal(maxStateLength, StateSerializer.MaxLengthV2(64, 1024, 2, 1, maxVehicles));

        var compiled = TestConfigs.Compiled(30);
        Assert.Equal(Version1MaxStateLength, compiled.MaxStateLength);
        Assert.Equal(Version1MaxStateLength + 16, compiled.MaxStepRecordLength);
        Assert.Equal(maxStateLength, compiled.MaxStateLengthV2(maxVehicles));
        Assert.Equal(maxStateLength + 24, compiled.MaxStepRecordLengthV2(maxVehicles));
    }

    /// <summary>
    /// Loading a record's state (contracts/vehicle-formats.md#canonicalisation-hashes-and-loading, research
    /// R23): Given a committed state of each row (version 2 with events in all eight lists or none; version 1
    /// with events in all six lists or none), When <c>StateSerializer.ClearEvents(state, stateVersion)</c>
    /// runs, Then it returns the same state with every event count written as 0 and the event records dropped,
    /// byte for byte the contract's layout of the same characters, projectiles and vehicles with no event; a
    /// state with no event comes back unchanged; clearing twice is clearing once; the cleared version 1 state
    /// (or a version 2 state's version 1 part) loads through <see cref="StateSerializer.ReadLoaded"/>, which
    /// refuses the uncleared one; and a state version other than 1 or 2 is an
    /// <see cref="ArgumentOutOfRangeException"/>.
    /// </summary>
    [Theory]
    [MemberData(nameof(ClearEventsCases))]
    public void ClearEventsZeroesEveryEventCountAndDropsTheRecords(string caseName, int stateVersion)
    {
        var everyList = caseName.EndsWith("every-event-list", StringComparison.Ordinal);
        var withoutEvents = Cases[EveryList] with { Events = EventRecords.None, Contacts = [], Rejections = [] };
        var source = everyList ? Cases[EveryList] : withoutEvents;
        var state = stateVersion == 2 ? ExpectedState(source) : V1Expected(source);
        var expected = stateVersion == 2 ? ExpectedState(withoutEvents) : V1Expected(withoutEvents);

        var cleared = StateSerializer.ClearEvents(state, stateVersion);

        AssertSameBytes(expected, cleared, $"{caseName}, cleared");
        AssertSameBytes(expected, StateSerializer.ClearEvents(cleared, stateVersion), $"{caseName}, cleared twice");
        var v1Part = stateVersion == 2 ? cleared.AsSpan(0, StateSerializer.V1PartLength(cleared)).ToArray() : cleared;
        var loaded = StateSerializer.ReadLoaded(v1Part, StateErrorContext.State);
        Assert.Equal(source.Characters.Count, loaded.Characters.Count);
        Assert.Equal(source.Projectiles.Count, loaded.Projectiles.Count);
        if (stateVersion == 2)
        {
            var vehicles = V1Expected(withoutEvents).Length;
            Assert.Equal((ushort)source.Vehicles.Count, BinaryPrimitives.ReadUInt16LittleEndian(cleared.AsSpan(vehicles)));
            var counts = vehicles + 2 + (VehicleLength * source.Vehicles.Count);
            Assert.Equal(new byte[4], cleared.AsSpan(counts, 4).ToArray());
            Assert.Equal(counts + 4, cleared.Length);
        }

        if (everyList)
        {
            var original = stateVersion == 2 ? state.AsSpan(0, StateSerializer.V1PartLength(state)).ToArray() : state;
            var refused = Assert.Throws<CoreFormatException>(() => StateSerializer.ReadLoaded(original, StateErrorContext.State));
            Assert.Equal(FormatErrorCode.Inconsistent, refused.Error.Code);
            Assert.True(state.Length > cleared.Length, $"{caseName}: clearing {state.Length} bytes of state with events left {cleared.Length}");
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => StateSerializer.ClearEvents(state, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => StateSerializer.ClearEvents(state, 3));
    }

    // ------------------------------------------------------------ the states

    /// <summary>Eight vehicles, IDs 1, 3, … 15, each with values from its index.</summary>
    private static VehicleRow[] EightVehicleRows()
    {
        var rows = new VehicleRow[8];
        for (var k = 0; k < rows.Length; k++)
        {
            var f = (float)k;
            rows[k] = new VehicleRow(
                (uint)((2 * k) + 1),
                (60f + (4f * f), 0.85f, 260f + f),
                (0f, 0f, 0f, 1f),
                (0.5f * f, 0f, 0f - (0.25f * f)),
                (0f, 0.125f * f, 0f),
                [new(0.01f * f, f, 0.109f, 1), new(0.01f * f, f + 0.5f, 0.109f, 1), new(0f, f + 1f, 0.1f, 1), new(0f, f + 1.5f, 0.1f, 1)],
                (uint)k);
        }

        return rows;
    }

    /// <summary>Every pair (lower ID, higher ID) of <paramref name="vehicles"/>, ascending.</summary>
    private static (uint LowerId, uint HigherId)[] EveryPair(VehicleRow[] vehicles)
    {
        var pairs = new List<(uint LowerId, uint HigherId)>();
        for (var a = 0; a < vehicles.Length; a++)
        {
            for (var b = a + 1; b < vehicles.Length; b++)
            {
                pairs.Add((LowerId: vehicles[a].Id, HigherId: vehicles[b].Id));
            }
        }

        return [.. pairs];
    }

    /// <summary><paramref name="state"/> with the one value <paramref name="variant"/> names changed.</summary>
    private static V2Case Changed(V2Case state, string variant)
    {
        var vehicles = state.Vehicles.ToArray();
        switch (variant)
        {
            case "vehicles[0].position.x":
                vehicles[0] = vehicles[0] with { Position = (MathF.BitIncrement(vehicles[0].Position.X), vehicles[0].Position.Y, vehicles[0].Position.Z) };
                return state with { Vehicles = vehicles };
            case "vehicles[1].orientation.w":
                vehicles[1] = vehicles[1] with
                {
                    Orientation = (vehicles[1].Orientation.X, vehicles[1].Orientation.Y, vehicles[1].Orientation.Z, MathF.BitDecrement(vehicles[1].Orientation.W)),
                };
                return state with { Vehicles = vehicles };
            case "vehicles[1].wheels[3].spin":
                {
                    var wheels = vehicles[1].Wheels.ToArray();
                    wheels[3] = wheels[3] with { Spin = MathF.BitIncrement(wheels[3].Spin) };
                    vehicles[1] = vehicles[1] with { Wheels = wheels };
                    return state with { Vehicles = vehicles };
                }

            case "vehicles[2].wheels[0].contact":
                {
                    var wheels = vehicles[2].Wheels.ToArray();
                    wheels[0] = wheels[0] with { Contact = 0 };
                    vehicles[2] = vehicles[2] with { Wheels = wheels };
                    return state with { Vehicles = vehicles };
                }

            case "vehicles[2].lastSequence":
                vehicles[2] = vehicles[2] with { LastSequence = vehicles[2].LastSequence + 1u };
                return state with { Vehicles = vehicles };
            case "events.vehicleContacts.count":
                return state with { Contacts = state.Contacts.Take(state.Contacts.Count - 1).ToArray() };
            case "events.vehicleInputRejections[0].reason":
                return state with { Rejections = [(state.Rejections[0].VehicleId, (byte)(state.Rejections[0].Reason + 1))] };
            case "characters[0].velocity.x":
                return state with { Characters = [state.Characters[0] with { Velocity = (0.25f, 0f, 0f) }, .. state.Characters.Skip(1)] };
            default:
                throw new ArgumentOutOfRangeException(nameof(variant), variant, "Not a row of FullHashCoversTheWholeState.");
        }
    }

    /// <summary>The version 1 part as the contract lays it out, from <see cref="TestStates.Build"/>.</summary>
    private static byte[] V1Expected(V2Case state) =>
        TestStates.Build(state.Step, state.Characters, state.Projectiles, events: state.Events);

    /// <summary>
    /// The whole version 2 state as the contract lays it out: <see cref="V1Expected"/>, then <c>u16
    /// vehicleCount</c>, each vehicle record, and each vehicle event list's <c>u16</c> count and records, all
    /// written with <see cref="BinaryPrimitives"/> at the contract's offsets. Values are written as given.
    /// </summary>
    private static byte[] ExpectedState(V2Case state)
    {
        var v1Part = V1Expected(state);
        var length = v1Part.Length + VehicleCountsLength + (VehicleLength * state.Vehicles.Count)
            + (ContactLength * state.Contacts.Count) + (RejectionLength * state.Rejections.Count);
        var bytes = new byte[length];
        v1Part.CopyTo(bytes, 0);
        var span = bytes.AsSpan();
        var offset = v1Part.Length;
        BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], checked((ushort)state.Vehicles.Count));
        offset += 2;
        foreach (var vehicle in state.Vehicles)
        {
            WriteVehicleRecord(span.Slice(offset, VehicleLength), vehicle);
            offset += VehicleLength;
        }

        BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], checked((ushort)state.Contacts.Count));
        offset += 2;
        foreach (var (lowerId, higherId) in state.Contacts)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(span[offset..], lowerId);
            BinaryPrimitives.WriteUInt32LittleEndian(span[(offset + 4)..], higherId);
            offset += ContactLength;
        }

        BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], checked((ushort)state.Rejections.Count));
        offset += 2;
        foreach (var (vehicleId, reason) in state.Rejections)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(span[offset..], vehicleId);
            span[offset + 4] = reason;
            offset += RejectionLength;
        }

        Assert.Equal(length, offset);
        return bytes;
    }

    private static void WriteVehicleRecord(Span<byte> record, VehicleRow vehicle)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(record, vehicle.Id);
        BinaryPrimitives.WriteSingleLittleEndian(record[4..], vehicle.Position.X);
        BinaryPrimitives.WriteSingleLittleEndian(record[8..], vehicle.Position.Y);
        BinaryPrimitives.WriteSingleLittleEndian(record[12..], vehicle.Position.Z);
        BinaryPrimitives.WriteSingleLittleEndian(record[16..], vehicle.Orientation.X);
        BinaryPrimitives.WriteSingleLittleEndian(record[20..], vehicle.Orientation.Y);
        BinaryPrimitives.WriteSingleLittleEndian(record[24..], vehicle.Orientation.Z);
        BinaryPrimitives.WriteSingleLittleEndian(record[28..], vehicle.Orientation.W);
        BinaryPrimitives.WriteSingleLittleEndian(record[32..], vehicle.LinearVelocity.X);
        BinaryPrimitives.WriteSingleLittleEndian(record[36..], vehicle.LinearVelocity.Y);
        BinaryPrimitives.WriteSingleLittleEndian(record[40..], vehicle.LinearVelocity.Z);
        BinaryPrimitives.WriteSingleLittleEndian(record[44..], vehicle.AngularVelocity.X);
        BinaryPrimitives.WriteSingleLittleEndian(record[48..], vehicle.AngularVelocity.Y);
        BinaryPrimitives.WriteSingleLittleEndian(record[52..], vehicle.AngularVelocity.Z);
        for (var w = 0; w < WheelCount; w++)
        {
            var wheel = record.Slice(WheelsOffset + (WheelLength * w), WheelLength);
            BinaryPrimitives.WriteSingleLittleEndian(wheel, vehicle.Wheels[w].SteeringAngle);
            BinaryPrimitives.WriteSingleLittleEndian(wheel[4..], vehicle.Wheels[w].Spin);
            BinaryPrimitives.WriteSingleLittleEndian(wheel[8..], vehicle.Wheels[w].Compression);
            wheel[12] = vehicle.Wheels[w].Contact;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(record[LastSequenceOffset..], vehicle.LastSequence);
    }

    // ------------------------------------------------------------ the writers

    /// <summary>
    /// Writes <paramref name="state"/> with the version 2 writer, the world's stage 6: 015's spans, then the
    /// vehicles and the two vehicle event lists, into a buffer <see cref="Slack"/> bytes longer than the state.
    /// Asserts no fault, and returns the state's bytes and the version 1 part's length.
    /// </summary>
    private static byte[] WriteV2(V2Case state, string label, out int v1PartLength)
    {
        var values = WriterValues.From(state);
        var buffer = new byte[ExpectedState(state).Length + Slack];
        var fault = StateSerializer.Write(
            step: state.Step,
            nextProjectileId: values.NextProjectileId,
            weaponSlots: TestStates.PlaceholderWeaponSlots,
            characters: values.Characters,
            weapons: values.Weapons,
            projectiles: values.Projectiles,
            shots: values.Shots,
            hits: values.Hits,
            expiries: values.Expiries,
            inputRejections: values.InputRejections,
            fireBlocks: values.FireBlocks,
            movementOutcomes: values.MovementOutcomes,
            vehicles: values.Vehicles,
            vehicleContacts: values.VehicleContacts,
            vehicleInputRejections: values.VehicleInputRejections,
            destination: buffer,
            length: out var length,
            v1PartLength: out v1PartLength);
        if (fault.Code != StepFaultCode.None)
        {
            Assert.Fail($"{label}: the version 2 writer refused the state with {fault.Code} at {fault.Path}");
        }

        Assert.True(length > 0 && length <= buffer.Length - Slack, $"{label}: the version 2 writer reports {length} bytes in a {buffer.Length}-byte buffer");
        Assert.True(v1PartLength > 0 && v1PartLength <= length, $"{label}: the version 2 writer reports a {v1PartLength}-byte version 1 part of {length} bytes");
        return buffer.AsSpan(0, length).ToArray();
    }

    /// <summary>Writes <paramref name="state"/>'s characters, weapons, projectiles and events with 015's version 1 writer.</summary>
    private static byte[] WriteV1(V2Case state, string label)
    {
        var values = WriterValues.From(state);
        var buffer = new byte[V1Expected(state).Length + Slack];
        var fault = StateSerializer.Write(
            step: state.Step,
            nextProjectileId: values.NextProjectileId,
            weaponSlots: TestStates.PlaceholderWeaponSlots,
            characters: values.Characters,
            weapons: values.Weapons,
            projectiles: values.Projectiles,
            shots: values.Shots,
            hits: values.Hits,
            expiries: values.Expiries,
            inputRejections: values.InputRejections,
            fireBlocks: values.FireBlocks,
            movementOutcomes: values.MovementOutcomes,
            destination: buffer,
            length: out var length);
        if (fault.Code != StepFaultCode.None)
        {
            Assert.Fail($"{label}: the version 1 writer refused the state with {fault.Code} at {fault.Path}");
        }

        return buffer.AsSpan(0, length).ToArray();
    }

    private static void AssertF32(ReadOnlySpan<byte> record, int offset, float expected, string label)
    {
        var bits = BinaryPrimitives.ReadUInt32LittleEndian(record[offset..]);
        var expectedBits = BitConverter.SingleToUInt32Bits(expected);
        Assert.True(bits == expectedBits, $"{label} at offset {offset}: bits 0x{bits:X8}, expected 0x{expectedBits:X8} ({expected:R})");
    }

    private static void AssertSameBytes(byte[] expected, byte[] actual, string label)
    {
        if (expected.AsSpan().SequenceEqual(actual))
        {
            return;
        }

        var first = 0;
        while (first < expected.Length && first < actual.Length && expected[first] == actual[first])
        {
            first++;
        }

        Assert.Fail($"{label}: {actual.Length} bytes, expected {expected.Length}; first difference at offset {first}");
    }

    private static int SizeOf(StateFieldType type) => type switch
    {
        StateFieldType.U8 => 1,
        StateFieldType.U16 or StateFieldType.I16 => 2,
        _ => 4,
    };

    /// <summary>One wheel of a <see cref="VehicleRow"/>: <c>steeringAngle</c>, <c>spin</c>, <c>compression</c>, <c>contact</c>.</summary>
    private sealed record WheelRow(float SteeringAngle, float Spin, float Compression, byte Contact);

    /// <summary>A vehicle record of contracts/vehicle-formats.md#vehicle-record-112-bytes, as the tests describe it.</summary>
    private sealed record VehicleRow(
        uint Id,
        (float X, float Y, float Z) Position,
        (float X, float Y, float Z, float W) Orientation,
        (float X, float Y, float Z) LinearVelocity,
        (float X, float Y, float Z) AngularVelocity,
        IReadOnlyList<WheelRow> Wheels,
        uint LastSequence);

    /// <summary>
    /// A version 2 state as the tests describe it: the version 1 part as <see cref="TestStates"/> records (every
    /// character with the placeholder weapons), then the vehicles and the two vehicle event lists.
    /// </summary>
    private sealed record V2Case(
        uint Step,
        IReadOnlyList<CharacterRecord> Characters,
        IReadOnlyList<ProjectileRecord> Projectiles,
        EventRecords Events,
        IReadOnlyList<VehicleRow> Vehicles,
        IReadOnlyList<(uint LowerId, uint HigherId)> Contacts,
        IReadOnlyList<(uint VehicleId, byte Reason)> Rejections);

    /// <summary>A <see cref="V2Case"/> as the world holds it: the arrays the writers take as spans.</summary>
    private sealed class WriterValues
    {
        public uint NextProjectileId { get; private init; } = 1;

        public CharacterState[] Characters { get; private init; } = [];

        /// <summary>Flat by character index × weapon slots + slot.</summary>
        public WeaponState[] Weapons { get; private init; } = [];

        public Projectile[] Projectiles { get; private init; } = [];

        public ShotEvent[] Shots { get; private init; } = [];

        public ProjectileHit[] Hits { get; private init; } = [];

        public ExpiryEvent[] Expiries { get; private init; } = [];

        public InputRejectionEvent[] InputRejections { get; private init; } = [];

        public FireBlockEvent[] FireBlocks { get; private init; } = [];

        public MovementOutcomeEvent[] MovementOutcomes { get; private init; } = [];

        public VehicleState[] Vehicles { get; private init; } = [];

        public VehicleContactEvent[] VehicleContacts { get; private init; } = [];

        public VehicleInputRejectionEvent[] VehicleInputRejections { get; private init; } = [];

        public static WriterValues From(V2Case state) => new()
        {
            NextProjectileId = state.Projectiles.Count == 0 ? 1u : state.Projectiles.Max(p => p.Id) + 1u,
            Characters = [.. state.Characters.Select(ToCharacter)],
            Weapons = [.. state.Characters.SelectMany(c => c.Weapons).Select(ToWeapon)],
            Projectiles = [.. state.Projectiles.Select(ToProjectile)],
            Shots = [.. state.Events.Shots.Select(ToShot)],
            Hits = [.. state.Events.Hits.Select(ToHit)],
            Expiries = [.. state.Events.Expiries.Select(e => new ExpiryEvent { ProjectileId = e.Id, Reason = (ExpiryReason)e.Code })],
            InputRejections = [.. state.Events.InputRejections.Select(e => new InputRejectionEvent { CharacterId = e.Id, Reason = (InputRejection)e.Code })],
            FireBlocks = [.. state.Events.FireBlocks.Select(e => new FireBlockEvent { CharacterId = e.Id, Reason = (FireBlock)e.Code })],
            MovementOutcomes = [.. state.Events.MovementOutcomes.Select(e => new MovementOutcomeEvent { CharacterId = e.Id, Flags = (MovementOutcome)e.Code })],
            Vehicles = [.. state.Vehicles.Select(ToVehicle)],
            VehicleContacts = [.. state.Contacts.Select(c => new VehicleContactEvent { LowerId = c.LowerId, HigherId = c.HigherId })],
            VehicleInputRejections = [.. state.Rejections.Select(r => new VehicleInputRejectionEvent { VehicleId = r.VehicleId, Reason = (InputRejection)r.Reason })],
        };

        private static Vec3 ToVec3((float X, float Y, float Z) vector) => new(vector.X, vector.Y, vector.Z);

        private static VehicleState ToVehicle(VehicleRow row)
        {
            var vehicle = new VehicleState
            {
                Id = row.Id,
                Position = ToVec3(row.Position),
                Orientation = new Quat(row.Orientation.X, row.Orientation.Y, row.Orientation.Z, row.Orientation.W),
                LinearVelocity = ToVec3(row.LinearVelocity),
                AngularVelocity = ToVec3(row.AngularVelocity),
                LastSequence = row.LastSequence,
            };
            var wheels = vehicle.Wheels;
            for (var w = 0; w < WheelCount; w++)
            {
                var wheel = row.Wheels[w];
                wheels[w] = new WheelState
                {
                    SteeringAngle = wheel.SteeringAngle,
                    Spin = wheel.Spin,
                    Compression = wheel.Compression,
                    Contact = wheel.Contact,
                };
            }

            vehicle.Wheels = wheels;
            return vehicle;
        }

        private static CharacterState ToCharacter(CharacterRecord record) => new()
        {
            Id = record.Id,
            Position = ToVec3(record.Position),
            Velocity = ToVec3(record.Velocity),
            GroundNormal = ToVec3(record.GroundNormal),
            AimYaw = record.AimYaw,
            AimPitch = record.AimPitch,
            Stance = (Stance)record.Stance,
            Flags = (CharacterFlags)record.Flags,
            LastSequence = record.LastSequence,
            ActiveSlot = record.ActiveSlot,
            WeaponCount = (byte)record.Weapons.Count,
        };

        private static WeaponState ToWeapon(WeaponRecord record) => new()
        {
            Phase = (WeaponPhase)record.Phase,
            Flags = (WeaponFlags)record.Flags,
            PhaseSteps = record.PhaseSteps,
            FireWait = record.FireWait,
            ShotCounter = record.ShotCounter,
            Magazine = record.Magazine,
            Reserve = record.Reserve,
            Heat = record.Heat,
            StepsSinceShot = record.StepsSinceShot,
            RecoilPitch = record.RecoilPitch,
            RecoilYaw = record.RecoilYaw,
        };

        private static Projectile ToProjectile(ProjectileRecord record) => new()
        {
            Id = record.Id,
            OwnerId = record.OwnerId,
            Class = record.Class,
            LaunchStep = record.LaunchStep,
            Origin = ToVec3(record.Origin),
            LaunchVelocity = ToVec3(record.LaunchVelocity),
            Position = ToVec3(record.Position),
        };

        private static ShotEvent ToShot(ShotRecord record) => new()
        {
            CharacterId = record.CharacterId,
            Slot = record.Slot,
            ShotCounter = record.ShotCounter,
            ProjectileId = record.ProjectileId,
            Direction = ToVec3(record.Direction),
        };

        private static ProjectileHit ToHit(HitRecord record) => new()
        {
            ProjectileId = record.ProjectileId,
            Kind = (HitKind)record.Kind,
            TargetId = record.TargetId,
            Hitbox = (HitboxPart)record.Hitbox,
            Point = ToVec3(record.Point),
            T = record.T,
        };
    }
}
