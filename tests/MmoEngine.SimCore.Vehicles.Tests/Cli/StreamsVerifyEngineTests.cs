using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Config;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Server.Checks;
using MmoEngine.SimCore.Vehicles.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Cli;

/// <summary>
/// US1 scenario 8 (specs/016-vehicle-physics-selection/spec.md; tasks.md T056, T070, T072): "Given any committed
/// vehicle stream of a candidate, When it is stepped in two separate processes on that candidate's server build,
/// Then the check passes only if the per-step state hashes are identical and equal the stream's committed expected
/// hashes." The two processes are child <c>simcore streams verify --engine &lt;engine&gt;</c> runs
/// (contracts/vehicles-cli.md, Changed 015 commands), each in its own temporary working directory, with the same
/// <c>--dir</c> and <c>--content</c>. A <c>match</c> line means every step's full hash and version 1 part hash
/// equal the stream's committed expected hashes, so two processes that both print <c>match</c> for a stream gave
/// hashes equal to each other and to the committed ones.
/// </summary>
/// <remarks>
/// <para>
/// Only the fixture's outcome is asserted. Bepu's committed streams are recorded on one machine and verified on
/// CI's runners, so whether its server build reproduces them is evidence the selection's server phase records,
/// never a test assertion (tasks.md, "Real engines' verdicts"; plan.md, the T056 decision): for Bepu the test
/// asserts that each process prints exactly one outcome per committed stream, then a total that counts them, and
/// exits with the code those outcomes give, whichever they are.
/// </para>
/// <para>
/// The output lines are 015's (specs/015-shared-simulation-core/contracts/simcore-cli.md#streams-verify), one
/// outcome per <c>*.mmrs</c> of <c>--dir</c> in ordinal name order: <c>&lt;name&gt;: match, &lt;steps&gt; steps,
/// final &lt;hash&gt;</c> (the last step's expected full hash); the divergence report, whose first line is
/// <c>DIVERGED stream &lt;name&gt;, build server, first divergent step &lt;n&gt;, against the expected hashes</c> and
/// whose further lines are indented two spaces; <c>REFUSED stream &lt;name&gt;: step &lt;n&gt; faulted: …</c> for a
/// step fault; and last <c>streams verify: &lt;n&gt; streams, &lt;m&gt; match, &lt;d&gt; diverged, &lt;c&gt; not
/// comparable, &lt;r&gt; refused</c>. Exit 1 when any stream diverged, else 2 when any was refused, else 0. A
/// committed stream that is <c>NOT COMPARABLE</c> with its own engine's build, or refused for anything but a step
/// fault, is a defect of the harness (another identity, a missing engine or content), never an engine's verdict,
/// so it fails the test.
/// </para>
/// <para>
/// The command reads the engine's pin file <c>simcore/vehicles/engines/&lt;engine&gt;.json</c> and its identity
/// inputs from the repository in its working directory, as <c>vehicles identity</c> does (plan.md, the T044
/// decision). So each child's temporary working directory is laid out with copies of exactly those files, read
/// from the repository read-only, and the test first checks that the layout gives the repository's identity.
/// <c>--dir</c> and <c>--content</c> are absolute paths: the committed <c>simcore/vehicles/streams/&lt;engine&gt;</c>
/// and <c>simcore/vehicles/content</c>, or a <see cref="TempDirectories"/> copy. The children run through T012's
/// <see cref="SimcoreCli.RunInFreshProcess(string, IReadOnlyDictionary{string, string}, string[])"/>; Bepu's
/// carry <c>DOTNET_PreferredVectorBitWidth=128</c>, its server vector pin (FR-001, research R8).
/// </para>
/// <para>
/// The denial is the fault table's <c>stale-expected-hash</c> input (data-model.md, Fixture engine and fault
/// table), built at test time and never committed: the fixture's committed streams copied into a temporary
/// directory, with <c>flat-accel-30hz</c>'s step 15 expected full hash flipped in its lowest bit by
/// <see cref="VehicleStreamBytes.WithExpectedHash"/>. The API it calls beyond the contracts, settled here
/// (tasks.md T056, T072), in <c>MmoEngine.SimCore.Vehicles.Server.Checks</c>:
/// <c>VehicleChecks.Run(string engine, string repositoryRoot, string streamsDirectory, string contentDirectory, SelectionConfig selection, string? fault = null, IReadOnlyCollection&lt;string&gt;? scenarios = null)</c>,
/// the checks of <c>simcore vehicles checks</c> (contracts/vehicles-cli.md) on <c>engine</c>'s server
/// build, returning one <c>CheckResult</c> per scenario run, in scenario order (only the scenarios named, by
/// <c>"US1.&lt;n&gt;"</c>, when <c>scenarios</c> is given). Its US1.8 check runs the two child <c>streams verify</c>
/// processes and fails with a <c>CheckFailure</c> whose <c>Reason</c> is <c>"ServerNotReproducible"</c>, whose
/// <c>Stream</c> is the stream and whose <c>Step</c> is its first divergent step (contracts/selection-report.md,
/// <c>{stream, step}</c>); the <c>CheckResult</c> and <c>CheckFailure</c> are those of the check tests
/// (<c>AccelerationCheckTests</c>, <c>RepeatRunCheckTests</c>).
/// </para>
/// <para>
/// Every child process here runs the shipped <c>simcore</c>, <see cref="SimcoreCli.ShippedSimcore"/>, and the in-process
/// check calls <c>VehicleChecks.Run</c>'s internal overload that takes that <c>simcore.dll</c> for US1.8's children
/// (tasks.md T133a): the copy beside the tests is the one <c>coverlet.collector</c> instruments in place when the tests
/// run with coverage.
/// </para>
/// </remarks>
public sealed partial class StreamsVerifyEngineTests
{
    private const string Fixture = "fixture";
    private const string Bepu = "bepu";
    private const string VectorPinVariable = "DOTNET_PreferredVectorBitWidth";
    private const string VectorPinValue = "128";
    private const string Scenario = "US1.8";
    private const string ServerNotReproducible = "ServerNotReproducible";

