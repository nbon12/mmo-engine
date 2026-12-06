using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Server.Golden;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Tests.Vehicles.Config;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Tests.Formats;

/// <summary>
/// The version 2 golden fixtures' valid cases (US7 scenario 1, FR-016,
/// specs/016-vehicle-physics-selection/contracts/vehicle-formats.md#golden-fixtures, "New valid cases"):
/// each committed <c>simcore/golden/stream/v2-*.bin</c> decodes, re-encodes to identical bytes, and holds
/// exactly the values its <c>.json</c> records, and <c>GoldenJson</c>'s encoding of that JSON is the same
/// bytes.
/// </summary>
/// <remarks>
/// <para>
/// The JSON is read here with <see cref="JsonDocument"/>, never with <c>GoldenJson</c>, except for the one
/// check that its encoding is the committed <c>.bin</c>, so a case authored with the wrong values cannot
/// agree with a parser that is wrong the same way. The contract's pins (for <c>v2-one-vehicle</c>: engine
/// Fixture, release <c>fixture-1</c>, fingerprint <c>0123456789abcdef</c>, vehicle rules revision 1, 30 Hz,
/// 0 characters, vehicle 1 at (64.0, 0.85, 28.0) at the spawn compression 0.109, <c>tiny-world</c>'s
/// checksum, expected hashes 1 and 2 and version 1 part hashes 3 and 4) are held here as literals and read
/// from the decoded stream and its state bytes, laid out as contracts/vehicle-formats.md#canonical-state-version-2
/// gives them.
/// </para>
/// <para>
/// <c>v2-rejected-vehicle-command</c> names <c>tiny-world</c>, whose playable area its vehicle lies
/// outside, so the case itself is never opened (contracts/vehicle-formats.md#golden-fixtures, "JSON"). Its
/// decoded command is stepped instead through a <see cref="SimWorld"/> on <see cref="VehicleWorlds.Flat"/>
/// with the case's own configuration and vehicle configuration, the case's vehicles moved onto that ground.
/// Every fixture is opened read-only.
/// </para>
/// </remarks>
public sealed class VehicleGoldenFixtureTests
{
    private const string StreamFormat = "stream";

    /// <summary>The recorded stream version 2 header's length and the offsets of the fields read here (contracts/vehicle-formats.md#header-116-bytes).</summary>
    private const int HeaderLengthV2 = 116;
    private const int VersionOffset = 4;
    private const int HeaderLengthOffset = 6;
    private const int ConfigLengthOffset = 92;
    private const int VehicleConfigLengthOffset = 96;
    private const int InitialStateLengthOffset = 100;
    private const int StepsLengthOffset = 104;
    private const int FileLengthOffset = 108;
    private const int TrailerLength = 8;

    /// <summary><c>tiny-world</c>'s trailer: the collision data every version 2 case names.</summary>
    private const ulong TinyWorldChecksum = 0x9224e3fa3b3fca9cUL;

    /// <summary>The golden cases' engine identity: the fixture, release <c>fixture-1</c>, fingerprint <c>0123456789abcdef</c>.</summary>
    private const string FixtureRelease = "fixture-1";
    private const ulong FixtureFingerprint = 0x0123456789abcdefUL;

    /// <summary>The buttons of <c>v2-rejected-vehicle-command</c>'s command: the seven reserved bits, 9 to 15.</summary>
    private const ushort ReservedButtons = 0xFE00;

    /// <summary>The spawn compression the contract pins, 0.109 m: the placeholders' <c>m·g / (4k)</c>.</summary>
    private const float SpawnCompression = 0.109f;

    /// <summary>The version 1 part's header, character record and event lists (specs/015-shared-simulation-core/contracts/state-serialization.md#layout).</summary>
    private const int V1HeaderLength = 12;
    private const int CharacterBaseLength = 52;
    private const int WeaponLength = 30;
    private const int WeaponCountOffset = 51;
    private const int ProjectileLength = 49;

    /// <summary>The vehicle record (contracts/vehicle-formats.md#vehicle-record-112-bytes).</summary>
    private const int VehicleRecordLength = 112;
    private const int PositionOffset = 4;
    private const int OrientationOffset = 16;
    private const int LinearVelocityOffset = 32;
    private const int WheelsOffset = 56;
    private const int WheelLength = 13;
    private const int WheelCount = 4;
    private const int CompressionOffset = 8;
    private const int ContactOffset = 12;
    private const int LastSequenceOffset = 108;

    /// <summary>The six version 1 event lists' record lengths, in layout order: shots, hits, expiries, input rejections, fire blocks, movement outcomes.</summary>
    private static readonly int[] V1EventRecordLengths = [25, 26, 5, 5, 5, 5];

