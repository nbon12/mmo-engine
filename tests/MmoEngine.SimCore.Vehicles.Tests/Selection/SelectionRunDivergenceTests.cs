using System.Text.Json;
using System.Text.Json.Nodes;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Fixture;
using MmoEngine.SimCore.Vehicles.Selection.Orchestration;
using MmoEngine.SimCore.Vehicles.Selection.Report;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Vehicles.Tests.Selection;

/// <summary>
/// The selection run's windowed runs and divergence (phase 8; contracts/selection-report.md, How the report is produced
/// and Fields, <c>divergence[]</c>; US5 scenarios 1 and 2; tasks.md T113), on one shared run
/// (<see cref="SelectionRunDivergenceRun"/>): the fixture with <c>--fault browser-hidden-accumulator</c>, whose windowed
/// runs of <c>flat-accel-30hz</c> are perturbed at step 16 by one ulp of the first vehicle's <c>position.x</c> and whose
/// every other windowed run equals the server's, through the build-outcome, agreement and windowed phases, the in-process
/// <see cref="IAgreementRunner"/> and the production child-process launcher, which starts every child but the
/// <c>aot</c> divergence child: that one "exits" 2 naming itself, as a child that cannot measure a mode does.
/// </summary>
public sealed class SelectionRunDivergenceTests(SelectionRunDivergenceRun run) : IClassFixture<SelectionRunDivergenceRun>
{
    private const string FlatAccel30Hz = "flat-accel-30hz";

    /// <summary>The modes whose divergence child ran.</summary>
    private static readonly string[] MeasuredModes = ["interp-prebuilt", "interp-relinked"];

    /// <summary>The required builds of each mode, in order (FR-018; contracts/vehicles-cli.md#build-names).</summary>
    private static readonly Dictionary<string, string[]> RequiredBuilds = new(StringComparer.Ordinal)
    {
        ["interp-prebuilt"] = ["node-interp", "node-interp-nojit", "chromium-worker"],
        ["interp-relinked"] = ["node-interp-relinked", "node-interp-relinked-nojit", "chromium-worker-relinked"],
        ["aot"] = ["node-aot", "chromium-worker-aot"],
    };

    private static readonly string[] Quantities = ["position", "orientation", "linearVelocity"];

    /// <summary>
    /// US5 scenarios 1 and 2 through the selection run ("Given Bepu's committed and generated vehicle streams, When the
    /// divergence measurement runs, Then each required browser build is loaded with the server build's state at the start
    /// of every window …"; "When the report is written, Then it gives, for each stream, required build and build mode, the
    /// maximum and p99 of each error, and the step and vehicle of each maximum"), and the <c>divergence[]</c> field's "one
    /// result for each stream the build compared (its <c>streams.named</c> plus <c>streams.generated</c>)": Given the shared
    /// run, When it ends, Then it exits 0, and in <c>interp-prebuilt</c> and <c>interp-relinked</c> the candidate's
    /// <c>divergence[]</c> holds, for each required build in the mode's order, exactly one result per stream of the prepared
    /// manifest, in its order, as many as the build's status compared (14 named and 50 generated), each with the manifest's
    /// <c>windowSteps</c> for its stream; every stream but <c>flat-accel-30hz</c> has every error exactly 0, naming no step
    /// or vehicle, <c>WithinBounds</c>; and <c>flat-accel-30hz</c>'s position error is above 0, its maximum at a step from 16
    /// on and at a vehicle, and within bounds. The report's <c>divergence[]</c> gives no problem to <c>validate-report</c>'s
    /// rules.
    /// </summary>
    [Fact]
    public void EachMeasuredModeHasAResultPerRequiredBuildAndStreamItCompared()
    {
        var outcome = run.Value;
        Assert.True(outcome.Result.ExitCode == 0, $"the run exited {outcome.Result.ExitCode}, not 0{outcome.Log}");
        var manifest = ManifestStreams(outcome.Work);
        Assert.Equal(64, manifest.Count);
        var entry = Entry(outcome.Report);
        var results = Results(entry);
        foreach (var mode in MeasuredModes)
        {
            var status = Assert.Single(entry["statuses"]!.AsArray(), node => Text(node!["mode"]) == mode)!;
            var inMode = results.Where(result => Text(result["mode"]) == mode).ToArray();
            Assert.Equal(
                RequiredBuilds[mode].SelectMany(build => manifest.Select(stream => $"{build} {stream.Name}")),
                inMode.Select(result => $"{Text(result["build"])} {Text(result["stream"])}"));
            foreach (var build in RequiredBuilds[mode])
            {
                var streams = Assert.Single(status["builds"]!.AsArray(), node => Text(node!["build"]) == build)!["streams"]!;
                Assert.Equal(14, streams["named"]!.GetValue<int>());
                Assert.Equal(50, streams["generated"]!.GetValue<int>());
                Assert.Equal(64, inMode.Count(result => Text(result["build"]) == build));
            }

            foreach (var result in inMode)
            {
                var stream = Text(result["stream"]);
                var at = $"{mode} {Text(result["build"])} {stream}";
                Assert.True(
                    result["windowSteps"]!.GetValue<int>() == manifest.Single(s => s.Name == stream).WindowSteps,
                    $"{at}: windowSteps is {result["windowSteps"]}, not the manifest's {manifest.Single(s => s.Name == stream).WindowSteps}");
                Assert.Equal(nameof(DivergenceVerdict.WithinBounds), Text(result["verdict"]));
                if (stream == FlatAccel30Hz)
                {
                    var position = result["position"]!;
                    Assert.True(position["max"]!.GetValue<double>() > 0.0, $"{at}: the perturbed windows give no position error");
                    Assert.True(position["step"]!.GetValue<uint>() >= 16u, $"{at}: the position maximum is at step {position["step"]}, before the perturbation at 16");
                    Assert.NotNull(position["vehicle"]);
                    continue;
                }

                foreach (var quantity in Quantities)
                {
                    var statistic = result[quantity]!;
                    Assert.True(
                        statistic["max"]!.GetValue<double>() == 0.0 && statistic["p99"]!.GetValue<double>() == 0.0
                            && statistic["step"] is null && statistic["vehicle"] is null,
                        $"{at}.{quantity}: is {statistic.ToJsonString()}, not exactly 0 naming no step or vehicle");
                }
            }
        }

        Assert.DoesNotContain(SelectionReportValidator.Validate(outcome.Report.ToJsonString()), problem => problem.Contains(".divergence", StringComparison.Ordinal));
    }

