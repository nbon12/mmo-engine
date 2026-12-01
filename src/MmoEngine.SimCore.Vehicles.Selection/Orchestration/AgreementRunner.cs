using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Vehicles.Fixture;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Vehicles.Selection.Orchestration;

/// <summary>
/// One required build's run over a prepared vehicle work directory (contracts/selection-report.md, phase 7): the
/// candidate, its engine, the mode and build, the work directory <c>agreement prepare --engine</c> wrote, the repository,
/// and the host's publish output for the mode, which a browser runner loads (null when there is none).
/// </summary>
public sealed record AgreementRunRequest
{
    /// <summary>The candidate's name in the report.</summary>
    public required string Candidate { get; init; }

    /// <summary>The candidate's engine.</summary>
    public required string Engine { get; init; }

    /// <summary>The build mode.</summary>
    public required string Mode { get; init; }

    /// <summary>The required build to run.</summary>
    public required string Build { get; init; }

    /// <summary>The prepared vehicle work directory, which receives <c>&lt;build&gt;/</c>.</summary>
    public required string WorkDirectory { get; init; }

    /// <summary>The repository the run reads.</summary>
    public required string RepositoryRoot { get; init; }

    /// <summary>The host's publish output for the mode (<c>&lt;publish&gt;/&lt;Host&gt;/&lt;mode&gt;/</c>), or null.</summary>
    public string? PublishDirectory { get; init; }
}

/// <summary>What a runner did: <see cref="Ran"/>, or why the build did not run.</summary>
public sealed record AgreementRunResult(bool Ran, string? Reason)
{
    /// <summary>The build ran and wrote its files.</summary>
    public static AgreementRunResult Done { get; } = new(true, null);

    /// <summary>The build did not run, for <paramref name="reason"/>.</summary>
    public static AgreementRunResult NotRun(string reason) => new(false, reason);
}

/// <summary>
/// The agreement phase's seam (contracts/selection-report.md, phase 7): runs one required build over a prepared vehicle
/// work directory, writing <c>&lt;build&gt;/&lt;stream&gt;.records</c> and <c>.windows</c> (or their <c>.error.txt</c>) for
/// every manifest stream and <c>&lt;build&gt;/tables.bin</c>, which <c>simcore agreement compare</c> then reads.
/// </summary>
public interface IAgreementRunner
{
    /// <summary>Runs <paramref name="request"/>'s build to its end and says whether it ran.</summary>
    AgreementRunResult Run(AgreementRunRequest request);
}

/// <summary>
/// The in-process runner (tasks.md T095): each build's records are <c>StreamRunner.Run</c> of every manifest stream and
/// its windows <c>StreamRunner.RunWindow</c> from the server's committed state at each window's restart step (its events
/// cleared, the stream's initial state for the first window), on the server factory of the manifest's engine, with the
/// manifest's <c>injectedFault</c> step passed as <c>perturbStep</c>: to <c>Run</c> for <c>browser-perturb-step-15</c> and
/// to <c>RunWindow</c> for <c>browser-hidden-accumulator</c>, on the fault's stream only; its tables are
/// <c>CrossBuildTables.Evaluate</c> of the work directory's table inputs. A stream that throws gets its
/// <c>.error.txt</c>. The tests use it, and so does <c>vehicles select run</c> until tasks.md T162's Node and Playwright
/// runner replaces it.
/// </summary>
/// <remarks>
/// Every build of one work directory runs the same managed code on the same inputs in this process, so the runner
/// computes a work directory's files once, into the first build asked for, and copies them to each later build; the
/// copies are the files the builds would each have written.
/// </remarks>
public sealed class InProcessAgreementRunner : IAgreementRunner
{
    private const int RecordLayout = 2;

    private const int StateVersion = 2;

    private readonly ConcurrentDictionary<string, Lazy<string>> _computed = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public AgreementRunResult Run(AgreementRunRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var work = Path.GetFullPath(request.WorkDirectory);
        var target = Path.Combine(work, request.Build);
        string source;
        try
        {
            source = _computed.GetOrAdd(work, _ => new Lazy<string>(() => Compute(work, target, request.RepositoryRoot))).Value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            return AgreementRunResult.NotRun($"the in-process runner could not run the work directory: {ex.Message.Replace(work, "<work>", StringComparison.Ordinal)}");
        }

        if (!string.Equals(source, target, StringComparison.Ordinal))
        {
            Directory.CreateDirectory(target);
            foreach (var file in Directory.GetFiles(source))
            {
                File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: true);
            }
        }

