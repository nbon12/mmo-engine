using MmoEngine.SimCore.Cli;
using MmoEngine.SimCore.Cli.Commands;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Locks;
using MmoEngine.SimCore.Vehicles.Server.Checks;
using Serilog.Core;

namespace MmoEngine.SimCore.Vehicles.Tests.Cli;

/// <summary>
/// The <c>vehicles</c> commands' own refusals and defaults that the command tests leave out
/// (specs/016-vehicle-physics-selection/contracts/vehicles-cli.md, <c>vehicles</c> commands: exit 2 for a usage error or an
/// input the command cannot read or write; tasks.md T134). Each command runs in process with the repository root as the
/// repository it reads (<see cref="SimcoreCli.RunInProcess(string[])"/>), with absolute paths into its own temporary
/// directory; the committed files are only read.
/// </summary>
public sealed class VehiclesCommandRefusalTests
{
    /// <summary>
    /// Rows of <see cref="EachRefusalExitsTwoWithItsLine"/>: the case, the arguments (<c>&lt;dir&gt;</c> standing for the
    /// row's temporary directory), and the stderr line, exactly, or as the line's start when it ends with <c>…</c>.
    /// </summary>
    public static TheoryData<string, string[], string> Refusals => new()
    {
        {
            "content-out-in-a-missing-folder",
            ["vehicles", "content", "generate", "--out", "<dir>/no-folder/world.mmcd"],
            "vehicles content generate: <dir>/no-folder/world.mmcd: the file cannot be written (…"
        },
        {
            "checks-seeds-zero",
            ["vehicles", "checks", "--engine", "fixture", "--seeds", "0"],
            "vehicles checks: --seeds 0: give <first>-<last> or one number, with 1 <= first <= last <= 999"
        },
        {
            "checks-selection-config-invalid",
            ["vehicles", "checks", "--engine", "fixture", "--selection-config", "<dir>/selection.json"],
            "vehicles checks: <dir>/selection.json: …"
        },
        {
            "checks-out-a-directory",
            ["vehicles", "checks", "--engine", "fixture", "--out", "<dir>"],
            "vehicles checks: --out <dir>: the file cannot be written (it is a directory)"
        },
        {
            "checks-out-with-a-null-character",
            ["vehicles", "checks", "--engine", "fixture", "--json", "<dir>/a\0b.json"],
            "vehicles checks: --json <dir>/a\0b.json: the file cannot be written (…"
        },
        {
            "license-scan-out-a-directory",
            ["vehicles", "license", "scan", "--engine", "fixture", "--target", "server", "--inputs", "<dir>", "--out", "<dir>"],
            "vehicles license scan: --out <dir>: the file cannot be written (it is a directory)"
        },
        {
            "license-scan-inputs-without-a-build",
            ["vehicles", "license", "scan", "--engine", "fixture", "--target", "server", "--inputs", "<dir>", "--out", "<dir>/server.inventory.json"],
            "vehicles license scan: fixture server: …"
        },
    };

    /// <summary>
    /// contracts/vehicles-cli.md (exit 2, nothing on stdout, the reason on stderr): Given the row's input, a vehicle world
    /// written into a folder that does not exist, a <c>--seeds</c> of 0, a selection configuration that does not validate
    /// (an empty JSON object), an <c>--out</c> that is a directory or a <c>--json</c> holding a null character, a license
    /// scan whose <c>--out</c> is a directory or whose <c>--inputs</c> hold no build, When the command runs, Then it exits 2,
    /// prints nothing on stdout, prints the row's line on stderr, and writes no file into the row's directory.
    /// </summary>
    [Theory]
    [MemberData(nameof(Refusals))]
    public void EachRefusalExitsTwoWithItsLine(string caseName, string[] arguments, string line)
    {
        using var directory = TempDirectories.Create("vehicles-refusal");
        File.WriteAllText(directory.Combine("selection.json"), "{}\n");
        var before = Directory.GetFileSystemEntries(directory.Path).Order(StringComparer.Ordinal).ToArray();
        var args = arguments.Select(a => a.Replace("<dir>", directory.Path, StringComparison.Ordinal)).ToArray();

        var (exit, stdout, stderr) = SimcoreCli.RunInProcess(args);

        var label = $"{caseName}: simcore {string.Join(' ', args)} (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 2, $"{label}: exit {exit}, not 2");
        Assert.Equal(string.Empty, stdout);
        var expected = line.Replace("<dir>", directory.Path, StringComparison.Ordinal);
        if (expected.EndsWith('…'))
        {
            Assert.Contains(stderr.Split('\n'), l => l.StartsWith(expected[..^1], StringComparison.Ordinal));
        }
        else
        {
            Assert.Contains(expected, stderr.Split('\n'));
        }

        Assert.Equal(before, Directory.GetFileSystemEntries(directory.Path).Order(StringComparer.Ordinal).ToArray());
    }

