using System.Globalization;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Hashing;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Server.Checks;
using MmoEngine.SimCore.Vehicles.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Scenarios;

/// <summary>
/// The generated vehicle streams and their coverage (US2 scenario 12, FR-010; specs/016-vehicle-physics-selection/
/// data-model.md, Vehicle scenarios; research R21, "Measured on the fixture"; tasks.md T047a, T083, T092): "Given the
/// generated vehicle streams of seeds 1 to 50, When they are stepped on the fixture engine, and on each candidate's
/// server build, Then each seed's stream has at least one vehicle contact event and every vehicle in it travels at
/// least 50 m. At least one of the 50 seeds also has an airborne phase, a vehicle with all four wheels out of contact.
/// On the fixture engine, a miss fails the generator's test, naming the seed and the condition. On a candidate, a miss
/// makes it Failed (<c>CoverageNotMet</c>), naming the same." These tests hold the generator to the design T047a
/// measured and recorded ("lanes, then roam") and the coverage check to its misses; the selection's half,
/// <c>SelectionRunInputTests.CoverageMissIsCoverageNotMet</c>, is tasks.md T088's, and Bepu's coverage entry is
/// <c>BepuServerChecksTests.BepuCoverageVerdictIsRecorded</c>.
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contracts, settled here (tasks.md T083, T092), mirroring 015's
/// <c>StreamGenerator</c> and 016's <c>VehicleScenario.Record</c>: <c>VehicleStreamGenerator</c>
/// (<c>MmoEngine.SimCore.Vehicles.Server</c>) with <c>NameFor(int seed)</c>, <c>vseed-&lt;nnn&gt;</c> with three
/// digits, and <c>Build(int seed, SimConfig baseConfig, VehicleConfig vehicleConfig, CollisionWorld world,
/// IVehicleEngineFactory engines)</c>, which builds <c>vseed-&lt;nnn&gt;</c> at <c>{20, 30, 60}[seed % 3]</c> Hz over
/// <c>world</c> from copies of the two configurations, stepping a server world with one fresh instance from
/// <c>engines</c> while it generates (the governors read the committed state), and returns the version 2
/// <see cref="RecordedStream"/> with the factory's identity, the vehicle rules revision, header seed <c>seed</c>, the
/// match salt from draw 0, the world's checksum and both expected hashes of every step taken from that run. A step
/// fault or a refusal is thrown. <c>CoverageCheck</c> (<c>MmoEngine.SimCore.Vehicles.Server.Checks</c>) has
/// <c>Scenario</c> (<c>coverage</c>, the check's name among <c>VehicleChecks.Run</c>'s results, after US1 scenarios 1
/// to 11), the three conditions as constants (<c>PathCondition</c>, <c>ContactCondition</c>,
/// <c>AirborneCondition</c>), and <c>Evaluate(IReadOnlyList&lt;int&gt; seeds, SimConfig baseConfig, VehicleConfig
/// vehicleConfig, CollisionWorld world, IVehicleEngineFactory engines)</c>, which builds and steps each seed's stream and
/// returns one <see cref="CheckResult"/>: <c>Pass</c> with no failure and no miss, or <c>Fail</c> with every miss in
/// <c>CheckResult.Misses</c> (an <c>IReadOnlyList&lt;CoverageMiss&gt;</c>, empty for every other check;
/// <c>CoverageMiss(int Seed, string Condition)</c>, the selection report's <c>coverage.misses[]</c> entry) and its
/// first miss as the failure, <c>CoverageNotMet</c> <c>{seed, condition}</c>. The misses are in seed order; within a
/// seed the path condition comes first, then the contact condition (the coverage catches vehicles that sit still or
/// never meet, spec.md, Assumptions, "Generated vehicle streams"); the airborne condition, which no single seed owes,
/// comes last and names the last seed evaluated. A step that faults is the check's <c>StepFaulted</c> failure (the
/// fault table's <c>non-finite-velocity</c> and <c>drives-out-of-bounds</c> rows, <c>FaultTableTests</c>).
/// </para>
/// <para>
/// The configurations are the committed <c>simcore/vehicles/config/default.json</c> (015's sections and the vehicle
/// placeholders) and the world the committed <c>simcore/vehicles/content/vehicle-world.mmcd</c>, both opened read-only
/// through <see cref="RepoPaths"/>; no test writes a file. A generated stream's states are read by running it again on
/// a fresh fixture through <see cref="VehicleRuns"/> (<c>StreamRunner.Run</c>) and decoding each record with
/// <see cref="VehicleStates.Decode"/>, the tests' own reading of the contract; the run's hashes equal the stream's
/// expected hashes, so they are the states the generator's governors read. A vehicle's path length is the summed
/// distance between its consecutive committed centres of mass, the initial state included, in <see cref="double"/>
/// from the committed <see cref="float"/> bits; a vehicle contact event is an entry of a state's
/// <c>events.vehicleContacts</c>; a vehicle is airborne at a step when all four of its wheels have <c>contact</c> 0.
/// </para>
/// </remarks>
public sealed class VehicleStreamGeneratorTests
{
    /// <summary>The seeds FR-010 names: 1 to 50.</summary>
    private const int FirstSeed = 1;
    private const int LastSeed = 50;

