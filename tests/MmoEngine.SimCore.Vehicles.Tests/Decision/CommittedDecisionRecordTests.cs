using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Decision;

namespace MmoEngine.SimCore.Vehicles.Tests.Decision;

/// <summary>
/// A committed decision record read back, as <c>vehicles decision check-stale</c> and <c>vehicles decision gate-plan</c>
/// both read it (<c>CommittedDecisionRecord</c>; specs/016-vehicle-physics-selection/contracts/decision-record.md
/// #staleness-check: "A record validates when it is a JSON object with <c>formatVersion</c> 1, <c>outcomes[]</c> (each
/// outcome <c>BitExact</c>, <c>NonExact</c> or <c>None</c>, a winner exactly when the outcome is not None, and one entry per
/// mode, in the order <c>interp-prebuilt</c>, <c>interp-relinked</c>, <c>aot</c> [...]), <c>provisional</c> null or an
/// object with a boolean <c>flag</c> (and <c>condition</c> when it is true), the flag true exactly when some outcome is
/// NonExact [...], and a <c>fingerprint</c> of the shape above"; #gate-plan: "a record that fails to parse or validate,
/// exits 2 as <c>check-stale</c> does"; tasks.md T098, T102). A record either command accepted that broke one of these
/// rules could gate a mode under the wrong outcome or winner, or drop a NonExact record's provisional flag.
/// </summary>
/// <remarks>
/// Each row edits, in memory, a committed fixture record, <c>simcore/vehicles/fixtures/decision/&lt;case&gt;.expected.json</c>
/// (contracts/decision-record.md#fixture-reports), opened read-only, and parses the result with
/// <c>CommittedDecisionRecord.Parse</c>, the reader both commands go through. Both commands print the refusal as
/// <c>&lt;command&gt;: &lt;file&gt;: &lt;problem&gt;</c> and exit 2; the commands' refusals of a missing, truncated,
/// fingerprint-less, version-2 or outcome-invalid record are
/// <c>StalenessTests.ANamedMissingOrAnInvalidRecordExitsTwo</c> and <c>GatePlanTests.AnInvalidRecordExitsTwo</c>.
/// </remarks>
public sealed class CommittedDecisionRecordTests
{
    private const string FixtureRecords = "simcore/vehicles/fixtures/decision";

    /// <summary>The fixture record with Jolt BitExact in every mode and <c>provisional</c> null.</summary>
    private const string BitExactCase = "one-qualified";

    /// <summary>The fixture record with Bepu NonExact in every mode and the provisional flag.</summary>
    private const string NonExactCase = "nonexact-bepu";

    /// <summary>A row's problem that ends with this is followed by the parser's own text in parentheses.</summary>
    private const string ParserText = " (";

    /// <summary>The three build modes, in the record's order (FR-018).</summary>
    private static readonly string[] Modes = ["interp-prebuilt", "interp-relinked", "aot"];

