using System.Buffers.Binary;
using System.Reflection;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Hashing;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Tests.Vehicles.Config;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Tests.World;

/// <summary>
/// <c>SimWorld</c> with vehicles (specs/016-vehicle-physics-selection/data-model.md, World step order;
/// contracts/engine-adapter.md#interface; tasks.md T024): 015's stages 1 to 5 run first and unchanged, then
/// V1 validates the vehicle commands in ascending vehicle ID, V2 runs the wheel model and V3 calls
/// <see cref="IVehicleEngine.Step"/> once per substep for K substeps with the bodies in ascending ID, V4
/// checks the bounds after the last substep and V5 derives the vehicle contacts; 015's stage 6 then covers
/// the version 2 state. A fault at any stage, an engine fault included, commits nothing. A world without a
/// vehicle configuration steps exactly as 015's, a vehicle on its roof or side keeps stepping, and the step
/// takes no measured frame time (FR-009).
/// </summary>
/// <remarks>
/// <para>
/// The core API these tests call (tasks.md T034, T035, T041): <c>new SimWorld(CompiledConfig,
/// CollisionWorld, CompiledVehicleConfig, IVehicleEngine)</c>, which calls the engine's <c>Load</c> once with
/// the collision world's static triangles (<c>CollisionWorld.StaticTriangleCount</c>, T036) and the compiled
/// vehicle configuration; <c>Reset</c>, which reads canonical state version 2 for such a world and calls
/// <c>Begin</c> with the vehicle IDs in ascending order; <c>SimWorld.Step(ReadOnlySpan&lt;CharacterCommand&gt;,
/// ReadOnlySpan&lt;VehicleCommand&gt;)</c> beside 015's <c>Step(ReadOnlySpan&lt;CharacterCommand&gt;)</c>, where
/// <c>VehicleCommand(int VehicleIndex, InputCommand Command)</c> (namespace <c>MmoEngine.SimCore.World</c>, as
/// 015's <c>CharacterCommand</c>) is one vehicle's decoded, not yet validated, command, at most one per vehicle
/// in ascending index; <c>StepFaultCode.VehicleOutOfBounds</c> and <c>StepFaultCode.EngineFault</c>;
/// <c>StepFault.EngineDetail</c>, the engine's <see cref="EngineResult.EngineDetail"/> on an
/// <c>EngineFault</c>; and <c>StepEvents.VehicleContacts</c> and <c>StepEvents.VehicleInputRejections</c>
/// (<c>VehicleContactEvent</c> with <c>LowerId</c> and <c>HigherId</c>, <c>VehicleInputRejectionEvent</c>
/// with <c>VehicleId</c> and <c>Reason</c>).
/// </para>
/// <para>
/// Every initial state is written here with <see cref="TestStates.Build"/> for the version 1 part and
/// <see cref="BinaryPrimitives"/> for the vehicle part at the offsets of
/// contracts/vehicle-formats.md#canonical-state-version-2, and every committed state is read back the same
/// way, independently of <c>StateSerializer</c>. Every world with vehicles is on <see cref="VehicleWorlds.Flat"/>, whose
/// playable area is [−64, 64] in X and in Z, with the contract's placeholder vehicle configuration
/// (half-extents (1.0, 0.75, 2.25) m, attach y −0.26 m, rest length and wheel radius 0.35 m, contact
/// tolerance 0.03 m) at the step rate and substep count each row names. A vehicle is upright and at rest at
/// the spawn compression, so its centre of mass is at <see cref="VehicleWorlds.RestingCentreHeight"/>.
/// The engine is <see cref="FakeVehicleEngine"/>: gravity only, its calls recorded, its results scripted and
/// its bodies rewritten through <see cref="FakeVehicleEngine.EditBodies"/>.
/// </para>
/// </remarks>
public sealed class SimWorldVehicleTests
{
    private const ulong Salt = 7;

    /// <summary>The rate of every test that does not depend on it.</summary>
    private const int DefaultHz = 30;

    /// <summary>The placeholder attach height of every wheel, relative to the centre of mass.</summary>
    private const float AttachY = -0.26f;

    /// <summary>The placeholder suspension rest length.</summary>
    private const float RestLength = 0.35f;

    /// <summary>The placeholder wheel radius.</summary>
    private const float WheelRadius = 0.35f;

    /// <summary>
    /// Two upright, unrotated chassis whose centres are this far apart along X are 0.01 m apart, within the
    /// placeholder contact tolerance of 0.03 m: each box is 2 × 1.0 m wide.
    /// </summary>
    private const float BesideDistance = 2.01f;

    /// <summary>The version 1 part of a state with no character, projectile or event: the 12-byte header and six zero counts.</summary>
    private const int EmptyV1PartLength = 24;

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

    /// <summary>The 13 floats of a body: position, orientation, linear velocity, angular velocity.</summary>
    private const int BodyFloatCount = 13;

    /// <summary>The first 7 of them: the pose, position and orientation.</summary>
    private const int PoseFloatCount = 7;

    /// <summary>A vehicle contact event: <c>u32 lowerId</c>, <c>u32 higherId</c>.</summary>
    private const int ContactLength = 8;

    /// <summary>A vehicle input-rejection event: <c>u32 vehicleId</c>, <c>u8 reason</c>.</summary>
    private const int RejectionLength = 5;

    /// <summary>The steps <see cref="AnInvertedVehicleKeepsSteppingWithoutAFault"/> spends roof down, then on its side.</summary>
    private const int RoofDownSteps = 4;

    private const int OnSideSteps = 4;

    /// <summary>The identity orientation (x, y, z, w).</summary>
    private static readonly (float X, float Y, float Z, float W) Upright = (0f, 0f, 0f, 1f);

    /// <summary>Rotated 180° about X: roof down. The chassis up axis, and so every wheel's ray, points to +Y.</summary>
    private static readonly (float X, float Y, float Z, float W) RoofDown = (1f, 0f, 0f, 0f);

    /// <summary>Rotated 90° about Z: on its left side. The chassis up axis points to −X, every wheel's ray to +X.</summary>
    private static readonly (float X, float Y, float Z, float W) OnSide = (0f, 0f, 0.70710677f, 0.70710677f);

    /// <summary>
    /// Where the engine puts the vehicle on its roof or side: at the origin, its centre of mass 1.0 m up, so
    /// the box's lowest face touches the ground (roof down: 0.25 m offset + 0.75 m half-height; on its side:
    /// the 1.0 m half-width).
    /// </summary>
    private static readonly Vec3 Resting = new(0f, 1f, 0f);

    /// <summary>The vehicle IDs of the three-vehicle worlds, ascending.</summary>
    private static readonly uint[] ThreeIds = [2, 5, 9];

    /// <summary>The flat ground every world here is on; a collision world is immutable, so one is shared.</summary>
    private static readonly CollisionWorld Flat = VehicleWorlds.Flat().World;

    private static readonly string[] BodyFields =
    [
        "position.x", "position.y", "position.z",
        "orientation.x", "orientation.y", "orientation.z", "orientation.w",
        "linearVelocity.x", "linearVelocity.y", "linearVelocity.z",
        "angularVelocity.x", "angularVelocity.y", "angularVelocity.z",
    ];

