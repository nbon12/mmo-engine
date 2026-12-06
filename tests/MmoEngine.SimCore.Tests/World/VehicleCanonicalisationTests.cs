using System.Buffers.Binary;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Tests.Vehicles.Config;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Tests.World;

/// <summary>
/// US7 scenario 6 (FR-012; specs/016-vehicle-physics-selection/contracts/vehicle-formats.md#canonicalisation-hashes-and-loading):
/// 015's canonicalisation and finite check cover every <c>f32</c> of canonical state version 2. A vehicle field that
/// would be −0 after a step is written and committed as +0, so the state and its hash equal those of the same step
/// with +0 there; a NaN or an infinity in any vehicle <c>f32</c>, a body field the engine left so or a wheel field,
/// stops the step with <c>StepFault { NonFinite, &lt;path&gt; }</c>, for example
/// <c>vehicles[0].angularVelocity.y</c> or <c>vehicles[1].wheels[2].spin</c>, and commits nothing.
/// </summary>
/// <remarks>
/// <para>
/// Every world is on <see cref="VehicleWorlds.Flat"/> at 30 Hz with the contract's placeholder vehicle
/// configuration and K = 2 substeps, and is reset from a state with no character and two vehicles (IDs 2 and 9),
/// upright and at rest at the spawn compression, 40 m apart, so no contact begins. The initial state is written
/// here with <see cref="BinaryPrimitives"/> at the offsets of contracts/vehicle-formats.md#vehicle-record-112-bytes,
/// and every expected offset is computed from those tables, independently of <c>StateSerializer</c>: with no
/// character, projectile or event the version 1 part is the 12-byte header and the six zero counts, P = 24.
/// </para>
/// <para>
/// The 13 body floats (position, orientation, linear and angular velocity) are what the engine returns: each row
/// sets the field through <see cref="FakeVehicleEngine.EditBodies"/> in the step's last engine call, so the value
/// reaches stage 6 as the engine left it. The 12 wheel floats (steering angle, spin and compression of the four
/// wheels) are the core's own state and never cross to the engine (contracts/engine-adapter.md#interface), so no
/// engine can return a −0 there; those rows write the bits into the next state after the vehicle stages, before
/// stage 6, through the internal <c>SimWorld.StepWithInjectedBits</c>, as 015's <c>CanonicalisationTests</c> do
/// for the character and projectile floats. That hook names the field as <c>StateSerializer.TryFindField</c>
/// finds it, a wheel field's element index being the vehicle index × 4 + the wheel; a non-finite wheel field's
/// fault names that element index too, while a body field's names the vehicle index. Both Theories run over all
/// 50 floats of both vehicles, so a wheel of vehicle 1 (element index 4 to 7) is covered. The committed in-memory
/// vehicles are read back through the internal <c>SimWorld.CommittedVehicles</c>.
/// </para>
/// </remarks>
public sealed class VehicleCanonicalisationTests
{
    private const ulong Salt = 7;

    private const int Hz = 30;

    /// <summary>K: the −0 or non-finite value is set in the second, last, engine call of the step.</summary>
    private const int Substeps = 2;

    /// <summary>The version 1 part of a state with no character, projectile or event: the header and six zero counts.</summary>
    private const int V1PartLength = 24;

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

    /// <summary>The vehicles of every state here.</summary>
    private const int VehicleCount = 2;

    /// <summary>The placeholder attach height of every wheel, relative to the centre of mass.</summary>
    private const float AttachY = -0.26f;

    /// <summary>The placeholder suspension rest length.</summary>
    private const float RestLength = 0.35f;

    /// <summary>The placeholder wheel radius.</summary>
    private const float WheelRadius = 0.35f;

    private const uint NegativeZeroBits = 0x80000000u;

    private const uint PositiveZeroBits = 0x00000000u;

