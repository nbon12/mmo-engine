using System.Buffers.Binary;
using System.IO.Hashing;

namespace MmoEngine.SimCore.Vehicles.Tests.Support;

/// <summary>
/// Byte-level edits of encoded version 2 recorded streams
/// (contracts/vehicle-formats.md#recorded-stream-version-2), written from the contract and independent of
/// <c>RecordedStream</c>, as 015's <c>StreamBytes</c> is for version 1. A test builds the input-fault
/// streams of US1 scenario 8 and the <c>StreamNotComparable</c> row (<c>stale-expected-hash</c>,
/// <c>other-identity-stream</c>) with them, at test time, from the committed
/// <c>simcore/vehicles/streams/fixture/flat-accel-30hz.mmrs</c> into a temporary directory; none is
/// committed. Every member leaves its argument unchanged, and every edit returns a copy with the trailer
/// recomputed as the XxHash64 (seed 0) of every byte before it (the contract's <c>fixChecksum</c>).
/// </summary>
public static class VehicleStreamBytes
{
    /// <summary>The version 2 header's length.</summary>
    public const int HeaderLength = 116;

    /// <summary>The header's <c>engineFingerprint</c> offset.</summary>
    public const int EngineFingerprintOffset = 56;

    private const int TrailerLength = 8;
    private const int VersionOffset = 4;
    private const int HeaderLengthOffset = 6;
    private const int StepCountOffset = 64;
    private const int ConfigLengthOffset = 92;
    private const int VehicleConfigLengthOffset = 96;
    private const int InitialStateLengthOffset = 100;
    private const int StepsLengthOffset = 104;
    private const int FileLengthOffset = 108;

    /// <summary>A step entry's <c>u32 step</c> and <c>u8 commandCount</c>.</summary>
    private const int EntryHeadLength = 5;

    /// <summary>A character command's <c>u8 characterIndex</c> and its 17-byte input command.</summary>
    private const int CommandLength = 18;

    /// <summary>The <c>u16 vehicleCommandCount</c>.</summary>
    private const int VehicleCountLength = 2;

    /// <summary>A vehicle command's <c>u16 vehicleIndex</c> and its 17-byte input command.</summary>
    private const int VehicleCommandLength = 19;

    private const int HashLength = 8;

    /// <summary>The file's checksum: its last 8 bytes, little-endian.</summary>
    /// <exception cref="ArgumentException">The file is shorter than 8 bytes.</exception>
    public static ulong Trailer(ReadOnlySpan<byte> file)
    {
        if (file.Length < TrailerLength)
        {
            throw new ArgumentException($"A {file.Length}-byte file has no {TrailerLength}-byte trailer.", nameof(file));
        }

        return BinaryPrimitives.ReadUInt64LittleEndian(file[^TrailerLength..]);
    }

    /// <summary>The header's <c>engineFingerprint</c>.</summary>
    /// <exception cref="ArgumentException">The stream is not version 2, or its header's lengths do not match the file.</exception>
    public static ulong EngineFingerprint(byte[] stream)
    {
        Blocks(stream);
        return BinaryPrimitives.ReadUInt64LittleEndian(stream.AsSpan(EngineFingerprintOffset));
    }

    /// <summary>The <c>step</c> of <c>steps[stepIndex]</c>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stepIndex"/> is negative or not below <c>stepCount</c>.</exception>
    /// <exception cref="ArgumentException">The stream is not version 2, its header's lengths do not match the file, or the entries run past the steps block.</exception>
    public static uint StepNumber(byte[] stream, int stepIndex) =>
        BinaryPrimitives.ReadUInt32LittleEndian(stream.AsSpan((int)Entry(stream, stepIndex).Start));

    /// <summary>The <c>expectedHash</c> of <c>steps[stepIndex]</c>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stepIndex"/> is negative or not below <c>stepCount</c>.</exception>
    /// <exception cref="ArgumentException">The stream is not version 2, its header's lengths do not match the file, or the entries run past the steps block.</exception>
    public static ulong ExpectedHash(byte[] stream, int stepIndex) =>
        BinaryPrimitives.ReadUInt64LittleEndian(stream.AsSpan((int)Entry(stream, stepIndex).HashOffset));

