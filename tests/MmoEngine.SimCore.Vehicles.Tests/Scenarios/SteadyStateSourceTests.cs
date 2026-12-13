using System.Collections.Concurrent;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Tests.Support;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Vehicles.Tests.Scenarios;

/// <summary>
/// The steady-state stepping source (specs/016-vehicle-physics-selection/data-model.md, Steady-state stepping
/// source; tasks.md T060, T077) that drives the lock test (US1 scenario 12, FR-034, <c>simcore vehicles
/// lockcount</c>) and the zero-allocation tests (US4 scenario 4, FR-025): <c>steady-&lt;n&gt;</c>, n vehicles in the
/// vehicle test world's arena, spawned upright at <c>SpawnCompression</c> on a 20 m ring around the arena centre,
/// each driven per step by buttons drawn from <c>SplitMix64.At(seed, counter)</c> among <c>Forward</c>,
/// <c>Back</c>, <c>Left</c> and <c>Right</c>, with sequence numbers strictly increasing from 1, and a governor that
/// turns a vehicle more than 40 m from the arena centre back toward it. The lock test's counted window is "a further
/// 1,000 steps" of a "warmed up" step, so its steps must be valid steady-state steps: every command accepted, the
/// vehicles on the arena's flat ground, the contact path exercised. These tests show it on the fixture engine.
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contracts, settled here (tasks.md T060, T077), in
/// <c>MmoEngine.SimCore.Vehicles.Server</c>: <c>new SteadyStateSource(int vehicles, CompiledConfig config,
/// CollisionWorld collision, CompiledVehicleConfig vehicleConfig, IVehicleEngine engine)</c>, which builds a
/// <c>SimWorld</c> over its last four arguments, as <c>SimWorld</c>'s vehicle constructor takes them (so the world
/// loads the engine once, and the caller of <c>IVehicleEngineFactory.Create</c> keeps the engine and disposes it),
/// and resets it to <c>steady-&lt;n&gt;</c>'s initial state at step 0. <c>Name</c> is <c>steady-&lt;n&gt;</c> and
/// <c>VehicleCount</c> is n. <c>Step()</c> computes the next step's commands from the committed state into the
/// command buffer allocated with the source, steps the world with them and returns the world's
/// <see cref="StepReport"/>; <c>Commands</c> is a <see cref="ReadOnlySpan{T}"/> of the commands the last
/// <c>Step()</c> gave, one <see cref="VehicleCommand"/> per vehicle in ascending vehicle index.
/// </para>
/// <para>
/// The arena is the vehicle test world's zone x ∈ [40, 160], z ∈ [220, 340] (data-model.md, Vehicle test world).
/// "Inside the arena's extent" is read for the chassis, not only its centre of mass: each of the chassis box's eight
/// corners (centre position + R·(0, <c>chassisOffsetY</c>, 0), the configured half-extents, R the orientation
/// normalised by |q|²), computed in <see cref="double"/> from the committed <see cref="float"/> bits, has its x and z
/// inside the zone. The states are read with <see cref="VehicleStates.Decode"/>, the tests' own reading of the
/// contract. The configuration is the committed <c>simcore/vehicles/config/default.json</c> with its step rate set
/// to the row's; the world is the committed <c>simcore/vehicles/content/vehicle-world.mmcd</c>; the engine is the
/// server's fixture with no fault.
/// </para>
/// <para>
/// Each row's run is stepped once, by the class fixture <see cref="SteadyStateRuns"/> (plan.md, T133a): one
/// <c>steady-&lt;n&gt;</c> source on its own fixture engine instance, stepped through the warm-up and the ten counted
/// windows, with every step's commands, state bytes, hash, fault and vehicle events copied out of the world's buffers.
/// <see cref="CommandsAreValidAndVehiclesStayInTheArena"/> asserts every step of that recording, and
/// <see cref="SourceIsDeterministic"/> steps only its second source, comparing it with the recording's first 1,300
/// steps. No row, step count or assertion changed.
/// </para>
/// </remarks>
public sealed class SteadyStateSourceTests(SteadyStateRuns runs) : IClassFixture<SteadyStateRuns>
{
    /// <summary>The steps each row's shared run records: the warm-up and the zero-allocation tests' ten counted windows.</summary>
    internal const int RecordedSteps = WarmupSteps + (Windows * WindowSteps);

    /// <summary>The warm-up steps before every counted window (<c>vehicles lockcount --warmup</c>).</summary>
    private const int WarmupSteps = 300;

    /// <summary>The counted windows of the zero-allocation tests, each of <see cref="WindowSteps"/> steps.</summary>
    private const int Windows = 10;

