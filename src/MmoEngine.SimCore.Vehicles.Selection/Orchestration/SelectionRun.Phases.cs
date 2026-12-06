using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using MmoEngine.SimCore.Vehicles.Selection.FitCheck;
using MmoEngine.SimCore.Vehicles.Selection.License;
using MmoEngine.SimCore.Vehicles.Selection.Report;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Server.Checks;

namespace MmoEngine.SimCore.Vehicles.Selection.Orchestration;

/// <summary>
/// The selection run's fit-check, build-outcome, license, agreement and divergence phases and its plan (tasks.md T095,
/// T113, T119; contracts/selection-report.md, phases 1, 2, 3, 7 and 8, #fit-check and #build-outcome-files).
/// </summary>
/// <remarks>
/// <para>
/// <b>Fit check</b> (phase 1, Rapier only, first, in process): the candidate whose engine is <c>rapier</c> takes the
/// verdicts of <see cref="SelectionRunOptions.FitCheckInput"/> as given, its <c>fitCheck</c> the input's <c>order</c> and
/// <c>criteria</c> and its <c>license</c> the input's criterion (c) scan of both targets, so each blocked component is a
/// <c>LicenseNotAllowed</c> reason and the license phase does not scan Rapier again. Every failed criterion, in the
/// input's order, is a <c>FitCheckFailed</c> reason in every mode, so Rapier is NotTested with the first as the status's
/// criterion, and nothing after phase 1 runs for it: no build outcome, child process or agreement runner call. With no
/// input, or with the phase left out of the run's phases, phase 1 does not run: Rapier's <c>fitCheck</c> is every
/// criterion a fail, not evaluated, with why (<see cref="FitCheckNoInput"/>, <see cref="FitCheckNotRun"/>), and a fit
/// check that did not run passed none of the six, so Rapier is a full candidate only through a fit check that ran
/// (FR-030): each criterion is a <c>FitCheckFailed</c> reason, NotTested in every mode with criterion c as the status's.
/// With no criterion (c) scan to stand in for phase 3, its <c>license</c> is phase 3's scan of its build outputs, when
/// the run has phase 3; nothing else runs for it.
/// </para>
/// <para>
/// <b>Plan</b>: once phase 1 has run and before phase 2, one <see cref="CandidatePlan"/> per candidate. Its phases are the
/// run's, the fit check kept for Rapier only; a Rapier whose fit check failed plans the fit check alone with empty
/// lists, and one whose phase 1 did not run plans the run's fit check and license phases with empty lists. Its scenarios
/// are US1 scenarios 1 to 11 with the server checks and US1.12 with the lock test; its agreement checks every mode's
/// required builds with the agreement phase; its measurements, with the measurement phase, FR-023's server benchmarks at
/// 1, 16, 64 and 256 vehicles and, per mode, FR-024's download, startup and step cost in each runtime at 1, 16 and 64
/// vehicles. A planned phase the candidate later skips stays in its plan. The plan is derived from the run's phases by
/// the rules they follow and the run does not read it, so the measurements it lists are checked against a run only once
/// the measurement phase exists (tasks.md T170, T168a).
/// </para>
/// <para>
/// <b>Build outcomes</b> (phase 2): <c>&lt;engines&gt;/&lt;engine&gt;/outcomes.json</c>, one entry per native build, read for
/// any engine whose file exists (a native engine without one has its <c>server</c> build <c>BuildNotRun</c>), and
/// <c>&lt;publish&gt;/&lt;Host&gt;/&lt;mode&gt;/outcome.json</c> per mode, the host being the engine's name capitalised
/// (<c>Fixture</c>, <c>Bepu</c>, <c>Jolt</c>). A mode with no host outcome file was not published: <c>ModeNotProduced</c>
/// <c>{build: "browser-host &lt;mode&gt;", reason}</c>. Every <c>Built</c> entry's <c>fingerprint</c> is compared with the
/// engine's pin-file fingerprint with no fault (the fixture's for every fixture build); a different or missing one is
/// <c>BuildFailed</c> at step <c>fingerprint</c> with the one line <c>recorded &lt;fingerprint or none&gt;; the pin file's is
/// &lt;fingerprint&gt;</c>. A status input's <c>engines/</c> and <c>publish/</c> files replace the run's.
/// </para>
/// <para>
/// <b>License</b> (phase 3): per target, the slice-1 collectors on the build's outputs (<c>server</c>:
/// <c>&lt;engines&gt;/&lt;engine&gt;/server/</c> when it holds a deps file; <c>browser</c>:
/// <c>&lt;publish&gt;/&lt;Host&gt;/interp-prebuilt/</c> when it holds the assets file and the boot manifest), classified with
/// the committed boundary; a target with no outputs adds no component, so its result is Pass with 0 components. A status
/// input's <c>license/&lt;target&gt;.inventory.json</c> replaces the target's scanned inventory. A scan that cannot run is
/// the phase's <c>BuildNotRun</c> naming the target, with the reason <c>license scan: &lt;what happened&gt;</c>, and the
/// target has no result, which the report writes as null.
/// </para>
/// <para>
/// <b>Agreement</b> (phase 7): <c>simcore agreement prepare --engine &lt;engine&gt;</c> into
/// <c>&lt;work&gt;/&lt;candidate&gt;/agreement</c> (with the candidate's browser fault as <c>--fault</c>; a status input with
/// <c>--streams</c> holding only the fixture's <c>flat-accel-30hz</c> and <c>--seeds none</c>), then each required build of
/// each mode through the <see cref="IAgreementRunner"/>, given the candidate's environment as every child of the candidate
/// is (Bepu's vector pin), except a mode whose host publish did not build (each of its builds
/// <c>NotRun</c>, naming why), then <c>simcore agreement compare --require</c> the builds that ran, read back from
/// <c>report/agreement.json</c>: a build whose records diverged is <c>Diverged</c> with its first divergence and the fields
/// its divergence report lists, and one whose windows diverged after a restart has a <c>Diverged</c> reset result. A build
/// whose comparison names no stream (its cross-build tables differed) is <c>Diverged</c> on the stream <c>tables</c>, step
/// 0, with the tables' first mismatch as its one field. A prepare or compare child that fails makes the builds it would
/// have covered <c>NotRun</c> with its reason.
/// </para>
/// <para>
/// <b>Windowed runs and divergence</b> (phase 8, US5; tasks.md T113): each required build's windowed runs are the
/// <c>&lt;build&gt;/&lt;stream&gt;.windows</c> files its <see cref="IAgreementRunner"/> run wrote in phase 7, beside its
/// <c>.records</c>, so the phase starts no runner of its own. For each mode with a build whose agreement result is
/// <c>Match</c> or <c>Diverged</c>, <c>simcore vehicles divergence --work &lt;work&gt;/&lt;candidate&gt;/agreement --require</c>
/// those builds, in a child process with the candidate's environment, read back from <c>report/divergence.json</c>: one
/// result per build and stream the manifest names, which are the streams the build compared. A child that exits otherwise
/// than 0 or 1 (a <c>.windows</c> file missing or not whole, as a build whose windowed run faulted leaves it), runs past
/// <see cref="DivergenceTimeout"/> or writes a file that cannot be read gives that mode no result, which the decision
/// rule reads as not within bounds; the phase decides no status. A status input's entry holds only its statuses, so the
/// phase runs for the candidates and the fixture pair only.
/// </para>
/// </remarks>
public static partial class SelectionRun
{
    /// <summary>The stream a status input's agreement phase runs.</summary>
    private const string StatusInputStream = "flat-accel-30hz";

