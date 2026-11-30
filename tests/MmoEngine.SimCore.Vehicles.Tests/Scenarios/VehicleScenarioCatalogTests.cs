using System.Collections.Concurrent;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Scenarios;

/// <summary>
/// The named vehicle streams (FR-010, specs/016-vehicle-physics-selection/data-model.md, Vehicle scenarios;
/// research R21): <c>VehicleScenarioCatalog</c> defines the 14 streams every candidate records, each at its
/// row's rate with its row's vehicles and commands, every vehicle spawned upright at its static-equilibrium
/// compression. Three streams are recorded against the engine they run on, because their commands depend
/// on the committed state: <c>turning-circle</c>'s recording governor (US1 scenario 3), and
/// <c>brake-to-stop</c>'s and <c>ramp-jump</c>'s speed-triggered phases. Recording is deterministic. Every
/// stream here is recorded on the fixture engine with no fault (<c>fixture-1</c>).
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contracts, settled here (tasks.md T048, T069), mirroring 015's
/// <c>ScenarioCatalog</c>: <c>VehicleScenarioCatalog.Names</c> (<c>MmoEngine.SimCore.Vehicles.Server</c>), an
/// <c>IReadOnlyList&lt;string&gt;</c> of every stream's name; <c>VehicleScenarioCatalog.Get(string name)</c>,
/// the stream's definition, with
/// <c>Name</c>, <c>StepRateHz</c> (the rate the committed stream is recorded at) and
/// <c>Record(SimConfig baseConfig, VehicleConfig vehicleConfig, CollisionWorld world, IVehicleEngineFactory engines)</c>,
/// which builds the stream at its rate over <c>world</c> from copies of the two configurations,
/// stepping a server world with a fresh engine from <c>engines</c> while it records, and returns the
/// version 2 <see cref="RecordedStream"/> with the factory's identity, the vehicle rules revision and both
/// expected hashes of every step taken from that run. A step fault or a refusal is thrown.
/// </para>
/// <para>
/// The configurations are the committed <c>simcore/vehicles/config/default.json</c> (015's sections and the
/// vehicle placeholders); the world is the committed <c>simcore/vehicles/content/vehicle-world.mmcd</c>. Both
/// are opened read-only through <see cref="RepoPaths"/>, and no test writes a file. Each stream is recorded
/// once for the class and kept (a recording is immutable); <see cref="RecordingIsDeterministic"/> records each
/// one again with its own factory and compares the bytes.
/// </para>
/// <para>
/// Definitions these tests read from data-model.md and research R20: a vehicle's speed is its horizontal
/// centre-of-mass speed √(vx² + vz²), computed in <see cref="double"/> from the committed <see cref="float"/>
/// bits; the speed a step "starts" at is the speed in the committed state before it (the initial state for
/// step 1). The forward axis is local +Z, the up axis local +Y and the right axis local +X. The zones are the
/// vehicle test world's: the flat lane x ∈ [40, 440], z ∈ [16, 40]; the turning pad x ∈ [40, 100],
/// z ∈ [60, 120]; the rolling terrain x ∈ [120, 380], z ∈ [60, 180]; the arena x ∈ [40, 160], z ∈ [220, 340],
/// centre (100, 280); the thin wall's near face at x = 430 and the ramp's lip at x = 430, the ramp
/// spanning z ∈ [87, 93]. Where the table gives a distance to a feature ("40 m apart", "30 m before the
/// wall", "60 m before the lip"), the centre may stand at that distance or a chassis half-length (or, for
/// two vehicles, a chassis length) further, so the reading from the chassis face is accepted too. A
/// vehicle with no command at a step holds no button.
/// </para>
/// <para>
/// "Spawns at its static-equilibrium compression, upright" is read as: the up axis within 0.001° of world up;
/// each wheel's <c>compression</c> exactly <c>SpawnCompression</c> and its <c>contact</c> 1; and, where the
/// ground under the four wheels is level (the same height h at each wheel's attach point), the centre of
/// mass at h − attach.y + suspensionRestLength + wheelRadius − SpawnCompression, within 0.1 mm, the
/// height at which each wheel's ray meets the ground with that compression. Where the ground is not level
/// (<c>ramp-jump</c>'s start 60 m before the lip lies on the rolling terrain's fading edge), the height is not
/// asserted.
/// </para>
/// </remarks>
public sealed class VehicleScenarioCatalogTests
{
    /// <summary>The 14 named streams of data-model.md, Vehicle scenarios.</summary>
    private static readonly string[] NamedStreams =
    [
        "flat-accel-20hz",
        "flat-accel-30hz",
        "flat-accel-60hz",
        "brake-to-stop",
        "turning-circle",
        "rolling-terrain",
        "ramp-jump",
        "collide-head-on",
        "collide-side",
        "collide-rear",
        "pile-up",
        "thin-wall",
        "rejected-commands",
        "characters-and-vehicles",
    ];

