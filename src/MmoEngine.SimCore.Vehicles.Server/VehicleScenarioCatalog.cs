using System.Buffers.Binary;
using System.Globalization;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Hashing;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Movement;
using MmoEngine.SimCore.Projectiles;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Weapons;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Vehicles.Server;

/// <summary>
/// The named vehicle streams (FR-010; specs/016-vehicle-physics-selection/data-model.md, Vehicle scenarios;
/// research R21) every candidate records under <c>simcore/vehicles/streams/&lt;engine&gt;/</c> with
/// <c>simcore streams record --engine</c>. Each <see cref="VehicleScenario"/> records its stream on the vehicle
/// test world by stepping a server world with a fresh engine instance, because three streams build their
/// commands from the committed state while they record: <c>turning-circle</c>'s recording governor (US1
/// scenario 3), <c>brake-to-stop</c>'s and <c>ramp-jump</c>'s speed-triggered phases, and
/// <c>rolling-terrain</c>'s course. Their commands are therefore each candidate's own.
/// </summary>
/// <remarks>
/// <para>
/// Every vehicle spawns upright at its static-equilibrium compression (<c>SpawnCompression</c>), its four wheels
/// in contact, with the speed its row gives along its forward axis (local +Z): its centre of mass is placed so
/// that each wheel's ray meets the ground under it with that compression, the highest of the four where the
/// ground is not level. A vehicle's speed is its horizontal centre-of-mass speed √(vx² + vz²), computed in
/// <see cref="double"/> from the committed <see cref="float"/> bits, and a step "starts" at the speed in the
/// committed state before it (the initial state for the first step). Every step carries one command per
/// vehicle, valid unless the row says otherwise: the sequence one more than the vehicle's last applied one, the
/// step number as the client step, yaw, pitch and slot 0, and the row's buttons (none for a coasting vehicle).
/// </para>
/// <para>
/// The streams, all on <c>vehicle-world.mmcd</c> (the flat lane x ∈ [40, 440], z ∈ [16, 40]; the turning pad
/// x ∈ [40, 100], z ∈ [60, 120]; the rolling terrain x ∈ [120, 380], z ∈ [60, 180]; the ramp's lip at x = 430,
/// z ∈ [87, 93]; the arena x ∈ [40, 160], z ∈ [220, 340], centre (100, 280); the thin wall's near face at
/// x = 430): <c>flat-accel-20hz</c>, <c>-30hz</c> and <c>-60hz</c>, one vehicle at rest in the lane at (60, 28)
/// facing +X, <c>Forward</c> for 10 s; <c>brake-to-stop</c>, the same start, <c>Forward</c> until the first step
/// that starts at 99% of top speed or more, <c>Back</c> from that step through the first step that ends below
/// 0.1 m/s, then 1 s with no button (holding <c>Back</c> at rest would engage reverse); <c>turning-circle</c>,
/// at 5 m/s on the pad at (70, 90) facing +Z, <c>Right</c> held 15 s and <c>Forward</c> on exactly the steps
/// that start below 5 m/s; <c>rolling-terrain</c>, at rest at (110, 85) facing +X, <c>Forward</c> for 30 s on a
/// course across the rolling zone along +X and then round a circle of radius 130 m about (245, 215), whose
/// first quarter crosses the zone diagonally; <c>ramp-jump</c>, at rest 60 m before the lip at (370, 90) facing
/// +X, <c>Forward</c> on exactly the steps that start below 15 m/s and no button on the others, 8 s;
/// <c>collide-head-on</c>, two vehicles 40 m apart in the arena facing each other along Z at 8 m/s each;
/// <c>collide-side</c>, one at rest at the arena centre facing +Z and one 20 m to its +X side facing −X at
/// 8 m/s; <c>collide-rear</c>, two in line facing +Z, the one behind at 12 m/s and the one 20 m ahead at
/// 4 m/s; <c>pile-up</c>, four vehicles 24 m from the arena centre on its four axes, each facing it at 8 m/s
/// (the collision streams coast 5 s); <c>thin-wall</c>, at top speed 30 m before the wall at (400, 28) facing
/// +X, <c>Forward</c> for 3 s; <c>rejected-commands</c>, at rest in the lane at (60, 28) facing +X,
/// <c>Forward</c> for 2 s, except that the commands of steps 10, 20, 30 and 40 are invalid, in that order, by
/// a reserved button bit, a pitch of 16385, the weapon slot <c>input.weaponSlots</c> and a repeated sequence,
/// each holding <c>Back</c> and <c>Left</c> so that applying it would change the vehicle;
/// <c>characters-and-vehicles</c>, two characters at 015's flat-run start (4, 0.01, 16) and 4 m to its +X side,
/// Standing, facing +Z and holding <c>Forward</c> as 015's <c>flat-run</c> does, and two vehicles in the arena
/// at (80, 240) and (120, 240) facing +Z and holding <c>Forward</c>, 5 s.
/// </para>
/// <para>
/// A phase that must end on a speed is bounded: <c>brake-to-stop</c> switches to <c>Back</c> after 15 s of
/// <c>Forward</c> at the latest (300 m at top speed, short of the thin wall) and starts its last second after
/// 15 s of <c>Back</c> at the latest, so an engine that never reaches the speed or never stops still records a
/// stream, whose check then fails with a measured value. <c>rolling-terrain</c>'s course is steered by pulses:
/// a steering button is pressed only while the front wheels are steered less than 4.5° to that side, so at
/// 30 Hz, one step of the steering rate being 3°, they never steer past 6°. Its circle, 130 m at top speed,
/// takes about 0.3 g on average, well below the placeholder vehicle's tipping limit of about 1 g (research
/// R21, Risks), and the course stays clear of every mesh and wall whatever the speed, since a faster or slower
/// vehicle only ends elsewhere on the circle. The course's geometry uses only correctly rounded
/// <see cref="double"/> operations, so a recording repeats on every machine for the same states.
/// </para>
/// </remarks>
public static class VehicleScenarioCatalog
{
    private static readonly VehicleScenario[] Scenarios = Sorted(
    [
        FlatAccel(20),
        FlatAccel(30),
        FlatAccel(60),
        BrakeToStop(),
        TurningCircle(),
        RollingTerrain(),
        RampJump(),
        CollideHeadOn(),
        CollideSide(),
        CollideRear(),
        PileUp(),
        ThinWall(),
        RejectedCommands(),
        CharactersAndVehicles(),
    ]);

