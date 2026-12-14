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

/// <summary>
/// A candidate's status in one mode, with every reason that holds in that mode, in the table's order; one result per
/// required build of the mode, in FR-018's order (<see cref="Builds"/>), and the mode's browser reset results
/// (<see cref="Reset"/>).
/// </summary>
public sealed record ModeStatus(string Mode, CandidateStatus Status, IReadOnlyList<StatusReason> Reasons)
{
    /// <summary>One result per required build of the mode, in FR-018's order.</summary>
    public IReadOnlyList<BuildResult> Builds { get; init; } = [];

    /// <summary>One browser reset result per required build of the mode, in FR-018's order.</summary>
    public IReadOnlyList<ResetResult> Reset { get; init; } = [];
}

/// <summary>
/// FR-037's status table (specs/016-vehicle-physics-selection/spec.md; contracts/selection-report.md#statuses):
/// every condition that holds adds its reason, and the status is the first of NotTested, NotBuilt, LicenseBlocked,
/// Failed, Diverged in that order, else Qualified.
/// </summary>
/// <remarks>
/// <para>
/// A server-side condition holds in every mode: Rapier's failed fit-check criteria (<c>FitCheckFailed</c>
/// <c>{criterion}</c>), each component a license target blocks (<c>LicenseNotAllowed</c> <c>{component, version,
/// expression}</c>, once however many targets block it), the checks' failures (<c>BehaviorCheckFailed</c>
/// <c>{scenario, measured, bound}</c>, <c>ServerNotReproducible</c> and <c>RejectionNotNeutral</c> <c>{stream, step}</c>,
/// <c>ResetNotEquivalent</c> <c>{stream, restartStep, firstDifferingStep}</c>, <c>TakesLock</c> <c>{function}</c> once per
/// counted site, <c>StepFaulted</c> <c>{stream, step, fault}</c>, <c>StreamNotComparable</c> <c>{stream, found,
/// expected}</c>, <c>CoverageNotMet</c> <c>{seed, condition}</c>), and a server-side phase that crashed or timed out, which
/// is the server build's <c>BuildNotRun</c> <c>{build, reason}</c>. A check that did not run adds no reason of its own.
/// </para>
/// <para>
/// A build condition holds in its build's mode, or in every mode for a build every mode uses (a null
/// <see cref="BuildOutcome.Mode"/>): <c>BuildFailed</c> and <c>BuildTimedOut</c> <c>{build, step, lastLines}</c>, a build that
/// did not run <c>BuildNotRun</c> <c>{build, reason}</c>, and an unproduced mode <c>ModeNotProduced</c> <c>{build,
/// reason}</c>. An agreement or browser-reset condition holds only in its mode: each required build of the mode has
/// one result, the agreement phase's, or, when it has none, <c>NotRun</c> with no streams; a <c>NotRun</c> result is
/// <c>BuildNotRun</c> with its reason, except when the run skipped its agreement phase
/// (<see cref="CandidateResult.SkippedPhases"/>) because an earlier status decided every mode: then the reason is
/// <c>skipped: &lt;status&gt; decides every mode</c>, the status the other reasons give, and no reason is added. A
/// <c>Diverged</c> result is <c>RecordDiverged</c> <c>{build, stream, step, fields}</c> and a diverged reset
/// <c>ResetDiverged</c> <c>{build, stream, restartStep, firstDifferingStep}</c>.
/// </para>
/// <para>
/// The reasons are listed in the table's row order, those of one row in the order they were found, and the same
/// reason is listed once.
/// </para>
/// </remarks>
public static partial class StatusTable
{
    /// <summary>The three build modes, in the report's order (FR-018).</summary>
    public static ImmutableArray<string> Modes { get; } = ["interp-prebuilt", "interp-relinked", "aot"];

    /// <summary><c>BuildNotRun</c>: a required build of the mode did not run: <c>{build, reason}</c>.</summary>
    public const string BuildNotRun = "BuildNotRun";

    /// <summary><c>FitCheckFailed</c>: a fit-check criterion failed: <c>{criterion}</c>.</summary>
    public const string FitCheckFailed = "FitCheckFailed";

    /// <summary><c>BuildFailed</c>: a build failed: <c>{build, step, lastLines}</c>.</summary>
    public const string BuildFailed = "BuildFailed";

    /// <summary><c>BuildTimedOut</c>: a build ran past its bound: <c>{build, step, lastLines}</c>.</summary>
    public const string BuildTimedOut = "BuildTimedOut";

    /// <summary><c>ModeNotProduced</c>: the toolchain did not produce the mode: <c>{build, reason}</c>.</summary>
    public const string ModeNotProduced = "ModeNotProduced";

