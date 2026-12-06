using System.IO.Hashing;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Vehicles.Tests.Engines;

/// <summary>
/// The engine identity fingerprint (FR-002, specs/016-vehicle-physics-selection/contracts/engine-adapter.md#engine-identity;
/// data-model.md, Engine identity; tasks.md T025): XxHash64 (seed 0) over the pin file's canonical JSON
/// followed, for each path in <c>identityInputs</c> in order, by the path's UTF-8 bytes, a zero byte and the
/// file's SHA-256. For the fixture the canonical JSON leaves out the pin file's <c>fault</c> member, and the
/// fault in effect (<c>--fault</c> when given, else that member) follows as its code's UTF-8 bytes and a zero
/// byte, unless it is <c>none</c> or identity-preserving. Any change to the pin file or an input changes the
/// fingerprint; whitespace in the pin file does not. Every committed pin file has the contract's members.
/// </summary>
/// <remarks>
/// <para>
/// The server API these tests call (tasks.md T044): <c>EngineIdentityFingerprint.Compute(string pinFile,
/// string inputRoot, string? fault = null)</c>, the fingerprint of the pin file at <c>pinFile</c>, whose
/// <c>identityInputs</c> paths (repository-relative, with <c>/</c>) are read under <c>inputRoot</c> (the
/// repository root for a committed pin file); <c>fault</c> is the <c>--fault</c> value, or null for the pin
/// file's own <c>fault</c> member.
/// </para>
/// <para>
/// Every expected value is computed here from the contract's byte sequence, with the canonical JSON written
/// by hand: the members in file order with no whitespace between tokens (whitespace inside a string is the
/// string's), numbers and strings as the file writes them, then one LF (the contract's "members in file
/// order, no whitespace, LF"); the SHA-256 enters as its 32 bytes. The temporary pin files use only numbers
/// whose text is their shortest round-trip form and strings with no character JSON would escape, so the
/// canonical text does not depend on how a writer spells either. The temporary files live in a
/// <see cref="TempDirectories"/> directory; the committed pin files under <c>simcore/vehicles/engines/</c>
/// are opened read-only through <see cref="RepoPaths"/>.
/// </para>
/// </remarks>
public sealed class EngineIdentityFingerprintTests
{
    /// <summary>The pin file every non-fault row starts from, as its canonical JSON without the final LF.</summary>
    private const string BasePin =
        """{"formatVersion":1,"engine":"bepu","release":"9.9.9-test","adapterRevision":3,"sources":{"packages":[{"id":"Example.Engine","version":"9.9.9-test","sha256":"0f1e2d3c4b5a6978"}]},"toolchains":{"nativeCompiler":"clang version 18.1.3"},"buildSettings":{"flags":["-ffp-contract=off","-fno-exceptions"],"deterministic":true},"engineSettings":{"velocityIterations":4,"substeps":4,"springFrequency":30,"maximumRecoveryVelocity":0.5,"sleepThreshold":-1},"historyFreeMode":"clear-and-readd-every-substep","identityInputs":["inputs/build.sh","inputs/nested/lock.json"]}""";

    /// <summary>
    /// A fixture-shaped pin file as its canonical JSON without its <c>fault</c> member and without the final
    /// LF; <see cref="FixturePin"/> puts the member back between <c>adapterRevision</c> and <c>sources</c>.
    /// </summary>
    private const string FixturePinWithoutFault =
        """{"formatVersion":1,"engine":"fixture","release":"fixture-1","adapterRevision":1,"sources":{"paths":["inputs/fixture-model.txt"]},"buildSettings":{"analyzer":"MMO1001-MMO1009 at Error"},"engineSettings":{"maxInternalSubsteps":64,"contactFriction":0.5},"historyFreeMode":"stateless","identityInputs":["inputs/fixture-model.txt"]}""";

    /// <summary>Where <see cref="FixturePinWithoutFault"/> takes the <c>fault</c> member: right after <c>adapterRevision</c>.</summary>
    private const string FixtureFaultAfter = "\"adapterRevision\":1,";

    private const string BuildScript = "inputs/build.sh";
    private const string LockFile = "inputs/nested/lock.json";
    private const string FixtureModel = "inputs/fixture-model.txt";