    /// <summary>Every stream's name, in ordinal order.</summary>
    public static IReadOnlyList<string> Names { get; } = Array.AsReadOnly(Array.ConvertAll(Scenarios, scenario => scenario.Name));

    /// <summary>The stream named <paramref name="name"/>.</summary>
    /// <exception cref="ArgumentNullException">The name is null.</exception>
    /// <exception cref="KeyNotFoundException">No stream has that name; the message lists the known names.</exception>
    public static VehicleScenario Get(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        foreach (var scenario in Scenarios)
        {
            if (string.Equals(scenario.Name, name, StringComparison.Ordinal))
            {
                return scenario;
            }
        }

        throw new KeyNotFoundException(string.Create(
            CultureInfo.InvariantCulture,
            $"There is no vehicle scenario named '{name}'. The known vehicle scenarios are {string.Join(", ", Names)}."));
    }

    /// <summary><c>flat-accel-&lt;hz&gt;hz</c>: one vehicle at rest in the lane facing +X, <c>Forward</c> for 10 s.</summary>
    private static VehicleScenario FlatAccel(int hz) => VehicleScenario.Holding(
        string.Create(CultureInfo.InvariantCulture, $"flat-accel-{hz}hz"),
        hz,
        10.0,
        [new VehicleSpawn(1, Course.LaneStartX, Course.LaneZ, Heading.PlusX, 0f)],
        static (_, _) => Buttons.Forward);

    /// <summary>
    /// <c>brake-to-stop</c>: <c>Forward</c> until the first step that starts within 1% of top speed, <c>Back</c>
    /// from it through the first step that ends at rest, then 1 s with no button.
    /// </summary>
    private static VehicleScenario BrakeToStop() => new(
        "brake-to-stop",
        30,
        durationSeconds: null,
        [new VehicleSpawn(1, Course.LaneStartX, Course.LaneZ, Heading.PlusX, 0f)],
        characters: [],
        static setup =>
        {
            var threshold = Course.BrakeSwitchFraction * (double)setup.Vehicles.TopSpeed;
            var cap = Course.BrakePhaseCapSeconds * setup.StepRateHz;
            var phase = BrakePhase.Accelerate;
            var brakeStart = 0;
            var end = 0;
            return (k, committed, inputs) =>
            {
                var speed = Course.HorizontalSpeed(committed[0]);
                if (phase == BrakePhase.Accelerate)
                {
                    if (speed >= threshold || k >= cap)
                    {
                        phase = BrakePhase.Brake;
                        brakeStart = k;
                    }
                }
                else if (phase == BrakePhase.Brake)
                {
                    // The committed state is the one the step before ended at; below rest speed it is at rest.
                    if (speed < Course.RestSpeed || k - brakeStart >= cap)
                    {
                        phase = BrakePhase.AtRest;
                        end = k + setup.StepRateHz;
                    }
                }

                if (phase == BrakePhase.AtRest && k >= end)
                {
                    return false;
                }

                inputs[0] = new VehicleInput(phase switch
                {
                    BrakePhase.Accelerate => Buttons.Forward,
                    BrakePhase.Brake => Buttons.Back,
                    _ => Course.NoButtons,
                });
                return true;
            };
        });

    /// <summary>
    /// <c>turning-circle</c>: at 5 m/s on the pad facing +Z, <c>Right</c> held 15 s, with <c>Forward</c> on exactly
    /// the steps that start below 5 m/s (US1 scenario 3's recording governor).
    /// </summary>
    private static VehicleScenario TurningCircle() => VehicleScenario.Governed(
        "turning-circle",
        30,
        15.0,
        [new VehicleSpawn(1, Course.PadX, Course.PadZ, Heading.PlusZ, (float)Course.TurningSpeed)],
        static (vehicle, _) => Course.HorizontalSpeed(vehicle) < Course.TurningSpeed ? Buttons.Right | Buttons.Forward : Buttons.Right);