    /// <summary>Every generated stream's vehicles and simulated seconds.</summary>
    private const int VehicleCount = 8;
    private const int Seconds = 20;

    /// <summary>The drive-out: <c>Forward</c> alone for the first 6 s.</summary>
    private const int DriveOutSeconds = 6;

    /// <summary>FR-010's least path length of every vehicle, m.</summary>
    private const double MinPathMetres = 50.0;

    /// <summary>A command is invalid when its validity draw is a multiple of this.</summary>
    private const ulong InvalidEvery = 64;

    /// <summary>The draws of one command: validity, span length, drive, steer.</summary>
    private const ulong DrawsPerCommand = 4;

    /// <summary>The first reserved button bit and the count of reserved bits the invalid commands cycle through.</summary>
    private const int FirstReservedButton = 0x0200;
    private const int ReservedButtonBits = 7;

    /// <summary>The out-of-range pitch's least magnitude and its span (015's <c>StreamGenerator</c>).</summary>
    private const int OutOfRangePitch = 16385;
    private const int OutOfRangePitchSpan = 16383;

    /// <summary>The slot values a command's byte holds.</summary>
    private const int SlotValues = 256;

    /// <summary>The arena centre the arena governor steers toward, and its radius, m (data-model.md, Vehicle scenarios).</summary>
    private const float ArenaCentreX = 100f;
    private const float ArenaCentreZ = 280f;
    private const float GovernorRadius = 25f;

    /// <summary>The cornering governor's forward speed, m/s: above it, a vehicle that steers holds <c>Back</c> alone.</summary>
    private const float CorneringSpeed = 5f;

    /// <summary>The lanes: vehicle index i is at x = 55 + 30 × (i mod 4), indexes 0 to 3 at the near Z edge, 4 to 7 at the far one.</summary>
    private const float FirstLaneX = 55f;
    private const float LaneSpacing = 30f;
    private const float NearZ = 222.25f;
    private const float FarZ = 337.75f;

    /// <summary>How close the spawn height must be to the static-equilibrium height, m.</summary>
    private const double SpawnHeightTolerance = 1e-4;

    /// <summary>The fixture fault whose vehicles never move in a world of more than four vehicles.</summary>
    private const string CoverageParked = "coverage-parked";

    /// <summary>The failures a test lists in its message; the rest are counted.</summary>
    private const int ListedFailures = 20;

    private const Buttons NoButtons = 0;
    private const Buttons Steering = Buttons.Left | Buttons.Right;

    /// <summary>The rates the seeds cycle through, by <c>seed % 3</c>.</summary>
    private static readonly int[] Rates = [20, 30, 60];

    /// <summary>The four rejections the invalid commands cycle through, in order (015's <c>StreamGenerator</c>).</summary>
    private static readonly InputRejection[] Rejections =
    [
        InputRejection.SequenceNotIncreasing,
        InputRejection.UnknownButtons,
        InputRejection.PitchOutOfRange,
        InputRejection.UnknownWeaponSlot,
    ];

    /// <summary>The committed vehicle world's bytes, read once.</summary>
    private static readonly Lazy<byte[]> WorldBytes = new(VehicleRuns.ReadVehicleWorld);

