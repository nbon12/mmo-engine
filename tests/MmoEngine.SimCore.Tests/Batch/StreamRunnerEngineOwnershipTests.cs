using System.Buffers.Binary;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Tests.Vehicles.Config;
using MmoEngine.SimCore.Vehicles;

namespace MmoEngine.SimCore.Tests.Batch;

/// <summary>
/// The engine instance's owner (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#interface,
/// Ownership): the caller of <see cref="IVehicleEngineFactory.Create"/> disposes the instance once, after its
/// world's last call, on every path. <see cref="StreamRunner"/> creates one instance per run of a version 2
/// stream, so every <c>Run</c> and <c>RunWindow</c>, through either collision overload, disposes it exactly once:
/// after the records are returned, after a step fault, after the engine refused <c>Load</c> or <c>Begin</c>, and
/// after a window's arguments or start state are refused. A vehicle configuration that does not compile is
/// refused before any instance is created. Without this, an adapter's native memory (Bepu's world-owned
/// <c>BufferPool</c>, which no finalizer frees) would leak once per stream run and per divergence window.
/// </summary>
/// <remarks>
/// The stream here is built in the test: one vehicle (ID 4) upright at rest on <see cref="VehicleWorlds.Flat"/>
/// at the spawn compression, at 30 Hz with the placeholder vehicle configuration, three steps with no command,
/// recorded under <see cref="FakeVehicleEngine.DefaultIdentity"/>. Expected hashes are not checked by the runner,
/// so they are 0. The engines are <see cref="FakeVehicleEngine"/>s from a <see cref="FakeVehicleEngineFactory"/>,
/// which throw on any call after <see cref="FakeVehicleEngine.Dispose"/> and record it last.
/// </remarks>
public sealed class StreamRunnerEngineOwnershipTests
{
    private const int Hz = 30;
    private const ulong Salt = 11;
    private const uint VehicleId = 4;
    private const int VehicleLength = 112;
    private const int WheelCount = 4;
    private const int WheelsOffset = 56;
    private const int WheelLength = 13;
    private const float AttachY = -0.26f;
    private const float RestLength = 0.35f;
    private const float WheelRadius = 0.35f;
    private const int StepCount = 3;

    private static readonly CollisionWorld Flat = VehicleWorlds.Flat().World;

    /// <summary>Rows <c>(case, collision overload)</c>: each path with the collision file and with the list of worlds.</summary>
    public static TheoryData<string, string> DisposalCases
    {
        get
        {
            string[] cases =
            [
                "run-returns-its-records",
                "window-returns-its-records",
                "run-step-fault",
                "window-step-fault",
                "load-refused",
                "begin-refused",
                "window-count-refused",
                "window-start-state-refused",
            ];
            var data = new TheoryData<string, string>();
            foreach (var caseName in cases)
            {
                data.Add(caseName, "collision-file");
                data.Add(caseName, "collision-worlds");
            }

            return data;
        }
    }

