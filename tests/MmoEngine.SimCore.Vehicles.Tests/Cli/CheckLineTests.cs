using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Cli.Commands;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Vehicles.Server.Checks;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Vehicles.Tests.Cli;

/// <summary>
/// The check line of <c>vehicles checks</c> (specs/016-vehicle-physics-selection/contracts/vehicles-cli.md, the
/// <c>vehicles checks</c> row; tasks.md T068, T072): <c>&lt;scenario&gt; &lt;stream&gt;: pass|fail &lt;measured&gt;
/// (bound &lt;bound&gt;)</c>, the measured part the check's values as <c>&lt;name&gt;=&lt;value&gt;</c> pairs, then
/// <c>step=&lt;n&gt;</c> when the failure names a step. A check that measured nothing, because a step it ran faulted
/// (<c>StepFaulted</c>) or its stream is not comparable (<c>StreamNotComparable</c>), prints its reason code in place
/// of the values, before any <c>step=&lt;n&gt;</c>, so a step fault is never read as a value outside the bound.
/// </summary>
/// <remarks>
/// The results are built the way the checks build them (<c>CheckResults.StepFaulted</c>, <c>NotComparable</c>,
/// <c>Behavior</c>), and <c>VehiclesCommand.CheckLine</c> is the code <c>vehicles checks</c> prints each result with.
/// The end-to-end lines through real processes are <see cref="VehiclesChecksCommandTests"/>'.
/// </remarks>
public sealed class CheckLineTests
{
    private const string Repeat = "US1.9";
    private const string Reproducible = "US1.8";
    private const string Acceleration = "US1.1";
    private const string Stream20 = "flat-accel-20hz";
    private const string Stream30 = "flat-accel-30hz";
    private const string FaultPath = "vehicles[0].linearVelocity.y";

    /// <summary>The bound of US1.8 to US1.11.</summary>
    private static readonly CheckValues DifferingBound = CheckValues.Of(("maxDifferingSteps", 0.0));

    /// <summary>Two bounds of US1.1, in the check's order.</summary>
    private static readonly CheckValues AccelerationBounds = CheckValues.Of(("minFractionOfTopSpeed", 0.95), ("maxOvershootFraction", 0.02));

    /// <summary>The rows, by name: each result and the line it prints.</summary>
    private static readonly Dictionary<string, (Func<CheckResult> Result, string Line)> Rows = new(StringComparer.Ordinal)
    {
        ["a repeat run whose step 7 faulted"] = (
            () => CheckResults.StepFaulted(Repeat, Stream20, Fault(7), DifferingBound),
            "US1.9 flat-accel-20hz: fail StepFaulted, step=7 (bound maxDifferingSteps=0)"),
        ["an acceleration run whose step 12 faulted"] = (
            () => CheckResults.StepFaulted(Acceleration, Stream30, Fault(12), AccelerationBounds),
            "US1.1 flat-accel-30hz: fail StepFaulted, step=12 (bound minFractionOfTopSpeed=0.95, maxOvershootFraction=0.02)"),
        ["a stream that is not comparable"] = (
            () => CheckResults.NotComparable(Reproducible, Stream30, NotComparableError(), DifferingBound),
            "US1.8 flat-accel-30hz: fail StreamNotComparable (bound maxDifferingSteps=0)"),
        ["a repeat run that differs from step 7"] = (
            () => CheckResults.Of(
                Repeat,
                CheckValues.Of(("differingSteps", 1.0)),
                DifferingBound,
                new CheckFailure { Reason = CheckReasons.ServerNotReproducible, Stream = Stream20, Step = 7 },
                Stream20),
            "US1.9 flat-accel-20hz: fail differingSteps=1, step=7 (bound maxDifferingSteps=0)"),
        ["an acceleration run that overshoots from step 40"] = (
            () => CheckResults.Of(
                Acceleration,
                CheckValues.Of(("fractionOfTopSpeed", 1.03), ("overshootFraction", 0.03)),
                AccelerationBounds,
                CheckResults.Behavior("overshoot above the bound", 0.03, 0.02, 40),
                Stream30),
            "US1.1 flat-accel-30hz: fail fractionOfTopSpeed=1.03, overshootFraction=0.03, step=40 (bound minFractionOfTopSpeed=0.95, maxOvershootFraction=0.02)"),
        ["a passing acceleration run"] = (
            () => CheckResults.Of(
                Acceleration,
                CheckValues.Of(("fractionOfTopSpeed", 0.99), ("overshootFraction", 0.0)),
                AccelerationBounds,
                null,
                Stream30),
            "US1.1 flat-accel-30hz: pass fractionOfTopSpeed=0.99, overshootFraction=0 (bound minFractionOfTopSpeed=0.95, maxOvershootFraction=0.02)"),
    };

    /// <summary>The row names.</summary>
    public static TheoryData<string> Cases => [.. Rows.Keys];

    /// <summary>
    /// Given a check result of the row's kind, When <c>VehiclesCommand.CheckLine</c> prints it, Then the line is
    /// exactly the row's: a step fault reads <c>fail StepFaulted, step=&lt;n&gt;</c>, a stream that is not comparable
    /// <c>fail StreamNotComparable</c> with no step, and a check that measured values prints them, then the failure's
    /// <c>step=&lt;n&gt;</c> when it fails.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void ACheckThatMeasuredNothingPrintsItsReasonCodeBeforeItsStep(string row)
    {
        var (result, line) = Rows[row];

        Assert.Equal(line, VehiclesCommand.CheckLine(result()));
    }

    /// <summary>A step fault at <paramref name="step"/>: <c>NonFinite</c> at <see cref="FaultPath"/>.</summary>
    private static StepFaultException Fault(uint step)
    {
        Assert.True(StateSerializer.TryFindField(FaultPath, out var ordinal, out var index), $"StateSerializer.TryFindField does not know {FaultPath}");
        return new StepFaultException(step, new StepFault(StepFaultCode.NonFinite, ordinal, index));
    }

    /// <summary>A refusal of a stream recorded at another engine identity.</summary>
    private static FormatError NotComparableError() =>
        new("stream", FormatErrorCode.EngineIdentityMismatch, 0, "engineFingerprint", "the stream's engine identity is 0000000000000000, the build's is eb60ee52c10d1405");
}
