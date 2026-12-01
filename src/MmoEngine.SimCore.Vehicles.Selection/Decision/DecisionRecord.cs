using System.Text.Json;

namespace MmoEngine.SimCore.Vehicles.Selection.Decision;

/// <summary>The rule branch a mode took (contracts/decision-record.md, "The rule, per mode"), written as <c>qualified</c>, <c>nonExactBepu</c> or <c>none</c>.</summary>
public enum DecisionBranch
{
    /// <summary>Rule step 1: one or more candidates are Qualified.</summary>
    Qualified,

    /// <summary>Rule step 2: no qualifier, and Bepu is Diverged with every divergence result within bounds.</summary>
    NonExactBepu,

    /// <summary>Rule step 3: neither.</summary>
    None,
}

/// <summary>A mode's outcome (data-model.md, Reason and outcome codes).</summary>
public enum DecisionOutcome
{
    /// <summary>A Qualified candidate won.</summary>
    BitExact,

    /// <summary>Bepu won under rule step 2; the record is provisional.</summary>
    NonExact,

    /// <summary>No winner.</summary>
    None,
}

/// <summary>A candidate and one of its values, as the report writes the number (its JSON text), or null when it has none.</summary>
public sealed record CandidateValue(string Candidate, string? Value);

/// <summary>
/// The rule's result in one mode: the branch, the outcome and winner, every set the rule formed (null where it formed
/// none), the comparison that decided rule step 1.4 when it did, and the steps, one sentence per comparison.
/// </summary>
public sealed record ModeDecision(
    string Mode,
    DecisionBranch Branch,
    DecisionOutcome Outcome,
    string? Winner,
    IReadOnlyList<string> Qualified,
    CandidateValue? LowestCost,
    IReadOnlyList<string>? CostTied,
    CandidateValue? LowestBrotli,
    IReadOnlyList<string>? BrotliTied,
    string? TieBreak,
    IReadOnlyList<string> Steps);

/// <summary>A candidate's status in one mode, with its reasons exactly as the report gives them.</summary>
public sealed record ModeStatusEntry(string Mode, string Status, JsonElement Reasons);

/// <summary>A candidate's statuses, one per mode in the report's mode order.</summary>
public sealed record CandidateStatuses(string Candidate, IReadOnlyList<ModeStatusEntry> Statuses);

/// <summary>
/// The largest divergence maxima of a candidate's results in one mode (FR-027's "divergence maxima"): for position,
/// orientation and linear velocity, the largest <c>max</c> over the mode's results, as the report writes it, or null.
/// </summary>
public sealed record DivergenceMaxima(string? Position, string? Orientation, string? LinearVelocity);

/// <summary>
/// One <c>decidingNumbers[]</c> entry: a candidate's deciding cost c, its added Brotli bytes d and its divergence maxima in
/// the mode, each as the report writes it, null where the report has none.
/// </summary>
public sealed record DecidingNumber(string Mode, string Candidate, string? MeanMicros, string? BrotliBytes, DivergenceMaxima? Divergence);

/// <summary>The record's <c>provenance</c>: the report's runner class, commit and CI run, and each candidate's <c>identity</c>.</summary>
public sealed record DecisionProvenance(string RunnerClass, string Commit, string CiRun, IReadOnlyList<JsonElement> Engines);

/// <summary>An <c>evidence.winnerLoadsExactlyOnServer</c> entry: a winner and whether its US1 scenario 10 check passed.</summary>
public sealed record WinnerLoad(string Candidate, bool ServerResetEquivalent);

/// <summary>An <c>evidence.parallelPhases</c> entry: a candidate and its report <c>parallelEvidence</c>.</summary>
public sealed record ParallelPhase(string Candidate, JsonElement ParallelEvidence);

/// <summary>The record's <c>evidence</c>, which does not decide (FR-027).</summary>
public sealed record DecisionEvidence(IReadOnlyList<WinnerLoad> WinnerLoadsExactlyOnServer, IReadOnlyList<ParallelPhase> ParallelPhases, JsonElement BepuVectorPin);

/// <summary>The record's <c>gate9</c>: whether gate 9's vehicle exit criterion is met, and the statement that says why.</summary>
public sealed record Gate9Verdict(bool VehicleExitCriterionMet, string Statement);

/// <summary>An <c>amendmentCandidates[]</c> entry: a component outside FR-031 and the candidate that needs it.</summary>
public sealed record AmendmentCandidate(string? Component, string? Version, string? Expression, string NeededBy);

