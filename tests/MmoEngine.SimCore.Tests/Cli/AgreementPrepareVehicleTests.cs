using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json.Nodes;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Cli.Agreement;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Tests.Cli;

/// <summary>
/// <c>simcore agreement prepare --engine</c> and <c>agreement compare</c> on vehicle work directories (US2 scenarios
/// 1, 2 and 6; specs/016-vehicle-physics-selection/contracts/vehicles-cli.md#changed-015-commands, #build-names,
/// #vehicle-work-directory and #manifest-version-2). <c>prepare --engine fixture</c> writes manifest version 2: the
/// five format versions, the build modes from <c>--modes</c>, the vehicle rules revision, the engine identity and its
/// browser host, record layout 2, the windows, the perturbation of <c>flat-accel-30hz</c>, the five version 2
/// refusals built from it, the batch inputs of the streams that carry one vehicle command for vehicle 0, and the
/// injected browser fault of <c>--fault</c>. <c>compare</c> reports the required builds of a version 2 manifest's
/// modes, and exactly 015's seven build lines for a version 1 manifest, and checks each manifest against its own
/// version's formats.
/// </summary>
/// <remarks>
/// Every work directory is prepared into a unique <see cref="TempDirectories"/> directory from the committed
/// <c>simcore/vehicles/</c> streams, content, configuration and selection configuration (or 015's
/// <c>simcore/</c> files, through <see cref="WorkDirectories"/>), which the CLI opens read-only, so the tests are
/// parallel-safe and rerun-safe and never write under <c>simcore/</c>. The <c>--engine</c> commands, and
/// <c>agreement compare</c> on a version 2 work directory, read the engine's pin file and identity inputs from the
/// repository they run in (plan.md, the T044 decision), so they run in process with <see cref="RepoPaths.Root"/> as
/// that repository (<see cref="SimcoreCli.RunInProcess(string[])"/>, tasks.md T134), which they only read: every path
/// they are given is absolute. 015's own work directory is prepared and compared
/// in process, as 015's tests do. A build is stood in for by a folder holding a
/// copy of every file of <c>server/</c>. The fixture engine's identity and server factory come from the engine
/// catalog over the committed pin file. Output is split on <c>\n</c>; one trailing line break ends the last line.
/// </remarks>
public sealed class AgreementPrepareVehicleTests
{
    private const string FlatAccel30 = "flat-accel-30hz";
    private const string ManifestFile = "manifest.json";
    private const string PrepareLine = "agreement prepare: ";

    /// <summary>The generated streams of <c>--seeds 1-50</c>.</summary>
    private const int AllSeeds = 50;

    /// <summary>A generated vehicle stream's vehicles and simulated seconds (data-model.md, Vehicle scenarios).</summary>
    private const int GeneratedVehicles = 8;

    private const int GeneratedSeconds = 20;

    /// <summary>The window length the committed selection configuration gives (<c>divergence.windowSeconds</c>).</summary>
    private const double WindowSeconds = 0.5;

    private const int Layout2 = 2;

    /// <summary>The version 2 header's length and the offsets this test reads or edits (contracts/vehicle-formats.md#header-116-bytes).</summary>
    private const int HeaderLengthV2 = 116;

    private const int VersionOffset = 4;
    private const int RulesRevisionOffset = 8;
    private const int VehicleRulesRevisionOffset = 12;
    private const int EngineFingerprintOffset = 56;
    private const int ConfigLengthOffsetV2 = 92;
    private const int VehicleConfigLengthOffsetV2 = 96;
    private const int InitialStateLengthOffsetV2 = 100;

    /// <summary>The stream format version of the <c>unsupported-version</c> refusal: one past the newest supported.</summary>
    private const ushort UnsupportedStreamVersion = 3;

    /// <summary>The build modes, in the contract's order, and <c>--modes</c>' default.</summary>
    private static readonly string[] AllModes = ["interp-prebuilt", "interp-relinked", "aot"];

    /// <summary>015's seven known builds, in its contract order (specs/015-shared-simulation-core/contracts/simcore-cli.md#build-names).</summary>
    private static readonly string[] Known015Builds =
        ["node-interp", "node-interp-nojit", "chromium-worker", "firefox-worker", "webkit-worker", "node-interp-relinked", "node-aot"];

    /// <summary>015's default <c>--require</c>.</summary>
    private static readonly string[] Required015Builds = ["node-interp", "node-interp-nojit", "chromium-worker"];

    /// <summary>Rows (fault, engine, injected step): the two browser faults, then codes and an engine <c>prepare</c> refuses (step −1).</summary>
    public static TheoryData<string, string, int> FaultCases => new()
    {
        { "browser-perturb-step-15", EngineCatalog.Fixture, 15 },
        { "browser-hidden-accumulator", EngineCatalog.Fixture, 16 },
        { "weak-brake", EngineCatalog.Fixture, -1 },
        { "stale-expected-hash", EngineCatalog.Fixture, -1 },
        { "no-such-fault", EngineCatalog.Fixture, -1 },
        { "browser-perturb-step-15", EngineCatalog.Bepu, -1 },
    };

    /// <summary>Rows (<c>--modes</c>, the manifest's <c>modes</c> joined by commas, or empty when refused).</summary>
    public static TheoryData<string, string> ModesCases => new()
    {
        { "aot", "aot" },
        { "interp-prebuilt,aot", "interp-prebuilt,aot" },
        { "interp-prebuilt,interp-relinked,aot", "interp-prebuilt,interp-relinked,aot" },
        { "wasm", string.Empty },
        { "aot,aot", string.Empty },
        { "aot,interp-prebuilt", string.Empty },
    };

    /// <summary>Rows (<c>--modes</c>, the required builds of those modes in mode order, comma-joined).</summary>
    public static TheoryData<string, string> ModeBuildCases => new()
    {
        { "aot", "node-aot,chromium-worker-aot" },
        { "interp-relinked,aot", "node-interp-relinked,node-interp-relinked-nojit,chromium-worker-relinked,node-aot,chromium-worker-aot" },
    };

    /// <summary>Rows (case, the one NOT COMPARABLE detail with <c>&lt;work&gt;</c> for the work directory, or empty when the directory compares).</summary>
    public static TheoryData<string, string> ManifestFormatCases => new()
    {
        { "v2-recorded-stream-1", "recorded stream format version 1 in the work directory; this reader supports version 2" },
        { "v2-state-serialization-1", "state serialization format version 1 in the work directory; this reader supports version 2" },
        { "manifest-version-3", "manifest format version 3 in the work directory; this reader supports versions 1 and 2" },
        { "v1-recorded-stream-2", "recorded stream format version 2 in the work directory; this reader supports version 1" },
        { "v1-unchanged", string.Empty },
        { "v2-unchanged", string.Empty },
    };

    /// <summary>Rows of <see cref="PrepareWithoutTheRefusalBaseOrTheVehicleWorldExitsTwo"/>.</summary>
    public static TheoryData<string> MissingInputCases => ["no-flat-accel-30hz", "no-vehicle-world"];

