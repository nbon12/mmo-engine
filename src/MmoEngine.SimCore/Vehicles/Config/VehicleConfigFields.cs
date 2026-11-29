using System;
using System.Collections.Immutable;
using System.Globalization;
using MmoEngine.SimCore.Config;

namespace MmoEngine.SimCore.Vehicles;

/// <summary>
/// One field of the vehicle rule table (specs/016-vehicle-physics-selection/contracts/vehicle-config.md#rule-table):
/// its field ID, its camelCase path such as <c>vehicles.wheels[2].attach.z</c>, its kind (015's
/// <see cref="ConfigFieldKind.Int"/> or <see cref="ConfigFieldKind.Float"/>), its unit and its inclusive
/// bounds, held as value bits as 015's <see cref="ConfigField"/> holds them.
/// </summary>
public sealed class VehicleConfigField
{
    private readonly Func<VehicleConfig, uint> _get;
    private readonly Action<VehicleConfig, uint> _set;

    internal VehicleConfigField(
        int section,
        int instance,
        int fieldNumber,
        string path,
        ConfigFieldKind kind,
        string unit,
        uint minBits,
        uint maxBits,
        Func<VehicleConfig, uint> get,
        Action<VehicleConfig, uint> set)
    {
        Section = section;
        Instance = instance;
        FieldNumber = fieldNumber;
        FieldId = ConfigFields.FieldId(section, instance, fieldNumber);
        Path = path;
        Kind = kind;
        Unit = unit;
        MinBits = minBits;
        MaxBits = maxBits;
        _get = get;
        _set = set;
        RangeMessage = string.Concat("must be between ", FormatBound(kind, minBits), " and ", FormatBound(kind, maxBits));
    }

    /// <summary><c>section &lt;&lt; 12 | instance &lt;&lt; 8 | field</c>.</summary>
    public ushort FieldId { get; }

    /// <summary>The section: 8 vehicle, 9 wheel.</summary>
    public int Section { get; }

    /// <summary>The wheel (0 to 3) of a section 9 field; 0 in section 8.</summary>
    public int Instance { get; }

    /// <summary>The field number within the section, the fieldId's low byte.</summary>
    public int FieldNumber { get; }

    /// <summary>The camelCase JSON path with zero-based indices, the path every error names: <c>vehicles.maxVehicles</c>.</summary>
    public string Path { get; }

    /// <summary>Int or Float.</summary>
    public ConfigFieldKind Kind { get; }

    /// <summary>The unit, as the contract's table names it.</summary>
    public string Unit { get; }

    /// <summary>The inclusive minimum as value bits.</summary>
    public uint MinBits { get; }

    /// <summary>The inclusive maximum as value bits.</summary>
    public uint MaxBits { get; }

    /// <summary><c>must be between {min} and {max}</c> with invariant round-trip numbers.</summary>
    internal string RangeMessage { get; }

    /// <summary>
    /// Reads the field of <paramref name="config"/> as value bits: an Int's two's complement, a Float's IEEE
    /// 754 bits. A section 9 field needs the wheel and its attachment point: <see cref="VehicleConfigGuard.Check"/>
    /// reads fields only after the shape check passed.
    /// </summary>
    public uint GetBits(VehicleConfig config) => _get(config);

    /// <summary>Writes <paramref name="bits"/> into the field of <paramref name="config"/>, losslessly.</summary>
    public void SetBits(VehicleConfig config, uint bits) => _set(config, bits);

    private static string FormatBound(ConfigFieldKind kind, uint bits) => kind == ConfigFieldKind.Int
        ? unchecked((int)bits).ToString(CultureInfo.InvariantCulture)
        : string.Create(CultureInfo.InvariantCulture, $"{BitConverter.UInt32BitsToSingle(bits):R}");
}

/// <summary>
/// The vehicle configuration's rule table (FR-005, specs/016-vehicle-physics-selection/contracts/vehicle-config.md#rule-table):
/// the 26 fields of section 8 (vehicle) and the three attachment coordinates of each of the four wheels in
/// section 9, <c>fieldId = section &lt;&lt; 12 | instance &lt;&lt; 8 | field</c>, as in 015. It is the one source for
/// <see cref="VehicleConfigGuard"/>, <see cref="VehicleConfigBlock"/> and the server's adapter. 015's
/// sections 0 to 5 and its table are unchanged; sections 8 and 9 are ones 015's table does not use.
/// </summary>
public static class VehicleConfigFields
{
    /// <summary>Section 8: the vehicle.</summary>
    public const int VehicleSection = 8;

    /// <summary>Section 9: one instance per wheel.</summary>
    public const int WheelSection = 9;

    /// <summary>The number of wheels, and of section 9 instances: front left, front right, rear left, rear right.</summary>
    public const int WheelCount = 4;

