using MmoEngine.SimCore.Vehicles.Selection.FitCheck;
using MmoEngine.SimCore.Vehicles.Selection.License;
using MmoEngine.SimCore.Vehicles.Selection.Locks;
using MmoEngine.SimCore.Vehicles.Selection.Report;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Server.Checks;

namespace MmoEngine.SimCore.Vehicles.Selection.Orchestration;

/// <summary>
/// One candidate of a selection run (contracts/selection-report.md#how-the-report-is-produced): its name in the report
/// (<c>candidate</c>), its <c>--engine</c> name and, for the fixture only, its <c>--fault</c> (null for the pin file's
/// own <c>fault</c>).
/// </summary>
public sealed record SelectionCandidate(string Name, string Engine, string? Fault = null);

/// <summary>
/// A server-side phase that could not give its result (contracts/vehicles-cli.md#vehicles-select-run: "a crash or
/// timeout is that phase's reason, never the run's"): the phase, the build it ran (<c>server</c>) and why, with no
/// absolute path and no clock time. <see cref="StatusTable"/> makes it the build's <c>BuildNotRun</c> reason, so the
/// candidate is NotBuilt in every mode rather than judged on checks that did not run.
/// </summary>
public sealed record PhaseFailure(string Phase, string Build, string Reason);

/// <summary>
/// The zero-allocation evidence of a candidate (contracts/selection-report.md, <c>allocation</c>, phase 6):
/// <see cref="BytesPer1000Steps"/>, or null with the <see cref="Reason"/> it was not measured.
/// </summary>
public sealed record AllocationEvidence(long? BytesPer1000Steps, string? Reason);

/// <summary>A build outcome's kind (contracts/selection-report.md#build-outcome-files; the report's <c>builds[].outcome</c>).</summary>
public enum BuildOutcomeKind
{
    /// <summary>The build finished within its bound, with the pinned identity.</summary>
    Built,

    /// <summary>The build failed, at its <see cref="BuildOutcome.Step"/> (<c>fingerprint</c> for an artifact of another identity).</summary>
    BuildFailed,

    /// <summary>The build ran past its 15-minute bound.</summary>
    BuildTimedOut,

    /// <summary>The build did not run, with its <see cref="BuildOutcome.Reason"/>.</summary>
    BuildNotRun,
}

/// <summary>
/// One build outcome of a candidate (the report's <c>builds[]</c>; contracts/selection-report.md#build-outcome-files):
/// <see cref="Build"/>, the name a reason gives it (<c>server</c>, <c>browser-module</c>, <c>browser-host &lt;mode&gt;</c>),
/// its <see cref="Target"/> (<c>server</c>, <c>browser-module</c>, <c>evidence-threaded</c> or <c>browser-host</c>), its
/// <see cref="Mode"/> (null for a build every mode uses, so its condition holds in every mode), the outcome, the failing
/// step and last lines of a failed or timed-out build, its wall time and, for a build that did not run, why.
/// </summary>
public sealed record BuildOutcome
{
    /// <summary>The build's name in a reason.</summary>
    public required string Build { get; init; }

    /// <summary>The build's target.</summary>
    public required string Target { get; init; }

    /// <summary>The build's mode, or null for a build every mode uses.</summary>
    public string? Mode { get; init; }

    /// <summary>The outcome.</summary>
    public required BuildOutcomeKind Outcome { get; init; }

    /// <summary>The failing step of a failed or timed-out build.</summary>
    public string? Step { get; init; }

    /// <summary>The last lines of a failed or timed-out build's output, at most 50.</summary>
    public IReadOnlyList<string> LastLines { get; init; } = [];

    /// <summary>The build's wall time in seconds; null for a build that did not run.</summary>
    public double? Seconds { get; init; }

    /// <summary>Why a build did not run.</summary>
    public string? Reason { get; init; }
}

/// <summary>A mode the toolchain did not produce: FR-037's <c>ModeNotProduced</c> <c>{build, reason}</c> in <see cref="Mode"/>.</summary>
public sealed record UnproducedMode(string Mode, string Build, string Reason);