    /// <summary>The JSON's engine names (contracts/vehicle-formats.md#golden-fixtures, "JSON").</summary>
    private static readonly Dictionary<EngineCode, string> EngineNames = new()
    {
        [EngineCode.Bepu] = "bepu",
        [EngineCode.Jolt] = "jolt",
        [EngineCode.Rapier] = "rapier",
        [EngineCode.Fixture] = "fixture",
    };

    /// <summary>
    /// The rows of <see cref="EachValidV2CaseRoundTripsToIdenticalBytes"/> are the contract's: the committed valid
    /// version 2 fixtures (<see cref="GoldenFixtures.Version2ValidCaseNames"/>) are exactly the four valid cases
    /// that open the table's literals (<see cref="GoldenFixtures.Version2StreamCaseNames"/>).
    /// </summary>
    [Fact]
    public void EveryValidVersion2FixtureIsAContractCase()
    {
        string[] contract = ["v2-one-vehicle", "v2-characters-and-vehicles", "v2-rejected-vehicle-command", "v2-seeded"];
        Assert.Equal(contract, GoldenFixtures.Version2StreamCaseNames.Take(contract.Length));
        Assert.Equal(
            contract.Order(StringComparer.Ordinal),
            GoldenFixtures.Version2ValidCaseNames.Select(row => row.Data).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// US7 scenario 1: Given each new valid golden fixture (<c>v2-one-vehicle</c>,
    /// <c>v2-characters-and-vehicles</c>, <c>v2-rejected-vehicle-command</c>, <c>v2-seeded</c>), a version 2
    /// stream case, When its committed <c>.bin</c> is decoded and re-encoded, Then the bytes are identical,
    /// <c>GoldenJson</c>'s encoding of its <c>.json</c> is the same bytes, and every decoded value equals
    /// the JSON's: the header and engine members, the config and vehicle config entries (with each vehicle
    /// entry's path its field's), the initial state, every step's character and vehicle commands, expected
    /// hash and version 1 part hash, the block lengths and the checksum. Each case also holds what the
    /// contract pins for it; <c>v2-rejected-vehicle-command</c>'s command with buttons <c>0xFE00</c>
    /// decodes, and stepped through a world, is rejected. The rows are the committed valid version 2 fixtures,
    /// classified from their own JSON (<see cref="GoldenFixtures.Version2ValidCaseNames"/>), so a valid case
    /// committed to <c>stream/</c> reaches this Theory; <see cref="EveryValidVersion2FixtureIsAContractCase"/>
    /// holds them equal to the contract's four.
    /// </summary>
    [Theory]
    [MemberData(nameof(GoldenFixtures.Version2ValidCaseNames), MemberType = typeof(GoldenFixtures))]
    public void EachValidV2CaseRoundTripsToIdenticalBytes(string caseName)
    {
        var label = $"{StreamFormat}/{caseName}";
        var bin = GoldenFixtures.ReadBin(StreamFormat, caseName);
        using var json = GoldenFixtures.ReadJson(StreamFormat, caseName);
        var root = json.RootElement;

        // Given: a valid version 2 stream case, whose bytes say version 2 with the 116-byte header.
        AssertField(label, "format", Text(root, "format", label), StreamFormat);
        AssertField(label, "formatVersion", Integer(root, "formatVersion", label, 0, ushort.MaxValue), (long)RecordedStream.FormatVersion);
        AssertField(label, "case", Text(root, "case", label), caseName);
        AssertField(label, "kind", Text(root, "kind", label), "valid");
        Assert.True(bin.Length > HeaderLengthV2 + TrailerLength, $"{label}.bin: {bin.Length} bytes, shorter than a version 2 header and trailer");
        AssertField(label, "version (offset 4)", (ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(bin.AsSpan(VersionOffset)));
        AssertField(label, "headerLength (offset 6)", (ushort)HeaderLengthV2, BinaryPrimitives.ReadUInt16LittleEndian(bin.AsSpan(HeaderLengthOffset)));

        // When: decoded, then re-encoded.
        var stream = RecordedStream.Decode(bin);
        var reencoded = stream.Encode();

        // Then: the bytes are identical, and the JSON encodes to them too.
        AssertBytes($"{label}: the re-encoding of the decoded stream", bin, reencoded);
        var parsed = Assert.IsType<StreamValidCase>(GoldenJson.Parse(StreamFormat, caseName + ".json", GoldenFixtures.ReadJsonBytes(StreamFormat, caseName)));
        Assert.Equal(2, parsed.FormatVersion);
        Assert.Equal(caseName, parsed.Case);
        AssertBytes($"{label}: GoldenJson's encoding of its .json", bin, parsed.EncodeBin());

        // Then: every decoded value is the JSON's.
        AssertDecodedValuesEqualTheJson(label, root, stream, bin);

        // Then: what every version 2 case carries: version 2, today's revisions and tiny-world's checksum.
        Assert.Equal(RecordedStream.FormatVersion, stream.Version);
        Assert.Equal(SimCoreVersion.RulesRevision, stream.RulesRevision);
        Assert.Equal(SimCoreVersion.VehicleRulesRevision, stream.VehicleRulesRevision);
        Assert.Equal(TinyWorldChecksum, stream.CollisionChecksum);

        switch (caseName)
        {
            case "v2-one-vehicle":
                AssertOneVehiclePins(label, stream, bin);
                break;

            case "v2-characters-and-vehicles":
                AssertCharactersAndVehiclesPins(label, stream);
                break;

            case "v2-rejected-vehicle-command":
                AssertTheReservedButtonsAreRejected(label, stream);
                break;

            case "v2-seeded":
                Assert.Equal(7UL, stream.Seed);
                Assert.True((stream.MatchSalt & 0x8000000000000000UL) != 0, $"{label}: matchSalt {X16(stream.MatchSalt)} does not have its top bit set");
                break;

            default:
                Assert.Fail($"{label} is not one of the contract's four valid version 2 cases");
                break;
        }
    }

    /// <summary>
    /// Every value of the decoded <paramref name="stream"/> equals the one <paramref name="root"/> records,
    /// read with <see cref="JsonDocument"/>: the header and engine members, both config blocks' entries, the
    /// initial state, the steps, and the lengths and checksum, which are compared with the header fields
    /// and trailer of <paramref name="bin"/>.
    /// </summary>
    private static void AssertDecodedValuesEqualTheJson(string label, JsonElement root, RecordedStream stream, byte[] bin)
    {
        AssertField(label, "rulesRevision", (uint)Integer(root, "rulesRevision", label, 0, uint.MaxValue), stream.RulesRevision);
        AssertField(label, "vehicleRulesRevision", (uint)Integer(root, "vehicleRulesRevision", label, 0, uint.MaxValue), stream.VehicleRulesRevision);
        Assert.True(EngineNames.TryGetValue(stream.Engine.Engine, out var engineName), $"{label}: the decoded engine {stream.Engine.Engine} has no JSON name");
        AssertField(label, "engine", Text(root, "engine", label), engineName);
        AssertField(label, "release", Text(root, "release", label), stream.Engine.Release);
        AssertField(label, "engineFingerprint", Text(root, "engineFingerprint", label), X16(stream.Engine.Fingerprint));
        AssertField(label, "stepHz", Integer(root, "stepHz", label, 0, ushort.MaxValue), (long)stream.StepHz);
        AssertField(label, "characterCount", Integer(root, "characterCount", label, 0, ushort.MaxValue), (long)stream.CharacterCount);
        AssertField(label, "vehicleCount", Integer(root, "vehicleCount", label, 0, ushort.MaxValue), (long)stream.VehicleCount);
        AssertField(label, "stepCount", Integer(root, "stepCount", label, 0, uint.MaxValue), (long)stream.Steps.Count);
        AssertField(label, "seed", Text(root, "seed", label), X16(stream.Seed));
        AssertField(label, "matchSalt", Text(root, "matchSalt", label), X16(stream.MatchSalt));
        AssertField(label, "collisionChecksum", Text(root, "collisionChecksum", label), X16(stream.CollisionChecksum));

        // The config entries, re-read from the decoded configuration through its block.
        var configBlock = ConfigBlock.Encode(stream.Config);
        AssertEntries(label, "config", ArrayOf(root, "config", label), configBlock, checkPath: null);

        // The vehicle config entries, re-read from the decoded vehicle configuration, each path its field's.
        var vehicleConfig = stream.VehicleConfig;
        Assert.NotNull(vehicleConfig);
        var vehicleBlock = VehicleConfigBlock.Encode(vehicleConfig);
        AssertEntries(label, "vehicleConfig", ArrayOf(root, "vehicleConfig", label), vehicleBlock, checkPath: VehiclePath);

        var state = Convert.FromHexString(Text(root, "initialStateHex", label));
        AssertBytes($"{label}: initialStateHex against the decoded initial state", state, stream.InitialState.ToArray());

        var steps = ArrayOf(root, "steps", label);
        AssertField(label, "steps.length", steps.GetArrayLength(), stream.Steps.Count);
        for (var i = 0; i < stream.Steps.Count; i++)
        {
            var step = stream.Steps[i];
            var where = $"{label} steps[{i}]";
            AssertField(label, $"steps[{i}].step", (uint)Integer(steps[i], "step", where, 0, uint.MaxValue), step.Step);
            AssertField(label, $"steps[{i}].expectedHash", Text(steps[i], "expectedHash", where), X16(step.ExpectedHash));
            AssertField(label, $"steps[{i}].expectedV1PartHash", Text(steps[i], "expectedV1PartHash", where), X16(step.ExpectedV1PartHash));

            var commands = ArrayOf(steps[i], "commands", where);
            AssertField(label, $"steps[{i}].commands.length", commands.GetArrayLength(), step.Commands.Length);
            for (var c = 0; c < step.Commands.Length; c++)
            {
                var name = $"steps[{i}].commands[{c}]";
                AssertField(label, name + ".characterIndex", Integer(commands[c], "characterIndex", $"{label} {name}", 0, byte.MaxValue), (long)step.Commands[c].CharacterIndex);
                AssertCommand(label, name, commands[c], step.Commands[c].Command);
            }

            var vehicleCommands = ArrayOf(steps[i], "vehicleCommands", where);
            AssertField(label, $"steps[{i}].vehicleCommands.length", vehicleCommands.GetArrayLength(), step.VehicleCommands.Length);
            for (var v = 0; v < step.VehicleCommands.Length; v++)
            {
                var name = $"steps[{i}].vehicleCommands[{v}]";
                AssertField(label, name + ".vehicleIndex", Integer(vehicleCommands[v], "vehicleIndex", $"{label} {name}", 0, ushort.MaxValue), (long)step.VehicleCommands[v].VehicleIndex);
                AssertCommand(label, name, vehicleCommands[v], step.VehicleCommands[v].Command);
            }
        }

        // The lengths and the checksum, against the header fields and the trailer.
        AssertField(label, "configLength", Integer(root, "configLength", label, 0, uint.MaxValue), (long)BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(ConfigLengthOffset)));
        AssertField(label, "configLength (the decoded config's block)", Integer(root, "configLength", label, 0, uint.MaxValue), (long)configBlock.Length);
        AssertField(label, "vehicleConfigLength", Integer(root, "vehicleConfigLength", label, 0, uint.MaxValue), (long)BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(VehicleConfigLengthOffset)));
        AssertField(label, "vehicleConfigLength (the decoded vehicle config's block)", Integer(root, "vehicleConfigLength", label, 0, uint.MaxValue), (long)vehicleBlock.Length);
        AssertField(label, "initialStateLength", Integer(root, "initialStateLength", label, 0, uint.MaxValue), (long)BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(InitialStateLengthOffset)));
        AssertField(label, "initialStateLength (the decoded initial state)", Integer(root, "initialStateLength", label, 0, uint.MaxValue), (long)stream.InitialState.Length);
        AssertField(label, "stepsLength", Integer(root, "stepsLength", label, 0, uint.MaxValue), (long)BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(StepsLengthOffset)));
        var fileLength = Integer(root, "fileLength", label, 0, long.MaxValue);
        AssertField(label, "fileLength (the .bin's length)", fileLength, (long)bin.Length);
        AssertField(label, "fileLength (the header field)", (ulong)fileLength, BinaryPrimitives.ReadUInt64LittleEndian(bin.AsSpan(FileLengthOffset)));
        AssertField(label, "checksum", Text(root, "checksum", label), X16(BinaryPrimitives.ReadUInt64LittleEndian(bin.AsSpan(bin.Length - TrailerLength))));
    }

    /// <summary>
    /// <c>v2-one-vehicle</c>, the base of the version 2 refusals: engine Fixture, release <c>fixture-1</c>,
    /// fingerprint <c>0123456789abcdef</c>, vehicle rules revision 1, 30 Hz, 0 characters and 1 vehicle (ID 1
    /// at (64.0, 0.85, 28.0), identity orientation, at rest, the spawn compression 0.109 (the placeholders'
    /// <see cref="CompiledVehicleConfig.SpawnCompression"/>) and contact 1 on every wheel), the placeholder
    /// vehicle configuration, 2 steps (step 1 with <c>Forward</c> for vehicle index 0, step 2 with none),
    /// expected hashes 1 and 2 and version 1 part hashes 3 and 4. Its lengths follow from the layout: the
    /// placeholder config block (698 bytes) and vehicle config block (2 + 6 × 38 = 230), a state of the 24-byte
    /// empty version 1 part and 2 + 112 + 2 + 2 vehicle bytes (142), steps of 23 + 19 and 23 bytes (65), and
    /// 116 + 698 + 230 + 142 + 65 + 8 = 1259 bytes in all.
    /// </summary>
    private static void AssertOneVehiclePins(string label, RecordedStream stream, byte[] bin)
    {
        Assert.Equal(new EngineIdentity(EngineCode.Fixture, FixtureRelease, FixtureFingerprint), stream.Engine);
        Assert.Equal(1u, stream.VehicleRulesRevision);
        Assert.Equal(30, stream.StepHz);
        Assert.Equal(0, stream.CharacterCount);
        Assert.Equal(1, stream.VehicleCount);

        var placeholders = VehicleConfigRuleTableTests.Placeholders();
        AssertBytes($"{label}: the vehicle config block against the placeholders'", VehicleConfigBlock.Encode(placeholders), VehicleConfigBlock.Encode(stream.VehicleConfig!));
        var spawnCompression = CompiledVehicleConfig.Create(placeholders, stream.StepHz).SpawnCompression;
        Assert.True(
            BitConverter.SingleToUInt32Bits(spawnCompression) == BitConverter.SingleToUInt32Bits(SpawnCompression),
            $"{label}: the placeholders' spawn compression is {spawnCompression:R}, not the contract's {SpawnCompression:R}");

        var state = stream.InitialState.Span;
        var p = V1PartLength(state, label);
        Assert.True(p == 24, $"{label}: the initial state's version 1 part is {p} bytes; with 0 characters, 0 projectiles and no events it is 24");
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(state[4..]));
        Assert.True(state.Length == p + 2 + VehicleRecordLength + 4, $"{label}: the initial state is {state.Length} bytes; one vehicle and two empty vehicle event lists after the {p}-byte version 1 part make {p + 2 + VehicleRecordLength + 4}");
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(state[p..]));
        var vehicle = state.Slice(p + 2, VehicleRecordLength);
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(vehicle));
        AssertFloatBits(label, "vehicles[0].position.x", 64f, vehicle[PositionOffset..]);
        AssertFloatBits(label, "vehicles[0].position.y", 0.85f, vehicle[(PositionOffset + 4)..]);
        AssertFloatBits(label, "vehicles[0].position.z", 28f, vehicle[(PositionOffset + 8)..]);
        AssertFloatBits(label, "vehicles[0].orientation.x", 0f, vehicle[OrientationOffset..]);
        AssertFloatBits(label, "vehicles[0].orientation.y", 0f, vehicle[(OrientationOffset + 4)..]);
        AssertFloatBits(label, "vehicles[0].orientation.z", 0f, vehicle[(OrientationOffset + 8)..]);
        AssertFloatBits(label, "vehicles[0].orientation.w", 1f, vehicle[(OrientationOffset + 12)..]);
        for (var f = 0; f < 6; f++)
        {
            AssertFloatBits(label, $"vehicles[0] velocity float {f} (linear x, y, z, then angular x, y, z)", 0f, vehicle[(LinearVelocityOffset + (4 * f))..]);
        }

        for (var w = 0; w < WheelCount; w++)
        {
            var wheel = vehicle.Slice(WheelsOffset + (WheelLength * w), WheelLength);
            AssertFloatBits(label, $"vehicles[0].wheels[{w}].steeringAngle", 0f, wheel);
            AssertFloatBits(label, $"vehicles[0].wheels[{w}].spin", 0f, wheel[4..]);
            AssertFloatBits(label, $"vehicles[0].wheels[{w}].compression", SpawnCompression, wheel[CompressionOffset..]);
            Assert.True(wheel[ContactOffset] == 1, $"{label}: vehicles[0].wheels[{w}].contact is {wheel[ContactOffset]}, not 1");
        }

        Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(vehicle[LastSequenceOffset..]));
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(state[(p + 2 + VehicleRecordLength)..]));
        Assert.Equal(0, BinaryPrimitives.ReadUInt16LittleEndian(state[(p + 4 + VehicleRecordLength)..]));

        Assert.True(stream.Steps.Count == 2, $"{label}: {stream.Steps.Count} steps, not 2");
        var first = stream.Steps[0];
        Assert.Equal(1u, first.Step);
        Assert.Empty(first.Commands);
        var forward = Assert.Single(first.VehicleCommands);
        Assert.Equal(0, forward.VehicleIndex);
        Assert.Equal(Buttons.Forward, forward.Command.Buttons);
        Assert.Equal(0x0000000000000001UL, first.ExpectedHash);
        Assert.Equal(0x0000000000000003UL, first.ExpectedV1PartHash);
        var second = stream.Steps[1];
        Assert.Equal(2u, second.Step);
        Assert.Empty(second.Commands);
        Assert.Empty(second.VehicleCommands);
        Assert.Equal(0x0000000000000002UL, second.ExpectedHash);
        Assert.Equal(0x0000000000000004UL, second.ExpectedV1PartHash);

        (long Config, long VehicleConfig, long State, long Steps, long File) lengths = (
            BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(ConfigLengthOffset)),
            BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(VehicleConfigLengthOffset)),
            BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(InitialStateLengthOffset)),
            BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(StepsLengthOffset)),
            bin.Length);
        Assert.True(
            lengths == (698, 230, 142, 65, 1259),
            $"{label}: lengths {lengths}; the layout gives (698, 230, 142, 65, 1259)");
    }

    /// <summary>
    /// <c>v2-characters-and-vehicles</c>: 1 character, 015's worked example character byte for byte, and 2
    /// vehicles, IDs 1 and 7, with commands of both kinds in one step.
    /// </summary>
    private static void AssertCharactersAndVehiclesPins(string label, RecordedStream stream)
    {
        Assert.Equal(1, stream.CharacterCount);
        Assert.Equal(2, stream.VehicleCount);

        var state = stream.InitialState.Span;
        Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(state[4..]));
        var worked = TestStates.WorkedExample;
        var characterLength = CharacterBaseLength + (WeaponLength * worked[V1HeaderLength + WeaponCountOffset]);
        Assert.True(
            state.Slice(V1HeaderLength, characterLength).SequenceEqual(worked.AsSpan(V1HeaderLength, characterLength)),
            $"{label}: the initial state's character is not the {characterLength}-byte character of 015's worked example");

        var p = V1PartLength(state, label);
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(state[p..]));
        uint[] ids =
        [
            BinaryPrimitives.ReadUInt32LittleEndian(state[(p + 2)..]),
            BinaryPrimitives.ReadUInt32LittleEndian(state[(p + 2 + VehicleRecordLength)..]),
        ];
        uint[] contractIds = [1, 7];
        Assert.Equal(contractIds, ids);

        var both = stream.Steps.Count(step => step.Commands.Length > 0 && step.VehicleCommands.Length > 0);
        Assert.True(both > 0, $"{label}: no step carries both a character command and a vehicle command");
    }

    /// <summary>
    /// <c>v2-rejected-vehicle-command</c>: Given exactly one recorded vehicle command whose buttons are
    /// <c>0xFE00</c>, which decoded, and whose sequence is above the vehicle's <c>lastSequence</c> when its step
    /// begins (so the buttons are the first of 015's rules it fails), When the case's steps up to and
    /// including that one are stepped, vehicle commands only, through a <see cref="SimWorld"/> on
    /// <see cref="VehicleWorlds.Flat"/> with the case's configuration and vehicle configuration, from the case's
    /// vehicle records moved onto that ground, Then the step commits without a fault, its
    /// <c>events.vehicleInputRejections</c> holds that vehicle with <see cref="InputRejection.UnknownButtons"/>,
    /// and the vehicle's <c>lastSequence</c> is unchanged: the world rejected the command.
    /// </summary>
    private static void AssertTheReservedButtonsAreRejected(string label, RecordedStream stream)
    {
        var reserved = stream.Steps
            .SelectMany((step, index) => step.VehicleCommands.Select(command => (StepIndex: index, Recorded: command)))
            .Where(entry => (ushort)entry.Recorded.Command.Buttons == ReservedButtons)
            .ToArray();
        var (stepIndex, target) = Assert.Single(reserved);

        var vehicles = CompiledVehicleConfig.Create(stream.VehicleConfig!, stream.StepHz);
        using var engine = new FakeVehicleEngine();
        var world = new SimWorld(CompiledConfig.Create(stream.Config), VehicleWorlds.Flat().World, vehicles, engine);
        var initial = OnFlatGround(stream.InitialState.Span, label);
        world.Reset(initial, stream.MatchSalt);

        var (vehicleId, lastSequence) = VehicleRecord(initial, target.VehicleIndex, label);
        for (var i = 0; i < stepIndex; i++)
        {
            var earlier = world.Step([], WorldVehicleCommands(stream.Steps[i]));
            var earlierFault = earlier.Fault;
            Assert.True(earlierFault.Code == StepFaultCode.None, $"{label}: step {i + 1} faulted with {earlierFault.Code} at {earlierFault.Path}");
            lastSequence = VehicleRecord(earlier.State, target.VehicleIndex, label).LastSequence;
        }

        Assert.True(
            target.Command.Sequence > lastSequence,
            $"{label}: the command's sequence {target.Command.Sequence} is not above the vehicle's lastSequence {lastSequence}, so it would fail the sequence rule before its buttons");

        var report = world.Step([], WorldVehicleCommands(stream.Steps[stepIndex]));
        var fault = report.Fault;
        var rejections = report.Events.VehicleInputRejections.ToArray();
        var after = VehicleRecord(report.State, target.VehicleIndex, label);

        Assert.True(fault.Code == StepFaultCode.None, $"{label}: the step with the reserved buttons faulted with {fault.Code} at {fault.Path}");
        var rejection = Assert.Single(rejections, candidate => candidate.VehicleId == vehicleId);
        Assert.Equal(InputRejection.UnknownButtons, rejection.Reason);
        Assert.Equal(vehicleId, after.Id);
        Assert.Equal(lastSequence, after.LastSequence);
    }

    /// <summary>One step's recorded vehicle commands as the world takes them.</summary>
    private static VehicleCommand[] WorldVehicleCommands(RecordedStep step) =>
        [.. step.VehicleCommands.Select(recorded => new VehicleCommand(recorded.VehicleIndex, recorded.Command))];

    /// <summary>
    /// A loadable state on <see cref="VehicleWorlds.Flat"/> built from <paramref name="recorded"/>: an empty
    /// version 1 part at step 0, then the recorded vehicle records unchanged (IDs, orientations, velocities,
    /// wheels and <c>lastSequence</c>) except their x and z, moved 8 m apart onto the flat ground's
    /// [−64, 64] square, and both vehicle event counts 0.
    /// </summary>
    private static byte[] OnFlatGround(ReadOnlySpan<byte> recorded, string label)
    {
        var p = V1PartLength(recorded, label);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(recorded[p..]);
        var v1 = TestStates.Build(0, []);
        var bytes = new byte[v1.Length + 2 + (VehicleRecordLength * count) + 4];
        v1.CopyTo(bytes, 0);
        var part = bytes.AsSpan(v1.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(part, count);
        for (var v = 0; v < count; v++)
        {
            var record = part.Slice(2 + (VehicleRecordLength * v), VehicleRecordLength);
            recorded.Slice(p + 2 + (VehicleRecordLength * v), VehicleRecordLength).CopyTo(record);
            BinaryPrimitives.WriteSingleLittleEndian(record[PositionOffset..], -48f + (8f * (v % 12)));
            BinaryPrimitives.WriteSingleLittleEndian(record[(PositionOffset + 8)..], -48f + (8f * (v / 12)));
        }

        return bytes;
    }

    /// <summary>The ID and <c>lastSequence</c> of vehicle <paramref name="index"/> of a canonical state version 2.</summary>
    private static (uint Id, uint LastSequence) VehicleRecord(ReadOnlySpan<byte> state, int index, string label)
    {
        var p = V1PartLength(state, label);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(state[p..]);
        Assert.True(index < count, $"{label}: vehicle index {index} is not below the state's vehicleCount {count}");
        var record = state.Slice(p + 2 + (VehicleRecordLength * index), VehicleRecordLength);
        return (BinaryPrimitives.ReadUInt32LittleEndian(record), BinaryPrimitives.ReadUInt32LittleEndian(record[LastSequenceOffset..]));
    }

    /// <summary>
    /// The length P of a state's version 1 part, walked as 015's layout gives it: the 12-byte header, each
    /// character's 52 + 30 × <c>weaponCount</c> bytes, 49 bytes per projectile, then the six event lists,
    /// each a <c>u16</c> count and its records.
    /// </summary>
    private static int V1PartLength(ReadOnlySpan<byte> state, string label)
    {
        Assert.True(state.Length >= V1HeaderLength, $"{label}: a {state.Length}-byte state has no version 1 header");
        var characters = BinaryPrimitives.ReadUInt16LittleEndian(state[4..]);
        var projectiles = BinaryPrimitives.ReadUInt16LittleEndian(state[6..]);
        var offset = V1HeaderLength;
        for (var c = 0; c < characters; c++)
        {
            Assert.True(offset + CharacterBaseLength <= state.Length, $"{label}: character {c} runs past the {state.Length}-byte state");
            offset += CharacterBaseLength + (WeaponLength * state[offset + WeaponCountOffset]);
        }

        offset += ProjectileLength * projectiles;
        foreach (var recordLength in V1EventRecordLengths)
        {
            Assert.True(offset + 2 <= state.Length, $"{label}: an event count at {offset} runs past the {state.Length}-byte state");
            offset += 2 + (recordLength * BinaryPrimitives.ReadUInt16LittleEndian(state[offset..]));
        }

        Assert.True(offset <= state.Length, $"{label}: the version 1 part runs to {offset}, past the {state.Length}-byte state");
        return offset;
    }

    /// <summary>
    /// The JSON's <paramref name="name"/> entries (<c>fieldId</c>, <c>path</c>, <c>valueBits</c>) against
    /// <paramref name="block"/>'s <c>u16 count</c> and <c>{u16 fieldId, u32 valueBits}</c> entries; with
    /// <paramref name="checkPath"/>, each entry's path is also the one it gives for the field ID.
    /// </summary>
    private static void AssertEntries(string label, string name, JsonElement entries, byte[] block, Func<ushort, string?>? checkPath)
    {
        var count = BinaryPrimitives.ReadUInt16LittleEndian(block);
        AssertField(label, name + ".length", entries.GetArrayLength(), (int)count);
        for (var k = 0; k < count; k++)
        {
            var entry = block.AsSpan(ConfigBlock.CountLength + (ConfigBlock.EntryLength * k));
            var where = $"{label} {name}[{k}]";
            var fieldId = BinaryPrimitives.ReadUInt16LittleEndian(entry);
            AssertField(label, $"{name}[{k}].fieldId", HexBits(Property(entries[k], "fieldId", where), where + ".fieldId", 4), (uint)fieldId);
            AssertField(label, $"{name}[{k}].valueBits", HexBits(Property(entries[k], "valueBits", where), where + ".valueBits", 8), BinaryPrimitives.ReadUInt32LittleEndian(entry[2..]));
            if (checkPath is not null)
            {
                AssertField(label, $"{name}[{k}].path", Text(entries[k], "path", where), checkPath(fieldId));
            }
        }
    }

    /// <summary>The rule table's path of vehicle field <paramref name="fieldId"/>, or null for an unknown ID.</summary>
    private static string? VehiclePath(ushort fieldId) =>
        VehicleConfigFields.TryFind(fieldId, out var field) ? field!.Path : null;

    /// <summary>A recorded command's six members against the decoded <paramref name="decoded"/>.</summary>
    private static void AssertCommand(string label, string name, JsonElement recorded, InputCommand decoded)
    {
        var at = $"{label} {name}";
        AssertField(label, name + ".sequence", (uint)Integer(recorded, "sequence", at, 0, uint.MaxValue), decoded.Sequence);
        AssertField(label, name + ".clientStep", (uint)Integer(recorded, "clientStep", at, 0, uint.MaxValue), decoded.ClientStep);
        AssertField(label, name + ".buttons", (ushort)Integer(recorded, "buttons", at, 0, ushort.MaxValue), (ushort)decoded.Buttons);
        AssertField(label, name + ".aimYaw", (ushort)Integer(recorded, "aimYaw", at, 0, ushort.MaxValue), decoded.AimYaw);
        AssertField(label, name + ".aimPitch", (short)Integer(recorded, "aimPitch", at, short.MinValue, short.MaxValue), decoded.AimPitch);
        AssertField(label, name + ".weaponSlot", (byte)Integer(recorded, "weaponSlot", at, 0, byte.MaxValue), decoded.WeaponSlot);
    }

    /// <summary>The <c>f32</c> at the start of <paramref name="bytes"/> has exactly <paramref name="expected"/>'s bits.</summary>
    private static void AssertFloatBits(string label, string field, float expected, ReadOnlySpan<byte> bytes)
    {
        var bits = BinaryPrimitives.ReadUInt32LittleEndian(bytes);
        var expectedBits = BitConverter.SingleToUInt32Bits(expected);
        Assert.True(
            bits == expectedBits,
            $"{label}: {field} has bits 0x{bits:X8} ({BitConverter.UInt32BitsToSingle(bits):R}); the contract gives 0x{expectedBits:X8} ({expected:R})");
    }

    private static void AssertField<T>(string label, string field, T recorded, T decoded)
    {
        Assert.True(EqualityComparer<T>.Default.Equals(recorded, decoded), $"{label}: {field} is {decoded} in the bytes, {recorded} in the JSON");
    }

    private static void AssertBytes(string what, byte[] expected, byte[] actual)
    {
        if (expected.AsSpan().SequenceEqual(actual))
        {
            return;
        }

        var first = expected.AsSpan().CommonPrefixLength(actual);
        Assert.Fail($"{what}: {actual.Length} bytes against the expected {expected.Length}; they first differ at offset {first}");
    }

    private static string X16(ulong value) => value.ToString("x16", CultureInfo.InvariantCulture);

    private static JsonElement Property(JsonElement element, string name, string path)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            Assert.Fail($"{path}: no property {name}");
            return default;
        }

        return value;
    }

    private static JsonElement ArrayOf(JsonElement element, string name, string path)
    {
        var value = Property(element, name, path);
        Assert.True(value.ValueKind == JsonValueKind.Array, $"{path}.{name} is {value.GetRawText()}, not an array");
        return value;
    }

    private static string Text(JsonElement element, string name, string path)
    {
        var value = Property(element, name, path);
        Assert.True(value.ValueKind == JsonValueKind.String, $"{path}.{name} is {value.GetRawText()}, not a string");
        return value.GetString()!;
    }

    private static long Integer(JsonElement element, string name, string path, long min, long max)
    {
        var value = Property(element, name, path);
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var number) || number < min || number > max)
        {
            Assert.Fail($"{path}.{name} is {value.GetRawText()}, not an integer in [{min}, {max}]");
            return 0;
        }

        return number;
    }

    /// <summary>A <c>0x</c> hex string of <paramref name="digits"/> uppercase digits, as a number.</summary>
    private static uint HexBits(JsonElement value, string path, int digits)
    {
        var text = value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;
        if (text.Length != 2 + digits
            || !text.StartsWith("0x", StringComparison.Ordinal)
            || !uint.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var bits))
        {
            Assert.Fail($"{path} is {value.GetRawText()}, not 0x and {digits} hex digits");
            return 0;
        }

        return bits;
    }
}