    /// <summary>The committed vehicle world, decoded once; shared read-only between threads.</summary>
    private static readonly Lazy<CollisionWorld> World = new(() => CollisionFile.Decode(WorldBytes.Value));

    /// <summary>Seeds 1 to 50, in order.</summary>
    private static readonly int[] AllSeeds = [.. Enumerable.Range(FirstSeed, LastSeed - FirstSeed + 1)];

    /// <summary>One seed per rate: 1 (30 Hz), 2 (60 Hz) and 3 (20 Hz).</summary>
    public static TheoryData<int> CommandSeeds => [1, 2, 3];

    /// <summary>
    /// US2 scenario 12 and FR-010 on the fixture engine: Given seeds 1 to 50 and the fixture with no fault, When each
    /// seed's stream is built by <c>VehicleStreamGenerator.Build</c> and stepped again on a fresh fixture, Then each is
    /// <c>vseed-&lt;nnn&gt;</c>, a version 2 stream with the fixture's identity, the vehicle rules revision and the
    /// world's checksum, of 8 vehicles (IDs 1 to 8) and no character for 20 s at <c>{20, 30, 60}[seed % 3]</c> Hz
    /// (20 × rate steps, numbered from 1), header seed the seed and match salt <c>SplitMix64.At(seed, 0)</c>; its
    /// vehicles start in the four lanes, two to a lane facing each other from the arena's Z edges, upright at
    /// <c>SpawnCompression</c>, at rest, their wheels in contact; its second run gives exactly its expected hashes; and
    /// its coverage holds: at least one vehicle contact event, and every vehicle's path length at least 50 m. At least
    /// one of the 50 seeds has a step with a vehicle whose four wheels are out of contact. A miss fails the test naming
    /// the seed and the condition.
    /// </summary>
    [Fact]
    public void EverySeedOnTheFixtureEngineMeetsItsCoverage()
    {
        var factory = Fixture();
        var measured = new SeedCoverage[AllSeeds.Length];
        Parallel.For(
            0,
            AllSeeds.Length,
            new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount },
            index => measured[index] = Measure(AllSeeds[index], factory));

        var failures = new List<string>();
        var misses = new List<string>();
        foreach (var seed in measured)
        {
            failures.AddRange(seed.Failures);
            if (seed.ContactEvents == 0)
            {
                misses.Add($"{seed.Label}: no vehicle contact event in {seed.Steps} steps; each seed's stream has at least one vehicle contact event");
            }

            for (var i = 0; i < seed.Paths.Length; i++)
            {
                if (!(seed.Paths[i] >= MinPathMetres))
                {
                    misses.Add($"{seed.Label}: vehicle {i + 1} travels {Format(seed.Paths[i])} m; every vehicle travels at least 50 m");
                }
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count} generated streams differ from the design, the first: {string.Join("\n", failures.Take(ListedFailures))}");
        Assert.True(misses.Count == 0, $"{misses.Count} coverage misses on the fixture engine: {string.Join("\n", misses.Take(ListedFailures))}");
        var airborne = measured.Where(seed => seed.AirborneSteps > 0).Select(seed => seed.Seed).ToArray();
        Assert.True(
            airborne.Length > 0,
            $"no seed of {FirstSeed} to {LastSeed} has a step with a vehicle whose four wheels are out of contact; at least one seed has an airborne phase");
    }