    /// <summary><c>LicenseNotAllowed</c>: a component outside FR-031: <c>{component, version, expression}</c>.</summary>
    public const string LicenseNotAllowed = "LicenseNotAllowed";

    /// <summary><c>RecordDiverged</c>: a build's record differed: <c>{build, stream, step, fields}</c>.</summary>
    public const string RecordDiverged = "RecordDiverged";

    /// <summary><c>ResetDiverged</c>: a reloaded build differed: <c>{build, stream, restartStep, firstDifferingStep}</c>.</summary>
    public const string ResetDiverged = "ResetDiverged";

    /// <summary>The statuses in the table's order of precedence.</summary>
    private static readonly CandidateStatus[] Precedence =
    [
        CandidateStatus.NotTested,
        CandidateStatus.NotBuilt,
        CandidateStatus.LicenseBlocked,
        CandidateStatus.Failed,
        CandidateStatus.Diverged,
    ];

    /// <summary>Each mode's required builds, in FR-018's order (contracts/vehicles-cli.md#build-names).</summary>
    private static readonly Dictionary<string, ImmutableArray<string>> Required = new(StringComparer.Ordinal)
    {
        ["interp-prebuilt"] = ["node-interp", "node-interp-nojit", "chromium-worker"],
        ["interp-relinked"] = ["node-interp-relinked", "node-interp-relinked-nojit", "chromium-worker-relinked"],
        ["aot"] = ["node-aot", "chromium-worker-aot"],
    };

    /// <summary>FR-037's rows in the table's order, each reason code with the status it gives.</summary>
    private static readonly (string Code, CandidateStatus Status)[] TableRows =
    [
        (FitCheckFailed, CandidateStatus.NotTested),
        (BuildFailed, CandidateStatus.NotBuilt),
        (BuildTimedOut, CandidateStatus.NotBuilt),
        (ModeNotProduced, CandidateStatus.NotBuilt),
        (BuildNotRun, CandidateStatus.NotBuilt),
        (LicenseNotAllowed, CandidateStatus.LicenseBlocked),
        (CheckReasons.BehaviorCheckFailed, CandidateStatus.Failed),
        (CheckReasons.ServerNotReproducible, CandidateStatus.Failed),
        (CheckReasons.ResetNotEquivalent, CandidateStatus.Failed),
        (CheckReasons.RejectionNotNeutral, CandidateStatus.Failed),
        (CheckReasons.TakesLock, CandidateStatus.Failed),
        (CheckReasons.StepFaulted, CandidateStatus.Failed),
        (CheckReasons.StreamNotComparable, CandidateStatus.Failed),
        (CheckReasons.CoverageNotMet, CandidateStatus.Failed),
        (RecordDiverged, CandidateStatus.Diverged),
        (ResetDiverged, CandidateStatus.Diverged),
    ];

    /// <summary>The status each FR-037 reason code gives.</summary>
    private static readonly Dictionary<string, CandidateStatus> Rows = TableRows.ToDictionary(row => row.Code, row => row.Status, StringComparer.Ordinal);

    /// <summary>The detail members of each reason code, in the contract's order (contracts/selection-report.md, reason details).</summary>
    private static readonly Dictionary<string, ImmutableArray<string>> Details = new(StringComparer.Ordinal)
    {
        [FitCheckFailed] = ["criterion"],
        [BuildFailed] = ["build", "step", "lastLines"],
        [BuildTimedOut] = ["build", "step", "lastLines"],
        [ModeNotProduced] = ["build", "reason"],
        [BuildNotRun] = ["build", "reason"],
        [LicenseNotAllowed] = ["component", "version", "expression"],
        [CheckReasons.BehaviorCheckFailed] = ["scenario", "measured", "bound"],
        [CheckReasons.ServerNotReproducible] = ["stream", "step"],
        [CheckReasons.ResetNotEquivalent] = ["stream", "restartStep", "firstDifferingStep"],
        [CheckReasons.RejectionNotNeutral] = ["stream", "step"],
        [CheckReasons.TakesLock] = ["function"],
        [CheckReasons.StepFaulted] = ["stream", "step", "fault"],
        [CheckReasons.StreamNotComparable] = ["stream", "found", "expected"],
        [CheckReasons.CoverageNotMet] = ["seed", "condition"],
        [RecordDiverged] = ["build", "stream", "step", "fields"],
        [ResetDiverged] = ["build", "stream", "restartStep", "firstDifferingStep"],
    };

    /// <summary>FR-037's reason codes, in the table's order.</summary>
    public static IEnumerable<string> ReasonCodes => TableRows.Select(row => row.Code);

