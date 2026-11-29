using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles;

namespace MmoEngine.SimCore.Tests.Vehicles.Config;

/// <summary>
/// <c>CompiledVehicleConfig</c>, the only configuration the vehicle step reads (FR-005, FR-009,
/// specs/016-vehicle-physics-selection/data-model.md#compiledvehicleconfig and
/// contracts/vehicle-config.md#compile-time-conversions): each derived value follows the data model's
/// table, at every step rate and substep count, from the contract's placeholders
/// (<see cref="VehicleConfigRuleTableTests.Placeholders"/>), and an invalid configuration is refused with
/// the guard's errors.
/// </summary>
public sealed class CompiledVehicleConfigTests
{
    /// <summary>Rows <c>(hz, substeps)</c>: 20, 30 and 60 Hz, each with 1, 2 and 8 substeps.</summary>
    public static TheoryData<int, int> RatesAndSubsteps => TestRates.With(1, 2, 8);

    /// <summary>
    /// Given the placeholders with <paramref name="substeps"/> substeps, When they are compiled at
    /// <paramref name="hz"/>, Then:
    /// <list type="bullet">
    /// <item><description><c>SubstepLength</c> is <c>1f / stepRateHz / substeps</c>, bit for bit;</description></item>
    /// <item><description><c>Inertia</c> is the box's diagonal inertia about its centre, m/12 · (h_y² + h_z²) · 4
    /// and so on, plus the parallel-axis term m·d² on the X and Z axes for the vertical offset
    /// d = <c>chassisOffsetY</c> (3875, 4041.67 and 1166.67 kg·m² with the placeholders, and with d = −0.5 the
    /// X and Z terms grow by m · 0.25 while Y is unchanged); <c>InverseInertia</c> is the reciprocal of each
    /// entry, bit for bit;</description></item>
    /// <item><description><c>WheelRayLength</c> is <c>suspensionRestLength + wheelRadius</c>, bit for bit;</description></item>
    /// <item><description><c>Wheelbase</c> (front z − rear z) is 2.8 m and <c>Track</c> (the right wheel's x
    /// minus the left wheel's) is 1.7 m;</description></item>
    /// <item><description><c>SpawnCompression</c> is m·g / (4k) = 0.109 m, to f32 rounding;</description></item>
    /// <item><description><c>MaxSteerAngle</c> is 35° and <c>SteerRatePerSubstep</c> 90°/s over one substep, in
    /// radians (015's angle rules).</description></item>
    /// </list>
    /// </summary>
    [Theory]
    [MemberData(nameof(RatesAndSubsteps))]
    public void DerivedValuesFollowTheDataModel(int hz, int substeps)
    {
        var vehicles = VehicleConfigRuleTableTests.Placeholders();
        vehicles.Substeps = substeps;

        var compiled = CompiledVehicleConfig.Create(vehicles, hz);

        var label = $"{hz} Hz, {substeps} substeps";
        var substepLength = 1f / hz / substeps;
        Assert.True(
            BitConverter.SingleToUInt32Bits(compiled.SubstepLength) == BitConverter.SingleToUInt32Bits(substepLength),
            $"{label}: SubstepLength {compiled.SubstepLength:R}, expected 1f / {hz} / {substeps} = {substepLength:R}");

        AssertInertia(compiled, massKg: 2000.0, halfX: 1.0, halfY: 0.75, halfZ: 2.25, offsetY: 0.25, label);

        Assert.True(
            BitConverter.SingleToUInt32Bits(compiled.WheelRayLength) == BitConverter.SingleToUInt32Bits(0.35f + 0.35f),
            $"{label}: WheelRayLength {compiled.WheelRayLength:R}, expected 0.35f + 0.35f");
        Assert.True(compiled.Wheelbase == 2.8f, $"{label}: Wheelbase {compiled.Wheelbase:R}, expected 2.8 (1.4 − −1.4)");
        Assert.True(compiled.Track == 1.7f, $"{label}: Track {compiled.Track:R}, expected 1.7 (0.85 − −0.85)");

        // m·g / (4k) = 2000 · 9.81 / 180000 = 0.109, within two f32 steps of 0.109f.
        var twoSteps = 2f * (float.BitIncrement(0.109f) - 0.109f);
        Assert.True(
            System.MathF.Abs(compiled.SpawnCompression - 0.109f) <= twoSteps,
            $"{label}: SpawnCompression {compiled.SpawnCompression:R}, expected 0.109 (m·g / (4k)) to f32 rounding");

        var maxSteer = 35.0 * System.Math.PI / 180.0;
        Assert.True(
            System.Math.Abs(compiled.MaxSteerAngle - maxSteer) <= 1e-6,
            $"{label}: MaxSteerAngle {compiled.MaxSteerAngle:R} rad, expected 35° = {maxSteer:R} rad");
        var steerRate = 90.0 * System.Math.PI / 180.0 * substepLength;
        Assert.True(
            System.Math.Abs(compiled.SteerRatePerSubstep - steerRate) <= 1e-6 * steerRate,
            $"{label}: SteerRatePerSubstep {compiled.SteerRatePerSubstep:R} rad, expected 90°/s × {substepLength:R} s = {steerRate:R} rad");

        // The parallel-axis term is m·d², so a lower centre of mass (d = −0.5) adds m · 0.25 on X and Z only.
        var lowered = VehicleConfigRuleTableTests.Placeholders();
        lowered.Substeps = substeps;
        lowered.ChassisOffsetY = -0.5f;
        AssertInertia(CompiledVehicleConfig.Create(lowered, hz), massKg: 2000.0, halfX: 1.0, halfY: 0.75, halfZ: 2.25, offsetY: -0.5, label + ", offset −0.5");
    }