    /// <summary>The stream the <c>stale-expected-hash</c> input changes.</summary>
    private const string StaleStream = "flat-accel-30hz";

    /// <summary>The step whose expected hash the <c>stale-expected-hash</c> input flips.</summary>
    private const uint StaleStep = 15;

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

    /// <summary>No environment entry: the child inherits the test process's environment.</summary>
    private static readonly IReadOnlyDictionary<string, string?> NoEnvironment = new Dictionary<string, string?>(StringComparer.Ordinal);

    /// <summary>Bepu's server vector pin.</summary>
    private static readonly IReadOnlyDictionary<string, string?> VectorPin =
        new Dictionary<string, string?>(StringComparer.Ordinal) { [VectorPinVariable] = VectorPinValue };

    /// <summary>The committed <c>simcore/vehicles/selection.json</c>, checked.</summary>
    private static readonly Lazy<SelectionConfig> Thresholds = new(LoadSelection);

    private enum OutcomeKind
    {
        Match,
        Diverged,
        StepFaulted,
    }

    /// <summary>The committed vehicle content: <c>simcore/vehicles/content</c>.</summary>
    private static string Content => RepoPaths.Combine("simcore", "vehicles", "content");

    /// <summary>
    /// US1 scenario 8 on the fixture: Given the fixture's committed streams
    /// (<c>simcore/vehicles/streams/fixture/</c>, the 14 named streams), When two child <c>simcore streams verify
    /// --engine fixture</c> processes run with the same <c>--dir</c> and <c>--content</c>, each in its own temporary
    /// working directory, Then both exit 0 and each prints exactly one <c>match</c> line per committed stream, by
    /// name in ordinal order, with the stream's step count and last expected full hash, then
    /// <c>streams verify: 14 streams, 14 match, 0 diverged, 0 not comparable, 0 refused</c>.
    /// </summary>
    [Fact]
    public void EveryCommittedStreamMatchesInTwoFreshProcesses()
    {
        var directory = VehicleRuns.StreamsDirectory(Fixture);
        var names = CommittedNames(directory);
        Assert.Equal(NamedStreams.Order(StringComparer.Ordinal), names);
        string[] expected =
        [
            .. names.Select(name => MatchLine(Fixture, name)),
            Total(names.Count, names.Count, 0, 0),
        ];

        for (var child = 1; child <= 2; child++)
        {
            using var work = WorkingDirectory(Fixture, $"verify-fixture-{child}");
            var (exit, stdout, stderr) = Verify(Fixture, directory, work, NoEnvironment);

            Assert.True(exit == 0, $"child {child}: simcore streams verify --engine fixture exited {exit}; stdout: {stdout}; stderr: {stderr}");
            Assert.Equal(expected, Lines(stdout));
        }
    }

