using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Rapier;
using MmoEngine.SimCore.Vehicles.Selection.FitCheck;

namespace MmoEngine.SimCore.Vehicles.Tests.FitCheck;

/// <summary>
/// Fit-check criterion (d), the shared interface unchanged (FR-030; contracts/selection-report.md#fit-check: "no file of
/// the scenarios, formats, runners, <c>IVehicleEngine</c> or the other adapters references Rapier's library, namespace
/// or adapter types, and the adapter compiling against <c>IVehicleEngine</c>"; research.md R12; tasks.md T116).
/// </summary>
/// <remarks>
/// <para>
/// The shared files are <see cref="RapierRepositoryCopy.RequiredSharedPaths"/> (the core with its formats, runners and
/// <c>IVehicleEngine</c>; the vehicle scenarios, checks and divergence runner of the server project, but not its project
/// file, which references every adapter (tasks.md T006), or <c>EngineCatalog</c>, the hosts that name every engine; the
/// agreement runners, the selection's own <c>AgreementRunner.cs</c> among them; 015's browser host; and the fixture and
/// Bepu adapters) and, once slice 2 adds them, <see cref="RapierRepositoryCopy.OptionalSharedPaths"/>, with
/// build outputs and installed packages left out. A reference to Rapier is the adapter's namespace
/// (<c>MmoEngine.SimCore.Vehicles.Rapier</c>), one of its types (<c>RapierEngine…</c>, <c>RapierSettings</c>,
/// <c>RapierNative…</c>, <c>RapierJs…</c>), its library (<c>mmo_vehicles_rapier</c>, the crate <c>rapier3d</c>) or its
/// browser files (<c>rapier-engine</c>, <c>rapier-glue</c>). The engine code <c>EngineCode.Rapier</c> and the catalog's
/// name <c>rapier</c> are not: the core names every engine it can record.
/// </para>
/// <para>
/// The API these tests call (tasks.md T119), in <c>MmoEngine.SimCore.Vehicles.Selection.FitCheck</c>:
/// <c>IsolationCriterion.Evaluate(string repositoryRoot)</c>, returning a <c>CriterionResult(string Criterion, bool
/// Passed, bool NotEvaluated, string Evidence)</c> for criterion <c>"d"</c> that fails naming, by its
/// repository-relative path with <c>/</c>, each shared file that references Rapier.
/// </para>
/// </remarks>
public sealed class RapierIsolationTests
{
    /// <summary>
    /// Rows <c>(name, the shared file a reference is put in, the reference)</c>: the committed repository, an unchanged
    /// copy, and copies with one reference each, of every kind, in every kind of shared file. A reference that starts
    /// with <c>using </c> goes at the top of its file, any other at the end.
    /// </summary>
    public static TheoryData<string, string, string> Injections => new()
    {
        { "committed", string.Empty, string.Empty },
        { "unchanged-copy", string.Empty, string.Empty },
        { "namespace-in-another-adapter", "src/MmoEngine.SimCore.Vehicles.Bepu/BepuEngine.cs", "using MmoEngine.SimCore.Vehicles.Rapier;" },
        { "namespace-in-a-runner", "src/MmoEngine.SimCore/Batch/StreamRunner.cs", "// see MmoEngine.SimCore.Vehicles.Rapier" },
        { "factory-in-the-interface", "src/MmoEngine.SimCore/Vehicles/Engine/IVehicleEngine.cs", "// see RapierEngineFactory" },
        { "settings-in-a-format", "src/MmoEngine.SimCore/Formats/RecordedStream.cs", "// see RapierSettings.Rows" },
        { "engine-in-a-check", "src/MmoEngine.SimCore.Vehicles.Server/Checks/VehicleChecks.cs", "// see RapierEngine" },
        { "crate-in-the-scenarios", "src/MmoEngine.SimCore.Vehicles.Server/VehicleScenarioCatalog.cs", "// tuned against rapier3d" },
        { "binding-in-the-fixture-adapter", "src/MmoEngine.SimCore.Vehicles.Fixture/FixtureEngine.cs", "// see RapierJsCalls" },
        { "native-in-the-agreement-runner", "src/MmoEngine.SimCore.Cli/Agreement/AgreementManifest.cs", "// see RapierNativeCalls" },
        { "factory-in-the-selection-runner", "src/MmoEngine.SimCore.Vehicles.Selection/Orchestration/AgreementRunner.cs", "// see RapierEngineFactory" },
        { "library-in-a-browser-runner", "tools/agreement/lib/runtime.mjs", "// loads libmmo_vehicles_rapier.so" },
        { "glue-in-the-browser-host", "src/MmoEngine.SimCore.Wasm/Program.cs", "// see rapier-glue.mjs" },
    };

