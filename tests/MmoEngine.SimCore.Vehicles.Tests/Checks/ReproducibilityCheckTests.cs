using System.ComponentModel;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Server.Checks;
using MmoEngine.SimCore.Vehicles.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Checks;

/// <summary>
/// US1 scenario 8's check, <see cref="ReproducibilityCheck"/>, with its children started through a recording launcher
/// in place of the process launcher (tasks.md T056, T072; plan.md's T056, T072 Phase 3 second review decision):
/// "Given any committed vehicle stream of a candidate, When it is stepped in two separate processes on that candidate's server
/// build, Then the check passes only if the per-step state hashes are identical and equal the stream's committed
/// expected hashes." contracts/vehicles-cli.md, <c>vehicles checks</c>: "scenario 8 runs <c>simcore streams verify
/// --engine &lt;engine&gt; --dir &lt;its --streams&gt; --content &lt;its --content&gt;</c> in two child processes, each
/// in its own work directory, and passes when both exit 0".
/// </summary>
/// <remarks>
/// These tests pin what the check launches, where and with which arguments, and what it counts as <c>processes</c>;
/// <c>StreamsVerifyEngineTests</c> runs the real children, and <c>VehiclesChecksCommandTests</c> the command around
/// them. The repository is read read-only: the fixture's pin file, its identity inputs and its committed streams'
/// names. The work directories the check lays out live under the process's temporary directory and are deleted by it.
/// </remarks>
public sealed class ReproducibilityCheckTests
{
    private const string Fixture = EngineCatalog.Fixture;

    /// <summary>The row of <see cref="Faults"/> that passes no <c>--fault</c>.</summary>
    private const string NoFault = "no fault";

    /// <summary>The total a <c>streams verify</c> child prints when every committed fixture stream matches.</summary>
    private const string EveryStreamMatches = "streams verify: 14 streams, 14 match, 0 diverged, 0 not comparable, 0 refused\n";

    /// <summary>The stream the disagreeing children of <see cref="ChildrenThatDisagreeAreServerNotReproducible"/> report.</summary>
    private const string DivergedStream = "flat-accel-30hz";

    /// <summary>The rows of <see cref="BothChildrenRunStreamsVerifyInTheirOwnWorkDirectory"/>: no fault, and the fixture's <c>weak-brake</c>.</summary>
    public static TheoryData<string> Faults => [NoFault, "weak-brake"];

    /// <summary>
    /// The rows of <see cref="ChildrenThatDisagreeAreServerNotReproducible"/>: each child's outcome (<c>match</c>, or
    /// the step at which it reports <c>flat-accel-30hz</c> diverged), the step the failure names and the distinct
    /// divergences the check counts.
    /// </summary>
    public static TheoryData<string, string, uint, double> Disagreements => new()
    {
        { "match", "diverged@15", 15u, 1.0 },
        { "diverged@15", "match", 15u, 1.0 },
        { "diverged@15", "diverged@20", 15u, 2.0 },
    };

    private static string Streams => VehicleRuns.StreamsDirectory(Fixture);

    private static string Content => RepoPaths.Combine("simcore", "vehicles", "content");

