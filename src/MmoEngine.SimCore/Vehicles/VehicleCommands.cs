using System;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Math;

namespace MmoEngine.SimCore.Vehicles;

/// <summary>
/// The command mapping of FR-008 (specs/016-vehicle-physics-selection/data-model.md#vehicle-commands): what
/// the buttons of 015's input command, already validated by 015's rules, do to a vehicle. Only
/// <see cref="Buttons.Forward"/>, <see cref="Buttons.Back"/>, <see cref="Buttons.Left"/> and
/// <see cref="Buttons.Right"/> are read; every other bit has no effect on a vehicle. The wheel model calls
/// <see cref="Map"/> once per substep with the chassis forward speed, and <see cref="SteerToward"/> once per
/// substep for the front wheels. Every operation is in float with the parenthesisation written here.
/// </summary>
public static class VehicleCommands
{
    /// <summary>
    /// One substep's control for <paramref name="buttons"/> at <paramref name="forwardSpeed"/> (the chassis
    /// velocity along its forward axis, m/s), by the data model's table:
    /// <list type="bullet">
    /// <item><description><c>Back</c> held (with or without <c>Forward</c>): while the forward speed is above
    /// <c>reverseEngageSpeed</c>, or whenever <c>Forward</c> is also held (Back wins), the brake, with no drive;
    /// otherwise reverse drive, <c>−reverseDriveForce</c> while the backward speed (<c>−forwardSpeed</c>) is
    /// below <c>reverseTopSpeed</c>, and none once it reaches it.</description></item>
    /// <item><description><c>Forward</c> alone: throttle, <c>driveForce</c> cut back linearly over the last
    /// <c>driveCutbackFraction</c> of <c>topSpeed</c>: <c>driveForce * Clamp((topSpeed − forwardSpeed) /
    /// (driveCutbackFraction * topSpeed), 0, 1)</c>, so the full force up to that band (and while rolling
    /// back), none at or above top speed.</description></item>
    /// <item><description><c>Left</c> alone: steering target −<c>MaxSteerAngle</c>; <c>Right</c> alone:
    /// +<c>MaxSteerAngle</c>; both or neither: 0.</description></item>
    /// </list>
    /// </summary>
    public static VehicleControl Map(Buttons buttons, float forwardSpeed, CompiledVehicleConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var forward = (buttons & Buttons.Forward) != 0;
        var back = (buttons & Buttons.Back) != 0;

        var driveForce = 0f;
        var brake = false;
        if (back)
        {
            if (forward || forwardSpeed > config.ReverseEngageSpeed)
            {
                brake = true;
            }
            else if (-forwardSpeed < config.ReverseTopSpeed)
            {
                driveForce = -config.ReverseDriveForce;
            }
        }
        else if (forward)
        {
            var band = config.DriveCutbackFraction * config.TopSpeed;
            var throttle = SimMath.Clamp((config.TopSpeed - forwardSpeed) / band, 0f, 1f);
            driveForce = config.DriveForce * throttle;
        }

        return new VehicleControl(driveForce, brake, SteeringTarget(buttons, config));
    }

    /// <summary>
    /// <paramref name="angle"/> moved one substep toward <paramref name="target"/>: by
    /// <c>SteerRatePerSubstep</c> when it is farther than that, onto the target otherwise, so it never passes
    /// the target; the result is kept within ±<c>MaxSteerAngle</c>.
    /// </summary>
    public static float SteerToward(float angle, float target, CompiledVehicleConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var rate = config.SteerRatePerSubstep;
        var difference = target - angle;
        float next;
        if (difference > rate)
        {
            next = angle + rate;
        }
        else if (difference < -rate)
        {
            next = angle - rate;
        }
        else
        {
            next = target;
        }

        var max = config.MaxSteerAngle;
        return SimMath.Clamp(next, -max, max);
    }

    /// <summary>−<c>MaxSteerAngle</c> for <c>Left</c> alone, +<c>MaxSteerAngle</c> for <c>Right</c> alone, and +0 for both or neither.</summary>
    private static float SteeringTarget(Buttons buttons, CompiledVehicleConfig config)
    {
        var left = (buttons & Buttons.Left) != 0;
        var right = (buttons & Buttons.Right) != 0;
        if (left == right)
        {
            return 0f;
        }

        return right ? config.MaxSteerAngle : -config.MaxSteerAngle;
    }
}

/// <summary>
/// One substep's control of a vehicle, from <see cref="VehicleCommands.Map"/>: the drive force along the chassis
/// forward axis, whether the brake is applied, and the front wheels' steering target.
/// </summary>
/// <param name="DriveForce">Newtons along the chassis forward axis: positive forward, negative in reverse, 0 while braking or coasting.</param>
/// <param name="Brake">True when the brake is applied; the drive force is then 0.</param>
/// <param name="SteeringTarget">The front wheels' target angle in radians, positive to the right (+X), within ±<c>MaxSteerAngle</c>.</param>
public readonly record struct VehicleControl(float DriveForce, bool Brake, float SteeringTarget);
