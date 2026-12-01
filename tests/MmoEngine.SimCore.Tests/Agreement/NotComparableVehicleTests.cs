using System.Buffers.Binary;
using System.Globalization;
using System.Text.Json.Nodes;
using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Tests.Agreement;

/// <summary>
/// NotComparable outcomes for vehicle streams and vehicle work directories (specs/016-vehicle-physics-selection/spec.md
/// US2 scenario 7, FR-014; tasks.md T082): "Given a vehicle stream recorded with another engine, another engine
/// version or build setting, or another vehicle rules revision, or a stream in a format version this build does not
/// support, When the suite loads it, Then it reports NotComparable, naming both values, and never Diverged.
/// <c>simcore agreement compare</c> and <c>simcore streams verify</c> exit 2, as in 015." A version 2 stream opened
/// with no engine at all is the other case: a missing input, Refused with <c>EngineMissing</c>, never NotComparable
/// (contracts/vehicle-formats.md#opening-a-version-2-stream-to-run, open check 4).
/// </summary>
/// <remarks>
/// <para>
/// The edited streams are copies of the fixture's committed <c>simcore/vehicles/streams/fixture/flat-accel-30hz.mmrs</c>,
/// read read-only through <see cref="RepoPaths"/> and changed at the version 2 header's offsets
/// (contracts/vehicle-formats.md#header-116-bytes): <c>version</c> at 4, <c>vehicleRulesRevision</c> at 12,
/// <c>engine</c> at 22, <c>release</c> at 24 and <c>engineFingerprint</c> at 56, each with the XxHash64 trailer
/// rewritten (<see cref="StreamBytes.WithBytes"/>, which only writes bytes and recomputes the trailer). Each copy
/// also expects <c>0123456789abcdef</c> at step 12, not the committed hash, so it would diverge if it were run:
/// a NotComparable outcome is then the only thing that keeps it from being reported as a divergence.
/// </para>
/// <para>
/// The <c>--engine</c> commands (<c>streams verify --engine</c>, <c>agreement prepare --engine</c>,
/// <c>agreement compare</c> on a version 2 work directory, <c>vehicles identity</c>) read the engine's pin file and
/// identity inputs from the repository in their working directory (plan.md, the T044 decision), so they run in
/// child processes through <see cref="SimcoreCli.RunInFreshProcess(string[])"/>, whose working directory is
/// <see cref="RepoPaths.Root"/>; they only read it. Every path they are given is absolute: the committed
/// <c>simcore/vehicles/</c> folders, or a <see cref="TempDirectories"/> directory. The fixture's identity the
/// expected lines name as "this build" is the one line <c>simcore vehicles identity --engine fixture</c> prints
/// (<c>fixture fixture-1 &lt;fingerprint&gt;</c>), read once per test run.
/// </para>
/// <para>
/// The work directories are copies of one version 2 work directory that <see cref="NotComparableVehicleWork"/>
/// prepares once for the class with <c>agreement prepare --engine fixture --seeds 1</c> on the committed vehicle
/// streams, content and configuration, then fills with a folder for each of the eight required builds of the
/// default modes (contracts/vehicles-cli.md#build-names), each a copy of the files of <c>server/</c>, except that
/// <c>node-interp</c>'s <c>flat-accel-30hz.records</c> is <c>StreamRunner.Run</c> of the work directory's
/// <c>flat-accel-30hz</c> on the fixture with <c>perturbStep</c> 15. So a <c>compare</c> that compared these
/// folders would report <c>node-interp</c> Diverged at step 15, and the NotComparable line is what stops it. Each
/// test edits its own <see cref="TempDirectories.CopyOf"/> copy, so the tests are parallel-safe and rerun-safe and
/// nothing is written under <c>simcore/</c>.
/// </para>
/// <para>
/// <c>agreement compare</c> on a version 2 work directory whose <c>streams/&lt;stream&gt;.mmrs</c> is of another
/// format version, vehicle rules revision or engine identity than the work directory's (its manifest's
/// <c>vehicleRulesRevision</c> and <c>engine</c>, which are the core's and this build's) reports it as
/// <c>streams verify</c> and <c>agreement prepare</c> do (<c>StreamsCommand.IsNotComparable</c>): the line
/// <c>NOT COMPARABLE stream &lt;name&gt;: &lt;detail&gt;</c>, the open check's detail naming both values, then
/// <c>agreement: not comparable</c>, exit 2, with no build line and no <c>report/</c>, as 015's NotComparable work
/// directory gives. This settles the "agreement compare exit 2" of the first theory's rows (tasks.md T082), which
/// contracts/vehicles-cli.md's <c>agreement compare</c> row does not spell out for a work stream; T091 implements
/// it and records it in that contract. A version 1 stream there is of a version this build supports, so no open check
/// gives a detail: compare names the manifest's <c>formats.recordedStream</c> as the other value
/// (<see cref="AVersion1StreamInAVersion2WorkDirectoryIsNotComparable"/>).
/// </para>
/// <para>
/// Stdout is split on <c>\n</c>; one trailing line break ends the last line rather than starting another.
/// </para>
/// </remarks>
public sealed class NotComparableVehicleTests(NotComparableVehicleWork vehicleWork) : IClassFixture<NotComparableVehicleWork>
{
    /// <summary>The fixture engine's name, as <c>--engine</c> takes it.</summary>
    internal const string Fixture = "fixture";