    /// <summary>
    /// US1 scenario 8's two separate processes: Given the fixture's committed streams and a launcher that records each
    /// launch, with the files of its working directory at that moment, and whose children exit 0 with every stream
    /// matching, When <c>ReproducibilityCheck.Evaluate</c> runs with the row's fault, Then it launches exactly two
    /// children, each with exactly <c>streams verify --engine fixture --dir &lt;the absolute streams folder&gt;
    /// --content &lt;the absolute content folder&gt;</c> (and <c>--fault weak-brake</c> for that row), each in its own
    /// absolute working directory outside the repository holding exactly the fixture's pin file and identity inputs,
    /// byte for byte the repository's, at their repository paths; it waits for both and disposes both, deletes both
    /// working directories, and passes, measuring <c>differingSteps</c> 0 and <c>processes</c> 2, the two runs it
    /// collected, on the folder's first stream in ordinal order.
    /// </summary>
    [Theory]
    [MemberData(nameof(Faults))]
    public void BothChildrenRunStreamsVerifyInTheirOwnWorkDirectory(string row)
    {
        var fault = row == NoFault ? null : row;
        var launcher = new RecordingLauncher(failAt: null);

        var result = ReproducibilityCheck.Evaluate(Fixture, RepoPaths.Root, Streams, Content, fault, launcher);

        List<string> expected = ["streams", "verify", "--engine", Fixture, "--dir", Path.GetFullPath(Streams), "--content", Path.GetFullPath(Content)];
        if (fault is not null)
        {
            expected.AddRange(["--fault", fault]);
        }

        Assert.Equal(ReproducibilityCheck.Processes, launcher.Launches.Count);
        Assert.Equal(2, launcher.Launches.Count);
        var identityFiles = IdentityFiles();
        foreach (var launch in launcher.Launches)
        {
            Assert.Equal(expected, launch.Request.Arguments);
            var work = launch.Request.WorkingDirectory;
            Assert.True(Path.IsPathFullyQualified(work), $"the working directory {work} is not absolute");
            Assert.False(
                Path.GetFullPath(work).StartsWith(Path.GetFullPath(RepoPaths.Root), StringComparison.Ordinal),
                $"the working directory {work} is inside the repository");
            Assert.Equal(identityFiles.Keys.Order(StringComparer.Ordinal), launch.Files.Keys.Order(StringComparer.Ordinal));
            foreach (var (path, bytes) in identityFiles)
            {
                Assert.True(bytes.AsSpan().SequenceEqual(launch.Files[path]), $"{work}: {path} is not the repository's bytes");
            }

            Assert.False(Directory.Exists(work), $"the working directory {work} was not deleted");
            var run = Assert.IsType<RecordedRun>(launch.Run);
            Assert.True(run.Waited, $"the child in {work} was never waited for");
            Assert.True(run.Disposed, $"the child in {work} was never disposed");
        }

        Assert.NotEqual(launcher.Launches[0].Request.WorkingDirectory, launcher.Launches[1].Request.WorkingDirectory);
        Assert.True(result.Verdict == CheckVerdict.Pass, $"the verdict is {result.Verdict} ({result.Failure}), not Pass");
        Assert.Null(result.Failure);
        Assert.Equal(ReproducibilityCheck.Scenario, result.Scenario);
        Assert.Equal(0.0, Assert.Contains("differingSteps", result.Measured));
        Assert.Equal(2.0, Assert.Contains("processes", result.Measured));
        Assert.Equal(0.0, Assert.Contains("maxDifferingSteps", result.Bounds));
        var first = Directory.GetFiles(Streams, "*.mmrs").Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal).First();
        Assert.Equal(first, result.Stream);
    }

    /// <summary>
    /// contracts/vehicles-cli.md, <c>vehicles checks</c>, exit 2 for "a stream or child process the checks cannot run":
    /// Given a launcher that starts the first child and cannot start the second (the dotnet host is missing, a
    /// <see cref="Win32Exception"/>), When <c>ReproducibilityCheck.Evaluate</c> runs, Then it throws
    /// <see cref="VehicleChecksException"/> whose message is <c>US1.8: the child streams verify runs cannot be set up
    /// (&lt;the reason&gt;)</c>, never a check result; the first child is stopped (disposed without a wait) and both
    /// working directories are deleted.
    /// </summary>
    [Fact]
    public void AChildThatCannotStartCannotRunAndTheOneStartedIsStopped()
    {
        const string Reason = "No such file or directory";
        var launcher = new RecordingLauncher(failAt: 1, () => new Win32Exception(2, Reason));

        var refusal = Assert.Throws<VehicleChecksException>(
            () => ReproducibilityCheck.Evaluate(Fixture, RepoPaths.Root, Streams, Content, null, launcher));

        Assert.Equal($"US1.8: the child streams verify runs cannot be set up ({Reason})", refusal.Message);
        Assert.Equal(2, launcher.Launches.Count);
        var started = Assert.IsType<RecordedRun>(launcher.Launches[0].Run);
        Assert.False(started.Waited, "the started child was waited for, though the second never started");
        Assert.True(started.Disposed, "the started child was not stopped");
        Assert.Null(launcher.Launches[1].Run);
        foreach (var launch in launcher.Launches)
        {
            Assert.False(Directory.Exists(launch.Request.WorkingDirectory), $"the working directory {launch.Request.WorkingDirectory} was not deleted");
        }
    }

    /// <summary>
    /// US1 scenario 8's denial when the two separate processes disagree with each other: Given the fixture's committed
    /// streams and a launcher whose two children report different outcomes, the row's (one matches every stream and the
    /// other exits 1 reporting <c>DIVERGED stream flat-accel-30hz, build server, first divergent step 15, against the
    /// expected hashes</c>, in either order; or both exit 1, the first diverging at step 15 and the second at step 20),
    /// When <c>ReproducibilityCheck.Evaluate</c> runs, Then the check fails with <c>ServerNotReproducible</c> on
    /// <c>flat-accel-30hz</c> at step 15 (the only report, or the first child's when both report one) with bound 0, and
    /// measures <c>differingSteps</c>, the distinct divergences reported (1, or 2 when the children diverge at different
    /// steps), as the failure's measured value, and <c>processes</c> 2; it waits for and disposes both children and
    /// deletes both working directories. A check that read one child's output alone would pass the row whose diverging
    /// child it does not read.
    /// </summary>
    [Theory]
    [MemberData(nameof(Disagreements))]
    public void ChildrenThatDisagreeAreServerNotReproducible(string first, string second, uint step, double differingSteps)
    {
        var launcher = new RecordingLauncher(failAt: null, outputs: [Outcome(first), Outcome(second)]);

        var result = ReproducibilityCheck.Evaluate(Fixture, RepoPaths.Root, Streams, Content, null, launcher);

        Assert.Equal(CheckVerdict.Fail, result.Verdict);
        Assert.Equal(ReproducibilityCheck.Scenario, result.Scenario);
        Assert.Equal(DivergedStream, result.Stream);
        var failure = Assert.IsType<CheckFailure>(result.Failure);
        Assert.Equal(CheckReasons.ServerNotReproducible, failure.Reason);
        Assert.Equal(DivergedStream, failure.Stream);
        Assert.Equal(step, failure.Step);
        Assert.Equal(differingSteps, failure.Measured);
        Assert.Equal(0.0, failure.Bound);
        Assert.Equal(differingSteps, Assert.Contains("differingSteps", result.Measured));
        Assert.Equal(2.0, Assert.Contains("processes", result.Measured));
        Assert.Equal(0.0, Assert.Contains("maxDifferingSteps", result.Bounds));
        Assert.Equal(2, launcher.Launches.Count);
        foreach (var launch in launcher.Launches)
        {
            var run = Assert.IsType<RecordedRun>(launch.Run);
            Assert.True(run.Waited, $"the child in {launch.Request.WorkingDirectory} was never waited for");
            Assert.True(run.Disposed, $"the child in {launch.Request.WorkingDirectory} was never disposed");
            Assert.False(Directory.Exists(launch.Request.WorkingDirectory), $"the working directory {launch.Request.WorkingDirectory} was not deleted");
        }
    }

    /// <summary>
    /// A child's output for a row of <see cref="Disagreements"/>: <c>match</c>, exit 0 with every stream matching; or
    /// <c>diverged@&lt;step&gt;</c>, exit 1 with <c>flat-accel-30hz</c>'s divergence report at that step and the total
    /// line of one diverged stream among the fixture's 14.
    /// </summary>
    private static ReproducibilityCheck.ChildOutput Outcome(string outcome)
    {
        if (outcome == "match")
        {
            return new ReproducibilityCheck.ChildOutput(0, EveryStreamMatches, string.Empty);
        }

        var step = uint.Parse(outcome["diverged@".Length..], System.Globalization.CultureInfo.InvariantCulture);
        return new ReproducibilityCheck.ChildOutput(
            1,
            $"DIVERGED stream {DivergedStream}, build server, first divergent step {step}, against the expected hashes\n"
                + "streams verify: 14 streams, 13 match, 1 diverged, 0 not comparable, 0 refused\n",
            string.Empty);
    }

    /// <summary>The fixture's pin file and identity inputs, by repository path with <c>/</c>, and their bytes.</summary>
    private static Dictionary<string, byte[]> IdentityFiles()
    {
        var pin = EngineCatalog.ReadPinFile(Fixture, RepoPaths.Root);
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["simcore/vehicles/engines/fixture.json"] = RepoPaths.ReadAllBytes("simcore", "vehicles", "engines", "fixture.json"),
        };
        foreach (var input in pin.IdentityInputs)
        {
            files[input] = RepoPaths.ReadAllBytes(input.Split('/'));
        }

        return files;
    }

    /// <summary>Every file under <paramref name="directory"/>, by path relative to it with <c>/</c>, and its bytes.</summary>
    private static Dictionary<string, byte[]> FilesUnder(string directory) =>
        Directory.GetFiles(directory, "*", SearchOption.AllDirectories).ToDictionary(
            path => Path.GetRelativePath(directory, path).Replace(Path.DirectorySeparatorChar, '/'),
            File.ReadAllBytes,
            StringComparer.Ordinal);

    /// <summary>One launch: the request, the files of its working directory when it was made, and the run it started, if any.</summary>
    private sealed record Launch(ReproducibilityCheck.ChildRequest Request, Dictionary<string, byte[]> Files, ReproducibilityCheck.IChildRun? Run);

    /// <summary>
    /// Records each launch; the launch at index <c>failAt</c> throws the given exception, and every other one starts a
    /// child that exits with <c>outputs</c>' entry at its index, or, without <c>outputs</c>, exits 0 with every stream
    /// matching.
    /// </summary>
    private sealed class RecordingLauncher(
        int? failAt,
        Func<Exception>? failure = null,
        IReadOnlyList<ReproducibilityCheck.ChildOutput>? outputs = null) : ReproducibilityCheck.IChildLauncher
    {
        public List<Launch> Launches { get; } = [];

        public ReproducibilityCheck.IChildRun Start(ReproducibilityCheck.ChildRequest request)
        {
            var files = FilesUnder(request.WorkingDirectory);
            if (Launches.Count == failAt)
            {
                Launches.Add(new Launch(request, files, null));
                throw failure!();
            }

            var run = new RecordedRun(outputs?[Launches.Count] ?? new ReproducibilityCheck.ChildOutput(0, EveryStreamMatches, string.Empty));
            Launches.Add(new Launch(request, files, run));
            return run;
        }
    }

    /// <summary>A child that has exited with <paramref name="output"/>; it records whether it was waited for and disposed.</summary>
    private sealed class RecordedRun(ReproducibilityCheck.ChildOutput output) : ReproducibilityCheck.IChildRun
    {
        public bool Waited { get; private set; }

        public bool Disposed { get; private set; }

        public ReproducibilityCheck.ChildOutput Wait()
        {
            Waited = true;
            return output;
        }

        public void Dispose() => Disposed = true;
    }
}
