using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Vehicles.Selection.Config;

namespace MmoEngine.SimCore.Vehicles.Server.Checks;

/// <summary>
/// US1 scenario 10's check, server-build reset equivalence (FR-013; specs/016-vehicle-physics-selection/spec.md;
/// research R23): "Given a world stepped on a candidate's server build from a stream's initial state to its last step,
/// When a second world on the same build is loaded with the first world's committed state at step j and stepped on with
/// the same commands, for every j that starts a divergence window (FR-022), Then the check passes only if the second
/// world's per-step hashes from step j + 1 onward equal the first world's."
/// </summary>
/// <remarks>
/// It steps the first world through <see cref="StreamRunner.Run(ReadOnlySpan{byte}, IReadOnlyList{CollisionWorld}, IVehicleEngineFactory?, int)"/>
/// from the initial state at S₀ to the last step S₀ + n; then for every window start j = S₀, S₀ + W, … below S₀ + n,
/// W = ⌈<c>divergence.windowSeconds</c> × rate⌉, a second world through <see cref="StreamRunner.RunWindow(ReadOnlySpan{byte}, IReadOnlyList{CollisionWorld}, IVehicleEngineFactory?, ReadOnlySpan{byte}, uint, int, int)"/>,
/// loaded with the first world's committed state at j (its events cleared by <see cref="StateSerializer.ClearEvents"/>;
/// the initial state itself at S₀) and stepped on to S₀ + n. Each world runs on its own fresh engine instance, which
/// the runner disposes once. The window starts are taken in ascending order and the check stops at the first whose
/// world differs: <c>differingSteps</c>, that world's steps whose hash differs from the first world's, is at most
/// <c>maxDifferingSteps</c>, 0, and a failure is <c>ResetNotEquivalent</c> <c>{stream, restartStep,
/// firstDifferingStep}</c>. A step fault in any world is <c>StepFaulted</c>.
/// </remarks>
public static class ServerResetCheck
{
    /// <summary>The scenario.</summary>
    public const string Scenario = "US1.10";

    /// <summary>A loaded or committed state's version: canonical state version 2.</summary>
    private const int StateVersion = 2;

    /// <summary>The check's bound: no step differs.</summary>
    internal static CheckValues Bounds => CheckValues.Of(("maxDifferingSteps", 0.0));

    /// <summary>Runs the reset equivalence of <paramref name="streamBytes"/>, the stream <paramref name="stream"/>.</summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="CoreFormatException">The stream is refused.</exception>
    /// <exception cref="Config.ConfigValidationException">The stream's configuration is invalid.</exception>
    /// <exception cref="InvalidOperationException">The engine refused <c>Load</c> or <c>Begin</c>.</exception>
    public static CheckResult Evaluate(string stream, ReadOnlySpan<byte> streamBytes, IReadOnlyList<CollisionWorld> worlds, IVehicleEngineFactory engines, SelectionConfig selection)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(worlds);
        ArgumentNullException.ThrowIfNull(engines);
        ArgumentNullException.ThrowIfNull(selection);
        var decoded = RecordedStream.Decode(streamBytes);
        var window = CheckGeometry.Steps(selection.Divergence.WindowSeconds, decoded.StepHz);
        IReadOnlyList<RunRecord> first;
        try
        {
            first = CheckStates.ReadRecords(StreamRunner.Run(streamBytes, worlds, engines));
        }
        catch (StepFaultException ex)
        {
            return CheckResults.StepFaulted(Scenario, stream, ex, Bounds);
        }

        var s0 = CheckStates.Decode(decoded.InitialState.Span).Step;
        var last = s0 + (uint)first.Count;
        for (var j = s0; j < last; j += (uint)window)
        {
            var offset = (int)(j - s0);
            var start = j == s0 ? decoded.InitialState.ToArray() : StateSerializer.ClearEvents(first[offset - 1].State, StateVersion);
            var count = (int)(last - j);
            IReadOnlyList<RunRecord> second;
            try
            {
                second = CheckStates.ReadRecords(StreamRunner.RunWindow(streamBytes, worlds, engines, start, j, count));
            }
            catch (StepFaultException ex)
            {
                return CheckResults.StepFaulted(Scenario, stream, ex, Bounds);
            }

            var differing = 0;
            uint? firstDiffering = null;
            for (var k = 0; k < count; k++)
            {
                if (second[k].Hash != first[offset + k].Hash)
                {
                    differing++;
                    firstDiffering ??= second[k].Step;
                }
            }

            if (firstDiffering is not null)
            {
                return CheckResults.Of(
                    Scenario,
                    CheckValues.Of(("differingSteps", differing)),
                    Bounds,
                    new CheckFailure
                    {
                        Reason = CheckReasons.ResetNotEquivalent,
                        Stream = stream,
                        RestartStep = j,
                        Step = firstDiffering,
                        Measured = differing,
                        Bound = 0.0,
                    },
                    stream);
            }
        }

        return CheckResults.Of(Scenario, CheckValues.Of(("differingSteps", 0.0)), Bounds, null, stream);
    }
}
