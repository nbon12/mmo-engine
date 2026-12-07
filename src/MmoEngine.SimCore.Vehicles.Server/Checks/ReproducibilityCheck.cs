using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MmoEngine.SimCore.Vehicles.Server.Checks;

/// <summary>
/// US1 scenario 8's check (specs/016-vehicle-physics-selection/spec.md; contracts/vehicles-cli.md, <c>vehicles
/// checks</c>): "Given any committed vehicle stream of a candidate, When it is stepped in two separate processes on that
/// candidate's server build, Then the check passes only if the per-step state hashes are identical and equal the
/// stream's committed expected hashes."
/// </summary>
/// <remarks>
/// <para>
/// It runs <c>simcore streams verify --engine &lt;engine&gt; --dir &lt;streams&gt; --content &lt;content&gt;</c>, with
/// <c>--fault</c> when one is given, in two child processes at once (<c>dotnet &lt;AppContext.BaseDirectory&gt;/simcore.dll</c>,
/// the running build's own <c>simcore</c>, with the dotnet host the running process uses), each in its own new temporary
/// work directory laid out with the engine's pin file and identity inputs copied from the repository, so each child
/// computes the engine's identity itself; both paths are passed absolute, and each child inherits this process's
/// environment. It passes when both exit 0: a
/// <c>match</c> line means every step's full and version 1 part hashes equal the committed expected hashes, so the two
/// runs equal each other. The work directories are deleted once both exit. The children are started through an
/// <see cref="IChildLauncher"/>, the process launcher in production, so the tests can record each launch.
/// </para>
/// <para>
/// <c>processes</c> is the number of child runs whose exit and output the check collected, 2 whenever it decides;
/// <c>differingSteps</c> counts the distinct divergences (stream and first divergent step) the children report, at most
/// <c>maxDifferingSteps</c>, 0; both are measured on a pass and on <c>ServerNotReproducible</c> only, a step fault or a
/// stream not comparable leaving every value out. A <c>DIVERGED stream</c> report fails the check with
/// <c>ServerNotReproducible</c> <c>{stream, step}</c>, the first child's first report (else the second's); a
/// <c>REFUSED stream &lt;name&gt;: step &lt;n&gt; faulted: …</c> line with <c>StepFaulted</c>; a <c>NOT COMPARABLE
/// stream</c> line with <c>StreamNotComparable</c>. Any other exit, a child still running after
/// <see cref="ChildTimeout"/>, a <c>simcore.dll</c> missing beside the running one, a work directory that cannot be laid
/// out or a dotnet host that cannot be started means the check cannot run (<see cref="VehicleChecksException"/>, whose
/// message starts <c>US1.8: </c> for the last two). A passing result names the folder's first stream in ordinal order.
/// </para>
/// </remarks>
public static partial class ReproducibilityCheck
{
    /// <summary>The scenario.</summary>
    public const string Scenario = "US1.8";

    /// <summary>The child <c>streams verify</c> runs the check makes.</summary>
    public const int Processes = 2;

    /// <summary>How long each child may run before the check stops it and cannot run.</summary>
    public static readonly TimeSpan ChildTimeout = TimeSpan.FromMinutes(30);

    /// <summary>Starts a child run of <c>simcore</c>: the process launcher in production, a recording one in the tests.</summary>
    internal interface IChildLauncher
    {
        /// <summary>Starts <c>simcore &lt;request.Arguments&gt;</c> in <c>request.WorkingDirectory</c>.</summary>
        /// <exception cref="VehicleChecksException">The child did not start.</exception>
        /// <exception cref="System.ComponentModel.Win32Exception">The dotnet host cannot be started.</exception>
        IChildRun Start(ChildRequest request);
    }

    /// <summary>A started child run; disposing it stops the child if it is still running.</summary>
    internal interface IChildRun : IDisposable
    {
        /// <summary>Waits for the child to exit and returns what it did.</summary>
        /// <exception cref="VehicleChecksException">The child was still running after <see cref="ChildTimeout"/> and was stopped.</exception>
        ChildOutput Wait();
    }

