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
/// the dotnet host the running process uses), each in its own new temporary work directory laid out with the engine's
/// pin file and identity inputs copied from the repository, so each child computes the engine's identity itself; both
/// paths are passed absolute, and each child inherits this process's environment. It passes when both exit 0: a
/// <c>match</c> line means every step's full and version 1 part hashes equal the committed expected hashes, so the two
/// runs equal each other. The work directories are deleted once both exit.
/// </para>
/// <para>
/// <c>processes</c> is the child runs, 2; <c>differingSteps</c> counts the distinct divergences (stream and first
/// divergent step) the children report, at most <c>maxDifferingSteps</c>, 0; both are measured on a pass and on
/// <c>ServerNotReproducible</c> only, a step fault or a stream not comparable leaving every value out. A <c>DIVERGED
/// stream</c> report fails the check with <c>ServerNotReproducible</c> <c>{stream, step}</c>, the first child's first
/// report (else the second's); a <c>REFUSED stream &lt;name&gt;: step &lt;n&gt; faulted: …</c> line with
/// <c>StepFaulted</c>; a <c>NOT COMPARABLE stream</c> line with <c>StreamNotComparable</c>. Any other exit, or a child
/// still running after <see cref="ChildTimeout"/>, means the check cannot run (<see cref="VehicleChecksException"/>). A
/// passing result names the folder's first stream in ordinal order.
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

    /// <summary>The check's bound: no step differs.</summary>
    internal static CheckValues Bounds => CheckValues.Of(("maxDifferingSteps", 0.0));

    /// <summary>Runs the two child <c>streams verify</c> processes over <paramref name="streamsDirectory"/>'s streams.</summary>
    /// <exception cref="ArgumentException">An argument is null or empty.</exception>
    /// <exception cref="VehicleChecksException">The folder holds no stream, or a child cannot run, exits otherwise or times out.</exception>
    /// <exception cref="IOException">A work directory cannot be laid out.</exception>
    public static CheckResult Evaluate(string engine, string repositoryRoot, string streamsDirectory, string contentDirectory, string? fault = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(engine);
        ArgumentException.ThrowIfNullOrEmpty(repositoryRoot);
        ArgumentException.ThrowIfNullOrEmpty(streamsDirectory);
        ArgumentException.ThrowIfNullOrEmpty(contentDirectory);
        var streams = Path.GetFullPath(streamsDirectory);
        var content = Path.GetFullPath(contentDirectory);
        var names = Directory.GetFiles(streams, "*.mmrs").Select(Path.GetFileNameWithoutExtension).OfType<string>().Order(StringComparer.Ordinal).ToArray();
        if (names.Length == 0)
        {
            throw new VehicleChecksException($"{streamsDirectory}: the directory holds no stream");
        }

        List<string> args = ["streams", "verify", "--engine", engine, "--dir", streams, "--content", content];
        if (fault is not null)
        {
            args.AddRange(["--fault", fault]);
        }

        var outputs = new ChildOutput[Processes];
        var works = new string[Processes];
        try
        {
            for (var p = 0; p < Processes; p++)
            {
                works[p] = WorkDirectory(engine, repositoryRoot);
            }

            var children = new List<(Process Process, Task<string> Stdout, Task<string> Stderr)>(Processes);
            try
            {
                for (var p = 0; p < Processes; p++)
                {
                    children.Add(Start(works[p], args));
                }

                for (var p = 0; p < Processes; p++)
                {
                    outputs[p] = Wait(children[p], args);
                }
            }
            catch
            {
                foreach (var (process, _, _) in children)
                {
                    StopAndDispose(process);
                }

                throw;
            }
        }
        finally
        {
            foreach (var work in works.OfType<string>())
            {
                TryDelete(work);
            }
        }

        return Decide(names[0], outputs, args);
    }

    /// <summary>The check's result from the two children's exits and output.</summary>
    private static CheckResult Decide(string firstStream, ChildOutput[] outputs, List<string> args)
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
        var measured = CheckValues.Of(("differingSteps", differing), ("processes", Processes));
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

    /// <summary>Starts <c>simcore &lt;args&gt;</c> in <paramref name="work"/>, its output read as it is written.</summary>
    private static (Process Process, Task<string> Stdout, Task<string> Stderr) Start(string work, List<string> args)
    {
        var dll = Path.Combine(AppContext.BaseDirectory, "simcore.dll");
        if (!File.Exists(dll))
        {
            throw new VehicleChecksException($"{dll} does not exist; US1 scenario 8 runs simcore streams verify in child processes");
        }

        var start = new ProcessStartInfo(DotnetHost())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = work,
        };
        start.ArgumentList.Add(dll);
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        var process = Process.Start(start) ?? throw new VehicleChecksException($"simcore {string.Join(' ', args)} did not start");
        return (process, process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
    }

    /// <summary>Waits for a child and returns what it did; a child still running after <see cref="ChildTimeout"/> is stopped.</summary>
    private static ChildOutput Wait((Process Process, Task<string> Stdout, Task<string> Stderr) child, List<string> args)
    {
        using var process = child.Process;
        if (!process.WaitForExit(ChildTimeout))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            throw new VehicleChecksException($"simcore {string.Join(' ', args)} did not exit within {ChildTimeout.TotalMinutes} minutes and was stopped");
        }

        process.WaitForExit();
        return new ChildOutput(process.ExitCode, child.Stdout.GetAwaiter().GetResult(), child.Stderr.GetAwaiter().GetResult());
    }

    /// <summary>Stops <paramref name="process"/> if it is still running, and disposes it.</summary>
    private static void StopAndDispose(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Disposed by Wait already, or exited meanwhile: nothing is left running.
        }
        finally
        {
            process.Dispose();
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

    /// <summary>A child's exit code and output.</summary>
    private sealed record ChildOutput(int Exit, string Stdout, string Stderr);
}
