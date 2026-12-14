using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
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

    /// <summary>
    /// The candidate's environment, the whole environment of any process the runner starts for the build: the run's own
    /// with <c>DOTNET_PreferredVectorBitWidth=128</c> for Bepu and without it for every other candidate, as every other
    /// child of the candidate gets it. Empty when the caller gives none; the in-process runner reads none.
    /// </summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);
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
/// <c>CrossBuildTables.Evaluate</c> of the work directory's table inputs. A stream whose run fails (a format refusal, a
/// configuration the guard refuses, a step fault) gets its <c>.error.txt</c> or <c>.windows.error.txt</c>, which
/// <c>agreement compare</c> reports against the build. Each file is renamed into place from a temporary file beside it
/// and its other form then removed (<c>WriteReplacing</c>), so a rerun over a build folder leaves no earlier run's error
/// file beside a fresh output, nor the reverse, and no half-written file. A work directory file that cannot be read, or
/// a server <c>.windows</c> file that is not whole records, is the work directory's failure, not the build's: the build does not
/// run, <see cref="Run"/> returns <see cref="AgreementRunResult.NotRun"/> with its message and <c>simcore agreement
/// run-build</c> exits 2 with it, never an unhandled exception. It steps in the process that calls it, so a Bepu work
/// directory needs a process with Bepu's vector pin (research R8): the tests use it, their process pinned by
/// <c>vehicles.runsettings</c>, and <c>simcore agreement run-build</c> is it in a child process, which
/// <see cref="ChildProcessAgreementRunner"/> starts with the candidate's environment.
/// </summary>
/// <remarks>
/// Every build of one work directory runs the same managed code on the same inputs in this process, so the runner
/// computes a work directory's files once, into the first build asked for, and copies them to each later build; the
/// copies are the files the builds would each have written. A work directory that cannot run is computed once too:
/// every build of it is <c>NotRun</c> with the same reason.
/// </remarks>
public sealed class InProcessAgreementRunner : IAgreementRunner
{
    private const int RecordLayout = 2;

    private const int StateVersion = 2;

    private const string RecordsExtension = ".records";

    private const string WindowsExtension = ".windows";

    private const string ErrorExtension = ".error.txt";

    private const string TablesFile = "tables.bin";

    private const string TablesErrorFile = "tables.error.txt";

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

        try
        {
            CopyBuild(source, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // As the child-process runner: a build whose files cannot be copied is not run, never an exception.
            return AgreementRunResult.NotRun($"the files of {Path.GetFileName(source)} cannot be copied to {request.Build}: {ex.Message.Replace(work, "<work>", StringComparison.Ordinal)}");
        }

        return AgreementRunResult.Done;
    }

    /// <summary>
    /// Runs one build of the prepared vehicle work directory <paramref name="workDirectory"/> in this process, writing
    /// <c>&lt;work&gt;/&lt;build&gt;/</c> (<c>simcore agreement run-build</c>).
    /// </summary>
    /// <exception cref="ArgumentException">An argument is null or empty, or the work directory holds no stream it can run.</exception>
    /// <exception cref="IOException">A file cannot be read or written.</exception>
    /// <exception cref="InvalidDataException">A file is not of its format.</exception>
    /// <exception cref="JsonException">The manifest is not JSON.</exception>
    /// <exception cref="KeyNotFoundException">The manifest lacks a member.</exception>
    /// <exception cref="InvalidOperationException">The manifest's engine cannot be built in this process, such as Bepu without its vector pin.</exception>
    public static void RunBuild(string workDirectory, string build, string repositoryRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(workDirectory);
        ArgumentException.ThrowIfNullOrEmpty(build);
        ArgumentException.ThrowIfNullOrEmpty(repositoryRoot);
        var work = Path.GetFullPath(workDirectory);
        Compute(work, Path.Combine(work, build), repositoryRoot);
    }