    private static readonly byte[] BuildScriptBytes = "#!/bin/sh\nset -eu\necho build\n"u8.ToArray();
    private static readonly byte[] LockFileBytes = "{\n  \"version\": 1,\n  \"dependencies\": {}\n}\n"u8.ToArray();
    private static readonly byte[] FixtureModelBytes = "semi-implicit Euler, 64 internal substeps\n"u8.ToArray();

    /// <summary>The members every committed pin file has, with their JSON kinds (contracts/engine-adapter.md#engine-identity).</summary>
    private static readonly (string Name, JsonValueKind Kind)[] RequiredMembers =
    [
        ("formatVersion", JsonValueKind.Number),
        ("engine", JsonValueKind.String),
        ("release", JsonValueKind.String),
        ("adapterRevision", JsonValueKind.Number),
        ("sources", JsonValueKind.Object),
        ("buildSettings", JsonValueKind.Object),
        ("engineSettings", JsonValueKind.Object),
        ("historyFreeMode", JsonValueKind.String),
        ("identityInputs", JsonValueKind.Array),
    ];

    /// <summary>One change to the base pin file or to one of its inputs per row.</summary>
    public static TheoryData<string> Changes =>
    [
        "release",
        "adapter-revision",
        "engine-setting",
        "boolean-setting",
        "flag-removed",
        "member-added",
        "member-order",
        "history-free-mode",
        "identity-input-order",
        "identity-input-renamed",
        "first-input-content",
        "second-input-content",
        "second-input-emptied",
    ];

    /// <summary>The same pin file with different whitespace between its tokens, and around it.</summary>
    public static TheoryData<string> Layouts =>
    [
        "compact",
        "compact-with-final-lf",
        "spaces",
        "two-space-indent",
        "tabs-and-crlf",
        "blank-lines-and-trailing-spaces",
    ];

    /// <summary>
    /// Rows <c>(the pin file's fault member, the --fault value or null, the fault in effect for identity)</c>;
    /// the fault in effect is <c>none</c> where the fault is <c>none</c> or identity-preserving.
    /// </summary>
    public static TheoryData<string, string?, string> Faults => new()
    {
        { "none", null, "none" },
        { "weak-brake", null, "weak-brake" },
        { "none", "weak-brake", "weak-brake" },
        { "weak-brake", "weak-brake", "weak-brake" },
        { "weak-brake", "none", "none" },
        { "none", "overshoot-top-speed", "overshoot-top-speed" },
        { "browser-perturb-step-15", null, "none" },
        { "none", "browser-perturb-step-15", "none" },
        { "browser-hidden-accumulator", null, "none" },
        { "none", "browser-hidden-accumulator", "none" },
        { "weak-brake", "browser-perturb-step-15", "none" },
    };

    /// <summary>
    /// Rows <c>(engine, the release its pin file pins)</c>: the pin files Phase 2 commits (T044), and Rapier's (T117),
    /// whose <c>simcore/vehicles/engines/rapier.json</c> and identity inputs land with the Rapier adapter and its
    /// manifest-only crate (T118, research.md R12). Jolt's row is added with its pin file (slice 2).
    /// </summary>
    public static TheoryData<string, string> CommittedPinFiles => new()
    {
        { "fixture", "fixture-1" },
        { "bepu", "2.5.0-beta.33" },
        { "rapier", "0.36.1" },
    };

    /// <summary>
    /// contracts/engine-adapter.md#engine-identity, Fingerprint. Given a pin file written with indentation and
    /// two identity inputs, When its fingerprint is computed, Then it is XxHash64 (seed 0) of the pin file's
    /// canonical JSON (members in file order, no whitespace, then LF), then <c>inputs/build.sh</c>, a zero
    /// byte and that file's SHA-256, then <c>inputs/nested/lock.json</c>, a zero byte and its SHA-256: exactly
    /// the value computed here from those bytes, and not the hash of the file's own bytes.
    /// </summary>
    [Fact]
    public void FingerprintIsXxHash64OfCanonicalPinJsonThenEachInputPathAndSha256()
    {
        using var directory = TempDirectories.Create("engine-identity");
        var pin = WriteCase(directory, BaseCase(), Spread(BasePin, "\n  ") + "\n");

        var actual = EngineIdentityFingerprint.Compute(pin, directory.Path);

        var expected = Expected(BasePin, directory.Path, [BuildScript, LockFile]);
        Assert.True(actual == expected, $"fingerprint {actual:x16}, expected {expected:x16} from the contract's byte sequence");
        var rawFileHash = XxHash64.HashToUInt64(File.ReadAllBytes(pin));
        Assert.True(actual != rawFileHash, $"the fingerprint {actual:x16} is the hash of the file's own bytes, not of its canonical JSON");
    }

