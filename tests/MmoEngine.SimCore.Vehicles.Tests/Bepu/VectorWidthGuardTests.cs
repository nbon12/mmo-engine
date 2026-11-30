using System.Numerics;
using System.Runtime.Intrinsics;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Vehicles.Tests.Bepu;

/// <summary>
/// Bepu's server vector pin (FR-001, specs/016-vehicle-physics-selection/research.md R8): every process that steps
/// Bepu on the server runs with <c>DOTNET_PreferredVectorBitWidth=128</c>, so <c>Vector&lt;float&gt;.Count</c> is 4,
/// WebAssembly's width, and none of Bepu's <c>Vector256</c> paths runs. <c>VectorWidthGuard.Require128()</c>, in
/// <c>src/MmoEngine.SimCore.Vehicles.Server/</c> (outside the analyzer), checks it before any Bepu world is created
/// and refuses otherwise with
/// <c>InvalidOperationException("Bepu needs DOTNET_PreferredVectorBitWidth=128: Vector&lt;float&gt;.Count is 8 and Vector256 is hardware-accelerated")</c>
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
    /// <c>Vector256.IsHardwareAccelerated</c> is false, and <c>VectorWidthGuard.Require128()</c> admits it.
    /// </summary>
    [Fact]
    public void TheTestProcessRunsWithTheVectorPin()
    {
        Assert.Equal(VectorPinValue, Environment.GetEnvironmentVariable(VectorPinVariable));
        Assert.Equal(4, Vector<float>.Count);
        Assert.False(Vector256.IsHardwareAccelerated, "Vector256 must not be hardware-accelerated under the vector pin.");

        VectorWidthGuard.Require128();
    }

    /// <summary>
    /// FR-001, research R8, contracts/vehicles-cli.md (Engines): Given a child <c>simcore streams verify --engine bepu</c>
    /// whose environment does not carry <c>DOTNET_PreferredVectorBitWidth</c>, When it runs, Then it exits 2 and its
    /// stderr names the variable: <c>Bepu needs DOTNET_PreferredVectorBitWidth=128</c>.
    /// </summary>
    [Fact]
    public void ABepuCommandWithoutThePinExitsTwoNamingTheVariable()
    {
        var withoutPin = new Dictionary<string, string?>(StringComparer.Ordinal) { [VectorPinVariable] = null };

        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(RepoPaths.Root, withoutPin, "streams", "verify", "--engine", "bepu");

        Assert.True(exit == 2, $"exit {exit}, not 2{Environment.NewLine}stdout:{Environment.NewLine}{stdout}{Environment.NewLine}stderr:{Environment.NewLine}{stderr}");
        Assert.Contains(Refusal, stderr, StringComparison.Ordinal);
    }
}