    /// <summary>The fixture's pinned release (<c>simcore/vehicles/engines/fixture.json</c>).</summary>
    internal const string FixtureRelease = "fixture-1";

    /// <summary>The stream every test edits: the perturbation's and the refusals' base stream.</summary>
    internal const string FlatAccel30 = "flat-accel-30hz";

    internal const string StreamExtension = ".mmrs";

    internal const string RecordsExtension = ".records";

    /// <summary>The step the perturbed build's records change at, by one ulp of <c>vehicles[0].position.x</c>.</summary>
    internal const int PerturbedStep = 15;

    /// <summary>The build whose <c>flat-accel-30hz</c> records are perturbed.</summary>
    internal const string PerturbedBuild = "node-interp";

    /// <summary>The version 2 header's <c>u16 version</c> offset.</summary>
    private const int VersionOffset = 4;

    /// <summary>The version 2 header's <c>u32 vehicleRulesRevision</c> offset.</summary>
    private const int VehicleRulesRevisionOffset = 12;

    /// <summary>The version 2 header's <c>u8 engine</c> offset, where the engine identity starts.</summary>
    private const int EngineOffset = 22;

    /// <summary>The version 2 header's <c>u8 releaseLength</c> offset.</summary>
    private const int ReleaseLengthOffset = 23;

    /// <summary>The version 2 header's 32-byte <c>release</c> offset.</summary>
    private const int ReleaseOffset = 24;

    /// <summary>The version 2 header's <c>u64 engineFingerprint</c> offset.</summary>
    private const int EngineFingerprintOffset = 56;

    /// <summary>The version 2 header's <c>u32 stepCount</c> offset.</summary>
    private const int StepCountOffset = 64;

    /// <summary>The version 2 header's <c>u32 configLength</c> offset.</summary>
    private const int ConfigLengthOffset = 92;

    /// <summary>The version 2 header's <c>u32 vehicleConfigLength</c> offset.</summary>
    private const int VehicleConfigLengthOffset = 96;

    /// <summary>The version 2 header's <c>u32 initialStateLength</c> offset.</summary>
    private const int InitialStateLengthOffset = 100;

    /// <summary>A step entry's <c>u32 step</c> and <c>u8 commandCount</c>.</summary>
    private const int EntryHeadLength = 5;

    /// <summary>The offset of a step entry's <c>u8 commandCount</c> in the entry.</summary>
    private const int EntryCommandCountOffset = 4;

    /// <summary>A character command: its <c>u8 characterIndex</c> and its 17-byte input command.</summary>
    private const int CharacterCommandLength = 18;

    /// <summary>A step entry's <c>u16 vehicleCommandCount</c>.</summary>
    private const int VehicleCommandCountLength = 2;

    /// <summary>A vehicle command: its <c>u16 vehicleIndex</c> and its 17-byte input command.</summary>
    private const int VehicleCommandLength = 19;

    /// <summary>A step entry's <c>u64 expectedHash</c> and <c>u64 expectedV1PartHash</c> are 8 bytes each.</summary>
    private const int HashLength = 8;

    /// <summary>The stream format version the <c>version-3</c> copy carries: one past the newest supported (FR-016).</summary>
    private const ushort UnsupportedStreamVersion = 3;

    /// <summary>The vehicle rules revision the <c>vehicle-rules-revision</c> copies carry: one past the core's.</summary>
    private const uint OtherVehicleRulesRevision = SimCoreVersion.VehicleRulesRevision + 1;

    /// <summary>The release the <c>engine-release</c> copy carries: <c>fixture-1</c> with its last character changed.</summary>
    private const string OtherRelease = "fixture-2";

    /// <summary>The expected hash the stream copies carry at step 12, so that each would diverge if it were run.</summary>
    private const ulong WrongHash = 0x0123456789abcdefUL;

    /// <summary>The index of the step whose expected hash is altered: step 12.</summary>
    private const int DivergentIndex = 11;

    private const string ManifestFile = "manifest.json";

    private const string NotComparableOutcome = "agreement: not comparable";

    /// <summary>The fixture's identity as <c>simcore vehicles identity --engine fixture</c> prints it, read once.</summary>
    private static readonly Lazy<string> PrintedIdentity = new(ReadPrintedIdentity);

    /// <summary>
    /// The stream rows: the engine code (<c>engine-code</c>, 255 Fixture to 1 Bepu), the pinned release
    /// (<c>engine-release</c>, <c>fixture-1</c> to <c>fixture-2</c>), the build-settings fingerprint
    /// (<c>engine-fingerprint</c>, its lowest bit flipped), the vehicle rules revision (<c>vehicle-rules-revision</c>,
    /// 1 to 2) and the format version (<c>version-3</c>).
    /// </summary>
    public static TheoryData<string> StreamCases => ["engine-code", "engine-release", "engine-fingerprint", "vehicle-rules-revision", "version-3"];

    /// <summary>The work directory rows: the manifest's <c>vehicleRulesRevision</c>, or its <c>engine.fingerprint</c>.</summary>
    public static TheoryData<string> WorkCases => ["vehicle-rules-revision", "engine-fingerprint"];

