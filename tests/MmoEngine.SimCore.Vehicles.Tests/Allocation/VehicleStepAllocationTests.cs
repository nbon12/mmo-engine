using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Allocation;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Tests.Support;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Vehicles.Tests.Allocation;

/// <summary>
/// Runs this project's zero-allocation tests one at a time, after every parallel test of the project (FR-025,
/// SC-005). They count with <see cref="GC.GetAllocatedBytesForCurrentThread"/>, a per-thread counter, while xUnit
/// runs the other test collections in parallel on one shared thread pool: another test's JIT, type loading or
/// continuations that land on the measuring thread would be counted as the vehicle step's bytes, and a window would
/// fail for work that is not the step's. A collection with parallelization off runs alone, once every parallel
/// collection has finished. It is this project's own definition, the same as 015's
/// <c>MmoEngine.SimCore.Tests.Allocation.ZeroAllocationCollection</c>, because a collection definition belongs to
/// the assembly whose tests name it; this project links 015's measurement (<see cref="ZeroAllocation"/> and
/// <see cref="ZeroAllocationMeasurement"/>), not its collection.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ZeroAllocationCollection
{
    public const string Name = "Zero allocation (per-thread allocation counters)";
}

/// <summary>
/// US4 scenario 4, FR-025, SC-005 (tasks.md T103): "Given warmed-up vehicle steps for each candidate, When a further
/// 1,000 steps run, Then they allocate zero bytes of managed memory." Each built server candidate of slice 1, the
/// fixture engine and Bepu, steps the steady-state source <c>steady-4</c> or <c>steady-8</c>
/// (specs/016-vehicle-physics-selection/data-model.md, Steady-state stepping source; the vehicle counts of
/// <c>pile-up</c> and of the generated streams, whose committed streams are too short for ten windows and would
/// repeat their sequence numbers) at 20, 30 and 60 Hz: 300 warm-up steps, then ten counted windows of exactly 1,000
/// steps, each of which must be exactly 0 bytes by <see cref="GC.GetAllocatedBytesForCurrentThread"/>, with 015's one
/// rerun rule (<see cref="ZeroAllocation.MeasureWindows"/>, <see cref="ZeroAllocationMeasurement"/>). The counted
/// steps are valid steady-state steps: none faults, none has a <c>vehicleInputRejections</c> event, and they number
/// exactly 10 × 1,000 (20 × 1,000 when the rerun runs), following the warm-up with no gap. They also hold at least one
/// vehicle contact that began, so the counted steps run the vehicle-contact path, where Bepu's <c>BufferPool</c> grew
/// after warm-up before T105 sized it at <c>Load</c> (Phase 6 review; specs/016-vehicle-physics-selection/plan.md, the
/// T105 decision). The check is per run, not per window: many windows of a correct run begin no contact.
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call: <c>EngineCatalog.Create(engine, RepoPaths.Root)</c> and
/// <c>new SteadyStateSource(vehicles, config, collision, vehicleConfig, engine)</c> with <c>Step()</c>, as
/// <c>SteadyStateSourceTests</c> and the lock test (<c>ManagedLockCount.Count</c>) settle them; the source's
/// <c>Step</c> allocates nothing itself, so every byte a window counts is the world's step, the core's vehicle
/// stages and the engine's <c>Step</c>. 015's <c>ZeroAllocation</c> and <c>ZeroAllocationMeasurement</c>
/// (<c>tests/MmoEngine.SimCore.Tests/Allocation/</c>) are linked into this project, as its other 015 test helpers
/// are, so both projects measure with one implementation of the rule.
/// </para>
/// <para>
/// The configuration is the committed <c>simcore/vehicles/config/default.json</c> with its step rate set to the
/// row's; the world is the committed <c>simcore/vehicles/content/vehicle-world.mmcd</c>; the engine is the catalog's
/// server build, the fixture with no fault and Bepu with its 128-bit vector pin (this project's
/// <c>vehicles.runsettings</c>). Jolt's counterpart is <c>JoltAllocationTests</c> in the native test project
/// (tasks.md T168), because a row of this Theory cannot come from another project.
/// </para>
/// </remarks>
[Collection(ZeroAllocationCollection.Name)]
public sealed class VehicleStepAllocationTests
{
    /// <summary>The warm-up steps before the first counted window (data-model.md, Steady-state stepping source).</summary>
    private const int WarmupSteps = 300;

