using System.Globalization;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Hashing;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Vehicles.Server;

/// <summary>
/// The generated vehicle streams <c>vseed-&lt;nnn&gt;</c> (FR-010, research R21; specs/016-vehicle-physics-selection/
/// data-model.md, Vehicle scenarios, "lanes, then roam", the design tasks.md T047a measured): 8 vehicles in the
/// arena of the vehicle test world, no character, 20 s at <c>{20, 30, 60}[seed % 3]</c> Hz, every draw
/// <c>SplitMix64.At(seed, counter)</c>. <c>agreement prepare --engine</c> and the coverage check build them.
/// </summary>
/// <remarks>
/// <para>
/// Vehicle index i (ID i + 1) spawns at rest, upright at <c>SpawnCompression</c> with its wheels in contact, in lane
/// x = 55 + 30 × (i mod 4): indexes 0 to 3 at z = 222.25 facing +Z, 4 to 7 at z = 337.75 facing −Z. Counter 0 is the
/// match salt. Step k (0-based) gives vehicle index i the draws at counters c = 1 + 4 × (8k + i) to c + 3: validity,
/// span length, drive and steer. For the first 6 s every vehicle holds <c>Forward</c> alone (the drive-out, each
/// lane's pair meeting head-on near z = 280). From then on each vehicle holds its buttons over spans: a span starts
/// at the vehicle's first roam step and when its last ends, lasts ⌈(1000 + 3d) × rate / 2000⌉ steps with d the span
/// draw % 1001, and holds <c>Forward</c> for drive draw % 8 in 0 to 5, <c>Back</c> for 6, neither for 7, and
/// <c>Left</c>, <c>Right</c> or neither for steer draw % 3 = 0, 1, 2. Two governors then read the committed state
/// before the step, in float: beyond 25 m of the arena centre (100, 280) the steer becomes <c>Right</c> when
/// f.z × dx − f.x × dz &gt; 0, else <c>Left</c> ((dx, dz) the centre minus the vehicle's (x, z), f its forward
/// axis), and a vehicle that steers while its forward speed v · f is above 5 m/s holds <c>Back</c> alone.
/// </para>
/// <para>
/// A valid command carries the sequence one more than the vehicle's last applied one, the step number, yaw, pitch
/// and slot 0. A validity draw that is a multiple of 64 makes the command invalid, cycling 015's four rejections over
/// the stream's invalid commands in order, as 015's <c>StreamGenerator</c> does: the sequence repeated; a reserved
/// button bit <c>0x0200 &lt;&lt; ((draw / 64) % 7)</c> added; pitch ±(16385 + draw % 16383), positive when the
/// draw's top bit is 0; slot <c>weaponSlots + draw % (256 − weaponSlots)</c>. The world rejects it and the vehicle
/// steps with the neutral input.
/// </para>
/// <para>
/// The governors read the committed state, so <see cref="Build"/> steps a server world with one fresh engine
/// instance while it generates, as <see cref="VehicleScenario.Record"/> does, and each candidate's commands are its
/// own. Recording is deterministic, so the stream verifies like any other.
/// </para>
/// </remarks>
public static class VehicleStreamGenerator
{
    /// <summary>Every generated stream's vehicles.</summary>
    public const int VehicleCount = 8;

    /// <summary>Every generated stream's simulated seconds.</summary>
    public const int Seconds = 20;

    /// <summary>The drive-out: <c>Forward</c> alone for the first 6 s.</summary>
    public const int DriveOutSeconds = 6;

    /// <summary>The largest seed: <c>vseed-&lt;nnn&gt;</c> has three digits.</summary>
    public const int MaxSeed = 999;

    /// <summary>The step the initial state is at; the first step is step 1.</summary>
    private const uint InitialStep = 0;

    /// <summary>The draws of one command: validity, span length, drive, steer.</summary>
    private const ulong DrawsPerCommand = 4;

    /// <summary>A command is invalid when its validity draw is a multiple of this.</summary>
    private const ulong InvalidEvery = 64;

