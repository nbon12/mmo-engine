using System.Buffers.Binary;
using System.Globalization;
using System.IO.Hashing;
using System.Text.Json.Nodes;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Tests.Cli;

/// <summary>
/// <c>simcore agreement compare</c> on a vehicle work directory (US2 scenarios 3 and 4, the US2 Independent Test,
/// SC-004; specs/016-vehicle-physics-selection/contracts/vehicles-cli.md#changed-015-commands,
/// #vehicle-work-directory and #manifest-version-2, contracts/vehicle-formats.md#step-record-version-2). A build
/// whose layout 2 records differ from the server's at one step is Diverged, the report naming the stream, the
/// first divergent step, the build and every differing state field with both values in exact bit form; a build
/// whose windowed runs (<c>&lt;build&gt;/&lt;stream&gt;.windows</c>) differ from the server's after a restart is
/// Diverged by <c>ResetDiverged</c>, naming the build, the stream, the restart step and the first differing step;
/// and <c>--compare v1-part</c> compares only the version 1 part of each state and its <c>v1PartHash</c>.
/// </summary>
/// <remarks>
/// <para>
/// Each test prepares its own work directory with <c>simcore agreement prepare --engine fixture --modes aot
/// --seeds 1</c> in a unique <see cref="TempDirectories"/> directory, reading the committed
/// <c>simcore/vehicles/</c> streams, content, configuration and selection configuration read-only, so the tests are
/// parallel-safe and rerun-safe. The <c>--engine</c> commands, and <c>agreement compare</c> on a version 2 work
/// directory, read the engine's pin file and identity inputs from the repository in their working directory
/// (plan.md, the T044 decision), so every command runs in process with <see cref="RepoPaths.Root"/> as the
/// repository it reads (<see cref="SimcoreCli.RunInProcess(string[])"/>, tasks.md T134), which it only reads: every path it is given is absolute, and it writes only under the temporary directory. With <c>--modes aot</c> the required builds are <c>node-aot</c> and
/// <c>chromium-worker-aot</c>; each stands in for a WebAssembly build as a folder holding a copy of every file of
/// <c>server/</c> (records, windows and table results), with the files a test replaces. A perturbed build's records
/// are <c>StreamRunner.Run(stream, collision, fixture factory, perturbStep)</c>, and a reset fault's window is
/// <c>StreamRunner.RunWindow(…, perturbStep)</c> from the server's committed state at the restart step with its
/// events cleared, exactly as the <c>browser-perturb-step-15</c> and <c>browser-hidden-accumulator</c> faults act
/// in the browser runners (contracts/engine-adapter.md#browser-hosts).
/// </para>
/// <para>
/// The <c>ResetDiverged</c> report line is <c>RESET DIVERGED stream &lt;stream&gt;, build &lt;build&gt;, restart
/// step &lt;r&gt;, first differing step &lt;s&gt;</c>, in the shape of 015's <c>DIVERGED stream …, build …, first
/// divergent step …</c> line. Output is split on <c>\n</c>; one trailing line break ends the last line.
/// </para>
/// </remarks>
public sealed class AgreementCompareVehicleTests
{
    private const string FlatAccel30 = "flat-accel-30hz";
    private const string CharactersAndVehicles = "characters-and-vehicles";

    /// <summary>The generated stream of seed 1, which <c>agreement prepare --seeds 1</c> writes (contracts/vehicles-cli.md#vehicle-work-directory).</summary>
    private const string GeneratedSeed1 = "vseed-001";
    private const string NodeAot = "node-aot";
    private const string ChromiumWorkerAot = "chromium-worker-aot";

    /// <summary>The perturbation's step and field (contracts/vehicles-cli.md#manifest-version-2, <c>perturbation</c>).</summary>
    private const uint PerturbedStep = 15;

    private const string VehiclePositionX = "vehicles[0].position.x";

    /// <summary>The window of <c>flat-accel-30hz</c> (15 steps at 30 Hz) restarted at step 15, and the step a reset fault perturbs in it.</summary>
    private const uint RestartStep = 15;

    private const uint FirstDifferingStep = 16;

    private const int Layout2 = 2;

    /// <summary><c>vehicles[0].position.x</c>'s offset after the version 1 part: the <c>u16 vehicleCount</c>, then the record's <c>u32 id</c>.</summary>
    private const int VehiclePositionXAfterV1Part = 2 + 4;

    /// <summary><c>vehicles[0].linearVelocity.x</c>'s offset after the version 1 part.</summary>
    private const int VehicleLinearVelocityXAfterV1Part = 2 + 32;

    /// <summary><c>characters[0].position.x</c>'s offset in the record (after its <c>u32 id</c>).</summary>
    private const int CharacterPositionXInRecord = 4;

    private const string ManifestFile = "manifest.json";

    /// <summary>Rows of <see cref="CompareV1PartComparesOnlyTheVersion1PartAndItsHash"/>.</summary>
    public static TheoryData<string> V1PartCases => ["vehicle-only", "character"];

