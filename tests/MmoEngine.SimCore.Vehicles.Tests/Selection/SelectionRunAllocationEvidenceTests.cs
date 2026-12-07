using System.Collections.Concurrent;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Orchestration;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Vehicles.Tests.Selection;

/// <summary>
/// The selection run's phase 6, the zero-allocation evidence (specs/016-vehicle-physics-selection/contracts/selection-report.md,
/// "How the report is produced", phase 6, and <c>allocation</c>; FR-025; tasks.md T105): <c>simcore vehicles allocation
/// --engine &lt;engine&gt;</c>, with the candidate's <c>--fault</c>, in a child process, read into the candidate's
/// <c>allocation</c>: <c>bytesPer1000Steps</c> from the counted window, or null with the reason <c>allocation evidence:
/// &lt;what happened&gt;</c>. FR-037 has no allocation row, so the phase is evidence only: a step fault, a child that
/// exits otherwise than 0 or 1, output that is not the count's or a timeout leaves the evidence unmeasured with that reason
/// and is never a phase failure, so the candidate never becomes NotBuilt through it.
/// </summary>
public sealed class SelectionRunAllocationEvidenceTests
{
    private const string Fixture = "fixture";

    private const string Count0 = "fixture: 0 bytes over 1000 steps of steady-8 after 300 warm-up steps, 0 rejections\n";

    private const string Count280 = "fixture: 280 bytes over 1000 steps of steady-8 after 300 warm-up steps, 0 rejections\n";

    /// <summary>
    /// Rows of <see cref="TheChildsCountIsTheEvidenceAndNothingElseItDoesFailsThePhase"/>: the allocation child's exit
    /// code, stdout, stderr and whether it timed out, and the evidence the run reads from it, its
    /// <c>bytesPer1000Steps</c> or its reason.
    /// </summary>
    public static TheoryData<int, string, string, bool, long?, string?> Answers => new()
    {
        { 0, Count0, string.Empty, false, 0L, null },
        { 1, Count280, string.Empty, false, 280L, null },
        { 1, "fixture: 1 bytes over 3 steps of steady-8 after 300 warm-up steps, 0 rejections\n", string.Empty, false, 334L, null },
        { 1, "fixture: 9223372036854774 bytes over 1000 steps of steady-8 after 300 warm-up steps, 0 rejections\n", string.Empty, false, 9223372036854774L, null },
        { 1, "fixture: 9223372036854775 bytes over 1000 steps of steady-8 after 300 warm-up steps, 0 rejections\n", string.Empty, false, null, "allocation evidence: simcore vehicles allocation exited 1: its output is not the allocation count's" },
        { 1, "fixture: steady-8 step 12 faulted: NonFinite at vehicles[0].linearVelocity.y\n", string.Empty, false, null, "allocation evidence: steady-8 step 12 faulted: NonFinite at vehicles[0].linearVelocity.y" },
        { 3, string.Empty, "Unhandled exception: boom\n", false, null, "allocation evidence: simcore vehicles allocation exited 3: Unhandled exception: boom" },
        { 2, Count0, "vehicles allocation: the counted window had 3 rejections; its steps must all be valid steady-state steps\n", false, null, "allocation evidence: simcore vehicles allocation exited 2: vehicles allocation: the counted window had 3 rejections; its steps must all be valid steady-state steps" },
        { 0, Count280, string.Empty, false, null, "allocation evidence: simcore vehicles allocation exited 0: its exit code, byte count and rejections disagree" },
        { 1, Count0, string.Empty, false, null, "allocation evidence: simcore vehicles allocation exited 1: its exit code, byte count and rejections disagree" },
        { 0, "fixture: 0 bytes over 1000 steps of steady-8 after 300 warm-up steps, 1 rejections\n", string.Empty, false, null, "allocation evidence: simcore vehicles allocation exited 0: its exit code, byte count and rejections disagree" },
        { 0, "bepu: 0 bytes over 1000 steps of steady-8 after 300 warm-up steps, 0 rejections\n", string.Empty, false, null, "allocation evidence: simcore vehicles allocation exited 0: its output is not the allocation count's" },
        { 0, "fixture: 0 lock calls over 1000 steps of steady-8 after 300 warm-up steps, 0 rejections\n", string.Empty, false, null, "allocation evidence: simcore vehicles allocation exited 0: its output is not the allocation count's" },
        { 0, string.Empty, string.Empty, true, null, "allocation evidence: simcore vehicles allocation did not finish within 15 minutes and was stopped" },
    };

