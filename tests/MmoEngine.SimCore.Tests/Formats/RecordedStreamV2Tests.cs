using System.Buffers.Binary;
using System.IO.Hashing;
using System.Text;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles;

namespace MmoEngine.SimCore.Tests.Formats;

/// <summary>
/// The recorded stream <c>MMRS</c> version 2 (FR-014, FR-015,
/// specs/016-vehicle-physics-selection/contracts/vehicle-formats.md#recorded-stream-version-2): the 116-byte
/// header with the vehicle rules revision and the engine identity, the vehicle config block after 015's config
/// block, the version 2 initial state, step entries of <c>23 + 18·C + 19·V</c> bytes with both expected
/// hashes, and the decoder reading versions 1 and 2. Version 1 is unchanged: the 19 committed 015 streams
/// decode as version 1 and the version 1 encoder writes their bytes back exactly.
/// </summary>
/// <remarks>
/// Every expected byte of a version 2 stream comes from this test's own reading of the contract: the header
/// offsets, <see cref="PlaceholderVehicleConfigBlock"/> (the 38 fields of contracts/vehicle-config.md with
/// their placeholders, 230 bytes), <see cref="CharactersAndVehiclesState"/> (the worked example's character,
/// then vehicles 1 and 7) and the step entries are written or read with <see cref="BinaryPrimitives"/>,
/// independently of <see cref="RecordedStream"/>. The committed 015 streams are opened read-only through
/// <see cref="RepoPaths"/>. The API is contracts/vehicle-formats.md#api's: <c>RecordedStream.FormatVersion</c>
/// (2), <c>FormatVersionV1</c> (1), <c>SupportedVersions</c>, <c>HeaderLengthV2</c>, the version 2
/// constructor, <c>Version</c>, <c>VehicleRulesRevision</c>, <c>Engine</c>, <c>VehicleCount</c>,
/// <c>VehicleConfig</c>, and <see cref="RecordedStep"/> with <c>VehicleCommands</c> and
/// <c>ExpectedV1PartHash</c> beside 015's three-argument constructor.
/// </remarks>
public sealed class RecordedStreamV2Tests
{
    private const int HeaderLengthV2 = 116;
    private const int HeaderLengthV1 = 64;
    private const int TrailerLength = 8;

    /// <summary>The <c>tiny-world</c> collision fixture's checksum, the collision data the version 2 cases name.</summary>
    private const ulong TinyWorldChecksum = 0x9224e3fa3b3fca9cUL;

    private const ulong Salt = 0x0123456789abcdefUL;

    /// <summary>The fixture engine's release and the placeholder fingerprint of contracts/vehicle-formats.md#golden-fixtures.</summary>
    private const string FixtureRelease = "fixture-1";

    private const ulong FixtureFingerprint = 0x0123456789abcdefUL;

    /// <summary>The vehicle config block: <c>u16 count</c> and 38 entries of 6 bytes.</summary>
    private const int VehicleConfigLength = 230;

    /// <summary>The worked example (136 bytes), <c>u16 vehicleCount</c>, two 112-byte vehicles, two zero <c>u16</c> event counts.</summary>
    private const int InitialStateLength = 136 + 2 + (2 * 112) + 4;

    /// <summary>Step 1 (one character command, two vehicle commands): 23 + 18 + 38 bytes; step 2 (none): 23 bytes.</summary>
    private const int Step1Length = 23 + (18 * 1) + (19 * 2);

    private const int Step2Length = 23;

    /// <summary>The <c>example</c> input command's 17 bytes (015's contracts/input-command-format.md#example).</summary>
    private const string ExampleCommandHex = "490101000000640000008100004000fc00";

    /// <summary>The members of the selection configuration (contracts/selection-config.md#file), none of which a stream holds.</summary>
    private static readonly string[] SelectionMemberNames =
    [
        "formatVersion", "acceleration", "durationSeconds", "minFractionOfTopSpeed", "maxOvershootFraction", "maxTiltDeg",
        "wheelContactAfterSeconds", "braking", "restSpeed", "maxDistanceFraction", "turning", "targetSpeed", "speedBand",
        "maxSeconds", "maxRadiusError", "landing", "settleSeconds", "lipAirborneWithinSteps", "collision", "withinSteps",
        "maxClosingSpeedFraction", "divergence", "windowSeconds", "maxPositionErrorMetres", "maxOrientationErrorDeg",
        "decision", "tieBand",
    ];

