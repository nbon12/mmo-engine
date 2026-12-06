using System.Collections;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Vehicles.Fixture;
using MmoEngine.SimCore.Vehicles.Selection.Allocation;
using MmoEngine.SimCore.Vehicles.Selection.Config;
using MmoEngine.SimCore.Vehicles.Selection.FitCheck;
using MmoEngine.SimCore.Vehicles.Selection.License;
using MmoEngine.SimCore.Vehicles.Selection.Locks;
using MmoEngine.SimCore.Vehicles.Selection.Report;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Server.Checks;

namespace MmoEngine.SimCore.Vehicles.Selection.Orchestration;

/// <summary>
/// The phases of a selection run (contracts/selection-report.md#how-the-report-is-produced), as flags.
/// <see cref="ServerSide"/> is exactly phases 4 to 6, the server checks, the lock test and the allocation evidence.
/// </summary>
[Flags]
public enum SelectionPhases
{
    /// <summary>No phase.</summary>
    None = 0,

    /// <summary>Phase 1, Rapier's fit check (tasks.md T119).</summary>
    FitCheck = 1 << 0,

    /// <summary>Phase 2, the build outcomes (tasks.md T095).</summary>
    BuildOutcomes = 1 << 1,

    /// <summary>Phase 3, the license scan (tasks.md T095).</summary>
    License = 1 << 2,

    /// <summary>Phase 4, the server checks: US1 scenarios 1 to 11 in a child process per candidate.</summary>
    ServerChecks = 1 << 3,

    /// <summary>Phase 5, the lock test: US1 scenario 12, <c>simcore vehicles lockcount</c> in a child process.</summary>
    LockTest = 1 << 4,

    /// <summary>Phase 6, the zero-allocation evidence: <c>simcore vehicles allocation</c> in a child process (tasks.md T105).</summary>
    AllocationEvidence = 1 << 5,

    /// <summary>Phase 7, agreement per mode (tasks.md T095).</summary>
    Agreement = 1 << 6,

    /// <summary>Phase 8, the windowed runs and divergence (US5).</summary>
    Windowed = 1 << 7,

    /// <summary>Phase 9, the measurements (US4).</summary>
    Measurements = 1 << 8,

    /// <summary>Phase 10, the parallel-phase evidence (FR-027).</summary>
    ParallelEvidence = 1 << 9,

    /// <summary>Phases 4 to 6.</summary>
    ServerSide = ServerChecks | LockTest | AllocationEvidence,

    /// <summary>Every phase.</summary>
    All = FitCheck | BuildOutcomes | License | ServerSide | Agreement | Windowed | Measurements | ParallelEvidence,
}

/// <summary>
/// A selection run's inputs (contracts/vehicles-cli.md#vehicles-select-run): the repository whose committed pin
/// files, configurations, content and streams it reads and in which its children run; <c>--work</c>, absent or empty,
/// under which each candidate's files go in <c>&lt;work&gt;/&lt;candidate&gt;/</c>; the runner class (the report's
/// <c>runnerClass</c>, from <c>MMO_RUNNER_CLASS</c>); the candidates; and the phases to run.
/// </summary>
public sealed class SelectionRunOptions
{
    /// <summary>The fixture pair's perturbed candidate's name.</summary>
    public const string FixturePerturbed = "fixture-perturbed";

    /// <summary>The repository the run reads and its children run in.</summary>
    public required string RepositoryRoot { get; init; }

    /// <summary><c>--work</c>: a directory that does not exist or is empty.</summary>
    public required string WorkDirectory { get; init; }

    /// <summary>The report's <c>runnerClass</c>; the run refuses to start without one.</summary>
    public required string RunnerClass { get; init; }

    /// <summary>The candidates, in the run's order; by default <c>bepu</c>, <c>jolt</c>, <c>rapier</c> and the fixture pair.</summary>
    public IReadOnlyList<SelectionCandidate> Candidates { get; init; } = DefaultCandidates;

    /// <summary>
    /// <c>--engines</c>: the unpacked <c>vehicle-engines</c> artifact, <c>&lt;engine&gt;/outcomes.json</c> per native engine and
    /// <c>&lt;engine&gt;/server/</c>; null reads no native build outcome.
    /// </summary>
    public string? EnginesDirectory { get; init; }

    /// <summary><c>--publish</c>: <c>&lt;Host&gt;/&lt;mode&gt;/outcome.json</c> and publish output per host and mode; null reads none.</summary>
    public string? PublishDirectory { get; init; }

    /// <summary>
    /// <c>--status-inputs</c>: the folder of status inputs the fixture engine runs once each, in the candidates' pool
    /// (<see cref="MaxParallelCandidates"/>) and reported after the fixture pair; null runs no status input (the command
    /// passes <c>simcore/vehicles/fixtures/statuses</c> by default).
    /// </summary>
    public string? StatusInputs { get; init; }

    /// <summary>
    /// <c>--out</c>: where the report is written; the run then validates it and exits 1 when it fails. Null writes no report
    /// and validates nothing.
    /// </summary>
    public string? ReportPath { get; init; }

    /// <summary>
    /// The agreement phase's runner; null uses <see cref="ChildProcessAgreementRunner"/> through the run's launcher, so each
    /// candidate's builds run in a child process with the candidate's environment (Bepu's vector pin).
    /// </summary>
    public IAgreementRunner? AgreementRunner { get; init; }

    /// <summary>The phases to run; every phase by default.</summary>
    public SelectionPhases Phases { get; init; } = SelectionPhases.All;

    /// <summary>
    /// The fit-check input phase 1 reads for the candidate whose engine is <c>rapier</c>
    /// (contracts/selection-report.md#fit-check): a file of <c>{"order", "criteria", "license"}</c>, opened read-only, in
    /// process, a committed fixture of <c>simcore/vehicles/fixtures/fitcheck/</c> in tests. Null gives phase 1 nothing to
    /// read, so it does not run: Rapier's <c>fitCheck</c> is every criterion not evaluated with that reason, each a
    /// <c>FitCheckFailed</c> reason, so Rapier is NotTested in every mode with criterion c as the status's, its
    /// <c>license</c> phase 3's scan and no other phase run for it (FR-030; tasks.md T119; T175's <c>vehicles fitcheck</c>
    /// writes the input).
    /// </summary>
    public string? FitCheckInput { get; init; }

    /// <summary>
    /// How many candidates and status inputs run at once, one pool for both; 2 by default. Each phase's children are
    /// separate processes with their own environments and files, each candidate and input has its own work folder, no
    /// input reads a result of the fixture pair, and no server-side phase is a timing measurement, so running two at once
    /// changes no result; on 4 cores it takes a two-candidate run of the fixture from 81 s to 53 s. An input may so start
    /// before the fixture pair has finished; the lines and the report list the inputs after every candidate.
    /// </summary>
    public int MaxParallelCandidates { get; init; } = 2;

