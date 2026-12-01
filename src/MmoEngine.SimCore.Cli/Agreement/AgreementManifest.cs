using System.Buffers;
using System.Globalization;
using System.Text.Json;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Inputs;

namespace MmoEngine.SimCore.Cli.Agreement;

/// <summary>
/// The agreement work directory's <c>manifest.json</c>
/// (specs/015-shared-simulation-core/contracts/simcore-cli.md#manifestjson): the core's rules revision and
/// format versions when it was prepared, the seeds, every stream, the perturbation, the cross-build tables
/// and the refusals. <see cref="ToJson"/> writes it with <see cref="Utf8JsonWriter"/> in the contract
/// example's field order, indented with <c>\n</c> line breaks; <see cref="ReadVersions"/> and
/// <see cref="Read"/> read it back with <see cref="System.Text.Json"/>. 64-bit checksums, hashes and salts
/// are 16 lowercase hex digits.
/// </summary>
/// <remarks>
/// Manifest version 2 (016, specs/016-vehicle-physics-selection/contracts/vehicles-cli.md#manifest-version-2) is a
/// vehicle work directory's, which <c>agreement prepare --engine</c> writes: 015's members, the five format versions,
/// and <see cref="Vehicles"/>' members (the build modes, the vehicle rules revision, the engine identity and its
/// browser host, the record layout, the windows and the injected fault), each stream's vehicle count and window
/// length, and each batch's vehicle config block. Version 1 is 015's manifest, field for field.
/// </remarks>
/// <param name="FormatVersion">The manifest's own version, <see cref="CurrentFormatVersion"/>.</param>
/// <param name="RulesRevision">The core's <see cref="SimCoreVersion.RulesRevision"/> when the directory was prepared.</param>
/// <param name="Formats">The core's format versions when the directory was prepared.</param>
/// <param name="FirstSeed">The first generated seed.</param>
/// <param name="LastSeed">The last generated seed.</param>
/// <param name="Streams">The committed streams in name order, then the generated ones in seed order.</param>
/// <param name="Perturbation">The one-ulp check's stream, step and field (SC-002).</param>
/// <param name="Tables">The cross-build table files.</param>
/// <param name="Refusals">The streams every build must refuse.</param>
/// <param name="Vehicles">A manifest version 2's vehicle members; null for version 1.</param>
internal sealed record AgreementManifest(
    int FormatVersion,
    uint RulesRevision,
    ManifestFormats Formats,
    int FirstSeed,
    int LastSeed,
    IReadOnlyList<ManifestStream> Streams,
    ManifestPerturbation Perturbation,
    ManifestTables Tables,
    IReadOnlyList<ManifestRefusal> Refusals,
    ManifestVehicles? Vehicles = null)
{
    /// <summary>015's manifest version, which <c>agreement prepare</c> without <c>--engine</c> writes.</summary>
    public const int CurrentFormatVersion = 1;

    /// <summary>The vehicle work directory's manifest version (016), which <c>agreement prepare --engine</c> writes.</summary>
    public const int VehicleFormatVersion = 2;

    /// <summary>A version 2 manifest's record layout (contracts/vehicle-formats.md#step-record-version-2).</summary>
    public const int VehicleRecordLayout = 2;

    /// <summary>A committed stream's <c>origin</c>.</summary>
    public const string Committed = "committed";

    /// <summary>A generated stream's <c>origin</c>.</summary>
    public const string Generated = "generated";

    private const string Root = "$";

    private static readonly JsonWriterOptions WriterOptions = new() { Indented = true, NewLine = "\n" };

    /// <summary>The manifest as UTF-8 JSON, in the contract example's field order, ending with a line break.</summary>
    public byte[] ToJson()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("formatVersion", FormatVersion);
            writer.WriteNumber("rulesRevision", RulesRevision);
            writer.WriteStartObject("formats");
            writer.WriteNumber("inputCommand", Formats.InputCommand);
            writer.WriteNumber("collisionData", Formats.CollisionData);
            writer.WriteNumber("recordedStream", Formats.RecordedStream);
            if (Vehicles is not null)
            {
                writer.WriteNumber("stateSerialization", Formats.StateSerialization ?? 0);
                writer.WriteNumber("vehicleConfig", Formats.VehicleConfig ?? 0);
            }

            writer.WriteEndObject();
            if (Vehicles is { } vehicles)
            {
                WriteVehicles(writer, vehicles);
            }

            writer.WriteStartObject("seeds");
            writer.WriteNumber("first", FirstSeed);
            writer.WriteNumber("last", LastSeed);
            writer.WriteEndObject();
            writer.WriteStartArray("streams");
            foreach (var stream in Streams)
            {
                WriteStream(writer, stream);
            }

            writer.WriteEndArray();
            writer.WriteStartObject("perturbation");
            writer.WriteString("stream", Perturbation.Stream);
            writer.WriteNumber("step", Perturbation.Step);
            writer.WriteString("field", Perturbation.Field);
            writer.WriteEndObject();
            writer.WriteStartObject("tables");
            writer.WriteString("inputs", Tables.Inputs);
            writer.WriteString("config", Tables.Config);
            writer.WriteString("serverResults", Tables.ServerResults);
            writer.WriteEndObject();
            writer.WriteStartArray("refusals");
            foreach (var refusal in Refusals)
            {
                writer.WriteStartObject();
                writer.WriteString("name", refusal.Name);
                writer.WriteString("stream", refusal.Stream);
                writer.WriteString("collision", refusal.Collision);
                writer.WriteString("expected", refusal.Expected);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            if (Vehicles is { } withFault)
            {
                if (withFault.InjectedFault is { } fault)
                {
                    writer.WriteStartObject("injectedFault");
                    writer.WriteString("fault", fault.Fault);
                    writer.WriteString("stream", fault.Stream);
                    writer.WriteNumber("step", fault.Step);
                    writer.WriteEndObject();
                }
                else
                {
                    writer.WriteNull("injectedFault");
                }
            }

            writer.WriteEndObject();
        }

        return [.. buffer.WrittenSpan, (byte)'\n'];
    }

    /// <summary>
    /// The versions a manifest was prepared under, read before anything else so a manifest from other rules or
    /// formats is reported as not comparable rather than read. <c>formatVersion</c> is read first. A version 1
    /// manifest must hold <c>rulesRevision</c> and 015's three <c>formats</c>; a version 2 manifest (016) must also
    /// hold the five formats, <c>vehicleRulesRevision</c> and the <c>engine</c> identity. A manifest of another version
    /// may be shaped differently and names no format set this reader knows, so only its <c>rulesRevision</c> is taken,
    /// when it is present and a whole number in range, and is otherwise null and not compared; its formats are not read.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// <c>formatVersion</c> is missing or not a whole number in range, or, in a manifest of version 1 or 2, another
    /// version or the engine identity is.
    /// </exception>
    public static ManifestVersions ReadVersions(JsonElement root)
    {
        var formatVersion = Int(root, "formatVersion", Root);
        if (formatVersion is CurrentFormatVersion or VehicleFormatVersion)
        {
            var (rulesRevision, formats) = ReadRulesAndFormats(root, formatVersion);
            return formatVersion == CurrentFormatVersion
                ? new ManifestVersions(formatVersion, rulesRevision, formats)
                : new ManifestVersions(formatVersion, rulesRevision, formats)
                {
                    VehicleRulesRevision = UInt(root, "vehicleRulesRevision", Root),
                    Engine = ReadEngine(root),
                };
        }

        // formatVersion was read, so the root is an object.
        return new ManifestVersions(formatVersion, Optional(root, "rulesRevision", static (JsonElement e, out uint v) => e.TryGetUInt32(out v)), null);
    }

    /// <summary>
    /// The whole manifest, read in its format version's shape, 1 or 2: <c>agreement compare</c> reports a
    /// manifest of another format version through <see cref="ReadVersions"/> before it calls this. Stream
    /// names must match <c>^[a-z0-9-]+$</c>, be unique and not be <c>tables</c>. A version 2 manifest's
    /// <c>modes</c> must be a non-empty list of build modes, each once, in their order.
    /// </summary>
    /// <exception cref="InvalidDataException">A member is missing, of the wrong kind or out of range, a stream name or the modes are refused, or the format version is neither 1 nor 2.</exception>
    public static AgreementManifest Read(JsonElement root)
    {
        var formatVersion = Int(root, "formatVersion", Root);
        if (formatVersion is not (CurrentFormatVersion or VehicleFormatVersion))
        {
            throw Unreadable(string.Create(CultureInfo.InvariantCulture, $"$.formatVersion {formatVersion} is not 1 or 2"));
        }

        var vehicleManifest = formatVersion == VehicleFormatVersion;
        var (rulesRevision, formats) = ReadRulesAndFormats(root, formatVersion);
        var seeds = Member(root, "seeds", Root, JsonValueKind.Object);
        var streams = new List<ManifestStream>();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var entry in Member(root, "streams", Root, JsonValueKind.Array).EnumerateArray())
        {
            var path = string.Create(CultureInfo.InvariantCulture, $"$.streams[{index++}]");
            var stream = ReadStream(entry, path, vehicleManifest);
            if (!IsStreamName(stream.Name) || !names.Add(stream.Name))
            {
                throw Unreadable($"{path}.name {stream.Name} is not a unique name of lowercase letters, digits and hyphens, other than tables");
            }

            streams.Add(stream);
        }

        var perturbation = Member(root, "perturbation", Root, JsonValueKind.Object);
        var tables = Member(root, "tables", Root, JsonValueKind.Object);
        var refusals = new List<ManifestRefusal>();
        index = 0;
        foreach (var entry in Member(root, "refusals", Root, JsonValueKind.Array).EnumerateArray())
        {
            var path = string.Create(CultureInfo.InvariantCulture, $"$.refusals[{index++}]");
            refusals.Add(new ManifestRefusal(Text(entry, "name", path), Text(entry, "stream", path), Text(entry, "collision", path), Text(entry, "expected", path)));
        }

        return new AgreementManifest(
            formatVersion,
            rulesRevision,
            formats,
            Int(seeds, "first", "$.seeds"),
            Int(seeds, "last", "$.seeds"),
            streams,
            new ManifestPerturbation(Text(perturbation, "stream", "$.perturbation"), UInt(perturbation, "step", "$.perturbation"), Text(perturbation, "field", "$.perturbation")),
            new ManifestTables(Text(tables, "inputs", "$.tables"), Text(tables, "config", "$.tables"), Text(tables, "serverResults", "$.tables")),
            refusals,
            vehicleManifest ? ReadVehicles(root) : null);
    }

    /// <summary>Whether <paramref name="name"/> is a stream name: lowercase letters, digits and hyphens, and not <c>tables</c>.</summary>
    public static bool IsStreamName(string name) =>
        name.Length > 0 && name != "tables" && name.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-');

    /// <summary>
    /// <c>rulesRevision</c> and <c>formats</c> in the shape of <paramref name="formatVersion"/>, each required: 015's
    /// three formats, and for version 2 also <c>stateSerialization</c> and <c>vehicleConfig</c>.
    /// </summary>
    private static (uint RulesRevision, ManifestFormats Formats) ReadRulesAndFormats(JsonElement root, int formatVersion)
    {
        var formats = Member(root, "formats", Root, JsonValueKind.Object);
        var read = new ManifestFormats(Int(formats, "inputCommand", "$.formats"), Int(formats, "collisionData", "$.formats"), Int(formats, "recordedStream", "$.formats"));
        if (formatVersion == VehicleFormatVersion)
        {
            read = read with { StateSerialization = Int(formats, "stateSerialization", "$.formats"), VehicleConfig = Int(formats, "vehicleConfig", "$.formats") };
        }

        return (UInt(root, "rulesRevision", Root), read);
    }

    /// <summary>A version 2 manifest's <c>engine</c>: the engine's name, its release and its fingerprint (16 lowercase hex digits).</summary>
    private static ManifestEngine ReadEngine(JsonElement root)
    {
        const string Path = "$.engine";
        var engine = Member(root, "engine", Root, JsonValueKind.Object);
        return new ManifestEngine(Text(engine, "engine", Path), Text(engine, "release", Path), HexValue(engine, "fingerprint", Path));
    }

    /// <summary>A version 2 manifest's vehicle members.</summary>
    private static ManifestVehicles ReadVehicles(JsonElement root)
    {
        var modes = new List<string>();
        var index = 0;
        foreach (var mode in Member(root, "modes", Root, JsonValueKind.Array).EnumerateArray())
        {
            var path = string.Create(CultureInfo.InvariantCulture, $"$.modes[{index++}]");
            modes.Add(mode.ValueKind == JsonValueKind.String ? mode.GetString()! : throw Unreadable($"{path} is not a JSON string"));
        }

        if (!BuildNames.TryParseModes(string.Join(',', modes), out var parsed))
        {
            throw Unreadable($"$.modes [{string.Join(", ", modes)}] is not a non-empty list of {string.Join(", ", BuildNames.Modes)}, each once, in that order");
        }

        var host = Member(root, "host", Root, JsonValueKind.Object);
        var windows = Member(root, "windows", Root, JsonValueKind.Object);
        var seconds = Member(windows, "seconds", "$.windows", JsonValueKind.Number);
        if (!seconds.TryGetDecimal(out var windowSeconds) || windowSeconds <= 0)
        {
            throw Unreadable($"$.windows.seconds {seconds.GetRawText()} is not a positive number");
        }

        var recordLayout = Int(root, "recordLayout", Root);
        if (recordLayout != VehicleRecordLayout)
        {
            throw Unreadable(string.Create(CultureInfo.InvariantCulture, $"$.recordLayout {recordLayout} is not {VehicleRecordLayout}"));
        }

        ManifestInjectedFault? injected = null;
        if (Member(root, "injectedFault", Root, JsonValueKind.Undefined) is { ValueKind: JsonValueKind.Object } fault)
        {
            injected = new ManifestInjectedFault(Text(fault, "fault", "$.injectedFault"), Text(fault, "stream", "$.injectedFault"), UInt(fault, "step", "$.injectedFault"));
        }

        return new ManifestVehicles(
            parsed,
            UInt(root, "vehicleRulesRevision", Root),
            ReadEngine(root),
            new ManifestHost(Text(host, "assembly", "$.host"), Text(host, "exportsPath", "$.host"), OptionalText(host, "engineGlue", "$.host"), OptionalText(host, "engineSha256", "$.host")),
            recordLayout,
            windowSeconds,
            injected);
    }

    private static void WriteVehicles(Utf8JsonWriter writer, ManifestVehicles vehicles)
    {
        writer.WriteStartArray("modes");
        foreach (var mode in vehicles.Modes)
        {
            writer.WriteStringValue(mode);
        }

        writer.WriteEndArray();
        writer.WriteNumber("vehicleRulesRevision", vehicles.VehicleRulesRevision);
        writer.WriteStartObject("engine");
        writer.WriteString("engine", vehicles.Engine.Engine);
        writer.WriteString("release", vehicles.Engine.Release);
        writer.WriteString("fingerprint", Hex(vehicles.Engine.Fingerprint));
        writer.WriteEndObject();
        writer.WriteStartObject("host");
        writer.WriteString("assembly", vehicles.Host.Assembly);
        writer.WriteString("exportsPath", vehicles.Host.ExportsPath);
        writer.WriteString("engineGlue", vehicles.Host.EngineGlue);
        writer.WriteString("engineSha256", vehicles.Host.EngineSha256);
        writer.WriteEndObject();
        writer.WriteNumber("recordLayout", vehicles.RecordLayout);
        writer.WriteStartObject("windows");
        writer.WriteNumber("seconds", vehicles.WindowSeconds);
        writer.WriteEndObject();
    }

    private static void WriteStream(Utf8JsonWriter writer, ManifestStream stream)
    {
        writer.WriteStartObject();
        writer.WriteString("name", stream.Name);
        writer.WriteString("origin", stream.Origin);
        writer.WriteNumber("seed", stream.Seed);
        writer.WriteString("file", stream.File);
        writer.WriteString("collision", stream.Collision);
        writer.WriteString("collisionChecksum", Hex(stream.CollisionChecksum));
        writer.WriteNumber("stepRateHz", stream.StepRateHz);
        writer.WriteNumber("steps", stream.Steps);
        writer.WriteNumber("characters", stream.Characters);
        if (stream.Vehicles is { } vehicles)
        {
            writer.WriteNumber("vehicles", vehicles);
            writer.WriteNumber("windowSteps", stream.WindowSteps ?? 0);
        }

        writer.WriteString("serverRecords", stream.ServerRecords);
        writer.WriteString("finalHash", Hex(stream.FinalHash));
        if (stream.Batch is { } batch)
        {
            writer.WriteStartObject("batch");
            writer.WriteString("config", batch.Config);
            if (batch.VehicleConfig is { } vehicleConfig)
            {
                writer.WriteString("vehicleConfig", vehicleConfig);
            }

            writer.WriteString("initialState", batch.InitialState);
            writer.WriteString("commands", batch.Commands);
            writer.WriteString("matchSalt", Hex(batch.MatchSalt));
            writer.WriteEndObject();
        }
        else
        {
            writer.WriteNull("batch");
        }

        writer.WriteEndObject();
    }

    private static ManifestStream ReadStream(JsonElement entry, string path, bool vehicleManifest)
    {
        ManifestBatch? batch = null;
        if (Member(entry, "batch", path, JsonValueKind.Undefined) is { ValueKind: not JsonValueKind.Null } node)
        {
            var batchPath = path + ".batch";
            batch = new ManifestBatch(Text(node, "config", batchPath), Text(node, "initialState", batchPath), Text(node, "commands", batchPath), HexValue(node, "matchSalt", batchPath))
            {
                VehicleConfig = vehicleManifest ? Text(node, "vehicleConfig", batchPath) : null,
            };
        }

        var windowSteps = vehicleManifest ? Int(entry, "windowSteps", path) : (int?)null;
        if (windowSteps is < 1)
        {
            throw Unreadable(string.Create(CultureInfo.InvariantCulture, $"{path}.windowSteps {windowSteps} is not a positive whole number"));
        }

        return new ManifestStream(
            Text(entry, "name", path),
            Text(entry, "origin", path),
            Number(entry, "seed", path, static (JsonElement e, out ulong v) => e.TryGetUInt64(out v)),
            Text(entry, "file", path),
            Text(entry, "collision", path),
            HexValue(entry, "collisionChecksum", path),
            Int(entry, "stepRateHz", path),
            Int(entry, "steps", path),
            Int(entry, "characters", path),
            Text(entry, "serverRecords", path),
            HexValue(entry, "finalHash", path),
            batch)
        {
            Vehicles = vehicleManifest ? Int(entry, "vehicles", path) : null,
            WindowSteps = windowSteps,
        };
    }

    /// <summary>
    /// The member <paramref name="name"/> of the object <paramref name="obj"/>, which must be of
    /// <paramref name="kind"/>; <see cref="JsonValueKind.Undefined"/> accepts an object or null.
    /// </summary>
    private static JsonElement Member(JsonElement obj, string name, string path, JsonValueKind kind)
    {
        if (obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty(name, out var value)
            && (value.ValueKind == kind || (kind == JsonValueKind.Undefined && value.ValueKind is JsonValueKind.Object or JsonValueKind.Null)))
        {
            return value;
        }

        var expected = kind == JsonValueKind.Undefined ? "an object or null" : "a JSON " + kind.ToString().ToLowerInvariant();
        throw Unreadable($"{path}.{name} is missing or is not {expected}");
    }

    private static string Text(JsonElement obj, string name, string path) => Member(obj, name, path, JsonValueKind.String).GetString()!;

    /// <summary>The member <paramref name="name"/>, which must be a string or null.</summary>
    private static string? OptionalText(JsonElement obj, string name, string path)
    {
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.String or JsonValueKind.Null)
        {
            return value.GetString();
        }

        throw Unreadable($"{path}.{name} is missing or is not a JSON string or null");
    }

    private static int Int(JsonElement obj, string name, string path) =>
        Number(obj, name, path, static (JsonElement e, out int v) => e.TryGetInt32(out v));

    private static uint UInt(JsonElement obj, string name, string path) =>
        Number(obj, name, path, static (JsonElement e, out uint v) => e.TryGetUInt32(out v));

    /// <summary>
    /// The whole number <paramref name="name"/> of <paramref name="obj"/>, or null when <paramref name="obj"/>
    /// is not an object, or the member is missing, not a number or out of range.
    /// </summary>
    private static T? Optional<T>(JsonElement obj, string name, TryGet<T> get)
        where T : struct =>
        obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.Number
            && get(value, out var number)
            ? number
            : null;

    private static T Number<T>(JsonElement obj, string name, string path, TryGet<T> get)
    {
        var value = Member(obj, name, path, JsonValueKind.Number);
        return get(value, out var number)
            ? number
            : throw Unreadable($"{path}.{name} {value.GetRawText()} is not a whole number in range");
    }

    /// <summary>A 64-bit value written as 16 lowercase hex digits.</summary>
    private static ulong HexValue(JsonElement obj, string name, string path)
    {
        var text = Text(obj, name, path);
        return text.Length == 16 && text.All(char.IsAsciiHexDigitLower) && ulong.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
            ? value
            : throw Unreadable($"{path}.{name} {text} is not 16 lowercase hex digits");
    }

    private static string Hex(ulong value) => value.ToString("x16", CultureInfo.InvariantCulture);

    /// <summary>A manifest that cannot be read: the message names <c>manifest.json</c> and the JSON path.</summary>
    private static InvalidDataException Unreadable(string problem) => new(string.Concat(WorkDirectory.ManifestFile, ": ", problem));

    private delegate bool TryGet<T>(JsonElement element, out T value);
}

