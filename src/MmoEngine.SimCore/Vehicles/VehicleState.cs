using MmoEngine.SimCore.Geometry;

namespace MmoEngine.SimCore.Vehicles;

/// <summary>
/// One vehicle's state inside canonical state version 2 (FR-012,
/// specs/016-vehicle-physics-selection/data-model.md#vehicle-state): the vehicle step's input and output.
/// Its members are named and ordered as the canonical state's 112-byte vehicle record
/// (contracts/vehicle-formats.md#vehicle-record-112-bytes). It is fixed-size and holds no reference, so
/// the step reads and writes it without allocating (FR-025). A vehicle that rolls onto its roof or side
/// stays valid and keeps stepping (spec Edge Cases).
/// </summary>
/// <remarks>
/// Two states are equal when every member is; <see cref="Vec3"/>, <see cref="Quat"/> and
/// <see cref="WheelState"/> members compare their bits.
/// </remarks>
public record struct VehicleState
{
    /// <summary>The lowest vehicle ID.</summary>
    public const uint MinId = 1;

    /// <summary>The highest vehicle ID.</summary>
    public const uint MaxId = 65535;

    /// <summary>The least <see cref="Quat.LengthSquared"/> a loaded orientation may have.</summary>
    public const float MinOrientationLengthSquared = 0.998f;

    /// <summary>The greatest <see cref="Quat.LengthSquared"/> a loaded orientation may have.</summary>
    public const float MaxOrientationLengthSquared = 1.002f;

    /// <summary>In [<see cref="MinId"/>, <see cref="MaxId"/>], unique in the world and strictly ascending in every list.</summary>
    public uint Id { get; set; }

    /// <summary>
    /// The centre of mass, world frame, metres; inside the playable area after every step, else the step
    /// faults with <c>VehicleOutOfBounds</c>.
    /// </summary>
    public Vec3 Position { get; set; }

    /// <summary>
    /// The orientation (x, y, z, w): the engine's own bits, never renormalised by the core. On load
    /// |q|² must be within [0.998, 1.002] (<see cref="IsLoadableOrientation"/>).
    /// </summary>
    public Quat Orientation { get; set; }

    /// <summary>The centre of mass's velocity, world frame, m/s.</summary>
    public Vec3 LinearVelocity { get; set; }

    /// <summary>The angular velocity, world frame, rad/s.</summary>
    public Vec3 AngularVelocity { get; set; }

    /// <summary>The four wheels: front left, front right, rear left, rear right.</summary>
    public VehicleWheels Wheels { get; set; }

    /// <summary>The sequence of the last applied command; 0 before the first.</summary>
    public uint LastSequence { get; set; }

    /// <summary>True when <paramref name="id"/> is a vehicle ID, in [1, 65535].</summary>
    public static bool IsValidId(uint id) => id >= MinId && id <= MaxId;

    /// <summary>
    /// True when <paramref name="orientation"/> may be loaded: its <see cref="Quat.LengthSquared"/>, in float,
    /// is within [<see cref="MinOrientationLengthSquared"/>, <see cref="MaxOrientationLengthSquared"/>]
    /// (contracts/vehicle-formats.md, "on load, |q|² within [0.998, 1.002]"). A NaN component gives false.
    /// </summary>
    public static bool IsLoadableOrientation(Quat orientation)
    {
        var lengthSquared = Quat.LengthSquared(orientation);
        return lengthSquared >= MinOrientationLengthSquared && lengthSquared <= MaxOrientationLengthSquared;
    }
}
