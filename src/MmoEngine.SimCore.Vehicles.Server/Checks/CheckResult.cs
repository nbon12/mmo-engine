using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Formats;

namespace MmoEngine.SimCore.Vehicles.Server.Checks;

/// <summary>A check's verdict (contracts/selection-report.md, <c>checks[]</c>).</summary>
public enum CheckVerdict
{
    /// <summary>Every clause of the scenario holds.</summary>
    Pass,

    /// <summary>A clause failed, or a step the check ran faulted; <see cref="CheckResult.Failure"/> says which.</summary>
    Fail,

    /// <summary>The check did not run, for example for a candidate that was not built; the selection report gives the reason.</summary>
    NotRun,
}

/// <summary>
/// One check's outcome (specs/016-vehicle-physics-selection/contracts/selection-report.md, <c>checks[]</c> and
/// Check values; research R20): its scenario (<c>US1.1</c> to <c>US1.11</c>, or <c>coverage</c> for the generated
/// streams' coverage check), the stream its measured values come from, its verdict, its measured values and bounds by
/// the report's names, for a <see cref="CheckVerdict.Fail"/> the failing clause, and the coverage check's misses.
/// </summary>
public sealed record CheckResult
{
    /// <summary>The scenario, <c>US1.&lt;n&gt;</c>.</summary>
    public required string Scenario { get; init; }

    /// <summary>The stream the check's measured values come from (the report's <c>stream</c>).</summary>
    public string? Stream { get; init; }

    /// <summary>The verdict.</summary>
    public required CheckVerdict Verdict { get; init; }

    /// <summary>The measured values, by the report's names, in the order the check adds them.</summary>
    public IReadOnlyDictionary<string, double> Measured { get; init; } = CheckValues.Empty;

    /// <summary>The bounds, by the report's names, each its configured value, in the order the check adds them.</summary>
    public IReadOnlyDictionary<string, double> Bounds { get; init; } = CheckValues.Empty;

    /// <summary>The failing clause: null exactly when <see cref="Verdict"/> is not <see cref="CheckVerdict.Fail"/>.</summary>
    public CheckFailure? Failure { get; init; }

    /// <summary>
    /// Why the check did not run (the report's <c>reason</c> of a <c>NotRun</c> check): set exactly when
    /// <see cref="Verdict"/> is <see cref="CheckVerdict.NotRun"/>.
    /// </summary>
    public string? NotRunReason { get; init; }

    /// <summary>
    /// The coverage check's misses (the selection report's <c>coverage.misses[]</c>), in <see cref="CoverageCheck"/>'s
    /// order; empty for every other check, and for a coverage check that passed or whose step faulted.
    /// </summary>
    public IReadOnlyList<CoverageMiss> Misses { get; init; } = [];
}

/// <summary>
/// The failing clause of a check, carrying its FR-037 reason code and that code's details
/// (contracts/selection-report.md, reason details): <c>BehaviorCheckFailed</c> <c>{scenario, measured, bound}</c>
/// through <see cref="Measured"/> and <see cref="Bound"/>; <c>ServerNotReproducible</c> and <c>RejectionNotNeutral</c>
/// <c>{stream, step}</c>; <c>ResetNotEquivalent</c> <c>{stream, restartStep, firstDifferingStep}</c> through
/// <see cref="Stream"/>, <see cref="RestartStep"/> and <see cref="Step"/>; <c>StepFaulted</c>
/// <c>{stream, step, fault}</c>; <c>StreamNotComparable</c> with the refusal's detail as <see cref="Condition"/>;
/// <c>CoverageNotMet</c> <c>{seed, condition}</c>; and US1 scenario 12's <c>TakesLock</c> <c>{function}</c> through
/// <see cref="Function"/>.
/// </summary>
public sealed record CheckFailure
{
    /// <summary>The FR-037 reason code, such as <c>BehaviorCheckFailed</c>.</summary>
    public required string Reason { get; init; }

    /// <summary>The failing clause's measured value.</summary>
    public double Measured { get; init; }

    /// <summary>The failing clause's bound.</summary>
    public double Bound { get; init; }

    /// <summary>The step the clause failed at, where it names one.</summary>
    public uint? Step { get; init; }

