using MmoEngine.SimCore.Cli;

namespace MmoEngine.SimCore.Tests.Cli;

/// <summary>
/// <c>Program.Run(args, stdout, stderr)</c>, the entry <c>Main</c> calls with the console
/// (specs/015-shared-simulation-core/contracts/simcore-cli.md#settings-output-and-exit-codes; tasks.md T134): it reads
/// <c>DOTNET_ENVIRONMENT</c> from the process and runs the command tree with the writers it is given.
/// </summary>
public sealed class ProgramEntryTests
{
    /// <summary>
    /// Given a command <c>simcore</c> does not have, When the public entry runs it, Then it exits 2 (a usage error, or an
    /// unknown <c>DOTNET_ENVIRONMENT</c>, which is refused before any command runs) and writes nothing on stdout.
    /// </summary>
    [Fact]
    public void ThePublicEntryRefusesAnUnknownCommandWithExitTwo()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exit = Program.Run(["no-such-command"], stdout, stderr);

        Assert.Equal(2, exit);
        Assert.Equal(string.Empty, stdout.ToString());
        Assert.NotEqual(string.Empty, stderr.ToString());
    }
}
