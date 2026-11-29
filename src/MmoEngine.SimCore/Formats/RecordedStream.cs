using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO.Hashing;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Vehicles;

namespace MmoEngine.SimCore.Formats;

/// <summary>
/// One step of a recorded stream: its step number, its character commands (character index ascending, at
/// most one per character), its vehicle commands (016: vehicle index ascending, at most one per vehicle), the
/// full state hash expected after it (FR-022) and, for a version 2 stream, the version 1 part hash expected
/// after it (specs/016-vehicle-physics-selection/contracts/vehicle-formats.md#steps-block).
/// </summary>
public sealed record RecordedStep(uint Step, RecordedCommand[] Commands, RecordedVehicleCommand[] VehicleCommands, ulong ExpectedHash, ulong ExpectedV1PartHash)
{
    /// <summary>
    /// 015's shape, kept for every version 1 caller: no vehicle command and an <see cref="ExpectedV1PartHash"/>
    /// of 0 (contracts/vehicle-formats.md#api).
    /// </summary>
    public RecordedStep(uint step, RecordedCommand[] commands, ulong expectedHash)
        : this(step, commands, [], expectedHash, 0)
    {
    }
}

/// <summary>
/// One recorded vehicle command of a version 2 stream (016): the vehicle's index in the world's vehicle list
/// (ascending vehicle ID) and the command as decoded, not validated.
/// </summary>
public readonly record struct RecordedVehicleCommand(ushort VehicleIndex, InputCommand Command);

/// <summary>
/// One recorded input command: the character's index in the world's character list (ascending character
/// ID) and the command as decoded, not validated.
/// </summary>
public readonly record struct RecordedCommand(byte CharacterIndex, InputCommand Command);

/// <summary>
/// A recorded stream, <c>MMRS</c> (FR-022, specs/015-shared-simulation-core/contracts/recorded-stream-format.md):
/// one case of the agreement suite, with the rules revision, the step rate, the seed, the match salt, the
/// collision data's checksum, the configuration, the initial state, and every step's commands and expected
/// hash. Version 1 is 015's format, unchanged; version 2 (016, FR-014,
/// specs/016-vehicle-physics-selection/contracts/vehicle-formats.md#recorded-stream-version-2) adds the vehicle
/// rules revision, the engine identity, the vehicle config block, a canonical state version 2 initial state and
/// per step the vehicle commands and the version 1 part hash. Decoding and encoding are not on the tick path
/// and may allocate. A stream is immutable once built.
/// </summary>
public sealed class RecordedStream
{
    /// <summary>The newest version: what the version 2 encoder writes (016).</summary>
    public const ushort FormatVersion = 2;

    /// <summary>What the version 1 encoder writes: 015's streams, whose bytes stay unchanged (FR-015).</summary>
    public const ushort FormatVersionV1 = 1;

    /// <summary>The version 1 header's length in bytes.</summary>
    public const int HeaderLength = 64;

    /// <summary>The version 2 header's length in bytes.</summary>
    public const int HeaderLengthV2 = 116;

    /// <summary>
    /// The versions the decoder accepts, in ascending order: 1 (015's streams) and 2 (016's vehicle streams).
    /// It is immutable, so no caller can change what the decoder reads.
    /// </summary>
    public static readonly ImmutableArray<ushort> SupportedVersions = [FormatVersionV1, FormatVersion];

    /// <summary>The largest stream, 64 MiB, trailer included.</summary>
    public const long MaxFileLength = 64L * 1024 * 1024;

    /// <summary>The most step entries a stream holds, 2²⁰.</summary>
    private const uint MaxStepCount = 1u << 20;

    /// <summary>The longest config block, 64 KiB.</summary>
    private const uint MaxConfigLength = 65_536;

    /// <summary>The longest initial state, 1 MiB.</summary>
    private const uint MaxInitialStateLength = 1u << 20;

    /// <summary>The most characters a stream holds.</summary>
    private const ushort MaxCharacterCount = 64;

    /// <summary>The most vehicles a version 2 stream holds.</summary>
    private const ushort MaxVehicleCount = 256;

    /// <summary>The longest vehicle config block, 64 KiB.</summary>
    private const uint MaxVehicleConfigLength = 65_536;

    /// <summary>The step rate's range, in Hz.</summary>
    private const ushort MinStepHz = 20;
    private const ushort MaxStepHz = 60;

    private const string Format = "stream";
    private const int TrailerLength = 8;
    private const int MagicLength = 4;
    private const int VersionOffset = 4;
    private const int HeaderLengthOffset = 6;
    private const int RulesRevisionOffset = 8;
    private const int StepHzOffset = 12;
    private const int CharacterCountOffset = 14;
    private const int StepCountOffset = 16;
    private const int SeedOffset = 20;
    private const int MatchSaltOffset = 28;
    private const int CollisionChecksumOffset = 36;
    private const int ConfigLengthOffset = 44;
    private const int InitialStateLengthOffset = 48;
    private const int StepsLengthOffset = 52;
    private const int FileLengthOffset = 56;

    /// <summary>A step entry's <c>u32 step</c> and <c>u8 commandCount</c>.</summary>
    private const int StepEntryHeadLength = 5;

    /// <summary>A command's <c>u8 characterIndex</c> and its 17-byte input command.</summary>
    private const int CommandLength = 1 + InputCodec.EncodedSize;

    /// <summary>A step entry's <c>u64 expectedHash</c>.</summary>
    private const int ExpectedHashLength = 8;

    private const int StateCharacterCountOffset = 4;

    // The version 2 header (contracts/vehicle-formats.md#header-116-bytes).
    private const int V2RulesRevisionOffset = 8;
    private const int V2VehicleRulesRevisionOffset = 12;
    private const int V2StepHzOffset = 16;
    private const int V2CharacterCountOffset = 18;
    private const int V2VehicleCountOffset = 20;
    private const int V2EngineOffset = 22;
    private const int V2ReleaseLengthOffset = 23;
    private const int V2ReleaseOffset = 24;
    private const int V2EngineFingerprintOffset = 56;
    private const int V2StepCountOffset = 64;
    private const int V2SeedOffset = 68;
    private const int V2MatchSaltOffset = 76;
    private const int V2CollisionChecksumOffset = 84;
    private const int V2ConfigLengthOffset = 92;
    private const int V2VehicleConfigLengthOffset = 96;
    private const int V2InitialStateLengthOffset = 100;
    private const int V2StepsLengthOffset = 104;
    private const int V2FileLengthOffset = 108;

    /// <summary>The <c>release</c> field's length: up to 32 printable ASCII bytes, then zero bytes.</summary>
    private const int ReleaseFieldLength = 32;

    /// <summary>The lowest and highest byte a release may hold (<c>!</c> and <c>~</c>).</summary>
    private const byte FirstPrintable = 0x21;
    private const byte LastPrintable = 0x7E;

    /// <summary>A version 2 step entry's <c>u16 vehicleCommandCount</c>.</summary>
    private const int VehicleCommandCountLength = 2;

    /// <summary>A vehicle command's <c>u16 vehicleIndex</c> and its 17-byte input command.</summary>
    private const int VehicleCommandLength = 2 + InputCodec.EncodedSize;

    /// <summary>A version 2 step entry's <c>u64 expectedV1PartHash</c>.</summary>
    private const int ExpectedV1PartHashLength = 8;

    private readonly SimConfig _config;
    private readonly VehicleConfig? _vehicleConfig;
    private readonly byte[] _initialState;

