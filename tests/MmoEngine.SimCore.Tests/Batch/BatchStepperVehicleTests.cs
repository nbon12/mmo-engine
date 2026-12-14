using System.Buffers.Binary;
using System.Text;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Tests.Vehicles.Config;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Tests.Batch;

/// <summary>
/// <see cref="BatchStepper"/> with vehicles (US2 scenario 5, FR-020;
/// specs/016-vehicle-physics-selection/contracts/engine-adapter.md#browser-hosts and #interface, Ownership;
/// contracts/vehicle-config.md#where-the-guard-runs). A stepper built with an engine factory
/// (<c>new BatchStepper(32, factory)</c>) and given a vehicle configuration with <c>LoadVehicleConfig</c> reads a
/// version 2 state at <c>Reset</c>; <c>StepQueued</c> then applies each queued command to the first vehicle (the
/// lowest ID) and the neutral input to every other vehicle and character, and writes layout 2 records
/// (<c>u32 step | u32 stateLength | state | u64 hash | u64 v1PartHash</c>). With no vehicle configuration it
/// behaves exactly as in 015. The stepper owns every engine it creates and disposes it once.
/// </summary>
/// <remarks>
/// The tests drive the stepper through its byte buffers, as JavaScript does, and read the report with
/// <see cref="BinaryPrimitives"/> at the contract's offsets (load calls: <c>u32</c> text length at 0, UTF-8 text at
/// 4; <c>StepQueued</c>: <c>u32</c> record count at 0, <c>u32</c> records length L at 4, the records at 8). The
/// vehicle stream is built in the test on <see cref="VehicleWorlds.Flat"/> with the placeholder vehicle
/// configuration; the committed <c>simcore/</c> files are only read, through <see cref="RepoPaths"/>.
/// </remarks>
public sealed class BatchStepperVehicleTests
{
    /// <summary>The hosts' command capacity (<c>new BatchStepper(32, factory)</c>).</summary>
    private const int HostCapacity = 32;

    /// <summary>The batchable streams' step count: three host batches.</summary>
    private const int StreamSteps = 96;

    private const int CommandSize = InputCodec.EncodedSize;

    /// <summary>The <c>StepQueued</c> report header: <c>u32</c> record count and <c>u32</c> records length.</summary>
    private const int ReportHeaderLength = 8;

    /// <summary>The record layout of a version 2 stream (contracts/vehicle-formats.md#step-record-version-2).</summary>
    private const int Layout2 = 2;

    /// <summary>A layout 2 record's <c>step</c>, <c>stateLength</c>, <c>hash</c> and <c>v1PartHash</c>.</summary>
    private const int Layout2Overhead = 24;

    private const ulong Salt = 0x0fedcba987654321UL;

    /// <summary>The character of the vehicle stream: away from every vehicle, standing on the flat ground.</summary>
    private const uint CharacterId = 1;

    private const float CharacterX = -40f;
    private const float CharacterZ = 40f;

    /// <summary>A vehicle record's length (contracts/vehicle-formats.md#vehicle-record-112-bytes).</summary>
    private const int VehicleLength = 112;

    private const int WheelCount = 4;
    private const int WheelsOffset = 56;
    private const int WheelLength = 13;

    /// <summary>The vehicle record's <c>orientation.w</c> offset.</summary>
    private const int OrientationWOffset = 28;

    /// <summary>The vehicle record's <c>lastSequence</c> offset.</summary>
    private const int VehicleLastSequenceOffset = 108;

    /// <summary>The character record's <c>lastSequence</c> offset (contracts/state-serialization.md#character-record).</summary>
    private const int CharacterLastSequenceOffset = 46;

    /// <summary>The version 2 header's length and its <c>configLength</c>, <c>vehicleConfigLength</c> and <c>initialStateLength</c> offsets.</summary>
    private const int HeaderLengthV2 = 116;

    private const int ConfigLengthOffsetV2 = 92;
    private const int VehicleConfigLengthOffsetV2 = 96;
    private const int InitialStateLengthOffsetV2 = 100;

    /// <summary>The fake engine's rows and the fixture engine's rows.</summary>
    private const string Fake = "fake";

    private const string Fixture = "fixture";

    /// <summary>
    /// The vehicles of the vehicle stream, in ascending ID: ID 2 is the first vehicle (index 0), the one the
    /// queued commands drive, starting 40 m behind the centre along +Z (its forward axis); IDs 5 and 9 are parked
    /// 24 m to either side, so a driven vehicle that steers never reaches them.
    /// </summary>
    private static readonly (uint Id, float X, float Z)[] Spawns = [(2, 0f, -40f), (5, 24f, -40f), (9, -24f, -40f)];