    /// <summary>The engine a prepared vehicle work directory's manifest names (<c>engine.engine</c>).</summary>
    /// <exception cref="IOException">The manifest cannot be read.</exception>
    /// <exception cref="JsonException">The manifest is not JSON.</exception>
    /// <exception cref="KeyNotFoundException">The manifest names no engine.</exception>
    /// <exception cref="InvalidOperationException">The engine is not a string.</exception>
    public static string ManifestEngine(string workDirectory)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(workDirectory, "manifest.json")));
        return manifest.RootElement.GetProperty("engine").GetProperty("engine").GetString()
            ?? throw new InvalidOperationException("manifest.json: engine.engine is null");
    }

    /// <summary>
    /// Copies the output files of the build folder <paramref name="source"/> to <paramref name="target"/>, unless they are
    /// one folder: each through a temporary file beside its target, renamed into place, and then every output file the
    /// target holds that the source does not (an earlier run's <c>.error.txt</c> beside an output, or the reverse) is
    /// removed, so the target holds exactly the source's outputs (<see cref="IsOutput"/>).
    /// </summary>
    /// <exception cref="IOException">A file cannot be copied, renamed or removed.</exception>
    /// <exception cref="UnauthorizedAccessException">A file may not be copied, renamed or removed.</exception>
    internal static void CopyBuild(string source, string target)
    {
        if (string.Equals(source, target, StringComparison.Ordinal))
        {
            return;
        }

        Directory.CreateDirectory(target);
        var copied = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(source))
        {
            var name = Path.GetFileName(file);
            if (!IsOutput(name))
            {
                continue;
            }

            var temp = TempPath(target, name);
            try
            {
                File.Copy(file, temp);
                File.Move(temp, Path.Combine(target, name), overwrite: true);
            }
            catch
            {
                DeleteQuietly(temp);
                throw;
            }

            copied.Add(name);
        }

        foreach (var stale in Directory.GetFiles(target))
        {
            var name = Path.GetFileName(stale);
            if (IsOutput(name) && !copied.Contains(name))
            {
                File.Delete(stale);
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="name"/> is a build output a runner writes into a build folder: a stream's
    /// <c>.records</c> or <c>.windows</c>, the error file that stands in place of either (<c>.error.txt</c>,
    /// <c>.windows.error.txt</c>), <c>tables.bin</c> or <c>tables.error.txt</c>.
    /// </summary>
    internal static bool IsOutput(string name) =>
        name.EndsWith(RecordsExtension, StringComparison.Ordinal)
        || name.EndsWith(WindowsExtension, StringComparison.Ordinal)
        || name.EndsWith(ErrorExtension, StringComparison.Ordinal)
        || string.Equals(name, TablesFile, StringComparison.Ordinal);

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

        // A stream's step or format failure is its error file (Write). Anything else, such as a work directory file that
        // cannot be read or a server windows file that is not whole records, is the work directory's, not the build's: it
        // is kept per stream and the first in manifest order rethrown unwrapped after the loop, so callers see the
        // IOException or InvalidDataException itself, never Parallel.ForEach's AggregateException.
        var errors = new Exception?[streams.Length];
        Parallel.For(0, streams.Length, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, i =>
        {
            try
            {
                var stream = streams[i];
                var bytes = File.ReadAllBytes(Combine(work, stream.File));
                var collision = File.ReadAllBytes(Combine(work, stream.Collision));
                var faulted = string.Equals(stream.Name, faultStream, StringComparison.Ordinal);
                var recordsPerturb = faulted && faultCode == FaultCodes.BrowserPerturbStep15Code ? faultStep : -1;
                var windowsPerturb = faulted && faultCode == FaultCodes.Code(FaultCode.BrowserHiddenAccumulator) ? faultStep : -1;
                Write(target, stream.Name + RecordsExtension, stream.Name + ErrorExtension, () => StreamRunner.Run(bytes, collision, factory, recordsPerturb));
                Write(target, stream.Name + WindowsExtension, stream.Name + WindowsExtension + ErrorExtension, () => Windows(work, stream.Name, bytes, collision, factory, windowsPerturb));
            }
            catch (Exception ex)
            {
                errors[i] = ex;
            }
        });

        if (errors.FirstOrDefault(error => error is not null) is { } first)
        {
            ExceptionDispatchInfo.Capture(first).Throw();
        }

        var tables = root.GetProperty("tables");
        var inputs = File.ReadAllBytes(Combine(work, tables.GetProperty("inputs").GetString()!));
        var config = File.ReadAllBytes(Combine(work, tables.GetProperty("config").GetString()!));
        WriteReplacing(target, TablesFile, TablesErrorFile, CrossBuildTables.Evaluate(inputs, config));
        return target;
    }

    /// <summary>
    /// Writes what <paramref name="run"/> returns to <paramref name="file"/>, or its failure's message to
    /// <paramref name="errorFile"/>, the file's other form, through <see cref="WriteReplacing"/>, which then removes the
    /// form not written.
    /// </summary>
    private static void Write(string folder, string file, string errorFile, Func<byte[]> run)
    {
        byte[] bytes;
        try
        {
            bytes = run();
        }
        catch (Exception ex) when (ex is CoreFormatException or ConfigValidationException or StepFaultException or InvalidOperationException or ArgumentException)
        {
            WriteReplacing(folder, errorFile, file, Encoding.UTF8.GetBytes(ex.Message + "\n"));
            return;
        }

        WriteReplacing(folder, file, errorFile, bytes);
    }

    /// <summary>
    /// Writes <paramref name="bytes"/> as <paramref name="file"/> in <paramref name="folder"/> and then removes its other
    /// form <paramref name="otherForm"/>, as 015's runners write their outputs (specs/015-shared-simulation-core/contracts/simcore-cli.md,
    /// Settings; contracts/wasm-api.md): the bytes go to <c>&lt;file&gt;.&lt;guid&gt;.tmp</c> beside it, are flushed and
    /// renamed over it, so an interrupted run never leaves a half-written file; once the file is in place its other form
    /// (<c>&lt;stream&gt;.error.txt</c> for <c>&lt;stream&gt;.records</c>, <c>.windows.error.txt</c> for <c>.windows</c>,
    /// <c>tables.error.txt</c> for <c>tables.bin</c>, and the reverse) is deleted, so an error file never sits beside the
    /// output it stands in place of. On a failure the temporary file is deleted and the exception rethrown.
    /// </summary>
    /// <exception cref="IOException">The file cannot be written or renamed, or its other form cannot be removed.</exception>
    /// <exception cref="UnauthorizedAccessException">The file may not be written, or its other form may not be removed.</exception>
    private static void WriteReplacing(string folder, string file, string otherForm, byte[] bytes)
    {
        var temp = TempPath(folder, file);
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, Path.Combine(folder, file), overwrite: true);
        }
        catch
        {
            DeleteQuietly(temp);
            throw;
        }

        File.Delete(Path.Combine(folder, otherForm));
    }

    /// <summary>A new temporary file's path beside <paramref name="file"/> in <paramref name="folder"/>: <c>&lt;file&gt;.&lt;guid&gt;.tmp</c>, never an output's name.</summary>
    private static string TempPath(string folder, string file) => Path.Combine(folder, $"{file}.{Guid.NewGuid():N}.tmp");

    /// <summary>Deletes a temporary file if it exists; a failure to delete it must not hide the write's own exception.</summary>
    private static void DeleteQuietly(string temp)
    {
        try
        {
            File.Delete(temp);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The write's exception is the one the caller needs; a leftover .tmp file is no output.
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

/// <summary>
/// The agreement phase's production runner until tasks.md T162 (contracts/vehicles-cli.md#vehicles-select-run): each
/// work directory's builds run in a child process, <c>simcore agreement run-build --work &lt;dir&gt; --build &lt;build&gt;</c>
/// (<see cref="InProcessAgreementRunner.RunBuild"/>), started through the run's <see cref="IChildProcessLauncher"/> with
/// the request's <see cref="AgreementRunRequest.Environment"/>, the candidate's, as its whole environment, so Bepu's
/// builds step under its vector pin (research R8) whatever environment <c>vehicles select run</c> itself has, and no
/// other candidate's do. Like the in-process runner, it computes a work directory once, in one child for the first build
/// asked for, and copies those files to each later build; a child that exits otherwise than 0, or runs past
/// <see cref="SelectionRun.AgreementTimeout"/>, leaves every build of its work directory <c>NotRun</c> with the child's
/// last message.
/// </summary>
public sealed class ChildProcessAgreementRunner : IAgreementRunner
{
    /// <summary>The child's phase, as the launcher sees it.</summary>
    public const string Phase = SelectionRun.AgreementPhaseName;

    private readonly IChildProcessLauncher _launcher;

    private readonly ConcurrentDictionary<string, Lazy<(string? Source, string? Reason)>> _computed = new(StringComparer.Ordinal);

    /// <summary>A runner whose children <paramref name="launcher"/> starts.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="launcher"/> is null.</exception>
    public ChildProcessAgreementRunner(IChildProcessLauncher launcher)
    {
        ArgumentNullException.ThrowIfNull(launcher);
        _launcher = launcher;
    }

    /// <inheritdoc />
    public AgreementRunResult Run(AgreementRunRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var work = Path.GetFullPath(request.WorkDirectory);
        var target = Path.Combine(work, request.Build);
        var (source, reason) = _computed.GetOrAdd(work, _ => new Lazy<(string?, string?)>(() => Compute(request, work, target))).Value;
        if (source is null)
        {
            return AgreementRunResult.NotRun(reason!);
        }

        try
        {
            InProcessAgreementRunner.CopyBuild(source, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return AgreementRunResult.NotRun($"the files of {Path.GetFileName(source)} cannot be copied to {request.Build}: {ex.Message}");
        }

        return AgreementRunResult.Done;
    }

    /// <summary>The child for the work directory's first build: its build folder, or why it did not run.</summary>
    private (string? Source, string? Reason) Compute(AgreementRunRequest request, string work, string target)
    {
        string[] arguments = ["agreement", "run-build", "--work", work, "--build", request.Build];
        var result = _launcher.Run(new ChildProcessRequest
        {
            Candidate = request.Candidate,
            Phase = Phase,
            Arguments = arguments,
            WorkingDirectory = request.RepositoryRoot,
            Environment = request.Environment,
            Timeout = SelectionRun.AgreementTimeout,
        });
        if (result.TimedOut)
        {
            return (null, string.Create(CultureInfo.InvariantCulture, $"simcore agreement run-build did not finish within {SelectionRun.AgreementTimeout.TotalMinutes} minutes and was stopped"));
        }

        if (result.ExitCode != 0)
        {
            var message = Lines(result.Stderr).LastOrDefault(line => !line.StartsWith('{')) ?? Lines(result.Stdout).LastOrDefault() ?? "no output";
            return (null, string.Create(CultureInfo.InvariantCulture, $"simcore agreement run-build exited {result.ExitCode}: {message}"));
        }

        return (target, null);
    }

    private static string[] Lines(string text) =>
        [.. text.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0)];
}
