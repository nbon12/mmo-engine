using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Hashing;
using MmoEngine.SimCore.Tests.Support;

namespace MmoEngine.SimCore.Tests.Formats;

/// <summary>
/// Version 1 is untouched (016's FR-015 and SC-002, US7 scenario 2, US2 scenario 6,
/// specs/016-vehicle-physics-selection/contracts/vehicle-formats.md#the-version-1-baseline-manifest-fr-015):
/// 015's 19 committed streams and <c>simcore/content/test-world.mmcd</c> still have the SHA-256 that the
/// committed manifest <c>simcore/baseline/015-65112ab.sha256</c> took at commit 65112ab, 015's merge to
/// <c>main</c>; the core's rules revision is still 1; and each of the 19 streams still decodes as version 1 and,
/// run with no engine, steps under state serialisation version 1 to the expected hash every step carries.
/// </summary>
/// <remarks>
/// The 20 paths the manifest lists are pinned here, independent of the manifest and of the directory listing,
/// so a manifest that drops, adds, renames or reorders a file fails. The manifest's own bytes are pinned too, by
/// their SHA-256 (<see cref="ManifestSha256"/>), so a commit that changes a version 1 file and rewrites the
/// manifest to match still fails: changing 015's version 1 bytes needs an explicit edit to this test. The
/// manifest is written once from <c>git show 65112ab:&lt;path&gt; | sha256sum</c> and no command writes it
/// afterwards, so these tests never regenerate it. Every file is opened read-only through
/// <see cref="RepoPaths"/>; nothing here writes.
/// </remarks>
public sealed class Version1BaselineTests
{
    /// <summary>The manifest, relative to the repository root.</summary>
    private const string ManifestPath = "simcore/baseline/015-65112ab.sha256";

    /// <summary>
    /// The SHA-256 of the manifest's bytes as written from commit 65112ab's files (each of its 20 lines checked
    /// against <c>git show 65112ab:&lt;path&gt; | sha256sum</c>). Pinned here so the manifest cannot be rewritten
    /// to match a changed version 1 file without this test changing too (FR-015).
    /// </summary>
    private const string ManifestSha256 = "9ee668455720f6c77d7af4eef74344c805aac4582fce8a6b73b31e929b9293cd";

    /// <summary>015's test world, which every version 1 stream names by its checksum.</summary>
    private const string TestWorldPath = "simcore/content/test-world.mmcd";

    /// <summary>The 19 streams and the test world.</summary>
    private const int ManifestLineCount = 20;

    /// <summary>A SHA-256 written as lowercase hex, as <c>sha256sum</c> prints it.</summary>
    private const int Sha256HexLength = 64;

    /// <summary><c>sha256sum</c>'s separator between the hash and the path: two spaces.</summary>
    private const string Separator = "  ";

    /// <summary>The stream header's <c>u16 version</c> offset, in both versions.</summary>
    private const int VersionOffset = 4;

    /// <summary>The manifest's only line ending, as <c>sha256sum</c> writes it and <c>.editorconfig</c> requires.</summary>
    private const byte LineFeed = 0x0A;

    /// <summary>015's 19 committed streams under <c>simcore/streams/</c>, as committed at 65112ab, in ordinal order.</summary>
    private static readonly string[] StreamNames =
    [
        "corner-wedge",
        "crouch-under-ledge",
        "flat-run-20hz",
        "flat-run-30hz",
        "flat-run-60hz",
        "fuzz-all-buttons",
        "heat-overheat",
        "jump-land",
        "launcher-arc",
        "mesh-occludes-shot",
        "projectile-hits-hitbox",
        "reload-and-empty",
        "rifle-burst",
        "shots-at-known-distances",
        "slope-limit",
        "stairs-blocked",
        "stairs-climb",
        "thin-wall-fast",
        "wall-slide-45",
    ];

    /// <summary>One row per 015 stream, by name.</summary>
    public static TheoryData<string> Version1Streams => [.. StreamNames];