    /// <summary>Rows (engine, batch size, hz): the fake and the fixture, each with {1, 7, 32} crossed with 20, 30 and 60 Hz.</summary>
    public static TheoryData<string, int, int> EnginesBatchSizesAndRates =>
        TestRates.WithRateLast<string, int>((Fake, 1), (Fake, 7), (Fake, 32), (Fixture, 1), (Fixture, 7), (Fixture, 32));

    /// <summary>Rows (batch size, hz) of 015's <c>BatchStepperTests.QueuedCommandsEqualOneAtATime</c>: {1, 2, 7, 32} crossed with 20, 30 and 60 Hz.</summary>
    public static TheoryData<int, int> BatchSizesAndRates => TestRates.WithRateLast(1, 2, 7, 32);

    /// <summary>The configurations <c>LoadVehicleConfig</c> refuses: two field errors, and two relation errors.</summary>
    public static TheoryData<string> InvalidVehicleConfigs => ["field-errors", "relation-errors"];

    /// <summary>
    /// US2 scenario 5 and FR-020: Given a vehicle stream at <paramref name="hz"/> (one character and three vehicles
    /// on flat ground with the placeholder vehicle configuration, 96 steps, each one command for the first
    /// vehicle, every 16th invalid) recorded under the row's engine identity, When stepper A
    /// (<c>new BatchStepper(32, factory)</c>, loaded with <c>LoadCollision</c>, <c>LoadConfig</c>,
    /// <c>LoadVehicleConfig</c> and <c>Reset</c> with the stream's version 2 initial state and match salt) is given
    /// the 17-byte commands <paramref name="batchSize"/> at a time with one <c>StepQueued(batchSize)</c> per batch
    /// (the last batch shorter), and stepper B is driven the same way one command per call, Then every call returns
    /// the number of commands queued and its report header counts that many records, every record is a whole
    /// layout 2 record, A's records equal B's byte for byte, and both equal
    /// <c>StreamRunner.Run(stream, collision, factory)</c> of the same commands given to vehicle index 0 (the
    /// lowest ID) with the neutral input for every other vehicle and the character, byte for byte; the last state's
    /// first vehicle has applied the last valid command (its <c>lastSequence</c> is that command's sequence) while
    /// the other vehicles and the character have applied none; and once each stepper is disposed, every engine it
    /// created has been disposed exactly once (contracts/engine-adapter.md#interface, Ownership).
    /// </summary>
    [Theory]
    [MemberData(nameof(EnginesBatchSizesAndRates))]
    public void QueuedCommandsForTheFirstVehicleEqualOneAtATime(string engine, int batchSize, int hz)
    {
        var label = $"{engine}, {hz} Hz, batches of {batchSize}";
        var factoryA = new DisposalCountingFactory(EngineFactory(engine));
        var factoryB = new DisposalCountingFactory(EngineFactory(engine));
        var stream = VehicleBatchStream.Create(hz, factoryA.Identity);
        var fromA = new List<byte>();
        var fromB = new List<byte>();

        using (var a = LoadedWithVehicles(stream, factoryA))
        {
            for (var start = 0; start < StreamSteps; start += batchSize)
            {
                var count = System.Math.Min(batchSize, StreamSteps - start);
                Queue(a, stream.Commands.AsSpan(start, count));
                var stepped = a.StepQueued(count);
                Assert.True(stepped == count, $"{label}: the batch at command {start} returned {stepped}, not {count}");
                fromA.AddRange(ReportRecords(a, count, $"{label}, batch at command {start}"));
            }
        }

        using (var b = LoadedWithVehicles(stream, factoryB))
        {
            for (var k = 0; k < StreamSteps; k++)
            {
                Queue(b, stream.Commands.AsSpan(k, 1));
                var stepped = b.StepQueued(1);
                Assert.True(stepped == 1, $"{engine}, {hz} Hz, one at a time: command {k} returned {stepped}, not 1");
                fromB.AddRange(ReportRecords(b, 1, $"{engine}, {hz} Hz, one at a time, command {k}"));
            }
        }

        var batched = Layout2Records(fromA.ToArray(), $"{label}: stepper A");
        Assert.True(batched.Count == StreamSteps, $"{label}: stepper A wrote {batched.Count} records, not {StreamSteps}");
        for (var k = 0; k < batched.Count; k++)
        {
            Assert.True(batched[k].Step == stream.StepNumber(k), $"{label}: record {k} is step {batched[k].Step}, not {stream.StepNumber(k)}");
        }

        var runner = StreamRunner.Run(stream.Stream, stream.Collision, EngineFactory(engine));
        AssertSameBytes(fromB.ToArray(), fromA.ToArray(), $"{label} against one command per call");
        AssertSameBytes(runner, fromA.ToArray(), $"{label} against StreamRunner.Run with the commands on vehicle index 0");

        var last = batched[^1].State;
        var v1PartLength = StateSerializer.V1PartLength(last);
        Assert.Equal(stream.LastValidSequence, VehicleLastSequence(last, v1PartLength, 0));
        for (var v = 1; v < Spawns.Length; v++)
        {
            Assert.True(
                VehicleLastSequence(last, v1PartLength, v) == 0u,
                $"{label}: vehicle {Spawns[v].Id} (index {v}) applied sequence {VehicleLastSequence(last, v1PartLength, v)}; only the first vehicle is driven");
        }

        var characterSequence = BinaryPrimitives.ReadUInt32LittleEndian(last.AsSpan(TestStates.CharacterOffset(0) + CharacterLastSequenceOffset));
        Assert.True(characterSequence == 0u, $"{label}: the character applied sequence {characterSequence}; it gets the neutral input");

        foreach (var (factory, name) in new[] { (factoryA, "A"), (factoryB, "B") })
        {
            Assert.NotEmpty(factory.Created);
            Assert.All(
                factory.Created,
                created => Assert.True(created.DisposeCount == 1, $"{label}: an engine stepper {name} created was disposed {created.DisposeCount} times, not once"));
        }
    }