    /// <summary>
    /// FR-002 ("any change to them changes the engine's identity"). Given the base pin file and its inputs,
    /// When one member, the members' order, the identity inputs' order or names, or one input's bytes change,
    /// Then the fingerprint differs from the base's and equals the value the contract's sequence gives for the
    /// changed pin file and inputs.
    /// </summary>
    [Theory]
    [MemberData(nameof(Changes))]
    public void ChangingThePinFileOrAnyInputChangesTheFingerprint(string change)
    {
        using var baseDirectory = TempDirectories.Create("engine-identity-base");
        var basePin = WriteCase(baseDirectory, BaseCase(), Spread(BasePin, "\n  ") + "\n");
        var baseFingerprint = EngineIdentityFingerprint.Compute(basePin, baseDirectory.Path);

        var changed = Changed(change);
        using var directory = TempDirectories.Create("engine-identity-changed");
        var pin = WriteCase(directory, changed, Spread(changed.Compact, "\n  ") + "\n");

        var actual = EngineIdentityFingerprint.Compute(pin, directory.Path);

        Assert.True(actual != baseFingerprint, $"{change}: the fingerprint {actual:x16} did not change");
        var expected = Expected(changed.Compact, directory.Path, changed.IdentityInputs);
        Assert.True(actual == expected, $"{change}: fingerprint {actual:x16}, expected {expected:x16}");
    }

    /// <summary>
    /// contracts/engine-adapter.md#engine-identity ("canonical JSON (members in file order, no whitespace,
    /// LF)"). Given the base pin file laid out compactly, with spaces, indented, with tabs and CRLF line ends,
    /// or with blank lines and trailing spaces, When its fingerprint is computed, Then it is the one value the
    /// canonical JSON gives: whitespace between tokens does not enter the identity, while the space inside the
    /// string <c>clang version 18.1.3</c> does, as part of the string.
    /// </summary>
    [Theory]
    [MemberData(nameof(Layouts))]
    public void WhitespaceInThePinFileDoesNotChangeIt(string layout)
    {
        var text = layout switch
        {
            "compact" => BasePin,
            "compact-with-final-lf" => BasePin + "\n",
            "spaces" => Spread(BasePin, " "),
            "two-space-indent" => Spread(BasePin, "\n  ") + "\n",
            "tabs-and-crlf" => Spread(BasePin, "\r\n\t") + "\r\n",
            "blank-lines-and-trailing-spaces" => " \t\n" + Spread(BasePin, "  \n\n\t ") + "  \n\n",
            _ => throw new ArgumentOutOfRangeException(nameof(layout), layout, "Unknown layout."),
        };
        using var directory = TempDirectories.Create("engine-identity-whitespace");
        var pin = WriteCase(directory, BaseCase(), text);

        var actual = EngineIdentityFingerprint.Compute(pin, directory.Path);

        var expected = Expected(BasePin, directory.Path, [BuildScript, LockFile]);
        Assert.True(actual == expected, $"{layout}: fingerprint {actual:x16}, expected {expected:x16}, the compact layout's");
    }

