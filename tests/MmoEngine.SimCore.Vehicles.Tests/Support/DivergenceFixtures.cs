using MmoEngine.SimCore.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Support;

/// <summary>
/// The divergence measurement's committed record pairs (specs/016-vehicle-physics-selection/tasks.md T107, T111;
/// research R23): <c>simcore/vehicles/fixtures/divergence/&lt;pair&gt;.server.records</c> and
/// <c>&lt;pair&gt;.browser.records</c>, each a version 2 stream's step records in layout 2, back to back
/// (contracts/vehicle-formats.md#step-record-version-2). <see cref="Write"/> writes them and nothing else does:
/// T111 commits the files <c>Write(DivergenceFixtures.CommittedDirectory)</c> writes, and
/// <c>DivergenceFixtureTests.CommittedPairsReproduce</c> holds the committed files to that writer byte for byte.
/// </summary>
/// <remarks>
/// <para>
/// The one pair is <see cref="KnownOffset"/> (US5 scenario 3): two record sets whose only difference is one
/// vehicle offset by 0.03 m in position and 0.5 degrees in orientation. Both are a 30 Hz trajectory of
/// <see cref="KnownOffsetStepCount"/> steps after the initial state at step 0 (steps 1 to 45, three 15-step
/// windows), written by <see cref="SyntheticTrajectories"/> with no engine, so each state has an empty version 1
/// part, three vehicles (IDs 1, 2 and 3), no vehicle event, and its two hashes recomputed from its own bytes:
/// </para>
/// <list type="bullet">
/// <item>vehicle 1 upright facing +Z (the identity orientation), driving along +Z at 3.75 m/s;</item>
/// <item>vehicle 2 (<see cref="KnownOffsetVehicle"/>) at a general orientation <c>q_s</c> (a yaw of about 30°,
/// a pitch of about 2° and a roll of about 1°), driving at 6 m/s along heading 30°;</item>
/// <item>vehicle 3 facing +X (a yaw of 90°, each nonzero component <c>(float)Math.Sqrt(0.5)</c>, so its
/// |q|² in double is 0.99999997, not 1), driving along +X at 3.75 m/s.</item>
/// </list>
/// <para>
/// In the browser set, at every step from <see cref="KnownOffsetFirstStep"/> to <see cref="KnownOffsetLastStep"/>
/// (the second window), vehicle 2's position is the server's plus (0.02, 0.01, 0.02) m, added in double before
/// rounding to float, whose length is 0.03 m; and its orientation is <c>q_b</c>, the float nearest
/// <c>q_s</c> ⊗ (0.5° about the body axis (2, 1, 2)/3) that a search over neighbouring floats chose so that
/// the rotation between <c>q_s</c> and <c>q_b</c> is 0.5° within 2e-8° whichever way it is computed:
/// 2·acos(min(1, |q_s·q_b|)) as research R23 writes it, the same with the dot product divided by both norms,
/// and 2·atan2(|v|, |w|) of conj(<c>q_s</c>) ⊗ <c>q_b</c> (both |q|² are 1 within 3e-12). Every other byte of
/// every state is the server's. The positions are within 1.3e-7 m of 0.03 m apart. The orientations are
/// written as their float bits, and every other value is computed with additions and multiplications in double
/// and <see cref="System.Math.Sqrt(double)"/>, which IEEE 754 rounds correctly, so the bytes are the same on every
/// platform.
/// </para>
/// </remarks>
public static class DivergenceFixtures
{
    /// <summary>The pair whose only difference is one vehicle offset by 0.03 m and 0.5° (US5 scenario 3).</summary>
    public const string KnownOffset = "known-offset";

    /// <summary>The server record set's file name after the pair's name.</summary>
    public const string ServerSuffix = ".server.records";

    /// <summary>The browser record set's file name after the pair's name.</summary>
    public const string BrowserSuffix = ".browser.records";

    /// <summary><see cref="KnownOffset"/>'s step rate.</summary>
    public const int KnownOffsetStepHz = 30;

    /// <summary><see cref="KnownOffset"/>'s steps after the initial state at step 0: steps 1 to 45.</summary>
    public const int KnownOffsetStepCount = 45;

    /// <summary>The ID of <see cref="KnownOffset"/>'s offset vehicle.</summary>
    public const uint KnownOffsetVehicle = 2;

    /// <summary>The first step at which <see cref="KnownOffsetVehicle"/> is offset in the browser set.</summary>
    public const uint KnownOffsetFirstStep = 16;

    /// <summary>The last step at which <see cref="KnownOffsetVehicle"/> is offset in the browser set.</summary>
    public const uint KnownOffsetLastStep = 30;

    /// <summary>The position offset's length, metres: |(0.02, 0.01, 0.02)|.</summary>
    public const double KnownOffsetPositionMetres = 0.03;

    /// <summary>The orientation offset, degrees: the rotation between <c>q_s</c> and <c>q_b</c>.</summary>
    public const double KnownOffsetOrientationDegrees = 0.5;

    /// <summary>The position offset added to vehicle 2's centre of mass at the offset steps, metres.</summary>
    private static readonly (double X, double Y, double Z) PositionOffset = (0.02, 0.01, 0.02);

    /// <summary>
    /// <c>q_s</c>, vehicle 2's orientation in both sets: (0.019115347, 0.25862297, 0.0039110654, 0.96578127),
    /// |q|² = 1 − 2.2e-13 in double.
    /// </summary>
    private static readonly (float X, float Y, float Z, float W) ServerOrientation = (
        BitConverter.UInt32BitsToSingle(0x3C9C97CA),
        BitConverter.UInt32BitsToSingle(0x3E846A3B),
        BitConverter.UInt32BitsToSingle(0x3B802865),
        BitConverter.UInt32BitsToSingle(0x3F773D71));