    /// <summary>
    /// The rows of <see cref="VehicleOutsideThePlayableAreaFaultsNamingTheVehicle"/>: the engine's edits of the
    /// three bodies it reads back, and the field the fault names, or null where every position is still
    /// inside (the X and Z edges of the playable area, ±64 m, and the coordinate limit ±8192 m in Y, are
    /// inside). One axis out names that axis; within a vehicle X is checked before Z and Z before Y; across
    /// vehicles the lowest index is named.
    /// </summary>
    private static readonly BoundsRow[] BoundsRows =
    [
        new("x-above-max", [new(1, 'x', 64.5f)], "vehicles[1].position.x"),
        new("x-below-min", [new(0, 'x', -64.25f)], "vehicles[0].position.x"),
        new("z-above-max", [new(2, 'z', 64.0625f)], "vehicles[2].position.z"),
        new("z-below-min", [new(1, 'z', -80f)], "vehicles[1].position.z"),
        new("y-above-limit", [new(0, 'y', 8192.5f)], "vehicles[0].position.y"),
        new("y-below-limit", [new(2, 'y', -8200f)], "vehicles[2].position.y"),
        new("x-and-z-of-one-vehicle", [new(1, 'z', 70f), new(1, 'x', 70f)], "vehicles[1].position.x"),
        new("z-and-y-of-one-vehicle", [new(0, 'y', 9000f), new(0, 'z', -70f)], "vehicles[0].position.z"),
        new("two-vehicles-out", [new(2, 'x', 65f), new(1, 'z', 65f)], "vehicles[1].position.z"),
        new("x-at-max", [new(0, 'x', 64f)], null),
        new("x-at-min", [new(1, 'x', -64f)], null),
        new("z-at-max", [new(2, 'z', 64f)], null),
        new("z-at-min", [new(0, 'z', -64f)], null),
        new("y-at-limit", [new(1, 'y', 8192f)], null),
        new("y-at-negative-limit", [new(2, 'y', -8192f)], null),
    ];

    /// <summary>Rows <c>(hz, substeps)</c>: K = 1, 2 and 4 at 20, 30 and 60 Hz.</summary>
    public static TheoryData<int, int> RatesAndSubsteps => TestRates.With(1, 2, 4);

    /// <summary>
    /// Rows <c>(case, hz, substeps)</c> of <see cref="TheFirstStepAfterAResetDerivesContactsFromTheLoadedPoses"/>: each
    /// case at K = 1, 2 and 4 and 20, 30 and 60 Hz.
    /// </summary>
    public static TheoryData<string, int, int> ResetContactCases
    {
        get
        {
            string[] cases = ["loaded-in-contact", "loaded-in-contact-after-an-apart-history", "loaded-apart-after-an-in-contact-history"];
            var data = new TheoryData<string, int, int>();
            foreach (var caseName in cases)
            {
                foreach (var substeps in (int[])[1, 2, 4])
                {
                    foreach (var hz in TestRates.Hz)
                    {
                        data.Add(caseName, hz, substeps);
                    }
                }
            }

            return data;
        }
    }

    /// <summary>Rows <c>(substeps, the substep whose engine call faults, from 0, the engine's detail)</c>.</summary>
    public static TheoryData<int, int, int> EngineFaults => new()
    {
        { 1, 0, 7 },
        { 2, 1, -3 },
        { 4, 0, 1_234_567 },
        { 4, 3, int.MinValue },
    };

    /// <summary>Rows <c>(the non-finite value, the vehicle index, substeps)</c>.</summary>
    public static TheoryData<string, int, int> NonFiniteCases => new()
    {
        { "nan", 0, 1 },
        { "nan", 1, 2 },
        { "nan", 2, 4 },
        { "positive-infinity", 1, 1 },
        { "negative-infinity", 2, 2 },
    };

    public static TheoryData<string> BoundsCases => [.. BoundsRows.Select(r => r.Name)];

    /// <summary>Rows <c>(015's stream, which Step overload)</c>.</summary>
    public static TheoryData<string, string> Version1Streams => new()
    {
        { "flat-run-30hz", "015-step" },
        { "flat-run-30hz", "step-with-no-vehicle-commands" },
        { "flat-run-20hz", "015-step" },
        { "flat-run-20hz", "step-with-no-vehicle-commands" },
        { "flat-run-60hz", "015-step" },
        { "flat-run-60hz", "step-with-no-vehicle-commands" },
    };