    /// <summary>
    /// contracts/engine-adapter.md#engine-identity ("For the fixture, the canonical JSON leaves out the pin
    /// file's <c>fault</c> member. The fault in effect follows ... unless it is <c>none</c> or
    /// identity-preserving. The fault in effect is <c>--fault</c> when given, else that member"); plan.md,
    /// pre-implementation analysis. Given a fixture pin file whose <c>fault</c> member is the row's, and the
    /// row's <c>--fault</c> value or none, When the fingerprint is computed, Then it is the hash of the pin
    /// file's canonical JSON without its <c>fault</c> member and the input, followed by the fault in effect's
    /// code and a zero byte for a model fault (<c>weak-brake</c>, <c>overshoot-top-speed</c>): different from
    /// <c>none</c>'s, and the same whether the fault comes from the member or from <c>--fault</c>; an
    /// identity-preserving fault (<c>browser-perturb-step-15</c>, <c>browser-hidden-accumulator</c>) gives
    /// exactly <c>none</c>'s fingerprint, and <c>--fault</c> replaces the member. The committed
    /// <c>simcore/vehicles/engines/fixture.json</c>, whose <c>fault</c> is <c>none</c>, behaves the same:
    /// with the row's <c>--fault</c> its fingerprint changes for a model fault and only then.
    /// </summary>
    [Theory]
    [MemberData(nameof(Faults))]
    public void AModelFaultChangesTheFixtureFingerprintAndAnIdentityPreservingOneDoesNot(string pinFault, string? option, string inEffect)
    {
        var label = $"fault member {pinFault}, --fault {option ?? "(none)"}";
        using var directory = TempDirectories.Create("engine-identity-fault");
        var pin = WriteFixturePin(directory, pinFault);

        var actual = EngineIdentityFingerprint.Compute(pin, directory.Path, option);

        var none = Expected(FixturePinWithoutFault, directory.Path, [FixtureModel]);
        var modelFault = inEffect != "none";
        var expected = Expected(FixturePinWithoutFault, directory.Path, [FixtureModel], modelFault ? inEffect : null);
        Assert.True(actual == expected, $"{label}: fingerprint {actual:x16}, expected {expected:x16} (the fault in effect {inEffect})");
        if (modelFault)
        {
            Assert.True(actual != none, $"{label}: the model fault {inEffect} left the fingerprint at none's {none:x16}");
            using var other = TempDirectories.Create("engine-identity-fault-other");
            var fromMember = EngineIdentityFingerprint.Compute(WriteFixturePin(other, inEffect), other.Path);
            var fromOption = EngineIdentityFingerprint.Compute(WriteFixturePin(other, "none"), other.Path, inEffect);
            Assert.True(fromMember == actual, $"{label}: {inEffect} from the fault member gives {fromMember:x16}, not {actual:x16}");
            Assert.True(fromOption == actual, $"{label}: {inEffect} from --fault gives {fromOption:x16}, not {actual:x16}");
        }
        else
        {
            Assert.True(actual == none, $"{label}: fingerprint {actual:x16}, not none's {none:x16}");
        }

        if (pinFault == "none")
        {
            var committed = RepoPaths.Combine("simcore", "vehicles", "engines", "fixture.json");
            var committedNone = EngineIdentityFingerprint.Compute(committed, RepoPaths.Root);
            var committedWithOption = EngineIdentityFingerprint.Compute(committed, RepoPaths.Root, option);
            Assert.True(
                (committedWithOption != committedNone) == modelFault,
                $"{label}: the committed fixture.json gives {committedWithOption:x16} with the option and {committedNone:x16} without it");
        }
    }

