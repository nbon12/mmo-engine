using System.Buffers;
using System.Buffers.Binary;
using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Cli.Agreement;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.Vehicles.Fixture;
using MmoEngine.SimCore.Vehicles.Selection.Config;
using MmoEngine.SimCore.Vehicles.Server;
using Serilog;

namespace MmoEngine.SimCore.Cli.Commands;

/// <summary>
/// <c>agreement prepare</c> and <c>agreement compare</c> (FR-026 server half, US2 scenarios 4 and 5;
/// specs/015-shared-simulation-core/contracts/simcore-cli.md#agreement-prepare, #agreement-compare,
/// #agreement-work-directory and #manifestjson). <c>prepare</c> runs every committed stream through the
/// server build and checks its expected hashes, generates the <c>seed-&lt;nnn&gt;</c> streams, and writes the
/// work directory every build runs from, with <c>manifest.json</c> last. <c>compare</c> compares every build
/// folder with the server's records and table results, prints one line per known build and each diverged
/// build's first report, and writes <c>report/</c>. An empty or whitespace-only path option of either command
/// is refused when the command line is parsed (<see cref="PathOptions"/>), exit 2.
/// </summary>
/// <remarks>
/// 016 (specs/016-vehicle-physics-selection/contracts/vehicles-cli.md#changed-015-commands): <c>prepare --engine</c>
/// writes a vehicle work directory with manifest version 2 (<see cref="PrepareVehicles"/>), and <c>compare</c> reads
/// manifest version 1 or 2, a version 2 work directory reporting its modes' required builds, comparing layout 2
/// records and the builds' windows, and taking <c>--compare full|v1-part</c>. Without <c>--engine</c>, and for a
/// version 1 work directory, both commands are 015's.
/// </remarks>
internal static class AgreementCommand
{
    /// <summary>The default <c>--seeds</c>, the 50 seeds CI generates (FR-026, SC-001).</summary>
    public const string DefaultSeeds = "1-50";

    /// <summary>The largest seed <c>--seeds</c> accepts.</summary>
    public const int MaxSeed = 999;

    /// <summary>
    /// <c>--seeds none</c> with <c>--engine</c> (016): no generated stream, so the work directory holds the committed
    /// streams only and its manifest's <c>seeds</c> is the empty range <c>{ first: 1, last: 0 }</c>. The selection's status
    /// inputs prepare with it, since their agreement phase runs <c>flat-accel-30hz</c> only.
    /// </summary>
    public const string NoSeeds = "none";

    /// <summary>The perturbation's stream, whose copies are also the refusal fixtures.</summary>
    public const string PerturbationStream = "flat-run-30hz";

    /// <summary>The field a one-ulp perturbation changes (SC-002).</summary>
    public const string PerturbationField = "characters[0].position.x";

    /// <summary>The collision file the generated streams run on, in <c>--content</c>.</summary>
    public const string TestWorldFile = "test-world.mmcd";

    /// <summary>A vehicle work directory's perturbation stream, whose copies are also its refusal fixtures (016).</summary>
    public const string VehiclePerturbationStream = "flat-accel-30hz";

    /// <summary>The step of <see cref="VehiclePerturbationStream"/> the one-ulp perturbation changes (SC-004).</summary>
    public const uint VehiclePerturbationStep = 15;

    /// <summary>The field a vehicle stream's one-ulp perturbation changes (SC-004).</summary>
    public const string VehiclePerturbationField = "vehicles[0].position.x";

    /// <summary>The collision file the generated vehicle streams run on, in <c>--content</c> (016).</summary>
    public const string VehicleWorldFile = "vehicle-world.mmcd";

    /// <summary><c>--compare</c>'s values: the whole records, the default, or the version 1 part only (016).</summary>
    public const string CompareFull = "full";

    /// <inheritdoc cref="CompareFull"/>
    public const string CompareV1Part = "v1-part";

    /// <summary>The step <c>browser-hidden-accumulator</c> perturbs in the window restarted at step 15 (data-model.md, Fixture engine and fault table).</summary>
    private const uint HiddenAccumulatorStep = 16;

    private const string StreamExtension = ".mmrs";

    /// <summary>The version 2 header's length and its <c>configLength</c>, <c>vehicleConfigLength</c> and <c>initialStateLength</c> offsets.</summary>
    private const int HeaderLengthV2 = 116;

    private const int ConfigLengthOffsetV2 = 92;

    private const int VehicleConfigLengthOffsetV2 = 96;

    private const int InitialStateLengthOffsetV2 = 100;

    /// <summary>The offset of a recorded stream header's <c>u16 version</c>, after the 4-byte magic, in both versions.</summary>
    private const int StreamVersionOffset = 4;

    private static readonly JsonWriterOptions IdentityWriterOptions = new() { Indented = true, NewLine = "\n" };

    private const string PrepareName = "agreement prepare";

    /// <summary>The <c>agreement</c> command with its <c>prepare</c> and <c>compare</c> subcommands.</summary>
    public static Command Create(TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        ArgumentNullException.ThrowIfNull(logger);

        var prepareWork = PathOptions.RequireNonEmpty(new Option<string>("--work") { Description = "The work directory to write: it must not exist or must be empty.", Required = true });
        var seeds = new Option<string>("--seeds") { Description = "The generated seeds: <first>-<last> or one number, 1 to 999; with --engine also none.", DefaultValueFactory = _ => DefaultSeeds };
        var streams = PathOptions.RequireNonEmpty(new Option<string>("--streams") { Description = $"The committed streams folder; {StreamsCommand.DefaultStreams}, or {StreamsCommand.VehicleStreamsRoot}/<engine> with --engine." });
        var content = PathOptions.RequireNonEmpty(new Option<string>("--content") { Description = $"The folder of collision files; {StreamsCommand.DefaultContent}, or {StreamsCommand.DefaultVehicleContent} with --engine." });
        var config = PathOptions.RequireNonEmpty(new Option<string>("--config") { Description = $"The configuration of the generated streams and the tables; {StreamsCommand.DefaultConfig}, or {StreamsCommand.DefaultVehicleConfig} with --engine." });
        var engine = VehiclesCommand.EngineOption(required: false);
        var modes = new Option<string>("--modes") { Description = $"With --engine: the build modes whose required builds compare reports, comma-separated, in this order: {string.Join(',', BuildNames.Modes)} (the default)." };
        var selection = PathOptions.RequireNonEmpty(new Option<string>("--selection-config") { Description = $"With --engine: the selection configuration; {VehiclesCommand.DefaultSelectionConfig}." });
        var fault = new Option<string>("--fault") { Description = $"With --engine {EngineCatalog.Fixture}: an identity-preserving browser fault, {string.Join(" or ", EngineIdentityFingerprint.IdentityPreservingFaults)}, written as the manifest's injectedFault." };
        var prepare = new Command("prepare", "Writes the agreement work directory and the server build's records.")
        {
            prepareWork,
            seeds,
            streams,
            content,
            config,
            engine,
            modes,
            selection,
            fault,
        };
        prepare.SetAction(parse =>
        {
            var name = parse.GetValue(engine);
            return Prepare(
                new PrepareOptions(
                    parse.GetValue(prepareWork)!,
                    parse.GetValue(seeds)!,
                    parse.GetValue(streams) ?? (name is null ? StreamsCommand.DefaultStreams : CommandContext.InRepository(StreamsCommand.VehicleStreams(name))),
                    parse.GetValue(content) ?? (name is null ? StreamsCommand.DefaultContent : CommandContext.InRepository(StreamsCommand.DefaultVehicleContent)),
                    parse.GetValue(config) ?? (name is null ? StreamsCommand.DefaultConfig : CommandContext.InRepository(StreamsCommand.DefaultVehicleConfig)))
                {
                    Engine = name,
                    Modes = parse.GetValue(modes),
                    SelectionConfig = parse.GetValue(selection),
                    Fault = parse.GetValue(fault),
                },
                stdout,
                stderr,
                logger);
        });

        var compareWork = PathOptions.RequireNonEmpty(new Option<string>("--work") { Description = "The prepared work directory.", Required = true });
        var require = new Option<string>("--require")
        {
            Description = $"The builds that must have run, comma-separated; {BuildNames.DefaultRequire} for a manifest version 1 work directory, every required build of its modes for version 2.",
        };
        var summary = PathOptions.RequireNonEmpty(new Option<string>("--summary") { Description = "A Markdown file to append the summary section to." });
        var compareMode = new Option<string>("--compare")
        {
            Description = $"{CompareFull}, the whole records, or {CompareV1Part}, only each state's version 1 part and its v1PartHash (manifest version 2 only).",
            DefaultValueFactory = _ => CompareFull,
        };
        compareMode.AcceptOnlyFromAmong(CompareFull, CompareV1Part);
        var compare = new Command("compare", "Compares every build's records with the server's.")
        {
            compareWork,
            require,
            summary,
            compareMode,
        };
        compare.SetAction(parse => Compare(
            parse.GetValue(compareWork)!,
            parse.GetValue(require),
            parse.GetValue(summary),
            parse.GetValue(compareMode) == CompareV1Part ? CompareMode.V1Part : CompareMode.Full,
            stdout,
            logger));

        var runWork = PathOptions.RequireNonEmpty(new Option<string>("--work") { Description = "The prepared vehicle work directory (manifest version 2).", Required = true });
        var build = new Option<string>("--build") { Description = "The required build to run: one of the build modes' required builds.", Required = true };
        var runBuild = new Command("run-build", "Runs one required build of a prepared vehicle work directory in this process (the selection run's runner until the browser runners).")
        {
            runWork,
            build,
        };
        runBuild.SetAction(parse => RunBuild(parse.GetValue(runWork)!, parse.GetValue(build)!, stdout, stderr, logger));

        return new Command("agreement", "The agreement suite's work directory and comparison.") { prepare, compare, runBuild };
    }

