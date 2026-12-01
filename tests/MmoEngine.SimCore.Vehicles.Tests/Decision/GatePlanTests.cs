using System.Text.Json.Nodes;
using MmoEngine.SimCore.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Decision;

/// <summary>
/// The vehicle agreement job's plan (FR-029; specs/016-vehicle-physics-selection/contracts/decision-record.md#gate-plan;
/// contracts/vehicles-cli.md, <c>vehicles decision gate-plan</c>; contracts/ci-jobs.md, <c>vehicle-agreement</c>; tasks.md
/// T099, T102), which supports US3 scenario 9: "Given a committed record with the outcome BitExact, When a pull request
/// changes [...], Then the <c>SimCore</c> workflow's vehicle agreement job runs the chosen engine's vehicle streams across
/// the required builds of each mode it won. [...] Given the outcome NonExact, Then the job instead fails in three cases
/// [...]. It prints the provisional flag in its log and summary. Given the outcome None in every mode, Then the job runs
/// no vehicle gate and reports the record's outcome in the job summary." FR-029: "A conditional record gates each mode's
/// winner in that mode."
/// </summary>
/// <remarks>
/// <para>
/// <c>simcore vehicles decision gate-plan [--record simcore/vehicles/selection/decision.json]</c> prints one JSON line,
/// <c>{"gate":"BitExact"|"NonExact"|"None","legs":[{"mode":"interp-prebuilt","engine":"jolt","require":"node-interp,node-interp-nojit,chromium-worker"}],"provisional":false}</c>,
/// and exits 0; with no committed record, <c>{"gate":"NoRecord","legs":[],"provisional":false}</c>. One leg per mode the
/// record names a winner for, in the record's mode order, its <c>engine</c> that mode's winner and its <c>require</c>
/// that mode's required builds (FR-018; contracts/vehicles-cli.md#build-names): <c>interp-prebuilt</c>
/// <c>node-interp,node-interp-nojit,chromium-worker</c>, <c>interp-relinked</c>
/// <c>node-interp-relinked,node-interp-relinked-nojit,chromium-worker-relinked</c>, <c>aot</c>
/// <c>node-aot,chromium-worker-aot</c>. The members come in that order, with no whitespace.
/// </para>
/// <para>
/// The records are committed fixture records, <c>simcore/vehicles/fixtures/decision/&lt;case&gt;.expected.json</c>
/// (contracts/decision-record.md#fixture-reports; tasks.md T101), named with <c>--record</c> and read only, the command
/// running in process: <c>none-every-mode</c> (None in every mode), <c>one-qualified</c> (BitExact in every mode, its
/// one winner), <c>nonexact-bepu</c> (NonExact, Bepu in every mode, with the provisional flag) and
/// <c>mixed-winners</c> (conditional: Bepu BitExact in <c>interp-prebuilt</c> and <c>interp-relinked</c>, Jolt BitExact in
/// <c>aot</c>). Each row first checks that its record is what the row's Given says (its outcomes per mode as
/// <c>&lt;outcome&gt; &lt;winner|-&gt;</c>, its <c>conditional</c> and its provisional flag); the contract leaves
/// <c>one-qualified</c>'s candidate to the fixture, so that row reads it from the record, as <c>{winner}</c>, and requires
/// one real candidate in every mode. The no-record row runs <c>gate-plan</c> with no <c>--record</c> in a fresh child
/// process whose working directory is an empty temporary directory, so the default path holds no record.
/// </para>
/// </remarks>
public sealed class GatePlanTests
{
    private const string FixtureRecords = "simcore/vehicles/fixtures/decision";

    /// <summary>Stands for the record's own winner in a row whose fixture the contract leaves the candidate of.</summary>
    private const string Winner = "{winner}";

    /// <summary>The three build modes, in the record's order (FR-018).</summary>
    private static readonly string[] Modes = ["interp-prebuilt", "interp-relinked", "aot"];

    /// <summary>The real candidates, the only possible winners (the fixtures never take part in the decision).</summary>
    private static readonly string[] RealCandidates = ["bepu", "jolt", "rapier"];

    private static readonly IReadOnlyDictionary<string, string?> NoEnvironment = new Dictionary<string, string?>(StringComparer.Ordinal);

