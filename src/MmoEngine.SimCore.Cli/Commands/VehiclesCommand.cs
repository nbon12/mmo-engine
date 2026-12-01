using System.Buffers.Binary;
using System.CommandLine;
using System.Globalization;
using System.Text;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.Vehicles.Selection.Config;
using MmoEngine.SimCore.Vehicles.Selection.Locks;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Server.Checks;
using Serilog;

namespace MmoEngine.SimCore.Cli.Commands;

/// <summary>
/// <c>vehicles</c> (specs/016-vehicle-physics-selection/contracts/vehicles-cli.md#vehicles-commands): the
/// vehicle selection's own commands. Each reads the repository it runs in, so it runs from the repository
/// root, as every <c>simcore</c> command does.
/// </summary>
/// <remarks>
/// <para>
/// <c>vehicles content generate [--out simcore/vehicles/content/vehicle-world.mmcd]</c> encodes
/// <see cref="VehicleWorldGenerator.Generate"/> as <c>MMCD</c> v1, writes it through <see cref="AtomicFile"/> and
/// prints <c>&lt;path&gt;: &lt;bytes&gt; bytes, checksum &lt;x16&gt;</c>, the checksum being the file's XxHash64
/// trailer, as 015's <c>content generate</c> does for the test world (FR-007). When the file cannot be written,
/// it prints <c>vehicles content generate: &lt;path&gt;: the file cannot be written (&lt;reason&gt;)</c>, writes
/// nothing and exits 2.
/// </para>
/// <para>
/// <c>vehicles identity --engine &lt;engine&gt;</c> prints <c>&lt;engine&gt; &lt;release&gt; &lt;fingerprint&gt;</c>
/// (16 lowercase hex digits) from <c>simcore/vehicles/engines/&lt;engine&gt;.json</c> and its identity inputs
/// (<see cref="EngineCatalog.Identity"/>) and exits 0. <c>--engine</c> takes one of
/// <see cref="EngineCatalog.Names"/>, matched ordinally; another value, or none, is a usage error (exit 2)
/// that names the value. A pin file or an identity input that cannot be read, or a refused pin file, prints
/// <c>vehicles identity: &lt;engine&gt;: &lt;reason&gt;</c> on stderr and exits 2 (Jolt's and Rapier's pin files
/// land with their adapters).
/// </para>
/// <para>
/// <c>vehicles checks --engine &lt;engine&gt; [--streams simcore/vehicles/streams/&lt;engine&gt;] [--content
/// simcore/vehicles/content] [--selection-config simcore/vehicles/selection.json] [--out &lt;file&gt;] [--fault
/// &lt;code&gt;]</c> runs <see cref="VehicleChecks.Run"/> with the repository in the working directory and prints one
/// <c>&lt;scenario&gt; &lt;stream&gt;: pass|fail &lt;measured&gt; (bound &lt;bound&gt;)</c> line per check, in scenario
/// order, the values as <c>&lt;name&gt;=&lt;value&gt;</c> pairs joined by <c>", "</c> in invariant round-trip form; a
/// check that measured nothing (its step faulted or its stream is not comparable) prints its reason code in place of
/// the values, and a <c>fail</c> line's measured part then adds <c>step=&lt;n&gt;</c> when its failure names a step
/// (<see cref="CheckLine"/>). Then the total
/// <c>vehicles checks: &lt;n&gt; checks, &lt;p&gt; pass, &lt;f&gt; fail</c>; <c>--out</c> receives the same text, written
/// atomically, and <c>--json</c> the results as <see cref="CheckResultJson"/> writes them, each failure with its details,
/// also atomically (the selection run's server-checks phase reads it, tasks.md T078); the two are written together or
/// not at all (<see cref="WriteTogether"/>). It exits 0 when every check passed and 1 when any failed. <c>--fault</c>
/// takes <c>--engine fixture</c> only; a refused fault or engine, a selection configuration that does not validate, an
/// <c>--out</c> or <c>--json</c> that cannot be written (a directory, or a file whose directory does not exist, refused
/// before the checks run; any other write failure once they ran, printed as <c>vehicles checks: --out|--json
/// &lt;file&gt;: the file cannot be written (&lt;reason&gt;)</c>), or a check that cannot run
/// (<see cref="VehicleChecksException"/>) prints a <c>vehicles checks: </c> line on stderr, writes nothing and exits 2. The coverage check of the generated
/// streams and its <c>--seeds</c> option land with tasks.md T092.
/// </para>
/// <para>
/// <c>vehicles lockcount --engine &lt;engine&gt; [--steps 1000] [--warmup 300] [--vehicles 8] [--fault &lt;code&gt;]</c>
/// (US1 scenario 12, FR-034; research R16) steps the steady-state source <c>steady-&lt;n&gt;</c> at 30 Hz on the
/// committed vehicle configuration and world (<see cref="SteadyStateSource"/>, <see cref="ManagedLockCount"/>):
/// <c>--warmup</c> steps, then exactly <c>--steps</c> counted steps on the engine's instrumented copy, and prints
/// <c>&lt;engine&gt;: &lt;c&gt; lock calls over &lt;steps&gt; steps of steady-&lt;n&gt; after &lt;warmup&gt; warm-up steps,
/// &lt;r&gt; rejections</c>, then one <c>&lt;member&gt; in &lt;method&gt;: &lt;count&gt;</c> line per site that ran. It exits 0
/// when no lock was counted and 1 when one was. A step that faults ends the run with the line
/// <c>&lt;engine&gt;: steady-&lt;n&gt; step &lt;s&gt; faulted: &lt;code&gt; at &lt;path&gt;</c> and exit 1, the lock check's
/// <c>StepFaulted</c> failure (plan.md, the T077 decision). A counted window with a rejection prints its line and exits 2,
/// since its steps were not the steady state's. It exits 2, printing a <c>vehicles lockcount: </c> line on stderr, when it
/// cannot run: a refused engine or fault (the commands' shared refusals), a native engine, whose counter is the
/// <c>LD_PRELOAD</c> interposer this process does not load (<c>the counter is missing</c>), a count out of range, or a
/// configuration, world or assembly it cannot read.
/// </para>
/// </remarks>
internal static class VehiclesCommand
{
    /// <summary>The <c>vehicles</c> command with its subcommands.</summary>
    public static Command Create(TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        ArgumentNullException.ThrowIfNull(logger);
        return new Command("vehicles", "The vehicle physics selection's commands (specs/016-vehicle-physics-selection/contracts/vehicles-cli.md).")
        {
            CreateContent(stdout, stderr, logger),
            CreateIdentity(stdout, stderr, logger),
            CreateChecks(stdout, stderr, logger),
            CreateLockcount(stdout, stderr, logger),
        };
    }