    /// <summary>The lock test's counted window, and each zero-allocation window.</summary>
    private const int WindowSteps = 1000;

    /// <summary>The arena's extent (data-model.md, Vehicle test world).</summary>
    private const double ArenaMinX = 40.0;
    private const double ArenaMaxX = 160.0;
    private const double ArenaMinZ = 220.0;
    private const double ArenaMaxZ = 340.0;

    /// <summary>The only buttons the source draws.</summary>
    private const Buttons DriveButtons = Buttons.Forward | Buttons.Back | Buttons.Left | Buttons.Right;

    /// <summary>The failures a run lists in its message; the rest are counted.</summary>
    private const int ListedFailures = 20;

    /// <summary>The committed vehicle world, decoded once; shared read-only with <see cref="SteadyStateRuns"/>.</summary>
    internal static readonly Lazy<CollisionWorld> VehicleWorld = new(() => CollisionFile.Decode(VehicleRuns.ReadVehicleWorld()));

    /// <summary>Rows <c>(vehicles, hz)</c>: <c>steady-4</c> and <c>steady-8</c>, each at 20, 30 and 60 Hz.</summary>
    public static TheoryData<int, int> Cases => TestRates.WithRateLast(4, 8);

    /// <summary>
    /// Given <c>steady-&lt;n&gt;</c> on the fixture engine at the row's rate, When it is stepped for its warm-up and the
    /// zero-allocation tests' ten counted windows (300 + 10 × 1,000 steps), the class's recorded run of the row
    /// (<see cref="SteadyStateRuns"/>), Then every step commits with no fault and no <c>vehicleInputRejections</c>
    /// event, so every command is accepted; every step carries exactly one command per vehicle, in ascending vehicle
    /// index, holding only <c>Forward</c>, <c>Back</c>, <c>Left</c> and <c>Right</c>; each vehicle's sequences strictly
    /// increase from 1, and its committed <c>lastSequence</c> is the sequence it was just given; every vehicle's chassis
    /// is inside the arena's extent at every step; and at least one vehicle contact begins.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void CommandsAreValidAndVehiclesStayInTheArena(int vehicles, int hz)
    {
        var (_, vehicleConfig) = Compiled(hz);
        var run = runs.For(vehicles, hz);
        Assert.Equal($"steady-{vehicles}", run.Name);
        Assert.Equal(vehicles, run.VehicleCount);

        var label = $"steady-{vehicles} at {hz} Hz";
        var lastSequence = new uint[vehicles];
        var failures = new List<string>();
        var failureCount = 0;
        var contactsBegun = 0;
        const int Total = WarmupSteps + (Windows * WindowSteps);
        for (var k = 1; k <= Total; k++)
        {
            Assert.True(k <= run.Steps.Count, $"{label}: the recorded run ends after {run.Steps.Count} steps, before step {k}");
            var report = run.Steps[k - 1];
            Assert.True(
                report.Fault.Code == StepFaultCode.None,
                $"{label}: step {k} faulted with {report.Fault.Code} at {report.Fault.Path}");
            Assert.Equal((uint)k, report.Step);

            void Note(string message)
            {
                failureCount++;
                if (failures.Count < ListedFailures)
                {
                    failures.Add($"step {k}: {message}");
                }
            }

            var rejections = report.VehicleInputRejections;
            for (var r = 0; r < rejections.Length; r++)
            {
                Note($"vehicle {rejections[r].VehicleId}'s command was rejected with {rejections[r].Reason}");
            }

            contactsBegun += report.VehicleContacts.Length;

            var commands = report.Commands;
            if (commands.Length != vehicles)
            {
                Note($"{commands.Length} commands, not one per vehicle ({vehicles})");
            }

            var state = VehicleStates.Decode(report.State);
            if (state.Vehicles.Count != vehicles)
            {
                Note($"the state holds {state.Vehicles.Count} vehicles, not {vehicles}");
                continue;
            }

            for (var i = 0; i < commands.Length && i < vehicles; i++)
            {
                var command = commands[i];
                if (command.VehicleIndex != i)
                {
                    Note($"command {i} is for vehicle index {command.VehicleIndex}, not {i}");
                }

                if ((command.Command.Buttons & ~DriveButtons) != 0)
                {
                    Note($"vehicle {i}'s buttons {command.Command.Buttons} hold more than Forward, Back, Left and Right");
                }

                var sequence = command.Command.Sequence;
                var wrongFirst = lastSequence[i] == 0 && sequence != 1;
                if (wrongFirst || sequence <= lastSequence[i])
                {
                    Note($"vehicle {i}'s sequence {sequence} does not increase from {lastSequence[i]}{(wrongFirst ? " (the first must be 1)" : string.Empty)}");
                }

                lastSequence[i] = sequence;
                if (state.Vehicles[i].LastSequence != sequence)
                {
                    Note($"vehicle {i}'s committed lastSequence is {state.Vehicles[i].LastSequence}, not the accepted {sequence}");
                }
            }

            foreach (var vehicle in state.Vehicles)
            {
                if (OutsideTheArena(vehicle, vehicleConfig) is { } outside)
                {
                    Note($"vehicle {vehicle.Id}'s chassis corner {outside} is outside the arena x ∈ [{ArenaMinX}, {ArenaMaxX}], z ∈ [{ArenaMinZ}, {ArenaMaxZ}]");
                }
            }
        }

        Assert.True(failureCount == 0, $"{label}: {failureCount} failures over {Total} steps, the first: {string.Join("\n", failures)}");
        Assert.True(contactsBegun > 0, $"{label}: no vehicle contact began over {Total} steps");
    }

