using System.Globalization;
using System.Numerics;
using System.Runtime.Intrinsics;

namespace MmoEngine.SimCore.Vehicles.Server;

/// <summary>
/// Bepu's server vector pin (FR-001; specs/016-vehicle-physics-selection/research.md R8,
/// contracts/engine-adapter.md#adapters, "Bepu's vector pin"): every process that steps Bepu on the server runs with
/// <c>DOTNET_PreferredVectorBitWidth=128</c>, so <c>Vector&lt;float&gt;.Count</c> is 4, WebAssembly's width, and none of
/// Bepu's <c>Vector256</c> paths runs. <see cref="EngineCatalog"/> calls <see cref="Require128"/> before it builds Bepu's
/// factory, so no Bepu world is created in a process without the pin, and a command that would step Bepu exits 2 with
/// the guard's message (contracts/vehicles-cli.md, Engines).
/// </summary>
/// <remarks>
/// It lives in the server library, outside the analyzer, because it reads <c>Vector256.IsHardwareAccelerated</c>, a
/// platform query MMO1001 bans in analyzed code. The JIT reads the variable when the process starts, so a process
/// started without it cannot set it later: the guard only checks.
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
    /// Returns when <c>Vector&lt;float&gt;.Count</c> is 4 and <c>Vector256</c> is not hardware-accelerated, the state
    /// <c>DOTNET_PreferredVectorBitWidth=128</c> gives; otherwise throws, naming the variable and what the process has.
    /// On a default x64 process the message is
    /// <c>Bepu needs DOTNET_PreferredVectorBitWidth=128: Vector&lt;float&gt;.Count is 8 and Vector256 is hardware-accelerated</c>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The process does not run with the vector pin.</exception>
    public static void Require128()
    {
        var lanes = Vector<float>.Count;
        var accelerated = Vector256.IsHardwareAccelerated;
        if (lanes == PinnedFloatLanes && !accelerated)
        {
            return;
        }

        throw new InvalidOperationException(string.Create(
            CultureInfo.InvariantCulture,
            $"Bepu needs {Variable}={Value}: Vector<float>.Count is {lanes} and Vector256 is {(accelerated ? "hardware-accelerated" : "not hardware-accelerated")}"));
    }
}