    /// <summary>The stream the failure is about, where the reason names one.</summary>
    public string? Stream { get; init; }

    /// <summary><c>ResetNotEquivalent</c>'s restart step.</summary>
    public uint? RestartStep { get; init; }

    /// <summary>Which clause failed, in words (for example <c>penetration above the tolerance</c>).</summary>
    public string? Condition { get; init; }

    /// <summary><c>StepFaulted</c>'s fault, <c>&lt;code&gt; at &lt;path&gt;</c>, as 015's step fault describes it.</summary>
    public string? Fault { get; init; }

    /// <summary><c>CoverageNotMet</c>'s seed.</summary>
    public int? Seed { get; init; }

    /// <summary><c>TakesLock</c>'s function: the first counted site, <c>&lt;member&gt; in &lt;method&gt;</c>, or a native function's name.</summary>
    public string? Function { get; init; }
}

/// <summary>
/// The FR-037 reason codes a check's failure carries (data-model.md, Reason and outcome codes), as text.
/// </summary>
public static class CheckReasons
{
    /// <summary>A behavior check of US1 scenarios 1 to 7 failed: <c>{scenario, measured, bound}</c>.</summary>
    public const string BehaviorCheckFailed = "BehaviorCheckFailed";

    /// <summary>US1 scenario 8 or 9: a stream's hashes were not reproduced: <c>{stream, step}</c>.</summary>
    public const string ServerNotReproducible = "ServerNotReproducible";

    /// <summary>US1 scenario 10: a reloaded world stepped on differently: <c>{stream, restartStep, firstDifferingStep}</c>.</summary>
    public const string ResetNotEquivalent = "ResetNotEquivalent";

    /// <summary>US1 scenario 11: a rejected command was not the neutral input: <c>{stream, step}</c>.</summary>
    public const string RejectionNotNeutral = "RejectionNotNeutral";

    /// <summary>A step a check ran faulted: <c>{stream, step, fault}</c>.</summary>
    public const string StepFaulted = "StepFaulted";

    /// <summary>A stream the check needs is not comparable with the build (another identity or revision).</summary>
    public const string StreamNotComparable = "StreamNotComparable";

    /// <summary>US1 scenario 12: the steady-state step took a lock: <c>{function}</c>.</summary>
    public const string TakesLock = "TakesLock";

    /// <summary>A generated stream missed its coverage (FR-010): <c>{seed, condition}</c>.</summary>
    public const string CoverageNotMet = "CoverageNotMet";
}

/// <summary>
/// A check's measured values or bounds: names and values in the order they were added, read through
/// <see cref="IReadOnlyDictionary{TKey, TValue}"/>, so the report and <c>vehicles checks</c> list them in that order.
/// </summary>
public sealed class CheckValues : IReadOnlyDictionary<string, double>
{
    private readonly KeyValuePair<string, double>[] _values;

    private CheckValues(KeyValuePair<string, double>[] values) => _values = values;

    /// <summary>No value.</summary>
    public static CheckValues Empty { get; } = new([]);

    /// <inheritdoc />
    public int Count => _values.Length;

    /// <inheritdoc />
    public IEnumerable<string> Keys => _values.Select(pair => pair.Key);

    /// <inheritdoc />
    public IEnumerable<double> Values => _values.Select(pair => pair.Value);

    /// <inheritdoc />
    public double this[string key] => TryGetValue(key, out var value)
        ? value
        : throw new KeyNotFoundException($"No value is named {key}.");

    /// <summary>The values <paramref name="values"/> gives, in its order.</summary>
    /// <exception cref="ArgumentException">A name is given twice.</exception>
    public static CheckValues Of(params (string Name, double Value)[] values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var pairs = new KeyValuePair<string, double>[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            for (var j = 0; j < i; j++)
            {
                if (string.Equals(values[j].Name, values[i].Name, StringComparison.Ordinal))
                {
                    throw new ArgumentException($"The value {values[i].Name} is given twice.", nameof(values));
                }
            }

            pairs[i] = new KeyValuePair<string, double>(values[i].Name, values[i].Value);
        }

        return new CheckValues(pairs);
    }

    /// <inheritdoc />
    public bool ContainsKey(string key) => TryGetValue(key, out _);

