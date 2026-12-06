using System;

namespace MmoEngine.SimCore.Vehicles.Rapier;

/// <summary>
/// Rapier's server binding (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#native-abi, Binding choice): each
/// member pins its spans with <c>fixed</c> and calls <see cref="RapierNative"/>'s export with their pointers and lengths. The
/// server's engine catalog passes it to <see cref="RapierEngineFactory"/> once Rapier is built.
/// </summary>
public sealed unsafe class RapierNativeCalls : IVehicleEngineCalls
{
    /// <inheritdoc />
    public int AbiVersion() => RapierNative.AbiVersion();

    /// <inheritdoc />
    public int Identity(Span<byte> output)
    {
        fixed (byte* outputPointer = output)
        {
            return RapierNative.Identity(outputPointer, output.Length);
        }
    }

    /// <inheritdoc />
    public int Load(ReadOnlySpan<byte> input, Span<byte> output)
    {
        fixed (byte* inputPointer = input)
        fixed (byte* outputPointer = output)
        {
            return RapierNative.Load(inputPointer, input.Length, outputPointer, output.Length);
        }
    }

    /// <inheritdoc />
    public int Begin(ReadOnlySpan<byte> input, Span<byte> output)
    {
        fixed (byte* inputPointer = input)
        fixed (byte* outputPointer = output)
        {
            return RapierNative.Begin(inputPointer, input.Length, outputPointer, output.Length);
        }
    }

    /// <inheritdoc />
    public int Step(ReadOnlySpan<byte> input, Span<byte> output)
    {
        fixed (byte* inputPointer = input)
        fixed (byte* outputPointer = output)
        {
            return RapierNative.Step(inputPointer, input.Length, outputPointer, output.Length);
        }
    }
}
