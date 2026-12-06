using System.Buffers.Binary;
using System.Globalization;
using System.IO.Hashing;
using System.Text.Json;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Cli.Commands;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.Vehicles.Fixture;

namespace MmoEngine.SimCore.Tests.Formats;

/// <summary>
/// The version 2 golden fixtures' refusal cases (US7 scenarios 3, 4 and 5, FR-016,
/// specs/016-vehicle-physics-selection/contracts/vehicle-formats.md#golden-fixtures, "New refusal cases"):
/// each committed <c>simcore/golden/stream/v2-*.bin</c> refusal is refused with exactly the contract's
/// code, the offset its <c>.json</c> lists (which is the one the base's layout gives) and the contract's
/// field, and returns no partial result. A decode refusal is refused by <see cref="RecordedStream.Decode"/>,
/// which returns nothing; one refused by decode checks 2 to 8, which read only the 116-byte header and the
/// file's length, allocates less than 4 KiB doing so, so nothing past the header is decoded and nothing is
/// sized from a count. An open refusal decodes and is refused by <see cref="StreamRunner"/> when it opens the
/// stream, before any step runs: no record is returned, no engine instance is created, and the fixture
/// engine's <c>Step</c> is never called.
/// </summary>
/// <remarks>
/// <para>
/// The fixtures' JSON is read with <see cref="GoldenFixtures"/> and <see cref="JsonDocument"/>, never with
/// <c>GoldenJson</c>. The code, outcome, stage, base, engine and collision fixtures of every row are held here
/// as literals from the contract's table, and each row's offset and field are derived here from the
/// case's own bytes and its base's layout (the header's block lengths, the version 1 part walked as 015's
/// layout gives it, and the vehicle record's field offsets), so a fixture authored with the wrong
/// expectation cannot agree with a decoder that is wrong the same way. Each row also checks the Given: the
/// case's bytes differ from its base's only where the contract's mutation writes (and in the trailer, for a
/// case whose mutations end with <c>fixChecksum</c>), with the value the contract names.
/// </para>
/// <para>
/// The open cases are opened as the JSON says: with a factory of the golden fixtures' engine identity (the
/// fixture, release <c>fixture-1</c>, fingerprint <c>0123456789abcdef</c>; not the catalog's identity, whose
/// fingerprint follows the build) for <c>"engine": "fixture"</c>, with none for <c>"engine": null</c>, and
/// with the collision worlds the JSON's <c>collisionFixtures</c> name. Every open case is refused at open
/// checks 3 to 7, and the engine instance is created only after check 7
/// (contracts/vehicle-formats.md#opening-a-version-2-stream-to-run). The outcome is what
/// <c>StreamsCommand.IsNotComparable</c> decides: NotComparable for the unsupported version, the other vehicle
/// rules revision and the other engine identity; Refused for every other refusal.
/// </para>
/// <para>
/// The allocation window follows <see cref="HostileHeaderTests"/>: the method is synchronous and the measured
/// decode follows a warm-up decode of the same bytes. Its bound is the row's stage's. These cases are about
/// 1.3 KB, and a full decode of <c>v2-one-vehicle</c> allocates about 33 KB, so <see cref="HostileHeaderTests"/>'
/// 64 KiB, set against its megabyte-sized hostile counts, would tell nothing apart here. A row refused by decode
/// checks 2 to 8 gets <see cref="HeaderStageAllocationLimit"/>, 4 KiB: those refusals allocate about 1 KB (the
/// exception and its message), while decoding the first block or sizing a buffer from <c>v2-too-many-vehicles</c>'
/// 257 vehicles (28,784 bytes of records) is far over it. A row refused by checks 9 to 13 has decoded every block
/// before the one it refuses (about 30 KB here), as it must to reach the error, so its bound,
/// <see cref="BlockStageAllocationLimit"/>, shows only that nothing is sized from a block's limit (a 65,536-byte
/// config block, a 1 MiB state) instead of its length; for those rows, "no partial result" is
/// <see cref="RecordedStream.Decode"/> returning nothing. The version 2 rows of <see cref="HostileHeaderTests"/>
/// show the count rule ("nothing allocated before every count is bounded") at a scale the 64 KiB bound measures.
/// </para>
/// </remarks>
public sealed class VehicleGoldenRefusalTests
{
    private const string StreamFormat = "stream";
    private const string OneVehicle = "v2-one-vehicle";
    private const string CharactersAndVehicles = "v2-characters-and-vehicles";
    private const string FixtureEngineName = "fixture";
    private const string OpenStage = "open";

    /// <summary>
    /// What a refusal by decode checks 2 to 8 may allocate on the thread: 4 KiB, against about 1 KB measured, about
    /// 30 KB for decoding the blocks and 28,784 bytes for 257 vehicle records.
    /// </summary>
    private const long HeaderStageAllocationLimit = 4_096;

    /// <summary>
    /// What a refusal by decode checks 9 to 13 may allocate on the thread: 64 KiB, against about 30 KB measured; a
    /// buffer sized from a block's limit (65,536 bytes of config, 1 MiB of state) is over it.
    /// </summary>
    private const long BlockStageAllocationLimit = 65_536;

    /// <summary>The last decode check that reads only the header and the file's length (contracts/vehicle-formats.md#decoding): check 8.</summary>
    private const int LastHeaderCheck = 8;

    /// <summary>The valid cases that open 016's table (contracts/vehicle-formats.md#golden-fixtures, "New valid cases").</summary>
    private const int Version2ValidCount = 4;

    /// <summary><c>tiny-world</c>'s trailer: the collision data every version 2 case names.</summary>
    private const ulong TinyWorldChecksum = 0x9224e3fa3b3fca9cUL;

    /// <summary>The golden cases' engine identity: the fixture, release <c>fixture-1</c>, fingerprint <c>0123456789abcdef</c>.</summary>
    private const string FixtureRelease = "fixture-1";
    private const ulong FixtureFingerprint = 0x0123456789abcdefUL;

    /// <summary>The recorded stream version 2 header (contracts/vehicle-formats.md#header-116-bytes).</summary>
    private const int HeaderLengthV2 = 116;
    private const int VersionOffset = 4;
    private const int HeaderLengthOffset = 6;
    private const int VehicleRulesRevisionOffset = 12;
    private const int CharacterCountOffset = 18;
    private const int VehicleCountOffset = 20;
    private const int EngineOffset = 22;
    private const int ReleaseLengthOffset = 23;
    private const int ReleaseOffset = 24;
    private const int ReleaseCapacity = 32;
    private const int EngineFingerprintOffset = 56;
    private const int CollisionChecksumOffset = 84;
    private const int ConfigLengthOffset = 92;
    private const int VehicleConfigLengthOffset = 96;
    private const int InitialStateLengthOffset = 100;
    private const int StepsLengthOffset = 104;
    private const int FileLengthOffset = 108;
    private const int TrailerLength = 8;