    /// <summary>
    /// Rows <c>(defect, fixture case, the problem the refusal names)</c>: one per rule a record must meet, each broken
    /// alone in an otherwise valid record. A problem ending in <c> (</c> is followed by the parser's text.
    /// </summary>
    public static TheoryData<string, string, string> InvalidRecords => new()
    {
        { "not UTF-8", BitExactCase, "the record is not UTF-8" + ParserText },
        { "not JSON", BitExactCase, "the record is not valid JSON" + ParserText },
        { "a member twice", BitExactCase, "the record is not valid JSON" + ParserText },
        { "not an object", BitExactCase, "the record must be a JSON object" },
        { "formatVersion 2", BitExactCase, "formatVersion: is 2; must be 1" },
        { "no formatVersion", BitExactCase, "formatVersion: is missing; must be 1" },
        { "outcomes not an array", BitExactCase, "outcomes: must be an array" },
        { "an outcome not an object", BitExactCase, "outcomes: every entry must be an object" },
        { "an unknown mode", BitExactCase, "outcomes[].mode: is \"wasm\"; must be interp-prebuilt, interp-relinked, aot" },
        { "a mode not a string", BitExactCase, "outcomes[].mode: must be a string" },
        { "an unknown outcome", BitExactCase, "outcomes[].outcome: is \"Exact\"; must be BitExact, NonExact, None" },
        { "a None mode with a winner", BitExactCase, "outcomes[].winner: a None mode has a winner" },
        { "a BitExact mode with a null winner", BitExactCase, "outcomes[].winner: a BitExact mode has no winner" },
        { "a NonExact mode without a winner", NonExactCase, "outcomes[].winner: a NonExact mode has no winner" },
        { "no outcome", BitExactCase, "outcomes: modes are none; must be interp-prebuilt, interp-relinked, aot, each once, in that order" },
        { "no provisional", BitExactCase, "provisional: is required" },
        { "provisional a string", BitExactCase, "provisional: must be an object or null" },
        { "provisional.flag a string", NonExactCase, "provisional.flag: must be true or false" },
        { "provisional without a flag", NonExactCase, "provisional.flag: must be true or false" },
        { "the flag without a condition", NonExactCase, "provisional.condition: must be a string" },
        { "the flag false beside a NonExact mode", NonExactCase, "provisional.flag: is false; must be true, since interp-prebuilt is NonExact" },
        { "no fingerprint", BitExactCase, "fingerprint: is required" },
        { "fingerprint.engines not an array", BitExactCase, "fingerprint.engines: must be an array" },
        { "an engine fingerprint a number", BitExactCase, "fingerprint.engines[].fingerprint: bepu has no fingerprint or null" },
        { "a negative rules revision", BitExactCase, "fingerprint.vehicleRulesRevision: must be a whole number" },
        { "no vehicleConfig", BitExactCase, "fingerprint.vehicleConfig: must be a string" },
        { "a stream checksum a number", BitExactCase, "fingerprint.streams[].checksum: must be a string" },
    };

    /// <summary>
    /// Rows <c>(fixture case, the edit or none, each mode's outcome as <c>&lt;outcome&gt; &lt;winner|-&gt;</c>, whether it
    /// carries the provisional flag)</c>: committed records of each outcome, a record whose <c>provisional</c> is an object
    /// with the flag false and no NonExact mode (a flag of false counts as none), and one with a byte order mark.
    /// </summary>
    public static TheoryData<string, string, string[], bool> ValidRecords => new()
    {
        { BitExactCase, "none", ["BitExact jolt", "BitExact jolt", "BitExact jolt"], false },
        { NonExactCase, "none", ["NonExact bepu", "NonExact bepu", "NonExact bepu"], true },
        { "none-every-mode", "none", ["None -", "None -", "None -"], false },
        { "mixed-winners", "none", ["BitExact bepu", "BitExact bepu", "BitExact jolt"], false },
        { "mixed-mode", "none", ["None -", "None -", "NonExact bepu"], true },
        { BitExactCase, "the flag false with no NonExact mode", ["BitExact jolt", "BitExact jolt", "BitExact jolt"], false },
        { BitExactCase, "a byte order mark", ["BitExact jolt", "BitExact jolt", "BitExact jolt"], false },
    };

    /// <summary>
    /// contracts/decision-record.md#staleness-check's validity rules, one at a time. Given a copy of the row's committed
    /// fixture record (<c>one-qualified</c>, BitExact Jolt in every mode with <c>provisional</c> null, or
    /// <c>nonexact-bepu</c>, NonExact Bepu in every mode with the flag and its condition) with the row's one defect (bytes
    /// that are not UTF-8, text that does not parse, a member given twice, a root that is not an object, a
    /// <c>formatVersion</c> other than 1 or none, <c>outcomes</c> that is not an array of objects, a mode or outcome
    /// outside the contract's, a winner on a None mode or none on a BitExact or NonExact mode, no outcome,
    /// <c>provisional</c> missing or neither an object nor null, a flag that is not a boolean or is missing, a set flag
    /// without its condition, a false flag beside a NonExact mode, or a <c>fingerprint</c> missing or of another shape),
    /// When <c>CommittedDecisionRecord.Parse</c> reads it, Then it throws <see cref="InvalidDataException"/> whose message
    /// is exactly the row's problem, naming the member at fault (for the three parser rows, the row's text followed by the
    /// parser's in parentheses).
    /// </summary>
    [Theory]
    [MemberData(nameof(InvalidRecords))]
    public void AnInvalidRecordIsRefusedNamingItsProblem(string defect, string fixtureCase, string problem)
    {
        var bytes = WithDefect(defect, fixtureCase);

        var refused = Assert.Throws<InvalidDataException>(() => CommittedDecisionRecord.Parse(bytes));

        if (problem.EndsWith(ParserText, StringComparison.Ordinal))
        {
            Assert.True(
                refused.Message.StartsWith(problem, StringComparison.Ordinal) && refused.Message.EndsWith(')') && refused.Message.Length > problem.Length + 1,
                $"a record with {defect} was refused with \"{refused.Message}\"; it should start \"{problem}\" and end with the parser's text and \")\"");
        }
        else
        {
            Assert.Equal(problem, refused.Message);
        }
    }

