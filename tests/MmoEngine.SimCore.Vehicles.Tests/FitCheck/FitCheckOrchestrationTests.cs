using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.FitCheck;
using MmoEngine.SimCore.Vehicles.Selection.Orchestration;
using MmoEngine.SimCore.Vehicles.Selection.Report;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Server.Checks;
using MmoEngine.SimCore.Vehicles.Tests.Selection;

namespace MmoEngine.SimCore.Vehicles.Tests.FitCheck;

/// <summary>
/// The fit check in the selection's orchestration (specs/016-vehicle-physics-selection/contracts/selection-report.md
/// #fit-check, phase 1 of "How the report is produced" and the <c>fitCheck</c> and <c>license</c> fields;
/// contracts/decision-record.md, <c>amendmentCandidates[]</c>; FR-030, FR-031, FR-037; tasks.md T114, T115, T119).
/// US6 scenario 2: "Given a committed fit-check fixture in which one criterion fails, one fixture per criterion, When the
/// selection's orchestration runs with it, Then Rapier's status is NotTested (<c>FitCheckFailed</c>) with that criterion
/// as the reason. The other candidates are decided as usual, and the run exits 0." US6 scenario 3: "Given a committed
/// fit-check fixture in which every criterion passes, When the selection's orchestration runs with it, Then it schedules
/// Rapier for every scenario, agreement check and measurement that Bepu and Jolt get. Rapier's report entries have the
/// same shape as theirs." With the orchestration half of the US6 Independent Test.
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contracts and <c>SelectionRunInputTests</c>, settled here for tasks.md T119, in
/// <c>MmoEngine.SimCore.Vehicles.Selection.Orchestration</c>:
/// </para>
/// <list type="bullet">
/// <item><c>SelectionRunOptions</c> gains init-only <c>string? FitCheckInput</c>: the fit-check input file phase 1 reads
/// for the candidate whose engine is <c>rapier</c>, opened read-only, in process (phase 1 starts no child process). The
/// scenario tests name one of the committed fixtures, and tasks.md T175 replaces the input with <c>vehicles fitcheck</c>.
/// T119 settled the rest, which <see cref="WithoutPhaseOneRapierIsNotTestedWithEveryCriterion"/> and the malformed-input
/// tests pin: with no input, or with phase 1 left out of the run's phases, phase 1 does not run, every criterion is a
/// fail, not evaluated, and Rapier is NotTested (<c>FitCheckFailed</c>) in every mode, since a fit check that did not
/// run passed none of the six (FR-030); an input that cannot be read or is not the contract's shape stops the run
/// before its first phase with exit 2.</item>
/// <item>A fit-check input, <c>simcore/vehicles/fixtures/fitcheck/&lt;name&gt;.json</c>, is
/// <c>{"order": ["c","b","d","f","a","e"], "criteria": {"a": {"verdict", "notEvaluated", "evidence"}, …, "f": …},
/// "license": {"server": &lt;license result&gt;, "browser": &lt;license result&gt;}}</c>: <c>order</c> and
/// <c>criteria</c> are the report's <c>fitCheck</c> member as contracts/selection-report.md#fit-check gives it, and
/// <c>license</c> is criterion (c)'s scan of both targets, each target the shape of contracts/license-scan.md#output that
/// <c>LicenseResult.ToJson()</c> writes (<c>blocked[]</c> items <c>{component, expression, reason, version}</c>,
/// <c>boundary[]</c>, <c>componentCount</c>, <c>verdict</c>). <c>fail-&lt;x&gt;.json</c> fails exactly criterion x
/// (<c>verdict</c> <c>fail</c>, <c>notEvaluated</c> false) and passes the other five, the Given's "one criterion fails";
/// so in <c>fail-c.json</c> criteria (a) and (e) pass, unlike research R12's expected real verdicts, which T175's
/// command records. <c>fail-c.json</c>'s <c>license</c> is <c>Blocked</c> on both targets with exactly one blocked
/// component, <c>foldhash</c> <c>0.2.0</c> <c>Zlib</c> (reason <c>LicenseNotAllowed</c>); every other input's is
/// <c>Pass</c> on both targets with no blocked component, as criterion (c) passing says. <c>all-pass.json</c> passes all
/// six. Every <c>evidence</c> is a non-blank string with no absolute path.</item>
/// <item>Phase 1 (<c>SelectionPhases.FitCheck</c>) runs for Rapier only, first: Rapier's report <c>fitCheck</c> is the
/// input's <c>order</c> and <c>criteria</c>, and its <c>license</c> entry is the input's <c>license</c>, both targets
/// (read into <c>LicenseResult</c>, so <c>StatusTable</c> adds one <c>LicenseNotAllowed</c> reason per blocked
/// component; the license phase does not scan Rapier again). <c>CandidateResult.FailedCriteria</c> is every failed
/// criterion in the input's order. With any failure Rapier is NotTested in every mode and nothing after phase 1 runs for
/// it: no child process and no agreement runner call names it.</item>
/// <item><c>SelectionRunResult</c> gains init-only <c>IReadOnlyList&lt;CandidatePlan&gt; Plan</c> (empty for a run that
/// did not start): the orchestrator's schedule, one entry per <c>SelectionRunOptions.Candidates</c> entry in the run's
/// order, made once phase 1 has run and before phase 2. <c>CandidatePlan</c> has <c>string Candidate</c>,
/// <c>SelectionPhases Phases</c>, <c>IReadOnlyList&lt;string&gt; Scenarios</c>, <c>IReadOnlyList&lt;PlannedBuild&gt;
/// Agreement</c> and <c>IReadOnlyList&lt;PlannedMeasurement&gt; Measurements</c>; <c>PlannedBuild</c> has <c>string
/// Mode</c> and <c>string Build</c>; <c>PlannedMeasurement</c> has <c>string Measurement</c> (<c>server</c>,
/// <c>download</c>, <c>startup</c> or <c>stepCost</c>), <c>string? Mode</c>, <c>string? Runtime</c> (<c>node</c> or
/// <c>chromium-worker</c>) and <c>int? Vehicles</c>.</item>
/// <item>The plan's rules. <c>Phases</c> is the options' phases, <c>FitCheck</c> kept for Rapier only and taken out for
/// every other candidate; a Rapier whose fit check failed has <c>FitCheck</c> alone and empty lists, and one whose phase 1
/// did not run the run's <c>FitCheck</c> and <c>License</c> and empty lists. <c>Scenarios</c> is
/// US1 scenarios 1 to 11 when <c>ServerChecks</c> is planned, then <c>US1.12</c> when <c>LockTest</c> is: the report's
/// <c>checks[]</c> scenarios. <c>Agreement</c>, when <c>Agreement</c> is planned, is every mode in the report's mode order
/// with each of its required builds in FR-018's order. <c>Measurements</c>, when <c>Measurements</c> is planned, is FR-023's
/// server benchmarks at 1, 16, 64 and 256 vehicles (mode and runtime null) and, per mode, FR-024's <c>download</c> and
/// <c>startup</c> (runtime and vehicles null) and <c>stepCost</c> in <c>node</c> and <c>chromium-worker</c> at 1, 16 and
/// 64 vehicles, each once (these tests compare them as a set). A phase a candidate later skips (an earlier status
/// decides every mode, or the phase is not built yet in this slice) goes to its <c>SkippedPhases</c> and stays in its
/// plan. The plan is derived from the run's phases by the rules the run's phases follow, so scenario 3's scenario and
/// agreement halves are checked against the children and agreement runner calls the run makes, not the plan alone; its
/// measurement half has no run to check until the measurement phase exists (tasks.md T170), so it is planned for slice 2
/// (tasks.md T168a, <c>SelectionRunMeasurementTests.RapierIsMeasuredLikeBepuAndJolt</c>), and here only the plan's
/// measurements are compared.</item>
/// </list>
/// <para>
/// Every run here goes through <c>SelectionRun.Run</c> with in-process fakes (<see cref="PhaseFakes"/>,
/// <see cref="RecordingAgreementRunner"/>), never a real engine, a real build or a child process: real engines' verdicts
/// are evidence, never a test assertion (tasks.md, test conventions). The fakes answer every child the run starts after
/// phase 1 with a passing, engine-neutral result: <c>vehicles checks</c> writes US1 scenarios 1 to 11 and
/// <c>coverage</c> passing to its <c>--json</c> file, <c>vehicles lockcount</c> and <c>vehicles allocation</c> print
/// their summary line with no lock call and no byte, <c>agreement prepare</c> writes a manifest of one committed and one
/// generated stream, <c>agreement compare</c> writes every <c>--require</c> build <c>Match</c>, and
/// <c>vehicles divergence</c> writes no result; any other child exits 2. The fakes read only <c>--engine</c>,
/// <c>--json</c>, <c>--work</c> and <c>--require</c>, and the files they write are the ones T078, T095 and T113 read:
/// <c>&lt;work&gt;/manifest.json</c> <c>streams[].origin</c>, <c>&lt;work&gt;/report/agreement.json</c> <c>builds[]</c> and
/// <c>&lt;work&gt;/report/divergence.json</c>.
/// </para>
/// <para>
/// The fit-check runs (<see cref="FitCheckOrchestrationRuns"/>, one per input, each made once) have the default
/// candidates, every phase, a report path (so the run writes and validates its report and exits as
/// <c>vehicles select run</c> does) and outcome files this class writes: the fixture's as <c>SelectionRunInputTests</c>
/// writes them and Bepu's host publish <c>Built</c> in every mode, each with the fingerprint
/// <c>EngineIdentityFingerprint.Compute</c> gives at test time for the engine's pin file, never a committed value. Jolt
/// and Rapier have no outcome file, so both are NotBuilt once scheduled. A failed fit check's "other candidates are
/// decided as usual" is checked against the <c>all-pass</c> run: each other candidate's report entry, plan and children
/// are those it has there. Scenario 3's report entries come from a run of Bepu, Jolt and Rapier alone with every phase
/// but the build outcomes (so no pin file or outcome file decides a status), whose report the run makes but does not
/// write, since a report of three candidates is not a selection report validation accepts.
/// </para>
/// </remarks>
public sealed class FitCheckOrchestrationTests : IClassFixture<FitCheckOrchestrationRuns>
{
    /// <summary>The input in which every criterion passes.</summary>
    internal const string AllPass = "all-pass";

