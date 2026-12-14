using System.Globalization;
using System.IO.Hashing;
using System.Text.RegularExpressions;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Config;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Server.Checks;
using MmoEngine.SimCore.Vehicles.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Cli;

/// <summary>
/// <c>simcore vehicles checks</c> (specs/016-vehicle-physics-selection/contracts/vehicles-cli.md, <c>vehicles</c>
/// commands and Faults; tasks.md T068, T072): it runs US1 scenarios 1 to 11 and the coverage check on the engine's
/// server build, prints one <c>&lt;scenario&gt; &lt;stream&gt;: pass|fail &lt;measured&gt; (bound &lt;bound&gt;)</c>
/// line per check, then a total, and exits 0 when every check passed, 1 when any failed and 2 when it cannot run.
/// Scenario 8 runs two child <c>simcore streams verify</c> processes; scenario 9 loads one engine instance twice. A
/// model fault enters the fixture's identity, so a faulted run reads streams recorded with the same <c>--fault</c>;
/// <c>--fault</c> with another engine, or with a code that is neither <c>none</c> nor a model fault of the fault table,
/// is a usage error.
/// </summary>
/// <remarks>
/// <para>
/// The line's parts, settled here (the contract names them, not their spelling): <c>&lt;scenario&gt;</c> is the
/// check's scenario, <c>US1.1</c> to <c>US1.11</c> in scenario order, then the coverage check's line once tasks.md
/// T092 wires it into <c>VehicleChecks</c>; <c>&lt;stream&gt;</c> is the stream the check's values come from (the
/// <c>CheckResult.Stream</c> of <c>FixtureChecksTests</c>); <c>&lt;measured&gt;</c> is the check's measured values and
/// <c>&lt;bound&gt;</c> its bounds, each as <c>&lt;name&gt;=&lt;value&gt;</c> pairs joined by <c>", "</c>, with the
/// selection report's <c>checks[]</c> names (those of <c>FixtureChecksTests</c>) and the values in invariant
/// round-trip form. A <c>fail</c> line's measured part also holds <c>step=&lt;n&gt;</c> when its failure names a
/// step (the <c>CheckFailure.Step</c> of the check tests), after the reason code that a check which measured nothing
/// prints in place of its values (<see cref="CheckLineTests"/>). Scenario 8's measured part holds <c>processes=2</c>, the
/// child <c>streams verify</c> runs whose output it collected. The total is <c>vehicles checks: &lt;n&gt; checks,
/// &lt;p&gt; pass, &lt;f&gt; fail</c>, counting the lines above it, in the shape of 015's totals.
/// </para>
/// <para>
/// Every command reads the repository it runs in (the pin files and their identity inputs, as <c>vehicles identity</c>
/// does; the default <c>simcore/vehicles/</c> paths), so each runs in a temporary directory laid out as the repository: a
/// copy of <c>simcore/</c> and of every committed pin file's identity inputs, read from the repository read-only, checked
/// to give the repository's identities. A command runs in process with that layout as its repository
/// (<see cref="SimcoreCli.RunInProcessAt"/>, tasks.md T134; US1 scenario 8's two children still run the shipped
/// <c>simcore</c>), except where the row needs its own process: the faulted streams a row records with
/// <c>streams record --all</c> and the checks over them, and a run given its own <c>TMPDIR</c>, run in a fresh child
/// process whose working directory is the layout (T012's
/// <see cref="SimcoreCli.RunInFreshProcess(string, IReadOnlyDictionary{string, string}, string[])"/>). Faulted streams
/// are recorded into their own temporary directory, never committed. The unfaulted run over the fixture's committed
/// streams (tasks.md T074) runs once for the class.
/// </para>
/// </remarks>
public sealed partial class VehiclesChecksCommandTests
{
    private const string Fixture = EngineCatalog.Fixture;
    private const string Bepu = EngineCatalog.Bepu;
    private const string WeakBrake = "weak-brake";
    private const string StateSurvivesReload = "state-survives-reload";
    private const string UnknownFault = "no-such-fault";

    /// <summary>A fixture <c>--fault</c> that is not a fault code's shape (an uppercase letter and an underscore).</summary>
    private const string MalformedFault = "Weak_Brake";

    /// <summary>The suffix an <see cref="ArgumentException"/> with a parameter name adds to its message, never printed.</summary>
    private const string ParameterSuffix = "(Parameter";

    /// <summary>The stream a refused <c>streams record</c> would have recorded.</summary>
    private const string FlatAccel30 = "flat-accel-30hz";

    /// <summary>
    /// The start of the parse error <c>simcore</c> logs for a command, option or value it does not know (015's CLI,
    /// System.CommandLine's text): a usage error that names every unknown token, the refused option and code included,
    /// so a refusal test also asserts its stderr does not hold it.
    /// </summary>
    private const string UnknownArgument = "Unrecognized command or argument";

    /// <summary>The stream the <c>without-brake-to-stop</c> row of <see cref="MissingStreamsExitTwo"/> leaves out.</summary>
    private const string BrakeToStop = "brake-to-stop";

    /// <summary>Input codes of the fault table (kind <c>"input"</c>): committed inputs, not faults the fixture runs.</summary>
    private static readonly string[] InputFaults = ["stale-expected-hash", "fit-a"];

    /// <summary>The 14 named streams every engine's folder commits (data-model.md, Vehicle scenarios).</summary>
    private static readonly string[] NamedStreams =
    [
        "flat-accel-20hz",
        "flat-accel-30hz",
        "flat-accel-60hz",
        "brake-to-stop",
        "turning-circle",
        "rolling-terrain",
        "ramp-jump",
        "collide-head-on",
        "collide-side",
        "collide-rear",
        "pile-up",
        "thin-wall",
        "rejected-commands",
        "characters-and-vehicles",
    ];

    private static readonly string[] FlatAcceleration = ["flat-accel-20hz", "flat-accel-30hz", "flat-accel-60hz"];

    private static readonly string[] Collisions = ["collide-head-on", "collide-side", "collide-rear", "pile-up"];

    /// <summary>US1 scenarios 1 to 11, the checks' lines in order.</summary>
    private static readonly string[] Scenarios = [.. Enumerable.Range(1, 11).Select(n => string.Create(CultureInfo.InvariantCulture, $"US1.{n}"))];

    /// <summary>No environment entry: the child inherits the test process's environment, Bepu's vector pin included.</summary>
    private static readonly IReadOnlyDictionary<string, string?> NoEnvironment = new Dictionary<string, string?>(StringComparer.Ordinal);

    /// <summary>The committed <c>simcore/vehicles/selection.json</c>, checked.</summary>
    private static readonly Lazy<SelectionConfig> Thresholds = new(LoadSelection);