    /// <summary>The config blocks' <c>u16 count</c> and <c>{u16 fieldId, u32 valueBits}</c> entries.</summary>
    private const int CountLength = 2;
    private const int EntryLength = 6;

    /// <summary>The version 1 part's header, character record and projectile record (specs/015-shared-simulation-core/contracts/state-serialization.md#layout).</summary>
    private const int V1HeaderLength = 12;
    private const int CharacterBaseLength = 52;
    private const int WeaponLength = 30;
    private const int WeaponCountOffset = 51;
    private const int ProjectileLength = 49;

    /// <summary>The vehicle record and the offsets of the fields the refusals write (contracts/vehicle-formats.md#vehicle-record-112-bytes).</summary>
    private const int VehicleRecordLength = 112;
    private const int PositionYOffset = 8;
    private const int LinearVelocityYOffset = 36;

    /// <summary>A step entry's <c>commandCount</c>, its 18-byte character commands, then <c>vehicleCommandCount</c> and the 19-byte vehicle commands (contracts/vehicle-formats.md#steps-block).</summary>
    private const int CommandCountOffset = 4;
    private const int CharacterCommandLength = 18;
    private const int VehicleCommandCountOffset = 5;
    private const int VehicleIndexOffset = 7;

    private const uint NegativeZeroBits = 0x80000000u;

    /// <summary>The six version 1 event lists' record lengths, in layout order.</summary>
    private static readonly int[] V1EventRecordLengths = [25, 26, 5, 5, 5, 5];

    /// <summary>The collision fixtures most open cases name: <c>tiny-world</c>.</summary>
    private static readonly string[] TinyWorldOnly = ["tiny-world"];

    /// <summary>The engine identity a factory opened with <c>"engine": "fixture"</c> reports: the golden cases' own.</summary>
    private static readonly EngineIdentity GoldenIdentity = new(EngineCode.Fixture, FixtureRelease, FixtureFingerprint);

    /// <summary>
    /// The contract's refusal table, keyed by case: the stage it is refused at (for a decode refusal, the
    /// decode check of contracts/vehicle-formats.md#decoding that refuses it), its base, its code (none for
    /// <c>v2-vehicle-config-invalid</c>, refused with a <see cref="ConfigValidationException"/>), its outcome,
    /// and for an open case the engine and collision fixtures it is opened with.
    /// </summary>
    private static readonly Dictionary<string, ContractRow> Contract = new(StringComparer.Ordinal)
    {
        ["v2-unsupported-version"] = DecodeRow(2, FormatErrorCode.UnsupportedVersion, Outcome.NotComparable),
        ["v2-header-length"] = DecodeRow(3, FormatErrorCode.Inconsistent),
        ["v2-truncated"] = DecodeRow(4, FormatErrorCode.Truncated),
        ["v2-trailing-bytes"] = DecodeRow(4, FormatErrorCode.Oversized),
        ["v2-no-entities"] = DecodeRow(5, FormatErrorCode.OutOfRange),
        ["v2-too-many-vehicles"] = DecodeRow(5, FormatErrorCode.Oversized),
        ["v2-unknown-engine"] = DecodeRow(8, FormatErrorCode.OutOfRange),
        ["v2-release-padding"] = DecodeRow(8, FormatErrorCode.Inconsistent),
        ["v2-release-non-printable"] = DecodeRow(8, FormatErrorCode.OutOfRange),
        ["v2-vehicle-config-unknown-field"] = DecodeRow(10, FormatErrorCode.Inconsistent),
        ["v2-vehicle-config-missing-field"] = DecodeRow(10, FormatErrorCode.Inconsistent),
        ["v2-state-vehicle-count"] = DecodeRow(12, FormatErrorCode.Inconsistent),
        ["v2-vehicle-ids-not-ascending"] = DecodeRow(12, FormatErrorCode.Inconsistent, baseName: CharactersAndVehicles),
        ["v2-vehicle-id-zero"] = DecodeRow(12, FormatErrorCode.OutOfRange),
        ["v2-vehicle-non-finite"] = DecodeRow(12, FormatErrorCode.NonFinite),
        ["v2-vehicle-negative-zero"] = DecodeRow(12, FormatErrorCode.OutOfRange),
        ["v2-state-has-vehicle-events"] = DecodeRow(12, FormatErrorCode.Inconsistent),
        ["v2-vehicle-command-index"] = DecodeRow(13, FormatErrorCode.OutOfRange),
        ["v2-too-many-vehicle-commands"] = DecodeRow(13, FormatErrorCode.Inconsistent),
        ["v2-vehicle-rules-revision"] = OpenRow(FormatErrorCode.VehicleRulesRevisionMismatch, Outcome.NotComparable, FixtureEngineName, TinyWorldOnly),
        ["v2-engine-identity"] = OpenRow(FormatErrorCode.EngineIdentityMismatch, Outcome.NotComparable, FixtureEngineName, TinyWorldOnly),
        ["v2-engine-missing"] = OpenRow(FormatErrorCode.EngineMissing, Outcome.Refused, null, TinyWorldOnly),
        ["v2-collision-missing"] = OpenRow(FormatErrorCode.CollisionDataMissing, Outcome.Refused, FixtureEngineName, []),
        ["v2-vehicle-config-invalid"] = OpenRow(null, Outcome.Refused, FixtureEngineName, TinyWorldOnly),
    };

    private enum Stage
    {
        Decode,
        Open,
    }

    /// <summary>The suite's outcome for the refusal (015's outcome names): Refused, or NotComparable.</summary>
    private enum Outcome
    {
        Refused,
        NotComparable,
    }

