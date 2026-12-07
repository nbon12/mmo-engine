using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Fixture;
using MmoEngine.SimCore.Vehicles.Selection.Config;
using MmoEngine.SimCore.Vehicles.Selection.License;
using MmoEngine.SimCore.Vehicles.Selection.Orchestration;
using MmoEngine.SimCore.Vehicles.Selection.Report;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Server.Checks;

namespace MmoEngine.SimCore.Vehicles.Tests.Selection;

/// <summary>
/// The selection run over fixture inputs (specs/016-vehicle-physics-selection/contracts/selection-report.md, "How the
/// report is produced", "Build outcome files" and #statuses; contracts/vehicles-cli.md#vehicles-select-run; FR-021,
/// FR-037; tasks.md T088, T095). US2 scenario 8: "Given a candidate whose server or browser build fails, or does not
/// finish within its 15-minute bound (FR-021), When the selection runs, Then that candidate is NotBuilt (<c>BuildFailed</c>
/// or <c>BuildTimedOut</c>). The reason gives the failing step, or the timeout, and the last 50 lines of its output, and
/// every other candidate is still evaluated." US2 scenario 10: "Given a fixture license input in which a candidate's added
/// components include a transitive dependency licensed GPL-3.0-only, When the selection runs, Then that candidate is
/// LicenseBlocked (<c>LicenseNotAllowed</c>) in every build mode. The reason names the component and its license
/// expression. The other candidates are still evaluated, and the run exits 0." US2 scenario 11: "Given a fixture input
/// for each row of FR-037's status table, When the selection runs on it, Then the candidate ends that build mode with
/// that row's status and reason code. [...] The selection run exits 0 whenever every candidate has a status in every
/// mode." With the selection halves of US2 scenarios 4, 7 and 12 and of the US2 Independent Test.
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contracts and <c>SelectionRunServerPhaseTests</c>, settled here (tasks.md T088,
/// T094, T095), in <c>MmoEngine.SimCore.Vehicles.Selection.Orchestration</c> unless named otherwise:
/// </para>
/// <list type="bullet">
/// <item><c>SelectionRunOptions</c> gains init-only <c>EnginesDirectory</c> (<c>--engines</c>), <c>PublishDirectory</c>
/// (<c>--publish</c>), <c>StatusInputs</c> (<c>--status-inputs</c>; null runs no status input, so 015-style and
/// server-side runs are unchanged; the command passes <c>simcore/vehicles/fixtures/statuses</c> by default),
/// <c>ReportPath</c> (<c>--out</c>; null writes no report and validates nothing, so the run exits 0 whenever every
/// candidate has a status in every mode; given a path, the run writes the report there, validates it with
/// <c>SelectionReportValidator</c>, prints its <c>path: problem</c> lines on stdout and exits 1 when it fails, the report
/// left in place) and <c>AgreementRunner</c>, an <c>IAgreementRunner</c>, the agreement phase's seam.
/// <c>InProcessAgreementRunner</c>, with a parameterless constructor, is the in-process runner T095 builds (each required
/// build's records and windows from <c>StreamRunner.Run</c> and <c>RunWindow</c>, the manifest's <c>injectedFault</c> step
/// passed as <c>perturbStep</c>); these tests always name it, so tasks.md T162's production runner never reaches them.</item>
/// <item><c>SelectionRunResult</c> gains <c>Report</c>, the report the run made (<c>SelectionReport</c>, in
/// <c>MmoEngine.SimCore.Vehicles.Selection.Report</c>), whether or not it was written; its <c>ToJson()</c> is the report as
/// contracts/selection-report.md gives it, which is what these tests read. <c>InputFingerprint.Compute(string
/// repositoryRoot)</c> (same namespace) returns the inputs of contracts/decision-record.md#staleness-check, whose
/// <c>ToJson()</c> is the report's <c>fingerprint</c> member.</item>
/// <item>A status input's children carry its name as <c>ChildProcessRequest.Candidate</c>, and an input is named by its
/// fault-table code (<c>simcore/vehicles/fixtures/fault-table.json</c>), which is how the run knows a model-fault input's
/// <c>--fault</c>; the <c>TakesLock</c> input, which the table has no code for and the run skips, is the one exception.
/// Each input holds its <c>expected.json</c>, <c>{"statuses": [{"mode", "status", "reasons": [{"code", "details"}]}]}</c>
/// with one status per mode in mode order, the string <c>@fixture-identity</c> standing for the fixture's identity line.
/// An input's row of FR-037's table is the first reason of the first mode its <c>expected.json</c> does not give as
/// Qualified, or the table's last row, "None of the above" (Qualified), for an input it gives as Qualified in every mode
/// (the folder's <c>none</c> input, the fixture with no fault, which <c>StatusTableTests</c> also reads).</item>
/// <item>Outcome files: <c>&lt;engines&gt;/&lt;engine&gt;/outcomes.json</c> is a JSON array of outcome entries, one per
/// native build, and <c>&lt;publish&gt;/&lt;Host&gt;/&lt;mode&gt;/outcome.json</c> one entry, the shape of
/// contracts/selection-report.md#build-outcome-files; the fixture's host is <c>Fixture</c> (<c>publish-host.sh</c>'s host
/// names), a host entry's <c>build</c> is <c>browser-host &lt;mode&gt;</c> (the decision record example's
/// <c>browser-host aot</c>) and a native one's its build's name (<c>server</c>). A reason names a build by its entry's
/// <c>build</c>, as <c>StatusTableTests</c>' <c>BuildOutcome.Build</c> does. The run reads
/// <c>&lt;engines&gt;/&lt;engine&gt;/outcomes.json</c> for any candidate's engine whose file exists (the fixture, managed, has
/// none in production; this class writes one to exercise the native <c>server</c> comparison). A report <c>builds[]</c>
/// entry is <c>{target, mode, outcome, seconds}</c>, its target and mode from the file's place and <c>mode</c> null for a
/// native build.</item>
/// </list>
/// <para>
/// Most tests read one shared run (<see cref="SelectionRunInputRun"/>): the default candidates (<c>bepu</c>, <c>jolt</c>,
/// <c>rapier</c>, <c>fixture</c>, <c>fixture-perturbed</c>), every phase, <c>--status-inputs</c> the committed folder, a
/// report path, so the run writes and validates its report and exits as <c>vehicles select run</c> does, the in-process
/// agreement runner (this process carries Bepu's vector pin), the production child-process launcher, and outcome files
/// that this class writes with
/// the fingerprint <c>EngineIdentityFingerprint.Compute</c> gives at test time for <c>fixture</c>'s pin file, never a
/// committed value. Its launcher starts no server-checks, lock-test or allocation-evidence child for <c>bepu</c>,
/// <c>jolt</c> or <c>rapier</c> (each answers exit 2, so the first two phases are their <c>BuildNotRun</c> and the
/// allocation evidence is null with its reason): real engines' verdicts are evidence, never a test
/// assertion (tasks.md, test conventions), and Bepu's checks take minutes. The fixture's builds add no component beyond
/// the core's own, so its license phase gives no reason when <c>--publish</c> holds only the outcome files; only the
/// <c>license-gpl-transitive</c> input, whose files replace the scan's, is LicenseBlocked.
/// </para>
/// </remarks>
public sealed partial class SelectionRunInputTests : IClassFixture<SelectionRunInputRun>
{
    internal const string RunnerClass = "vehicles-tests";
    internal const string FixtureHost = "Fixture";
    internal const double ServerSeconds = 41.25;

    private const string OtherFingerprint = "0123456789abcdef";
    private const string FixtureIdentityToken = "@fixture-identity";
    private const string FlatAccel30Hz = "flat-accel-30hz";
    private const string LicenseInput = "license-gpl-transitive";
    private const string OtherIdentityInput = "other-identity-stream";
    private const string CoverageInput = "coverage-parked";
    private const string ResetCandidate = "fixture-reset";

    /// <summary>
    /// The seed of <c>CoverageCheck.Evaluate</c>'s first miss for the <c>coverage-parked</c> fault over seeds 1 to 50, the
    /// seed <c>VehicleStreamGeneratorTests.AMissNamesTheSeedAndTheCondition</c> asserts with the path condition.
    /// </summary>
    private const int CoverageFirstMissSeed = 1;

    /// <summary>FR-037's last row, "None of the above": Qualified, with no reason.</summary>
    private const string Qualified = "Qualified";

    /// <summary>The three build modes, in the report's order (FR-018).</summary>
    internal static readonly string[] Modes = ["interp-prebuilt", "interp-relinked", "aot"];

    /// <summary>The seconds of the fixture host's outcome file in each mode, in <see cref="Modes"/>' order.</summary>
    internal static readonly double[] HostSeconds = [71.5, 72.25, 98.75];

    /// <summary>Writes strings with only the escapes JSON requires.</summary>
    private static readonly JsonSerializerOptions Output = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The required builds of each mode, in order (FR-018; contracts/vehicles-cli.md#build-names).</summary>
    private static readonly Dictionary<string, string[]> RequiredBuilds = new(StringComparer.Ordinal)
    {
        ["interp-prebuilt"] = ["node-interp", "node-interp-nojit", "chromium-worker"],
        ["interp-relinked"] = ["node-interp-relinked", "node-interp-relinked-nojit", "chromium-worker-relinked"],
        ["aot"] = ["node-aot", "chromium-worker-aot"],
    };

    /// <summary>
    /// FR-037's rows, in the table's order: each reason code and the status it gives, then its last row, "None of the
    /// above", as <see cref="Qualified"/>.
    /// </summary>
    private static readonly Dictionary<string, string> RowStatus = new(StringComparer.Ordinal)
    {
        ["FitCheckFailed"] = "NotTested",
        ["BuildFailed"] = "NotBuilt",
        ["BuildTimedOut"] = "NotBuilt",
        ["ModeNotProduced"] = "NotBuilt",
        ["BuildNotRun"] = "NotBuilt",
        ["LicenseNotAllowed"] = "LicenseBlocked",
        ["BehaviorCheckFailed"] = "Failed",
        ["ServerNotReproducible"] = "Failed",
        ["ResetNotEquivalent"] = "Failed",
        ["RejectionNotNeutral"] = "Failed",
        ["TakesLock"] = "Failed",
        ["StepFaulted"] = "Failed",
        ["StreamNotComparable"] = "Failed",
        ["CoverageNotMet"] = "Failed",
        ["RecordDiverged"] = "Diverged",
        ["ResetDiverged"] = "Diverged",
        [Qualified] = Qualified,
    };

    /// <summary>
    /// The rows whose input the run skips (contracts/selection-report.md#how-the-report-is-produced): <c>FitCheckFailed</c>,
    /// Rapier's own phase 1, and <c>TakesLock</c>, which no analyzed fixture can cause.
    /// </summary>
    private static readonly string[] SkippedRows = ["FitCheckFailed", "TakesLock"];

    /// <summary>
    /// The lines of <c>build-failed</c>'s <c>interp-prebuilt</c> outcome that the report cannot hold as written, each with
    /// what it reads in the report (contracts/selection-report.md#build-outcome-files and What <c>validate-report</c>
    /// checks: no absolute path and no clock time in any string): a compiler line whose path is no folder the run names,
    /// and MSBuild's elapsed time.
    /// </summary>
    private static readonly Dictionary<string, string> ReportedLines = new(StringComparer.Ordinal)
    {
        ["/build/agent-7/src/MmoEngine.SimCore.Vehicles.Fixture.Host/Program.cs(3,1): error CS1002: ; expected"] = "<path>(3,1): error CS1002: ; expected",
        ["Time Elapsed 00:00:41.23"] = "Time Elapsed <time>",
    };

    /// <summary>The build rows, which hold in a build's own mode or modes, not necessarily all three.</summary>
    private static readonly string[] BuildRows = ["BuildFailed", "BuildTimedOut", "ModeNotProduced", "BuildNotRun"];

    /// <summary>The real candidates, in the report's order.</summary>
    private static readonly string[] RealCandidates = [EngineCatalog.Bepu, EngineCatalog.Jolt, EngineCatalog.Rapier];

    /// <summary>
    /// The validation problems a full run's report has until tasks.md T119 gives Rapier its fit check, which was exactly
    /// Rapier's missing <c>fitCheck</c> (the writer wrote it null until then, plan.md's T094 decision). T119 emptied this
    /// list, so <see cref="AssertExitedZero"/> holds every run that uses it to exit 0 with a report that validates.
    /// </summary>
    internal static readonly string[] ProblemsUntilT119 = [];

    private readonly SelectionRunInputRun _run;

    /// <summary>Takes the class's shared run, which runs once, on first use.</summary>
    public SelectionRunInputTests(SelectionRunInputRun run) => _run = run;

    /// <summary>The committed status inputs: <c>simcore/vehicles/fixtures/statuses/</c>.</summary>
    internal static string StatusInputsFolder => RepoPaths.Combine("simcore", "vehicles", "fixtures", "statuses");

    /// <summary>
    /// US2 scenario 11 and the Phase 4 Independent Test ("pass for every FR-037 row the status-inputs phase runs"), one row
    /// per FR-037 reason code the run evaluates through its status inputs: Given the committed folder's one input for the
    /// row (the input whose <c>expected.json</c> gives that code first), run on the fixture engine by the shared run through
    /// its phase runners (child-process server phases, the license phase and the in-process agreement runner), When the run
    /// ends, Then it ends as a run in which every candidate has a status in every mode ends (<see cref="AssertExitedZero"/>:
    /// its written report validates, apart from the one problem it has until tasks.md T119, and it exits 0 once that is
    /// gone); every candidate, fixture and status input of the report has a status in every mode; the input's
    /// <c>expected.json</c> gives the row's status with the row's code as the first reason (in every mode for the license,
    /// server-side and agreement rows; in at least one mode for a build row, which holds in its build's modes); and the
    /// report's <c>fixtureInputs[]</c> entry for the input has exactly the statuses, reason codes and details of its
    /// <c>expected.json</c> in every mode, <c>@fixture-identity</c> replaced by the fixture's identity line. The
    /// <c>Qualified</c> row is the table's last, "None of the above": its input is Qualified in every mode with no reason,
    /// through the same runners. The run skips the <c>FitCheckFailed</c> and <c>TakesLock</c> inputs
    /// (contracts/selection-report.md#how-the-report-is-produced), so those two rows are not rows of this theory:
    /// <see cref="TheFitCheckAndLockInputsAreNotRun"/> holds the skip, and the rows reach a status through a selection run
    /// in <c>SelectionRunServerPhaseTests.ALockTakenIsFailedTakesLockInEveryMode</c> (<c>TakesLock</c>) and, from tasks.md
    /// T114, <c>FitCheckOrchestrationTests.EachFailingCriterionIsNotTestedWithThatCriterion</c> (<c>FitCheckFailed</c>).
    /// </summary>
    [Theory]
    [InlineData("BuildFailed")]
    [InlineData("BuildTimedOut")]
    [InlineData("ModeNotProduced")]
    [InlineData("BuildNotRun")]
    [InlineData("LicenseNotAllowed")]
    [InlineData("BehaviorCheckFailed")]
    [InlineData("ServerNotReproducible")]
    [InlineData("ResetNotEquivalent")]
    [InlineData("RejectionNotNeutral")]
    [InlineData("StepFaulted")]
    [InlineData("StreamNotComparable")]
    [InlineData("CoverageNotMet")]
    [InlineData("RecordDiverged")]
    [InlineData("ResetDiverged")]
    [InlineData(Qualified)]
    public void EachStatusRowFixtureEndsWithItsStatusAndExitsZero(string row)
    {
        var shared = _run.Value;
        AssertExitedZero(shared);
        Assert.All(AllEntries(shared.Report), entry => Assert.Equal(Modes, ModesOf(entry)));

        var input = InputFor(row);
        var expected = ExpectedStatuses(input, shared.FixtureIdentity);
        Assert.Equal(Modes, expected.Select(status => Text(status!["mode"])));
        var rowModes = expected
            .Where(status => Text(status!["status"]) == RowStatus[row] && (row == Qualified ? Reasons(status).Count == 0 : FirstCode(status) == row))
            .Select(status => Text(status!["mode"]))
            .ToArray();
        if (Array.IndexOf(BuildRows, row) >= 0)
        {
            Assert.True(rowModes.Length > 0, $"{input}/expected.json gives {RowStatus[row]} {row} in no mode");
        }
        else
        {
            Assert.Equal(Modes, rowModes);
        }

        var statuses = Statuses(InputEntry(shared.Report, input));
        Assert.Equal(Modes, statuses.Select(status => Text(status!["mode"])));
        var actual = Project(statuses);
        var wanted = Project(expected);
        Assert.True(
            JsonNode.DeepEquals(wanted, actual),
            $"{input} ({row}) ended as{Environment.NewLine}{actual.ToJsonString(Output)}{Environment.NewLine}not as its expected.json:{Environment.NewLine}{wanted.ToJsonString(Output)}");
    }

    /// <summary>
    /// The two FR-037 rows whose status input the run skips (contracts/selection-report.md#how-the-report-is-produced: "The
    /// <c>FitCheckFailed</c> input is skipped because the fit check is Rapier's own phase 1. The <c>TakesLock</c> input is
    /// skipped because no fixture under the analyzer can take a lock"): Given the committed folder's input for each row,
    /// When the shared run ends, Then each input's <c>expected.json</c> gives its row's status with its row's code first in
    /// every mode (<c>NotTested</c> <c>FitCheckFailed</c>, <c>Failed</c> <c>TakesLock</c>), the report's
    /// <c>fixtureInputs[]</c> has no entry for it, and the run started no child for it. A selection run reaches each status
    /// in <c>SelectionRunServerPhaseTests.ALockTakenIsFailedTakesLockInEveryMode</c> and, from tasks.md T114,
    /// <c>FitCheckOrchestrationTests.EachFailingCriterionIsNotTestedWithThatCriterion</c>.
    /// </summary>
    [Fact]
    public void TheFitCheckAndLockInputsAreNotRun()
    {
        var shared = _run.Value;
        AssertExitedZero(shared);
        foreach (var row in SkippedRows)
        {
            var input = InputFor(row);
            var expected = ExpectedStatuses(input, shared.FixtureIdentity);
            Assert.Equal(Modes, expected.Select(status => Text(status!["mode"])));
            Assert.All(expected, status =>
            {
                Assert.Equal(RowStatus[row], Text(status!["status"]));
                Assert.Equal(row, FirstCode(status));
            });
            Assert.DoesNotContain(FixtureInputs(shared.Report), entry => Text(entry!["input"]) == input);
            Assert.DoesNotContain(shared.Requests, request => request.Candidate == input);
        }
    }

    /// <summary>
    /// US2 scenario 8 (FR-021, FR-037's failed-build rows): Given the committed <c>build-failed</c> or
    /// <c>build-timed-out</c> input, whose outcome files hold only failed or timed-out entries, each with its failing step
    /// and exactly the last 50 lines of its output (<c>build-failed</c>'s <c>interp-prebuilt</c> lines ending as a real
    /// build's do, with a compiler line that starts with an absolute path and MSBuild's <c>Time Elapsed 00:00:41.23</c>),
    /// run by the shared run, When the run ends, Then it ends as a run in which every candidate has a status in every mode
    /// ends (<see cref="AssertExitedZero"/>: its written report validates, so no absolute path or clock time reached it);
    /// the input is NotBuilt, with the row's code (<c>BuildFailed</c> or <c>BuildTimedOut</c>) first, in every mode in
    /// which the row's code is a reason, and in at least one; every such reason's details are exactly <c>{build, step,
    /// lastLines}</c>, naming a build, and its step and exactly 50 lines are those of one of the input's outcome entries as
    /// the report writes them (contracts/selection-report.md#build-outcome-files: the compiler line as
    /// <c>&lt;path&gt;(3,1): error CS1002: ; expected</c>, the last as <c>Time Elapsed &lt;time&gt;</c>, every other line
    /// unchanged and in its place); every such entry is one of the reasons; and every other candidate is still evaluated:
    /// <c>fixture</c>'s twelve checks ran, and every candidate, fixture and other status input has a status in every mode.
    /// </summary>
    [Theory]
    [InlineData("build-failed", "BuildFailed")]
    [InlineData("build-timed-out", "BuildTimedOut")]
    public void ABuildFailureOrTimeoutIsNotBuiltWithItsStepAndLastFiftyLines(string input, string code)
    {
        var shared = _run.Value;
        AssertExitedZero(shared);
        Assert.Equal(code, RowOf(input));

        var committed = CommittedOutcomes(input);
        Assert.NotEmpty(committed);
        Assert.All(committed, entry => Assert.True(
            Text(entry["outcome"]) is "BuildFailed" or "BuildTimedOut",
            $"{input}: an input that replaces outcome files holds failed or timed-out ones only; one is {Text(entry["outcome"])}"));
        var failed = committed.Where(entry => Text(entry["outcome"]) == code).ToArray();
        Assert.NotEmpty(failed);
        Assert.All(failed, entry =>
        {
            Assert.False(string.IsNullOrEmpty(OptionalText(entry["step"])), $"{input}: a {code} outcome names no failing step");
            Assert.Equal(50, entry["lastLines"]!.AsArray().Count);
        });
        if (input == "build-failed")
        {
            var lines = committed.SelectMany(entry => entry["lastLines"]!.AsArray().Select(line => Text(line))).ToArray();
            Assert.All(ReportedLines.Keys, raw => Assert.Contains(raw, lines));
        }

        // Each outcome entry as the report must give it: its lines with the absolute path and the clock time written as marks.
        failed = [.. failed.Select(entry =>
        {
            var reported = entry.DeepClone().AsObject();
            reported["lastLines"] = new JsonArray([.. entry["lastLines"]!.AsArray().Select(line => (JsonNode)ReportedLines.GetValueOrDefault(Text(line), Text(line)))]);
            return reported;
        })];

        var statuses = Statuses(InputEntry(shared.Report, input));
        var notBuilt = statuses.Where(status => Reasons(status).Any(r => Text(r!["code"]) == code)).Select(status => status!).ToArray();
        Assert.NotEmpty(notBuilt);
        var reasons = new List<JsonObject>();
        foreach (var status in notBuilt)
        {
            Assert.Equal("NotBuilt", Text(status["status"]));
            Assert.Equal(code, FirstCode(status));
            foreach (var reason in Reasons(status).Where(r => Text(r!["code"]) == code).Select(r => r!))
            {
                var details = reason["details"]!.AsObject();
                Assert.Equal(["build", "lastLines", "step"], details.Select(member => member.Key).Order(StringComparer.Ordinal));
                Assert.False(string.IsNullOrEmpty(OptionalText(details["build"])), $"{input}: a {code} reason names no build");
                Assert.Equal(50, details["lastLines"]!.AsArray().Count);
                Assert.Contains(failed, entry => OptionalText(entry["step"]) == OptionalText(details["step"]) && JsonNode.DeepEquals(entry["lastLines"], details["lastLines"]));
                reasons.Add(details);
            }
        }

        Assert.All(failed, entry => Assert.Contains(
            reasons,
            details => OptionalText(details["step"]) == OptionalText(entry["step"]) && JsonNode.DeepEquals(details["lastLines"], entry["lastLines"])));
        AssertOthersEvaluated(shared, input);
    }

    /// <summary>
    /// US2 scenario 10 (FR-031): Given the committed <c>license-gpl-transitive</c> input, whose files hold one component
    /// licensed <c>GPL-3.0-only</c>, run by the shared run, When the run ends, Then it exits 0; the input is LicenseBlocked
    /// in <c>interp-prebuilt</c>, <c>interp-relinked</c> and <c>aot</c> with exactly one reason, <c>LicenseNotAllowed</c>
    /// <c>{component, version, expression: "GPL-3.0-only"}</c> naming that component and version; its agreement phase was
    /// skipped, each required build <c>NotRun</c> with the reason <c>skipped: LicenseBlocked decides every mode</c>, no
    /// stream compared and no <c>BuildNotRun</c> (contracts/selection-report.md#statuses); and the others are still
    /// evaluated.
    /// </summary>
    [Fact]
    public void AGplTransitiveDependencyIsLicenseBlockedInEveryMode()
    {
        var shared = _run.Value;
        AssertExitedZero(shared);
        AssertLicenseBlocked(shared);
        AssertOthersEvaluated(shared, LicenseInput);
    }

    /// <summary>
    /// US2 scenario 7's selection half ("In the selection, a candidate whose own committed stream is NotComparable is
    /// Failed (<c>StreamNotComparable</c>)"; FR-037): Given the committed <c>other-identity-stream</c> input, which holds no
    /// stream bytes, only its <c>expected.json</c> and <c>stream-mutation.json</c>
    /// <c>{"base": "flat-accel-30hz", "mutation": "engine-fingerprint", "fingerprint": "0000000000000000"}</c>, and whose
    /// <c>expected.json</c> names the fixture's identity only as <c>@fixture-identity</c>, run by the shared run, which
    /// builds the stream at run time from the fixture's committed one, When the run ends, Then it exits 0 and the input
    /// is Failed in every mode with exactly one reason, <c>StreamNotComparable</c> <c>{stream: "flat-accel-30hz", found:
    /// "fixture fixture-1 0000000000000000", expected: "fixture fixture-1 &lt;fingerprint&gt;"}</c>, the fingerprint the one
    /// <c>EngineIdentityFingerprint.Compute</c> gives at test time; and its agreement phase was skipped.
    /// </summary>
    [Fact]
    public void AnOwnStreamNotComparableIsFailed()
    {
        var shared = _run.Value;
        AssertExitedZero(shared);
        Assert.Equal("StreamNotComparable", RowOf(OtherIdentityInput));

        var folder = InputFolder(OtherIdentityInput);
        var files = Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(folder, file).Replace('\\', '/'))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(["expected.json", "stream-mutation.json"], files);
        var mutation = JsonNode.Parse(ReadInputFile(OtherIdentityInput, "stream-mutation.json"));
        var wantedMutation = new JsonObject { ["base"] = FlatAccel30Hz, ["mutation"] = "engine-fingerprint", ["fingerprint"] = "0000000000000000" };
        Assert.True(JsonNode.DeepEquals(wantedMutation, mutation), $"stream-mutation.json is {mutation?.ToJsonString(Output)}, not {wantedMutation.ToJsonString(Output)}");
        var expectedText = ReadInputFile(OtherIdentityInput, "expected.json");
        Assert.Contains(FixtureIdentityToken, expectedText, StringComparison.Ordinal);
        Assert.DoesNotContain(shared.FixtureFingerprint, expectedText, StringComparison.Ordinal);

        var wanted = new JsonObject
        {
            ["code"] = "StreamNotComparable",
            ["details"] = new JsonObject
            {
                ["stream"] = FlatAccel30Hz,
                ["found"] = "fixture fixture-1 0000000000000000",
                ["expected"] = shared.FixtureIdentity,
            },
        };
        var statuses = Statuses(InputEntry(shared.Report, OtherIdentityInput));
        Assert.Equal(Modes, statuses.Select(status => Text(status!["mode"])));
        Assert.All(statuses, item =>
        {
            var status = item!;
            Assert.Equal("Failed", Text(status["status"]));
            var reason = Assert.Single(Reasons(status));
            Assert.True(JsonNode.DeepEquals(wanted, reason), $"{OtherIdentityInput} in {Text(status["mode"])}: the reason is {reason?.ToJsonString(Output)}, not {wanted.ToJsonString(Output)}");
            AssertAgreementSkipped(status, "Failed");
        });
    }

    /// <summary>
    /// US2 scenario 12's selection half ("On a candidate, a miss makes it Failed (<c>CoverageNotMet</c>), naming the
    /// same"; FR-010): Given the committed <c>coverage-parked</c> input, a model fault that keeps every vehicle of a
    /// generated stream where it is, run by the shared run (its streams recorded first with <c>--fault coverage-parked</c>),
    /// When the run ends, Then it exits 0 and the input is Failed in every mode with exactly one reason,
    /// <c>CoverageNotMet</c> <c>{seed: 1, condition: "every vehicle travels at least 50 m"}</c>: the first miss of the
    /// coverage check over seeds 1 to 50 (contracts/selection-report.md, the <c>coverage</c> row: "a <c>Fail</c> with a miss
    /// is <c>CoverageNotMet</c> with the first miss's seed and condition"), the same seed and condition
    /// <c>VehicleStreamGeneratorTests.AMissNamesTheSeedAndTheCondition</c> names; and its agreement phase was skipped.
    /// </summary>
    [Fact]
    public void CoverageMissIsCoverageNotMet()
    {
        var shared = _run.Value;
        AssertExitedZero(shared);
        Assert.Equal("CoverageNotMet", RowOf(CoverageInput));

        var wanted = new JsonObject
        {
            ["code"] = "CoverageNotMet",
            ["details"] = new JsonObject { ["seed"] = CoverageFirstMissSeed, ["condition"] = CoverageCheck.PathCondition },
        };
        var statuses = Statuses(InputEntry(shared.Report, CoverageInput));
        Assert.Equal(Modes, statuses.Select(status => Text(status!["mode"])));
        Assert.All(statuses, item =>
        {
            var status = item!;
            Assert.Equal("Failed", Text(status["status"]));
            var reason = Assert.Single(Reasons(status));
            Assert.True(
                JsonNode.DeepEquals(wanted, reason),
                $"{CoverageInput} in {Text(status["mode"])}: the reason is {reason!.ToJsonString(Output)}, not {wanted.ToJsonString(Output)}");
            AssertAgreementSkipped(status, "Failed");
        });
    }

    /// <summary>
    /// US2 scenario 4 (FR-037's <c>ResetDiverged</c> row): "Given a candidate's browser build loaded with its server
    /// build's committed state at a step and stepped on with the same commands, When its records are compared, Then they
    /// equal the server build's from the next step on. A candidate for which they do not is Diverged in that mode
    /// (<c>ResetDiverged</c>). The reason names the build, the stream, the restart step and the first differing step."
    /// Given a run of the build-outcome and agreement phases over one candidate, the fixture with <c>--fault
    /// browser-hidden-accumulator</c> (which perturbs only the windowed runs of <c>flat-accel-30hz</c>, at step 16, the
    /// first after the restart at step 15), through the in-process <c>IAgreementRunner</c>, with every outcome file
    /// <c>Built</c> with the fixture's fingerprint, When the run ends, Then it exits 0, and in <c>interp-prebuilt</c>,
    /// <c>interp-relinked</c> and <c>aot</c> the candidate is Diverged with exactly one reason per required build of the mode,
    /// in the mode's order, each <c>ResetDiverged</c> <c>{build, stream: "flat-accel-30hz", restartStep: 15,
    /// firstDifferingStep: 16}</c>, and no <c>RecordDiverged</c>; in the report, each required build's result is
    /// <c>Match</c> on 14 named and 50 generated streams (SC-001) and each reset result <c>Diverged</c>. The server-side
    /// phases are left out: the fault is identity-preserving and inert on the server (data-model.md, Fixture engine and
    /// fault table), so they could add nothing, and leaving them out keeps the run to the phase under test.
    /// </summary>
    [Fact]
    public void ABrowserResetFaultIsResetDivergedInEveryMode()
    {
        var fingerprint = FixtureFingerprint();
        using var directory = TempDirectories.Create("selection-reset-fault");
        var engines = directory.Combine("engines");
        var publish = directory.Combine("publish");
        WriteBuiltOutcomes(engines, publish, fingerprint);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var options = new SelectionRunOptions
        {
            RepositoryRoot = RepoPaths.Root,
            WorkDirectory = directory.Combine("work"),
            RunnerClass = RunnerClass,
            Candidates = [new SelectionCandidate(ResetCandidate, EngineCatalog.Fixture, FaultCodes.Code(FaultCode.BrowserHiddenAccumulator))],
            Phases = SelectionPhases.BuildOutcomes | SelectionPhases.Agreement,
            EnginesDirectory = engines,
            PublishDirectory = publish,
            AgreementRunner = new InProcessAgreementRunner(),
        };

        var result = SelectionRun.Run(options, new Launcher(new ChildProcessLauncher(SimcoreCli.ShippedSimcore), _ => false), stdout, stderr);

        var log = Log(stdout, stderr);
        Assert.True(result.ExitCode == 0, $"the run exited {result.ExitCode}, not 0{log}");
        var candidate = Assert.Single(result.Candidates);
        Assert.Equal(ResetCandidate, candidate.Candidate);
        var report = ParseReport(result);
        var entry = Entry(report, ResetCandidate);
        foreach (var mode in Modes)
        {
            var status = StatusTable.Decide(candidate, mode);
            Assert.True(status.Status == CandidateStatus.Diverged, $"{ResetCandidate} is {status.Status} in {mode}, not Diverged: {Describe(status.Reasons)}{log}");
            Assert.DoesNotContain(status.Reasons, reason => reason.Code == "RecordDiverged");
            var wanted = new JsonArray([.. RequiredBuilds[mode].Select(build => (JsonNode)new JsonObject
            {
                ["code"] = "ResetDiverged",
                ["details"] = new JsonObject
                {
                    ["build"] = build,
                    ["stream"] = FlatAccel30Hz,
                    ["restartStep"] = 15,
                    ["firstDifferingStep"] = 16,
                },
            })]);
            var actual = new JsonArray([.. status.Reasons.Select(ReasonNode)]);
            Assert.True(
                JsonNode.DeepEquals(wanted, actual),
                $"{ResetCandidate} in {mode}: the reasons are {actual.ToJsonString(Output)}, not {wanted.ToJsonString(Output)}");

            var reportStatus = Assert.Single(Statuses(entry), node => Text(node!["mode"]) == mode)!;
            var builds = reportStatus["builds"]!.AsArray();
            Assert.Equal(RequiredBuilds[mode], builds.Select(build => Text(build!["build"])));
            Assert.All(builds, build =>
            {
                Assert.Equal("Match", Text(build!["result"]));
                AssertStreams(build!, named: 14, generated: 50);
            });
            var reset = reportStatus["reset"]!.AsArray();
            Assert.Equal(RequiredBuilds[mode], reset.Select(build => Text(build!["build"])));
            Assert.All(reset, build => Assert.Equal("Diverged", Text(build!["result"])));
        }
    }

    /// <summary>
    /// The measurement phase skipped once the agreement decides every mode (contracts/selection-report.md, Fields:
    /// <c>server</c> is "null for a candidate or fixture whose benchmarks did not run (…, or every mode decided before the
    /// measurement phase)", and <c>browser[]</c> unmeasured "with <c>skipped: &lt;status&gt; decides every mode</c> when the
    /// earlier phases decide every mode"; FR-024; Phase 6 review): Given the shared run, whose <c>fixture-perturbed</c>
    /// passes the phases before the agreement and diverges at step 15 on its required builds, so the agreement makes it
    /// Diverged in every mode, and whose <c>fixture</c> stays Qualified in every mode, When the run ends, Then
    /// <c>fixture-perturbed</c>'s report entry has <c>server</c> null beside <c>serverReason</c> <c>skipped: Diverged decides
    /// every mode</c> and every mode's <c>browser[]</c> entry <c>produced</c> false with that reason, a null
    /// <c>download</c> and <c>startup</c> and an empty <c>stepCost</c>, while <c>fixture</c>'s, whose measurement phase is
    /// not skipped, has <c>the measurement phase is not built yet</c> in each of those places.
    /// </summary>
    [Fact]
    public void AnAgreementThatDecidesEveryModeSkipsTheMeasurements()
    {
        var shared = _run.Value;
        AssertExitedZero(shared);
        var perturbed = Assert.Single(shared.Result.Candidates, candidate => candidate.Candidate == SelectionRunOptions.FixturePerturbed);
        var fixture = Assert.Single(shared.Result.Candidates, candidate => candidate.Candidate == EngineCatalog.Fixture);
        foreach (var mode in Modes)
        {
            var diverged = StatusTable.Decide(perturbed, mode);
            Assert.True(diverged.Status == CandidateStatus.Diverged, $"fixture-perturbed is {diverged.Status} in {mode}, not Diverged: {Describe(diverged.Reasons)}{shared.Log}");
            var qualified = StatusTable.Decide(fixture, mode);
            Assert.True(qualified.Status == CandidateStatus.Qualified, $"fixture is {qualified.Status} in {mode}, not Qualified: {Describe(qualified.Reasons)}{shared.Log}");
        }

        AssertMeasurementsSkipped(Entry(shared.Report, SelectionRunOptions.FixturePerturbed), "skipped: Diverged decides every mode");
        AssertMeasurementsSkipped(Entry(shared.Report, EngineCatalog.Fixture), SelectionRun.MeasurementsNotBuilt);
    }

    /// <summary>
    /// A report entry with no measurement and <paramref name="reason"/> for it: <c>server</c> null beside
    /// <c>serverReason</c> <paramref name="reason"/>, and every mode's <c>browser[]</c> entry, in mode order,
    /// <c>produced</c> false with <paramref name="reason"/>, <c>download</c> and <c>startup</c> null and <c>stepCost</c> empty.
    /// </summary>
    private static void AssertMeasurementsSkipped(JsonObject entry, string reason)
    {
        var name = Text(entry["candidate"]);
        Assert.True(entry.ContainsKey("server") && entry["server"] is null, $"{name}.server: should be null");
        Assert.Equal(reason, OptionalText(entry["serverReason"]));
        var browser = entry["browser"]!.AsArray();
        Assert.Equal(Modes, browser.Select(item => Text(item!["mode"])));
        Assert.All(browser, item =>
        {
            var measurement = item!.AsObject();
            Assert.False(measurement["produced"]!.GetValue<bool>(), $"{name} {Text(measurement["mode"])}: should be unmeasured");
            Assert.Equal(reason, OptionalText(measurement["reason"]));
            Assert.True(measurement.ContainsKey("download") && measurement["download"] is null, $"{name} {Text(measurement["mode"])}.download: should be null");
            Assert.True(measurement.ContainsKey("startup") && measurement["startup"] is null, $"{name} {Text(measurement["mode"])}.startup: should be null");
            Assert.Empty(measurement["stepCost"]!.AsArray());
        });
    }

    /// <summary>
    /// contracts/selection-report.md, How the report is produced, phase 8 ("for the candidates and the fixture pair only: a
    /// status input's entry holds only its statuses"): Given the shared run, which runs every phase, the divergence phase
    /// included, over the default candidates and the committed status inputs, some of whose agreement phases ran a build,
    /// When the run ends, Then it exits 0; the phase ran for <c>fixture</c> (a <c>divergence</c> child carries its name);
    /// no <c>divergence</c> child carries the name of any status input, not even one whose agreement ran; and each status
    /// input's <c>fixtureInputs[]</c> entry holds only <c>input</c> and <c>statuses</c>, no <c>divergence</c>.
    /// </summary>
    [Fact]
    public void StatusInputsHaveNoDivergencePhase()
    {
        var shared = _run.Value;
        AssertExitedZero(shared);
        Assert.Contains(shared.Requests, request => request.Phase == SelectionRun.DivergencePhaseName && request.Candidate == EngineCatalog.Fixture);
        var entries = FixtureInputs(shared.Report).Select(entry => entry!).ToArray();
        Assert.NotEmpty(entries);
        var agreementRan = entries
            .Where(entry => Statuses(entry).Any(status => status!["builds"]!.AsArray().Any(build => Text(build!["result"]) != "NotRun")))
            .Select(entry => Text(entry["input"]))
            .ToArray();
        Assert.True(agreementRan.Length > 0, "no status input's agreement phase ran a build, so the test shows nothing");
        foreach (var entry in entries)
        {
            var input = Text(entry["input"]);
            Assert.DoesNotContain(shared.Requests, request => request.Phase == SelectionRun.DivergencePhaseName && request.Candidate == input);
            Assert.Equal(["input", "statuses"], entry.AsObject().Select(member => member.Key));
        }
    }

    /// <summary>
    /// The US2 Independent Test's status inputs ("the denial scenarios (9 to 11) run through the real harness with the
    /// fixture engine and fixture license inputs"; contracts/selection-report.md#how-the-report-is-produced; data-model.md,
    /// Selection report): Given the shared run with <c>--status-inputs</c> the committed folder, which holds one input per
    /// FR-037 row, "None of the above" (Qualified) included, each with its <c>expected.json</c>, When the run ends, Then it
    /// exits 0; the report's <c>fixtureInputs[]</c> holds exactly one <c>{input, statuses}</c> entry per input the run
    /// evaluates, every input but the <c>FitCheckFailed</c> and <c>TakesLock</c> ones, in name order, each equal to its
    /// <c>expected.json</c>; <c>license-gpl-transitive</c> is LicenseBlocked <c>LicenseNotAllowed</c> naming its component
    /// and <c>GPL-3.0-only</c> in all three modes; each model-fault input's streams were recorded first with
    /// <c>streams record --engine fixture --fault &lt;input&gt; --all</c>, and its server checks read those streams with the
    /// same <c>--fault</c>; each input's agreement phase ran <c>flat-accel-30hz</c> only (every required build that ran
    /// compared one named stream and no generated one, and every divergence names <c>flat-accel-30hz</c>); and the run
    /// printed one <c>input &lt;input&gt; &lt;mode&gt;: &lt;status&gt; &lt;first reason&gt;</c> line per input and mode and
    /// then <c>selection: 5 candidates, &lt;m&gt; status inputs, report …</c>. The decision's half is
    /// <see cref="TheDecisionNeverReadsFixtureInputs"/>.
    /// </summary>
    [Fact]
    public void StatusInputsLandInFixtureInputs()
    {
        var shared = _run.Value;
        AssertExitedZero(shared);

        // The folder holds one input per FR-037 row.
        var inputs = CommittedInputs();
        var rows = inputs.ToDictionary(input => input, input => RowOf(input), StringComparer.Ordinal);
        Assert.Equal(RowStatus.Keys.Order(StringComparer.Ordinal), rows.Values.Order(StringComparer.Ordinal));

        // The run evaluates every input but the skipped two, in name order, each as its expected.json states.
        var ran = inputs.Where(input => Array.IndexOf(SkippedRows, rows[input]) < 0).ToArray();
        var entries = FixtureInputs(shared.Report).Select(entry => entry!).ToArray();
        Assert.Equal(ran, entries.Select(entry => Text(entry["input"])));
        foreach (var entry in entries)
        {
            var input = Text(entry["input"]);
            Assert.Equal(["input", "statuses"], entry.AsObject().Select(member => member.Key));
            var actual = Project(Statuses(entry));
            var wanted = Project(ExpectedStatuses(input, shared.FixtureIdentity));
            Assert.True(
                JsonNode.DeepEquals(wanted, actual),
                $"{input} ended as{Environment.NewLine}{actual.ToJsonString(Output)}{Environment.NewLine}not as its expected.json:{Environment.NewLine}{wanted.ToJsonString(Output)}");
        }

        AssertLicenseBlocked(shared);

        // Each input's agreement phase ran flat-accel-30hz only.
        var ranBuilds = 0;
        foreach (var entry in entries)
        {
            foreach (var status in Statuses(entry).Select(node => node!))
            {
                foreach (var build in status["builds"]!.AsArray().Select(node => node!))
                {
                    if (Text(build["result"]) == "NotRun")
                    {
                        AssertStreams(build, named: 0, generated: 0);
                    }
                    else
                    {
                        AssertStreams(build, named: 1, generated: 0);
                        ranBuilds++;
                    }
                }

                Assert.All(
                    Reasons(status).Where(reason => Text(reason!["code"]) is "RecordDiverged" or "ResetDiverged"),
                    reason => Assert.Equal(FlatAccel30Hz, OptionalText(reason!["details"]!["stream"])));
            }
        }

        Assert.True(ranBuilds > 0, "no status input's agreement phase compared a stream on any build");

        // A model-fault input's streams are recorded first, with its --fault, and its checks read them.
        var modelFaults = ran.Where(IsModelFault).ToArray();
        Assert.NotEmpty(modelFaults);
        foreach (var input in modelFaults)
        {
            AssertRecordedFirst(shared.Requests, input);
        }

        // One line per status input and mode, then the summary.
        var lines = Lines(shared.Stdout);
        foreach (var entry in entries)
        {
            foreach (var status in Statuses(entry).Select(node => node!))
            {
                var prefix = $"input {Text(entry["input"])} {Text(status["mode"])}: {Text(status["status"])}";
                var code = FirstCode(status);
                var printed = code is null
                    ? Array.IndexOf(lines, prefix) >= 0
                    : Array.FindIndex(lines, line => line.StartsWith($"{prefix} {code} ", StringComparison.Ordinal)) >= 0;
                Assert.True(printed, $"the run printed no \"{prefix}{(code is null ? string.Empty : " " + code + " …")}\" line{shared.Log}");
            }
        }

        var summary = $"selection: {SelectionRunOptions.DefaultCandidates.Count} candidates, {ran.Length} status inputs, report ";
        Assert.True(
            Array.FindIndex(lines, line => line.StartsWith(summary, StringComparison.Ordinal)) >= 0,
            $"the run printed no \"{summary}…\" line{shared.Log}");
    }

    /// <summary>
    /// The US2 Independent Test's decision half (contracts/selection-report.md#how-the-report-is-produced: "Each result goes
    /// into <c>fixtureInputs[]</c>, which the decision never reads"): Given the shared run's report, whose
    /// <c>fixtureInputs[]</c> holds the status inputs' results, and a copy of it with <c>fixtureInputs</c> emptied, When
    /// <c>simcore vehicles decide</c> decides each, Then both exit 0 and give the same output and the same record, byte for
    /// byte: the decision never reads <c>fixtureInputs</c>. <c>vehicles decide</c> validates the report first (tasks.md
    /// T101), and the run's report validates only once Rapier's entry carries its fit check (tasks.md T119), so this test
    /// passes from T119 on, not at Phase 4's checkpoint.
    /// </summary>
    [Fact]
    public void TheDecisionNeverReadsFixtureInputs()
    {
        var shared = _run.Value;
        AssertExitedZero(shared);
        Assert.NotEmpty(FixtureInputs(shared.Report));

        using var directory = TempDirectories.Create("selection-input-decide");
        var withInputs = directory.Combine("with-inputs.report.json");
        var emptied = directory.Combine("emptied.report.json");
        WriteJson(withInputs, shared.Report);
        var copy = shared.Report.DeepClone().AsObject();
        copy["fixtureInputs"] = new JsonArray();
        WriteJson(emptied, copy);
        var withInputsRecord = directory.Combine("with-inputs.decision.json");
        var emptiedRecord = directory.Combine("emptied.decision.json");

        var decided = SimcoreCli.Run("vehicles", "decide", "--report", withInputs, "--out", withInputsRecord);
        var decidedEmptied = SimcoreCli.Run("vehicles", "decide", "--report", emptied, "--out", emptiedRecord);

        Assert.True(decided.Exit == 0, $"vehicles decide on the run's report exited {decided.Exit}, not 0; stdout: {decided.Stdout}; stderr: {decided.Stderr}");
        Assert.True(decidedEmptied.Exit == 0, $"vehicles decide on the report with fixtureInputs emptied exited {decidedEmptied.Exit}, not 0; stdout: {decidedEmptied.Stdout}; stderr: {decidedEmptied.Stderr}");
        Assert.Equal(decidedEmptied.Stdout, decided.Stdout);
        Assert.Equal(File.ReadAllBytes(emptiedRecord), File.ReadAllBytes(withInputsRecord));
    }

    /// <summary>
    /// The report's <c>fingerprint</c> (contracts/selection-report.md, Fields and "Before phase 1"; contracts/decision-record.md
    /// #staleness-check; FR-028): Given the shared run, When it ends, Then it exits 0 and the report's <c>fingerprint</c> has
    /// exactly <c>engines</c>, <c>vehicleRulesRevision</c>, <c>vehicleConfig</c>, <c>selectionConfig</c> and <c>streams</c>, in
    /// that order, and equals <c>InputFingerprint.Compute</c> over the repository (which no test changes while the run
    /// lasts, so it is the repository at the run's start); its <c>streams</c> are every committed
    /// <c>simcore/vehicles/streams/*/*.mmrs</c>, by repository path in path order, each with its trailer checksum (the file's
    /// last eight bytes, little-endian, as 16 lowercase hex digits); its <c>vehicleRulesRevision</c> is
    /// <c>SimCoreVersion.VehicleRulesRevision</c> and the report's; its <c>selectionConfig</c> is <c>SelectionConfigFingerprint</c>
    /// of <c>simcore/vehicles/selection.json</c> and the report's <c>selectionConfigFingerprint</c>; its <c>vehicleConfig</c> is
    /// 16 hex digits and the report's <c>vehicleConfigFingerprint</c>; and its <c>engines</c> are <c>bepu</c>, <c>jolt</c>,
    /// <c>rapier</c>, each equal to that candidate's <c>identity.fingerprint</c> and, where the engine's pin file is
    /// committed, to <c>EngineIdentityFingerprint.Compute</c> of it.
    /// </summary>
    [Fact]
    public void TheReportCarriesTheRepositorysInputFingerprint()
    {
        var shared = _run.Value;
        AssertExitedZero(shared);
        var fingerprint = shared.Report["fingerprint"]!.AsObject();
        Assert.Equal(["engines", "vehicleRulesRevision", "vehicleConfig", "selectionConfig", "streams"], fingerprint.Select(member => member.Key));

        var computed = JsonNode.Parse(InputFingerprint.Compute(RepoPaths.Root).ToJson());
        Assert.True(
            JsonNode.DeepEquals(computed, fingerprint),
            $"the report's fingerprint{Environment.NewLine}{fingerprint.ToJsonString(Output)}{Environment.NewLine}is not InputFingerprint.Compute's{Environment.NewLine}{computed?.ToJsonString(Output)}");

        var committed = CommittedStreamChecksums();
        Assert.NotEmpty(committed);
        var streams = fingerprint["streams"]!.AsArray();
        Assert.All(streams, stream => Assert.Equal(["checksum", "path"], stream!.AsObject().Select(member => member.Key).Order(StringComparer.Ordinal)));
        Assert.Equal(committed.Select(stream => stream.Path), streams.Select(stream => Text(stream!["path"])));
        Assert.Equal(committed.Select(stream => stream.Checksum), streams.Select(stream => Text(stream!["checksum"])));

        Assert.Equal(SimCoreVersion.VehicleRulesRevision, fingerprint["vehicleRulesRevision"]!.GetValue<uint>());
        Assert.Equal(SimCoreVersion.VehicleRulesRevision, shared.Report["vehicleRulesRevision"]!.GetValue<uint>());

        var selection = SelectionConfigValidator.Load(RepoPaths.Combine("simcore", "vehicles", "selection.json"));
        Assert.Empty(selection.Errors);
        var selectionFingerprint = SelectionConfigFingerprint.Compute(Assert.IsType<SelectionConfig>(selection.Config));
        Assert.Equal(selectionFingerprint, Text(fingerprint["selectionConfig"]));
        Assert.Equal(selectionFingerprint, Text(shared.Report["selectionConfigFingerprint"]));

        Assert.Matches(Hex16(), Text(fingerprint["vehicleConfig"]));
        Assert.Equal(Text(shared.Report["vehicleConfigFingerprint"]), Text(fingerprint["vehicleConfig"]));

        var engines = fingerprint["engines"]!.AsArray();
        Assert.Equal(RealCandidates, engines.Select(engine => Text(engine!["engine"])));
        foreach (var engine in engines.Select(node => node!))
        {
            var name = Text(engine["engine"]);
            var value = OptionalText(engine["fingerprint"]);
            Assert.Equal(OptionalText(Entry(shared.Report, name)["identity"]?["fingerprint"]), value);
            var pin = EngineCatalog.PinFilePath(name, RepoPaths.Root);
            if (File.Exists(pin))
            {
                Assert.Equal(EngineIdentityFingerprint.Compute(pin, RepoPaths.Root).ToString("x16", CultureInfo.InvariantCulture), value);
            }
        }
    }

    /// <summary>
    /// contracts/selection-report.md#build-outcome-files ("A <c>Built</c> outcome whose <c>fingerprint</c> differs, or is
    /// missing, is recorded as <c>BuildFailed</c> with step <c>fingerprint</c> [...] That is FR-037's failed-build row, so the
    /// build's modes are NotBuilt and an artifact built from other inputs [...] is never evaluated under the pinned
    /// identity"; US2 scenario 8): Given a run of the build-outcome phase over <c>fixture</c>, once with every outcome file
    /// <c>Built</c> with the fingerprint <c>EngineIdentityFingerprint.Compute</c> gives at test time for <c>fixture</c>'s pin
    /// file (the control), and once with the row's file changed, When each run ends, Then both exit 0; the control has no
    /// <c>BuildFailed</c> or <c>BuildTimedOut</c> reason in any mode and every <c>builds[]</c> entry <c>Built</c>; and in the
    /// changed run: <c>host-other-fingerprint</c> (the <c>Fixture</c> host's <c>interp-prebuilt</c> <c>outcome.json</c>
    /// <c>Built</c> with another fingerprint), <c>host-no-fingerprint</c> (with none) and <c>host-null-fingerprint</c> (with
    /// null) make <c>fixture</c> NotBuilt in <c>interp-prebuilt</c> only, its first reason and only build reason
    /// <c>BuildFailed</c> <c>{build: "browser-host interp-prebuilt", step: "fingerprint", lastLines: ["recorded &lt;recorded or
    /// none&gt;; the pin file's is &lt;fixture's fingerprint&gt;"]}</c>; <c>host-failed-other-fingerprint</c> (that file
    /// <c>BuildFailed</c> at <c>dotnet publish</c> with another fingerprint) gives its own <c>BuildFailed</c> with its step and
    /// 50 lines and no second reason; <c>server-other-fingerprint</c> (the native <c>server</c> entry of
    /// <c>fixture/outcomes.json</c> <c>Built</c> with another fingerprint) makes every mode NotBuilt with <c>BuildFailed</c>
    /// <c>{build: "server", step: "fingerprint", …}</c>; every mode the row does not name keeps the control's status and
    /// reasons; and the report's <c>builds[]</c> entry of the changed file is <c>BuildFailed</c>, every other <c>Built</c>, each
    /// with the <c>seconds</c> of its outcome file.
    /// </summary>
    [Theory]
    [InlineData("host-other-fingerprint")]
    [InlineData("host-no-fingerprint")]
    [InlineData("host-null-fingerprint")]
    [InlineData("host-failed-other-fingerprint")]
    [InlineData("server-other-fingerprint")]
    public void AnArtifactWithAnotherFingerprintIsNotBuilt(string row)
    {
        var fingerprint = FixtureFingerprint();
        Assert.NotEqual(OtherFingerprint, fingerprint);
        var spec = ArtifactRowFor(row, fingerprint);

        var control = RunBuildOutcomes("selection-artifact-control", fingerprint, mutate: null);
        var changed = RunBuildOutcomes("selection-artifact-" + row, fingerprint, spec.Mutate);

        Assert.True(control.Result.ExitCode == 0, $"the control run exited {control.Result.ExitCode}, not 0{control.Log}");
        Assert.True(changed.Result.ExitCode == 0, $"{row}: the run exited {changed.Result.ExitCode}, not 0{changed.Log}");
        var controlFixture = Assert.Single(control.Result.Candidates);
        var changedFixture = Assert.Single(changed.Result.Candidates);
        foreach (var mode in Modes)
        {
            var before = StatusTable.Decide(controlFixture, mode);
            Assert.DoesNotContain(before.Reasons, reason => reason.Code is "BuildFailed" or "BuildTimedOut");
            var after = StatusTable.Decide(changedFixture, mode);
            if (Array.IndexOf(spec.Modes, mode) >= 0)
            {
                Assert.True(after.Status == CandidateStatus.NotBuilt, $"{row}: fixture is {after.Status} in {mode}, not NotBuilt: {Describe(after.Reasons)}{changed.Log}");
                Assert.NotEmpty(after.Reasons);
                Assert.True(
                    JsonNode.DeepEquals(spec.Reason, ReasonNode(after.Reasons[0])),
                    $"{row}: the first reason in {mode} is {Describe([after.Reasons[0]])}, not {spec.Reason.ToJsonString(Output)}");
                var buildReason = Assert.Single(after.Reasons, reason => reason.Code is "BuildFailed" or "BuildTimedOut");
                Assert.True(JsonNode.DeepEquals(spec.Reason, ReasonNode(buildReason)), $"{row}: the build reason in {mode} is {Describe([buildReason])}");
            }
            else
            {
                Assert.Equal(before.Status, after.Status);
                Assert.Equal(Describe(before.Reasons), Describe(after.Reasons));
            }
        }

        AssertBuildEntries(control.Report, failedTarget: null, failedMode: null, failedOutcome: "BuildFailed", ServerSeconds);
        AssertBuildEntries(changed.Report, spec.Target, spec.Mode, failedOutcome: "BuildFailed", ServerSeconds);
    }

    /// <summary>
    /// US2 scenario 8's server half ("Given a candidate whose server or browser build fails, or does not finish within its
    /// 15-minute bound (FR-021), When the selection runs, Then that candidate is NotBuilt (<c>BuildFailed</c> or
    /// <c>BuildTimedOut</c>). The reason gives the failing step, or the timeout, and the last 50 lines of its output"), through
    /// the run's build-outcome phase on a native <c>&lt;engines&gt;/&lt;engine&gt;/outcomes.json</c> entry
    /// (contracts/selection-report.md#build-outcome-files): Given a run of the build-outcome phase over <c>fixture</c>, once
    /// with every outcome file <c>Built</c> with the fixture's fingerprint (the control), and once with
    /// <c>fixture/outcomes.json</c>'s one <c>server</c> entry replaced by a <c>BuildFailed</c> (or <c>BuildTimedOut</c>)
    /// entry at step <c>cmake --build</c> with exactly 50 last lines, another fingerprint (a failed build adds no
    /// fingerprint reason) and its own <c>seconds</c> (900, the bound, for the timeout), When each run ends, Then both exit
    /// 0; the control has no build reason in any mode; in the changed run <c>fixture</c> is NotBuilt in every mode, a server
    /// build being every mode's, with exactly one reason, <c>{code, details: {build: "server", step: "cmake --build",
    /// lastLines: those 50 lines}}</c>; and the report's <c>builds[]</c> server entry (mode null) has the row's outcome and
    /// the file's <c>seconds</c>, every host entry <c>Built</c> with its own.
    /// </summary>
    [Theory]
    [InlineData("BuildFailed", 212.5)]
    [InlineData("BuildTimedOut", 900.0)]
    public void AServerBuildFailureOrTimeoutIsNotBuiltInEveryMode(string code, double seconds)
    {
        const string Step = "cmake --build";
        var fingerprint = FixtureFingerprint();
        string[] lastLines = [.. Enumerable.Range(71, 50).Select(n => string.Create(CultureInfo.InvariantCulture, $"cmake --build output line {n} of 120"))];
        var wanted = new JsonObject
        {
            ["code"] = code,
            ["details"] = new JsonObject
            {
                ["build"] = "server",
                ["step"] = Step,
                ["lastLines"] = new JsonArray([.. lastLines.Select(line => (JsonNode)line)]),
            },
        };

        var control = RunBuildOutcomes("selection-server-control", fingerprint, mutate: null);
        var changed = RunBuildOutcomes("selection-server-" + code, fingerprint, (engines, _) =>
        {
            var outcome = ServerOutcome(code, OtherFingerprint);
            outcome["step"] = Step;
            outcome["lastLines"] = new JsonArray([.. lastLines.Select(line => (JsonNode)line)]);
            outcome["seconds"] = seconds;
            WriteJson(ServerOutcomesPath(engines), new JsonArray(outcome));
        });

        Assert.True(control.Result.ExitCode == 0, $"the control run exited {control.Result.ExitCode}, not 0{control.Log}");
        Assert.True(changed.Result.ExitCode == 0, $"{code}: the run exited {changed.Result.ExitCode}, not 0{changed.Log}");
        var controlFixture = Assert.Single(control.Result.Candidates);
        var changedFixture = Assert.Single(changed.Result.Candidates);
        foreach (var mode in Modes)
        {
            var before = StatusTable.Decide(controlFixture, mode);
            Assert.DoesNotContain(before.Reasons, reason => reason.Code is "BuildFailed" or "BuildTimedOut");
            var after = StatusTable.Decide(changedFixture, mode);
            Assert.True(after.Status == CandidateStatus.NotBuilt, $"{code}: fixture is {after.Status} in {mode}, not NotBuilt: {Describe(after.Reasons)}{changed.Log}");
            var reason = Assert.Single(after.Reasons);
            Assert.True(
                JsonNode.DeepEquals(wanted, ReasonNode(reason)),
                $"{code}: the reason in {mode} is {Describe([reason])}, not {wanted.ToJsonString(Output)}");
        }

        AssertBuildEntries(control.Report, failedTarget: null, failedMode: null, failedOutcome: code, ServerSeconds);
        AssertBuildEntries(changed.Report, "server", failedMode: null, failedOutcome: code, seconds);
    }

    /// <summary>
    /// contracts/selection-report.md, License ("The server target's outputs are <c>&lt;engines&gt;/&lt;engine&gt;/server/</c>
    /// when it holds a deps file, and the browser target's <c>&lt;publish&gt;/&lt;Host&gt;/interp-prebuilt/</c> when it holds
    /// the assets file and the boot manifest"), with <c>--engines</c> and <c>--publish</c> outside the repository, as the
    /// <c>vehicle-selection</c> job passes them (contracts/ci-jobs.md: <c>$RUNNER_TEMP</c>): Given a run of the build-outcome
    /// and license phases over <c>fixture</c>, whose <c>--engines</c> <c>fixture/server/</c> holds a framework-dependent
    /// server publish's deps file and runtimeconfig and whose <c>--publish</c> <c>Fixture/interp-prebuilt/</c> holds a
    /// browser host's assets file and boot manifest, neither naming a package (the fixture's builds add no component
    /// beyond the core's own), all in a temporary folder, When the run ends, Then the license phase recorded no failure;
    /// the server target is Pass with one component, the boundary's .NET runtime pack <c>Microsoft.NETCore.App</c>; the
    /// browser target is Pass with one component, the boundary's <c>Microsoft.NETCore.App.Runtime.Mono.browser-wasm</c>;
    /// and no mode has a <c>BuildNotRun</c> reason of the license scan.
    /// </summary>
    [Fact]
    public void TheLicensePhaseScansBuildOutputsOutsideTheRepository()
    {
        var fingerprint = FixtureFingerprint();
        using var directory = TempDirectories.Create("selection-license-outside");
        Assert.True(
            Path.GetRelativePath(RepoPaths.Root, directory.Path).StartsWith("..", StringComparison.Ordinal),
            $"the run's --engines and --publish must lie outside the repository {RepoPaths.Root}");
        var engines = directory.Combine("engines");
        var publish = directory.Combine("publish");
        WriteBuiltOutcomes(engines, publish, fingerprint);
        WriteServerPublish(Path.Combine(engines, EngineCatalog.Fixture, "server"));
        WriteBrowserPublish(Path.Combine(publish, FixtureHost, Modes[0]));
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var launcher = new Launcher(inner: null, _ => true);
        var options = new SelectionRunOptions
        {
            RepositoryRoot = RepoPaths.Root,
            WorkDirectory = directory.Combine("work"),
            RunnerClass = RunnerClass,
            Candidates = [new SelectionCandidate(EngineCatalog.Fixture, EngineCatalog.Fixture)],
            Phases = SelectionPhases.BuildOutcomes | SelectionPhases.License,
            EnginesDirectory = engines,
            PublishDirectory = publish,
            AgreementRunner = new InProcessAgreementRunner(),
        };

        var result = SelectionRun.Run(options, launcher, stdout, stderr);

        var log = Log(stdout, stderr);
        Assert.True(result.ExitCode == 0, $"the run exited {result.ExitCode}, not 0{log}");
        var fixture = Assert.Single(result.Candidates);
        Assert.True(fixture.PhaseFailures.Count == 0, $"the license phase failed: {string.Join("; ", fixture.PhaseFailures.Select(f => $"{f.Phase} {f.Build}: {f.Reason}"))}{log}");
        (string Target, string Component)[] packs = [("server", "Microsoft.NETCore.App"), ("browser", "Microsoft.NETCore.App.Runtime.Mono.browser-wasm")];
        foreach (var (target, component) in packs)
        {
            Assert.True(fixture.License.TryGetValue(target, out var license), $"the run has no {target} license result{log}");
            Assert.Equal(LicenseVerdict.Pass, license!.Verdict);
            Assert.Equal(1, license.ComponentCount);
            Assert.Empty(license.Blocked);
            Assert.Equal(component, Assert.Single(license.Boundary).Component);
        }

        Assert.All(Modes, mode => Assert.DoesNotContain(
            StatusTable.Decide(fixture, mode).Reasons,
            reason => reason.Code == StatusTable.BuildNotRun && (OptionalText(reason.Details["reason"]) ?? string.Empty).StartsWith(SelectionRun.LicensePhaseName, StringComparison.Ordinal)));
    }

    /// <summary>
    /// contracts/selection-report.md, License ("A scan that cannot run is <c>BuildNotRun</c> naming the target, with the
    /// reason <c>license scan: &lt;what happened&gt;</c>") and Fields (a <c>license</c> target is null beside that reason),
    /// with FR-037's exit code ("The selection run exits 0 whenever every candidate has a status in every mode"): Given a
    /// run of the build-outcome and license phases over the default candidates with a report path, whose
    /// <c>--engines</c> <c>fixture/server/</c> holds a deps file that is not JSON, When the run ends, Then <c>fixture</c> and
    /// <c>fixture-perturbed</c> (both scanned from it) are NotBuilt in every mode with exactly one reason,
    /// <c>BuildNotRun</c> <c>{build: "server", reason}</c>, the reason starting <c>license scan: </c>; their report entries'
    /// <c>license.server</c> is null and <c>license.browser</c> a Pass result; and the run ends as a run in which every
    /// candidate has a status in every mode ends (<see cref="AssertRunEnded"/>): its written report's only problems are
    /// <see cref="ProblemsUntilT119"/>, so the null target is valid beside its reason, and it exits 0 once T119 empties them.
    /// </summary>
    [Fact]
    public void ALicenseScanThatCannotRunIsBuildNotRunWithANullTarget()
    {
        var fingerprint = FixtureFingerprint();
        using var directory = TempDirectories.Create("selection-license-not-run");
        var engines = directory.Combine("engines");
        var publish = directory.Combine("publish");
        WriteBuiltOutcomes(engines, publish, fingerprint);
        var server = Path.Combine(engines, EngineCatalog.Fixture, "server");
        Directory.CreateDirectory(server);
        File.WriteAllText(Path.Combine(server, "simcore.deps.json"), "{ \"libraries\": ", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        var reportPath = directory.Combine("report.json");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var launcher = new Launcher(inner: null, _ => true);
        var options = new SelectionRunOptions
        {
            RepositoryRoot = RepoPaths.Root,
            WorkDirectory = directory.Combine("work"),
            RunnerClass = RunnerClass,
            Phases = SelectionPhases.BuildOutcomes | SelectionPhases.License,
            EnginesDirectory = engines,
            PublishDirectory = publish,
            ReportPath = reportPath,
            AgreementRunner = new InProcessAgreementRunner(),
        };

        var result = SelectionRun.Run(options, launcher, stdout, stderr);

        var log = Log(stdout, stderr);
        Assert.Empty(launcher.Requests);
        var report = ParseReport(result);
        foreach (var name in new[] { EngineCatalog.Fixture, SelectionRunOptions.FixturePerturbed })
        {
            var candidate = Assert.Single(result.Candidates, c => c.Candidate == name);
            foreach (var mode in Modes)
            {
                var status = StatusTable.Decide(candidate, mode);
                Assert.True(status.Status == CandidateStatus.NotBuilt, $"{name} is {status.Status} in {mode}, not NotBuilt: {Describe(status.Reasons)}{log}");
                var reason = Assert.Single(status.Reasons);
                Assert.Equal(StatusTable.BuildNotRun, reason.Code);
                Assert.Equal(["build", "reason"], reason.Details.Select(member => member.Key).Order(StringComparer.Ordinal));
                Assert.Equal("server", OptionalText(reason.Details["build"]));
                Assert.StartsWith(SelectionRun.LicensePhaseName + ": ", OptionalText(reason.Details["reason"]), StringComparison.Ordinal);
            }

            var license = Entry(report, name)["license"]!.AsObject();
            Assert.True(license.ContainsKey("server") && license["server"] is null, $"{name}: license.server is {license["server"]?.ToJsonString(Output) ?? "missing"}, not null");
            Assert.Equal("Pass", Text(license["browser"]!["verdict"]));
        }

        AssertRunEnded(result.ExitCode, reportPath, stdout.ToString(), log);
    }

    /// <summary>
    /// FR-037's exit code 1 ("It exits 1 when its report fails validation"; contracts/vehicles-cli.md#vehicles-select-run):
    /// Given a run of the build-outcome phase over <c>fixture</c> alone with a report path, so its report has no
    /// <c>bepu</c>, <c>jolt</c> or <c>rapier</c> candidate and no <c>fixture-perturbed</c>, When the run ends, Then it exits
    /// 1; it wrote the report, on which <c>simcore vehicles select validate-report</c> exits 1 with its <c>path: problem</c>
    /// lines, one of them on <c>candidates</c>; the run printed every one of those lines; and it still printed one
    /// <c>fixture &lt;mode&gt;: …</c> line per mode.
    /// </summary>
    [Fact]
    public void AReportThatFailsValidationExitsOne()
    {
        var fingerprint = FixtureFingerprint();
        using var directory = TempDirectories.Create("selection-invalid-report");
        var engines = directory.Combine("engines");
        var publish = directory.Combine("publish");
        WriteBuiltOutcomes(engines, publish, fingerprint);
        var reportPath = directory.Combine("report.json");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var options = new SelectionRunOptions
        {
            RepositoryRoot = RepoPaths.Root,
            WorkDirectory = directory.Combine("work"),
            RunnerClass = RunnerClass,
            Candidates = [new SelectionCandidate(EngineCatalog.Fixture, EngineCatalog.Fixture)],
            Phases = SelectionPhases.BuildOutcomes,
            EnginesDirectory = engines,
            PublishDirectory = publish,
            ReportPath = reportPath,
            AgreementRunner = new InProcessAgreementRunner(),
        };

        var result = SelectionRun.Run(options, new Launcher(new ChildProcessLauncher(), _ => false), stdout, stderr);

        var log = Log(stdout, stderr);
        Assert.True(result.ExitCode == 1, $"the run exited {result.ExitCode}, not 1{log}");
        Assert.True(File.Exists(reportPath), $"the run wrote no report at {reportPath}{log}");
        var (exit, problemsOut, problemsErr) = SimcoreCli.Run("vehicles", "select", "validate-report", reportPath);
        Assert.True(exit == 1, $"validate-report on the run's report exited {exit}, not 1; stdout: {problemsOut}; stderr: {problemsErr}");
        var problems = Lines(problemsOut);
        Assert.NotEmpty(problems);
        Assert.Contains(problems, problem => problem.StartsWith("candidates", StringComparison.Ordinal));
        var printed = Lines(stdout.ToString());
        Assert.All(problems, problem => Assert.True(Array.IndexOf(printed, problem) >= 0, $"the run did not print the problem \"{problem}\"{log}"));
        Assert.All(Modes, mode => Assert.Contains(printed, line => line.StartsWith($"{EngineCatalog.Fixture} {mode}: ", StringComparison.Ordinal)));
    }

    /// <summary>
    /// FR-037's exit code 2 and contracts/vehicles-cli.md#vehicles-select-run ("<c>MMO_RUNNER_CLASS</c> is required (exit 2
    /// without it)"; contracts/selection-report.md, Fields: "the run refuses to start without it (exit 2)"): Given a run
    /// whose runner class is the row's (<c>unset</c>, <c>empty</c>, <c>whitespace</c>), When <c>SelectionRun.Run</c> runs with
    /// that runner class (an unset one is empty), and <c>simcore vehicles select run --work --engines --publish --out</c> runs
    /// in a fresh process whose <c>MMO_RUNNER_CLASS</c> is the row's (removed for <c>unset</c>), Then each exits 2 with
    /// nothing on stdout and a <c>vehicles select run: </c> line on stderr naming <c>MMO_RUNNER_CLASS</c>; the run asked for
    /// no child; and neither wrote the report or made the work directory.
    /// </summary>
    [Theory]
    [InlineData("unset")]
    [InlineData("empty")]
    [InlineData("whitespace")]
    public void MissingRunnerClassExitsTwo(string row)
    {
        string? value = row switch
        {
            "unset" => null,
            "empty" => string.Empty,
            "whitespace" => "   ",
            _ => throw new ArgumentOutOfRangeException(nameof(row), row, "not a row of this theory"),
        };
        using var directory = TempDirectories.Create("selection-no-runner-class");
        var work = directory.Combine("work");
        var engines = directory.Combine("engines");
        var publish = directory.Combine("publish");
        var reportPath = directory.Combine("report.json");
        Directory.CreateDirectory(engines);
        Directory.CreateDirectory(publish);

        // The library run.
        var launcher = new Launcher(inner: null, _ => true);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var options = new SelectionRunOptions
        {
            RepositoryRoot = RepoPaths.Root,
            WorkDirectory = work,
            RunnerClass = value ?? string.Empty,
            EnginesDirectory = engines,
            PublishDirectory = publish,
            ReportPath = reportPath,
            StatusInputs = StatusInputsFolder,
            AgreementRunner = new InProcessAgreementRunner(),
        };

        var result = SelectionRun.Run(options, launcher, stdout, stderr);

        Assert.Equal(2, result.ExitCode);
        Assert.Empty(launcher.Requests);
        Assert.Equal(string.Empty, stdout.ToString());
        var refusal = Assert.Single(Lines(stderr.ToString()));
        Assert.StartsWith("vehicles select run: ", refusal, StringComparison.Ordinal);
        Assert.Contains("MMO_RUNNER_CLASS", refusal, StringComparison.Ordinal);
        Assert.False(File.Exists(reportPath), "the refused run wrote a report");
        Assert.False(Directory.Exists(work), "the refused run made its work directory");

        // The command, in a fresh process.
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal) { ["MMO_RUNNER_CLASS"] = value };
        var (exit, childStdout, childStderr) = SimcoreCli.RunInFreshProcess(
            RepoPaths.Root,
            environment,
            "vehicles", "select", "run", "--work", work, "--engines", engines, "--publish", publish, "--out", reportPath);

        Assert.True(exit == 2, $"{row}: vehicles select run exited {exit}, not 2; stdout: {childStdout}; stderr: {childStderr}");
        Assert.Equal(string.Empty, childStdout);
        Assert.Contains(
            Lines(childStderr),
            line => line.StartsWith("vehicles select run: ", StringComparison.Ordinal) && line.Contains("MMO_RUNNER_CLASS", StringComparison.Ordinal));
        Assert.False(File.Exists(reportPath), "the refused command wrote a report");
        Assert.False(Directory.Exists(work), "the refused command made its work directory");
    }

    /// <summary>The fixture's fingerprint from its pin file with no <c>--fault</c>, as <c>vehicles identity --engine fixture</c> prints it.</summary>
    internal static string FixtureFingerprint() =>
        EngineIdentityFingerprint.Compute(EngineCatalog.PinFilePath(EngineCatalog.Fixture, RepoPaths.Root), RepoPaths.Root)
            .ToString("x16", CultureInfo.InvariantCulture);

    /// <summary>
    /// Writes <c>&lt;engines&gt;/fixture/outcomes.json</c> (one native <c>server</c> entry) and
    /// <c>&lt;publish&gt;/Fixture/&lt;mode&gt;/outcome.json</c> for every mode, each <c>Built</c> with <paramref name="fingerprint"/>.
    /// </summary>
    internal static void WriteBuiltOutcomes(string engines, string publish, string fingerprint)
    {
        WriteJson(ServerOutcomesPath(engines), new JsonArray(ServerOutcome("Built", fingerprint)));
        for (var i = 0; i < Modes.Length; i++)
        {
            WriteJson(HostOutcomePath(publish, Modes[i]), HostOutcome(Modes[i], "Built", fingerprint, HostSeconds[i]));
        }
    }

    internal static void WriteJson(string path, JsonNode node)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, node.ToJsonString(Output) + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    internal static string ServerOutcomesPath(string engines) => Path.Combine(engines, EngineCatalog.Fixture, "outcomes.json");

    private static string HostOutcomePath(string publish, string mode) => Path.Combine(publish, FixtureHost, mode, "outcome.json");

    /// <summary>A native <c>server</c> build's outcome entry (contracts/selection-report.md#build-outcome-files).</summary>
    internal static JsonObject ServerOutcome(string outcome, string? fingerprint) => new()
    {
        ["build"] = "server",
        ["outcome"] = outcome,
        ["step"] = null,
        ["lastLines"] = new JsonArray(),
        ["seconds"] = ServerSeconds,
        ["fingerprint"] = fingerprint,
        ["compiler"] = "Ubuntu clang version 18.1.3 (1ubuntu1)",
    };

    /// <summary>A host publish's outcome entry in one mode; its <c>build</c> is <c>browser-host &lt;mode&gt;</c>, which a reason names.</summary>
    private static JsonObject HostOutcome(string mode, string outcome, string? fingerprint, double seconds) => new()
    {
        ["build"] = $"browser-host {mode}",
        ["outcome"] = outcome,
        ["step"] = null,
        ["lastLines"] = new JsonArray(),
        ["seconds"] = seconds,
        ["fingerprint"] = fingerprint,
    };

    /// <summary>The outcome file a row of <see cref="AnArtifactWithAnotherFingerprintIsNotBuilt"/> changes, and what it must give.</summary>
    private static ArtifactRow ArtifactRowFor(string row, string fingerprint)
    {
        string PinLine(string recorded) => $"recorded {recorded}; the pin file's is {fingerprint}";
        JsonObject BuildFailed(string build, string step, IEnumerable<string> lastLines) => new()
        {
            ["code"] = "BuildFailed",
            ["details"] = new JsonObject
            {
                ["build"] = build,
                ["step"] = step,
                ["lastLines"] = new JsonArray([.. lastLines.Select(line => (JsonNode)line)]),
            },
        };

        const string Prebuilt = "interp-prebuilt";
        const string HostBuild = "browser-host interp-prebuilt";
        string[] publishLines = [.. Enumerable.Range(71, 50).Select(n => string.Create(CultureInfo.InvariantCulture, $"dotnet publish output line {n} of 120"))];
        return row switch
        {
            "host-other-fingerprint" => new ArtifactRow(
                (_, publish) => WriteJson(HostOutcomePath(publish, Prebuilt), HostOutcome(Prebuilt, "Built", OtherFingerprint, HostSeconds[0])),
                [Prebuilt],
                BuildFailed(HostBuild, "fingerprint", [PinLine(OtherFingerprint)]),
                "browser-host",
                Prebuilt),
            "host-no-fingerprint" => new ArtifactRow(
                (_, publish) =>
                {
                    var outcome = HostOutcome(Prebuilt, "Built", null, HostSeconds[0]);
                    outcome.Remove("fingerprint");
                    WriteJson(HostOutcomePath(publish, Prebuilt), outcome);
                },
                [Prebuilt],
                BuildFailed(HostBuild, "fingerprint", [PinLine("none")]),
                "browser-host",
                Prebuilt),
            "host-null-fingerprint" => new ArtifactRow(
                (_, publish) => WriteJson(HostOutcomePath(publish, Prebuilt), HostOutcome(Prebuilt, "Built", null, HostSeconds[0])),
                [Prebuilt],
                BuildFailed(HostBuild, "fingerprint", [PinLine("none")]),
                "browser-host",
                Prebuilt),
            "host-failed-other-fingerprint" => new ArtifactRow(
                (_, publish) =>
                {
                    var outcome = HostOutcome(Prebuilt, "BuildFailed", OtherFingerprint, HostSeconds[0]);
                    outcome["step"] = "dotnet publish";
                    outcome["lastLines"] = new JsonArray([.. publishLines.Select(line => (JsonNode)line)]);
                    WriteJson(HostOutcomePath(publish, Prebuilt), outcome);
                },
                [Prebuilt],
                BuildFailed(HostBuild, "dotnet publish", publishLines),
                "browser-host",
                Prebuilt),
            "server-other-fingerprint" => new ArtifactRow(
                (engines, _) => WriteJson(ServerOutcomesPath(engines), new JsonArray(ServerOutcome("Built", OtherFingerprint))),
                Modes,
                BuildFailed("server", "fingerprint", [PinLine(OtherFingerprint)]),
                "server",
                null),
            _ => throw new ArgumentOutOfRangeException(nameof(row), row, "not a row of AnArtifactWithAnotherFingerprintIsNotBuilt"),
        };
    }

    /// <summary>
    /// A run of the build-outcome phase over <c>fixture</c> alone, with every outcome file <c>Built</c> with
    /// <paramref name="fingerprint"/> and then changed by <paramref name="mutate"/> (<c>engines</c>, <c>publish</c>).
    /// </summary>
    private static (SelectionRunResult Result, JsonObject Report, string Log) RunBuildOutcomes(string prefix, string fingerprint, Action<string, string>? mutate)
    {
        using var directory = TempDirectories.Create(prefix);
        var engines = directory.Combine("engines");
        var publish = directory.Combine("publish");
        WriteBuiltOutcomes(engines, publish, fingerprint);
        mutate?.Invoke(engines, publish);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var options = new SelectionRunOptions
        {
            RepositoryRoot = RepoPaths.Root,
            WorkDirectory = directory.Combine("work"),
            RunnerClass = RunnerClass,
            Candidates = [new SelectionCandidate(EngineCatalog.Fixture, EngineCatalog.Fixture)],
            Phases = SelectionPhases.BuildOutcomes,
            EnginesDirectory = engines,
            PublishDirectory = publish,
            AgreementRunner = new InProcessAgreementRunner(),
        };

        var result = SelectionRun.Run(options, new Launcher(new ChildProcessLauncher(), _ => false), stdout, stderr);
        return (result, ParseReport(result), Log(stdout, stderr));
    }

    /// <summary>
    /// The report's <c>builds[]</c> entries for <c>fixture</c>: one per outcome file this class writes, the native
    /// <c>server</c> one (mode null, its file's <c>seconds</c> <paramref name="serverSeconds"/>) and the host's per mode, each
    /// with the file's <c>seconds</c>, <paramref name="failedOutcome"/> for the one <paramref name="failedTarget"/> and
    /// <paramref name="failedMode"/> name and <c>Built</c> for every other.
    /// </summary>
    private static void AssertBuildEntries(JsonObject report, string? failedTarget, string? failedMode, string failedOutcome, double serverSeconds)
    {
        var builds = Entry(report, EngineCatalog.Fixture)["builds"]!.AsArray();
        var files = new List<(string Target, string? Mode, double Seconds)> { ("server", null, serverSeconds) };
        files.AddRange(Modes.Select((mode, i) => ("browser-host", (string?)mode, HostSeconds[i])));
        foreach (var (target, mode, seconds) in files)
        {
            var entry = Assert.Single(builds, build => Text(build!["target"]) == target && OptionalText(build!["mode"]) == mode)!;
            var expected = target == failedTarget && mode == failedMode ? failedOutcome : "Built";
            Assert.Equal(expected, Text(entry["outcome"]));
            Assert.Equal(seconds, entry["seconds"]!.GetValue<double>());
        }
    }

    /// <summary>
    /// <c>license-gpl-transitive</c> in the shared run: LicenseBlocked in every mode with exactly one reason,
    /// <c>LicenseNotAllowed</c> naming the input's <c>GPL-3.0-only</c> component, version and expression; its agreement phase
    /// skipped.
    /// </summary>
    private static void AssertLicenseBlocked(SelectionRunInputOutcome shared)
    {
        Assert.Equal("LicenseNotAllowed", RowOf(LicenseInput));
        var (component, version) = GplComponent(LicenseInput);
        var wanted = new JsonObject
        {
            ["code"] = "LicenseNotAllowed",
            ["details"] = new JsonObject { ["component"] = component, ["version"] = version, ["expression"] = "GPL-3.0-only" },
        };
        var statuses = Statuses(InputEntry(shared.Report, LicenseInput));
        Assert.Equal(Modes, statuses.Select(status => Text(status!["mode"])));
        Assert.All(statuses, item =>
        {
            var status = item!;
            Assert.Equal("LicenseBlocked", Text(status["status"]));
            var reason = Assert.Single(Reasons(status));
            Assert.True(JsonNode.DeepEquals(wanted, reason), $"{LicenseInput} in {Text(status["mode"])}: the reason is {reason?.ToJsonString(Output)}, not {wanted.ToJsonString(Output)}");
            AssertAgreementSkipped(status, "LicenseBlocked");
        });
    }

    /// <summary>
    /// A status whose agreement phase was skipped because <paramref name="decided"/> decides every mode: each required
    /// build of its mode <c>NotRun</c> with the reason <c>skipped: &lt;status&gt; decides every mode</c>, no stream compared,
    /// and no <c>BuildNotRun</c> reason (contracts/selection-report.md#statuses).
    /// </summary>
    private static void AssertAgreementSkipped(JsonNode status, string decided)
    {
        var mode = Text(status["mode"]);
        var builds = status["builds"]!.AsArray();
        Assert.Equal(RequiredBuilds[mode], builds.Select(build => Text(build!["build"])));
        Assert.All(builds, item =>
        {
            var build = item!;
            Assert.Equal("NotRun", Text(build["result"]));
            Assert.Equal($"skipped: {decided} decides every mode", OptionalText(build["reason"]));
            AssertStreams(build, named: 0, generated: 0);
        });
        Assert.DoesNotContain(Reasons(status), reason => Text(reason!["code"]) == "BuildNotRun");
    }

    /// <summary>
    /// "Every other candidate is still evaluated": <c>fixture</c>'s twelve checks ran, every candidate and fixture of the
    /// report has a status in every mode, and so does every status input but <paramref name="input"/>.
    /// </summary>
    private static void AssertOthersEvaluated(SelectionRunInputOutcome shared, string input)
    {
        var fixture = Assert.Single(shared.Result.Candidates, candidate => candidate.Candidate == EngineCatalog.Fixture);
        Assert.Equal(12, fixture.Checks.Count);
        Assert.All(fixture.Checks, check => Assert.True(check.Verdict != CheckVerdict.NotRun, $"fixture's {check.Scenario} did not run: {check.NotRunReason}{shared.Log}"));
        var others = AllEntries(shared.Report).Where(entry => OptionalText(entry["input"]) != input).ToArray();
        Assert.Equal(RealCandidates.Length + 2 + FixtureInputs(shared.Report).Count - 1, others.Length);
        Assert.All(others, entry => Assert.Equal(Modes, ModesOf(entry)));
    }

    /// <summary>
    /// A model-fault input's children: a <c>streams record --engine fixture --fault &lt;input&gt; --all</c> before its
    /// <c>vehicles checks</c>, which reads the recorded streams (<c>--streams</c> the record's <c>--out</c>) with the same
    /// <c>--fault</c>.
    /// </summary>
    private static void AssertRecordedFirst(IReadOnlyList<ChildProcessRequest> requests, string input)
    {
        var own = requests.Where(request => request.Candidate == input).ToArray();
        var record = Array.FindIndex(own, request => request.Arguments.Take(2).SequenceEqual(["streams", "record"], StringComparer.Ordinal));
        var checks = Array.FindIndex(own, request => request.Arguments.Take(2).SequenceEqual(["vehicles", "checks"], StringComparer.Ordinal));
        Assert.True(record >= 0, $"{input}: no streams record child; its children were {string.Join("; ", own.Select(r => string.Join(' ', r.Arguments)))}");
        Assert.True(checks > record, $"{input}: its vehicles checks child is not after its streams record child");
        var recordArguments = own[record].Arguments;
        Assert.Equal(EngineCatalog.Fixture, ValueOf(recordArguments, "--engine"));
        Assert.Equal(input, ValueOf(recordArguments, "--fault"));
        Assert.Contains("--all", recordArguments);
        var checksArguments = own[checks].Arguments;
        Assert.Equal(input, ValueOf(checksArguments, "--fault"));
        Assert.Equal(ValueOf(recordArguments, "--out"), ValueOf(checksArguments, "--streams"));
    }

    /// <summary>Whether <paramref name="input"/> is a model fault of the fixture that changes its identity, whose streams the run records first.</summary>
    private static bool IsModelFault(string input) =>
        FaultCodes.TryParse(input, out var code) && code != FaultCode.None && !EngineIdentityFingerprint.PreservesIdentity(input);

    /// <summary>The committed inputs' names, in ordinal order.</summary>
    private static string[] CommittedInputs() =>
        [.. Directory.GetDirectories(StatusInputsFolder).Select(directory => Path.GetFileName(directory)).Order(StringComparer.Ordinal)];

    private static string InputFolder(string input) => RepoPaths.Combine("simcore", "vehicles", "fixtures", "statuses", input);

    private static string ReadInputFile(string input, string file) => RepoPaths.ReadAllText("simcore", "vehicles", "fixtures", "statuses", input, file);

    /// <summary>
    /// The FR-037 row an input exists for: the first reason of the first mode its <c>expected.json</c> does not give as
    /// Qualified, or <see cref="Qualified"/>, the "None of the above" row, when it gives every mode as Qualified.
    /// </summary>
    private static string RowOf(string input)
    {
        var expected = JsonNode.Parse(ReadInputFile(input, "expected.json"))!;
        foreach (var status in expected["statuses"]!.AsArray())
        {
            if (Text(status!["status"]) != Qualified)
            {
                return FirstCode(status) ?? "(a status with no reason)";
            }
        }

        return Qualified;
    }

    /// <summary>The committed folder's one input for <paramref name="row"/>.</summary>
    private static string InputFor(string row)
    {
        var matches = CommittedInputs().Where(input => RowOf(input) == row).ToArray();
        Assert.True(matches.Length == 1, $"simcore/vehicles/fixtures/statuses/ must hold exactly one input for FR-037's {row} row; it holds {matches.Length}: {string.Join(", ", matches)}");
        return matches[0];
    }

    /// <summary>An input's <c>expected.json</c> statuses, <c>@fixture-identity</c> replaced by the fixture's identity line.</summary>
    private static JsonArray ExpectedStatuses(string input, string fixtureIdentity)
    {
        var expected = JsonNode.Parse(ReadInputFile(input, "expected.json"))!;
        Substitute(expected, fixtureIdentity);
        return expected["statuses"]!.AsArray();
    }

    /// <summary>Replaces every string <c>@fixture-identity</c> under <paramref name="node"/> by <paramref name="identity"/>.</summary>
    private static void Substitute(JsonNode? node, string identity)
    {
        switch (node)
        {
            case JsonObject members:
                foreach (var name in members.Select(member => member.Key).ToArray())
                {
                    if (IsIdentityToken(members[name]))
                    {
                        members[name] = identity;
                    }
                    else
                    {
                        Substitute(members[name], identity);
                    }
                }

                break;
            case JsonArray elements:
                for (var i = 0; i < elements.Count; i++)
                {
                    if (IsIdentityToken(elements[i]))
                    {
                        elements[i] = identity;
                    }
                    else
                    {
                        Substitute(elements[i], identity);
                    }
                }

                break;
        }
    }

    private static bool IsIdentityToken(JsonNode? node) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && text == FixtureIdentityToken;

    /// <summary>Each status's <c>mode</c>, <c>status</c> and <c>reasons</c>: what an <c>expected.json</c> states.</summary>
    private static JsonArray Project(JsonArray statuses) => new JsonArray([.. statuses.Select(status => (JsonNode)new JsonObject
    {
        ["mode"] = status!["mode"]?.DeepClone(),
        ["status"] = status!["status"]?.DeepClone(),
        ["reasons"] = status!["reasons"]?.DeepClone(),
    })]);

    /// <summary>The single component of the input's files whose expression is <c>GPL-3.0-only</c>, by name and version.</summary>
    private static (string Component, string Version) GplComponent(string input)
    {
        var found = new HashSet<(string Component, string Version)>();
        foreach (var file in Directory.GetFiles(InputFolder(input), "*.json", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(file) == "expected.json")
            {
                continue;
            }

            foreach (var member in Objects(JsonNode.Parse(ReadOnlyText(file))))
            {
                if (StringMember(member, "expression") == "GPL-3.0-only"
                    && (StringMember(member, "name") ?? StringMember(member, "component")) is { } name
                    && StringMember(member, "version") is { } version)
                {
                    found.Add((name, version));
                }
            }
        }

        Assert.True(found.Count == 1, $"{input} must hold exactly one GPL-3.0-only component; it holds {found.Count}: {string.Join(", ", found)}");
        return found.Single();
    }

    /// <summary>Every outcome entry of the input's <c>outcome.json</c> and <c>outcomes.json</c> files.</summary>
    private static List<JsonObject> CommittedOutcomes(string input)
    {
        var entries = new List<JsonObject>();
        foreach (var file in Directory.GetFiles(InputFolder(input), "*.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            switch (Path.GetFileName(file))
            {
                case "outcome.json":
                    entries.Add(JsonNode.Parse(ReadOnlyText(file))!.AsObject());
                    break;
                case "outcomes.json":
                    entries.AddRange(JsonNode.Parse(ReadOnlyText(file))!.AsArray().Select(entry => entry!.AsObject()));
                    break;
            }
        }

        return entries;
    }

    /// <summary>Every committed <c>simcore/vehicles/streams/*/*.mmrs</c> by repository path, in path order, with its trailer checksum.</summary>
    private static (string Path, string Checksum)[] CommittedStreamChecksums()
    {
        var streams = new List<(string Path, string Checksum)>();
        foreach (var engineDirectory in Directory.GetDirectories(RepoPaths.Combine("simcore", "vehicles", "streams")))
        {
            var engine = Path.GetFileName(engineDirectory);
            foreach (var file in Directory.GetFiles(engineDirectory, "*.mmrs"))
            {
                var name = Path.GetFileName(file);
                using var stream = RepoPaths.OpenRead("simcore", "vehicles", "streams", engine, name);
                var trailer = new byte[8];
                stream.Seek(-8, SeekOrigin.End);
                stream.ReadExactly(trailer);
                streams.Add(($"simcore/vehicles/streams/{engine}/{name}", BinaryPrimitives.ReadUInt64LittleEndian(trailer).ToString("x16", CultureInfo.InvariantCulture)));
            }
        }

        return [.. streams.OrderBy(stream => stream.Path, StringComparer.Ordinal)];
    }

    private static string ReadOnlyText(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static IEnumerable<JsonObject> Objects(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject members:
                yield return members;
                foreach (var member in members)
                {
                    foreach (var inner in Objects(member.Value))
                    {
                        yield return inner;
                    }
                }

                break;
            case JsonArray elements:
                foreach (var element in elements)
                {
                    foreach (var inner in Objects(element))
                    {
                        yield return inner;
                    }
                }

                break;
        }
    }

    private static string? StringMember(JsonObject members, string name) =>
        members.TryGetPropertyValue(name, out var value) && value is JsonValue text && text.TryGetValue<string>(out var result) ? result : null;

    /// <summary>The report the run made, as JSON.</summary>
    private static JsonObject ParseReport(SelectionRunResult result) => JsonNode.Parse(result.Report!.ToJson())!.AsObject();

    /// <summary>The <c>candidates[]</c> or <c>fixtures[]</c> entry named <paramref name="name"/>.</summary>
    private static JsonObject Entry(JsonObject report, string name) =>
        Assert.Single(report["candidates"]!.AsArray().Concat(report["fixtures"]!.AsArray()), entry => Text(entry!["candidate"]) == name)!.AsObject();

    private static JsonArray FixtureInputs(JsonObject report) => report["fixtureInputs"]!.AsArray();

    private static JsonNode InputEntry(JsonObject report, string input) =>
        Assert.Single(FixtureInputs(report), entry => Text(entry!["input"]) == input)!;

    /// <summary>Every candidate, fixture and status input entry of the report.</summary>
    private static JsonNode[] AllEntries(JsonObject report) =>
        [.. report["candidates"]!.AsArray().Concat(report["fixtures"]!.AsArray()).Concat(FixtureInputs(report)).Select(entry => entry!)];

    private static JsonArray Statuses(JsonNode entry) => entry["statuses"]!.AsArray();

    private static string[] ModesOf(JsonNode entry) => [.. Statuses(entry).Select(status => Text(status!["mode"]))];

    private static JsonArray Reasons(JsonNode? status) => status!["reasons"]!.AsArray();

    private static string? FirstCode(JsonNode? status) =>
        status?["reasons"] is JsonArray { Count: > 0 } reasons ? OptionalText(reasons[0]!["code"]) : null;

    private static void AssertStreams(JsonNode build, int named, int generated)
    {
        var streams = build["streams"]!;
        Assert.Equal(named, streams["named"]!.GetValue<int>());
        Assert.Equal(generated, streams["generated"]!.GetValue<int>());
    }

    /// <summary>
    /// FR-037's exit code, on the production exit path (contracts/vehicles-cli.md#vehicles-select-run: the run writes its
    /// report, validates it, prints its <c>path: problem</c> lines and exits 1 when it fails, else 0, "every candidate has a
    /// status in every mode"): the shared run wrote its report; <c>SelectionReportValidator</c> and <c>simcore vehicles
    /// select validate-report</c> find exactly <see cref="ProblemsUntilT119"/> in it, which the run printed; and the run
    /// exited 0 when that list is empty, else 1. So every other rule of the report holds on the real run's report, one
    /// status per candidate, fixture and status input in every mode and one result per required build of the mode among
    /// them, and from tasks.md T119 on, which empties the list, the run exits 0.
    /// </summary>
    private static void AssertExitedZero(SelectionRunInputOutcome shared)
    {
        AssertRunEnded(shared.Result.ExitCode, shared.ReportPath, shared.Stdout, shared.Log);
        var (exit, stdout, stderr) = SimcoreCli.Run("vehicles", "select", "validate-report", shared.ReportPath);
        Assert.True(exit == shared.Result.ExitCode, $"validate-report on the shared run's report exited {exit}, not {shared.Result.ExitCode}; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(ProblemsUntilT119, Lines(stdout));
    }

    /// <summary>
    /// <see cref="AssertExitedZero"/> for a run of its own: its written report's problems are exactly
    /// <see cref="ProblemsUntilT119"/>, which it printed, and it exited 0 when there are none, else 1.
    /// </summary>
    private static void AssertRunEnded(int exitCode, string reportPath, string stdout, string log)
    {
        Assert.True(File.Exists(reportPath), $"the run wrote no report at {reportPath}{log}");
        var problems = SelectionReportValidator.ValidateUtf8(File.ReadAllBytes(reportPath));
        Assert.True(
            problems.SequenceEqual(ProblemsUntilT119, StringComparer.Ordinal),
            $"the run's report has the problems{Environment.NewLine}  {string.Join(Environment.NewLine + "  ", problems)}{Environment.NewLine}not exactly{Environment.NewLine}  {string.Join(Environment.NewLine + "  ", ProblemsUntilT119)}{log}");
        var printed = Lines(stdout);
        Assert.All(problems, problem => Assert.True(Array.IndexOf(printed, problem) >= 0, $"the run did not print \"{problem}\"{log}"));
        var expectedExit = ProblemsUntilT119.Length == 0 ? 0 : 1;
        Assert.True(exitCode == expectedExit, $"the run exited {exitCode}, not {expectedExit}{log}");
    }

    /// <summary>
    /// A framework-dependent server publish of a build that adds no package, as the fixture's is: <c>simcore.deps.json</c>
    /// with its one project and <c>simcore.runtimeconfig.json</c> on <c>Microsoft.NETCore.App</c> 10.0.0.
    /// </summary>
    private static void WriteServerPublish(string folder)
    {
        WriteJson(Path.Combine(folder, "simcore.deps.json"), new JsonObject
        {
            ["runtimeTarget"] = new JsonObject { ["name"] = ".NETCoreApp,Version=v10.0", ["signature"] = string.Empty },
            ["targets"] = new JsonObject { [".NETCoreApp,Version=v10.0"] = new JsonObject { ["simcore/1.0.0"] = new JsonObject() } },
            ["libraries"] = new JsonObject { ["simcore/1.0.0"] = new JsonObject { ["type"] = "project", ["serviceable"] = false, ["sha512"] = string.Empty } },
        });
        WriteJson(Path.Combine(folder, "simcore.runtimeconfig.json"), new JsonObject
        {
            ["runtimeOptions"] = new JsonObject
            {
                ["tfm"] = "net10.0",
                ["framework"] = new JsonObject { ["name"] = "Microsoft.NETCore.App", ["version"] = "10.0.0" },
            },
        });
    }

    /// <summary>
    /// A browser host's publish of a build that adds no package: <c>project.assets.json</c> whose browser target holds only
    /// its project and whose one download dependency is the WebAssembly runtime pack, and the boot manifest
    /// <c>wwwroot/_framework/dotnet.js</c> (.NET 10's loader with the manifest between its markers) listing the core.
    /// </summary>
    private static void WriteBrowserPublish(string folder)
    {
        WriteJson(Path.Combine(folder, "project.assets.json"), new JsonObject
        {
            ["version"] = 3,
            ["targets"] = new JsonObject
            {
                ["net10.0"] = new JsonObject { ["MmoEngine.SimCore/1.0.0"] = new JsonObject { ["type"] = "project" } },
                ["net10.0/browser-wasm"] = new JsonObject { ["MmoEngine.SimCore/1.0.0"] = new JsonObject { ["type"] = "project" } },
            },
            ["libraries"] = new JsonObject { ["MmoEngine.SimCore/1.0.0"] = new JsonObject { ["type"] = "project" } },
            ["project"] = new JsonObject
            {
                ["version"] = "1.0.0",
                ["frameworks"] = new JsonObject
                {
                    ["net10.0"] = new JsonObject
                    {
                        ["targetAlias"] = "net10.0",
                        ["downloadDependencies"] = new JsonArray(new JsonObject
                        {
                            ["name"] = "Microsoft.NETCore.App.Runtime.Mono.browser-wasm",
                            ["version"] = "[10.0.0, 10.0.0]",
                        }),
                    },
                },
            },
        });
        var manifest = new JsonObject
        {
            ["mainAssemblyName"] = "MmoEngine.SimCore.Vehicles.Fixture.Host",
            ["resources"] = new JsonObject
            {
                ["coreAssembly"] = new JsonArray(new JsonObject { ["virtualPath"] = "System.Private.CoreLib.wasm", ["name"] = "System.Private.CoreLib.wasm" }),
                ["assembly"] = new JsonArray(new JsonObject { ["virtualPath"] = "MmoEngine.SimCore.wasm", ["name"] = "MmoEngine.SimCore.wasm" }),
            },
        };
        var loader = Path.Combine(folder, "wwwroot", "_framework", "dotnet.js");
        Directory.CreateDirectory(Path.GetDirectoryName(loader)!);
        File.WriteAllText(loader, $"//! Licensed to the .NET Foundation under one or more agreements.\nvar e=/*json-start*/{manifest.ToJsonString()}/*json-end*/;\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    /// <summary>A string member's value; <c>(null)</c> for JSON null or a missing member.</summary>
    private static string Text(JsonNode? node) => node is null ? "(null)" : node.GetValue<string>();

    /// <summary>A string member's value, or null for JSON null or a missing member.</summary>
    private static string? OptionalText(JsonNode? node) => node?.GetValue<string>();

    private static string? ValueOf(IReadOnlyList<string> arguments, string option)
    {
        for (var i = 0; i + 1 < arguments.Count; i++)
        {
            if (arguments[i] == option)
            {
                return arguments[i + 1];
            }
        }

        return null;
    }

    private static JsonNode ReasonNode(StatusReason reason) => new JsonObject { ["code"] = reason.Code, ["details"] = reason.Details.DeepClone() };

    /// <summary>Reasons as <c>code {details}</c>, joined by <c>; </c>, for comparisons and failure messages.</summary>
    private static string Describe(IEnumerable<StatusReason> reasons) =>
        string.Join("; ", reasons.Select(reason => $"{reason.Code} {reason.Details.ToJsonString()}"));

    private static string[] Lines(string text) => [.. text.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0)];

    internal static string Log(StringWriter stdout, StringWriter stderr) =>
        $"{Environment.NewLine}stdout:{Environment.NewLine}{stdout}{Environment.NewLine}stderr:{Environment.NewLine}{stderr}";

    [GeneratedRegex("^[0-9a-f]{16}$", RegexOptions.CultureInvariant)]
    private static partial Regex Hex16();

    /// <summary>
    /// A row of <see cref="AnArtifactWithAnotherFingerprintIsNotBuilt"/>: how it changes the outcome files
    /// (<c>engines</c>, <c>publish</c>), the modes it makes NotBuilt, the reason it gives there, and the <c>builds[]</c>
    /// entry it makes <c>BuildFailed</c>.
    /// </summary>
    private sealed record ArtifactRow(Action<string, string> Mutate, string[] Modes, JsonObject Reason, string Target, string? Mode);

    /// <summary>
    /// The run's seam for every child: records each request, starts none when <c>inner</c> is null or the request is one
    /// <c>refuses</c> names (it "exits" 2 naming itself), and hands every other to <c>inner</c>.
    /// </summary>
    internal sealed class Launcher(IChildProcessLauncher? inner, Func<ChildProcessRequest, bool> refuses) : IChildProcessLauncher
    {
        public ConcurrentQueue<ChildProcessRequest> Requests { get; } = new();

        public ChildProcessResult Run(ChildProcessRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            Requests.Enqueue(request);
            return inner is null || refuses(request)
                ? new ChildProcessResult(2, string.Empty, $"not started: SelectionRunInputTests starts no {request.Phase} child for {request.Candidate}\n", TimedOut: false)
                : inner.Run(request);
        }
    }
}

/// <summary>
/// What <see cref="SelectionRunInputTests"/>' shared run gave: the run's result and report, its output, every child it
/// asked for in order, and the fixture's fingerprint its outcome files carry.
/// </summary>
public sealed record SelectionRunInputOutcome(
    SelectionRunResult Result,
    JsonObject Report,
    string ReportPath,
    string Stdout,
    string Stderr,
    IReadOnlyList<ChildProcessRequest> Requests,
    string FixtureFingerprint)
{
    /// <summary>The fixture's identity line, <c>fixture fixture-1 &lt;fingerprint&gt;</c>, which <c>@fixture-identity</c> stands for.</summary>
    public string FixtureIdentity => $"fixture fixture-1 {FixtureFingerprint}";

    /// <summary>The run's output, for failure messages.</summary>
    public string Log => $"{Environment.NewLine}stdout:{Environment.NewLine}{Stdout}{Environment.NewLine}stderr:{Environment.NewLine}{Stderr}";
}

/// <summary>
/// <see cref="SelectionRunInputTests"/>' shared run, made once, on first use: the selection run of the default candidates
/// (<c>bepu</c>, <c>jolt</c>, <c>rapier</c>, <c>fixture</c>, <c>fixture-perturbed</c>) with every phase,
/// <c>--status-inputs</c> the committed <c>simcore/vehicles/fixtures/statuses/</c>, the in-process agreement runner, the
/// production child-process launcher behind a recorder that starts no server-checks, lock-test or allocation-evidence
/// child for <c>bepu</c>, <c>jolt</c> or <c>rapier</c>, and outcome files <c>Built</c> with the fixture's fingerprint computed at test time. Its
/// report path (<c>--out</c>) is a file of its directory, so the run writes and validates its report and exits as
/// <c>vehicles select run</c> does; the tests read the report it made (<c>SelectionRunResult.Report</c>) and check the
/// written one. Its work directory is a <see cref="TempDirectories"/> directory, deleted with the fixture.
/// </summary>
public sealed class SelectionRunInputRun : IDisposable
{
    private readonly TempDirectory _directory = TempDirectories.Create("selection-input-run");
    private readonly Lazy<SelectionRunInputOutcome> _outcome;

    /// <summary>A shared run that starts on first use.</summary>
    public SelectionRunInputRun() => _outcome = new Lazy<SelectionRunInputOutcome>(Start);

    /// <summary>The shared run's outcome, running it on first use.</summary>
    public SelectionRunInputOutcome Value => _outcome.Value;

    /// <inheritdoc/>
    public void Dispose() => _directory.Dispose();

    private SelectionRunInputOutcome Start()
    {
        var fingerprint = SelectionRunInputTests.FixtureFingerprint();
        var engines = _directory.Combine("engines");
        var publish = _directory.Combine("publish");
        SelectionRunInputTests.WriteBuiltOutcomes(engines, publish, fingerprint);
        string[] realCandidates = [EngineCatalog.Bepu, EngineCatalog.Jolt, EngineCatalog.Rapier];
        string[] serverSidePhases = [SelectionRun.ServerChecksPhase, SelectionRun.LockTestPhase, SelectionRun.AllocationEvidencePhase];
        var launcher = new SelectionRunInputTests.Launcher(
            new ChildProcessLauncher(SimcoreCli.ShippedSimcore),
            request => Array.IndexOf(realCandidates, request.Candidate) >= 0 && Array.IndexOf(serverSidePhases, request.Phase) >= 0);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var reportPath = _directory.Combine("report.json");
        var options = new SelectionRunOptions
        {
            RepositoryRoot = RepoPaths.Root,
            WorkDirectory = _directory.Combine("work"),
            RunnerClass = SelectionRunInputTests.RunnerClass,
            EnginesDirectory = engines,
            PublishDirectory = publish,
            StatusInputs = SelectionRunInputTests.StatusInputsFolder,
            ReportPath = reportPath,
            AgreementRunner = new InProcessAgreementRunner(),
        };

        var result = SelectionRun.Run(options, launcher, stdout, stderr);

        var report = JsonNode.Parse(result.Report!.ToJson())!.AsObject();
        return new SelectionRunInputOutcome(result, report, reportPath, stdout.ToString(), stderr.ToString(), [.. launcher.Requests], fingerprint);
    }
}