    /// <summary>
    /// 0.5f: a finite, non-zero value that a third world writes into the row's field, to show the row's edit
    /// reaches that field and only it.
    /// </summary>
    private const uint MarkerBits = 0x3F000000u;

    private const uint QuietNaNBits = 0x7FC00000u;

    private const uint PositiveInfinityBits = 0x7F800000u;

    private const uint NegativeInfinityBits = 0xFF800000u;

    /// <summary>The flat ground every world here is on; a collision world is immutable, so one is shared.</summary>
    private static readonly CollisionWorld Flat = VehicleWorlds.Flat().World;

    /// <summary>The vehicle IDs of every state here, ascending.</summary>
    private static readonly uint[] Ids = [2, 9];

    /// <summary>The 13 body floats of the vehicle record and their offsets in it, in layout order.</summary>
    private static readonly (string Name, int Offset)[] BodyFields =
    [
        ("position.x", 4), ("position.y", 8), ("position.z", 12),
        ("orientation.x", 16), ("orientation.y", 20), ("orientation.z", 24), ("orientation.w", 28),
        ("linearVelocity.x", 32), ("linearVelocity.y", 36), ("linearVelocity.z", 40),
        ("angularVelocity.x", 44), ("angularVelocity.y", 48), ("angularVelocity.z", 52),
    ];

    /// <summary>The 3 floats of the 13-byte wheel record and their offsets in it, in layout order; <c>contact</c> is a <c>u8</c>.</summary>
    private static readonly (string Name, int Offset)[] WheelFields =
    [
        ("steeringAngle", 0), ("spin", 4), ("compression", 8),
    ];

    /// <summary>Every vehicle <c>f32</c> of both vehicles: each vehicle's 13 body floats, then its 4 × 3 wheel floats.</summary>
    private static readonly VehicleFloat[] Floats = BuildFloats();

    /// <summary>Every vehicle <c>f32</c> of both vehicles, by path: 2 × (13 + 12) = 50 rows.</summary>
    public static TheoryData<string> EveryVehicleFloat => [.. Floats.Select(f => f.Path)];

    /// <summary>Every vehicle <c>f32</c> of both vehicles × quiet NaN, +∞ and −∞: 2 × (13 + 12) × 3 = 150 rows.</summary>
    public static TheoryData<string, uint> NonFiniteCases
    {
        get
        {
            var data = new TheoryData<string, uint>();
            foreach (var vehicleFloat in Floats)
            {
                foreach (var bits in new[] { QuietNaNBits, PositiveInfinityBits, NegativeInfinityBits })
                {
                    data.Add(vehicleFloat.Path, bits);
                }
            }

            return data;
        }
    }