/// <summary>A required build's result in one mode (FR-018; data-model.md, Per-build result).</summary>
public enum PerBuildResult
{
    /// <summary>Every stream compared on the build matched the server's.</summary>
    Match,

    /// <summary>A stream's records, or a reloaded run's, differed from the server's.</summary>
    Diverged,

    /// <summary>The build did not run, with its reason.</summary>
    NotRun,
}

/// <summary>The streams compared on a build (SC-001): the named and the generated ones; both 0 for a build that did not run.</summary>
public readonly record struct StreamCounts(int Named, int Generated);

/// <summary>A build's first record divergence: <c>RecordDiverged</c>'s stream, first divergent step and differing fields.</summary>
public sealed record RecordDivergence(string Stream, uint Step, IReadOnlyList<string> Fields);

/// <summary>A reloaded build's first divergence: <c>ResetDiverged</c>'s stream, restart step and first differing step.</summary>
public sealed record ResetDivergence(string Stream, uint RestartStep, uint FirstDifferingStep);

/// <summary>
/// The agreement phase's result for one required build of one mode (contracts/selection-report.md, <c>statuses[].builds</c>):
/// <see cref="Result"/>, the streams compared on it, a <c>NotRun</c>'s reason and a <c>Diverged</c> build's first divergence.
/// </summary>
public sealed record BuildResult
{
    /// <summary>The build mode.</summary>
    public required string Mode { get; init; }

    /// <summary>The required build's name.</summary>
    public required string Build { get; init; }

    /// <summary>Match, Diverged or NotRun.</summary>
    public required PerBuildResult Result { get; init; }

    /// <summary>Why a <c>NotRun</c> build did not run.</summary>
    public string? Reason { get; init; }

    /// <summary>The streams compared on the build.</summary>
    public StreamCounts Streams { get; init; }

    /// <summary>A <c>Diverged</c> build's first divergence, which gives <c>RecordDiverged</c> in its mode.</summary>
    public RecordDivergence? Divergence { get; init; }
}

/// <summary>
/// The browser reset result of one required build of one mode (US2 scenario 4; contracts/selection-report.md,
/// <c>statuses[].reset</c>): the build reloaded with the server's states and stepped on.
/// </summary>
public sealed record ResetResult
{
    /// <summary>The build mode.</summary>
    public required string Mode { get; init; }

    /// <summary>The required build's name.</summary>
    public required string Build { get; init; }

    /// <summary>Match, Diverged or NotRun.</summary>
    public required PerBuildResult Result { get; init; }

    /// <summary>Why a <c>NotRun</c> build did not run.</summary>
    public string? Reason { get; init; }

    /// <summary>A <c>Diverged</c> build's first divergence, which gives <c>ResetDiverged</c> in its mode.</summary>
    public ResetDivergence? Divergence { get; init; }
}

/// <summary>
/// FR-027's parallel-phase evidence of a candidate or fixture (contracts/selection-report.md, <c>parallelEvidence</c>):
/// whether its pinned release documents thread-count independence, with the citation, whether the evidence run was
/// made, and when made the thread counts and whether the hashes were the same, else why it was not made.
/// </summary>
public sealed record ParallelEvidence(bool Documented, string? Citation, bool Made, IReadOnlyList<int>? Threads, bool? SameHashes, string? Reason);

/// <summary>A candidate's identity in the report: its engine, and its pin file's release and fingerprint (null with no pin file).</summary>
public sealed record CandidateIdentity(string Engine, string? Release, string? Fingerprint);