    /// <summary>The license scan phase's name, which starts the <c>BuildNotRun</c> reason of a scan that could not run.</summary>
    public const string LicensePhaseName = "license scan";

    /// <summary>The engines whose builds are native, with <c>outcomes.json</c> files.</summary>
    private static readonly string[] NativeEngines = [EngineCatalog.Jolt, EngineCatalog.Rapier];

    /// <summary>The host publish of <paramref name="engine"/>: its name capitalised, as <c>publish-host.sh</c> takes it.</summary>
    public static string HostOf(string engine)
    {
        ArgumentException.ThrowIfNullOrEmpty(engine);
        return char.ToUpperInvariant(engine[0]) + engine[1..];
    }

    /// <summary>The reason of each criterion of a Rapier whose phase 1 had no input to read.</summary>
    public const string FitCheckNoInput = "not evaluated: the selection run was given no fit-check input, so phase 1 did not run (vehicles fitcheck writes the input, tasks.md T175)";

    /// <summary>The reason of each criterion of a Rapier whose run left phase 1 out of its phases.</summary>
    public const string FitCheckNotRun = "not evaluated: the selection run's phases leave out the fit check";

    // ------------------------------------------------------------------------- phase 1: fit check

    /// <summary>Whether <paramref name="candidate"/> is Rapier, the one candidate phase 1 runs for.</summary>
    private static bool IsRapier(SelectionCandidate candidate) => string.Equals(candidate.Engine, EngineCatalog.Rapier, StringComparison.Ordinal);

