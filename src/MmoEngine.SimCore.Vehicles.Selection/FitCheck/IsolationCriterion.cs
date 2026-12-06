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
/// <c>RapierEngineFactory</c> declare the core's <c>IVehicleEngine</c> and <c>IVehicleEngineFactory</c>.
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

        var sources = string.Join('\n', Files(repositoryRoot, FitCheck.AdapterDirectory)
            .Where(relative => relative.EndsWith(".cs", StringComparison.Ordinal))
            .Select(relative => Text(FitCheck.Under(repositoryRoot, relative))));
        if (!EngineDeclaration().IsMatch(sources))
        {
            problems.Add($"no class RapierEngine in {FitCheck.AdapterDirectory} declares IVehicleEngine");
        }

        if (!FactoryDeclaration().IsMatch(sources))
        {
            problems.Add($"no class RapierEngineFactory in {FitCheck.AdapterDirectory} declares IVehicleEngineFactory");
        }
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

    /// <summary><c>class RapierEngine</c> with <c>IVehicleEngine</c> among its base types.</summary>
    [GeneratedRegex(@"\bclass\s+RapierEngine\s*:[^{]*\bIVehicleEngine\b", RegexOptions.CultureInvariant)]
    private static partial Regex EngineDeclaration();

    /// <summary><c>class RapierEngineFactory</c> with <c>IVehicleEngineFactory</c> among its base types.</summary>
    [GeneratedRegex(@"\bclass\s+RapierEngineFactory\s*:[^{]*\bIVehicleEngineFactory\b", RegexOptions.CultureInvariant)]
    private static partial Regex FactoryDeclaration();
}
