using System.Buffers.Binary;
using System.IO.Hashing;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Tests.Formats;

/// <summary>
/// US7 scenario 7 (FR-012; contracts/vehicle-formats.md#step-record-version-2 and
/// #canonicalisation-hashes-and-loading, research R6): a version 2 stream's step records carry two hashes, the full
/// state hash and the XxHash64 of the state's version 1 part; characters and vehicles do not interact in this slice,
/// so each step's version 1 part hash equals the full hash the same stream gives as a version 1 stream with its
/// vehicles removed.
/// </summary>
/// <remarks>
/// The committed <c>simcore/vehicles/streams/&lt;engine&gt;/&lt;stream&gt;.mmrs</c> and
/// <c>simcore/vehicles/content/vehicle-world.mmcd</c> are read only, through <see cref="RepoPaths"/>; the engine's
/// factory comes from the engine catalog with the committed pin file. The version 1 stream is built in memory from the
/// version 2 stream's own header fields, configuration, initial state's version 1 part and character commands, and is
/// never written to disk. Hashes are recomputed independently with <see cref="XxHash64"/> (seed 0).
/// </remarks>
public sealed class V1PartHashTests
{
    private const int Layout1 = 1;

    private const int Layout2 = 2;

    /// <summary>A layout 1 record's overhead: <c>u32 step | u32 stateLength</c> and <c>u64 hash</c>.</summary>
    private const int Layout1Overhead = 16;

    /// <summary>A layout 2 record's overhead: layout 1's and <c>u64 v1PartHash</c>.</summary>
    private const int Layout2Overhead = 24;

    /// <summary><c>characters-and-vehicles</c>' two characters (VehicleScenarioCatalog).</summary>
    private const int ExpectedCharacters = 2;

    /// <summary><c>characters-and-vehicles</c>' two vehicles (VehicleScenarioCatalog).</summary>
    private const int ExpectedVehicles = 2;

