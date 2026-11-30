using System.Collections.Immutable;
using System.Globalization;
using MmoEngine.SimCore.Config;

namespace MmoEngine.SimCore.Vehicles.Selection.Config;

/// <summary>
/// The selection's own thresholds (FR-036, specs/016-vehicle-physics-selection/contracts/selection-config.md):
/// the behavior tolerances of US1 scenarios 1 to 7, the divergence window and bounds, and the decision rule's
/// tie band, read from <c>simcore/vehicles/selection.json</c>. It is kept apart from the vehicle configuration
/// streams carry, so changing it changes no stream and no rules revision; the decision record fingerprints it
/// (<c>SelectionConfigFingerprint</c>). Every number is a <see cref="decimal"/>, read with
/// <see cref="System.Text.Json.Utf8JsonReader.GetDecimal"/>, so <c>tieBand</c> 0.1 is exactly one tenth (research
/// R25); the checks convert to <see cref="double"/> only where they compare with a measured value. A value
/// that exists has passed <c>SelectionConfigValidator.Check</c>.
/// </summary>
/// <remarks>
/// The record lives in the server library, under the selection's namespace, because the behavior checks
/// (<c>MmoEngine.SimCore.Vehicles.Server.Checks</c>) read their bounds from it and the server library cannot reference
/// the selection library, which references it (plan.md, the T071 decision). The validator and the fingerprint, with
/// FluentValidation, stay in <c>MmoEngine.SimCore.Vehicles.Selection</c>.
/// </remarks>
public sealed record SelectionConfig
{
    /// <summary>The file's members in the contract's order: <c>formatVersion</c>, then each group with its members.</summary>
    public static ImmutableArray<(string Group, ImmutableArray<string> Members)> Groups { get; } =
    [
        ("acceleration", ["durationSeconds", "minFractionOfTopSpeed", "maxOvershootFraction", "maxTiltDeg", "wheelContactAfterSeconds"]),
        ("braking", ["restSpeed", "maxDistanceFraction"]),
        ("turning", ["targetSpeed", "speedBand", "maxSeconds", "maxRadiusError"]),
        ("landing", ["settleSeconds", "lipAirborneWithinSteps"]),
        ("collision", ["withinSteps", "maxClosingSpeedFraction"]),
        ("divergence", ["windowSeconds", "maxPositionErrorMetres", "maxOrientationErrorDeg"]),
        ("decision", ["tieBand"]),
    ];

    /// <summary>The one top-level leaf, first in the file.</summary>
    public const string FormatVersionPath = "formatVersion";

    /// <summary><c>formatVersion</c>: 1.</summary>
    public required decimal FormatVersion { get; init; }

    /// <summary>US1 scenario 1's tolerances.</summary>
    public required AccelerationSettings Acceleration { get; init; }

    /// <summary>US1 scenario 2's tolerances.</summary>
    public required BrakingSettings Braking { get; init; }

    /// <summary>US1 scenario 3's tolerances.</summary>
    public required TurningSettings Turning { get; init; }

    /// <summary>US1 scenario 5's tolerances.</summary>
    public required LandingSettings Landing { get; init; }

    /// <summary>US1 scenario 6's tolerances.</summary>
    public required CollisionSettings Collision { get; init; }

    /// <summary>The divergence measurement's window and bounds (US5).</summary>
    public required DivergenceSettings Divergence { get; init; }

    /// <summary>The decision rule's tie band (FR-026).</summary>
    public required DecisionSettings Decision { get; init; }

