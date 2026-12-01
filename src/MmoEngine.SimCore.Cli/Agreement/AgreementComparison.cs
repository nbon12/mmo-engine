using System.Buffers.Binary;
using System.Globalization;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Server;

namespace MmoEngine.SimCore.Cli.Agreement;

/// <summary>A build's status in <c>agreement compare</c> (contracts/simcore-cli.md#agreement-compare).</summary>
internal enum BuildStatus
{
    /// <summary>Every stream matched at every step, and the tables matched.</summary>
    Match = 0,

    /// <summary>A stream diverged, failed or is missing, or the tables diverged or are missing.</summary>
    Diverged = 1,

    /// <summary>The build has no folder; an error only when it is required.</summary>
    NotRun = 2,
}

/// <summary>
/// What <c>agreement compare --compare</c> compares (016, specs/016-vehicle-physics-selection/contracts/vehicles-cli.md#changed-015-commands):
/// the whole records, or, for a manifest version 2 work directory, only each state's version 1 part and its
/// <c>v1PartHash</c> (the NonExact gate, FR-029).
/// </summary>
internal enum CompareMode
{
    /// <summary>The whole records and windows: <c>--compare full</c>, the default.</summary>
    Full = 0,

    /// <summary>The version 1 part of each record and window state and its <c>v1PartHash</c>: <c>--compare v1-part</c>.</summary>
    V1Part = 1,
}

/// <summary>One diverged stream of a build: the comparison and its report's path under <c>report/</c>.</summary>
internal sealed record DivergedStream(string Stream, StreamComparison Comparison, string ReportPath);

/// <summary>
/// One stream whose windowed runs differ from the server's after a restart (016, US2 scenario 4, <c>ResetDiverged</c>):
/// the window's restart step, the first step whose record differs, and its report's path under <c>report/</c>.
/// </summary>
internal sealed record ResetDivergedStream(string Stream, uint RestartStep, uint FirstDifferingStep, string ReportPath)
{
    /// <summary><c>RESET DIVERGED stream &lt;stream&gt;, build &lt;build&gt;, restart step &lt;r&gt;, first differing step &lt;s&gt;</c>.</summary>
    public string Line(string build) => string.Create(
        CultureInfo.InvariantCulture,
        $"RESET DIVERGED stream {Stream}, build {build}, restart step {RestartStep}, first differing step {FirstDifferingStep}");
}

/// <summary>
/// One known build's comparison: whether it is required, its status, its diverged streams in manifest
/// order, and its tables result (null when it did not run); for a manifest version 2 work directory also its
/// streams whose windows diverged after a restart, in manifest order.
/// </summary>
internal sealed record BuildComparison(string Build, bool Required, BuildStatus Status, IReadOnlyList<DivergedStream> Diverged, TablesResult? Tables)
{
    /// <summary>The streams whose windowed runs diverged after a restart (016); empty for a version 1 work directory.</summary>
    public IReadOnlyList<ResetDivergedStream> Resets { get; init; } = [];
}

/// <summary>Every known build's comparison, in contract order, with the manifest's stream and step counts.</summary>
internal sealed record AgreementResult(int Streams, long Steps, IReadOnlyList<BuildComparison> Builds)
{
    /// <summary>Whether the work directory is a vehicle one (manifest version 2), whose builds' windows were compared.</summary>
    public bool Vehicle { get; init; }
}