    /// <summary>
    /// US2 scenarios 1 and 2, contracts/vehicles-cli.md#manifest-version-2: Given the fixture engine's committed
    /// streams, the vehicle world, the vehicle configuration and the selection configuration, When
    /// <c>agreement prepare --engine fixture --seeds 1-50 --work &lt;new temp path&gt;</c> runs, Then it exits 0 and
    /// prints exactly <c>prepared &lt;work&gt;: 64 streams (14 named, 50 generated), &lt;steps&gt; steps, rules revision
    /// 1</c>, steps the sum of every stream's step count; and its manifest has <c>formatVersion</c> 2,
    /// <c>rulesRevision</c> 1, <c>formats</c> exactly <c>{ inputCommand 1, collisionData 1, recordedStream 2,
    /// stateSerialization 2, vehicleConfig 1 }</c>, <c>modes</c> <c>["interp-prebuilt", "interp-relinked", "aot"]</c>
    /// (the default), <c>vehicleRulesRevision</c> 1, <c>engine</c> <c>{ fixture, fixture-1, &lt;the pin file's
    /// fingerprint&gt; }</c>, <c>host</c> the fixture host's assembly and exports path with null <c>engineGlue</c>
    /// and <c>engineSha256</c>, <c>recordLayout</c> 2, <c>windows</c> <c>{ seconds 0.5 }</c>, <c>perturbation</c>
    /// <c>{ flat-accel-30hz, 15, vehicles[0].position.x }</c>, <c>injectedFault</c> null, <c>seeds</c> 1 to 50 and five
    /// refusals; its streams are the 14 committed ones in ordinal order, copied byte for byte, then
    /// <c>vseed-001</c> to <c>vseed-050</c> (origin <c>generated</c>, their seeds, 8 vehicles, 20 s at
    /// <c>{20, 30, 60}[seed % 3]</c> Hz), each entry naming its file, collision data (a copy of
    /// <c>vehicle-world.mmcd</c>), rate, steps, characters, <c>vehicles</c> and <c>windowSteps</c> (⌈0.5 s × rate⌉)
    /// from the stream, its <c>server/&lt;stream&gt;.records</c> (for every committed stream and <c>vseed-001</c>
    /// equal to <c>StreamRunner.Run</c> with the fixture engine), whose hashes and version 1 part hashes are the
    /// stream's expected ones and whose last hash is <c>finalHash</c>, and its <c>server/&lt;stream&gt;.windows</c> those records cut into windows of
    /// <c>windowSteps</c> from the initial step (each <c>u32 startStep | u32 recordCount | records</c>);
    /// <c>engine/identity.json</c> holds the manifest's engine identity; the tables' three files exist; and no file
    /// was written after <c>manifest.json</c>.
    /// </summary>
    [Fact]
    public void PrepareWritesManifestVersion2()
    {
        var committed = CommittedStreams();
        Assert.Equal(14, committed.Count);
        var identity = FixtureIdentity();
        var factory = FixtureFactory();
        var vehicleWorld = VehicleWorldFile();
        using var directory = TempDirectories.Create("agreement-prepare-vehicles");
        var work = directory.Combine("work");

        var (exit, stdout, stderr) = SimcoreCli.RunInProcess(PrepareArgs(work, "1-50"));

        Assert.True(exit == 0, $"agreement prepare --engine fixture --seeds 1-50 exited {exit}, expected 0; stdout: {stdout}; stderr: {stderr}");
        var manifest = ReadJson(Path.Combine(work, ManifestFile));
        Assert.Equal(2L, Number(manifest, "formatVersion", ManifestFile));
        Assert.Equal((long)SimCoreVersion.RulesRevision, Number(manifest, "rulesRevision", ManifestFile));
        var formats = Child(manifest, "formats", ManifestFile);
        Assert.Equal(
            ["collisionData=1", "inputCommand=1", "recordedStream=2", "stateSerialization=2", "vehicleConfig=1"],
            formats.Select(member => $"{member.Key}={member.Value!.GetValue<long>()}").Order(StringComparer.Ordinal));
        Assert.Equal(AllModes, Strings(manifest, "modes", ManifestFile));
        Assert.Equal((long)SimCoreVersion.VehicleRulesRevision, Number(manifest, "vehicleRulesRevision", ManifestFile));
        AssertEngine(Child(manifest, "engine", ManifestFile), identity, "the manifest's engine");
        var host = Child(manifest, "host", ManifestFile);
        Assert.Equal("MmoEngine.SimCore.Vehicles.Fixture.Wasm.dll", Text(host, "assembly", "host"));
        Assert.Equal("MmoEngine.SimCore.Vehicles.Fixture.Wasm.VehicleExports", Text(host, "exportsPath", "host"));
        AssertJsonNull(host, "engineGlue", "host");
        AssertJsonNull(host, "engineSha256", "host");
        Assert.Equal(2L, Number(manifest, "recordLayout", ManifestFile));
        Assert.Equal(WindowSeconds, Member(Child(manifest, "windows", ManifestFile), "seconds", "windows").GetValue<double>());
        var perturbation = Child(manifest, "perturbation", ManifestFile);
        Assert.Equal(FlatAccel30, Text(perturbation, "stream", "perturbation"));
        Assert.Equal(15L, Number(perturbation, "step", "perturbation"));
        Assert.Equal("vehicles[0].position.x", Text(perturbation, "field", "perturbation"));
        AssertJsonNull(manifest, "injectedFault", ManifestFile);
        var seeds = Child(manifest, "seeds", ManifestFile);
        Assert.Equal(1L, Number(seeds, "first", "seeds"));
        Assert.Equal((long)AllSeeds, Number(seeds, "last", "seeds"));
        Assert.Equal(5, Entries(manifest, "refusals", ManifestFile).Length);

        var entries = Entries(manifest, "streams", ManifestFile);
        string[] expectedNames =
            [.. committed.Select(stream => stream.Name), .. Enumerable.Range(1, AllSeeds).Select(seed => $"vseed-{seed:D3}")];
        Assert.Equal(expectedNames, entries.Select(entry => Text(entry, "name", "a manifest stream")));
        var steps = 0L;
        for (var i = 0; i < entries.Length; i++)
        {
            var committedStream = i < committed.Count ? committed[i] : null;
            steps += AssertStreamEntry(work, entries[i], committedStream, i - committed.Count + 1, vehicleWorld, factory);
        }

        Assert.Equal(
            $"prepared {work}: {committed.Count + AllSeeds} streams ({committed.Count} named, {AllSeeds} generated), {steps} steps, rules revision 1\n",
            stdout);

        AssertEngine(ReadJson(Path.Combine(work, "engine", "identity.json")), identity, "engine/identity.json");
        var tables = Child(manifest, "tables", ManifestFile);
        foreach (var (key, path) in new[] { ("inputs", "tables/inputs.bin"), ("config", "tables/config.bin"), ("serverResults", "server/tables.bin") })
        {
            Assert.Equal(path, Text(tables, key, "tables"));
            Assert.True(File.Exists(Path.Combine(work, path)), $"{path} was not written");
        }

        AssertManifestWrittenLast(work);
    }

    /// <summary>
    /// contracts/vehicles-cli.md (Faults, and <c>injectedFault</c> of #manifest-version-2) and
    /// contracts/engine-adapter.md#browser-hosts: Given <c>agreement prepare --engine fixture --seeds 1</c> with
    /// <c>--fault browser-perturb-step-15</c>, When it runs, Then it exits 0 and the manifest's <c>injectedFault</c>
    /// is exactly <c>{ "fault": "browser-perturb-step-15", "stream": "flat-accel-30hz", "step": 15 }</c>, and with
    /// <c>--fault browser-hidden-accumulator</c> exactly <c>{ …, "step": 16 }</c>; the fault preserves the fixture's
    /// identity, so the manifest's <c>engine</c> is the pin file's, and the server's records of
    /// <c>flat-accel-30hz</c> stay unperturbed (equal to <c>StreamRunner.Run</c> of the committed stream with no
    /// fault). Given any other code (<c>weak-brake</c>, a model fault that is not a browser fault;
    /// <c>stale-expected-hash</c>, an input code; <c>no-such-fault</c>), or <c>--fault</c> with <c>--engine bepu</c>,
    /// When it runs, Then it exits 2 with one <c>agreement prepare: --fault &lt;code&gt;: </c> line on stderr, nothing
    /// on stdout, and no work directory.
    /// </summary>
    [Theory]
    [MemberData(nameof(FaultCases))]
    public void PrepareWithAFaultWritesInjectedFault(string fault, string engine, int step)
    {
        using var directory = TempDirectories.Create("agreement-prepare-fault");
        var work = directory.Combine("work");

        var (exit, stdout, stderr) = SimcoreCli.RunInProcess(PrepareArgs(work, "1", fault: fault, engine: engine));

        var label = $"--engine {engine} --fault {fault}";
        if (step < 0)
        {
            Assert.True(exit == 2, $"{label}: agreement prepare exited {exit}, expected 2; stdout: {stdout}; stderr: {stderr}");
            Assert.True(stdout.Length == 0, $"{label}: agreement prepare printed {stdout} on stdout");
            var refusal = Assert.Single(Lines(stderr), line => line.StartsWith(PrepareLine, StringComparison.Ordinal));
            Assert.StartsWith($"{PrepareLine}--fault {fault}: ", refusal, StringComparison.Ordinal);
            Assert.False(Directory.Exists(work), $"{label}: agreement prepare created {work}");
            return;
        }

        Assert.True(exit == 0, $"{label}: agreement prepare exited {exit}, expected 0; stdout: {stdout}; stderr: {stderr}");
        var manifest = ReadJson(Path.Combine(work, ManifestFile));
        var injected = Child(manifest, "injectedFault", ManifestFile);
        Assert.Equal(["fault", "stream", "step"], injected.Select(member => member.Key));
        Assert.Equal(fault, Text(injected, "fault", "injectedFault"));
        Assert.Equal(FlatAccel30, Text(injected, "stream", "injectedFault"));
        Assert.Equal((long)step, Number(injected, "step", "injectedFault"));
        AssertEngine(Child(manifest, "engine", ManifestFile), FixtureIdentity(), $"{label}: the manifest's engine");
        var unperturbed = StreamRunner.Run(CommittedStream(FlatAccel30), VehicleWorldFile(), FixtureFactory());
        Assert.True(
            File.ReadAllBytes(Path.Combine(work, "server", FlatAccel30 + ".records")).AsSpan().SequenceEqual(unperturbed),
            $"{label}: server/{FlatAccel30}.records is not the unperturbed run of the committed stream");
    }

