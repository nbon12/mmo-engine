using System.Globalization;
using System.Numerics;
using System.Runtime.Intrinsics;

namespace MmoEngine.SimCore.Vehicles.Server;

/// <summary>
/// Bepu's server vector pin (FR-001; specs/016-vehicle-physics-selection/research.md R8,
/// contracts/engine-adapter.md#adapters, "Bepu's vector pin"): every process that steps Bepu on the server runs with
/// <c>DOTNET_PreferredVectorBitWidth=128</c>, so <c>Vector&lt;float&gt;.Count</c> is 4, WebAssembly's width, none of
/// Bepu's <c>Vector256</c> paths runs, and its 128-bit paths run on hardware intrinsics. <see cref="EngineCatalog"/>
/// calls <see cref="Require128"/> before it builds Bepu's factory, and the guard admits exactly that pinned vector state
/// (4 lanes, <c>Vector256</c> not hardware-accelerated, <c>Vector128</c> hardware-accelerated), so no Bepu world is
/// created in a process in any other state, and a command that would step Bepu exits 2 with the guard's message
/// (contracts/vehicles-cli.md, Engines). A process with hardware intrinsics off (<c>DOTNET_EnableHWIntrinsic=0</c>) has
/// 4 lanes and no <c>Vector256</c> too, with or without the pin, but runs Bepu's software paths, which give other bits
/// (plan.md, the T075 slice 1 review decision); <c>Vector128</c> tells it apart. On a host without AVX2 (ARM64, or an
/// older x64) an unpinned process is already in the pinned state, and the guard admits it.
/// </summary>
/// <remarks>
/// It lives in the server library, outside the analyzer, because it reads <c>Vector256.IsHardwareAccelerated</c> and
/// <c>Vector128.IsHardwareAccelerated</c>, platform queries MMO1001 bans in analyzed code. The JIT reads the variables
/// when the process starts, so a process started without them cannot set them later: the guard only checks.
/// </remarks>
public static class VectorWidthGuard
{
    /// <summary>The environment variable that pins the vector width.</summary>
    public const string Variable = "DOTNET_PreferredVectorBitWidth";

    /// <summary>The value it is pinned to, in bits.</summary>
    public const string Value = "128";

    /// <summary>The lane count of <c>Vector&lt;float&gt;</c> under the pin.</summary>
    public const int PinnedFloatLanes = 4;

    /// <summary>
    /// Returns when <c>Vector&lt;float&gt;.Count</c> is 4, <c>Vector256</c> is not hardware-accelerated and
    /// <c>Vector128</c> is, the state <c>DOTNET_PreferredVectorBitWidth=128</c> gives with hardware intrinsics on;
    /// otherwise throws, naming the variable and what the process has. On a default x64 process the message is
    /// <c>Bepu needs DOTNET_PreferredVectorBitWidth=128 with hardware intrinsics on: Vector&lt;float&gt;.Count is 8,
    /// Vector256 is hardware-accelerated and Vector128 is hardware-accelerated</c>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The process is not in the pinned vector state.</exception>
    public static void Require128() =>
        Require128(Vector<float>.Count, Vector256.IsHardwareAccelerated, Vector128.IsHardwareAccelerated);

    /// <summary>
    /// <see cref="Require128()"/> on the given process properties: <paramref name="lanes"/>, <c>Vector&lt;float&gt;.Count</c>;
    /// <paramref name="wide"/>, whether <c>Vector256</c> is hardware-accelerated; and <paramref name="narrow"/>, whether
    /// <c>Vector128</c> is. The tests run in a process with the pin, so they pass the properties of a process without it
    /// (tasks.md T134).
    /// </summary>
    /// <exception cref="InvalidOperationException">The properties are not the pinned ones; the message names the variable and each property.</exception>
    internal static void Require128(int lanes, bool wide, bool narrow)
    {
        if (lanes == PinnedFloatLanes && !wide && narrow)
        {
            return;
        }

        throw new InvalidOperationException(string.Create(
            CultureInfo.InvariantCulture,
            $"Bepu needs {Variable}={Value} with hardware intrinsics on: Vector<float>.Count is {lanes}, Vector256 is {Accelerated(wide)} and Vector128 is {Accelerated(narrow)}"));
    }

    private static string Accelerated(bool accelerated) => accelerated ? "hardware-accelerated" : "not hardware-accelerated";
}