    /// <summary>The report's build modes, in its order.</summary>
    internal static readonly string[] Modes = ["interp-prebuilt", "interp-relinked", "aot"];

    /// <summary>The seconds each <c>Built</c> host publish of Bepu takes, per mode.</summary>
    internal static readonly double[] HostSeconds = [61.5, 62.25, 88.75];

    /// <summary>The fit check's criteria in their order (research R12).</summary>
    private static readonly string[] CriterionOrder = ["c", "b", "d", "f", "a", "e"];

    /// <summary>The license targets, in the report's order.</summary>
    private static readonly string[] LicenseTargets = ["server", "browser"];

    /// <summary>Every candidate but Rapier, each of which a failed fit check leaves as it is.</summary>
    private static readonly string[] OtherCandidates = [EngineCatalog.Bepu, EngineCatalog.Jolt, EngineCatalog.Fixture, SelectionRunOptions.FixturePerturbed];

    /// <summary>The three real candidates, in the report's order.</summary>
    private static readonly string[] RealCandidates = [EngineCatalog.Bepu, EngineCatalog.Jolt, EngineCatalog.Rapier];

    /// <summary>US1 scenarios 1 to 12, the report's <c>checks[]</c> scenarios.</summary>
    private static readonly string[] ExpectedScenarios =
        ["US1.1", "US1.2", "US1.3", "US1.4", "US1.5", "US1.6", "US1.7", "US1.8", "US1.9", "US1.10", "US1.11", "US1.12"];

    /// <summary>Every mode's required builds in FR-018's order, the modes in the report's order.</summary>
    private static readonly (string Mode, string Build)[] ExpectedAgreement =
    [
        ("interp-prebuilt", "node-interp"),
        ("interp-prebuilt", "node-interp-nojit"),
        ("interp-prebuilt", "chromium-worker"),
        ("interp-relinked", "node-interp-relinked"),
        ("interp-relinked", "node-interp-relinked-nojit"),
        ("interp-relinked", "chromium-worker-relinked"),
        ("aot", "node-aot"),
        ("aot", "chromium-worker-aot"),
    ];

    /// <summary>
    /// The members of a report entry that the fakes' results decide, equal for every real candidate the fakes ran:
    /// everything but the candidate's name, identity, fit check, builds, license, parallel evidence and vector pin.
    /// </summary>
    private static readonly string[] FakedMembers =
        ["checks", "lock", "allocation", "coverage", "statuses", "divergence", "server", "serverReason", "browser"];

    /// <summary>The phases of scenario 3's fakes run: every phase but the build outcomes.</summary>
    private const SelectionPhases FakedPhases = SelectionPhases.All & ~SelectionPhases.BuildOutcomes;

    /// <summary>The row of a run given no fit-check input.</summary>
    private const string NoInput = "no-input";

    /// <summary>The row of a run whose phases leave out the fit check.</summary>
    private const string PhaseLeftOut = "phase-left-out";

    /// <summary>The malformed row of an input that is not JSON.</summary>
    private const string NotJson = "not-json";

    /// <summary>The malformed row of an input path with no file.</summary>
    private const string MissingFile = "missing-file";

    /// <summary>The malformed row of an empty input path, which the file system cannot open.</summary>
    private const string EmptyPath = "empty-path";

    /// <summary>The malformed row of an input path holding a NUL character, which the file system cannot open.</summary>
    private const string NulInPath = "nul-in-path";

    /// <summary>
    /// The malformed row of an input whose criterion (c) passes while its own scan blocks a component on the server: run
    /// as given, it would schedule Rapier for every phase and then find it LicenseBlocked.
    /// </summary>
    private const string CPassWithABlockedTarget = "c-pass-with-a-blocked-target";

    /// <summary>
    /// <c>all-pass.json</c> with one change each, and the problem <c>FitCheckFile.Read</c> names after
    /// <c>the fit-check input &lt;path&gt; cannot be read: </c>.
    /// </summary>
    private static readonly Dictionary<string, MalformedInput> MalformedInputs = new(StringComparer.Ordinal)
    {
        ["order-reversed"] = new(
            input => input["order"] = new JsonArray([.. Enumerable.Reverse(CriterionOrder).Select(criterion => (JsonNode)criterion)]),
            "order: must be [\"c\",\"b\",\"d\",\"f\",\"a\",\"e\"]"),
        ["criterion-g-added"] = new(input => input["criteria"]!["g"] = input["criteria"]!["a"]!.DeepClone(), "criteria: \"g\" is not a member"),
        ["criterion-f-removed"] = new(input => input["criteria"]!.AsObject().Remove("f"), "criteria: missing f"),
        ["verdict-maybe"] = new(input => input["criteria"]!["c"]!["verdict"] = "maybe", "criteria.c.verdict: must be \"pass\" or \"fail\""),
        ["not-evaluated-pass"] = new(
            input => input["criteria"]!["a"]!["notEvaluated"] = true,
            "criteria.a: a criterion that was not evaluated is a fail, never a pass"),
        ["blank-evidence"] = new(input => input["criteria"]!["b"]!["evidence"] = " ", "criteria.b.evidence: must be a non-blank string"),
        ["license-target-a-string"] = new(input => input["license"]!["server"] = "Pass", "license.server: must be a license result object"),
        ["license-target-without-verdict"] = new(
            input => input["license"]!["browser"]!.AsObject().Remove("verdict"),
            "license.browser: verdict: must be a non-empty string"),
        ["member-not-in-the-shape"] = new(input => input["extra"] = 1, "the input: \"extra\" is not a member"),
        [CPassWithABlockedTarget] = new(
            input => input["license"]!["server"] = ReadInput("fail-c")["license"]!["server"]!.DeepClone(),
            "criteria.c: is \"pass\" but license.server is Blocked and license.browser is Pass; (c) fails exactly when a target is Blocked"),
        ["c-fail-with-both-targets-pass"] = new(
            input => input["criteria"]!["c"]!["verdict"] = "fail",
            "criteria.c: is \"fail\" but license.server is Pass and license.browser is Pass; (c) fails exactly when a target is Blocked"),
    };

    private readonly FitCheckOrchestrationRuns _runs;

    /// <summary>Takes the shared fit-check runs.</summary>
    public FitCheckOrchestrationTests(FitCheckOrchestrationRuns runs) => _runs = runs;

