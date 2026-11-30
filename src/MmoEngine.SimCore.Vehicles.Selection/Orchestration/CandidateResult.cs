using MmoEngine.SimCore.Vehicles.Selection.Locks;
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

/// <summary>
/// What a selection run found for one candidate (contracts/selection-report.md, a <c>candidates[]</c> entry): its
/// <see cref="Checks"/>, one per US1 scenario 1 to 12 in scenario order (the report's <c>checks[]</c>; US1.12 from the
/// lock test), the checks its server-checks phase ran beyond them (<see cref="AdditionalChecks"/>, the generated
/// streams' coverage from tasks.md T092), its lock test's count, its allocation evidence, and the server-side phases
/// that crashed or timed out. <see cref="StatusTable.Decide"/> turns it into a status per mode.
/// </summary>
public sealed record CandidateResult
{
    /// <summary>The candidate's name in the report.</summary>
    public required string Candidate { get; init; }

    /// <summary>The candidate's engine.</summary>
    public required string Engine { get; init; }

    /// <summary>The candidate's <c>--fault</c>, or null.</summary>
    public string? Fault { get; init; }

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
}

/// <summary>
/// A selection run's outcome: <see cref="ExitCode"/> (FR-037: 0 whenever every candidate has a status in every mode, 2
/// when the run cannot start) and one <see cref="CandidateResult"/> per candidate, in the run's order.
/// </summary>
public sealed record SelectionRunResult(int ExitCode, IReadOnlyList<CandidateResult> Candidates);
