using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Vehicles.Bepu;
using MmoEngine.SimCore.Vehicles.Fixture;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Vehicles.Selection.Locks;

/// <summary>
/// The managed path of <c>simcore vehicles lockcount</c> (US1 scenario 12, FR-034; research R16; tasks.md T077): the
/// engine's assemblies are instrumented into a new temporary directory (<see cref="LockSiteInstrumenter"/>), loaded with
/// the engine's adapter into their own <see cref="AssemblyLoadContext"/>, and the steady-state source
/// (<see cref="SteadyStateSource"/>) steps an engine of that copy: the warm-up steps, then exactly the counted steps
/// between <see cref="LockSiteCounter.Start"/> and <see cref="LockSiteCounter.Stop"/> on this thread.
/// </summary>
/// <remarks>
/// <para>
/// Bepu's copy is <c>BepuPhysics.dll</c> and <c>BepuUtilities.dll</c> instrumented, with the adapter
/// (<c>MmoEngine.SimCore.Vehicles.Bepu.dll</c>, which MMO1006 covers) loaded beside them so that its Bepu calls bind to
/// the copies. The fixture's is its own assembly (<c>MmoEngine.SimCore.Vehicles.Fixture.dll</c>), instrumented: MMO1006
/// guarantees it has no site, and running it through the copy keeps the path the same. Every other assembly, the core
/// that defines <see cref="IVehicleEngine"/> among them, resolves to the one this process already loaded, so the copy's
/// engine is an <see cref="IVehicleEngine"/> here. The temporary directory is deleted and the load context unloaded once
/// the window ends.
/// </para>
/// <para>
/// A step that faults ends the run: the result carries the step and the fault, <c>&lt;code&gt; at &lt;path&gt;</c>, and
/// no count. The fixture's <c>non-finite-velocity</c> and <c>drives-out-of-bounds</c> act in worlds of more than four
/// vehicles, so in <c>steady-8</c> (plan.md, the T073 decision).
/// </para>
/// </remarks>
public static class ManagedLockCount
{
    /// <summary>The engines whose step runs in this process and whose lock sites are instrumented: Bepu and the fixture.</summary>
    public static IReadOnlyList<string> Engines { get; } = [EngineCatalog.Bepu, EngineCatalog.Fixture];

    /// <summary>The step rate of every counted window (data-model.md, Steady-state stepping source).</summary>
    public const int StepRateHz = 30;

    /// <summary>Whether <paramref name="engine"/>'s lock sites are counted here, not by the native interposer.</summary>
    public static bool IsManaged(string engine) => Engines.Contains(engine, StringComparer.Ordinal);

    /// <summary>
    /// Counts the lock sites <paramref name="engine"/>'s step executes over <paramref name="steps"/> steps of
    /// <c>steady-&lt;<paramref name="vehicles"/>&gt;</c> after <paramref name="warmupSteps"/> warm-up steps, at
    /// <see cref="StepRateHz"/>, on <paramref name="config"/> (with its <c>vehicles</c> section
    /// <paramref name="vehicleConfig"/>) and <paramref name="world"/>, with the identity and <paramref name="fault"/>
    /// (the fixture only) read under <paramref name="repositoryRoot"/>.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is null or empty, the engine is not managed, or the fault is refused.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A count is out of range.</exception>
    /// <exception cref="IOException">An assembly cannot be read or instrumented, or the pin file cannot be read.</exception>
    /// <exception cref="InvalidDataException">The pin file is refused.</exception>
    /// <exception cref="InvalidOperationException">The engine or the world refuses to load.</exception>
    public static LockCountRun Run(
        string engine,
        string repositoryRoot,
        string? fault,
        int vehicles,
        int warmupSteps,
        int steps,
        SimConfig config,
        VehicleConfig vehicleConfig,
        CollisionWorld world)
    {
        ArgumentException.ThrowIfNullOrEmpty(engine);
        ArgumentException.ThrowIfNullOrEmpty(repositoryRoot);
        ArgumentOutOfRangeException.ThrowIfNegative(warmupSteps);
        ArgumentOutOfRangeException.ThrowIfNegative(steps);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(vehicleConfig);
        ArgumentNullException.ThrowIfNull(world);
        if (!IsManaged(engine))
        {
            throw new ArgumentException($"{engine} is not a managed engine; its locks are counted by the native interposer.", nameof(engine));
        }

        var atRate = config.Clone();
        atRate.StepRateHz = StepRateHz;
        var compiled = CompiledConfig.Create(atRate);
        var compiledVehicles = CompiledVehicleConfig.Create(vehicleConfig.Clone(), StepRateHz);
        var identity = EngineCatalog.Identity(engine, repositoryRoot, fault);

        var work = Path.Combine(Path.GetTempPath(), "simcore-lockcount-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var (instrumented, adapter, factoryType) = Instrument(engine, work);
            var sites = instrumented.SelectMany(a => a.Sites).ToArray();
            var context = new CopyLoadContext(instrumented, adapter);
            try
            {
                var factory = CreateFactory(context, adapter, factoryType, engine, identity, repositoryRoot, fault);
                return Step(engine, factory, vehicles, warmupSteps, steps, compiled, compiledVehicles, world, sites);
            }
            finally
            {
                context.Unload();
            }
        }
        finally
        {
            TryDelete(work);
        }
    }

