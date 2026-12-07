using System.Diagnostics;
using MmoEngine.SimCore.Cli;
using MmoEngine.SimCore.Server;

namespace MmoEngine.SimCore.Tests.Support;

/// <summary>
/// Runs the <c>simcore</c> CLI in process, with the environment fixed to <c>Development</c> so no test
/// reads or sets the process's <c>DOTNET_ENVIRONMENT</c>, or in a fresh child process with
/// <see cref="RunInFreshProcess(string[])"/>. Callers pass paths rooted at <see cref="RepoPaths.Root"/> or at a
/// <see cref="TempDirectories"/> directory, never relative ones, unless the child's working directory is
/// one they chose (<see cref="RunInFreshProcess(string, IReadOnlyDictionary{string, string}, string[])"/>).
/// </summary>
public static class SimcoreCli
{
    /// <summary>How long <see cref="RunInFreshProcess"/> waits before it kills the child and fails.</summary>
    public static readonly TimeSpan FreshProcessTimeout = TimeSpan.FromMinutes(5);

    /// <summary>The exit code and everything written to stdout and stderr.</summary>
    public static (int Exit, string Stdout, string Stderr) Run(params string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = Program.Run(args, stdout, stderr, environmentName: "Development");
        return (exit, stdout.ToString(), stderr.ToString());
    }

    /// <summary>
    /// The <c>simcore.dll</c> that ships: the CLI project's own build output for the tests' configuration and target
    /// framework (<c>src/MmoEngine.SimCore.Cli/bin/&lt;configuration&gt;/&lt;framework&gt;/simcore.dll</c>, beside every
    /// assembly it loads, the vehicle adapters among them), which every child process of the tests runs. Not the copy
    /// beside the tests: <c>coverlet.collector</c> instruments that one in place when the tests run with coverage, as CI
    /// runs them, so a child of it would run, time and measure a build that never ships.
    /// </summary>
    /// <exception cref="FileNotFoundException">The CLI project has not been built.</exception>
    public static string ShippedSimcore => RepoPaths.BuildOutput("MmoEngine.SimCore.Cli", "simcore.dll");

    /// <summary>
    /// Runs <c>dotnet &lt;<see cref="ShippedSimcore"/>&gt; &lt;args&gt;</c> in a child process,
    /// so nothing the test process has loaded or computed can reach the run, with the working directory
    /// <see cref="RepoPaths.Root"/> and <c>DOTNET_ENVIRONMENT=Test</c>: the overload below with that
    /// directory and no environment entry.
    /// </summary>
    /// <returns>The exit code and everything the child wrote to stdout and stderr.</returns>
    public static (int Exit, string Stdout, string Stderr) RunInFreshProcess(params string[] args) =>
        RunInFreshProcess(RepoPaths.Root, new Dictionary<string, string?>(StringComparer.Ordinal), args);

    /// <summary>
    /// Runs <c>dotnet &lt;<see cref="ShippedSimcore"/>&gt; &lt;args&gt;</c> in a child process
    /// whose working directory is <paramref name="workingDirectory"/>. The child inherits the test
    /// process's environment, then each entry of <paramref name="environment"/>, in ordinal order of its
    /// name, is set to its value, or removed from the child's environment when its value is null, and
    /// <c>DOTNET_ENVIRONMENT=Test</c> is still set last. The dotnet host is the one running the tests
    /// (<c>DOTNET_HOST_PATH</c>) when set. A child still running after <see cref="FreshProcessTimeout"/> is
    /// killed with its process tree and the test fails, naming the arguments.
    /// </summary>
    /// <exception cref="DirectoryNotFoundException"><paramref name="workingDirectory"/> does not exist.</exception>
    /// <exception cref="FileNotFoundException">The CLI project has not been built (<see cref="ShippedSimcore"/>).</exception>
    /// <returns>The exit code and everything the child wrote to stdout and stderr.</returns>
    public static (int Exit, string Stdout, string Stderr) RunInFreshProcess(
        string workingDirectory,
        IReadOnlyDictionary<string, string?> environment,
        params string[] args)
    {
        ArgumentException.ThrowIfNullOrEmpty(workingDirectory);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(args);
        if (!Directory.Exists(workingDirectory))
        {
            throw new DirectoryNotFoundException($"The child's working directory {workingDirectory} does not exist.");
        }

        var dll = ShippedSimcore;
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = workingDirectory,
        };
        start.ArgumentList.Add(dll);
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        foreach (var name in environment.Keys.Order(StringComparer.Ordinal))
        {
            var value = environment[name];
            if (value is null)
            {
                start.Environment.Remove(name);
            }
            else
            {
                start.Environment[name] = value;
            }
        }

        start.Environment[SimEnvironment.VariableName] = "Test";
        using var process = Process.Start(start)
            ?? throw new InvalidOperationException($"simcore {string.Join(' ', args)} did not start.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(FreshProcessTimeout))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            Assert.Fail($"simcore {string.Join(' ', args)} did not exit within {FreshProcessTimeout.TotalMinutes} minutes and was killed.");
        }

        process.WaitForExit();
        return (process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }
}
