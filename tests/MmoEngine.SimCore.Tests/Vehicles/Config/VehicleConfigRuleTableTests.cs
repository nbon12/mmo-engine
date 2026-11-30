using System.Buffers.Binary;
using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles;

namespace MmoEngine.SimCore.Tests.Vehicles.Config;

/// <summary>
/// The vehicle configuration's one rule table (FR-005, specs/016-vehicle-physics-selection/contracts/vehicle-config.md):
/// every field accepts its inclusive bounds and refuses one float step (or one integer) outside them, a
/// float that is not finite is refused, every relation VR01 to VR07 refuses at its boundary, errors come
/// in shape, then rule-table, then relation order, the placeholders pass, the vehicle config block holds
/// every field in ascending field ID, and a configuration without a <c>vehicles</c> section is valid and
/// means no vehicles.
/// </summary>
/// <remarks>
/// <see cref="ContractRows"/> is this test's own transcription of the contract's two tables (sections 8
/// and 9), and <see cref="PlaceholderJson"/> its transcription of the contract's <c>vehicles</c> shape, read
/// with plain System.Text.Json rather than the server's binder, so the core's table is compared with a
/// second, separate reading of the contract. Values are written into a <see cref="VehicleConfig"/> by
/// path through reflection, independently of the rule table's setters. Every guard row is also asserted
/// through the server's adapter, <c>SimConfigValidator.Errors(config, vehicleConfig)</c>, which reports
/// 015's errors and then the vehicle guard's unchanged, so there is one table.
/// </remarks>
public sealed partial class VehicleConfigRuleTableTests
{
    /// <summary>015's placeholder step rate, the rate every row runs at unless it names another.</summary>
    internal const int DefaultStepRateHz = 30;

    private const string Min = "min";
    private const string Max = "max";
    private const string BelowMin = "below-min";
    private const string AboveMax = "above-max";
    private const string NaN = "nan";
    private const string PositiveInfinity = "positive-infinity";
    private const string NegativeInfinity = "negative-infinity";
    private const string MustBeFinite = "must be finite";

    /// <summary>
    /// The contract's <c>vehicles</c> section with every placeholder (contracts/vehicle-config.md#shape),
    /// transcribed verbatim: wheels front left, front right, rear left, rear right.
    /// </summary>
    private const string PlaceholderJson = """
        {
          "maxVehicles": 64,
          "gravity": 9.81,
          "massKg": 2000,
          "chassisHalfExtents": { "x": 1.0, "y": 0.75, "z": 2.25 },
          "chassisOffsetY": 0.25,
          "chassisFriction": 0.5,
          "wheels": [
            { "attach": { "x": -0.85, "y": -0.26, "z": 1.4 } },
            { "attach": { "x": 0.85, "y": -0.26, "z": 1.4 } },
            { "attach": { "x": -0.85, "y": -0.26, "z": -1.4 } },
            { "attach": { "x": 0.85, "y": -0.26, "z": -1.4 } }
          ],
          "wheelRadius": 0.35,
          "suspensionRestLength": 0.35,
          "suspensionTravel": 0.35,
          "suspensionStiffness": 45000,
          "suspensionDamping": 3800,
          "tireGrip": 1.2,
          "tireSolverIterations": 4,
          "driveForce": 8000,
          "topSpeed": 20,
          "driveCutbackFraction": 0.1,
          "reverseDriveForce": 4000,
          "reverseTopSpeed": 5,
          "reverseEngageSpeed": 0.1,
          "brakeDeceleration": 8,
          "maxSteerAngleDeg": 35,
          "steerRateDegPerSecond": 90,
          "substeps": 1,
          "contactTolerance": 0.03
        }
        """;