    /// <summary>
    /// contracts/engine-adapter.md#browser-hosts ("With no vehicle configuration it behaves exactly as in 015"), on
    /// 015's rows of <c>BatchStepperTests.QueuedCommandsEqualOneAtATime</c>: Given 015's batchable stream (one
    /// character on <c>simcore/content/test-world.mmcd</c> with <c>TestConfigs.At(hz)</c>, 96 steps of one command
    /// for character index 0, every 16th invalid), When stepper A, built with an engine factory
    /// (<c>new BatchStepper(32, factory)</c>) but given no vehicle configuration, is loaded with the collision file,
    /// the config block and the version 1 initial state and given the commands <paramref name="batchSize"/> at a
    /// time, and 015's stepper B (<c>new BatchStepper(32)</c>) is driven the same way one command per call, Then
    /// every call returns the number of commands queued, A's records (layout 1) equal B's byte for byte, both equal
    /// <c>StreamRunner.Run(stream, collision)</c> byte for byte, and the factory created no engine.
    /// </summary>
    [Theory]
    [MemberData(nameof(BatchSizesAndRates))]
    public void WithoutAVehicleConfigurationItBehavesAs015(int batchSize, int hz)
    {
        var label = $"{hz} Hz, batches of {batchSize}, no vehicle configuration";
        var stream = CharacterBatchStream.Create(hz);
        var factory = new FakeVehicleEngineFactory();
        var fromA = new List<byte>();
        var fromB = new List<byte>();

        using (var a = new BatchStepper(HostCapacity, factory))
        {
            LoadCharacters(a, stream);
            for (var start = 0; start < StreamSteps; start += batchSize)
            {
                var count = System.Math.Min(batchSize, StreamSteps - start);
                Queue(a, stream.Commands.AsSpan(start, count));
                var stepped = a.StepQueued(count);
                Assert.True(stepped == count, $"{label}: the batch at command {start} returned {stepped}, not {count}");
                fromA.AddRange(ReportRecords(a, count, $"{label}, batch at command {start}"));
            }
        }

        using (var b = new BatchStepper(HostCapacity))
        {
            LoadCharacters(b, stream);
            for (var k = 0; k < StreamSteps; k++)
            {
                Queue(b, stream.Commands.AsSpan(k, 1));
                var stepped = b.StepQueued(1);
                Assert.True(stepped == 1, $"{hz} Hz, 015's stepper one at a time: command {k} returned {stepped}, not 1");
                fromB.AddRange(ReportRecords(b, 1, $"{hz} Hz, 015's stepper one at a time, command {k}"));
            }
        }

        var runner = StreamRunner.Run(stream.Stream, stream.Collision);
        AssertSameBytes(fromB.ToArray(), fromA.ToArray(), $"{label} against 015's stepper one command per call");
        AssertSameBytes(runner, fromA.ToArray(), $"{label} against StreamRunner.Run");
        Assert.Empty(factory.Created);
    }

