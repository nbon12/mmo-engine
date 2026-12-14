using System.Text;
using System.Text.Json.Nodes;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Vehicles.Tests.Engines;

/// <summary>
/// The engine pin file's reader (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#engine-identity, the pin
/// file's members; tasks.md T044, T134): every refusal is an <see cref="InvalidDataException"/> whose message is
/// <c>&lt;path&gt;: &lt;member&gt;: &lt;reason&gt;</c> (or <c>&lt;path&gt;: &lt;reason&gt;</c> for the file as a whole), so a
/// command prints the member a person must fix; and a file read from disk is bounded at 1 MiB.
/// </summary>
/// <remarks>
/// Each row edits a copy of a committed pin file, <c>simcore/vehicles/engines/bepu.json</c> or <c>fixture.json</c>, read
/// read-only, and parses the result under the label <c>pin.json</c>.
/// </remarks>
public sealed class PinFileTests
{
    private const string Label = "pin.json";

    /// <summary>
    /// Rows <c>(case, pin file edited, the refusal's message)</c> of <see cref="EachMalformedPinFileIsRefusedNamingItsMember"/>.
    /// </summary>
    public static TheoryData<string, string, string> Malformed => new()
    {
        { "format-version-2", "bepu", "pin.json: formatVersion: must be 1" },
        { "engine-unknown", "bepu", "pin.json: engine: \"havok\" is not one of bepu, jolt, rapier, fixture" },
        { "engine-missing", "bepu", "pin.json: engine: is required" },
        { "release-empty", "bepu", "pin.json: release: \"\" is not 1 to 32 printable ASCII characters (0x21 to 0x7E)" },
        { "release-a-number", "bepu", "pin.json: release: must be a string" },
        { "adapter-revision-zero", "bepu", "pin.json: adapterRevision: must be a positive integer" },
        { "history-free-mode-blank", "bepu", "pin.json: historyFreeMode: must not be empty" },
        { "identity-input-absolute", "bepu", "pin.json: identityInputs[0]: must be a repository-relative file path with / separators" },
        { "identity-input-twice", "bepu", "pin.json: identityInputs[2]: src/MmoEngine.SimCore.Vehicles.Bepu/packages.lock.json is listed more than once" },
        { "identity-inputs-an-object", "bepu", "pin.json: identityInputs: must be a JSON array" },
        { "fault-on-bepu", "bepu", "pin.json: fault: only the fixture engine's pin file names a fault" },
        { "vector-pin-empty", "bepu", "pin.json: vectorPin: must be a non-empty string" },
        { "fault-not-a-code", "fixture", "pin.json: fault: must be a fault code (lowercase letters, digits and single hyphens) or none" },
        { "fault-missing", "fixture", "pin.json: fault: is required: the fixture engine's pin file names its fault, or none" },
    };

    /// <summary>
    /// contracts/engine-adapter.md#engine-identity (the pin file's members and their rules): Given the row's committed pin
    /// file with the row's one edit, When it is parsed, Then <see cref="InvalidDataException"/> is thrown whose message is
    /// exactly the row's, naming the member.
    /// </summary>
    [Theory]
    [MemberData(nameof(Malformed))]
    public void EachMalformedPinFileIsRefusedNamingItsMember(string caseName, string engine, string message)
    {
        var pin = Committed(engine);
        switch (caseName)
        {
            case "format-version-2":
                pin["formatVersion"] = 2;
                break;
            case "engine-unknown":
                pin["engine"] = "havok";
                break;
            case "engine-missing":
                pin.Remove("engine");
                break;
            case "release-empty":
                pin["release"] = string.Empty;
                break;
            case "release-a-number":
                pin["release"] = 2;
                break;
            case "adapter-revision-zero":
                pin["adapterRevision"] = 0;
                break;
            case "history-free-mode-blank":
                pin["historyFreeMode"] = " ";
                break;
            case "identity-input-absolute":
                pin["identityInputs"]![0] = "/etc/passwd";
                break;
            case "identity-input-twice":
                pin["identityInputs"]!.AsArray().Add(pin["identityInputs"]![0]!.GetValue<string>());
                break;
            case "identity-inputs-an-object":
                pin["identityInputs"] = new JsonObject();
                break;
            case "fault-on-bepu":
                pin["fault"] = "none";
                break;
            case "vector-pin-empty":
                pin["vectorPin"] = string.Empty;
                break;
            case "fault-not-a-code":
                pin["fault"] = "Weak_Brake";
                break;
            case "fault-missing":
                pin.Remove("fault");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown row.");
        }

        var refused = Assert.Throws<InvalidDataException>(() => PinFile.Parse(Encoding.UTF8.GetBytes(pin.ToJsonString()), Label));

        Assert.Equal(message, refused.Message);
    }

