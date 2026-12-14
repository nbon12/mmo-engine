using System.Buffers.Binary;
using System.CommandLine;
using System.Globalization;
using System.Text;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.Vehicles.Server;
using Serilog;

namespace MmoEngine.SimCore.Cli.Commands;

/// <summary>
/// <c>streams record</c> and <c>streams verify</c> (FR-028, US1.7,
/// specs/015-shared-simulation-core/contracts/simcore-cli.md#streams-record and #streams-verify).
/// <c>streams record</c> is the only way the committed expected hashes change: it builds the selected
/// <see cref="ScenarioCatalog"/> scenarios, runs each through the stream runner it is given (the server
/// build's <see cref="StreamRunner"/>), writes the added and changed streams, removes those that left the
/// catalog, and appends one entry with the reason to the streams folder's regeneration log; every refusal
/// exits 2 (a step fault exits 1) before anything is written. <c>streams verify</c> runs every stream in a
/// folder through <see cref="StreamRunner"/> and compares each step's hash with the stream's expected
/// hash, writing nothing; a stream in another format version or rules revision is not comparable. An empty or whitespace-only path option of either command is refused when the
/// command line is parsed (<see cref="PathOptions"/>), exit 2.
/// </summary>
/// <remarks>
/// <para>
/// 016 (specs/016-vehicle-physics-selection/contracts/vehicles-cli.md, Changed 015 commands) adds <c>--engine</c>
/// and <c>--fault</c> to both. With <c>--engine &lt;engine&gt;</c>, <c>record</c> records the engine's vehicle
/// streams from <see cref="VehicleScenarioCatalog"/> with the engine's server factory from
/// <see cref="EngineCatalog"/> (its pin file read under the working directory), and <c>verify</c> runs every stream
/// of the folder with that factory and checks both expected hashes of every step; their <c>--out</c>,
/// <c>--dir</c>, <c>--content</c> and <c>--config</c> then default to <c>simcore/vehicles/streams/&lt;engine&gt;</c>,
/// <c>simcore/vehicles/content</c> and <c>simcore/vehicles/config/default.json</c>. <c>--fault &lt;code&gt;</c> takes
/// <c>--engine fixture</c> only and any of the fixture's fault codes; anything else is a usage error (exit 2) before
/// any file is read or written. The vehicle path writes, removes and logs through the same single
/// <see cref="StreamFiles"/> calls as 015's, its regeneration entries add the <c>Vehicle rules revision</c> and
/// <c>Engine</c> lines, and <c>record</c> refuses an <c>--out</c> under the other catalog's folder or another
/// engine's, compared without regard to letter case, and a <c>--fault</c> that gives the engine another identity than
/// its pin file's with an <c>--out</c> at or under the engine's own committed folder (exit 2, nothing written). Without
/// <c>--engine</c> both commands are 015's.
/// </para>
/// </remarks>
internal static class StreamsCommand
{
    /// <summary>The committed streams folder, the default <c>--out</c> and <c>--dir</c>.</summary>
    public const string DefaultStreams = "simcore/streams";

    /// <summary>The committed content folder, the default <c>--content</c>.</summary>
    public const string DefaultContent = "simcore/content";

    /// <summary>The default configuration, the default <c>--config</c>.</summary>
    public const string DefaultConfig = "simcore/config/default.json";

    /// <summary>
    /// The vehicle streams' catalog (016), which holds one folder per engine: <c>simcore/vehicles/streams</c>, named
    /// once in <see cref="EngineCatalog.StreamsRoot"/>, which the selection library reaches too. Every command that
    /// defaults to an engine's committed vehicle streams names it through <see cref="VehicleStreams"/>
    /// (<c>StreamWriterTests</c>).
    /// </summary>
    public const string VehicleStreamsRoot = EngineCatalog.StreamsRoot;

    /// <summary>The committed vehicle content folder, the default <c>--content</c> with <c>--engine</c>.</summary>
    public const string DefaultVehicleContent = "simcore/vehicles/content";

    /// <summary>The vehicle configuration, the default <c>--config</c> with <c>--engine</c>.</summary>
    public const string DefaultVehicleConfig = "simcore/vehicles/config/default.json";

    /// <summary>The longest reason <c>streams record</c> accepts, in characters.</summary>
    public const int MaxReasonLength = 500;

    private const string RecordName = "streams record";

    private const string VerifyName = "streams verify";

    /// <summary>The trailer's length: the XxHash64 of everything before it.</summary>
    private const int TrailerLength = 8;

    /// <summary>A stream's own <c>u16 version</c>: its offset, its field and its format's name in a refusal.</summary>
    private const int StreamVersionOffset = 4;

    private const string StreamVersionField = "version";

    private const string StreamFormat = "stream";

    /// <summary>The <c>streams</c> command with its <c>record</c> and <c>verify</c> subcommands.</summary>
    /// <param name="runStream">
    /// How <c>streams record</c> runs a built stream over the loaded content: the server build's
    /// <see cref="StreamRunner"/>, or, in a test, a runner that faults.
    /// </param>
    public static Command Create(
        TextWriter stdout,
        TextWriter stderr,
        ILogger logger,
        Func<ReadOnlyMemory<byte>, IReadOnlyList<CollisionWorld>, byte[]> runStream)
    {
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(runStream);

        var scenario = new Option<string?>("--scenario") { Description = "The scenario to record, by name." };
        var all = new Option<bool>("--all") { Description = "Record every scenario in the catalog and remove streams no longer in it." };
        var reason = new Option<string?>("--reason") { Description = "Why the expected hashes change: one line of at most 500 characters." };
        var output = PathOptions.RequireNonEmpty(new Option<string>("--out") { Description = $"The streams folder; {DefaultStreams}, or {VehicleStreamsRoot}/<engine> with --engine." });
        var recordContent = PathOptions.RequireNonEmpty(new Option<string>("--content") { Description = $"The folder of collision files; {DefaultContent}, or {DefaultVehicleContent} with --engine." });
        var config = PathOptions.RequireNonEmpty(new Option<string>("--config") { Description = $"The base configuration; {DefaultConfig}, or {DefaultVehicleConfig} with --engine." });
        var recordEngine = VehiclesCommand.EngineOption(required: false);
        var recordFault = FaultOption();
        var record = new Command("record", "Regenerates committed streams and their expected hashes.")
        {
            scenario,
            all,
            reason,
            output,
            recordContent,
            config,
            recordEngine,
            recordFault,
        };
        record.SetAction(parse =>
        {
            var engine = parse.GetValue(recordEngine);
            return Record(
                new RecordOptions(
                    parse.GetValue(scenario),
                    parse.GetValue(all),
                    parse.GetValue(reason),
                    parse.GetValue(output) ?? (engine is null ? DefaultStreams : CommandContext.InRepository(VehicleStreams(engine))),
                    parse.GetValue(recordContent) ?? (engine is null ? DefaultContent : CommandContext.InRepository(DefaultVehicleContent)),
                    parse.GetValue(config) ?? (engine is null ? DefaultConfig : CommandContext.InRepository(DefaultVehicleConfig)),
                    engine,
                    parse.GetValue(recordFault)),
                stdout,
                stderr,
                logger,
                runStream);
        });

        var directory = PathOptions.RequireNonEmpty(new Option<string>("--dir") { Description = $"The streams folder; {DefaultStreams}, or {VehicleStreamsRoot}/<engine> with --engine." });
        var verifyContent = PathOptions.RequireNonEmpty(new Option<string>("--content") { Description = $"The folder of collision files; {DefaultContent}, or {DefaultVehicleContent} with --engine." });
        var verifyEngine = VehiclesCommand.EngineOption(required: false);
        var verifyFault = FaultOption();
        var verify = new Command("verify", "Runs every stream through the server build and checks every expected hash.")
        {
            directory,
            verifyContent,
            verifyEngine,
            verifyFault,
        };
        verify.SetAction(parse =>
        {
            var engine = parse.GetValue(verifyEngine);
            return Verify(
                parse.GetValue(directory) ?? (engine is null ? DefaultStreams : CommandContext.InRepository(VehicleStreams(engine))),
                parse.GetValue(verifyContent) ?? (engine is null ? DefaultContent : CommandContext.InRepository(DefaultVehicleContent)),
                engine,
                parse.GetValue(verifyFault),
                stdout,
                stderr,
                logger);
        });

        return new Command("streams", "Recorded streams.") { record, verify };
    }