    /// <summary>
    /// US2 scenario 7 and FR-014: Given a copy of the fixture's committed <c>flat-accel-30hz</c> that expects
    /// <c>0123456789abcdef</c> at step 12, so that it would diverge if it were run, recorded with another engine
    /// (<c>engine-code</c>: the <c>u8</c> at offset 22 set to 1, Bepu), another engine version (<c>engine-release</c>:
    /// the release <c>fixture-2</c>), another build setting (<c>engine-fingerprint</c>: the <c>u64</c> at offset 56
    /// with its lowest bit flipped) or another vehicle rules revision (<c>vehicle-rules-revision</c>: the <c>u32</c> at
    /// offset 12 set to 2), each with its trailer rewritten, or written as format version 3 (<c>version-3</c>: the
    /// <c>u16</c> at offset 4 set to 3), When the suite loads it, Then it reports NotComparable naming both values,
    /// never Diverged: (1) <c>simcore streams verify --engine fixture --dir &lt;a temp directory holding only the copy&gt;
    /// --content simcore/vehicles/content</c> exits 2 and prints exactly
    /// <c>NOT COMPARABLE stream flat-accel-30hz: &lt;detail&gt;</c> and
    /// <c>streams verify: 1 streams, 0 match, 0 diverged, 1 not comparable, 0 refused</c>; and (2) with the copy in
    /// place of <c>streams/flat-accel-30hz.mmrs</c> in a version 2 work directory whose <c>node-interp</c> build
    /// diverges on it at step 15 and whose other required builds equal the server, <c>simcore agreement compare</c>
    /// exits 2, prints exactly the same <c>NOT COMPARABLE stream flat-accel-30hz: &lt;detail&gt;</c> line, then
    /// <c>agreement: not comparable</c>, no <c>DIVERGED</c> line, and writes no <c>report/</c>. The details are
    /// <c>engine bepu fixture-1 &lt;fingerprint&gt; in the stream; this build is fixture fixture-1 &lt;fingerprint&gt;</c>,
    /// <c>engine fixture fixture-2 &lt;fingerprint&gt; in the stream; this build is fixture fixture-1 &lt;fingerprint&gt;</c>,
    /// <c>engine fixture fixture-1 &lt;a&gt; in the stream; this build is fixture fixture-1 &lt;b&gt;</c>,
    /// <c>vehicle rules revision 2 in the stream; this core implements vehicle rules revision 1</c> and
    /// <c>unsupported version 3; this reader supports versions 1 and 2</c>, "this build" being the identity
    /// <c>vehicles identity --engine fixture</c> prints.
    /// </summary>
    [Theory]
    [MemberData(nameof(StreamCases))]
    public void AnotherIdentityRevisionOrVersionIsNotComparableNeverDiverged(string caseName)
    {
        var identity = PrintedIdentity.Value;
        var committed = CommittedFlatAccel30();
        var decoded = RecordedStream.Decode(committed);
        var fingerprint = decoded.Engine.Fingerprint;
        Assert.True(
            decoded.Version == RecordedStream.FormatVersion
                && decoded.VehicleRulesRevision == SimCoreVersion.VehicleRulesRevision
                && decoded.Engine.Engine == EngineCode.Fixture
                && string.Equals(identity, Identity(Fixture, decoded.Engine.Release, fingerprint), StringComparison.Ordinal),
            $"simcore/vehicles/streams/fixture/{FlatAccel30}.mmrs should be a version 2 stream of vehicle rules revision " +
            $"{SimCoreVersion.VehicleRulesRevision} recorded with this build's identity {identity}; it is version {decoded.Version}, " +
            $"vehicle rules revision {decoded.VehicleRulesRevision}, engine {decoded.Engine.Engine} {decoded.Engine.Release} {fingerprint:x16}");
        Assert.True(
            committed[EngineOffset] == (byte)EngineCode.Fixture
                && committed[ReleaseLengthOffset] == FixtureRelease.Length
                && committed.AsSpan(ReleaseOffset, FixtureRelease.Length).SequenceEqual("fixture-1"u8)
                && BinaryPrimitives.ReadUInt64LittleEndian(committed.AsSpan(EngineFingerprintOffset)) == fingerprint
                && BinaryPrimitives.ReadUInt32LittleEndian(committed.AsSpan(VehicleRulesRevisionOffset)) == SimCoreVersion.VehicleRulesRevision
                && BinaryPrimitives.ReadUInt16LittleEndian(committed.AsSpan(VersionOffset)) == RecordedStream.FormatVersion,
            $"the header of simcore/vehicles/streams/fixture/{FlatAccel30}.mmrs is not at the offsets contracts/vehicle-formats.md#header-116-bytes gives");

        var hashOffset = ExpectedHashOffset(committed, DivergentIndex);
        var committedHash = decoded.Steps[DivergentIndex].ExpectedHash;
        Assert.True(
            BinaryPrimitives.ReadUInt64LittleEndian(committed.AsSpan(hashOffset)) == committedHash,
            $"offset {hashOffset} of {FlatAccel30}.mmrs should be steps[{DivergentIndex}].expectedHash ({committedHash:x16})");
        Assert.True(
            committedHash != WrongHash,
            $"simcore/vehicles/streams/fixture/{FlatAccel30}.mmrs already expects {WrongHash:x16} at step 12, so the copy would not diverge");
        var diverging = StreamBytes.WithBytes(committed, hashOffset, UInt64Bytes(WrongHash));
        var (modified, detail) = Mutated(caseName, diverging, fingerprint, identity);
        var expectedLine = $"NOT COMPARABLE stream {FlatAccel30}: {detail}";

        // (1) simcore streams verify --engine fixture.
        using (var directory = TempDirectories.Create($"not-comparable-vehicle-{caseName}"))
        {
            File.WriteAllBytes(directory.Combine(FlatAccel30 + StreamExtension), modified);

            var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(
                "streams", "verify", "--engine", Fixture, "--dir", directory.Path, "--content", VehicleContent);

            var label = $"{caseName}: simcore streams verify --engine {Fixture}";
            Assert.True(exit == 2, $"{label} exited {exit}, expected 2; stdout: {stdout}; stderr: {stderr}");
            var lines = Lines(stdout);
            Assert.DoesNotContain(lines, line => line.StartsWith("DIVERGED", StringComparison.Ordinal));
            Assert.DoesNotContain(lines, line => line.StartsWith("REFUSED", StringComparison.Ordinal));
            Assert.Equal([expectedLine, "streams verify: 1 streams, 0 match, 0 diverged, 1 not comparable, 0 refused"], lines);
        }

        // (2) simcore agreement compare on a version 2 work directory holding the copy.
        using var work = vehicleWork.Copy($"not-comparable-vehicle-compare-{caseName}");
        var workStream = work.Combine("streams", FlatAccel30 + StreamExtension);
        Assert.True(File.Exists(workStream), $"the prepared work directory has no streams/{FlatAccel30}{StreamExtension} to replace");
        File.WriteAllBytes(workStream, modified);

        var (compareExit, compareStdout, compareStderr) = SimcoreCli.RunInFreshProcess("agreement", "compare", "--work", work.Path);

        var compareLabel = $"{caseName}: simcore agreement compare";
        Assert.True(compareExit == 2, $"{compareLabel} exited {compareExit}, expected 2; stdout: {compareStdout}; stderr: {compareStderr}");
        var compareLines = Lines(compareStdout);
        Assert.DoesNotContain(compareLines, line => line.StartsWith("DIVERGED", StringComparison.Ordinal));
        Assert.Equal([expectedLine, NotComparableOutcome], compareLines);
        var report = work.Combine("report");
        Assert.False(Directory.Exists(report), $"{compareLabel} wrote {report} for a work directory whose stream is not comparable");
    }