    /// <summary><paramref name="mode"/>'s required builds, in FR-018's order.</summary>
    /// <exception cref="ArgumentException">The mode is not one of <see cref="Modes"/>.</exception>
    public static ImmutableArray<string> RequiredBuilds(string mode) =>
        mode is not null && Required.TryGetValue(mode, out var builds)
            ? builds
            : throw new ArgumentException($"\"{mode}\" is not a build mode; the modes are {string.Join(", ", Modes)}.", nameof(mode));

    /// <summary>The detail members of <paramref name="code"/>'s reason, in the contract's order.</summary>
    /// <exception cref="ArgumentException">The code is not one of FR-037's.</exception>
    public static ImmutableArray<string> DetailMembers(string code) =>
        code is not null && Details.TryGetValue(code, out var members)
            ? members
            : throw new ArgumentException($"\"{code}\" is not a reason code of FR-037's table.", nameof(code));

    /// <summary>
    /// The row of <paramref name="code"/> in FR-037's table, from 0: its place in <see cref="ReasonCodes"/>, the order in
    /// which <see cref="Decide"/> lists the reasons (a row's codes in the order the table names them).
    /// </summary>
    /// <exception cref="ArgumentException">The code is not one of FR-037's.</exception>
    public static int RowOf(string code) =>
        IsReasonCode(code) ? RowIndex(code) : throw new ArgumentException($"\"{code}\" is not a reason code of FR-037's table.", nameof(code));

    /// <summary>Whether <paramref name="code"/> is one of FR-037's reason codes.</summary>
    public static bool IsReasonCode(string? code) => code is not null && Rows.ContainsKey(code);

    /// <summary>The status FR-037's row of <paramref name="code"/> gives.</summary>
    /// <exception cref="ArgumentException">The code is not one of FR-037's.</exception>
    public static CandidateStatus StatusOf(string code) =>
        code is not null && Rows.TryGetValue(code, out var status) ? status : throw new ArgumentException($"\"{code}\" is not a reason code of FR-037's table.", nameof(code));

    /// <summary>
    /// The start of every skipped phase's reason, <c>skipped: &lt;status&gt; decides every mode</c> (or, with several
    /// statuses, <c>skipped: NotBuilt and Failed decide every mode</c>): a <c>NotRun</c> build whose reason starts so adds
    /// no reason of its own.
    /// </summary>
    public const string SkippedReasonStart = "skipped: ";

    /// <summary>The reason a required build's result gives when the agreement phase was skipped because <paramref name="status"/> decides every mode.</summary>
    public static string SkippedReason(CandidateStatus status) => $"{SkippedReasonStart}{status} decides every mode";

    /// <summary>
    /// <paramref name="result"/>'s status in <paramref name="mode"/>, with every reason that holds there, in the
    /// table's order (reasons of one row in the order they were found), and the mode's build and reset results.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="result"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="mode"/> is not one of <see cref="Modes"/>, or a check failed with a code outside the table.</exception>
    public static ModeStatus Decide(CandidateResult result, string mode)
    {
        ArgumentNullException.ThrowIfNull(result);
        var required = RequiredBuilds(mode);
        var reasons = new List<StatusReason>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string code, JsonObject details)
        {
            if (seen.Add(code + " " + details.ToJsonString()))
            {
                reasons.Add(new StatusReason(code, details));
            }
        }

        foreach (var criterion in result.FailedCriteria)
        {
            Add(FitCheckFailed, new JsonObject { ["criterion"] = criterion });
        }

        foreach (var failure in result.PhaseFailures)
        {
            Add(BuildNotRun, new JsonObject { ["build"] = failure.Build, ["reason"] = $"{failure.Phase}: {failure.Reason}" });
        }

        foreach (var outcome in result.Builds.Where(o => o.Mode is null || string.Equals(o.Mode, mode, StringComparison.Ordinal)))
        {
            switch (outcome.Outcome)
            {
                case BuildOutcomeKind.BuildFailed or BuildOutcomeKind.BuildTimedOut:
                    Add(
                        outcome.Outcome == BuildOutcomeKind.BuildFailed ? BuildFailed : BuildTimedOut,
                        new JsonObject
                        {
                            ["build"] = outcome.Build,
                            ["step"] = outcome.Step,
                            ["lastLines"] = new JsonArray([.. outcome.LastLines.Select(line => (JsonNode?)JsonValue.Create(line))]),
                        });
                    break;
                case BuildOutcomeKind.BuildNotRun:
                    Add(BuildNotRun, new JsonObject { ["build"] = outcome.Build, ["reason"] = outcome.Reason });
                    break;
                default:
                    break;
            }
        }

        foreach (var unproduced in result.UnproducedModes.Where(u => string.Equals(u.Mode, mode, StringComparison.Ordinal)))
        {
            Add(ModeNotProduced, new JsonObject { ["build"] = unproduced.Build, ["reason"] = unproduced.Reason });
        }

