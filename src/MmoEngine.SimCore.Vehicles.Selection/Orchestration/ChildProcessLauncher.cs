using System.ComponentModel;
using System.Diagnostics;

namespace MmoEngine.SimCore.Vehicles.Selection.Orchestration;

/// <summary>
/// One child process a selection phase starts (contracts/vehicles-cli.md#vehicles-select-run: "Each candidate's
/// server-side phases run in child processes of this command with the candidate's environment and a timeout per
/// phase"): <c>simcore &lt;Arguments&gt;</c> in <see cref="WorkingDirectory"/>, with exactly <see cref="Environment"/> as
/// its whole environment, stopped after <see cref="Timeout"/>.
/// </summary>
public sealed record ChildProcessRequest
{
    /// <summary>The <see cref="SelectionCandidate.Name"/> whose phase starts the child.</summary>
    public required string Candidate { get; init; }

    /// <summary>The phase, as the selection names it (<c>server checks</c>, <c>lock test</c>).</summary>
    public required string Phase { get; init; }

    /// <summary>The <c>simcore</c> arguments, the command first.</summary>
    public required IReadOnlyList<string> Arguments { get; init; }

    /// <summary>The child's working directory: the repository the run reads.</summary>
    public required string WorkingDirectory { get; init; }

    /// <summary>
    /// The child's whole environment: the run's own with the candidate's entries applied (Bepu's adds
    /// <c>DOTNET_PreferredVectorBitWidth=128</c>; every other candidate's removes it), so the launcher sets exactly this
    /// and the run's own environment never changes.
    /// </summary>
    public required IReadOnlyDictionary<string, string> Environment { get; init; }

    /// <summary>How long the child may run before it is stopped.</summary>
    public required TimeSpan Timeout { get; init; }
}

/// <summary>What a child did: its exit code, its output, and whether it was stopped at its timeout.</summary>
public sealed record ChildProcessResult(int ExitCode, string Stdout, string Stderr, bool TimedOut);

/// <summary>The selection run's seam for every child process.</summary>
public interface IChildProcessLauncher
{
    /// <summary>Runs the child <paramref name="request"/> describes to its end, or to its timeout, and returns what it did.</summary>
    ChildProcessResult Run(ChildProcessRequest request);
}

/// <summary>
/// The production launcher: <c>dotnet &lt;AppContext.BaseDirectory&gt;/simcore.dll &lt;arguments&gt;</c>, the running
/// command's own <c>simcore</c>, or the <c>simcore.dll</c> the other constructor names (the tests name the CLI project's
/// own build output, because <c>coverlet.collector</c> instruments the copy beside them in place when they run with
/// coverage), with the request's environment as the child's whole environment. A child still running at its timeout is
/// stopped with its process tree and reported <see cref="ChildProcessResult.TimedOut"/>; a child that cannot start is
/// reported with exit code −1 and the reason on its stderr, so a launch failure is the phase's reason, never the run's.
/// </summary>
public sealed class ChildProcessLauncher : IChildProcessLauncher
{
    private readonly string _simcore;

    /// <summary>A launcher of the <c>simcore.dll</c> beside the running application.</summary>
    public ChildProcessLauncher()
        : this(Path.Combine(AppContext.BaseDirectory, "simcore.dll"))
    {
    }

    /// <summary>A launcher of <paramref name="simcore"/>, a <c>simcore.dll</c>.</summary>
    /// <exception cref="ArgumentException">The path is null or empty.</exception>
    public ChildProcessLauncher(string simcore)
    {
        ArgumentException.ThrowIfNullOrEmpty(simcore);
        _simcore = simcore;
    }

    /// <inheritdoc />
    public ChildProcessResult Run(ChildProcessRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!File.Exists(_simcore))
        {
            return new ChildProcessResult(-1, string.Empty, $"{_simcore} does not exist\n", TimedOut: false);
        }

        var start = new ProcessStartInfo(DotnetHost())
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = request.WorkingDirectory,
        };
        start.ArgumentList.Add(_simcore);
        foreach (var argument in request.Arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment.Clear();
        foreach (var (name, value) in request.Environment)
        {
            start.Environment[name] = value;
        }

        Process? process;
        try
        {
            process = Process.Start(start);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            return new ChildProcessResult(-1, string.Empty, $"simcore {request.Arguments.FirstOrDefault()} did not start: {ex.Message}\n", TimedOut: false);
        }

        if (process is null)
        {
            return new ChildProcessResult(-1, string.Empty, $"simcore {request.Arguments.FirstOrDefault()} did not start\n", TimedOut: false);
        }

        using (process)
        {
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(request.Timeout))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    // It exited between the wait and the kill; its output is read below either way.
                }

                process.WaitForExit();
                return new ChildProcessResult(process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult(), TimedOut: true);
            }

            process.WaitForExit();
            return new ChildProcessResult(process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult(), TimedOut: false);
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
}
