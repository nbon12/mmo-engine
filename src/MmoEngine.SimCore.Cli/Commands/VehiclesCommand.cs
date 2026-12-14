using System.Buffers.Binary;
using System.CommandLine;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;
using MmoEngine.SimCore.Cli.Agreement;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.Vehicles.Selection.Config;
using MmoEngine.SimCore.Vehicles.Selection.Decision;
using MmoEngine.SimCore.Vehicles.Selection.License;
using MmoEngine.SimCore.Vehicles.Selection.Locks;
using MmoEngine.SimCore.Vehicles.Selection.Orchestration;
using MmoEngine.SimCore.Vehicles.Selection.Report;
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
/// <c>vehicles identity: &lt;engine&gt;: &lt;reason&gt;</c> on stderr and exits 2 (Jolt's pin file lands with its
/// adapter).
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
/// (<see cref="VehicleChecksException"/>) prints a <c>vehicles checks: </c> line on stderr, writes nothing and exits 2.
/// After US1 scenarios 1 to 11 comes the generated streams' coverage check (<see cref="CoverageCheck"/>), over
/// <c>--seeds &lt;first&gt;-&lt;last&gt;</c> or one seed (default <c>1-50</c>, 1 to 999, as <c>agreement prepare</c>
/// takes it; another value prints <c>vehicles checks: --seeds &lt;value&gt;: give &lt;first&gt;-&lt;last&gt; or one
/// number, with 1 &lt;= first &lt;= last &lt;= 999</c> and exits 2 before the engine is built): its line is
/// <c>coverage vseed-&lt;nnn&gt;: pass|fail seeds=&lt;n&gt;, shortestPathMetres=&lt;m&gt;, fewestContactEvents=&lt;c&gt;,
/// airborneSeeds=&lt;a&gt; (bound minPathMetres=50, minContactEvents=1, minAirborneSeeds=1)</c>, the stream being the
/// first miss's seed's, else the first seed's.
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
/// <para>
/// <c>vehicles allocation --engine &lt;engine&gt; [--steps 1000] [--warmup 300] [--vehicles 8] [--fault &lt;code&gt;]</c>
/// (the selection's zero-allocation evidence, FR-025, tasks.md T105; <see cref="Allocation"/>) steps the same source on
/// the engine's server build from the catalog, never an instrumented copy: <c>--warmup</c> steps, then exactly
/// <c>--steps</c> counted steps, across which it counts the managed bytes this thread allocates
/// (<c>GC.GetAllocatedBytesForCurrentThread</c>), and prints <c>&lt;engine&gt;: &lt;b&gt; bytes over &lt;steps&gt; steps of
/// steady-&lt;n&gt; after &lt;warmup&gt; warm-up steps, &lt;r&gt; rejections</c>. It exits 0 when no byte was counted and 1
/// when one was; a faulting step, a counted window with a rejection and a refusal are handled as <c>vehicles
/// lockcount</c>'s are, its refusals printing a <c>vehicles allocation: </c> line (a native engine is refused only as
/// the catalog refuses it, since its managed side is counted the same way).
/// </para>
/// <para>
/// <c>vehicles license scan --engine &lt;engine&gt; --target server|browser --inputs &lt;dir&gt; --out &lt;inventory&gt;</c>
/// (FR-031; contracts/license-scan.md) runs the NuGet and runtime-pack collectors of this slice on a build's outputs
/// (<see cref="LicenseScan"/>) and writes the inventory atomically, printing <c>&lt;out&gt;: &lt;n&gt; components
/// (&lt;k&gt; nuget, &lt;r&gt; runtime-pack)</c>; a refusal prints one <c>vehicles license scan: </c> line, writes nothing
/// and exits 2. <c>vehicles license classify --inventory &lt;file&gt; [--boundary
/// simcore/vehicles/license/boundary.json]</c> classifies an inventory (<see cref="LicenseClassifier"/>) and prints the
/// result (<see cref="LicenseLines"/>), exiting 0 for Pass and 1 for Blocked; an inventory or boundary it cannot read
/// prints one <c>vehicles license classify: </c> line, nothing on stdout, and exits 2.
/// </para>
/// <para>
/// <c>vehicles decide --report &lt;file&gt; --out &lt;file&gt; [--fixtures]</c> (FR-026, FR-027;
/// contracts/decision-record.md) applies the decision rule to a validated selection report and writes the decision
/// record (<see cref="Decide"/>). <c>vehicles decision check-stale [--record …]</c> compares the record's fingerprint
/// with the repository's (FR-028, <see cref="CheckStale"/>), and <c>vehicles decision gate-plan [--record …]</c> prints
/// the vehicle agreement job's plan (FR-029, <see cref="GatePlanCommand"/>).
/// </para>
/// </remarks>
internal static partial class VehiclesCommand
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
            CreateAllocation(stdout, stderr, logger),
            CreateLicense(stdout, stderr, logger),
            CreateSelect(stdout, stderr, logger),
            CreateDecide(stdout, stderr, logger),
            CreateDecision(stdout, stderr, logger),
            CreateDivergence(stdout, stderr, logger),
            CreateSelectionConfig(stdout, stderr, logger),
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

    private const string LicenseScanName = "vehicles license scan";

    private const string LicenseClassifyName = "vehicles license classify";

    /// <summary>The license boundary <c>--boundary</c> defaults to.</summary>
    public const string DefaultBoundary = "simcore/vehicles/license/boundary.json";

    /// <summary>The license overrides the scan reads.</summary>
    public const string DefaultOverrides = "simcore/vehicles/license/overrides.json";

    private const string OutOption = "--out";

    private const string JsonOption = "--json";

    /// <summary>The vehicle test world's file under the vehicle content folder.</summary>
    private const string VehicleWorldFile = "vehicle-world.mmcd";

    private static Command CreateContent(TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        var output = PathOptions.RequireNonEmpty(new Option<string>("--out")
        {
            Description = "The collision file to write.",
            DefaultValueFactory = _ => CommandContext.InRepository(DefaultWorldOut),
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
            identity = EngineCatalog.Identity(engine, CommandContext.RepositoryRoot);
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
            DefaultValueFactory = _ => CommandContext.InRepository(StreamsCommand.DefaultVehicleContent),
        });
        var selection = PathOptions.RequireNonEmpty(new Option<string>("--selection-config")
        {
            Description = "The selection configuration.",
            DefaultValueFactory = _ => CommandContext.InRepository(DefaultSelectionConfig),
        });
        var output = PathOptions.RequireNonEmpty(new Option<string>("--out") { Description = "A file that also receives the output." });
        var json = PathOptions.RequireNonEmpty(new Option<string>("--json") { Description = "A file that receives the results as JSON, failures with their details (the selection run reads it)." });
        var seeds = new Option<string>("--seeds")
        {
            Description = "The generated streams' seeds of the coverage check: <first>-<last> or one number, 1 to 999.",
            DefaultValueFactory = _ => AgreementCommand.DefaultSeeds,
        };
        var fault = StreamsCommand.FaultOption();
        var checks = new Command("checks", "Runs US1 scenarios 1 to 11 and the generated streams' coverage check on the engine's server build.")
        {
            engine, streams, content, selection, seeds, output, json, fault,
        };
        checks.SetAction(parse =>
        {
            var name = parse.GetValue(engine)!;
            return Checks(
                new ChecksOptions(
                    name,
                    parse.GetValue(streams) ?? CommandContext.InRepository(StreamsCommand.VehicleStreams(name)),
                    parse.GetValue(content)!,
                    parse.GetValue(selection)!,
                    parse.GetValue(output),
                    parse.GetValue(fault))
                {
                    Json = parse.GetValue(json),
                    Seeds = parse.GetValue(seeds)!,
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

        if (!AgreementCommand.TryParseSeeds(options.Seeds, out var firstSeed, out var lastSeed))
        {
            stderr.Write($"{ChecksName}: --seeds {options.Seeds}: give <first>-<last> or one number, with 1 <= first <= last <= {AgreementCommand.MaxSeed}\n");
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
            results = VehicleChecks.Run(
                options.Engine,
                CommandContext.RepositoryRoot,
                options.Streams,
                options.Content,
                selection,
                options.Fault,
                scenarios: null,
                seeds: [.. Enumerable.Range(firstSeed, lastSeed - firstSeed + 1)],
                simcore: CommandContext.ChildSimcore);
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

        if (!TryLoadSteadyStateInputs(LockcountName, options.Vehicles, stderr, out var config, out var vehicleConfig, out var world))
        {
            return CliExitCodes.Usage;
        }

        LockCountRun run;
        try
        {
            run = ManagedLockCount.Run(
                options.Engine,
                CommandContext.RepositoryRoot,
                options.Fault,
                options.Vehicles,
                options.Warmup,
                options.Steps,
                config,
                vehicleConfig,
                world);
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

    private static Command CreateLicense(TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        var engine = EngineOption(required: true);
        var target = new Option<string>("--target") { Description = "The target whose build outputs are scanned: server or browser.", Required = true };
        var inputs = PathOptions.RequireNonEmpty(new Option<string>("--inputs") { Description = "The build's outputs.", Required = true });
        var output = PathOptions.RequireNonEmpty(new Option<string>("--out") { Description = "The inventory to write.", Required = true });
        var scan = new Command("scan", "Runs the license collectors on a build's outputs and writes the inventory.") { engine, target, inputs, output };
        scan.SetAction(parse => LicenseScan(
            new LicenseScanOptions(parse.GetValue(engine)!, parse.GetValue(target)!, parse.GetValue(inputs)!, parse.GetValue(output)!),
            stdout,
            stderr,
            logger));

        var inventory = PathOptions.RequireNonEmpty(new Option<string>("--inventory") { Description = "The inventory to classify.", Required = true });
        var boundary = PathOptions.RequireNonEmpty(new Option<string>("--boundary")
        {
            Description = "The license boundary.",
            DefaultValueFactory = _ => CommandContext.InRepository(DefaultBoundary),
        });
        var classify = new Command("classify", "Classifies an inventory and prints the license result.") { inventory, boundary };
        classify.SetAction(parse => LicenseClassify(parse.GetValue(inventory)!, parse.GetValue(boundary)!, stdout, stderr, logger));
        return new Command("license", "The license scan of FR-031 (contracts/license-scan.md).") { scan, classify };
    }

    /// <summary>
    /// Runs <c>vehicles license scan</c>: for <c>server</c> the one <c>*.deps.json</c> directly in <c>--inputs</c> (with the
    /// <c>&lt;app&gt;.runtimeconfig.json</c> beside it, when there is one, for the runtime pack), for <c>browser</c> its
    /// <c>project.assets.json</c> and <c>wwwroot/_framework/dotnet.js</c>; package nuspecs from NuGet's global packages
    /// folder (<c>NUGET_PACKAGES</c> when set, else <c>~/.nuget/packages</c>, <see cref="CommandContext.NuGetPackages"/>); the overrides of
    /// <see cref="DefaultOverrides"/>; paths relative to the repository in the working directory. Returns the exit code.
    /// </summary>
    internal static int LicenseScan(LicenseScanOptions options, TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        if (!Inventory.Targets.Contains(options.Target, StringComparer.Ordinal))
        {
            stderr.Write($"{LicenseScanName}: --target {options.Target}: give {string.Join(" or ", Inventory.Targets)}\n");
            return CliExitCodes.Usage;
        }

        if (!Directory.Exists(options.Inputs))
        {
            stderr.Write($"{LicenseScanName}: --inputs {options.Inputs}: the directory does not exist\n");
            return CliExitCodes.Usage;
        }

        if (OutputProblem(options.Out) is { } outputProblem)
        {
            stderr.Write($"{LicenseScanName}: --out {options.Out}: the file cannot be written ({outputProblem})\n");
            return CliExitCodes.Usage;
        }

        var repository = CommandContext.RepositoryRoot;
        var packages = CommandContext.NuGetPackages;
        Inventory inventory;
        try
        {
            var overrides = LicenseOverrides.Parse(File.ReadAllText(CommandContext.InRepository(DefaultOverrides)));
            inventory = string.Equals(options.Target, "server", StringComparison.Ordinal)
                ? BuildScan.Server(options.Engine, options.Inputs, packages, repository, overrides)
                : BuildScan.Browser(options.Engine, options.Inputs, packages, repository, overrides);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            stderr.Write($"{LicenseScanName}: {options.Engine} {options.Target}: {ex.Message}\n");
            return CliExitCodes.Usage;
        }

        var text = inventory.ToJson();
        try
        {
            AtomicFile.WriteAllText(options.Out, text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            stderr.Write($"{LicenseScanName}: --out {options.Out}: the file cannot be written ({ex.Message})\n");
            return CliExitCodes.Usage;
        }

        var nuget = inventory.Components.Count(c => c.Ecosystem == "nuget");
        stdout.Write(string.Create(
            CultureInfo.InvariantCulture,
            $"{options.Out}: {inventory.Components.Count} components ({nuget} nuget, {inventory.Components.Count - nuget} runtime-pack)\n"));
        logger.Information(
            "Scanned the {Target} build of {Engine} in {Inputs}: {Components} components into {Out}",
            options.Target,
            options.Engine,
            options.Inputs,
            inventory.Components.Count,
            options.Out);
        return CliExitCodes.Success;
    }

    /// <summary>The status inputs <c>vehicles select run --status-inputs</c> defaults to.</summary>
    public const string DefaultStatusInputs = "simcore/vehicles/fixtures/statuses";

    /// <summary>The runner class variable <c>vehicles select run</c> requires.</summary>
    public const string RunnerClassVariable = "MMO_RUNNER_CLASS";

    private const string SelectRunName = "vehicles select run";

    private const string ValidateReportName = "vehicles select validate-report";

    /// <summary><c>vehicles select</c>: <c>run</c> and <c>validate-report</c> (contracts/vehicles-cli.md#vehicles-select-run).</summary>
    private static Command CreateSelect(TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        var work = PathOptions.RequireNonEmpty(new Option<string>("--work") { Description = "The run's work directory: it must not exist or must be empty.", Required = true });
        var engines = PathOptions.RequireNonEmpty(new Option<string>("--engines") { Description = "The unpacked vehicle-engines artifact.", Required = true });
        var publish = PathOptions.RequireNonEmpty(new Option<string>("--publish") { Description = "The hosts' publish outputs and outcome files.", Required = true });
        var output = PathOptions.RequireNonEmpty(new Option<string>("--out") { Description = "The report to write.", Required = true });
        var statusInputs = PathOptions.RequireNonEmpty(new Option<string>("--status-inputs")
        {
            Description = "The status inputs the fixture engine runs, reported after the fixture pair.",
            DefaultValueFactory = _ => CommandContext.InRepository(DefaultStatusInputs),
        });
        var run = new Command("run", "Runs the selection over every candidate, the fixture pair and the status inputs, and writes the report.") { work, engines, publish, output, statusInputs };
        run.SetAction(parse => SelectRun(
            parse.GetValue(work)!,
            parse.GetValue(engines)!,
            parse.GetValue(publish)!,
            parse.GetValue(output)!,
            parse.GetValue(statusInputs)!,
            stdout,
            stderr,
            logger));

        var file = PathOptions.RequireNonEmpty(new Argument<string>("file") { Description = "The selection report to validate." });
        var validate = new Command("validate-report", "Validates a selection report.") { file };
        validate.SetAction(parse => ValidateReport(parse.GetValue(file)!, stdout, stderr, logger));
        return new Command("select", "The selection run and its report (contracts/selection-report.md).") { run, validate };
    }

    /// <summary>
    /// Runs <c>vehicles select run</c> in the repository of the working directory with the production child-process
    /// launcher and the child-process agreement runner, which runs each candidate's builds in a <c>simcore agreement
    /// run-build</c> child with the candidate's environment (tasks.md T162 adds the Node and Playwright runner), the runner
    /// class from <c>MMO_RUNNER_CLASS</c>; returns the run's exit code.
    /// </summary>
    internal static int SelectRun(string work, string engines, string publish, string output, string statusInputs, TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        var launcher = new ChildProcessLauncher(CommandContext.ChildSimcore);
        var options = new SelectionRunOptions
        {
            RepositoryRoot = CommandContext.RepositoryRoot,
            WorkDirectory = work,
            RunnerClass = Environment.GetEnvironmentVariable(RunnerClassVariable) ?? string.Empty,
            EnginesDirectory = engines,
            PublishDirectory = publish,
            StatusInputs = statusInputs,
            ReportPath = output,
            AgreementRunner = new ChildProcessAgreementRunner(launcher),
        };
        var result = SelectionRun.Run(options, launcher, stdout, stderr);
        logger.Information("Selection run into {Work}: exit {Exit}, {Candidates} candidates, report {Report}", work, result.ExitCode, result.Candidates.Count, output);
        return result.ExitCode;
    }

    /// <summary>
    /// Runs <c>vehicles select validate-report</c>: reads at most 16 MiB of the file, prints one <c>path: problem</c> line
    /// per problem and returns 0 valid, 1 invalid, 2 when the file cannot be read or is larger.
    /// </summary>
    internal static int ValidateReport(string path, TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        byte[]? bytes;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            bytes = BoundedRead.ReadAtMost(stream, SelectionReportValidator.MaxFileLength);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stderr.Write($"{ValidateReportName}: {path}: the file cannot be read ({ex.Message})\n");
            return CliExitCodes.Usage;
        }

        if (bytes is null)
        {
            stderr.Write($"{ValidateReportName}: {path}: the file holds more than {SelectionReportValidator.MaxFileLength} bytes, the limit for a selection report\n");
            return CliExitCodes.Usage;
        }

        var problems = SelectionReportValidator.ValidateUtf8(bytes);
        foreach (var problem in problems)
        {
            stdout.Write($"{problem}\n");
        }

        logger.Information("Validated selection report {Path}: {ProblemCount} problems", path, problems.Count);
        return problems.Count == 0 ? CliExitCodes.Success : CliExitCodes.Failed;
    }

    private const string DecideName = "vehicles decide";

    /// <summary><c>vehicles decide --report &lt;file&gt; --out &lt;file&gt; [--fixtures]</c> (contracts/decision-record.md#exit-codes-and-output).</summary>
    private static Command CreateDecide(TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        var report = PathOptions.RequireNonEmpty(new Option<string>("--report") { Description = "The validated selection report to decide.", Required = true });
        var output = PathOptions.RequireNonEmpty(new Option<string>("--out") { Description = "The decision record to write.", Required = true });
        var fixtures = new Option<bool>("--fixtures") { Description = "Decide over the report's fixture pair instead of the real candidates (the fixture self-check)." };
        var decide = new Command("decide", "Applies the decision rule (FR-026) to a selection report and writes the decision record.") { report, output, fixtures };
        decide.SetAction(parse => Decide(parse.GetValue(report)!, parse.GetValue(output)!, parse.GetValue(fixtures), stdout, stderr, logger));
        return decide;
    }

    /// <summary>
    /// Runs <c>vehicles decide</c>: reads at most 16 MiB of the report as <c>vehicles select validate-report</c> does (a
    /// file that is missing, a directory or larger is an unreadable input: a <c>vehicles decide: &lt;path&gt;: </c> line on
    /// stderr, exit 2), validates it (its <c>path: problem</c> lines on stdout, exit 1), applies the rule
    /// (<see cref="DecisionRule.Decide"/>; a report it cannot decide prints its problems the same way, exit 1), writes the
    /// record to <paramref name="output"/> atomically and prints one line per mode and the summary, exit 0 for every
    /// outcome. On exit 1 or 2 nothing is written.
    /// </summary>
    internal static int Decide(string reportPath, string output, bool fixtures, TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        byte[]? bytes;
        try
        {
            using var stream = new FileStream(reportPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            bytes = BoundedRead.ReadAtMost(stream, SelectionReportValidator.MaxFileLength);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stderr.Write($"{DecideName}: {reportPath}: the file cannot be read ({ex.Message})\n");
            return CliExitCodes.Usage;
        }

        if (bytes is null)
        {
            stderr.Write($"{DecideName}: {reportPath}: the file holds more than {SelectionReportValidator.MaxFileLength} bytes, the limit for a selection report\n");
            return CliExitCodes.Usage;
        }

        var problems = SelectionReportValidator.ValidateUtf8(bytes);
        if (problems.Count > 0)
        {
            WriteProblems(stdout, problems);
            logger.Information("Refused to decide {Report}: {ProblemCount} validation problems", reportPath, problems.Count);
            return CliExitCodes.Failed;
        }

        DecisionResult result;
        using (var document = JsonDocument.Parse(SkipByteOrderMark(bytes)))
        {
            result = DecisionRule.Decide(document.RootElement, fixtures);
        }

        if (result.Record is not { } record)
        {
            WriteProblems(stdout, result.Problems);
            logger.Information("Could not decide {Report}: {ProblemCount} problems", reportPath, result.Problems.Count);
            return CliExitCodes.Failed;
        }

        try
        {
            AtomicFile.WriteAllText(output, record.ToJson());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            stderr.Write($"{DecideName}: --out {output}: the file cannot be written ({ex.Message})\n");
            return CliExitCodes.Usage;
        }

        stdout.Write(record.Summary());
        logger.Information(
            "Decided {Report} into {Out}: {Outcomes}, conditional {Conditional}, provisional {Provisional}",
            reportPath,
            output,
            string.Join(", ", record.Modes.Select(mode => $"{mode.Mode} {mode.Outcome} {mode.Winner ?? "-"}")),
            record.Conditional,
            record.Provisional);
        return CliExitCodes.Success;
    }

    private const string CheckStaleName = "vehicles decision check-stale";

    private const string GatePlanName = "vehicles decision gate-plan";

    /// <summary>
    /// <c>vehicles decision check-stale [--record …]</c> and <c>vehicles decision gate-plan [--record …]</c>
    /// (contracts/decision-record.md#staleness-check and #gate-plan); <c>--record</c> defaults to the committed record,
    /// <see cref="DecisionRecord.DefaultPath"/> under the working directory.
    /// </summary>
    private static Command CreateDecision(TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        var staleRecord = PathOptions.RequireNonEmpty(new Option<string>("--record") { Description = $"The decision record (default {DecisionRecord.DefaultPath})." });
        var checkStale = new Command("check-stale", "Fails when the decision record's fingerprint no longer matches the repository (FR-028).") { staleRecord };
        checkStale.SetAction(parse => CheckStale(parse.GetValue(staleRecord), CommandContext.RepositoryRoot, InputFingerprint.Compute, stdout, stderr, logger));

        var planRecord = PathOptions.RequireNonEmpty(new Option<string>("--record") { Description = $"The decision record (default {DecisionRecord.DefaultPath})." });
        var gatePlan = new Command("gate-plan", "Prints the vehicle agreement job's plan as one JSON line (FR-029).") { planRecord };
        gatePlan.SetAction(parse => GatePlanCommand(parse.GetValue(planRecord), CommandContext.RepositoryRoot, stdout, stderr, logger));
        return new Command("decision", "The committed decision record's staleness check and gate plan.") { checkStale, gatePlan };
    }

    /// <summary>
    /// The whole of <c>vehicles decision check-stale</c> after option parsing: <paramref name="record"/> is <c>--record</c>,
    /// or null for <see cref="DecisionRecord.DefaultPath"/> under <paramref name="repositoryRoot"/>, where no file means
    /// <c>decision record: none</c> and exit 0. A named record that does not exist, or any record that fails to parse or
    /// validate, prints a <c>vehicles decision check-stale: </c> line naming its file on stderr and exits 2, as a
    /// repository whose inputs <paramref name="recompute"/> cannot read does. Otherwise it prints <c>provisional:
    /// &lt;condition&gt;</c> first when the record carries the flag, then one <c>stale: </c> line per input whose
    /// fingerprint differs from <c>recompute(repositoryRoot)</c>'s, then <c>decision record: stale</c> (exit 1) or
    /// <c>decision record: current</c> (exit 0).
    /// </summary>
    internal static int CheckStale(string? record, string repositoryRoot, Func<string, InputFingerprint> recompute, TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(recompute);
        if (ReadRecord(CheckStaleName, record, repositoryRoot, stderr, out var committed) is { } refused)
        {
            return refused;
        }

        if (committed is null)
        {
            stdout.Write($"{StalenessCheck.NoRecord}\n");
            logger.Information("No decision record at {Path}: nothing to go stale", DecisionRecord.DefaultPath);
            return CliExitCodes.Success;
        }

        InputFingerprint repository;
        try
        {
            repository = recompute(repositoryRoot);
        }
        catch (InvalidDataException ex)
        {
            stderr.Write($"{CheckStaleName}: {ex.Message}\n");
            return CliExitCodes.Usage;
        }

        var text = new StringBuilder();
        if (committed.ProvisionalCondition is { } condition)
        {
            text.Append("provisional: ").Append(condition).Append('\n');
        }

        var stale = StalenessCheck.Compare(committed.Fingerprint, repository);
        foreach (var input in stale)
        {
            text.Append(input.Line).Append('\n');
        }

        text.Append(stale.Count == 0 ? StalenessCheck.Current : StalenessCheck.Stale).Append('\n');
        stdout.Write(text.ToString());
        logger.Information("Checked the decision record {Record}: {StaleCount} inputs changed", record ?? DecisionRecord.DefaultPath, stale.Count);
        return stale.Count == 0 ? CliExitCodes.Success : CliExitCodes.Failed;
    }

    /// <summary>
    /// <c>vehicles decision gate-plan</c>: the plan line (<see cref="GatePlan.Line"/>) for the record, or for no record
    /// when <paramref name="record"/> is null and the default path holds no file, exit 0; a named record that does not
    /// exist or a record that fails to parse or validate exits 2 as <c>check-stale</c> does.
    /// </summary>
    internal static int GatePlanCommand(string? record, string repositoryRoot, TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        if (ReadRecord(GatePlanName, record, repositoryRoot, stderr, out var committed) is { } refused)
        {
            return refused;
        }

        var line = GatePlan.Line(committed);
        stdout.Write(line + "\n");
        logger.Information("Gate plan for {Record}: {Plan}", record ?? DecisionRecord.DefaultPath, line);
        return CliExitCodes.Success;
    }

    /// <summary>
    /// Reads the record named by <paramref name="record"/>, or the default one under <paramref name="repositoryRoot"/>:
    /// null and no refusal when no record is named and the default path holds no file; the exit code 2, with a line on
    /// stderr naming the file, when a named record does not exist or a record cannot be read or is not valid.
    /// </summary>
    private static int? ReadRecord(string command, string? record, string repositoryRoot, TextWriter stderr, out CommittedDecisionRecord? committed)
    {
        committed = null;
        var path = record ?? Path.Combine(repositoryRoot, Path.Combine(DecisionRecord.DefaultPath.Split('/')));
        if (!File.Exists(path))
        {
            if (record is null)
            {
                return null;
            }

            stderr.Write($"{command}: --record {path}: the file does not exist\n");
            return CliExitCodes.Usage;
        }

        try
        {
            committed = CommittedDecisionRecord.Read(path);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            stderr.Write($"{command}: {path}: {ex.Message}\n");
            return CliExitCodes.Usage;
        }
    }

    private static void WriteProblems(TextWriter stdout, IEnumerable<string> problems)
    {
        foreach (var problem in problems)
        {
            stdout.Write($"{problem}\n");
        }
    }

    /// <summary>The bytes after a leading UTF-8 byte order mark, which <see cref="SelectionReportValidator.ValidateUtf8"/> also skips.</summary>
    private static ReadOnlyMemory<byte> SkipByteOrderMark(byte[] bytes) =>
        bytes.AsSpan().StartsWith("\uFEFF"u8) ? bytes.AsMemory(3) : bytes;

    /// <summary>Runs <c>vehicles license classify</c> and returns the exit code: 0 Pass, 1 Blocked, 2 when it cannot read its inputs.</summary>
    internal static int LicenseClassify(string inventoryPath, string boundaryPath, TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        if (!TryReadLicenseFile(inventoryPath, "--inventory", Inventory.Parse, stderr, out var inventory)
            || !TryReadLicenseFile(boundaryPath, "--boundary", Boundary.Parse, stderr, out var boundary))
        {
            return CliExitCodes.Usage;
        }

        var result = LicenseClassifier.Classify(inventory, boundary);
        stdout.Write(LicenseLines(result));
        logger.Information(
            "Classified {Inventory}: {Verdict}, {Components} components, {Blocked} blocked, {Boundary} boundary",
            inventoryPath,
            result.Verdict,
            result.ComponentCount,
            result.Blocked.Count,
            result.Boundary.Count);
        return result.Verdict == LicenseVerdict.Pass ? CliExitCodes.Success : CliExitCodes.Failed;
    }

    /// <summary>
    /// The license result as <c>vehicles license classify</c> prints it: <c>&lt;verdict&gt;: &lt;n&gt; components,
    /// &lt;b&gt; blocked, &lt;k&gt; boundary</c>, then one <c>blocked &lt;component&gt; &lt;version&gt;: &lt;reason&gt;,
    /// expression &lt;expression or none&gt;</c> line per blocked component and one <c>boundary &lt;component&gt;:
    /// &lt;expression&gt; (&lt;evidence&gt;)</c> line per boundary component, in the result's order.
    /// </summary>
    internal static string LicenseLines(LicenseResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        var text = new StringBuilder();
        text.Append(string.Create(
            CultureInfo.InvariantCulture,
            $"{result.Verdict}: {result.ComponentCount} components, {result.Blocked.Count} blocked, {result.Boundary.Count} boundary\n"));
        foreach (var blocked in result.Blocked)
        {
            text.Append($"blocked {blocked.Component} {blocked.Version}: {blocked.Reason}, expression {blocked.Expression ?? "none"}\n");
        }

        foreach (var within in result.Boundary)
        {
            text.Append($"boundary {within.Component}: {within.Expression} ({within.Evidence})\n");
        }

        return text.ToString();
    }

    /// <summary>Reads and parses one of <c>classify</c>'s files, or prints why it cannot and returns false.</summary>
    private static bool TryReadLicenseFile<T>(string path, string option, Func<string, T> parse, TextWriter stderr, [NotNullWhen(true)] out T? value)
        where T : class
    {
        value = null;
        if (!File.Exists(path))
        {
            stderr.Write($"{LicenseClassifyName}: {option} {path}: the file does not exist\n");
            return false;
        }

        try
        {
            value = parse(File.ReadAllText(path));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            stderr.Write($"{LicenseClassifyName}: {option} {path}: {ex.Message}\n");
            return false;
        }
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
    /// <c>--json</c>, the file that receives the results as <see cref="CheckResultJson"/>, or null; <see cref="Seeds"/> is
    /// <c>--seeds</c>, the coverage check's seeds as given (<c>1-50</c> by default).
    /// </summary>
    internal sealed record ChecksOptions(string Engine, string Streams, string Content, string SelectionConfig, string? Out, string? Fault)
    {
        public string? Json { get; init; }

        public string Seeds { get; init; } = AgreementCommand.DefaultSeeds;
    }

    private const string DivergenceName = "vehicles divergence";

    /// <summary>
    /// <c>vehicles divergence --work &lt;dir&gt; [--require &lt;builds&gt;] [--selection-config simcore/vehicles/selection.json]
    /// [--summary &lt;file&gt;]</c> (contracts/vehicles-cli.md, <c>vehicles</c> commands; US5, FR-022; tasks.md T111).
    /// </summary>
    private static Command CreateDivergence(TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        var work = PathOptions.RequireNonEmpty(new Option<string>("--work") { Description = "The vehicle work directory whose builds ran (manifest version 2).", Required = true });
        var require = new Option<string>("--require")
        {
            Description = "The builds to measure, comma-separated; every required build of the manifest's modes by default.",
        };
        var selection = PathOptions.RequireNonEmpty(new Option<string>("--selection-config")
        {
            Description = "The selection configuration, whose divergence bounds are applied.",
            DefaultValueFactory = _ => CommandContext.InRepository(DefaultSelectionConfig),
        });
        var summary = PathOptions.RequireNonEmpty(new Option<string>("--summary") { Description = "A Markdown file to append the summary section to." });
        var divergence = new Command("divergence", "Measures every required build's windowed errors against the server's (US5) and writes report/divergence.json.")
        {
            work, require, selection, summary,
        };
        divergence.SetAction(parse => Divergence(
            new DivergenceOptions(parse.GetValue(work)!, parse.GetValue(require), parse.GetValue(selection)!, parse.GetValue(summary)),
            stdout,
            stderr,
            logger));
        return divergence;
    }

    /// <summary>
    /// Runs <c>vehicles divergence</c> and returns the exit code. It first removes any <c>report/divergence.json</c> an
    /// earlier run left, so no exit 2 leaves one behind. It reads the selection configuration's bounds, the manifest's
    /// <c>modes</c> and each <c>streams[]</c> entry's <c>name</c>, <c>steps</c> and <c>windowSteps</c>, then every
    /// <c>server/&lt;stream&gt;.windows</c>, each checked to be whole windows whose records are the steps after their start
    /// steps (<see cref="DivergenceWindows.Read"/>), to tile its stream (<see cref="DivergenceWindows.TilingProblem"/>) and
    /// to hold states the measurement can read, with at least one vehicle and finite values
    /// (<see cref="DivergenceMeasurement.Errors"/> of the server's records against themselves), before any build's file is
    /// read; then every required build's
    /// <c>&lt;build&gt;/&lt;stream&gt;.windows</c>, checked to be whole windows and to restart where the server's do
    /// (<see cref="DivergenceWindows.HeadsProblem"/>), and measured against the server's records with
    /// <see cref="DivergenceMeasurement.Measure"/>; it never reads a stream or a <c>.records</c> file. Once every build is
    /// measured it writes <c>report/divergence.json</c> (<see cref="DivergenceResultJson"/>) atomically, appends the summary
    /// section when <c>--summary</c> is given, prints one line per result (<see cref="DivergenceLine"/>) and
    /// <c>vehicles divergence: &lt;n&gt; results, &lt;w&gt; within bounds, &lt;b&gt; beyond bounds</c>, and exits 0 when every
    /// result is within bounds and 1 when one is beyond. It exits 2 with nothing on stdout and no
    /// <c>report/divergence.json</c> when it cannot run, with one <c>vehicles divergence: </c> line on stderr: a selection
    /// configuration that does not exist, a manifest that is missing, unreadable or not version 2, an unknown
    /// <c>--require</c> build, a <c>.windows</c> file that is missing, is not whole windows (an empty file holds none), does
    /// not tile the stream or holds states that cannot be measured (the server's), or restarts elsewhere than the server's
    /// or holds states that cannot be paired with the server's (a build's), each named by its own work-relative path
    /// (<c>&lt;build&gt;/&lt;stream&gt;.windows</c>), or a <c>report/divergence.json</c> or <c>--summary</c> that cannot be
    /// written (the report is then removed); an invalid selection configuration prints one
    /// <c>vehicles divergence: &lt;file&gt;: &lt;path&gt;: &lt;message&gt;</c> line per validation error, as
    /// <c>vehicles checks</c> does.
    /// </summary>
    internal static int Divergence(DivergenceOptions options, TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(options);

        // An earlier run's report goes first, so that no exit 2 leaves a report behind.
        var directory = new WorkDirectory(options.Work);
        var reportPath = directory.FullPath(DivergenceResultJson.WorkFile);
        if (DeleteDivergenceReport(reportPath) is { } stale)
        {
            stderr.Write($"{DivergenceName}: the report cannot be written (an earlier {DivergenceResultJson.WorkFile} cannot be removed: {stale})\n");
            return CliExitCodes.Usage;
        }

        if (!File.Exists(options.SelectionConfig))
        {
            stderr.Write($"{DivergenceName}: --selection-config {options.SelectionConfig}: the file does not exist\n");
            return CliExitCodes.Usage;
        }

        var load = SelectionConfigValidator.Load(options.SelectionConfig);
        if (load.Config is not { } selection)
        {
            foreach (var error in load.Errors)
            {
                stderr.Write($"{DivergenceName}: {options.SelectionConfig}: {error.Path}: {error.Message}\n");
            }

            return CliExitCodes.Usage;
        }

        if (!TryReadVehicleManifest(directory, options.Work, stderr, out var manifest, out var vehicles))
        {
            return CliExitCodes.Usage;
        }

        var known = BuildNames.RequiredFor(vehicles.Modes);
        if (!BuildNames.TryParseRequire(options.Require ?? string.Join(',', known), known, out var required, out var unknown))
        {
            stderr.Write($"{DivergenceName}: --require names the unknown build {unknown}; the known builds are {string.Join(", ", known)}\n");
            return CliExitCodes.Usage;
        }

        // Every server file is read and checked before any build's is, and nothing is written until every build is measured.
        var server = new Dictionary<string, (IReadOnlyList<DivergenceWindow> Windows, byte[] Records)>(StringComparer.Ordinal);
        foreach (var stream in manifest.Streams)
        {
            if (!TryReadWindows(directory, BuildNames.Server, stream.Name, stderr, out var windows))
            {
                return CliExitCodes.Usage;
            }

            var relative = WorkDirectory.WindowsFile(BuildNames.Server, stream.Name);
            if (DivergenceWindows.TilingProblem(windows, stream.Steps, WindowStepsOf(stream, vehicles)) is { } tiling)
            {
                stderr.Write($"{DivergenceName}: {relative}: {tiling}\n");
                return CliExitCodes.Usage;
            }

            // The server's own states are checked here, under the server's file, before any build is measured against
            // them: measured against themselves, they must decode and give at least one sample, every error finite.
            var records = DivergenceWindows.Records(windows);
            IReadOnlyList<DivergenceSample> self;
            try
            {
                self = DivergenceMeasurement.Errors(records, records);
            }
            catch (ArgumentException ex)
            {
                stderr.Write($"{DivergenceName}: {relative}: the records cannot be measured ({WithoutParameter(ex)})\n");
                return CliExitCodes.Usage;
            }

            if (ServerSamplesProblem(self) is { } unmeasurable)
            {
                stderr.Write($"{DivergenceName}: {relative}: the records cannot be measured ({unmeasurable})\n");
                return CliExitCodes.Usage;
            }

            server.Add(stream.Name, (windows, records));
        }

        // Each required build's windows are read, held to the server's and measured before anything is written.
        var results = new List<DivergenceResult>();
        foreach (var mode in vehicles.Modes)
        {
            foreach (var build in BuildNames.VehicleRequired[mode].Where(build => required.Contains(build, StringComparer.Ordinal)))
            {
                foreach (var stream in manifest.Streams)
                {
                    var relative = WorkDirectory.WindowsFile(build, stream.Name);
                    if (!TryReadWindows(directory, build, stream.Name, stderr, out var windows))
                    {
                        return CliExitCodes.Usage;
                    }

                    var (serverWindows, serverRecords) = server[stream.Name];
                    if (DivergenceWindows.HeadsProblem(serverWindows, windows) is { } problem)
                    {
                        stderr.Write($"{DivergenceName}: {relative}: {problem}\n");
                        return CliExitCodes.Usage;
                    }

                    try
                    {
                        results.Add(DivergenceMeasurement.Measure(
                            mode,
                            build,
                            stream.Name,
                            WindowStepsOf(stream, vehicles),
                            serverRecords,
                            DivergenceWindows.Records(windows),
                            selection.Divergence));
                    }
                    catch (ArgumentException ex)
                    {
                        stderr.Write($"{DivergenceName}: {relative}: the records cannot be measured against the server's ({WithoutParameter(ex)})\n");
                        return CliExitCodes.Usage;
                    }
                }
            }
        }

        var beyond = results.Count(result => result.Verdict == DivergenceVerdict.BeyondBounds);
        var totalLine = string.Create(
            CultureInfo.InvariantCulture,
            $"{DivergenceName}: {results.Count} results, {results.Count - beyond} within bounds, {beyond} beyond bounds");
        try
        {
            directory.Write(DivergenceResultJson.WorkFile, Encoding.UTF8.GetBytes(DivergenceResultJson.Write(results)));
            if (options.Summary is { } summary)
            {
                AgreementReport.AppendSummary(summary, DivergenceSummary(results, totalLine));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // A summary that cannot be appended leaves no report either: an exit 2 never leaves report/divergence.json.
            var removal = DeleteDivergenceReport(reportPath) is { } left ? $"; {DivergenceResultJson.WorkFile} cannot be removed: {left}" : string.Empty;
            stderr.Write($"{DivergenceName}: the report cannot be written ({ex.Message}){removal}\n");
            return CliExitCodes.Usage;
        }

        var text = new StringBuilder();
        foreach (var result in results)
        {
            text.Append(DivergenceLine(result)).Append('\n');
        }

        text.Append(totalLine).Append('\n');
        stdout.Write(text.ToString());
        logger.Information(
            "Measured the divergence of {Work}: {Results} results, {Beyond} beyond bounds",
            options.Work,
            results.Count,
            beyond);
        return beyond == 0 ? CliExitCodes.Success : CliExitCodes.Failed;
    }

    /// <summary>
    /// Why the server's records, measured against themselves (<paramref name="self"/>), cannot be measured against a build's,
    /// or null: they hold no vehicle, so no build has a sample, or a vehicle's position, orientation or linear velocity is
    /// not finite, so every build's error there is not finite either.
    /// </summary>
    private static string? ServerSamplesProblem(IReadOnlyList<DivergenceSample> self)
    {
        if (self.Count == 0)
        {
            return "their states hold no vehicle";
        }

        foreach (var sample in self)
        {
            if (!double.IsFinite(sample.Position) || !double.IsFinite(sample.Orientation) || !double.IsFinite(sample.LinearVelocity))
            {
                return string.Create(CultureInfo.InvariantCulture, $"at step {sample.Step}, vehicle {sample.Vehicle} has a position, orientation or linear velocity that is not finite");
            }
        }

        return null;
    }

    /// <summary>
    /// <paramref name="ex"/>'s message without the <c> (Parameter '&lt;name&gt;')</c> that .NET appends to an
    /// <see cref="ArgumentException"/>'s message: the command names the file itself, so the parameter's name says nothing.
    /// </summary>
    private static string WithoutParameter(ArgumentException ex)
    {
        if (ex.ParamName is not { Length: > 0 } name)
        {
            return ex.Message;
        }

        // The suffix as this runtime writes it: the message of an exception with an empty message and the same parameter.
        var suffix = new ArgumentException(string.Empty, name).Message;
        return suffix.Length > 0 && ex.Message.EndsWith(suffix, StringComparison.Ordinal) ? ex.Message[..^suffix.Length] : ex.Message;
    }

    /// <summary>A manifest stream's window, its <c>windowSteps</c>, or ⌈windows.seconds × rate⌉ where it has none.</summary>
    private static int WindowStepsOf(ManifestStream stream, ManifestVehicles vehicles) =>
        stream.WindowSteps ?? DivergenceMeasurement.WindowSteps(vehicles.WindowSeconds, stream.StepRateHz);

    /// <summary>
    /// Removes <paramref name="path"/>, <c>report/divergence.json</c>, when it exists, and returns null; or returns why it
    /// cannot be removed.
    /// </summary>
    private static string? DeleteDivergenceReport(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message;
        }
    }

    /// <summary>
    /// One result as <c>vehicles divergence</c> prints it: <c>&lt;mode&gt; &lt;build&gt; &lt;stream&gt;: &lt;verdict&gt;,
    /// position &lt;max&gt; (p99 &lt;p99&gt;, step &lt;s&gt;, vehicle &lt;v&gt;), orientation …, linearVelocity …</c>, the step
    /// and vehicle left out of a quantity whose maximum is 0, every number in invariant round-trip form.
    /// </summary>
    internal static string DivergenceLine(DivergenceResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return $"{result.Mode} {result.Build} {result.Stream}: {result.Verdict}, position {Statistic(result.Position)}, orientation {Statistic(result.Orientation)}, linearVelocity {Statistic(result.LinearVelocity)}";

        static string Statistic(DivergenceStatistic statistic) => statistic.Step is { } step && statistic.Vehicle is { } vehicle
            ? string.Create(CultureInfo.InvariantCulture, $"{statistic.Max:R} (p99 {statistic.P99:R}, step {step}, vehicle {vehicle})")
            : string.Create(CultureInfo.InvariantCulture, $"{statistic.Max:R} (p99 {statistic.P99:R})");
    }

    /// <summary>The <c>--summary</c> section: a <c>## Vehicle divergence</c> heading, the total line and one table row per result.</summary>
    private static string DivergenceSummary(IReadOnlyList<DivergenceResult> results, string totalLine)
    {
        var text = new StringBuilder();
        text.Append("\n## Vehicle divergence\n\n").Append(totalLine).Append("\n\n");
        text.Append("| Mode | Build | Stream | Window steps | Position max (m) | Orientation max (deg) | Linear velocity max (m/s) | Verdict |\n");
        text.Append("| --- | --- | --- | --- | --- | --- | --- | --- |\n");
        foreach (var result in results)
        {
            text.Append(string.Create(
                CultureInfo.InvariantCulture,
                $"| {result.Mode} | {result.Build} | {result.Stream} | {result.WindowSteps} | {result.Position.Max:R} | {result.Orientation.Max:R} | {result.LinearVelocity.Max:R} | {result.Verdict} |\n"));
        }

        return text.ToString();
    }

    /// <summary>
    /// Reads <paramref name="directory"/>'s manifest, which must be a vehicle work directory's (version 2), or prints why it
    /// cannot (a <c>vehicles divergence: </c> line) and returns false.
    /// </summary>
    private static bool TryReadVehicleManifest(
        WorkDirectory directory,
        string work,
        TextWriter stderr,
        [NotNullWhen(true)] out AgreementManifest? manifest,
        [NotNullWhen(true)] out ManifestVehicles? vehicles)
    {
        manifest = null;
        vehicles = null;
        var path = directory.FullPath(WorkDirectory.ManifestFile);
        if (!File.Exists(path))
        {
            stderr.Write($"{DivergenceName}: --work {work}: {WorkDirectory.ManifestFile} does not exist\n");
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            manifest = AgreementManifest.Read(document.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
        {
            stderr.Write($"{DivergenceName}: --work {work}: {WorkDirectory.ManifestFile} cannot be read ({ex.Message})\n");
            return false;
        }

        if (manifest.Vehicles is not { } read)
        {
            stderr.Write($"{DivergenceName}: --work {work}: {WorkDirectory.ManifestFile} is not a vehicle work directory's (manifest format version 2), so it has no windows\n");
            return false;
        }

        vehicles = read;
        return true;
    }

    /// <summary>
    /// Reads and checks <c>&lt;build&gt;/&lt;stream&gt;.windows</c>, or prints why it cannot, naming the file by its
    /// work-relative path, and returns false. A <c>&lt;stream&gt;.windows.error.txt</c> means the build wrote it instead of
    /// its windows, so a <c>.windows</c> file beside it is an earlier run's and is not read, as <c>agreement compare</c>
    /// counts the error file whether or not a <c>.windows</c> file is there.
    /// </summary>
    private static bool TryReadWindows(WorkDirectory directory, string build, string stream, TextWriter stderr, [NotNullWhen(true)] out IReadOnlyList<DivergenceWindow>? windows)
    {
        windows = null;
        var relative = WorkDirectory.WindowsFile(build, stream);
        var path = directory.FullPath(relative);
        var error = WorkDirectory.WindowsErrorFile(build, stream);
        var errorWritten = File.Exists(directory.FullPath(error));
        if (!File.Exists(path))
        {
            var instead = errorWritten ? $"; the build wrote {error} instead" : string.Empty;
            stderr.Write($"{DivergenceName}: {relative}: the file does not exist{instead}\n");
            return false;
        }

        if (errorWritten)
        {
            stderr.Write($"{DivergenceName}: {relative}: the build wrote {error} instead, so the file is an earlier run's\n");
            return false;
        }

        try
        {
            windows = DivergenceWindows.Read(File.ReadAllBytes(path));
            return true;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            stderr.Write($"{DivergenceName}: {relative}: {ex.Message}\n");
            return false;
        }
    }

    private const string SelectionConfigCheckName = "vehicles selection-config check";

    /// <summary>The network profiles <c>vehicles selection-config check --profiles</c> defaults to.</summary>
    public const string DefaultProfiles = "harness/profiles";

    /// <summary>
    /// <c>vehicles selection-config check [&lt;file&gt;] [--profiles harness/profiles]</c> (contracts/vehicles-cli.md,
    /// <c>vehicles</c> commands; US5 scenario 6, FR-022; tasks.md T112).
    /// </summary>
    private static Command CreateSelectionConfig(TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        var file = PathOptions.RequireNonEmpty(new Argument<string>("file")
        {
            Description = $"The selection configuration to check (default {DefaultSelectionConfig}).",
            Arity = ArgumentArity.ZeroOrOne,
            DefaultValueFactory = _ => CommandContext.InRepository(DefaultSelectionConfig),
        });
        var profiles = PathOptions.RequireNonEmpty(new Option<string>("--profiles")
        {
            Description = "The folder of network profiles whose reconciliation spans the window must cover.",
            DefaultValueFactory = _ => CommandContext.InRepository(DefaultProfiles),
        });
        var check = new Command("check", "Validates the selection configuration and runs the window check over every network profile.") { file, profiles };
        check.SetAction(parse => SelectionConfigCheck(parse.GetValue(file)!, parse.GetValue(profiles)!, stdout, stderr, logger));
        return new Command("selection-config", "The selection configuration (contracts/selection-config.md).") { check };
    }

    /// <summary>
    /// Runs <c>vehicles selection-config check</c> and returns the exit code: it validates <paramref name="path"/>
    /// (<see cref="SelectionConfigValidator.Check"/>) and prints its <c>&lt;path&gt;: &lt;message&gt;</c> lines on stdout
    /// when it is invalid (exit 1; the window check does not run, having no window); else it runs
    /// <see cref="WindowCheck.Run"/> over <paramref name="profilesDirectory"/> and prints its failure lines in pair order
    /// (exit 1), or nothing when every pair is covered (exit 0). A file it cannot check exits 2 with nothing on stdout and
    /// one <c>vehicles selection-config check: </c> line on stderr naming it: a configuration file that does not exist,
    /// cannot be read or is longer than <see cref="SelectionConfigValidator.MaxFileLength"/>, a profiles folder that does
    /// not exist or holds no <c>*.json</c>, or a profile that is not JSON or lacks a member the check reads.
    /// </summary>
    internal static int SelectionConfigCheck(string path, string profilesDirectory, TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        if (!File.Exists(path))
        {
            stderr.Write($"{SelectionConfigCheckName}: {path}: the file does not exist\n");
            return CliExitCodes.Usage;
        }

        byte[]? bytes;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            bytes = BoundedRead.ReadAtMost(stream, SelectionConfigValidator.MaxFileLength);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            stderr.Write($"{SelectionConfigCheckName}: {path}: the file cannot be read ({ex.Message})\n");
            return CliExitCodes.Usage;
        }

        if (bytes is null)
        {
            stderr.Write(string.Create(
                CultureInfo.InvariantCulture,
                $"{SelectionConfigCheckName}: {path}: the file holds more than {SelectionConfigValidator.MaxFileLength} bytes, the limit for a selection configuration\n"));
            return CliExitCodes.Usage;
        }

        string text;
        using (var reader = new StreamReader(new MemoryStream(bytes, writable: false), Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        {
            text = reader.ReadToEnd();
        }

        var load = SelectionConfigValidator.Check(text);
        if (load.Config is not { } selection)
        {
            var errors = new StringBuilder();
            foreach (var error in load.Errors)
            {
                errors.Append(error.Path).Append(": ").Append(error.Message).Append('\n');
            }

            stdout.Write(errors.ToString());
            logger.Information("Checked the selection configuration {Path}: {ErrorCount} errors, so no window check", path, load.Errors.Count);
            return CliExitCodes.Failed;
        }

        WindowCheckResult result;
        try
        {
            result = WindowCheck.Run(selection, profilesDirectory);
        }
        catch (InvalidDataException ex)
        {
            stderr.Write($"{SelectionConfigCheckName}: {ex.Message}\n");
            return CliExitCodes.Usage;
        }

        var failures = new StringBuilder();
        foreach (var failure in result.Failures)
        {
            failures.Append(failure).Append('\n');
        }

        stdout.Write(failures.ToString());
        logger.Information(
            "Checked the selection configuration {Path} over {Profiles}: {Pairs} pairs, {Failures} not covered",
            path,
            profilesDirectory,
            result.Pairs.Count,
            result.Failures.Count);
        return result.Covered ? CliExitCodes.Success : CliExitCodes.Failed;
    }

    /// <summary><c>vehicles divergence</c>'s options: <see cref="Require"/> and <see cref="Summary"/> are null when not given.</summary>
    internal sealed record DivergenceOptions(string Work, string? Require, string SelectionConfig, string? Summary);

    /// <summary><c>vehicles lockcount</c>'s options.</summary>
    internal sealed record LockcountOptions(string Engine, int Steps, int Warmup, int Vehicles, string? Fault);

    /// <summary><c>vehicles license scan</c>'s options.</summary>
    internal sealed record LicenseScanOptions(string Engine, string Target, string Inputs, string Out);
}
