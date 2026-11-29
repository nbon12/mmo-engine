using System.Buffers;
using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using MmoEngine.SimCore.Server;

namespace MmoEngine.SimCore.Vehicles.Server;

/// <summary>
/// An engine's pin file, <c>simcore/vehicles/engines/&lt;engine&gt;.json</c>
/// (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#engine-identity; data-model.md, Engine
/// identity): the pinned release, the adapter revision, the sources, toolchains, build and engine settings,
/// the history-free mode and the build inputs whose bytes enter the identity. <see cref="Read"/> checks the
/// members the contract requires and keeps the file's canonical JSON, the bytes
/// <see cref="EngineIdentityFingerprint"/> hashes first.
/// </summary>
/// <remarks>
/// <para>
/// The canonical JSON is the file's tokens in file order with no whitespace between them, every number,
/// string, property name and literal exactly as the file writes it (an escape stays the escape), then one
/// LF. For the fixture it leaves out the top-level <c>fault</c> member, whose fault enters the identity
/// separately (<see cref="EngineIdentityFingerprint.Compute(PinFile, string, string?)"/>).
/// </para>
/// <para>
/// Required members: <c>formatVersion</c> 1; <c>engine</c>, one of <see cref="EngineCatalog.Names"/>;
/// <c>release</c>, 1 to 32 printable ASCII characters (<see cref="EngineIdentity.Release"/>'s rule);
/// <c>adapterRevision</c>, a positive integer; <c>sources</c>, <c>buildSettings</c> and
/// <c>engineSettings</c>, objects; <c>historyFreeMode</c>, a non-empty string; <c>identityInputs</c>, an
/// array of distinct repository-relative paths with <c>/</c> separators; and, in the fixture's file only,
/// <c>fault</c>, a fault code or <c>none</c>. Every other member (<c>toolchains</c>, <c>vectorPin</c>,
/// <c>nativeIdentity</c>, ...) is kept, enters the canonical JSON and is not checked here. A refusal is an
/// <see cref="InvalidDataException"/> whose message is <c>&lt;path&gt;: &lt;member&gt;: &lt;reason&gt;</c>.
/// </para>
/// </remarks>
public sealed class PinFile
{
    /// <summary>The only <c>formatVersion</c> a pin file has.</summary>
    public const int FormatVersion = 1;

    /// <summary>The largest pin file read, 1 MiB.</summary>
    public const int MaxFileLength = 1024 * 1024;

    /// <summary>The fixture's fault member, left out of its canonical JSON.</summary>
    public const string FaultMember = "fault";

    /// <summary>The fault code that means no fault.</summary>
    public const string NoFault = "none";

    /// <summary>The member Bepu's pin file names its vector pin in.</summary>
    public const string VectorPinMember = "vectorPin";

    private static readonly byte[] Utf8ByteOrderMark = [0xEF, 0xBB, 0xBF];

    private readonly byte[] _canonicalJson;

    private PinFile(
        string path,
        string engine,
        string release,
        int adapterRevision,
        string historyFreeMode,
        string? fault,
        string? vectorPin,
        ImmutableArray<string> identityInputs,
        byte[] canonicalJson)
    {
        Path = path;
        Engine = engine;
        Release = release;
        AdapterRevision = adapterRevision;
        HistoryFreeMode = historyFreeMode;
        Fault = fault;
        VectorPin = vectorPin;
        IdentityInputs = identityInputs;
        _canonicalJson = canonicalJson;
    }

    /// <summary>The path the file was read from, as given.</summary>
    public string Path { get; }

    /// <summary>The engine's name, one of <see cref="EngineCatalog.Names"/>.</summary>
    public string Engine { get; }

    /// <summary>The pinned release: 1 to 32 printable ASCII characters.</summary>
    public string Release { get; }

    /// <summary>The adapter's revision, raised whenever the adapter's or the shim's code changes what it computes.</summary>
    public int AdapterRevision { get; }

    /// <summary>How the adapter keeps the engine history-free (research R5).</summary>
    public string HistoryFreeMode { get; }

    /// <summary>The fixture's <c>fault</c> member (a fault code or <see cref="NoFault"/>); null for every other engine.</summary>
    public string? Fault { get; }

    /// <summary>The top-level <c>vectorPin</c> member when the file has one (Bepu's), else null.</summary>
    public string? VectorPin { get; }

    /// <summary>The build inputs whose bytes enter the identity, repository-relative with <c>/</c>, in file order.</summary>
    public ImmutableArray<string> IdentityInputs { get; }

    /// <summary>The canonical JSON, UTF-8, with its final LF (and without the fixture's <c>fault</c> member).</summary>
    public ReadOnlySpan<byte> CanonicalJson => _canonicalJson;

