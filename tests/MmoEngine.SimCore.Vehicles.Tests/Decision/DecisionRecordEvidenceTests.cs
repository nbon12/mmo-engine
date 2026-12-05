using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Decision;
using static MmoEngine.SimCore.Vehicles.Tests.Decision.EvidenceAssertions;

namespace MmoEngine.SimCore.Vehicles.Tests.Decision;

/// <summary>
/// FR-027's evidence that does not decide: "The record MUST also state these, as evidence that does not decide: whether the
/// winner's vehicle loads exactly into another world on the server build, from US1 scenario 10 [...]; how each candidate's
/// vehicles would step in a parallel Movement phase [...] Where it was not made, the record states why; for Bepu, the
/// server-wide effect of its 128-bit vector pin." specs/016-vehicle-physics-selection/contracts/decision-record.md#record:
/// <c>evidence.winnerLoadsExactlyOnServer</c> "from each winner's US1 scenario 10 check in the report; empty when every mode
/// is None", <c>evidence.parallelPhases</c> "per candidate, its report <c>parallelEvidence</c> (FR-027); a run not made
/// carries its reason", <c>evidence.bepuVectorPin</c> "Bepu's report <c>vectorPin</c>"; and #fixture-reports:
/// "<c>DecisionRecordEvidenceTests.EvidenceBlockComesFromTheReport</c> decides each and requires every <c>evidence</c> member
/// to equal the report's values it is copied from (FR-027)" (tasks.md T100a, made green by T101).
/// </summary>
/// <remarks>
/// <para>
/// The reports are the committed fixture reports <c>simcore/vehicles/fixtures/decision/evidence/&lt;case&gt;.report.json</c>,
/// each with the record <c>simcore vehicles decide</c> writes from it, <c>&lt;case&gt;.expected.json</c> (tasks.md T101), and,
/// for the empty list, the decision fixture report <c>simcore/vehicles/fixtures/decision/none-every-mode.report.json</c>. They
/// are named by absolute path and only read; the command runs in process and writes each record, and each changed copy of a
/// report, in the row's temporary directory.
/// </para>
/// <para>
/// Every decision checks the whole <c>evidence</c> block against the report it decided, whatever the row, through
/// <see cref="EvidenceAssertions.AssertEvidenceIsTheReports"/>, which <c>DecisionRuleTests</c> applies to every fixture case
/// too: its members
/// <c>winnerLoadsExactlyOnServer</c>, <c>parallelPhases</c> and <c>bepuVectorPin</c> in the contract's order;
/// <c>parallelPhases</c> one entry per real candidate in the report's <c>candidates</c> order, each naming its
/// <c>candidate</c> and holding every member of that candidate's <c>parallelEvidence</c> with an equal value (a run not made
/// has no <c>threads</c> or <c>sameHashes</c>, whatever the report holds); <c>winnerLoadsExactlyOnServer</c> exactly the
/// record's distinct winners, each once, as <c>{candidate, serverResetEquivalent}</c>, the latter true when that candidate's
/// <c>US1.10</c> check in the report is <c>Pass</c> and false when it is <c>Fail</c> (a winner's check ran, so it is one of
/// the two); and <c>bepuVectorPin</c> equal to Bepu's top-level <c>vectorPin</c>. The order of the winners' list is the
/// committed record's, which the byte comparison pins.
/// </para>
/// <para>
/// So that a value the command did not copy cannot pass, each row also decides a copy of its report whose row values no
/// committed file holds: the made runs' <c>sameHashes</c> negated, the not-made runs' reasons extended with
/// <see cref="Marker"/>, each winner's <c>US1.10</c> verdict turned to the other of <c>Pass</c> and <c>Fail</c>, Bepu's
/// <c>vectorPin</c> extended with <see cref="Marker"/>. The copy's record follows the copy, and, because evidence does not
/// decide, it differs from the committed report's record in that one <c>evidence</c> member and nowhere else: the rule reads
/// statuses, costs, Brotli bytes and Bepu's divergence verdicts (contracts/decision-record.md#the-rule-per-mode), never a
/// check, the evidence run or the pin.
/// </para>
/// <para>
/// The <c>winner-server-reset</c> copy is deliberately inconsistent with FR-037, and is decided in process. Under FR-019
/// and FR-037 a failed <c>US1.10</c> check adds its reason in every mode and makes the candidate Failed, so in any report a
/// selection run can write each winner's <c>US1.10</c> is <c>Pass</c> and <c>serverResetEquivalent</c> is true; only a
/// winner whose check says <c>Fail</c> while its status stays Qualified can show that the value is copied from the check and
/// not written as a constant. <c>validate-report</c> does not cross-check <c>checks[]</c> against the statuses
/// (contracts/selection-report.md, What <c>validate-report</c> checks), but the row does not lean on that: the copy goes
/// straight to <see cref="DecisionRule.Decide"/>, which applies the rule to a report the validator is assumed to have
/// accepted, and its record is written with <see cref="DecisionRecordWriter.Write"/>. The row first shows that this
/// in-process pair gives the committed report exactly the bytes <c>vehicles decide</c> wrote, so the copy is decided as the
/// command decides.
/// </para>
/// </remarks>
public sealed class DecisionRecordEvidenceTests
{
    /// <summary>The evidence fixture reports' folder, relative to the repository root.</summary>
    private const string EvidenceFixtures = "simcore/vehicles/fixtures/decision/evidence";

