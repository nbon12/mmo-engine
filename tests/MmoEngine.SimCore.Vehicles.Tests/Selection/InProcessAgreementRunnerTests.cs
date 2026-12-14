using System.Buffers.Binary;
using System.Globalization;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Orchestration;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Vehicles.Tests.Selection;

/// <summary>
/// The in-process agreement runner and <c>simcore agreement run-build</c>, the command that runs that runner (the
/// selection run starts it as a child process), on a
/// work directory that cannot run (FR-021: a failure is recorded with its reason and the selection run continues;
/// contracts/selection-report.md, phase 7: "A child that fails makes the builds of its work directory <c>NotRun</c> with
/// its last message"; contracts/vehicles-cli.md#vehicles-select-run, <c>agreement run-build</c>'s exit 2). A work
/// directory file that cannot be read, or a server <c>.windows</c> file that is not whole records, is the work
/// directory's failure: the runner's streams run side by side, and the failure of one of them reaches the caller as
/// itself, not as an <see cref="AggregateException"/> that escapes the agreement phase and stops the whole run. And a
/// rerun over a build folder an earlier run wrote: each output renamed into place and its other form removed, as 015's
/// runners write them, so no earlier error file sits beside a fresh output, nor the reverse.
/// </summary>
/// <remarks>
/// Each row prepares its own fixture work directory of <c>flat-accel-30hz</c> alone, <c>agreement prepare --engine
/// fixture --seeds none</c> run in process with the repository as the one it reads (<see cref="SimcoreCli.RunInProcess(string[])"/>,
/// tasks.md T134), which it only reads, into a unique <see cref="TempDirectories"/> directory, then breaks one file of
/// it, or plants an earlier run's files in a build folder; the commands the rows run, run in process the same way. The
/// fixture needs no vector pin.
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

    /// <summary>The text planted in an earlier run's error files.</summary>
    private const string StaleError = "stale failure from an earlier run\n";

    /// <summary>Rows: <c>missing-stream</c> (the work directory's <c>streams/flat-accel-30hz.mmrs</c> deleted) and <c>truncated-server-windows</c>.</summary>
    public static TheoryData<string> BrokenWorkCases => ["missing-stream", "truncated-server-windows"];

    /// <summary>
    /// Rows of <see cref="ARerunReplacesEachOutputAndRemovesItsOtherForm"/>: <c>run-build</c> (<c>node-interp</c> run again
    /// by <c>InProcessAgreementRunner.RunBuild</c>, which <c>simcore agreement run-build</c> is) and <c>copy</c>
    /// (<c>node-interp-nojit</c>, the second build <c>InProcessAgreementRunner.Run</c> is asked for, which gets the first
    /// build's files through <c>CopyBuild</c>, as the child-process runner's later builds do).
    /// </summary>
    public static TheoryData<string> RerunPaths => ["run-build", "copy"];

    /// <summary>
    /// FR-021 and contracts/selection-report.md, phase 7: Given a prepared fixture work directory of
    /// <c>flat-accel-30hz</c> alone with (<c>missing-stream</c>) its <c>streams/flat-accel-30hz.mmrs</c> deleted, or
    /// (<c>truncated-server-windows</c>) the last 3 bytes of its <c>server/flat-accel-30hz.windows</c> cut, so its last
    /// window no longer holds its declared records, When <c>InProcessAgreementRunner.Run</c> runs <c>node-interp</c> and
    /// then <c>node-aot</c> of it, Then no exception escapes, both builds are not run with the same reason, which starts
    /// <c>the in-process runner could not run the work directory: </c> and names the missing file (<c>flat-accel-30hz.mmrs</c>)
    /// or is <c>server/flat-accel-30hz.windows: the window restarted at step &lt;s&gt; does not hold &lt;n&gt; whole
    /// records</c> for the last window's start and count; and When <c>simcore agreement run-build --work &lt;it&gt; --build node-interp</c> runs, Then it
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

        var (exit, stdout, stderr) = SimcoreCli.RunInProcess("agreement", "run-build", "--work", work, "--build", "node-interp");

        Assert.True(exit == 2, $"{caseName}: agreement run-build exited {exit}, not 2; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(string.Empty, stdout);
        Assert.DoesNotContain("Unhandled exception", stderr, StringComparison.Ordinal);
        var line = Assert.Single(stderr.Split('\n'), line => line.StartsWith(RunBuildPrefix, StringComparison.Ordinal));
        Assert.StartsWith(RunBuildPrefix + "node-interp: ", line, StringComparison.Ordinal);
        Assert.Contains(expected, line, StringComparison.Ordinal);
    }

    /// <summary>
    /// 015's runner contract, which <c>agreement run-build</c> stands in for (specs/015-shared-simulation-core/contracts/wasm-api.md:
    /// each output is written through a temporary file renamed into place, "once it is in place, its other form is removed
    /// (<c>&lt;stream&gt;.error.txt</c> for <c>&lt;stream&gt;.records</c> and the reverse …), so an error file never sits
    /// beside the output it stands in place of"; 015's simcore-cli.md, Settings, every file written atomically): Given a
    /// prepared fixture work directory of <c>flat-accel-30hz</c> alone whose build folder (the row's: <c>node-interp</c>
    /// after a clean run, or a new <c>node-interp-nojit</c>) holds an earlier run's <c>flat-accel-30hz.error.txt</c>,
    /// <c>flat-accel-30hz.windows.error.txt</c> and <c>tables.error.txt</c> and a truncated <c>flat-accel-30hz.records</c>,
    /// held open by a reader, When the build runs again (<c>run-build</c>: <c>InProcessAgreementRunner.RunBuild</c>;
    /// <c>copy</c>: <c>InProcessAgreementRunner.Run</c> of <c>node-interp</c> and then <c>node-interp-nojit</c>), Then the
    /// folder holds exactly <c>flat-accel-30hz.records</c>, <c>flat-accel-30hz.windows</c> and <c>tables.bin</c>, no error
    /// file and no <c>.tmp</c> file, each byte for byte a clean run's; the reader opened before the run still reads the
    /// truncated bytes, so the records were renamed into place, never written over in place; and <c>simcore agreement
    /// compare --work &lt;it&gt; --require &lt;the build&gt;</c>, run in the repository (it computes the fixture's identity
    /// from there), exits 0 printing <c>agreement: match</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(RerunPaths))]
    public void ARerunReplacesEachOutputAndRemovesItsOtherForm(string path)
    {
        using var directory = TempDirectories.Create($"in-process-runner-rerun-{path}");
        var work = Prepare(directory);
        InProcessAgreementRunner.RunBuild(work, "node-interp", RepoPaths.Root);
        var clean = Files(Path.Combine(work, "node-interp"));
        Assert.Equal(new[] { FlatAccel30 + ".records", FlatAccel30 + ".windows", "tables.bin" }, clean.Keys);
        var build = path == "run-build" ? "node-interp" : "node-interp-nojit";
        var folder = Path.Combine(work, build);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, FlatAccel30 + ".error.txt"), StaleError);
        File.WriteAllText(Path.Combine(folder, FlatAccel30 + ".windows.error.txt"), StaleError);
        File.WriteAllText(Path.Combine(folder, "tables.error.txt"), StaleError);
        var planted = clean[FlatAccel30 + ".records"][..^5];
        var recordsPath = Path.Combine(folder, FlatAccel30 + ".records");
        File.WriteAllBytes(recordsPath, planted);

        using (var reader = new FileStream(recordsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (path == "run-build")
            {
                InProcessAgreementRunner.RunBuild(work, build, RepoPaths.Root);
            }
            else
            {
                var runner = new InProcessAgreementRunner();
                Assert.True(runner.Run(Request(work, "node-interp")).Ran, "node-interp did not run");
                Assert.True(runner.Run(Request(work, build)).Ran, $"{build} did not run");
            }

            var read = new byte[planted.Length + 1];
            var length = reader.ReadAtLeast(read, read.Length, throwOnEndOfStream: false);
            Assert.True(
                read.AsSpan(0, length).SequenceEqual(planted),
                $"{path}: the reader opened before the run reads {length} bytes, not the {planted.Length} planted; the records must be renamed into place");
        }

        var after = Files(folder);
        Assert.Equal(clean.Keys, after.Keys);
        foreach (var (name, bytes) in clean)
        {
            Assert.True(bytes.AsSpan().SequenceEqual(after[name]), $"{path}: {build}/{name} is not a clean run's bytes");
        }

        var (exit, stdout, stderr) = SimcoreCli.RunInProcess("agreement", "compare", "--work", work, "--require", build);
        Assert.True(exit == 0, $"{path}: agreement compare --require {build} exited {exit}; stdout: {stdout}; stderr: {stderr}");
        Assert.Contains("agreement: match", stdout.Split('\n'));
    }

    /// <summary>
    /// The reverse of <see cref="ARerunReplacesEachOutputAndRemovesItsOtherForm"/>, an error file in place of an earlier
    /// output: Given a prepared fixture work directory of <c>flat-accel-30hz</c> alone whose <c>node-interp</c> a clean run
    /// wrote (<c>.records</c>, <c>.windows</c>, <c>tables.bin</c>), then its stream corrupted (one byte flipped, so the
    /// trailer no longer matches), When <c>InProcessAgreementRunner.RunBuild</c> runs <c>node-interp</c> again, Then the
    /// folder holds exactly <c>flat-accel-30hz.error.txt</c> and <c>flat-accel-30hz.windows.error.txt</c>, each the
    /// decoder's checksum refusal (<c>stream checksum at offset …</c>), and <c>tables.bin</c>: no earlier
    /// <c>.records</c> or <c>.windows</c> beside the error files that stand in their place, and no <c>.tmp</c> file.
    /// </summary>
    [Fact]
    public void AStreamThatFailsOnARerunReplacesItsEarlierOutputs()
    {
        using var directory = TempDirectories.Create("in-process-runner-rerun-error");
        var work = Prepare(directory);
        InProcessAgreementRunner.RunBuild(work, "node-interp", RepoPaths.Root);
        var folder = Path.Combine(work, "node-interp");
        Assert.Equal(new[] { FlatAccel30 + ".records", FlatAccel30 + ".windows", "tables.bin" }, Files(folder).Keys);
        var streamPath = Path.Combine(work, "streams", FlatAccel30 + ".mmrs");
        var stream = File.ReadAllBytes(streamPath);
        stream[stream.Length / 2] ^= 1;
        File.WriteAllBytes(streamPath, stream);

        InProcessAgreementRunner.RunBuild(work, "node-interp", RepoPaths.Root);

        var after = Files(folder);
        Assert.Equal(new[] { FlatAccel30 + ".error.txt", FlatAccel30 + ".windows.error.txt", "tables.bin" }, after.Keys);
        foreach (var name in new[] { FlatAccel30 + ".error.txt", FlatAccel30 + ".windows.error.txt" })
        {
            Assert.StartsWith("stream checksum at offset ", System.Text.Encoding.UTF8.GetString(after[name]), StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// The failure half of 015's write rule ("an interrupted run never leaves a half-written file"): Given a prepared
    /// fixture work directory of <c>flat-accel-30hz</c> alone whose build folder holds a directory named
    /// <c>flat-accel-30hz.records</c>, so no file can be renamed into that place, When the build runs (<c>run-build</c>:
    /// <c>InProcessAgreementRunner.RunBuild</c> of <c>node-interp</c>; <c>copy</c>: <c>InProcessAgreementRunner.Run</c> of
    /// <c>node-interp</c> and then <c>node-interp-nojit</c>, the folder in the way being the second's), Then
    /// <c>RunBuild</c> throws the <see cref="IOException"/> itself, which <c>agreement run-build</c> exits 2 for, and
    /// <c>Run</c> returns not run with <c>the files of node-interp cannot be copied to node-interp-nojit: …</c>, never an
    /// exception; and the build folder holds no <c>.tmp</c> file: the temporary file is deleted.
    /// </summary>
    [Theory]
    [MemberData(nameof(RerunPaths))]
    public void AWriteThatFailsLeavesNoTemporaryFile(string path)
    {
        using var directory = TempDirectories.Create($"in-process-runner-write-fails-{path}");
        var work = Prepare(directory);
        var build = path == "run-build" ? "node-interp" : "node-interp-nojit";
        var folder = Path.Combine(work, build);
        Directory.CreateDirectory(Path.Combine(folder, FlatAccel30 + ".records"));

        if (path == "run-build")
        {
            Assert.ThrowsAny<IOException>(() => InProcessAgreementRunner.RunBuild(work, build, RepoPaths.Root));
        }
        else
        {
            var runner = new InProcessAgreementRunner();
            Assert.True(runner.Run(Request(work, "node-interp")).Ran, "node-interp did not run");
            var result = runner.Run(Request(work, build));
            Assert.False(result.Ran, $"{build} ran although its records cannot be put in place");
            Assert.StartsWith($"the files of node-interp cannot be copied to {build}: ", result.Reason, StringComparison.Ordinal);
        }

        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
        Assert.True(Directory.Exists(Path.Combine(folder, FlatAccel30 + ".records")), $"{path}: the folder in the way is gone");
    }

    /// <summary>Every file of <paramref name="folder"/> by name, in ordinal order, with its bytes.</summary>
    private static SortedDictionary<string, byte[]> Files(string folder)
    {
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(folder))
        {
            files.Add(Path.GetFileName(file), File.ReadAllBytes(file));
        }

        return files;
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
        var (exit, stdout, stderr) = SimcoreCli.RunInProcess(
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
