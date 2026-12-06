using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Decision;
using MmoEngine.SimCore.Vehicles.Selection.Orchestration;
using MmoEngine.SimCore.Vehicles.Selection.Report;

namespace MmoEngine.SimCore.Vehicles.Tests.Decision;

/// <summary>
/// The decision rule and the decision record on the committed fixture reports (FR-026, FR-027, SC-003; US3 scenarios 1
/// to 7, 10 and 11; specs/016-vehicle-physics-selection/contracts/decision-record.md, "The rule, per mode", Record,
/// "Exit codes and output" and "Fixture reports"; tasks.md T096, T097, T101). The US3 Independent Test's first half: "Run
/// the decision command on a committed set of fixture reports and compare each record with its expected record. The set
/// covers every branch of the rule, its band boundaries, the mixed-mode case and a cheapest candidate that is Diverged
/// (scenarios 1 to 6, 10 and 11)." In every scenario "a value x of a candidate ties with the lowest value L of its kind
/// among the candidates compared when x ≤ 1.10 × L, inclusive (FR-026)."
/// </summary>
/// <remarks>
/// <para>
/// Every decision runs <c>simcore vehicles decide --report &lt;report&gt; --out &lt;tmp&gt;/&lt;case&gt;.decision.json</c> in a
/// fresh child process whose working directory is the repository root
/// (<see cref="SimcoreCli.RunInFreshProcess(string[])"/>), so the command finds whatever it reads there as it would in CI;
/// the committed fixtures under <c>simcore/vehicles/fixtures/decision/</c> are only read, and every file a test writes goes
/// in its own <see cref="TempDirectories"/> directory, outside the repository.
/// </para>
/// <para>
/// The byte comparison alone would only prove that the command still writes what it wrote when the expected record was
/// committed. So each case's report is also read here as plain JSON, and the rule of contracts/decision-record.md is
/// applied to it by this class's own reference (<see cref="Rule"/>: the candidates' statuses in the mode, each Qualified
/// candidate's cost c, <c>browser[m].stepCost[chromium-worker, vehicles 1].meanMicros</c>, and Brotli bytes d,
/// <c>browser[m].download.brotliBytes</c>, as <see cref="decimal"/>; Bepu's divergence verdicts in the mode and the streams
/// each required build compared; the band the report's own <c>tieBand</c>, as <c>decide</c> reads it, which every fixture
/// report gives as 0.1, the 1.10 × L of US3). The record must give that reference's outcome,
/// winner, branch and tied sets in every mode, and the contract's other members (statuses and reasons, deciding numbers,
/// provenance, fingerprint, evidence, provisional flag, <c>gate9</c>, amendment candidates) as the report gives them. Each
/// row then checks that its report really is the scenario it covers (the Given, read from the report) and that the record
/// states the scenario's Then. A report that is not its scenario fails with a message naming the case, never vacuously.
/// </para>
/// <para>
/// The API these tests call beyond the contract, settled here (tasks.md T096, T101), in
/// <c>MmoEngine.SimCore.Vehicles.Selection.Decision</c>: <c>DecisionRecord.ConditionalOn</c>,
/// <c>DecisionRecord.ProvisionalCondition</c> and <c>DecisionRecord.ProvisionalGivesUp</c>, string constants holding the
/// contract's texts that the record writes as <c>conditionalOn</c>, <c>provisional.condition</c> and
/// <c>provisional.givesUp</c>. Settled for the record's shape: a <c>reasoning[]</c> entry's <c>lowestBrotli</c> is
/// <c>{candidate, brotliBytes}</c> as <c>lowestCost</c> is <c>{candidate, meanMicros}</c>; <c>lowestBrotli</c>,
/// <c>brotliTied</c> and <c>tieBreak</c> are null when the cost-tied set has one member; <c>tieBreak</c> is null unless rule
/// step 1.4 decides, and then names the comparison that decided, <c>lowest cost</c>, <c>fewest Brotli bytes</c> or
/// <c>order bepu, jolt, rapier</c>, as the reference rule computes it; a branch other than <c>qualified</c> has null cost
/// and Brotli sets and <c>qualified</c> exactly <c>[]</c>; the last step is <c>&lt;winner&gt; wins</c>, <c>bepu wins with
/// NonExact</c> or <c>no winner</c>, by branch; <c>gate9.statement</c> names each BitExact mode followed by its winner, in mode order, says "would be
/// met once gate 9 picks" when some but not every mode is BitExact, "does not by itself meet gate 9's vehicle exit
/// criterion" when a mode is NonExact, and "gate 9's vehicle exit criterion is not met" when every mode is None (FR-027,
/// US3 scenarios 4 and 5); <c>provenance.engines</c> holds each candidate's <c>identity</c>, in the report's order; a
/// <c>decidingNumbers[]</c> entry names its <c>mode</c> and <c>candidate</c> and gives <c>meanMicros</c> and
/// <c>brotliBytes</c> as the report does and <c>divergence</c> as each quantity's largest <c>max</c> among the candidate's
/// results in the mode (null with none), one per candidate with any of them in the mode, in the report's order and no other;
/// <c>amendmentCandidates[]</c> lists each
/// blocked component once per candidate that needs it.
/// </para>
/// <para>
/// tasks.md T101 commits the 24 cases of contracts/decision-record.md#fixture-reports as
/// <c>&lt;case&gt;.report.json</c> (a report <c>vehicles select validate-report</c> accepts) and
/// <c>&lt;case&gt;.expected.json</c> (the record <c>vehicles decide</c> writes for it, UTF-8 with LF and no byte order
/// mark). Each report gives every number the rule reads for each Qualified candidate, a divergence result of Bepu in each
/// mode where Bepu is Diverged with no qualifier, and at least one non-null engine fingerprint. A row whose scenario does
/// not name its modes holds in every mode. So that each case shows what it covers rather than passing by coincidence:
/// <c>cost-tie-brotli-decides</c>' Brotli winner is dearer than the cheapest qualifier; <c>equal-cost-fewest-brotli-wins</c>'
/// winner comes after the other qualifier in the order Bepu, Jolt, Rapier; <c>exact-equal-fixed-order</c> has a mode with
/// Bepu and Jolt at exactly equal values (Bepu wins) and a mode with Jolt at 100 µs against Bepu at 109 µs and Brotli bytes
/// 500 : 540 (Jolt wins); and no number <c>deciding-metric-distractors</c> uses as a distractor equals a deciding value or
/// a threshold.
/// </para>
/// </remarks>
public sealed partial class DecisionRuleTests
{
    private const string BitExact = "BitExact";
    private const string NonExact = "NonExact";
    private const string None = "None";
    private const string Qualified = "Qualified";
    private const string Diverged = "Diverged";
    private const string Bepu = "bepu";
    private const string Jolt = "jolt";
    private const string Rapier = "rapier";
    private const string ChromiumWorker = "chromium-worker";
    private const string Node = "node";
    private const string WithinBounds = "WithinBounds";
    private const string BeyondBounds = "BeyondBounds";
    private const string LicenseNotAllowed = "LicenseNotAllowed";
    private const string RecordDiverged = "RecordDiverged";
    private const string ResetDiverged = "ResetDiverged";
    private const string ReportSuffix = ".report.json";

    /// <summary><see cref="Undecidable"/>'s changes: the mode's browser build unmeasured (<c>produced</c> false with a reason).</summary>
    private const string Unmeasured = "unmeasured";

    /// <summary><see cref="Undecidable"/>'s changes: the Chromium Worker step cost at 1 vehicle (c) removed.</summary>
    private const string NoDecidingCost = "no chromium-worker step cost at 1 vehicle";

    /// <summary><see cref="Undecidable"/>'s changes: <c>download.brotliBytes</c> (d) removed.</summary>
    private const string NoBrotliBytes = "no Brotli bytes";

    /// <summary><see cref="Uncomparable"/>'s members: c, the Chromium Worker step cost at 1 vehicle.</summary>
    private const string MeanMicros = "meanMicros";

    /// <summary><see cref="Uncomparable"/>'s members: d, <c>download.brotliBytes</c>.</summary>
    private const string BrotliBytes = "brotliBytes";
    private const string ExpectedSuffix = ".expected.json";

    /// <summary>The record's <c>conditionalOn</c> when the choice is conditional (contracts/decision-record.md, Record).</summary>
    private const string ConditionalOnText = "gate 9's WebAssembly build-mode decision";

    /// <summary>The provisional flag's exact condition (FR-027; contracts/decision-record.md, Record).</summary>
    private const string ProvisionalConditionText =
        "vehicle correction distances under the 014 network profiles (harness/profiles/*.json) are not measured against stated bounds";

    /// <summary>What a NonExact record gives up (FR-027; contracts/decision-record.md, Record), with its en dash.</summary>
    private const string ProvisionalGivesUpText =
        "bit-exact agreement for every world that contains vehicles, including after vehicle–character interaction lands";

    /// <summary><c>tieBreak</c> when rule step 1.4's lower cost decided (contracts/decision-record.md, Record).</summary>
    private const string LowestCostTieBreak = "lowest cost";

    /// <summary><c>tieBreak</c> when rule step 1.4's fewer Brotli bytes, among the candidates at the lowest cost, decided.</summary>
    private const string FewestBrotliTieBreak = "fewest Brotli bytes";

    /// <summary><c>tieBreak</c> when rule step 1.4's fixed order decided, both values exactly equal.</summary>
    private const string FixedOrderTieBreak = "order bepu, jolt, rapier";

    /// <summary>The last step of a mode Bepu wins NonExact (contracts/decision-record.md, Record).</summary>
    private const string NonExactLastStep = "bepu wins with NonExact";

    /// <summary>The last step of a mode with no winner.</summary>
    private const string NoWinnerLastStep = "no winner";

    /// <summary>What <c>gate9.statement</c> says when a mode is NonExact (US3 scenario 4, FR-027).</summary>
    private const string NotByItself = "does not by itself meet gate 9's vehicle exit criterion";

    /// <summary>What <c>gate9.statement</c> says when every mode is None (US3 scenario 5).</summary>
    private const string CriterionNotMet = "gate 9's vehicle exit criterion is not met";

    /// <summary>What <c>gate9.statement</c> adds when some mode, not every mode, is BitExact (contracts/decision-record.md, <c>gate9</c>).</summary>
    private const string WouldBeMet = "would be met once gate 9 picks";

    /// <summary>A divergence gap: every result of Bepu on the row's build removed.</summary>
    private const string BuildWithoutResults = "build without results";

    /// <summary>A divergence gap: Bepu's result for one stream on the row's build removed.</summary>
    private const string StreamWithoutAResult = "stream without a result";

    /// <summary>A divergence gap: the row's build counting more streams compared than Bepu has results for there.</summary>
    private const string MoreStreamsCompared = "more streams compared";

    /// <summary>A stream path no repository holds, which <see cref="TheRecordsFingerprintIsTheReports"/> adds to a copy's fingerprint.</summary>
    private const string NoRepositoryStream = "simcore/vehicles/streams/zz-no-repository/no-such-stream.mmrs";

    /// <summary>A vehicle rules revision no repository has.</summary>
    private const int NoRepositoryRevision = 9999;

    /// <summary>A vehicle configuration fingerprint no repository has.</summary>
    private const string NoRepositoryVehicleConfig = "deadbeef0c0ffee0";

    /// <summary>A selection configuration fingerprint no repository has.</summary>
    private const string NoRepositorySelectionConfig = "feedface0c0ffee0";

    /// <summary>The cases of contracts/decision-record.md#fixture-reports: exactly 24.</summary>
    private static readonly string[] CaseNames =
    [
        "one-qualified",
        "cheapest-wins",
        "deciding-metric-distractors",
        "cost-tie-brotli-decides",
        "both-tie-lowest-cost-wins",
        "exact-equal-fixed-order",
        "equal-cost-fewest-brotli-wins",
        "nonexact-bepu",
        "none-bepu-beyond-bound",
        "none-bepu-failed",
        "none-every-mode",
        "none-bepu-notbuilt",
        "none-bepu-licenseblocked",
        "nottested-license-blocked",
        "mixed-mode",
        "mixed-winners",
        "partial-bitexact",
        "cost-100-110",
        "cost-100-110.01",
        "cost-100-109-115",
        "brotli-100-110",
        "brotli-100-110.01",
        "brotli-100-109-115",
        "cheapest-diverged",
    ];

    /// <summary>
    /// The per-mode outcome and winner (<c>&lt;outcome&gt; &lt;winner|-&gt;</c>, in the order <c>interp-prebuilt</c>,
    /// <c>interp-relinked</c>, <c>aot</c>) of each case whose scenario states them; the other cases' winners follow from
    /// their reports, which their rows check.
    /// </summary>
    private static readonly Dictionary<string, string[]> StatedOutcomes = new(StringComparer.Ordinal)
    {
        ["deciding-metric-distractors"] = ["BitExact jolt", "BitExact jolt", "BitExact jolt"],
        ["both-tie-lowest-cost-wins"] = ["BitExact jolt", "BitExact jolt", "BitExact jolt"],
        ["nonexact-bepu"] = ["NonExact bepu", "NonExact bepu", "NonExact bepu"],
        ["none-bepu-beyond-bound"] = ["None -", "None -", "None -"],
        ["none-bepu-failed"] = ["None -", "None -", "None -"],
        ["none-every-mode"] = ["None -", "None -", "None -"],
        ["none-bepu-notbuilt"] = ["None -", "None -", "None -"],
        ["none-bepu-licenseblocked"] = ["None -", "None -", "None -"],
        ["nottested-license-blocked"] = ["BitExact jolt", "BitExact jolt", "BitExact jolt"],
        ["mixed-mode"] = ["None -", "None -", "NonExact bepu"],
        ["mixed-winners"] = ["BitExact bepu", "BitExact bepu", "BitExact jolt"],
        ["partial-bitexact"] = ["BitExact jolt", "BitExact jolt", "None -"],
    };

    /// <summary>The three build modes in the report's order (FR-018).</summary>
    private static readonly string[] Modes = ["interp-prebuilt", "interp-relinked", "aot"];

    /// <summary>The order that decides only among exactly equal values (FR-026 step 1.4).</summary>
    private static readonly string[] FixedOrder = [Bepu, Jolt, Rapier];

    /// <summary>The fixture pair's names, which never take part in the real decision.</summary>
    private static readonly string[] FixtureNames = ["fixture", "fixture-perturbed"];

    /// <summary>The cross-build reason codes, the only ones a Diverged status holds (FR-037).</summary>
    private static readonly string[] CrossBuildCodes = [RecordDiverged, ResetDiverged];

    /// <summary>The <c>reasoning[]</c> members that only the <c>qualified</c> branch forms.</summary>
    private static readonly string[] QualifiedBranchMembers = ["lowestCost", "costTied", "lowestBrotli", "brotliTied", "tieBreak"];

    /// <summary>The record's members, in the contract's order.</summary>
    private static readonly string[] RecordMembers =
    [
        "formatVersion", "decision", "gate", "rule", "outcomes", "conditional", "conditionalOn", "reasoning", "candidates",
        "decidingNumbers", "provenance", "fingerprint", "evidence", "provisional", "gate9", "amendmentCandidates",
    ];

    /// <summary>The members of the record's <c>provisional</c> when it is not null.</summary>
    private static readonly string[] ProvisionalMembers = ["flag", "condition", "givesUp"];

    /// <summary>The members of a <c>fingerprint</c>, in the contract's order (contracts/selection-report.md#fields).</summary>
    private static readonly string[] FingerprintMembers = ["engines", "vehicleRulesRevision", "vehicleConfig", "selectionConfig", "streams"];

    /// <summary>The members of a <c>decidingNumbers[]</c> entry's <c>divergence</c>, in the contract's order.</summary>
    private static readonly string[] DivergenceQuantities = ["position", "orientation", "linearVelocity"];

    /// <summary>Writes a changed report copy with two-space indentation, LF and only the escapes JSON requires.</summary>
    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>One row per case of contracts/decision-record.md#fixture-reports, by name.</summary>
    public static TheoryData<string> Cases => [.. CaseNames];

    /// <summary>
    /// The cases in which a fixture candidate that took part would change the record: no real qualifier in any mode
    /// (<c>none-every-mode</c>, <c>nonexact-bepu</c>) or one that a cheaper qualifier would beat (<c>one-qualified</c>).
    /// </summary>
    public static TheoryData<string> FixtureIndependenceCases => ["none-every-mode", "nonexact-bepu", "one-qualified"];