    /// <summary>
    /// <c>rolling-terrain</c>: at rest at the rolling zone's west side facing +X, <c>Forward</c> for 30 s on the
    /// course of <see cref="Course.RollingSteer"/>: along +X across the zone, then round a circle whose first
    /// quarter crosses it diagonally.
    /// </summary>
    private static VehicleScenario RollingTerrain() => new(
        "rolling-terrain",
        30,
        durationSeconds: 30.0,
        [new VehicleSpawn(1, Course.RollingStartX, Course.RollingLineZ, Heading.PlusX, 0f)],
        characters: [],
        static setup =>
        {
            var steps = (int)(30.0 * setup.StepRateHz);
            var circling = false;
            return (k, committed, inputs) =>
            {
                if (k >= steps)
                {
                    return false;
                }

                inputs[0] = new VehicleInput(Buttons.Forward | Course.RollingSteer(committed[0], ref circling));
                return true;
            };
        });

    /// <summary>
    /// <c>ramp-jump</c>: at rest 60 m before the lip facing +X, <c>Forward</c> on exactly the steps that start
    /// below 15 m/s and no button on the others, 8 s.
    /// </summary>
    private static VehicleScenario RampJump() => VehicleScenario.Governed(
        "ramp-jump",
        30,
        8.0,
        [new VehicleSpawn(1, Course.RampStartX, Course.RampZ, Heading.PlusX, 0f)],
        static (vehicle, _) => Course.HorizontalSpeed(vehicle) < Course.RampSpeed ? Buttons.Forward : Course.NoButtons);

    /// <summary><c>collide-head-on</c>: two vehicles 40 m apart in the arena, facing each other along Z, coasting at 8 m/s each.</summary>
    private static VehicleScenario CollideHeadOn() => VehicleScenario.Holding(
        "collide-head-on",
        30,
        Course.CollisionSeconds,
        [
            new VehicleSpawn(1, Course.ArenaCentreX, Course.ArenaCentreZ - 20f, Heading.PlusZ, 8f),
            new VehicleSpawn(2, Course.ArenaCentreX, Course.ArenaCentreZ + 20f, Heading.MinusZ, 8f),
        ],
        static (_, _) => Course.NoButtons);

    /// <summary><c>collide-side</c>: one vehicle at rest at the arena centre facing +Z; one 20 m to its +X side, coasting at 8 m/s into its side.</summary>
    private static VehicleScenario CollideSide() => VehicleScenario.Holding(
        "collide-side",
        30,
        Course.CollisionSeconds,
        [
            new VehicleSpawn(1, Course.ArenaCentreX, Course.ArenaCentreZ, Heading.PlusZ, 0f),
            new VehicleSpawn(2, Course.ArenaCentreX + 20f, Course.ArenaCentreZ, Heading.MinusX, 8f),
        ],
        static (_, _) => Course.NoButtons);

    /// <summary><c>collide-rear</c>: two vehicles in line facing +Z, the one behind coasting at 12 m/s and the one 20 m ahead at 4 m/s.</summary>
    private static VehicleScenario CollideRear() => VehicleScenario.Holding(
        "collide-rear",
        30,
        Course.CollisionSeconds,
        [
            new VehicleSpawn(1, Course.ArenaCentreX, Course.ArenaCentreZ - 40f, Heading.PlusZ, 12f),
            new VehicleSpawn(2, Course.ArenaCentreX, Course.ArenaCentreZ - 20f, Heading.PlusZ, 4f),
        ],
        static (_, _) => Course.NoButtons);

    /// <summary><c>pile-up</c>: four vehicles 24 m from the arena centre on its four axes, each coasting at 8 m/s toward it.</summary>
    private static VehicleScenario PileUp() => VehicleScenario.Holding(
        "pile-up",
        30,
        Course.CollisionSeconds,
        [
            new VehicleSpawn(1, Course.ArenaCentreX, Course.ArenaCentreZ - 24f, Heading.PlusZ, 8f),
            new VehicleSpawn(2, Course.ArenaCentreX + 24f, Course.ArenaCentreZ, Heading.MinusX, 8f),
            new VehicleSpawn(3, Course.ArenaCentreX, Course.ArenaCentreZ + 24f, Heading.MinusZ, 8f),
            new VehicleSpawn(4, Course.ArenaCentreX - 24f, Course.ArenaCentreZ, Heading.PlusX, 8f),
        ],
        static (_, _) => Course.NoButtons);

    /// <summary><c>thin-wall</c>: one vehicle at top speed 30 m before the thin wall facing +X, <c>Forward</c> held 3 s.</summary>
    private static VehicleScenario ThinWall() => VehicleScenario.Holding(
        "thin-wall",
        30,
        3.0,
        [new VehicleSpawn(1, Course.WallNearX - 30f, Course.LaneZ, Heading.PlusX, 0f, AtTopSpeed: true)],
        static (_, _) => Buttons.Forward);