/// <summary>
/// The versions a manifest was prepared under. Every one is set in a manifest of version 1 or 2 (the vehicle
/// members in version 2 only); in a manifest of another version, only the rules revision is taken, null when it is
/// missing or unreadable, and the formats are null.
/// </summary>
internal sealed record ManifestVersions(int FormatVersion, uint? RulesRevision, ManifestFormats? Formats)
{
    /// <summary>A version 2 manifest's <c>vehicleRulesRevision</c>; null otherwise.</summary>
    public uint? VehicleRulesRevision { get; init; }

    /// <summary>A version 2 manifest's <c>engine</c>; null otherwise.</summary>
    public ManifestEngine? Engine { get; init; }

    /// <summary>
    /// Each way these versions differ from this build's, as <c>NOT COMPARABLE work</c> details naming both
    /// values (US2 scenario 5; 016's US2 scenario 7): the manifest's own format version (1 and 2 are read); the rules
    /// revision; for version 2 the vehicle rules revision; then the formats against the manifest's own version's
    /// (015's input command, collision data and recorded stream, and for version 2 the state serialization and
    /// vehicle config formats); and last, for version 2, the engine identity against <paramref name="thisBuild"/>,
    /// the identity this build gives the manifest's engine (<c>&lt;engine&gt; &lt;release&gt; &lt;fingerprint&gt;</c>), or,
    /// when it is null, a line saying this build has no such engine. A null version is not compared. Empty when the
    /// work directory is comparable.
    /// </summary>
    public IReadOnlyList<string> Differences(string? thisBuild = null)
    {
        var differences = new List<string>();
        if (FormatVersion is not (AgreementManifest.CurrentFormatVersion or AgreementManifest.VehicleFormatVersion))
        {
            differences.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"manifest format version {FormatVersion} in the work directory; this reader supports versions {AgreementManifest.CurrentFormatVersion} and {AgreementManifest.VehicleFormatVersion}"));
        }

        if (RulesRevision is { } rulesRevision && rulesRevision != SimCoreVersion.RulesRevision)
        {
            differences.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"rules revision {rulesRevision} in the work directory; this core implements rules revision {SimCoreVersion.RulesRevision}"));
        }

        if (VehicleRulesRevision is { } vehicleRulesRevision && vehicleRulesRevision != SimCoreVersion.VehicleRulesRevision)
        {
            differences.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"vehicle rules revision {vehicleRulesRevision} in the work directory; this core implements vehicle rules revision {SimCoreVersion.VehicleRulesRevision}"));
        }

        if (Formats is { } formats)
        {
            var supported = FormatVersion == AgreementManifest.VehicleFormatVersion ? ManifestFormats.Vehicle : ManifestFormats.Current;
            AddFormat(differences, "input command", formats.InputCommand, supported.InputCommand);
            AddFormat(differences, "collision data", formats.CollisionData, supported.CollisionData);
            AddFormat(differences, "recorded stream", formats.RecordedStream, supported.RecordedStream);
            AddFormat(differences, "state serialization", formats.StateSerialization, supported.StateSerialization);
            AddFormat(differences, "vehicle config", formats.VehicleConfig, supported.VehicleConfig);
        }

        if (Engine is { } engine)
        {
            var recorded = engine.Describe();
            if (thisBuild is null)
            {
                differences.Add($"engine {recorded} in the work directory; this build has no engine {engine.Engine}");
            }
            else if (!string.Equals(recorded, thisBuild, StringComparison.Ordinal))
            {
                differences.Add($"engine {recorded} in the work directory; this build is {thisBuild}");
            }
        }

        return differences;
    }

    private static void AddFormat(List<string> differences, string format, int? read, int? supported)
    {
        if (read is { } version && supported is { } current && version != current)
        {
            differences.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"{format} format version {version} in the work directory; this reader supports version {current}"));
        }
    }
}

