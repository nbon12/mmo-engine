using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Tests.Vehicles.Config;
using MmoEngine.SimCore.Vehicles;

namespace MmoEngine.SimCore.Tests.Vehicles;

/// <summary>
/// The vehicle value types' members that no stepping path reaches, each with its exact value
/// (specs/016-vehicle-physics-selection/data-model.md, Vehicle state; contracts/vehicle-formats.md#vehicle-configuration-block;
/// tasks.md T134): <see cref="Quat"/>'s axes and rotation of exactly representable rotations, its bitwise equality, hash
/// and text; <see cref="WheelState"/>'s hash and <see cref="VehicleWheels"/>' count and index refusals; an
/// <see cref="EngineIdentity"/> release set through <c>with</c>; and <see cref="VehicleConfigBlock"/>'s refusals of a
/// configuration of the wrong shape and of a block cut short or too long.
/// </summary>
public sealed class VehicleValueTypeTests
{
    /// <summary>
    /// Rows <c>(x, y, z, w, up, rotated (1, 2, 3))</c>: half turns about Z and X, and the zero quaternion, whose axes are
    /// the identity's (its scale is 0). Every component of these products is exact in float.
    /// </summary>
    public static TheoryData<float, float, float, float, float[], float[]> Rotations => new()
    {
        { 0f, 0f, 1f, 0f, [0f, -1f, 0f], [-1f, -2f, 3f] },
        { 1f, 0f, 0f, 0f, [0f, -1f, 0f], [1f, -2f, -3f] },
        { 0f, 0f, 0f, 0f, [0f, 1f, 0f], [1f, 2f, 3f] },
        { 0f, 0f, 0f, 1f, [0f, 1f, 0f], [1f, 2f, 3f] },
    };

    /// <summary>
    /// <see cref="Quat.Up"/> and <see cref="Quat.Rotate"/> (data-model.md, the orientation's axes): Given a quaternion of
    /// the row, When its up axis and the rotation of (1, 2, 3) are computed, Then they are exactly the row's vectors.
    /// </summary>
    [Theory]
    [MemberData(nameof(Rotations))]
    public void UpAndRotateGiveTheAxesOfTheRotation(float x, float y, float z, float w, float[] up, float[] rotated)
    {
        var q = new Quat(x, y, z, w);

        Assert.Equal(new Vec3(up[0], up[1], up[2]), Quat.Up(q));
        Assert.Equal(new Vec3(rotated[0], rotated[1], rotated[2]), Quat.Rotate(q, new Vec3(1f, 2f, 3f)));
    }

    /// <summary>
    /// <see cref="Quat"/>'s equality is bitwise: Given quaternions, When compared as objects, Then the same bits are equal,
    /// a negative zero is not a positive one, and neither another type nor null is a quaternion; its hash of the identity is
    /// <c>0x3F800000 × 0xC2B2AE3D</c> as an <c>int</c>, 562036736, and of (1, 0, 0, 0) <c>0x3F800000</c>, 1065353216; and
    /// its text is <c>(0.5, -1, 2, 0.25)</c> for (0.5, −1, 2, 0.25).
    /// </summary>
    [Fact]
    public void QuatEqualityHashAndTextAreOfItsBits()
    {
        object same = new Quat(0f, 0f, 0f, 1f);

        Assert.True(Quat.Identity.Equals(same));
        Assert.False(Quat.Identity.Equals((object)new Quat(-0f, 0f, 0f, 1f)));
        Assert.False(Quat.Identity.Equals("(0, 0, 0, 1)"));
        Assert.False(Quat.Identity.Equals(null));
        Assert.Equal(562036736, Quat.Identity.GetHashCode());
        Assert.Equal(1065353216, new Quat(1f, 0f, 0f, 0f).GetHashCode());
        Assert.Equal("(0.5, -1, 2, 0.25)", new Quat(0.5f, -1f, 2f, 0.25f).ToString());
    }

    /// <summary>
    /// <see cref="WheelState"/>'s hash is of its bits: Given the default wheel, When hashed, Then it is 0; and a wheel
    /// steered 1 radian in contact hashes to <c>0x3F800000 ^ 0xC2B2AE3D</c> as an <c>int</c>, −47010243. Two such wheels
    /// are equal.
    /// </summary>
    [Fact]
    public void WheelStateHashIsOfItsBits()
    {
        var steered = new WheelState { SteeringAngle = 1f, Contact = WheelState.InContact };

        Assert.Equal(0, default(WheelState).GetHashCode());
        Assert.Equal(-47010243, steered.GetHashCode());
        Assert.Equal(steered, new WheelState { SteeringAngle = 1f, Contact = WheelState.InContact });
    }

    /// <summary>Rows: wheel indexes outside 0 to 3.</summary>
    public static TheoryData<int> OutsideWheels => [-1, 4, int.MaxValue];