    /// <summary>An <c>--engine</c> option that takes one of <see cref="EngineCatalog.Names"/>.</summary>
    internal static Option<string> EngineOption(bool required)
    {
        var option = new Option<string>("--engine")
        {
            Description = $"The engine: {string.Join(", ", EngineCatalog.Names)}.",
            Required = required,
        };
        option.AcceptOnlyFromAmong([.. EngineCatalog.Names]);
        return option;
    }

    /// <summary>Where the vehicle world is written when <c>--out</c> is not given.</summary>
    public const string DefaultWorldOut = "simcore/vehicles/content/vehicle-world.mmcd";

    /// <summary>The selection configuration <c>--selection-config</c> defaults to.</summary>
    public const string DefaultSelectionConfig = "simcore/vehicles/selection.json";

    private const string ChecksName = "vehicles checks";

    private const string LockcountName = "vehicles lockcount";

    private const string OutOption = "--out";

    private const string JsonOption = "--json";

    /// <summary>The vehicle test world's file under the vehicle content folder.</summary>
    private const string VehicleWorldFile = "vehicle-world.mmcd";

    private static Command CreateContent(TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        var output = PathOptions.RequireNonEmpty(new Option<string>("--out")
        {
            Description = "The collision file to write.",
            DefaultValueFactory = _ => DefaultWorldOut,
        });
        var generate = new Command("generate", "Writes the deterministic vehicle test world.") { output };
        generate.SetAction(parse => GenerateWorld(parse.GetValue(output)!, stdout, stderr, logger));
        return new Command("content", "The vehicle test world.") { generate };
    }