/// <summary>
/// What a selection run found for one candidate (contracts/selection-report.md, a <c>candidates[]</c> entry): its
/// <see cref="Checks"/>, one per US1 scenario 1 to 12 in scenario order (the report's <c>checks[]</c>; US1.12 from the
/// lock test), the checks its server-checks phase ran beyond them (<see cref="AdditionalChecks"/>, the generated
/// streams' coverage from tasks.md T092), its lock test's count, its allocation evidence, the server-side phases
/// that crashed or timed out, its fit check's failed criteria, its build outcomes, its unproduced modes, its license
/// result per target, its agreement and reset results per mode and required build, its divergence results, the phases
/// the run skipped because an earlier status decided every mode, and its server and browser measurements, which no
/// status reads.
/// <see cref="StatusTable.Decide"/> turns it into a status per mode.
/// </summary>
public sealed record CandidateResult
{
    /// <summary>The candidate's name in the report.</summary>
    public required string Candidate { get; init; }

    /// <summary>The candidate's engine.</summary>
    public required string Engine { get; init; }

    /// <summary>The candidate's <c>--fault</c>, or null.</summary>
    public string? Fault { get; init; }

    /// <summary>The candidate's identity from its pin file, or null when the run did not read it.</summary>
    public CandidateIdentity? Identity { get; init; }

    /// <summary>One result per US1 scenario 1 to 12, in scenario order; a check that did not run is <c>NotRun</c> with its reason.</summary>
    public required IReadOnlyList<CheckResult> Checks { get; init; }

    /// <summary>The server-checks phase's results beyond US1 scenarios 1 to 11, in its order (the coverage check, tasks.md T092).</summary>
    public IReadOnlyList<CheckResult> AdditionalChecks { get; init; } = [];

    /// <summary>The lock test's counted window, when it ran to its count.</summary>
    public LockCountResult? Lock { get; init; }

    /// <summary>The zero-allocation evidence, or why there is none.</summary>
    public AllocationEvidence? Allocation { get; init; }

    /// <summary>The server-side phases that crashed or timed out, in phase order.</summary>
    public IReadOnlyList<PhaseFailure> PhaseFailures { get; init; } = [];

    /// <summary>Rapier's fit-check criteria that failed, in evaluation order (c, b, d, f, a, e); each a <c>FitCheckFailed</c> reason in every mode.</summary>
    public IReadOnlyList<string> FailedCriteria { get; init; } = [];

    /// <summary>
    /// Rapier's fit check (the report's <c>fitCheck</c>, phase 1): the input's verdicts when phase 1 ran, or every criterion
    /// not evaluated with why phase 1 did not run; null for every other candidate (tasks.md T119).
    /// </summary>
    public FitCheckResult? FitCheck { get; init; }

    /// <summary>
    /// Phase 2's build outcomes (the report's <c>builds[]</c>); empty when phase 2 did not run for the entry, as for a Rapier
    /// whose fit check failed or did not run (contracts/selection-report.md, Fields: <c>builds[]</c>).
    /// </summary>
    public IReadOnlyList<BuildOutcome> Builds { get; init; } = [];

    /// <summary>The modes the toolchain did not produce; each a <c>ModeNotProduced</c> reason in its mode.</summary>
    public IReadOnlyList<UnproducedMode> UnproducedModes { get; init; } = [];

    /// <summary>The license result per target (<c>server</c>, <c>browser</c>); a target with no result adds nothing.</summary>
    public IReadOnlyDictionary<string, LicenseResult> License { get; init; } = new Dictionary<string, LicenseResult>(StringComparer.Ordinal);

    /// <summary>The agreement phase's result per mode and required build.</summary>
    public IReadOnlyList<BuildResult> Agreement { get; init; } = [];

    /// <summary>The browser reset results per mode and required build.</summary>
    public IReadOnlyList<ResetResult> Reset { get; init; } = [];

    /// <summary>
    /// The windowed runs' divergence results (phase 8, US5; the report's <c>divergence[]</c>), in mode, required-build and
    /// stream order: one per mode, required build that ran and stream it compared, none for a mode whose
    /// <c>vehicles divergence</c> child failed; no status reads them, the decision rule's NonExact branch does.
    /// </summary>
    public IReadOnlyList<DivergenceResult> Divergence { get; init; } = [];

    /// <summary>The phases the run skipped because an earlier status decided every mode.</summary>
    public SelectionPhases SkippedPhases { get; init; }

