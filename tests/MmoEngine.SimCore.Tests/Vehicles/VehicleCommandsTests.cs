using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Tests.Vehicles.Config;
using MmoEngine.SimCore.Vehicles;

namespace MmoEngine.SimCore.Tests.Vehicles;

/// <summary>
/// <c>VehicleCommands</c>, the command mapping of FR-008 (specs/016-vehicle-physics-selection/data-model.md#vehicle-commands;
/// tasks.md T038): each held button's effect on a vehicle, as the data model's table says, from the
/// contract's placeholders (<see cref="VehicleConfigRuleTableTests.Placeholders"/>: drive 8000 N, top speed
/// 20 m/s cut back over its last 10%, reverse 4000 N up to 5 m/s, reverse engage speed 0.1 m/s, 35° of
/// steering at 90°/s) compiled at 20, 30 and 60 Hz.
/// </summary>
/// <remarks>
/// <c>VehicleCommands.Map(buttons, forwardSpeed, config)</c> gives one substep's <c>VehicleControl</c>:
/// <c>DriveForce</c>, the signed drive along the chassis forward axis in newtons (positive forward, negative
/// reverse); <c>Brake</c>, whether the brake is applied; and <c>SteeringTarget</c>, the front wheels' target
/// angle in radians (positive to the right, +X). <c>forwardSpeed</c> is the chassis velocity along its
/// forward axis, m/s. <c>VehicleCommands.SteerToward(angle, target, config)</c> moves a steering angle one
/// substep toward its target, by at most <c>SteerRatePerSubstep</c>.
/// </remarks>
public sealed class VehicleCommandsTests
{
    private const float DriveForce = 8000f;
    private const float ReverseDriveForce = 4000f;
    private const float ForceTolerance = 0.05f;
    private const double AngleTolerance = 1e-5;

    /// <summary>The data model's table, row by row: the buttons held and the forward speed, and the effect.</summary>
    private static readonly (string Name, MappingRow Row)[] MappingRows =
    [
        ("neutral-coasts", new(0, 10f, 0f, false, 0)),
        ("forward-from-rest", new(Buttons.Forward, 0f, DriveForce, false, 0)),
        ("forward-below-the-cutback", new(Buttons.Forward, 17f, DriveForce, false, 0)),
        ("forward-where-the-cutback-starts", new(Buttons.Forward, 18f, DriveForce, false, 0)),
        ("forward-halfway-through-the-cutback", new(Buttons.Forward, 19f, DriveForce / 2f, false, 0)),
        ("forward-at-top-speed", new(Buttons.Forward, 20f, 0f, false, 0)),
        ("forward-above-top-speed", new(Buttons.Forward, 22f, 0f, false, 0)),
        ("forward-while-rolling-back", new(Buttons.Forward, -3f, DriveForce, false, 0)),
        ("back-above-the-engage-speed-brakes", new(Buttons.Back, 5f, 0f, true, 0)),
        ("back-one-step-above-the-engage-speed-brakes", new(Buttons.Back, float.BitIncrement(0.1f), 0f, true, 0)),
        ("back-at-the-engage-speed-reverses", new(Buttons.Back, 0.1f, -ReverseDriveForce, false, 0)),
        ("back-at-rest-reverses", new(Buttons.Back, 0f, -ReverseDriveForce, false, 0)),
        ("back-reversing-below-reverse-top-speed", new(Buttons.Back, -2f, -ReverseDriveForce, false, 0)),
        ("back-at-reverse-top-speed", new(Buttons.Back, -5f, 0f, false, 0)),
        ("back-beyond-reverse-top-speed", new(Buttons.Back, -7f, 0f, false, 0)),
        ("forward-and-back-moving-brakes", new(Buttons.Forward | Buttons.Back, 10f, 0f, true, 0)),
        ("forward-and-back-at-rest-brakes", new(Buttons.Forward | Buttons.Back, 0f, 0f, true, 0)),
        ("forward-and-back-reversing-brakes", new(Buttons.Forward | Buttons.Back, -3f, 0f, true, 0)),
        ("left-steers-to-minus-max", new(Buttons.Left, 0f, 0f, false, -1)),
        ("right-steers-to-plus-max", new(Buttons.Right, 0f, 0f, false, 1)),
        ("left-and-right-centre", new(Buttons.Left | Buttons.Right, 0f, 0f, false, 0)),
        ("forward-and-right", new(Buttons.Forward | Buttons.Right, 5f, DriveForce, false, 1)),
        ("back-and-left-braking", new(Buttons.Back | Buttons.Left, 5f, 0f, true, -1)),
        ("back-and-right-reversing", new(Buttons.Back | Buttons.Right, 0f, -ReverseDriveForce, false, 1)),
    ];