    /// <summary><c>bepu</c>, <c>jolt</c>, <c>rapier</c>, <c>fixture</c> and <c>fixture-perturbed</c> (the fixture with <c>browser-perturb-step-15</c>).</summary>
    public static IReadOnlyList<SelectionCandidate> DefaultCandidates { get; } =
    [
        new(EngineCatalog.Bepu, EngineCatalog.Bepu),
        new(EngineCatalog.Jolt, EngineCatalog.Jolt),
        new(EngineCatalog.Rapier, EngineCatalog.Rapier),
        new(EngineCatalog.Fixture, EngineCatalog.Fixture),
        new(FixturePerturbed, EngineCatalog.Fixture, FaultCodes.Code(FaultCode.BrowserPerturbStep15)),
    ];
}

/// <summary>
/// The selection run (specs/016-vehicle-physics-selection/contracts/selection-report.md#how-the-report-is-produced;
/// contracts/vehicles-cli.md#vehicles-select-run; FR-021, FR-037): the phases for each candidate, each server-side phase
/// in a child process with the candidate's environment and a timeout, and the status per candidate and mode.
/// </summary>
/// <remarks>
/// <para>
/// The server-side phases (tasks.md T078), for each candidate under <c>&lt;work&gt;/&lt;candidate&gt;/</c>, up to
/// <see cref="SelectionRunOptions.MaxParallelCandidates"/> candidates at once, each candidate's phases in order:
/// </para>
/// <list type="number">
/// <item><b>Server checks</b> (phase 4): <c>simcore vehicles checks --engine &lt;engine&gt; --json
/// &lt;work&gt;/&lt;candidate&gt;/checks.json</c> with its <c>--fault</c>, US1 scenarios 1 to 11 each on a fresh engine
/// instance (scenario 9 on one instance reloaded, scenario 8 by two more child processes), on the repository's vehicle
/// content and selection configuration (the command's defaults, the child running in the repository); the results are
/// read from the JSON file. The streams are the engine's committed ones (the command's default <c>--streams</c>), except
/// for a fixture candidate whose fault changes its identity: its streams are first recorded into
/// <c>&lt;work&gt;/&lt;candidate&gt;/streams</c> with <c>simcore streams record --engine fixture --fault &lt;code&gt; --all</c>,
/// as a model-fault status input's are, since the committed streams carry the unfaulted identity and would not be
/// comparable, and the checks read them with <c>--streams</c>. A record that stops at a step fault (exit 1 with its
/// <c>streams record: &lt;stream&gt;: step &lt;n&gt; faulted: &lt;code&gt; at &lt;path&gt;</c> line) is FR-037's
/// <c>StepFaulted</c> <c>{stream, step, fault}</c> for every check that steps that stream, the others <c>NotRun</c>, so the
/// candidate is Failed as a step fault in the checks makes it, not NotBuilt; any other record exit is the phase's
/// failure.</item>
/// <item><b>Lock test</b> (phase 5): <c>simcore vehicles lockcount --engine &lt;engine&gt;</c> with its <c>--fault</c>, read
/// into US1 scenario 12's check (stream <c>steady-8</c>, measured <c>lockCalls</c>, bound <c>maxLockCalls</c> 0): a pass
/// with no lock call, <c>TakesLock</c> naming the first counted site with one, or <c>StepFaulted</c> when a step of the
/// source faulted.</item>
/// <item><b>Allocation evidence</b> (phase 6): <c>simcore vehicles allocation --engine &lt;engine&gt;</c> with its
/// <c>--fault</c>, the managed bytes of one window of 1,000 steps of <c>steady-8</c> at 30 Hz after 300 warm-up steps on
/// the engine's server build, read into <c>allocation.bytesPer1000Steps</c>. It is evidence, not a status (FR-025, FR-037
/// has no allocation row; the gate is the vehicles test project's zero-allocation test), so a step fault, or a child
/// that exits otherwise than 0 or 1, cannot be read or runs past <see cref="AllocationEvidenceTimeout"/>, is the
/// evidence's null with its reason, <c>allocation evidence: &lt;what happened&gt;</c>, and never a
/// <see cref="PhaseFailure"/> (tasks.md T105).</item>
/// </list>
/// <para>
/// Every child runs in the repository with the candidate's environment: the run's own, with
/// <c>DOTNET_PreferredVectorBitWidth=128</c> added for Bepu (its vector pin, FR-001, research R8) and removed for every
/// other candidate, so no other candidate's process carries the variable. The run's own environment is never changed.
/// A child of the server checks or the lock test that exits otherwise than its command's verdict codes, whose output
/// cannot be read, or that runs past its phase's timeout is that phase's <see cref="PhaseFailure"/>, and its checks are
/// <c>NotRun</c> with that reason; the run goes on with the next phase and candidate (FR-021). Output names no absolute path and no clock time: every string the
/// run copies from an outcome file, a child or an exception is written as <see cref="ReportText.Scrub"/> writes it, the
/// work directory, <c>--engines</c>, <c>--publish</c>, <c>--status-inputs</c>, NuGet's packages folder and the
/// repository by name (<c>&lt;work&gt;</c>, …, <c>&lt;repository&gt;</c>) and any other path or time masked, and the
/// children's Serilog lines are left out.
/// </para>
/// <para>
/// After every candidate and status input, the run writes one line per candidate and mode, <c>&lt;candidate&gt;
/// &lt;mode&gt;: &lt;status&gt; &lt;first reason&gt;</c> (the first reason as its code and its details' JSON, nothing for a
/// Qualified status), then one <c>input &lt;input&gt; &lt;mode&gt;: …</c> line per status input and mode, then
/// <c>selection: &lt;n&gt; candidates, &lt;m&gt; status inputs, report &lt;path or none&gt;</c>. With a report path it writes the
/// report atomically, validates it, prints its <c>path: problem</c> lines and exits 1 when it fails; otherwise it exits 0:
/// every candidate has a status in every mode (FR-037). It exits 2, with a <c>vehicles select run: </c> line on stderr and
/// nothing run, when it cannot start: no runner class, a work directory that is not empty, an <c>--engines</c>,
/// <c>--publish</c> or <c>--status-inputs</c> that does not exist, a candidate named twice, an unknown engine, a fault on
/// another engine than the fixture or outside its fault table, a status input the fault table does not name or whose
/// mutation is refused, or inputs the fingerprint or the license phase cannot read. The build-outcome, license,
/// agreement and divergence phases and the status inputs are <c>SelectionRun.Phases.cs</c>'s (tasks.md T095, T113).
/// </para>
/// </remarks>
public static partial class SelectionRun
{
    /// <summary>The server checks phase's name.</summary>
    public const string ServerChecksPhase = "server checks";

    /// <summary>The lock test phase's name.</summary>
    public const string LockTestPhase = "lock test";

    /// <summary>The build every server-side phase runs.</summary>
    public const string ServerBuild = "server";

    /// <summary>US1 scenario 12, the lock test's check.</summary>
    public const string LockScenario = "US1.12";

    /// <summary>How long recording a faulted fixture's streams may take.</summary>
    public static readonly TimeSpan RecordTimeout = TimeSpan.FromMinutes(15);

    /// <summary>How long a candidate's server checks may take.</summary>
    public static readonly TimeSpan ServerChecksTimeout = TimeSpan.FromMinutes(45);