/// <summary>
/// Compares every build folder of an agreement work directory with the server's
/// (US2 scenarios 4 and 5, FR-026 server half; specs/015-shared-simulation-core/contracts/simcore-cli.md#agreement-compare).
/// Every known build with a folder is compared, required or not; one without is
/// <see cref="BuildStatus.NotRun"/>, and folders with other names are ignored. For each manifest stream it
/// reads <c>&lt;build&gt;/&lt;stream&gt;.error.txt</c>, reported through <see cref="DivergenceReport.BuildError"/>
/// at the stream's first step, or else <c>&lt;build&gt;/&lt;stream&gt;.records</c> (none when absent), compared
/// through <see cref="DivergenceReport.CompareBuild"/> with <c>server/&lt;stream&gt;.records</c> and the expected
/// hashes of <c>streams/&lt;stream&gt;.mmrs</c>. Then <c>tables.error.txt</c> or <c>tables.bin</c> goes through
/// <see cref="TablesComparison"/>, a build with neither or with the error file being
/// <see cref="TablesResult.Missing"/>.
/// </summary>
/// <remarks>
/// A manifest version 2 work directory (016, specs/016-vehicle-physics-selection/contracts/vehicles-cli.md#changed-015-commands)
/// is compared over its layout 2 records, and its builds are its modes' required builds. Each build's
/// <c>&lt;stream&gt;.windows</c> is then compared with the server's <c>server/&lt;stream&gt;.windows</c>, window by window and
/// record by record: the first window whose start step differs, that ends early or holds a record that differs is a
/// reset divergence at its restart step and that record's step; a build that wrote no windows, or
/// <c>&lt;stream&gt;.windows.error.txt</c> instead, diverges at the first window. With <see cref="CompareMode.V1Part"/> each
/// record is compared over its state's version 1 part and its <c>v1PartHash</c> only, against the stream's expected
/// version 1 part hashes, through 015's layout 1 comparison of those parts, so the report never names a vehicle field.
/// </remarks>
internal static class AgreementComparison
{
    /// <summary>
    /// Compares every known build in <paramref name="work"/> under <paramref name="manifest"/>. The server's
    /// files are checked first, before any build folder is read, so a bad one is refused even when no build
    /// ran.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// The comparison cannot run: a stream file, a server records file, the table inputs or
    /// <c>server/tables.bin</c> is missing; a stream file is refused; a server records file does not hold
    /// one whole record per expected hash of its stream; the table inputs and <c>server/tables.bin</c> are
    /// not one whole table; or a manifest path leaves the work directory. The message is the reason, naming
    /// the file by its work-directory path.
    /// </exception>
    public static AgreementResult Compare(WorkDirectory work, AgreementManifest manifest, IReadOnlyCollection<string> required) =>
        Compare(work, manifest, required, CompareMode.Full);

    /// <summary>
    /// <see cref="Compare(WorkDirectory, AgreementManifest, IReadOnlyCollection{string})"/> with <paramref name="mode"/>:
    /// a manifest version 2 work directory's builds are its modes' required builds, its records layout 2, and its
    /// server windows (<c>server/&lt;stream&gt;.windows</c>) are checked with the other server files.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// As the other overload, and also: a version 2 work directory's server windows file is missing or is not whole
    /// windows of whole records; or <see cref="CompareMode.V1Part"/> on a version 1 work directory.
    /// </exception>
    public static AgreementResult Compare(WorkDirectory work, AgreementManifest manifest, IReadOnlyCollection<string> required, CompareMode mode)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(required);
        var vehicles = manifest.Vehicles;
        if (vehicles is null && mode == CompareMode.V1Part)
        {
            throw new InvalidDataException("--compare v1-part compares a manifest version 2 work directory; this one is manifest version 1");
        }

        var layout = vehicles?.RecordLayout ?? 1;
        var server = new List<ServerStream>(manifest.Streams.Count);
        foreach (var entry in manifest.Streams)
        {
            RecordedStream stream;
            try
            {
                stream = RecordedStream.Decode(ReadRequired(work, entry.File));
            }
            catch (CoreFormatException ex)
            {
                throw new InvalidDataException($"{entry.File}: {ex.Message}", ex);
            }

            var records = ReadRequired(work, entry.ServerRecords);
            var (count, remaining) = CountRecords(records, layout);
            if (remaining != 0 || count != stream.Steps.Count)
            {
                throw new InvalidDataException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{entry.ServerRecords}: {count} whole records and {remaining} more bytes; the stream has {stream.Steps.Count} expected hashes"));
            }

            List<Window>? windows = null;
            if (vehicles is not null)
            {
                var windowsFile = WorkDirectory.WindowsFile(BuildNames.Server, entry.Name);
                var (parsed, whole) = ParseWindows(ReadRequired(work, windowsFile));
                if (!whole || parsed.Count == 0)
                {
                    throw new InvalidDataException($"{windowsFile}: the file is not whole windows of whole layout {layout} records");
                }

                windows = parsed;
            }

            ulong[] expected = mode == CompareMode.V1Part
                ? [.. stream.Steps.Select(step => step.ExpectedV1PartHash)]
                : [.. stream.Steps.Select(step => step.ExpectedHash)];
            server.Add(new ServerStream(entry.Name, stream.Steps[0].Step, expected, mode == CompareMode.V1Part ? V1Parts(records) : records, windows));
        }

