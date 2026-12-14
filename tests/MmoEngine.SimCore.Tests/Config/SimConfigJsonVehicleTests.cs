using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles;

namespace MmoEngine.SimCore.Tests.Config;

/// <summary>
/// The server's half of the vehicle configuration (FR-005, specs/016-vehicle-physics-selection/contracts/vehicle-config.md#shape
/// and #where-the-guard-runs): <c>SimConfigJson</c> binds the optional <c>vehicles</c> section and refuses
/// an omitted leaf of it with <c>&lt;path&gt;: is required</c>, as it does 015's leaves since PR #73; the
/// guard's shape rule refuses any wheel count but 4; and <c>SimConfigValidator</c> reports 015's errors, then
/// the vehicle guard's, unchanged. Every row starts from the committed
/// <c>simcore/vehicles/config/default.json</c>, opened read-only through <see cref="RepoPaths"/>.
/// </summary>
public sealed class SimConfigJsonVehicleTests
{
    private const string WheelCountMessage = "must have exactly 4 entries";

    /// <summary>Every leaf of the <c>vehicles</c> section: the 26 vehicle fields and each wheel's three attach coordinates.</summary>
    public static TheoryData<string> VehicleLeaves =>
    [
        "vehicles.maxVehicles",
        "vehicles.gravity",
        "vehicles.massKg",
        "vehicles.chassisHalfExtents.x",
        "vehicles.chassisHalfExtents.y",
        "vehicles.chassisHalfExtents.z",
        "vehicles.chassisOffsetY",
        "vehicles.chassisFriction",
        "vehicles.wheelRadius",
        "vehicles.suspensionRestLength",
        "vehicles.suspensionTravel",
        "vehicles.suspensionStiffness",
        "vehicles.suspensionDamping",
        "vehicles.tireGrip",
        "vehicles.tireSolverIterations",
        "vehicles.driveForce",
        "vehicles.topSpeed",
        "vehicles.driveCutbackFraction",
        "vehicles.reverseDriveForce",
        "vehicles.reverseTopSpeed",
        "vehicles.reverseEngageSpeed",
        "vehicles.brakeDeceleration",
        "vehicles.maxSteerAngleDeg",
        "vehicles.steerRateDegPerSecond",
        "vehicles.substeps",
        "vehicles.contactTolerance",
        "vehicles.wheels[0].attach.x",
        "vehicles.wheels[0].attach.y",
        "vehicles.wheels[0].attach.z",
        "vehicles.wheels[1].attach.x",
        "vehicles.wheels[1].attach.y",
        "vehicles.wheels[1].attach.z",
        "vehicles.wheels[2].attach.x",
        "vehicles.wheels[2].attach.y",
        "vehicles.wheels[2].attach.z",
        "vehicles.wheels[3].attach.x",
        "vehicles.wheels[3].attach.y",
        "vehicles.wheels[3].attach.z",
    ];

    public static TheoryData<string> WheelCountCases => ["no-wheels", "three-wheels", "five-wheels", "wheels-absent", "wheels-null"];

    public static TheoryData<string> ValidatorCases =>
    [
        "both-valid",
        "015-field-then-vehicle-field",
        "015-relation-then-vehicle-relation",
        "015-shape-then-vehicle-field",
        "015-only",
        "vehicle-only",
        "015-step-rate-reaches-vr07",
    ];

    /// <summary>
    /// A leaf of the <c>vehicles</c> section left out of the JSON is refused, not bound as 0 (the shape
    /// rules, "every leaf present"). Given <c>simcore/vehicles/config/default.json</c> with one vehicle leaf
    /// removed, When it is bound, Then there is no configuration, no vehicle configuration, and exactly one
    /// error, <c>&lt;path&gt;: is required</c>, its path prefixed with <c>vehicles.</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(VehicleLeaves))]
    public void EveryOmittedLeafIsRequired(string path)
    {
        var load = SimConfigJson.Parse(VehicleDefaultWith(root => RemoveAt(root, path)));

        Assert.Null(load.Config);
        Assert.Null(load.VehicleConfig);
        var error = Assert.Single(load.Errors);
        Assert.Equal($"{path}: is required", error.ToString());
    }

