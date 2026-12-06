using System.Buffers.Binary;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Movement;
using MmoEngine.SimCore.Projectiles;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Tests.Vehicles.Config;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.Weapons;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Tests.Formats;

/// <summary>
/// US7 scenario 4 for a state (specs/016-vehicle-physics-selection/contracts/vehicle-formats.md#canonicalisation-hashes-and-loading,
/// "Loading"): <c>SimWorld.Reset</c> with a vehicle configuration runs 015's byte-only checks on the version 1 part,
/// then the vehicle part's byte-only checks in layout order (<c>vehicleCount</c> ≤ 256; every record and count present
/// and no byte after the last list; IDs in [1, 65535] and strictly ascending; every float finite and none −0;
/// positions within ±8192 m, |q|² in [0.998, 1.002], <c>contact</c> ≤ 1, <c>compression</c> in [0, 8192]; both
/// vehicle event counts 0), then the checks that need the configuration and the world (<c>vehicleCount</c> ≤
/// <c>vehicles.maxVehicles</c>; every position inside the playable area; <c>compression</c> ≤
/// <c>suspensionTravel</c>, |<c>steeringAngle</c>| ≤ the maximum and the rear angles 0). Each refusal is a
/// <see cref="CoreFormatException"/> of format <c>state</c> with its code, field and offset, in 015's message shape,
/// and leaves the world's previous state unchanged. A vehicle on its roof or side is a valid state (spec Edge Cases).
/// </summary>
/// <remarks>
/// <para>
/// Every world is on <see cref="VehicleWorlds.Flat"/> (playable area [−64, 64] in X and in Z) at 30 Hz with the
/// contract's placeholder vehicle configuration (<c>suspensionTravel</c> 0.35 m, <c>maxSteerAngleDeg</c> 35,
/// <c>maxVehicles</c> 64 unless a row names another) and a <see cref="FakeVehicleEngine"/>. Every state is written
/// here with <see cref="TestStates.Build"/> for the version 1 part and <see cref="BinaryPrimitives"/> for the vehicle
/// part at the offsets of contracts/vehicle-formats.md#vehicle-record-112-bytes, independently of
/// <c>StateSerializer</c>. The base state holds one character (ID 1 standing at (0.5, 0, 0.5) with the two placeholder
/// weapons), so its version 1 part is P = 12 + (52 + 2 × 30) + 12 = 136 bytes, and two vehicles, IDs 3 and 7, each a
/// 112-byte record: <c>vehicleCount</c> at 136, <c>vehicles[0]</c> at 138, <c>vehicles[1]</c> at 250,
/// <c>events.vehicleContacts.count</c> at 362, <c>events.vehicleInputRejections.count</c> at 364, 366 bytes in all.
/// Each refusal row changes one thing in the base state.
/// </para>
/// </remarks>
public sealed class VehicleStateLoadTests
{
    private const ulong Salt = 7;

    private const int Hz = 30;

    /// <summary>The placeholder <c>vehicles.maxVehicles</c>.</summary>
    private const int PlaceholderMaxVehicles = 64;

    /// <summary>The base state's version 1 part: the header, one character with two weapons, and the six zero event counts.</summary>
    private const int V1PartLength = 136;

    /// <summary>A vehicle record.</summary>
    private const int VehicleLength = 112;

    /// <summary>A wheel inside the vehicle record.</summary>
    private const int WheelLength = 13;

    /// <summary>The offset of <c>wheels[0]</c> in the vehicle record.</summary>
    private const int WheelsOffset = 56;

    /// <summary>The offset of <c>lastSequence</c> in the vehicle record.</summary>
    private const int LastSequenceOffset = 108;

    /// <summary>The wheels of a vehicle: front left, front right, rear left, rear right.</summary>
    private const int WheelCount = 4;

    /// <summary>The base state's vehicles.</summary>
    private const int BaseVehicleCount = 2;

    /// <summary>The placeholder attach height of every wheel, relative to the centre of mass.</summary>
    private const float AttachY = -0.26f;

    /// <summary>The placeholder suspension rest length.</summary>
    private const float RestLength = 0.35f;

    /// <summary>The placeholder wheel radius.</summary>
    private const float WheelRadius = 0.35f;