    /// <summary>
    /// Given a run of phase 6 only over the unfaulted fixture, through a launcher that answers its <c>vehicles
    /// allocation</c> child with a row's result, When the run ends, Then it exits 0; the launcher was asked for exactly
    /// <c>vehicles allocation --engine fixture</c>, phase <c>allocation evidence</c>, with the allocation timeout; the
    /// fixture's <c>allocation</c> is the row's: a count's <c>bytesPer1000Steps</c> (0, 280, 1 byte over 3 steps
    /// rounded up to 334, and 9,223,372,036,854,774 bytes over 1,000 steps, the largest count that scales) with no reason,
    /// or null with the row's <c>allocation evidence: </c> reason for a step fault, a crash, a rejection's exit 2, an exit
    /// code that disagrees with the count, output that is not the fixture's count, a count one byte too large to scale to
    /// 1,000 steps (which wrapped to a negative count before; Phase 6 review), and a timeout; and there is no phase failure, so no status reason in any mode names the phase.
    /// </summary>
    [Theory]
    [MemberData(nameof(Answers))]
    public void TheChildsCountIsTheEvidenceAndNothingElseItDoesFailsThePhase(int exit, string childStdout, string childStderr, bool timedOut, long? bytes, string? reason)
    {
        var (result, launcher, log) = Run(new SelectionCandidate(Fixture, EngineCatalog.Fixture), new ChildProcessResult(exit, childStdout, childStderr, timedOut));

        Assert.True(result.ExitCode == 0, $"the run exited {result.ExitCode}, not 0{log}");
        var request = Assert.Single(launcher.Requests);
        Assert.Equal(["vehicles", "allocation", "--engine", EngineCatalog.Fixture], request.Arguments);
        Assert.Equal(SelectionRun.AllocationEvidencePhase, request.Phase);
        Assert.Equal("allocation evidence", request.Phase);
        Assert.Equal(SelectionRun.AllocationEvidenceTimeout, request.Timeout);
        Assert.Equal(RepoPaths.Root, request.WorkingDirectory);
        var fixture = Assert.Single(result.Candidates);
        Assert.Equal(new AllocationEvidence(bytes, reason), fixture.Allocation);
        Assert.Empty(fixture.PhaseFailures);
        Assert.All(StatusTable.Modes, mode => Assert.DoesNotContain(
            StatusTable.Decide(fixture, mode).Reasons,
            r => r.Details.ToJsonString().Contains(SelectionRun.AllocationEvidencePhase, StringComparison.Ordinal)));
    }

