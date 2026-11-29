using System;
using System.Buffers.Binary;

namespace MmoEngine.SimCore.Batch;

/// <summary>
/// One step's record, little-endian, packed back to back with no header and no padding; a reader walks them
/// by <c>stateLength</c>. Layout 1 is 015's <c>u32 step | u32 stateLength | state | u64 hash</c>, 16 bytes plus
/// the state (specs/015-shared-simulation-core/contracts/state-serialization.md#step-record), which version 1
/// streams keep; layout 2 (016) appends <c>u64 v1PartHash</c>, 24 bytes plus the state, the record of every
/// step of a version 2 stream (specs/016-vehicle-physics-selection/contracts/vehicle-formats.md#step-record-version-2).
/// A state carries no version, so the reader names the layout. No method allocates.
/// </summary>
public static class StepRecord
{
    /// <summary>The record's bytes besides the state: <c>step</c>, <c>stateLength</c> and <c>hash</c>.</summary>
    public const int OverheadLength = 16;

    /// <summary>
    /// The bytes a version 2 record (016) adds to its state: <c>u32 step</c>, <c>u32 stateLength</c>,
    /// <c>u64 hash</c> and <c>u64 v1PartHash</c> (contracts/vehicle-formats.md#step-record-version-2).
    /// </summary>
    public const int OverheadLengthV2 = 24;

    /// <summary>015's record, <c>step | stateLength | state | hash</c>.</summary>
    internal const int Layout1 = 1;

    /// <summary>The version 2 record, <c>step | stateLength | state | hash | v1PartHash</c>.</summary>
    internal const int Layout2 = 2;

    private const int StateOffset = 8;

    /// <summary>
    /// Writes the record of <paramref name="step"/>, <paramref name="state"/> and
    /// <paramref name="hash"/> at the start of <paramref name="destination"/>. Returns false and writes
    /// nothing when the destination is shorter than 16 + the state's length.
    /// </summary>
    public static bool Write(uint step, ReadOnlySpan<byte> state, ulong hash, Span<byte> destination, out int written)
    {
        var length = (long)OverheadLength + state.Length;
        if (destination.Length < length)
        {
            written = 0;
            return false;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(destination, step);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[4..], (uint)state.Length);
        state.CopyTo(destination[StateOffset..]);
        BinaryPrimitives.WriteUInt64LittleEndian(destination[(StateOffset + state.Length)..], hash);
        written = (int)length;
        return true;
    }

    /// <summary>
    /// Writes the layout 2 record of <paramref name="step"/>, <paramref name="state"/>, its full hash
    /// <paramref name="hash"/> and its version 1 part hash <paramref name="v1PartHash"/> at the start of
    /// <paramref name="destination"/>. Returns false and writes nothing when the destination is shorter than
    /// 24 + the state's length.
    /// </summary>
    public static bool Write(uint step, ReadOnlySpan<byte> state, ulong hash, ulong v1PartHash, Span<byte> destination, out int written)
    {
        var length = (long)OverheadLengthV2 + state.Length;
        if (destination.Length < length)
        {
            written = 0;
            return false;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(destination, step);
        BinaryPrimitives.WriteUInt32LittleEndian(destination[4..], (uint)state.Length);
        state.CopyTo(destination[StateOffset..]);
        BinaryPrimitives.WriteUInt64LittleEndian(destination[(StateOffset + state.Length)..], hash);
        BinaryPrimitives.WriteUInt64LittleEndian(destination[(StateOffset + state.Length + 8)..], v1PartHash);
        written = (int)length;
        return true;
    }

    /// <summary>
    /// Reads the layout 1 record at the start of <paramref name="source"/>: its step, a view of its state, its
    /// hash and its whole length, which is where the next packed record starts. Returns false, with every out
    /// value at its default, when the source does not hold a whole record.
    /// </summary>
    public static bool TryRead(ReadOnlySpan<byte> source, out uint step, out ReadOnlySpan<byte> state, out ulong hash, out int length) =>
        TryRead(source, Layout1, out step, out state, out hash, out _, out length);

    /// <summary>
    /// Reads the record of <paramref name="layout"/> at the start of <paramref name="source"/>: its step, a view
    /// of its state, its full hash, its version 1 part hash (0 for layout 1, which has none) and its whole
    /// length, 16 or 24 + <c>stateLength</c>, which is where the next packed record starts. Returns false, with
    /// every out value at its default, when the source does not hold a whole record of that layout.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="layout"/> is not 1 or 2.</exception>
    public static bool TryRead(ReadOnlySpan<byte> source, int layout, out uint step, out ReadOnlySpan<byte> state, out ulong hash, out ulong v1PartHash, out int length)
    {
        if (layout is not (Layout1 or Layout2))
        {
            throw new ArgumentOutOfRangeException(nameof(layout), layout, "A step record's layout is 1 (015's record) or 2 (the version 2 record).");
        }

        step = 0;
        state = default;
        hash = 0;
        v1PartHash = 0;
        length = 0;
        var overhead = layout == Layout1 ? OverheadLength : OverheadLengthV2;
        if (source.Length < overhead)
        {
            return false;
        }

        var stateLength = BinaryPrimitives.ReadUInt32LittleEndian(source[4..]);
        var recordLength = overhead + (long)stateLength;
        if (recordLength > source.Length)
        {
            return false;
        }

        step = BinaryPrimitives.ReadUInt32LittleEndian(source);
        state = source.Slice(StateOffset, (int)stateLength);
        hash = BinaryPrimitives.ReadUInt64LittleEndian(source[(StateOffset + (int)stateLength)..]);
        if (layout == Layout2)
        {
            v1PartHash = BinaryPrimitives.ReadUInt64LittleEndian(source[(StateOffset + (int)stateLength + 8)..]);
        }

        length = (int)recordLength;
        return true;
    }
}
