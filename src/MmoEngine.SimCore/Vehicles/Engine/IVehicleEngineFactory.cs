namespace MmoEngine.SimCore.Vehicles;

/// <summary>
/// Makes the engine instances of one candidate build (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#interface):
/// every world gets its own <see cref="IVehicleEngine"/>, and the factory's <see cref="Identity"/> is the one
/// its engines report and every stream recorded with them carries.
/// </summary>
public interface IVehicleEngineFactory
{
    /// <summary>The identity of every engine this factory creates.</summary>
    EngineIdentity Identity { get; }

    /// <summary>
    /// A new engine instance for one world, which is its only caller (Principle II). The caller owns it and
    /// disposes it once after the world's last call, on every path (<see cref="IVehicleEngine"/>).
    /// </summary>
    IVehicleEngine Create();
}