    /// <summary>
    /// <c>q_b</c>, vehicle 2's orientation at the offset steps of the browser set: (0.02267107, 0.25998056,
    /// 0.0059962161, 0.96532905), |q|² = 1 − 1.6e-12 in double, 0.5° from <c>q_s</c>.
    /// </summary>
    private static readonly (float X, float Y, float Z, float W) OffsetOrientation = (
        BitConverter.UInt32BitsToSingle(0x3CB9B8AE),
        BitConverter.UInt32BitsToSingle(0x3E851C2C),
        BitConverter.UInt32BitsToSingle(0x3BC47BE8),
        BitConverter.UInt32BitsToSingle(0x3F771FCE));

    /// <summary>Every committed pair's name, in the order <see cref="Write"/> writes them.</summary>
    public static IReadOnlyList<string> Pairs { get; } = [KnownOffset];

    /// <summary><see cref="KnownOffset"/>'s vehicle IDs, in the states' (ascending) order.</summary>
    public static IReadOnlyList<uint> KnownOffsetVehicles { get; } = [1, 2, 3];

    /// <summary>The committed folder: <c>simcore/vehicles/fixtures/divergence</c>.</summary>
    public static string CommittedDirectory => RepoPaths.Combine("simcore", "vehicles", "fixtures", "divergence");

    /// <summary>The server record set's file name: <c>&lt;pair&gt;.server.records</c>.</summary>
    public static string ServerFile(string pair)
    {
        ArgumentException.ThrowIfNullOrEmpty(pair);
        return pair + ServerSuffix;
    }

    /// <summary>The browser record set's file name: <c>&lt;pair&gt;.browser.records</c>.</summary>
    public static string BrowserFile(string pair)
    {
        ArgumentException.ThrowIfNullOrEmpty(pair);
        return pair + BrowserSuffix;
    }

    /// <summary>
    /// The committed file <c>simcore/vehicles/fixtures/divergence/&lt;fileName&gt;</c>, opened read-only through
    /// <see cref="RepoPaths.ReadAllBytes"/>.
    /// </summary>
    public static byte[] ReadCommitted(string fileName)
    {
        ArgumentException.ThrowIfNullOrEmpty(fileName);
        return RepoPaths.ReadAllBytes("simcore", "vehicles", "fixtures", "divergence", fileName);
    }

    /// <summary>
    /// Writes every pair's two files into <paramref name="directory"/> (created when missing), replacing any file
    /// of the same name: for each name in <see cref="Pairs"/>, <see cref="ServerFile"/> and
    /// <see cref="BrowserFile"/>.
    /// </summary>
    public static void Write(string directory)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        Directory.CreateDirectory(directory);
        var (server, browser) = KnownOffsetPair();
        File.WriteAllBytes(Path.Combine(directory, ServerFile(KnownOffset)), server);
        File.WriteAllBytes(Path.Combine(directory, BrowserFile(KnownOffset)), browser);
    }

    /// <summary><see cref="KnownOffset"/>'s two record sets, built in memory: the bytes <see cref="Write"/> writes.</summary>
    public static (byte[] Server, byte[] Browser) KnownOffsetPair()
    {
        var server = SyntheticTrajectories.Build(KnownOffsetStepHz, KnownOffsetStepCount, k => KnownOffsetFrame(k, offset: false));
        var browser = SyntheticTrajectories.Build(KnownOffsetStepHz, KnownOffsetStepCount, k => KnownOffsetFrame(k, offset: IsOffsetStep((uint)k)));
        return (server.Records, browser.Records);
    }

    /// <summary>Whether <see cref="KnownOffsetVehicle"/> is offset at <paramref name="step"/> in the browser set.</summary>
    public static bool IsOffsetStep(uint step) => step is >= KnownOffsetFirstStep and <= KnownOffsetLastStep;

    /// <summary>The three vehicles at frame <paramref name="k"/> (step k; frame 0 is the initial state).</summary>
    private static IReadOnlyList<VehicleRecord> KnownOffsetFrame(int k, bool offset)
    {
        var heading90 = (float)System.Math.Sqrt(0.5);
        var (dx, dy, dz) = offset ? PositionOffset : (0.0, 0.0, 0.0);
        return
        [
            new VehicleRecord
            {
                Id = 1,
                Position = (-8f, 0.5f, (float)(-6.0 + (0.125 * k))),
                Orientation = SyntheticTrajectories.Identity,
                LinearVelocity = (0f, 0f, 3.75f),
                Wheels = SyntheticTrajectories.Wheels(contact: 1, compression: 0.0625f, spin: 10f),
                LastSequence = (uint)k,
            },
            new VehicleRecord
            {
                Id = KnownOffsetVehicle,
                Position = (
                    (float)(2.0 + (0.1 * k) + dx),
                    (float)(0.5 + dy),
                    (float)(-6.0 + (0.17320508075688773 * k) + dz)),
                Orientation = offset ? OffsetOrientation : ServerOrientation,
                LinearVelocity = (3f, 0f, (float)5.196152422706632),
                Wheels = SyntheticTrajectories.Wheels(contact: 1, compression: 0.0625f, spin: 16f),
                LastSequence = (uint)k,
            },
            new VehicleRecord
            {
                Id = 3,
                Position = ((float)(-20.0 + (0.125 * k)), 0.5f, 12f),
                Orientation = (0f, heading90, 0f, heading90),
                LinearVelocity = (3.75f, 0f, 0f),
                Wheels = SyntheticTrajectories.Wheels(contact: 1, compression: 0.0625f, spin: 10f),
                LastSequence = (uint)k,
            },
        ];
    }
}