    /// <summary>The first reserved button bit and the count of reserved bits the invalid commands cycle through.</summary>
    private const int FirstReservedButton = 0x0200;
    private const int ReservedButtonBits = 7;

    /// <summary>The out-of-range pitch's least magnitude and its span (015's <c>StreamGenerator</c>).</summary>
    private const int OutOfRangePitch = 16385;
    private const int OutOfRangePitchSpan = 16383;

    /// <summary>The slot values a command's byte holds.</summary>
    private const int SlotValues = 256;

    /// <summary>The lanes: vehicle index i is at x = 55 + 30 × (i mod 4), indexes 0 to 3 at the near Z edge, 4 to 7 at the far one.</summary>
    private const float FirstLaneX = 55f;
    private const float LaneSpacing = 30f;
    private const float NearZ = 222.25f;
    private const float FarZ = 337.75f;

    /// <summary>The radius beyond which the arena governor steers toward the centre, m.</summary>
    private const float GovernorRadius = 25f;

    /// <summary>The cornering governor's forward speed, m/s: above it, a vehicle that steers holds <c>Back</c> alone.</summary>
    private const float CorneringSpeed = 5f;

    private const Buttons NoButtons = 0;
    private const Buttons Steering = Buttons.Left | Buttons.Right;

    /// <summary>The rates the seeds cycle through, by <c>seed % 3</c>.</summary>
    private static readonly int[] Rates = [20, 30, 60];

    /// <summary><c>vseed-&lt;nnn&gt;</c>, the seed in three digits.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="seed"/> is outside [1, 999].</exception>
    public static string NameFor(int seed)
    {
        CheckSeed(seed);
        return string.Create(CultureInfo.InvariantCulture, $"vseed-{seed:D3}");
    }

    /// <summary>The rate <paramref name="seed"/>'s stream runs at: <c>{20, 30, 60}[seed % 3]</c> Hz.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="seed"/> is outside [1, 999].</exception>
    public static int RateFor(int seed)
    {
        CheckSeed(seed);
        return Rates[seed % Rates.Length];
    }

    /// <summary>
    /// Builds <c>vseed-&lt;nnn&gt;</c> for <paramref name="seed"/> at <see cref="RateFor"/> over <paramref name="world"/>
    /// from copies of <paramref name="baseConfig"/> (with <c>stepRateHz</c> set) and <paramref name="vehicleConfig"/>,
    /// stepping a server world with one fresh instance from <paramref name="engines"/> while it generates (the
    /// governors read the committed state), and disposing it once the run ends. Returns the version 2 stream with
    /// the factory's identity, the vehicle rules revision, header seed <paramref name="seed"/>, the match salt from
    /// draw 0, the world's checksum and both expected hashes of every step taken from that run.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="seed"/> is outside [1, 999].</exception>
    /// <exception cref="ArgumentException">The configuration has no input section.</exception>
    /// <exception cref="ConfigValidationException">A configuration is invalid at the rate.</exception>
    /// <exception cref="CoreFormatException">The world refuses the initial state.</exception>
    /// <exception cref="InvalidOperationException">The engine refuses to load or begin.</exception>
    /// <exception cref="StepFaultException">A step faulted.</exception>
    public static RecordedStream Build(int seed, SimConfig baseConfig, VehicleConfig vehicleConfig, CollisionWorld world, IVehicleEngineFactory engines) =>
        Build(seed, baseConfig, vehicleConfig, world, engines, observe: null);