    /// <summary>
    /// contracts/vehicle-config.md#where-the-guard-runs (Browser): Given a stepper with the flat world, the 30 Hz
    /// configuration, the placeholder vehicle configuration and a version 2 state loaded, so it has a world to
    /// step, When <c>LoadVehicleConfig</c> is given a vehicle config block that the guard refuses
    /// (<c>field-errors</c>: <c>maxVehicles</c> 0 and <c>gravity</c> NaN; <c>relation-errors</c>:
    /// <c>suspensionTravel</c> 0.40 above its rest length and <c>reverseTopSpeed</c> 25 above the top speed), Then it
    /// returns <c>ConfigInvalid</c> (code 2), the report holds exactly the guard's errors
    /// (<c>VehicleConfigGuard.Check</c> at 30 Hz), one <c>path: message</c> line per error in rule-table then
    /// relation order joined by <c>\n</c>, as <c>LoadConfig</c> reports its own: <c>vehicles.maxVehicles: must be
    /// between 1 and 256</c> and <c>vehicles.gravity: must be finite</c>, or <c>vehicles.suspensionTravel: must be at
    /// most vehicles.suspensionRestLength</c> and <c>vehicles.reverseTopSpeed: must be at most vehicles.topSpeed</c>;
    /// and, like every load call, it discarded the world, so <c>StepQueued(1)</c> returns <c>NotReady</c> (−1).
    /// </summary>
    [Theory]
    [MemberData(nameof(InvalidVehicleConfigs))]
    public void LoadVehicleConfigReturnsConfigInvalidWithOneLinePerError(string caseName)
    {
        const int Hz = 30;
        var invalid = VehicleConfigRuleTableTests.Placeholders();
        string[] expectedLines;
        switch (caseName)
        {
            case "field-errors":
                invalid.MaxVehicles = 0;
                invalid.Gravity = float.NaN;
                expectedLines = ["vehicles.maxVehicles: must be between 1 and 256", "vehicles.gravity: must be finite"];
                break;
            case "relation-errors":
                invalid.SuspensionTravel = 0.40f;
                invalid.ReverseTopSpeed = 25f;
                expectedLines =
                [
                    "vehicles.suspensionTravel: must be at most vehicles.suspensionRestLength",
                    "vehicles.reverseTopSpeed: must be at most vehicles.topSpeed",
                ];
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown row.");
        }

        var guard = VehicleConfigGuard.Check(invalid, Hz).Select(error => $"{error.Path}: {error.Message}").ToArray();
        Assert.Equal(expectedLines, guard);

        var stream = VehicleBatchStream.Create(Hz, FakeVehicleEngine.DefaultIdentity);
        using var stepper = LoadedWithVehicles(stream, new FakeVehicleEngineFactory());

        var result = stepper.LoadVehicleConfig(VehicleConfigBlock.Encode(invalid));

        Assert.True(result == LoadResult.ConfigInvalid, $"{caseName}: LoadVehicleConfig returned {result}, not ConfigInvalid");
        Assert.Equal(2, (int)result);
        AssertReportText(stepper, string.Join('\n', expectedLines), $"{caseName}: LoadVehicleConfig's report");
        Queue(stepper, stream.Commands.AsSpan(0, 1));
        Assert.Equal((int)StepError.NotReady, stepper.StepQueued(1));
    }

    /// <summary>
    /// <c>LoadVehicleConfig</c>'s other results (contracts/wasm-api.md, the vehicle guard; tasks.md T134): Given a stepper
    /// with no engine factory, and one with a factory but no configuration loaded (the guard needs its step rate), When
    /// each is given the placeholder vehicle config block, Then each returns <c>NotReady</c> with a report text of length 0;
    /// Given a loaded stepper, When it is given a block of 1 byte, Then it returns <c>FormatRefused</c> (code 1) with the
    /// decode error as its report, exactly <c>vehicleconfig count at offset 1: 2 bytes expected, got 1</c>, and its world
    /// is discarded (<c>StepQueued(1)</c> returns <c>NotReady</c>); and a stepper disposed twice is disposed once, then
    /// refuses with <see cref="ObjectDisposedException"/>.
    /// </summary>
    [Fact]
    public void LoadVehicleConfigIsNotReadyOrFormatRefusedAndADisposedStepperRefuses()
    {
        const int Hz = 30;
        var stream = VehicleBatchStream.Create(Hz, FakeVehicleEngine.DefaultIdentity);
        using (var withoutEngines = new BatchStepper(HostCapacity))
        {
            AssertOk(withoutEngines.LoadConfig(stream.ConfigBlock), "LoadConfig without an engine factory");
            Assert.Equal(LoadResult.NotReady, withoutEngines.LoadVehicleConfig(stream.VehicleConfigBlock));
            AssertReportText(withoutEngines, string.Empty, "LoadVehicleConfig without an engine factory");
        }

        using (var withoutConfig = new BatchStepper(HostCapacity, new FakeVehicleEngineFactory()))
        {
            Assert.Equal(LoadResult.NotReady, withoutConfig.LoadVehicleConfig(stream.VehicleConfigBlock));
            AssertReportText(withoutConfig, string.Empty, "LoadVehicleConfig before LoadConfig");
        }

        var stepper = LoadedWithVehicles(stream, new FakeVehicleEngineFactory());
        var result = stepper.LoadVehicleConfig(stream.VehicleConfigBlock.AsSpan(0, 1));
        Assert.Equal(LoadResult.FormatRefused, result);
        Assert.Equal(1, (int)result);
        AssertReportText(stepper, "vehicleconfig count at offset 1: 2 bytes expected, got 1", "LoadVehicleConfig of a 1-byte block");
        Queue(stepper, stream.Commands.AsSpan(0, 1));
        Assert.Equal((int)StepError.NotReady, stepper.StepQueued(1));

        stepper.Dispose();
        stepper.Dispose();
        Assert.Throws<ObjectDisposedException>(() => stepper.LoadVehicleConfig(stream.VehicleConfigBlock));
    }