        foreach (var target in result.License.Keys.OrderBy(TargetOrder).ThenBy(key => key, StringComparer.Ordinal))
        {
            foreach (var blocked in result.License[target].Blocked)
            {
                Add(LicenseNotAllowed, new JsonObject { ["component"] = blocked.Component, ["version"] = blocked.Version, ["expression"] = blocked.Expression });
            }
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

            Add(failure.Reason, CheckDetails(check, failure));
        }

        // The status the conditions outside the agreement phase give, which a skipped agreement phase names.
        var decided = StatusFrom(reasons);
        var skipped = (result.SkippedPhases & SelectionPhases.Agreement) != 0;
        var builds = new List<BuildResult>(required.Length);
        foreach (var build in required)
        {
            var found = result.Agreement.FirstOrDefault(r => string.Equals(r.Mode, mode, StringComparison.Ordinal) && string.Equals(r.Build, build, StringComparison.Ordinal));
            if (found is null)
            {
                found = new BuildResult
                {
                    Mode = mode,
                    Build = build,
                    Result = PerBuildResult.NotRun,
                    Reason = skipped ? SkippedReason(decided) : NoAgreementResult,
                    Streams = new StreamCounts(0, 0),
                };
                if (!skipped)
                {
                    Add(BuildNotRun, new JsonObject { ["build"] = build, ["reason"] = found.Reason });
                }
            }
            else if (found.Result == PerBuildResult.NotRun)
            {
                found = found with { Streams = new StreamCounts(0, 0) };
                Add(BuildNotRun, new JsonObject { ["build"] = build, ["reason"] = found.Reason ?? NoAgreementResult });
            }
            else if (found.Result == PerBuildResult.Diverged && found.Divergence is { } divergence)
            {
                Add(RecordDiverged, new JsonObject
                {
                    ["build"] = build,
                    ["stream"] = divergence.Stream,
                    ["step"] = divergence.Step,
                    ["fields"] = new JsonArray([.. divergence.Fields.Select(field => (JsonNode?)JsonValue.Create(field))]),
                });
            }

            builds.Add(found);
        }

        var resets = new List<ResetResult>(required.Length);
        foreach (var build in required)
        {
            var found = result.Reset.FirstOrDefault(r => string.Equals(r.Mode, mode, StringComparison.Ordinal) && string.Equals(r.Build, build, StringComparison.Ordinal));
            if (found is null)
            {
                var buildResult = builds.First(b => string.Equals(b.Build, build, StringComparison.Ordinal));
                found = new ResetResult
                {
                    Mode = mode,
                    Build = build,
                    Result = PerBuildResult.NotRun,
                    Reason = buildResult.Result == PerBuildResult.NotRun ? buildResult.Reason : NoResetResult,
                };
            }
            else if (found.Result == PerBuildResult.Diverged && found.Divergence is { } divergence)
            {
                Add(ResetDiverged, new JsonObject
                {
                    ["build"] = build,
                    ["stream"] = divergence.Stream,
                    ["restartStep"] = divergence.RestartStep,
                    ["firstDifferingStep"] = divergence.FirstDifferingStep,
                });
            }

            resets.Add(found);
        }

        var ordered = reasons.OrderBy(reason => RowIndex(reason.Code)).ToArray();
        return new ModeStatus(mode, StatusFrom(ordered), ordered) { Builds = builds, Reset = resets };
    }

    /// <summary>The reason of a required build the agreement phase gave no result for.</summary>
    private const string NoAgreementResult = "the agreement phase gave no result for this build";

    /// <summary>The reason of a build's reset result the agreement phase gave none for, the build itself having run.</summary>
    private const string NoResetResult = "the agreement phase gave no reset result for this build";

    /// <summary>The status the first of <paramref name="reasons"/> in the table's order gives, or Qualified with none.</summary>
    private static CandidateStatus StatusFrom(IEnumerable<StatusReason> reasons)
    {
        var first = reasons.Select(reason => StatusOf(reason.Code)).OrderBy(status => Array.IndexOf(Precedence, status)).ToArray();
        return first.Length == 0 ? CandidateStatus.Qualified : first[0];
    }

    /// <summary>The row of <paramref name="code"/> in FR-037's table.</summary>
    private static int RowIndex(string code) => Array.FindIndex(TableRows, row => string.Equals(row.Code, code, StringComparison.Ordinal));

    /// <summary>The license targets in the report's order: <c>server</c>, then <c>browser</c>, then any other.</summary>
    private static int TargetOrder(string target) => target switch
    {
        "server" => 0,
        "browser" => 1,
        _ => 2,
    };

    /// <summary>The contract's details of a check's failure, by its code.</summary>
    private static JsonObject CheckDetails(CheckResult check, CheckFailure failure) => failure.Reason switch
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