        return AgreementRunResult.Done;
    }

    /// <summary>Runs every stream of the work directory at <paramref name="work"/> into <paramref name="target"/> and returns it.</summary>
    private static string Compute(string work, string target, string repositoryRoot)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(work, "manifest.json")));
        var root = manifest.RootElement;
        var engine = root.GetProperty("engine").GetProperty("engine").GetString()!;
        var (faultCode, faultStream, faultStep) = (string.Empty, string.Empty, -1);
        if (root.TryGetProperty("injectedFault", out var fault) && fault.ValueKind == JsonValueKind.Object)
        {
            faultCode = fault.GetProperty("fault").GetString()!;
            faultStream = fault.GetProperty("stream").GetString()!;
            faultStep = checked((int)fault.GetProperty("step").GetUInt32());
        }

        var streams = root.GetProperty("streams").EnumerateArray()
            .Select(stream => (
                Name: stream.GetProperty("name").GetString()!,
                File: stream.GetProperty("file").GetString()!,
                Collision: stream.GetProperty("collision").GetString()!))
            .ToArray();
        Directory.CreateDirectory(target);
        var factory = EngineCatalog.Create(engine, repositoryRoot);
        Parallel.ForEach(streams, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, stream =>
        {
            var bytes = File.ReadAllBytes(Combine(work, stream.File));
            var collision = File.ReadAllBytes(Combine(work, stream.Collision));
            var faulted = string.Equals(stream.Name, faultStream, StringComparison.Ordinal);
            var recordsPerturb = faulted && faultCode == FaultCodes.BrowserPerturbStep15Code ? faultStep : -1;
            var windowsPerturb = faulted && faultCode == FaultCodes.Code(FaultCode.BrowserHiddenAccumulator) ? faultStep : -1;
            Write(target, stream.Name + ".records", stream.Name + ".error.txt", () => StreamRunner.Run(bytes, collision, factory, recordsPerturb));
            Write(target, stream.Name + ".windows", stream.Name + ".windows.error.txt", () => Windows(work, stream.Name, bytes, collision, factory, windowsPerturb));
        });

        var tables = root.GetProperty("tables");
        var inputs = File.ReadAllBytes(Combine(work, tables.GetProperty("inputs").GetString()!));
        var config = File.ReadAllBytes(Combine(work, tables.GetProperty("config").GetString()!));
        File.WriteAllBytes(Path.Combine(target, "tables.bin"), CrossBuildTables.Evaluate(inputs, config));
        return target;
    }

    /// <summary>Writes what <paramref name="run"/> returns to <paramref name="file"/>, or its failure to <paramref name="errorFile"/>.</summary>
    private static void Write(string folder, string file, string errorFile, Func<byte[]> run)
    {
        try
        {
            File.WriteAllBytes(Path.Combine(folder, file), run());
        }
        catch (Exception ex) when (ex is CoreFormatException or ConfigValidationException or StepFaultException or InvalidOperationException or ArgumentException)
        {
            File.WriteAllText(Path.Combine(folder, errorFile), ex.Message + "\n");
        }
    }

    /// <summary>
    /// The stream's windowed runs: for each window of the server's <c>server/&lt;stream&gt;.windows</c>, the same entries
    /// run from the server's state at its restart step, as <c>u32 startStep | u32 recordCount | records</c>.
    /// </summary>
    private static byte[] Windows(string work, string stream, byte[] bytes, byte[] collision, IVehicleEngineFactory factory, int perturbStep)
    {
        var recorded = RecordedStream.Decode(bytes);
        var initialStep = unchecked(recorded.Steps[0].Step - 1u);
        var server = File.ReadAllBytes(Path.Combine(work, "server", stream + ".records"));
        var states = new Dictionary<uint, byte[]>();
        var offset = 0;
        while (offset < server.Length && StepRecord.TryRead(server.AsSpan(offset), RecordLayout, out var step, out var state, out _, out _, out var length))
        {
            states[step] = state.ToArray();
            offset += length;
        }

        var windows = File.ReadAllBytes(Path.Combine(work, "server", stream + ".windows"));
        var output = new ArrayBufferWriter<byte>(windows.Length);
        var head = new byte[8];
        offset = 0;
        while (offset + 8 <= windows.Length)
        {
            var startStep = BinaryPrimitives.ReadUInt32LittleEndian(windows.AsSpan(offset));
            var count = (int)BinaryPrimitives.ReadUInt32LittleEndian(windows.AsSpan(offset + 4));
            offset += 8;
            for (var i = 0; i < count; i++)
            {
                if (!StepRecord.TryRead(windows.AsSpan(offset), RecordLayout, out _, out _, out _, out _, out var length))
                {
                    throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"server/{stream}.windows: the window restarted at step {startStep} does not hold {count} whole records"));
                }

                offset += length;
            }

            var start = startStep == initialStep
                ? recorded.InitialState.ToArray()
                : StateSerializer.ClearEvents(
                    states.TryGetValue(startStep, out var committed)
                        ? committed
                        : throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"server/{stream}.records holds no record of step {startStep}")),
                    StateVersion);
            var records = StreamRunner.RunWindow(bytes, collision, factory, start, startStep, count, perturbStep);
            BinaryPrimitives.WriteUInt32LittleEndian(head, startStep);
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(4), (uint)count);
            output.Write(head);
            output.Write(records);
        }

        return output.WrittenSpan.ToArray();
    }

    /// <summary>The absolute path of a manifest-relative path with <c>/</c> separators under <paramref name="work"/>.</summary>
    private static string Combine(string work, string relative) => Path.Combine([work, .. relative.Split('/')]);
}
