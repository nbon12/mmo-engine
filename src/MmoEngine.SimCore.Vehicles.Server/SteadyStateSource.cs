using System.Buffers.Binary;
using System.Globalization;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Hashing;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Math;
using MmoEngine.SimCore.Movement;
using MmoEngine.SimCore.Projectiles;
using MmoEngine.SimCore.Weapons;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Vehicles.Server;

/// <summary>
/// The steady-state stepping source <c>steady-&lt;n&gt;</c> (specs/016-vehicle-physics-selection/data-model.md,
/// Steady-state stepping source) that drives the lock test (US1 scenario 12, FR-034, <c>simcore vehicles
/// lockcount</c>) and the zero-allocation tests (US4 scenario 4, FR-025): n vehicles in the vehicle test world's
/// arena, stepped for as long as the caller asks, every command valid. It is generated in process while it steps,
/// never recorded or committed: a committed stream is too short for 1,300 or 10,300 warmed steps, and replaying one
/// would repeat its sequence numbers, so the rejection path would run instead of the steady state.
/// </summary>
/// <remarks>
/// <para>
/// The world: the n vehicles (IDs 1 to n, index i) spawn at rest, upright at <c>SpawnCompression</c> with their four
/// wheels in contact, evenly spaced on a 20 m ring about the arena centre (100, 280): vehicle i at the angle
/// θᵢ = 2π i / n from +X toward +Z, at (100 + 20 cos θᵢ, 280 + 20 sin θᵢ), facing the centre. Its orientation is the
/// rotation about +Y by ψ = −θᵢ − π/2 (forward, local +Z, then points along −(cos θᵢ, sin θᵢ)), with the core's
/// bit-exact <see cref="SimMath.Sin"/> and <see cref="SimMath.Cos"/>. Its centre of mass sits where each wheel's ray
/// meets the ground under it with that compression, the highest of the four, as the named streams spawn
/// (<see cref="VehicleScenario"/>). There is no character; the match salt is <c>SplitMix64.At(seed, 0)</c>, and the
/// seed is <c>0x5354454144590000 + n</c> ("STEADY"), one per n.
/// </para>
/// <para>
/// The commands: each step k (0-based; step k + 1) gives every vehicle index i one command, valid by 015's rules: its
/// sequence one more than the vehicle's last (from 1), the step number as the client step, yaw, pitch and slot 0, and
/// buttons among <c>Forward</c>, <c>Back</c>, <c>Left</c> and <c>Right</c> only, from one draw
/// d = <c>SplitMix64.At(seed, 1 + n·k + i)</c>: the drive is <c>Forward</c> for d % 8 in 0 to 5, <c>Back</c> for 6 and
/// neither for 7; the steer is <c>Left</c> for (d / 8) % 3 = 0, <c>Right</c> for 1 and neither for 2. Two governors
/// then read the committed state before the step, in float: the speed governor drops <c>Forward</c> while the forward
/// speed v · f is at least 5 m/s, so a vehicle never drives faster than about the turning-circle speed and its turns
/// stay well inside the tipping limit; the arena governor, with (dx, dz) = (100, 280) − the centre of mass's (x, z)
/// and f the forward axis (<see cref="Quat.Forward"/>), replaces the steer by <c>Right</c> when f.z × dx − f.x × dz &gt;
/// 0 and else by <c>Left</c> whenever dx² + dz² &gt; 40², so every vehicle turns back toward the centre long before its
/// chassis reaches the arena's 60 m edge. The vehicles meet: they start facing the centre, so the first contacts begin
/// within seconds.
/// </para>
/// <para>
/// <see cref="Step"/> allocates nothing: the commands go into the buffer allocated with the source, the committed
/// state is read from the world's report into arrays allocated with the source, so the allocation tests (FR-025) count
/// only the world's own step through it.
/// </para>
/// </remarks>
public sealed class SteadyStateSource
{
    /// <summary>The arena centre's x.</summary>
    public const float ArenaCentreX = 100f;

    /// <summary>The arena centre's z.</summary>
    public const float ArenaCentreZ = 280f;

    /// <summary>The spawn ring's radius about the arena centre, m.</summary>
    public const float RingRadius = 20f;

    /// <summary>The distance from the arena centre beyond which the arena governor steers back toward it, m.</summary>
    public const float GovernorRadius = 40f;

    /// <summary>The forward speed at and above which the speed governor drops <c>Forward</c>, m/s.</summary>
    public const float SpeedLimit = 5f;

    /// <summary>The seeds' base, "STEADY" in ASCII; <c>steady-&lt;n&gt;</c>'s seed is this plus n.</summary>
    public const ulong SeedBase = 0x5354454144590000UL;

    private const Buttons NoButtons = 0;
    private const float TwoPi = 6.2831855f;
    private const float HalfPi = 1.5707964f;
    private const float GovernorRadiusSquared = GovernorRadius * GovernorRadius;

    private readonly SimWorld _world;
    private readonly VehicleCommand[] _commands;
    private readonly uint[] _lastSequence;
    private readonly float[] _x;
    private readonly float[] _z;
    private readonly Quat[] _orientation;
    private readonly Vec3[] _velocity;
    private readonly ulong _seed;
    private uint _stepIndex;