    /// <summary>The detail of a −0 float's refusal.</summary>
    private const string NegativeZeroDetail = "-0 is negative zero, which a canonical state never holds";

    /// <summary>The ID of the vehicle of <see cref="ARoofDownOrSideOnStateLoads"/>.</summary>
    private const uint RolledOverId = 4;

    /// <summary>The flat ground every world here is on; a collision world is immutable, so one is shared.</summary>
    private static readonly CollisionWorld Flat = VehicleWorlds.Flat().World;

    /// <summary>
    /// One row per check of the contract's loading table, and one per side of each range, each changing one thing in
    /// the base state: the refused state, the code, the field and the offset the refusal names, the detail its message
    /// ends with, and the <c>vehicles.maxVehicles</c> the world is configured with. The detail names the check that
    /// refused the state where two checks share a code, field and offset: a position beyond ±8192 m gives the bounds
    /// <c>[-8192, 8192]</c> and one outside the playable area <c>[-64, 64]</c>; a compression below 0 gives
    /// <c>[0, 8192]</c> and one above <c>suspensionTravel</c> <c>[0, 0.35]</c>. Floats render as
    /// <c>FormatDetail.OutOfRangeFloat</c> renders them, the shortest round-trip text in the invariant culture.
    /// </summary>
    private static readonly LoadRow[] Rows =
    [
        // vehicleCount ≤ 256.
        new("vehicle-count-257", c => SetU16(Base(c), V1PartLength, 257), FormatErrorCode.Oversized, "vehicleCount", V1PartLength, "257 is above 256"),

        // A record or count runs past the end: Truncated, naming the field being read and the bytes it needs.
        new("vehicle-count-past-the-end", c => Base(c)[..(V1PartLength + 1)], FormatErrorCode.Truncated, "vehicleCount", V1PartLength, "138 bytes expected, got 137"),
        new("record-past-the-end", c => Base(c)[..(VehicleAt(1) + 50)], FormatErrorCode.Truncated, "vehicles[1].angularVelocity.y", VehicleAt(1) + 48, "302 bytes expected, got 300"),
        new("wheel-past-the-end", c => Base(c)[..(WheelAt(1, 3) + 10)], FormatErrorCode.Truncated, "vehicles[1].wheels[3].compression", WheelAt(1, 3) + 8, "357 bytes expected, got 355"),
        new("last-sequence-past-the-end", c => Base(c)[..(VehicleAt(1) + LastSequenceOffset + 2)], FormatErrorCode.Truncated, "vehicles[1].lastSequence", VehicleAt(1) + LastSequenceOffset, "362 bytes expected, got 360"),
        new("contact-count-past-the-end", c => Base(c)[..ContactCountAt], FormatErrorCode.Truncated, "events.vehicleContacts.count", ContactCountAt, "364 bytes expected, got 362"),
        new("rejection-count-past-the-end", c => Base(c)[..(RejectionCountAt + 1)], FormatErrorCode.Truncated, "events.vehicleInputRejections.count", RejectionCountAt, "366 bytes expected, got 365"),

        // Bytes left after the last list: Oversized, length.
        new("bytes-after-the-last-list", c => [.. Base(c), 0], FormatErrorCode.Oversized, "length", StateLength, "366 bytes expected, got 367"),

        // IDs in [1, 65535] and strictly ascending (the contract's message shape: "id 3 is not above 7").
        new("id-0", c => SetU32(Base(c), VehicleAt(0), 0), FormatErrorCode.OutOfRange, "vehicles[0].id", VehicleAt(0), "id 0 is outside [1, 65535]"),
        new("id-65536", c => SetU32(Base(c), VehicleAt(1), 65536), FormatErrorCode.OutOfRange, "vehicles[1].id", VehicleAt(1), "id 65536 is outside [1, 65535]"),
        new("ids-not-ascending", c => SetU32(SetU32(Base(c), VehicleAt(0), 7), VehicleAt(1), 3), FormatErrorCode.Inconsistent, "vehicles[1].id", VehicleAt(1), "id 3 is not above 7"),
        new("ids-repeated", c => SetU32(Base(c), VehicleAt(0), 7), FormatErrorCode.Inconsistent, "vehicles[1].id", VehicleAt(1), "id 7 is not above 7"),

        // Every float finite (NonFinite) and none −0 (OutOfRange).
        new("linear-velocity-y-nan", c => SetBits(Base(c), VehicleAt(0) + 36, 0x7FC00000u), FormatErrorCode.NonFinite, "vehicles[0].linearVelocity.y", VehicleAt(0) + 36, "NaN is not finite"),
        new("orientation-w-positive-infinity", c => SetBits(Base(c), VehicleAt(1) + 28, 0x7F800000u), FormatErrorCode.NonFinite, "vehicles[1].orientation.w", VehicleAt(1) + 28, "Infinity is not finite"),
        new("spin-negative-infinity", c => SetBits(Base(c), WheelAt(1, 3) + 4, 0xFF800000u), FormatErrorCode.NonFinite, "vehicles[1].wheels[3].spin", WheelAt(1, 3) + 4, "-Infinity is not finite"),
        new("position-y-negative-zero", c => SetBits(Base(c), VehicleAt(0) + 8, 0x80000000u), FormatErrorCode.OutOfRange, "vehicles[0].position.y", VehicleAt(0) + 8, NegativeZeroDetail),
        new("angular-velocity-z-negative-zero", c => SetBits(Base(c), VehicleAt(1) + 52, 0x80000000u), FormatErrorCode.OutOfRange, "vehicles[1].angularVelocity.z", VehicleAt(1) + 52, NegativeZeroDetail),
        new("steering-angle-negative-zero", c => SetBits(Base(c), WheelAt(1, 0), 0x80000000u), FormatErrorCode.OutOfRange, "vehicles[1].wheels[0].steeringAngle", WheelAt(1, 0), NegativeZeroDetail),

        // Positions within ±8192 m, one row per axis: the byte-only check, whose bounds are [-8192, 8192].
        new("position-y-above-8192", c => SetF32(Base(c), VehicleAt(0) + 8, 8192.5f), FormatErrorCode.OutOfRange, "vehicles[0].position.y", VehicleAt(0) + 8, "8192.5 is outside [-8192, 8192]"),
        new("position-x-below-minus-8192", c => SetF32(Base(c), VehicleAt(1) + 4, -9000f), FormatErrorCode.OutOfRange, "vehicles[1].position.x", VehicleAt(1) + 4, "-9000 is outside [-8192, 8192]"),
        new("position-z-above-8192", c => SetF32(Base(c), VehicleAt(0) + 12, 8200f), FormatErrorCode.OutOfRange, "vehicles[0].position.z", VehicleAt(0) + 12, "8200 is outside [-8192, 8192]"),

        // |q|² in [0.998, 1.002]: the orientation is named by its first field, at its offset.
        new("orientation-length-squared-0.997", c => SetF32(Base(c), VehicleAt(0) + 28, (float)System.Math.Sqrt(0.997)), FormatErrorCode.OutOfRange, "vehicles[0].orientation.x", VehicleAt(0) + 16, "|q|² 0.997 is outside [0.998, 1.002]"),
        new("orientation-length-squared-1.003", c => SetF32(Base(c), VehicleAt(1) + 28, (float)System.Math.Sqrt(1.003)), FormatErrorCode.OutOfRange, "vehicles[1].orientation.x", VehicleAt(1) + 16, "|q|² 1.0029999 is outside [0.998, 1.002]"),

        // contact ≤ 1.
        new("contact-2", c => SetU8(Base(c), WheelAt(0, 1) + 12, 2), FormatErrorCode.OutOfRange, "vehicles[0].wheels[1].contact", WheelAt(0, 1) + 12, "2 is outside [0, 1]"),

        // compression in [0, 8192] (the byte-only check), then ≤ suspensionTravel (the configuration's, 0.35).
        new("compression-minus-0.01", c => SetF32(Base(c), WheelAt(0, 2) + 8, -0.01f), FormatErrorCode.OutOfRange, "vehicles[0].wheels[2].compression", WheelAt(0, 2) + 8, "-0.01 is outside [0, 8192]"),
        new("compression-above-suspension-travel", c => SetF32(Base(c), WheelAt(1, 1) + 8, MathF.BitIncrement(c.SuspensionTravel)), FormatErrorCode.OutOfRange, "vehicles[1].wheels[1].compression", WheelAt(1, 1) + 8, "0.35000002 is outside [0, 0.35]"),

        // A rear steering angle not 0 (its range is [0, 0]); |steeringAngle| above the maximum, 35° in radians.
        new("rear-steering-angle-0.01", c => SetF32(Base(c), WheelAt(0, 3), 0.01f), FormatErrorCode.OutOfRange, "vehicles[0].wheels[3].steeringAngle", WheelAt(0, 3), "0.01 is outside [0, 0]"),
        new("rear-steering-angle-minus-0.01", c => SetF32(Base(c), WheelAt(1, 2), -0.01f), FormatErrorCode.OutOfRange, "vehicles[1].wheels[2].steeringAngle", WheelAt(1, 2), "-0.01 is outside [0, 0]"),
        new("steering-angle-above-the-maximum", c => SetF32(Base(c), WheelAt(1, 0), MathF.BitIncrement(c.MaxSteerAngle)), FormatErrorCode.OutOfRange, "vehicles[1].wheels[0].steeringAngle", WheelAt(1, 0), "0.61086535 is outside [-0.6108653, 0.6108653]"),
        new("steering-angle-below-minus-the-maximum", c => SetF32(Base(c), WheelAt(0, 1), MathF.BitDecrement(-c.MaxSteerAngle)), FormatErrorCode.OutOfRange, "vehicles[0].wheels[1].steeringAngle", WheelAt(0, 1), "-0.61086535 is outside [-0.6108653, 0.6108653]"),

        // Both vehicle event counts 0: a count of 1 with its record present.
        new("vehicle-contacts-count-1", c => InsertAt(SetU16(Base(c), ContactCountAt, 1), ContactCountAt + 2, [3, 0, 0, 0, 7, 0, 0, 0]), FormatErrorCode.Inconsistent, "events.vehicleContacts.count", ContactCountAt, "a loaded state has no events, found 1"),
        new("vehicle-input-rejections-count-1", c => [.. SetU16(Base(c), RejectionCountAt, 1), 7, 0, 0, 0, 1], FormatErrorCode.Inconsistent, "events.vehicleInputRejections.count", RejectionCountAt, "a loaded state has no events, found 1"),

        // Every position inside the playable area, x then z: the world's check, whose bounds are [-64, 64].
        new("position-x-outside-the-playable-area", c => SetF32(Base(c), VehicleAt(0) + 4, 64.5f), FormatErrorCode.OutOfRange, "vehicles[0].position.x", VehicleAt(0) + 4, "64.5 is outside [-64, 64]"),
        new("position-z-outside-the-playable-area", c => SetF32(Base(c), VehicleAt(1) + 12, -64.25f), FormatErrorCode.OutOfRange, "vehicles[1].position.z", VehicleAt(1) + 12, "-64.25 is outside [-64, 64]"),

        // vehicleCount ≤ vehicles.maxVehicles: three vehicles with maxVehicles 2.
        new("vehicle-count-above-max-vehicles", c => Build([.. BaseVehicles(c), ThirdVehicle(c)]), FormatErrorCode.Oversized, "vehicleCount", V1PartLength, "3 is above vehicles.maxVehicles 2", MaxVehicles: 2),
    ];