    /// <summary>
    /// data-model.md, World step order. Given a world with one character (index 0, ID 1) and three vehicles
    /// (IDs 2, 5 and 9; vehicle 5's <c>LastSequence</c> is 4), K substeps, and an engine that moves vehicle 5
    /// to 0.01 m beside vehicle 2 in the step's last substep, When step 1 runs with a valid <c>Forward</c> for
    /// the character and for vehicle 2, a command for vehicle 5 whose sequence is not above 4, and a command
    /// for vehicle 9 with a reserved button bit, Then:
    /// <list type="bullet">
    /// <item><description>the world called <c>Load</c> once when it was created, with every static triangle
    /// of the collision world and the compiled vehicle configuration, and <c>Reset</c> called <c>Begin</c>
    /// with the IDs 2, 5, 9;</description></item>
    /// <item><description>015's stages 1 to 5 ran unchanged: the state's version 1 part is byte for byte the
    /// state a world without a vehicle configuration commits for the same character and command;</description></item>
    /// <item><description>V1 validated in ascending vehicle ID: the rejections are <c>{5,
    /// SequenceNotIncreasing}</c> then <c>{9, UnknownButtons}</c>, in the state and in the step's events;
    /// vehicle 2's <c>lastSequence</c> is 1, and vehicles 5 and 9 keep 4 and 0;</description></item>
    /// <item><description>V2 ran before V3: the first engine call received each vehicle at its loaded pose
    /// with the suspension's impulse already applied (its upward velocity is g·dt to 1%, which holds the
    /// spawn weight), and only vehicle 2, whose command was accepted, with a forward velocity; the two
    /// rejected commands gave the neutral input;</description></item>
    /// <item><description>V3 made exactly K engine calls, each with the compiled substep length and the
    /// bodies in ascending ID, each starting from the pose the call before returned (V2 changes only the
    /// velocities);</description></item>
    /// <item><description>V4 and V5 ran on the bodies after the last substep: every committed body is that
    /// call's, bit for bit (−0 written as +0), and the one contact event is the pair (2, 5), which the
    /// engine's last substep brought within the tolerance.</description></item>
    /// </list>
    /// </summary>
    [Theory]
    [MemberData(nameof(RatesAndSubsteps))]
    public void VehicleStagesRunAfter015sStagesInOrder(int hz, int substeps)
    {
        var label = $"{hz} Hz, K = {substeps}";
        var config = TestConfigs.Compiled(hz);
        var vehicles = CompiledVehicles(hz, substeps);
        var engine = new FakeVehicleEngine();
        var world = new SimWorld(config, Flat, vehicles, engine);

        Assert.Equal([FakeEngineCallKind.Load], engine.Calls);
        Assert.True(engine.TriangleCount > 0, $"{label}: Load was given no static triangle");
        Assert.Equal(Flat.StaticTriangleCount, engine.TriangleCount);
        Assert.Same(vehicles, engine.Config);

        var character = TestStates.StandingCharacter(1, -30f, -30f);
        var spawn = ThreeVehicles(vehicles, secondLastSequence: 4);
        world.Reset(State(0, [character], spawn, vehicles.SpawnCompression), Salt);

        Assert.Equal([FakeEngineCallKind.Load, FakeEngineCallKind.Begin], engine.Calls);
        Assert.Equal(ThreeIds, engine.Begins[0].VehicleIds);

        var lastSubstep = substeps - 1;
        engine.EditBodies = (call, bodies) =>
        {
            if (call == lastSubstep)
            {
                var beside = bodies[0].Position;
                bodies[1].Position = new Vec3(beside.X + BesideDistance, beside.Y, beside.Z);
            }
        };

        var walk = new InputCommand(1, 0, Buttons.Forward, 0, 0, 0);
        var drive = new InputCommand(1, 0, Buttons.Forward, 0, 0, 0);
        var stale = new InputCommand(4, 0, Buttons.Forward, 0, 0, 0);
        var reserved = new InputCommand(1, 0, (Buttons)0x0201, 0, 0, 0);
        var report = world.Step(
            [new CharacterCommand(0, walk)],
            [new VehicleCommand(0, drive), new VehicleCommand(1, stale), new VehicleCommand(2, reserved)]);
        var fault = report.Fault;
        var step = report.Step;
        var hash = report.Hash;
        var state = report.State.ToArray();
        var contactEvents = report.Events.VehicleContacts.ToArray();
        var rejectionEvents = report.Events.VehicleInputRejections.ToArray();

        Assert.True(fault.Code == StepFaultCode.None, $"{label}: step 1 faulted with {fault.Code} at {fault.Path}");
        Assert.Equal(1u, step);
        Assert.Equal(1u, world.CurrentStep);
        Assert.Equal(StateHash.Compute(state), hash);

        // 015's stages: the version 1 part is what a world without vehicles commits.
        var withoutVehicles = new SimWorld(config, Flat);
        withoutVehicles.Reset(TestStates.Build(0, [character]), Salt);
        var version1 = withoutVehicles.Step([new CharacterCommand(0, walk)]);
        Assert.True(version1.Fault.Code == StepFaultCode.None, $"{label}: the world without vehicles faulted with {version1.Fault.Code}");
        var version1State = version1.State.ToArray();
        Assert.True(
            state.Length > version1State.Length && state.AsSpan(0, version1State.Length).SequenceEqual(version1State),
            $"{label}: the {state.Length}-byte state does not start with the {version1State.Length}-byte state of 015's stages");

        var committed = ReadVehiclePart(state, version1State.Length);

        // V1: ascending vehicle ID; the accepted sequence is applied, the rejected ones are not.
        Assert.Equal(ThreeIds, committed.Vehicles.Select(v => v.Id));
        Assert.Equal([1u, 4u, 0u], committed.Vehicles.Select(v => v.LastSequence));
        var expectedRejections = new (uint, byte)[] { (5, (byte)InputRejection.SequenceNotIncreasing), (9, (byte)InputRejection.UnknownButtons) };
        Assert.Equal(expectedRejections, committed.Rejections);
        Assert.Equal(expectedRejections, rejectionEvents.Select(r => (r.VehicleId, (byte)r.Reason)));

        // V3: one engine call per substep, with the substep length and the bodies in ascending ID.
        Assert.Equal(substeps, engine.StepCount);
        Assert.Equal(
            [FakeEngineCallKind.Load, FakeEngineCallKind.Begin, .. Enumerable.Repeat(FakeEngineCallKind.Step, substeps)],
            engine.Calls);
        var gravityStep = (double)vehicles.Gravity * vehicles.SubstepLength;
        for (var k = 0; k < substeps; k++)
        {
            var call = engine.Steps[k];
            Assert.True(
                Bits(call.SubstepLength) == Bits(vehicles.SubstepLength),
                $"{label}: engine call {k} had substep length {call.SubstepLength:R}, not the compiled {vehicles.SubstepLength:R}");
            Assert.Equal(ThreeIds, call.BodiesIn.Select(b => b.Id));
            Assert.Equal(ThreeIds, call.BodiesOut.Select(b => b.Id));
            for (var v = 0; v < ThreeIds.Length; v++)
            {
                var expectedPose = k == 0 ? Bits(spawn[v]) : Bits(engine.Steps[k - 1].BodiesOut[v]);
                AssertBits(expectedPose, Bits(call.BodiesIn[v]), PoseFloatCount, $"{label}: engine call {k}, vehicle {ThreeIds[v]} in");
            }
        }

        // V2 before V3: the first call's bodies already carry the wheel model's impulses.
        var first = engine.Steps[0];
        for (var v = 0; v < ThreeIds.Length; v++)
        {
            var up = first.BodiesIn[v].LinearVelocity.Y;
            Assert.True(
                up >= 0.99 * gravityStep && up <= 1.01 * gravityStep,
                $"{label}: vehicle {ThreeIds[v]} reached the engine with an upward velocity of {up:R} m/s; the suspension at spawn compression gives g·dt = {gravityStep:R} to 1%");
        }

        Assert.True(first.BodiesIn[0].LinearVelocity.Z > 0f, $"{label}: vehicle 2's accepted Forward gave it no forward velocity before the engine call ({first.BodiesIn[0].LinearVelocity.Z:R})");
        Assert.True(first.BodiesIn[1].LinearVelocity.Z == 0f, $"{label}: vehicle 5's rejected command moved it forward ({first.BodiesIn[1].LinearVelocity.Z:R}); it must get the neutral input");
        Assert.True(first.BodiesIn[2].LinearVelocity.Z == 0f, $"{label}: vehicle 9's rejected command moved it forward ({first.BodiesIn[2].LinearVelocity.Z:R}); it must get the neutral input");

        // V4 and V5 on the bodies after the last substep: committed as the engine returned them.
        var lastCall = engine.Steps[lastSubstep];
        for (var v = 0; v < ThreeIds.Length; v++)
        {
            AssertBits(Canonical(Bits(lastCall.BodiesOut[v])), committed.Vehicles[v].Body, BodyFloatCount, $"{label}: committed vehicle {ThreeIds[v]}");
        }

        var expectedContacts = new (uint, uint)[] { (2, 5) };
        Assert.Equal(expectedContacts, committed.Contacts);
        Assert.Equal(expectedContacts, contactEvents.Select(c => (c.LowerId, c.HigherId)));
    }