    /// <summary>
    /// A source of <paramref name="vehicles"/> vehicles over a world built from <paramref name="config"/>,
    /// <paramref name="collision"/>, <paramref name="vehicleConfig"/> and <paramref name="engine"/>, as
    /// <see cref="SimWorld"/>'s vehicle constructor takes them, reset to <c>steady-&lt;n&gt;</c>'s initial state at
    /// step 0. The world loads the engine once; the caller that made the engine keeps it and disposes it.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="vehicles"/> is not in 1 to <c>vehicles.maxVehicles</c>.</exception>
    /// <exception cref="InvalidOperationException">The initial state does not serialise, or the world or engine refuses it.</exception>
    public SteadyStateSource(int vehicles, CompiledConfig config, CollisionWorld collision, CompiledVehicleConfig vehicleConfig, IVehicleEngine engine)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(collision);
        ArgumentNullException.ThrowIfNull(vehicleConfig);
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentOutOfRangeException.ThrowIfLessThan(vehicles, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(vehicles, vehicleConfig.MaxVehicles);

        VehicleCount = vehicles;
        Name = NameOf(vehicles);
        _seed = SeedBase + (ulong)vehicles;
        _commands = new VehicleCommand[vehicles];
        _lastSequence = new uint[vehicles];
        _x = new float[vehicles];
        _z = new float[vehicles];
        _orientation = new Quat[vehicles];
        _velocity = new Vec3[vehicles];

        var spawned = Spawn(vehicles, vehicleConfig, collision);
        for (var i = 0; i < vehicles; i++)
        {
            Remember(i, spawned[i].Position, spawned[i].Orientation, spawned[i].LinearVelocity);
        }

        _world = new SimWorld(config, collision, vehicleConfig, engine);
        try
        {
            _world.Reset(InitialState(config.WeaponSlots, spawned), SplitMix64.At(_seed, 0));
        }
        catch (CoreFormatException ex)
        {
            throw new InvalidOperationException($"{Name}'s initial state is refused: {ex.Message}", ex);
        }
    }

    /// <summary><c>steady-&lt;n&gt;</c>.</summary>
    public string Name { get; }

    /// <summary>n, the vehicles in the world.</summary>
    public int VehicleCount { get; }

    /// <summary>The commands the last <see cref="Step"/> gave, one per vehicle in ascending vehicle index; empty before the first.</summary>
    public ReadOnlySpan<VehicleCommand> Commands => _stepIndex == 0 ? [] : _commands;

    /// <summary><c>steady-&lt;n&gt;</c>'s name.</summary>
    public static string NameOf(int vehicles) => string.Create(CultureInfo.InvariantCulture, $"steady-{vehicles}");

    /// <summary>
    /// Computes the next step's commands from the committed state, steps the world with them and returns the world's
    /// report, valid until the next call. A faulted step leaves the committed state as it was.
    /// </summary>
    public StepReport Step()
    {
        var k = _stepIndex;
        var step = k + 1u;
        var n = (ulong)VehicleCount;
        for (var i = 0; i < VehicleCount; i++)
        {
            var draw = SplitMix64.At(_seed, 1UL + (n * k) + (ulong)i);
            var buttons = Drive(draw) | Steer(draw);
            buttons = Govern(i, buttons);
            var sequence = _lastSequence[i] + 1u;
            _lastSequence[i] = sequence;
            _commands[i] = new VehicleCommand(i, new InputCommand(sequence, step, buttons, 0, 0, 0));
        }

        _stepIndex = step;
        var report = _world.Step([], _commands);
        if (report.Fault.Code == StepFaultCode.None)
        {
            Read(report.State);
        }

        return report;
    }

    /// <summary>The drive of a draw: <c>Forward</c> for d % 8 in 0 to 5, <c>Back</c> for 6, neither for 7.</summary>
    private static Buttons Drive(ulong draw) => (draw % 8UL) switch
    {
        < 6UL => Buttons.Forward,
        6UL => Buttons.Back,
        _ => NoButtons,
    };

    /// <summary>The steer of a draw: <c>Left</c> for (d / 8) % 3 = 0, <c>Right</c> for 1, neither for 2.</summary>
    private static Buttons Steer(ulong draw) => ((draw / 8UL) % 3UL) switch
    {
        0UL => Buttons.Left,
        1UL => Buttons.Right,
        _ => NoButtons,
    };

    /// <summary>The speed and arena governors over vehicle <paramref name="i"/>'s committed state.</summary>
    private Buttons Govern(int i, Buttons buttons)
    {
        var forward = Quat.Forward(_orientation[i]);
        var velocity = _velocity[i];
        var forwardSpeed = ((velocity.X * forward.X) + (velocity.Y * forward.Y)) + (velocity.Z * forward.Z);
        if (forwardSpeed >= SpeedLimit)
        {
            buttons &= ~Buttons.Forward;
        }

        var dx = ArenaCentreX - _x[i];
        var dz = ArenaCentreZ - _z[i];
        if ((dx * dx) + (dz * dz) > GovernorRadiusSquared)
        {
            var toward = ((forward.Z * dx) - (forward.X * dz)) > 0f ? Buttons.Right : Buttons.Left;
            buttons = (buttons & ~(Buttons.Left | Buttons.Right)) | toward;
        }

        return buttons;
    }