    /// <summary>Each row's rate, vehicle count and character count, as the table gives them.</summary>
    private static readonly Dictionary<string, (int Hz, int Vehicles, int Characters)> Rows = new(StringComparer.Ordinal)
    {
        ["flat-accel-20hz"] = (20, 1, 0),
        ["flat-accel-30hz"] = (30, 1, 0),
        ["flat-accel-60hz"] = (60, 1, 0),
        ["brake-to-stop"] = (30, 1, 0),
        ["turning-circle"] = (30, 1, 0),
        ["rolling-terrain"] = (30, 1, 0),
        ["ramp-jump"] = (30, 1, 0),
        ["collide-head-on"] = (30, 2, 0),
        ["collide-side"] = (30, 2, 0),
        ["collide-rear"] = (30, 2, 0),
        ["pile-up"] = (30, 4, 0),
        ["thin-wall"] = (30, 1, 0),
        ["rejected-commands"] = (30, 1, 0),
        ["characters-and-vehicles"] = (30, 2, 2),
    };

    /// <summary><c>turning-circle</c>'s recording governor speed and its target speed, m/s.</summary>
    private const double GovernorSpeed = 5.0;

    /// <summary><c>ramp-jump</c>'s recorded approach speed, m/s.</summary>
    private const double RampSpeed = 15.0;

    /// <summary><c>brake-to-stop</c> switches to <c>Back</c> within this fraction of top speed (1%).</summary>
    private const double BrakeSwitchFraction = 0.99;

    /// <summary>The speed counted as rest, m/s (US1 scenario 2).</summary>
    private const double RestSpeed = 0.1;

    /// <summary>The thin wall's near face and the ramp's lip, both at x = 430.</summary>
    private const double WallNearX = 430.0;
    private const double RampLipX = 430.0;

    /// <summary>The ramp's Z extent.</summary>
    private const double RampMinZ = 87.0;
    private const double RampMaxZ = 93.0;

    /// <summary>The rolling terrain's extent.</summary>
    private const double RollingMinX = 120.0;
    private const double RollingMinZ = 60.0;
    private const double RollingMaxZ = 180.0;

    /// <summary>The arena's centre.</summary>
    private const double ArenaCentreX = 100.0;
    private const double ArenaCentreZ = 280.0;

    /// <summary>The angle within which a direction counts as aimed at a point, degrees.</summary>
    private const double AimToleranceDeg = 0.1;

    /// <summary>The tilt within which a spawned vehicle counts as upright, degrees.</summary>
    private const double UprightToleranceDeg = 0.001;

    /// <summary>How far the spawned centre may be from its SpawnCompression height, m.</summary>
    private const double HeightTolerance = 1e-4;

    private static readonly Extent Lane = new("the flat lane", 40.0, 440.0, 16.0, 40.0);
    private static readonly Extent Pad = new("the turning pad", 40.0, 100.0, 60.0, 120.0);
    private static readonly Extent Arena = new("the arena", 40.0, 160.0, 220.0, 340.0);

    /// <summary>The buttons that drive or steer a vehicle.</summary>
    private const Buttons Driving = Buttons.Forward | Buttons.Back | Buttons.Left | Buttons.Right;

    /// <summary>No button held: a neutral command, or no command.</summary>
    private const Buttons NoButtons = 0;

    /// <summary>The committed vehicle world's bytes, read once.</summary>
    private static readonly Lazy<byte[]> VehicleWorldBytes = new(VehicleRuns.ReadVehicleWorld);

    /// <summary>The committed vehicle world, decoded once.</summary>
    private static readonly Lazy<CollisionWorld> VehicleWorld = new(() => CollisionFile.Decode(VehicleWorldBytes.Value));

    /// <summary>Each stream recorded once on the fixture, by name.</summary>
    private static readonly ConcurrentDictionary<string, Lazy<RecordedStream>> Recordings = new(StringComparer.Ordinal);

    /// <summary>One row per named stream.</summary>
    public static TheoryData<string> Streams => [.. NamedStreams];

    /// <summary>
    /// FR-010, data-model.md (Vehicle scenarios): Given the catalog, When its names are read, Then they are
    /// exactly the 14 named streams, each once, and each name gives the definition of that name.
    /// </summary>
    [Fact]
    public void CatalogDefinesExactlyTheFourteenNamedStreams()
    {
        var names = VehicleScenarioCatalog.Names;

        Assert.Equal(14, names.Count);
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(NamedStreams.Order(StringComparer.Ordinal), names.Order(StringComparer.Ordinal));
        foreach (var name in NamedStreams)
        {
            Assert.Equal(name, VehicleScenarioCatalog.Get(name).Name);
        }
    }

