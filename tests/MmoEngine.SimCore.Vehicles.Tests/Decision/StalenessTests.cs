using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MmoEngine.SimCore.Cli.Commands;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Decision;
using MmoEngine.SimCore.Vehicles.Selection.Report;
using MmoEngine.SimCore.Vehicles.Tests.Support;
using Serilog.Core;

namespace MmoEngine.SimCore.Vehicles.Tests.Decision;

/// <summary>
/// The decision record's staleness check (FR-028; specs/016-vehicle-physics-selection/contracts/decision-record.md#staleness-check;
/// contracts/vehicles-cli.md, <c>vehicles decision check-stale</c>; tasks.md T098, T102). US3 scenario 8: "Given a
/// committed decision record, When an input the record fingerprints differs from the one in the repository, Then the
/// staleness check fails and names each input that changed. The inputs are the engine versions or build settings, the
/// vehicle rules revision, the vehicle configuration, the selection configuration and the committed vehicle streams.
/// When the record carries the provisional flag, the check prints it." With the contract's rows for no record at the
/// default path (<c>decision record: none</c>, exit 0, and <c>gate-plan</c>'s <c>NoRecord</c>) and for a named record
/// that is missing, or any record that fails to parse or validate (exit 2).
/// </summary>
/// <remarks>
/// <para>
/// Every test works on its own temporary repository copy (<see cref="RepositoryCopy"/>): <c>simcore/vehicles/</c> and
/// each committed pin file's <c>identityInputs</c>, the files <c>InputFingerprint.Compute</c> reads, copied from the
/// repository opened read-only, with any committed <c>simcore/vehicles/selection/decision.json</c> removed. The record
/// is a committed fixture record, <c>simcore/vehicles/fixtures/decision/&lt;case&gt;.expected.json</c> (tasks.md T101):
/// <c>one-qualified</c> (BitExact, no provisional flag) or <c>nonexact-bepu</c> (NonExact, provisional). A fixture
/// record's <c>fingerprint</c> is its fixture report's, which no repository has, so each test replaces that member, in
/// place, with <c>InputFingerprint.Compute</c> of the copy: the record is current until the test changes one input.
/// The record is written two-space indented with LF and a final newline, every other member as committed.
/// </para>
/// <para>
/// The command recomputes the fingerprint from the repository it runs in, so it runs in a fresh child process whose
/// working directory is the copy (<see cref="SimcoreCli.RunInFreshProcess(string, IReadOnlyDictionary{string, string}, string[])"/>).
/// <c>SimCoreVersion.VehicleRulesRevision</c> is a constant no file holds, so its row goes through the recomputation
/// seam, the one API these tests call beyond the contracts, settled here (tasks.md T098, T102): in
/// <c>MmoEngine.SimCore.Cli.Commands</c>, <c>internal static int VehiclesCommand.CheckStale(string? record, string
/// repositoryRoot, Func&lt;string, InputFingerprint&gt; recompute, TextWriter stdout, TextWriter stderr, ILogger
/// logger)</c> is the whole of <c>vehicles decision check-stale</c> after option parsing: <c>record</c> is
/// the <c>--record</c> value, or null for the default path <c>simcore/vehicles/selection/decision.json</c> under
/// <c>repositoryRoot</c>; <c>recompute</c> is called with <c>repositoryRoot</c> and gives the repository's fingerprint;
/// it prints the command's output and returns its exit code. The command calls it with the working directory and
/// <c>InputFingerprint.Compute</c>.
/// </para>
/// <para>
/// The <c>&lt;input&gt;</c> of a <c>stale: &lt;input&gt;: record &lt;old&gt;, repository &lt;new&gt;</c> line, settled
/// here, follows the fingerprint's members (contracts/decision-record.md, the staleness check's Input column):
/// <c>engine &lt;engine&gt;</c> with its fingerprint, <c>vehicleRulesRevision</c> as a decimal integer,
/// <c>vehicleConfig</c>, <c>selectionConfig</c>, and <c>stream &lt;path&gt;</c> with its trailer checksum, each value as
/// the record writes it, and <c>none</c> for an engine fingerprint that is null and for a stream that is on one side
/// only (a stream added or removed). The lines come in the fingerprint's order (engines in the record's order, the
/// revision, the two configurations, then streams in ordinal path order), one per changed input, then
/// <c>decision record: stale</c>; <see cref="StaleInputs"/> builds them from the record's fingerprint and the
/// recomputed one, and each row first checks that its change touched exactly its own input.
/// </para>
/// </remarks>
public sealed partial class StalenessTests
{
    private const string FixtureRecords = "simcore/vehicles/fixtures/decision";
    private const string DefaultRecord = "simcore/vehicles/selection/decision.json";
    private const string BepuPinFile = "simcore/vehicles/engines/bepu.json";
    private const string VehicleConfigFile = "simcore/vehicles/config/default.json";
    private const string SelectionConfigFile = "simcore/vehicles/selection.json";

    /// <summary>A committed Bepu stream the stream-changed row re-records, here by the fixture's stream of the same scenario.</summary>
    private const string ChangedStream = "simcore/vehicles/streams/bepu/flat-accel-30hz.mmrs";

    /// <summary>The bytes the changed stream takes: a valid stream of another engine, so its trailer checksum differs.</summary>
    private const string ReplacementStream = "simcore/vehicles/streams/fixture/flat-accel-30hz.mmrs";