    /// <summary>
    /// US7 scenario 6, first half ("Given a vehicle field that would be negative zero after a step, When the state is
    /// committed, Then it is stored and hashed as positive zero"). Given three worlds reset from the same state, When
    /// world A's step leaves −0 (bits <c>0x80000000</c>) in the row's field, world B's +0 (<c>0x00000000</c>) and world
    /// C's 0.5 (<c>0x3F000000</c>), each set by the engine in the step's last call for a body field, or written after
    /// the vehicle stages for a wheel field, Then:
    /// <list type="bullet">
    /// <item><description>every step commits, and C's state holds <c>00 00 00 3F</c> at the field's offset and differs
    /// from B's nowhere else, so the row's edit reaches exactly that field;</description></item>
    /// <item><description>A's state holds <c>00 00 00 00</c> there, and A's committed in-memory field holds +0's bits,
    /// because the writer writes +0 back into the next state, which the commit swaps in;</description></item>
    /// <item><description>A's state and hash equal B's;</description></item>
    /// <item><description>A and B now hold the same committed state in memory as well as in bytes, so their next
    /// plain step, with no edit, agrees in fault code, step and hash.</description></item>
    /// </list>
    /// </summary>
    [Theory]
    [MemberData(nameof(EveryVehicleFloat))]
    public void NegativeZeroIsCommittedAndHashedAsPositiveZero(string fieldPath)
    {
        var field = Field(fieldPath);
        var vehicles = CompiledVehicles();
        var initial = InitialState(vehicles);
        var offset = StateOffset(field);
        var (a, engineA) = NewWorld(vehicles, initial);
        var (b, engineB) = NewWorld(vehicles, initial);
        var (c, engineC) = NewWorld(vehicles, initial);

        var reportA = StepWithBits(a, engineA, field, NegativeZeroBits);
        Assert.True(reportA.Fault.Code == StepFaultCode.None, $"{fieldPath}: the step with −0 faulted with {reportA.Fault.Code} at {reportA.Fault.Path}");
        Assert.Equal(1u, reportA.Step);
        var stateA = reportA.State.ToArray();
        var hashA = reportA.Hash;

        var reportB = StepWithBits(b, engineB, field, PositiveZeroBits);
        Assert.True(reportB.Fault.Code == StepFaultCode.None, $"{fieldPath}: the step with +0 faulted with {reportB.Fault.Code} at {reportB.Fault.Path}");
        var stateB = reportB.State.ToArray();
        var hashB = reportB.Hash;

        var reportC = StepWithBits(c, engineC, field, MarkerBits);
        Assert.True(reportC.Fault.Code == StepFaultCode.None, $"{fieldPath}: the step with 0.5 faulted with {reportC.Fault.Code} at {reportC.Fault.Path}");
        var stateC = reportC.State.ToArray();

        Assert.Equal(stateB.Length, stateC.Length);
        Assert.Equal(MarkerBits, BinaryPrimitives.ReadUInt32LittleEndian(stateC.AsSpan(offset)));
        var differing = Enumerable.Range(0, stateC.Length).Where(i => stateC[i] != stateB[i]).ToArray();
        Assert.All(
            differing,
            i => Assert.True(i >= offset && i < offset + 4, $"{fieldPath}: state byte {i} differs between the 0.5 and +0 steps; only bytes {offset} to {offset + 3} may"));

        byte[] positiveZero = [0, 0, 0, 0];
        Assert.Equal(positiveZero, stateA[offset..(offset + 4)]);
        var committed = CommittedBits(a, field);
        Assert.True(committed == PositiveZeroBits, $"{fieldPath}: the committed field holds 0x{committed:X8} after the step, expected +0 (0x00000000)");
        Assert.Equal(hashB, hashA);
        Assert.Equal(stateB, stateA);

        engineA.EditBodies = null;
        engineB.EditBodies = null;
        var nextA = a.Step([], []);
        var nextCodeA = nextA.Fault.Code;
        var nextStepA = nextA.Step;
        var nextHashA = nextA.Hash;
        var nextB = b.Step([], []);
        Assert.Equal(nextB.Fault.Code, nextCodeA);
        Assert.Equal(nextB.Step, nextStepA);
        Assert.Equal(nextB.Hash, nextHashA);
    }