    /// <summary>
    /// <see cref="Build(int, SimConfig, VehicleConfig, CollisionWorld, IVehicleEngineFactory)"/>, passing
    /// <paramref name="observe"/>, when it is not null, the canonical initial state and then each committed step's
    /// state as the generating run commits it: the states the governors read, which <see cref="Checks.CoverageCheck"/>
    /// measures without running the stream a second time.
    /// </summary>
    internal static RecordedStream Build(
        int seed,
        SimConfig baseConfig,
        VehicleConfig vehicleConfig,
        CollisionWorld world,
        IVehicleEngineFactory engines,
        StateObserver? observe)
    {
        CheckSeed(seed);
        ArgumentNullException.ThrowIfNull(baseConfig);
        ArgumentNullException.ThrowIfNull(vehicleConfig);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(engines);

        var rate = RateFor(seed);
        var config = baseConfig.Clone();
        config.StepRateHz = rate;
        var vehicles = vehicleConfig.Clone();
        var compiled = CompiledConfig.Create(config);
        var compiledVehicles = CompiledVehicleConfig.Create(vehicles, rate);
        var weaponSlots = config.Input?.WeaponSlots ?? throw new ArgumentException("The configuration has no input section.", nameof(baseConfig));
        var name = NameFor(seed);
        var spawned = VehicleScenario.Spawn(Spawns(), compiledVehicles, world);
        var initialState = VehicleScenario.InitialState(name, null, weaponSlots, spawned);

        var unsignedSeed = (ulong)seed;
        var matchSalt = SplitMix64.At(unsignedSeed, 0);
        var stepCount = Seconds * rate;
        var driveOut = DriveOutSeconds * rate;
        var committed = new VehicleState[VehicleCount];
        Array.Copy(spawned, committed, VehicleCount);
        var lastSequence = new uint[VehicleCount];
        var spanLeft = new int[VehicleCount];
        var held = new Buttons[VehicleCount];
        var vehicleCommands = new VehicleCommand[VehicleCount];
        var steps = new List<RecordedStep>(stepCount);
        var invalid = 0;

        var engine = engines.Create();
        try
        {
            var simWorld = new SimWorld(compiled, world, compiledVehicles, engine);
            simWorld.Reset(initialState, matchSalt);
            observe?.Invoke(initialState);
            for (var k = 0; k < stepCount; k++)
            {
                var step = InitialStep + (uint)k + 1u;
                var recorded = new RecordedVehicleCommand[VehicleCount];
                for (var i = 0; i < VehicleCount; i++)
                {
                    var counter = 1UL + (DrawsPerCommand * ((8UL * (ulong)k) + (ulong)i));
                    var validity = SplitMix64.At(unsignedSeed, counter);
                    Buttons buttons;
                    if (k < driveOut)
                    {
                        buttons = Buttons.Forward;
                    }
                    else
                    {
                        if (spanLeft[i] == 0)
                        {
                            var d = (int)(SplitMix64.At(unsignedSeed, counter + 1) % 1001UL);
                            spanLeft[i] = (((1000 + (3 * d)) * rate) + 1999) / 2000;
                            held[i] = Drive(SplitMix64.At(unsignedSeed, counter + 2)) | Steer(SplitMix64.At(unsignedSeed, counter + 3));
                        }

                        spanLeft[i]--;
                        buttons = Govern(held[i], committed[i]);
                    }

                    var command = new InputCommand(lastSequence[i] + 1u, step, buttons, 0, 0, 0);
                    if (validity % InvalidEvery == 0)
                    {
                        command = Invalid(command, lastSequence[i], validity, weaponSlots, invalid % 4);
                        invalid++;
                    }
                    else
                    {
                        lastSequence[i] = command.Sequence;
                    }

                    vehicleCommands[i] = new VehicleCommand(i, command);
                    recorded[i] = new RecordedVehicleCommand((ushort)i, command);
                }

                var report = simWorld.Step([], vehicleCommands);
                if (report.Fault.Code != StepFaultCode.None)
                {
                    throw new StepFaultException(step, report.Fault);
                }

                var state = report.State;
                var v1PartHash = StateHash.Compute(state[..StateSerializer.V1PartLength(state)]);
                steps.Add(new RecordedStep(report.Step, [], recorded, report.Hash, v1PartHash));
                VehicleScenario.ReadVehicles(state, committed);
                observe?.Invoke(state);
            }
        }
        finally
        {
            engine.Dispose();
        }

        return new RecordedStream(
            SimCoreVersion.RulesRevision,
            SimCoreVersion.VehicleRulesRevision,
            engines.Identity,
            rate,
            unsignedSeed,
            matchSalt,
            world.Checksum,
            config,
            vehicles,
            initialState,
            steps);
    }