    /// <summary>The check's bound: no step differs.</summary>
    internal static CheckValues Bounds => CheckValues.Of(("maxDifferingSteps", 0.0));

    /// <summary>Runs the two child <c>streams verify</c> processes over <paramref name="streamsDirectory"/>'s streams.</summary>
    /// <exception cref="ArgumentException">An argument is null or empty.</exception>
    /// <exception cref="VehicleChecksException">
    /// The folder holds no stream or cannot be listed, a work directory cannot be laid out, or a child cannot start,
    /// exits otherwise or times out.
    /// </exception>
    public static CheckResult Evaluate(string engine, string repositoryRoot, string streamsDirectory, string contentDirectory, string? fault = null) =>
        Evaluate(engine, repositoryRoot, streamsDirectory, contentDirectory, fault, RunningSimcore);

    /// <summary>
    /// The <c>simcore.dll</c> the check's children run in production: the one beside the running application,
    /// <c>&lt;AppContext.BaseDirectory&gt;/simcore.dll</c>, so <c>vehicles checks</c> and the selection run's server-checks
    /// child start the build that is running them.
    /// </summary>
    internal static string RunningSimcore => Path.Combine(AppContext.BaseDirectory, "simcore.dll");

    /// <summary>
    /// <see cref="Evaluate(string, string, string, string, string?)"/> with the two children running
    /// <paramref name="simcore"/>, a <c>simcore.dll</c>, through the process launcher: <see cref="RunningSimcore"/> in
    /// production; the tests pass the CLI project's own build output, because the copy beside the tests is the one
    /// <c>coverlet.collector</c> instruments in place when they run with coverage.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is null or empty.</exception>
    /// <exception cref="VehicleChecksException">As the public overload says.</exception>
    internal static CheckResult Evaluate(
        string engine,
        string repositoryRoot,
        string streamsDirectory,
        string contentDirectory,
        string? fault,
        string simcore)
    {
        ArgumentException.ThrowIfNullOrEmpty(simcore);
        return Evaluate(engine, repositoryRoot, streamsDirectory, contentDirectory, fault, new ProcessLauncher(simcore));
    }

