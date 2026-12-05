using System.Buffers.Binary;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Movement;
using MmoEngine.SimCore.Projectiles;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Tests.Vehicles.Config;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.Weapons;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Tests.Allocation;

/// <summary>
/// The core's part of US4 scenario 4 (FR-025, SC-005; tasks.md T103): the vehicle stages every candidate shares, the
/// wheel model (V2), the contact derivation (V5) and the version 2 serialisation of the committed state with its
/// vehicle events, allocate nothing in a warmed-up <c>SimWorld.Step</c> at the vehicle counts where their cost grows:
/// 64 vehicles (2,016 pairs) and 256 (32,640 pairs), the largest <c>vehicles.maxVehicles</c>
/// (specs/016-vehicle-physics-selection/plan.md, the cost table and Allocations). The engine is
/// <see cref="FakeVehicleEngine"/> without recording, whose <c>Step</c> allocates nothing, so every byte a window
/// counts is the core's. It measures with 015's rule (<see cref="ZeroAllocation"/>): ten counted windows of 1,000
/// steps, every one exactly 0 bytes, with one rerun of all ten when exactly one window of the first measurement is not.
/// </summary>
/// <remarks>
/// <para>
/// The world is <see cref="VehicleWorlds.Flat"/> (the 128 m square, [−64, 64] in X and Z) with the contract's
/// placeholders, <c>maxVehicles</c> set to the row's count, at the row's rate. The vehicles stand in pairs, one pair
/// per cell of a grid of 16 columns 7 m apart along X (x = −52.5 to 52.5) and n / 32 rows 14 m apart along Z,
/// centred on the origin: in each cell, vehicle 2p + 1 three metres behind the cell centre facing +Z (the identity
/// orientation) and vehicle 2p + 2 three metres ahead of it facing −Z (a half turn about +Y), so the two chassis
/// boxes (4.5 m long) face each other 1.5 m apart, every vehicle upright, at rest, at the spawn compression with its
/// four wheels in contact. Every step gives every vehicle a <c>Forward</c> command with the next sequence, so the
/// pairs drive at each other and their contacts begin within about 0.6 s at every rate; the fake engine has no
/// contact and never turns a body, so they then drive through each other.
/// </para>
/// <para>
/// A pass is 1.5 s, (3 × hz) / 2 steps from that state: each vehicle travels at most about 4.5 m, so every chassis
/// stays inside its cell's lane, far from the square's edge, and no step faults. A pass that ends inside a window, or
/// before it, is restarted with <c>SimWorld.Reset</c> to the same state (sequences start again from 1), which is not
/// counted, as 015's <c>StepAllocationTests</c> restarts its <c>StepCase</c>. Two whole passes warm the step up.
/// </para>
/// </remarks>
[Collection(ZeroAllocationCollection.Name)]
public sealed class VehicleStageAllocationTests
{
    private const ulong Salt = 7;

    /// <summary>The grid's columns along X; the rows along Z are the pairs over this.</summary>
    private const int Columns = 16;

    /// <summary>The distance between the grid's columns along X, m.</summary>
    private const float ColumnSpacing = 7f;

    /// <summary>The distance between the grid's rows along Z, m.</summary>
    private const float RowSpacing = 14f;

    /// <summary>Each vehicle's distance from its cell centre along Z, m: the pair's centres are 6 m apart.</summary>
    private const float HalfGap = 3f;

    /// <summary>The whole passes run before the first counted window.</summary>
    private const int WarmUpPasses = 2;

    /// <summary>The window index a warm-up step is recorded under: none.</summary>
    private const int NotCounted = -1;

    /// <summary>Facing +Z: the identity orientation.</summary>
    private static readonly Quat FacingPlusZ = new(0f, 0f, 0f, 1f);

    /// <summary>Facing −Z: a half turn about +Y.</summary>
    private static readonly Quat FacingMinusZ = new(0f, 1f, 0f, 0f);

    /// <summary>Rows <c>(vehicles, hz)</c>: 64 and 256 vehicles, each at 20, 30 and 60 Hz.</summary>
    public static TheoryData<int, int> Cases => TestRates.WithRateLast(64, 256);

