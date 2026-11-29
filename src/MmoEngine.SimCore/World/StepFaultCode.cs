namespace MmoEngine.SimCore.World;

/// <summary>Why a step was refused (data-model.md#stepfault; 016 adds the vehicle codes, data-model.md#step-events-and-faults-extends-015).</summary>
public enum StepFaultCode : byte
{
    /// <summary>The step committed.</summary>
    None = 0,

    /// <summary>A float in the next state or its events is NaN or infinite.</summary>
    NonFinite = 1,

    /// <summary>A collision query had more candidates than its buffer; a valid configuration makes this impossible.</summary>
    QueryCapacityExceeded = 2,

    /// <summary>
    /// A vehicle's centre of mass left the playable area after the vehicle step's last substep (016): x or z
    /// outside the heightfield's X–Z extent, or |y| above 8192 m.
    /// </summary>
    VehicleOutOfBounds = 3,

    /// <summary>The vehicle engine's <c>Step</c> returned <c>Faulted</c> (016); <c>StepFault.EngineDetail</c> carries its code.</summary>
    EngineFault = 4,
}
