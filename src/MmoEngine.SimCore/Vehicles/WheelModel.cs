using System;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Math;

namespace MmoEngine.SimCore.Vehicles;

/// <summary>
/// What one <see cref="WheelModel.Substep"/> did, as 015's <c>MovementResult</c> counts its work: the segment
/// queries made, one per wheel, and the Gauss–Seidel passes run over the tires, <c>vehicles.tireSolverIterations</c>.
/// </summary>
/// <param name="Rays">The <see cref="CollisionWorld.SegmentQuery"/> calls made: always the four wheels.</param>
/// <param name="TirePasses">The tire solver passes run: always <c>tireSolverIterations</c>.</param>
public readonly record struct WheelModelResult(int Rays, int TirePasses);

/// <summary>
/// Stage V2 of the vehicle step (FR-005, FR-008, FR-033; specs/016-vehicle-physics-selection/data-model.md,
/// World step order; research R2): the core's one raycast-wheel model, the same code for every engine. Per
/// vehicle and per substep it maps the command (<see cref="VehicleCommands"/>), steers the front wheels, casts
/// each wheel's ray through the core's <see cref="CollisionWorld.SegmentQuery"/>, sets each wheel's
/// compression, contact, spin and steering angle, and applies the suspension and tire impulses to the chassis
/// velocities the core owns. The engine then integrates the pose (stage V3).
/// </summary>
/// <remarks>
/// <para>
/// One substep, in this order, every operation in float with the parenthesisation written here:
/// </para>
/// <list type="number">
/// <item><description>The chassis axes (<see cref="Quat.Axes"/>), the forward speed v·forward, and the control
/// <see cref="VehicleCommands.Map"/> gives for it. The front wheels' steering angle moves toward the target by
/// <see cref="VehicleCommands.SteerToward"/>; the rear wheels' is 0.</description></item>
/// <item><description>Each wheel's ray, from its attach point <c>position + R·attach</c> along the chassis down
/// axis, <c>WheelRayLength</c> (rest + radius) long. A hit at fraction T is at distance d = T · length; the
/// suspension length is <c>Clamp(d − radius, rest − travel, rest)</c>, the compression <c>Min(rest − length, travel)</c>
/// (the cap only catches <c>rest − (rest − travel)</c> rounding one float step above travel when bottomed out, so the
/// compression stays in [0, travel] and the committed state reloads) and the contact 1. A miss gives compression 0 and contact 0 and leaves the spin as it was. The hit triangle's unit
/// normal, turned to face against the ray, is the contact normal n, and the hit point is the contact point.</description></item>
/// <item><description>The suspension: <c>F = Max(0, (k · s) + ((c · (s − s_prev)) / dt))</c> with s the
/// compression and s_prev the wheel's stored compression (the change read as ṡ), applied as the impulse
/// <c>n · (F · dt)</c> at the contact point, wheel by wheel in wheel order.</description></item>
/// <item><description>The tires, <c>tireSolverIterations</c> Gauss–Seidel passes over the wheels in contact, in
/// wheel order, each reading the chassis velocity the impulses before it left. A wheel's rolling direction is its
/// steered forward axis projected onto the contact plane, its lateral direction n × rolling. The longitudinal
/// impulse is the drive, <c>(DriveForce · dt) / 4</c> per wheel in contact (every wheel driven, so a wheel off
/// the ground transmits nothing), or while braking the impulse that cancels the contact's rolling velocity,
/// accumulated over the passes and capped at <c>((m · b) · dt) / 4</c>; the lateral impulse cancels the
/// contact's lateral velocity through its effective mass, accumulated over the passes. The accumulated pair is
/// clipped to the friction circle <c>tireGrip · F · dt</c>, and each pass applies the change of the pair.</description></item>
/// <item><description>Each impulse J at arm r (the contact point minus the centre of mass) changes the velocities
/// by <c>Δv = J / m</c> and <c>Δω = I_w⁻¹ (r × J)</c>, the configured mass and the compiled diagonal inertia
/// rotated into the world frame through the chassis axes.</description></item>
/// <item><description>The spin of each wheel in contact: its rolling contact speed over the radius,
/// <c>((v + (ω × r))·rolling) / radius</c> with the velocities the substep started from, the speed at which the
/// contact point meets the ground, before this substep's impulses. No force reads the spin.</description></item>
/// </list>
/// <para>
/// The model writes the vehicle's four wheel states and its two velocities, and nothing else: a vehicle with no
/// wheel in contact keeps its velocities bit for bit. Its scratch buffers belong to the world that creates it
/// and are allocated once, in the constructor; a substep allocates nothing, and every loop is bounded by the
/// four wheels and <c>tireSolverIterations</c>.
/// </para>
/// </remarks>
public sealed class WheelModel
{
    private const int WheelCount = VehicleWheels.WheelCount;

    /// <summary>The front wheels are 0 and 1; the rear wheels, 2 and 3, never steer.</summary>
    private const int FrontWheelCount = 2;

    /// <summary>A rolling direction whose projection onto the contact plane is shorter than this squared gets no tire impulse.</summary>
    private const float MinDirectionLengthSquared = 1e-6f;

