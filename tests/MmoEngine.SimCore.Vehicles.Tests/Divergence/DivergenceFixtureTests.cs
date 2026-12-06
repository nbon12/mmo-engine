using System.Globalization;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Divergence;

/// <summary>
/// The divergence measurement's committed record pairs, <c>simcore/vehicles/fixtures/divergence/</c>
/// (specs/016-vehicle-physics-selection/tasks.md T107, T111): every <c>.records</c> file there is what
/// <see cref="DivergenceFixtures.Write"/> writes, byte for byte, and the folder holds no other, so the pair
/// <see cref="DivergenceMeasurementTests.AKnownOffsetIsReportedWithinItsTolerance"/> measures (US5 scenario 3) is
/// exactly the one <see cref="DivergenceFixtures"/> describes. T111 writes the committed files with
/// <c>DivergenceFixtures.Write(DivergenceFixtures.CommittedDirectory)</c>; a change to the writer changes them
/// again the same way.
/// </summary>
public sealed class DivergenceFixtureTests
{
    private const string RecordsPattern = "*.records";

    /// <summary>
    /// Given <see cref="DivergenceFixtures.Write"/> run into a new temporary directory, When its files are compared
    /// with the committed folder's <c>.records</c> files (opened read-only), Then both hold exactly
    /// <c>&lt;pair&gt;.server.records</c> and <c>&lt;pair&gt;.browser.records</c> for every pair of
    /// <see cref="DivergenceFixtures.Pairs"/> (<c>known-offset</c>), and every committed file equals the written one
    /// byte for byte; a difference names the file and its first differing offset.
    /// </summary>
    [Fact]
    public void CommittedPairsReproduce()
    {
        using var written = TempDirectories.Create("divergence-fixtures");
        DivergenceFixtures.Write(written.Path);

        var expected = DivergenceFixtures.Pairs
            .SelectMany(pair => new[] { DivergenceFixtures.ServerFile(pair), DivergenceFixtures.BrowserFile(pair) })
            .Order(StringComparer.Ordinal)
            .ToArray();
        string[] knownOffset = [DivergenceFixtures.KnownOffset + ".browser.records", DivergenceFixtures.KnownOffset + ".server.records"];
        Assert.Equal(knownOffset, expected);
        Assert.Equal(expected, RecordsFiles(written.Path));
        Assert.Equal(expected, RecordsFiles(DivergenceFixtures.CommittedDirectory));

        foreach (var name in expected)
        {
            var regenerated = File.ReadAllBytes(written.Combine(name));
            var committed = DivergenceFixtures.ReadCommitted(name);
            Assert.NotEmpty(regenerated);
            Assert.True(
                regenerated.AsSpan().SequenceEqual(committed),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"simcore/vehicles/fixtures/divergence/{name} ({committed.Length} bytes) differs from DivergenceFixtures.Write's ({regenerated.Length} bytes) first at offset {FirstDifference(committed, regenerated)}"));
        }
    }

    /// <summary>The names of the <c>.records</c> files directly in <paramref name="directory"/>, in ordinal order.</summary>
    private static string[] RecordsFiles(string directory) =>
        [.. Directory.EnumerateFiles(directory, RecordsPattern, SearchOption.TopDirectoryOnly)
            .Select(path => new FileInfo(path).Name)
            .Order(StringComparer.Ordinal)];

    /// <summary>The first offset at which <paramref name="a"/> and <paramref name="b"/> differ, or the shorter one's length.</summary>
    private static int FirstDifference(byte[] a, byte[] b) => a.AsSpan().CommonPrefixLength(b);
}
