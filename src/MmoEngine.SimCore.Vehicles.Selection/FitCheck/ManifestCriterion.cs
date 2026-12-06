using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace MmoEngine.SimCore.Vehicles.Selection.FitCheck;

/// <summary>
/// Fit-check criterion (b), the manifest (contracts/selection-report.md#fit-check; research R12): Rapier's
/// <c>Cargo.toml</c> requires <c>rapier3d</c> at an exact <c>=MAJOR.MINOR.PATCH</c> version with
/// <c>enhanced-determinism</c> on and no SIMD feature (<c>simd8</c> or any other <c>simd</c> one), in <c>[dependencies]</c>
/// alone, and no feature of its own <c>[features]</c> table turns a SIMD feature of <c>rapier3d</c> on; no <c>[patch]</c> or
/// <c>[replace]</c> replaces a crate, in the manifest, in the crate's own <c>.cargo/config.toml</c> (or
/// <c>.cargo/config</c>, which may also not replace a source or override paths) or through a cargo command's
/// <c>--config</c>; its <c>Cargo.lock</c> pins <c>rapier3d</c> at that version and has a checksum for every crate but the
/// crate itself (a path crate has none); and every cargo command of its build scripts passes <c>--locked</c> (or
/// <c>--frozen</c>, which implies it). With no such command, as while the crate is manifest-only (research R12), the lock
/// rule has nothing to check and the evidence ends with <see cref="NoBuildCommand"/>.
/// </summary>
/// <remarks>
/// <para>
/// The manifest and the config files are read line by line as the subset of TOML they use: a table header
/// (<c>[a.b]</c> or <c>[[a.b]]</c>) or a <c>key = value</c> line, whose value's arrays and inline tables may span lines.
/// A key or header is read as TOML dotted keys, each part bare, basic-quoted (its escapes read) or literal-quoted, with
/// white space around the dots, so <c>[ patch.crates-io ]</c>, <c>["patch".crates-io]</c> and a root-level
/// <c>patch.crates-io.x = …</c> all name the <c>patch</c> table, and <c>rapier3d.version = …</c> under
/// <c>[dependencies]</c> is <c>rapier3d</c>'s version. A value's strings are read in both TOML styles, basic
/// (<c>"…"</c>, its escapes read, so <c>"simd8"</c> is <c>simd8</c>) and literal (<c>'…'</c>), and its arrays and
/// inline tables member by member, a string's brackets, braces, quotes and <c>#</c> being its own text. <c>#</c>
/// comments outside strings are ignored. What it cannot read is a problem, never skipped: a header, a string that is
/// unterminated or holds an escape TOML does not have, a multi-line string (three quotes of either style, which a line
/// reader cannot follow), and a <c>rapier3d</c> entry, feature list or <c>[features]</c> value that is not the shape
/// Cargo reads.
/// </para>
/// <para>
/// A build script is a <c>.sh</c> file of the crate folder, outside <c>target</c>, read as shell: comments (a <c>#</c>
/// starting a word outside quotes) are dropped and backslash-continued lines joined, the problem naming the first line.
/// A cargo command is any word whose basename is <c>cargo</c> (quoted or not) or the variable <c>$CARGO</c>, wherever it
/// stands in a command (after <c>cd … &amp;&amp;</c>, <c>(</c>, <c>time</c>, <c>env</c> or environment assignments),
/// with the words after it up to the next <c>;</c>, <c>&amp;&amp;</c>, <c>||</c>, <c>|</c>, <c>&amp;</c>, <c>(</c>,
/// <c>)</c> or backtick. Its subcommand is the first word after the global options (<c>+toolchain</c>, flags, and the
/// values of <c>--color</c>, <c>--config</c>, <c>-Z</c> and <c>-C</c>). It fails closed: every cargo command but one that
/// only prints cargo's version or help (<c>version</c>, <c>help</c>, <c>--version</c>, <c>-V</c>, <c>--help</c>,
/// <c>-h</c>, <c>--list</c>, <c>--explain</c>) counts and must carry <c>--locked</c> or <c>--frozen</c>, an alias or an
/// unknown subcommand included. Every file is opened read-only.
/// </para>
/// </remarks>
public static partial class ManifestCriterion
{
    /// <summary>The crate the manifest must pin.</summary>
    private const string Crate = "rapier3d";

    /// <summary>The determinism feature the crate needs (research R12).</summary>
    private const string DeterminismFeature = "enhanced-determinism";

    /// <summary>
    /// The end of a passing evidence when no build script of the crate holds a cargo command that counts, so the lock rule
    /// had nothing to check (contracts/selection-report.md#fit-check, criterion (b)).
    /// </summary>
    public const string NoBuildCommand = "no cargo command in a build script of the crate, so none to lock";

