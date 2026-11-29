using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;

namespace MmoEngine.SimCore.Vehicles;

/// <summary>
/// The vehicle config block of version 2 recorded streams and of the browser's <c>LoadVehicleConfig</c>
/// export (specs/016-vehicle-physics-selection/contracts/vehicle-config.md#vehicle-config-block): <c>u16 count</c>,
/// then <c>count</c> entries of <c>{u16 fieldId, u32 valueBits}</c>, little-endian, in strictly ascending
/// field ID, every field of <see cref="VehicleConfigFields.All"/> exactly once. It is 015's entry encoding
/// (<see cref="ConfigBlock"/>) over sections 8 and 9: 2 + 6 · 38 = 230 bytes.
/// </summary>
/// <remarks>
/// As in 015, the block carries every value bit for bit and its decoder checks the structure only: a NaN or a
/// value outside its range decodes, and <see cref="VehicleConfigGuard.Check"/> refuses it, so a stream and a
/// JSON file are refused for the same reasons. Neither method is on the tick path.
/// </remarks>
public static class VehicleConfigBlock
{
    /// <summary>The <c>u16 count</c> before the entries.</summary>
    public const int CountLength = ConfigBlock.CountLength;

    /// <summary>One entry: <c>u16 fieldId</c> and <c>u32 valueBits</c>.</summary>
    public const int EntryLength = ConfigBlock.EntryLength;

    /// <summary>The block's length: 2 + 6 · 38 = 230 bytes.</summary>
    public static int Length { get; } = CountLength + (EntryLength * VehicleConfigFields.All.Length);

    private const string StandaloneFormat = "vehicleconfig";

    /// <summary>
    /// The block of a shape-valid vehicle configuration: one entry per field of
    /// <see cref="VehicleConfigFields.All"/>, in ascending field ID, each value as its bits. Values are not
    /// checked, so an invalid value is carried as it is.
    /// </summary>
    /// <exception cref="ConfigValidationException">
    /// The configuration breaks a shape rule (no half-extents, a wheel count other than 4, a missing wheel or
    /// attachment point), so its fields cannot all be read; the errors are the guard's.
    /// </exception>
    public static byte[] Encode(VehicleConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var shape = VehicleConfigGuard.ShapeErrors(config);
        if (shape.Count != 0)
        {
            throw new ConfigValidationException(shape);
        }

        var fields = VehicleConfigFields.All;
        var block = new byte[Length];
        BinaryPrimitives.WriteUInt16LittleEndian(block, (ushort)fields.Length);
        for (var k = 0; k < fields.Length; k++)
        {
            var entry = block.AsSpan(CountLength + (EntryLength * k));
            BinaryPrimitives.WriteUInt16LittleEndian(entry, fields[k].FieldId);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[2..], fields[k].GetBits(config));
        }