    /// <summary>
    /// The contract's rule table, the 38 rows in ascending field ID: path, kind, minimum and maximum as
    /// the contract prints them (a negative bound with an ASCII minus, as 015's messages print it), field
    /// ID and placeholder (contracts/vehicle-config.md#rule-table and #field-ids). That is 26 + 12 = 38
    /// fields.
    /// </summary>
    private static readonly ContractRow[] ContractRows =
    [
        new("vehicles.maxVehicles", "Int", "1", "256", 0x8001, "64"),
        new("vehicles.gravity", "Float", "0.1", "50", 0x8002, "9.81"),
        new("vehicles.massKg", "Float", "1", "100000", 0x8003, "2000"),
        new("vehicles.chassisHalfExtents.x", "Float", "0.1", "10", 0x8004, "1.0"),
        new("vehicles.chassisHalfExtents.y", "Float", "0.1", "10", 0x8005, "0.75"),
        new("vehicles.chassisHalfExtents.z", "Float", "0.1", "20", 0x8006, "2.25"),
        new("vehicles.chassisOffsetY", "Float", "-5", "5", 0x8007, "0.25"),
        new("vehicles.chassisFriction", "Float", "0", "2", 0x8008, "0.5"),
        new("vehicles.wheelRadius", "Float", "0.05", "3", 0x8009, "0.35"),
        new("vehicles.suspensionRestLength", "Float", "0.01", "3", 0x800A, "0.35"),
        new("vehicles.suspensionTravel", "Float", "0.01", "3", 0x800B, "0.35"),
        new("vehicles.suspensionStiffness", "Float", "1", "10000000", 0x800C, "45000"),
        new("vehicles.suspensionDamping", "Float", "0", "1000000", 0x800D, "3800"),
        new("vehicles.tireGrip", "Float", "0.05", "5", 0x800E, "1.2"),
        new("vehicles.tireSolverIterations", "Int", "1", "16", 0x800F, "4"),
        new("vehicles.driveForce", "Float", "0", "10000000", 0x8010, "8000"),
        new("vehicles.topSpeed", "Float", "0.5", "150", 0x8011, "20"),
        new("vehicles.driveCutbackFraction", "Float", "0.001", "1", 0x8012, "0.1"),
        new("vehicles.reverseDriveForce", "Float", "0", "10000000", 0x8013, "4000"),
        new("vehicles.reverseTopSpeed", "Float", "0.1", "150", 0x8014, "5"),
        new("vehicles.reverseEngageSpeed", "Float", "0", "5", 0x8015, "0.1"),
        new("vehicles.brakeDeceleration", "Float", "0.1", "100", 0x8016, "8"),
        new("vehicles.maxSteerAngleDeg", "Float", "0.1", "80", 0x8017, "35"),
        new("vehicles.steerRateDegPerSecond", "Float", "1", "3600", 0x8018, "90"),
        new("vehicles.substeps", "Int", "1", "8", 0x8019, "1"),
        new("vehicles.contactTolerance", "Float", "0.001", "0.5", 0x801A, "0.03"),
        new("vehicles.wheels[0].attach.x", "Float", "-20", "20", 0x9001, "-0.85"),
        new("vehicles.wheels[0].attach.y", "Float", "-20", "20", 0x9002, "-0.26"),
        new("vehicles.wheels[0].attach.z", "Float", "-20", "20", 0x9003, "1.4"),
        new("vehicles.wheels[1].attach.x", "Float", "-20", "20", 0x9101, "0.85"),
        new("vehicles.wheels[1].attach.y", "Float", "-20", "20", 0x9102, "-0.26"),
        new("vehicles.wheels[1].attach.z", "Float", "-20", "20", 0x9103, "1.4"),
        new("vehicles.wheels[2].attach.x", "Float", "-20", "20", 0x9201, "-0.85"),
        new("vehicles.wheels[2].attach.y", "Float", "-20", "20", 0x9202, "-0.26"),
        new("vehicles.wheels[2].attach.z", "Float", "-20", "20", 0x9203, "-1.4"),
        new("vehicles.wheels[3].attach.x", "Float", "-20", "20", 0x9301, "0.85"),
        new("vehicles.wheels[3].attach.y", "Float", "-20", "20", 0x9302, "-0.26"),
        new("vehicles.wheels[3].attach.z", "Float", "-20", "20", 0x9303, "-1.4"),
    ];

    /// <summary>Plain System.Text.Json reading of the transcription: camelCase names, an unmapped member refused.</summary>
    private static readonly JsonSerializerOptions TranscriptionOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private static readonly ConfigError FrontRightNotAboveFrontLeft = new("vehicles.wheels[1].attach.x", "must be above vehicles.wheels[0].attach.x");
    private static readonly ConfigError RearRightNotAboveRearLeft = new("vehicles.wheels[3].attach.x", "must be above vehicles.wheels[2].attach.x");
    private static readonly ConfigError RearNotBelowFront = new("vehicles.wheels[2].attach.z", "must be below vehicles.wheels[0].attach.z");

