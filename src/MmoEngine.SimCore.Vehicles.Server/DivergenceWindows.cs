using System.Buffers.Binary;
using System.Globalization;
using MmoEngine.SimCore.Batch;

namespace MmoEngine.SimCore.Vehicles.Server;

/// <summary>
/// A <c>.windows</c> file of a vehicle work directory (specs/016-vehicle-physics-selection/contracts/vehicles-cli.md#vehicle-work-directory;
/// research R23): per window, <c>u32 startStep | u32 recordCount | records (layout 2)</c>, back to back, the records of
/// one windowed run restarted from the server's state at <c>startStep</c>. The divergence measurement reads a build's
/// windows and the server's (<c>vehicles divergence</c>, tasks.md T111; the selection run's divergence phase, T113).
/// </summary>
public static class DivergenceWindows
{
    /// <summary>A window's head: <c>u32 startStep | u32 recordCount</c>.</summary>
    public const int HeadLength = 8;

    /// <summary>The step record layout of a window's records.</summary>
    private const int RecordLayout = 2;

    /// <summary>
    /// The windows of <paramref name="bytes"/>, in order, each with its records' bytes. As <c>agreement compare</c>
    /// reads them, the file holds at least one window and a window at least one record. A window's records are those of
    /// one run restarted at its start step, so its records are the steps after its start step, in order.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// The bytes are not exactly whole windows of whole layout 2 records: no window at all (an empty file), a head cut
    /// short, a window with no record, a record that runs past the end, or a record whose step is not the next after the
    /// window's start step and the records before it; the message names the window and the byte offset.
    /// </exception>
    public static IReadOnlyList<DivergenceWindow> Read(ReadOnlySpan<byte> bytes)
    {
        var windows = new List<DivergenceWindow>();
        var offset = 0;
        while (offset < bytes.Length)
        {
            if (bytes.Length - offset < HeadLength)
            {
                throw new InvalidDataException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{bytes.Length - offset} bytes at byte {offset} after window {windows.Count} are too few for a window's {HeadLength}-byte head"));
            }

            var startStep = BinaryPrimitives.ReadUInt32LittleEndian(bytes[offset..]);
            var count = BinaryPrimitives.ReadUInt32LittleEndian(bytes[(offset + 4)..]);
            if (count == 0)
            {
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"window {windows.Count}, at byte {offset}, holds no record"));
            }

            var start = offset + HeadLength;
            var end = start;
            for (var i = 0u; i < count; i++)
            {
                if (!StepRecord.TryRead(bytes[end..], RecordLayout, out var step, out _, out _, out _, out var length))
                {
                    throw new InvalidDataException(string.Create(
                        CultureInfo.InvariantCulture,
                        $"window {windows.Count}, at byte {offset}, declares {count} records, but its record {i}, at byte {end}, is not a whole layout {RecordLayout} record"));
                }

                var expected = unchecked(startStep + 1u + i);
                if (step != expected)
                {
                    throw new InvalidDataException(string.Create(
                        CultureInfo.InvariantCulture,
                        $"window {windows.Count}, at byte {offset}, restarts at step {startStep}, but its record {i}, at byte {end}, is step {step}, not step {expected}"));
                }

                end += length;
            }

            windows.Add(new DivergenceWindow(startStep, count, bytes[start..end].ToArray()));
            offset = end;
        }

        return windows.Count > 0
            ? windows
            : throw new InvalidDataException("the file holds no window, so it is not whole windows of whole layout 2 records");
    }

    /// <summary>
    /// Why <paramref name="windows"/> are not the server's records of a stream of <paramref name="steps"/> steps cut into
    /// windows of <paramref name="windowSteps"/> steps from its initial step, or null (contracts/vehicles-cli.md#vehicle-work-directory;
    /// research R23, "the windows tile the stream"): each window starts at the step where the one before it ended, every
    /// window but the last holds <paramref name="windowSteps"/> records and the last at most that many, and the windows hold
    /// <paramref name="steps"/> records in all. <see cref="Read"/> has already checked that each window's records are the
    /// steps after its start step. A file cut short at a window boundary, with a build's cut the same way, would otherwise
    /// be measured over fewer steps than the stream has. No windows, or a <paramref name="steps"/> or
    /// <paramref name="windowSteps"/> that is not positive, is a problem too, since a window holds at least one record.
    /// </summary>
    public static string? TilingProblem(IReadOnlyList<DivergenceWindow> windows, int steps, int windowSteps)
    {
        ArgumentNullException.ThrowIfNull(windows);
        if (windows.Count == 0)
        {
            return "the file holds no window";
        }

        var total = 0L;
        for (var i = 0; i < windows.Count; i++)
        {
            var window = windows[i];
            if (i > 0)
            {
                var previous = windows[i - 1];
                var next = unchecked(previous.StartStep + previous.RecordCount);
                if (window.StartStep != next)
                {
                    return string.Create(
                        CultureInfo.InvariantCulture,
                        $"window {i} restarts at step {window.StartStep}, but window {i - 1} ended at step {next}, so the windows do not tile the stream");
                }
            }

            var last = i == windows.Count - 1;
            if (last ? window.RecordCount > windowSteps : window.RecordCount != windowSteps)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"window {i}, restarted at step {window.StartStep}, holds {window.RecordCount} records; {(last ? "the last window holds at most" : "every window but the last holds")} the stream's {windowSteps} window steps");
            }

            total += window.RecordCount;
        }

        return total == steps
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"the windows hold {total} records; the manifest's stream has {steps} steps");
    }

    /// <summary>
    /// Why <paramref name="build"/>'s windows cannot be measured against <paramref name="server"/>'s, or null: the two
    /// must hold the same number of windows, each restarted at the same step with the same number of records, so that
    /// every build record has the server's record of its step.
    /// </summary>
    public static string? HeadsProblem(IReadOnlyList<DivergenceWindow> server, IReadOnlyList<DivergenceWindow> build)
    {
        ArgumentNullException.ThrowIfNull(server);
        ArgumentNullException.ThrowIfNull(build);
        for (var i = 0; i < System.Math.Min(server.Count, build.Count); i++)
        {
            if (server[i].StartStep != build[i].StartStep || server[i].RecordCount != build[i].RecordCount)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"window {i} restarts at step {build[i].StartStep} with {build[i].RecordCount} records; the server's restarts at step {server[i].StartStep} with {server[i].RecordCount}");
            }
        }

        return server.Count == build.Count
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"the file holds {build.Count} windows; the server's holds {server.Count}");
    }

    /// <summary>Every record of <paramref name="windows"/>, in order, back to back: the records the measurement reads.</summary>
    public static byte[] Records(IReadOnlyList<DivergenceWindow> windows)
    {
        ArgumentNullException.ThrowIfNull(windows);
        var records = new byte[windows.Sum(window => (long)window.Records.Length)];
        var offset = 0;
        foreach (var window in windows)
        {
            window.Records.CopyTo(records, offset);
            offset += window.Records.Length;
        }

        return records;
    }
}

/// <summary>One window of a <c>.windows</c> file: its restart step, its record count and its records' bytes, back to back.</summary>
public sealed record DivergenceWindow(uint StartStep, uint RecordCount, byte[] Records);