    /// <summary>The offset of <c>events.vehicleContacts.count</c> in the base state: past its two vehicle records.</summary>
    private static int ContactCountAt => VehicleAt(BaseVehicleCount);

    /// <summary>The offset of <c>events.vehicleInputRejections.count</c> in the base state.</summary>
    private static int RejectionCountAt => ContactCountAt + 2;

    /// <summary>The base state's length: both event counts end it.</summary>
    private static int StateLength => RejectionCountAt + 2;

    public static TheoryData<string> LoadCases => [.. Rows.Select(r => r.Name)];

    public static TheoryData<string> RolledOverCases => ["roof-down", "on-side"];

    /// <summary>
    /// US7 scenario 4 ("Given a truncated, oversized or internally inconsistent vehicle stream or state, When it is
    /// decoded, Then it is refused with an error naming the offset or field, and no partial result is returned").
    /// Given a world reset from the base state and stepped once, When <c>Reset</c> is given the row's state, Then it
    /// throws <see cref="CoreFormatException"/> with format <c>state</c>, the row's code, field and offset, and exactly
    /// the message <c>state &lt;field&gt; at offset &lt;offset&gt;: &lt;detail&gt;</c> with the row's detail (for the
    /// not-ascending row, <c>state vehicles[1].id at offset 250: id 3 is not above 7</c>), so each row shows which
    /// check refused it; and the world keeps its previous
    /// state: its step is still 1, the engine's <c>Begin</c> was not called again, its committed vehicles are those
    /// of step 1, bit for bit, and its next step commits exactly the state and hash a world that never saw the
    /// refused state commits at step 2.
    /// </summary>
    [Theory]
    [MemberData(nameof(LoadCases))]
    public void EachLoadCheckRefusesWithItsCodeAndField(string caseName)
    {
        var row = Rows.Single(r => string.Equals(r.Name, caseName, StringComparison.Ordinal));
        var vehicles = CompiledVehicles(row.MaxVehicles);
        var previous = Base(vehicles);
        var refused = row.Refused(vehicles);
        var (world, engine) = NewWorld(vehicles, recordCalls: false);
        world.Reset(previous, Salt);
        var first = world.Step([], []);
        Assert.True(first.Fault.Code == StepFaultCode.None, $"{caseName}: step 1 from the base state faulted with {first.Fault.Code} at {first.Fault.Path}");
        var committedBefore = world.CommittedVehicles.ToArray();
        Assert.Equal(BaseVehicleCount, committedBefore.Length);

        var exception = Assert.Throws<CoreFormatException>(() => world.Reset(refused, Salt));

        var error = exception.Error;
        Assert.Equal("state", error.Format);
        Assert.Equal(row.Code, error.Code);
        Assert.Equal(row.Field, error.Field);
        Assert.Equal(row.Offset, error.Offset);
        Assert.Equal($"state {row.Field} at offset {row.Offset}: {row.Detail}", exception.Message);

        Assert.Equal(1u, world.CurrentStep);
        Assert.Equal(1, engine.BeginCount);
        Assert.Equal(committedBefore, world.CommittedVehicles.ToArray());

        var next = world.Step([], []);
        Assert.True(next.Fault.Code == StepFaultCode.None, $"{caseName}: the step after the refusal faulted with {next.Fault.Code} at {next.Fault.Path}");
        var nextStep = next.Step;
        var nextState = next.State.ToArray();
        var nextHash = next.Hash;

        var (reference, _) = NewWorld(vehicles, recordCalls: false);
        reference.Reset(previous, Salt);
        Assert.Equal(StepFaultCode.None, reference.Step([], []).Fault.Code);
        var expected = reference.Step([], []);
        Assert.True(expected.Fault.Code == StepFaultCode.None, $"{caseName}: the reference world's step 2 faulted with {expected.Fault.Code} at {expected.Fault.Path}");
        Assert.Equal(2u, nextStep);
        Assert.Equal(expected.Step, nextStep);
        Assert.Equal(expected.Hash, nextHash);
        Assert.Equal(expected.State.ToArray(), nextState);
    }