    /// <summary>
    /// US3 scenarios 1 to 6, 10 and 11 and SC-003, case by case. Given the committed <c>&lt;case&gt;.report.json</c>, When
    /// <c>vehicles decide</c> runs on it, Then it exits 0, prints one <c>&lt;mode&gt;: &lt;outcome&gt; &lt;winner|-&gt;</c>
    /// line per mode and the <c>decision: …; provisional: …</c> line, and writes the committed <c>&lt;case&gt;.expected.json</c>
    /// byte for byte; and that record follows FR-026 and FR-027 on the report (see the class remarks) and states the case's
    /// Then: <c>one-qualified</c> (US3.1) the one candidate Qualified in every mode wins BitExact in every mode;
    /// <c>cheapest-wins</c> (US3.2) the lowest cost wins when every other qualifier's exceeds 1.10 × it;
    /// <c>deciding-metric-distractors</c> (US3.2, US3.3) Jolt wins although it is the dearest or largest on every value
    /// that does not decide, and the steps cite none of those values; <c>cost-tie-brotli-decides</c>,
    /// <c>both-tie-lowest-cost-wins</c>, <c>exact-equal-fixed-order</c> and <c>equal-cost-fewest-brotli-wins</c> (US3.3)
    /// the Brotli band narrows a cost tie, then the lowest cost wins, then the fewest Brotli bytes, and Bepu comes before Jolt
    /// only on exactly equal values (Jolt 100 µs and 500 KB wins against Bepu 109 µs and 540 KB); <c>nonexact-bepu</c>
    /// (US3.4) Bepu NonExact with the provisional flag, its exact condition and what it gives up, and a statement that it
    /// does not by itself meet gate 9's vehicle exit criterion; <c>none-bepu-beyond-bound</c>, <c>none-bepu-failed</c>,
    /// <c>none-every-mode</c>, <c>none-bepu-notbuilt</c> and <c>none-bepu-licenseblocked</c> (US3.5) None with each
    /// candidate's status and reasons per mode, the criterion stated not met, and the LicenseBlocked component among the
    /// amendment candidates; <c>nottested-license-blocked</c> (FR-031) Jolt BitExact and Rapier NotTested with both its
    /// reasons and foldhash 0.2.0 Zlib as an amendment candidate needed by Rapier; <c>mixed-mode</c>,
    /// <c>mixed-winners</c> and <c>partial-bitexact</c> (US3.6, FR-027's <c>gate9</c> rule) conditional on gate 9's
    /// WebAssembly build-mode decision with each mode's outcome and winner; the six band rows (US3.10) the record's tied
    /// sets and winner at 100 and 110 (a tie), 100 and 110.01 (none), and 100, 109 and 115 (the first two), for costs and
    /// for Brotli bytes; <c>cheapest-diverged</c> (US3.11) the dearer Qualified candidate wins BitExact and the cheaper
    /// Diverged one is listed with its status and reason. Every record carries the report's <c>fingerprint</c> and the full
    /// <c>evidence</c> block taken from the report.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void EachFixtureReportGivesItsExpectedRecord(string name)
    {
        var reportJson = ReadFixtureText(name + ReportSuffix);
        var expectedBytes = ReadFixtureBytes(name + ExpectedSuffix);
        AssertValid(name + ReportSuffix, reportJson);
        var report = ReportView.Parse(name, reportJson);
        Assert.True(report.TieBand == 0.1m, $"{name}{ReportSuffix}'s tieBand is {report.TieBand}; US3's scenarios tie at 1.10 × L, a band of 0.1");
        var decisions = report.Modes.Select(mode => Rule(report, mode)).ToArray();

        using var work = TempDirectories.Create("decision-rule");
        var (actualBytes, stdout) = Decide(name, FixturePath(name + ReportSuffix), work.Combine(name + ".decision.json"));

        // The command's lines: one per mode, then the summary (contracts/decision-record.md, Exit codes and output).
        Assert.Equal(SummaryLines(decisions), Lines(stdout));

        // The record follows the rule on the report, and is the case's scenario.
        var record = ParseElement(actualBytes);
        AssertRecordFollowsTheRule(report, record, decisions);
        AssertCase(name, report, record, decisions);

        // The golden: the record is the committed expected record, byte for byte.
        AssertCanonicalFile(name + ExpectedSuffix, expectedBytes);
        AssertSameBytes(name, expectedBytes, actualBytes);
    }

    /// <summary>
    /// FR-026 and the US2 Independent Test's "never decided": the fixture pair and the status inputs never take part in the
    /// real decision. Given a fixture report whose <c>fixtures</c> are both Qualified in every mode, with costs and Brotli
    /// bytes below every real candidate's, and whose <c>fixtureInputs</c> entries are all Qualified in every mode, and the
    /// same report with <c>fixtureInputs</c> emptied, When <c>vehicles decide</c> runs on each, Then both give the committed
    /// expected record byte for byte, so neither member changes any outcome, winner, set or number, and no
    /// <c>candidate</c>, <c>winner</c>, <c>neededBy</c> or tied-set entry of the record names a fixture.
    /// </summary>
    [Theory]
    [MemberData(nameof(FixtureIndependenceCases))]
    public void FixtureCandidatesNeverTakePartInTheRealDecision(string name)
    {
        var reportJson = ReadFixtureText(name + ReportSuffix);
        var expectedBytes = ReadFixtureBytes(name + ExpectedSuffix);
        var modes = ReportView.Parse(name, reportJson).Modes;

        var withQualifiedFixtures = Mutate(reportJson, root =>
        {
            MakeFixturesQualifiedAndCheapest(root, modes);
            root["fixtureInputs"] = new JsonArray(
                new JsonObject { ["input"] = "build-failed", ["statuses"] = QualifiedStatuses(modes) },
                new JsonObject { ["input"] = "none", ["statuses"] = QualifiedStatuses(modes) });
        });
        var withNoInputs = Mutate(reportJson, root => root["fixtureInputs"] = new JsonArray());
        AssertValid(name + " with Qualified fixtures and inputs", withQualifiedFixtures);
        AssertValid(name + " with no fixture inputs", withNoInputs);

        // Given: the changed copy's fixtures and inputs are all Qualified, in every mode.
        using (var document = JsonDocument.Parse(withQualifiedFixtures))
        {
            var root = document.RootElement;
            foreach (var entry in root.GetProperty("fixtures").EnumerateArray().Concat(root.GetProperty("fixtureInputs").EnumerateArray()))
            {
                Assert.All(entry.GetProperty("statuses").EnumerateArray(), status => Assert.Equal(Qualified, StringOf(status, "status")));
            }
        }

        using var work = TempDirectories.Create("decision-fixtures");
        var qualifiedReport = work.Combine("qualified-fixtures" + ReportSuffix);
        var emptiedReport = work.Combine("no-fixture-inputs" + ReportSuffix);
        File.WriteAllText(qualifiedReport, withQualifiedFixtures, new UTF8Encoding(false));
        File.WriteAllText(emptiedReport, withNoInputs, new UTF8Encoding(false));
        var (qualifiedBytes, _) = Decide(name + " with Qualified fixtures and inputs", qualifiedReport, work.Combine("qualified-fixtures.decision.json"));
        var (emptiedBytes, _) = Decide(name + " with no fixture inputs", emptiedReport, work.Combine("no-fixture-inputs.decision.json"));

        AssertSameBytes(name + ": Qualified fixture inputs against emptied ones", emptiedBytes, qualifiedBytes);
        AssertSameBytes(name + " with Qualified fixtures and inputs", expectedBytes, qualifiedBytes);
        AssertSameBytes(name + " with no fixture inputs", expectedBytes, emptiedBytes);
        var named = NamedCandidates(ParseElement(qualifiedBytes)).ToArray();
        Assert.DoesNotContain(named, candidate => FixtureNames.Contains(candidate, StringComparer.Ordinal));
    }

    /// <summary>
    /// US3 scenario 7's other half, FR-028 and contracts/decision-record.md (<c>fingerprint</c>: "the report's
    /// <c>fingerprint</c>, copied member for member [...] <c>decide</c> never recomputes it or reads the repository, so the
    /// same report gives the same record"). Given a copy of the case's report outside the repository whose
    /// <c>fingerprint</c> holds values no repository has (every engine fingerprint the report gives, the vehicle rules
    /// revision, both configuration fingerprints, every stream checksum, and a stream no repository holds), with the
    /// top-level fingerprints and each candidate's identity changed to agree as validation requires, When
    /// <c>vehicles decide</c> runs on the copy, Then the record's <c>fingerprint</c> equals the copy's member for member,
    /// each member's JSON text the same.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void TheRecordsFingerprintIsTheReports(string name)
    {
        var reportJson = ReadFixtureText(name + ReportSuffix);
        var copy = Mutate(reportJson, root => GiveAFingerprintNoRepositoryHas(name, root));
        AssertValid(name + " with a fingerprint no repository has", copy);

        using var work = TempDirectories.Create("decision-fingerprint");
        var reportPath = work.Combine(name + ReportSuffix);
        File.WriteAllText(reportPath, copy, new UTF8Encoding(false));
        var (recordBytes, _) = Decide(name + " with a fingerprint no repository has", reportPath, work.Combine(name + ".decision.json"));

        var copied = ParseElement(copy).GetProperty("fingerprint");
        var original = ParseElement(reportJson).GetProperty("fingerprint");
        var recorded = Member(ParseElement(recordBytes), "fingerprint", name + "'s record");

        // Given: the copy's values are none of the committed report's, a stream no repository holds among them.
        Assert.Equal(FingerprintMembers, Names(copied));
        Assert.NotEqual(Compact(original.GetProperty("engines")), Compact(copied.GetProperty("engines")));
        Assert.NotEqual(Compact(original.GetProperty("streams")), Compact(copied.GetProperty("streams")));
        Assert.Equal(NoRepositoryRevision, copied.GetProperty("vehicleRulesRevision").GetInt32());

        // Then: the record's fingerprint is the copy's, member for member.
        Assert.Equal(Names(copied), Names(recorded));
        foreach (var member in FingerprintMembers)
        {
            Assert.Equal(Compact(copied.GetProperty(member)), Compact(recorded.GetProperty(member)));
        }

        Assert.True(JsonElement.DeepEquals(copied, recorded), $"{name}: the record's fingerprint {Compact(recorded)} is not the report's {Compact(copied)}");
        Assert.Contains(NoRepositoryStream, Texts(recorded.GetProperty("streams").EnumerateArray(), "path"));
    }

    /// <summary>
    /// Rows <c>(case, mode, change, build, the step that ends the mode)</c> for
    /// <see cref="BepuWithoutAResultOnEveryStreamAndRequiredBuildIsNone"/>: a NonExact mode's report copied with Bepu's
    /// divergence results on one required build removed, with one stream's result removed on a build, or with a build's
    /// status counting more streams compared than it has results for.
    /// </summary>
    public static TheoryData<string, string, string, string, string> MissingDivergence => new()
    {
        {
            "nonexact-bepu", "aot", BuildWithoutResults, "chromium-worker-aot",
            "bepu has no divergence result on chromium-worker-aot in aot, so its divergence is not within bounds on every required build"
        },
        {
            "nonexact-bepu", "interp-prebuilt", StreamWithoutAResult, "node-interp",
            "bepu has divergence results on node-interp in interp-prebuilt for 1 of the 2 streams compared there, so its divergence is not within bounds on every stream"
        },
        {
            "nonexact-bepu", "interp-relinked", MoreStreamsCompared, "chromium-worker-relinked",
            "bepu has divergence results on chromium-worker-relinked in interp-relinked for 2 of the 64 streams compared there, so its divergence is not within bounds on every stream"
        },
        {
            "mixed-mode", "aot", BuildWithoutResults, "node-aot",
            "bepu has no divergence result on node-aot in aot, so its divergence is not within bounds on every required build"
        },
    };

    /// <summary>
    /// Rows <c>(case, the copy's tieBand, costTied, brotliTied or null, winner, every mode's steps)</c> for
    /// <see cref="TheBandIsTheReportsTieBand"/>: a band boundary case decided with another band than the committed 0.1.
    /// </summary>
    public static TheoryData<string, string, string[], string[]?, string, string[]> OtherBands => new()
    {
        {
            "cost-100-110", "0.05", [Jolt], null, Jolt,
            ["Qualified: bepu, jolt", "lowest cost jolt 100.000 µs; ties up to 105 µs: jolt", "jolt wins"]
        },
        {
            "cost-100-110.01", "0.2", [Bepu, Jolt], [Jolt], Jolt,
            ["Qualified: bepu, jolt", "lowest cost bepu 100.000 µs; ties up to 120 µs: bepu, jolt", "fewest Brotli bytes jolt 400000; ties up to 480000: jolt", "jolt wins"]
        },
        {
            "brotli-100-110", "0.05", [Bepu, Jolt], [Bepu], Bepu,
            ["Qualified: bepu, jolt", "lowest cost jolt 80.000 µs; ties up to 84 µs: bepu, jolt", "fewest Brotli bytes bepu 500000; ties up to 525000: bepu", "bepu wins"]
        },
    };

    /// <summary>
    /// FR-026 step 2: Bepu wins NonExact only when "its divergence (FR-022) is within bounds on every stream and required
    /// build of that mode" (US3 scenario 4); otherwise the mode's outcome is None (step 3). Given a copy of the row's
    /// committed report, NonExact in the row's mode, in which Bepu is still Diverged with no qualifier and every divergence
    /// result it still has in the mode is <c>WithinBounds</c>, but the row's build has no result at all, or a result for
    /// fewer streams than it compared (one stream's result removed, or its status counting 14 named and 50 generated
    /// streams against two results), When <c>vehicles decide</c> runs on the copy, Then it exits 0, prints the reference
    /// rule's mode lines (the row's mode <c>None -</c>) and summary, the mode's outcome is None with no winner, its steps
    /// end with the row's step naming the build and then <c>no winner</c>, every other mode
    /// keeps the committed record's outcome, and the record follows this class's reference rule on the copy.
    /// </summary>
    [Theory]
    [MemberData(nameof(MissingDivergence))]
    public void BepuWithoutAResultOnEveryStreamAndRequiredBuildIsNone(string name, string mode, string change, string build, string step)
    {
        var reportJson = ReadFixtureText(name + ReportSuffix);
        var committed = ParseElement(ReadFixtureBytes(name + ExpectedSuffix));
        Assert.Equal($"{NonExact} {Bepu}", RecordOutcome(committed, mode));
        var copy = Mutate(reportJson, root => LeaveADivergenceGap(root, mode, change, build));
        AssertValid($"{name} with {change} on {build}", copy);

        // Given: Bepu Diverged with no qualifier, every remaining result within bounds; only the coverage of the row's build
        // falls short.
        var report = ReportView.Parse(name + " with a divergence gap", copy);
        AssertNoQualifier(name, report, mode);
        Assert.Equal(Diverged, report.StatusOf(Bepu, mode));
        AssertBepuWithinBounds(name, report, mode);
        var compared = Assert.Single(report.StreamsCompared(Bepu, mode), entry => entry.Build == build).Compared;
        var measured = report.MeasuredStreams(Bepu, mode, build);
        Assert.True(measured < System.Math.Max(1, compared), $"{name}: bepu still has results for {measured} of the {compared} streams {build} compared in {mode}");
        var decisions = report.Modes.Select(m => Rule(report, m)).ToArray();

        using var work = TempDirectories.Create("decision-divergence-gap");
        var reportPath = work.Combine(name + ReportSuffix);
        File.WriteAllText(reportPath, copy, new UTF8Encoding(false));
        var (bytes, stdout) = Decide($"{name} with {change} on {build}", reportPath, work.Combine(name + ".decision.json"));
        var record = ParseElement(bytes);

        Assert.Equal(SummaryLines(decisions), Lines(stdout));
        Assert.Equal($"{None} -", RecordOutcome(record, mode));
        Assert.Equal(
            [
                "no candidate is Qualified",
                "bepu is Diverged: each of its reasons is RecordDiverged or ResetDiverged, so it passed every server-side check",
                $"every divergence result of bepu in {mode} is WithinBounds",
                step,
                "no winner",
            ],
            StringArray(RecordReasoning(record, mode), "steps", $"{name}: reasoning {mode}"));
        foreach (var other in report.Modes.Where(m => m != mode))
        {
            Assert.Equal(RecordOutcome(committed, other), RecordOutcome(record, other));
        }

        Assert.Equal(None, decisions.Single(d => d.Mode == mode).Outcome);
        AssertRecordFollowsTheRule(report, record, decisions);
    }

    /// <summary>Rows <c>(case, mode)</c> for <see cref="BepuWithNoDivergenceResultInTheModeIsNone"/>: a NonExact mode of a committed report.</summary>
    public static TheoryData<string, string> NoDivergenceInTheMode => new()
    {
        { "nonexact-bepu", "aot" },
        { "nonexact-bepu", "interp-prebuilt" },
        { "mixed-mode", "aot" },
    };

    /// <summary>
    /// FR-026 step 2: Bepu wins NonExact only when "its divergence (FR-022) is within bounds on every stream and required
    /// build of that mode"; contracts/decision-record.md, rule step 2: "a build or a stream with no result measured has
    /// nothing within bounds"; plan.md's T101 bullet: "a mode with none measured [...] has nothing within bounds, so it is
    /// None". Given a copy of the row's committed report, NonExact (Bepu) in the row's mode, with every divergence result of
    /// Bepu in that mode removed, so Bepu is still Diverged there with no qualifier but the report holds no divergence result
    /// of Bepu in the mode, When <c>vehicles decide</c> runs on the copy, Then it exits 0, prints the reference rule's mode
    /// lines (the row's mode <c>None -</c>, the others as committed) and summary (for <c>nonexact-bepu</c>,
    /// <c>decision: conditional; provisional: yes</c>), the mode's outcome is None with no winner, its reasoning is the
    /// <c>none</c> branch with exactly the steps <c>no candidate is Qualified</c>, the Diverged
    /// step, <c>the report holds no divergence result of bepu in &lt;mode&gt;, so none is within bounds</c> and <c>no
    /// winner</c>, the mode's <c>decidingNumbers</c> hold no divergence of Bepu's, every other mode keeps the committed
    /// record's outcome, and the record follows this class's reference rule on the copy.
    /// </summary>
    [Theory]
    [MemberData(nameof(NoDivergenceInTheMode))]
    public void BepuWithNoDivergenceResultInTheModeIsNone(string name, string mode)
    {
        var committed = ParseElement(ReadFixtureBytes(name + ExpectedSuffix));
        Assert.Equal($"{NonExact} {Bepu}", RecordOutcome(committed, mode));
        var copy = Mutate(ReadFixtureText(name + ReportSuffix), root =>
        {
            var bepu = Assert.Single(Assert.IsType<JsonArray>(root["candidates"]).OfType<JsonObject>(), c => c["candidate"]?.GetValue<string>() == Bepu);
            var divergence = Assert.IsType<JsonArray>(bepu["divergence"]);
            var removed = divergence.OfType<JsonObject>().Where(result => result["mode"]?.GetValue<string>() == mode).ToArray();
            Assert.NotEmpty(removed);
            foreach (var result in removed)
            {
                divergence.Remove(result);
            }
        });
        AssertValid($"{name} without bepu's divergence results in {mode}", copy);

        // Given: Bepu Diverged with no qualifier in the mode, and no divergence result of Bepu there.
        var report = ReportView.Parse($"{name} without bepu's divergence results in {mode}", copy);
        AssertNoQualifier(name, report, mode);
        Assert.Equal(Diverged, report.StatusOf(Bepu, mode));
        Assert.Empty(report.Divergence(Bepu, mode));
        var decisions = report.Modes.Select(m => Rule(report, m)).ToArray();

        using var work = TempDirectories.Create("decision-no-divergence");
        var reportPath = work.Combine(name + ReportSuffix);
        File.WriteAllText(reportPath, copy, new UTF8Encoding(false));
        var (bytes, stdout) = Decide($"{name} without bepu's divergence results in {mode}", reportPath, work.Combine(name + ".decision.json"));
        var record = ParseElement(bytes);

        // The command's lines: the mode None, the others as committed, then the summary (conditional and provisional as the
        // reference rule gives them).
        Assert.Equal(SummaryLines(decisions), Lines(stdout));
        Assert.Equal($"{None} -", RecordOutcome(record, mode));
        var reasoning = RecordReasoning(record, mode);
        Assert.Equal("none", StringOf(reasoning, "branch"));
        Assert.Equal(
            [
                "no candidate is Qualified",
                "bepu is Diverged: each of its reasons is RecordDiverged or ResetDiverged, so it passed every server-side check",
                $"the report holds no divergence result of bepu in {mode}, so none is within bounds",
                "no winner",
            ],
            StringArray(reasoning, "steps", $"{name}: reasoning {mode}"));
        Assert.DoesNotContain(
            record.GetProperty("decidingNumbers").EnumerateArray(),
            entry => StringOf(entry, "mode") == mode && StringOf(entry, "candidate") == Bepu && entry.GetProperty("divergence").ValueKind != JsonValueKind.Null);
        foreach (var other in report.Modes.Where(m => m != mode))
        {
            Assert.Equal(RecordOutcome(committed, other), RecordOutcome(record, other));
        }

        Assert.Equal(None, decisions.Single(d => d.Mode == mode).Outcome);
        AssertRecordFollowsTheRule(report, record, decisions);
    }

