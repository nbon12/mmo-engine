using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Server.Checks;
using MmoEngine.SimCore.Vehicles.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Checks;

/// <summary>
/// US1 scenario 9's check (specs/016-vehicle-physics-selection/spec.md; tasks.md T057, T072): "Given a vehicle
/// stream made for 20, 30 or 60 Hz, When it is stepped twice on one engine instance, reloaded from the initial
/// state between the runs, Then the check passes only if both runs give identical per-step hashes." Its denial
/// is the fault table's <c>state-survives-reload</c> (data-model.md, Fixture engine and fault table; research
/// R22): the fixture keeps state across <c>Load</c> on one instance, so the second run differs and the check
/// fails with <c>ServerNotReproducible</c>, naming the stream and the first step of the second run that differs.
/// A fresh instance per run could not catch it, which is why this check, alone among US1's, reuses one instance.
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contracts, settled here (tasks.md T057, T072), in
/// <c>MmoEngine.SimCore.Vehicles.Server.Checks</c>:
/// <c>RepeatRunCheck.Evaluate(string stream, ReadOnlySpan&lt;byte&gt; streamBytes, IReadOnlyList&lt;CollisionWorld&gt; worlds, IVehicleEngineFactory engines)</c>.
/// It opens the version 2 stream <c>streamBytes</c> holds as <c>StreamRunner</c> does (contracts/vehicle-formats.md,
/// Opening a version 2 stream to run) over the collision worlds keyed by checksum, creates exactly one engine
/// instance with <c>engines.Create()</c>, steps the stream from its initial state to its last step twice on that
/// instance, each run in its own world (so the instance is loaded twice, contracts/engine-adapter.md#interface:
/// <c>Load</c> "once per world"), compares the two runs' per-step full state hashes, and disposes the instance
/// exactly once, after its last call (Ownership). It returns the <c>CheckResult</c> of
/// <c>AccelerationCheckTests</c> with <c>Scenario</c> <c>"US1.9"</c>; on a failure, a
/// <c>CheckFailure</c> whose <c>Reason</c> is <c>"ServerNotReproducible"</c> (FR-037) and which carries that
/// reason's details (contracts/selection-report.md, reason details <c>{stream, step}</c>): <c>Stream</c>, the
/// stream's name (an addition to the sibling tests' <c>CheckFailure</c>), and <c>Step</c>, the first step of the
/// second run whose hash differs from the first run's. Each run's steps are S₀ + 1 to S₀ + n, the stream's
/// steps.
/// </para>
/// <para>
/// The streams are the fixture's committed <c>simcore/vehicles/streams/fixture/flat-accel-&lt;hz&gt;hz.mmrs</c>
/// (tasks.md T074), opened read-only through <see cref="VehicleRuns"/>, over the committed vehicle world. A model
/// fault enters the fixture's identity (contracts/vehicles-cli.md, Faults), so a faulted engine refuses the
/// committed stream with <c>EngineIdentityMismatch</c>; the faulted row runs the committed stream with its header's
/// <c>engineFingerprint</c> set to the faulted engine's (<see cref="VehicleStreamBytes.WithEngineFingerprint"/>,
/// trailer recomputed, in memory). That is the stream <c>streams record --engine fixture --fault
/// state-survives-reload</c> would record for this check's purposes: the flat-acceleration streams' commands
/// (<c>Forward</c> for 10 s) and initial state do not depend on the engine, and this check reads only the
/// commands and the initial state, never the expected hashes, which are US1 scenario 8's.
/// </para>
/// <para>
/// The test holds the check to the scenario's Given and When through a counting wrapper around the factory: one
/// instance created, loaded twice, stepped 2 × n × K times with no fault (K = <c>vehicles.substeps</c>, one engine
/// call per substep, data-model.md, World step order), disposed once and never called after. It computes the
/// Then independently: the stream run twice through <c>StreamRunner</c> on one shared instance (a wrapper
/// that ignores the runner's per-run <c>Dispose</c>, so the instance outlives the first run and is disposed once at
/// the end), whose two hash lists must be identical with no fault, and whose first differing step, with the fault,
/// is the step the check must name.
/// </para>
/// </remarks>
public sealed class RepeatRunCheckTests
{
    private const string Engine = "fixture";
    private const string Scenario = "US1.9";
    private const string ServerNotReproducible = "ServerNotReproducible";
    private const string NoFault = "none";
    private const string StateSurvivesReload = "state-survives-reload";

    /// <summary>The committed vehicle world's bytes, read once.</summary>
    private static readonly Lazy<byte[]> WorldFile = new(VehicleRuns.ReadVehicleWorld);

    /// <summary>The committed vehicle world, decoded once: the collision worlds the check is given.</summary>
    private static readonly Lazy<IReadOnlyList<CollisionWorld>> Worlds = new(() => [CollisionFile.Decode(WorldFile.Value)]);

    /// <summary>Rows <c>(fault, hz)</c>: no fault and <c>state-survives-reload</c>, each on <c>flat-accel-20hz</c>, <c>-30hz</c> and <c>-60hz</c>.</summary>
    public static TheoryData<string, int> Cases => TestRates.WithRateLast(NoFault, StateSurvivesReload);

