using System;
using System.Collections.Immutable;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Geometry;

namespace MmoEngine.SimCore.Vehicles;

/// <summary>
/// The validated, compiled vehicle configuration the vehicle step reads, and the only one it reads
/// (specs/016-vehicle-physics-selection/data-model.md#compiledvehicleconfig,
/// contracts/vehicle-config.md#compile-time-conversions). <see cref="Create"/> runs the guard and refuses an
/// invalid configuration, so no step can run on an unvalidated value. Every conversion is done once, in
/// <see cref="float"/> with the parenthesisation written on each member, from the configuration's bits, so
/// every build gets the same compiled bits. It is immutable and may be shared.
/// </summary>
public sealed class CompiledVehicleConfig
{
    private readonly VehicleConfig _config;

    private CompiledVehicleConfig(VehicleConfig config, int stepRateHz)
    {
        _config = config;
        var half = config.ChassisHalfExtents!;
        var wheels = config.Wheels!;
        var massKg = config.MassKg;
        var offsetY = config.ChassisOffsetY;

        StepRateHz = stepRateHz;
        MaxVehicles = config.MaxVehicles;
        Gravity = config.Gravity;
        MassKg = massKg;
        ChassisHalfExtents = new Vec3(half.X, half.Y, half.Z);
        ChassisOffsetY = offsetY;
        ChassisFriction = config.ChassisFriction;

        var attach = ImmutableArray.CreateBuilder<Vec3>(VehicleConfigFields.WheelCount);
        for (var i = 0; i < VehicleConfigFields.WheelCount; i++)
        {
            var point = wheels[i]!.Attach!;
            attach.Add(new Vec3(point.X, point.Y, point.Z));
        }

        WheelAttach = attach.MoveToImmutable();
        WheelRadius = config.WheelRadius;
        SuspensionRestLength = config.SuspensionRestLength;
        SuspensionTravel = config.SuspensionTravel;
        SuspensionStiffness = config.SuspensionStiffness;
        SuspensionDamping = config.SuspensionDamping;
        TireGrip = config.TireGrip;
        TireSolverIterations = config.TireSolverIterations;
        DriveForce = config.DriveForce;
        TopSpeed = config.TopSpeed;
        DriveCutbackFraction = config.DriveCutbackFraction;
        ReverseDriveForce = config.ReverseDriveForce;
        ReverseTopSpeed = config.ReverseTopSpeed;
        ReverseEngageSpeed = config.ReverseEngageSpeed;
        BrakeDeceleration = config.BrakeDeceleration;
        Substeps = config.Substeps;
        ContactTolerance = config.ContactTolerance;

        SubstepLength = 1f / stepRateHz / config.Substeps;

        var parallelAxis = (massKg * offsetY) * offsetY;
        var inertiaX = (((massKg / 12f) * ((half.Y * half.Y) + (half.Z * half.Z))) * 4f) + parallelAxis;
        var inertiaY = ((massKg / 12f) * ((half.X * half.X) + (half.Z * half.Z))) * 4f;
        var inertiaZ = (((massKg / 12f) * ((half.X * half.X) + (half.Y * half.Y))) * 4f) + parallelAxis;
        Inertia = new Vec3(inertiaX, inertiaY, inertiaZ);
        InverseInertia = new Vec3(1f / inertiaX, 1f / inertiaY, 1f / inertiaZ);

        MaxSteerAngle = (config.MaxSteerAngleDeg * System.MathF.PI) / 180f;
        SteerRatePerSubstep = ((config.SteerRateDegPerSecond * System.MathF.PI) / 180f) * SubstepLength;
        WheelRayLength = config.SuspensionRestLength + config.WheelRadius;
        Wheelbase = WheelAttach[0].Z - WheelAttach[2].Z;
        Track = WheelAttach[1].X - WheelAttach[0].X;
        SpawnCompression = (massKg * config.Gravity) / (4f * config.SuspensionStiffness);
    }

    // ---------------------------------------------------------------- the configuration's values

    /// <summary>The step rate the configuration was compiled at, 015's <c>stepRateHz</c>.</summary>
    public int StepRateHz { get; }

    /// <summary><c>vehicles.maxVehicles</c>.</summary>
    public int MaxVehicles { get; }

    /// <summary><c>vehicles.gravity</c>, m/s².</summary>
    public float Gravity { get; }

    /// <summary><c>vehicles.massKg</c>, kg.</summary>
    public float MassKg { get; }

    /// <summary><c>vehicles.chassisHalfExtents</c>, m.</summary>
    public Vec3 ChassisHalfExtents { get; }

    /// <summary><c>vehicles.chassisOffsetY</c>: the box centre's height above the centre of mass, m.</summary>
    public float ChassisOffsetY { get; }

    /// <summary><c>vehicles.chassisFriction</c>.</summary>
    public float ChassisFriction { get; }

    /// <summary>
    /// <c>vehicles.wheels[i].attach</c> for the four wheels, front left, front right, rear left and rear right,
    /// m from the centre of mass in the chassis frame.
    /// </summary>
    public ImmutableArray<Vec3> WheelAttach { get; }