    /// <summary>The <c>expectedV1PartHash</c> of <c>steps[stepIndex]</c>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stepIndex"/> is negative or not below <c>stepCount</c>.</exception>
    /// <exception cref="ArgumentException">The stream is not version 2, its header's lengths do not match the file, or the entries run past the steps block.</exception>
    public static ulong ExpectedV1PartHash(byte[] stream, int stepIndex) =>
        BinaryPrimitives.ReadUInt64LittleEndian(stream.AsSpan((int)Entry(stream, stepIndex).HashOffset + HashLength));

    /// <summary>
    /// The index of the entry whose <c>step</c> is <paramref name="step"/>; a stream's entries are
    /// S₀ + 1, S₀ + 2, … in order.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">No entry has that step.</exception>
    public static int StepIndex(byte[] stream, uint step)
    {
        var (_, _, stepCount) = Blocks(stream);
        for (var i = 0; i < stepCount; i++)
        {
            if (StepNumber(stream, i) == step)
            {
                return i;
            }
        }

        throw new ArgumentOutOfRangeException(nameof(step), step, $"No step entry of the stream has step {step}.");
    }

    /// <summary>
    /// A copy of <paramref name="stream"/> with <c>steps[stepIndex].expectedHash</c> set to
    /// <paramref name="hash"/> and the trailer recomputed.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stepIndex"/> is negative or not below <c>stepCount</c>.</exception>
    /// <exception cref="ArgumentException">The stream is not version 2, its header's lengths do not match the file, or the entries run past the steps block.</exception>
    public static byte[] WithExpectedHash(byte[] stream, int stepIndex, ulong hash)
    {
        var (_, hashOffset) = Entry(stream, stepIndex);
        return WithUInt64(stream, hashOffset, hash);
    }

    /// <summary>
    /// A copy of <paramref name="stream"/> with <c>steps[stepIndex].expectedV1PartHash</c> set to
    /// <paramref name="hash"/> and the trailer recomputed.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stepIndex"/> is negative or not below <c>stepCount</c>.</exception>
    /// <exception cref="ArgumentException">The stream is not version 2, its header's lengths do not match the file, or the entries run past the steps block.</exception>
    public static byte[] WithExpectedV1PartHash(byte[] stream, int stepIndex, ulong hash)
    {
        var (_, hashOffset) = Entry(stream, stepIndex);
        return WithUInt64(stream, hashOffset + HashLength, hash);
    }

    /// <summary>
    /// A copy of <paramref name="stream"/> with the header's <c>engineFingerprint</c> (offset 56) set to
    /// <paramref name="fingerprint"/> and the trailer recomputed.
    /// </summary>
    /// <exception cref="ArgumentException">The stream is not version 2, or its header's lengths do not match the file.</exception>
    public static byte[] WithEngineFingerprint(byte[] stream, ulong fingerprint)
    {
        Blocks(stream);
        return WithUInt64(stream, EngineFingerprintOffset, fingerprint);
    }