    /// <summary>The decision fixture reports' folder, relative to the repository root.</summary>
    private const string DecisionFixtures = "simcore/vehicles/fixtures/decision";

    /// <summary>The fixture report whose real candidates give None in every mode.</summary>
    private const string NoneInEveryMode = "none-every-mode";

    /// <summary>Text no committed report holds, added to a copied value so that only a copy can reproduce it.</summary>
    private const string Marker = "a value only DecisionRecordEvidenceTests writes, which no committed report holds";

    /// <summary>The three build modes, in the report's order (FR-018).</summary>
    private static readonly string[] Modes = ["interp-prebuilt", "interp-relinked", "aot"];

    /// <summary>The record's <c>evidence</c> members, in the contract's order.</summary>
    private static readonly string[] EvidenceMembers = ["winnerLoadsExactlyOnServer", "parallelPhases", "bepuVectorPin"];

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>One row per evidence fixture case of contracts/decision-record.md#fixture-reports.</summary>
    public static TheoryData<string> Cases =>
    [
        "evidence-made",
        "evidence-not-made",
        "winner-server-reset",
        "bepu-vector-pin",
    ];

    /// <summary>
    /// FR-027 and contracts/decision-record.md, row by row. <c>evidence-made</c>: Given a report in which Bepu's and Jolt's
    /// <c>parallelEvidence</c> have <c>made</c> true, <c>threads</c> [1, 4] and a <c>sameHashes</c>, true for one and false
    /// for the other, and Rapier, NotTested in every mode, has its run not made with its reason (contracts/selection-report.md,
    /// phase 10: "Rapier and the fixture pair not made, each with its reason"; research R27: "Rapier's run is not made
    /// (NotTested)"), When <c>simcore vehicles decide</c> decides it, Then <c>evidence.parallelPhases</c> holds the same
    /// values per candidate, in the report's candidate order, Rapier's entry with its reason and no <c>threads</c> or
    /// <c>sameHashes</c>. <c>evidence-not-made</c>: Given each candidate's <c>parallelEvidence</c> with <c>made</c> false and
    /// a reason, Then each entry carries that reason and never <c>threads</c> or <c>sameHashes</c>.
    /// <c>winner-server-reset</c>: Given a report whose decision names a winner in at least one mode, Then
    /// <c>evidence.winnerLoadsExactlyOnServer</c> lists each mode's winner with <c>serverResetEquivalent</c> equal to that
    /// winner's US1 scenario 10 check verdict in the report; and Given <c>none-every-mode</c>, whose every mode is None, the
    /// list is empty. <c>bepu-vector-pin</c>: Given Bepu's top-level <c>vectorPin</c>, Then <c>evidence.bepuVectorPin</c>
    /// equals it. In every row the command exits 0, the whole <c>evidence</c> block comes from the report decided, the record
    /// equals the committed <c>&lt;case&gt;.expected.json</c> byte for byte, and the copy of the report with the row's values
    /// changed gives a record that follows the copy and differs from the first only in the row's <c>evidence</c> member. The
    /// <c>winner-server-reset</c> copy, each winner's <c>US1.10</c> turned from <c>Pass</c> to <c>Fail</c> with its status
    /// still Qualified (a report FR-037 rules out, made only to show the value is copied), is decided by
    /// <see cref="DecisionRule.Decide"/> and written by <see cref="DecisionRecordWriter.Write"/>, which give the committed
    /// report the command's bytes, and each winner's <c>serverResetEquivalent</c> is then false.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void EvidenceBlockComesFromTheReport(string evidenceCase)
    {
        var reportText = RepoPaths.ReadAllText(Split($"{EvidenceFixtures}/{evidenceCase}.report.json"));
        var report = ParseObject(reportText);
        AssertGiven(evidenceCase, report);
        using var work = TempDirectories.Create("decision-evidence");

        var (committed, bytes) = Decide(evidenceCase, RepoPaths.Combine(Split($"{EvidenceFixtures}/{evidenceCase}.report.json")), work.Combine("committed.decision.json"));

        if (evidenceCase == "winner-server-reset")
        {
            Assert.True(
                Winners(committed).Length > 0,
                $"{evidenceCase}.report.json should give a winner in at least one mode, so that its list has an entry to check; its outcomes are {Shown(committed["outcomes"])}");
        }

        AssertEvidenceIsTheReports(evidenceCase, report, committed);
        Assert.Equal(RepoPaths.ReadAllBytes(Split($"{EvidenceFixtures}/{evidenceCase}.expected.json")), bytes);

        var copy = Changed(evidenceCase, reportText, committed);
        JsonObject changed;
        if (evidenceCase == "winner-server-reset")
        {
            // The copy contradicts FR-037 on purpose (see the class remarks), so it is decided in process by the rule and
            // the writer the command uses, which give the committed report the command's own bytes.
            Assert.Equal(bytes, DecideInProcess(evidenceCase, reportText).Bytes);
            AssertEachWinnerFailsItsResetCheckWhileQualified(evidenceCase, copy, committed);
            (changed, _) = DecideInProcess($"{evidenceCase} with its row's values changed", copy.ToJsonString(Indented));
            foreach (var winner in Winners(committed))
            {
                var entry = Assert.Single(
                    Assert.IsType<JsonArray>(changed["evidence"]?["winnerLoadsExactlyOnServer"]),
                    item => Text(item?["candidate"]) == winner);
                Assert.True(
                    entry?["serverResetEquivalent"]?.GetValueKind() == JsonValueKind.False,
                    $"{evidenceCase}: {winner}'s US1.10 is Fail in the copy, so its serverResetEquivalent must be false; it is {Shown(entry?["serverResetEquivalent"])}");
            }
        }
        else
        {
            var copyPath = work.Combine("changed.report.json");
            File.WriteAllText(copyPath, copy.ToJsonString(Indented) + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            (changed, _) = Decide($"{evidenceCase} with its row's values changed", copyPath, work.Combine("changed.decision.json"));
        }

        AssertEvidenceIsTheReports($"{evidenceCase} with its row's values changed", copy, changed);
        AssertOnlyTheRowsEvidenceDiffers(evidenceCase, committed, changed);

        if (evidenceCase == "winner-server-reset")
        {
            var noneText = RepoPaths.ReadAllText(Split($"{DecisionFixtures}/{NoneInEveryMode}.report.json"));
            var (none, _) = Decide(NoneInEveryMode, RepoPaths.Combine(Split($"{DecisionFixtures}/{NoneInEveryMode}.report.json")), work.Combine("none.decision.json"));
            Assert.True(
                Assert.IsType<JsonArray>(none["outcomes"]).All(outcome => Text(outcome?["outcome"]) == "None"),
                $"{NoneInEveryMode}.report.json should give None in every mode; its outcomes are {Shown(none["outcomes"])}");
            Assert.Empty(Assert.IsType<JsonArray>(none["evidence"]?["winnerLoadsExactlyOnServer"]));
            AssertEvidenceIsTheReports(NoneInEveryMode, ParseObject(noneText), none);
        }
    }

    /// <summary>The row's Given, read from its committed report before it is decided.</summary>
    private static void AssertGiven(string evidenceCase, JsonObject report)
    {
        switch (evidenceCase)
        {
            case "evidence-made":
                {
                    // Bepu's and Jolt's runs are made (contracts/selection-report.md, phase 10), one with sameHashes true and
                    // the other false, so that both values are copied; Rapier's run is never made (research R27).
                    var sameHashes = new List<bool>();
                    foreach (var (candidate, evidence) in ParallelEvidence(report))
                    {
                        if (candidate == "rapier")
                        {
                            AssertNotTestedInEveryMode(evidenceCase, report, candidate);
                            Assert.True(
                                evidence["made"]?.GetValueKind() == JsonValueKind.False
                                    && evidence["reason"]?.GetValueKind() == JsonValueKind.String
                                    && Text(evidence["reason"]).Trim().Length > 0
                                    && !evidence.ContainsKey("threads")
                                    && !evidence.ContainsKey("sameHashes"),
                                $"{evidenceCase}.report.json: rapier's parallelEvidence should have made false with a reason and no threads or sameHashes; it is {Shown(evidence)}");
                            continue;
                        }

                        Assert.True(
                            evidence["made"]?.GetValueKind() == JsonValueKind.True
                                && Shown(evidence["threads"]) == "[1,4]"
                                && evidence["sameHashes"]?.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
                            $"{evidenceCase}.report.json: {candidate}'s parallelEvidence should have made true, threads [1,4] and a sameHashes; it is {Shown(evidence)}");
                        sameHashes.Add(evidence["sameHashes"]!.GetValueKind() == JsonValueKind.True);
                    }

                    Assert.True(
                        sameHashes.Count == 2 && sameHashes.Contains(true) && sameHashes.Contains(false),
                        $"{evidenceCase}.report.json: bepu's and jolt's runs should both be made, one with sameHashes true and the other false; their sameHashes are [{string.Join(", ", sameHashes)}]");
                    break;
                }

            case "evidence-not-made":
                foreach (var (candidate, evidence) in ParallelEvidence(report))
                {
                    Assert.True(
                        evidence["made"]?.GetValueKind() == JsonValueKind.False
                            && evidence["reason"]?.GetValueKind() == JsonValueKind.String
                            && Text(evidence["reason"]).Trim().Length > 0,
                        $"{evidenceCase}.report.json: {candidate}'s parallelEvidence should have made false with a reason; it is {Shown(evidence)}");
                }

                break;

            case "winner-server-reset":
                // Its Given, a winner in at least one mode, is read from the record (EvidenceBlockComesFromTheReport).
                break;

            case "bepu-vector-pin":
                {
                    var pin = Candidate(report, "bepu")["vectorPin"];
                    Assert.True(
                        pin?.GetValueKind() == JsonValueKind.String && Text(pin).Trim().Length > 0,
                        $"{evidenceCase}.report.json: bepu's top-level vectorPin should be the pin and its server-wide effect; it is {Shown(pin)}");
                    break;
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(evidenceCase), evidenceCase, "Unknown case.");
        }
    }

    /// <summary>
    /// The record of the changed copy differs from the committed report's record in the row's <c>evidence</c> member and in
    /// nothing else: evidence does not decide (FR-027).
    /// </summary>
    private static void AssertOnlyTheRowsEvidenceDiffers(string evidenceCase, JsonObject record, JsonObject changed)
    {
        Assert.Equal(record.Select(member => member.Key).ToArray(), changed.Select(member => member.Key).ToArray());
        foreach (var (member, value) in record)
        {
            if (member != "evidence")
            {
                Assert.True(
                    JsonNode.DeepEquals(value, changed[member]),
                    $"{evidenceCase}: the record's {member} changed when only the report's evidence did; evidence does not decide. Before: {Shown(value)}; after: {Shown(changed[member])}");
            }
        }

        var rowMember = evidenceCase switch
        {
            "evidence-made" or "evidence-not-made" => "parallelPhases",
            "winner-server-reset" => "winnerLoadsExactlyOnServer",
            "bepu-vector-pin" => "bepuVectorPin",
            _ => throw new ArgumentOutOfRangeException(nameof(evidenceCase), evidenceCase, "Unknown case."),
        };
        foreach (var member in EvidenceMembers)
        {
            var before = record["evidence"]?[member];
            var after = changed["evidence"]?[member];
            var same = JsonNode.DeepEquals(before, after);
            Assert.True(
                member == rowMember ? !same : same,
                member == rowMember
                    ? $"{evidenceCase}: evidence.{member} did not change when the report's values it copies did: {Shown(after)}"
                    : $"{evidenceCase}: evidence.{member} changed when only the report's values of evidence.{rowMember} did. Before: {Shown(before)}; after: {Shown(after)}");
        }
    }

    /// <summary>
    /// A copy of the committed report with the row's copied values changed to values no committed file holds: each made
    /// run's <c>sameHashes</c> negated, each not-made run's reason extended, each winner's <c>US1.10</c> verdict turned to the
    /// other of <c>Pass</c> and <c>Fail</c>, or Bepu's <c>vectorPin</c> extended. Statuses, costs, Brotli bytes and divergence
    /// verdicts stay as they were, so the copy decides as the report does. The <c>winner-server-reset</c> copy keeps each
    /// winner Qualified beside its now failed <c>US1.10</c>, which FR-037 rules out; it exists only to show the value is
    /// copied, and is decided in process.
    /// </summary>
    private static JsonObject Changed(string evidenceCase, string reportText, JsonObject record)
    {
        var copy = ParseObject(reportText);
        switch (evidenceCase)
        {
            case "evidence-made":
                foreach (var (candidate, evidence) in ParallelEvidence(copy))
                {
                    if (evidence["made"]?.GetValueKind() == JsonValueKind.True)
                    {
                        evidence["sameHashes"] = evidence["sameHashes"]?.GetValueKind() != JsonValueKind.True;
                    }
                    else
                    {
                        evidence["reason"] = $"{Text(evidence["reason"])}; {candidate}: {Marker}";
                    }
                }

                break;

            case "evidence-not-made":
                foreach (var (candidate, evidence) in ParallelEvidence(copy))
                {
                    evidence["reason"] = $"{Text(evidence["reason"])}; {candidate}: {Marker}";
                }

                break;

            case "winner-server-reset":
                foreach (var winner in Winners(record))
                {
                    var check = ResetCheck(copy, winner);
                    check["verdict"] = Text(check["verdict"]) == "Pass" ? "Fail" : "Pass";
                }

                break;

            case "bepu-vector-pin":
                {
                    var bepu = Candidate(copy, "bepu");
                    bepu["vectorPin"] = $"{Text(bepu["vectorPin"])}; {Marker}";
                    break;
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(evidenceCase), evidenceCase, "Unknown case.");
        }

        return copy;
    }

    /// <summary>
    /// The <c>winner-server-reset</c> copy's Given: each winner of the committed record has its <c>US1.10</c> check
    /// <c>Fail</c> in the copy (it was <c>Pass</c> in the committed report, as FR-037 requires of a winner) while its status
    /// stays Qualified in every mode it won, the inconsistency the copy is made of.
    /// </summary>
    private static void AssertEachWinnerFailsItsResetCheckWhileQualified(string evidenceCase, JsonObject copy, JsonObject record)
    {
        var outcomes = Assert.IsType<JsonArray>(record["outcomes"]);
        foreach (var winner in Winners(record))
        {
            Assert.Equal("Fail", Text(ResetCheck(copy, winner)["verdict"]));
            var won = outcomes.Where(outcome => Text(outcome?["winner"]) == winner).Select(outcome => Text(outcome?["mode"])).ToArray();
            Assert.NotEmpty(won);
            foreach (var mode in won)
            {
                var status = Assert.Single(Assert.IsType<JsonArray>(Candidate(copy, winner)["statuses"]), entry => Text(entry?["mode"]) == mode);
                Assert.True(
                    Text(status?["status"]) == "Qualified",
                    $"{evidenceCase}: the copy should keep {winner} Qualified in {mode}, which it won, beside its failed US1.10; it is {Shown(status)}");
            }
        }
    }

    /// <summary>
    /// <see cref="DecisionRule.Decide"/> on the report <paramref name="json"/> over its real candidates, the record written
    /// by <see cref="DecisionRecordWriter.Write"/> as <c>vehicles decide</c> writes it; the rule must give a record.
    /// </summary>
    private static (JsonObject Record, byte[] Bytes) DecideInProcess(string label, string json)
    {
        using var document = JsonDocument.Parse(json);
        var result = DecisionRule.Decide(document.RootElement);
        Assert.True(result.Problems.Count == 0, $"the decision rule refused {label}:\n{string.Join('\n', result.Problems)}");
        Assert.NotNull(result.Record);
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(DecisionRecordWriter.Write(result.Record));
        return (ParseObject(Encoding.UTF8.GetString(bytes)), bytes);
    }

    /// <summary>Runs <c>simcore vehicles decide --report &lt;report&gt; --out &lt;output&gt;</c> in process; it must exit 0.</summary>
    private static (JsonObject Record, byte[] Bytes) Decide(string label, string report, string output)
    {
        var (exit, stdout, stderr) = SimcoreCli.Run("vehicles", "decide", "--report", report, "--out", output);
        Assert.True(exit == 0, $"vehicles decide on {label} exited {exit}, not 0; stdout: {stdout}; stderr: {stderr}");
        Assert.True(File.Exists(output), $"vehicles decide on {label} exited 0 but wrote no record at --out {output}");
        var bytes = File.ReadAllBytes(output);
        return (ParseObject(Encoding.UTF8.GetString(bytes)), bytes);
    }

    /// <summary>Asserts that <paramref name="candidate"/> is NotTested in every mode of <paramref name="report"/>.</summary>
    private static void AssertNotTestedInEveryMode(string evidenceCase, JsonObject report, string candidate)
    {
        var statuses = Assert.IsType<JsonArray>(Candidate(report, candidate)["statuses"]);
        var shown = string.Join(", ", statuses.Select(status => $"{Text(status?["mode"])} {Text(status?["status"])}"));
        Assert.True(
            statuses.Select(status => Text(status?["mode"])).SequenceEqual(Modes, StringComparer.Ordinal)
                && statuses.All(status => Text(status?["status"]) == "NotTested"),
            $"{evidenceCase}.report.json: {candidate} should be NotTested in every mode; it is {shown}");
    }

    /// <summary>Each real candidate's name and <c>parallelEvidence</c>, in the report's order.</summary>
    private static (string Candidate, JsonObject Evidence)[] ParallelEvidence(JsonObject report) =>
    [
        .. Assert.IsType<JsonArray>(report["candidates"]).Select(candidate =>
            (Text(candidate?["candidate"]), Assert.IsType<JsonObject>(candidate?["parallelEvidence"]))),
    ];

    private static JsonObject ParseObject(string json) => Assert.IsType<JsonObject>(JsonNode.Parse(json));

    private static string[] Split(string relative) => relative.Split('/');
}