    /// <summary>
    /// contracts/selection-report.md, How the report is produced, phase 8: "for each mode with a build that ran,
    /// <c>simcore vehicles divergence --work &lt;work&gt;/&lt;candidate&gt;/agreement --require</c> those builds, in a child
    /// process with the candidate's environment"; and "a child that exits otherwise than 0 or 1 … gives that mode no result,
    /// which the decision rule reads as not within bounds" (so a mode a failed child left unmeasured is never NonExact).
    /// Given the shared run, whose <c>aot</c> divergence child "exits" 2, When it ends, Then it asked for exactly one
    /// <c>divergence</c> child per mode, in mode order, each in the repository with the candidate's name and arguments
    /// <c>vehicles divergence --work &lt;work&gt;/fixture-divergence/agreement --require &lt;the mode's required builds&gt;</c>;
    /// the candidate has no <c>divergence[]</c> result in <c>aot</c> while <c>interp-prebuilt</c> and
    /// <c>interp-relinked</c> keep theirs; and the failed child changed no status: each <c>aot</c> build is still a
    /// <c>Match</c> on 14 named and 50 generated streams.
    /// </summary>
    [Fact]
    public void EachModeHasOneDivergenceChildAndAFailedOneLeavesItsModeWithoutAResult()
    {
        var outcome = run.Value;
        Assert.True(outcome.Result.ExitCode == 0, $"the run exited {outcome.Result.ExitCode}, not 0{outcome.Log}");
        var children = outcome.Requests.Where(request => request.Phase == SelectionRun.DivergencePhaseName).ToArray();
        Assert.Equal(
            RequiredBuilds.Keys.Select(mode => string.Join(' ', ["vehicles", "divergence", "--work", outcome.Work, "--require", string.Join(',', RequiredBuilds[mode])])),
            children.Select(child => string.Join(' ', child.Arguments)));
        Assert.All(children, child =>
        {
            Assert.Equal(SelectionRunDivergenceRun.Candidate, child.Candidate);
            Assert.Equal(RepoPaths.Root, child.WorkingDirectory);
        });

        var entry = Entry(outcome.Report);
        var results = Results(entry);
        Assert.DoesNotContain(results, result => Text(result["mode"]) == "aot");
        Assert.All(MeasuredModes, mode => Assert.Contains(results, result => Text(result["mode"]) == mode));
        var aot = Assert.Single(entry["statuses"]!.AsArray(), node => Text(node!["mode"]) == "aot")!;
        Assert.All(aot["builds"]!.AsArray(), build =>
        {
            Assert.Equal("Match", Text(build!["result"]));
            Assert.Equal(14, build["streams"]!["named"]!.GetValue<int>());
            Assert.Equal(50, build["streams"]!["generated"]!.GetValue<int>());
        });
    }