    /// <summary>The committed vehicle placeholders, compiled at 30 Hz.</summary>
    private static readonly Lazy<CompiledVehicleConfig> Vehicles = new(() => Compile(30));

    /// <summary>The committed vehicle world's bytes, read once.</summary>
    private static readonly Lazy<byte[]> WorldFile = new(VehicleRuns.ReadVehicleWorld);

    /// <summary>
    /// <c>simcore vehicles checks --engine fixture</c> with every default, over the fixture's committed streams, in process
    /// with a directory laid out as the repository as its repository: run once for the class, its layout deleted once it
    /// returns.
    /// </summary>
    private static readonly Lazy<(int Exit, string Stdout, string Stderr)> Unfaulted = new(() =>
    {
        using var layout = RepositoryLayout("vehicles-checks");
        return SimcoreCli.RunInProcessAt(layout.Path, "vehicles", "checks", "--engine", Fixture);
    });

    /// <summary>
    /// Rows <c>(command, engine, fault, line)</c>: each command that takes <c>--fault</c>, given <c>weak-brake</c> with
    /// <c>--engine bepu</c> (stderr's line says <c>--fault</c> takes <c>--engine fixture</c> only, not <c>--engine
    /// bepu</c>), and with the fixture <c>no-such-fault</c>, two input codes of the fault table, <c>stale-expected-hash</c>
    /// and <c>fit-a</c>, and <c>Weak_Brake</c>, which is not a fault code's shape (stderr's line says the code is not a
    /// model fault of the fixture engine's fault table): the exact stderr line each row's refusal prints
    /// (contracts/vehicles-cli.md, Faults).
    /// </summary>
    public static TheoryData<string, string, string, string> RefusedFaults
    {
        get
        {
            var data = new TheoryData<string, string, string, string>();
            foreach (var command in new[] { "streams record", "streams verify", "vehicles checks", "vehicles lockcount", "vehicles allocation" })
            {
                data.Add(command, Bepu, WeakBrake, $"{command}: --fault {WeakBrake}: --fault takes --engine fixture only, not --engine bepu");
                foreach (var code in new[] { UnknownFault, InputFaults[0], InputFaults[1], MalformedFault })
                {
                    data.Add(command, Fixture, code, NotAModelFault(command, code));
                }
            }

            return data;
        }
    }

    /// <summary>
    /// The rows of <see cref="AnOutputInAMissingDirectoryExitsTwoWithNothingWritten"/>: the option, <c>--out</c> or
    /// <c>--json</c>, that names a file in a directory that does not exist.
    /// </summary>
    public static TheoryData<string> UnwritableOutputs => ["--out", "--json"];

    /// <summary>
    /// The rows of <see cref="MissingStreamsExitTwo"/>: a <c>--streams</c> directory that does not exist, one that is
    /// empty, and a copy of the fixture's committed streams without <c>brake-to-stop.mmrs</c>.
    /// </summary>
    public static TheoryData<string> MissingStreamCases => ["missing", "empty", "without-brake-to-stop"];

    /// <summary>
    /// contracts/vehicles-cli.md, <c>vehicles checks</c>, and quickstart.md, "Run the behavior checks" ("one
    /// <c>pass</c> line per US1 scenario 1 to 11 and the coverage check, each with its measured value and bound, and
    /// exit 0"): Given the fixture engine with no fault and its committed streams, When <c>simcore vehicles checks
    /// --engine fixture</c> runs with every default, Then it exits 0; its first 11 lines are one
    /// <c>&lt;scenario&gt; &lt;stream&gt;: pass &lt;measured&gt; (bound &lt;bound&gt;)</c> line per US1 scenario 1 to 11, in
    /// order, each naming a committed stream that backs its scenario, measuring each of the scenario's values (finite)
    /// and stating each of its bounds with the configured value; at most one more check line follows, the coverage
    /// check's, also <c>pass</c>; and the last line is the total, <c>vehicles checks: &lt;n&gt; checks, &lt;n&gt; pass, 0
    /// fail</c>, counting every check line.
    /// </summary>
    [Fact]
    public void ChecksPrintsOneLinePerScenarioThenATotal()
    {
        var (exit, stdout, stderr) = Unfaulted.Value;
        var label = $"simcore vehicles checks --engine fixture (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 0, $"{label}: exit {exit}, not 0");

        var checks = CheckLines(stdout, label);
        Assert.True(checks.Count >= Scenarios.Length, $"{label}: {checks.Count} check lines, fewer than one per US1 scenario 1 to 11");
        Assert.Equal(Scenarios, checks.Take(Scenarios.Length).Select(c => c.Scenario));
        var extra = checks.Skip(Scenarios.Length).ToArray();
        Assert.True(
            extra.Length <= 1 && extra.All(c => !c.Scenario.StartsWith("US1.", StringComparison.Ordinal)),
            $"{label}: after US1 scenarios 1 to 11 the command printed [{string.Join("; ", extra.Select(c => c.Line))}]; only the coverage check's line may follow");

        foreach (var check in checks)
        {
            Assert.True(check.Verdict == "pass", $"{label}: '{check.Line}' is not a pass line; the fixture with no fault passes every check");
        }

        foreach (var check in checks.Take(Scenarios.Length))
        {
            Assert.Contains(check.Stream, BackingStreams(check.Scenario));
            foreach (var bounded in Expectations(check.Scenario))
            {
                var measured = Assert.Contains(bounded.Measured, check.Measured);
                Assert.True(double.IsFinite(measured), $"'{check.Line}': {bounded.Measured} is {measured}, not a finite value");
                var bound = Assert.Contains(bounded.Bound, check.Bounds);
                Assert.True(
                    Close(bound, bounded.Expected),
                    $"'{check.Line}': the bound {bounded.Bound} is {bound.ToString("R", CultureInfo.InvariantCulture)}, not the configured {bounded.Expected.ToString("R", CultureInfo.InvariantCulture)}");
            }
        }

        Assert.Equal(Total(checks.Count, checks.Count, 0), Lines(stdout)[^1]);
    }

