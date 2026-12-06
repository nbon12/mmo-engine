using System.Text;
using System.Text.RegularExpressions;

namespace MmoEngine.SimCore.Vehicles.Selection.FitCheck;

/// <summary>
/// Fit-check criterion (b), the manifest (contracts/selection-report.md#fit-check; research R12): Rapier's
/// <c>Cargo.toml</c> requires <c>rapier3d</c> at an exact <c>=MAJOR.MINOR.PATCH</c> version with
/// <c>enhanced-determinism</c> on and no SIMD feature (<c>simd8</c> or any other <c>simd</c> one), has no
/// <c>[patch]</c> section, its <c>Cargo.lock</c> pins <c>rapier3d</c> at that version and has a checksum for every crate
/// with a source, and every cargo command of its build scripts passes <c>--locked</c> (or <c>--frozen</c>, which implies
/// it).
/// </summary>
/// <remarks>
/// The manifest is read line by line, as the subset of TOML a dependency entry uses: the <c>rapier3d</c> key of
/// <c>[dependencies]</c> as a version string or an inline table (whose arrays may span lines), or a
/// <c>[dependencies.rapier3d]</c> table; <c>#</c> comments outside strings are ignored. A build script is a <c>.sh</c> file
/// of the crate folder, outside <c>target</c>; a cargo command is a line that runs <c>cargo</c> with a subcommand that
/// resolves or builds the dependency graph. Every file is opened read-only.
/// </remarks>
public static partial class ManifestCriterion
{
    /// <summary>The crate the manifest must pin.</summary>
    private const string Crate = "rapier3d";

    /// <summary>The determinism feature the crate needs (research R12).</summary>
    private const string DeterminismFeature = "enhanced-determinism";

    /// <summary>The cargo subcommands that resolve or build the dependency graph, which must run locked.</summary>
    private static readonly string[] ResolvingCommands =
        ["build", "check", "doc", "fetch", "install", "metadata", "run", "rustc", "test", "tree", "update", "vendor"];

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
        if (!File.Exists(manifestPath))
        {
            problems.Add("Cargo.toml is missing");
        }
        else
        {
            version = CheckManifest(Lines(manifestPath), problems);
        }

        var lockPath = Path.Combine(nativeDirectory, "Cargo.lock");
        var crates = 0;
        if (!File.Exists(lockPath))
        {
            problems.Add("Cargo.lock is missing: the crate graph is not locked");
        }
        else
        {
            crates = CheckLock(Lines(lockPath), version, problems);
        }

        var commands = CheckBuildScripts(nativeDirectory, problems);
        if (problems.Count > 0)
        {
            return new CriterionResult("b", false, false, string.Join("; ", problems));
        }