    /// <summary>The counted windows of one measurement.</summary>
    private const int Windows = 10;

    /// <summary>The steps in each counted window.</summary>
    private const int WindowSteps = 1_000;

    /// <summary>The engines of slice 1 with a server build.</summary>
    private static readonly string[] Engines = [EngineCatalog.Fixture, EngineCatalog.Bepu];

    /// <summary>The steady-state sources' vehicle counts: <c>steady-4</c> and <c>steady-8</c>.</summary>
    private static readonly int[] VehicleCounts = [4, 8];

    /// <summary>The committed vehicle world, decoded once.</summary>
    private static readonly Lazy<CollisionWorld> VehicleWorld = new(() => CollisionFile.Decode(VehicleRuns.ReadVehicleWorld()));

    /// <summary>
    /// Rows <c>(engine, vehicles, hz)</c>: <c>fixture</c> and <c>bepu</c>, each on <c>steady-4</c> and
    /// <c>steady-8</c>, each at 20, 30 and 60 Hz.
    /// </summary>
    public static TheoryData<string, int, int> Cases
    {
        get
        {
            var data = new TheoryData<string, int, int>();
            foreach (var engine in Engines)
            {
                foreach (var vehicles in VehicleCounts)
                {
                    foreach (var hz in TestRates.Hz)
                    {
                        data.Add(engine, vehicles, hz);
                    }
                }
            }

            return data;
        }
    }

    /// <summary>
    /// Given the row's engine from the catalog and <c>steady-&lt;n&gt;</c> over it at the row's rate, stepped through
    /// its 300 warm-up steps with no fault, When ten further windows of exactly 1,000 <c>SteadyStateSource.Step()</c>
    /// calls run through <see cref="ZeroAllocation.MeasureWindows"/> (and ten more when 015's rerun runs), each
    /// window counting <see cref="GC.GetAllocatedBytesForCurrentThread"/> after its 1,000 steps minus before them,
    /// Then every counted window ran exactly 1,000 steps, the first measurement's windows 10 × 1,000 = 10,000 in all,
    /// the last counted step is step 300 + the counted steps (so the windows follow the warm-up with no gap), no
    /// counted step faulted, no counted step has a <c>vehicleInputRejections</c> event, the counted steps' events hold at
    /// least one vehicle contact that began (so the windows ran the vehicle-contact path), and every window allocated
    /// exactly 0 bytes (every window of the rerun when exactly one window of the first measurement was not 0).
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void EachCandidatesVehicleStepAllocatesNothingAfterWarmUp(string engine, int vehicles, int hz)
    {
        // The scenario's numbers are 015's rule's: ten windows of 1,000.
        Assert.Equal(Windows, ZeroAllocation.Windows);
        Assert.Equal(WindowSteps, ZeroAllocation.CallsPerWindow);

        var (config, vehicleConfig) = Compiled(hz);
        using var instance = EngineCatalog.Create(engine, RepoPaths.Root).Create();
        var source = new SteadyStateSource(vehicles, config, VehicleWorld.Value, vehicleConfig, instance);
        Assert.Equal($"steady-{vehicles}", source.Name);
        var label = $"{engine} on {source.Name} at {hz} Hz";

        for (var k = 1; k <= WarmupSteps; k++)
        {
            var report = source.Step();
            if (report.Fault.Code != StepFaultCode.None)
            {
                Assert.Fail($"{label}: warm-up step {k} faulted with {report.Fault.Code} at {report.Fault.Path}");
            }
        }

        // Everything a window records is a value written into this closure or into these arrays, all allocated
        // before the first count; the StepReport is a ref struct, read inside the window and never kept.
        var stepsPerWindow = new int[ZeroAllocation.MaxCountedWindows];
        var rejectionsPerWindow = new int[ZeroAllocation.MaxCountedWindows];
        var contactsPerWindow = new int[ZeroAllocation.MaxCountedWindows];
        var windowsRun = 0;
        var lastStep = 0u;
        var faultedSteps = 0;
        var firstFault = default(StepFault);
        var firstFaultStep = 0u;
        var firstRejectionStep = 0u;
        var firstRejectionVehicle = 0u;
        var firstRejectionReason = InputRejection.None;

        ZeroAllocationMeasurement measurement = ZeroAllocation.MeasureWindows(() =>
        {
            var window = windowsRun;
            var steps = 0;
            var rejections = 0;
            var contacts = 0;
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var s = 0; s < WindowSteps; s++)
            {
                var report = source.Step();
                steps++;
                lastStep = report.Step;
                if (report.Fault.Code != StepFaultCode.None && faultedSteps++ == 0)
                {
                    firstFault = report.Fault;
                    firstFaultStep = report.Step;
                }

                var rejected = report.Events.VehicleInputRejections;
                if (rejected.Length > 0 && firstRejectionStep == 0u)
                {
                    firstRejectionStep = report.Step;
                    firstRejectionVehicle = rejected[0].VehicleId;
                    firstRejectionReason = rejected[0].Reason;
                }

                rejections += rejected.Length;
                contacts += report.Events.VehicleContacts.Length;
            }

            var bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            stepsPerWindow[window] = steps;
            rejectionsPerWindow[window] = rejections;
            contactsPerWindow[window] = contacts;
            windowsRun = window + 1;
            return bytes;
        });