    /// <summary>
    /// Rows <c>(bytes, the refusal's message, exactly or as its start when it ends with <c>…</c>)</c>: a JSON array, a member
    /// that appears twice, and text that is not JSON.
    /// </summary>
    public static TheoryData<string, string> NotAPinFile => new()
    {
        { "[]", "pin.json: must be a JSON object" },
        { "{\"engine\": \"bepu\", \"engine\": \"jolt\"}", "pin.json: engine: appears more than once" },
        { "{\"engine\": ", "pin.json: is not valid JSON (…" },
    };

    /// <summary>
    /// The file as a whole (contracts/engine-adapter.md#engine-identity, a pin file is one JSON object with each member once):
    /// Given the row's text, When it is parsed, Then <see cref="InvalidDataException"/> is thrown with the row's message.
    /// </summary>
    [Theory]
    [MemberData(nameof(NotAPinFile))]
    public void TextThatIsNotAPinFileIsRefused(string text, string message)
    {
        var refused = Assert.Throws<InvalidDataException>(() => PinFile.Parse(Encoding.UTF8.GetBytes(text), Label));

        if (message.EndsWith('…'))
        {
            Assert.StartsWith(message[..^1], refused.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(message, refused.Message);
        }
    }

    /// <summary>
    /// Given Bepu's committed pin file after a UTF-8 byte order mark, When it is parsed, Then it reads as the file does
    /// without one: its path as given, engine <c>bepu</c>, adapter revision 1, history-free mode
    /// <c>clear-and-readd-every-substep</c>, and the same canonical bytes; and Given a file of 1 MiB and one byte on disk,
    /// When it is read, Then <see cref="InvalidDataException"/> says <c>&lt;path&gt;: the file holds more than 1048576 bytes;
    /// the limit is 1048576</c>.
    /// </summary>
    [Fact]
    public void AByteOrderMarkIsSkippedAndAFileOverTheLimitIsRefused()
    {
        var bytes = RepoPaths.ReadAllBytes("simcore", "vehicles", "engines", "bepu.json");

        var withMark = PinFile.Parse([0xEF, 0xBB, 0xBF, .. bytes], Label);
        var without = PinFile.Parse(bytes, Label);

        Assert.Equal(Label, withMark.Path);
        Assert.Equal("bepu", withMark.Engine);
        Assert.Equal(1, withMark.AdapterRevision);
        Assert.Equal("clear-and-readd-every-substep", withMark.HistoryFreeMode);
        Assert.Equal(without.CanonicalJson.ToArray(), withMark.CanonicalJson.ToArray());

        using var directory = TempDirectories.Create("pin-file-limit");
        var large = directory.Combine("large.json");
        File.WriteAllBytes(large, new byte[PinFile.MaxFileLength + 1]);
        var refused = Assert.Throws<InvalidDataException>(() => PinFile.Read(large));
        Assert.Equal($"{large}: the file holds more than 1048576 bytes; the limit is 1048576", refused.Message);
    }

    /// <summary>A committed pin file, read read-only, as an editable JSON object.</summary>
    private static JsonObject Committed(string engine) =>
        JsonNode.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "engines", engine + ".json"))!.AsObject();
}
