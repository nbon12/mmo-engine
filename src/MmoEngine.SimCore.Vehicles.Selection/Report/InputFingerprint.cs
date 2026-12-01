using System.Buffers.Binary;
using System.Globalization;
using System.IO.Hashing;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.Vehicles.Selection.Config;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Vehicles.Selection.Report;

/// <summary>An engine's entry in the input fingerprint: its name and its <c>EngineIdentityFingerprint</c>, null when its pin file is not committed.</summary>
public sealed record EngineFingerprint(string Engine, string? Fingerprint);

/// <summary>A committed vehicle stream in the input fingerprint: its repository path and its trailer checksum.</summary>
public sealed record StreamChecksum(string Path, string Checksum);

/// <summary>
/// The decision record's input fingerprint (FR-028; contracts/decision-record.md#staleness-check;
/// contracts/selection-report.md, <c>fingerprint</c>): each real candidate's <c>EngineIdentityFingerprint</c>, the vehicle
/// rules revision, the vehicle configuration's and the selection configuration's fingerprints, and every committed
/// vehicle stream with its trailer checksum. The selection run computes it over its repository before its first phase
/// and writes it as the report's <c>fingerprint</c>, which the record copies; the staleness check recomputes it the same
/// way and compares.
/// </summary>
/// <remarks>
/// An engine whose pin file is not committed (Jolt in slice 1, Rapier until its adapter lands) has a null fingerprint,
/// as its candidate's <c>identity.fingerprint</c> is null; committing the pin file changes the fingerprint, which makes a
/// record stale as it should. <see cref="ToJson"/> writes the members in the contract's order, <c>engines</c>,
/// <c>vehicleRulesRevision</c>, <c>vehicleConfig</c>, <c>selectionConfig</c>, <c>streams</c>, with two-space indentation,
/// LF and a final line feed.
/// </remarks>
public sealed class InputFingerprint
{
    /// <summary>The real candidates' engines, in the report's order.</summary>
    public static IReadOnlyList<string> CandidateEngines { get; } = [EngineCatalog.Bepu, EngineCatalog.Jolt, EngineCatalog.Rapier];

    /// <summary>The vehicle configuration the fingerprint covers, under the repository.</summary>
    public const string VehicleConfigPath = "simcore/vehicles/config/default.json";

    /// <summary>The selection configuration the fingerprint covers, under the repository.</summary>
    public const string SelectionConfigPath = "simcore/vehicles/selection.json";

    /// <summary>The folder whose <c>*/*.mmrs</c> streams the fingerprint covers, under the repository: <see cref="EngineCatalog.StreamsRoot"/>.</summary>
    public const string StreamsFolder = EngineCatalog.StreamsRoot;

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>A fingerprint of these parts, the lists as given.</summary>
    /// <exception cref="ArgumentNullException">A part is null.</exception>
    public InputFingerprint(
        IReadOnlyList<EngineFingerprint> engines,
        uint vehicleRulesRevision,
        string vehicleConfig,
        string selectionConfig,
        IReadOnlyList<StreamChecksum> streams)
    {
        ArgumentNullException.ThrowIfNull(engines);
        ArgumentNullException.ThrowIfNull(vehicleConfig);
        ArgumentNullException.ThrowIfNull(selectionConfig);
        ArgumentNullException.ThrowIfNull(streams);
        Engines = [.. engines];
        VehicleRulesRevision = vehicleRulesRevision;
        VehicleConfig = vehicleConfig;
        SelectionConfig = selectionConfig;
        Streams = [.. streams];
    }

    /// <summary><c>bepu</c>, <c>jolt</c> and <c>rapier</c>, each with its fingerprint or null.</summary>
    public IReadOnlyList<EngineFingerprint> Engines { get; }

    /// <summary><c>SimCoreVersion.VehicleRulesRevision</c>.</summary>
    public uint VehicleRulesRevision { get; }

    /// <summary>XxHash64 (seed 0) of the vehicle config block of <see cref="VehicleConfigPath"/>, as 16 lowercase hex digits.</summary>
    public string VehicleConfig { get; }

    /// <summary><c>SelectionConfigFingerprint</c> of <see cref="SelectionConfigPath"/>.</summary>
    public string SelectionConfig { get; }

    /// <summary>Every committed <c>simcore/vehicles/streams/*/*.mmrs</c> by repository path, in ordinal path order.</summary>
    public IReadOnlyList<StreamChecksum> Streams { get; }