    /// <summary>
    /// contracts/engine-adapter.md#interface (Ownership): Given a version 2 stream and a factory of fakes scripted for
    /// the row's path, When the runner runs the stream (or a window of it) through the row's collision overload,
    /// Then it creates exactly one engine, which received <c>Load</c> first, and disposes it exactly once, as its
    /// last call, whether the run returned its three records (or the window's two), threw
    /// <see cref="StepFaultException"/> (the second engine call faulted), threw
    /// <see cref="InvalidOperationException"/> (<c>Load</c> or <c>Begin</c> refused, in the world's constructor or
    /// its <c>Reset</c>), threw <see cref="ArgumentOutOfRangeException"/> (a window <c>count</c> of 0, refused after
    /// the world was opened) or threw <see cref="CoreFormatException"/> (a truncated start state).
    /// </summary>
    [Theory]
    [MemberData(nameof(DisposalCases))]
    public void EveryEngineTheRunnerCreatesIsDisposedOnce(string caseName, string overload)
    {
        var stream = Stream(PlaceholderVehicles());
        var factory = new FakeVehicleEngineFactory(configure: engine =>
        {
            switch (caseName)
            {
                case "run-step-fault":
                case "window-step-fault":
                    engine.ScriptStep(1, new EngineResult(EngineResultCode.Faulted, 9));
                    break;
                case "load-refused":
                    engine.ScriptLoad(0, new EngineResult(EngineResultCode.LoadRefused, 3));
                    break;
                case "begin-refused":
                    engine.ScriptBegin(0, new EngineResult(EngineResultCode.LoadRefused, 5));
                    break;
            }
        });
        var label = $"{caseName} through the {overload} overload";

        var thrown = Record.Exception(() => RunCase(caseName, overload, stream, factory, out var records));
        var expected = caseName switch
        {
            "run-step-fault" or "window-step-fault" => typeof(StepFaultException),
            "load-refused" or "begin-refused" => typeof(InvalidOperationException),
            "window-count-refused" => typeof(ArgumentOutOfRangeException),
            "window-start-state-refused" => typeof(CoreFormatException),
            _ => null,
        };
        Assert.True(
            thrown?.GetType() == expected,
            $"{label}: expected {expected?.Name ?? "no exception"}, got {thrown?.GetType().Name ?? "none"}: {thrown?.Message}");

        var engine = Assert.Single(factory.Created);
        Assert.True(engine.DisposeCount == 1, $"{label}: the runner disposed its engine {engine.DisposeCount} times, expected exactly once");
        Assert.True(engine.Calls.Count >= 2 && engine.Calls[0] == FakeEngineCallKind.Load, $"{label}: the engine's calls [{string.Join(", ", engine.Calls)}] must start with Load");
        Assert.True(engine.Calls[^1] == FakeEngineCallKind.Dispose, $"{label}: the engine's last call is {engine.Calls[^1]}, expected Dispose");
        Assert.Equal(1, engine.Calls.Count(c => c == FakeEngineCallKind.Dispose));
    }

    /// <summary>
    /// The run's results are the same with the engine disposed at the end: Given the stream, When it runs whole and
    /// as a window of its last two steps from step 1's committed state with its events cleared, Then the whole run
    /// gives three records and the window two, equal to the whole run's last two, and each run's one engine is
    /// disposed once.
    /// </summary>
    [Fact]
    public void ADisposedEngineStillGivesTheRunsRecords()
    {
        var stream = Stream(PlaceholderVehicles());
        var factory = new FakeVehicleEngineFactory();

        var whole = StreamRunner.Run(stream, [Flat], factory);
        var records = Records(whole);
        Assert.Equal(StepCount, records.Count);
        var startState = StateSerializer.ClearEvents(records[0].State, 2);
        var window = Records(StreamRunner.RunWindow(stream, [Flat], factory, startState, records[0].Step, StepCount - 1));

        Assert.Equal(2, factory.Created.Count);
        Assert.All(factory.Created, engine => Assert.Equal(1, engine.DisposeCount));
        Assert.Equal(StepCount - 1, window.Count);
        for (var i = 0; i < window.Count; i++)
        {
            Assert.Equal(records[i + 1].Step, window[i].Step);
            Assert.Equal(records[i + 1].Hash, window[i].Hash);
            Assert.Equal(records[i + 1].State, window[i].State);
        }
    }

    /// <summary>
    /// contracts/engine-adapter.md#interface (Ownership) and contracts/vehicle-formats.md#opening-a-version-2-stream-to-run
    /// (check 7 before 8): Given a version 2 stream whose vehicle configuration breaks a relation (a suspension travel
    /// above its rest length), When the runner runs it through either collision overload, whole or as a window,
    /// Then it throws <see cref="ConfigValidationException"/> and the factory created no engine, so there is
    /// nothing to dispose.
    /// </summary>
    [Theory]
    [InlineData("run", "collision-file")]
    [InlineData("run", "collision-worlds")]
    [InlineData("window", "collision-file")]
    [InlineData("window", "collision-worlds")]
    public void AnInvalidVehicleConfigurationCreatesNoEngine(string run, string overload)
    {
        var vehicles = PlaceholderVehicles();
        vehicles.SuspensionTravel = vehicles.SuspensionRestLength + 0.05f;
        var stream = Stream(vehicles);
        var factory = new FakeVehicleEngineFactory();
        var caseName = run == "run" ? "run-returns-its-records" : "window-returns-its-records";

        var thrown = Record.Exception(() => RunCase(caseName, overload, stream, factory, out _));

        Assert.True(thrown is ConfigValidationException, $"{run} through the {overload} overload: expected ConfigValidationException, got {thrown?.GetType().Name ?? "none"}: {thrown?.Message}");
        Assert.Empty(factory.Created);
    }

