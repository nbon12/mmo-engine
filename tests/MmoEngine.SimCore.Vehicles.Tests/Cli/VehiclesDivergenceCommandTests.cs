using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Orchestration;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Cli;

/// <summary>
/// <c>simcore vehicles divergence --work &lt;dir&gt; [--require &lt;builds&gt;] [--selection-config
/// simcore/vehicles/selection.json] [--summary &lt;file&gt;]</c> (specs/016-vehicle-physics-selection/contracts/vehicles-cli.md,
/// <c>vehicles</c> commands; US5, FR-022, research R23; tasks.md T109): it measures the windowed errors of every required
/// build's <c>&lt;build&gt;/&lt;stream&gt;.windows</c> against the server's <c>server/&lt;stream&gt;.windows</c>, record by
/// record, and writes <c>report/divergence.json</c>; it exits 0 when every result is within the selection configuration's
/// bounds, 1 when one is beyond a bound, and 2 when it cannot run.
/// </summary>
/// <remarks>
/// <para>
/// The work directory (<see cref="VehiclesDivergenceWork"/>, prepared once and copied for each row) is the fixture's:
/// <c>agreement prepare --engine fixture --modes interp-prebuilt --seeds none</c> over a folder holding copies of the
/// committed <c>flat-accel-30hz.mmrs</c> and <c>flat-accel-60hz.mmrs</c>, so its manifest names those two streams, with
/// <c>windowSteps</c> 15 and 30, and the required builds <c>node-interp</c>, <c>node-interp-nojit</c> and
/// <c>chromium-worker</c>. <c>node-interp</c>'s <c>.records</c> and <c>.windows</c> are written in process by
/// <see cref="InProcessAgreementRunner.RunBuild"/>, whose windowed runs are <see cref="StreamRunner.RunWindow(ReadOnlySpan{byte}, ReadOnlySpan{byte}, IVehicleEngineFactory?, ReadOnlySpan{byte}, uint, int, int)"/>
/// from the server's state at each window's restart step, and copied to <c>node-interp-nojit</c>, as the in-process
/// runner copies a work directory's files to its later builds; the fixture is deterministic, so both builds'
/// <c>flat-accel-60hz.windows</c> are the server's. <c>flat-accel-30hz</c>'s windows then come from the committed
/// <c>known-offset</c> pair (<c>simcore/vehicles/fixtures/divergence/known-offset.{server,browser}.records</c>, written by
/// <c>DivergenceFixtures.Write</c>, tasks.md T107 and T111: a 30 Hz trajectory of steps 1 to 45 whose only difference is
/// one vehicle offset by 0.03 m in position and 0.5° in orientation at some of its steps): the server's
/// <c>server/flat-accel-30hz.windows</c> is the pair's server records cut into windows of the manifest's 15 steps (each
/// window <c>u32 startStep | u32 recordCount | records</c>, its start step the step before its first record,
/// contracts/vehicles-cli.md#vehicle-work-directory), <c>node-interp</c>'s is copied from the server's, and
/// <c>node-interp-nojit</c>'s is the pair's browser records cut the same way. Each build's and the server's
/// <c>flat-accel-30hz.records</c> are replaced by the pair file its windows came from, so every records and windows file of
/// a build agrees. <c>chromium-worker</c> has no folder, so its windows are missing. The command holds the server's
/// windows to the manifest's stream (they must tile its <c>steps</c> in windows of its <c>windowSteps</c>), so the
/// manifest's <c>flat-accel-30hz</c> entry is given <c>steps</c> 45, the pair's step count; nothing else of the manifest
/// changes.
/// </para>
/// <para>
/// The command reads the manifest (its <c>modes</c>, and each <c>streams[]</c> entry's <c>name</c> and
/// <c>windowSteps</c>) and the <c>.windows</c> files, never a stream or a <c>.records</c> file, which is what lets the pair
/// stand in for <c>flat-accel-30hz</c>'s windows. <c>--require</c> is read against the required builds of the manifest's
/// modes, as <c>agreement compare</c> reads it, and defaults to all of them. Every file it reads is checked before any is
/// measured, so a missing <c>.windows</c> file of the server or of a required build, or the server's windows when they
/// are not whole windows of the stream, exits 2 with nothing on stdout, no <c>report/divergence.json</c> (an earlier run's
/// is removed first, so each exit-2 row plants one), and one <c>vehicles divergence: </c> line on stderr naming the file
/// by its work-relative path (<c>&lt;build&gt;/&lt;stream&gt;.windows</c>, <c>/</c>-separated).
/// </para>
/// <para>
/// <c>report/divergence.json</c> holds <c>{ "divergence": [ … ] }</c>, each entry the selection report's
/// <c>divergence[]</c> entry (contracts/selection-report.md, the <c>divergence[]</c> field), which tasks.md T113 copies
/// into the report: <c>mode</c>, <c>build</c>, <c>stream</c>, <c>windowSteps</c>, then <c>position</c>,
/// <c>orientation</c> and <c>linearVelocity</c>, each <c>{ max, p99, step, vehicle }</c>, and <c>verdict</c>
/// (<c>WithinBounds</c> or <c>BeyondBounds</c>), members in that order; one entry per mode, required build and stream,
/// in mode order, then each mode's required builds in their order (contracts/vehicles-cli.md#build-names), then the
/// manifest's streams in its order. A quantity whose every error is exactly 0 has a <c>max</c> and <c>p99</c> of 0 and
/// a null <c>step</c> and <c>vehicle</c>, as the contract's example writes it; a beyond-bounds result names its stream
/// (<c>stream</c>) and the step, vehicle and value of the maximum that passed the bound. The bounds are the selection
/// configuration's <c>divergence.maxPositionErrorMetres</c> and <c>divergence.maxOrientationErrorDeg</c>; linear velocity
/// is reported and not bounded.
/// </para>
/// <para>
/// stdout is one line per result, in the report's order, <c>&lt;mode&gt; &lt;build&gt; &lt;stream&gt;: &lt;verdict&gt;,
/// position &lt;max&gt; (p99 &lt;p99&gt;, step &lt;s&gt;, vehicle &lt;v&gt;), orientation …, linearVelocity …</c> (the step and
/// vehicle left out of a quantity whose maximum is 0, numbers in invariant round-trip form), then
/// <c>vehicles divergence: &lt;n&gt; results, &lt;w&gt; within bounds, &lt;b&gt; beyond bounds</c>; <c>--summary</c> appends,
/// after what the file already holds, a <c>## Vehicle divergence</c> section with that total line and a table of one row
/// per result (contracts/vehicles-cli.md, the <c>vehicles divergence</c> row).
/// </para>
/// <para>
/// The command reads its default <c>--selection-config</c>, <c>simcore/vehicles/selection.json</c>, from the working
/// directory, so it runs in a fresh process whose working directory is <see cref="RepoPaths.Root"/>, which it only reads.
/// Committed files are opened read-only; everything else is in unique <see cref="TempDirectories"/> directories.
/// </para>
/// </remarks>
public sealed class VehiclesDivergenceCommandTests(VehiclesDivergenceWork work) : IClassFixture<VehiclesDivergenceWork>
{
    /// <summary>The stream whose windows come from the <c>known-offset</c> pair: a 30 Hz stream, as the pair is.</summary>
    internal const string PairStream = "flat-accel-30hz";