    /// <summary>
    /// US2 scenario 12's miss on a candidate, and the fault table's <c>coverage-parked</c> row (FR-035): Given the fixture
    /// with <c>coverage-parked</c>, whose vehicles never move in a world of more than four vehicles, When
    /// <c>CoverageCheck.Evaluate</c> runs seeds 1 to 50, Then the check, named <c>coverage</c>, fails; its misses name
    /// each seed 1 to 50 with <c>every vehicle travels at least 50 m</c> and then <c>at least one vehicle contact
    /// event</c> (no vehicle moves, so none meets), and finally <c>at least one seed has a vehicle with all four wheels
    /// out of contact</c> naming seed 50, the last evaluated, and nothing else; and its failure is the first miss:
    /// <c>CoverageNotMet</c> naming seed 1 and <c>every vehicle travels at least 50 m</c>.
    /// </summary>
    [Fact]
    public void AMissNamesTheSeedAndTheCondition()
    {
        Assert.Equal("coverage", CoverageCheck.Scenario);
        Assert.Equal("every vehicle travels at least 50 m", CoverageCheck.PathCondition);
        Assert.Equal("at least one vehicle contact event", CoverageCheck.ContactCondition);
        Assert.Equal("at least one seed has a vehicle with all four wheels out of contact", CoverageCheck.AirborneCondition);

        var factory = EngineCatalog.Create(EngineCatalog.Fixture, RepoPaths.Root, CoverageParked);
        var (config, vehicles) = Configs();

        var result = CoverageCheck.Evaluate(AllSeeds, config, vehicles, World.Value, factory);

        Assert.Equal(CoverageCheck.Scenario, result.Scenario);
        Assert.True(result.Verdict == CheckVerdict.Fail, $"{CoverageParked}: the coverage check is {result.Verdict}, not Fail; parked vehicles travel nothing");
        var failure = Assert.IsType<CheckFailure>(result.Failure);
        Assert.Equal(CheckReasons.CoverageNotMet, failure.Reason);
        Assert.Equal(FirstSeed, failure.Seed);
        Assert.Equal(CoverageCheck.PathCondition, failure.Condition);

        CoverageMiss[] expected =
        [
            .. AllSeeds.SelectMany(seed => new[]
            {
                new CoverageMiss(seed, CoverageCheck.PathCondition),
                new CoverageMiss(seed, CoverageCheck.ContactCondition),
            }),
            new CoverageMiss(LastSeed, CoverageCheck.AirborneCondition),
        ];
        var misses = result.Misses;
        var first = 0;
        while (first < expected.Length && first < misses.Count && expected[first] == misses[first])
        {
            first++;
        }

        Assert.True(
            first == expected.Length && misses.Count == expected.Length,
            $"{CoverageParked}: {misses.Count} misses, not the {expected.Length} expected; they first differ at miss {first}: "
            + $"recorded {(first < misses.Count ? Describe(misses[first]) : "none")}, expected {(first < expected.Length ? Describe(expected[first]) : "none")}");
    }