    /// <summary>
    /// contracts/decision-record.md, Record: "<c>decidingNumbers[]</c> | per mode, every candidate that had a cost, Brotli
    /// bytes or divergence maxima, once, in the report's candidate order: <c>{mode, candidate, meanMicros, brotliBytes,
    /// divergence}</c>, the report's values, null where it has none; <c>divergence</c> is <c>{position, orientation,
    /// linearVelocity}</c>, each the largest <c>max</c> among the candidate's divergence results in the mode" (FR-027's
    /// divergence maxima). Given a copy of the committed <c>nonexact-bepu</c> report in which, in <c>interp-prebuilt</c>,
    /// Bepu's two <c>chromium-worker</c> results hold maxima no committed report holds, placed so that a quantity's largest
    /// is not simply the mode's last result and position's result is not orientation's (<c>flat-accel-30hz</c>, before
    /// <c>vseed-007</c>: position 0.015625, orientation 0.125, linear velocity 0.09375; <c>vseed-007</c>, the mode's last
    /// result: position 0.00390625, orientation 0.375, linear velocity 0.03125; every other result 0 and every verdict still
    /// <c>WithinBounds</c>), and in <c>aot</c> Bepu's browser build unmeasured (<c>produced</c> false with its reason), so
    /// Bepu has divergence results there but no cost or Brotli bytes, When <c>vehicles decide</c> runs on the copy, Then it
    /// exits 0 with the reference rule's lines (Bepu NonExact in every mode, provisional), <c>interp-prebuilt</c>'s Bepu
    /// entry's <c>divergence</c> is exactly <c>{position 0.015625, orientation 0.375, linearVelocity 0.09375}</c> (neither
    /// the last result's values nor those of position's result), <c>aot</c>'s Bepu entry is there with <c>meanMicros</c>
    /// and <c>brotliBytes</c> null and the committed record's divergence maxima, and the whole record follows the reference
    /// rule, which recomputes every entry quantity by quantity.
    /// </summary>
    [Fact]
    public void EachDivergenceMaximumIsTheLargestOfItsQuantity()
    {
        const string name = "nonexact-bepu";
        const string label = name + " with bepu's divergence maxima spread over its results and its aot browser build unmeasured";
        var committed = ParseElement(ReadFixtureBytes(name + ExpectedSuffix));
        var copy = Mutate(ReadFixtureText(name + ReportSuffix), root =>
        {
            var bepu = Assert.Single(Assert.IsType<JsonArray>(root["candidates"]).OfType<JsonObject>(), c => c["candidate"]?.GetValue<string>() == Bepu);
            var results = Assert.IsType<JsonArray>(bepu["divergence"]).OfType<JsonObject>()
                .Where(result => result["mode"]?.GetValue<string>() == "interp-prebuilt")
                .ToArray();
            JsonObject Result(string stream) => Assert.Single(
                results,
                result => result["build"]?.GetValue<string>() == ChromiumWorker && result["stream"]?.GetValue<string>() == stream);
            var earlier = Result("flat-accel-30hz");
            var last = Result("vseed-007");
            Assert.Same(last, results[^1]);
            Assert.NotSame(earlier, results[^1]);
            SetMaxima(earlier, step: 30, vehicle: 1, position: 0.015625m, orientation: 0.125m, linearVelocity: 0.09375m);
            SetMaxima(last, step: 41, vehicle: 2, position: 0.00390625m, orientation: 0.375m, linearVelocity: 0.03125m);

            var browser = Assert.IsType<JsonArray>(bepu["browser"]);
            var aot = browser.Select((entry, i) => (entry, i)).Single(pair => pair.entry?["mode"]?.GetValue<string>() == "aot").i;
            browser[aot] = new JsonObject
            {
                ["mode"] = "aot",
                ["produced"] = false,
                ["reason"] = "the browser measurement of this mode was not made for this test",
                ["download"] = null,
                ["startup"] = null,
                ["stepCost"] = null,
            };
        });
        AssertValid(label, copy);

        // Given: Bepu wins NonExact in every mode as committed; in interp-prebuilt each quantity's largest max sits where the
        // row put it, every result still within bounds; in aot Bepu has divergence results but no cost or Brotli bytes.
        var report = ReportView.Parse(label, copy);
        var decisions = report.Modes.Select(m => Rule(report, m)).ToArray();
        Assert.All(decisions, d => Assert.Equal($"{NonExact} {Bepu}", $"{d.Outcome} {d.Winner}"));
        var prebuiltResults = report.Divergence(Bepu, "interp-prebuilt");
        Assert.All(prebuiltResults, result => Assert.Equal(WithinBounds, StringOf(result, "verdict")));
        Assert.Equal([0.00390625, 0.375, 0.03125], DivergenceQuantities.Select(quantity => MaxOf(prebuiltResults[^1], quantity)).ToArray());
        Assert.Equal([0.015625, 0.375, 0.09375], DivergenceQuantities.Select(quantity => LargestMax(prebuiltResults, quantity)).ToArray());
        Assert.Null(report.Cost(Bepu, "aot"));
        Assert.Null(report.Brotli(Bepu, "aot"));
        Assert.NotEmpty(report.Divergence(Bepu, "aot"));

        using var work = TempDirectories.Create("decision-divergence-maxima");
        var reportPath = work.Combine(name + ReportSuffix);
        File.WriteAllText(reportPath, copy, new UTF8Encoding(false));
        var (bytes, stdout) = Decide(label, reportPath, work.Combine(name + ".decision.json"));
        var record = ParseElement(bytes);

        Assert.Equal(SummaryLines(decisions), Lines(stdout));
        JsonElement BepuEntry(JsonElement source, string mode) => Assert.Single(
            source.GetProperty("decidingNumbers").EnumerateArray(),
            e => StringOf(e, "mode") == mode && StringOf(e, "candidate") == Bepu);
        var prebuilt = BepuEntry(record, "interp-prebuilt").GetProperty("divergence");
        Assert.Equal(["0.015625", "0.375", "0.09375"], DivergenceQuantities.Select(quantity => prebuilt.GetProperty(quantity).GetRawText()).ToArray());
        var aotEntry = BepuEntry(record, "aot");
        Assert.Equal(JsonValueKind.Null, aotEntry.GetProperty("meanMicros").ValueKind);
        Assert.Equal(JsonValueKind.Null, aotEntry.GetProperty("brotliBytes").ValueKind);
        var committedAot = BepuEntry(committed, "aot").GetProperty("divergence");
        Assert.True(
            JsonElement.DeepEquals(committedAot, aotEntry.GetProperty("divergence")),
            $"{label}: aot's bepu divergence maxima are {Compact(aotEntry.GetProperty("divergence"))}; the committed record's, from the same results, are {Compact(committedAot)}");
        AssertRecordFollowsTheRule(report, record, decisions);
    }

    /// <summary>
    /// contracts/decision-record.md, Record: "<c>decidingNumbers[]</c> | [...] <c>divergence</c> is <c>{position,
    /// orientation, linearVelocity}</c>, each the largest <c>max</c> among the candidate's divergence results in the mode, as
    /// the report writes it; the maxima are compared as <c>double</c>" (plan.md, Decisions made during implementation, T113:
    /// validation admits any finite error at least 0). Given a copy of the committed <c>nonexact-bepu</c> report in which, in
    /// <c>interp-prebuilt</c>, Bepu's <c>chromium-worker</c> result on <c>flat-accel-30hz</c> reports a position error of
    /// <c>1e30</c> m, beyond <see cref="decimal"/>'s range, as a build that blew up would (p99 0.5 at step 30, vehicle 1,
    /// verdict <c>BeyondBounds</c>), before its <c>vseed-007</c> result's smaller 0.0125 m, When <c>vehicles decide</c> runs
    /// on the copy, which validation accepts, Then it exits 0 with the reference rule's lines (<c>interp-prebuilt</c> None,
    /// since a result is beyond bounds), and <c>interp-prebuilt</c>'s Bepu entry gives <c>divergence.position</c> as the
    /// raw text <c>1e30</c>, not the 0.0125 a rule that skipped a value <see cref="decimal"/> cannot hold would give, its
    /// orientation and linear velocity maxima unchanged; and the whole record follows the reference rule.
    /// </summary>
    [Fact]
    public void ADivergenceMaximumBeyondDecimalsRangeIsStillTheLargest()
    {
        const string name = "nonexact-bepu";
        const string label = name + " with a bepu position error of 1e30 m in interp-prebuilt";
        var copy = Mutate(ReadFixtureText(name + ReportSuffix), root =>
        {
            var bepu = Assert.Single(Assert.IsType<JsonArray>(root["candidates"]).OfType<JsonObject>(), c => c["candidate"]?.GetValue<string>() == Bepu);
            var results = Assert.IsType<JsonArray>(bepu["divergence"]).OfType<JsonObject>()
                .Where(result => result["mode"]?.GetValue<string>() == "interp-prebuilt")
                .ToArray();
            var blownUp = Assert.Single(
                results,
                result => result["build"]?.GetValue<string>() == ChromiumWorker && result["stream"]?.GetValue<string>() == "flat-accel-30hz");
            Assert.NotSame(blownUp, results[^1]);
            blownUp["position"] = new JsonObject
            {
                ["max"] = JsonNode.Parse("1e30"),
                ["p99"] = JsonValue.Create(0.5m),
                ["step"] = 30,
                ["vehicle"] = 1,
            };
            blownUp["verdict"] = "BeyondBounds";
        });
        AssertValid(label, copy);

        // Given: the 1e30 is the largest position max in interp-prebuilt, before a smaller nonzero one, and beyond decimal.
        var report = ReportView.Parse(label, copy);
        var decisions = report.Modes.Select(m => Rule(report, m)).ToArray();
        Assert.Equal(None, decisions.Single(d => d.Mode == "interp-prebuilt").Outcome);
        var prebuiltResults = report.Divergence(Bepu, "interp-prebuilt");
        Assert.Equal(1e30, LargestMax(prebuiltResults, "position"));
        Assert.Equal(0.0125, MaxOf(prebuiltResults[^1], "position"));
        Assert.False(prebuiltResults.Single(result => MaxOf(result, "position") == 1e30).GetProperty("position").GetProperty("max").TryGetDecimal(out _));

        using var work = TempDirectories.Create("decision-divergence-beyond-decimal");
        var reportPath = work.Combine(name + ReportSuffix);
        File.WriteAllText(reportPath, copy, new UTF8Encoding(false));
        var (bytes, stdout) = Decide(label, reportPath, work.Combine(name + ".decision.json"));
        var record = ParseElement(bytes);

        Assert.Equal(SummaryLines(decisions), Lines(stdout));
        var prebuilt = Assert.Single(
            record.GetProperty("decidingNumbers").EnumerateArray(),
            e => StringOf(e, "mode") == "interp-prebuilt" && StringOf(e, "candidate") == Bepu).GetProperty("divergence");
        Assert.Equal(["1e30", "0.25", "0.0625"], DivergenceQuantities.Select(quantity => prebuilt.GetProperty(quantity).GetRawText()).ToArray());
        AssertRecordFollowsTheRule(report, record, decisions);
    }