    /// <summary>
    /// The shape rule <c>vehicles.wheels</c> exactly 4 entries. Given the committed file with no wheels,
    /// three, five, the member left out or <c>null</c>, When it is bound, Then it binds with no error (the
    /// list is not a leaf, and an absent or null list binds as null), and When it is validated, Then the
    /// guard and the server's adapter each give exactly <c>vehicles.wheels: must have exactly 4 entries</c>,
    /// a null list counting as one with no entries, as in 015.
    /// </summary>
    [Theory]
    [MemberData(nameof(WheelCountCases))]
    public void WheelsMustHaveExactlyFourEntries(string caseName)
    {
        Action<JsonObject> edit = caseName switch
        {
            "no-wheels" => static vehicles => vehicles["wheels"] = new JsonArray(),
            "three-wheels" => static vehicles => vehicles["wheels"]!.AsArray().RemoveAt(3),
            "five-wheels" => static vehicles => vehicles["wheels"]!.AsArray().Add(vehicles["wheels"]![0]!.DeepClone()),
            "wheels-absent" => static vehicles => Assert.True(vehicles.Remove("wheels"), "the committed vehicles section has no wheels"),
            "wheels-null" => static vehicles => vehicles["wheels"] = null,
            _ => throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown case."),
        };

        var load = SimConfigJson.Parse(VehicleDefaultWith(root => edit(root["vehicles"]!.AsObject())));

        Assert.Empty(load.Errors);
        var config = Assert.IsType<SimConfig>(load.Config);
        var vehicles = Assert.IsType<VehicleConfig>(load.VehicleConfig);
        ConfigError[] expected = [new("vehicles.wheels", WheelCountMessage)];
        Assert.Equal(expected, VehicleConfigGuard.Check(vehicles, config.StepRateHz));
        Assert.Equal(expected, SimConfigValidator.Errors(config, vehicles));
    }