    private const string RunBuildName = "agreement run-build";

    /// <summary>
    /// <c>agreement run-build --work &lt;dir&gt; --build &lt;build&gt;</c> (016, contracts/vehicles-cli.md#vehicles-select-run):
    /// runs one required build of a prepared vehicle work directory in this process
    /// (<see cref="Vehicles.Selection.Orchestration.InProcessAgreementRunner.RunBuild"/>), writing
    /// <c>&lt;work&gt;/&lt;build&gt;/</c>, and prints <c>&lt;build&gt;: &lt;n&gt; streams run</c>. A Bepu work directory checks
    /// the vector pin first (research R8), printing the guard's message. Exit 0 when the build ran; 2 with an
    /// <c>agreement run-build: </c> line (or the guard's) when it cannot: a <c>--build</c> that is no mode's required build, a
    /// work directory with no readable version 2 manifest, an engine this process cannot build, or a file it cannot read
    /// or write.
    /// </summary>
    internal static int RunBuild(string work, string build, TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        var builds = BuildNames.VehicleRequired.Values.SelectMany(required => required).ToArray();
        if (!builds.Contains(build, StringComparer.Ordinal))
        {
            stderr.Write($"{RunBuildName}: --build {build}: give one of {string.Join(", ", builds)}\n");
            return CliExitCodes.Usage;
        }

        string engine;
        int streamCount;
        try
        {
            using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(work, "manifest.json")));
            var root = manifest.RootElement;
            if (!root.TryGetProperty("formatVersion", out var version) || version.ValueKind != JsonValueKind.Number || version.GetInt32() != 2)
            {
                stderr.Write($"{RunBuildName}: --work {work}: manifest.json is not a vehicle work directory's (manifest format version 2)\n");
                return CliExitCodes.Usage;
            }