    /// <summary>Writes the vehicle world to <paramref name="path"/> and returns the exit code.</summary>
    internal static int GenerateWorld(string path, TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        var bytes = CollisionFile.Encode(VehicleWorldGenerator.Generate());
        var checksum = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(bytes.Length - sizeof(ulong)));
        try
        {
            AtomicFile.WriteAllBytes(path, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            stderr.Write($"vehicles content generate: {path}: the file cannot be written ({ex.Message})\n");
            return CliExitCodes.Usage;
        }

        stdout.Write(string.Create(CultureInfo.InvariantCulture, $"{path}: {bytes.Length} bytes, checksum {checksum:x16}\n"));
        logger.Information("Wrote the vehicle world {Path}: {Length} bytes, checksum {Checksum:x16}", path, bytes.Length, checksum);
        return CliExitCodes.Success;
    }

    private static Command CreateIdentity(TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        var engine = EngineOption(required: true);
        var identity = new Command("identity", "Prints the engine's identity from its pin file and identity inputs.") { engine };
        identity.SetAction(parse => Identity(parse.GetValue(engine)!, stdout, stderr, logger));
        return identity;
    }

    /// <summary>Prints <paramref name="engine"/>'s identity from the repository in the working directory and returns the exit code.</summary>
    internal static int Identity(string engine, TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        EngineIdentity identity;
        try
        {
            identity = EngineCatalog.Identity(engine, Directory.GetCurrentDirectory());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            stderr.Write($"vehicles identity: {engine}: {ex.Message}\n");
            return CliExitCodes.Usage;
        }

        stdout.Write(string.Create(CultureInfo.InvariantCulture, $"{engine} {identity.Release} {identity.Fingerprint:x16}\n"));
        logger.Information("Engine {Engine}: release {Release}, fingerprint {Fingerprint:x16}", engine, identity.Release, identity.Fingerprint);
        return CliExitCodes.Success;
    }

    private static Command CreateChecks(TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        var engine = EngineOption(required: true);
        var streams = PathOptions.RequireNonEmpty(new Option<string>("--streams") { Description = $"The engine's committed streams; {StreamsCommand.VehicleStreamsRoot}/<engine>." });
        var content = PathOptions.RequireNonEmpty(new Option<string>("--content")
        {
            Description = "The folder of collision files.",
            DefaultValueFactory = _ => StreamsCommand.DefaultVehicleContent,
        });
        var selection = PathOptions.RequireNonEmpty(new Option<string>("--selection-config")
        {
            Description = "The selection configuration.",
            DefaultValueFactory = _ => DefaultSelectionConfig,
        });
        var output = PathOptions.RequireNonEmpty(new Option<string>("--out") { Description = "A file that also receives the output." });
        var json = PathOptions.RequireNonEmpty(new Option<string>("--json") { Description = "A file that receives the results as JSON, failures with their details (the selection run reads it)." });
        var fault = StreamsCommand.FaultOption();
        var checks = new Command("checks", "Runs US1 scenarios 1 to 11 on the engine's server build.") { engine, streams, content, selection, output, json, fault };
        checks.SetAction(parse =>
        {
            var name = parse.GetValue(engine)!;
            return Checks(
                new ChecksOptions(
                    name,
                    parse.GetValue(streams) ?? StreamsCommand.VehicleStreams(name),
                    parse.GetValue(content)!,
                    parse.GetValue(selection)!,
                    parse.GetValue(output),
                    parse.GetValue(fault))
                {
                    Json = parse.GetValue(json),
                },
                stdout,
                stderr,
                logger);
        });
        return checks;
    }

