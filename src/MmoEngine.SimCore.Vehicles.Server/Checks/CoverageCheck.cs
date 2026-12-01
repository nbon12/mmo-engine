using System.Collections.Immutable;
using System.Runtime.ExceptionServices;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Config;

namespace MmoEngine.SimCore.Vehicles.Server.Checks;

/// <summary>
/// The generated streams' coverage check (FR-010, US2 scenario 12; specs/016-vehicle-physics-selection/data-model.md,
/// Vehicle scenarios; contracts/selection-report.md, <c>coverage</c>): "Given the generated vehicle streams of seeds 1
/// to 50, When they are stepped on the fixture engine, and on each candidate's server build, Then each seed's stream
/// has at least one vehicle contact event and every vehicle in it travels at least 50 m. At least one of the 50 seeds
/// also has an airborne phase, a vehicle with all four wheels out of contact." <c>VehicleChecks.Run</c> runs it after
/// US1 scenarios 1 to 11, named <see cref="Scenario"/>.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Evaluate"/> builds each seed's stream <c>vseed-&lt;nnn&gt;</c> with
/// <see cref="VehicleStreamGenerator"/> on a fresh engine instance (the generator steps a server world while it
/// generates, since its governors read the committed state) and measures the states that run commits, the initial
/// state included, so no stream is stepped twice: a vehicle's path length is the summed distance between its
/// consecutive committed centres of mass, in <see cref="double"/> from the committed <see cref="float"/> bits; a
/// vehicle contact event is an entry of a state's <c>events.vehicleContacts</c>; and a vehicle is airborne at a step
/// when all four of its wheels have <c>contact</c> 0. The seeds run side by side on the machine's cores, each on its
/// own instance, and are read back in the order given, so the result is the one running them one by one gives.
/// </para>
/// <para>
/// The misses are in seed order: a seed's <see cref="PathCondition"/> (any vehicle below 50 m) before its
/// <see cref="ContactCondition"/> (no vehicle contact event); and last, when no seed has an airborne vehicle,
/// <see cref="AirborneCondition"/> naming the last seed evaluated. A check with a miss fails with
/// <c>CoverageNotMet</c> <c>{seed, condition}</c>, the first miss, and its stream is that seed's; a check without one
/// passes, its stream the first seed's. A step that faults while a stream is generated fails the check with
/// <c>StepFaulted</c> <c>{stream, step, fault}</c> on the first seed in order whose step faulted, with no measured
/// value and no miss (the fault table's <c>non-finite-velocity</c> and <c>drives-out-of-bounds</c> rows act there).
/// </para>
/// <para>
/// Its measured values, which <c>vehicles checks</c> prints: <c>seeds</c>, the seeds evaluated;
/// <c>shortestPathMetres</c>, the shortest path of any vehicle of any seed (at least <c>minPathMetres</c>, 50);
/// <c>fewestContactEvents</c>, the fewest vehicle contact events of any seed (at least <c>minContactEvents</c>, 1);
/// and <c>airborneSeeds</c>, the seeds with a step whose vehicle has four wheels out of contact (at least
/// <c>minAirborneSeeds</c>, 1). The bounds are FR-010's, not configured values.
/// </para>
/// </remarks>
public static class CoverageCheck
{
    /// <summary>The check's name among <c>VehicleChecks.Run</c>'s results.</summary>
    public const string Scenario = "coverage";

    /// <summary>The miss of a seed in which a vehicle travels less than <see cref="MinPathMetres"/>.</summary>
    public const string PathCondition = "every vehicle travels at least 50 m";

    /// <summary>The miss of a seed with no vehicle contact event.</summary>
    public const string ContactCondition = "at least one vehicle contact event";

    /// <summary>The miss of a run in which no seed has a vehicle with all four wheels out of contact.</summary>
    public const string AirborneCondition = "at least one seed has a vehicle with all four wheels out of contact";

    /// <summary>FR-010's least path length of every vehicle, m.</summary>
    public const double MinPathMetres = 50.0;

    /// <summary>The first and last seed FR-010 names, and <c>vehicles checks --seeds</c>' default.</summary>
    public const int FirstDefaultSeed = 1;
    public const int LastDefaultSeed = 50;

    /// <summary>Seeds 1 to 50, the seeds FR-010 names, in order.</summary>
    public static ImmutableArray<int> DefaultSeeds { get; } = [.. Enumerable.Range(FirstDefaultSeed, LastDefaultSeed - FirstDefaultSeed + 1)];

    /// <summary>The check's bounds: FR-010's least path, contact events and airborne seeds.</summary>
    internal static CheckValues Bounds => CheckValues.Of(
        ("minPathMetres", MinPathMetres),
        ("minContactEvents", 1.0),
        ("minAirborneSeeds", 1.0));

