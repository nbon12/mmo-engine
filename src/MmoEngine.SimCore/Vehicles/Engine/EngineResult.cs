namespace MmoEngine.SimCore.Vehicles;

/// <summary>
/// What an <see cref="IVehicleEngine"/> call returns (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#interface):
/// its code and, for <see cref="EngineResultCode.Faulted"/> and <see cref="EngineResultCode.LoadRefused"/>,
/// the engine's own detail code. A <see cref="IVehicleEngine.Step"/> that returns
/// <see cref="EngineResultCode.Faulted"/> stops the world step with <c>StepFault { EngineFault }</c>, carrying
/// <see cref="EngineDetail"/>, and commits nothing.
/// </summary>
/// <param name="Code">Ok, Faulted or LoadRefused.</param>
/// <param name="EngineDetail">The engine's own code for a fault or a refusal; 0 with <see cref="EngineResultCode.Ok"/>.</param>
public readonly record struct EngineResult(EngineResultCode Code, int EngineDetail);

/// <summary>The outcome of an <see cref="IVehicleEngine"/> call.</summary>
public enum EngineResultCode : byte
{
    /// <summary>The call did what it was asked.</summary>
    Ok = 0,

    /// <summary>The engine failed during the call; the world step stops with <c>EngineFault</c>.</summary>
    Faulted = 1,

    /// <summary>The engine refused what <see cref="IVehicleEngine.Load"/> or <see cref="IVehicleEngine.Begin"/> gave it.</summary>
    LoadRefused = 2,
}