    /// <summary>
    /// contracts/vehicles-cli.md#changed-015-commands (<c>agreement compare</c>: a <c>streams[]</c> file "of another format
    /// version … than the work directory's" is NotComparable): Given a version 2 work directory prepared with
    /// <c>agreement prepare --engine fixture</c>, whose <c>node-interp</c> build diverges on <c>flat-accel-30hz</c> at step 15,
    /// with 015's committed version 1 stream <c>simcore/streams/flat-run-30hz.mmrs</c> in place of its
    /// <c>streams/flat-accel-30hz.mmrs</c> (a format version this build supports, but not the manifest's
    /// <c>formats.recordedStream</c> 2), When <c>simcore agreement compare</c> runs, Then it exits 2 and prints exactly
    /// <c>NOT COMPARABLE stream flat-accel-30hz: recorded stream format version 1 in the stream; the work directory's
    /// manifest names version 2</c> and <c>agreement: not comparable</c>, with no <c>DIVERGED</c> or <c>cannot run</c>
    /// line, and writes no <c>report/</c>.
    /// </summary>
    [Fact]
    public void AVersion1StreamInAVersion2WorkDirectoryIsNotComparable()
    {
        var version1 = RepoPaths.ReadAllBytes("simcore", "streams", "flat-run-30hz" + StreamExtension);
        Assert.True(
            RecordedStream.Decode(version1).Version == RecordedStream.FormatVersionV1,
            "simcore/streams/flat-run-30hz.mmrs should be 015's version 1 stream");
        using var work = vehicleWork.Copy("not-comparable-vehicle-version-1-stream");
        var workStream = work.Combine("streams", FlatAccel30 + StreamExtension);
        Assert.True(File.Exists(workStream), $"the prepared work directory has no streams/{FlatAccel30}{StreamExtension} to replace");
        File.WriteAllBytes(workStream, version1);

        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess("agreement", "compare", "--work", work.Path);

        Assert.True(exit == 2, $"simcore agreement compare exited {exit}, expected 2; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(
            [
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"NOT COMPARABLE stream {FlatAccel30}: recorded stream format version {RecordedStream.FormatVersionV1} in the stream; the work directory's manifest names version {RecordedStream.FormatVersion}"),
                NotComparableOutcome,
            ],
            Lines(stdout));
        var report = work.Combine("report");
        Assert.False(Directory.Exists(report), $"simcore agreement compare wrote {report} for a work directory whose stream is not comparable");
    }

    /// <summary>
    /// contracts/vehicle-formats.md#opening-a-version-2-stream-to-run (open check 4) and plan.md's
    /// pre-implementation decision on <c>EngineMissing</c>: Given a temporary copy of the fixture's committed
    /// streams folder <c>simcore/vehicles/streams/fixture/</c>, When 015's <c>simcore streams verify</c> runs on it
    /// without <c>--engine</c> (<c>--dir</c> the copy, <c>--content</c> 015's <c>simcore/content</c>), Then it exits 2
    /// and prints, for each stream in ordinal name order, exactly
    /// <c>REFUSED stream &lt;name&gt;: stream engine at offset 22: engine fixture fixture-1 &lt;fingerprint&gt; in the stream; no engine was supplied</c>
    /// (the stream's own fingerprint), then <c>streams verify: &lt;n&gt; streams, 0 match, 0 diverged, 0 not comparable, &lt;n&gt; refused</c>,
    /// and no <c>NOT COMPARABLE</c> line: a missing engine is a missing input, Refused, not NotComparable. And When
    /// <c>StreamRunner.Run</c> opens the committed <c>flat-accel-30hz</c> with a null engine factory, over the vehicle
    /// world's collision file or over no collision world at all, Then it throws <see cref="CoreFormatException"/>
    /// with format <c>stream</c>, code <see cref="FormatErrorCode.EngineMissing"/>, offset 22, field <c>engine</c> and
    /// that detail, before any step and before the collision world is looked up.
    /// </summary>
    [Fact]
    public void AVehicleStreamOpenedWithoutAnEngineIsRefusedNotNotComparable()
    {
        using var copy = TempDirectories.CopyOf(RepoPaths.Combine("simcore", "vehicles", "streams", Fixture), "vehicle-streams-without-engine");
        var paths = Directory.GetFiles(copy.Path, "*" + StreamExtension)
            .Where(path => path.EndsWith(StreamExtension, StringComparison.Ordinal))
            .ToArray();
        Array.Sort(paths, StringComparer.Ordinal);
        Assert.True(paths.Length > 0, $"the copy of simcore/vehicles/streams/{Fixture} holds no {StreamExtension} file");
        var refusedLines = new List<string>();
        foreach (var path in paths)
        {
            var name = Path.GetFileNameWithoutExtension(path);
            var engine = RecordedStream.Decode(File.ReadAllBytes(path)).Engine;
            Assert.True(
                engine.Engine == EngineCode.Fixture && string.Equals(engine.Release, FixtureRelease, StringComparison.Ordinal),
                $"{name} should be recorded with the {Fixture} engine, release {FixtureRelease}; it names {engine.Engine} {engine.Release}");
            refusedLines.Add($"REFUSED stream {name}: stream engine at offset {EngineOffset}: {EngineMissingDetail(engine.Fingerprint)}");
        }

        var (exit, stdout, stderr) = SimcoreCli.Run(
            "streams", "verify", "--dir", copy.Path, "--content", RepoPaths.Combine("simcore", "content"));

        Assert.True(exit == 2, $"simcore streams verify without --engine exited {exit}, expected 2; stdout: {stdout}; stderr: {stderr}");
        var lines = Lines(stdout);
        Assert.DoesNotContain(lines, line => line.StartsWith("NOT COMPARABLE", StringComparison.Ordinal));
        Assert.Equal(
            [
                .. refusedLines,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"streams verify: {paths.Length} streams, 0 match, 0 diverged, 0 not comparable, {paths.Length} refused"),
            ],
            lines);

        var stream = CommittedFlatAccel30();
        var detail = EngineMissingDetail(RecordedStream.Decode(stream).Engine.Fingerprint);
        var collision = RepoPaths.ReadAllBytes("simcore", "vehicles", "content", "vehicle-world.mmcd");

        var overFile = Assert.Throws<CoreFormatException>(() => StreamRunner.Run(stream, collision, engines: null));
        AssertEngineMissing(overFile, detail, "StreamRunner.Run over the vehicle world's collision file");

        var overNoWorld = Assert.Throws<CoreFormatException>(() => StreamRunner.Run(stream, Array.Empty<CollisionWorld>(), engines: null));
        AssertEngineMissing(overNoWorld, detail, "StreamRunner.Run over no collision world");
    }

    /// <summary>
    /// US2 scenario 7 and contracts/vehicles-cli.md#manifest-version-2: Given a version 2 work directory prepared
    /// with <c>agreement prepare --engine fixture</c>, whose <c>node-interp</c> build diverges on
    /// <c>flat-accel-30hz</c> at step 15 and whose other required builds equal the server, and whose
    /// <c>manifest.json</c> has (<c>vehicle-rules-revision</c>) <c>vehicleRulesRevision</c> 2 or
    /// (<c>engine-fingerprint</c>) an <c>engine.fingerprint</c> with its lowest bit flipped, When
    /// <c>simcore agreement compare</c> runs, Then it exits 2, stdout is exactly one line,
    /// <c>NOT COMPARABLE work &lt;work&gt;: vehicle rules revision 2 in the work directory; this core implements vehicle rules revision 1</c>
    /// or <c>NOT COMPARABLE work &lt;work&gt;: engine fixture fixture-1 &lt;changed&gt; in the work directory; this build is fixture fixture-1 &lt;fingerprint&gt;</c>
    /// (the second identity the one <c>vehicles identity --engine fixture</c> prints), then
    /// <c>agreement: not comparable</c>, with no <c>DIVERGED</c> line, and no <c>report/</c> is written: the work
    /// directory is refused instead of reporting the divergence it holds.
    /// </summary>
    [Theory]
    [MemberData(nameof(WorkCases))]
    public void AWorkDirectoryOfAnotherVehicleRulesRevisionOrEngineIsNotComparable(string caseName)
    {
        var identity = PrintedIdentity.Value;
        using var work = vehicleWork.Copy($"not-comparable-vehicle-manifest-{caseName}");
        var manifestPath = work.Combine(ManifestFile);
        var manifest = ReadJson(manifestPath);
        Assert.True(
            Member(manifest, "formatVersion", ManifestFile).GetValue<long>() == 2,
            $"agreement prepare --engine {Fixture} should write manifest formatVersion 2: {manifest.ToJsonString()}");
        Assert.True(
            Member(manifest, "vehicleRulesRevision", ManifestFile).GetValue<long>() == SimCoreVersion.VehicleRulesRevision,
            $"the prepared manifest should name vehicle rules revision {SimCoreVersion.VehicleRulesRevision}: {manifest.ToJsonString()}");
        var engine = Member(manifest, "engine", ManifestFile).AsObject();
        var recordedIdentity = Identity(
            Member(engine, "engine", "manifest engine").GetValue<string>(),
            Member(engine, "release", "manifest engine").GetValue<string>(),
            Member(engine, "fingerprint", "manifest engine").GetValue<string>());
        Assert.True(
            string.Equals(recordedIdentity, identity, StringComparison.Ordinal),
            $"the prepared manifest's engine is {recordedIdentity}, not the identity vehicles identity --engine {Fixture} prints, {identity}");

        string expectedLine;
        switch (caseName)
        {
            case "vehicle-rules-revision":
                manifest["vehicleRulesRevision"] = OtherVehicleRulesRevision;
                expectedLine = string.Create(
                    CultureInfo.InvariantCulture,
                    $"NOT COMPARABLE work {work.Path}: vehicle rules revision {OtherVehicleRulesRevision} in the work directory; this core implements vehicle rules revision {SimCoreVersion.VehicleRulesRevision}");
                break;
            case "engine-fingerprint":
                var fingerprint = ulong.Parse(Member(engine, "fingerprint", "manifest engine").GetValue<string>(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
                var changed = (fingerprint ^ 1UL).ToString("x16", CultureInfo.InvariantCulture);
                engine["fingerprint"] = changed;
                expectedLine = $"NOT COMPARABLE work {work.Path}: engine {Identity(Fixture, FixtureRelease, changed)} in the work directory; this build is {identity}";
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown row.");
        }

        File.WriteAllText(manifestPath, manifest.ToJsonString());

        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess("agreement", "compare", "--work", work.Path);

        var label = $"{caseName}: simcore agreement compare";
        Assert.True(exit == 2, $"{label} exited {exit}, expected 2; stdout: {stdout}; stderr: {stderr}");
        var lines = Lines(stdout);
        Assert.DoesNotContain(lines, line => line.StartsWith("DIVERGED", StringComparison.Ordinal));
        Assert.Single(lines, line => line.StartsWith("NOT COMPARABLE", StringComparison.Ordinal));
        Assert.Equal([expectedLine, NotComparableOutcome], lines);
        var report = work.Combine("report");
        Assert.False(Directory.Exists(report), $"{label} wrote {report} for a work directory that is not comparable");
    }

    /// <summary>The committed vehicle content: <c>simcore/vehicles/content</c>.</summary>
    internal static string VehicleContent => RepoPaths.Combine("simcore", "vehicles", "content");

    /// <summary>The committed <c>simcore/vehicles/streams/fixture/flat-accel-30hz.mmrs</c>, read read-only.</summary>
    internal static byte[] CommittedFlatAccel30() =>
        RepoPaths.ReadAllBytes("simcore", "vehicles", "streams", Fixture, FlatAccel30 + StreamExtension);

    /// <summary>Stdout's lines, split on <c>\n</c>; a trailing line break ends the last line.</summary>
    internal static string[] Lines(string text)
    {
        if (text.Length == 0)
        {
            return [];
        }

        var lines = text.Split('\n');
        return text.EndsWith('\n') ? lines[..^1] : lines;
    }

    /// <summary>
    /// The copy of <paramref name="diverging"/> for <paramref name="caseName"/> and the detail its NotComparable line
    /// names, "this build" being <paramref name="identity"/> and <paramref name="fingerprint"/> the committed one.
    /// </summary>
    private static (byte[] Bytes, string Detail) Mutated(string caseName, byte[] diverging, ulong fingerprint, string identity)
    {
        switch (caseName)
        {
            case "engine-code":
                return (
                    StreamBytes.WithBytes(diverging, EngineOffset, [(byte)EngineCode.Bepu]),
                    $"engine {Identity("bepu", FixtureRelease, fingerprint)} in the stream; this build is {identity}");
            case "engine-release":
                // fixture-1 and fixture-2 have the same length, so only the release's last byte changes.
                return (
                    StreamBytes.WithBytes(diverging, ReleaseOffset + OtherRelease.Length - 1, [(byte)OtherRelease[^1]]),
                    $"engine {Identity(Fixture, OtherRelease, fingerprint)} in the stream; this build is {identity}");
            case "engine-fingerprint":
                return (
                    StreamBytes.WithBytes(diverging, EngineFingerprintOffset, UInt64Bytes(fingerprint ^ 1UL)),
                    $"engine {Identity(Fixture, FixtureRelease, fingerprint ^ 1UL)} in the stream; this build is {identity}");
            case "vehicle-rules-revision":
                var revision = new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(revision, OtherVehicleRulesRevision);
                return (
                    StreamBytes.WithBytes(diverging, VehicleRulesRevisionOffset, revision),
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"vehicle rules revision {OtherVehicleRulesRevision} in the stream; this core implements vehicle rules revision {SimCoreVersion.VehicleRulesRevision}"));
            case "version-3":
                var version = new byte[2];
                BinaryPrimitives.WriteUInt16LittleEndian(version, UnsupportedStreamVersion);
                return (
                    StreamBytes.WithBytes(diverging, VersionOffset, version),
                    "unsupported version 3; this reader supports versions 1 and 2");
            default:
                throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown row.");
        }
    }

    /// <summary>An identity as the NotComparable lines name it: <c>&lt;engine&gt; &lt;release&gt; &lt;fingerprint&gt;</c>.</summary>
    private static string Identity(string engine, string release, ulong fingerprint) =>
        Identity(engine, release, fingerprint.ToString("x16", CultureInfo.InvariantCulture));

    /// <summary>An identity as the NotComparable lines name it, with the fingerprint already in hex.</summary>
    private static string Identity(string engine, string release, string fingerprint) => $"{engine} {release} {fingerprint}";

    /// <summary>The detail of a version 2 stream of the fixture opened with no engine factory (open check 4).</summary>
    private static string EngineMissingDetail(ulong fingerprint) =>
        $"engine {Identity(Fixture, FixtureRelease, fingerprint)} in the stream; no engine was supplied";

    /// <summary>Asserts <paramref name="exception"/> is open check 4's <c>EngineMissing</c> refusal with <paramref name="detail"/>.</summary>
    private static void AssertEngineMissing(CoreFormatException exception, string detail, string label)
    {
        var error = exception.Error;
        Assert.True(
            error.Code == FormatErrorCode.EngineMissing
                && error.Offset == EngineOffset
                && string.Equals(error.Format, "stream", StringComparison.Ordinal)
                && string.Equals(error.Field, "engine", StringComparison.Ordinal),
            $"{label}: expected stream EngineMissing at offset {EngineOffset}, field engine; got {error.Format} {error.Code} at offset {error.Offset}, field {error.Field}: {error.Detail}");
        Assert.Equal(detail, error.Detail);
        Assert.Equal($"stream engine at offset {EngineOffset}: {detail}", exception.Message);
    }

    /// <summary>
    /// The file offset of <c>steps[stepIndex].expectedHash</c> in a version 2 stream, walking the steps block entry by
    /// entry (23 + 18·C + 19·V bytes each) from 116 + <c>configLength</c> + <c>vehicleConfigLength</c> +
    /// <c>initialStateLength</c> (contracts/vehicle-formats.md#steps-block).
    /// </summary>
    private static int ExpectedHashOffset(byte[] stream, int stepIndex)
    {
        var stepCount = BinaryPrimitives.ReadUInt32LittleEndian(stream.AsSpan(StepCountOffset));
        Assert.True((uint)stepIndex < stepCount, $"the stream has {stepCount} steps, no steps[{stepIndex}]");
        var entry = RecordedStream.HeaderLengthV2
            + checked((int)BinaryPrimitives.ReadUInt32LittleEndian(stream.AsSpan(ConfigLengthOffset)))
            + checked((int)BinaryPrimitives.ReadUInt32LittleEndian(stream.AsSpan(VehicleConfigLengthOffset)))
            + checked((int)BinaryPrimitives.ReadUInt32LittleEndian(stream.AsSpan(InitialStateLengthOffset)));
        for (var i = 0; ; i++)
        {
            var characterCommands = CharacterCommandLength * stream[entry + EntryCommandCountOffset];
            var vehicleCommands = VehicleCommandLength * BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(entry + EntryHeadLength + characterCommands));
            var hashOffset = entry + EntryHeadLength + characterCommands + VehicleCommandCountLength + vehicleCommands;
            if (i == stepIndex)
            {
                return hashOffset;
            }

            entry = hashOffset + (2 * HashLength);
        }
    }

    private static byte[] UInt64Bytes(ulong value)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
        return bytes;
    }

    /// <summary>
    /// The one line <c>simcore vehicles identity --engine fixture</c> prints, run in a child process whose working
    /// directory is the repository: <c>fixture fixture-1 &lt;fingerprint&gt;</c>, 16 lowercase hex digits.
    /// </summary>
    private static string ReadPrintedIdentity()
    {
        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess("vehicles", "identity", "--engine", Fixture);
        Assert.True(exit == 0, $"simcore vehicles identity --engine {Fixture} exited {exit}; stdout: {stdout}; stderr: {stderr}");
        var lines = Lines(stdout);
        var parts = lines.Length == 1 ? lines[0].Split(' ') : Array.Empty<string>();
        Assert.True(
            parts.Length == 3
                && string.Equals(parts[0], Fixture, StringComparison.Ordinal)
                && string.Equals(parts[1], FixtureRelease, StringComparison.Ordinal)
                && ulong.TryParse(parts[2], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var fingerprint)
                && string.Equals(parts[2], fingerprint.ToString("x16", CultureInfo.InvariantCulture), StringComparison.Ordinal),
            $"simcore vehicles identity --engine {Fixture} should print one line '{Fixture} {FixtureRelease} <16 lowercase hex digits>'; stdout: {stdout}");
        return lines[0];
    }

    private static JsonObject ReadJson(string path)
    {
        Assert.True(File.Exists(path), $"{path} was not written");
        var node = JsonNode.Parse(File.ReadAllText(path));
        Assert.True(node is JsonObject, $"{path} does not hold a JSON object");
        return node!.AsObject();
    }

    private static JsonNode Member(JsonObject obj, string key, string label)
    {
        Assert.True(obj.TryGetPropertyValue(key, out var value) && value is not null, $"{label} has no non-null \"{key}\"");
        return value!;
    }
}