    /// <summary>
    /// Builds and measures the stream of each of <paramref name="seeds"/>, in their order, over <paramref name="world"/>
    /// from copies of <paramref name="baseConfig"/> and <paramref name="vehicleConfig"/> on fresh instances of
    /// <paramref name="engines"/>, and returns the coverage check's one result.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="seeds"/> is empty.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A seed is outside [1, 999].</exception>
    /// <exception cref="ConfigValidationException">A configuration is invalid at a seed's rate.</exception>
    /// <exception cref="Formats.CoreFormatException">The world refuses a seed's initial state.</exception>
    /// <exception cref="InvalidOperationException">The engine refuses to load or begin.</exception>
    public static CheckResult Evaluate(IReadOnlyList<int> seeds, SimConfig baseConfig, VehicleConfig vehicleConfig, CollisionWorld world, IVehicleEngineFactory engines)
    {
        ArgumentNullException.ThrowIfNull(seeds);
        ArgumentNullException.ThrowIfNull(baseConfig);
        ArgumentNullException.ThrowIfNull(vehicleConfig);
        ArgumentNullException.ThrowIfNull(world);
        ArgumentNullException.ThrowIfNull(engines);
        if (seeds.Count == 0)
        {
            throw new ArgumentException("The coverage check needs at least one seed.", nameof(seeds));
        }

        foreach (var seed in seeds)
        {
            VehicleStreamGenerator.NameFor(seed);
        }

        var measured = new SeedCoverage?[seeds.Count];
        var faults = new StepFaultException?[seeds.Count];
        var errors = new Exception?[seeds.Count];
        Parallel.For(0, seeds.Count, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, i =>
        {
            try
            {
                measured[i] = Measure(seeds[i], baseConfig, vehicleConfig, world, engines);
            }
            catch (StepFaultException ex)
            {
                faults[i] = ex;
            }
            catch (Exception ex)
            {
                errors[i] = ex;
            }
        });

        for (var i = 0; i < seeds.Count; i++)
        {
            if (errors[i] is { } error)
            {
                ExceptionDispatchInfo.Capture(error).Throw();
            }

            if (faults[i] is { } fault)
            {
                return CheckResults.StepFaulted(Scenario, VehicleStreamGenerator.NameFor(seeds[i]), fault, Bounds);
            }
        }

        var seedsMeasured = measured.Select(m => m!).ToArray();
        var misses = new List<CoverageMiss>();
        foreach (var seed in seedsMeasured)
        {
            if (!(seed.ShortestPath >= MinPathMetres))
            {
                misses.Add(new CoverageMiss(seed.Seed, PathCondition));
            }

            if (seed.ContactEvents == 0)
            {
                misses.Add(new CoverageMiss(seed.Seed, ContactCondition));
            }
        }

        var airborneSeeds = seedsMeasured.Count(seed => seed.Airborne);
        if (airborneSeeds == 0)
        {
            misses.Add(new CoverageMiss(seedsMeasured[^1].Seed, AirborneCondition));
        }

        var values = CheckValues.Of(
            ("seeds", seedsMeasured.Length),
            ("shortestPathMetres", seedsMeasured.Min(seed => seed.ShortestPath)),
            ("fewestContactEvents", seedsMeasured.Min(seed => seed.ContactEvents)),
            ("airborneSeeds", airborneSeeds));
        if (misses.Count == 0)
        {
            return CheckResults.Of(Scenario, values, Bounds, failure: null, VehicleStreamGenerator.NameFor(seedsMeasured[0].Seed));
        }

        var first = misses[0];
        return CheckResults.Of(
            Scenario,
            values,
            Bounds,
            new CheckFailure { Reason = CheckReasons.CoverageNotMet, Seed = first.Seed, Condition = first.Condition },
            VehicleStreamGenerator.NameFor(first.Seed)) with
        {
            Misses = misses,
        };
    }

    /// <summary>One seed's stream built on a fresh instance, and its states measured as the generating run commits them.</summary>
    private static SeedCoverage Measure(int seed, SimConfig baseConfig, VehicleConfig vehicleConfig, CollisionWorld world, IVehicleEngineFactory engines)
    {
        double[]? paths = null;
        VehiclePose[]? previous = null;
        var contacts = 0;
        var airborne = false;
        VehicleStreamGenerator.Build(seed, baseConfig, vehicleConfig, world, engines, state =>
        {
            var frame = CheckStates.Decode(state);
            contacts += frame.Contacts.Length;
            if (previous is null)
            {
                paths = new double[frame.Vehicles.Length];
            }
            else
            {
                for (var v = 0; v < frame.Vehicles.Length; v++)
                {
                    paths![v] += D3.Length(D3.Of(frame.Vehicles[v].Position) - D3.Of(previous[v].Position));
                }

                airborne |= frame.Vehicles.Any(vehicle => vehicle.WheelsInContact == 0);
            }

            previous = frame.Vehicles;
        });

        return new SeedCoverage(seed, paths is { Length: > 0 } ? paths.Min() : 0.0, contacts, airborne);
    }

    /// <summary>One seed's measured coverage: the shortest vehicle path, the vehicle contact events and whether a vehicle was airborne.</summary>
    private sealed record SeedCoverage(int Seed, double ShortestPath, int ContactEvents, bool Airborne);
}

/// <summary>
/// One miss of the coverage check (the selection report's <c>coverage.misses[]</c> entry): the seed and the condition
/// it missed, one of <see cref="CoverageCheck.PathCondition"/>, <see cref="CoverageCheck.ContactCondition"/> and
/// <see cref="CoverageCheck.AirborneCondition"/>.
/// </summary>
public sealed record CoverageMiss(int Seed, string Condition);
