using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace MmoEngine.SimCore.Vehicles.Selection.FitCheck;

/// <summary>
/// Fit-check criterion (d), the shared interface unchanged (FR-030; contracts/selection-report.md#fit-check; research R12):
/// no file of the scenarios, formats, runners, <c>IVehicleEngine</c> or the other adapters references Rapier's library,
/// namespace or adapter types, and the adapter is built against <c>IVehicleEngine</c> alone.
/// </summary>
/// <remarks>
/// <para>
/// The shared files are those under <see cref="SharedPaths"/> and, once slice 2 adds them, <see cref="OptionalSharedPaths"/>:
/// the core with its formats, runners and <c>IVehicleEngine</c>; the vehicle scenarios, checks and divergence runner of the
/// server project; the agreement runners, the selection's own (<c>AgreementRunner.cs</c>, in process and in a child
/// process) among them; 015's browser host; and the other adapters. Build outputs and installed packages are left out.
/// The hosts that name every engine are not shared files, since a host builds each adapter's factory
/// (contracts/engine-adapter.md, Binding choice): the server project's project file, which references every adapter
/// (tasks.md T006), and its <c>EngineCatalog</c>; nor is the rest of the selection project, whose fit check reads
/// Rapier's adapter and crate. A reference to Rapier is the adapter's namespace (<c>MmoEngine.SimCore.Vehicles.Rapier</c>),
/// one of its types (<c>RapierEngine…</c>, <c>RapierSettings</c>, <c>RapierNative…</c>, <c>RapierJs…</c>), its library
/// (<c>mmo_vehicles_rapier</c>, the crate <c>rapier3d</c>) or its browser files (<c>rapier-engine</c>,
/// <c>rapier-glue</c>); the core's <c>EngineCode.Rapier</c> and the catalog's name <c>rapier</c> are not, since the core
/// names every engine it can record.
/// <c>RapierIsolationTests</c> holds the same list and search.
/// </para>
/// <para>
/// The adapter's half, read from its committed project rather than by compiling it (the build and
/// <c>RapierIsolationTests.TheRapierAdapterCompilesAgainstIVehicleEngine</c> compile it): its project references the core
/// and, as an analyzer only, the determinism analyzer, and no package or other assembly; and its <c>RapierEngine</c> and
/// <c>RapierEngineFactory</c> declare the core's <c>IVehicleEngine</c> and <c>IVehicleEngineFactory</c>. The declarations
/// are read in the adapter's code alone, its comments and string and character literals blanked (<see cref="CodeOnly"/>):
/// each type is declared exactly once, as a class whose base list holds the interface as an entry of its own (bare or
/// qualified with <c>MmoEngine.SimCore.Vehicles</c>), and no adapter file declares a type or <c>using</c> alias named
/// <c>IVehicleEngine</c> or <c>IVehicleEngineFactory</c>, which would hide the core's. With no such declaration, a bare
/// name binds to the core's interface: the adapter's namespace sits inside <c>MmoEngine.SimCore.Vehicles</c>, and its
/// project compiles against the core alone.
/// </para>
/// </remarks>
public static partial class IsolationCriterion
{
    /// <summary>The shared files and folders of slice 1, repository-relative with <c>/</c>, each of which must exist.</summary>
    public static IReadOnlyList<string> SharedPaths { get; } =
    [
        "src/MmoEngine.SimCore",
        "src/MmoEngine.SimCore.Vehicles.Server/Checks",
        "src/MmoEngine.SimCore.Vehicles.Server/VehicleScenarioCatalog.cs",
        "src/MmoEngine.SimCore.Vehicles.Server/VehicleStreamGenerator.cs",
        "src/MmoEngine.SimCore.Vehicles.Server/VehicleWorldGenerator.cs",
        "src/MmoEngine.SimCore.Vehicles.Server/SteadyStateSource.cs",
        "src/MmoEngine.SimCore.Vehicles.Server/DivergenceMeasurement.cs",
        "src/MmoEngine.SimCore.Vehicles.Server/DivergenceWindows.cs",
        "src/MmoEngine.SimCore.Vehicles.Server/DivergenceResultJson.cs",
        "src/MmoEngine.SimCore.Cli/Agreement",
        "src/MmoEngine.SimCore.Vehicles.Selection/Orchestration/AgreementRunner.cs",
        "src/MmoEngine.SimCore.Wasm",
        "tools/agreement",
        "src/MmoEngine.SimCore.Vehicles.Fixture",
        "src/MmoEngine.SimCore.Vehicles.Bepu",
    ];