    /// <summary>
    /// The steps block's start and end and the header's <c>stepCount</c>, after checking that the stream is
    /// version 2 with a 116-byte header and that its block lengths and <c>fileLength</c> match the file:
    /// <c>fileLength = 116 + configLength + vehicleConfigLength + initialStateLength + stepsLength + 8</c>.
    /// </summary>
    private static (long Start, long End, uint StepCount) Blocks(byte[] stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (stream.Length < HeaderLength + TrailerLength)
        {
            throw new ArgumentException($"A {stream.Length}-byte file is shorter than a version 2 header and a trailer.", nameof(stream));
        }

        var header = stream.AsSpan(0, HeaderLength);
        var version = BinaryPrimitives.ReadUInt16LittleEndian(header[VersionOffset..]);
        var headerLength = BinaryPrimitives.ReadUInt16LittleEndian(header[HeaderLengthOffset..]);
        if (version != 2 || headerLength != HeaderLength)
        {
            throw new ArgumentException(
                $"The stream is version {version} with a {headerLength}-byte header; these edits are for version 2 with a {HeaderLength}-byte header.",
                nameof(stream));
        }

        long configLength = BinaryPrimitives.ReadUInt32LittleEndian(header[ConfigLengthOffset..]);
        long vehicleConfigLength = BinaryPrimitives.ReadUInt32LittleEndian(header[VehicleConfigLengthOffset..]);
        long initialStateLength = BinaryPrimitives.ReadUInt32LittleEndian(header[InitialStateLengthOffset..]);
        long stepsLength = BinaryPrimitives.ReadUInt32LittleEndian(header[StepsLengthOffset..]);
        var fileLength = BinaryPrimitives.ReadUInt64LittleEndian(header[FileLengthOffset..]);
        var stepsStart = HeaderLength + configLength + vehicleConfigLength + initialStateLength;
        var stepsEnd = stepsStart + stepsLength;
        if (fileLength != (ulong)stream.Length || stepsEnd + TrailerLength != stream.Length)
        {
            throw new ArgumentException(
                $"The header declares fileLength {fileLength} and a steps block ending at {stepsEnd}; the file is {stream.Length} bytes.",
                nameof(stream));
        }

        return (stepsStart, stepsEnd, BinaryPrimitives.ReadUInt32LittleEndian(header[StepCountOffset..]));
    }

    /// <summary>
    /// Entry <paramref name="stepIndex"/>'s start (its <c>step</c> field) and its <c>expectedHash</c>'s
    /// offset, walking the steps block entry by entry (23 + 18·C + 19·V bytes each).
    /// </summary>
    private static (long Start, long HashOffset) Entry(byte[] stream, int stepIndex)
    {
        var (stepsStart, stepsEnd, stepCount) = Blocks(stream);
        ArgumentOutOfRangeException.ThrowIfNegative(stepIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)stepIndex, stepCount, nameof(stepIndex));

        var entry = stepsStart;
        for (var i = 0; ; i++)
        {
            if (entry + EntryHeadLength > stepsEnd)
            {
                throw new ArgumentException($"steps[{i}] starts at {entry}, past the steps block's end {stepsEnd}.", nameof(stream));
            }

            var vehicleCountOffset = entry + EntryHeadLength + (CommandLength * stream[entry + 4]);
            if (vehicleCountOffset + VehicleCountLength > stepsEnd)
            {
                throw new ArgumentException($"steps[{i}].vehicleCommandCount runs past the steps block's end {stepsEnd}.", nameof(stream));
            }

            var vehicleCommands = BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan((int)vehicleCountOffset));
            var hashOffset = vehicleCountOffset + VehicleCountLength + (VehicleCommandLength * vehicleCommands);
            if (hashOffset + (2 * HashLength) > stepsEnd)
            {
                throw new ArgumentException($"steps[{i}] runs past the steps block's end {stepsEnd}.", nameof(stream));
            }

            if (i == stepIndex)
            {
                return (entry, hashOffset);
            }

            entry = hashOffset + (2 * HashLength);
        }
    }

    private static byte[] WithUInt64(byte[] stream, long offset, ulong value)
    {
        var copy = (byte[])stream.Clone();
        BinaryPrimitives.WriteUInt64LittleEndian(copy.AsSpan((int)offset, HashLength), value);
        return FixTrailer(copy);
    }

    /// <summary><paramref name="copy"/> with its trailer rewritten as the XxHash64 (seed 0) of every byte before it.</summary>
    private static byte[] FixTrailer(byte[] copy)
    {
        var trailer = copy.Length - TrailerLength;
        BinaryPrimitives.WriteUInt64LittleEndian(copy.AsSpan(trailer), XxHash64.HashToUInt64(copy.AsSpan(0, trailer), 0));
        return copy;
    }
}