    /// <summary>
    /// FR-026 ("The factor is 1 plus the selection configuration's tie band") and contracts/decision-record.md: "band = the
    /// report's <c>tieBand</c> [...] so <c>decide</c> reads the band from the report and never from the repository". Given a
    /// copy of the row's band boundary report whose <c>tieBand</c> is the row's (0.05 or 0.2) instead of the committed 0.1
    /// and of <c>simcore/vehicles/selection.json</c>'s, When <c>vehicles decide</c> runs on the copy, Then in every mode the
    /// tied sets, the thresholds the steps state and the winner follow the copy's band: <c>cost-100-110</c> at 0.05 ties
    /// only Jolt (105 µs), <c>cost-100-110.01</c> at 0.2 ties both and the Brotli band (480000 bytes) picks Jolt, and
    /// <c>brotli-100-110</c> at 0.05 picks Bepu by Brotli bytes (525000); and the record differs from the committed one, so a
    /// <c>decide</c> that used 0.1 or read the repository's band would fail.
    /// </summary>
    [Theory]
    [MemberData(nameof(OtherBands))]
    public void TheBandIsTheReportsTieBand(string name, string band, string[] costTied, string[]? brotliTied, string winner, string[] steps)
    {
        var value = decimal.Parse(band, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        var copy = Mutate(ReadFixtureText(name + ReportSuffix), root => root["tieBand"] = JsonValue.Create(value));
        AssertValid($"{name} with tieBand {band}", copy);
        var report = ReportView.Parse($"{name} with tieBand {band}", copy);
        Assert.Equal(value, report.TieBand);
        var committed = ParseElement(ReadFixtureBytes(name + ExpectedSuffix));
        var decisions = report.Modes.Select(mode => Rule(report, mode)).ToArray();

        using var work = TempDirectories.Create("decision-band");
        var reportPath = work.Combine(name + ReportSuffix);
        File.WriteAllText(reportPath, copy, new UTF8Encoding(false));
        var (bytes, _) = Decide($"{name} with tieBand {band}", reportPath, work.Combine(name + ".decision.json"));
        var record = ParseElement(bytes);

        foreach (var mode in report.Modes)
        {
            Assert.Equal($"{BitExact} {winner}", RecordOutcome(record, mode));
            Assert.Equal(Sorted(costTied), RecordSet(record, mode, "costTied"));
            var reasoning = RecordReasoning(record, mode);
            if (brotliTied is null)
            {
                Assert.Equal(JsonValueKind.Null, reasoning.GetProperty("brotliTied").ValueKind);
            }
            else
            {
                Assert.Equal(Sorted(brotliTied), RecordSet(record, mode, "brotliTied"));
            }

            Assert.Equal(steps, StringArray(reasoning, "steps", $"{name}: reasoning {mode}"));
            Assert.NotEqual(
                StringArray(RecordReasoning(committed, mode), "steps", $"{name}: committed reasoning {mode}"),
                StringArray(reasoning, "steps", $"{name}: reasoning {mode}"));
        }

        AssertRecordFollowsTheRule(report, record, decisions);
    }

    /// <summary>
    /// Rows <c>(case, the candidates changed, the modes changed, the change, the problems in order)</c> for
    /// <see cref="AReportTheRuleCannotDecideGivesItsProblemsAndNoRecord"/>: a Qualified candidate without c (its mode
    /// unmeasured, or its step costs without the Chromium Worker one at 1 vehicle), every candidate without c in one mode,
    /// and a cost-tied candidate without d in one mode and in every mode.
    /// </summary>
    public static TheoryData<string, string[], string[], string, string[]> Undecidable => new()
    {
        {
            "cheapest-wins", [Jolt], ["interp-prebuilt"], Unmeasured,
            ["candidates[1].browser: has no interp-prebuilt stepCost meanMicros for chromium-worker at 1 vehicle, which the decision rule compares between Qualified candidates"]
        },
        {
            "cheapest-wins", [Jolt], ["interp-relinked"], NoDecidingCost,
            ["candidates[1].browser: has no interp-relinked stepCost meanMicros for chromium-worker at 1 vehicle, which the decision rule compares between Qualified candidates"]
        },
        {
            "cheapest-wins", [Bepu, Jolt, Rapier], ["aot"], Unmeasured,
            [
                "candidates[0].browser: has no aot stepCost meanMicros for chromium-worker at 1 vehicle, which the decision rule compares between Qualified candidates",
                "candidates[1].browser: has no aot stepCost meanMicros for chromium-worker at 1 vehicle, which the decision rule compares between Qualified candidates",
                "candidates[2].browser: has no aot stepCost meanMicros for chromium-worker at 1 vehicle, which the decision rule compares between Qualified candidates",
            ]
        },
        {
            "cost-tie-brotli-decides", [Bepu], ["interp-prebuilt"], NoBrotliBytes,
            ["candidates[0].browser: has no interp-prebuilt download.brotliBytes, which the decision rule compares between cost-tied candidates"]
        },
        {
            "cost-tie-brotli-decides", [Bepu], ["interp-prebuilt", "interp-relinked", "aot"], NoBrotliBytes,
            [
                "candidates[0].browser: has no interp-prebuilt download.brotliBytes, which the decision rule compares between cost-tied candidates",
                "candidates[0].browser: has no interp-relinked download.brotliBytes, which the decision rule compares between cost-tied candidates",
                "candidates[0].browser: has no aot download.brotliBytes, which the decision rule compares between cost-tied candidates",
            ]
        },
    };

    /// <summary>
    /// contracts/decision-record.md: "A report the rule cannot decide [...]: two or more Qualified candidates in a mode where
    /// one has no c [...], or a cost-tied set of two or more where one has no d [...]. The rule never guesses a value a
    /// measurement did not give". Given a copy of the row's committed fixture report in which, in each of the row's modes,
    /// the row's candidates are among two or more Qualified candidates (for a c row) or among a cost-tied set of two or
    /// more (for a d row) in the committed record, and have lost the value the rule compares there (the mode's browser
    /// build unmeasured, its Chromium Worker step cost at 1 vehicle removed, or its Brotli bytes removed), When
    /// <c>DecisionRule.Decide</c> is applied to the copy, Then it gives no record and exactly the row's problem lines, one
    /// per candidate and mode in mode order and then candidate order. The rule is given the copy directly, so the rows stay
    /// whatever the selection report's validation later refuses first (tasks.md T106); the command's exit 1 and its empty
    /// <c>--out</c> are <c>VehiclesDecideCommandTests.AReportTheRuleCannotDecideExitsOneAndWritesNothing</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(Undecidable))]
    public void AReportTheRuleCannotDecideGivesItsProblemsAndNoRecord(string name, string[] candidates, string[] modes, string change, string[] problems)
    {
        var committed = ParseElement(ReadFixtureBytes(name + ExpectedSuffix));
        var set = change == NoBrotliBytes ? "costTied" : "qualified";
        foreach (var mode in modes)
        {
            var members = RecordSet(committed, mode, set);
            Assert.True(
                members.Length >= 2 && candidates.All(candidate => members.Contains(candidate, StringComparer.Ordinal)),
                $"{name}: {string.Join(", ", candidates)} should be among two or more {set} candidates in {mode}; the committed record's {set} is {string.Join(", ", members)}");
        }

        var copy = Mutate(ReadFixtureText(name + ReportSuffix), root =>
        {
            var entries = Assert.IsType<JsonArray>(root["candidates"]);
            foreach (var candidate in candidates)
            {
                var entry = Assert.Single(entries.OfType<JsonObject>(), c => c["candidate"]?.GetValue<string>() == candidate);
                var browser = Assert.IsType<JsonArray>(entry["browser"]);
                foreach (var mode in modes)
                {
                    var index = browser.Select((b, i) => (b, i)).Single(pair => pair.b?["mode"]?.GetValue<string>() == mode).i;
                    var build = Assert.IsType<JsonObject>(browser[index]);
                    switch (change)
                    {
                        case Unmeasured:
                            browser[index] = new JsonObject
                            {
                                ["mode"] = mode,
                                ["produced"] = false,
                                ["reason"] = "the browser build of this mode was not produced for this test",
                                ["download"] = null,
                                ["startup"] = null,
                                ["stepCost"] = null,
                            };
                            break;

                        case NoDecidingCost:
                            {
                                var costs = Assert.IsType<JsonArray>(build["stepCost"]);
                                var deciding = Assert.Single(costs.OfType<JsonObject>(), c => c["runtime"]?.GetValue<string>() == "chromium-worker" && c["vehicles"]?.GetValue<int>() == 1);
                                Assert.True(costs.Remove(deciding));
                                break;
                            }

                        case NoBrotliBytes:
                            Assert.True(Assert.IsType<JsonObject>(build["download"]).Remove("brotliBytes"), $"{name}: {candidate}'s {mode} download should hold brotliBytes");
                            break;

                        default:
                            throw new ArgumentOutOfRangeException(nameof(change), change, "Unknown change.");
                    }
                }
            }
        });

        var result = DecisionRule.Decide(ParseElement(copy));

        Assert.True(result.Record is null, $"{name} with {change} for {string.Join(", ", candidates)} in {string.Join(", ", modes)} gave a record; the rule cannot decide it");
        Assert.Equal(problems, result.Problems.ToArray());
    }

    /// <summary>
    /// Rows <c>(case, the candidates changed, the mode, the member, its new value as the report writes it, the problems in
    /// order)</c> for <see cref="AValueTheRuleCannotCompareGivesItsProblemsAndNoRecord"/>: a Qualified candidate's c below
    /// 0 or outside <see cref="decimal"/>'s range, two qualifiers at a lowest c whose threshold (1 + band) × c is outside
    /// that range, a cost-tied candidate's d below 0, two cost-tied candidates at such a lowest d, and a lone qualifier's c
    /// below 0 or with such a threshold.
    /// </summary>
    public static TheoryData<string, string[], string, string, string, string[]> Uncomparable => new()
    {
        {
            "cost-100-110", [Jolt], "interp-prebuilt", MeanMicros, "-100.000",
            ["candidates[1].browser: has interp-prebuilt stepCost meanMicros for chromium-worker at 1 vehicle -100.000, which the decision rule cannot compare: it is below 0"]
        },
        {
            "cost-100-110", [Bepu], "interp-relinked", MeanMicros, "1e30",
            ["candidates[0].browser: has interp-relinked stepCost meanMicros for chromium-worker at 1 vehicle 1e30, which the decision rule cannot compare: it is outside System.Decimal's range"]
        },
        {
            "cost-100-110", [Bepu, Jolt], "aot", MeanMicros, "7.9e28",
            ["candidates[0].browser: has aot stepCost meanMicros for chromium-worker at 1 vehicle 7.9e28, which the decision rule cannot compare: (1 + tieBand) × it is outside System.Decimal's range"]
        },
        {
            "brotli-100-110", [Jolt], "interp-prebuilt", BrotliBytes, "-1",
            ["candidates[1].browser: has interp-prebuilt download.brotliBytes -1, which the decision rule cannot compare: it is below 0"]
        },
        {
            "brotli-100-110", [Bepu, Jolt], "aot", BrotliBytes, "7.9e28",
            ["candidates[0].browser: has aot download.brotliBytes 7.9e28, which the decision rule cannot compare: (1 + tieBand) × it is outside System.Decimal's range"]
        },
        {
            "one-qualified", [Jolt], "interp-relinked", MeanMicros, "-41.250",
            ["candidates[1].browser: has interp-relinked stepCost meanMicros for chromium-worker at 1 vehicle -41.250, which the decision rule cannot compare: it is below 0"]
        },
        {
            "one-qualified", [Jolt], "aot", MeanMicros, "7.9e28",
            ["candidates[1].browser: has aot stepCost meanMicros for chromium-worker at 1 vehicle 7.9e28, which the decision rule cannot compare: (1 + tieBand) × it is outside System.Decimal's range"]
        },
    };

    /// <summary>
    /// contracts/decision-record.md: "A report the rule cannot decide fails as a report that fails validation does [...]: a
    /// c or d the rule reads that it cannot compare, one below 0 or outside <c>System.Decimal</c>'s range [...], or a lowest
    /// value L whose threshold (1 + band) × L is outside that range [...]. The rule never guesses a value a measurement did
    /// not give, and never throws." Given a copy of the row's committed fixture report in which, in the row's mode, the row's
    /// candidates are Qualified (for a <c>meanMicros</c> row, alone or among others) or among a cost-tied set of two or more
    /// (for a <c>brotliBytes</c> row) in the committed record, and their 1-vehicle Chromium Worker <c>meanMicros</c> or
    /// their <c>download.brotliBytes</c> there is the row's value (negative, beyond <c>System.Decimal</c>, or 7.9e28 for each
    /// of the candidates holding the lowest value, so that 1.1 × it is beyond <c>System.Decimal</c>), When
    /// <c>DecisionRule.Decide</c> is applied to the copy, Then it returns, without throwing, no record and exactly the row's
    /// problem line, naming the candidate whose value it cannot compare (for a threshold, the first holding the lowest
    /// value). The rule is given the copy directly, so the rows stay whatever T106's <c>browser[]</c> rules later refuse
    /// first (a value below 0 among them); the command's exit 1 with no stack trace on an overflowing threshold is
    /// <c>VehiclesDecideCommandTests.AValueTheRuleCannotCompareExitsOneAndWritesNothing</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(Uncomparable))]
    public void AValueTheRuleCannotCompareGivesItsProblemsAndNoRecord(string name, string[] candidates, string mode, string member, string value, string[] problems)
    {
        var committed = ParseElement(ReadFixtureBytes(name + ExpectedSuffix));
        var set = member == BrotliBytes ? "costTied" : "qualified";
        var members = RecordSet(committed, mode, set);
        Assert.True(
            members.Length >= (member == BrotliBytes ? 2 : 1) && candidates.All(candidate => members.Contains(candidate, StringComparer.Ordinal)),
            $"{name}: {string.Join(", ", candidates)} should be {(member == BrotliBytes ? "among two or more" : "among the")} {set} candidates in {mode}; the committed record's {set} is {string.Join(", ", members)}");

        var copy = Mutate(ReadFixtureText(name + ReportSuffix), root =>
        {
            var entries = Assert.IsType<JsonArray>(root["candidates"]);
            foreach (var candidate in candidates)
            {
                var entry = Assert.Single(entries.OfType<JsonObject>(), c => c["candidate"]?.GetValue<string>() == candidate);
                var build = Assert.Single(Assert.IsType<JsonArray>(entry["browser"]).OfType<JsonObject>(), b => b["mode"]?.GetValue<string>() == mode);
                var holder = member == BrotliBytes
                    ? Assert.IsType<JsonObject>(build["download"])
                    : Assert.Single(Assert.IsType<JsonArray>(build["stepCost"]).OfType<JsonObject>(), c => c["runtime"]?.GetValue<string>() == ChromiumWorker && c["vehicles"]?.GetValue<int>() == 1);
                Assert.True(holder.ContainsKey(member), $"{name}: {candidate}'s {mode} browser entry should hold {member}");
                holder[member] = JsonNode.Parse(value);
            }
        });
        Assert.Contains(value, copy, StringComparison.Ordinal);

        var result = DecisionRule.Decide(ParseElement(copy));

        Assert.True(result.Record is null, $"{name} with {member} {value} for {string.Join(", ", candidates)} in {mode} gave a record; the rule cannot compare that value");
        Assert.Equal(problems, result.Problems.ToArray());
    }

    /// <summary>
    /// contracts/decision-record.md#fixture-reports: "The folder holds exactly the 24 cases below and no other
    /// <c>&lt;case&gt;.report.json</c>". Given <c>simcore/vehicles/fixtures/decision/</c>, When its files outside
    /// <c>evidence/</c> are listed, Then the cases of its <c>&lt;case&gt;.report.json</c> files and of its
    /// <c>&lt;case&gt;.expected.json</c> files are each exactly the contract's 24, and it holds no other JSON file.
    /// </summary>
    [Fact]
    public void TheFixtureFolderHoldsExactlyTheNamedCases()
    {
        Assert.True(CaseNames.Length == 24, $"the class names {CaseNames.Length} cases; contracts/decision-record.md names 24");
        Assert.Equal(CaseNames.Length, CaseNames.Distinct(StringComparer.Ordinal).Count());

        var folder = RepoPaths.Combine("simcore", "vehicles", "fixtures", "decision");
        Assert.True(Directory.Exists(folder), $"{folder} does not exist");
        var files = Directory.GetFiles(folder).Select(file => Path.GetFileName(file) ?? string.Empty).Order(StringComparer.Ordinal).ToArray();
        var reports = files.Where(file => file.EndsWith(ReportSuffix, StringComparison.Ordinal)).Select(file => file[..^ReportSuffix.Length]).Order(StringComparer.Ordinal).ToArray();
        var expected = files.Where(file => file.EndsWith(ExpectedSuffix, StringComparison.Ordinal)).Select(file => file[..^ExpectedSuffix.Length]).Order(StringComparer.Ordinal).ToArray();
        var named = CaseNames.Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(named, reports);
        Assert.Equal(named, expected);
        Assert.All(
            files.Where(file => file.EndsWith(".json", StringComparison.Ordinal)),
            file => Assert.True(
                file.EndsWith(ReportSuffix, StringComparison.Ordinal) || file.EndsWith(ExpectedSuffix, StringComparison.Ordinal),
                $"simcore/vehicles/fixtures/decision/{file} is neither a <case>.report.json nor a <case>.expected.json"));
    }

    /// <summary>
    /// US3 scenario 7: "Given the same report, When the decision runs twice, Then both records are identical byte for
    /// byte" (contracts/decision-record.md, Record: "UTF-8, LF, two-space indentation, a final newline, no clock time").
    /// Given <c>mixed-mode.report.json</c>, When <c>vehicles decide</c> runs on it twice, in two processes, into two
    /// temporary files, Then the two files hold the same bytes and print the same lines; the record is UTF-8 with no byte
    /// order mark, LF line ends only, one final line feed, indented two spaces a level (<c>  "formatVersion": 1,</c> on its
    /// second line) and holds no clock time or calendar date; and it is the committed <c>mixed-mode.expected.json</c>.
    /// </summary>
    [Fact]
    public void TheSameReportGivesIdenticalBytesTwice()
    {
        const string name = "mixed-mode";
        var reportPath = FixturePath(name + ReportSuffix);
        using var first = TempDirectories.Create("decision-twice");
        using var second = TempDirectories.Create("decision-twice");
        var (firstBytes, firstStdout) = Decide(name + ", first run", reportPath, first.Combine("decision.json"));
        var (secondBytes, secondStdout) = Decide(name + ", second run", reportPath, second.Combine("decision.json"));

        AssertSameBytes(name + ": the second run against the first", firstBytes, secondBytes);
        Assert.Equal(firstStdout, secondStdout);

        AssertCanonicalFile(name + " record", firstBytes);
        var text = new UTF8Encoding(false, true).GetString(firstBytes);
        Assert.False(text is [.., '\n', '\n'], $"{name}: the record ends with more than one line feed");
        var lines = text[..^1].Split('\n');
        Assert.True(lines.Length > 2, $"{name}: the record is not indented over lines:\n{text}");
        Assert.Equal("{", lines[0]);
        Assert.Equal("}", lines[^1]);
        Assert.StartsWith("  \"formatVersion\": 1,", lines[1], StringComparison.Ordinal);
        var previous = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var indent = line.Length - line.TrimStart(' ').Length;
            Assert.False(line.TrimStart(' ') is ['\t', ..], $"{name}: line {i + 1} is indented with a tab: {line}");
            Assert.True(indent % 2 == 0, $"{name}: line {i + 1} is indented {indent} spaces, not a multiple of two: {line}");
            Assert.True(indent <= previous + 2, $"{name}: line {i + 1} is indented {indent} spaces after a line of {previous}: {line}");
            previous = indent;
        }

        Assert.DoesNotMatch(ReportText.ClockTime(), text);
        Assert.DoesNotMatch(CalendarDate(), text);
        AssertSameBytes(name + ExpectedSuffix, ReadFixtureBytes(name + ExpectedSuffix), firstBytes);
    }

    // ---------------------------------------------------------------- the rule, as contracts/decision-record.md states it