    /// <summary>A stream path no slice commits, which the stream-added row adds.</summary>
    private const string AddedStream = "simcore/vehicles/streams/bepu/added-stream.mmrs";

    /// <summary>A committed Bepu stream the stream-removed row removes.</summary>
    private const string RemovedStream = "simcore/vehicles/streams/bepu/thin-wall.mmrs";

    /// <summary>The fixture record with the outcome BitExact in every mode and no provisional flag.</summary>
    private const string BitExactCase = "one-qualified";

    /// <summary>The fixture record with the outcome NonExact, which carries the provisional flag.</summary>
    private const string NonExactCase = "nonexact-bepu";

    /// <summary>FR-027's exact provisional condition.</summary>
    private const string ProvisionalCondition =
        "vehicle correction distances under the 014 network profiles (harness/profiles/*.json) are not measured against stated bounds";

    private const string CurrentVerdict = "decision record: current\n";
    private const string StaleVerdict = "decision record: stale\n";
    private const string NoRecordVerdict = "decision record: none\n";
    private const string NoRecordPlan = """{"gate":"NoRecord","legs":[],"provisional":false}""";

    /// <summary>A value on one side only: a null engine fingerprint, or a stream added or removed.</summary>
    private const string Absent = "none";

    /// <summary>The vehicle rules revision the seam row recomputes: one more than the committed constant.</summary>
    private const uint NextRulesRevision = SimCoreVersion.VehicleRulesRevision + 1u;

    private const string PinFileChange = "engine pin file";
    private const string IdentityInputChange = "engine identity input file";
    private const string RulesRevisionChange = "vehicle rules revision";
    private const string VehicleConfigChange = "vehicle config block";
    private const string SelectionConfigChange = "selection configuration";
    private const string StreamChangedChange = "committed stream changed";
    private const string StreamAddedChange = "stream added";
    private const string StreamRemovedChange = "stream removed";

    private const string MissingRecord = "missing";
    private const string NotJson = "not JSON";
    private const string NoFingerprint = "no fingerprint";
    private const string UnknownFormatVersion = "formatVersion 2";
    private const string ModeTwice = "a mode twice";
    private const string NonExactWithoutTheFlag = "a NonExact mode without the provisional flag";

    /// <summary>Where a named record that is not at the default path goes, under the copy.</summary>
    private const string NamedRecord = "records/named-record.json";

    /// <summary>A named record that the copy does not hold.</summary>
    private const string MissingNamedRecord = "records/missing-record.json";

    private static readonly string[] CheckStaleCommand = ["vehicles", "decision", "check-stale"];
    private static readonly string[] GatePlanCommand = ["vehicles", "decision", "gate-plan"];

    private static readonly IReadOnlyDictionary<string, string?> NoEnvironment = new Dictionary<string, string?>(StringComparer.Ordinal);

