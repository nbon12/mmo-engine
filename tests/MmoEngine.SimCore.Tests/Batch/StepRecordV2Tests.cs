using System.Buffers.Binary;
using System.IO.Hashing;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Tests.Support;

namespace MmoEngine.SimCore.Tests.Batch;

/// <summary>
/// The step record of a version 2 stream (FR-012,
/// specs/016-vehicle-physics-selection/contracts/vehicle-formats.md#step-record-version-2):
/// <c>u32 step | u32 stateLength | state | u64 hash | u64 v1PartHash</c>, little-endian, 24 bytes plus the
/// state, beside 015's 16-byte record, which version 1 streams keep. <c>StepRecord.TryRead</c> reads the
/// layout its caller names (contracts/vehicle-formats.md#api), since a state carries no version: layout 1 is
/// 015's record, layout 2 the version 2 record, and any other layout is an
/// <see cref="ArgumentOutOfRangeException"/>.
/// </summary>
/// <remarks>
/// The states are canonical version 2 states (the worked example's character, then a vehicle) built here
/// with <see cref="BinaryPrimitives"/>; a record never checks its state, so only their length and bytes
/// matter. Every expected record is written here at the contract's offsets, independently of
/// <see cref="StepRecord"/>, so the writer and the reader are each compared with a separate reading of the
/// contract.
/// </remarks>
public sealed class StepRecordV2Tests
{
    /// <summary>A version 2 record's bytes besides the state.</summary>
    private const int OverheadV2 = 24;

    /// <summary>015's record's bytes besides the state.</summary>
    private const int OverheadV1 = 16;

    /// <summary>The worked example's state length, the version 1 part of <see cref="V2State"/>.</summary>
    private const int WorkedExampleLength = 136;

    private const uint FirstStep = 41;

    private const uint SecondStep = 42;

    /// <summary>
    /// The version 2 record (contracts/vehicle-formats.md#step-record-version-2): Given a version 2 state, its
    /// full hash and its version 1 part hash, When <c>StepRecord.Write(step, state, hash, v1PartHash, …)</c>
    /// writes it, Then it reports 24 + <c>stateLength</c> bytes and they are exactly <c>u32 step</c>,
    /// <c>u32 stateLength</c>, the state, <c>u64 hash</c> and <c>u64 v1PartHash</c>, little-endian;
    /// <c>StepRecord.OverheadLengthV2</c> is 24 beside 015's <c>OverheadLength</c> 16; a destination one byte
    /// short is refused with nothing written; and two records of different lengths pack back to back, the
    /// second starting at the first's 24 + <c>stateLength</c>.
    /// </summary>
    [Fact]
    public void Version2RecordIs24PlusStateLengthWithV1PartHash()
    {
        int overheadV2 = StepRecord.OverheadLengthV2;
        int overheadV1 = StepRecord.OverheadLength;
        Assert.Equal(OverheadV2, overheadV2);
        Assert.Equal(OverheadV1, overheadV1);
        var state = V2State(0, 64f);
        var hash = XxHash64.HashToUInt64(state, 0);
        var v1PartHash = XxHash64.HashToUInt64(state.AsSpan(0, WorkedExampleLength), 0);
        Assert.NotEqual(hash, v1PartHash);

        var record = new byte[OverheadV2 + state.Length];
        Assert.True(
            StepRecord.Write(FirstStep, state, hash, v1PartHash, record, out var written),
            $"Write refused a {record.Length}-byte destination for a {state.Length}-byte state");

        Assert.Equal(OverheadV2 + state.Length, written);
        Assert.Equal(Convert.ToHexString(ExpectedRecordV2(FirstStep, state, hash, v1PartHash)), Convert.ToHexString(record));
        Assert.Equal(FirstStep, BinaryPrimitives.ReadUInt32LittleEndian(record));
        Assert.Equal((uint)state.Length, BinaryPrimitives.ReadUInt32LittleEndian(record.AsSpan(4)));
        Assert.Equal(state, record[8..(8 + state.Length)]);
        Assert.Equal(hash, BinaryPrimitives.ReadUInt64LittleEndian(record.AsSpan(8 + state.Length)));
        Assert.Equal(v1PartHash, BinaryPrimitives.ReadUInt64LittleEndian(record.AsSpan(16 + state.Length)));

        // One byte short: refused, and no partial record is left in the destination.
        var tooShort = new byte[OverheadV2 + state.Length - 1];
        Assert.False(StepRecord.Write(FirstStep, state, hash, v1PartHash, tooShort, out var refusedLength), "Write accepted a destination one byte short");
        Assert.Equal(0, refusedLength);
        Assert.Equal(new byte[tooShort.Length], tooShort);

        // Two records of different lengths back to back, as in a version 2 stream's .records file.
        var second = TwoVehicleState();
        var secondHash = XxHash64.HashToUInt64(second, 0);
        var secondV1PartHash = XxHash64.HashToUInt64(second.AsSpan(0, WorkedExampleLength), 0);
        var packed = new byte[OverheadV2 + state.Length + OverheadV2 + second.Length];
        Assert.True(StepRecord.Write(FirstStep, state, hash, v1PartHash, packed, out var firstLength), "Write refused the first record");
        Assert.True(StepRecord.Write(SecondStep, second, secondHash, secondV1PartHash, packed.AsSpan(firstLength), out var secondLength), "Write refused the second record");
        Assert.Equal(OverheadV2 + state.Length, firstLength);
        Assert.Equal(OverheadV2 + second.Length, secondLength);
        byte[] expectedPacked = [.. ExpectedRecordV2(FirstStep, state, hash, v1PartHash), .. ExpectedRecordV2(SecondStep, second, secondHash, secondV1PartHash)];
        Assert.Equal(Convert.ToHexString(expectedPacked), Convert.ToHexString(packed));
    }