    /// <summary>Runs the row: the whole stream, or a window of its steps from the initial state, through the overload.</summary>
    private static void RunCase(string caseName, string overload, byte[] stream, FakeVehicleEngineFactory factory, out byte[] records)
    {
        var file = overload == "collision-file";
        if (!caseName.StartsWith("window", StringComparison.Ordinal))
        {
            records = file ? StreamRunner.Run(stream, CollisionFile.Encode(Flat.Data), factory) : StreamRunner.Run(stream, [Flat], factory);
            return;
        }

        var startState = caseName == "window-start-state-refused" ? InitialState()[..10] : InitialState();
        var count = caseName == "window-count-refused" ? 0 : StepCount - 1;
        records = file
            ? StreamRunner.RunWindow(stream, CollisionFile.Encode(Flat.Data), factory, startState, 0, count)
            : StreamRunner.RunWindow(stream, [Flat], factory, startState, 0, count);
    }

    private static VehicleConfig PlaceholderVehicles() => VehicleConfigRuleTableTests.Placeholders();

    /// <summary>The test's version 2 stream with <paramref name="vehicles"/>: three steps after step 0, no command.</summary>
    private static byte[] Stream(VehicleConfig vehicles)
    {
        RecordedStep[] steps = [.. Enumerable.Range(1, StepCount).Select(n => new RecordedStep((uint)n, [], [], 0, 0))];
        return new RecordedStream(
            SimCoreVersion.RulesRevision,
            SimCoreVersion.VehicleRulesRevision,
            FakeVehicleEngine.DefaultIdentity,
            Hz,
            seed: 0,
            Salt,
            Flat.Checksum,
            TestConfigs.At(Hz),
            vehicles,
            InitialState(),
            steps).Encode();
    }

    /// <summary>
    /// Canonical state version 2 at step 0: no character, then one vehicle record (contracts/vehicle-formats.md#vehicle-record-112-bytes)
    /// upright at rest at the spawn height over flat ground, every wheel at the placeholder spawn compression and in
    /// contact, then the two vehicle event counts, 0.
    /// </summary>
    private static byte[] InitialState()
    {
        var compression = CompiledVehicleConfig.Create(PlaceholderVehicles(), Hz).SpawnCompression;
        var version1 = TestStates.Build(0, []);
        var bytes = new byte[version1.Length + 2 + VehicleLength + 2 + 2];
        version1.CopyTo(bytes, 0);
        var span = bytes.AsSpan(version1.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(span, 1);
        var record = span.Slice(2, VehicleLength);
        BinaryPrimitives.WriteUInt32LittleEndian(record, VehicleId);
        BinaryPrimitives.WriteSingleLittleEndian(record[8..], VehicleWorlds.RestingCentreHeight(0f, AttachY, RestLength, WheelRadius, compression));
        BinaryPrimitives.WriteSingleLittleEndian(record[28..], 1f);
        for (var w = 0; w < WheelCount; w++)
        {
            var wheel = record.Slice(WheelsOffset + (WheelLength * w), WheelLength);
            BinaryPrimitives.WriteSingleLittleEndian(wheel[8..], compression);
            wheel[12] = 1;
        }

        return bytes;
    }

    private static List<(uint Step, byte[] State, ulong Hash)> Records(ReadOnlySpan<byte> records)
    {
        var steps = new List<(uint, byte[], ulong)>();
        var offset = 0;
        while (offset < records.Length)
        {
            Assert.True(
                StepRecord.TryRead(records[offset..], 2, out var step, out var state, out var hash, out _, out var length),
                $"the layout 2 record at offset {offset} runs past the end of the {records.Length} bytes of records");
            steps.Add((step, state.ToArray(), hash));
            offset += length;
        }

        return steps;
    }
}
