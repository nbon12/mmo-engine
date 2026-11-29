using System.Buffers.Binary;
using System.Globalization;
using System.IO.Hashing;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Tests.Support;

namespace MmoEngine.SimCore.Tests.Cli;

/// <summary>
/// <c>simcore streams record</c> without <c>--engine</c> keeps 015's behavior after 016 adds stream version 2
/// (FR-015, specs/016-vehicle-physics-selection/contracts/vehicles-cli.md#changed-015-commands): it builds 015's
/// scenarios and writes them with the version 1 encoder, which writes <c>RecordedStream.FormatVersionV1</c>,
/// never the newest <c>RecordedStream.FormatVersion</c> (contracts/vehicle-formats.md#api), so the committed
/// version 1 streams come back unchanged.
/// </summary>
/// <remarks>
/// The test works on its own <see cref="TempDirectories"/> copies of <c>simcore/streams</c>,
/// <c>simcore/content</c> and <c>simcore/config</c>, each copied read-only, so it never writes under
/// <c>simcore/</c> and is parallel-safe and rerun-safe. Stdout is split on <c>\n</c>; one trailing line break
/// ends the last line rather than starting another.
/// </remarks>
public sealed class StreamsVersionTests
{
    /// <summary>015's committed streams.</summary>
    private const int Version1StreamCount = 19;

    private const int HeaderLengthV1 = 64;

    /// <summary>
    /// FR-015: Given temporary copies of 015's 19 committed streams, its content and its configuration, When
    /// <c>simcore streams record --all --reason "Version 1 check"</c> runs without <c>--engine</c>, with
    /// <c>--out</c>, <c>--content</c> and <c>--config</c> naming the copies, Then it exits 0, prints for every
    /// stream exactly <c>&lt;name&gt;: unchanged; file &lt;trailer&gt;; final state &lt;last expected hash&gt;</c>
    /// and the total <c>streams record: 19 streams, 0 changed, 0 added, 0 removed, 19 unchanged</c>, rewrites
    /// no file (every file of the copies keeps its bytes and its last-write time, the regeneration log
    /// included), and every stream still has <c>u16</c> 1 at offset 4 and header length 64.
    /// </summary>
    [Fact]
    public void StreamsRecordWithoutEngineStillWritesVersion1()
    {
        using var streams = TempDirectories.CopyOf(RepoPaths.Combine("simcore", "streams"), "streams-version-1-streams");
        using var content = TempDirectories.CopyOf(RepoPaths.Combine("simcore", "content"), "streams-version-1-content");
        using var config = TempDirectories.CopyOf(RepoPaths.Combine("simcore", "config"), "streams-version-1-config");
        var names = Directory.GetFiles(streams.Path, "*.mmrs")
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(Version1StreamCount, names.Length);
        var expectedLines = names.Select(name => UnchangedLine(name, File.ReadAllBytes(Path.Combine(streams.Path, name + ".mmrs")))).ToArray();
        var before = Snapshot(streams.Path, content.Path, config.Path);

        var (exit, stdout, stderr) = SimcoreCli.Run(
            "streams",
            "record",
            "--all",
            "--reason",
            "Version 1 check",
            "--out",
            streams.Path,
            "--content",
            content.Path,
            "--config",
            config.Combine("default.json"));

        Assert.True(exit == 0, $"simcore streams record --all without --engine exited {exit}; stdout: {stdout}; stderr: {stderr}");
        var lines = Lines(stdout);
        foreach (var expected in expectedLines)
        {
            Assert.True(lines.Count(line => line == expected) == 1, $"stdout should hold the line \"{expected}\" exactly once; stdout: {stdout}");
        }

        Assert.True(lines.Length > 0, $"simcore streams record printed nothing; stderr: {stderr}");
        Assert.Equal($"streams record: {Version1StreamCount} streams, 0 changed, 0 added, 0 removed, {Version1StreamCount} unchanged", lines[^1]);
        Assert.Equal(Version1StreamCount + 1, lines.Length);

        var after = Snapshot(streams.Path, content.Path, config.Path);
        Assert.Equal(before.Keys, after.Keys);
        foreach (var (path, state) in before)
        {
            Assert.True(after[path] == state, $"{path} was rewritten: {state} before, {after[path]} after");
        }

        foreach (var name in names)
        {
            var bytes = File.ReadAllBytes(Path.Combine(streams.Path, name + ".mmrs"));
            Assert.True(BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4)) == 1, $"{name}.mmrs has version {BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(4))} at offset 4");
            Assert.True(BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(6)) == HeaderLengthV1, $"{name}.mmrs has header length {BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(6))}");
            Assert.True(
                bytes.AsSpan().SequenceEqual(RepoPaths.ReadAllBytes("simcore", "streams", name + ".mmrs")),
                $"{name}.mmrs is no longer the committed file");
        }
    }

    /// <summary>
    /// 015's unchanged line (contracts/simcore-cli.md#streams-record): the file hash is the stream's XxHash64
    /// trailer and the final state hash the last step's expected hash, each as 16 lowercase hex digits.
    /// </summary>
    private static string UnchangedLine(string name, byte[] stream)
    {
        var trailer = BinaryPrimitives.ReadUInt64LittleEndian(stream.AsSpan(stream.Length - 8));
        var finalState = RecordedStream.Decode(stream).Steps[^1].ExpectedHash;
        return string.Create(CultureInfo.InvariantCulture, $"{name}: unchanged; file {trailer:x16}; final state {finalState:x16}");
    }

    private static string[] Lines(string text)
    {
        if (text.Length == 0)
        {
            return [];
        }

        var lines = text.Split('\n');
        return text.EndsWith('\n') ? lines[..^1] : lines;
    }

    /// <summary>Every file under the roots, keyed <c>&lt;root index&gt;/&lt;relative path&gt;</c>: its length, XxHash128 and last-write time.</summary>
    private static SortedDictionary<string, FileState> Snapshot(params string[] roots)
    {
        var snapshot = new SortedDictionary<string, FileState>(StringComparer.Ordinal);
        for (var r = 0; r < roots.Length; r++)
        {
            foreach (var file in Directory.GetFiles(roots[r], "*", SearchOption.AllDirectories))
            {
                var hash = new XxHash128();
                long length;
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    hash.Append(stream);
                    length = stream.Length;
                }

                var relative = Path.GetRelativePath(roots[r], file).Replace(Path.DirectorySeparatorChar, '/');
                snapshot.Add($"{r}/{relative}", new FileState(length, hash.GetCurrentHashAsUInt128(), File.GetLastWriteTimeUtc(file)));
            }
        }

        return snapshot;
    }

    private readonly record struct FileState(long Length, UInt128 Hash, DateTime LastWriteUtc);
}