    /// <summary>The stream whose windows are the fixture's own on both builds.</summary>
    internal const string FixtureStream = "flat-accel-60hz";

    /// <summary>The build mode the work directory is prepared for.</summary>
    internal const string Mode = "interp-prebuilt";

    /// <summary>The build whose windows are the server's.</summary>
    internal const string ServerCopyBuild = "node-interp";

    /// <summary>The build whose <c>flat-accel-30hz</c> windows are the pair's browser records.</summary>
    internal const string OffsetBuild = "node-interp-nojit";

    /// <summary>The third required build of <c>interp-prebuilt</c>, which has no folder.</summary>
    internal const string MissingBuild = "chromium-worker";

    private const string Prefix = "vehicles divergence: ";

    private const string WithinBounds = "WithinBounds";

    private const string BeyondBounds = "BeyondBounds";

    /// <summary>The <c>known-offset</c> pair's position offset, m, and the tolerance US5 scenario 3 allows.</summary>
    private const double PositionOffset = 0.03;

    private const double PositionTolerance = 1e-4;

    /// <summary>The <c>known-offset</c> pair's orientation offset, degrees, and the tolerance US5 scenario 3 allows.</summary>
    private const double OrientationOffset = 0.5;

    private const double OrientationTolerance = 1e-3;

    /// <summary>What a <c>--summary</c> file holds before the run, which the appended section must keep.</summary>
    private const string SummaryBefore = "# Earlier summary\n\nAn earlier job step's section.\n";

    /// <summary>The <c>--summary</c> table's header and separator rows.</summary>
    private const string SummaryTableHead =
        "| Mode | Build | Stream | Window steps | Position max (m) | Orientation max (deg) | Linear velocity max (m/s) | Verdict |\n"
        + "| --- | --- | --- | --- | --- | --- | --- | --- |\n";

    /// <summary>The entry members of the selection report's <c>divergence[]</c>, in order.</summary>
    private static readonly string[] EntryMembers = ["mode", "build", "stream", "windowSteps", "position", "orientation", "linearVelocity", "verdict"];

    /// <summary>The members of each measured quantity, in order.</summary>
    private static readonly string[] QuantityMembers = ["max", "p99", "step", "vehicle"];

