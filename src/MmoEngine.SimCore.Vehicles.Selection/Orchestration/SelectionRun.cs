using System.Collections;
using System.Globalization;
using System.Text.RegularExpressions;
using MmoEngine.SimCore.Vehicles.Fixture;
using MmoEngine.SimCore.Vehicles.Selection.Locks;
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

    /// <summary>Phase 1, Rapier's fit check (tasks.md T118).</summary>
    FitCheck = 1 << 0,

    /// <summary>Phase 2, the build outcomes (tasks.md T095).</summary>
    BuildOutcomes = 1 << 1,

    /// <summary>Phase 3, the license scan (tasks.md T095).</summary>
    License = 1 << 2,

    /// <summary>Phase 4, the server checks: US1 scenarios 1 to 11 in a child process per candidate.</summary>
    ServerChecks = 1 << 3,

    /// <summary>Phase 5, the lock test: US1 scenario 12, <c>simcore vehicles lockcount</c> in a child process.</summary>
    LockTest = 1 << 4,

    /// <summary>Phase 6, the zero-allocation evidence (a placeholder until tasks.md T105).</summary>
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

    /// <summary>The phases to run; every phase by default.</summary>
    public SelectionPhases Phases { get; init; } = SelectionPhases.All;

    /// <summary>
    /// How many candidates' server-side phases run at once; 2 by default. Each phase's children are separate processes
    /// with their own environments and files, and no server-side phase is a timing measurement, so running two
    /// candidates at once changes no result; on 4 cores it takes a two-candidate run of the fixture from 81 s to 53 s.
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
/// <item><b>Allocation evidence</b> (phase 6): not measured yet, with that reason, until tasks.md T105 adds the run.</item>
/// </list>
/// <para>
/// Every child runs in the repository with the candidate's environment: the run's own, with
/// <c>DOTNET_PreferredVectorBitWidth=128</c> added for Bepu (its vector pin, FR-001, research R8) and removed for every
/// other candidate, so no other candidate's process carries the variable. The run's own environment is never changed.
/// A child that exits otherwise than its command's verdict codes, whose output cannot be read, or that runs past its
/// phase's timeout is that phase's <see cref="PhaseFailure"/>, and its checks are <c>NotRun</c> with that reason; the run
/// goes on with the next phase and candidate (FR-021). Output names no absolute path: the repository and the work
/// directory are written as <c>&lt;repository&gt;</c> and <c>&lt;work&gt;</c>, and the children's Serilog lines are left out.
/// </para>
/// <para>
/// After every candidate, the run writes one line per candidate and mode, <c>&lt;candidate&gt; &lt;mode&gt;: &lt;status&gt;
/// &lt;first reason&gt;</c> (the first reason as its code and its details' JSON, nothing for a Qualified status), then
/// <c>selection: &lt;n&gt; candidates, &lt;m&gt; status inputs, report &lt;path&gt;</c> (<c>none</c> until tasks.md T094 and T095
/// add the report and the status inputs), and exits 0: every candidate has a status in every mode (FR-037). It exits 2,
/// with a <c>vehicles select run: </c> line on stderr and nothing run, when it cannot start: no runner class, a work
/// directory that is not empty, a candidate named twice, an unknown engine, or a fault on another engine than the
/// fixture or outside its fault table.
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

    /// <summary>The allocation evidence's reason until tasks.md T105 adds the run.</summary>
    public const string AllocationNotMeasured = "the allocation evidence run is not built yet";

    private const string Name = "vehicles select run";

    /// <summary>The checks phase 4 gives, US1 scenarios 1 to 11, then the lock test's.</summary>
    private static readonly string[] Scenarios = [.. VehicleChecks.Scenarios, LockScenario];

    /// <summary>
    /// Runs <paramref name="options"/>' phases for every candidate through <paramref name="launcher"/> and returns each
    /// candidate's result, writing the run's lines to <paramref name="stdout"/> and its refusals to <paramref name="stderr"/>.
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

        var context = new RunContext(
            Path.GetFullPath(options.RepositoryRoot),
            Path.GetFullPath(options.WorkDirectory),
            options.Phases,
            launcher,
            RunEnvironment());
        Directory.CreateDirectory(context.Work);

        var results = new CandidateResult[options.Candidates.Count];
        Parallel.For(
            0,
            results.Length,
            new ParallelOptions { MaxDegreeOfParallelism = System.Math.Max(1, options.MaxParallelCandidates) },
            i => results[i] = RunCandidate(options.Candidates[i], context));

        foreach (var result in results)
        {
            foreach (var mode in StatusTable.Modes)
            {
                var status = StatusTable.Decide(result, mode);
                var first = status.Reasons.Count == 0 ? string.Empty : $" {status.Reasons[0].Code} {status.Reasons[0].Details.ToJsonString()}";
                stdout.Write($"{result.Candidate} {mode}: {status.Status}{first}\n");
            }
        }

        stdout.Write(string.Create(CultureInfo.InvariantCulture, $"selection: {results.Length} candidates, 0 status inputs, report none\n"));
        return new SelectionRunResult(0, results);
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

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var candidate in options.Candidates)
        {
            if (string.IsNullOrEmpty(candidate.Name) || candidate.Name.IndexOfAny(['/', '\\']) >= 0 || candidate.Name is "." or "..")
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

    /// <summary>One candidate's phases.</summary>
    private static CandidateResult RunCandidate(SelectionCandidate candidate, RunContext context)
    {
        var work = Path.Combine(context.Work, candidate.Name);
        Directory.CreateDirectory(work);
        var environment = CandidateEnvironment(candidate, context.Environment);
        var failures = new List<PhaseFailure>();

        IReadOnlyList<CheckResult> serverChecks = [];
        IReadOnlyList<CheckResult> additional = [];
        string? checksNotRun = "the server checks phase was not run";
        if ((context.Phases & SelectionPhases.ServerChecks) != 0)
        {
            var outcome = ServerChecks(candidate, context, work, environment);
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
            ? new AllocationEvidence(null, AllocationNotMeasured)
            : null;

        var checks = new List<CheckResult>(Scenarios.Length);
        foreach (var scenario in VehicleChecks.Scenarios)
        {
            checks.Add(serverChecks.FirstOrDefault(c => string.Equals(c.Scenario, scenario, StringComparison.Ordinal))
                ?? NotRun(scenario, checksNotRun ?? "the server checks gave no result for it"));
        }

        checks.Add(lockCheck);
        return new CandidateResult
        {
            Candidate = candidate.Name,
            Engine = candidate.Engine,
            Fault = candidate.Fault,
            Checks = checks,
            AdditionalChecks = additional,
            Lock = lockCount,
            Allocation = allocation,
            PhaseFailures = failures,
        };
    }

    /// <summary>Phase 4: the server checks in a child process, the faulted fixture's streams recorded first.</summary>
    private static (IReadOnlyList<CheckResult> Checks, IReadOnlyList<CheckResult> Additional, PhaseFailure? Failure) ServerChecks(
        SelectionCandidate candidate,
        RunContext context,
        string work,
        IReadOnlyDictionary<string, string> environment)
    {
        // The engine's committed streams are vehicles checks' default --streams in the repository, where the child runs.
        string? streams = null;
        if (candidate.Fault is { } fault && !EngineIdentityFingerprint.PreservesIdentity(fault))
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
            read = CheckResultJson.Read(File.ReadAllText(json));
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

    /// <summary><paramref name="text"/> with the work directory and the repository written as <c>&lt;work&gt;</c> and <c>&lt;repository&gt;</c>.</summary>
    private static string Sanitize(RunContext context, string text) =>
        text.Replace(context.Work, "<work>", StringComparison.Ordinal).Replace(context.Root, "<repository>", StringComparison.Ordinal);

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

    [GeneratedRegex(@"^streams record: (?<stream>[a-z0-9-]+): step (?<step>[0-9]+) faulted: (?<fault>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex RecordFaultedLine();

    [GeneratedRegex(@"^(?<function>.+): (?<count>[0-9]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex SiteLine();

    /// <summary>What every candidate of one run shares: the repository, the work directory, the phases, the launcher and the run's environment.</summary>
    private sealed record RunContext(
        string Root,
        string Work,
        SelectionPhases Phases,
        IChildProcessLauncher Launcher,
        IReadOnlyDictionary<string, string> Environment);
}
