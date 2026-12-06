using System.CommandLine;
using System.CommandLine.Parsing;
using System.Text;
using System.Text.RegularExpressions;
using MmoEngine.SimCore.Cli;
using MmoEngine.SimCore.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Cli;

/// <summary>
/// The slice-1 commands of specs/016-vehicle-physics-selection/quickstart.md are real (tasks.md T130). The eight
/// slice-1 sections (<see cref="SliceOneSections"/>) are <c>##</c> headings of the file; their bash lines, read through
/// the linked <see cref="QuickstartSections.BashLines"/>, give exactly the thirteen <c>simcore</c> command lines of
/// <see cref="ExpectedCommands"/>, in document order; each parses against the CLI's own command tree
/// (<see cref="Program.CreateRootCommand()"/>) with no errors and resolves to the command it names; every path the
/// sections name exists; and the documented refusal, <c>streams record --engine fixture --all</c> without
/// <c>--reason</c>, exits 2 and writes nothing.
/// </summary>
/// <remarks>
/// <para>
/// The section list is this test's own: 015's <see cref="QuickstartSections.SliceOne"/> and
/// <see cref="QuickstartSections.SliceTwo"/> name 015's quickstart sections and stay 015's. Slice 2's sections of this
/// quickstart (Jolt's build, the lock test, the agreement suite, the selection, the committed report, Rapier's fit,
/// the benchmarks and the workflow tests) are not read here.
/// </para>
/// <para>
/// A <c>simcore</c> command line is a bash line that names the CLI project. Its words are any leading environment
/// assignments, the launcher <c>dotnet run --project src/MmoEngine.SimCore.Cli</c> (with <c>-c Release</c> when the line
/// gives it), <c>--</c>, then the command's arguments. A path the sections name is a word of a bash line holding a
/// <c>/</c> and no shell variable, glob or option, a backticked span of the prose holding a <c>/</c> and no whitespace
/// or placeholder, or a relative Markdown link of the prose (resolved against the quickstart's folder, its fragment
/// dropped). Every block of the sections starts in the repository root and no line changes directory, so the bash and
/// backticked paths resolve against the root.
/// </para>
/// <para>
/// quickstart.md is opened read-only through <see cref="RepoPaths"/>. The refusal runs in process with <c>--out</c> set
/// to a fresh <see cref="TempDirectories"/> directory, so the test never writes under <c>simcore/</c>.
/// </para>
/// </remarks>
public sealed class QuickstartTests
{
    /// <summary>The CLI project every <c>simcore</c> command line runs.</summary>
    private const string CliProject = "src/MmoEngine.SimCore.Cli";

    /// <summary>The word that separates the launcher's words from the command's arguments.</summary>
    private const string ArgumentSeparator = "--";

    /// <summary>The line after a command that prints its exit code, whose comment documents that code.</summary>
    private const string EchoExitCode = "echo $?";

    /// <summary>The comment of the documented refusal (contracts/vehicles-cli.md, <c>streams record --engine</c>).</summary>
    private const string RefusalComment = "2: --reason is required";

    /// <summary>What <c>streams record</c> writes to stderr when <c>--reason</c> is missing (015's refusal, kept with <c>--engine</c>).</summary>
    private const string MissingReasonLine = "streams record: --reason is required: say why the expected hashes change";

    /// <summary>The index in <see cref="ExpectedCommands"/> of the documented refusal, <c>streams record --engine fixture --all</c>.</summary>
    private const int RefusalIndex = 10;

    /// <summary>The environment assignment every Bepu command line needs (quickstart.md, Prerequisites; research.md R8).</summary>
    private const string BepuVectorPin = "DOTNET_PreferredVectorBitWidth=128";

    /// <summary>The eight slice-1 <c>##</c> sections, in document order.</summary>
    private static readonly string[] SliceOneSections =
    [
        "Check the configurations",
        "Reproduce the vehicle test world",
        "Rewrite the golden fixtures",
        "Verify the committed streams",
        "Run the behavior checks",
        "Decide from the decision fixtures",
        "Classify a license input",
        "Regenerate an engine's streams",
    ];

    /// <summary>The launcher of a debug run: every word before <see cref="ArgumentSeparator"/>.</summary>
    private static readonly string[] Run = ["dotnet", "run", "--project", CliProject];