    /// <summary>
    /// Given two <c>steady-&lt;n&gt;</c> sources on two fixture engine instances at the row's rate, the first the
    /// class's recorded run of the row (<see cref="SteadyStateRuns"/>) and the second a new source on a new instance
    /// from the same factory, When the second is stepped through the warm-up and the lock test's counted window
    /// (300 + 1,000 steps) beside the first's recorded steps, Then at every step they give identical commands,
    /// identical canonical state bytes and identical state hashes: the source is a pure function of n, the rate and the
    /// committed state, so every run of the lock and allocation tests steps the same steps.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void SourceIsDeterministic(int vehicles, int hz)
    {
        var (config, vehicleConfig) = Compiled(hz);
        var first = runs.For(vehicles, hz);
        using var secondEngine = runs.Factory.Create();
        var second = new SteadyStateSource(vehicles, config, VehicleWorld.Value, vehicleConfig, secondEngine);

        var label = $"steady-{vehicles} at {hz} Hz";
        const int Total = WarmupSteps + WindowSteps;
        for (var k = 1; k <= Total; k++)
        {
            Assert.True(k <= first.Steps.Count, $"{label}: the recorded run ends after {first.Steps.Count} steps, before step {k}");
            var a = first.Steps[k - 1];
            var b = second.Step();
            Assert.True(a.Fault.Code == StepFaultCode.None && b.Fault.Code == StepFaultCode.None, $"{label}: step {k} faulted ({a.Fault.Code}, {b.Fault.Code})");
            Assert.Equal(a.Step, b.Step);
            Assert.True(a.Commands.AsSpan().SequenceEqual(second.Commands), $"{label}: the two runs' commands differ at step {k}");
            Assert.True(a.State.AsSpan().SequenceEqual(b.State), $"{label}: the two runs' states differ at step {k}");
            Assert.True(a.Hash == b.Hash, $"{label}: the two runs' hashes differ at step {k}: {a.Hash:x16} and {b.Hash:x16}");
        }
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>The committed <c>simcore/vehicles/config/default.json</c>, compiled with its step rate set to <paramref name="hz"/>.</summary>
    internal static (CompiledConfig Config, CompiledVehicleConfig Vehicles) Compiled(int hz)
    {
        var load = SimConfigJson.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "config", "default.json"));
        Assert.Empty(load.Errors);
        var config = Assert.IsType<SimConfig>(load.Config);
        var vehicles = Assert.IsType<VehicleConfig>(load.VehicleConfig);
        config.StepRateHz = hz;
        return (CompiledConfig.Create(config), CompiledVehicleConfig.Create(vehicles, hz));
    }

    /// <summary>
    /// The first of <paramref name="vehicle"/>'s eight chassis box corners whose x or z is outside the arena, as
    /// "(x, z)", or null when every corner is inside.
    /// </summary>
    private static string? OutsideTheArena(VehicleRecord vehicle, CompiledVehicleConfig config)
    {
        var (qx, qy, qz, qw) = ((double)vehicle.Orientation.X, (double)vehicle.Orientation.Y, (double)vehicle.Orientation.Z, (double)vehicle.Orientation.W);
        var s = 2.0 / ((qx * qx) + (qy * qy) + (qz * qz) + (qw * qw));
        var r00 = 1.0 - (s * ((qy * qy) + (qz * qz)));
        var r01 = s * ((qx * qy) - (qw * qz));
        var r02 = s * ((qx * qz) + (qw * qy));
        var r20 = s * ((qx * qz) - (qw * qy));
        var r21 = s * ((qy * qz) + (qw * qx));
        var r22 = 1.0 - (s * ((qx * qx) + (qy * qy)));
        var half = config.ChassisHalfExtents;
        double offsetY = config.ChassisOffsetY;
        for (var corner = 0; corner < 8; corner++)
        {
            var lx = (corner & 1) == 0 ? -(double)half.X : half.X;
            var ly = offsetY + ((corner & 2) == 0 ? -(double)half.Y : half.Y);
            var lz = (corner & 4) == 0 ? -(double)half.Z : half.Z;
            var x = vehicle.Position.X + (r00 * lx) + (r01 * ly) + (r02 * lz);
            var z = vehicle.Position.Z + (r20 * lx) + (r21 * ly) + (r22 * lz);
            if (x < ArenaMinX || x > ArenaMaxX || z < ArenaMinZ || z > ArenaMaxZ)
            {
                return $"({x:R}, {z:R})";
            }
        }

        return null;
    }
}

