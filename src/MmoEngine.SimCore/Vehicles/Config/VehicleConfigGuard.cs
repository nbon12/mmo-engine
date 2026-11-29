using System;
using System.Collections.Generic;
using System.Globalization;
using MmoEngine.SimCore.Config;

namespace MmoEngine.SimCore.Vehicles;

/// <summary>
/// The check every build runs on a <see cref="VehicleConfig"/> before any step (FR-005,
/// specs/016-vehicle-physics-selection/contracts/vehicle-config.md#where-the-guard-runs), as 015's
/// <see cref="ConfigGuard"/> is for <see cref="SimConfig"/>. The server's adapter (<c>SimConfigValidator</c>)
/// reports 015's errors and then this guard's unchanged, so there is one rule table.
/// </summary>
public static class VehicleConfigGuard
{
    private const string Required = "is required";
    private const string FourEntries = "must have exactly 4 entries";
    private const string MustBeFinite = "must be finite";

    /// <summary>
    /// Every error of <paramref name="config"/> at <paramref name="stepRateHz"/> (015's general section's
    /// <c>stepRateHz</c>, which VR07 reads), in the contract's fixed order, each keyed by its camelCase JSON
    /// path. Empty when the configuration is valid. It never throws for a value.
    /// <list type="number">
    /// <item><description>Shape, with 015's messages: <c>vehicles.chassisHalfExtents</c> present; the wheel list
    /// exactly 4 entries, a null list counting as none; each wheel present, in index order; then each present
    /// wheel's <c>attach</c>, in index order. Any shape error ends the check, so the list then holds only shape
    /// errors.</description></item>
    /// <item><description>Fields, every row of <see cref="VehicleConfigFields.All"/>, in ascending field ID. A
    /// float that is not finite reports only <c>must be finite</c>.</description></item>
    /// <item><description>Relations VR01 to VR07 (<see cref="VehicleConfigRelations"/>), only when the shape and
    /// every field passed.</description></item>
    /// </list>
    /// </summary>
    public static IReadOnlyList<ConfigError> Check(VehicleConfig config, int stepRateHz)
    {
        ArgumentNullException.ThrowIfNull(config);

        var errors = new List<ConfigError>();
        CheckShape(config, errors);
        if (errors.Count != 0)
        {
            return errors.AsReadOnly();
        }

        CheckFields(config, errors);
        if (errors.Count != 0)
        {
            return errors.AsReadOnly();
        }

        VehicleConfigRelations.Check(config, stepRateHz, errors);
        return errors.AsReadOnly();
    }

    /// <summary>
    /// The shape errors alone, step 1 of <see cref="Check"/>: empty when the half-extents, exactly four wheels
    /// and their attachment points are present, so every field can be read.
    /// </summary>
    internal static IReadOnlyList<ConfigError> ShapeErrors(VehicleConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var errors = new List<ConfigError>();
        CheckShape(config, errors);
        return errors.AsReadOnly();
    }

    /// <summary>The shape rules of contracts/vehicle-config.md#shape, in the section's order.</summary>
    private static void CheckShape(VehicleConfig config, List<ConfigError> errors)
    {
        if (config.ChassisHalfExtents is null)
        {
            errors.Add(new ConfigError(VehicleConfigFields.SectionPath + ".chassisHalfExtents", Required));
        }

        var wheels = config.Wheels;
        if ((wheels?.Count ?? 0) != VehicleConfigFields.WheelCount)
        {
            errors.Add(new ConfigError(VehicleConfigFields.SectionPath + ".wheels", FourEntries));
        }

        if (wheels is null)
        {
            return;
        }

        for (var i = 0; i < wheels.Count; i++)
        {
            if (wheels[i] is null)
            {
                errors.Add(new ConfigError(VehicleConfigFields.WheelPath(i), Required));
            }
        }

        for (var i = 0; i < wheels.Count; i++)
        {
            if (wheels[i] is { Attach: null })
            {
                errors.Add(new ConfigError(VehicleConfigFields.WheelPath(i) + ".attach", Required));
            }
        }
    }

    /// <summary>Every field, in ascending field ID, against its kind's checks.</summary>
    private static void CheckFields(VehicleConfig config, List<ConfigError> errors)
    {
        foreach (var field in VehicleConfigFields.All)
        {
            var bits = field.GetBits(config);
            var message = field.Kind switch
            {
                ConfigFieldKind.Int => IntMessage(bits, field),
                ConfigFieldKind.Float => FloatMessage(bits, field),
                _ => throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"Field {field.Path} has an unknown kind {field.Kind}.")),
            };
            if (message is not null)
            {
                errors.Add(new ConfigError(field.Path, message));
            }
        }
    }

    /// <summary>Null when min ≤ v ≤ max; otherwise <c>must be between {min} and {max}</c>.</summary>
    private static string? IntMessage(uint bits, VehicleConfigField field)
    {
        var value = unchecked((int)bits);
        return value >= unchecked((int)field.MinBits) && value <= unchecked((int)field.MaxBits) ? null : field.RangeMessage;
    }

    /// <summary>
    /// <c>must be finite</c> for a NaN or an infinity, and only that; otherwise null when min ≤ v ≤ max, and
    /// <c>must be between {min} and {max}</c> when not.
    /// </summary>
    private static string? FloatMessage(uint bits, VehicleConfigField field)
    {
        var value = BitConverter.UInt32BitsToSingle(bits);
        if (!float.IsFinite(value))
        {
            return MustBeFinite;
        }

        var inRange = value >= BitConverter.UInt32BitsToSingle(field.MinBits) && value <= BitConverter.UInt32BitsToSingle(field.MaxBits);
        return inRange ? null : field.RangeMessage;
    }
}