    /// <summary>
    /// US1 scenario 8 on Bepu's server build, recorded and never asserted: Given Bepu's committed streams
    /// (<c>simcore/vehicles/streams/bepu/</c>, the 14 named streams), When two child <c>simcore streams verify
    /// --engine bepu</c> processes run with the same <c>--dir</c> and <c>--content</c> and
    /// <c>DOTNET_PreferredVectorBitWidth=128</c>, each in its own temporary working directory, Then each prints
    /// exactly one outcome per committed stream, by name in ordinal order (a <c>match</c> line with the stream's step
    /// count and last expected hash, a <c>DIVERGED stream &lt;name&gt;</c> report naming one of its steps, or
    /// <c>REFUSED stream &lt;name&gt;: step &lt;n&gt; faulted: …</c> naming one of its steps), then the total line,
    /// whose counts equal those outcomes, and exits 0 when every outcome is <c>match</c>, 1 when any diverged and 2
    /// otherwise. A <c>NOT COMPARABLE</c> line or any other <c>REFUSED</c> line fails the test as a harness defect.
    /// </summary>
    [Fact]
    public void BepuRecordsOneOutcomePerCommittedStreamInTwoFreshProcesses()
    {
        var directory = VehicleRuns.StreamsDirectory(Bepu);
        var names = CommittedNames(directory);
        Assert.Equal(NamedStreams.Order(StringComparer.Ordinal), names);

        for (var child = 1; child <= 2; child++)
        {
            using var work = WorkingDirectory(Bepu, $"verify-bepu-{child}");
            var (exit, stdout, stderr) = Verify(Bepu, directory, work, VectorPin);
            var label = $"child {child} (exit {exit}; stdout: {stdout}; stderr: {stderr})";
            var lines = Lines(stdout);
            Assert.True(lines.Length > 0, $"{label}: no output");

            var outcomes = Outcomes(lines, label);
            Assert.Equal(names, outcomes.Select(o => o.Stream));
            foreach (var outcome in outcomes)
            {
                switch (outcome.Kind)
                {
                    case OutcomeKind.Match:
                        Assert.Equal(MatchLine(Bepu, outcome.Stream), outcome.Line);
                        break;
                    default:
                        Assert.Contains(outcome.Step, StepsOf(Bepu, outcome.Stream));
                        break;
                }
            }

            var matched = outcomes.Count(o => o.Kind == OutcomeKind.Match);
            var diverged = outcomes.Count(o => o.Kind == OutcomeKind.Diverged);
            var refused = outcomes.Count(o => o.Kind == OutcomeKind.StepFaulted);
            Assert.Equal(Total(names.Count, matched, diverged, refused), lines[^1]);
            var expectedExit = diverged > 0 ? 1 : refused > 0 ? 2 : 0;
            Assert.True(exit == expectedExit, $"{label}: {matched} match, {diverged} diverged and {refused} refused give exit {expectedExit}");
        }
    }