/// <summary>
/// <see cref="SteadyStateSourceTests"/>' shared runs (plan.md, T133a): for each row <c>(vehicles, hz)</c>, one run of
/// <c>steady-&lt;n&gt;</c> at that rate on its own instance of the server's fixture engine with no fault, stepped through
/// the warm-up and the zero-allocation tests' ten counted windows (<see cref="SteadyStateSourceTests.RecordedSteps"/>,
/// 300 + 10 × 1,000 steps), or up to and including its first faulted step, after which the original test stepped no
/// further. Each row is recorded once, on its first use, behind its own <see cref="Lazy{T}"/>, so a failure to build or
/// step it fails that row's tests and no other. Each step's report and the commands the source gave for it are copied
/// out of the world's buffers, which the next step overwrites. The fixture writes no file and keeps no engine: each
/// run disposes its engine once recorded, and only the copies stay, read-only, for the class's tests.
/// </summary>
public sealed class SteadyStateRuns
{
    private readonly ConcurrentDictionary<(int Vehicles, int Hz), Lazy<SteadyStateRun>> _runs = new();

    /// <summary>The server's fixture factory, with no fault, that makes each run's engine.</summary>
    public IVehicleEngineFactory Factory { get; } = EngineCatalog.Create(EngineCatalog.Fixture, RepoPaths.Root);

    /// <summary>The row's run, recording it on first use.</summary>
    public SteadyStateRun For(int vehicles, int hz) =>
        _runs.GetOrAdd((vehicles, hz), row => new Lazy<SteadyStateRun>(() => Record(row.Vehicles, row.Hz))).Value;

    private SteadyStateRun Record(int vehicles, int hz)
    {
        var (config, vehicleConfig) = SteadyStateSourceTests.Compiled(hz);
        using var engine = Factory.Create();
        var source = new SteadyStateSource(vehicles, config, SteadyStateSourceTests.VehicleWorld.Value, vehicleConfig, engine);
        var steps = new List<SteadyStateStep>(SteadyStateSourceTests.RecordedSteps);
        for (var k = 1; k <= SteadyStateSourceTests.RecordedSteps; k++)
        {
            var report = source.Step();
            steps.Add(new SteadyStateStep(
                report.Step,
                report.Fault,
                report.Hash,
                report.State.ToArray(),
                source.Commands.ToArray(),
                report.Events.VehicleContacts.ToArray(),
                report.Events.VehicleInputRejections.ToArray()));
            if (report.Fault.Code != StepFaultCode.None)
            {
                break;
            }
        }

        return new SteadyStateRun(source.Name, source.VehicleCount, steps);
    }
}

/// <summary>
/// One recorded <c>steady-&lt;n&gt;</c> run: the source's <see cref="SteadyStateSource.Name"/> and
/// <see cref="SteadyStateSource.VehicleCount"/>, and its steps in order, element k − 1 holding step k.
/// </summary>
public sealed record SteadyStateRun(string Name, int VehicleCount, IReadOnlyList<SteadyStateStep> Steps);

/// <summary>
/// One recorded step: the world's <see cref="StepReport"/> fields the tests read (its step number, fault, hash, canonical
/// state bytes, the vehicle contacts that began and the vehicle input rejections), copied, and the commands the source
/// gave for the step, one per vehicle in ascending vehicle index.
/// </summary>
public sealed record SteadyStateStep(
    uint Step,
    StepFault Fault,
    ulong Hash,
    byte[] State,
    VehicleCommand[] Commands,
    VehicleContactEvent[] VehicleContacts,
    VehicleInputRejectionEvent[] VehicleInputRejections);