    /// <summary>
    /// US2 scenario 3, the US2 Independent Test and SC-004, and, with the <c>vseed-001</c> row, US2 scenario 2 ("Given
    /// generated vehicle streams from 50 fixed seeds [...] When the agreement suite runs, Then every step's record is
    /// compared across the builds in the same way"): Given a version 2 work directory prepared with <c>agreement prepare
    /// --engine fixture --modes aot --seeds 1</c>, whose <c>node-aot</c> build holds, for the row's stream (the named
    /// <c>flat-accel-30hz</c>, or the generated <c>vseed-001</c> that prepare wrote to <c>streams/vseed-001.mmrs</c>), the
    /// records of <c>StreamRunner.Run(stream, collision, fixture factory, perturbStep: 15)</c> and is otherwise equal to the
    /// server, and whose <c>chromium-worker-aot</c> build equals the server, When <c>simcore agreement compare</c> runs, Then
    /// it exits 1; <c>node-aot</c>'s line says it diverged in 1 of the streams, first the row's stream at step 15, and
    /// <c>chromium-worker-aot</c>'s says it matched every stream and step; the report printed is exactly
    /// <c>DivergenceReport.CompareBuild(…, recordLayout 2)</c>'s for those records: the header
    /// <c>DIVERGED stream &lt;stream&gt;, build node-aot, first divergent step 15</c>, the hash line with both
    /// records' hashes, <c>  1 field differs</c> and
    /// <c>  vehicles[0].position.x  server 0x&lt;bits&gt; &lt;value&gt;  node-aot 0x&lt;bits one ulp up&gt; &lt;value&gt;</c>,
    /// both values in exact bit form and as round-trip decimals, the build's bits <c>MathF.BitIncrement</c> of the
    /// server's; the last line is <c>agreement: diverged</c>; every record of the build before step 15 equals the server's
    /// byte for byte; and <c>report/agreement.json</c> lists <c>node-aot</c> as Diverged with one diverged stream, the row's
    /// stream at step 15 with one differing field, and <c>report/divergences/node-aot/&lt;stream&gt;.txt</c> holds the
    /// report. So the generated streams' build records are read and compared as the named streams' are, not only counted.
    /// </summary>
    [Theory]
    [InlineData(FlatAccel30)]
    [InlineData(GeneratedSeed1)]
    public void PerturbedRecordsExitOneNamingStep15AndThePositionField(string stream)
    {
        using var work = PrepareAot();
        var (streamCount, stepTotal) = Totals(work);
        Assert.True(File.Exists(work.Combine("streams", stream + ".mmrs")), $"prepare wrote no streams/{stream}.mmrs");
        var perturbed = PerturbedRecords(work, stream, PerturbedStep);
        WriteBuild(work, NodeAot, records: new() { [stream] = perturbed });
        WriteBuild(work, ChromiumWorkerAot);

        var server = Records(File.ReadAllBytes(work.Combine("server", stream + ".records")), "server/" + stream);
        var build = Records(perturbed, "node-aot/" + stream);
        var at = server.FindIndex(record => record.Step == PerturbedStep);
        Assert.True(at > 0, $"server/{stream}.records has no step {PerturbedStep} after its first");
        for (var i = 0; i < at; i++)
        {
            Assert.True(server[i].Bytes.AsSpan().SequenceEqual(build[i].Bytes), $"node-aot's step {server[i].Step} of {stream} differs from the server's, before step {PerturbedStep}");
        }

        var serverBits = Bits(server[at].State, VehicleOffset(server[at].State, VehiclePositionXAfterV1Part));
        var buildBits = Bits(build[at].State, VehicleOffset(build[at].State, VehiclePositionXAfterV1Part));
        var oneUlpUp = BitConverter.SingleToUInt32Bits(MathF.BitIncrement(BitConverter.UInt32BitsToSingle(serverBits)));
        Assert.True(buildBits == oneUlpUp, $"the perturbed {VehiclePositionX} of {stream} is 0x{buildBits:X8}, not 0x{oneUlpUp:X8}, one ulp up from the server's 0x{serverBits:X8}");
        var report = ExpectedReport(work, NodeAot, stream);

        var (exit, stdout, stderr) = SimcoreCli.RunInProcess("agreement", "compare", "--work", work.Path);

        Assert.True(exit == 1, $"simcore agreement compare exited {exit}, expected 1; stdout: {stdout}; stderr: {stderr}");
        var lines = Lines(stdout);
        Assert.True(lines.Length == 2 + report.Length + 1, $"compare printed {lines.Length} lines, not the 2 build lines, the {report.Length}-line report and the outcome: {stdout}");
        Assert.StartsWith($"{NodeAot}: diverged in 1 of {streamCount} streams; first: {stream} at step {PerturbedStep}", lines[0], StringComparison.Ordinal);
        Assert.StartsWith($"{ChromiumWorkerAot}: match, {streamCount} streams, {stepTotal} steps", lines[1], StringComparison.Ordinal);
        Assert.Equal(report, lines[2..^1]);
        Assert.Equal("agreement: diverged", lines[^1]);

        Assert.Equal(
            [
                $"DIVERGED stream {stream}, build {NodeAot}, first divergent step {PerturbedStep}",
                $"  hash  server {X16(server[at].Hash)}  {NodeAot} {X16(build[at].Hash)}",
                "  1 field differs",
                FieldLine(VehiclePositionX, serverBits, NodeAot, buildBits),
            ],
            report);

        var reportFile = work.Combine("report", "divergences", NodeAot, stream + ".txt");
        Assert.True(File.Exists(reportFile), $"{reportFile} was not written");
        Assert.Equal(report, Lines(File.ReadAllText(reportFile)));
        var nodeAot = BuildEntry(ReadJson(work.Combine("report", "agreement.json")), NodeAot);
        Assert.Equal("Diverged", Text(nodeAot, "status", NodeAot));
        var diverged = Entries(nodeAot, "diverged", NodeAot);
        var first = Assert.Single(diverged);
        Assert.Equal(stream, Text(first, "stream", "node-aot diverged[0]"));
        Assert.Equal((long)PerturbedStep, Number(first, "step", "node-aot diverged[0]"));
        Assert.Equal(1L, Number(first, "differingFields", "node-aot diverged[0]"));
        Assert.Equal($"report/divergences/{NodeAot}/{stream}.txt", Text(first, "report", "node-aot diverged[0]"));
    }

