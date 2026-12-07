using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Fixture;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Fixture;

/// <summary>
/// The fixture engine (FR-035, specs/016-vehicle-physics-selection/research.md R22,
/// contracts/engine-adapter.md#adapters): a small, stateless rigid-body model behind
/// <see cref="IVehicleEngine"/> that integrates the chassis under gravity, resolves chassis against the
/// static world and chassis against chassis with inelastic impulses, sizes its internal substeps from the
/// configured top speed and contact tolerance (bounded at 64), and steps on the calling thread. With no
/// fault it must itself pass every check, so these tests hold it to the plain physics first.
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contracts: <c>EngineCatalog.Create(string engine, string
/// repositoryRoot)</c> (<c>MmoEngine.SimCore.Vehicles.Server</c>, tasks.md T044), which builds the
/// server's factory for an engine name from its pin file <c>simcore/vehicles/engines/&lt;engine&gt;.json</c>
/// and identity inputs under <c>repositoryRoot</c>, with no fault for the fixture; and on
/// <c>FixtureEngine</c> (<c>MmoEngine.SimCore.Vehicles.Fixture</c>), the type the fixture factory creates:
/// the constant <c>MaxInternalSubsteps</c> (64), <c>InternalSubsteps</c> (the count <c>Load</c> derived from
/// the configuration) and <c>LastStepThreadId</c> (the managed thread ID that ran the last <c>Step</c>'s
/// integration, 0 before the first).
/// </para>
/// <para>
/// The world tests step through the core: a version 2 stream built with the contract's version 2
/// <see cref="RecordedStream"/> constructor (contracts/vehicle-formats.md#api), its initial state written by
/// <see cref="VehicleStates.Encode(uint, VehicleFrame)"/>, run by <see cref="VehicleRuns.Run(byte[], byte[], IVehicleEngineFactory?, int)"/>
/// (<c>StreamRunner.Run</c> over a <c>SimWorld</c> with the fixture engine) on the committed vehicle world,
/// which checks no expected hash, so each step's expected hashes are 0. A faulted step is the runner's
/// <c>StepFaultException</c>. The configuration is the committed <c>simcore/vehicles/config/default.json</c>
/// (015's placeholders and the vehicle placeholders), with its step rate set to the row's. Vehicles stand
/// on the vehicle world's flat lane at (100, 28), which is flat at y = 0, far from the thin wall.
/// </para>
/// </remarks>
public sealed class FixtureEngineTests
{
    /// <summary>The lane point every world test stands its vehicle on: flat ground, 330 m before the thin wall.</summary>
    private const float LaneX = 100f;
    private const float LaneZ = 28f;

    /// <summary>The arena point the box-against-box test drops its two chassis above.</summary>
    private const float ArenaX = 100f;
    private const float ArenaZ = 280f;

    /// <summary>The height the box-against-box pair starts at, so neither reaches the ground in its steps.</summary>
    private const float DropHeight = 20f;

    private const ulong MatchSalt = 0x0123456789abcdefUL;

    /// <summary>US1-style rest: the vehicle's speed stays below this, m/s.</summary>
    private const double RestSpeed = 0.1;

    private const int RestSteps = 100;
    private const int StatelessSteps = 600;

    /// <summary>The pair's closing speed (2 × 4 m/s) and its 10% bound after the contact (selection.json's collision placeholders).</summary>
    private const double ClosingSpeed = 8.0;
    private const double ClosingSpeedBound = 0.8;
    private const int ClosingWithinSteps = 3;
    private const int ClosingSteps = 10;

    /// <summary>The gap between the pair's facing chassis faces at the start, m: closed within the first step at every rate.</summary>
    private const float StartGap = 0.05f;

    /// <summary>The bound on |q|² a committed orientation keeps (contracts/vehicle-formats.md, Vehicle record).</summary>
    private const double MinNormSquared = 0.998;
    private const double MaxNormSquared = 1.002;

    /// <summary>The committed vehicle world's bytes, read once.</summary>
    private static readonly Lazy<byte[]> VehicleWorldBytes = new(VehicleRuns.ReadVehicleWorld);

    /// <summary>The committed vehicle world, decoded once.</summary>
    private static readonly Lazy<CollisionWorld> VehicleWorld = new(() => CollisionFile.Decode(VehicleWorldBytes.Value));

    /// <summary>The committed vehicle world's kept static triangles, the engine's <c>Load</c> input.</summary>
    private static readonly Lazy<StaticTriangle[]> Triangles = new(() =>
    {
        var world = VehicleWorld.Value;
        var triangles = new StaticTriangle[world.StaticTriangleCount];
        world.CopyStaticTriangles(triangles);
        return triangles;
    });

    /// <summary>
    /// The types whose use could run fixture code on another thread: starting a thread, queueing work, a
    /// timer, a synchronization context, a task or an async method's builder.
    /// <c>System.Threading.Thread</c> is checked member by member below.
    /// </summary>
    private static readonly string[] OtherThreadTypes =
    [
        "System.Threading.ThreadPool",
        "System.Threading.ThreadPoolBoundHandle",
        "System.Threading.ThreadStart",
        "System.Threading.ParameterizedThreadStart",
        "System.Threading.WaitCallback",
        "System.Threading.Timer",
        "System.Threading.TimerCallback",
        "System.Threading.SynchronizationContext",
        "System.Threading.ExecutionContext",
        "System.Threading.Tasks.Task",
        "System.Threading.Tasks.Task`1",
        "System.Threading.Tasks.TaskFactory",
        "System.Threading.Tasks.TaskFactory`1",
        "System.Threading.Tasks.TaskScheduler",
        "System.Threading.Tasks.TaskCompletionSource",
        "System.Threading.Tasks.TaskCompletionSource`1",
        "System.Threading.Tasks.Parallel",
        "System.Threading.Tasks.ValueTask",
        "System.Threading.Tasks.ValueTask`1",
        "System.Runtime.CompilerServices.IAsyncStateMachine",
        "System.Runtime.CompilerServices.AsyncTaskMethodBuilder",
        "System.Runtime.CompilerServices.AsyncTaskMethodBuilder`1",
        "System.Runtime.CompilerServices.AsyncVoidMethodBuilder",
        "System.Runtime.CompilerServices.AsyncValueTaskMethodBuilder",
        "System.Runtime.CompilerServices.AsyncValueTaskMethodBuilder`1",
    ];

    /// <summary>The only <c>System.Threading.Thread</c> members the fixture may reference: reading the current thread's ID.</summary>
    private static readonly string[] AllowedThreadMembers = ["get_CurrentThread", "get_ManagedThreadId"];

    /// <summary>The rows of <see cref="AVehicleOnItsSideOrRoofKeepsSteppingAndStaysFinite"/>: each pose at each rate.</summary>
    public static TheoryData<string, int> SideAndRoof => TestRates.WithRateLast("on its side", "on its roof");

    /// <summary>
    /// The rows of <see cref="InternalSubstepsAreBoundedAt64"/>: top speed (m/s), contact tolerance (m), step
    /// rate (Hz) and substeps, from the placeholders to the rule table's extremes, including three whose
    /// unbounded count would pass 64 and one whose count is exactly 64.
    /// </summary>
    public static TheoryData<float, float, int, int> SubstepCases => new()
    {
        { 20f, 0.03f, 20, 1 },
        { 20f, 0.03f, 30, 1 },
        { 20f, 0.03f, 60, 1 },
        { 150f, 0.001f, 20, 1 },
        { 150f, 0.03f, 60, 1 },
        { 57.6f, 0.03f, 30, 1 },
        { 150f, 0.5f, 20, 1 },
        { 0.5f, 0.5f, 60, 8 },
        { 0.5f, 0.001f, 60, 8 },
        { 20f, 0.001f, 60, 8 },
    };

    /// <summary>
    /// FR-035, research R22: the fixture with no fault holds a vehicle at rest. Given one vehicle on the
    /// flat lane, upright, at rest, its centre at the height where each wheel's ray meets the ground with
    /// <c>SpawnCompression</c> (<c>0 − attach.y + suspensionRestLength + wheelRadius − SpawnCompression</c>)
    /// and its wheels at that compression, When it steps 100 times with no command at the row's rate, Then
    /// every step commits, and at every step its speed is below 0.1 m/s and all four wheels' <c>contact</c>
    /// is 1.
    /// </summary>
    [Theory]
    [MemberData(nameof(TestRates.All), MemberType = typeof(TestRates))]
    public void AVehicleAtSpawnCompressionOnFlatGroundStaysAtRest(int hz)
    {
        var factory = Factory();
        var (_, vehicleConfig) = Placeholders(hz);
        var compiled = CompiledVehicleConfig.Create(vehicleConfig, hz);
        var ground = VehicleWorld.Value.HeightAt(LaneX, LaneZ);
        Assert.True(ground == 0f, $"the flat lane at ({LaneX}, {LaneZ}) is at y = {ground}, not 0");
        var centre = (float)((double)ground - vehicleConfig.Wheels![0]!.Attach!.Y + vehicleConfig.SuspensionRestLength + vehicleConfig.WheelRadius - compiled.SpawnCompression);
        var vehicle = new VehicleRecord
        {
            Id = 1,
            Position = (LaneX, centre, LaneZ),
            Wheels = SyntheticTrajectories.Wheels(contact: 1, compression: compiled.SpawnCompression),
        };

        var run = RunStream(factory, hz, [vehicle], RestSteps);

        Assert.Equal(RestSteps, run.Steps.Count);
        var failures = new List<string>();
        for (var k = 0; k < run.Steps.Count; k++)
        {
            var step = run.Steps[k];
            if (!OneVehicleAtStep(step, k, failures))
            {
                continue;
            }

            var v = step.Decoded.Vehicles[0];
            var speed = Length(v.LinearVelocity);
            if (!(speed < RestSpeed))
            {
                failures.Add($"step {step.Step}: speed {speed} m/s, not below {RestSpeed}");
            }

            for (var w = 0; w < 4; w++)
            {
                if (v.Wheels[w].Contact != 1)
                {
                    failures.Add($"step {step.Step}: wheel {w}'s contact is {v.Wheels[w].Contact}, not 1");
                }
            }
        }

        Assert.True(failures.Count == 0, $"{hz} Hz: {failures.Count} failures, the first: {string.Join("\n", failures.Take(20))}");
    }

    /// <summary>
    /// contracts/engine-adapter.md#adapters, the fixture's history-free mode: "stateless by construction".
    /// Given two fresh instances, each loaded with the vehicle world and the placeholders and begun with
    /// vehicles 1 and 2 (one tilted and spinning above the lane, one sliding into it, so they meet each
    /// other and the ground), When both step the same bodies 600 times at the row's rate, each call's input
    /// the first instance's last output, Then every output of the two is the same bits, every field finite;
    /// a third instance, fresh, given the input of call 300 gives the first's output of that call; and the
    /// bodies moved, so the run integrated something.
    /// </summary>
    [Theory]
    [MemberData(nameof(TestRates.All), MemberType = typeof(TestRates))]
    public void TwoInstancesGiveIdenticalBodies(int hz)
    {
        var factory = Factory();
        var (_, vehicleConfig) = Placeholders(hz);
        var compiled = CompiledVehicleConfig.Create(vehicleConfig, hz);
        uint[] ids = [1, 2];
        var first = Begun(factory, compiled, ids);
        var second = Begun(factory, compiled, ids);
        var start = TumblingPair();
        var bodies = (VehicleBody[])start.Clone();
        var fromFirst = new VehicleBody[bodies.Length];
        var fromSecond = new VehicleBody[bodies.Length];
        VehicleBody[] middleInput = [];
        VehicleBody[] middleOutput = [];
        var failures = new List<string>();

        for (var call = 0; call < StatelessSteps; call++)
        {
            var a = first.Step(bodies, fromFirst, compiled.SubstepLength);
            var b = second.Step(bodies, fromSecond, compiled.SubstepLength);
            Assert.True(a.Code == EngineResultCode.Ok && b.Code == EngineResultCode.Ok, $"{hz} Hz, call {call}: the instances returned {a} and {b}");
            for (var i = 0; i < bodies.Length; i++)
            {
                if (!Bits(fromFirst[i]).AsSpan().SequenceEqual(Bits(fromSecond[i])))
                {
                    failures.Add($"call {call}, body {i}: {Describe(fromFirst[i])} from the first instance, {Describe(fromSecond[i])} from the second");
                }

                if (!AllFinite(fromFirst[i]))
                {
                    failures.Add($"call {call}, body {i}: a field is not finite: {Describe(fromFirst[i])}");
                }
            }

            if (call == StatelessSteps / 2)
            {
                middleInput = (VehicleBody[])bodies.Clone();
                middleOutput = (VehicleBody[])fromFirst.Clone();
            }

            fromFirst.CopyTo(bodies, 0);
        }

        var third = Begun(factory, compiled, ids);
        var fromThird = new VehicleBody[bodies.Length];
        Assert.Equal(EngineResultCode.Ok, third.Step(middleInput, fromThird, compiled.SubstepLength).Code);
        for (var i = 0; i < bodies.Length; i++)
        {
            if (!Bits(fromThird[i]).AsSpan().SequenceEqual(Bits(middleOutput[i])))
            {
                failures.Add($"call {StatelessSteps / 2}, body {i}: a fresh instance gave {Describe(fromThird[i])}, the first instance {Describe(middleOutput[i])}");
            }

            var moved = Length(Subtract(bodies[i].Position, start[i].Position));
            if (!(moved > 1.0))
            {
                failures.Add($"body {i} moved {moved} m in {StatelessSteps} calls; the run integrated nothing");
            }
        }

        Assert.True(failures.Count == 0, $"{hz} Hz: {failures.Count} failures, the first: {string.Join("\n", failures.Take(20))}");
    }

    /// <summary>
    /// contracts/engine-adapter.md#adapters: "internal substeps from the configured top speed and contact
    /// tolerance (bounded at 64)". Given a configuration with the row's top speed (and
    /// <c>reverseTopSpeed</c> at most it, VR05), contact tolerance, step rate and substeps, When a fresh
    /// fixture instance loads it, Then <c>FixtureEngine.MaxInternalSubsteps</c> is 64 and the count the
    /// instance derived is in [1, 64]; where a substep at top speed travels at least 64 tolerances it is
    /// exactly 64; and otherwise it is the fewest internal substeps in which a body at top speed moves at
    /// most the contact tolerance per internal substep (from <c>travel / tolerance</c> to its ceiling, with a
    /// relative margin of 10⁻⁶ for float rounding).
    /// </summary>
    [Theory]
    [MemberData(nameof(SubstepCases))]
    public void InternalSubstepsAreBoundedAt64(float topSpeed, float contactTolerance, int hz, int substeps)
    {
        var factory = Factory();
        var (_, vehicleConfig) = Placeholders(hz);
        vehicleConfig.TopSpeed = topSpeed;
        vehicleConfig.ReverseTopSpeed = System.Math.Min(vehicleConfig.ReverseTopSpeed, topSpeed);
        vehicleConfig.ContactTolerance = contactTolerance;
        vehicleConfig.Substeps = substeps;
        var compiled = CompiledVehicleConfig.Create(vehicleConfig, hz);
        var engine = Assert.IsType<FixtureEngine>(factory.Create());

        Assert.Equal(EngineResultCode.Ok, engine.Load(Triangles.Value, compiled).Code);

        var label = $"top speed {topSpeed} m/s, tolerance {contactTolerance} m, {hz} Hz, {substeps} substeps";
        var count = engine.InternalSubsteps;
        var ratio = (double)topSpeed * compiled.SubstepLength / contactTolerance;
        var bound = FixtureEngine.MaxInternalSubsteps;
        Assert.Equal(64, bound);
        Assert.True(count >= 1 && count <= 64, $"{label}: {count} internal substeps, outside [1, 64]");
        if (ratio >= 64.0)
        {
            Assert.True(count == 64, $"{label}: a substep at top speed travels {ratio} tolerances, so the count is bounded at 64, not {count}");
        }
        else
        {
            Assert.True(
                count >= ratio * (1.0 - 1e-6),
                $"{label}: {count} internal substeps let a body at top speed move {ratio / count} tolerances in one, more than 1");
            Assert.True(
                count <= System.Math.Max(1.0, System.Math.Ceiling(ratio * (1.0 + 1e-6))),
                $"{label}: {count} internal substeps, more than the {System.Math.Max(1.0, System.Math.Ceiling(ratio))} that keep a body at top speed within the tolerance");
        }
    }

    /// <summary>
    /// research R22, "chassis-against-chassis by the core's oriented-box separating-axis test with an
    /// inelastic normal impulse", held to the selection's collision placeholders (closing speed at most 10%
    /// within 3 steps). Given two upright chassis 20 m above the arena, nose to tail along Z 0.05 m apart,
    /// closing at 8 m/s (4 m/s each), When they step 10 times at the row's rate, Then from step 3 on the
    /// closing speed along the line between their centres is at most 0.8 m/s, and they do not separate
    /// faster than that either (an inelastic impulse, not a bounce), and the rear chassis stays behind the
    /// front one at every step (no pass-through).
    /// </summary>
    [Theory]
    [MemberData(nameof(TestRates.All), MemberType = typeof(TestRates))]
    public void BoxAgainstBoxResolvesWithAnInelasticImpulse(int hz)
    {
        var factory = Factory();
        var (_, vehicleConfig) = Placeholders(hz);
        var compiled = CompiledVehicleConfig.Create(vehicleConfig, hz);
        var engine = Begun(factory, compiled, [1, 2]);
        var halfLength = vehicleConfig.ChassisHalfExtents!.Z;
        var bodies = new VehicleBody[]
        {
            new()
            {
                Id = 1,
                Position = new Vec3(ArenaX, DropHeight, ArenaZ),
                Orientation = new Quat(0f, 0f, 0f, 1f),
                LinearVelocity = new Vec3(0f, 0f, 4f),
                AngularVelocity = new Vec3(0f, 0f, 0f),
            },
            new()
            {
                Id = 2,
                Position = new Vec3(ArenaX, DropHeight, ArenaZ + (2f * halfLength) + StartGap),
                Orientation = new Quat(0f, 0f, 0f, 1f),
                LinearVelocity = new Vec3(0f, 0f, -4f),
                AngularVelocity = new Vec3(0f, 0f, 0f),
            },
        };
        Assert.True(System.Math.Abs(Closing(bodies) - ClosingSpeed) < 1e-9, $"the pair starts closing at {Closing(bodies)} m/s, not 8");
        var output = new VehicleBody[bodies.Length];
        var failures = new List<string>();

        for (var step = 1; step <= ClosingSteps; step++)
        {
            Assert.Equal(EngineResultCode.Ok, engine.Step(bodies, output, compiled.SubstepLength).Code);
            var closing = Closing(output);
            if (!(output[1].Position.Z > output[0].Position.Z))
            {
                failures.Add($"step {step}: the rear chassis is at z {output[0].Position.Z}, the front one at {output[1].Position.Z}; they passed through each other");
            }

            if (step >= ClosingWithinSteps && !(System.Math.Abs(closing) <= ClosingSpeedBound))
            {
                failures.Add($"step {step}: the pair closes at {closing} m/s (negative: separates), beyond ±{ClosingSpeedBound}");
            }

            output.CopyTo(bodies, 0);
        }

        Assert.True(failures.Count == 0, $"{hz} Hz: {string.Join("\n", failures)}");
    }

    /// <summary>
    /// FR-002, data-model.md (Engine identity) and contracts/engine-adapter.md#engine-identity: the fixture's
    /// identity is engine <c>Fixture</c> (code 255), release <c>fixture-1</c>, and the fingerprint of its pin
    /// file. Given the committed <c>simcore/vehicles/engines/fixture.json</c>, When the server catalog builds
    /// the <c>fixture</c> factory and it creates an engine, Then the pin file names engine <c>fixture</c> and
    /// release <c>fixture-1</c>; the factory's identity is <see cref="EngineCode.Fixture"/>, <c>fixture-1</c>,
    /// and the pin file's fingerprint with no fault (<c>EngineIdentityFingerprint.Compute(pinFile,
    /// repositoryRoot)</c>, tasks.md T044, the API <c>EngineIdentityFingerprintTests</c> holds to the contract's
    /// byte sequence), which is also what <c>simcore vehicles identity --engine fixture</c> prints
    /// (<c>fixture fixture-1 &lt;16 hex&gt;</c>, exit 0, in a fresh process at the repository root); and the
    /// engine's identity is the factory's.
    /// </summary>
    [Fact]
    public void IdentityIsFixtureFixture1AndItsFingerprint()
    {
        using var pin = JsonDocument.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "engines", "fixture.json"));
        var factory = Factory();
        var engine = factory.Create();

        var fingerprint = EngineIdentityFingerprint.Compute(RepoPaths.Combine("simcore", "vehicles", "engines", "fixture.json"), RepoPaths.Root);
        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess("vehicles", "identity", "--engine", "fixture");

        Assert.Equal("fixture", pin.RootElement.GetProperty("engine").GetString());
        Assert.Equal("fixture-1", pin.RootElement.GetProperty("release").GetString());
        Assert.Equal(EngineCode.Fixture, factory.Identity.Engine);
        Assert.Equal("fixture-1", factory.Identity.Release);
        Assert.Equal(fingerprint, factory.Identity.Fingerprint);
        Assert.Equal(factory.Identity, engine.Identity);
        Assert.True(exit == 0, $"simcore vehicles identity --engine fixture exited {exit}; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal($"fixture fixture-1 {factory.Identity.Fingerprint:x16}\n", stdout);
    }

    /// <summary>
    /// contracts/engine-adapter.md#adapters, "bodies stepped on the calling thread", and spec Edge Cases ("An
    /// engine that starts worker threads: every candidate steps on the calling thread only"). Given a loaded
    /// and begun fixture instance, When a new thread calls <c>Step</c>, and then the test's own thread does,
    /// Then each call returns <c>Ok</c> and the thread ID the engine recorded inside <c>Step</c>
    /// (<c>LastStepThreadId</c>) is the calling thread's each time, the two callers being different threads;
    /// and the fixture assembly (its project's own build output, the assembly loaded here by full name) references
    /// nothing that runs code on another thread: no thread start, thread
    /// pool, timer, synchronization context, task or async builder type, and of
    /// <c>System.Threading.Thread</c> only <c>CurrentThread</c> and <c>ManagedThreadId</c>.
    /// </summary>
    [Fact]
    public void StepsOnTheCallingThread()
    {
        const int Hz = 30;
        var factory = Factory();
        var (_, vehicleConfig) = Placeholders(Hz);
        var compiled = CompiledVehicleConfig.Create(vehicleConfig, Hz);
        var engine = Assert.IsType<FixtureEngine>(factory.Create());
        Assert.Equal(EngineResultCode.Ok, engine.Load(Triangles.Value, compiled).Code);
        Assert.Equal(EngineResultCode.Ok, engine.Begin([1u]).Code);
        VehicleBody[] input =
        [
            new()
            {
                Id = 1,
                Position = new Vec3(LaneX, 2f, LaneZ),
                Orientation = new Quat(0f, 0f, 0f, 1f),
                LinearVelocity = new Vec3(1f, 0f, 0f),
                AngularVelocity = new Vec3(0f, 0f, 0f),
            },
        ];
        var output = new VehicleBody[input.Length];
        var callerId = 0;
        var insideId = -1;
        var result = default(EngineResult);

        var thread = new Thread(() =>
        {
            callerId = Environment.CurrentManagedThreadId;
            result = engine.Step(input, output, compiled.SubstepLength);
            insideId = engine.LastStepThreadId;
        });
        thread.Start();
        thread.Join();
        var again = engine.Step(input, output, compiled.SubstepLength);
        var insideAgain = engine.LastStepThreadId;

        Assert.Equal(EngineResultCode.Ok, result.Code);
        Assert.Equal(EngineResultCode.Ok, again.Code);
        Assert.True(callerId != Environment.CurrentManagedThreadId, "the new thread has the test thread's ID");
        Assert.True(insideId == callerId, $"Step called on thread {callerId} recorded thread {insideId}");
        Assert.True(insideAgain == Environment.CurrentManagedThreadId, $"Step called on thread {Environment.CurrentManagedThreadId} recorded thread {insideAgain}");
        // The fixture project's own build output, not the copy beside the tests: coverlet.collector instruments that
        // one in place when the tests run with coverage, and its tracker calls Thread.Sleep (tasks.md T133a).
        var shipped = RepoPaths.BuildOutput("MmoEngine.SimCore.Vehicles.Fixture", "MmoEngine.SimCore.Vehicles.Fixture.dll");
        Assert.Equal(typeof(FixtureEngine).Assembly.FullName, AssemblyName.GetAssemblyName(shipped).FullName);
        var references = OtherThreadReferences(shipped);
        Assert.True(references.Count == 0, $"the fixture assembly references what can run code on another thread: {string.Join(", ", references)}");
    }

    /// <summary>
    /// spec Edge Cases: "A vehicle that rolls onto its roof or side stays a valid state and keeps stepping"
    /// (data-model.md, Vehicle state). Given one vehicle on the flat lane, at rest, rotated 90° about Z (on
    /// its side) or 180° about X (on its roof), its lowest chassis corner on the ground, its wheels out of
    /// contact, When it steps 100 times with no command through the core's world at the row's rate, Then
    /// every step commits (no <c>StepFault</c>: the run throws none and records steps 1 to 100), and at every
    /// step every body field (position, orientation, linear and angular velocity) is finite and |q|² stays
    /// within [0.998, 1.002].
    /// </summary>
    [Theory]
    [MemberData(nameof(SideAndRoof))]
    public void AVehicleOnItsSideOrRoofKeepsSteppingAndStaysFinite(string pose, int hz)
    {
        var halfRoot = (float)System.Math.Sqrt(0.5);
        (float X, float Y, float Z, float W) orientation = pose switch
        {
            "on its side" => (0f, 0f, halfRoot, halfRoot),
            "on its roof" => (1f, 0f, 0f, 0f),
            _ => throw new ArgumentOutOfRangeException(nameof(pose), pose, "Unknown pose."),
        };
        var factory = Factory();
        var (_, vehicleConfig) = Placeholders(hz);
        var ground = VehicleWorld.Value.HeightAt(LaneX, LaneZ);
        var centre = (float)((double)ground + RestingCentreAboveGround(vehicleConfig, orientation));
        var vehicle = new VehicleRecord
        {
            Id = 1,
            Position = (LaneX, centre, LaneZ),
            Orientation = orientation,
            Wheels = SyntheticTrajectories.Wheels(contact: 0),
        };

        var run = RunStream(factory, hz, [vehicle], RestSteps);

        Assert.Equal(RestSteps, run.Steps.Count);
        var failures = new List<string>();
        for (var k = 0; k < run.Steps.Count; k++)
        {
            var step = run.Steps[k];
            if (!OneVehicleAtStep(step, k, failures))
            {
                continue;
            }

            var v = step.Decoded.Vehicles[0];
            float[] fields =
            [
                v.Position.X, v.Position.Y, v.Position.Z,
                v.Orientation.X, v.Orientation.Y, v.Orientation.Z, v.Orientation.W,
                v.LinearVelocity.X, v.LinearVelocity.Y, v.LinearVelocity.Z,
                v.AngularVelocity.X, v.AngularVelocity.Y, v.AngularVelocity.Z,
            ];
            if (!fields.All(float.IsFinite))
            {
                failures.Add($"step {step.Step}: a body field is not finite: {string.Join(", ", fields)}");
                continue;
            }

            var q = v.Orientation;
            var normSquared = ((double)q.X * q.X) + ((double)q.Y * q.Y) + ((double)q.Z * q.Z) + ((double)q.W * q.W);
            if (!(normSquared >= MinNormSquared && normSquared <= MaxNormSquared))
            {
                failures.Add($"step {step.Step}: |q|² is {normSquared}, outside [{MinNormSquared}, {MaxNormSquared}]");
            }
        }

        Assert.True(failures.Count == 0, $"{pose} at {hz} Hz: {failures.Count} failures, the first: {string.Join("\n", failures.Take(20))}");
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>The server's fixture factory, with no fault.</summary>
    private static IVehicleEngineFactory Factory() => EngineCatalog.Create("fixture", RepoPaths.Root);

    /// <summary>The committed <c>simcore/vehicles/config/default.json</c>, bound, with its step rate set to <paramref name="hz"/>.</summary>
    private static (SimConfig Config, VehicleConfig Vehicles) Placeholders(int hz)
    {
        var load = SimConfigJson.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "config", "default.json"));
        Assert.Empty(load.Errors);
        var config = Assert.IsType<SimConfig>(load.Config);
        var vehicles = Assert.IsType<VehicleConfig>(load.VehicleConfig);
        config.StepRateHz = hz;
        return (config, vehicles);
    }

    /// <summary>A fresh instance of <paramref name="factory"/>'s engine, loaded with the vehicle world and begun with <paramref name="ids"/>.</summary>
    private static IVehicleEngine Begun(IVehicleEngineFactory factory, CompiledVehicleConfig compiled, uint[] ids)
    {
        var engine = factory.Create();
        Assert.Equal(EngineResultCode.Ok, engine.Load(Triangles.Value, compiled).Code);
        Assert.Equal(EngineResultCode.Ok, engine.Begin(ids).Code);
        return engine;
    }

    /// <summary>
    /// A version 2 stream at <paramref name="hz"/> with <paramref name="vehicles"/> at step 0 and
    /// <paramref name="steps"/> steps with no command, recorded with the factory's identity on the committed
    /// vehicle world, run through <c>StreamRunner</c> with <paramref name="factory"/>. A refusal or a faulted
    /// step throws (<c>CoreFormatException</c>, <c>StepFaultException</c>, whose message names the step, the
    /// fault and the field) and fails the test.
    /// </summary>
    private static VehicleRun RunStream(IVehicleEngineFactory factory, int hz, VehicleRecord[] vehicles, int steps)
    {
        var (config, vehicleConfig) = Placeholders(hz);
        var initial = VehicleStates.Encode(0, new VehicleFrame(vehicles));
        var entries = new RecordedStep[steps];
        for (var k = 0; k < steps; k++)
        {
            entries[k] = new RecordedStep((uint)(k + 1), [], [], 0UL, 0UL);
        }

        var stream = new RecordedStream(
            SimCoreVersion.RulesRevision,
            SimCoreVersion.VehicleRulesRevision,
            factory.Identity,
            hz,
            0UL,
            MatchSalt,
            VehicleWorld.Value.Checksum,
            config,
            vehicleConfig,
            initial,
            entries);
        return VehicleRuns.Run(stream.Encode(), VehicleWorldBytes.Value, factory);
    }

    /// <summary>True when record <paramref name="k"/> is step k + 1 with exactly vehicle 1; otherwise adds why.</summary>
    private static bool OneVehicleAtStep(VehicleRunStep step, int k, List<string> failures)
    {
        if (step.Step != (uint)(k + 1))
        {
            failures.Add($"record {k} is step {step.Step}, not {k + 1}");
            return false;
        }

        if (step.Decoded.Vehicles.Count != 1 || step.Decoded.Vehicles[0].Id != 1)
        {
            failures.Add($"step {step.Step} holds {step.Decoded.Vehicles.Count} vehicles, not exactly vehicle 1");
            return false;
        }

        return true;
    }

    /// <summary>
    /// The height of the centre of mass above flat ground at which the lowest corner of the chassis box (the
    /// configured half-extents, offset by <c>chassisOffsetY</c> in the chassis frame) touches it, for
    /// <paramref name="orientation"/>: minus the lowest corner's world y, in double.
    /// </summary>
    private static double RestingCentreAboveGround(VehicleConfig config, (float X, float Y, float Z, float W) orientation)
    {
        var half = config.ChassisHalfExtents!;
        double x = orientation.X, y = orientation.Y, z = orientation.Z, w = orientation.W;
        var lowest = double.MaxValue;
        double[] signs = [-1.0, 1.0];
        foreach (var sx in signs)
        {
            foreach (var sy in signs)
            {
                foreach (var sz in signs)
                {
                    var cx = sx * half.X;
                    var cy = config.ChassisOffsetY + (sy * half.Y);
                    var cz = sz * half.Z;
                    var worldY = (2.0 * ((x * y) + (w * z)) * cx) + ((1.0 - (2.0 * ((x * x) + (z * z)))) * cy) + (2.0 * ((y * z) - (w * x)) * cz);
                    lowest = System.Math.Min(lowest, worldY);
                }
            }
        }

        return -lowest;
    }

    /// <summary>
    /// Vehicles 1 and 2 on the lane: vehicle 1 tilted 25° about X and 15° about Z, 2.5 m up, moving +X at 5
    /// m/s and spinning; vehicle 2 turned 90° about Y, 1.6 m up, moving −X at 5 m/s, 10 m ahead, so they
    /// meet within the first second and then fall, tumble and slide on the ground.
    /// </summary>
    private static VehicleBody[] TumblingPair()
    {
        var tilt = SyntheticTrajectories.Multiply(
            SyntheticTrajectories.AxisAngle(1.0, 0.0, 0.0, 25.0),
            SyntheticTrajectories.AxisAngle(0.0, 0.0, 1.0, 15.0));
        var turned = SyntheticTrajectories.Heading(90.0);
        return
        [
            new()
            {
                Id = 1,
                Position = new Vec3(LaneX - 40f, 2.5f, LaneZ),
                Orientation = new Quat(tilt.X, tilt.Y, tilt.Z, tilt.W),
                LinearVelocity = new Vec3(5f, 0f, 0.3f),
                AngularVelocity = new Vec3(0.6f, 1.1f, -0.4f),
            },
            new()
            {
                Id = 2,
                Position = new Vec3(LaneX - 30f, 1.6f, LaneZ + 0.4f),
                Orientation = new Quat(turned.X, turned.Y, turned.Z, turned.W),
                LinearVelocity = new Vec3(-5f, 0f, 0f),
                AngularVelocity = new Vec3(0f, -0.5f, 0.2f),
            },
        ];
    }

    /// <summary>The speed at which body 0 closes on body 1 along the line between their centres, in double; negative when they separate.</summary>
    private static double Closing(VehicleBody[] bodies)
    {
        var between = Subtract(bodies[1].Position, bodies[0].Position);
        var distance = Length(between);
        var relative = Subtract(bodies[0].LinearVelocity, bodies[1].LinearVelocity);
        return ((relative.X * between.X) + (relative.Y * between.Y) + (relative.Z * between.Z)) / distance;
    }

    /// <summary>The body's ID and its 13 floats' bits, in the ABI's order.</summary>
    private static uint[] Bits(VehicleBody body) =>
    [
        body.Id,
        BitConverter.SingleToUInt32Bits(body.Position.X),
        BitConverter.SingleToUInt32Bits(body.Position.Y),
        BitConverter.SingleToUInt32Bits(body.Position.Z),
        BitConverter.SingleToUInt32Bits(body.Orientation.X),
        BitConverter.SingleToUInt32Bits(body.Orientation.Y),
        BitConverter.SingleToUInt32Bits(body.Orientation.Z),
        BitConverter.SingleToUInt32Bits(body.Orientation.W),
        BitConverter.SingleToUInt32Bits(body.LinearVelocity.X),
        BitConverter.SingleToUInt32Bits(body.LinearVelocity.Y),
        BitConverter.SingleToUInt32Bits(body.LinearVelocity.Z),
        BitConverter.SingleToUInt32Bits(body.AngularVelocity.X),
        BitConverter.SingleToUInt32Bits(body.AngularVelocity.Y),
        BitConverter.SingleToUInt32Bits(body.AngularVelocity.Z),
    ];

    private static bool AllFinite(VehicleBody body) =>
        float.IsFinite(body.Position.X) && float.IsFinite(body.Position.Y) && float.IsFinite(body.Position.Z)
        && float.IsFinite(body.Orientation.X) && float.IsFinite(body.Orientation.Y) && float.IsFinite(body.Orientation.Z) && float.IsFinite(body.Orientation.W)
        && float.IsFinite(body.LinearVelocity.X) && float.IsFinite(body.LinearVelocity.Y) && float.IsFinite(body.LinearVelocity.Z)
        && float.IsFinite(body.AngularVelocity.X) && float.IsFinite(body.AngularVelocity.Y) && float.IsFinite(body.AngularVelocity.Z);

    private static string Describe(VehicleBody body) =>
        $"id {body.Id} position {body.Position} orientation ({body.Orientation.X:R}, {body.Orientation.Y:R}, {body.Orientation.Z:R}, {body.Orientation.W:R}) "
        + $"linear {body.LinearVelocity} angular {body.AngularVelocity}";

    private static (double X, double Y, double Z) Subtract(Vec3 a, Vec3 b) => ((double)a.X - b.X, (double)a.Y - b.Y, (double)a.Z - b.Z);

    private static double Length((double X, double Y, double Z) v) => System.Math.Sqrt((v.X * v.X) + (v.Y * v.Y) + (v.Z * v.Z));

    private static double Length((float X, float Y, float Z) v) => Length(((double)v.X, (double)v.Y, (double)v.Z));

    /// <summary>
    /// The references of the assembly at <paramref name="path"/>, read from its metadata, to a type of
    /// <see cref="OtherThreadTypes"/>, and to a <c>System.Threading.Thread</c> member outside
    /// <see cref="AllowedThreadMembers"/>.
    /// </summary>
    private static List<string> OtherThreadReferences(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var portable = new PEReader(file);
        var metadata = portable.GetMetadataReader();
        var found = new List<string>();
        foreach (var handle in metadata.TypeReferences)
        {
            var name = FullName(metadata, handle);
            if (Array.IndexOf(OtherThreadTypes, name) >= 0)
            {
                found.Add($"type {name}");
            }
        }

        foreach (var handle in metadata.MemberReferences)
        {
            var member = metadata.GetMemberReference(handle);
            if (member.Parent.Kind != HandleKind.TypeReference)
            {
                continue;
            }

            var parent = FullName(metadata, (TypeReferenceHandle)member.Parent);
            var name = metadata.GetString(member.Name);
            if (parent == "System.Threading.Thread" && Array.IndexOf(AllowedThreadMembers, name) < 0)
            {
                found.Add($"member {parent}.{name}");
            }
        }

        return found;
    }

    /// <summary>A type reference's namespace-qualified name; a nested type's is its declaring type's name, <c>+</c> and its own.</summary>
    private static string FullName(MetadataReader metadata, TypeReferenceHandle handle)
    {
        var reference = metadata.GetTypeReference(handle);
        var name = metadata.GetString(reference.Name);
        if (reference.ResolutionScope.Kind == HandleKind.TypeReference)
        {
            return $"{FullName(metadata, (TypeReferenceHandle)reference.ResolutionScope)}+{name}";
        }

        var space = metadata.GetString(reference.Namespace);
        return space.Length == 0 ? name : $"{space}.{name}";
    }
}