    /// <summary>
    /// A faulted candidate's child carries its fault: Given a run of phase 6 only over the fixture with <c>--fault
    /// non-finite-velocity</c>, through a launcher whose <c>vehicles allocation</c> child exits 1 with <c>fixture:
    /// steady-8 step 1 faulted: NonFinite at vehicles[0].linearVelocity.y</c>, When the run ends, Then the child was asked
    /// for <c>vehicles allocation --engine fixture --fault non-finite-velocity</c>, and the evidence is null with the
    /// reason <c>allocation evidence: steady-8 step 1 faulted: NonFinite at vehicles[0].linearVelocity.y</c>.
    /// </summary>
    [Fact]
    public void AFaultedCandidatesChildCarriesItsFault()
    {
        const string Line = "fixture: steady-8 step 1 faulted: NonFinite at vehicles[0].linearVelocity.y\n";
        var (result, launcher, log) = Run(
            new SelectionCandidate("fixture-non-finite-velocity", EngineCatalog.Fixture, "non-finite-velocity"),
            new ChildProcessResult(1, Line, string.Empty, TimedOut: false));

        Assert.True(result.ExitCode == 0, $"the run exited {result.ExitCode}, not 0{log}");
        var request = Assert.Single(launcher.Requests);
        Assert.Equal(["vehicles", "allocation", "--engine", EngineCatalog.Fixture, "--fault", "non-finite-velocity"], request.Arguments);
        var fixture = Assert.Single(result.Candidates);
        Assert.Equal(new AllocationEvidence(null, "allocation evidence: steady-8 step 1 faulted: NonFinite at vehicles[0].linearVelocity.y"), fixture.Allocation);
        Assert.Empty(fixture.PhaseFailures);
    }

    /// <summary>
    /// The real child: Given a run of phase 6 only over the unfaulted fixture through the production launcher, When the
    /// run ends, Then the fixture's evidence is <c>bytesPer1000Steps</c> 0 with no reason, the count <c>simcore vehicles
    /// allocation --engine fixture</c> prints. A window that is not 0 is run once more, 015's one rerun.
    /// </summary>
    [Fact]
    public void TheFixturesRealChildGivesZeroBytes()
    {
        var (result, _, log) = Run(new SelectionCandidate(Fixture, EngineCatalog.Fixture), answer: null);
        if (Assert.Single(result.Candidates).Allocation != new AllocationEvidence(0, null))
        {
            (result, _, log) = Run(new SelectionCandidate(Fixture, EngineCatalog.Fixture), answer: null);
        }

        Assert.True(result.ExitCode == 0, $"the run exited {result.ExitCode}, not 0{log}");
        var fixture = Assert.Single(result.Candidates);
        Assert.Equal(new AllocationEvidence(0, null), fixture.Allocation);
        Assert.Empty(fixture.PhaseFailures);
    }

    /// <summary>
    /// Runs phase 6 only over <paramref name="candidate"/>, through a launcher that answers every child with
    /// <paramref name="answer"/>, or the production launcher when it is null, and returns the run, the scripted launcher
    /// (null for the production one) and the run's output for failure messages.
    /// </summary>
    private static (SelectionRunResult Result, ScriptedLauncher Launcher, string Log) Run(SelectionCandidate candidate, ChildProcessResult? answer)
    {
        using var work = TempDirectories.Create("selection-allocation");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var launcher = new ScriptedLauncher(answer);
        var options = new SelectionRunOptions
        {
            RepositoryRoot = RepoPaths.Root,
            WorkDirectory = work.Path,
            RunnerClass = "vehicles-tests",
            Candidates = [candidate],
            Phases = SelectionPhases.AllocationEvidence,
        };

        var result = SelectionRun.Run(options, launcher, stdout, stderr);
        return (result, launcher, $"{Environment.NewLine}stdout:{Environment.NewLine}{stdout}{Environment.NewLine}stderr:{Environment.NewLine}{stderr}");
    }

    /// <summary>
    /// A launcher that records every request and answers it with <c>answer</c>, or, when that is null, runs it through
    /// the production <see cref="ChildProcessLauncher"/>.
    /// </summary>
    private sealed class ScriptedLauncher(ChildProcessResult? answer) : IChildProcessLauncher
    {
        private readonly ChildProcessLauncher _production = new(SimcoreCli.ShippedSimcore);

        public ConcurrentQueue<ChildProcessRequest> Requests { get; } = new();

        public ChildProcessResult Run(ChildProcessRequest request)
        {
            Requests.Enqueue(request);
            return answer ?? _production.Run(request);
        }
    }
}
