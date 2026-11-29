using MmoEngine.SimCore.Geometry;

namespace MmoEngine.SimCore.Vehicles;

/// <summary>
/// One vehicle's chassis body as it crosses into an engine and back each substep
/// (specs/016-vehicle-physics-selection/data-model.md#vehicle-body-the-adapters-crossing,
/// contracts/engine-adapter.md#interface): its ID, its pose and its velocities, 56 bytes on the native ABI's
/// wire (<c>u32 id</c> and 13 <c>f32</c> as raw bits). The wheel state never crosses: it is the core's.
/// </summary>
public struct VehicleBody
{
    /// <summary>The vehicle ID, in [1, 65535]; bodies are passed in ascending ID.</summary>
    public uint Id;

    /// <summary>The centre of mass in the world frame, in metres.</summary>
    public Vec3 Position;

    /// <summary>The orientation (x, y, z, w), the engine's own bits.</summary>
    public Quat Orientation;

    /// <summary>The centre of mass's velocity in the world frame, m/s.</summary>
    public Vec3 LinearVelocity;

    /// <summary>The angular velocity in the world frame, rad/s.</summary>
    public Vec3 AngularVelocity;
}
