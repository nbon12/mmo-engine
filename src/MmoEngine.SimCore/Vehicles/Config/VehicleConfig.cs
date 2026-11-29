using System.Collections.Generic;
using MmoEngine.SimCore.Config;

namespace MmoEngine.SimCore.Vehicles;

/// <summary>
/// The raw, unvalidated <c>vehicles</c> section of the simulation configuration, as <c>SimConfigJson</c>
/// binds it from JSON or <see cref="VehicleConfigBlock.Decode(System.ReadOnlySpan{byte})"/> reads it from a
/// vehicle config block (FR-005, specs/016-vehicle-physics-selection/contracts/vehicle-config.md#shape,
/// data-model.md#vehicle-configuration).
/// </summary>
/// <remarks>
/// Every leaf property is one row of the rule table in <see cref="VehicleConfigFields"/>: an
/// <see cref="int"/> for an Int row and a <see cref="float"/> for a Float row. The chassis half-extents,
/// the wheel list, its elements and their attachment points are nullable, so a missing one is a shape error
/// that <see cref="VehicleConfigGuard.Check"/> reports instead of a crash. The classes have no other public
/// instance property, because the rule-table tests walk them by reflection. Nothing here is validated:
/// <see cref="VehicleConfigGuard.Check"/> does that, and <see cref="CompiledVehicleConfig.Create"/> refuses
/// an invalid configuration. Attachment points are metres relative to the centre of mass in the chassis
/// frame (+X right, +Y up, +Z forward).
/// </remarks>
public sealed class VehicleConfig
{
    /// <summary><c>vehicles.maxVehicles</c> (<c>0x8001</c>): the most vehicles a world holds, 1 to 256.</summary>
    public int MaxVehicles { get; set; }

    /// <summary><c>vehicles.gravity</c> (<c>0x8002</c>): the vehicles' gravity, m/s².</summary>
    public float Gravity { get; set; }

    /// <summary><c>vehicles.massKg</c> (<c>0x8003</c>): the chassis mass, kg.</summary>
    public float MassKg { get; set; }

    /// <summary><c>vehicles.chassisHalfExtents</c> (<c>0x8004</c> to <c>0x8006</c>): the chassis box's half-extents, m.</summary>
    public VehicleVectorConfig? ChassisHalfExtents { get; set; }

    /// <summary><c>vehicles.chassisOffsetY</c> (<c>0x8007</c>): the box centre's height above the centre of mass, m.</summary>
    public float ChassisOffsetY { get; set; }

    /// <summary><c>vehicles.chassisFriction</c> (<c>0x8008</c>): the chassis's friction coefficient.</summary>
    public float ChassisFriction { get; set; }

    /// <summary>
    /// <c>vehicles.wheels[i]</c> (section 9, instance i): exactly four wheels, in order front left, front
    /// right, rear left and rear right.
    /// </summary>
    public List<VehicleWheelConfig?>? Wheels { get; set; }

    /// <summary><c>vehicles.wheelRadius</c> (<c>0x8009</c>): every wheel's radius, m.</summary>
    public float WheelRadius { get; set; }

    /// <summary><c>vehicles.suspensionRestLength</c> (<c>0x800A</c>): the suspension's rest length, m.</summary>
    public float SuspensionRestLength { get; set; }

    /// <summary><c>vehicles.suspensionTravel</c> (<c>0x800B</c>): the suspension's travel, m.</summary>
    public float SuspensionTravel { get; set; }

    /// <summary><c>vehicles.suspensionStiffness</c> (<c>0x800C</c>): each corner's spring stiffness, N/m.</summary>
    public float SuspensionStiffness { get; set; }

    /// <summary><c>vehicles.suspensionDamping</c> (<c>0x800D</c>): each corner's damping, N·s/m.</summary>
    public float SuspensionDamping { get; set; }

    /// <summary><c>vehicles.tireGrip</c> (<c>0x800E</c>): the tires' friction coefficient.</summary>
    public float TireGrip { get; set; }