    /// <summary>
    /// Spec Edge Cases ("a vehicle that rolls onto its roof or side stays a valid state"). Given a state with no
    /// character and one vehicle (ID 4) at (0, 1, 0), its orientation rotated 180° about X, (1, 0, 0, 0), or 90° about
    /// Z, (0, 0, 0.70710677, 0.7071068), the two floats either side of √½ so that |q|² is 1 in float (twice
    /// 0.70710677² would be 0.99999994), moving and turning, its front wheels steered
    /// within the maximum and every wheel spinning, at compression 0 and with <c>contact</c> 0, When
    /// <c>SimWorld.Reset</c> loads it, Then nothing is refused: the world is at step 0, the engine's <c>Begin</c> was
    /// called once with the ID 4, the committed vehicle holds the loaded orientation's bits, and the committed vehicle
    /// written back with the version 2 writer (no character, no event) gives the input's bytes exactly.
    /// </summary>
    [Theory]
    [MemberData(nameof(RolledOverCases))]
    public void ARoofDownOrSideOnStateLoads(string caseName)
    {
        var orientation = caseName switch
        {
            "roof-down" => (X: 1f, Y: 0f, Z: 0f, W: 0f),
            "on-side" => (X: 0f, Y: 0f, Z: 0.70710677f, W: 0.7071068f),
            _ => throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown case."),
        };
        var q = new Quat(orientation.X, orientation.Y, orientation.Z, orientation.W);
        Assert.Equal(1f, Quat.LengthSquared(q));
        var vehicles = CompiledVehicles(PlaceholderMaxVehicles);
        var state = Build(
            [
                new VehicleSpec(
                    RolledOverId,
                    new Vec3(0f, 1f, 0f),
                    orientation,
                    new Vec3(0.5f, -1.25f, 2f),
                    new Vec3(0.75f, 0.125f, -0.5f),
                    [new(0.2f, 4.5f, 0f, 0), new(0.2f, -3f, 0f, 0), new(0f, 1.5f, 0f, 0), new(0f, 0.25f, 0f, 0)],
                    12),
            ],
            withCharacter: false);
        var (world, engine) = NewWorld(vehicles, recordCalls: true);

        world.Reset(state, Salt);

        Assert.Equal(0u, world.CurrentStep);
        var begin = Assert.Single(engine.Begins);
        Assert.Equal(RolledOverId, Assert.Single(begin.VehicleIds));
        VehicleState[] committed = [.. world.CommittedVehicles];
        var loaded = Assert.Single(committed);
        Assert.Equal(BitConverter.SingleToUInt32Bits(q.X), BitConverter.SingleToUInt32Bits(loaded.Orientation.X));
        Assert.Equal(BitConverter.SingleToUInt32Bits(q.Y), BitConverter.SingleToUInt32Bits(loaded.Orientation.Y));
        Assert.Equal(BitConverter.SingleToUInt32Bits(q.Z), BitConverter.SingleToUInt32Bits(loaded.Orientation.Z));
        Assert.Equal(BitConverter.SingleToUInt32Bits(q.W), BitConverter.SingleToUInt32Bits(loaded.Orientation.W));

        var buffer = new byte[state.Length + 64];
        var fault = StateSerializer.Write(
            step: world.CurrentStep,
            nextProjectileId: 1,
            weaponSlots: TestStates.PlaceholderWeaponSlots,
            characters: Array.Empty<CharacterState>(),
            weapons: Array.Empty<WeaponState>(),
            projectiles: Array.Empty<Projectile>(),
            shots: Array.Empty<ShotEvent>(),
            hits: Array.Empty<ProjectileHit>(),
            expiries: Array.Empty<ExpiryEvent>(),
            inputRejections: Array.Empty<InputRejectionEvent>(),
            fireBlocks: Array.Empty<FireBlockEvent>(),
            movementOutcomes: Array.Empty<MovementOutcomeEvent>(),
            vehicles: committed,
            vehicleContacts: Array.Empty<VehicleContactEvent>(),
            vehicleInputRejections: Array.Empty<VehicleInputRejectionEvent>(),
            destination: buffer,
            length: out var length,
            v1PartLength: out var v1PartLength);
        Assert.True(fault.Code == StepFaultCode.None, $"{caseName}: the version 2 writer refused the loaded vehicle with {fault.Code} at {fault.Path}");
        Assert.Equal(TestStates.Build(0, []).Length, v1PartLength);
        Assert.Equal(state, buffer.AsSpan(0, length).ToArray());
    }

