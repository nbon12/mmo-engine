using FluentValidation;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Vehicles;

namespace MmoEngine.SimCore.Server;

/// <summary>
/// The server's FluentValidation adapter for <see cref="SimConfig"/> (FR-029,
/// specs/015-shared-simulation-core/contracts/config-rules.md#server). It applies the core's
/// <see cref="ConfigGuard.Check"/> and reports its errors unchanged, path for path and message for message,
/// in the guard's order, so there is one rule table. Given the optional <c>vehicles</c> section (016,
/// specs/016-vehicle-physics-selection/contracts/vehicle-config.md#where-the-guard-runs), it then reports
/// <see cref="VehicleConfigGuard.Check"/>'s errors unchanged too, at the configuration's own
/// <c>stepRateHz</c>, which VR07 reads.
/// </summary>
public sealed class SimConfigValidator : AbstractValidator<SimConfig>
{
    /// <summary>The adapter for a configuration without a <c>vehicles</c> section: 015's guard only.</summary>
    public SimConfigValidator()
        : this(vehicleConfig: null)
    {
    }

    /// <summary>
    /// The adapter for a configuration with the <c>vehicles</c> section <paramref name="vehicleConfig"/>, or
    /// without one when it is null: 015's guard's errors, then the vehicle guard's.
    /// </summary>
    public SimConfigValidator(VehicleConfig? vehicleConfig)
    {
        RuleFor(c => c).Custom((config, context) =>
        {
            foreach (var error in ConfigGuard.Check(config))
            {
                context.AddFailure(error.Path, error.Message);
            }

            if (vehicleConfig is null)
            {
                return;
            }

            foreach (var error in VehicleConfigGuard.Check(vehicleConfig, config.StepRateHz))
            {
                context.AddFailure(error.Path, error.Message);
            }
        });
    }

    /// <summary>The validator's failures as <see cref="ConfigError"/>s: <see cref="ConfigGuard.Check"/>'s list.</summary>
    public static IReadOnlyList<ConfigError> Errors(SimConfig config) => Errors(config, vehicleConfig: null);

    /// <summary>
    /// The validator's failures as <see cref="ConfigError"/>s: <see cref="ConfigGuard.Check"/>'s list, then, when
    /// <paramref name="vehicleConfig"/> is not null, <see cref="VehicleConfigGuard.Check"/>'s at
    /// <paramref name="config"/>'s <c>stepRateHz</c>. A configuration without vehicles passes null.
    /// </summary>
    public static IReadOnlyList<ConfigError> Errors(SimConfig config, VehicleConfig? vehicleConfig)
    {
        ArgumentNullException.ThrowIfNull(config);
        var result = new SimConfigValidator(vehicleConfig).Validate(config);
        var errors = new ConfigError[result.Errors.Count];
        for (var i = 0; i < errors.Length; i++)
        {
            errors[i] = new ConfigError(result.Errors[i].PropertyName, result.Errors[i].ErrorMessage);
        }

        return errors;
    }
}
