using System.Globalization;
using BepuPhysics;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Bepu;
using MmoEngine.SimCore.Vehicles.Selection.Config;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Server.Checks;
using MmoEngine.SimCore.Vehicles.Tests.Support;
using BepuMesh = BepuPhysics.Collidables.Mesh;

namespace MmoEngine.SimCore.Vehicles.Tests.Bepu;

/// <summary>
/// US1's Independent Test for Bepu's server build (specs/016-vehicle-physics-selection/spec.md; tasks.md T067): "the
/// checks of scenarios 1 to 12 [run] on every candidate's server build [and] the verdicts [are] recorded in the
/// selection report". A real engine's verdict is evidence, never a test assertion (tasks.md, "Real engines' verdicts"),
/// so <see cref="EveryCheckRecordsOneVerdictWithItsMeasuredValueAndBound"/> asserts that each of US1 scenarios 1 to 11
/// records exactly one verdict, <c>Pass</c> or <c>Fail</c>, with its stream, its measured values and the bounds of the
/// committed <c>simcore/vehicles/selection.json</c>, and never which verdict it is. The other two tests hold our own
/// adapter code to its contract (contracts/engine-adapter.md#adapters; research R4, R5): the history-free mode clears
/// and rebuilds Bepu's <c>Simulation</c> before every <c>Timestep</c>, and Bepu's statics are exactly the core's
/// triangles.
/// </summary>
/// <remarks>
/// <para>
/// The checks are <c>VehicleChecks.Run(string engine, string repositoryRoot, string streamsDirectory, string
/// contentDirectory, SelectionConfig selection, string? fault = null, IReadOnlyCollection&lt;string&gt;? scenarios =
/// null)</c> (<c>MmoEngine.SimCore.Vehicles.Server.Checks</c>, tasks.md T072), as <c>StreamsVerifyEngineTests</c> and
/// <c>FixtureChecksTests</c> settle it, over Bepu's committed streams (<c>simcore/vehicles/streams/bepu/</c>, tasks.md
/// T076) and the committed vehicle content, run once for the class. The <c>CheckResult</c> (<c>Scenario</c>,
/// <c>Stream</c>, <c>Verdict</c>, <c>Measured</c>, <c>Bounds</c>, <c>Failure</c>) and <c>CheckFailure</c>
/// (<c>Reason</c>) are those of the check tests (<c>AccelerationCheckTests</c>, <c>RepeatRunCheckTests</c>); the
/// measured and bound keys are <c>FixtureChecksTests</c>'. A result for anything other than <c>US1.&lt;n&gt;</c> (the
/// coverage check that tasks.md T092 wires into <c>VehicleChecks</c>) is not this test's;
/// <see cref="BepuCoverageVerdictIsRecorded"/> (tasks.md T083) reads it, through the coverage API that
/// <c>VehicleStreamGeneratorTests</c> settles (<c>CoverageCheck.Scenario</c> and its three conditions, and
/// <c>CheckResult.Misses</c>, each a <c>CoverageMiss(int Seed, string Condition)</c>).
/// </para>
/// <para>
/// The two adapter tests observe Bepu's <c>Simulation</c> through one member of <c>BepuEngine</c>
/// (<c>MmoEngine.SimCore.Vehicles.Bepu</c>, tasks.md T075) beyond the contract, settled here: the settable property
/// <c>public Action&lt;Simulation&gt;? BeforeTimestep { get; set; }</c>, null by default. When it is set,
/// <c>Step</c> calls it exactly once per call, after the substep's clear and rebuild (<c>Simulation.Clear()</c>,
/// <c>Simulation.NarrowPhase.PairCache.Mapping.Clear()</c>, the cached <c>Mesh</c> static re-added, the bodies re-added
/// in ascending vehicle ID) and immediately before <c>Simulation.Timestep</c>, passing the engine's
/// <c>Simulation</c>; <c>Load</c> and <c>Begin</c> never call it. It is a delegate rather than a type of the
/// adapter's own, so <c>EngineNeutralityTests.AdaptersHoldOnlyEngineCallsAndMarshalling</c> still finds only
/// engines, factories and engine callbacks in the assembly. The engine is created through
/// <see cref="EngineCatalog.Create"/>, which runs Bepu's vector guard first (the test process carries the pin from
/// <c>vehicles.runsettings</c>), and is disposed once, after its last call (contracts/engine-adapter.md#interface,
/// Ownership). The vehicles stand on the vehicle world's flat lane at (100, 28), where the ground is at y = 0.
/// </para>
/// </remarks>
public sealed class BepuServerChecksTests
{
    private const string Engine = EngineCatalog.Bepu;

    /// <summary>The rate the adapter tests compile the placeholders at.</summary>
    private const int Hz = 30;

    /// <summary>The lane point the adapter tests stand their vehicles on: flat ground at y = 0.</summary>
    private const float LaneX = 100f;
    private const float LaneZ = 28f;

    /// <summary>How far each chassis box of the history-free test starts below the ground, m.</summary>
    private const float Penetration = 0.01f;

    /// <summary>How far the history-free test's two chassis boxes start inside each other along X, m.</summary>
    private const float Overlap = 0.01f;

    /// <summary>How many <c>Step</c> calls the history-free test makes.</summary>
    private const int HistoryFreeCalls = 6;

    /// <summary>The height the statics test holds its one vehicle at, well clear of the ground, m.</summary>
    private const float ClearHeight = 20f;