    /// <summary>
    /// The offset result's stdout line, read independently of the report: verdict, then position and orientation each with
    /// a maximum, p99, step and vehicle, then a linear velocity of exactly 0 with no step or vehicle.
    /// </summary>
    private static readonly Regex OffsetLine = new(
        $"^{Mode} {OffsetBuild} {PairStream}: (?<verdict>WithinBounds|BeyondBounds), "
        + @"position (?<pmax>\S+) \(p99 (?<pp99>[^,]+), step (?<pstep>\d+), vehicle (?<pvehicle>\d+)\), "
        + @"orientation (?<omax>\S+) \(p99 (?<op99>[^,]+), step (?<ostep>\d+), vehicle (?<ovehicle>\d+)\), "
        + "linearVelocity 0 \\(p99 0\\)$",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Rows of <see cref="DivergenceMeasuresEveryBuildsWindowsAgainstTheServer"/>: the bounds, <c>within-bounds</c> (the
    /// committed selection configuration, 0.05 m and 1°, by default), <c>position-beyond</c> (a copy with
    /// <c>maxPositionErrorMetres</c> 0.02, below the pair's 0.03 m) or <c>orientation-beyond</c> (a copy with
    /// <c>maxOrientationErrorDeg</c> 0.4, below the pair's 0.5°); and whether <c>--summary</c> names a file that already
    /// holds an earlier section.
    /// </summary>
    public static TheoryData<string, bool> BoundCases => new()
    {
        { "within-bounds", false },
        { "within-bounds", true },
        { "position-beyond", false },
        { "position-beyond", true },
        { "orientation-beyond", false },
    };

    /// <summary>
    /// Rows of <see cref="MissingWindowsExitTwo"/>: <c>build-windows</c> (<c>node-interp-nojit/flat-accel-60hz.windows</c>
    /// deleted), <c>server-windows</c> (<c>server/flat-accel-60hz.windows</c> deleted) and <c>required-build</c> (no
    /// <c>--require</c>, so <c>chromium-worker</c>, which has no folder, is required).
    /// </summary>
    public static TheoryData<string> MissingCases => ["build-windows", "server-windows", "required-build"];

    /// <summary>
    /// Rows of <see cref="WindowsThatAreNotTheStreamsExitTwo"/>, each a change to the server's
    /// <c>flat-accel-30hz.windows</c> (three windows of 15 records, steps 1 to 45) made the same way to the two builds'
    /// <c>flat-accel-30hz.windows</c> unless the row says otherwise, and the phrase the stderr line must hold:
    /// <c>empty-pair</c> (every file 0 bytes: no window), <c>truncated-pair</c> (every file cut to its first window: 15
    /// records where the manifest's stream has 45 steps), <c>missing-middle-window</c> (every file without its second
    /// window, so the third does not restart where the first ended) and <c>misnumbered-record</c> (the server's first window
    /// head says it restarts at step 1, but its first record is step 1, not step 2; the builds' files unchanged).
    /// </summary>
    public static TheoryData<string, string> NotTheStreamCases => new()
    {
        { "empty-pair", "the file holds no window" },
        { "truncated-pair", "the windows hold 15 records; the manifest's stream has 45 steps" },
        { "missing-middle-window", "window 1 restarts at step 30, but window 0 ended at step 15, so the windows do not tile the stream" },
        { "misnumbered-record", "restarts at step 1, but its record 0, at byte 8, is step 1, not step 2" },
    };

    /// <summary>
    /// contracts/vehicles-cli.md, <c>vehicles divergence</c> ("measures the windowed errors of every build's
    /// <c>.windows</c> against the server's (US5); writes <c>report/divergence.json</c> | 0 within bounds; 1 beyond a bound";
    /// its printed lines and <c>--summary</c> section), with US5 scenarios 2 to 5 through the command: Given the fixture's
    /// work directory, <c>node-interp</c>'s windows the server's and <c>node-interp-nojit</c>'s <c>flat-accel-30hz</c>
    /// windows the <c>known-offset</c> pair's browser records, When <c>simcore vehicles divergence --work &lt;it&gt; --require
    /// node-interp,node-interp-nojit</c> runs with the row's selection configuration (and, on the summary rows,
    /// <c>--summary</c> naming a file that already holds an earlier section), Then the report is written: <c>report/divergence.json</c>
    /// holds exactly one result per required build and stream, in build and then manifest stream order, each in mode
    /// <c>interp-prebuilt</c> with its stream's manifest <c>windowSteps</c> and the report's members; every result of
    /// <c>node-interp</c>, and <c>node-interp-nojit</c>'s on <c>flat-accel-60hz</c>, is exactly 0 in every quantity, with a
    /// null step and vehicle, and within bounds; <c>node-interp-nojit</c>'s on <c>flat-accel-30hz</c> reports a position
    /// maximum and p99 of 0.03 m within 1e-4 m and an orientation maximum and p99 of 0.5° within 1e-3° (the pair has 3
    /// vehicles × 45 steps = 135 samples, so the p99 is the 134th smallest, one of the 15 offset samples), each maximum at
    /// vehicle 2 (<see cref="DivergenceFixtures.KnownOffsetVehicle"/>, its ID) and at a step where the pair's records
    /// differ, and a linear velocity error of exactly 0; and that result is <c>WithinBounds</c> with exit 0 under the
    /// committed bounds, and <c>BeyondBounds</c> with exit 1 when either bound is below the pair's offset, every other
    /// result staying within bounds. stdout is exactly one line per result, in the report's order, naming its mode, build,
    /// stream, verdict and each quantity's maximum and p99, with the step and vehicle of a maximum above 0, then the total
    /// line (<c>4 results, 4 within bounds, 0 beyond bounds</c>, or <c>3 within bounds, 1 beyond bounds</c>); the offset
    /// result's line, read on its own, gives the row's verdict and the pair's offsets at vehicle 2 and a step of the offset.
    /// With <c>--summary</c>, the file keeps its earlier section and then holds the <c>## Vehicle divergence</c> section:
    /// the total line and a table of one row per result in the report's order.
    /// </summary>
    [Theory]
    [MemberData(nameof(BoundCases))]
    public void DivergenceMeasuresEveryBuildsWindowsAgainstTheServer(string caseName, bool summary)
    {
        var rowName = summary ? caseName + "-summary" : caseName;
        using var copy = work.Copy($"divergence-{rowName}");
        using var configDirectory = TempDirectories.Create($"divergence-config-{rowName}");
        string[] configOption = [];
        var expectedExit = 1;
        var offsetVerdict = BeyondBounds;
        switch (caseName)
        {
            case "within-bounds":
                expectedExit = 0;
                offsetVerdict = WithinBounds;
                break;
            case "position-beyond":
                configOption = ["--selection-config", WriteConfig(configDirectory, "maxPositionErrorMetres", 0.02m)];
                break;
            case "orientation-beyond":
                configOption = ["--selection-config", WriteConfig(configDirectory, "maxOrientationErrorDeg", 0.4m)];
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown row.");
        }

        string[] summaryOption = [];
        var summaryPath = configDirectory.Combine("summary.md");
        if (summary)
        {
            File.WriteAllText(summaryPath, SummaryBefore);
            summaryOption = ["--summary", summaryPath];
        }

        var workDirectory = copy.Path;
        string[] args = ["vehicles", "divergence", "--work", workDirectory, "--require", $"{ServerCopyBuild},{OffsetBuild}", .. configOption, .. summaryOption];

        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(args);

        var label = $"{rowName}: simcore {string.Join(' ', args)} (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == expectedExit, $"{label}: exit {exit}, not {expectedExit}");
        Assert.DoesNotContain("Unhandled exception", stderr, StringComparison.Ordinal);
        var results = ReadResults(workDirectory, label);
        string[] builds = [ServerCopyBuild, OffsetBuild];
        Assert.Equal(
            builds.SelectMany(build => work.Streams.Select(stream => (Mode: Mode, Build: build, Stream: stream.Name, WindowSteps: stream.WindowSteps))),
            results.Select(result => (Mode: result.Mode, Build: result.Build, Stream: result.Stream, WindowSteps: result.WindowSteps)));

        foreach (var result in results)
        {
            var name = $"{label}: {result.Build} on {result.Stream}";
            if (result.Build == OffsetBuild && result.Stream == PairStream)
            {
                AssertKnownOffset(result.Position, PositionOffset, PositionTolerance, $"{name}, position");
                AssertKnownOffset(result.Orientation, OrientationOffset, OrientationTolerance, $"{name}, orientation");
                AssertExactlyZero(result.LinearVelocity, $"{name}, linear velocity");
                Assert.True(result.Verdict == offsetVerdict, $"{name}: verdict {result.Verdict}, not {offsetVerdict}");
            }
            else
            {
                AssertExactlyZero(result.Position, $"{name}, position");
                AssertExactlyZero(result.Orientation, $"{name}, orientation");
                AssertExactlyZero(result.LinearVelocity, $"{name}, linear velocity");
                Assert.True(result.Verdict == WithinBounds, $"{name}: verdict {result.Verdict}, not {WithinBounds}");
            }
        }

        // stdout: one line per result, as the report gives it, then the total.
        var beyond = offsetVerdict == BeyondBounds ? 1 : 0;
        var totalLine = $"{Prefix}{results.Length} results, {results.Length - beyond} within bounds, {beyond} beyond bounds";
        Assert.Equal($"{Prefix}4 results, {4 - beyond} within bounds, {beyond} beyond bounds", totalLine);
        Assert.Equal(string.Concat(results.Select(result => PrintedLine(result) + "\n")) + totalLine + "\n", stdout);

        // The offset result's line, read on its own rather than through the report.
        var offsetLine = Assert.Single(stdout.Split('\n'), line => line.StartsWith($"{Mode} {OffsetBuild} {PairStream}: ", StringComparison.Ordinal));
        var match = OffsetLine.Match(offsetLine);
        Assert.True(match.Success, $"{label}: the offset result's line \"{offsetLine}\" is not the contract's line of a result whose position and orientation name a step and vehicle and whose linear velocity is 0");
        Assert.Equal(offsetVerdict, match.Groups["verdict"].Value);
        foreach (var (quantity, offset, tolerance) in new[] { ("p", PositionOffset, PositionTolerance), ("o", OrientationOffset, OrientationTolerance) })
        {
            Assert.Equal(offset, Number(match.Groups[quantity + "max"].Value), tolerance);
            Assert.Equal(offset, Number(match.Groups[quantity + "p99"].Value), tolerance);
            Assert.Equal(DivergenceFixtures.KnownOffsetVehicle, uint.Parse(match.Groups[quantity + "vehicle"].Value, CultureInfo.InvariantCulture));
            var step = uint.Parse(match.Groups[quantity + "step"].Value, CultureInfo.InvariantCulture);
            Assert.True(DivergenceFixtures.IsOffsetStep(step) && work.OffsetSteps.Contains(step), $"{label}: the offset line's {quantity} step {step} is not a step where the known-offset pair's records differ");
        }

        // --summary: the earlier section kept, then the divergence section, appended.
        if (summary)
        {
            var rows = string.Concat(results.Select(result => string.Create(
                CultureInfo.InvariantCulture,
                $"| {result.Mode} | {result.Build} | {result.Stream} | {result.WindowSteps} | {result.Position.Max:R} | {result.Orientation.Max:R} | {result.LinearVelocity.Max:R} | {result.Verdict} |\n")));
            Assert.Equal(
                SummaryBefore + "\n## Vehicle divergence\n\n" + totalLine + "\n\n" + SummaryTableHead + rows,
                File.ReadAllText(summaryPath));
        }
        else
        {
            Assert.False(File.Exists(summaryPath), $"{label}: a summary file was written without --summary");
        }
    }

    /// <summary>
    /// contracts/vehicles-cli.md, <c>vehicles divergence</c> ("2 cannot run, with nothing on stdout, no
    /// <c>report/divergence.json</c>"): Given the fixture's work directory holding an earlier run's
    /// <c>report/divergence.json</c>, with (<c>build-windows</c>) a required build's <c>.windows</c> file deleted,
    /// (<c>server-windows</c>) the server's deleted, or (<c>required-build</c>) no <c>--require</c>, so the default requires
    /// <c>chromium-worker</c>, which wrote nothing, When <c>simcore vehicles divergence --work &lt;it&gt;</c> runs, Then it
    /// exits 2 with nothing on stdout, one <c>vehicles divergence: </c> line on stderr naming the missing file by its
    /// work-relative path (<c>node-interp-nojit/flat-accel-60hz.windows</c>, <c>server/flat-accel-60hz.windows</c>, or
    /// <c>chromium-worker/&lt;the manifest's first stream&gt;.windows</c>), no unhandled exception, and no
    /// <c>report/divergence.json</c>: the earlier one is gone.
    /// </summary>
    [Theory]
    [MemberData(nameof(MissingCases))]
    public void MissingWindowsExitTwo(string caseName)
    {
        using var copy = work.Copy($"divergence-missing-{caseName}");
        var workDirectory = copy.Path;
        PlantEarlierReport(workDirectory);
        string[] requireOption = ["--require", $"{ServerCopyBuild},{OffsetBuild}"];
        string named;
        switch (caseName)
        {
            case "build-windows":
                named = $"{OffsetBuild}/{FixtureStream}.windows";
                File.Delete(Path.Combine(workDirectory, OffsetBuild, FixtureStream + ".windows"));
                break;
            case "server-windows":
                named = $"server/{FixtureStream}.windows";
                File.Delete(Path.Combine(workDirectory, "server", FixtureStream + ".windows"));
                break;
            case "required-build":
                named = $"{MissingBuild}/{work.Streams[0].Name}.windows";
                Assert.False(Directory.Exists(Path.Combine(workDirectory, MissingBuild)), $"the work directory has a {MissingBuild} folder");
                requireOption = [];
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown row.");
        }

        string[] args = ["vehicles", "divergence", "--work", workDirectory, .. requireOption];

        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(args);

        var label = $"{caseName}: simcore {string.Join(' ', args)} (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 2, $"{label}: exit {exit}, not 2");
        Assert.Equal(string.Empty, stdout);
        Assert.DoesNotContain("Unhandled exception", stderr, StringComparison.Ordinal);
        Assert.True(
            stderr.Split('\n').Any(line => line.StartsWith(Prefix, StringComparison.Ordinal) && line.Contains(named, StringComparison.Ordinal)),
            $"{label}: stderr has no \"{Prefix}\" line naming {named}");
        Assert.False(File.Exists(Path.Combine(workDirectory, "report", "divergence.json")), $"{label}: report/divergence.json is still there");
    }

    /// <summary>
    /// contracts/vehicles-cli.md, <c>vehicles divergence</c> ("a <c>.windows</c> file that is not whole windows of whole
    /// layout 2 records", "the server's must tile its stream"; research R23, "the windows tile the stream"): Given the
    /// fixture's work directory holding an earlier run's <c>report/divergence.json</c>, with the row's change to the
    /// server's <c>flat-accel-30hz.windows</c> (and, but for <c>misnumbered-record</c>, the same change to both builds',
    /// so that they still restart where the server's do), When <c>simcore vehicles divergence --work &lt;it&gt; --require
    /// node-interp,node-interp-nojit</c> runs, Then it measures nothing and exits 2 with nothing on stdout, exactly one line
    /// on stderr, <c>vehicles divergence: server/flat-accel-30hz.windows: </c> followed by why (the row's phrase), no
    /// unhandled exception, and no <c>report/divergence.json</c>: an empty or partial pair is never reported within bounds.
    /// </summary>
    [Theory]
    [MemberData(nameof(NotTheStreamCases))]
    public void WindowsThatAreNotTheStreamsExitTwo(string caseName, string why)
    {
        using var copy = work.Copy($"divergence-not-the-stream-{caseName}");
        var workDirectory = copy.Path;
        PlantEarlierReport(workDirectory);
        var server = Path.Combine(workDirectory, "server", PairStream + ".windows");
        string[] changed = caseName == "misnumbered-record"
            ? [server]
            : [server, Path.Combine(workDirectory, ServerCopyBuild, PairStream + ".windows"), Path.Combine(workDirectory, OffsetBuild, PairStream + ".windows")];
        foreach (var file in changed)
        {
            var windows = WindowSpans(File.ReadAllBytes(file));
            Assert.Equal(3, windows.Count);
            byte[] bytes = caseName switch
            {
                "empty-pair" => [],
                "truncated-pair" => windows[0],
                "missing-middle-window" => [.. windows[0], .. windows[2]],
                "misnumbered-record" => [.. Restarted(windows[0], 1u), .. windows[1], .. windows[2]],
                _ => throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown row."),
            };
            File.WriteAllBytes(file, bytes);
        }

        string[] args = ["vehicles", "divergence", "--work", workDirectory, "--require", $"{ServerCopyBuild},{OffsetBuild}"];

        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(args);

        var label = $"{caseName}: simcore {string.Join(' ', args)} (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 2, $"{label}: exit {exit}, not 2");
        Assert.Equal(string.Empty, stdout);
        Assert.DoesNotContain("Unhandled exception", stderr, StringComparison.Ordinal);
        var line = Assert.Single(stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.StartsWith($"{Prefix}server/{PairStream}.windows: ", line, StringComparison.Ordinal);
        Assert.Contains(why, line, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(workDirectory, "report", "divergence.json")), $"{label}: report/divergence.json is still there");
    }

    /// <summary>
    /// contracts/vehicles-cli.md, <c>vehicles divergence</c> ("2 cannot run, with nothing on stdout, no
    /// <c>report/divergence.json</c>": "a <c>report/divergence.json</c> or <c>--summary</c> that cannot be written, the
    /// report then removed"): Given the fixture's work directory, whose windows the command measures, When
    /// <c>simcore vehicles divergence --work &lt;it&gt; --require node-interp,node-interp-nojit --summary &lt;file&gt;</c>
    /// runs with the summary file in a folder that does not exist, so it cannot be appended after the report is written,
    /// Then it exits 2 with nothing on stdout, exactly one stderr line starting
    /// <c>vehicles divergence: the report cannot be written (</c>, no unhandled exception, and no
    /// <c>report/divergence.json</c>: the report it wrote before the summary failed is removed.
    /// </summary>
    [Fact]
    public void ASummaryThatCannotBeWrittenExitsTwoAndLeavesNoReport()
    {
        using var copy = work.Copy("divergence-summary-unwritable");
        using var summaryDirectory = TempDirectories.Create("divergence-summary-unwritable");
        var workDirectory = copy.Path;
        var summaryPath = summaryDirectory.Combine("missing-folder", "summary.md");
        Assert.False(Directory.Exists(Path.GetDirectoryName(summaryPath)), "the summary's folder exists");
        string[] args = ["vehicles", "divergence", "--work", workDirectory, "--require", $"{ServerCopyBuild},{OffsetBuild}", "--summary", summaryPath];

        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(args);

        var label = $"simcore {string.Join(' ', args)} (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 2, $"{label}: exit {exit}, not 2");
        Assert.Equal(string.Empty, stdout);
        Assert.DoesNotContain("Unhandled exception", stderr, StringComparison.Ordinal);
        var line = Assert.Single(stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.StartsWith($"{Prefix}the report cannot be written (", line, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(workDirectory, "report", "divergence.json")), $"{label}: report/divergence.json was left behind");
        Assert.False(File.Exists(summaryPath), $"{label}: the summary was written");
    }

    /// <summary>An earlier run's <c>report/divergence.json</c>, which an exit 2 must not leave behind.</summary>
    private static void PlantEarlierReport(string workDirectory)
    {
        var report = Path.Combine(workDirectory, "report", "divergence.json");
        Directory.CreateDirectory(Path.GetDirectoryName(report)!);
        File.WriteAllText(report, "{ \"divergence\": [] }\n");
    }

    /// <summary>Each window of a <c>.windows</c> file, head and records, as its own bytes.</summary>
    private static List<byte[]> WindowSpans(byte[] windows)
    {
        var spans = new List<byte[]>();
        var offset = 0;
        while (offset < windows.Length)
        {
            var count = BinaryPrimitives.ReadUInt32LittleEndian(windows.AsSpan(offset + 4));
            var end = offset + 8;
            for (var i = 0u; i < count; i++)
            {
                Assert.True(StepRecord.TryRead(windows.AsSpan(end), 2, out _, out _, out _, out _, out var length), "a window's record is not whole");
                end += length;
            }

            spans.Add(windows[offset..end]);
            offset = end;
        }

        return spans;
    }

    /// <summary><paramref name="window"/> with its head's start step set to <paramref name="startStep"/>.</summary>
    private static byte[] Restarted(byte[] window, uint startStep)
    {
        var copy = window.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(copy, startStep);
        return copy;
    }

    /// <summary>
    /// A result's stdout line as the contract gives it: <c>&lt;mode&gt; &lt;build&gt; &lt;stream&gt;: &lt;verdict&gt;, position
    /// &lt;max&gt; (p99 &lt;p99&gt;, step &lt;s&gt;, vehicle &lt;v&gt;), orientation …, linearVelocity …</c>, the step and vehicle
    /// left out of a quantity whose maximum is 0, every number in invariant round-trip form.
    /// </summary>
    private static string PrintedLine(Result result)
    {
        return $"{result.Mode} {result.Build} {result.Stream}: {result.Verdict}, position {Printed(result.Position)}, orientation {Printed(result.Orientation)}, linearVelocity {Printed(result.LinearVelocity)}";

        static string Printed(Quantity quantity) => quantity.Max == 0.0
            ? string.Create(CultureInfo.InvariantCulture, $"{quantity.Max:R} (p99 {quantity.P99:R})")
            : string.Create(CultureInfo.InvariantCulture, $"{quantity.Max:R} (p99 {quantity.P99:R}, step {quantity.Step}, vehicle {quantity.Vehicle})");
    }

    private static double Number(string text) => double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>
    /// Writes a copy of the committed selection configuration to <paramref name="directory"/> with
    /// <c>divergence.&lt;member&gt;</c> set to <paramref name="value"/>, and returns its path.
    /// </summary>
    private static string WriteConfig(TempDirectory directory, string member, decimal value)
    {
        var config = JsonNode.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "selection.json"))!.AsObject();
        config["divergence"]![member] = value;
        var path = directory.Combine("selection.json");
        File.WriteAllText(path, config.ToJsonString());
        return path;
    }