    /// <summary>
    /// US1 scenario 9 on the fixture, and its <c>state-survives-reload</c> denial: Given the committed
    /// <c>flat-accel-&lt;hz&gt;hz</c> stream and the fixture engine with the row's fault, When
    /// <c>RepeatRunCheck.Evaluate</c> steps it twice on one engine instance, reloaded from the initial state
    /// between the runs, Then with no fault both runs give identical per-step hashes and the verdict is
    /// <c>Pass</c>; with <c>state-survives-reload</c> the second run differs, and the verdict is <c>Fail</c> with
    /// <c>ServerNotReproducible</c> naming the stream and the first step of the second run that differs.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void AStreamSteppedTwiceGivesIdenticalHashes(string fault, int hz)
    {
        var stream = $"flat-accel-{hz}hz";
        var label = $"{stream}, fault {fault}";
        var factory = Factory(fault);
        var bytes = StreamFor(stream, fault, factory);
        var decoded = RecordedStream.Decode(bytes);
        Assert.Equal(hz, decoded.StepHz);
        var substeps = CompiledVehicleConfig.Create(Assert.IsType<VehicleConfig>(decoded.VehicleConfig), decoded.StepHz).Substeps;

        // The scenario's Then, computed by the test: the stream run twice on one shared instance.
        var (first, second) = TwiceOnOneInstance(bytes, factory);
        Assert.True(first.Steps.Count == decoded.Steps.Count, $"{label}: the first run gave {first.Steps.Count} records for {decoded.Steps.Count} steps");
        Assert.True(second.Steps.Count == decoded.Steps.Count, $"{label}: the second run gave {second.Steps.Count} records for {decoded.Steps.Count} steps");
        var firstDiffering = FirstDifferingStep(first, second);

        var counting = new CountingFactory(factory);
        var result = RepeatRunCheck.Evaluate(stream, bytes, Worlds.Value, counting);

        Assert.Equal(Scenario, result.Scenario);
        var instance = Assert.Single(counting.Created);
        Assert.True(instance.Loads == 2, $"{label}: the check's one instance was loaded {instance.Loads} times, not twice (once per run)");
        Assert.True(instance.Disposes == 1, $"{label}: the check disposed its instance {instance.Disposes} times, not once");
        Assert.True(instance.CallAfterDispose is null, $"{label}: the check called {instance.CallAfterDispose} after disposing its instance");

        if (fault == NoFault)
        {
            Assert.True(firstDiffering is null, $"{label}: the second run on one instance first differs from the first at step {firstDiffering}");
            Assert.True(
                instance.Steps == 2 * decoded.Steps.Count * substeps,
                $"{label}: the check made {instance.Steps} engine step calls; two runs of {decoded.Steps.Count} steps at {substeps} substep(s) make {2 * decoded.Steps.Count * substeps}");
            Assert.True(result.Verdict == CheckVerdict.Pass, $"{label}: the verdict is {result.Verdict} ({result.Failure}), not Pass");
            Assert.Null(result.Failure);
            return;
        }

        Assert.True(firstDiffering is not null, $"{label}: the second run on one instance gave the first run's hashes, so the fault did not survive the reload");
        Assert.True(result.Verdict == CheckVerdict.Fail, $"{label}: the verdict is {result.Verdict}, not Fail");
        var failure = Assert.IsType<CheckFailure>(result.Failure);
        Assert.Equal(ServerNotReproducible, failure.Reason);
        Assert.Equal(stream, failure.Stream);
        Assert.Equal(firstDiffering, failure.Step);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>The fixture's factory with <paramref name="fault"/> (null, the pin file's <c>none</c>, for no fault).</summary>
    private static IVehicleEngineFactory Factory(string fault) =>
        EngineCatalog.Create(Engine, RepoPaths.Root, fault == NoFault ? null : fault);

    /// <summary>
    /// The committed stream, or, with a model fault, the committed stream with its <c>engineFingerprint</c> set to
    /// the faulted engine's (see the class remarks).
    /// </summary>
    private static byte[] StreamFor(string stream, string fault, IVehicleEngineFactory factory)
    {
        var committed = VehicleRuns.ReadCommittedStream(Engine, stream);
        if (fault == NoFault)
        {
            Assert.Equal(VehicleStreamBytes.EngineFingerprint(committed), factory.Identity.Fingerprint);
            return committed;
        }

        Assert.True(
            VehicleStreamBytes.EngineFingerprint(committed) != factory.Identity.Fingerprint,
            $"{stream}: the model fault {fault} should enter the fixture's identity (contracts/vehicles-cli.md, Faults)");
        return VehicleStreamBytes.WithEngineFingerprint(committed, factory.Identity.Fingerprint);
    }

