using MmoEngine.SimCore.Inputs;

namespace MmoEngine.SimCore.World;

/// <summary>
/// One vehicle's input for one world step (016, specs/016-vehicle-physics-selection/data-model.md#vehicle-commands):
/// the vehicle's index in the world's vehicle list (ascending vehicle ID) and its decoded, not yet validated,
/// command, 015's input command version 1. A step takes at most one per vehicle, in ascending index.
/// </summary>
public readonly record struct VehicleCommand(int VehicleIndex, InputCommand Command);