            engine = Vehicles.Selection.Orchestration.InProcessAgreementRunner.ManifestEngine(work);
            streamCount = root.GetProperty("streams").GetArrayLength();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            stderr.Write($"{RunBuildName}: --work {work}: manifest.json cannot be read ({ex.Message})\n");
            return CliExitCodes.Usage;
        }

        if (string.Equals(engine, EngineCatalog.Bepu, StringComparison.Ordinal))
        {
            try
            {
                VectorWidthGuard.Require128();
            }
            catch (InvalidOperationException ex)
            {
                stderr.Write($"{ex.Message}\n");
                return CliExitCodes.Usage;
            }
        }

        try
        {
            Vehicles.Selection.Orchestration.InProcessAgreementRunner.RunBuild(work, build, CommandContext.RepositoryRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            stderr.Write($"{RunBuildName}: {build}: {ex.Message}\n");
            return CliExitCodes.Usage;
        }

        stdout.Write(string.Create(CultureInfo.InvariantCulture, $"{build}: {streamCount} streams run\n"));
        logger.Information("Ran {Build} of the {Engine} work directory {Work}: {Streams} streams", build, engine, work, streamCount);
        return CliExitCodes.Success;
    }

    /// <summary>
    /// <c>agreement prepare</c> (contracts/simcore-cli.md#agreement-prepare). It refuses, before anything is
    /// written and with exit 2: a <c>--work</c> that is a file or a non-empty directory, a bad
    /// <c>--seeds</c>, a missing <c>--streams</c> folder, a refused <c>--content</c>, an invalid
    /// <c>--config</c>, and a committed stream whose name breaks the manifest's name rule or is the name of a
    /// stream <c>--seeds</c> generates. It then runs every committed stream as <c>streams verify</c> does (a
    /// divergence prints its report and exits 1; a refusal or NotComparable prints its line and exits 2),
    /// generates and runs the seeds, and only then writes, in the contract's order: the streams, the
    /// collision files, the server records, the batch inputs, the refusals, the tables and, last,
    /// <c>manifest.json</c>.
    /// </summary>
    internal static int Prepare(PrepareOptions options, TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Engine is not null)
        {
            return PrepareVehicles(options, stdout, stderr, logger);
        }

        if (VehicleOnlyOption(options) is { } vehicleOnly)
        {
            stderr.Write($"{PrepareName}: {vehicleOnly}\n");
            return CliExitCodes.Usage;
        }

        if (WorkProblem(options.Work) is { } workProblem)
        {
            stderr.Write($"{PrepareName}: --work {options.Work}: {workProblem}\n");
            return CliExitCodes.Usage;
        }

        if (!TryParseSeeds(options.Seeds, out var firstSeed, out var lastSeed))
        {
            stderr.Write($"{PrepareName}: --seeds {options.Seeds}: give <first>-<last> or one number, with 1 <= first <= last <= {MaxSeed}\n");
            return CliExitCodes.Usage;
        }

        if (!Directory.Exists(options.Streams))
        {
            stderr.Write($"{PrepareName}: --streams {options.Streams}: the directory does not exist\n");
            return CliExitCodes.Usage;
        }

        if (!ContentFiles.TryLoadAll(options.Content, PrepareName, stderr, out var contentNames, out var worlds, out var contentFiles))
        {
            return CliExitCodes.Usage;
        }

        var load = SimConfigJson.Load(options.Config);
        var configErrors = load.Config is null ? load.Errors : SimConfigValidator.Errors(load.Config);
        if (configErrors.Count > 0)
        {
            stderr.Write($"{PrepareName}: the configuration {options.Config} is invalid\n");
            foreach (var error in configErrors)
            {
                stderr.Write($"{error.Path}: {error.Message}\n");
            }

            return CliExitCodes.Usage;
        }

        try
        {
            return Prepare(options, firstSeed, lastSeed, load.Config!, contentNames, worlds, contentFiles, stdout, stderr, logger);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stderr.Write($"{PrepareName}: --work {options.Work}: the work directory cannot be written ({ex.Message})\n");
            return CliExitCodes.Usage;
        }
    }

    /// <summary>
    /// <c>agreement compare</c> (contracts/simcore-cli.md#agreement-compare): refuses an unknown
    /// <c>--require</c> build, a missing or unreadable manifest, a missing or refused file of the server's
    /// (named by its work-directory path), and a manifest from another rules revision or format version
    /// (NotComparable), all with exit 2; compares every known build; prints one line per build,
    /// each diverged build's first report and the outcome; writes <c>report/</c> and the summary. Exit 2 when
    /// a required build did not run, else 1 when any build diverged, else 0.
    /// </summary>
    /// <remarks>
    /// A manifest version 2 work directory (016) is NotComparable also for another vehicle rules revision, other
    /// version 2 formats or another engine identity than this build's (<see cref="EngineCatalog.Identity"/> of the
    /// manifest's engine, from the working directory's pin file); its <c>--require</c> is read against its modes'
    /// required builds after the manifest, and defaults to all of them; each <c>streams[]</c> file is then opened as
    /// <c>streams verify</c> opens it, one of another format version, rules revision, vehicle rules revision or engine
    /// identity printing <c>NOT COMPARABLE stream &lt;name&gt;: &lt;detail&gt;</c>; and its builds' windows are compared
    /// too. A version 1 work directory, or one whose manifest cannot be read, takes 015's path, <c>--require</c> first.
    /// </remarks>
    internal static int Compare(string work, string? require, string? summary, CompareMode mode, TextWriter stdout, ILogger logger)
    {
        var directory = new WorkDirectory(work);
        IReadOnlyList<string> required = [];
        string unknown;
        if (PeekFormatVersion(directory) != AgreementManifest.VehicleFormatVersion
            && !BuildNames.TryParseRequire(require ?? BuildNames.DefaultRequire, out required, out unknown))
        {
            return CannotRun(stdout, $"--require names the unknown build {unknown}; the known builds are {string.Join(", ", BuildNames.Known)}");
        }

        AgreementResult result;
        try
        {
            var manifestPath = directory.FullPath(WorkDirectory.ManifestFile);
            if (!File.Exists(manifestPath))
            {
                return CannotRun(stdout, $"{WorkDirectory.ManifestFile} does not exist in {work}");
            }

            using var document = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
            var versions = AgreementManifest.ReadVersions(document.RootElement);
            var thisBuild = versions.Engine is { } recorded ? ThisBuildIdentity(recorded.Engine) : null;
            var differences = versions.Differences(thisBuild is { } identity ? Describe(versions.Engine!.Engine, identity) : null);
            if (differences.Count > 0)
            {
                foreach (var difference in differences)
                {
                    stdout.Write($"NOT COMPARABLE work {work}: {difference}\n");
                }

                stdout.Write("agreement: not comparable\n");
                return CliExitCodes.Usage;
            }

            var manifest = AgreementManifest.Read(document.RootElement);
            if (manifest.Vehicles is { } vehicles)
            {
                var known = BuildNames.RequiredFor(vehicles.Modes);
                if (!BuildNames.TryParseRequire(require ?? string.Join(',', known), known, out required, out unknown))
                {
                    return CannotRun(stdout, $"--require names the unknown build {unknown}; the known builds are {string.Join(", ", known)}");
                }

                var notComparable = NotComparableStreams(directory, manifest, thisBuild!.Value);
                if (notComparable.Count > 0)
                {
                    foreach (var line in notComparable)
                    {
                        stdout.Write(line);
                        stdout.Write('\n');
                    }

                    stdout.Write("agreement: not comparable\n");
                    return CliExitCodes.Usage;
                }
            }

            result = AgreementComparison.Compare(directory, manifest, required, mode);
        }
        catch (JsonException ex)
        {
            return CannotRun(stdout, $"{WorkDirectory.ManifestFile} is not valid JSON ({ex.Message})");
        }
        catch (InvalidDataException ex)
        {
            return CannotRun(stdout, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return CannotRun(stdout, ex.Message);
        }

        foreach (var build in result.Builds)
        {
            stdout.Write(BuildLine(build, result));
            stdout.Write('\n');
        }

        foreach (var build in result.Builds.Where(build => build.Status == BuildStatus.Diverged))
        {
            stdout.Write(AgreementReport.FirstReport(build));
            stdout.Write('\n');
        }

        var notRun = result.Builds.Where(build => build.Required && build.Status == BuildStatus.NotRun).Select(build => build.Build).ToArray();
        var diverged = result.Builds.Count(build => build.Status == BuildStatus.Diverged);
        var (outcome, outcomeLine, exit) = notRun.Length > 0
            ? ("CannotRun", $"agreement: cannot run: required build{(notRun.Length == 1 ? string.Empty : "s")} {string.Join(", ", notRun)} did not run", CliExitCodes.Usage)
            : diverged > 0
                ? ("Diverged", "agreement: diverged", CliExitCodes.Failed)
                : ("Match", "agreement: match", CliExitCodes.Success);
        try
        {
            AgreementReport.Write(directory, result, required, outcome);
            if (summary is not null)
            {
                AgreementReport.AppendSummary(summary, AgreementReport.Summary(result, outcomeLine));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return CannotRun(stdout, $"the report cannot be written ({ex.Message})");
        }

        stdout.Write(outcomeLine);
        stdout.Write('\n');
        logger.Information(
            "Compared {Streams} streams in {Work}: {Outcome}, {Diverged} builds diverged, {NotRun} required builds did not run",
            result.Streams,
            work,
            outcome,
            diverged,
            notRun.Length);
        return exit;
    }

    /// <summary>
    /// Steps 1 to 8 of contracts/simcore-cli.md#agreement-prepare, once the arguments, the content and the
    /// configuration are accepted, after the committed streams' names. Nothing is written until every stream
    /// has run.
    /// </summary>
    private static int Prepare(
        PrepareOptions options,
        int firstSeed,
        int lastSeed,
        SimConfig config,
        IReadOnlyList<string> contentNames,
        IReadOnlyList<CollisionWorld> worlds,
        IReadOnlyList<byte[]> contentFiles,
        TextWriter stdout,
        TextWriter stderr,
        ILogger logger)
    {
        // Every committed stream's name, before any stream runs: the manifest's name rule, and no generated stream's name.
        var paths = StreamsCommand.StreamPaths(options.Streams);
        var generatedNames = new HashSet<string>(StringComparer.Ordinal);
        for (var seed = firstSeed; seed <= lastSeed; seed++)
        {
            generatedNames.Add(StreamGenerator.NameFor(seed));
        }

        var badNames = 0;
        foreach (var path in paths)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            var problem = !AgreementManifest.IsStreamName(name)
                ? $"the stream name {name} is not lowercase letters, digits and hyphens, other than tables"
                : generatedNames.Contains(name) ? $"the stream name {name} is also the name of a stream --seeds {options.Seeds} generates" : null;
            if (problem is not null)
            {
                stderr.Write($"{PrepareName}: --streams {options.Streams}: {Path.GetFileName(path)}: {problem}\n");
                badNames++;
            }
        }

        if (badNames > 0)
        {
            return CliExitCodes.Usage;
        }

        // 1: every committed stream, run and checked as streams verify does.
        var committed = new List<StreamsCommand.VerifiedStream>();
        var (diverged, refused) = (0, 0);
        foreach (var path in paths)
        {
            var verified = StreamsCommand.VerifyStream(Path.GetFileNameWithoutExtension(path), path, worlds);
            if (verified.Outcome == StreamsCommand.VerifyOutcome.Match)
            {
                committed.Add(verified);
                continue;
            }

            stdout.Write(verified.Text);
            stdout.Write('\n');
            diverged += verified.Outcome == StreamsCommand.VerifyOutcome.Diverged ? 1 : 0;
            refused += verified.Outcome == StreamsCommand.VerifyOutcome.Diverged ? 0 : 1;
        }

        if (diverged > 0 || refused > 0)
        {
            return diverged > 0 ? CliExitCodes.Failed : CliExitCodes.Usage;
        }

        var perturbation = committed.Find(stream => stream.Name == PerturbationStream);
        var testWorld = IndexOf(contentNames, TestWorldFile);
        if (perturbation is null || testWorld < 0)
        {
            stderr.Write(perturbation is null
                ? $"{PrepareName}: --streams {options.Streams}: {PerturbationStream} is missing; the perturbation and the refusals are built from it\n"
                : $"{PrepareName}: --content {options.Content}: {TestWorldFile} is missing; the generated streams run on it\n");
            return CliExitCodes.Usage;
        }

        // 2: the generated streams, run through the server, with their expected hashes filled.
        var generated = new List<(int Seed, RecordedStream Stream, byte[] Records)>();
        for (var seed = firstSeed; seed <= lastSeed; seed++)
        {
            var name = StreamGenerator.NameFor(seed);
            try
            {
                var built = StreamGenerator.Build(seed, config, worlds[testWorld]);
                var records = StreamRunner.Run(built.Encode(), worlds);
                generated.Add((seed, ScenarioDefinition.WithExpectedHashes(built, records), records));
            }
            catch (Exception ex) when (ex is StepFaultException or ConfigValidationException or CoreFormatException)
            {
                stderr.Write($"{PrepareName}: {name}: {ex.Message}\n");
                return CliExitCodes.Usage;
            }
        }

        // Every stream has run; now write, steps 1 to 8, the manifest last.
        var work = new WorkDirectory(options.Work);
        var entries = new List<ManifestStream>();
        foreach (var stream in committed)
        {
            work.Write(WorkDirectory.StreamFile(stream.Name), stream.Bytes!);
            entries.Add(Entry(stream.Name, AgreementManifest.Committed, stream.Stream!.Seed, stream.Stream, stream.Records!));
        }

        foreach (var (seed, stream, records) in generated)
        {
            var name = StreamGenerator.NameFor(seed);
            work.WriteStream(name, stream);
            entries.Add(Entry(name, AgreementManifest.Generated, (ulong)seed, stream, records));
        }

        // 3: every collision file a stream names, and the refusal's small one.
        var smallCollision = RefusalFixtures.SmallCollisionFile();
        var smallChecksum = CollisionFile.Decode(smallCollision).Checksum;
        foreach (var checksum in entries.Select(entry => entry.CollisionChecksum).Distinct())
        {
            // The first world with the checksum is the one StreamRunner ran the stream over.
            work.Write(WorkDirectory.CollisionPath(checksum), contentFiles[worlds.Select(world => world.Checksum).ToList().IndexOf(checksum)]);
        }

        work.Write(WorkDirectory.CollisionPath(smallChecksum), smallCollision);

        // 4: the server build's records.
        for (var i = 0; i < entries.Count; i++)
        {
            work.Write(entries[i].ServerRecords, i < committed.Count ? committed[i].Records! : generated[i - committed.Count].Records);
        }

        // 5: the batch inputs of every batchable stream.
        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i].Batch is { } batch)
            {
                var stream = i < committed.Count ? committed[i].Stream! : generated[i - committed.Count].Stream;
                work.Write(batch.Config, ConfigBlock.Encode(stream.Config));
                work.Write(batch.InitialState, stream.InitialState.ToArray());
                work.Write(batch.Commands, Commands(stream));
            }
        }

        // 6: the refusal fixtures.
        var flatRun = perturbation.Bytes!;
        var flatRunCollision = WorkDirectory.CollisionPath(perturbation.Stream!.CollisionChecksum);
        work.Write(WorkDirectory.RefusalFile(RefusalFixtures.UnsupportedVersionName), RefusalFixtures.UnsupportedVersion(flatRun));
        work.Write(WorkDirectory.RefusalFile(RefusalFixtures.RulesRevisionName), RefusalFixtures.RulesRevision(flatRun));
        ManifestRefusal[] refusals =
        [
            new(RefusalFixtures.UnsupportedVersionName, WorkDirectory.RefusalFile(RefusalFixtures.UnsupportedVersionName), flatRunCollision, RefusalFixtures.UnsupportedVersionExpected),
            new(RefusalFixtures.RulesRevisionName, WorkDirectory.RefusalFile(RefusalFixtures.RulesRevisionName), flatRunCollision, RefusalFixtures.RulesRevisionExpected),
            new(RefusalFixtures.CollisionMissingName, WorkDirectory.StreamFile(PerturbationStream), WorkDirectory.CollisionPath(smallChecksum), RefusalFixtures.CollisionMissingExpected),
        ];

        // 7: the cross-build tables and the server build's results.
        var inputs = CrossBuildTables.BuildInputs();
        var block = ConfigBlock.Encode(config);
        work.Write(WorkDirectory.TablesInputs, inputs);
        work.Write(WorkDirectory.TablesConfig, block);
        work.Write(WorkDirectory.ServerTables, CrossBuildTables.Evaluate(inputs, block));

        // 8: the manifest, last.
        var steps = perturbation.Stream.Steps;
        var manifest = new AgreementManifest(
            AgreementManifest.CurrentFormatVersion,
            SimCoreVersion.RulesRevision,
            ManifestFormats.Current,
            firstSeed,
            lastSeed,
            entries,
            new ManifestPerturbation(PerturbationStream, steps[(steps.Count - 1) / 2].Step, PerturbationField),
            new ManifestTables(WorkDirectory.TablesInputs, WorkDirectory.TablesConfig, WorkDirectory.ServerTables),
            refusals);
        work.Write(WorkDirectory.ManifestFile, manifest.ToJson());

        var stepTotal = entries.Sum(entry => (long)entry.Steps);
        stdout.Write(string.Create(
            CultureInfo.InvariantCulture,
            $"prepared {options.Work}: {entries.Count} streams ({committed.Count} named, {generated.Count} generated), {stepTotal} steps, rules revision {SimCoreVersion.RulesRevision}\n"));
        logger.Information(
            "Prepared {Work}: {Streams} streams ({Named} named, {Generated} generated), {Steps} steps",
            options.Work,
            entries.Count,
            committed.Count,
            generated.Count,
            stepTotal);
        return CliExitCodes.Success;
    }

    /// <summary>
    /// <c>agreement prepare --engine</c> (016, specs/016-vehicle-physics-selection/contracts/vehicles-cli.md#changed-015-commands,
    /// #vehicle-work-directory and #manifest-version-2). It refuses, with exit 2 and before any engine is built or anything
    /// written, a bad <c>--modes</c> and a <c>--fault</c> that is not an identity-preserving browser fault of the fixture;
    /// then 015's checks of <c>--work</c> and <c>--seeds</c>, the engine (<see cref="StreamsCommand.TryCreateEngine"/>), a
    /// <c>--streams</c> without <c>flat-accel-30hz.mmrs</c>, a <c>--content</c> without <c>vehicle-world.mmcd</c>, a
    /// configuration without a valid <c>vehicles</c> section, an invalid selection configuration, a refused stream
    /// name and a committed stream of recorded stream format version 1. It then runs every committed stream as
    /// <c>streams verify --engine</c> does (a divergence prints its report and exits 1; a refusal or NotComparable prints
    /// its line and exits 2), generates and runs <c>vseed-&lt;nnn&gt;</c>
    /// (<see cref="VehicleStreamGenerator"/>), and only then writes: the streams, the collision files, the server's
    /// layout 2 records and windows, the batch inputs, the five refusals, the tables, <c>engine/identity.json</c> and,
    /// last, <c>manifest.json</c> version 2.
    /// </summary>
    private static int PrepareVehicles(PrepareOptions options, TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        var engine = options.Engine!;
        IReadOnlyList<string> modes = BuildNames.Modes;
        if (options.Modes is { } modesText && !BuildNames.TryParseModes(modesText, out modes))
        {
            stderr.Write($"{PrepareName}: --modes {modesText}: give one or more of {string.Join(", ", BuildNames.Modes)}, comma-separated, each once and in that order\n");
            return CliExitCodes.Usage;
        }

        if (options.Fault is { } fault && BrowserFaultProblem(engine, fault) is { } faultProblem)
        {
            stderr.Write($"{PrepareName}: {faultProblem}\n");
            return CliExitCodes.Usage;
        }

        if (WorkProblem(options.Work) is { } workProblem)
        {
            stderr.Write($"{PrepareName}: --work {options.Work}: {workProblem}\n");
            return CliExitCodes.Usage;
        }

        // --seeds none (016, the selection's status inputs) generates no stream: the empty range 1 to 0.
        var (firstSeed, lastSeed) = (1, 0);
        if (!string.Equals(options.Seeds, NoSeeds, StringComparison.Ordinal) && !TryParseSeeds(options.Seeds, out firstSeed, out lastSeed))
        {
            stderr.Write($"{PrepareName}: --seeds {options.Seeds}: give <first>-<last>, one number or {NoSeeds}, with 1 <= first <= last <= {MaxSeed}\n");
            return CliExitCodes.Usage;
        }

        if (!StreamsCommand.TryCreateEngine(PrepareName, engine, options.Fault, stderr, out var engines))
        {
            return CliExitCodes.Usage;
        }

        if (HostFor(engine) is not { } host)
        {
            stderr.Write($"{PrepareName}: --engine {engine}: the engine has no browser host\n");
            return CliExitCodes.Usage;
        }

        if (!Directory.Exists(options.Streams))
        {
            stderr.Write($"{PrepareName}: --streams {options.Streams}: the directory does not exist\n");
            return CliExitCodes.Usage;
        }

        if (!File.Exists(Path.Combine(options.Streams, VehiclePerturbationStream + StreamExtension)))
        {
            stderr.Write($"{PrepareName}: --streams holds no {VehiclePerturbationStream}{StreamExtension} (the perturbation and the refusals are built from it)\n");
            return CliExitCodes.Usage;
        }

        if (!ContentFiles.TryLoadAll(options.Content, PrepareName, stderr, out var contentNames, out var worlds, out var contentFiles))
        {
            return CliExitCodes.Usage;
        }

        var vehicleWorld = IndexOf(contentNames, VehicleWorldFile);
        if (vehicleWorld < 0)
        {
            stderr.Write($"{PrepareName}: --content holds no {VehicleWorldFile} (the generated streams run on it)\n");
            return CliExitCodes.Usage;
        }

        var load = SimConfigJson.Load(options.Config);
        var configErrors = load.Config is null ? load.Errors : SimConfigValidator.Errors(load.Config, load.VehicleConfig);
        if (configErrors.Count > 0)
        {
            stderr.Write($"{PrepareName}: the configuration {options.Config} is invalid\n");
            foreach (var error in configErrors)
            {
                stderr.Write($"{error.Path}: {error.Message}\n");
            }

            return CliExitCodes.Usage;
        }

        if (load.VehicleConfig is null)
        {
            stderr.Write($"{PrepareName}: the configuration {options.Config} has no vehicles section, which --engine generates streams with\n");
            return CliExitCodes.Usage;
        }

        var selectionPath = options.SelectionConfig ?? CommandContext.InRepository(VehiclesCommand.DefaultSelectionConfig);
        var selection = SelectionConfigValidator.Load(selectionPath);
        if (selection.Config is not { } selectionConfig)
        {
            foreach (var error in selection.Errors)
            {
                stderr.Write($"{PrepareName}: {selectionPath}: {error.Path}: {error.Message}\n");
            }

            return CliExitCodes.Usage;
        }

        var run = new VehicleRun(options, engines, host, modes, firstSeed, lastSeed, load.Config!, load.VehicleConfig, selectionConfig.Divergence.WindowSeconds);
        try
        {
            return PrepareVehicles(run, contentNames, worlds, contentFiles, vehicleWorld, stdout, stderr, logger);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stderr.Write($"{PrepareName}: --work {options.Work}: the work directory cannot be written ({ex.Message})\n");
            return CliExitCodes.Usage;
        }
    }

    /// <summary>
    /// The vehicle work directory's streams, records, windows and files, once the arguments, the content and the
    /// configurations are accepted. Nothing is written until every stream has run.
    /// </summary>
    private static int PrepareVehicles(
        VehicleRun run,
        IReadOnlyList<string> contentNames,
        IReadOnlyList<CollisionWorld> worlds,
        IReadOnlyList<byte[]> contentFiles,
        int vehicleWorld,
        TextWriter stdout,
        TextWriter stderr,
        ILogger logger)
    {
        var options = run.Options;

        // Every committed stream's name, before any stream runs: the manifest's name rule, and no generated stream's name.
        var paths = StreamsCommand.StreamPaths(options.Streams);
        var generatedNames = new HashSet<string>(StringComparer.Ordinal);
        for (var seed = run.FirstSeed; seed <= run.LastSeed; seed++)
        {
            generatedNames.Add(VehicleStreamGenerator.NameFor(seed));
        }

        if (!NamesAreAccepted(paths, generatedNames, options, stderr) || !StreamsAreVersion2(paths, options, stderr))
        {
            return CliExitCodes.Usage;
        }

        // The committed streams, run and checked as streams verify --engine does.
        var committed = new List<StreamsCommand.VerifiedStream>();
        var (diverged, refused) = (0, 0);
        foreach (var path in paths)
        {
            var verified = StreamsCommand.VerifyStream(Path.GetFileNameWithoutExtension(path), path, worlds, run.Engines);
            if (verified.Outcome == StreamsCommand.VerifyOutcome.Match)
            {
                committed.Add(verified);
                continue;
            }

            stdout.Write(verified.Text);
            stdout.Write('\n');
            diverged += verified.Outcome == StreamsCommand.VerifyOutcome.Diverged ? 1 : 0;
            refused += verified.Outcome == StreamsCommand.VerifyOutcome.Diverged ? 0 : 1;
        }

        if (diverged > 0 || refused > 0)
        {
            return diverged > 0 ? CliExitCodes.Failed : CliExitCodes.Usage;
        }

        var perturbation = committed.Find(stream => stream.Name == VehiclePerturbationStream)!;

        // The generated streams, built by stepping the engine and run again through the server. Each seed is its own
        // worlds and engine instances, so the seeds run in parallel; the results are kept and reported in seed order.
        var all = new List<(string Name, string Origin, ulong Seed, byte[] Bytes, RecordedStream Stream, byte[] Records)>();
        all.AddRange(committed.Select(stream => (stream.Name, AgreementManifest.Committed, stream.Stream!.Seed, stream.Bytes!, stream.Stream!, stream.Records!)));
        var generated = new (byte[] Bytes, RecordedStream Stream, byte[] Records)?[run.LastSeed - run.FirstSeed + 1];
        var failures = new string?[generated.Length];
        Parallel.For(0, generated.Length, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, i =>
        {
            var seed = run.FirstSeed + i;
            try
            {
                var built = VehicleStreamGenerator.Build(seed, run.Config, run.VehicleConfig, worlds[vehicleWorld], run.Engines);
                var bytes = built.Encode();
                generated[i] = (bytes, built, StreamRunner.Run(bytes, worlds, run.Engines));
            }
            catch (Exception ex) when (ex is StepFaultException or ConfigValidationException or CoreFormatException or InvalidOperationException)
            {
                failures[i] = ex.Message;
            }
        });

        for (var i = 0; i < generated.Length; i++)
        {
            var seed = run.FirstSeed + i;
            var name = VehicleStreamGenerator.NameFor(seed);
            if (failures[i] is { } failure)
            {
                stderr.Write($"{PrepareName}: {name}: {failure}\n");
                return CliExitCodes.Usage;
            }

            var (bytes, stream, records) = generated[i]!.Value;
            all.Add((name, AgreementManifest.Generated, (ulong)seed, bytes, stream, records));
        }

        // Every stream has run; now write, the manifest last.
        var work = new WorkDirectory(options.Work);
        var entries = new List<ManifestStream>();
        foreach (var (name, origin, seed, bytes, stream, records) in all)
        {
            work.Write(WorkDirectory.StreamFile(name), bytes);
            entries.Add(VehicleEntry(name, origin, seed, stream, records, run.WindowSeconds));
        }

        // The collision files the streams name, and the refusal's small one.
        var smallCollision = RefusalFixtures.SmallCollisionFile();
        var smallChecksum = CollisionFile.Decode(smallCollision).Checksum;
        foreach (var checksum in entries.Select(entry => entry.CollisionChecksum).Distinct())
        {
            // The first world with the checksum is the one StreamRunner ran the stream over.
            work.Write(WorkDirectory.CollisionPath(checksum), contentFiles[worlds.Select(world => world.Checksum).ToList().IndexOf(checksum)]);
        }

        work.Write(WorkDirectory.CollisionPath(smallChecksum), smallCollision);

        // The server build's records and windows.
        for (var i = 0; i < entries.Count; i++)
        {
            work.Write(entries[i].ServerRecords, all[i].Records);
            work.Write(WorkDirectory.WindowsFile(BuildNames.Server, entries[i].Name), Windows(all[i].Records, all[i].Stream, entries[i].WindowSteps!.Value));
        }

        // The batch inputs of every batchable stream.
        for (var i = 0; i < entries.Count; i++)
        {
            if (entries[i].Batch is { } batch)
            {
                var bytes = all[i].Bytes;
                var configLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(ConfigLengthOffsetV2));
                var vehicleConfigLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(VehicleConfigLengthOffsetV2));
                var initialStateLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(InitialStateLengthOffsetV2));
                work.Write(batch.Config, bytes.AsSpan(HeaderLengthV2, configLength).ToArray());
                work.Write(batch.VehicleConfig!, bytes.AsSpan(HeaderLengthV2 + configLength, vehicleConfigLength).ToArray());
                work.Write(batch.InitialState, bytes.AsSpan(HeaderLengthV2 + configLength + vehicleConfigLength, initialStateLength).ToArray());
                work.Write(batch.Commands, VehicleCommands(all[i].Stream));
            }
        }

        // The five refusals, built from flat-accel-30hz.
        var flat = perturbation.Bytes!;
        var flatCollision = WorkDirectory.CollisionPath(perturbation.Stream!.CollisionChecksum);
        (string Name, byte[] Bytes, string Expected)[] edited =
        [
            (RefusalFixtures.UnsupportedVersionName, RefusalFixtures.UnsupportedVersion(flat), RefusalFixtures.UnsupportedVersionExpected),
            (RefusalFixtures.RulesRevisionName, RefusalFixtures.RulesRevision(flat), RefusalFixtures.RulesRevisionExpected),
            (RefusalFixtures.VehicleRulesRevisionName, RefusalFixtures.VehicleRulesRevision(flat), RefusalFixtures.VehicleRulesRevisionExpected),
            (RefusalFixtures.EngineIdentityName, RefusalFixtures.EngineIdentity(flat), RefusalFixtures.EngineIdentityExpected),
        ];
        var refusals = new List<ManifestRefusal>();
        foreach (var (name, bytes, expected) in edited)
        {
            work.Write(WorkDirectory.RefusalFile(name), bytes);
            refusals.Add(new ManifestRefusal(name, WorkDirectory.RefusalFile(name), flatCollision, expected));
        }

        refusals.Add(new ManifestRefusal(
            RefusalFixtures.CollisionMissingName,
            WorkDirectory.StreamFile(VehiclePerturbationStream),
            WorkDirectory.CollisionPath(smallChecksum),
            RefusalFixtures.CollisionMissingExpectedV2));

        // The cross-build tables and the server build's results.
        var inputs = CrossBuildTables.BuildInputs();
        var block = ConfigBlock.Encode(run.Config);
        work.Write(WorkDirectory.TablesInputs, inputs);
        work.Write(WorkDirectory.TablesConfig, block);
        work.Write(WorkDirectory.ServerTables, CrossBuildTables.Evaluate(inputs, block));

        // The engine identity, then the manifest, last.
        var identity = run.Engines.Identity;
        var engine = new ManifestEngine(run.Options.Engine!, identity.Release, identity.Fingerprint);
        work.Write(WorkDirectory.EngineIdentityFile, IdentityJson(engine));
        var manifest = new AgreementManifest(
            AgreementManifest.VehicleFormatVersion,
            SimCoreVersion.RulesRevision,
            ManifestFormats.Vehicle,
            run.FirstSeed,
            run.LastSeed,
            entries,
            new ManifestPerturbation(VehiclePerturbationStream, VehiclePerturbationStep, VehiclePerturbationField),
            new ManifestTables(WorkDirectory.TablesInputs, WorkDirectory.TablesConfig, WorkDirectory.ServerTables),
            refusals,
            new ManifestVehicles(
                run.Modes,
                SimCoreVersion.VehicleRulesRevision,
                engine,
                run.Host,
                AgreementManifest.VehicleRecordLayout,
                run.WindowSeconds,
                InjectedFault(run.Options.Fault)));
        work.Write(WorkDirectory.ManifestFile, manifest.ToJson());

        var stepTotal = entries.Sum(entry => (long)entry.Steps);
        var generatedCount = entries.Count - committed.Count;
        stdout.Write(string.Create(
            CultureInfo.InvariantCulture,
            $"prepared {options.Work}: {entries.Count} streams ({committed.Count} named, {generatedCount} generated), {stepTotal} steps, rules revision {SimCoreVersion.RulesRevision}\n"));
        logger.Information(
            "Prepared {Work} for {Engine}: {Streams} streams ({Named} named, {Generated} generated), {Steps} steps",
            options.Work,
            options.Engine,
            entries.Count,
            committed.Count,
            generatedCount,
            stepTotal);
        return CliExitCodes.Success;
    }

    /// <summary>
    /// Whether every committed stream's name is accepted: the manifest's name rule, and not the name of a stream
    /// <c>--seeds</c> generates. Prints one line per refused name.
    /// </summary>
    private static bool NamesAreAccepted(string[] paths, HashSet<string> generatedNames, PrepareOptions options, TextWriter stderr)
    {
        var badNames = 0;
        foreach (var path in paths)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            var problem = !AgreementManifest.IsStreamName(name)
                ? $"the stream name {name} is not lowercase letters, digits and hyphens, other than tables"
                : generatedNames.Contains(name) ? $"the stream name {name} is also the name of a stream --seeds {options.Seeds} generates" : null;
            if (problem is not null)
            {
                stderr.Write($"{PrepareName}: --streams {options.Streams}: {Path.GetFileName(path)}: {problem}\n");
                badNames++;
            }
        }

        return badNames == 0;
    }

    /// <summary>
    /// Whether no committed stream is of a supported recorded stream format version other than 2, before any stream
    /// runs: a version 1 stream has no vehicles and runs to layout 1 records, which a version 2 work directory cannot
    /// hold. Prints one <c>agreement prepare: --streams &lt;dir&gt;: &lt;file&gt;: recorded stream format version 1; --engine
    /// prepares version 2 streams only</c> line per such stream. A stream of an unsupported version, or one that cannot
    /// be read, is left to the run, which reports it as <c>streams verify</c> does.
    /// </summary>
    private static bool StreamsAreVersion2(string[] paths, PrepareOptions options, TextWriter stderr)
    {
        var refused = 0;
        foreach (var path in paths)
        {
            if (StreamVersion(path) is { } version
                && version != RecordedStream.FormatVersion
                && RecordedStream.SupportedVersions.Contains(version))
            {
                stderr.Write(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{PrepareName}: --streams {options.Streams}: {Path.GetFileName(path)}: recorded stream format version {version}; --engine prepares version {RecordedStream.FormatVersion} streams only\n"));
                refused++;
            }
        }

        return refused == 0;
    }

    /// <summary>The header <c>version</c> of the recorded stream file at <paramref name="path"/>, or null (see <see cref="StreamVersion(ReadOnlySpan{byte})"/>).</summary>
    private static ushort? StreamVersion(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> head = stackalloc byte[StreamVersionOffset + sizeof(ushort)];
            return file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) == head.Length ? StreamVersion(head) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// A recorded stream's header <c>u16 version</c> at offset 4, after the magic <c>MMRS</c> (the same in both versions,
    /// contracts/vehicle-formats.md#header-116-bytes), or null when the bytes are too short or do not start with the magic,
    /// which the stream's own open refuses.
    /// </summary>
    private static ushort? StreamVersion(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= StreamVersionOffset + sizeof(ushort) && bytes[..StreamVersionOffset].SequenceEqual("MMRS"u8)
            ? BinaryPrimitives.ReadUInt16LittleEndian(bytes[StreamVersionOffset..])
            : null;

    /// <summary>
    /// A version 2 stream's manifest entry: 015's members, its vehicle count and its window length
    /// ⌈<paramref name="windowSeconds"/> × rate⌉, and <c>batch</c> when every step carries exactly one vehicle command,
    /// for vehicle index 0, and no character command, with its vehicle config block beside 015's batch files.
    /// </summary>
    private static ManifestStream VehicleEntry(string name, string origin, ulong seed, RecordedStream stream, byte[] records, decimal windowSeconds)
    {
        var batchable = stream.Steps.All(step => step.Commands.Length == 0 && step.VehicleCommands.Length == 1 && step.VehicleCommands[0].VehicleIndex == 0);
        return new ManifestStream(
            name,
            origin,
            seed,
            WorkDirectory.StreamFile(name),
            WorkDirectory.CollisionPath(stream.CollisionChecksum),
            stream.CollisionChecksum,
            stream.StepHz,
            stream.Steps.Count,
            stream.CharacterCount,
            WorkDirectory.RecordsFile(BuildNames.Server, name),
            FinalHash(records, AgreementManifest.VehicleRecordLayout),
            batchable
                ? new ManifestBatch(
                    WorkDirectory.BatchFile(name, WorkDirectory.BatchConfigFile),
                    WorkDirectory.BatchFile(name, WorkDirectory.BatchInitialStateFile),
                    WorkDirectory.BatchFile(name, WorkDirectory.BatchCommandsFile),
                    stream.MatchSalt)
                {
                    VehicleConfig = WorkDirectory.BatchFile(name, WorkDirectory.BatchVehicleConfigFile),
                }
                : null)
        {
            Vehicles = stream.VehicleCount,
            WindowSteps = (int)decimal.Ceiling(windowSeconds * stream.StepHz),
        };
    }

    /// <summary>A batchable version 2 stream's vehicle commands, 17 bytes a step.</summary>
    private static byte[] VehicleCommands(RecordedStream stream)
    {
        var commands = new byte[stream.Steps.Count * InputCodec.EncodedSize];
        for (var s = 0; s < stream.Steps.Count; s++)
        {
            // TryEncode fails only for a destination shorter than 17 bytes, and every slice is 17 bytes.
            var command = stream.Steps[s].VehicleCommands[0].Command;
            _ = InputCodec.TryEncode(in command, commands.AsSpan(s * InputCodec.EncodedSize, InputCodec.EncodedSize));
        }

        return commands;
    }

    /// <summary>
    /// The server's records cut into windows (contracts/engine-adapter.md#runners): from the stream's initial step S₀,
    /// each window of <paramref name="windowSteps"/> records (the last one shorter when they do not divide the step
    /// count), as <c>u32 startStep | u32 recordCount | records</c>, startStep being S₀, S₀ + W, ….
    /// </summary>
    private static byte[] Windows(byte[] records, RecordedStream stream, int windowSteps)
    {
        var output = new ArrayBufferWriter<byte>(records.Length + 64);
        var initialStep = unchecked(stream.Steps[0].Step - 1u);
        var offset = 0;
        var index = 0;
        var head = new byte[8];
        while (offset < records.Length)
        {
            var start = offset;
            var count = 0;
            while (count < windowSteps && StepRecord.TryRead(records.AsSpan(offset), AgreementManifest.VehicleRecordLayout, out _, out _, out _, out _, out var length))
            {
                offset += length;
                count++;
            }

            BinaryPrimitives.WriteUInt32LittleEndian(head, unchecked(initialStep + (uint)index));
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(4), (uint)count);
            output.Write(head);
            output.Write(records.AsSpan(start, offset - start));
            index += count;
            if (count == 0)
            {
                throw new InvalidOperationException("The server's records are not whole layout 2 records.");
            }
        }

        return output.WrittenSpan.ToArray();
    }

    /// <summary><c>engine/identity.json</c>: <c>{ "engine", "release", "fingerprint" }</c>, indented, with a final line break.</summary>
    private static byte[] IdentityJson(ManifestEngine engine)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, IdentityWriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("engine", engine.Engine);
            writer.WriteString("release", engine.Release);
            writer.WriteString("fingerprint", engine.Fingerprint.ToString("x16", CultureInfo.InvariantCulture));
            writer.WriteEndObject();
        }

        return [.. buffer.WrittenSpan, (byte)'\n'];
    }

    /// <summary>
    /// The manifest's <c>injectedFault</c> for <c>--fault</c>: <c>browser-perturb-step-15</c> at step 15 and
    /// <c>browser-hidden-accumulator</c> at step 16 of <c>flat-accel-30hz</c>; null without <c>--fault</c>.
    /// </summary>
    private static ManifestInjectedFault? InjectedFault(string? fault) => fault switch
    {
        null => null,
        FaultCodes.BrowserPerturbStep15Code => new ManifestInjectedFault(fault, VehiclePerturbationStream, VehiclePerturbationStep),
        _ => new ManifestInjectedFault(fault, VehiclePerturbationStream, HiddenAccumulatorStep),
    };

    /// <summary>
    /// Why <c>agreement prepare --fault</c> is refused, or null (contracts/vehicles-cli.md, Faults): it takes
    /// <c>--engine fixture</c> only, and only the identity-preserving browser faults, which it writes as
    /// <c>injectedFault</c>.
    /// </summary>
    private static string? BrowserFaultProblem(string engine, string fault)
    {
        if (StreamsCommand.FaultProblem(engine, fault) is { } problem)
        {
            return problem;
        }

        var faults = EngineIdentityFingerprint.IdentityPreservingFaults;
        return faults.Contains(fault, StringComparer.Ordinal)
            ? null
            : $"--fault {fault}: \"{fault}\" is not an identity-preserving browser fault of the {EngineCatalog.Fixture} engine's fault table; {PrepareName} --fault takes {string.Join(" or ", faults)}";
    }

    /// <summary>Why a 015 <c>agreement prepare</c>, without <c>--engine</c>, refuses a vehicle work directory's option, or null.</summary>
    private static string? VehicleOnlyOption(PrepareOptions options)
    {
        if (options.Modes is { } modes)
        {
            return $"--modes {modes}: --modes takes --engine; a work directory prepared without --engine has 015's builds";
        }

        if (options.SelectionConfig is { } selection)
        {
            return $"--selection-config {selection}: --selection-config takes --engine";
        }

        return options.Fault is { } fault ? StreamsCommand.FaultProblem(null, fault) : null;
    }

    /// <summary>
    /// The browser host of <paramref name="engine"/> (contracts/engine-adapter.md#browser-hosts): its assembly and
    /// exports path, and for a native engine its glue and hash file under <c>engine/</c>; null for an engine with no host.
    /// </summary>
    private static ManifestHost? HostFor(string engine) => engine switch
    {
        EngineCatalog.Fixture => ManagedHost("Fixture"),
        EngineCatalog.Bepu => ManagedHost("Bepu"),
        EngineCatalog.Jolt => ManagedHost("Jolt") with { EngineGlue = "engine/jolt-glue.mjs", EngineSha256 = "engine/jolt-engine.sha256" },
        _ => null,
    };

    private static ManifestHost ManagedHost(string name) =>
        new($"MmoEngine.SimCore.Vehicles.{name}.Wasm.dll", $"MmoEngine.SimCore.Vehicles.{name}.Wasm.VehicleExports", null, null);

    /// <summary>
    /// The manifest's <c>formatVersion</c> when <c>manifest.json</c> exists, is JSON and holds a whole number there;
    /// otherwise null, and <c>compare</c> takes 015's path, which reports the problem.
    /// </summary>
    private static int? PeekFormatVersion(WorkDirectory directory)
    {
        try
        {
            var path = directory.FullPath(WorkDirectory.ManifestFile);
            if (!File.Exists(path))
            {
                return null;
            }

            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("formatVersion", out var version)
                && version.ValueKind == JsonValueKind.Number
                && version.TryGetInt32(out var value)
                ? value
                : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// The identity this build gives <paramref name="engine"/>, from its pin file under the working directory with no
    /// fault, or null when this build has no such engine.
    /// </summary>
    /// <exception cref="InvalidDataException">The pin file or an identity input cannot be read.</exception>
    private static EngineIdentity? ThisBuildIdentity(string engine)
    {
        if (!EngineCatalog.IsKnown(engine))
        {
            return null;
        }

        try
        {
            return EngineCatalog.Identity(engine, CommandContext.RepositoryRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            throw new InvalidDataException($"the {engine} engine's identity cannot be computed ({ex.Message})", ex);
        }
    }

    /// <summary>An identity as the NotComparable lines name it: <c>&lt;engine&gt; &lt;release&gt; &lt;fingerprint&gt;</c>.</summary>
    private static string Describe(string engine, EngineIdentity identity) =>
        string.Create(CultureInfo.InvariantCulture, $"{engine} {identity.Release} {identity.Fingerprint:x16}");

    /// <summary>
    /// Opens each <c>streams[]</c> file of a version 2 work directory as <c>streams verify</c> does, with the work
    /// directory's engine identity, up to the collision data: the <c>NOT COMPARABLE stream &lt;name&gt;: &lt;detail&gt;</c>
    /// line of each one of another format version, rules revision, vehicle rules revision or engine identity, in
    /// manifest order. A stream of a format version this build supports but other than the manifest's
    /// <c>formats.recordedStream</c> (a version 1 stream, which <c>agreement prepare --engine</c> never writes) is
    /// <c>recorded stream format version &lt;v&gt; in the stream; the work directory's manifest names version &lt;m&gt;</c>, and
    /// one this build does not support is the open's <c>unsupported version &lt;v&gt;; …</c>. A file that is missing or
    /// refused otherwise is left to the comparison, which reports it.
    /// </summary>
    private static List<string> NotComparableStreams(WorkDirectory directory, AgreementManifest manifest, EngineIdentity identity)
    {
        var engines = new HeaderOnlyEngines(identity);
        var lines = new List<string>();
        foreach (var entry in manifest.Streams)
        {
            var path = directory.FullPath(entry.File);
            if (!File.Exists(path))
            {
                continue;
            }

            var bytes = File.ReadAllBytes(path);
            if (StreamVersion(bytes) is { } version
                && version != manifest.Formats.RecordedStream
                && RecordedStream.SupportedVersions.Contains(version))
            {
                lines.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"NOT COMPARABLE stream {entry.Name}: recorded stream format version {version} in the stream; the work directory's manifest names version {manifest.Formats.RecordedStream}"));
                continue;
            }

            try
            {
                // No collision world is supplied, so the open stops at check 5 at the latest, before any engine is made.
                _ = StreamRunner.Run(bytes, Array.Empty<CollisionWorld>(), engines);
            }
            catch (CoreFormatException ex) when (StreamsCommand.IsNotComparable(ex.Error))
            {
                lines.Add(DivergenceReport.NotComparable(entry.Name, ex.Error));
            }
            catch (CoreFormatException)
            {
                // CollisionDataMissing, or a refusal the comparison reports.
            }
        }

        return lines;
    }

    /// <summary>A stream's manifest entry; <c>batch</c> is set when every step carries one command, for character index 0.</summary>
    private static ManifestStream Entry(string name, string origin, ulong seed, RecordedStream stream, byte[] records)
    {
        var batchable = stream.Steps.All(step => step.Commands.Length == 1 && step.Commands[0].CharacterIndex == 0);
        return new ManifestStream(
            name,
            origin,
            seed,
            WorkDirectory.StreamFile(name),
            WorkDirectory.CollisionPath(stream.CollisionChecksum),
            stream.CollisionChecksum,
            stream.StepHz,
            stream.Steps.Count,
            stream.CharacterCount,
            WorkDirectory.RecordsFile(BuildNames.Server, name),
            FinalHash(records),
            batchable
                ? new ManifestBatch(
                    WorkDirectory.BatchFile(name, WorkDirectory.BatchConfigFile),
                    WorkDirectory.BatchFile(name, WorkDirectory.BatchInitialStateFile),
                    WorkDirectory.BatchFile(name, WorkDirectory.BatchCommandsFile),
                    stream.MatchSalt)
                : null);
    }

    /// <summary>A batchable stream's commands, 17 bytes a step.</summary>
    private static byte[] Commands(RecordedStream stream)
    {
        var commands = new byte[stream.Steps.Count * InputCodec.EncodedSize];
        for (var s = 0; s < stream.Steps.Count; s++)
        {
            // TryEncode fails only for a destination shorter than 17 bytes, and every slice is 17 bytes.
            var command = stream.Steps[s].Commands[0].Command;
            _ = InputCodec.TryEncode(in command, commands.AsSpan(s * InputCodec.EncodedSize, InputCodec.EncodedSize));
        }

        return commands;
    }

    /// <summary>The hash of the last of the packed step records.</summary>
    private static ulong FinalHash(byte[] records) => FinalHash(records, 1);

    /// <summary>The hash of the last of the packed step records of <paramref name="layout"/>.</summary>
    private static ulong FinalHash(byte[] records, int layout)
    {
        var (offset, hash) = (0, 0UL);
        while (StepRecord.TryRead(records.AsSpan(offset), layout, out _, out _, out var last, out _, out var length))
        {
            (offset, hash) = (offset + length, last);
        }

        return hash;
    }

    /// <summary>Why <c>--work</c> is refused, or null when it does not exist or is an empty directory.</summary>
    private static string? WorkProblem(string work)
    {
        if (File.Exists(work))
        {
            return "the path is a file, not a directory";
        }

        return Directory.Exists(work) && Directory.EnumerateFileSystemEntries(work).Any() ? "the directory is not empty" : null;
    }

    /// <summary><c>&lt;first&gt;-&lt;last&gt;</c> or one number, in decimal digits, with 1 &lt;= first &lt;= last &lt;= 999.</summary>
    internal static bool TryParseSeeds(string seeds, out int first, out int last)
    {
        var dash = seeds.IndexOf('-', StringComparison.Ordinal);
        var firstText = dash < 0 ? seeds : seeds[..dash];
        var lastText = dash < 0 ? seeds : seeds[(dash + 1)..];
        var parsed = int.TryParse(firstText, NumberStyles.None, CultureInfo.InvariantCulture, out first)
            & int.TryParse(lastText, NumberStyles.None, CultureInfo.InvariantCulture, out last);
        return parsed && first >= 1 && first <= last && last <= MaxSeed;
    }

    private static int IndexOf(IReadOnlyList<string> names, string name)
    {
        for (var i = 0; i < names.Count; i++)
        {
            if (string.Equals(names[i], name, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>A build's stdout line (contracts/simcore-cli.md#agreement-compare).</summary>
    private static string BuildLine(BuildComparison build, AgreementResult result)
    {
        if (build.Status == BuildStatus.NotRun)
        {
            return $"{build.Build}: not run";
        }

        var tables = build.Tables!.Status.ToString().ToLowerInvariant();
        if (build.Status == BuildStatus.Match)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{build.Build}: match, {result.Streams} streams, {result.Steps} steps, tables match");
        }

        if (build.Diverged.Count == 0 && build.Resets.Count > 0)
        {
            var reset = build.Resets[0];
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{build.Build}: diverged after a restart in {build.Resets.Count} of {result.Streams} streams; first: {reset.Stream} restart step {reset.RestartStep} at step {reset.FirstDifferingStep}; tables {tables}");
        }

        return build.Diverged.Count == 0
            ? string.Create(CultureInfo.InvariantCulture, $"{build.Build}: streams match, {result.Streams} streams, {result.Steps} steps; tables {tables}")
            : string.Create(
                CultureInfo.InvariantCulture,
                $"{build.Build}: diverged in {build.Diverged.Count} of {result.Streams} streams; first: {build.Diverged[0].Stream} at step {build.Diverged[0].Comparison.FirstDivergentStep}; tables {tables}");
    }

    /// <summary>Prints <c>agreement: cannot run: &lt;reason&gt;</c> and returns exit 2.</summary>
    private static int CannotRun(TextWriter stdout, string reason)
    {
        stdout.Write($"agreement: cannot run: {reason}\n");
        return CliExitCodes.Usage;
    }

    /// <summary>
    /// <c>agreement prepare</c>'s options, <c>--streams</c>, <c>--content</c> and <c>--config</c> already defaulted for
    /// <see cref="Engine"/>: null for 015's work directory, else the engine of a vehicle work directory (016), with its
    /// <c>--modes</c>, <c>--selection-config</c> and <c>--fault</c> as given (null when not).
    /// </summary>
    internal sealed record PrepareOptions(string Work, string Seeds, string Streams, string Content, string Config)
    {
        /// <summary><c>--engine</c>; null for 015's work directory.</summary>
        public string? Engine { get; init; }

        /// <summary><c>--modes</c> as given; null for the default, every mode.</summary>
        public string? Modes { get; init; }

        /// <summary><c>--selection-config</c> as given; null for the default.</summary>
        public string? SelectionConfig { get; init; }

        /// <summary><c>--fault</c> as given; null for none.</summary>
        public string? Fault { get; init; }
    }

    /// <summary>A vehicle <c>agreement prepare</c>'s accepted inputs: the options, the engine factory and host, the modes, the seeds, both configurations and the window length.</summary>
    private sealed record VehicleRun(
        PrepareOptions Options,
        IVehicleEngineFactory Engines,
        ManifestHost Host,
        IReadOnlyList<string> Modes,
        int FirstSeed,
        int LastSeed,
        SimConfig Config,
        VehicleConfig VehicleConfig,
        decimal WindowSeconds);

    /// <summary>An engine identity that opens streams only to check their headers: creating an engine from it is refused.</summary>
    private sealed class HeaderOnlyEngines(EngineIdentity identity) : IVehicleEngineFactory
    {
        public EngineIdentity Identity { get; } = identity;

        public IVehicleEngine Create() => throw new InvalidOperationException("The stream is opened only to check its header.");
    }
}