    /// <summary>
    /// <c>SimConfigValidator</c> reports 015's errors, then the vehicle guard's (contracts/vehicle-config.md#where-the-guard-runs).
    /// Given the committed file bound, When one row's edits break 015's sections, the vehicle section, both
    /// or neither, Then <c>SimConfigValidator.Errors(config, vehicleConfig)</c> is exactly the row's list:
    /// <c>ConfigGuard.Check(config)</c> followed by <c>VehicleConfigGuard.Check(vehicleConfig, config.StepRateHz)</c>,
    /// path for path and message for message, so VR07 reads the configuration's own <c>stepRateHz</c>. 015's
    /// one-argument form, <c>SimConfigValidator.Errors(config)</c>, still reports only 015's guard.
    /// </summary>
    [Theory]
    [MemberData(nameof(ValidatorCases))]
    public void ValidatorReports015ErrorsThenTheVehicleGuardsErrors(string caseName)
    {
        var load = SimConfigJson.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "config", "default.json"));
        Assert.Empty(load.Errors);
        var config = Assert.IsType<SimConfig>(load.Config);
        var vehicles = Assert.IsType<VehicleConfig>(load.VehicleConfig);

        ConfigError[] expected;
        switch (caseName)
        {
            case "both-valid":
                expected = [];
                break;

            case "015-field-then-vehicle-field":
                config.Movement!.Gravity = float.NaN;
                SetVehicleLeaf(vehicles, "vehicles.massKg", 0f);
                expected =
                [
                    new("movement.gravity", "must be finite"),
                    new("vehicles.massKg", "must be between 1 and 100000"),
                ];
                break;

            case "015-relation-then-vehicle-relation":
                config.Movement!.RunSpeed = 3f;
                SetVehicleLeaf(vehicles, "vehicles.reverseTopSpeed", 25f);
                expected =
                [
                    new("movement.runSpeed", "must be at least movement.walkSpeed"),
                    new("vehicles.reverseTopSpeed", "must be at most vehicles.topSpeed"),
                ];
                break;

            case "015-shape-then-vehicle-field":
                config.Weapons = [];
                SetVehicleLeaf(vehicles, "vehicles.wheelRadius", 0f);
                expected =
                [
                    new("weapons", "must have between 1 and 8 entries"),
                    new("vehicles.wheelRadius", "must be between 0.05 and 3"),
                ];
                break;

            case "015-only":
                config.StepRateHz = 61;
                expected = [new("stepRateHz", "must be between 20 and 60")];
                break;

            case "vehicle-only":
                SetVehicleLeaf(vehicles, "vehicles.chassisOffsetY", 0.75f);
                expected = [new("vehicles.chassisOffsetY", "must be inside vehicles.chassisHalfExtents.y")];
                break;

            // ω·dt = √(4 · 10⁶ / 2000) · (1 / 20) ≈ 2.24 at 20 Hz, but ≈ 1.49 at the file's 30 Hz. The value is
            // computed in float with the contract's parenthesisation.
            case "015-step-rate-reaches-vr07":
                SetVehicleLeaf(vehicles, "vehicles.suspensionStiffness", 1_000_000f);
                Assert.Empty(SimConfigValidator.Errors(config, vehicles));
                config.StepRateHz = 20;
                var omegaDt = System.MathF.Sqrt((4f * 1_000_000f) / 2000f) * (1f / (20 * 1));
                expected =
                [
                    new(
                        "vehicles.suspensionStiffness",
                        string.Create(CultureInfo.InvariantCulture, $"with stepRateHz 20 and substeps 1 the suspension's ω·dt is {omegaDt:R}, which must be below 2")),
                ];
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown case.");
        }

        var errors = SimConfigValidator.Errors(config, vehicles);
        Assert.Equal(expected, errors);
        Assert.Equal(ConfigGuard.Check(config).Concat(VehicleConfigGuard.Check(vehicles, config.StepRateHz)), errors);
        Assert.Equal(ConfigGuard.Check(config), SimConfigValidator.Errors(config));
    }

    /// <summary>
    /// Rows <c>(case, the error's path)</c> of <see cref="AVehiclesSectionThatDoesNotBindIsNamedInTheSection"/>: a field the
    /// section does not have, and a leaf of the wrong JSON type, one at the section's top and one in a wheel.
    /// </summary>
    public static TheoryData<string, string> UnboundVehicleSections => new()
    {
        { "unknown-field", "vehicles.noSuchField" },
        { "string-top-speed", "vehicles.topSpeed" },
        { "string-wheel-attach", "vehicles.wheels[1].attach.y" },
    };

    /// <summary>
    /// contracts/vehicle-config.md (the <c>vehicles</c> section binds as 015's sections do, its error paths under the
    /// section): Given the committed file with the row's edit to its <c>vehicles</c> section, When it is bound, Then it
    /// does not bind: no configuration, and exactly one error whose path is the row's, under <c>vehicles</c>, and whose
    /// message starts <c>has an invalid value or is not a known field (</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(UnboundVehicleSections))]
    public void AVehiclesSectionThatDoesNotBindIsNamedInTheSection(string caseName, string path)
    {
        Action<JsonObject> edit = caseName switch
        {
            "unknown-field" => static vehicles => vehicles["noSuchField"] = 1,
            "string-top-speed" => static vehicles => vehicles["topSpeed"] = "fast",
            "string-wheel-attach" => static vehicles => vehicles["wheels"]![1]!["attach"]!["y"] = "low",
            _ => throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown case."),
        };

        var load = SimConfigJson.Parse(VehicleDefaultWith(root => edit(root["vehicles"]!.AsObject())));

        Assert.Null(load.Config);
        Assert.Null(load.VehicleConfig);
        var error = Assert.Single(load.Errors);
        Assert.Equal(path, error.Path);
        Assert.StartsWith("has an invalid value or is not a known field (", error.Message, StringComparison.Ordinal);
    }

    /// <summary><c>simcore/vehicles/config/default.json</c>, read-only, with <paramref name="edit"/> applied to its JSON.</summary>
    private static string VehicleDefaultWith(Action<JsonObject> edit)
    {
        var root = JsonNode.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "config", "default.json"))!.AsObject();
        edit(root);
        return root.ToJsonString();
    }

    /// <summary>Removes the leaf at a camelCase path such as <c>vehicles.wheels[2].attach.y</c>, which must exist.</summary>
    private static void RemoveAt(JsonObject root, string path)
    {
        JsonNode node = root;
        var parts = path.Split('.');
        for (var p = 0; p < parts.Length; p++)
        {
            var part = parts[p];
            var bracket = part.IndexOf('[', StringComparison.Ordinal);
            var name = bracket < 0 ? part : part[..bracket];
            if (p == parts.Length - 1 && bracket < 0)
            {
                Assert.True(node.AsObject().Remove(name), $"simcore/vehicles/config/default.json has no '{path}'");
                return;
            }

            node = node[name]!;
            if (bracket >= 0)
            {
                var index = int.Parse(part[(bracket + 1)..^1], CultureInfo.InvariantCulture);
                node = node[index]!;
            }
        }

        throw new ArgumentException($"'{path}' does not end at a field", nameof(path));
    }

    /// <summary>
    /// Writes <paramref name="value"/> into the vehicle leaf at <paramref name="path"/> (<c>vehicles.</c> then a
    /// camelCase path) through the PascalCase public properties of <see cref="VehicleConfig"/> and its parts.
    /// </summary>
    private static void SetVehicleLeaf(VehicleConfig vehicles, string path, object value)
    {
        const string prefix = "vehicles.";
        Assert.StartsWith(prefix, path, StringComparison.Ordinal);
        object target = vehicles;
        var segments = path[prefix.Length..].Split('.');
        for (var s = 0; s < segments.Length; s++)
        {
            var bracket = segments[s].IndexOf('[', StringComparison.Ordinal);
            var name = bracket < 0 ? segments[s] : segments[s][..bracket];
            var property = target.GetType().GetProperty(char.ToUpperInvariant(name[0]) + name[1..], BindingFlags.Public | BindingFlags.Instance)
                ?? throw new InvalidOperationException($"{path}: {target.GetType().Name} has no public property for {name}.");
            if (s == segments.Length - 1 && bracket < 0)
            {
                property.SetValue(target, value);
                return;
            }

            var next = property.GetValue(target) ?? throw new InvalidOperationException($"{path}: {segments[s]} is null.");
            if (bracket >= 0)
            {
                var index = int.Parse(segments[s][(bracket + 1)..^1], CultureInfo.InvariantCulture);
                next = ((IList)next)[index] ?? throw new InvalidOperationException($"{path}: {segments[s]} is null.");
            }

            target = next;
        }

        throw new InvalidOperationException($"{path} names no leaf property.");
    }
}