/// <summary>
/// The class fixture of <see cref="NotComparableVehicleTests"/>: one version 2 work directory, prepared on first
/// use and deleted when the class's tests end. <c>simcore agreement prepare --engine fixture --seeds 1</c> runs in a
/// child process whose working directory is the repository (the fixture's pin file and identity inputs are read
/// from it), with <c>--streams</c>, <c>--content</c> and <c>--config</c> on the committed
/// <c>simcore/vehicles/streams/fixture</c>, <c>simcore/vehicles/content</c> and
/// <c>simcore/vehicles/config/default.json</c>, into a new empty <see cref="TempDirectories"/> directory. Then each of
/// the eight required builds of the default modes gets a folder holding a copy of every file of <c>server/</c>,
/// except that <c>node-interp/flat-accel-30hz.records</c> is the fixture's run of the work directory's
/// <c>flat-accel-30hz</c> with <c>perturbStep</c> 15. The tests never edit it: each takes its own
/// <see cref="Copy"/>.
/// </summary>
public sealed class NotComparableVehicleWork : IDisposable
{
    /// <summary>The required builds of <c>interp-prebuilt</c>, <c>interp-relinked</c> and <c>aot</c> (contracts/vehicles-cli.md#build-names).</summary>
    private static readonly string[] RequiredBuilds =
    [
        "node-interp", "node-interp-nojit", "chromium-worker",
        "node-interp-relinked", "node-interp-relinked-nojit", "chromium-worker-relinked",
        "node-aot", "chromium-worker-aot",
    ];