    /// <summary>
    /// data-model.md, Vehicle scenarios, the generated streams' command rule ("lanes, then roam"), seed by seed: Given
    /// the row's seed built on the fixture with no fault and its committed states from a second run (equal to its
    /// expected hashes), When each step's commands are read beside the draws <c>SplitMix64.At(seed, c)</c>, c = 1 + 4 ×
    /// (8k + i) to c + 3 (validity, span length, drive, steer) for step k (0-based) and vehicle index i, Then every step
    /// holds no character command and exactly one command per vehicle in ascending index, each exactly the rule's: for
    /// the first 6 s <c>Forward</c> alone; from then buttons held over spans of ⌈(1000 + 3d) × rate / 2000⌉ steps
    /// (d = span draw % 1001) whose drive is <c>Forward</c> for drive draw % 8 in 0 to 5, <c>Back</c> for 6, neither
    /// for 7, and whose steer is <c>Left</c>, <c>Right</c> or neither for steer draw % 3 = 0, 1, 2, read when the span
    /// starts; the arena governor (beyond 25 m of (100, 280) the steer becomes <c>Right</c> when f.z × dx − f.x × dz
    /// &gt; 0, else <c>Left</c>) and then the cornering governor (a vehicle that steers above 5 m/s forward holds
    /// <c>Back</c> alone), in float over the committed state before the step; a valid command carries sequence
    /// <c>lastSequence + 1</c>, the step number, yaw, pitch and slot 0. One in 64 is invalid: exactly the commands whose
    /// validity draw is a multiple of 64, cycling over the stream's invalid commands the repeated sequence, a reserved
    /// button bit <c>0x0200 &lt;&lt; ((draw / 64) % 7)</c>, pitch ±(16385 + draw % 16383) (positive when the draw's
    /// top bit is 0) and slot <c>weaponSlots + draw % (256 − weaponSlots)</c>. Each step's vehicle input-rejection
    /// events are exactly its invalid commands with their rejections, so every valid command is accepted, and the
    /// stream holds each of the four rejections.
    /// </summary>
    [Theory]
    [MemberData(nameof(CommandSeeds))]
    public void CommandsComeFromSplitMix64AndOneInSixtyFourIsInvalid(int seed)
    {
        var factory = Fixture();
        var (config, vehicles) = Configs();
        var stream = VehicleStreamGenerator.Build(seed, config, vehicles, World.Value, factory);
        var run = VehicleRuns.Run(stream.Encode(), WorldBytes.Value, factory);
        var label = ExpectedName(seed);

        var hz = Rates[seed % Rates.Length];
        Assert.Equal(hz, stream.StepHz);
        Assert.Equal(Seconds * hz, stream.Steps.Count);
        Assert.Equal(VehicleCount, stream.VehicleCount);
        Assert.Equal((ulong)seed, stream.Seed);
        Assert.Equal(SplitMix64.At((ulong)seed, 0), stream.MatchSalt);
        Assert.Equal(stream.Steps.Count, run.Steps.Count);
        Assert.Equal(stream.Steps.Select(s => s.ExpectedHash), run.Hashes);
        var weaponSlots = Assert.IsType<InputConfig>(stream.Config.Input).WeaponSlots;
        Assert.Equal(VehicleCount, run.Initial.Vehicles.Count);

        var unsignedSeed = (ulong)seed;
        var driveOut = DriveOutSeconds * hz;
        var lastSequence = run.Initial.Vehicles.Select(v => v.LastSequence).ToArray();
        var spanLeft = new int[VehicleCount];
        var held = new Buttons[VehicleCount];
        var invalidByKind = new int[Rejections.Length];
        var invalid = 0;
        var failures = new List<string>();
        var failureCount = 0;
        void Note(string message)
        {
            failureCount++;
            if (failures.Count < ListedFailures)
            {
                failures.Add(message);
            }
        }

        for (var k = 0; k < stream.Steps.Count; k++)
        {
            var recorded = stream.Steps[k];
            var step = (uint)k + 1u;
            if (recorded.Step != step)
            {
                Note($"{label}: step {k} is numbered {recorded.Step}, not {step}");
            }

            if (recorded.Commands.Length != 0)
            {
                Note($"{label} step {step}: {recorded.Commands.Length} character commands; the stream has no character");
            }

            if (recorded.VehicleCommands.Length != VehicleCount)
            {
                Note($"{label} step {step}: {recorded.VehicleCommands.Length} vehicle commands, not one per vehicle ({VehicleCount})");
                continue;
            }

            var before = k == 0 ? run.Initial.Vehicles : run.Steps[k - 1].Decoded.Vehicles;
            var rejected = new List<VehicleRejectionRecord>();
            for (var i = 0; i < VehicleCount; i++)
            {
                var c = 1UL + (DrawsPerCommand * ((8UL * (ulong)k) + (ulong)i));
                var validity = SplitMix64.At(unsignedSeed, c);
                Buttons buttons;
                if (k < driveOut)
                {
                    buttons = Buttons.Forward;
                }
                else
                {
                    if (spanLeft[i] == 0)
                    {
                        var d = (int)(SplitMix64.At(unsignedSeed, c + 1) % 1001UL);
                        spanLeft[i] = (((1000 + (3 * d)) * hz) + 1999) / 2000;
                        held[i] = Drive(SplitMix64.At(unsignedSeed, c + 2)) | Steer(SplitMix64.At(unsignedSeed, c + 3));
                    }

                    spanLeft[i]--;
                    buttons = Govern(held[i], before[i]);
                }

                var expected = new InputCommand(lastSequence[i] + 1u, step, buttons, 0, 0, 0);
                if (validity % InvalidEvery == 0)
                {
                    var kind = invalid % Rejections.Length;
                    expected = kind switch
                    {
                        0 => expected with { Sequence = lastSequence[i] },
                        1 => expected with { Buttons = buttons | (Buttons)(ushort)(FirstReservedButton << (int)((validity / InvalidEvery) % ReservedButtonBits)) },
                        2 => expected with { AimPitch = (short)((validity >> 63) == 0 ? OutOfRangePitch + (int)(validity % OutOfRangePitchSpan) : -(OutOfRangePitch + (int)(validity % OutOfRangePitchSpan))) },
                        _ => expected with { WeaponSlot = (byte)(weaponSlots + (int)(validity % (ulong)(SlotValues - weaponSlots))) },
                    };
                    rejected.Add(new VehicleRejectionRecord((uint)i + 1u, (byte)Rejections[kind]));
                    invalidByKind[kind]++;
                    invalid++;
                }
                else
                {
                    lastSequence[i] = expected.Sequence;
                }

                var actual = recorded.VehicleCommands[i];
                if (actual.VehicleIndex != i)
                {
                    Note($"{label} step {step}: command {i} is for vehicle index {actual.VehicleIndex}, not {i}");
                }

                if (actual.Command != expected)
                {
                    Note(
                        $"{label} step {step} vehicle index {i}: recorded {Describe(actual.Command)}, the rule gives {Describe(expected)} "
                        + $"(validity draw {validity:x16}{(validity % InvalidEvery == 0 ? ", invalid" : string.Empty)}{(k < driveOut ? ", drive-out" : ", roam")})");
                }
            }

            var events = run.Steps[k].Decoded.Rejections;
            if (!events.SequenceEqual(rejected))
            {
                Note(
                    $"{label} step {step}: the vehicle input-rejection events are [{string.Join(", ", events)}], "
                    + $"not the invalid commands' [{string.Join(", ", rejected)}]");
            }
        }

        Assert.True(failureCount == 0, $"{label}: {failureCount} commands or events differ from the rule, the first: {string.Join("\n", failures)}");
        for (var kind = 0; kind < Rejections.Length; kind++)
        {
            Assert.True(
                invalidByKind[kind] > 0,
                $"{label}: none of its {invalid} invalid commands is rejected with {Rejections[kind]}; the stream holds each of 015's four rejections");
        }
    }