    private const string BehaviorCheckFailed = "BehaviorCheckFailed";
    private const string ServerNotReproducible = "ServerNotReproducible";
    private const string ResetNotEquivalent = "ResetNotEquivalent";
    private const string RejectionNotNeutral = "RejectionNotNeutral";
    private const string StepFaulted = "StepFaulted";
    private const string CoverageNotMet = "CoverageNotMet";

    /// <summary>The generated streams' seeds, 1 to 50 (FR-010), and their names' prefix, <c>vseed-&lt;nnn&gt;</c>.</summary>
    private const int FirstGeneratedSeed = 1;
    private const int LastGeneratedSeed = 50;
    private const string GeneratedPrefix = "vseed-";

    /// <summary>The 14 named streams every engine's folder commits (data-model.md, Vehicle scenarios).</summary>
    private static readonly string[] NamedStreams =
    [
        "flat-accel-20hz",
        "flat-accel-30hz",
        "flat-accel-60hz",
        "brake-to-stop",
        "turning-circle",
        "rolling-terrain",
        "ramp-jump",
        "collide-head-on",
        "collide-side",
        "collide-rear",
        "pile-up",
        "thin-wall",
        "rejected-commands",
        "characters-and-vehicles",
    ];

    private static readonly string[] FlatAcceleration = ["flat-accel-20hz", "flat-accel-30hz", "flat-accel-60hz"];

    private static readonly string[] Collisions = ["collide-head-on", "collide-side", "collide-rear", "pile-up"];

    /// <summary>US1 scenarios 1 to 11, the checks <c>VehicleChecks.Run</c> gives, in scenario order.</summary>
    private static readonly string[] Scenarios = [.. Enumerable.Range(1, 11).Select(n => string.Create(CultureInfo.InvariantCulture, $"US1.{n}"))];

    /// <summary>The committed <c>simcore/vehicles/selection.json</c>, checked.</summary>
    private static readonly Lazy<SelectionConfig> Thresholds = new(LoadSelection);

    /// <summary>The committed vehicle placeholders, compiled at 30 Hz, the rate of every single-rate stream.</summary>
    private static readonly Lazy<CompiledVehicleConfig> Vehicles = new(() => Compile(Hz));

    /// <summary>The committed vehicle world, decoded once.</summary>
    private static readonly Lazy<CollisionWorld> VehicleWorld = new(() => CollisionFile.Decode(VehicleRuns.ReadVehicleWorld()));

    /// <summary>The committed vehicle world's kept static triangles, in triangle-ID order: the engine's <c>Load</c> input.</summary>
    private static readonly Lazy<StaticTriangle[]> Triangles = new(() =>
    {
        var world = VehicleWorld.Value;
        var triangles = new StaticTriangle[world.StaticTriangleCount];
        world.CopyStaticTriangles(triangles);
        return triangles;
    });

    /// <summary>
    /// US1 scenarios 1 to 11 on Bepu's committed streams, run once for the class; scenario 8's children run the shipped
    /// <c>simcore</c> (<see cref="SimcoreCli.ShippedSimcore"/>).
    /// </summary>
    private static readonly Lazy<IReadOnlyList<CheckResult>> Results = new(() => VehicleChecks.Run(
        Engine,
        RepoPaths.Root,
        VehicleRuns.StreamsDirectory(Engine),
        RepoPaths.Combine("simcore", "vehicles", "content"),
        Thresholds.Value,
        fault: null,
        scenarios: null,
        seeds: null,
        simcore: SimcoreCli.ShippedSimcore));

    private enum Relation
    {
        /// <summary>The measured value is at least the bound.</summary>
        AtLeast,

        /// <summary>The measured value is at most the bound.</summary>
        AtMost,

        /// <summary>The measured value is strictly below the bound.</summary>
        Below,

        /// <summary>The measured value equals the bound.</summary>
        EqualTo,

        /// <summary>The measured value is strictly above the bound.</summary>
        Above,
    }

    /// <summary>One row per US1 scenario 1 to 11.</summary>
    public static TheoryData<string> ScenarioRows => [.. Scenarios];