    /// <summary>
    /// contracts/engine-adapter.md#interface, Faults; data-model.md, World step order ("A fault at any stage, an
    /// engine fault included (<c>EngineFault</c>, with the engine's code), commits nothing"). Given a world with
    /// three vehicles that has committed step 1, When the engine's call for substep k of step 2 returns
    /// <c>Faulted</c> with a detail, Then step 2 is refused with <c>StepFault { EngineFault }</c> carrying that
    /// detail, hash 0, no state and step number 1; no engine call follows the faulting one in that step; and
    /// the world still holds step 1. The next step then starts from step 1's committed bodies, accepts the same
    /// command again (the refused step applied no sequence), and commits exactly the state and hash of a world
    /// that never faulted.
    /// </summary>
    [Theory]
    [MemberData(nameof(EngineFaults))]
    public void EngineFaultStopsTheStepWithItsCodeAndCommitsNothing(int substeps, int faultingSubstep, int detail)
    {
        var label = $"K = {substeps}, substep {faultingSubstep}, detail {detail}";
        var vehicles = CompiledVehicles(DefaultHz, substeps);
        var initial = State(0, [], ThreeVehicles(vehicles), vehicles.SpawnCompression);
        var (world, engine) = NewWorld(DefaultHz, vehicles);
        world.Reset(initial, Salt);

        var stepOne = world.Step([], [new VehicleCommand(0, Drive(1))]);
        Assert.True(stepOne.Fault.Code == StepFaultCode.None, $"{label}: step 1 faulted with {stepOne.Fault.Code} at {stepOne.Fault.Path}");
        var stepOneState = stepOne.State.ToArray();

        engine.ScriptStep(substeps + faultingSubstep, new EngineResult(EngineResultCode.Faulted, detail));
        var faulted = world.Step([], [new VehicleCommand(0, Drive(2))]);
        var fault = faulted.Fault;
        var faultedStep = faulted.Step;
        var faultedHash = faulted.Hash;
        var faultedStateIsEmpty = faulted.State.IsEmpty;

        Assert.Equal(StepFaultCode.EngineFault, fault.Code);
        Assert.Equal(detail, fault.EngineDetail);
        Assert.Equal(1u, faultedStep);
        Assert.Equal(0UL, faultedHash);
        Assert.True(faultedStateIsEmpty, $"{label}: the refused step reported a state");
        Assert.Equal(1u, world.CurrentStep);
        Assert.True(
            engine.StepCount == substeps + faultingSubstep + 1,
            $"{label}: {engine.StepCount} engine calls; the step should stop at the faulting call, call {substeps + faultingSubstep}");

        var retry = world.Step([], [new VehicleCommand(0, Drive(2))]);
        Assert.True(retry.Fault.Code == StepFaultCode.None, $"{label}: the step after the fault faulted with {retry.Fault.Code} at {retry.Fault.Path}");
        Assert.Equal(2u, retry.Step);
        var retryState = retry.State.ToArray();
        var retryHash = retry.Hash;

        var stepOneVehicles = ReadVehiclePart(stepOneState, EmptyV1PartLength).Vehicles;
        var retryFirstCall = engine.Steps[substeps + faultingSubstep + 1];
        for (var v = 0; v < ThreeIds.Length; v++)
        {
            AssertBits(stepOneVehicles[v].Body, Bits(retryFirstCall.BodiesIn[v]), PoseFloatCount, $"{label}: the retried step's first engine call, vehicle {ThreeIds[v]}");
        }

        Assert.Equal(2u, ReadVehiclePart(retryState, EmptyV1PartLength).Vehicles[0].LastSequence);

        var (reference, _) = NewWorld(DefaultHz, vehicles);
        reference.Reset(initial, Salt);
        var referenceOne = reference.Step([], [new VehicleCommand(0, Drive(1))]);
        Assert.True(referenceOne.Fault.Code == StepFaultCode.None, $"{label}: the reference world's step 1 faulted with {referenceOne.Fault.Code}");
        var referenceTwo = reference.Step([], [new VehicleCommand(0, Drive(2))]);
        Assert.True(referenceTwo.Fault.Code == StepFaultCode.None, $"{label}: the reference world's step 2 faulted with {referenceTwo.Fault.Code}");
        Assert.Equal(referenceTwo.Hash, retryHash);
        Assert.Equal(referenceTwo.State.ToArray(), retryState);
    }

    /// <summary>
    /// contracts/vehicle-formats.md, Canonicalisation, hashes and loading ("a NaN or infinity stops the step with
    /// <c>StepFault { NonFinite, &lt;path&gt; }</c>, for example <c>vehicles[0].angularVelocity.y</c>, and
    /// commits nothing"); contracts/engine-adapter.md, Faults ("the core still applies its own non-finite check
    /// to the bodies read back"). Given three vehicles at rest, When the engine returns <c>Ok</c> from the step's
    /// last substep with a NaN or an infinity in one vehicle's <c>angularVelocity.y</c>, Then the step is
    /// refused with <c>NonFinite</c> naming <c>vehicles[i].angularVelocity.y</c>, hash 0, no state, step 0, and
    /// the world keeps the loaded state: its next step commits exactly what a fresh world's first step does.
    /// </summary>
    [Theory]
    [MemberData(nameof(NonFiniteCases))]
    public void NonFiniteBodyReadBackIsRefusedNamingTheField(string valueCase, int vehicle, int substeps)
    {
        var value = valueCase switch
        {
            "nan" => float.NaN,
            "positive-infinity" => float.PositiveInfinity,
            "negative-infinity" => float.NegativeInfinity,
            _ => throw new ArgumentOutOfRangeException(nameof(valueCase), valueCase, "Unknown case."),
        };
        var label = $"{valueCase} in vehicle {vehicle}, K = {substeps}";
        var vehicles = CompiledVehicles(DefaultHz, substeps);
        var initial = State(0, [], ThreeVehicles(vehicles), vehicles.SpawnCompression);
        var (world, engine) = NewWorld(DefaultHz, vehicles);
        world.Reset(initial, Salt);
        engine.EditBodies = (call, bodies) =>
        {
            if (call == substeps - 1)
            {
                var spin = bodies[vehicle].AngularVelocity;
                bodies[vehicle].AngularVelocity = new Vec3(spin.X, value, spin.Z);
            }
        };

        var report = world.Step([], []);
        var fault = report.Fault;
        var reportStep = report.Step;
        var reportHash = report.Hash;
        var stateIsEmpty = report.State.IsEmpty;

        Assert.Equal(StepFaultCode.NonFinite, fault.Code);
        Assert.Equal($"vehicles[{vehicle}].angularVelocity.y", fault.Path);
        Assert.Equal(0u, reportStep);
        Assert.Equal(0UL, reportHash);
        Assert.True(stateIsEmpty, $"{label}: the refused step reported a state");
        Assert.Equal(0u, world.CurrentStep);
        Assert.Equal(substeps, engine.StepCount);

        engine.EditBodies = null;
        AssertCommitsAsAFreshWorld(world, vehicles, initial, label);
    }

    /// <summary>
    /// data-model.md, Vehicle state ("inside the playable area, else the step faults (<c>VehicleOutOfBounds</c>)")
    /// and World step order, V4 ("<c>VehicleOutOfBounds</c> fault naming <c>vehicles[i].position.x</c> (or
    /// <c>.z</c>, <c>.y</c>)"); spec Edge Cases ("A vehicle whose chassis leaves the playable area anyway faults
    /// the step with an out-of-bounds fault naming the vehicle"). Given three vehicles at rest, When the engine
    /// returns the row's positions, Then a position outside the playable area in X or Z (the heightfield's
    /// extent, [−64, 64] here, edges included) or beyond ±8192 m in Y refuses the step with
    /// <c>VehicleOutOfBounds</c> naming the row's field, hash 0 and no state, and the world keeps the loaded
    /// state (its next step commits what a fresh world's first step does); a position on an edge commits, as
    /// the engine returned it.
    /// </summary>
    [Theory]
    [MemberData(nameof(BoundsCases))]
    public void VehicleOutsideThePlayableAreaFaultsNamingTheVehicle(string caseName)
    {
        var row = BoundsRows.Single(r => r.Name == caseName);
        var vehicles = CompiledVehicles(DefaultHz, 1);
        var initial = State(0, [], ThreeVehicles(vehicles), vehicles.SpawnCompression);
        var (world, engine) = NewWorld(DefaultHz, vehicles);
        world.Reset(initial, Salt);
        engine.EditBodies = (call, bodies) =>
        {
            if (call == 0)
            {
                foreach (var edit in row.Edits)
                {
                    var p = bodies[edit.Vehicle].Position;
                    bodies[edit.Vehicle].Position = edit.Axis switch
                    {
                        'x' => new Vec3(edit.Value, p.Y, p.Z),
                        'y' => new Vec3(p.X, edit.Value, p.Z),
                        'z' => new Vec3(p.X, p.Y, edit.Value),
                        _ => throw new ArgumentOutOfRangeException(nameof(caseName), edit.Axis, "Unknown axis."),
                    };
                }
            }
        };

        var report = world.Step([], []);
        var fault = report.Fault;
        var reportStep = report.Step;
        var reportHash = report.Hash;
        var state = report.State.ToArray();

        if (row.FaultPath is null)
        {
            Assert.True(fault.Code == StepFaultCode.None, $"{caseName}: the step faulted with {fault.Code} at {fault.Path}; the position is on the edge, inside");
            Assert.Equal(1u, reportStep);
            var committed = ReadVehiclePart(state, EmptyV1PartLength).Vehicles;
            foreach (var edit in row.Edits)
            {
                var field = edit.Axis switch { 'x' => 0, 'y' => 1, _ => 2 };
                Assert.True(
                    committed[edit.Vehicle].Body[field] == Bits(edit.Value),
                    $"{caseName}: vehicles[{edit.Vehicle}].position.{edit.Axis} committed {BitConverter.UInt32BitsToSingle(committed[edit.Vehicle].Body[field]):R}, not {edit.Value:R}");
            }

            return;
        }

        Assert.Equal(StepFaultCode.VehicleOutOfBounds, fault.Code);
        Assert.Equal(row.FaultPath, fault.Path);
        Assert.Equal(0u, reportStep);
        Assert.Equal(0UL, reportHash);
        Assert.Empty(state);
        Assert.Equal(0u, world.CurrentStep);

        engine.EditBodies = null;
        AssertCommitsAsAFreshWorld(world, vehicles, initial, caseName);
    }