    /// <summary>
    /// The same rules' valid side. Given the row's committed fixture record, as committed, with <c>provisional</c> set to
    /// <c>{"flag": false}</c> beside outcomes that are all BitExact, or preceded by a UTF-8 byte order mark, When
    /// <c>CommittedDecisionRecord.Parse</c> reads it, Then it does not refuse it and gives the record's outcomes, mode by mode
    /// in order with each winner, the provisional flag exactly when a mode is NonExact with FR-027's condition as
    /// <c>ProvisionalCondition</c>, and the record's <c>fingerprint</c>, member for member.
    /// </summary>
    [Theory]
    [MemberData(nameof(ValidRecords))]
    public void AValidRecordReadsBackItsOutcomesFlagAndFingerprint(string fixtureCase, string edit, string[] outcomes, bool provisional)
    {
        var record = FixtureRecord(fixtureCase);
        var text = edit switch
        {
            "none" => record.ToJsonString(),
            "the flag false with no NonExact mode" => Edited(record, r =>
            {
                Assert.Null(r["provisional"]);
                r["provisional"] = new JsonObject { ["flag"] = false };
            }),
            "a byte order mark" => "﻿" + record.ToJsonString(),
            _ => throw new ArgumentOutOfRangeException(nameof(edit), edit, "not an edit of this test"),
        };

        var read = CommittedDecisionRecord.Parse(Encoding.UTF8.GetBytes(text));

        Assert.Equal(Modes, read.ModeOutcomes.Select(outcome => outcome.Mode).ToArray());
        Assert.Equal(outcomes, read.ModeOutcomes.Select(outcome => $"{outcome.Outcome} {outcome.Winner ?? "-"}").ToArray());
        Assert.Equal(provisional, read.Provisional);
        Assert.Equal(provisional ? DecisionRecord.ProvisionalCondition : null, read.ProvisionalCondition);
        var fingerprint = JsonNode.Parse(read.Fingerprint.ToJson());
        Assert.True(
            JsonNode.DeepEquals(record["fingerprint"], fingerprint),
            $"{fixtureCase}: the fingerprint read back is {fingerprint?.ToJsonString()}; the record's is {record["fingerprint"]?.ToJsonString()}");
    }

    /// <summary>The row's record, as UTF-8 bytes, with its one defect.</summary>
    private static byte[] WithDefect(string defect, string fixtureCase)
    {
        var record = FixtureRecord(fixtureCase);
        switch (defect)
        {
            case "not UTF-8":
                {
                    // A lone continuation byte inside the decision text: well-formed JSON in every other respect.
                    var bytes = Encoding.UTF8.GetBytes(record.ToJsonString());
                    var at = bytes.AsSpan().IndexOf("Vehicle physics engine"u8);
                    Assert.True(at >= 0, $"{fixtureCase}.expected.json should name its decision");
                    bytes[at + 1] = 0x80;
                    return bytes;
                }

            case "not JSON":
                {
                    var text = record.ToJsonString();
                    return Encoding.UTF8.GetBytes(text[..(text.Length / 2)]);
                }

            case "a member twice":
                {
                    var text = record.ToJsonString();
                    Assert.StartsWith("{\"formatVersion\":1,", text, StringComparison.Ordinal);
                    return Encoding.UTF8.GetBytes("{\"formatVersion\":1," + text[1..]);
                }

            case "not an object":
                return Encoding.UTF8.GetBytes(new JsonArray(record).ToJsonString());

            default:
                return Encoding.UTF8.GetBytes(Edited(record, r => Edit(defect, r)));
        }
    }