    /// <summary>The launcher of a release run.</summary>
    private static readonly string[] RunRelease = [.. Run, "-c", "Release"];

    /// <summary>The thirteen <c>simcore</c> command lines of <see cref="SliceOneSections"/>, in document order.</summary>
    private static readonly ExpectedCommand[] ExpectedCommands =
    [
        new([], Run, "config check", ["config", "check", "simcore/vehicles/config/default.json"]),
        new([], Run, "vehicles selection-config check", ["vehicles", "selection-config", "check", "simcore/vehicles/selection.json", "--profiles", "harness/profiles"]),
        new([], Run, "vehicles content generate", ["vehicles", "content", "generate", "--out", "simcore/vehicles/content/vehicle-world.mmcd"]),
        new([], Run, "golden write", ["golden", "write", "--dir", "simcore/golden"]),
        new([], Run, "streams verify", ["streams", "verify"]),
        new([], Run, "streams verify", ["streams", "verify", "--engine", "fixture"]),
        new([BepuVectorPin], Run, "streams verify", ["streams", "verify", "--engine", "bepu"]),
        new([], RunRelease, "vehicles checks", ["vehicles", "checks", "--engine", "fixture"]),
        new([], Run, "vehicles decide", ["vehicles", "decide", "--report", "simcore/vehicles/fixtures/decision/cost-100-110.report.json", "--out", "$OUT/cost-100-110.json"]),
        new([], Run, "vehicles license classify", ["vehicles", "license", "classify", "--inventory", "simcore/vehicles/fixtures/license/gpl-transitive.inventory.json"]),
        new([], Run, "streams record", ["streams", "record", "--engine", "fixture", "--all"]),
        new([], Run, "streams record", ["streams", "record", "--engine", "fixture", "--all", "--reason", "Explain why the expected hashes change"]),
        new([], Run, "streams verify", ["streams", "verify", "--engine", "fixture"]),
    ];

    /// <summary>
    /// Every distinct path the sections name, in document order, repository-relative (a link resolved against the
    /// quickstart's folder).
    /// </summary>
    private static readonly string[] ExpectedPaths =
    [
        CliProject,
        "simcore/vehicles/config/default.json",
        "simcore/vehicles/selection.json",
        "harness/profiles",
        "specs/016-vehicle-physics-selection/contracts/selection-config.md",
        "simcore/vehicles/content/vehicle-world.mmcd",
        "simcore/golden",
        "specs/016-vehicle-physics-selection/contracts/vehicles-cli.md",
        "simcore/vehicles/fixtures/decision/cost-100-110.report.json",
        "simcore/vehicles/fixtures/decision/cost-100-110.expected.json",
        "specs/016-vehicle-physics-selection/contracts/decision-record.md",
        "simcore/vehicles/fixtures/decision/",
        "simcore/vehicles/fixtures/license/gpl-transitive.inventory.json",
        "specs/016-vehicle-physics-selection/contracts/license-scan.md",
        "simcore/vehicles/streams/fixture/REGENERATIONS.md",
        "simcore/vehicles/streams/",
        "simcore/streams/",
    ];

    /// <summary>The quickstart's folder, repository-relative, against which its relative links resolve.</summary>
    private static readonly string[] QuickstartFolder = ["specs", "016-vehicle-physics-selection"];