    /// <summary>
    /// US2 scenario 3 ("each state field that differs, with both builds' values in exact bit form"): Given a version 2
    /// work directory whose <c>node-aot</c> record of <c>flat-accel-30hz</c> at step 20 has two fields changed,
    /// <c>vehicles[0].position.x</c> and <c>vehicles[0].linearVelocity.x</c>, each one ulp up, with both hashes
    /// recomputed over the changed state (so it is a whole, self-consistent record), and every other record and file
    /// equal to the server's, When <c>agreement compare</c> runs, Then it exits 1 and prints, after the build lines,
    /// exactly <c>DIVERGED stream flat-accel-30hz, build node-aot, first divergent step 20</c>, the hash line with
    /// the server's and the changed record's hashes, <c>  2 fields differ</c>, then both fields in layout order, each
    /// <c>  &lt;path&gt;  server 0x&lt;bits&gt; &lt;value&gt;  node-aot 0x&lt;bits&gt; &lt;value&gt;</c>, then
    /// <c>agreement: diverged</c>.
    /// </summary>
    [Fact]
    public void EveryDifferingFieldIsListedInBitForm()
    {
        const uint Step = 20;
        using var work = PrepareAot();
        var serverFile = File.ReadAllBytes(work.Combine("server", FlatAccel30 + ".records"));
        var server = Records(serverFile, "server/" + FlatAccel30);
        var at = server.FindIndex(record => record.Step == Step);
        Assert.True(at >= 0, $"server/{FlatAccel30}.records has no step {Step}");
        var state = (byte[])server[at].State.Clone();
        var positionOffset = VehicleOffset(state, VehiclePositionXAfterV1Part);
        var velocityOffset = VehicleOffset(state, VehicleLinearVelocityXAfterV1Part);
        var serverPosition = Bits(state, positionOffset);
        var serverVelocity = Bits(state, velocityOffset);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(positionOffset), serverPosition + 1u);
        BinaryPrimitives.WriteUInt32LittleEndian(state.AsSpan(velocityOffset), serverVelocity + 1u);
        var changed = Record(Step, state);
        var buildHash = XxHash64.HashToUInt64(state, 0);
        WriteBuild(work, NodeAot, records: new() { [FlatAccel30] = Replaced(serverFile, server, at, changed) });
        WriteBuild(work, ChromiumWorkerAot);

        var (exit, stdout, stderr) = SimcoreCli.RunInProcess("agreement", "compare", "--work", work.Path);