    /// <summary>
    /// <c>rejected-commands</c>: one vehicle at rest in the lane facing +X, <c>Forward</c> for 2 s, with 015's four
    /// rejections at steps 10, 20, 30 and 40, each between valid commands.
    /// </summary>
    private static VehicleScenario RejectedCommands() => new(
        "rejected-commands",
        30,
        durationSeconds: 2.0,
        [new VehicleSpawn(1, Course.LaneStartX, Course.LaneZ, Heading.PlusX, 0f)],
        characters: [],
        static setup =>
        {
            var steps = (int)(2.0 * setup.StepRateHz);
            return (k, _, inputs) =>
            {
                if (k >= steps)
                {
                    return false;
                }

                // Steps 10, 20, 30 and 40 are entries 9, 19, 29 and 39.
                var invalid = (k + 1) % 10 == 0 && (k + 1) / 10 <= Course.Rejections.Length
                    ? Course.Rejections[((k + 1) / 10) - 1]
                    : InvalidCommand.None;
                inputs[0] = invalid == InvalidCommand.None
                    ? new VehicleInput(Buttons.Forward)
                    : new VehicleInput(Buttons.Back | Buttons.Left, invalid);
                return true;
            };
        });

    /// <summary>
    /// <c>characters-and-vehicles</c>: two characters at 015's flat-run start holding <c>Forward</c>, and two
    /// vehicles in the arena holding <c>Forward</c>, 5 s.
    /// </summary>
    private static VehicleScenario CharactersAndVehicles()
    {
        var start = TestWorldGenerator.Features.FlatRunStart;
        var yaw = TestWorldGenerator.Features.FlatRunYaw;
        return new VehicleScenario(
            "characters-and-vehicles",
            30,
            durationSeconds: 5.0,
            [
                new VehicleSpawn(1, Course.ArenaCentreX - 20f, Course.ArenaCentreZ - 40f, Heading.PlusZ, 0f),
                new VehicleSpawn(2, Course.ArenaCentreX + 20f, Course.ArenaCentreZ - 40f, Heading.PlusZ, 0f),
            ],
            [
                new ScenarioCharacter(1, start, yaw, static _ => Buttons.Forward),
                new ScenarioCharacter(2, new Vec3(start.X + 4f, start.Y, start.Z), yaw, static _ => Buttons.Forward),
            ],
            static setup => VehicleScenario.HoldingDrive(setup, 5.0, static (_, _) => Buttons.Forward));
    }

    private static VehicleScenario[] Sorted(VehicleScenario[] scenarios)
    {
        Array.Sort(scenarios, static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        return scenarios;
    }

    private enum BrakePhase
    {
        Accelerate,
        Brake,
        AtRest,
    }
}

/// <summary>
/// One named vehicle stream of <see cref="VehicleScenarioCatalog"/>: its name, the rate its committed stream is
/// recorded at, and <see cref="Record"/>, which records it with a candidate's engine.
/// </summary>
public sealed class VehicleScenario
{
    /// <summary>The step the initial state is at; the first step is step 1.</summary>
    private const uint InitialStep = 0;

    /// <summary>The longest stream a scenario may record: 60 s at its rate.</summary>
    private const int MaxSeconds = 60;

    private readonly VehicleSpawn[] _spawns;
    private readonly ScenarioCharacter[] _characters;
    private readonly double? _durationSeconds;
    private readonly Func<VehicleDriveSetup, VehicleDrive> _drive;

    internal VehicleScenario(
        string name,
        int stepRateHz,
        double? durationSeconds,
        VehicleSpawn[] spawns,
        ScenarioCharacter[] characters,
        Func<VehicleDriveSetup, VehicleDrive> drive)
    {
        Name = name;
        StepRateHz = stepRateHz;
        _durationSeconds = durationSeconds;
        _spawns = spawns;
        _characters = characters;
        _drive = drive;
    }

    /// <summary>The stream's name, and its file name without <c>.mmrs</c>.</summary>
    public string Name { get; }

    /// <summary>The collision file under <c>simcore/vehicles/content/</c> the stream runs on.</summary>
    public string CollisionFileName => "vehicle-world.mmcd";

    /// <summary>The rate the committed stream is recorded at.</summary>
    public int StepRateHz { get; }

