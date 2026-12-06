using System.Globalization;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Vehicles.Selection.Allocation;

/// <summary>
/// The window of <c>simcore vehicles allocation</c>, the selection's zero-allocation evidence (contracts/selection-report.md,
/// phase 6; FR-025; tasks.md T105): the steady-state source (<see cref="SteadyStateSource"/>) steps an engine of the
/// catalog's server build, the one the checks step, not an instrumented copy, at <see cref="StepRateHz"/>: the warm-up
/// steps, then exactly the counted steps, across which <see cref="GC.GetAllocatedBytesForCurrentThread"/> counts the
/// managed bytes this thread allocates.
/// </summary>
/// <remarks>
/// <para>
/// It is evidence, not the gate: the gate is <c>VehicleStepAllocationTests</c> in the vehicles test project, ten windows
/// of 1,000 steps at 20, 30 and 60 Hz with 015's one rerun rule, and no status reads the count (FR-037). The window is the
/// lock test's, one window of <c>--steps</c> steps of <c>steady-&lt;n&gt;</c> after <c>--warmup</c> steps at 30 Hz, so the
/// report's <c>allocation.bytesPer1000Steps</c> is the count of one window of 1,000 warmed steps. Every byte counted is the
/// world's step, the core's vehicle stages and the engine's <c>Step</c>, since the source's <c>Step</c> allocates nothing
/// and the loop keeps only values.
/// </para>
/// <para>
/// A step that faults ends the run: the result carries the step and the fault, <c>&lt;code&gt; at &lt;path&gt;</c>, and no
/// count, as <see cref="Locks.ManagedLockCount"/>'s does. The fixture's <c>non-finite-velocity</c> and
/// <c>drives-out-of-bounds</c> act in worlds of more than four vehicles, so in <c>steady-8</c>.
/// </para>
/// </remarks>
public static class AllocationCount
{
    /// <summary>The step rate of the counted window, the lock test's (data-model.md, Steady-state stepping source).</summary>
    public const int StepRateHz = 30;

    /// <summary>
    /// Counts the managed bytes <paramref name="factory"/>'s engine allocates over <paramref name="steps"/> steps of
    /// <c>steady-&lt;<paramref name="vehicles"/>&gt;</c> after <paramref name="warmupSteps"/> warm-up steps, at
    /// <see cref="StepRateHz"/>, on <paramref name="config"/> (with its <c>vehicles</c> section
    /// <paramref name="vehicleConfig"/>) and <paramref name="world"/>, all on the calling thread.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is null or empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// A count is out of range: <paramref name="vehicles"/> or <paramref name="steps"/> below 1, as the command refuses them,
    /// so a result's <see cref="AllocationCountResult.BytesPer1000Steps"/> always has a window to scale, or
    /// <paramref name="warmupSteps"/> below 0.
    /// </exception>
    /// <exception cref="InvalidOperationException">The engine or the world refuses to load.</exception>
    public static AllocationCountRun Count(
        string engine,
        IVehicleEngineFactory factory,
        int vehicles,
        int warmupSteps,
        int steps,
        SimConfig config,
        VehicleConfig vehicleConfig,
        CollisionWorld world)
    {
        ArgumentException.ThrowIfNullOrEmpty(engine);
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(vehicles);
        ArgumentOutOfRangeException.ThrowIfNegative(warmupSteps);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(steps);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(vehicleConfig);
        ArgumentNullException.ThrowIfNull(world);

        var atRate = config.Clone();
        atRate.StepRateHz = StepRateHz;
        var compiled = CompiledConfig.Create(atRate);
        var compiledVehicles = CompiledVehicleConfig.Create(vehicleConfig.Clone(), StepRateHz);

        using var instance = factory.Create();
        var source = new SteadyStateSource(vehicles, compiled, world, compiledVehicles, instance);
        for (var k = 0; k < warmupSteps; k++)
        {
            var report = source.Step();
            if (report.Fault.Code != StepFaultCode.None)
            {
                return AllocationCountRun.Faulted(source.Name, report.Step + 1u, Describe(report.Fault));
            }
        }

        // The counted window keeps only values: the fault and its step, and the rejections, so every byte counted is the
        // step's own. A faulted step ends the window; its description is built after the count.
        var rejections = 0;
        var fault = default(StepFault);
        var faultedStep = 0u;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var k = 0; k < steps; k++)
        {
            var report = source.Step();
            if (report.Fault.Code != StepFaultCode.None)
            {
                fault = report.Fault;
                faultedStep = report.Step + 1u;
                break;
            }

            rejections += report.Events.VehicleInputRejections.Length;
        }