    /// <summary>Every row × its four bound cases: at the minimum, at the maximum, one step below and one step above.</summary>
    public static TheoryData<string, string> BoundCases
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var row in ContractRows)
            {
                foreach (var valueCase in (string[])[Min, Max, BelowMin, AboveMax])
                {
                    data.Add(row.Path, valueCase);
                }
            }

            return data;
        }
    }

    /// <summary>Every Float row × NaN, +∞ and −∞.</summary>
    public static TheoryData<string, string> NonFiniteCases
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var row in ContractRows.Where(r => r.Kind == "Float"))
            {
                foreach (var valueCase in (string[])[NaN, PositiveInfinity, NegativeInfinity])
                {
                    data.Add(row.Path, valueCase);
                }
            }

            return data;
        }
    }

    public static TheoryData<string> Relations => ["VR01", "VR02", "VR03", "VR04", "VR05", "VR06", "VR07"];

    public static TheoryData<string> OrderCases =>
    [
        "fields-in-field-id-order",
        "relations-in-rule-order",
        "a-field-error-suppresses-every-relation",
        "shape-errors-are-listed-and-end-the-check",
        "a-wheel-count-error-ends-the-check",
    ];

    /// <summary>
    /// The contract's placeholders, read from <see cref="PlaceholderJson"/> with plain System.Text.Json
    /// (camelCase, unmapped members refused): a new <see cref="VehicleConfig"/> on every call, so a test may
    /// change what it gets. The other vehicle configuration tests build their configurations from it.
    /// </summary>
    internal static VehicleConfig Placeholders() =>
        JsonSerializer.Deserialize<VehicleConfig>(PlaceholderJson, TranscriptionOptions)
        ?? throw new InvalidOperationException("The placeholder transcription read as null.");

    /// <summary>
    /// The contract's VR07 value, <c>√(4k / m) · (1 / (stepRateHz · substeps))</c>, computed in float with
    /// the contract's parenthesisation: <c>MathF.Sqrt((4f * k) / m) * (1f / (stepRateHz * substeps))</c>.
    /// </summary>
    internal static float SuspensionOmegaDt(float stiffness, float massKg, int stepRateHz, int substeps) =>
        System.MathF.Sqrt((4f * stiffness) / massKg) * (1f / (stepRateHz * substeps));

    /// <summary>VR07's message: <c>with stepRateHz {r} and substeps {K} the suspension's ω·dt is {x}, which must be below 2</c>.</summary>
    internal static string Vr07Message(int stepRateHz, int substeps, float omegaDt) => string.Create(
        CultureInfo.InvariantCulture,
        $"with stepRateHz {stepRateHz} and substeps {substeps} the suspension's ω·dt is {omegaDt:R}, which must be below 2");

    /// <summary>
    /// Min and max are inclusive (contracts/vehicle-config.md#rule-table). Given the placeholders, When one
    /// field is set to its minimum or its maximum, Then the field passes its own rule: the guard gives no
    /// error, once the edit a relation needs is made (for example <c>suspensionStiffness</c> at 10,000,000
    /// with <c>massKg</c> 100,000, so VR07 holds); where no in-range value can keep a relation (a left wheel
    /// at x = 20, an axle at z = −20 in front of the rear one), the guard gives exactly that relation's
    /// error and no range error. When it is set one float step (or one integer) outside a bound, Then the
    /// guard gives exactly <c>vehicles.&lt;path&gt;: must be between {min} and {max}</c>, and no relation.
    /// </summary>
    [Theory]
    [MemberData(nameof(BoundCases))]
    public void EveryFieldAcceptsItsBoundsAndRefusesOneStepOutside(string path, string valueCase)
    {
        var row = ContractRows.Single(r => r.Path == path);
        var range = new ConfigError(path, $"must be between {row.Min} and {row.Max}");
        var config = Placeholders();
        ConfigError[] expected;
        switch (valueCase)
        {
            case Min:
            case Max:
                var (companion, errors) = AtBound(path, valueCase);
                companion(config);
                SetLeaf(config, path, BoundValue(row, valueCase));
                expected = errors;
                break;

            case BelowMin:
            case AboveMax:
                SetLeaf(config, path, OutsideValue(row, valueCase));
                expected = [range];
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(valueCase), valueCase, "Unknown case.");
        }

        AssertErrors(config, DefaultStepRateHz, expected, $"{path} {valueCase}");
    }

    /// <summary>
    /// Given the placeholders, When a Float field is NaN, +∞ or −∞, Then the guard gives exactly
    /// <c>vehicles.&lt;path&gt;: must be finite</c> and nothing else (015's kind rule).
    /// </summary>
    [Theory]
    [MemberData(nameof(NonFiniteCases))]
    public void NonFiniteValuesAreRefused(string path, string valueCase)
    {
        var value = valueCase switch
        {
            NaN => float.NaN,
            PositiveInfinity => float.PositiveInfinity,
            NegativeInfinity => float.NegativeInfinity,
            _ => throw new ArgumentOutOfRangeException(nameof(valueCase), valueCase, "Unknown case."),
        };
        var config = Placeholders();
        SetLeaf(config, path, value);

        AssertErrors(config, DefaultStepRateHz, [new ConfigError(path, MustBeFinite)], $"{path} {valueCase}");
    }

    /// <summary>
    /// Each relation VR01 to VR07 (contracts/vehicle-config.md#relations), checked after every field
    /// passed, refuses at its boundary with exactly its error on the first path it lists and the
    /// contract's message verbatim, and accepts the configuration one float step inside, where it just
    /// holds: VR01 one step off equal on either side of each axle; VR02 the rear axle at the front's z;
    /// VR03 each axle's right wheel at its left wheel's x; VR04 travel one step above the rest length
    /// (equal holds); VR05 the reverse top speed one step above the top speed (equal holds); VR06 the
    /// offset at ±<c>chassisHalfExtents.y</c>; VR07 the smallest stiffness whose
    /// <see cref="SuspensionOmegaDt"/> is at least 2, at 20, 30 and 60 Hz with one substep and at 30 Hz
    /// with two, its message naming the rate, the substeps and the value.
    /// </summary>
    [Theory]
    [MemberData(nameof(Relations))]
    public void EveryRelationRefusesAtItsBoundary(string relation)
    {
        foreach (var check in RelationChecks(relation))
        {
            var violating = Placeholders();
            check.Violate(violating);
            AssertErrors(violating, check.StepRateHz, [check.Error], $"{relation} {check.Label}, at the boundary");

            var holding = Placeholders();
            check.Hold(holding);
            AssertErrors(holding, check.StepRateHz, [], $"{relation} {check.Label}, one step inside");
        }
    }

    /// <summary>
    /// The guard's order (contracts/vehicle-config.md#where-the-guard-runs, "in rule-table order then
    /// relation order", after 015's shape rules): field errors come in ascending field ID, so every wheel
    /// field (section 9) follows every section 8 field although the wheels come earlier in the JSON; a
    /// field error suppresses every relation; relation errors come in VR01 to VR07 order, front axle before
    /// rear; and shape errors are all listed, in section order, and end the check.
    /// </summary>
    [Theory]
    [MemberData(nameof(OrderCases))]
    public void ErrorsComeInRuleTableThenRelationOrder(string caseName)
    {
        var config = Placeholders();
        ConfigError[] expected;
        switch (caseName)
        {
            case "fields-in-field-id-order":
                config.Wheels![3]!.Attach!.Z = -21f;
                config.Wheels![0]!.Attach!.X = 21f;
                config.Substeps = 9;
                config.WheelRadius = 0f;
                config.Gravity = float.NaN;
                config.MaxVehicles = 0;
                expected =
                [
                    new("vehicles.maxVehicles", "must be between 1 and 256"),
                    new("vehicles.gravity", MustBeFinite),
                    new("vehicles.wheelRadius", "must be between 0.05 and 3"),
                    new("vehicles.substeps", "must be between 1 and 8"),
                    new("vehicles.wheels[0].attach.x", "must be between -20 and 20"),
                    new("vehicles.wheels[3].attach.z", "must be between -20 and 20"),
                ];
                break;

            case "relations-in-rule-order":
                config.SuspensionStiffness = 10_000_000f;
                config.ChassisOffsetY = 0.75f;
                config.ReverseTopSpeed = 25f;
                config.Wheels![1]!.Attach!.X = -0.85f;
                config.Wheels![3]!.Attach!.Z = -1.3f;
                expected =
                [
                    new("vehicles.wheels[3].attach.z", "must equal vehicles.wheels[2].attach.z"),
                    FrontRightNotAboveFrontLeft,
                    new("vehicles.reverseTopSpeed", "must be at most vehicles.topSpeed"),
                    new("vehicles.chassisOffsetY", "must be inside vehicles.chassisHalfExtents.y"),
                    new(
                        "vehicles.suspensionStiffness",
                        Vr07Message(DefaultStepRateHz, 1, SuspensionOmegaDt(10_000_000f, 2000f, DefaultStepRateHz, 1))),
                ];
                break;

            case "a-field-error-suppresses-every-relation":
                config.ReverseTopSpeed = 25f;
                config.ChassisOffsetY = 0.75f;
                config.Gravity = 0f;
                expected = [new("vehicles.gravity", "must be between 0.1 and 50")];
                break;

            case "shape-errors-are-listed-and-end-the-check":
                config.MassKg = 0f;
                config.Wheels![2]!.Attach = null;
                config.Wheels![1] = null;
                config.ChassisHalfExtents = null;
                expected =
                [
                    new("vehicles.chassisHalfExtents", "is required"),
                    new("vehicles.wheels[1]", "is required"),
                    new("vehicles.wheels[2].attach", "is required"),
                ];
                break;

            case "a-wheel-count-error-ends-the-check":
                config.MassKg = 0f;
                config.ReverseTopSpeed = 25f;
                config.Wheels!.RemoveAt(3);
                expected = [new("vehicles.wheels", "must have exactly 4 entries")];
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown case.");
        }

        AssertErrors(config, DefaultStepRateHz, expected, caseName);
    }

    /// <summary>
    /// The placeholders are a valid configuration (spec Assumptions, "The vehicle model"): Given the
    /// contract's <c>vehicles</c> section, When it is checked at <paramref name="hz"/> (VR07 depends on the
    /// rate), Then the guard gives no error. And Given the committed
    /// <c>simcore/vehicles/config/default.json</c>, When the server binds it, Then it binds with no error,
    /// its vehicle section holds exactly the contract's placeholders (the same vehicle config block), its
    /// other sections are 015's <c>simcore/config/default.json</c> (the same config block), and the server's
    /// adapter gives no error for it at <paramref name="hz"/>.
    /// </summary>
    [Theory]
    [MemberData(nameof(TestRates.All), MemberType = typeof(TestRates))]
    public void PlaceholderSectionPasses(int hz)
    {
        var placeholders = Placeholders();
        AssertErrors(placeholders, hz, [], "the contract's placeholders");

        var load = SimConfigJson.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "config", "default.json"));
        Assert.Empty(load.Errors);
        var config = Assert.IsType<SimConfig>(load.Config);
        var vehicles = Assert.IsType<VehicleConfig>(load.VehicleConfig);
        Assert.Equal(VehicleConfigBlock.Encode(placeholders), VehicleConfigBlock.Encode(vehicles));
        Assert.Equal(ConfigBlock.Encode(TestConfigs.Default()), ConfigBlock.Encode(config));

        config.StepRateHz = hz;
        Assert.Empty(VehicleConfigGuard.Check(vehicles, hz));
        Assert.Empty(SimConfigValidator.Errors(config, vehicles));
    }

    /// <summary>
    /// The vehicle config block (contracts/vehicle-config.md#vehicle-config-block): Given the placeholders,
    /// When they are encoded, Then the block is 2 + 6 · 38 = 230 bytes, its <c>u16 count</c> is 38, and its
    /// entries are the 38 fields in strictly ascending field ID, <c>0x8001</c> to <c>0x801A</c> then
    /// <c>0x9i01</c> to <c>0x9i03</c> for wheels 0 to 3, each with its placeholder's value bits (an Int's
    /// two's complement, a Float's IEEE 754 bits). Decoding gives every field's bits back and encodes to
    /// the same bytes. The decoder checks structure only: a NaN with a payload and an Int below its minimum
    /// decode with their bits, and the guard refuses them the same way before and after the round trip.
    /// </summary>
    [Fact]
    public void BlockRoundTripsInAscendingFieldIdOrder()
    {
        var placeholders = Placeholders();
        var block = VehicleConfigBlock.Encode(placeholders);

        Assert.Equal(2 + (6 * 38), block.Length);
        Assert.Equal(230, block.Length);
        Assert.Equal(38, BinaryPrimitives.ReadUInt16LittleEndian(block));
        for (var k = 0; k < ContractRows.Length; k++)
        {
            var row = ContractRows[k];
            var entry = block.AsSpan(2 + (6 * k));
            var fieldId = BinaryPrimitives.ReadUInt16LittleEndian(entry);
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(entry[2..]);
            Assert.True(fieldId == row.FieldId, $"entry {k}: field ID 0x{fieldId:X4}, the contract's row {k} ({row.Path}) is 0x{row.FieldId:X4}");
            Assert.True(bits == PlaceholderBits(row), $"entry {k} ({row.Path}): value bits 0x{bits:X8}, the placeholder {row.Placeholder} is 0x{PlaceholderBits(row):X8}");
            if (k > 0)
            {
                var previous = BinaryPrimitives.ReadUInt16LittleEndian(block.AsSpan(2 + (6 * (k - 1))));
                Assert.True(fieldId > previous, $"entry {k}: field ID 0x{fieldId:X4} is not above 0x{previous:X4}");
            }
        }

        var decoded = VehicleConfigBlock.Decode(block);
        foreach (var row in ContractRows)
        {
            Assert.True(
                GetLeafBits(decoded, row.Path) == PlaceholderBits(row),
                $"decoded {row.Path}: 0x{GetLeafBits(decoded, row.Path):X8}, the placeholder is 0x{PlaceholderBits(row):X8}");
        }

        Assert.Equal(block, VehicleConfigBlock.Encode(decoded));

        // A NaN decodes with its payload, and an Int outside its range with its bits; only the guard refuses them.
        const uint nanWithPayload = 0x7FC01234u;
        var invalid = Placeholders();
        invalid.Gravity = BitConverter.UInt32BitsToSingle(nanWithPayload);
        invalid.MaxVehicles = 0;
        var invalidBlock = VehicleConfigBlock.Encode(invalid);
        Assert.Equal(nanWithPayload, BinaryPrimitives.ReadUInt32LittleEndian(invalidBlock.AsSpan(2 + 6 + 2)));
        var invalidDecoded = VehicleConfigBlock.Decode(invalidBlock);
        Assert.Equal(nanWithPayload, BitConverter.SingleToUInt32Bits(invalidDecoded.Gravity));
        Assert.Equal(0, invalidDecoded.MaxVehicles);
        Assert.Equal(invalidBlock, VehicleConfigBlock.Encode(invalidDecoded));
        ConfigError[] refused =
        [
            new("vehicles.maxVehicles", "must be between 1 and 256"),
            new("vehicles.gravity", MustBeFinite),
        ];
        Assert.Equal(refused, VehicleConfigGuard.Check(invalid, DefaultStepRateHz));
        Assert.Equal(refused, VehicleConfigGuard.Check(invalidDecoded, DefaultStepRateHz));
    }

    /// <summary>
    /// The section is optional (FR-005, contracts/vehicle-config.md#shape): Given 015's
    /// <c>simcore/config/default.json</c>, which has no <c>vehicles</c> section, When the server binds and
    /// validates it, Then it binds with no error and no vehicle configuration, and the adapter gives no
    /// error. And Given the committed <c>simcore/vehicles/config/default.json</c> with its <c>vehicles</c>
    /// section removed, When it is bound, Then it also has no vehicle configuration and its sections are
    /// exactly 015's.
    /// </summary>
    [Fact]
    public void ConfigWithoutAVehiclesSectionIsValidAndMeansNoVehicles()
    {
        var load = SimConfigJson.Parse(RepoPaths.ReadAllText("simcore", "config", "default.json"));
        Assert.Empty(load.Errors);
        var config = Assert.IsType<SimConfig>(load.Config);
        Assert.Null(load.VehicleConfig);
        Assert.Empty(SimConfigValidator.Errors(config, load.VehicleConfig));
        Assert.Empty(SimConfigValidator.Errors(config, null));

        var root = JsonNode.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "config", "default.json"))!.AsObject();
        Assert.True(root.Remove("vehicles"), "simcore/vehicles/config/default.json has no vehicles section");
        var without = SimConfigJson.Parse(root.ToJsonString());
        Assert.Empty(without.Errors);
        Assert.Null(without.VehicleConfig);
        var withoutConfig = Assert.IsType<SimConfig>(without.Config);
        Assert.Equal(ConfigBlock.Encode(config), ConfigBlock.Encode(withoutConfig));
        Assert.Empty(SimConfigValidator.Errors(withoutConfig, null));
    }

    /// <summary>
    /// The guard gives exactly <paramref name="expected"/>, in order, at <paramref name="stepRateHz"/>; and the
    /// server's adapter, given 015's placeholders at that rate and the same vehicle configuration, gives
    /// 015's guard's list (empty for the placeholders) followed by exactly the same list.
    /// </summary>
    private static void AssertErrors(VehicleConfig config, int stepRateHz, ConfigError[] expected, string label)
    {
        var guard = VehicleConfigGuard.Check(config, stepRateHz);
        Assert.True(
            guard.SequenceEqual(expected),
            $"{label}: VehicleConfigGuard.Check gave [{string.Join("; ", guard)}], expected [{string.Join("; ", expected.AsEnumerable())}]");

        var simConfig = TestConfigs.At(stepRateHz);
        var serverExpected = ConfigGuard.Check(simConfig).Concat(expected).ToArray();
        var adapter = SimConfigValidator.Errors(simConfig, config);
        Assert.True(
            adapter.SequenceEqual(serverExpected),
            $"{label}: SimConfigValidator.Errors gave [{string.Join("; ", adapter)}], expected [{string.Join("; ", serverExpected.AsEnumerable())}]");
    }

    /// <summary>
    /// The edit a field at its bound needs so that every relation still holds, and the errors the guard
    /// must then give: none, except where no in-range value can keep the relation, where it is exactly
    /// that relation's error. Each edit changes only what the relation reads.
    /// </summary>
    private static (Action<VehicleConfig> Companion, ConfigError[] Errors) AtBound(string path, string bound) => (path, bound) switch
    {
        // VR07 at m = 1: k = 1 gives √4 / 30 ≈ 0.07.
        ("vehicles.massKg", Min) => (static c => c.SuspensionStiffness = 1f, []),

        // VR06: |offset| < 0.1 needs the offset at 0.
        ("vehicles.chassisHalfExtents.y", Min) => (static c => c.ChassisOffsetY = 0f, []),

        // VR06: |±5| < 10.
        ("vehicles.chassisOffsetY", Min) => (static c => c.ChassisHalfExtents!.Y = 10f, []),
        ("vehicles.chassisOffsetY", Max) => (static c => c.ChassisHalfExtents!.Y = 10f, []),

        // VR04: travel ≤ rest length.
        ("vehicles.suspensionRestLength", Min) => (static c => c.SuspensionTravel = 0.01f, []),
        ("vehicles.suspensionTravel", Max) => (static c => c.SuspensionRestLength = 3f, []),

        // VR07 at k = 10,000,000: m = 100,000 gives √400 / 30 ≈ 0.67.
        ("vehicles.suspensionStiffness", Max) => (static c => c.MassKg = 100_000f, []),

        // VR05: reverse top speed ≤ top speed.
        ("vehicles.topSpeed", Min) => (static c => c.ReverseTopSpeed = 0.5f, []),
        ("vehicles.reverseTopSpeed", Max) => (static c => c.TopSpeed = 150f, []),

        // VR03: a left wheel at x = 20, or a right wheel at x = −20, leaves its partner no value above it.
        ("vehicles.wheels[0].attach.x", Max) => (static _ => { }, [FrontRightNotAboveFrontLeft]),
        ("vehicles.wheels[1].attach.x", Min) => (static _ => { }, [FrontRightNotAboveFrontLeft]),
        ("vehicles.wheels[2].attach.x", Max) => (static _ => { }, [RearRightNotAboveRearLeft]),
        ("vehicles.wheels[3].attach.x", Min) => (static _ => { }, [RearRightNotAboveRearLeft]),

        // VR01 moves the axle's other wheel with it; VR02 then holds unless the front axle is at z = −20 or
        // the rear one at z = 20, which leaves the other axle no value on the right side.
        ("vehicles.wheels[0].attach.z", Max) => (static c => c.Wheels![1]!.Attach!.Z = 20f, []),
        ("vehicles.wheels[0].attach.z", Min) => (static c => c.Wheels![1]!.Attach!.Z = -20f, [RearNotBelowFront]),
        ("vehicles.wheels[1].attach.z", Max) => (static c => c.Wheels![0]!.Attach!.Z = 20f, []),
        ("vehicles.wheels[1].attach.z", Min) => (static c => c.Wheels![0]!.Attach!.Z = -20f, [RearNotBelowFront]),
        ("vehicles.wheels[2].attach.z", Min) => (static c => c.Wheels![3]!.Attach!.Z = -20f, []),
        ("vehicles.wheels[2].attach.z", Max) => (static c => c.Wheels![3]!.Attach!.Z = 20f, [RearNotBelowFront]),
        ("vehicles.wheels[3].attach.z", Min) => (static c => c.Wheels![2]!.Attach!.Z = -20f, []),
        ("vehicles.wheels[3].attach.z", Max) => (static c => c.Wheels![2]!.Attach!.Z = 20f, [RearNotBelowFront]),

        _ => (static _ => { }, []),
    };

    /// <summary>
    /// Each relation's checks: the violating edit at the boundary, the holding edit one float step inside,
    /// the rate the guard runs at, and the error the violation gives. Every edit starts from the
    /// placeholders and changes only what the relation reads.
    /// </summary>
    private static RelationCheck[] RelationChecks(string relation) => relation switch
    {
        // Each axle's two wheels share z: front 1.4, rear −1.4.
        "VR01" =>
        [
            new(
                "front right z one step above front left",
                DefaultStepRateHz,
                static c => c.Wheels![1]!.Attach!.Z = float.BitIncrement(1.4f),
                static c => c.Wheels![1]!.Attach!.Z = 1.4f,
                new("vehicles.wheels[1].attach.z", "must equal vehicles.wheels[0].attach.z")),
            new(
                "front right z one step below front left",
                DefaultStepRateHz,
                static c => c.Wheels![1]!.Attach!.Z = float.BitDecrement(1.4f),
                static c => c.Wheels![1]!.Attach!.Z = 1.4f,
                new("vehicles.wheels[1].attach.z", "must equal vehicles.wheels[0].attach.z")),
            new(
                "rear right z one step above rear left",
                DefaultStepRateHz,
                static c => c.Wheels![3]!.Attach!.Z = float.BitIncrement(-1.4f),
                static c => c.Wheels![3]!.Attach!.Z = -1.4f,
                new("vehicles.wheels[3].attach.z", "must equal vehicles.wheels[2].attach.z")),
            new(
                "rear right z one step below rear left",
                DefaultStepRateHz,
                static c => c.Wheels![3]!.Attach!.Z = float.BitDecrement(-1.4f),
                static c => c.Wheels![3]!.Attach!.Z = -1.4f,
                new("vehicles.wheels[3].attach.z", "must equal vehicles.wheels[2].attach.z")),
        ],

        // The front axle's z is greater than the rear's: the rear axle moved up to the front's 1.4.
        "VR02" =>
        [
            new(
                "rear axle at the front axle's z",
                DefaultStepRateHz,
                static c => SetRearAxleZ(c, 1.4f),
                static c => SetRearAxleZ(c, float.BitDecrement(1.4f)),
                RearNotBelowFront),
        ],

        // Each axle's left wheel has the lower x: the left wheel moved over to its right wheel's 0.85.
        "VR03" =>
        [
            new(
                "front left at the front right's x",
                DefaultStepRateHz,
                static c => c.Wheels![0]!.Attach!.X = 0.85f,
                static c => c.Wheels![0]!.Attach!.X = float.BitDecrement(0.85f),
                FrontRightNotAboveFrontLeft),
            new(
                "rear left at the rear right's x",
                DefaultStepRateHz,
                static c => c.Wheels![2]!.Attach!.X = 0.85f,
                static c => c.Wheels![2]!.Attach!.X = float.BitDecrement(0.85f),
                RearRightNotAboveRearLeft),
        ],

        // travel ≤ rest length (0.35): equal holds.
        "VR04" =>
        [
            new(
                "travel one step above the rest length",
                DefaultStepRateHz,
                static c => c.SuspensionTravel = float.BitIncrement(0.35f),
                static c => c.SuspensionTravel = 0.35f,
                new("vehicles.suspensionTravel", "must be at most vehicles.suspensionRestLength")),
        ],

        // reverse top speed ≤ top speed (20): equal holds.
        "VR05" =>
        [
            new(
                "reverse top speed one step above the top speed",
                DefaultStepRateHz,
                static c => c.ReverseTopSpeed = float.BitIncrement(20f),
                static c => c.ReverseTopSpeed = 20f,
                new("vehicles.reverseTopSpeed", "must be at most vehicles.topSpeed")),
        ],

        // |offset| < chassisHalfExtents.y (0.75), on each side.
        "VR06" =>
        [
            new(
                "offset at +chassisHalfExtents.y",
                DefaultStepRateHz,
                static c => c.ChassisOffsetY = 0.75f,
                static c => c.ChassisOffsetY = float.BitDecrement(0.75f),
                new("vehicles.chassisOffsetY", "must be inside vehicles.chassisHalfExtents.y")),
            new(
                "offset at -chassisHalfExtents.y",
                DefaultStepRateHz,
                static c => c.ChassisOffsetY = -0.75f,
                static c => c.ChassisOffsetY = float.BitIncrement(-0.75f),
                new("vehicles.chassisOffsetY", "must be inside vehicles.chassisHalfExtents.y")),
        ],

        // ω·dt < 2 at m = 2000: the smallest stiffness at which it reaches 2, and the float below it.
        "VR07" => [Vr07Check(20, 1), Vr07Check(30, 1), Vr07Check(60, 1), Vr07Check(30, 2)],

        _ => throw new ArgumentOutOfRangeException(nameof(relation), relation, "Unknown relation."),
    };

    /// <summary>
    /// VR07's boundary at <paramref name="stepRateHz"/> and <paramref name="substeps"/>, with the placeholder
    /// mass (2000 kg): starting from the real boundary k = (rK)² · m, the smallest float stiffness whose
    /// <see cref="SuspensionOmegaDt"/> is at least 2 refuses, with its value in the message, and the float
    /// below it holds. Both stiffnesses are inside the field's range.
    /// </summary>
    private static RelationCheck Vr07Check(int stepRateHz, int substeps)
    {
        const float massKg = 2000f;
        var refuse = (float)(stepRateHz * substeps) * (stepRateHz * substeps) * massKg;
        for (var guard = 0; SuspensionOmegaDt(refuse, massKg, stepRateHz, substeps) >= 2f; guard++)
        {
            Assert.True(guard < 64, $"VR07 at {stepRateHz} Hz and {substeps} substeps: no stiffness below 2 within 64 steps of {refuse}");
            refuse = float.BitDecrement(refuse);
        }

        for (var guard = 0; SuspensionOmegaDt(refuse, massKg, stepRateHz, substeps) < 2f; guard++)
        {
            Assert.True(guard < 64, $"VR07 at {stepRateHz} Hz and {substeps} substeps: no stiffness reaching 2 within 64 steps of {refuse}");
            refuse = float.BitIncrement(refuse);
        }

        var hold = float.BitDecrement(refuse);
        Assert.InRange(refuse, 1f, 10_000_000f);
        var message = Vr07Message(stepRateHz, substeps, SuspensionOmegaDt(refuse, massKg, stepRateHz, substeps));
        return new(
            string.Create(CultureInfo.InvariantCulture, $"stiffness {refuse:R} at {stepRateHz} Hz and {substeps} substeps"),
            stepRateHz,
            c =>
            {
                c.Substeps = substeps;
                c.SuspensionStiffness = refuse;
            },
            c =>
            {
                c.Substeps = substeps;
                c.SuspensionStiffness = hold;
            },
            new("vehicles.suspensionStiffness", message));
    }

    private static void SetRearAxleZ(VehicleConfig config, float z)
    {
        config.Wheels![2]!.Attach!.Z = z;
        config.Wheels![3]!.Attach!.Z = z;
    }

    /// <summary>
    /// A bound as the field's own type: an Int's value, a Float's parsed value. Each is boxed as its own type,
    /// because without the cast the conditional's type would be float and an Int bound would be boxed as a
    /// float, which its int property refuses.
    /// </summary>
    private static object BoundValue(ContractRow row, string bound)
    {
        var text = bound == Min ? row.Min : row.Max;
        return row.Kind == "Int" ? (object)ParseInt(text) : ParseFloat(text);
    }

    /// <summary>One integer outside an Int bound; one float step outside a Float bound.</summary>
    private static object OutsideValue(ContractRow row, string valueCase) => (row.Kind, valueCase) switch
    {
        ("Int", BelowMin) => (object)(ParseInt(row.Min) - 1),
        ("Int", AboveMax) => (object)(ParseInt(row.Max) + 1),
        ("Float", BelowMin) => (object)float.BitDecrement(ParseFloat(row.Min)),
        ("Float", AboveMax) => (object)float.BitIncrement(ParseFloat(row.Max)),
        _ => throw new ArgumentOutOfRangeException(nameof(valueCase), valueCase, $"No {valueCase} case for a {row.Kind} row."),
    };

    /// <summary>A placeholder's value bits: an Int's two's complement, a Float's IEEE 754 bits of the decimal read once.</summary>
    private static uint PlaceholderBits(ContractRow row) => row.Kind == "Int"
        ? unchecked((uint)ParseInt(row.Placeholder))
        : BitConverter.SingleToUInt32Bits(ParseFloat(row.Placeholder));

    /// <summary>The value bits of the leaf at <paramref name="path"/>: an <see cref="int"/>'s two's complement or a <see cref="float"/>'s bits.</summary>
    private static uint GetLeafBits(VehicleConfig config, string path)
    {
        var (target, property) = Leaf(config, path);
        return property.GetValue(target) switch
        {
            int value => unchecked((uint)value),
            float value => BitConverter.SingleToUInt32Bits(value),
            var other => throw new InvalidOperationException($"{path} is a {other?.GetType().Name ?? "null"}, not an int or a float."),
        };
    }

    /// <summary>
    /// Writes <paramref name="value"/> into the leaf at <paramref name="path"/> (a path such as
    /// <c>vehicles.wheels[2].attach.z</c>, as the errors name it) through the PascalCase public properties of
    /// <see cref="VehicleConfig"/> and its parts.
    /// </summary>
    private static void SetLeaf(VehicleConfig config, string path, object value)
    {
        var (target, property) = Leaf(config, path);
        property.SetValue(target, value);
    }

    /// <summary>The object that holds the leaf at <paramref name="path"/>, and the leaf's property.</summary>
    private static (object Target, PropertyInfo Property) Leaf(VehicleConfig config, string path)
    {
        const string prefix = "vehicles.";
        Assert.StartsWith(prefix, path, StringComparison.Ordinal);
        object target = config;
        var segments = path[prefix.Length..].Split('.');
        for (var s = 0; s < segments.Length; s++)
        {
            var match = SegmentPattern().Match(segments[s]);
            Assert.True(match.Success, $"{path}: segment {segments[s]} is not a property name with an optional index");
            var property = Property(target.GetType(), match.Groups["name"].Value, path);
            if (s == segments.Length - 1 && !match.Groups["index"].Success)
            {
                return (target, property);
            }

            var next = property.GetValue(target) ?? throw new InvalidOperationException($"{path}: {segments[s]} is null.");
            if (match.Groups["index"].Success)
            {
                var index = int.Parse(match.Groups["index"].Value, CultureInfo.InvariantCulture);
                next = ((IList)next)[index] ?? throw new InvalidOperationException($"{path}: {segments[s]} is null.");
            }

            target = next;
        }

        throw new InvalidOperationException($"{path} names no leaf property.");
    }

    private static PropertyInfo Property(Type type, string camelName, string path) =>
        type.GetProperty(char.ToUpperInvariant(camelName[0]) + camelName[1..], BindingFlags.Public | BindingFlags.Instance)
        ?? throw new InvalidOperationException($"{path}: {type.Name} has no public property for {camelName}.");

    private static int ParseInt(string text) => int.Parse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);

    private static float ParseFloat(string text) => float.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);

    [GeneratedRegex(@"^(?<name>[A-Za-z]+)(\[(?<index>[0-9]+)\])?$")]
    private static partial Regex SegmentPattern();

    /// <summary>One row of the contract's rule table, its bounds and placeholder as the contract prints them.</summary>
    private sealed record ContractRow(string Path, string Kind, string Min, string Max, int FieldId, string Placeholder);

    /// <summary>A relation's violating edit at its boundary, its holding edit one step inside, the rate, and the error.</summary>
    private sealed record RelationCheck(string Label, int StepRateHz, Action<VehicleConfig> Violate, Action<VehicleConfig> Hold, ConfigError Error);
}