    /// <summary>
    /// Records the stream at <see cref="StepRateHz"/> over <paramref name="world"/>: copies of
    /// <paramref name="baseConfig"/> (with <c>stepRateHz</c> set) and <paramref name="vehicleConfig"/>, the initial
    /// state at step 0 with the row's characters and vehicles, and one entry per step, whose commands the row
    /// builds from the committed state before the step. It steps a server world with one fresh instance from
    /// <paramref name="engines"/> while it records, disposes the instance once the run ends, and returns the
    /// version 2 stream with the factory's identity, the vehicle rules revision, seed 0, 015's default match salt
    /// and, per step, the full state hash and the version 1 part hash that run committed.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ConfigValidationException">A configuration is invalid at the rate.</exception>
    /// <exception cref="CoreFormatException">The world refuses the initial state.</exception>
    /// <exception cref="InvalidOperationException">The engine refuses to load or begin.</exception>
    /// <exception cref="StepFaultException">A step faulted.</exception>
    public RecordedStream Record(SimConfig baseConfig, VehicleConfig vehicleConfig, CollisionWorld world, IVehicleEngineFactory engines)
    {
        ArgumentNullException.ThrowIfNull(baseConfig);
        ArgumentNullException.ThrowIfNull(vehicleConfig);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(engines);

        var rate = StepRateHz;
        var config = baseConfig.Clone();
        config.StepRateHz = rate;
        var vehicles = vehicleConfig.Clone();
        var compiled = CompiledConfig.Create(config);
        var compiledVehicles = CompiledVehicleConfig.Create(vehicles, rate);
        var weaponSlots = config.Input?.WeaponSlots ?? throw new ArgumentException("The configuration has no input section.", nameof(baseConfig));

        // The characters, their initial state and their commands come from 015's scenario definition.
        var characterPlan = _characters.Length == 0
            ? null
            : new ScenarioDefinition(Name, rate, _durationSeconds ?? throw new InvalidOperationException($"{Name} has characters and no fixed duration."), _characters)
                .Build(config, world);
        var spawned = Spawn(_spawns, compiledVehicles, world);
        var initialState = InitialState(Name, characterPlan, weaponSlots, spawned);

        var drive = _drive(new VehicleDriveSetup(compiledVehicles, rate));
        var count = spawned.Length;
        var committed = new VehicleState[count];
        Array.Copy(spawned, committed, count);
        var inputs = new VehicleInput[count];
        var lastSequence = new uint[count];
        var vehicleCommands = new VehicleCommand[count];
        var characterCommands = new CharacterCommand[_characters.Length];
        var steps = new List<RecordedStep>();
        var maxSteps = MaxSeconds * rate;

        var engine = engines.Create();
        try
        {
            var simWorld = new SimWorld(compiled, world, compiledVehicles, engine);
            simWorld.Reset(initialState, ScenarioDefinition.DefaultMatchSalt);
            for (var k = 0; ; k++)
            {
                Array.Clear(inputs);
                if (!drive(k, committed, inputs))
                {
                    break;
                }

                if (k >= maxSteps)
                {
                    throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"{Name} runs past {MaxSeconds} s ({maxSteps} steps)."));
                }

                var step = InitialStep + (uint)k + 1u;
                var recordedVehicleCommands = new RecordedVehicleCommand[count];
                for (var v = 0; v < count; v++)
                {
                    var command = Command(inputs[v], step, weaponSlots, ref lastSequence[v]);
                    vehicleCommands[v] = new VehicleCommand(v, command);
                    recordedVehicleCommands[v] = new RecordedVehicleCommand((ushort)v, command);
                }

                var recordedCommands = Array.Empty<RecordedCommand>();
                if (characterPlan is not null)
                {
                    if (k >= characterPlan.Steps.Count)
                    {
                        throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"{Name}'s vehicles run past its characters' {characterPlan.Steps.Count} steps."));
                    }

                    recordedCommands = characterPlan.Steps[k].Commands;
                    for (var c = 0; c < recordedCommands.Length; c++)
                    {
                        characterCommands[c] = new CharacterCommand(recordedCommands[c].CharacterIndex, recordedCommands[c].Command);
                    }
                }

                var report = simWorld.Step(characterCommands.AsSpan(0, recordedCommands.Length), vehicleCommands);
                if (report.Fault.Code != StepFaultCode.None)
                {
                    throw new StepFaultException(step, report.Fault);
                }