/// <summary>
/// The format versions: input command, collision data and recorded stream, and in a manifest version 2 (016) the
/// state serialization and vehicle config formats, null in version 1.
/// </summary>
internal sealed record ManifestFormats(int InputCommand, int CollisionData, int RecordedStream)
{
    /// <summary>The canonical state version a version 2 stream pins (contracts/vehicle-formats.md#canonical-state-version-2).</summary>
    public const int StateSerializationV2 = 2;

    /// <summary>The vehicle config block's version a version 2 stream pins (contracts/vehicle-formats.md#canonical-state-version-2).</summary>
    public const int VehicleConfigV1 = 1;

    /// <summary>
    /// This build's format versions for a version 1 manifest: the recorded stream's is
    /// <c>RecordedStream.FormatVersionV1</c>, the version 015's work directories hold, not the newest
    /// <c>RecordedStream.FormatVersion</c> (016), so <c>agreement prepare</c> without <c>--engine</c> writes
    /// 015's manifest unchanged and <c>compare</c> reads it as before
    /// (specs/016-vehicle-physics-selection/contracts/vehicle-formats.md#api).
    /// </summary>
    public static ManifestFormats Current { get; } =
        new(InputCodec.FormatVersion, CollisionFile.FormatVersion, Formats.RecordedStream.FormatVersionV1);

