using System.Buffers.Binary;
using System.Globalization;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Orchestration;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Vehicles.Tests.Selection;

/// <summary>
/// The in-process agreement runner and <c>simcore agreement run-build</c>, which is that runner in a child process, on a
/// work directory that cannot run (FR-021: a failure is recorded with its reason and the selection run continues;
/// contracts/selection-report.md, phase 7: "A child that fails makes the builds of its work directory <c>NotRun</c> with
/// its last message"; contracts/vehicles-cli.md#vehicles-select-run, <c>agreement run-build</c>'s exit 2). A work
/// directory file that cannot be read, or a server <c>.windows</c> file that is not whole records, is the work
/// directory's failure: the runner's streams run side by side, and the failure of one of them reaches the caller as
/// itself, not as an <see cref="AggregateException"/> that escapes the agreement phase and stops the whole run.
/// </summary>
/// <remarks>
/// Each row prepares its own fixture work directory of <c>flat-accel-30hz</c> alone, <c>agreement prepare --engine
/// fixture --seeds none</c> in a fresh process whose working directory is the repository, which it only reads, into a
/// unique <see cref="TempDirectories"/> directory, then breaks one file of it. The fixture needs no vector pin.
/// </remarks>
public sealed class InProcessAgreementRunnerTests
{
    private const string FlatAccel30 = "flat-accel-30hz";

    private const string NotRunPrefix = "the in-process runner could not run the work directory: ";

    private const string RunBuildPrefix = "agreement run-build: ";

    /// <summary>The window head (<c>u32 startStep | u32 recordCount</c>) of a <c>.windows</c> file.</summary>
    private const int WindowHeadLength = 8;

    /// <summary>The bytes cut from the end of <c>server/flat-accel-30hz.windows</c>: part of its last record.</summary>
    private const int CutBytes = 3;

    private const int RecordLayout = 2;

    /// <summary>Rows: <c>missing-stream</c> (the work directory's <c>streams/flat-accel-30hz.mmrs</c> deleted) and <c>truncated-server-windows</c>.</summary>
    public static TheoryData<string> BrokenWorkCases => ["missing-stream", "truncated-server-windows"];