    /// <summary>
    /// US7 scenario 6, second half ("Given a field the engine left as NaN or infinity, Then the step refuses to complete
    /// and names the field, such as <c>vehicles[0].angularVelocity.y</c>"), over every vehicle <c>f32</c> (FR-012's
    /// finite check covers each). Given a world reset from the state, When step 1 reaches stage 6 with the row's NaN,
    /// +∞ or −∞ in the row's field (a body field: the engine's last call returns <c>Ok</c> with it; a wheel field:
    /// written after the vehicle stages), Then the step is refused with <c>NonFinite</c>, the row's path and its
    /// element index (the vehicle's index for a body field, the vehicle index × 4 + the wheel for a wheel field),
    /// hash 0, no state and step 0; the engine was called K times; and nothing is committed: the world's step is still
    /// 0, its committed vehicles are the loaded ones, bit for bit, and its next plain step commits exactly the state
    /// and hash a fresh world's first step from the same state commits.
    /// </summary>
    [Theory]
    [MemberData(nameof(NonFiniteCases))]
    public void ANonFiniteFieldStopsTheStepNamingIt(string fieldPath, uint bits)
    {
        var field = Field(fieldPath);
        var label = $"{fieldPath} = 0x{bits:X8}";
        var vehicles = CompiledVehicles();
        var initial = InitialState(vehicles);
        var (world, engine) = NewWorld(vehicles, initial);
        var loaded = world.CommittedVehicles.ToArray();

        var report = StepWithBits(world, engine, field, bits);
        var fault = report.Fault;
        var reportStep = report.Step;
        var reportHash = report.Hash;
        var stateIsEmpty = report.State.IsEmpty;

        Assert.Equal(StepFaultCode.NonFinite, fault.Code);
        Assert.Equal(fieldPath, fault.Path);
        Assert.Equal(field.Wheel < 0 ? field.Vehicle : (field.Vehicle * WheelCount) + field.Wheel, fault.ElementIndex);
        Assert.Equal(0UL, reportHash);
        Assert.Equal(0u, reportStep);
        Assert.True(stateIsEmpty, $"{label}: the refused step reported a state");
        Assert.Equal(0u, world.CurrentStep);
        Assert.Equal(Substeps, engine.StepCount);
        Assert.Equal(loaded, world.CommittedVehicles.ToArray());

        engine.EditBodies = null;
        var next = world.Step([], []);
        Assert.True(next.Fault.Code == StepFaultCode.None, $"{label}: the step after the refusal faulted with {next.Fault.Code} at {next.Fault.Path}");
        var nextStep = next.Step;
        var nextState = next.State.ToArray();
        var nextHash = next.Hash;

        var (fresh, _) = NewWorld(vehicles, initial);
        var expected = fresh.Step([], []);
        Assert.True(expected.Fault.Code == StepFaultCode.None, $"{label}: a fresh world's first step faulted with {expected.Fault.Code} at {expected.Fault.Path}");
        Assert.Equal(expected.Step, nextStep);
        Assert.Equal(1u, nextStep);
        Assert.Equal(expected.Hash, nextHash);
        Assert.Equal(expected.State.ToArray(), nextState);
    }

    // ------------------------------------------------------------ the step with the row's bits

    /// <summary>
    /// Step 1 of <paramref name="world"/> with <paramref name="bits"/> in the row's field: a body field set by the
    /// engine in the step's last call, a wheel field written after the vehicle stages through
    /// <c>SimWorld.StepWithInjectedBits</c>.
    /// </summary>
    private static StepReport StepWithBits(SimWorld world, FakeVehicleEngine engine, VehicleFloat field, uint bits)
    {
        if (field.Wheel < 0)
        {
            var lastCall = engine.StepCount + Substeps - 1;
            engine.EditBodies = (call, bodies) =>
            {
                if (call == lastCall)
                {
                    bodies[field.Vehicle] = WithBits(bodies[field.Vehicle], field.Name, bits);
                }
            };
            return world.Step([], []);
        }

        Assert.True(
            StateSerializer.TryFindField(field.Path, out var ordinal, out var index),
            $"StateSerializer.TryFindField does not know {field.Path}");
        Assert.Equal((field.Vehicle * WheelCount) + field.Wheel, index);
        return world.StepWithInjectedBits([], ordinal, index, bits);
    }