        var inputs = ReadRequired(work, manifest.Tables.Inputs);
        var serverTables = ReadRequired(work, manifest.Tables.ServerResults);
        try
        {
            // The server's results against themselves: this refuses inputs and results that are not one whole table.
            _ = TablesComparison.Compare(BuildNames.Server, inputs, serverTables, serverTables);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"{manifest.Tables.ServerResults} ({serverTables.Length} bytes) and {manifest.Tables.Inputs} ({inputs.Length} bytes) do not hold the same whole table"),
                ex);
        }

        var known = vehicles is null ? BuildNames.Known : BuildNames.RequiredFor(vehicles.Modes);
        var builds = new List<BuildComparison>(known.Count);
        foreach (var build in known)
        {
            var isRequired = required.Contains(build, StringComparer.Ordinal);
            builds.Add(Directory.Exists(Path.Combine(work.Root, build))
                ? CompareBuild(work, build, isRequired, server, inputs, serverTables, layout, mode)
                : new BuildComparison(build, isRequired, BuildStatus.NotRun, [], null));
        }

        return new AgreementResult(server.Count, server.Sum(stream => (long)stream.ExpectedHashes.Length), builds) { Vehicle = vehicles is not null };
    }

    /// <summary>One build's streams (records, then a version 2 work directory's windows), then its tables.</summary>
    private static BuildComparison CompareBuild(
        WorkDirectory work, string build, bool required, List<ServerStream> server, byte[] inputs, byte[] serverTables, int layout, CompareMode mode)
    {
        var diverged = new List<DivergedStream>();
        var resets = new List<ResetDivergedStream>();
        foreach (var stream in server)
        {
            StreamComparison comparison;
            if (ReadText(work, WorkDirectory.ErrorFile(build, stream.Name)) is { } error)
            {
                comparison = DivergenceReport.BuildError(stream.Name, build, stream.FirstStep, error);
            }
            else
            {
                var records = ReadOptional(work, WorkDirectory.RecordsFile(build, stream.Name));
                comparison = mode == CompareMode.V1Part
                    ? DivergenceReport.CompareBuild(stream.Name, build, stream.Records, V1Parts(records), stream.ExpectedHashes)
                    : DivergenceReport.CompareBuild(stream.Name, build, stream.Records, records, stream.ExpectedHashes, layout);
            }

            if (comparison.Outcome == StreamOutcome.Diverged)
            {
                diverged.Add(new DivergedStream(stream.Name, comparison, AgreementReport.DivergencePath(build, stream.Name)));
            }

            if (stream.Windows is { } windows && CompareWindows(work, build, stream.Name, windows, mode) is { } reset)
            {
                resets.Add(reset);
            }
        }

        TablesResult tables;
        if (ReadText(work, WorkDirectory.TablesErrorFile(build)) is { } tablesError)
        {
            tables = TablesResult.Missing(tablesError);
        }
        else
        {
            var results = ReadOptional(work, WorkDirectory.TablesFile(build), out var exists);
            tables = exists
                ? TablesComparison.Compare(build, inputs, serverTables, results)
                : TablesResult.Missing($"{WorkDirectory.TablesFile(build)} was not written");
        }

        var status = diverged.Count == 0 && resets.Count == 0 && tables.Status == TablesStatus.Match ? BuildStatus.Match : BuildStatus.Diverged;
        return new BuildComparison(build, required, status, diverged, tables) { Resets = resets };
    }

    /// <summary>
    /// The build's windowed runs of one stream against the server's <paramref name="server"/> windows: null when every
    /// window holds the server's records, else the first window that differs, at its restart step and the step of its
    /// first record that differs (the first window's when the build wrote no windows or an error file instead). Bytes
    /// after the build's last whole window differ too: a window the server does not have diverges at the step after its
    /// start, and stray bytes too few for a window's head at the step after the server's last record, in the last window.
    /// </summary>
    private static ResetDivergedStream? CompareWindows(WorkDirectory work, string build, string stream, List<Window> server, CompareMode mode)
    {
        var reportPath = AgreementReport.ResetPath(build, stream);
        ResetDivergedStream At(Window window, uint step) => new(stream, window.StartStep, step, reportPath);

        var bytes = ReadOptional(work, WorkDirectory.WindowsFile(build, stream), out var exists);
        if (!exists || File.Exists(work.FullPath(WorkDirectory.WindowsErrorFile(build, stream))))
        {
            return At(server[0], server[0].Records[0].Step);
        }

        var (windows, whole) = ParseWindows(bytes);
        for (var i = 0; i < server.Count; i++)
        {
            var expected = server[i];
            if (i >= windows.Count || windows[i].StartStep != expected.StartStep)
            {
                return At(expected, expected.Records[0].Step);
            }

            var actual = windows[i];
            for (var r = 0; r < expected.Records.Count; r++)
            {
                if (r >= actual.Records.Count || !SameRecord(expected.Records[r], actual.Records[r], mode))
                {
                    return At(expected, expected.Records[r].Step);
                }
            }

            if (actual.Records.Count > expected.Records.Count || actual.Declared != actual.Records.Count)
            {
                return At(expected, unchecked(expected.Records[^1].Step + 1u));
            }
        }

        if (windows.Count > server.Count)
        {
            var extra = windows[server.Count];
            return At(extra, unchecked(extra.StartStep + 1u));
        }

        // Every server window matched, so a window cut short or left empty was already reported above: what is left
        // is fewer than a window head's 8 bytes after the last whole window, which the build wrote past its windows.
        if (!whole)
        {
            var last = server[^1];
            return At(last, unchecked(last.Records[^1].Step + 1u));
        }

        return null;
    }

    /// <summary>Whether two layout 2 records are the same: byte for byte, or for <see cref="CompareMode.V1Part"/> in their step, their state's version 1 part and their <c>v1PartHash</c>.</summary>
    private static bool SameRecord(WindowRecord server, WindowRecord build, CompareMode mode)
    {
        if (mode == CompareMode.Full)
        {
            return server.Bytes.AsSpan().SequenceEqual(build.Bytes);
        }

        return server.Step == build.Step
            && server.V1PartHash == build.V1PartHash
            && V1Part(server.State).SequenceEqual(V1Part(build.State));
    }

    /// <summary>
    /// The windows of a <c>.windows</c> file (contracts/engine-adapter.md#runners): per window, <c>u32 startStep | u32
    /// recordCount | records (layout 2)</c>. Reads every whole window, then the whole records of a window cut short, and
    /// says whether the bytes were exactly whole windows.
    /// </summary>
    private static (List<Window> Windows, bool Whole) ParseWindows(byte[] bytes)
    {
        var windows = new List<Window>();
        var offset = 0;
        while (offset < bytes.Length)
        {
            if (bytes.Length - offset < WindowHeadLength)
            {
                return (windows, false);
            }

            var startStep = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));
            var declared = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset + 4));
            offset += WindowHeadLength;
            var records = new List<WindowRecord>();
            var whole = true;
            for (var i = 0u; i < declared; i++)
            {
                if (!StepRecord.TryRead(bytes.AsSpan(offset), AgreementManifest.VehicleRecordLayout, out var step, out var state, out var hash, out var v1PartHash, out var length))
                {
                    whole = false;
                    break;
                }

                records.Add(new WindowRecord(step, state.ToArray(), hash, v1PartHash, bytes.AsSpan(offset, length).ToArray()));
                offset += length;
            }

            windows.Add(new Window(startStep, declared, records));
            if (!whole || records.Count == 0)
            {
                return (windows, false);
            }
        }

        return (windows, true);
    }

    /// <summary>
    /// The layout 2 records of <paramref name="records"/> as layout 1 records of their version 1 parts: each whole
    /// record's step, its state's version 1 part and its <c>v1PartHash</c> as the record's hash, then any bytes after
    /// the last whole record unchanged, so 015's comparison of the parts sees them as it would a broken record.
    /// </summary>
    private static byte[] V1Parts(byte[] records)
    {
        var output = new List<byte>(records.Length);
        var offset = 0;
        while (StepRecord.TryRead(records.AsSpan(offset), AgreementManifest.VehicleRecordLayout, out var step, out var state, out _, out var v1PartHash, out var length))
        {
            var part = V1Part(state);
            var record = new byte[StepRecord.OverheadLength + part.Length];
            _ = StepRecord.Write(step, part, v1PartHash, record, out _);
            output.AddRange(record);
            offset += length;
        }

        output.AddRange(records.AsSpan(offset));
        return [.. output];
    }

    /// <summary>A version 2 state's version 1 part; the whole state when its version 1 part cannot be measured.</summary>
    private static ReadOnlySpan<byte> V1Part(ReadOnlySpan<byte> state)
    {
        try
        {
            return state[..StateSerializer.V1PartLength(state)];
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException)
        {
            return state;
        }
    }

    /// <summary>The whole step records of <paramref name="layout"/> back to back at the start of <paramref name="records"/>, and the bytes left after them.</summary>
    private static (int Count, int Remaining) CountRecords(byte[] records, int layout)
    {
        var (count, offset) = (0, 0);
        while (StepRecord.TryRead(records.AsSpan(offset), layout, out _, out _, out _, out _, out var length))
        {
            (count, offset) = (count + 1, offset + length);
        }

        return (count, records.Length - offset);
    }

    /// <summary>A file the comparison needs: missing is a reason it cannot run.</summary>
    private static byte[] ReadRequired(WorkDirectory work, string relative)
    {
        var bytes = ReadOptional(work, relative, out var exists);
        return exists ? bytes : throw new InvalidDataException($"{relative} does not exist");
    }

    /// <summary>A build's file, or no bytes when it is absent: a missing record diverges at its step.</summary>
    private static byte[] ReadOptional(WorkDirectory work, string relative) => ReadOptional(work, relative, out _);

    private static byte[] ReadOptional(WorkDirectory work, string relative, out bool exists)
    {
        var path = work.FullPath(relative);
        exists = File.Exists(path);
        if (!exists)
        {
            return [];
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    /// <summary>A build's error file without its trailing line breaks, or null when it wrote none.</summary>
    private static string? ReadText(WorkDirectory work, string relative)
    {
        var bytes = ReadOptional(work, relative, out var exists);
        return exists ? System.Text.Encoding.UTF8.GetString(bytes).TrimEnd('\r', '\n') : null;
    }

    /// <summary>A window's <c>u32 startStep</c> and <c>u32 recordCount</c>.</summary>
    private const int WindowHeadLength = 8;

    /// <summary>
    /// The server's side of one stream: its first step, its expected hashes (the version 1 part hashes for
    /// <see cref="CompareMode.V1Part"/>), the server build's records (as layout 1 records of their version 1 parts for
    /// <see cref="CompareMode.V1Part"/>), and a version 2 work directory's server windows.
    /// </summary>
    private sealed record ServerStream(string Name, uint FirstStep, ulong[] ExpectedHashes, byte[] Records, List<Window>? Windows);

    /// <summary>One window: the step it restarted at, the record count its head declares, and its whole records.</summary>
    private sealed record Window(uint StartStep, uint Declared, List<WindowRecord> Records);

    /// <summary>One layout 2 record of a window: its step, state, both hashes and whole bytes.</summary>
    private sealed record WindowRecord(uint Step, byte[] State, ulong Hash, ulong V1PartHash, byte[] Bytes);
}