    /// <summary>
    /// The decision rule in <paramref name="mode"/> (contracts/decision-record.md, "The rule, per mode"), applied to the
    /// report read as plain JSON with the report's own band, its <c>tieBand</c>: Q the real candidates Qualified in the
    /// mode; L_c the lowest cost among Q and T_c those whose cost x ≤ (1 + band) × L_c; one member wins; else L_d the fewest
    /// Brotli bytes among T_c and T_d those whose bytes x ≤ (1 + band) × L_d; one member wins; else the lowest cost, then
    /// the fewest bytes, then the order Bepu, Jolt, Rapier; BitExact. Otherwise Bepu NonExact when it is Diverged in the
    /// mode, every one of its divergence results in the mode is <c>WithinBounds</c>, and each build of its status in the mode
    /// has a result for at least one stream and for as many streams as that build compared (<c>streams.named</c> plus
    /// <c>streams.generated</c>): FR-026's "within bounds on every stream and required build of that mode"; a mode with no
    /// divergence result of Bepu has nothing within bounds. Otherwise None.
    /// </summary>
    private static ModeDecision Rule(ReportView report, string mode)
    {
        var qualified = report.QualifiedIn(mode);
        if (qualified.Length > 0)
        {
            var cost = new Dictionary<string, decimal>(StringComparer.Ordinal);
            var brotli = new Dictionary<string, decimal>(StringComparer.Ordinal);
            foreach (var candidate in qualified)
            {
                var c = report.Cost(candidate, mode);
                var d = report.Brotli(candidate, mode);
                Assert.True(c.HasValue, $"{report.Name}: {candidate} is Qualified in {mode}, but the report gives no browser[{mode}].stepCost[chromium-worker, vehicles 1].meanMicros for it");
                Assert.True(d.HasValue, $"{report.Name}: {candidate} is Qualified in {mode}, but the report gives no browser[{mode}].download.brotliBytes for it");
                cost[candidate] = c.Value;
                brotli[candidate] = d.Value;
            }

            var factor = 1m + report.TieBand;
            var lowestCost = qualified.Min(candidate => cost[candidate]);
            var costTied = qualified.Where(candidate => cost[candidate] <= factor * lowestCost).ToArray();
            if (costTied.Length == 1)
            {
                return new ModeDecision(mode, "qualified", BitExact, costTied[0], qualified, lowestCost, costTied, null, null, null, cost, brotli);
            }

            var lowestBrotli = costTied.Min(candidate => brotli[candidate]);
            var brotliTied = costTied.Where(candidate => brotli[candidate] <= factor * lowestBrotli).ToArray();
            if (brotliTied.Length == 1)
            {
                return new ModeDecision(mode, "qualified", BitExact, brotliTied[0], qualified, lowestCost, costTied, lowestBrotli, brotliTied, null, cost, brotli);
            }

            // Rule step 1.4: the lowest cost, then the fewest Brotli bytes, then the order Bepu, Jolt, Rapier; tieBreak names
            // the first of the three comparisons that leaves one candidate.
            var minCost = brotliTied.Min(candidate => cost[candidate]);
            var atMinCost = brotliTied.Where(candidate => cost[candidate] == minCost).ToArray();
            var minBrotli = atMinCost.Min(candidate => brotli[candidate]);
            var atMinBrotli = atMinCost.Where(candidate => brotli[candidate] == minBrotli).ToArray();
            var (winner, tieBreak) = atMinCost.Length == 1
                ? (atMinCost[0], LowestCostTieBreak)
                : atMinBrotli.Length == 1
                    ? (atMinBrotli[0], FewestBrotliTieBreak)
                    : (atMinBrotli.OrderBy(candidate => Array.IndexOf(FixedOrder, candidate)).First(), FixedOrderTieBreak);
            return new ModeDecision(mode, "qualified", BitExact, winner, qualified, lowestCost, costTied, lowestBrotli, brotliTied, tieBreak, cost, brotli);
        }

        var none = new Dictionary<string, decimal>(StringComparer.Ordinal);
        if (report.StatusOf(Bepu, mode) == Diverged)
        {
            // A mode with no divergence result of Bepu has nothing within bounds (contracts/decision-record.md, rule step 2).
            var divergence = report.Divergence(Bepu, mode);
            if (divergence.Length > 0 && divergence.All(result => StringOf(result, "verdict") == WithinBounds) && BepuCoversEveryStream(report, mode))
            {
                return new ModeDecision(mode, "nonExactBepu", NonExact, Bepu, qualified, null, null, null, null, null, none, none);
            }
        }

        return new ModeDecision(mode, "none", None, null, qualified, null, null, null, null, null, none, none);
    }

    // ---------------------------------------------------------------- the record against the rule and the report

    /// <summary>The record's members and values that every case shares (contracts/decision-record.md, Record and its rules table).</summary>
    private static void AssertRecordFollowsTheRule(ReportView report, JsonElement record, ModeDecision[] decisions)
    {
        var name = report.Name;
        Assert.Equal(RecordMembers, Names(record));
        Assert.Equal(1, record.GetProperty("formatVersion").GetInt32());
        Assert.Equal("Vehicle physics engine", StringOf(record, "decision"));
        Assert.Equal(9, record.GetProperty("gate").GetInt32());
        Assert.Equal("specs/016-vehicle-physics-selection/spec.md#FR-026", StringOf(record, "rule"));

        // outcomes[]: one per mode, in the report's mode order, each the rule's.
        var outcomes = record.GetProperty("outcomes").EnumerateArray().ToArray();
        Assert.Equal(report.Modes, Texts(outcomes, "mode"));
        Assert.Equal(decisions.Select(d => d.Outcome).ToArray(), Texts(outcomes, "outcome"));
        Assert.Equal(decisions.Select(d => d.Winner ?? "null").ToArray(), outcomes.Select(WinnerText).ToArray());

        // conditional: the outcome or the winner differs between two modes.
        var conditional = IsConditional(decisions);
        Assert.Equal(conditional, record.GetProperty("conditional").GetBoolean());
        if (conditional)
        {
            Assert.Equal(ConditionalOnText, StringOf(record, "conditionalOn"));
            Assert.Equal(ConditionalOnText, DecisionRecord.ConditionalOn);
        }
        else
        {
            Assert.Equal(JsonValueKind.Null, record.GetProperty("conditionalOn").ValueKind);
        }

        AssertReasoning(name, record, decisions);
        AssertCandidates(report, record);
        AssertDecidingNumbers(report, record);
        AssertProvenance(report, record);

        // fingerprint: the report's, member for member.
        var fingerprint = record.GetProperty("fingerprint");
        Assert.Equal(Names(report.Root.GetProperty("fingerprint")), Names(fingerprint));
        Assert.True(
            JsonElement.DeepEquals(report.Root.GetProperty("fingerprint"), fingerprint),
            $"{name}: the record's fingerprint {Compact(fingerprint)} is not the report's {Compact(report.Root.GetProperty("fingerprint"))}");

        AssertEvidence(report, record, decisions);
        AssertProvisional(record, decisions);
        AssertGate9(name, record, decisions);
        AssertAmendmentCandidates(report, record);
    }