    /// <summary>Reads <c>report/divergence.json</c>, checking each entry's members and their order.</summary>
    private static Result[] ReadResults(string workDirectory, string label)
    {
        var path = Path.Combine(workDirectory, "report", "divergence.json");
        Assert.True(File.Exists(path), $"{label}: report/divergence.json was not written");
        using var report = JsonDocument.Parse(File.ReadAllBytes(path));
        Assert.True(report.RootElement.TryGetProperty("divergence", out var entries), $"{label}: report/divergence.json has no divergence member");
        return
        [
            .. entries.EnumerateArray().Select(entry =>
            {
                Assert.Equal(EntryMembers, entry.EnumerateObject().Select(member => member.Name));
                return new Result(
                    entry.GetProperty("mode").GetString()!,
                    entry.GetProperty("build").GetString()!,
                    entry.GetProperty("stream").GetString()!,
                    entry.GetProperty("windowSteps").GetInt32(),
                    ReadQuantity(entry.GetProperty("position")),
                    ReadQuantity(entry.GetProperty("orientation")),
                    ReadQuantity(entry.GetProperty("linearVelocity")),
                    entry.GetProperty("verdict").GetString()!);
            }),
        ];
    }

    private static Quantity ReadQuantity(JsonElement quantity)
    {
        Assert.Equal(QuantityMembers, quantity.EnumerateObject().Select(member => member.Name));
        var step = quantity.GetProperty("step");
        var vehicle = quantity.GetProperty("vehicle");
        return new Quantity(
            quantity.GetProperty("max").GetDouble(),
            quantity.GetProperty("p99").GetDouble(),
            step.ValueKind == JsonValueKind.Null ? null : step.GetUInt32(),
            vehicle.ValueKind == JsonValueKind.Null ? null : vehicle.GetInt32());
    }