    private readonly Lazy<TempDirectory> _template = new(Prepare);

    /// <summary>A new temporary directory holding a copy of the prepared work directory, which the caller disposes.</summary>
    public TempDirectory Copy(string prefix) => TempDirectories.CopyOf(_template.Value.Path, prefix);

    /// <summary>Deletes the prepared work directory, if it was prepared.</summary>
    public void Dispose()
    {
        if (_template.IsValueCreated)
        {
            _template.Value.Dispose();
        }
    }

    private static TempDirectory Prepare()
    {
        var work = TempDirectories.Create("not-comparable-vehicle-work");
        try
        {
            var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(
                "agreement", "prepare",
                "--engine", NotComparableVehicleTests.Fixture,
                "--work", work.Path,
                "--seeds", "1",
                "--streams", RepoPaths.Combine("simcore", "vehicles", "streams", NotComparableVehicleTests.Fixture),
                "--content", NotComparableVehicleTests.VehicleContent,
                "--config", RepoPaths.Combine("simcore", "vehicles", "config", "default.json"));
            Assert.True(
                exit == 0,
                $"simcore agreement prepare --engine {NotComparableVehicleTests.Fixture} --seeds 1 --work {work.Path} exited {exit}, expected 0; stdout: {stdout}; stderr: {stderr}");
            WriteBuilds(work.Path);
            return work;
        }
        catch
        {
            work.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Writes one folder per required build, each a copy of every file of <c>server/</c>, then replaces
    /// <c>node-interp/flat-accel-30hz.records</c> with the fixture's run of the work directory's
    /// <c>flat-accel-30hz</c> perturbed by one ulp at step 15, after checking that the unperturbed run equals the
    /// server's records and the perturbed run does not.
    /// </summary>
    private static void WriteBuilds(string work)
    {
        var server = Path.Combine(work, "server");
        Assert.True(Directory.Exists(server), $"{server} was not written");
        var files = Directory.GetFiles(server);
        Array.Sort(files, StringComparer.Ordinal);
        var serverRecords = Path.Combine(server, NotComparableVehicleTests.FlatAccel30 + NotComparableVehicleTests.RecordsExtension);
        Assert.True(File.Exists(serverRecords), $"{serverRecords} was not written");

        var stream = File.ReadAllBytes(Path.Combine(work, "streams", NotComparableVehicleTests.FlatAccel30 + NotComparableVehicleTests.StreamExtension));
        var collision = RepoPaths.ReadAllBytes("simcore", "vehicles", "content", "vehicle-world.mmcd");
        var engines = EngineCatalog.Create(NotComparableVehicleTests.Fixture, RepoPaths.Root);
        var unperturbed = StreamRunner.Run(stream, collision, engines);
        Assert.True(
            unperturbed.AsSpan().SequenceEqual(File.ReadAllBytes(serverRecords)),
            $"the fixture's run of {NotComparableVehicleTests.FlatAccel30} should equal {serverRecords}");
        var perturbed = StreamRunner.Run(stream, collision, engines, NotComparableVehicleTests.PerturbedStep);
        Assert.False(
            perturbed.AsSpan().SequenceEqual(unperturbed),
            $"the run of {NotComparableVehicleTests.FlatAccel30} perturbed at step {NotComparableVehicleTests.PerturbedStep} should differ from the server's records");

        foreach (var build in RequiredBuilds)
        {
            var folder = Directory.CreateDirectory(Path.Combine(work, build)).FullName;
            foreach (var file in files)
            {
                File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
            }
        }

        File.WriteAllBytes(
            Path.Combine(work, NotComparableVehicleTests.PerturbedBuild, NotComparableVehicleTests.FlatAccel30 + NotComparableVehicleTests.RecordsExtension),
            perturbed);
    }
}