    [Fact]
    public void EverySliceOneQuickstartCommandParses()
    {
        var markdown = RepoPaths.ReadAllText([.. QuickstartFolder, "quickstart.md"]).ReplaceLineEndings("\n");

        // Then, sections: each slice-1 heading is a ## heading of the file, outside its fenced blocks.
        var headings = QuickstartSections.Headings(markdown);
        var missing = SliceOneSections.Where(section => !headings.Any(heading => heading.Heading == section)).ToArray();
        Assert.True(missing.Length == 0, $"quickstart.md has no ## heading for: {string.Join(", ", missing)}");

        // When: every simcore command line of the sections is collected, in document order.
        var lines = SliceOneSections.SelectMany(section => QuickstartSections.BashLines(markdown, section).Select(line => (Section: section, Line: line))).ToArray();
        var commands = Collect(lines);

        // Then, line count: exactly the thirteen commands, each as the list gives it.
        Assert.True(
            commands.Count == ExpectedCommands.Length,
            $"quickstart.md's slice-1 sections give {commands.Count} simcore command lines, expected {ExpectedCommands.Length}:\n{string.Join('\n', commands.Select(c => c.Describe()))}");
        for (var i = 0; i < ExpectedCommands.Length; i++)
        {
            var expected = ExpectedCommands[i];
            var actual = commands[i];
            Assert.True(
                expected.Environment.SequenceEqual(actual.Environment, StringComparer.Ordinal)
                    && expected.Launcher.SequenceEqual(actual.Launcher, StringComparer.Ordinal)
                    && expected.Arguments.SequenceEqual(actual.Arguments, StringComparer.Ordinal),
                $"simcore command line {i} is {actual.Describe()}, expected {expected.Describe()}");
        }

        // Then, the Bepu pin: every Bepu command line sets the vector pin, and no other line does.
        foreach (var command in commands)
        {
            var bepu = command.Arguments.Contains("bepu", StringComparer.Ordinal);
            Assert.True(
                bepu == command.Environment.Contains(BepuVectorPin, StringComparer.Ordinal),
                $"{command.Describe()}: a Bepu command line sets {BepuVectorPin}, and only a Bepu one does");
        }

        // Then, refusal: exactly one command is followed by the refusal's exit-code comment, and it is the documented one.
        var refusals = commands.Select((command, index) => (command, index)).Where(c => c.command.ExitComment == RefusalComment).ToArray();
        Assert.True(
            refusals.Length == 1 && refusals[0].index == RefusalIndex,
            $"the comment '# {RefusalComment}' should follow exactly command {RefusalIndex}, found it after [{string.Join(", ", refusals.Select(r => r.index))}]");

        // Then, parsing: every command parses with no errors and resolves to the command it names.
        var root = Program.CreateRootCommand();
        for (var i = 0; i < commands.Count; i++)
        {
            var arguments = commands[i].Arguments;
            var line = string.Join(' ', arguments);
            var parse = root.Parse(arguments);
            Assert.True(parse.Errors.Count == 0, $"simcore {line}: {string.Join("; ", parse.Errors.Select(e => e.Message))}");
            var resolved = CommandPath(parse.CommandResult);
            Assert.True(
                resolved == ExpectedCommands[i].Command,
                $"simcore {line} resolved to '{resolved}', expected '{ExpectedCommands[i].Command}'");
        }

        // Then, paths: every path the sections name exists, and they are exactly the documented ones.
        var paths = SectionPaths(markdown, headings, lines);
        var absent = paths.Where(path => !Exists(path)).ToArray();
        Assert.True(absent.Length == 0, $"quickstart.md's slice-1 sections name paths that do not exist: {string.Join(", ", absent)}");
        Assert.Equal(ExpectedPaths, paths);

        // Then, the refusal: without --reason, streams record --engine fixture --all exits 2 and writes nothing.
        using var output = TempDirectories.Create("vehicles-quickstart-refusal");
        string[] refusal = [.. commands[RefusalIndex].Arguments, "--out", output.Path];

        var (exit, stdout, stderr) = SimcoreCli.Run(refusal);

        Assert.True(exit == 2, $"simcore {string.Join(' ', refusal)} exited {exit}, expected 2; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(string.Empty, stdout);
        Assert.Equal(MissingReasonLine + "\n", stderr);
        Assert.Empty(Directory.EnumerateFileSystemEntries(output.Path));
    }

    /// <summary>
    /// The <c>simcore</c> command lines of <paramref name="lines"/>: each bash line that names <see cref="CliProject"/>,
    /// split into its environment assignments, its launcher and its arguments, with the comment of an
    /// <see cref="EchoExitCode"/> line right after it in its block. A line that names the project but is not
    /// <c>[assignments] dotnet run --project src/MmoEngine.SimCore.Cli [-c Release] -- &lt;arguments&gt;</c> fails the
    /// test, so no misspelt launcher is skipped.
    /// </summary>
    private static List<QuickstartCommand> Collect(IReadOnlyList<(string Section, QuickstartBashLine Line)> lines)
    {
        var commands = new List<QuickstartCommand>();
        for (var i = 0; i < lines.Count; i++)
        {
            var (section, line) = lines[i];
            var (words, _) = Split(line.Text, line.First);
            Assert.False(
                words.Contains("cd", StringComparer.Ordinal) || words.Contains("(cd", StringComparer.Ordinal),
                $"quickstart.md line {line.First} ({section}) changes directory, so its paths would not resolve against the repository root: {line.Text}");
            if (!line.Text.Contains("MmoEngine.SimCore.Cli", StringComparison.Ordinal))
            {
                continue;
            }

            var environment = words.TakeWhile(IsAssignment).ToArray();
            var separator = Array.IndexOf(words, ArgumentSeparator, environment.Length);
            Assert.True(separator > environment.Length, $"quickstart.md line {line.First} ({section}) has no '{ArgumentSeparator}' before its arguments: {line.Text}");
            var launcher = words[environment.Length..separator];
            Assert.True(
                launcher.SequenceEqual(Run, StringComparer.Ordinal) || launcher.SequenceEqual(RunRelease, StringComparer.Ordinal),
                $"quickstart.md line {line.First} ({section}) launches the CLI as '{string.Join(' ', launcher)}', expected '{string.Join(' ', Run)} [-c Release]': {line.Text}");

            var next = i + 1 < lines.Count && lines[i + 1].Line.Fence == line.Fence ? lines[i + 1].Line : null;
            var exitComment = next is not null && next.Text.StartsWith(EchoExitCode, StringComparison.Ordinal) ? Split(next.Text, next.First).Comment : null;
            commands.Add(new QuickstartCommand(line.First, environment, launcher, words[(separator + 1)..], exitComment));
        }

        return commands;
    }

    /// <summary>
    /// The command <paramref name="result"/> resolved to, as its names from the root's child down, joined with spaces:
    /// <c>vehicles selection-config check</c>.
    /// </summary>
    private static string CommandPath(CommandResult result)
    {
        var names = new List<string>();
        for (var current = result; current.Parent is CommandResult parent; current = parent)
        {
            names.Add(current.Command.Name);
        }

        names.Reverse();
        return string.Join(' ', names);
    }

    /// <summary>
    /// Every distinct path the sections name, in document order: the path words of their bash lines, and the backticked
    /// paths and relative links of their prose lines (the lines outside their fenced blocks).
    /// </summary>
    /// <remarks>
    /// The sections' fenced blocks are found by their fence lines (a line that starts with three backticks), and every
    /// one must open a block that <see cref="QuickstartSections.BashLines"/> read as a bash block, so no block of another
    /// language hides prose-looking text from the path check or path-looking text in the prose.
    /// </remarks>
    private static List<string> SectionPaths(
        string markdown,
        IReadOnlyList<(string Heading, int Line)> headings,
        IReadOnlyList<(string Section, QuickstartBashLine Line)> bashLines)
    {
        var text = markdown.Split('\n');
        var found = new List<(int Line, int Column, string Path)>();
        foreach (var (_, line) in bashLines)
        {
            var (words, _) = Split(line.Text, line.First);
            found.AddRange(words.Where(IsPathWord).Select((word, column) => (line.First, column, word)));
        }

        var bashFences = bashLines.Select(entry => entry.Line.Fence).ToHashSet();
        foreach (var section in SliceOneSections)
        {
            var index = headings.ToList().FindIndex(heading => heading.Heading == section);
            var first = headings[index].Line + 1;
            var end = index + 1 < headings.Count ? headings[index + 1].Line : text.Length + 1;
            var inBlock = false;
            for (var number = first; number < end; number++)
            {
                var line = text[number - 1];
                if (line.TrimStart(' ').StartsWith("```", StringComparison.Ordinal))
                {
                    Assert.True(
                        inBlock || bashFences.Contains(number),
                        $"quickstart.md line {number} ({section}) opens a fenced block that is not a bash block: {line}");
                    inBlock = !inBlock;
                    continue;
                }

                if (!inBlock)
                {
                    found.AddRange(ProsePaths(line).Select((path, column) => (number, column, path)));
                }
            }
        }

        return [.. found.OrderBy(entry => entry.Line).ThenBy(entry => entry.Column).Select(entry => entry.Path).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>
    /// The paths of one prose line, in order: each backticked span with a <c>/</c> and no whitespace or placeholder, as
    /// written (repository-relative), and each relative link target, its fragment dropped, resolved against the
    /// quickstart's folder.
    /// </summary>
    private static IEnumerable<string> ProsePaths(string line)
    {
        foreach (Match match in Regex.Matches(line, @"`(?<code>[^`]+)`|\]\((?<link>[^)\s]+)\)"))
        {
            if (match.Groups["code"].Success)
            {
                var code = match.Groups["code"].Value;
                if (code.Contains('/', StringComparison.Ordinal) && !code.Any(char.IsWhiteSpace) && IsPathWord(code))
                {
                    yield return code;
                }
            }
            else
            {
                var link = match.Groups["link"].Value;
                if (link.StartsWith('#') || link.Contains("://", StringComparison.Ordinal) || link.StartsWith("mailto:", StringComparison.Ordinal))
                {
                    continue;
                }

                var target = link.Split('#')[0];
                var full = Path.GetFullPath(Path.Combine(RepoPaths.Combine(QuickstartFolder), target));
                yield return Path.GetRelativePath(RepoPaths.Root, full).Replace(Path.DirectorySeparatorChar, '/');
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="word"/> is a repository path: it holds a <c>/</c>, is no option and no assignment, and holds
    /// no shell variable, glob, placeholder, ellipsis or URL scheme.
    /// </summary>
    private static bool IsPathWord(string word) =>
        word.Contains('/', StringComparison.Ordinal)
            && !word.StartsWith('-')
            && !word.Contains("://", StringComparison.Ordinal)
            && word.IndexOfAny(['$', '*', '?', '<', '>', '=', '…', '{', '}', '|']) < 0;

    /// <summary>Whether the repository-relative <paramref name="path"/> names a file or a folder.</summary>
    private static bool Exists(string path)
    {
        var full = RepoPaths.Combine(path.Split('/', StringSplitOptions.RemoveEmptyEntries));
        return File.Exists(full) || Directory.Exists(full);
    }

    /// <summary>Whether <paramref name="word"/> is a shell environment assignment, <c>NAME=value</c>.</summary>
    private static bool IsAssignment(string word) => Regex.IsMatch(word, "^[A-Za-z_][A-Za-z0-9_]*=");

    /// <summary>
    /// Splits <paramref name="text"/> at whitespace into words. A double- or single-quoted string is part of its word with
    /// its quotes removed; a <c>#</c> that starts a word begins a comment, returned trimmed, which runs to the end of the
    /// line.
    /// </summary>
    private static (string[] Words, string? Comment) Split(string text, int lineNumber)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        var inWord = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '"' or '\'')
            {
                var close = text.IndexOf(c, i + 1);
                Assert.True(close > i, $"quickstart.md line {lineNumber} has an unterminated quote: {text}");
                current.Append(text, i + 1, close - i - 1);
                inWord = true;
                i = close;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (inWord)
                {
                    words.Add(current.ToString());
                    current.Clear();
                    inWord = false;
                }
            }
            else if (c == '#' && !inWord)
            {
                return ([.. words], text[(i + 1)..].Trim());
            }
            else
            {
                current.Append(c);
                inWord = true;
            }
        }

        if (inWord)
        {
            words.Add(current.ToString());
        }

        return ([.. words], null);
    }

    /// <summary>One expected <c>simcore</c> command line: its environment assignments, launcher, the command it names and its arguments.</summary>
    private sealed record ExpectedCommand(string[] Environment, string[] Launcher, string Command, string[] Arguments)
    {
        public string Describe() => Line(Environment, Launcher, Arguments);
    }

    /// <summary>One collected <c>simcore</c> command line: its first line, words and the exit-code comment after it, if any.</summary>
    private sealed record QuickstartCommand(int First, string[] Environment, string[] Launcher, string[] Arguments, string? ExitComment)
    {
        public string Describe() => $"line {First}: {Line(Environment, Launcher, Arguments)}";
    }

    private static string Line(string[] environment, string[] launcher, string[] arguments) =>
        string.Join(' ', [.. environment, .. launcher, ArgumentSeparator, .. arguments]);
}