    /// <summary>
    /// A stepper of capacity 32 with <paramref name="factory"/>, loaded with the vehicle stream's collision file,
    /// its config block, its vehicle config block and its version 2 initial state and salt, each returning <c>Ok</c>.
    /// </summary>
    private static BatchStepper LoadedWithVehicles(VehicleBatchStream stream, IVehicleEngineFactory factory)
    {
        var stepper = new BatchStepper(HostCapacity, factory);
        try
        {
            AssertOk(stepper.LoadCollision(stream.Collision), "LoadCollision of the flat world");
            AssertOk(stepper.LoadConfig(stream.ConfigBlock), "LoadConfig of the stream's config block");
            AssertOk(stepper.LoadVehicleConfig(stream.VehicleConfigBlock), "LoadVehicleConfig of the stream's vehicle config block");
            AssertOk(stepper.Reset(stream.InitialState, stream.MatchSalt), "Reset to the stream's version 2 initial state");
            return stepper;
        }
        catch
        {
            stepper.Dispose();
            throw;
        }
    }

    /// <summary>Loads 015's batchable stream into <paramref name="stepper"/>: the collision file, the config block, the initial state and salt.</summary>
    private static void LoadCharacters(BatchStepper stepper, CharacterBatchStream stream)
    {
        AssertOk(stepper.LoadCollision(stream.Collision), "LoadCollision of the test world");
        AssertOk(stepper.LoadConfig(stream.ConfigBlock), "LoadConfig of the stream's config block");
        AssertOk(stepper.Reset(stream.InitialState, stream.MatchSalt), "Reset to the stream's initial state");
    }

    /// <summary>The engine factory of a row: a <see cref="FakeVehicleEngineFactory"/>, or the fixture engine's server factory from the engine catalog.</summary>
    private static IVehicleEngineFactory EngineFactory(string engine) => engine switch
    {
        Fake => new FakeVehicleEngineFactory(recordCalls: false),
        Fixture => EngineCatalog.Create(EngineCatalog.Fixture, RepoPaths.Root),
        _ => throw new ArgumentOutOfRangeException(nameof(engine), engine, "Unknown engine row."),
    };

    /// <summary>Encodes <paramref name="commands"/> with <see cref="InputCodec.TryEncode"/> into the command buffer from its start, 17 bytes each.</summary>
    private static void Queue(BatchStepper stepper, ReadOnlySpan<InputCommand> commands)
    {
        var buffer = stepper.CommandSegment.AsSpan();
        Assert.True(buffer.Length >= commands.Length * CommandSize, $"{commands.Length} commands do not fit the {buffer.Length}-byte command buffer");
        for (var i = 0; i < commands.Length; i++)
        {
            Assert.True(InputCodec.TryEncode(commands[i], buffer.Slice(i * CommandSize, CommandSize)), $"command {i} did not encode");
        }
    }

    /// <summary>
    /// The report's records after a <c>StepQueued</c> that returned <paramref name="count"/>: the header's count
    /// must be <paramref name="count"/>, and the bytes are [8, 8 + L).
    /// </summary>
    private static byte[] ReportRecords(BatchStepper stepper, int count, string what)
    {
        var report = stepper.ReportSegment.AsSpan();
        var recordCount = BinaryPrimitives.ReadUInt32LittleEndian(report);
        var length = BinaryPrimitives.ReadUInt32LittleEndian(report[4..]);
        Assert.True(recordCount == (uint)count, $"{what}: the header's record count is {recordCount}, not {count}");
        Assert.True(ReportHeaderLength + (long)length <= report.Length, $"{what}: the records length {length} runs past the {report.Length}-byte report");
        return report.Slice(ReportHeaderLength, (int)length).ToArray();
    }