    // ---------------------------------------------------------------- the command rule

    /// <summary>The span's drive: <c>Forward</c> for draw % 8 in 0 to 5, <c>Back</c> for 6, neither for 7.</summary>
    private static Buttons Drive(ulong draw) => (draw % 8UL) switch
    {
        < 6UL => Buttons.Forward,
        6UL => Buttons.Back,
        _ => NoButtons,
    };

    /// <summary>The span's steer: <c>Left</c> for draw % 3 = 0, <c>Right</c> for 1, neither for 2.</summary>
    private static Buttons Steer(ulong draw) => (draw % 3UL) switch
    {
        0UL => Buttons.Left,
        1UL => Buttons.Right,
        _ => NoButtons,
    };

    /// <summary>
    /// The roam governors over the committed state before the step, in float: the arena governor replaces the span's
    /// steer by <c>Right</c> when f.z × dx − f.x × dz &gt; 0, else <c>Left</c>, whenever dx² + dz² &gt; 25², (dx, dz) =
    /// (100, 280) − the centre of mass's (x, z) and f the forward axis (<see cref="Quat.Forward"/>); then the cornering
    /// governor holds <c>Back</c> alone when the vehicle steers while its forward speed v · f is above 5 m/s.
    /// </summary>
    private static Buttons Govern(Buttons span, VehicleRecord committed)
    {
        var forward = Quat.Forward(new Quat(committed.Orientation.X, committed.Orientation.Y, committed.Orientation.Z, committed.Orientation.W));
        var dx = ArenaCentreX - committed.Position.X;
        var dz = ArenaCentreZ - committed.Position.Z;
        var buttons = span;
        if ((dx * dx) + (dz * dz) > GovernorRadius * GovernorRadius)
        {
            var toward = ((forward.Z * dx) - (forward.X * dz)) > 0f ? Buttons.Right : Buttons.Left;
            buttons = (buttons & ~Steering) | toward;
        }

        var velocity = new Vec3(committed.LinearVelocity.X, committed.LinearVelocity.Y, committed.LinearVelocity.Z);
        if ((buttons & Steering) != 0 && Vec3.Dot(velocity, forward) > CorneringSpeed)
        {
            buttons = Buttons.Back;
        }

        return buttons;
    }

    // ---------------------------------------------------------------- one seed's coverage