    /// <summary>
    /// <see cref="Evaluate(string, string, string, string, string?)"/> with <paramref name="launcher"/> starting the
    /// two children, each in its own work directory with the same arguments.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is null or empty.</exception>
    /// <exception cref="VehicleChecksException">As the public overload says.</exception>
    internal static CheckResult Evaluate(
        string engine,
        string repositoryRoot,
        string streamsDirectory,
        string contentDirectory,
        string? fault,
        IChildLauncher launcher)
    {
        ArgumentException.ThrowIfNullOrEmpty(engine);
        ArgumentException.ThrowIfNullOrEmpty(repositoryRoot);
        ArgumentException.ThrowIfNullOrEmpty(streamsDirectory);
        ArgumentException.ThrowIfNullOrEmpty(contentDirectory);
        ArgumentNullException.ThrowIfNull(launcher);
        var streams = Path.GetFullPath(streamsDirectory);
        var content = Path.GetFullPath(contentDirectory);
        string[] names;
        try
        {
            names = Directory.GetFiles(streams, "*.mmrs").Select(Path.GetFileNameWithoutExtension).OfType<string>().Order(StringComparer.Ordinal).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new VehicleChecksException($"{streamsDirectory}: the streams cannot be listed ({ex.Message})", ex);
        }

        if (names.Length == 0)
        {
            throw new VehicleChecksException($"{streamsDirectory}: the directory holds no stream");
        }

        List<string> args = ["streams", "verify", "--engine", engine, "--dir", streams, "--content", content];
        if (fault is not null)
        {
            args.AddRange(["--fault", fault]);
        }

        var outputs = new List<ChildOutput>(Processes);
        var works = new List<string>(Processes);
        var runs = new List<IChildRun>(Processes);
        try
        {
            for (var p = 0; p < Processes; p++)
            {
                works.Add(WorkDirectory(engine, repositoryRoot));
            }

            foreach (var work in works)
            {
                runs.Add(launcher.Start(new ChildRequest(work, args)));
            }

            foreach (var run in runs)
            {
                outputs.Add(run.Wait());
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            // contracts/vehicles-cli.md, vehicles checks: a child process the checks cannot run is exit 2, not a check verdict.
            throw new VehicleChecksException($"{Scenario}: the child streams verify runs cannot be set up ({ex.Message})", ex);
        }
        finally
        {
            // Stops any child still running (a later one failed to start, or a wait timed out), then removes the work.
            foreach (var run in runs)
            {
                run.Dispose();
            }

            foreach (var work in works)
            {
                TryDelete(work);
            }
        }

        return Decide(names[0], outputs, args);
    }

    /// <summary>The check's result from the children's exits and output, <paramref name="outputs"/> the ones collected.</summary>
    private static CheckResult Decide(string firstStream, IReadOnlyList<ChildOutput> outputs, IReadOnlyList<string> args)
    {
        var divergences = new List<(string Stream, uint Step)>();
        (string Stream, uint Step, string Fault)? stepFault = null;
        (string Stream, string Detail)? notComparable = null;
        foreach (var output in outputs)
        {
            foreach (var line in output.Stdout.Split('\n').Select(l => l.TrimEnd('\r')))
            {
                if (DivergedLine().Match(line) is { Success: true } diverged)
                {
                    divergences.Add((diverged.Groups["name"].Value, uint.Parse(diverged.Groups["step"].Value, CultureInfo.InvariantCulture)));
                }
                else if (stepFault is null && FaultedLine().Match(line) is { Success: true } faulted)
                {
                    stepFault = (faulted.Groups["name"].Value, uint.Parse(faulted.Groups["step"].Value, CultureInfo.InvariantCulture), faulted.Groups["fault"].Value);
                }
                else if (notComparable is null && NotComparableLine().Match(line) is { Success: true } other)
                {
                    notComparable = (other.Groups["name"].Value, other.Groups["detail"].Value);
                }
            }
        }

        var differing = divergences.Distinct().Count();
        var measured = CheckValues.Of(("differingSteps", differing), ("processes", outputs.Count));
        if (divergences.Count > 0)
        {
            var (stream, step) = divergences[0];
            return CheckResults.Of(
                Scenario,
                measured,
                Bounds,
                new CheckFailure { Reason = CheckReasons.ServerNotReproducible, Stream = stream, Step = step, Measured = differing, Bound = 0.0 },
                stream);
        }

        // A step fault or a stream that is not comparable measured nothing: its values are left out
        // (contracts/selection-report.md, Check values), and vehicles checks prints the step or the reason in their place.
        if (stepFault is { } fault)
        {
            return CheckResults.Of(
                Scenario,
                CheckValues.Empty,
                Bounds,
                new CheckFailure { Reason = CheckReasons.StepFaulted, Stream = fault.Stream, Step = fault.Step, Fault = fault.Fault },
                fault.Stream);
        }

        if (notComparable is { } refused)
        {
            return CheckResults.Of(
                Scenario,
                CheckValues.Empty,
                Bounds,
                new CheckFailure { Reason = CheckReasons.StreamNotComparable, Stream = refused.Stream, Condition = refused.Detail },
                refused.Stream);
        }

        foreach (var output in outputs.Where(o => o.Exit != 0))
        {
            var exited = string.Create(CultureInfo.InvariantCulture, $"simcore {string.Join(' ', args)} exited {output.Exit}: {output.Stderr.Trim()} {output.Stdout.Trim()}");
            throw new VehicleChecksException(exited.TrimEnd());
        }

        return CheckResults.Of(Scenario, measured, Bounds, null, firstStream);
    }

    /// <summary>A new temporary directory holding the engine's pin file and identity inputs at their repository paths.</summary>
    private static string WorkDirectory(string engine, string repositoryRoot)
    {
        var work = Path.Combine(Path.GetTempPath(), "simcore-us1.8-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var pin = EngineCatalog.ReadPinFile(engine, repositoryRoot);
            Copy(EngineCatalog.PinFilePath(engine, repositoryRoot), EngineCatalog.PinFilePath(engine, work));
            foreach (var input in pin.IdentityInputs)
            {
                var parts = input.Split('/');
                Copy(Path.Combine(repositoryRoot, Path.Combine(parts)), Path.Combine(work, Path.Combine(parts)));
            }
        }
        catch
        {
            TryDelete(work);
            throw;
        }

        return work;
    }

    private static void Copy(string source, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
    }

    private static void TryDelete(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A work directory left behind is only a temporary file; the check's result does not depend on it.
        }
    }

