using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Config;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Server.Checks;
using MmoEngine.SimCore.Vehicles.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Checks;

/// <summary>
/// US1 scenario 10's check, server-build reset equivalence (FR-013; specs/016-vehicle-physics-selection/spec.md;
/// research R23; tasks.md T058, T072): "Given a world stepped on a candidate's server build from a stream's
/// initial state to its last step, When a second world on the same build is loaded with the first world's
/// committed state at step j and stepped on with the same commands, for every j that starts a divergence window
/// (FR-022), Then the check passes only if the second world's per-step hashes from step j + 1 onward equal the
/// first world's." Its denial is the fault table's <c>hidden-accumulator</c> (data-model.md, Fixture engine and
/// fault table): state kept outside the canonical state, so a world reloaded from a committed state steps on
/// differently and the check fails with <c>ResetNotEquivalent</c>, naming the stream, the restart step and the
/// first differing step.
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contracts, settled here (tasks.md T058, T072), in
/// <c>MmoEngine.SimCore.Vehicles.Server.Checks</c>:
/// <c>ServerResetCheck.Evaluate(string stream, ReadOnlySpan&lt;byte&gt; streamBytes, IReadOnlyList&lt;CollisionWorld&gt; worlds, IVehicleEngineFactory engines, SelectionConfig selection)</c>,
/// the shape of <c>RepeatRunCheck.Evaluate</c> (see <see cref="RepeatRunCheckTests"/>) with the selection
/// configuration, whose <c>divergence.windowSeconds</c> gives the window W = ⌈<c>windowSeconds</c> × rate⌉ steps
/// (FR-022: 10, 15 and 30 steps at 20, 30 and 60 Hz with the committed 0.5 s). It steps the first world from the
/// stream's initial state at S₀ to its last step S₀ + n; then, for every window start j = S₀, S₀ + W, S₀ + 2W, …
/// below S₀ + n, a second world loaded with the first world's committed state at j (its events cleared by
/// <c>StateSerializer.ClearEvents</c>; the initial state itself at S₀, research R23) steps on with the stream's
/// commands from j + 1 to S₀ + n, and its per-step full state hashes are compared with the first world's. Every
/// engine instance it creates is disposed exactly once, after its last call (contracts/engine-adapter.md#interface,
/// Ownership). It returns a <c>CheckResult</c> with <c>Scenario</c> <c>"US1.10"</c>; on a failure, a
/// <c>CheckFailure</c> whose <c>Reason</c> is <c>"ResetNotEquivalent"</c> (FR-037) and which carries that reason's
/// details (contracts/selection-report.md, <c>{stream, restartStep, firstDifferingStep}</c>): <c>Stream</c>, the
/// stream's name; <c>RestartStep</c>, the first window start, in ascending order, whose second world differs (an
/// addition to the sibling tests' <c>CheckFailure</c>); and <c>Step</c>, the first step after it at which that
/// world's hash differs from the first world's.
/// </para>
/// <para>
/// The streams are the fixture's committed streams (tasks.md T074), opened read-only through
/// <see cref="VehicleRuns"/>, over the committed vehicle world: <c>flat-accel-20hz</c>, <c>-30hz</c> and
/// <c>-60hz</c> (the three rates and window lengths), <c>pile-up</c> (four vehicles whose committed states carry
/// vehicle contact events, cleared on load and derived again from the loaded poses), <c>rejected-commands</c>
/// (rejection events and <c>lastSequence</c> carried across a reload) and <c>characters-and-vehicles</c> (the
/// version 1 part's characters beside the vehicles). The fault row runs <c>flat-accel-&lt;hz&gt;hz</c> with its
/// header's <c>engineFingerprint</c> set to the faulted engine's, as <see cref="RepeatRunCheckTests"/> explains:
/// those streams' commands do not depend on the engine, and this check reads only a stream's commands and initial
/// state, never its expected hashes.
/// </para>
/// <para>
/// The test computes the scenario itself through <c>StreamRunner</c> (<see cref="VehicleRuns.Run(byte[], byte[], IVehicleEngineFactory?, int)"/>
/// for the first world, <see cref="VehicleRuns.RunWindow(byte[], byte[], IVehicleEngineFactory?, byte[], uint, int, int)"/>
/// from each window start to the end, a fresh instance each), so the restart and step the check must name are the
/// first ones the test's own reloads find. With no fault, a counting wrapper around the factory holds the check to
/// exactly the steps the scenario implies: the first world's n steps and S₀ + n − j steps from each window start
/// j, at one engine call per substep (K = <c>vehicles.substeps</c>, data-model.md, World step order).
/// </para>
/// </remarks>
public sealed class ServerResetCheckTests
{
    private const string Engine = "fixture";
    private const string Scenario = "US1.10";
    private const string ResetNotEquivalent = "ResetNotEquivalent";
    private const string NoFault = "none";
    private const string HiddenAccumulator = "hidden-accumulator";