    /// <summary>
    /// Builds <paramref name="seed"/>'s stream on <paramref name="factory"/>, runs it again on a fresh instance, checks its
    /// shape against the design, and measures its coverage: the vehicle contact events, each vehicle's path length and the
    /// steps with a vehicle whose four wheels are out of contact.
    /// </summary>
    private static SeedCoverage Measure(int seed, IVehicleEngineFactory factory)
    {
        var (config, vehicles) = Configs();
        var stream = VehicleStreamGenerator.Build(seed, config, vehicles, World.Value, factory);
        var run = VehicleRuns.Run(stream.Encode(), WorldBytes.Value, factory);
        var label = string.Create(CultureInfo.InvariantCulture, $"{ExpectedName(seed)} (seed {seed})");
        var failures = new List<string>();
        Shape(seed, label, stream, run, factory, failures);

        var paths = new double[VehicleCount];
        var contacts = 0;
        var airborne = 0;
        var previous = run.Initial.Vehicles;
        foreach (var step in run.Steps)
        {
            var now = step.Decoded.Vehicles;
            if (now.Count != VehicleCount || previous.Count != VehicleCount)
            {
                failures.Add($"{label} step {step.Step}: {now.Count} vehicles, not {VehicleCount}");
                break;
            }

            contacts += step.Decoded.Contacts.Count;
            var anyAirborne = false;
            for (var i = 0; i < VehicleCount; i++)
            {
                var dx = (double)now[i].Position.X - previous[i].Position.X;
                var dy = (double)now[i].Position.Y - previous[i].Position.Y;
                var dz = (double)now[i].Position.Z - previous[i].Position.Z;
                paths[i] += System.Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
                anyAirborne |= now[i].Wheels.All(wheel => wheel.Contact == 0);
            }

            airborne += anyAirborne ? 1 : 0;
            previous = now;
        }

        return new SeedCoverage(seed, label, run.Steps.Count, contacts, paths, airborne, failures);
    }