    // ------------------------------------------------------------ worlds

    /// <summary>The contract's placeholders with <c>maxVehicles</c> <paramref name="maxVehicles"/>, compiled at <see cref="Hz"/>.</summary>
    private static CompiledVehicleConfig CompiledVehicles(int maxVehicles)
    {
        var vehicles = VehicleConfigRuleTableTests.Placeholders();
        vehicles.MaxVehicles = maxVehicles;
        return CompiledVehicleConfig.Create(vehicles, Hz);
    }

    /// <summary>A world on <see cref="Flat"/> at <see cref="Hz"/> with <paramref name="vehicles"/> and a new fake engine.</summary>
    private static (SimWorld World, FakeVehicleEngine Engine) NewWorld(CompiledVehicleConfig vehicles, bool recordCalls)
    {
        var engine = new FakeVehicleEngine(recordCalls: recordCalls);
        return (new SimWorld(TestConfigs.Compiled(Hz), Flat, vehicles, engine), engine);
    }

    // ------------------------------------------------------------ states

    /// <summary>The offset of <c>vehicles[v]</c> in the base state.</summary>
    private static int VehicleAt(int v) => V1PartLength + 2 + (VehicleLength * v);

    /// <summary>The offset of <c>vehicles[v].wheels[w]</c> in the base state.</summary>
    private static int WheelAt(int v, int w) => VehicleAt(v) + WheelsOffset + (WheelLength * w);

