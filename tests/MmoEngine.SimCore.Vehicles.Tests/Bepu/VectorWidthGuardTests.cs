using System.Numerics;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Vehicles.Tests.Bepu;

/// <summary>
/// Bepu's server vector pin (FR-001, specs/016-vehicle-physics-selection/research.md R8): every process that steps
/// Bepu on the server runs with <c>DOTNET_PreferredVectorBitWidth=128</c>, so <c>Vector&lt;float&gt;.Count</c> is 4,
/// WebAssembly's width, none of Bepu's <c>Vector256</c> paths runs, and its 128-bit paths run on hardware intrinsics.
/// <c>VectorWidthGuard.Require128()</c>, in <c>src/MmoEngine.SimCore.Vehicles.Server/</c> (outside the analyzer),
/// checks that pinned vector state before any Bepu world is created and refuses otherwise with, on a default x64
/// process,
/// <c>InvalidOperationException("Bepu needs DOTNET_PreferredVectorBitWidth=128 with hardware intrinsics on: Vector&lt;float&gt;.Count is 8, Vector256 is hardware-accelerated and Vector128 is hardware-accelerated")</c>
/// (contracts/engine-adapter.md#adapters, Bepu's vector pin), and a Bepu command checks the pin first and exits 2
/// with the guard's message when it is missing (contracts/vehicles-cli.md, Engines).
/// </summary>
/// <remarks>
/// The test process gets the pin from <c>tests/MmoEngine.SimCore.Vehicles.Tests/vehicles.runsettings</c>, which the
/// project's <c>RunSettingsFilePath</c> names, so every test of this project runs pinned. The refusal runs in a fresh
/// child process through T012's <see cref="SimcoreCli.RunInFreshProcess(string, IReadOnlyDictionary{string, string}, string[])"/>
/// with the variable removed from the child's environment: the JIT reads it at process start, so only a process
/// started without it can show the guard refusing. The child's working directory is <see cref="RepoPaths.Root"/>,
/// whose files it only reads.
/// </remarks>
public sealed class VectorWidthGuardTests
{
    private const string VectorPinVariable = "DOTNET_PreferredVectorBitWidth";

    private const string VectorPinValue = "128";

    /// <summary>The start of the guard's refusal, which names the variable and its value.</summary>
    private const string Refusal = "Bepu needs DOTNET_PreferredVectorBitWidth=128";

    /// <summary>
    /// FR-001, research R8: Given the test process started under <c>vehicles.runsettings</c>, When its vector width is
    /// read, Then the process carries <c>DOTNET_PreferredVectorBitWidth=128</c>, <c>Vector&lt;float&gt;.Count</c> is 4,
    /// <c>Vector256.IsHardwareAccelerated</c> is false, <c>Vector128.IsHardwareAccelerated</c> is true, and
    /// <c>VectorWidthGuard.Require128()</c> admits it.
    /// </summary>
    [Fact]
    public void TheTestProcessRunsWithTheVectorPin()
    {
        Assert.Equal(VectorPinValue, Environment.GetEnvironmentVariable(VectorPinVariable));
        Assert.Equal(4, Vector<float>.Count);
        Assert.False(Vector256.IsHardwareAccelerated, "Vector256 must not be hardware-accelerated under the vector pin.");
        Assert.True(Vector128.IsHardwareAccelerated, "Vector128 must be hardware-accelerated under the vector pin.");

        VectorWidthGuard.Require128();
    }

    /// <summary>The row of <see cref="ABepuCommandWithHardwareIntrinsicsOffExitsTwo"/> whose child has no vector pin.</summary>
    private const string PinRemoved = "removed";

    /// <summary>
    /// The rows of <see cref="ABepuCommandWithHardwareIntrinsicsOffExitsTwo"/>: the vector pin removed from the child's
    /// environment (<c>removed</c>), and the pin kept at <c>128</c>.
    /// </summary>
    public static TheoryData<string> PinsWithIntrinsicsOff => [PinRemoved, VectorPinValue];

    /// <summary>
    /// FR-001, research R8, contracts/engine-adapter.md (Bepu's vector pin: the guard admits only the pinned vector
    /// state with hardware intrinsics on): Given a child <c>simcore streams verify --engine bepu</c> whose environment
    /// carries <c>DOTNET_EnableHWIntrinsic=0</c>, which gives 4 lanes and no <c>Vector256</c> like the pin but runs Bepu's
    /// software paths, and the row's <c>DOTNET_PreferredVectorBitWidth</c> (none, or <c>128</c>), When it runs, Then on
    /// every host it exits 2 before stepping any stream, and its stderr holds the guard's
    /// <c>Bepu needs DOTNET_PreferredVectorBitWidth=128</c> and names the missing state, <c>Vector128 is not
    /// hardware-accelerated</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(PinsWithIntrinsicsOff))]
    public void ABepuCommandWithHardwareIntrinsicsOffExitsTwo(string pin)
    {
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [VectorPinVariable] = pin == PinRemoved ? null : pin,
            ["DOTNET_EnableHWIntrinsic"] = "0",
        };

        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(RepoPaths.Root, environment, "streams", "verify", "--engine", "bepu");