    /// <summary>Adds a failure for each part of the stream's name, header, spawn and second run that differs from the design.</summary>
    private static void Shape(int seed, string label, RecordedStream stream, VehicleRun run, IVehicleEngineFactory factory, List<string> failures)
    {
        void Expect<T>(T actual, T expected, string what)
        {
            if (!EqualityComparer<T>.Default.Equals(actual, expected))
            {
                failures.Add($"{label}: {what} is {actual}, not {expected}");
            }
        }

        var hz = Rates[seed % Rates.Length];
        Expect(VehicleStreamGenerator.NameFor(seed), ExpectedName(seed), "the name");
        Expect(stream.Version, RecordedStream.FormatVersion, "the format version");
        Expect(stream.RulesRevision, SimCoreVersion.RulesRevision, "the rules revision");
        Expect(stream.VehicleRulesRevision, SimCoreVersion.VehicleRulesRevision, "the vehicle rules revision");
        Expect(stream.Engine, factory.Identity, "the engine identity");
        Expect(stream.StepHz, hz, "the rate");
        Expect(stream.Steps.Count, Seconds * hz, "the step count (20 s)");
        Expect(stream.VehicleCount, VehicleCount, "the vehicle count");
        Expect(stream.CharacterCount, 0, "the character count");
        Expect(stream.Seed, (ulong)seed, "the header seed");
        Expect(stream.MatchSalt, SplitMix64.At((ulong)seed, 0), "the match salt");
        Expect(stream.CollisionChecksum, World.Value.Checksum, "the collision checksum");
        for (var k = 0; k < stream.Steps.Count; k++)
        {
            Expect(stream.Steps[k].Step, (uint)k + 1u, $"step {k}'s number");
        }

        Expect(run.Steps.Count, stream.Steps.Count, "the second run's step count");
        if (!run.Hashes.SequenceEqual(stream.Steps.Select(s => s.ExpectedHash))
            || !run.V1PartHashes.SequenceEqual(stream.Steps.Select(s => s.ExpectedV1PartHash)))
        {
            failures.Add($"{label}: a second run on a fresh fixture does not give the stream's expected hashes");
        }

        var initial = run.Initial;
        Expect(initial.Step, 0u, "the initial state's step");
        Expect(initial.CharacterCount, 0, "the initial state's character count");
        if (initial.Vehicles.Count != VehicleCount)
        {
            failures.Add($"{label}: the initial state holds {initial.Vehicles.Count} vehicles, not {VehicleCount}");
            return;
        }

        if (stream.VehicleConfig is not { } vehicleConfig)
        {
            failures.Add($"{label}: the stream holds no vehicle configuration");
            return;
        }

        var compiled = CompiledVehicleConfig.Create(vehicleConfig, hz);
        for (var i = 0; i < VehicleCount; i++)
        {
            var vehicle = initial.Vehicles[i];
            var x = FirstLaneX + (LaneSpacing * (i % 4));
            var z = i < 4 ? NearZ : FarZ;
            var heading = i < 4 ? (0f, 0f, 0f, 1f) : (0f, 1f, 0f, 0f);
            Expect(vehicle.Id, (uint)i + 1u, $"vehicle index {i}'s ID");
            Expect(vehicle.Position.X, x, $"vehicle {i + 1}'s x");
            Expect(vehicle.Position.Z, z, $"vehicle {i + 1}'s z");
            Expect(vehicle.Orientation, heading, $"vehicle {i + 1}'s orientation");
            Expect(vehicle.LinearVelocity, (0f, 0f, 0f), $"vehicle {i + 1}'s linear velocity");
            Expect(vehicle.AngularVelocity, (0f, 0f, 0f), $"vehicle {i + 1}'s angular velocity");
            var height = (double)World.Value.HeightAt(x, z) - compiled.WheelAttach[0].Y + compiled.SuspensionRestLength + compiled.WheelRadius - compiled.SpawnCompression;
            if (!(System.Math.Abs(vehicle.Position.Y - height) <= SpawnHeightTolerance))
            {
                failures.Add($"{label}: vehicle {i + 1} starts at y = {Format(vehicle.Position.Y)}, not at the static-equilibrium height {Format(height)}");
            }

            if (vehicle.Wheels.Count != 4 || vehicle.Wheels.Any(wheel => wheel.Contact != 1 || wheel.Compression != compiled.SpawnCompression))
            {
                failures.Add($"{label}: vehicle {i + 1}'s wheels are not all in contact at SpawnCompression {Format(compiled.SpawnCompression)}");
            }
        }
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>The server's fixture factory, with no fault.</summary>
    private static IVehicleEngineFactory Fixture() => EngineCatalog.Create(EngineCatalog.Fixture, RepoPaths.Root);

    /// <summary>The committed <c>simcore/vehicles/config/default.json</c>, parsed afresh: 015's sections and the vehicle placeholders.</summary>
    private static (SimConfig Config, VehicleConfig Vehicles) Configs()
    {
        var load = SimConfigJson.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "config", "default.json"));
        if (load.Errors.Count != 0 || load.Config is null || load.VehicleConfig is null)
        {
            throw new InvalidOperationException($"simcore/vehicles/config/default.json is refused: {string.Join("; ", load.Errors)}");
        }

        return (load.Config, load.VehicleConfig);
    }

    /// <summary><c>vseed-&lt;nnn&gt;</c>, three digits.</summary>
    private static string ExpectedName(int seed) => string.Create(CultureInfo.InvariantCulture, $"vseed-{seed:D3}");

    private static string Format(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static string Describe(InputCommand command) => string.Create(
        CultureInfo.InvariantCulture,
        $"(sequence {command.Sequence}, step {command.ClientStep}, buttons {command.Buttons}, yaw {command.AimYaw}, pitch {command.AimPitch}, slot {command.WeaponSlot})");

    private static string Describe(CoverageMiss miss) => string.Create(CultureInfo.InvariantCulture, $"{{seed {miss.Seed}, \"{miss.Condition}\"}}");

    /// <summary>
    /// One seed's measured coverage: its label, its step count, its vehicle contact events, each vehicle's path length by
    /// index, the steps with a vehicle whose four wheels are out of contact, and how its stream differs from the design.
    /// </summary>
    private sealed record SeedCoverage(int Seed, string Label, int Steps, int ContactEvents, double[] Paths, int AirborneSteps, IReadOnlyList<string> Failures);
}
