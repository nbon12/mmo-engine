using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Xunit;

namespace MmoEngine.SimCore.Analyzers.Tests;

/// <summary>
/// The adapters' backstop (FR-004, specs/016-vehicle-physics-selection/contracts/engine-adapter.md#analyzer): the
/// determinism analyzer, run in the test process over every committed source file of each analyzed vehicle
/// assembly, finds nothing outside that assembly's declared exemption, not even a suppressed diagnostic. As 015's
/// <see cref="BackstopTests"/> does for the core, it does not depend on the build having loaded the analyzer, so
/// <c>RunAnalyzers=false</c>, a CS9057 load failure, an <c>.editorconfig</c> severity or a <c>[SuppressMessage]</c>
/// cannot hide a violation from it.
/// </summary>
/// <remarks>
/// <para>
/// Each row compiles as the build does, through T012a's <see cref="AnalyzerHarness.AdapterCompilation"/>: the
/// project's committed <c>*.cs</c> files (no <c>bin</c> or <c>obj</c> segment, ordinal path order), against the
/// .NET 10 reference assemblies, the core compiled in memory from its committed sources (never a build output),
/// and the row's package assemblies; with the project's own options, here <c>AllowUnsafeBlocks</c> read from its
/// project file; with the analyzer seeing exactly the row's exemption as <c>build_property.MmoDeterminismExemption</c>,
/// the value the project file must itself declare; and, for a row that runs the interop source generators, with
/// the generated trees analyzed too.
/// </para>
/// <para>
/// The rows are the contract's table: <c>MmoEngine.SimCore.Vehicles.Fixture</c> (no exemption; the core reference
/// only), <c>MmoEngine.SimCore.Vehicles.Bepu</c> (<c>MMO1001:system-numerics</c>; the core and the BepuPhysics
/// and BepuUtilities assemblies of T002's pinned packages, which the analyzer test project references, by
/// location) and <c>MmoEngine.SimCore.Vehicles.Rapier</c> (tasks.md T117: <c>MMO1008:interop</c>, the core reference
/// only, <c>AllowUnsafeBlocks</c> on (T005), and T012a's interop generators run, so <c>RapierNative</c>'s
/// <c>[LibraryImport]</c> and <c>RapierJs</c>' <c>[JSImport]</c> bodiless partials compile, CS8795 otherwise, and the
/// generated <c>LibraryImports.g.cs</c> and <c>JSImports.g.cs</c> are analyzed with the adapter's sources). Jolt's
/// row lands in Phase 12 (T147), as Rapier's. Each row also states the <c>AllowUnsafeBlocks</c> its project file
/// must declare, so a project that turns unsafe code on or off is a failure here, not a silently different compile.
/// </para>
/// </remarks>
public sealed class AdapterBackstopTests
{
    /// <summary>The MSBuild property an adapter declares its one exemption in (FR-004).</summary>
    private const string ExemptionProperty = "MmoDeterminismExemption";

    /// <summary>The MSBuild property that turns on unsafe code, one of the project options the row compiles with.</summary>
    private const string AllowUnsafeProperty = "AllowUnsafeBlocks";

    /// <summary>
    /// The JSImport generator's assembly name, the directory segment Roslyn gives that generator's output trees. No
    /// committed source may sit under it, so only the generator's own <c>JSImports.g.cs</c> can carry T030's
    /// admission of <c>Unsafe.SkipInit</c>.
    /// </summary>
    private const string JSImportGeneratorSegment = "Microsoft.Interop.JavaScript.JSImportGenerator";

    /// <summary>The path ending of the LibraryImport generator's one output tree (contracts/engine-adapter.md#analyzer).</summary>
    private const string LibraryImportsSuffix = "Microsoft.Interop.LibraryImportGenerator/LibraryImports.g.cs";

    /// <summary>The path ending of the JSImport generator's one output tree, the only tree its admission reaches.</summary>
    private const string JSImportsSuffix = JSImportGeneratorSegment + "/JSImports.g.cs";

    /// <summary>The rows by adapter project name; each project lives at <c>src/&lt;name&gt;/</c>.</summary>
    private static readonly Dictionary<string, AdapterRow> AllRows = new(StringComparer.Ordinal)
    {
        ["MmoEngine.SimCore.Vehicles.Fixture"] = new(Exemption: null, References: () => [], RunInteropGenerators: false, AllowUnsafe: false),
        ["MmoEngine.SimCore.Vehicles.Bepu"] = new(
            Exemption: "MMO1001:system-numerics",
            References: () =>
            [
                MetadataReference.CreateFromFile(typeof(BepuPhysics.Simulation).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(BepuUtilities.Memory.BufferPool).Assembly.Location),
            ],
            RunInteropGenerators: false,
            AllowUnsafe: false),
        ["MmoEngine.SimCore.Vehicles.Rapier"] = new(Exemption: "MMO1008:interop", References: () => [], RunInteropGenerators: true, AllowUnsafe: true),
    };