                var state = report.State;
                var v1PartHash = StateHash.Compute(state[..StateSerializer.V1PartLength(state)]);
                steps.Add(new RecordedStep(report.Step, recordedCommands, recordedVehicleCommands, report.Hash, v1PartHash));
                ReadVehicles(state, committed);
            }
        }
        finally
        {
            engine.Dispose();
        }

        if (steps.Count == 0)
        {
            throw new InvalidOperationException($"{Name} recorded no step.");
        }

        return new RecordedStream(
            SimCoreVersion.RulesRevision,
            SimCoreVersion.VehicleRulesRevision,
            engines.Identity,
            rate,
            seed: 0,
            ScenarioDefinition.DefaultMatchSalt,
            world.Checksum,
            config,
            vehicles,
            initialState,
            steps);
    }

    /// <summary>A scenario of fixed length whose every vehicle holds <paramref name="buttons"/>(step index, vehicle index).</summary>
    internal static VehicleScenario Holding(string name, int stepRateHz, double seconds, VehicleSpawn[] spawns, Func<int, int, Buttons> buttons) =>
        new(name, stepRateHz, seconds, spawns, [], setup => HoldingDrive(setup, seconds, buttons));

    /// <summary>
    /// A scenario of fixed length whose every vehicle holds <paramref name="buttons"/>(its committed state before
    /// the step, the step index): a recording governor.
    /// </summary>
    internal static VehicleScenario Governed(string name, int stepRateHz, double seconds, VehicleSpawn[] spawns, Func<VehicleState, int, Buttons> buttons) =>
        new(name, stepRateHz, seconds, spawns, [], setup =>
        {
            var steps = (int)(seconds * setup.StepRateHz);
            return (k, committed, inputs) =>
            {
                if (k >= steps)
                {
                    return false;
                }

                for (var v = 0; v < inputs.Length; v++)
                {
                    inputs[v] = new VehicleInput(buttons(committed[v], k));
                }

                return true;
            };
        });

    /// <summary>The drive of <see cref="Holding"/>: <paramref name="seconds"/> × the rate steps of <paramref name="buttons"/>.</summary>
    internal static VehicleDrive HoldingDrive(VehicleDriveSetup setup, double seconds, Func<int, int, Buttons> buttons)
    {
        var steps = (int)(seconds * setup.StepRateHz);
        return (k, _, inputs) =>
        {
            if (k >= steps)
            {
                return false;
            }

            for (var v = 0; v < inputs.Length; v++)
            {
                inputs[v] = new VehicleInput(buttons(k, v));
            }

            return true;
        };
    }

    /// <summary>
    /// The command of one vehicle at <paramref name="step"/>: valid, with the sequence after
    /// <paramref name="lastSequence"/>, which it then becomes; or invalid in the one way <paramref name="input"/>
    /// names, leaving <paramref name="lastSequence"/> as it was, since the world rejects it.
    /// </summary>
    private static InputCommand Command(VehicleInput input, uint step, int weaponSlots, ref uint lastSequence)
    {
        var next = lastSequence + 1u;
        return input.Invalid switch
        {
            InvalidCommand.RepeatedSequence => new InputCommand(lastSequence, step, input.Buttons, 0, 0, 0),
            InvalidCommand.UnknownButtons => new InputCommand(next, step, input.Buttons | Course.ReservedButton, 0, 0, 0),
            InvalidCommand.PitchOutOfRange => new InputCommand(next, step, input.Buttons, 0, Course.PitchOutOfRange, 0),
            InvalidCommand.UnknownWeaponSlot => new InputCommand(next, step, input.Buttons, 0, 0, (byte)weaponSlots),
            _ => Valid(input.Buttons, step, ref lastSequence),
        };
    }

    private static InputCommand Valid(Buttons buttons, uint step, ref uint lastSequence)
    {
        lastSequence++;
        return new InputCommand(lastSequence, step, buttons, 0, 0, 0);
    }

    /// <summary>
    /// The vehicles of <paramref name="spawns"/>, upright at <c>SpawnCompression</c> with their four wheels in
    /// contact: each centre of mass at the height where every wheel's ray meets the ground under it with that
    /// compression (the highest such height where the ground is not level), moving at its speed along its forward
    /// axis, each wheel's spin that speed over the wheel radius. <see cref="VehicleStreamGenerator"/> spawns its
    /// vehicles the same way.
    /// </summary>
    internal static VehicleState[] Spawn(VehicleSpawn[] spawns, CompiledVehicleConfig vehicles, CollisionWorld world)
    {
        var spawned = new VehicleState[spawns.Length];
        for (var i = 0; i < spawns.Length; i++)
        {
            var spawn = spawns[i];
            var (dx, dz, orientation) = Course.Orientation(spawn.Heading);
            var speed = spawn.AtTopSpeed ? vehicles.TopSpeed : spawn.Speed;

            // The wheel's attachment rotated about +Y: right · x + forward · z, the right axis being (dz, 0, −dx).
            var y = float.NegativeInfinity;
            for (var w = 0; w < VehicleWheels.WheelCount; w++)
            {
                var attach = vehicles.WheelAttach[w];
                var ax = (dz * attach.X) + (dx * attach.Z);
                var az = (dz * attach.Z) - (dx * attach.X);
                var ground = world.HeightAt(spawn.X + ax, spawn.Z + az);
                var height = (((ground - attach.Y) + vehicles.SuspensionRestLength) + vehicles.WheelRadius) - vehicles.SpawnCompression;
                y = System.Math.Max(y, height);
            }

            var wheel = new WheelState
            {
                SteeringAngle = 0f,
                Spin = speed / vehicles.WheelRadius,
                Compression = vehicles.SpawnCompression,
                Contact = WheelState.InContact,
            };
            spawned[i] = new VehicleState
            {
                Id = spawn.Id,
                Position = new Vec3(spawn.X, y, spawn.Z),
                Orientation = orientation,
                LinearVelocity = new Vec3(dx * speed, 0f, dz * speed),
                AngularVelocity = new Vec3(0f, 0f, 0f),
                Wheels = new VehicleWheels { FrontLeft = wheel, FrontRight = wheel, RearLeft = wheel, RearRight = wheel },
                LastSequence = 0,
            };
        }

        return spawned;
    }

    /// <summary>
    /// The canonical version 2 initial state at step 0 of the stream <paramref name="name"/>: the characters'
    /// version 1 part as 015's scenario definition builds it (none when <paramref name="characterPlan"/> is null),
    /// then the vehicles, no event.
    /// </summary>
    internal static byte[] InitialState(string name, RecordedStream? characterPlan, int weaponSlots, VehicleState[] spawned)
    {
        CharacterState[] characters = [];
        WeaponState[] weapons = [];
        if (characterPlan is not null)
        {
            var snapshot = StateSerializer.ReadLoaded(characterPlan.InitialState.Span, StateErrorContext.State, 1);
            characters = [.. snapshot.Characters];
            weapons = [.. snapshot.Weapons];
        }

        var vehicles = (VehicleState[])spawned.Clone();
        var length = StateSerializer.Length(characters.Length, weaponSlots, 0, 0, 0, 0, 0, 0, 0) + StateSerializer.VehiclePartLength(vehicles.Length, 0, 0);
        var state = new byte[length];
        var fault = StateSerializer.Write(
            InitialStep,
            1u,
            weaponSlots,
            characters,
            weapons,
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
            throw new InvalidOperationException($"{name}'s initial state does not serialise: {fault.Code} at {fault.Path}.");
        }

        return state;
    }

    /// <summary>
    /// Reads every vehicle record of a committed canonical state version 2 into <paramref name="vehicles"/>, at the
    /// contract's offsets (contracts/vehicle-formats.md#vehicle-record-112-bytes), checking only its count.
    /// </summary>
    internal static void ReadVehicles(ReadOnlySpan<byte> state, VehicleState[] vehicles)
    {
        var p = StateSerializer.V1PartLength(state);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(state[p..]);
        if (count != vehicles.Length)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"A committed state holds {count} vehicles, not {vehicles.Length}."));
        }

        var offset = p + 2;
        for (var v = 0; v < vehicles.Length; v++)
        {
            var record = state.Slice(offset + (v * StateSerializer.VehicleLength), StateSerializer.VehicleLength);
            var wheels = new VehicleWheels();
            for (var w = 0; w < VehicleWheels.WheelCount; w++)
            {
                var wheel = record[(StateSerializer.VehicleWheelsOffset + (w * StateSerializer.WheelLength))..];
                wheels[w] = new WheelState
                {
                    SteeringAngle = Single(wheel, 0),
                    Spin = Single(wheel, 4),
                    Compression = Single(wheel, 8),
                    Contact = wheel[12],
                };
            }

            vehicles[v] = new VehicleState
            {
                Id = BinaryPrimitives.ReadUInt32LittleEndian(record),
                Position = new Vec3(Single(record, 4), Single(record, 8), Single(record, 12)),
                Orientation = new Quat(Single(record, 16), Single(record, 20), Single(record, 24), Single(record, 28)),
                LinearVelocity = new Vec3(Single(record, 32), Single(record, 36), Single(record, 40)),
                AngularVelocity = new Vec3(Single(record, 44), Single(record, 48), Single(record, 52)),
                Wheels = wheels,
                LastSequence = BinaryPrimitives.ReadUInt32LittleEndian(record[StateSerializer.VehicleLastSequenceOffset..]),
            };
        }
    }

    private static float Single(ReadOnlySpan<byte> bytes, int offset) => BinaryPrimitives.ReadSingleLittleEndian(bytes[offset..]);
}

