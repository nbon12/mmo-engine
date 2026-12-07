using System.Collections.Immutable;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Vehicles.Selection.Config;

namespace MmoEngine.SimCore.Vehicles.Server.Checks;

/// <summary>
/// The checks of <c>simcore vehicles checks</c> (specs/016-vehicle-physics-selection/contracts/vehicles-cli.md): US1
/// scenarios 1 to 11 on an engine's server build over its committed streams, each check on a fresh engine instance
/// except scenario 9, which loads one instance twice, and scenario 8, which runs two child <c>streams verify</c>
/// processes; then the generated streams' coverage check (<see cref="CoverageCheck"/>, FR-010), which builds
/// <c>vseed-&lt;nnn&gt;</c> for each seed on a fresh instance. Each check disposes every instance it creates once it is
/// done with it (contracts/engine-adapter.md#interface, Ownership).
/// </summary>
/// <remarks>
/// <para>
/// The streams each scenario reads (data-model.md, Vehicle scenarios, "Backs"): US1.1 and US1.9 the three
/// flat-acceleration streams; US1.2 <c>brake-to-stop</c>, braking from the first step whose command to vehicle 0 holds
/// <c>Back</c>; US1.3 <c>turning-circle</c>; US1.4 <c>rolling-terrain</c>; US1.5 <c>ramp-jump</c> over the ramp mesh;
/// US1.6 the three collision streams and <c>pile-up</c>; US1.7 <c>thin-wall</c> against the thin wall's mesh; US1.8 every
/// stream of the folder; US1.10 every named stream; US1.11 <c>rejected-commands</c>. Scenarios 1 to 7 run their streams
/// on a fresh instance each and read the records with the stream's own vehicle configuration at its rate. A scenario
/// over several streams gives the result of the first that fails, in that order, else the first's. The coverage check
/// reads no committed stream: it generates each seed's stream from the committed vehicle configuration
/// (<see cref="VehicleConfigPath"/> under the repository) on <c>vehicle-world.mmcd</c> of the content directory.
/// </para>
/// <para>
/// A step fault is that check's <c>StepFaulted</c> failure, and a stream the build cannot compare (another engine
/// identity or revision) its <c>StreamNotComparable</c> failure. Anything else that stops a check from running (a
/// missing folder or stream, a refused stream or configuration, a collision world that is not supplied, an engine that
/// refuses to load) throws <see cref="VehicleChecksException"/>, which <c>vehicles checks</c> exits 2 for. The engine is
/// built first, by <see cref="EngineCatalog.Create"/>, so its own refusals come before any folder is read; the coverage
/// check's configuration and world are read before any check runs.
/// </para>
/// </remarks>
public static class VehicleChecks
{
    /// <summary>The scenarios the checks give, in order.</summary>
    public static ImmutableArray<string> Scenarios { get; } =
    [
        AccelerationCheck.Scenario,
        BrakingCheck.Scenario,
        TurningCheck.Scenario,
        TerrainPenetrationCheck.Scenario,
        RampJumpCheck.Scenario,
        CollisionCheck.Scenario,
        ThinWallCheck.Scenario,
        ReproducibilityCheck.Scenario,
        RepeatRunCheck.Scenario,
        ServerResetCheck.Scenario,
        RejectionCheck.Scenario,
    ];

    /// <summary>The vehicle configuration the coverage check generates its streams from, under the repository root.</summary>
    public const string VehicleConfigPath = "simcore/vehicles/config/default.json";

    /// <summary>The collision file of the content directory the coverage check generates its streams on.</summary>
    public const string VehicleWorldFile = "vehicle-world.mmcd";

    private const string BrakeToStop = "brake-to-stop";
    private const string TurningCircle = "turning-circle";
    private const string RollingTerrain = "rolling-terrain";
    private const string RampJump = "ramp-jump";
    private const string ThinWall = "thin-wall";
    private const string RejectedCommands = "rejected-commands";

    private static readonly string[] FlatAcceleration = ["flat-accel-20hz", "flat-accel-30hz", "flat-accel-60hz"];

    private static readonly string[] Collisions = ["collide-head-on", "collide-side", "collide-rear", "pile-up"];