    /// <summary>One row per analyzed vehicle adapter of slice 1 (the fixture, Bepu and Rapier), by project name.</summary>
    public static TheoryData<string> Adapters => [.. AllRows.Keys.Order(StringComparer.Ordinal)];

    /// <summary>
    /// FR-004: Given the adapter's committed sources, When they are compiled as the build compiles them (its own
    /// options, its package references, the core compiled in memory) and analyzed with exactly its declared
    /// exemption, Then there are zero compiler errors, so a missing reference cannot pass as a clean analysis, and
    /// zero analyzer diagnostics, suppressed ones included. The row's exemption is the one its project file
    /// declares (none for the fixture), as is its <c>AllowUnsafeBlocks</c> (on for Rapier only), and no committed
    /// source path has a <c>bin</c>, <c>obj</c> or <c>Microsoft.Interop.JavaScript.JSImportGenerator</c> segment. For a
    /// row that runs the interop generators (Rapier's), the analyzed compilation holds exactly one generated
    /// <c>LibraryImports.g.cs</c> and one generated <c>JSImports.g.cs</c>, so the adapter's <c>[LibraryImport]</c> and
    /// <c>[JSImport]</c> declarations were generated for and their output analyzed with its sources. A failure lists
    /// every diagnostic, suppressed ones marked <c>[suppressed]</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(Adapters))]
    public async Task EachAdapterHasNoDiagnosticOutsideItsExemption(string adapter)
    {
        var row = AllRows[adapter];
        var projectDirectory = $"src/{adapter}";
        var project = XDocument.Parse(AnalyzerHarness.ReadRepoText($"{projectDirectory}/{adapter}.csproj"));
        Assert.True(
            row.Exemption == Property(project, ExemptionProperty),
            $"{adapter}.csproj declares {ExemptionProperty} {Property(project, ExemptionProperty) ?? "(none)"}; the contract's row is {row.Exemption ?? "(none)"}.");
        var allowUnsafe = string.Equals(Property(project, AllowUnsafeProperty), "true", StringComparison.OrdinalIgnoreCase);
        Assert.True(
            allowUnsafe == row.AllowUnsafe,
            $"{adapter}.csproj declares {AllowUnsafeProperty} {Property(project, AllowUnsafeProperty) ?? "(none)"}; the contract's row has unsafe code {(row.AllowUnsafe ? "on" : "off")}.");

        var result = await AnalyzerHarness.AdapterCompilation(
            projectDirectory,
            row.Exemption,
            row.References(),
            allowUnsafe,
            row.RunInteropGenerators);

        var paths = result.SourceTrees.Select(t => t.FilePath).ToArray();
        Assert.NotEmpty(paths);
        Assert.All(paths, path =>
        {
            Assert.StartsWith(projectDirectory + "/", path, StringComparison.Ordinal);
            Assert.False(
                path.Split('/').Any(segment => segment is "bin" or "obj" or JSImportGeneratorSegment),
                $"{path} has a bin, obj or {JSImportGeneratorSegment} segment; the backstop analyzes committed sources only, and only the generator's own tree may carry its admission.");
        });
        Assert.True(
            result.CompilerErrors.Count == 0,
            $"{adapter}'s sources must compile in the backstop:{Environment.NewLine}{AnalyzerHarness.Describe(result.CompilerErrors)}");
        if (row.RunInteropGenerators)
        {
            var generated = result.GeneratedTrees.Select(t => t.FilePath.Replace('\\', '/')).ToArray();
            foreach (var suffix in new[] { LibraryImportsSuffix, JSImportsSuffix })
            {
                var count = generated.Count(path => path.EndsWith(suffix, StringComparison.Ordinal));
                Assert.True(
                    count == 1,
                    $"{adapter}'s analyzed compilation holds {count} generated trees ending {suffix}, not 1; its generated trees are: {(generated.Length == 0 ? "(none)" : string.Join(", ", generated))}.");
            }
        }

        Assert.True(
            result.Diagnostics.Count == 0,
            $"{adapter} must have no determinism diagnostic outside {row.Exemption ?? "(no exemption)"}, suppressed ones included:{Environment.NewLine}{AnalyzerHarness.Describe(result.Diagnostics)}");
    }

    /// <summary>The value of the project file's one <paramref name="name"/> property, or null when it declares none.</summary>
    private static string? Property(XDocument project, string name)
    {
        var values = project.Descendants()
            .Where(e => e.Name.LocalName == name)
            .Select(e => e.Value.Trim())
            .ToArray();
        Assert.True(values.Length <= 1, $"The project file declares {name} {values.Length} times.");
        return values.Length == 0 ? null : values[0];
    }

    /// <summary>
    /// One row: the exemption the analyzer sees (null for none), the row's package assemblies beyond the reference
    /// assemblies and the core, whether the interop source generators run first, and whether the project file turns
    /// unsafe code on (<c>AllowUnsafeBlocks</c>).
    /// </summary>
    private sealed record AdapterRow(string? Exemption, Func<IEnumerable<MetadataReference>> References, bool RunInteropGenerators, bool AllowUnsafe);
}