    /// <summary>The record as the copy holds it: two-space indentation, LF, strings with only the escapes JSON requires.</summary>
    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Rows <c>(change, the input it names)</c>: each input the fingerprint covers (contracts/decision-record.md#staleness-check),
    /// changed one at a time. An engine pin file (Bepu's <c>adapterRevision</c> raised by one) and an engine identity
    /// input file (a line feed appended to Bepu's first <c>identityInputs</c> file) both change <c>engine bepu</c>; the
    /// vehicle rules revision goes through the seam; the vehicle config block (<c>vehicles.brakeDeceleration</c> raised
    /// by one); the selection configuration (<c>acceleration.maxTiltDeg</c> raised by one); a committed stream
    /// re-recorded, one added and one removed.
    /// </summary>
    public static TheoryData<string, string> Changes => new()
    {
        { PinFileChange, "engine bepu" },
        { IdentityInputChange, "engine bepu" },
        { RulesRevisionChange, "vehicleRulesRevision" },
        { VehicleConfigChange, "vehicleConfig" },
        { SelectionConfigChange, "selectionConfig" },
        { StreamChangedChange, "stream " + ChangedStream },
        { StreamAddedChange, "stream " + AddedStream },
        { StreamRemovedChange, "stream " + RemovedStream },
    };

    /// <summary>Rows: whether <c>--record</c> names the record, or the command reads the default path.</summary>
    public static TheoryData<bool> RecordOptions => new() { true, false };

    /// <summary>Rows: whether the provisional record is stale (its vehicle config block changed) or current.</summary>
    public static TheoryData<bool> ProvisionalStates => new() { false, true };

    /// <summary>
    /// Rows <c>(defect, named)</c>: a record named with <c>--record</c> that does not exist, and a record that does not
    /// parse (a truncated record), has no <c>fingerprint</c>, has <c>formatVersion</c> 2, holds a mode's outcome twice and
    /// none for another, or has a NonExact mode with <c>provisional</c> null, each at the default path and named. A named record's row also holds a current record at the default path, which the command must not
    /// fall back to.
    /// </summary>
    public static TheoryData<string, bool> InvalidRecords => new()
    {
        { MissingRecord, true },
        { NotJson, false },
        { NotJson, true },
        { NoFingerprint, false },
        { NoFingerprint, true },
        { UnknownFormatVersion, false },
        { UnknownFormatVersion, true },
        { ModeTwice, false },
        { ModeTwice, true },
        { NonExactWithoutTheFlag, false },
        { NonExactWithoutTheFlag, true },
    };

    /// <summary>
    /// Rows <c>(input, the exact problem or null)</c>: a repository input <c>InputFingerprint.Compute</c> cannot read or
    /// validate, by its repository path, with the problem its refusal names when the text is the fingerprint's own; a
    /// configuration's problem is its validator's, so only the prefix naming the file is checked.
    /// </summary>
    public static TheoryData<string, string?> UnreadableInputs => new()
    {
        { SelectionConfigFile, null },
        { VehicleConfigFile, null },
        { RemovedStream, "the file is shorter than its 8-byte trailer" },
    };

    /// <summary>
    /// US3 scenario 8 (FR-028). Given a temporary repository copy holding a current fixture record, When one input the
    /// record fingerprints changes (the row's) and <c>simcore vehicles decision check-stale --record &lt;copy&gt;</c> runs
    /// in the copy (the rules revision through <c>VehiclesCommand.CheckStale</c>'s recomputation seam), Then stdout is
    /// exactly <c>stale: &lt;input&gt;: record &lt;old&gt;, repository &lt;new&gt;</c> for that input alone, with the
    /// record's value and the recomputed one, then <c>decision record: stale</c>, and it exits 1.
    /// </summary>
    [Theory]
    [MemberData(nameof(Changes))]
    public void EachChangedInputIsNamed(string change, string input)
    {
        using var copy = RepositoryCopy();
        var committed = InputFingerprint.Compute(copy.Path);
        var record = WriteRecord(copy, BitExactCase, copy.Combine(Split(DefaultRecord)));

        var repository = Change(copy, change);

        var stale = StaleInputs(committed, repository);
        Assert.True(
            stale.Count == 1 && string.Equals(stale[0].Input, input, StringComparison.Ordinal),
            $"the {change} change should change exactly {input}; it changes {string.Join(", ", stale.Select(s => s.Input))}");
        var (exit, stdout, stderr) = string.Equals(change, RulesRevisionChange, StringComparison.Ordinal)
            ? CheckStaleThroughSeam(record, copy.Path, root => WithRulesRevision(InputFingerprint.Compute(root), NextRulesRevision))
            : RunInCopy(copy, [.. CheckStaleCommand, "--record", record]);

        Assert.True(exit == 1, $"check-stale after the {change} change exited {exit}, expected 1; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal($"{stale[0].Line}\n{StaleVerdict}", stdout);
    }

    /// <summary>
    /// US3 scenario 8's "names each input that changed" and FR-028 ("The check MUST name each input that changed"), with
    /// contracts/decision-record.md#staleness-check's order: "the engines in the record's order (then any engine only the
    /// repository names), the revision, the two configurations, then the streams in ordinal path order". Given a
    /// repository copy holding a current BitExact fixture record, When six of its inputs change at once, applied in an order
    /// unlike the fingerprint's (a stream removed, the selection configuration, Bepu's pin file, a committed stream
    /// re-recorded, the vehicle config block, a stream added), and <c>check-stale --record</c> runs in the copy, Then it
    /// exits 1 and stdout names exactly those six inputs, one <c>stale:</c> line each with the record's and the repository's
    /// values (<c>none</c> for the added stream's record and the removed stream's repository), in the order
    /// <c>engine bepu</c>, <c>vehicleConfig</c>, <c>selectionConfig</c>, then the three streams in ordinal path order, and
    /// then <c>decision record: stale</c>; and When the same record is checked through the recomputation seam with the
    /// next vehicle rules revision as well, Then the <c>vehicleRulesRevision</c> line comes between <c>engine bepu</c> and
    /// <c>vehicleConfig</c>.
    /// </summary>
    [Fact]
    public void EveryChangedInputIsNamedInTheFingerprintsOrder()
    {
        using var copy = RepositoryCopy();
        var committed = InputFingerprint.Compute(copy.Path);
        var record = WriteRecord(copy, BitExactCase, copy.Combine(Split(DefaultRecord)));
        var repository = committed;
        foreach (var change in new[] { StreamRemovedChange, SelectionConfigChange, PinFileChange, StreamChangedChange, VehicleConfigChange, StreamAddedChange })
        {
            repository = Change(copy, change);
        }

        string[] expected =
        [
            "engine bepu",
            "vehicleConfig",
            "selectionConfig",
            "stream " + AddedStream,
            "stream " + ChangedStream,
            "stream " + RemovedStream,
        ];
        var stale = StaleInputs(committed, repository);
        Assert.Equal(expected, stale.Select(s => s.Input).ToArray());

        var (exit, stdout, stderr) = RunInCopy(copy, [.. CheckStaleCommand, "--record", record]);

        Assert.True(exit == 1, $"check-stale after six changes exited {exit}, expected 1; stdout: {stdout}; stderr: {stderr}");
        var lines = stdout.Split('\n');
        Assert.Equal(expected.Length + 2, lines.Length);
        Assert.Equal(StaleVerdict, lines[^2] + "\n" + lines[^1]);
        var named = lines[..^2].Select(StaleLineParts).ToArray();
        Assert.Equal(expected, named.Select(parts => parts.Input).ToArray());
        Assert.Equal(Absent, named.Single(parts => parts.Input == "stream " + AddedStream).Recorded);
        Assert.Equal(Absent, named.Single(parts => parts.Input == "stream " + RemovedStream).Repository);
        Assert.All(named, parts => Assert.NotEqual(parts.Recorded, parts.Repository));
        Assert.Equal(string.Concat(stale.Select(s => s.Line + "\n")) + StaleVerdict, stdout);

        var (seamExit, seamStdout, seamStderr) = CheckStaleThroughSeam(record, copy.Path, root => WithRulesRevision(InputFingerprint.Compute(root), NextRulesRevision));

        Assert.True(seamExit == 1, $"check-stale through the seam exited {seamExit}, expected 1; stdout: {seamStdout}; stderr: {seamStderr}");
        var seamLines = seamStdout.Split('\n');
        Assert.Equal(
            [expected[0], "vehicleRulesRevision", .. expected[1..]],
            seamLines[..^2].Select(line => StaleLineParts(line).Input).ToArray());
        Assert.Equal(
            $"stale: vehicleRulesRevision: record {SimCoreVersion.VehicleRulesRevision.ToString(CultureInfo.InvariantCulture)}, repository {NextRulesRevision.ToString(CultureInfo.InvariantCulture)}",
            seamLines[1]);
        Assert.Equal(StaleVerdict, seamLines[^2] + "\n" + seamLines[^1]);
    }

    /// <summary>
    /// contracts/decision-record.md#staleness-check's order and values for every kind of input at once, on fingerprints no
    /// repository gives: Given a record fingerprint whose engines come in a non-alphabetical order (Rapier, Bepu with a
    /// null fingerprint, Jolt), and a repository fingerprint that differs in every member (two engines changed, Jolt the
    /// same, an engine only the repository names, the revision, both configurations, one stream changed, one added and one
    /// removed, one the same, each list out of ordinal order), When <c>StalenessCheck.Compare</c> compares them, Then it
    /// names exactly the differing inputs, the engines in the record's order and then the repository-only engine, the
    /// revision, the two configurations, then the streams in ordinal path order, each with its <c>stale:</c> line and
    /// <c>none</c> for a null fingerprint or a side that lacks the input.
    /// </summary>
    [Fact]
    public void CompareNamesEveryDifferingInputInTheFingerprintsOrder()
    {
        var record = new InputFingerprint(
            [new EngineFingerprint("rapier", "aaaa000000000001"), new EngineFingerprint("bepu", null), new EngineFingerprint("jolt", "1111000000000000")],
            1u,
            "0000000000000001",
            "0000000000000011",
            [
                new StreamChecksum("simcore/vehicles/streams/fixture/z.mmrs", "c100000000000001"),
                new StreamChecksum("simcore/vehicles/streams/bepu/y.mmrs", "c200000000000002"),
                new StreamChecksum("simcore/vehicles/streams/fixture/x.mmrs", "c300000000000003"),
            ]);
        var repository = new InputFingerprint(
            [
                new EngineFingerprint("bepu", "bbbb000000000002"),
                new EngineFingerprint("jolt", "1111000000000000"),
                new EngineFingerprint("rapier", "cccc000000000003"),
                new EngineFingerprint("fixture", "dddd000000000004"),
            ],
            2u,
            "0000000000000002",
            "0000000000000022",
            [
                new StreamChecksum("simcore/vehicles/streams/fixture/x.mmrs", "c300000000000003"),
                new StreamChecksum("simcore/vehicles/streams/bepu/y.mmrs", "c2000000000000ff"),
                new StreamChecksum("simcore/vehicles/streams/bepu/w.mmrs", "c400000000000004"),
            ]);

        var stale = StalenessCheck.Compare(record, repository);

        Assert.Equal(
            [
                "stale: engine rapier: record aaaa000000000001, repository cccc000000000003",
                "stale: engine bepu: record none, repository bbbb000000000002",
                "stale: engine fixture: record none, repository dddd000000000004",
                "stale: vehicleRulesRevision: record 1, repository 2",
                "stale: vehicleConfig: record 0000000000000001, repository 0000000000000002",
                "stale: selectionConfig: record 0000000000000011, repository 0000000000000022",
                "stale: stream simcore/vehicles/streams/bepu/w.mmrs: record none, repository c400000000000004",
                "stale: stream simcore/vehicles/streams/bepu/y.mmrs: record c200000000000002, repository c2000000000000ff",
                "stale: stream simcore/vehicles/streams/fixture/z.mmrs: record c100000000000001, repository none",
            ],
            stale.Select(input => input.Line).ToArray());
        Assert.Equal(
            ["engine rapier", "engine bepu", "engine fixture", "vehicleRulesRevision", "vehicleConfig", "selectionConfig",
                "stream simcore/vehicles/streams/bepu/w.mmrs", "stream simcore/vehicles/streams/bepu/y.mmrs", "stream simcore/vehicles/streams/fixture/z.mmrs"],
            stale.Select(input => input.Input).ToArray());
    }

    /// <summary>
    /// FR-028, the current case (contracts/decision-record.md#staleness-check: <c>decision record: current</c>, exit 0).
    /// Given a repository copy holding a BitExact fixture record whose fingerprint is the copy's, When
    /// <c>check-stale</c> runs in the copy with <c>--record</c> naming it, or with no <c>--record</c> so that it reads the
    /// default path, Then stdout is exactly <c>decision record: current</c> (no <c>stale:</c> line and no
    /// <c>provisional:</c> line, the record carrying no flag) and it exits 0.
    /// </summary>
    [Theory]
    [MemberData(nameof(RecordOptions))]
    public void AnUnchangedRepositoryIsCurrent(bool named)
    {
        using var copy = RepositoryCopy();
        var record = WriteRecord(copy, BitExactCase, copy.Combine(Split(DefaultRecord)));
        Assert.Null(FixtureRecord(BitExactCase)["provisional"]);

        var (exit, stdout, stderr) = named ? RunInCopy(copy, [.. CheckStaleCommand, "--record", record]) : RunInCopy(copy, CheckStaleCommand);

        Assert.True(exit == 0, $"check-stale on an unchanged copy (named: {named}) exited {exit}, expected 0; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(CurrentVerdict, stdout);
    }

    /// <summary>
    /// US3 scenario 8's last sentence (FR-028: "It MUST print the record's provisional flag when the flag is set";
    /// contracts/decision-record.md: "<c>provisional: &lt;condition&gt;</c> first when the record carries the flag").
    /// Given a repository copy holding the NonExact fixture record, whose <c>provisional.condition</c> is FR-027's exact
    /// condition, current or with its vehicle config block changed, When <c>check-stale --record</c> runs in the copy,
    /// Then the first line is <c>provisional: &lt;condition&gt;</c>, followed by exactly
    /// <c>decision record: current</c> (exit 0), or by the <c>vehicleConfig</c> stale line and
    /// <c>decision record: stale</c> (exit 1).
    /// </summary>
    [Theory]
    [MemberData(nameof(ProvisionalStates))]
    public void TheProvisionalFlagIsPrintedFirst(bool stale)
    {
        using var copy = RepositoryCopy();
        var committed = InputFingerprint.Compute(copy.Path);
        var record = WriteRecord(copy, NonExactCase, copy.Combine(Split(DefaultRecord)));
        var provisional = FixtureRecord(NonExactCase)["provisional"];
        Assert.True((bool?)provisional?["flag"] == true, $"{NonExactCase}.expected.json should carry the provisional flag");
        Assert.Equal(ProvisionalCondition, (string?)provisional?["condition"]);
        var expected = new StringBuilder("provisional: ").Append(ProvisionalCondition).Append('\n');
        if (stale)
        {
            foreach (var input in StaleInputs(committed, Change(copy, VehicleConfigChange)))
            {
                expected.Append(input.Line).Append('\n');
            }

            expected.Append(StaleVerdict);
        }
        else
        {
            expected.Append(CurrentVerdict);
        }

        var (exit, stdout, stderr) = RunInCopy(copy, [.. CheckStaleCommand, "--record", record]);

        Assert.True(exit == (stale ? 1 : 0), $"check-stale on the provisional record (stale: {stale}) exited {exit}; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(expected.ToString(), stdout);
    }

    /// <summary>
    /// contracts/decision-record.md#staleness-check: "With no <c>--record</c> and no file at the default path, it prints
    /// <c>decision record: none</c> and exits 0", and #gate-plan: "With no committed record it prints
    /// <c>{"gate":"NoRecord","legs":[],"provisional":false}</c>" (plan.md's pre-implementation decision, option a). Given a
    /// repository copy with no <c>simcore/vehicles/selection/decision.json</c>, When <c>check-stale</c> runs in it with no
    /// <c>--record</c>, Then stdout is exactly <c>decision record: none</c> and it exits 0; and When <c>gate-plan</c> runs
    /// in the same copy, Then stdout is exactly that one JSON line and it exits 0.
    /// </summary>
    [Fact]
    public void NoRecordAtTheDefaultPathIsNotStale()
    {
        using var copy = RepositoryCopy();
        Assert.False(File.Exists(copy.Combine(Split(DefaultRecord))), "the copy should hold no record at the default path");

        var (exit, stdout, stderr) = RunInCopy(copy, CheckStaleCommand);

        Assert.True(exit == 0, $"check-stale with no record exited {exit}, expected 0; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(NoRecordVerdict, stdout);

        var (planExit, planStdout, planStderr) = RunInCopy(copy, GatePlanCommand);

        Assert.True(planExit == 0, $"gate-plan with no record exited {planExit}, expected 0; stdout: {planStdout}; stderr: {planStderr}");
        Assert.Equal(NoRecordPlan + "\n", planStdout);
    }

    /// <summary>
    /// contracts/decision-record.md#staleness-check: "A record named with <c>--record</c> that does not exist, or any
    /// record that fails to parse or validate, exits 2." Given a repository copy and the row's record (a named record
    /// that does not exist, or one that is truncated, has no <c>fingerprint</c>, has <c>formatVersion</c> 2, holds
    /// <c>interp-prebuilt</c>'s outcome twice and none for <c>interp-relinked</c>, or has Bepu NonExact in <c>aot</c> with
    /// <c>provisional</c> null, at the default path or named, a named row's copy also holding a current record at the
    /// default path), When
    /// <c>check-stale</c> runs in the copy, Then it exits 2, prints no <c>decision record:</c> verdict and no
    /// <c>stale:</c> line, and its output names the record's file; for the two outcome rows, stderr holds exactly
    /// <c>vehicles decision check-stale: &lt;file&gt;: &lt;problem&gt;</c> naming the member at fault. And
    /// (contracts/decision-record.md#gate-plan: "A record named with <c>--record</c> that does not exist, or a record that
    /// fails to parse or validate, exits 2 as <c>check-stale</c> does") When <c>gate-plan</c> runs in the same copy on the
    /// same record, Then it exits 2 with nothing on stdout, so no plan line and in particular no <c>NoRecord</c> plan that
    /// would let CI skip the vehicle gate, and stderr holds a <c>vehicles decision gate-plan: </c> line naming the record's
    /// file, for the two outcome rows exactly <c>vehicles decision gate-plan: &lt;file&gt;: &lt;problem&gt;</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(InvalidRecords))]
    public void ANamedMissingOrAnInvalidRecordExitsTwo(string defect, bool named)
    {
        using var copy = RepositoryCopy();
        string path;
        if (named)
        {
            WriteRecord(copy, BitExactCase, copy.Combine(Split(DefaultRecord)));
            path = copy.Combine(Split(string.Equals(defect, MissingRecord, StringComparison.Ordinal) ? MissingNamedRecord : NamedRecord));
        }
        else
        {
            path = copy.Combine(Split(DefaultRecord));
        }

        string? problem = null;
        switch (defect)
        {
            case MissingRecord:
                Assert.False(File.Exists(path), $"{path} should not exist");
                break;
            case NotJson:
                var text = RecordText(copy, BitExactCase, edit: null);
                WriteFile(path, text[..(text.Length / 2)]);
                break;
            case NoFingerprint:
                WriteRecord(copy, BitExactCase, path, record => Assert.True(record.Remove("fingerprint"), "the record should have a fingerprint to remove"));
                break;
            case UnknownFormatVersion:
                WriteRecord(copy, BitExactCase, path, record => record["formatVersion"] = 2);
                break;
            case ModeTwice:
                WriteRecord(copy, BitExactCase, path, record =>
                {
                    var outcomes = record["outcomes"]!.AsArray();
                    outcomes[1] = outcomes[0]!.DeepClone();
                });
                problem = "outcomes: modes are interp-prebuilt, interp-prebuilt, aot; must be interp-prebuilt, interp-relinked, aot, each once, in that order";
                break;
            case NonExactWithoutTheFlag:
                WriteRecord(copy, BitExactCase, path, record =>
                {
                    Assert.Null(record["provisional"]);
                    record["outcomes"]!.AsArray()[2] = new JsonObject { ["mode"] = "aot", ["outcome"] = "NonExact", ["winner"] = "bepu" };
                });
                problem = "provisional.flag: is missing (provisional is null); must be true, since aot is NonExact";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(defect), defect, "not a defect of this test");
        }

        var (exit, stdout, stderr) = named ? RunInCopy(copy, [.. CheckStaleCommand, "--record", path]) : RunInCopy(copy, CheckStaleCommand);
        var (planExit, planStdout, planStderr) = named ? RunInCopy(copy, [.. GatePlanCommand, "--record", path]) : RunInCopy(copy, GatePlanCommand);

        Assert.True(exit == 2, $"check-stale on a record that is {defect} (named: {named}) exited {exit}, expected 2; stdout: {stdout}; stderr: {stderr}");
        Assert.DoesNotContain("decision record:", stdout, StringComparison.Ordinal);
        Assert.DoesNotContain("stale:", stdout, StringComparison.Ordinal);
        Assert.Contains(Path.GetFileName(path), stdout + stderr, StringComparison.Ordinal);
        if (problem is not null)
        {
            Assert.Contains($"vehicles decision check-stale: {path}: {problem}\n", stderr, StringComparison.Ordinal);
        }

        // gate-plan refuses the same record as check-stale does, and never falls back to NoRecord or to the default record
        // (contracts/decision-record.md#gate-plan).
        Assert.True(planExit == 2, $"gate-plan on a record that is {defect} (named: {named}) exited {planExit}, expected 2; stdout: {planStdout}; stderr: {planStderr}");
        Assert.Equal(string.Empty, planStdout);
        Assert.True(
            planStderr.Split('\n').Any(line => line.StartsWith("vehicles decision gate-plan: ", StringComparison.Ordinal) && line.Contains(Path.GetFileName(path), StringComparison.Ordinal)),
            $"gate-plan's stderr should hold a \"vehicles decision gate-plan: \" line naming {Path.GetFileName(path)}; it is: {planStderr}");
        if (problem is not null)
        {
            Assert.Contains($"vehicles decision gate-plan: {path}: {problem}\n", planStderr, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// contracts/decision-record.md#staleness-check: "Once a record is read, a repository input the fingerprint cannot read
    /// or validate [...] also exits 2, with a <c>vehicles decision check-stale: </c> line on stderr naming the input [...]
    /// and nothing on stdout, so no <c>stale:</c> or <c>decision record:</c> line", and "<c>gate-plan</c> reads only the
    /// record and never recomputes the fingerprint"; contracts/vehicles-cli.md, the <c>check-stale</c> row's exit 2. Given a
    /// repository copy holding a current BitExact record at the default path, with the row's input then made unreadable
    /// for <c>InputFingerprint.Compute</c> (the selection configuration or the vehicle configuration cut in half, so that it
    /// is not JSON, or a committed stream cut to four bytes, shorter than its 8-byte trailer), When <c>check-stale</c> runs
    /// in the copy with no <c>--record</c>, as the plan job runs it, through the real <c>InputFingerprint.Compute</c>, Then
    /// it exits 2, stdout is empty, and stderr's one line besides log events is <c>vehicles decision check-stale:
    /// &lt;input&gt;: &lt;problem&gt;</c> naming the input (for the stream exactly <c>... the file is shorter than its
    /// 8-byte trailer</c>); and When <c>gate-plan</c> runs
    /// in the same copy, Then it exits 0 with the record's <c>BitExact</c> plan line, since it never reads the inputs.
    /// </summary>
    [Theory]
    [MemberData(nameof(UnreadableInputs))]
    public void ARepositoryInputTheFingerprintCannotReadExitsTwo(string input, string? problem)
    {
        using var copy = RepositoryCopy();
        WriteRecord(copy, BitExactCase, copy.Combine(Split(DefaultRecord)));
        var file = copy.Combine(Split(input));
        Assert.True(File.Exists(file), $"the copy should hold {input}");
        if (input.EndsWith(".mmrs", StringComparison.Ordinal))
        {
            File.WriteAllBytes(file, [1, 2, 3, 4]);
        }
        else
        {
            var text = File.ReadAllText(file, Utf8);
            WriteFile(file, text[..(text.Length / 2)]);
        }

        var (exit, stdout, stderr) = RunInCopy(copy, CheckStaleCommand);

        Assert.True(exit == 2, $"check-stale with {input} unreadable exited {exit}, expected 2; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(string.Empty, stdout);
        // stderr also carries the CLI's structured log events (one compact JSON object per line); the refusal is the one
        // other line.
        var prefix = $"vehicles decision check-stale: {input}: ";
        var refusals = stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(line => !line.StartsWith("{\"@t\":", StringComparison.Ordinal)).ToArray();
        Assert.True(
            refusals.Length == 1 && refusals[0].StartsWith(prefix, StringComparison.Ordinal) && refusals[0].Length > prefix.Length,
            $"check-stale's stderr should hold one refusal line starting \"{prefix}\" and naming the problem; it is: {stderr}");
        if (problem is not null)
        {
            Assert.Equal(prefix + problem, refusals[0]);
        }

        var (planExit, planStdout, planStderr) = RunInCopy(copy, GatePlanCommand);

        Assert.True(planExit == 0, $"gate-plan with {input} unreadable exited {planExit}, expected 0; stdout: {planStdout}; stderr: {planStderr}");
        Assert.StartsWith("{\"gate\":\"BitExact\",", planStdout, StringComparison.Ordinal);
    }

    /// <summary>
    /// Applies <paramref name="change"/> to the copy and returns the fingerprint the check recomputes:
    /// <c>InputFingerprint.Compute</c> of the changed copy, or, for the rules revision, the unchanged copy's with the
    /// next revision, as the seam gives it.
    /// </summary>
    private static InputFingerprint Change(TempDirectory copy, string change)
    {
        switch (change)
        {
            case PinFileChange:
                RaiseNumber(copy.Combine(Split(BepuPinFile)), "adapterRevision");
                break;
            case IdentityInputChange:
                File.AppendAllText(copy.Combine(Split(RepositoryCopies.IdentityInputs(copy.Combine(Split(BepuPinFile)))[0])), "\n", Utf8);
                break;
            case RulesRevisionChange:
                return WithRulesRevision(InputFingerprint.Compute(copy.Path), NextRulesRevision);
            case VehicleConfigChange:
                RaiseNumber(copy.Combine(Split(VehicleConfigFile)), "brakeDeceleration");
                break;
            case SelectionConfigChange:
                RaiseNumber(copy.Combine(Split(SelectionConfigFile)), "maxTiltDeg");
                break;
            case StreamChangedChange:
                File.Copy(copy.Combine(Split(ReplacementStream)), copy.Combine(Split(ChangedStream)), overwrite: true);
                break;
            case StreamAddedChange:
                var added = copy.Combine(Split(AddedStream));
                Assert.False(File.Exists(added), $"{AddedStream} should not be committed");
                File.Copy(copy.Combine(Split(ChangedStream)), added);
                break;
            case StreamRemovedChange:
                var removed = copy.Combine(Split(RemovedStream));
                Assert.True(File.Exists(removed), $"{RemovedStream} should be committed");
                File.Delete(removed);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(change), change, "not a change of this test");
        }

        return InputFingerprint.Compute(copy.Path);
    }

    /// <summary>
    /// The <c>stale:</c> lines the check prints for a record holding <paramref name="record"/> in a repository whose
    /// fingerprint is <paramref name="repository"/>, in the fingerprint's order, one per changed input.
    /// </summary>
    private static List<StaleInput> StaleInputs(InputFingerprint record, InputFingerprint repository)
    {
        var stale = new List<StaleInput>();
        var engines = record.Engines.Select(e => e.Engine).Concat(repository.Engines.Select(e => e.Engine)).Distinct(StringComparer.Ordinal);
        foreach (var engine in engines)
        {
            AddIfChanged(stale, "engine " + engine, EngineValue(record, engine), EngineValue(repository, engine));
        }

        AddIfChanged(
            stale,
            "vehicleRulesRevision",
            record.VehicleRulesRevision.ToString(CultureInfo.InvariantCulture),
            repository.VehicleRulesRevision.ToString(CultureInfo.InvariantCulture));
        AddIfChanged(stale, "vehicleConfig", record.VehicleConfig, repository.VehicleConfig);
        AddIfChanged(stale, "selectionConfig", record.SelectionConfig, repository.SelectionConfig);
        var paths = record.Streams.Select(s => s.Path).Concat(repository.Streams.Select(s => s.Path)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            AddIfChanged(stale, "stream " + path, StreamValue(record, path), StreamValue(repository, path));
        }

        return stale;
    }

    private static void AddIfChanged(List<StaleInput> stale, string input, string recorded, string recomputed)
    {
        if (!string.Equals(recorded, recomputed, StringComparison.Ordinal))
        {
            stale.Add(new StaleInput(input, $"stale: {input}: record {recorded}, repository {recomputed}"));
        }
    }

    private static string EngineValue(InputFingerprint fingerprint, string engine) =>
        fingerprint.Engines.FirstOrDefault(e => string.Equals(e.Engine, engine, StringComparison.Ordinal))?.Fingerprint ?? Absent;

    private static string StreamValue(InputFingerprint fingerprint, string path) =>
        fingerprint.Streams.FirstOrDefault(s => string.Equals(s.Path, path, StringComparison.Ordinal))?.Checksum ?? Absent;

    private static InputFingerprint WithRulesRevision(InputFingerprint fingerprint, uint revision) =>
        new(fingerprint.Engines, revision, fingerprint.VehicleConfig, fingerprint.SelectionConfig, fingerprint.Streams);

    /// <summary>Raises the one numeric member named <paramref name="member"/> in <paramref name="file"/> by one, leaving every other byte as it is.</summary>
    private static void RaiseNumber(string file, string member)
    {
        var text = File.ReadAllText(file, Utf8);
        var matches = NumberMember().Matches(text).Where(m => string.Equals(m.Groups["member"].Value, member, StringComparison.Ordinal)).ToArray();
        Assert.True(matches.Length == 1, $"{file} should hold exactly one numeric \"{member}\"; it holds {matches.Length}");
        var value = matches[0].Groups["value"];
        var raised = (decimal.Parse(value.Value, NumberStyles.Float, CultureInfo.InvariantCulture) + 1m).ToString(CultureInfo.InvariantCulture);
        WriteFile(file, string.Concat(text.AsSpan(0, value.Index), raised, text.AsSpan(value.Index + value.Length)));
    }

    /// <summary>
    /// A temporary repository copy (<see cref="RepositoryCopies.Create"/>): <c>simcore/vehicles/</c> and every committed
    /// pin file's <c>identityInputs</c>, each source opened read-only, with no record at the default path.
    /// </summary>
    private static TempDirectory RepositoryCopy() => RepositoryCopies.Create("decision-staleness");

    /// <summary>The committed fixture record <c>simcore/vehicles/fixtures/decision/&lt;case&gt;.expected.json</c>, read-only.</summary>
    private static JsonObject FixtureRecord(string fixtureCase) =>
        JsonNode.Parse(RepoPaths.ReadAllText(Split($"{FixtureRecords}/{fixtureCase}.expected.json")))!.AsObject();

    /// <summary>
    /// The fixture record's text with its <c>fingerprint</c> replaced, in place, by the copy's, then
    /// <paramref name="edit"/> applied.
    /// </summary>
    private static string RecordText(TempDirectory copy, string fixtureCase, Action<JsonObject>? edit)
    {
        var record = FixtureRecord(fixtureCase);
        record["fingerprint"] = JsonNode.Parse(InputFingerprint.Compute(copy.Path).ToJson());
        edit?.Invoke(record);
        return record.ToJsonString(Indented) + "\n";
    }

    /// <summary>Writes <see cref="RecordText"/> to <paramref name="path"/> and returns the path.</summary>
    private static string WriteRecord(TempDirectory copy, string fixtureCase, string path, Action<JsonObject>? edit = null)
    {
        WriteFile(path, RecordText(copy, fixtureCase, edit));
        return path;
    }

    private static void WriteFile(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, Utf8);
    }

    /// <summary><c>simcore &lt;args&gt;</c> in a fresh child process whose working directory is the copy.</summary>
    private static (int Exit, string Stdout, string Stderr) RunInCopy(TempDirectory copy, string[] args) =>
        SimcoreCli.RunInFreshProcess(copy.Path, NoEnvironment, args);

    /// <summary><c>check-stale</c> through <c>VehiclesCommand.CheckStale</c>, the recomputation seam, in process.</summary>
    private static (int Exit, string Stdout, string Stderr) CheckStaleThroughSeam(string record, string repositoryRoot, Func<string, InputFingerprint> recompute)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = VehiclesCommand.CheckStale(record, repositoryRoot, recompute, stdout, stderr, Logger.None);
        return (exit, stdout.ToString(), stderr.ToString());
    }

    private static string[] Split(string relative) => relative.Split('/');

    /// <summary>A <c>stale: &lt;input&gt;: record &lt;old&gt;, repository &lt;new&gt;</c> line's three parts; fails on any other line.</summary>
    private static (string Input, string Recorded, string Repository) StaleLineParts(string line)
    {
        var match = StaleLine().Match(line);
        Assert.True(match.Success, $"\"{line}\" is not a stale: <input>: record <old>, repository <new> line");
        return (match.Groups["input"].Value, match.Groups["old"].Value, match.Groups["new"].Value);
    }

    /// <summary>A <c>stale:</c> line: the input, the record's value and the repository's.</summary>
    [GeneratedRegex(@"^stale: (?<input>[^:]+): record (?<old>\S+), repository (?<new>\S+)$", RegexOptions.CultureInvariant)]
    private static partial Regex StaleLine();

    /// <summary>A numeric JSON member: its name and its value's text.</summary>
    [GeneratedRegex(@"""(?<member>[A-Za-z]+)""\s*:\s*(?<value>-?[0-9]+(?:\.[0-9]+)?)", RegexOptions.CultureInvariant)]
    private static partial Regex NumberMember();

    /// <summary>A changed input: its name and the <c>stale:</c> line the check prints for it.</summary>
    private sealed record StaleInput(string Input, string Line);
}