    /// <summary>
    /// A version 1 stream from its parts, 015's constructor. <see cref="CharacterCount"/> comes from the
    /// initial state's header (0 when the state is shorter than its header, which <see cref="Encode"/> then
    /// refuses). The configuration and the initial state are copied, so later changes to the arguments do not
    /// reach the stream.
    /// </summary>
    /// <exception cref="ArgumentNullException">The configuration, the steps, or a step or its commands is null.</exception>
    /// <exception cref="ArgumentException">A step has a vehicle command or a non-zero <see cref="RecordedStep.ExpectedV1PartHash"/>, which only version 2 carries.</exception>
    public RecordedStream(
        uint rulesRevision,
        int stepHz,
        ulong seed,
        ulong matchSalt,
        ulong collisionChecksum,
        SimConfig config,
        ReadOnlyMemory<byte> initialState,
        IReadOnlyList<RecordedStep> steps)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(steps);
        var copied = CopySteps(steps);
        for (var i = 0; i < copied.Length; i++)
        {
            if (copied[i].VehicleCommands.Length != 0 || copied[i].ExpectedV1PartHash != 0)
            {
                throw new ArgumentException(
                    string.Create(CultureInfo.InvariantCulture, $"Step {copied[i].Step} has vehicle commands or a version 1 part hash; only a version 2 stream carries them."),
                    nameof(steps));
            }
        }