    /// <summary>
    /// data-model.md, Vehicle scenarios, each row: Given the stream recorded on the fixture, When its header,
    /// initial state and commands are read, Then it is a version 2 stream at the row's rate (which its
    /// definition names too) with the row's vehicles and characters; every vehicle spawns upright at
    /// <c>SpawnCompression</c> with its wheels in contact; it starts where and as fast as the row says (at
    /// rest in the lane; 5 m/s on the pad; top speed 30 m before the thin wall; 60 m before the lip; two
    /// vehicles 40 m apart facing at 8 m/s each; one at rest broadside with one at 8 m/s aimed at it; two in
    /// line at 12 and 4 m/s, the faster behind; four converging on the arena centre at 8 m/s); its commands
    /// are the row's (<c>Forward</c> for 10 s; <c>Right</c> held 15 s; <c>Forward</c> for the first 30 s of the
    /// rolling run; only <c>Forward</c> and <c>Back</c> to brake; only <c>Forward</c> to the ramp, 8 s; no drive
    /// or steering while coasting; <c>Forward</c> into the wall); every command is valid except in
    /// <c>rejected-commands</c>, which holds each of 015's four rejections between valid commands.
    /// </summary>
    [Theory]
    [MemberData(nameof(Streams))]
    public void EachStreamHasItsRateVehiclesAndCommands(string name)
    {
        var stream = Recorded(name);
        var (hz, vehicleCount, characterCount) = Rows[name];

        Assert.Equal(RecordedStream.FormatVersion, stream.Version);
        Assert.Equal(hz, stream.StepHz);
        Assert.Equal(hz, VehicleScenarioCatalog.Get(name).StepRateHz);
        Assert.Equal(vehicleCount, stream.VehicleCount);
        Assert.Equal(characterCount, stream.CharacterCount);
        var vehicleConfig = Assert.IsType<VehicleConfig>(stream.VehicleConfig);
        var compiled = CompiledVehicleConfig.Create(vehicleConfig, stream.StepHz);
        var initial = VehicleStates.Decode(stream.InitialState.Span);
        Assert.Equal(vehicleCount, initial.Vehicles.Count);
        Assert.Equal(characterCount, initial.CharacterCount);

        var failures = new List<string>();
        foreach (var vehicle in initial.Vehicles)
        {
            SpawnPose(vehicle, compiled, failures);
        }

        RowFacts(name, stream, initial, compiled, failures);
        if (name == "rejected-commands")
        {
            RejectionsBetweenValidCommands(stream, initial, failures);
        }
        else
        {
            EveryCommandIsValid(stream, initial, failures);
        }

        Assert.True(failures.Count == 0, $"{name}: {failures.Count} failures, the first: {string.Join("\n", failures.Take(20))}");
    }