/// <summary>
/// The decision record (FR-027; specs/016-vehicle-physics-selection/contracts/decision-record.md#record): gate 9's decision
/// for "Vehicle physics engine", made by <see cref="DecisionRule.Decide"/> from a validated selection report and written by
/// <see cref="DecisionRecordWriter"/> as canonical JSON, so the same report always gives the same bytes.
/// </summary>
public sealed class DecisionRecord
{
    /// <summary>The record's <c>formatVersion</c>.</summary>
    public const int FormatVersion = 1;

    /// <summary>The record's <c>decision</c>: gate 9's row.</summary>
    public const string DecisionName = "Vehicle physics engine";

    /// <summary>The record's <c>gate</c>.</summary>
    public const int Gate = 9;

    /// <summary>The record's <c>rule</c>: the spec's decision rule.</summary>
    public const string Rule = "specs/016-vehicle-physics-selection/spec.md#FR-026";

    /// <summary>The committed record, under the repository (<c>vehicles decision check-stale</c> and <c>gate-plan</c> read it by default).</summary>
    public const string DefaultPath = "simcore/vehicles/selection/decision.json";

    /// <summary>The record's <c>conditionalOn</c> when the choice is conditional (FR-026).</summary>
    public const string ConditionalOn = "gate 9's WebAssembly build-mode decision";

    /// <summary>The provisional flag's exact condition (FR-027).</summary>
    public const string ProvisionalCondition =
        "vehicle correction distances under the 014 network profiles (harness/profiles/*.json) are not measured against stated bounds";

    /// <summary>What a NonExact record gives up (FR-027).</summary>
    public const string ProvisionalGivesUp =
        "bit-exact agreement for every world that contains vehicles, including after vehicle–character interaction lands";

    /// <summary><c>outcomes[]</c> and <c>reasoning[]</c>: the rule's result per mode, in the report's mode order.</summary>
    public required IReadOnlyList<ModeDecision> Modes { get; init; }

    /// <summary><c>candidates[]</c>: every candidate decided over, every mode, every reason.</summary>
    public required IReadOnlyList<CandidateStatuses> Candidates { get; init; }

    /// <summary><c>decidingNumbers[]</c>.</summary>
    public required IReadOnlyList<DecidingNumber> DecidingNumbers { get; init; }

    /// <summary><c>provenance</c>.</summary>
    public required DecisionProvenance Provenance { get; init; }

    /// <summary><c>fingerprint</c>: the report's, copied member for member.</summary>
    public required JsonElement Fingerprint { get; init; }

    /// <summary><c>evidence</c>.</summary>
    public required DecisionEvidence Evidence { get; init; }

    /// <summary><c>gate9</c>.</summary>
    public required Gate9Verdict Gate9 { get; init; }

    /// <summary><c>amendmentCandidates[]</c>.</summary>
    public required IReadOnlyList<AmendmentCandidate> AmendmentCandidates { get; init; }

    /// <summary>Whether the outcome or the winner differs between two modes (FR-026).</summary>
    public bool Conditional => Modes.Select(mode => (mode.Outcome, mode.Winner)).Distinct().Count() > 1;

    /// <summary>Whether any mode is NonExact, so the record carries the provisional flag (FR-027).</summary>
    public bool Provisional => Modes.Any(mode => mode.Outcome == DecisionOutcome.NonExact);

    /// <summary>The record as canonical JSON: UTF-8 text, LF, two-space indentation, a final line feed.</summary>
    public string ToJson() => DecisionRecordWriter.Write(this);

    /// <summary>
    /// What <c>vehicles decide</c> prints: one <c>&lt;mode&gt;: &lt;outcome&gt; &lt;winner|-&gt;</c> line per mode, then
    /// <c>decision: &lt;conditional|unconditional&gt;; provisional: &lt;yes|no&gt;</c>, each ending in LF.
    /// </summary>
    public string Summary()
    {
        var text = new System.Text.StringBuilder();
        foreach (var mode in Modes)
        {
            text.Append(mode.Mode).Append(": ").Append(mode.Outcome.ToString()).Append(' ').Append(mode.Winner ?? "-").Append('\n');
        }

        text.Append("decision: ").Append(Conditional ? "conditional" : "unconditional")
            .Append("; provisional: ").Append(Provisional ? "yes" : "no").Append('\n');
        return text.ToString();
    }
}
