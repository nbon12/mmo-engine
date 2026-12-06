using System;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace MmoEngine.SimCore.Vehicles.Rapier;

/// <summary>
/// Rapier's browser binding (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#native-abi, Binding choice):
/// each member calls <see cref="RapierJs"/>'s import with its spans as MemoryViews. A MemoryView is a <c>Span&lt;byte&gt;</c>,
/// so the input crosses as a view over the same bytes; the glue only copies it into the module's input area
/// (<c>inView.copyTo(...)</c>, research R14) and never writes it. Rapier's browser host passes this binding to
/// <see cref="RapierEngineFactory"/> once Rapier is built.
/// </summary>
[SupportedOSPlatform("browser")]
public sealed class RapierJsCalls : IVehicleEngineCalls
{
    /// <inheritdoc />
    public int AbiVersion() => RapierJs.AbiVersion();

    /// <inheritdoc />
    public int Identity(Span<byte> output) => RapierJs.Identity(output);

    /// <inheritdoc />
    public int Load(ReadOnlySpan<byte> input, Span<byte> output) => RapierJs.Load(View(input), output);

    /// <inheritdoc />
    public int Begin(ReadOnlySpan<byte> input, Span<byte> output) => RapierJs.Begin(View(input), output);

    /// <inheritdoc />
    public int Step(ReadOnlySpan<byte> input, Span<byte> output) => RapierJs.Step(View(input), output);

    /// <summary>The input's bytes as the span a MemoryView takes, with no copy; the glue reads them only.</summary>
    private static Span<byte> View(ReadOnlySpan<byte> input) => MemoryMarshal.CreateSpan(ref MemoryMarshal.GetReference(input), input.Length);
}