    /// <summary><paramref name="body"/> with the float <paramref name="name"/> set to <paramref name="bits"/>.</summary>
    private static VehicleBody WithBits(VehicleBody body, string name, uint bits)
    {
        var value = BitConverter.UInt32BitsToSingle(bits);
        var p = body.Position;
        var q = body.Orientation;
        var v = body.LinearVelocity;
        var w = body.AngularVelocity;
        switch (name)
        {
            case "position.x":
                body.Position = new Vec3(value, p.Y, p.Z);
                break;
            case "position.y":
                body.Position = new Vec3(p.X, value, p.Z);
                break;
            case "position.z":
                body.Position = new Vec3(p.X, p.Y, value);
                break;
            case "orientation.x":
                body.Orientation = new Quat(value, q.Y, q.Z, q.W);
                break;
            case "orientation.y":
                body.Orientation = new Quat(q.X, value, q.Z, q.W);
                break;
            case "orientation.z":
                body.Orientation = new Quat(q.X, q.Y, value, q.W);
                break;
            case "orientation.w":
                body.Orientation = new Quat(q.X, q.Y, q.Z, value);
                break;
            case "linearVelocity.x":
                body.LinearVelocity = new Vec3(value, v.Y, v.Z);
                break;
            case "linearVelocity.y":
                body.LinearVelocity = new Vec3(v.X, value, v.Z);
                break;
            case "linearVelocity.z":
                body.LinearVelocity = new Vec3(v.X, v.Y, value);
                break;
            case "angularVelocity.x":
                body.AngularVelocity = new Vec3(value, w.Y, w.Z);
                break;
            case "angularVelocity.y":
                body.AngularVelocity = new Vec3(w.X, value, w.Z);
                break;
            case "angularVelocity.z":
                body.AngularVelocity = new Vec3(w.X, w.Y, value);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(name), name, "Not a body float.");
        }