    /// <summary>The shared folders slice 2 adds (Jolt's adapter and the three browser hosts), held apart once they exist.</summary>
    public static IReadOnlyList<string> OptionalSharedPaths { get; } =
    [
        "src/MmoEngine.SimCore.Vehicles.Jolt",
        "src/MmoEngine.SimCore.Vehicles.Fixture.Wasm",
        "src/MmoEngine.SimCore.Vehicles.Bepu.Wasm",
        "src/MmoEngine.SimCore.Vehicles.Jolt.Wasm",
    ];

    /// <summary>The adapter's project file, repository-relative with <c>/</c>.</summary>
    private const string ProjectFile = FitCheck.AdapterDirectory + "/MmoEngine.SimCore.Vehicles.Rapier.csproj";

    /// <summary>The core project, as the adapter's project references it.</summary>
    private const string CoreReference = @"..\MmoEngine.SimCore\MmoEngine.SimCore.csproj";

    /// <summary>The determinism analyzer project, which the adapter's project loads as an analyzer only.</summary>
    private const string AnalyzerReference = @"..\MmoEngine.SimCore.Analyzers\MmoEngine.SimCore.Analyzers.csproj";

    /// <summary>Build outputs and installed packages, never committed, so never searched.</summary>
    private static readonly string[] SkippedSegments = ["bin", "obj", "target", "node_modules", "test-results", "__pycache__"];

    /// <summary>
    /// Evaluates criterion <c>"d"</c> on the files under <paramref name="repositoryRoot"/>: always evaluated, a fail naming
    /// each shared file that references Rapier by its repository-relative path (with its line), each missing shared path,
    /// and each way the adapter's project is not built against the core's interfaces alone.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="repositoryRoot"/> is null or empty.</exception>
    public static CriterionResult Evaluate(string repositoryRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(repositoryRoot);
        var problems = new List<string>();
        var files = new List<string>();
        foreach (var relative in SharedPaths)
        {
            var path = FitCheck.Under(repositoryRoot, relative);
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                problems.Add($"the shared path {relative} does not exist");
                continue;
            }

            files.AddRange(Files(repositoryRoot, relative));
        }

        foreach (var relative in OptionalSharedPaths.Where(r => Directory.Exists(FitCheck.Under(repositoryRoot, r))))
        {
            files.AddRange(Files(repositoryRoot, relative));
        }

