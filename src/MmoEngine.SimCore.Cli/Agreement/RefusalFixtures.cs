using System.Buffers.Binary;
using System.Globalization;
using System.IO.Hashing;
using MmoEngine.SimCore.Formats;

namespace MmoEngine.SimCore.Cli.Agreement;

/// <summary>
/// The refusal fixtures of the agreement work directory (US2 scenario 5, US6 scenarios 2 and 5;
/// specs/015-shared-simulation-core/contracts/simcore-cli.md#manifestjson): streams every build must refuse
/// before step 0, each with the text its error message must contain. <c>unsupported-version</c> is
/// flat-run-30hz with its <c>u16 version</c> set to one past the newest the reader supports (3 since 016, which
/// made version 2 decode; specs/016-vehicle-physics-selection/contracts/vehicle-formats.md#golden-fixtures,
/// "Moved"); <c>rules-revision</c> is
/// flat-run-30hz with its <c>u32 rulesRevision</c> raised by one and its trailer rewritten, so it decodes
/// and is refused when opened; <c>collision-missing</c> pairs flat-run-30hz with
/// <see cref="SmallCollisionFile"/>, whose checksum it does not name.
/// </summary>
/// <remarks>
/// A manifest version 2 work directory (016, specs/016-vehicle-physics-selection/contracts/vehicles-cli.md#manifest-version-2,
/// <c>refusals[]</c>) builds five refusals from the version 2 stream <c>flat-accel-30hz</c>, at the version 2 header's
/// offsets: the same <c>unsupported-version</c> and <c>rules-revision</c>, <c>vehicle-rules-revision</c> (its
/// <c>u32 vehicleRulesRevision</c> at offset 12 raised by one), <c>engine-identity</c> (its <c>u64 engineFingerprint</c>
/// at offset 56 with the lowest bit flipped), each with its trailer rewritten, and <c>collision-missing</c>, refused at
/// the version 2 <c>collisionChecksum</c>'s offset 84.
/// </remarks>
internal static class RefusalFixtures
{
    /// <summary>The refusal of a stream in another format version.</summary>
    public const string UnsupportedVersionName = "unsupported-version";

    /// <summary>The refusal of a stream recorded under another rules revision.</summary>
    public const string RulesRevisionName = "rules-revision";

    /// <summary>The refusal of a stream run without the collision data it names.</summary>
    public const string CollisionMissingName = "collision-missing";

    /// <summary>What a build's refusal of <c>rules-revision</c> must contain.</summary>
    public const string RulesRevisionExpected = "rulesRevision at offset 8";

    /// <summary>What a build's refusal of <c>collision-missing</c> must contain.</summary>
    public const string CollisionMissingExpected = "collisionChecksum at offset 36";

    /// <summary>The refusal of a version 2 stream recorded under another vehicle rules revision (016).</summary>
    public const string VehicleRulesRevisionName = "vehicle-rules-revision";

    /// <summary>The refusal of a version 2 stream recorded with another engine identity (016).</summary>
    public const string EngineIdentityName = "engine-identity";

    /// <summary>What a build's refusal of <c>vehicle-rules-revision</c> must contain.</summary>
    public const string VehicleRulesRevisionExpected = "vehicleRulesRevision at offset 12";

    /// <summary>What a build's refusal of <c>engine-identity</c> must contain.</summary>
    public const string EngineIdentityExpected = "engine at offset 22";

    /// <summary>What a build's refusal of a version 2 <c>collision-missing</c> must contain.</summary>
    public const string CollisionMissingExpectedV2 = "collisionChecksum at offset 84";

    private const int VersionOffset = 4;

    private const int RulesRevisionOffset = 8;

    /// <summary>The version 2 header's <c>u32 vehicleRulesRevision</c>.</summary>
    private const int VehicleRulesRevisionOffset = 12;

    /// <summary>The version 2 header's <c>u64 engineFingerprint</c>.</summary>
    private const int EngineFingerprintOffset = 56;

    private const int TrailerLength = 8;

    /// <summary>
    /// What a build's refusal of <c>unsupported-version</c> must contain: the version found and every version
    /// supported, <c>unsupported version 3; this reader supports versions 1 and 2</c>.
    /// </summary>
    public static string UnsupportedVersionExpected { get; } = string.Create(
        CultureInfo.InvariantCulture,
        $"unsupported version {UnsupportedVersionNumber}; this reader supports versions {RecordedStream.SupportedVersions[0]} and {RecordedStream.SupportedVersions[^1]}");

    /// <summary>The version <c>unsupported-version</c> is written with: one past the newest supported.</summary>
    private static ushort UnsupportedVersionNumber => RecordedStream.FormatVersion + 1;

    /// <summary>
    /// A copy of <paramref name="stream"/> with its <c>u16 version</c> at offset 4 one past the newest version
    /// the reader supports; the trailer is unchanged.
    /// </summary>
    public static byte[] UnsupportedVersion(ReadOnlySpan<byte> stream)
    {
        var copy = stream.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(copy.AsSpan(VersionOffset), UnsupportedVersionNumber);
        return copy;
    }

    /// <summary>
    /// A copy of <paramref name="stream"/> with its <c>u32 rulesRevision</c> at offset 8 one past the core's
    /// and its trailer rewritten as the XxHash64 (seed 0) of every byte before it, so the file decodes.
    /// </summary>
    public static byte[] RulesRevision(ReadOnlySpan<byte> stream)
    {
        var copy = stream.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(RulesRevisionOffset), SimCoreVersion.RulesRevision + 1u);
        return Retrailered(copy);
    }

    /// <summary>
    /// A copy of the version 2 <paramref name="stream"/> with its <c>u32 vehicleRulesRevision</c> at offset 12 one past
    /// the core's and its trailer rewritten, so the file decodes and is refused when opened (016).
    /// </summary>
    public static byte[] VehicleRulesRevision(ReadOnlySpan<byte> stream)
    {
        var copy = stream.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(VehicleRulesRevisionOffset), SimCoreVersion.VehicleRulesRevision + 1u);
        return Retrailered(copy);
    }

    /// <summary>
    /// A copy of the version 2 <paramref name="stream"/> with the lowest bit of its <c>u64 engineFingerprint</c> at
    /// offset 56 flipped and its trailer rewritten, so the file decodes and names another engine identity (016).
    /// </summary>
    public static byte[] EngineIdentity(ReadOnlySpan<byte> stream)
    {
        var copy = stream.ToArray();
        var fingerprint = BinaryPrimitives.ReadUInt64LittleEndian(copy.AsSpan(EngineFingerprintOffset));
        BinaryPrimitives.WriteUInt64LittleEndian(copy.AsSpan(EngineFingerprintOffset), fingerprint ^ 1UL);
        return Retrailered(copy);
    }

    /// <summary><paramref name="copy"/> with its trailer rewritten as the XxHash64 (seed 0) of every byte before it.</summary>
    private static byte[] Retrailered(byte[] copy)
    {
        var body = copy.AsSpan(0, copy.Length - TrailerLength);
        BinaryPrimitives.WriteUInt64LittleEndian(copy.AsSpan(body.Length), XxHash64.HashToUInt64(body));
        return copy;
    }

    /// <summary>
    /// A small heightfield-only collision file: 2 × 2 flat cells (3 × 3 samples at height 0) 1 m apart from
    /// (−1, −1), with 4 m grid cells and no mesh, encoded with <see cref="CollisionFile.Encode"/>.
    /// </summary>
    public static byte[] SmallCollisionFile() =>
        CollisionFile.Encode(new CollisionData(-1f, -1f, 1f, 4f, 3, 3, new float[9], []));
}