    /// <summary>Applies one of the defects that keep the record parseable JSON.</summary>
    private static void Edit(string defect, JsonObject record)
    {
        var outcomes = Assert.IsType<JsonArray>(record["outcomes"]);
        var first = Assert.IsType<JsonObject>(outcomes[0]);
        var fingerprint = Assert.IsType<JsonObject>(record["fingerprint"]);
        switch (defect)
        {
            case "formatVersion 2":
                record["formatVersion"] = 2;
                break;
            case "no formatVersion":
                Assert.True(record.Remove("formatVersion"));
                break;
            case "outcomes not an array":
                record["outcomes"] = new JsonObject();
                break;
            case "an outcome not an object":
                outcomes[0] = "BitExact";
                break;
            case "an unknown mode":
                first["mode"] = "wasm";
                break;
            case "a mode not a string":
                first["mode"] = 1;
                break;
            case "an unknown outcome":
                first["outcome"] = "Exact";
                break;
            case "a None mode with a winner":
                Assert.Equal("jolt", (string?)first["winner"]);
                first["outcome"] = "None";
                break;
            case "a BitExact mode with a null winner":
                Assert.Equal("BitExact", (string?)first["outcome"]);
                first["winner"] = null;
                break;
            case "a NonExact mode without a winner":
                Assert.Equal("NonExact", (string?)first["outcome"]);
                Assert.True(first.Remove("winner"));
                break;
            case "no outcome":
                outcomes.Clear();
                break;
            case "no provisional":
                Assert.True(record.Remove("provisional"));
                break;
            case "provisional a string":
                record["provisional"] = "yes";
                break;
            case "provisional.flag a string":
                Provisional(record)["flag"] = "true";
                break;
            case "provisional without a flag":
                Assert.True(Provisional(record).Remove("flag"));
                break;
            case "the flag without a condition":
                Assert.True(Provisional(record).Remove("condition"));
                break;
            case "the flag false beside a NonExact mode":
                Provisional(record)["flag"] = false;
                break;
            case "no fingerprint":
                Assert.True(record.Remove("fingerprint"));
                break;
            case "fingerprint.engines not an array":
                fingerprint["engines"] = "bepu";
                break;
            case "an engine fingerprint a number":
                {
                    var engine = Assert.IsType<JsonObject>(Assert.IsType<JsonArray>(fingerprint["engines"])[0]);
                    Assert.Equal("bepu", (string?)engine["engine"]);
                    engine["fingerprint"] = 7;
                    break;
                }

            case "a negative rules revision":
                fingerprint["vehicleRulesRevision"] = -1;
                break;
            case "no vehicleConfig":
                Assert.True(fingerprint.Remove("vehicleConfig"));
                break;
            case "a stream checksum a number":
                Assert.IsType<JsonObject>(Assert.IsType<JsonArray>(fingerprint["streams"])[0])["checksum"] = 7;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(defect), defect, "not a defect of this test");
        }
    }

    /// <summary>The record's <c>provisional</c> object, which the NonExact fixture record carries with its flag set.</summary>
    private static JsonObject Provisional(JsonObject record)
    {
        var provisional = Assert.IsType<JsonObject>(record["provisional"]);
        Assert.Equal(JsonValueKind.True, provisional["flag"]?.GetValueKind());
        return provisional;
    }

    private static string Edited(JsonObject record, Action<JsonObject> edit)
    {
        edit(record);
        return record.ToJsonString();
    }

    /// <summary>The committed fixture record, read-only.</summary>
    private static JsonObject FixtureRecord(string fixtureCase) =>
        Assert.IsType<JsonObject>(JsonNode.Parse(RepoPaths.ReadAllText($"{FixtureRecords}/{fixtureCase}.expected.json".Split('/'))));
}