    /// <summary>
    /// contracts/vehicle-formats.md#api: Given two layout 2 records packed back to back, When
    /// <c>StepRecord.TryRead(source, 2, …)</c> walks them, Then each gives its step, a view of its state, its
    /// full hash, its version 1 part hash and its length 24 + <c>stateLength</c>, and a layout 2 record cut off
    /// inside its <c>v1PartHash</c> is refused with every out value at its default. Given 015's records, When
    /// they are read with layout 1, Then each gives what 015's <c>TryRead</c> gives (its step, state, hash and
    /// 16 + <c>stateLength</c>) and a version 1 part hash of 0. The caller's layout decides: a layout 2 record
    /// read with layout 1 is read as 015's record, ending after its hash. And a layout of 0 or 3 is an
    /// <see cref="ArgumentOutOfRangeException"/> naming <c>layout</c>.
    /// </summary>
    [Fact]
    public void TryReadReadsTheLayoutItIsGiven()
    {
        var first = V2State(0, 64f);
        var second = TwoVehicleState();
        var firstHash = XxHash64.HashToUInt64(first, 0);
        var secondHash = XxHash64.HashToUInt64(second, 0);
        const ulong firstV1PartHash = 0x0123456789abcdefUL;
        const ulong secondV1PartHash = 0xfedcba9876543210UL;
        byte[] packedV2 =
        [
            .. ExpectedRecordV2(FirstStep, first, firstHash, firstV1PartHash),
            .. ExpectedRecordV2(SecondStep, second, secondHash, secondV1PartHash),
        ];

        // Layout 2: both records, then the end.
        Assert.True(StepRecord.TryRead(packedV2, 2, out var step, out var state, out var hash, out var v1PartHash, out var length), "TryRead refused the first layout 2 record");
        Assert.Equal(FirstStep, step);
        Assert.Equal(first, state.ToArray());
        Assert.Equal(firstHash, hash);
        Assert.Equal(firstV1PartHash, v1PartHash);
        Assert.Equal(OverheadV2 + first.Length, length);
        Assert.True(StepRecord.TryRead(packedV2.AsSpan(length), 2, out step, out state, out hash, out v1PartHash, out var secondLength), "TryRead refused the second layout 2 record");
        Assert.Equal(SecondStep, step);
        Assert.Equal(second, state.ToArray());
        Assert.Equal(secondHash, hash);
        Assert.Equal(secondV1PartHash, v1PartHash);
        Assert.Equal(OverheadV2 + second.Length, secondLength);
        Assert.Equal(packedV2.Length, length + secondLength);

        // A layout 2 record cut off inside its v1PartHash is not a whole record.
        var cut = packedV2.AsSpan(0, OverheadV2 + first.Length - 1).ToArray();
        Assert.False(StepRecord.TryRead(cut, 2, out step, out state, out hash, out v1PartHash, out length), "TryRead accepted a layout 2 record one byte short");
        Assert.Equal(0u, step);
        Assert.True(state.IsEmpty, "a refused read gave a state");
        Assert.Equal(0UL, hash);
        Assert.Equal(0UL, v1PartHash);
        Assert.Equal(0, length);

        // Layout 1: 015's records, read with the layout and with 015's TryRead alike.
        var workedExample = TestStates.WorkedExample;
        var workedExampleHash = XxHash64.HashToUInt64(workedExample, 0);
        byte[] packedV1 =
        [
            .. ExpectedRecordV1(FirstStep, workedExample, workedExampleHash),
            .. ExpectedRecordV1(SecondStep, first, firstHash),
        ];
        var offset = 0;
        foreach (var (expectedStep, expectedState, expectedHash) in new[] { (FirstStep, workedExample, workedExampleHash), (SecondStep, first, firstHash) })
        {
            Assert.True(StepRecord.TryRead(packedV1.AsSpan(offset), 1, out step, out state, out hash, out v1PartHash, out length), $"TryRead refused the layout 1 record at offset {offset}");
            Assert.True(
                StepRecord.TryRead(packedV1.AsSpan(offset), out var step015, out var state015, out var hash015, out var length015),
                $"015's TryRead refused the record at offset {offset}");
            Assert.Equal(expectedStep, step);
            Assert.Equal(expectedState, state.ToArray());
            Assert.Equal(expectedHash, hash);
            Assert.Equal(0UL, v1PartHash);
            Assert.Equal(OverheadV1 + expectedState.Length, length);
            Assert.Equal(step015, step);
            Assert.Equal(state015.ToArray(), state.ToArray());
            Assert.Equal(hash015, hash);
            Assert.Equal(length015, length);
            offset += length;
        }

        Assert.Equal(packedV1.Length, offset);

        // The caller's layout decides: a layout 2 record read as layout 1 ends after its hash.
        Assert.True(StepRecord.TryRead(packedV2, 1, out step, out state, out hash, out v1PartHash, out length), "TryRead refused a layout 2 record read as layout 1");
        Assert.Equal(FirstStep, step);
        Assert.Equal(first, state.ToArray());
        Assert.Equal(firstHash, hash);
        Assert.Equal(0UL, v1PartHash);
        Assert.Equal(OverheadV1 + first.Length, length);

        foreach (var layout in new[] { 0, 3 })
        {
            var thrown = Assert.Throws<ArgumentOutOfRangeException>(() => StepRecord.TryRead(packedV2, layout, out _, out _, out _, out _, out _));
            Assert.Equal("layout", thrown.ParamName);
        }
    }