    /// <summary>The prefix of every vehicle path: the section's name in the configuration JSON.</summary>
    public const string SectionPath = "vehicles";

    /// <summary>
    /// The 38 fields, 26 + 12, in strictly ascending field ID: <c>0x8001</c> to <c>0x801A</c>, then
    /// <c>0x9i01</c> to <c>0x9i03</c> for wheels i = 0 to 3.
    /// </summary>
    public static ImmutableArray<VehicleConfigField> All { get; } = Build();

    /// <summary>The path of wheel <paramref name="wheel"/>: <c>vehicles.wheels[i]</c>.</summary>
    public static string WheelPath(int wheel) =>
        string.Concat(SectionPath, ".wheels[", wheel.ToString(CultureInfo.InvariantCulture), "]");

    /// <summary>The field whose ID is <paramref name="fieldId"/>, by binary search of <see cref="All"/>.</summary>
    public static bool TryFind(ushort fieldId, out VehicleConfigField? field)
    {
        var all = All;
        var low = 0;
        var high = all.Length - 1;
        while (low <= high)
        {
            var middle = low + ((high - low) / 2);
            var id = all[middle].FieldId;
            if (id == fieldId)
            {
                field = all[middle];
                return true;
            }

            if (id < fieldId)
            {
                low = middle + 1;
            }
            else
            {
                high = middle - 1;
            }
        }

        field = null;
        return false;
    }

    private static ImmutableArray<VehicleConfigField> Build()
    {
        var builder = ImmutableArray.CreateBuilder<VehicleConfigField>(26 + (3 * WheelCount));

        // Vehicle (section 8).
        builder.Add(VehicleInt(0x01, "maxVehicles", "vehicles", 1, 256, static c => c.MaxVehicles, static (c, v) => c.MaxVehicles = v));
        builder.Add(VehicleFloat(0x02, "gravity", "m/s²", 0.1f, 50f, static c => c.Gravity, static (c, v) => c.Gravity = v));
        builder.Add(VehicleFloat(0x03, "massKg", "kg", 1f, 100000f, static c => c.MassKg, static (c, v) => c.MassKg = v));
        builder.Add(VehicleFloat(0x04, "chassisHalfExtents.x", "m", 0.1f, 10f, static c => c.ChassisHalfExtents!.X, static (c, v) => c.ChassisHalfExtents!.X = v));
        builder.Add(VehicleFloat(0x05, "chassisHalfExtents.y", "m", 0.1f, 10f, static c => c.ChassisHalfExtents!.Y, static (c, v) => c.ChassisHalfExtents!.Y = v));
        builder.Add(VehicleFloat(0x06, "chassisHalfExtents.z", "m", 0.1f, 20f, static c => c.ChassisHalfExtents!.Z, static (c, v) => c.ChassisHalfExtents!.Z = v));
        builder.Add(VehicleFloat(0x07, "chassisOffsetY", "m", -5f, 5f, static c => c.ChassisOffsetY, static (c, v) => c.ChassisOffsetY = v));
        builder.Add(VehicleFloat(0x08, "chassisFriction", string.Empty, 0f, 2f, static c => c.ChassisFriction, static (c, v) => c.ChassisFriction = v));
        builder.Add(VehicleFloat(0x09, "wheelRadius", "m", 0.05f, 3f, static c => c.WheelRadius, static (c, v) => c.WheelRadius = v));
        builder.Add(VehicleFloat(0x0A, "suspensionRestLength", "m", 0.01f, 3f, static c => c.SuspensionRestLength, static (c, v) => c.SuspensionRestLength = v));
        builder.Add(VehicleFloat(0x0B, "suspensionTravel", "m", 0.01f, 3f, static c => c.SuspensionTravel, static (c, v) => c.SuspensionTravel = v));
        builder.Add(VehicleFloat(0x0C, "suspensionStiffness", "N/m", 1f, 10000000f, static c => c.SuspensionStiffness, static (c, v) => c.SuspensionStiffness = v));
        builder.Add(VehicleFloat(0x0D, "suspensionDamping", "N·s/m", 0f, 1000000f, static c => c.SuspensionDamping, static (c, v) => c.SuspensionDamping = v));
        builder.Add(VehicleFloat(0x0E, "tireGrip", string.Empty, 0.05f, 5f, static c => c.TireGrip, static (c, v) => c.TireGrip = v));
        builder.Add(VehicleInt(0x0F, "tireSolverIterations", "passes", 1, 16, static c => c.TireSolverIterations, static (c, v) => c.TireSolverIterations = v));
        builder.Add(VehicleFloat(0x10, "driveForce", "N", 0f, 10000000f, static c => c.DriveForce, static (c, v) => c.DriveForce = v));
        builder.Add(VehicleFloat(0x11, "topSpeed", "m/s", 0.5f, 150f, static c => c.TopSpeed, static (c, v) => c.TopSpeed = v));
        builder.Add(VehicleFloat(0x12, "driveCutbackFraction", string.Empty, 0.001f, 1f, static c => c.DriveCutbackFraction, static (c, v) => c.DriveCutbackFraction = v));
        builder.Add(VehicleFloat(0x13, "reverseDriveForce", "N", 0f, 10000000f, static c => c.ReverseDriveForce, static (c, v) => c.ReverseDriveForce = v));
        builder.Add(VehicleFloat(0x14, "reverseTopSpeed", "m/s", 0.1f, 150f, static c => c.ReverseTopSpeed, static (c, v) => c.ReverseTopSpeed = v));
        builder.Add(VehicleFloat(0x15, "reverseEngageSpeed", "m/s", 0f, 5f, static c => c.ReverseEngageSpeed, static (c, v) => c.ReverseEngageSpeed = v));
        builder.Add(VehicleFloat(0x16, "brakeDeceleration", "m/s²", 0.1f, 100f, static c => c.BrakeDeceleration, static (c, v) => c.BrakeDeceleration = v));
        builder.Add(VehicleFloat(0x17, "maxSteerAngleDeg", "°", 0.1f, 80f, static c => c.MaxSteerAngleDeg, static (c, v) => c.MaxSteerAngleDeg = v));
        builder.Add(VehicleFloat(0x18, "steerRateDegPerSecond", "°/s", 1f, 3600f, static c => c.SteerRateDegPerSecond, static (c, v) => c.SteerRateDegPerSecond = v));
        builder.Add(VehicleInt(0x19, "substeps", "substeps", 1, 8, static c => c.Substeps, static (c, v) => c.Substeps = v));
        builder.Add(VehicleFloat(0x1A, "contactTolerance", "m", 0.001f, 0.5f, static c => c.ContactTolerance, static (c, v) => c.ContactTolerance = v));

        // Wheels (section 9, instance i = wheel).
        for (var i = 0; i < WheelCount; i++)
        {
            var wheel = i;
            var path = WheelPath(wheel) + ".attach.";
            builder.Add(WheelFloat(wheel, 0x01, path + "x", c => Attach(c, wheel).X, (c, v) => Attach(c, wheel).X = v));
            builder.Add(WheelFloat(wheel, 0x02, path + "y", c => Attach(c, wheel).Y, (c, v) => Attach(c, wheel).Y = v));
            builder.Add(WheelFloat(wheel, 0x03, path + "z", c => Attach(c, wheel).Z, (c, v) => Attach(c, wheel).Z = v));
        }

        for (var k = 1; k < builder.Count; k++)
        {
            if (builder[k].FieldId <= builder[k - 1].FieldId)
            {
                throw new InvalidOperationException($"The vehicle rule table is not in ascending field ID at {builder[k].Path}.");
            }
        }

        return builder.MoveToImmutable();
    }