    /// <summary>How long a candidate's lock test may take.</summary>
    public static readonly TimeSpan LockTestTimeout = TimeSpan.FromMinutes(15);

    /// <summary>The allocation evidence phase's name.</summary>
    public const string AllocationEvidencePhase = "allocation evidence";

    /// <summary>How long a candidate's allocation evidence run may take.</summary>
    public static readonly TimeSpan AllocationEvidenceTimeout = TimeSpan.FromMinutes(15);

    /// <summary>The parallel-phase evidence's reason until tasks.md T183a adds the run (FR-027).</summary>
    public const string ParallelEvidenceNotBuilt = "the parallel-phase evidence run is not built yet";

    /// <summary>
    /// The <c>serverReason</c> of the null <c>server</c> and every mode's <c>browser[]</c> reason until tasks.md T170 adds
    /// the measurement phase (phase 9, FR-023, FR-024); a candidate whose earlier phases, 2 to 7, decide every mode has the
    /// skip as its reason instead.
    /// </summary>
    public const string MeasurementsNotBuilt = "the measurement phase is not built yet";

    /// <summary>The agreement phase's name, on its children.</summary>
    public const string AgreementPhaseName = "agreement";

    /// <summary>The build target of a host publish (<c>builds[].target</c>).</summary>
    public const string BrowserHostTarget = "browser-host";

    /// <summary>The folder under <c>--work</c> that holds the status inputs' folders.</summary>
    public const string InputsFolder = "inputs";

    /// <summary>How long <c>agreement prepare</c> and <c>agreement compare</c> may each take for one candidate.</summary>
    public static readonly TimeSpan AgreementTimeout = TimeSpan.FromMinutes(30);

    /// <summary>The server-wide effect of Bepu's vector pin (research R8), after the pin itself.</summary>
    private const string VectorPinEffect = ": every vector in the server process is 128 bits wide, the core's and every other library's included (research R8)";

    /// <summary>Rapier's documented thread-count independence, as research R27 records it.</summary>
    private const string RapierParallelCitation = "research.md R27: Rapier documents bitwise-identical results for any thread-pool size with enhanced-determinism and parallel";

    private const string Name = "vehicles select run";

    /// <summary>The checks phase 4 gives, US1 scenarios 1 to 11, then the lock test's.</summary>
    private static readonly string[] Scenarios = [.. VehicleChecks.Scenarios, LockScenario];

    /// <summary>
    /// Runs <paramref name="options"/>' phases for every candidate and status input through <paramref name="launcher"/> and
    /// returns each candidate's result and the report, writing the run's lines to <paramref name="stdout"/> and its
    /// refusals to <paramref name="stderr"/>.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static SelectionRunResult Run(SelectionRunOptions options, IChildProcessLauncher launcher, TextWriter stdout, TextWriter stderr)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(launcher);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        if (Refusal(options) is { } refusal)
        {
            stderr.Write($"{Name}: {refusal}\n");
            return new SelectionRunResult(2, []);
        }

        var root = Path.GetFullPath(options.RepositoryRoot);

        // Before the first phase: the report's fingerprint, the identities, the license inputs and the status inputs.
        InputFingerprint fingerprint;
        decimal tieBand;
        StatusInput[] inputs;
        LicenseInputs? licenseInputs = null;
        FitCheckFile? fitCheckFile = null;
        try
        {
            fingerprint = InputFingerprint.Compute(root);
            tieBand = TieBand(root);
            inputs = options.StatusInputs is null ? [] : StatusInputs.Load(options.StatusInputs, root);
            if ((options.Phases & SelectionPhases.License) != 0)
            {
                licenseInputs = LicenseInputs.Load(root);
            }

            if ((options.Phases & SelectionPhases.FitCheck) != 0 && options.FitCheckInput is { } fitCheckInput && options.Candidates.Any(IsRapier))
            {
                fitCheckFile = FitCheckFile.Read(fitCheckInput);
            }
        }
        catch (InvalidDataException ex)
        {
            stderr.Write($"{Name}: {ex.Message}\n");
            return new SelectionRunResult(2, []);
        }

        var context = new RunContext(
            root,
            Path.GetFullPath(options.WorkDirectory),
            options.Phases,
            launcher,
            RunEnvironment(),
            options.EnginesDirectory is null ? null : Path.GetFullPath(options.EnginesDirectory),
            options.PublishDirectory is null ? null : Path.GetFullPath(options.PublishDirectory),
            options.StatusInputs is null ? null : Path.GetFullPath(options.StatusInputs),
            options.AgreementRunner ?? new ChildProcessAgreementRunner(launcher),
            EngineFingerprints(root),
            licenseInputs);
        Directory.CreateDirectory(context.Work);

        // Phase 1, in process and first: Rapier's fit check, from which the plan is made before phase 2.
        var fitChecks = options.Candidates.Select(candidate => FitCheckPhase(candidate, options.Phases, fitCheckFile)).ToArray();
        CandidatePlan[] plan = [.. options.Candidates.Select((candidate, i) => PlanOf(candidate, options.Phases, fitChecks[i]))];

        var units = new List<RunUnit>();
        units.AddRange(options.Candidates.Select((candidate, i) => new RunUnit(candidate, Path.Combine(context.Work, candidate.Name), null, fitChecks[i])));
        units.AddRange(inputs.Where(input => !input.Skipped).Select(input => new RunUnit(
            new SelectionCandidate(input.Name, EngineCatalog.Fixture, input.Fault),
            Path.Combine(context.Work, InputsFolder, input.Name),
            input,
            null)));
        var results = new CandidateResult[units.Count];
        Parallel.For(
            0,
            results.Length,
            new ParallelOptions { MaxDegreeOfParallelism = System.Math.Max(1, options.MaxParallelCandidates) },
            i => results[i] = RunCandidate(units[i], context));

        var candidates = results.Take(options.Candidates.Count).ToArray();
        var inputResults = units.Skip(options.Candidates.Count)
            .Select((unit, i) => new FixtureInputResult(unit.Input!.Name, results[options.Candidates.Count + i]))
            .ToArray();
        foreach (var result in candidates)
        {
            WriteStatusLines(stdout, result.Candidate, result);
        }

        foreach (var input in inputResults)
        {
            WriteStatusLines(stdout, "input " + input.Input, input.Result);
        }

        var report = new SelectionReport
        {
            RunnerClass = options.RunnerClass,
            Commit = Environment.GetEnvironmentVariable("GITHUB_SHA") is { Length: > 0 } sha ? sha : SelectionReport.Local,
            CiRun = Environment.GetEnvironmentVariable("GITHUB_RUN_ID") is { Length: > 0 } run ? run : SelectionReport.Local,
            Fingerprint = fingerprint,
            TieBand = tieBand,
            Results = candidates,
            FixtureInputs = inputResults,
        };
        stdout.Write(string.Create(
            CultureInfo.InvariantCulture,
            $"selection: {candidates.Length} candidates, {inputResults.Length} status inputs, report {options.ReportPath ?? "none"}\n"));
        if (options.ReportPath is null)
        {
            return new SelectionRunResult(0, candidates) { Report = report, Plan = plan };
        }

