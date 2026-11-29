using MmoEngine.SimCore.Formats;

namespace MmoEngine.SimCore.World;

/// <summary>
/// Why a step was refused, and where (specs/015-shared-simulation-core/data-model.md#stepfault): the
/// code, and the field as the state layout table numbers it (<see cref="FieldOrdinal"/>) with the
/// element's index in its list (<see cref="ElementIndex"/>, its position in ascending ID order).
/// Recording a fault allocates nothing; only reading <see cref="Path"/> formats the text.
/// <c>default(StepFault)</c> is <see cref="StepFaultCode.None"/>: the step committed.
/// </summary>
/// <param name="Code">None, NonFinite or QueryCapacityExceeded, and (016) VehicleOutOfBounds or EngineFault.</param>
/// <param name="FieldOrdinal">
/// The field's ordinal in <see cref="StateSerializer.Layout"/>. A <see cref="StepFaultCode.QueryCapacityExceeded"/>
/// fault names the moving character by its <c>id</c> field, such as <c>characters[0].id</c>.
/// </param>
/// <param name="ElementIndex">
/// The element's index in its list; for a weapon field, the character index × 8 + the slot
/// (<see cref="StateSerializer.FieldPath"/>); 0 for a header or count field.
/// </param>
public readonly record struct StepFault(StepFaultCode Code, int FieldOrdinal, int ElementIndex)
{
    /// <summary>The <see cref="Path"/> of an <see cref="StepFaultCode.EngineFault"/>, which names the engine rather than a state field.</summary>
    public const string EnginePath = "engine";

    /// <summary>
    /// The engine's own code on an <see cref="StepFaultCode.EngineFault"/> (016), the
    /// <c>EngineResult.EngineDetail</c> its <c>Step</c> returned; 0 for every other code.
    /// </summary>
    public int EngineDetail { get; init; }

    /// <summary>
    /// The field's path through the state layout, such as <c>characters[3].velocity.y</c>,
    /// <c>events.hits[0].t</c> or <c>vehicles[1].position.x</c>; <see cref="EnginePath"/> for an
    /// <see cref="StepFaultCode.EngineFault"/>; empty when the step committed. Formatted when read.
    /// </summary>
    public string Path => Code switch
    {
        StepFaultCode.None => string.Empty,
        StepFaultCode.EngineFault => EnginePath,
        _ => StateSerializer.FieldPath(FieldOrdinal, ElementIndex),
    };

    /// <summary>An <see cref="StepFaultCode.EngineFault"/> carrying the engine's <paramref name="engineDetail"/>.</summary>
    internal static StepFault Engine(int engineDetail) =>
        new(StepFaultCode.EngineFault, StateSerializer.VehicleCountField, 0) { EngineDetail = engineDetail };
}