    /// <summary>
    /// US6 scenario 2, one row per criterion: Given <c>simcore/vehicles/fixtures/fitcheck/fail-&lt;x&gt;.json</c>, whose
    /// criteria are in the order c, b, d, f, a, e with x alone failing (evaluated, with its evidence) and whose criterion (c)
    /// scan blocks a component only when x is c, When <c>SelectionRun</c> runs with it (the default candidates, every
    /// phase, a report path), Then the run exits 0 with a report that validates; Rapier's <c>FailedCriteria</c> is x and in
    /// every mode its status is NotTested, its first reason <c>FitCheckFailed</c> <c>{criterion: x}</c> (on its status line
    /// and in the report), its only other reason the <c>LicenseNotAllowed</c> of the one component criterion (c) blocks when
    /// x is c; its report <c>fitCheck</c> and <c>license</c> are the input's; its <c>builds[]</c> is empty, since phase 2
    /// does not run for it (contracts/selection-report.md, Fields: <c>builds[]</c>); no child process or agreement runner
    /// call names it and its plan is phase 1 alone; and the other candidates are decided as usual: each has a status in every
    /// mode, none NotTested or with a <c>FitCheckFailed</c> reason, Bepu is Qualified in every mode after its server-side,
    /// agreement and divergence children, and each other candidate's report entry, plan and children are those it has in
    /// the <c>all-pass</c> run.
    /// </summary>
    [Theory]
    [InlineData("a")]
    [InlineData("b")]
    [InlineData("c")]
    [InlineData("d")]
    [InlineData("e")]
    [InlineData("f")]
    public void EachFailingCriterionIsNotTestedWithThatCriterion(string criterion)
    {
        var name = "fail-" + criterion;
        var input = ReadInput(name);
        AssertOnlyCriterionFails(input, criterion, name);

        var run = _runs.Of(name);
        var baseline = _runs.Of(AllPass);

        AssertRunEnded(run);
        var rapier = ResultOf(run, EngineCatalog.Rapier);
        string[] failed = [criterion];
        Assert.Equal(failed, rapier.FailedCriteria);
        var expected = ExpectedRapierReasons(criterion);
        var lines = Lines(run.Stdout);
        foreach (var mode in Modes)
        {
            var status = StatusTable.Decide(rapier, mode);
            Assert.Equal(CandidateStatus.NotTested, status.Status);
            Assert.True(
                JsonNode.DeepEquals(expected, Reasons(status.Reasons)),
                $"rapier {mode} with {name}.json: reasons {Reasons(status.Reasons).ToJsonString()}, not {expected.ToJsonString()}");
            Assert.Contains(
                $"{EngineCatalog.Rapier} {mode}: {nameof(CandidateStatus.NotTested)} {StatusTable.FitCheckFailed} {CriterionDetails(criterion).ToJsonString()}",
                lines);
        }

        var entry = EntryOf(run.Report, EngineCatalog.Rapier);
        AssertReportStatuses(entry, nameof(CandidateStatus.NotTested), expected, name);
        AssertDeepEqual(FitCheckMember(input), entry["fitCheck"], $"rapier's report fitCheck with {name}.json");
        AssertDeepEqual(input["license"], entry["license"], $"rapier's report license with {name}.json");
        Assert.Empty(rapier.Builds);
        AssertDeepEqual(new JsonArray(), entry["builds"], $"rapier's report builds with {name}.json");

        Assert.DoesNotContain(run.Requests, request => request.Candidate == EngineCatalog.Rapier);
        Assert.DoesNotContain(run.RunnerRequests, request => request.Candidate == EngineCatalog.Rapier);
        var plan = PlanOf(run, EngineCatalog.Rapier);
        Assert.Equal(SelectionPhases.FitCheck, plan.Phases);
        Assert.Empty(plan.Scenarios);
        Assert.Empty(plan.Agreement);
        Assert.Empty(plan.Measurements);

        foreach (var other in OtherCandidates)
        {
            var result = ResultOf(run, other);
            foreach (var mode in Modes)
            {
                var status = StatusTable.Decide(result, mode);
                Assert.NotEqual(CandidateStatus.NotTested, status.Status);
                Assert.DoesNotContain(status.Reasons, reason => reason.Code == StatusTable.FitCheckFailed);
            }

            AssertDeepEqual(EntryOf(baseline.Report, other), EntryOf(run.Report, other), $"{other}'s report entry with {name}.json against all-pass.json");
            Assert.Equal(Describe(PlanOf(baseline, other)), Describe(PlanOf(run, other)));
            Assert.Equal(Children(baseline, other), Children(run, other));
        }

        Assert.All(Modes, mode => Assert.Equal(CandidateStatus.Qualified, StatusTable.Decide(ResultOf(run, EngineCatalog.Bepu), mode).Status));
        var bepuPhases = run.Requests.Where(request => request.Candidate == EngineCatalog.Bepu).Select(request => request.Phase).ToArray();
        string[] childPhases =
        [
            SelectionRun.ServerChecksPhase,
            SelectionRun.LockTestPhase,
            SelectionRun.AllocationEvidencePhase,
            SelectionRun.AgreementPhaseName,
            SelectionRun.DivergencePhaseName,
        ];
        Assert.All(childPhases, phase => Assert.Contains(phase, bepuPhases));
        Assert.Equal(ExpectedAgreement, RunnerBuilds(run.RunnerRequests, EngineCatalog.Bepu));
    }

    /// <summary>
    /// FR-031 through the fit check: Given <c>fail-c.json</c>, whose criterion (c) scan is <c>Blocked</c> on <c>server</c>
    /// and <c>browser</c> with exactly <c>foldhash</c> <c>0.2.0</c> <c>Zlib</c>, When <c>SelectionRun</c> runs with it, Then
    /// Rapier's report <c>license</c> is <c>Blocked</c> on both targets with exactly that component, version and expression
    /// (the input's scan, not a second one); in every mode its status is NotTested and its reasons are exactly
    /// <c>FitCheckFailed</c> <c>{criterion: "c"}</c> then <c>LicenseNotAllowed</c> <c>{component: "foldhash", version:
    /// "0.2.0", expression: "Zlib"}</c>, in the run's result and in the report; and <c>vehicles decide</c> on the run's
    /// report exits 0 with a record whose <c>amendmentCandidates</c> is exactly <c>{component: "foldhash", version:
    /// "0.2.0", expression: "Zlib", neededBy: "rapier"}</c> (no other candidate of the run has a blocked component).
    /// </summary>
    [Fact]
    public void CriterionCsBlockedComponentsAreRapiersLicenseResult()
    {
        const string Name = "fail-c";
        var input = ReadInput(Name);
        foreach (var target in LicenseTargets)
        {
            var scanned = input["license"]![target]!.AsObject();
            Assert.Equal("Blocked", scanned["verdict"]!.GetValue<string>());
            AssertDeepEqual(new JsonArray(FoldhashBlocked()), scanned["blocked"], $"{Name}.json's license.{target}.blocked");
        }

        var run = _runs.Of(Name);

        AssertRunEnded(run);
        var entry = EntryOf(run.Report, EngineCatalog.Rapier);
        foreach (var target in LicenseTargets)
        {
            var license = entry["license"]![target]!.AsObject();
            Assert.Equal("Blocked", license["verdict"]!.GetValue<string>());
            AssertDeepEqual(new JsonArray(FoldhashBlocked()), license["blocked"], $"rapier's report license.{target}.blocked");
            AssertDeepEqual(input["license"]![target], license, $"rapier's report license.{target} against {Name}.json's scan");
        }

        var expected = ExpectedRapierReasons("c");
        string[] codes = [StatusTable.FitCheckFailed, StatusTable.LicenseNotAllowed];
        var rapier = ResultOf(run, EngineCatalog.Rapier);
        foreach (var mode in Modes)
        {
            var status = StatusTable.Decide(rapier, mode);
            Assert.Equal(CandidateStatus.NotTested, status.Status);
            Assert.Equal(codes, status.Reasons.Select(reason => reason.Code));
            Assert.True(
                JsonNode.DeepEquals(expected, Reasons(status.Reasons)),
                $"rapier {mode}: reasons {Reasons(status.Reasons).ToJsonString()}, not {expected.ToJsonString()}");
        }

        AssertReportStatuses(entry, nameof(CandidateStatus.NotTested), expected, Name);

        using var directory = TempDirectories.Create("fitcheck-decide");
        var record = directory.Combine("decision.json");
        var decided = SimcoreCli.Run("vehicles", "decide", "--report", run.ReportPath, "--out", record);
        Assert.True(decided.Exit == 0, $"vehicles decide on the {Name} run's report exited {decided.Exit}, not 0; stdout: {decided.Stdout}; stderr: {decided.Stderr}");
        var amendments = JsonNode.Parse(File.ReadAllText(record, Encoding.UTF8))!["amendmentCandidates"];
        var foldhash = new JsonObject
        {
            ["component"] = "foldhash",
            ["version"] = "0.2.0",
            ["expression"] = "Zlib",
            ["neededBy"] = EngineCatalog.Rapier,
        };
        AssertDeepEqual(new JsonArray(foldhash), amendments, "the decision record's amendmentCandidates");
    }