    /// <summary>
    /// The vehicle config block's 38 entries with the contract's placeholders, in strictly ascending field ID
    /// (contracts/vehicle-config.md#rule-table): <c>0x8001</c> to <c>0x801A</c>, then <c>0x9i01</c> to
    /// <c>0x9i03</c> for wheels 0 to 3. An Int is its two's complement, a Float its IEEE 754 bits.
    /// </summary>
    private static readonly (ushort FieldId, uint Bits)[] PlaceholderVehicleEntries =
    [
        (0x8001, 64u), (0x8002, F(9.81f)), (0x8003, F(2000f)), (0x8004, F(1.0f)), (0x8005, F(0.75f)), (0x8006, F(2.25f)),
        (0x8007, F(0.25f)), (0x8008, F(0.5f)), (0x8009, F(0.35f)), (0x800A, F(0.35f)), (0x800B, F(0.25f)), (0x800C, F(45000f)),
        (0x800D, F(3800f)), (0x800E, F(1.2f)), (0x800F, 4u), (0x8010, F(8000f)), (0x8011, F(20f)), (0x8012, F(0.1f)),
        (0x8013, F(4000f)), (0x8014, F(5f)), (0x8015, F(0.1f)), (0x8016, F(8f)), (0x8017, F(35f)), (0x8018, F(90f)),
        (0x8019, 1u), (0x801A, F(0.03f)),
        (0x9001, F(-0.85f)), (0x9002, F(-0.26f)), (0x9003, F(1.4f)),
        (0x9101, F(0.85f)), (0x9102, F(-0.26f)), (0x9103, F(1.4f)),
        (0x9201, F(-0.85f)), (0x9202, F(-0.26f)), (0x9203, F(-1.4f)),
        (0x9301, F(0.85f)), (0x9302, F(-0.26f)), (0x9303, F(-1.4f)),
    ];

    /// <summary>Rows <c>(seed, matchSalt)</c>: the base stream's header, and a generated stream's (seed 7, a salt with the top bit set).</summary>
    public static TheoryData<ulong, ulong> SeedsAndSalts => new()
    {
        { 0UL, Salt },
        { 7UL, 0x8000000000000001UL },
    };