        Assert.True(exit == 1, $"simcore agreement compare exited {exit}, expected 1; stdout: {stdout}; stderr: {stderr}");
        string[] expected =
        [
            $"DIVERGED stream {FlatAccel30}, build {NodeAot}, first divergent step {Step}",
            $"  hash  server {X16(server[at].Hash)}  {NodeAot} {X16(buildHash)}",
            "  2 fields differ",
            FieldLine(VehiclePositionX, serverPosition, NodeAot, serverPosition + 1u),
            FieldLine("vehicles[0].linearVelocity.x", serverVelocity, NodeAot, serverVelocity + 1u),
        ];
        var lines = Lines(stdout);
        Assert.Equal([.. expected, "agreement: diverged"], lines[2..]);
        Assert.Equal(expected, ExpectedReport(work, NodeAot, FlatAccel30));
    }

    /// <summary>
    /// US2 scenario 4: Given a version 2 work directory whose <c>node-aot</c> records all equal the server's, but whose
    /// <c>node-aot/flat-accel-30hz.windows</c> holds, for the window restarted at step 15, the records of
    /// <c>StreamRunner.RunWindow(flat-accel-30hz, collision, fixture factory, the server's state at step 15 with its
    /// events cleared, 15, the window's count, perturbStep: 16)</c> (so that window differs from the server's from step
    /// 16 on, as the <c>browser-hidden-accumulator</c> fault makes it) and every other window the server's, and whose
    /// <c>chromium-worker-aot</c> build equals the server, When <c>agreement compare</c> runs, Then it exits 1;
    /// <c>node-aot</c>'s line says it diverged and <c>chromium-worker-aot</c>'s that it matched; stdout holds exactly
    /// one reset line, <c>RESET DIVERGED stream flat-accel-30hz, build node-aot, restart step 15, first differing step
    /// 16</c>, naming the build, the stream, the restart step and the first differing step, and no <c>DIVERGED</c>
    /// record report, since every record matched; the last line is <c>agreement: diverged</c>; and
    /// <c>report/agreement.json</c> lists <c>node-aot</c> as Diverged with no diverged record stream.
    /// </summary>
    [Fact]
    public void WindowsThatDifferAfterARestartAreResetDiverged()
    {
        using var work = PrepareAot();
        var serverWindowsFile = File.ReadAllBytes(work.Combine("server", FlatAccel30 + ".windows"));
        var windows = Windows(serverWindowsFile, "server/" + FlatAccel30 + ".windows");
        var index = windows.FindIndex(window => window.StartStep == RestartStep);
        Assert.True(index >= 0, $"server/{FlatAccel30}.windows has no window restarted at step {RestartStep}");
        var serverRecords = Records(File.ReadAllBytes(work.Combine("server", FlatAccel30 + ".records")), "server/" + FlatAccel30);
        var restart = serverRecords.Single(record => record.Step == RestartStep);
        var window = windows[index];

        var (streamBytes, collision) = StreamAndCollision(work, FlatAccel30);
        var faulted = StreamRunner.RunWindow(
            streamBytes,
            collision,
            FixtureFactory(),
            StateSerializer.ClearEvents(restart.State, 2),
            RestartStep,
            window.Records.Count,
            perturbStep: (int)FirstDifferingStep);
        var faultedRecords = Records(faulted, "the faulted window");
        Assert.Equal(window.Records.Count, faultedRecords.Count);
        Assert.Equal(FirstDifferingStep, faultedRecords[0].Step);
        Assert.False(
            faultedRecords[0].Bytes.AsSpan().SequenceEqual(window.Records[0].Bytes),
            $"the window restarted at step {RestartStep} still equals the server's at step {FirstDifferingStep}");
        windows[index] = new Window(RestartStep, faultedRecords);
        WriteBuild(work, NodeAot, windows: new() { [FlatAccel30] = WindowsBytes(windows) });
        WriteBuild(work, ChromiumWorkerAot);
        var streamCount = Totals(work).Streams;

        var (exit, stdout, stderr) = SimcoreCli.RunInProcess("agreement", "compare", "--work", work.Path);

        Assert.True(exit == 1, $"simcore agreement compare exited {exit}, expected 1; stdout: {stdout}; stderr: {stderr}");
        var lines = Lines(stdout);
        Assert.StartsWith($"{NodeAot}: diverged", lines[0], StringComparison.Ordinal);
        Assert.StartsWith($"{ChromiumWorkerAot}: match, {streamCount} streams", lines[1], StringComparison.Ordinal);
        var reset = Assert.Single(lines, line => line.StartsWith("RESET DIVERGED ", StringComparison.Ordinal));
        Assert.Equal(
            $"RESET DIVERGED stream {FlatAccel30}, build {NodeAot}, restart step {RestartStep}, first differing step {FirstDifferingStep}",
            reset);
        Assert.DoesNotContain(lines, line => line.StartsWith("DIVERGED ", StringComparison.Ordinal));
        Assert.Equal("agreement: diverged", lines[^1]);

        var nodeAot = BuildEntry(ReadJson(work.Combine("report", "agreement.json")), NodeAot);
        Assert.Equal("Diverged", Text(nodeAot, "status", NodeAot));
        Assert.Empty(Entries(nodeAot, "diverged", NodeAot));
    }

    /// <summary>
    /// Rows of <see cref="EachMalformedBuildWindowsFileIsResetDivergedAtItsWindow"/>: how <c>node-aot</c>'s
    /// <c>flat-accel-30hz.windows</c> differs from the server's.
    /// </summary>
    public static TheoryData<string> MalformedBuildWindows => ["missing", "error-file", "last-window-missing", "last-window-longer", "extra-window"];

    /// <summary>
    /// US2 scenario 4 (a browser restart that does not equal the server is <c>ResetDiverged</c>; a malformed windows file is
    /// never a match; tasks.md T134): Given a version 2 work directory whose <c>node-aot</c> build equals the server except
    /// for its <c>flat-accel-30hz.windows</c>, which is the row's: missing; present beside its error file; the server's
    /// without its last window; the server's with one more record in its last window, a copy of its last record; or the
    /// server's with its last window repeated; and whose <c>chromium-worker-aot</c> equals the server, When <c>agreement
    /// compare</c> runs, Then it exits 1 and its one reset line is exactly <c>RESET DIVERGED stream flat-accel-30hz, build
    /// node-aot, restart step &lt;r&gt;, first differing step &lt;s&gt;</c>: for a missing file or one beside its error file,
    /// the first window's start and first record's step; for a missing last window, the last window's start and its first
    /// record's step; for a longer last window, its start and the step after its last record; and for a repeated window,
    /// the repeat's start and the step after it.
    /// </summary>
    [Theory]
    [MemberData(nameof(MalformedBuildWindows))]
    public void EachMalformedBuildWindowsFileIsResetDivergedAtItsWindow(string row)
    {
        using var work = PrepareAot();
        var serverWindowsFile = File.ReadAllBytes(work.Combine("server", FlatAccel30 + ".windows"));
        var server = Windows(serverWindowsFile, "server/" + FlatAccel30 + ".windows");
        var first = server[0];
        var last = server[^1];
        var lastBytes = WindowBytes(last.StartStep, last.Records.Select(r => r.Bytes).ToList());
        var withoutLast = serverWindowsFile.AsSpan(0, serverWindowsFile.Length - lastBytes.Length).ToArray();
        Assert.Equal(lastBytes, serverWindowsFile.AsSpan(withoutLast.Length).ToArray());
        (byte[]? Windows, uint RestartStep, uint FirstDiffering) expected = row switch
        {
            "missing" or "error-file" => (null, first.StartStep, first.Records[0].Step),
            "last-window-missing" => (withoutLast, last.StartStep, last.Records[0].Step),
            "last-window-longer" => (
                [.. withoutLast, .. WindowBytes(last.StartStep, [.. last.Records.Select(r => r.Bytes), last.Records[^1].Bytes])],
                last.StartStep,
                last.Records[^1].Step + 1u),
            "extra-window" => ([.. serverWindowsFile, .. lastBytes], last.StartStep, last.StartStep + 1u),
            _ => throw new ArgumentOutOfRangeException(nameof(row), row, "Unknown row."),
        };
        if (expected.Windows is { } windows)
        {
            WriteBuild(work, NodeAot, windows: new() { [FlatAccel30] = windows });
        }
        else
        {
            WriteBuild(work, NodeAot);
            var built = work.Combine(NodeAot, FlatAccel30 + ".windows");
            if (row == "missing")
            {
                File.Delete(built);
            }
            else
            {
                File.WriteAllText(work.Combine(NodeAot, FlatAccel30 + ".windows.error.txt"), "the runner stopped\n");
            }
        }

        WriteBuild(work, ChromiumWorkerAot);

        var (exit, stdout, stderr) = SimcoreCli.RunInProcess("agreement", "compare", "--work", work.Path);

        Assert.True(exit == 1, $"{row}: simcore agreement compare exited {exit}, expected 1; stdout: {stdout}; stderr: {stderr}");
        var reset = Assert.Single(Lines(stdout), line => line.StartsWith("RESET DIVERGED ", StringComparison.Ordinal));
        Assert.Equal(
            $"RESET DIVERGED stream {FlatAccel30}, build {NodeAot}, restart step {expected.RestartStep}, first differing step {expected.FirstDiffering}",
            reset);
    }

    /// <summary>One window's bytes: <c>u32 startStep | u32 recordCount | records</c>.</summary>
    private static byte[] WindowBytes(uint startStep, IReadOnlyList<byte[]> records)
    {
        var bytes = new byte[8 + records.Sum(r => r.Length)];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, startStep);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), (uint)records.Count);
        var offset = 8;
        foreach (var record in records)
        {
            record.CopyTo(bytes, offset);
            offset += record.Length;
        }

        return bytes;
    }

    /// <summary>
    /// US2 scenario 4 and contracts/vehicles-cli.md#changed-015-commands (<c>agreement compare</c>: a window that differs
    /// after its restart, or bytes after its last whole window): Given a version 2 work directory whose <c>node-aot</c>
    /// build equals the server except that its <c>flat-accel-30hz.windows</c> is the server's with the row's 1, 4 or 7
    /// stray bytes appended (too few for another window's 8-byte head), and whose <c>chromium-worker-aot</c> build equals
    /// the server, When <c>agreement compare</c> runs, Then it exits 1, <c>node-aot</c>'s line says it diverged and
    /// <c>chromium-worker-aot</c>'s that it matched, stdout holds exactly one reset line, <c>RESET DIVERGED stream
    /// flat-accel-30hz, build node-aot, restart step &lt;the last window's start&gt;, first differing step &lt;the step after
    /// its last record&gt;</c>, and no <c>DIVERGED</c> record report, the last line is <c>agreement: diverged</c>, and
    /// <c>report/agreement.json</c> lists <c>node-aot</c> as Diverged with no diverged record stream and one
    /// <c>resetDiverged[]</c> entry naming that stream and those two steps. A malformed windows file is never a match.
    /// </summary>
    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(7)]
    public void StrayBytesAfterTheLastWholeWindowAreResetDiverged(int strayBytes)
    {
        using var work = PrepareAot();
        var serverWindowsFile = File.ReadAllBytes(work.Combine("server", FlatAccel30 + ".windows"));
        var last = Windows(serverWindowsFile, "server/" + FlatAccel30 + ".windows")[^1];
        var firstDiffering = last.Records[^1].Step + 1u;
        var stray = Enumerable.Range(1, strayBytes).Select(b => (byte)b);
        WriteBuild(work, NodeAot, windows: new() { [FlatAccel30] = [.. serverWindowsFile, .. stray] });
        WriteBuild(work, ChromiumWorkerAot);
        var streamCount = Totals(work).Streams;

        var (exit, stdout, stderr) = SimcoreCli.RunInProcess("agreement", "compare", "--work", work.Path);

        var label = $"{strayBytes} stray bytes";
        Assert.True(exit == 1, $"{label}: simcore agreement compare exited {exit}, expected 1; stdout: {stdout}; stderr: {stderr}");
        var lines = Lines(stdout);
        Assert.StartsWith($"{NodeAot}: diverged", lines[0], StringComparison.Ordinal);
        Assert.StartsWith($"{ChromiumWorkerAot}: match, {streamCount} streams", lines[1], StringComparison.Ordinal);
        var reset = Assert.Single(lines, line => line.StartsWith("RESET DIVERGED ", StringComparison.Ordinal));
        Assert.Equal(
            $"RESET DIVERGED stream {FlatAccel30}, build {NodeAot}, restart step {last.StartStep}, first differing step {firstDiffering}",
            reset);
        Assert.DoesNotContain(lines, line => line.StartsWith("DIVERGED ", StringComparison.Ordinal));
        Assert.Equal("agreement: diverged", lines[^1]);

        var nodeAot = BuildEntry(ReadJson(work.Combine("report", "agreement.json")), NodeAot);
        Assert.Equal("Diverged", Text(nodeAot, "status", NodeAot));
        Assert.Empty(Entries(nodeAot, "diverged", NodeAot));
        var entry = Assert.Single(Entries(nodeAot, "resetDiverged", NodeAot));
        Assert.Equal(FlatAccel30, Text(entry, "stream", "resetDiverged[0]"));
        Assert.Equal((long)last.StartStep, Number(entry, "restartStep", "resetDiverged[0]"));
        Assert.Equal((long)firstDiffering, Number(entry, "firstDifferingStep", "resetDiverged[0]"));
    }

    /// <summary>
    /// contracts/vehicles-cli.md#changed-015-commands (<c>--compare v1-part</c>, the NonExact gate, FR-029): Given a
    /// version 2 work directory whose <c>chromium-worker-aot</c> build equals the server and whose <c>node-aot</c>
    /// build differs only in its <c>characters-and-vehicles</c> records, (<c>vehicle-only</c>) at step 20 in
    /// <c>vehicles[0].position.x</c> alone, one ulp up, with the full hash recomputed and the version 1 part and its
    /// hash unchanged, When <c>agreement compare --compare v1-part</c> runs, Then it exits 0 with
    /// <c>agreement: match</c> and no <c>DIVERGED</c> line, while plain <c>agreement compare</c> (full) on the same
    /// directory exits 1 naming step 20 and <c>vehicles[0].position.x</c>; or (<c>character</c>) at step 10 in
    /// <c>vehicles[0].position.x</c> and at step 20 in <c>characters[0].position.x</c>, each one ulp up with both
    /// hashes recomputed, When <c>agreement compare --compare v1-part</c> runs, Then it exits 1, the report's header
    /// is <c>DIVERGED stream characters-and-vehicles, build node-aot, first divergent step 20</c> (step 10's vehicle
    /// difference is not compared), it lists <c>characters[0].position.x</c> with both values in exact bit form and
    /// no <c>vehicles[…]</c> field, and the last line is <c>agreement: diverged</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(V1PartCases))]
    public void CompareV1PartComparesOnlyTheVersion1PartAndItsHash(string caseName)
    {
        const uint VehicleStep = 10;
        const uint CharacterStep = 20;
        using var work = PrepareAot();
        var serverFile = File.ReadAllBytes(work.Combine("server", CharactersAndVehicles + ".records"));
        var server = Records(serverFile, "server/" + CharactersAndVehicles);
        var characterOffset = TestStates.CharacterOffset(0) + CharacterPositionXInRecord;
        var characterAt = server.FindIndex(record => record.Step == CharacterStep);
        Assert.True(characterAt >= 0, $"server/{CharactersAndVehicles}.records has no step {CharacterStep}");
        var serverCharacterBits = Bits(server[characterAt].State, characterOffset);

        byte[] records;
        switch (caseName)
        {
            case "vehicle-only":
                records = Replaced(serverFile, server, characterAt, Record(CharacterStep, BumpVehiclePositionX(server[characterAt].State)));
                break;
            case "character":
                var vehicleAt = server.FindIndex(record => record.Step == VehicleStep);
                Assert.True(vehicleAt >= 0, $"server/{CharactersAndVehicles}.records has no step {VehicleStep}");
                var characterState = (byte[])server[characterAt].State.Clone();
                BinaryPrimitives.WriteUInt32LittleEndian(characterState.AsSpan(characterOffset), serverCharacterBits + 1u);
                records = Replaced(serverFile, server, vehicleAt, Record(VehicleStep, BumpVehiclePositionX(server[vehicleAt].State)));
                records = Replaced(records, Records(records, "the edited records"), characterAt, Record(CharacterStep, characterState));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown row.");
        }

        WriteBuild(work, NodeAot, records: new() { [CharactersAndVehicles] = records });
        WriteBuild(work, ChromiumWorkerAot);

        var (exit, stdout, stderr) = SimcoreCli.RunInProcess("agreement", "compare", "--work", work.Path, "--compare", "v1-part");

        var lines = Lines(stdout);
        if (caseName == "vehicle-only")
        {
            Assert.True(exit == 0, $"{caseName}: agreement compare --compare v1-part exited {exit}, expected 0; stdout: {stdout}; stderr: {stderr}");
            Assert.DoesNotContain(lines, line => line.StartsWith("DIVERGED ", StringComparison.Ordinal));
            Assert.Equal("agreement: match", lines[^1]);

            var (fullExit, fullStdout, fullStderr) = SimcoreCli.RunInProcess("agreement", "compare", "--work", work.Path);

            Assert.True(fullExit == 1, $"{caseName}: agreement compare (full) exited {fullExit}, expected 1; stdout: {fullStdout}; stderr: {fullStderr}");
            var fullLines = Lines(fullStdout);
            Assert.Contains($"DIVERGED stream {CharactersAndVehicles}, build {NodeAot}, first divergent step {CharacterStep}", fullLines);
            Assert.Contains(fullLines, line => line.StartsWith($"  {VehiclePositionX}  server 0x", StringComparison.Ordinal));
            return;
        }

        Assert.True(exit == 1, $"{caseName}: agreement compare --compare v1-part exited {exit}, expected 1; stdout: {stdout}; stderr: {stderr}");
        Assert.Contains($"DIVERGED stream {CharactersAndVehicles}, build {NodeAot}, first divergent step {CharacterStep}", lines);
        Assert.Contains(FieldLine("characters[0].position.x", serverCharacterBits, NodeAot, serverCharacterBits + 1u), lines);
        Assert.DoesNotContain(lines, line => line.Contains("vehicles[", StringComparison.Ordinal));
        Assert.Equal("agreement: diverged", lines[^1]);
    }

    /// <summary>
    /// Runs <c>simcore agreement prepare --engine fixture --modes aot --seeds 1</c> into the <c>work</c> folder of a
    /// unique temp directory, with <c>--streams</c>, <c>--content</c>, <c>--config</c> and <c>--selection-config</c>
    /// on the committed <c>simcore/vehicles/</c> files, asserts it exits 0, and returns the work directory.
    /// </summary>
    private static PreparedWork PrepareAot()
    {
        var root = TempDirectories.Create("agreement-compare-vehicles");
        try
        {
            var work = root.Combine("work");
            var (exit, stdout, stderr) = SimcoreCli.RunInProcess(
                "agreement", "prepare",
                "--engine", EngineCatalog.Fixture,
                "--modes", "aot",
                "--seeds", "1",
                "--work", work,
                "--streams", RepoPaths.Combine("simcore", "vehicles", "streams", "fixture"),
                "--content", RepoPaths.Combine("simcore", "vehicles", "content"),
                "--config", RepoPaths.Combine("simcore", "vehicles", "config", "default.json"),
                "--selection-config", RepoPaths.Combine("simcore", "vehicles", "selection.json"));
            Assert.True(exit == 0, $"simcore agreement prepare --engine fixture --modes aot exited {exit}, expected 0; stdout: {stdout}; stderr: {stderr}");
            return new PreparedWork(root, work);
        }
        catch
        {
            root.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Writes <c>&lt;work&gt;/&lt;build&gt;/</c> as a build equal to the server: a copy of every file of
    /// <c>server/</c>, except that <c>&lt;stream&gt;.records</c> of each stream in <paramref name="records"/> and
    /// <c>&lt;stream&gt;.windows</c> of each stream in <paramref name="windows"/> get the bytes given.
    /// </summary>
    private static void WriteBuild(PreparedWork work, string build, Dictionary<string, byte[]>? records = null, Dictionary<string, byte[]>? windows = null)
    {
        var replaced = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        if (records is not null)
        {
            foreach (var (stream, bytes) in records)
            {
                replaced.Add(stream + ".records", bytes);
            }
        }

        if (windows is not null)
        {
            foreach (var (stream, bytes) in windows)
            {
                replaced.Add(stream + ".windows", bytes);
            }
        }

        var folder = Directory.CreateDirectory(work.Combine(build)).FullName;
        var files = Directory.GetFiles(work.Combine("server"));
        Array.Sort(files, StringComparer.Ordinal);
        foreach (var source in files)
        {
            var name = Path.GetFileName(source);
            var target = Path.Combine(folder, name);
            if (replaced.Remove(name, out var bytes))
            {
                File.WriteAllBytes(target, bytes);
            }
            else
            {
                File.Copy(source, target);
            }
        }

        Assert.True(replaced.Count == 0, $"server/ holds no {string.Join(", ", replaced.Keys)} for {build} to replace");
    }

    /// <summary><c>StreamRunner.Run</c> of the work directory's <paramref name="stream"/> with the fixture factory and <paramref name="perturbStep"/>.</summary>
    private static byte[] PerturbedRecords(PreparedWork work, string stream, uint perturbStep)
    {
        var (bytes, collision) = StreamAndCollision(work, stream);
        return StreamRunner.Run(bytes, collision, FixtureFactory(), checked((int)perturbStep));
    }

    /// <summary>The work directory's <c>streams/&lt;stream&gt;.mmrs</c> and the <c>collision/&lt;x16&gt;.mmcd</c> its header names.</summary>
    private static (byte[] Stream, byte[] Collision) StreamAndCollision(PreparedWork work, string stream)
    {
        var bytes = File.ReadAllBytes(work.Combine("streams", stream + ".mmrs"));
        var collisionPath = work.Combine("collision", X16(RecordedStream.Decode(bytes).CollisionChecksum) + ".mmcd");
        Assert.True(File.Exists(collisionPath), $"{stream} names collision data whose file {collisionPath} does not exist");
        return (bytes, File.ReadAllBytes(collisionPath));
    }

    /// <summary>The fixture engine's server factory, from the engine catalog with the committed pin file and no fault.</summary>
    private static IVehicleEngineFactory FixtureFactory() => EngineCatalog.Create(EngineCatalog.Fixture, RepoPaths.Root);

    /// <summary>
    /// The lines of <c>DivergenceReport.CompareBuild(stream, build, server, records, expected hashes, 2)</c> for
    /// <paramref name="build"/>'s records of <paramref name="stream"/>: the report the command must print and write.
    /// </summary>
    private static string[] ExpectedReport(PreparedWork work, string build, string stream)
    {
        var server = File.ReadAllBytes(work.Combine("server", stream + ".records"));
        var records = File.ReadAllBytes(work.Combine(build, stream + ".records"));
        var decoded = RecordedStream.Decode(File.ReadAllBytes(work.Combine("streams", stream + ".mmrs")));
        var expectedHashes = decoded.Steps.Select(step => step.ExpectedHash).ToArray();
        return Lines(DivergenceReport.CompareBuild(stream, build, server, records, expectedHashes, Layout2).Report);
    }

    /// <summary>The number of streams in the manifest and the sum of their <c>steps</c>.</summary>
    private static (int Streams, long Steps) Totals(PreparedWork work)
    {
        var entries = Entries(ReadJson(work.Combine(ManifestFile)), "streams", ManifestFile);
        return (entries.Length, entries.Sum(entry => Number(entry, "steps", "a manifest stream")));
    }

    /// <summary>A copy of <paramref name="state"/> with <c>vehicles[0].position.x</c>'s bits one more.</summary>
    private static byte[] BumpVehiclePositionX(byte[] state)
    {
        var copy = (byte[])state.Clone();
        var offset = VehicleOffset(copy, VehiclePositionXAfterV1Part);
        BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(offset), Bits(copy, offset) + 1u);
        return copy;
    }

    /// <summary>A whole layout 2 record of <paramref name="state"/> at <paramref name="step"/>, its hashes the XxHash64 (seed 0) of the state and of its version 1 part.</summary>
    private static byte[] Record(uint step, byte[] state)
    {
        var v1PartHash = XxHash64.HashToUInt64(state.AsSpan(0, StateSerializer.V1PartLength(state)), 0);
        var record = new byte[StepRecord.OverheadLengthV2 + state.Length];
        Assert.True(StepRecord.Write(step, state, XxHash64.HashToUInt64(state, 0), v1PartHash, record, out var written), $"step {step}'s record does not fit");
        Assert.Equal(record.Length, written);
        return record;
    }

    /// <summary>The records file <paramref name="file"/> (whose records are <paramref name="records"/>) with record <paramref name="index"/> replaced by <paramref name="record"/>.</summary>
    private static byte[] Replaced(byte[] file, List<RecordV2> records, int index, byte[] record)
    {
        var start = records.Take(index).Sum(r => r.Bytes.Length);
        return [.. file[..start], .. record, .. file[(start + records[index].Bytes.Length)..]];
    }

    /// <summary>The offset in a version 2 <paramref name="state"/> of the vehicle field <paramref name="afterV1Part"/> bytes after its version 1 part.</summary>
    private static int VehicleOffset(byte[] state, int afterV1Part) => StateSerializer.V1PartLength(state) + afterV1Part;

    private static uint Bits(byte[] state, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(offset));

    /// <summary>
    /// A divergence report's field line for a <c>f32</c> field: <c>  &lt;path&gt;  server 0x&lt;bits&gt; &lt;value&gt;  &lt;build&gt; 0x&lt;bits&gt; &lt;value&gt;</c>,
    /// the bits as <c>0x%08X</c> and the values in round-trip <c>"R"</c> form (015's contracts/state-serialization.md#divergence-report).
    /// </summary>
    private static string FieldLine(string path, uint serverBits, string build, uint buildBits) =>
        $"  {path}  server {Value(serverBits)}  {build} {Value(buildBits)}";

    private static string Value(uint bits) =>
        string.Create(CultureInfo.InvariantCulture, $"0x{bits:X8} {BitConverter.UInt32BitsToSingle(bits).ToString("R", CultureInfo.InvariantCulture)}");

    /// <summary>Every layout 2 record in <paramref name="records"/>, which must fill the bytes exactly.</summary>
    private static List<RecordV2> Records(byte[] records, string what)
    {
        var list = new List<RecordV2>();
        var offset = 0;
        while (offset < records.Length)
        {
            var whole = StepRecord.TryRead(records.AsSpan(offset), Layout2, out var step, out var state, out var hash, out _, out var length);
            Assert.True(whole, $"{what}: the bytes at {offset} are not a whole layout 2 record");
            list.Add(new RecordV2(step, state.ToArray(), hash, records.AsSpan(offset, length).ToArray()));
            offset += length;
        }

        return list;
    }

    /// <summary>
    /// The windows of a <c>.windows</c> file (contracts/engine-adapter.md#runners): per window in order,
    /// <c>u32 startStep | u32 recordCount | records (layout 2)</c>, filling the file exactly.
    /// </summary>
    private static List<Window> Windows(byte[] bytes, string what)
    {
        var windows = new List<Window>();
        var offset = 0;
        while (offset < bytes.Length)
        {
            Assert.True(bytes.Length - offset >= 8, $"{what}: {bytes.Length - offset} bytes at {offset} are too few for a window's start step and record count");
            var startStep = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));
            var count = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 4));
            offset += 8;
            var records = new List<RecordV2>();
            for (var i = 0u; i < count; i++)
            {
                var whole = StepRecord.TryRead(bytes.AsSpan(offset), Layout2, out var step, out var state, out var hash, out _, out var length);
                Assert.True(whole, $"{what}: the window restarted at {startStep} holds no whole record {i} at {offset}");
                records.Add(new RecordV2(step, state.ToArray(), hash, bytes.AsSpan(offset, length).ToArray()));
                offset += length;
            }

            windows.Add(new Window(startStep, records));
        }

        return windows;
    }

    /// <summary>The bytes of <paramref name="windows"/> as a <c>.windows</c> file.</summary>
    private static byte[] WindowsBytes(List<Window> windows)
    {
        var bytes = new List<byte>();
        var head = new byte[8];
        foreach (var window in windows)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(head, window.StartStep);
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(4), (uint)window.Records.Count);
            bytes.AddRange(head);
            foreach (var record in window.Records)
            {
                bytes.AddRange(record.Bytes);
            }
        }

        return [.. bytes];
    }

    private static string X16(ulong value) => value.ToString("x16", CultureInfo.InvariantCulture);

    /// <summary>The JSON object in the file at <paramref name="path"/>, which must exist.</summary>
    private static JsonObject ReadJson(string path)
    {
        Assert.True(File.Exists(path), $"{path} was not written");
        var node = JsonNode.Parse(File.ReadAllText(path));
        Assert.True(node is JsonObject, $"{path} does not hold a JSON object");
        return node!.AsObject();
    }

    private static JsonNode Member(JsonObject obj, string key, string label)
    {
        Assert.True(obj.TryGetPropertyValue(key, out var value) && value is not null, $"{label} has no non-null \"{key}\"");
        return value!;
    }

    private static string Text(JsonObject obj, string key, string label) => Member(obj, key, label).GetValue<string>();

    private static long Number(JsonObject obj, string key, string label) => Member(obj, key, label).GetValue<long>();

    /// <summary>The objects of the array <paramref name="key"/>.</summary>
    private static JsonObject[] Entries(JsonObject obj, string key, string label) =>
        [.. Member(obj, key, label).AsArray().Select(item => item!.AsObject())];

    /// <summary>The one entry of <c>agreement.json</c>'s <c>builds</c> for <paramref name="build"/>.</summary>
    private static JsonObject BuildEntry(JsonObject agreement, string build)
    {
        var matches = Entries(agreement, "builds", "agreement.json").Where(entry => Text(entry, "build", "a build") == build).ToArray();
        Assert.True(matches.Length == 1, $"agreement.json lists {matches.Length} entries for {build}, not 1");
        return matches[0];
    }

    /// <summary>The lines of <paramref name="text"/>, split on <c>\n</c>, without the empty string after a final newline.</summary>
    private static string[] Lines(string text)
    {
        if (text.Length == 0)
        {
            return [];
        }

        var lines = text.Split('\n');
        return text.EndsWith('\n') ? lines[..^1] : lines;
    }

    /// <summary>One layout 2 record: its step, its state, its full hash and its whole bytes.</summary>
    private sealed record RecordV2(uint Step, byte[] State, ulong Hash, byte[] Bytes);

    /// <summary>One window of a <c>.windows</c> file: the step it restarted at and its records.</summary>
    private sealed record Window(uint StartStep, List<RecordV2> Records);
}