    /// <summary>
    /// This build's format versions for a version 2 manifest (contracts/vehicles-cli.md#manifest-version-2):
    /// <c>{ inputCommand 1, collisionData 1, recordedStream 2, stateSerialization 2, vehicleConfig 1 }</c>.
    /// </summary>
    public static ManifestFormats Vehicle { get; } =
        new(InputCodec.FormatVersion, CollisionFile.FormatVersion, Formats.RecordedStream.FormatVersion)
        {
            StateSerialization = StateSerializationV2,
            VehicleConfig = VehicleConfigV1,
        };

    /// <summary>The canonical state version, in a manifest version 2.</summary>
    public int? StateSerialization { get; init; }

    /// <summary>The vehicle config block's version, in a manifest version 2.</summary>
    public int? VehicleConfig { get; init; }
}

/// <summary>A version 2 manifest's engine identity: the engine's name as <c>--engine</c> takes it, its release and its fingerprint.</summary>
internal sealed record ManifestEngine(string Engine, string Release, ulong Fingerprint)
{
    /// <summary>The identity as the NotComparable lines name it: <c>&lt;engine&gt; &lt;release&gt; &lt;fingerprint as x16&gt;</c>.</summary>
    public string Describe() => string.Create(CultureInfo.InvariantCulture, $"{Engine} {Release} {Fingerprint:x16}");
}