    /// <summary>Every layout 2 record in <paramref name="records"/>, which must fill the bytes exactly.</summary>
    private static List<(uint Step, byte[] State)> Layout2Records(byte[] records, string what)
    {
        var list = new List<(uint, byte[])>();
        var offset = 0;
        while (offset < records.Length)
        {
            var whole = StepRecord.TryRead(records.AsSpan(offset), Layout2, out var step, out var state, out _, out _, out var length);
            Assert.True(whole, $"{what}: the bytes at {offset} are not a whole layout 2 record");
            Assert.True(length == Layout2Overhead + state.Length, $"{what}: the record at {offset} is {length} bytes for a {state.Length}-byte state");
            list.Add((step, state.ToArray()));
            offset += length;
        }

        return list;
    }

    /// <summary><c>vehicles[index].lastSequence</c> of a version 2 state whose version 1 part is <paramref name="v1PartLength"/> bytes.</summary>
    private static uint VehicleLastSequence(byte[] state, int v1PartLength, int index) =>
        BinaryPrimitives.ReadUInt32LittleEndian(state.AsSpan(v1PartLength + 2 + (VehicleLength * index) + VehicleLastSequenceOffset));

    private static void AssertOk(LoadResult actual, string what) =>
        Assert.True(actual == LoadResult.Ok, $"{what} returned {actual}, not Ok");

    /// <summary>Asserts the report after a load call holds <paramref name="expected"/>: its UTF-8 byte length at 0 and its text at 4.</summary>
    private static void AssertReportText(BatchStepper stepper, string expected, string what)
    {
        var report = stepper.ReportSegment.AsSpan();
        var length = BinaryPrimitives.ReadUInt32LittleEndian(report);
        var expectedLength = Encoding.UTF8.GetByteCount(expected);
        Assert.True(length == (uint)expectedLength, $"{what}: the report's text length is {length}, not {expectedLength}");
        Assert.Equal(expected, Encoding.UTF8.GetString(report.Slice(4, expectedLength)));
    }

    /// <summary>Asserts two byte arrays are equal, naming the first byte that differs.</summary>
    private static void AssertSameBytes(byte[] expected, byte[] actual, string what)
    {
        Assert.True(expected.Length > 0, $"{what}: no expected bytes");
        var common = System.Math.Min(expected.Length, actual.Length);
        var first = expected.AsSpan(0, common).CommonPrefixLength(actual.AsSpan(0, common));
        Assert.True(
            expected.Length == actual.Length && first == common,
            $"{what}: {expected.Length} and {actual.Length} bytes, first difference at byte {first}");
    }

    /// <summary>
    /// Command k of a batchable stream: sequence k + 1, client step k + 1, the row's buttons, yaw and pitch 0, slot
    /// 0; every 16th (k % 16 == 15) is invalid, cycling a repeated sequence (k, the previous command's), the reserved
    /// button <c>0x0200</c>, pitch 16385 and slot 2 (the placeholder <c>input.weaponSlots</c> is 2).
    /// </summary>
    private static InputCommand Command(int k, Buttons buttons, out bool valid)
    {
        var sequence = (uint)k + 1u;
        short pitch = 0;
        byte slot = 0;
        valid = k % 16 != 15;
        if (!valid)
        {
            switch ((k / 16) % 4)
            {
                case 0:
                    sequence = (uint)k;
                    break;
                case 1:
                    buttons |= (Buttons)0x0200;
                    break;
                case 2:
                    pitch = 16385;
                    break;
                default:
                    slot = 2;
                    break;
            }
        }

        return new InputCommand(sequence, (uint)k + 1u, buttons, 0, pitch, slot);
    }

