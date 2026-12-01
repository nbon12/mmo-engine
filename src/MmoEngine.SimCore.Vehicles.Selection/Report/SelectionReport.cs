using MmoEngine.SimCore.Vehicles.Selection.Orchestration;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Vehicles.Selection.Report;

/// <summary>
/// One selection run's report (specs/016-vehicle-physics-selection/contracts/selection-report.md; data-model.md, Selection
/// report): the runner class, the commit and CI run, the input fingerprint computed when the run started, every real
/// candidate's result, the fixture pair's, and each status input's. <see cref="ToJson"/> writes it in the contract's
/// shape through <see cref="SelectionReportWriter"/>, and <see cref="SelectionReportValidator"/> checks that shape.
/// </summary>
/// <remarks>
/// The top-level <c>vehicleRulesRevision</c>, <c>selectionConfigFingerprint</c> and <c>vehicleConfigFingerprint</c> are the
/// fingerprint's own values, so they always agree with it; <c>tieBand</c> is the band of the selection configuration that
/// fingerprint covers. A candidate whose engine is the fixture goes to
/// <c>fixtures</c>, every other to <c>candidates</c>, each in the run's order.
/// </remarks>
public sealed class SelectionReport
{
    /// <summary>The report's <c>formatVersion</c>.</summary>
    public const int FormatVersion = 1;

    /// <summary>The <c>commit</c> and <c>ciRun</c> of a run outside CI.</summary>
    public const string Local = "local";

    /// <summary>The report's <c>runnerClass</c>: <c>MMO_RUNNER_CLASS</c>.</summary>
    public required string RunnerClass { get; init; }

    /// <summary><c>GITHUB_SHA</c>, or <see cref="Local"/> outside CI.</summary>
    public string Commit { get; init; } = Local;

    /// <summary><c>GITHUB_RUN_ID</c>, or <see cref="Local"/> outside CI.</summary>
    public string CiRun { get; init; } = Local;

    /// <summary>The input fingerprint the run computed before its first phase.</summary>
    public required InputFingerprint Fingerprint { get; init; }

    /// <summary>
    /// The selection configuration's <c>decision.tieBand</c> when the run started, read as a <see cref="decimal"/>: the
    /// band <c>vehicles decide</c> applies, so the decision reads it from the report and never from the repository
    /// (specs/016-vehicle-physics-selection/contracts/decision-record.md#the-rule-per-mode).
    /// </summary>
    public required decimal TieBand { get; init; }

    /// <summary>Every candidate and fixture result, in the run's order.</summary>
    public required IReadOnlyList<CandidateResult> Results { get; init; }

    /// <summary>Each status input's result, in name order.</summary>
    public IReadOnlyList<FixtureInputResult> FixtureInputs { get; init; } = [];

    /// <summary>The real candidates' results (<c>candidates</c>), in the run's order.</summary>
    public IEnumerable<CandidateResult> Candidates => Results.Where(result => !IsFixture(result));

    /// <summary>The fixture engine's results (<c>fixtures</c>), in the run's order.</summary>
    public IEnumerable<CandidateResult> Fixtures => Results.Where(IsFixture);

    /// <summary>The report as contracts/selection-report.md gives it: UTF-8 JSON, two-space indentation, LF, a final line feed.</summary>
    public string ToJson() => SelectionReportWriter.Write(this);

    private static bool IsFixture(CandidateResult result) => string.Equals(result.Engine, EngineCatalog.Fixture, StringComparison.Ordinal);
}