    /// <summary>
    /// contracts/vehicles-cli.md, Faults ("<c>streams record --engine fixture --fault weak-brake --all --reason
    /// "&lt;why&gt;" --out &lt;tmp&gt;</c>, then <c>vehicles checks --engine fixture --fault weak-brake --streams
    /// &lt;tmp&gt;</c>"), exit 1 when any check failed: Given the fixture's 14 streams recorded with
    /// <c>--fault weak-brake</c> into a temporary directory, When <c>vehicles checks --engine fixture --fault weak-brake
    /// --streams &lt;tmp&gt;</c> runs, Then it exits 1, the only <c>fail</c> line is US1 scenario 2's, on
    /// <c>brake-to-stop</c>, measuring a <c>distanceFraction</c> above its <c>maxDistanceFraction</c> bound, every other
    /// check line is <c>pass</c>, and the total counts one failure.
    /// </summary>
    [Fact]
    public void AFailedCheckExitsOne()
    {
        using var layout = RepositoryLayout("vehicles-checks-weak-brake");
        using var streams = TempDirectories.Create("vehicles-checks-weak-brake-streams");
        RecordAll(layout, streams, WeakBrake);

        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(
            layout.Path, NoEnvironment, "vehicles", "checks", "--engine", Fixture, "--fault", WeakBrake, "--streams", streams.Path);

        var label = $"simcore vehicles checks --engine fixture --fault {WeakBrake} (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 1, $"{label}: exit {exit}, not 1");
        var checks = CheckLines(stdout, label);
        Assert.Equal(Scenarios, checks.Take(Scenarios.Length).Select(c => c.Scenario));
        var failed = Assert.Single(checks, c => c.Verdict == "fail");
        Assert.Equal("US1.2", failed.Scenario);
        Assert.Equal(BrakeToStop, failed.Stream);
        var distance = Assert.Contains("distanceFraction", failed.Measured);
        var maxDistance = Assert.Contains("maxDistanceFraction", failed.Bounds);
        Assert.True(
            distance > maxDistance,
            $"'{failed.Line}': the weak brake stops within {distance} of v² / (2b), not beyond the bound {maxDistance} (data-model.md, the fault table: distance above 120%)");
        Assert.Equal(Total(checks.Count, checks.Count - 1, 1), Lines(stdout)[^1]);
    }