    /// <summary>The eight vehicles' spawns: two to a lane, facing each other from the arena's Z edges, at rest.</summary>
    private static VehicleSpawn[] Spawns()
    {
        var spawns = new VehicleSpawn[VehicleCount];
        for (var i = 0; i < VehicleCount; i++)
        {
            var x = FirstLaneX + (LaneSpacing * (i % 4));
            spawns[i] = i < 4
                ? new VehicleSpawn((uint)i + 1u, x, NearZ, Heading.PlusZ, 0f)
                : new VehicleSpawn((uint)i + 1u, x, FarZ, Heading.MinusZ, 0f);
        }

        return spawns;
    }

    /// <summary>
    /// The invalid form of <paramref name="command"/> of rejection <paramref name="kind"/> (0 to 3, 015's order):
    /// the sequence repeated, a reserved button bit added, the pitch out of range, or the weapon slot out of range.
    /// </summary>
    private static InputCommand Invalid(InputCommand command, uint lastSequence, ulong draw, int weaponSlots, int kind) => kind switch
    {
        0 => command with { Sequence = lastSequence },
        1 => command with { Buttons = command.Buttons | (Buttons)(ushort)(FirstReservedButton << (int)((draw / InvalidEvery) % ReservedButtonBits)) },
        2 => command with
        {
            AimPitch = (short)((draw >> 63) == 0
                ? OutOfRangePitch + (int)(draw % OutOfRangePitchSpan)
                : -(OutOfRangePitch + (int)(draw % OutOfRangePitchSpan))),
        },
        _ => command with { WeaponSlot = (byte)(weaponSlots + (int)(draw % (ulong)(SlotValues - weaponSlots))) },
    };

    /// <summary>The span's drive: <c>Forward</c> for draw % 8 in 0 to 5, <c>Back</c> for 6, neither for 7.</summary>
    private static Buttons Drive(ulong draw) => (draw % 8UL) switch
    {
        < 6UL => Buttons.Forward,
        6UL => Buttons.Back,
        _ => NoButtons,
    };

    /// <summary>The span's steer: <c>Left</c> for draw % 3 = 0, <c>Right</c> for 1, neither for 2.</summary>
    private static Buttons Steer(ulong draw) => (draw % 3UL) switch
    {
        0UL => Buttons.Left,
        1UL => Buttons.Right,
        _ => NoButtons,
    };

    /// <summary>
    /// The roam governors over <paramref name="committed"/>, the vehicle's committed state before the step, in float:
    /// the arena governor, then the cornering governor.
    /// </summary>
    private static Buttons Govern(Buttons span, in VehicleState committed)
    {
        var forward = Quat.Forward(committed.Orientation);
        var dx = Course.ArenaCentreX - committed.Position.X;
        var dz = Course.ArenaCentreZ - committed.Position.Z;
        var buttons = span;
        if ((dx * dx) + (dz * dz) > GovernorRadius * GovernorRadius)
        {
            var toward = ((forward.Z * dx) - (forward.X * dz)) > 0f ? Buttons.Right : Buttons.Left;
            buttons = (buttons & ~Steering) | toward;
        }

        if ((buttons & Steering) != 0 && Vec3.Dot(committed.LinearVelocity, forward) > CorneringSpeed)
        {
            buttons = Buttons.Back;
        }

        return buttons;
    }

    private static void CheckSeed(int seed)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(seed, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(seed, MaxSeed);
    }
}

/// <summary>Receives one canonical version 2 state of a generating run: the initial state, then each committed step's.</summary>
/// <param name="state">The state's bytes, valid only during the call.</param>
internal delegate void StateObserver(ReadOnlySpan<byte> state);
