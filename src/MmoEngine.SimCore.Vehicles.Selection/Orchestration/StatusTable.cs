using System.Collections.Immutable;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MmoEngine.SimCore.Vehicles.Server.Checks;

namespace MmoEngine.SimCore.Vehicles.Selection.Orchestration;

/// <summary>A candidate's status in one build mode (FR-037; contracts/selection-report.md#statuses).</summary>
public enum CandidateStatus
{
    /// <summary>No condition of FR-037's table holds.</summary>
    Qualified,

    /// <summary>A browser build's record, or a reloaded browser build, differed from the server's.</summary>
    Diverged,

    /// <summary>A server-side check, a step, a stream or the coverage failed.</summary>
    Failed,

    /// <summary>A build failed, timed out, was not produced or did not run.</summary>
    NotBuilt,

    /// <summary>Rapier's fit check failed a criterion.</summary>
    NotTested,

    /// <summary>The license scan found a component outside FR-031.</summary>
    LicenseBlocked,
}

/// <summary>One reason of a status: FR-037's code and the report's <c>details</c> for it, exactly the contract's members.</summary>
public sealed record StatusReason(string Code, JsonObject Details);

/// <summary>A candidate's status in one mode, with every reason that holds in that mode, in the table's order.</summary>
public sealed record ModeStatus(string Mode, CandidateStatus Status, IReadOnlyList<StatusReason> Reasons);

/// <summary>
/// FR-037's status table (specs/016-vehicle-physics-selection/spec.md; contracts/selection-report.md#statuses):
/// every condition that holds adds its reason, and the status is the first of NotTested, NotBuilt, LicenseBlocked,
/// Failed, Diverged in that order, else Qualified.
/// </summary>
/// <remarks>
/// <para>
/// This is the table's server-side half (tasks.md T078): a server-side condition holds in every mode. Its rows are the
/// Failed rows a candidate's checks give, each check's failure read as its code's reason with the contract's details
/// (contracts/selection-report.md, reason details): <c>BehaviorCheckFailed</c> <c>{scenario, measured, bound}</c>,
/// <c>ServerNotReproducible</c> and <c>RejectionNotNeutral</c> <c>{stream, step}</c>, <c>ResetNotEquivalent</c>
/// <c>{stream, restartStep, firstDifferingStep}</c>, <c>TakesLock</c> <c>{function}</c> (one per site the lock test
/// counted), <c>StepFaulted</c> <c>{stream, step, fault}</c>, <c>StreamNotComparable</c> <c>{stream, found,
/// expected}</c> (the refusal's two identities or revisions) and <c>CoverageNotMet</c> <c>{seed, condition}</c>; and a
/// server-side phase that crashed or timed out, which is that phase's <c>BuildNotRun</c> <c>{build, reason}</c> for the
/// server build, so a candidate whose checks did not run is NotBuilt, never Qualified. A check that did not run adds no
/// reason of its own. The same reason is listed once. tasks.md T095 completes the table with the build, license,
/// fit-check and agreement rows.
/// </para>
/// </remarks>
public static partial class StatusTable
{
    /// <summary>The three build modes, in the report's order (FR-018).</summary>
    public static ImmutableArray<string> Modes { get; } = ["interp-prebuilt", "interp-relinked", "aot"];

    /// <summary><c>BuildNotRun</c>: a required build of the mode did not run: <c>{build, reason}</c>.</summary>
    public const string BuildNotRun = "BuildNotRun";

    /// <summary>The statuses in the table's order of precedence.</summary>
    private static readonly CandidateStatus[] Precedence =
    [
        CandidateStatus.NotTested,
        CandidateStatus.NotBuilt,
        CandidateStatus.LicenseBlocked,
        CandidateStatus.Failed,
        CandidateStatus.Diverged,
    ];

    /// <summary>The status each FR-037 reason code gives.</summary>
    private static readonly Dictionary<string, CandidateStatus> Rows = new(StringComparer.Ordinal)
    {
        ["FitCheckFailed"] = CandidateStatus.NotTested,
        ["BuildFailed"] = CandidateStatus.NotBuilt,
        ["BuildTimedOut"] = CandidateStatus.NotBuilt,
        ["ModeNotProduced"] = CandidateStatus.NotBuilt,
        [BuildNotRun] = CandidateStatus.NotBuilt,
        ["LicenseNotAllowed"] = CandidateStatus.LicenseBlocked,
        [CheckReasons.BehaviorCheckFailed] = CandidateStatus.Failed,
        [CheckReasons.ServerNotReproducible] = CandidateStatus.Failed,
        [CheckReasons.ResetNotEquivalent] = CandidateStatus.Failed,
        [CheckReasons.RejectionNotNeutral] = CandidateStatus.Failed,
        [CheckReasons.TakesLock] = CandidateStatus.Failed,
        [CheckReasons.StepFaulted] = CandidateStatus.Failed,
        [CheckReasons.StreamNotComparable] = CandidateStatus.Failed,
        [CheckReasons.CoverageNotMet] = CandidateStatus.Failed,
        ["RecordDiverged"] = CandidateStatus.Diverged,
        ["ResetDiverged"] = CandidateStatus.Diverged,
    };