    /// <summary>
    /// US2 scenario 6 and US7 scenario 2's file half (FR-015, SC-002): given the committed manifest
    /// <c>simcore/baseline/015-65112ab.sha256</c>, when each of its lines is read, then it is
    /// <c>&lt;sha256&gt;  &lt;path&gt;</c> (64 lowercase hex digits, two spaces, a path from the repository root), the
    /// file has exactly 20 such lines, newline-terminated, naming <c>simcore/content/test-world.mmcd</c> and the 19
    /// <c>simcore/streams/*.mmrs</c> in path (ordinal) order, and each line's hash equals the SHA-256 of that file in
    /// the repository; the manifest's own SHA-256 is the one pinned from commit 65112ab, so it has not been
    /// rewritten; and <c>SimCoreVersion.RulesRevision</c> is 1, because a vehicle rules change bumps the
    /// vehicle rules revision instead.
    /// </summary>
    [Fact]
    public void TheVersion1FilesMatchTheBaseline()
    {
        Assert.True(
            SimCoreVersion.RulesRevision == 1u,
            $"SimCoreVersion.RulesRevision is {SimCoreVersion.RulesRevision}, not 1: a vehicle rules change bumps SimCoreVersion.VehicleRulesRevision instead (FR-015)");

        var manifestParts = ManifestPath.Split('/');
        Assert.True(
            File.Exists(RepoPaths.Combine(manifestParts)),
            $"{ManifestPath} is not committed: it lists the SHA-256 of 015's 19 streams and {TestWorldPath} at commit 65112ab (FR-015)");
        var bytes = RepoPaths.ReadAllBytes(manifestParts);
        Assert.True(bytes.Length > 0 && bytes[^1] == LineFeed, $"{ManifestPath} is empty or does not end with a newline");
        var badByte = Array.FindIndex(bytes, b => b is not (LineFeed or (>= 0x20 and <= 0x7E)));
        if (badByte >= 0)
        {
            Assert.Fail($"{ManifestPath} byte {badByte} is 0x{bytes[badByte]:x2}: the manifest is printable ASCII lines ending in a line feed alone");
        }

        var lines = Encoding.ASCII.GetString(bytes, 0, bytes.Length - 1).Split('\n');
        Assert.True(
            lines.Length == ManifestLineCount,
            $"{ManifestPath} has {lines.Length} lines, not {ManifestLineCount}: one per 015 stream (19) and one for {TestWorldPath}");

        var hashes = new string[lines.Length];
        var paths = new string[lines.Length];
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            var wellFormed = line.Length > Sha256HexLength + Separator.Length
                && IsLowercaseHex(line.AsSpan(0, Sha256HexLength))
                && string.Equals(line[Sha256HexLength..(Sha256HexLength + Separator.Length)], Separator, StringComparison.Ordinal)
                && !line.AsSpan(Sha256HexLength + Separator.Length).ContainsAny(' ', '\t');
            Assert.True(wellFormed, $"{ManifestPath} line {i + 1} is \"{line}\", not <64 lowercase hex digits><two spaces><path>");
            hashes[i] = line[..Sha256HexLength];
            paths[i] = line[(Sha256HexLength + Separator.Length)..];
        }

        for (var i = 1; i < paths.Length; i++)
        {
            Assert.True(
                string.CompareOrdinal(paths[i - 1], paths[i]) < 0,
                $"{ManifestPath} line {i + 1} names {paths[i]}, which is not after line {i}'s {paths[i - 1]}: the manifest lists its files in path order, each once");
        }

        string[] expectedPaths = [TestWorldPath, .. StreamNames.Select(name => $"simcore/streams/{name}.mmrs")];
        Array.Sort(expectedPaths, StringComparer.Ordinal);
        Assert.Equal(expectedPaths, paths);

        var changed = new List<string>();
        for (var i = 0; i < paths.Length; i++)
        {
            using var file = RepoPaths.OpenRead(paths[i].Split('/'));
            var actual = Convert.ToHexStringLower(SHA256.HashData(file));
            if (!string.Equals(actual, hashes[i], StringComparison.Ordinal))
            {
                changed.Add($"{paths[i]}: the manifest has {hashes[i]}, the repository's file hashes to {actual}");
            }
        }

        Assert.True(
            changed.Count == 0,
            $"{changed.Count} of the {paths.Length} version 1 files differ from commit 65112ab; FR-015 keeps 015's streams and test world unchanged:\n"
                + string.Join("\n", changed));