    /// <summary>Each of 015's other buttons, which must change nothing on a vehicle.</summary>
    private static readonly (string Name, Buttons Bit)[] OtherButtonRows =
    [
        ("jump-changes-nothing", Buttons.Jump),
        ("crouch-changes-nothing", Buttons.Crouch),
        ("walk-changes-nothing", Buttons.Walk),
        ("fire-changes-nothing", Buttons.Fire),
        ("reload-changes-nothing", Buttons.Reload),
    ];

    /// <summary>The steering approach: the starting angle (in units of the maximum), the buttons held, the substeps.</summary>
    private static readonly (string Name, SteeringRow Row)[] SteeringRows =
    [
        ("steering-approaches-full-left", new(0, Buttons.Left, 1)),
        ("steering-approaches-full-right", new(0, Buttons.Right, 1)),
        ("steering-returns-to-centre-with-neither-held", new(1, 0, 1)),
        ("steering-returns-to-centre-with-both-held", new(-1, Buttons.Left | Buttons.Right, 1)),
        ("steering-reverses-from-full-right-to-full-left", new(1, Buttons.Left, 1)),
        ("two-substeps-halve-the-rate-per-substep", new(0, Buttons.Right, 2)),
    ];

    /// <summary>Every row of the three tables, each at 20, 30 and 60 Hz.</summary>
    public static TheoryData<string, int> Cases => TestRates.WithRateLast<string>(
        [.. MappingRows.Select(r => r.Name), .. OtherButtonRows.Select(r => r.Name), .. SteeringRows.Select(r => r.Name)]);

    /// <summary>
    /// The data model's table (FR-008), at <paramref name="hz"/>:
    /// <list type="bullet">
    /// <item><description><c>Forward</c> is throttle: the full drive force forward, cut back linearly over the
    /// last <c>driveCutbackFraction</c> of <c>topSpeed</c> (half at 19 m/s, none at 20 m/s or above), the full
    /// force while rolling back;</description></item>
    /// <item><description><c>Back</c> brakes while the forward speed is above <c>reverseEngageSpeed</c>, and at or
    /// below it drives in reverse with the full reverse force, up to <c>reverseTopSpeed</c> backward;</description></item>
    /// <item><description><c>Forward</c> and <c>Back</c> together brake, at any speed (Back wins);</description></item>
    /// <item><description><c>Left</c> and <c>Right</c> set the steering target to −<c>MaxSteerAngle</c> and
    /// +<c>MaxSteerAngle</c>, both or neither to 0, and the angle approaches its target by
    /// <c>SteerRatePerSubstep</c> per substep without passing it or the maximum (90°/s over one substep, half
    /// that per substep with two substeps);</description></item>
    /// <item><description>every other button bit (each of 015's <c>Jump</c>, <c>Crouch</c>, <c>Walk</c>,
    /// <c>Fire</c> and <c>Reload</c>), alone or with any of the four, changes nothing.</description></item>
    /// </list>
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void ButtonsMapAsTheDataModelTableSays(string caseName, int hz)
    {
        var label = $"{caseName} at {hz} Hz";
        var mapping = MappingRows.Where(r => r.Name == caseName).Select(r => r.Row).SingleOrDefault();
        if (mapping is not null)
        {
            AssertMapping(mapping, Compiled(hz, substeps: 1), label);
            return;
        }

        var other = OtherButtonRows.Where(r => r.Name == caseName).Select(r => (Buttons?)r.Bit).SingleOrDefault();
        if (other is { } bit)
        {
            AssertChangesNothing(bit, Compiled(hz, substeps: 1), label);
            return;
        }

        var steering = SteeringRows.Where(r => r.Name == caseName).Select(r => r.Row).SingleOrDefault()
            ?? throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown case.");
        AssertSteering(steering, hz, label);
    }

    /// <summary>One substep's control for the row's buttons and forward speed is the row's effect.</summary>
    private static void AssertMapping(MappingRow row, CompiledVehicleConfig config, string label)
    {
        var control = VehicleCommands.Map(row.Buttons, row.ForwardSpeed, config);

        Assert.True(
            System.MathF.Abs(control.DriveForce - row.DriveForce) <= ForceTolerance,
            $"{label}: drive force {control.DriveForce:R} N, expected {row.DriveForce:R} N");
        Assert.True(control.Brake == row.Brake, $"{label}: brake {control.Brake}, expected {row.Brake}");
        var target = row.SteeringSign * config.MaxSteerAngle;
        Assert.True(
            BitConverter.SingleToUInt32Bits(control.SteeringTarget) == BitConverter.SingleToUInt32Bits(target),
            $"{label}: steering target {control.SteeringTarget:R} rad, expected {target:R} rad");
    }

