using System.Buffers.Binary;
using System.IO.Hashing;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Tests.Batch;

/// <summary>
/// <see cref="StreamRunner"/>'s one-ulp perturbation on a vehicle stream (SC-004, US2 Independent Test;
/// specs/016-vehicle-physics-selection/contracts/vehicle-formats.md#step-record-version-2, Perturbation): for a
/// version 2 stream that has vehicles, <c>StreamRunner.Run(…, perturbStep)</c> applies
/// <see cref="MathF.BitIncrement"/> to <c>vehicles[0].position.x</c> after that step commits, then recanonicalises,
/// reserialises and rehashes both hashes, and later steps continue from it. The perturbation stream is the
/// fixture engine's committed <c>flat-accel-30hz</c>, step 15; its vehicle drives along +X at x ≥ 40 m, so the
/// bits rise by exactly 1.
/// </summary>
/// <remarks>
/// The committed <c>simcore/vehicles/streams/fixture/flat-accel-30hz.mmrs</c> and
/// <c>simcore/vehicles/content/vehicle-world.mmcd</c> are read only, through <see cref="RepoPaths"/>; the
/// fixture engine's factory comes from the engine catalog with the committed pin file. Records are read in
/// layout 2 (<c>u32 step | u32 stateLength | state | u64 hash | u64 v1PartHash</c>), and hashes are recomputed
/// independently with <see cref="XxHash64"/> (seed 0) over the whole state and over its version 1 part
/// (contracts/vehicle-formats.md#canonicalisation-hashes-and-loading).
/// </remarks>
public sealed class StreamRunnerVehicleTests
{
    private const string FlatAccel30 = "flat-accel-30hz";

    /// <summary>The perturbation's step (contracts/vehicles-cli.md#manifest-version-2, <c>perturbation</c>).</summary>
    private const uint PerturbedStep = 15;

    private const int Layout2 = 2;

    /// <summary><c>vehicles[0].position.x</c>'s offset after the version 1 part: the <c>u16 vehicleCount</c>, then the record's <c>u32 id</c>.</summary>
    private const int VehiclePositionXAfterV1Part = 2 + 4;

    /// <summary>
    /// SC-004 and the US2 Independent Test: Given the fixture engine's committed <c>flat-accel-30hz</c>, When it is
    /// run with <c>StreamRunner.Run(stream, vehicle-world.mmcd, fixture factory)</c> and again with
    /// <c>perturbStep: 15</c>, Then both runs give the same number of whole layout 2 records with the same step
    /// numbers; every record before step 15 is equal byte for byte; at step 15 the perturbed state differs from the
    /// unperturbed one only in the four bytes of <c>vehicles[0].position.x</c>, whose bits are exactly one more;
    /// the perturbed record's <c>hash</c> is the XxHash64 of its own state (so it differs from the unperturbed
    /// record's) and its <c>v1PartHash</c> the XxHash64 of its own version 1 part (the vehicle is outside that part,
    /// so it equals the unperturbed one); and step 16 differs too, because later steps continue from the perturbed
    /// state.
    /// </summary>
    [Fact]
    public void PerturbationChangesOnlyPositionXByOneUlpAtStep15()
    {
        var stream = RepoPaths.ReadAllBytes("simcore", "vehicles", "streams", "fixture", FlatAccel30 + ".mmrs");
        var collision = RepoPaths.ReadAllBytes("simcore", "vehicles", "content", "vehicle-world.mmcd");

        var plain = Records(StreamRunner.Run(stream, collision, FixtureFactory()), "the unperturbed run");
        var perturbed = Records(StreamRunner.Run(stream, collision, FixtureFactory(), perturbStep: (int)PerturbedStep), "the perturbed run");

        Assert.Equal(plain.Count, perturbed.Count);
        Assert.True(plain.Count > PerturbedStep + 1, $"{FlatAccel30} has {plain.Count} steps; the test needs steps {PerturbedStep} and {PerturbedStep + 1}");
        Assert.Equal(plain.Select(record => record.Step), perturbed.Select(record => record.Step));
        var at = plain.FindIndex(record => record.Step == PerturbedStep);
        Assert.True(at >= 0, $"{FlatAccel30} has no step {PerturbedStep}");

        for (var i = 0; i < at; i++)
        {
            Assert.True(
                plain[i].Bytes.AsSpan().SequenceEqual(perturbed[i].Bytes),
                $"step {plain[i].Step}, before the perturbation, differs between the two runs");
        }

        var before = plain[at];
        var after = perturbed[at];
        Assert.Equal(before.State.Length, after.State.Length);
        var v1PartLength = StateSerializer.V1PartLength(after.State);
        Assert.Equal(StateSerializer.V1PartLength(before.State), v1PartLength);
        var offset = v1PartLength + VehiclePositionXAfterV1Part;
        var beforeBits = BinaryPrimitives.ReadUInt32LittleEndian(before.State.AsSpan(offset));
        var afterBits = BinaryPrimitives.ReadUInt32LittleEndian(after.State.AsSpan(offset));
        Assert.True(
            afterBits == beforeBits + 1u,
            $"vehicles[0].position.x at step {PerturbedStep} is 0x{afterBits:X8}, not 0x{beforeBits:X8} + 1");
        var differing = Enumerable.Range(0, before.State.Length).Where(i => before.State[i] != after.State[i]).ToArray();
        Assert.All(
            differing,
            i => Assert.True(i >= offset && i < offset + 4, $"state byte {i} differs at step {PerturbedStep}; only vehicles[0].position.x (bytes {offset} to {offset + 3}) may"));

        Assert.Equal(XxHash64.HashToUInt64(after.State, 0), after.Hash);
        Assert.NotEqual(before.Hash, after.Hash);
        Assert.Equal(XxHash64.HashToUInt64(after.State.AsSpan(0, v1PartLength), 0), after.V1PartHash);
        Assert.Equal(before.V1PartHash, after.V1PartHash);

        Assert.False(
            plain[at + 1].Bytes.AsSpan().SequenceEqual(perturbed[at + 1].Bytes),
            $"step {plain[at + 1].Step} is the same in both runs; it should continue from the perturbed state");
    }

    /// <summary>The fixture engine's server factory, built by the engine catalog from the committed pin file, with no fault.</summary>
    private static IVehicleEngineFactory FixtureFactory() => EngineCatalog.Create(EngineCatalog.Fixture, RepoPaths.Root);

    /// <summary>Every layout 2 record in <paramref name="records"/>, which must fill the bytes exactly.</summary>
    private static List<RecordV2> Records(byte[] records, string what)
    {
        var list = new List<RecordV2>();
        var offset = 0;
        while (offset < records.Length)
        {
            var whole = StepRecord.TryRead(records.AsSpan(offset), Layout2, out var step, out var state, out var hash, out var v1PartHash, out var length);
            Assert.True(whole, $"{what}: the bytes at {offset} are not a whole layout 2 record");
            list.Add(new RecordV2(step, state.ToArray(), hash, v1PartHash, records.AsSpan(offset, length).ToArray()));
            offset += length;
        }

        return list;
    }

    /// <summary>One layout 2 record: its step, state, both hashes and its whole bytes.</summary>
    private sealed record RecordV2(uint Step, byte[] State, ulong Hash, ulong V1PartHash, byte[] Bytes);
}
