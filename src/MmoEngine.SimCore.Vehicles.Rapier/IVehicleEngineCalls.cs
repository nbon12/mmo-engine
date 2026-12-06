using System;

namespace MmoEngine.SimCore.Vehicles.Rapier;

/// <summary>
/// Rapier's binding to its shim's exports (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#native-abi,
/// Engine calls): one member per export, over byte spans, each returning the export's <c>int32</c>. It is declared here,
/// in Rapier's own namespace, and nowhere shared, so no other adapter references Rapier (fit-check criterion (d)). It is
/// public because <see cref="RapierEngineFactory"/>'s public constructor takes it from the host that builds the factory:
/// <see cref="RapierNativeCalls"/> on the server, <see cref="RapierJsCalls"/> in the browser, and a fake in tests.
/// </summary>
public interface IVehicleEngineCalls
{
    /// <summary><c>veh_abi_version()</c>: the shim's ABI version, 1 for this adapter.</summary>
    int AbiVersion();

    /// <summary>
    /// <c>veh_identity(out, outCap)</c>: writes the shim's identity string into <paramref name="output"/> as far as it fits
    /// and returns its full length in bytes.
    /// </summary>
    int Identity(Span<byte> output);

    /// <summary><c>veh_load(in, inLen, out, outCap)</c>: the load payload; 0, or a negative code with a message in <paramref name="output"/>.</summary>
    int Load(ReadOnlySpan<byte> input, Span<byte> output);

    /// <summary><c>veh_begin(in, inLen, out, outCap)</c>: <c>u32 count</c> and the vehicle IDs; 0, or a negative code.</summary>
    int Begin(ReadOnlySpan<byte> input, Span<byte> output);

    /// <summary>
    /// <c>veh_step(in, inLen, out, outCap)</c>: <c>u32 substepLengthBits</c>, <c>u32 count</c> and the body records; the
    /// bytes written to <paramref name="output"/> (<c>u32 count</c> and the records), or a negative code (−4 with
    /// <c>i32 engineCode</c> at the start of <paramref name="output"/>).
    /// </summary>
    int Step(ReadOnlySpan<byte> input, Span<byte> output);
}