    /// <summary>
    /// US7 scenarios 3, 4 and 5, one row per refusal case of the contract's table.
    /// <list type="bullet">
    /// <item><description>Scenario 3: "Given a stream in a format version this build does not support, When
    /// decoded, Then it is refused naming the version found and the versions supported; the suite reports
    /// NotComparable": <c>v2-unsupported-version</c> is <c>UnsupportedVersion</c> at 4, <c>version</c>, with
    /// the message <c>stream version at offset 4: unsupported version 3; this reader supports versions 1 and
    /// 2</c>, and <c>StreamsCommand.IsNotComparable</c> holds for it.</description></item>
    /// <item><description>Scenario 4: "Given a truncated, oversized or internally inconsistent vehicle stream
    /// or state (e.g. a vehicle count that disagrees with the initial state, or vehicle IDs that do not
    /// ascend), When decoded, Then it is refused naming the offset or field, and no partial result is
    /// returned": each decode refusal is refused with the contract's code, the offset its JSON lists and the
    /// layout gives, and the contract's field (for example <c>v2-state-vehicle-count</c> <c>Inconsistent</c>
    /// at the state's <c>vehicleCount</c>, <c>initialState.vehicleCount</c>, and
    /// <c>v2-vehicle-ids-not-ascending</c> <c>Inconsistent</c> at the second vehicle's ID,
    /// <c>initialState.vehicles[1].id</c>); <see cref="RecordedStream.Decode"/> returns nothing; and a
    /// refusal by decode checks 2 to 8 allocates less than 4 KiB, one by checks 9 to 13 less than 64 KiB
    /// (the remarks give the reasons).</description></item>
    /// <item><description>Scenario 5: "Given a vehicle stream whose collision data, matched by checksum, is
    /// not supplied, When opened, Then it is refused before any step runs": <c>v2-collision-missing</c> is
    /// <c>CollisionDataMissing</c> at 84, <c>collisionChecksum</c>, and, like every open case
    /// (<c>v2-vehicle-rules-revision</c>, <c>v2-engine-identity</c>, <c>v2-engine-missing</c> opened with no
    /// engine factory, <c>v2-vehicle-config-invalid</c>), returns no record, creates no engine instance and
    /// never calls the fixture engine's <c>Step</c>.</description></item>
    /// </list>
    /// The rows are the committed version 2 refusal fixtures, classified from their own JSON
    /// (<see cref="GoldenFixtures.Version2RefusalCaseNames"/>), so a refusal case committed to
    /// <c>stream/</c> reaches this Theory, and one with no row in <see cref="Contract"/> fails here;
    /// <see cref="EveryVersion2RefusalFixtureHasAContractRow"/> holds the two sets equal.
    /// </summary>
    [Theory]
    [MemberData(nameof(GoldenFixtures.Version2RefusalCaseNames), MemberType = typeof(GoldenFixtures))]
    public void EachRefusalCaseIsRefusedWithItsCodeOffsetAndField(string caseName)
    {
        var label = $"{StreamFormat}/{caseName}";
        Assert.True(Contract.TryGetValue(caseName, out var row), $"{label} is not a refusal case of the contract's table");
        var json = ReadRefusalCase(caseName);

        // Given: a version 2 refusal case on the contract's base, whose bytes are the base with the contract's mutation.
        Assert.True(json.FormatVersion == RecordedStream.FormatVersion, $"{label}.json: formatVersion is {json.FormatVersion}; a refusal case's version is its base's, 2");
        Assert.Equal(row.Base, json.Base);
        var bin = GoldenFixtures.ReadBin(StreamFormat, caseName);
        var baseBin = GoldenFixtures.ReadBin(StreamFormat, row.Base);
        var location = Locate(caseName, label, bin, baseBin);

        if (row.Stage == Stage.Decode)
        {
            RefusedWhenDecoded(caseName, label, row, json, bin, location!.Value);
        }
        else
        {
            RefusedWhenOpened(caseName, label, row, json, bin, location);
        }
    }

    /// <summary>
    /// The rows of <see cref="EachRefusalCaseIsRefusedWithItsCodeOffsetAndField"/> are the contract's: the
    /// committed version 2 refusal fixtures (<see cref="GoldenFixtures.Version2RefusalCaseNames"/>), the
    /// refusal part of the table's literals (<see cref="GoldenFixtures.Version2StreamCaseNames"/> after its
    /// four valid cases) and the keys of <see cref="Contract"/> are one set, and the fixtures refused at open
    /// (<see cref="GoldenFixtures.Version2OpenRefusalCaseNames"/>) are exactly the <see cref="Contract"/> rows
    /// of the open stage.
    /// </summary>
    [Fact]
    public void EveryVersion2RefusalFixtureHasAContractRow()
    {
        var contract = Contract.Keys.Order(StringComparer.Ordinal).ToArray();
        var table = GoldenFixtures.Version2StreamCaseNames.Skip(Version2ValidCount).Order(StringComparer.Ordinal).ToArray();
        var committed = GoldenFixtures.Version2RefusalCaseNames.Select(row => row.Data).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(table, contract);
        Assert.Equal(contract, committed);

        var openRows = Contract.Where(entry => entry.Value.Stage == Stage.Open).Select(entry => entry.Key).Order(StringComparer.Ordinal).ToArray();
        var openFixtures = GoldenFixtures.Version2OpenRefusalCaseNames.Select(row => row.Data).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(openRows, openFixtures);
    }

    /// <summary>
    /// When the case's bytes are decoded (once to warm up, then again with
    /// <see cref="GC.GetAllocatedBytesForCurrentThread"/> read around the call), Then
    /// <see cref="RecordedStream.Decode"/> throws a <see cref="CoreFormatException"/> whose error is the
    /// stream's, with the row's code, offset and field, equal to the JSON's <c>expectedError</c>; no stream
    /// is returned; its outcome is the contract's; and the refusal allocates less than its stage's bound: a
    /// refusal by decode checks 2 to 8, whose offset lies in the 116-byte header or is check 4's length, less
    /// than 4 KiB; one by checks 9 to 13, whose offset lies past the header, less than 64 KiB.
    /// </summary>
    private static void RefusedWhenDecoded(string caseName, string label, ContractRow row, RefusalCase json, byte[] bin, (long Offset, string Field) location)
    {
        if (row.Code is not { } code || row.DecodeCheck is not { } check)
        {
            Assert.Fail($"{label}: a decode refusal row has no code or no decode check");
            return;
        }

        var (offset, field) = location;
        Assert.True(json.RefusedAt is null, $"{label}.json has \"refusedAt\": \"{json.RefusedAt}\"; the contract refuses it when it is decoded");
        Assert.False(json.HasEngine, $"{label}.json names an engine; only a case refused at open does");
        Assert.True(json.CollisionFixtures is null, $"{label}.json names collision fixtures; only a case refused at open does");
        Assert.Empty(json.ConfigErrors);
        Assert.True(
            json.ExpectedError == (code, offset, field),
            $"{label}.json: expectedError is {json.ExpectedError}; the contract's code and field and the base's layout give ({code}, {offset}, {field})");

        _ = DecodeOnce(bin, out _);
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        var refusal = DecodeOnce(bin, out var decoded);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        Assert.True(decoded is null, $"{label}: RecordedStream.Decode returned a stream of {decoded?.Steps.Count} steps; it must refuse the case with no result");
        Assert.NotNull(refusal);
        Assert.IsType<CoreFormatException>(refusal);
        var error = refusal.Error;
        Assert.Equal(StreamFormat, error.Format);
        Assert.Equal(code, error.Code);
        Assert.Equal(offset, error.Offset);
        Assert.Equal(field, error.Field);
        Assert.Equal(error.ToString(), refusal.Message);
        AssertOutcome(label, row, error);
        if (check <= LastHeaderCheck)
        {
            Assert.True(
                offset < HeaderLengthV2 || field == "fileLength",
                $"{label}: decode check {check} reads only the header and the file's length, but the refusal is at offset {offset}, {field}");
            Assert.True(
                allocated < HeaderStageAllocationLimit,
                $"{label}: refusing the {bin.Length}-byte case at decode check {check} allocated {allocated} bytes on the thread; that check reads only the 116-byte header and the file's length, so nothing past the header is decoded and nothing is sized from a count, and it allocates less than {HeaderStageAllocationLimit}");
        }
        else
        {
            Assert.True(offset >= HeaderLengthV2, $"{label}: decode check {check} refuses a block, but the refusal is at offset {offset}, inside the header");
            Assert.True(
                allocated < BlockStageAllocationLimit,
                $"{label}: refusing the {bin.Length}-byte case at decode check {check} allocated {allocated} bytes on the thread; it decodes the blocks before the one it refuses, at their lengths, and sizes nothing from a block's limit, so it allocates less than {BlockStageAllocationLimit}");
        }

        if (caseName == "v2-unsupported-version")
        {
            Assert.Equal("stream version at offset 4: unsupported version 3; this reader supports versions 1 and 2", error.ToString());
        }
    }