    /// <summary><c>reasoning[]</c>: one per mode, its branch, every set the rule formed, the tie-break when step 1.4 decided, and its steps.</summary>
    private static void AssertReasoning(string name, JsonElement record, ModeDecision[] decisions)
    {
        var reasoning = record.GetProperty("reasoning").EnumerateArray().ToArray();
        Assert.Equal(decisions.Select(d => d.Mode).ToArray(), Texts(reasoning, "mode"));
        for (var i = 0; i < decisions.Length; i++)
        {
            var decision = decisions[i];
            var entry = reasoning[i];
            var at = $"{name}: reasoning[{i}] ({decision.Mode})";
            Assert.Equal(decision.Branch, StringOf(entry, "branch"));
            var steps = StringArray(entry, "steps", at);
            Assert.True(steps.Length > 0, $"{at} has no steps");
            Assert.All(steps, step => Assert.False(string.IsNullOrWhiteSpace(step), $"{at} has an empty step"));

            // The last step names the winner or says there is none (contracts/decision-record.md, Record).
            var lastStep = decision.Branch switch
            {
                "qualified" => $"{decision.Winner} wins",
                "nonExactBepu" => NonExactLastStep,
                _ => NoWinnerLastStep,
            };
            Assert.True(lastStep == steps[^1], $"{at}: the last step is \"{steps[^1]}\"; the {decision.Branch} branch ends with \"{lastStep}\"");

            if (decision.Branch != "qualified")
            {
                foreach (var member in QualifiedBranchMembers)
                {
                    Assert.True(Member(entry, member, at).ValueKind == JsonValueKind.Null, $"{at}: {member} is {Compact(entry.GetProperty(member))}; the {decision.Branch} branch forms no such set");
                }

                // "The nonExactBepu and none branches form no set: qualified is []".
                var qualifiedMember = Member(entry, "qualified", at);
                Assert.True(
                    qualifiedMember.ValueKind == JsonValueKind.Array && qualifiedMember.GetArrayLength() == 0,
                    $"{at}: qualified is {Compact(qualifiedMember)} in the {decision.Branch} branch; it must be []");
                continue;
            }

            Assert.Equal(Sorted(decision.Qualified), Sorted(StringArray(entry, "qualified", at)));
            var lowestCost = Member(entry, "lowestCost", at);
            Assert.Equal(decision.LowestCost, DecimalOf(lowestCost, "meanMicros"));
            Assert.Contains(StringOf(lowestCost, "candidate"), decision.Qualified.Where(q => decision.Cost[q] == decision.LowestCost));
            Assert.Equal(Sorted(decision.CostTied!), Sorted(StringArray(entry, "costTied", at)));
            if (decision.BrotliTied is null)
            {
                Assert.True(Member(entry, "lowestBrotli", at).ValueKind == JsonValueKind.Null, $"{at}: lowestBrotli is not null, but one candidate's cost is in the band");
                Assert.True(Member(entry, "brotliTied", at).ValueKind == JsonValueKind.Null, $"{at}: brotliTied is not null, but one candidate's cost is in the band");
            }
            else
            {
                var lowestBrotli = Member(entry, "lowestBrotli", at);
                Assert.Equal(decision.LowestBrotli, DecimalOf(lowestBrotli, "brotliBytes"));
                Assert.Contains(StringOf(lowestBrotli, "candidate"), decision.CostTied!.Where(q => decision.Brotli[q] == decision.LowestBrotli));
                Assert.Equal(Sorted(decision.BrotliTied), Sorted(StringArray(entry, "brotliTied", at)));
            }

            // tieBreak: null unless rule step 1.4 decided, then the comparison that decided.
            var tieBreak = Member(entry, "tieBreak", at);
            Assert.True(
                tieBreak.ValueKind is JsonValueKind.Null or JsonValueKind.String,
                $"{at}: tieBreak is {Compact(tieBreak)}, neither a string nor null");
            Assert.True(
                decision.TieBreak == (tieBreak.ValueKind == JsonValueKind.Null ? null : tieBreak.GetString()),
                $"{at}: tieBreak is {Compact(tieBreak)}; rule step 1.4 {(decision.TieBreak is null ? "did not decide the mode, so it is null" : $"was decided by \"{decision.TieBreak}\"")}");
        }
    }

    /// <summary><c>candidates[]</c>: every real candidate, in the report's order, every mode, its status and every reason as the report gives them.</summary>
    private static void AssertCandidates(ReportView report, JsonElement record)
    {
        var listed = record.GetProperty("candidates").EnumerateArray().ToArray();
        Assert.Equal(report.CandidateNames, Texts(listed, "candidate"));
        foreach (var entry in listed)
        {
            var candidate = StringOf(entry, "candidate")!;
            var statuses = entry.GetProperty("statuses").EnumerateArray().ToArray();
            Assert.Equal(report.Modes, Texts(statuses, "mode"));
            foreach (var status in statuses)
            {
                var mode = StringOf(status, "mode")!;
                Assert.Equal(report.StatusOf(candidate, mode), StringOf(status, "status"));
                var reasons = Member(status, "reasons", $"{report.Name}: candidates {candidate} {mode}");
                var reported = report.Status(candidate, mode).GetProperty("reasons");
                Assert.True(
                    JsonElement.DeepEquals(reported, reasons),
                    $"{report.Name}: the record gives {candidate}'s reasons in {mode} as {Compact(reasons)}; the report gives {Compact(reported)}");
            }
        }
    }

    /// <summary>
    /// <c>decidingNumbers[]</c> (contracts/decision-record.md, Record: "per mode, every candidate that had a cost, Brotli bytes
    /// or divergence maxima, once, in the report's candidate order [...] <c>divergence</c> is <c>{position, orientation,
    /// linearVelocity}</c>, each the largest <c>max</c> among the candidate's divergence results in the mode, as the report
    /// writes it"): exactly one entry per mode and candidate with a cost, Brotli bytes or a divergence result in the mode, in
    /// mode order and then the report's candidate order, and no other entry; each with the report's c and d (null where it
    /// has none) and <c>divergence</c> null when the candidate has no divergence result in the mode, else exactly those three
    /// members, each the largest of that quantity's <c>max</c> over all of the candidate's results in the mode, computed here
    /// quantity by quantity (null where no result gives a number), written as a result that holds it writes it.
    /// </summary>
    private static void AssertDecidingNumbers(ReportView report, JsonElement record)
    {
        var numbers = record.GetProperty("decidingNumbers").EnumerateArray().ToArray();
        var expected = new List<string>();
        foreach (var mode in report.Modes)
        {
            foreach (var candidate in report.CandidateNames)
            {
                var cost = report.Cost(candidate, mode);
                var brotli = report.Brotli(candidate, mode);
                var results = report.Divergence(candidate, mode);
                if (cost is null && brotli is null && results.Length == 0)
                {
                    continue;
                }

                expected.Add($"{mode} {candidate}");
                var context = $"{report.Name}: decidingNumbers {mode} {candidate}";
                var entry = Assert.Single(numbers, e => StringOf(e, "mode") == mode && StringOf(e, "candidate") == candidate);
                Assert.Equal(cost, DecimalOf(entry, "meanMicros"));
                Assert.Equal(brotli, DecimalOf(entry, "brotliBytes"));
                var divergence = Member(entry, "divergence", context);
                if (results.Length == 0)
                {
                    Assert.True(divergence.ValueKind == JsonValueKind.Null, $"{context}: divergence is {Compact(divergence)}; the report holds no divergence result of {candidate} in {mode}, so it must be null");
                    continue;
                }

                Assert.True(divergence.ValueKind == JsonValueKind.Object, $"{context}: divergence is {Compact(divergence)}; {candidate} has {results.Length} divergence results in {mode}");
                Assert.Equal(DivergenceQuantities, Names(divergence));
                foreach (var quantity in DivergenceQuantities)
                {
                    var largest = LargestMax(results, quantity);
                    var written = Member(divergence, quantity, context);
                    Assert.True(
                        largest == DoubleOf(divergence, quantity) && (largest is not null || written.ValueKind == JsonValueKind.Null),
                        $"{context}: divergence.{quantity} is {Compact(written)}; the largest {quantity}.max among its {results.Length} results in the mode is {largest?.ToString(CultureInfo.InvariantCulture) ?? "none"}");
                    if (largest is not null)
                    {
                        Assert.Contains(written.GetRawText(), results.Where(result => MaxOf(result, quantity) == largest).Select(result => result.GetProperty(quantity).GetProperty("max").GetRawText()));
                    }
                }
            }
        }

        Assert.Equal(expected, numbers.Select(e => $"{StringOf(e, "mode")} {StringOf(e, "candidate")}").ToArray());
    }

    /// <summary>
    /// A divergence result's <c>&lt;quantity&gt;.max</c> as a <see cref="double"/>, the type the measurement wrote it in and
    /// the rule compares it in (validation admits any finite error at least 0, beyond <see cref="decimal"/>'s range too), or
    /// null where it gives no number.
    /// </summary>
    private static double? MaxOf(JsonElement result, string quantity) =>
        result.TryGetProperty(quantity, out var value) ? DoubleOf(value, "max") : null;

    /// <summary>The largest <c>&lt;quantity&gt;.max</c> among <paramref name="results"/>, compared as <see cref="double"/>, or null where none gives a number.</summary>
    private static double? LargestMax(JsonElement[] results, string quantity) => results.Select(result => MaxOf(result, quantity)).Max();

    /// <summary><c>provenance</c>: the report's runner class, commit and CI run, and each candidate's identity.</summary>
    private static void AssertProvenance(ReportView report, JsonElement record)
    {
        var provenance = record.GetProperty("provenance");
        Assert.Equal(StringOf(report.Root, "runnerClass"), StringOf(provenance, "runnerClass"));
        Assert.Equal(StringOf(report.Root, "commit"), StringOf(provenance, "commit"));
        Assert.Equal(StringOf(report.Root, "ciRun"), StringOf(provenance, "ciRun"));
        var engines = provenance.GetProperty("engines").EnumerateArray().ToArray();
        Assert.Equal(report.CandidateNames.Length, engines.Length);
        for (var i = 0; i < engines.Length; i++)
        {
            var identity = report.Candidate(report.CandidateNames[i]).GetProperty("identity");
            Assert.True(
                JsonElement.DeepEquals(identity, engines[i]),
                $"{report.Name}: provenance.engines[{i}] is {Compact(engines[i])}; {report.CandidateNames[i]}'s identity is {Compact(identity)}");
        }
    }

    /// <summary>
    /// <c>evidence</c> (FR-027): the whole block against the report, as <see cref="DecisionRecordEvidenceTests"/> checks it
    /// (<see cref="EvidenceAssertions.AssertEvidenceIsTheReports"/>: the three members in order, each candidate's
    /// <c>parallelEvidence</c> member for member, each winner once as exactly <c>{candidate, serverResetEquivalent}</c> with
    /// its US1 scenario 10 verdict, Bepu's vector pin), and the winners listed are the reference rule's (none when every
    /// mode is None).
    /// </summary>
    private static void AssertEvidence(ReportView report, JsonElement record, ModeDecision[] decisions)
    {
        var recordObject = Assert.IsType<JsonObject>(JsonNode.Parse(record.GetRawText()));
        EvidenceAssertions.AssertEvidenceIsTheReports(report.Name, Assert.IsType<JsonObject>(JsonNode.Parse(report.Root.GetRawText())), recordObject);

        var winners = decisions.Select(d => d.Winner).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        var loads = record.GetProperty("evidence").GetProperty("winnerLoadsExactlyOnServer").EnumerateArray().ToArray();
        Assert.Equal(Sorted(winners), Sorted(loads.Select(load => StringOf(load, "candidate") ?? string.Empty)));
    }

    /// <summary><c>provisional</c>: null, or for any NonExact mode the flag with the contract's exact condition and what it gives up.</summary>
    private static void AssertProvisional(JsonElement record, ModeDecision[] decisions)
    {
        var provisional = record.GetProperty("provisional");
        if (!decisions.Any(d => d.Outcome == NonExact))
        {
            Assert.Equal(JsonValueKind.Null, provisional.ValueKind);
            return;
        }

        Assert.Equal(JsonValueKind.Object, provisional.ValueKind);
        Assert.Equal(ProvisionalMembers, Names(provisional));
        Assert.True(provisional.GetProperty("flag").GetBoolean(), "provisional.flag is false in a record with a NonExact mode");
        Assert.Equal(ProvisionalConditionText, StringOf(provisional, "condition"));
        Assert.Equal(ProvisionalGivesUpText, StringOf(provisional, "givesUp"));
        Assert.Equal(ProvisionalConditionText, DecisionRecord.ProvisionalCondition);
        Assert.Equal(ProvisionalGivesUpText, DecisionRecord.ProvisionalGivesUp);
    }

    /// <summary>
    /// <c>gate9</c> (FR-027; contracts/decision-record.md, <c>gate9</c>): the criterion is met only when every mode is
    /// BitExact, whatever each winner; the statement names each BitExact mode, in mode order, followed by its winner; adds
    /// that the criterion would be met once gate 9 picks one of them when it is not met; says a NonExact mode does not by
    /// itself meet it; and, when every mode is None, that it is not met.
    /// </summary>
    private static void AssertGate9(string name, JsonElement record, ModeDecision[] decisions)
    {
        var gate9 = record.GetProperty("gate9");
        var met = decisions.All(d => d.Outcome == BitExact);
        Assert.Equal(met, gate9.GetProperty("vehicleExitCriterionMet").GetBoolean());
        var statement = StringOf(gate9, "statement") ?? string.Empty;
        Assert.False(string.IsNullOrWhiteSpace(statement), $"{name}: gate9.statement is missing or empty");

        var bitExact = decisions.Where(d => d.Outcome == BitExact).ToArray();
        var from = 0;
        for (var i = 0; i < bitExact.Length; i++)
        {
            var mode = bitExact[i].Mode;
            var at = statement.IndexOf(mode, from, StringComparison.Ordinal);
            Assert.True(at >= 0, $"{name}: gate9.statement does not name the BitExact mode {mode} (in mode order): {statement}");
            var after = at + mode.Length;
            var next = i + 1 < bitExact.Length ? bitExact[i + 1].Mode : null;
            var end = next is null ? statement.Length : statement.IndexOf(next, after, StringComparison.Ordinal);
            Assert.True(end >= 0, $"{name}: gate9.statement does not name the BitExact mode {next} after {mode}: {statement}");
            Assert.True(
                statement.IndexOf(bitExact[i].Winner!, after, end - after, StringComparison.Ordinal) >= 0,
                $"{name}: gate9.statement does not give {mode}'s winner {bitExact[i].Winner} with it: {statement}");
            from = after;
        }

        if (!met && bitExact.Length > 0)
        {
            Assert.Contains(WouldBeMet, statement, StringComparison.Ordinal);
        }

        if (decisions.Any(d => d.Outcome == NonExact))
        {
            Assert.Contains(NotByItself, statement, StringComparison.Ordinal);
        }

        if (decisions.All(d => d.Outcome == None))
        {
            Assert.Contains(CriterionNotMet, statement, StringComparison.Ordinal);
        }
    }

    /// <summary><c>amendmentCandidates[]</c>: every <c>LicenseNotAllowed</c> component of any candidate, whatever its status, once, with the candidate that needs it.</summary>
    private static void AssertAmendmentCandidates(ReportView report, JsonElement record)
    {
        var expected = report.CandidateNames
            .SelectMany(candidate => report.Modes.SelectMany(mode => report.Reasons(candidate, mode))
                .Where(reason => StringOf(reason, "code") == LicenseNotAllowed)
                .Select(reason => AmendmentKey(reason.GetProperty("details"), candidate)))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var listed = record.GetProperty("amendmentCandidates").EnumerateArray()
            .Select(entry => AmendmentKey(entry, StringOf(entry, "neededBy")))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expected, listed);
    }

    // ---------------------------------------------------------------- each case's Given and Then

    /// <summary>The case's scenario: its report is the Given the scenario states, and its record states the Then.</summary>
    private static void AssertCase(string name, ReportView report, JsonElement record, ModeDecision[] decisions)
    {
        if (StatedOutcomes.TryGetValue(name, out var stated))
        {
            Assert.Equal(stated, RecordOutcomes(record));
        }

        switch (name)
        {
            case "one-qualified":
                {
                    // US3.1: exactly one candidate is Qualified in every build mode; it wins BitExact in every mode.
                    var only = report.QualifiedIn(report.Modes[0]);
                    Assert.True(only.Length == 1, $"{name}: {report.Modes[0]} has {only.Length} Qualified candidates ({Join(only)}), not one");
                    foreach (var mode in report.Modes)
                    {
                        Assert.Equal(only, report.QualifiedIn(mode));
                    }

                    Assert.Equal(Every($"{BitExact} {only[0]}"), RecordOutcomes(record));
                    break;
                }

            case "cheapest-wins":
                // US3.2: several Qualified; every other's cost exceeds 1.10 × the lowest; the lowest wins.
                foreach (var decision in decisions)
                {
                    var qualified = report.QualifiedIn(decision.Mode);
                    Assert.True(qualified.Length >= 2, $"{name}: {decision.Mode} has {qualified.Length} Qualified candidates; the scenario has several");
                    var lowest = qualified.Min(candidate => decision.Cost[candidate]);
                    var cheapest = Assert.Single(qualified, candidate => decision.Cost[candidate] == lowest);
                    Assert.All(
                        qualified.Where(candidate => candidate != cheapest),
                        candidate => Assert.True(
                            decision.Cost[candidate] > 1.10m * lowest,
                            $"{name}: {candidate}'s cost {decision.Cost[candidate]} in {decision.Mode} does not exceed 1.10 × {lowest}"));
                    Assert.Equal($"{BitExact} {cheapest}", RecordOutcome(record, decision.Mode));
                    Assert.Equal(new[] { cheapest }, RecordSet(record, decision.Mode, "costTied"));
                }

                break;

            case "deciding-metric-distractors":
                foreach (var decision in decisions)
                {
                    AssertDistractors(name, report, record, decision);
                }

                break;

            case "cost-tie-brotli-decides":
                // US3.3: the cost tie narrows to one by the Brotli band; it wins although another qualifier is cheaper.
                foreach (var decision in decisions)
                {
                    Assert.True(decision.CostTied is { Length: >= 2 }, $"{name}: {decision.Mode}'s cost-tied set is {Join(decision.CostTied)}; the scenario's costs tie");
                    Assert.True(decision.BrotliTied is { Length: 1 }, $"{name}: {decision.Mode}'s Brotli-tied set is {Join(decision.BrotliTied)}; the scenario's Brotli band leaves one");
                    Assert.True(
                        decision.Cost[decision.Winner!] > decision.LowestCost,
                        $"{name}: {decision.Mode}'s Brotli winner {decision.Winner} is also the cheapest, so the case does not show the Brotli band deciding");
                    Assert.Equal($"{BitExact} {decision.BrotliTied![0]}", RecordOutcome(record, decision.Mode));
                    Assert.Equal(Sorted(decision.CostTied!), RecordSet(record, decision.Mode, "costTied"));
                    Assert.Equal(Sorted(decision.BrotliTied!), RecordSet(record, decision.Mode, "brotliTied"));
                }

                break;

            case "both-tie-lowest-cost-wins":
                // US3.3's example: Jolt 100 µs and 500 KB, Bepu 109 µs and 540 KB; both bands tie and Jolt, the cheaper, wins.
                foreach (var decision in decisions)
                {
                    Assert.True(IsNearPair(report, decision), $"{name}: {decision.Mode} is not Jolt at 100 µs and 500 KB against Bepu at 109 µs and 540 KB, the only qualifiers");
                    Assert.Equal(Sorted([Bepu, Jolt]), RecordSet(record, decision.Mode, "costTied"));
                    Assert.Equal(Sorted([Bepu, Jolt]), RecordSet(record, decision.Mode, "brotliTied"));
                    Assert.Equal($"{BitExact} {Jolt}", RecordOutcome(record, decision.Mode));
                    Assert.Equal(LowestCostTieBreak, StringOf(RecordReasoning(record, decision.Mode), "tieBreak"));
                }

                break;

            case "exact-equal-fixed-order":
                {
                    // US3.3: "The order Bepu, Jolt, Rapier decides only when both values are exactly equal": exactly equal
                    // Bepu and Jolt give Bepu; Jolt 100 µs and 500 KB against Bepu 109 µs and 540 KB give Jolt.
                    var exact = decisions.Where(d => IsExactPair(report, d)).ToArray();
                    var near = decisions.Where(d => IsNearPair(report, d)).ToArray();
                    Assert.True(exact.Length > 0, $"{name}: no mode has Bepu and Jolt, the only qualifiers, at exactly equal cost and Brotli bytes");
                    Assert.True(near.Length > 0, $"{name}: no mode has Jolt at 100 µs and 500 KB against Bepu at 109 µs and 540 KB, the only qualifiers");
                    foreach (var decision in exact)
                    {
                        Assert.Equal($"{BitExact} {Bepu}", RecordOutcome(record, decision.Mode));
                        Assert.Equal(FixedOrderTieBreak, StringOf(RecordReasoning(record, decision.Mode), "tieBreak"));
                    }

                    foreach (var decision in near)
                    {
                        Assert.Equal($"{BitExact} {Jolt}", RecordOutcome(record, decision.Mode));
                        Assert.Equal(LowestCostTieBreak, StringOf(RecordReasoning(record, decision.Mode), "tieBreak"));
                    }

                    break;
                }

            case "equal-cost-fewest-brotli-wins":
                // US3.3's third level (rule step 1.4): two qualifiers at exactly equal cost and different Brotli bytes, both in
                // both bands; the fewer bytes win, against the fixed order, and tieBreak names the Brotli comparison.
                foreach (var decision in decisions)
                {
                    Assert.True(decision.CostTied is { Length: 2 } && decision.BrotliTied is { Length: 2 }, $"{name}: {decision.Mode} does not tie two qualifiers on cost and on Brotli bytes");
                    var pair = decision.BrotliTied!;
                    Assert.True(decision.Cost[pair[0]] == decision.Cost[pair[1]], $"{name}: {decision.Mode}'s two costs {decision.Cost[pair[0]]} and {decision.Cost[pair[1]]} are not exactly equal");
                    Assert.True(decision.Brotli[pair[0]] != decision.Brotli[pair[1]], $"{name}: {decision.Mode}'s two Brotli byte counts are equal");
                    var fewer = decision.Brotli[pair[0]] < decision.Brotli[pair[1]] ? pair[0] : pair[1];
                    var other = fewer == pair[0] ? pair[1] : pair[0];
                    Assert.True(
                        Array.IndexOf(FixedOrder, fewer) > Array.IndexOf(FixedOrder, other),
                        $"{name}: in {decision.Mode} the fewer Brotli bytes are {fewer}'s, which the fixed order also picks, so the case does not show the Brotli comparison deciding");
                    Assert.Equal($"{BitExact} {fewer}", RecordOutcome(record, decision.Mode));
                    Assert.Equal(FewestBrotliTieBreak, StringOf(RecordReasoning(record, decision.Mode), "tieBreak"));
                }

                break;

            case "nonexact-bepu":
                // US3.4: no qualifier; Bepu Diverged (cross-build reasons only) and within bounds on every result.
                foreach (var mode in report.Modes)
                {
                    AssertNoQualifier(name, report, mode);
                    Assert.Equal(Diverged, report.StatusOf(Bepu, mode));
                    Assert.All(Codes(report.Reasons(Bepu, mode)), code => Assert.Contains(code, CrossBuildCodes));
                    AssertBepuWithinBounds(name, report, mode);
                    AssertBepuCoversEveryStream(name, report, mode);
                }

                Assert.True(record.GetProperty("provisional").GetProperty("flag").GetBoolean(), $"{name}: the record is not provisional");
                Assert.Equal(ProvisionalConditionText, StringOf(record.GetProperty("provisional"), "condition"));
                Assert.False(record.GetProperty("gate9").GetProperty("vehicleExitCriterionMet").GetBoolean(), $"{name}: a NonExact record meets gate 9's vehicle exit criterion");
                Assert.Contains(NotByItself, StringOf(record.GetProperty("gate9"), "statement") ?? string.Empty, StringComparison.Ordinal);
                break;

            case "none-bepu-beyond-bound":
                // US3.5: no qualifier; Bepu Diverged, but its divergence exceeded a bound in the mode.
                foreach (var mode in report.Modes)
                {
                    AssertNoQualifier(name, report, mode);
                    Assert.Equal(Diverged, report.StatusOf(Bepu, mode));
                    Assert.Contains(report.Divergence(Bepu, mode), result => StringOf(result, "verdict") == BeyondBounds);
                }

                break;

            case "none-bepu-failed":
                // US3.5: no qualifier; Bepu has a status other than Diverged: Failed.
                foreach (var mode in report.Modes)
                {
                    AssertNoQualifier(name, report, mode);
                    Assert.Equal("Failed", report.StatusOf(Bepu, mode));
                }

                break;

            case "none-every-mode":
                // US3.5: None in every mode; the record states that gate 9's vehicle exit criterion is not met.
                foreach (var mode in report.Modes)
                {
                    AssertNoQualifier(name, report, mode);
                }

                Assert.False(record.GetProperty("gate9").GetProperty("vehicleExitCriterionMet").GetBoolean(), $"{name}: None in every mode meets gate 9's vehicle exit criterion");
                Assert.Contains(CriterionNotMet, StringOf(record.GetProperty("gate9"), "statement") ?? string.Empty, StringComparison.Ordinal);
                Assert.Empty(record.GetProperty("evidence").GetProperty("winnerLoadsExactlyOnServer").EnumerateArray());
                break;

            case "none-bepu-notbuilt":
                // US3.5's "any status but Diverged": Bepu NotBuilt (a required build BuildNotRun), with RecordDiverged
                // reasons and every divergence result within bounds; still None.
                foreach (var mode in report.Modes)
                {
                    AssertNoQualifier(name, report, mode);
                    Assert.Equal("NotBuilt", report.StatusOf(Bepu, mode));
                    var codes = Codes(report.Reasons(Bepu, mode));
                    Assert.Contains(StatusTable.BuildNotRun, codes);
                    Assert.Contains(RecordDiverged, codes);
                    AssertBepuWithinBounds(name, report, mode);
                }

                break;

            case "none-bepu-licenseblocked":
                {
                    // US3.5's "any status but Diverged": Bepu LicenseBlocked, with RecordDiverged reasons and every divergence
                    // result within bounds; still None; its blocked component is an amendment candidate needed by Bepu.
                    foreach (var mode in report.Modes)
                    {
                        AssertNoQualifier(name, report, mode);
                        Assert.Equal("LicenseBlocked", report.StatusOf(Bepu, mode));
                        var codes = Codes(report.Reasons(Bepu, mode));
                        Assert.Contains(LicenseNotAllowed, codes);
                        Assert.Contains(RecordDiverged, codes);
                        AssertBepuWithinBounds(name, report, mode);
                        AssertBepuCoversEveryStream(name, report, mode);
                    }

                    var listed = record.GetProperty("amendmentCandidates").EnumerateArray().Select(entry => AmendmentKey(entry, StringOf(entry, "neededBy"))).ToArray();
                    foreach (var reason in report.Reasons(Bepu, report.Modes[0]).Where(r => StringOf(r, "code") == LicenseNotAllowed))
                    {
                        Assert.Contains(AmendmentKey(reason.GetProperty("details"), Bepu), listed);
                    }

                    break;
                }

            case "nottested-license-blocked":
                {
                    // FR-031: Rapier NotTested in every mode with FitCheckFailed {criterion: c} and LicenseNotAllowed
                    // {foldhash, 0.2.0, Zlib}; Jolt Qualified; Jolt wins BitExact, the record lists Rapier with both reasons,
                    // and foldhash is an amendment candidate needed by Rapier.
                    var fitCheck = ParseElement("""{"criterion":"c"}""");
                    var foldhash = ParseElement("""{"component":"foldhash","version":"0.2.0","expression":"Zlib"}""");
                    foreach (var mode in report.Modes)
                    {
                        Assert.Equal(Qualified, report.StatusOf(Jolt, mode));
                        foreach (var source in new[] { report.Status(Rapier, mode), RecordStatus(record, Rapier, mode) })
                        {
                            Assert.Equal("NotTested", StringOf(source, "status"));
                            var reasons = source.GetProperty("reasons").EnumerateArray().ToArray();
                            Assert.True(reasons.Length > 0, $"{name}: rapier has no reason in {mode}");
                            Assert.Equal("FitCheckFailed", StringOf(reasons[0], "code"));
                            Assert.True(JsonElement.DeepEquals(fitCheck, reasons[0].GetProperty("details")), $"{name}: rapier's FitCheckFailed in {mode} is {Compact(reasons[0])}");
                            Assert.Contains(reasons, r => StringOf(r, "code") == LicenseNotAllowed && JsonElement.DeepEquals(foldhash, r.GetProperty("details")));
                        }
                    }

                    var listed = record.GetProperty("amendmentCandidates").EnumerateArray().Select(entry => AmendmentKey(entry, StringOf(entry, "neededBy"))).ToArray();
                    Assert.Contains(AmendmentKey(foldhash, Rapier), listed);
                    break;
                }

            case "mixed-mode":
                // US3.6: no qualifier in any mode; Bepu within bounds in aot and beyond a bound in the interpreted modes.
                foreach (var mode in report.Modes)
                {
                    AssertNoQualifier(name, report, mode);
                    Assert.Equal(Diverged, report.StatusOf(Bepu, mode));
                    if (mode == "aot")
                    {
                        AssertBepuWithinBounds(name, report, mode);
                        AssertBepuCoversEveryStream(name, report, mode);
                    }
                    else
                    {
                        Assert.Contains(report.Divergence(Bepu, mode), result => StringOf(result, "verdict") == BeyondBounds);
                    }
                }

                AssertConditional(name, record);
                break;

            case "mixed-winners":
                // US3.6 with one outcome and different winners: conditional, and gate 9's criterion is met whatever the winners.
                AssertConditional(name, record);
                Assert.True(record.GetProperty("gate9").GetProperty("vehicleExitCriterionMet").GetBoolean(), $"{name}: BitExact in every mode does not meet gate 9's vehicle exit criterion");
                break;

            case "partial-bitexact":
                // FR-027's gate9 rule: BitExact only in the interpreted modes; aot None with no qualifier and Bepu beyond a bound.
                AssertNoQualifier(name, report, "aot");
                Assert.Equal(Diverged, report.StatusOf(Bepu, "aot"));
                Assert.Contains(report.Divergence(Bepu, "aot"), result => StringOf(result, "verdict") == BeyondBounds);
                AssertConditional(name, record);
                Assert.False(record.GetProperty("gate9").GetProperty("vehicleExitCriterionMet").GetBoolean(), $"{name}: a None mode meets gate 9's vehicle exit criterion");
                Assert.Contains(WouldBeMet, StringOf(record.GetProperty("gate9"), "statement") ?? string.Empty, StringComparison.Ordinal);
                break;

            case "cost-100-110":
                AssertCostBoundary(name, report, record, decisions, [100m, 110m], tied: 2);
                break;

            case "cost-100-110.01":
                AssertCostBoundary(name, report, record, decisions, [100m, 110.01m], tied: 1);
                break;

            case "cost-100-109-115":
                AssertCostBoundary(name, report, record, decisions, [100m, 109m, 115m], tied: 2);
                break;

            case "brotli-100-110":
                AssertBrotliBoundary(name, record, decisions, [100m, 110m], tied: 2);
                break;

            case "brotli-100-110.01":
                AssertBrotliBoundary(name, record, decisions, [100m, 110.01m], tied: 1);
                break;

            case "brotli-100-109-115":
                AssertBrotliBoundary(name, record, decisions, [100m, 109m, 115m], tied: 2);
                break;

            case "cheapest-diverged":
                // US3.11: the candidate with the lowest cost is Diverged and a dearer one is Qualified; the Qualified one wins
                // BitExact and the record lists the Diverged one with its status and reason.
                foreach (var mode in report.Modes)
                {
                    var priced = report.CandidateNames.Where(candidate => report.Cost(candidate, mode) is not null).ToArray();
                    var lowest = priced.Min(candidate => report.Cost(candidate, mode) ?? decimal.MaxValue);
                    var cheapest = Assert.Single(priced, candidate => report.Cost(candidate, mode) == lowest);
                    Assert.Equal(Diverged, report.StatusOf(cheapest, mode));
                    var winner = RecordWinner(record, mode);
                    Assert.NotNull(winner);
                    Assert.Equal($"{BitExact} {winner}", RecordOutcome(record, mode));
                    Assert.NotEqual(cheapest, winner);
                    Assert.Equal(Qualified, report.StatusOf(winner, mode));
                    Assert.True(report.Cost(winner, mode) > lowest, $"{name}: the winner {winner} is not dearer than the Diverged {cheapest} in {mode}");
                    var listed = RecordStatus(record, cheapest, mode);
                    Assert.Equal(Diverged, StringOf(listed, "status"));
                    var codes = Codes(listed.GetProperty("reasons").EnumerateArray());
                    Assert.True(codes.Length > 0, $"{name}: the record lists {cheapest} in {mode} with no reason");
                    Assert.Contains(codes[0], CrossBuildCodes);
                }

                break;

            default:
                Assert.Fail($"{name} is not a case of contracts/decision-record.md#fixture-reports");
                break;
        }
    }

    /// <summary>
    /// <c>deciding-metric-distractors</c> in one mode (US3.2, US3.3): among the qualifiers, Jolt has the lowest
    /// <c>chromium-worker</c> 1-vehicle <c>meanMicros</c> and the fewest <c>brotliBytes</c>, and the highest <c>node</c>
    /// 1-vehicle mean, every <c>p99Micros</c>, every 16- and 64-vehicle mean, and the most <c>rawBytes</c> and
    /// <c>gzipBytes</c>; Jolt wins; the mode's steps cite Jolt's deciding cost (and its Brotli bytes when the cost band
    /// held more than Jolt) and no value that does not decide.
    /// </summary>
    private static void AssertDistractors(string name, ReportView report, JsonElement record, ModeDecision decision)
    {
        var mode = decision.Mode;
        var qualified = decision.Qualified;
        Assert.Contains(Jolt, qualified);
        Assert.True(qualified.Length >= 2, $"{name}: {mode} has {qualified.Length} Qualified candidates; the case compares Jolt with others");
        var others = qualified.Where(candidate => candidate != Jolt).ToArray();
        Assert.All(others, other => Assert.True(decision.Cost[Jolt] < decision.Cost[other], $"{name}: Jolt is not the cheapest on chromium-worker at 1 vehicle in {mode}"));
        Assert.All(others, other => Assert.True(decision.Brotli[Jolt] < decision.Brotli[other], $"{name}: Jolt does not have the fewest Brotli bytes in {mode}"));

        var distractors = new List<decimal>();
        foreach (var (label, read) in DistractorFields(report, mode))
        {
            var jolt = read(Jolt);
            Assert.True(jolt.HasValue, $"{name}: Jolt has no {label} in {mode}");
            foreach (var other in others)
            {
                var value = read(other);
                Assert.True(value.HasValue, $"{name}: {other} has no {label} in {mode}");
                Assert.True(jolt.Value > value.Value, $"{name}: Jolt's {label} {jolt} in {mode} is not above {other}'s {value}");
            }

            distractors.AddRange(qualified.Select(candidate => read(candidate)!.Value));
        }

        // The deciding values, and the numbers a step may cite beside them, are none of the distractors.
        var band = report.TieBand;
        var factor = 1m + band;
        var allowed = new List<decimal> { band, factor, band * 100m, 1m, 16m, 64m, factor * decision.LowestCost!.Value };
        allowed.AddRange(qualified.Select(candidate => decision.Cost[candidate]));
        allowed.AddRange(qualified.Select(candidate => decision.Brotli[candidate]));
        if (decision.LowestBrotli is { } lowestBrotli)
        {
            allowed.Add(factor * lowestBrotli);
        }

        Assert.All(allowed, value => Assert.DoesNotContain(value, distractors));

        Assert.Equal($"{BitExact} {Jolt}", RecordOutcome(record, mode));
        var steps = StringArray(RecordReasoning(record, mode), "steps", $"{name}: reasoning {mode}");
        Assert.Contains(steps, step => step.Contains(report.CostText(Jolt, mode), StringComparison.Ordinal));
        if (decision.CostTied!.Length > 1)
        {
            Assert.Contains(steps, step => step.Contains(report.BrotliText(Jolt, mode), StringComparison.Ordinal));
        }

        foreach (var step in steps)
        {
            foreach (Match token in NumberToken().Matches(step))
            {
                if (decimal.TryParse(token.Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) && distractors.Contains(value))
                {
                    Assert.Fail($"{name}: the {mode} step \"{step}\" cites {token.Value}, a value that does not decide");
                }
            }
        }
    }

    /// <summary>The values that do not decide, per qualifier in <paramref name="mode"/>, each with its label.</summary>
    private static IEnumerable<(string Label, Func<string, decimal?> Read)> DistractorFields(ReportView report, string mode)
    {
        yield return ("node 1-vehicle meanMicros", candidate => DecimalOf(report.StepCost(candidate, mode, Node, 1), "meanMicros"));
        foreach (var runtime in new[] { Node, ChromiumWorker })
        {
            foreach (var vehicles in new[] { 1, 16, 64 })
            {
                yield return ($"{runtime} {vehicles}-vehicle p99Micros", candidate => DecimalOf(report.StepCost(candidate, mode, runtime, vehicles), "p99Micros"));
            }

            foreach (var vehicles in new[] { 16, 64 })
            {
                yield return ($"{runtime} {vehicles}-vehicle meanMicros", candidate => DecimalOf(report.StepCost(candidate, mode, runtime, vehicles), "meanMicros"));
            }
        }

        yield return ("rawBytes", candidate => DecimalOf(report.Download(candidate, mode), "rawBytes"));
        yield return ("gzipBytes", candidate => DecimalOf(report.Download(candidate, mode), "gzipBytes"));
    }

    /// <summary>
    /// A US3.10 cost row: in every mode the qualifiers' costs are <paramref name="costs"/> exactly, and the record's
    /// cost-tied set is the <paramref name="tied"/> cheapest of them; with one, it wins.
    /// </summary>
    private static void AssertCostBoundary(string name, ReportView report, JsonElement record, ModeDecision[] decisions, decimal[] costs, int tied)
    {
        foreach (var decision in decisions)
        {
            Assert.True(decision.Qualified.Length == costs.Length, $"{name}: {decision.Mode} has {decision.Qualified.Length} qualifiers, not {costs.Length}");
            var byCost = decision.Qualified.OrderBy(candidate => decision.Cost[candidate]).ToArray();
            Assert.Equal(costs, byCost.Select(candidate => decision.Cost[candidate]).ToArray());
            var expected = Sorted(byCost.Take(tied));
            Assert.Equal(expected, Sorted(decision.CostTied!));
            Assert.Equal(expected, RecordSet(record, decision.Mode, "costTied"));
            Assert.Equal($"{BitExact} {decision.Winner}", RecordOutcome(record, decision.Mode));
            if (tied == 1)
            {
                Assert.Equal(byCost[0], RecordWinner(record, decision.Mode));
            }

            Assert.Equal(Qualified, report.StatusOf(decision.Winner!, decision.Mode));
        }
    }

    /// <summary>
    /// A US3.10 Brotli row: in every mode every qualifier's cost ties, the qualifiers' Brotli bytes stand in the ratio of
    /// <paramref name="ratio"/> (100 : 110, 100 : 110.01, or 100 : 109 : 115), and the record's Brotli-tied set is the
    /// <paramref name="tied"/> smallest of them; with one, it wins.
    /// </summary>
    private static void AssertBrotliBoundary(string name, JsonElement record, ModeDecision[] decisions, decimal[] ratio, int tied)
    {
        foreach (var decision in decisions)
        {
            Assert.True(decision.Qualified.Length == ratio.Length, $"{name}: {decision.Mode} has {decision.Qualified.Length} qualifiers, not {ratio.Length}");
            Assert.Equal(Sorted(decision.Qualified), Sorted(decision.CostTied!));
            var bySize = decision.Qualified.OrderBy(candidate => decision.Brotli[candidate]).ToArray();
            var smallest = decision.Brotli[bySize[0]];
            for (var i = 1; i < bySize.Length; i++)
            {
                Assert.True(
                    decision.Brotli[bySize[i]] * ratio[0] == smallest * ratio[i],
                    $"{name}: {decision.Mode}'s Brotli bytes {decision.Brotli[bySize[i]]} and {smallest} are not in the ratio {ratio[i]} : {ratio[0]}");
            }

            var expected = Sorted(bySize.Take(tied));
            Assert.Equal(expected, Sorted(decision.BrotliTied!));
            Assert.Equal(expected, RecordSet(record, decision.Mode, "brotliTied"));
            Assert.Equal($"{BitExact} {decision.Winner}", RecordOutcome(record, decision.Mode));
            if (tied == 1)
            {
                Assert.Equal(bySize[0], RecordWinner(record, decision.Mode));
            }
        }
    }

    /// <summary>Jolt at 100 µs and Bepu at 109 µs, Brotli bytes 500 : 540, the only qualifiers in the mode (US3.3's example).</summary>
    private static bool IsNearPair(ReportView report, ModeDecision decision) =>
        Sorted(decision.Qualified).SequenceEqual(Sorted([Bepu, Jolt]))
        && decision.Cost[Jolt] == 100m
        && decision.Cost[Bepu] == 109m
        && decision.Brotli[Bepu] * 500m == decision.Brotli[Jolt] * 540m
        && report.StatusOf(Jolt, decision.Mode) == Qualified;

    /// <summary>Bepu and Jolt, the only qualifiers in the mode, at exactly equal cost and exactly equal Brotli bytes.</summary>
    private static bool IsExactPair(ReportView report, ModeDecision decision) =>
        Sorted(decision.Qualified).SequenceEqual(Sorted([Bepu, Jolt]))
        && decision.Cost[Jolt] == decision.Cost[Bepu]
        && decision.Brotli[Jolt] == decision.Brotli[Bepu]
        && report.StatusOf(Bepu, decision.Mode) == Qualified;

    private static void AssertNoQualifier(string name, ReportView report, string mode)
    {
        var qualified = report.QualifiedIn(mode);
        Assert.True(qualified.Length == 0, $"{name}: {Join(qualified)} Qualified in {mode}; the scenario has no qualifier there");
    }

    private static void AssertBepuWithinBounds(string name, ReportView report, string mode)
    {
        var divergence = report.Divergence(Bepu, mode);
        Assert.True(divergence.Length > 0, $"{name}: the report holds no divergence result of bepu in {mode}");
        Assert.All(divergence, result => Assert.Equal(WithinBounds, StringOf(result, "verdict")));
    }

    /// <summary>
    /// The second half of FR-026's NonExact condition, "on every stream and required build of that mode": each build of
    /// Bepu's status in <paramref name="mode"/> has a divergence result for at least one stream and for as many streams as
    /// it compared.
    /// </summary>
    private static void AssertBepuCoversEveryStream(string name, ReportView report, string mode)
    {
        foreach (var (build, compared) in report.StreamsCompared(Bepu, mode))
        {
            var measured = report.MeasuredStreams(Bepu, mode, build);
            Assert.True(
                measured >= System.Math.Max(1, compared),
                $"{name}: bepu has divergence results on {build} in {mode} for {measured} streams; that build compared {compared}");
        }
    }

    /// <summary>Whether <see cref="AssertBepuCoversEveryStream"/> holds, for the reference rule.</summary>
    private static bool BepuCoversEveryStream(ReportView report, string mode) =>
        report.StreamsCompared(Bepu, mode).All(entry => report.MeasuredStreams(Bepu, mode, entry.Build) >= System.Math.Max(1, entry.Compared));

    private static void AssertConditional(string name, JsonElement record)
    {
        Assert.True(record.GetProperty("conditional").GetBoolean(), $"{name}: the record is not conditional");
        Assert.Equal(ConditionalOnText, StringOf(record, "conditionalOn"));
    }

    // ---------------------------------------------------------------- the record, read

    private static string[] RecordOutcomes(JsonElement record) =>
        [.. record.GetProperty("outcomes").EnumerateArray().Select(o => $"{StringOf(o, "outcome")} {StringOf(o, "winner") ?? "-"}")];

    private static string RecordOutcome(JsonElement record, string mode)
    {
        var outcome = Assert.Single(record.GetProperty("outcomes").EnumerateArray(), o => StringOf(o, "mode") == mode);
        return $"{StringOf(outcome, "outcome")} {StringOf(outcome, "winner") ?? "-"}";
    }

    private static string? RecordWinner(JsonElement record, string mode) =>
        StringOf(Assert.Single(record.GetProperty("outcomes").EnumerateArray(), o => StringOf(o, "mode") == mode), "winner");

    private static JsonElement RecordReasoning(JsonElement record, string mode) =>
        Assert.Single(record.GetProperty("reasoning").EnumerateArray(), r => StringOf(r, "mode") == mode);

    private static string[] RecordSet(JsonElement record, string mode, string member) =>
        Sorted(StringArray(RecordReasoning(record, mode), member, $"reasoning {mode}"));

    private static JsonElement RecordStatus(JsonElement record, string candidate, string mode)
    {
        var entry = Assert.Single(record.GetProperty("candidates").EnumerateArray(), c => StringOf(c, "candidate") == candidate);
        return Assert.Single(entry.GetProperty("statuses").EnumerateArray(), s => StringOf(s, "mode") == mode);
    }

    /// <summary>Every <c>candidate</c>, <c>winner</c> and <c>neededBy</c> value and every tied-set entry anywhere in the record.</summary>
    private static IEnumerable<string> NamedCandidates(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                foreach (var named in NamedCandidates(item))
                {
                    yield return named;
                }
            }
        }
        else if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var member in element.EnumerateObject())
            {
                if (member.Name is "candidate" or "winner" or "neededBy" && member.Value.ValueKind == JsonValueKind.String)
                {
                    yield return member.Value.GetString()!;
                }
                else if (member.Name is "qualified" or "costTied" or "brotliTied" && member.Value.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in member.Value.EnumerateArray().Where(value => value.ValueKind == JsonValueKind.String))
                    {
                        yield return item.GetString()!;
                    }
                }

                foreach (var named in NamedCandidates(member.Value))
                {
                    yield return named;
                }
            }
        }
    }

    // ---------------------------------------------------------------- report copies

    private static string Mutate(string json, Action<JsonObject> change)
    {
        var root = Assert.IsType<JsonObject>(JsonNode.Parse(json));
        change(root);
        return root.ToJsonString(Indented) + "\n";
    }

    /// <summary>
    /// Sets a divergence result's three maxima, each <c>p99</c> half its <c>max</c>, and the step and vehicle where each
    /// occurs (linear velocity's one step later), the shape the committed results have; the verdict stays
    /// <c>WithinBounds</c>.
    /// </summary>
    private static void SetMaxima(JsonObject result, int step, int vehicle, decimal position, decimal orientation, decimal linearVelocity)
    {
        JsonObject Quantity(decimal max, int at) => new()
        {
            ["max"] = JsonValue.Create(max),
            ["p99"] = JsonValue.Create(max / 2),
            ["step"] = at,
            ["vehicle"] = vehicle,
        };
        result["position"] = Quantity(position, step);
        result["orientation"] = Quantity(orientation, step);
        result["linearVelocity"] = Quantity(linearVelocity, step + 1);
        Assert.Equal(WithinBounds, result["verdict"]?.GetValue<string>());
    }

    /// <summary>
    /// Bepu's divergence in <paramref name="mode"/> made to fall short on <paramref name="build"/>: every result there
    /// removed, its <c>vseed-007</c> result removed, or its status counting 14 named and 50 generated streams compared.
    /// </summary>
    private static void LeaveADivergenceGap(JsonObject root, string mode, string change, string build)
    {
        var bepu = Assert.Single(Assert.IsType<JsonArray>(root["candidates"]).OfType<JsonObject>(), c => c["candidate"]?.GetValue<string>() == Bepu);
        var divergence = Assert.IsType<JsonArray>(bepu["divergence"]);
        bool OnBuild(JsonObject result) => result["mode"]?.GetValue<string>() == mode && result["build"]?.GetValue<string>() == build;
        switch (change)
        {
            case BuildWithoutResults:
                {
                    var removed = divergence.OfType<JsonObject>().Where(OnBuild).ToArray();
                    Assert.NotEmpty(removed);
                    foreach (var result in removed)
                    {
                        divergence.Remove(result);
                    }

                    break;
                }

            case StreamWithoutAResult:
                divergence.Remove(Assert.Single(divergence.OfType<JsonObject>(), result => OnBuild(result) && result["stream"]?.GetValue<string>() == "vseed-007"));
                break;

            case MoreStreamsCompared:
                {
                    var status = Assert.Single(Assert.IsType<JsonArray>(bepu["statuses"]).OfType<JsonObject>(), s => s["mode"]?.GetValue<string>() == mode);
                    var entry = Assert.Single(Assert.IsType<JsonArray>(status["builds"]).OfType<JsonObject>(), b => b["build"]?.GetValue<string>() == build);
                    entry["streams"] = new JsonObject { ["named"] = 14, ["generated"] = 50 };
                    break;
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(change), change, "not a divergence gap of this test");
        }
    }

    /// <summary>Both fixtures Qualified in every mode, with every step cost 0.001 µs and 1 Brotli byte, below any real candidate's.</summary>
    private static void MakeFixturesQualifiedAndCheapest(JsonObject root, IReadOnlyList<string> modes)
    {
        foreach (var node in Assert.IsType<JsonArray>(root["fixtures"]))
        {
            var fixture = Assert.IsType<JsonObject>(node);
            fixture["statuses"] = QualifiedStatuses(modes);
            if (fixture["browser"] is not JsonArray browser)
            {
                continue;
            }

            foreach (var entry in browser.OfType<JsonObject>())
            {
                if (entry["stepCost"] is JsonArray costs)
                {
                    foreach (var cost in costs.OfType<JsonObject>().Where(c => c["meanMicros"] is JsonValue))
                    {
                        cost["meanMicros"] = JsonValue.Create(0.001m);
                    }
                }

                if (entry["download"] is JsonObject download && download["brotliBytes"] is JsonValue)
                {
                    download["brotliBytes"] = JsonValue.Create(1);
                }
            }
        }
    }

    /// <summary>A Qualified status per mode: no reason, every required build and reset <c>Match</c> (contracts/selection-report.md#fields).</summary>
    private static JsonArray QualifiedStatuses(IReadOnlyList<string> modes)
    {
        var statuses = new JsonArray();
        foreach (var mode in modes)
        {
            var builds = new JsonArray();
            var reset = new JsonArray();
            foreach (var build in StatusTable.RequiredBuilds(mode))
            {
                builds.Add((JsonNode)new JsonObject { ["build"] = build, ["result"] = "Match", ["streams"] = new JsonObject { ["named"] = 14, ["generated"] = 50 } });
                reset.Add((JsonNode)new JsonObject { ["build"] = build, ["result"] = "Match" });
            }

            statuses.Add((JsonNode)new JsonObject { ["mode"] = mode, ["status"] = Qualified, ["reasons"] = new JsonArray(), ["builds"] = builds, ["reset"] = reset });
        }

        return statuses;
    }

    /// <summary>
    /// The report's <c>fingerprint</c> set to values no repository has: every non-null engine fingerprint (and that
    /// candidate's <c>identity.fingerprint</c>), the vehicle rules revision and both configuration fingerprints (and the
    /// top-level members that must agree with them), every stream checksum, and one more stream no repository holds, last
    /// in path order.
    /// </summary>
    private static void GiveAFingerprintNoRepositoryHas(string name, JsonObject root)
    {
        var fingerprint = Assert.IsType<JsonObject>(root["fingerprint"]);
        var engines = Assert.IsType<JsonArray>(fingerprint["engines"]);
        var candidates = Assert.IsType<JsonArray>(root["candidates"]);
        var replaced = 0;
        for (var i = 0; i < engines.Count; i++)
        {
            var engine = Assert.IsType<JsonObject>(engines[i]);
            if (engine["fingerprint"] is not JsonValue)
            {
                continue;
            }

            var fresh = "f00dfeed0000" + i.ToString("x4", CultureInfo.InvariantCulture);
            var engineName = engine["engine"]?.GetValue<string>();
            engine["fingerprint"] = fresh;
            var candidate = Assert.Single(candidates.OfType<JsonObject>(), c => c["candidate"]?.GetValue<string>() == engineName);
            Assert.IsType<JsonObject>(candidate["identity"])["fingerprint"] = fresh;
            replaced++;
        }

        Assert.True(replaced > 0, $"{name}{ReportSuffix}: every fingerprint.engines[] entry is null; the case gives at least one engine fingerprint (bepu's pin file is committed)");
        fingerprint["vehicleRulesRevision"] = NoRepositoryRevision;
        root["vehicleRulesRevision"] = NoRepositoryRevision;
        fingerprint["vehicleConfig"] = NoRepositoryVehicleConfig;
        root["vehicleConfigFingerprint"] = NoRepositoryVehicleConfig;
        fingerprint["selectionConfig"] = NoRepositorySelectionConfig;
        root["selectionConfigFingerprint"] = NoRepositorySelectionConfig;
        var streams = Assert.IsType<JsonArray>(fingerprint["streams"]);
        for (var i = 0; i < streams.Count; i++)
        {
            Assert.IsType<JsonObject>(streams[i])["checksum"] = "5eed" + i.ToString("x12", CultureInfo.InvariantCulture);
        }

        streams.Add((JsonNode)new JsonObject { ["path"] = NoRepositoryStream, ["checksum"] = "5eedffffffffffff" });
    }

    // ---------------------------------------------------------------- running decide, bytes and JSON

    /// <summary>Runs <c>vehicles decide</c> in a fresh process at the repository root; requires exit 0 and the record written.</summary>
    private static (byte[] Bytes, string Stdout) Decide(string label, string reportPath, string outPath)
    {
        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess("vehicles", "decide", "--report", reportPath, "--out", outPath);
        Assert.True(exit == 0, $"{label}: simcore vehicles decide --report {reportPath} exited {exit}, not 0\nstdout:\n{stdout}\nstderr:\n{stderr}");
        Assert.True(File.Exists(outPath), $"{label}: vehicles decide exited 0 and wrote no {outPath}");
        return (File.ReadAllBytes(outPath), stdout);
    }

    /// <summary>The report passes the selection report's validation, which <c>decide</c> applies first.</summary>
    private static void AssertValid(string label, string json)
    {
        var problems = SelectionReportValidator.Validate(json);
        Assert.True(problems.Count == 0, $"{label} fails the selection report's validation, so decide refuses it:\n{string.Join('\n', problems)}");
    }

    /// <summary>The contract's lines: <c>&lt;mode&gt;: &lt;outcome&gt; &lt;winner|-&gt;</c> per mode, then the summary.</summary>
    private static string[] SummaryLines(ModeDecision[] decisions) =>
    [
        .. decisions.Select(d => $"{d.Mode}: {d.Outcome} {d.Winner ?? "-"}"),
        $"decision: {(IsConditional(decisions) ? "conditional" : "unconditional")}; provisional: {(decisions.Any(d => d.Outcome == NonExact) ? "yes" : "no")}",
    ];

    private static bool IsConditional(ModeDecision[] decisions) =>
        decisions.Select(d => $"{d.Outcome} {d.Winner}").Distinct(StringComparer.Ordinal).Count() > 1;

    private static string[] Lines(string text) => text.ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');

    private static string[] Every(string outcome) => [.. Modes.Select(_ => outcome)];

    private static string FixturePath(string file) => RepoPaths.Combine("simcore", "vehicles", "fixtures", "decision", file);

    private static string ReadFixtureText(string file) => RepoPaths.ReadAllText("simcore", "vehicles", "fixtures", "decision", file);

    private static byte[] ReadFixtureBytes(string file) => RepoPaths.ReadAllBytes("simcore", "vehicles", "fixtures", "decision", file);

    /// <summary>UTF-8 with no byte order mark, LF line ends only, a final line feed.</summary>
    private static void AssertCanonicalFile(string label, byte[] bytes)
    {
        Assert.False(bytes is [0xEF, 0xBB, 0xBF, ..], $"{label} starts with a byte order mark");
        Assert.True(Array.IndexOf(bytes, (byte)'\r') < 0, $"{label} holds a carriage return; it is LF only");
        Assert.True(bytes is [.., (byte)'\n'], $"{label} does not end with a line feed");
    }

    private static void AssertSameBytes(string label, byte[] expected, byte[] actual)
    {
        var differs = 0;
        while (differs < expected.Length && differs < actual.Length && expected[differs] == actual[differs])
        {
            differs++;
        }

        Assert.True(
            differs == expected.Length && differs == actual.Length,
            $"{label}: the record ({actual.Length} bytes) and the expected record ({expected.Length} bytes) first differ at byte {differs}:\n"
            + $"record:\n{Encoding.UTF8.GetString(actual)}\nexpected:\n{Encoding.UTF8.GetString(expected)}");
    }

    private static JsonElement ParseElement(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static JsonElement ParseElement(byte[] utf8)
    {
        using var document = JsonDocument.Parse(utf8);
        return document.RootElement.Clone();
    }

    /// <summary>The object's member names, in document order.</summary>
    private static string[] Names(JsonElement element)
    {
        Assert.Equal(JsonValueKind.Object, element.ValueKind);
        return [.. element.EnumerateObject().Select(member => member.Name)];
    }

    private static JsonElement Member(JsonElement element, string member, string context)
    {
        Assert.True(element.ValueKind == JsonValueKind.Object && element.TryGetProperty(member, out _), $"{context} has no {member}");
        return element.GetProperty(member);
    }

    private static string? StringOf(JsonElement element, string member) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(member, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static decimal? DecimalOf(JsonElement? element, string member) =>
        element is { ValueKind: JsonValueKind.Object } e && e.TryGetProperty(member, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDecimal()
            : null;

    private static double? DoubleOf(JsonElement? element, string member) =>
        element is { ValueKind: JsonValueKind.Object } e && e.TryGetProperty(member, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetDouble()
            : null;

    private static string[] StringArray(JsonElement element, string member, string context)
    {
        var array = Member(element, member, context);
        Assert.True(array.ValueKind == JsonValueKind.Array, $"{context}: {member} is {Compact(array)}, not an array");
        return [.. array.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String ? item.GetString()! : Compact(item))];
    }

    /// <summary>Each element's <paramref name="member"/> string, <c>(missing)</c> where it has none.</summary>
    private static string[] Texts(IEnumerable<JsonElement> elements, string member) => [.. elements.Select(element => StringOf(element, member) ?? "(missing)")];

    /// <summary>An <c>outcomes[]</c> entry's <c>winner</c>: the candidate, <c>null</c> for a JSON null, or what else it holds.</summary>
    private static string WinnerText(JsonElement outcome) =>
        Member(outcome, "winner", "an outcomes[] entry") switch
        {
            { ValueKind: JsonValueKind.Null } => "null",
            { ValueKind: JsonValueKind.String } winner => winner.GetString() ?? "null",
            var other => "not a candidate: " + Compact(other),
        };

    private static string[] Codes(IEnumerable<JsonElement> reasons) => [.. reasons.Select(reason => StringOf(reason, "code") ?? string.Empty)];

    private static string AmendmentKey(JsonElement entry, string? neededBy) =>
        $"{StringOf(entry, "component")} {StringOf(entry, "version")} {StringOf(entry, "expression")} needed by {neededBy}";

    private static string[] Sorted(IEnumerable<string> names) => [.. names.Order(StringComparer.Ordinal)];

    private static string Join(IEnumerable<string>? names) => names is null ? "null" : "[" + string.Join(", ", names) + "]";

    private static string Compact(JsonElement element) => JsonSerializer.Serialize(element);

    /// <summary>A number as a step may write it: digits with an optional fraction.</summary>
    [GeneratedRegex(@"[0-9]+(?:\.[0-9]+)?", RegexOptions.CultureInvariant)]
    private static partial Regex NumberToken();

    /// <summary>A calendar date, which a record without clock time never holds.</summary>
    [GeneratedRegex(@"(?<![0-9])[0-9]{4}-[0-9]{2}-[0-9]{2}(?![0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex CalendarDate();

    /// <summary>
    /// The rule's result in one mode, as <see cref="Rule"/> computes it: the branch, the outcome and winner, the sets it
    /// formed with their lowest values (null where not formed), the comparison that decided step 1.4 (null when step 1.4
    /// did not decide), and the Qualified candidates' costs and Brotli bytes.
    /// </summary>
    private sealed record ModeDecision(
        string Mode,
        string Branch,
        string Outcome,
        string? Winner,
        string[] Qualified,
        decimal? LowestCost,
        string[]? CostTied,
        decimal? LowestBrotli,
        string[]? BrotliTied,
        string? TieBreak,
        IReadOnlyDictionary<string, decimal> Cost,
        IReadOnlyDictionary<string, decimal> Brotli);

    /// <summary>A selection report read as plain JSON (contracts/selection-report.md#fields), independent of the product's model.</summary>
    private sealed class ReportView
    {
        private readonly Dictionary<string, JsonElement> _candidates;

        private ReportView(string name, JsonElement root)
        {
            Name = name;
            Root = root;
            Modes = [.. root.GetProperty("modes").EnumerateArray().Select(mode => mode.GetString() ?? string.Empty)];
            var candidates = root.GetProperty("candidates").EnumerateArray().ToArray();
            CandidateNames = [.. candidates.Select(candidate => StringOf(candidate, "candidate") ?? string.Empty)];
            _candidates = candidates.ToDictionary(candidate => StringOf(candidate, "candidate") ?? string.Empty, StringComparer.Ordinal);
            Assert.Equal(DecisionRuleTests.Modes, Modes);
            Assert.Equal(FixedOrder, CandidateNames);
        }

        public string Name { get; }

        public JsonElement Root { get; }

        public string[] Modes { get; }

        public string[] CandidateNames { get; }

        /// <summary>The report's <c>tieBand</c>, the band <c>decide</c> applies.</summary>
        public decimal TieBand => Root.GetProperty("tieBand").GetDecimal();

        public static ReportView Parse(string name, string json) => new(name, ParseElement(json));

        public JsonElement Candidate(string candidate) => _candidates[candidate];

        public JsonElement Status(string candidate, string mode) =>
            Assert.Single(Candidate(candidate).GetProperty("statuses").EnumerateArray(), status => StringOf(status, "mode") == mode);

        public string? StatusOf(string candidate, string mode) => StringOf(Status(candidate, mode), "status");

        public JsonElement[] Reasons(string candidate, string mode) => [.. Status(candidate, mode).GetProperty("reasons").EnumerateArray()];

        public string[] QualifiedIn(string mode) => [.. CandidateNames.Where(candidate => StatusOf(candidate, mode) == Qualified)];

        public JsonElement? Browser(string candidate, string mode)
        {
            if (!Candidate(candidate).TryGetProperty("browser", out var browser) || browser.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var entry in browser.EnumerateArray())
            {
                if (StringOf(entry, "mode") == mode)
                {
                    return entry;
                }
            }

            return null;
        }

        public JsonElement? StepCost(string candidate, string mode, string runtime, int vehicles)
        {
            if (Browser(candidate, mode) is not { } entry || !entry.TryGetProperty("stepCost", out var costs) || costs.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var cost in costs.EnumerateArray())
            {
                if (StringOf(cost, "runtime") == runtime
                    && cost.TryGetProperty("vehicles", out var count) && count.ValueKind == JsonValueKind.Number && count.GetInt32() == vehicles)
                {
                    return cost;
                }
            }

            return null;
        }

        public JsonElement? Download(string candidate, string mode) =>
            Browser(candidate, mode) is { } entry && entry.TryGetProperty("download", out var download) && download.ValueKind == JsonValueKind.Object
                ? download
                : null;

        /// <summary>c: <c>browser[m].stepCost[chromium-worker, vehicles 1].meanMicros</c>.</summary>
        public decimal? Cost(string candidate, string mode) => DecimalOf(StepCost(candidate, mode, ChromiumWorker, 1), "meanMicros");

        /// <summary>d: <c>browser[m].download.brotliBytes</c>.</summary>
        public decimal? Brotli(string candidate, string mode) => DecimalOf(Download(candidate, mode), "brotliBytes");

        /// <summary>c as the report writes it.</summary>
        public string CostText(string candidate, string mode) =>
            StepCost(candidate, mode, ChromiumWorker, 1) is { } cost ? cost.GetProperty("meanMicros").GetRawText() : string.Empty;

        /// <summary>d as the report writes it.</summary>
        public string BrotliText(string candidate, string mode) =>
            Download(candidate, mode) is { } download ? download.GetProperty("brotliBytes").GetRawText() : string.Empty;

        public JsonElement[] Divergence(string candidate, string mode) =>
            Candidate(candidate).TryGetProperty("divergence", out var divergence) && divergence.ValueKind == JsonValueKind.Array
                ? [.. divergence.EnumerateArray().Where(result => StringOf(result, "mode") == mode)]
                : [];

        /// <summary>Each build of the candidate's status in <paramref name="mode"/>, with <c>streams.named</c> plus <c>streams.generated</c>.</summary>
        public (string Build, int Compared)[] StreamsCompared(string candidate, string mode) =>
        [
            .. Status(candidate, mode).GetProperty("builds").EnumerateArray().Select(entry => (
                StringOf(entry, "build") ?? string.Empty,
                entry.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Object
                    ? streams.GetProperty("named").GetInt32() + streams.GetProperty("generated").GetInt32()
                    : 0)),
        ];

        /// <summary>The distinct streams of the candidate's divergence results on <paramref name="build"/> in <paramref name="mode"/>.</summary>
        public int MeasuredStreams(string candidate, string mode, string build) =>
            Divergence(candidate, mode).Where(result => StringOf(result, "build") == build).Select(result => StringOf(result, "stream")).Distinct(StringComparer.Ordinal).Count();
    }
}