        var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        if (fault.Code != StepFaultCode.None)
        {
            return AllocationCountRun.Faulted(source.Name, faultedStep, Describe(fault));
        }

        return new AllocationCountRun(source.Name, new AllocationCountResult(engine, source.Name, warmupSteps, steps, rejections, bytes), null, null);
    }

    /// <summary>015's description of a step fault, <c>&lt;code&gt; at &lt;path&gt;</c>, as <c>StepFaultException</c> writes it.</summary>
    private static string Describe(StepFault fault) => string.Create(CultureInfo.InvariantCulture, $"{fault.Code} at {fault.Path}");
}

/// <summary>
/// One counted window of <c>vehicles allocation</c>: the engine, the steady-state source, the warm-up and counted steps,
/// the vehicle input-rejection events of the counted steps, and the managed bytes the calling thread allocated across them.
/// </summary>
public sealed record AllocationCountResult(string Engine, string Source, int WarmupSteps, int Steps, int Rejections, long Bytes)
{
    /// <summary>
    /// The report's <c>allocation.bytesPer1000Steps</c>: <see cref="Bytes"/> scaled to 1,000 steps, rounded up so that a
    /// window that allocated is never written as 0; exactly <see cref="Bytes"/> for the default window of 1,000 steps.
    /// </summary>
    public long BytesPer1000Steps => PerThousandSteps(Bytes, Steps);

    /// <summary><paramref name="bytes"/> over <paramref name="steps"/> steps, scaled to 1,000 steps and rounded up.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bytes"/> is negative or <paramref name="steps"/> is not positive.</exception>
    /// <exception cref="OverflowException">
    /// The scaled count, before its division, is beyond <see cref="long.MaxValue"/>: <see cref="ScalesPerThousandSteps"/> is
    /// false.
    /// </exception>
    public static long PerThousandSteps(long bytes, int steps)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(bytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(steps);
        return checked((bytes * 1000L) + (steps - 1L)) / steps;
    }

    /// <summary>
    /// Whether <see cref="PerThousandSteps"/> scales <paramref name="bytes"/> over <paramref name="steps"/> steps without
    /// overflow: <paramref name="bytes"/> at least 0, <paramref name="steps"/> at least 1, and
    /// <c>bytes × 1000 + steps − 1</c> at most <see cref="long.MaxValue"/>, the bound a reader of the command's line checks
    /// before it scales the line's count (Phase 6 review).
    /// </summary>
    public static bool ScalesPerThousandSteps(long bytes, int steps) =>
        bytes >= 0 && steps >= 1 && bytes <= (long.MaxValue - (steps - 1L)) / 1000L;
}

/// <summary>
/// One <c>vehicles allocation</c> run: the stepping source and either the counted window's <see cref="Result"/> or, when a
/// step faulted, that step and its fault (<c>&lt;code&gt; at &lt;path&gt;</c>).
/// </summary>
public sealed record AllocationCountRun(string Source, AllocationCountResult? Result, uint? FaultedStep, string? Fault)
{
    /// <summary>A run that stopped at <paramref name="step"/>, which faulted with <paramref name="fault"/>.</summary>
    public static AllocationCountRun Faulted(string source, uint step, string fault) => new(source, null, step, fault);
}