    /// <summary>Runs <c>vehicles checks</c> with <paramref name="options"/> and returns the exit code.</summary>
    internal static int Checks(ChecksOptions options, TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        if (StreamsCommand.FaultProblem(options.Engine, options.Fault) is { } faultProblem)
        {
            stderr.Write($"{ChecksName}: {faultProblem}\n");
            return CliExitCodes.Usage;
        }

        if (!StreamsCommand.TryCreateEngine(ChecksName, options.Engine, options.Fault, stderr, out _))
        {
            return CliExitCodes.Usage;
        }

        var load = SelectionConfigValidator.Load(options.SelectionConfig);
        if (load.Config is not { } selection)
        {
            foreach (var error in load.Errors)
            {
                stderr.Write($"{ChecksName}: {options.SelectionConfig}: {error.Path}: {error.Message}\n");
            }

            return CliExitCodes.Usage;
        }

        foreach (var (option, path) in Outputs(options))
        {
            if (OutputProblem(path) is { } outputProblem)
            {
                stderr.Write($"{ChecksName}: {option} {path}: the file cannot be written ({outputProblem})\n");
                return CliExitCodes.Usage;
            }
        }

        IReadOnlyList<CheckResult> results;
        try
        {
            results = VehicleChecks.Run(options.Engine, Directory.GetCurrentDirectory(), options.Streams, options.Content, selection, options.Fault);
        }
        catch (VehicleChecksException ex)
        {
            stderr.Write($"{ChecksName}: {ex.Message}\n");
            return CliExitCodes.Usage;
        }
        catch (EngineNotBuiltException ex)
        {
            stderr.Write($"{ex.Message}\n");
            return CliExitCodes.Usage;
        }

        var text = new StringBuilder();
        foreach (var result in results)
        {
            text.Append(CheckLine(result)).Append('\n');
        }

        var failed = results.Count(r => r.Verdict != CheckVerdict.Pass);
        text.Append(string.Create(CultureInfo.InvariantCulture, $"{ChecksName}: {results.Count} checks, {results.Count - failed} pass, {failed} fail\n"));
        var outputs = Outputs(options)
            .Select(output => (output.Option, output.Path, Bytes: Encoding.UTF8.GetBytes(
                string.Equals(output.Option, OutOption, StringComparison.Ordinal) ? text.ToString() : CheckResultJson.Write(results))))
            .ToArray();
        if (!WriteTogether(outputs, stderr))
        {
            return CliExitCodes.Usage;
        }

        stdout.Write(text.ToString());
        logger.Information(
            "Ran {Count} checks on {Engine} over {Streams}: {Passed} pass, {Failed} fail",
            results.Count,
            options.Engine,
            options.Streams,
            results.Count - failed,
            failed);
        return failed == 0 ? CliExitCodes.Success : CliExitCodes.Failed;
    }

    /// <summary><c>vehicles checks</c>' output files: <c>--out</c> and then <c>--json</c>, each when given.</summary>
    private static IEnumerable<(string Option, string Path)> Outputs(ChecksOptions options)
    {
        if (options.Out is { } path)
        {
            yield return (OutOption, path);
        }

        if (options.Json is { } json)
        {
            yield return (JsonOption, json);
        }
    }

    /// <summary>
    /// Why <paramref name="path"/> cannot receive an output file, or null: it is a directory, or its directory does not
    /// exist. Checked before the checks run, so a run whose results could not be written is refused at once (exit 2)
    /// rather than after minutes of stepping.
    /// </summary>
    private static string? OutputProblem(string path)
    {
        string target;
        try
        {
            target = Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return ex.Message;
        }

        if (Directory.Exists(target))
        {
            return "it is a directory";
        }

        return Path.GetDirectoryName(target) is { } directory && Directory.Exists(directory) ? null : "its directory does not exist";
    }

    /// <summary>
    /// Writes every one of <paramref name="outputs"/> or none (contracts/vehicles-cli.md, <c>vehicles checks</c>: exit 2
    /// "with nothing written"): each is staged beside its target first (<see cref="AtomicFile.Stage"/>), and only once all
    /// are staged is each renamed over its target. A file that cannot be staged prints <c>vehicles checks: &lt;option&gt;
    /// &lt;path&gt;: the file cannot be written (&lt;reason&gt;)</c>, every staged file is deleted, no target changes, and it
    /// returns false.
    /// </summary>
    private static bool WriteTogether(IReadOnlyList<(string Option, string Path, byte[] Bytes)> outputs, TextWriter stderr)
    {
        var staged = new List<AtomicFile.Staged>(outputs.Count);
        try
        {
            foreach (var (option, path, bytes) in outputs)
            {
                try
                {
                    staged.Add(AtomicFile.Stage(path, bytes));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    stderr.Write($"{ChecksName}: {option} {path}: the file cannot be written ({ex.Message})\n");
                    return false;
                }
            }

            for (var i = 0; i < staged.Count; i++)
            {
                try
                {
                    staged[i].Commit();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    stderr.Write($"{ChecksName}: {outputs[i].Option} {outputs[i].Path}: the file cannot be written ({ex.Message})\n");
                    return false;
                }
            }

            return true;
        }
        finally
        {
            foreach (var file in staged)
            {
                file.Dispose();
            }
        }
    }