    /// <summary>Every leaf's path and value, in the contract's order.</summary>
    public IEnumerable<(string Path, decimal Value)> Leaves()
    {
        yield return (FormatVersionPath, FormatVersion);
        yield return ("acceleration.durationSeconds", Acceleration.DurationSeconds);
        yield return ("acceleration.minFractionOfTopSpeed", Acceleration.MinFractionOfTopSpeed);
        yield return ("acceleration.maxOvershootFraction", Acceleration.MaxOvershootFraction);
        yield return ("acceleration.maxTiltDeg", Acceleration.MaxTiltDeg);
        yield return ("acceleration.wheelContactAfterSeconds", Acceleration.WheelContactAfterSeconds);
        yield return ("braking.restSpeed", Braking.RestSpeed);
        yield return ("braking.maxDistanceFraction", Braking.MaxDistanceFraction);
        yield return ("turning.targetSpeed", Turning.TargetSpeed);
        yield return ("turning.speedBand", Turning.SpeedBand);
        yield return ("turning.maxSeconds", Turning.MaxSeconds);
        yield return ("turning.maxRadiusError", Turning.MaxRadiusError);
        yield return ("landing.settleSeconds", Landing.SettleSeconds);
        yield return ("landing.lipAirborneWithinSteps", Landing.LipAirborneWithinSteps);
        yield return ("collision.withinSteps", Collision.WithinSteps);
        yield return ("collision.maxClosingSpeedFraction", Collision.MaxClosingSpeedFraction);
        yield return ("divergence.windowSeconds", Divergence.WindowSeconds);
        yield return ("divergence.maxPositionErrorMetres", Divergence.MaxPositionErrorMetres);
        yield return ("divergence.maxOrientationErrorDeg", Divergence.MaxOrientationErrorDeg);
        yield return ("decision.tieBand", Decision.TieBand);
    }

    /// <summary>
    /// <paramref name="value"/> in the invariant culture with no trailing zeros and no exponent, as messages
    /// and the canonical JSON write it: <c>10.0</c> is <c>10</c>, <c>0.950</c> is <c>0.95</c>.
    /// </summary>
    public static string Format(decimal value)
    {
        var text = value.ToString(CultureInfo.InvariantCulture);
        if (text.Contains('.', StringComparison.Ordinal))
        {
            text = text.TrimEnd('0').TrimEnd('.');
        }

        return text is "-0" ? "0" : text;
    }

    /// <summary>The configuration whose leaves are <paramref name="values"/>, by path; every leaf must be present.</summary>
    internal static SelectionConfig FromLeaves(IReadOnlyDictionary<string, decimal> values) => new()
    {
        FormatVersion = values[FormatVersionPath],
        Acceleration = new AccelerationSettings
        {
            DurationSeconds = values["acceleration.durationSeconds"],
            MinFractionOfTopSpeed = values["acceleration.minFractionOfTopSpeed"],
            MaxOvershootFraction = values["acceleration.maxOvershootFraction"],
            MaxTiltDeg = values["acceleration.maxTiltDeg"],
            WheelContactAfterSeconds = values["acceleration.wheelContactAfterSeconds"],
        },
        Braking = new BrakingSettings
        {
            RestSpeed = values["braking.restSpeed"],
            MaxDistanceFraction = values["braking.maxDistanceFraction"],
        },
        Turning = new TurningSettings
        {
            TargetSpeed = values["turning.targetSpeed"],
            SpeedBand = values["turning.speedBand"],
            MaxSeconds = values["turning.maxSeconds"],
            MaxRadiusError = values["turning.maxRadiusError"],
        },
        Landing = new LandingSettings
        {
            SettleSeconds = values["landing.settleSeconds"],
            LipAirborneWithinSteps = values["landing.lipAirborneWithinSteps"],
        },
        Collision = new CollisionSettings
        {
            WithinSteps = values["collision.withinSteps"],
            MaxClosingSpeedFraction = values["collision.maxClosingSpeedFraction"],
        },
        Divergence = new DivergenceSettings
        {
            WindowSeconds = values["divergence.windowSeconds"],
            MaxPositionErrorMetres = values["divergence.maxPositionErrorMetres"],
            MaxOrientationErrorDeg = values["divergence.maxOrientationErrorDeg"],
        },
        Decision = new DecisionSettings { TieBand = values["decision.tieBand"] },
    };
}

