using System.CommandLine;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.Vehicles.Selection.Allocation;
using Serilog;

namespace MmoEngine.SimCore.Cli.Commands;

/// <summary><c>vehicles allocation</c>, the selection's zero-allocation evidence (tasks.md T105), and the steady-state inputs it shares with <c>vehicles lockcount</c>.</summary>
internal static partial class VehiclesCommand
{
    private const string AllocationName = "vehicles allocation";

    private static Command CreateAllocation(TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        var engine = EngineOption(required: true);
        var steps = new Option<int>("--steps") { Description = "The counted steps.", DefaultValueFactory = _ => 1000 };
        var warmup = new Option<int>("--warmup") { Description = "The warm-up steps before the counted window.", DefaultValueFactory = _ => 300 };
        var vehicles = new Option<int>("--vehicles") { Description = "The vehicles of the steady-state source steady-<n>.", DefaultValueFactory = _ => 8 };
        var fault = StreamsCommand.FaultOption();
        var allocation = new Command("allocation", "Counts the managed bytes the engine's warmed-up vehicle step allocates (FR-025, the selection's evidence).")
        {
            engine, steps, warmup, vehicles, fault,
        };
        allocation.SetAction(parse => Allocation(
            new AllocationOptions(parse.GetValue(engine)!, parse.GetValue(steps), parse.GetValue(warmup), parse.GetValue(vehicles), parse.GetValue(fault)),
            stdout,
            stderr,
            logger));
        return allocation;
    }

    /// <summary>
    /// Runs <c>vehicles allocation</c> with <paramref name="options"/> and returns the exit code: the engine's server build
    /// from the catalog (<c>EngineCatalog.Create</c>, with the fault for the fixture), stepped by
    /// <see cref="AllocationCount.Count"/> on the committed vehicle configuration and world.
    /// </summary>
    internal static int Allocation(AllocationOptions options, TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (StreamsCommand.FaultProblem(options.Engine, options.Fault) is { } faultProblem)
        {
            stderr.Write($"{AllocationName}: {faultProblem}\n");
            return CliExitCodes.Usage;
        }

        if (options.Steps < 1 || options.Warmup < 0 || options.Vehicles < 1)
        {
            stderr.Write(string.Create(
                CultureInfo.InvariantCulture,
                $"{AllocationName}: --steps {options.Steps}, --warmup {options.Warmup}, --vehicles {options.Vehicles}: the counted steps and the vehicles must be at least 1 and the warm-up steps at least 0\n"));
            return CliExitCodes.Usage;
        }

        if (!StreamsCommand.TryCreateEngine(AllocationName, options.Engine, options.Fault, stderr, out var factory))
        {
            return CliExitCodes.Usage;
        }

        if (!TryLoadSteadyStateInputs(AllocationName, options.Vehicles, stderr, out var config, out var vehicleConfig, out var world))
        {
            return CliExitCodes.Usage;
        }

        AllocationCountRun run;
        try
        {
            run = AllocationCount.Count(options.Engine, factory, options.Vehicles, options.Warmup, options.Steps, config, vehicleConfig, world);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or ArgumentException)
        {
            stderr.Write($"{AllocationName}: {options.Engine}: {ex.Message}\n");
            return CliExitCodes.Usage;
        }

        return WriteAllocationCount(options.Engine, run, stdout, stderr, logger);
    }