        var label = $"pin {pin}, DOTNET_EnableHWIntrinsic=0: exit {exit}{Environment.NewLine}stdout:{Environment.NewLine}{stdout}{Environment.NewLine}stderr:{Environment.NewLine}{stderr}";
        Assert.True(exit == 2, $"exit {exit}, not 2: {label}");
        Assert.Contains(Refusal, stderr, StringComparison.Ordinal);
        Assert.Contains("Vector128 is not hardware-accelerated", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("streams verify: ", stdout, StringComparison.Ordinal);
    }

    /// <summary>
    /// FR-001, research R8, contracts/vehicles-cli.md (Engines): Given a host whose default vector width exceeds 128 bits
    /// and a child <c>simcore streams verify --engine bepu</c> whose environment does not carry
    /// <c>DOTNET_PreferredVectorBitWidth</c>, When it runs, Then it exits 2 and its stderr names the variable:
    /// <c>Bepu needs DOTNET_PreferredVectorBitWidth=128</c>. The Given is read from the hardware, not the pin:
    /// <c>Avx2.IsSupported</c>, which stays true under the pin (research R8), is what makes an unpinned process's
    /// <c>Vector&lt;float&gt;</c> 8 lanes wide with <c>Vector256</c> accelerated. On a host without AVX2 (ARM64, or an
    /// older x64), an unpinned process is already in the pinned state, so the same child must run past the guard: no
    /// <c>Bepu needs</c> line, and the verify total line printed.
    /// </summary>
    [Fact]
    public void ABepuCommandWithoutThePinExitsTwoNamingTheVariable()
    {
        var withoutPin = new Dictionary<string, string?>(StringComparer.Ordinal) { [VectorPinVariable] = null };

        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(RepoPaths.Root, withoutPin, "streams", "verify", "--engine", "bepu");

        var label = $"exit {exit}{Environment.NewLine}stdout:{Environment.NewLine}{stdout}{Environment.NewLine}stderr:{Environment.NewLine}{stderr}";
        if (Avx2.IsSupported)
        {
            Assert.True(exit == 2, $"exit {exit}, not 2, on a host with AVX2: {label}");
            Assert.Contains(Refusal, stderr, StringComparison.Ordinal);
        }
        else
        {
            Assert.DoesNotContain("Bepu needs", stderr, StringComparison.Ordinal);
            Assert.True(
                stdout.Split('\n').Any(line => line.StartsWith("streams verify: ", StringComparison.Ordinal)),
                $"a host without AVX2 is already in the pinned state, so the child must run past the guard to its total line: {label}");
        }
    }

    /// <summary>
    /// Rows <c>(Vector&lt;float&gt;.Count, Vector256 accelerated, Vector128 accelerated, the refusal)</c>: an unpinned x64
    /// process with AVX2, a process with hardware intrinsics off, and 4 lanes with Vector256 accelerated.
    /// </summary>
    public static TheoryData<int, bool, bool, string> GuardStates => new()
    {
        {
            8, true, true,
            "Bepu needs DOTNET_PreferredVectorBitWidth=128 with hardware intrinsics on: Vector<float>.Count is 8, Vector256 is hardware-accelerated and Vector128 is hardware-accelerated"
        },
        {
            4, false, false,
            "Bepu needs DOTNET_PreferredVectorBitWidth=128 with hardware intrinsics on: Vector<float>.Count is 4, Vector256 is not hardware-accelerated and Vector128 is not hardware-accelerated"
        },
        {
            4, true, true,
            "Bepu needs DOTNET_PreferredVectorBitWidth=128 with hardware intrinsics on: Vector<float>.Count is 4, Vector256 is hardware-accelerated and Vector128 is hardware-accelerated"
        },
    };

    /// <summary>
    /// research R8 (the guard's refusal, which only a process without the pin reaches, run here on that process's
    /// properties, tasks.md T134): Given a process's <c>Vector&lt;float&gt;.Count</c> and whether <c>Vector256</c> and
    /// <c>Vector128</c> are hardware-accelerated, other than the pinned 4 lanes with only <c>Vector128</c> accelerated
    /// (which <see cref="TheTestProcessRunsWithTheVectorPin"/> shows admitted), When the guard checks them, Then it throws
    /// <see cref="InvalidOperationException"/> whose message is exactly the row's, naming the variable and each property.
    /// </summary>
    [Theory]
    [MemberData(nameof(GuardStates))]
    public void TheGuardRefusesEveryOtherState(int lanes, bool wide, bool narrow, string refusal)
    {
        var refused = Assert.Throws<InvalidOperationException>(() => VectorWidthGuard.Require128(lanes, wide, narrow));

        Assert.Equal(refusal, refused.Message);
    }
}