    /// <summary>
    /// Phase 1 for <paramref name="candidate"/>: null for any candidate but Rapier; Rapier's input verdicts and scan when the
    /// phase is run with an input; else not run, every criterion not evaluated with why.
    /// </summary>
    private static FitCheckOutcome? FitCheckPhase(SelectionCandidate candidate, SelectionPhases phases, FitCheckFile? input)
    {
        if (!IsRapier(candidate))
        {
            return null;
        }

        if ((phases & SelectionPhases.FitCheck) == 0)
        {
            return new FitCheckOutcome(false, FitCheckResult.NotRun(FitCheckNotRun), null);
        }

        if (input is null)
        {
            return new FitCheckOutcome(false, FitCheckResult.NotRun(FitCheckNoInput), null);
        }

        var license = new Dictionary<string, LicenseResult>(StringComparer.Ordinal)
        {
            [BuildScan.ServerTarget] = input.ServerLicense,
            [BuildScan.BrowserTarget] = input.BrowserLicense,
        };
        return new FitCheckOutcome(true, input.FitCheck, license);
    }

    /// <summary>
    /// A Rapier whose fit check failed or did not run: NotTested in every mode, so every phase of the run but
    /// <paramref name="ran"/> is skipped with that reason, its checks <c>NotRun</c> and its measurements unmeasured with it.
    /// </summary>
    private static CandidateResult FitCheckFailed(CandidateResult result, RunContext context, SelectionPhases ran)
    {
        var reason = SkippedReason(result);
        return result with
        {
            Checks = [.. Scenarios.Select(scenario => NotRun(scenario, reason))],
            ServerReason = reason,
            Browser = Unmeasured(reason),
            SkippedPhases = result.SkippedPhases | (context.Phases & ~ran)
                | SelectionPhases.Agreement | SelectionPhases.Windowed | SelectionPhases.Measurements,
        };
    }

    /// <summary><paramref name="candidate"/>'s plan from the run's <paramref name="phases"/> and its phase 1 (see the remarks).</summary>
    private static CandidatePlan PlanOf(SelectionCandidate candidate, SelectionPhases phases, FitCheckOutcome? fitCheck)
    {
        if (fitCheck is { } outcome && !outcome.FitCheck.Passed)
        {
            // Phase 1 decided Rapier: a failed fit check plans phase 1 alone, one that did not run the run's phases 1 and 3.
            var decided = outcome.Ran ? SelectionPhases.FitCheck : phases & (SelectionPhases.FitCheck | SelectionPhases.License);
            return new CandidatePlan(candidate.Name, decided, [], [], []);
        }

        var planned = IsRapier(candidate) ? phases : phases & ~SelectionPhases.FitCheck;
        var scenarios = new List<string>();
        if ((planned & SelectionPhases.ServerChecks) != 0)
        {
            scenarios.AddRange(VehicleChecks.Scenarios);
        }

        if ((planned & SelectionPhases.LockTest) != 0)
        {
            scenarios.Add(LockScenario);
        }

        var agreement = (planned & SelectionPhases.Agreement) == 0
            ? []
            : StatusTable.Modes.SelectMany(mode => StatusTable.RequiredBuilds(mode).Select(build => new PlannedBuild(mode, build))).ToArray();
        var measurements = new List<PlannedMeasurement>();
        if ((planned & SelectionPhases.Measurements) != 0)
        {
            measurements.AddRange(ServerMeasurement.Counts.Select(vehicles => new PlannedMeasurement(ServerBuild, null, null, vehicles)));
            foreach (var mode in StatusTable.Modes)
            {
                measurements.Add(new PlannedMeasurement("download", mode, null, null));
                measurements.Add(new PlannedMeasurement("startup", mode, null, null));
                measurements.AddRange(BrowserMeasurement.Runtimes.SelectMany(runtime =>
                    BrowserMeasurement.Counts.Select(vehicles => new PlannedMeasurement("stepCost", mode, runtime, vehicles))));
            }
        }

        return new CandidatePlan(candidate.Name, planned, scenarios, agreement, measurements);
    }