/// <summary>What a scenario's drive is made for: the compiled vehicle configuration and the rate.</summary>
internal readonly record struct VehicleDriveSetup(CompiledVehicleConfig Vehicles, int StepRateHz);

/// <summary>
/// One step's inputs of a scenario: for step index <paramref name="step"/> (0 for step 1), given each vehicle's
/// committed state before the step, fills one input per vehicle, or returns false when the stream ends before it.
/// </summary>
internal delegate bool VehicleDrive(int step, IReadOnlyList<VehicleState> committed, Span<VehicleInput> inputs);

/// <summary>One vehicle's input for a step: the buttons, and the one way its command is invalid, if any.</summary>
internal readonly record struct VehicleInput(Buttons Buttons, InvalidCommand Invalid = InvalidCommand.None);

/// <summary>How a recorded command breaks 015's rules (contracts/input-command-format.md#validation): exactly one way each.</summary>
internal enum InvalidCommand
{
    None,
    UnknownButtons,
    PitchOutOfRange,
    UnknownWeaponSlot,
    RepeatedSequence,
}

/// <summary>The four headings a scenario's vehicle spawns at, each an exact unit direction in the X–Z plane.</summary>
internal enum Heading
{
    PlusX,
    MinusX,
    PlusZ,
    MinusZ,
}

/// <summary>One spawned vehicle: its ID, its centre's X and Z, its heading, and its speed along it (the top speed when <paramref name="AtTopSpeed"/>).</summary>
internal readonly record struct VehicleSpawn(uint Id, float X, float Z, Heading Heading, float Speed, bool AtTopSpeed = false);

/// <summary>The places, speeds and the course rules of <see cref="VehicleScenarioCatalog"/>.</summary>
internal static class Course
{
    /// <summary>No button held: a neutral or coasting command.</summary>
    public const Buttons NoButtons = 0;

    /// <summary>The first reserved button bit, which makes a command invalid.</summary>
    public const Buttons ReservedButton = (Buttons)0x0200;

    /// <summary>A pitch one past +90°, out of range.</summary>
    public const short PitchOutOfRange = 16385;

    /// <summary>The lane's start and its centre line.</summary>
    public const float LaneStartX = 60f;
    public const float LaneZ = 28f;

    /// <summary>The thin wall's near face.</summary>
    public const float WallNearX = 430f;

    /// <summary>The turning pad's start, at its centre.</summary>
    public const float PadX = 70f;
    public const float PadZ = 90f;

    /// <summary>The ramp jump's start, 60 m before the lip at x = 430, inside the ramp's Z extent.</summary>
    public const float RampStartX = 370f;
    public const float RampZ = 90f;

    /// <summary>The arena's centre.</summary>
    public const float ArenaCentreX = 100f;
    public const float ArenaCentreZ = 280f;

    /// <summary>The rolling course's start, west of the rolling zone, and its line along +X.</summary>
    public const float RollingStartX = 110f;
    public const float RollingLineZ = 85f;

    /// <summary>The collision streams' length, s.</summary>
    public const double CollisionSeconds = 5.0;

    /// <summary><c>turning-circle</c>'s governor speed, m/s.</summary>
    public const double TurningSpeed = 5.0;

    /// <summary><c>ramp-jump</c>'s approach speed, m/s.</summary>
    public const double RampSpeed = 15.0;

