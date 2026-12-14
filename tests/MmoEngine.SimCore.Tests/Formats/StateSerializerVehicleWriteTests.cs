using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Movement;
using MmoEngine.SimCore.Projectiles;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.Weapons;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Tests.Formats;

/// <summary>
/// The version 2 state writer's refusals (specs/016-vehicle-physics-selection/contracts/vehicle-formats.md#state-version-2,
/// "every float is finite"; tasks.md T134): a vehicle field that is not finite stops the write with
/// <see cref="StepFaultCode.NonFinite"/> naming the field, in layout order; a character field that is not finite stops it
/// in the version 1 part first; and a destination shorter than the state is refused before anything is written.
/// </summary>
public sealed class StateSerializerVehicleWriteTests
{
    /// <summary>
    /// Rows <c>(field, the fault's path)</c>: each vector and quaternion component group of a vehicle, one component of
    /// each made NaN, on the second vehicle.
    /// </summary>
    public static TheoryData<string, string> NonFiniteFields => new()
    {
        { "position.y", "vehicles[1].position.y" },
        { "orientation.x", "vehicles[1].orientation.x" },
        { "orientation.y", "vehicles[1].orientation.y" },
        { "orientation.z", "vehicles[1].orientation.z" },
        { "orientation.w", "vehicles[1].orientation.w" },
        { "linearVelocity.z", "vehicles[1].linearVelocity.z" },
        { "angularVelocity.x", "vehicles[1].angularVelocity.x" },
    };

    /// <summary>
    /// contracts/vehicle-formats.md#state-version-2: Given two upright vehicles, the second with the row's field NaN, When
    /// the state is written, Then the write returns <see cref="StepFaultCode.NonFinite"/> whose path is exactly the row's.
    /// </summary>
    [Theory]
    [MemberData(nameof(NonFiniteFields))]
    public void ANonFiniteVehicleFieldStopsTheWriteNamingIt(string field, string path)
    {
        var vehicles = new[] { Vehicle(1), Vehicle(2) };
        var nan = float.NaN;
        vehicles[1] = field switch
        {
            "position.y" => vehicles[1] with { Position = new Vec3(1f, nan, 3f) },
            "orientation.x" => vehicles[1] with { Orientation = new Quat(nan, 0f, 0f, 1f) },
            "orientation.y" => vehicles[1] with { Orientation = new Quat(0f, nan, 0f, 1f) },
            "orientation.z" => vehicles[1] with { Orientation = new Quat(0f, 0f, nan, 1f) },
            "orientation.w" => vehicles[1] with { Orientation = new Quat(0f, 0f, 0f, nan) },
            "linearVelocity.z" => vehicles[1] with { LinearVelocity = new Vec3(0f, 0f, nan) },
            "angularVelocity.x" => vehicles[1] with { AngularVelocity = new Vec3(nan, 0f, 0f) },
            _ => throw new ArgumentOutOfRangeException(nameof(field), field, "Unknown row."),
        };

        var fault = Write([], vehicles, new byte[8192], out _);

        Assert.Equal(StepFaultCode.NonFinite, fault.Code);
        Assert.Equal(path, fault.Path);
    }

    /// <summary>
    /// The version 1 part is written first: Given a character whose velocity's X is infinite and a vehicle whose position
    /// is NaN, When the state is written, Then the fault is the character's, <c>characters[0].velocity.x</c>.
    /// </summary>
    [Fact]
    public void ANonFiniteCharacterFieldStopsTheWriteBeforeTheVehicles()
    {
        CharacterState[] characters = [new CharacterState { Id = 1, Velocity = new Vec3(float.PositiveInfinity, 0f, 0f) }];
        VehicleState[] vehicles = [Vehicle(1) with { Position = new Vec3(float.NaN, 0f, 0f) }];

        var fault = Write(characters, vehicles, new byte[8192], out _);

        Assert.Equal(StepFaultCode.NonFinite, fault.Code);
        Assert.Equal("characters[0].velocity.x", fault.Path);
    }