    /// <summary>
    /// FR-015 and data-model.md, World step order ("for a world created with a vehicle configuration and an
    /// engine"; otherwise 015's world). Given 015's committed <c>simcore/streams/flat-run-&lt;hz&gt;hz.mmrs</c> and
    /// <c>simcore/content/test-world.mmcd</c>, read-only, When a world created with 015's constructor, without a
    /// vehicle configuration or an engine, runs every step through 015's <c>Step(commands)</c> or through
    /// <c>Step(commands, vehicleCommands)</c> with no vehicle command, Then every step commits with the step
    /// number and the expected hash the committed stream carries.
    /// </summary>
    [Theory]
    [MemberData(nameof(Version1Streams))]
    public void AWorldWithoutAVehicleConfigurationStepsExactlyAs015(string streamName, string overload)
    {
        var withVehicleCommands = overload switch
        {
            "015-step" => false,
            "step-with-no-vehicle-commands" => true,
            _ => throw new ArgumentOutOfRangeException(nameof(overload), overload, "Unknown overload."),
        };
        var stream = RecordedStream.Decode(RepoPaths.ReadAllBytes("simcore", "streams", streamName + ".mmrs"));
        var collision = CollisionFile.Decode(RepoPaths.ReadAllBytes("simcore", "content", "test-world.mmcd"));
        Assert.Equal(stream.CollisionChecksum, collision.Checksum);
        Assert.NotEmpty(stream.Steps);
        var world = new SimWorld(CompiledConfig.Create(stream.Config), collision);
        world.Reset(stream.InitialState.Span, stream.MatchSalt);

        foreach (var entry in stream.Steps)
        {
            var commands = entry.Commands.Select(c => new CharacterCommand(c.CharacterIndex, c.Command)).ToArray();
            var report = withVehicleCommands ? world.Step(commands, []) : world.Step(commands);

            Assert.True(report.Fault.Code == StepFaultCode.None, $"{streamName} ({overload}) step {entry.Step} faulted with {report.Fault.Code} at {report.Fault.Path}");
            Assert.True(report.Step == entry.Step, $"{streamName} ({overload}): step {report.Step} committed where the stream has step {entry.Step}");
            Assert.True(
                report.Hash == entry.ExpectedHash,
                $"{streamName} ({overload}) step {entry.Step}: hash {report.Hash:x16}, the committed stream's {entry.ExpectedHash:x16}");
        }
    }

    /// <summary>
    /// Spec Edge Cases ("A vehicle that rolls onto its roof or side stays a valid state and keeps stepping") and
    /// data-model.md, Vehicle state. Given one vehicle loaded upright at rest, When the engine returns it at rest
    /// at (0, 1, 0), inside the playable area, rotated 180° about X for 4 steps and then 90° about Z for 4
    /// steps, Then every step commits with no fault and the engine's pose as it returned it; from step 2 on,
    /// when the wheel model casts from the rolled-over pose, every wheel's <c>contact</c> is 0 and its
    /// <c>compression</c> 0 (each ray points away from the ground and misses); and each step's engine call
    /// starts from the step before's committed body: its pose (for step 1, the loaded pose), and from step 2
    /// on, with no wheel touching and so no wheel impulse, all 13 of its floats.
    /// </summary>
    [Theory]
    [MemberData(nameof(TestRates.All), MemberType = typeof(TestRates))]
    public void AnInvertedVehicleKeepsSteppingWithoutAFault(int hz)
    {
        var vehicles = CompiledVehicles(hz, 1);
        var spawn = new VehicleSpec(2, new Vec3(0f, SpawnHeight(vehicles), 0f), Upright, 0);
        var initial = State(0, [], [spawn], vehicles.SpawnCompression);
        var (world, engine) = NewWorld(hz, vehicles);
        world.Reset(initial, Salt);
        engine.EditBodies = (call, bodies) =>
        {
            var pose = call < RoofDownSteps ? RoofDown : OnSide;
            bodies[0].Position = Resting;
            bodies[0].Orientation = new Quat(pose.X, pose.Y, pose.Z, pose.W);
            bodies[0].LinearVelocity = new Vec3(0f, 0f, 0f);
            bodies[0].AngularVelocity = new Vec3(0f, 0f, 0f);
        };

        var previous = Bits(spawn);
        for (var n = 1; n <= RoofDownSteps + OnSideSteps; n++)
        {
            var label = $"{hz} Hz step {n}";
            var report = world.Step([], []);
            var fault = report.Fault;
            Assert.True(fault.Code == StepFaultCode.None, $"{label} faulted with {fault.Code} at {fault.Path}");
            Assert.Equal((uint)n, report.Step);
            var committed = Assert.Single(ReadVehiclePart(report.State, EmptyV1PartLength).Vehicles);

            var pose = n <= RoofDownSteps ? RoofDown : OnSide;
            uint[] expectedBody =
            [
                Bits(Resting.X), Bits(Resting.Y), Bits(Resting.Z),
                Bits(pose.X), Bits(pose.Y), Bits(pose.Z), Bits(pose.W),
                0, 0, 0, 0, 0, 0,
            ];
            AssertBits(expectedBody, committed.Body, BodyFloatCount, $"{label}: the committed body");
            if (n >= 2)
            {
                for (var w = 0; w < WheelCount; w++)
                {
                    Assert.True(committed.Wheels[w].Contact == 0, $"{label}: wheels[{w}].contact is {committed.Wheels[w].Contact} on a rolled-over vehicle");
                    Assert.True(
                        Bits(committed.Wheels[w].Compression) == 0u,
                        $"{label}: wheels[{w}].compression is {committed.Wheels[w].Compression:R}; a ray that misses gives 0");
                }
            }

            var call = engine.Steps[n - 1];
            AssertBits(previous, Bits(call.BodiesIn[0]), n == 1 ? PoseFloatCount : BodyFloatCount, $"{label}: the engine call's body in");
            previous = committed.Body;
        }
    }