    private static Command CreateLockcount(TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        var engine = EngineOption(required: true);
        var steps = new Option<int>("--steps") { Description = "The counted steps.", DefaultValueFactory = _ => 1000 };
        var warmup = new Option<int>("--warmup") { Description = "The warm-up steps before the counted window.", DefaultValueFactory = _ => 300 };
        var vehicles = new Option<int>("--vehicles") { Description = "The vehicles of the steady-state source steady-<n>.", DefaultValueFactory = _ => 8 };
        var fault = StreamsCommand.FaultOption();
        var lockcount = new Command("lockcount", "Counts the lock calls of the engine's warmed-up vehicle step (US1 scenario 12).") { engine, steps, warmup, vehicles, fault };
        lockcount.SetAction(parse => Lockcount(
            new LockcountOptions(parse.GetValue(engine)!, parse.GetValue(steps), parse.GetValue(warmup), parse.GetValue(vehicles), parse.GetValue(fault)),
            stdout,
            stderr,
            logger));
        return lockcount;
    }

    /// <summary>Runs <c>vehicles lockcount</c> with <paramref name="options"/> and returns the exit code.</summary>
    internal static int Lockcount(LockcountOptions options, TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        if (StreamsCommand.FaultProblem(options.Engine, options.Fault) is { } faultProblem)
        {
            stderr.Write($"{LockcountName}: {faultProblem}\n");
            return CliExitCodes.Usage;
        }

        if (options.Steps < 1 || options.Warmup < 0 || options.Vehicles < 1)
        {
            stderr.Write(string.Create(
                CultureInfo.InvariantCulture,
                $"{LockcountName}: --steps {options.Steps}, --warmup {options.Warmup}, --vehicles {options.Vehicles}: the counted steps and the vehicles must be at least 1 and the warm-up steps at least 0\n"));
            return CliExitCodes.Usage;
        }

        if (!StreamsCommand.TryCreateEngine(LockcountName, options.Engine, options.Fault, stderr, out _))
        {
            return CliExitCodes.Usage;
        }

        if (!ManagedLockCount.IsManaged(options.Engine))
        {
            stderr.Write($"{LockcountName}: {options.Engine}: the counter is missing; a native engine's lock calls are counted by the LD_PRELOAD interposer (research R16)\n");
            return CliExitCodes.Usage;
        }

        var load = SimConfigJson.Load(StreamsCommand.DefaultVehicleConfig);
        var configErrors = load.Config is null ? load.Errors : SimConfigValidator.Errors(load.Config, load.VehicleConfig);
        if (configErrors.Count > 0 || load.VehicleConfig is null)
        {
            stderr.Write($"{LockcountName}: the configuration {StreamsCommand.DefaultVehicleConfig} is invalid or has no vehicles section\n");
            return CliExitCodes.Usage;
        }

        if (options.Vehicles > load.VehicleConfig.MaxVehicles)
        {
            stderr.Write(string.Create(CultureInfo.InvariantCulture, $"{LockcountName}: --vehicles {options.Vehicles}: more than vehicles.maxVehicles ({load.VehicleConfig.MaxVehicles})\n"));
            return CliExitCodes.Usage;
        }

        if (!ContentFiles.TryLoadAll(StreamsCommand.DefaultVehicleContent, LockcountName, stderr, out var names, out var worlds))
        {
            return CliExitCodes.Usage;
        }

        var world = names.Select((name, index) => (name, index)).FirstOrDefault(n => string.Equals(Path.GetFileName(n.name), VehicleWorldFile, StringComparison.Ordinal));
        if (world.name is null)
        {
            stderr.Write($"{LockcountName}: the collision file {Path.Combine(StreamsCommand.DefaultVehicleContent, VehicleWorldFile)} does not exist\n");
            return CliExitCodes.Usage;
        }

        LockCountRun run;
        try
        {
            run = ManagedLockCount.Run(
                options.Engine,
                Directory.GetCurrentDirectory(),
                options.Fault,
                options.Vehicles,
                options.Warmup,
                options.Steps,
                load.Config!,
                load.VehicleConfig,
                worlds[world.index]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or BadImageFormatException or ArgumentException)
        {
            stderr.Write($"{LockcountName}: {options.Engine}: {ex.Message}\n");
            return CliExitCodes.Usage;
        }

        return WriteLockCount(options.Engine, run, stdout, stderr, logger);
    }

    /// <summary>
    /// Writes <paramref name="run"/>, <paramref name="engine"/>'s counted window, as <c>vehicles lockcount</c> prints it
    /// (contracts/vehicles-cli.md, <c>vehicles</c> commands) and returns its exit code: a faulted step's line and 1; else the
    /// summary line and one <c>&lt;member&gt; in &lt;method&gt;: &lt;count&gt;</c> line per counted site, then 2 when a
    /// counted step had a rejection, 1 when a lock was counted and 0 when none was.
    /// </summary>
    internal static int WriteLockCount(string engine, LockCountRun run, TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        ArgumentException.ThrowIfNullOrEmpty(engine);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        ArgumentNullException.ThrowIfNull(logger);
        if (run.Result is not { } result)
        {
            stdout.Write(string.Create(CultureInfo.InvariantCulture, $"{engine}: {run.Source} step {run.FaultedStep} faulted: {run.Fault}\n"));
            logger.Information("Lock count of {Engine} on {Source}: step {Step} faulted with {Fault}", engine, run.Source, run.FaultedStep, run.Fault);
            return CliExitCodes.Failed;
        }

        var text = new StringBuilder();
        text.Append(string.Create(
            CultureInfo.InvariantCulture,
            $"{engine}: {result.LockCalls} lock calls over {result.Steps} steps of {result.Source} after {result.WarmupSteps} warm-up steps, {result.Rejections} rejections\n"));
        foreach (var site in result.Counted)
        {
            text.Append(string.Create(CultureInfo.InvariantCulture, $"{site.Function}: {site.Count}\n"));
        }

        stdout.Write(text.ToString());
        logger.Information(
            "Lock count of {Engine} on {Source}: {LockCalls} lock calls at {Sites} sites over {Steps} steps after {Warmup} warm-up steps, {Rejections} rejections",
            engine,
            result.Source,
            result.LockCalls,
            result.Counted.Count,
            result.Steps,
            result.WarmupSteps,
            result.Rejections);
        if (result.Rejections > 0)
        {
            stderr.Write(string.Create(CultureInfo.InvariantCulture, $"{LockcountName}: the counted window had {result.Rejections} rejections; its steps must all be valid steady-state steps\n"));
            return CliExitCodes.Usage;
        }

        return result.LockCalls == 0 ? CliExitCodes.Success : CliExitCodes.Failed;
    }

    /// <summary>
    /// One check's line: <c>&lt;scenario&gt; &lt;stream&gt;: pass|fail &lt;measured&gt; (bound &lt;bound&gt;)</c>. A check
    /// that measured nothing (its step faulted or its stream is not comparable) prints its reason code in place of the
    /// measured values, and a failure's step follows as <c>step=&lt;n&gt;</c>, so a step fault reads
    /// <c>fail StepFaulted, step=&lt;n&gt;</c> and is never taken for a value outside its bound.
    /// </summary>
    internal static string CheckLine(CheckResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var measured = Pairs(result.Measured);
        if (measured.Count == 0)
        {
            measured.Add(result.Failure?.Reason ?? "none");
        }

        if (result.Failure?.Step is { } step)
        {
            measured.Add(string.Create(CultureInfo.InvariantCulture, $"step={step}"));
        }

        var verdict = result.Verdict switch
        {
            CheckVerdict.Pass => "pass",
            CheckVerdict.Fail => "fail",
            _ => "notrun",
        };
        return $"{result.Scenario} {result.Stream ?? "none"}: {verdict} {string.Join(", ", measured)} (bound {string.Join(", ", Pairs(result.Bounds))})";
    }

    private static List<string> Pairs(IReadOnlyDictionary<string, double> values) =>
        [.. values.Select(pair => string.Concat(pair.Key, "=", pair.Value.ToString("R", CultureInfo.InvariantCulture)))];

    /// <summary>
    /// <c>vehicles checks</c>' options, with <see cref="Streams"/> already defaulted for the engine; <see cref="Json"/> is
    /// <c>--json</c>, the file that receives the results as <see cref="CheckResultJson"/>, or null.
    /// </summary>
    internal sealed record ChecksOptions(string Engine, string Streams, string Content, string SelectionConfig, string? Out, string? Fault)
    {
        public string? Json { get; init; }
    }

    /// <summary><c>vehicles lockcount</c>'s options.</summary>
    internal sealed record LockcountOptions(string Engine, int Steps, int Warmup, int Vehicles, string? Fault);
}
