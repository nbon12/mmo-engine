using System;
using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;

namespace MmoEngine.SimCore.Vehicles.Rapier;

/// <summary>
/// The browser binding's declarations (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#native-abi, Browser
/// binding; research.md R14): one bodiless <c>[JSImport]</c> per export of the <c>mmo-vehicle-engine</c> module the runner
/// registers from Rapier's glue, each buffer a <c>[JSMarshalAs&lt;JSType.MemoryView&gt;] Span&lt;byte&gt;</c>, so no float
/// crosses as a JavaScript number. The JSImport generator writes their bodies, which the analyzer reads under the
/// adapter's <c>MMO1008:interop</c> exemption.
/// </summary>
[SupportedOSPlatform("browser")]
internal static partial class RapierJs
{
    /// <summary>The module the runner registers with <c>setModuleImports</c>.</summary>
    private const string Module = "mmo-vehicle-engine";

    /// <summary>The glue's <c>abiVersion</c>.</summary>
    [JSImport("abiVersion", Module)]
    [return: JSMarshalAs<JSType.Number>]
    internal static partial int AbiVersion();

    /// <summary>The glue's <c>identity</c>.</summary>
    [JSImport("identity", Module)]
    [return: JSMarshalAs<JSType.Number>]
    internal static partial int Identity([JSMarshalAs<JSType.MemoryView>] Span<byte> output);

    /// <summary>The glue's <c>load</c>.</summary>
    [JSImport("load", Module)]
    [return: JSMarshalAs<JSType.Number>]
    internal static partial int Load([JSMarshalAs<JSType.MemoryView>] Span<byte> input, [JSMarshalAs<JSType.MemoryView>] Span<byte> output);

    /// <summary>The glue's <c>begin</c>.</summary>
    [JSImport("begin", Module)]
    [return: JSMarshalAs<JSType.Number>]
    internal static partial int Begin([JSMarshalAs<JSType.MemoryView>] Span<byte> input, [JSMarshalAs<JSType.MemoryView>] Span<byte> output);

    /// <summary>The glue's <c>step</c>.</summary>
    [JSImport("step", Module)]
    [return: JSMarshalAs<JSType.Number>]
    internal static partial int Step([JSMarshalAs<JSType.MemoryView>] Span<byte> input, [JSMarshalAs<JSType.MemoryView>] Span<byte> output);
}