    /// <summary>
    /// Writes <paramref name="run"/>, <paramref name="engine"/>'s counted window, as <c>vehicles allocation</c> prints it
    /// (contracts/vehicles-cli.md, <c>vehicles</c> commands) and returns its exit code: a faulted step's line
    /// <c>&lt;engine&gt;: steady-&lt;n&gt; step &lt;s&gt; faulted: &lt;code&gt; at &lt;path&gt;</c> and 1; else the summary
    /// <c>&lt;engine&gt;: &lt;b&gt; bytes over &lt;steps&gt; steps of steady-&lt;n&gt; after &lt;warmup&gt; warm-up steps,
    /// &lt;r&gt; rejections</c>, then 2 when a counted step had a rejection, 1 when a byte was counted and 0 when none was.
    /// </summary>
    internal static int WriteAllocationCount(string engine, AllocationCountRun run, TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        ArgumentException.ThrowIfNullOrEmpty(engine);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        ArgumentNullException.ThrowIfNull(logger);
        if (run.Result is not { } result)
        {
            stdout.Write(string.Create(CultureInfo.InvariantCulture, $"{engine}: {run.Source} step {run.FaultedStep} faulted: {run.Fault}\n"));
            logger.Information("Allocation count of {Engine} on {Source}: step {Step} faulted with {Fault}", engine, run.Source, run.FaultedStep, run.Fault);
            return CliExitCodes.Failed;
        }

        stdout.Write(string.Create(
            CultureInfo.InvariantCulture,
            $"{engine}: {result.Bytes} bytes over {result.Steps} steps of {result.Source} after {result.WarmupSteps} warm-up steps, {result.Rejections} rejections\n"));
        logger.Information(
            "Allocation count of {Engine} on {Source}: {Bytes} bytes over {Steps} steps after {Warmup} warm-up steps, {Rejections} rejections",
            engine,
            result.Source,
            result.Bytes,
            result.Steps,
            result.WarmupSteps,
            result.Rejections);
        if (result.Rejections > 0)
        {
            stderr.Write(string.Create(CultureInfo.InvariantCulture, $"{AllocationName}: the counted window had {result.Rejections} rejections; its steps must all be valid steady-state steps\n"));
            return CliExitCodes.Usage;
        }

        return result.Bytes == 0 ? CliExitCodes.Success : CliExitCodes.Failed;
    }

    /// <summary>
    /// The steady-state source's inputs that <c>vehicles lockcount</c> and <c>vehicles allocation</c> share: the committed
    /// vehicle configuration (valid, with a <c>vehicles</c> section whose <c>maxVehicles</c> holds <paramref name="vehicles"/>)
    /// and the committed vehicle world, each under the repository root (<see cref="CommandContext.InRepository"/>). Each refusal prints a <c>&lt;<paramref name="command"/>&gt;: </c> line on
    /// <paramref name="stderr"/> and returns false.
    /// </summary>
    private static bool TryLoadSteadyStateInputs(
        string command,
        int vehicles,
        TextWriter stderr,
        [NotNullWhen(true)] out SimConfig? config,
        [NotNullWhen(true)] out VehicleConfig? vehicleConfig,
        [NotNullWhen(true)] out CollisionWorld? world)
    {
        config = null;
        vehicleConfig = null;
        world = null;
        var load = SimConfigJson.Load(CommandContext.InRepository(StreamsCommand.DefaultVehicleConfig));
        var configErrors = load.Config is null ? load.Errors : SimConfigValidator.Errors(load.Config, load.VehicleConfig);
        if (configErrors.Count > 0 || load.Config is null || load.VehicleConfig is null)
        {
            stderr.Write($"{command}: the configuration {StreamsCommand.DefaultVehicleConfig} is invalid or has no vehicles section\n");
            return false;
        }

        if (vehicles > load.VehicleConfig.MaxVehicles)
        {
            stderr.Write(string.Create(CultureInfo.InvariantCulture, $"{command}: --vehicles {vehicles}: more than vehicles.maxVehicles ({load.VehicleConfig.MaxVehicles})\n"));
            return false;
        }

        if (!ContentFiles.TryLoadAll(CommandContext.InRepository(StreamsCommand.DefaultVehicleContent), command, stderr, out var names, out var worlds))
        {
            return false;
        }

        var found = names.Select((name, index) => (name, index)).FirstOrDefault(n => string.Equals(Path.GetFileName(n.name), VehicleWorldFile, StringComparison.Ordinal));
        if (found.name is null)
        {
            stderr.Write($"{command}: the collision file {Path.Combine(StreamsCommand.DefaultVehicleContent, VehicleWorldFile)} does not exist\n");
            return false;
        }

        config = load.Config;
        vehicleConfig = load.VehicleConfig;
        world = worlds[found.index];
        return true;
    }

    /// <summary><c>vehicles allocation</c>'s options.</summary>
    internal sealed record AllocationOptions(string Engine, int Steps, int Warmup, int Vehicles, string? Fault);
}