    /// <summary>A loaded or committed state's version: canonical state version 2.</summary>
    private const int StateVersion = 2;

    /// <summary>The committed vehicle world's bytes, read once.</summary>
    private static readonly Lazy<byte[]> WorldFile = new(VehicleRuns.ReadVehicleWorld);

    /// <summary>The committed vehicle world, decoded once: the collision worlds the check is given.</summary>
    private static readonly Lazy<IReadOnlyList<CollisionWorld>> Worlds = new(() => [CollisionFile.Decode(WorldFile.Value)]);

    /// <summary>The committed <c>simcore/vehicles/selection.json</c>, checked.</summary>
    private static readonly Lazy<SelectionConfig> Thresholds = new(LoadSelection);

    /// <summary>
    /// Rows <c>(stream, fault)</c>: with no fault, <c>flat-accel-&lt;hz&gt;hz</c> at 20, 30 and 60 Hz, then
    /// <c>pile-up</c>, <c>rejected-commands</c> and <c>characters-and-vehicles</c>; then <c>hidden-accumulator</c> on
    /// <c>flat-accel-&lt;hz&gt;hz</c> at 20, 30 and 60 Hz.
    /// </summary>
    public static TheoryData<string, string> Cases
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var hz in TestRates.Hz)
            {
                data.Add(FlatAccel(hz), NoFault);
            }

            data.Add("pile-up", NoFault);
            data.Add("rejected-commands", NoFault);
            data.Add("characters-and-vehicles", NoFault);
            foreach (var hz in TestRates.Hz)
            {
                data.Add(FlatAccel(hz), HiddenAccumulator);
            }

            return data;
        }
    }

    /// <summary>
    /// US1 scenario 10 on the fixture, and its <c>hidden-accumulator</c> denial: Given the row's committed stream
    /// and the fixture engine with the row's fault, a first world stepped from the initial state to the last step,
    /// When a second world is loaded with the first world's committed state at every window start j (S₀, S₀ + W,
    /// …, W = ⌈0.5 s × rate⌉, events cleared) and stepped on with the same commands, Then with no fault every
    /// second world's hashes from step j + 1 to the stream's end equal the first world's and the verdict is
    /// <c>Pass</c>; with <c>hidden-accumulator</c> a second world differs, and the verdict is <c>Fail</c> with
    /// <c>ResetNotEquivalent</c> naming the stream, the first restart step whose world differs and the first step
    /// at which it differs.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void AWorldReloadedAtEveryWindowStartStepsOnIdentically(string stream, string fault)
    {
        var label = $"{stream}, fault {fault}";
        var factory = Factory(fault);
        var bytes = StreamFor(stream, fault, factory);
        var decoded = RecordedStream.Decode(bytes);
        var window = WindowSteps(Thresholds.Value, decoded.StepHz);
        var substeps = CompiledVehicleConfig.Create(Assert.IsType<VehicleConfig>(decoded.VehicleConfig), decoded.StepHz).Substeps;

        // The first world, from the initial state at S₀ to the last step.
        var first = VehicleRuns.Run(bytes, WorldFile.Value, factory);
        Assert.True(first.Steps.Count == decoded.Steps.Count, $"{label}: the first world gave {first.Steps.Count} records for {decoded.Steps.Count} steps");
        var s0 = first.Initial.Step;
        var last = first.Last.Step;
        Assert.True(last == s0 + (uint)first.Steps.Count, $"{label}: the steps run from {s0} to {last}, not S₀ + 1 to S₀ + {first.Steps.Count}");
        var starts = WindowStarts(s0, last, window);
        Assert.True(
            starts.Count == (first.Steps.Count + window - 1) / window,
            $"{label}: {starts.Count} window starts of {window} steps over {first.Steps.Count} steps");

        // A second world at every window start, stepped to the end; the first restart that differs, and its step.
        (uint Restart, uint Step)? difference = null;
        foreach (var j in starts)
        {
            var offset = (int)(j - s0);
            var startState = j == s0
                ? decoded.InitialState.ToArray()
                : StateSerializer.ClearEvents(first.Steps[offset - 1].State, StateVersion);
            var count = (int)(last - j);
            var second = VehicleRuns.RunWindow(bytes, WorldFile.Value, factory, startState, j, count);
            Assert.True(second.Steps.Count == count, $"{label}: the world reloaded at step {j} gave {second.Steps.Count} records for {count} steps");
            for (var k = 0; k < count; k++)
            {
                Assert.Equal(first.Steps[offset + k].Step, second.Steps[k].Step);
                if (second.Steps[k].Hash != first.Steps[offset + k].Hash)
                {
                    difference = (j, second.Steps[k].Step);
                    break;
                }
            }

            if (difference is not null)
            {
                break;
            }
        }

        var counting = new CountingFactory(factory);
        var result = ServerResetCheck.Evaluate(stream, bytes, Worlds.Value, counting, Thresholds.Value);

        Assert.Equal(Scenario, result.Scenario);
        Assert.NotEmpty(counting.Created);
        for (var i = 0; i < counting.Created.Count; i++)
        {
            var instance = counting.Created[i];
            Assert.True(instance.Disposes == 1, $"{label}: the check disposed its engine instance {i} {instance.Disposes} times, not once");
            Assert.True(instance.CallAfterDispose is null, $"{label}: the check called {instance.CallAfterDispose} on engine instance {i} after disposing it");
        }

        if (fault == NoFault)
        {
            Assert.True(
                difference is null,
                $"{label}: the world reloaded at step {difference?.Restart} first differs from the first world at step {difference?.Step}");
            var restartSteps = starts.Sum(j => (int)(last - j));
            var expectedCalls = substeps * (first.Steps.Count + restartSteps);
            var calls = counting.Created.Sum(e => e.Steps);
            Assert.True(
                calls == expectedCalls,
                $"{label}: the check made {calls} engine step calls; the first world's {first.Steps.Count} steps and {restartSteps} steps from the {starts.Count} window starts, at {substeps} substep(s), make {expectedCalls}");
            Assert.True(result.Verdict == CheckVerdict.Pass, $"{label}: the verdict is {result.Verdict} ({result.Failure}), not Pass");
            Assert.Null(result.Failure);
            return;
        }

        Assert.True(difference is not null, $"{label}: every world reloaded at a window start stepped on like the first world, so the fault kept nothing outside the canonical state");
        var (restart, differing) = difference.GetValueOrDefault();
        Assert.True(result.Verdict == CheckVerdict.Fail, $"{label}: the verdict is {result.Verdict}, not Fail");
        var failure = Assert.IsType<CheckFailure>(result.Failure);
        Assert.Equal(ResetNotEquivalent, failure.Reason);
        Assert.Equal(stream, failure.Stream);
        Assert.Equal(restart, failure.RestartStep);
        Assert.Equal(differing, failure.Step);
    }

    // ---------------------------------------------------------------- helpers

    private static string FlatAccel(int hz) => $"flat-accel-{hz}hz";

    /// <summary>W = ⌈<c>divergence.windowSeconds</c> × rate⌉ steps, in decimal (FR-022).</summary>
    private static int WindowSteps(SelectionConfig selection, int hz) =>
        (int)decimal.Ceiling(selection.Divergence.WindowSeconds * hz);

    /// <summary>The window starts S₀, S₀ + W, … below the last step <paramref name="last"/>, in ascending order.</summary>
    private static IReadOnlyList<uint> WindowStarts(uint s0, uint last, int window)
    {
        var starts = new List<uint>();
        for (var j = s0; j < last; j += (uint)window)
        {
            starts.Add(j);
        }

        return starts;
    }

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

    /// <summary>The committed <c>simcore/vehicles/selection.json</c>, checked.</summary>
    private static SelectionConfig LoadSelection()
    {
        var load = SelectionConfigValidator.Check(RepoPaths.ReadAllText("simcore", "vehicles", "selection.json"));
        Assert.Empty(load.Errors);
        return Assert.IsType<SelectionConfig>(load.Config);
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
    /// An engine that forwards every call to its instance and counts <c>Step</c> and <c>Dispose</c>; it disposes
    /// its instance on the first <c>Dispose</c> only, and records the first call made after it.
    /// </summary>
    private sealed class CountingEngine : IVehicleEngine
    {
        private readonly IVehicleEngine _inner;

        public CountingEngine(IVehicleEngine inner) => _inner = inner;

        public EngineIdentity Identity => _inner.Identity;

        public int Steps { get; private set; }

        public int Disposes { get; private set; }

        public string? CallAfterDispose { get; private set; }

        public EngineResult Load(ReadOnlySpan<StaticTriangle> triangles, CompiledVehicleConfig config)
        {
            Note(nameof(Load));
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
}