    /// <summary>
    /// US1's Independent Test on Bepu, scenario by scenario: Given Bepu's server build and its committed streams under
    /// <c>simcore/vehicles/streams/bepu/</c>, When the checks of US1 scenarios 1 to 11 run through
    /// <c>VehicleChecks.Run</c>, Then the run gives exactly one result per scenario 1 to 11, in scenario order, and the
    /// row's result records a verdict that is <c>Pass</c> or <c>Fail</c> (never <c>NotRun</c>), names one of the
    /// streams that back the scenario, and holds every bound of the scenario with the value the selection
    /// configuration (or, for the contact tolerance, the vehicle configuration) gives it. A <c>Pass</c> carries no
    /// failure and every measured value of the scenario, finite and inside its bound. A <c>Fail</c> carries its
    /// failure, whose reason is the scenario's own FR-037 reason (<c>BehaviorCheckFailed</c> for scenarios 1 to 7,
    /// <c>ServerNotReproducible</c> for 8 and 9, <c>ResetNotEquivalent</c> for 10, <c>RejectionNotNeutral</c> for 11)
    /// or <c>StepFaulted</c>. With its own reason it records measured values, each one of the scenario's
    /// (contracts/selection-report.md, Check values) and finite, at least one of them outside its configured bound;
    /// the failure's own measured value and bound, the selection report's details, are finite, the bound is one of
    /// the scenario's configured bounds and the value lies outside it; a <c>BehaviorCheckFailed</c> names its
    /// condition, and the other reasons name a stream that backs the scenario and a step. With <c>StepFaulted</c> it
    /// names its stream, step and fault and records no measured value (contracts/selection-report.md, Check values).
    /// Which verdict Bepu earns is not asserted.
    /// </summary>
    [Theory]
    [MemberData(nameof(ScenarioRows))]
    public void EveryCheckRecordsOneVerdictWithItsMeasuredValueAndBound(string scenario)
    {
        var results = Results.Value;
        var scenarios = results.Select(r => r.Scenario).Where(s => s.StartsWith("US1.", StringComparison.Ordinal)).ToArray();
        Assert.True(
            scenarios.SequenceEqual(Scenarios, StringComparer.Ordinal),
            $"VehicleChecks.Run gave the scenarios [{string.Join(", ", scenarios)}] for Bepu, not one result per US1 scenario 1 to 11 in order: {Describe(results)}");

        var result = Assert.Single(results, r => r.Scenario == scenario);
        Assert.True(
            result.Verdict is CheckVerdict.Pass or CheckVerdict.Fail,
            $"{scenario}: Bepu's check recorded the verdict {result.Verdict}; a check that ran records Pass or Fail");
        var stream = result.Stream;
        Assert.NotNull(stream);
        Assert.Contains(stream, BackingStreams(scenario));

        foreach (var bounded in Expectations(scenario))
        {
            if (bounded.Bound is not { } key)
            {
                continue;
            }

            var bound = Assert.Contains(key, result.Bounds);
            Assert.True(
                bound == bounded.Expected,
                $"{scenario} on {stream}: bound {key} is {Format(bound)}, not the configured {Format(bounded.Expected)}");
        }

        if (result.Verdict == CheckVerdict.Pass)
        {
            Assert.Null(result.Failure);
            foreach (var bounded in Expectations(scenario))
            {
                var measured = Assert.Contains(bounded.Measured, result.Measured);
                Assert.True(double.IsFinite(measured), $"{scenario} on {stream}: Pass records {bounded.Measured} as {Format(measured)}, not a finite value");
                var bound = bounded.Bound is { } key ? result.Bounds[key] : bounded.Expected;
                Assert.True(
                    Holds(measured, bounded.Relation, bound),
                    $"{scenario} on {stream}: a Pass records {bounded.Measured} {Format(measured)}, which is not {bounded.Relation} {bounded.Bound ?? "the contract's"} {Format(bound)}");
            }

            return;
        }

        var failure = Assert.IsType<CheckFailure>(result.Failure);
        string[] allowed = [ScenarioReason(scenario), StepFaulted];
        Assert.True(
            allowed.Contains(failure.Reason, StringComparer.Ordinal),
            $"{scenario} on {stream}: a Fail records the reason {failure.Reason}, not one of {string.Join(", ", allowed)}");
        if (failure.Reason == StepFaulted)
        {
            // A step fault measured nothing: it names its stream, step and fault, and records no value.
            Assert.Equal(stream, failure.Stream);
            Assert.True(failure.Step is not null, $"{scenario} on {stream}: a StepFaulted failure names no step");
            Assert.False(string.IsNullOrEmpty(failure.Fault), $"{scenario} on {stream}: a StepFaulted failure names no fault");
            Assert.True(result.Measured.Count == 0, $"{scenario} on {stream}: a StepFaulted check records measured values {string.Join(", ", result.Measured.Keys)}");
            return;
        }

        // The check's own failure: its recorded values are the scenario's, finite, and show the bound they break.
        Assert.True(result.Measured.Count > 0, $"{scenario} on {stream}: a Fail with {failure.Reason} records no measured value");
        var names = MeasuredNames(scenario);
        foreach (var (name, value) in result.Measured)
        {
            Assert.True(names.Contains(name, StringComparer.Ordinal), $"{scenario} on {stream}: a Fail records {name}, which is not one of the scenario's measured values {string.Join(", ", names)}");
            Assert.True(double.IsFinite(value), $"{scenario} on {stream}: a Fail records {name} as {Format(value)}, not a finite value");
        }

        Assert.True(
            Expectations(scenario).Any(e => result.Measured.TryGetValue(e.Measured, out var m) && !Holds(m, e.Relation, e.Expected)),
            $"{scenario} on {stream}: a Fail with {failure.Reason} records no measured value outside its bound: {Describe([result])}");

        // The failure's details, which the selection report's reason carries: a finite value outside a configured bound.
        Assert.True(double.IsFinite(failure.Measured), $"{scenario} on {stream}: the failure's measured value is {Format(failure.Measured)}, not finite");
        Assert.True(double.IsFinite(failure.Bound), $"{scenario} on {stream}: the failure's bound is {Format(failure.Bound)}, not finite");
        Assert.True(
            Expectations(scenario).Any(e => e.Expected == failure.Bound && !Holds(failure.Measured, e.Relation, failure.Bound)),
            $"{scenario} on {stream}: the failure's measured value {Format(failure.Measured)} is not outside a configured bound of {Format(failure.Bound)}");
        if (failure.Reason == BehaviorCheckFailed)
        {
            Assert.False(string.IsNullOrEmpty(failure.Condition), $"{scenario} on {stream}: a BehaviorCheckFailed failure names no condition");
        }
        else
        {
            Assert.Contains(failure.Stream, BackingStreams(scenario));
            Assert.True(failure.Step is not null, $"{scenario} on {stream}: a {failure.Reason} failure names no step");
        }
    }

    /// <summary>
    /// contracts/engine-adapter.md#adapters, Bepu's history-free mode (research R5): "<c>Simulation.Clear()</c>,
    /// <c>PairCache.Mapping.Clear()</c>, re-add the statics (the cached <c>Mesh</c>) and the bodies in ascending ID,
    /// every substep". Given a Bepu engine loaded with the vehicle world and begun with vehicles 4 and 9, whose chassis
    /// boxes each start 0.01 m into the flat lane and 0.01 m into each other along X, so every <c>Timestep</c> leaves
    /// contact constraints and pair-cache entries behind, and a counting <c>BeforeTimestep</c> callback, When
    /// <c>Step</c> is called 6 times with those bodies, Then <c>Load</c> and <c>Begin</c> ran no <c>Timestep</c>; the
    /// callback runs exactly once per call; at each call it finds no constraint (the clear ran), no pair-cache entry
    /// (the mapping was cleared), exactly one static (re-added) and exactly the two bodies, the active set's first at
    /// vehicle 4's position and its second at vehicle 9's (re-added in ascending ID); and after each call the
    /// <c>Timestep</c> has left at least one constraint and one pair-cache entry, so the next call's clear is
    /// observable.
    /// </summary>
    [Fact]
    public void HistoryFreeModeRebuildsEverySubstep()
    {
        var compiled = Vehicles.Value;
        var half = compiled.ChassisHalfExtents;
        var centreY = (half.Y - compiled.ChassisOffsetY) - Penetration;
        var secondX = LaneX + (2f * half.X) - Overlap;
        AssertFlatGround(LaneX, LaneZ);
        AssertFlatGround(secondX, LaneZ);
        uint[] ids = [4, 9];
        VehicleBody[] bodies = [Body(ids[0], LaneX, centreY), Body(ids[1], secondX, centreY)];

        var observer = new TimestepObserver();
        using var created = EngineCatalog.Create(Engine, RepoPaths.Root).Create();
        var engine = Assert.IsType<BepuEngine>(created);
        engine.BeforeTimestep = observer.Observe;
        Assert.Equal(EngineResultCode.Ok, engine.Load(Triangles.Value, compiled).Code);
        Assert.Equal(EngineResultCode.Ok, engine.Begin(ids).Code);
        Assert.True(observer.Calls.Count == 0, $"Load and Begin ran the BeforeTimestep callback {observer.Calls.Count} times; only Step runs a Timestep");

        var output = new VehicleBody[bodies.Length];
        var failures = new List<string>();
        for (var call = 1; call <= HistoryFreeCalls; call++)
        {
            var result = engine.Step(bodies, output, compiled.SubstepLength);
            Assert.True(result.Code == EngineResultCode.Ok, $"call {call}: Step returned {result}");
            Assert.True(
                observer.Calls.Count == call,
                $"after {call} Step calls the BeforeTimestep callback ran {observer.Calls.Count} times; it runs once before each Timestep");

            var seen = observer.Calls[^1];
            if (seen.Constraints != 0)
            {
                failures.Add($"call {call}: {seen.Constraints} constraints before the Timestep; Simulation.Clear() leaves none");
            }

            if (seen.PairCacheEntries != 0)
            {
                failures.Add($"call {call}: {seen.PairCacheEntries} pair-cache entries before the Timestep; PairCache.Mapping.Clear() leaves none");
            }

            if (seen.Statics != 1)
            {
                failures.Add($"call {call}: {seen.Statics} statics before the Timestep, not the one cached mesh re-added");
            }

            if (seen.Bodies.Length != bodies.Length)
            {
                failures.Add($"call {call}: {seen.Bodies.Length} active bodies before the Timestep, not the {bodies.Length} vehicles re-added");
            }
            else
            {
                for (var i = 0; i < bodies.Length; i++)
                {
                    var (x, z) = seen.Bodies[i];
                    if (x != Bits(bodies[i].Position.X) || z != Bits(bodies[i].Position.Z))
                    {
                        failures.Add(
                            $"call {call}: active body {i} is at x {BitConverter.UInt32BitsToSingle(x)}, z {BitConverter.UInt32BitsToSingle(z)}, not vehicle {bodies[i].Id}'s ({bodies[i].Position.X}, {bodies[i].Position.Z}); the bodies are re-added in ascending ID");
                    }
                }
            }

            var after = seen.Simulation;
            var constraintsLeft = after.Solver.CountConstraints();
            var entriesLeft = after.NarrowPhase.PairCache.Mapping.Count;
            if (constraintsLeft == 0 || entriesLeft == 0)
            {
                failures.Add(
                    $"call {call}: the Timestep left {constraintsLeft} constraints and {entriesLeft} pair-cache entries; the penetrating boxes must leave both, or the next call's clear shows nothing");
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count} failures, the first: {string.Join(Environment.NewLine, failures.Take(20))}");
    }

    /// <summary>
    /// FR-006, research R4 ("Bepu: one <c>Mesh</c> for everything. Bepu triangles are one-sided with the front opposite
    /// the right-handed normal (B−A)×(C−A), so heightfield triangles are emitted as (A, C, B) and mesh triangles in both
    /// windings. Bepu stores the vertices bit for bit"). Given a Bepu engine loaded with the vehicle world's kept
    /// triangles (<c>CopyStaticTriangles</c>) and begun with one vehicle 20 m above the lane, When it steps once and the
    /// <c>BeforeTimestep</c> callback reads its statics, Then there is exactly one static, at the origin with the
    /// identity orientation, whose shape is a <c>Mesh</c> of scale (1, 1, 1) holding H + 2M triangles for the core's H
    /// heightfield and M mesh triangles; and its triangles, each compared bit for bit and up to the rotation of its
    /// vertices that keeps its winding, are exactly the core's: (A, C, B) for each heightfield triangle, and (A, B, C)
    /// and (A, C, B) for each mesh triangle.
    /// </summary>
    [Fact]
    public void BepuStaticsAreExactlyTheCoreTriangles()
    {
        var triangles = Triangles.Value;
        var expected = new List<TriangleBits>(triangles.Length * 2);
        var heightfield = 0;
        var mesh = 0;
        foreach (var t in triangles)
        {
            if (t.Kind == StaticTriangleKind.HeightfieldUp)
            {
                heightfield++;
                expected.Add(Canonical(Bits(t.A), Bits(t.C), Bits(t.B)));
            }
            else
            {
                Assert.Equal(StaticTriangleKind.MeshDoubleSided, t.Kind);
                mesh++;
                expected.Add(Canonical(Bits(t.A), Bits(t.B), Bits(t.C)));
                expected.Add(Canonical(Bits(t.A), Bits(t.C), Bits(t.B)));
            }
        }

        Assert.True(heightfield > 0 && mesh > 0, $"the vehicle world keeps {heightfield} heightfield and {mesh} mesh triangles; both kinds must be present");

        var compiled = Vehicles.Value;
        var observer = new StaticsObserver();
        using var created = EngineCatalog.Create(Engine, RepoPaths.Root).Create();
        var engine = Assert.IsType<BepuEngine>(created);
        engine.BeforeTimestep = observer.Observe;
        Assert.Equal(EngineResultCode.Ok, engine.Load(triangles, compiled).Code);
        Assert.Equal(EngineResultCode.Ok, engine.Begin([1u]).Code);
        VehicleBody[] bodies = [Body(1, LaneX, ClearHeight)];
        var output = new VehicleBody[bodies.Length];
        Assert.Equal(EngineResultCode.Ok, engine.Step(bodies, output, compiled.SubstepLength).Code);

        var seen = Assert.Single(observer.Calls);
        Assert.True(seen.Statics == 1, $"{seen.Statics} statics before the Timestep; Bepu's statics are one Mesh");
        Assert.True(seen.ShapeType == BepuMesh.Id, $"the static's shape has type {seen.ShapeType}, not Mesh ({BepuMesh.Id})");
        uint[] origin = [Bits(0f), Bits(0f), Bits(0f)];
        uint[] identity = [Bits(0f), Bits(0f), Bits(0f), Bits(1f)];
        uint[] unitScale = [Bits(1f), Bits(1f), Bits(1f)];
        Assert.Equal(origin, seen.Position);
        Assert.Equal(identity, seen.Orientation);
        Assert.Equal(unitScale, seen.Scale);
        var actual = seen.Triangles;
        Assert.True(
            actual.Length == heightfield + (2 * mesh),
            $"Bepu's mesh holds {actual.Length} triangles; the core's {heightfield} heightfield triangles once and {mesh} mesh triangles in both windings make {heightfield + (2 * mesh)}");

        expected.Sort();
        var sorted = (TriangleBits[])actual.Clone();
        Array.Sort(sorted);
        for (var i = 0; i < sorted.Length; i++)
        {
            Assert.True(
                sorted[i].Equals(expected[i]),
                $"Bepu's mesh and the core's triangles first differ at sorted position {i} of {sorted.Length}: Bepu {sorted[i]}, the core {expected[i]}");
        }
    }

    /// <summary>
    /// US2 scenario 12 and FR-010 on Bepu's server build (tasks.md T083, T092): "On a candidate, a miss makes it Failed
    /// (<c>CoverageNotMet</c>), naming the same [seed and condition]". A real engine's verdict is evidence, never a test
    /// assertion, so which verdict Bepu earns is not asserted. Given Bepu's server build, When <c>VehicleChecks.Run</c>
    /// runs with its default seeds (1 to 50), Then its results hold exactly one coverage entry
    /// (<c>CoverageCheck.Scenario</c>), the last, after US1 scenarios 1 to 11, recording a verdict that is <c>Pass</c> or
    /// <c>Fail</c> (never <c>NotRun</c>) and its misses (the selection report's <c>coverage</c> member,
    /// <c>{verdict, misses}</c>): every miss names a seed of 1 to 50 and one of the check's three conditions, in seed
    /// order. A <c>Pass</c> carries no failure and no miss. A <c>Fail</c> carries either <c>CoverageNotMet</c>, with at
    /// least one miss and the first miss's seed and condition as its details, or <c>StepFaulted</c> naming a generated
    /// stream <c>vseed-&lt;nnn&gt;</c> of seeds 1 to 50, its step and its fault.
    /// </summary>
    [Fact]
    public void BepuCoverageVerdictIsRecorded()
    {
        var results = Results.Value;
        var coverage = Assert.Single(results, r => r.Scenario == CoverageCheck.Scenario);
        Assert.True(
            results.Count == Scenarios.Length + 1 && results[^1].Scenario == CoverageCheck.Scenario,
            $"VehicleChecks.Run gave [{string.Join(", ", results.Select(r => r.Scenario))}] for Bepu, not US1 scenarios 1 to 11 then the coverage check");
        Assert.True(
            coverage.Verdict is CheckVerdict.Pass or CheckVerdict.Fail,
            $"Bepu's coverage check recorded the verdict {coverage.Verdict}; a check that ran records Pass or Fail");

        string[] conditions = [CoverageCheck.PathCondition, CoverageCheck.ContactCondition, CoverageCheck.AirborneCondition];
        var misses = coverage.Misses;
        for (var i = 0; i < misses.Count; i++)
        {
            var miss = misses[i];
            Assert.True(miss.Seed is >= FirstGeneratedSeed and <= LastGeneratedSeed, $"Bepu's coverage miss {i} names seed {miss.Seed}, not one of {FirstGeneratedSeed} to {LastGeneratedSeed}");
            Assert.True(conditions.Contains(miss.Condition, StringComparer.Ordinal), $"Bepu's coverage miss {i} names the condition \"{miss.Condition}\", not one of the check's three");
            Assert.True(i == 0 || misses[i - 1].Seed <= miss.Seed, $"Bepu's coverage misses are not in seed order: miss {i - 1} names seed {misses[i - 1].Seed}, miss {i} seed {miss.Seed}");
        }

        if (coverage.Verdict == CheckVerdict.Pass)
        {
            Assert.Null(coverage.Failure);
            Assert.True(misses.Count == 0, $"Bepu's coverage check passed with {misses.Count} misses");
            return;
        }

        var failure = Assert.IsType<CheckFailure>(coverage.Failure);
        string[] allowed = [CoverageNotMet, StepFaulted];
        Assert.True(
            allowed.Contains(failure.Reason, StringComparer.Ordinal),
            $"Bepu's coverage check failed with {failure.Reason}, not one of {string.Join(", ", allowed)}");
        if (failure.Reason == CoverageNotMet)
        {
            Assert.True(misses.Count > 0, "Bepu's coverage check failed with CoverageNotMet and recorded no miss");
            Assert.Equal(misses[0].Seed, failure.Seed);
            Assert.Equal(misses[0].Condition, failure.Condition);
            return;
        }

        // A step of a generated stream faulted: the failure names the stream, the step and the fault.
        var stream = failure.Stream;
        Assert.NotNull(stream);
        Assert.True(
            stream.StartsWith(GeneratedPrefix, StringComparison.Ordinal)
                && stream.Length == GeneratedPrefix.Length + 3
                && int.TryParse(stream.AsSpan(GeneratedPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var seed)
                && seed is >= FirstGeneratedSeed and <= LastGeneratedSeed,
            $"Bepu's coverage StepFaulted names the stream {stream}, not a generated stream vseed-<nnn> of seeds {FirstGeneratedSeed} to {LastGeneratedSeed}");
        Assert.True(failure.Step is not null, $"Bepu's coverage StepFaulted on {stream} names no step");
        Assert.False(string.IsNullOrEmpty(failure.Fault), $"Bepu's coverage StepFaulted on {stream} names no fault");
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>The streams that back <paramref name="scenario"/> (data-model.md, Vehicle scenarios, "Backs").</summary>
    private static string[] BackingStreams(string scenario) => scenario switch
    {
        "US1.1" or "US1.9" => FlatAcceleration,
        "US1.2" => ["brake-to-stop"],
        "US1.3" => ["turning-circle"],
        "US1.4" => ["rolling-terrain"],
        "US1.5" => ["ramp-jump"],
        "US1.6" => Collisions,
        "US1.7" => ["thin-wall"],
        "US1.8" or "US1.10" => NamedStreams,
        "US1.11" => ["rejected-commands"],
        _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Not a scenario VehicleChecks.Run gives."),
    };

    /// <summary>The FR-037 reason a failed check of <paramref name="scenario"/> gives (contracts/selection-report.md#statuses).</summary>
    private static string ScenarioReason(string scenario) => scenario switch
    {
        "US1.1" or "US1.2" or "US1.3" or "US1.4" or "US1.5" or "US1.6" or "US1.7" => BehaviorCheckFailed,
        "US1.8" or "US1.9" => ServerNotReproducible,
        "US1.10" => ResetNotEquivalent,
        "US1.11" => RejectionNotNeutral,
        _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Not a scenario VehicleChecks.Run gives."),
    };

    /// <summary>
    /// The measured values of <paramref name="scenario"/>, each with its bound's key, relation and configured value, as
    /// <c>FixtureChecksTests</c> keys them (the selection report's <c>checks[]</c> names).
    /// </summary>
    private static Bounded[] Expectations(string scenario)
    {
        var selection = Thresholds.Value;
        var tolerance = (double)Vehicles.Value.ContactTolerance;
        var maxTilt = (double)selection.Acceleration.MaxTiltDeg;
        return scenario switch
        {
            "US1.1" =>
            [
                new("fractionOfTopSpeed", "minFractionOfTopSpeed", Relation.AtLeast, (double)selection.Acceleration.MinFractionOfTopSpeed),
                new("overshootFraction", "maxOvershootFraction", Relation.AtMost, (double)selection.Acceleration.MaxOvershootFraction),
                new("maxTiltDeg", "maxTiltDeg", Relation.AtMost, maxTilt),
                new("wheelsInContact", "minWheelsInContact", Relation.AtLeast, 4.0),
            ],
            "US1.2" =>
            [
                new("distanceFraction", "maxDistanceFraction", Relation.AtMost, (double)selection.Braking.MaxDistanceFraction),
                new("speedAtRest", "restSpeed", Relation.Below, (double)selection.Braking.RestSpeed),
                new("maxTiltDeg", "maxTiltDeg", Relation.AtMost, maxTilt),
            ],
            "US1.3" =>
            [
                new("headingChangeDeg", "minHeadingChangeDeg", Relation.AtLeast, 360.0),
                new("headingReversals", "maxHeadingReversals", Relation.AtMost, 0.0),
                new("maxSpeedError", "speedBand", Relation.AtMost, (double)selection.Turning.SpeedBand),
                new("radiusError", "maxRadiusError", Relation.AtMost, (double)selection.Turning.MaxRadiusError),
            ],
            "US1.4" =>
            [
                new("maxPenetration", "contactTolerance", Relation.AtMost, tolerance),
                new("finalTiltDeg", "maxTiltDeg", Relation.AtMost, maxTilt),
            ],
            "US1.5" =>
            [
                new("lipAirborneOffsetSteps", "lipAirborneWithinSteps", Relation.AtMost, (double)selection.Landing.LipAirborneWithinSteps),
                new("landingPenetration", "contactTolerance", Relation.AtMost, tolerance),

                // ⌈settleSeconds × rate⌉ at ramp-jump's 30 Hz.
                new("settleSteps", "maxSettleSteps", Relation.AtMost, System.Math.Ceiling((double)selection.Landing.SettleSeconds * Hz)),

                // Above 0, a bound of the contract, not of the configuration, so not among the check's bounds.
                new("landingPastLipMetres", null, Relation.Above, 0.0),
                new("airbornePhases", "minAirbornePhases", Relation.AtLeast, 1.0),
                new("landings", "minLandings", Relation.AtLeast, 1.0),
            ],
            "US1.6" =>
            [
                new("contactEventOffsetSteps", "contactEventOffsetSteps", Relation.EqualTo, 0.0),
                new("maxPenetration", "contactTolerance", Relation.AtMost, tolerance),
                new("closingSpeedFraction", "maxClosingSpeedFraction", Relation.AtMost, (double)selection.Collision.MaxClosingSpeedFraction),
                new("contactPairs", "minContactPairs", Relation.AtLeast, 1.0),
            ],
            "US1.7" => [new("maxPastFarFace", "maxPastFarFace", Relation.AtMost, 0.0)],
            "US1.8" or "US1.9" or "US1.10" or "US1.11" => [new("differingSteps", "maxDifferingSteps", Relation.AtMost, 0.0)],
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Not a scenario VehicleChecks.Run gives."),
        };
    }

    /// <summary>
    /// Every measured value <paramref name="scenario"/> may record (contracts/selection-report.md, Check values): those
    /// of <see cref="Expectations"/>, and for US1.8 also <c>processes</c>, which has no bound.
    /// </summary>
    private static string[] MeasuredNames(string scenario) =>
        [.. Expectations(scenario).Select(e => e.Measured), .. scenario == "US1.8" ? ["processes"] : Array.Empty<string>()];

    private static bool Holds(double measured, Relation relation, double bound) => relation switch
    {
        Relation.AtLeast => measured >= bound,
        Relation.AtMost => measured <= bound,
        Relation.Below => measured < bound,
        Relation.EqualTo => measured == bound,
        Relation.Above => measured > bound,
        _ => throw new ArgumentOutOfRangeException(nameof(relation), relation, "Not a relation."),
    };

    private static string Format(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static string Describe(IReadOnlyList<CheckResult> results) =>
        string.Join("; ", results.Select(r => $"{r.Scenario} {r.Stream}: {r.Verdict}{(r.Failure is { } failure ? " " + failure.Reason : string.Empty)}"));

    /// <summary>Asserts the vehicle world's ground under (x, z) is at y = 0, the height the bodies are placed against.</summary>
    private static void AssertFlatGround(float x, float z)
    {
        var ground = VehicleWorld.Value.HeightAt(x, z);
        Assert.True(ground == 0f, $"the lane at ({x}, {z}) is at y = {ground}, not 0");
    }

    /// <summary>An upright chassis body at rest at (x, y, <see cref="LaneZ"/>).</summary>
    private static VehicleBody Body(uint id, float x, float y) => new()
    {
        Id = id,
        Position = new Vec3(x, y, LaneZ),
        Orientation = Quat.Identity,
        LinearVelocity = new Vec3(0f, 0f, 0f),
        AngularVelocity = new Vec3(0f, 0f, 0f),
    };

    private static uint Bits(float value) => BitConverter.SingleToUInt32Bits(value);

    private static VertexBits Bits(Vec3 v) => new(Bits(v.X), Bits(v.Y), Bits(v.Z));

    private static VertexBits Bits(System.Numerics.Vector3 v) => new(Bits(v.X), Bits(v.Y), Bits(v.Z));

    /// <summary>
    /// The triangle (a, b, c) rotated so its smallest vertex comes first: (a, b, c), (b, c, a) and (c, a, b) are one
    /// triangle with one winding, so the rotation compares vertices bit for bit and windings exactly without fixing
    /// which vertex an emitter writes first.
    /// </summary>
    private static TriangleBits Canonical(VertexBits a, VertexBits b, VertexBits c)
    {
        if (a.CompareTo(b) <= 0 && a.CompareTo(c) <= 0)
        {
            return new TriangleBits(a, b, c);
        }

        return b.CompareTo(c) <= 0 ? new TriangleBits(b, c, a) : new TriangleBits(c, a, b);
    }

    /// <summary>The committed <c>simcore/vehicles/config/default.json</c>'s vehicle section, compiled at <paramref name="hz"/>.</summary>
    private static CompiledVehicleConfig Compile(int hz)
    {
        var load = SimConfigJson.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "config", "default.json"));
        Assert.Empty(load.Errors);
        return CompiledVehicleConfig.Create(Assert.IsType<VehicleConfig>(load.VehicleConfig), hz);
    }

    /// <summary>The committed <c>simcore/vehicles/selection.json</c>, checked.</summary>
    private static SelectionConfig LoadSelection()
    {
        var load = SelectionConfigValidator.Check(RepoPaths.ReadAllText("simcore", "vehicles", "selection.json"));
        Assert.Empty(load.Errors);
        return Assert.IsType<SelectionConfig>(load.Config);
    }

    /// <summary>
    /// A measured value of a check, the key of the bound it lies inside (null for a bound the contract fixes, which the
    /// check's bounds do not list), the relation and the bound's configured value.
    /// </summary>
    private sealed record Bounded(string Measured, string? Bound, Relation Relation, double Expected);

    /// <summary>A vertex's three coordinates as their <see cref="float"/> bits, ordered x, then y, then z.</summary>
    private readonly record struct VertexBits(uint X, uint Y, uint Z) : IComparable<VertexBits>
    {
        public int CompareTo(VertexBits other)
        {
            var x = X.CompareTo(other.X);
            if (x != 0)
            {
                return x;
            }

            var y = Y.CompareTo(other.Y);
            return y != 0 ? y : Z.CompareTo(other.Z);
        }

        public override string ToString() =>
            $"({BitConverter.UInt32BitsToSingle(X).ToString("R", CultureInfo.InvariantCulture)}, {BitConverter.UInt32BitsToSingle(Y).ToString("R", CultureInfo.InvariantCulture)}, {BitConverter.UInt32BitsToSingle(Z).ToString("R", CultureInfo.InvariantCulture)})";
    }

    /// <summary>A triangle's three vertices in winding order, ordered vertex by vertex.</summary>
    private readonly record struct TriangleBits(VertexBits A, VertexBits B, VertexBits C) : IComparable<TriangleBits>
    {
        public int CompareTo(TriangleBits other)
        {
            var a = A.CompareTo(other.A);
            if (a != 0)
            {
                return a;
            }

            var b = B.CompareTo(other.B);
            return b != 0 ? b : C.CompareTo(other.C);
        }

        public override string ToString() => $"[{A}, {B}, {C}]";
    }

    /// <summary>
    /// What the history-free test's <c>BeforeTimestep</c> callback saw at one call: the simulation, its constraint
    /// count, its pair-cache entries, its statics, and its active bodies' x and z bits in active-set order.
    /// </summary>
    private sealed record Observed(Simulation Simulation, int Constraints, int PairCacheEntries, int Statics, (uint X, uint Z)[] Bodies);

    /// <summary>The history-free test's counting callback: one <see cref="Observed"/> per call, in order.</summary>
    private sealed class TimestepObserver
    {
        private readonly List<Observed> _calls = [];

        public IReadOnlyList<Observed> Calls => _calls;

        public void Observe(Simulation simulation)
        {
            var active = simulation.Bodies.ActiveSet;
            var bodies = new (uint X, uint Z)[active.Count];
            for (var i = 0; i < active.Count; i++)
            {
                var pose = simulation.Bodies[active.IndexToHandle[i]].Pose;
                bodies[i] = (Bits(pose.Position.X), Bits(pose.Position.Z));
            }

            _calls.Add(new Observed(
                simulation,
                simulation.Solver.CountConstraints(),
                simulation.NarrowPhase.PairCache.Mapping.Count,
                simulation.Statics.Count,
                bodies));
        }
    }

    /// <summary>
    /// What the statics test's callback saw at one call: the static count and, for the first static, its shape type,
    /// its pose's position and orientation bits, and, when its shape is a <c>Mesh</c>, the mesh's scale bits and every
    /// triangle canonicalized (<see cref="Canonical"/>), in the mesh's order.
    /// </summary>
    private sealed record SeenStatics(int Statics, int ShapeType, uint[] Position, uint[] Orientation, uint[] Scale, TriangleBits[] Triangles);

    /// <summary>The statics test's callback: one <see cref="SeenStatics"/> per call, in order.</summary>
    private sealed class StaticsObserver
    {
        private readonly List<SeenStatics> _calls = [];

        public IReadOnlyList<SeenStatics> Calls => _calls;

        public void Observe(Simulation simulation)
        {
            var count = simulation.Statics.Count;
            if (count == 0)
            {
                _calls.Add(new SeenStatics(0, -1, [], [], [], []));
                return;
            }

            var reference = simulation.Statics[0];
            var shape = reference.Shape;
            var pose = reference.Pose;
            uint[] position = [Bits(pose.Position.X), Bits(pose.Position.Y), Bits(pose.Position.Z)];
            uint[] orientation = [Bits(pose.Orientation.X), Bits(pose.Orientation.Y), Bits(pose.Orientation.Z), Bits(pose.Orientation.W)];
            if (shape.Type != BepuMesh.Id)
            {
                _calls.Add(new SeenStatics(count, shape.Type, position, orientation, [], []));
                return;
            }

            ref var mesh = ref simulation.Shapes.GetShape<BepuMesh>(shape.Index);
            var scale = mesh.Scale;
            var triangles = new TriangleBits[mesh.Triangles.Length];
            for (var i = 0; i < triangles.Length; i++)
            {
                ref var triangle = ref mesh.Triangles[i];
                triangles[i] = Canonical(Bits(triangle.A), Bits(triangle.B), Bits(triangle.C));
            }

            _calls.Add(new SeenStatics(count, shape.Type, position, orientation, [Bits(scale.X), Bits(scale.Y), Bits(scale.Z)], triangles));
        }
    }
}
