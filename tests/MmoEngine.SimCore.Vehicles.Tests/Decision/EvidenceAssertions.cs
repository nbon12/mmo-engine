using System.Text.Json;
using System.Text.Json.Nodes;

namespace MmoEngine.SimCore.Vehicles.Tests.Decision;

/// <summary>
/// The decision record's <c>evidence</c> block against the report it was decided from (FR-027;
/// specs/016-vehicle-physics-selection/contracts/decision-record.md#record: <c>evidence.winnerLoadsExactlyOnServer</c>
/// "from each winner's US1 scenario 10 check in the report; empty when every mode is None",
/// <c>evidence.parallelPhases</c> "per candidate, its report <c>parallelEvidence</c> [...] a run not made carries its
/// reason", <c>evidence.bepuVectorPin</c> "Bepu's report <c>vectorPin</c>"), shared by
/// <see cref="DecisionRuleTests"/> (every fixture case, tasks.md T096) and <see cref="DecisionRecordEvidenceTests"/> (the
/// evidence cases, tasks.md T100a), so both hold every record to the same rules.
/// </summary>
internal static class EvidenceAssertions
{
    /// <summary>The record's <c>evidence</c> members, in the contract's order.</summary>
    private static readonly string[] EvidenceMembers = ["winnerLoadsExactlyOnServer", "parallelPhases", "bepuVectorPin"];

    /// <summary>A <c>winnerLoadsExactlyOnServer</c> entry's members, in the contract's order.</summary>
    private static readonly string[] WinnerMembers = ["candidate", "serverResetEquivalent"];

    /// <summary>
    /// Every <c>evidence</c> member of <paramref name="record"/> equals the values of <paramref name="report"/> it is copied
    /// from: the three members in the contract's order; <c>parallelPhases</c> one entry per real candidate in the report's
    /// <c>candidates</c> order, each naming its <c>candidate</c> and holding every member of that candidate's
    /// <c>parallelEvidence</c> with an equal value (<c>citation</c> and <c>reason</c> included; a run not made has no
    /// <c>threads</c> or <c>sameHashes</c>, whatever the report holds); <c>winnerLoadsExactlyOnServer</c> exactly the
    /// record's distinct winners, none listed twice, each entry exactly <c>{candidate, serverResetEquivalent}</c>, the
    /// latter true when that candidate's <c>US1.10</c> check in the report is <c>Pass</c> and false when it is <c>Fail</c>
    /// (a winner's check ran, so it is one of the two); and <c>bepuVectorPin</c> equal to Bepu's top-level
    /// <c>vectorPin</c>.
    /// </summary>
    public static void AssertEvidenceIsTheReports(string label, JsonObject report, JsonObject record)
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

    /// <summary>The record's distinct winners, in mode order.</summary>
    public static string[] Winners(JsonObject record) =>
    [
        .. Assert.IsType<JsonArray>(record["outcomes"])
            .Select(outcome => outcome?["winner"])
            .OfType<JsonNode>()
            .Select(Text)
            .Distinct(StringComparer.Ordinal),
    ];

    /// <summary>The report's entry for the real candidate <paramref name="name"/>.</summary>
    public static JsonObject Candidate(JsonObject report, string name) =>
        Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(report["candidates"]), candidate => Text(candidate?["candidate"]) == name));

    /// <summary>The candidate's US1 scenario 10 check, server reset equivalence, in the report.</summary>
    public static JsonObject ResetCheck(JsonObject report, string candidate) =>
        Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(Candidate(report, candidate)["checks"]), check => Text(check?["scenario"]) == "US1.10"));

    /// <summary>A JSON string's value, or the node's JSON (<c>null</c> for none), for comparisons and messages.</summary>
    public static string Text(JsonNode? node) =>
        node is null ? "null" : node.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : node.ToJsonString();

    /// <summary>The node's JSON, for messages.</summary>
    public static string Shown(JsonNode? node) => node?.ToJsonString() ?? "null";
}