    /// <summary><c>vehicles.tireSolverIterations</c> (<c>0x800F</c>): the tire solver's Gauss-Seidel passes.</summary>
    public int TireSolverIterations { get; set; }

    /// <summary><c>vehicles.driveForce</c> (<c>0x8010</c>): the forward drive force, N.</summary>
    public float DriveForce { get; set; }

    /// <summary><c>vehicles.topSpeed</c> (<c>0x8011</c>): the forward top speed, m/s.</summary>
    public float TopSpeed { get; set; }

    /// <summary><c>vehicles.driveCutbackFraction</c> (<c>0x8012</c>): the fraction of the top speed over which the drive force cuts back.</summary>
    public float DriveCutbackFraction { get; set; }

    /// <summary><c>vehicles.reverseDriveForce</c> (<c>0x8013</c>): the reverse drive force, N.</summary>
    public float ReverseDriveForce { get; set; }

    /// <summary><c>vehicles.reverseTopSpeed</c> (<c>0x8014</c>): the reverse top speed, m/s.</summary>
    public float ReverseTopSpeed { get; set; }

    /// <summary><c>vehicles.reverseEngageSpeed</c> (<c>0x8015</c>): the forward speed at or below which <c>Back</c> drives in reverse, m/s.</summary>
    public float ReverseEngageSpeed { get; set; }

    /// <summary><c>vehicles.brakeDeceleration</c> (<c>0x8016</c>): the braking deceleration, m/s².</summary>
    public float BrakeDeceleration { get; set; }

    /// <summary><c>vehicles.maxSteerAngleDeg</c> (<c>0x8017</c>): the front wheels' largest steering angle, degrees.</summary>
    public float MaxSteerAngleDeg { get; set; }

    /// <summary><c>vehicles.steerRateDegPerSecond</c> (<c>0x8018</c>): how fast the steering angle approaches its target, degrees per second.</summary>
    public float SteerRateDegPerSecond { get; set; }

    /// <summary><c>vehicles.substeps</c> (<c>0x8019</c>): K, the engine substeps per step.</summary>
    public int Substeps { get; set; }

    /// <summary><c>vehicles.contactTolerance</c> (<c>0x801A</c>): the separation at or below which two chassis are in contact, m.</summary>
    public float ContactTolerance { get; set; }

    /// <summary>A deep copy of this configuration: the half-extents, the wheel list, its wheels and their attachment points are copied too.</summary>
    public VehicleConfig Clone()
    {
        var copy = (VehicleConfig)MemberwiseClone();
        copy.ChassisHalfExtents = ChassisHalfExtents?.Clone();
        copy.Wheels = SimConfig.CloneList(Wheels, static w => w.Clone());
        return copy;
    }
}

/// <summary>One wheel of <see cref="VehicleConfig.Wheels"/>: <c>vehicles.wheels[i]</c>.</summary>
public sealed class VehicleWheelConfig
{
    /// <summary><c>vehicles.wheels[i].attach</c> (<c>0x9i01</c> to <c>0x9i03</c>): the wheel's attachment point, m.</summary>
    public VehicleVectorConfig? Attach { get; set; }

    /// <summary>A copy of this wheel and its attachment point.</summary>
    public VehicleWheelConfig Clone() => new() { Attach = Attach?.Clone() };
}

/// <summary>An <c>{ x, y, z }</c> object of the <c>vehicles</c> section: the chassis half-extents or a wheel's attachment point, m.</summary>
public sealed class VehicleVectorConfig
{
    /// <summary><c>x</c>, m; +X is right.</summary>
    public float X { get; set; }

    /// <summary><c>y</c>, m; +Y is up.</summary>
    public float Y { get; set; }

    /// <summary><c>z</c>, m; +Z is forward.</summary>
    public float Z { get; set; }

    /// <summary>A copy of this vector.</summary>
    public VehicleVectorConfig Clone() => (VehicleVectorConfig)MemberwiseClone();
}
