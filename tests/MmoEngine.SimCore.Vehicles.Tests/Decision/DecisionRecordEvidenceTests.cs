using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using MmoEngine.SimCore.Tests.Support;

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
/// Every decision checks the whole <c>evidence</c> block against the report it decided, whatever the row: its members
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

    /// <summary>The record's <c>evidence</c> members, in the contract's order.</summary>
    private static readonly string[] EvidenceMembers = ["winnerLoadsExactlyOnServer", "parallelPhases", "bepuVectorPin"];

    /// <summary>A <c>winnerLoadsExactlyOnServer</c> entry's members, in the contract's order.</summary>
    private static readonly string[] WinnerMembers = ["candidate", "serverResetEquivalent"];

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
    /// FR-027 and contracts/decision-record.md, row by row. <c>evidence-made</c>: Given a report in which each candidate's
    /// <c>parallelEvidence</c> has <c>made</c> true, <c>threads</c> [1, 4] and a <c>sameHashes</c>, When <c>simcore vehicles
    /// decide</c> decides it, Then <c>evidence.parallelPhases</c> holds the same values per candidate, in the report's
    /// candidate order. <c>evidence-not-made</c>: Given each candidate's <c>parallelEvidence</c> with <c>made</c> false and a
    /// reason, Then each entry carries that reason and never <c>threads</c> or <c>sameHashes</c>.
    /// <c>winner-server-reset</c>: Given a report whose decision names a winner in at least one mode, Then
    /// <c>evidence.winnerLoadsExactlyOnServer</c> lists each mode's winner with <c>serverResetEquivalent</c> equal to that
    /// winner's US1 scenario 10 check verdict in the report; and Given <c>none-every-mode</c>, whose every mode is None, the
    /// list is empty. <c>bepu-vector-pin</c>: Given Bepu's top-level <c>vectorPin</c>, Then <c>evidence.bepuVectorPin</c>
    /// equals it. In every row the command exits 0, the whole <c>evidence</c> block comes from the report decided, the record
    /// equals the committed <c>&lt;case&gt;.expected.json</c> byte for byte, and the copy of the report with the row's values
    /// changed gives a record that follows the copy and differs from the first only in the row's <c>evidence</c> member.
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
        var copyPath = work.Combine("changed.report.json");
        File.WriteAllText(copyPath, copy.ToJsonString(Indented) + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        var (changed, _) = Decide($"{evidenceCase} with its row's values changed", copyPath, work.Combine("changed.decision.json"));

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
                foreach (var (candidate, evidence) in ParallelEvidence(report))
                {
                    Assert.True(
                        evidence["made"]?.GetValueKind() == JsonValueKind.True
                            && Shown(evidence["threads"]) == "[1,4]"
                            && evidence["sameHashes"]?.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
                        $"{evidenceCase}.report.json: {candidate}'s parallelEvidence should have made true, threads [1,4] and a sameHashes; it is {Shown(evidence)}");
                }

                break;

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
    /// Every <c>evidence</c> member of <paramref name="record"/> equals the values of <paramref name="report"/> it is copied
    /// from (contracts/decision-record.md#record).
    /// </summary>
    private static void AssertEvidenceIsTheReports(string label, JsonObject report, JsonObject record)
    {
        var evidence = Assert.IsType<JsonObject>(record["evidence"]);
        Assert.Equal(EvidenceMembers, evidence.Select(member => member.Key).ToArray());

        var candidates = Assert.IsType<JsonArray>(report["candidates"]);
        var phases = Assert.IsType<JsonArray>(evidence["parallelPhases"]);
        Assert.Equal(
            candidates.Select(candidate => Text(candidate?["candidate"])).ToArray(),
            phases.Select(phase => Text(phase?["candidate"])).ToArray());
        for (var i = 0; i < candidates.Count; i++)
        {
            var name = Text(candidates[i]?["candidate"]);
            var source = Assert.IsType<JsonObject>(candidates[i]?["parallelEvidence"]);
            var entry = Assert.IsType<JsonObject>(phases[i]);
            var made = source["made"]?.GetValueKind() == JsonValueKind.True;
            foreach (var (member, value) in source)
            {
                if (!made && member is "threads" or "sameHashes")
                {
                    continue;
                }

                Assert.True(
                    entry.TryGetPropertyValue(member, out var copied),
                    $"{label}: evidence.parallelPhases[{i}] ({name}) has no {member}, which the report's parallelEvidence holds; the entry is {Shown(entry)}");
                Assert.True(
                    JsonNode.DeepEquals(value, copied),
                    $"{label}: evidence.parallelPhases[{i}].{member} ({name}) is {Shown(copied)}; the report's parallelEvidence.{member} is {Shown(value)}");
            }

            if (!made)
            {
                Assert.False(entry.ContainsKey("threads"), $"{label}: evidence.parallelPhases[{i}] ({name}) was not made, so it carries no threads; the entry is {Shown(entry)}");
                Assert.False(entry.ContainsKey("sameHashes"), $"{label}: evidence.parallelPhases[{i}] ({name}) was not made, so it carries no sameHashes; the entry is {Shown(entry)}");
            }
        }

        var winners = Winners(record);
        var listed = Assert.IsType<JsonArray>(evidence["winnerLoadsExactlyOnServer"]);
        var names = listed.Select(entry => Text(entry?["candidate"])).ToArray();
        Assert.True(
            names.Distinct(StringComparer.Ordinal).Count() == names.Length,
            $"{label}: evidence.winnerLoadsExactlyOnServer lists a winner twice: {Shown(listed)}");
        Assert.True(
            winners.Order(StringComparer.Ordinal).SequenceEqual(names.Order(StringComparer.Ordinal), StringComparer.Ordinal),
            $"{label}: evidence.winnerLoadsExactlyOnServer lists {string.Join(", ", names)}; the record's winners are {string.Join(", ", winners)}");
        foreach (var node in listed)
        {
            var entry = Assert.IsType<JsonObject>(node);
            Assert.Equal(WinnerMembers, entry.Select(member => member.Key).ToArray());
            var candidate = Text(entry["candidate"]);
            var verdict = Text(ResetCheck(report, candidate)["verdict"]);
            Assert.True(verdict is "Pass" or "Fail", $"{label}: the winner {candidate}'s US1.10 check in the report is {verdict}; a winner's check ran, so it is Pass or Fail");
            var equivalent = entry["serverResetEquivalent"];
            Assert.True(
                equivalent?.GetValueKind() == (verdict == "Pass" ? JsonValueKind.True : JsonValueKind.False),
                $"{label}: {candidate}'s serverResetEquivalent is {Shown(equivalent)}; its US1.10 check in the report is {verdict}");
        }

        var pin = Candidate(report, "bepu")["vectorPin"];
        Assert.True(
            JsonNode.DeepEquals(pin, evidence["bepuVectorPin"]),
            $"{label}: evidence.bepuVectorPin is {Shown(evidence["bepuVectorPin"])}; bepu's vectorPin in the report is {Shown(pin)}");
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
    /// verdicts stay as they were, so the copy decides as the report does.
    /// </summary>
    private static JsonObject Changed(string evidenceCase, string reportText, JsonObject record)
    {
        var copy = ParseObject(reportText);
        switch (evidenceCase)
        {
            case "evidence-made":
                foreach (var (_, evidence) in ParallelEvidence(copy))
                {
                    evidence["sameHashes"] = evidence["sameHashes"]?.GetValueKind() != JsonValueKind.True;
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

    /// <summary>Runs <c>simcore vehicles decide --report &lt;report&gt; --out &lt;output&gt;</c> in process; it must exit 0.</summary>
    private static (JsonObject Record, byte[] Bytes) Decide(string label, string report, string output)
    {
        var (exit, stdout, stderr) = SimcoreCli.Run("vehicles", "decide", "--report", report, "--out", output);
        Assert.True(exit == 0, $"vehicles decide on {label} exited {exit}, not 0; stdout: {stdout}; stderr: {stderr}");
        Assert.True(File.Exists(output), $"vehicles decide on {label} exited 0 but wrote no record at --out {output}");
        var bytes = File.ReadAllBytes(output);
        return (ParseObject(Encoding.UTF8.GetString(bytes)), bytes);
    }

    /// <summary>Each real candidate's name and <c>parallelEvidence</c>, in the report's order.</summary>
    private static (string Candidate, JsonObject Evidence)[] ParallelEvidence(JsonObject report) =>
    [
        .. Assert.IsType<JsonArray>(report["candidates"]).Select(candidate =>
            (Text(candidate?["candidate"]), Assert.IsType<JsonObject>(candidate?["parallelEvidence"]))),
    ];

    /// <summary>The record's distinct winners, in mode order.</summary>
    private static string[] Winners(JsonObject record) =>
    [
        .. Assert.IsType<JsonArray>(record["outcomes"])
            .Select(outcome => outcome?["winner"])
            .OfType<JsonNode>()
            .Select(Text)
            .Distinct(StringComparer.Ordinal),
    ];

    /// <summary>The report's entry for the real candidate <paramref name="name"/>.</summary>
    private static JsonObject Candidate(JsonObject report, string name) =>
        Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(report["candidates"]), candidate => Text(candidate?["candidate"]) == name));

    /// <summary>The candidate's US1 scenario 10 check, server reset equivalence, in the report.</summary>
    private static JsonObject ResetCheck(JsonObject report, string candidate) =>
        Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(Candidate(report, candidate)["checks"]), check => Text(check?["scenario"]) == "US1.10"));

    private static JsonObject ParseObject(string json) => Assert.IsType<JsonObject>(JsonNode.Parse(json));

    /// <summary>A JSON string's value, or the node's JSON (<c>null</c> for none), for comparisons and messages.</summary>
    private static string Text(JsonNode? node) =>
        node is null ? "null" : node.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : node.ToJsonString();

    /// <summary>The node's JSON, for messages.</summary>
    private static string Shown(JsonNode? node) => node?.ToJsonString() ?? "null";

    private static string[] Split(string relative) => relative.Split('/');
}