    /// <summary>The fingerprint of the inputs committed under <paramref name="repositoryRoot"/>.</summary>
    /// <exception cref="ArgumentException">The root is null or empty.</exception>
    /// <exception cref="InvalidDataException">A configuration, a pin file or a stream cannot be read or does not validate; the message names it.</exception>
    public static InputFingerprint Compute(string repositoryRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(repositoryRoot);
        var root = Path.GetFullPath(repositoryRoot);
        try
        {
            var engines = CandidateEngines.Select(engine => new EngineFingerprint(engine, EngineFingerprintOf(engine, root))).ToArray();
            return new InputFingerprint(engines, SimCoreVersion.VehicleRulesRevision, VehicleConfigFingerprint(root), SelectionFingerprint(root), StreamChecksums(root));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new InvalidDataException($"the input fingerprint cannot be computed: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// <paramref name="engine"/>'s <c>EngineIdentityFingerprint</c> from its committed pin file with no <c>--fault</c>, as 16
    /// lowercase hex digits, or null when its pin file is not committed.
    /// </summary>
    /// <exception cref="InvalidDataException">The pin file is refused.</exception>
    public static string? EngineFingerprintOf(string engine, string repositoryRoot)
    {
        var pin = EngineCatalog.PinFilePath(engine, repositoryRoot);
        return File.Exists(pin)
            ? EngineIdentityFingerprint.Compute(pin, repositoryRoot).ToString("x16", CultureInfo.InvariantCulture)
            : null;
    }

    /// <summary>The fingerprint as the report's <c>fingerprint</c> member, canonical JSON ending with a line feed.</summary>
    public string ToJson()
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            Write(writer);
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    /// <summary>Writes the fingerprint as one JSON object.</summary>
    /// <exception cref="ArgumentNullException">The writer is null.</exception>
    public void Write(Utf8JsonWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStartObject();
        writer.WriteStartArray("engines");
        foreach (var engine in Engines)
        {
            writer.WriteStartObject();
            writer.WriteString("engine", engine.Engine);
            writer.WriteString("fingerprint", engine.Fingerprint);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteNumber("vehicleRulesRevision", VehicleRulesRevision);
        writer.WriteString("vehicleConfig", VehicleConfig);
        writer.WriteString("selectionConfig", SelectionConfig);
        writer.WriteStartArray("streams");
        foreach (var stream in Streams)
        {
            writer.WriteStartObject();
            writer.WriteString("path", stream.Path);
            writer.WriteString("checksum", stream.Checksum);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    /// <summary>XxHash64 (seed 0) of the vehicle config block of the committed vehicle configuration.</summary>
    private static string VehicleConfigFingerprint(string root)
    {
        var load = SimConfigJson.Load(Path.Combine(root, Path.Combine(VehicleConfigPath.Split('/'))));
        if (load.VehicleConfig is not VehicleConfig vehicles)
        {
            var problem = load.Errors.Count > 0 ? $"{load.Errors[0].Path}: {load.Errors[0].Message}" : "it has no vehicles section";
            throw new InvalidDataException($"{VehicleConfigPath}: {problem}");
        }

        return XxHash64.HashToUInt64(VehicleConfigBlock.Encode(vehicles)).ToString("x16", CultureInfo.InvariantCulture);
    }

    /// <summary><c>SelectionConfigFingerprint</c> of the committed selection configuration.</summary>
    private static string SelectionFingerprint(string root)
    {
        var load = SelectionConfigValidator.Load(Path.Combine(root, Path.Combine(SelectionConfigPath.Split('/'))));
        if (load.Config is not { } config)
        {
            var problem = load.Errors.Count > 0 ? $"{load.Errors[0].Path}: {load.Errors[0].Message}" : "it does not validate";
            throw new InvalidDataException($"{SelectionConfigPath}: {problem}");
        }

        return SelectionConfigFingerprint.Compute(config);
    }

    /// <summary>Every <c>simcore/vehicles/streams/*/*.mmrs</c>, opened read-only, by repository path in ordinal order, with its last eight bytes.</summary>
    private static StreamChecksum[] StreamChecksums(string root)
    {
        var folder = Path.Combine(root, Path.Combine(StreamsFolder.Split('/')));
        var streams = new List<StreamChecksum>();
        if (!Directory.Exists(folder))
        {
            return [];
        }

        foreach (var engineFolder in Directory.GetDirectories(folder))
        {
            foreach (var file in Directory.GetFiles(engineFolder, "*.mmrs"))
            {
                var path = $"{StreamsFolder}/{Path.GetFileName(engineFolder)}/{Path.GetFileName(file)}";
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length < sizeof(ulong))
                {
                    throw new InvalidDataException($"{path}: the file is shorter than its 8-byte trailer");
                }

                var trailer = new byte[sizeof(ulong)];
                stream.Seek(-sizeof(ulong), SeekOrigin.End);
                stream.ReadExactly(trailer);
                streams.Add(new StreamChecksum(path, BinaryPrimitives.ReadUInt64LittleEndian(trailer).ToString("x16", CultureInfo.InvariantCulture)));
            }
        }

        return [.. streams.OrderBy(stream => stream.Path, StringComparer.Ordinal)];
    }
}