    /// <summary>
    /// Rows <c>(given, fixture case or null for no record, the record's outcomes per mode, its provisional flag, the
    /// plan line)</c>: no record; None in every mode (no legs); BitExact in every mode (three legs, each with its mode's
    /// <c>require</c>); NonExact (<c>provisional</c> true); and a conditional record (each mode's own winner in its leg).
    /// </summary>
    public static TheoryData<string, string?, string[], bool, string> Records => new()
    {
        {
            "no record",
            null,
            [],
            false,
            """{"gate":"NoRecord","legs":[],"provisional":false}"""
        },
        {
            "None in every mode",
            "none-every-mode",
            ["None -", "None -", "None -"],
            false,
            """{"gate":"None","legs":[],"provisional":false}"""
        },
        {
            "BitExact in every mode",
            "one-qualified",
            ["BitExact {winner}", "BitExact {winner}", "BitExact {winner}"],
            false,
            """{"gate":"BitExact","legs":[{"mode":"interp-prebuilt","engine":"{winner}","require":"node-interp,node-interp-nojit,chromium-worker"},{"mode":"interp-relinked","engine":"{winner}","require":"node-interp-relinked,node-interp-relinked-nojit,chromium-worker-relinked"},{"mode":"aot","engine":"{winner}","require":"node-aot,chromium-worker-aot"}],"provisional":false}"""
        },
        {
            "NonExact",
            "nonexact-bepu",
            ["NonExact bepu", "NonExact bepu", "NonExact bepu"],
            true,
            """{"gate":"NonExact","legs":[{"mode":"interp-prebuilt","engine":"bepu","require":"node-interp,node-interp-nojit,chromium-worker"},{"mode":"interp-relinked","engine":"bepu","require":"node-interp-relinked,node-interp-relinked-nojit,chromium-worker-relinked"},{"mode":"aot","engine":"bepu","require":"node-aot,chromium-worker-aot"}],"provisional":true}"""
        },
        {
            "conditional, each mode's own winner",
            "mixed-winners",
            ["BitExact bepu", "BitExact bepu", "BitExact jolt"],
            false,
            """{"gate":"BitExact","legs":[{"mode":"interp-prebuilt","engine":"bepu","require":"node-interp,node-interp-nojit,chromium-worker"},{"mode":"interp-relinked","engine":"bepu","require":"node-interp-relinked,node-interp-relinked-nojit,chromium-worker-relinked"},{"mode":"aot","engine":"jolt","require":"node-aot,chromium-worker-aot"}],"provisional":false}"""
        },
    };

    /// <summary>
    /// FR-029 and contracts/decision-record.md#gate-plan. Given the row's record (none at the default path, or the
    /// committed fixture record whose outcomes, conditional and provisional flag are the row's), When
    /// <c>simcore vehicles decision gate-plan</c> runs (with <c>--record</c> naming the record, or with none), Then it exits
    /// 0 and stdout is exactly the row's plan line: the gate, one leg per mode with a winner carrying that mode's winner
    /// and required builds, and the provisional flag.
    /// </summary>
    [Theory]
    [MemberData(nameof(Records))]
    public void EachRecordGivesItsGateAndLegs(string given, string? fixtureCase, string[] outcomes, bool provisional, string plan)
    {
        var expected = fixtureCase is null ? plan : ResolveWinner(plan, RecordWinner(given, fixtureCase, outcomes, provisional));

        var (exit, stdout, stderr) = fixtureCase is null
            ? GatePlanWithNoRecord()
            : SimcoreCli.Run("vehicles", "decision", "gate-plan", "--record", RecordPath(fixtureCase));

        Assert.True(exit == 0, $"gate-plan for {given} exited {exit}, expected 0; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(expected + "\n", stdout);
    }

    /// <summary>
    /// Checks that the fixture record is the row's Given and returns its winner when the row stands for it with
    /// <see cref="Winner"/>, or null.
    /// </summary>
    private static string? RecordWinner(string given, string fixtureCase, string[] outcomes, bool provisional)
    {
        var record = JsonNode.Parse(RepoPaths.ReadAllText(Split($"{FixtureRecords}/{fixtureCase}.expected.json")))!.AsObject();
        var entries = record["outcomes"]!.AsArray();
        Assert.Equal(Modes, entries.Select(entry => (string)entry!["mode"]!).ToArray());
        var actual = entries.Select(entry => $"{(string)entry!["outcome"]!} {(string?)entry!["winner"] ?? "-"}").ToArray();

        string? winner = null;
        if (outcomes.Any(outcome => outcome.Contains(Winner, StringComparison.Ordinal)))
        {
            winner = (string?)entries[0]!["winner"];
            Assert.True(
                winner is not null && RealCandidates.Contains(winner, StringComparer.Ordinal),
                $"{fixtureCase}.expected.json should name a real candidate as its winner for {given}; it names {winner ?? "none"}");
            outcomes = [.. outcomes.Select(outcome => outcome.Replace(Winner, winner, StringComparison.Ordinal))];
        }

        Assert.Equal(outcomes, actual);
        Assert.True(
            (bool?)record["conditional"] == (outcomes.Distinct(StringComparer.Ordinal).Count() > 1),
            $"{fixtureCase}.expected.json's conditional should be true exactly when its outcomes or winners differ between modes");
        Assert.True(
            ((bool?)record["provisional"]?["flag"] ?? false) == provisional,
            $"{fixtureCase}.expected.json should {(provisional ? string.Empty : "not ")}carry the provisional flag for {given}");
        return winner;
    }

    private static string ResolveWinner(string plan, string? winner) =>
        winner is null ? plan : plan.Replace(Winner, winner, StringComparison.Ordinal);

    /// <summary><c>gate-plan</c> with no <c>--record</c> in a fresh child process whose working directory is empty.</summary>
    private static (int Exit, string Stdout, string Stderr) GatePlanWithNoRecord()
    {
        using var empty = TempDirectories.Create("gate-plan-no-record");
        return SimcoreCli.RunInFreshProcess(empty.Path, NoEnvironment, "vehicles", "decision", "gate-plan");
    }

    /// <summary>The committed fixture record's absolute path.</summary>
    private static string RecordPath(string fixtureCase) => RepoPaths.Combine(Split($"{FixtureRecords}/{fixtureCase}.expected.json"));

    private static string[] Split(string relative) => relative.Split('/');
}