    /// <summary>
    /// US7 scenario 7 ("Given a version 2 stream with characters and vehicles, When it is stepped, Then each step's
    /// record carries two hashes: the full state hash, and the hash of the state's version 1 part (FR-012).
    /// Characters and vehicles do not interact in this slice, so the version 1 part hash equals the hash that the same
    /// stream gives with its vehicles removed"). Given the engine's committed <paramref name="stream"/>, a version 2
    /// stream with two characters and two vehicles over <c>vehicle-world.mmcd</c>, When it is run with
    /// <c>StreamRunner.Run(stream, vehicle-world.mmcd, factory)</c>, Then there is one whole layout 2 record per
    /// recorded step, in step order, each <c>24 + stateLength</c> bytes, whose <c>hash</c> is the XxHash64 of its
    /// whole state and the step's <c>expectedHash</c>, and whose <c>v1PartHash</c> is the XxHash64 of the state's
    /// first P bytes (P from the state's own counts) and the step's <c>expectedV1PartHash</c>, the two hashes
    /// differing. And When the same stream with its vehicles removed (a version 1 stream with the same rules
    /// revision, step rate, seed, match salt, collision checksum and configuration, the initial state's version 1
    /// part and the same character commands) is run with 015's <c>StreamRunner.Run(stream, collisionFile)</c>, Then
    /// it gives one whole layout 1 record per step with the same step numbers, each state equal byte for byte to the
    /// version 2 state's version 1 part, and each full <c>hash</c> equal to the version 2 record's <c>v1PartHash</c>.
    /// </summary>
    [Theory]
    [InlineData(EngineCatalog.Fixture, "characters-and-vehicles")]
    public void TheVersion1PartHashEqualsTheStreamWithItsVehiclesRemoved(string engine, string stream)
    {
        var bytes = RepoPaths.ReadAllBytes("simcore", "vehicles", "streams", engine, stream + ".mmrs");
        var collision = RepoPaths.ReadAllBytes("simcore", "vehicles", "content", "vehicle-world.mmcd");
        var recorded = RecordedStream.Decode(bytes);
        Assert.Equal(RecordedStream.FormatVersion, recorded.Version);
        Assert.Equal(ExpectedCharacters, recorded.CharacterCount);
        Assert.Equal(ExpectedVehicles, recorded.VehicleCount);
        Assert.Equal(CollisionFile.Decode(collision).Checksum, recorded.CollisionChecksum);
        Assert.NotEmpty(recorded.Steps);

        var withVehicles = Records(StreamRunner.Run(bytes, collision, EngineCatalog.Create(engine, RepoPaths.Root)), Layout2, $"{stream} as recorded");

        Assert.Equal(recorded.Steps.Count, withVehicles.Count);
        for (var i = 0; i < withVehicles.Count; i++)
        {
            var record = withVehicles[i];
            var expected = recorded.Steps[i];
            Assert.Equal(expected.Step, record.Step);
            Assert.Equal(Layout2Overhead + record.State.Length, record.Length);
            var v1PartLength = StateSerializer.V1PartLength(record.State);
            Assert.True(
                v1PartLength < record.State.Length,
                $"{stream} step {record.Step}: the state's version 1 part is {v1PartLength} of its {record.State.Length} bytes; the vehicle part must follow it");
            Assert.Equal(ExpectedVehicles, BinaryPrimitives.ReadUInt16LittleEndian(record.State.AsSpan(v1PartLength)));
            Assert.Equal(XxHash64.HashToUInt64(record.State, 0), record.Hash);
            Assert.Equal(expected.ExpectedHash, record.Hash);
            Assert.Equal(XxHash64.HashToUInt64(record.State.AsSpan(0, v1PartLength), 0), record.V1PartHash);
            Assert.Equal(expected.ExpectedV1PartHash, record.V1PartHash);
            Assert.NotEqual(record.Hash, record.V1PartHash);
        }

        var withoutVehicles = WithoutVehicles(recorded);
        var encoded = withoutVehicles.Encode();
        Assert.Equal(RecordedStream.FormatVersionV1, BinaryPrimitives.ReadUInt16LittleEndian(encoded.AsSpan(RecordedStream.Magic.Length)));

        var version1 = Records(StreamRunner.Run(encoded, collision), Layout1, $"{stream} with its vehicles removed");

        Assert.Equal(withVehicles.Count, version1.Count);
        for (var i = 0; i < version1.Count; i++)
        {
            var v2 = withVehicles[i];
            var v1 = version1[i];
            Assert.Equal(v2.Step, v1.Step);
            Assert.Equal(Layout1Overhead + v1.State.Length, v1.Length);
            var v1PartLength = StateSerializer.V1PartLength(v2.State);
            Assert.True(
                v2.State.AsSpan(0, v1PartLength).SequenceEqual(v1.State),
                $"{stream} step {v2.Step}: the version 1 run's state ({v1.State.Length} bytes) is not the version 2 state's version 1 part ({v1PartLength} bytes) byte for byte");
            Assert.Equal(XxHash64.HashToUInt64(v1.State, 0), v1.Hash);
            Assert.Equal(v2.V1PartHash, v1.Hash);
        }
    }

    /// <summary>
    /// <paramref name="recorded"/> with its vehicles removed: a version 1 stream with its rules revision, step rate,
    /// seed, match salt, collision checksum and configuration, its initial state's version 1 part, and each step's
    /// character commands with that step's <c>expectedV1PartHash</c> as the expected hash.
    /// </summary>
    private static RecordedStream WithoutVehicles(RecordedStream recorded)
    {
        var initial = recorded.InitialState.Span;
        var v1Part = initial[..StateSerializer.V1PartLength(initial)].ToArray();
        var steps = recorded.Steps.Select(step => new RecordedStep(step.Step, step.Commands, step.ExpectedV1PartHash)).ToArray();
        return new RecordedStream(
            recorded.RulesRevision,
            recorded.StepHz,
            recorded.Seed,
            recorded.MatchSalt,
            recorded.CollisionChecksum,
            recorded.Config,
            v1Part,
            steps);
    }

    /// <summary>Every record of <paramref name="layout"/> in <paramref name="records"/>, which must fill the bytes exactly.</summary>
    private static List<Record> Records(byte[] records, int layout, string what)
    {
        var list = new List<Record>();
        var offset = 0;
        while (offset < records.Length)
        {
            var whole = StepRecord.TryRead(records.AsSpan(offset), layout, out var step, out var state, out var hash, out var v1PartHash, out var length);
            Assert.True(whole, $"{what}: the bytes at {offset} are not a whole layout {layout} record");
            list.Add(new Record(step, state.ToArray(), hash, v1PartHash, length));
            offset += length;
        }

        return list;
    }

    /// <summary>One step record: its step, state, full hash, version 1 part hash (0 in layout 1) and whole length.</summary>
    private sealed record Record(uint Step, byte[] State, ulong Hash, ulong V1PartHash, int Length);
}