    /// <summary>Reads and checks the pin file at <paramref name="path"/>.</summary>
    /// <exception cref="ArgumentException"><paramref name="path"/> is null or empty.</exception>
    /// <exception cref="IOException">The file cannot be read (<see cref="FileNotFoundException"/> when it does not exist).</exception>
    /// <exception cref="UnauthorizedAccessException">The file may not be read.</exception>
    /// <exception cref="InvalidDataException">The file is longer than <see cref="MaxFileLength"/>, is not JSON, or a member breaks its rule.</exception>
    public static PinFile Read(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        byte[]? bytes;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            bytes = BoundedRead.ReadAtMost(stream, MaxFileLength);
        }

        if (bytes is null)
        {
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"{path}: the file holds more than {MaxFileLength} bytes; the limit is {MaxFileLength}"));
        }

        return Parse(bytes, path);
    }

    /// <summary>Checks the pin file <paramref name="utf8"/>, read from <paramref name="path"/> (used in messages only).</summary>
    /// <exception cref="InvalidDataException">The text is not JSON, or a member breaks its rule.</exception>
    public static PinFile Parse(ReadOnlySpan<byte> utf8, string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (utf8.StartsWith(Utf8ByteOrderMark))
        {
            utf8 = utf8[Utf8ByteOrderMark.Length..];
        }

        var bytes = utf8.ToArray();
        try
        {
            var canonical = Canonicalise(bytes, path, out var isFixture);
            using var document = JsonDocument.Parse(bytes);
            return FromRoot(document.RootElement, path, canonical, isFixture);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // InvalidOperationException: a string that is not valid UTF-8.
            throw new InvalidDataException($"{path}: is not valid JSON ({ex.Message})", ex);
        }
    }

    /// <summary>
    /// The file's canonical JSON with its final LF; for the fixture's file, without its top-level
    /// <see cref="FaultMember"/>. <paramref name="isFixture"/> is whether the top-level <c>engine</c> is the
    /// fixture. The root must be an object, and no top-level member may appear twice.
    /// </summary>
    private static byte[] Canonicalise(ReadOnlySpan<byte> utf8, string path, out bool isFixture)
    {
        // A first pass finds the engine, so the fixture's fault member can be left out of the second.
        isFixture = string.Equals(TopLevelString(utf8, "engine"), EngineCatalog.Fixture, StringComparison.Ordinal);
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Disallow });
        var output = new ArrayBufferWriter<byte>(utf8.Length + 1);
        var hasElement = new Stack<bool>();
        var afterName = false;
        var names = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            if (reader.CurrentDepth == 0 && reader.TokenType != JsonTokenType.StartObject && reader.TokenType != JsonTokenType.EndObject)
            {
                throw new InvalidDataException($"{path}: must be a JSON object");
            }

            switch (reader.TokenType)
            {
                case JsonTokenType.StartObject:
                case JsonTokenType.StartArray:
                    Separate(output, hasElement, ref afterName);
                    output.Write(reader.TokenType == JsonTokenType.StartObject ? "{"u8 : "["u8);
                    hasElement.Push(false);
                    break;
                case JsonTokenType.EndObject:
                case JsonTokenType.EndArray:
                    hasElement.Pop();
                    output.Write(reader.TokenType == JsonTokenType.EndObject ? "}"u8 : "]"u8);
                    break;
                case JsonTokenType.PropertyName:
                    if (reader.CurrentDepth == 1)
                    {
                        var name = reader.GetString()!;
                        if (!names.Add(name))
                        {
                            throw new InvalidDataException($"{path}: {name}: appears more than once");
                        }

                        if (isFixture && name == FaultMember)
                        {
                            reader.Skip();
                            break;
                        }
                    }

                    Separate(output, hasElement, ref afterName);
                    output.Write("\""u8);
                    output.Write(reader.ValueSpan);
                    output.Write("\":"u8);
                    afterName = true;
                    break;
                case JsonTokenType.String:
                    Separate(output, hasElement, ref afterName);
                    output.Write("\""u8);
                    output.Write(reader.ValueSpan);
                    output.Write("\""u8);
                    break;
                default:
                    // Numbers, true, false and null: their own text.
                    Separate(output, hasElement, ref afterName);
                    output.Write(reader.ValueSpan);
                    break;
            }
        }

        output.Write("\n"u8);
        return output.WrittenSpan.ToArray();
    }

    /// <summary>
    /// Writes the comma before a value or property name unless it is the first in its container or the value
    /// of the property name just written, and marks the container as holding an element.
    /// </summary>
    private static void Separate(ArrayBufferWriter<byte> output, Stack<bool> hasElement, ref bool afterName)
    {
        if (afterName)
        {
            afterName = false;
            return;
        }

        if (hasElement.Count == 0)
        {
            return;
        }

        if (hasElement.Peek())
        {
            output.Write(","u8);
        }
        else
        {
            hasElement.Pop();
            hasElement.Push(true);
        }
    }

    /// <summary>The top-level string member <paramref name="name"/> of a JSON object, or null when it has none.</summary>
    private static string? TopLevelString(ReadOnlySpan<byte> utf8, string name)
    {
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Disallow });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
        {
            return null;
        }

        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var isName = reader.ValueTextEquals(name);
            reader.Read();
            if (isName && reader.TokenType == JsonTokenType.String)
            {
                return reader.GetString();
            }

            reader.Skip();
        }

        return null;
    }

    private static PinFile FromRoot(JsonElement root, string path, byte[] canonical, bool isFixture)
    {
        if (!Required(root, path, "formatVersion", JsonValueKind.Number).TryGetInt32(out var formatVersion) || formatVersion != FormatVersion)
        {
            throw Refused(path, "formatVersion", "must be 1");
        }

        var engine = Required(root, path, "engine", JsonValueKind.String).GetString()!;
        if (!EngineCatalog.IsKnown(engine))
        {
            throw Refused(path, "engine", $"\"{engine}\" is not one of {string.Join(", ", EngineCatalog.Names)}");
        }

        var release = Required(root, path, "release", JsonValueKind.String).GetString()!;
        if (!IsRelease(release))
        {
            throw Refused(path, "release", $"\"{release}\" is not 1 to {EngineIdentity.MaxReleaseLength} printable ASCII characters (0x21 to 0x7E)");
        }

        if (!Required(root, path, "adapterRevision", JsonValueKind.Number).TryGetInt32(out var adapterRevision) || adapterRevision < 1)
        {
            throw Refused(path, "adapterRevision", "must be a positive integer");
        }

        Required(root, path, "sources", JsonValueKind.Object);
        Required(root, path, "buildSettings", JsonValueKind.Object);
        Required(root, path, "engineSettings", JsonValueKind.Object);
        var historyFreeMode = Required(root, path, "historyFreeMode", JsonValueKind.String).GetString()!;
        if (string.IsNullOrWhiteSpace(historyFreeMode))
        {
            throw Refused(path, "historyFreeMode", "must not be empty");
        }

        var inputs = ImmutableArray.CreateBuilder<string>();
        var index = 0;
        foreach (var input in Required(root, path, "identityInputs", JsonValueKind.Array).EnumerateArray())
        {
            var member = string.Create(CultureInfo.InvariantCulture, $"identityInputs[{index}]");
            var relative = input.ValueKind == JsonValueKind.String ? input.GetString()! : null;
            if (relative is null || !IsRepositoryRelative(relative))
            {
                throw Refused(path, member, "must be a repository-relative file path with / separators");
            }

            if (inputs.Contains(relative))
            {
                throw Refused(path, member, $"{relative} is listed more than once");
            }

            inputs.Add(relative);
            index++;
        }

        string? fault = null;
        if (root.TryGetProperty(FaultMember, out var faultElement))
        {
            if (!isFixture)
            {
                throw Refused(path, FaultMember, $"only the {EngineCatalog.Fixture} engine's pin file names a fault");
            }

            fault = faultElement.ValueKind == JsonValueKind.String ? faultElement.GetString() : null;
            if (fault is null || !EngineIdentityFingerprint.IsFaultCode(fault))
            {
                throw Refused(path, FaultMember, $"must be a fault code (lowercase letters, digits and single hyphens) or {NoFault}");
            }
        }
        else if (isFixture)
        {
            throw Refused(path, FaultMember, $"is required: the {EngineCatalog.Fixture} engine's pin file names its fault, or {NoFault}");
        }

        string? vectorPin = null;
        if (root.TryGetProperty(VectorPinMember, out var vectorPinElement))
        {
            vectorPin = vectorPinElement.ValueKind == JsonValueKind.String ? vectorPinElement.GetString() : null;
            if (string.IsNullOrEmpty(vectorPin))
            {
                throw Refused(path, VectorPinMember, "must be a non-empty string");
            }
        }

        return new PinFile(path, engine, release, adapterRevision, historyFreeMode, fault, vectorPin, inputs.ToImmutable(), canonical);
    }

    private static JsonElement Required(JsonElement root, string path, string name, JsonValueKind kind)
    {
        if (!root.TryGetProperty(name, out var member))
        {
            throw Refused(path, name, "is required");
        }

        if (member.ValueKind != kind)
        {
            throw Refused(path, name, kind switch
            {
                JsonValueKind.Number => "must be a number",
                JsonValueKind.String => "must be a string",
                JsonValueKind.Object => "must be a JSON object",
                _ => "must be a JSON array",
            });
        }

        return member;
    }

    private static bool IsRelease(string release) =>
        release.Length is >= 1 and <= EngineIdentity.MaxReleaseLength && release.All(c => c is >= '!' and <= '~');

    /// <summary>A path relative to the repository root with <c>/</c> separators: not rooted, no <c>\</c>, no empty, <c>.</c> or <c>..</c> segment.</summary>
    private static bool IsRepositoryRelative(string relative) =>
        relative.Length > 0
        && !relative.Contains('\\', StringComparison.Ordinal)
        && !System.IO.Path.IsPathRooted(relative)
        && relative.Split('/').All(segment => segment.Length > 0 && segment is not "." and not "..");

    private static InvalidDataException Refused(string path, string member, string reason) => new($"{path}: {member}: {reason}");
}