    // ------------------------------------------------------------------------- phase 2: build outcomes

    /// <summary>Phase 2: the native and host build outcomes, each <c>Built</c> one checked against the pin file's fingerprint.</summary>
    private static CandidateResult BuildOutcomes(RunUnit unit, RunContext context, CandidateResult result)
    {
        var engine = unit.Candidate.Engine;
        var expected = context.Fingerprints.GetValueOrDefault(engine);
        var builds = new List<BuildOutcome>();
        var unproduced = new List<UnproducedMode>();
        var nativeRelative = $"{engine}/outcomes.json";
        if (ResolveFile(unit, context.Engines, "engines", nativeRelative) is { } nativeFile)
        {
            builds.AddRange(NativeOutcomes(context, nativeFile, nativeRelative, expected));
        }
        else if (NativeEngines.Contains(engine, StringComparer.Ordinal))
        {
            builds.Add(new BuildOutcome
            {
                Build = ServerBuild,
                Target = ServerBuild,
                Outcome = BuildOutcomeKind.BuildNotRun,
                Reason = $"--engines holds no {nativeRelative}",
            });
        }

        var host = HostOf(engine);
        foreach (var mode in StatusTable.Modes)
        {
            var relative = $"{host}/{mode}/outcome.json";
            var withheld = unit.Input?.BuildMutation is { Mutation: BuildMutation.Unpublished } mutation && mutation.Modes.Contains(mode, StringComparer.Ordinal);
            if (withheld || ResolveFile(unit, context.Publish, "publish", relative) is not { } file)
            {
                unproduced.Add(new UnproducedMode(mode, $"{BrowserHostTarget} {mode}", $"--publish holds no {relative}, so the mode was not published"));
                continue;
            }

            builds.Add(HostOutcome(context, file, relative, mode, expected));
        }

        return result with { Builds = builds, UnproducedModes = unproduced };
    }