    /// <summary>
    /// contracts/vehicles-cli.md#build-names and US2 scenario 1 (FR-018): <c>BuildNames.VehicleRequired</c> maps
    /// <c>interp-prebuilt</c> to <c>node-interp,node-interp-nojit,chromium-worker</c>, <c>interp-relinked</c> to
    /// <c>node-interp-relinked,node-interp-relinked-nojit,chromium-worker-relinked</c> and <c>aot</c> to
    /// <c>node-aot,chromium-worker-aot</c>, and nothing else: the spec's eight required builds, the three new ones
    /// among them; and <c>BuildNames.Known</c> is still 015's seven, in 015's order, none of the new three, which
    /// 015's <c>QuickstartTests.EverySliceTwoQuickstartCommandAndPathIsReal</c> keeps pinning.
    /// </summary>
    [Fact]
    public void RequiredBuildsPerModeAreTheSpecsEight()
    {
        string[] expected =
        [
            "interp-prebuilt: node-interp,node-interp-nojit,chromium-worker",
            "interp-relinked: node-interp-relinked,node-interp-relinked-nojit,chromium-worker-relinked",
            "aot: node-aot,chromium-worker-aot",
        ];
        Assert.Equal(AllModes.Length, BuildNames.VehicleRequired.Count);
        Assert.Equal(expected, AllModes.Select(mode => $"{mode}: {string.Join(',', BuildNames.VehicleRequired[mode])}"));

        var required = BuildNames.VehicleRequired.Values.SelectMany(builds => builds).ToArray();
        Assert.Equal(8, required.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(8, required.Length);
        string[] added = ["node-interp-relinked-nojit", "chromium-worker-relinked", "chromium-worker-aot"];
        Assert.All(added, build => Assert.Contains(build, required));
        Assert.All(added, build => Assert.DoesNotContain(build, BuildNames.Known));
        Assert.Equal(Known015Builds, BuildNames.Known);
    }

    /// <summary>
    /// contracts/vehicles-cli.md#changed-015-commands and #manifest-version-2 (<c>modes</c>): Given
    /// <c>agreement prepare --engine fixture --seeds 1 --modes &lt;modes&gt;</c> with <c>aot</c>,
    /// <c>interp-prebuilt,aot</c> or all three in order, When it runs, Then it exits 0 and the manifest's
    /// <c>modes</c> are exactly those, in that order; and with an unknown mode (<c>wasm</c>), a repeated one
    /// (<c>aot,aot</c>) or modes out of order (<c>aot,interp-prebuilt</c>) it exits 2 with an
    /// <c>agreement prepare: </c> line naming <c>--modes</c> and writes nothing: no work directory.
    /// </summary>
    [Theory]
    [MemberData(nameof(ModesCases))]
    public void PrepareWithModesWritesThemInOrder(string modes, string expected)
    {
        using var directory = TempDirectories.Create("agreement-prepare-modes");
        var work = directory.Combine("work");

        var (exit, stdout, stderr) = SimcoreCli.RunInProcess(PrepareArgs(work, "1", modes: modes));

        if (expected.Length == 0)
        {
            Assert.True(exit == 2, $"--modes {modes}: agreement prepare exited {exit}, expected 2; stdout: {stdout}; stderr: {stderr}");
            var refusal = Assert.Single(Lines(stderr), line => line.StartsWith(PrepareLine, StringComparison.Ordinal));
            Assert.Contains("--modes", refusal, StringComparison.Ordinal);
            Assert.False(Directory.Exists(work), $"--modes {modes}: agreement prepare created {work}");
            return;
        }

        Assert.True(exit == 0, $"--modes {modes}: agreement prepare exited {exit}, expected 0; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(expected.Split(','), Strings(ReadJson(Path.Combine(work, ManifestFile)), "modes", ManifestFile));
    }

    /// <summary>
    /// contracts/vehicles-cli.md#build-names (version 2): Given a work directory prepared with
    /// <c>--modes &lt;modes&gt;</c> and every required build of those modes written equal to the server, When
    /// <c>agreement compare</c> runs with no <c>--require</c>, Then it exits 0 and prints exactly one line per required
    /// build of those modes, in mode order, each <c>&lt;build&gt;: match, &lt;n&gt; streams, &lt;steps&gt; steps</c>…,
    /// then <c>agreement: match</c>, with no other build (none of 015's), and <c>report/agreement.json</c> lists exactly
    /// those builds, all required (<c>--require</c> defaults to all of them); with the last of them removed it exits 2
    /// with <c>&lt;build&gt;: not run</c> and <c>agreement: cannot run: required build &lt;build&gt; did not run</c>;
    /// and <c>--require node-interp</c> is refused with exit 2 and the last line
    /// <c>agreement: cannot run: --require names the unknown build node-interp; the known builds are &lt;those builds,
    /// comma-separated&gt;</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(ModeBuildCases))]
    public void CompareOnAVersion2WorkDirectoryReportsOnlyItsModesBuilds(string modes, string buildList)
    {
        var builds = buildList.Split(',');
        using var work = PrepareVehicleWork(modes: modes);
        foreach (var build in builds)
        {
            WriteBuild(work, build);
        }

        var (streams, steps) = Totals(work);

        var (exit, stdout, stderr) = SimcoreCli.RunInProcess("agreement", "compare", "--work", work.Path);

        Assert.True(exit == 0, $"--modes {modes}: agreement compare exited {exit}, expected 0; stdout: {stdout}; stderr: {stderr}");
        var lines = Lines(stdout);
        Assert.True(lines.Length == builds.Length + 1, $"--modes {modes}: compare printed {lines.Length} lines, not {builds.Length} build lines and the outcome: {stdout}");
        Assert.Equal(builds, lines[..^1].Select(line => line[..line.IndexOf(':', StringComparison.Ordinal)]));
        Assert.All(
            lines[..^1],
            line => Assert.Contains($": match, {streams} streams, {steps} steps", line, StringComparison.Ordinal));
        Assert.Equal("agreement: match", lines[^1]);
        var agreement = ReadJson(work.Combine("report", "agreement.json"));
        Assert.Equal(builds, Strings(agreement, "required", "agreement.json"));
        Assert.Equal(builds, Entries(agreement, "builds", "agreement.json").Select(entry => Text(entry, "build", "a build")));

        Directory.Delete(work.Combine(builds[^1]), recursive: true);
        var (missingExit, missingStdout, missingStderr) = SimcoreCli.RunInProcess("agreement", "compare", "--work", work.Path);

        Assert.True(missingExit == 2, $"--modes {modes} without {builds[^1]}: compare exited {missingExit}, expected 2; stdout: {missingStdout}; stderr: {missingStderr}");
        var missingLines = Lines(missingStdout);
        Assert.Contains($"{builds[^1]}: not run", missingLines);
        Assert.Equal($"agreement: cannot run: required build {builds[^1]} did not run", missingLines[^1]);

        var (requireExit, requireStdout, requireStderr) = SimcoreCli.RunInProcess("agreement", "compare", "--work", work.Path, "--require", "node-interp");

        Assert.True(requireExit == 2, $"--modes {modes} --require node-interp: compare exited {requireExit}, expected 2; stdout: {requireStdout}; stderr: {requireStderr}");
        Assert.Equal(
            $"agreement: cannot run: --require names the unknown build node-interp; the known builds are {string.Join(", ", builds)}",
            Lines(requireStdout)[^1]);
    }

    /// <summary>
    /// US2 scenario 6 and contracts/vehicles-cli.md#build-names (version 1): Given a 015 work directory (manifest
    /// version 1, prepared without <c>--engine</c> from the committed <c>simcore/</c> files) with 015's three required
    /// builds written equal to the server, When <c>agreement compare</c> runs, Then it exits 0 and prints exactly
    /// 015's seven build lines (three match lines, then <c>firefox-worker</c>, <c>webkit-worker</c>,
    /// <c>node-interp-relinked</c> and <c>node-aot</c> not run) and <c>agreement: match</c>, none of 016's builds;
    /// and <c>--require chromium-worker-aot</c> is refused with exit 2 and 015's message listing the seven:
    /// <c>agreement: cannot run: --require names the unknown build chromium-worker-aot; the known builds are
    /// node-interp, node-interp-nojit, chromium-worker, firefox-worker, webkit-worker, node-interp-relinked, node-aot</c>.
    /// </summary>
    [Fact]
    public void CompareOnA015WorkDirectoryPrintsExactly015sSevenBuildLines()
    {
        using var work = WorkDirectories.Prepare();
        foreach (var build in Required015Builds)
        {
            WorkDirectories.WriteBuild(work.Path, build);
        }

        var (streams, steps) = Totals(work);

        var (exit, stdout, stderr) = SimcoreCli.Run("agreement", "compare", "--work", work.Path);

        Assert.True(exit == 0, $"agreement compare on a 015 work directory exited {exit}, expected 0; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(
            $"node-interp: match, {streams} streams, {steps} steps, tables match\n" +
            $"node-interp-nojit: match, {streams} streams, {steps} steps, tables match\n" +
            $"chromium-worker: match, {streams} streams, {steps} steps, tables match\n" +
            "firefox-worker: not run\n" +
            "webkit-worker: not run\n" +
            "node-interp-relinked: not run\n" +
            "node-aot: not run\n" +
            "agreement: match\n",
            stdout);

        var (requireExit, requireStdout, requireStderr) = SimcoreCli.Run("agreement", "compare", "--work", work.Path, "--require", "chromium-worker-aot");

        Assert.True(requireExit == 2, $"--require chromium-worker-aot on a 015 work directory exited {requireExit}, expected 2; stdout: {requireStdout}; stderr: {requireStderr}");
        Assert.Equal(
            $"agreement: cannot run: --require names the unknown build chromium-worker-aot; the known builds are {string.Join(", ", Known015Builds)}",
            Lines(requireStdout)[^1]);
    }

    /// <summary>
    /// contracts/vehicles-cli.md#manifest-version-2 ("Manifest version 1"): each manifest is checked against its own
    /// version's formats. Given a version 2 work directory (<c>--modes aot</c>, both builds equal to the server) whose
    /// manifest names <c>formats.recordedStream</c> 1, or <c>formats.stateSerialization</c> 1, or has
    /// <c>formatVersion</c> 3 (its other members, a version 2 manifest's, not read), or a 015 work directory (manifest
    /// version 1, its three required builds equal to the server) whose manifest names <c>formats.recordedStream</c> 2,
    /// When <c>agreement compare</c> runs, Then it exits 2 and prints exactly one
    /// <c>NOT COMPARABLE work &lt;work&gt;: &lt;detail&gt;</c> line, with <c>recorded stream format version 1 in the work
    /// directory; this reader supports version 2</c>, <c>state serialization format version 1 in the work directory;
    /// this reader supports version 2</c>, <c>manifest format version 3 in the work directory; this reader supports
    /// versions 1 and 2</c> or 015's <c>recorded stream format version 2 in the work directory; this reader supports
    /// version 1</c>, then <c>agreement: not comparable</c>, and writes no <c>report/</c>; and an unchanged version 1
    /// and version 2 work directory each compare, exiting 0 with <c>agreement: match</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(ManifestFormatCases))]
    public void CompareChecksEachManifestAgainstItsOwnVersionsFormats(string caseName, string detail)
    {
        using var work = caseName.StartsWith("v1-", StringComparison.Ordinal) ? Version1Work() : Version2Work();
        var manifestPath = work.Combine(ManifestFile);
        var manifest = ReadJson(manifestPath);
        switch (caseName)
        {
            case "v2-recorded-stream-1":
                Child(manifest, "formats", ManifestFile)["recordedStream"] = 1;
                break;
            case "v2-state-serialization-1":
                Child(manifest, "formats", ManifestFile)["stateSerialization"] = 1;
                break;
            case "manifest-version-3":
                manifest["formatVersion"] = 3;
                break;
            case "v1-recorded-stream-2":
                Child(manifest, "formats", ManifestFile)["recordedStream"] = 2;
                break;
            case "v1-unchanged":
            case "v2-unchanged":
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown row.");
        }

        File.WriteAllText(manifestPath, manifest.ToJsonString());

        var (exit, stdout, stderr) = SimcoreCli.RunInProcess("agreement", "compare", "--work", work.Path);

        if (detail.Length == 0)
        {
            Assert.True(exit == 0, $"{caseName}: agreement compare exited {exit}, expected 0; stdout: {stdout}; stderr: {stderr}");
            Assert.Equal("agreement: match", Lines(stdout)[^1]);
            return;
        }

        Assert.True(exit == 2, $"{caseName}: agreement compare exited {exit}, expected 2; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal([$"NOT COMPARABLE work {work.Path}: {detail}", "agreement: not comparable"], Lines(stdout));
        Assert.False(Directory.Exists(work.Combine("report")), $"{caseName}: agreement compare wrote report/ for a work directory that is not comparable");
    }

    /// <summary>
    /// contracts/vehicles-cli.md#manifest-version-2 (<c>refusals[]</c>): Given <c>agreement prepare --engine fixture
    /// --seeds 1</c>, When it runs, Then the manifest's refusals are exactly <c>unsupported-version</c>,
    /// <c>rules-revision</c>, <c>vehicle-rules-revision</c>, <c>engine-identity</c> and <c>collision-missing</c>, in that
    /// order, expecting <c>unsupported version 3; this reader supports versions 1 and 2</c>, <c>rulesRevision at offset
    /// 8</c>, <c>vehicleRulesRevision at offset 12</c>, <c>engine at offset 22</c> and <c>collisionChecksum at offset
    /// 84</c>; each is built from the committed <c>flat-accel-30hz</c>: <c>unsupported-version</c> with its version set
    /// to 3, <c>rules-revision</c> and <c>vehicle-rules-revision</c> with that revision raised by one,
    /// <c>engine-identity</c> with the lowest bit of <c>engineFingerprint</c> flipped, each of these three with its
    /// trailer rewritten and no other change, and <c>collision-missing</c> the stream itself
    /// (<c>streams/flat-accel-30hz.mmrs</c>) with a small collision file whose checksum it does not name, the others
    /// with the stream's own collision file; and each, run through <c>StreamRunner.Run</c> with the fixture factory
    /// and its collision file, throws <see cref="CoreFormatException"/> before step 0 (no records) with a message
    /// containing its <c>expected</c>.
    /// </summary>
    [Fact]
    public void PrepareWritesTheVersion2RefusalsFromFlatAccel30hz()
    {
        using var work = PrepareVehicleWork();
        var flat = CommittedStream(FlatAccel30);
        var decoded = RecordedStream.Decode(flat);
        var flatCollision = $"collision/{X16(decoded.CollisionChecksum)}.mmcd";
        var refusals = Entries(ReadJson(work.Combine(ManifestFile)), "refusals", ManifestFile);
        Assert.Equal(
            ["unsupported-version", "rules-revision", "vehicle-rules-revision", "engine-identity", "collision-missing"],
            refusals.Select(refusal => Text(refusal, "name", "a refusal")));

        var unsupported = (byte[])flat.Clone();
        BinaryPrimitives.WriteUInt16LittleEndian(unsupported.AsSpan(VersionOffset), UnsupportedStreamVersion);
        var fingerprint = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(fingerprint, BinaryPrimitives.ReadUInt64LittleEndian(flat.AsSpan(EngineFingerprintOffset)) ^ 1UL);
        (string Stream, string Expected, byte[] Bytes)[] expected =
        [
            ("refusals/unsupported-version.mmrs", "unsupported version 3; this reader supports versions 1 and 2", unsupported),
            ("refusals/rules-revision.mmrs", "rulesRevision at offset 8", StreamBytes.WithBytes(flat, RulesRevisionOffset, TestStates.U32(SimCoreVersion.RulesRevision + 1u))),
            (
                "refusals/vehicle-rules-revision.mmrs",
                "vehicleRulesRevision at offset 12",
                StreamBytes.WithBytes(flat, VehicleRulesRevisionOffset, TestStates.U32(SimCoreVersion.VehicleRulesRevision + 1u))),
            ("refusals/engine-identity.mmrs", "engine at offset 22", StreamBytes.WithBytes(flat, EngineFingerprintOffset, fingerprint)),
            ($"streams/{FlatAccel30}.mmrs", "collisionChecksum at offset 84", flat),
        ];

        for (var i = 0; i < expected.Length; i++)
        {
            var label = $"refusals[{i}] ({expected[i].Expected})";
            Assert.Equal(expected[i].Stream, Text(refusals[i], "stream", label));
            Assert.Equal(expected[i].Expected, Text(refusals[i], "expected", label));
            var streamBytes = ReadWorkFile(work.Path, expected[i].Stream, label);
            Assert.True(streamBytes.AsSpan().SequenceEqual(expected[i].Bytes), $"{label}: {expected[i].Stream} is not {FlatAccel30} with only its field and trailer changed");
            var collisionPath = Text(refusals[i], "collision", label);
            if (i < expected.Length - 1)
            {
                Assert.Equal(flatCollision, collisionPath);
            }
            else
            {
                var small = CollisionFile.Decode(ReadWorkFile(work.Path, collisionPath, label));
                Assert.Equal($"collision/{X16(small.Checksum)}.mmcd", collisionPath);
                Assert.True(small.Checksum != decoded.CollisionChecksum, $"{label}: its collision data {small.Checksum:x16} is the one {FlatAccel30} names");
            }

            var collisionBytes = ReadWorkFile(work.Path, collisionPath, label);
            byte[]? records = null;
            var thrown = Assert.Throws<CoreFormatException>(() => records = StreamRunner.Run(streamBytes, collisionBytes, FixtureFactory()));
            Assert.Null(records);
            Assert.Contains(expected[i].Expected, thrown.Message, StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// contracts/vehicles-cli.md#manifest-version-2 (<c>refusals[]</c>): Given (<c>no-flat-accel-30hz</c>) a
    /// <c>--streams</c> holding a copy of the fixture's committed streams without <c>flat-accel-30hz.mmrs</c>, or
    /// (<c>no-vehicle-world</c>) a <c>--content</c> holding the vehicle world as <c>world.mmcd</c>, and an empty
    /// <c>--work</c> directory, When <c>agreement prepare --engine fixture --seeds 1</c> runs, Then it exits 2, its one
    /// <c>agreement prepare: </c> line on stderr is exactly
    /// <c>agreement prepare: --streams holds no flat-accel-30hz.mmrs (the perturbation and the refusals are built from it)</c>
    /// or <c>agreement prepare: --content holds no vehicle-world.mmcd (the generated streams run on it)</c>, and the
    /// work directory is unchanged: it exists and is still empty.
    /// </summary>
    [Theory]
    [MemberData(nameof(MissingInputCases))]
    public void PrepareWithoutTheRefusalBaseOrTheVehicleWorldExitsTwo(string caseName)
    {
        using var directory = TempDirectories.Create("agreement-prepare-missing");
        var work = Directory.CreateDirectory(directory.Combine("work")).FullName;
        string? streams = null;
        string? content = null;
        string expected;
        switch (caseName)
        {
            case "no-flat-accel-30hz":
                streams = Directory.CreateDirectory(directory.Combine("streams")).FullName;
                foreach (var source in Directory.GetFiles(FixtureStreams(), "*.mmrs").Order(StringComparer.Ordinal))
                {
                    if (Path.GetFileName(source) != FlatAccel30 + ".mmrs")
                    {
                        File.WriteAllBytes(Path.Combine(streams, Path.GetFileName(source)), CommittedStream(Path.GetFileNameWithoutExtension(source)));
                    }
                }

                expected = $"{PrepareLine}--streams holds no {FlatAccel30}.mmrs (the perturbation and the refusals are built from it)";
                break;
            case "no-vehicle-world":
                content = Directory.CreateDirectory(directory.Combine("content")).FullName;
                File.WriteAllBytes(Path.Combine(content, "world.mmcd"), VehicleWorldFile());
                expected = $"{PrepareLine}--content holds no vehicle-world.mmcd (the generated streams run on it)";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown row.");
        }

        var (exit, stdout, stderr) = SimcoreCli.RunInProcess(PrepareArgs(work, "1", streams: streams, content: content));

        Assert.True(exit == 2, $"{caseName}: agreement prepare exited {exit}, expected 2; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal([expected], Lines(stderr).Where(line => line.StartsWith(PrepareLine, StringComparison.Ordinal)));
        Assert.True(Directory.Exists(work), $"{caseName}: the work directory {work} was removed");
        Assert.Empty(Directory.GetFileSystemEntries(work));
    }

    /// <summary>
    /// contracts/vehicles-cli.md#changed-015-commands (<c>agreement prepare --engine</c>: a committed stream of recorded
    /// stream format version 1 is refused before any stream runs): Given a <c>--streams</c> holding a copy of the fixture's
    /// committed <c>flat-accel-30hz.mmrs</c> and of 015's version 1 <c>simcore/streams/flat-run-30hz.mmrs</c>, a
    /// <c>--content</c> holding both the vehicle world and 015's <c>test-world.mmcd</c> (so the version 1 stream could
    /// run), and an empty <c>--work</c> directory, When <c>agreement prepare --engine fixture --seeds none</c> runs, Then it
    /// exits 2, never with an unhandled exception, its one <c>agreement prepare: </c> line on stderr is exactly
    /// <c>agreement prepare: --streams &lt;streams&gt;: flat-run-30hz.mmrs: recorded stream format version 1; --engine
    /// prepares version 2 streams only</c>, stdout holds no <c>prepared</c> line, and the work directory is still empty.
    /// </summary>
    [Fact]
    public void PrepareRefusesAVersion1Stream()
    {
        using var directory = TempDirectories.Create("agreement-prepare-version-1");
        var work = Directory.CreateDirectory(directory.Combine("work")).FullName;
        var streams = Directory.CreateDirectory(directory.Combine("streams")).FullName;
        File.WriteAllBytes(Path.Combine(streams, FlatAccel30 + ".mmrs"), CommittedStream(FlatAccel30));
        File.WriteAllBytes(Path.Combine(streams, "flat-run-30hz.mmrs"), RepoPaths.ReadAllBytes("simcore", "streams", "flat-run-30hz.mmrs"));
        var content = Directory.CreateDirectory(directory.Combine("content")).FullName;
        File.WriteAllBytes(Path.Combine(content, "vehicle-world.mmcd"), VehicleWorldFile());
        File.WriteAllBytes(Path.Combine(content, "test-world.mmcd"), RepoPaths.ReadAllBytes("simcore", "content", "test-world.mmcd"));

        var (exit, stdout, stderr) = SimcoreCli.RunInProcess(PrepareArgs(work, "none", streams: streams, content: content));

        Assert.True(exit == 2, $"agreement prepare exited {exit}, expected 2; stdout: {stdout}; stderr: {stderr}");
        Assert.DoesNotContain("Unhandled exception", stderr, StringComparison.Ordinal);
        Assert.Equal(
            [$"{PrepareLine}--streams {streams}: flat-run-30hz.mmrs: recorded stream format version 1; --engine prepares version 2 streams only"],
            Lines(stderr).Where(line => line.StartsWith(PrepareLine, StringComparison.Ordinal)));
        Assert.DoesNotContain(Lines(stdout), line => line.StartsWith("prepared ", StringComparison.Ordinal));
        Assert.True(Directory.Exists(work), $"the work directory {work} was removed");
        Assert.Empty(Directory.GetFileSystemEntries(work));
    }

    /// <summary>
    /// contracts/vehicles-cli.md#manifest-version-2 (<c>batch</c>): Given <c>agreement prepare --engine fixture --seeds
    /// 1-2</c>, When it runs, Then every stream whose steps each carry exactly one vehicle command, for vehicle index 0,
    /// and no character command has a <c>batch</c> of <c>config</c> <c>batch/&lt;stream&gt;/config.bin</c> (the stream's
    /// config block), <c>vehicleConfig</c> <c>batch/&lt;stream&gt;/vehicle-config.bin</c> (its vehicle config block),
    /// <c>initialState</c> <c>batch/&lt;stream&gt;/initial-state.bin</c> (its version 2 initial state), <c>commands</c>
    /// <c>batch/&lt;stream&gt;/commands.bin</c> (those vehicle commands, 17 bytes per step) and <c>matchSalt</c> (the
    /// header's, 16 lowercase hex digits), each file equal byte for byte to the stream's own; <c>flat-accel-30hz</c> is
    /// one of them; and every other stream, <c>pile-up</c>, <c>characters-and-vehicles</c>, <c>vseed-001</c> and
    /// <c>vseed-002</c> among them, has <c>batch</c> null.
    /// </summary>
    [Fact]
    public void BatchableVersion2StreamsCarryOneVehicleCommandForVehicleZero()
    {
        using var work = PrepareVehicleWork(seeds: "1-2");
        var entries = Entries(ReadJson(work.Combine(ManifestFile)), "streams", ManifestFile);
        var batched = new List<string>();
        foreach (var entry in entries)
        {
            var name = Text(entry, "name", "a manifest stream");
            var label = $"manifest stream {name}";
            var bytes = ReadWorkFile(work.Path, Text(entry, "file", label), label);
            var stream = RecordedStream.Decode(bytes);
            var batchable = stream.Steps.All(step =>
                step.Commands.Length == 0 && step.VehicleCommands.Length == 1 && step.VehicleCommands[0].VehicleIndex == 0);
            Assert.True(entry.TryGetPropertyValue("batch", out var node), $"{label} has no \"batch\"");
            if (!batchable)
            {
                Assert.True(node is null, $"{label}: batch is {node?.ToJsonString()}, but not every step has exactly one vehicle command, for vehicle index 0, and no character command");
                continue;
            }

            Assert.True(node is JsonObject, $"{label}: batch is null, but every step has one vehicle command, for vehicle index 0, and no character command");
            AssertBatch(work.Path, node!.AsObject(), name, bytes, stream, label);
            batched.Add(name);
        }

        Assert.Contains(FlatAccel30, batched);
        Assert.All(
            new[] { "pile-up", "characters-and-vehicles", "vseed-001", "vseed-002" },
            name => Assert.DoesNotContain(name, batched));
        Assert.Contains(entries, entry => Text(entry, "name", "a manifest stream") == "vseed-002");
    }

    /// <summary>The <c>batch</c> of a batchable version 2 stream: its five members and the four files they name, each the stream's own bytes.</summary>
    private static void AssertBatch(string work, JsonObject batch, string name, byte[] bytes, RecordedStream stream, string label)
    {
        Assert.Equal($"batch/{name}/config.bin", Text(batch, "config", label));
        Assert.Equal($"batch/{name}/vehicle-config.bin", Text(batch, "vehicleConfig", label));
        Assert.Equal($"batch/{name}/initial-state.bin", Text(batch, "initialState", label));
        Assert.Equal($"batch/{name}/commands.bin", Text(batch, "commands", label));
        Assert.Equal(X16(stream.MatchSalt), Text(batch, "matchSalt", label));

        var configLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(ConfigLengthOffsetV2));
        var vehicleConfigLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(VehicleConfigLengthOffsetV2));
        var initialStateLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(InitialStateLengthOffsetV2));
        var config = bytes.AsSpan(HeaderLengthV2, configLength);
        var vehicleConfig = bytes.AsSpan(HeaderLengthV2 + configLength, vehicleConfigLength);
        var initialState = bytes.AsSpan(HeaderLengthV2 + configLength + vehicleConfigLength, initialStateLength);
        Assert.True(ReadWorkFile(work, $"batch/{name}/config.bin", label).AsSpan().SequenceEqual(config), $"{label}: config.bin is not the stream's config block");
        Assert.True(ReadWorkFile(work, $"batch/{name}/vehicle-config.bin", label).AsSpan().SequenceEqual(vehicleConfig), $"{label}: vehicle-config.bin is not the stream's vehicle config block");
        Assert.True(ReadWorkFile(work, $"batch/{name}/initial-state.bin", label).AsSpan().SequenceEqual(initialState), $"{label}: initial-state.bin is not the stream's initial state");

        var commands = new byte[stream.Steps.Count * InputCodec.EncodedSize];
        for (var s = 0; s < stream.Steps.Count; s++)
        {
            var command = stream.Steps[s].VehicleCommands[0].Command;
            Assert.True(
                InputCodec.TryEncode(in command, commands.AsSpan(s * InputCodec.EncodedSize, InputCodec.EncodedSize)),
                $"{label}: steps[{s}]'s vehicle command does not encode");
        }

        var written = ReadWorkFile(work, $"batch/{name}/commands.bin", label);
        Assert.True(
            written.AsSpan().SequenceEqual(commands),
            $"{label}: commands.bin ({written.Length} bytes) is not the stream's {stream.Steps.Count} vehicle commands at {InputCodec.EncodedSize} bytes each");
    }

    /// <summary>
    /// One prepared version 2 work directory entry of <c>streams[]</c> (contracts/vehicles-cli.md#manifest-version-2):
    /// its file, origin and seed, collision data, header values, <c>windowSteps</c>, server records (layout 2, hashing
    /// to the stream's expected hashes of both kinds, and, for a committed stream and <c>vseed-001</c>, equal to
    /// <c>StreamRunner.Run</c> with <paramref name="factory"/>: a generated stream's expected hashes are the server's
    /// own, so one rerun stands for the generated ones and keeps the test's run time to one pass over the rest),
    /// <c>finalHash</c> and server windows. Returns the stream's step count.
    /// </summary>
    private static long AssertStreamEntry(
        string work, JsonObject entry, CommittedStreamFile? committed, int seed, byte[] vehicleWorld, IVehicleEngineFactory factory)
    {
        var name = Text(entry, "name", "a manifest stream");
        var label = $"manifest stream {name}";
        var file = Text(entry, "file", label);
        Assert.Equal($"streams/{name}.mmrs", file);
        var bytes = ReadWorkFile(work, file, label);
        var stream = RecordedStream.Decode(bytes);
        Assert.True(stream.Version == RecordedStream.FormatVersion, $"{label}: stream version {stream.Version}, not 2");
        if (committed is not null)
        {
            Assert.Equal("committed", Text(entry, "origin", label));
            Assert.True(bytes.AsSpan().SequenceEqual(committed.Bytes), $"{label}: {file} is not a copy of simcore/vehicles/streams/fixture/{name}.mmrs");
            Assert.Equal((long)stream.Seed, Number(entry, "seed", label));
        }
        else
        {
            Assert.Equal("generated", Text(entry, "origin", label));
            Assert.Equal((long)seed, Number(entry, "seed", label));
            Assert.True(stream.Seed == (ulong)seed, $"{label}: the header seed is {stream.Seed}, not {seed}");
            Assert.Equal(GeneratedVehicles, stream.VehicleCount);
            int[] rates = [20, 30, 60];
            Assert.Equal(rates[seed % 3], stream.StepHz);
            Assert.Equal(GeneratedSeconds * stream.StepHz, stream.Steps.Count);
        }

        var checksum = X16(stream.CollisionChecksum);
        Assert.Equal(checksum, Text(entry, "collisionChecksum", label));
        var collision = Text(entry, "collision", label);
        Assert.Equal($"collision/{checksum}.mmcd", collision);
        Assert.True(ReadWorkFile(work, collision, label).AsSpan().SequenceEqual(vehicleWorld), $"{label}: {collision} is not a copy of vehicle-world.mmcd");
        Assert.Equal((long)stream.StepHz, Number(entry, "stepRateHz", label));
        Assert.Equal((long)stream.Steps.Count, Number(entry, "steps", label));
        Assert.Equal((long)stream.CharacterCount, Number(entry, "characters", label));
        Assert.Equal((long)stream.VehicleCount, Number(entry, "vehicles", label));
        var windowSteps = (int)System.Math.Ceiling(WindowSeconds * stream.StepHz);
        Assert.Equal((long)windowSteps, Number(entry, "windowSteps", label));

        var serverRecords = Text(entry, "serverRecords", label);
        Assert.Equal($"server/{name}.records", serverRecords);
        var records = ReadWorkFile(work, serverRecords, label);
        if (committed is not null || seed == 1)
        {
            var expectedRecords = StreamRunner.Run(bytes, vehicleWorld, factory);
            Assert.True(
                records.AsSpan().SequenceEqual(expectedRecords),
                $"{label}: {serverRecords} ({records.Length} bytes) is not StreamRunner.Run of the stream with the fixture engine ({expectedRecords.Length} bytes)");
        }

        var parsed = Records(records, label);
        Assert.True(parsed.Count == stream.Steps.Count, $"{label}: {parsed.Count} server records for {stream.Steps.Count} steps");
        for (var s = 0; s < parsed.Count; s++)
        {
            Assert.True(
                parsed[s].Hash == stream.Steps[s].ExpectedHash && parsed[s].V1PartHash == stream.Steps[s].ExpectedV1PartHash,
                $"{label}: step {stream.Steps[s].Step} expects {stream.Steps[s].ExpectedHash:x16} and {stream.Steps[s].ExpectedV1PartHash:x16}; the server hashed {parsed[s].Hash:x16} and {parsed[s].V1PartHash:x16}");
        }

        Assert.Equal(X16(parsed[^1].Hash), Text(entry, "finalHash", label));
        var windows = ReadWorkFile(work, $"server/{name}.windows", label);
        Assert.True(
            windows.AsSpan().SequenceEqual(CutIntoWindows(parsed, windowSteps)),
            $"{label}: server/{name}.windows is not the server's records cut into windows of {windowSteps} steps");
        return stream.Steps.Count;
    }

    /// <summary>
    /// The server's records cut into windows (contracts/engine-adapter.md#runners, research.md R23): from the initial
    /// step S₀ (the first record's step − 1), each window of <paramref name="windowSteps"/> records (fewer at the end)
    /// as <c>u32 startStep | u32 recordCount | records</c>, startStep being S₀, S₀ + W, ….
    /// </summary>
    private static byte[] CutIntoWindows(List<RecordV2> records, int windowSteps)
    {
        var bytes = new List<byte>();
        var head = new byte[8];
        var initialStep = records[0].Step - 1u;
        for (var start = 0; start < records.Count; start += windowSteps)
        {
            var count = System.Math.Min(windowSteps, records.Count - start);
            BinaryPrimitives.WriteUInt32LittleEndian(head, initialStep + (uint)start);
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(4), (uint)count);
            bytes.AddRange(head);
            for (var i = start; i < start + count; i++)
            {
                bytes.AddRange(records[i].Bytes);
            }
        }

        return [.. bytes];
    }

    /// <summary>The manifest's or <c>engine/identity.json</c>'s engine identity: <c>engine</c>, <c>release</c> and <c>fingerprint</c> (16 lowercase hex digits).</summary>
    private static void AssertEngine(JsonObject engine, EngineIdentity identity, string label)
    {
        Assert.Equal(EngineCatalog.Fixture, Text(engine, "engine", label));
        Assert.Equal(identity.Release, Text(engine, "release", label));
        Assert.Equal(X16(identity.Fingerprint), Text(engine, "fingerprint", label));
    }

    /// <summary>No file in the work directory was last written after <c>manifest.json</c>.</summary>
    private static void AssertManifestWrittenLast(string work)
    {
        var manifest = Path.Combine(work, ManifestFile);
        var manifestTime = File.GetLastWriteTimeUtc(manifest);
        foreach (var file in Directory.GetFiles(work, "*", SearchOption.AllDirectories))
        {
            var time = File.GetLastWriteTimeUtc(file);
            Assert.True(
                file == manifest || time <= manifestTime,
                $"{Path.GetRelativePath(work, file)} was last written at {time:O}, after {ManifestFile} at {manifestTime:O}");
        }
    }

    /// <summary>
    /// Rows of <see cref="APrepareThatCannotRunExitsTwoAndWritesNothing"/>: the case, and the stderr line it must print
    /// (<c>&lt;dir&gt;</c> standing for the row's temporary directory), exactly, or as the line's start when it ends with
    /// <c>…</c>.
    /// </summary>
    public static TheoryData<string, string> RefusedPrepares => new()
    {
        { "work-is-a-file", "agreement prepare: --work <dir>/work: the path is a file, not a directory" },
        { "seeds-not-a-range", "agreement prepare: --seeds abc: give <first>-<last>, one number or none, with 1 <= first <= last <= 999" },
        { "engine-not-built", EngineCatalog.RapierNotBuilt },
        { "streams-missing", "agreement prepare: --streams <dir>/no-streams: the directory does not exist" },
        { "content-missing", "agreement prepare: content <dir>/no-content: …" },
        { "config-invalid", "agreement prepare: the configuration <dir>/config.json is invalid" },
        { "selection-config-invalid", "agreement prepare: <dir>/selection.json: …" },
        { "stream-named-as-generated", "agreement prepare: --streams <dir>/streams: vseed-001.mmrs: the stream name vseed-001 is also the name of a stream --seeds 1 generates" },
        { "modes-without-engine", "agreement prepare: --modes aot: --modes takes --engine; a work directory prepared without --engine has 015's builds" },
        { "selection-config-without-engine", "agreement prepare: --selection-config <dir>/selection.json: --selection-config takes --engine" },
    };

    /// <summary>
    /// contracts/vehicles-cli.md#changed-015-commands (<c>agreement prepare --engine</c> refuses before anything is written,
    /// exit 2; tasks.md T134, run in process with the repository as the one it reads): Given the row's input, a
    /// <c>--work</c> that is a file, a <c>--seeds</c> that is not a range, an engine that is not built, a <c>--streams</c> or
    /// <c>--content</c> folder that does not exist, a configuration or selection configuration that is not valid (an empty
    /// JSON object), a committed stream named as a stream <c>--seeds 1</c> generates, or, without <c>--engine</c>, a
    /// <c>--modes</c> or <c>--selection-config</c>, which only <c>--engine</c> takes, When <c>agreement prepare</c> runs,
    /// Then it exits 2, prints nothing on stdout, prints the row's line on stderr, and the work directory does not exist
    /// (or, for the row whose <c>--work</c> is a file, is still that file).
    /// </summary>
    [Theory]
    [MemberData(nameof(RefusedPrepares))]
    public void APrepareThatCannotRunExitsTwoAndWritesNothing(string caseName, string line)
    {
        using var directory = TempDirectories.Create("agreement-prepare-refused");
        var work = directory.Combine("work");
        var streams = RepoPaths.Combine("simcore", "vehicles", "streams", EngineCatalog.Fixture);
        string? content = null;
        string[] extra = [];
        var seeds = "none";
        var engine = EngineCatalog.Fixture;
        var withEngine = true;
        switch (caseName)
        {
            case "work-is-a-file":
                File.WriteAllText(work, "a file in the way\n");
                break;
            case "seeds-not-a-range":
                seeds = "abc";
                break;
            case "engine-not-built":
                engine = EngineCatalog.Rapier;
                break;
            case "streams-missing":
                streams = directory.Combine("no-streams");
                break;
            case "content-missing":
                content = directory.Combine("no-content");
                break;
            case "config-invalid":
                File.WriteAllText(directory.Combine("config.json"), "{}\n");
                extra = ["--config", directory.Combine("config.json")];
                break;
            case "selection-config-invalid":
                File.WriteAllText(directory.Combine("selection.json"), "{}\n");
                extra = ["--selection-config", directory.Combine("selection.json")];
                break;
            case "stream-named-as-generated":
                streams = directory.Combine("streams");
                Directory.CreateDirectory(streams);
                var committed = RepoPaths.ReadAllBytes("simcore", "vehicles", "streams", EngineCatalog.Fixture, FlatAccel30 + ".mmrs");
                File.WriteAllBytes(Path.Combine(streams, FlatAccel30 + ".mmrs"), committed);
                File.WriteAllBytes(Path.Combine(streams, "vseed-001.mmrs"), committed);
                seeds = "1";
                break;
            case "modes-without-engine":
                withEngine = false;
                extra = ["--modes", "aot"];
                break;
            case "selection-config-without-engine":
                withEngine = false;
                extra = ["--selection-config", directory.Combine("selection.json")];
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown row.");
        }

        // An option the row gives replaces PrepareArgs' value of it, so the row's value is the only one.
        string[] args = withEngine
            ? Replace(PrepareArgs(work, seeds, engine: engine, streams: streams, content: content), extra)
            : ["agreement", "prepare", "--work", work, .. extra];

        var (exit, stdout, stderr) = SimcoreCli.RunInProcess(args);

        var label = $"{caseName}: simcore {string.Join(' ', args)} (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 2, $"{label}: exit {exit}, not 2");
        Assert.Equal(string.Empty, stdout);
        var expected = line.Replace("<dir>", directory.Path, StringComparison.Ordinal);
        if (expected.EndsWith('…'))
        {
            Assert.Contains(stderr.Split('\n'), l => l.StartsWith(expected[..^1], StringComparison.Ordinal));
        }
        else
        {
            Assert.Contains(expected, stderr.Split('\n'));
        }

        if (caseName == "work-is-a-file")
        {
            Assert.Equal("a file in the way\n", File.ReadAllText(work));
        }
        else
        {
            Assert.False(Directory.Exists(work) || File.Exists(work), $"{label}: {work} was written");
        }
    }

    /// <summary><paramref name="args"/> with each option of <paramref name="options"/> (pairs of name and value) replacing its value.</summary>
    private static string[] Replace(string[] args, string[] options)
    {
        var replaced = args.ToArray();
        for (var o = 0; o < options.Length; o += 2)
        {
            var at = Array.IndexOf(replaced, options[o]);
            if (at < 0)
            {
                replaced = [.. replaced, options[o], options[o + 1]];
            }
            else
            {
                replaced[at + 1] = options[o + 1];
            }
        }

        return replaced;
    }

    /// <summary>
    /// The arguments of <c>simcore agreement prepare --engine &lt;engine&gt;</c>: <c>--work</c>, <c>--seeds</c>, then
    /// <c>--streams</c>, <c>--content</c>, <c>--config</c> and <c>--selection-config</c>, each the committed
    /// <c>simcore/vehicles/</c> path unless given, then <c>--modes</c> and <c>--fault</c> when given.
    /// </summary>
    private static string[] PrepareArgs(
        string work, string seeds, string? modes = null, string? fault = null, string engine = EngineCatalog.Fixture, string? streams = null, string? content = null)
    {
        var args = new List<string>
        {
            "agreement", "prepare",
            "--engine", engine,
            "--work", work,
            "--seeds", seeds,
            "--streams", streams ?? RepoPaths.Combine("simcore", "vehicles", "streams", engine),
            "--content", content ?? RepoPaths.Combine("simcore", "vehicles", "content"),
            "--config", RepoPaths.Combine("simcore", "vehicles", "config", "default.json"),
            "--selection-config", RepoPaths.Combine("simcore", "vehicles", "selection.json"),
        };
        if (modes is not null)
        {
            args.AddRange(["--modes", modes]);
        }

        if (fault is not null)
        {
            args.AddRange(["--fault", fault]);
        }

        return [.. args];
    }

    /// <summary>Runs <c>agreement prepare --engine fixture</c> into the <c>work</c> folder of a unique temp directory, asserts it exits 0, and returns the work directory.</summary>
    private static PreparedWork PrepareVehicleWork(string seeds = "1", string? modes = null)
    {
        var root = TempDirectories.Create("agreement-prepare-vehicles");
        try
        {
            var work = root.Combine("work");
            var (exit, stdout, stderr) = SimcoreCli.RunInProcess(PrepareArgs(work, seeds, modes: modes));
            Assert.True(exit == 0, $"agreement prepare --engine fixture --seeds {seeds} --modes {modes ?? "(default)"} exited {exit}, expected 0; stdout: {stdout}; stderr: {stderr}");
            return new PreparedWork(root, work);
        }
        catch
        {
            root.Dispose();
            throw;
        }
    }

    /// <summary>A <c>--modes aot</c> version 2 work directory with <c>node-aot</c> and <c>chromium-worker-aot</c> written equal to the server.</summary>
    private static PreparedWork Version2Work()
    {
        var work = PrepareVehicleWork(modes: "aot");
        try
        {
            WriteBuild(work, "node-aot");
            WriteBuild(work, "chromium-worker-aot");
            return work;
        }
        catch
        {
            work.Dispose();
            throw;
        }
    }

    /// <summary>A 015 work directory (manifest version 1) with 015's three required builds written equal to the server.</summary>
    private static PreparedWork Version1Work()
    {
        var work = WorkDirectories.Prepare();
        try
        {
            foreach (var build in Required015Builds)
            {
                WorkDirectories.WriteBuild(work.Path, build);
            }

            return work;
        }
        catch
        {
            work.Dispose();
            throw;
        }
    }

    /// <summary>Writes <c>&lt;work&gt;/&lt;build&gt;/</c> as a build equal to the server: a copy of every file of <c>server/</c> (records, windows and table results).</summary>
    private static void WriteBuild(PreparedWork work, string build)
    {
        var folder = Directory.CreateDirectory(work.Combine(build)).FullName;
        var files = Directory.GetFiles(work.Combine("server"));
        Array.Sort(files, StringComparer.Ordinal);
        Assert.NotEmpty(files);
        foreach (var source in files)
        {
            File.Copy(source, Path.Combine(folder, Path.GetFileName(source)));
        }
    }

    /// <summary>The number of streams in the work directory's manifest and the sum of their <c>steps</c>.</summary>
    private static (int Streams, long Steps) Totals(PreparedWork work)
    {
        var entries = Entries(ReadJson(work.Combine(ManifestFile)), "streams", ManifestFile);
        return (entries.Length, entries.Sum(entry => Number(entry, "steps", "a manifest stream")));
    }

    /// <summary>The fixture's committed streams folder, <c>simcore/vehicles/streams/fixture</c>.</summary>
    private static string FixtureStreams() => RepoPaths.Combine("simcore", "vehicles", "streams", "fixture");

    /// <summary>Every committed <c>simcore/vehicles/streams/fixture/*.mmrs</c>, read through <see cref="RepoPaths"/>, in ordinal name order.</summary>
    private static List<CommittedStreamFile> CommittedStreams()
    {
        var names = Directory.GetFiles(FixtureStreams(), "*.mmrs").Select(path => Path.GetFileNameWithoutExtension(path)).ToList();
        names.Sort(StringComparer.Ordinal);
        return names.ConvertAll(name => new CommittedStreamFile(name, CommittedStream(name)));
    }

    /// <summary>The committed fixture stream <paramref name="name"/>'s bytes, read through <see cref="RepoPaths"/>.</summary>
    private static byte[] CommittedStream(string name) => RepoPaths.ReadAllBytes("simcore", "vehicles", "streams", "fixture", name + ".mmrs");

    /// <summary>The committed <c>simcore/vehicles/content/vehicle-world.mmcd</c>, read through <see cref="RepoPaths"/>.</summary>
    private static byte[] VehicleWorldFile() => RepoPaths.ReadAllBytes("simcore", "vehicles", "content", "vehicle-world.mmcd");

    /// <summary>The fixture engine's identity from its committed pin file, with no fault.</summary>
    private static EngineIdentity FixtureIdentity() => EngineCatalog.Identity(EngineCatalog.Fixture, RepoPaths.Root);

    /// <summary>The fixture engine's server factory from its committed pin file, with no fault.</summary>
    private static IVehicleEngineFactory FixtureFactory() => EngineCatalog.Create(EngineCatalog.Fixture, RepoPaths.Root);

    /// <summary>Every layout 2 record in <paramref name="records"/>, which must fill the bytes exactly.</summary>
    private static List<RecordV2> Records(byte[] records, string what)
    {
        var list = new List<RecordV2>();
        var offset = 0;
        while (offset < records.Length)
        {
            var whole = StepRecord.TryRead(records.AsSpan(offset), Layout2, out var step, out _, out var hash, out var v1PartHash, out var length);
            Assert.True(whole, $"{what}: the bytes at {offset} are not a whole layout 2 record");
            list.Add(new RecordV2(step, hash, v1PartHash, records.AsSpan(offset, length).ToArray()));
            offset += length;
        }

        return list;
    }

    /// <summary>The bytes of the work directory file at the manifest-relative <paramref name="relative"/> path, which must exist.</summary>
    private static byte[] ReadWorkFile(string work, string relative, string label)
    {
        var path = Path.Combine(work, relative.Replace('/', Path.DirectorySeparatorChar));
        Assert.True(File.Exists(path), $"{label}: {relative} does not exist in the work directory");
        return File.ReadAllBytes(path);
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

    private static JsonObject Child(JsonObject obj, string key, string label) => Member(obj, key, label).AsObject();

    /// <summary>The objects of the array <paramref name="key"/>.</summary>
    private static JsonObject[] Entries(JsonObject obj, string key, string label) =>
        [.. Member(obj, key, label).AsArray().Select(item => item!.AsObject())];

    /// <summary>The strings of the array <paramref name="key"/>.</summary>
    private static string[] Strings(JsonObject obj, string key, string label) =>
        [.. Member(obj, key, label).AsArray().Select(item => item!.GetValue<string>())];

    /// <summary>Asserts <paramref name="key"/> is present and JSON <c>null</c>.</summary>
    private static void AssertJsonNull(JsonObject obj, string key, string label)
    {
        Assert.True(obj.TryGetPropertyValue(key, out var value), $"{label} has no \"{key}\"");
        Assert.True(value is null, $"{label}.{key} is {value?.ToJsonString()}, not null");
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

    /// <summary>A committed fixture stream: its name and its file's bytes.</summary>
    private sealed record CommittedStreamFile(string Name, byte[] Bytes);

    /// <summary>One layout 2 record: its step, both hashes and its whole bytes.</summary>
    private sealed record RecordV2(uint Step, ulong Hash, ulong V1PartHash, byte[] Bytes);
}
