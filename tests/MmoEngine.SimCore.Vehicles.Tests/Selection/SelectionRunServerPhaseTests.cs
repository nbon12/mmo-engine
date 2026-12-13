using System.Collections;
using System.Collections.Concurrent;
using System.Text.Json;
using MmoEngine.SimCore.Cli.Commands;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Fixture;
using MmoEngine.SimCore.Vehicles.Selection.Locks;
using MmoEngine.SimCore.Vehicles.Selection.Orchestration;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Server.Checks;
using Serilog.Core;

namespace MmoEngine.SimCore.Vehicles.Tests.Selection;

/// <summary>
/// The selection run's server-side phases (specs/016-vehicle-physics-selection/contracts/selection-report.md, "How the
/// report is produced", phases 4 to 6, and #statuses; tasks.md T063, T078). US1 scenario 13: "Given the fixture
/// engine with one fault from its fault table (FR-035), for example a drive force that overshoots the top speed by
/// 3%, When the checks run through the selection's harness, Then the fixture engine is Failed in every build mode.
/// Its reason gives the code for the check the fault targets, that check's scenario and the measured value. For the
/// overshoot the reason is <c>BehaviorCheckFailed</c>, US1 scenario 1, 3.0%. Every other check passes, the fixture
/// engine is not Qualified, and every other engine in the run is still evaluated." And Bepu's vector pin (FR-001,
/// research R8): the run sets <c>DOTNET_PreferredVectorBitWidth=128</c> on the child processes that step Bepu only.
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contracts, settled here (tasks.md T063, T078; Phase 4's
/// <c>SelectionRunInputTests</c> extends the same run), in <c>MmoEngine.SimCore.Vehicles.Selection.Orchestration</c>:
/// </para>
/// <list type="bullet">
/// <item><c>SelectionCandidate(string Name, string Engine, string? Fault = null)</c>: one candidate of a run, its name
/// in the report (<c>candidate</c>), its <c>--engine</c> name (<see cref="EngineCatalog.Names"/>) and its
/// <c>--fault</c> (the fixture only; null for the pin file's own <c>fault</c>).</item>
/// <item><c>SelectionRunOptions</c>, init-only: <c>RepositoryRoot</c> (the committed pin files, configurations,
/// content and streams are read under it, and the children run in it), <c>WorkDirectory</c> (<c>--work</c>, absent
/// or empty; each candidate's files go under <c>&lt;work&gt;/&lt;candidate&gt;/</c>), <c>RunnerClass</c> (the
/// report's <c>runnerClass</c>, which <c>vehicles select run</c> takes from <c>MMO_RUNNER_CLASS</c>),
/// <c>Candidates</c> (default: <c>bepu</c>, <c>jolt</c>, <c>rapier</c> and the fixture pair) and <c>Phases</c>, a
/// <c>[Flags]</c> enum <c>SelectionPhases</c> (default <c>All</c>) whose <c>ServerSide</c> value runs exactly phases 4
/// to 6, the server checks, the lock test and the allocation evidence, and no build-outcome, license, agreement,
/// windowed, measurement or parallel-evidence phase, so a later phase never changes what these tests see.</item>
/// <item><c>IChildProcessLauncher</c>, the run's seam for every child process: <c>ChildProcessResult
/// Run(ChildProcessRequest request)</c>. <c>ChildProcessRequest</c> carries at least <c>Candidate</c> (the
/// <c>SelectionCandidate.Name</c> whose phase starts the child) and <c>Environment</c>, an
/// <c>IReadOnlyDictionary&lt;string, string&gt;</c> holding the child's whole environment: the run's own
/// environment with the candidate's entries applied (Bepu's adds <c>DOTNET_PreferredVectorBitWidth=128</c>; every
/// other candidate's removes that variable, which this test process has from <c>vehicles.runsettings</c>), so the
/// launcher sets exactly it and the run's own environment is never changed. <c>ChildProcessResult(int ExitCode,
/// string Stdout, string Stderr, bool TimedOut)</c> is what the child did. <c>ChildProcessLauncher</c>, with a
/// parameterless constructor, is the production launcher; the children run <c>simcore</c> as
/// <c>dotnet &lt;AppContext.BaseDirectory&gt;/simcore.dll</c>, the running command's own. The tests construct it with
/// the shipped <c>simcore.dll</c> (<see cref="SimcoreCli.ShippedSimcore"/>, tasks.md T133a), because the copy beside the
/// tests is the one <c>coverlet.collector</c> instruments in place when they run with coverage.</item>
/// <item><c>SelectionRun.Run(SelectionRunOptions options, IChildProcessLauncher launcher, TextWriter stdout,
/// TextWriter stderr)</c> returns a <c>SelectionRunResult</c> with <c>ExitCode</c> (FR-037: 0 whenever every
/// candidate has a status in every mode) and <c>Candidates</c>, one <c>CandidateResult</c> per candidate, whose
/// <c>Candidate</c> is its name and whose <c>Checks</c> hold exactly one <see cref="CheckResult"/> per US1 scenario 1
/// to 12, in scenario order (the report's <c>checks[]</c>; US1.12 from the lock test), as the check tests define
/// them (<c>AccelerationCheckTests</c>, <c>ServerResetCheckTests</c>, <c>RejectionCheckTests</c>).</item>
/// <item><c>StatusTable.Decide(CandidateResult result, string mode)</c> (contracts/selection-report.md#statuses), for
/// <c>interp-prebuilt</c>, <c>interp-relinked</c> or <c>aot</c>, returns a <c>ModeStatus</c> whose <c>Status</c> is a
/// <c>CandidateStatus</c> (<c>Qualified</c>, <c>Diverged</c>, <c>Failed</c>, <c>NotBuilt</c>, <c>NotTested</c>,
/// <c>LicenseBlocked</c>) and whose <c>Reasons</c> are <c>StatusReason(string Code, JsonObject Details)</c>, the
/// report's <c>{code, details}</c> with exactly the contract's detail members for the code. <c>StepFaulted</c>'s
/// <c>fault</c> is 015's description of the step fault, <c>&lt;code&gt; at &lt;path&gt;</c>, as
/// <c>StepFaultException</c> writes it (<c>VehicleOutOfBounds at vehicles[0].position.x</c>).</item>
/// </list>
/// <para>
/// A server-side condition holds in every mode, and the agreement phase of a candidate whose server-side status is
/// Failed is skipped without a reason, so the faulted fixture is Failed in all three modes with its server-side
/// reasons only. The unfaulted fixture's later phases do not run in a <c>ServerSide</c> run, so its status is
/// asserted only to be other than Failed; that its checks ran, passed and left it no server-side reason is asserted
/// in full.
/// </para>
/// </remarks>
public sealed class SelectionRunServerPhaseTests(SelectionRunServerPhaseRun run) : IClassFixture<SelectionRunServerPhaseRun>
{
    private const string Fixture = "fixture";
    private const string FaultedFixture = "fixture-faulted";
    private const string WeakBrake = "weak-brake";
    private const string VectorPinVariable = "DOTNET_PreferredVectorBitWidth";
    private const string VectorPinValue = "128";

    private const string BehaviorCheckFailed = "BehaviorCheckFailed";
    private const string ServerNotReproducible = "ServerNotReproducible";
    private const string ResetNotEquivalent = "ResetNotEquivalent";
    private const string RejectionNotNeutral = "RejectionNotNeutral";
    private const string StepFaulted = "StepFaulted";
    private const string CoverageNotMet = "CoverageNotMet";

    /// <summary>The three build modes, in the report's order (FR-018).</summary>
    private static readonly string[] Modes = ["interp-prebuilt", "interp-relinked", "aot"];

    /// <summary>The report's <c>checks[]</c> scenarios, in order: US1 scenarios 1 to 12.</summary>
    private static readonly string[] Scenarios = [.. Enumerable.Range(1, 12).Select(n => $"US1.{n}")];

    /// <summary>FR-037's server-side reasons: each holds in every mode.</summary>
    private static readonly string[] ServerSideReasons =
        [BehaviorCheckFailed, ServerNotReproducible, ResetNotEquivalent, RejectionNotNeutral, "TakesLock", StepFaulted, "StreamNotComparable", CoverageNotMet];

    /// <summary>The 14 named streams every engine's folder commits (data-model.md, Vehicle scenarios).</summary>
    private static readonly string[] NamedStreams =
    [
        "flat-accel-20hz", "flat-accel-30hz", "flat-accel-60hz", "brake-to-stop", "turning-circle", "rolling-terrain", "ramp-jump",
        "collide-head-on", "collide-side", "collide-rear", "pile-up", "thin-wall", "rejected-commands", "characters-and-vehicles",
    ];

    /// <summary>
    /// The contract's details per reason code (contracts/selection-report.md, Reason details): exactly these members.
    /// </summary>
    private static readonly Dictionary<string, string[]> DetailMembers = new(StringComparer.Ordinal)
    {
        [BehaviorCheckFailed] = ["scenario", "measured", "bound"],
        [ServerNotReproducible] = ["stream", "step"],
        [ResetNotEquivalent] = ["stream", "restartStep", "firstDifferingStep"],
        [RejectionNotNeutral] = ["stream", "step"],
        [StepFaulted] = ["stream", "step", "fault"],
        [CoverageNotMet] = ["seed", "condition"],
    };

    /// <summary>
    /// The fault table's model faults that are not identity-preserving (data-model.md, Fixture engine and fault table),
    /// in table order: each with its reason code and the check it targets, or, for a status row no single check owns
    /// (<c>StepFaulted</c>'s two halves and <c>CoverageNotMet</c>), the detail it must name.
    /// </summary>
    private static readonly FaultRow[] AllRows =
    [
        new("overshoot-top-speed", BehaviorCheckFailed, "US1.1"),
        new("weak-brake", BehaviorCheckFailed, "US1.2"),
        new("under-steer", BehaviorCheckFailed, "US1.3"),
        new("sinks-on-slopes", BehaviorCheckFailed, "US1.4"),
        new("sticks-to-ramp", BehaviorCheckFailed, "US1.5"),
        new("vehicles-pass-through", BehaviorCheckFailed, "US1.6"),
        new("no-continuous-collision", BehaviorCheckFailed, "US1.7"),
        new("state-survives-reload", ServerNotReproducible, "US1.9"),
        new("hidden-accumulator", ResetNotEquivalent, "US1.10"),
        new("rejected-command-applied", RejectionNotNeutral, "US1.11"),
        new("non-finite-velocity", StepFaulted, null) { Fault = "NonFinite at vehicles[0].linearVelocity.y" },
        new("drives-out-of-bounds", StepFaulted, null) { Fault = "VehicleOutOfBounds at vehicles[0].position.x" },
        new("coverage-parked", CoverageNotMet, null) { Condition = "every vehicle travels at least 50 m" },
    ];

    /// <summary>One row per model fault that is not identity-preserving, by code.</summary>
    public static TheoryData<string> Faults => [.. AllRows.Select(r => r.Code)];

    /// <summary>
    /// The candidates of <see cref="SelectionRunServerPhaseRun"/>, in order: for each row, in table order, the fixture with
    /// the row's fault (<see cref="FaultedCandidate"/>), then the unfaulted fixture.
    /// </summary>
    internal static IReadOnlyList<SelectionCandidate> SharedRunCandidates { get; } =
        [.. AllRows.Select(r => new SelectionCandidate(FaultedCandidate(r.Code), EngineCatalog.Fixture, r.Code)), new SelectionCandidate(Fixture, EngineCatalog.Fixture)];

    /// <summary>
    /// US1 scenario 13, every model fault that changes the fixture's identity: Given the class's shared run of the
    /// server-side phases (<see cref="SelectionRunServerPhaseRun"/>), whose candidates are, in order, the fixture with each
    /// row's fault (<c>fixture-&lt;code&gt;</c>, <c>--fault &lt;code&gt;</c>) and then the unfaulted fixture (<c>fixture</c>),
    /// so the row's faulted fixture and the unfaulted fixture are among them in that order, through the production
    /// child-process launcher, When the run ends, Then it exits 0; the row's faulted fixture is Failed in
    /// <c>interp-prebuilt</c>, <c>interp-relinked</c> and <c>aot</c> with the same reasons in each, all of the row's code
    /// with exactly the contract's details: for a fault aimed at a check,
    /// exactly one reason, that check's own failure (for the overshoot <c>BehaviorCheckFailed</c>
    /// <c>{scenario: "US1.1", measured: 0.030, bound: 0.02}</c>), that check failing and every other check of US1
    /// scenarios 1 to 12 passing; for <c>drives-out-of-bounds</c> and <c>non-finite-velocity</c>, <c>StepFaulted</c>
    /// <c>{stream, step, fault}</c> naming <c>VehicleOutOfBounds at vehicles[0].position.x</c> and <c>NonFinite at
    /// vehicles[0].linearVelocity.y</c>, every check passing or failing with that fault only; for
    /// <c>coverage-parked</c>, <c>CoverageNotMet</c> naming the seed and <c>every vehicle travels at least 50 m</c>,
    /// every check passing. The unfaulted fixture is still evaluated: its twelve checks ran and passed, and it has no
    /// server-side reason in any mode. The rows are exactly the fixture's model faults that are not
    /// identity-preserving. Each candidate's phases run in their own children under their own work folder, so a row reads
    /// the same checks, statuses and reasons as a run of its two candidates alone would give; one run of fourteen
    /// candidates replaces thirteen runs of two, which ran the unfaulted fixture's identical phases thirteen times
    /// (plan.md, T133a).
    /// </summary>
    [Theory]
    [MemberData(nameof(Faults))]
    public void AFixtureFaultIsFailedInEveryModeAndOthersAreStillEvaluated(string fault)
    {
        var modelFaults = Enum.GetValues<FaultCode>()
            .Select(FaultCodes.Code)
            .Where(code => !EngineIdentityFingerprint.PreservesIdentity(code))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(modelFaults, AllRows.Select(r => r.Code).Order(StringComparer.Ordinal).ToArray());
        var row = AllRows.Single(r => r.Code == fault);
        var candidate = FaultedCandidate(fault);
        var (result, log) = run.Value;

        Assert.True(result.ExitCode == 0, $"the run exited {result.ExitCode}, not 0{log}");
        Assert.Equal(SharedRunCandidates.Select(c => c.Name), result.Candidates.Select(c => c.Candidate));
        Assert.Equal(new[] { candidate, Fixture }, result.Candidates.Select(c => c.Candidate).Where(name => name == candidate || name == Fixture));
        var faulted = result.Candidates.Single(c => c.Candidate == candidate);
        var other = result.Candidates.Single(c => c.Candidate == Fixture);

        // The faulted fixture: Failed in every mode, with the same reasons in each, all of the row's code.
        Assert.Equal(Scenarios, faulted.Checks.Select(c => c.Scenario));
        var statuses = Modes.Select(mode => StatusTable.Decide(faulted, mode)).ToArray();
        Assert.All(statuses, (status, i) => Assert.True(
            status.Status == CandidateStatus.Failed,
            $"{fault}: the faulted fixture is {status.Status} in {Modes[i]}, not Failed: {Describe(status.Reasons)}{log}"));
        var reasons = statuses[0].Reasons;
        Assert.All(statuses, (status, i) => Assert.True(
            Describe(status.Reasons) == Describe(reasons),
            $"{fault}: {Modes[i]}'s reasons {Describe(status.Reasons)} differ from {Modes[0]}'s {Describe(reasons)}"));
        Assert.NotEmpty(reasons);
        Assert.All(reasons, reason =>
        {
            Assert.True(reason.Code == row.Reason, $"{fault}: a reason is {Describe([reason])}, not {row.Reason}");
            Assert.Equal(
                DetailMembers[row.Reason].Order(StringComparer.Ordinal).ToArray(),
                Details(reason).EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        });

        if (row.Target is { } target)
        {
            // A fault aimed at a check: exactly that check fails, and its failure is the one reason.
            Assert.All(faulted.Checks, check => Assert.True(
                check.Verdict == (check.Scenario == target ? CheckVerdict.Fail : CheckVerdict.Pass),
                $"{fault}: {check.Scenario} is {check.Verdict} ({check.Failure}); {target} must fail and every other check pass"));
            var failure = Assert.IsType<CheckFailure>(faulted.Checks.Single(c => c.Scenario == target).Failure);
            Assert.Equal(row.Reason, failure.Reason);
            var details = Details(Assert.Single(reasons));
            switch (row.Reason)
            {
                case BehaviorCheckFailed:
                    Assert.Equal(target, details.GetProperty("scenario").GetString());
                    Assert.Equal(failure.Measured, details.GetProperty("measured").GetDouble());
                    Assert.Equal(failure.Bound, details.GetProperty("bound").GetDouble());
                    break;
                case ServerNotReproducible or RejectionNotNeutral:
                    Assert.Contains(details.GetProperty("stream").GetString(), NamedStreams);
                    Assert.Equal(failure.Stream, details.GetProperty("stream").GetString());
                    Assert.Equal(failure.Step, details.GetProperty("step").GetUInt32());
                    break;
                case ResetNotEquivalent:
                    Assert.Contains(details.GetProperty("stream").GetString(), NamedStreams);
                    Assert.Equal(failure.Stream, details.GetProperty("stream").GetString());
                    Assert.Equal(failure.RestartStep, details.GetProperty("restartStep").GetUInt32());
                    Assert.Equal(failure.Step, details.GetProperty("firstDifferingStep").GetUInt32());
                    Assert.True(
                        details.GetProperty("firstDifferingStep").GetUInt32() > details.GetProperty("restartStep").GetUInt32(),
                        $"{fault}: the first differing step must follow the restart step: {Describe(reasons)}");
                    break;
                default:
                    Assert.Fail($"{fault}: no detail rule for {row.Reason}");
                    break;
            }

            if (fault == "overshoot-top-speed")
            {
                // US1 scenario 13's own example: BehaviorCheckFailed, US1 scenario 1, 3.0%.
                Assert.Equal(0.030, details.GetProperty("measured").GetDouble(), 3);
                Assert.Equal(0.02, details.GetProperty("bound").GetDouble());
            }
        }
        else if (row.Reason == StepFaulted)
        {
            // A step fault: every reason names the fault, its stream and step; a check fails only with that fault.
            Assert.All(reasons, reason =>
            {
                var details = Details(reason);
                Assert.Equal(row.Fault, details.GetProperty("fault").GetString());
                Assert.False(string.IsNullOrEmpty(details.GetProperty("stream").GetString()), $"{fault}: {Describe([reason])} names no stream");
                Assert.True(details.GetProperty("step").TryGetUInt32(out _), $"{fault}: {Describe([reason])} names no step");
            });
            Assert.All(faulted.Checks, check => Assert.True(
                check.Verdict == CheckVerdict.Pass || (check.Verdict == CheckVerdict.Fail && check.Failure?.Reason == StepFaulted),
                $"{fault}: {check.Scenario} is {check.Verdict} ({check.Failure}); a check may fail only with {StepFaulted}"));
        }
        else
        {
            // coverage-parked: every check passes; the generated streams miss their coverage, naming seed and condition.
            Assert.All(faulted.Checks, check => Assert.True(check.Verdict == CheckVerdict.Pass, $"{fault}: {check.Scenario} is {check.Verdict} ({check.Failure}), not Pass"));
            Assert.All(reasons, reason =>
            {
                var details = Details(reason);
                Assert.InRange(details.GetProperty("seed").GetInt32(), 1, 50);
                Assert.False(string.IsNullOrEmpty(details.GetProperty("condition").GetString()), $"{fault}: {Describe([reason])} names no condition");
            });
            Assert.Contains(reasons, reason => Details(reason).GetProperty("condition").GetString() == row.Condition);
        }

        // The unfaulted fixture is still evaluated: its checks ran and passed, and no server-side reason reached it.
        Assert.Equal(Scenarios, other.Checks.Select(c => c.Scenario));
        Assert.All(other.Checks, check => Assert.True(
            check.Verdict == CheckVerdict.Pass && check.Failure is null,
            $"{fault}: the unfaulted fixture's {check.Scenario} is {check.Verdict} ({check.Failure}), not Pass{log}"));
        Assert.All(Modes, mode =>
        {
            var status = StatusTable.Decide(other, mode);
            Assert.True(
                status.Status != CandidateStatus.Failed && !status.Reasons.Any(r => ServerSideReasons.Contains(r.Code, StringComparer.Ordinal)),
                $"{fault}: the unfaulted fixture is {status.Status} in {mode} with {Describe(status.Reasons)}; the fault must not reach it");
        });
    }

    /// <summary>
    /// US1 scenario 12's denial read by the run (FR-034, FR-037): Given a run of the lock test phase only over the
    /// fixture, through a launcher whose <c>vehicles lockcount</c> child answers with exactly what
    /// <c>VehiclesCommand.WriteLockCount</c> prints and returns for a window of 1,000 steps of <c>steady-8</c> after 300
    /// warm-up steps that counted 1,000 <c>System.Threading.Monitor.Enter</c> calls in
    /// <c>LockSiteFixture.Stepper.Step</c> (exit 1), When the run ends, Then it exits 0; the launcher was asked for that
    /// one child; the fixture's US1.12 is Fail <c>TakesLock</c> on <c>steady-8</c> with <c>lockCalls</c> 1000, bound
    /// <c>maxLockCalls</c> 0, naming that function; and the fixture is Failed in <c>interp-prebuilt</c>,
    /// <c>interp-relinked</c> and <c>aot</c> with exactly one reason, <c>TakesLock</c> <c>{function}</c>.
    /// </summary>
    [Fact]
    public void ALockTakenIsFailedTakesLockInEveryMode()
    {
        const string Function = "System.Threading.Monitor.Enter in LockSiteFixture.Stepper.Step";
        var count = LockCountResult.FromCounts(
            EngineCatalog.Fixture,
            "steady-8",
            300,
            1000,
            0,
            [new LockSite("System.Threading.Monitor.Enter", "LockSiteFixture.Stepper.Step")],
            [1000L]);
        using var childStdout = new StringWriter();
        using var childStderr = new StringWriter();
        var childExit = VehiclesCommand.WriteLockCount(EngineCatalog.Fixture, new LockCountRun("steady-8", count, null, null), childStdout, childStderr, Logger.None);
        Assert.Equal(1, childExit);

        using var work = TempDirectories.Create("selection-takes-lock");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var launcher = new ScriptedLauncher(["vehicles", "lockcount"], new ChildProcessResult(childExit, childStdout.ToString(), childStderr.ToString(), TimedOut: false));
        var options = new SelectionRunOptions
        {
            RepositoryRoot = RepoPaths.Root,
            WorkDirectory = work.Path,
            RunnerClass = "vehicles-tests",
            Candidates = [new SelectionCandidate(Fixture, EngineCatalog.Fixture)],
            Phases = SelectionPhases.LockTest,
        };

        var result = SelectionRun.Run(options, launcher, stdout, stderr);

        var log = $"{Environment.NewLine}stdout:{Environment.NewLine}{stdout}{Environment.NewLine}stderr:{Environment.NewLine}{stderr}";
        Assert.True(result.ExitCode == 0, $"the run exited {result.ExitCode}, not 0{log}");
        var request = Assert.Single(launcher.Requests);
        Assert.Equal(["vehicles", "lockcount", "--engine", EngineCatalog.Fixture], request.Arguments);
        var fixture = Assert.Single(result.Candidates);
        Assert.Equal(Scenarios, fixture.Checks.Select(c => c.Scenario));
        var lockCheck = fixture.Checks[^1];
        Assert.Equal(CheckVerdict.Fail, lockCheck.Verdict);
        Assert.Equal("steady-8", lockCheck.Stream);
        Assert.Equal(1000.0, lockCheck.Measured["lockCalls"]);
        Assert.Equal(0.0, lockCheck.Bounds["maxLockCalls"]);
        var failure = Assert.IsType<CheckFailure>(lockCheck.Failure);
        Assert.Equal("TakesLock", failure.Reason);
        Assert.Equal(Function, failure.Function);
        Assert.All(Modes, mode =>
        {
            var status = StatusTable.Decide(fixture, mode);
            Assert.True(status.Status == CandidateStatus.Failed, $"the fixture is {status.Status} in {mode}, not Failed: {Describe(status.Reasons)}{log}");
            var reason = Assert.Single(status.Reasons);
            Assert.Equal("TakesLock", reason.Code);
            Assert.Equal(["function"], Details(reason).EnumerateObject().Select(p => p.Name).ToArray());
            Assert.Equal(Function, Details(reason).GetProperty("function").GetString());
        });
    }

    /// <summary>
    /// FR-037's <c>StepFaulted</c> row ("a step faulted: <c>{stream, step, fault}</c>", Failed) when the step fault stops
    /// the faulted fixture's recording (plan.md, the T062/T063 and T078 decisions: a step fault in a named stream stops
    /// <c>streams record --fault</c> and fails every check that steps that stream): Given a run of the server checks phase
    /// only over the fixture with <c>--fault weak-brake</c>, a model fault, so its streams are recorded first, through a
    /// launcher whose <c>streams record</c> child exits 1 with 015's step-fault line <c>streams record: brake-to-stop: step
    /// 42 faulted: NonFinite at vehicles[0].linearVelocity.y</c>, When the run ends, Then it exits 0; the launcher was
    /// asked for that one child and no <c>vehicles checks</c> child; US1.2, US1.8 and US1.10, the checks that step
    /// <c>brake-to-stop</c>, are Fail <c>StepFaulted</c> on that stream naming that step and fault; every other check of
    /// US1 scenarios 1 to 11 is NotRun with a reason naming the stopped record; there is no phase failure; and the fixture
    /// is Failed, not NotBuilt, in <c>interp-prebuilt</c>, <c>interp-relinked</c> and <c>aot</c> with exactly one reason,
    /// <c>StepFaulted</c> <c>{stream: "brake-to-stop", step: 42, fault: "NonFinite at vehicles[0].linearVelocity.y"}</c>.
    /// </summary>
    [Fact]
    public void AStepFaultThatStopsTheRecordIsFailedStepFaultedInEveryMode()
    {
        const string Stream = "brake-to-stop";
        const string Fault = "NonFinite at vehicles[0].linearVelocity.y";
        var (result, launcher, log) = RunServerChecksWithRecordAnswer(
            "selection-record-fault",
            new ChildProcessResult(1, string.Empty, $"streams record: {Stream}: step 42 faulted: {Fault}\n", TimedOut: false));

        Assert.True(result.ExitCode == 0, $"the run exited {result.ExitCode}, not 0{log}");
        var request = Assert.Single(launcher.Requests);
        Assert.Equal(["streams", "record", "--engine", EngineCatalog.Fixture, "--fault", WeakBrake, "--all"], request.Arguments.Take(7));
        var fixture = Assert.Single(result.Candidates);
        Assert.Empty(fixture.PhaseFailures);
        Assert.Equal(Scenarios, fixture.Checks.Select(c => c.Scenario));
        string[] stepping = ["US1.2", "US1.8", "US1.10"];
        foreach (var check in fixture.Checks.Take(11))
        {
            if (stepping.Contains(check.Scenario, StringComparer.Ordinal))
            {
                Assert.True(check.Verdict == CheckVerdict.Fail, $"{check.Scenario} is {check.Verdict}, not Fail{log}");
                Assert.Equal(Stream, check.Stream);
                var failure = Assert.IsType<CheckFailure>(check.Failure);
                Assert.Equal(StepFaulted, failure.Reason);
                Assert.Equal(Stream, failure.Stream);
                Assert.Equal(42u, failure.Step);
                Assert.Equal(Fault, failure.Fault);
            }
            else
            {
                Assert.True(check.Verdict == CheckVerdict.NotRun, $"{check.Scenario} is {check.Verdict}, not NotRun{log}");
                Assert.Contains($"stopped at {Stream} step 42", check.NotRunReason, StringComparison.Ordinal);
            }
        }

        Assert.All(Modes, mode =>
        {
            var status = StatusTable.Decide(fixture, mode);
            Assert.True(status.Status == CandidateStatus.Failed, $"the fixture is {status.Status} in {mode}, not Failed: {Describe(status.Reasons)}{log}");
            var reason = Assert.Single(status.Reasons);
            Assert.Equal(StepFaulted, reason.Code);
            Assert.Equal(DetailMembers[StepFaulted], Details(reason).EnumerateObject().Select(p => p.Name).ToArray());
            Assert.Equal(Stream, Details(reason).GetProperty("stream").GetString());
            Assert.Equal(42u, Details(reason).GetProperty("step").GetUInt32());
            Assert.Equal(Fault, Details(reason).GetProperty("fault").GetString());
        });
    }

    /// <summary>
    /// The boundary of <see cref="AStepFaultThatStopsTheRecordIsFailedStepFaultedInEveryMode"/> (contracts/selection-report.md,
    /// How the report is produced: a child that crashes is its phase's <c>BuildNotRun</c>): Given the same run, When the
    /// <c>streams record</c> child exits 1 with no step-fault line on stderr, Then it is the phase's failure: the fixture is
    /// NotBuilt in every mode with exactly one reason, <c>BuildNotRun</c> for the <c>server</c> build, and every check of US1
    /// scenarios 1 to 11 is NotRun with that reason.
    /// </summary>
    [Fact]
    public void ARecordThatExitsOneWithoutAStepFaultIsThePhasesFailure()
    {
        var (result, _, log) = RunServerChecksWithRecordAnswer(
            "selection-record-crash",
            new ChildProcessResult(1, string.Empty, "Unhandled exception. System.InvalidOperationException: boom\n", TimedOut: false));

        Assert.True(result.ExitCode == 0, $"the run exited {result.ExitCode}, not 0{log}");
        var fixture = Assert.Single(result.Candidates);
        var phaseFailure = Assert.Single(fixture.PhaseFailures);
        Assert.Equal(SelectionRun.ServerChecksPhase, phaseFailure.Phase);
        Assert.All(fixture.Checks.Take(11), check => Assert.True(
            check.Verdict == CheckVerdict.NotRun && check.NotRunReason!.StartsWith(SelectionRun.ServerChecksPhase + ": ", StringComparison.Ordinal),
            $"{check.Scenario} is {check.Verdict} ({check.NotRunReason}), not NotRun with the phase's reason{log}"));
        Assert.All(Modes, mode =>
        {
            var status = StatusTable.Decide(fixture, mode);
            Assert.True(status.Status == CandidateStatus.NotBuilt, $"the fixture is {status.Status} in {mode}, not NotBuilt: {Describe(status.Reasons)}{log}");
            var reason = Assert.Single(status.Reasons);
            Assert.Equal(StatusTable.BuildNotRun, reason.Code);
            Assert.Equal(SelectionRun.ServerBuild, Details(reason).GetProperty("build").GetString());
        });
    }

    /// <summary>
    /// FR-001, research R8 (contracts/selection-report.md, phase 4: "in a child process per candidate with the
    /// candidate's environment (Bepu's vector pin)"): Given a run of the server-side phases over <c>bepu</c>,
    /// <c>jolt</c>, <c>rapier</c> and <c>fixture</c>, in this test process, which carries
    /// <c>DOTNET_PreferredVectorBitWidth=128</c> from <c>vehicles.runsettings</c>, through a launcher that records
    /// every child it is asked to start and starts none (each exits 2), When the run ends, Then it exits 0; Bepu's and
    /// the fixture's phases each asked for at least one child; every Bepu phase process's environment carries
    /// <c>DOTNET_PreferredVectorBitWidth=128</c>; no fixture or other candidate's process carries the variable at all;
    /// and the run's own environment is unchanged, variable for variable.
    /// </summary>
    [Fact]
    public void OnlyBepusChildProcessesGetTheVectorPin()
    {
        var before = ProcessEnvironment();
        Assert.True(
            before.TryGetValue(VectorPinVariable, out var pin) && pin == VectorPinValue,
            $"The test process must carry {VectorPinVariable}={VectorPinValue} from vehicles.runsettings, so the run has to remove it for other candidates.");
        using var work = TempDirectories.Create("selection-vector-pin");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var launcher = new RecordingLauncher();
        var options = new SelectionRunOptions
        {
            RepositoryRoot = RepoPaths.Root,
            WorkDirectory = work.Path,
            RunnerClass = "vehicles-tests",
            Candidates =
            [
                new SelectionCandidate(EngineCatalog.Bepu, EngineCatalog.Bepu),
                new SelectionCandidate(EngineCatalog.Jolt, EngineCatalog.Jolt),
                new SelectionCandidate(EngineCatalog.Rapier, EngineCatalog.Rapier),
                new SelectionCandidate(Fixture, EngineCatalog.Fixture),
            ],
            Phases = SelectionPhases.ServerSide,
        };

        var result = SelectionRun.Run(options, launcher, stdout, stderr);

        Assert.Equal(before, ProcessEnvironment());
        Assert.True(result.ExitCode == 0, $"the run exited {result.ExitCode}, not 0{Environment.NewLine}stdout:{Environment.NewLine}{stdout}{Environment.NewLine}stderr:{Environment.NewLine}{stderr}");
        var requests = launcher.Requests.ToArray();
        Assert.Contains(requests, r => r.Candidate == EngineCatalog.Bepu);
        Assert.Contains(requests, r => r.Candidate == Fixture);
        Assert.All(requests, request =>
        {
            Assert.Contains(request.Candidate, options.Candidates.Select(c => c.Name));
            if (request.Candidate == EngineCatalog.Bepu)
            {
                Assert.True(
                    request.Environment.TryGetValue(VectorPinVariable, out var value) && value == VectorPinValue,
                    $"A Bepu phase process must carry {VectorPinVariable}={VectorPinValue}; it has {value ?? "(none)"}.");
            }
            else
            {
                Assert.False(
                    request.Environment.ContainsKey(VectorPinVariable),
                    $"{request.Candidate}'s phase process carries {VectorPinVariable}; only Bepu's may.");
            }
        });
    }

    /// <summary>
    /// Runs the server checks phase only over the fixture with <c>--fault weak-brake</c>, through a launcher that answers
    /// its <c>streams record</c> child with <paramref name="answer"/>, and returns the run, the launcher and the run's
    /// output for failure messages.
    /// </summary>
    private static (SelectionRunResult Result, ScriptedLauncher Launcher, string Log) RunServerChecksWithRecordAnswer(string prefix, ChildProcessResult answer)
    {
        using var work = TempDirectories.Create(prefix);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var launcher = new ScriptedLauncher(["streams", "record"], answer);
        var options = new SelectionRunOptions
        {
            RepositoryRoot = RepoPaths.Root,
            WorkDirectory = work.Path,
            RunnerClass = "vehicles-tests",
            Candidates = [new SelectionCandidate(FaultedFixture, EngineCatalog.Fixture, WeakBrake)],
            Phases = SelectionPhases.ServerChecks,
        };

        var result = SelectionRun.Run(options, launcher, stdout, stderr);
        return (result, launcher, $"{Environment.NewLine}stdout:{Environment.NewLine}{stdout}{Environment.NewLine}stderr:{Environment.NewLine}{stderr}");
    }

    /// <summary>The shared run's candidate name for the fixture with <paramref name="fault"/>.</summary>
    internal static string FaultedCandidate(string fault) => $"{Fixture}-{fault}";

    /// <summary>A reason's details as a JSON element.</summary>
    private static JsonElement Details(StatusReason reason)
    {
        using var document = JsonDocument.Parse(reason.Details.ToJsonString());
        return document.RootElement.Clone();
    }

    /// <summary>Reasons as <c>code {details}</c>, joined by <c>; </c>, for comparisons and failure messages.</summary>
    private static string Describe(IEnumerable<StatusReason> reasons) =>
        string.Join("; ", reasons.Select(r => $"{r.Code} {r.Details.ToJsonString()}"));

    /// <summary>This process's environment, by name.</summary>
    private static SortedDictionary<string, string> ProcessEnvironment()
    {
        var environment = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            environment[(string)entry.Key] = (string?)entry.Value ?? string.Empty;
        }

        return environment;
    }

    /// <summary>
    /// One model fault: its code, its reason code and the check it targets (null for a status row no single check
    /// owns), with the <c>fault</c> detail a <c>StepFaulted</c> row names or the condition a <c>CoverageNotMet</c> row
    /// names.
    /// </summary>
    private sealed record FaultRow(string Code, string Reason, string? Target)
    {
        public string? Fault { get; init; }

        public string? Condition { get; init; }
    }

    /// <summary>
    /// A launcher that records every request and answers the child whose arguments start with <c>prefix</c> with
    /// <c>answer</c>; any other child "exits" 2.
    /// </summary>
    private sealed class ScriptedLauncher(string[] prefix, ChildProcessResult answer) : IChildProcessLauncher
    {
        public ConcurrentQueue<ChildProcessRequest> Requests { get; } = new();

        public ChildProcessResult Run(ChildProcessRequest request)
        {
            Requests.Enqueue(request);
            return request.Arguments.Take(prefix.Length).SequenceEqual(prefix, StringComparer.Ordinal)
                ? answer
                : new ChildProcessResult(ExitCode: 2, Stdout: string.Empty, Stderr: "not started: ScriptedLauncher answers one child only", TimedOut: false);
        }
    }

    /// <summary>A launcher that records every request and starts no process: each child "exits" 2.</summary>
    private sealed class RecordingLauncher : IChildProcessLauncher
    {
        public ConcurrentQueue<ChildProcessRequest> Requests { get; } = new();

        public ChildProcessResult Run(ChildProcessRequest request)
        {
            Requests.Enqueue(request);
            return new ChildProcessResult(
                ExitCode: 2,
                Stdout: string.Empty,
                Stderr: "not started: SelectionRunServerPhaseTests records the request only",
                TimedOut: false);
        }
    }
}

/// <summary>
/// <see cref="SelectionRunServerPhaseTests"/>' shared run, made once, on first use: the server-side phases
/// (<c>SelectionPhases.ServerSide</c>) over <see cref="SelectionRunServerPhaseTests.SharedRunCandidates"/>, the fixture with
/// each model fault that changes its identity and then the unfaulted fixture, through the production child-process launcher
/// running the shipped <c>simcore.dll</c> (<see cref="SimcoreCli.ShippedSimcore"/>), two candidates at a time (the run's
/// default <c>MaxParallelCandidates</c>). Its work directory is a <see cref="TempDirectories"/> directory, deleted with the
/// fixture.
/// </summary>
public sealed class SelectionRunServerPhaseRun : IDisposable
{
    private readonly TempDirectory _directory = TempDirectories.Create("selection-server-phase");
    private readonly Lazy<SelectionRunServerPhaseOutcome> _outcome;

    /// <summary>A shared run that starts on first use.</summary>
    public SelectionRunServerPhaseRun() => _outcome = new Lazy<SelectionRunServerPhaseOutcome>(Start);

    /// <summary>The shared run's outcome, running it on first use.</summary>
    public SelectionRunServerPhaseOutcome Value => _outcome.Value;

    /// <inheritdoc/>
    public void Dispose() => _directory.Dispose();

    private SelectionRunServerPhaseOutcome Start()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var options = new SelectionRunOptions
        {
            RepositoryRoot = RepoPaths.Root,
            WorkDirectory = _directory.Path,
            RunnerClass = "vehicles-tests",
            Candidates = SelectionRunServerPhaseTests.SharedRunCandidates,
            Phases = SelectionPhases.ServerSide,
        };

        var result = SelectionRun.Run(options, new ChildProcessLauncher(SimcoreCli.ShippedSimcore), stdout, stderr);
        return new SelectionRunServerPhaseOutcome(
            result,
            $"{Environment.NewLine}stdout:{Environment.NewLine}{stdout}{Environment.NewLine}stderr:{Environment.NewLine}{stderr}");
    }
}

/// <summary>What <see cref="SelectionRunServerPhaseTests"/>' shared run gave: its result, and its output for failure messages.</summary>
public sealed record SelectionRunServerPhaseOutcome(SelectionRunResult Result, string Log);