    /// <summary>An <c>outcomes.json</c>'s entries, or the server build <c>BuildNotRun</c> when the file cannot be read.</summary>
    private static List<BuildOutcome> NativeOutcomes(RunContext context, string file, string relative, string? expected)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(file));
            return [.. document.RootElement.EnumerateArray().Select(entry =>
            {
                var build = entry.GetProperty("build").GetString()!;
                return Outcome(context, entry, build, build, null, expected);
            })];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            return [new BuildOutcome { Build = ServerBuild, Target = ServerBuild, Outcome = BuildOutcomeKind.BuildNotRun, Reason = Sanitize(context, $"--engines {relative} cannot be read: {ex.Message}") }];
        }
    }

    /// <summary>A host's <c>outcome.json</c>, or the host build <c>BuildNotRun</c> when the file cannot be read.</summary>
    private static BuildOutcome HostOutcome(RunContext context, string file, string relative, string mode, string? expected)
    {
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(file));
            var entry = document.RootElement;
            return Outcome(context, entry, entry.GetProperty("build").GetString()!, BrowserHostTarget, mode, expected);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            return new BuildOutcome
            {
                Build = $"{BrowserHostTarget} {mode}",
                Target = BrowserHostTarget,
                Mode = mode,
                Outcome = BuildOutcomeKind.BuildNotRun,
                Reason = Sanitize(context, $"--publish {relative} cannot be read: {ex.Message}"),
            };
        }
    }

    /// <summary>
    /// One outcome entry, a <c>Built</c> one whose fingerprint is not <paramref name="expected"/> read as <c>BuildFailed</c>
    /// at step <c>fingerprint</c>. Its step and last lines are written as the run writes every string it copies
    /// (<see cref="Sanitize"/>): a compiler's absolute paths and a build's clock times do not reach the report, and the
    /// lines keep their number and order.
    /// </summary>
    /// <exception cref="InvalidOperationException">A member is of the wrong type.</exception>
    /// <exception cref="ArgumentException">The outcome is not <c>Built</c>, <c>BuildFailed</c> or <c>BuildTimedOut</c>.</exception>
    private static BuildOutcome Outcome(RunContext context, JsonElement entry, string build, string target, string? mode, string? expected)
    {
        var outcomeText = entry.GetProperty("outcome").GetString();
        var kind = outcomeText switch
        {
            nameof(BuildOutcomeKind.Built) => BuildOutcomeKind.Built,
            nameof(BuildOutcomeKind.BuildFailed) => BuildOutcomeKind.BuildFailed,
            nameof(BuildOutcomeKind.BuildTimedOut) => BuildOutcomeKind.BuildTimedOut,
            _ => throw new ArgumentException($"outcome \"{outcomeText}\" is not Built, BuildFailed or BuildTimedOut"),
        };
        var step = entry.TryGetProperty("step", out var s) && s.ValueKind == JsonValueKind.String ? Sanitize(context, s.GetString()!) : null;
        IReadOnlyList<string> lastLines = entry.TryGetProperty("lastLines", out var lines) && lines.ValueKind == JsonValueKind.Array
            ? [.. lines.EnumerateArray().Select(line => Sanitize(context, line.GetString()!))]
            : [];
        double? seconds = entry.TryGetProperty("seconds", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetDouble() : null;
        if (kind == BuildOutcomeKind.Built)
        {
            var recorded = entry.TryGetProperty("fingerprint", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
            if (expected is null || !string.Equals(recorded, expected, StringComparison.Ordinal))
            {
                (kind, step, lastLines) = (BuildOutcomeKind.BuildFailed, FingerprintStep, [$"recorded {recorded ?? "none"}; the pin file's is {expected ?? "none"}"]);
            }
        }

        return new BuildOutcome { Build = build, Target = target, Mode = mode, Outcome = kind, Step = step, LastLines = lastLines, Seconds = seconds };
    }

    /// <summary>The failing step of a build whose artifact has another identity than its pin file's.</summary>
    private const string FingerprintStep = "fingerprint";

    /// <summary>The status input's file at <paramref name="relative"/> under its <paramref name="overlay"/> folder, else the run's; null when neither exists.</summary>
    private static string? ResolveFile(RunUnit unit, string? runFolder, string overlay, string relative)
    {
        if (unit.Input is { } input && Path.Combine([input.Folder, overlay, .. relative.Split('/')]) is var own && File.Exists(own))
        {
            return own;
        }

        return runFolder is not null && Path.Combine([runFolder, .. relative.Split('/')]) is var path && File.Exists(path) ? path : null;
    }

    /// <summary>The status input's folder at <paramref name="relative"/> under its <paramref name="overlay"/> folder, else the run's, which may not exist.</summary>
    private static string? ResolveFolder(RunUnit unit, string? runFolder, string overlay, string relative)
    {
        if (unit.Input is { } input && Path.Combine([input.Folder, overlay, .. relative.Split('/')]) is var own && Directory.Exists(own))
        {
            return own;
        }

        return runFolder is null ? null : Path.Combine([runFolder, .. relative.Split('/')]);
    }

    // ------------------------------------------------------------------------- phase 3: license

    /// <summary>Phase 3: each target's inventory, from its build outputs or a status input's file, classified with the boundary.</summary>
    private static CandidateResult LicensePhase(RunUnit unit, RunContext context, CandidateResult result)
    {
        var inputs = context.License!;
        var engine = unit.Candidate.Engine;
        var license = new Dictionary<string, LicenseResult>(StringComparer.Ordinal);
        var failures = new List<PhaseFailure>(result.PhaseFailures);
        foreach (var target in Inventory.Targets)
        {
            try
            {
                var replaced = unit.Input is { } input ? Path.Combine(input.Folder, "license", target + ".inventory.json") : null;
                Inventory inventory;
                if (replaced is not null && File.Exists(replaced))
                {
                    inventory = Inventory.Parse(File.ReadAllText(replaced));
                }
                else if (target == BuildScan.ServerTarget)
                {
                    var folder = ResolveFolder(unit, context.Engines, "engines", $"{engine}/server");
                    inventory = folder is not null && BuildScan.HasServerInputs(folder)
                        ? BuildScan.Server(engine, folder, inputs.Packages, context.Root, inputs.Overrides)
                        : new Inventory(engine, target, []);
                }
                else
                {
                    var folder = ResolveFolder(unit, context.Publish, "publish", $"{HostOf(engine)}/{StatusTable.Modes[0]}");
                    inventory = folder is not null && BuildScan.HasBrowserInputs(folder)
                        ? BuildScan.Browser(engine, folder, inputs.Packages, context.Root, inputs.Overrides)
                        : new Inventory(engine, target, []);
                }

                license[target] = LicenseClassifier.Classify(inventory, inputs.Boundary);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException
                or JsonException or KeyNotFoundException or InvalidOperationException)
            {
                // The target stays out of License, which the report writes as null beside this BuildNotRun reason.
                failures.Add(new PhaseFailure(LicensePhaseName, target, Sanitize(context, ex.Message)));
            }
        }

        return result with { License = license, PhaseFailures = failures };
    }

    // ------------------------------------------------------------------------- phase 7: agreement

    /// <summary>Phase 7: prepare, each required build's runner, and compare.</summary>
    private static CandidateResult AgreementPhase(RunUnit unit, RunContext context, CandidateResult result)
    {
        var candidate = unit.Candidate;
        var agreement = new List<BuildResult>();
        var resets = new List<ResetResult>();
        void NotRunAll(IEnumerable<(string Mode, string Build)> builds, string reason)
        {
            foreach (var (mode, build) in builds)
            {
                agreement.Add(new BuildResult { Mode = mode, Build = build, Result = PerBuildResult.NotRun, Reason = reason });
            }
        }

        var allBuilds = StatusTable.Modes.SelectMany(mode => StatusTable.RequiredBuilds(mode).Select(build => (Mode: mode, Build: build))).ToArray();
        if (candidate.Fault is { } fault && !EngineIdentityFingerprint.PreservesIdentity(fault))
        {
            NotRunAll(allBuilds, $"{AgreementPhaseName}: agreement prepare takes only the browser faults; --fault {fault} changes the fixture's identity");
            return result with { Agreement = agreement };
        }

        var work = Path.Combine(unit.Work, "agreement");
        List<string> prepare = ["agreement", "prepare", "--engine", candidate.Engine, "--work", work];
        if (candidate.Fault is { } browserFault)
        {
            prepare.AddRange(["--fault", browserFault]);
        }

        if (unit.Input is not null)
        {
            var streams = Path.Combine(unit.Work, "agreement-streams");
            Directory.CreateDirectory(streams);
            File.Copy(StatusInputs.BaseStreamPath(context.Root, StatusInputStream), Path.Combine(streams, StatusInputStream + ".mmrs"), overwrite: true);
            prepare.AddRange(["--streams", streams, "--seeds", "none"]);
        }

        var environment = CandidateEnvironment(candidate, context.Environment);
        var prepared = Launch(context, candidate, AgreementPhaseName, prepare, environment, AgreementTimeout);
        if (prepared.TimedOut || prepared.ExitCode != 0)
        {
            var failure = Failure(context, AgreementPhaseName, prepare, prepared, AgreementTimeout);
            NotRunAll(allBuilds, $"{failure.Phase}: {failure.Reason}");
            return result with { Agreement = agreement };
        }

        StreamCounts counts;
        try
        {
            counts = ManifestCounts(work);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            NotRunAll(allBuilds, Sanitize(context, $"{AgreementPhaseName}: the prepared manifest cannot be read: {ex.Message}"));
            return result with { Agreement = agreement };
        }

        var ran = new List<(string Mode, string Build)>();
        foreach (var mode in StatusTable.Modes)
        {
            if (HostNotBuilt(result, context, mode) is { } why)
            {
                NotRunAll(StatusTable.RequiredBuilds(mode).Select(build => (mode, build)), why);
                continue;
            }

            foreach (var build in StatusTable.RequiredBuilds(mode))
            {
                if (unit.Input?.BuildMutation is { Mutation: BuildMutation.RunnerNotRun } withheld && withheld.Build == build)
                {
                    NotRunAll([(mode, build)], $"its runner was not started: the status input {unit.Input.Name} withholds it");
                    continue;
                }

                var run = context.Runner.Run(new AgreementRunRequest
                {
                    Candidate = candidate.Name,
                    Engine = candidate.Engine,
                    Mode = mode,
                    Build = build,
                    WorkDirectory = work,
                    RepositoryRoot = context.Root,
                    PublishDirectory = ResolveFolder(unit, context.Publish, "publish", $"{HostOf(candidate.Engine)}/{mode}"),
                    Environment = environment,
                });
                if (run.Ran)
                {
                    ran.Add((mode, build));
                }
                else
                {
                    NotRunAll([(mode, build)], Sanitize(context, run.Reason ?? "the runner did not run it"));
                }
            }
        }

        if (ran.Count == 0)
        {
            return result with { Agreement = agreement };
        }

        List<string> compare = ["agreement", "compare", "--work", work, "--require", string.Join(',', ran.Select(r => r.Build))];
        var compared = Launch(context, candidate, AgreementPhaseName, compare, environment, AgreementTimeout);
        IReadOnlyDictionary<string, CompareOutcome> outcomes;
        try
        {
            outcomes = compared.TimedOut || compared.ExitCode is not (0 or 1)
                ? throw new InvalidDataException(Failure(context, AgreementPhaseName, compare, compared, AgreementTimeout).Reason)
                : CompareOutcomes(work);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            NotRunAll(ran, Sanitize(context, $"{AgreementPhaseName}: {ex.Message}"));
            return result with { Agreement = agreement };
        }

        foreach (var (mode, build) in ran)
        {
            if (!outcomes.TryGetValue(build, out var outcome) || outcome.Status == "NotRun")
            {
                NotRunAll([(mode, build)], $"{AgreementPhaseName}: agreement compare found no files of the build");
                continue;
            }

            agreement.Add(new BuildResult
            {
                Mode = mode,
                Build = build,
                Result = outcome.Record is null ? PerBuildResult.Match : PerBuildResult.Diverged,
                Streams = counts,
                Divergence = outcome.Record,
            });
            resets.Add(new ResetResult
            {
                Mode = mode,
                Build = build,
                Result = outcome.Reset is null ? PerBuildResult.Match : PerBuildResult.Diverged,
                Divergence = outcome.Reset,
            });
        }

        return result with { Agreement = agreement, Reset = resets };
    }

    /// <summary>Why <paramref name="mode"/>'s required builds cannot run because its host publish did not build, or null.</summary>
    private static string? HostNotBuilt(CandidateResult result, RunContext context, string mode)
    {
        if ((context.Phases & SelectionPhases.BuildOutcomes) == 0)
        {
            return null;
        }

        if (result.UnproducedModes.Any(u => u.Mode == mode))
        {
            return $"its {BrowserHostTarget} {mode} build was not produced";
        }

        var host = result.Builds.FirstOrDefault(b => b.Target == BrowserHostTarget && b.Mode == mode);
        return host is null || host.Outcome == BuildOutcomeKind.Built ? null : $"its {BrowserHostTarget} {mode} build is {host.Outcome}";
    }

    /// <summary>The prepared manifest's named (<c>committed</c>) and generated stream counts.</summary>
    private static StreamCounts ManifestCounts(string work)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(work, "manifest.json")));
        var origins = document.RootElement.GetProperty("streams").EnumerateArray().Select(stream => stream.GetProperty("origin").GetString()).ToArray();
        return new StreamCounts(origins.Count(o => o == "committed"), origins.Count(o => o == "generated"));
    }

    /// <summary>A build's comparison read from <c>report/agreement.json</c>: its status, its first record divergence and its first reset divergence.</summary>
    private sealed record CompareOutcome(string Status, RecordDivergence? Record, ResetDivergence? Reset);

    /// <summary>Each build's comparison in <c>&lt;work&gt;/report/agreement.json</c>, the fields of its first divergence from its report file.</summary>
    private static Dictionary<string, CompareOutcome> CompareOutcomes(string work)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(work, "report", "agreement.json")));
        var outcomes = new Dictionary<string, CompareOutcome>(StringComparer.Ordinal);
        foreach (var build in document.RootElement.GetProperty("builds").EnumerateArray())
        {
            var name = build.GetProperty("build").GetString()!;
            var status = build.GetProperty("status").GetString()!;
            if (status == "NotRun")
            {
                outcomes[name] = new CompareOutcome(status, null, null);
                continue;
            }

            RecordDivergence? record = null;
            if (build.GetProperty("diverged").EnumerateArray().FirstOrDefault() is { ValueKind: JsonValueKind.Object } diverged)
            {
                var report = diverged.GetProperty("report").GetString()!;
                record = new RecordDivergence(
                    diverged.GetProperty("stream").GetString()!,
                    diverged.GetProperty("step").GetUInt32(),
                    FieldsOf(Path.Combine([work, .. report.Split('/')])));
            }

            ResetDivergence? reset = null;
            if (build.TryGetProperty("resetDiverged", out var resets) && resets.EnumerateArray().FirstOrDefault() is { ValueKind: JsonValueKind.Object } first)
            {
                reset = new ResetDivergence(first.GetProperty("stream").GetString()!, first.GetProperty("restartStep").GetUInt32(), first.GetProperty("firstDifferingStep").GetUInt32());
            }

            if (status == "Diverged" && record is null && reset is null)
            {
                // The cross-build tables differed: no stream names the divergence.
                var mismatch = build.GetProperty("tables").GetProperty("firstMismatch").GetString() ?? "the tables differ";
                record = new RecordDivergence("tables", 0, [mismatch]);
            }

            outcomes[name] = new CompareOutcome(status, record, reset);
        }

        return outcomes;
    }

    /// <summary>
    /// The field paths a divergence report lists: each <c>  &lt;path&gt;  server …</c> line after its <c>  &lt;n&gt; field(s)
    /// differ(s)</c> line, in its order (the hash lines before it name no field).
    /// </summary>
    private static string[] FieldsOf(string reportFile)
    {
        if (!File.Exists(reportFile))
        {
            return [];
        }

        var lines = File.ReadAllLines(reportFile);
        var counted = Array.FindIndex(lines, line => FieldCountLine().IsMatch(line));
        return counted < 0
            ? []
            : [.. lines.Skip(counted + 1).Select(line => FieldLine().Match(line)).Where(match => match.Success).Select(match => match.Groups["path"].Value)];
    }

    [GeneratedRegex(@"^  [0-9]+ (?:field differs|fields differ)$", RegexOptions.CultureInvariant)]
    private static partial Regex FieldCountLine();

    [GeneratedRegex(@"^  (?<path>[A-Za-z][A-Za-z0-9_.\[\]]*)  server ", RegexOptions.CultureInvariant)]
    private static partial Regex FieldLine();

    // ------------------------------------------------------------------------- phase 8: windowed runs and divergence

    /// <summary>The divergence phase's name, on its children.</summary>
    public const string DivergencePhaseName = "divergence";

    /// <summary>How long one mode's <c>vehicles divergence</c> may take for one candidate.</summary>
    public static readonly TimeSpan DivergenceTimeout = TimeSpan.FromMinutes(15);

    /// <summary>
    /// Phase 8: per mode, <c>vehicles divergence</c> over the agreement's work directory for the mode's builds that ran, its
    /// results read back; a mode whose child failed has none.
    /// </summary>
    private static CandidateResult DivergencePhase(RunUnit unit, RunContext context, CandidateResult result)
    {
        var candidate = unit.Candidate;
        var work = Path.Combine(unit.Work, "agreement");
        var file = Path.Combine([work, .. DivergenceResultJson.WorkFile.Split('/')]);
        var environment = CandidateEnvironment(candidate, context.Environment);
        var divergence = new List<DivergenceResult>();
        foreach (var mode in StatusTable.Modes)
        {
            var builds = StatusTable.RequiredBuilds(mode)
                .Where(build => result.Agreement.Any(r => r.Mode == mode && r.Build == build && r.Result != PerBuildResult.NotRun))
                .ToArray();
            if (builds.Length == 0)
            {
                continue;
            }

            // A mode's results are never another mode's left behind.
            if (File.Exists(file))
            {
                File.Delete(file);
            }

            List<string> args = ["vehicles", "divergence", "--work", work, "--require", string.Join(',', builds)];
            var measured = Launch(context, candidate, DivergencePhaseName, args, environment, DivergenceTimeout);
            if (measured.TimedOut || measured.ExitCode is not (0 or 1) || !File.Exists(file))
            {
                continue;
            }

            try
            {
                divergence.AddRange(DivergenceResultJson.Read(File.ReadAllText(file))
                    .Where(r => r.Mode == mode && builds.Contains(r.Build, StringComparer.Ordinal)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // A file that cannot be read gives the mode no result, as a failed child does.
            }
        }

        return result with { Divergence = divergence };
    }

    /// <summary>A stream-fault status input's streams: a copy of the fixture's committed streams with the mutation applied.</summary>
    private static string MutatedStreams(RunUnit unit, RunContext context, StreamMutation mutation)
    {
        var source = EngineCatalog.StreamsFolder(EngineCatalog.Fixture, context.Root);
        var target = Path.Combine(unit.Work, "streams");
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source, "*.mmrs"))
        {
            var bytes = File.ReadAllBytes(file);
            var name = Path.GetFileNameWithoutExtension(file);
            File.WriteAllBytes(Path.Combine(target, Path.GetFileName(file)), name == mutation.Base ? mutation.Apply(bytes) : bytes);
        }

        return target;
    }
}