    /// <summary>
    /// Given one vehicle and a destination one byte shorter than the state the writer computes, When the state is written,
    /// Then <see cref="ArgumentException"/> names <c>destination</c> and no fault is returned; the full length writes.
    /// </summary>
    [Fact]
    public void ADestinationShorterThanTheStateIsRefused()
    {
        VehicleState[] vehicles = [Vehicle(1)];
        var fault = Write([], vehicles, new byte[8192], out var length);
        Assert.Equal(StepFaultCode.None, fault.Code);

        var refused = Assert.Throws<ArgumentException>(() => Write([], vehicles, new byte[length - 1], out _));

        Assert.Equal("destination", refused.ParamName);
        Assert.Equal(StepFaultCode.None, Write([], vehicles, new byte[length], out var again).Code);
        Assert.Equal(length, again);
    }

    /// <summary>
    /// The state field reader on the vehicle event lists (contracts/vehicle-formats.md#api, <c>StateFieldReader.Read(state,
    /// 2)</c>): Given a version 2 state of one vehicle with one vehicle contact (1, 2) and one vehicle input rejection of
    /// vehicle 1 with reason 3, When it is read, Then its last five fields are exactly
    /// <c>events.vehicleContacts[0].lowerId</c> 1, <c>events.vehicleContacts[0].higherId</c> 2,
    /// <c>events.vehicleInputRejections.count</c> 1, <c>events.vehicleInputRejections[0].vehicleId</c> 1 and
    /// <c>events.vehicleInputRejections[0].reason</c> 3, in the state's last 15 bytes at offsets 15, 11, 7, 5 and 1 from its
    /// end, and nothing is unreadable; and When the state's last byte is cut, Then the reason is not read
    /// and the first unreadable offset is the cut state's length.
    /// </summary>
    [Fact]
    public void TheFieldReaderReadsTheVehicleEventLists()
    {
        VehicleState[] vehicles = [Vehicle(1)];
        var buffer = new byte[8192];
        var fault = StateSerializer.Write(
            step: 0,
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
            vehicles: vehicles,
            vehicleContacts: [new VehicleContactEvent { LowerId = 1, HigherId = 2 }],
            vehicleInputRejections: [new VehicleInputRejectionEvent { VehicleId = 1, Reason = (InputRejection)3 }],
            destination: buffer,
            length: out var length,
            v1PartLength: out _);
        Assert.Equal(StepFaultCode.None, fault.Code);
        var state = buffer.AsSpan(0, length).ToArray();

        var reading = StateFieldReader.Read(state, 2);

        Assert.Null(reading.UnreadableOffset);
        var last = reading.Fields[^5..].Select(f => (f.Path, f.Bits, f.Offset)).ToArray();
        (string, uint, int)[] expected =
        [
            ("events.vehicleContacts[0].lowerId", 1u, length - 15),
            ("events.vehicleContacts[0].higherId", 2u, length - 11),
            ("events.vehicleInputRejections.count", 1u, length - 7),
            ("events.vehicleInputRejections[0].vehicleId", 1u, length - 5),
            ("events.vehicleInputRejections[0].reason", 3u, length - 1),
        ];
        Assert.Equal(expected, last);

        var cut = StateFieldReader.Read(state.AsSpan(0, length - 1), 2);

        Assert.Equal(length - 1, cut.UnreadableOffset);
        Assert.Equal("events.vehicleInputRejections[0].vehicleId", cut.Fields[^1].Path);
    }

    private static VehicleState Vehicle(uint id) => new()
    {
        Id = id,
        Position = new Vec3(id, 1f, 0f),
        Orientation = Quat.Identity,
    };

    private static StepFault Write(CharacterState[] characters, VehicleState[] vehicles, byte[] destination, out int length) =>
        StateSerializer.Write(
            step: 0,
            nextProjectileId: 1,
            weaponSlots: TestStates.PlaceholderWeaponSlots,
            characters: characters,
            weapons: new WeaponState[characters.Length * TestStates.PlaceholderWeaponSlots],
            projectiles: Array.Empty<Projectile>(),
            shots: Array.Empty<ShotEvent>(),
            hits: Array.Empty<ProjectileHit>(),
            expiries: Array.Empty<ExpiryEvent>(),
            inputRejections: Array.Empty<InputRejectionEvent>(),
            fireBlocks: Array.Empty<FireBlockEvent>(),
            movementOutcomes: Array.Empty<MovementOutcomeEvent>(),
            vehicles: vehicles,
            vehicleContacts: Array.Empty<VehicleContactEvent>(),
            vehicleInputRejections: Array.Empty<VehicleInputRejectionEvent>(),
            destination: destination,
            length: out length,
            v1PartLength: out _);
}