    /// <summary>
    /// contracts/engine-adapter.md#engine-identity and data-model.md, Engine identity. Given the committed
    /// <c>simcore/vehicles/engines/&lt;engine&gt;.json</c>, read-only, Then it is a JSON object with
    /// <c>formatVersion</c> 1, <c>engine</c> its own name, <c>release</c> the pinned release (ASCII, 1 to 32
    /// printable bytes, so it fits the stream header's <c>release</c>), <c>adapterRevision</c> a positive
    /// integer, <c>sources</c>, <c>buildSettings</c> and <c>engineSettings</c> objects, a non-empty
    /// <c>historyFreeMode</c>, and <c>identityInputs</c> a list of repository-relative paths with <c>/</c>, each
    /// a committed file. Bepu's names <c>vectorPin: "DOTNET_PreferredVectorBitWidth=128"</c>, its
    /// <c>packages.lock.json</c> as an identity input, and BepuPhysics and BepuUtilities 2.5.0-beta.33 with
    /// their nupkg SHA-256s (64 lowercase hex digits each) in its sources; the fixture's <c>fault</c> is
    /// <c>none</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(CommittedPinFiles))]
    public void EveryCommittedPinFileHasTheRequiredMembers(string engine, string release)
    {
        var path = $"simcore/vehicles/engines/{engine}.json";
        using var document = JsonDocument.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "engines", engine + ".json"));
        var root = document.RootElement;
        Assert.True(root.ValueKind == JsonValueKind.Object, $"{path} is a {root.ValueKind}, not an object");
        foreach (var (name, kind) in RequiredMembers)
        {
            Assert.True(root.TryGetProperty(name, out var member), $"{path} has no {name}");
            Assert.True(member.ValueKind == kind, $"{path}'s {name} is a {member.ValueKind}, not a {kind}");
        }

        Assert.Equal(1, root.GetProperty("formatVersion").GetInt32());
        Assert.Equal(engine, root.GetProperty("engine").GetString());
        var pinnedRelease = root.GetProperty("release").GetString() ?? string.Empty;
        Assert.Equal(release, pinnedRelease);
        Assert.True(
            pinnedRelease.Length is >= 1 and <= 32 && pinnedRelease.All(c => c is >= '!' and <= '~'),
            $"{path}'s release \"{pinnedRelease}\" is not 1 to 32 printable ASCII bytes");
        Assert.True(root.GetProperty("adapterRevision").TryGetInt32(out var revision) && revision >= 1, $"{path}'s adapterRevision is not a positive integer");
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("historyFreeMode").GetString()), $"{path}'s historyFreeMode is empty");

        var inputs = new List<string>();
        foreach (var input in root.GetProperty("identityInputs").EnumerateArray())
        {
            Assert.True(input.ValueKind == JsonValueKind.String, $"{path}'s identityInputs holds a {input.ValueKind}");
            var relative = input.GetString() ?? string.Empty;
            Assert.True(
                relative.Length > 0 && !relative.Contains('\\', StringComparison.Ordinal) && !Path.IsPathRooted(relative)
                    && !relative.Split('/').Contains(".."),
                $"{path}'s identity input \"{relative}\" is not a repository-relative path with /");
            Assert.True(File.Exists(RepoPaths.Combine(relative.Split('/'))), $"{path}'s identity input {relative} is not a committed file");
            inputs.Add(relative);
        }

        switch (engine)
        {
            case "bepu":
                Assert.True(root.TryGetProperty("vectorPin", out var vectorPin), $"{path} has no vectorPin");
                Assert.Equal("DOTNET_PreferredVectorBitWidth=128", vectorPin.GetString());
                Assert.Contains("src/MmoEngine.SimCore.Vehicles.Bepu/packages.lock.json", inputs);
                var sources = root.GetProperty("sources").GetRawText();
                Assert.Contains("BepuPhysics", sources, StringComparison.Ordinal);
                Assert.Contains("BepuUtilities", sources, StringComparison.Ordinal);
                Assert.Contains("2.5.0-beta.33", sources, StringComparison.Ordinal);
                var digests = Strings(root.GetProperty("sources")).Count(IsSha256Hex);
                Assert.True(digests >= 2, $"{path}'s sources hold {digests} SHA-256s (64 lowercase hex digits); BepuPhysics and BepuUtilities need one each");
                break;
            case "fixture":
                Assert.True(root.TryGetProperty("fault", out var fault), $"{path} has no fault");
                Assert.Equal("none", fault.GetString());
                break;
            default:
                break;
        }
    }

    // ------------------------------------------------------------ cases

    /// <summary>The base pin file's identity inputs and their bytes.</summary>
    private static PinCase BaseCase() => new(
        BasePin,
        [BuildScript, LockFile],
        new Dictionary<string, byte[]>(StringComparer.Ordinal) { [BuildScript] = BuildScriptBytes, [LockFile] = LockFileBytes });

    /// <summary>The base case with <paramref name="change"/> made.</summary>
    private static PinCase Changed(string change)
    {
        var baseCase = BaseCase();
        return change switch
        {
            "release" => WithPin(baseCase, "\"release\":\"9.9.9-test\"", "\"release\":\"9.9.10-test\""),
            "adapter-revision" => WithPin(baseCase, "\"adapterRevision\":3", "\"adapterRevision\":4"),
            "engine-setting" => WithPin(baseCase, "\"substeps\":4", "\"substeps\":8"),
            "boolean-setting" => WithPin(baseCase, "\"deterministic\":true", "\"deterministic\":false"),
            "flag-removed" => WithPin(baseCase, ",\"-fno-exceptions\"", string.Empty),
            "member-added" => WithPin(baseCase, "\"historyFreeMode\"", "\"vectorPin\":\"DOTNET_PreferredVectorBitWidth=128\",\"historyFreeMode\""),
            "member-order" => WithPin(
                baseCase,
                "\"toolchains\":{\"nativeCompiler\":\"clang version 18.1.3\"},\"buildSettings\":{\"flags\":[\"-ffp-contract=off\",\"-fno-exceptions\"],\"deterministic\":true}",
                "\"buildSettings\":{\"flags\":[\"-ffp-contract=off\",\"-fno-exceptions\"],\"deterministic\":true},\"toolchains\":{\"nativeCompiler\":\"clang version 18.1.3\"}"),
            "history-free-mode" => WithPin(baseCase, "clear-and-readd-every-substep", "clear-and-readd-every-step"),
            "identity-input-order" => WithPin(baseCase, "[\"inputs/build.sh\",\"inputs/nested/lock.json\"]", "[\"inputs/nested/lock.json\",\"inputs/build.sh\"]") with
            {
                IdentityInputs = [LockFile, BuildScript],
            },
            "identity-input-renamed" => WithPin(baseCase, "\"inputs/build.sh\"", "\"inputs/build-v2.sh\"") with
            {
                IdentityInputs = ["inputs/build-v2.sh", LockFile],
                Files = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["inputs/build-v2.sh"] = BuildScriptBytes, [LockFile] = LockFileBytes },
            },
            "first-input-content" => baseCase with
            {
                Files = new Dictionary<string, byte[]>(StringComparer.Ordinal) { [BuildScript] = "#!/bin/sh\nset -eu\necho Build\n"u8.ToArray(), [LockFile] = LockFileBytes },
            },
            "second-input-content" => baseCase with
            {
                Files = new Dictionary<string, byte[]>(StringComparer.Ordinal) { [BuildScript] = BuildScriptBytes, [LockFile] = [.. LockFileBytes, (byte)'\n'] },
            },
            "second-input-emptied" => baseCase with
            {
                Files = new Dictionary<string, byte[]>(StringComparer.Ordinal) { [BuildScript] = BuildScriptBytes, [LockFile] = [] },
            },
            _ => throw new ArgumentOutOfRangeException(nameof(change), change, "Unknown change."),
        };
    }

    /// <summary><paramref name="pinCase"/> with its one occurrence of <paramref name="from"/> replaced by <paramref name="to"/>.</summary>
    private static PinCase WithPin(PinCase pinCase, string from, string to)
    {
        var at = pinCase.Compact.IndexOf(from, StringComparison.Ordinal);
        Assert.True(at >= 0 && pinCase.Compact.IndexOf(from, at + 1, StringComparison.Ordinal) < 0, $"\"{from}\" is not in the pin file exactly once");
        return pinCase with { Compact = string.Concat(pinCase.Compact.AsSpan(0, at), to, pinCase.Compact.AsSpan(at + from.Length)) };
    }

    /// <summary>
    /// Writes the case's inputs under <paramref name="directory"/> at their paths and the pin file, as
    /// <paramref name="text"/> in UTF-8 with no byte order mark, at <c>pins/pin.json</c>; returns its path.
    /// </summary>
    private static string WriteCase(TempDirectory directory, PinCase pinCase, string text)
    {
        foreach (var (relative, bytes) in pinCase.Files)
        {
            var path = directory.Combine(relative.Split('/'));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
        }

        var pin = directory.Combine("pins", "pin.json");
        Directory.CreateDirectory(Path.GetDirectoryName(pin)!);
        File.WriteAllBytes(pin, Encoding.UTF8.GetBytes(text));
        return pin;
    }

    /// <summary>
    /// Writes the fixture-shaped pin file with <c>"fault": "<paramref name="fault"/>"</c>, indented, and its one
    /// input under <paramref name="directory"/>; returns the pin file's path.
    /// </summary>
    private static string WriteFixturePin(TempDirectory directory, string fault)
    {
        var at = FixturePinWithoutFault.IndexOf(FixtureFaultAfter, StringComparison.Ordinal) + FixtureFaultAfter.Length;
        var compact = string.Concat(FixturePinWithoutFault.AsSpan(0, at), $"\"fault\":\"{fault}\",", FixturePinWithoutFault.AsSpan(at));
        var fixture = new PinCase(
            compact,
            [FixtureModel],
            new Dictionary<string, byte[]>(StringComparer.Ordinal) { [FixtureModel] = FixtureModelBytes });
        return WriteCase(directory, fixture, Spread(compact, "\n  ") + "\n");
    }

    // ------------------------------------------------------------ the contract's byte sequence

    /// <summary>
    /// XxHash64 (seed 0) of <paramref name="compact"/> and one LF in UTF-8; then, for each of
    /// <paramref name="identityInputs"/> in order, its UTF-8 bytes, a zero byte and the SHA-256 of the file
    /// under <paramref name="root"/>; then, for a model fault, <paramref name="fault"/>'s UTF-8 bytes and a
    /// zero byte.
    /// </summary>
    private static ulong Expected(string compact, string root, IReadOnlyList<string> identityInputs, string? fault = null)
    {
        var bytes = new List<byte>(Encoding.UTF8.GetBytes(compact + "\n"));
        foreach (var input in identityInputs)
        {
            bytes.AddRange(Encoding.UTF8.GetBytes(input));
            bytes.Add(0);
            bytes.AddRange(SHA256.HashData(File.ReadAllBytes(Path.Combine(root, input))));
        }

        if (fault is not null)
        {
            bytes.AddRange(Encoding.UTF8.GetBytes(fault));
            bytes.Add(0);
        }

        return XxHash64.HashToUInt64(bytes.ToArray());
    }

    /// <summary>
    /// <paramref name="compact"/> with <paramref name="whitespace"/> after every <c>{</c>, <c>[</c>, <c>,</c>
    /// and <c>:</c> and before every <c>}</c> and <c>]</c> outside strings: the same JSON, laid out otherwise.
    /// </summary>
    private static string Spread(string compact, string whitespace)
    {
        var text = new StringBuilder();
        var inString = false;
        for (var i = 0; i < compact.Length; i++)
        {
            var c = compact[i];
            if (inString)
            {
                text.Append(c);
                if (c == '\\')
                {
                    i++;
                    text.Append(compact[i]);
                }
                else if (c == '"')
                {
                    inString = false;
                }

                continue;
            }

            switch (c)
            {
                case '"':
                    inString = true;
                    text.Append(c);
                    break;
                case '{':
                case '[':
                case ',':
                case ':':
                    text.Append(c).Append(whitespace);
                    break;
                case '}':
                case ']':
                    text.Append(whitespace).Append(c);
                    break;
                default:
                    text.Append(c);
                    break;
            }
        }

        return text.ToString();
    }

    /// <summary>Every string value anywhere inside <paramref name="element"/>.</summary>
    private static IEnumerable<string> Strings(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                yield return element.GetString() ?? string.Empty;
                break;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    foreach (var value in Strings(property.Value))
                    {
                        yield return value;
                    }
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    foreach (var value in Strings(item))
                    {
                        yield return value;
                    }
                }

                break;
            default:
                break;
        }
    }

    private static bool IsSha256Hex(string value) =>
        value.Length == 64 && value.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f'));

    /// <summary>
    /// A pin file as its canonical JSON without the final LF, its <c>identityInputs</c> in order, and the
    /// bytes of each input by path.
    /// </summary>
    private sealed record PinCase(string Compact, string[] IdentityInputs, Dictionary<string, byte[]> Files);
}
