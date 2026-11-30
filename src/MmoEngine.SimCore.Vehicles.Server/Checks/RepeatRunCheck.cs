using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Collision;

namespace MmoEngine.SimCore.Vehicles.Server.Checks;

/// <summary>
/// US1 scenario 9's check (specs/016-vehicle-physics-selection/spec.md): "Given a vehicle stream made for 20, 30 or
/// 60 Hz, When it is stepped twice on one engine instance, reloaded from the initial state between the runs, Then the
/// check passes only if both runs give identical per-step hashes." It is the one check of US1 that reuses an engine
/// instance: state an engine keeps across <c>Load</c> (the fault table's <c>state-survives-reload</c>) changes the
/// second run, which a fresh instance per run could not show.
/// </summary>
/// <remarks>
/// It creates exactly one instance with <c>engines.Create()</c> and runs the stream from its initial state to its last
/// step twice through <see cref="StreamRunner.Run(ReadOnlySpan{byte}, IReadOnlyList{CollisionWorld}, IVehicleEngineFactory?, int)"/>,
/// each run in its own world, so the instance is loaded once per run, behind a factory whose instance ignores the
/// runner's <c>Dispose</c>; it disposes the instance exactly once, after its last call
/// (contracts/engine-adapter.md#interface, Ownership). It compares the two runs' full state hashes step by step:
/// <c>differingSteps</c>, the steps whose hashes differ, is at most <c>maxDifferingSteps</c>, 0, and a failure is
/// <c>ServerNotReproducible</c> <c>{stream, step}</c>, the first step of the second run that differs. A step fault in
/// either run is <c>StepFaulted</c>.
/// </remarks>
public static class RepeatRunCheck
{
    /// <summary>The scenario.</summary>
    public const string Scenario = "US1.9";

    /// <summary>The check's bound: no step differs.</summary>
    internal static CheckValues Bounds => CheckValues.Of(("maxDifferingSteps", 0.0));

    /// <summary>Steps <paramref name="streamBytes"/>, the stream <paramref name="stream"/>, twice on one instance of <paramref name="engines"/>.</summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="Formats.CoreFormatException">The stream is refused.</exception>
    /// <exception cref="Config.ConfigValidationException">The stream's configuration is invalid.</exception>
    /// <exception cref="InvalidOperationException">The engine refused <c>Load</c> or <c>Begin</c>.</exception>
    public static CheckResult Evaluate(string stream, ReadOnlySpan<byte> streamBytes, IReadOnlyList<CollisionWorld> worlds, IVehicleEngineFactory engines)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(worlds);
        ArgumentNullException.ThrowIfNull(engines);
        var instance = engines.Create();
        try
        {
            var retained = new RetainedFactory(engines.Identity, instance);
            byte[] first;
            byte[] second;
            try
            {
                first = StreamRunner.Run(streamBytes, worlds, retained);
                second = StreamRunner.Run(streamBytes, worlds, retained);
            }
            catch (StepFaultException ex)
            {
                return CheckResults.StepFaulted(Scenario, stream, ex, Bounds);
            }

            return Compare(Scenario, stream, CheckStates.ReadRecords(first), CheckStates.ReadRecords(second));
        }
        finally
        {
            instance.Dispose();
        }
    }

    /// <summary>The two runs' hashes compared step by step: <c>ServerNotReproducible</c> at the first step that differs.</summary>
    private static CheckResult Compare(string scenario, string stream, IReadOnlyList<RunRecord> first, IReadOnlyList<RunRecord> second)
    {
        if (first.Count != second.Count)
        {
            throw new InvalidOperationException($"The two runs of {stream} gave {first.Count} and {second.Count} records.");
        }

        var differing = 0;
        uint? firstDiffering = null;
        for (var i = 0; i < first.Count; i++)
        {
            if (first[i].Hash != second[i].Hash)
            {
                differing++;
                firstDiffering ??= second[i].Step;
            }
        }

        var failure = firstDiffering is null
            ? null
            : new CheckFailure { Reason = CheckReasons.ServerNotReproducible, Stream = stream, Step = firstDiffering, Measured = differing, Bound = 0.0 };
        return CheckResults.Of(scenario, CheckValues.Of(("differingSteps", differing)), Bounds, failure, stream);
    }

    /// <summary>A factory whose every <c>Create</c> hands out the same instance, behind a wrapper that ignores <c>Dispose</c>.</summary>
    private sealed class RetainedFactory(EngineIdentity identity, IVehicleEngine instance) : IVehicleEngineFactory
    {
        private readonly Retained _retained = new(instance);

        public EngineIdentity Identity { get; } = identity;

        public IVehicleEngine Create() => _retained;

        /// <summary>The shared instance, every call but <c>Dispose</c> forwarded; the check disposes the instance once.</summary>
        private sealed class Retained(IVehicleEngine inner) : IVehicleEngine
        {
            public EngineIdentity Identity => inner.Identity;

            public EngineResult Load(ReadOnlySpan<StaticTriangle> triangles, CompiledVehicleConfig config) => inner.Load(triangles, config);

            public EngineResult Begin(ReadOnlySpan<uint> vehicleIds) => inner.Begin(vehicleIds);

            public EngineResult Step(ReadOnlySpan<VehicleBody> bodiesIn, Span<VehicleBody> bodiesOut, float substepLength) =>
                inner.Step(bodiesIn, bodiesOut, substepLength);

            public void Dispose()
            {
                // The runner disposes each run's instance; this one outlives the first run and RepeatRunCheck disposes it once.
            }
        }
    }
}
