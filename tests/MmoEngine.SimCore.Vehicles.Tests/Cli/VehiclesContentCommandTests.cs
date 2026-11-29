using System.Buffers.Binary;
using System.Globalization;
using MmoEngine.SimCore.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Cli;

/// <summary>
/// specs/016-vehicle-physics-selection/contracts/vehicles-cli.md#vehicles-commands:
/// <c>simcore vehicles content generate [--out simcore/vehicles/content/vehicle-world.mmcd]</c> writes the
/// vehicle test world (FR-007) and prints <c>&lt;path&gt;: &lt;bytes&gt; bytes, checksum &lt;hash&gt;</c>, exit
/// code 0. Its output reproduces the committed <c>simcore/vehicles/content/vehicle-world.mmcd</c> byte for
/// byte. The test writes only into its own <see cref="TempDirectories"/> directory; the committed file is
/// read through <see cref="RepoPaths"/>, read-only.
/// </summary>
public sealed class VehiclesContentCommandTests
{
    /// <summary>
    /// Given a unique temp directory, When <c>simcore vehicles content generate --out
    /// &lt;tmp&gt;/vehicle-world.mmcd</c> runs, Then it exits 0, prints exactly one line,
    /// <c>&lt;tmp&gt;/vehicle-world.mmcd: &lt;n&gt; bytes, checksum &lt;x16&gt;</c>, where n is the committed
    /// world's length and x16 its XxHash64 trailer in 16 lowercase hex digits, and the written bytes equal the
    /// committed file's.
    /// </summary>
    [Fact]
    public void ContentGeneratePrintsBytesAndChecksumAndReproducesTheFile()
    {
        var committed = RepoPaths.ReadAllBytes("simcore", "vehicles", "content", "vehicle-world.mmcd");
        var checksum = BinaryPrimitives.ReadUInt64LittleEndian(committed.AsSpan(committed.Length - sizeof(ulong)))
            .ToString("x16", CultureInfo.InvariantCulture);
        using var directory = TempDirectories.Create("vehicles-content-generate");
        var output = directory.Combine("vehicle-world.mmcd");

        var (exit, stdout, stderr) = SimcoreCli.Run("vehicles", "content", "generate", "--out", output);

        Assert.True(exit == 0, $"simcore vehicles content generate --out {output} exited {exit}; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(
            string.Create(CultureInfo.InvariantCulture, $"{output}: {committed.Length} bytes, checksum {checksum}\n"),
            stdout);
        Assert.True(File.Exists(output), $"{output} was not written");
        var written = File.ReadAllBytes(output);
        Assert.True(
            written.AsSpan().SequenceEqual(committed),
            $"the generated world ({written.Length} bytes) differs from the committed simcore/vehicles/content/vehicle-world.mmcd ({committed.Length} bytes, checksum {checksum})");
    }
}