    /// <summary>
    /// contracts/vehicles-cli.md#vehicles-select-run (<c>MMO_RUNNER_CLASS</c> is required, and <c>--work</c> must not exist
    /// or be empty; exit 2): Given a <c>--work</c> directory that holds a file, When <c>vehicles select run</c> runs, Then it
    /// exits 2 with nothing on stdout, and its stderr's line is the run's first refusal: <c>vehicles select run:
    /// MMO_RUNNER_CLASS is required: the report names the runner class its numbers were measured on</c> when the variable
    /// is not set in this process, else <c>vehicles select run: --work &lt;dir&gt;: the directory is not empty</c>; nothing
    /// is written.
    /// </summary>
    [Fact]
    public void SelectRunRefusesBeforeItRuns()
    {
        using var directory = TempDirectories.Create("select-run-refused");
        var work = directory.Combine("work");
        Directory.CreateDirectory(work);
        File.WriteAllText(Path.Combine(work, "earlier.txt"), "an earlier run\n");
        var report = directory.Combine("report.json");

        var (exit, stdout, stderr) = SimcoreCli.RunInProcess(
            "vehicles", "select", "run", "--work", work, "--engines", directory.Path, "--publish", directory.Path, "--out", report);

        Assert.True(exit == 2, $"vehicles select run exited {exit}, not 2; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(string.Empty, stdout);
        var expected = string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(VehiclesCommand.RunnerClassVariable))
            ? "vehicles select run: MMO_RUNNER_CLASS is required: the report names the runner class its numbers were measured on"
            : $"vehicles select run: --work {work}: the directory is not empty";
        Assert.Contains(expected, stderr.Split('\n'));
        Assert.False(File.Exists(report), $"vehicles select run wrote {report}");
        Assert.Equal([Path.Combine(work, "earlier.txt")], Directory.GetFileSystemEntries(work));
    }

    /// <summary>
    /// The defaults the options take (contracts/vehicles-cli.md): Given <c>vehicles content generate</c> and <c>vehicles
    /// select run</c> parsed with no <c>--out</c> and no <c>--status-inputs</c>, When their values are read outside any
    /// in-process run, Then they are exactly <c>simcore/vehicles/content/vehicle-world.mmcd</c> and
    /// <c>simcore/vehicles/fixtures/statuses</c>, paths relative to the repository in the working directory.
    /// </summary>
    [Fact]
    public void DefaultsAreTheCommittedPathsRelativeToTheRepository()
    {
        var root = Program.CreateRootCommand();

        var content = root.Parse(["vehicles", "content", "generate"]);
        var select = root.Parse(["vehicles", "select", "run", "--work", "w", "--engines", "e", "--publish", "p", "--out", "o"]);

        Assert.Empty(content.Errors);
        Assert.Empty(select.Errors);
        Assert.Equal("simcore/vehicles/content/vehicle-world.mmcd", content.GetValue<string>("--out"));
        Assert.Equal("simcore/vehicles/fixtures/statuses", select.GetValue<string>("--status-inputs"));
    }

    /// <summary>
    /// <c>vehicles lockcount</c>'s output of a counted window with rejections (contracts/vehicles-cli.md: a counted step
    /// with a rejection is exit 2, the window's steps being valid steady-state steps): Given a window of 1,000 steps of
    /// <c>steady-8</c> after 300 warm-up steps with no lock and 3 rejections, When it is written, Then the summary line is
    /// printed and the exit code is 2 with exactly the line <c>vehicles lockcount: the counted window had 3 rejections; its
    /// steps must all be valid steady-state steps</c> on stderr.
    /// </summary>
    [Fact]
    public void ALockCountWithRejectionsExitsTwo()
    {
        var result = LockCountResult.FromCounts("fixture", "steady-8", 300, 1000, 3, [], []);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exit = VehiclesCommand.WriteLockCount("fixture", new LockCountRun("steady-8", result, null, null), stdout, stderr, Logger.None);

        Assert.Equal(2, exit);
        Assert.Equal("fixture: 0 lock calls over 1000 steps of steady-8 after 300 warm-up steps, 3 rejections\n", stdout.ToString());
        Assert.Equal("vehicles lockcount: the counted window had 3 rejections; its steps must all be valid steady-state steps\n", stderr.ToString());
    }

    /// <summary>
    /// A check that did not run (contracts/selection-report.md, a <c>NotRun</c> check): Given US1 scenario 12 not run, with
    /// no stream, no value and no failure, When <c>vehicles checks</c> prints its line, Then the line is exactly
    /// <c>US1.12 none: notrun none (bound )</c>.
    /// </summary>
    [Fact]
    public void ACheckThatDidNotRunPrintsNotrun()
    {
        var result = new CheckResult { Scenario = "US1.12", Verdict = CheckVerdict.NotRun, NotRunReason = "the lock count is a separate command" };

        Assert.Equal("US1.12 none: notrun none (bound )", VehiclesCommand.CheckLine(result));
    }
}
