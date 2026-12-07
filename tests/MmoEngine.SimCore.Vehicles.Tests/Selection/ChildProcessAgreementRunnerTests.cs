using System.Collections;
using System.Collections.Concurrent;
using System.Runtime.Intrinsics.X86;
using System.Text.Json.Nodes;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Orchestration;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Vehicles.Tests.Selection;

/// <summary>
/// The agreement phase's runner in <c>vehicles select run</c> (specs/016-vehicle-physics-selection/contracts/vehicles-cli.md
/// #vehicles-select-run; contracts/selection-report.md, phase 7; FR-001 and research R8; tasks.md T095's review fix):
/// each candidate's required builds run in a child process, <c>simcore agreement run-build --work &lt;dir&gt; --build
/// &lt;build&gt;</c>, started through the run's launcher with the candidate's environment, so Bepu's builds step under its
/// vector pin (<c>DOTNET_PreferredVectorBitWidth=128</c>) whatever the run's own process has, and no other candidate's
/// builds carry the variable. <c>ChildProcessAgreementRunner</c> is <c>SelectionRun</c>'s default runner and the one
/// <c>vehicles select run</c> names; it computes a work directory once, in one child, and copies those files to each
/// later build, as the in-process runner does.
/// </summary>
/// <remarks>
/// This test process carries the pin (<c>vehicles.runsettings</c>), so only a child started without it can show that the
/// child's environment, not the caller's, decides: <see cref="TheChildsEnvironmentDecidesWhetherABepuBuildRuns"/> starts
/// real children through the production launcher on a Bepu work directory of one stream, prepared in a fresh process.
/// </remarks>
public sealed class ChildProcessAgreementRunnerTests
{
    private const string VectorPinVariable = "DOTNET_PreferredVectorBitWidth";

    private const string VectorPinValue = "128";

    private const string Marker = "marker.records";

    /// <summary>The required builds of every mode, in the report's order (FR-018).</summary>
    private static readonly string[] RequiredBuilds =
    [
        "node-interp", "node-interp-nojit", "chromium-worker",
        "node-interp-relinked", "node-interp-relinked-nojit", "chromium-worker-relinked",
        "node-aot", "chromium-worker-aot",
    ];

    /// <summary>
    /// FR-001, research R8 (contracts/selection-report.md: "in a child process per candidate with the candidate's
    /// environment (Bepu's vector pin)"), for phase 7: Given a run of the agreement phase alone over <c>bepu</c>,
    /// <c>jolt</c> and <c>fixture</c> with no runner named, in this test process, which carries the pin, through a launcher
    /// that records every child and answers <c>agreement prepare</c> by writing a manifest of one committed stream,
    /// <c>agreement run-build</c> by writing one file into the build's folder, and <c>agreement compare</c> with exit 2,
    /// When the run ends, Then it exits 0; each candidate asked for exactly one <c>agreement run-build</c> child, phase
    /// <c>agreement</c>, in the repository, with the agreement timeout, for its first required build <c>node-interp</c> of
    /// its own work directory; Bepu's child carries <c>DOTNET_PreferredVectorBitWidth=128</c> and no other candidate's
    /// carries the variable; every required build's folder of each work directory holds the file the one child wrote; and
    /// the run's own environment is unchanged.
    /// </summary>
    [Fact]
    public void OnlyBepusAgreementBuildsRunWithTheVectorPin()
    {
        var before = ProcessEnvironment();
        Assert.True(
            before.TryGetValue(VectorPinVariable, out var pin) && pin == VectorPinValue,
            $"The test process must carry {VectorPinVariable}={VectorPinValue} from vehicles.runsettings, so the run has to remove it for other candidates.");
        using var work = TempDirectories.Create("agreement-runner-pin");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var launcher = new ScriptedAgreementLauncher();
        string[] candidates = [EngineCatalog.Bepu, EngineCatalog.Jolt, EngineCatalog.Fixture];
        var options = new SelectionRunOptions
        {
            RepositoryRoot = RepoPaths.Root,
            WorkDirectory = work.Path,
            RunnerClass = "vehicles-tests",
            Candidates = [.. candidates.Select(name => new SelectionCandidate(name, name))],
            Phases = SelectionPhases.Agreement,
        };

        var result = SelectionRun.Run(options, launcher, stdout, stderr);

        Assert.Equal(before, ProcessEnvironment());
        Assert.True(result.ExitCode == 0, $"the run exited {result.ExitCode}, not 0{Environment.NewLine}stdout:{Environment.NewLine}{stdout}{Environment.NewLine}stderr:{Environment.NewLine}{stderr}");
        var requests = launcher.Requests.ToArray();
        foreach (var candidate in candidates)
        {
            var agreementWork = Path.Combine(work.Path, candidate, "agreement");
            var run = Assert.Single(requests, r => r.Candidate == candidate && r.Arguments[1] == "run-build");
            Assert.Equal(["agreement", "run-build", "--work", agreementWork, "--build", RequiredBuilds[0]], run.Arguments);
            Assert.Equal(SelectionRun.AgreementPhaseName, run.Phase);
            Assert.Equal(RepoPaths.Root, run.WorkingDirectory);
            Assert.Equal(SelectionRun.AgreementTimeout, run.Timeout);
            if (candidate == EngineCatalog.Bepu)
            {
                Assert.True(
                    run.Environment.TryGetValue(VectorPinVariable, out var value) && value == VectorPinValue,
                    $"Bepu's agreement run-build child must carry {VectorPinVariable}={VectorPinValue}; it has {value ?? "(none)"}.");
            }
            else
            {
                Assert.False(run.Environment.ContainsKey(VectorPinVariable), $"{candidate}'s agreement run-build child carries {VectorPinVariable}; only Bepu's may.");
            }

            Assert.All(RequiredBuilds, build => Assert.True(
                File.Exists(Path.Combine(agreementWork, build, Marker)),
                $"{candidate}: {build}/ holds no copy of the files the one run-build child wrote"));
        }
    }