    /// <summary>
    /// contracts/vehicles-cli.md, Faults: "<c>--fault</c> with another engine is a usage error (exit 2), refused before any
    /// engine is built" with <c>&lt;command&gt;: --fault &lt;code&gt;: --fault takes --engine fixture only, not --engine
    /// &lt;engine&gt;</c>, and a code "that is neither <c>none</c> nor a model code of the table (an input code, a code the
    /// table does not hold, or text that is not a fault code) is a usage error (exit 2)" with <c>&lt;command&gt;: --fault
    /// &lt;code&gt;: "&lt;code&gt;" is not a model fault of the fixture engine's fault table; …</c>. Given a working
    /// directory laid out as the repository and an empty temporary output directory, When the row's command runs with
    /// the row's <c>--engine</c> and <c>--fault</c> (<c>weak-brake</c> with <c>bepu</c>, or with the fixture
    /// <c>no-such-fault</c>, the input code <c>stale-expected-hash</c> or <c>fit-a</c>, or <c>Weak_Brake</c>), Then it
    /// exits 2, prints nothing on stdout, prints the row's exact line on stderr with no exception, no parse error (the
    /// command declares both options) and no parameter suffix, and writes nothing: no file under the working directory or
    /// the output directory is added, changed or removed.
    /// </summary>
    [Theory]
    [MemberData(nameof(RefusedFaults))]
    public void FaultOnAnotherEngineOrAnUnknownCodeExitsTwo(string command, string engine, string fault, string line)
    {
        using var layout = RepositoryLayout("vehicles-fault-refused");
        using var output = TempDirectories.Create("vehicles-fault-refused-out");
        string[] args = command switch
        {
            "streams record" => ["streams", "record", "--engine", engine, "--fault", fault, "--scenario", FlatAccel30, "--reason", "test", "--out", output.Path],
            "streams verify" => ["streams", "verify", "--engine", engine, "--fault", fault],
            "vehicles checks" => ["vehicles", "checks", "--engine", engine, "--fault", fault, "--out", output.Combine("checks.txt")],
            "vehicles lockcount" => ["vehicles", "lockcount", "--engine", engine, "--fault", fault],
            "vehicles allocation" => ["vehicles", "allocation", "--engine", engine, "--fault", fault],
            _ => throw new ArgumentOutOfRangeException(nameof(command), command, "Not a command that takes --fault."),
        };
        var layoutBefore = Snapshot(layout.Path);
        var outputBefore = Snapshot(output.Path);

        var (exit, stdout, stderr) = SimcoreCli.RunInProcessAt(layout.Path, args);

        var label = $"simcore {string.Join(' ', args)} (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 2, $"{label}: exit {exit}, not 2");
        Assert.Equal(string.Empty, stdout);
        Assert.True(stderr.Split('\n').Contains(line, StringComparer.Ordinal), $"{label}: stderr has no line that is exactly {line}");
        Assert.DoesNotContain("Exception", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(ParameterSuffix, stderr, StringComparison.Ordinal);

        // The refusal is the command's own, of an option it declares: a parse error naming --engine or --fault as an
        // argument the command does not know also exits 2 and names both, so it must not pass for the refusal.
        Assert.DoesNotContain(UnknownArgument, stderr, StringComparison.Ordinal);
        Assert.Empty(Differences(layoutBefore, Snapshot(layout.Path)));
        Assert.Empty(Differences(outputBefore, Snapshot(output.Path)));
    }

    /// <summary>
    /// contracts/vehicles-cli.md, <c>vehicles checks</c>: exit 2 when it cannot run. Given a working directory laid out
    /// as the repository and a <c>--streams</c> directory that (<c>missing</c>) does not exist, (<c>empty</c>) holds no
    /// stream, or (<c>without-brake-to-stop</c>) holds the fixture's committed streams but <c>brake-to-stop.mmrs</c>,
    /// When <c>vehicles checks --engine fixture --streams &lt;dir&gt; --out &lt;tmp&gt;/checks.txt</c> runs, Then it
    /// exits 2, names the directory (or, for the third row, the missing <c>brake-to-stop</c>) on stderr with no parse
    /// error (the command declares <c>--streams</c>), prints no total line and writes no <c>--out</c> file.
    /// </summary>
    [Theory]
    [MemberData(nameof(MissingStreamCases))]
    public void MissingStreamsExitTwo(string caseName)
    {
        using var layout = RepositoryLayout($"vehicles-checks-{caseName}");
        using var parent = TempDirectories.Create($"vehicles-checks-{caseName}-streams");
        var streams = parent.Combine("streams");
        var named = streams;
        switch (caseName)
        {
            case "missing":
                break;
            case "empty":
                Directory.CreateDirectory(streams);
                break;
            case "without-brake-to-stop":
                Directory.CreateDirectory(streams);
                foreach (var name in NamedStreams.Where(n => n != BrakeToStop))
                {
                    File.WriteAllBytes(Path.Combine(streams, name + ".mmrs"), VehicleRuns.ReadCommittedStream(Fixture, name));
                }

                named = BrakeToStop;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown row.");
        }

        var report = parent.Combine("checks.txt");

        var (exit, stdout, stderr) = SimcoreCli.RunInProcessAt(
            layout.Path, "vehicles", "checks", "--engine", Fixture, "--streams", streams, "--out", report);

        var label = $"{caseName}: simcore vehicles checks --streams {streams} (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 2, $"{label}: exit {exit}, not 2");
        Assert.Contains(named, stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(UnknownArgument, stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("vehicles checks: ", stdout, StringComparison.Ordinal);
        Assert.False(File.Exists(report), $"{label}: the --out file {report} was written");
    }

    /// <summary>
    /// contracts/vehicles-cli.md, <c>vehicles checks</c> ("scenario 8 runs <c>simcore streams verify --engine
    /// &lt;engine&gt; --dir &lt;its --streams&gt; --content &lt;its --content&gt;</c> in two child processes, each in its
    /// own work directory, and passes when both exit 0"): Given the fixture with no fault and its committed streams,
    /// When <c>vehicles checks --engine fixture</c> runs, Then its US1 scenario 8 line is <c>pass</c> on a committed
    /// stream, measures <c>differingSteps=0</c> and reports <c>processes=2</c>, the child runs whose output the check
    /// collected. This is the end-to-end line through real child processes; what the check launches, where and with
    /// which arguments is pinned by <c>ReproducibilityCheckTests.BothChildrenRunStreamsVerifyInTheirOwnWorkDirectory</c>,
    /// and two fresh <c>streams verify</c> processes matching every committed stream by
    /// <c>StreamsVerifyEngineTests.EveryCommittedStreamMatchesInTwoFreshProcesses</c>.
    /// </summary>
    [Fact]
    public void ChecksScenarioEightRunsTwoChildProcesses()
    {
        var (exit, stdout, stderr) = Unfaulted.Value;
        var label = $"simcore vehicles checks --engine fixture (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 0, $"{label}: exit {exit}, not 0");

        var scenarioEight = Assert.Single(CheckLines(stdout, label), c => c.Scenario == "US1.8");
        Assert.Equal("pass", scenarioEight.Verdict);
        Assert.Contains(scenarioEight.Stream, NamedStreams);
        Assert.Equal(0.0, Assert.Contains("differingSteps", scenarioEight.Measured));
        Assert.True(
            Assert.Contains("processes", scenarioEight.Measured) == 2.0,
            $"'{scenarioEight.Line}' reports {scenarioEight.Measured["processes"]} process runs, not the two child streams verify processes");
    }

    /// <summary>
    /// contracts/vehicles-cli.md, <c>vehicles checks</c>: exit "2 cannot run (... a stream or child process the checks
    /// cannot run), with nothing written". Given a working directory laid out as the repository and a child whose
    /// temporary directory (<c>TMPDIR</c>, <c>TMP</c> and <c>TEMP</c>, set on the child only) is a regular file, so US1
    /// scenario 8 cannot lay out its children's work directories, When <c>vehicles checks --engine fixture --out
    /// &lt;tmp&gt;/checks.txt --json &lt;tmp&gt;/checks.json</c> runs, Then it exits 2 with a <c>vehicles checks: US1.8:
    /// </c> line on stderr and no unhandled exception, prints no total line, and writes neither the <c>--out</c> nor the
    /// <c>--json</c> file.
    /// </summary>
    [Fact]
    public void AScenarioEightThatCannotSetUpItsChildrenExitsTwo()
    {
        using var layout = RepositoryLayout("vehicles-checks-no-temp");
        using var output = TempDirectories.Create("vehicles-checks-no-temp-out");
        var notADirectory = output.Combine("not-a-directory");
        File.WriteAllText(notADirectory, "a file where the child's temporary directory should be");
        var environment = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["TMPDIR"] = notADirectory,
            ["TMP"] = notADirectory,
            ["TEMP"] = notADirectory,
        };
        var report = output.Combine("checks.txt");
        var json = output.Combine("checks.json");

        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(
            layout.Path, environment, "vehicles", "checks", "--engine", Fixture, "--out", report, "--json", json);

        var label = $"simcore vehicles checks --engine fixture with an unusable temporary directory (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 2, $"{label}: exit {exit}, not 2");
        Assert.Contains(Lines(stderr), line => line.StartsWith("vehicles checks: US1.8: ", StringComparison.Ordinal));
        Assert.DoesNotContain("Unhandled exception", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("vehicles checks: ", stdout, StringComparison.Ordinal);
        Assert.False(File.Exists(report), $"{label}: the --out file {report} was written");
        Assert.False(File.Exists(json), $"{label}: the --json file {json} was written");
    }

    /// <summary>
    /// contracts/vehicles-cli.md, <c>vehicles checks</c>: exit "2 cannot run (... an <c>--out</c> or <c>--json</c> file that
    /// cannot be written ...), with nothing written". Given a working directory laid out as the repository, When
    /// <c>vehicles checks --engine fixture --out &lt;file&gt; --json &lt;file&gt;</c> runs with the row's option naming a file
    /// in a directory that does not exist and the other naming a file in a writable temporary directory, Then it exits 2,
    /// prints <c>vehicles checks: &lt;option&gt; &lt;file&gt;: the file cannot be written (</c> on stderr and nothing on
    /// stdout, and neither file exists afterwards: the writable one is not written either.
    /// </summary>
    [Theory]
    [MemberData(nameof(UnwritableOutputs))]
    public void AnOutputInAMissingDirectoryExitsTwoWithNothingWritten(string unwritable)
    {
        using var layout = RepositoryLayout($"vehicles-checks-unwritable{unwritable}");
        using var output = TempDirectories.Create($"vehicles-checks-unwritable{unwritable}-out");
        var missing = output.Combine("missing", "file");
        var report = unwritable == "--out" ? missing : output.Combine("checks.txt");
        var json = unwritable == "--json" ? missing : output.Combine("checks.json");

        var (exit, stdout, stderr) = SimcoreCli.RunInProcessAt(
            layout.Path, "vehicles", "checks", "--engine", Fixture, "--out", report, "--json", json);

        var label = $"simcore vehicles checks --engine fixture with {unwritable} in a missing directory (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 2, $"{label}: exit {exit}, not 2");
        Assert.Contains(Lines(stderr), line => line.StartsWith($"vehicles checks: {unwritable} {missing}: the file cannot be written (", StringComparison.Ordinal));
        Assert.Equal(string.Empty, stdout);
        Assert.False(File.Exists(report), $"{label}: the --out file {report} was written");
        Assert.False(File.Exists(json), $"{label}: the --json file {json} was written");
    }

    /// <summary>
    /// contracts/vehicles-cli.md, <c>vehicles checks</c>: exit 2 "with nothing written", when a file fails only once the
    /// checks ran. Given a working directory laid out as the repository, When <c>vehicles checks --engine fixture --out
    /// &lt;tmp&gt;/checks.txt --json &lt;tmp&gt;/&lt;250 letters&gt;.json</c> runs, a <c>--json</c> name of 255 characters that
    /// the file system accepts but whose temporary file beside it (the name, a dot, 32 hex digits and <c>.tmp</c>) it
    /// refuses as too long, so the checks run and only then does the <c>--json</c> file fail, Then it exits 2, prints
    /// <c>vehicles checks: --json &lt;file&gt;: the file cannot be written (</c> on stderr and nothing on stdout, and the
    /// <c>--out</c> file, which could have been written, does not exist, nor any temporary file in the directory.
    /// </summary>
    [Fact]
    public void AnOutputThatFailsAfterTheChecksRanLeavesTheOtherUnwritten()
    {
        using var layout = RepositoryLayout("vehicles-checks-late-failure");
        using var output = TempDirectories.Create("vehicles-checks-late-failure-out");
        var report = output.Combine("checks.txt");
        var json = output.Combine(new string('a', 250) + ".json");

        var (exit, stdout, stderr) = SimcoreCli.RunInProcessAt(
            layout.Path, "vehicles", "checks", "--engine", Fixture, "--out", report, "--json", json);

        var label = $"simcore vehicles checks --engine fixture with a --json whose temporary file name is too long (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 2, $"{label}: exit {exit}, not 2");
        Assert.Contains(Lines(stderr), line => line.StartsWith($"vehicles checks: --json {json}: the file cannot be written (", StringComparison.Ordinal));
        Assert.Equal(string.Empty, stdout);
        Assert.Empty(Directory.GetFileSystemEntries(output.Path));
    }

    /// <summary>
    /// contracts/vehicles-cli.md, Faults: the code is <c>none</c> or a model code of the fault table, and <c>none</c> is
    /// the fixture's plain model, whose identity is the one its streams were recorded with. Given a working directory
    /// laid out as the repository with the fixture's committed streams, When <c>streams verify --engine fixture --fault
    /// none</c> runs, Then it exits 0 and its total is <c>streams verify: 14 streams, 14 match, 0 diverged, 0 not
    /// comparable, 0 refused</c>.
    /// </summary>
    [Fact]
    public void FaultNoneIsTheFixtureWithNoFault()
    {
        using var layout = RepositoryLayout("vehicles-fault-none");

        var (exit, stdout, stderr) = SimcoreCli.RunInProcessAt(layout.Path, "streams", "verify", "--engine", Fixture, "--fault", "none");

        var label = $"simcore streams verify --engine fixture --fault none (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 0, $"{label}: exit {exit}, not 0");
        Assert.Equal("streams verify: 14 streams, 14 match, 0 diverged, 0 not comparable, 0 refused", Lines(stdout)[^1]);
    }

    /// <summary>
    /// contracts/selection-report.md, Check values ("A measured value a failed check could not reach is left out: ...
    /// every value of a check whose step faulted (<c>StepFaulted</c>) or whose stream is not comparable
    /// (<c>StreamNotComparable</c>)") and contracts/vehicles-cli.md, <c>vehicles checks</c> ("a check that measured
    /// nothing (its stream not comparable) prints its reason code in place of the values"): Given the fixture's
    /// committed streams, recorded with no fault, When <c>vehicles checks --engine fixture --fault weak-brake --json
    /// &lt;tmp&gt;/checks.json</c> runs (<c>weak-brake</c> enters the fixture's identity, so no committed stream is
    /// comparable), Then it exits 1; every line of US1 scenarios 1 to 11 is <c>&lt;scenario&gt; &lt;stream&gt;: fail
    /// StreamNotComparable (bound &lt;bound&gt;)</c> naming a stream that backs its scenario, scenario 8's exactly
    /// <c>US1.8 &lt;stream&gt;: fail StreamNotComparable (bound maxDifferingSteps=0)</c>, with no
    /// <c>differingSteps</c> or <c>processes</c> value; exactly one line follows them, the coverage check's, which
    /// reads no committed stream but generates its own on the faulted fixture (tasks.md T092), so it is a
    /// <c>pass</c>; the total counts each of US1 scenarios 1 to 11 failed and that one passed; and the <c>--json</c>
    /// file holds each of those checks as Fail <c>StreamNotComparable</c> with an empty <c>measured</c>, scenario 8's
    /// naming one of the 14 committed streams.
    /// </summary>
    [Fact]
    public void AStreamThatIsNotComparableLeavesEveryMeasuredValueOut()
    {
        using var layout = RepositoryLayout("vehicles-checks-not-comparable");
        using var output = TempDirectories.Create("vehicles-checks-not-comparable-out");
        var json = output.Combine("checks.json");

        var (exit, stdout, stderr) = SimcoreCli.RunInProcessAt(
            layout.Path, "vehicles", "checks", "--engine", Fixture, "--fault", WeakBrake, "--json", json);

        var label = $"simcore vehicles checks --engine fixture --fault {WeakBrake} on the committed streams (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 1, $"{label}: exit {exit}, not 1");
        var lines = Lines(stdout);
        Assert.True(lines.Length > Scenarios.Length, $"{label}: fewer lines than the checks and their total");
        var checkLines = lines[..^1];
        Assert.Equal(Scenarios.Length + 1, checkLines.Length);
        Assert.Equal(Total(checkLines.Length, 1, Scenarios.Length), lines[^1]);
        Assert.Equal(Scenarios, checkLines.Take(Scenarios.Length).Select(line => line.Split(' ')[0]));
        var coverage = CheckPattern().Match(checkLines[^1]);
        Assert.True(coverage.Success, $"{label}: '{checkLines[^1]}' is not a '<scenario> <stream>: pass|fail <measured> (bound <bound>)' line");
        Assert.Equal(CoverageCheck.Scenario, coverage.Groups["scenario"].Value);
        Assert.True(
            coverage.Groups["verdict"].Value == "pass",
            $"{label}: '{checkLines[^1]}' is not a pass line; the coverage check generates its own streams on the faulted fixture");
        foreach (var line in checkLines.Take(Scenarios.Length))
        {
            var match = NotComparableCheckPattern().Match(line);
            Assert.True(match.Success, $"{label}: '{line}' is not '<scenario> <stream>: fail StreamNotComparable (bound <bound>)'");
            Assert.Contains(match.Groups["stream"].Value, BackingStreams(match.Groups["scenario"].Value));
        }

        var eight = Assert.Single(checkLines, line => line.StartsWith("US1.8 ", StringComparison.Ordinal));
        var eightStream = NotComparableCheckPattern().Match(eight).Groups["stream"].Value;
        Assert.Equal($"US1.8 {eightStream}: fail StreamNotComparable (bound maxDifferingSteps=0)", eight);

        var results = CheckResultJson.Read(File.ReadAllText(json));
        Assert.Equal(Scenarios, results.Take(Scenarios.Length).Select(r => r.Scenario));
        Assert.All(results.Take(Scenarios.Length), result =>
        {
            Assert.True(result.Verdict == CheckVerdict.Fail, $"{result.Scenario}: {result.Verdict}, not Fail");
            var failure = Assert.IsType<CheckFailure>(result.Failure);
            Assert.Equal(CheckReasons.StreamNotComparable, failure.Reason);
            Assert.True(result.Measured.Count == 0, $"{result.Scenario}: a check whose stream is not comparable records measured values {string.Join(", ", result.Measured.Keys)}");
        });
        var eightResult = results.Single(r => r.Scenario == "US1.8");
        Assert.Equal(eightStream, eightResult.Stream);
        Assert.Contains(eightResult.Stream, NamedStreams);
    }

    /// <summary>
    /// US1 scenario 9 through the command (contracts/vehicles-cli.md: "scenario 9 loads one instance twice, from the
    /// stream's initial state each time (so state kept across <c>Load</c> fails it)"; data-model.md, the fault table's
    /// <c>state-survives-reload</c>): Given the fixture's 14 streams recorded with <c>--fault state-survives-reload</c>
    /// into a temporary directory, When <c>vehicles checks --engine fixture --fault state-survives-reload --streams
    /// &lt;tmp&gt;</c> runs, Then it exits 1 and the only <c>fail</c> line is US1 scenario 9's, naming a
    /// flat-acceleration stream, measuring <c>differingSteps</c> above its bound and naming, as <c>step=&lt;n&gt;</c>,
    /// the first step of the second run whose hash differs from
    /// the first run's: the step the test finds by running that recorded stream twice through <c>StreamRunner</c> on
    /// one faulted instance. Run on two fresh instances instead, the same stream gives identical hashes, so only the
    /// one-instance reload catches the fault.
    /// </summary>
    [Fact]
    public void StateSurvivesReloadFailsOnlyUs19ThroughTheCommand()
    {
        using var layout = RepositoryLayout("vehicles-checks-reload");
        using var streams = TempDirectories.Create("vehicles-checks-reload-streams");
        RecordAll(layout, streams, StateSurvivesReload);

        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(
            layout.Path, NoEnvironment, "vehicles", "checks", "--engine", Fixture, "--fault", StateSurvivesReload, "--streams", streams.Path);

        var label = $"simcore vehicles checks --engine fixture --fault {StateSurvivesReload} (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 1, $"{label}: exit {exit}, not 1");
        var checks = CheckLines(stdout, label);
        Assert.Equal(Scenarios, checks.Take(Scenarios.Length).Select(c => c.Scenario));
        var failed = Assert.Single(checks, c => c.Verdict == "fail");
        Assert.Equal("US1.9", failed.Scenario);
        Assert.Contains(failed.Stream, FlatAcceleration);
        Assert.True(
            Assert.Contains("differingSteps", failed.Measured) > Assert.Contains("maxDifferingSteps", failed.Bounds),
            $"'{failed.Line}' fails with no step measured as differing");
        var named = Assert.Contains("step", failed.Measured);

        var bytes = File.ReadAllBytes(streams.Combine(failed.Stream + ".mmrs"));
        var factory = EngineCatalog.Create(Fixture, RepoPaths.Root, StateSurvivesReload);
        Assert.Equal(factory.Identity.Fingerprint, VehicleStreamBytes.EngineFingerprint(bytes));

        using (var shared = new SharedInstanceFactory(factory))
        {
            var first = VehicleRuns.Run(bytes, WorldFile.Value, shared);
            var second = VehicleRuns.Run(bytes, WorldFile.Value, shared);
            var differing = FirstDifferingStep(first, second);
            Assert.True(differing is not null, $"{failed.Stream}: two runs on one faulted instance gave identical hashes, so the fault did not survive the reload");
            Assert.True(
                named == differing.Value,
                $"'{failed.Line}' names step {named}; the second run on one instance first differs from the first at step {differing}");
        }

        var freshFirst = VehicleRuns.Run(bytes, WorldFile.Value, factory);
        var freshSecond = VehicleRuns.Run(bytes, WorldFile.Value, factory);
        Assert.True(
            FirstDifferingStep(freshFirst, freshSecond) is null,
            $"{failed.Stream}: two fresh faulted instances gave different hashes; only the one-instance reload should differ");
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// <c>streams record --engine fixture --fault &lt;fault&gt; --all --reason "test" --out &lt;streams&gt;</c> in a fresh
    /// process in <paramref name="layout"/>; it must exit 0 and leave one stream per named scenario in
    /// <paramref name="streams"/>.
    /// </summary>
    private static void RecordAll(TempDirectory layout, TempDirectory streams, string fault)
    {
        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(
            layout.Path, NoEnvironment, "streams", "record", "--engine", Fixture, "--fault", fault, "--all", "--reason", "test", "--out", streams.Path);
        Assert.True(exit == 0, $"simcore streams record --engine fixture --fault {fault} --all exited {exit}; stdout: {stdout}; stderr: {stderr}");
        var recorded = Directory.GetFiles(streams.Path, "*.mmrs").Select(p => Path.GetFileNameWithoutExtension(p)).Order(StringComparer.Ordinal);
        Assert.Equal(NamedStreams.Order(StringComparer.Ordinal), recorded);
    }

    /// <summary>
    /// Every check line of <paramref name="stdout"/>, in order: every line but the last, which must be the total. A
    /// line that is not a check line fails the test, naming it.
    /// </summary>
    private static List<CheckLine> CheckLines(string stdout, string label)
    {
        var lines = Lines(stdout);
        Assert.True(lines.Length > 0, $"{label}: no output");
        Assert.True(TotalPattern().IsMatch(lines[^1]), $"{label}: the last line '{lines[^1]}' is not the total 'vehicles checks: <n> checks, <p> pass, <f> fail'");
        var checks = new List<CheckLine>();
        foreach (var line in lines[..^1])
        {
            var match = CheckPattern().Match(line);
            Assert.True(match.Success, $"{label}: '{line}' is not a '<scenario> <stream>: pass|fail <measured> (bound <bound>)' line");
            checks.Add(new CheckLine(
                line,
                match.Groups["scenario"].Value,
                match.Groups["stream"].Value,
                match.Groups["verdict"].Value,
                Pairs(match.Groups["measured"].Value, line),
                Pairs(match.Groups["bound"].Value, line)));
        }

        return checks;
    }

    /// <summary>The <c>&lt;name&gt;=&lt;value&gt;</c> pairs of a line's measured or bound part, joined by <c>", "</c>.</summary>
    private static Dictionary<string, double> Pairs(string part, string line)
    {
        var pairs = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var item in part.Split(", "))
        {
            var match = PairPattern().Match(item);
            Assert.True(match.Success, $"'{line}': '{item}' is not a <name>=<value> pair");
            var value = double.Parse(match.Groups["value"].Value, NumberStyles.Float, CultureInfo.InvariantCulture);
            Assert.True(pairs.TryAdd(match.Groups["name"].Value, value), $"'{line}': {match.Groups["name"].Value} appears twice");
        }

        return pairs;
    }

    /// <summary>The total line for <paramref name="checks"/> check lines.</summary>
    private static string Total(int checks, int passed, int failed) =>
        string.Create(CultureInfo.InvariantCulture, $"vehicles checks: {checks} checks, {passed} pass, {failed} fail");

    /// <summary>The lines of <paramref name="stdout"/>, without the final line break or empty lines.</summary>
    private static string[] Lines(string stdout) => stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The line a fixture <c>--fault</c> that is not a model code of the fault table prints (contracts/vehicles-cli.md, Faults).</summary>
    private static string NotAModelFault(string command, string code) =>
        $"{command}: --fault {code}: \"{code}\" is not a model fault of the fixture engine's fault table; the fixture engine runs only the table's model faults (kind \"model\")";

    /// <summary>Whether a printed bound equals the configured value, up to the printed form's rounding of a float.</summary>
    private static bool Close(double printed, double configured) =>
        printed == configured || System.Math.Abs(printed - configured) <= 1e-6 * System.Math.Max(1.0, System.Math.Abs(configured));

    /// <summary>The streams that back <paramref name="scenario"/> (data-model.md, Vehicle scenarios, "Backs").</summary>
    private static string[] BackingStreams(string scenario) => scenario switch
    {
        "US1.1" or "US1.9" => FlatAcceleration,
        "US1.2" => [BrakeToStop],
        "US1.3" => ["turning-circle"],
        "US1.4" => ["rolling-terrain"],
        "US1.5" => ["ramp-jump"],
        "US1.6" => Collisions,
        "US1.7" => ["thin-wall"],
        "US1.8" or "US1.10" => NamedStreams,
        "US1.11" => ["rejected-commands"],
        _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Not a US1 scenario 1 to 11."),
    };

    /// <summary>
    /// The measured values of <paramref name="scenario"/>, each with its bound's name and configured value, as
    /// <c>FixtureChecksTests</c> keys them (the selection report's <c>checks[]</c> names).
    /// </summary>
    private static Bounded[] Expectations(string scenario)
    {
        var selection = Thresholds.Value;
        var tolerance = (double)Vehicles.Value.ContactTolerance;
        var maxTilt = (double)selection.Acceleration.MaxTiltDeg;
        return scenario switch
        {
            "US1.1" =>
            [
                new("fractionOfTopSpeed", "minFractionOfTopSpeed", (double)selection.Acceleration.MinFractionOfTopSpeed),
                new("overshootFraction", "maxOvershootFraction", (double)selection.Acceleration.MaxOvershootFraction),
                new("maxTiltDeg", "maxTiltDeg", maxTilt),
            ],
            "US1.2" =>
            [
                new("distanceFraction", "maxDistanceFraction", (double)selection.Braking.MaxDistanceFraction),
                new("speedAtRest", "restSpeed", (double)selection.Braking.RestSpeed),
                new("maxTiltDeg", "maxTiltDeg", maxTilt),
            ],
            "US1.3" =>
            [
                new("headingChangeDeg", "minHeadingChangeDeg", 360.0),
                new("headingReversals", "maxHeadingReversals", 0.0),
                new("maxSpeedError", "speedBand", (double)selection.Turning.SpeedBand),
                new("radiusError", "maxRadiusError", (double)selection.Turning.MaxRadiusError),
            ],
            "US1.4" =>
            [
                new("maxPenetration", "contactTolerance", tolerance),
                new("finalTiltDeg", "maxTiltDeg", maxTilt),
            ],
            "US1.5" =>
            [
                new("lipAirborneOffsetSteps", "lipAirborneWithinSteps", (double)selection.Landing.LipAirborneWithinSteps),
                new("landingPenetration", "contactTolerance", tolerance),

                // ⌈settleSeconds × rate⌉ at ramp-jump's 30 Hz.
                new("settleSteps", "maxSettleSteps", System.Math.Ceiling((double)selection.Landing.SettleSeconds * 30.0)),
            ],
            "US1.6" =>
            [
                new("contactEventOffsetSteps", "contactEventOffsetSteps", 0.0),
                new("maxPenetration", "contactTolerance", tolerance),
                new("closingSpeedFraction", "maxClosingSpeedFraction", (double)selection.Collision.MaxClosingSpeedFraction),
            ],
            "US1.7" => [new("maxPastFarFace", "maxPastFarFace", 0.0)],
            "US1.8" or "US1.9" or "US1.10" or "US1.11" => [new("differingSteps", "maxDifferingSteps", 0.0)],
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Not a US1 scenario 1 to 11."),
        };
    }

    /// <summary>The first step of <paramref name="second"/> whose full hash differs from <paramref name="first"/>'s at the same step, or null.</summary>
    private static uint? FirstDifferingStep(VehicleRun first, VehicleRun second)
    {
        Assert.Equal(first.Steps.Count, second.Steps.Count);
        for (var i = 0; i < first.Steps.Count; i++)
        {
            Assert.Equal(first.Steps[i].Step, second.Steps[i].Step);
            if (first.Steps[i].Hash != second.Steps[i].Hash)
            {
                return second.Steps[i].Step;
            }
        }

        return null;
    }

    /// <summary>
    /// A new temporary directory laid out as the repository for the commands: a copy of <c>simcore/</c> and of every
    /// committed pin file's identity inputs at the same relative paths, each source opened read-only, checked to give
    /// every committed engine the repository's identity.
    /// </summary>
    private static TempDirectory RepositoryLayout(string prefix)
    {
        var work = TempDirectories.Create(prefix);
        try
        {
            CopyTree(RepoPaths.SimCore, work.Combine("simcore"));
            var pins = Directory.GetFiles(RepoPaths.Combine("simcore", "vehicles", "engines"), "*.json");
            Array.Sort(pins, StringComparer.Ordinal);
            foreach (var pin in pins)
            {
                foreach (var input in PinFile.Read(pin).IdentityInputs)
                {
                    CopyFile(RepoPaths.Combine(input.Split('/')), work.Combine(input.Split('/')));
                }
            }

            foreach (var engine in pins.Select(p => Path.GetFileNameWithoutExtension(p)).Where(EngineCatalog.IsKnown))
            {
                Assert.Equal(EngineCatalog.Identity(engine, RepoPaths.Root), EngineCatalog.Identity(engine, work.Path));
            }
        }
        catch
        {
            work.Dispose();
            throw;
        }

        return work;
    }

    /// <summary>Copies <paramref name="source"/> recursively into <paramref name="target"/>, in ordinal order.</summary>
    private static void CopyTree(string source, string target)
    {
        Directory.CreateDirectory(target);
        var files = Directory.GetFiles(source);
        Array.Sort(files, StringComparer.Ordinal);
        foreach (var file in files)
        {
            CopyFile(file, Path.Combine(target, Path.GetFileName(file)));
        }

        var directories = Directory.GetDirectories(source);
        Array.Sort(directories, StringComparer.Ordinal);
        foreach (var directory in directories)
        {
            CopyTree(directory, Path.Combine(target, Path.GetFileName(directory)));
        }
    }

    /// <summary>Copies one file, opened for reading only, to a new file at <paramref name="target"/>.</summary>
    private static void CopyFile(string source, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
    }

    /// <summary>
    /// Every file under <paramref name="root"/> by its relative path (with <c>/</c>): its length, the XxHash128 of its
    /// bytes, read through a read-only stream, and its last-write time.
    /// </summary>
    private static SortedDictionary<string, FileState> Snapshot(string root)
    {
        var snapshot = new SortedDictionary<string, FileState>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
        {
            var hash = new XxHash128();
            long length;
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                hash.Append(stream);
                length = stream.Length;
            }

            var relative = Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/');
            snapshot.Add(relative, new FileState(length, hash.GetCurrentHashAsUInt128(), File.GetLastWriteTimeUtc(file)));
        }

        return snapshot;
    }

    /// <summary><c>added</c>, <c>removed</c> and <c>changed &lt;path&gt;</c> for every difference between two snapshots, in ordinal order.</summary>
    private static string[] Differences(SortedDictionary<string, FileState> before, SortedDictionary<string, FileState> after)
    {
        var differences = new List<string>();
        foreach (var (path, state) in before)
        {
            if (!after.TryGetValue(path, out var now))
            {
                differences.Add($"removed {path}");
            }
            else if (now != state)
            {
                differences.Add($"changed {path}");
            }
        }

        differences.AddRange(after.Keys.Where(path => !before.ContainsKey(path)).Select(path => $"added {path}"));
        differences.Sort(StringComparer.Ordinal);
        return [.. differences];
    }

    /// <summary>The committed <c>simcore/vehicles/config/default.json</c>'s vehicle section, compiled at <paramref name="hz"/>.</summary>
    private static CompiledVehicleConfig Compile(int hz)
    {
        var load = SimConfigJson.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "config", "default.json"));
        Assert.Empty(load.Errors);
        return CompiledVehicleConfig.Create(Assert.IsType<VehicleConfig>(load.VehicleConfig), hz);
    }

