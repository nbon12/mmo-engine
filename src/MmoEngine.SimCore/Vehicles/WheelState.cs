using System;

namespace MmoEngine.SimCore.Vehicles;

/// <summary>
/// One wheel's state inside a vehicle (specs/016-vehicle-physics-selection/data-model.md#vehicle-state), the
/// core's own, never an engine's: its members are named and ordered as the canonical state's 13-byte wheel
/// record (contracts/vehicle-formats.md#vehicle-record-112-bytes).
/// </summary>
/// <remarks>
/// Two wheel states are equal when every member has the same bits, as <see cref="Geometry.Vec3"/>'s
/// components are compared: the rule the canonical state and its hash apply.
/// </remarks>
public record struct WheelState
{
    /// <summary><see cref="Contact"/> when the wheel's ray missed.</summary>
    public const byte NoContact = 0;

    /// <summary><see cref="Contact"/> when the wheel's ray hit.</summary>
    public const byte InContact = 1;

    /// <summary>Radians, within ±<c>MaxSteerAngle</c>, positive to the right (+X); 0 on the rear wheels. Real state.</summary>
    public float SteeringAngle { get; set; }

    /// <summary>
    /// Rad/s: the forward contact speed over the radius while in contact, held while airborne. An output,
    /// never read by a force.
    /// </summary>
    public float Spin { get; set; }

    /// <summary>
    /// <c>rest − length</c> in [0, <c>suspensionTravel</c>], where length is the ray hit distance minus the
    /// radius clamped to [rest − travel, rest], and 0 when the ray misses. Real state: the next substep's
    /// damping reads its change as ṡ.
    /// </summary>
    public float Compression { get; set; }

    /// <summary><see cref="InContact"/> (1) when the wheel's ray hit, else <see cref="NoContact"/> (0). An output.</summary>
    public byte Contact { get; set; }

    /// <summary>True when every member of the two states has the same bits.</summary>
    public readonly bool Equals(WheelState other) =>
        BitConverter.SingleToUInt32Bits(SteeringAngle) == BitConverter.SingleToUInt32Bits(other.SteeringAngle)
        && BitConverter.SingleToUInt32Bits(Spin) == BitConverter.SingleToUInt32Bits(other.Spin)
        && BitConverter.SingleToUInt32Bits(Compression) == BitConverter.SingleToUInt32Bits(other.Compression)
        && Contact == other.Contact;

    /// <summary>A hash of the member bits; it uses no per-process seed.</summary>
    public override readonly int GetHashCode() => unchecked((int)(
        BitConverter.SingleToUInt32Bits(SteeringAngle)
        ^ (BitConverter.SingleToUInt32Bits(Spin) * 0x9E3779B1u)
        ^ (BitConverter.SingleToUInt32Bits(Compression) * 0x85EBCA77u)
        ^ (Contact * 0xC2B2AE3Du)));
}

/// <summary>
/// A vehicle's four wheels, fixed-size and inline, so a vehicle state holds no reference and the step
/// allocates nothing (FR-025): index 0 front left, 1 front right, 2 rear left, 3 rear right
/// (specs/016-vehicle-physics-selection/data-model.md#vehicle-state), the order of
/// <c>vehicles.wheels[0..3]</c> and of the canonical state's wheel records. Two sets are equal when their
/// wheels are, element for element.
/// </summary>
public record struct VehicleWheels
{
    /// <summary>The number of wheels, <c>VehicleConfigFields.WheelCount</c>.</summary>
    public const int WheelCount = VehicleConfigFields.WheelCount;

    /// <summary>Wheel 0, front left.</summary>
    public WheelState FrontLeft { get; set; }

    /// <summary>Wheel 1, front right.</summary>
    public WheelState FrontRight { get; set; }

    /// <summary>Wheel 2, rear left.</summary>
    public WheelState RearLeft { get; set; }

    /// <summary>Wheel 3, rear right.</summary>
    public WheelState RearRight { get; set; }

    /// <summary>The number of wheels: always <see cref="WheelCount"/>.</summary>
    public readonly int Count => WheelCount;

    /// <summary>Wheel <paramref name="wheel"/>: 0 front left, 1 front right, 2 rear left, 3 rear right.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="wheel"/> is not 0 to 3.</exception>
    public WheelState this[int wheel]
    {
        readonly get => wheel switch
        {
            0 => FrontLeft,
            1 => FrontRight,
            2 => RearLeft,
            3 => RearRight,
            _ => throw new ArgumentOutOfRangeException(nameof(wheel), wheel, "A wheel index is 0 to 3."),
        };
        set
        {
            switch (wheel)
            {
                case 0:
                    FrontLeft = value;
                    break;
                case 1:
                    FrontRight = value;
                    break;
                case 2:
                    RearLeft = value;
                    break;
                case 3:
                    RearRight = value;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(wheel), wheel, "A wheel index is 0 to 3.");
            }
        }
    }
}
