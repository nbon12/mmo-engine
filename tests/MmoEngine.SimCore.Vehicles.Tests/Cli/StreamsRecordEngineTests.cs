using System.Globalization;
using System.IO.Hashing;
using System.Text.RegularExpressions;
using MmoEngine.SimCore.Cli.Commands;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Cli;

/// <summary>
/// <c>simcore streams record --engine &lt;engine&gt;</c> (FR-017; specs/016-vehicle-physics-selection/contracts/vehicles-cli.md,
/// Changed 015 commands and "Regenerations with <c>--engine</c>"; tasks.md T068a, T070): it records the engine's
/// vehicle streams from <c>VehicleScenarioCatalog</c> with the engine's identity and <c>VehicleRulesRevision</c> in
/// each header, prints 015's line shapes, and appends to <c>&lt;out&gt;/REGENERATIONS.md</c> under 015's rules
/// (specs/015-shared-simulation-core/contracts/simcore-cli.md#regenerationsmd) with these additions: after the
/// <c>- Rules revision: &lt;n&gt;</c> line come <c>- Vehicle rules revision: &lt;n&gt;</c> and <c>- Engine: &lt;engine&gt;
/// &lt;release&gt; &lt;fingerprint&gt;</c>, each showing the old value as <c>(was &lt;old&gt;)</c> when a changed stream
/// carried another; the final state hash is the last step's expected full hash; the first changed step is the first
/// step at which either expected hash differs, or <c>none</c>; and an <c>--out</c> under the other catalog's folder, or
/// under another engine's, is refused with exit 2 and nothing written.
/// </summary>
/// <remarks>
/// <para>
/// The command reads the engine's pin file <c>simcore/vehicles/engines/&lt;engine&gt;.json</c> and its identity inputs
/// from the repository in its working directory, as <c>vehicles identity</c> does (plan.md, the T044 decision), and
/// its default paths are relative to it. So every run uses a temporary directory laid out as the repository: a copy of
/// <c>simcore/</c> and of every committed pin file's identity inputs, each read from the repository read-only and checked
/// to give the repository's identities. The rows whose <c>--out</c> is relative to the working directory, goes through a
/// symbolic link, or whose working directory is reached through one, and the row that takes every default, run in a
/// fresh child process whose working directory is the layout (T012's
/// <see cref="SimcoreCli.RunInFreshProcess(string, IReadOnlyDictionary{string, string}, string[])"/>); the recordings
/// with absolute paths (<see cref="Sandbox.Record"/>) and the identity they are compared with run in process with the
/// layout as the repository (<see cref="SimcoreCli.RunInProcessAt"/>, tasks.md T134).
/// The tests that record pass <c>--out</c> a separate, empty temporary directory and <c>--content</c> and
/// <c>--config</c> the layout's copies of <c>simcore/vehicles/content</c> and
/// <c>simcore/vehicles/config/default.json</c>, except <see cref="WithoutOutItWritesOnlyUnderItsEnginesFolder"/>, which
/// takes every default. The edited old files are made with T012's <see cref="VehicleStreamBytes"/>, which rewrites the
/// trailer (the contract's <c>fixChecksum</c>). The fingerprint every test expects is the one
/// <c>simcore vehicles identity --engine fixture</c> prints in the same layout.
/// </para>
/// </remarks>
public sealed partial class StreamsRecordEngineTests
{
    private const string Fixture = EngineCatalog.Fixture;

    /// <summary>The one scenario these tests record.</summary>
    private const string Scenario = "flat-accel-30hz";

    private const string Reason = "test";

    /// <summary>A row value that stands for no <c>--out</c> option.</summary>
    private const string NoOut = "(no --out)";

    /// <summary>The regeneration log's file name inside a streams folder.</summary>
    private const string RegenerationLog = "REGENERATIONS.md";

    /// <summary>The heading and sentence a new regeneration log starts with (015's simcore-cli.md#regenerationsmd).</summary>
    private const string Preamble =
        "# Stream regenerations\n\nThis file is appended by `simcore streams record`; each entry gives the reason and the old and new hashes.\n";

    private const string TableHeader = "| Stream | File hash | Final state hash | First changed step |";

    private const string TableRule = "| --- | --- | --- | --- |";

    /// <summary>The total line of a run that recorded one stream and changed it.</summary>
    private const string OneChanged = "streams record: 1 streams, 1 changed, 0 added, 0 removed, 0 unchanged";

    /// <summary>No environment entry: the child inherits the test process's environment.</summary>
    private static readonly IReadOnlyDictionary<string, string?> NoEnvironment = new Dictionary<string, string?>(StringComparer.Ordinal);