    /// <summary>The base state: <see cref="BaseVehicles"/> after the one character.</summary>
    private static byte[] Base(CompiledVehicleConfig vehicles) => Build(BaseVehicles(vehicles));

    /// <summary>
    /// Vehicle 3 at (−20, h, 10), moving at 1.5 m/s along +Z and turning at 0.25 rad/s, its front wheels steered
    /// 0.1 rad, every wheel spinning at 4.25 rad/s; and vehicle 7 at (20, h, 10) at rest, its front wheels steered
    /// −0.05 rad, <c>lastSequence</c> 5. Both upright, every wheel at the spawn compression and in contact; h is the
    /// resting centre height at the spawn compression.
    /// </summary>
    private static VehicleSpec[] BaseVehicles(CompiledVehicleConfig vehicles)
    {
        var h = SpawnHeight(vehicles);
        var s = vehicles.SpawnCompression;
        return
        [
            new(
                3,
                new Vec3(-20f, h, 10f),
                (0f, 0f, 0f, 1f),
                new Vec3(0f, 0f, 1.5f),
                new Vec3(0f, 0.25f, 0f),
                [new(0.1f, 4.25f, s, 1), new(0.1f, 4.25f, s, 1), new(0f, 4.25f, s, 1), new(0f, 4.25f, s, 1)],
                0),
            new(
                7,
                new Vec3(20f, h, 10f),
                (0f, 0f, 0f, 1f),
                new Vec3(0f, 0f, 0f),
                new Vec3(0f, 0f, 0f),
                [new(-0.05f, 0f, s, 1), new(-0.05f, 0f, s, 1), new(0f, 0f, s, 1), new(0f, 0f, s, 1)],
                5),
        ];
    }