    /// <summary>
    /// US1 scenario 8's denial, the <c>stale-expected-hash</c> input: Given the fixture's committed streams copied
    /// into a temporary directory with <c>flat-accel-30hz</c>'s step 15 expected hash flipped in its lowest bit (the
    /// trailer rewritten), When <c>simcore streams verify --engine fixture</c> runs on the copy in a child process,
    /// Then it exits 1, the <c>flat-accel-30hz</c> report names step 15 as the first divergent step, every other
    /// stream prints its <c>match</c> line and the total is 14 streams, 13 match and 1 diverged; and When
    /// <c>VehicleChecks</c> runs US1 scenario 8 on the copy, Then the check fails with <c>ServerNotReproducible</c>
    /// naming <c>flat-accel-30hz</c> and step 15.
    /// </summary>
    [Fact]
    public void AStaleExpectedHashIsServerNotReproducible()
    {
        using var streams = TempDirectories.CopyOf(VehicleRuns.StreamsDirectory(Fixture), "stale-expected-hash");
        var committed = VehicleRuns.ReadCommittedStream(Fixture, StaleStream);
        var index = VehicleStreamBytes.StepIndex(committed, StaleStep);
        var stale = VehicleStreamBytes.WithExpectedHash(committed, index, VehicleStreamBytes.ExpectedHash(committed, index) ^ 1UL);
        File.WriteAllBytes(streams.Combine(StaleStream + ".mmrs"), stale);
        var names = CommittedNames(streams.Path);
        Assert.Equal(NamedStreams.Order(StringComparer.Ordinal), names);

        using (var work = WorkingDirectory(Fixture, "verify-stale"))
        {
            var (exit, stdout, stderr) = Verify(Fixture, streams.Path, work, NoEnvironment);

            Assert.True(exit == 1, $"simcore streams verify --engine fixture exited {exit} on the stale copy; stdout: {stdout}; stderr: {stderr}");
            var lines = Lines(stdout);
            Assert.Contains($"DIVERGED stream {StaleStream}, build server, first divergent step {StaleStep}, against the expected hashes", lines);
            foreach (var name in names.Where(n => n != StaleStream))
            {
                Assert.Contains(MatchLine(Fixture, name), lines);
            }

            Assert.Equal(Total(names.Count, names.Count - 1, 1, 0), lines[^1]);
        }

        var results = VehicleChecks.Run(
            engine: Fixture,
            repositoryRoot: RepoPaths.Root,
            streamsDirectory: streams.Path,
            contentDirectory: Content,
            selection: Thresholds.Value,
            fault: null,
            scenarios: [Scenario],
            seeds: null,
            simcore: SimcoreCli.ShippedSimcore);

        var result = Assert.Single(results);
        Assert.Equal(Scenario, result.Scenario);
        Assert.True(result.Verdict == CheckVerdict.Fail, $"the verdict is {result.Verdict}, not Fail");
        var failure = Assert.IsType<CheckFailure>(result.Failure);
        Assert.Equal(ServerNotReproducible, failure.Reason);
        Assert.Equal(StaleStream, failure.Stream);
        Assert.Equal(StaleStep, failure.Step);
    }

    /// <summary>Rows of <see cref="AnEditedExpectedHashDivergesNamingIt"/>: which expected hash of one step is edited.</summary>
    public static TheoryData<string> EditedHashes => ["hash", "v1-part", "both"];

