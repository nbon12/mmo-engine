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
/// only) and <c>MmoEngine.SimCore.Vehicles.Bepu</c> (<c>MMO1001:system-numerics</c>; the core and the BepuPhysics
/// and BepuUtilities assemblies of T002's pinned packages, which the analyzer test project references, by
/// location). Rapier's row lands in Phase 8 (tasks.md T117) and Jolt's in Phase 12 (T147), both with
/// <c>MMO1008:interop</c>, <c>AllowUnsafeBlocks</c> and the interop generators run.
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

    /// <summary>The rows by adapter project name; each project lives at <c>src/&lt;name&gt;/</c>.</summary>
    private static readonly Dictionary<string, AdapterRow> AllRows = new(StringComparer.Ordinal)
    {
        ["MmoEngine.SimCore.Vehicles.Fixture"] = new(Exemption: null, References: () => [], RunInteropGenerators: false),
        ["MmoEngine.SimCore.Vehicles.Bepu"] = new(
            Exemption: "MMO1001:system-numerics",
            References: () =>
            [
                MetadataReference.CreateFromFile(typeof(BepuPhysics.Simulation).Assembly.Location),
                MetadataReference.CreateFromFile(typeof(BepuUtilities.Memory.BufferPool).Assembly.Location),
            ],
            RunInteropGenerators: false),
    };

    /// <summary>One row per analyzed vehicle adapter of slice 1, by project name.</summary>
    public static TheoryData<string> Adapters => [.. AllRows.Keys.Order(StringComparer.Ordinal)];

    /// <summary>
    /// FR-004: Given the adapter's committed sources, When they are compiled as the build compiles them (its own
    /// options, its package references, the core compiled in memory) and analyzed with exactly its declared
    /// exemption, Then there are zero compiler errors, so a missing reference cannot pass as a clean analysis, and
    /// zero analyzer diagnostics, suppressed ones included. The row's exemption is the one its project file
    /// declares (none for the fixture), and no committed source path has a <c>bin</c>, <c>obj</c> or
    /// <c>Microsoft.Interop.JavaScript.JSImportGenerator</c> segment. A failure lists every diagnostic, suppressed
    /// ones marked <c>[suppressed]</c>.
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
    /// assemblies and the core, and whether the interop source generators run first.
    /// </summary>
    private sealed record AdapterRow(string? Exemption, Func<IEnumerable<MetadataReference>> References, bool RunInteropGenerators);
}