    /// <summary>
    /// Given a world of <paramref name="vehicles"/> vehicles in facing pairs on flat ground at <paramref name="hz"/>
    /// with a non-recording <see cref="FakeVehicleEngine"/>, warmed up by two whole passes, and a
    /// <see cref="VehicleCommand"/> array of one entry per vehicle allocated before the count, When ten windows of
    /// 1,000 <c>SimWorld.Step([], commands)</c> calls run through <see cref="ZeroAllocation.MeasureWindows"/> (and ten
    /// more when the rerun runs), every entry set in place before each step to <c>Forward</c> with the pass's next
    /// sequence, a pass that ends inside a window being restarted with <c>SimWorld.Reset</c>, which is not counted,
    /// Then every window allocated exactly 0 bytes; no step faulted; every counted window ran exactly 1,000 steps and
    /// held at least one vehicle contact that began, so the contact derivation's begun path and its event writer ran
    /// in every window that must be clean; no counted step has a vehicle input rejection; every committed state is the
    /// version 2 serialisation of all <paramref name="vehicles"/> vehicles and the step's events (its length is the
    /// version 1 part's plus <c>6 + 112·n + 8·contacts + 5·rejections</c>, and its <c>vehicleCount</c> is n); and the
    /// engine stepped once per substep of every step. Each window's count is the sum, over its runs of steps between
    /// restarts, of <see cref="GC.GetAllocatedBytesForCurrentThread"/> after the run minus before it.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void WheelModelContactsAndSerializationAllocateNothing(int vehicles, int hz)
    {
        var placeholders = VehicleConfigRuleTableTests.Placeholders();
        placeholders.MaxVehicles = vehicles;
        var vehicleConfig = CompiledVehicleConfig.Create(placeholders, hz);
        var config = TestConfigs.Compiled(hz);
        using var engine = new FakeVehicleEngine(recordCalls: false);
        var world = new SimWorld(config, VehicleWorlds.Flat().World, vehicleConfig, engine);
        var initial = Pairs(vehicles, config.WeaponSlots, vehicleConfig);
        var v1Length = StateSerializer.V1PartLength(initial);
        var passLength = (3 * hz) / 2;
        var label = $"{vehicles} vehicles at {hz} Hz";

        // Everything a step records is a value written into this closure or into these arrays, all allocated before
        // the first count; the StepReport is a ref struct, read inside the step and never kept.
        var commands = new VehicleCommand[vehicles];
        var stepsPerWindow = new int[ZeroAllocation.MaxCountedWindows];
        var contactsPerWindow = new int[ZeroAllocation.MaxCountedWindows];
        var stepInPass = 0;
        var totalSteps = 0;
        var windowsRun = 0;
        var faults = 0;
        var firstFault = default(StepFault);
        var firstFaultStep = 0u;
        var stateMismatches = 0;
        var firstMismatchLength = 0;
        var countedRejections = 0;
        var firstRejectionStep = 0u;
        var firstRejectionVehicle = 0u;
        var firstRejectionReason = InputRejection.None;

        void Restart()
        {
            world.Reset(initial, Salt);
            stepInPass = 0;
        }

        void Step(int window)
        {
            var sequence = (uint)(stepInPass + 1);
            for (var i = 0; i < commands.Length; i++)
            {
                commands[i] = new VehicleCommand(i, new InputCommand(sequence, sequence, Buttons.Forward, 0, 0, 0));
            }

            var report = world.Step([], commands);
            stepInPass++;
            totalSteps++;
            if (report.Fault.Code != StepFaultCode.None)
            {
                if (faults++ == 0)
                {
                    firstFault = report.Fault;
                    firstFaultStep = report.Step;
                }

                return;
            }

            var events = report.Events;
            var contacts = events.VehicleContacts.Length;
            var rejections = events.VehicleInputRejections;
            var state = report.State;
            if (state.Length != v1Length + StateSerializer.VehiclePartLength(vehicles, contacts, rejections.Length)
                || BinaryPrimitives.ReadUInt16LittleEndian(state[v1Length..]) != vehicles)
            {
                if (stateMismatches++ == 0)
                {
                    firstMismatchLength = state.Length;
                }
            }

            if (window == NotCounted)
            {
                return;
            }

            stepsPerWindow[window]++;
            contactsPerWindow[window] += contacts;
            if (rejections.Length > 0 && countedRejections == 0)
            {
                firstRejectionStep = report.Step;
                firstRejectionVehicle = rejections[0].VehicleId;
                firstRejectionReason = rejections[0].Reason;
            }

            countedRejections += rejections.Length;
        }

        Restart();
        for (var pass = 0; pass < WarmUpPasses; pass++)
        {
            if (pass > 0)
            {
                Restart();
            }

            for (var i = 0; i < passLength; i++)
            {
                Step(NotCounted);
            }
        }

        ZeroAllocationMeasurement measurement = ZeroAllocation.MeasureWindows(() =>
        {
            var window = windowsRun;
            var left = ZeroAllocation.CallsPerWindow;
            var bytes = 0L;
            while (left > 0)
            {
                if (stepInPass >= passLength)
                {
                    Restart();
                }

                var inPass = passLength - stepInPass;
                var run = left < inPass ? left : inPass;
                var before = GC.GetAllocatedBytesForCurrentThread();
                for (var i = 0; i < run; i++)
                {
                    Step(window);
                }

                bytes += GC.GetAllocatedBytesForCurrentThread() - before;
                left -= run;
            }

            windowsRun = window + 1;
            return bytes;
        });

        Assert.True(
            faults == 0,
            $"{label}: {faults} of {totalSteps} steps faulted, the first, step {firstFaultStep}, with {firstFault.Code} at {firstFault.Path}");
        Assert.True(
            windowsRun == measurement.CountedWindows,
            $"{label}: {windowsRun} windows ran; the measurement counted {measurement.CountedWindows}");
        for (var w = 0; w < measurement.CountedWindows; w++)
        {
            Assert.True(
                stepsPerWindow[w] == ZeroAllocation.CallsPerWindow,
                $"{label}: counted window {w} ran {stepsPerWindow[w]} steps; every window must run exactly {ZeroAllocation.CallsPerWindow}");
            Assert.True(
                contactsPerWindow[w] >= 1,
                $"{label}: counted window {w} of {measurement.CountedWindows} held no vehicle contact that began; every window must run the contacts' begun path");
        }

        Assert.True(
            countedRejections == 0,
            $"{label}: the counted steps held {countedRejections} vehicle input rejections, the first at step {firstRejectionStep} for vehicle {firstRejectionVehicle} with {firstRejectionReason}; every command must be accepted");
        Assert.True(
            stateMismatches == 0,
            $"{label}: {stateMismatches} committed states were not the version 2 serialisation of {vehicles} vehicles and their events, the first {firstMismatchLength} bytes long after a {v1Length}-byte version 1 part");
        Assert.Equal(totalSteps * vehicleConfig.Substeps, engine.StepCount);

        ZeroAllocation.AssertEveryWindowAllocatedNothing(
            measurement,
            $"{label}: SimWorld.Step with FakeVehicleEngine, through the wheel model, the contacts and the version 2 serialisation (SimWorld.Reset not counted),",
            $"{ZeroAllocation.CallsPerWindow} steps");
    }