    /// <summary>
    /// FR-012 and US1 scenario 6 (a contact begins when the separation "is at most the contact tolerance" at the
    /// end of the step and was above it at the end of the step before, the loaded state's poses for the first step
    /// after a load; contracts/vehicle-formats.md#vehicle-events), through the world: the previous poses of the
    /// first step after <c>Reset</c> are the loaded ones, never the poses the world committed before the reset.
    /// Given vehicles 2, 5 and 9 upright at the spawn height, 9 far from both:
    /// <list type="bullet">
    /// <item><description><c>loaded-in-contact</c>: a fresh world Reset with 2 and 5 0.01 m apart, When step 1
    /// runs with no command and no edit, Then no contact begins, in the step's events or in the committed state's
    /// <c>events.vehicleContacts</c>;</description></item>
    /// <item><description><c>loaded-in-contact-after-an-apart-history</c>: a world that committed a step with the
    /// pair 20 m apart, then Reset to the same in-contact state, When its next step runs, Then no contact begins,
    /// and its state and hash are byte for byte the fresh world's of the first case (stale apart poses would begin
    /// (2, 5));</description></item>
    /// <item><description><c>loaded-apart-after-an-in-contact-history</c>: a world that committed a step with the
    /// pair in contact, then Reset to the pair 20 m apart, When its next step runs with an engine that brings
    /// vehicle 5 0.01 m beside vehicle 2 in the step's last substep, Then exactly (2, 5) begins, and the state and
    /// hash are byte for byte a fresh world's first step from the apart state with the same edit (stale in-contact
    /// poses would begin nothing).</description></item>
    /// </list>
    /// </summary>
    [Theory]
    [MemberData(nameof(ResetContactCases))]
    public void TheFirstStepAfterAResetDerivesContactsFromTheLoadedPoses(string caseName, int hz, int substeps)
    {
        var label = $"{caseName} at {hz} Hz, K = {substeps}";
        var vehicles = CompiledVehicles(hz, substeps);
        var inContact = State(0, [], PairInContact(vehicles), vehicles.SpawnCompression);
        var apart = State(0, [], ThreeVehicles(vehicles), vehicles.SpawnCompression);
        var (world, engine) = NewWorld(hz, vehicles);

        var bringsTogether = caseName == "loaded-apart-after-an-in-contact-history";
        if (caseName != "loaded-in-contact")
        {
            world.Reset(bringsTogether ? inContact : apart, Salt);
            var history = world.Step([], []);
            Assert.True(history.Fault.Code == StepFaultCode.None, $"{label}: the history step faulted with {history.Fault.Code} at {history.Fault.Path}");
            var historyContacts = ReadVehiclePart(history.State, EmptyV1PartLength).Contacts;
            Assert.True(historyContacts.Length == 0, $"{label}: the history step began [{string.Join(", ", historyContacts)}]; it must begin nothing");
        }

        var loaded = bringsTogether ? apart : inContact;
        world.Reset(loaded, Salt);
        if (bringsTogether)
        {
            BringFiveBesideTwo(engine, substeps);
        }

        var report = world.Step([], []);
        Assert.True(report.Fault.Code == StepFaultCode.None, $"{label}: the first step after the reset faulted with {report.Fault.Code} at {report.Fault.Path}");
        Assert.Equal(1u, report.Step);
        var state = report.State.ToArray();
        var hash = report.Hash;
        var events = report.Events.VehicleContacts.ToArray().Select(c => (c.LowerId, c.HigherId)).ToArray();
        var committed = ReadVehiclePart(state, EmptyV1PartLength).Contacts;

        var expected = bringsTogether ? new (uint, uint)[] { (2, 5) } : [];
        Assert.True(
            events.SequenceEqual(expected),
            $"{label}: the step's contact events are [{string.Join(", ", events)}], expected the loaded poses' [{string.Join(", ", expected)}]");
        Assert.True(
            committed.SequenceEqual(expected),
            $"{label}: the committed events.vehicleContacts are [{string.Join(", ", committed)}], expected [{string.Join(", ", expected)}]");

        if (caseName != "loaded-in-contact")
        {
            var (fresh, freshEngine) = NewWorld(hz, vehicles);
            fresh.Reset(loaded, Salt);
            if (bringsTogether)
            {
                BringFiveBesideTwo(freshEngine, substeps);
            }

            var expectedStep = fresh.Step([], []);
            Assert.True(expectedStep.Fault.Code == StepFaultCode.None, $"{label}: the fresh world's first step faulted with {expectedStep.Fault.Code}");
            Assert.True(expectedStep.Hash == hash, $"{label}: the hash {hash:x16} after the reset is not the fresh world's {expectedStep.Hash:x16}");
            Assert.Equal(expectedStep.State.ToArray(), state);
        }
    }

    /// <summary>
    /// data-model.md, WheelState (<c>Compression</c> "in [0, <c>suspensionTravel</c>]") and research R23 (a committed
    /// record's state, its events cleared, reloads for a window): Given a configuration whose rest length 0.35 m and
    /// travel 0.12 m make rest − (rest − travel) round one float step above the travel, and vehicles 2, 5 and 9
    /// upright on flat ground with their attach points radius + (rest − travel) / 2 above it, so every wheel is
    /// bottomed out, When step 1 commits, Then every committed wheel is in contact with compression exactly the
    /// travel, never above it; a fresh world Resets from the committed state with its events cleared
    /// (<c>StateSerializer.ClearEvents</c>) without a refusal, at step 1; and its next step commits the same state
    /// and hash as the first world's step 2.
    /// </summary>
    [Theory]
    [MemberData(nameof(RatesAndSubsteps))]
    public void ABottomedOutWheelsCommittedStateReloads(int hz, int substeps)
    {
        var label = $"{hz} Hz, K = {substeps}";
        var placeholders = VehicleConfigRuleTableTests.Placeholders();
        placeholders.Substeps = substeps;
        placeholders.SuspensionTravel = 0.12f;
        var vehicles = CompiledVehicleConfig.Create(placeholders, hz);
        var travel = vehicles.SuspensionTravel;
        var shortest = vehicles.SuspensionRestLength - travel;
        Assert.True(
            vehicles.SuspensionRestLength - shortest > travel,
            $"{label}: rest {vehicles.SuspensionRestLength:R} - (rest - travel) is {vehicles.SuspensionRestLength - shortest:R}, not above the travel {travel:R}; the row tests nothing");

        var y = (WheelRadius + (shortest / 2f)) - AttachY;
        VehicleSpec[] spawn =
        [
            new(2, new Vec3(-20f, y, 10f), Upright, 0),
            new(5, new Vec3(0f, y, 10f), Upright, 0),
            new(9, new Vec3(20f, y, 10f), Upright, 0),
        ];
        var (world, _) = NewWorld(hz, vehicles);
        world.Reset(State(0, [], spawn, travel), Salt);

        var first = world.Step([], []);
        Assert.True(first.Fault.Code == StepFaultCode.None, $"{label}: step 1 faulted with {first.Fault.Code} at {first.Fault.Path}");
        var state = first.State.ToArray();
        foreach (var vehicle in ReadVehiclePart(state, EmptyV1PartLength).Vehicles)
        {
            for (var w = 0; w < WheelCount; w++)
            {
                var wheel = vehicle.Wheels[w];
                var wheelLabel = $"{label}: vehicle {vehicle.Id} wheels[{w}]";
                Assert.True(wheel.Contact == 1, $"{wheelLabel} is out of contact; the row needs it bottomed out");
                Assert.True(
                    Bits(wheel.Compression) == Bits(travel),
                    $"{wheelLabel}.compression is {wheel.Compression:R} (0x{Bits(wheel.Compression):x8}), expected the travel {travel:R} (0x{Bits(travel):x8})");
            }
        }

        var reload = StateSerializer.ClearEvents(state, 2);
        var (fresh, _) = NewWorld(hz, vehicles);
        var refusal = Record.Exception(() => fresh.Reset(reload, Salt));
        Assert.True(refusal is null, $"{label}: the committed state with its events cleared was refused on reload: {refusal}");
        Assert.Equal(1u, fresh.CurrentStep);

        var continued = world.Step([], []);
        var reloaded = fresh.Step([], []);
        Assert.True(continued.Fault.Code == StepFaultCode.None && reloaded.Fault.Code == StepFaultCode.None, $"{label}: step 2 faulted ({continued.Fault.Code}, {reloaded.Fault.Code})");
        Assert.True(reloaded.Hash == continued.Hash, $"{label}: the reloaded world's step 2 hash {reloaded.Hash:x16} is not {continued.Hash:x16}");
        Assert.Equal(continued.State.ToArray(), reloaded.State.ToArray());
    }