    /// <summary>
    /// US1 scenario 3's recording governor: Given <c>turning-circle</c> recorded on the fixture, and its
    /// committed states from running it again on a fresh fixture (whose hashes equal the stream's expected
    /// hashes, so they are the states the recording read), When each step's command is read beside the
    /// speed the step starts at, Then the command holds <c>Right</c> and <c>Forward</c> on exactly the steps
    /// that start below 5 m/s and <c>Right</c> alone on every other step, and both kinds of step occur.
    /// </summary>
    [Fact]
    public void TurningCircleGovernorPressesForwardExactlyOnStepsThatStartBelowFiveMetresPerSecond()
    {
        var (stream, run) = RecordedAndRun("turning-circle");

        var failures = new List<string>();
        var pressed = 0;
        var released = 0;
        for (var i = 0; i < stream.Steps.Count; i++)
        {
            var speed = HorizontalSpeed(StartOf(run, i).Vehicles[0]);
            var below = speed < GovernorSpeed;
            var expected = below ? Buttons.Right | Buttons.Forward : Buttons.Right;
            var held = Held(stream.Steps[i], 0);
            if (held != expected)
            {
                failures.Add($"step {stream.Steps[i].Step} starts at {speed} m/s and holds {held}, not {expected}");
            }

            if (below)
            {
                pressed++;
            }
            else
            {
                released++;
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count} failures, the first: {string.Join("\n", failures.Take(20))}");
        Assert.True(pressed > 0 && released > 0, $"{pressed} steps start below {GovernorSpeed} m/s and {released} do not; the governor must do both");
    }

    /// <summary>
    /// data-model.md, Vehicle scenarios, the speed-triggered phases, each read against the committed states
    /// of a fresh fixture run of the recorded stream (equal to its expected hashes). Given
    /// <c>brake-to-stop</c>, Then every step before the first one that starts within 1% of top speed holds
    /// <c>Forward</c> alone; that step and every step up to the first one that ends at rest (below 0.1 m/s)
    /// hold <c>Back</c> alone; the stream ends exactly ⌈1 s × rate⌉ steps after that step; and none of those
    /// last steps holds <c>Forward</c>. Given <c>ramp-jump</c>, Then it holds 8 s of steps; <c>Forward</c>
    /// alone is held on exactly the steps that start below 15 m/s and nothing on the others, so the first
    /// step that starts at 15 m/s switches from full throttle to the hold; and that switch comes while the
    /// chassis centre is still before the lip.
    /// </summary>
    [Fact]
    public void BrakeToStopAndRampJumpSwitchPhaseAtTheirRecordedSpeeds()
    {
        var failures = new List<string>();

        var (brake, brakeRun) = RecordedAndRun("brake-to-stop");
        var top = (double)CompiledVehicleConfig.Create(Assert.IsType<VehicleConfig>(brake.VehicleConfig), brake.StepHz).TopSpeed;
        int? switchIndex = null;
        int? restIndex = null;
        for (var i = 0; i < brake.Steps.Count; i++)
        {
            var speed = HorizontalSpeed(StartOf(brakeRun, i).Vehicles[0]);
            var held = Held(brake.Steps[i], 0);
            var step = brake.Steps[i].Step;
            if (switchIndex is null && speed >= BrakeSwitchFraction * top)
            {
                switchIndex = i;
            }

            if (switchIndex is null)
            {
                Expect(held, Buttons.Forward, $"brake-to-stop step {step}, starting at {speed} m/s, before the switch", failures);
            }
            else if (restIndex is null)
            {
                Expect(held, Buttons.Back, $"brake-to-stop step {step}, from the switch until at rest", failures);
                if (HorizontalSpeed(brakeRun.Steps[i].Decoded.Vehicles[0]) < RestSpeed)
                {
                    restIndex = i;
                }
            }
            else if ((held & Buttons.Forward) != 0)
            {
                failures.Add($"brake-to-stop step {step}, in the second after rest, holds {held}, which includes Forward");
            }
        }

        var switchAt = switchIndex ?? -1;
        var restAt = restIndex ?? -1;
        Assert.True(switchAt >= 0, $"brake-to-stop: no step starts within 1% of top speed ({BrakeSwitchFraction * top} m/s)");
        Assert.True(restAt >= 0, $"brake-to-stop: no step from the switch at step {brake.Steps[switchAt].Step} ends below {RestSpeed} m/s");
        var afterRest = brake.Steps.Count - (restAt + 1);
        Assert.True(
            afterRest == brake.StepHz,
            $"brake-to-stop: the vehicle is at rest at step {brake.Steps[restAt].Step}, and the stream ends {afterRest} steps later, not {brake.StepHz} (1 s)");

        var (ramp, rampRun) = RecordedAndRun("ramp-jump");
        Assert.Equal(8 * ramp.StepHz, ramp.Steps.Count);
        int? holdIndex = null;
        for (var i = 0; i < ramp.Steps.Count; i++)
        {
            var start = StartOf(rampRun, i).Vehicles[0];
            var speed = HorizontalSpeed(start);
            var below = speed < RampSpeed;
            if (holdIndex is null && !below)
            {
                holdIndex = i;
                if (!(start.Position.X < RampLipX))
                {
                    failures.Add($"ramp-jump switches to the hold at step {ramp.Steps[i].Step} with the chassis centre at x = {start.Position.X}, not before the lip at x = {RampLipX}");
                }
            }

            Expect(Held(ramp.Steps[i], 0), below ? Buttons.Forward : NoButtons, $"ramp-jump step {ramp.Steps[i].Step}, starting at {speed} m/s", failures);
        }

        Assert.True(holdIndex is not null, $"ramp-jump: no step starts at {RampSpeed} m/s or faster");
        Assert.True(failures.Count == 0, $"{failures.Count} failures, the first: {string.Join("\n", failures.Take(20))}");
    }

    /// <summary>
    /// Given each named stream recorded on the fixture, When it is recorded again with a fresh fixture
    /// factory from the same configurations and world, Then the two encodings are the same bytes.
    /// </summary>
    [Theory]
    [MemberData(nameof(Streams))]
    public void RecordingIsDeterministic(string name)
    {
        var first = Recorded(name).Encode();
        var second = Record(name).Encode();

        Assert.True(first.Length == second.Length, $"{name}: the recordings are {first.Length} and {second.Length} bytes");
        var differs = 0;
        while (differs < first.Length && first[differs] == second[differs])
        {
            differs++;
        }

        Assert.True(differs == first.Length, $"{name}: the recordings first differ at byte {differs} of {first.Length}");
    }

    // ---------------------------------------------------------------- row facts

    /// <summary>Adds a failure for each of the row's start positions, speeds and commands that differs from the table.</summary>
    private static void RowFacts(string name, RecordedStream stream, VehicleStateRecord initial, CompiledVehicleConfig compiled, List<string> failures)
    {
        var hz = stream.StepHz;
        var vehicles = initial.Vehicles;
        var halfLength = (double)compiled.ChassisHalfExtents.Z;
        switch (name)
        {
            case "flat-accel-20hz":
            case "flat-accel-30hz":
            case "flat-accel-60hz":
                InExtent(vehicles[0], Lane, failures);
                AlongX(vehicles[0], failures);
                AtRest(vehicles[0], failures);
                StepCount(stream, 10 * hz, failures);
                EveryStepHolds(stream, 0, b => b == Buttons.Forward, "Forward alone", failures);
                break;

            case "brake-to-stop":
                InExtent(vehicles[0], Lane, failures);
                AlongX(vehicles[0], failures);
                EveryStepHolds(stream, 0, b => b is Buttons.Forward or Buttons.Back or NoButtons, "Forward alone, Back alone or nothing", failures);
                break;

            case "turning-circle":
                InExtent(vehicles[0], Pad, failures);
                MovingAlongForward(vehicles[0], GovernorSpeed, failures);
                StepCount(stream, 15 * hz, failures);
                EveryStepHolds(stream, 0, b => b is Buttons.Right or (Buttons.Right | Buttons.Forward), "Right, with or without Forward", failures);
                break;

            case "rolling-terrain":
                Facing(vehicles[0], 1.0, 0.0, "+X", failures);
                if (!(vehicles[0].Position.X <= RollingMinX && vehicles[0].Position.Z > RollingMinZ && vehicles[0].Position.Z < RollingMaxZ))
                {
                    failures.Add($"rolling-terrain starts at ({vehicles[0].Position.X}, {vehicles[0].Position.Z}), not at or west of the rolling zone's west edge x = {RollingMinX} within z ∈ ({RollingMinZ}, {RollingMaxZ}), so its +X run does not cross the zone");
                }

                if (stream.Steps.Count < 30 * hz)
                {
                    failures.Add($"rolling-terrain holds {stream.Steps.Count} steps, fewer than 30 s ({30 * hz})");
                }

                EveryStepHolds(stream, 0, b => (b & Buttons.Forward) != 0 && (b & Buttons.Back) == 0, "Forward without Back", failures, 30 * hz);
                break;

            case "ramp-jump":
                Facing(vehicles[0], 1.0, 0.0, "+X", failures);
                Between($"ramp-jump's distance to the lip at x = {RampLipX}", RampLipX - vehicles[0].Position.X, 60.0, 60.0 + halfLength, failures);
                Between("ramp-jump's z, inside the ramp's", vehicles[0].Position.Z, RampMinZ, RampMaxZ, failures);
                StepCount(stream, 8 * hz, failures);
                EveryStepHolds(stream, 0, b => b is Buttons.Forward or NoButtons, "Forward alone or nothing", failures);
                break;

            case "collide-head-on":
                foreach (var vehicle in vehicles)
                {
                    InExtent(vehicle, Arena, failures);
                    MovingAlongForward(vehicle, 8.0, failures);
                }

                AimedAt(vehicles[0], vehicles[1].Position.X, vehicles[1].Position.Z, failures);
                AimedAt(vehicles[1], vehicles[0].Position.X, vehicles[0].Position.Z, failures);
                Between("collide-head-on's distance between the centres", Distance(vehicles[0], vehicles[1]), 40.0, 40.0 + (2.0 * halfLength), failures);
                Coasting(stream, failures);
                break;

            case "collide-side":
                {
                    foreach (var vehicle in vehicles)
                    {
                        InExtent(vehicle, Arena, failures);
                    }

                    var resting = vehicles.Where(v => Speed(v) == 0.0).ToList();
                    var moving = vehicles.Where(v => Speed(v) != 0.0).ToList();
                    if (resting.Count != 1 || moving.Count != 1)
                    {
                        failures.Add($"collide-side's speeds are {string.Join(" and ", vehicles.Select(Speed))} m/s, not one at rest and one moving");
                        break;
                    }

                    var struck = resting[0];
                    var striker = moving[0];

                    AtRest(struck, failures);
                    MovingAlongForward(striker, 8.0, failures);
                    AimedAt(striker, struck.Position.X, struck.Position.Z, failures);
                    var dot = DotXz(HorizontalForward(struck), HorizontalForward(striker));
                    if (!(System.Math.Abs(dot) <= 1e-6))
                    {
                        failures.Add($"collide-side's striker is not broadside to the struck vehicle: their forward axes' dot product is {dot}, not 0");
                    }

                    Coasting(stream, failures);
                    break;
                }

            case "collide-rear":
                {
                    foreach (var vehicle in vehicles)
                    {
                        InExtent(vehicle, Arena, failures);
                    }

                    var fastest = vehicles.Where(v => System.Math.Abs(Speed(v) - 12.0) <= 1e-5).ToList();
                    var slowest = vehicles.Where(v => System.Math.Abs(Speed(v) - 4.0) <= 1e-5).ToList();
                    if (fastest.Count != 1 || slowest.Count != 1)
                    {
                        failures.Add($"collide-rear's speeds are {string.Join(" and ", vehicles.Select(Speed))} m/s, not 12 and 4");
                        break;
                    }

                    var fast = fastest[0];
                    var slow = slowest[0];

                    MovingAlongForward(fast, 12.0, failures);
                    MovingAlongForward(slow, 4.0, failures);
                    var dot = DotXz(HorizontalForward(fast), HorizontalForward(slow));
                    if (!(dot >= 1.0 - 1e-6))
                    {
                        failures.Add($"collide-rear's vehicles do not share a heading: their forward axes' dot product is {dot}, not 1");
                    }

                    AimedAt(fast, slow.Position.X, slow.Position.Z, failures);
                    Coasting(stream, failures);
                    break;
                }

            case "pile-up":
                foreach (var vehicle in vehicles)
                {
                    InExtent(vehicle, Arena, failures);
                    MovingAlongForward(vehicle, 8.0, failures);
                    AimedAt(vehicle, ArenaCentreX, ArenaCentreZ, failures);
                }

                Coasting(stream, failures);
                break;

            case "thin-wall":
                InExtent(vehicles[0], Lane, failures);
                Facing(vehicles[0], 1.0, 0.0, "+X", failures);
                MovingAlongForward(vehicles[0], compiled.TopSpeed, failures);
                Between($"thin-wall's distance to the wall's near face at x = {WallNearX}", WallNearX - vehicles[0].Position.X, 30.0, 30.0 + halfLength, failures);
                Between("thin-wall's z, inside the wall's extent", vehicles[0].Position.Z, 18.0, 38.0, failures);
                EveryStepHolds(stream, 0, b => b == Buttons.Forward, "Forward alone", failures);
                break;

            case "rejected-commands":
                break;

            case "characters-and-vehicles":
                foreach (var vehicle in vehicles)
                {
                    InExtent(vehicle, Arena, failures);
                }

                break;

            default:
                failures.Add($"no row of the table is named '{name}'");
                break;
        }
    }

    /// <summary>
    /// Adds a failure unless vehicle 0's commands, validated in order by 015's rules against its last applied
    /// sequence, include each of the four rejections, and every rejected command has an accepted command
    /// immediately before and after it.
    /// </summary>
    private static void RejectionsBetweenValidCommands(RecordedStream stream, VehicleStateRecord initial, List<string> failures)
    {
        var weaponSlots = stream.Config.Input!.WeaponSlots;
        var last = initial.Vehicles[0].LastSequence;
        var seen = new HashSet<InputRejection>();
        var verdicts = new List<(uint Step, InputRejection Rejection)>();
        foreach (var step in stream.Steps)
        {
            foreach (var command in step.VehicleCommands.Where(c => c.VehicleIndex == 0))
            {
                var rejection = InputValidator.Validate(command.Command, last, weaponSlots);
                verdicts.Add((step.Step, rejection));
                if (rejection == InputRejection.None)
                {
                    last = command.Command.Sequence;
                }
                else
                {
                    seen.Add(rejection);
                }
            }
        }

        InputRejection[] kinds =
        [
            InputRejection.SequenceNotIncreasing,
            InputRejection.UnknownButtons,
            InputRejection.PitchOutOfRange,
            InputRejection.UnknownWeaponSlot,
        ];
        foreach (var kind in kinds.Where(k => !seen.Contains(k)))
        {
            failures.Add($"rejected-commands holds no command rejected with {kind}");
        }

        for (var i = 0; i < verdicts.Count; i++)
        {
            if (verdicts[i].Rejection == InputRejection.None)
            {
                continue;
            }

            var validBefore = i > 0 && verdicts[i - 1].Rejection == InputRejection.None;
            var validAfter = i + 1 < verdicts.Count && verdicts[i + 1].Rejection == InputRejection.None;
            if (!validBefore || !validAfter)
            {
                failures.Add($"rejected-commands' command at step {verdicts[i].Step} ({verdicts[i].Rejection}) is not between two valid commands");
            }
        }
    }

    /// <summary>Adds a failure for each vehicle command 015's rules reject, validated per vehicle in order against its last applied sequence.</summary>
    private static void EveryCommandIsValid(RecordedStream stream, VehicleStateRecord initial, List<string> failures)
    {
        var weaponSlots = stream.Config.Input!.WeaponSlots;
        var last = initial.Vehicles.Select(v => v.LastSequence).ToArray();
        foreach (var step in stream.Steps)
        {
            foreach (var command in step.VehicleCommands)
            {
                if (command.VehicleIndex >= last.Length)
                {
                    failures.Add($"step {step.Step}: a command to vehicle index {command.VehicleIndex}, beyond the stream's {last.Length} vehicles");
                    continue;
                }

                var rejection = InputValidator.Validate(command.Command, last[command.VehicleIndex], weaponSlots);
                if (rejection != InputRejection.None)
                {
                    failures.Add($"step {step.Step}: vehicle index {command.VehicleIndex}'s command is rejected with {rejection}");
                    continue;
                }

                last[command.VehicleIndex] = command.Command.Sequence;
            }
        }
    }

    // ---------------------------------------------------------------- spawn and start facts

    /// <summary>Adds a failure unless <paramref name="vehicle"/> spawns upright at <c>SpawnCompression</c> (see the class remarks).</summary>
    private static void SpawnPose(VehicleRecord vehicle, CompiledVehicleConfig compiled, List<string> failures)
    {
        var tilt = SyntheticTrajectories.TiltDegrees(vehicle.Orientation);
        if (!(tilt <= UprightToleranceDeg))
        {
            failures.Add($"vehicle {vehicle.Id} spawns tilted {tilt}° from world up, not upright");
        }

        for (var w = 0; w < 4; w++)
        {
            var wheel = vehicle.Wheels[w];
            if (BitConverter.SingleToUInt32Bits(wheel.Compression) != BitConverter.SingleToUInt32Bits(compiled.SpawnCompression) || wheel.Contact != 1)
            {
                failures.Add($"vehicle {vehicle.Id} wheel {w} spawns at compression {wheel.Compression} with contact {wheel.Contact}, not SpawnCompression {compiled.SpawnCompression} in contact");
            }
        }

        var grounds = new float[4];
        for (var w = 0; w < 4; w++)
        {
            var attach = compiled.WheelAttach[w];
            var (x, _, z) = Rotate(vehicle.Orientation, attach.X, attach.Y, attach.Z);
            grounds[w] = VehicleWorld.Value.HeightAt((float)(vehicle.Position.X + x), (float)(vehicle.Position.Z + z));
        }

        if (grounds.Any(g => g != grounds[0]))
        {
            return;
        }

        for (var w = 0; w < 4; w++)
        {
            var expected = (double)grounds[0] - compiled.WheelAttach[w].Y + compiled.SuspensionRestLength + compiled.WheelRadius - compiled.SpawnCompression;
            if (!(System.Math.Abs(vehicle.Position.Y - expected) <= HeightTolerance))
            {
                failures.Add($"vehicle {vehicle.Id}'s centre spawns at y = {vehicle.Position.Y}, not {expected}, where wheel {w}'s ray meets the level ground at y = {grounds[0]} with SpawnCompression");
            }
        }
    }

    private static void InExtent(VehicleRecord vehicle, Extent extent, List<string> failures)
    {
        var (x, _, z) = vehicle.Position;
        if (!(x >= extent.MinX && x <= extent.MaxX && z >= extent.MinZ && z <= extent.MaxZ))
        {
            failures.Add($"vehicle {vehicle.Id} starts at ({x}, {z}), outside {extent.Name} (x ∈ [{extent.MinX}, {extent.MaxX}], z ∈ [{extent.MinZ}, {extent.MaxZ}])");
        }
    }

    /// <summary>Adds a failure unless the vehicle's forward axis lies along the X axis (either way): the lane's length.</summary>
    private static void AlongX(VehicleRecord vehicle, List<string> failures)
    {
        var (fx, fz) = HorizontalForward(vehicle);
        if (!(System.Math.Abs(fx) >= 1.0 - 1e-6))
        {
            failures.Add($"vehicle {vehicle.Id} faces ({fx}, {fz}) in the horizontal plane, not along the lane's X axis");
        }
    }

    private static void Facing(VehicleRecord vehicle, double x, double z, string label, List<string> failures)
    {
        var (fx, fz) = HorizontalForward(vehicle);
        if (!(((fx * x) + (fz * z)) >= 1.0 - 1e-6))
        {
            failures.Add($"vehicle {vehicle.Id} faces ({fx}, {fz}) in the horizontal plane, not {label}");
        }
    }

    private static void AtRest(VehicleRecord vehicle, List<string> failures)
    {
        var (vx, vy, vz) = vehicle.LinearVelocity;
        var (wx, wy, wz) = vehicle.AngularVelocity;
        if (vx != 0f || vy != 0f || vz != 0f || wx != 0f || wy != 0f || wz != 0f)
        {
            failures.Add($"vehicle {vehicle.Id} starts with linear velocity ({vx}, {vy}, {vz}) and angular velocity ({wx}, {wy}, {wz}), not at rest");
        }
    }

    /// <summary>Adds a failure unless the vehicle moves at <paramref name="speed"/> m/s along its forward axis.</summary>
    private static void MovingAlongForward(VehicleRecord vehicle, double speed, List<string> failures)
    {
        var (fx, fy, fz) = Forward(vehicle.Orientation);
        var (vx, vy, vz) = vehicle.LinearVelocity;
        var off = System.Math.Sqrt(Square(vx - (speed * fx)) + Square(vy - (speed * fy)) + Square(vz - (speed * fz)));
        var actual = Speed(vehicle);
        var scale = System.Math.Max(1.0, speed);
        if (!(System.Math.Abs(actual - speed) <= 1e-5 * scale) || !(off <= 1e-4 * scale))
        {
            failures.Add($"vehicle {vehicle.Id} starts at ({vx}, {vy}, {vz}) m/s ({actual} m/s), not {speed} m/s along its forward axis ({fx}, {fy}, {fz})");
        }
    }

    /// <summary>Adds a failure unless the vehicle's horizontal forward axis points at (<paramref name="x"/>, <paramref name="z"/>) within 0.1°.</summary>
    private static void AimedAt(VehicleRecord vehicle, double x, double z, List<string> failures)
    {
        var dx = x - vehicle.Position.X;
        var dz = z - vehicle.Position.Z;
        var length = System.Math.Sqrt((dx * dx) + (dz * dz));
        var (fx, fz) = HorizontalForward(vehicle);
        var cos = length == 0.0 ? -1.0 : ((fx * dx) + (fz * dz)) / length;
        if (!(cos >= System.Math.Cos(AimToleranceDeg * System.Math.PI / 180.0)))
        {
            failures.Add($"vehicle {vehicle.Id} at ({vehicle.Position.X}, {vehicle.Position.Z}) faces ({fx}, {fz}), not at ({x}, {z})");
        }
    }

    private static void Between(string what, double value, double min, double max, List<string> failures)
    {
        if (!(value >= min && value <= max))
        {
            failures.Add($"{what} is {value}, outside [{min}, {max}]");
        }
    }

    private static void StepCount(RecordedStream stream, int expected, List<string> failures)
    {
        if (stream.Steps.Count != expected)
        {
            failures.Add($"the stream holds {stream.Steps.Count} steps, not {expected}");
        }
    }

    /// <summary>
    /// Adds a failure for each of the first <paramref name="count"/> steps (every step when null) whose
    /// buttons held by vehicle <paramref name="vehicleIndex"/> do not satisfy <paramref name="allowed"/>.
    /// </summary>
    private static void EveryStepHolds(RecordedStream stream, int vehicleIndex, Func<Buttons, bool> allowed, string description, List<string> failures, int? count = null)
    {
        var steps = System.Math.Min(count ?? stream.Steps.Count, stream.Steps.Count);
        for (var i = 0; i < steps; i++)
        {
            var held = Held(stream.Steps[i], vehicleIndex);
            if (!allowed(held))
            {
                failures.Add($"step {stream.Steps[i].Step}: vehicle index {vehicleIndex} holds {held}, not {description}");
            }
        }
    }

    /// <summary>Adds a failure for each command that drives or steers: a coasting vehicle holds none of Forward, Back, Left and Right.</summary>
    private static void Coasting(RecordedStream stream, List<string> failures)
    {
        foreach (var step in stream.Steps)
        {
            foreach (var command in step.VehicleCommands.Where(c => (c.Command.Buttons & Driving) != 0))
            {
                failures.Add($"step {step.Step}: coasting vehicle index {command.VehicleIndex} holds {command.Command.Buttons}");
            }
        }
    }

    private static void Expect(Buttons held, Buttons expected, string where, List<string> failures)
    {
        if (held != expected)
        {
            failures.Add($"{where} holds {held}, not {expected}");
        }
    }

    // ---------------------------------------------------------------- recording and running

    /// <summary>The stream <paramref name="name"/> recorded once on the fixture for this class.</summary>
    private static RecordedStream Recorded(string name) =>
        Recordings.GetOrAdd(name, static n => new Lazy<RecordedStream>(() => Record(n))).Value;

    /// <summary>
    /// The stream <paramref name="name"/> recorded on a fresh fixture factory with no fault, from the
    /// committed configurations, over the committed vehicle world.
    /// </summary>
    private static RecordedStream Record(string name)
    {
        var load = SimConfigJson.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "config", "default.json"));
        Assert.Empty(load.Errors);
        var config = Assert.IsType<SimConfig>(load.Config);
        var vehicles = Assert.IsType<VehicleConfig>(load.VehicleConfig);
        return VehicleScenarioCatalog.Get(name).Record(config, vehicles, VehicleWorld.Value, EngineCatalog.Create("fixture", RepoPaths.Root));
    }

    /// <summary>
    /// The recorded stream and its run on a fresh fixture, whose every step's full and version 1 part hash
    /// equal the stream's expected hashes, so its states are the ones the recording read.
    /// </summary>
    private static (RecordedStream Stream, VehicleRun Run) RecordedAndRun(string name)
    {
        var stream = Recorded(name);
        var run = VehicleRuns.Run(stream.Encode(), VehicleWorldBytes.Value, EngineCatalog.Create("fixture", RepoPaths.Root));
        Assert.Equal(stream.Steps.Count, run.Steps.Count);
        Assert.Equal(stream.Steps.Select(s => s.ExpectedHash), run.Hashes);
        Assert.Equal(stream.Steps.Select(s => s.ExpectedV1PartHash), run.V1PartHashes);
        Assert.Equal(EngineCatalog.Create("fixture", RepoPaths.Root).Identity, stream.Engine);
        return (stream, run);
    }

    /// <summary>The committed state step index <paramref name="i"/> starts from: the initial state for the first step.</summary>
    private static VehicleStateRecord StartOf(VehicleRun run, int i) => i == 0 ? run.Initial : run.Steps[i - 1].Decoded;

    /// <summary>The buttons vehicle <paramref name="vehicleIndex"/> holds at <paramref name="step"/>: none when it has no command.</summary>
    private static Buttons Held(RecordedStep step, int vehicleIndex)
    {
        foreach (var command in step.VehicleCommands)
        {
            if (command.VehicleIndex == vehicleIndex)
            {
                return command.Command.Buttons;
            }
        }

        return NoButtons;
    }

    // ---------------------------------------------------------------- geometry, in double from the float bits

    /// <summary>The horizontal centre-of-mass speed √(vx² + vz²).</summary>
    private static double HorizontalSpeed(VehicleRecord vehicle)
    {
        double vx = vehicle.LinearVelocity.X, vz = vehicle.LinearVelocity.Z;
        return System.Math.Sqrt((vx * vx) + (vz * vz));
    }

    /// <summary>The speed |v| in three dimensions.</summary>
    private static double Speed(VehicleRecord vehicle)
    {
        double vx = vehicle.LinearVelocity.X, vy = vehicle.LinearVelocity.Y, vz = vehicle.LinearVelocity.Z;
        return System.Math.Sqrt((vx * vx) + (vy * vy) + (vz * vz));
    }

    private static double Distance(VehicleRecord a, VehicleRecord b) =>
        System.Math.Sqrt(Square(b.Position.X - (double)a.Position.X) + Square(b.Position.Y - (double)a.Position.Y) + Square(b.Position.Z - (double)a.Position.Z));

    /// <summary>The forward axis, local +Z rotated by the orientation (normalised by |q|²).</summary>
    private static (double X, double Y, double Z) Forward((float X, float Y, float Z, float W) q) => Rotate(q, 0.0, 0.0, 1.0);

    /// <summary>The forward axis's horizontal part, normalised; (0, 0) when it is vertical.</summary>
    private static (double X, double Z) HorizontalForward(VehicleRecord vehicle)
    {
        var (fx, _, fz) = Forward(vehicle.Orientation);
        var length = System.Math.Sqrt((fx * fx) + (fz * fz));
        return length == 0.0 ? (0.0, 0.0) : (fx / length, fz / length);
    }

    private static double DotXz((double X, double Z) a, (double X, double Z) b) => (a.X * b.X) + (a.Z * b.Z);

    /// <summary>(<paramref name="x"/>, <paramref name="y"/>, <paramref name="z"/>) rotated by <paramref name="q"/>, normalised by |q|².</summary>
    private static (double X, double Y, double Z) Rotate((float X, float Y, float Z, float W) q, double x, double y, double z)
    {
        double qx = q.X, qy = q.Y, qz = q.Z, qw = q.W;
        var n = (qx * qx) + (qy * qy) + (qz * qz) + (qw * qw);
        var tx = 2.0 * ((qy * z) - (qz * y));
        var ty = 2.0 * ((qz * x) - (qx * z));
        var tz = 2.0 * ((qx * y) - (qy * x));
        return (
            x + (((qw * tx) + ((qy * tz) - (qz * ty))) / n),
            y + (((qw * ty) + ((qz * tx) - (qx * tz))) / n),
            z + (((qw * tz) + ((qx * ty) - (qy * tx))) / n));
    }

    private static double Square(double value) => value * value;

    /// <summary>A rectangle of the vehicle test world in the X–Z plane.</summary>
    private readonly record struct Extent(string Name, double MinX, double MaxX, double MinZ, double MaxZ);
}
