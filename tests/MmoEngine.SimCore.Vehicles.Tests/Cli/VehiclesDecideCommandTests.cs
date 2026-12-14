using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Decision;
using MmoEngine.SimCore.Vehicles.Selection.Report;

namespace MmoEngine.SimCore.Vehicles.Tests.Cli;

/// <summary>
/// <c>simcore vehicles decide --report &lt;file&gt; --out &lt;file&gt; [--fixtures]</c>, its exit codes and its output
/// (FR-037: "The decision command exits 0 for every outcome, None included. It exits 1 when its input report fails
/// validation, and 2 on a usage error or an unreadable input."; specs/016-vehicle-physics-selection/contracts/decision-record.md
/// #exit-codes-and-output: "1 when the report fails validation (its <c>path: problem</c> lines are printed and nothing is
/// written) [...] Output: one line per mode, <c>&lt;mode&gt;: &lt;outcome&gt; &lt;winner|-&gt;</c>, then <c>decision:
/// &lt;conditional|unconditional&gt;; provisional: &lt;yes|no&gt;</c>. With <c>--fixtures</c>, it decides over the report's
/// fixture pair instead of the real candidates, which the selection's fixture self-check uses."; contracts/vehicles-cli.md
/// #vehicles-commands; tasks.md T100, made green by T101). US3 scenario 5's "The decision command exits 0" is
/// <see cref="DecideExitsZeroForEveryOutcomeNoneIncluded"/>.
/// </summary>
/// <remarks>
/// <para>
/// The reports are the committed decision fixture reports, <c>simcore/vehicles/fixtures/decision/&lt;case&gt;.report.json</c>
/// (contracts/decision-record.md#fixture-reports; tasks.md T101 commits them), named by absolute path and only read; every
/// record and every changed copy is written in the row's own temporary directory. The command runs in process
/// (<see cref="SimcoreCli.Run"/>), since it reads only its <c>--report</c> and never the repository.
/// </para>
/// <para>
/// The outcomes a row expects are the contract's for its case: <c>nonexact-bepu</c> NonExact (Bepu) in every mode, as US3
/// scenario 4 and tasks.md T096 describe it, unconditional and provisional; <c>none-every-mode</c> None in every mode;
/// <c>mixed-mode</c> None in <c>interp-prebuilt</c> and <c>interp-relinked</c> and NonExact (Bepu) in <c>aot</c>;
/// <c>mixed-winners</c> BitExact with Bepu in the two interpreted modes and Jolt in <c>aot</c>; <c>partial-bitexact</c>
/// BitExact with Jolt in the two interpreted modes and None in <c>aot</c>; <c>one-qualified</c> BitExact in every mode, its
/// one candidate left to the fixture. The contract leaves the modes of <c>none-bepu-beyond-bound</c>,
/// <c>none-bepu-failed</c>, <c>none-bepu-notbuilt</c> and <c>none-bepu-licenseblocked</c> to their fixtures, so their
/// rows require a None in at least one mode.
/// </para>
/// <para>
/// Settled here (tasks.md T100, for T101): the report is validated as <c>vehicles select validate-report</c> validates it,
/// through <see cref="SelectionReportValidator.ValidateUtf8"/> on at most <see cref="SelectionReportValidator.MaxFileLength"/>
/// bytes, so a file that is not JSON is a report that fails validation (exit 1, its one <c>$: is not valid JSON (…)</c>
/// line), while a file that cannot be read, a directory, or one over the limit, even a valid report padded past it, is an
/// unreadable input (exit 2). The problems are printed on stdout, exactly the validator's lines in its order, and nothing
/// else; a refusal of an unreadable input is a <c>vehicles decide: </c> line on stderr naming the file, as every other
/// <c>vehicles</c> command refuses its inputs; the options are declared as the other commands declare theirs, so a missing
/// one is System.CommandLine's required-option error and an empty path 015's empty-path error. For
/// <see cref="FixturesFlagDecidesOverTheFixturePair"/>, the decision fixture reports carry the fixture pair as a selection
/// run gives it: <c>fixture</c> Qualified and <c>fixture-perturbed</c> Diverged in every mode (each row checks it before
/// its change, and its change's Given after).
/// </para>
/// <para>
/// Every exit-2 row also asserts that stderr does not hold <see cref="UnknownArgument"/>: 015's parse error for a command
/// it does not know also exits 2, so only the command's own refusal passes those rows (the exit-0 and exit-1 rows assert
/// the same, so a failure names the missing command plainly).
/// </para>
/// </remarks>
public sealed class VehiclesDecideCommandTests
{
    /// <summary>The committed decision fixture reports' folder, relative to the repository root.</summary>
    private const string FixtureReports = "simcore/vehicles/fixtures/decision";

    /// <summary>A valid fixture report, which the invalid copies and the refusal rows start from.</summary>
    private const string ValidCase = "one-qualified";

    /// <summary>The start of the command's own refusal of an input it cannot read.</summary>
    private const string RefusalPrefix = "vehicles decide: ";

    /// <summary>
    /// The start of the parse error <c>simcore</c> logs for a command, option or value it does not know (015's CLI,
    /// System.CommandLine's text). It also exits 2, so an exit-2 row asserts its stderr does not hold it.
    /// </summary>
    private const string UnknownArgument = "Unrecognized command or argument";

    /// <summary><see cref="FixturesFlagDecidesOverTheFixturePair"/>'s row that decides the committed report unchanged.</summary>
    private const string AsCommitted = "as committed";

    /// <summary>
    /// <see cref="FixturesFlagDecidesOverTheFixturePair"/>'s change: every mode of both fixtures' <c>browser</c> unmeasured,
    /// <c>produced</c> false with a reason.
    /// </summary>
    private const string FixturePairUnmeasured = "fixture pair unmeasured";

    /// <summary><see cref="FixturesFlagDecidesOverTheFixturePair"/>'s change: <c>fixture</c>'s <c>aot</c> status <c>fixture-perturbed</c>'s, Diverged.</summary>
    private const string FixtureDivergedInAot = "fixture Diverged in aot";

    /// <summary>The three build modes, in the report's and the record's order (FR-018).</summary>
    private static readonly string[] Modes = ["interp-prebuilt", "interp-relinked", "aot"];

    /// <summary>The real candidates, the only winners without <c>--fixtures</c> (FR-026: the fixtures never take part).</summary>
    private static readonly string[] RealCandidates = ["bepu", "jolt", "rapier"];

    /// <summary>The three outcomes of contracts/decision-record.md#the-rule-per-mode.</summary>
    private static readonly string[] OutcomeNames = ["BitExact", "NonExact", "None"];