    /// <summary>The index <see cref="StringAt"/> gives with no text for a multi-line string, which it does not read.</summary>
    private const int MultiLine = -2;

    /// <summary>The cargo subcommands that only print cargo's version or help, the only ones that need not run locked.</summary>
    private static readonly string[] PrintingCommands = ["version", "help"];

    /// <summary>The options that, with no subcommand, only print cargo's version, help or command list.</summary>
    private static readonly string[] PrintingOptions = ["--version", "-V", "--help", "-h", "--list", "--explain"];

    /// <summary>The global options whose value is the next word when not given with <c>=</c>.</summary>
    private static readonly string[] ValueOptions = ["--color", "--config", "-Z", "-C", "--explain"];

    /// <summary>The first keys of a TOML table or key that replaces a crate (Cargo's overrides).</summary>
    private static readonly string[] OverrideTables = ["patch", "replace"];

    /// <summary>The tables in which Cargo reads a crate's requirement.</summary>
    private static readonly string[] DependencyTables = ["dependencies", "dev-dependencies", "build-dependencies"];

    /// <summary>The crate's own Cargo config files, which Cargo reads when it runs in the crate folder.</summary>
    private static readonly string[] ConfigFiles = [".cargo/config.toml", ".cargo/config"];

    /// <summary>
    /// Evaluates criterion <c>"b"</c> on the crate folder <paramref name="nativeDirectory"/>: always evaluated, a pass
    /// naming what it checked or a fail naming every rule that does not hold.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="nativeDirectory"/> is null or empty.</exception>
    public static CriterionResult Evaluate(string nativeDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(nativeDirectory);
        var problems = new List<string>();
        var manifestPath = Path.Combine(nativeDirectory, "Cargo.toml");
        string? version = null;
        string? package = null;
        if (!File.Exists(manifestPath))
        {
            problems.Add("Cargo.toml is missing");
        }
        else
        {
            (version, package) = CheckManifest(Lines(manifestPath), problems);
        }

        foreach (var config in ConfigFiles)
        {
            var configPath = Path.Combine([nativeDirectory, .. config.Split('/')]);
            if (File.Exists(configPath))
            {
                CheckConfig(config, Lines(configPath), problems);
            }
        }

        var lockPath = Path.Combine(nativeDirectory, "Cargo.lock");
        var crates = 0;
        if (!File.Exists(lockPath))
        {
            problems.Add("Cargo.lock is missing: the crate graph is not locked");
        }
        else
        {
            crates = CheckLock(Lines(lockPath), version, package, problems);
        }

        var commands = CheckBuildScripts(nativeDirectory, problems);
        if (problems.Count > 0)
        {
            return new CriterionResult("b", false, false, string.Join("; ", problems));
        }

        // With no cargo command in a build script (the manifest-only crate of slice 1, research R12), the lock rule holds
        // with nothing to check, and the evidence says so rather than counting zero commands.
        var locked = commands == 0
            ? NoBuildCommand
            : $"{commands} cargo command{(commands == 1 ? string.Empty : "s")}, each --locked";
        return new CriterionResult(
            "b",
            true,
            false,
            $"{Crate} ={version} with {DeterminismFeature}, no SIMD feature (simd8 off), no [patch] or [replace] in Cargo.toml or .cargo/config, Cargo.lock pinning {Crate} {version} with a checksum for each of its {crates} crates, and {locked}");
    }

    /// <summary>
    /// Checks the manifest's <c>rapier3d</c> requirement and its overrides, adding each problem; returns the pinned version
    /// and the package's own name, each null when it cannot be read.
    /// </summary>
    private static (string? Version, string? Package) CheckManifest(IReadOnlyList<string> lines, List<string> problems)
    {
        string? requirement = null;
        string? features = null;
        string? package = null;
        var found = false;
        var otherTables = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in Entries("Cargo.toml", lines, problems))
        {
            if (Override(entry) is { } table)
            {
                problems.Add(entry.Value is null
                    ? $"Cargo.toml has a [{Dotted(entry.Path)}] section: no [patch] or [replace] may replace a crate"
                    : $"Cargo.toml sets {Dotted(entry.Path)} at its root, a [{table}] entry: no [patch] or [replace] may replace a crate");
                continue;
            }

            if (OtherDependencyTable(entry.Path) is { } other && otherTables.Add(other))
            {
                problems.Add($"Cargo.toml requires {Crate} in [{other}]: only [dependencies] may require it, so that its features are the ones checked");
            }

            if (entry.Value is not { } value)
            {
                continue;
            }

            var path = entry.Path;
            if (path is ["package", "name"])
            {
                package = Unquote(value);
            }
            else if (path is ["features", var feature])
            {
                CheckFeature(feature, value, problems);
            }
            else if (path is ["dependencies", Crate])
            {
                found = true;
                if (IsString(value))
                {
                    requirement = Unquote(value);
                }
                else if (InlineTable(value) is { } members)
                {
                    requirement = members.TryGetValue("version", out var pinned) ? Unquote(pinned) : null;
                    features = members.GetValueOrDefault("features");
                }
                else
                {
                    problems.Add($"{Crate}'s entry {value} is not a string or an inline table it can read");
                }
            }
            else if (path is ["dependencies", Crate, ..])
            {
                found = true;
                if (path is [_, _, "version"])
                {
                    requirement = Unquote(value);
                }
                else if (path is [_, _, "features"])
                {
                    features = value;
                }
            }
        }