/// <summary>
/// The outcome of checking a selection configuration: the configuration when there is no error, or no
/// configuration and at least one <c>&lt;path&gt;: &lt;message&gt;</c> error.
/// </summary>
public sealed record SelectionConfigLoad(SelectionConfig? Config, IReadOnlyList<ConfigError> Errors);

/// <summary><c>acceleration</c>: US1 scenario 1 (accelerate to top speed on the flat lane).</summary>
public sealed record AccelerationSettings
{
    /// <summary>How long the acceleration runs, s.</summary>
    public required decimal DurationSeconds { get; init; }

    /// <summary>The speed reached, as a fraction of the configured top speed, at least.</summary>
    public required decimal MinFractionOfTopSpeed { get; init; }

    /// <summary>The overshoot above top speed, as a fraction of it, at most.</summary>
    public required decimal MaxOvershootFraction { get; init; }

    /// <summary>The largest angle between the chassis up axis and world up, degrees.</summary>
    public required decimal MaxTiltDeg { get; init; }

    /// <summary>After this time, s, all four wheels are in contact at every step.</summary>
    public required decimal WheelContactAfterSeconds { get; init; }
}

/// <summary><c>braking</c>: US1 scenario 2 (brake from top speed to rest).</summary>
public sealed record BrakingSettings
{
    /// <summary>The speed counted as rest, m/s.</summary>
    public required decimal RestSpeed { get; init; }

    /// <summary>The stopping distance, as a fraction of the ideal v² / (2b), at most.</summary>
    public required decimal MaxDistanceFraction { get; init; }
}

/// <summary><c>turning</c>: US1 scenario 3 (the turning circle).</summary>
public sealed record TurningSettings
{
    /// <summary>The speed the circle is driven at, m/s.</summary>
    public required decimal TargetSpeed { get; init; }

    /// <summary>How far the speed may stray from the target speed during the turn, m/s.</summary>
    public required decimal SpeedBand { get; init; }

    /// <summary>The time the 360 degrees of heading change must complete within, s.</summary>
    public required decimal MaxSeconds { get; init; }

    /// <summary>The radius error, as a fraction of the ideal radius (wheelbase over the tangent of the steering limit), at most.</summary>
    public required decimal MaxRadiusError { get; init; }
}

/// <summary><c>landing</c>: US1 scenario 5 (the ramp jump).</summary>
public sealed record LandingSettings
{
    /// <summary>Within this time of landing, s, the vehicle is upright with all four wheels in contact.</summary>
    public required decimal SettleSeconds { get; init; }

    /// <summary>
    /// Within this many steps (an integer) of the step at which the chassis centre crosses the lip, the run of
    /// steps with no wheel in contact starts.
    /// </summary>
    public required decimal LipAirborneWithinSteps { get; init; }
}

/// <summary><c>collision</c>: US1 scenario 6 (vehicle against vehicle).</summary>
public sealed record CollisionSettings
{
    /// <summary>Within this many steps (an integer) of the contact event, the closing speed has fallen.</summary>
    public required decimal WithinSteps { get; init; }

    /// <summary>The closing speed left, as a fraction of the closing speed the step before the event, at most.</summary>
    public required decimal MaxClosingSpeedFraction { get; init; }
}

/// <summary><c>divergence</c>: the windowed divergence measurement (US5).</summary>
public sealed record DivergenceSettings
{
    /// <summary>The reconciliation window, s.</summary>
    public required decimal WindowSeconds { get; init; }

    /// <summary>The largest position error within a window, m.</summary>
    public required decimal MaxPositionErrorMetres { get; init; }

    /// <summary>The largest orientation error within a window, degrees.</summary>
    public required decimal MaxOrientationErrorDeg { get; init; }
}

/// <summary><c>decision</c>: the decision rule (FR-026).</summary>
public sealed record DecisionSettings
{
    /// <summary>The tie band: a cost x ties with the lowest cost L when x ≤ (1 + tieBand) × L.</summary>
    public required decimal TieBand { get; init; }
}