    /// <summary>One row per committed 015 stream, <c>simcore/streams/*.mmrs</c>, in ordinal name order.</summary>
    public static TheoryData<string> Committed015Streams
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var name in CommittedStreamNames())
            {
                data.Add(name);
            }

            return data;
        }
    }

    /// <summary>Rows <c>(base, version)</c> of <see cref="UnsupportedVersionNamesTheVersionsSupported"/>.</summary>
    public static TheoryData<string, int> UnsupportedVersionCases => new()
    {
        { "v2-stream", 3 },
        { "v2-stream-truncated-to-6", 3 },
        { "v1-stream", 3 },
        { "v2-stream", 0 },
        { "v1-stream", 65535 },
    };

    /// <summary>Sequence 1, client step 100, Forward and Fire, yaw 16384, pitch −1024, slot 0.</summary>
    private static InputCommand Example => new(1, 100, Buttons.Forward | Buttons.Fire, 16384, -1024, 0);

    /// <summary>A vehicle command: sequence 1, client step 1, Forward.</summary>
    private static InputCommand Forward => new(1, 1, Buttons.Forward, 0, 0, 0);

    /// <summary>A vehicle command: sequence 1, client step 1, Forward and Left.</summary>
    private static InputCommand ForwardLeft => new(1, 1, Buttons.Forward | Buttons.Left, 0, 0, 0);

    private static EngineIdentity FixtureIdentity => new(EngineCode.Fixture, FixtureRelease, FixtureFingerprint);

    /// <summary>
    /// US7 scenario 1 (FR-014): Given a version 2 stream built with the version 2 constructor (rules revision 1,
    /// vehicle rules revision 1, the fixture engine <c>fixture-1 0123456789abcdef</c>, 30 Hz, one character and
    /// two vehicles, the placeholder configuration and vehicle configuration, and two steps: step 1 with the
    /// example command for character index 0 and commands for vehicle indices 0 and 1, expected hash 1 and
    /// version 1 part hash 3; step 2 with no command, hashes 2 and 4), When it is encoded, Then the header is
    /// 116 bytes with every field at its contract offset, the file is
    /// <c>116 + configLength + vehicleConfigLength + initialStateLength + stepsLength + 8</c> bytes, the blocks
    /// follow in the contract's order, each step entry is <c>23 + 18·C + 19·V</c> bytes with both expected
    /// hashes, and the trailer is the XxHash64 (seed 0) of every byte before it; and When it is decoded, Then
    /// every header field, block, command and hash comes back and it re-encodes to the same bytes.
    /// </summary>
    [Theory]
    [MemberData(nameof(SeedsAndSalts))]
    public void EncodeDecodeRoundTripsAStreamWithCharactersAndVehicles(ulong seed, ulong matchSalt)
    {
        var config = TestConfigs.At(30);
        var configBlock = ConfigBlock.Encode(config);
        var stream = CharactersAndVehicles(config, seed, matchSalt);

        var bytes = stream.Encode();

        var vehicleConfigStart = HeaderLengthV2 + configBlock.Length;
        var stateStart = vehicleConfigStart + VehicleConfigLength;
        var stepsStart = stateStart + InitialStateLength;
        var trailerStart = stepsStart + Step1Length + Step2Length;
        Assert.Equal(HeaderLengthV2 + configBlock.Length + VehicleConfigLength + InitialStateLength + Step1Length + Step2Length + TrailerLength, bytes.Length);
        Assert.Equal(trailerStart + TrailerLength, bytes.Length);

        // Header (116 bytes).
        Assert.Equal("MMRS"u8.ToArray(), bytes[..4]);
        Assert.Equal((ushort)2, U16(bytes, 4));
        Assert.Equal((ushort)HeaderLengthV2, U16(bytes, 6));
        Assert.Equal(1u, U32(bytes, 8));
        Assert.Equal(1u, U32(bytes, 12));
        Assert.Equal((ushort)30, U16(bytes, 16));
        Assert.Equal((ushort)1, U16(bytes, 18));
        Assert.Equal((ushort)2, U16(bytes, 20));
        Assert.Equal((byte)EngineCode.Fixture, bytes[22]);
        Assert.Equal((byte)FixtureRelease.Length, bytes[23]);
        Assert.Equal(ReleaseField(FixtureRelease), bytes[24..56]);
        Assert.Equal(FixtureFingerprint, U64(bytes, 56));
        Assert.Equal(2u, U32(bytes, 64));
        Assert.Equal(seed, U64(bytes, 68));
        Assert.Equal(matchSalt, U64(bytes, 76));
        Assert.Equal(TinyWorldChecksum, U64(bytes, 84));
        Assert.Equal((uint)configBlock.Length, U32(bytes, 92));
        Assert.Equal((uint)VehicleConfigLength, U32(bytes, 96));
        Assert.Equal((uint)InitialStateLength, U32(bytes, 100));
        Assert.Equal((uint)(Step1Length + Step2Length), U32(bytes, 104));
        Assert.Equal((ulong)bytes.Length, U64(bytes, 108));

        // Blocks: config, vehicle config, initial state, steps, trailer.
        Assert.Equal(configBlock, bytes[HeaderLengthV2..vehicleConfigStart]);
        Assert.Equal(PlaceholderVehicleConfigBlock(), bytes[vehicleConfigStart..stateStart]);
        Assert.Equal(CharactersAndVehiclesState(), bytes[stateStart..stepsStart]);

        // Step 1: step 1, one character command (index 0, the example), two vehicle commands (u16 index 0 Forward,
        // u16 index 1 Forward and Left), expected hash 1, version 1 part hash 3.
        var step1 = bytes.AsSpan(stepsStart, Step1Length);
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(step1));
        Assert.Equal((byte)1, step1[4]);
        Assert.Equal((byte)0, step1[5]);
        Assert.Equal(Convert.FromHexString(ExampleCommandHex), step1.Slice(6, 17).ToArray());
        Assert.Equal((ushort)2, BinaryPrimitives.ReadUInt16LittleEndian(step1[23..]));
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(step1[25..]));
        Assert.Equal(CommandBytes(Forward), step1.Slice(27, 17).ToArray());
        Assert.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(step1[44..]));
        Assert.Equal(CommandBytes(ForwardLeft), step1.Slice(46, 17).ToArray());
        Assert.Equal(1UL, BinaryPrimitives.ReadUInt64LittleEndian(step1[63..]));
        Assert.Equal(3UL, BinaryPrimitives.ReadUInt64LittleEndian(step1[71..]));

        // Step 2: step 2, no command of either kind, expected hash 2, version 1 part hash 4.
        var step2 = bytes.AsSpan(stepsStart + Step1Length, Step2Length);
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(step2));
        Assert.Equal((byte)0, step2[4]);
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(step2[5..]));
        Assert.Equal(2UL, BinaryPrimitives.ReadUInt64LittleEndian(step2[7..]));
        Assert.Equal(4UL, BinaryPrimitives.ReadUInt64LittleEndian(step2[15..]));

        Assert.Equal(XxHash64.HashToUInt64(bytes.AsSpan(0, trailerStart), 0), U64(bytes, trailerStart));

        var decoded = RecordedStream.Decode(bytes);

        Assert.Equal((ushort)2, decoded.Version);
        Assert.Equal(1u, decoded.RulesRevision);
        Assert.Equal(1u, decoded.VehicleRulesRevision);
        Assert.Equal(FixtureIdentity, decoded.Engine);
        Assert.Equal(30, decoded.StepHz);
        Assert.Equal(1, decoded.CharacterCount);
        Assert.Equal(2, decoded.VehicleCount);
        Assert.Equal(seed, decoded.Seed);
        Assert.Equal(matchSalt, decoded.MatchSalt);
        Assert.Equal(TinyWorldChecksum, decoded.CollisionChecksum);
        Assert.Equal(configBlock, ConfigBlock.Encode(decoded.Config));
        var vehicleConfig = Assert.IsType<VehicleConfig>(decoded.VehicleConfig);
        Assert.Equal(PlaceholderVehicleConfigBlock(), VehicleConfigBlock.Encode(vehicleConfig));
        Assert.Equal(CharactersAndVehiclesState(), decoded.InitialState.ToArray());

        Assert.Equal(2, decoded.Steps.Count);
        var first = decoded.Steps[0];
        Assert.Equal(1u, first.Step);
        Assert.Equal(new RecordedCommand(0, Example), Assert.Single(first.Commands));
        RecordedVehicleCommand[] vehicleCommands = [new(0, Forward), new(1, ForwardLeft)];
        Assert.Equal(vehicleCommands, first.VehicleCommands);
        Assert.Equal(1UL, first.ExpectedHash);
        Assert.Equal(3UL, first.ExpectedV1PartHash);
        var second = decoded.Steps[1];
        Assert.Equal(2u, second.Step);
        Assert.Empty(second.Commands);
        Assert.Empty(second.VehicleCommands);
        Assert.Equal(2UL, second.ExpectedHash);
        Assert.Equal(4UL, second.ExpectedV1PartHash);

        Assert.Equal(bytes, decoded.Encode());
    }

    /// <summary>
    /// US7 scenario 2 (FR-015): Given each of the 19 committed 015 streams (<c>simcore/streams/*.mmrs</c>), When
    /// the reader that accepts versions 1 and 2 decodes it, Then it is a version 1 stream exactly as 015 read it:
    /// <c>Version</c> 1, <c>VehicleRulesRevision</c> 0, no engine identity, no vehicle and a null
    /// <c>VehicleConfig</c>; its rules revision, rate, character count, seed, match salt, collision checksum
    /// and initial state are the header's and blocks' bytes at 015's offsets; and every step has the entry's
    /// step number, its character commands and expected hash, no vehicle command and a version 1 part hash
    /// of 0.
    /// </summary>
    [Theory]
    [MemberData(nameof(Committed015Streams))]
    public void Version1StreamsDecodeAsBefore(string name)
    {
        Assert.Equal(19, CommittedStreamNames().Length);
        var bytes = RepoPaths.ReadAllBytes("simcore", "streams", name + ".mmrs");

        var decoded = RecordedStream.Decode(bytes);

        Assert.Equal((ushort)1, decoded.Version);
        Assert.Equal(0u, decoded.VehicleRulesRevision);
        Assert.Equal(default(EngineIdentity), decoded.Engine);
        Assert.Equal(0, decoded.VehicleCount);
        Assert.Null(decoded.VehicleConfig);

        // 015's layout, read independently: the 64-byte header, then config, initial state and steps.
        Assert.Equal((ushort)1, U16(bytes, 4));
        Assert.Equal((ushort)HeaderLengthV1, U16(bytes, 6));
        Assert.Equal(U32(bytes, 8), decoded.RulesRevision);
        Assert.Equal((int)U16(bytes, 12), decoded.StepHz);
        Assert.Equal((int)U16(bytes, 14), decoded.CharacterCount);
        Assert.Equal(U64(bytes, 20), decoded.Seed);
        Assert.Equal(U64(bytes, 28), decoded.MatchSalt);
        Assert.Equal(U64(bytes, 36), decoded.CollisionChecksum);
        var configLength = (int)U32(bytes, 44);
        var stateLength = (int)U32(bytes, 48);
        var stateStart = HeaderLengthV1 + configLength;
        Assert.Equal(bytes[stateStart..(stateStart + stateLength)], decoded.InitialState.ToArray());

        var stepCount = (int)U32(bytes, 16);
        Assert.Equal(stepCount, decoded.Steps.Count);
        var offset = stateStart + stateLength;
        for (var i = 0; i < stepCount; i++)
        {
            var step = decoded.Steps[i];
            var label = $"{name} steps[{i}]";
            Assert.True(step.Step == U32(bytes, offset), $"{label}: step {step.Step}, the entry says {U32(bytes, offset)}");
            var commandCount = bytes[offset + 4];
            Assert.True(step.Commands.Length == commandCount, $"{label}: {step.Commands.Length} commands, the entry says {commandCount}");
            for (var c = 0; c < commandCount; c++)
            {
                Assert.True(
                    step.Commands[c].CharacterIndex == bytes[offset + 5 + (18 * c)],
                    $"{label}.commands[{c}]: character index {step.Commands[c].CharacterIndex}, the entry says {bytes[offset + 5 + (18 * c)]}");
            }

            offset += 5 + (18 * commandCount);
            Assert.True(step.ExpectedHash == U64(bytes, offset), $"{label}: expected hash {step.ExpectedHash:x16}, the entry says {U64(bytes, offset):x16}");
            offset += 8;
            Assert.True(step.VehicleCommands.Length == 0, $"{label}: a version 1 step has {step.VehicleCommands.Length} vehicle commands");
            Assert.True(step.ExpectedV1PartHash == 0UL, $"{label}: a version 1 step has version 1 part hash {step.ExpectedV1PartHash:x16}");
        }

        Assert.Equal(bytes.Length - TrailerLength, offset);
    }

    /// <summary>
    /// Decode check 2 (contracts/vehicle-formats.md#decoding, FR-016): Given a version 2 stream, a version 2
    /// stream cut to its first 6 bytes, or a version 1 stream, with the <c>u16</c> at offset 4 set to a version
    /// the reader does not support (3, 0 or 65535), When it is decoded, Then it is refused with
    /// <c>UnsupportedVersion</c> at offset 4, field <c>version</c>, whose detail names the version found and
    /// both versions supported: <c>unsupported version 3; this reader supports versions 1 and 2</c>. The version
    /// is checked before the length, so the 6-byte copy is refused for its version too.
    /// </summary>
    [Theory]
    [MemberData(nameof(UnsupportedVersionCases))]
    public void UnsupportedVersionNamesTheVersionsSupported(string baseName, int version)
    {
        var config = TestConfigs.At(30);
        var bytes = baseName switch
        {
            "v2-stream" or "v2-stream-truncated-to-6" => CharactersAndVehicles(config, 0, Salt).Encode(),
            "v1-stream" => TwoSteps(config).Encode(),
            _ => throw new ArgumentOutOfRangeException(nameof(baseName), baseName, "Unknown base."),
        };
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), (ushort)version);
        if (baseName == "v2-stream-truncated-to-6")
        {
            bytes = bytes[..6];
        }

        var refused = Assert.Throws<CoreFormatException>(() => RecordedStream.Decode(bytes));

        var detail = $"unsupported version {version}; this reader supports versions 1 and 2";
        Assert.Equal("stream", refused.Error.Format);
        Assert.Equal(FormatErrorCode.UnsupportedVersion, refused.Error.Code);
        Assert.Equal(4L, refused.Error.Offset);
        Assert.Equal("version", refused.Error.Field);
        Assert.Equal(detail, refused.Error.Detail);
        Assert.Equal($"stream version at offset 4: {detail}", refused.Message);
    }

    /// <summary>
    /// FR-014 and FR-036: the selection configuration is never in a stream. Given the version 2 stream, When it
    /// is encoded, Then every byte belongs to the contract's blocks and nothing else: the 116-byte header, 015's
    /// config block (every field in 015's sections 0 to 5), the vehicle config block (exactly the 38 fields of
    /// sections 8 and 9), the initial state and the step entries, whose lengths with the 8-byte trailer add up
    /// to the file; no member name of <c>simcore/vehicles/selection.json</c> (contracts/selection-config.md#file)
    /// appears in the bytes; and neither the version 2 constructor nor any public member of
    /// <see cref="RecordedStream"/> takes or gives a selection type, so no selection value can reach a stream.
    /// </summary>
    [Fact]
    public void TheSelectionConfigurationIsNeverInAStream()
    {
        var config = TestConfigs.At(30);
        var bytes = CharactersAndVehicles(config, 0, Salt).Encode();

        var configLength = (int)U32(bytes, 92);
        var vehicleConfigLength = (int)U32(bytes, 96);
        var stateLength = (int)U32(bytes, 100);
        var stepsLength = (int)U32(bytes, 104);
        Assert.Equal(HeaderLengthV2 + configLength + vehicleConfigLength + stateLength + stepsLength + TrailerLength, bytes.Length);

        var configBlock = bytes.AsSpan(HeaderLengthV2, configLength);
        Assert.Equal(ConfigBlock.Encode(config), configBlock.ToArray());
        var configCount = BinaryPrimitives.ReadUInt16LittleEndian(configBlock);
        Assert.Equal(2 + (6 * configCount), configLength);
        for (var k = 0; k < configCount; k++)
        {
            var fieldId = BinaryPrimitives.ReadUInt16LittleEndian(configBlock[(2 + (6 * k))..]);
            Assert.True(fieldId >> 12 <= 5, $"config entry {k}: field 0x{fieldId:X4} is outside 015's sections 0 to 5");
        }

        var vehicleBlock = bytes.AsSpan(HeaderLengthV2 + configLength, vehicleConfigLength);
        var vehicleCount = BinaryPrimitives.ReadUInt16LittleEndian(vehicleBlock);
        Assert.Equal(PlaceholderVehicleEntries.Length, vehicleCount);
        Assert.Equal(2 + (6 * vehicleCount), vehicleConfigLength);
        for (var k = 0; k < vehicleCount; k++)
        {
            var fieldId = BinaryPrimitives.ReadUInt16LittleEndian(vehicleBlock[(2 + (6 * k))..]);
            Assert.True(fieldId >> 12 is 8 or 9, $"vehicle config entry {k}: field 0x{fieldId:X4} is outside sections 8 and 9");
            Assert.Equal(PlaceholderVehicleEntries[k].FieldId, fieldId);
        }

        var stateStart = HeaderLengthV2 + configLength + vehicleConfigLength;
        Assert.Equal(CharactersAndVehiclesState(), bytes[stateStart..(stateStart + stateLength)]);
        Assert.Equal(Step1Length + Step2Length, stepsLength);

        foreach (var member in SelectionMemberNames)
        {
            Assert.True(
                bytes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(member)) < 0,
                $"the selection member name {member} appears in the encoded stream");
        }

        foreach (var constructor in typeof(RecordedStream).GetConstructors())
        {
            foreach (var parameter in constructor.GetParameters())
            {
                Assert.DoesNotContain("selection", parameter.Name!, StringComparison.OrdinalIgnoreCase);
                Assert.True(IsCoreOrBcl(parameter.ParameterType), $"the constructor parameter {parameter.Name} is a {parameter.ParameterType.FullName}, not a core or BCL type");
            }
        }

        foreach (var property in typeof(RecordedStream).GetProperties())
        {
            Assert.DoesNotContain("selection", property.Name, StringComparison.OrdinalIgnoreCase);
            Assert.True(IsCoreOrBcl(property.PropertyType), $"the property {property.Name} is a {property.PropertyType.FullName}, not a core or BCL type");
        }

        Assert.DoesNotContain(
            typeof(RecordedStream).Assembly.GetReferencedAssemblies(),
            reference => reference.Name!.Contains("Selection", StringComparison.Ordinal));
    }

    /// <summary>
    /// FR-015 and contracts/vehicle-formats.md#api: Given each of the 19 committed 015 streams, When it is
    /// decoded and encoded again, Then the encoding is the committed file byte for byte, with <c>u16</c> 1 at
    /// offset 4 and header length 64: the version 1 encoder writes <c>RecordedStream.FormatVersionV1</c>, which
    /// is 1, while <c>RecordedStream.FormatVersion</c>, the newest version, is 2, the decoder accepts
    /// <c>SupportedVersions</c> [1, 2], and the version 2 header is <c>HeaderLengthV2</c> = 116 bytes beside
    /// 015's 64.
    /// </summary>
    [Theory]
    [MemberData(nameof(Committed015Streams))]
    public void TheVersion1EncoderWritesVersion1(string name)
    {
        int formatVersionV1 = RecordedStream.FormatVersionV1;
        int formatVersion = RecordedStream.FormatVersion;
        int headerLength = RecordedStream.HeaderLength;
        int headerLengthV2 = RecordedStream.HeaderLengthV2;
        Assert.Equal(1, formatVersionV1);
        Assert.Equal(2, formatVersion);
        Assert.Equal(new ushort[] { 1, 2 }, RecordedStream.SupportedVersions);
        Assert.Equal(HeaderLengthV1, headerLength);
        Assert.Equal(HeaderLengthV2, headerLengthV2);
        var bytes = RepoPaths.ReadAllBytes("simcore", "streams", name + ".mmrs");

        var encoded = RecordedStream.Decode(bytes).Encode();

        Assert.True(encoded.AsSpan().SequenceEqual(bytes), $"{name}: decoding and encoding again changed the file ({encoded.Length} bytes, the file has {bytes.Length})");
        Assert.Equal((ushort)1, U16(encoded, 4));
        Assert.Equal((ushort)HeaderLengthV1, U16(encoded, 6));
    }

    /// <summary>
    /// contracts/vehicle-formats.md#api: Given the version 2 constructor with vehicle rules revision 7, the Bepu
    /// identity <c>2.5.0-beta.33 fedcba9876543210</c>, the placeholder vehicle configuration and the characters
    /// and vehicles initial state, When the stream is built and the arguments are then changed, Then it has
    /// <c>Version</c> 2, those values and 2 vehicles, keeps its own copies of the vehicle configuration and
    /// the initial state, and encodes them in its header (version 2, header length 116, vehicle rules revision
    /// at 12, vehicle count at 20, engine code at 22, release length and the zero-padded release at 23 and 24,
    /// the fingerprint at 56, the vehicle config block's length at 96) and its vehicle config block. Given
    /// 015's constructor, Then it still builds a version 1 stream (no vehicle rules revision, engine, vehicle
    /// or vehicle configuration, encoded with version 1 and header length 64), and a step with a vehicle
    /// command or a non-zero <c>ExpectedV1PartHash</c> is an <see cref="ArgumentException"/>.
    /// </summary>
    [Fact]
    public void TheVersion2ConstructorCarriesTheVehicleHeader()
    {
        var config = TestConfigs.At(30);
        var vehicleConfig = PlaceholderVehicles();
        var initialState = CharactersAndVehiclesState();
        var bepu = new EngineIdentity(EngineCode.Bepu, "2.5.0-beta.33", 0xfedcba9876543210UL);

        var stream = new RecordedStream(
            rulesRevision: 1,
            vehicleRulesRevision: 7,
            engine: bepu,
            stepHz: 30,
            seed: 0,
            matchSalt: Salt,
            collisionChecksum: TinyWorldChecksum,
            config: config,
            vehicleConfig: vehicleConfig,
            initialState: initialState,
            steps: TwoVehicleSteps());
        vehicleConfig.Gravity = 1f;
        initialState[0] = 0xFF;

        Assert.Equal((ushort)2, stream.Version);
        Assert.Equal(1u, stream.RulesRevision);
        Assert.Equal(7u, stream.VehicleRulesRevision);
        Assert.Equal(bepu, stream.Engine);
        Assert.Equal(1, stream.CharacterCount);
        Assert.Equal(2, stream.VehicleCount);
        Assert.Equal(PlaceholderVehicleConfigBlock(), VehicleConfigBlock.Encode(Assert.IsType<VehicleConfig>(stream.VehicleConfig)));
        Assert.Equal(CharactersAndVehiclesState(), stream.InitialState.ToArray());

        var bytes = stream.Encode();

        var configLength = ConfigBlock.Encode(config).Length;
        Assert.Equal((ushort)2, U16(bytes, 4));
        Assert.Equal((ushort)HeaderLengthV2, U16(bytes, 6));
        Assert.Equal(1u, U32(bytes, 8));
        Assert.Equal(7u, U32(bytes, 12));
        Assert.Equal((ushort)2, U16(bytes, 20));
        Assert.Equal((byte)EngineCode.Bepu, bytes[22]);
        Assert.Equal((byte)13, bytes[23]);
        Assert.Equal(ReleaseField("2.5.0-beta.33"), bytes[24..56]);
        Assert.Equal(0xfedcba9876543210UL, U64(bytes, 56));
        Assert.Equal((uint)VehicleConfigLength, U32(bytes, 96));
        Assert.Equal(PlaceholderVehicleConfigBlock(), bytes[(HeaderLengthV2 + configLength)..(HeaderLengthV2 + configLength + VehicleConfigLength)]);
        Assert.Equal(bepu, RecordedStream.Decode(bytes).Engine);

        // 015's constructor builds a version 1 stream.
        var version1 = TwoSteps(config);
        Assert.Equal((ushort)1, version1.Version);
        Assert.Equal(0u, version1.VehicleRulesRevision);
        Assert.Equal(default(EngineIdentity), version1.Engine);
        Assert.Equal(0, version1.VehicleCount);
        Assert.Null(version1.VehicleConfig);
        Assert.All(version1.Steps, step => Assert.Empty(step.VehicleCommands));
        Assert.All(version1.Steps, step => Assert.Equal(0UL, step.ExpectedV1PartHash));
        var version1Bytes = version1.Encode();
        Assert.Equal((ushort)1, U16(version1Bytes, 4));
        Assert.Equal((ushort)HeaderLengthV1, U16(version1Bytes, 6));

        // 015's constructor refuses what only version 2 carries.
        Assert.Throws<ArgumentException>(() => Version1With(config, new RecordedStep(1, [], [new RecordedVehicleCommand(0, Forward)], 1, 0)));
        Assert.Throws<ArgumentException>(() => Version1With(config, new RecordedStep(1, [], [], 1, 5)));
    }

    // ------------------------------------------------------------ the streams

    /// <summary>
    /// The characters and vehicles stream: rules revision 1, vehicle rules revision 1, the fixture identity,
    /// 30 Hz, the given seed and match salt, <c>tiny-world</c>'s checksum, <paramref name="config"/>, the
    /// placeholder vehicle configuration, <see cref="CharactersAndVehiclesState"/> and
    /// <see cref="TwoVehicleSteps"/>.
    /// </summary>
    private static RecordedStream CharactersAndVehicles(SimConfig config, ulong seed, ulong matchSalt) => new(
        rulesRevision: 1,
        vehicleRulesRevision: 1,
        engine: FixtureIdentity,
        stepHz: 30,
        seed: seed,
        matchSalt: matchSalt,
        collisionChecksum: TinyWorldChecksum,
        config: config,
        vehicleConfig: PlaceholderVehicles(),
        initialState: CharactersAndVehiclesState(),
        steps: TwoVehicleSteps());

    /// <summary>
    /// Step 1: the example command for character index 0, Forward for vehicle index 0 and Forward and Left for
    /// vehicle index 1, expected hash 1 and version 1 part hash 3. Step 2: no command, hashes 2 and 4.
    /// </summary>
    private static RecordedStep[] TwoVehicleSteps() =>
    [
        new RecordedStep(1, [new RecordedCommand(0, Example)], [new RecordedVehicleCommand(0, Forward), new RecordedVehicleCommand(1, ForwardLeft)], 1, 3),
        new RecordedStep(2, [], [], 2, 4),
    ];

    /// <summary>015's <c>two-steps</c> stream, built with 015's constructor: version 1.</summary>
    private static RecordedStream TwoSteps(SimConfig config) => new(
        rulesRevision: 1,
        stepHz: 30,
        seed: 0,
        matchSalt: Salt,
        collisionChecksum: TinyWorldChecksum,
        config: config,
        initialState: TestStates.WorkedExample,
        steps: [new RecordedStep(1, [new RecordedCommand(0, Example)], 1), new RecordedStep(2, [], 2)]);

    /// <summary>015's constructor with one step: what only a version 2 stream may carry is refused.</summary>
    private static RecordedStream Version1With(SimConfig config, RecordedStep step) => new(
        rulesRevision: 1,
        stepHz: 30,
        seed: 0,
        matchSalt: Salt,
        collisionChecksum: TinyWorldChecksum,
        config: config,
        initialState: TestStates.WorkedExample,
        steps: [step]);

    /// <summary>The placeholder vehicle configuration, decoded from <see cref="PlaceholderVehicleConfigBlock"/>; a new one each call.</summary>
    private static VehicleConfig PlaceholderVehicles() => VehicleConfigBlock.Decode(PlaceholderVehicleConfigBlock());

    /// <summary>The vehicle config block: <c>u16 count</c> 38, then <see cref="PlaceholderVehicleEntries"/> as <c>{u16 fieldId, u32 valueBits}</c>.</summary>
    private static byte[] PlaceholderVehicleConfigBlock()
    {
        var block = new byte[2 + (6 * PlaceholderVehicleEntries.Length)];
        BinaryPrimitives.WriteUInt16LittleEndian(block, (ushort)PlaceholderVehicleEntries.Length);
        for (var k = 0; k < PlaceholderVehicleEntries.Length; k++)
        {
            var entry = block.AsSpan(2 + (6 * k));
            BinaryPrimitives.WriteUInt16LittleEndian(entry, PlaceholderVehicleEntries[k].FieldId);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[2..], PlaceholderVehicleEntries[k].Bits);
        }

        return block;
    }

    /// <summary>
    /// A canonical version 2 state (contracts/vehicle-formats.md#canonical-state-version-2): the worked
    /// example (step 0, character 1) as the version 1 part, then <c>u16 vehicleCount</c> 2, vehicles 1 at
    /// (64, 0.85, 28) and 7 at (70, 0.85, 28), each upright (identity orientation), at rest, with every wheel
    /// straight, still, at the spawn compression 0.109 m and in contact, and <c>lastSequence</c> 0; then the
    /// two vehicle event counts, 0.
    /// </summary>
    private static byte[] CharactersAndVehiclesState()
    {
        var v1Part = TestStates.WorkedExample;
        var state = new byte[InitialStateLength];
        v1Part.CopyTo(state, 0);
        var span = state.AsSpan();
        BinaryPrimitives.WriteUInt16LittleEndian(span[v1Part.Length..], 2);
        WriteRestingVehicle(span.Slice(v1Part.Length + 2, 112), 1, 64f);
        WriteRestingVehicle(span.Slice(v1Part.Length + 2 + 112, 112), 7, 70f);
        return state;
    }

    private static void WriteRestingVehicle(Span<byte> record, uint id, float x)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(record, id);
        BinaryPrimitives.WriteSingleLittleEndian(record[4..], x);
        BinaryPrimitives.WriteSingleLittleEndian(record[8..], 0.85f);
        BinaryPrimitives.WriteSingleLittleEndian(record[12..], 28f);
        BinaryPrimitives.WriteSingleLittleEndian(record[28..], 1f);
        for (var w = 0; w < 4; w++)
        {
            var wheel = record[(56 + (13 * w))..];
            BinaryPrimitives.WriteSingleLittleEndian(wheel[8..], 0.109f);
            wheel[12] = 1;
        }
    }

    /// <summary>An input command's 17 bytes (015's contracts/input-command-format.md#layout), written independently of the codec.</summary>
    private static byte[] CommandBytes(InputCommand command)
    {
        var bytes = new byte[17];
        bytes[0] = 0x49;
        bytes[1] = 1;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(2), command.Sequence);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(6), command.ClientStep);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(10), (ushort)command.Buttons);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12), command.AimYaw);
        BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(14), command.AimPitch);
        bytes[16] = command.WeaponSlot;
        return bytes;
    }

    /// <summary>The header's 32-byte <c>release</c> field: the ASCII release, then zero bytes.</summary>
    private static byte[] ReleaseField(string release)
    {
        var field = new byte[32];
        Encoding.ASCII.GetBytes(release).CopyTo(field, 0);
        return field;
    }

    /// <summary>The names of the committed 015 streams, <c>simcore/streams/*.mmrs</c>, in ordinal order.</summary>
    private static string[] CommittedStreamNames() =>
        Directory.GetFiles(RepoPaths.Combine("simcore", "streams"), "*.mmrs")
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .Order(StringComparer.Ordinal)
            .ToArray();

    /// <summary>A type of the core's own assembly or of the BCL, an array or generic of such types included.</summary>
    private static bool IsCoreOrBcl(Type type)
    {
        if (type.HasElementType)
        {
            return IsCoreOrBcl(type.GetElementType()!);
        }

        if (type.IsGenericType && !type.GetGenericArguments().All(IsCoreOrBcl))
        {
            return false;
        }

        var assembly = type.Assembly;
        return assembly == typeof(RecordedStream).Assembly || assembly.GetName().Name!.StartsWith("System", StringComparison.Ordinal);
    }

    private static uint F(float value) => BitConverter.SingleToUInt32Bits(value);

    private static ushort U16(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset));

    private static uint U32(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));

    private static ulong U64(byte[] bytes, int offset) => BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(offset));
}
