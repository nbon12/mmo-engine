namespace MmoEngine.SimCore.Vehicles;

/// <summary>
/// The candidate engine an <see cref="EngineIdentity"/> names, as its <c>u8</c> code in a version 2 stream's
/// header (specs/016-vehicle-physics-selection/data-model.md#engine-identity,
/// contracts/engine-adapter.md#interface). This declaration is the one shared file that names the
/// candidates; no shared code branches on a member of it.
/// </summary>
public enum EngineCode : byte
{
    /// <summary>BepuPhysics2, on the server and in the browser through the .NET WebAssembly runtime.</summary>
    Bepu = 1,

    /// <summary>Jolt Physics, through its native shim and its WebAssembly module.</summary>
    Jolt = 2,

    /// <summary>Rapier, through the same byte ABI as Jolt once it is built.</summary>
    Rapier = 3,

    /// <summary>The engine-free fixture engine the checks are proven on; it never takes part in a real decision.</summary>
    Fixture = 255,
}