    /// <summary>US5 scenario 5: every error exactly 0, so the maximum and p99 are 0 and no step or vehicle is named.</summary>
    private static void AssertExactlyZero(Quantity quantity, string name)
    {
        Assert.True(quantity.Max == 0.0, $"{name}: max {quantity.Max.ToString("R", CultureInfo.InvariantCulture)}, not exactly 0");
        Assert.True(quantity.P99 == 0.0, $"{name}: p99 {quantity.P99.ToString("R", CultureInfo.InvariantCulture)}, not exactly 0");
        Assert.True(quantity.Step is null, $"{name}: a maximum of 0 names step {quantity.Step}");
        Assert.True(quantity.Vehicle is null, $"{name}: a maximum of 0 names vehicle {quantity.Vehicle}");
    }

    /// <summary>
    /// US5 scenarios 2 and 3 through the written report: the maximum and the p99 are both the pair's offset within its
    /// tolerance (the p99 is the 134th smallest of the 135 samples, one of the 15 offset samples), the maximum's vehicle is
    /// vehicle 2 by its ID (<see cref="DivergenceFixtures.KnownOffsetVehicle"/>), and its step is one where the pair's
    /// records differ.
    /// </summary>
    private void AssertKnownOffset(Quantity quantity, double offset, double tolerance, string name)
    {
        Assert.True(
            System.Math.Abs(quantity.Max - offset) <= tolerance,
            $"{name}: max {quantity.Max.ToString("R", CultureInfo.InvariantCulture)}, not {offset.ToString("R", CultureInfo.InvariantCulture)} within {tolerance.ToString("R", CultureInfo.InvariantCulture)}");
        Assert.True(
            System.Math.Abs(quantity.P99 - offset) <= tolerance,
            $"{name}: p99 {quantity.P99.ToString("R", CultureInfo.InvariantCulture)}, not {offset.ToString("R", CultureInfo.InvariantCulture)} within {tolerance.ToString("R", CultureInfo.InvariantCulture)}");
        Assert.True(quantity.Vehicle == (int)DivergenceFixtures.KnownOffsetVehicle, $"{name}: the maximum names vehicle {quantity.Vehicle?.ToString(CultureInfo.InvariantCulture) ?? "none"}, not vehicle {DivergenceFixtures.KnownOffsetVehicle}");
        Assert.True(quantity.Step is { } step && work.OffsetSteps.Contains(step), $"{name}: the maximum's step {quantity.Step} is not a step where the known-offset pair's records differ");
    }