    /// <summary>A layout 2 record, written at the contract's offsets.</summary>
    private static byte[] ExpectedRecordV2(uint step, byte[] state, ulong hash, ulong v1PartHash)
    {
        var record = new byte[OverheadV2 + state.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(record, step);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(4), (uint)state.Length);
        state.CopyTo(record, 8);
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(8 + state.Length), hash);
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(16 + state.Length), v1PartHash);
        return record;
    }

    /// <summary>015's layout 1 record, written at contracts/state-serialization.md#step-record's offsets.</summary>
    private static byte[] ExpectedRecordV1(uint step, byte[] state, ulong hash)
    {
        var record = new byte[OverheadV1 + state.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(record, step);
        BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(4), (uint)state.Length);
        state.CopyTo(record, 8);
        BinaryPrimitives.WriteUInt64LittleEndian(record.AsSpan(8 + state.Length), hash);
        return record;
    }

    /// <summary>
    /// A version 2 state: the worked example as the version 1 part, then one vehicle (ID 1 at
    /// (<paramref name="x"/>, 0.85, 28), upright, every wheel at 0.109 m compression and in contact) and the
    /// two zero vehicle event counts; <paramref name="extraVehicles"/> more vehicles follow it.
    /// </summary>
    private static byte[] V2State(int extraVehicles, float x)
    {
        var vehicles = 1 + extraVehicles;
        var state = new byte[WorkedExampleLength + 2 + (112 * vehicles) + 4];
        TestStates.WorkedExample.CopyTo(state, 0);
        BinaryPrimitives.WriteUInt16LittleEndian(state.AsSpan(WorkedExampleLength), (ushort)vehicles);
        for (var v = 0; v < vehicles; v++)
        {
            var record = state.AsSpan(WorkedExampleLength + 2 + (112 * v), 112);
            BinaryPrimitives.WriteUInt32LittleEndian(record, (uint)(1 + v));
            BinaryPrimitives.WriteSingleLittleEndian(record[4..], x + (6f * v));
            BinaryPrimitives.WriteSingleLittleEndian(record[8..], 0.85f);
            BinaryPrimitives.WriteSingleLittleEndian(record[12..], 28f);
            BinaryPrimitives.WriteSingleLittleEndian(record[28..], 1f);
            for (var w = 0; w < 4; w++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(record[(56 + (13 * w) + 8)..], 0.109f);
                record[56 + (13 * w) + 12] = 1;
            }
        }

        return state;
    }

    /// <summary><see cref="V2State"/> with two vehicles, 112 bytes longer than the one-vehicle state.</summary>
    private static byte[] TwoVehicleState() => V2State(1, 70f);
}