    /// <summary>
    /// Runs the checks of <paramref name="scenarios"/> (every scenario and the coverage check when null), in scenario
    /// order and the coverage check (<see cref="CoverageCheck.Scenario"/>) last, on <paramref name="engine"/>'s server
    /// build with <paramref name="fault"/> (the fixture only), over the streams of <paramref name="streamsDirectory"/>
    /// and the collision worlds of <paramref name="contentDirectory"/>; the coverage check over the generated streams of
    /// <paramref name="seeds"/> (<see cref="CoverageCheck.DefaultSeeds"/>, 1 to 50, when null). The engine's pin file and
    /// identity inputs, and the coverage check's vehicle configuration, are read under <paramref name="repositoryRoot"/>.
    /// </summary>
    /// <returns>One result per scenario run, in scenario order, then the coverage check's when it ran.</returns>
    /// <exception cref="ArgumentException">An argument is null or empty, a scenario is neither one of <see cref="Scenarios"/> nor the coverage check, <paramref name="seeds"/> is empty or holds a seed outside [1, 999], or the engine or fault is refused.</exception>
    /// <exception cref="EngineNotBuiltException">The engine has no server factory.</exception>
    /// <exception cref="VehicleChecksException">A check cannot run, or the process fails the engine's <see cref="VectorWidthGuard"/>; the message says why.</exception>
    public static IReadOnlyList<CheckResult> Run(
        string engine,
        string repositoryRoot,
        string streamsDirectory,
        string contentDirectory,
        SelectionConfig selection,
        string? fault = null,
        IReadOnlyCollection<string>? scenarios = null,
        IReadOnlyList<int>? seeds = null) =>
        Run(engine, repositoryRoot, streamsDirectory, contentDirectory, selection, fault, scenarios, seeds, ReproducibilityCheck.RunningSimcore);

    /// <summary>
    /// <see cref="Run(string, string, string, string, SelectionConfig, string?, IReadOnlyCollection{string}?, IReadOnlyList{int}?)"/>
    /// with US1 scenario 8's two child <c>streams verify</c> runs started from <paramref name="simcore"/>, a
    /// <c>simcore.dll</c>: <see cref="ReproducibilityCheck.RunningSimcore"/>, the running build's own, in production. The
    /// tests pass the CLI project's own build output, because the copy beside the tests is the one
    /// <c>coverlet.collector</c> instruments in place when they run with coverage.
    /// </summary>
    /// <returns>As the public overload says.</returns>
    /// <exception cref="ArgumentException">An argument is null or empty, or as the public overload says.</exception>
    /// <exception cref="EngineNotBuiltException">The engine has no server factory.</exception>
    /// <exception cref="VehicleChecksException">As the public overload says.</exception>
    internal static IReadOnlyList<CheckResult> Run(
        string engine,
        string repositoryRoot,
        string streamsDirectory,
        string contentDirectory,
        SelectionConfig selection,
        string? fault,
        IReadOnlyCollection<string>? scenarios,
        IReadOnlyList<int>? seeds,
        string simcore)
    {
        ArgumentException.ThrowIfNullOrEmpty(engine);
        ArgumentException.ThrowIfNullOrEmpty(repositoryRoot);
        ArgumentException.ThrowIfNullOrEmpty(streamsDirectory);
        ArgumentException.ThrowIfNullOrEmpty(contentDirectory);
        ArgumentNullException.ThrowIfNull(selection);
        ArgumentException.ThrowIfNullOrEmpty(simcore);
        if (scenarios?.FirstOrDefault(s => !Scenarios.Contains(s, StringComparer.Ordinal) && !string.Equals(s, CoverageCheck.Scenario, StringComparison.Ordinal)) is { } unknown)
        {
            throw new ArgumentException($"\"{unknown}\" is not a scenario of the checks; they run {string.Join(", ", Scenarios)} and {CoverageCheck.Scenario}.", nameof(scenarios));
        }

        var coverageSeeds = seeds ?? CoverageCheck.DefaultSeeds;
        if (coverageSeeds.Count == 0)
        {
            throw new ArgumentException("The coverage check needs at least one seed.", nameof(seeds));
        }

        foreach (var seed in coverageSeeds)
        {
            if (seed is < 1 or > VehicleStreamGenerator.MaxSeed)
            {
                throw new ArgumentException($"The seed {seed} is outside 1 to {VehicleStreamGenerator.MaxSeed}.", nameof(seeds));
            }
        }

        var selected = Scenarios.Where(s => scenarios is null || scenarios.Contains(s, StringComparer.Ordinal)).ToArray();
        var coverage = scenarios is null || scenarios.Contains(CoverageCheck.Scenario, StringComparer.Ordinal);
        IVehicleEngineFactory engines;
        try
        {
            engines = EngineCatalog.Create(engine, repositoryRoot, fault);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new VehicleChecksException($"{engine}: {ex.Message}", ex);
        }
        catch (InvalidOperationException ex) when (ex is not EngineNotBuiltException)
        {
            // The catalog's process guard (VectorWidthGuard, research R8): its message names the variable the process lacks.
            throw new VehicleChecksException(ex.Message, ex);
        }

        var streams = selected.Length == 0
            ? new Dictionary<string, byte[]>(StringComparer.Ordinal)
            : ReadStreams(streamsDirectory, selected.SelectMany(StreamsOf).Distinct(StringComparer.Ordinal).ToArray());
        var (names, worlds) = ReadWorlds(contentDirectory);
        var generation = coverage ? ReadGeneration(repositoryRoot, contentDirectory, names, worlds) : null;
        var context = new Context(engine, repositoryRoot, streamsDirectory, contentDirectory, selection, fault, simcore, engines, streams, worlds);
        var results = selected.Select(scenario => Check(scenario, context)).ToList();
        if (generation is not null)
        {
            results.Add(Coverage(coverageSeeds, generation, engines));
        }

        return results;
    }