    /// <summary>One measured quantity of a result: <c>{ max, p99, step, vehicle }</c>.</summary>
    private sealed record Quantity(double Max, double P99, uint? Step, int? Vehicle);

    /// <summary>One entry of <c>report/divergence.json</c>.</summary>
    private sealed record Result(
        string Mode,
        string Build,
        string Stream,
        int WindowSteps,
        Quantity Position,
        Quantity Orientation,
        Quantity LinearVelocity,
        string Verdict);
}

/// <summary>
/// <see cref="VehiclesDivergenceCommandTests"/>' work directory, prepared once on first use into a
/// <see cref="TempDirectories"/> directory and deleted with the fixture; each test works on its own
/// <see cref="Copy"/>. The arrangement is the test class's remarks'.
/// </summary>
public sealed class VehiclesDivergenceWork : IDisposable
{
    /// <summary>The window head (<c>u32 startStep | u32 recordCount</c>) of a <c>.windows</c> file.</summary>
    private const int WindowHeadLength = 8;

    private const int RecordLayout = 2;

    private readonly Lazy<Prepared> _prepared = new(Prepare);

    /// <summary>The manifest's streams, in its order, each with its <c>windowSteps</c>.</summary>
    public IReadOnlyList<(string Name, int WindowSteps)> Streams => _prepared.Value.Streams;