    private readonly CompiledVehicleConfig _config;
    private readonly CollisionWorld _collision;

    // Per wheel, for the substep being run: whether it has a tire impulse, its arm from the centre of mass,
    // its rolling and lateral directions, their effective masses, the suspension impulse, and the two
    // accumulated tire impulses.
    private readonly bool[] _hasTire;
    private readonly Vec3[] _arm;
    private readonly Vec3[] _rolling;
    private readonly Vec3[] _lateral;
    private readonly float[] _rollingMass;
    private readonly float[] _lateralMass;
    private readonly float[] _normalImpulse;
    private readonly float[] _rollingImpulse;
    private readonly float[] _lateralImpulse;

    // The chassis axes, the inverse mass and the inverse inertia of the substep being run.
    private Vec3 _right;
    private Vec3 _up;
    private Vec3 _forward;
    private float _inverseMass;
    private Vec3 _inverseInertia;

    /// <summary>The world-owned stage over <paramref name="collision"/> with <paramref name="config"/>; its buffers are allocated here, once.</summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public WheelModel(CompiledVehicleConfig config, CollisionWorld collision)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(collision);
        _config = config;
        _collision = collision;
        _hasTire = new bool[WheelCount];
        _arm = new Vec3[WheelCount];
        _rolling = new Vec3[WheelCount];
        _lateral = new Vec3[WheelCount];
        _rollingMass = new float[WheelCount];
        _lateralMass = new float[WheelCount];
        _normalImpulse = new float[WheelCount];
        _rollingImpulse = new float[WheelCount];
        _lateralImpulse = new float[WheelCount];
    }

    /// <summary>
    /// Runs one substep of the wheel model for <paramref name="vehicle"/> with <paramref name="buttons"/>, the
    /// vehicle's accepted (or neutral) buttons: it writes the four wheel states and the linear and angular
    /// velocities, and nothing else. The wheel states it is given hold the previous substep's compression and
    /// steering angle, and the spin a wheel out of contact keeps.
    /// </summary>
    public WheelModelResult Substep(ref VehicleState vehicle, Buttons buttons)
    {
        var config = _config;
        Quat.Axes(vehicle.Orientation, out _right, out _up, out _forward);
        _inverseMass = 1f / config.MassKg;
        _inverseInertia = config.InverseInertia;
        var position = vehicle.Position;
        var linear = vehicle.LinearVelocity;
        var angular = vehicle.AngularVelocity;
        var startLinear = linear;
        var startAngular = angular;
        var dt = config.SubstepLength;

        var control = VehicleCommands.Map(buttons, Vec3.Dot(linear, _forward), config);
        var wheels = vehicle.Wheels;
        var down = new Vec3(-_up.X, -_up.Y, -_up.Z);
        var rayLength = config.WheelRayLength;
        var ray = down * rayLength;
        var radius = config.WheelRadius;
        var rest = config.SuspensionRestLength;
        var shortest = rest - config.SuspensionTravel;
        var anyTire = false;

        // Steering, rays and the suspension, wheel by wheel.
        for (var w = 0; w < WheelCount; w++)
        {
            var wheel = wheels[w];
            var previousCompression = wheel.Compression;
            wheel.SteeringAngle = w < FrontWheelCount ? VehicleCommands.SteerToward(wheel.SteeringAngle, control.SteeringTarget, config) : 0f;
            _hasTire[w] = false;
            _rollingImpulse[w] = 0f;
            _lateralImpulse[w] = 0f;

            var start = position + ToWorld(config.WheelAttach[w]);
            if (!_collision.SegmentQuery(start, start + ray, out var hit))
            {
                wheel.Compression = 0f;
                wheel.Contact = WheelState.NoContact;
                wheels[w] = wheel;
                continue;
            }

            // rest − (rest − travel) can round one float step above travel, so the result is capped at travel;
            // every value already in [0, travel] keeps its bits.
            var distance = hit.T * rayLength;
            var compression = SimMath.Min(rest - SimMath.Clamp(distance - radius, shortest, rest), config.SuspensionTravel);
            wheel.Compression = compression;
            wheel.Contact = WheelState.InContact;
            wheels[w] = wheel;

            _collision.GetTriangle(hit.TriangleId, out _, out _, out _, out var normal);
            if (Vec3.Dot(normal, down) > 0f)
            {
                normal = new Vec3(-normal.X, -normal.Y, -normal.Z);
            }

            var arm = (start + (down * distance)) - position;
            _arm[w] = arm;
            var force = SimMath.Max((config.SuspensionStiffness * compression) + ((config.SuspensionDamping * (compression - previousCompression)) / dt), 0f);
            var normalImpulse = force * dt;
            _normalImpulse[w] = normalImpulse;
            Apply(normal * normalImpulse, arm, ref linear, ref angular);

            var steered = SteeredForward(wheel.SteeringAngle);
            var along = steered - (normal * Vec3.Dot(normal, steered));
            var alongSquared = Vec3.LengthSquared(along);
            if (alongSquared < MinDirectionLengthSquared)
            {
                continue;
            }

            var rolling = along * (1f / SimMath.Sqrt(alongSquared));
            var lateral = Vec3.Cross(normal, rolling);
            _rolling[w] = rolling;
            _lateral[w] = lateral;
            wheel.Spin = Vec3.Dot(startLinear + Vec3.Cross(startAngular, arm), rolling) / radius;
            wheels[w] = wheel;
            _rollingMass[w] = EffectiveMass(arm, rolling);
            _lateralMass[w] = EffectiveMass(arm, lateral);
            _hasTire[w] = true;
            anyTire = true;
        }

        // The tires: Gauss-Seidel passes over the wheels in contact, each reading the velocity the impulses before it left.
        var passes = config.TireSolverIterations;
        if (anyTire)
        {
            var drive = control.Brake ? 0f : (control.DriveForce * dt) / WheelCount;
            var brakeCap = ((config.MassKg * config.BrakeDeceleration) * dt) / WheelCount;
            var grip = config.TireGrip;
            for (var pass = 0; pass < passes; pass++)
            {
                for (var w = 0; w < WheelCount; w++)
                {
                    if (!_hasTire[w])
                    {
                        continue;
                    }

                    var arm = _arm[w];
                    var contactVelocity = linear + Vec3.Cross(angular, arm);
                    var rollingTarget = control.Brake
                        ? SimMath.Clamp(_rollingImpulse[w] - (Vec3.Dot(contactVelocity, _rolling[w]) * _rollingMass[w]), -brakeCap, brakeCap)
                        : drive;
                    var lateralTarget = _lateralImpulse[w] - (Vec3.Dot(contactVelocity, _lateral[w]) * _lateralMass[w]);
                    var limit = grip * _normalImpulse[w];
                    var squared = (rollingTarget * rollingTarget) + (lateralTarget * lateralTarget);
                    if (squared > (limit * limit))
                    {
                        var scale = limit / SimMath.Sqrt(squared);
                        rollingTarget *= scale;
                        lateralTarget *= scale;
                    }

                    var rollingChange = rollingTarget - _rollingImpulse[w];
                    var lateralChange = lateralTarget - _lateralImpulse[w];
                    _rollingImpulse[w] = rollingTarget;
                    _lateralImpulse[w] = lateralTarget;
                    Apply((_rolling[w] * rollingChange) + (_lateral[w] * lateralChange), arm, ref linear, ref angular);
                }
            }

        }

        // Only a wheel in contact applies an impulse, so with none the velocities keep their bits.
        vehicle.Wheels = wheels;
        vehicle.LinearVelocity = linear;
        vehicle.AngularVelocity = angular;
        return new WheelModelResult(WheelCount, passes);
    }

    /// <summary>A chassis-frame vector in the world frame: <c>((right · x) + (up · y)) + (forward · z)</c>.</summary>
    private Vec3 ToWorld(Vec3 local) => ((_right * local.X) + (_up * local.Y)) + (_forward * local.Z);

    /// <summary>A world-frame vector in the chassis frame: its dot products with the right, up and forward axes.</summary>
    private Vec3 ToLocal(Vec3 world) => new(Vec3.Dot(world, _right), Vec3.Dot(world, _up), Vec3.Dot(world, _forward));

    /// <summary>The wheel's forward axis steered by <paramref name="angle"/>, positive to the right: <c>(forward · cos δ) + (right · sin δ)</c>.</summary>
    private Vec3 SteeredForward(float angle)
    {
        if (angle == 0f)
        {
            return _forward;
        }

        SimMath.SinCos(angle, out var sin, out var cos);
        return (_forward * cos) + (_right * sin);
    }

    /// <summary>
    /// The inverse world inertia applied to <paramref name="world"/>: the vector taken into the chassis frame,
    /// scaled by the compiled inverse inertia's diagonal, and taken back.
    /// </summary>
    private Vec3 InverseInertiaTimes(Vec3 world)
    {
        var local = ToLocal(world);
        var inverse = _inverseInertia;
        return ToWorld(new Vec3(local.X * inverse.X, local.Y * inverse.Y, local.Z * inverse.Z));
    }

    /// <summary>
    /// The effective mass of a unit impulse along <paramref name="direction"/> at <paramref name="arm"/>:
    /// <c>1 / ((1 / m) + (r × u)·I_w⁻¹(r × u))</c>, the second term in the chassis frame.
    /// </summary>
    private float EffectiveMass(Vec3 arm, Vec3 direction)
    {
        var local = ToLocal(Vec3.Cross(arm, direction));
        var inverse = _inverseInertia;
        var angularTerm = (((local.X * local.X) * inverse.X) + ((local.Y * local.Y) * inverse.Y)) + ((local.Z * local.Z) * inverse.Z);
        return 1f / (_inverseMass + angularTerm);
    }

    /// <summary>Applies impulse <paramref name="impulse"/> at <paramref name="arm"/>: Δv = J / m, Δω = I_w⁻¹ (r × J).</summary>
    private void Apply(Vec3 impulse, Vec3 arm, ref Vec3 linear, ref Vec3 angular)
    {
        linear += impulse * _inverseMass;
        angular += InverseInertiaTimes(Vec3.Cross(arm, impulse));
    }
}