    /// <summary>Reads each vehicle's position, orientation and velocity from a committed canonical state version 2.</summary>
    private void Read(ReadOnlySpan<byte> state)
    {
        var p = StateSerializer.V1PartLength(state);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(state[p..]);
        if (count != VehicleCount)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"{Name}: a committed state holds {count} vehicles, not {VehicleCount}."));
        }

        var offset = p + 2;
        for (var i = 0; i < VehicleCount; i++)
        {
            var record = state.Slice(offset + (i * StateSerializer.VehicleLength), StateSerializer.VehicleLength);
            Remember(
                i,
                new Vec3(Single(record, 4), Single(record, 8), Single(record, 12)),
                new Quat(Single(record, 16), Single(record, 20), Single(record, 24), Single(record, 28)),
                new Vec3(Single(record, 32), Single(record, 36), Single(record, 40)));
        }
    }

    private void Remember(int i, Vec3 position, Quat orientation, Vec3 velocity)
    {
        _x[i] = position.X;
        _z[i] = position.Z;
        _orientation[i] = orientation;
        _velocity[i] = velocity;
    }

    /// <summary>The vehicles on the ring, at rest, upright at <c>SpawnCompression</c>, facing the centre.</summary>
    private static VehicleState[] Spawn(int vehicles, CompiledVehicleConfig config, CollisionWorld world)
    {
        var spawned = new VehicleState[vehicles];
        for (var i = 0; i < vehicles; i++)
        {
            var theta = (TwoPi * i) / vehicles;
            var x = ArenaCentreX + (RingRadius * SimMath.Cos(theta));
            var z = ArenaCentreZ + (RingRadius * SimMath.Sin(theta));
            var half = (-theta - HalfPi) * 0.5f;
            var orientation = new Quat(0f, SimMath.Sin(half), 0f, SimMath.Cos(half));
            var forward = Quat.Forward(orientation);
            var right = Quat.Right(orientation);

            var y = float.NegativeInfinity;
            for (var w = 0; w < VehicleWheels.WheelCount; w++)
            {
                var attach = config.WheelAttach[w];
                var ax = (right.X * attach.X) + (forward.X * attach.Z);
                var az = (right.Z * attach.X) + (forward.Z * attach.Z);
                var ground = world.HeightAt(x + ax, z + az);
                var height = (((ground - attach.Y) + config.SuspensionRestLength) + config.WheelRadius) - config.SpawnCompression;
                y = System.Math.Max(y, height);
            }

            var wheel = new WheelState
            {
                SteeringAngle = 0f,
                Spin = 0f,
                Compression = config.SpawnCompression,
                Contact = WheelState.InContact,
            };
            spawned[i] = new VehicleState
            {
                Id = (uint)(i + 1),
                Position = new Vec3(x, y, z),
                Orientation = orientation,
                LinearVelocity = new Vec3(0f, 0f, 0f),
                AngularVelocity = new Vec3(0f, 0f, 0f),
                Wheels = new VehicleWheels { FrontLeft = wheel, FrontRight = wheel, RearLeft = wheel, RearRight = wheel },
                LastSequence = 0,
            };
        }

        return spawned;
    }

    /// <summary>The canonical version 2 initial state at step 0: no character, the vehicles, no event.</summary>
    private byte[] InitialState(int weaponSlots, VehicleState[] spawned)
    {
        var vehicles = (VehicleState[])spawned.Clone();
        var length = StateSerializer.Length(0, weaponSlots, 0, 0, 0, 0, 0, 0, 0) + StateSerializer.VehiclePartLength(vehicles.Length, 0, 0);
        var state = new byte[length];
        var fault = StateSerializer.Write(
            0u,
            1u,
            weaponSlots,
            Span<CharacterState>.Empty,
            ReadOnlySpan<WeaponState>.Empty,
            Span<Projectile>.Empty,
            Span<ShotEvent>.Empty,
            Span<ProjectileHit>.Empty,
            ReadOnlySpan<ExpiryEvent>.Empty,
            ReadOnlySpan<InputRejectionEvent>.Empty,
            ReadOnlySpan<FireBlockEvent>.Empty,
            ReadOnlySpan<MovementOutcomeEvent>.Empty,
            vehicles,
            ReadOnlySpan<VehicleContactEvent>.Empty,
            ReadOnlySpan<VehicleInputRejectionEvent>.Empty,
            state,
            out var written,
            out _);
        if (fault.Code != StepFaultCode.None || written != state.Length)
        {
            throw new InvalidOperationException($"{Name}'s initial state does not serialise: {fault.Code} at {fault.Path}.");
        }

        return state;
    }

    private static float Single(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadSingleLittleEndian(bytes[offset..]);
}