    /// <summary>The steps at which the <c>known-offset</c> pair's server and browser records differ.</summary>
    public IReadOnlySet<uint> OffsetSteps => _prepared.Value.OffsetSteps;

    /// <summary>A new temporary directory holding a copy of the prepared work directory, which the caller disposes.</summary>
    public TempDirectory Copy(string prefix) => TempDirectories.CopyOf(_prepared.Value.Template.Path, prefix);

    /// <summary>Deletes the prepared work directory, if it was prepared.</summary>
    public void Dispose()
    {
        if (_prepared.IsValueCreated)
        {
            _prepared.Value.Template.Dispose();
        }
    }

    private static Prepared Prepare()
    {
        var directory = TempDirectories.Create("divergence-work");
        try
        {
            using var streams = TempDirectories.Create("divergence-streams");
            foreach (var stream in new[] { VehiclesDivergenceCommandTests.PairStream, VehiclesDivergenceCommandTests.FixtureStream })
            {
                using var source = RepoPaths.OpenRead("simcore", "vehicles", "streams", EngineCatalog.Fixture, stream + ".mmrs");
                using var target = new FileStream(streams.Combine(stream + ".mmrs"), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                source.CopyTo(target);
            }

            var work = directory.Path;
            var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(
                "agreement", "prepare",
                "--engine", EngineCatalog.Fixture,
                "--modes", VehiclesDivergenceCommandTests.Mode,
                "--seeds", "none",
                "--streams", streams.Path,
                "--work", work);
            Assert.True(exit == 0, $"agreement prepare --engine fixture --modes interp-prebuilt --seeds none exited {exit}; stdout: {stdout}; stderr: {stderr}");

            var manifestStreams = ManifestStreams(work);
            Assert.Equal(2, manifestStreams.Length);
            var pairWindowSteps = manifestStreams.Single(stream => stream.Name == VehiclesDivergenceCommandTests.PairStream).WindowSteps;
            Assert.Equal(15, pairWindowSteps);
            Assert.Equal(30, manifestStreams.Single(stream => stream.Name == VehiclesDivergenceCommandTests.FixtureStream).WindowSteps);

            // node-interp: every stream's records and windows in process (StreamRunner.Run and RunWindow), then copied to
            // node-interp-nojit, as the in-process runner copies a work directory's files to its later builds.
            InProcessAgreementRunner.RunBuild(work, VehiclesDivergenceCommandTests.ServerCopyBuild, RepoPaths.Root);
            var serverCopy = Path.Combine(work, VehiclesDivergenceCommandTests.ServerCopyBuild);
            var offset = Path.Combine(work, VehiclesDivergenceCommandTests.OffsetBuild);
            Directory.CreateDirectory(offset);
            foreach (var file in Directory.GetFiles(serverCopy))
            {
                File.Copy(file, Path.Combine(offset, Path.GetFileName(file)));
            }

            foreach (var build in new[] { serverCopy, offset })
            {
                var windows = Path.Combine(build, VehiclesDivergenceCommandTests.FixtureStream + ".windows");
                Assert.True(File.Exists(windows), $"{windows} was not written by the in-process runner");
                Assert.Equal(File.ReadAllBytes(Path.Combine(work, "server", VehiclesDivergenceCommandTests.FixtureStream + ".windows")), File.ReadAllBytes(windows));
            }

            // flat-accel-30hz: the known-offset pair's windows, the server's and node-interp's from its server records and
            // node-interp-nojit's from its browser records, each records file the pair file its windows came from.
            var pairServer = RepoPaths.ReadAllBytes("simcore", "vehicles", "fixtures", "divergence", "known-offset.server.records");
            var pairBrowser = RepoPaths.ReadAllBytes("simcore", "vehicles", "fixtures", "divergence", "known-offset.browser.records");
            var serverRecords = Records(pairServer, "known-offset.server.records");
            var browserRecords = Records(pairBrowser, "known-offset.browser.records");
            Assert.NotEmpty(serverRecords);
            Assert.Equal(serverRecords.Select(entry => entry.Step), browserRecords.Select(entry => entry.Step));
            var offsetSteps = serverRecords
                .Zip(browserRecords)
                .Where(pair => !pair.First.Bytes.AsSpan().SequenceEqual(pair.Second.Bytes))
                .Select(pair => pair.First.Step)
                .ToHashSet();
            Assert.NotEmpty(offsetSteps);

            var pairStream = VehiclesDivergenceCommandTests.PairStream;
            SetManifestSteps(work, pairStream, serverRecords.Length);
            File.WriteAllBytes(Path.Combine(work, "server", pairStream + ".records"), pairServer);
            File.WriteAllBytes(Path.Combine(work, "server", pairStream + ".windows"), Windows(serverRecords, pairWindowSteps));
            File.WriteAllBytes(Path.Combine(serverCopy, pairStream + ".records"), pairServer);
            File.Copy(Path.Combine(work, "server", pairStream + ".windows"), Path.Combine(serverCopy, pairStream + ".windows"), overwrite: true);
            File.WriteAllBytes(Path.Combine(offset, pairStream + ".records"), pairBrowser);
            File.WriteAllBytes(Path.Combine(offset, pairStream + ".windows"), Windows(browserRecords, pairWindowSteps));
            Assert.False(File.Exists(Path.Combine(work, "report", "divergence.json")), "agreement prepare wrote report/divergence.json");

            return new Prepared(directory, manifestStreams, offsetSteps);
        }
        catch
        {
            directory.Dispose();
            throw;
        }
    }

    /// <summary>The manifest's <c>streams[]</c>, in its order: each entry's <c>name</c> and <c>windowSteps</c>.</summary>
    private static (string Name, int WindowSteps)[] ManifestStreams(string work)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(work, "manifest.json")));
        Assert.Equal(2, manifest.RootElement.GetProperty("formatVersion").GetInt32());
        var mode = Assert.Single(manifest.RootElement.GetProperty("modes").EnumerateArray());
        Assert.Equal(VehiclesDivergenceCommandTests.Mode, mode.GetString());
        return
        [
            .. manifest.RootElement.GetProperty("streams").EnumerateArray()
                .Select(stream => (stream.GetProperty("name").GetString()!, stream.GetProperty("windowSteps").GetInt32())),
        ];
    }

    /// <summary>
    /// Sets the manifest's <c>streams[]</c> entry <paramref name="stream"/>'s <c>steps</c> to <paramref name="steps"/>, every
    /// other member and value of the manifest as <c>agreement prepare</c> wrote it, so that the server's windows of the
    /// pair tile the stream the manifest names.
    /// </summary>
    private static void SetManifestSteps(string work, string stream, int steps)
    {
        var path = Path.Combine(work, "manifest.json");
        var manifest = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        var entry = Assert.Single(manifest["streams"]!.AsArray(), node => node!["name"]!.GetValue<string>() == stream)!;
        Assert.NotEqual(steps, entry["steps"]!.GetValue<int>());
        entry["steps"] = steps;
        File.WriteAllText(path, manifest.ToJsonString() + "\n");
    }

    /// <summary>Each whole layout 2 record of <paramref name="records"/>, in order: its step and its bytes.</summary>
    private static PairRecord[] Records(byte[] records, string label)
    {
        var all = new List<PairRecord>();
        var offset = 0;
        while (offset < records.Length)
        {
            Assert.True(
                StepRecord.TryRead(records.AsSpan(offset), RecordLayout, out var step, out _, out _, out _, out var length),
                string.Create(CultureInfo.InvariantCulture, $"{label} holds no whole layout 2 record at byte {offset}"));
            all.Add(new PairRecord(step, records.AsSpan(offset, length).ToArray()));
            offset += length;
        }

        return [.. all];
    }

    /// <summary>
    /// <paramref name="records"/> cut into windows of <paramref name="windowSteps"/> records (the last one shorter when they
    /// do not divide), each <c>u32 startStep | u32 recordCount | records</c>, its start step the step before its first
    /// record, the state a windowed run restarts from.
    /// </summary>
    private static byte[] Windows(PairRecord[] records, int windowSteps)
    {
        using var output = new MemoryStream();
        var head = new byte[WindowHeadLength];
        foreach (var window in records.Chunk(windowSteps))
        {
            BinaryPrimitives.WriteUInt32LittleEndian(head, unchecked(window[0].Step - 1u));
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(4), (uint)window.Length);
            output.Write(head);
            foreach (var entry in window)
            {
                output.Write(entry.Bytes);
            }
        }

        return output.ToArray();
    }

    /// <summary>One record of a pair file: its step and its whole bytes.</summary>
    private sealed record PairRecord(uint Step, byte[] Bytes);

    private sealed record Prepared(TempDirectory Template, IReadOnlyList<(string Name, int WindowSteps)> Streams, IReadOnlySet<uint> OffsetSteps);
}