    /// <summary>
    /// <see cref="VehicleWheels"/>: Given a vehicle's wheels, When counted, Then there are 4; and When an index outside 0
    /// to 3 is read or written, Then <see cref="ArgumentOutOfRangeException"/> names <c>wheel</c> with the index as its value.
    /// </summary>
    [Theory]
    [MemberData(nameof(OutsideWheels))]
    public void WheelsHoldFourAndRefuseAnotherIndex(int wheel)
    {
        var wheels = default(VehicleWheels);

        Assert.Equal(4, wheels.Count);
        var read = Assert.Throws<ArgumentOutOfRangeException>(() => wheels[wheel]);
        Assert.Equal("wheel", read.ParamName);
        Assert.Equal(wheel, read.ActualValue);
        var written = Assert.Throws<ArgumentOutOfRangeException>(() => wheels[wheel] = new WheelState { Spin = 1f });
        Assert.Equal("wheel", written.ParamName);
        Assert.Equal(wheel, written.ActualValue);
        Assert.Equal(default(VehicleWheels), wheels);
    }

    /// <summary>
    /// <see cref="EngineIdentity.Release"/>'s <c>init</c> checks the release as the constructor does: Given an identity,
    /// When <c>with</c> gives it another release, Then it holds that release, and an empty one throws
    /// <see cref="ArgumentException"/> for <c>Release</c>.
    /// </summary>
    [Fact]
    public void AReleaseSetWithWithIsChecked()
    {
        var identity = new EngineIdentity(EngineCode.Fixture, "fixture-1", 1UL);

        Assert.Equal("fixture-2", (identity with { Release = "fixture-2" }).Release);
        Assert.Equal("Release", Assert.Throws<ArgumentException>(() => identity with { Release = string.Empty }).ParamName);
    }

    /// <summary>
    /// contracts/vehicle-config.md#shape: Given the placeholder configuration without its chassis half extents, When it is
    /// encoded as a block, Then <see cref="ConfigValidationException"/> lists exactly
    /// <c>vehicles.chassisHalfExtents: is required</c>.
    /// </summary>
    [Fact]
    public void EncodeRefusesAConfigurationOfTheWrongShape()
    {
        var config = VehicleConfigRuleTableTests.Placeholders();
        config.ChassisHalfExtents = null;

        var refused = Assert.Throws<ConfigValidationException>(() => VehicleConfigBlock.Encode(config));

        Assert.Equal(new ConfigError("vehicles.chassisHalfExtents", "is required"), Assert.Single(refused.Errors));
    }

    /// <summary>
    /// Rows <c>(case, the error's code, offset and detail)</c> of <see cref="DecodeRefusesABlockOfTheWrongLength"/>: a
    /// block of 1 byte, too short for its count; the placeholder block without its last byte; and with one byte more.
    /// </summary>
    public static TheoryData<string, FormatErrorCode, long, string> WrongLengths
    {
        get
        {
            var length = VehicleConfigBlock.Encode(VehicleConfigRuleTableTests.Placeholders()).Length;
            return new()
            {
                { "count-cut", FormatErrorCode.Truncated, 1L, "2 bytes expected, got 1" },
                { "entry-cut", FormatErrorCode.Truncated, length - 1, $"{length} bytes expected, got {length - 1}" },
                { "extra-byte", FormatErrorCode.Oversized, length, $"{length} bytes expected, got {length + 1}" },
            };
        }
    }

    /// <summary>
    /// contracts/vehicle-formats.md#vehicle-configuration-block, rule 1 ("the length is 2 + 6·count"): Given the row's
    /// block, When it is decoded on its own, Then <see cref="CoreFormatException"/> names the format <c>vehicleconfig</c>,
    /// the row's code, the row's offset, the field <c>count</c> and the row's detail.
    /// </summary>
    [Theory]
    [MemberData(nameof(WrongLengths))]
    public void DecodeRefusesABlockOfTheWrongLength(string caseName, FormatErrorCode code, long offset, string detail)
    {
        var block = VehicleConfigBlock.Encode(VehicleConfigRuleTableTests.Placeholders());
        byte[] bytes = caseName switch
        {
            "count-cut" => block[..1],
            "entry-cut" => block[..^1],
            "extra-byte" => [.. block, 0],
            _ => throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown row."),
        };

        var refused = Assert.Throws<CoreFormatException>(() => VehicleConfigBlock.Decode(bytes));

        Assert.Equal("vehicleconfig", refused.Error.Format);
        Assert.Equal(code, refused.Error.Code);
        Assert.Equal(offset, refused.Error.Offset);
        Assert.Equal("count", refused.Error.Field);
        Assert.Equal(detail, refused.Error.Detail);
    }
}
