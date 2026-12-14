using System.Globalization;
using System.Text.RegularExpressions;
using MmoEngine.SimCore.Cli.Commands;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Allocation;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Tests.Support;
using Serilog.Core;

namespace MmoEngine.SimCore.Vehicles.Tests.Allocation;

/// <summary>
/// <c>simcore vehicles allocation</c>, the selection's zero-allocation evidence (FR-025;
/// specs/016-vehicle-physics-selection/contracts/vehicles-cli.md, <c>vehicles</c> commands; contracts/selection-report.md,
/// phase 6; tasks.md T105): the engine's server build steps the steady-state source <c>steady-8</c> at 30 Hz, 300 warm-up
/// steps and then exactly 1,000 counted steps, and prints <c>&lt;engine&gt;: &lt;b&gt; bytes over 1000 steps of steady-8
/// after 300 warm-up steps, &lt;r&gt; rejections</c>, the managed bytes the stepping thread allocated across the counted
/// window; it exits 0 when no byte was counted, 1 when one was or a step faulted (its line <c>&lt;engine&gt;: steady-8
/// step &lt;s&gt; faulted: &lt;code&gt; at &lt;path&gt;</c>), and 2 when it cannot run or a counted step had a rejection.
/// The gate is <see cref="VehicleStepAllocationTests"/>; this command is the evidence the report carries, so a real
/// engine's count is recorded whichever it is (tasks.md, "Real engines' verdicts"), and the fixture's, the harness's own
/// engine, must be 0.
/// </summary>
/// <remarks>
/// The command reads the committed vehicle configuration and world, and the engine's pin file, from the repository it
/// runs in. The fixture's rows run it in process with <see cref="RepoPaths.Root"/> as that repository
/// (<see cref="SimcoreCli.RunInProcess(string[])"/>, tasks.md T134), Bepu's in a child process given Bepu's vector pin.
/// </remarks>
public sealed partial class VehiclesAllocationCommandTests
{
    /// <summary>Bepu's server vector pin.</summary>
    private static readonly IReadOnlyDictionary<string, string?> VectorPin =
        new Dictionary<string, string?>(StringComparer.Ordinal) { ["DOTNET_PreferredVectorBitWidth"] = "128" };

    /// <summary>
    /// Rows of <see cref="ACountThatCannotRunExitsTwoWithNothingOnStdout"/>: arguments after <c>vehicles allocation</c>,
    /// and the text stderr names.
    /// </summary>
    public static TheoryData<string[], string> Refused => new()
    {
        { ["--engine", "fixture", "--steps", "0"], "--steps 0" },
        { ["--engine", "fixture", "--warmup", "-1"], "--warmup -1" },
        { ["--engine", "fixture", "--vehicles", "0"], "--vehicles 0" },
        { ["--engine", "fixture", "--vehicles", "65"], "more than vehicles.maxVehicles (64)" },
    };