    /// <summary><c>brake-to-stop</c> brakes from the first step that starts at this fraction of top speed.</summary>
    public const double BrakeSwitchFraction = 0.99;

    /// <summary>The speed counted as rest, m/s (US1 scenario 2).</summary>
    public const double RestSpeed = 0.1;

    /// <summary>The longest <c>brake-to-stop</c> phase, s.</summary>
    public const int BrakePhaseCapSeconds = 15;

    /// <summary>The ±X orientations' components: sin 45° and cos 45° in float.</summary>
    private const float Half = 0.70710677f;

    /// <summary>The circle the rolling course turns onto after its +X line: centre and radius, m.</summary>
    private const double CircleX = 245.0;
    private const double CircleZ = 215.0;
    private const double CircleRadius = 130.0;

    /// <summary>The rolling course's lookahead along its path, m.</summary>
    private const double Lookahead = 30.0;

    /// <summary>cos and sin of the lookahead's angle on the circle, <see cref="Lookahead"/> / <see cref="CircleRadius"/> rad, as literals.</summary>
    private const double LookaheadCos = 0.9734907396299066;
    private const double LookaheadSin = 0.22872643016236108;

    /// <summary>
    /// The steering angle below which the course may press a steering button toward that side, 4.5° in radians:
    /// at 30 Hz, where one step moves the angle 3°, the front wheels steer at most 6°.
    /// </summary>
    private const float SteerLimit = 0.07853982f;

    /// <summary>The course's dead band: the target within 1° of the heading needs no steering (sin 1°).</summary>
    private const double DeadBand = 0.01745240643728351;

    /// <summary><c>rejected-commands</c>' invalid commands, in US1 scenario 11's order.</summary>
    public static readonly InvalidCommand[] Rejections =
    [
        InvalidCommand.UnknownButtons,
        InvalidCommand.PitchOutOfRange,
        InvalidCommand.UnknownWeaponSlot,
        InvalidCommand.RepeatedSequence,
    ];

    /// <summary>The horizontal centre-of-mass speed √(vx² + vz²), in double from the float bits.</summary>
    public static double HorizontalSpeed(VehicleState vehicle)
    {
        double vx = vehicle.LinearVelocity.X, vz = vehicle.LinearVelocity.Z;
        return System.Math.Sqrt((vx * vx) + (vz * vz));
    }

    /// <summary>A heading's unit direction (x, z) and its upright orientation, a rotation about +Y.</summary>
    public static (float X, float Z, Quat Orientation) Orientation(Heading heading) => heading switch
    {
        Heading.PlusX => (1f, 0f, new Quat(0f, Half, 0f, Half)),
        Heading.MinusX => (-1f, 0f, new Quat(0f, -Half, 0f, Half)),
        Heading.MinusZ => (0f, -1f, new Quat(0f, 1f, 0f, 0f)),
        _ => (0f, 1f, Quat.Identity),
    };

    /// <summary>
    /// <c>rolling-terrain</c>'s steering for one step from the vehicle's committed state: a target 30 m ahead on the
    /// course, which follows the line z = 85 along +X until the centre reaches x = 245 and from then on (once
    /// <paramref name="circling"/> is set it stays set) the circle of radius 130 m about (245, 215), anticlockwise
    /// seen from above. When the target lies more than 1° to one side of the forward axis, that side's button is
    /// pressed, but only while the front wheels are steered less than <see cref="SteerLimit"/> to that side.
    /// </summary>
    public static Buttons RollingSteer(VehicleState vehicle, ref bool circling)
    {
        double x = vehicle.Position.X, z = vehicle.Position.Z;
        if (!circling && x >= CircleX)
        {
            circling = true;
        }

        double tx, tz;
        if (circling)
        {
            var ux = x - CircleX;
            var uz = z - CircleZ;
            var length = System.Math.Sqrt((ux * ux) + (uz * uz));
            if (length == 0.0)
            {
                (ux, uz, length) = (0.0, -1.0, 1.0);
            }

            ux /= length;
            uz /= length;

            // The radial unit vector turned anticlockwise by the lookahead's angle.
            tx = CircleX + (CircleRadius * ((ux * LookaheadCos) - (uz * LookaheadSin)));
            tz = CircleZ + (CircleRadius * ((ux * LookaheadSin) + (uz * LookaheadCos)));
        }
        else
        {
            tx = x + Lookahead;
            tz = RollingLineZ;
        }

        var forward = Quat.Forward(vehicle.Orientation);
        double fx = forward.X, fz = forward.Z;
        var dx = tx - x;
        var dz = tz - z;
        var scale = System.Math.Sqrt((fx * fx) + (fz * fz)) * System.Math.Sqrt((dx * dx) + (dz * dz));

        // Positive: the target lies to the right (local +X); the arena governor's sign (data-model.md).
        var cross = (fz * dx) - (fx * dz);
        var behind = ((fx * dx) + (fz * dz)) < 0.0;
        var steering = vehicle.Wheels.FrontLeft.SteeringAngle;
        if (cross > DeadBand * scale || (behind && cross >= 0.0))
        {
            return steering < SteerLimit ? Buttons.Right : NoButtons;
        }

        if (cross < -DeadBand * scale || behind)
        {
            return steering > -SteerLimit ? Buttons.Left : NoButtons;
        }

        return NoButtons;
    }
}