    private static VehicleVectorConfig Attach(VehicleConfig config, int wheel) => config.Wheels![wheel]!.Attach!;

    private static uint Bits(int value) => unchecked((uint)value);

    private static int IntFromBits(uint bits) => unchecked((int)bits);

    private static VehicleConfigField VehicleInt(int field, string name, string unit, int min, int max, Func<VehicleConfig, int> get, Action<VehicleConfig, int> set) =>
        new(
            VehicleSection,
            0,
            field,
            SectionPath + "." + name,
            ConfigFieldKind.Int,
            unit,
            Bits(min),
            Bits(max),
            c => Bits(get(c)),
            (c, bits) => set(c, IntFromBits(bits)));

    private static VehicleConfigField VehicleFloat(int field, string name, string unit, float min, float max, Func<VehicleConfig, float> get, Action<VehicleConfig, float> set) =>
        FloatField(VehicleSection, 0, field, SectionPath + "." + name, unit, min, max, get, set);

    private static VehicleConfigField WheelFloat(int wheel, int field, string path, Func<VehicleConfig, float> get, Action<VehicleConfig, float> set) =>
        FloatField(WheelSection, wheel, field, path, "m", -20f, 20f, get, set);

    private static VehicleConfigField FloatField(int section, int instance, int field, string path, string unit, float min, float max, Func<VehicleConfig, float> get, Action<VehicleConfig, float> set) =>
        new(
            section,
            instance,
            field,
            path,
            ConfigFieldKind.Float,
            unit,
            BitConverter.SingleToUInt32Bits(min),
            BitConverter.SingleToUInt32Bits(max),
            c => BitConverter.SingleToUInt32Bits(get(c)),
            (c, bits) => set(c, BitConverter.UInt32BitsToSingle(bits)));
}