    /// <summary>The status FR-037's row of <paramref name="code"/> gives.</summary>
    /// <exception cref="ArgumentException">The code is not one of FR-037's.</exception>
    public static CandidateStatus StatusOf(string code) =>
        Rows.TryGetValue(code, out var status) ? status : throw new ArgumentException($"\"{code}\" is not a reason code of FR-037's table.", nameof(code));

    /// <summary>
    /// <paramref name="result"/>'s status in <paramref name="mode"/>, with every reason that holds there, in the
    /// table's order (reasons of one row in the order they were found).
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="mode"/> is not one of <see cref="Modes"/>, or a check failed with a code outside the table.</exception>
    public static ModeStatus Decide(CandidateResult result, string mode)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (!Modes.Contains(mode, StringComparer.Ordinal))
        {
            throw new ArgumentException($"\"{mode}\" is not a build mode; the modes are {string.Join(", ", Modes)}.", nameof(mode));
        }

        var reasons = new List<StatusReason>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string code, JsonObject details)
        {
            if (seen.Add(code + " " + details.ToJsonString()))
            {
                reasons.Add(new StatusReason(code, details));
            }
        }

        foreach (var failure in result.PhaseFailures)
        {
            Add(BuildNotRun, new JsonObject { ["build"] = failure.Build, ["reason"] = $"{failure.Phase}: {failure.Reason}" });
        }

        foreach (var check in result.Checks.Concat(result.AdditionalChecks))
        {
            if (check.Verdict != CheckVerdict.Fail || check.Failure is not { } failure)
            {
                continue;
            }

            if (failure.Reason == CheckReasons.TakesLock && result.Lock is { Counted.Count: > 0 } counted)
            {
                foreach (var site in counted.Counted)
                {
                    Add(CheckReasons.TakesLock, new JsonObject { ["function"] = site.Function });
                }

                continue;
            }

            Add(failure.Reason, Details(check, failure));
        }

        var ordered = reasons.OrderBy(reason => Array.IndexOf(Precedence, StatusOf(reason.Code))).ToArray();
        var status = ordered.Length == 0 ? CandidateStatus.Qualified : StatusOf(ordered[0].Code);
        return new ModeStatus(mode, status, ordered);
    }

    /// <summary>The contract's details of a check's failure, by its code.</summary>
    private static JsonObject Details(CheckResult check, CheckFailure failure) => failure.Reason switch
    {
        CheckReasons.BehaviorCheckFailed => new JsonObject
        {
            ["scenario"] = check.Scenario,
            ["measured"] = failure.Measured,
            ["bound"] = failure.Bound,
        },
        CheckReasons.ServerNotReproducible or CheckReasons.RejectionNotNeutral => new JsonObject
        {
            ["stream"] = failure.Stream ?? check.Stream,
            ["step"] = failure.Step,
        },
        CheckReasons.ResetNotEquivalent => new JsonObject
        {
            ["stream"] = failure.Stream ?? check.Stream,
            ["restartStep"] = failure.RestartStep,
            ["firstDifferingStep"] = failure.Step,
        },
        CheckReasons.StepFaulted => new JsonObject
        {
            ["stream"] = failure.Stream ?? check.Stream,
            ["step"] = failure.Step,
            ["fault"] = failure.Fault,
        },
        CheckReasons.StreamNotComparable => NotComparable(failure.Stream ?? check.Stream, failure.Condition),
        CheckReasons.TakesLock => new JsonObject { ["function"] = failure.Function },
        CheckReasons.CoverageNotMet => new JsonObject
        {
            ["seed"] = failure.Seed,
            ["condition"] = failure.Condition,
        },
        _ => throw new ArgumentException($"{check.Scenario} failed with \"{failure.Reason}\", which is not a server-side row of FR-037's table.", nameof(check)),
    };

    /// <summary>
    /// <c>StreamNotComparable</c>'s details from the refusal's detail, which names both values as
    /// <c>&lt;what&gt; &lt;found&gt; in the stream; this &lt;build is|core implements …&gt; &lt;expected&gt;</c>
    /// (contracts/recorded-stream-format.md#outcomes); a detail of another shape is the found value whole.
    /// </summary>
    private static JsonObject NotComparable(string? stream, string? condition)
    {
        var match = condition is null ? null : NotComparableDetail().Match(condition);
        return new JsonObject
        {
            ["stream"] = stream,
            ["found"] = match is { Success: true } ? match.Groups["found"].Value : condition,
            ["expected"] = match is { Success: true } ? match.Groups["expected"].Value : null,
        };
    }

    [GeneratedRegex(@"^(?:engine|rules revision|vehicle rules revision|unsupported version) (?<found>.+?)(?: in the stream)?; this (?:build is|core implements (?:vehicle )?rules revision|reader supports versions?) (?<expected>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex NotComparableDetail();
}