    /// <summary>
    /// contracts/vehicles-cli.md, <c>streams verify --engine</c> (a version 2 stream verified against its expected hashes,
    /// each step's full hash and version 1 part hash; tasks.md T134, run in process with the repository as the one it
    /// reads): Given a folder holding only the fixture's committed <c>flat-accel-30hz</c> with the 10th step's expected
    /// full hash, or its version 1 part hash, or both, flipped in the lowest bit, When <c>streams verify --engine fixture</c>
    /// runs on it, Then it exits 1 and prints exactly <c>DIVERGED stream flat-accel-30hz, build server, first divergent
    /// step &lt;s&gt;, against the expected hashes</c>, then the line of each edited hash, <c>  hash  expected &lt;e&gt;
    /// server &lt;a&gt;</c> and <c>  v1PartHash  expected &lt;e&gt;  server &lt;a&gt;</c>, in that order, each as 16 hex
    /// digits, and the total <c>streams verify: 1 streams, 0 match, 1 diverged, 0 not comparable, 0 refused</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(EditedHashes))]
    public void AnEditedExpectedHashDivergesNamingIt(string edit)
    {
        const string Stream = "flat-accel-30hz";
        const int Index = 9;
        var committed = VehicleRuns.ReadCommittedStream(Fixture, Stream);
        var step = VehicleStreamBytes.StepNumber(committed, Index);
        var hash = VehicleStreamBytes.ExpectedHash(committed, Index);
        var v1Part = VehicleStreamBytes.ExpectedV1PartHash(committed, Index);
        var edited = edit is "hash" or "both" ? VehicleStreamBytes.WithExpectedHash(committed, Index, hash ^ 1UL) : committed;
        edited = edit is "v1-part" or "both" ? VehicleStreamBytes.WithExpectedV1PartHash(edited, Index, v1Part ^ 1UL) : edited;
        using var directory = TempDirectories.Create("verify-edited-" + edit);
        File.WriteAllBytes(directory.Combine(Stream + ".mmrs"), edited);

        var (exit, stdout, stderr) = SimcoreCli.RunInProcess("streams", "verify", "--engine", Fixture, "--dir", directory.Path, "--content", Content);

        var expected = new StringBuilder(string.Create(
            CultureInfo.InvariantCulture,
            $"DIVERGED stream {Stream}, build server, first divergent step {step}, against the expected hashes"));
        if (edit is "hash" or "both")
        {
            expected.Append(CultureInfo.InvariantCulture, $"\n  hash  expected {hash ^ 1UL:x16}  server {hash:x16}");
        }

        if (edit is "v1-part" or "both")
        {
            expected.Append(CultureInfo.InvariantCulture, $"\n  v1PartHash  expected {v1Part ^ 1UL:x16}  server {v1Part:x16}");
        }

        expected.Append("\nstreams verify: 1 streams, 0 match, 1 diverged, 0 not comparable, 0 refused\n");
        Assert.True(exit == 1, $"{edit}: streams verify exited {exit}, not 1; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(expected.ToString(), stdout);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// Runs <c>simcore streams verify --engine &lt;engine&gt; --dir &lt;directory&gt; --content &lt;content&gt;</c> in a
    /// fresh child process whose working directory is <paramref name="work"/>.
    /// </summary>
    private static (int Exit, string Stdout, string Stderr) Verify(
        string engine,
        string directory,
        TempDirectory work,
        IReadOnlyDictionary<string, string?> environment) =>
        SimcoreCli.RunInFreshProcess(work.Path, environment, "streams", "verify", "--engine", engine, "--dir", directory, "--content", Content);

    /// <summary>
    /// A new temporary working directory laid out with what the command reads from the repository besides
    /// <c>--dir</c> and <c>--content</c>: <paramref name="engine"/>'s pin file and each of its identity inputs,
    /// copied read-only to the same relative paths. It gives the repository's identity, which is checked.
    /// </summary>
    private static TempDirectory WorkingDirectory(string engine, string prefix)
    {
        var work = TempDirectories.Create(prefix);
        try
        {
            string[] pin = ["simcore", "vehicles", "engines", engine + ".json"];
            Copy(pin, work);
            foreach (var input in PinFile.Read(RepoPaths.Combine(pin)).IdentityInputs)
            {
                Copy(input.Split('/'), work);
            }

            Assert.Equal(EngineCatalog.Identity(engine, RepoPaths.Root), EngineCatalog.Identity(engine, work.Path));
        }
        catch
        {
            work.Dispose();
            throw;
        }

        return work;
    }

    /// <summary>Copies the repository file at <paramref name="parts"/>, opened for reading only, to the same relative path under <paramref name="work"/>.</summary>
    private static void Copy(string[] parts, TempDirectory work)
    {
        var target = work.Combine(parts);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using var input = RepoPaths.OpenRead(parts);
        using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
    }

    /// <summary>The <c>*.mmrs</c> files of <paramref name="directory"/>, by name without the extension, in ordinal order.</summary>
    private static IReadOnlyList<string> CommittedNames(string directory)
    {
        Assert.True(Directory.Exists(directory), $"{directory} does not exist");
        var names = Directory.GetFiles(directory)
            .Where(path => Path.GetExtension(path) == ".mmrs")
            .Select(path => Path.GetFileNameWithoutExtension(path))
            .ToList();
        names.Sort(StringComparer.Ordinal);
        return names;
    }

    /// <summary><paramref name="engine"/>'s committed stream <paramref name="name"/>, decoded.</summary>
    private static RecordedStream Committed(string engine, string name) =>
        RecordedStream.Decode(VehicleRuns.ReadCommittedStream(engine, name));

    /// <summary>The <c>match</c> line of <paramref name="engine"/>'s committed stream <paramref name="name"/>: its step count and last expected full hash.</summary>
    private static string MatchLine(string engine, string name)
    {
        var stream = Committed(engine, name);
        return string.Create(CultureInfo.InvariantCulture, $"{name}: match, {stream.Steps.Count} steps, final {stream.Steps[^1].ExpectedHash:x16}");
    }

    /// <summary>The step numbers of <paramref name="engine"/>'s committed stream <paramref name="name"/>.</summary>
    private static IReadOnlyList<uint?> StepsOf(string engine, string name) =>
        [.. Committed(engine, name).Steps.Select(s => (uint?)s.Step)];

    /// <summary>The total line for <paramref name="streams"/> streams, none of them not comparable.</summary>
    private static string Total(int streams, int matched, int diverged, int refused) =>
        string.Create(CultureInfo.InvariantCulture, $"streams verify: {streams} streams, {matched} match, {diverged} diverged, 0 not comparable, {refused} refused");

    /// <summary>The lines of <paramref name="stdout"/>, without the final line break.</summary>
    private static string[] Lines(string stdout) =>
        stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>
    /// One outcome per stream from every line before the total line: a match line, a divergence report's first line
    /// (its indented lines skipped), or a step fault's refusal. Fails on a <c>NOT COMPARABLE</c> line, any other
    /// <c>REFUSED</c> line, an indented line that continues no divergence report, or any other line.
    /// </summary>
    private static IReadOnlyList<Outcome> Outcomes(string[] lines, string label)
    {
        var outcomes = new List<Outcome>();
        var inReport = false;
        foreach (var line in lines[..^1])
        {
            if (line.StartsWith("  ", StringComparison.Ordinal))
            {
                Assert.True(inReport, $"{label}: the indented line '{line}' continues no DIVERGED report");
                continue;
            }

            inReport = false;
            var match = MatchPattern().Match(line);
            var diverged = DivergedPattern().Match(line);
            var faulted = StepFaultedPattern().Match(line);
            if (match.Success)
            {
                outcomes.Add(new Outcome(match.Groups["name"].Value, OutcomeKind.Match, null, line));
            }
            else if (diverged.Success)
            {
                outcomes.Add(new Outcome(diverged.Groups["name"].Value, OutcomeKind.Diverged, ParsedStep(diverged), line));
                inReport = true;
            }
            else if (faulted.Success)
            {
                outcomes.Add(new Outcome(faulted.Groups["name"].Value, OutcomeKind.StepFaulted, ParsedStep(faulted), line));
            }
            else if (line.StartsWith("NOT COMPARABLE stream ", StringComparison.Ordinal))
            {
                Assert.Fail($"{label}: a harness defect, a committed stream not comparable with its own engine's build: {line}");
            }
            else if (line.StartsWith("REFUSED stream ", StringComparison.Ordinal))
            {
                Assert.Fail($"{label}: a harness defect, a committed stream refused for something other than a step fault: {line}");
            }
            else
            {
                Assert.Fail($"{label}: '{line}' is not a streams verify outcome line");
            }
        }

        return outcomes;
    }

    private static uint ParsedStep(Match match) => uint.Parse(match.Groups["step"].Value, NumberStyles.None, CultureInfo.InvariantCulture);

    /// <summary>The committed <c>simcore/vehicles/selection.json</c>, checked.</summary>
    private static SelectionConfig LoadSelection()
    {
        var load = SelectionConfigValidator.Check(RepoPaths.ReadAllText("simcore", "vehicles", "selection.json"));
        Assert.Empty(load.Errors);
        return Assert.IsType<SelectionConfig>(load.Config);
    }

    [GeneratedRegex(@"^(?<name>[a-z0-9-]+): match, \d+ steps, final [0-9a-f]{16}$")]
    private static partial Regex MatchPattern();

    [GeneratedRegex(@"^DIVERGED stream (?<name>[a-z0-9-]+), build server, first divergent step (?<step>\d+), against the expected hashes$")]
    private static partial Regex DivergedPattern();

    [GeneratedRegex(@"^REFUSED stream (?<name>[a-z0-9-]+): step (?<step>\d+) faulted: .+$")]
    private static partial Regex StepFaultedPattern();

    /// <summary>One stream's outcome: its name, its kind, the step a divergence or step fault names, and its line.</summary>
    private sealed record Outcome(string Stream, OutcomeKind Kind, uint? Step, string Line);
}