    /// <summary>Steps the source on an engine of <paramref name="factory"/> and counts the window.</summary>
    private static LockCountRun Step(
        string engine,
        IVehicleEngineFactory factory,
        int vehicles,
        int warmupSteps,
        int steps,
        CompiledConfig config,
        CompiledVehicleConfig vehicleConfig,
        CollisionWorld world,
        LockSite[] sites)
    {
        using var instance = factory.Create();
        var source = new SteadyStateSource(vehicles, config, world, vehicleConfig, instance);
        for (var k = 0; k < warmupSteps; k++)
        {
            var report = source.Step();
            if (report.Fault.Code != StepFaultCode.None)
            {
                return LockCountRun.Faulted(source.Name, report.Step + 1u, Describe(report.Fault));
            }
        }

        var rejections = 0;
        long[] counts;
        LockSiteCounter.Start(sites.Length);
        try
        {
            for (var k = 0; k < steps; k++)
            {
                var report = source.Step();
                if (report.Fault.Code != StepFaultCode.None)
                {
                    return LockCountRun.Faulted(source.Name, report.Step + 1u, Describe(report.Fault));
                }

                rejections += report.Events.VehicleInputRejections.Length;
            }
        }
        finally
        {
            counts = LockSiteCounter.Stop();
        }

        return new LockCountRun(source.Name, LockCountResult.FromCounts(engine, source.Name, warmupSteps, steps, rejections, sites, counts), null, null);
    }

    /// <summary>015's description of a step fault, <c>&lt;code&gt; at &lt;path&gt;</c>, as <c>StepFaultException</c> writes it.</summary>
    private static string Describe(StepFault fault) => string.Create(CultureInfo.InvariantCulture, $"{fault.Code} at {fault.Path}");

    /// <summary>
    /// Instruments <paramref name="engine"/>'s assemblies into <paramref name="work"/>, their slots one after another,
    /// and names the adapter assembly and its factory type.
    /// </summary>
    private static (InstrumentedAssembly[] Instrumented, string Adapter, string FactoryType) Instrument(string engine, string work)
    {
        string adapter;
        string[] targets;
        string factoryType;
        if (string.Equals(engine, EngineCatalog.Bepu, StringComparison.Ordinal))
        {
            adapter = typeof(BepuEngineFactory).Assembly.Location;
            var directory = Path.GetDirectoryName(adapter)!;
            targets = [Path.Combine(directory, "BepuPhysics.dll"), Path.Combine(directory, "BepuUtilities.dll")];
            factoryType = typeof(BepuEngineFactory).FullName!;
        }
        else
        {
            adapter = typeof(FixtureEngineFactory).Assembly.Location;
            targets = [adapter];
            factoryType = typeof(FixtureEngineFactory).FullName!;
        }

        var instrumented = new InstrumentedAssembly[targets.Length];
        var slot = 0;
        for (var i = 0; i < targets.Length; i++)
        {
            instrumented[i] = LockSiteInstrumenter.Instrument(targets[i], work, slot);
            slot += instrumented[i].Sites.Count;
        }

        return (instrumented, adapter, factoryType);
    }

    /// <summary>The engine factory of the copy loaded in <paramref name="context"/>, with <paramref name="identity"/>.</summary>
    private static IVehicleEngineFactory CreateFactory(
        CopyLoadContext context,
        string adapter,
        string factoryType,
        string engine,
        EngineIdentity identity,
        string repositoryRoot,
        string? fault)
    {
        var assembly = context.LoadFromAssemblyName(AssemblyName.GetAssemblyName(adapter));
        var type = assembly.GetType(factoryType, throwOnError: true)!;
        object[] arguments;
        if (string.Equals(engine, EngineCatalog.Fixture, StringComparison.Ordinal))
        {
            var pin = EngineCatalog.ReadPinFile(engine, repositoryRoot);
            var inEffect = EngineIdentityFingerprint.FaultInEffect(pin, fault);
            if (!FaultCodes.TryParse(inEffect, out var code))
            {
                throw new ArgumentException($"\"{inEffect}\" is not a fault of the {EngineCatalog.Fixture} engine's fault table.", nameof(fault));
            }

            var faultType = assembly.GetType(typeof(FaultCode).FullName!, throwOnError: true)!;
            arguments = [identity, Enum.ToObject(faultType, (int)code)];
        }
        else
        {
            arguments = [identity];
        }

        return (IVehicleEngineFactory)Activator.CreateInstance(type, arguments)!;
    }

    private static void TryDelete(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A copy left behind is only a temporary file; the count does not depend on it.
        }
    }

    /// <summary>
    /// The load context of an instrumented copy: the instrumented assemblies and the adapter by their simple names, every
    /// other assembly from the default context, so the copy shares this process's core and counter.
    /// </summary>
    private sealed class CopyLoadContext : AssemblyLoadContext
    {
        private readonly Dictionary<string, string> _paths = new(StringComparer.Ordinal);

        public CopyLoadContext(IEnumerable<InstrumentedAssembly> instrumented, string adapter)
            : base("simcore-lockcount-" + Guid.NewGuid().ToString("N"), isCollectible: true)
        {
            foreach (var assembly in instrumented)
            {
                _paths[Path.GetFileNameWithoutExtension(assembly.Path)] = assembly.Path;
            }

            _paths.TryAdd(Path.GetFileNameWithoutExtension(adapter), adapter);
        }

        protected override Assembly? Load(AssemblyName assemblyName) =>
            assemblyName.Name is { } name && _paths.TryGetValue(name, out var path) ? LoadFromAssemblyPath(path) : null;
    }
}

/// <summary>
/// One <c>vehicles lockcount</c> run: the stepping source and either the counted window's <see cref="Result"/> or,
/// when a step faulted, that step and its fault (<c>&lt;code&gt; at &lt;path&gt;</c>).
/// </summary>
public sealed record LockCountRun(string Source, LockCountResult? Result, uint? FaultedStep, string? Fault)
{
    /// <summary>A run that stopped at <paramref name="step"/>, which faulted with <paramref name="fault"/>.</summary>
    public static LockCountRun Faulted(string source, uint step, string fault) => new(source, null, step, fault);
}