        return body;
    }

    /// <summary>The bits of the row's field in the world's committed vehicle.</summary>
    private static uint CommittedBits(SimWorld world, VehicleFloat field)
    {
        var vehicle = world.CommittedVehicles[field.Vehicle];
        if (field.Wheel >= 0)
        {
            var wheel = vehicle.Wheels[field.Wheel];
            return field.Name switch
            {
                "steeringAngle" => Bits(wheel.SteeringAngle),
                "spin" => Bits(wheel.Spin),
                "compression" => Bits(wheel.Compression),
                _ => throw new ArgumentOutOfRangeException(nameof(field), field.Path, "Not a wheel float."),
            };
        }

        var p = vehicle.Position;
        var q = vehicle.Orientation;
        var v = vehicle.LinearVelocity;
        var w = vehicle.AngularVelocity;
        return field.Name switch
        {
            "position.x" => Bits(p.X),
            "position.y" => Bits(p.Y),
            "position.z" => Bits(p.Z),
            "orientation.x" => Bits(q.X),
            "orientation.y" => Bits(q.Y),
            "orientation.z" => Bits(q.Z),
            "orientation.w" => Bits(q.W),
            "linearVelocity.x" => Bits(v.X),
            "linearVelocity.y" => Bits(v.Y),
            "linearVelocity.z" => Bits(v.Z),
            "angularVelocity.x" => Bits(w.X),
            "angularVelocity.y" => Bits(w.Y),
            "angularVelocity.z" => Bits(w.Z),
            _ => throw new ArgumentOutOfRangeException(nameof(field), field.Path, "Not a body float."),
        };
    }

    /// <summary>
    /// The field's offset in the committed state, from contracts/vehicle-formats.md's tables: P, the
    /// <c>u16 vehicleCount</c>, the earlier vehicle records, then the field's offset in its record.
    /// </summary>
    private static int StateOffset(VehicleFloat field) =>
        V1PartLength + 2 + (VehicleLength * field.Vehicle) + field.RecordOffset;

    // ------------------------------------------------------------ worlds and states

    /// <summary>The contract's placeholders with K = <see cref="Substeps"/>, compiled at <see cref="Hz"/>.</summary>
    private static CompiledVehicleConfig CompiledVehicles()
    {
        var vehicles = VehicleConfigRuleTableTests.Placeholders();
        vehicles.Substeps = Substeps;
        return CompiledVehicleConfig.Create(vehicles, Hz);
    }

    /// <summary>A world on <see cref="Flat"/> with <paramref name="vehicles"/> and a new fake engine that does not record its calls, reset from <paramref name="initial"/>.</summary>
    private static (SimWorld World, FakeVehicleEngine Engine) NewWorld(CompiledVehicleConfig vehicles, byte[] initial)
    {
        var engine = new FakeVehicleEngine(recordCalls: false);
        var world = new SimWorld(TestConfigs.Compiled(Hz), Flat, vehicles, engine);
        world.Reset(initial, Salt);
        return (world, engine);
    }

    /// <summary>
    /// A loadable canonical state version 2 at step 0 with no character: <see cref="TestStates.Build"/>'s version 1
    /// part, then <c>u16 vehicleCount</c> 2 and vehicles 2 and 9 at (−20, h, 10) and (20, h, 10), h the resting
    /// centre height at the spawn compression, upright and at rest, every wheel unsteered, not spinning, at the spawn
    /// compression and in contact, <c>lastSequence</c> 0; then the two vehicle event counts, 0.
    /// </summary>
    private static byte[] InitialState(CompiledVehicleConfig vehicles)
    {
        var version1 = TestStates.Build(0, []);
        Assert.Equal(V1PartLength, version1.Length);
        var height = VehicleWorlds.RestingCentreHeight(0f, AttachY, RestLength, WheelRadius, vehicles.SpawnCompression);
        var bytes = new byte[V1PartLength + 2 + (VehicleLength * VehicleCount) + 2 + 2];
        version1.CopyTo(bytes, 0);
        var span = bytes.AsSpan(V1PartLength);
        BinaryPrimitives.WriteUInt16LittleEndian(span, VehicleCount);
        for (var v = 0; v < VehicleCount; v++)
        {
            var record = span.Slice(2 + (VehicleLength * v), VehicleLength);
            BinaryPrimitives.WriteUInt32LittleEndian(record, Ids[v]);
            BinaryPrimitives.WriteSingleLittleEndian(record[4..], v == 0 ? -20f : 20f);
            BinaryPrimitives.WriteSingleLittleEndian(record[8..], height);
            BinaryPrimitives.WriteSingleLittleEndian(record[12..], 10f);
            BinaryPrimitives.WriteSingleLittleEndian(record[28..], 1f);
            for (var w = 0; w < WheelCount; w++)
            {
                var wheel = record.Slice(WheelsOffset + (WheelLength * w), WheelLength);
                BinaryPrimitives.WriteSingleLittleEndian(wheel[8..], vehicles.SpawnCompression);
                wheel[12] = 1;
            }

            BinaryPrimitives.WriteUInt32LittleEndian(record[LastSequenceOffset..], 0u);
        }

        return bytes;
    }

    private static VehicleFloat Field(string fieldPath) =>
        Floats.Single(f => string.Equals(f.Path, fieldPath, StringComparison.Ordinal));

    private static VehicleFloat[] BuildFloats()
    {
        var floats = new List<VehicleFloat>();
        for (var v = 0; v < VehicleCount; v++)
        {
            foreach (var (name, offset) in BodyFields)
            {
                floats.Add(new VehicleFloat($"vehicles[{v}].{name}", v, -1, name, offset));
            }

            for (var w = 0; w < WheelCount; w++)
            {
                foreach (var (name, offset) in WheelFields)
                {
                    floats.Add(new VehicleFloat($"vehicles[{v}].wheels[{w}].{name}", v, w, name, WheelsOffset + (WheelLength * w) + offset));
                }
            }
        }

        return [.. floats];
    }

    private static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    /// <summary>
    /// One vehicle <c>f32</c>: its path, the vehicle's index, the wheel (−1 for a body float), its name within the
    /// body or wheel record, and its offset in the 112-byte vehicle record.
    /// </summary>
    private sealed record VehicleFloat(string Path, int Vehicle, int Wheel, string Name, int RecordOffset);
}