    /// <summary>
    /// <c>streams record</c>, steps 1 to 6 of contracts/simcore-cli.md#streams-record: refuse the arguments,
    /// the configuration or the content (exit 2); build and run every selected scenario, in name order,
    /// through <paramref name="runStream"/> (a step fault exits 1, a refusal 2); then, with nothing refused,
    /// build the regeneration entry and the output lines, and only then write the added and changed streams,
    /// remove those that left the catalog (with <c>--all</c>), append the entry when anything changed, and
    /// print one line per stream and the total. An old file that no longer decodes shows its final state as
    /// <c>unreadable</c>. With <c>--engine</c> the scenarios are <see cref="VehicleScenarioCatalog"/>'s, each
    /// recorded by stepping the engine's server factory (<see cref="RecordVehicles"/>) instead of
    /// <paramref name="runStream"/>; the rest, the writes included, is the same code.
    /// </summary>
    internal static int Record(
        RecordOptions options,
        TextWriter stdout,
        TextWriter stderr,
        ILogger logger,
        Func<ReadOnlyMemory<byte>, IReadOnlyList<CollisionWorld>, byte[]> runStream)
    {
        // 1: the reason, the selector, the engine and its fault, and the folder.
        if (ReasonProblem(options.Reason) is { } problem)
        {
            stderr.Write($"{RecordName}: --reason {problem}\n");
            return CliExitCodes.Usage;
        }

        if (options.Scenario is not null && options.All)
        {
            stderr.Write($"{RecordName}: give either --scenario <name> or --all, not both\n");
            return CliExitCodes.Usage;
        }

        if (options.Scenario is null && !options.All)
        {
            stderr.Write($"{RecordName}: give --scenario <name> or --all\n");
            return CliExitCodes.Usage;
        }

        if (FaultProblem(options.Engine, options.Fault) is { } faultProblem)
        {
            stderr.Write($"{RecordName}: {faultProblem}\n");
            return CliExitCodes.Usage;
        }

        // The guards compare real paths (RealPath), resolved once here; a path that cannot be resolved is refused.
        GuardedPaths paths;
        try
        {
            paths = GuardedPaths.Resolve(options.Out);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stderr.Write($"{RecordName}: --out {options.Out}: it cannot be resolved to a real path ({ex.Message})\n");
            return CliExitCodes.Usage;
        }

        if (OutProblem(paths, options.Engine) is { } outProblem)
        {
            stderr.Write($"{RecordName}: --out {options.Out}: {outProblem}\n");
            return CliExitCodes.Usage;
        }

        // 2 and 3: build and run every selected scenario; nothing is written until all have run.
        List<Recording> recordings;
        EngineIdentity? identity = null;
        int exit;
        if (options.Engine is null)
        {
            exit = RecordScenarios(options, stderr, runStream, out recordings);
        }
        else
        {
            exit = RecordVehicles(options, paths, stderr, out recordings, out var engineIdentity);
            identity = engineIdentity;
        }

        if (exit != CliExitCodes.Success)
        {
            return exit;
        }

        // 4 and 5: compare with the streams already in the folder.
        List<Change> changes;
        try
        {
            changes = Compare(options.Out, recordings, options.All);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stderr.Write($"{RecordName}: {options.Out}: the streams cannot be read ({ex.Message})\n");
            return CliExitCodes.Usage;
        }

        // The regeneration entry and the output lines are built before the first write, so nothing that
        // runs after a stream file is replaced can fail except the writes themselves.
        var command = Command(options);
        var regenerated = changes.Where(change => change.Kind != ChangeKind.Unchanged).ToList();
        var entry = regenerated.Count > 0 ? Entry(DateTime.UtcNow, options.Reason!, command, regenerated, identity) : null;
        var lines = changes.Select(change => change.Line()).ToList();

        // Write, remove and append; each stream file is replaced atomically.
        try
        {
            foreach (var change in regenerated)
            {
                if (change.Kind == ChangeKind.Removed)
                {
                    StreamFiles.RemoveCommitted(options.Out, change.Name);
                }
                else
                {
                    StreamFiles.WriteCommitted(options.Out, change.Name, change.NewBytes!);
                }
            }

            if (entry is not null)
            {
                StreamFiles.AppendRegenerations(options.Out, entry);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stderr.Write($"{RecordName}: {options.Out}: the streams cannot be written ({ex.Message})\n");
            return CliExitCodes.Usage;
        }

        foreach (var line in lines)
        {
            stdout.Write(line);
            stdout.Write('\n');
        }

        var changed = changes.Count(change => change.Kind == ChangeKind.Changed);
        var added = changes.Count(change => change.Kind == ChangeKind.Added);
        var removed = changes.Count(change => change.Kind == ChangeKind.Removed);
        var unchanged = changes.Count(change => change.Kind == ChangeKind.Unchanged);
        stdout.Write(string.Create(
            CultureInfo.InvariantCulture,
            $"{RecordName}: {changes.Count} streams, {changed} changed, {added} added, {removed} removed, {unchanged} unchanged\n"));
        logger.Information(
            "Recorded streams with {Command}: {Changed} changed, {Added} added, {Removed} removed, {Unchanged} unchanged",
            command,
            changed,
            added,
            removed,
            unchanged);
        return CliExitCodes.Success;
    }

    /// <summary>
    /// 015's steps 2 and 3: the selected <see cref="ScenarioCatalog"/> scenarios built on the base configuration
    /// and the content, each run through <paramref name="runStream"/> for its expected hashes. Returns the exit
    /// code, success with every recording, or the refusal (2) or step fault (1) it printed.
    /// </summary>
    private static int RecordScenarios(
        RecordOptions options,
        TextWriter stderr,
        Func<ReadOnlyMemory<byte>, IReadOnlyList<CollisionWorld>, byte[]> runStream,
        out List<Recording> recordings)
    {
        recordings = [];
        if (!TrySelect(options, stderr, out var definitions))
        {
            return CliExitCodes.Usage;
        }

        // The base configuration, bound and checked against the rule table.
        var load = SimConfigJson.Load(options.Config);
        var configErrors = load.Config is null ? load.Errors : SimConfigValidator.Errors(load.Config);
        if (configErrors.Count > 0)
        {
            stderr.Write($"{RecordName}: the configuration {options.Config} is invalid\n");
            WriteConfigErrors(stderr, configErrors, indent: string.Empty);
            return CliExitCodes.Usage;
        }

        var baseConfig = load.Config!;

        // The content, loaded before any stream runs.
        if (!ContentFiles.TryLoadAll(options.Content, RecordName, stderr, out var contentNames, out var worlds))
        {
            return CliExitCodes.Usage;
        }

        foreach (var definition in definitions)
        {
            var file = IndexOf(contentNames, definition.CollisionFileName);
            if (file < 0)
            {
                stderr.Write($"{RecordName}: {definition.Name}: the collision file {Path.Combine(options.Content, definition.CollisionFileName)} does not exist\n");
                return CliExitCodes.Usage;
            }

            try
            {
                var built = definition.Build(baseConfig, worlds[file]);
                var records = runStream(built.Encode(), worlds);
                var recorded = ScenarioDefinition.WithExpectedHashes(built, records);
                recordings.Add(new Recording(definition.Name, recorded.Encode(), recorded));
            }
            catch (StepFaultException ex)
            {
                stderr.Write($"{RecordName}: {definition.Name}: {ex.Message}\n");
                return CliExitCodes.Failed;
            }
            catch (ConfigValidationException ex)
            {
                stderr.Write($"{RecordName}: {definition.Name}: the configuration is invalid\n");
                WriteConfigErrors(stderr, ex.Errors, indent: string.Empty);
                return CliExitCodes.Usage;
            }
            catch (CoreFormatException ex)
            {
                stderr.Write($"{RecordName}: {definition.Name}: {ex.Message}\n");
                return CliExitCodes.Usage;
            }
            catch (ScenarioRefusedException ex)
            {
                // A planned definition that the configuration or the content cannot give is a refused input.
                stderr.Write($"{RecordName}: {definition.Name}: {ex.Reason}\n");
                return CliExitCodes.Usage;
            }
        }

        return CliExitCodes.Success;
    }

    /// <summary>
    /// The <c>--engine</c> steps 2 and 3 (contracts/vehicles-cli.md, Changed 015 commands): the engine's server
    /// factory from <see cref="EngineCatalog"/> with the fault in effect, its pin file and identity inputs read
    /// under the working directory; the selected <see cref="VehicleScenarioCatalog"/> streams; the configuration,
    /// which must hold a valid <c>vehicles</c> section; and the content. Each stream is then recorded by
    /// <see cref="VehicleScenario.Record"/>, which steps the engine and takes both expected hashes of every step
    /// from that run. Returns the exit code, success with every recording and the factory's identity, or the
    /// refusal (2) or step fault (1) it printed.
    /// </summary>
    private static int RecordVehicles(RecordOptions options, GuardedPaths paths, TextWriter stderr, out List<Recording> recordings, out EngineIdentity identity)
    {
        recordings = [];
        identity = default;
        if (!TryCreateEngine(RecordName, options.Engine!, options.Fault, stderr, out var engines))
        {
            return CliExitCodes.Usage;
        }

        identity = engines.Identity;
        if (CommittedFolderProblem(options, paths, identity) is { } folderProblem)
        {
            stderr.Write($"{RecordName}: {folderProblem}\n");
            return CliExitCodes.Usage;
        }

        if (!TrySelectVehicles(options, stderr, out var scenarios))
        {
            return CliExitCodes.Usage;
        }

        var load = SimConfigJson.Load(options.Config);
        var configErrors = load.Config is null ? load.Errors : SimConfigValidator.Errors(load.Config, load.VehicleConfig);
        if (configErrors.Count > 0)
        {
            stderr.Write($"{RecordName}: the configuration {options.Config} is invalid\n");
            WriteConfigErrors(stderr, configErrors, indent: string.Empty);
            return CliExitCodes.Usage;
        }

        if (load.VehicleConfig is null)
        {
            stderr.Write($"{RecordName}: the configuration {options.Config} has no vehicles section, which --engine records with\n");
            return CliExitCodes.Usage;
        }

        if (!ContentFiles.TryLoadAll(options.Content, RecordName, stderr, out var contentNames, out var worlds))
        {
            return CliExitCodes.Usage;
        }

        foreach (var scenario in scenarios)
        {
            var file = IndexOf(contentNames, scenario.CollisionFileName);
            if (file < 0)
            {
                stderr.Write($"{RecordName}: {scenario.Name}: the collision file {Path.Combine(options.Content, scenario.CollisionFileName)} does not exist\n");
                return CliExitCodes.Usage;
            }

            try
            {
                var recorded = scenario.Record(load.Config!, load.VehicleConfig, worlds[file], engines);
                recordings.Add(new Recording(scenario.Name, recorded.Encode(), recorded));
            }
            catch (StepFaultException ex)
            {
                stderr.Write($"{RecordName}: {scenario.Name}: {ex.Message}\n");
                return CliExitCodes.Failed;
            }
            catch (ConfigValidationException ex)
            {
                stderr.Write($"{RecordName}: {scenario.Name}: the configuration is invalid\n");
                WriteConfigErrors(stderr, ex.Errors, indent: string.Empty);
                return CliExitCodes.Usage;
            }
            catch (CoreFormatException ex)
            {
                stderr.Write($"{RecordName}: {scenario.Name}: {ex.Message}\n");
                return CliExitCodes.Usage;
            }
            catch (InvalidOperationException ex)
            {
                // The engine refused to load the world or to begin from the initial state.
                stderr.Write($"{RecordName}: {scenario.Name}: {ex.Message}\n");
                return CliExitCodes.Usage;
            }
        }

        return CliExitCodes.Success;
    }

    /// <summary>
    /// <c>streams verify</c> (contracts/simcore-cli.md#streams-verify): loads the content through
    /// <see cref="ContentFiles"/> (a refused file exits 2 before any stream runs), runs every
    /// <c>&lt;dir&gt;/*.mmrs</c> in ordinal order through <see cref="StreamRunner"/>, prints each stream's
    /// outcome (match, the divergence report against the expected hashes, <c>NOT COMPARABLE</c> for a
    /// stream in another format version or rules revision, or <c>REFUSED</c>) and the total, and exits 1
    /// when any diverged, else 2 when any was not comparable or refused or the folder holds no stream, else
    /// 0. With <paramref name="engine"/> (016) every stream runs with that engine's server factory, built with
    /// <paramref name="fault"/> before the folder is read, and every step's version 1 part hash is checked
    /// too; a stream of another vehicle rules revision or engine identity is not comparable.
    /// </summary>
    internal static int Verify(string directory, string content, string? engine, string? fault, TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        if (FaultProblem(engine, fault) is { } faultProblem)
        {
            stderr.Write($"{VerifyName}: {faultProblem}\n");
            return CliExitCodes.Usage;
        }

        IVehicleEngineFactory? engines = null;
        if (engine is not null && !TryCreateEngine(VerifyName, engine, fault, stderr, out engines))
        {
            return CliExitCodes.Usage;
        }

        if (!Directory.Exists(directory))
        {
            stderr.Write($"{VerifyName}: --dir {directory}: the directory does not exist\n");
            return CliExitCodes.Usage;
        }

        if (!ContentFiles.TryLoadAll(content, VerifyName, stderr, out _, out var worlds))
        {
            return CliExitCodes.Usage;
        }

        string[] paths;
        try
        {
            paths = StreamPaths(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stderr.Write($"{VerifyName}: --dir {directory}: the directory cannot be read ({ex.Message})\n");
            return CliExitCodes.Usage;
        }

        var (matched, diverged, notComparable, refused) = (0, 0, 0, 0);
        foreach (var path in paths)
        {
            var verified = VerifyStream(Path.GetFileNameWithoutExtension(path), path, worlds, engines);
            stdout.Write(verified.Text);
            stdout.Write('\n');
            switch (verified.Outcome)
            {
                case VerifyOutcome.Match:
                    matched++;
                    break;
                case VerifyOutcome.Diverged:
                    diverged++;
                    break;
                case VerifyOutcome.NotComparable:
                    notComparable++;
                    break;
                default:
                    refused++;
                    break;
            }
        }

        stdout.Write(string.Create(
            CultureInfo.InvariantCulture,
            $"{VerifyName}: {paths.Length} streams, {matched} match, {diverged} diverged, {notComparable} not comparable, {refused} refused\n"));
        logger.Information(
            "Verified {Count} streams in {Directory}: {Matched} match, {Diverged} diverged, {NotComparable} not comparable, {Refused} refused",
            paths.Length,
            directory,
            matched,
            diverged,
            notComparable,
            refused);
        if (diverged > 0)
        {
            return CliExitCodes.Failed;
        }

        return notComparable > 0 || refused > 0 || paths.Length == 0 ? CliExitCodes.Usage : CliExitCodes.Success;
    }

    /// <summary>
    /// Whether a refusal means the stream is not comparable (contracts/recorded-stream-format.md#outcomes):
    /// the stream's own format version (<c>UnsupportedVersion</c> on its <c>version</c> field at offset 4),
    /// another rules revision (<c>RulesRevisionMismatch</c>), and for a version 2 stream (016) another vehicle
    /// rules revision (<c>VehicleRulesRevisionMismatch</c>) or engine identity (<c>EngineIdentityMismatch</c>).
    /// Every other refusal, an embedded input command's version and a missing engine
    /// (<c>EngineMissing</c>) among them, is an ordinary refusal. <c>agreement prepare</c> applies the same rule.
    /// </summary>
    internal static bool IsNotComparable(FormatError error) =>
        error.Code is FormatErrorCode.RulesRevisionMismatch or FormatErrorCode.VehicleRulesRevisionMismatch or FormatErrorCode.EngineIdentityMismatch
        || (error.Code == FormatErrorCode.UnsupportedVersion
            && error.Offset == StreamVersionOffset
            && string.Equals(error.Format, StreamFormat, StringComparison.Ordinal)
            && string.Equals(error.Field, StreamVersionField, StringComparison.Ordinal));

    /// <summary>
    /// Runs one stream file through the server build and checks every step's hash against the stream's
    /// expected hash, as <c>streams verify</c> does for each stream and <c>agreement prepare</c> does for each
    /// committed stream (contracts/simcore-cli.md#agreement-prepare step 1). The result holds the outcome and
    /// its text, without a final line break: <c>&lt;name&gt;: match, &lt;steps&gt; steps, final &lt;hash&gt;</c>,
    /// the divergence report against the expected hashes, the <c>NOT COMPARABLE stream</c> line, or the
    /// <c>REFUSED stream</c> line (with one indented <c>path: message</c> line per configuration error). A
    /// match also holds the file's bytes, the server build's records and the decoded stream.
    /// </summary>
    internal static VerifiedStream VerifyStream(string name, string path, IReadOnlyList<CollisionWorld> worlds) =>
        VerifyStream(name, path, worlds, engines: null);

    /// <summary>
    /// <see cref="VerifyStream(string, string, IReadOnlyList{CollisionWorld})"/> with <paramref name="engines"/>
    /// as the engine a version 2 stream runs with (016). A version 2 stream's records are layout 2, and a step
    /// whose full hash or version 1 part hash differs from the stream's is a divergence: the report's first line
    /// is 015's, then one <c>  hash  expected &lt;x16&gt;  server &lt;x16&gt;</c> line when the full hash differs and
    /// one <c>  v1PartHash  expected &lt;x16&gt;  server &lt;x16&gt;</c> line when the version 1 part hash does.
    /// </summary>
    internal static VerifiedStream VerifyStream(string name, string path, IReadOnlyList<CollisionWorld> worlds, IVehicleEngineFactory? engines)
    {
        byte[] bytes;
        byte[] records;
        RecordedStream stream;
        try
        {
            bytes = ReadReadOnly(path);
            records = StreamRunner.Run(bytes, worlds, engines);
            stream = RecordedStream.Decode(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return VerifiedStream.Failed(name, VerifyOutcome.Refused, $"REFUSED stream {name}: the file cannot be read ({ex.Message})");
        }
        catch (CoreFormatException ex) when (IsNotComparable(ex.Error))
        {
            return VerifiedStream.Failed(name, VerifyOutcome.NotComparable, DivergenceReport.NotComparable(name, ex.Error));
        }
        catch (Exception ex) when (ex is CoreFormatException or StepFaultException)
        {
            return VerifiedStream.Failed(name, VerifyOutcome.Refused, $"REFUSED stream {name}: {ex.Message}");
        }
        catch (ConfigValidationException ex)
        {
            var text = new StringBuilder($"REFUSED stream {name}: the configuration is invalid");
            foreach (var error in ex.Errors)
            {
                text.Append($"\n  {error.Path}: {error.Message}");
            }

            return VerifiedStream.Failed(name, VerifyOutcome.Refused, text.ToString());
        }
        catch (InvalidOperationException ex) when (engines is not null)
        {
            // The engine refused to load a version 2 stream's world or to begin from its initial state.
            return VerifiedStream.Failed(name, VerifyOutcome.Refused, $"REFUSED stream {name}: {ex.Message}");
        }

        // Decode refuses a step entry whose number is not the initial state's step + i + 1, and the runner
        // writes one record per entry numbered by the world's step, so a missing or misnumbered record is a
        // runner bug, not a stream to refuse.
        var layout = stream.Version == RecordedStream.FormatVersionV1 ? 1 : 2;
        var offset = 0;
        var last = 0UL;
        foreach (var entry in stream.Steps)
        {
            if (!StepRecord.TryRead(records.AsSpan(offset), layout, out var step, out _, out var hash, out var v1PartHash, out var length) || step != entry.Step)
            {
                throw new InvalidOperationException($"The run of {name} returned no record of step {entry.Step} at byte {offset}.");
            }

            if (hash != entry.ExpectedHash)
            {
                var report = DivergenceReport.AgainstExpected(name, step, entry.ExpectedHash, hash);
                if (layout == 2 && v1PartHash != entry.ExpectedV1PartHash)
                {
                    report += V1PartHashLine(entry.ExpectedV1PartHash, v1PartHash);
                }

                return VerifiedStream.Failed(name, VerifyOutcome.Diverged, report);
            }

            if (layout == 2 && v1PartHash != entry.ExpectedV1PartHash)
            {
                return VerifiedStream.Failed(
                    name,
                    VerifyOutcome.Diverged,
                    string.Create(CultureInfo.InvariantCulture, $"DIVERGED stream {name}, build server, first divergent step {step}, against the expected hashes")
                        + V1PartHashLine(entry.ExpectedV1PartHash, v1PartHash));
            }

            last = hash;
            offset += length;
        }

        return new VerifiedStream(
            name,
            VerifyOutcome.Match,
            string.Create(CultureInfo.InvariantCulture, $"{name}: match, {stream.Steps.Count} steps, final {last:x16}"),
            bytes,
            records,
            stream);
    }

    /// <summary>A divergence report's version 1 part hash line, with the line break before it.</summary>
    private static string V1PartHashLine(ulong expected, ulong actual) =>
        string.Create(CultureInfo.InvariantCulture, $"\n  v1PartHash  expected {expected:x16}  server {actual:x16}");

    /// <summary>Why <paramref name="reason"/> is refused, or null when it is a usable reason.</summary>
    private static string? ReasonProblem(string? reason)
    {
        if (reason is null)
        {
            return "is required: say why the expected hashes change";
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return "must not be empty or whitespace";
        }

        if (reason.Length > MaxReasonLength)
        {
            return string.Create(CultureInfo.InvariantCulture, $"is {reason.Length} characters; the limit is {MaxReasonLength}");
        }

        if (reason.AsSpan().IndexOfAny("\r\n\u0085\u2028\u2029") >= 0)
        {
            return "must be one line";
        }

        return null;
    }

    /// <summary>The selected definitions in name order: every scenario with <c>--all</c>, else the named one.</summary>
    private static bool TrySelect(RecordOptions options, TextWriter stderr, out IReadOnlyList<ScenarioDefinition> definitions)
    {
        if (options.All)
        {
            definitions = [.. ScenarioCatalog.Names.Select(ScenarioCatalog.Get)];
            return true;
        }

        try
        {
            definitions = [ScenarioCatalog.Get(options.Scenario!)];
            return true;
        }
        catch (KeyNotFoundException)
        {
            stderr.Write($"{RecordName}: --scenario {options.Scenario}: there is no such scenario; the known scenarios are {string.Join(", ", ScenarioCatalog.Names)}\n");
            definitions = [];
            return false;
        }
    }

    /// <summary>The selected vehicle streams in name order: every stream with <c>--all</c>, else the named one.</summary>
    private static bool TrySelectVehicles(RecordOptions options, TextWriter stderr, out IReadOnlyList<VehicleScenario> scenarios)
    {
        if (options.All)
        {
            scenarios = [.. VehicleScenarioCatalog.Names.Select(VehicleScenarioCatalog.Get)];
            return true;
        }

        try
        {
            scenarios = [VehicleScenarioCatalog.Get(options.Scenario!)];
            return true;
        }
        catch (KeyNotFoundException)
        {
            stderr.Write($"{RecordName}: --scenario {options.Scenario}: there is no such scenario; the known scenarios are {string.Join(", ", VehicleScenarioCatalog.Names)}\n");
            scenarios = [];
            return false;
        }
    }

    /// <summary>
    /// <paramref name="engine"/>'s committed vehicle streams folder, <c>simcore/vehicles/streams/&lt;engine&gt;</c>:
    /// the default <c>--out</c> and <c>--dir</c> with <c>--engine</c>.
    /// </summary>
    internal static string VehicleStreams(string engine)
    {
        ArgumentException.ThrowIfNullOrEmpty(engine);
        return VehicleStreamsRoot + "/" + engine;
    }

    /// <summary>
    /// The <c>--fault</c> option of <c>record</c>, <c>verify</c>, <c>vehicles checks</c> and <c>vehicles lockcount</c>:
    /// any text, checked when the command runs: <c>none</c> or a model fault of the fault table (contracts/vehicles-cli.md, Faults).
    /// </summary>
    internal static Option<string> FaultOption() => new("--fault")
    {
        Description = $"none, or a model fault of the {EngineCatalog.Fixture} engine's fault table (kind \"model\"), with --engine {EngineCatalog.Fixture} only.",
    };

    /// <summary>Why <paramref name="fault"/> is refused before any engine is built, or null: it takes <c>--engine fixture</c> only.</summary>
    internal static string? FaultProblem(string? engine, string? fault)
    {
        if (fault is null || string.Equals(engine, EngineCatalog.Fixture, StringComparison.Ordinal))
        {
            return null;
        }

        return engine is null
            ? $"--fault {fault}: --fault takes --engine {EngineCatalog.Fixture} only, and no --engine was given"
            : $"--fault {fault}: --fault takes --engine {EngineCatalog.Fixture} only, not --engine {engine}";
    }

    /// <summary>
    /// Why <c>record</c> refuses <c>--out</c>, or null (contracts/vehicles-cli.md, "Regenerations with
    /// <c>--engine</c>"): resolved against the working directory, without an engine it may not be at or under
    /// <see cref="VehicleStreamsRoot"/>, and with one it may be neither at or under <see cref="DefaultStreams"/> nor
    /// under another engine's folder of <see cref="VehicleStreamsRoot"/>, so <c>--all</c>, which removes the streams
    /// that left its catalog, never removes the other catalog's or another engine's. Both sides are compared by their
    /// real paths (<paramref name="paths"/>, every symbolic link followed, the working directory's included), without
    /// regard to letter case (<see cref="AtOrUnder"/>), so an <c>--out</c> reached through a link is judged by the folder
    /// the file system writes into.
    /// </summary>
    private static string? OutProblem(GuardedPaths paths, string? engine)
    {
        if (engine is null)
        {
            return AtOrUnder(paths.Out, paths.VehicleStreamsRoot)
                ? $"it is in {VehicleStreamsRoot}, the vehicle streams' folder, which only --engine records into"
                : null;
        }

        if (AtOrUnder(paths.Out, paths.DefaultStreams))
        {
            return $"it is in {DefaultStreams}, 015's streams' folder, which --engine never records into";
        }

        foreach (var other in EngineCatalog.Names)
        {
            if (!string.Equals(other, engine, StringComparison.Ordinal) && AtOrUnder(paths.Out, paths.EngineFolders[other]))
            {
                return $"it is in {VehicleStreams(other)}, the {other} engine's streams, not the {engine} engine's";
            }
        }

        return null;
    }

    /// <summary>
    /// Why <c>record</c> refuses to record <paramref name="recorded"/>, the identity <c>--fault</c> gives the engine, into
    /// <c>--out</c>, or null (contracts/vehicles-cli.md, Faults): the engine's committed folder
    /// <see cref="VehicleStreams"/> holds the streams of the identity its pin file gives, which <c>streams verify</c> and
    /// <c>vehicles checks</c> read by default, so a <c>--fault</c> that gives another identity (a model fault, for the
    /// committed <c>fault</c> <c>none</c>) may not record at or under it. Without <c>--fault</c>, or with one that keeps
    /// the pin file's identity (<c>none</c>, an identity-preserving fault, or the pin file's own), any folder
    /// <see cref="OutProblem"/> allows is allowed. <c>--out</c> and the folder are compared by their real paths
    /// (<paramref name="paths"/>), as <see cref="OutProblem"/> compares them.
    /// </summary>
    private static string? CommittedFolderProblem(RecordOptions options, GuardedPaths paths, EngineIdentity recorded)
    {
        var folder = VehicleStreams(options.Engine!);
        if (options.Fault is null || !AtOrUnder(paths.Out, paths.EngineFolders[options.Engine!]))
        {
            return null;
        }

        EngineIdentity committed;
        try
        {
            committed = EngineCatalog.Identity(options.Engine!, CommandContext.RepositoryRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return $"{options.Engine}: {ex.Message}";
        }

        return committed.Fingerprint == recorded.Fingerprint
            ? null
            : $"--fault {options.Fault}: it gives the {options.Engine} engine another identity than its pin file's, so its streams cannot go in {folder}, which holds the streams of the pin file's identity; record them into another folder with --out";
    }

    /// <summary>
    /// The real paths <c>record</c>'s folder guards compare (<see cref="RealPath"/>): <c>--out</c>'s, 015's catalog
    /// <see cref="DefaultStreams"/>, the vehicle catalog <see cref="VehicleStreamsRoot"/> and each engine's folder of it,
    /// the last three under the repository root (<see cref="CommandContext.InRepository"/>). Resolved once, before anything is recorded or written.
    /// </summary>
    private sealed record GuardedPaths(string Out, string DefaultStreams, string VehicleStreamsRoot, IReadOnlyDictionary<string, string> EngineFolders)
    {
        /// <summary>Resolves the real paths for <c>--out</c> <paramref name="output"/>.</summary>
        /// <exception cref="IOException">A path cannot be resolved (<see cref="RealPath"/>).</exception>
        /// <exception cref="UnauthorizedAccessException">A component may not be read.</exception>
        public static GuardedPaths Resolve(string output) => new(
            RealPath(output),
            RealPath(CommandContext.InRepository(StreamsCommand.DefaultStreams)),
            RealPath(CommandContext.InRepository(StreamsCommand.VehicleStreamsRoot)),
            EngineCatalog.Names.ToDictionary(engine => engine, engine => RealPath(CommandContext.InRepository(VehicleStreams(engine))), StringComparer.Ordinal));
    }

    /// <summary>The most symbolic links <see cref="RealPath"/> follows for one path, the Linux kernel's own limit.</summary>
    private const int MaxLinkHops = 40;

    /// <summary>
    /// The real path of <paramref name="path"/>, with no trailing separator: its absolute form, resolved against the
    /// working directory by <see cref="Path.GetFullPath(string)"/> (which folds <c>..</c> lexically, as .NET's file APIs
    /// do before they open a path, so it is where the command's writes go), with every symbolic link among its existing
    /// components followed as the file system follows it: an absolute link target restarts at its root, a relative one
    /// continues from the link's real parent, and a <c>..</c> in a target means the real parent of what is resolved so
    /// far. The components from the first one that does not exist on are appended as given, a <c>.</c> or <c>..</c>
    /// among them (from a dangling link's target) folded as text. The working directory
    /// <see cref="Path.GetFullPath(string)"/> reads is already the physical one, but a path typed through a link to it
    /// (a shell's logical <c>$PWD</c>) is resolved here like any other link.
    /// </summary>
    /// <exception cref="IOException">A component cannot be read as a link, or more than <see cref="MaxLinkHops"/> links are followed.</exception>
    /// <exception cref="UnauthorizedAccessException">A component may not be read.</exception>
    internal static string RealPath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? string.Empty;
        var pending = new LinkedList<string>(Components(full[root.Length..]));
        var current = root;
        var hops = 0;
        while (pending.First is { } first)
        {
            var part = first.Value;
            pending.RemoveFirst();
            if (part == ".")
            {
                continue;
            }

            if (part == "..")
            {
                current = Path.GetDirectoryName(current) ?? current;
                continue;
            }

            var next = Path.Combine(current, part);
            string? target;
            try
            {
                target = new FileInfo(next).LinkTarget;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // The component does not exist yet, so nothing at or below it is a link: the rest is appended as given.
                current = next;
                foreach (var rest in pending)
                {
                    current = rest switch
                    {
                        "." => current,
                        ".." => Path.GetDirectoryName(current) ?? current,
                        _ => Path.Combine(current, rest),
                    };
                }

                break;
            }

            if (target is null)
            {
                current = next;
                continue;
            }

            if (++hops > MaxLinkHops)
            {
                throw new IOException($"{path}: more than {MaxLinkHops} symbolic links to follow");
            }

            var targetRoot = Path.GetPathRoot(target) ?? string.Empty;
            if (targetRoot.Length > 0)
            {
                current = targetRoot;
            }

            var parts = Components(target[targetRoot.Length..]);
            for (var i = parts.Length - 1; i >= 0; i--)
            {
                pending.AddFirst(parts[i]);
            }
        }

        return Path.TrimEndingDirectorySeparator(current);
    }

    /// <summary>The non-empty components of a path, split at either separator.</summary>
    private static string[] Components(string path) =>
        path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// Whether <paramref name="path"/> is <paramref name="folder"/> or lies under it; both absolute, compared ordinally
    /// without regard to letter case on every platform, so a differently cased <c>--out</c> on a case-insensitive file
    /// system (APFS, NTFS) cannot reach a guarded folder. The guarded folders' names are all lowercase, so a
    /// case-only difference never names a distinct folder anyone needs on a case-sensitive one.
    /// </summary>
    private static bool AtOrUnder(string path, string folder) =>
        string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// <paramref name="engine"/>'s server factory from <see cref="EngineCatalog.Create"/>, with its pin file and
    /// identity inputs under the working directory and <paramref name="fault"/> as the fault in effect. An engine
    /// that is not built prints its own line (such as <c>rapier: not built; …</c>), and so does a process without
    /// Bepu's vector pin (<c>Bepu needs DOTNET_PreferredVectorBitWidth=128: …</c>, research R8), the only two
    /// <see cref="InvalidOperationException"/>s the catalog throws; a refused fault, pin file or identity input
    /// prints a <c>&lt;command&gt;: </c> line; each returns false, which the command exits 2 for.
    /// </summary>
    internal static bool TryCreateEngine(string commandName, string engine, string? fault, TextWriter stderr, out IVehicleEngineFactory engines)
    {
        try
        {
            engines = EngineCatalog.Create(engine, CommandContext.RepositoryRoot, fault);
            return true;
        }
        catch (InvalidOperationException ex)
        {
            stderr.Write($"{ex.Message}\n");
        }
        catch (ArgumentException ex) when (fault is not null)
        {
            stderr.Write($"{commandName}: --fault {fault}: {ex.Message}\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            stderr.Write($"{commandName}: {engine}: {ex.Message}\n");
        }

        engines = null!;
        return false;
    }

    /// <summary>The regeneration entry's command: 015's, with <c>--engine</c> and <c>--fault</c> when they were given.</summary>
    private static string Command(RecordOptions options)
    {
        var command = new StringBuilder("simcore streams record");
        if (options.Engine is not null)
        {
            command.Append(" --engine ").Append(options.Engine);
        }

        if (options.Fault is not null)
        {
            command.Append(" --fault ").Append(options.Fault);
        }

        command.Append(options.All ? " --all" : $" --scenario {options.Scenario}");
        return command.ToString();
    }

    /// <summary>
    /// Each recording against the stream of its name in <paramref name="outDir"/> (added, changed or
    /// unchanged) and, with <paramref name="removeOthers"/>, every other <c>.mmrs</c> there as removed, in
    /// ordinal name order.
    /// </summary>
    private static List<Change> Compare(string outDir, List<Recording> recordings, bool removeOthers)
    {
        var changes = new List<Change>();
        foreach (var recording in recordings)
        {
            var path = StreamFiles.StreamPath(outDir, recording.Name);
            if (!File.Exists(path))
            {
                changes.Add(new Change(recording.Name, ChangeKind.Added, null, recording.Bytes, null, recording.Stream));
                continue;
            }

            var old = ReadReadOnly(path);
            var kind = old.AsSpan().SequenceEqual(recording.Bytes) ? ChangeKind.Unchanged : ChangeKind.Changed;
            changes.Add(new Change(recording.Name, kind, old, recording.Bytes, TryDecode(old), recording.Stream));
        }

        if (removeOthers && Directory.Exists(outDir))
        {
            var recorded = new HashSet<string>(recordings.Select(recording => recording.Name), StringComparer.Ordinal);
            foreach (var path in StreamPaths(outDir))
            {
                var name = Path.GetFileNameWithoutExtension(path);
                if (!recorded.Contains(name))
                {
                    changes.Add(new Change(name, ChangeKind.Removed, ReadReadOnly(path), null, null, null));
                }
            }
        }

        changes.Sort(static (a, b) => string.CompareOrdinal(a.Name, b.Name));
        return changes;
    }

    /// <summary>
    /// One regeneration entry (contracts/simcore-cli.md#regenerationsmd): the UTC heading to the second, the
    /// reason exactly as given, the command, the rules revision (with the old one when a changed stream
    /// carried another), and the table of the added, changed and removed streams. With an engine's
    /// <paramref name="identity"/> (016, contracts/vehicles-cli.md, "Regenerations with <c>--engine</c>") the
    /// <c>Vehicle rules revision</c> and <c>Engine</c> lines follow the rules revision, each with the old values
    /// that changed version 2 streams carried, as <c>(was …)</c>.
    /// </summary>
    private static string Entry(DateTime utcNow, string reason, string command, List<Change> regenerated, EngineIdentity? identity)
    {
        var revision = SimCoreVersion.RulesRevision.ToString(CultureInfo.InvariantCulture);
        var others = regenerated
            .Where(change => change.Kind == ChangeKind.Changed && change.Old is not null && change.Old.RulesRevision != SimCoreVersion.RulesRevision)
            .Select(change => change.Old!.RulesRevision)
            .Distinct()
            .Order()
            .ToArray();
        if (others.Length > 0)
        {
            revision += $" (was {string.Join(", ", others.Select(r => r.ToString(CultureInfo.InvariantCulture)))})";
        }

        var entry = new StringBuilder();
        entry.Append(CultureInfo.InvariantCulture, $"## {utcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)}\n");
        entry.Append('\n');
        entry.Append($"- Reason: {reason}\n");
        entry.Append($"- Command: `{command}`\n");
        entry.Append($"- Rules revision: {revision}\n");
        if (identity is { } engine)
        {
            var olds = regenerated
                .Where(change => change.Kind == ChangeKind.Changed && change.Old is { Version: RecordedStream.FormatVersion })
                .Select(change => change.Old!)
                .ToArray();
            var vehicleRevision = SimCoreVersion.VehicleRulesRevision.ToString(CultureInfo.InvariantCulture);
            var otherRevisions = olds.Select(old => old.VehicleRulesRevision).Where(r => r != SimCoreVersion.VehicleRulesRevision).Distinct().Order().ToArray();
            if (otherRevisions.Length > 0)
            {
                vehicleRevision += $" (was {string.Join(", ", otherRevisions.Select(r => r.ToString(CultureInfo.InvariantCulture)))})";
            }

            var engineLine = Describe(engine);
            var otherEngines = olds.Where(old => old.Engine != engine).Select(old => Describe(old.Engine)).Distinct().Order(StringComparer.Ordinal).ToArray();
            if (otherEngines.Length > 0)
            {
                engineLine += $" (was {string.Join(", ", otherEngines)})";
            }

            entry.Append($"- Vehicle rules revision: {vehicleRevision}\n");
            entry.Append($"- Engine: {engineLine}\n");
        }

        entry.Append('\n');
        entry.Append("| Stream | File hash | Final state hash | First changed step |\n");
        entry.Append("| --- | --- | --- | --- |\n");
        foreach (var change in regenerated)
        {
            entry.Append(change.Row());
            entry.Append('\n');
        }

        return entry.ToString();
    }

    /// <summary>Every <c>*.mmrs</c> in <paramref name="directory"/>, in ordinal order.</summary>
    internal static string[] StreamPaths(string directory)
    {
        var paths = Directory.GetFiles(directory, "*" + StreamFiles.Extension, SearchOption.TopDirectoryOnly)
            .Where(path => path.EndsWith(StreamFiles.Extension, StringComparison.Ordinal))
            .ToArray();
        Array.Sort(paths, StringComparer.Ordinal);
        return paths;
    }

    /// <summary>The whole file, read through a read-only stream.</summary>
    private static byte[] ReadReadOnly(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>The decoded stream, or null when the old file no longer decodes.</summary>
    private static RecordedStream? TryDecode(byte[] bytes)
    {
        try
        {
            return RecordedStream.Decode(bytes);
        }
        catch (CoreFormatException)
        {
            return null;
        }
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

    private static void WriteConfigErrors(TextWriter writer, IReadOnlyList<ConfigError> errors, string indent)
    {
        foreach (var error in errors)
        {
            writer.Write($"{indent}{error.Path}: {error.Message}\n");
        }
    }

    /// <summary>A file's trailer as 16 lowercase hex digits, or <c>none</c> when it is shorter than a trailer.</summary>
    private static string FileHash(byte[] bytes) => bytes.Length < TrailerLength
        ? "none"
        : BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(bytes.Length - TrailerLength)).ToString("x16", CultureInfo.InvariantCulture);

    private static string Hex(ulong value) => value.ToString("x16", CultureInfo.InvariantCulture);

    /// <summary>
    /// An engine identity as the regeneration log names it, <c>&lt;engine&gt; &lt;release&gt; &lt;fingerprint&gt;</c>: the
    /// engine's code in lower case, as the core's refusals name it, and the fingerprint as 16 lowercase hex digits.
    /// </summary>
    private static string Describe(EngineIdentity identity) =>
        string.Create(CultureInfo.InvariantCulture, $"{identity.Engine.ToString().ToLowerInvariant()} {identity.Release} {Hex(identity.Fingerprint)}");

    /// <summary>
    /// <c>streams record</c>'s options, with <c>--out</c>, <c>--content</c> and <c>--config</c> already defaulted for
    /// <see cref="Engine"/>: null for 015's catalog, else the engine whose vehicle streams are recorded, and
    /// <see cref="Fault"/>, the fixture's <c>--fault</c>.
    /// </summary>
    internal sealed record RecordOptions(string? Scenario, bool All, string? Reason, string Out, string Content, string Config, string? Engine = null, string? Fault = null);

    /// <summary>
    /// One stream's verify result: its name, outcome and printed text (no final line break), and for a match
    /// the file's bytes, the server build's packed step records and the decoded stream (null otherwise).
    /// </summary>
    internal sealed record VerifiedStream(string Name, VerifyOutcome Outcome, string Text, byte[]? Bytes, byte[]? Records, RecordedStream? Stream)
    {
        /// <summary>A stream that did not match: only its name, outcome and text.</summary>
        public static VerifiedStream Failed(string name, VerifyOutcome outcome, string text) => new(name, outcome, text, null, null, null);
    }

    /// <summary>A scenario's new stream: its encoded bytes and the decoded stream with the expected hashes.</summary>
    private sealed record Recording(string Name, byte[] Bytes, RecordedStream Stream);

    /// <summary>A verified stream's outcome (contracts/recorded-stream-format.md#outcomes).</summary>
    internal enum VerifyOutcome
    {
        Match,
        Diverged,
        NotComparable,
        Refused,
    }

    private enum ChangeKind
    {
        Unchanged,
        Changed,
        Added,
        Removed,
    }

    /// <summary>
    /// What recording did to one stream file: its old bytes and decoded stream (null when added, or when the
    /// old file no longer decodes) and its new bytes and stream (null when removed).
    /// </summary>
    private sealed record Change(string Name, ChangeKind Kind, byte[]? OldBytes, byte[]? NewBytes, RecordedStream? Old, RecordedStream? New)
    {
        /// <summary>The stdout line: <c>&lt;name&gt;: changed; …</c>, <c>added; …</c>, <c>removed; …</c> or <c>unchanged; …</c>.</summary>
        public string Line() => Kind switch
        {
            ChangeKind.Changed => $"{Name}: changed; file {FileHash(OldBytes!)} -> {FileHash(NewBytes!)}; final state {OldFinal()} -> {NewFinal()}; first changed step {FirstChangedStep()}",
            ChangeKind.Added => $"{Name}: added; file {FileHash(NewBytes!)}; final state {NewFinal()}",
            ChangeKind.Removed => $"{Name}: removed; file {FileHash(OldBytes!)}",
            _ => $"{Name}: unchanged; file {FileHash(NewBytes!)}; final state {NewFinal()}",
        };

        /// <summary>The regeneration table's row for an added, changed or removed stream.</summary>
        public string Row() => Kind switch
        {
            ChangeKind.Changed => $"| {Name} | {FileHash(OldBytes!)} -> {FileHash(NewBytes!)} | {OldFinal()} -> {NewFinal()} | {FirstChangedStep()} |",
            ChangeKind.Added => $"| {Name} | added: {FileHash(NewBytes!)} | added: {NewFinal()} | |",
            ChangeKind.Removed => $"| {Name} | removed: {FileHash(OldBytes!)} | removed | |",
            _ => throw new InvalidOperationException($"{Name} is unchanged and has no row."),
        };

        private string NewFinal() => Hex(New!.Steps[^1].ExpectedHash);

        private string OldFinal() => Old is null ? "unreadable" : Hex(Old.Steps[^1].ExpectedHash);

        /// <summary>
        /// The first step whose expected hash differs from the old file's: within the steps both hold, the
        /// first different one; else the first step only one of them holds; <c>none</c> when every expected
        /// hash is the same. For a version 2 stream (016) a step differs when either expected hash does, the full
        /// hash or the version 1 part hash (always 0 in a version 1 stream).
        /// </summary>
        private string FirstChangedStep()
        {
            var steps = New!.Steps;
            if (Old is null)
            {
                return steps[0].Step.ToString(CultureInfo.InvariantCulture);
            }

            var common = System.Math.Min(Old.Steps.Count, steps.Count);
            for (var i = 0; i < common; i++)
            {
                if (Old.Steps[i].Step != steps[i].Step
                    || Old.Steps[i].ExpectedHash != steps[i].ExpectedHash
                    || Old.Steps[i].ExpectedV1PartHash != steps[i].ExpectedV1PartHash)
                {
                    return steps[i].Step.ToString(CultureInfo.InvariantCulture);
                }
            }

            if (steps.Count != Old.Steps.Count)
            {
                var longer = steps.Count > Old.Steps.Count ? steps : Old.Steps;
                return longer[common].Step.ToString(CultureInfo.InvariantCulture);
            }

            return "none";
        }
    }
}