    /// <summary>
    /// <paramref name="bit"/> added to no button, to each of <c>Forward</c>, <c>Back</c>, <c>Left</c> and
    /// <c>Right</c>, and to two combinations, at speeds from rolling back to above top speed, gives exactly the
    /// control the same command gives without it.
    /// </summary>
    private static void AssertChangesNothing(Buttons bit, CompiledVehicleConfig config, string label)
    {
        Buttons[] held =
        [
            0,
            Buttons.Forward,
            Buttons.Back,
            Buttons.Left,
            Buttons.Right,
            Buttons.Forward | Buttons.Left,
            Buttons.Forward | Buttons.Back,
        ];
        float[] speeds = [-7f, -3f, 0f, 0.1f, 5f, 19f, 25f];
        foreach (var buttons in held)
        {
            foreach (var speed in speeds)
            {
                var withoutBit = VehicleCommands.Map(buttons, speed, config);
                var withBit = VehicleCommands.Map(buttons | bit, speed, config);
                Assert.True(
                    withBit == withoutBit,
                    $"{label}: {buttons | bit} at {speed} m/s gives {withBit}, but {buttons} alone gives {withoutBit}");
            }
        }
    }

    /// <summary>
    /// From the row's starting angle, with the row's buttons held, each substep's <c>SteerToward</c> moves the
    /// angle toward the target by <c>SteerRatePerSubstep</c>, never past it and never beyond
    /// ±<c>MaxSteerAngle</c>, until it holds the target; and <c>SteerRatePerSubstep</c> is the steering rate in
    /// radians times the substep length.
    /// </summary>
    private static void AssertSteering(SteeringRow row, int hz, string label)
    {
        var config = Compiled(hz, row.Substeps);
        var rate = 90.0 * System.Math.PI / 180.0 / hz / row.Substeps;
        Assert.True(
            System.Math.Abs(config.SteerRatePerSubstep - rate) <= 1e-6 * rate,
            $"{label}: SteerRatePerSubstep {config.SteerRatePerSubstep:R} rad, expected 90°/s over 1/{hz}/{row.Substeps} s = {rate:R} rad");
        var max = config.MaxSteerAngle;
        Assert.True(
            System.Math.Abs(max - (35.0 * System.Math.PI / 180.0)) <= 1e-6,
            $"{label}: MaxSteerAngle {max:R} rad, expected 35°");

        var target = VehicleCommands.Map(row.Buttons, 0f, config).SteeringTarget;
        var start = row.StartSign * max;
        var substeps = (int)System.Math.Ceiling(System.Math.Abs(target - start) / rate) + 2;
        Assert.InRange(substeps, 2, 200);

        var angle = start;
        for (var k = 1; k <= substeps; k++)
        {
            var next = VehicleCommands.SteerToward(angle, target, config);
            var expected = Toward(start, target, k * rate);
            Assert.True(
                System.Math.Abs(next - expected) <= AngleTolerance,
                $"{label}: substep {k} steers to {next:R} rad, expected {expected:R} rad");
            Assert.True(
                System.Math.Abs(next - angle) <= config.SteerRatePerSubstep + 1e-6,
                $"{label}: substep {k} moves {next - angle:R} rad, more than {config.SteerRatePerSubstep:R}");
            Assert.True(System.MathF.Abs(next) <= max, $"{label}: substep {k} steers to {next:R} rad, beyond the maximum {max:R}");
            angle = next;
        }

        Assert.True(System.Math.Abs(angle - target) <= AngleTolerance, $"{label}: ends at {angle:R} rad, not at the target {target:R}");
        var held = VehicleCommands.SteerToward(angle, target, config);
        Assert.True(System.Math.Abs(held - target) <= AngleTolerance, $"{label}: leaves the target, to {held:R} rad");
    }

    /// <summary>Moves <paramref name="start"/> toward <paramref name="target"/> by at most <paramref name="distance"/>, in double.</summary>
    private static double Toward(double start, double target, double distance) =>
        System.Math.Abs(target - start) <= distance ? target : start + (System.Math.Sign(target - start) * distance);

    /// <summary>The placeholders with <paramref name="substeps"/> substeps, compiled at <paramref name="hz"/>.</summary>
    private static CompiledVehicleConfig Compiled(int hz, int substeps)
    {
        var vehicles = VehicleConfigRuleTableTests.Placeholders();
        vehicles.Substeps = substeps;
        return CompiledVehicleConfig.Create(vehicles, hz);
    }

    /// <summary>One row of the table: buttons held, forward speed (m/s), expected drive force (N), brake, and steering target in units of the maximum.</summary>
    private sealed record MappingRow(Buttons Buttons, float ForwardSpeed, float DriveForce, bool Brake, int SteeringSign);

    /// <summary>A steering row: the starting angle in units of the maximum, the buttons held, the substeps.</summary>
    private sealed record SteeringRow(int StartSign, Buttons Buttons, int Substeps);
}