    /// <summary>
    /// The canonical state version 2 at step 0 of <see cref="WheelModelContactsAndSerializationAllocateNothing"/>: no
    /// character, no projectile, <c>nextProjectileId</c> 1, and <paramref name="vehicles"/> vehicles in facing pairs,
    /// IDs 1 to n in ascending order, upright and at rest at the spawn compression, every wheel unsteered, not spinning
    /// and in contact, every <c>lastSequence</c> 0; no event.
    /// </summary>
    private static byte[] Pairs(int vehicles, int weaponSlots, CompiledVehicleConfig config)
    {
        Assert.True(vehicles % (2 * Columns) == 0, $"{vehicles} vehicles do not fill whole rows of {Columns} pairs");
        var rows = vehicles / (2 * Columns);
        var y = SpawnHeight(config);
        var spawned = new VehicleState[vehicles];
        for (var p = 0; p < vehicles / 2; p++)
        {
            var x = ((p % Columns) - ((Columns - 1) / 2f)) * ColumnSpacing;
            var z = ((p / Columns) - ((rows - 1) / 2f)) * RowSpacing;
            spawned[2 * p] = AtRest((uint)((2 * p) + 1), new Vec3(x, y, z - HalfGap), FacingPlusZ, config);
            spawned[(2 * p) + 1] = AtRest((uint)((2 * p) + 2), new Vec3(x, y, z + HalfGap), FacingMinusZ, config);
        }

        var state = new byte[StateSerializer.Length(0, weaponSlots, 0, 0, 0, 0, 0, 0, 0) + StateSerializer.VehiclePartLength(vehicles, 0, 0)];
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
            spawned,
            ReadOnlySpan<VehicleContactEvent>.Empty,
            ReadOnlySpan<VehicleInputRejectionEvent>.Empty,
            state,
            out var written,
            out _);
        Assert.True(
            fault.Code == StepFaultCode.None && written == state.Length,
            $"the initial state of {vehicles} vehicles did not serialise: {fault.Code} at {fault.Path}, {written} of {state.Length} bytes");
        return state;
    }

    /// <summary>A vehicle at rest at <paramref name="position"/>, every wheel at the spawn compression and in contact.</summary>
    private static VehicleState AtRest(uint id, Vec3 position, Quat orientation, CompiledVehicleConfig config)
    {
        var wheel = new WheelState
        {
            SteeringAngle = 0f,
            Spin = 0f,
            Compression = config.SpawnCompression,
            Contact = WheelState.InContact,
        };
        return new VehicleState
        {
            Id = id,
            Position = position,
            Orientation = orientation,
            LinearVelocity = new Vec3(0f, 0f, 0f),
            AngularVelocity = new Vec3(0f, 0f, 0f),
            Wheels = new VehicleWheels { FrontLeft = wheel, FrontRight = wheel, RearLeft = wheel, RearRight = wheel },
            LastSequence = 0,
        };
    }

    /// <summary>
    /// An upright vehicle's centre-of-mass height on the flat ground at the spawn compression: the highest of its four
    /// wheels' <see cref="VehicleWorlds.RestingCentreHeight"/>, as the steady-state source spawns its vehicles.
    /// </summary>
    private static float SpawnHeight(CompiledVehicleConfig config)
    {
        var y = float.NegativeInfinity;
        foreach (var attach in config.WheelAttach)
        {
            var height = VehicleWorlds.RestingCentreHeight(0f, attach.Y, config.SuspensionRestLength, config.WheelRadius, config.SpawnCompression);
            y = y > height ? y : height;
        }

        return y;
    }
}