        return block;
    }

    /// <summary>
    /// Decodes a standalone block: format <c>vehicleconfig</c>, offsets from the block's first byte, fields
    /// named without a prefix. It checks the structure completely, in the contract's order, and no value.
    /// <list type="number">
    /// <item><description>The length is <c>2 + 6·count</c>: fewer bytes is <c>Truncated</c> at <c>count</c>, at
    /// the block's end; more is <c>Oversized</c> at <c>count</c>, where the extra bytes start.</description></item>
    /// <item><description>Each <c>entries[k].fieldId</c> is a field of the vehicle rule table, then above the one
    /// before: <c>Inconsistent</c> at the entry.</description></item>
    /// <item><description>Every field is present: a missing field is <c>Inconsistent</c>, named by its rule-table
    /// path (<c>vehicles.wheels[3].attach.z</c>), at the offset where it would sort.</description></item>
    /// </list>
    /// </summary>
    /// <exception cref="CoreFormatException">The block's structure is wrong.</exception>
    public static VehicleConfig Decode(ReadOnlySpan<byte> block) => Decode(block, StandaloneFormat, 0, string.Empty);

    /// <summary>
    /// <see cref="Decode(ReadOnlySpan{byte})"/> with the error's format, the offset of the block's first byte
    /// and the field prefix given: a version 2 stream's block is <c>stream</c>, its file offset, prefix
    /// <c>vehicleConfig.</c>.
    /// </summary>
    /// <exception cref="CoreFormatException">The block's structure is wrong.</exception>
    internal static VehicleConfig Decode(ReadOnlySpan<byte> block, string format, long baseOffset, string fieldPrefix)
    {
        ArgumentNullException.ThrowIfNull(format);
        ArgumentNullException.ThrowIfNull(fieldPrefix);

        // 1. The length is 2 + 6·count.
        if (block.Length < CountLength)
        {
            throw Error(format, FormatErrorCode.Truncated, baseOffset + block.Length, fieldPrefix + "count", FormatDetail.ExpectedLength, CountLength, (ulong)block.Length);
        }

        int count = BinaryPrimitives.ReadUInt16LittleEndian(block);
        var expectedLength = CountLength + (EntryLength * count);
        if (block.Length < expectedLength)
        {
            throw Error(format, FormatErrorCode.Truncated, baseOffset + block.Length, fieldPrefix + "count", FormatDetail.ExpectedLength, (ulong)expectedLength, (ulong)block.Length);
        }

        if (block.Length > expectedLength)
        {
            throw Error(format, FormatErrorCode.Oversized, baseOffset + expectedLength, fieldPrefix + "count", FormatDetail.ExpectedLength, (ulong)expectedLength, (ulong)block.Length);
        }

        // 2. Each fieldId is a field of the table and above the one before.
        var entries = new VehicleConfigField[count];
        var values = new uint[count];
        for (var k = 0; k < count; k++)
        {
            var offset = CountLength + (EntryLength * k);
            var fieldId = BinaryPrimitives.ReadUInt16LittleEndian(block[offset..]);
            if (!VehicleConfigFields.TryFind(fieldId, out var field))
            {
                throw Error(format, FormatErrorCode.Inconsistent, baseOffset + offset, fieldPrefix + EntryPath(k), FormatDetail.UnknownField, fieldId);
            }

            if (k > 0 && fieldId <= entries[k - 1].FieldId)
            {
                throw Error(format, FormatErrorCode.Inconsistent, baseOffset + offset, fieldPrefix + EntryPath(k), FormatDetail.NotAbove, fieldId, entries[k - 1].FieldId);
            }

            entries[k] = field!;
            values[k] = BinaryPrimitives.ReadUInt32LittleEndian(block[(offset + 2)..]);
        }

        // 3. Every field is present. The entries are known and ascending, so they are a subset of the table;
        // the first field that is not the next entry is missing, and would sort at that entry.
        var next = 0;
        foreach (var field in VehicleConfigFields.All)
        {
            if (next < count && entries[next].FieldId == field.FieldId)
            {
                next++;
                continue;
            }

            var offset = CountLength + (EntryLength * next);
            throw Error(format, FormatErrorCode.Inconsistent, baseOffset + offset, fieldPrefix + field.Path, FormatDetail.Missing, field.FieldId);
        }

        // 4. Every value, bit for bit, into a configuration with the half-extents, four wheels and their points.
        var config = Skeleton();
        for (var k = 0; k < count; k++)
        {
            entries[k].SetBits(config, values[k]);
        }

        return config;
    }

    /// <summary>A vehicle configuration with the half-extents and four wheels with attachment points, all values 0.</summary>
    private static VehicleConfig Skeleton()
    {
        var wheels = new List<VehicleWheelConfig?>(VehicleConfigFields.WheelCount);
        for (var i = 0; i < VehicleConfigFields.WheelCount; i++)
        {
            wheels.Add(new VehicleWheelConfig { Attach = new VehicleVectorConfig() });
        }

        return new VehicleConfig { ChassisHalfExtents = new VehicleVectorConfig(), Wheels = wheels };
    }

    private static string EntryPath(int k) => string.Concat("entries[", k.ToString(CultureInfo.InvariantCulture), "].fieldId");

    private static CoreFormatException Error(string format, FormatErrorCode code, long offset, string field, FormatDetail detail, ulong a, ulong b = 0) =>
        new(new FormatError(format, code, offset, field, detail, a, b));
}