        var text = report.ToJson();
        try
        {
            WriteAtomically(options.ReportPath, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            stderr.Write($"{Name}: --out {options.ReportPath}: the report cannot be written ({ex.Message})\n");
            return new SelectionRunResult(2, candidates) { Report = report, Plan = plan };
        }

        var problems = SelectionReportValidator.Validate(text);
        foreach (var problem in problems)
        {
            stdout.Write($"{problem}\n");
        }

        return new SelectionRunResult(problems.Count == 0 ? 0 : 1, candidates) { Report = report, Plan = plan };
    }

    /// <summary>One line per mode: <c>&lt;label&gt; &lt;mode&gt;: &lt;status&gt; &lt;first reason&gt;</c>, nothing after a Qualified status.</summary>
    private static void WriteStatusLines(TextWriter stdout, string label, CandidateResult result)
    {
        foreach (var mode in StatusTable.Modes)
        {
            var status = StatusTable.Decide(result, mode);
            var first = status.Reasons.Count == 0 ? string.Empty : $" {status.Reasons[0].Code} {status.Reasons[0].Details.ToJsonString()}";
            stdout.Write($"{label} {mode}: {status.Status}{first}\n");
        }
    }

    /// <summary>Writes <paramref name="text"/> to <paramref name="path"/> through a file beside it, so a reader never sees half a report.</summary>
    private static void WriteAtomically(string path, string text)
    {
        var full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var staged = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(staged, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(staged, full, overwrite: true);
        }
        finally
        {
            if (File.Exists(staged))
            {
                File.Delete(staged);
            }
        }
    }