    /// <summary>
    /// Given the case decodes, names <c>tiny-world</c> and is opened with the JSON's engine factory (the golden
    /// identity's, or none) and collision fixtures, When <see cref="StreamRunner"/> opens it with
    /// them, Then it throws before any step runs: no record is returned, the exception is not a
    /// <see cref="StepFaultException"/>, the factory created no engine instance (so the fixture engine's
    /// <c>Step</c> was never called); and the refusal is the row's: a <see cref="CoreFormatException"/> with
    /// the row's code, offset, field and detail, equal to the JSON's <c>expectedError</c>, with the contract's
    /// outcome, or for <c>v2-vehicle-config-invalid</c> a <see cref="ConfigValidationException"/> holding
    /// exactly <c>vehicles.massKg: must be finite</c>, the JSON's <c>expectedConfigErrors</c>.
    /// </summary>
    private static void RefusedWhenOpened(string caseName, string label, ContractRow row, RefusalCase json, byte[] bin, (long Offset, string Field)? location)
    {
        Assert.Equal(OpenStage, json.RefusedAt);
        Assert.True(json.HasEngine, $"{label}.json has no engine member; a case refused at open names the engine factory it is opened with");
        Assert.Equal(row.Engine, json.Engine);
        Assert.Equal(row.CollisionFixtures, json.CollisionFixtures);

        // Given: the case decodes as version 2 and names tiny-world; the supplied worlds are the JSON's.
        var decoded = RecordedStream.Decode(bin);
        Assert.Equal(RecordedStream.FormatVersion, decoded.Version);
        Assert.Equal(TinyWorldChecksum, decoded.CollisionChecksum);
        var worlds = GoldenFixtures.CollisionFixtureWorlds(caseName);
        Assert.Equal(row.CollisionFixtures.Length, worlds.Count);
        Assert.All(worlds, world => Assert.Equal(TinyWorldChecksum, world.Checksum));
        var factory = row.Engine is null ? null : new CountingFactory(new FixtureEngineFactory(GoldenIdentity, FaultCode.None));

        // When: StreamRunner opens it.
        byte[]? records = null;
        var thrown = Record.Exception(() => records = StreamRunner.Run(bin, worlds, factory));

        // Then: refused before any step runs, with no partial result.
        Assert.True(records is null, $"{label}: StreamRunner.Run returned {records?.Length} bytes of step records; the stream must be refused when it is opened");
        Assert.NotNull(thrown);
        Assert.IsNotType<StepFaultException>(thrown);
        var created = factory?.Created ?? Array.Empty<CountingEngine>();
        var steps = created.Sum(engine => engine.StepCount);
        Assert.True(steps == 0, $"{label}: the fixture engine's Step was called {steps} times; the stream must be refused before any step runs");
        Assert.All(created, engine => Assert.Equal(1, engine.DisposeCount));
        Assert.True(created.Count == 0, $"{label}: the factory created {created.Count} engine instances; every open case is refused at open checks 3 to 7, before the engine is created");

        if (row.Code is not { } code)
        {
            Assert.True(json.ExpectedError is null, $"{label}.json has an expectedError; the contract gives a configuration error instead");
            (string Path, string Message)[] contract = [("vehicles.massKg", "must be finite")];
            Assert.Equal(contract, json.ConfigErrors);

            var invalid = Assert.IsType<ConfigValidationException>(thrown);
            var configError = Assert.Single(invalid.Errors);
            Assert.Equal(new ConfigError("vehicles.massKg", "must be finite"), configError);
            Assert.Equal("vehicles.massKg: must be finite", configError.ToString());
            return;
        }

        Assert.True(location is not null, $"{label}: an open refusal coded {code} has no offset and field");
        var (offset, field) = location.Value;
        Assert.Empty(json.ConfigErrors);
        Assert.True(
            json.ExpectedError == (code, offset, field),
            $"{label}.json: expectedError is {json.ExpectedError}; the contract's code and field and the base's layout give ({code}, {offset}, {field})");

        var refusal = Assert.IsType<CoreFormatException>(thrown);
        var error = refusal.Error;
        Assert.Equal(StreamFormat, error.Format);
        Assert.Equal(code, error.Code);
        Assert.Equal(offset, error.Offset);
        Assert.Equal(field, error.Field);
        Assert.Equal(OpenDetail(caseName, decoded), error.Detail);
        Assert.Equal(error.ToString(), refusal.Message);
        AssertOutcome(label, row, error);
    }

    /// <summary>The error's outcome is the row's: <c>StreamsCommand.IsNotComparable</c> holds exactly for a NotComparable row.</summary>
    private static void AssertOutcome(string label, ContractRow row, FormatError error)
    {
        var notComparable = StreamsCommand.IsNotComparable(error);
        Assert.True(
            notComparable == (row.Outcome == Outcome.NotComparable),
            $"{label}: StreamsCommand.IsNotComparable is {notComparable} for {error}; the contract's outcome is {row.Outcome}");
    }