    /// <summary>
    /// A vehicle stream whose every step carries exactly one command, for vehicle index 0, and no character
    /// command (contracts/vehicles-cli.md#manifest-version-2, <c>batch</c>): on <see cref="VehicleWorlds.Flat"/>,
    /// <c>TestConfigs.At(hz)</c> and the placeholder vehicle configuration, one character standing at
    /// (−40, 0, 40) and the vehicles of <see cref="Spawns"/> upright and at rest at the spawn compression, every
    /// wheel in contact, step 0; 96 steps whose commands cycle <c>Forward</c> four times, <c>Forward | Left</c>,
    /// <c>Forward | Right</c>, <c>Back</c> and no button, every 16th invalid (<see cref="Command"/>), encoded with
    /// <see cref="RecordedStream"/> under <c>identity</c> with expected hashes 0 (the runner does not check them).
    /// Its config block, vehicle config block and initial state are cut from the encoded stream at the version 2
    /// header's offsets, as <c>agreement prepare</c> writes a batchable stream's batch inputs.
    /// </summary>
    private sealed record VehicleBatchStream(
        byte[] Stream,
        byte[] Collision,
        byte[] ConfigBlock,
        byte[] VehicleConfigBlock,
        byte[] InitialState,
        ulong MatchSalt,
        InputCommand[] Commands,
        uint LastValidSequence)
    {
        private const int MatchSaltOffsetV2 = 76;

        private static readonly Buttons[] Pattern =
        [
            Buttons.Forward, Buttons.Forward, Buttons.Forward, Buttons.Forward,
            Buttons.Forward | Buttons.Left, Buttons.Forward | Buttons.Right, Buttons.Back, 0,
        ];

        /// <summary>Step S₀ + k + 1 = k + 1, the step command k runs as.</summary>
        public uint StepNumber(int k) => (uint)k + 1u;

        public static VehicleBatchStream Create(int hz, EngineIdentity identity)
        {
            var world = VehicleWorlds.Flat().World;
            var vehicles = VehicleConfigRuleTableTests.Placeholders();
            var commands = new InputCommand[StreamSteps];
            var steps = new RecordedStep[StreamSteps];
            var lastValid = 0u;
            for (var k = 0; k < StreamSteps; k++)
            {
                commands[k] = Command(k, Pattern[k % Pattern.Length], out var valid);
                if (valid)
                {
                    lastValid = commands[k].Sequence;
                }

                steps[k] = new RecordedStep((uint)k + 1u, [], [new RecordedVehicleCommand(0, commands[k])], 0UL, 0UL);
            }

            var encoded = new RecordedStream(
                SimCoreVersion.RulesRevision,
                SimCoreVersion.VehicleRulesRevision,
                identity,
                hz,
                seed: 0,
                Salt,
                world.Checksum,
                TestConfigs.At(hz),
                vehicles,
                InitialStateAt(vehicles, hz),
                steps).Encode();

            var configLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(ConfigLengthOffsetV2));
            var vehicleConfigLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(VehicleConfigLengthOffsetV2));
            var initialStateLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(InitialStateLengthOffsetV2));
            return new VehicleBatchStream(
                encoded,
                CollisionFile.Encode(world.Data),
                encoded.AsSpan(HeaderLengthV2, configLength).ToArray(),
                encoded.AsSpan(HeaderLengthV2 + configLength, vehicleConfigLength).ToArray(),
                encoded.AsSpan(HeaderLengthV2 + configLength + vehicleConfigLength, initialStateLength).ToArray(),
                BinaryPrimitives.ReadUInt64LittleEndian(encoded.AsSpan(MatchSaltOffsetV2)),
                commands,
                lastValid);
        }

        /// <summary>
        /// Canonical state version 2 at step 0 (contracts/vehicle-formats.md#layout): the character's version 1
        /// part, then <see cref="Spawns"/>' vehicle records, upright (orientation (0, 0, 0, 1)) at rest with the
        /// centre of mass at the resting height over the flat ground, every wheel at the spawn compression and in
        /// contact, then the two vehicle event counts, 0.
        /// </summary>
        private static byte[] InitialStateAt(VehicleConfig vehicles, int hz)
        {
            var compression = CompiledVehicleConfig.Create(vehicles, hz).SpawnCompression;
            var height = VehicleWorlds.RestingCentreHeight(0f, vehicles.Wheels![0]!.Attach!.Y, vehicles.SuspensionRestLength, vehicles.WheelRadius, compression);
            var version1 = TestStates.Build(0, [TestStates.StandingCharacter(CharacterId, CharacterX, CharacterZ)]);
            var bytes = new byte[version1.Length + 2 + (VehicleLength * Spawns.Length) + 2 + 2];
            version1.CopyTo(bytes, 0);
            var span = bytes.AsSpan(version1.Length);
            BinaryPrimitives.WriteUInt16LittleEndian(span, (ushort)Spawns.Length);
            for (var v = 0; v < Spawns.Length; v++)
            {
                var record = span.Slice(2 + (VehicleLength * v), VehicleLength);
                BinaryPrimitives.WriteUInt32LittleEndian(record, Spawns[v].Id);
                BinaryPrimitives.WriteSingleLittleEndian(record[4..], Spawns[v].X);
                BinaryPrimitives.WriteSingleLittleEndian(record[8..], height);
                BinaryPrimitives.WriteSingleLittleEndian(record[12..], Spawns[v].Z);
                BinaryPrimitives.WriteSingleLittleEndian(record[OrientationWOffset..], 1f);
                for (var w = 0; w < WheelCount; w++)
                {
                    var wheel = record.Slice(WheelsOffset + (WheelLength * w), WheelLength);
                    BinaryPrimitives.WriteSingleLittleEndian(wheel[8..], compression);
                    wheel[12] = 1;
                }
            }

            return bytes;
        }
    }

    /// <summary>
    /// 015's batchable stream (<c>BatchStepperTests</c>): one character at the test world's <c>FlatRunStart</c> (yaw
    /// 0, at rest with the placeholder weapons, step 0), <c>TestConfigs.At(hz)</c>, the committed
    /// <c>simcore/content/test-world.mmcd</c>, and 96 steps, each one command for character index 0 with buttons
    /// <c>(k × 37) % 512</c>, yaw <c>(ushort)(k × 2731)</c>, pitch <c>((k × 1543) % 32769) − 16384</c> and slot
    /// <c>k % 2</c>; every 16th invalid as <see cref="Command"/> makes it.
    /// </summary>
    private sealed record CharacterBatchStream(byte[] Stream, byte[] Collision, byte[] ConfigBlock, byte[] InitialState, ulong MatchSalt, InputCommand[] Commands)
    {
        private const int StreamHeaderLength = 64;
        private const int MatchSaltOffset = 28;
        private const int ConfigLengthOffset = 44;
        private const int InitialStateLengthOffset = 48;

        public static CharacterBatchStream Create(int hz)
        {
            var collision = RepoPaths.ReadAllBytes("simcore", "content", "test-world.mmcd");
            var world = CollisionFile.Decode(collision);
            var start = TestWorldGenerator.Features.FlatRunStart;
            var initialState = TestStates.Build(
                0,
                [TestStates.StandingCharacter(1, start.X, start.Z) with { Position = (start.X, start.Y, start.Z) }]);

            var commands = new InputCommand[StreamSteps];
            var steps = new RecordedStep[StreamSteps];
            for (var k = 0; k < StreamSteps; k++)
            {
                var command = Command(k, (Buttons)((k * 37) % 512), out _);
                commands[k] = command with
                {
                    AimYaw = unchecked((ushort)(k * 2731)),
                    AimPitch = command.AimPitch == 16385 ? command.AimPitch : (short)(((k * 1543) % 32769) - 16384),
                    WeaponSlot = command.WeaponSlot == 2 ? command.WeaponSlot : (byte)(k % 2),
                };
                steps[k] = new RecordedStep((uint)k + 1u, [new RecordedCommand(0, commands[k])], 0UL);
            }

            var encoded = new RecordedStream(
                SimCoreVersion.RulesRevision,
                hz,
                seed: 0,
                matchSalt: Salt,
                collisionChecksum: world.Checksum,
                TestConfigs.At(hz),
                initialState,
                steps).Encode();

            var configLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(ConfigLengthOffset));
            var initialStateLength = (int)BinaryPrimitives.ReadUInt32LittleEndian(encoded.AsSpan(InitialStateLengthOffset));
            return new CharacterBatchStream(
                encoded,
                collision,
                encoded.AsSpan(StreamHeaderLength, configLength).ToArray(),
                encoded.AsSpan(StreamHeaderLength + configLength, initialStateLength).ToArray(),
                BinaryPrimitives.ReadUInt64LittleEndian(encoded.AsSpan(MatchSaltOffset)),
                commands);
        }
    }

    /// <summary>
    /// A factory that wraps each engine <c>inner</c> creates in a <see cref="DisposalCountingEngine"/>, so a test can
    /// assert the stepper disposed every engine it created exactly once; the wrapped engine's results are unchanged.
    /// </summary>
    private sealed class DisposalCountingFactory(IVehicleEngineFactory inner) : IVehicleEngineFactory
    {
        private readonly List<DisposalCountingEngine> _created = [];

        public EngineIdentity Identity => inner.Identity;

        /// <summary>Every engine <see cref="Create"/> made, in order.</summary>
        public IReadOnlyList<DisposalCountingEngine> Created => _created;

        public IVehicleEngine Create()
        {
            var engine = new DisposalCountingEngine(inner.Create());
            _created.Add(engine);
            return engine;
        }
    }

    /// <summary>An engine that passes every call to <c>inner</c> and counts its <see cref="Dispose"/> calls, disposing <c>inner</c> on the first.</summary>
    private sealed class DisposalCountingEngine(IVehicleEngine inner) : IVehicleEngine
    {
        public int DisposeCount { get; private set; }

        public EngineIdentity Identity => inner.Identity;

        public EngineResult Load(ReadOnlySpan<StaticTriangle> triangles, CompiledVehicleConfig config) => inner.Load(triangles, config);

        public EngineResult Begin(ReadOnlySpan<uint> vehicleIds) => inner.Begin(vehicleIds);

        public EngineResult Step(ReadOnlySpan<VehicleBody> bodiesIn, Span<VehicleBody> bodiesOut, float substepLength) =>
            inner.Step(bodiesIn, bodiesOut, substepLength);

        public void Dispose()
        {
            DisposeCount++;
            if (DisposeCount == 1)
            {
                inner.Dispose();
            }
        }
    }
}