        if (!found)
        {
            problems.Add($"Cargo.toml's [dependencies] has no {Crate}");
            return (null, package);
        }

        string? version = null;
        if (requirement is null || ExactVersion().Match(requirement) is not { Success: true } exact)
        {
            problems.Add($"{Crate} is required as \"{requirement ?? "no version"}\", not an exact =MAJOR.MINOR.PATCH version");
        }
        else
        {
            version = exact.Groups["version"].Value;
        }

        string[] named = [];
        if (features is not null)
        {
            if (StringArray(features) is { } list)
            {
                named = list;
            }
            else
            {
                problems.Add($"{Crate}'s features {features} is not an array of strings it can read");
            }
        }

        if (!named.Contains(DeterminismFeature, StringComparer.Ordinal))
        {
            problems.Add($"{Crate} does not enable {DeterminismFeature}");
        }

        foreach (var simd in named.Where(feature => feature.StartsWith("simd", StringComparison.Ordinal)))
        {
            problems.Add($"{Crate} enables {simd}: SIMD must be off (simd8 off)");
        }

        return (version, package);
    }

    /// <summary>
    /// Checks one feature of the manifest's own <c>[features]</c> table, adding a problem when its value is not an array of
    /// strings, or for each SIMD feature of <c>rapier3d</c> it turns on (<c>rapier3d/simd…</c> or <c>rapier3d?/simd…</c>),
    /// which Cargo adds to the dependency's features.
    /// </summary>
    private static void CheckFeature(string feature, string value, List<string> problems)
    {
        if (StringArray(value) is not { } enabled)
        {
            problems.Add($"Cargo.toml's feature {feature} is not an array of strings it can read");
            return;
        }

        foreach (var item in enabled)
        {
            var slash = item.IndexOf('/', StringComparison.Ordinal);
            if (slash > 0 && item[..slash].TrimEnd('?') == Crate && item[(slash + 1)..].StartsWith("simd", StringComparison.Ordinal))
            {
                problems.Add($"Cargo.toml's feature {feature} enables {Crate}/{item[(slash + 1)..]}: SIMD must be off (simd8 off)");
            }
        }
    }

    /// <summary>
    /// The dependency table other than the root <c>[dependencies]</c> in which <paramref name="path"/> requires
    /// <c>rapier3d</c> (a <c>[target.….dependencies]</c>, <c>[dev-dependencies]</c>, <c>[build-dependencies]</c> or
    /// <c>[workspace.dependencies]</c> entry, or a header naming it), as a header names it; null when it requires none
    /// there. Cargo unifies a crate's features across its entries, so only the one entry criterion (b) checks may require it.
    /// </summary>
    private static string? OtherDependencyTable(IReadOnlyList<string> path)
    {
        for (var i = 0; i + 1 < path.Count; i++)
        {
            if (path[i + 1] == Crate && DependencyTables.Contains(path[i], StringComparer.Ordinal) && !(i == 0 && path[0] == "dependencies"))
            {
                return Dotted([.. path.Take(i + 1)]);
            }
        }

        return null;
    }

    /// <summary>
    /// Checks one of the crate's Cargo config files (<paramref name="file"/>, relative to the crate folder), adding a
    /// problem for each table or key that replaces a crate or a source: <c>[patch]</c> or <c>[replace]</c>, a root-level
    /// <c>paths</c> override, and a <c>[source]</c> entry's <c>replace-with</c>.
    /// </summary>
    private static void CheckConfig(string file, IReadOnlyList<string> lines, List<string> problems)
    {
        foreach (var entry in Entries(file, lines, problems))
        {
            if (Override(entry) is { } table)
            {
                problems.Add(entry.Value is null
                    ? $"{file} has a [{Dotted(entry.Path)}] section: no [patch] or [replace] may replace a crate"
                    : $"{file} sets {Dotted(entry.Path)} at its root, a [{table}] entry: no [patch] or [replace] may replace a crate");
            }
            else if (entry.Path is ["paths"])
            {
                problems.Add($"{file} sets paths: no path override may replace a crate");
            }
            else if (entry.Path is ["source", _, "replace-with"])
            {
                problems.Add($"{file} sets {Dotted(entry.Path)}: no source replacement may replace a crate's contents");
            }
        }
    }

    /// <summary>
    /// The override table <paramref name="entry"/> opens or sets (<c>patch</c> or <c>replace</c>), or null: a header whose
    /// first key is one, or a key set outside any table whose first part is one. A key inside such a table is its header's
    /// problem, not its own.
    /// </summary>
    private static string? Override(TomlEntry entry) =>
        (entry.Value is null || entry.Table.Count == 0) && OverrideTables.Contains(entry.Path[0], StringComparer.Ordinal)
            ? entry.Path[0]
            : null;

    /// <summary>
    /// The TOML subset's entries of <paramref name="lines"/>: each table header (its key parts, a null value) and each
    /// <c>key = value</c> (its table's parts and its own, the value with its continuation lines). A header that cannot be
    /// read is a problem of <paramref name="file"/>, and the keys after it belong to no table that can match; so is a
    /// string it cannot read, the line read up to it.
    /// </summary>
    private static IEnumerable<TomlEntry> Entries(string file, IReadOnlyList<string> lines, List<string> problems)
    {
        IReadOnlyList<string> table = [];
        for (var i = 0; i < lines.Count; i++)
        {
            var line = Code(file, i, lines[i], problems).Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith('['))
            {
                if (HeaderParts(line) is { } parts)
                {
                    table = parts;
                    yield return new TomlEntry(table, table, null);
                }
                else
                {
                    problems.Add($"{file}:{i + 1}: {line} is not a table header it can read");
                    table = ["\0unreadable"];
                }

                continue;
            }

            var equals = AssignmentAt(line);
            if (equals <= 0 || KeyParts(line[..equals]) is not { } key)
            {
                continue;
            }

            var value = new StringBuilder(line[(equals + 1)..].Trim());
            while (Depth(value.ToString()) > 0 && i + 1 < lines.Count)
            {
                i++;
                value.Append(' ').Append(Code(file, i, lines[i], problems).Trim());
            }

            yield return new TomlEntry(table, [.. table, .. key], value.ToString());
        }
    }

    /// <summary>
    /// Checks the lock file's checksums and its <c>rapier3d</c> entry, adding each problem; returns the count of crates
    /// but <paramref name="package"/> itself. Every one needs a checksum: a crate with no source is a path crate, which
    /// has none, so only the package itself may be one.
    /// </summary>
    private static int CheckLock(IReadOnlyList<string> lines, string? version, string? package, List<string> problems)
    {
        var packages = new List<Dictionary<string, string>>();
        Dictionary<string, string>? current = null;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = Code("Cargo.lock", i, lines[i], problems).Trim();
            if (line == "[[package]]")
            {
                current = new Dictionary<string, string>(StringComparer.Ordinal);
                packages.Add(current);
                continue;
            }

            if (line.StartsWith('['))
            {
                current = null;
                continue;
            }

            var equals = AssignmentAt(line);
            if (current is not null && equals > 0 && KeyParts(line[..equals]) is [var key] && line[(equals + 1)..].Trim() is var value && IsString(value))
            {
                current[key] = Unquote(value);
            }
        }

        var crates = packages.Where(p => p.ContainsKey("source") || p.GetValueOrDefault("name") != package).ToArray();
        foreach (var crate in crates.Where(p => !p.ContainsKey("checksum")))
        {
            problems.Add(crate.ContainsKey("source")
                ? $"Cargo.lock has no checksum for {crate.GetValueOrDefault("name")} {crate.GetValueOrDefault("version")}"
                : $"Cargo.lock has no checksum for {crate.GetValueOrDefault("name")} {crate.GetValueOrDefault("version")}, a path crate with no source");
        }

        var pinned = packages.Where(p => p.GetValueOrDefault("name") == Crate).ToArray();
        if (pinned.Length != 1)
        {
            problems.Add($"Cargo.lock holds {pinned.Length} entries for {Crate}, not 1");
        }
        else if (version is not null && pinned[0].GetValueOrDefault("version") != version)
        {
            problems.Add($"Cargo.lock pins {Crate} {pinned[0].GetValueOrDefault("version")}, not the manifest's {version}");
        }

        return crates.Length;
    }

    /// <summary>
    /// Checks every cargo command of the crate's build scripts for <c>--locked</c> and for a <c>--config</c> that replaces
    /// a crate, adding each problem; returns how many cargo commands count.
    /// </summary>
    private static int CheckBuildScripts(string nativeDirectory, List<string> problems)
    {
        var commands = 0;
        if (!Directory.Exists(nativeDirectory))
        {
            return 0;
        }

        var scripts = Directory.GetFiles(nativeDirectory, "*.sh", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(nativeDirectory, path).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(relative => !relative.Split('/').Contains("target", StringComparer.Ordinal))
            .Order(StringComparer.Ordinal);
        foreach (var script in scripts)
        {
            foreach (var (number, line) in ShellLines(Lines(Path.Combine([nativeDirectory, .. script.Split('/')]))))
            {
                foreach (var words in CargoCommands(line))
                {
                    var subcommand = Subcommand(words);
                    if (subcommand is null
                        ? words.Any(word => PrintingOptions.Contains(word, StringComparer.Ordinal))
                        : PrintingCommands.Contains(subcommand, StringComparer.Ordinal))
                    {
                        continue;
                    }

                    commands++;
                    var named = subcommand ?? "with no subcommand";
                    if (!words.Contains("--locked", StringComparer.Ordinal) && !words.Contains("--frozen", StringComparer.Ordinal))
                    {
                        problems.Add($"{script}:{number}: cargo {named} runs without --locked");
                    }

                    foreach (var config in ConfigValues(words).Where(OverridesACrate))
                    {
                        problems.Add($"{script}:{number}: cargo {named} passes --config {config}: no [patch] or [replace] may replace a crate");
                    }
                }
            }
        }

        return commands;
    }

    /// <summary>
    /// The script's logical lines with their first line's number: each physical line without its comment, a line ending in
    /// an unescaped backslash joined with the next.
    /// </summary>
    private static IEnumerable<(int Number, string Line)> ShellLines(IReadOnlyList<string> lines)
    {
        var joined = new StringBuilder();
        var first = 0;
        for (var i = 0; i < lines.Count; i++)
        {
            if (joined.Length == 0)
            {
                first = i + 1;
            }

            var code = ShellWithoutComment(lines[i]);
            var backslashes = code.Length - code.TrimEnd('\\').Length;
            if (backslashes % 2 == 1 && i + 1 < lines.Count)
            {
                joined.Append(code[..^1]).Append(' ');
                continue;
            }

            joined.Append(code);
            yield return (first, joined.ToString());
            joined.Clear();
        }
    }

    /// <summary>A shell line up to its comment: a <c>#</c> that starts a word outside quotes.</summary>
    private static string ShellWithoutComment(string line)
    {
        var quote = '\0';
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quote == '\'')
            {
                quote = c == '\'' ? '\0' : quote;
            }
            else if (c == '\\')
            {
                i++;
            }
            else if (quote == '"')
            {
                quote = c == '"' ? '\0' : quote;
            }
            else if (c is '\'' or '"')
            {
                quote = c;
            }
            else if (c == '#' && (i == 0 || char.IsWhiteSpace(line[i - 1]) || line[i - 1] is ';' or '&' or '|' or '(' or ')'))
            {
                return line[..i];
            }
        }

        return line;
    }

    /// <summary>
    /// Each cargo command of a shell line: the words after a word whose basename is <c>cargo</c>, or the variable
    /// <c>$CARGO</c>, up to the next command separator. Quotes are removed from the words.
    /// </summary>
    private static IEnumerable<string[]> CargoCommands(string line)
    {
        List<string>? command = null;
        foreach (var token in ShellTokens(line))
        {
            if (token is null)
            {
                if (command is not null)
                {
                    yield return [.. command];
                }

                command = null;
            }
            else if (command is not null)
            {
                command.Add(token);
            }
            else if (IsCargo(token))
            {
                command = [];
            }
        }

        if (command is not null)
        {
            yield return [.. command];
        }
    }

    /// <summary>Whether a word runs cargo: its basename is <c>cargo</c>, or it is <c>$CARGO</c> or <c>${CARGO}</c>.</summary>
    private static bool IsCargo(string word) =>
        word is "$CARGO" or "${CARGO}" || word[(word.LastIndexOf('/') + 1)..] == "cargo";

    /// <summary>
    /// A shell line's words, quotes removed, with null for each command separator (<c>;</c>, <c>&amp;&amp;</c>,
    /// <c>||</c>, <c>|</c>, <c>&amp;</c>, <c>(</c>, <c>)</c>, a backtick); an <c>&amp;</c> next to a redirection's
    /// <c>&lt;</c> or <c>&gt;</c> belongs to its word.
    /// </summary>
    private static IEnumerable<string?> ShellTokens(string line)
    {
        var word = new StringBuilder();
        var inWord = false;
        var quote = '\0';
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
                else if (c == '\\' && quote == '"' && i + 1 < line.Length)
                {
                    word.Append(line[++i]);
                }
                else
                {
                    word.Append(c);
                }

                continue;
            }

            if (c is '\'' or '"')
            {
                quote = c;
                inWord = true;
            }
            else if (c == '\\' && i + 1 < line.Length)
            {
                word.Append(line[++i]);
                inWord = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (inWord)
                {
                    yield return word.ToString();
                }

                word.Clear();
                inWord = false;
            }
            else if (c is ';' or '|' or '(' or ')' or '`'
                || (c == '&' && (i == 0 || line[i - 1] is not ('<' or '>')) && (i + 1 == line.Length || line[i + 1] != '>')))
            {
                if (inWord)
                {
                    yield return word.ToString();
                }

                word.Clear();
                inWord = false;
                yield return null;
            }
            else
            {
                word.Append(c);
                inWord = true;
            }
        }

        if (inWord)
        {
            yield return word.ToString();
        }
    }

    /// <summary>
    /// The cargo command's subcommand: its first word after <c>+toolchain</c>, the global flags and the values of the
    /// global options that take one; null when there is none.
    /// </summary>
    private static string? Subcommand(string[] words)
    {
        for (var i = 0; i < words.Length; i++)
        {
            var word = words[i];
            if (word.StartsWith('+') || word.StartsWith('-'))
            {
                if (ValueOptions.Contains(word, StringComparer.Ordinal))
                {
                    i++;
                }

                continue;
            }

            return word;
        }

        return null;
    }

    /// <summary>The values of the cargo command's <c>--config</c> options, given with <c>=</c> or as the next word.</summary>
    private static IEnumerable<string> ConfigValues(string[] words)
    {
        for (var i = 0; i < words.Length; i++)
        {
            if (words[i] == "--config" && i + 1 < words.Length)
            {
                yield return words[++i];
            }
            else if (words[i].StartsWith("--config=", StringComparison.Ordinal))
            {
                yield return words[i]["--config=".Length..];
            }
        }
    }

    /// <summary>
    /// Whether a <c>--config</c> value can replace a crate: a <c>KEY=VALUE</c> whose key is a <c>patch</c>,
    /// <c>replace</c> or <c>paths</c> entry or a source's <c>replace-with</c>, or a config file, which this check does not
    /// read.
    /// </summary>
    private static bool OverridesACrate(string config)
    {
        var equals = AssignmentAt(config);
        if (equals <= 0 || KeyParts(config[..equals]) is not { } key)
        {
            return true;
        }

        return OverrideTables.Contains(key[0], StringComparer.Ordinal) || key is ["paths"] || key is ["source", _, "replace-with"];
    }

    /// <summary>The file's lines, LF or CRLF, opened read-only.</summary>
    private static List<string> Lines(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return [.. reader.ReadToEnd().Split('\n').Select(line => line.TrimEnd('\r'))];
    }

    /// <summary>
    /// Line <paramref name="index"/> of <paramref name="file"/> up to its comment (a <c>#</c> outside strings of either
    /// style); when a string on it cannot be read, the line up to that string, the string a problem of the file.
    /// </summary>
    private static string Code(string file, int index, string line, List<string> problems)
    {
        for (var i = 0; i < line.Length;)
        {
            var c = line[i];
            if (c == '#')
            {
                return line[..i];
            }

            if (c is not ('"' or '\''))
            {
                i++;
                continue;
            }

            var (text, next) = StringAt(line, i);
            if (text is null)
            {
                problems.Add(next == MultiLine
                    ? $"{file}:{index + 1}: a multi-line string, which criterion (b) does not read"
                    : $"{file}:{index + 1}: a string it cannot read (unterminated, or an escape TOML does not have)");
                return line[..i];
            }

            i = next;
        }

        return line;
    }

    /// <summary>
    /// The TOML string that opens at <paramref name="start"/> (a <c>"</c> or <c>'</c>): its text, a basic string's escapes
    /// read, and the index after its closing quote. Its text is null when it is not a single-line string it can read,
    /// the index then <see cref="MultiLine"/> for a multi-line string (three quotes of either style) and −1 for one that
    /// is unterminated or holds an escape TOML does not have.
    /// </summary>
    private static (string? Text, int Next) StringAt(string text, int start)
    {
        var quote = text[start];
        if (start + 2 < text.Length && text[start + 1] == quote && text[start + 2] == quote)
        {
            return (null, MultiLine);
        }

        if (quote == '"')
        {
            var (basic, next) = BasicString(text, start + 1);
            return (basic, basic is null ? -1 : next);
        }

        var end = text.IndexOf('\'', start + 1);
        return end < 0 ? (null, -1) : (text[(start + 1)..end], end + 1);
    }

    /// <summary>Whether <paramref name="value"/> starts with a string, basic or literal.</summary>
    private static bool IsString(string value) => value.Length > 0 && value[0] is '"' or '\'';

    /// <summary>The index of the first character at or after <paramref name="i"/> that is not white space.</summary>
    private static int SkipSpace(string text, int i)
    {
        while (i < text.Length && char.IsWhiteSpace(text[i]))
        {
            i++;
        }

        return i;
    }

    /// <summary>Where a <c>key = value</c> line's <c>=</c> is, outside quotes; −1 when it has none.</summary>
    private static int AssignmentAt(string line)
    {
        var quote = '\0';
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quote != '\0')
            {
                if (c == '\\' && quote == '"')
                {
                    i++;
                }
                else if (c == quote)
                {
                    quote = '\0';
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '=')
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>A table header's key parts (<c>[a.b]</c> or <c>[[a.b]]</c>), or null when it cannot be read.</summary>
    private static string[]? HeaderParts(string line)
    {
        var array = line.StartsWith("[[", StringComparison.Ordinal);
        var close = array ? "]]" : "]";
        var open = array ? 2 : 1;
        return line.Length >= open + close.Length && line.EndsWith(close, StringComparison.Ordinal)
            ? KeyParts(line[open..^close.Length])
            : null;
    }

    /// <summary>
    /// A TOML key's dotted parts: each bare (letters, digits, <c>_</c> and <c>-</c>), basic-quoted (its escapes read) or
    /// literal-quoted, with white space around the dots; null when <paramref name="key"/> is not a key.
    /// </summary>
    private static string[]? KeyParts(string key)
    {
        var parts = new List<string>();
        var i = 0;
        while (true)
        {
            while (i < key.Length && key[i] is ' ' or '\t')
            {
                i++;
            }

            if (i == key.Length)
            {
                return null;
            }

            string? part;
            if (key[i] == '"')
            {
                (part, i) = BasicString(key, i + 1);
            }
            else if (key[i] == '\'')
            {
                var end = key.IndexOf('\'', i + 1);
                (part, i) = end < 0 ? (null, i) : (key[(i + 1)..end], end + 1);
            }
            else
            {
                var start = i;
                while (i < key.Length && (char.IsAsciiLetterOrDigit(key[i]) || key[i] is '_' or '-'))
                {
                    i++;
                }

                part = i == start ? null : key[start..i];
            }

            if (part is null)
            {
                return null;
            }

            parts.Add(part);
            while (i < key.Length && key[i] is ' ' or '\t')
            {
                i++;
            }

            if (i == key.Length)
            {
                return [.. parts];
            }

            if (key[i] != '.')
            {
                return null;
            }

            i++;
        }
    }

    /// <summary>A basic string's text from <paramref name="start"/>, after its opening quote, and the index after its closing one; a null text when it is not one.</summary>
    private static (string? Text, int Next) BasicString(string key, int start)
    {
        var text = new StringBuilder();
        var i = start;
        while (i < key.Length)
        {
            var c = key[i++];
            if (c == '"')
            {
                return (text.ToString(), i);
            }

            if (c != '\\')
            {
                text.Append(c);
                continue;
            }

            if (i == key.Length)
            {
                break;
            }

            var escape = key[i++];
            switch (escape)
            {
                case '"' or '\\':
                    text.Append(escape);
                    break;
                case 'b':
                    text.Append('\b');
                    break;
                case 't':
                    text.Append('\t');
                    break;
                case 'n':
                    text.Append('\n');
                    break;
                case 'f':
                    text.Append('\f');
                    break;
                case 'r':
                    text.Append('\r');
                    break;
                case 'u' or 'U':
                    var digits = escape == 'u' ? 4 : 8;
                    if (i + digits > key.Length
                        || !int.TryParse(key.AsSpan(i, digits), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var code)
                        || code is < 0 or > 0x10FFFF or (>= 0xD800 and <= 0xDFFF))
                    {
                        return (null, i);
                    }

                    text.Append(char.ConvertFromUtf32(code));
                    i += digits;
                    break;
                default:
                    return (null, i);
            }
        }

        return (null, i);
    }

    /// <summary>Key parts joined with dots, as a header names them.</summary>
    private static string Dotted(IReadOnlyList<string> parts) => string.Join('.', parts);

    /// <summary>A value that is one string, basic or literal: its text; any other value as written.</summary>
    private static string Unquote(string value) =>
        IsString(value) && StringAt(value, 0) is ({ } text, var next) && next == value.Length ? text : value;

    /// <summary>
    /// An array of strings of either style (<c>[ "a", 'b', ]</c>): each string's text, in order; null when
    /// <paramref name="value"/> is not one it can read.
    /// </summary>
    private static string[]? StringArray(string value)
    {
        var i = SkipSpace(value, 0);
        if (i == value.Length || value[i] != '[')
        {
            return null;
        }

        var items = new List<string>();
        i = SkipSpace(value, i + 1);
        while (i < value.Length && value[i] != ']')
        {
            if (value[i] is not ('"' or '\'') || StringAt(value, i) is not ({ } text, var next))
            {
                return null;
            }

            items.Add(text);
            i = SkipSpace(value, next);
            if (i < value.Length && value[i] == ',')
            {
                i = SkipSpace(value, i + 1);
            }
            else if (i < value.Length && value[i] != ']')
            {
                return null;
            }
        }

        return i < value.Length && SkipSpace(value, i + 1) == value.Length ? [.. items] : null;
    }

    /// <summary>
    /// An inline table's members (<c>{ key = value, … }</c>) by their dotted keys, each value as written; null when
    /// <paramref name="value"/> is not one it can read, a key given twice among the reasons.
    /// </summary>
    private static Dictionary<string, string>? InlineTable(string value)
    {
        var i = SkipSpace(value, 0);
        if (i == value.Length || value[i] != '{')
        {
            return null;
        }

        var members = new Dictionary<string, string>(StringComparer.Ordinal);
        i = SkipSpace(value, i + 1);
        if (i < value.Length && value[i] == '}')
        {
            return SkipSpace(value, i + 1) == value.Length ? members : null;
        }

        while (i < value.Length)
        {
            var equals = AssignmentAt(value[i..]);
            if (equals <= 0 || KeyParts(value.Substring(i, equals)) is not { } key)
            {
                return null;
            }

            var start = i + equals + 1;
            var end = ValueEnd(value, start);
            if (end < 0 || !members.TryAdd(Dotted(key), value[start..end].Trim()))
            {
                return null;
            }

            i = SkipSpace(value, end);
            if (i < value.Length && value[i] == '}')
            {
                return SkipSpace(value, i + 1) == value.Length ? members : null;
            }

            if (i == value.Length || value[i] != ',')
            {
                return null;
            }

            i = SkipSpace(value, i + 1);
        }

        return null;
    }

    /// <summary>
    /// The index after the value at or after <paramref name="start"/>: a string, an array or inline table (up to its
    /// closing bracket or brace, strings skipped), or a bare word up to a <c>,</c>, <c>]</c> or <c>}</c>; −1 when it cannot
    /// be read.
    /// </summary>
    private static int ValueEnd(string text, int start)
    {
        var begin = SkipSpace(text, start);
        var depth = 0;
        var i = begin;
        while (i < text.Length)
        {
            var c = text[i];
            if (c is '"' or '\'')
            {
                if ((depth == 0 && i != begin) || StringAt(text, i) is not ({ }, var next))
                {
                    return -1;
                }

                if (depth == 0)
                {
                    return next;
                }

                i = next;
                continue;
            }

            if (c is '[' or '{')
            {
                depth++;
            }
            else if (c is ']' or '}')
            {
                if (depth == 0)
                {
                    break;
                }

                if (--depth == 0)
                {
                    return i + 1;
                }
            }
            else if (c == ',' && depth == 0)
            {
                break;
            }

            i++;
        }

        return depth == 0 && i > begin ? i : -1;
    }

    /// <summary>How many braces and brackets are open at the end of <paramref name="text"/>, strings of either style skipped.</summary>
    private static int Depth(string text)
    {
        var depth = 0;
        for (var i = 0; i < text.Length;)
        {
            var c = text[i];
            if (c is '"' or '\'')
            {
                var (str, next) = StringAt(text, i);
                if (str is null)
                {
                    return depth;
                }

                i = next;
                continue;
            }

            if (c is '{' or '[')
            {
                depth++;
            }
            else if (c is '}' or ']')
            {
                depth--;
            }

            i++;
        }

        return depth;
    }

    /// <summary>An exact requirement: <c>=</c> and three numeric parts.</summary>
    [GeneratedRegex(@"^=\s*(?<version>[0-9]+\.[0-9]+\.[0-9]+)\z", RegexOptions.CultureInvariant)]
    private static partial Regex ExactVersion();

    /// <summary>
    /// One entry of the TOML subset: a header (<see cref="Value"/> null, <see cref="Path"/> its key parts) or a key, its
    /// <see cref="Path"/> its table's parts and its own. <see cref="Table"/> is the table it is in, empty at the root.
    /// </summary>
    private sealed record TomlEntry(IReadOnlyList<string> Table, IReadOnlyList<string> Path, string? Value);
}