    /// <summary>
    /// FR-021 and contracts/selection-report.md, phase 7: Given a prepared fixture work directory of
    /// <c>flat-accel-30hz</c> alone with (<c>missing-stream</c>) its <c>streams/flat-accel-30hz.mmrs</c> deleted, or
    /// (<c>truncated-server-windows</c>) the last 3 bytes of its <c>server/flat-accel-30hz.windows</c> cut, so its last
    /// window no longer holds its declared records, When <c>InProcessAgreementRunner.Run</c> runs <c>node-interp</c> and
    /// then <c>node-aot</c> of it, Then no exception escapes, both builds are not run with the same reason, which starts
    /// <c>the in-process runner could not run the work directory: </c> and names the missing file (<c>flat-accel-30hz.mmrs</c>)
    /// or is <c>server/flat-accel-30hz.windows: the window restarted at step &lt;s&gt; does not hold &lt;n&gt; whole
    /// records</c> for the last window's start and count; and When <c>simcore agreement run-build --work &lt;it&gt; --build node-interp</c> runs in a fresh process, Then it
    /// exits 2 with nothing on stdout and one <c>agreement run-build: node-interp: </c> line on stderr holding the same
    /// message, and no unhandled exception.
    /// </summary>
    [Theory]
    [MemberData(nameof(BrokenWorkCases))]
    public void AWorkDirectoryThatCannotRunIsNotRunNeverAnException(string caseName)
    {
        using var directory = TempDirectories.Create($"in-process-runner-{caseName}");
        var work = Prepare(directory);
        string expected;
        switch (caseName)
        {
            case "missing-stream":
                File.Delete(Path.Combine(work, "streams", FlatAccel30 + ".mmrs"));
                expected = FlatAccel30 + ".mmrs";
                break;
            case "truncated-server-windows":
                var windowsPath = Path.Combine(work, "server", FlatAccel30 + ".windows");
                var windows = File.ReadAllBytes(windowsPath);
                var (start, count) = LastWindow(windows);
                File.WriteAllBytes(windowsPath, windows[..^CutBytes]);
                expected = string.Create(
                    CultureInfo.InvariantCulture,
                    $"server/{FlatAccel30}.windows: the window restarted at step {start} does not hold {count} whole records");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown row.");
        }

        var runner = new InProcessAgreementRunner();
        var first = runner.Run(Request(work, "node-interp"));
        var second = runner.Run(Request(work, "node-aot"));

        foreach (var (build, result) in new[] { ("node-interp", first), ("node-aot", second) })
        {
            Assert.False(result.Ran, $"{caseName}: {build} ran on a work directory that cannot run");
            Assert.NotNull(result.Reason);
            Assert.StartsWith(NotRunPrefix, result.Reason, StringComparison.Ordinal);
            Assert.Contains(expected, result.Reason, StringComparison.Ordinal);
        }

        Assert.Equal(first.Reason, second.Reason);

        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess("agreement", "run-build", "--work", work, "--build", "node-interp");

        Assert.True(exit == 2, $"{caseName}: agreement run-build exited {exit}, not 2; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(string.Empty, stdout);
        Assert.DoesNotContain("Unhandled exception", stderr, StringComparison.Ordinal);
        var line = Assert.Single(stderr.Split('\n'), line => line.StartsWith(RunBuildPrefix, StringComparison.Ordinal));
        Assert.StartsWith(RunBuildPrefix + "node-interp: ", line, StringComparison.Ordinal);
        Assert.Contains(expected, line, StringComparison.Ordinal);
    }

    /// <summary>
    /// Prepares <c>&lt;directory&gt;/work</c> with <c>agreement prepare --engine fixture --seeds none</c> on a folder
    /// holding a copy of the committed <c>simcore/vehicles/streams/fixture/flat-accel-30hz.mmrs</c> alone.
    /// </summary>
    private static string Prepare(TempDirectory directory)
    {
        var streams = directory.Combine("streams");
        Directory.CreateDirectory(streams);
        using (var source = RepoPaths.OpenRead("simcore", "vehicles", "streams", EngineCatalog.Fixture, FlatAccel30 + ".mmrs"))
        using (var copy = new FileStream(Path.Combine(streams, FlatAccel30 + ".mmrs"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            source.CopyTo(copy);
        }

        var work = directory.Combine("work");
        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(
            "agreement", "prepare", "--engine", EngineCatalog.Fixture, "--work", work, "--streams", streams, "--seeds", "none");
        Assert.True(exit == 0, $"agreement prepare --engine fixture --seeds none exited {exit}; stdout: {stdout}; stderr: {stderr}");
        return work;
    }

    /// <summary>The start step and record count of the last window of a whole <c>.windows</c> file.</summary>
    private static (uint Start, uint Count) LastWindow(byte[] windows)
    {
        var (start, count, offset) = (0u, 0u, 0);
        while (offset < windows.Length)
        {
            Assert.True(windows.Length - offset >= WindowHeadLength, $"the server's windows file has {windows.Length - offset} bytes at {offset}, too few for a window head");
            start = BinaryPrimitives.ReadUInt32LittleEndian(windows.AsSpan(offset));
            count = BinaryPrimitives.ReadUInt32LittleEndian(windows.AsSpan(offset + 4));
            offset += WindowHeadLength;
            for (var i = 0u; i < count; i++)
            {
                Assert.True(
                    StepRecord.TryRead(windows.AsSpan(offset), RecordLayout, out _, out _, out _, out _, out var length),
                    $"the server's window restarted at step {start} holds no whole record {i}");
                offset += length;
            }
        }

        Assert.True(count > 0, "the server's windows file holds no window");
        return (start, count);
    }

    private static AgreementRunRequest Request(string work, string build) => new()
    {
        Candidate = EngineCatalog.Fixture,
        Engine = EngineCatalog.Fixture,
        Mode = build == "node-aot" ? "aot" : "interp-prebuilt",
        Build = build,
        WorkDirectory = work,
        RepositoryRoot = RepoPaths.Root,
    };
}