        Version = FormatVersionV1;
        RulesRevision = rulesRevision;
        StepHz = stepHz;
        Seed = seed;
        MatchSalt = matchSalt;
        CollisionChecksum = collisionChecksum;
        _config = config.Clone();
        _initialState = initialState.ToArray();
        CharacterCount = ReadCharacterCount(_initialState);
        Steps = copied;
    }

    /// <summary>
    /// A version 2 stream from its parts (016, contracts/vehicle-formats.md#api): the vehicle rules revision,
    /// the engine identity and the vehicle configuration are the header's and the vehicle config block's.
    /// <see cref="CharacterCount"/> and <see cref="VehicleCount"/> come from the initial state (each 0 when the
    /// state is too short to hold it, which <see cref="Encode"/> then refuses). The configuration, the vehicle
    /// configuration and the initial state are copied, so later changes to the arguments do not reach the
    /// stream.
    /// </summary>
    /// <exception cref="ArgumentNullException">The configuration, the vehicle configuration, the steps, or a step or its commands is null.</exception>
    /// <exception cref="ArgumentException">The engine identity is <c>default</c>, which names no engine.</exception>
    public RecordedStream(
        uint rulesRevision,
        uint vehicleRulesRevision,
        EngineIdentity engine,
        int stepHz,
        ulong seed,
        ulong matchSalt,
        ulong collisionChecksum,
        SimConfig config,
        VehicleConfig vehicleConfig,
        ReadOnlyMemory<byte> initialState,
        IReadOnlyList<RecordedStep> steps)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(vehicleConfig);
        ArgumentNullException.ThrowIfNull(steps);
        if (engine.Release is null)
        {
            throw new ArgumentException("A version 2 stream names the engine it was recorded with; the default identity names none.", nameof(engine));
        }

        var copied = CopySteps(steps);
        Version = FormatVersion;
        RulesRevision = rulesRevision;
        VehicleRulesRevision = vehicleRulesRevision;
        Engine = engine;
        StepHz = stepHz;
        Seed = seed;
        MatchSalt = matchSalt;
        CollisionChecksum = collisionChecksum;
        _config = config.Clone();
        _vehicleConfig = vehicleConfig.Clone();
        _initialState = initialState.ToArray();
        CharacterCount = ReadCharacterCount(_initialState);
        VehicleCount = ReadVehicleCount(_initialState);
        Steps = copied;
    }

    /// <summary>The file's first four bytes, ASCII <c>MMRS</c>.</summary>
    public static ReadOnlySpan<byte> Magic => "MMRS"u8;

    /// <summary>The format version: 1 for a stream built with 015's constructor or decoded from version 1, else 2.</summary>
    public ushort Version { get; }

    /// <summary>The <c>SimCoreVersion.RulesRevision</c> the stream was recorded with.</summary>
    public uint RulesRevision { get; }

    /// <summary>The <c>SimCoreVersion.VehicleRulesRevision</c> a version 2 stream was recorded with; 0 for version 1.</summary>
    public uint VehicleRulesRevision { get; }

    /// <summary>The engine a version 2 stream was recorded with; <c>default</c> for version 1.</summary>
    public EngineIdentity Engine { get; }

    /// <summary>The step rate, equal to the configuration's <c>stepRateHz</c>.</summary>
    public int StepHz { get; }

    /// <summary>The number of characters, from the initial state's header.</summary>
    public int CharacterCount { get; }

    /// <summary>The number of vehicles, from a version 2 initial state's <c>vehicleCount</c>; 0 for version 1.</summary>
    public int VehicleCount { get; }

    /// <summary>The seed the stream's commands were generated from; 0 for a scenario with no seed.</summary>
    public ulong Seed { get; }

    /// <summary>The match salt given to the world with the initial state.</summary>
    public ulong MatchSalt { get; }

    /// <summary>The trailer checksum of the collision data the stream was recorded against.</summary>
    public ulong CollisionChecksum { get; }

    /// <summary>The configuration. Each read returns a new deep copy, so no caller can change the stream's.</summary>
    public SimConfig Config => _config.Clone();

    /// <summary>
    /// A version 2 stream's vehicle configuration, a new deep copy on each read; null for version 1.
    /// </summary>
    public VehicleConfig? VehicleConfig => _vehicleConfig?.Clone();

    /// <summary>The initial state's canonical bytes, with no events.</summary>
    public ReadOnlyMemory<byte> InitialState => _initialState;

    /// <summary>The steps, in order.</summary>
    public IReadOnlyList<RecordedStep> Steps { get; }


    /// <summary>
    /// Decodes a stream of version 1 or 2 and throws <see cref="CoreFormatException"/> at the first failure.
    /// Checks 1 and 2 are shared: the magic, then the version, read before any length, so another version is
    /// refused as such whatever its length; a version not in <see cref="SupportedVersions"/> is
    /// <c>UnsupportedVersion</c> at offset 4, <c>unsupported version 3; this reader supports versions 1 and 2</c>.
    /// A version 1 stream then runs 015's checks 3 to 12 of contracts/recorded-stream-format.md#decoding
    /// unchanged: 3 and 4, the header length and the actual length against <c>fileLength</c>; 5, the header
    /// limits (<c>fileLength</c>, <c>configLength</c>, <c>initialStateLength</c>, <c>characterCount</c>,
    /// <c>stepCount</c>); 6, the block lengths against <c>fileLength</c> in checked <c>u64</c>; 7, the checksum;
    /// 8, <c>stepHz</c> in [20, 60]; 9, the config block, with format <c>stream</c>, base 64 and the prefix
    /// <c>config.</c>; 10, <c>stepHz</c> against the config's <c>stepRateHz</c>; 11, the initial state's
    /// byte-only checks with base <c>64 + configLength</c> and the prefix <c>initialState.</c>, then its
    /// <c>characterCount</c> against the header's; 12, each step entry in order: its number against the initial
    /// state's step S₀ (S₀ + i + 1), its <c>commandCount</c> against <c>characterCount</c>, each command's
    /// <c>characterIndex</c> (below <c>characterCount</c>, strictly ascending) and then its input through
    /// <see cref="InputCodec.TryDecode"/>, whose refusal is re-reported with format <c>stream</c>, its file
    /// offset and the field <c>steps[i].commands[c].input.&lt;field&gt;</c>; and the entries fill the block
    /// exactly. A version 2 stream runs checks 3 to 13 of
    /// specs/016-vehicle-physics-selection/contracts/vehicle-formats.md#decoding, in order (see
    /// <see cref="DecodeV2"/>).
    /// </summary>
    /// <remarks>
    /// The frame checks read only the header, with <see cref="BinaryPrimitives"/>, and allocate nothing, so a
    /// hostile header cannot force a large allocation or make the decoder hash past the end. After the block
    /// lengths are checked every block lies inside the content, so the later checks slice it directly. The step
    /// list grows with the entries actually present and is never sized from <c>stepCount</c>, and no stream is
    /// constructed before every check passes, so the decoder never returns a partial stream.
    /// </remarks>
    /// <exception cref="CoreFormatException">The stream is refused.</exception>
    public static RecordedStream Decode(ReadOnlySpan<byte> bytes)
    {
        var version = CheckMagicAndVersion(bytes);
        return version == FormatVersionV1 ? DecodeV1(bytes) : DecodeV2(bytes);
    }

    /// <summary>
    /// Writes the stream in its own version: a version 1 stream with 015's encoder, which writes
    /// <see cref="FormatVersionV1"/>, and a version 2 stream with the version 2 encoder, which writes
    /// <see cref="FormatVersion"/>. Each writes the header, with the block lengths and <c>fileLength</c>
    /// computed, the blocks, the step entries and the trailer, then decodes its own output, so it throws
    /// exactly what <see cref="Decode"/> would.
    /// </summary>
    /// <exception cref="ConfigValidationException">The configuration or the vehicle configuration breaks a shape rule, so its block cannot be written.</exception>
    /// <exception cref="InvalidOperationException">A value does not fit its field: the step rate, a step's command count, or the file's length.</exception>
    /// <exception cref="CoreFormatException">The decoder refuses the written stream.</exception>
    public byte[] Encode() => Version == FormatVersionV1 ? EncodeV1() : EncodeV2();

    // ------------------------------------------------------------------------------- version 1

    /// <summary>015's checks 3 to 12 on a stream whose magic and version (1) are checked.</summary>
    private static RecordedStream DecodeV1(ReadOnlySpan<byte> bytes)
    {
        var header = CheckFrameV1(bytes);
        var content = bytes[..(bytes.Length - TrailerLength)];

        // 8: the step rate.
        CheckStepHz(header.StepHz, StepHzOffset);

        // 9: the config block.
        var configStart = HeaderLength;
        var config = ConfigBlock.Decode(content.Slice(configStart, header.ConfigLength), Format, configStart, "config.");

        // 10: the step rate against the config's.
        CheckStepHzAgainstConfig(header.StepHz, config, StepHzOffset);

        // 11: the initial state's byte-only checks, then its character count against the header's.
        var stateStart = configStart + header.ConfigLength;
        var stateBytes = content.Slice(stateStart, header.InitialStateLength);
        var initialState = StateSerializer.ReadLoaded(stateBytes, StateErrorContext.StreamInitialState(stateStart));
        CheckStateCharacterCount(stateBytes, stateStart, header.CharacterCount);

        // 12: the step entries.
        var stepsStart = stateStart + header.InitialStateLength;
        var steps = ParseSteps(content.Slice(stepsStart, header.StepsLength), stepsStart, header.StepCount, initialState.Step, header.CharacterCount, -1);

        return new RecordedStream(header.RulesRevision, header.StepHz, header.Seed, header.MatchSalt, header.CollisionChecksum, config, stateBytes.ToArray(), steps);
    }

    /// <summary>015's encoder: the version 1 header, which carries <see cref="FormatVersionV1"/>, never <see cref="FormatVersion"/>.</summary>
    private byte[] EncodeV1()
    {
        CheckStepHzFits();
        var configBlock = ConfigBlock.Encode(_config);
        long stepsLength = 0;
        foreach (var step in Steps)
        {
            CheckCommandCountFits(step);
            stepsLength += StepEntryHeadLength + (CommandLength * (long)step.Commands.Length) + ExpectedHashLength;
        }

        var fileLength = HeaderLength + (long)configBlock.Length + _initialState.Length + stepsLength + TrailerLength;
        CheckFileLengthFits(fileLength);

        var file = new byte[fileLength];
        var span = file.AsSpan();
        Magic.CopyTo(span);
        BinaryPrimitives.WriteUInt16LittleEndian(span[VersionOffset..], FormatVersionV1);
        BinaryPrimitives.WriteUInt16LittleEndian(span[HeaderLengthOffset..], HeaderLength);
        BinaryPrimitives.WriteUInt32LittleEndian(span[RulesRevisionOffset..], RulesRevision);
        BinaryPrimitives.WriteUInt16LittleEndian(span[StepHzOffset..], (ushort)StepHz);
        BinaryPrimitives.WriteUInt16LittleEndian(span[CharacterCountOffset..], (ushort)CharacterCount);
        BinaryPrimitives.WriteUInt32LittleEndian(span[StepCountOffset..], (uint)Steps.Count);
        BinaryPrimitives.WriteUInt64LittleEndian(span[SeedOffset..], Seed);
        BinaryPrimitives.WriteUInt64LittleEndian(span[MatchSaltOffset..], MatchSalt);
        BinaryPrimitives.WriteUInt64LittleEndian(span[CollisionChecksumOffset..], CollisionChecksum);
        BinaryPrimitives.WriteUInt32LittleEndian(span[ConfigLengthOffset..], (uint)configBlock.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(span[InitialStateLengthOffset..], (uint)_initialState.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(span[StepsLengthOffset..], (uint)stepsLength);
        BinaryPrimitives.WriteUInt64LittleEndian(span[FileLengthOffset..], (ulong)fileLength);

        var offset = HeaderLength;
        configBlock.CopyTo(span[offset..]);
        offset += configBlock.Length;
        _initialState.CopyTo(span[offset..]);
        offset += _initialState.Length;

        foreach (var step in Steps)
        {
            offset = WriteStepHead(span, offset, step);
            BinaryPrimitives.WriteUInt64LittleEndian(span[offset..], step.ExpectedHash);
            offset += ExpectedHashLength;
        }

        BinaryPrimitives.WriteUInt64LittleEndian(span[offset..], XxHash64.HashToUInt64(span[..offset], 0));
        Decode(file);
        return file;
    }

    /// <summary>
    /// 015's checks 3 to 7 of #decoding on a version 1 stream: the header length, the actual length against
    /// <c>fileLength</c>, the header limits, the block lengths against <c>fileLength</c>, and the trailer.
    /// They read only the header, so a file whose blocks disagree with its length is refused before it is
    /// hashed. Returns the header's values; the blocks then fill the file exactly.
    /// </summary>
    private static Header CheckFrameV1(ReadOnlySpan<byte> bytes)
    {
        var length = (ulong)bytes.Length;

        // 3: the header length, then the whole header.
        CheckHeaderLength(bytes, HeaderLength, FormatVersionV1);

        // 4: the actual length against fileLength.
        var fileLength = BinaryPrimitives.ReadUInt64LittleEndian(bytes[FileLengthOffset..]);
        CheckActualLength(length, fileLength);

        // 5: the header limits, in the contract's order: fileLength, configLength, initialStateLength,
        // characterCount, stepCount.
        if (fileLength > MaxFileLength)
        {
            throw Above(FileLengthOffset, "fileLength", fileLength, MaxFileLength);
        }

        var configLength = BinaryPrimitives.ReadUInt32LittleEndian(bytes[ConfigLengthOffset..]);
        if (configLength > MaxConfigLength)
        {
            throw Above(ConfigLengthOffset, "configLength", configLength, MaxConfigLength);
        }

        var initialStateLength = BinaryPrimitives.ReadUInt32LittleEndian(bytes[InitialStateLengthOffset..]);
        if (initialStateLength > MaxInitialStateLength)
        {
            throw Above(InitialStateLengthOffset, "initialStateLength", initialStateLength, MaxInitialStateLength);
        }

        var characterCount = BinaryPrimitives.ReadUInt16LittleEndian(bytes[CharacterCountOffset..]);
        CheckCount(CharacterCountOffset, "characterCount", characterCount, MaxCharacterCount);
        var stepCount = BinaryPrimitives.ReadUInt32LittleEndian(bytes[StepCountOffset..]);
        CheckCount(StepCountOffset, "stepCount", stepCount, MaxStepCount);

        // 6: the blocks fill the file exactly, summed in checked u64.
        var stepsLength = BinaryPrimitives.ReadUInt32LittleEndian(bytes[StepsLengthOffset..]);
        var blocksNeed = checked((ulong)HeaderLength + configLength + initialStateLength + stepsLength + TrailerLength);
        CheckBlocksFill(blocksNeed, fileLength, FileLengthOffset);

        // 7: the trailer. fileLength equals the length, which is at least the 64-byte header.
        CheckTrailer(bytes);

        // Check 5 bounds the block lengths and check 6 makes them fill the file, so each fits an int.
        return new Header(
            BinaryPrimitives.ReadUInt32LittleEndian(bytes[RulesRevisionOffset..]),
            BinaryPrimitives.ReadUInt16LittleEndian(bytes[StepHzOffset..]),
            characterCount,
            stepCount,
            BinaryPrimitives.ReadUInt64LittleEndian(bytes[SeedOffset..]),
            BinaryPrimitives.ReadUInt64LittleEndian(bytes[MatchSaltOffset..]),
            BinaryPrimitives.ReadUInt64LittleEndian(bytes[CollisionChecksumOffset..]),
            (int)configLength,
            (int)initialStateLength,
            (int)stepsLength);
    }

    // ------------------------------------------------------------------------------- version 2

    /// <summary>
    /// Checks 3 to 13 of contracts/vehicle-formats.md#decoding on a stream whose magic and version (2) are
    /// checked: 3 to 7, the frame (<see cref="CheckFrameV2"/>); 8, <c>stepHz</c> in [20, 60], <c>engine</c> a
    /// known code, <c>releaseLength</c> in [1, 32], each release byte printable and every later byte zero; 9, the
    /// config block (015's check 9, base 116, prefix <c>config.</c>); 10, the vehicle config block's structure
    /// (prefix <c>vehicleConfig.</c>); 11, <c>stepHz</c> against the config's <c>stepRateHz</c>; 12, the initial
    /// state's byte-only checks of canonical state version 2 (prefix <c>initialState.</c>), then its
    /// <c>characterCount</c> and <c>vehicleCount</c> against the header's; 13, each step entry: its number,
    /// <c>commandCount</c> and character commands as version 1's, then <c>vehicleCommandCount</c> (at most
    /// <c>vehicleCount</c>) and each vehicle command's <c>vehicleIndex</c> (below <c>vehicleCount</c>, strictly
    /// ascending) and input, then both expected hashes; and the entries fill the block exactly. The vehicle
    /// rules revision is not range-checked here: opening the stream refuses one other than the core's.
    /// </summary>
    private static RecordedStream DecodeV2(ReadOnlySpan<byte> bytes)
    {
        var header = CheckFrameV2(bytes);
        var content = bytes[..(bytes.Length - TrailerLength)];

        // 8: the step rate, the engine code and the release.
        CheckStepHz(header.StepHz, V2StepHzOffset);
        var engine = ReadEngine(bytes);

        // 9: the config block.
        var configStart = HeaderLengthV2;
        var config = ConfigBlock.Decode(content.Slice(configStart, header.ConfigLength), Format, configStart, "config.");

        // 10: the vehicle config block.
        var vehicleConfigStart = configStart + header.ConfigLength;
        var vehicleConfig = VehicleConfigBlock.Decode(content.Slice(vehicleConfigStart, header.VehicleConfigLength), Format, vehicleConfigStart, "vehicleConfig.");

        // 11: the step rate against the config's.
        CheckStepHzAgainstConfig(header.StepHz, config, V2StepHzOffset);

        // 12: the initial state's byte-only checks, then its character and vehicle counts against the header's.
        var stateStart = vehicleConfigStart + header.VehicleConfigLength;
        var stateBytes = content.Slice(stateStart, header.InitialStateLength);
        var initialState = StateSerializer.ReadLoaded(stateBytes, StateErrorContext.StreamInitialState(stateStart), 2);
        CheckStateCharacterCount(stateBytes, stateStart, header.CharacterCount);
        var vehicleCountOffset = StateSerializer.V1PartLength(stateBytes);
        var stateVehicleCount = BinaryPrimitives.ReadUInt16LittleEndian(stateBytes[vehicleCountOffset..]);
        if (stateVehicleCount != header.VehicleCount)
        {
            throw new CoreFormatException(new FormatError(
                Format,
                FormatErrorCode.Inconsistent,
                stateStart + vehicleCountOffset,
                "initialState.vehicleCount",
                string.Create(CultureInfo.InvariantCulture, $"{stateVehicleCount} is not the header's vehicleCount {header.VehicleCount}")));
        }

        // 13: the step entries.
        var stepsStart = stateStart + header.InitialStateLength;
        var steps = ParseSteps(content.Slice(stepsStart, header.StepsLength), stepsStart, header.StepCount, initialState.Step, header.CharacterCount, header.VehicleCount);

        return new RecordedStream(
            header.RulesRevision,
            header.VehicleRulesRevision,
            engine,
            header.StepHz,
            header.Seed,
            header.MatchSalt,
            header.CollisionChecksum,
            config,
            vehicleConfig,
            stateBytes.ToArray(),
            steps);
    }

    /// <summary>
    /// The version 2 encoder: the 116-byte header, which carries <see cref="FormatVersion"/>, the vehicle rules
    /// revision, the counts, the engine code, the release zero-padded to 32 bytes and the fingerprint; then the
    /// config block, the vehicle config block, the initial state, the step entries of <c>23 + 18·C + 19·V</c>
    /// bytes and the trailer.
    /// </summary>
    private byte[] EncodeV2()
    {
        CheckStepHzFits();
        var configBlock = ConfigBlock.Encode(_config);
        var vehicleConfigBlock = VehicleConfigBlock.Encode(_vehicleConfig!);
        long stepsLength = 0;
        foreach (var step in Steps)
        {
            CheckCommandCountFits(step);
            if (step.VehicleCommands.Length > ushort.MaxValue)
            {
                throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Step {step.Step} has {step.VehicleCommands.Length} vehicle commands; the u16 vehicleCommandCount holds at most 65535."));
            }

            stepsLength += StepEntryHeadLength + (CommandLength * (long)step.Commands.Length)
                + VehicleCommandCountLength + (VehicleCommandLength * (long)step.VehicleCommands.Length)
                + ExpectedHashLength + ExpectedV1PartHashLength;
        }

        var fileLength = HeaderLengthV2 + (long)configBlock.Length + vehicleConfigBlock.Length + _initialState.Length + stepsLength + TrailerLength;
        CheckFileLengthFits(fileLength);

        var release = Engine.Release;
        var file = new byte[fileLength];
        var span = file.AsSpan();
        Magic.CopyTo(span);
        BinaryPrimitives.WriteUInt16LittleEndian(span[VersionOffset..], FormatVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(span[HeaderLengthOffset..], HeaderLengthV2);
        BinaryPrimitives.WriteUInt32LittleEndian(span[V2RulesRevisionOffset..], RulesRevision);
        BinaryPrimitives.WriteUInt32LittleEndian(span[V2VehicleRulesRevisionOffset..], VehicleRulesRevision);
        BinaryPrimitives.WriteUInt16LittleEndian(span[V2StepHzOffset..], (ushort)StepHz);
        BinaryPrimitives.WriteUInt16LittleEndian(span[V2CharacterCountOffset..], (ushort)CharacterCount);
        BinaryPrimitives.WriteUInt16LittleEndian(span[V2VehicleCountOffset..], (ushort)VehicleCount);
        span[V2EngineOffset] = (byte)Engine.Engine;
        span[V2ReleaseLengthOffset] = (byte)release.Length;
        for (var k = 0; k < release.Length; k++)
        {
            // EngineIdentity holds 1 to 32 printable ASCII characters, so each is one byte.
            span[V2ReleaseOffset + k] = (byte)release[k];
        }

        BinaryPrimitives.WriteUInt64LittleEndian(span[V2EngineFingerprintOffset..], Engine.Fingerprint);
        BinaryPrimitives.WriteUInt32LittleEndian(span[V2StepCountOffset..], (uint)Steps.Count);
        BinaryPrimitives.WriteUInt64LittleEndian(span[V2SeedOffset..], Seed);
        BinaryPrimitives.WriteUInt64LittleEndian(span[V2MatchSaltOffset..], MatchSalt);
        BinaryPrimitives.WriteUInt64LittleEndian(span[V2CollisionChecksumOffset..], CollisionChecksum);
        BinaryPrimitives.WriteUInt32LittleEndian(span[V2ConfigLengthOffset..], (uint)configBlock.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(span[V2VehicleConfigLengthOffset..], (uint)vehicleConfigBlock.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(span[V2InitialStateLengthOffset..], (uint)_initialState.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(span[V2StepsLengthOffset..], (uint)stepsLength);
        BinaryPrimitives.WriteUInt64LittleEndian(span[V2FileLengthOffset..], (ulong)fileLength);

        var offset = HeaderLengthV2;
        configBlock.CopyTo(span[offset..]);
        offset += configBlock.Length;
        vehicleConfigBlock.CopyTo(span[offset..]);
        offset += vehicleConfigBlock.Length;
        _initialState.CopyTo(span[offset..]);
        offset += _initialState.Length;

        foreach (var step in Steps)
        {
            offset = WriteStepHead(span, offset, step);
            BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], (ushort)step.VehicleCommands.Length);
            offset += VehicleCommandCountLength;
            foreach (var command in step.VehicleCommands)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(span[offset..], command.VehicleIndex);
                InputCodec.TryEncode(command.Command, span[(offset + 2)..]);
                offset += VehicleCommandLength;
            }

            BinaryPrimitives.WriteUInt64LittleEndian(span[offset..], step.ExpectedHash);
            offset += ExpectedHashLength;
            BinaryPrimitives.WriteUInt64LittleEndian(span[offset..], step.ExpectedV1PartHash);
            offset += ExpectedV1PartHashLength;
        }

        BinaryPrimitives.WriteUInt64LittleEndian(span[offset..], XxHash64.HashToUInt64(span[..offset], 0));
        Decode(file);
        return file;
    }

    /// <summary>
    /// Checks 3 to 7 of contracts/vehicle-formats.md#decoding on a version 2 stream. 3: <c>headerLength</c> is
    /// 116 (<c>Inconsistent</c> at 6), then at least 116 bytes (<c>Truncated</c>, field <c>header</c>). 4: the
    /// actual length against <c>fileLength</c> at 108. 5: the limits in the contract's order, <c>fileLength</c>
    /// ≤ 64 MiB (108), <c>configLength</c> (92) and <c>vehicleConfigLength</c> (96) ≤ 65,536,
    /// <c>initialStateLength</c> ≤ 1 MiB (100), <c>characterCount</c> ≤ 64 (18), <c>vehicleCount</c> ≤ 256 (20),
    /// <c>stepCount</c> in [1, 2²⁰] (64), each above its limit <c>Oversized</c>, and then both entity counts 0,
    /// <c>OutOfRange</c> at 18, field <c>characterCount</c>. 6: the block lengths sum to <c>fileLength</c> in
    /// checked <c>u64</c>. 7: the trailer. They read only the header and allocate nothing.
    /// </summary>
    private static HeaderV2 CheckFrameV2(ReadOnlySpan<byte> bytes)
    {
        var length = (ulong)bytes.Length;

        // 3: the header length, then the whole header.
        CheckHeaderLength(bytes, HeaderLengthV2, FormatVersion);

        // 4: the actual length against fileLength.
        var fileLength = BinaryPrimitives.ReadUInt64LittleEndian(bytes[V2FileLengthOffset..]);
        CheckActualLength(length, fileLength);

        // 5: the header limits.
        if (fileLength > MaxFileLength)
        {
            throw Above(V2FileLengthOffset, "fileLength", fileLength, MaxFileLength);
        }

        var configLength = BinaryPrimitives.ReadUInt32LittleEndian(bytes[V2ConfigLengthOffset..]);
        if (configLength > MaxConfigLength)
        {
            throw Above(V2ConfigLengthOffset, "configLength", configLength, MaxConfigLength);
        }

        var vehicleConfigLength = BinaryPrimitives.ReadUInt32LittleEndian(bytes[V2VehicleConfigLengthOffset..]);
        if (vehicleConfigLength > MaxVehicleConfigLength)
        {
            throw Above(V2VehicleConfigLengthOffset, "vehicleConfigLength", vehicleConfigLength, MaxVehicleConfigLength);
        }

        var initialStateLength = BinaryPrimitives.ReadUInt32LittleEndian(bytes[V2InitialStateLengthOffset..]);
        if (initialStateLength > MaxInitialStateLength)
        {
            throw Above(V2InitialStateLengthOffset, "initialStateLength", initialStateLength, MaxInitialStateLength);
        }

        var characterCount = BinaryPrimitives.ReadUInt16LittleEndian(bytes[V2CharacterCountOffset..]);
        if (characterCount > MaxCharacterCount)
        {
            throw Above(V2CharacterCountOffset, "characterCount", characterCount, MaxCharacterCount);
        }

        var vehicleCount = BinaryPrimitives.ReadUInt16LittleEndian(bytes[V2VehicleCountOffset..]);
        if (vehicleCount > MaxVehicleCount)
        {
            throw Above(V2VehicleCountOffset, "vehicleCount", vehicleCount, MaxVehicleCount);
        }

        var stepCount = BinaryPrimitives.ReadUInt32LittleEndian(bytes[V2StepCountOffset..]);
        CheckCount(V2StepCountOffset, "stepCount", stepCount, MaxStepCount);
        if (characterCount == 0 && vehicleCount == 0)
        {
            throw new CoreFormatException(new FormatError(
                Format,
                FormatErrorCode.OutOfRange,
                V2CharacterCountOffset,
                "characterCount",
                "characterCount and vehicleCount are both 0; a stream holds at least one character or vehicle"));
        }

        // 6: the blocks fill the file exactly, summed in checked u64.
        var stepsLength = BinaryPrimitives.ReadUInt32LittleEndian(bytes[V2StepsLengthOffset..]);
        var blocksNeed = checked((ulong)HeaderLengthV2 + configLength + vehicleConfigLength + initialStateLength + stepsLength + TrailerLength);
        CheckBlocksFill(blocksNeed, fileLength, V2FileLengthOffset);

        // 7: the trailer. fileLength equals the length, which is at least the 116-byte header.
        CheckTrailer(bytes);

        // Check 5 bounds the block lengths and check 6 makes them fill the file, so each fits an int.
        return new HeaderV2(
            BinaryPrimitives.ReadUInt32LittleEndian(bytes[V2RulesRevisionOffset..]),
            BinaryPrimitives.ReadUInt32LittleEndian(bytes[V2VehicleRulesRevisionOffset..]),
            BinaryPrimitives.ReadUInt16LittleEndian(bytes[V2StepHzOffset..]),
            characterCount,
            vehicleCount,
            stepCount,
            BinaryPrimitives.ReadUInt64LittleEndian(bytes[V2SeedOffset..]),
            BinaryPrimitives.ReadUInt64LittleEndian(bytes[V2MatchSaltOffset..]),
            BinaryPrimitives.ReadUInt64LittleEndian(bytes[V2CollisionChecksumOffset..]),
            (int)configLength,
            (int)vehicleConfigLength,
            (int)initialStateLength,
            (int)stepsLength);
    }

    /// <summary>
    /// Check 8 after <c>stepHz</c>: the engine code is a member of <see cref="EngineCode"/> (<c>OutOfRange</c>
    /// at 22, field <c>engine</c>); <c>releaseLength</c> is in [1, 32] (<c>OutOfRange</c> at 23); each of the
    /// release's first <c>releaseLength</c> bytes is printable, 0x21 to 0x7E (<c>OutOfRange</c> at 24 + k, field
    /// <c>release</c>), and every later byte of the 32 is zero (<c>Inconsistent</c> at 24 + k, field
    /// <c>release</c>). Returns the identity the header names.
    /// </summary>
    private static EngineIdentity ReadEngine(ReadOnlySpan<byte> bytes)
    {
        var code = bytes[V2EngineOffset];
        if (!Enum.IsDefined((EngineCode)code))
        {
            throw new CoreFormatException(new FormatError(
                Format,
                FormatErrorCode.OutOfRange,
                V2EngineOffset,
                "engine",
                string.Create(CultureInfo.InvariantCulture, $"engine code {code} is not a known engine")));
        }

        var releaseLength = bytes[V2ReleaseLengthOffset];
        if (releaseLength is < 1 or > ReleaseFieldLength)
        {
            throw new CoreFormatException(new FormatError(
                Format,
                FormatErrorCode.OutOfRange,
                V2ReleaseLengthOffset,
                "releaseLength",
                string.Create(CultureInfo.InvariantCulture, $"{releaseLength} is outside [1, {ReleaseFieldLength}]")));
        }

        var field = bytes.Slice(V2ReleaseOffset, ReleaseFieldLength);
        var release = new char[releaseLength];
        for (var k = 0; k < ReleaseFieldLength; k++)
        {
            var value = field[k];
            if (k < releaseLength)
            {
                if (value is < FirstPrintable or > LastPrintable)
                {
                    throw new CoreFormatException(new FormatError(
                        Format,
                        FormatErrorCode.OutOfRange,
                        V2ReleaseOffset + k,
                        "release",
                        string.Create(CultureInfo.InvariantCulture, $"byte 0x{value:X2} at release[{k}] is not printable ASCII (0x21 to 0x7E)")));
                }

                release[k] = (char)value;
            }
            else if (value != 0)
            {
                throw new CoreFormatException(new FormatError(
                    Format,
                    FormatErrorCode.Inconsistent,
                    V2ReleaseOffset + k,
                    "release",
                    string.Create(CultureInfo.InvariantCulture, $"byte 0x{value:X2} at release[{k}] follows the {releaseLength}-byte release and is not 0")));
            }
        }

        return new EngineIdentity((EngineCode)code, new string(release), BinaryPrimitives.ReadUInt64LittleEndian(bytes[V2EngineFingerprintOffset..]));
    }

    // ------------------------------------------------------------------------------- shared checks

    /// <summary>
    /// Checks 1 and 2, shared by both versions: at least 4 bytes and the magic <c>MMRS</c>; at least 6 bytes and
    /// a version in <see cref="SupportedVersions"/>, checked before any length. Returns the version.
    /// </summary>
    private static ushort CheckMagicAndVersion(ReadOnlySpan<byte> bytes)
    {
        var length = (ulong)bytes.Length;

        // 1: the magic.
        if (bytes.Length < MagicLength)
        {
            throw Error(FormatErrorCode.Truncated, bytes.Length, "magic", FormatDetail.ExpectedLength, MagicLength, length);
        }

        if (!bytes[..MagicLength].SequenceEqual(Magic))
        {
            throw new CoreFormatException(new FormatError(Format, FormatErrorCode.UnknownMagic, 0, "magic", FrameText.WrongMagic(bytes[..MagicLength], Magic, "MMRS")));
        }

        // 2: the version.
        if (bytes.Length < HeaderLengthOffset)
        {
            throw Error(FormatErrorCode.Truncated, bytes.Length, "version", FormatDetail.ExpectedLength, HeaderLengthOffset, length);
        }

        var version = BinaryPrimitives.ReadUInt16LittleEndian(bytes[VersionOffset..]);
        if (!SupportedVersions.Contains(version))
        {
            throw new CoreFormatException(new FormatError(
                Format,
                FormatErrorCode.UnsupportedVersion,
                VersionOffset,
                "version",
                FormatDetail.UnsupportedVersions,
                version,
                SupportedVersions[0],
                SupportedVersions[^1]));
        }

        return version;
    }

    /// <summary>
    /// The header length check of either version: at least 8 bytes (<c>Truncated</c> at the length, field
    /// <c>headerLength</c>), <c>headerLength</c> equal to the version's (<c>Inconsistent</c> at 6), then the
    /// whole header present (<c>Truncated</c> at the length, field <c>header</c>).
    /// </summary>
    private static void CheckHeaderLength(ReadOnlySpan<byte> bytes, int expected, int version)
    {
        var length = (ulong)bytes.Length;
        if (bytes.Length < RulesRevisionOffset)
        {
            throw Error(FormatErrorCode.Truncated, bytes.Length, "headerLength", FormatDetail.ExpectedLength, RulesRevisionOffset, length);
        }

        var headerLength = BinaryPrimitives.ReadUInt16LittleEndian(bytes[HeaderLengthOffset..]);
        if (headerLength != expected)
        {
            throw new CoreFormatException(new FormatError(Format, FormatErrorCode.Inconsistent, HeaderLengthOffset, "headerLength", FrameText.WrongHeaderLength(headerLength, expected, version)));
        }

        if (bytes.Length < expected)
        {
            throw Error(FormatErrorCode.Truncated, bytes.Length, "header", FormatDetail.ExpectedLength, (ulong)expected, length);
        }
    }

    /// <summary>The actual length against <c>fileLength</c>: fewer bytes is <c>Truncated</c> at the length, more <c>Oversized</c> at <c>fileLength</c>.</summary>
    private static void CheckActualLength(ulong length, ulong fileLength)
    {
        if (length < fileLength)
        {
            throw Error(FormatErrorCode.Truncated, (long)length, "fileLength", FormatDetail.DeclaredLength, fileLength, length);
        }

        if (length > fileLength)
        {
            throw Error(FormatErrorCode.Oversized, (long)fileLength, "fileLength", FormatDetail.DeclaredLength, fileLength, length);
        }
    }

    /// <summary>The block lengths, with the header and trailer, against <c>fileLength</c>: <c>Inconsistent</c> at <paramref name="fileLengthOffset"/>.</summary>
    private static void CheckBlocksFill(ulong blocksNeed, ulong fileLength, int fileLengthOffset)
    {
        if (blocksNeed != fileLength)
        {
            throw new CoreFormatException(new FormatError(
                Format,
                FormatErrorCode.Inconsistent,
                fileLengthOffset,
                "fileLength",
                string.Create(CultureInfo.InvariantCulture, $"the blocks need {blocksNeed} bytes; fileLength is {fileLength}")));
        }
    }

    /// <summary>The trailer: the XxHash64 (seed 0) of every byte before it, <c>ChecksumMismatch</c> at its offset.</summary>
    private static void CheckTrailer(ReadOnlySpan<byte> bytes)
    {
        var trailerOffset = bytes.Length - TrailerLength;
        var trailer = BinaryPrimitives.ReadUInt64LittleEndian(bytes[trailerOffset..]);
        var content = XxHash64.HashToUInt64(bytes[..trailerOffset], 0);
        if (trailer != content)
        {
            throw Error(FormatErrorCode.ChecksumMismatch, trailerOffset, "checksum", FormatDetail.ChecksumMismatch, trailer, content);
        }
    }

    /// <summary><c>stepHz</c> in [20, 60]: <c>OutOfRange</c> at <paramref name="offset"/>.</summary>
    private static void CheckStepHz(ushort stepHz, int offset)
    {
        if (stepHz is < MinStepHz or > MaxStepHz)
        {
            throw new CoreFormatException(new FormatError(
                Format,
                FormatErrorCode.OutOfRange,
                offset,
                "stepHz",
                string.Create(CultureInfo.InvariantCulture, $"{stepHz} is outside [{MinStepHz}, {MaxStepHz}]")));
        }
    }

    /// <summary><c>stepHz</c> against the config's <c>stepRateHz</c>: <c>Inconsistent</c> at <paramref name="offset"/>.</summary>
    private static void CheckStepHzAgainstConfig(ushort stepHz, SimConfig config, int offset)
    {
        if (config.StepRateHz != stepHz)
        {
            throw new CoreFormatException(new FormatError(
                Format,
                FormatErrorCode.Inconsistent,
                offset,
                "stepHz",
                string.Create(CultureInfo.InvariantCulture, $"{stepHz} is not the config's stepRateHz {config.StepRateHz}")));
        }
    }

    /// <summary>The initial state's <c>characterCount</c> against the header's: <c>Inconsistent</c> at <c>initialState.characterCount</c>.</summary>
    private static void CheckStateCharacterCount(ReadOnlySpan<byte> stateBytes, long stateStart, ushort characterCount)
    {
        var stateCharacterCount = BinaryPrimitives.ReadUInt16LittleEndian(stateBytes[StateCharacterCountOffset..]);
        if (stateCharacterCount != characterCount)
        {
            throw new CoreFormatException(new FormatError(
                Format,
                FormatErrorCode.Inconsistent,
                stateStart + StateCharacterCountOffset,
                "initialState.characterCount",
                string.Create(CultureInfo.InvariantCulture, $"{stateCharacterCount} is not the header's characterCount {characterCount}")));
        }
    }

    /// <summary>Check 5 for <c>characterCount</c> or <c>stepCount</c>: 0 is <c>OutOfRange</c>, above the limit <c>Oversized</c>.</summary>
    private static void CheckCount(int offset, string field, uint count, uint max)
    {
        if (count == 0)
        {
            throw new CoreFormatException(new FormatError(Format, FormatErrorCode.OutOfRange, offset, field, "0 is below 1"));
        }

        if (count > max)
        {
            throw Above(offset, field, count, max);
        }
    }

    // ------------------------------------------------------------------------------- steps

    /// <summary>
    /// Reads <paramref name="stepCount"/> step entries from the steps block, each in order: version 1's entry
    /// when <paramref name="vehicleCount"/> is negative, version 2's otherwise.
    /// <list type="bullet">
    /// <item><description>Entry i's step number must be <paramref name="initialStep"/> + i + 1, compared in
    /// <c>u64</c> so no sum wraps (<see cref="FormatErrorCode.Inconsistent"/> at <c>steps[i].step</c>).</description></item>
    /// <item><description>Its <c>commandCount</c> is at most <paramref name="characterCount"/>
    /// (<see cref="FormatErrorCode.Inconsistent"/>).</description></item>
    /// <item><description>Each command's <c>characterIndex</c> is below <paramref name="characterCount"/>
    /// (<see cref="FormatErrorCode.OutOfRange"/>) and above the one before it
    /// (<see cref="FormatErrorCode.Inconsistent"/>), checked before its input is decoded.</description></item>
    /// <item><description>Version 2: its <c>vehicleCommandCount</c> is at most <paramref name="vehicleCount"/>
    /// (<see cref="FormatErrorCode.Inconsistent"/>), and each vehicle command's <c>vehicleIndex</c> is below
    /// <paramref name="vehicleCount"/> (<see cref="FormatErrorCode.OutOfRange"/>) and above the one before it
    /// (<see cref="FormatErrorCode.Inconsistent"/>), checked before its input is decoded; then the expected hash
    /// and the version 1 part hash.</description></item>
    /// <item><description>A field that runs past the block is <see cref="FormatErrorCode.Inconsistent"/> at the
    /// field being read, and bytes left after the last entry are <see cref="FormatErrorCode.Inconsistent"/> at
    /// the first of them, field <c>steps</c>.</description></item>
    /// </list>
    /// The list grows with the entries actually present, so a large <c>stepCount</c> cannot force a large
    /// allocation, and a field's path is formatted only for a refusal.
    /// </summary>
    private static List<RecordedStep> ParseSteps(ReadOnlySpan<byte> block, long blockOffset, uint stepCount, uint initialStep, int characterCount, int vehicleCount)
    {
        var steps = new List<RecordedStep>();
        var position = 0;
        for (var i = 0u; i < stepCount; i++)
        {
            Need(block, position, 4, blockOffset, i, CommandList.None, -1, "step");
            var step = BinaryPrimitives.ReadUInt32LittleEndian(block[position..]);
            var expectedStep = (ulong)initialStep + i + 1UL;
            if (step != expectedStep)
            {
                throw StepError(
                    FormatErrorCode.Inconsistent,
                    blockOffset + position,
                    i,
                    CommandList.None,
                    -1,
                    "step",
                    string.Create(CultureInfo.InvariantCulture, $"{step} is not {expectedStep}, the initial state's step {initialStep} plus {i + 1UL}"));
            }

            position += 4;
            Need(block, position, 1, blockOffset, i, CommandList.None, -1, "commandCount");
            var commandCount = block[position];
            if (commandCount > characterCount)
            {
                throw StepError(
                    FormatErrorCode.Inconsistent,
                    blockOffset + position,
                    i,
                    CommandList.None,
                    -1,
                    "commandCount",
                    string.Create(CultureInfo.InvariantCulture, $"{commandCount} is above characterCount {characterCount}"));
            }

            position += 1;
            var commands = new RecordedCommand[commandCount];
            for (var c = 0; c < commandCount; c++)
            {
                Need(block, position, 1, blockOffset, i, CommandList.Characters, c, "characterIndex");
                var characterIndex = block[position];
                if (characterIndex >= characterCount)
                {
                    throw StepError(
                        FormatErrorCode.OutOfRange,
                        blockOffset + position,
                        i,
                        CommandList.Characters,
                        c,
                        "characterIndex",
                        string.Create(CultureInfo.InvariantCulture, $"character index {characterIndex} is not below characterCount {characterCount}"));
                }

                if (c > 0 && characterIndex <= commands[c - 1].CharacterIndex)
                {
                    throw StepError(
                        FormatErrorCode.Inconsistent,
                        blockOffset + position,
                        i,
                        CommandList.Characters,
                        c,
                        "characterIndex",
                        string.Create(CultureInfo.InvariantCulture, $"character index {characterIndex} is not above {commands[c - 1].CharacterIndex}, the index before it"));
                }

                position += 1;
                var command = ReadInput(block, ref position, blockOffset, i, CommandList.Characters, c);
                commands[c] = new RecordedCommand(characterIndex, command);
            }

            if (vehicleCount < 0)
            {
                Need(block, position, ExpectedHashLength, blockOffset, i, CommandList.None, -1, "expectedHash");
                var expectedHash = BinaryPrimitives.ReadUInt64LittleEndian(block[position..]);
                position += ExpectedHashLength;
                steps.Add(new RecordedStep(step, commands, expectedHash));
                continue;
            }

            var vehicleCommands = ParseVehicleCommands(block, ref position, blockOffset, i, vehicleCount);
            Need(block, position, ExpectedHashLength, blockOffset, i, CommandList.None, -1, "expectedHash");
            var expectedFullHash = BinaryPrimitives.ReadUInt64LittleEndian(block[position..]);
            position += ExpectedHashLength;
            Need(block, position, ExpectedV1PartHashLength, blockOffset, i, CommandList.None, -1, "expectedV1PartHash");
            var expectedV1PartHash = BinaryPrimitives.ReadUInt64LittleEndian(block[position..]);
            position += ExpectedV1PartHashLength;
            steps.Add(new RecordedStep(step, commands, vehicleCommands, expectedFullHash, expectedV1PartHash));
        }

        if (position != block.Length)
        {
            throw new CoreFormatException(new FormatError(
                Format,
                FormatErrorCode.Inconsistent,
                blockOffset + position,
                "steps",
                string.Create(CultureInfo.InvariantCulture, $"{block.Length - position} bytes are left after the {stepCount} step entries")));
        }

        return steps;
    }

    /// <summary>
    /// A version 2 entry's <c>vehicleCommandCount</c> and vehicle commands: the count at most
    /// <paramref name="vehicleCount"/>, each <c>vehicleIndex</c> below it and above the one before, each input
    /// decoded with the field <c>steps[i].vehicleCommands[v].input.&lt;field&gt;</c>.
    /// </summary>
    private static RecordedVehicleCommand[] ParseVehicleCommands(ReadOnlySpan<byte> block, ref int position, long blockOffset, uint step, int vehicleCount)
    {
        Need(block, position, VehicleCommandCountLength, blockOffset, step, CommandList.None, -1, "vehicleCommandCount");
        var vehicleCommandCount = BinaryPrimitives.ReadUInt16LittleEndian(block[position..]);
        if (vehicleCommandCount > vehicleCount)
        {
            throw StepError(
                FormatErrorCode.Inconsistent,
                blockOffset + position,
                step,
                CommandList.None,
                -1,
                "vehicleCommandCount",
                string.Create(CultureInfo.InvariantCulture, $"{vehicleCommandCount} is above vehicleCount {vehicleCount}"));
        }

        position += VehicleCommandCountLength;
        var vehicleCommands = new RecordedVehicleCommand[vehicleCommandCount];
        for (var v = 0; v < vehicleCommandCount; v++)
        {
            Need(block, position, 2, blockOffset, step, CommandList.Vehicles, v, "vehicleIndex");
            var vehicleIndex = BinaryPrimitives.ReadUInt16LittleEndian(block[position..]);
            if (vehicleIndex >= vehicleCount)
            {
                throw StepError(
                    FormatErrorCode.OutOfRange,
                    blockOffset + position,
                    step,
                    CommandList.Vehicles,
                    v,
                    "vehicleIndex",
                    string.Create(CultureInfo.InvariantCulture, $"vehicle index {vehicleIndex} is not below vehicleCount {vehicleCount}"));
            }

            if (v > 0 && vehicleIndex <= vehicleCommands[v - 1].VehicleIndex)
            {
                throw StepError(
                    FormatErrorCode.Inconsistent,
                    blockOffset + position,
                    step,
                    CommandList.Vehicles,
                    v,
                    "vehicleIndex",
                    string.Create(CultureInfo.InvariantCulture, $"vehicle index {vehicleIndex} is not above {vehicleCommands[v - 1].VehicleIndex}, the index before it"));
            }

            position += 2;
            var command = ReadInput(block, ref position, blockOffset, step, CommandList.Vehicles, v);
            vehicleCommands[v] = new RecordedVehicleCommand(vehicleIndex, command);
        }

        return vehicleCommands;
    }

    /// <summary>
    /// One command's 17-byte input through <see cref="InputCodec.TryDecode"/>; a refusal is re-reported with
    /// format <c>stream</c>, its file offset and the field <c>steps[i].&lt;list&gt;[c].input.&lt;field&gt;</c>.
    /// </summary>
    private static InputCommand ReadInput(ReadOnlySpan<byte> block, ref int position, long blockOffset, uint step, CommandList list, int index)
    {
        Need(block, position, InputCodec.EncodedSize, blockOffset, step, list, index, "input");
        var inputOffset = blockOffset + position;
        if (!InputCodec.TryDecode(block.Slice(position, InputCodec.EncodedSize), out var command, out var error))
        {
            throw StepError(error.Code, inputOffset + error.Offset, step, list, index, "input." + error.Field, error.Detail);
        }

        position += InputCodec.EncodedSize;
        return command;
    }

    /// <summary>
    /// Refuses a field that runs past the steps block as <c>Inconsistent</c> at the field being read: field
    /// <paramref name="leaf"/> of step <paramref name="step"/>, or of command <paramref name="index"/> of
    /// <paramref name="list"/>.
    /// </summary>
    private static void Need(ReadOnlySpan<byte> block, int position, int size, long blockOffset, uint step, CommandList list, int index, string leaf)
    {
        if (block.Length - position < size)
        {
            throw StepError(
                FormatErrorCode.Inconsistent,
                blockOffset + position,
                step,
                list,
                index,
                leaf,
                string.Create(CultureInfo.InvariantCulture, $"the step entry runs past the steps block, which ends at offset {blockOffset + block.Length}"));
        }
    }

    /// <summary>
    /// A refusal inside the steps block, at <c>steps[i].&lt;leaf&gt;</c>, or at
    /// <c>steps[i].commands[c].&lt;leaf&gt;</c> or <c>steps[i].vehicleCommands[v].&lt;leaf&gt;</c> for a command.
    /// </summary>
    private static CoreFormatException StepError(FormatErrorCode code, long offset, uint step, CommandList list, int index, string leaf, string detail)
    {
        var field = list switch
        {
            CommandList.Characters => string.Create(CultureInfo.InvariantCulture, $"steps[{step}].commands[{index}].{leaf}"),
            CommandList.Vehicles => string.Create(CultureInfo.InvariantCulture, $"steps[{step}].vehicleCommands[{index}].{leaf}"),
            _ => string.Create(CultureInfo.InvariantCulture, $"steps[{step}].{leaf}"),
        };
        return new CoreFormatException(new FormatError(Format, code, offset, field, detail));
    }

    /// <summary>
    /// A step's <c>u32 step</c>, <c>u8 commandCount</c> and character commands at <paramref name="offset"/>,
    /// as both versions write them; returns the offset after them.
    /// </summary>
    private static int WriteStepHead(Span<byte> span, int offset, RecordedStep step)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(span[offset..], step.Step);
        span[offset + 4] = (byte)step.Commands.Length;
        offset += StepEntryHeadLength;
        foreach (var command in step.Commands)
        {
            span[offset] = command.CharacterIndex;
            InputCodec.TryEncode(command.Command, span[(offset + 1)..]);
            offset += CommandLength;
        }

        return offset;
    }

    // ------------------------------------------------------------------------------- construction

    /// <summary>The steps as an immutable list, each checked not null with its command arrays.</summary>
    private static ImmutableArray<RecordedStep> CopySteps(IReadOnlyList<RecordedStep> steps)
    {
        var copied = ImmutableArray.CreateBuilder<RecordedStep>(steps.Count);
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i] ?? throw new ArgumentNullException(nameof(steps), "A recorded stream's steps are not null.");
            ArgumentNullException.ThrowIfNull(step.Commands, nameof(steps));
            ArgumentNullException.ThrowIfNull(step.VehicleCommands, nameof(steps));
            copied.Add(step);
        }

        return copied.MoveToImmutable();
    }

    /// <summary>The initial state's <c>characterCount</c>, or 0 when the state is shorter than its header.</summary>
    private static int ReadCharacterCount(byte[] state) =>
        state.Length >= StateCharacterCountOffset + 2
            ? BinaryPrimitives.ReadUInt16LittleEndian(state.AsSpan(StateCharacterCountOffset))
            : 0;

    /// <summary>
    /// A version 2 initial state's <c>vehicleCount</c>, after its version 1 part; 0 when the state ends before
    /// it, which <see cref="Encode"/> then refuses through the decoder.
    /// </summary>
    private static int ReadVehicleCount(byte[] state)
    {
        int p;
        try
        {
            p = StateSerializer.V1PartLength(state);
        }
        catch (ArgumentException)
        {
            return 0;
        }

        return state.Length - p >= 2 ? BinaryPrimitives.ReadUInt16LittleEndian(state.AsSpan(p)) : 0;
    }

    private void CheckStepHzFits()
    {
        if (StepHz is < 0 or > ushort.MaxValue)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"The step rate {StepHz} does not fit the u16 stepHz field."));
        }
    }

    private static void CheckCommandCountFits(RecordedStep step)
    {
        if (step.Commands.Length > byte.MaxValue)
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Step {step.Step} has {step.Commands.Length} commands; the u8 commandCount holds at most 255."));
        }
    }

    private static void CheckFileLengthFits(long fileLength)
    {
        if (fileLength > Array.MaxLength)
        {
            throw new InvalidOperationException("The stream would not fit in an array.");
        }
    }

    /// <summary>A header count or length above its limit: <c>Oversized</c>, such as <c>65 is above 64</c>.</summary>
    private static CoreFormatException Above(int offset, string field, ulong value, ulong max) =>
        new(new FormatError(Format, FormatErrorCode.Oversized, offset, field, string.Create(CultureInfo.InvariantCulture, $"{value} is above {max}")));

    private static CoreFormatException Error(FormatErrorCode code, long offset, string field, FormatDetail detail, ulong a, ulong b = 0) =>
        new(new FormatError(Format, code, offset, field, detail, a, b));

    /// <summary>Which command list of a step entry a refusal is in: none (the entry's own field), the characters' or the vehicles'.</summary>
    private enum CommandList : byte
    {
        None = 0,
        Characters = 1,
        Vehicles = 2,
    }

    /// <summary>
    /// A version 1 header's values once checks 1 to 7 have passed: the block lengths are within check 5's
    /// limits and, with the header and trailer, fill the file exactly.
    /// </summary>
    private readonly record struct Header(
        uint RulesRevision,
        ushort StepHz,
        ushort CharacterCount,
        uint StepCount,
        ulong Seed,
        ulong MatchSalt,
        ulong CollisionChecksum,
        int ConfigLength,
        int InitialStateLength,
        int StepsLength);

    /// <summary>A version 2 header's values once checks 1 to 7 have passed.</summary>
    private readonly record struct HeaderV2(
        uint RulesRevision,
        uint VehicleRulesRevision,
        ushort StepHz,
        ushort CharacterCount,
        ushort VehicleCount,
        uint StepCount,
        ulong Seed,
        ulong MatchSalt,
        ulong CollisionChecksum,
        int ConfigLength,
        int VehicleConfigLength,
        int InitialStateLength,
        int StepsLength);
}