    /// <summary>Vehicle 11 at (0, h, 30), upright and at rest at the spawn compression.</summary>
    private static VehicleSpec ThirdVehicle(CompiledVehicleConfig vehicles)
    {
        var s = vehicles.SpawnCompression;
        return new VehicleSpec(
            11,
            new Vec3(0f, SpawnHeight(vehicles), 30f),
            (0f, 0f, 0f, 1f),
            new Vec3(0f, 0f, 0f),
            new Vec3(0f, 0f, 0f),
            [new(0f, 0f, s, 1), new(0f, 0f, s, 1), new(0f, 0f, s, 1), new(0f, 0f, s, 1)],
            0);
    }

    private static float SpawnHeight(CompiledVehicleConfig vehicles) =>
        VehicleWorlds.RestingCentreHeight(0f, AttachY, RestLength, WheelRadius, vehicles.SpawnCompression);

    /// <summary>
    /// A canonical state version 2 at step 0: <see cref="TestStates.Build"/>'s version 1 part (with the one base
    /// character, character 1 standing at (0.5, 0, 0.5), unless <paramref name="withCharacter"/> is false), then
    /// <c>u16 vehicleCount</c>, each vehicle's 112-byte record as given, and the two vehicle event counts, 0.
    /// </summary>
    private static byte[] Build(IReadOnlyList<VehicleSpec> vehicles, bool withCharacter = true)
    {
        var version1 = withCharacter ? TestStates.Build(0, [TestStates.StandingCharacter(1, 0.5f, 0.5f)]) : TestStates.Build(0, []);
        if (withCharacter)
        {
            Assert.Equal(V1PartLength, version1.Length);
        }

        var bytes = new byte[version1.Length + 2 + (VehicleLength * vehicles.Count) + 2 + 2];
        version1.CopyTo(bytes, 0);
        var span = bytes.AsSpan(version1.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(span, checked((ushort)vehicles.Count));
        for (var v = 0; v < vehicles.Count; v++)
        {
            var record = span.Slice(2 + (VehicleLength * v), VehicleLength);
            var vehicle = vehicles[v];
            BinaryPrimitives.WriteUInt32LittleEndian(record, vehicle.Id);
            WriteVector(record[4..], vehicle.Position);
            BinaryPrimitives.WriteSingleLittleEndian(record[16..], vehicle.Orientation.X);
            BinaryPrimitives.WriteSingleLittleEndian(record[20..], vehicle.Orientation.Y);
            BinaryPrimitives.WriteSingleLittleEndian(record[24..], vehicle.Orientation.Z);
            BinaryPrimitives.WriteSingleLittleEndian(record[28..], vehicle.Orientation.W);
            WriteVector(record[32..], vehicle.LinearVelocity);
            WriteVector(record[44..], vehicle.AngularVelocity);
            for (var w = 0; w < WheelCount; w++)
            {
                var wheel = record.Slice(WheelsOffset + (WheelLength * w), WheelLength);
                var spec = vehicle.Wheels[w];
                BinaryPrimitives.WriteSingleLittleEndian(wheel, spec.SteeringAngle);
                BinaryPrimitives.WriteSingleLittleEndian(wheel[4..], spec.Spin);
                BinaryPrimitives.WriteSingleLittleEndian(wheel[8..], spec.Compression);
                wheel[12] = spec.Contact;
            }

            BinaryPrimitives.WriteUInt32LittleEndian(record[LastSequenceOffset..], vehicle.LastSequence);
        }

        return bytes;
    }

    private static void WriteVector(Span<byte> destination, Vec3 vector)
    {
        BinaryPrimitives.WriteSingleLittleEndian(destination, vector.X);
        BinaryPrimitives.WriteSingleLittleEndian(destination[4..], vector.Y);
        BinaryPrimitives.WriteSingleLittleEndian(destination[8..], vector.Z);
    }

    private static byte[] SetU8(byte[] state, int offset, byte value)
    {
        state[offset] = value;
        return state;
    }

    private static byte[] SetU16(byte[] state, int offset, ushort value)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(state.AsSpan(offset), value);
        return state;
    }