    /// <summary>
    /// Rows <c>(hash, position)</c>: the expected hash edited alone (the version 1 part hash or the full hash) and the
    /// step entry it is edited in (the first, the middle or the last).
    /// </summary>
    public static TheoryData<string, string> EditedHashes
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var hash in new[] { "v1-part", "full" })
            {
                foreach (var position in new[] { "first", "middle", "last" })
                {
                    data.Add(hash, position);
                }
            }

            return data;
        }
    }

    /// <summary>
    /// Rows <c>(out, engine)</c>, <c>--out</c> relative to the working directory: the vehicle catalog's fixture folder
    /// and the vehicle catalog itself without <c>--engine</c>; 015's catalog and a folder under it, and Bepu's folder
    /// and a folder under it, with <c>--engine fixture</c>; and the same folders cased differently (<c>Vehicles</c>,
    /// <c>Streams</c>, <c>Bepu</c>), which a case-insensitive file system (APFS, NTFS) resolves to the guarded folders,
    /// so they are refused on every host.
    /// </summary>
    public static TheoryData<string, string?> RefusedOuts => new()
    {
        { "simcore/vehicles/streams/fixture", null },
        { "simcore/vehicles/streams", null },
        { "simcore/streams", Fixture },
        { "simcore/streams/old", Fixture },
        { "simcore/vehicles/streams/bepu", Fixture },
        { "simcore/vehicles/streams/bepu/old", Fixture },
        { "simcore/Vehicles/streams", null },
        { "simcore/Streams", Fixture },
        { "simcore/vehicles/streams/Bepu", Fixture },
    };

    /// <summary>
    /// Rows <c>(row, engine, linkTo, below, folder)</c> of <see cref="AnOutLinkedIntoAGuardedFolderIsRefused"/>: a
    /// symbolic link outside the working directory to <c>linkTo</c> (relative to the working directory, empty for its
    /// root), <c>--out</c> the link with <c>below</c> appended, and the guarded folder the refusal names. <c>015</c>: a
    /// link to 015's catalog with <c>--engine fixture</c>; <c>other-engine</c>: a link to Bepu's folder with
    /// <c>--engine fixture</c>; <c>no-engine</c>: a link to Bepu's folder without <c>--engine</c>; <c>relative</c>: a
    /// link whose target is relative (<c>../…/simcore</c>, from a nested folder), with <c>--out &lt;link&gt;/streams</c>;
    /// <c>linked-root</c>: a link to the working directory itself, with <c>--out &lt;link&gt;/simcore/streams</c>, an
    /// absolute path through a symlinked repository root.
    /// </summary>
    public static TheoryData<string, string?, string, string, string> LinkedOuts => new()
    {
        { "015", Fixture, "simcore/streams", string.Empty, "simcore/streams" },
        { "other-engine", Fixture, "simcore/vehicles/streams/bepu", string.Empty, "simcore/vehicles/streams/bepu" },
        { "no-engine", null, "simcore/vehicles/streams/bepu", string.Empty, "simcore/vehicles/streams" },
        { "relative", Fixture, "simcore", "streams", "simcore/streams" },
        { "linked-root", Fixture, string.Empty, "simcore/streams", "simcore/streams" },
    };

    /// <summary>
    /// Rows <c>(row, path, expected)</c> of <see cref="RealPathFollowsEachLinkAsTheFileSystemDoes"/>, both relative to a
    /// temporary directory holding <c>real/sub/inner/</c> and the links its rows name: <c>plain</c>, a folder with no
    /// link; <c>missing-tail</c>, components that do not exist yet, appended as given; <c>absolute-link</c>, a link to an
    /// absolute target; <c>relative-link</c>, a link whose target is relative to the link's folder
    /// (<c>nest/up -&gt; ../real/sub</c>); <c>link-dot-dot</c>, a relative target with <c>..</c> resolved from the link's
    /// real folder, not from the path as typed (<c>hop -&gt; real/sub/inner</c>, then
    /// <c>real/sub/inner/back -&gt; ../../sib</c>, so <c>hop/back</c> is <c>real/sib</c>, where <c>hop/../../sib</c>
    /// read as text would leave the directory); <c>chained</c>, a link to a link; and <c>dangling</c>, a link to a target
    /// that does not exist, whose remaining <c>.</c> and <c>..</c> fold as text.
    /// </summary>
    public static TheoryData<string, string, string> RealPaths => new()
    {
        { "plain", "real/sub", "real/sub" },
        { "missing-tail", "real/sub/new/deeper", "real/sub/new/deeper" },
        { "absolute-link", "abs/sub/new", "real/sub/new" },
        { "relative-link", "nest/up", "real/sub" },
        { "link-dot-dot", "hop/back", "real/sib" },
        { "chained", "c1/sub", "real/sub" },
        { "dangling", "dangle/tail", "missing/end/tail" },
    };

    /// <summary>
    /// Rows of <see cref="AModelFaultThroughALinkedRootIsNotRecordedIntoTheCommittedFolder"/>: the child's working
    /// directory is the layout itself, or the symbolic link to it.
    /// </summary>
    public static TheoryData<bool> ThroughTheLink => [false, true];

    /// <summary>
    /// Rows of <see cref="AModelFaultIsNotRecordedIntoTheCommittedFolder"/>: <see cref="NoOut"/>, no <c>--out</c> (the
    /// engine's folder by default), and a folder under the engine's folder.
    /// </summary>
    public static TheoryData<string> CommittedFolderOuts => [NoOut, "simcore/vehicles/streams/fixture/old"];

    /// <summary>
    /// Rows of <see cref="AFaultThatKeepsTheIdentityRecordsIntoTheCommittedFolder"/>: <c>none</c> and an
    /// identity-preserving browser fault, each of which keeps the identity the pin file gives.
    /// </summary>
    public static TheoryData<string> IdentityKeepingFaults => ["none", "browser-perturb-step-15"];

    /// <summary>
    /// contracts/vehicles-cli.md, "Regenerations with <c>--engine</c>": Given a working directory laid out as the
    /// repository and an empty output directory, When <c>streams record --engine fixture --scenario flat-accel-30hz
    /// --reason "test"</c> runs into it, Then it exits 0 and prints <c>flat-accel-30hz: added; file &lt;trailer&gt;;
    /// final state &lt;hash&gt;</c> and the total <c>streams record: 1 streams, 0 changed, 1 added, 0 removed, 0
    /// unchanged</c>, the final state hash being the stream's last expected full hash; the directory then holds the
    /// stream and <c>REGENERATIONS.md</c> only; and the log is the heading and sentence, then one entry: the UTC heading
    /// of the run, <c>- Reason: test</c>, the command, <c>- Rules revision: 1</c>, <c>- Vehicle rules revision: 1</c> and
    /// <c>- Engine: fixture fixture-1 &lt;fingerprint&gt;</c> (the fingerprint <c>vehicles identity --engine fixture</c>
    /// prints), then the table with the row <c>| flat-accel-30hz | added: &lt;trailer&gt; | added: &lt;hash&gt; | |</c>.
    /// </summary>
    [Fact]
    public void AnEntryNamesTheVehicleRulesRevisionAndTheEngine()
    {
        using var sandbox = Sandbox.Create("streams-record-engine-entry");
        var identity = PrintedIdentity(sandbox.Layout);
        Assert.Empty(Directory.GetFileSystemEntries(sandbox.Out));
        var started = WholeSecond(DateTime.UtcNow);

        var (exit, stdout, stderr) = sandbox.Record();

        var finished = DateTime.UtcNow;
        Assert.True(exit == 0, $"simcore streams record --engine fixture --scenario {Scenario} exited {exit}; stdout: {stdout}; stderr: {stderr}");
        var bytes = File.ReadAllBytes(sandbox.Stream);
        var trailer = VehicleStreamBytes.Trailer(bytes);
        var final = LastExpectedHash(bytes);
        Assert.Equal(
            $"{Scenario}: added; file {Hex(trailer)}; final state {Hex(final)}\n"
                + "streams record: 1 streams, 0 changed, 1 added, 0 removed, 0 unchanged\n",
            stdout);
        Assert.Equal([RegenerationLog, Scenario + ".mmrs"], Names(sandbox.Out));

        var log = File.ReadAllText(sandbox.LogPath);
        var heading = HeadingPattern().Match(log);
        Assert.True(heading.Success, $"the log has no ## <UTC> heading: {log}");
        AssertHeadingWithin(heading.Value, started, finished);
        var command = CommandPattern().Match(log);
        Assert.True(command.Success, $"the log has no '- Command: `simcore streams record …`' line: {log}");
        var expected =
            Preamble + "\n"
            + heading.Value + "\n\n"
            + "- Reason: test\n"
            + command.Value + "\n"
            + $"- Rules revision: {SimCoreVersion.RulesRevision}\n"
            + $"- Vehicle rules revision: {SimCoreVersion.VehicleRulesRevision}\n"
            + $"- Engine: {Describe(identity)}\n\n"
            + TableHeader + "\n"
            + TableRule + "\n"
            + $"| {Scenario} | added: {Hex(trailer)} | added: {Hex(final)} | |\n";
        Assert.Equal(expected, log);
    }

    /// <summary>
    /// FR-017, contracts/vehicles-cli.md ("with the engine's identity and <c>VehicleRulesRevision</c> in each header"):
    /// Given the stream <see cref="AnEntryNamesTheVehicleRulesRevisionAndTheEngine"/> records, When it is decoded with
    /// <c>RecordedStream.Decode</c>, Then its <c>Version</c> is 2, its <c>Engine</c> is the code, release and
    /// fingerprint <c>vehicles identity --engine fixture</c> prints (the fingerprint also read straight from the header
    /// at offset 56), its <c>VehicleRulesRevision</c> is <c>SimCoreVersion.VehicleRulesRevision</c> (1) and its <c>RulesRevision</c> is 015's.
    /// </summary>
    [Fact]
    public void EachHeaderCarriesTheEngineIdentityAndVehicleRulesRevision()
    {
        using var sandbox = Sandbox.Create("streams-record-engine-header");
        var identity = PrintedIdentity(sandbox.Layout);

        var (exit, stdout, stderr) = sandbox.Record();

        Assert.True(exit == 0, $"simcore streams record --engine fixture --scenario {Scenario} exited {exit}; stdout: {stdout}; stderr: {stderr}");
        var bytes = File.ReadAllBytes(sandbox.Stream);
        var stream = RecordedStream.Decode(bytes);
        Assert.Equal((ushort)2, stream.Version);
        Assert.Equal(identity, stream.Engine);
        Assert.Equal(identity.Fingerprint, VehicleStreamBytes.EngineFingerprint(bytes));
        Assert.Equal(SimCoreVersion.VehicleRulesRevision, stream.VehicleRulesRevision);
        Assert.Equal(SimCoreVersion.RulesRevision, stream.RulesRevision);
    }

    /// <summary>
    /// contracts/vehicles-cli.md, "Regenerations with <c>--engine</c>" ("First changed step" is the first step at which
    /// either expected hash, the full hash or the version 1 part hash, differs from the old file's): Given
    /// <c>flat-accel-30hz</c> recorded into an empty output directory, then that file rewritten with the row's expected
    /// hash of <c>steps[k]</c> alone flipped in its lowest bit (k the first, middle or last entry) and its trailer
    /// recomputed, When the same <c>streams record</c> runs again, Then it exits 0, prints <c>flat-accel-30hz: changed;
    /// file &lt;edited trailer&gt; -&gt; &lt;trailer&gt;; final state &lt;old&gt; -&gt; &lt;new&gt;; first changed step
    /// &lt;n&gt;</c> and the total, n being the step number of <c>steps[k]</c> and the final state hashes each file's last
    /// expected full hash; the rewritten file is the first recording byte for byte; and the appended entry holds the
    /// unchanged revisions and identity, with no <c>(was …)</c>, and the row <c>| flat-accel-30hz | &lt;edited
    /// trailer&gt; -&gt; &lt;trailer&gt; | &lt;old&gt; -&gt; &lt;new&gt; | &lt;n&gt; |</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(EditedHashes))]
    public void FirstChangedStepIsTheFirstStepWhereEitherHashDiffers(string hash, string position)
    {
        var label = $"{hash} hash of the {position} step entry";
        using var sandbox = Sandbox.Create($"streams-record-engine-{hash}-{position}");
        var identity = PrintedIdentity(sandbox.Layout);
        var (firstExit, firstStdout, firstStderr) = sandbox.Record();
        Assert.True(firstExit == 0, $"{label}: the first recording exited {firstExit}; stdout: {firstStdout}; stderr: {firstStderr}");
        var recorded = File.ReadAllBytes(sandbox.Stream);
        var count = RecordedStream.Decode(recorded).Steps.Count;
        var k = position switch
        {
            "first" => 0,
            "middle" => count / 2,
            "last" => count - 1,
            _ => throw new ArgumentOutOfRangeException(nameof(position), position, "Unknown row."),
        };
        var old = hash switch
        {
            "v1-part" => VehicleStreamBytes.WithExpectedV1PartHash(recorded, k, VehicleStreamBytes.ExpectedV1PartHash(recorded, k) ^ 1UL),
            "full" => VehicleStreamBytes.WithExpectedHash(recorded, k, VehicleStreamBytes.ExpectedHash(recorded, k) ^ 1UL),
            _ => throw new ArgumentOutOfRangeException(nameof(hash), hash, "Unknown row."),
        };

        // The edit changes that one hash alone.
        if (hash == "v1-part")
        {
            Assert.Equal(VehicleStreamBytes.ExpectedHash(recorded, k), VehicleStreamBytes.ExpectedHash(old, k));
        }
        else
        {
            Assert.Equal(VehicleStreamBytes.ExpectedV1PartHash(recorded, k), VehicleStreamBytes.ExpectedV1PartHash(old, k));
        }

        Assert.Equal(VehicleStreamBytes.EngineFingerprint(recorded), VehicleStreamBytes.EngineFingerprint(old));
        File.WriteAllBytes(sandbox.Stream, old);
        var logBefore = File.ReadAllText(sandbox.LogPath);
        var step = VehicleStreamBytes.StepNumber(recorded, k);
        var oldFinal = LastExpectedHash(old);
        var newFinal = LastExpectedHash(recorded);
        var oldTrailer = VehicleStreamBytes.Trailer(old);
        var newTrailer = VehicleStreamBytes.Trailer(recorded);
        var started = WholeSecond(DateTime.UtcNow);

        var (exit, stdout, stderr) = sandbox.Record();

        var finished = DateTime.UtcNow;
        Assert.True(exit == 0, $"{label}: the second recording exited {exit}; stdout: {stdout}; stderr: {stderr}");
        Assert.True(
            File.ReadAllBytes(sandbox.Stream).AsSpan().SequenceEqual(recorded),
            $"{label}: the second recording of {Scenario} is not the first one's bytes");
        Assert.Equal(
            $"{Scenario}: changed; file {Hex(oldTrailer)} -> {Hex(newTrailer)}; final state {Hex(oldFinal)} -> {Hex(newFinal)}; first changed step {step.ToString(CultureInfo.InvariantCulture)}\n"
                + OneChanged + "\n",
            stdout);
        var entry = AppendedEntry(logBefore, File.ReadAllText(sandbox.LogPath), label);
        AssertEntry(
            entry,
            started,
            finished,
            $"- Engine: {Describe(identity)}",
            $"| {Scenario} | {Hex(oldTrailer)} -> {Hex(newTrailer)} | {Hex(oldFinal)} -> {Hex(newFinal)} | {step.ToString(CultureInfo.InvariantCulture)} |",
            label);
    }

    /// <summary>
    /// contracts/vehicles-cli.md, "Regenerations with <c>--engine</c>" (<c>none</c> "when every expected hash of both
    /// kinds is the same (a change outside the hashes, such as the engine identity or a revision)"; the <c>Engine</c>
    /// line shows the old value as <c>(was &lt;old&gt;)</c>): Given <c>flat-accel-30hz</c> recorded into an empty output
    /// directory, then that file rewritten with only its header's <c>engineFingerprint</c> changed (its lowest bit
    /// flipped) and its trailer recomputed, When the same <c>streams record</c> runs again, Then it exits 0 and prints
    /// <c>flat-accel-30hz: changed; file &lt;edited trailer&gt; -&gt; &lt;trailer&gt;; final state &lt;hash&gt; -&gt;
    /// &lt;hash&gt;; first changed step none</c> and the total; the rewritten file is the first recording byte for byte;
    /// and the appended entry's <c>Engine</c> line is <c>- Engine: fixture fixture-1 &lt;fingerprint&gt; (was fixture
    /// fixture-1 &lt;changed fingerprint&gt;)</c> and its row ends <c>| none |</c>.
    /// </summary>
    [Fact]
    public void AnIdentityChangeAloneHasNoFirstChangedStep()
    {
        using var sandbox = Sandbox.Create("streams-record-engine-identity");
        var identity = PrintedIdentity(sandbox.Layout);
        var (firstExit, firstStdout, firstStderr) = sandbox.Record();
        Assert.True(firstExit == 0, $"the first recording exited {firstExit}; stdout: {firstStdout}; stderr: {firstStderr}");
        var recorded = File.ReadAllBytes(sandbox.Stream);
        Assert.Equal(identity.Fingerprint, VehicleStreamBytes.EngineFingerprint(recorded));
        var changedFingerprint = identity.Fingerprint ^ 1UL;
        var old = VehicleStreamBytes.WithEngineFingerprint(recorded, changedFingerprint);
        File.WriteAllBytes(sandbox.Stream, old);
        var logBefore = File.ReadAllText(sandbox.LogPath);
        var final = LastExpectedHash(recorded);
        Assert.Equal(final, LastExpectedHash(old));
        var oldTrailer = VehicleStreamBytes.Trailer(old);
        var newTrailer = VehicleStreamBytes.Trailer(recorded);
        var started = WholeSecond(DateTime.UtcNow);

        var (exit, stdout, stderr) = sandbox.Record();

        var finished = DateTime.UtcNow;
        Assert.True(exit == 0, $"the second recording exited {exit}; stdout: {stdout}; stderr: {stderr}");
        Assert.True(
            File.ReadAllBytes(sandbox.Stream).AsSpan().SequenceEqual(recorded),
            $"the second recording of {Scenario} is not the first one's bytes");
        Assert.Equal(
            $"{Scenario}: changed; file {Hex(oldTrailer)} -> {Hex(newTrailer)}; final state {Hex(final)} -> {Hex(final)}; first changed step none\n"
                + OneChanged + "\n",
            stdout);
        var changed = identity with { Fingerprint = changedFingerprint };
        var entry = AppendedEntry(logBefore, File.ReadAllText(sandbox.LogPath), "identity change");
        AssertEntry(
            entry,
            started,
            finished,
            $"- Engine: {Describe(identity)} (was {Describe(changed)})",
            $"| {Scenario} | {Hex(oldTrailer)} -> {Hex(newTrailer)} | {Hex(final)} -> {Hex(final)} | none |",
            "identity change");
    }

    /// <summary>
    /// contracts/vehicles-cli.md, "Regenerations with <c>--engine</c>": "<c>streams record</c> refuses, with exit 2 and
    /// nothing written, an <c>--out</c> that resolves to or under <c>simcore/vehicles/streams/</c> of the working
    /// directory without <c>--engine</c>, one that resolves to or under <c>simcore/streams/</c> with <c>--engine</c>, and
    /// one under <c>simcore/vehicles/streams/&lt;other&gt;/</c> for another engine than <c>--engine</c>", the folders
    /// "compared without regard to letter case". Given a working
    /// directory laid out as the repository, When <c>streams record [--engine fixture] --all --reason "test" --out
    /// &lt;row&gt;</c> runs in it, Then it exits 2, prints a <c>streams record: </c> line on stderr naming the folder,
    /// and no file under the working directory is added, changed or removed (so <c>--all</c> removed no stream of the
    /// other catalog or of another engine).
    /// </summary>
    [Theory]
    [MemberData(nameof(RefusedOuts))]
    public void AnOutUnderTheOtherCatalogIsRefused(string output, string? engine)
    {
        using var layout = RepositoryLayout("streams-record-refused-out");
        string[] args = engine is null
            ? ["streams", "record", "--all", "--reason", Reason, "--out", output]
            : ["streams", "record", "--engine", engine, "--all", "--reason", Reason, "--out", output];
        var before = Snapshot(layout.Path);

        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(layout.Path, NoEnvironment, args);

        var label = $"simcore {string.Join(' ', args)} (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 2, $"{label}: exit {exit}, not 2");
        Assert.True(
            stderr.Split('\n').Any(line => line.StartsWith("streams record: ", StringComparison.Ordinal) && line.Contains(output, StringComparison.Ordinal)),
            $"{label}: no 'streams record: ' line on stderr names {output}");
        Assert.Empty(Differences(before, Snapshot(layout.Path)));
    }

    /// <summary>
    /// contracts/vehicles-cli.md, "Regenerations with <c>--engine</c>": "<c>--out</c> and the guarded folders are compared
    /// by their real paths, every symbolic link followed, the working directory's included, so an <c>--out</c> reached
    /// through a link is refused like the folder it resolves to". Given a working directory laid out as the repository
    /// and, in a separate temporary directory outside it, a symbolic link to the row's folder of the layout (absolute, or
    /// relative from a nested folder for <c>relative</c>), When <c>streams record [--engine fixture] --all --reason
    /// "test" --out &lt;link&gt;[/&lt;below&gt;]</c> runs in the layout, Then it exits 2, prints
    /// <c>streams record: --out &lt;that path&gt;: it is in &lt;folder&gt;, …</c> on stderr, the guarded folder the link
    /// resolves into, and no file under the layout is added, changed or removed: <c>--all</c> deleted none of 015's,
    /// another engine's or the vehicle catalog's streams.
    /// </summary>
    [Theory]
    [MemberData(nameof(LinkedOuts))]
    public void AnOutLinkedIntoAGuardedFolderIsRefused(string row, string? engine, string linkTo, string below, string folder)
    {
        using var layout = RepositoryLayout("streams-record-linked-out");
        using var links = TempDirectories.Create("streams-record-links");
        var target = linkTo.Length == 0 ? layout.Path : layout.Combine(linkTo.Split('/'));
        string link;
        if (row == "relative")
        {
            var nest = links.Combine("nest");
            Directory.CreateDirectory(nest);
            link = Path.Combine(nest, "up");
            var relative = Path.GetRelativePath(nest, target);
            Assert.False(Path.IsPathRooted(relative), $"{row}: the link target {relative} is not relative");
            Directory.CreateSymbolicLink(link, relative);
        }
        else
        {
            link = links.Combine("link");
            Directory.CreateSymbolicLink(link, target);
        }

        var output = below.Length == 0 ? link : Path.Combine([link, .. below.Split('/')]);
        string[] args = engine is null
            ? ["streams", "record", "--all", "--reason", Reason, "--out", output]
            : ["streams", "record", "--engine", engine, "--all", "--reason", Reason, "--out", output];
        var before = Snapshot(layout.Path);

        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(layout.Path, NoEnvironment, args);

        var label = $"{row}: simcore {string.Join(' ', args)} (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 2, $"{label}: exit {exit}, not 2");
        Assert.True(
            stderr.Split('\n').Any(line => line.StartsWith($"streams record: --out {output}: it is in {folder}, ", StringComparison.Ordinal)),
            $"{label}: no 'streams record: --out {output}: it is in {folder}, ' line on stderr");
        Assert.Equal(string.Empty, stdout);
        Assert.Empty(Differences(before, Snapshot(layout.Path)));
    }

    /// <summary>
    /// contracts/vehicles-cli.md, Faults, with "<c>--out</c> and the guarded folders compared by their real paths": Given
    /// a working directory laid out as the repository, whose <c>fixture.json</c> commits <c>fault</c> <c>none</c>, and a
    /// symbolic link to it in a separate temporary directory, When <c>streams record --engine fixture --fault weak-brake
    /// --all --reason "test" --out &lt;link&gt;/simcore/vehicles/streams/fixture</c>, an absolute path through the
    /// linked repository root, runs with the row's working directory (the layout, or the link, as a shell that entered
    /// the repository through it), Then it exits 2, prints a <c>streams record: --fault weak-brake: </c> line on stderr
    /// naming <c>simcore/vehicles/streams/fixture</c> and nothing on stdout, and no file under the layout is added,
    /// changed or removed: the committed fixture streams and their <c>REGENERATIONS.md</c> stay byte for byte.
    /// </summary>
    [Theory]
    [MemberData(nameof(ThroughTheLink))]
    public void AModelFaultThroughALinkedRootIsNotRecordedIntoTheCommittedFolder(bool workInTheLink)
    {
        using var layout = RepositoryLayout("streams-record-linked-fault");
        using var links = TempDirectories.Create("streams-record-links");
        var link = links.Combine("repolink");
        Directory.CreateSymbolicLink(link, layout.Path);
        var output = Path.Combine(link, "simcore", "vehicles", "streams", Fixture);
        string[] args = ["streams", "record", "--engine", Fixture, "--fault", "weak-brake", "--all", "--reason", Reason, "--out", output];
        var before = Snapshot(layout.Path);

        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(workInTheLink ? link : layout.Path, NoEnvironment, args);

        var label = $"simcore {string.Join(' ', args)} in {(workInTheLink ? "the link" : "the layout")} (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 2, $"{label}: exit {exit}, not 2");
        Assert.True(
            stderr.Split('\n').Any(line => line.StartsWith("streams record: --fault weak-brake: ", StringComparison.Ordinal)
                && line.Contains("simcore/vehicles/streams/fixture", StringComparison.Ordinal)),
            $"{label}: no 'streams record: --fault weak-brake: ' line on stderr names simcore/vehicles/streams/fixture");
        Assert.Equal(string.Empty, stdout);
        Assert.Empty(Differences(before, Snapshot(layout.Path)));
    }

    /// <summary>
    /// <c>StreamsCommand.RealPath</c>, the real path <c>streams record</c>'s folder guards compare (contracts/vehicles-cli.md,
    /// "Regenerations with <c>--engine</c>": "every symbolic link followed"): Given a temporary directory holding
    /// <c>real/sub/inner/</c>, <c>real/sib/</c> and the links of <see cref="RealPaths"/>, When the row's path under it is
    /// resolved, Then the result is exactly the row's expected path under the directory's own real path, with no trailing
    /// separator, as the file system resolves it.
    /// </summary>
    [Theory]
    [MemberData(nameof(RealPaths))]
    public void RealPathFollowsEachLinkAsTheFileSystemDoes(string row, string path, string expected)
    {
        using var directory = TempDirectories.Create("streams-record-real-path");
        Directory.CreateDirectory(directory.Combine("real", "sub", "inner"));
        Directory.CreateDirectory(directory.Combine("real", "sib"));
        Directory.CreateDirectory(directory.Combine("nest"));
        Directory.CreateSymbolicLink(directory.Combine("abs"), directory.Combine("real"));
        Directory.CreateSymbolicLink(directory.Combine("nest", "up"), Path.Combine("..", "real", "sub"));
        Directory.CreateSymbolicLink(directory.Combine("hop"), Path.Combine("real", "sub", "inner"));
        Directory.CreateSymbolicLink(directory.Combine("real", "sub", "inner", "back"), Path.Combine("..", "..", "sib"));
        Directory.CreateSymbolicLink(directory.Combine("c2"), directory.Combine("real"));
        Directory.CreateSymbolicLink(directory.Combine("c1"), directory.Combine("c2"));
        Directory.CreateSymbolicLink(directory.Combine("dangle"), string.Join(Path.DirectorySeparatorChar, "missing", ".", "more", "..", "end"));
        var root = StreamsCommand.RealPath(directory.Path);
        Assert.True(Directory.Exists(Path.Combine(root, "real", "sub", "inner")), $"{row}: {root} is not the directory's real path");

        var resolved = StreamsCommand.RealPath(directory.Combine(path.Split('/')));

        Assert.Equal(Path.Combine([root, .. expected.Split('/')]), resolved);
    }

    /// <summary>
    /// contracts/vehicles-cli.md, "Regenerations with <c>--engine</c>" ("an <c>--out</c> that cannot be resolved (a link
    /// loop, …) is refused with exit 2 too, before anything is written"): Given two symbolic links that point at each
    /// other, When <c>streams record [--engine fixture] --all --reason "test" --out &lt;first link&gt;/streams</c> runs in
    /// process, Then <c>StreamsCommand.RealPath</c> gives up after 40 links with an <see cref="IOException"/> naming the
    /// path, and the command exits 2 with nothing on stdout and the one stderr line <c>streams record: --out
    /// &lt;path&gt;: it cannot be resolved to a real path (&lt;path&gt;: more than 40 symbolic links to follow)</c>, and
    /// the directory holds the two links alone.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData(Fixture)]
    public void AnOutThatCannotBeResolvedIsRefused(string? engine)
    {
        using var directory = TempDirectories.Create("streams-record-link-loop");
        Directory.CreateSymbolicLink(directory.Combine("a"), directory.Combine("b"));
        Directory.CreateSymbolicLink(directory.Combine("b"), directory.Combine("a"));
        var output = directory.Combine("a", "streams");
        var loop = $"{output}: more than 40 symbolic links to follow";
        Assert.Equal(loop, Assert.Throws<IOException>(() => StreamsCommand.RealPath(output)).Message);
        string[] args = engine is null
            ? ["streams", "record", "--all", "--reason", Reason, "--out", output]
            : ["streams", "record", "--engine", engine, "--all", "--reason", Reason, "--out", output];

        var (exit, stdout, stderr) = SimcoreCli.Run(args);

        Assert.True(exit == 2, $"simcore {string.Join(' ', args)} exited {exit}; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(string.Empty, stdout);
        Assert.Equal($"streams record: --out {output}: it cannot be resolved to a real path ({loop})\n", stderr);
        Assert.Equal(new[] { "a", "b" }, Names(directory.Path));
    }

    /// <summary>
    /// contracts/vehicles-cli.md, Changed 015 commands (<c>--out simcore/vehicles/streams/&lt;engine&gt;</c> by default
    /// with <c>--engine</c>; <c>--content simcore/vehicles/content</c> and <c>--config
    /// simcore/vehicles/config/default.json</c>): Given a fresh process whose working directory is laid out as the
    /// repository, with <c>flat-accel-30hz.mmrs</c> absent from its <c>simcore/vehicles/streams/fixture/</c>, When
    /// <c>streams record --engine fixture --scenario flat-accel-30hz --reason "test"</c> runs with no <c>--out</c>, Then
    /// it exits 0, prints the stream as <c>added</c>, and the only files added or changed under the working directory
    /// are <c>simcore/vehicles/streams/fixture/flat-accel-30hz.mmrs</c> (added) and
    /// <c>simcore/vehicles/streams/fixture/REGENERATIONS.md</c> (added, or changed when the layout already held one).
    /// </summary>
    [Fact]
    public void WithoutOutItWritesOnlyUnderItsEnginesFolder()
    {
        using var layout = RepositoryLayout("streams-record-default-out");
        const string Folder = "simcore/vehicles/streams/fixture";
        var stream = layout.Combine("simcore", "vehicles", "streams", "fixture", Scenario + ".mmrs");
        if (File.Exists(stream))
        {
            File.Delete(stream);
        }

        var logExisted = File.Exists(layout.Combine("simcore", "vehicles", "streams", "fixture", RegenerationLog));
        var before = Snapshot(layout.Path);

        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(
            layout.Path, NoEnvironment, "streams", "record", "--engine", Fixture, "--scenario", Scenario, "--reason", Reason);

        Assert.True(exit == 0, $"simcore streams record --engine fixture --scenario {Scenario} exited {exit}; stdout: {stdout}; stderr: {stderr}");
        Assert.StartsWith($"{Scenario}: added; ", stdout, StringComparison.Ordinal);
        string[] expected =
        [
            $"added {Folder}/{Scenario}.mmrs",
            $"{(logExisted ? "changed" : "added")} {Folder}/{RegenerationLog}",
        ];
        Array.Sort(expected, StringComparer.Ordinal);
        Assert.Equal(expected, Differences(before, Snapshot(layout.Path)));
    }

    /// <summary>
    /// contracts/vehicles-cli.md, Faults ("a <c>--fault</c> that gives the fixture another identity than its pin file's
    /// is refused, with exit 2 and nothing written, when <c>--out</c> resolves to or under the engine's committed folder
    /// <c>simcore/vehicles/streams/&lt;engine&gt;</c>"): Given a working directory laid out as the repository, whose
    /// <c>fixture.json</c> commits <c>fault</c> <c>none</c>, When <c>streams record --engine fixture --fault weak-brake
    /// --all --reason "test"</c> runs with the row's <c>--out</c> (none, so the engine's folder, or a folder under it),
    /// Then it exits 2, prints a <c>streams record: --fault weak-brake: </c> line on stderr naming
    /// <c>simcore/vehicles/streams/fixture</c> and nothing on stdout, and no file under the working directory is added,
    /// changed or removed: the committed fixture streams and their <c>REGENERATIONS.md</c> stay byte for byte.
    /// </summary>
    [Theory]
    [MemberData(nameof(CommittedFolderOuts))]
    public void AModelFaultIsNotRecordedIntoTheCommittedFolder(string output)
    {
        using var layout = RepositoryLayout("streams-record-model-fault");
        string[] args = output == NoOut
            ? ["streams", "record", "--engine", Fixture, "--fault", "weak-brake", "--all", "--reason", Reason]
            : ["streams", "record", "--engine", Fixture, "--fault", "weak-brake", "--all", "--reason", Reason, "--out", output];
        var before = Snapshot(layout.Path);

        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(layout.Path, NoEnvironment, args);

        var label = $"simcore {string.Join(' ', args)} (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 2, $"{label}: exit {exit}, not 2");
        Assert.True(
            stderr.Split('\n').Any(line => line.StartsWith("streams record: --fault weak-brake: ", StringComparison.Ordinal)
                && line.Contains("simcore/vehicles/streams/fixture", StringComparison.Ordinal)),
            $"{label}: no 'streams record: --fault weak-brake: ' line on stderr names simcore/vehicles/streams/fixture");
        Assert.Equal(string.Empty, stdout);
        Assert.Empty(Differences(before, Snapshot(layout.Path)));
    }

    /// <summary>
    /// contracts/vehicles-cli.md, Faults (an identity-preserving fault "keeps the fixture's identity and is inert on the
    /// server"; <c>none</c> is "the fixture's identity and behavior with no fault"): Given a working directory laid out as
    /// the repository with the fixture's committed streams, When <c>streams record --engine fixture --fault &lt;row&gt;
    /// --scenario flat-accel-30hz --reason "test"</c> runs with no <c>--out</c>, into the engine's committed folder, Then
    /// it is not refused: it exits 0, prints <c>flat-accel-30hz: unchanged; …</c> and the total <c>streams record: 1
    /// streams, 0 changed, 0 added, 0 removed, 1 unchanged</c>, and no file under the working directory changes.
    /// </summary>
    [Theory]
    [MemberData(nameof(IdentityKeepingFaults))]
    public void AFaultThatKeepsTheIdentityRecordsIntoTheCommittedFolder(string fault)
    {
        using var layout = RepositoryLayout("streams-record-kept-identity");
        var before = Snapshot(layout.Path);

        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(
            layout.Path, NoEnvironment, "streams", "record", "--engine", Fixture, "--fault", fault, "--scenario", Scenario, "--reason", Reason);

        var label = $"simcore streams record --engine fixture --fault {fault} --scenario {Scenario} (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 0, $"{label}: exit {exit}, not 0");
        Assert.StartsWith($"{Scenario}: unchanged; ", stdout, StringComparison.Ordinal);
        Assert.EndsWith("streams record: 1 streams, 0 changed, 0 added, 0 removed, 1 unchanged\n", stdout, StringComparison.Ordinal);
        Assert.Empty(Differences(before, Snapshot(layout.Path)));
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// Asserts the appended entry's non-blank lines: the UTC heading of the run, <c>- Reason: test</c>, the command,
    /// the rules revision, the vehicle rules revision (neither with a <c>(was …)</c>), <paramref name="engineLine"/>, the
    /// table header and rule, and <paramref name="row"/>.
    /// </summary>
    private static void AssertEntry(string[] entry, DateTime started, DateTime finished, string engineLine, string row, string label)
    {
        Assert.True(entry.Length == 9, $"{label}: the appended entry has {entry.Length} non-blank lines, not 9: {string.Join(" / ", entry)}");
        Assert.Matches(HeadingPattern(), entry[0]);
        AssertHeadingWithin(entry[0], started, finished);
        Assert.Equal("- Reason: test", entry[1]);
        Assert.Matches(CommandPattern(), entry[2]);
        Assert.Equal(
            [
                $"- Rules revision: {SimCoreVersion.RulesRevision}",
                $"- Vehicle rules revision: {SimCoreVersion.VehicleRulesRevision}",
                engineLine,
                TableHeader,
                TableRule,
                row,
            ],
            entry[3..]);
    }

    /// <summary>
    /// The non-blank lines the regeneration log gained: it must still start with <paramref name="before"/>, and the
    /// appended entry must start on a line of its own.
    /// </summary>
    private static string[] AppendedEntry(string before, string after, string label)
    {
        Assert.True(
            after.StartsWith(before, StringComparison.Ordinal),
            $"{label}: the regeneration log no longer starts with its old text ({before.Length} characters)");
        Assert.True(after.Length > before.Length, $"{label}: nothing was appended to the regeneration log");
        var appended = after[before.Length..];
        Assert.True(
            before.Length == 0 || before.EndsWith('\n') || appended.StartsWith('\n'),
            $"{label}: the appended entry does not start on a new line: \"{appended}\"");
        return [.. appended.Split('\n').Where(line => line.Length > 0)];
    }

    /// <summary>Asserts the heading's time lies between the whole second the run started in and the time it finished.</summary>
    private static void AssertHeadingWithin(string heading, DateTime started, DateTime finished)
    {
        var time = DateTime.ParseExact(
            heading[3..],
            "yyyy-MM-dd'T'HH:mm:ss'Z'",
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
        Assert.True(
            time >= started && time <= finished,
            $"the entry heading's time {time:O} is outside the run, {started:O} to {finished:O}");
    }

    private static DateTime WholeSecond(DateTime time) => new(time.Ticks - (time.Ticks % TimeSpan.TicksPerSecond), DateTimeKind.Utc);

    /// <summary>
    /// The identity <c>simcore vehicles identity --engine fixture</c> prints in <paramref name="layout"/>: exactly one
    /// line, <c>fixture &lt;release&gt; &lt;16 lowercase hex digits&gt;</c>, exit 0.
    /// </summary>
    private static EngineIdentity PrintedIdentity(TempDirectory layout)
    {
        var (exit, stdout, stderr) = SimcoreCli.RunInProcessAt(layout.Path, "vehicles", "identity", "--engine", Fixture);
        Assert.True(exit == 0, $"simcore vehicles identity --engine fixture exited {exit}; stdout: {stdout}; stderr: {stderr}");
        var match = IdentityPattern().Match(stdout);
        Assert.True(match.Success, $"simcore vehicles identity --engine fixture printed '{stdout}', not one identity line");
        var fingerprint = ulong.Parse(match.Groups["fingerprint"].Value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        return new EngineIdentity(EngineCode.Fixture, match.Groups["release"].Value, fingerprint);
    }

    /// <summary>An identity as the <c>Engine</c> line writes it: <c>fixture &lt;release&gt; &lt;fingerprint&gt;</c>.</summary>
    private static string Describe(EngineIdentity identity)
    {
        Assert.Equal(EngineCode.Fixture, identity.Engine);
        return $"{Fixture} {identity.Release} {Hex(identity.Fingerprint)}";
    }

    /// <summary>The last step entry's expected full hash, read from the bytes with <see cref="VehicleStreamBytes"/>.</summary>
    private static ulong LastExpectedHash(byte[] stream)
    {
        var steps = RecordedStream.Decode(stream).Steps;
        var last = VehicleStreamBytes.ExpectedHash(stream, steps.Count - 1);
        Assert.Equal(steps[^1].ExpectedHash, last);
        return last;
    }

    private static string Hex(ulong value) => value.ToString("x16", CultureInfo.InvariantCulture);

    /// <summary>The names of the entries of <paramref name="directory"/>, in ordinal order.</summary>
    private static string[] Names(string directory)
    {
        var names = Directory.GetFileSystemEntries(directory).Select(p => Path.GetFileName(p)).ToArray();
        Array.Sort(names, StringComparer.Ordinal);
        return names;
    }

    /// <summary>
    /// contracts/vehicles-cli.md, "Regenerations with <c>--engine</c>" (the entry's command names <c>--fault</c> when it was
    /// given; tasks.md T134, in process with the layout as the repository): Given a directory laid out as the repository and
    /// an empty output directory, When <c>streams record --engine fixture --fault none --scenario flat-accel-30hz</c> records
    /// into it, Then it exits 0, the output holds the stream and the regeneration log, and the log's entry names the command
    /// exactly as <c>- Command: `simcore streams record --engine fixture --fault none --scenario flat-accel-30hz`</c>.
    /// </summary>
    [Fact]
    public void TheEntryOfARecordingWithAFaultNamesTheFault()
    {
        using var sandbox = Sandbox.Create("record-fault-none");

        var (exit, stdout, stderr) = SimcoreCli.RunInProcessAt(
            sandbox.Layout.Path,
            "streams", "record", "--engine", Fixture, "--fault", "none", "--scenario", Scenario, "--reason", Reason, "--out", sandbox.Out,
            "--content", sandbox.Layout.Combine("simcore", "vehicles", "content"),
            "--config", sandbox.Layout.Combine("simcore", "vehicles", "config", "default.json"));

        Assert.True(exit == 0, $"streams record --fault none exited {exit}; stdout: {stdout}; stderr: {stderr}");
        Assert.True(File.Exists(sandbox.Stream), $"streams record --fault none wrote no {sandbox.Stream}");
        Assert.Contains($"- Command: `simcore streams record --engine fixture --fault none --scenario {Scenario}`", File.ReadAllText(sandbox.LogPath).Split('\n'));
    }

    /// <summary>
    /// Rows of <see cref="ARecordingThatCannotRunExitsTwoAndWritesNothing"/>: the case, the options after <c>streams record
    /// --engine fixture --reason test</c> (<c>&lt;layout&gt;</c> standing for the layout and <c>&lt;out&gt;</c> for the
    /// output directory), and the stderr line, exactly, or as the line's start when it ends with <c>…</c>.
    /// </summary>
    public static TheoryData<string, string[], string> RefusedRecordings => new()
    {
        {
            "model-fault-into-the-committed-folder",
            ["--fault", "weak-brake", "--scenario", Scenario, "--out", "<layout>/simcore/vehicles/streams/fixture"],
            "streams record: --fault weak-brake: it gives the fixture engine another identity than its pin file's, so its streams cannot go in simcore/vehicles/streams/fixture, which holds the streams of the pin file's identity; record them into another folder with --out"
        },
        {
            "out-in-015s-catalog",
            ["--scenario", Scenario, "--out", "<layout>/simcore/streams"],
            "streams record: --out <layout>/simcore/streams: it is in simcore/streams, 015's streams' folder, which --engine never records into"
        },
        {
            "out-under-another-engines-folder",
            ["--scenario", Scenario, "--out", "<layout>/simcore/vehicles/streams/bepu/new-folder"],
            "streams record: --out <layout>/simcore/vehicles/streams/bepu/new-folder: it is in simcore/vehicles/streams/bepu, the bepu engine's streams, not the fixture engine's"
        },
        {
            "unknown-scenario",
            ["--scenario", "no-such-scenario", "--out", "<out>"],
            "streams record: --scenario no-such-scenario: there is no such scenario; the known scenarios are " + string.Join(", ", VehicleScenarioCatalog.Names)
        },
        {
            "every-scenario-with-a-config-that-does-not-validate",
            ["--all", "--out", "<out>", "--config", "<out>/config.json"],
            "streams record: the configuration <out>/config.json is invalid"
        },
        {
            "config-without-vehicles",
            ["--scenario", Scenario, "--out", "<out>", "--config", "<layout>/simcore/config/default.json"],
            "streams record: the configuration <layout>/simcore/config/default.json has no vehicles section, which --engine records with"
        },
        {
            "content-missing",
            ["--scenario", Scenario, "--out", "<out>", "--content", "<out>/no-content"],
            "streams record: content <out>/no-content: …"
        },
        {
            "content-without-the-vehicle-world",
            ["--scenario", Scenario, "--out", "<out>", "--content", "<layout>/simcore/content"],
            "streams record: flat-accel-30hz: the collision file <layout>/simcore/content/vehicle-world.mmcd does not exist"
        },
    };

    /// <summary>
    /// contracts/vehicles-cli.md, "Regenerations with <c>--engine</c>" (a refused input is exit 2 with nothing written;
    /// tasks.md T134, run in process with the layout as the repository): Given a directory laid out as the repository and an
    /// empty output directory, When <c>streams record --engine fixture</c> runs with the row's options, a model fault into
    /// the committed folder, an <c>--out</c> in 015's catalog or under another engine's folder (in a folder that does not
    /// exist yet, which the guard resolves as the file system would create it), a scenario the catalog does not have, <c>--all</c> with a
    /// configuration that does not validate (an empty JSON object), 015's configuration (no <c>vehicles</c> section), a
    /// content folder that does not exist, and 015's content (no vehicle world), Then it exits 2, prints nothing on stdout,
    /// prints the row's line on stderr, and no file under the layout or the output directory is added or changed.
    /// </summary>
    [Theory]
    [MemberData(nameof(RefusedRecordings))]
    public void ARecordingThatCannotRunExitsTwoAndWritesNothing(string caseName, string[] options, string line)
    {
        using var layout = RepositoryLayout("record-refused-" + caseName);
        using var output = TempDirectories.Create("record-refused-out");
        File.WriteAllText(output.Combine("config.json"), "{}\n");
        string Resolve(string text) => text.Replace("<layout>", layout.Path, StringComparison.Ordinal).Replace("<out>", output.Path, StringComparison.Ordinal);
        var layoutBefore = Snapshot(layout.Path);
        var outputBefore = Snapshot(output.Path);
        string[] args = ["streams", "record", "--engine", Fixture, "--reason", Reason, .. options.Select(Resolve)];

        var (exit, stdout, stderr) = SimcoreCli.RunInProcessAt(layout.Path, args);

        var label = $"{caseName}: simcore {string.Join(' ', args)} (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == 2, $"{label}: exit {exit}, not 2");
        Assert.Equal(string.Empty, stdout);
        var expected = Resolve(line);
        if (expected.EndsWith('…'))
        {
            Assert.Contains(stderr.Split('\n'), l => l.StartsWith(expected[..^1], StringComparison.Ordinal));
        }
        else
        {
            Assert.Contains(expected, stderr.Split('\n'));
        }

        Assert.Equal(layoutBefore, Snapshot(layout.Path));
        Assert.Equal(outputBefore, Snapshot(output.Path));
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

    /// <summary>A regeneration entry's heading: the run's UTC time to the second.</summary>
    [GeneratedRegex(@"^## \d{4}-\d\d-\d\dT\d\d:\d\d:\d\dZ$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex HeadingPattern();

    /// <summary>A regeneration entry's command line, 015's <c>- Command: `simcore streams record …`</c>.</summary>
    [GeneratedRegex(@"^- Command: `simcore streams record [^`\n]+`$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex CommandPattern();

    /// <summary>The fixture's identity line: <c>fixture &lt;release&gt; &lt;16 lowercase hex digits&gt;</c>.</summary>
    [GeneratedRegex(@"\Afixture (?<release>[!-~]{1,32}) (?<fingerprint>[0-9a-f]{16})\n\z", RegexOptions.CultureInvariant)]
    private static partial Regex IdentityPattern();

    /// <summary>A file's length, content hash and last-write time.</summary>
    private readonly record struct FileState(long Length, UInt128 Hash, DateTime LastWriteUtc);

    /// <summary>
    /// A working directory laid out as the repository and a separate, empty output directory, the folder every
    /// recording test passes as <c>--out</c>, with the layout's content and configuration as <c>--content</c> and
    /// <c>--config</c>.
    /// </summary>
    private sealed class Sandbox : IDisposable
    {
        private readonly TempDirectory _output;

        private Sandbox(TempDirectory layout, TempDirectory output)
        {
            Layout = layout;
            _output = output;
        }

        /// <summary>The working directory, laid out as the repository.</summary>
        public TempDirectory Layout { get; }

        /// <summary>The <c>--out</c> directory.</summary>
        public string Out => _output.Path;

        /// <summary>The recorded stream: <c>&lt;out&gt;/flat-accel-30hz.mmrs</c>.</summary>
        public string Stream => _output.Combine(Scenario + ".mmrs");

        /// <summary>The regeneration log: <c>&lt;out&gt;/REGENERATIONS.md</c>.</summary>
        public string LogPath => _output.Combine(RegenerationLog);

        public static Sandbox Create(string prefix)
        {
            var layout = RepositoryLayout(prefix);
            try
            {
                return new Sandbox(layout, TempDirectories.Create(prefix + "-out"));
            }
            catch
            {
                layout.Dispose();
                throw;
            }
        }

        /// <summary>
        /// <c>streams record --engine fixture --scenario flat-accel-30hz --reason "test" --out &lt;out&gt; --content
        /// &lt;layout&gt;/simcore/vehicles/content --config &lt;layout&gt;/simcore/vehicles/config/default.json</c>, in process
        /// with the layout as the repository.
        /// </summary>
        public (int Exit, string Stdout, string Stderr) Record() =>
            SimcoreCli.RunInProcessAt(
                Layout.Path,
                "streams",
                "record",
                "--engine",
                Fixture,
                "--scenario",
                Scenario,
                "--reason",
                Reason,
                "--out",
                Out,
                "--content",
                Layout.Combine("simcore", "vehicles", "content"),
                "--config",
                Layout.Combine("simcore", "vehicles", "config", "default.json"));

        public void Dispose()
        {
            _output.Dispose();
            Layout.Dispose();
        }
    }
}