    /// <summary>What an existing file at <c>--out</c> holds before a run that must write nothing.</summary>
    private static readonly byte[] PreviousRecord = Encoding.UTF8.GetBytes("{ \"previous\": \"a record no run of this test writes\" }\n");

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Rows <c>(given, fixture case, each mode's outcome in mode order, or null where the contract leaves the modes to the
    /// fixture and the row requires a None in at least one)</c>: BitExact, NonExact and None, each in every mode, None
    /// beside NonExact, and US3 scenario 5's four None fixtures.
    /// </summary>
    public static TheoryData<string, string, string[]?> Outcomes => new()
    {
        { "BitExact in every mode (US3 scenario 1)", "one-qualified", ["BitExact", "BitExact", "BitExact"] },
        { "NonExact in every mode (US3 scenario 4)", "nonexact-bepu", ["NonExact", "NonExact", "NonExact"] },
        { "None in every mode (US3 scenario 5)", "none-every-mode", ["None", "None", "None"] },
        { "None and NonExact (US3 scenario 6)", "mixed-mode", ["None", "None", "NonExact"] },
        { "None, Bepu beyond a bound (US3 scenario 5)", "none-bepu-beyond-bound", null },
        { "None, Bepu Failed (US3 scenario 5)", "none-bepu-failed", null },
        { "None, Bepu NotBuilt (US3 scenario 5)", "none-bepu-notbuilt", null },
        { "None, Bepu LicenseBlocked (US3 scenario 5)", "none-bepu-licenseblocked", null },
    };

    /// <summary>The defects that make a copy of the valid fixture report fail validation.</summary>
    public static TheoryData<string> Defects =>
    [
        "a candidate without its last mode's status",
        "no fingerprint",
        "the fixtures out of order",
        "not JSON",
    ];

    /// <summary>The usage errors and unreadable inputs, each of which exits 2.</summary>
    public static TheoryData<string> Refusals =>
    [
        "no --report",
        "no --out",
        "an empty --report",
        "an empty --out",
        "a --report that does not exist",
        "a --report that is a directory",
        "a valid --report padded past 16 MiB",
        "an --out whose folder does not exist",
        "an --out that is a directory",
    ];

    /// <summary>Rows <c>(fixture case, stdout's lines)</c>: every combination of conditional and provisional.</summary>
    public static TheoryData<string, string[]> Outputs => new()
    {
        {
            "none-every-mode",
            ["interp-prebuilt: None -", "interp-relinked: None -", "aot: None -", "decision: unconditional; provisional: no"]
        },
        {
            "nonexact-bepu",
            ["interp-prebuilt: NonExact bepu", "interp-relinked: NonExact bepu", "aot: NonExact bepu", "decision: unconditional; provisional: yes"]
        },
        {
            "mixed-mode",
            ["interp-prebuilt: None -", "interp-relinked: None -", "aot: NonExact bepu", "decision: conditional; provisional: yes"]
        },
        {
            "mixed-winners",
            ["interp-prebuilt: BitExact bepu", "interp-relinked: BitExact bepu", "aot: BitExact jolt", "decision: conditional; provisional: no"]
        },
        {
            "partial-bitexact",
            ["interp-prebuilt: BitExact jolt", "interp-relinked: BitExact jolt", "aot: None -", "decision: conditional; provisional: no"]
        },
    };

    /// <summary>
    /// FR-037's first exit code and US3 scenario 5's last sentence ("The decision command exits 0"). Given the row's
    /// committed fixture report, whose outcomes are the row's (BitExact, NonExact or None in every mode, None beside
    /// NonExact, or one of the four None fixtures of US3 scenario 5), When <c>simcore vehicles decide --report &lt;it&gt; --out
    /// &lt;tmp&gt;</c> runs, Then it exits 0, with no parse error, and writes the record at <c>--out</c>, whose
    /// <c>outcomes</c> are one per mode in mode order with the row's outcomes (for the four None fixtures, a None in at least
    /// one mode), a None with no winner and any other outcome with a real candidate; and stdout's first three lines are the
    /// record's outcomes as <c>&lt;mode&gt;: &lt;outcome&gt; &lt;winner|-&gt;</c>, then its summary line.
    /// </summary>
    [Theory]
    [MemberData(nameof(Outcomes))]
    public void DecideExitsZeroForEveryOutcomeNoneIncluded(string given, string fixtureCase, string[]? outcomes)
    {
        using var work = TempDirectories.Create("vehicles-decide-outcome");
        var output = work.Combine("decision.json");

        var (exit, stdout, stderr) = Decide(ReportPath(fixtureCase), output);

        Assert.True(exit == 0, Log($"vehicles decide on {fixtureCase} ({given})", exit, 0, stdout, stderr));
        Assert.DoesNotContain(UnknownArgument, stderr, StringComparison.Ordinal);
        Assert.True(File.Exists(output), $"vehicles decide on {fixtureCase} exited 0 but wrote no record at --out {output}");
        var entries = RecordOutcomes(ReadObject(output));
        Assert.Equal(Modes, entries.Select(entry => entry.Mode).ToArray());
        foreach (var entry in entries)
        {
            Assert.True(
                OutcomeNames.Contains(entry.Outcome, StringComparer.Ordinal),
                $"{fixtureCase}'s record gives {entry.Mode} the outcome {entry.Outcome}, which is none of BitExact, NonExact and None");
            Assert.True(
                entry.Outcome == "None" ? entry.Winner is null : entry.Winner is not null && RealCandidates.Contains(entry.Winner, StringComparer.Ordinal),
                $"{fixtureCase}'s record gives {entry.Mode} {entry.Outcome} with the winner {entry.Winner ?? "null"}: None has no winner, and every other outcome a real candidate");
        }

        if (outcomes is null)
        {
            Assert.True(
                entries.Any(entry => entry.Outcome == "None"),
                $"{fixtureCase} ({given}) should give None in at least one mode; its record gives {string.Join(", ", ModeLines(entries))}");
        }
        else
        {
            Assert.Equal(outcomes, entries.Select(entry => entry.Outcome).ToArray());
        }

        var lines = StdoutLines(stdout);
        Assert.True(lines.Length == Modes.Length + 1, $"vehicles decide on {fixtureCase} printed {lines.Length} lines, not {Modes.Length + 1}; stdout: {stdout}");
        Assert.Equal(ModeLines(entries), lines[..Modes.Length]);
        Assert.StartsWith("decision: ", lines[^1], StringComparison.Ordinal);
    }

    /// <summary>
    /// FR-037's second exit code and contracts/decision-record.md: "1 when the report fails validation (its <c>path:
    /// problem</c> lines are printed and nothing is written)". Given a copy of the valid fixture report <c>one-qualified</c>
    /// (which itself validates) with the row's defect (a candidate without its last mode's status, no <c>fingerprint</c>,
    /// the fixtures out of order, or the first half of its text, which is not JSON), whose problems
    /// <see cref="SelectionReportValidator.ValidateUtf8"/> lists, When <c>vehicles decide</c> runs on it, first with an
    /// <c>--out</c> where no file is, then with an <c>--out</c> that holds an earlier record, Then each run exits 1 with no
    /// parse error, stdout is exactly the problems as <c>path: problem</c> lines in the validator's order, and nothing is
    /// written: the first <c>--out</c>'s folder stays empty, with no record and no staged file, and the earlier record keeps
    /// its bytes and stays the one file of its folder.
    /// </summary>
    [Theory]
    [MemberData(nameof(Defects))]
    public void AnInvalidReportExitsOneAndWritesNothing(string defect)
    {
        var valid = RepoPaths.ReadAllBytes(Split(ReportRelative(ValidCase)));
        var validProblems = SelectionReportValidator.ValidateUtf8(valid);
        Assert.True(
            validProblems.Count == 0,
            $"{ValidCase}.report.json should validate, so that the row's defect is its copy's only problem; it has:{Environment.NewLine}{string.Join(Environment.NewLine, validProblems)}");

        using var work = TempDirectories.Create("vehicles-decide-invalid");
        var report = work.Combine("invalid.report.json");
        File.WriteAllBytes(report, WithDefect(defect, valid));
        var problems = SelectionReportValidator.ValidateUtf8(File.ReadAllBytes(report));
        Assert.True(problems.Count > 0, $"the copy with {defect} should fail validation");
        var expected = string.Concat(problems.Select(problem => problem + "\n"));

        var absentFolder = Directory.CreateDirectory(work.Combine("absent")).FullName;
        var absent = Path.Combine(absentFolder, "decision.json");
        var first = Decide(report, absent);

        Assert.True(first.Exit == 1, Log($"vehicles decide on a report with {defect}, no file at --out", first.Exit, 1, first.Stdout, first.Stderr));
        Assert.DoesNotContain(UnknownArgument, first.Stderr, StringComparison.Ordinal);
        Assert.Equal(expected, first.Stdout);
        Assert.True(
            Directory.GetFileSystemEntries(absentFolder).Length == 0,
            $"vehicles decide on a report with {defect} wrote {string.Join(", ", Directory.GetFileSystemEntries(absentFolder))}; it must write nothing");

        var existingFolder = Directory.CreateDirectory(work.Combine("existing")).FullName;
        var existing = Path.Combine(existingFolder, "decision.json");
        File.WriteAllBytes(existing, PreviousRecord);
        var second = Decide(report, existing);

        Assert.True(second.Exit == 1, Log($"vehicles decide on a report with {defect}, a record at --out", second.Exit, 1, second.Stdout, second.Stderr));
        Assert.DoesNotContain(UnknownArgument, second.Stderr, StringComparison.Ordinal);
        Assert.Equal(expected, second.Stdout);
        Assert.Equal(PreviousRecord, File.ReadAllBytes(existing));
        Assert.Equal([existing], Directory.GetFileSystemEntries(existingFolder));
    }

    /// <summary>
    /// FR-037's third exit code: "2 on a usage error or an unreadable input". Given the row's command line (no
    /// <c>--report</c>, no <c>--out</c>, an empty <c>--report</c> or <c>--out</c>, a <c>--report</c> that does not exist or is
    /// a directory, the valid fixture report <c>one-qualified</c> padded with spaces past
    /// <see cref="SelectionReportValidator.MaxFileLength"/> bytes, still a valid report but over the limit of a selection
    /// report's bounded read, or the valid <c>one-qualified</c> with an <c>--out</c> whose folder does not exist or that is a
    /// directory), When <c>vehicles decide</c> runs, Then it exits 2, prints nothing on stdout, writes nothing in
    /// <c>--out</c>'s folder (the directory row's directory is all it holds, still empty), and stderr holds the command's own
    /// refusal and no parse error for an unknown command: the missing option named as required, 015's empty-path error
    /// naming the option (<c>&lt;option&gt;: the path must not be empty or whitespace</c>), a <c>vehicles decide: </c> line
    /// naming the file it cannot read, or contracts/decision-record.md's <c>vehicles decide: --out &lt;file&gt;: the file
    /// cannot be written (…)</c> for an <c>--out</c> that cannot be written.
    /// </summary>
    [Theory]
    [MemberData(nameof(Refusals))]
    public void AUsageErrorOrUnreadableInputExitsTwo(string row)
    {
        using var work = TempDirectories.Create("vehicles-decide-usage");
        var outFolder = Directory.CreateDirectory(work.Combine("out")).FullName;
        var output = Path.Combine(outFolder, "decision.json");
        var valid = ReportPath(ValidCase);

        string[] arguments;
        Action<string> refusal;
        string[] remains = [];
        switch (row)
        {
            case "no --report":
                arguments = ["--out", output];
                refusal = error => AssertRequired(error, "--report");
                break;

            case "no --out":
                arguments = ["--report", valid];
                refusal = error => AssertRequired(error, "--out");
                break;

            case "an empty --report":
                arguments = ["--report", string.Empty, "--out", output];
                refusal = error => Assert.Contains("--report: the path must not be empty or whitespace", error, StringComparison.Ordinal);
                break;

            case "an empty --out":
                arguments = ["--report", valid, "--out", string.Empty];
                refusal = error => Assert.Contains("--out: the path must not be empty or whitespace", error, StringComparison.Ordinal);
                break;

            case "a --report that does not exist":
                {
                    var missing = work.Combine("missing.report.json");
                    arguments = ["--report", missing, "--out", output];
                    refusal = error => AssertRefusedNaming(error, missing);
                    break;
                }

            case "a --report that is a directory":
                {
                    var directory = Directory.CreateDirectory(work.Combine("a-directory.report.json")).FullName;
                    arguments = ["--report", directory, "--out", output];
                    refusal = error => AssertRefusedNaming(error, directory);
                    break;
                }

            case "a valid --report padded past 16 MiB":
                {
                    var oversized = work.Combine("oversized.report.json");
                    WritePaddedPastTheLimit(oversized, RepoPaths.ReadAllBytes(Split(ReportRelative(ValidCase))));
                    arguments = ["--report", oversized, "--out", output];
                    refusal = error => AssertRefusedNaming(error, oversized);
                    break;
                }

            case "an --out whose folder does not exist":
                {
                    var nowhere = Path.Combine(outFolder, "no-such-folder", "decision.json");
                    arguments = ["--report", valid, "--out", nowhere];
                    refusal = error => AssertCannotBeWritten(error, nowhere);
                    break;
                }

            case "an --out that is a directory":
                {
                    var directory = Directory.CreateDirectory(Path.Combine(outFolder, "decision.json")).FullName;
                    arguments = ["--report", valid, "--out", directory];
                    refusal = error => AssertCannotBeWritten(error, directory);
                    remains = [directory];
                    break;
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(row), row, "Unknown row.");
        }

        var (exit, stdout, stderr) = SimcoreCli.Run(["vehicles", "decide", .. arguments]);

        Assert.True(exit == 2, Log($"vehicles decide with {row}", exit, 2, stdout, stderr));
        Assert.Equal(string.Empty, stdout);
        Assert.DoesNotContain(UnknownArgument, stderr, StringComparison.Ordinal);
        refusal(stderr);
        Assert.True(
            Directory.GetFileSystemEntries(outFolder).SequenceEqual(remains, StringComparer.Ordinal),
            $"vehicles decide with {row} left {string.Join(", ", Directory.GetFileSystemEntries(outFolder))} in --out's folder; it must write nothing");
        foreach (var directory in remains)
        {
            Assert.True(
                Directory.GetFileSystemEntries(directory).Length == 0,
                $"vehicles decide with {row} wrote {string.Join(", ", Directory.GetFileSystemEntries(directory))}; it must write nothing");
        }
    }

    /// <summary>
    /// contracts/decision-record.md's output: "one line per mode, <c>&lt;mode&gt;: &lt;outcome&gt; &lt;winner|-&gt;</c>, then
    /// <c>decision: &lt;conditional|unconditional&gt;; provisional: &lt;yes|no&gt;</c>". Given the row's committed fixture
    /// report (None in every mode; NonExact Bepu in every mode; None, None and NonExact Bepu; Bepu, Bepu and Jolt BitExact;
    /// Jolt, Jolt BitExact and None), When <c>vehicles decide</c> runs, Then it exits 0 and stdout is exactly the row's four
    /// lines, each ending in LF: its three mode lines in mode order, a None as <c>None -</c>, then the summary, conditional
    /// when the outcome or the winner differs between modes and provisional yes when any mode is NonExact. The lines are the
    /// written record's: its <c>outcomes</c>, its <c>conditional</c>, and its <c>provisional</c> (yes when it is not null).
    /// </summary>
    [Theory]
    [MemberData(nameof(Outputs))]
    public void OutputIsOneLinePerModeThenTheSummary(string fixtureCase, string[] lines)
    {
        using var work = TempDirectories.Create("vehicles-decide-output");
        var output = work.Combine("decision.json");

        var (exit, stdout, stderr) = Decide(ReportPath(fixtureCase), output);

        Assert.True(exit == 0, Log($"vehicles decide on {fixtureCase}", exit, 0, stdout, stderr));
        Assert.Equal(string.Concat(lines.Select(line => line + "\n")), stdout);
        Assert.True(File.Exists(output), $"vehicles decide on {fixtureCase} exited 0 but wrote no record at --out {output}");
        var record = ReadObject(output);
        Assert.Equal(lines[..Modes.Length], ModeLines(RecordOutcomes(record)));
        Assert.Equal(lines[^1], SummaryLine(record));
    }

    /// <summary>
    /// Rows <c>(given, fixture case, the change to its report, stdout with <c>--fixtures</c>, stdout without)</c> for
    /// <see cref="FixturesFlagDecidesOverTheFixturePair"/>: the committed <c>none-every-mode</c> report, whose fixture pair
    /// carries browser numbers; the same report with every mode of both fixtures unmeasured, <c>produced</c> false with a
    /// reason, the shape of a slice-1 report the fixture self-check decides (no measurement phase until T170); and the
    /// committed <c>nonexact-bepu</c> report, whose Bepu wins NonExact in every mode, with <c>fixture</c> Diverged in
    /// <c>aot</c> (its status there that of <c>fixture-perturbed</c>).
    /// </summary>
    public static TheoryData<string, string, string, string[], string[]> FixturePairs => new()
    {
        {
            "the fixture pair as committed", "none-every-mode", AsCommitted,
            ["interp-prebuilt: BitExact fixture", "interp-relinked: BitExact fixture", "aot: BitExact fixture", "decision: unconditional; provisional: no"],
            ["interp-prebuilt: None -", "interp-relinked: None -", "aot: None -", "decision: unconditional; provisional: no"]
        },
        {
            "the fixture pair without browser numbers", "none-every-mode", FixturePairUnmeasured,
            ["interp-prebuilt: BitExact fixture", "interp-relinked: BitExact fixture", "aot: BitExact fixture", "decision: unconditional; provisional: no"],
            ["interp-prebuilt: None -", "interp-relinked: None -", "aot: None -", "decision: unconditional; provisional: no"]
        },
        {
            "fixture Diverged in aot beside a NonExact Bepu", "nonexact-bepu", FixtureDivergedInAot,
            ["interp-prebuilt: BitExact fixture", "interp-relinked: BitExact fixture", "aot: None -", "decision: conditional; provisional: no"],
            ["interp-prebuilt: NonExact bepu", "interp-relinked: NonExact bepu", "aot: NonExact bepu", "decision: unconditional; provisional: yes"]
        },
    };

    /// <summary>
    /// contracts/decision-record.md: "With <c>--fixtures</c>, it decides over the report's fixture pair instead of the real
    /// candidates, which the selection's fixture self-check uses: the pair in its order (<c>fixture</c>,
    /// <c>fixture-perturbed</c>) takes the candidates' place in the rule [...] and the NonExact branch, which is Bepu's, does
    /// not apply (a mode without a qualifier is None)"; "a lone qualifier wins without its numbers"; contracts/vehicles-cli.md,
    /// <c>vehicles select check-fixtures</c>: "<c>decide --fixtures</c> giving <c>fixture</c> with BitExact". Given the row's
    /// report (the committed <c>none-every-mode</c>, whose real candidates give None in every mode and whose <c>fixtures</c>
    /// are <c>fixture</c>, Qualified in every mode, and <c>fixture-perturbed</c>, Diverged in every mode; the same with every
    /// mode of both fixtures unmeasured with its reason, so <c>fixture</c> is the lone qualifier without its numbers; or the
    /// committed <c>nonexact-bepu</c>, whose Bepu is Diverged and within bounds in every mode, with <c>fixture</c> Diverged
    /// in <c>aot</c>, so no fixture qualifies there), a valid report, When <c>vehicles decide --fixtures</c> runs on it, Then it
    /// exits 0, stdout is exactly the row's lines, and its record's <c>outcomes</c> are those lines' outcomes and winners,
    /// <c>conditional</c> and <c>conditionalOn</c> follow them, <c>provisional</c> is null, every BitExact mode's reasoning
    /// is the <c>qualified</c> branch ending <c>fixture wins</c> (for the row without numbers, with the step <c>fixture is
    /// the one qualifier, so the cost-tied set holds fixture alone</c>), and every None mode's is the <c>none</c> branch with
    /// exactly the steps <c>no candidate is Qualified</c>, <c>the NonExact branch is bepu's, and the fixture pair is decided
    /// without it</c>, <c>no winner</c>; and without <c>--fixtures</c> the same report gives the row's other lines (None in
    /// every mode, or Bepu NonExact in every mode and provisional), so the flag, not the report, chose the candidates and
    /// switched off Bepu's NonExact branch.
    /// </summary>
    [Theory]
    [MemberData(nameof(FixturePairs))]
    public void FixturesFlagDecidesOverTheFixturePair(string given, string fixtureCase, string change, string[] withFixtures, string[] withoutFixtures)
    {
        var committed = ReportPath(fixtureCase);
        var report = ReadObject(committed);
        AssertTheFixturePairIsQualifiedAndDiverged(fixtureCase, report);
        using var work = TempDirectories.Create("vehicles-decide-fixtures");
        var reportPath = committed;
        if (change != AsCommitted)
        {
            ChangeTheFixturePair(fixtureCase, report, change);
            reportPath = work.Combine(fixtureCase + ".changed.report.json");
            File.WriteAllText(reportPath, report.ToJsonString(Indented) + "\n", new UTF8Encoding(false));
            var problems = SelectionReportValidator.ValidateUtf8(File.ReadAllBytes(reportPath));
            Assert.True(
                problems.Count == 0,
                $"{given}: the copy of {fixtureCase} should validate; it has:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
        }

        var fixturesRecord = work.Combine("fixtures.decision.json");
        var candidatesRecord = work.Combine("candidates.decision.json");

        var fixtures = SimcoreCli.Run("vehicles", "decide", "--report", reportPath, "--out", fixturesRecord, "--fixtures");
        var candidates = Decide(reportPath, candidatesRecord);

        Assert.True(fixtures.Exit == 0, Log($"vehicles decide --fixtures on {given}", fixtures.Exit, 0, fixtures.Stdout, fixtures.Stderr));
        Assert.DoesNotContain(UnknownArgument, fixtures.Stderr, StringComparison.Ordinal);
        Assert.Equal(string.Concat(withFixtures.Select(line => line + "\n")), fixtures.Stdout);
        Assert.True(File.Exists(fixturesRecord), $"vehicles decide --fixtures on {given} exited 0 but wrote no record at --out {fixturesRecord}");
        var record = ReadObject(fixturesRecord);
        Assert.Equal(withFixtures[..Modes.Length], ModeLines(RecordOutcomes(record)));
        var conditional = withFixtures[^1].StartsWith("decision: conditional;", StringComparison.Ordinal);
        Assert.Equal(conditional, record["conditional"]?.GetValueKind() == JsonValueKind.True);
        Assert.Equal(conditional ? DecisionRecord.ConditionalOn : "null", Text(record["conditionalOn"]));
        Assert.True(record.ContainsKey("provisional") && record["provisional"] is null, $"{given}: the --fixtures record's provisional should be null; it is {record["provisional"]?.ToJsonString() ?? "absent"}");

        var reasoning = Assert.IsType<JsonArray>(record["reasoning"]);
        Assert.Equal(Modes, reasoning.Select(entry => Text(entry?["mode"])).ToArray());
        foreach (var (entry, outcome) in reasoning.Zip(RecordOutcomes(record)))
        {
            var steps = Assert.IsType<JsonArray>(entry?["steps"]).Select(Text).ToArray();
            if (outcome.Outcome == "None")
            {
                Assert.Equal("none", Text(entry?["branch"]));
                Assert.Equal(["no candidate is Qualified", "the NonExact branch is bepu's, and the fixture pair is decided without it", "no winner"], steps);
                continue;
            }

            Assert.Equal("qualified", Text(entry?["branch"]));
            Assert.Equal(["fixture"], Assert.IsType<JsonArray>(entry?["qualified"]).Select(Text).ToArray());
            Assert.Equal("fixture wins", steps[^1]);
            if (change == FixturePairUnmeasured)
            {
                Assert.Equal(["Qualified: fixture", "fixture is the one qualifier, so the cost-tied set holds fixture alone", "fixture wins"], steps);
            }
        }

        Assert.True(candidates.Exit == 0, Log($"vehicles decide on {given}", candidates.Exit, 0, candidates.Stdout, candidates.Stderr));
        Assert.Equal(string.Concat(withoutFixtures.Select(line => line + "\n")), candidates.Stdout);
    }

    /// <summary>
    /// contracts/decision-record.md: "With <c>--fixtures</c> [...] the pair in its order (<c>fixture</c>,
    /// <c>fixture-perturbed</c>) takes the candidates' place in the rule, [...] <c>reasoning[].tieBreak</c> [...]: rule step
    /// 1.4's order is the pair's, so a tie it breaks gives <c>tieBreak</c> <c>order fixture, fixture-perturbed</c>"; and the
    /// <c>reasoning[]</c> row: "<c>tieBreak</c> [...] names the comparison that decided: <c>lowest cost</c>, <c>fewest Brotli
    /// bytes</c>, or <c>order</c> followed by the decided-over candidates in their order". Given a copy of the committed
    /// <c>none-every-mode</c> report whose <c>fixture-perturbed</c> has <c>fixture</c>'s Qualified statuses and, in every
    /// mode, <c>fixture</c>'s exact c (12.500 µs) beside the same d (150000 bytes), a valid report, When <c>vehicles decide
    /// --fixtures</c> runs on it, Then it exits 0 with <c>fixture</c> BitExact in every mode, and each mode's reasoning is
    /// the <c>qualified</c> branch with both fixtures qualified, cost-tied and Brotli-tied, <c>tieBreak</c> exactly
    /// <c>order fixture, fixture-perturbed</c>, and exactly the steps that state both thresholds, the exact tie and the
    /// pair's order giving <c>fixture</c>.
    /// </summary>
    [Fact]
    public void FixturesFlagBreaksAnExactTieInThePairsOrder()
    {
        const string fixtureCase = "none-every-mode";
        var report = ReadObject(ReportPath(fixtureCase));
        AssertTheFixturePairIsQualifiedAndDiverged(fixtureCase, report);
        var fixtures = Assert.IsType<JsonArray>(report["fixtures"]);
        var perturbed = Assert.IsType<JsonObject>(fixtures[1]);
        perturbed["statuses"] = fixtures[0]?["statuses"]?.DeepClone();
        foreach (var mode in Modes)
        {
            JsonObject Cost(JsonNode? fixture) => Assert.IsType<JsonObject>(Assert.Single(
                Assert.IsType<JsonArray>(Assert.Single(Assert.IsType<JsonArray>(fixture?["browser"]), entry => Text(entry?["mode"]) == mode)?["stepCost"]),
                cost => Text(cost?["runtime"]) == "chromium-worker" && cost?["vehicles"]?.GetValue<int>() == 1));
            JsonNode? Brotli(JsonNode? fixture) =>
                Assert.Single(Assert.IsType<JsonArray>(fixture?["browser"]), entry => Text(entry?["mode"]) == mode)?["download"]?["brotliBytes"];
            Assert.Equal("12.500", Cost(fixtures[0])["meanMicros"]?.ToJsonString());
            Assert.NotEqual("12.500", Cost(perturbed)["meanMicros"]?.ToJsonString());
            Assert.Equal("150000", Brotli(fixtures[0])?.ToJsonString());
            Assert.Equal("150000", Brotli(perturbed)?.ToJsonString());
            Cost(perturbed)["meanMicros"] = Cost(fixtures[0])["meanMicros"]?.DeepClone();
        }

        using var work = TempDirectories.Create("vehicles-decide-fixture-tie");
        var reportPath = work.Combine(fixtureCase + ".fixture-tie.report.json");
        File.WriteAllText(reportPath, report.ToJsonString(Indented) + "\n", new UTF8Encoding(false));
        var problems = SelectionReportValidator.ValidateUtf8(File.ReadAllBytes(reportPath));
        Assert.True(
            problems.Count == 0,
            $"the copy of {fixtureCase} with the fixture pair exactly tied should validate; it has:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
        var output = work.Combine("fixtures.decision.json");

        var (exit, stdout, stderr) = SimcoreCli.Run("vehicles", "decide", "--report", reportPath, "--out", output, "--fixtures");

        Assert.True(exit == 0, Log($"vehicles decide --fixtures on {fixtureCase} with the fixture pair exactly tied", exit, 0, stdout, stderr));
        Assert.Equal(
            "interp-prebuilt: BitExact fixture\ninterp-relinked: BitExact fixture\naot: BitExact fixture\ndecision: unconditional; provisional: no\n",
            stdout);
        var record = ReadObject(output);
        var reasoning = Assert.IsType<JsonArray>(record["reasoning"]);
        Assert.Equal(Modes, reasoning.Select(entry => Text(entry?["mode"])).ToArray());
        string[] Names(JsonNode? set) => [.. Assert.IsType<JsonArray>(set).Select(Text)];
        foreach (var entry in reasoning)
        {
            Assert.Equal("qualified", Text(entry?["branch"]));
            Assert.Equal(["fixture", "fixture-perturbed"], Names(entry?["qualified"]));
            Assert.Equal(["fixture", "fixture-perturbed"], Names(entry?["costTied"]));
            Assert.Equal(["fixture", "fixture-perturbed"], Names(entry?["brotliTied"]));
            Assert.Equal("order fixture, fixture-perturbed", Text(entry?["tieBreak"]));
            Assert.Equal(
                [
                    "Qualified: fixture, fixture-perturbed",
                    "lowest cost fixture 12.500 µs; ties up to 13.75 µs: fixture, fixture-perturbed",
                    "fewest Brotli bytes fixture 150000; ties up to 165000: fixture, fixture-perturbed",
                    "fixture, fixture-perturbed at the same cost 12.500 µs and the same Brotli bytes 150000; the order fixture, fixture-perturbed gives fixture",
                    "fixture wins",
                ],
                Assert.IsType<JsonArray>(entry?["steps"]).Select(Text).ToArray());
        }
    }

    /// <summary>
    /// contracts/decision-record.md: "A report the rule cannot decide fails as a report that fails validation does (exit 1,
    /// its <c>path: problem</c> lines, nothing written): two or more Qualified candidates in a mode where one has no c
    /// (<c>candidates[i].browser: has no &lt;mode&gt; stepCost meanMicros for chromium-worker at 1 vehicle, which the
    /// decision rule compares between Qualified candidates</c>) [...] The rule never guesses a value a measurement did not
    /// give". Given a copy of the committed fixture report <c>cheapest-wins</c>, whose three candidates are Qualified in every
    /// mode, with Jolt's (<c>candidates[1]</c>) <c>interp-prebuilt</c> browser build unmeasured (<c>produced</c> false with
    /// its reason, so it has no c) and which still validates, When <c>vehicles decide</c> runs on it, first with an
    /// <c>--out</c> where no file is, then with an <c>--out</c> that holds an earlier record, Then each run exits 1 with no
    /// parse error, stdout is exactly that one problem line, and nothing is written: the first <c>--out</c>'s folder stays
    /// empty and the earlier record keeps its bytes and stays the one file of its folder. The rule-level rows, the cost-tied
    /// candidate without Brotli bytes among them, are <c>DecisionRuleTests.AReportTheRuleCannotDecideGivesItsProblemsAndNoRecord</c>.
    /// </summary>
    [Fact]
    public void AReportTheRuleCannotDecideExitsOneAndWritesNothing()
    {
        const string fixtureCase = "cheapest-wins";
        var report = ReadObject(ReportPath(fixtureCase));
        var candidates = Assert.IsType<JsonArray>(report["candidates"]);
        Assert.Equal(RealCandidates, candidates.Select(entry => Text(entry?["candidate"])).ToArray());
        foreach (var candidate in candidates)
        {
            Assert.Equal(
                Modes.Select(mode => $"{mode} Qualified").ToArray(),
                Assert.IsType<JsonArray>(candidate?["statuses"]).Select(status => $"{Text(status?["mode"])} {Text(status?["status"])}").ToArray());
        }

        Unmeasure(report, 1, "interp-prebuilt");
        using var work = TempDirectories.Create("vehicles-decide-undecidable");
        var copy = work.Combine("undecidable.report.json");
        File.WriteAllText(copy, report.ToJsonString(Indented) + "\n", new UTF8Encoding(false));
        var problems = SelectionReportValidator.ValidateUtf8(File.ReadAllBytes(copy));
        Assert.True(
            problems.Count == 0,
            $"the copy of {fixtureCase} with jolt's interp-prebuilt unmeasured should validate, so that only the rule refuses it; it has:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
        const string expected =
            "candidates[1].browser: has no interp-prebuilt stepCost meanMicros for chromium-worker at 1 vehicle, which the decision rule compares between Qualified candidates\n";

        var absentFolder = Directory.CreateDirectory(work.Combine("absent")).FullName;
        var first = Decide(copy, Path.Combine(absentFolder, "decision.json"));

        Assert.True(first.Exit == 1, Log($"vehicles decide on {fixtureCase} with jolt's interp-prebuilt unmeasured, no file at --out", first.Exit, 1, first.Stdout, first.Stderr));
        Assert.DoesNotContain(UnknownArgument, first.Stderr, StringComparison.Ordinal);
        Assert.Equal(expected, first.Stdout);
        Assert.True(
            Directory.GetFileSystemEntries(absentFolder).Length == 0,
            $"vehicles decide on a report it cannot decide wrote {string.Join(", ", Directory.GetFileSystemEntries(absentFolder))}; it must write nothing");

        var existingFolder = Directory.CreateDirectory(work.Combine("existing")).FullName;
        var existing = Path.Combine(existingFolder, "decision.json");
        File.WriteAllBytes(existing, PreviousRecord);
        var second = Decide(copy, existing);

        Assert.True(second.Exit == 1, Log($"vehicles decide on {fixtureCase} with jolt's interp-prebuilt unmeasured, a record at --out", second.Exit, 1, second.Stdout, second.Stderr));
        Assert.DoesNotContain(UnknownArgument, second.Stderr, StringComparison.Ordinal);
        Assert.Equal(expected, second.Stdout);
        Assert.Equal(PreviousRecord, File.ReadAllBytes(existing));
        Assert.Equal([existing], Directory.GetFileSystemEntries(existingFolder));
    }

    /// <summary>
    /// contracts/decision-record.md, rule step 2: "Bepu's status in m is Diverged (so every reason is <c>RecordDiverged</c>
    /// or <c>ResetDiverged</c>, and every server-side check passed)", which holds because validation holds each status to
    /// all its reasons (contracts/selection-report.md, What <c>validate-report</c> checks: the reasons in FR-037's row
    /// order). Given a copy of the committed fixture report <c>nonexact-bepu</c>, Bepu Diverged in every mode, with a
    /// <c>BehaviorCheckFailed</c> reason appended after the reasons of each of Bepu's Diverged statuses, so its status in
    /// every mode would be Failed, When <c>vehicles decide</c> runs on it, first with an <c>--out</c> where no file is, then
    /// with an <c>--out</c> that holds an earlier record, Then each run exits 1 with no parse error, stdout is exactly the
    /// three reason-order problem lines, one per mode, and nothing is written: the first <c>--out</c>'s folder stays empty
    /// and the earlier record keeps its bytes and stays the one file of its folder. Before this rule the copy validated and
    /// decided NonExact Bepu in every mode.
    /// </summary>
    [Fact]
    public void ADivergedStatusWithAFailedCheckIsRefusedAndWritesNothing()
    {
        const string fixtureCase = "nonexact-bepu";
        var report = ReadObject(ReportPath(fixtureCase));
        var bepu = Assert.IsType<JsonArray>(report["candidates"])[0]!;
        Assert.Equal("bepu", Text(bepu["candidate"]));
        var statuses = Assert.IsType<JsonArray>(bepu["statuses"]);
        Assert.Equal(Modes.Select(mode => $"{mode} Diverged").ToArray(), statuses.Select(status => $"{Text(status?["mode"])} {Text(status?["status"])}").ToArray());
        foreach (var status in statuses)
        {
            Assert.IsType<JsonArray>(status?["reasons"]).Add(new JsonObject
            {
                ["code"] = "BehaviorCheckFailed",
                ["details"] = new JsonObject
                {
                    ["scenario"] = "US1.2",
                    ["measured"] = new JsonObject { ["distanceFraction"] = 1.31 },
                    ["bound"] = new JsonObject { ["maxDistanceFraction"] = 1.2 },
                },
            });
        }

        using var work = TempDirectories.Create("vehicles-decide-out-of-order");
        var copy = work.Combine("out-of-order.report.json");
        File.WriteAllText(copy, report.ToJsonString(Indented) + "\n", new UTF8Encoding(false));
        const string expected =
            "candidates[0].statuses[0].reasons[1].code: is BehaviorCheckFailed, which FR-037's table lists before RecordDiverged (reasons[0]); reasons are in the table's row order\n"
            + "candidates[0].statuses[1].reasons[1].code: is BehaviorCheckFailed, which FR-037's table lists before RecordDiverged (reasons[0]); reasons are in the table's row order\n"
            + "candidates[0].statuses[2].reasons[2].code: is BehaviorCheckFailed, which FR-037's table lists before ResetDiverged (reasons[1]); reasons are in the table's row order\n";

        var absentFolder = Directory.CreateDirectory(work.Combine("absent")).FullName;
        var first = Decide(copy, Path.Combine(absentFolder, "decision.json"));

        Assert.True(first.Exit == 1, Log($"vehicles decide on {fixtureCase} with a BehaviorCheckFailed after Bepu's reasons, no file at --out", first.Exit, 1, first.Stdout, first.Stderr));
        Assert.DoesNotContain(UnknownArgument, first.Stderr, StringComparison.Ordinal);
        Assert.Equal(expected, first.Stdout);
        Assert.True(
            Directory.GetFileSystemEntries(absentFolder).Length == 0,
            $"vehicles decide on a report whose reasons are out of order wrote {string.Join(", ", Directory.GetFileSystemEntries(absentFolder))}; it must write nothing");

        var existingFolder = Directory.CreateDirectory(work.Combine("existing")).FullName;
        var existing = Path.Combine(existingFolder, "decision.json");
        File.WriteAllBytes(existing, PreviousRecord);
        var second = Decide(copy, existing);

        Assert.True(second.Exit == 1, Log($"vehicles decide on {fixtureCase} with a BehaviorCheckFailed after Bepu's reasons, a record at --out", second.Exit, 1, second.Stdout, second.Stderr));
        Assert.DoesNotContain(UnknownArgument, second.Stderr, StringComparison.Ordinal);
        Assert.Equal(expected, second.Stdout);
        Assert.Equal(PreviousRecord, File.ReadAllBytes(existing));
        Assert.Equal([existing], Directory.GetFileSystemEntries(existingFolder));
    }

    /// <summary>
    /// contracts/decision-record.md: "a lone qualifier wins without its numbers" (rule step 1: the cost band compares c
    /// "between Qualified candidates", so one qualifier is the cost-tied set alone). Given a copy of the committed fixture
    /// report <c>one-qualified</c>, whose one Qualified candidate in every mode is Jolt, with every browser build of Jolt's
    /// unmeasured (<c>produced</c> false with its reason, so it has no c and no d), which still validates, When
    /// <c>vehicles decide</c> runs on it, Then it exits 0, stdout is <c>&lt;mode&gt;: BitExact jolt</c> for each mode and
    /// <c>decision: unconditional; provisional: no</c>, and in each mode the record's reasoning is the Qualified branch with
    /// <c>qualified</c> and <c>costTied</c> Jolt alone, <c>lowestCost</c> Jolt with a null <c>meanMicros</c>, no Brotli band,
    /// and exactly the steps <c>Qualified: jolt</c>, <c>jolt is the one qualifier, so the cost-tied set holds jolt
    /// alone</c>, <c>jolt wins</c>.
    /// </summary>
    [Fact]
    public void ALoneQualifierWinsWithoutItsNumbers()
    {
        const string fixtureCase = "one-qualified";
        var report = ReadObject(ReportPath(fixtureCase));
        var candidates = Assert.IsType<JsonArray>(report["candidates"]);
        Assert.Equal(RealCandidates, candidates.Select(entry => Text(entry?["candidate"])).ToArray());
        foreach (var mode in Modes)
        {
            Assert.Equal(
                ["jolt"],
                candidates.Where(candidate => Assert.IsType<JsonArray>(candidate?["statuses"]).Any(status => Text(status?["mode"]) == mode && Text(status?["status"]) == "Qualified"))
                    .Select(candidate => Text(candidate?["candidate"]))
                    .ToArray());
            Unmeasure(report, 1, mode);
        }

        using var work = TempDirectories.Create("vehicles-decide-lone-qualifier");
        var copy = work.Combine("lone-qualifier.report.json");
        File.WriteAllText(copy, report.ToJsonString(Indented) + "\n", new UTF8Encoding(false));
        var problems = SelectionReportValidator.ValidateUtf8(File.ReadAllBytes(copy));
        Assert.True(
            problems.Count == 0,
            $"the copy of {fixtureCase} with jolt unmeasured should validate; it has:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
        var output = work.Combine("decision.json");

        var (exit, stdout, stderr) = Decide(copy, output);

        Assert.True(exit == 0, Log($"vehicles decide on {fixtureCase} with jolt unmeasured", exit, 0, stdout, stderr));
        Assert.DoesNotContain(UnknownArgument, stderr, StringComparison.Ordinal);
        Assert.Equal(
            "interp-prebuilt: BitExact jolt\ninterp-relinked: BitExact jolt\naot: BitExact jolt\ndecision: unconditional; provisional: no\n",
            stdout);
        var record = ReadObject(output);
        var reasoning = Assert.IsType<JsonArray>(record["reasoning"]);
        Assert.Equal(Modes, reasoning.Select(entry => Text(entry?["mode"])).ToArray());
        foreach (var entry in reasoning)
        {
            var mode = Text(entry?["mode"]);
            Assert.Equal("qualified", Text(entry?["branch"]));
            Assert.Equal(["jolt"], Assert.IsType<JsonArray>(entry?["qualified"]).Select(Text).ToArray());
            Assert.Equal(["jolt"], Assert.IsType<JsonArray>(entry?["costTied"]).Select(Text).ToArray());
            var lowestCost = Assert.IsType<JsonObject>(entry?["lowestCost"]);
            Assert.Equal("jolt", Text(lowestCost["candidate"]));
            Assert.True(lowestCost.ContainsKey("meanMicros") && lowestCost["meanMicros"] is null, $"{mode}: lowestCost.meanMicros should be null, since jolt has no c; it is {lowestCost["meanMicros"]?.ToJsonString() ?? "absent"}");
            Assert.True(entry?["lowestBrotli"] is null, $"{mode}: lowestBrotli should be null; it is {entry?["lowestBrotli"]?.ToJsonString()}");
            Assert.True(entry?["brotliTied"] is null, $"{mode}: brotliTied should be null; it is {entry?["brotliTied"]?.ToJsonString()}");
            Assert.Equal(
                ["Qualified: jolt", "jolt is the one qualifier, so the cost-tied set holds jolt alone", "jolt wins"],
                Assert.IsType<JsonArray>(entry?["steps"]).Select(Text).ToArray());
        }
    }

    /// <summary>
    /// contracts/decision-record.md: "A report the rule cannot decide fails as a report that fails validation does (exit 1,
    /// its <c>path: problem</c> lines, nothing written): [...] a lowest value L whose threshold (1 + band) × L is outside
    /// <c>System.Decimal</c>'s range (<c>candidates[i].browser: has &lt;mode&gt; stepCost meanMicros for chromium-worker at 1
    /// vehicle &lt;value&gt;, which the decision rule cannot compare: (1 + tieBand) × it is outside System.Decimal's
    /// range</c>) [...] The rule never guesses a value a measurement did not give, and never throws." Given a copy of the
    /// committed fixture report <c>cost-100-110</c>, whose Bepu (<c>candidates[0]</c>) and Jolt (<c>candidates[1]</c>) are
    /// Qualified in every mode, with both their <c>aot</c> Chromium Worker 1-vehicle <c>meanMicros</c> at 7.9e28, which is
    /// inside <c>System.Decimal</c>'s range while 1.1 × it is not, and which still validates, When <c>vehicles decide</c>
    /// runs on it, first with an <c>--out</c> where no file is, then with an <c>--out</c> that holds an earlier record, Then
    /// each run exits 1, stdout is exactly that one problem line naming Bepu, the first at the lowest value, stderr holds no
    /// exception and no parse error, and nothing is written: the first <c>--out</c>'s folder stays empty and the earlier
    /// record keeps its bytes. The rule-level rows, a value below 0 or outside the range among them, are
    /// <c>DecisionRuleTests.AValueTheRuleCannotCompareGivesItsProblemsAndNoRecord</c>.
    /// </summary>
    [Fact]
    public void AValueTheRuleCannotCompareExitsOneAndWritesNothing()
    {
        const string fixtureCase = "cost-100-110";
        var report = ReadObject(ReportPath(fixtureCase));
        var candidates = Assert.IsType<JsonArray>(report["candidates"]);
        Assert.Equal(RealCandidates, candidates.Select(entry => Text(entry?["candidate"])).ToArray());
        foreach (var index in new[] { 0, 1 })
        {
            Assert.Equal(
                Modes.Select(mode => $"{mode} Qualified").ToArray(),
                Assert.IsType<JsonArray>(candidates[index]?["statuses"]).Select(status => $"{Text(status?["mode"])} {Text(status?["status"])}").ToArray());
            var aot = Assert.Single(Assert.IsType<JsonArray>(candidates[index]?["browser"]).OfType<JsonObject>(), entry => Text(entry["mode"]) == "aot");
            var cost = Assert.Single(
                Assert.IsType<JsonArray>(aot["stepCost"]).OfType<JsonObject>(),
                entry => Text(entry["runtime"]) == "chromium-worker" && Text(entry["vehicles"]) == "1");
            cost["meanMicros"] = JsonNode.Parse("7.9e28");
        }

        using var work = TempDirectories.Create("vehicles-decide-uncomparable");
        var copy = work.Combine("uncomparable.report.json");
        File.WriteAllText(copy, report.ToJsonString(Indented) + "\n", new UTF8Encoding(false));
        var problems = SelectionReportValidator.ValidateUtf8(File.ReadAllBytes(copy));
        Assert.True(
            problems.Count == 0,
            $"the copy of {fixtureCase} with both aot costs at 7.9e28 should validate, so that only the rule refuses it; it has:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
        const string expected =
            "candidates[0].browser: has aot stepCost meanMicros for chromium-worker at 1 vehicle 7.9e28, which the decision rule cannot compare: (1 + tieBand) × it is outside System.Decimal's range\n";

        var absentFolder = Directory.CreateDirectory(work.Combine("absent")).FullName;
        var first = Decide(copy, Path.Combine(absentFolder, "decision.json"));

        Assert.True(first.Exit == 1, Log($"vehicles decide on {fixtureCase} with both aot costs at 7.9e28, no file at --out", first.Exit, 1, first.Stdout, first.Stderr));
        Assert.DoesNotContain("Exception", first.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(UnknownArgument, first.Stderr, StringComparison.Ordinal);
        Assert.Equal(expected, first.Stdout);
        Assert.True(
            Directory.GetFileSystemEntries(absentFolder).Length == 0,
            $"vehicles decide on a report it cannot compare wrote {string.Join(", ", Directory.GetFileSystemEntries(absentFolder))}; it must write nothing");

        var existingFolder = Directory.CreateDirectory(work.Combine("existing")).FullName;
        var existing = Path.Combine(existingFolder, "decision.json");
        File.WriteAllBytes(existing, PreviousRecord);
        var second = Decide(copy, existing);

        Assert.True(second.Exit == 1, Log($"vehicles decide on {fixtureCase} with both aot costs at 7.9e28, a record at --out", second.Exit, 1, second.Stdout, second.Stderr));
        Assert.DoesNotContain("Exception", second.Stderr, StringComparison.Ordinal);
        Assert.Equal(expected, second.Stdout);
        Assert.Equal(PreviousRecord, File.ReadAllBytes(existing));
        Assert.Equal([existing], Directory.GetFileSystemEntries(existingFolder));
    }

    /// <summary>
    /// tasks.md T100's "The rule's lines for [...] a value outside the range are tested at the rule only, since a valid
    /// report under T106 cannot hold them", and contracts/selection-report.md's rule that every measurement is a number from
    /// 0 to System.Decimal's largest value (Phase 6 review). Given a copy of the committed fixture report
    /// <c>cheapest-wins</c> with Bepu's (<c>candidates[0]</c>) <c>interp-prebuilt</c> Chromium Worker 1-vehicle
    /// <c>meanMicros</c>, the cost c the rule compares, at the row's value (1e30, above System.Decimal's range, or 1e400,
    /// which is not even a finite double), When <c>vehicles select validate-report</c> and then <c>vehicles decide</c> run
    /// on it, Then validation fails with exactly the line <c>candidates[0].browser[0].stepCost[0].meanMicros: is &lt;value&gt;;
    /// must be at most 79228162514264337593543950335</c>, <c>validate-report</c> exits 1 printing it, and <c>vehicles
    /// decide</c> exits 1 printing exactly that line, not the rule's <c>cannot compare</c> line, with no exception and no
    /// parse error on stderr and nothing written at <c>--out</c>.
    /// </summary>
    [Theory]
    [InlineData("1e30")]
    [InlineData("1e400")]
    public void ACostOutsideSystemDecimalsRangeFailsValidationBeforeTheRule(string value)
    {
        const string fixtureCase = "cheapest-wins";
        var report = ReadObject(ReportPath(fixtureCase));
        var bepu = Assert.IsType<JsonObject>(report["candidates"]?[0]);
        Assert.Equal("bepu", Text(bepu["candidate"]));
        var prebuilt = Assert.IsType<JsonObject>(bepu["browser"]?[0]);
        Assert.Equal("interp-prebuilt", Text(prebuilt["mode"]));
        var cost = Assert.IsType<JsonObject>(prebuilt["stepCost"]?[0]);
        Assert.Equal(("chromium-worker", "1"), (Text(cost["runtime"]), Text(cost["vehicles"])));
        cost["meanMicros"] = JsonNode.Parse(value);

        using var work = TempDirectories.Create("vehicles-decide-outside-decimal");
        var copy = work.Combine("outside-decimal.report.json");
        File.WriteAllText(copy, report.ToJsonString(Indented) + "\n", new UTF8Encoding(false));
        var expected = $"candidates[0].browser[0].stepCost[0].meanMicros: is {value}; must be at most 79228162514264337593543950335";
        Assert.Equal([expected], SelectionReportValidator.ValidateUtf8(File.ReadAllBytes(copy)));

        var (validateExit, validateStdout, validateStderr) = SimcoreCli.Run("vehicles", "select", "validate-report", copy);
        Assert.True(validateExit == 1, Log($"vehicles select validate-report on {fixtureCase} with a cost of {value}", validateExit, 1, validateStdout, validateStderr));
        Assert.Equal(expected + "\n", validateStdout);

        var outFolder = Directory.CreateDirectory(work.Combine("out")).FullName;
        var (exit, stdout, stderr) = Decide(copy, Path.Combine(outFolder, "decision.json"));

        Assert.True(exit == 1, Log($"vehicles decide on {fixtureCase} with a cost of {value}", exit, 1, stdout, stderr));
        Assert.DoesNotContain("Exception", stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(UnknownArgument, stderr, StringComparison.Ordinal);
        Assert.Equal(expected + "\n", stdout);
        Assert.True(
            Directory.GetFileSystemEntries(outFolder).Length == 0,
            $"vehicles decide on a report that fails validation wrote {string.Join(", ", Directory.GetFileSystemEntries(outFolder))}; it must write nothing");
    }

    /// <summary>
    /// Leaves <paramref name="mode"/>'s browser build of <c>candidates[<paramref name="candidate"/>]</c> unmeasured: its
    /// browser entry for the mode is replaced by <c>produced</c> false with a reason and null measurements, an unmeasured
    /// mode (contracts/selection-report.md: "A mode or candidate that could not be measured has <c>produced: false</c> and
    /// its reason"), so it has no step cost and no download.
    /// </summary>
    private static void Unmeasure(JsonObject report, int candidate, string mode)
    {
        var browser = Assert.IsType<JsonArray>(report["candidates"]?[candidate]?["browser"]);
        var index = browser.Select((entry, i) => (entry, i)).Single(pair => Text(pair.entry?["mode"]) == mode).i;
        browser[index] = new JsonObject
        {
            ["mode"] = mode,
            ["produced"] = false,
            ["reason"] = "the browser build of this mode was not produced for this test",
            ["download"] = null,
            ["startup"] = null,
            ["stepCost"] = null,
        };
    }

    /// <summary>
    /// Leaves every mode of <paramref name="entry"/>'s browser build unmeasured, as <see cref="Unmeasure"/> leaves one: each
    /// mode's <c>browser[]</c> entry <c>produced</c> false with a reason, <c>download</c> and <c>startup</c> null and
    /// <c>stepCost</c> empty, so the entry holds no step cost and no download in any mode.
    /// </summary>
    private static void UnmeasureEveryMode(JsonObject entry)
    {
        entry["browser"] = new JsonArray([.. Modes.Select(mode => (JsonNode)new JsonObject
        {
            ["mode"] = mode,
            ["produced"] = false,
            ["reason"] = "the browser build of this mode was not measured for this test",
            ["download"] = null,
            ["startup"] = null,
            ["stepCost"] = new JsonArray(),
        })]);
    }

    /// <summary>One mode's entry of the record's <c>outcomes</c>.</summary>
    private sealed record ModeOutcome(string Mode, string Outcome, string? Winner);

    /// <summary>Runs <c>simcore vehicles decide --report &lt;report&gt; --out &lt;output&gt;</c> in process.</summary>
    private static (int Exit, string Stdout, string Stderr) Decide(string report, string output) =>
        SimcoreCli.Run("vehicles", "decide", "--report", report, "--out", output);

    /// <summary>The record's <c>outcomes</c>, in its order.</summary>
    private static ModeOutcome[] RecordOutcomes(JsonObject record)
    {
        var outcomes = Assert.IsType<JsonArray>(record["outcomes"]);
        return
        [
            .. outcomes.Select(entry => new ModeOutcome(
                Text(entry?["mode"]),
                Text(entry?["outcome"]),
                entry?["winner"] is { } winner ? Text(winner) : null)),
        ];
    }

    /// <summary>The outcomes as the command prints them: <c>&lt;mode&gt;: &lt;outcome&gt; &lt;winner|-&gt;</c>.</summary>
    private static string[] ModeLines(IEnumerable<ModeOutcome> outcomes) =>
        [.. outcomes.Select(entry => $"{entry.Mode}: {entry.Outcome} {entry.Winner ?? "-"}")];

    /// <summary>The summary line the record gives: <c>decision: &lt;conditional|unconditional&gt;; provisional: &lt;yes|no&gt;</c>.</summary>
    private static string SummaryLine(JsonObject record)
    {
        var conditional = record["conditional"]?.GetValueKind() == JsonValueKind.True;
        var provisional = record["provisional"] is not null;
        return $"decision: {(conditional ? "conditional" : "unconditional")}; provisional: {(provisional ? "yes" : "no")}";
    }

    /// <summary>
    /// The row's Given for <see cref="FixturesFlagDecidesOverTheFixturePair"/>: the report's <c>fixtures</c> are
    /// <c>fixture</c>, Qualified in every mode, and <c>fixture-perturbed</c>, Diverged in every mode.
    /// </summary>
    private static void AssertTheFixturePairIsQualifiedAndDiverged(string fixtureCase, JsonObject report)
    {
        var fixtures = Assert.IsType<JsonArray>(report["fixtures"]);
        Assert.Equal(["fixture", "fixture-perturbed"], fixtures.Select(entry => Text(entry?["candidate"])).ToArray());
        string[] Statuses(JsonNode? entry) =>
            [.. Assert.IsType<JsonArray>(entry?["statuses"]).Select(status => $"{Text(status?["mode"])} {Text(status?["status"])}")];
        Assert.True(
            Statuses(fixtures[0]).SequenceEqual(Modes.Select(mode => $"{mode} Qualified"), StringComparer.Ordinal),
            $"{fixtureCase}.report.json's fixture should be Qualified in every mode, as a selection run gives it; it is {string.Join(", ", Statuses(fixtures[0]))}");
        Assert.True(
            Statuses(fixtures[1]).SequenceEqual(Modes.Select(mode => $"{mode} Diverged"), StringComparer.Ordinal),
            $"{fixtureCase}.report.json's fixture-perturbed should be Diverged in every mode, as a selection run gives it; it is {string.Join(", ", Statuses(fixtures[1]))}");
    }

    /// <summary>
    /// <see cref="FixturesFlagDecidesOverTheFixturePair"/>'s change to <paramref name="report"/>, then its Given: with
    /// <see cref="FixturePairUnmeasured"/>, every mode of both fixtures is unmeasured (<see cref="UnmeasureEveryMode"/>); with
    /// <see cref="FixtureDivergedInAot"/>,
    /// <c>fixture</c> is Qualified in the two interpreted modes and Diverged in <c>aot</c> with only <c>RecordDiverged</c>
    /// reasons, no real candidate is Qualified in any mode, and Bepu is Diverged in every mode.
    /// </summary>
    private static void ChangeTheFixturePair(string fixtureCase, JsonObject report, string change)
    {
        var fixtures = Assert.IsType<JsonArray>(report["fixtures"]);
        switch (change)
        {
            case FixturePairUnmeasured:
                foreach (var entry in fixtures)
                {
                    var browser = Assert.IsType<JsonArray>(entry?["browser"]);
                    Assert.True(
                        browser.Any(mode => mode?["produced"]?.GetValueKind() == JsonValueKind.True),
                        $"{fixtureCase}.report.json's {Text(entry?["candidate"])} should hold browser numbers to leave unmeasured");
                    UnmeasureEveryMode(Assert.IsType<JsonObject>(entry));
                }

                Assert.All(fixtures, entry => Assert.All(
                    Assert.IsType<JsonArray>(entry?["browser"]),
                    mode => Assert.Equal(JsonValueKind.False, mode?["produced"]?.GetValueKind())));
                break;

            case FixtureDivergedInAot:
                {
                    var statuses = Assert.IsType<JsonArray>(fixtures[0]?["statuses"]);
                    var aot = statuses.Select((status, i) => (status, i)).Single(pair => Text(pair.status?["mode"]) == "aot").i;
                    statuses[aot] = Assert.Single(Assert.IsType<JsonArray>(fixtures[1]?["statuses"]), status => Text(status?["mode"]) == "aot")!.DeepClone();
                    Assert.Equal(
                        ["interp-prebuilt Qualified", "interp-relinked Qualified", "aot Diverged"],
                        statuses.Select(status => $"{Text(status?["mode"])} {Text(status?["status"])}").ToArray());
                    Assert.All(Assert.IsType<JsonArray>(statuses[aot]?["reasons"]), reason => Assert.Equal("RecordDiverged", Text(reason?["code"])));
                    foreach (var candidate in Assert.IsType<JsonArray>(report["candidates"]))
                    {
                        Assert.All(Assert.IsType<JsonArray>(candidate?["statuses"]), status => Assert.NotEqual("Qualified", Text(status?["status"])));
                    }

                    var bepu = Assert.Single(Assert.IsType<JsonArray>(report["candidates"]), candidate => Text(candidate?["candidate"]) == "bepu");
                    Assert.All(Assert.IsType<JsonArray>(bepu?["statuses"]), status => Assert.Equal("Diverged", Text(status?["status"])));
                    break;
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(change), change, "Unknown change.");
        }
    }

    /// <summary>The valid report's bytes with the row's defect.</summary>
    private static byte[] WithDefect(string defect, byte[] valid)
    {
        var text = Encoding.UTF8.GetString(valid);
        if (defect == "not JSON")
        {
            return Encoding.UTF8.GetBytes(text[..(text.Length / 2)]);
        }

        var report = JsonNode.Parse(text)!.AsObject();
        switch (defect)
        {
            case "a candidate without its last mode's status":
                Assert.IsType<JsonArray>(report["candidates"]?[0]?["statuses"]).RemoveAt(Modes.Length - 1);
                break;

            case "no fingerprint":
                Assert.True(report.Remove("fingerprint"), $"{ValidCase}.report.json should hold a fingerprint");
                break;

            case "the fixtures out of order":
                {
                    var fixtures = Assert.IsType<JsonArray>(report["fixtures"]);
                    var first = fixtures[0];
                    fixtures.RemoveAt(0);
                    fixtures.Add(first);
                    break;
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(defect), defect, "Unknown defect.");
        }

        return Encoding.UTF8.GetBytes(report.ToJsonString(Indented) + "\n");
    }

    /// <summary>Writes <paramref name="report"/> followed by spaces to one byte past the selection report's limit.</summary>
    private static void WritePaddedPastTheLimit(string path, byte[] report)
    {
        Assert.True(report.Length < SelectionReportValidator.MaxFileLength, $"{ValidCase}.report.json should be under the limit it is padded past");
        var padding = new byte[SelectionReportValidator.MaxFileLength + 1 - report.Length];
        Array.Fill(padding, (byte)' ');
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        stream.Write(report);
        stream.Write(padding);
    }

    /// <summary>A missing required option: its name and "required", from the option's declaration, on stderr.</summary>
    private static void AssertRequired(string stderr, string option)
    {
        Assert.Contains(option, stderr, StringComparison.Ordinal);
        Assert.Contains("required", stderr, StringComparison.Ordinal);
    }

    /// <summary>An unreadable input: a <c>vehicles decide: </c> line on stderr naming the file.</summary>
    private static void AssertRefusedNaming(string stderr, string path) =>
        Assert.True(
            stderr.Split('\n').Any(line => line.StartsWith(RefusalPrefix, StringComparison.Ordinal) && line.Contains(path, StringComparison.Ordinal)),
            $"stderr should hold a \"{RefusalPrefix}\" line naming {path}; it is: {stderr}");

    /// <summary>
    /// An <c>--out</c> that cannot be written: a <c>vehicles decide: --out &lt;path&gt;: the file cannot be written (</c>
    /// line on stderr (contracts/decision-record.md#exit-codes-and-output).
    /// </summary>
    private static void AssertCannotBeWritten(string stderr, string path)
    {
        var prefix = $"{RefusalPrefix}--out {path}: the file cannot be written (";
        Assert.True(
            stderr.Split('\n').Any(line => line.StartsWith(prefix, StringComparison.Ordinal) && line.EndsWith(')')),
            $"stderr should hold a line starting \"{prefix}\" and ending with its reason; it is: {stderr}");
    }

    /// <summary>The committed fixture report's path, relative to the repository root.</summary>
    private static string ReportRelative(string fixtureCase) => $"{FixtureReports}/{fixtureCase}.report.json";

    /// <summary>The committed fixture report's absolute path.</summary>
    private static string ReportPath(string fixtureCase) => RepoPaths.Combine(Split(ReportRelative(fixtureCase)));

    /// <summary>A JSON object file, read only.</summary>
    private static JsonObject ReadObject(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return Assert.IsType<JsonObject>(JsonNode.Parse(reader.ReadToEnd()));
    }

    /// <summary>Stdout's lines, without the final line feed's empty remainder.</summary>
    private static string[] StdoutLines(string stdout) =>
        (stdout.EndsWith('\n') ? stdout[..^1] : stdout).Split('\n');

    /// <summary>A JSON string's value, or the node's JSON (<c>null</c> for none), for comparisons and messages.</summary>
    private static string Text(JsonNode? node) =>
        node is null ? "null" : node.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : node.ToJsonString();

    private static string Log(string run, int exit, int expected, string stdout, string stderr) =>
        $"{run} exited {exit}, not {expected}; stdout: {stdout}; stderr: {stderr}";

    private static string[] Split(string relative) => relative.Split('/');
}