    /// <summary>The prepared manifest's streams, in order: each name and its window in steps.</summary>
    private static List<(string Name, int WindowSteps)> ManifestStreams(string work)
    {
        using var stream = new FileStream(Path.Combine(work, "manifest.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
        using var manifest = JsonDocument.Parse(stream);
        return [.. manifest.RootElement.GetProperty("streams").EnumerateArray()
            .Select(entry => (entry.GetProperty("name").GetString()!, entry.GetProperty("windowSteps").GetInt32()))];
    }

    private static JsonObject Entry(JsonObject report) =>
        Assert.Single(report["fixtures"]!.AsArray(), node => Text(node!["candidate"]) == SelectionRunDivergenceRun.Candidate)!.AsObject();

    private static JsonObject[] Results(JsonObject entry) => [.. entry["divergence"]!.AsArray().Select(node => node!.AsObject())];

    private static string Text(JsonNode? node) => node is null ? "(null)" : node.GetValue<string>();
}

/// <summary>
/// <see cref="SelectionRunDivergenceTests"/>' shared run, made once, on first use: the selection run of one candidate,
/// <see cref="Candidate"/>, the fixture with <c>--fault browser-hidden-accumulator</c>, with the build-outcome, agreement
/// and windowed phases, outcome files <c>Built</c> with the fixture's fingerprint, the in-process agreement runner, and the
/// production child-process launcher behind a recorder that starts every child but the divergence child of <c>aot</c>.
/// Its work directory is a <see cref="TempDirectories"/> directory, deleted with the fixture.
/// </summary>
public sealed class SelectionRunDivergenceRun : IDisposable
{
    /// <summary>The run's one candidate.</summary>
    public const string Candidate = "fixture-divergence";

    private readonly TempDirectory _directory = TempDirectories.Create("selection-divergence-run");
    private readonly Lazy<SelectionRunDivergenceOutcome> _outcome;

    /// <summary>A shared run that starts on first use.</summary>
    public SelectionRunDivergenceRun() => _outcome = new Lazy<SelectionRunDivergenceOutcome>(Start);

    /// <summary>The shared run's outcome, running it on first use.</summary>
    public SelectionRunDivergenceOutcome Value => _outcome.Value;

    /// <inheritdoc/>
    public void Dispose() => _directory.Dispose();

    private SelectionRunDivergenceOutcome Start()
    {
        var engines = _directory.Combine("engines");
        var publish = _directory.Combine("publish");
        SelectionRunInputTests.WriteBuiltOutcomes(engines, publish, SelectionRunInputTests.FixtureFingerprint());
        var launcher = new SelectionRunInputTests.Launcher(
            new ChildProcessLauncher(),
            request => request.Phase == SelectionRun.DivergencePhaseName && request.Arguments.Contains("node-aot,chromium-worker-aot"));
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var work = _directory.Combine("work");
        var options = new SelectionRunOptions
        {
            RepositoryRoot = RepoPaths.Root,
            WorkDirectory = work,
            RunnerClass = SelectionRunInputTests.RunnerClass,
            Candidates = [new SelectionCandidate(Candidate, EngineCatalog.Fixture, FaultCodes.Code(FaultCode.BrowserHiddenAccumulator))],
            Phases = SelectionPhases.BuildOutcomes | SelectionPhases.Agreement | SelectionPhases.Windowed,
            EnginesDirectory = engines,
            PublishDirectory = publish,
            AgreementRunner = new InProcessAgreementRunner(),
        };

        var result = SelectionRun.Run(options, launcher, stdout, stderr);

        return new SelectionRunDivergenceOutcome(
            result,
            JsonNode.Parse(result.Report!.ToJson())!.AsObject(),
            Path.Combine(work, Candidate, "agreement"),
            [.. launcher.Requests],
            SelectionRunInputTests.Log(stdout, stderr));
    }
}

/// <summary>
/// What <see cref="SelectionRunDivergenceTests"/>' shared run gave: its result and report, the candidate's agreement work
/// directory, every child it asked for in order, and its output for failure messages.
/// </summary>
public sealed record SelectionRunDivergenceOutcome(
    SelectionRunResult Result,
    JsonObject Report,
    string Work,
    IReadOnlyList<ChildProcessRequest> Requests,
    string Log);