        var countedSteps = stepsPerWindow.Take(measurement.CountedWindows).Sum();
        Assert.True(
            faultedSteps == 0,
            $"{label}: {faultedSteps} of the {countedSteps} counted steps faulted, the first, step {firstFaultStep}, with {firstFault.Code} at {firstFault.Path}");

        Assert.True(
            windowsRun == measurement.CountedWindows,
            $"{label}: {windowsRun} windows ran; the measurement counted {measurement.CountedWindows}");
        for (var w = 0; w < measurement.CountedWindows; w++)
        {
            Assert.True(
                stepsPerWindow[w] == WindowSteps,
                $"{label}: counted window {w} ran {stepsPerWindow[w]} steps; every window must run exactly {WindowSteps}");
        }

        // The counted steps number exactly 10 × 1,000 in the first measurement, and 1,000 more per window of the
        // rerun when it runs; they follow the 300 warm-up steps with no gap.
        Assert.Equal(Windows * WindowSteps, stepsPerWindow.Take(Windows).Sum());
        Assert.Equal(measurement.CountedWindows * WindowSteps, countedSteps);
        Assert.Equal((uint)(WarmupSteps + countedSteps), lastStep);

        var countedRejections = rejectionsPerWindow.Take(measurement.CountedWindows).Sum();
        Assert.True(
            countedRejections == 0,
            $"{label}: the {countedSteps} counted steps held {countedRejections} vehicleInputRejections events, the first at step {firstRejectionStep}, vehicle {firstRejectionVehicle} with {firstRejectionReason}; every steady-state command must be accepted");

        // The counted steps run the vehicle-contact path: at least one contact begins in them (per run, since a correct
        // run has windows that begin none).
        var countedContacts = contactsPerWindow.Take(measurement.CountedWindows).Sum();
        Assert.True(
            countedContacts >= 1,
            $"{label}: the {countedSteps} counted steps held no vehicle contact that began; the counted steady-state steps must run the vehicle-contact path, where Bepu's BufferPool grew after warm-up before T105 sized it at Load");

        ZeroAllocation.AssertEveryWindowAllocatedNothing(
            measurement,
            $"{label}: SteadyStateSource.Step() through SimWorld.Step and the engine's Step, after {WarmupSteps} warm-up steps,",
            $"{WindowSteps} steps");
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>The committed <c>simcore/vehicles/config/default.json</c>, compiled with its step rate set to <paramref name="hz"/>.</summary>
    private static (CompiledConfig Config, CompiledVehicleConfig Vehicles) Compiled(int hz)
    {
        var load = SimConfigJson.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "config", "default.json"));
        Assert.Empty(load.Errors);
        var config = Assert.IsType<SimConfig>(load.Config);
        var vehicles = Assert.IsType<VehicleConfig>(load.VehicleConfig);
        config.StepRateHz = hz;
        return (CompiledConfig.Create(config), CompiledVehicleConfig.Create(vehicles, hz));
    }
}