    /// <summary>Why the run cannot start, or null.</summary>
    private static string? Refusal(SelectionRunOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.RunnerClass))
        {
            return "MMO_RUNNER_CLASS is required: the report names the runner class its numbers were measured on";
        }

        if (string.IsNullOrEmpty(options.RepositoryRoot) || !Directory.Exists(options.RepositoryRoot))
        {
            return $"the repository {options.RepositoryRoot} does not exist";
        }

        if (string.IsNullOrEmpty(options.WorkDirectory))
        {
            return "--work is required";
        }

        if (Directory.Exists(options.WorkDirectory) && Directory.EnumerateFileSystemEntries(options.WorkDirectory).Any())
        {
            return $"--work {options.WorkDirectory}: the directory is not empty";
        }

        if (File.Exists(options.WorkDirectory))
        {
            return $"--work {options.WorkDirectory}: a file is in the way";
        }

        foreach (var (option, directory) in new[] { ("--engines", options.EnginesDirectory), ("--publish", options.PublishDirectory), ("--status-inputs", options.StatusInputs) })
        {
            if (directory is not null && !Directory.Exists(directory))
            {
                return $"{option} {directory}: the directory does not exist";
            }
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var candidate in options.Candidates)
        {
            if (string.IsNullOrEmpty(candidate.Name) || candidate.Name.IndexOfAny(['/', '\\']) >= 0 || candidate.Name is "." or ".." or InputsFolder)
            {
                return $"\"{candidate.Name}\" is not a candidate name";
            }

            if (!names.Add(candidate.Name))
            {
                return $"the candidate {candidate.Name} is named twice";
            }

            if (!EngineCatalog.IsKnown(candidate.Engine))
            {
                return $"{candidate.Name}: \"{candidate.Engine}\" is not an engine; the engines are {string.Join(", ", EngineCatalog.Names)}";
            }

            if (candidate.Fault is { } fault
                && (!string.Equals(candidate.Engine, EngineCatalog.Fixture, StringComparison.Ordinal) || !FaultCodes.TryParse(fault, out _)))
            {
                return $"{candidate.Name}: --fault {fault}: a model fault of the {EngineCatalog.Fixture} engine's fault table (kind \"model\"), with the {EngineCatalog.Fixture} engine only";
            }
        }

        return null;
    }

    /// <summary>
    /// The committed selection configuration's <c>decision.tieBand</c>, which the report carries so that <c>vehicles decide</c>
    /// applies the band the run's configuration held and never reads the repository.
    /// </summary>
    /// <exception cref="InvalidDataException">The selection configuration does not validate; the message names it.</exception>
    private static decimal TieBand(string root)
    {
        var load = SelectionConfigValidator.Load(Path.Combine(root, Path.Combine(InputFingerprint.SelectionConfigPath.Split('/'))));
        if (load.Config?.Decision is not { } decision)
        {
            var problem = load.Errors.Count > 0 ? $"{load.Errors[0].Path}: {load.Errors[0].Message}" : "it does not validate";
            throw new InvalidDataException($"{InputFingerprint.SelectionConfigPath}: {problem}");
        }

        return decision.TieBand;
    }

    /// <summary>Each engine's fingerprint from its committed pin file with no fault, null when it has none.</summary>
    private static Dictionary<string, string?> EngineFingerprints(string root)
    {
        var fingerprints = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var engine in EngineCatalog.Names)
        {
            fingerprints[engine] = InputFingerprint.EngineFingerprintOf(engine, root);
        }

        return fingerprints;
    }

    /// <summary>
    /// One candidate's or status input's phases, in the contract's order: for Rapier, the fit check's outcome (phase 1),
    /// which ends its phases unless all six criteria passed (a fit check that did not run passed none, so its license is
    /// phase 3's scan and nothing else runs); the build outcomes (phase 2), the license scan
    /// (phase 3), the server-side phases (4 to 6), the agreement (phase 7) and, for a candidate or fixture once the agreement
    /// ran, the windowed runs' divergence (phase 8). The server-side phases are skipped when the build outcomes and the
    /// license already decide every mode, and the agreement and the windowed runs when the phases before it do; a skipped
    /// phase's checks are <c>NotRun</c> with the reason <c>skipped: &lt;status&gt; decides every mode</c> and its results
    /// add no reason (contracts/selection-report.md#statuses). The measurement phase (phase 9) is skipped when the phases
    /// before it decide every mode, the agreement included once it ran: <c>server</c> null and every mode unmeasured, with
    /// the skip as the reason (contracts/selection-report.md, Fields: <c>server</c> and <c>browser[]</c>; Phase 6 review).
    /// </summary>
    private static CandidateResult RunCandidate(RunUnit unit, RunContext context)
    {
        var candidate = unit.Candidate;
        Directory.CreateDirectory(unit.Work);
        var environment = CandidateEnvironment(candidate, context.Environment);
        var result = new CandidateResult
        {
            Candidate = candidate.Name,
            Engine = candidate.Engine,
            Fault = candidate.Fault,
            Identity = IdentityOf(candidate.Engine, context),
            Checks = [.. Scenarios.Select(scenario => NotRun(scenario, scenario == LockScenario ? "the lock test phase was not run" : "the server checks phase was not run"))],
            ServerReason = MeasurementsNotBuilt,
            Browser = Unmeasured(MeasurementsNotBuilt),
            ParallelEvidence = ParallelEvidenceOf(candidate.Engine),
            VectorPin = VectorPinOf(candidate.Engine, context.Root),
            FitCheck = unit.FitCheck?.FitCheck,
        };

        // Phase 1 decides Rapier unless all six criteria passed (FR-030): a failed criterion, or one not evaluated because
        // phase 1 did not run, is a FitCheckFailed reason in every mode.
        if (unit.FitCheck is { } fitCheck)
        {
            result = result with { FailedCriteria = fitCheck.FitCheck.FailedCriteria };
            if (fitCheck.Ran)
            {
                result = result with { License = fitCheck.License! };
                if (!fitCheck.FitCheck.Passed)
                {
                    return FitCheckFailed(result, context, SelectionPhases.FitCheck);
                }
            }
            else
            {
                // No criterion (c) scan stands in for phase 3, so Rapier's license is phase 3's scan of its build outputs.
                result = result with { SkippedPhases = context.Phases & SelectionPhases.FitCheck };
                if ((context.Phases & SelectionPhases.License) != 0)
                {
                    result = LicensePhase(unit, context, result);
                }

                return FitCheckFailed(result, context, SelectionPhases.License);
            }
        }

        if ((context.Phases & SelectionPhases.BuildOutcomes) != 0)
        {
            result = BuildOutcomes(unit, context, result);
        }

        // Rapier's license is criterion (c)'s scan of both targets from phase 1, not a second scan.
        if ((context.Phases & SelectionPhases.License) != 0 && unit.FitCheck is null)
        {
            result = LicensePhase(unit, context, result);
        }

        if ((context.Phases & SelectionPhases.ServerSide) != 0)
        {
            result = DecidesEveryMode(result)
                ? result with
                {
                    Checks = [.. Scenarios.Select(scenario => NotRun(scenario, SkippedReason(result)))],
                    SkippedPhases = result.SkippedPhases | (context.Phases & SelectionPhases.ServerSide),
                }
                : ServerSide(unit, context, environment, result);
        }

        if (DecidesEveryMode(result))
        {
            return result with
            {
                ServerReason = SkippedReason(result),
                Browser = Unmeasured(SkippedReason(result)),
                SkippedPhases = result.SkippedPhases | SelectionPhases.Agreement | SelectionPhases.Windowed | SelectionPhases.Measurements,
            };
        }

        if ((context.Phases & SelectionPhases.Agreement) == 0)
        {
            return result;
        }

        // The agreement ran, so its results decide with the rest: a candidate it leaves with no Qualified mode has nothing
        // the decision rule's costs could compare, and its measurements are skipped. The windowed runs are not: a Diverged
        // Bepu's divergence results are the NonExact branch's input (contracts/decision-record.md#the-rule-per-mode). A
        // status input's entry holds only its statuses, so it has no divergence to measure.
        result = AgreementPhase(unit, context, result);
        if ((context.Phases & SelectionPhases.Windowed) != 0 && unit.Input is null)
        {
            result = DivergencePhase(unit, context, result);
        }

        return DecidesEveryMode(result, agreementRan: true)
            ? result with
            {
                ServerReason = SkippedReason(result, agreementRan: true),
                Browser = Unmeasured(SkippedReason(result, agreementRan: true)),
                SkippedPhases = result.SkippedPhases | SelectionPhases.Measurements,
            }
            : result;
    }

    /// <summary>Phases 4 to 6, each server-side phase in a child process.</summary>
    private static CandidateResult ServerSide(RunUnit unit, RunContext context, IReadOnlyDictionary<string, string> environment, CandidateResult result)
    {
        var candidate = unit.Candidate;
        var failures = new List<PhaseFailure>(result.PhaseFailures);
        IReadOnlyList<CheckResult> serverChecks = [];
        IReadOnlyList<CheckResult> additional = [];
        string? checksNotRun = "the server checks phase was not run";
        if ((context.Phases & SelectionPhases.ServerChecks) != 0)
        {
            var outcome = ServerChecks(unit, context, environment);
            if (outcome.Failure is { } failure)
            {
                failures.Add(failure);
                checksNotRun = $"{failure.Phase}: {failure.Reason}";
            }
            else
            {
                serverChecks = outcome.Checks;
                additional = outcome.Additional;
                checksNotRun = null;
            }
        }

        CheckResult lockCheck = NotRun(LockScenario, "the lock test phase was not run");
        LockCountResult? lockCount = null;
        if ((context.Phases & SelectionPhases.LockTest) != 0)
        {
            var outcome = LockTest(candidate, context, environment);
            if (outcome.Failure is { } failure)
            {
                failures.Add(failure);
                lockCheck = NotRun(LockScenario, $"{failure.Phase}: {failure.Reason}");
            }
            else
            {
                lockCheck = outcome.Check!;
                lockCount = outcome.Count;
            }
        }

        AllocationEvidence? allocation = (context.Phases & SelectionPhases.AllocationEvidence) != 0
            ? Allocation(candidate, context, environment)
            : null;

        var checks = new List<CheckResult>(Scenarios.Length);
        foreach (var scenario in VehicleChecks.Scenarios)
        {
            checks.Add(serverChecks.FirstOrDefault(c => string.Equals(c.Scenario, scenario, StringComparison.Ordinal))
                ?? NotRun(scenario, checksNotRun ?? "the server checks gave no result for it"));
        }

        checks.Add(lockCheck);
        return result with
        {
            Checks = checks,
            AdditionalChecks = additional,
            Lock = lockCount,
            Allocation = allocation,
            PhaseFailures = failures,
        };
    }

    /// <summary>
    /// Whether the result's reasons so far give every mode a status other than Qualified: before the agreement phase, as a
    /// skipped agreement would leave them (its missing results add no reason); once <paramref name="agreementRan"/>, with
    /// its results as they are.
    /// </summary>
    private static bool DecidesEveryMode(CandidateResult result, bool agreementRan = false)
    {
        var decided = Decidable(result, agreementRan);
        return StatusTable.Modes.All(mode => StatusTable.Decide(decided, mode).Status != CandidateStatus.Qualified);
    }

    /// <summary>The result <see cref="StatusTable.Decide"/> reads for a skip: before the agreement, as if it were skipped.</summary>
    private static CandidateResult Decidable(CandidateResult result, bool agreementRan) =>
        agreementRan ? result : result with { SkippedPhases = result.SkippedPhases | SelectionPhases.Agreement };

    /// <summary>Every mode's browser build unmeasured with <paramref name="reason"/>, in mode order.</summary>
    private static BrowserMeasurement[] Unmeasured(string reason) =>
        [.. StatusTable.Modes.Select(mode => BrowserMeasurement.Unmeasured(mode, reason))];

    /// <summary>
    /// <c>skipped: &lt;status&gt; decides every mode</c>, with every status the modes have, in mode order; the statuses are
    /// read as <see cref="DecidesEveryMode"/> reads them.
    /// </summary>
    private static string SkippedReason(CandidateResult result, bool agreementRan = false)
    {
        var decided = Decidable(result, agreementRan);
        var statuses = StatusTable.Modes.Select(mode => StatusTable.Decide(decided, mode).Status).Distinct().ToArray();
        return statuses.Length == 1
            ? StatusTable.SkippedReason(statuses[0])
            : $"skipped: {string.Join(" and ", statuses)} decide every mode";
    }

    /// <summary>The engine's identity from its pin file with no fault, or one with no release and fingerprint when it has no pin file.</summary>
    private static CandidateIdentity IdentityOf(string engine, RunContext context)
    {
        var fingerprint = context.Fingerprints.GetValueOrDefault(engine);
        if (fingerprint is null)
        {
            return new CandidateIdentity(engine, null, null);
        }

        try
        {
            return new CandidateIdentity(engine, EngineCatalog.ReadPinFile(engine, context.Root).Release, fingerprint);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new CandidateIdentity(engine, null, fingerprint);
        }
    }

    /// <summary>
    /// FR-027's evidence until tasks.md T183a adds the run: not made, with <see cref="ParallelEvidenceNotBuilt"/>; whether
    /// the engine documents thread-count independence as research R27 records it (Rapier does, with
    /// <c>enhanced-determinism</c> and <c>parallel</c>; Bepu documents determinism with threads, not thread-count
    /// independence; Jolt's determinism CI implies it without documenting it; the fixture steps single-threaded).
    /// </summary>
    private static ParallelEvidence ParallelEvidenceOf(string engine) => string.Equals(engine, EngineCatalog.Rapier, StringComparison.Ordinal)
        ? new ParallelEvidence(true, RapierParallelCitation, false, null, null, ParallelEvidenceNotBuilt)
        : new ParallelEvidence(false, null, false, null, null, ParallelEvidenceNotBuilt);

    /// <summary>Bepu's vector pin from its pin file with its server-wide effect (research R8); null for every other engine or without the pin.</summary>
    private static string? VectorPinOf(string engine, string root)
    {
        if (!string.Equals(engine, EngineCatalog.Bepu, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            return EngineCatalog.ReadPinFile(engine, root).VectorPin is { } pin ? $"{pin}{VectorPinEffect}" : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>Phase 4: the server checks in a child process, the faulted fixture's streams recorded first.</summary>
    private static (IReadOnlyList<CheckResult> Checks, IReadOnlyList<CheckResult> Additional, PhaseFailure? Failure) ServerChecks(
        RunUnit unit,
        RunContext context,
        IReadOnlyDictionary<string, string> environment)
    {
        var candidate = unit.Candidate;
        var work = unit.Work;

        // The engine's committed streams are vehicles checks' default --streams in the repository, where the child runs;
        // a stream-fault status input's are a copy of them with its mutation applied.
        string? streams = null;
        if (unit.Input?.StreamMutation is { } mutation)
        {
            try
            {
                streams = MutatedStreams(unit, context, mutation);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or CoreFormatException)
            {
                return ([], [], new PhaseFailure(ServerChecksPhase, ServerBuild, Sanitize(context, $"{StreamMutation.FileName} cannot be applied: {ex.Message}")));
            }
        }
        else if (candidate.Fault is { } fault && !EngineIdentityFingerprint.PreservesIdentity(fault))
        {
            streams = Path.Combine(work, "streams");
            List<string> record =
            [
                "streams", "record", "--engine", candidate.Engine, "--fault", fault, "--all",
                "--reason", $"selection run: {candidate.Name} with --fault {fault}", "--out", streams,
            ];
            var recorded = Launch(context, candidate, ServerChecksPhase, record, environment, RecordTimeout);
            if (!recorded.TimedOut && recorded.ExitCode == 1 && RecordFault(recorded) is { } recordFault)
            {
                return (RecordFaulted(recordFault.Stream, recordFault.Step, recordFault.Fault, fault), [], null);
            }

            if (recorded.TimedOut || recorded.ExitCode != 0)
            {
                return ([], [], Failure(context, ServerChecksPhase, record, recorded, RecordTimeout));
            }
        }

        var json = Path.Combine(work, "checks.json");
        List<string> args = ["vehicles", "checks", "--engine", candidate.Engine, "--json", json];
        if (streams is not null)
        {
            args.AddRange(["--streams", streams]);
        }

        if (candidate.Fault is { } checkFault)
        {
            args.AddRange(["--fault", checkFault]);
        }

        var result = Launch(context, candidate, ServerChecksPhase, args, environment, ServerChecksTimeout);
        if (result.TimedOut || result.ExitCode is not (0 or 1) || !File.Exists(json))
        {
            return ([], [], Failure(context, ServerChecksPhase, args, result, ServerChecksTimeout));
        }

        IReadOnlyList<CheckResult> read;
        try
        {
            read = [.. CheckResultJson.Read(File.ReadAllText(json)).Select(check => check.NotRunReason is { } why ? check with { NotRunReason = Sanitize(context, why) } : check)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return ([], [], new PhaseFailure(ServerChecksPhase, ServerBuild, Sanitize(context, $"simcore vehicles checks wrote results that cannot be read: {ex.Message}")));
        }

        var known = read.Where(r => VehicleChecks.Scenarios.Contains(r.Scenario, StringComparer.Ordinal)).ToArray();
        var additional = read.Where(r => !VehicleChecks.Scenarios.Contains(r.Scenario, StringComparer.Ordinal)).ToArray();
        return (known, additional, null);
    }

    /// <summary>
    /// The step fault a <c>streams record</c> child that exited 1 reports on stderr, <c>streams record: &lt;stream&gt;:
    /// step &lt;n&gt; faulted: &lt;code&gt; at &lt;path&gt;</c> (specs/015-shared-simulation-core/contracts/simcore-cli.md,
    /// streams record step 3) for one of the vehicle catalog's streams, or null.
    /// </summary>
    private static (string Stream, uint Step, string Fault)? RecordFault(ChildProcessResult result)
    {
        foreach (var line in Lines(result.Stderr))
        {
            if (RecordFaultedLine().Match(line) is { Success: true } faulted
                && VehicleScenarioCatalog.Names.Contains(faulted.Groups["stream"].Value, StringComparer.Ordinal))
            {
                return (faulted.Groups["stream"].Value, uint.Parse(faulted.Groups["step"].Value, CultureInfo.InvariantCulture), faulted.Groups["fault"].Value);
            }
        }

        return null;
    }

    /// <summary>
    /// US1 scenarios 1 to 11 when recording the faulted fixture's streams stopped at a step fault in
    /// <paramref name="stream"/>: FR-037's <c>StepFaulted</c> <c>{stream, step, fault}</c> for every check that steps
    /// that stream (<see cref="VehicleChecks.NamedStreamsOf"/>; US1.8 and US1.10 step them all), so the candidate is
    /// Failed, not NotBuilt, as a step fault in the checks themselves makes it; and every other check <c>NotRun</c>, since
    /// the record stopped before its streams existed. No check measured anything, so none carries values or bounds.
    /// </summary>
    private static CheckResult[] RecordFaulted(string stream, uint step, string fault, string candidateFault) =>
    [
        .. VehicleChecks.Scenarios.Select(scenario => VehicleChecks.NamedStreamsOf(scenario).Contains(stream, StringComparer.Ordinal)
            ? new CheckResult
            {
                Scenario = scenario,
                Stream = stream,
                Verdict = CheckVerdict.Fail,
                Failure = new CheckFailure { Reason = CheckReasons.StepFaulted, Stream = stream, Step = step, Fault = fault },
            }
            : NotRun(scenario, string.Create(
                CultureInfo.InvariantCulture,
                $"{ServerChecksPhase}: simcore streams record --fault {candidateFault} stopped at {stream} step {step}, so the streams this check reads were not recorded"))),
    ];

    /// <summary>Phase 5: the lock test in a child process, read into US1 scenario 12's check.</summary>
    private static (CheckResult? Check, LockCountResult? Count, PhaseFailure? Failure) LockTest(
        SelectionCandidate candidate,
        RunContext context,
        IReadOnlyDictionary<string, string> environment)
    {
        List<string> args = ["vehicles", "lockcount", "--engine", candidate.Engine];
        if (candidate.Fault is { } fault)
        {
            args.AddRange(["--fault", fault]);
        }

        var result = Launch(context, candidate, LockTestPhase, args, environment, LockTestTimeout);
        if (result.TimedOut || result.ExitCode is not (0 or 1))
        {
            return (null, null, Failure(context, LockTestPhase, args, result, LockTestTimeout));
        }

        var lines = Lines(result.Stdout);
        var bounds = CheckValues.Of(("maxLockCalls", 0.0));
        if (result.ExitCode == 1 && lines.Length == 1 && FaultedLine().Match(lines[0]) is { Success: true } faulted
            && string.Equals(faulted.Groups["engine"].Value, candidate.Engine, StringComparison.Ordinal))
        {
            var source = faulted.Groups["source"].Value;
            var check = new CheckResult
            {
                Scenario = LockScenario,
                Stream = source,
                Verdict = CheckVerdict.Fail,
                Bounds = bounds,
                Failure = new CheckFailure
                {
                    Reason = CheckReasons.StepFaulted,
                    Stream = source,
                    Step = uint.Parse(faulted.Groups["step"].Value, CultureInfo.InvariantCulture),
                    Fault = faulted.Groups["fault"].Value,
                },
            };
            return (check, null, null);
        }

        if (lines.Length == 0 || SummaryLine().Match(lines[0]) is not { Success: true } summary
            || !string.Equals(summary.Groups["engine"].Value, candidate.Engine, StringComparison.Ordinal))
        {
            return (null, null, Failure(context, LockTestPhase, args, result, LockTestTimeout, "its output is not the lock count's"));
        }

        var sites = new List<LockSite>();
        var counts = new List<long>();
        foreach (var line in lines.Skip(1))
        {
            if (SiteLine().Match(line) is not { Success: true } site)
            {
                return (null, null, Failure(context, LockTestPhase, args, result, LockTestTimeout, $"\"{line}\" is not a counted site"));
            }

            var function = site.Groups["function"].Value;
            var split = function.IndexOf(" in ", StringComparison.Ordinal);
            sites.Add(split < 0 ? new LockSite(function, string.Empty) : new LockSite(function[..split], function[(split + 4)..]));
            counts.Add(long.Parse(site.Groups["count"].Value, CultureInfo.InvariantCulture));
        }

        var count = LockCountResult.FromCounts(
            candidate.Engine,
            summary.Groups["source"].Value,
            int.Parse(summary.Groups["warmup"].Value, CultureInfo.InvariantCulture),
            int.Parse(summary.Groups["steps"].Value, CultureInfo.InvariantCulture),
            int.Parse(summary.Groups["rejections"].Value, CultureInfo.InvariantCulture),
            sites,
            counts);
        var calls = long.Parse(summary.Groups["calls"].Value, CultureInfo.InvariantCulture);
        if (calls != count.LockCalls || (result.ExitCode == 0) != (calls == 0))
        {
            return (null, null, Failure(context, LockTestPhase, args, result, LockTestTimeout, "its exit code, lock calls and site counts disagree"));
        }

        var measured = CheckValues.Of(("lockCalls", calls));
        var lockCheck = new CheckResult
        {
            Scenario = LockScenario,
            Stream = count.Source,
            Verdict = count.Verdict,
            Measured = measured,
            Bounds = bounds,
            Failure = count.Verdict == CheckVerdict.Pass
                ? null
                : new CheckFailure { Reason = CheckReasons.TakesLock, Measured = calls, Bound = 0.0, Function = count.Counted[0].Function },
        };
        return (lockCheck, count, null);
    }

    /// <summary>
    /// Phase 6: the allocation evidence in a child process, read into the candidate's <c>allocation</c>: the counted
    /// window's bytes per 1,000 steps, or null with why there is none. Evidence only: whatever the child does is never a
    /// <see cref="PhaseFailure"/>.
    /// </summary>
    private static AllocationEvidence Allocation(
        SelectionCandidate candidate,
        RunContext context,
        IReadOnlyDictionary<string, string> environment)
    {
        List<string> args = ["vehicles", "allocation", "--engine", candidate.Engine];
        if (candidate.Fault is { } fault)
        {
            args.AddRange(["--fault", fault]);
        }

        var result = Launch(context, candidate, AllocationEvidencePhase, args, environment, AllocationEvidenceTimeout);
        if (result.TimedOut || result.ExitCode is not (0 or 1))
        {
            return NotMeasured(Failure(context, AllocationEvidencePhase, args, result, AllocationEvidenceTimeout));
        }

        var lines = Lines(result.Stdout);
        if (result.ExitCode == 1 && lines.Length == 1 && FaultedLine().Match(lines[0]) is { Success: true } faulted
            && string.Equals(faulted.Groups["engine"].Value, candidate.Engine, StringComparison.Ordinal))
        {
            return new AllocationEvidence(null, Sanitize(context, string.Create(
                CultureInfo.InvariantCulture,
                $"{AllocationEvidencePhase}: {faulted.Groups["source"].Value} step {faulted.Groups["step"].Value} faulted: {faulted.Groups["fault"].Value}")));
        }

        if (lines.Length != 1 || AllocationLine().Match(lines[0]) is not { Success: true } count
            || !string.Equals(count.Groups["engine"].Value, candidate.Engine, StringComparison.Ordinal)
            || !long.TryParse(count.Groups["bytes"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var bytes)
            || !int.TryParse(count.Groups["steps"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var steps)
            || !AllocationCountResult.ScalesPerThousandSteps(bytes, steps))
        {
            return NotMeasured(Failure(context, AllocationEvidencePhase, args, result, AllocationEvidenceTimeout, "its output is not the allocation count's"));
        }

        if (count.Groups["rejections"].Value != "0" || (result.ExitCode == 0) != (bytes == 0))
        {
            return NotMeasured(Failure(context, AllocationEvidencePhase, args, result, AllocationEvidenceTimeout, "its exit code, byte count and rejections disagree"));
        }

        return new AllocationEvidence(AllocationCountResult.PerThousandSteps(bytes, steps), null);
    }

    /// <summary>The allocation evidence that a child's <paramref name="failure"/> left unmeasured: <c>&lt;phase&gt;: &lt;reason&gt;</c>.</summary>
    private static AllocationEvidence NotMeasured(PhaseFailure failure) => new(null, $"{failure.Phase}: {failure.Reason}");

    /// <summary>Runs one child through the launcher, in the repository, with the candidate's environment.</summary>
    private static ChildProcessResult Launch(
        RunContext context,
        SelectionCandidate candidate,
        string phase,
        IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string> environment,
        TimeSpan timeout) =>
        context.Launcher.Run(new ChildProcessRequest
        {
            Candidate = candidate.Name,
            Phase = phase,
            Arguments = arguments,
            WorkingDirectory = context.Root,
            Environment = environment,
            Timeout = timeout,
        });

    /// <summary>A phase's failure from its child's result: a timeout, or its exit code and last message.</summary>
    private static PhaseFailure Failure(RunContext context, string phase, IReadOnlyList<string> arguments, ChildProcessResult result, TimeSpan timeout, string? problem = null)
    {
        var command = $"simcore {arguments[0]} {arguments[1]}";
        var reason = result.TimedOut
            ? string.Create(CultureInfo.InvariantCulture, $"{command} did not finish within {timeout.TotalMinutes} minutes and was stopped")
            : string.Create(CultureInfo.InvariantCulture, $"{command} exited {result.ExitCode}: {problem ?? LastMessage(result)}");
        return new PhaseFailure(phase, ServerBuild, Sanitize(context, reason));
    }

    /// <summary>The child's last line on stderr that is not a Serilog line, else its last stdout line.</summary>
    private static string LastMessage(ChildProcessResult result)
    {
        var message = Lines(result.Stderr).LastOrDefault(line => !line.StartsWith('{')) ?? Lines(result.Stdout).LastOrDefault();
        return message ?? "no output";
    }

    /// <summary>
    /// <paramref name="text"/> as the report may hold it (<see cref="ReportText.Scrub"/>): the work directory,
    /// <c>--engines</c>, <c>--publish</c>, <c>--status-inputs</c>, NuGet's packages folder and the repository written as
    /// <c>&lt;work&gt;</c>, <c>&lt;engines&gt;</c>, <c>&lt;publish&gt;</c>, <c>&lt;status-inputs&gt;</c>, <c>&lt;nuget&gt;</c>
    /// and <c>&lt;repository&gt;</c>, and any other absolute path and any clock time masked. The run passes every string it
    /// copies from an outcome file, a child process or an exception through it.
    /// </summary>
    private static string Sanitize(RunContext context, string text) => ReportText.Scrub(text, context.NamedRoots);

    private static string[] Lines(string text) =>
        [.. text.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0)];

    /// <summary>A check that did not run, with why.</summary>
    private static CheckResult NotRun(string scenario, string reason) => new()
    {
        Scenario = scenario,
        Verdict = CheckVerdict.NotRun,
        NotRunReason = reason,
    };

    /// <summary>This process's environment, by name.</summary>
    private static Dictionary<string, string> RunEnvironment()
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            environment[(string)entry.Key] = (string?)entry.Value ?? string.Empty;
        }

        return environment;
    }

    /// <summary>The run's environment with the candidate's entries: Bepu's vector pin, and no pin for any other candidate.</summary>
    private static Dictionary<string, string> CandidateEnvironment(SelectionCandidate candidate, IReadOnlyDictionary<string, string> run)
    {
        var environment = new Dictionary<string, string>(run, StringComparer.Ordinal);
        if (string.Equals(candidate.Engine, EngineCatalog.Bepu, StringComparison.Ordinal))
        {
            environment[VectorWidthGuard.Variable] = VectorWidthGuard.Value;
        }
        else
        {
            environment.Remove(VectorWidthGuard.Variable);
        }

        return environment;
    }

    [GeneratedRegex(@"^(?<engine>\S+): (?<calls>[0-9]+) lock calls over (?<steps>[0-9]+) steps of (?<source>steady-[0-9]+) after (?<warmup>[0-9]+) warm-up steps, (?<rejections>[0-9]+) rejections$", RegexOptions.CultureInvariant)]
    private static partial Regex SummaryLine();

    [GeneratedRegex(@"^(?<engine>\S+): (?<source>steady-[0-9]+) step (?<step>[0-9]+) faulted: (?<fault>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex FaultedLine();

    [GeneratedRegex(@"^(?<engine>\S+): (?<bytes>[0-9]+) bytes over (?<steps>[0-9]+) steps of (?<source>steady-[0-9]+) after (?<warmup>[0-9]+) warm-up steps, (?<rejections>[0-9]+) rejections$", RegexOptions.CultureInvariant)]
    private static partial Regex AllocationLine();

    [GeneratedRegex(@"^streams record: (?<stream>[a-z0-9-]+): step (?<step>[0-9]+) faulted: (?<fault>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex RecordFaultedLine();

    [GeneratedRegex(@"^(?<function>.+): (?<count>[0-9]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex SiteLine();

    /// <summary>
    /// What every candidate of one run shares: the repository, the work directory, the phases, the launcher, the run's
    /// environment, <c>--engines</c> and <c>--publish</c>, the agreement runner, each engine's pin-file fingerprint and the
    /// license phase's boundary and overrides.
    /// </summary>
    private sealed record RunContext(
        string Root,
        string Work,
        SelectionPhases Phases,
        IChildProcessLauncher Launcher,
        IReadOnlyDictionary<string, string> Environment,
        string? Engines,
        string? Publish,
        string? StatusInputs,
        IAgreementRunner Runner,
        IReadOnlyDictionary<string, string?> Fingerprints,
        LicenseInputs? License)
    {
        /// <summary>The folders a report string names by name (<see cref="Sanitize"/>), each with its name.</summary>
        public IReadOnlyList<(string Path, string Name)> NamedRoots { get; } =
        [
            (Work, "<work>"),
            (Engines ?? string.Empty, "<engines>"),
            (Publish ?? string.Empty, "<publish>"),
            (StatusInputs ?? string.Empty, "<status-inputs>"),
            (License?.Packages is { Length: > 0 } packages ? Path.GetFullPath(packages) : string.Empty, "<nuget>"),
            (Root, "<repository>"),
        ];
    }

    /// <summary>
    /// One candidate or status input of the run: its candidate, its folder under <c>--work</c>, for a status input the
    /// input, and for Rapier its phase 1.
    /// </summary>
    private sealed record RunUnit(SelectionCandidate Candidate, string Work, StatusInput? Input, FitCheckOutcome? FitCheck);

    /// <summary>
    /// Rapier's phase 1: whether it <see cref="Ran"/>, its fit check (the input's verdicts, or every criterion not
    /// evaluated with why it did not run) and, when it ran, criterion (c)'s scan of both targets, Rapier's license entry.
    /// </summary>
    private sealed record FitCheckOutcome(bool Ran, FitCheckResult FitCheck, IReadOnlyDictionary<string, LicenseResult>? License);
}