    /// <summary><c>vehicles.wheelRadius</c>, m.</summary>
    public float WheelRadius { get; }

    /// <summary><c>vehicles.suspensionRestLength</c>, m.</summary>
    public float SuspensionRestLength { get; }

    /// <summary><c>vehicles.suspensionTravel</c>, m.</summary>
    public float SuspensionTravel { get; }

    /// <summary><c>vehicles.suspensionStiffness</c>, N/m per corner.</summary>
    public float SuspensionStiffness { get; }

    /// <summary><c>vehicles.suspensionDamping</c>, N·s/m per corner.</summary>
    public float SuspensionDamping { get; }

    /// <summary><c>vehicles.tireGrip</c>.</summary>
    public float TireGrip { get; }

    /// <summary><c>vehicles.tireSolverIterations</c>: the tire solver's Gauss-Seidel passes per substep.</summary>
    public int TireSolverIterations { get; }

    /// <summary><c>vehicles.driveForce</c>, N.</summary>
    public float DriveForce { get; }

    /// <summary><c>vehicles.topSpeed</c>, m/s.</summary>
    public float TopSpeed { get; }

    /// <summary><c>vehicles.driveCutbackFraction</c>.</summary>
    public float DriveCutbackFraction { get; }

    /// <summary><c>vehicles.reverseDriveForce</c>, N.</summary>
    public float ReverseDriveForce { get; }

    /// <summary><c>vehicles.reverseTopSpeed</c>, m/s.</summary>
    public float ReverseTopSpeed { get; }

    /// <summary><c>vehicles.reverseEngageSpeed</c>, m/s.</summary>
    public float ReverseEngageSpeed { get; }

    /// <summary><c>vehicles.brakeDeceleration</c>, m/s².</summary>
    public float BrakeDeceleration { get; }

    /// <summary><c>vehicles.substeps</c>: K, the engine substeps per step.</summary>
    public int Substeps { get; }

    /// <summary><c>vehicles.contactTolerance</c>, m.</summary>
    public float ContactTolerance { get; }

    /// <summary>
    /// A deep copy of the validated configuration, so a recorder can write a stream's vehicle config block.
    /// Each read returns a new copy, so no caller can change this one.
    /// </summary>
    public VehicleConfig Config => _config.Clone();

    // ---------------------------------------------------------------- derived values

    /// <summary>The substep length, <c>1f / stepRateHz / substeps</c> (015's step length divided by K), in seconds.</summary>
    public float SubstepLength { get; }

    /// <summary>
    /// The chassis's diagonal inertia about the centre of mass, kg·m²: the box about its centre,
    /// <c>((m / 12f) * ((h_y * h_y) + (h_z * h_z))) * 4f</c> on X and so on, plus the parallel-axis term
    /// <c>(m * d) * d</c> on the X and Z axes for the vertical offset d = <c>chassisOffsetY</c>.
    /// </summary>
    public Vec3 Inertia { get; }

    /// <summary><c>1f / Inertia</c>, per diagonal entry.</summary>
    public Vec3 InverseInertia { get; }

    /// <summary>The front wheels' largest steering angle, <c>(maxSteerAngleDeg * MathF.PI) / 180f</c> (015's angle rule), radians.</summary>
    public float MaxSteerAngle { get; }

    /// <summary>
    /// How far the steering angle moves toward its target in one substep,
    /// <c>((steerRateDegPerSecond * MathF.PI) / 180f) * SubstepLength</c>, radians.
    /// </summary>
    public float SteerRatePerSubstep { get; }

    /// <summary>Each wheel's ray length, <c>suspensionRestLength + wheelRadius</c>, m.</summary>
    public float WheelRayLength { get; }

    /// <summary>The front axle's z minus the rear axle's (VR01 makes each unique), m.</summary>
    public float Wheelbase { get; }

    /// <summary>The front axle's right wheel's x minus its left wheel's, positive with +X right (VR03), m.</summary>
    public float Track { get; }

    /// <summary>
    /// The static-equilibrium compression the scenario builders spawn with, <c>(massKg * gravity) /
    /// (4f * suspensionStiffness)</c>, m.
    /// </summary>
    public float SpawnCompression { get; }

    /// <summary>
    /// Runs <see cref="VehicleConfigGuard.Check"/> on <paramref name="config"/> at <paramref name="stepRateHz"/>
    /// (VR07 and the substep length need the rate) and, when it finds no error, compiles a deep copy of it, so
    /// a later change to <paramref name="config"/> changes nothing compiled.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stepRateHz"/> is not positive.</exception>
    /// <exception cref="ConfigValidationException">The guard found errors; they are its list, in order.</exception>
    public static CompiledVehicleConfig Create(VehicleConfig config, int stepRateHz)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stepRateHz);
        var errors = VehicleConfigGuard.Check(config, stepRateHz);
        if (errors.Count != 0)
        {
            throw new ConfigValidationException(errors);
        }

        return new CompiledVehicleConfig(config.Clone(), stepRateHz);
    }
}