/// <summary>The browser host the runners boot: its assembly, its exports path, and a native engine's glue and hash file (null for managed engines).</summary>
internal sealed record ManifestHost(string Assembly, string ExportsPath, string? EngineGlue, string? EngineSha256);

/// <summary>The injected browser fault: the fault code, the stream and the step the runners pass as <c>perturbStep</c>.</summary>
internal sealed record ManifestInjectedFault(string Fault, string Stream, uint Step);

/// <summary>
/// A version 2 manifest's vehicle members (contracts/vehicles-cli.md#manifest-version-2): the build modes, the vehicle
/// rules revision, the engine identity, the browser host, the record layout, the window length in seconds and the
/// injected fault.
/// </summary>
internal sealed record ManifestVehicles(
    IReadOnlyList<string> Modes,
    uint VehicleRulesRevision,
    ManifestEngine Engine,
    ManifestHost Host,
    int RecordLayout,
    decimal WindowSeconds,
    ManifestInjectedFault? InjectedFault);

/// <summary>One stream of the manifest; paths are relative to the work directory.</summary>
internal sealed record ManifestStream(
    string Name,
    string Origin,
    ulong Seed,
    string File,
    string Collision,
    ulong CollisionChecksum,
    int StepRateHz,
    int Steps,
    int Characters,
    string ServerRecords,
    ulong FinalHash,
    ManifestBatch? Batch)
{
    /// <summary>The stream's vehicle count, in a manifest version 2; null in version 1.</summary>
    public int? Vehicles { get; init; }

    /// <summary>The stream's window length in steps, ⌈windows.seconds × rate⌉, in a manifest version 2; null in version 1.</summary>
    public int? WindowSteps { get; init; }
}

/// <summary>A batchable stream's batch inputs and its header's match salt.</summary>
internal sealed record ManifestBatch(string Config, string InitialState, string Commands, ulong MatchSalt)
{
    /// <summary>The stream's vehicle config block, in a manifest version 2; null in version 1.</summary>
    public string? VehicleConfig { get; init; }
}

/// <summary>The one-ulp check: the stream, the step number and the field it changes.</summary>
internal sealed record ManifestPerturbation(string Stream, uint Step, string Field);

/// <summary>The cross-build table inputs, their config block and the server's results.</summary>
internal sealed record ManifestTables(string Inputs, string Config, string ServerResults);

/// <summary>A stream every build must refuse, the collision file to run it with, and the text its error must contain.</summary>
internal sealed record ManifestRefusal(string Name, string Stream, string Collision, string Expected);