    /// <summary>
    /// FR-001, research R8, contracts/vehicles-cli.md (Engines: "A Bepu command checks the vector pin first and exits 2 with
    /// the guard's message when it is missing"): Given two Bepu work directories of <c>flat-accel-30hz</c> alone, each
    /// prepared by <c>agreement prepare --engine bepu --seeds none</c> in a fresh process under the pin, and the
    /// production launcher, When <c>ChildProcessAgreementRunner</c> runs <c>node-interp</c> of the first with an environment
    /// that carries the pin and of the second with one that does not, both from this process, which carries the pin, Then
    /// the first build ran and its <c>flat-accel-30hz.records</c> equals the server's byte for byte; and on a host with AVX2
    /// the second did not run, its reason naming <c>simcore agreement run-build</c> and the guard's
    /// <c>Bepu needs DOTNET_PreferredVectorBitWidth=128</c>, while on a host without AVX2, whose unpinned process is already
    /// in the pinned state, it ran as the first did. The child's environment, not the caller's, decides.
    /// </summary>
    [Fact]
    public void TheChildsEnvironmentDecidesWhetherABepuBuildRuns()
    {
        using var directory = TempDirectories.Create("agreement-runner-bepu");
        var streams = directory.Combine("streams");
        Directory.CreateDirectory(streams);
        using (var source = RepoPaths.OpenRead("simcore", "vehicles", "streams", EngineCatalog.Bepu, "flat-accel-30hz.mmrs"))
        using (var copy = new FileStream(Path.Combine(streams, "flat-accel-30hz.mmrs"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            source.CopyTo(copy);
        }

        var pinned = new Dictionary<string, string?>(StringComparer.Ordinal) { [VectorPinVariable] = VectorPinValue };
        string[] works = [directory.Combine("pinned"), directory.Combine("unpinned")];
        foreach (var work in works)
        {
            var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(
                RepoPaths.Root, pinned, "agreement", "prepare", "--engine", EngineCatalog.Bepu, "--work", work, "--streams", streams, "--seeds", "none");
            Assert.True(exit == 0, $"agreement prepare --engine bepu exited {exit}; stdout: {stdout}; stderr: {stderr}");
        }

        var withPin = ProcessEnvironment();
        withPin[VectorPinVariable] = VectorPinValue;
        var withoutPin = ProcessEnvironment();
        withoutPin.Remove(VectorPinVariable);
        var runner = new ChildProcessAgreementRunner(new ChildProcessLauncher(SimcoreCli.ShippedSimcore));

        var ran = runner.Run(Request(works[0], withPin));
        var unpinned = runner.Run(Request(works[1], withoutPin));

        Assert.True(ran.Ran, $"the pinned child did not run node-interp: {ran.Reason}");
        Assert.Equal(
            File.ReadAllBytes(Path.Combine(works[0], "server", "flat-accel-30hz.records")),
            File.ReadAllBytes(Path.Combine(works[0], "node-interp", "flat-accel-30hz.records")));
        if (Avx2.IsSupported)
        {
            Assert.False(unpinned.Ran, "the child without the pin ran a Bepu build on a host with AVX2");
            Assert.StartsWith("simcore agreement run-build exited 2: ", unpinned.Reason, StringComparison.Ordinal);
            Assert.Contains("Bepu needs DOTNET_PreferredVectorBitWidth=128", unpinned.Reason, StringComparison.Ordinal);
        }
        else
        {
            Assert.True(unpinned.Ran, $"a host without AVX2 is already in the pinned state, so the child must run: {unpinned.Reason}");
        }
    }

    /// <summary>
    /// <c>simcore agreement run-build</c>'s refusals (contracts/vehicles-cli.md#vehicles-select-run): Given the row's
    /// arguments, When the command runs, Then it exits 2 with one <c>agreement run-build: </c> line on stderr naming the
    /// option, nothing on stdout, and no build folder: <c>unknown-build</c> (<c>--build firefox-worker</c>, no mode's
    /// required build), <c>no-manifest</c> (an empty <c>--work</c>) and <c>version-1-manifest</c> (a work directory whose
    /// manifest is 015's version 1).
    /// </summary>
    [Theory]
    [InlineData("unknown-build", "--build")]
    [InlineData("no-manifest", "--work")]
    [InlineData("version-1-manifest", "--work")]
    public void RunBuildRefusesWhatItCannotRun(string row, string option)
    {
        using var work = TempDirectories.Create("agreement-run-build-refused");
        var build = row == "unknown-build" ? "firefox-worker" : RequiredBuilds[0];
        if (row == "version-1-manifest")
        {
            File.WriteAllText(work.Combine("manifest.json"), new JsonObject { ["formatVersion"] = 1, ["streams"] = new JsonArray() }.ToJsonString() + "\n");
        }

        var (exit, stdout, stderr) = SimcoreCli.Run("agreement", "run-build", "--work", work.Path, "--build", build);

        Assert.True(exit == 2, $"{row}: exited {exit}, not 2; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(string.Empty, stdout);
        Assert.Contains(stderr.Split('\n'), line => line.StartsWith($"agreement run-build: {option} ", StringComparison.Ordinal));
        Assert.False(Directory.Exists(work.Combine(build)), $"{row}: the refused command made {build}/");
    }

    private static AgreementRunRequest Request(string work, IReadOnlyDictionary<string, string> environment) => new()
    {
        Candidate = EngineCatalog.Bepu,
        Engine = EngineCatalog.Bepu,
        Mode = "interp-prebuilt",
        Build = RequiredBuilds[0],
        WorkDirectory = work,
        RepositoryRoot = RepoPaths.Root,
        Environment = environment,
    };

    private static SortedDictionary<string, string> ProcessEnvironment()
    {
        var environment = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            environment[(string)entry.Key] = (string?)entry.Value ?? string.Empty;
        }

        return environment;
    }

    /// <summary>
    /// Records every child and answers the agreement phase's three commands without starting a process:
    /// <c>agreement prepare</c> writes a manifest of one committed stream into its <c>--work</c>, <c>agreement
    /// run-build</c> writes <see cref="Marker"/> into <c>&lt;work&gt;/&lt;build&gt;/</c>, and every other child exits 2.
    /// </summary>
    private sealed class ScriptedAgreementLauncher : IChildProcessLauncher
    {
        public ConcurrentQueue<ChildProcessRequest> Requests { get; } = new();

        public ChildProcessResult Run(ChildProcessRequest request)
        {
            Requests.Enqueue(request);
            var arguments = request.Arguments;
            var work = ValueOf(arguments, "--work");
            switch (arguments[1])
            {
                case "prepare" when work is not null:
                    Directory.CreateDirectory(work);
                    File.WriteAllText(
                        Path.Combine(work, "manifest.json"),
                        new JsonObject { ["streams"] = new JsonArray(new JsonObject { ["origin"] = "committed" }) }.ToJsonString() + "\n");
                    return new ChildProcessResult(0, string.Empty, string.Empty, TimedOut: false);
                case "run-build" when work is not null && ValueOf(arguments, "--build") is { } build:
                    Directory.CreateDirectory(Path.Combine(work, build));
                    File.WriteAllText(Path.Combine(work, build, Marker), request.Candidate);
                    return new ChildProcessResult(0, $"{build}: 1 streams run\n", string.Empty, TimedOut: false);
                default:
                    return new ChildProcessResult(2, string.Empty, $"not started: ChildProcessAgreementRunnerTests answers no {arguments[0]} {arguments[1]}\n", TimedOut: false);
            }
        }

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
    }
}