    /// <summary>The committed <c>simcore/vehicles/selection.json</c>, checked.</summary>
    private static SelectionConfig LoadSelection()
    {
        var load = SelectionConfigValidator.Check(RepoPaths.ReadAllText("simcore", "vehicles", "selection.json"));
        Assert.Empty(load.Errors);
        return Assert.IsType<SelectionConfig>(load.Config);
    }

    /// <summary>One check line: <c>&lt;scenario&gt; &lt;stream&gt;: pass|fail &lt;measured&gt; (bound &lt;bound&gt;)</c>.</summary>
    [GeneratedRegex(@"^(?<scenario>\S+) (?<stream>[a-z0-9-]+): (?<verdict>pass|fail) (?<measured>\S.*) \(bound (?<bound>\S.*)\)$", RegexOptions.CultureInvariant)]
    private static partial Regex CheckPattern();

    /// <summary>One <c>&lt;name&gt;=&lt;value&gt;</c> pair of a check line.</summary>
    [GeneratedRegex(@"^(?<name>[A-Za-z][A-Za-z0-9]*)=(?<value>[^\s,=]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex PairPattern();

    /// <summary>The total line.</summary>
    [GeneratedRegex(@"^vehicles checks: [0-9]+ checks, [0-9]+ pass, [0-9]+ fail$", RegexOptions.CultureInvariant)]
    private static partial Regex TotalPattern();

    /// <summary>A check line that measured nothing: its stream not comparable, the reason code in place of the values.</summary>
    [GeneratedRegex(@"^(?<scenario>US1\.[0-9]+) (?<stream>[a-z0-9-]+): fail StreamNotComparable \(bound (?<bound>\S.*)\)$", RegexOptions.CultureInvariant)]
    private static partial Regex NotComparableCheckPattern();

    /// <summary>A file's length, content hash and last-write time.</summary>
    private readonly record struct FileState(long Length, UInt128 Hash, DateTime LastWriteUtc);

    /// <summary>A measured value of a check, the name of its bound and the bound's configured value.</summary>
    private sealed record Bounded(string Measured, string Bound, double Expected);

    /// <summary>One parsed check line: its text, scenario, stream, verdict, measured values and bounds.</summary>
    private sealed record CheckLine(
        string Line,
        string Scenario,
        string Stream,
        string Verdict,
        IReadOnlyDictionary<string, double> Measured,
        IReadOnlyDictionary<string, double> Bounds);

    /// <summary>
    /// A factory whose every <c>Create</c> hands out the same instance of <c>inner</c>, behind a wrapper that ignores
    /// <c>Dispose</c>, so <c>StreamRunner</c> can run a stream twice on one instance; disposing the factory disposes the
    /// instance, once (contracts/engine-adapter.md#interface, Ownership).
    /// </summary>
    private sealed class SharedInstanceFactory : IVehicleEngineFactory, IDisposable
    {
        private readonly IVehicleEngine _instance;
        private readonly Retained _retained;
        private bool _disposed;

        public SharedInstanceFactory(IVehicleEngineFactory inner)
        {
            Identity = inner.Identity;
            _instance = inner.Create();
            _retained = new Retained(_instance);
        }

        public EngineIdentity Identity { get; }

        public IVehicleEngine Create() => _retained;

        public void Dispose()
        {
            if (!_disposed)
            {
                _disposed = true;
                _instance.Dispose();
            }
        }

        /// <summary>The shared instance, every call but <c>Dispose</c> forwarded.</summary>
        private sealed class Retained : IVehicleEngine
        {
            private readonly IVehicleEngine _inner;

            public Retained(IVehicleEngine inner) => _inner = inner;

            public EngineIdentity Identity => _inner.Identity;

            public EngineResult Load(ReadOnlySpan<StaticTriangle> triangles, CompiledVehicleConfig config) => _inner.Load(triangles, config);

            public EngineResult Begin(ReadOnlySpan<uint> vehicleIds) => _inner.Begin(vehicleIds);

            public EngineResult Step(ReadOnlySpan<VehicleBody> bodiesIn, Span<VehicleBody> bodiesOut, float substepLength) =>
                _inner.Step(bodiesIn, bodiesOut, substepLength);

            public void Dispose()
            {
                // The shared instance outlives each run; SharedInstanceFactory.Dispose disposes it once.
            }
        }
    }
}