    /// <summary>
    /// <c>CompiledVehicleConfig.Create</c> refuses an invalid configuration (contracts/vehicle-config.md#where-the-guard-runs):
    /// Given the placeholders with <c>massKg</c> 0, When they are compiled, Then it throws
    /// <see cref="ConfigValidationException"/> carrying exactly the guard's list,
    /// <c>vehicles.massKg: must be between 1 and 100000</c>. Given a stiffness of 1,000,000 N/m, When it is
    /// compiled at 30 Hz it is valid, and When it is compiled at 20 Hz it is refused with VR07's error,
    /// because the rate it is given is the rate VR07 reads.
    /// </summary>
    [Fact]
    public void CreateRefusesAnInvalidConfigurationWithTheGuardsErrors()
    {
        var invalid = VehicleConfigRuleTableTests.Placeholders();
        invalid.MassKg = 0f;
        var refused = Assert.Throws<ConfigValidationException>(() => CompiledVehicleConfig.Create(invalid, VehicleConfigRuleTableTests.DefaultStepRateHz));
        ConfigError[] expected = [new("vehicles.massKg", "must be between 1 and 100000")];
        Assert.Equal(expected, refused.Errors);
        Assert.Equal(VehicleConfigGuard.Check(invalid, VehicleConfigRuleTableTests.DefaultStepRateHz), refused.Errors);

        var stiff = VehicleConfigRuleTableTests.Placeholders();
        stiff.SuspensionStiffness = 1_000_000f;
        var at30 = CompiledVehicleConfig.Create(stiff, 30);
        Assert.Equal(1f / 30, at30.SubstepLength);
        var at20 = Assert.Throws<ConfigValidationException>(() => CompiledVehicleConfig.Create(stiff, 20));
        var omegaDt = VehicleConfigRuleTableTests.SuspensionOmegaDt(1_000_000f, 2000f, 20, 1);
        ConfigError[] vr07 = [new("vehicles.suspensionStiffness", VehicleConfigRuleTableTests.Vr07Message(20, 1, omegaDt))];
        Assert.Equal(vr07, at20.Errors);
    }

    /// <summary>
    /// The diagonal inertia of a box of half-extents h about its centre, I_x = m/12 · (h_y² + h_z²) · 4 and so
    /// on, plus m·d² on the X and Z axes for the vertical offset d, computed in double from the float inputs,
    /// within 1e-5 of each entry; and each <c>InverseInertia</c> entry is <c>1f / Inertia</c>, bit for bit.
    /// </summary>
    private static void AssertInertia(CompiledVehicleConfig compiled, double massKg, double halfX, double halfY, double halfZ, double offsetY, string label)
    {
        var parallelAxis = massKg * offsetY * offsetY;
        var expectedX = (massKg / 12.0 * ((halfY * halfY) + (halfZ * halfZ)) * 4.0) + parallelAxis;
        var expectedY = massKg / 12.0 * ((halfX * halfX) + (halfZ * halfZ)) * 4.0;
        var expectedZ = (massKg / 12.0 * ((halfX * halfX) + (halfY * halfY)) * 4.0) + parallelAxis;
        AssertRelative(expectedX, compiled.Inertia.X, $"{label}: Inertia.X");
        AssertRelative(expectedY, compiled.Inertia.Y, $"{label}: Inertia.Y");
        AssertRelative(expectedZ, compiled.Inertia.Z, $"{label}: Inertia.Z");

        AssertReciprocal(compiled.Inertia.X, compiled.InverseInertia.X, $"{label}: InverseInertia.X");
        AssertReciprocal(compiled.Inertia.Y, compiled.InverseInertia.Y, $"{label}: InverseInertia.Y");
        AssertReciprocal(compiled.Inertia.Z, compiled.InverseInertia.Z, $"{label}: InverseInertia.Z");
    }

    private static void AssertRelative(double expected, float actual, string label) =>
        Assert.True(
            System.Math.Abs(actual - expected) <= 1e-5 * System.Math.Abs(expected),
            $"{label} is {actual:R} kg·m², expected {expected:R}");

    private static void AssertReciprocal(float inertia, float inverse, string label) =>
        Assert.True(
            BitConverter.SingleToUInt32Bits(inverse) == BitConverter.SingleToUInt32Bits(1f / inertia),
            $"{label} is {inverse:R}, expected 1f / {inertia:R} = {1f / inertia:R}");
}
