using System.Runtime.InteropServices;

namespace MmoEngine.SimCore.Vehicles.Rapier;

/// <summary>
/// The server binding's declarations (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#native-abi, Server
/// binding): one bodiless <c>[LibraryImport]</c> partial per export of <c>libmmo_vehicles_rapier</c>, each buffer a pointer
/// from a <c>fixed</c> span and an <c>int32</c> length or capacity, with no last-error capture. The LibraryImport
/// generator writes their bodies, which the analyzer reads under the adapter's <c>MMO1008:interop</c> exemption. The host
/// that loads the library resolves it from the directory it is given.
/// </summary>
internal static unsafe partial class RapierNative
{
    /// <summary>The shim's library name.</summary>
    private const string Library = "libmmo_vehicles_rapier";

    /// <summary><c>veh_abi_version()</c>.</summary>
    [LibraryImport(Library, EntryPoint = "veh_abi_version", SetLastError = false)]
    internal static partial int AbiVersion();

    /// <summary><c>veh_identity(out, outCap)</c>.</summary>
    [LibraryImport(Library, EntryPoint = "veh_identity", SetLastError = false)]
    internal static partial int Identity(byte* output, int outputCapacity);

    /// <summary><c>veh_load(in, inLen, out, outCap)</c>.</summary>
    [LibraryImport(Library, EntryPoint = "veh_load", SetLastError = false)]
    internal static partial int Load(byte* input, int inputLength, byte* output, int outputCapacity);

    /// <summary><c>veh_begin(in, inLen, out, outCap)</c>.</summary>
    [LibraryImport(Library, EntryPoint = "veh_begin", SetLastError = false)]
    internal static partial int Begin(byte* input, int inputLength, byte* output, int outputCapacity);

    /// <summary><c>veh_step(in, inLen, out, outCap)</c>.</summary>
    [LibraryImport(Library, EntryPoint = "veh_step", SetLastError = false)]
    internal static partial int Step(byte* input, int inputLength, byte* output, int outputCapacity);
}