    /// <summary>The server benchmarks (FR-023; the report's <c>server</c>), or null when they did not run.</summary>
    public ServerMeasurement? Server { get; init; }

    /// <summary>
    /// Why the server benchmarks did not run (FR-024: a candidate that could not be measured is named with the reason; the
    /// report's <c>serverReason</c>), read only while <see cref="Server"/> is null; the report writes a null server with no
    /// reason with the reason that the measurement phase gave no server result.
    /// </summary>
    public string? ServerReason { get; init; }

    /// <summary>
    /// The browser measurements (FR-024; the report's <c>browser[]</c>), at most one per mode; the report writes a mode
    /// with none as unmeasured, with the reason that the measurement phase gave no result for it.
    /// </summary>
    public IReadOnlyList<BrowserMeasurement> Browser { get; init; } = [];

    /// <summary>FR-027's parallel-phase evidence, or null when the run did not record it.</summary>
    public ParallelEvidence? ParallelEvidence { get; init; }

    /// <summary>Bepu's vector pin with its server-wide effect (research R8); null for every other candidate.</summary>
    public string? VectorPin { get; init; }
}

/// <summary>A status input's result (the report's <c>fixtureInputs[]</c>): the input's name and the fixture engine's result on it.</summary>
public sealed record FixtureInputResult(string Input, CandidateResult Result);

/// <summary>
/// A selection run's outcome: <see cref="ExitCode"/> (FR-037: 0 whenever every candidate has a status in every mode, 1
/// when its report fails validation, 2 when the run cannot start), one <see cref="CandidateResult"/> per candidate, in
/// the run's order, the <see cref="Report"/> the run made (null when it did not start) and its <see cref="Plan"/>.
/// </summary>
public sealed record SelectionRunResult(int ExitCode, IReadOnlyList<CandidateResult> Candidates)
{
    /// <summary>The report the run made, whether or not it was written; null for a run that did not start.</summary>
    public SelectionReport? Report { get; init; }

    /// <summary>
    /// The orchestrator's schedule, one entry per candidate in the run's order, made once phase 1 has run and before
    /// phase 2 (tasks.md T119); empty for a run that did not start.
    /// </summary>
    public IReadOnlyList<CandidatePlan> Plan { get; init; } = [];
}

/// <summary>
/// One candidate's schedule (contracts/selection-report.md#fit-check; tasks.md T119): the phases planned for it, the US1
/// scenarios its server-side phases run (the report's <c>checks[]</c> scenarios), the agreement checks (every mode's
/// required builds) and the measurements. A phase the candidate later skips, because an earlier status decides every mode
/// or the phase is not built yet in this slice, goes to its <see cref="CandidateResult.SkippedPhases"/> and stays here; a
/// Rapier whose fit check failed plans <see cref="SelectionPhases.FitCheck"/> alone, and one whose phase 1 did not run
/// the run's <see cref="SelectionPhases.FitCheck"/> and <see cref="SelectionPhases.License"/>, with empty lists.
/// </summary>
public sealed record CandidatePlan(
    string Candidate,
    SelectionPhases Phases,
    IReadOnlyList<string> Scenarios,
    IReadOnlyList<PlannedBuild> Agreement,
    IReadOnlyList<PlannedMeasurement> Measurements);

/// <summary>A planned agreement check: a required build of a mode (FR-018).</summary>
public sealed record PlannedBuild(string Mode, string Build);

/// <summary>
/// A planned measurement: <see cref="Measurement"/> <c>server</c> (FR-023, at <see cref="Vehicles"/>, no mode or runtime),
/// or, per mode, <c>download</c> and <c>startup</c> (no runtime or vehicles) and <c>stepCost</c> in a
/// <see cref="Runtime"/> (<c>node</c> or <c>chromium-worker</c>) at <see cref="Vehicles"/> (FR-024).
/// </summary>
public sealed record PlannedMeasurement(string Measurement, string? Mode, string? Runtime, int? Vehicles);