    /// <summary>
    /// The detail each coded open refusal names (contracts/vehicle-formats.md#opening-a-version-2-stream-to-run):
    /// both vehicle rules revisions; the stream's engine identity and this build's (the golden identity's);
    /// the stream's identity and that no engine was supplied; the collision checksum.
    /// </summary>
    private static string OpenDetail(string caseName, RecordedStream decoded) => caseName switch
    {
        "v2-vehicle-rules-revision" => string.Create(
            CultureInfo.InvariantCulture,
            $"vehicle rules revision {decoded.VehicleRulesRevision} in the stream; this core implements vehicle rules revision {SimCoreVersion.VehicleRulesRevision}"),
        "v2-engine-identity" => $"engine fixture fixture-1 {X16(decoded.Engine.Fingerprint)} in the stream; this build is fixture fixture-1 0123456789abcdef",
        "v2-engine-missing" => "engine fixture fixture-1 0123456789abcdef in the stream; no engine was supplied",
        "v2-collision-missing" => "collision data 9224e3fa3b3fca9c was not supplied",
        _ => throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "no coded open refusal row"),
    };

    /// <summary>
    /// The Given of each row, checked on the case's bytes against its base's, and the offset and field the
    /// contract's field and the layout give: the header's fields at their fixed offsets; a vehicle config
    /// entry at <c>116 + configLength + 2 + 6k</c>; a field of the initial state at the state's start plus its
    /// offset in the state (the version 1 part's length P, then <c>vehicleCount</c>, the 112-byte records and
    /// the event counts); a field of step 0 at the steps block's start plus its offset in the entry. Returns
    /// null for <c>v2-vehicle-config-invalid</c>, which has no offset or field.
    /// </summary>
    private static (long Offset, string Field)? Locate(string caseName, string label, byte[] bin, byte[] baseBin)
    {
        Assert.True(bin.Length >= HeaderLengthV2 && baseBin.Length > HeaderLengthV2 + TrailerLength, $"{label}: {bin.Length} bytes on a {baseBin.Length}-byte base; both need a version 2 header");
        var header = Header.Read(bin);
        var baseHeader = Header.Read(baseBin);
        switch (caseName)
        {
            case "v2-unsupported-version":
                AssertChangedOnlyAt(label, bin, baseBin, checksumFixed: false, VersionOffset, 2);
                Assert.Equal(3, header.Version);
                return (VersionOffset, "version");

            case "v2-header-length":
                AssertChangedOnlyAt(label, bin, baseBin, checksumFixed: false, HeaderLengthOffset, 2);
                Assert.Equal(64, header.HeaderLength);
                return (HeaderLengthOffset, "headerLength");

            case "v2-truncated":
                Assert.True(
                    bin.Length == baseBin.Length - 1 && bin.AsSpan().SequenceEqual(baseBin.AsSpan(0, bin.Length)),
                    $"{label}: {bin.Length} bytes; the contract truncates its {baseBin.Length}-byte base to one byte short");
                Assert.Equal(baseBin.Length, header.FileLength);
                return (bin.Length, "fileLength");

            case "v2-trailing-bytes":
                Assert.True(
                    bin.Length == baseBin.Length + 4 && bin.AsSpan(0, baseBin.Length).SequenceEqual(baseBin) && !bin.AsSpan(baseBin.Length).ContainsAnyExcept((byte)0),
                    $"{label}: {bin.Length} bytes; the contract appends 00000000 to its {baseBin.Length}-byte base");
                Assert.Equal(baseBin.Length, header.FileLength);
                return (header.FileLength, "fileLength");

            case "v2-no-entities":
                AssertChangedOnlyAt(label, bin, baseBin, checksumFixed: false, VehicleCountOffset, 2);
                Assert.Equal(0, header.CharacterCount);
                Assert.Equal(0, header.VehicleCount);
                return (CharacterCountOffset, "characterCount");

            case "v2-too-many-vehicles":
                AssertChangedOnlyAt(label, bin, baseBin, checksumFixed: false, VehicleCountOffset, 2);
                Assert.Equal(257, header.VehicleCount);
                return (VehicleCountOffset, "vehicleCount");

            case "v2-unknown-engine":
                AssertChangedOnlyAt(label, bin, baseBin, checksumFixed: true, EngineOffset, 1);
                Assert.Equal(7, header.Engine);
                return (EngineOffset, "engine");

            case "v2-release-padding":
                {
                    var releaseLength = header.ReleaseLength;
                    Assert.Equal(baseHeader.ReleaseLength, releaseLength);
                    AssertChangedOnlyAt(label, bin, baseBin, checksumFixed: true, ReleaseOffset + releaseLength, ReleaseCapacity - releaseLength);
                    var k = bin.AsSpan(ReleaseOffset + releaseLength, ReleaseCapacity - releaseLength).IndexOfAnyExcept((byte)0);
                    Assert.True(k >= 0, $"{label}: no non-zero byte after the {releaseLength}-byte release");
                    return (ReleaseOffset + releaseLength + k, "release");
                }

            case "v2-release-non-printable":
                AssertChangedOnlyAt(label, bin, baseBin, checksumFixed: true, ReleaseOffset, 1);
                Assert.Equal(0x20, bin[ReleaseOffset]);
                return (ReleaseOffset, "release");

            case "v2-vehicle-config-unknown-field":
                {
                    var start = header.VehicleConfigStart;
                    AssertChangedOnlyAt(label, bin, baseBin, checksumFixed: true, start + CountLength, header.VehicleConfigLength - CountLength);
                    var count = BinaryPrimitives.ReadUInt16LittleEndian(bin.AsSpan(start));
                    var previous = -1;
                    for (var k = 0; k < count; k++)
                    {
                        var fieldId = BinaryPrimitives.ReadUInt16LittleEndian(bin.AsSpan(start + CountLength + (EntryLength * k)));
                        var known = VehicleConfigFields.TryFind(fieldId, out _);
                        if (!known || fieldId <= previous)
                        {
                            Assert.False(known, $"{label}: the first entry out of place, vehicleConfig.entries[{k}], holds the known field 0x{fieldId:X4}; the contract writes an unknown one");
                            var section = fieldId >> 12;
                            Assert.True(
                                section != VehicleConfigFields.VehicleSection && section != VehicleConfigFields.WheelSection,
                                $"{label}: field 0x{fieldId:X4} is in section {section}; the contract writes a field ID outside sections 8 and 9");
                            return (start + CountLength + (EntryLength * k), $"vehicleConfig.entries[{k}].fieldId");
                        }

                        previous = fieldId;
                    }

                    Assert.Fail($"{label}: every one of the {count} vehicle config entries is known and ascending");
                    return null;
                }

            case "v2-vehicle-config-missing-field":
                {
                    var fields = VehicleConfigFields.All;
                    Assert.Equal(baseHeader.VehicleConfigLength - EntryLength, header.VehicleConfigLength);
                    Assert.Equal(baseHeader.FileLength - EntryLength, header.FileLength);
                    var start = header.VehicleConfigStart;
                    var count = BinaryPrimitives.ReadUInt16LittleEndian(bin.AsSpan(start));
                    Assert.True(count == fields.Length - 1, $"{label}: the vehicle config block counts {count} entries; the contract deletes the last of the {fields.Length}");
                    for (var k = 0; k < count; k++)
                    {
                        var fieldId = BinaryPrimitives.ReadUInt16LittleEndian(bin.AsSpan(start + CountLength + (EntryLength * k)));
                        Assert.True(fieldId == fields[k].FieldId, $"{label}: vehicleConfig.entries[{k}] is field 0x{fieldId:X4}, not 0x{fields[k].FieldId:X4}");
                    }

                    return (start + header.VehicleConfigLength, "vehicleConfig." + fields[^1].Path);
                }

            case "v2-state-vehicle-count":
                {
                    AssertChangedOnlyAt(label, bin, baseBin, checksumFixed: true, VehicleCountOffset, 2);
                    Assert.Equal(2, header.VehicleCount);
                    var countOffset = header.StateStart + V1PartLength(header.State(bin), label);
                    Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(bin.AsSpan(countOffset)));
                    return (countOffset, "initialState.vehicleCount");
                }

            case "v2-vehicle-ids-not-ascending":
                {
                    var second = Vehicles(header, bin, label) + VehicleRecordLength;
                    AssertChangedOnlyAt(label, bin, baseBin, checksumFixed: true, second, 4);
                    Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(second - VehicleRecordLength)));
                    Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(second)));
                    return (second, "initialState.vehicles[1].id");
                }

            case "v2-vehicle-id-zero":
                {
                    var first = Vehicles(header, bin, label);
                    AssertChangedOnlyAt(label, bin, baseBin, checksumFixed: true, first, 4);
                    Assert.Equal(0u, BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(first)));
                    return (first, "initialState.vehicles[0].id");
                }

            case "v2-vehicle-non-finite":
                {
                    var velocityY = Vehicles(header, bin, label) + LinearVelocityYOffset;
                    AssertChangedOnlyAt(label, bin, baseBin, checksumFixed: true, velocityY, 4);
                    Assert.True(float.IsNaN(BinaryPrimitives.ReadSingleLittleEndian(bin.AsSpan(velocityY))), $"{label}: linearVelocity.y is not NaN");
                    return (velocityY, "initialState.vehicles[0].linearVelocity.y");
                }

            case "v2-vehicle-negative-zero":
                {
                    var positionY = Vehicles(header, bin, label) + PositionYOffset;
                    AssertChangedOnlyAt(label, bin, baseBin, checksumFixed: true, positionY, 4);
                    Assert.Equal(NegativeZeroBits, BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(positionY)));
                    return (positionY, "initialState.vehicles[0].position.y");
                }

            case "v2-state-has-vehicle-events":
                {
                    Assert.Equal(baseHeader.InitialStateLength + 8, header.InitialStateLength);
                    Assert.Equal(baseHeader.FileLength + 8, header.FileLength);
                    var vehicles = Vehicles(header, bin, label);
                    var count = BinaryPrimitives.ReadUInt16LittleEndian(bin.AsSpan(vehicles - 2));
                    var contacts = vehicles + (VehicleRecordLength * count);
                    Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(bin.AsSpan(contacts)));
                    return (contacts, "initialState.events.vehicleContacts.count");
                }

            case "v2-vehicle-command-index":
                {
                    var index = header.StepsStart + VehicleIndexOffset + (CharacterCommandLength * bin[header.StepsStart + CommandCountOffset]);
                    AssertChangedOnlyAt(label, bin, baseBin, checksumFixed: true, index, 2);
                    Assert.Equal(1, header.VehicleCount);
                    Assert.Equal(1, BinaryPrimitives.ReadUInt16LittleEndian(bin.AsSpan(index)));
                    return (index, "steps[0].vehicleCommands[0].vehicleIndex");
                }

            case "v2-too-many-vehicle-commands":
                {
                    var countOffset = header.StepsStart + VehicleCommandCountOffset + (CharacterCommandLength * bin[header.StepsStart + CommandCountOffset]);
                    AssertChangedOnlyAt(label, bin, baseBin, checksumFixed: true, countOffset, 2);
                    Assert.Equal(1, header.VehicleCount);
                    Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(bin.AsSpan(countOffset)));
                    return (countOffset, "steps[0].vehicleCommandCount");
                }

            case "v2-vehicle-rules-revision":
                AssertChangedOnlyAt(label, bin, baseBin, checksumFixed: true, VehicleRulesRevisionOffset, 4);
                Assert.Equal(SimCoreVersion.VehicleRulesRevision + 1, BinaryPrimitives.ReadUInt32LittleEndian(bin.AsSpan(VehicleRulesRevisionOffset)));
                return (VehicleRulesRevisionOffset, "vehicleRulesRevision");

            case "v2-engine-identity":
                AssertChangedOnlyAt(label, bin, baseBin, checksumFixed: true, EngineFingerprintOffset, 8);
                return (EngineOffset, "engine");

            case "v2-engine-missing":
                AssertBaseUnchanged(label, bin, baseBin);
                return (EngineOffset, "engine");

            case "v2-collision-missing":
                AssertBaseUnchanged(label, bin, baseBin);
                return (CollisionChecksumOffset, "collisionChecksum");

            case "v2-vehicle-config-invalid":
                {
                    var massKg = VehicleConfigFields.All.IndexOf(VehicleConfigFields.All.Single(field => field.Path == "vehicles.massKg"));
                    var valueBits = header.VehicleConfigStart + CountLength + (EntryLength * massKg) + 2;
                    AssertChangedOnlyAt(label, bin, baseBin, checksumFixed: true, valueBits, 4);
                    Assert.True(float.IsNaN(BinaryPrimitives.ReadSingleLittleEndian(bin.AsSpan(valueBits))), $"{label}: vehicles.massKg is not NaN");
                    return null;
                }

            default:
                Assert.Fail($"{label} has no row in the contract's table");
                return null;
        }
    }

    /// <summary>The offset of the initial state's first vehicle record: the state's start, P, and <c>u16 vehicleCount</c>.</summary>
    private static int Vehicles(Header header, byte[] bin, string label) =>
        header.StateStart + V1PartLength(header.State(bin), label) + 2;

    /// <summary>
    /// The case keeps its base's length, and every byte that differs from the base's lies in
    /// [<paramref name="start"/>, <paramref name="start"/> + <paramref name="length"/>) or, with
    /// <paramref name="checksumFixed"/>, in the trailer, which then holds the content's XxHash64 (seed 0);
    /// at least one byte of the range differs.
    /// </summary>
    private static void AssertChangedOnlyAt(string label, byte[] bin, byte[] baseBin, bool checksumFixed, int start, int length)
    {
        Assert.True(bin.Length == baseBin.Length, $"{label}: {bin.Length} bytes; the contract's mutation keeps its base's {baseBin.Length}");
        var trailer = bin.Length - TrailerLength;
        var changedInside = false;
        for (var i = 0; i < bin.Length; i++)
        {
            if (bin[i] == baseBin[i])
            {
                continue;
            }

            var inside = i >= start && i < start + length;
            Assert.True(
                inside || (checksumFixed && i >= trailer),
                $"{label}: byte {i} differs from its base ({baseBin[i]:x2}, now {bin[i]:x2}), outside the mutated field [{start}, {start + length}){(checksumFixed ? " and the trailer" : string.Empty)}");
            changedInside |= inside;
        }

        Assert.True(changedInside, $"{label}: no byte of [{start}, {start + length}) differs from its base");
        if (checksumFixed)
        {
            var stored = BinaryPrimitives.ReadUInt64LittleEndian(bin.AsSpan(trailer));
            var content = XxHash64.HashToUInt64(bin.AsSpan(0, trailer));
            Assert.True(stored == content, $"{label}: the trailer is {X16(stored)}, but the content hashes to {X16(content)}; the contract's mutations end with fixChecksum");
        }
    }

    /// <summary>A case with no mutations: its bytes are exactly its base's.</summary>
    private static void AssertBaseUnchanged(string label, byte[] bin, byte[] baseBin) =>
        Assert.True(bin.AsSpan().SequenceEqual(baseBin), $"{label}: {bin.Length} bytes that differ from its {baseBin.Length}-byte base; the contract gives it no mutations");

    /// <summary>
    /// The length P of a state's version 1 part, walked as 015's layout gives it: the 12-byte header, each
    /// character's 52 + 30 × <c>weaponCount</c> bytes, 49 bytes per projectile, then the six event lists,
    /// each a <c>u16</c> count and its records.
    /// </summary>
    private static int V1PartLength(ReadOnlySpan<byte> state, string label)
    {
        Assert.True(state.Length >= V1HeaderLength, $"{label}: a {state.Length}-byte initial state has no version 1 header");
        var characters = BinaryPrimitives.ReadUInt16LittleEndian(state[4..]);
        var projectiles = BinaryPrimitives.ReadUInt16LittleEndian(state[6..]);
        var offset = V1HeaderLength;
        for (var c = 0; c < characters; c++)
        {
            Assert.True(offset + CharacterBaseLength <= state.Length, $"{label}: character {c} runs past the {state.Length}-byte initial state");
            offset += CharacterBaseLength + (WeaponLength * state[offset + WeaponCountOffset]);
        }

        offset += ProjectileLength * projectiles;
        foreach (var recordLength in V1EventRecordLengths)
        {
            Assert.True(offset + 2 <= state.Length, $"{label}: an event count at {offset} runs past the {state.Length}-byte initial state");
            offset += 2 + (recordLength * BinaryPrimitives.ReadUInt16LittleEndian(state[offset..]));
        }

        Assert.True(offset <= state.Length, $"{label}: the version 1 part runs to {offset}, past the {state.Length}-byte initial state");
        return offset;
    }

    /// <summary>
    /// Decodes <paramref name="bin"/> once and returns the <see cref="CoreFormatException"/> it threw, or
    /// null when it decoded, with the decoded stream in <paramref name="decoded"/> (null when refused).
    /// </summary>
    private static CoreFormatException? DecodeOnce(byte[] bin, out RecordedStream? decoded)
    {
        decoded = null;
        try
        {
            decoded = RecordedStream.Decode(bin);
            return null;
        }
        catch (CoreFormatException refusal)
        {
            return refusal;
        }
    }

    /// <summary>
    /// A refusal case's JSON, read with <see cref="JsonDocument"/>: it must be a stream refusal of this name.
    /// Returns its <c>formatVersion</c>, <c>base</c>, <c>refusedAt</c>, whether it has an <c>engine</c> member
    /// and its value (null for <c>null</c>), its <c>collisionFixtures</c> (null when absent), its
    /// <c>expectedError</c> (null when absent) and its <c>expectedConfigErrors</c> (empty when absent).
    /// </summary>
    private static RefusalCase ReadRefusalCase(string caseName)
    {
        var label = $"{StreamFormat}/{caseName}";
        using var document = GoldenFixtures.ReadJson(StreamFormat, caseName);
        var root = document.RootElement;
        Assert.Equal(StreamFormat, StringMember(root, "format", label));
        Assert.Equal(caseName, StringMember(root, "case", label));
        Assert.Equal("refusal", StringMember(root, "kind", label));
        Assert.True(
            root.TryGetProperty("formatVersion", out var version) && version.ValueKind == JsonValueKind.Number && version.TryGetInt64(out _),
            $"{label}.json has no integer formatVersion");
        var baseName = StringMember(root, "base", label);
        var refusedAt = root.TryGetProperty("refusedAt", out _) ? StringMember(root, "refusedAt", label) : null;

        var hasEngine = root.TryGetProperty("engine", out var engine);
        string? engineName = null;
        if (hasEngine)
        {
            Assert.True(engine.ValueKind is JsonValueKind.String or JsonValueKind.Null, $"{label}.json's engine is {engine.GetRawText()}, not a name or null");
            engineName = engine.ValueKind == JsonValueKind.String ? engine.GetString() : null;
        }

        string[]? fixtures = null;
        if (root.TryGetProperty("collisionFixtures", out var fixtureArray))
        {
            Assert.True(fixtureArray.ValueKind == JsonValueKind.Array, $"{label}.json's collisionFixtures is {fixtureArray.GetRawText()}, not an array");
            fixtures = [.. fixtureArray.EnumerateArray().Select(name => name.GetString() ?? throw new InvalidDataException($"{label}.json's collisionFixtures holds a {name.ValueKind}"))];
        }

        (FormatErrorCode Code, long Offset, string Field)? expectedError = null;
        if (root.TryGetProperty("expectedError", out var error))
        {
            var codeName = StringMember(error, "code", label + ".json expectedError");
            Assert.True(Enum.TryParse<FormatErrorCode>(codeName, out var code), $"{label}.json's expectedError.code \"{codeName}\" is not a FormatErrorCode");
            Assert.True(
                error.TryGetProperty("offset", out var offset) && offset.ValueKind == JsonValueKind.Number && offset.TryGetInt64(out _),
                $"{label}.json's expectedError has no integer offset");
            expectedError = (code, offset.GetInt64(), StringMember(error, "field", label + ".json expectedError"));
        }

        var configErrors = Array.Empty<(string Path, string Message)>();
        if (root.TryGetProperty("expectedConfigErrors", out var errors))
        {
            Assert.True(errors.ValueKind == JsonValueKind.Array, $"{label}.json's expectedConfigErrors is {errors.GetRawText()}, not an array");
            configErrors = [.. errors.EnumerateArray().Select(item => (StringMember(item, "path", label + ".json expectedConfigErrors"), StringMember(item, "message", label + ".json expectedConfigErrors")))];
        }

        return new RefusalCase(version.GetInt64(), baseName, refusedAt, hasEngine, engineName, fixtures, expectedError, configErrors);
    }

    private static string StringMember(JsonElement element, string name, string where)
    {
        Assert.True(
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String,
            $"{where}: no string member {name}");
        return element.GetProperty(name).GetString()!;
    }

    private static string X16(ulong value) => value.ToString("x16", CultureInfo.InvariantCulture);

    private static ContractRow DecodeRow(int check, FormatErrorCode code, Outcome outcome = Outcome.Refused, string baseName = OneVehicle) =>
        new(Stage.Decode, check, baseName, code, outcome, null, []);

    private static ContractRow OpenRow(FormatErrorCode? code, Outcome outcome, string? engine, string[] collisionFixtures) =>
        new(Stage.Open, null, OneVehicle, code, outcome, engine, collisionFixtures);

    /// <summary>One row of the contract's refusal table; <c>DecodeCheck</c> is the decode check that refuses a decode refusal, null for an open one.</summary>
    private sealed record ContractRow(Stage Stage, int? DecodeCheck, string Base, FormatErrorCode? Code, Outcome Outcome, string? Engine, string[] CollisionFixtures);

    /// <summary>A refusal case's JSON as <see cref="ReadRefusalCase"/> reads it.</summary>
    private sealed record RefusalCase(
        long FormatVersion,
        string Base,
        string? RefusedAt,
        bool HasEngine,
        string? Engine,
        string[]? CollisionFixtures,
        (FormatErrorCode Code, long Offset, string Field)? ExpectedError,
        (string Path, string Message)[] ConfigErrors);

    /// <summary>The version 2 header fields the rows read, and the blocks' starts they give.</summary>
    private readonly record struct Header(
        int Version,
        int HeaderLength,
        int CharacterCount,
        int VehicleCount,
        int Engine,
        int ReleaseLength,
        int ConfigLength,
        int VehicleConfigLength,
        int InitialStateLength,
        int StepsLength,
        long FileLength)
    {
        /// <summary>The vehicle config block's start: <c>116 + configLength</c>.</summary>
        public int VehicleConfigStart => HeaderLengthV2 + ConfigLength;

        /// <summary>The initial state's start, after the vehicle config block.</summary>
        public int StateStart => VehicleConfigStart + VehicleConfigLength;

        /// <summary>The steps block's start, after the initial state.</summary>
        public int StepsStart => StateStart + InitialStateLength;

        /// <summary>The initial state's bytes in <paramref name="bin"/>.</summary>
        public ReadOnlySpan<byte> State(byte[] bin) => bin.AsSpan(StateStart, InitialStateLength);

        public static Header Read(byte[] bin)
        {
            var span = bin.AsSpan();
            return new Header(
                BinaryPrimitives.ReadUInt16LittleEndian(span[VersionOffset..]),
                BinaryPrimitives.ReadUInt16LittleEndian(span[HeaderLengthOffset..]),
                BinaryPrimitives.ReadUInt16LittleEndian(span[CharacterCountOffset..]),
                BinaryPrimitives.ReadUInt16LittleEndian(span[VehicleCountOffset..]),
                span[EngineOffset],
                span[ReleaseLengthOffset],
                checked((int)BinaryPrimitives.ReadUInt32LittleEndian(span[ConfigLengthOffset..])),
                checked((int)BinaryPrimitives.ReadUInt32LittleEndian(span[VehicleConfigLengthOffset..])),
                checked((int)BinaryPrimitives.ReadUInt32LittleEndian(span[InitialStateLengthOffset..])),
                checked((int)BinaryPrimitives.ReadUInt32LittleEndian(span[StepsLengthOffset..])),
                checked((long)BinaryPrimitives.ReadUInt64LittleEndian(span[FileLengthOffset..])));
        }
    }

    /// <summary>
    /// A factory that wraps each engine <c>inner</c> creates in a <see cref="CountingEngine"/>, so a row can
    /// assert how many engine instances an open created, how often their <c>Step</c> ran, and that each was
    /// disposed; the wrapped engine's results are unchanged.
    /// </summary>
    private sealed class CountingFactory(IVehicleEngineFactory inner) : IVehicleEngineFactory
    {
        private readonly List<CountingEngine> _created = [];

        public EngineIdentity Identity => inner.Identity;

        /// <summary>Every engine <see cref="Create"/> made, in order.</summary>
        public IReadOnlyList<CountingEngine> Created => _created;

        public IVehicleEngine Create()
        {
            var engine = new CountingEngine(inner.Create());
            _created.Add(engine);
            return engine;
        }
    }

    /// <summary>An engine that passes every call to <c>inner</c>, counting its <see cref="Step"/> and <see cref="Dispose"/> calls.</summary>
    private sealed class CountingEngine(IVehicleEngine inner) : IVehicleEngine
    {
        public int StepCount { get; private set; }

        public int DisposeCount { get; private set; }

        public EngineIdentity Identity => inner.Identity;

        public EngineResult Load(ReadOnlySpan<StaticTriangle> triangles, CompiledVehicleConfig config) => inner.Load(triangles, config);

        public EngineResult Begin(ReadOnlySpan<uint> vehicleIds) => inner.Begin(vehicleIds);

        public EngineResult Step(ReadOnlySpan<VehicleBody> bodiesIn, Span<VehicleBody> bodiesOut, float substepLength)
        {
            StepCount++;
            return inner.Step(bodiesIn, bodiesOut, substepLength);
        }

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