        var manifestSha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        Assert.True(
            string.Equals(manifestSha256, ManifestSha256, StringComparison.Ordinal),
            $"{ManifestPath} hashes to {manifestSha256}, not {ManifestSha256}: it differs from the manifest written from commit 65112ab's files, "
                + "and FR-015 says no command rewrites it; changing a version 1 stream or the test world is a change to 015's version 1 behaviour");
    }

    /// <summary>
    /// US7 scenario 2's run half (FR-015): given the committed 015 stream <c>simcore/streams/&lt;stream&gt;.mmrs</c>
    /// and <c>simcore/content/test-world.mmcd</c>, when the stream is decoded, then it is version 1 (the header's
    /// <c>u16 version</c> and <see cref="RecordedStream.Version"/> are 1, the rules revision is the core's, and it
    /// carries no vehicle rules revision, engine, vehicle, vehicle configuration, vehicle command or version 1 part
    /// hash); and when <see cref="StreamRunner"/> runs it with no engine factory, then every step gives 015's layout 1
    /// record (<c>step | stateLength | state | hash</c>, the records filling the output exactly, one per entry, in
    /// order), each record's state is a whole version 1 state (no byte after its version 1 part, and it reads back as
    /// a committed state of version 1 at that step), its hash is that state's hash, and the hash equals the expected
    /// hash the stream carries for that step.
    /// </summary>
    [Theory]
    [MemberData(nameof(Version1Streams))]
    public void EveryVersion1StreamStillMatches(string stream)
    {
        var path = $"simcore/streams/{stream}.mmrs";
        var bytes = RepoPaths.ReadAllBytes("simcore", "streams", $"{stream}.mmrs");
        var collision = RepoPaths.ReadAllBytes(TestWorldPath.Split('/'));

        // Decodes as version 1.
        Assert.True(bytes.Length >= VersionOffset + 2, $"{path}: {bytes.Length} bytes hold no stream header");
        var headerVersion = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(VersionOffset));
        Assert.True(headerVersion == RecordedStream.FormatVersionV1, $"{path}: the header's version is {headerVersion}, not 1");
        var decoded = RecordedStream.Decode(bytes);
        Assert.True(decoded.Version == RecordedStream.FormatVersionV1, $"{path}: decoded as version {decoded.Version}, not 1");
        Assert.True(
            decoded.RulesRevision == SimCoreVersion.RulesRevision,
            $"{path}: rules revision {decoded.RulesRevision}, not the core's {SimCoreVersion.RulesRevision}");
        Assert.True(decoded.VehicleRulesRevision == 0u, $"{path}: a version 1 stream has vehicle rules revision {decoded.VehicleRulesRevision}, not 0");
        Assert.True(decoded.Engine == default, $"{path}: a version 1 stream names the engine {decoded.Engine}");
        Assert.True(decoded.VehicleCount == 0, $"{path}: a version 1 stream has {decoded.VehicleCount} vehicles");
        Assert.Null(decoded.VehicleConfig);
        var initialState = decoded.InitialState.Span;
        Assert.True(
            StateSerializer.V1PartLength(initialState) == initialState.Length,
            $"{path}: the {initialState.Length}-byte initial state has bytes after its version 1 part");
        Assert.True(decoded.Steps.Count > 0, $"{path}: the stream has no steps");
        foreach (var entry in decoded.Steps)
        {
            Assert.True(
                entry.VehicleCommands.Length == 0 && entry.ExpectedV1PartHash == 0,
                $"{path}: step {entry.Step} carries {entry.VehicleCommands.Length} vehicle commands and version 1 part hash {entry.ExpectedV1PartHash:x16}; a version 1 step carries neither");
        }

        // Runs under state serialisation version 1 with no engine, every step to its expected hash.
        var records = StreamRunner.Run(bytes, collision, engines: null);
        var offset = 0;
        var index = 0;
        while (offset < records.Length)
        {
            Assert.True(
                index < decoded.Steps.Count,
                $"{path}: the run gave more records than the stream's {decoded.Steps.Count} steps; byte {offset} of {records.Length} starts another");
            var entry = decoded.Steps[index];
            Assert.True(
                StepRecord.TryRead(records.AsSpan(offset), out var step, out var state, out var hash, out var length),
                $"{path}: the run's records do not parse as 015's layout 1 record at byte {offset} of {records.Length}");
            Assert.True(step == entry.Step, $"{path}: record {index} is step {step}, not steps[{index}]'s {entry.Step}");

            var v1PartLength = StateSerializer.V1PartLength(state);
            Assert.True(
                v1PartLength == state.Length,
                $"{path}: step {step}'s {state.Length}-byte state has {state.Length - v1PartLength} bytes after its version 1 part, so it is not a version 1 state");
            var committed = StateSerializer.ReadCommitted(state, stateVersion: 1);
            Assert.True(
                committed.Step == step && committed.Vehicles.Count == 0,
                $"{path}: step {step}'s state reads back as step {committed.Step} with {committed.Vehicles.Count} vehicles");

            var stateHash = StateHash.Compute(state);
            Assert.True(hash == stateHash, $"{path}: step {step}'s record hash {hash:x16} is not its version 1 state's hash {stateHash:x16}");
            Assert.True(hash == entry.ExpectedHash, $"{path}: step {step} hashed {hash:x16}; the stream expects {entry.ExpectedHash:x16}");

            offset += length;
            index++;
        }

        Assert.True(index == decoded.Steps.Count, $"{path}: the run gave {index} records for the stream's {decoded.Steps.Count} steps");
    }

    /// <summary>True when every character is <c>0</c>-<c>9</c> or <c>a</c>-<c>f</c>.</summary>
    private static bool IsLowercaseHex(ReadOnlySpan<char> text)
    {
        foreach (var c in text)
        {
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f')))
            {
                return false;
            }
        }

        return true;
    }
}