    /// <summary>
    /// The fixture's evidence: Given the fixture engine with no fault, When <c>simcore vehicles allocation --engine
    /// fixture</c> runs, Then it exits 0 and prints exactly <c>fixture: 0 bytes over 1000 steps of
    /// steady-8 after 300 warm-up steps, 0 rejections</c>. A window that is not 0 is run once more, 015's one rerun, and
    /// the rerun must be.
    /// </summary>
    [Fact]
    public void TheFixturesCountedWindowAllocatesNothing()
    {
        const string Expected = "fixture: 0 bytes over 1000 steps of steady-8 after 300 warm-up steps, 0 rejections";
        var (exit, stdout, stderr) = SimcoreCli.RunInProcess("vehicles", "allocation", "--engine", "fixture");
        if (exit != 0 || Lines(stdout) is not [Expected])
        {
            (exit, stdout, stderr) = SimcoreCli.RunInProcess("vehicles", "allocation", "--engine", "fixture");
        }

        Assert.True(exit == 0, $"vehicles allocation --engine fixture exited {exit}, not 0, twice; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(Expected, Assert.Single(Lines(stdout)));
    }

    /// <summary>
    /// Bepu's evidence, recorded whichever count it gives: Given Bepu with its vector pin, When <c>simcore vehicles
    /// allocation --engine bepu</c> runs in a child process, Then it exits 0 or 1, never 2; it prints exactly one line, a
    /// counted window of exactly 1,000 steps of <c>steady-8</c> after 300 warm-up steps with 0 rejections; and the exit
    /// code matches the count: 0 with 0 bytes, 1 with more.
    /// </summary>
    [Fact]
    public void BepusCountedWindowIsRecordedAndItsExitCodeMatchesIt()
    {
        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(RepoPaths.Root, VectorPin, "vehicles", "allocation", "--engine", "bepu");

        Assert.True(exit is 0 or 1, $"vehicles allocation --engine bepu exited {exit}, so it recorded no count; stdout: {stdout}; stderr: {stderr}");
        var line = Assert.Single(Lines(stdout));
        var summary = BepuSummary().Match(line);
        Assert.True(summary.Success, $"\"{line}\" is not Bepu's count over 1000 steps of steady-8 after 300 warm-up steps with 0 rejections");
        var bytes = long.Parse(summary.Groups["bytes"].Value, CultureInfo.InvariantCulture);
        Assert.True((exit == 0) == (bytes == 0), $"vehicles allocation --engine bepu exited {exit} with {bytes} bytes");
    }

    /// <summary>
    /// A step fault ends the run: Given the fixture with <c>--fault non-finite-velocity</c>, whose first step of a world of
    /// more than four vehicles faults, When <c>simcore vehicles allocation --engine fixture --fault non-finite-velocity</c>
    /// runs, Then it exits 1 and prints exactly <c>fixture: steady-8 step 1 faulted: NonFinite at
    /// vehicles[0].linearVelocity.y</c> and no count.
    /// </summary>
    [Fact]
    public void AStepFaultPrintsTheFaultedStepAndExitsOne()
    {
        var (exit, stdout, stderr) = SimcoreCli.RunInProcess("vehicles", "allocation", "--engine", "fixture", "--fault", "non-finite-velocity");

        Assert.True(exit == 1, $"vehicles allocation --fault non-finite-velocity exited {exit}, not 1; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal("fixture: steady-8 step 1 faulted: NonFinite at vehicles[0].linearVelocity.y", Assert.Single(Lines(stdout)));
    }

    /// <summary>
    /// A count that cannot run: Given a counted window under 1 step, a negative warm-up, no vehicle, or more vehicles than
    /// the committed <c>vehicles.maxVehicles</c> (64), When <c>simcore vehicles allocation</c> runs, Then
    /// it exits 2, prints nothing on stdout, and stderr has a <c>vehicles allocation: </c> line naming the problem and no
    /// exception.
    /// </summary>
    [Theory]
    [MemberData(nameof(Refused))]
    public void ACountThatCannotRunExitsTwoWithNothingOnStdout(string[] options, string named)
    {
        string[] args = ["vehicles", "allocation", .. options];

        var (exit, stdout, stderr) = SimcoreCli.RunInProcess(args);

        var label = $"simcore {string.Join(' ', args)} (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 2, $"{label}: exit {exit}, not 2");
        Assert.Equal(string.Empty, stdout);
        Assert.Contains(Lines(stderr), line => line.StartsWith("vehicles allocation: ", StringComparison.Ordinal) && line.Contains(named, StringComparison.Ordinal));
        Assert.DoesNotContain("Exception", stderr, StringComparison.Ordinal);
    }

    /// <summary>
    /// Rows of <see cref="ASteadyStateInputThatCannotBeReadExitsTwo"/>: what the repository copy lacks, and the stderr line,
    /// exactly, or as the line's start when it ends with <c>…</c> (<c>&lt;copy&gt;</c> standing for the copy).
    /// </summary>
    public static TheoryData<string, string> UnreadableSteadyStateInputs => new()
    {
        { "config-invalid", "vehicles allocation: the configuration simcore/vehicles/config/default.json is invalid or has no vehicles section" },
        { "content-missing", "vehicles allocation: content <copy>/simcore/vehicles/content: …" },
        { "vehicle-world-missing", "vehicles allocation: the collision file simcore/vehicles/content/vehicle-world.mmcd does not exist" },
    };

    /// <summary>
    /// The steady-state source's inputs, which <c>vehicles allocation</c> and <c>vehicles lockcount</c> read from the
    /// repository (tasks.md T134, in process with a copy of the repository as the one it reads): Given a copy whose vehicle
    /// configuration is an empty JSON object, whose vehicle content folder is gone, or whose content folder holds 015's test
    /// world in place of the vehicle world, When <c>vehicles allocation --engine fixture</c> runs, Then it exits 2, prints
    /// nothing on stdout and prints the row's line on stderr.
    /// </summary>
    [Theory]
    [MemberData(nameof(UnreadableSteadyStateInputs))]
    public void ASteadyStateInputThatCannotBeReadExitsTwo(string caseName, string line)
    {
        using var copy = RepositoryCopies.Create("allocation-" + caseName);
        var content = copy.Combine("simcore", "vehicles", "content");
        switch (caseName)
        {
            case "config-invalid":
                File.WriteAllText(copy.Combine("simcore", "vehicles", "config", "default.json"), "{}\n");
                break;
            case "content-missing":
                Directory.Delete(content, recursive: true);
                break;
            case "vehicle-world-missing":
                File.Delete(Path.Combine(content, "vehicle-world.mmcd"));
                File.WriteAllBytes(Path.Combine(content, "test-world.mmcd"), RepoPaths.ReadAllBytes("simcore", "content", "test-world.mmcd"));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown row.");
        }

        var (exit, stdout, stderr) = SimcoreCli.RunInProcessAt(copy.Path, "vehicles", "allocation", "--engine", "fixture");

        var label = $"{caseName}: vehicles allocation (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 2, $"{label}: exit {exit}, not 2");
        Assert.Equal(string.Empty, stdout);
        var expected = line.Replace("<copy>", copy.Path, StringComparison.Ordinal);
        if (expected.EndsWith('…'))
        {
            Assert.Contains(stderr.Split('\n'), l => l.StartsWith(expected[..^1], StringComparison.Ordinal));
        }
        else
        {
            Assert.Contains(expected, stderr.Split('\n'));
        }
    }

    /// <summary>
    /// An engine the catalog does not name: Given <c>--engine no-such-engine</c>, When <c>simcore vehicles allocation</c> runs,
    /// Then it exits 2 and prints nothing on stdout, and stderr has the parse error every
    /// <c>vehicles</c> command's <c>--engine</c> gives, naming the value and the catalog's engines, and no exception.
    /// </summary>
    [Fact]
    public void AnEngineTheCatalogDoesNotNameExitsTwo()
    {
        var (exit, stdout, stderr) = SimcoreCli.RunInProcess("vehicles", "allocation", "--engine", "no-such-engine");

        Assert.True(exit == 2, $"vehicles allocation --engine no-such-engine exited {exit}, not 2; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(string.Empty, stdout);
        Assert.Contains("'no-such-engine' not recognized", stderr, StringComparison.Ordinal);
        Assert.Contains("'fixture'", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Exception", stderr, StringComparison.Ordinal);
    }

    /// <summary>
    /// The output and exit code of a counted window (<c>VehiclesCommand.WriteAllocationCount</c>): Given windows of 1,000
    /// steps of <c>steady-8</c> after 300 warm-up steps with 0 bytes, with 280 bytes, and with 3 rejections, When each is
    /// written, Then the summary line is printed and the exit codes are 0, 1 and 2, the last with a <c>vehicles
    /// allocation: </c> line on stderr naming the rejections; and a run that faulted at step 12 prints its faulted line
    /// and exits 1.
    /// </summary>
    [Fact]
    public void TheCountIsWrittenWithTheExitCodeItGives()
    {
        static (int Exit, string Stdout, string Stderr) Write(AllocationCountRun run)
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var exit = VehiclesCommand.WriteAllocationCount("fixture", run, stdout, stderr, Logger.None);
            return (exit, stdout.ToString(), stderr.ToString());
        }

        static AllocationCountRun Counted(long bytes, int rejections) =>
            new("steady-8", new AllocationCountResult("fixture", "steady-8", 300, 1000, rejections, bytes), null, null);

        Assert.Equal((0, "fixture: 0 bytes over 1000 steps of steady-8 after 300 warm-up steps, 0 rejections\n", string.Empty), Write(Counted(0, 0)));
        Assert.Equal((1, "fixture: 280 bytes over 1000 steps of steady-8 after 300 warm-up steps, 0 rejections\n", string.Empty), Write(Counted(280, 0)));
        Assert.Equal(
            (2, "fixture: 0 bytes over 1000 steps of steady-8 after 300 warm-up steps, 3 rejections\n", "vehicles allocation: the counted window had 3 rejections; its steps must all be valid steady-state steps\n"),
            Write(Counted(0, 3)));
        Assert.Equal(
            (1, "fixture: steady-8 step 12 faulted: NonFinite at vehicles[0].linearVelocity.y\n", string.Empty),
            Write(AllocationCountRun.Faulted("steady-8", 12, "NonFinite at vehicles[0].linearVelocity.y")));
    }

    /// <summary>
    /// The report's <c>allocation.bytesPer1000Steps</c> from a window: Given byte counts over windows of 1,000, 3, 10,000
    /// and 999 steps, When <c>AllocationCountResult.PerThousandSteps</c> scales them, Then each is the count per 1,000
    /// steps rounded up, so a window that allocated is never 0: 0 and 280 over 1,000 steps stay 0 and 280, 1 byte over 3
    /// steps is 334, 5 bytes over 10,000 steps is 1, and 999 bytes over 999 steps is 1,000.
    /// </summary>
    [Theory]
    [InlineData(0L, 1000, 0L)]
    [InlineData(280L, 1000, 280L)]
    [InlineData(1L, 3, 334L)]
    [InlineData(5L, 10000, 1L)]
    [InlineData(999L, 999, 1000L)]
    public void BytesPer1000StepsIsTheCountScaledAndRoundedUp(long bytes, int steps, long expected)
    {
        Assert.True(AllocationCountResult.ScalesPerThousandSteps(bytes, steps), $"{bytes} bytes over {steps} steps should scale");
        Assert.Equal(expected, AllocationCountResult.PerThousandSteps(bytes, steps));
        Assert.Equal(expected, new AllocationCountResult("fixture", "steady-8", 300, steps, 0, bytes).BytesPer1000Steps);
    }

    /// <summary>
    /// The scaling's edge (Phase 6 review): Given a byte count whose <c>bytes × 1000 + steps − 1</c> is exactly
    /// <see cref="long.MaxValue"/> (9,223,372,036,854,775 bytes over 808 steps) or the largest count a window of 1,000 steps
    /// scales (9,223,372,036,854,774 bytes), When <c>AllocationCountResult.PerThousandSteps</c> scales it, Then
    /// <c>ScalesPerThousandSteps</c> is true and the result is the count per 1,000 steps rounded up, 11,415,064,402,047,989
    /// and 9,223,372,036,854,774; and Given one step or one byte more (809 steps, or 9,223,372,036,854,775 bytes over 1,000
    /// steps, which wrapped to a negative count before), Then <c>ScalesPerThousandSteps</c> is false and
    /// <c>PerThousandSteps</c> throws <see cref="OverflowException"/>, never a wrapped value.
    /// </summary>
    [Theory]
    [InlineData(9223372036854775L, 808, 11415064402047989L)]
    [InlineData(9223372036854774L, 1000, 9223372036854774L)]
    [InlineData(9223372036854775L, 809, null)]
    [InlineData(9223372036854775L, 1000, null)]
    [InlineData(long.MaxValue, 1, null)]
    public void ACountTooLargeToScaleThrowsInsteadOfWrapping(long bytes, int steps, long? expected)
    {
        Assert.Equal(expected is not null, AllocationCountResult.ScalesPerThousandSteps(bytes, steps));
        if (expected is { } scaled)
        {
            Assert.Equal(scaled, AllocationCountResult.PerThousandSteps(bytes, steps));
        }
        else
        {
            Assert.Throws<OverflowException>(() => AllocationCountResult.PerThousandSteps(bytes, steps));
        }
    }

    /// <summary>
    /// <c>AllocationCount.Count</c>'s own refusals, which the command's <c>--steps 0</c> and <c>--vehicles 0</c> rows give
    /// before it calls it (Phase 6 review): Given the fixture engine, the committed vehicle configuration and world, and the
    /// row's vehicles and counted steps (8 vehicles over 0 steps, or 0 vehicles over 1,000 steps), When <c>Count</c> runs,
    /// Then it throws <see cref="ArgumentOutOfRangeException"/> naming that argument, so no result has a window of no steps
    /// whose <c>BytesPer1000Steps</c> cannot be scaled.
    /// </summary>
    [Theory]
    [InlineData(8, 0, "steps")]
    [InlineData(0, 1000, "vehicles")]
    public void ACountOfNoStepOrNoVehicleIsOutOfRange(int vehicles, int steps, string parameter)
    {
        var load = SimConfigJson.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "config", "default.json"));
        Assert.Empty(load.Errors);
        var config = Assert.IsType<SimConfig>(load.Config);
        var vehicleConfig = Assert.IsType<VehicleConfig>(load.VehicleConfig);
        var world = CollisionFile.Decode(VehicleRuns.ReadVehicleWorld());
        var factory = EngineCatalog.Create(EngineCatalog.Fixture, RepoPaths.Root);

        var thrown = Assert.Throws<ArgumentOutOfRangeException>(
            () => AllocationCount.Count(EngineCatalog.Fixture, factory, vehicles, 300, steps, config, vehicleConfig, world));

        Assert.Equal(parameter, thrown.ParamName);
    }

    /// <summary>The non-empty lines of <paramref name="text"/>, without line ends.</summary>
    private static string[] Lines(string text) =>
        [.. text.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0)];

    /// <summary>Bepu's <c>vehicles allocation</c> summary line over the contract's window.</summary>
    [GeneratedRegex(@"^bepu: (?<bytes>[0-9]+) bytes over 1000 steps of steady-8 after 300 warm-up steps, 0 rejections$")]
    private static partial Regex BepuSummary();
}
