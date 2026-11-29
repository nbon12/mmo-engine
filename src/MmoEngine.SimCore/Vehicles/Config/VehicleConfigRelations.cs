using System.Collections.Generic;
using System.Globalization;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Math;

namespace MmoEngine.SimCore.Vehicles;

/// <summary>
/// The vehicle configuration's relations VR01 to VR07 (specs/016-vehicle-physics-selection/contracts/vehicle-config.md#relations),
/// checked by <see cref="VehicleConfigGuard.Check"/> after the shape and every field passed, in rule order,
/// each over its axles front before rear. Each error is reported on the first path the contract lists.
/// </summary>
public static class VehicleConfigRelations
{
    /// <summary>
    /// VR07's bound: the explicit spring's stability limit per corner, <c>ω·dt</c> below 2.
    /// </summary>
    public const float SuspensionOmegaDtLimit = 2f;

    /// <summary>
    /// VR07's value, <c>√(4k / m) · (1 / (stepRateHz · substeps))</c>, in float with the contract's
    /// parenthesisation: <c>SimMath.Sqrt((4f * k) / m) * (1f / (stepRateHz * substeps))</c>. The product of the
    /// rate and the substeps is taken in <see cref="long"/>, so an unvalidated rate cannot wrap it.
    /// </summary>
    public static float SuspensionOmegaDt(VehicleConfig config, int stepRateHz)
    {
        System.ArgumentNullException.ThrowIfNull(config);
        var substepsPerSecond = (long)stepRateHz * config.Substeps;
        return SimMath.Sqrt((4f * config.SuspensionStiffness) / config.MassKg) * (1f / substepsPerSecond);
    }

    /// <summary>
    /// Adds every relation error of <paramref name="config"/>, in VR01 to VR07 order, to
    /// <paramref name="errors"/>. The configuration's shape and every field must have passed.
    /// </summary>
    internal static void Check(VehicleConfig config, int stepRateHz, List<ConfigError> errors)
    {
        var wheels = config.Wheels!;
        var frontLeft = wheels[0]!.Attach!;
        var frontRight = wheels[1]!.Attach!;
        var rearLeft = wheels[2]!.Attach!;
        var rearRight = wheels[3]!.Attach!;

        // VR01: each axle's two wheels share z.
        if (frontRight.Z != frontLeft.Z)
        {
            errors.Add(new ConfigError(Attach(1, "z"), "must equal " + Attach(0, "z")));
        }

        if (rearRight.Z != rearLeft.Z)
        {
            errors.Add(new ConfigError(Attach(3, "z"), "must equal " + Attach(2, "z")));
        }

        // VR02: the front axle's z is greater than the rear's.
        if (!(frontLeft.Z > rearLeft.Z))
        {
            errors.Add(new ConfigError(Attach(2, "z"), "must be below " + Attach(0, "z")));
        }

        // VR03: each axle's left wheel has the lower x.
        if (!(frontLeft.X < frontRight.X))
        {
            errors.Add(new ConfigError(Attach(1, "x"), "must be above " + Attach(0, "x")));
        }

        if (!(rearLeft.X < rearRight.X))
        {
            errors.Add(new ConfigError(Attach(3, "x"), "must be above " + Attach(2, "x")));
        }

        // VR04: the travel is at most the rest length.
        if (!(config.SuspensionTravel <= config.SuspensionRestLength))
        {
            errors.Add(new ConfigError(Path("suspensionTravel"), "must be at most " + Path("suspensionRestLength")));
        }

        // VR05: the reverse top speed is at most the top speed.
        if (!(config.ReverseTopSpeed <= config.TopSpeed))
        {
            errors.Add(new ConfigError(Path("reverseTopSpeed"), "must be at most " + Path("topSpeed")));
        }

        // VR06: the centre of mass is inside the box, |offset| < chassisHalfExtents.y.
        if (!(System.MathF.Abs(config.ChassisOffsetY) < config.ChassisHalfExtents!.Y))
        {
            errors.Add(new ConfigError(Path("chassisOffsetY"), "must be inside " + Path("chassisHalfExtents.y")));
        }

        // VR07: the explicit spring's stability bound per corner.
        var omegaDt = SuspensionOmegaDt(config, stepRateHz);
        if (!(omegaDt < SuspensionOmegaDtLimit))
        {
            errors.Add(new ConfigError(
                Path("suspensionStiffness"),
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"with stepRateHz {stepRateHz} and substeps {config.Substeps} the suspension's ω·dt is {omegaDt:R}, which must be below 2")));
        }
    }

    private static string Path(string name) => VehicleConfigFields.SectionPath + "." + name;

    private static string Attach(int wheel, string axis) => VehicleConfigFields.WheelPath(wheel) + ".attach." + axis;
}
