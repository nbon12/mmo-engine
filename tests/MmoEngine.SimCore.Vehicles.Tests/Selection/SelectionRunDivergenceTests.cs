using System.Collections.Concurrent;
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

    /// <summary>
    /// contracts/selection-report.md, Fields, <c>divergence[]</c> ("the array is empty for an entry whose agreement did not
    /// run") and phase 8 ("for each mode with a build that ran"): Given a run of the build-outcome, agreement and windowed
    /// phases over one fixture candidate whose native <c>server</c> outcome file says <c>BuildFailed</c>, so the build-outcome
    /// phase makes it NotBuilt in every mode and its agreement is skipped, and a launcher that records every child and
    /// starts none, When the run ends, Then it exits 0; the candidate is NotBuilt in every mode; its agreement did not run
    /// (no build result, and every required build of every mode in its report entry <c>NotRun</c> with the reason
    /// <c>skipped: NotBuilt decides every mode</c>); no <c>divergence</c> child was asked for; and the candidate's
    /// report entry has a <c>divergence</c> member that is an empty array.
    /// </summary>
    [Fact]
    public void AnEntryWhoseAgreementDidNotRunHasAnEmptyDivergence()
    {
        const string Candidate = "fixture-not-built";
        using var directory = TempDirectories.Create("selection-divergence-not-built");
        var engines = directory.Combine("engines");
        var publish = directory.Combine("publish");
        var fingerprint = SelectionRunInputTests.FixtureFingerprint();
        SelectionRunInputTests.WriteBuiltOutcomes(engines, publish, fingerprint);
        var failed = SelectionRunInputTests.ServerOutcome("BuildFailed", fingerprint);
        failed["step"] = "cmake --build";
        failed["lastLines"] = new JsonArray("cmake --build failed");
        SelectionRunInputTests.WriteJson(SelectionRunInputTests.ServerOutcomesPath(engines), new JsonArray(failed));
        var launcher = new SelectionRunInputTests.Launcher(inner: null, _ => true);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var options = new SelectionRunOptions
        {
            RepositoryRoot = RepoPaths.Root,
            WorkDirectory = directory.Combine("work"),
            RunnerClass = SelectionRunInputTests.RunnerClass,
            Candidates = [new SelectionCandidate(Candidate, EngineCatalog.Fixture)],
            Phases = SelectionPhases.BuildOutcomes | SelectionPhases.Agreement | SelectionPhases.Windowed,
            EnginesDirectory = engines,
            PublishDirectory = publish,
            AgreementRunner = new InProcessAgreementRunner(),
        };

        var result = SelectionRun.Run(options, launcher, stdout, stderr);

        var log = SelectionRunInputTests.Log(stdout, stderr);
        Assert.True(result.ExitCode == 0, $"the run exited {result.ExitCode}, not 0{log}");
        var candidate = Assert.Single(result.Candidates);
        foreach (var mode in RequiredBuilds.Keys)
        {
            var decided = StatusTable.Decide(candidate, mode);
            Assert.True(decided.Status == CandidateStatus.NotBuilt, $"{Candidate} is {decided.Status} in {mode}, not NotBuilt{log}");
        }

        Assert.Empty(candidate.Agreement);
        Assert.DoesNotContain(launcher.Requests, request => request.Phase == SelectionRun.DivergencePhaseName);
        Assert.Empty(candidate.Divergence);
        var entry = Entry(JsonNode.Parse(result.Report!.ToJson())!.AsObject(), Candidate);
        Assert.Equal(
            RequiredBuilds.SelectMany(mode => mode.Value.Select(build => $"{mode.Key} {build} NotRun skipped: NotBuilt decides every mode")),
            entry["statuses"]!.AsArray().SelectMany(status => status!["builds"]!.AsArray().Select(build =>
                $"{Text(status["mode"])} {Text(build!["build"])} {Text(build["result"])} {Text(build["reason"])}")));
        Assert.True(entry.ContainsKey("divergence"), $"{Candidate}'s report entry has no divergence member");
        Assert.Empty(Assert.IsType<JsonArray>(entry["divergence"]));
    }

    /// <summary>
    /// contracts/selection-report.md, How the report is produced, phase 8 ("a child that exits otherwise than 0 or 1, runs
    /// past its timeout, or writes a file that cannot be read gives that mode no result"; "the phase decides no status"):
    /// Given a run of the build-outcome, agreement and windowed phases over one fixture candidate, with the in-process
    /// agreement runner and the production launcher behind a stub that gives the candidate's <c>agreement prepare</c> child
    /// one stream, <c>flat-accel-30hz</c> (<c>--streams</c> a folder holding a copy of the committed stream, <c>--seeds
    /// none</c>), so the run stays small, and that answers the <c>interp-relinked</c> <c>divergence</c> child by writing
    /// <c>{</c>, which is not JSON, to <c>report/divergence.json</c> and exiting 0, When the run ends, Then it exits 0; it
    /// asked for one <c>divergence</c> child per mode, in mode order, the <c>interp-relinked</c> one answered with the
    /// unreadable file in the candidate's <c>agreement/report/divergence.json</c>; the candidate has no <c>divergence[]</c> result in
    /// <c>interp-relinked</c>; <c>interp-prebuilt</c> and <c>aot</c> keep theirs, one per required build, in order, on
    /// <c>flat-accel-30hz</c>, each exactly 0 and <c>WithinBounds</c>, since the fixture's windows are the server's; and the
    /// unreadable file changed no status: every required build of every mode is a <c>Match</c> on one named stream.
    /// </summary>
    [Fact]
    public void ADivergenceFileThatCannotBeReadLeavesItsModeWithoutAResult()
    {
        const string Candidate = "fixture-unreadable";
        const string UnreadableMode = "interp-relinked";
        using var directory = TempDirectories.Create("selection-divergence-unreadable");
        var engines = directory.Combine("engines");
        var publish = directory.Combine("publish");
        SelectionRunInputTests.WriteBuiltOutcomes(engines, publish, SelectionRunInputTests.FixtureFingerprint());
        var streams = directory.Combine("streams");
        Directory.CreateDirectory(streams);
        using (var source = RepoPaths.OpenRead("simcore", "vehicles", "streams", EngineCatalog.Fixture, FlatAccel30Hz + ".mmrs"))
        using (var target = new FileStream(Path.Combine(streams, FlatAccel30Hz + ".mmrs"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            source.CopyTo(target);
        }

        var launcher = new OneStreamLauncher(streams, string.Join(',', RequiredBuilds[UnreadableMode]));
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var options = new SelectionRunOptions
        {
            RepositoryRoot = RepoPaths.Root,
            WorkDirectory = directory.Combine("work"),
            RunnerClass = SelectionRunInputTests.RunnerClass,
            Candidates = [new SelectionCandidate(Candidate, EngineCatalog.Fixture)],
            Phases = SelectionPhases.BuildOutcomes | SelectionPhases.Agreement | SelectionPhases.Windowed,
            EnginesDirectory = engines,
            PublishDirectory = publish,
            AgreementRunner = new InProcessAgreementRunner(),
        };

        var result = SelectionRun.Run(options, launcher, stdout, stderr);

        var log = SelectionRunInputTests.Log(stdout, stderr);
        Assert.True(result.ExitCode == 0, $"the run exited {result.ExitCode}, not 0{log}");
        Assert.Equal(Path.Combine(options.WorkDirectory, Candidate, "agreement", "report", "divergence.json"), launcher.Unreadable);
        Assert.Equal(
            RequiredBuilds.Keys.Select(mode => string.Join(',', RequiredBuilds[mode])),
            launcher.Requests.Where(request => request.Phase == SelectionRun.DivergencePhaseName).Select(request => request.Arguments[^1]));
        var entry = Entry(JsonNode.Parse(result.Report!.ToJson())!.AsObject(), Candidate);
        var results = Results(entry);
        Assert.Equal(
            RequiredBuilds.Where(mode => mode.Key != UnreadableMode).SelectMany(mode => mode.Value.Select(build => $"{mode.Key} {build} {FlatAccel30Hz}")),
            results.Select(item => $"{Text(item["mode"])} {Text(item["build"])} {Text(item["stream"])}"));
        Assert.All(results, item =>
        {
            Assert.Equal(nameof(DivergenceVerdict.WithinBounds), Text(item["verdict"]));
            Assert.All(Quantities, quantity => Assert.True(
                item[quantity]!["max"]!.GetValue<double>() == 0.0 && item[quantity]!["step"] is null,
                $"{Text(item["mode"])} {Text(item["build"])}.{quantity}: is {item[quantity]!.ToJsonString()}, not exactly 0"));
        });

        var candidate = Assert.Single(result.Candidates);
        Assert.Equal(
            RequiredBuilds.SelectMany(mode => mode.Value.Select(build => $"{mode.Key} {build} Match 1 0")),
            candidate.Agreement.Select(build => $"{build.Mode} {build.Build} {build.Result} {build.Streams.Named} {build.Streams.Generated}"));
    }

    /// <summary>The prepared manifest's streams, in order: each name and its window in steps.</summary>
    private static List<(string Name, int WindowSteps)> ManifestStreams(string work)
    {
        using var stream = new FileStream(Path.Combine(work, "manifest.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
        using var manifest = JsonDocument.Parse(stream);
        return [.. manifest.RootElement.GetProperty("streams").EnumerateArray()
            .Select(entry => (entry.GetProperty("name").GetString()!, entry.GetProperty("windowSteps").GetInt32()))];
    }

    private static JsonObject Entry(JsonObject report, string candidate = SelectionRunDivergenceRun.Candidate) =>
        Assert.Single(report["fixtures"]!.AsArray(), node => Text(node!["candidate"]) == candidate)!.AsObject();

    private static JsonObject[] Results(JsonObject entry) => [.. entry["divergence"]!.AsArray().Select(node => node!.AsObject())];

    private static string Text(JsonNode? node) => node is null ? "(null)" : node.GetValue<string>();

    /// <summary>
    /// The launcher of <see cref="ADivergenceFileThatCannotBeReadLeavesItsModeWithoutAResult"/>: records every child; gives
    /// the <c>agreement prepare</c> child <c>--streams <paramref name="streams"/> --seeds none</c>; answers the
    /// <c>divergence</c> child whose <c>--require</c> is <paramref name="unreadableBuilds"/> by writing <c>{</c> to its work
    /// directory's <c>report/divergence.json</c> and exiting 0, starting nothing; and starts every other child with the
    /// production launcher.
    /// </summary>
    private sealed class OneStreamLauncher(string streams, string unreadableBuilds) : IChildProcessLauncher
    {
        private readonly ChildProcessLauncher _inner = new();

        public ConcurrentQueue<ChildProcessRequest> Requests { get; } = new();

        /// <summary>The <c>report/divergence.json</c> it wrote <c>{</c> to, or null.</summary>
        public string? Unreadable { get; private set; }

        public ChildProcessResult Run(ChildProcessRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            Requests.Enqueue(request);
            var arguments = request.Arguments;
            if (request.Phase == SelectionRun.AgreementPhaseName && arguments.Take(2).SequenceEqual(["agreement", "prepare"], StringComparer.Ordinal))
            {
                return _inner.Run(request with { Arguments = [.. arguments, "--streams", streams, "--seeds", "none"] });
            }

            if (request.Phase == SelectionRun.DivergencePhaseName && arguments[^1] == unreadableBuilds)
            {
                var work = arguments[arguments.ToList().IndexOf("--work") + 1];
                var report = Path.Combine(work, "report", "divergence.json");
                Directory.CreateDirectory(Path.GetDirectoryName(report)!);
                File.WriteAllText(report, "{");
                Unreadable = report;
                return new ChildProcessResult(0, string.Empty, string.Empty, TimedOut: false);
            }

            return _inner.Run(request);
        }
    }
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