    /// <summary>
    /// contracts/selection-report.md#fit-check ("Otherwise it is NotTested (<c>FitCheckFailed</c>) in every mode, with
    /// every failed criterion listed and the first one in the order as the status's criterion"), through an input, as
    /// tasks.md T119 states it. Given a copy of <c>all-pass.json</c> whose criteria (b), (f) and (a) fail, each evaluated
    /// with the evidence its <c>fail-&lt;x&gt;.json</c> gives it, so the failures in the order c, b, d, f, a, e are b, f, a
    /// (in the letters' order a, b, f), and whose criterion (c) scan blocks nothing, When <c>SelectionRun</c> runs with it
    /// (the default candidates, every phase, a report path, the class's outcome files and fakes), Then the run exits 0
    /// with a report that validates; Rapier's <c>FailedCriteria</c> is exactly b, f, a; in every mode its status is
    /// NotTested with exactly the reasons <c>FitCheckFailed</c> <c>{criterion: "b"}</c>, <c>{criterion: "f"}</c>,
    /// <c>{criterion: "a"}</c>, in that order, in the run's result and in the report, and its one status line names
    /// criterion b; its report <c>fitCheck</c> and <c>license</c> are the input's; its <c>builds[]</c> is empty; its plan
    /// is phase 1 alone; and no child process or agreement runner call names it.
    /// </summary>
    [Fact]
    public void SeveralFailedCriteriaAreListedInOrderWithTheFirstAsTheStatus()
    {
        string[] failing = ["b", "f", "a"];
        var input = ReadInput(AllPass);
        foreach (var criterion in failing)
        {
            input["criteria"]![criterion] = ReadInput("fail-" + criterion)["criteria"]![criterion]!.DeepClone();
        }

        Assert.Equal(failing, CriterionOrder.Where(criterion => input["criteria"]![criterion]!["verdict"]!.GetValue<string>() == "fail"));
        using var directory = TempDirectories.Create("fitcheck-several-failed");
        var inputPath = directory.Combine("fail-b-f-a.json");
        File.WriteAllText(inputPath, input.ToJsonString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        var run = FitCheckOrchestrationRuns.Run(directory, "fail-b-f-a", inputPath, SelectionPhases.All);

        AssertRunEnded(run);
        var rapier = ResultOf(run, EngineCatalog.Rapier);
        Assert.Equal(failing, rapier.FailedCriteria);
        var expected = new JsonArray([.. failing.Select(criterion => (JsonNode)new JsonObject
        {
            ["code"] = StatusTable.FitCheckFailed,
            ["details"] = CriterionDetails(criterion),
        })]);
        var lines = Lines(run.Stdout);
        foreach (var mode in Modes)
        {
            var status = StatusTable.Decide(rapier, mode);
            Assert.Equal(CandidateStatus.NotTested, status.Status);
            Assert.True(
                JsonNode.DeepEquals(expected, Reasons(status.Reasons)),
                $"rapier {mode} with b, f and a failed: reasons {Reasons(status.Reasons).ToJsonString()}, not {expected.ToJsonString()}");
            var prefix = $"{EngineCatalog.Rapier} {mode}: ";
            Assert.Equal(
                $"{prefix}{nameof(CandidateStatus.NotTested)} {StatusTable.FitCheckFailed} {CriterionDetails("b").ToJsonString()}",
                Assert.Single(lines, line => line.StartsWith(prefix, StringComparison.Ordinal)));
        }

        var entry = EntryOf(run.Report, EngineCatalog.Rapier);
        AssertReportStatuses(entry, nameof(CandidateStatus.NotTested), expected, "the run with b, f and a failed");
        AssertDeepEqual(FitCheckMember(input), entry["fitCheck"], "rapier's report fitCheck with b, f and a failed");
        AssertDeepEqual(input["license"], entry["license"], "rapier's report license with b, f and a failed");
        AssertDeepEqual(new JsonArray(), entry["builds"], "rapier's report builds with b, f and a failed");
        var plan = PlanOf(run, EngineCatalog.Rapier);
        Assert.Equal(SelectionPhases.FitCheck, plan.Phases);
        Assert.Empty(plan.Scenarios);
        Assert.Empty(plan.Agreement);
        Assert.Empty(plan.Measurements);
        Assert.DoesNotContain(run.Requests, request => request.Candidate == EngineCatalog.Rapier);
        Assert.DoesNotContain(run.RunnerRequests, request => request.Candidate == EngineCatalog.Rapier);
    }

    /// <summary>
    /// US6 scenario 3: Given <c>all-pass.json</c>, whose six criteria pass in the order c, b, d, f, a, e with no component
    /// blocked, When <c>SelectionRun</c> runs with it (the default candidates, every phase), Then the run exits 0, Rapier is
    /// a full candidate (no <c>FitCheckFailed</c>, not NotTested, its report <c>fitCheck</c> the input's and its report
    /// <c>license</c> the input's criterion (c) scan of both targets, 60 components each, not a second scan of the run's
    /// build outputs, which hold none) and the plan lists
    /// for Rapier exactly the phases, scenarios (US1.1 to US1.12), agreement checks (every mode's required builds) and
    /// measurements (the server at 1, 16, 64 and 256 vehicles; per mode download, startup and step cost in node and
    /// chromium-worker at 1, 16 and 64) it lists for Bepu and Jolt, phase 1 being Rapier's alone (no measurement runs in
    /// slice 1, so the measurement half is the plan's alone here; the run's is tasks.md T168a's, in slice 2). And When Bepu, Jolt and
    /// Rapier run with every phase but the build outcomes, the phases answered by in-process fakes, Then the plan is the
    /// same again; Rapier's children and agreement runner calls are Bepu's and Jolt's (each with its own engine and work
    /// folder: server checks, lock test, allocation evidence, agreement prepare and compare, and divergence per mode); all
    /// three are Qualified in every mode; Rapier's report entry has Bepu's and Jolt's members, in their order, at every
    /// level both have an object; its <c>fitCheck</c> and <c>license</c> are the input's, as in the first run; and its
    /// checks, lock, allocation, coverage, statuses, divergence, server, server reason and browser members equal theirs.
    /// </summary>
    [Fact]
    public void AllPassingSchedulesRapierForEveryPhaseBepuAndJoltGet()
    {
        var input = ReadInput(AllPass);
        AssertOnlyCriterionFails(input, null, AllPass);

        var run = _runs.Of(AllPass);

        AssertRunEnded(run);
        var rapierResult = ResultOf(run, EngineCatalog.Rapier);
        Assert.Empty(rapierResult.FailedCriteria);
        foreach (var mode in Modes)
        {
            var status = StatusTable.Decide(rapierResult, mode);
            Assert.NotEqual(CandidateStatus.NotTested, status.Status);
            Assert.DoesNotContain(status.Reasons, reason => reason.Code == StatusTable.FitCheckFailed);
        }

        AssertDeepEqual(FitCheckMember(input), EntryOf(run.Report, EngineCatalog.Rapier)["fitCheck"], "rapier's report fitCheck with all-pass.json");
        AssertDeepEqual(input["license"], EntryOf(run.Report, EngineCatalog.Rapier)["license"], "rapier's report license with all-pass.json (criterion (c)'s scan, not a second one)");
        Assert.Equal(SelectionRunOptions.DefaultCandidates.Select(candidate => candidate.Name), run.Result.Plan.Select(plan => plan.Candidate));
        AssertSameSchedule(run.Result.Plan, SelectionPhases.All);

        using var directory = TempDirectories.Create("fitcheck-all-pass-fakes");
        var engines = directory.Combine("engines");
        var publish = directory.Combine("publish");
        Directory.CreateDirectory(engines);
        Directory.CreateDirectory(publish);
        var fakes = new PhaseFakes();
        var runner = new RecordingAgreementRunner();
        var work = directory.Combine("work");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var options = new SelectionRunOptions
        {
            RepositoryRoot = RepoPaths.Root,
            WorkDirectory = work,
            RunnerClass = SelectionRunInputTests.RunnerClass,
            Candidates = [.. SelectionRunOptions.DefaultCandidates.Where(candidate => RealCandidates.Contains(candidate.Name, StringComparer.Ordinal))],
            EnginesDirectory = engines,
            PublishDirectory = publish,
            AgreementRunner = runner,
            Phases = FakedPhases,
            FitCheckInput = InputPath(AllPass),
        };

        var faked = SelectionRun.Run(options, fakes, stdout, stderr);

        Assert.True(faked.ExitCode == 0, $"the fakes run exited {faked.ExitCode}, not 0; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(RealCandidates, faked.Plan.Select(plan => plan.Candidate));
        AssertSameSchedule(faked.Plan, FakedPhases);

        var requests = fakes.Requests;
        var children = RealCandidates.ToDictionary(name => name, name => Children(requests, work, name), StringComparer.Ordinal);
        string[] childPhases =
        [
            SelectionRun.ServerChecksPhase,
            SelectionRun.LockTestPhase,
            SelectionRun.AllocationEvidencePhase,
            SelectionRun.AgreementPhaseName,
            SelectionRun.DivergencePhaseName,
        ];
        var rapierPhases = requests.Where(request => request.Candidate == EngineCatalog.Rapier).Select(request => request.Phase).ToArray();
        Assert.All(childPhases, phase => Assert.Contains(phase, rapierPhases));
        Assert.Equal(children[EngineCatalog.Bepu], children[EngineCatalog.Rapier]);
        Assert.Equal(children[EngineCatalog.Jolt], children[EngineCatalog.Rapier]);
        foreach (var name in RealCandidates)
        {
            Assert.Equal(ExpectedAgreement, RunnerBuilds(runner.Requests, name));
            var result = faked.Candidates.Single(candidate => candidate.Candidate == name);
            Assert.All(Modes, mode => Assert.Equal(CandidateStatus.Qualified, StatusTable.Decide(result, mode).Status));
        }

        var made = faked.Report;
        Assert.NotNull(made);
        var report = JsonNode.Parse(made.ToJson())!.AsObject();
        var bepu = EntryOf(report, EngineCatalog.Bepu);
        var jolt = EntryOf(report, EngineCatalog.Jolt);
        var rapier = EntryOf(report, EngineCatalog.Rapier);
        AssertDeepEqual(FitCheckMember(input), rapier["fitCheck"], "rapier's report fitCheck in the fakes run");
        AssertDeepEqual(input["license"], rapier["license"], "rapier's report license in the fakes run (criterion (c)'s scan, not a second one)");
        AssertSameMembers(bepu, rapier, EngineCatalog.Rapier + " against bepu");
        AssertSameMembers(jolt, rapier, EngineCatalog.Rapier + " against jolt");
        foreach (var member in FakedMembers)
        {
            AssertDeepEqual(bepu[member], rapier[member], $"rapier's {member} against bepu's");
            AssertDeepEqual(jolt[member], rapier[member], $"rapier's {member} against jolt's");
        }

        var checks = rapier["checks"]!.AsArray();
        Assert.Equal(ExpectedScenarios, checks.Select(check => check!["scenario"]!.GetValue<string>()));
        Assert.All(checks, check => Assert.Equal("Pass", check!["verdict"]!.GetValue<string>()));
        Assert.Equal("Pass", rapier["lock"]!["verdict"]!.GetValue<string>());
        Assert.Equal(0L, rapier["allocation"]!["bytesPer1000Steps"]!.GetValue<long>());
        Assert.Equal("Pass", rapier["coverage"]!["verdict"]!.GetValue<string>());
        AssertReportStatuses(rapier, nameof(CandidateStatus.Qualified), new JsonArray(), "the fakes run");
    }

    /// <summary>The runs in which phase 1 does not run: no input with every phase, and phase 1 left out of the phases.</summary>
    public static TheoryData<string> NotRunRows => [NoInput, PhaseLeftOut];

    /// <summary>The malformed fit-check inputs, one per rule of contracts/selection-report.md#fit-check's input shape.</summary>
    public static TheoryData<string> MalformedRows => [.. MalformedInputs.Keys, NotJson, MissingFile, EmptyPath, NulInPath];

    /// <summary>The malformed inputs <see cref="AMalformedFitCheckInputStopsTheRunBeforeItsFirstPhase"/> runs end to end.</summary>
    public static TheoryData<string> MalformedRunRows => ["order-reversed", CPassWithABlockedTarget, MissingFile, EmptyPath, NulInPath];

    /// <summary>
    /// FR-030 ("Rapier is a full candidate only if all six pass. Otherwise it is NotTested (<c>FitCheckFailed</c>).") when
    /// phase 1 does not run (contracts/selection-report.md#fit-check; tasks.md T119). Given the default candidates with
    /// every phase and no fit-check input (<c>no-input</c>), or with every phase but the fit check and an input that is not
    /// JSON (<c>phase-left-out</c>, so reading it would stop the run with exit 2), and the outcome files and fakes of the
    /// class's runs, When <c>SelectionRun</c> runs, Then it exits 0 with a report that validates; Rapier's report
    /// <c>fitCheck</c> is the order c, b, d, f, a, e with every criterion <c>fail</c>, not evaluated, its evidence exactly
    /// <c>SelectionRun.FitCheckNoInput</c> or <c>SelectionRun.FitCheckNotRun</c>; its <c>FailedCriteria</c> is all six in
    /// that order, and in every mode it is NotTested with exactly the six <c>FitCheckFailed</c> reasons in that order,
    /// criterion c first (on its status line and in the report); its <c>license</c> is phase 3's scan of its build outputs,
    /// of which there are none (Pass on both targets with no component); it has no build, and its twelve checks are
    /// <c>NotRun</c> with <c>skipped: NotTested decides every mode</c>; its skipped phases are the run's but the license
    /// scan; its plan is the run's fit check and license phases with empty lists; no child process or agreement runner call
    /// names it; and each other candidate is decided as usual, its report entry, plan and children those it has in the
    /// <c>all-pass</c> run.
    /// </summary>
    [Theory]
    [MemberData(nameof(NotRunRows))]
    public void WithoutPhaseOneRapierIsNotTestedWithEveryCriterion(string row)
    {
        using var directory = TempDirectories.Create("fitcheck-" + row);
        string? inputPath = null;
        var phases = SelectionPhases.All;
        var evidence = SelectionRun.FitCheckNoInput;
        if (row == PhaseLeftOut)
        {
            inputPath = directory.Combine("not-json.json");
            File.WriteAllText(inputPath, "{ \"order\": ", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            phases &= ~SelectionPhases.FitCheck;
            evidence = SelectionRun.FitCheckNotRun;
        }

        var run = FitCheckOrchestrationRuns.Run(directory, row, inputPath, phases);
        var baseline = _runs.Of(AllPass);

        AssertRunEnded(run);
        var rapier = ResultOf(run, EngineCatalog.Rapier);
        Assert.Equal(CriterionOrder, rapier.FailedCriteria);
        var expected = new JsonArray([.. CriterionOrder.Select(criterion => (JsonNode)new JsonObject
        {
            ["code"] = StatusTable.FitCheckFailed,
            ["details"] = CriterionDetails(criterion),
        })]);
        var lines = Lines(run.Stdout);
        foreach (var mode in Modes)
        {
            var status = StatusTable.Decide(rapier, mode);
            Assert.Equal(CandidateStatus.NotTested, status.Status);
            Assert.True(
                JsonNode.DeepEquals(expected, Reasons(status.Reasons)),
                $"rapier {mode} in the {row} run: reasons {Reasons(status.Reasons).ToJsonString()}, not {expected.ToJsonString()}");
            Assert.Contains(
                $"{EngineCatalog.Rapier} {mode}: {nameof(CandidateStatus.NotTested)} {StatusTable.FitCheckFailed} {CriterionDetails("c").ToJsonString()}",
                lines);
        }

        var entry = EntryOf(run.Report, EngineCatalog.Rapier);
        AssertReportStatuses(entry, nameof(CandidateStatus.NotTested), expected, row);
        var criteria = new JsonObject();
        foreach (var criterion in CriterionOrder.Order(StringComparer.Ordinal))
        {
            criteria[criterion] = new JsonObject { ["verdict"] = "fail", ["notEvaluated"] = true, ["evidence"] = evidence };
        }

        var fitCheck = new JsonObject { ["order"] = new JsonArray([.. CriterionOrder.Select(criterion => (JsonNode)criterion)]), ["criteria"] = criteria };
        AssertDeepEqual(fitCheck, entry["fitCheck"], $"rapier's report fitCheck in the {row} run");
        foreach (var target in LicenseTargets)
        {
            var scanned = new JsonObject { ["blocked"] = new JsonArray(), ["boundary"] = new JsonArray(), ["componentCount"] = 0, ["verdict"] = "Pass" };
            AssertDeepEqual(scanned, entry["license"]![target], $"rapier's report license.{target} in the {row} run");
        }

        AssertDeepEqual(new JsonArray(), entry["builds"], $"rapier's report builds in the {row} run");
        Assert.Equal(ExpectedScenarios, rapier.Checks.Select(check => check.Scenario));
        Assert.All(rapier.Checks, check => Assert.True(
            check.Verdict == CheckVerdict.NotRun && check.NotRunReason == "skipped: NotTested decides every mode",
            $"rapier's {check.Scenario} in the {row} run is {check.Verdict} ({check.NotRunReason})"));
        Assert.Equal(phases & ~SelectionPhases.License, rapier.SkippedPhases);

        var plan = PlanOf(run, EngineCatalog.Rapier);
        Assert.Equal(phases & (SelectionPhases.FitCheck | SelectionPhases.License), plan.Phases);
        Assert.Empty(plan.Scenarios);
        Assert.Empty(plan.Agreement);
        Assert.Empty(plan.Measurements);
        Assert.DoesNotContain(run.Requests, request => request.Candidate == EngineCatalog.Rapier);
        Assert.DoesNotContain(run.RunnerRequests, request => request.Candidate == EngineCatalog.Rapier);

        foreach (var other in OtherCandidates)
        {
            AssertDeepEqual(EntryOf(baseline.Report, other), EntryOf(run.Report, other), $"{other}'s report entry in the {row} run against all-pass.json");
            Assert.Equal(Describe(PlanOf(baseline, other)), Describe(PlanOf(run, other)));
            Assert.Equal(Children(baseline, other), Children(run, other));
        }
    }

    /// <summary>
    /// contracts/selection-report.md#fit-check: "An input that cannot be read, or is not that shape (the order not c, b, d,
    /// f, a, e, criteria other than a to f, a verdict other than <c>pass</c> or <c>fail</c>, a criterion not evaluated that
    /// passes, blank evidence, a member outside that shape, a target that is not a license result, or a criterion (c) that
    /// is not <c>fail</c> exactly when a <c>license</c> target is <c>Blocked</c>), stops the run before its first phase
    /// (exit 2)." Given a copy of <c>all-pass.json</c> with the row's one change (criterion (c) passing beside fail-c's
    /// Blocked server scan, or failing beside two Pass scans, among them; or a file that is not JSON, no file, an empty path
    /// or a path holding a NUL character, which the file system cannot open), When <c>FitCheckFile.Read</c> reads it, Then
    /// it is refused with an <c>InvalidDataException</c>, never another exception, whose message is one line with no
    /// control character, exactly <c>the fit-check input &lt;path&gt; cannot be read: &lt;problem&gt;</c> (the path's NUL
    /// written <c>\u0000</c>), the problem naming the member and its rule (for the file that is not JSON, the missing file
    /// and the paths that cannot be opened, the parser's and the system's own text after that prefix).
    /// </summary>
    [Theory]
    [MemberData(nameof(MalformedRows))]
    public void AMalformedFitCheckInputIsRefusedWithItsProblem(string row)
    {
        using var directory = TempDirectories.Create("fitcheck-malformed");
        var path = WriteMalformed(directory, row);

        var refused = Assert.Throws<InvalidDataException>(() => FitCheckFile.Read(path));

        Assert.False(refused.Message.Any(char.IsControl), $"{row}: the refusal holds a control character: {refused.Message.Replace("\0", "\\0", StringComparison.Ordinal)}");
        var prefix = $"the fit-check input {ShownPath(path)} cannot be read: ";
        if (MalformedInputs.TryGetValue(row, out var malformed))
        {
            Assert.Equal(prefix + malformed.Problem, refused.Message);
        }
        else
        {
            Assert.StartsWith(prefix, refused.Message, StringComparison.Ordinal);
            Assert.True(refused.Message.Length > prefix.Length, $"{row}: the refusal names no problem: {refused.Message}");
        }
    }

    /// <summary>
    /// The same refusal through the run: Given the default candidates with every phase, the class's fakes, a report path
    /// and the row's malformed input (the order reversed, a criterion (c) that passes beside a Blocked scan, which would
    /// otherwise schedule Rapier for every phase, no file, an empty path or a path holding a NUL), When
    /// <c>SelectionRun</c> runs, Then it exits 2 before its first phase, never with an
    /// unhandled exception: stdout is empty, stderr is exactly one line, <c>vehicles select run: the fit-check input
    /// &lt;path&gt; cannot be read: &lt;problem&gt;</c> (the problem the row's
    /// <see cref="AMalformedFitCheckInputIsRefusedWithItsProblem"/> row gives, or for the missing file, the empty path and
    /// the path holding a NUL, written <c>\u0000</c>, any text after that prefix); the result has no candidate, no plan
    /// and no report; no child process or agreement runner call was made; and neither the work directory nor the report
    /// file was created.
    /// </summary>
    [Theory]
    [MemberData(nameof(MalformedRunRows))]
    public void AMalformedFitCheckInputStopsTheRunBeforeItsFirstPhase(string row)
    {
        using var directory = TempDirectories.Create("fitcheck-malformed-run");
        var path = WriteMalformed(directory, row);
        var fakes = new PhaseFakes();
        var runner = new RecordingAgreementRunner();
        var work = directory.Combine("work");
        var reportPath = directory.Combine("report.json");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var options = new SelectionRunOptions
        {
            RepositoryRoot = RepoPaths.Root,
            WorkDirectory = work,
            RunnerClass = SelectionRunInputTests.RunnerClass,
            ReportPath = reportPath,
            AgreementRunner = runner,
            FitCheckInput = path,
        };

        var result = SelectionRun.Run(options, fakes, stdout, stderr);

        Assert.True(result.ExitCode == 2, $"the run with {row} exited {result.ExitCode}, not 2; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(string.Empty, stdout.ToString());
        var refusal = Assert.Single(Lines(stderr.ToString()));
        Assert.False(refusal.Any(char.IsControl), $"the run with {row} printed a control character: {refusal.Replace("\0", "\\0", StringComparison.Ordinal)}");
        var prefix = $"vehicles select run: the fit-check input {ShownPath(path)} cannot be read: ";
        if (MalformedInputs.TryGetValue(row, out var malformed))
        {
            Assert.Equal(prefix + malformed.Problem, refusal);
        }
        else
        {
            Assert.StartsWith(prefix, refusal, StringComparison.Ordinal);
        }

        Assert.Empty(result.Candidates);
        Assert.Empty(result.Plan);
        Assert.Null(result.Report);
        Assert.Empty(fakes.Requests);
        Assert.Empty(runner.Requests);
        Assert.False(Directory.Exists(work), $"the run with {row} created its work directory");
        Assert.False(File.Exists(reportPath), $"the run with {row} wrote a report");
    }

    /// <summary>The path of the committed fit-check input <paramref name="name"/>.</summary>
    internal static string InputPath(string name) => RepoPaths.Combine("simcore", "vehicles", "fixtures", "fitcheck", name + ".json");

    /// <summary>The fingerprint <c>vehicles identity --engine &lt;engine&gt;</c> prints from the engine's pin file with no fault.</summary>
    internal static string PinFingerprint(string engine) =>
        EngineIdentityFingerprint.Compute(EngineCatalog.PinFilePath(engine, RepoPaths.Root), RepoPaths.Root)
            .ToString("x16", CultureInfo.InvariantCulture);

    /// <summary><c>&lt;publish&gt;/&lt;host&gt;/&lt;mode&gt;/outcome.json</c> for every mode, each <c>Built</c> with <paramref name="fingerprint"/>.</summary>
    internal static void WriteBuiltHost(string publish, string host, string fingerprint)
    {
        for (var i = 0; i < Modes.Length; i++)
        {
            SelectionRunInputTests.WriteJson(Path.Combine(publish, host, Modes[i], "outcome.json"), new JsonObject
            {
                ["build"] = $"{SelectionRun.BrowserHostTarget} {Modes[i]}",
                ["outcome"] = "Built",
                ["step"] = null,
                ["lastLines"] = new JsonArray(),
                ["seconds"] = HostSeconds[i],
                ["fingerprint"] = fingerprint,
            });
        }
    }

    /// <summary>
    /// The malformed input of <paramref name="row"/> in <paramref name="directory"/>: <c>all-pass.json</c>, read-only, with
    /// the row's change; text that is not JSON; for the missing file, a path with no file; or an empty path, or one in
    /// the directory holding a NUL character. Returns its path.
    /// </summary>
    private static string WriteMalformed(TempDirectory directory, string row)
    {
        var path = directory.Combine(row + ".json");
        switch (row)
        {
            case MissingFile:
                return path;
            case EmptyPath:
                return string.Empty;
            case NulInPath:
                return directory.Combine("nul\0in-path.json");
        }

        var text = "{ \"order\": ";
        if (row != NotJson)
        {
            var input = ReadInput(AllPass);
            MalformedInputs[row].Mutate(input);
            text = input.ToJsonString();
        }

        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    /// <summary>
    /// <paramref name="path"/> as a refusal names it: its NUL written <c>\u0000</c>, as <c>FitCheckFile.Read</c> writes
    /// every control character so the refusal stays one line.
    /// </summary>
    private static string ShownPath(string path) => path.Replace("\0", "\\u0000", StringComparison.Ordinal);

    /// <summary>The committed input <paramref name="name"/>, read-only.</summary>
    private static JsonObject ReadInput(string name) =>
        JsonNode.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "fixtures", "fitcheck", name + ".json"))!.AsObject();

    /// <summary>
    /// The Given of an input: criteria in the order c, b, d, f, a, e, exactly a to f, each evaluated with non-blank
    /// evidence, <paramref name="failing"/> alone failing (none when null), and criterion (c)'s scan of both targets
    /// <c>Blocked</c> with exactly foldhash when <paramref name="failing"/> is c, else <c>Pass</c> with nothing blocked.
    /// </summary>
    private static void AssertOnlyCriterionFails(JsonObject input, string? failing, string name)
    {
        Assert.Equal(CriterionOrder, input["order"]!.AsArray().Select(criterion => criterion!.GetValue<string>()));
        var criteria = input["criteria"]!.AsObject();
        Assert.Equal(CriterionOrder.Order(StringComparer.Ordinal), criteria.Select(member => member.Key).Order(StringComparer.Ordinal));
        foreach (var (criterion, value) in criteria)
        {
            var verdict = value!.AsObject();
            Assert.Equal(criterion == failing ? "fail" : "pass", verdict["verdict"]!.GetValue<string>());
            Assert.False(verdict["notEvaluated"]!.GetValue<bool>(), $"{name}.json's criterion ({criterion}) is not evaluated");
            Assert.False(string.IsNullOrWhiteSpace(verdict["evidence"]!.GetValue<string>()), $"{name}.json's criterion ({criterion}) has no evidence");
        }

        var blocked = failing == "c" ? new JsonArray(FoldhashBlocked()) : new JsonArray();
        foreach (var target in LicenseTargets)
        {
            var scanned = input["license"]![target]!.AsObject();
            Assert.Equal(failing == "c" ? "Blocked" : "Pass", scanned["verdict"]!.GetValue<string>());
            AssertDeepEqual(blocked, scanned["blocked"], $"{name}.json's license.{target}.blocked");
        }
    }

    /// <summary>The run exited 0 with every candidate's status in every mode, and wrote a report that validates.</summary>
    private static void AssertRunEnded(FitCheckRun run)
    {
        Assert.True(run.Result.ExitCode == 0, $"the run with {run.Input}.json exited {run.Result.ExitCode}, not 0; stdout: {run.Stdout}; stderr: {run.Stderr}");
        Assert.True(File.Exists(run.ReportPath), $"the run with {run.Input}.json wrote no report; stdout: {run.Stdout}; stderr: {run.Stderr}");
        Assert.Empty(SelectionReportValidator.ValidateUtf8(File.ReadAllBytes(run.ReportPath)));
        Assert.Equal(SelectionRunOptions.DefaultCandidates.Select(candidate => candidate.Name), run.Result.Candidates.Select(result => result.Candidate));
        foreach (var candidate in SelectionRunOptions.DefaultCandidates)
        {
            var statuses = EntryOf(run.Report, candidate.Name)["statuses"]!.AsArray();
            Assert.Equal(Modes, statuses.Select(status => status!["mode"]!.GetValue<string>()));
        }
    }

    /// <summary>The report entry's status in every mode is <paramref name="status"/> with exactly <paramref name="reasons"/>.</summary>
    private static void AssertReportStatuses(JsonObject entry, string status, JsonArray reasons, string context)
    {
        var statuses = entry["statuses"]!.AsArray();
        Assert.Equal(Modes, statuses.Select(item => item!["mode"]!.GetValue<string>()));
        foreach (var item in statuses)
        {
            var mode = item!["mode"]!.GetValue<string>();
            Assert.Equal(status, item["status"]!.GetValue<string>());
            AssertDeepEqual(reasons, item["reasons"], $"{entry["candidate"]} {mode}'s report reasons in {context}");
        }
    }

    /// <summary>
    /// Bepu's, Jolt's and Rapier's plans: Bepu and Jolt with <paramref name="phases"/> but the fit check, Rapier with
    /// <paramref name="phases"/>; all three with US1 scenarios 1 to 12, every mode's required builds and every measurement,
    /// in the same order.
    /// </summary>
    private static void AssertSameSchedule(IReadOnlyList<CandidatePlan> plans, SelectionPhases phases)
    {
        var bepu = plans.Single(plan => plan.Candidate == EngineCatalog.Bepu);
        var jolt = plans.Single(plan => plan.Candidate == EngineCatalog.Jolt);
        var rapier = plans.Single(plan => plan.Candidate == EngineCatalog.Rapier);
        Assert.Equal(phases & ~SelectionPhases.FitCheck, bepu.Phases);
        Assert.Equal(phases & ~SelectionPhases.FitCheck, jolt.Phases);
        Assert.Equal(phases, rapier.Phases);
        var measurements = ExpectedMeasurements().Order(StringComparer.Ordinal).ToArray();
        foreach (var plan in new[] { bepu, jolt, rapier })
        {
            Assert.Equal(ExpectedScenarios, plan.Scenarios);
            Assert.Equal(ExpectedAgreement, plan.Agreement.Select(build => (build.Mode, build.Build)));
            Assert.Equal(measurements, plan.Measurements.Select(MeasurementKey).Order(StringComparer.Ordinal));
        }

        Assert.Equal(bepu.Measurements.Select(MeasurementKey), rapier.Measurements.Select(MeasurementKey));
        Assert.Equal(jolt.Measurements.Select(MeasurementKey), rapier.Measurements.Select(MeasurementKey));
    }

    /// <summary>
    /// <paramref name="actual"/> has <paramref name="expected"/>'s members in their order wherever both are objects, and
    /// so on in each member both have, and in each array item both have.
    /// </summary>
    private static void AssertSameMembers(JsonNode? expected, JsonNode? actual, string path)
    {
        switch (expected, actual)
        {
            case (JsonObject e, JsonObject a):
                var expectedNames = e.Select(member => member.Key).ToArray();
                var actualNames = a.Select(member => member.Key).ToArray();
                Assert.True(
                    expectedNames.SequenceEqual(actualNames, StringComparer.Ordinal),
                    $"{path}: members [{string.Join(", ", actualNames)}], not [{string.Join(", ", expectedNames)}]");
                foreach (var (name, value) in e)
                {
                    AssertSameMembers(value, a[name], $"{path}.{name}");
                }

                break;
            case (JsonArray e, JsonArray a):
                for (var i = 0; i < System.Math.Min(e.Count, a.Count); i++)
                {
                    AssertSameMembers(e[i], a[i], $"{path}[{i}]");
                }

                break;
        }
    }

    private static void AssertDeepEqual(JsonNode? expected, JsonNode? actual, string what) =>
        Assert.True(JsonNode.DeepEquals(expected, actual), $"{what}: {Shown(actual)}, not {Shown(expected)}");

    private static string Shown(JsonNode? node) => node?.ToJsonString() ?? "null";

    /// <summary>Rapier's reasons in every mode with <c>fail-&lt;criterion&gt;.json</c>, as the report writes them.</summary>
    private static JsonArray ExpectedRapierReasons(string criterion)
    {
        var reasons = new JsonArray(new JsonObject { ["code"] = StatusTable.FitCheckFailed, ["details"] = CriterionDetails(criterion) });
        if (criterion == "c")
        {
            reasons.Add(new JsonObject
            {
                ["code"] = StatusTable.LicenseNotAllowed,
                ["details"] = new JsonObject { ["component"] = "foldhash", ["version"] = "0.2.0", ["expression"] = "Zlib" },
            });
        }

        return reasons;
    }

    private static JsonObject CriterionDetails(string criterion) => new() { ["criterion"] = criterion };

    /// <summary>The blocked foldhash component as <c>LicenseResult.ToJson()</c> writes it.</summary>
    private static JsonObject FoldhashBlocked() => new()
    {
        ["component"] = "foldhash",
        ["expression"] = "Zlib",
        ["reason"] = "LicenseNotAllowed",
        ["version"] = "0.2.0",
    };

    /// <summary>The report's <c>fitCheck</c> an input gives: its <c>order</c> and <c>criteria</c>.</summary>
    private static JsonObject FitCheckMember(JsonObject input) => new()
    {
        ["order"] = input["order"]!.DeepClone(),
        ["criteria"] = input["criteria"]!.DeepClone(),
    };

    private static JsonArray Reasons(IReadOnlyList<StatusReason> reasons) =>
        new JsonArray([.. reasons.Select(reason => (JsonNode)new JsonObject { ["code"] = reason.Code, ["details"] = reason.Details.DeepClone() })]);

    private static CandidateResult ResultOf(FitCheckRun run, string candidate) =>
        run.Result.Candidates.Single(result => result.Candidate == candidate);

    private static CandidatePlan PlanOf(FitCheckRun run, string candidate) =>
        run.Result.Plan.Single(plan => plan.Candidate == candidate);

    /// <summary>A report's <c>candidates[]</c> or <c>fixtures[]</c> entry for <paramref name="candidate"/>.</summary>
    private static JsonObject EntryOf(JsonObject report, string candidate) =>
        report["candidates"]!.AsArray().Concat(report["fixtures"]!.AsArray())
            .Select(entry => entry!.AsObject())
            .Single(entry => entry["candidate"]!.GetValue<string>() == candidate);

    /// <summary>A plan as one line, for comparing two runs' plans of one candidate.</summary>
    private static string Describe(CandidatePlan plan)
    {
        var scenarios = string.Join(',', plan.Scenarios);
        var agreement = string.Join(',', plan.Agreement.Select(build => build.Mode + "/" + build.Build));
        var measurements = string.Join(',', plan.Measurements.Select(MeasurementKey));
        return string.Create(CultureInfo.InvariantCulture, $"{plan.Phases}; scenarios {scenarios}; agreement {agreement}; measurements {measurements}");
    }

    private static string MeasurementKey(PlannedMeasurement measurement) =>
        MeasurementText(measurement.Measurement, measurement.Mode, measurement.Runtime, measurement.Vehicles);

    /// <summary>A measurement as one word per member, <c>-</c> for a null one.</summary>
    private static string MeasurementText(string measurement, string? mode, string? runtime, int? vehicles) => string.Create(
        CultureInfo.InvariantCulture,
        $"{measurement} {mode ?? "-"} {runtime ?? "-"} {vehicles?.ToString(CultureInfo.InvariantCulture) ?? "-"}");

    /// <summary>FR-023's server benchmarks and, per mode, FR-024's download, startup and step costs.</summary>
    private static IEnumerable<string> ExpectedMeasurements()
    {
        foreach (var vehicles in new[] { 1, 16, 64, 256 })
        {
            yield return MeasurementText("server", null, null, vehicles);
        }

        foreach (var mode in Modes)
        {
            yield return MeasurementText("download", mode, null, null);
            yield return MeasurementText("startup", mode, null, null);
            foreach (var runtime in new[] { "node", "chromium-worker" })
            {
                foreach (var vehicles in new[] { 1, 16, 64 })
                {
                    yield return MeasurementText("stepCost", mode, runtime, vehicles);
                }
            }
        }
    }

    private static string[] Children(FitCheckRun run, string candidate) => Children(run.Requests, run.WorkDirectory, candidate);

    /// <summary>
    /// <paramref name="candidate"/>'s children in the order it started them, each <c>&lt;phase&gt;: &lt;arguments&gt;</c>
    /// with its work folder written <c>&lt;candidate-work&gt;</c> and its engine's name <c>&lt;engine&gt;</c>, so two
    /// candidates' or two runs' children compare.
    /// </summary>
    private static string[] Children(IReadOnlyList<ChildProcessRequest> requests, string work, string candidate)
    {
        var folder = Path.Combine(Path.GetFullPath(work), candidate);
        var engine = SelectionRunOptions.DefaultCandidates.Single(c => c.Name == candidate).Engine;
        return
        [
            .. requests
                .Where(request => request.Candidate == candidate)
                .Select(request => request.Phase + ": " + string.Join(' ', request.Arguments.Select(argument => Token(argument, folder, engine)))),
        ];
    }

    private static string Token(string argument, string folder, string engine)
    {
        if (argument == engine)
        {
            return "<engine>";
        }

        if (argument == folder)
        {
            return "<candidate-work>";
        }

        return argument.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? "<candidate-work>/" + argument[(folder.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/')
            : argument;
    }

    /// <summary>The (mode, build) of every agreement runner call for <paramref name="candidate"/>, in its order.</summary>
    private static (string Mode, string Build)[] RunnerBuilds(IReadOnlyList<AgreementRunRequest> requests, string candidate) =>
        [.. requests.Where(request => request.Candidate == candidate).Select(request => (request.Mode, request.Build))];

    private static string[] Lines(string text) =>
        [.. text.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0)];

    /// <summary>A malformed input's change to <c>all-pass.json</c> and the problem its refusal names.</summary>
    private sealed record MalformedInput(Action<JsonObject> Mutate, string Problem);

    /// <summary>
    /// The selection run's children, answered in process with a passing, engine-neutral result (see the class remarks);
    /// every request is recorded in the order the run made it.
    /// </summary>
    internal sealed class PhaseFakes : IChildProcessLauncher
    {
        /// <summary>The steady-state source, warm-up and counted steps the lock and allocation lines name.</summary>
        private const string Window = "1000 steps of steady-8 after 300 warm-up steps";

        private const string Unanswered = "not started: FitCheckOrchestrationTests' fakes answer no such child\n";

        /// <summary>US1 scenarios 1 to 11 and the coverage check, each passing with one measured value and one bound.</summary>
        private static readonly CheckResult[] PassingChecks =
        [
            .. VehicleChecks.Scenarios.Select(scenario => new CheckResult
            {
                Scenario = scenario,
                Stream = "flat-accel-30hz",
                Verdict = CheckVerdict.Pass,
                Measured = CheckValues.Of(("measured", 0.0)),
                Bounds = CheckValues.Of(("bound", 1.0)),
            }),
            new CheckResult
            {
                Scenario = CoverageCheck.Scenario,
                Stream = null,
                Verdict = CheckVerdict.Pass,
                Measured = CheckValues.Of(("seeds", 50.0)),
                Bounds = CheckValues.Of(("minPathMetres", 50.0)),
            },
        ];

        private readonly ConcurrentQueue<ChildProcessRequest> _requests = new();

        /// <summary>Every request so far, in the order the run made it.</summary>
        public IReadOnlyList<ChildProcessRequest> Requests => [.. _requests];

        /// <inheritdoc />
        public ChildProcessResult Run(ChildProcessRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            _requests.Enqueue(request);
            var arguments = request.Arguments;
            var command = arguments.Count < 2 ? string.Join(' ', arguments) : arguments[0] + " " + arguments[1];
            switch (command)
            {
                case "vehicles checks":
                    WriteText(ValueOf(arguments, "--json"), CheckResultJson.Write(PassingChecks));
                    return Exited(string.Empty);
                case "vehicles lockcount":
                    return Exited($"{ValueOf(arguments, "--engine")}: 0 lock calls over {Window}, 0 rejections\n");
                case "vehicles allocation":
                    return Exited($"{ValueOf(arguments, "--engine")}: 0 bytes over {Window}, 0 rejections\n");
                case "agreement prepare":
                    WriteText(Path.Combine(ValueOf(arguments, "--work"), "manifest.json"), new JsonObject
                    {
                        ["streams"] = new JsonArray(
                            new JsonObject { ["name"] = "flat-accel-30hz", ["origin"] = "committed" },
                            new JsonObject { ["name"] = "vseed-001", ["origin"] = "generated" }),
                    }.ToJsonString() + "\n");
                    return Exited(string.Empty);
                case "agreement compare":
                    WriteText(Path.Combine(ValueOf(arguments, "--work"), "report", "agreement.json"), new JsonObject
                    {
                        ["builds"] = new JsonArray([.. ValueOf(arguments, "--require").Split(',').Select(build => (JsonNode)new JsonObject
                        {
                            ["build"] = build,
                            ["status"] = "Match",
                            ["diverged"] = new JsonArray(),
                            ["resetDiverged"] = new JsonArray(),
                            ["tables"] = new JsonObject { ["firstMismatch"] = null },
                        })]),
                    }.ToJsonString() + "\n");
                    return Exited(string.Empty);
                case "vehicles divergence":
                    WriteText(Path.Combine([ValueOf(arguments, "--work"), .. DivergenceResultJson.WorkFile.Split('/')]), DivergenceResultJson.Write([]));
                    return Exited(string.Empty);
                default:
                    return new ChildProcessResult(2, string.Empty, Unanswered, TimedOut: false);
            }
        }

        private static ChildProcessResult Exited(string stdout) => new(0, stdout, string.Empty, TimedOut: false);

        private static string ValueOf(IReadOnlyList<string> arguments, string option)
        {
            for (var i = 0; i + 1 < arguments.Count; i++)
            {
                if (arguments[i] == option)
                {
                    return arguments[i + 1];
                }
            }

            throw new InvalidOperationException($"the child {string.Join(' ', arguments)} has no {option}");
        }

        private static void WriteText(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
    }

    /// <summary>The agreement phase's runner: records each request in order and says it ran, writing nothing.</summary>
    internal sealed class RecordingAgreementRunner : IAgreementRunner
    {
        private readonly ConcurrentQueue<AgreementRunRequest> _requests = new();

        /// <summary>Every request so far, in the order the run made it.</summary>
        public IReadOnlyList<AgreementRunRequest> Requests => [.. _requests];

        /// <inheritdoc />
        public AgreementRunResult Run(AgreementRunRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            _requests.Enqueue(request);
            return AgreementRunResult.Done;
        }
    }
}

/// <summary>
/// One selection run per fit-check input, each made on first use and kept for the class: the default candidates, every
/// phase, a report path, <see cref="FitCheckOrchestrationTests.PhaseFakes"/> and
/// <see cref="FitCheckOrchestrationTests.RecordingAgreementRunner"/>, the fixture's outcome files as
/// <c>SelectionRunInputTests</c> writes them and Bepu's host publish <c>Built</c> in every mode, each with its pin file's
/// fingerprint at test time.
/// </summary>
public sealed class FitCheckOrchestrationRuns : IDisposable
{
    private readonly ConcurrentDictionary<string, Lazy<FitCheckRun>> _runs = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<TempDirectory> _directories = new();

    /// <summary>The run with <c>simcore/vehicles/fixtures/fitcheck/&lt;input&gt;.json</c>, made on first use.</summary>
    public FitCheckRun Of(string input) => _runs.GetOrAdd(input, name => new Lazy<FitCheckRun>(() => Start(name))).Value;

    /// <inheritdoc />
    public void Dispose()
    {
        while (_directories.TryDequeue(out var directory))
        {
            directory.Dispose();
        }
    }

    /// <summary>
    /// A run made in <paramref name="directory"/> as this class makes its runs, but with <paramref name="inputPath"/> as
    /// the fit-check input (none when null) and <paramref name="phases"/>; <paramref name="name"/> names it in messages.
    /// </summary>
    internal static FitCheckRun Run(TempDirectory directory, string name, string? inputPath, SelectionPhases phases)
    {
        var engines = directory.Combine("engines");
        var publish = directory.Combine("publish");
        SelectionRunInputTests.WriteBuiltOutcomes(engines, publish, SelectionRunInputTests.FixtureFingerprint());
        FitCheckOrchestrationTests.WriteBuiltHost(publish, SelectionRun.HostOf(EngineCatalog.Bepu), FitCheckOrchestrationTests.PinFingerprint(EngineCatalog.Bepu));
        var fakes = new FitCheckOrchestrationTests.PhaseFakes();
        var runner = new FitCheckOrchestrationTests.RecordingAgreementRunner();
        var work = directory.Combine("work");
        var reportPath = directory.Combine("report.json");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var options = new SelectionRunOptions
        {
            RepositoryRoot = RepoPaths.Root,
            WorkDirectory = work,
            RunnerClass = SelectionRunInputTests.RunnerClass,
            EnginesDirectory = engines,
            PublishDirectory = publish,
            ReportPath = reportPath,
            AgreementRunner = runner,
            Phases = phases,
            FitCheckInput = inputPath,
        };

        var result = SelectionRun.Run(options, fakes, stdout, stderr);

        var report = result.Report is { } made ? JsonNode.Parse(made.ToJson())!.AsObject() : new JsonObject();
        return new FitCheckRun(name, result, report, reportPath, work, stdout.ToString(), stderr.ToString(), fakes.Requests, runner.Requests);
    }

    private FitCheckRun Start(string input)
    {
        var directory = TempDirectories.Create("fitcheck-" + input);
        _directories.Enqueue(directory);
        return Run(directory, input, FitCheckOrchestrationTests.InputPath(input), SelectionPhases.All);
    }
}

/// <summary>A fit-check run: its input's name, result, report (as the run made it), report path, work folder, output, children and agreement runner calls.</summary>
public sealed record FitCheckRun(
    string Input,
    SelectionRunResult Result,
    JsonObject Report,
    string ReportPath,
    string WorkDirectory,
    string Stdout,
    string Stderr,
    IReadOnlyList<ChildProcessRequest> Requests,
    IReadOnlyList<AgreementRunRequest> RunnerRequests);