        var shared = files.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        foreach (var relative in shared)
        {
            var lines = Text(FitCheck.Under(repositoryRoot, relative)).Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var named = TypeOrNamespace().Match(lines[i]);
                if (!named.Success)
                {
                    named = LibraryOrFile().Match(lines[i]);
                }

                if (named.Success)
                {
                    problems.Add($"{relative}:{i + 1} references Rapier ({named.Value})");
                }
            }
        }

        CheckAdapter(repositoryRoot, problems);
        return problems.Count > 0
            ? new CriterionResult("d", false, false, string.Join("; ", problems))
            : new CriterionResult(
                "d",
                true,
                false,
                $"none of the {shared.Length} shared files (the core, the scenarios and checks, the agreement runners, the browser host and the other adapters) references Rapier's library, namespace or adapter types; the adapter's project references only the core, and RapierEngine and RapierEngineFactory implement IVehicleEngine and IVehicleEngineFactory");
    }

    /// <summary>The adapter's half: its project references the core and the analyzer only, and its engine and factory declare the core's interfaces.</summary>
    private static void CheckAdapter(string repositoryRoot, List<string> problems)
    {
        var projectPath = FitCheck.Under(repositoryRoot, ProjectFile);
        if (!File.Exists(projectPath))
        {
            problems.Add($"{ProjectFile} does not exist");
            return;
        }

        XDocument project;
        try
        {
            project = XDocument.Parse(Text(projectPath));
        }
        catch (XmlException ex)
        {
            problems.Add($"{ProjectFile} cannot be read: {ex.Message}");
            return;
        }

        var references = project.Descendants().Where(e => e.Name.LocalName == "ProjectReference").ToArray();
        var compiled = references.Where(r => !IsAnalyzerOnly(r)).Select(r => (string?)r.Attribute("Include")).ToArray();
        if (compiled.Length != 1 || compiled[0] != CoreReference)
        {
            problems.Add($"{ProjectFile} references [{string.Join(", ", compiled)}], not only the core {CoreReference}");
        }

        foreach (var analyzer in references.Where(IsAnalyzerOnly).Select(r => (string?)r.Attribute("Include")).Where(include => include != AnalyzerReference))
        {
            problems.Add($"{ProjectFile} loads {analyzer} as an analyzer, not only the determinism analyzer");
        }

        foreach (var other in project.Descendants().Where(e => e.Name.LocalName is "PackageReference" or "Reference" or "FrameworkReference"))
        {
            problems.Add($"{ProjectFile} references {other.Name.LocalName} {(string?)other.Attribute("Include")}, more than the core");
        }

        var sources = Files(repositoryRoot, FitCheck.AdapterDirectory)
            .Where(relative => relative.EndsWith(".cs", StringComparison.Ordinal))
            .Select(relative => (File: relative, Code: CodeOnly(Text(FitCheck.Under(repositoryRoot, relative)))))
            .ToArray();
        foreach (var (file, code) in sources)
        {
            foreach (Match shadow in Shadow().Matches(code))
            {
                var name = shadow.Groups["name"].Value;
                problems.Add($"{file}:{LineOf(code, shadow.Index)} declares a type or alias named {name}, which would hide the core's {name}");
            }
        }

        CheckDeclaration(sources, "RapierEngine", "IVehicleEngine", problems);
        CheckDeclaration(sources, "RapierEngineFactory", "IVehicleEngineFactory", problems);
    }

    /// <summary>
    /// Adds a problem unless the adapter's code declares a type named <paramref name="type"/> exactly once, as a class
    /// whose base list holds the core's <paramref name="contract"/> as one of its own entries (bare, or qualified with
    /// <c>MmoEngine.SimCore.Vehicles</c>, with or without <c>global::</c>), not inside another entry's type arguments.
    /// </summary>
    private static void CheckDeclaration(IReadOnlyList<(string File, string Code)> sources, string type, string contract, List<string> problems)
    {
        var declarations = sources
            .SelectMany(source => TypeDeclaration().Matches(source.Code)
                .Where(match => match.Groups["name"].Value == type)
                .Select(match => (source.File, source.Code, Match: match)))
            .ToArray();
        if (declarations.Length > 1)
        {
            problems.Add($"{FitCheck.AdapterDirectory} declares a type named {type} {declarations.Length} times ({string.Join(", ", declarations.Select(d => $"{d.File}:{LineOf(d.Code, d.Match.Index)}"))}), not once");
            return;
        }

        if (declarations.Length == 0
            || declarations[0].Match.Groups["kind"].Value != "class"
            || !BaseTypes(declarations[0].Code, declarations[0].Match.Index + declarations[0].Match.Length).Any(baseType => IsCoreType(baseType, contract)))
        {
            problems.Add($"no class {type} in {FitCheck.AdapterDirectory} declares {contract}");
        }
    }

    /// <summary>
    /// The entries of the base list of the type whose name ends at <paramref name="at"/> in <paramref name="code"/>, white
    /// space removed: after its type parameters and primary constructor parameters, from the <c>:</c> up to its
    /// <c>where</c>, body or <c>;</c>, split at the commas outside type arguments; none when it has no base list.
    /// </summary>
    private static List<string> BaseTypes(string code, int at)
    {
        var i = Balanced(code, SkipSpace(code, at), '<', '>');
        i = Balanced(code, SkipSpace(code, i), '(', ')');
        i = SkipSpace(code, i);
        var entries = new List<string>();
        if (i >= code.Length || code[i] != ':')
        {
            return entries;
        }

        var entry = new StringBuilder();
        var depth = 0;
        for (i++; i < code.Length; i++)
        {
            var c = code[i];
            if (depth == 0 && (c is '{' or ';' || (char.IsWhiteSpace(code[i - 1]) && WhereClause().IsMatch(code.AsSpan(i)))))
            {
                break;
            }

            depth += c switch { '<' or '(' or '[' => 1, '>' or ')' or ']' => -1, _ => 0 };
            if (c == ',' && depth == 0)
            {
                entries.Add(entry.ToString());
                entry.Clear();
            }
            else if (!char.IsWhiteSpace(c))
            {
                entry.Append(c);
            }
        }

        entries.Add(entry.ToString());
        return entries;
    }

    /// <summary>Whether a base list entry names the core's <paramref name="contract"/>.</summary>
    private static bool IsCoreType(string baseType, string contract)
    {
        var name = baseType.StartsWith("global::", StringComparison.Ordinal) ? baseType["global::".Length..] : baseType;
        return name == contract || name == "MmoEngine.SimCore.Vehicles." + contract;
    }

    /// <summary>The index after the <paramref name="open"/>…<paramref name="close"/> group at <paramref name="i"/>, nested groups included; <paramref name="i"/> when none starts there.</summary>
    private static int Balanced(string code, int i, char open, char close)
    {
        if (i >= code.Length || code[i] != open)
        {
            return i;
        }

        var depth = 0;
        for (; i < code.Length; i++)
        {
            if (code[i] == open)
            {
                depth++;
            }
            else if (code[i] == close && --depth == 0)
            {
                return i + 1;
            }
        }

        return i;
    }

    /// <summary>The index of the first character at or after <paramref name="i"/> that is not white space.</summary>
    private static int SkipSpace(string code, int i)
    {
        while (i < code.Length && char.IsWhiteSpace(code[i]))
        {
            i++;
        }

        return i;
    }

    /// <summary>The 1-based line of <paramref name="index"/> in <paramref name="text"/>.</summary>
    private static int LineOf(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;

    /// <summary>
    /// C# source with its comments and its string and character literals blanked, each of their characters a space but
    /// line ends, so a declaration is read in code only: <c>//</c> and <c>/* */</c> comments (doc comments among them);
    /// regular, verbatim (<c>@</c>) and raw (three or more quotes) strings, each also interpolated (<c>$</c>), the code
    /// of an interpolation's holes kept; and character literals.
    /// </summary>
    internal static string CodeOnly(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        var code = source.ToCharArray();
        var i = 0;
        while (i < source.Length)
        {
            i = SkipCode(source, i, code);
            if (i < source.Length)
            {
                // An unmatched closing brace outside any hole: plain code.
                i++;
            }
        }

        return new string(code);
    }

    /// <summary>
    /// Scans code from <paramref name="i"/>, blanking its comments and literals in <paramref name="code"/>, up to the first
    /// closing brace it did not open (an interpolation hole's end), returning that brace's index, or to the end.
    /// </summary>
    private static int SkipCode(string s, int i, char[] code)
    {
        var depth = 0;
        while (i < s.Length)
        {
            var c = s[i];
            var next = i + 1 < s.Length ? s[i + 1] : '\0';
            if (c == '/' && next == '/')
            {
                var end = s.IndexOf('\n', i);
                i = Blank(code, i, end < 0 ? s.Length : end);
            }
            else if (c == '/' && next == '*')
            {
                var end = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = Blank(code, i, end < 0 ? s.Length : end + 2);
            }
            else if (c == '\'')
            {
                var j = i + 1;
                while (j < s.Length && s[j] != '\'' && s[j] != '\n')
                {
                    j += s[j] == '\\' ? 2 : 1;
                }

                i = Blank(code, i, System.Math.Min(s.Length, j + 1));
            }
            else if (StringStart(s, i) is { } quote)
            {
                i = SkipString(s, i, quote, code);
            }
            else if (c == '{')
            {
                depth++;
                i++;
            }
            else if (c == '}')
            {
                if (depth == 0)
                {
                    return i;
                }

                depth--;
                i++;
            }
            else
            {
                i++;
            }
        }

        return i;
    }

    /// <summary>The index of the opening quote of the string literal that starts at <paramref name="i"/> (its <c>$</c> and <c>@</c> prefixes first), or null.</summary>
    private static int? StringStart(string s, int i)
    {
        var j = i;
        while (j < s.Length && s[j] is '$' or '@')
        {
            j++;
        }

        return j < s.Length && s[j] == '"' ? j : null;
    }

    /// <summary>
    /// Blanks the string literal at <paramref name="start"/> whose opening quote is at <paramref name="quote"/>, keeping its
    /// interpolation holes' code, and returns the index after it.
    /// </summary>
    private static int SkipString(string s, int start, int quote, char[] code)
    {
        var dollars = s.AsSpan(start, quote - start).Count('$');
        var verbatim = s.AsSpan(start, quote - start).Contains('@');
        var quotes = 0;
        while (quote + quotes < s.Length && s[quote + quotes] == '"')
        {
            quotes++;
        }

        if (!verbatim && quotes == 2)
        {
            return Blank(code, start, quote + 2);
        }

        var raw = !verbatim && quotes >= 3;
        var opening = raw ? quotes : 1;
        var holeBraces = raw ? System.Math.Max(dollars, 1) : 1;
        Blank(code, start, quote + opening);
        var i = quote + opening;
        while (i < s.Length)
        {
            var c = s[i];
            if (raw && c == '"' && s.AsSpan(i).StartsWith(new string('"', quotes), StringComparison.Ordinal))
            {
                return Blank(code, i, i + quotes);
            }

            if (!raw && c == '"')
            {
                if (verbatim && i + 1 < s.Length && s[i + 1] == '"')
                {
                    i = Blank(code, i, i + 2);
                    continue;
                }

                return Blank(code, i, i + 1);
            }

            if (!raw && !verbatim && c == '\\')
            {
                i = Blank(code, i, System.Math.Min(s.Length, i + 2));
                continue;
            }

            if (!raw && !verbatim && c == '\n')
            {
                return i;
            }

            if (dollars > 0 && c == '{')
            {
                var run = 0;
                while (i + run < s.Length && s[i + run] == '{')
                {
                    run++;
                }

                if (!raw && run >= 2)
                {
                    // {{ is a literal brace in a regular or verbatim interpolated string.
                    i = Blank(code, i, i + 2);
                    continue;
                }

                if (run >= holeBraces)
                {
                    i = Blank(code, i, i + run);
                    i = SkipCode(s, i, code);
                    var closing = 0;
                    while (closing < holeBraces && i < s.Length && s[i] == '}')
                    {
                        closing++;
                        i++;
                    }

                    Blank(code, i - closing, i);
                    continue;
                }
            }

            i = Blank(code, i, i + 1);
        }

        return i;
    }

    /// <summary>Blanks <paramref name="code"/> from <paramref name="start"/> to <paramref name="end"/>, line ends kept, and returns <paramref name="end"/>.</summary>
    private static int Blank(char[] code, int start, int end)
    {
        for (var i = start; i < end; i++)
        {
            if (code[i] is not ('\n' or '\r'))
            {
                code[i] = ' ';
            }
        }

        return end;
    }

    /// <summary>A project reference the build loads as an analyzer only (<c>OutputItemType="Analyzer"</c>, <c>ReferenceOutputAssembly="false"</c>).</summary>
    private static bool IsAnalyzerOnly(XElement reference) =>
        string.Equals((string?)reference.Attribute("OutputItemType"), "Analyzer", StringComparison.Ordinal)
        && string.Equals((string?)reference.Attribute("ReferenceOutputAssembly"), "false", StringComparison.OrdinalIgnoreCase);

    /// <summary>The files at or under <paramref name="relative"/>, repository-relative with <c>/</c>, outputs and packages left out, in ordinal order.</summary>
    private static IEnumerable<string> Files(string root, string relative)
    {
        var path = FitCheck.Under(root, relative);
        if (File.Exists(path))
        {
            return [relative];
        }

        if (!Directory.Exists(path))
        {
            return [];
        }

        return Directory.GetFiles(path, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(f => !f.Split('/').Any(segment => SkippedSegments.Contains(segment, StringComparer.Ordinal)))
            .Order(StringComparer.Ordinal);
    }

    /// <summary>The file's text, opened read-only.</summary>
    private static string Text(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>Rapier's namespace and adapter types, by their exact names.</summary>
    [GeneratedRegex(@"MmoEngine\.SimCore\.Vehicles\.Rapier|\bRapier(?:Engine|Settings|Native|Js)\w*", RegexOptions.CultureInvariant)]
    private static partial Regex TypeOrNamespace();

    /// <summary>Rapier's library, crate and browser files, in any letter case.</summary>
    [GeneratedRegex(@"mmo_vehicles_rapier|rapier3d|rapier-engine|rapier-glue", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LibraryOrFile();

    /// <summary>A type declaration: its kind (<c>class</c>, <c>struct</c>, <c>interface</c>, <c>enum</c> or <c>record</c>, a <c>record class</c> or <c>record struct</c> by its second word) and its name.</summary>
    [GeneratedRegex(@"\b(?:record\s+)?(?<kind>class|struct|interface|enum|record)\s+@?(?<name>[A-Za-z_][A-Za-z0-9_]*)", RegexOptions.CultureInvariant)]
    private static partial Regex TypeDeclaration();

    /// <summary>
    /// A type (class, struct, interface, enum, record or delegate) or <c>using</c> alias named <c>IVehicleEngine</c> or
    /// <c>IVehicleEngineFactory</c>, which would hide the core's interface from the adapter's code.
    /// </summary>
    [GeneratedRegex(@"\b(?:(?:record\s+)?(?:class|struct|interface|enum|record)\s+@?|delegate\s+[^;(){}=]*?\s@?)(?<name>IVehicleEngine(?:Factory)?)\b|\busing\s+@?(?<name>IVehicleEngine(?:Factory)?)\s*=", RegexOptions.CultureInvariant)]
    private static partial Regex Shadow();

    /// <summary>A base list's <c>where</c> clause, at the start of the text.</summary>
    [GeneratedRegex(@"^where\b", RegexOptions.CultureInvariant)]
    private static partial Regex WhereClause();
}