    /// <summary>
    /// The coverage check over <paramref name="seeds"/>: a step fault is its <c>StepFaulted</c> failure (inside
    /// <see cref="CoverageCheck.Evaluate"/>), and a refused configuration, initial state or engine means it cannot run.
    /// </summary>
    private static CheckResult Coverage(IReadOnlyList<int> seeds, Generation generation, IVehicleEngineFactory engines)
    {
        try
        {
            return CoverageCheck.Evaluate(seeds, generation.Config, generation.VehicleConfig, generation.World, engines);
        }
        catch (Exception ex) when (ex is CoreFormatException or ConfigValidationException or InvalidOperationException or ArgumentException)
        {
            throw new VehicleChecksException($"{CoverageCheck.Scenario}: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// What the coverage check generates its streams from: the configuration at <see cref="VehicleConfigPath"/> under
    /// <paramref name="repositoryRoot"/>, which must validate and hold a vehicles section, and the content directory's
    /// <see cref="VehicleWorldFile"/>.
    /// </summary>
    private static Generation ReadGeneration(string repositoryRoot, string contentDirectory, IReadOnlyList<string> names, IReadOnlyList<CollisionWorld> worlds)
    {
        var path = Path.Combine(repositoryRoot, Path.Combine(VehicleConfigPath.Split('/')));
        SimConfigLoad load;
        try
        {
            load = SimConfigJson.Load(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new VehicleChecksException($"{CoverageCheck.Scenario}: {VehicleConfigPath}: the configuration cannot be read ({ex.Message})", ex);
        }

        var errors = load.Config is null ? load.Errors : SimConfigValidator.Errors(load.Config, load.VehicleConfig);
        if (errors.Count > 0)
        {
            throw new VehicleChecksException($"{CoverageCheck.Scenario}: {VehicleConfigPath}: {errors[0].Path}: {errors[0].Message}");
        }

        if (load.VehicleConfig is null)
        {
            throw new VehicleChecksException($"{CoverageCheck.Scenario}: {VehicleConfigPath}: the configuration has no vehicles section");
        }

        var index = -1;
        for (var i = 0; i < names.Count; i++)
        {
            if (string.Equals(names[i], VehicleWorldFile, StringComparison.Ordinal))
            {
                index = i;
            }
        }

        if (index < 0)
        {
            throw new VehicleChecksException($"{CoverageCheck.Scenario}: {contentDirectory}: the content directory holds no {VehicleWorldFile} (the generated streams run on it)");
        }

        return new Generation(load.Config!, load.VehicleConfig, worlds[index]);
    }

    /// <summary>
    /// The named streams the check of <paramref name="scenario"/> steps (one of <see cref="Scenarios"/>), in the order it
    /// reads them: so a step fault in one of them fails that check (the selection run's server-checks phase reads a faulted
    /// <c>streams record</c> this way, tasks.md T078).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="scenario"/> is not one of <see cref="Scenarios"/>.</exception>
    public static ImmutableArray<string> NamedStreamsOf(string scenario) => [.. StreamsOf(scenario)];

    /// <summary>The named streams <paramref name="scenario"/> reads; US1.8 reads every stream of the folder, these among them.</summary>
    private static string[] StreamsOf(string scenario) => scenario switch
    {
        AccelerationCheck.Scenario or RepeatRunCheck.Scenario => FlatAcceleration,
        BrakingCheck.Scenario => [BrakeToStop],
        TurningCheck.Scenario => [TurningCircle],
        TerrainPenetrationCheck.Scenario => [RollingTerrain],
        RampJumpCheck.Scenario => [RampJump],
        CollisionCheck.Scenario => Collisions,
        ThinWallCheck.Scenario => [ThinWall],
        ReproducibilityCheck.Scenario or ServerResetCheck.Scenario => [.. VehicleScenarioCatalog.Names],
        RejectionCheck.Scenario => [RejectedCommands],
        _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Not a scenario of the checks."),
    };

    private static CheckResult Check(string scenario, Context context) => scenario switch
    {
        AccelerationCheck.Scenario => Trajectories(
            scenario,
            FlatAcceleration,
            context,
            AccelerationCheck.Bounds,
            (run, vehicles) => AccelerationCheck.Evaluate(run.InitialState, run.Records, vehicles, context.Selection)),
        BrakingCheck.Scenario => Trajectories(
            scenario,
            [BrakeToStop],
            context,
            BrakingCheck.Bounds,
            (run, vehicles) => BrakingCheck.Evaluate(run.InitialState, run.Records, vehicles, context.Selection, BrakeStep(run))),
        TurningCheck.Scenario => Trajectories(
            scenario,
            [TurningCircle],
            context,
            TurningCheck.Bounds,
            (run, vehicles) => TurningCheck.Evaluate(run.InitialState, run.Records, vehicles, context.Selection)),
        TerrainPenetrationCheck.Scenario => Trajectories(
            scenario,
            [RollingTerrain],
            context,
            TerrainPenetrationCheck.Bounds,
            (run, vehicles) => TerrainPenetrationCheck.Evaluate(run.InitialState, run.Records, vehicles, context.Selection, run.World, context.Engines)),
        RampJumpCheck.Scenario => Trajectories(
            scenario,
            [RampJump],
            context,
            RampJumpCheck.Bounds,
            (run, vehicles) => RampJumpCheck.Evaluate(run.InitialState, run.Records, vehicles, context.Selection, run.World, VehicleWorldGenerator.RampMeshId)),
        CollisionCheck.Scenario => Trajectories(
            scenario,
            Collisions,
            context,
            CollisionCheck.Bounds,
            (run, vehicles) => CollisionCheck.Evaluate(run.InitialState, run.Records, vehicles, context.Selection)),
        ThinWallCheck.Scenario => Trajectories(
            scenario,
            [ThinWall],
            context,
            ThinWallCheck.Bounds,
            (run, vehicles) => ThinWallCheck.Evaluate(run.InitialState, run.Records, vehicles, context.Selection, run.World, VehicleWorldGenerator.ThinWallMeshId)),
        ReproducibilityCheck.Scenario => ReproducibilityCheck.Evaluate(
            context.Engine,
            context.RepositoryRoot,
            context.StreamsDirectory,
            context.ContentDirectory,
            context.Fault,
            context.Simcore),
        RepeatRunCheck.Scenario => Steppings(
            scenario,
            FlatAcceleration,
            context,
            RepeatRunCheck.Bounds,
            (name, bytes) => RepeatRunCheck.Evaluate(name, bytes, context.Worlds, context.Engines)),
        ServerResetCheck.Scenario => Steppings(
            scenario,
            [.. VehicleScenarioCatalog.Names],
            context,
            ServerResetCheck.Bounds,
            (name, bytes) => ServerResetCheck.Evaluate(name, bytes, context.Worlds, context.Engines, context.Selection)),
        RejectionCheck.Scenario => Steppings(
            scenario,
            [RejectedCommands],
            context,
            RejectionCheck.Bounds,
            (name, bytes) => RejectionCheck.Evaluate(name, bytes, context.Worlds, context.Engines)),
        _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Not a scenario of the checks."),
    };

    /// <summary>
    /// A trajectory check (US1 scenarios 1 to 7) over <paramref name="names"/>: each stream run on a fresh instance, its
    /// records evaluated with the stream's vehicle configuration at its rate; the first failing stream's result, else the first's.
    /// </summary>
    private static CheckResult Trajectories(
        string scenario,
        string[] names,
        Context context,
        Func<CompiledVehicleConfig, SelectionConfig, CheckValues> bounds,
        Func<TrajectoryRun, CompiledVehicleConfig, CheckResult> evaluate) => FirstFailing(names, name =>
        {
            var bytes = context.Streams[name];
            var stream = Decode(name, bytes);
            var vehicles = Refusing(name, () => CompiledVehicleConfig.Create(
                stream.VehicleConfig ?? throw new VehicleChecksException($"{name}: the stream is version {stream.Version}, not a vehicle stream"),
                stream.StepHz));
            try
            {
                var records = StreamRunner.Run(bytes, context.Worlds, context.Engines);
                var world = context.Worlds.First(w => w.Checksum == stream.CollisionChecksum);
                return evaluate(new TrajectoryRun(stream.InitialState.ToArray(), records, world, stream), vehicles) with { Stream = name };
            }
            catch (StepFaultException ex)
            {
                return CheckResults.StepFaulted(scenario, name, ex, bounds(vehicles, context.Selection));
            }
            catch (CoreFormatException ex) when (CheckResults.IsNotComparable(ex.Error))
            {
                return CheckResults.NotComparable(scenario, name, ex.Error, bounds(vehicles, context.Selection));
            }
            catch (Exception ex) when (ex is CoreFormatException or ConfigValidationException or InvalidOperationException or ArgumentException)
            {
                // A run the check cannot read (no vehicle, records out of shape) cannot run, as in Steppings: exit 2, not a verdict.
                throw new VehicleChecksException($"{name}: {ex.Message}", ex);
            }
        });

    /// <summary>
    /// A stepping check (US1 scenarios 9 to 11) over <paramref name="names"/>, each evaluated by the check itself; the
    /// first failing stream's result, else the first's.
    /// </summary>
    private static CheckResult Steppings(
        string scenario,
        string[] names,
        Context context,
        CheckValues bounds,
        Func<string, byte[], CheckResult> evaluate) => FirstFailing(names, name =>
        {
            var bytes = context.Streams[name];
            Decode(name, bytes);
            try
            {
                return evaluate(name, bytes);
            }
            catch (CoreFormatException ex) when (CheckResults.IsNotComparable(ex.Error))
            {
                return CheckResults.NotComparable(scenario, name, ex.Error, bounds);
            }
            catch (Exception ex) when (ex is CoreFormatException or ConfigValidationException or InvalidOperationException or ArgumentException)
            {
                throw new VehicleChecksException($"{name}: {ex.Message}", ex);
            }
        });

    /// <summary>
    /// Evaluates each of <paramref name="names"/>, the streams side by side on the machine's cores (each in its own
    /// worlds on its own engine instances, so the order they run in changes nothing), then reads them in order: the
    /// first stream's exception, or the first result that is not a pass, else the first stream's result. So the
    /// outcome is the one evaluating them one by one in that order gives.
    /// </summary>
    private static CheckResult FirstFailing(string[] names, Func<string, CheckResult> evaluate)
    {
        var results = new CheckResult?[names.Length];
        var errors = new Exception?[names.Length];
        Parallel.For(0, names.Length, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, i =>
        {
            try
            {
                results[i] = evaluate(names[i]);
            }
            catch (Exception ex)
            {
                errors[i] = ex;
            }
        });

        for (var i = 0; i < names.Length; i++)
        {
            if (errors[i] is { } error)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            }

            if (results[i]!.Verdict != CheckVerdict.Pass)
            {
                return results[i]!;
            }
        }

        return results[0]!;
    }

    /// <summary>The first step of <c>brake-to-stop</c> whose command to vehicle 0 holds <c>Back</c>: the step the brake is held from.</summary>
    private static uint BrakeStep(TrajectoryRun run)
    {
        foreach (var step in run.Stream.Steps)
        {
            if (step.VehicleCommands.Any(c => c.VehicleIndex == 0 && (c.Command.Buttons & Buttons.Back) != 0))
            {
                return step.Step;
            }
        }

        throw new VehicleChecksException($"{BrakeToStop}: no command to vehicle 0 holds Back, so the stream has no braking step");
    }

    /// <summary>Decodes a stream, a refusal meaning the checks cannot run.</summary>
    private static RecordedStream Decode(string name, byte[] bytes) => Refusing(name, () => RecordedStream.Decode(bytes));

    private static T Refusing<T>(string name, Func<T> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is CoreFormatException or ConfigValidationException)
        {
            throw new VehicleChecksException($"{name}: {ex.Message}", ex);
        }
    }

    /// <summary>The streams <paramref name="names"/> of <paramref name="directory"/>, each read once, read-only.</summary>
    private static Dictionary<string, byte[]> ReadStreams(string directory, string[] names)
    {
        if (!Directory.Exists(directory))
        {
            throw new VehicleChecksException($"{directory}: the directory does not exist");
        }

        try
        {
            if (Directory.GetFiles(directory, "*.mmrs").Length == 0)
            {
                throw new VehicleChecksException($"{directory}: the directory holds no stream");
            }

            var streams = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            foreach (var name in names)
            {
                var path = Path.Combine(directory, name + ".mmrs");
                if (!File.Exists(path))
                {
                    throw new VehicleChecksException($"{directory}: the stream {name} ({name}.mmrs) is missing");
                }

                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                var bytes = new byte[file.Length];
                file.ReadExactly(bytes);
                streams.Add(name, bytes);
            }

            return streams;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new VehicleChecksException($"{directory}: the streams cannot be read ({ex.Message})", ex);
        }
    }

    /// <summary>Every <c>*.mmcd</c> of <paramref name="directory"/>, its file name and its world decoded, in ordinal name order.</summary>
    private static (string[] Names, CollisionWorld[] Worlds) ReadWorlds(string directory)
    {
        if (!Directory.Exists(directory))
        {
            throw new VehicleChecksException($"{directory}: the content directory does not exist");
        }

        var paths = Directory.GetFiles(directory, "*.mmcd").Where(p => p.EndsWith(".mmcd", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        var worlds = new CollisionWorld[paths.Length];
        for (var i = 0; i < paths.Length; i++)
        {
            try
            {
                using var file = new FileStream(paths[i], FileMode.Open, FileAccess.Read, FileShare.Read);
                var bytes = new byte[file.Length];
                file.ReadExactly(bytes);
                worlds[i] = CollisionFile.Decode(bytes);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CoreFormatException)
            {
                throw new VehicleChecksException($"content {Path.GetFileName(paths[i])}: {ex.Message}", ex);
            }
        }

        return ([.. paths.Select(path => Path.GetFileName(path))], worlds);
    }

    /// <summary>What every check of one run shares.</summary>
    private sealed record Context(
        string Engine,
        string RepositoryRoot,
        string StreamsDirectory,
        string ContentDirectory,
        SelectionConfig Selection,
        string? Fault,
        string Simcore,
        IVehicleEngineFactory Engines,
        IReadOnlyDictionary<string, byte[]> Streams,
        IReadOnlyList<CollisionWorld> Worlds);

    /// <summary>What the coverage check generates its streams from: the base configuration, the vehicle configuration and the vehicle world.</summary>
    private sealed record Generation(SimConfig Config, VehicleConfig VehicleConfig, CollisionWorld World);

    /// <summary>A trajectory check's run: the stream's initial state, the records of its run, the collision world it ran on and the decoded stream.</summary>
    private sealed record TrajectoryRun(byte[] InitialState, byte[] Records, CollisionWorld World, RecordedStream Stream);
}

/// <summary>
/// Thrown when a check cannot run (contracts/vehicles-cli.md, <c>vehicles checks</c>, exit 2): a missing folder or
/// stream, a refused stream or configuration, a collision world that is not supplied, an engine that refuses to load,
/// or a child process that cannot run. Its message is the line <c>vehicles checks</c> prints after its name.
/// </summary>
public sealed class VehicleChecksException : Exception
{
    /// <summary>An exception whose message is <paramref name="message"/>.</summary>
    public VehicleChecksException(string message)
        : base(message)
    {
    }

    /// <summary>An exception whose message is <paramref name="message"/>, caused by <paramref name="inner"/>.</summary>
    public VehicleChecksException(string message, Exception inner)
        : base(message, inner)
    {
    }
}
