using MmoEngine.SimCore.Vehicles.Selection.License;
using MmoEngine.SimCore.Vehicles.Server.Checks;

namespace MmoEngine.SimCore.Cli;

/// <summary>
/// The repository a command reads, the <c>simcore.dll</c> the command's own child processes run, and the NuGet global
/// packages folder <c>vehicles license scan</c> reads. A run of the <c>simcore</c> executable reads the repository in its
/// working directory, as the commands' contracts say (specs/016-vehicle-physics-selection/contracts/vehicles-cli.md),
/// starts its children from its own build (<see cref="ReproducibilityCheck.RunningSimcore"/>, the <c>simcore.dll</c>
/// beside the running application) and reads NuGet's folder from <c>NUGET_PACKAGES</c> or the user profile
/// (<see cref="BuildScan.DefaultPackages"/>), so production never sets any of them. A test that runs a command in its own
/// process (<see cref="Program"/>'s internal <c>Run</c>) sets them for that one call with <see cref="Use"/>: its process's
/// working directory is its output folder and its environment are shared by the tests running beside it, and the
/// <c>simcore.dll</c> beside the tests is the copy <c>coverlet.collector</c> instruments in place
/// (specs/016-vehicle-physics-selection/tasks.md T133a, T134).
/// </summary>
/// <remarks>
/// The scope is an <see cref="AsyncLocal{T}"/> value: it flows into the threads and tasks the command starts, its
/// <see cref="System.Threading.Tasks.Parallel"/> loops among them, and reaches no command another thread runs.
/// </remarks>
internal static class CommandContext
{
    private static readonly AsyncLocal<Scope?> Current = new();

    /// <summary>The repository root: the process's working directory, unless <see cref="Use"/> named one for this call.</summary>
    public static string RepositoryRoot => Current.Value?.RepositoryRoot ?? Directory.GetCurrentDirectory();

    /// <summary>
    /// The <c>simcore.dll</c> the commands' child processes run: <see cref="ReproducibilityCheck.RunningSimcore"/>, unless
    /// <see cref="Use"/> named one for this call.
    /// </summary>
    public static string ChildSimcore => Current.Value?.Simcore ?? ReproducibilityCheck.RunningSimcore;

    /// <summary>
    /// The NuGet global packages folder <c>vehicles license scan</c> reads: <see cref="BuildScan.DefaultPackages"/>, unless
    /// <see cref="Use"/> named one for this call.
    /// </summary>
    public static string NuGetPackages => Current.Value?.NuGetPackages ?? BuildScan.DefaultPackages();

    /// <summary>
    /// <paramref name="path"/>, a path relative to the repository root, as a command opens it: unchanged, so relative to
    /// the working directory, unless <see cref="Use"/> named a root for this call, and then under that root.
    /// </summary>
    public static string InRepository(string path) =>
        Current.Value is { } scope ? Path.Combine(scope.RepositoryRoot, Path.Combine(path.Split('/'))) : path;

    /// <summary>
    /// Sets <see cref="RepositoryRoot"/> to <paramref name="repositoryRoot"/>, <see cref="ChildSimcore"/> to
    /// <paramref name="simcore"/> and, when it is given, <see cref="NuGetPackages"/> to <paramref name="nugetPackages"/>
    /// until the returned scope is disposed, which restores what they were.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="repositoryRoot"/> or <paramref name="simcore"/> is null or empty, or <paramref name="nugetPackages"/> is empty.</exception>
    public static IDisposable Use(string repositoryRoot, string simcore, string? nugetPackages = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(repositoryRoot);
        ArgumentException.ThrowIfNullOrEmpty(simcore);
        if (nugetPackages is { Length: 0 })
        {
            throw new ArgumentException("The NuGet packages folder is empty.", nameof(nugetPackages));
        }

        var previous = Current.Value;
        Current.Value = new Scope(repositoryRoot, simcore, nugetPackages);
        return new Restore(previous);
    }

    private sealed record Scope(string RepositoryRoot, string Simcore, string? NuGetPackages);

    private sealed class Restore(Scope? previous) : IDisposable
    {
        public void Dispose() => Current.Value = previous;
    }
}