        return new CriterionResult(
            "b",
            true,
            false,
            $"{Crate} ={version} with {DeterminismFeature}, no SIMD feature (simd8 off), no [patch], Cargo.lock pinning {Crate} {version} with a checksum for each of its {crates} registry crates, and {commands} cargo build command{(commands == 1 ? string.Empty : "s")}, each --locked");
    }

    /// <summary>Checks the manifest's <c>rapier3d</c> requirement and sections, adding each problem; returns the pinned version, or null.</summary>
    private static string? CheckManifest(IReadOnlyList<string> lines, List<string> problems)
    {
        string? requirement = null;
        string? features = null;
        var found = false;
        var section = string.Empty;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = WithoutComment(lines[i]).Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith('['))
            {
                section = line.Trim('[', ']', ' ');
                if (line.StartsWith("[patch", StringComparison.Ordinal) || line.StartsWith("[[patch", StringComparison.Ordinal))
                {
                    problems.Add($"Cargo.toml has a {line} section: no [patch] may replace a crate");
                }

                continue;
            }

            if (section == "dependencies" && KeyOf(line) == Crate)
            {
                found = true;
                var value = ValueOf(line);
                if (value.StartsWith('"'))
                {
                    requirement = Unquote(value);
                    continue;
                }

                // An inline table, whose arrays may continue on the next lines until its closing brace.
                var table = new StringBuilder(value);
                while (Depth(table.ToString()) > 0 && i + 1 < lines.Count)
                {
                    table.Append(' ').Append(WithoutComment(lines[++i]).Trim());
                }

                requirement = TableValue(table.ToString(), "version");
                features = TableValue(table.ToString(), "features");
            }
            else if (section == "dependencies." + Crate)
            {
                found = true;
                var key = KeyOf(line);
                var value = new StringBuilder(ValueOf(line));
                while (Depth(value.ToString()) > 0 && i + 1 < lines.Count)
                {
                    value.Append(' ').Append(WithoutComment(lines[++i]).Trim());
                }

                if (key == "version")
                {
                    requirement = Unquote(value.ToString());
                }
                else if (key == "features")
                {
                    features = value.ToString();
                }
            }
        }

        if (!found)
        {
            problems.Add($"Cargo.toml's [dependencies] has no {Crate}");
            return null;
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

        var named = features is null ? [] : Quoted().Matches(features).Select(m => m.Groups["text"].Value).ToArray();
        if (!named.Contains(DeterminismFeature, StringComparer.Ordinal))
        {
            problems.Add($"{Crate} does not enable {DeterminismFeature}");
        }

        foreach (var simd in named.Where(feature => feature.StartsWith("simd", StringComparison.Ordinal)))
        {
            problems.Add($"{Crate} enables {simd}: SIMD must be off (simd8 off)");
        }

        return version;
    }

    /// <summary>Checks the lock file's checksums and its <c>rapier3d</c> entry, adding each problem; returns the count of crates with a source.</summary>
    private static int CheckLock(IReadOnlyList<string> lines, string? version, List<string> problems)
    {
        var packages = new List<Dictionary<string, string>>();
        Dictionary<string, string>? current = null;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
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

            if (current is not null && KeyOf(line) is { Length: > 0 } key && ValueOf(line) is { } value && value.StartsWith('"'))
            {
                current[key] = Unquote(value);
            }
        }

        var sourced = packages.Where(p => p.ContainsKey("source")).ToArray();
        foreach (var package in sourced.Where(p => !p.ContainsKey("checksum")))
        {
            problems.Add($"Cargo.lock has no checksum for {package.GetValueOrDefault("name")} {package.GetValueOrDefault("version")}");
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

        return sourced.Length;
    }

    /// <summary>Checks every cargo command of the crate's build scripts for <c>--locked</c>, adding each problem; returns how many there are.</summary>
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
            var lines = Lines(Path.Combine([nativeDirectory, .. script.Split('/')]));
            for (var i = 0; i < lines.Count; i++)
            {
                if (CargoCommand().Match(WithoutComment(lines[i])) is not { Success: true } command
                    || !ResolvingCommands.Contains(command.Groups["command"].Value, StringComparer.Ordinal))
                {
                    continue;
                }

                commands++;
                var arguments = command.Groups["arguments"].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (!arguments.Contains("--locked", StringComparer.Ordinal) && !arguments.Contains("--frozen", StringComparer.Ordinal))
                {
                    problems.Add($"{script}:{i + 1}: cargo {command.Groups["command"].Value} runs without --locked");
                }
            }
        }

        return commands;
    }

    /// <summary>The file's lines, LF or CRLF, opened read-only.</summary>
    private static List<string> Lines(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return [.. reader.ReadToEnd().Split('\n').Select(line => line.TrimEnd('\r'))];
    }

    /// <summary>The line up to its first <c>#</c> outside a double-quoted string.</summary>
    private static string WithoutComment(string line)
    {
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"' && (i == 0 || line[i - 1] != '\\'))
            {
                quoted = !quoted;
            }
            else if (line[i] == '#' && !quoted)
            {
                return line[..i];
            }
        }

        return line;
    }

    /// <summary>A <c>key = value</c> line's key, unquoted; empty when the line has none.</summary>
    private static string KeyOf(string line)
    {
        var equals = line.IndexOf('=', StringComparison.Ordinal);
        return equals <= 0 ? string.Empty : line[..equals].Trim().Trim('"');
    }

    /// <summary>A <c>key = value</c> line's value, trimmed.</summary>
    private static string ValueOf(string line)
    {
        var equals = line.IndexOf('=', StringComparison.Ordinal);
        return equals < 0 ? string.Empty : line[(equals + 1)..].Trim();
    }

    /// <summary>A quoted value's text, or the value as written when it is not quoted.</summary>
    private static string Unquote(string value) =>
        Quoted().Match(value) is { Success: true } match && match.Index == 0 ? match.Groups["text"].Value : value;

    /// <summary>The value of <paramref name="key"/> in an inline table, as written (a quoted one unquoted), or null.</summary>
    private static string? TableValue(string table, string key)
    {
        var match = Regex.Match(table, $@"(?:^|[{{,])\s*{Regex.Escape(key)}\s*=\s*(?<value>""[^""]*""|\[[^\]]*\]|[^,}}]+)", RegexOptions.CultureInvariant);
        if (!match.Success)
        {
            return null;
        }

        var value = match.Groups["value"].Value.Trim();
        return value.StartsWith('"') ? Unquote(value) : value;
    }

    /// <summary>How many braces and brackets are open at the end of <paramref name="text"/>, strings skipped.</summary>
    private static int Depth(string text)
    {
        var depth = 0;
        var quoted = false;
        foreach (var c in text)
        {
            if (c == '"')
            {
                quoted = !quoted;
            }
            else if (!quoted && c is '{' or '[')
            {
                depth++;
            }
            else if (!quoted && c is '}' or ']')
            {
                depth--;
            }
        }

        return depth;
    }

    /// <summary>An exact requirement: <c>=</c> and three numeric parts.</summary>
    [GeneratedRegex(@"^=\s*(?<version>[0-9]+\.[0-9]+\.[0-9]+)$", RegexOptions.CultureInvariant)]
    private static partial Regex ExactVersion();

    /// <summary>A double-quoted string.</summary>
    [GeneratedRegex(@"""(?<text>[^""]*)""", RegexOptions.CultureInvariant)]
    private static partial Regex Quoted();

    /// <summary>A command line running cargo, after any environment assignments, and its subcommand and arguments.</summary>
    [GeneratedRegex(@"^\s*(?:[A-Za-z_][A-Za-z0-9_]*=\S*\s+)*(?:\S*/)?cargo(?:\s+\+\S+)?\s+(?<command>[a-z-]+)(?<arguments>.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex CargoCommand();
}