    /// <summary>The dotnet host: the running process when it is one, else <c>DOTNET_HOST_PATH</c>, else <c>dotnet</c> on the path.</summary>
    private static string DotnetHost()
    {
        var current = Environment.ProcessPath;
        if (current is not null && string.Equals(Path.GetFileNameWithoutExtension(current), "dotnet", StringComparison.Ordinal))
        {
            return current;
        }

        return Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host ? host : "dotnet";
    }

    [GeneratedRegex(@"^DIVERGED stream (?<name>\S+), build server, first divergent step (?<step>[0-9]+), against the expected hashes$", RegexOptions.CultureInvariant)]
    private static partial Regex DivergedLine();

    [GeneratedRegex(@"^REFUSED stream (?<name>\S+): step (?<step>[0-9]+) faulted: (?<fault>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex FaultedLine();

    [GeneratedRegex(@"^NOT COMPARABLE stream (?<name>\S+): (?<detail>.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex NotComparableLine();

    /// <summary>A child run to start: its working directory and its <c>simcore</c> arguments.</summary>
    internal sealed record ChildRequest(string WorkingDirectory, IReadOnlyList<string> Arguments);

    /// <summary>A child's exit code and output.</summary>
    internal sealed record ChildOutput(int Exit, string Stdout, string Stderr);

    /// <summary>
    /// The production launcher: <c>dotnet &lt;simcore&gt; &lt;arguments&gt;</c>, <c>simcore</c> a <c>simcore.dll</c>
    /// (<see cref="RunningSimcore"/> in production), with the dotnet host <see cref="DotnetHost"/> names, its output read
    /// as it is written.
    /// </summary>
    private sealed class ProcessLauncher(string simcore) : IChildLauncher
    {
        public IChildRun Start(ChildRequest request)
        {
            if (!File.Exists(simcore))
            {
                throw new VehicleChecksException($"{simcore} does not exist; US1 scenario 8 runs simcore streams verify in child processes");
            }

            var start = new ProcessStartInfo(DotnetHost())
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                WorkingDirectory = request.WorkingDirectory,
            };
            start.ArgumentList.Add(simcore);
            foreach (var arg in request.Arguments)
            {
                start.ArgumentList.Add(arg);
            }

            var command = $"simcore {string.Join(' ', request.Arguments)}";
            var process = Process.Start(start) ?? throw new VehicleChecksException($"{command} did not start");
            return new ProcessRun(process, command);
        }
    }

    /// <summary>A started <c>simcore</c> process; a child still running after <see cref="ChildTimeout"/> is stopped.</summary>
    private sealed class ProcessRun : IChildRun
    {
        private readonly Process _process;
        private readonly string _command;
        private readonly Task<string> _stdout;
        private readonly Task<string> _stderr;

        internal ProcessRun(Process process, string command)
        {
            _process = process;
            _command = command;
            _stdout = process.StandardOutput.ReadToEndAsync();
            _stderr = process.StandardError.ReadToEndAsync();
        }

        public ChildOutput Wait()
        {
            if (!_process.WaitForExit(ChildTimeout))
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit();
                throw new VehicleChecksException($"{_command} did not exit within {ChildTimeout.TotalMinutes} minutes and was stopped");
            }

            _process.WaitForExit();
            return new ChildOutput(_process.ExitCode, _stdout.GetAwaiter().GetResult(), _stderr.GetAwaiter().GetResult());
        }

        public void Dispose()
        {
            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                    _process.WaitForExit();
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Exited meanwhile: nothing is left running.
            }
            finally
            {
                _process.Dispose();
            }
        }
    }
}