    /// <summary>
    /// <paramref name="stream"/> run twice through <c>StreamRunner</c> on one instance of
    /// <paramref name="factory"/>, each run loading it from the stream's initial state; the instance is disposed
    /// once, after the second run.
    /// </summary>
    private static (VehicleRun First, VehicleRun Second) TwiceOnOneInstance(byte[] stream, IVehicleEngineFactory factory)
    {
        using var shared = new SharedInstanceFactory(factory);
        var first = VehicleRuns.Run(stream, WorldFile.Value, shared);
        var second = VehicleRuns.Run(stream, WorldFile.Value, shared);
        return (first, second);
    }

    /// <summary>The first step of <paramref name="second"/> whose full hash differs from <paramref name="first"/>'s at the same step, or null.</summary>
    private static uint? FirstDifferingStep(VehicleRun first, VehicleRun second)
    {
        for (var i = 0; i < first.Steps.Count; i++)
        {
            Assert.Equal(first.Steps[i].Step, second.Steps[i].Step);
            if (first.Steps[i].Hash != second.Steps[i].Hash)
            {
                return second.Steps[i].Step;
            }
        }

        return null;
    }

    /// <summary>
    /// A factory that wraps each instance of <c>inner</c> in a <see cref="CountingEngine"/> and keeps every one
    /// it created, in order.
    /// </summary>
    private sealed class CountingFactory : IVehicleEngineFactory
    {
        private readonly IVehicleEngineFactory _inner;
        private readonly List<CountingEngine> _created = [];

        public CountingFactory(IVehicleEngineFactory inner) => _inner = inner;

        public EngineIdentity Identity => _inner.Identity;

        public IReadOnlyList<CountingEngine> Created => _created;

        public IVehicleEngine Create()
        {
            var engine = new CountingEngine(_inner.Create());
            _created.Add(engine);
            return engine;
        }
    }

    /// <summary>
    /// An engine that forwards every call to its instance and counts <c>Load</c>, <c>Step</c> and <c>Dispose</c>;
    /// it disposes its instance on the first <c>Dispose</c> only, and records the first call made after it.
    /// </summary>
    private sealed class CountingEngine : IVehicleEngine
    {
        private readonly IVehicleEngine _inner;

        public CountingEngine(IVehicleEngine inner) => _inner = inner;

        public EngineIdentity Identity => _inner.Identity;

        public int Loads { get; private set; }

        public int Steps { get; private set; }

        public int Disposes { get; private set; }

        public string? CallAfterDispose { get; private set; }

        public EngineResult Load(ReadOnlySpan<StaticTriangle> triangles, CompiledVehicleConfig config)
        {
            Note(nameof(Load));
            Loads++;
            return _inner.Load(triangles, config);
        }

        public EngineResult Begin(ReadOnlySpan<uint> vehicleIds)
        {
            Note(nameof(Begin));
            return _inner.Begin(vehicleIds);
        }

        public EngineResult Step(ReadOnlySpan<VehicleBody> bodiesIn, Span<VehicleBody> bodiesOut, float substepLength)
        {
            Note(nameof(Step));
            Steps++;
            return _inner.Step(bodiesIn, bodiesOut, substepLength);
        }

        public void Dispose()
        {
            Disposes++;
            if (Disposes == 1)
            {
                _inner.Dispose();
            }
        }

        private void Note(string member)
        {
            if (Disposes > 0)
            {
                CallAfterDispose ??= member;
            }
        }
    }

    /// <summary>
    /// A factory whose every <c>Create</c> hands out the same instance of <c>inner</c>, behind a wrapper that ignores
    /// <c>Dispose</c>, so <c>StreamRunner</c> can run two streams on one instance; disposing the factory
    /// disposes the instance, once.
    /// </summary>
    private sealed class SharedInstanceFactory : IVehicleEngineFactory, IDisposable
    {
        private readonly IVehicleEngine _instance;
        private readonly Retained _retained;
        private bool _disposed;

        public SharedInstanceFactory(IVehicleEngineFactory inner)
        {
            Identity = inner.Identity;
            _instance = inner.Create();
            _retained = new Retained(_instance);
        }

        public EngineIdentity Identity { get; }

        public IVehicleEngine Create() => _retained;

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                _instance.Dispose();
            }
        }

        /// <summary>The shared instance, every call but <c>Dispose</c> forwarded.</summary>
        private sealed class Retained : IVehicleEngine
        {
            private readonly IVehicleEngine _inner;

            public Retained(IVehicleEngine inner) => _inner = inner;

            public EngineIdentity Identity => _inner.Identity;

            public EngineResult Load(ReadOnlySpan<StaticTriangle> triangles, CompiledVehicleConfig config) => _inner.Load(triangles, config);

            public EngineResult Begin(ReadOnlySpan<uint> vehicleIds) => _inner.Begin(vehicleIds);

            public EngineResult Step(ReadOnlySpan<VehicleBody> bodiesIn, Span<VehicleBody> bodiesOut, float substepLength) =>
                _inner.Step(bodiesIn, bodiesOut, substepLength);

            public void Dispose()
            {
                // The shared instance outlives each run; SharedInstanceFactory.Dispose disposes it once.
            }
        }
    }
}
