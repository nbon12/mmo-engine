using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Decision;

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
/// <c>{"gate":"BitExact"|"NonExact"|"None","legs":[{"mode":"interp-prebuilt","engine":"jolt","outcome":"BitExact","require":"node-interp,node-interp-nojit,chromium-worker"}],"provisional":false}</c>,
/// and exits 0; with no committed record, <c>{"gate":"NoRecord","legs":[],"provisional":false}</c>. One leg per mode the
/// record names a winner for, in the record's mode order, none for a mode whose outcome is None: its <c>engine</c> that
/// mode's winner, its <c>outcome</c> that mode's outcome (FR-029: a BitExact mode's leg fails on any divergent step, a
/// NonExact mode's leg runs the NonExact gate, whatever the other modes' outcomes) and its <c>require</c> that mode's
/// required builds (FR-018; contracts/vehicles-cli.md#build-names): <c>interp-prebuilt</c>
/// <c>node-interp,node-interp-nojit,chromium-worker</c>, <c>interp-relinked</c>
/// <c>node-interp-relinked,node-interp-relinked-nojit,chromium-worker-relinked</c>, <c>aot</c>
/// <c>node-aot,chromium-worker-aot</c>. The members come in that order, with no whitespace. The top-level <c>gate</c>
/// summarizes the legs: <c>NonExact</c> when any mode is NonExact, else <c>BitExact</c> when any mode is BitExact, else
/// <c>None</c>.
/// </para>
/// <para>
/// The records are committed fixture records, <c>simcore/vehicles/fixtures/decision/&lt;case&gt;.expected.json</c>
/// (contracts/decision-record.md#fixture-reports; tasks.md T101), named with <c>--record</c> and read only, the command
/// running in process: <c>none-every-mode</c> (None in every mode), <c>one-qualified</c> (BitExact in every mode, its
/// one winner), <c>nonexact-bepu</c> (NonExact, Bepu in every mode, with the provisional flag) and
/// <c>mixed-winners</c> (conditional: Bepu BitExact in <c>interp-prebuilt</c> and <c>interp-relinked</c>, Jolt BitExact in
/// <c>aot</c>), <c>partial-bitexact</c> (Jolt BitExact in the two interpreted modes, None in <c>aot</c>) and
/// <c>mixed-mode</c> (None in the two interpreted modes, Bepu NonExact in <c>aot</c>). Each row first checks that its record is what the row's Given says (its outcomes per mode as
/// <c>&lt;outcome&gt; &lt;winner|-&gt;</c>, its <c>conditional</c> and its provisional flag); the contract leaves
/// <c>one-qualified</c>'s candidate to the fixture, so that row reads it from the record, as <c>{winner}</c>, and requires
/// one real candidate in every mode. The no-record row runs <c>gate-plan</c> with no <c>--record</c> in a fresh child
/// process whose working directory is an empty temporary directory, so the default path holds no record. No committed
/// fixture record mixes BitExact and NonExact modes, so <see cref="EachModeIsGatedByItsOwnOutcome"/> writes one, a copy of
/// <c>partial-bitexact.expected.json</c> with Bepu NonExact in <c>aot</c>, in its own temporary directory.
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

    /// <summary>The changed record as a committed record is written: two-space indentation, LF, only the escapes JSON requires.</summary>
    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Rows <c>(given, fixture case or null for no record, the record's outcomes per mode, its provisional flag, the
    /// plan line)</c>: no record; None in every mode (no legs); BitExact in every mode (three legs, each with its mode's
    /// <c>require</c>); NonExact (<c>provisional</c> true); a conditional record (each mode's own winner in its leg); two
    /// modes won and one None (two legs, none for the None mode, and <c>gate</c> BitExact); and NonExact beside None (one
    /// leg, <c>gate</c> NonExact).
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
            """{"gate":"BitExact","legs":[{"mode":"interp-prebuilt","engine":"{winner}","outcome":"BitExact","require":"node-interp,node-interp-nojit,chromium-worker"},{"mode":"interp-relinked","engine":"{winner}","outcome":"BitExact","require":"node-interp-relinked,node-interp-relinked-nojit,chromium-worker-relinked"},{"mode":"aot","engine":"{winner}","outcome":"BitExact","require":"node-aot,chromium-worker-aot"}],"provisional":false}"""
        },
        {
            "NonExact",
            "nonexact-bepu",
            ["NonExact bepu", "NonExact bepu", "NonExact bepu"],
            true,
            """{"gate":"NonExact","legs":[{"mode":"interp-prebuilt","engine":"bepu","outcome":"NonExact","require":"node-interp,node-interp-nojit,chromium-worker"},{"mode":"interp-relinked","engine":"bepu","outcome":"NonExact","require":"node-interp-relinked,node-interp-relinked-nojit,chromium-worker-relinked"},{"mode":"aot","engine":"bepu","outcome":"NonExact","require":"node-aot,chromium-worker-aot"}],"provisional":true}"""
        },
        {
            "conditional, each mode's own winner",
            "mixed-winners",
            ["BitExact bepu", "BitExact bepu", "BitExact jolt"],
            false,
            """{"gate":"BitExact","legs":[{"mode":"interp-prebuilt","engine":"bepu","outcome":"BitExact","require":"node-interp,node-interp-nojit,chromium-worker"},{"mode":"interp-relinked","engine":"bepu","outcome":"BitExact","require":"node-interp-relinked,node-interp-relinked-nojit,chromium-worker-relinked"},{"mode":"aot","engine":"jolt","outcome":"BitExact","require":"node-aot,chromium-worker-aot"}],"provisional":false}"""
        },
        {
            "two modes won, one None",
            "partial-bitexact",
            ["BitExact jolt", "BitExact jolt", "None -"],
            false,
            """{"gate":"BitExact","legs":[{"mode":"interp-prebuilt","engine":"jolt","outcome":"BitExact","require":"node-interp,node-interp-nojit,chromium-worker"},{"mode":"interp-relinked","engine":"jolt","outcome":"BitExact","require":"node-interp-relinked,node-interp-relinked-nojit,chromium-worker-relinked"}],"provisional":false}"""
        },
        {
            "NonExact beside None",
            "mixed-mode",
            ["None -", "None -", "NonExact bepu"],
            true,
            """{"gate":"NonExact","legs":[{"mode":"aot","engine":"bepu","outcome":"NonExact","require":"node-aot,chromium-worker-aot"}],"provisional":true}"""
        },
    };

    /// <summary>
    /// FR-029 and contracts/decision-record.md#gate-plan. Given the row's record (none at the default path, or the
    /// committed fixture record whose outcomes, conditional and provisional flag are the row's), When
    /// <c>simcore vehicles decision gate-plan</c> runs (with <c>--record</c> naming the record, or with none), Then it exits
    /// 0 and stdout is exactly the row's plan line: the gate, one leg per mode with a winner carrying that mode's winner,
    /// outcome and required builds, none for a None mode, and the provisional flag.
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
    /// FR-029: "With the outcome BitExact, it MUST fail on any divergent step of the winner's vehicle streams. With
    /// NonExact, it MUST fail on [...]. A conditional record gates each mode's winner in that mode." Given a record whose
    /// modes have different outcomes, Jolt BitExact in <c>interp-prebuilt</c> and <c>interp-relinked</c> and Bepu NonExact
    /// in <c>aot</c>, with the provisional flag (a copy of the committed <c>partial-bitexact.expected.json</c> with its
    /// <c>aot</c> outcome and <c>provisional</c> changed, written in a temporary directory), When
    /// <c>simcore vehicles decision gate-plan --record &lt;copy&gt;</c> runs, Then it exits 0 and stdout is exactly one leg
    /// per mode, each carrying its own mode's outcome (the two Jolt legs BitExact, the Bepu leg NonExact), so the BitExact
    /// modes are not gated by the NonExact gate; the top-level <c>gate</c> is NonExact and <c>provisional</c> true.
    /// </summary>
    [Fact]
    public void EachModeIsGatedByItsOwnOutcome()
    {
        var record = JsonNode.Parse(RepoPaths.ReadAllText(Split($"{FixtureRecords}/partial-bitexact.expected.json")))!.AsObject();
        var outcomes = record["outcomes"]!.AsArray();
        Assert.Equal(
            ["interp-prebuilt BitExact jolt", "interp-relinked BitExact jolt", "aot None -"],
            outcomes.Select(entry => $"{(string)entry!["mode"]!} {(string)entry!["outcome"]!} {(string?)entry!["winner"] ?? "-"}").ToArray());
        outcomes[2] = new JsonObject { ["mode"] = "aot", ["outcome"] = "NonExact", ["winner"] = "bepu" };
        record["provisional"] = new JsonObject
        {
            ["flag"] = true,
            ["condition"] = DecisionRecord.ProvisionalCondition,
            ["givesUp"] = DecisionRecord.ProvisionalGivesUp,
        };
        using var work = TempDirectories.Create("gate-plan-mixed-outcomes");
        var path = work.Combine("bitexact-and-nonexact.json");
        File.WriteAllText(path, record.ToJsonString(Indented) + "\n", new UTF8Encoding(false));

        var (exit, stdout, stderr) = SimcoreCli.Run("vehicles", "decision", "gate-plan", "--record", path);

        Assert.True(exit == 0, $"gate-plan for a record mixing BitExact and NonExact exited {exit}, expected 0; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(
            """{"gate":"NonExact","legs":[{"mode":"interp-prebuilt","engine":"jolt","outcome":"BitExact","require":"node-interp,node-interp-nojit,chromium-worker"},{"mode":"interp-relinked","engine":"jolt","outcome":"BitExact","require":"node-interp-relinked,node-interp-relinked-nojit,chromium-worker-relinked"},{"mode":"aot","engine":"bepu","outcome":"NonExact","require":"node-aot,chromium-worker-aot"}],"provisional":true}""" + "\n",
            stdout);
    }

    /// <summary>
    /// Rows <c>(defect, fixture case, the problem the refusal names)</c> for <see cref="AnInvalidRecordExitsTwo"/>: a record
    /// whose <c>outcomes</c> repeat a mode, leave one out, hold the modes out of order or hold none, or whose
    /// <c>provisional</c> flag disagrees with its outcomes (a NonExact mode with <c>provisional</c> null or its flag false,
    /// and the flag set with no NonExact mode).
    /// </summary>
    public static TheoryData<string, string, string> InvalidRecords => new()
    {
        {
            "a mode twice", "one-qualified",
            "outcomes: modes are interp-prebuilt, interp-prebuilt; must be interp-prebuilt, interp-relinked, aot, each once, in that order"
        },
        {
            "a mode left out", "one-qualified",
            "outcomes: modes are interp-prebuilt, interp-relinked; must be interp-prebuilt, interp-relinked, aot, each once, in that order"
        },
        {
            "the modes out of order", "one-qualified",
            "outcomes: modes are interp-relinked, interp-prebuilt, aot; must be interp-prebuilt, interp-relinked, aot, each once, in that order"
        },
        {
            "no outcome", "one-qualified",
            "outcomes: modes are none; must be interp-prebuilt, interp-relinked, aot, each once, in that order"
        },
        {
            "a NonExact mode with provisional null", "one-qualified",
            "provisional.flag: is missing (provisional is null); must be true, since aot is NonExact"
        },
        {
            "a NonExact mode with the flag false", "nonexact-bepu",
            "provisional.flag: is false; must be true, since interp-prebuilt is NonExact"
        },
        {
            "the flag with no NonExact mode", "one-qualified",
            "provisional.flag: is true; must be false or provisional null, since no mode is NonExact"
        },
    };

    /// <summary>
    /// contracts/decision-record.md#gate-plan: "a record that fails to parse or validate, exits 2 as <c>check-stale</c>
    /// does", and #staleness-check: "A record validates when [...] <c>outcomes[]</c> holds one entry per mode, in the order
    /// interp-prebuilt, interp-relinked, aot [...], and <c>provisional.flag</c> is true exactly when some outcome is
    /// NonExact". Given a copy of the row's committed fixture record (<c>one-qualified</c>, BitExact in every mode with no
    /// provisional flag, or <c>nonexact-bepu</c>, NonExact in every mode with the flag) with the row's defect, written in a
    /// temporary directory, When <c>simcore vehicles decision gate-plan --record &lt;copy&gt;</c> runs, Then it exits 2,
    /// prints no plan line, and stderr holds exactly <c>vehicles decision gate-plan: &lt;copy&gt;: &lt;problem&gt;</c>, naming
    /// the file and the member at fault, so CI never gates a mode twice, leaves one ungated, or hides a NonExact mode's
    /// provisional flag.
    /// </summary>
    [Theory]
    [MemberData(nameof(InvalidRecords))]
    public void AnInvalidRecordExitsTwo(string defect, string fixtureCase, string problem)
    {
        var record = JsonNode.Parse(RepoPaths.ReadAllText(Split($"{FixtureRecords}/{fixtureCase}.expected.json")))!.AsObject();
        var outcomes = record["outcomes"]!.AsArray();
        Assert.Equal(Modes, outcomes.Select(entry => (string)entry!["mode"]!).ToArray());
        switch (defect)
        {
            case "a mode twice":
                outcomes.RemoveAt(2);
                outcomes[1] = outcomes[0]!.DeepClone();
                break;
            case "a mode left out":
                outcomes.RemoveAt(2);
                break;
            case "the modes out of order":
                {
                    var first = outcomes[0]!;
                    outcomes.RemoveAt(0);
                    outcomes.Insert(1, first);
                    break;
                }

            case "no outcome":
                outcomes.Clear();
                break;
            case "a NonExact mode with provisional null":
                Assert.Null(record["provisional"]);
                outcomes[2] = new JsonObject { ["mode"] = "aot", ["outcome"] = "NonExact", ["winner"] = "bepu" };
                break;
            case "a NonExact mode with the flag false":
                Assert.True((bool?)record["provisional"]?["flag"] == true, $"{fixtureCase}.expected.json should carry the provisional flag");
                record["provisional"] = new JsonObject { ["flag"] = false };
                break;
            case "the flag with no NonExact mode":
                Assert.Null(record["provisional"]);
                record["provisional"] = new JsonObject
                {
                    ["flag"] = true,
                    ["condition"] = DecisionRecord.ProvisionalCondition,
                    ["givesUp"] = DecisionRecord.ProvisionalGivesUp,
                };
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(defect), defect, "not a defect of this test");
        }

        using var work = TempDirectories.Create("gate-plan-invalid-record");
        var path = work.Combine("invalid-record.json");
        File.WriteAllText(path, record.ToJsonString(Indented) + "\n", new UTF8Encoding(false));

        var (exit, stdout, stderr) = SimcoreCli.Run("vehicles", "decision", "gate-plan", "--record", path);

        Assert.True(exit == 2, $"gate-plan for a record with {defect} exited {exit}, expected 2; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(string.Empty, stdout);
        Assert.Contains($"vehicles decision gate-plan: {path}: {problem}\n", stderr, StringComparison.Ordinal);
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