    /// <summary>
    /// FR-009 ("MUST NOT accept a measured frame time"). Given <c>SimWorld</c>'s public <c>Step</c> overloads,
    /// read by reflection, Then 015's <c>Step(ReadOnlySpan&lt;CharacterCommand&gt;)</c> and the vehicle
    /// <c>Step(ReadOnlySpan&lt;CharacterCommand&gt;, ReadOnlySpan&lt;VehicleCommand&gt;)</c> exist, and every
    /// parameter of every overload is one of those two command spans: no overload takes a time, a duration, a
    /// step length or any other number, so the step length is always the configured rate's.
    /// </summary>
    [Fact]
    public void MeasuredFrameTimeIsNotAccepted()
    {
        Type[] commandSpans = [typeof(ReadOnlySpan<CharacterCommand>), typeof(ReadOnlySpan<VehicleCommand>)];
        var steps = typeof(SimWorld)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)
            .Where(m => m.Name == nameof(SimWorld.Step))
            .ToArray();

        Assert.Contains(steps, m => SameTypes(Parameters(m), [commandSpans[0]]));
        Assert.Contains(steps, m => SameTypes(Parameters(m), commandSpans));
        foreach (var method in steps)
        {
            foreach (var parameter in method.GetParameters())
            {
                Assert.True(
                    Array.IndexOf(commandSpans, parameter.ParameterType) >= 0,
                    $"SimWorld.{method} takes {parameter.ParameterType} {parameter.Name}: a step takes only its commands, never a measured frame time (FR-009)");
            }
        }
    }

    // ------------------------------------------------------------ worlds and states

    /// <summary>The contract's placeholders with <paramref name="substeps"/>, compiled at <paramref name="hz"/>.</summary>
    private static CompiledVehicleConfig CompiledVehicles(int hz, int substeps)
    {
        var vehicles = VehicleConfigRuleTableTests.Placeholders();
        vehicles.Substeps = substeps;
        return CompiledVehicleConfig.Create(vehicles, hz);
    }

    /// <summary>A world on <see cref="Flat"/> at <paramref name="hz"/> with <paramref name="vehicles"/> and a new recording fake engine.</summary>
    private static (SimWorld World, FakeVehicleEngine Engine) NewWorld(int hz, CompiledVehicleConfig vehicles)
    {
        var engine = new FakeVehicleEngine();
        return (new SimWorld(TestConfigs.Compiled(hz), Flat, vehicles, engine), engine);
    }

    /// <summary>An upright vehicle's centre of mass on flat ground at the spawn compression: 0.851 m with the placeholders.</summary>
    private static float SpawnHeight(CompiledVehicleConfig vehicles) =>
        VehicleWorlds.RestingCentreHeight(0f, AttachY, RestLength, WheelRadius, vehicles.SpawnCompression);

    /// <summary>
    /// Vehicles 2, 5 and 9, upright and at rest at the spawn height, 20 m apart along X at z = 10 (far apart,
    /// so no contact), vehicle 5 with <paramref name="secondLastSequence"/> and the others with 0.
    /// </summary>
    private static VehicleSpec[] ThreeVehicles(CompiledVehicleConfig vehicles, uint secondLastSequence = 0)
    {
        var y = SpawnHeight(vehicles);
        return
        [
            new(2, new Vec3(-20f, y, 10f), Upright, 0),
            new(5, new Vec3(0f, y, 10f), Upright, secondLastSequence),
            new(9, new Vec3(20f, y, 10f), Upright, 0),
        ];
    }

    /// <summary>
    /// Vehicles 2, 5 and 9 upright and at rest at the spawn height at z = 10: 2 and 5 0.01 m apart
    /// (<see cref="BesideDistance"/> between their centres along X), 9 20 m away.
    /// </summary>
    private static VehicleSpec[] PairInContact(CompiledVehicleConfig vehicles)
    {
        var y = SpawnHeight(vehicles);
        return
        [
            new(2, new Vec3(-20f, y, 10f), Upright, 0),
            new(5, new Vec3(-20f + BesideDistance, y, 10f), Upright, 0),
            new(9, new Vec3(20f, y, 10f), Upright, 0),
        ];
    }

    /// <summary>
    /// Makes the engine's next step move vehicle 5 (body index 1) to <see cref="BesideDistance"/> beside vehicle 2
    /// along X in that step's last substep; the engine's earlier calls are counted, so the edit hits the next step.
    /// </summary>
    private static void BringFiveBesideTwo(FakeVehicleEngine engine, int substeps)
    {
        var lastCall = engine.StepCount + substeps - 1;
        engine.EditBodies = (call, bodies) =>
        {
            if (call == lastCall)
            {
                var beside = bodies[0].Position;
                bodies[1].Position = new Vec3(beside.X + BesideDistance, beside.Y, beside.Z);
            }
        };
    }

    /// <summary>A valid <c>Forward</c> command with <paramref name="sequence"/>.</summary>
    private static InputCommand Drive(uint sequence) => new(sequence, 0, Buttons.Forward, 0, 0, 0);

    /// <summary>
    /// A loadable canonical state version 2: <see cref="TestStates.Build"/>'s version 1 part for
    /// <paramref name="characters"/> at <paramref name="step"/>, then <c>u16 vehicleCount</c>, each vehicle's
    /// 112-byte record (at rest; every wheel unsteered, not spinning, at <paramref name="compression"/> and in
    /// contact) and the two vehicle event counts, 0.
    /// </summary>
    private static byte[] State(uint step, IReadOnlyList<CharacterRecord> characters, IReadOnlyList<VehicleSpec> vehicles, float compression)
    {
        var version1 = TestStates.Build(step, characters);
        var bytes = new byte[version1.Length + 2 + (VehicleLength * vehicles.Count) + 2 + 2];
        version1.CopyTo(bytes, 0);
        var span = bytes.AsSpan(version1.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(span, checked((ushort)vehicles.Count));
        for (var v = 0; v < vehicles.Count; v++)
        {
            var record = span.Slice(2 + (VehicleLength * v), VehicleLength);
            var vehicle = vehicles[v];
            BinaryPrimitives.WriteUInt32LittleEndian(record, vehicle.Id);
            BinaryPrimitives.WriteSingleLittleEndian(record[4..], vehicle.Position.X);
            BinaryPrimitives.WriteSingleLittleEndian(record[8..], vehicle.Position.Y);
            BinaryPrimitives.WriteSingleLittleEndian(record[12..], vehicle.Position.Z);
            BinaryPrimitives.WriteSingleLittleEndian(record[16..], vehicle.Orientation.X);
            BinaryPrimitives.WriteSingleLittleEndian(record[20..], vehicle.Orientation.Y);
            BinaryPrimitives.WriteSingleLittleEndian(record[24..], vehicle.Orientation.Z);
            BinaryPrimitives.WriteSingleLittleEndian(record[28..], vehicle.Orientation.W);
            for (var w = 0; w < WheelCount; w++)
            {
                var wheel = record.Slice(WheelsOffset + (WheelLength * w), WheelLength);
                BinaryPrimitives.WriteSingleLittleEndian(wheel[8..], compression);
                wheel[12] = 1;
            }

            BinaryPrimitives.WriteUInt32LittleEndian(record[LastSequenceOffset..], vehicle.LastSequence);
        }

        return bytes;
    }

    /// <summary>
    /// Reads the vehicle part of a committed state from <paramref name="v1PartLength"/> on, as
    /// contracts/vehicle-formats.md lays it out, and requires it to end exactly at the end of the state.
    /// </summary>
    private static VehiclePart ReadVehiclePart(ReadOnlySpan<byte> state, int v1PartLength)
    {
        var offset = v1PartLength;
        var count = BinaryPrimitives.ReadUInt16LittleEndian(state[offset..]);
        offset += 2;
        var vehicles = new CommittedVehicle[count];
        for (var v = 0; v < count; v++)
        {
            var record = state.Slice(offset, VehicleLength);
            var body = new uint[BodyFloatCount];
            for (var f = 0; f < BodyFloatCount; f++)
            {
                body[f] = BinaryPrimitives.ReadUInt32LittleEndian(record[(4 + (4 * f))..]);
            }

            var wheels = new CommittedWheel[WheelCount];
            for (var w = 0; w < WheelCount; w++)
            {
                var wheel = record.Slice(WheelsOffset + (WheelLength * w), WheelLength);
                wheels[w] = new CommittedWheel(
                    BinaryPrimitives.ReadSingleLittleEndian(wheel),
                    BinaryPrimitives.ReadSingleLittleEndian(wheel[4..]),
                    BinaryPrimitives.ReadSingleLittleEndian(wheel[8..]),
                    wheel[12]);
            }

            vehicles[v] = new CommittedVehicle(
                BinaryPrimitives.ReadUInt32LittleEndian(record),
                body,
                wheels,
                BinaryPrimitives.ReadUInt32LittleEndian(record[LastSequenceOffset..]));
            offset += VehicleLength;
        }

        var contactCount = BinaryPrimitives.ReadUInt16LittleEndian(state[offset..]);
        offset += 2;
        var contacts = new (uint LowerId, uint HigherId)[contactCount];
        for (var c = 0; c < contactCount; c++)
        {
            contacts[c] = (BinaryPrimitives.ReadUInt32LittleEndian(state[offset..]), BinaryPrimitives.ReadUInt32LittleEndian(state[(offset + 4)..]));
            offset += ContactLength;
        }

        var rejectionCount = BinaryPrimitives.ReadUInt16LittleEndian(state[offset..]);
        offset += 2;
        var rejections = new (uint VehicleId, byte Reason)[rejectionCount];
        for (var r = 0; r < rejectionCount; r++)
        {
            rejections[r] = (BinaryPrimitives.ReadUInt32LittleEndian(state[offset..]), state[offset + 4]);
            offset += RejectionLength;
        }

        Assert.True(offset == state.Length, $"the vehicle part ends at offset {offset} of a {state.Length}-byte state");
        return new VehiclePart(vehicles, contacts, rejections);
    }

    /// <summary>
    /// The world's next step, with no command and no edit, commits exactly the state and hash a fresh world's
    /// first step from <paramref name="initial"/> commits: the refused step left the loaded state.
    /// </summary>
    private static void AssertCommitsAsAFreshWorld(SimWorld world, CompiledVehicleConfig vehicles, byte[] initial, string label)
    {
        var next = world.Step([], []);
        Assert.True(next.Fault.Code == StepFaultCode.None, $"{label}: the step after the refusal faulted with {next.Fault.Code} at {next.Fault.Path}");
        Assert.Equal(1u, next.Step);
        var nextState = next.State.ToArray();
        var nextHash = next.Hash;

        var (fresh, _) = NewWorld(DefaultHz, vehicles);
        fresh.Reset(initial, Salt);
        var expected = fresh.Step([], []);
        Assert.True(expected.Fault.Code == StepFaultCode.None, $"{label}: a fresh world's first step faulted with {expected.Fault.Code} at {expected.Fault.Path}");
        Assert.Equal(expected.Hash, nextHash);
        Assert.Equal(expected.State.ToArray(), nextState);
    }

    // ------------------------------------------------------------ bits

    private static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    /// <summary>A body's 13 floats as bits, in record order.</summary>
    private static uint[] Bits(in VehicleBody body) =>
    [
        Bits(body.Position.X), Bits(body.Position.Y), Bits(body.Position.Z),
        Bits(body.Orientation.X), Bits(body.Orientation.Y), Bits(body.Orientation.Z), Bits(body.Orientation.W),
        Bits(body.LinearVelocity.X), Bits(body.LinearVelocity.Y), Bits(body.LinearVelocity.Z),
        Bits(body.AngularVelocity.X), Bits(body.AngularVelocity.Y), Bits(body.AngularVelocity.Z),
    ];

    /// <summary>A loaded vehicle's 13 floats as bits: its pose, at rest.</summary>
    private static uint[] Bits(VehicleSpec vehicle) =>
    [
        Bits(vehicle.Position.X), Bits(vehicle.Position.Y), Bits(vehicle.Position.Z),
        Bits(vehicle.Orientation.X), Bits(vehicle.Orientation.Y), Bits(vehicle.Orientation.Z), Bits(vehicle.Orientation.W),
        0, 0, 0, 0, 0, 0,
    ];

    /// <summary>The bits as the canonical state commits them: −0 written as +0 (015 FR-016).</summary>
    private static uint[] Canonical(uint[] bits) => [.. bits.Select(b => b == 0x80000000u ? 0u : b)];

    private static void AssertBits(uint[] expected, uint[] actual, int count, string label)
    {
        for (var f = 0; f < count; f++)
        {
            Assert.True(
                expected[f] == actual[f],
                $"{label} {BodyFields[f]}: 0x{actual[f]:X8} ({BitConverter.UInt32BitsToSingle(actual[f]):R}), expected 0x{expected[f]:X8} ({BitConverter.UInt32BitsToSingle(expected[f]):R})");
        }
    }

    private static Type[] Parameters(MethodInfo method) => [.. method.GetParameters().Select(p => p.ParameterType)];

    private static bool SameTypes(Type[] actual, Type[] expected)
    {
        if (actual.Length != expected.Length)
        {
            return false;
        }

        for (var i = 0; i < actual.Length; i++)
        {
            if (actual[i] != expected[i])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A vehicle of an initial state: ID, pose and <c>lastSequence</c>; at rest.</summary>
    private sealed record VehicleSpec(uint Id, Vec3 Position, (float X, float Y, float Z, float W) Orientation, uint LastSequence);

    /// <summary>A committed vehicle: its ID, its body's 13 floats as bits, its wheels and its <c>lastSequence</c>.</summary>
    private sealed record CommittedVehicle(uint Id, uint[] Body, CommittedWheel[] Wheels, uint LastSequence);

    private readonly record struct CommittedWheel(float SteeringAngle, float Spin, float Compression, byte Contact);

    /// <summary>A committed state's vehicle part: the vehicles, the contact events and the input-rejection events.</summary>
    private sealed record VehiclePart(CommittedVehicle[] Vehicles, (uint LowerId, uint HigherId)[] Contacts, (uint VehicleId, byte Reason)[] Rejections);

    /// <summary>One row of <see cref="BoundsRows"/>.</summary>
    private sealed record BoundsRow(string Name, BoundsEdit[] Edits, string? FaultPath);

    /// <summary>The engine sets <c>vehicles[Vehicle].position.&lt;Axis&gt;</c> to <see cref="Value"/>.</summary>
    private readonly record struct BoundsEdit(int Vehicle, char Axis, float Value);
}
