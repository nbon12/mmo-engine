using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Orchestration;
using MmoEngine.SimCore.Vehicles.Server;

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
/// a build agrees. <c>chromium-worker</c> has no folder, so its windows are missing.
/// </para>
/// <para>
/// The command reads the manifest (its <c>modes</c>, and each <c>streams[]</c> entry's <c>name</c> and
/// <c>windowSteps</c>) and the <c>.windows</c> files, never a stream or a <c>.records</c> file, which is what lets the pair
/// stand in for <c>flat-accel-30hz</c>'s windows. <c>--require</c> is read against the required builds of the manifest's
/// modes, as <c>agreement compare</c> reads it, and defaults to all of them. Every file it reads is checked before any is
/// measured, so a missing <c>.windows</c> file of the server or of a required build exits 2 with nothing on stdout,
/// nothing written, and one <c>vehicles divergence: </c> line on stderr naming the file by its work-relative path
/// (<c>&lt;build&gt;/&lt;stream&gt;.windows</c>, <c>/</c>-separated).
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

    /// <summary>The entry members of the selection report's <c>divergence[]</c>, in order.</summary>
    private static readonly string[] EntryMembers = ["mode", "build", "stream", "windowSteps", "position", "orientation", "linearVelocity", "verdict"];

    /// <summary>The members of each measured quantity, in order.</summary>
    private static readonly string[] QuantityMembers = ["max", "p99", "step", "vehicle"];

    /// <summary>
    /// Rows of <see cref="DivergenceMeasuresEveryBuildsWindowsAgainstTheServer"/>: <c>within-bounds</c> (the committed
    /// selection configuration, 0.05 m and 1°, by default), <c>position-beyond</c> (a copy with
    /// <c>maxPositionErrorMetres</c> 0.02, below the pair's 0.03 m) and <c>orientation-beyond</c> (a copy with
    /// <c>maxOrientationErrorDeg</c> 0.4, below the pair's 0.5°).
    /// </summary>
    public static TheoryData<string> BoundCases => ["within-bounds", "position-beyond", "orientation-beyond"];

    /// <summary>
    /// Rows of <see cref="MissingWindowsExitTwo"/>: <c>build-windows</c> (<c>node-interp-nojit/flat-accel-60hz.windows</c>
    /// deleted), <c>server-windows</c> (<c>server/flat-accel-60hz.windows</c> deleted) and <c>required-build</c> (no
    /// <c>--require</c>, so <c>chromium-worker</c>, which has no folder, is required).
    /// </summary>
    public static TheoryData<string> MissingCases => ["build-windows", "server-windows", "required-build"];

    /// <summary>
    /// contracts/vehicles-cli.md, <c>vehicles divergence</c> ("measures the windowed errors of every build's
    /// <c>.windows</c> against the server's (US5); writes <c>report/divergence.json</c> | 0 within bounds; 1 beyond a bound"),
    /// with US5 scenarios 2 to 5 through the command: Given the fixture's work directory, <c>node-interp</c>'s windows the
    /// server's and <c>node-interp-nojit</c>'s <c>flat-accel-30hz</c> windows the <c>known-offset</c> pair's browser
    /// records, When <c>simcore vehicles divergence --work &lt;it&gt; --require node-interp,node-interp-nojit</c> runs with the
    /// row's selection configuration, Then <c>report/divergence.json</c> holds exactly one result per required build and
    /// stream, in build and then manifest stream order, each in mode <c>interp-prebuilt</c> with its stream's manifest
    /// <c>windowSteps</c> and the report's members; every result of <c>node-interp</c>, and <c>node-interp-nojit</c>'s on
    /// <c>flat-accel-60hz</c>, is exactly 0 in every quantity, with a null step and vehicle, and within bounds;
    /// <c>node-interp-nojit</c>'s on <c>flat-accel-30hz</c> reports a position error of 0.03 m within 1e-4 m and an
    /// orientation error of 0.5° within 1e-3°, at one vehicle, each maximum at a step where the pair's records differ, a
    /// p99 between 0 and its maximum, and a linear velocity error of exactly 0; and that result is <c>WithinBounds</c> with
    /// exit 0 under the committed bounds, and <c>BeyondBounds</c> with exit 1 when either bound is below the pair's offset,
    /// every other result staying within bounds.
    /// </summary>
    [Theory]
    [MemberData(nameof(BoundCases))]
    public void DivergenceMeasuresEveryBuildsWindowsAgainstTheServer(string caseName)
    {
        using var copy = work.Copy($"divergence-{caseName}");
        using var configDirectory = TempDirectories.Create($"divergence-config-{caseName}");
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

        var workDirectory = copy.Path;
        string[] args = ["vehicles", "divergence", "--work", workDirectory, "--require", $"{ServerCopyBuild},{OffsetBuild}", .. configOption];

        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(args);

        var label = $"{caseName}: simcore {string.Join(' ', args)} (exit {exit}; stdout: {stdout}; stderr: {stderr})";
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
                Assert.Equal(result.Position.Vehicle, result.Orientation.Vehicle);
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
    }

    /// <summary>
    /// contracts/vehicles-cli.md, <c>vehicles divergence</c> ("2 cannot run"): Given the fixture's work directory with
    /// (<c>build-windows</c>) a required build's <c>.windows</c> file deleted, (<c>server-windows</c>) the server's
    /// deleted, or (<c>required-build</c>) no <c>--require</c>, so the default requires <c>chromium-worker</c>, which wrote
    /// nothing, When <c>simcore vehicles divergence --work &lt;it&gt;</c> runs, Then it exits 2 with nothing on stdout, one
    /// <c>vehicles divergence: </c> line on stderr naming the missing file by its work-relative path
    /// (<c>node-interp-nojit/flat-accel-60hz.windows</c>, <c>server/flat-accel-60hz.windows</c>, or
    /// <c>chromium-worker/&lt;the manifest's first stream&gt;.windows</c>), no unhandled exception, and no
    /// <c>report/divergence.json</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(MissingCases))]
    public void MissingWindowsExitTwo(string caseName)
    {
        using var copy = work.Copy($"divergence-missing-{caseName}");
        var workDirectory = copy.Path;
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
        Assert.False(File.Exists(Path.Combine(workDirectory, "report", "divergence.json")), $"{label}: report/divergence.json was written");
    }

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
    /// US5 scenario 3 through the command: the maximum is the pair's offset within its tolerance, at a vehicle and at a step
    /// where the pair's records differ, and the p99 lies between 0 and the maximum.
    /// </summary>
    private void AssertKnownOffset(Quantity quantity, double offset, double tolerance, string name)
    {
        Assert.True(
            System.Math.Abs(quantity.Max - offset) <= tolerance,
            $"{name}: max {quantity.Max.ToString("R", CultureInfo.InvariantCulture)}, not {offset.ToString("R", CultureInfo.InvariantCulture)} within {tolerance.ToString("R", CultureInfo.InvariantCulture)}");
        Assert.True(quantity.P99 >= 0.0 && quantity.P99 <= quantity.Max, $"{name}: p99 {quantity.P99.ToString("R", CultureInfo.InvariantCulture)} is not between 0 and the maximum");
        Assert.True(quantity.Vehicle is not null, $"{name}: the maximum names no vehicle");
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