    private static byte[] SetU32(byte[] state, int offset, uint value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(offset), value);
        return state;
    }

    /// <summary>Writes a float by its bits, so a NaN, an infinity or −0 is written exactly.</summary>
    private static byte[] SetBits(byte[] state, int offset, uint bits) => SetU32(state, offset, bits);

    private static byte[] SetF32(byte[] state, int offset, float value) => SetBits(state, offset, BitConverter.SingleToUInt32Bits(value));

    /// <summary><paramref name="state"/> with <paramref name="bytes"/> inserted at <paramref name="offset"/>.</summary>
    private static byte[] InsertAt(byte[] state, int offset, byte[] bytes) => [.. state.AsSpan(0, offset), .. bytes, .. state.AsSpan(offset)];

    /// <summary>
    /// One row of <see cref="Rows"/>: its name, the refused state built from the compiled configuration, the code,
    /// field and offset of the refusal, the detail its message ends with, and the world's <c>vehicles.maxVehicles</c>.
    /// </summary>
    private sealed record LoadRow(
        string Name,
        Func<CompiledVehicleConfig, byte[]> Refused,
        FormatErrorCode Code,
        string Field,
        long Offset,
        string Detail,
        int MaxVehicles = PlaceholderMaxVehicles);

    /// <summary>A vehicle of a state: its ID, pose, velocities, four wheels and <c>lastSequence</c>.</summary>
    private sealed record VehicleSpec(
        uint Id,
        Vec3 Position,
        (float X, float Y, float Z, float W) Orientation,
        Vec3 LinearVelocity,
        Vec3 AngularVelocity,
        WheelSpec[] Wheels,
        uint LastSequence);

    /// <summary>A wheel of a <see cref="VehicleSpec"/>, in record order.</summary>
    private readonly record struct WheelSpec(float SteeringAngle, float Spin, float Compression, byte Contact);
}