    /// <summary>
    /// contracts/selection-report.md#fit-check, criterion (d). Given the committed repository, read-only, When its shared
    /// files are searched for a reference to Rapier, Then there is none, and <c>IsolationCriterion.Evaluate</c> passes
    /// criterion <c>"d"</c>, evaluated, with evidence. Given a copy of the shared files and the adapter, unchanged, Then
    /// it passes too; and given a copy with one reference put in one shared file (the row's), Then this test's own
    /// search finds exactly that file, and the criterion fails, evaluated, its evidence naming the file's
    /// repository-relative path.
    /// </summary>
    [Theory]
    [MemberData(nameof(Injections))]
    public void NoSharedFileReferencesRapier(string row, string file, string reference)
    {
        if (row == "committed")
        {
            var shared = RapierRepositoryCopy.SharedFiles(RepoPaths.Root);
            Assert.Contains("src/MmoEngine.SimCore/Vehicles/Engine/IVehicleEngine.cs", shared);
            Assert.Contains("src/MmoEngine.SimCore.Vehicles.Bepu/BepuEngine.cs", shared);
            var references = RapierRepositoryCopy.References(RepoPaths.Root);
            Assert.True(references.Count == 0, $"shared files reference Rapier:{Environment.NewLine}{string.Join(Environment.NewLine, references)}");
            AssertEvaluated(IsolationCriterion.Evaluate(RepoPaths.Root), row, passes: true);
            return;
        }

        using var copy = RapierRepositoryCopy.Create("fit-check-isolation");
        if (file.Length > 0)
        {
            var path = RapierRepositoryCopy.Combine(copy.Path, file);
            Assert.True(File.Exists(path), $"{row}: {file} is not in the copy; the row names a shared file that does not exist");
            var text = File.ReadAllText(path, Encoding.UTF8);
            File.WriteAllText(
                path,
                reference.StartsWith("using ", StringComparison.Ordinal) ? reference + "\n" + text : text + "\n" + reference + "\n",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        var found = RapierRepositoryCopy.References(copy.Path);
        var result = IsolationCriterion.Evaluate(copy.Path);

        if (file.Length == 0)
        {
            Assert.True(found.Count == 0, $"{row}: the unchanged copy's shared files reference Rapier:{Environment.NewLine}{string.Join(Environment.NewLine, found)}");
            AssertEvaluated(result, row, passes: true);
        }
        else
        {
            Assert.True(
                found.Count == 1 && found[0].StartsWith(file + ":", StringComparison.Ordinal),
                $"{row}: this test's search found {found.Count} references, not one in {file}: {string.Join(" | ", found)}");
            AssertEvaluated(result, row, passes: false);
            Assert.True(result.Evidence.Contains(file, StringComparison.Ordinal), $"{row}: criterion (d) failed without naming {file}: \"{result.Evidence}\"");
        }
    }

    /// <summary>
    /// The adapter-half rows of <see cref="IsolationCriterionFailsWhenTheAdapterLeavesTheInterface"/>: each changes one
    /// file of a copy's adapter so that it is no longer built against the core's interfaces alone, and gives the problem
    /// criterion (d) names (after <see cref="ProjectFile"/> for a project change).
    /// </summary>
    public static TheoryData<string> AdapterChangeRows => [.. AdapterChanges.Keys];

    /// <summary>The adapter's project file, repository-relative with <c>/</c>.</summary>
    private const string ProjectFile = RapierRepositoryCopy.AdapterDirectory + "/MmoEngine.SimCore.Vehicles.Rapier.csproj";

    private const string CoreReference = @"..\MmoEngine.SimCore\MmoEngine.SimCore.csproj";

    private const string BepuReference = @"..\MmoEngine.SimCore.Vehicles.Bepu\MmoEngine.SimCore.Vehicles.Bepu.csproj";

    private const string AnalyzerReference = @"..\MmoEngine.SimCore.Analyzers\MmoEngine.SimCore.Analyzers.csproj";

    /// <summary>The adapter's project line before which a row adds a reference.</summary>
    private const string ExemptionLine = "<CompilerVisibleProperty Include=\"MmoDeterminismExemption\" />";

    private static readonly Dictionary<string, AdapterChange> AdapterChanges = new(StringComparer.Ordinal)
    {
        ["bepu-project-reference"] = new(
            "MmoEngine.SimCore.Vehicles.Rapier.csproj",
            $"<ProjectReference Include=\"{CoreReference}\" />",
            $"<ProjectReference Include=\"{CoreReference}\" /><ProjectReference Include=\"{BepuReference}\" />",
            $"{ProjectFile} references [{CoreReference}, {BepuReference}], not only the core {CoreReference}"),
        ["core-reference-removed"] = new(
            "MmoEngine.SimCore.Vehicles.Rapier.csproj",
            $"<ProjectReference Include=\"{CoreReference}\" />",
            string.Empty,
            $"{ProjectFile} references [], not only the core {CoreReference}"),
        ["package-reference"] = new(
            "MmoEngine.SimCore.Vehicles.Rapier.csproj",
            ExemptionLine,
            ExemptionLine + "<PackageReference Include=\"x\" Version=\"1.0.0\" />",
            $"{ProjectFile} references PackageReference x, more than the core"),
        ["assembly-reference"] = new(
            "MmoEngine.SimCore.Vehicles.Rapier.csproj",
            ExemptionLine,
            ExemptionLine + "<Reference Include=\"y\" />",
            $"{ProjectFile} references Reference y, more than the core"),
        ["framework-reference"] = new(
            "MmoEngine.SimCore.Vehicles.Rapier.csproj",
            ExemptionLine,
            ExemptionLine + "<FrameworkReference Include=\"Microsoft.AspNetCore.App\" />",
            $"{ProjectFile} references FrameworkReference Microsoft.AspNetCore.App, more than the core"),
        ["another-analyzer"] = new(
            "MmoEngine.SimCore.Vehicles.Rapier.csproj",
            $"Include=\"{AnalyzerReference}\"",
            $"Include=\"{BepuReference}\"",
            $"{ProjectFile} loads {BepuReference} as an analyzer, not only the determinism analyzer"),
        ["engine-leaves-the-interface"] = new(
            "RapierEngine.cs",
            "class RapierEngine : IVehicleEngine",
            "class RapierEngine : System.IDisposable",
            $"no class RapierEngine in {RapierRepositoryCopy.AdapterDirectory} declares IVehicleEngine"),
        ["factory-leaves-the-interface"] = new(
            "RapierEngineFactory.cs",
            "class RapierEngineFactory : IVehicleEngineFactory",
            "class RapierEngineFactory",
            $"no class RapierEngineFactory in {RapierRepositoryCopy.AdapterDirectory} declares IVehicleEngineFactory"),
        ["project-missing"] = new("MmoEngine.SimCore.Vehicles.Rapier.csproj", null, null, $"{ProjectFile} does not exist"),
        ["project-not-xml"] = new("MmoEngine.SimCore.Vehicles.Rapier.csproj", null, "<Project", $"{ProjectFile} cannot be read: "),
        ["engine-declared-only-in-a-comment"] = new(
            "RapierEngine.cs",
            "class RapierEngine : IVehicleEngine",
            "class RapierEngine : System.IDisposable // class RapierEngine : IVehicleEngine",
            $"no class RapierEngine in {RapierRepositoryCopy.AdapterDirectory} declares IVehicleEngine"),
        ["engine-declared-only-in-comments-and-literals"] = new(
            "RapierEngine.cs",
            null,
            EngineInCommentsAndLiterals,
            $"no class RapierEngine in {RapierRepositoryCopy.AdapterDirectory} declares IVehicleEngine"),
        ["engine-interface-as-a-type-argument"] = new(
            "RapierEngine.cs",
            "class RapierEngine : IVehicleEngine",
            "class RapierEngine : System.IEquatable<IVehicleEngine>",
            $"no class RapierEngine in {RapierRepositoryCopy.AdapterDirectory} declares IVehicleEngine"),
        ["engine-declared-twice"] = new(
            "RapierEngineNested.cs",
            null,
            "namespace MmoEngine.SimCore.Vehicles.Rapier.Nested;\n\npublic sealed class RapierEngine : IVehicleEngine\n{\n}\n",
            $"{RapierRepositoryCopy.AdapterDirectory} declares a type named RapierEngine 2 times ({RapierRepositoryCopy.AdapterDirectory}/RapierEngine.cs:",
            NewFile: true),
        ["engine-interface-shadowed"] = new(
            "RapierShadow.cs",
            null,
            "namespace MmoEngine.SimCore.Vehicles.Rapier;\n\npublic interface IVehicleEngine\n{\n}\n",
            $"{RapierRepositoryCopy.AdapterDirectory}/RapierShadow.cs:3 declares a type or alias named IVehicleEngine, which would hide the core's IVehicleEngine",
            NewFile: true),
        ["factory-interface-aliased"] = new(
            "RapierEngineFactory.cs",
            "using System;",
            "using System;\nusing IVehicleEngineFactory = System.IDisposable;",
            $"{RapierRepositoryCopy.AdapterDirectory}/RapierEngineFactory.cs:2 declares a type or alias named IVehicleEngineFactory, which would hide the core's IVehicleEngineFactory"),
    };

    /// <summary>
    /// A <c>RapierEngine.cs</c> whose class leaves <c>IVehicleEngine</c> while its comments and its string and character
    /// literals of every kind spell the declaration that would satisfy a search of the text.
    /// </summary>
    private const string EngineInCommentsAndLiterals = """""
        namespace MmoEngine.SimCore.Vehicles.Rapier;

        /// <summary>Was <c>class RapierEngine : IVehicleEngine</c>.</summary>
        /* class RapierEngine : IVehicleEngine { } */
        public sealed class RapierEngine : System.IDisposable
        {
            private const string Regular = "class RapierEngine : IVehicleEngine {";
            private const string Verbatim = @"class RapierEngine : IVehicleEngine "" {";
            private const string Raw = """"
                class RapierEngine : IVehicleEngine {
                """";
            private static readonly string Interpolated = $"{Regular.Length} class RapierEngine : IVehicleEngine {{";
            private const char Quote = '"';

            public void Dispose()
            {
            }
        }
        """"";

    /// <summary>
    /// Rows <c>(name, C# source, the code it keeps, separated by <c>|</c>)</c>: every comment and literal of the source
    /// holds <c>Hidden</c>, and every kept piece of code is outside them.
    /// </summary>
    public static TheoryData<string, string, string> CodeOnlyCases => new()
    {
        { "line-comment", "class Kept1 { } // Hidden class RapierEngine : IVehicleEngine", "class Kept1 { }" },
        { "block-and-doc-comments", "/* Hidden\n Hidden */ class Kept2 { }\n/// <summary>Hidden</summary>\nclass Kept3 { }", "class Kept2 { }|class Kept3 { }" },
        { "regular-string", "var s = \"Hidden \\\" Hidden // Hidden\"; class Kept4 { }", "var s = |; class Kept4 { }" },
        { "verbatim-string", "var s = @\"Hidden \"\" Hidden\nHidden\"; class Kept5 { }", "var s = |; class Kept5 { }" },
        { "raw-string", "var s = \"\"\"\n    Hidden \"\" Hidden\n    \"\"\"; class Kept6 { }", "var s = |; class Kept6 { }" },
        { "interpolated-string", "var s = $\"Hidden {Kept7(\"Hidden\")} Hidden {{Hidden}}\"; class Kept8 { }", "Kept7(|; class Kept8 { }" },
        { "raw-interpolated-string", "var s = $$\"\"\"Hidden {Hidden} {{Kept9}} Hidden\"\"\"; class Kept10 { }", "Kept9|; class Kept10 { }" },
        { "verbatim-interpolated-string", "var s = $@\"Hidden {Kept11} \"\"Hidden\"\"\"; class Kept12 { }", "Kept11|; class Kept12 { }" },
        { "character-literals", "var a = '\"'; var b = '\\''; class Kept13 { }", "var a = |; var b = |; class Kept13 { }" },
    };

    /// <summary>
    /// contracts/selection-report.md#fit-check, criterion (d)'s second half ("the adapter compiling against
    /// <c>IVehicleEngine</c>"), as <c>IsolationCriterion</c> reads it from the adapter's committed files. Given a copy of
    /// the shared files and the adapter whose shared files reference no Rapier name, with one change to the adapter (the
    /// row's): a Bepu project reference beside the core's, the core's reference removed, a package, assembly or framework
    /// reference, another project loaded as the analyzer, <c>RapierEngine</c> no longer declaring <c>IVehicleEngine</c> or
    /// <c>RapierEngineFactory</c> no longer declaring <c>IVehicleEngineFactory</c>, the project removed, a project that
    /// is not XML; <c>RapierEngine</c> leaving <c>IVehicleEngine</c> while a comment on its line, or the comments and string
    /// and character literals of every kind in its file, spell <c>class RapierEngine : IVehicleEngine</c>, or naming it
    /// only as a type argument of another base type; a second <c>RapierEngine</c> declared in another namespace; an
    /// interface named <c>IVehicleEngine</c> declared in the adapter's namespace, which would hide the core's; or a
    /// <c>using</c> alias named <c>IVehicleEngineFactory</c>, When <c>IsolationCriterion.Evaluate</c> runs on the copy,
    /// Then criterion <c>"d"</c> is evaluated and fails, its evidence holding the row's problem (for a shadow, the file and
    /// line that declares it), and no shared-file reference to Rapier (so the adapter's half alone fails it).
    /// </summary>
    [Theory]
    [MemberData(nameof(AdapterChangeRows))]
    public void IsolationCriterionFailsWhenTheAdapterLeavesTheInterface(string row)
    {
        var change = AdapterChanges[row];
        using var copy = RapierRepositoryCopy.Create("fit-check-isolation-adapter");
        var path = RapierRepositoryCopy.Combine(copy.Path, RapierRepositoryCopy.AdapterDirectory + "/" + change.File);
        Assert.True(File.Exists(path) != change.NewFile, $"{row}: {change.File} is {(change.NewFile ? "already" : "not")} in the copy's adapter");
        if (change.Old is { } old)
        {
            var text = File.ReadAllText(path, Encoding.UTF8);
            var at = text.IndexOf(old, StringComparison.Ordinal);
            Assert.True(
                at >= 0 && text.IndexOf(old, at + old.Length, StringComparison.Ordinal) < 0,
                $"{row}: {change.File} must hold {old} exactly once for the change");
            File.WriteAllText(path, string.Concat(text.AsSpan(0, at), change.New, text.AsSpan(at + old.Length)), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        else if (change.New is { } replacement)
        {
            File.WriteAllText(path, replacement, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        else
        {
            File.Delete(path);
        }

        var found = RapierRepositoryCopy.References(copy.Path);
        var result = IsolationCriterion.Evaluate(copy.Path);

        Assert.True(found.Count == 0, $"{row}: the copy's shared files reference Rapier:{Environment.NewLine}{string.Join(Environment.NewLine, found)}");
        AssertEvaluated(result, row, passes: false);
        Assert.True(result.Evidence.Contains(change.Problem, StringComparison.Ordinal), $"{row}: criterion (d)'s evidence does not hold \"{change.Problem}\": \"{result.Evidence}\"");
        Assert.DoesNotContain("references Rapier (", result.Evidence, StringComparison.Ordinal);
    }

    /// <summary>
    /// How criterion (d) reads the adapter's declarations (contracts/selection-report.md#fit-check, the (d) row: "read in
    /// the adapter's code alone, its comments and string and character literals blanked"). Given a C# source whose
    /// comments (line, block, doc) or literals (regular, verbatim, raw, interpolated in each form, character) all hold
    /// <c>Hidden</c>, beside code that is outside them, When <c>IsolationCriterion.CodeOnly</c> reads it, Then the result
    /// has the source's length and line ends, every character is the source's or a space, no <c>Hidden</c> is left, and
    /// every kept piece of code (an interpolation hole's among them) is unchanged at its place.
    /// </summary>
    [Theory]
    [MemberData(nameof(CodeOnlyCases))]
    public void CodeOnlyBlanksCommentsAndLiteralsAndKeepsCode(string row, string source, string kept)
    {
        var code = IsolationCriterion.CodeOnly(source);

        Assert.Equal(source.Length, code.Length);
        Assert.Equal(LineEnds(source), LineEnds(code));
        for (var i = 0; i < source.Length; i++)
        {
            Assert.True(code[i] == source[i] || code[i] == ' ', $"{row}: character {i} is '{code[i]}', neither the source's '{source[i]}' nor a space");
        }

        Assert.DoesNotContain("Hidden", code, StringComparison.Ordinal);
        foreach (var piece in kept.Split('|'))
        {
            var at = source.IndexOf(piece, StringComparison.Ordinal);
            Assert.True(at >= 0 && source.IndexOf(piece, at + 1, StringComparison.Ordinal) < 0, $"{row}: the source must hold \"{piece}\" exactly once");
            Assert.True(
                string.CompareOrdinal(code, at, piece, 0, piece.Length) == 0,
                $"{row}: the code at {at} is \"{code.Substring(at, piece.Length)}\", not the kept \"{piece}\"; the code: \"{code}\"");
        }
    }

    /// <summary>The indexes of <paramref name="text"/>'s line feeds.</summary>
    private static int[] LineEnds(string text) => [.. Enumerable.Range(0, text.Length).Where(i => text[i] == '\n')];

    /// <summary>
    /// contracts/selection-report.md#fit-check, criterion (d)'s second half ("the adapter compiling against
    /// <c>IVehicleEngine</c>"), and the shared interface unchanged (contracts/engine-adapter.md#interface). Given the
    /// committed Rapier project and the assembly the build compiled from it, Then the project references exactly the
    /// core (<c>..\MmoEngine.SimCore\MmoEngine.SimCore.csproj</c>) and the analyzer (as an analyzer, its assembly not
    /// referenced), and no package or assembly; the compiled adapter references no <c>MmoEngine</c> assembly but the core
    /// and no Bepu assembly; <see cref="RapierEngine"/> implements the core's <see cref="IVehicleEngine"/> (with
    /// <see cref="IDisposable"/>) and <see cref="RapierEngineFactory"/> the core's <see cref="IVehicleEngineFactory"/>, each
    /// member by a method the adapter's type declares; and the two interfaces declare exactly the contract's members,
    /// <see cref="IVehicleEngine"/> extending <see cref="IDisposable"/> only.
    /// </summary>
    [Fact]
    public void TheRapierAdapterCompilesAgainstIVehicleEngine()
    {
        const string projectFile = RapierRepositoryCopy.AdapterDirectory + "/MmoEngine.SimCore.Vehicles.Rapier.csproj";
        var project = XDocument.Parse(RepoPaths.ReadAllText(projectFile.Split('/')));
        var projectReferences = project.Descendants().Where(e => e.Name.LocalName == "ProjectReference").ToArray();
        Assert.Equal(
            new[] { @"..\MmoEngine.SimCore\MmoEngine.SimCore.csproj" },
            projectReferences.Where(r => !IsAnalyzerOnly(r)).Select(r => (string?)r.Attribute("Include")));
        Assert.Equal(
            new[] { @"..\MmoEngine.SimCore.Analyzers\MmoEngine.SimCore.Analyzers.csproj" },
            projectReferences.Where(IsAnalyzerOnly).Select(r => (string?)r.Attribute("Include")));
        var otherReferences = project.Descendants().Where(e => e.Name.LocalName is "PackageReference" or "Reference" or "FrameworkReference").ToArray();
        Assert.True(otherReferences.Length == 0, $"{projectFile} references more than the core: {string.Join(", ", otherReferences.Select(e => e.ToString(SaveOptions.DisableFormatting)))}");

        var assembly = typeof(RapierEngine).Assembly;
        Assert.Equal("MmoEngine.SimCore.Vehicles.Rapier", assembly.GetName().Name);
        Assert.Equal("MmoEngine.SimCore", typeof(IVehicleEngine).Assembly.GetName().Name);
        var engineAssemblies = assembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .Where(name => name.StartsWith("MmoEngine", StringComparison.Ordinal) || name.StartsWith("Bepu", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal);
        Assert.Equal(new[] { "MmoEngine.SimCore" }, engineAssemblies);

        AssertImplements(typeof(RapierEngine), typeof(IVehicleEngine));
        AssertImplements(typeof(RapierEngine), typeof(IDisposable));
        AssertImplements(typeof(RapierEngineFactory), typeof(IVehicleEngineFactory));

        Assert.Equal(
            new[]
            {
                "MmoEngine.SimCore.Vehicles.EngineIdentity get_Identity()",
                "MmoEngine.SimCore.Vehicles.EngineResult Begin(System.ReadOnlySpan<System.UInt32>)",
                "MmoEngine.SimCore.Vehicles.EngineResult Load(System.ReadOnlySpan<MmoEngine.SimCore.Vehicles.StaticTriangle>, MmoEngine.SimCore.Vehicles.CompiledVehicleConfig)",
                "MmoEngine.SimCore.Vehicles.EngineResult Step(System.ReadOnlySpan<MmoEngine.SimCore.Vehicles.VehicleBody>, System.Span<MmoEngine.SimCore.Vehicles.VehicleBody>, System.Single)",
                "property MmoEngine.SimCore.Vehicles.EngineIdentity Identity",
            }.Order(StringComparer.Ordinal),
            DeclaredMembers(typeof(IVehicleEngine)));
        Assert.Equal(new[] { typeof(IDisposable) }, typeof(IVehicleEngine).GetInterfaces());
        Assert.Equal(
            new[]
            {
                "MmoEngine.SimCore.Vehicles.EngineIdentity get_Identity()",
                "MmoEngine.SimCore.Vehicles.IVehicleEngine Create()",
                "property MmoEngine.SimCore.Vehicles.EngineIdentity Identity",
            }.Order(StringComparer.Ordinal),
            DeclaredMembers(typeof(IVehicleEngineFactory)));
        Assert.Empty(typeof(IVehicleEngineFactory).GetInterfaces());
    }

    /// <summary>
    /// One change to the copy's adapter: in <see cref="File"/> (adapter-relative), <see cref="Old"/> replaced once by
    /// <see cref="New"/>; with no <see cref="Old"/>, the file written as <see cref="New"/> (a file the adapter does not
    /// have when <see cref="NewFile"/>), or deleted when that is null too. <see cref="Problem"/> is the text criterion
    /// (d)'s evidence holds.
    /// </summary>
    private sealed record AdapterChange(string File, string? Old, string? New, string Problem, bool NewFile = false);

    private static void AssertEvaluated(CriterionResult result, string row, bool passes)
    {
        Assert.Equal("d", result.Criterion);
        Assert.False(result.NotEvaluated, $"{row}: criterion (d) is static and is always evaluated");
        Assert.False(string.IsNullOrWhiteSpace(result.Evidence), $"{row}: criterion (d) has no evidence");
        Assert.True(result.Passed == passes, $"{row}: criterion (d) {(result.Passed ? "passed" : "failed")}, expected to {(passes ? "pass" : "fail")}: \"{result.Evidence}\"");
    }

    /// <summary>A project reference the build loads as an analyzer only (<c>OutputItemType="Analyzer"</c>, <c>ReferenceOutputAssembly="false"</c>).</summary>
    private static bool IsAnalyzerOnly(XElement reference) =>
        string.Equals((string?)reference.Attribute("OutputItemType"), "Analyzer", StringComparison.Ordinal)
        && string.Equals((string?)reference.Attribute("ReferenceOutputAssembly"), "false", StringComparison.OrdinalIgnoreCase);

    /// <summary><paramref name="type"/> implements <paramref name="contract"/>, every member by a method <paramref name="type"/> declares.</summary>
    private static void AssertImplements(Type type, Type contract)
    {
        Assert.True(contract.IsAssignableFrom(type), $"{type.Name} does not implement {contract.FullName} of {contract.Assembly.GetName().Name}");
        var map = type.GetInterfaceMap(contract);
        Assert.NotEmpty(map.TargetMethods);
        foreach (var target in map.TargetMethods)
        {
            Assert.True(target.DeclaringType == type, $"{type.Name} implements {contract.Name}'s {target.Name} through {target.DeclaringType?.FullName}, not a method of its own");
        }
    }

    /// <summary>Every member <paramref name="type"/> itself declares, as <c>&lt;return&gt; &lt;name&gt;(&lt;parameters&gt;)</c> or <c>property &lt;type&gt; &lt;name&gt;</c>, in ordinal order.</summary>
    private static IEnumerable<string> DeclaredMembers(Type type) =>
        type.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Select(member => member switch
            {
                MethodInfo method => $"{Name(method.ReturnType)} {method.Name}({string.Join(", ", method.GetParameters().Select(p => Name(p.ParameterType)))})",
                PropertyInfo property => $"property {Name(property.PropertyType)} {property.Name}",
                _ => $"{member.MemberType} {member.Name}",
            })
            .Order(StringComparer.Ordinal);

    private static string Name(Type type) => type.IsGenericType
        ? $"{type.Namespace}.{type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)]}<{string.Join(", ", type.GetGenericArguments().Select(Name))}>"
        : type.FullName ?? type.Name;
}

/// <summary>
/// The files criterion (d) holds apart from Rapier, this test project's own search of them, and temporary copies of
/// them with Rapier's adapter for the fit-check tests (tasks.md T116). Copies are <see cref="TempDirectories"/>
/// directories, each committed file opened read-only, so tests stay parallel-safe and rerun-safe.
/// </summary>
internal static partial class RapierRepositoryCopy
{
    /// <summary>Rapier's adapter, whose every file criterion (f) counts.</summary>
    public const string AdapterDirectory = "src/MmoEngine.SimCore.Vehicles.Rapier";

    /// <summary>Rapier's manifest-only crate, which criterion (b) reads (research.md R12).</summary>
    public const string NativeDirectory = AdapterDirectory + "/native";

    /// <summary>
    /// The shared files and folders of slice 1, each committed: the scenarios, formats, runners, <c>IVehicleEngine</c>
    /// and the other adapters (contracts/selection-report.md#fit-check, criterion (d)).
    /// </summary>
    public static readonly string[] RequiredSharedPaths =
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
    public static readonly string[] OptionalSharedPaths =
    [
        "src/MmoEngine.SimCore.Vehicles.Jolt",
        "src/MmoEngine.SimCore.Vehicles.Fixture.Wasm",
        "src/MmoEngine.SimCore.Vehicles.Bepu.Wasm",
        "src/MmoEngine.SimCore.Vehicles.Jolt.Wasm",
    ];

    /// <summary>Build outputs and installed packages, never committed, so never searched, counted or copied.</summary>
    private static readonly string[] SkippedSegments = ["bin", "obj", "target", "node_modules", "test-results", "__pycache__"];

    /// <summary>Every shared file under <paramref name="root"/>, repository-relative with <c>/</c>, in ordinal order.</summary>
    public static IReadOnlyList<string> SharedFiles(string root)
    {
        var files = new List<string>();
        foreach (var relative in RequiredSharedPaths)
        {
            var path = Combine(root, relative);
            Assert.True(File.Exists(path) || Directory.Exists(path), $"the shared path {relative} does not exist under {root}");
            files.AddRange(Files(root, relative));
        }

        foreach (var relative in OptionalSharedPaths.Where(r => Directory.Exists(Combine(root, r))))
        {
            files.AddRange(Files(root, relative));
        }

        return [.. files.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    /// <summary>Each reference to Rapier in a shared file under <paramref name="root"/>, as <c>&lt;path&gt;:&lt;line&gt;: &lt;text&gt;</c>.</summary>
    public static IReadOnlyList<string> References(string root)
    {
        var references = new List<string>();
        foreach (var relative in SharedFiles(root))
        {
            string text;
            using (var stream = new FileStream(Combine(root, relative), FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            {
                text = reader.ReadToEnd();
            }

            var lines = text.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (TypeOrNamespace().IsMatch(lines[i]) || LibraryOrFile().IsMatch(lines[i]))
                {
                    references.Add($"{relative}:{i + 1}: {lines[i].Trim()}");
                }
            }
        }

        return references;
    }

    /// <summary>
    /// A new copy, named after <paramref name="prefix"/>, holding at their repository-relative places the shared files,
    /// Rapier's adapter and the pin files of <c>simcore/vehicles/engines/</c>, without build outputs or packages.
    /// </summary>
    public static TempDirectory Create(string prefix)
    {
        var copy = TempDirectories.Create(prefix);
        try
        {
            foreach (var relative in RequiredSharedPaths
                .Concat(OptionalSharedPaths.Where(r => Directory.Exists(Combine(RepoPaths.Root, r))))
                .Append(AdapterDirectory)
                .Append("simcore/vehicles/engines"))
            {
                CopyTree(RepoPaths.Root, relative, copy.Path);
            }
        }
        catch
        {
            copy.Dispose();
            throw;
        }

        return copy;
    }

    /// <summary>
    /// Copies the file or folder at <paramref name="relative"/> under <paramref name="sourceRoot"/>, each file opened
    /// read-only, to the same place under <paramref name="targetRoot"/>, leaving out build outputs and packages.
    /// </summary>
    public static void CopyTree(string sourceRoot, string relative, string targetRoot)
    {
        foreach (var file in Files(sourceRoot, relative))
        {
            var target = Combine(targetRoot, file);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = new FileStream(Combine(sourceRoot, file), FileMode.Open, FileAccess.Read, FileShare.Read);
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
        }
    }

    /// <summary><paramref name="relative"/>, a repository-relative path with <c>/</c>, under <paramref name="root"/>.</summary>
    public static string Combine(string root, string relative) => Path.Combine([root, .. relative.Split('/')]);

    /// <summary>The files at or under <paramref name="relative"/>, repository-relative with <c>/</c>, outputs and packages left out.</summary>
    private static IEnumerable<string> Files(string root, string relative)
    {
        var path = Combine(root, relative);
        if (File.Exists(path))
        {
            return [relative];
        }

        if (!Directory.Exists(path))
        {
            return [];
        }

        var files = Directory.GetFiles(path, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(f => !f.Split('/').Any(segment => SkippedSegments.Contains(segment, StringComparer.Ordinal)))
            .ToArray();
        Array.Sort(files, StringComparer.Ordinal);
        return files;
    }

    /// <summary>Rapier's namespace and adapter types, by their exact names.</summary>
    [GeneratedRegex(@"MmoEngine\.SimCore\.Vehicles\.Rapier|\bRapier(?:Engine|Settings|Native|Js)", RegexOptions.CultureInvariant)]
    private static partial Regex TypeOrNamespace();

    /// <summary>Rapier's library, crate and browser files, in any letter case.</summary>
    [GeneratedRegex(@"mmo_vehicles_rapier|rapier3d|rapier-engine|rapier-glue", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex LibraryOrFile();
}