    /// <inheritdoc />
    public bool TryGetValue(string key, [MaybeNullWhen(false)] out double value)
    {
        foreach (var pair in _values)
        {
            if (string.Equals(pair.Key, key, StringComparison.Ordinal))
            {
                value = pair.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    /// <inheritdoc />
    public IEnumerator<KeyValuePair<string, double>> GetEnumerator() => ((IEnumerable<KeyValuePair<string, double>>)_values).GetEnumerator();

    /// <inheritdoc />
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>The values as <c>&lt;name&gt;=&lt;value&gt;</c> pairs joined by <c>", "</c>, each value in invariant round-trip form.</summary>
    public override string ToString() =>
        string.Join(", ", _values.Select(pair => string.Concat(pair.Key, "=", pair.Value.ToString("R", CultureInfo.InvariantCulture))));
}

/// <summary>The checks' shared ways of building a result and a failure.</summary>
internal static class CheckResults
{
    /// <summary>The stream header's <c>version</c> offset.</summary>
    private const int StreamVersionOffset = 4;

    /// <summary>A result of <paramref name="scenario"/>: <see cref="CheckVerdict.Pass"/> with no failure, else <see cref="CheckVerdict.Fail"/>.</summary>
    public static CheckResult Of(string scenario, CheckValues measured, CheckValues bounds, CheckFailure? failure, string? stream = null) => new()
    {
        Scenario = scenario,
        Stream = stream,
        Verdict = failure is null ? CheckVerdict.Pass : CheckVerdict.Fail,
        Measured = measured,
        Bounds = bounds,
        Failure = failure,
    };

    /// <summary>
    /// <paramref name="scenario"/>'s failure because a step of <paramref name="stream"/> faulted:
    /// <c>StepFaulted</c> <c>{stream, step, fault}</c>, the fault as 015's step fault describes it.
    /// </summary>
    public static CheckResult StepFaulted(string scenario, string stream, StepFaultException fault, CheckValues bounds)
    {
        ArgumentNullException.ThrowIfNull(fault);
        var prefix = string.Create(CultureInfo.InvariantCulture, $"step {fault.Step} faulted: ");
        var message = fault.Message;
        return Of(
            scenario,
            CheckValues.Empty,
            bounds,
            new CheckFailure
            {
                Reason = CheckReasons.StepFaulted,
                Stream = stream,
                Step = fault.Step,
                Fault = message.StartsWith(prefix, StringComparison.Ordinal) ? message[prefix.Length..] : message,
            },
            stream);
    }

    /// <summary>
    /// <paramref name="scenario"/>'s failure because <paramref name="stream"/> is not comparable with the build
    /// (another engine identity, vehicle rules revision, rules revision or format version): <c>StreamNotComparable</c>,
    /// the refusal's detail, which names both values, as the condition.
    /// </summary>
    public static CheckResult NotComparable(string scenario, string stream, FormatError error, CheckValues bounds) => Of(
        scenario,
        CheckValues.Empty,
        bounds,
        new CheckFailure { Reason = CheckReasons.StreamNotComparable, Stream = stream, Condition = error.Detail },
        stream);

    /// <summary>
    /// Whether a refusal means the stream is not comparable (contracts/recorded-stream-format.md#outcomes, as
    /// <c>streams verify</c> reads it): another rules revision, vehicle rules revision or engine identity, or the
    /// stream's own format version.
    /// </summary>
    public static bool IsNotComparable(FormatError error) =>
        error.Code is FormatErrorCode.RulesRevisionMismatch or FormatErrorCode.VehicleRulesRevisionMismatch or FormatErrorCode.EngineIdentityMismatch
        || (error.Code == FormatErrorCode.UnsupportedVersion
            && error.Offset == StreamVersionOffset
            && string.Equals(error.Format, "stream", StringComparison.Ordinal)
            && string.Equals(error.Field, "version", StringComparison.Ordinal));

    /// <summary>A <c>BehaviorCheckFailed</c> failure of the clause <paramref name="condition"/>.</summary>
    public static CheckFailure Behavior(string condition, double measured, double bound, uint? step) => new()
    {
        Reason = CheckReasons.BehaviorCheckFailed,
        Condition = condition,
        Measured = measured,
        Bound = bound,
        Step = step,
    };
}
