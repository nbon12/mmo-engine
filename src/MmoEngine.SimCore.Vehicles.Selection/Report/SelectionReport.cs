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

/// <summary>
/// A candidate's or fixture's server benchmarks, the report's <c>server</c> (contracts/selection-report.md, Fields and
/// Measurements; FR-023; tasks.md T106): <c>label: "measurement"</c> and one benchmark per vehicle count of
/// <see cref="Counts"/>; Bepu's carries its <see cref="VectorPin"/>, every other's none. A candidate whose benchmarks did
/// not run has a null <c>server</c>, never one of these, beside its <c>serverReason</c>
/// (<c>CandidateResult.ServerReason</c>).
/// </summary>
/// <param name="VehicleCounts">One benchmark per vehicle count, in count order.</param>
/// <param name="VectorPin">Bepu's vector pin (research R8); null for every other candidate and the fixtures.</param>
public sealed record ServerMeasurement(IReadOnlyList<ServerBenchmark> VehicleCounts, string? VectorPin)
{
    /// <summary>The <c>label</c> every server measurement carries.</summary>
    public const string Label = "measurement";

    /// <summary>The vehicle counts the server benchmarks run (FR-023): 1, 16, 64 and 256.</summary>
    public static IReadOnlyList<int> Counts { get; } = [1, 16, 64, 256];
}

/// <summary>One server benchmark (a <c>server.vehicleCounts[]</c> item): its vehicle count, a world step's and a vehicle step's time.</summary>
public sealed record ServerBenchmark(int Vehicles, StepTime WorldStep, StepTime VehicleStep);

/// <summary>A step's mean and p99 in nanoseconds (<c>worldStep</c>, <c>vehicleStep</c>: <c>{meanNs, p99Ns}</c>).</summary>
public readonly record struct StepTime(double MeanNs, double P99Ns);

/// <summary>
/// One mode's browser measurement, a <c>browser[]</c> entry (contracts/selection-report.md, Fields and Measurements;
/// FR-024; tasks.md T106): a produced mode's <see cref="Download"/>, <see cref="Startup"/> over
/// <see cref="ColdStarts"/> cold starts and <see cref="StepCosts"/>, one per runtime of <see cref="Runtimes"/> and vehicle
/// count of <see cref="Counts"/>; or an unmeasured mode (<see cref="Unmeasured"/>), <c>produced</c> false with its
/// <see cref="Reason"/>, no download, no startup and no step cost.
/// </summary>
/// <param name="Mode">The build mode.</param>
/// <param name="Produced">Whether the mode was measured.</param>
/// <param name="Reason">Why an unmeasured mode was not measured; null for a produced one.</param>
/// <param name="Download">A produced mode's download added; null for an unmeasured one.</param>
/// <param name="Startup">A produced mode's startup; null for an unmeasured one.</param>
/// <param name="StepCosts">A produced mode's <c>stepCost[]</c>, in runtime and then vehicle-count order; empty for an unmeasured one.</param>
public sealed record BrowserMeasurement(string Mode, bool Produced, string? Reason, DownloadSize? Download, StartupTime? Startup, IReadOnlyList<StepCost> StepCosts)
{
    /// <summary>The cold starts a produced mode's startup is measured over.</summary>
    public const int ColdStarts = 10;

    /// <summary>The runtimes a produced mode's step cost is measured in, in the report's order.</summary>
    public static IReadOnlyList<string> Runtimes { get; } = ["chromium-worker", "node"];

    /// <summary>The vehicle counts a produced mode's step cost is measured at (FR-024): 1, 16 and 64.</summary>
    public static IReadOnlyList<int> Counts { get; } = [1, 16, 64];

    /// <summary><paramref name="mode"/> unmeasured with <paramref name="reason"/> (FR-024: named with its reason).</summary>
    public static BrowserMeasurement Unmeasured(string mode, string reason) => new(mode, false, reason, null, null, []);
}

/// <summary>A produced mode's download added, in bytes: raw, Brotli and gzip (<c>download</c>).</summary>
public sealed record DownloadSize(long RawBytes, long BrotliBytes, long GzipBytes);

/// <summary>A produced mode's startup (<c>startup</c>): its cold starts and the median and p90 of their total, in milliseconds.</summary>
public sealed record StartupTime(int ColdStarts, decimal MedianMs, decimal P90Ms);

/// <summary>
/// One step cost of a produced mode (a <c>stepCost[]</c> item): its runtime, its vehicle count, and the mean and p99 of a
/// step in microseconds, which the report writes with three decimals.
/// </summary>
public sealed record StepCost(string Runtime, int Vehicles, decimal MeanMicros, decimal P99Micros);
