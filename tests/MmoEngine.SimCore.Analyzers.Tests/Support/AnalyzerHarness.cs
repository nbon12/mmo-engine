using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace MmoEngine.SimCore.Analyzers.Tests;

/// <summary>
/// Compiles C# in the test process and runs <see cref="DeterminismAnalyzer"/> over it, per
/// specs/015-shared-simulation-core/contracts/analyzer-rules.md#tests ("Harness"). Samples compile
/// against <c>Basic.Reference.Assemblies.Net100</c> with the latest language version and nullable on;
/// the analyzer runs through <see cref="CompilationWithAnalyzers"/> with suppressed diagnostics
/// reported, so a <c>[SuppressMessage]</c> cannot hide a diagnostic from a test. Repository files are
/// opened for reading only.
/// </summary>
/// <remarks>
/// <para>
/// 016 (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#analyzer, FR-004) makes the
/// exemption and adapter rows compile as the build does. A row that names an exemption gets it as the
/// global option <c>build_property.MmoDeterminismExemption</c> of an
/// <see cref="AnalyzerConfigOptionsProvider"/>, which reaches the analyzer through
/// <see cref="AnalyzerOptions"/> (and the generators through their driver), as
/// <c>&lt;CompilerVisibleProperty Include="MmoDeterminismExemption" /&gt;</c> makes the property visible
/// in the build. A row with no exemption has no such option.
/// </para>
/// <para>
/// A row that runs the interop generators first runs the .NET SDK's <c>LibraryImport</c> and
/// <c>JSImport</c> source generators (<see cref="InteropGeneratorDirectory"/>) through a
/// <see cref="CSharpGeneratorDriver"/>, counts every generator error as a compiler error, and analyzes
/// the updated compilation, generated trees included, as the build's
/// <c>GeneratedCodeAnalysisFlags.Analyze | ReportDiagnostics</c> does.
/// </para>
/// </remarks>
internal static class AnalyzerHarness
{
    /// <summary>The file name a member sample is compiled under.</summary>
    public const string SamplePath = "Sample.cs";

    /// <summary>The global analyzer option an adapter's <c>&lt;MmoDeterminismExemption&gt;</c> becomes in the build.</summary>
    public const string ExemptionOption = "build_property.MmoDeterminismExemption";

    /// <summary>The <c>LibraryImport</c> source generator's assembly file.</summary>
    public const string LibraryImportGeneratorFile = "Microsoft.Interop.LibraryImportGenerator.dll";

    /// <summary>The <c>JSImport</c> source generator's assembly file.</summary>
    public const string JSImportGeneratorFile = "Microsoft.Interop.JavaScript.JSImportGenerator.dll";

    /// <summary>The shared library both interop generators load.</summary>
    public const string SourceGenerationFile = "Microsoft.Interop.SourceGeneration.dll";

    private const string SolutionFile = "MmoEngine.sln";

    private const string CoreDirectory = "src/MmoEngine.SimCore";

    private const string CoreAssemblyName = "MmoEngine.SimCore";

    /// <summary>
    /// The usings every member sample is compiled under, in this order. The class is <c>partial</c>, so a
    /// bodiless <c>[LibraryImport]</c> or <c>[JSImport]</c> member sample compiles once the interop
    /// generators add its body.
    /// </summary>
    private const string SamplePrefix =
        "using System;\n" +
        "using System.Collections.Generic;\n" +
        "using System.Collections.Immutable;\n" +
        "using System.Diagnostics;\n" +
        "using System.Linq;\n" +
        "using System.Numerics;\n" +
        "using System.Runtime.Intrinsics;\n" +
        "using System.Threading;\n" +
        "using System.Threading.Tasks;\n" +
        "\n" +
        "namespace Sample;\n" +
        "\n" +
        "public static partial class C\n" +
        "{\n" +
        "    ";

    private const string SampleSuffix = "\n}\n";

    private static readonly Lazy<string> RootPath = new(FindRoot);

    private static readonly Lazy<ImmutableArray<ISourceGenerator>> InteropGeneratorsValue = new(LoadInteropGenerators);

    private static readonly Lazy<CoreCompilation> CoreCompilationValue = new(CompileCore);

    /// <summary>The directory holding MmoEngine.sln, found by walking up from <see cref="AppContext.BaseDirectory"/>.</summary>
    public static string RepoRoot => RootPath.Value;

    /// <summary>The .NET 10 reference assemblies every sample compiles against.</summary>
    public static ImmutableArray<MetadataReference> References { get; } =
        [.. Basic.Reference.Assemblies.Net100.References.All];

    /// <summary><see cref="References"/> plus System.IO.Hashing, the core's one package reference.</summary>
    public static ImmutableArray<MetadataReference> CoreReferences { get; } =
        References.Add(MetadataReference.CreateFromFile(typeof(System.IO.Hashing.XxHash64).Assembly.Location));

    /// <summary>Latest language version; every tree is parsed with these options.</summary>
    public static CSharpParseOptions ParseOptions { get; } = new(LanguageVersion.Latest);

    /// <summary>The samples' options: a library, nullable on, unsafe allowed (for the pointer and function-pointer samples).</summary>
    public static CSharpCompilationOptions SampleOptions { get; } = new(
        OutputKind.DynamicallyLinkedLibrary,
        nullableContextOptions: NullableContextOptions.Enable,
        allowUnsafe: true);

    /// <summary>The core's own options: <see cref="SampleOptions"/> with unsafe code off, as in src/MmoEngine.SimCore.</summary>
    public static CSharpCompilationOptions CoreOptions { get; } = SampleOptions.WithAllowUnsafe(false);

    /// <summary>
    /// The root of the running .NET: <see cref="RuntimeEnvironment.GetRuntimeDirectory"/> is
    /// <c>&lt;root&gt;/shared/Microsoft.NETCore.App/&lt;version&gt;/</c>, so the root is three directories above it.
    /// </summary>
    public static string DotnetRoot =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..")));

    /// <summary>
    /// Where the interop source generators are read from:
    /// <c>&lt;root&gt;/packs/Microsoft.NETCore.App.Ref/&lt;Environment.Version&gt;/analyzers/dotnet/cs</c> under
    /// <see cref="DotnetRoot"/>, the targeting pack of the runtime the tests run on.
    /// </summary>
    public static string InteropGeneratorDirectory => Path.Combine(
        DotnetRoot,
        "packs",
        "Microsoft.NETCore.App.Ref",
        Environment.Version.ToString(),
        "analyzers",
        "dotnet",
        "cs");

    /// <summary>
    /// The C# source generators of <see cref="LibraryImportGeneratorFile"/> and
    /// <see cref="JSImportGeneratorFile"/>, loaded once from <see cref="InteropGeneratorDirectory"/> through
    /// <see cref="AnalyzerFileReference"/>: <c>LibraryImportGenerator</c>, and <c>JSImportGenerator</c> with
    /// the <c>JSExportGenerator</c> its assembly also holds, every generator the build runs from them.
    /// </summary>
    /// <exception cref="DirectoryNotFoundException">The directory is missing; the message names the path searched.</exception>
    /// <exception cref="FileNotFoundException">One of the three assemblies is missing from it.</exception>
    public static ImmutableArray<ISourceGenerator> InteropGenerators => InteropGeneratorsValue.Value;

    /// <summary>Reads a repository file as UTF-8 text, opened with <see cref="FileAccess.Read"/> only.</summary>
    public static string ReadRepoText(string relativePath)
    {
        ArgumentException.ThrowIfNullOrEmpty(relativePath);
        var path = RepoPath(relativePath);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>
    /// The sample file's text: <paramref name="member"/> as the only member of
    /// <c>public static partial class C</c> in <c>namespace Sample;</c> under the sample usings. Tests that
    /// compile the sample class next to other files pass this to <see cref="AnalyzeSourcesAsync"/>.
    /// </summary>
    public static string SampleText(string member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return SamplePrefix + member + SampleSuffix;
    }

    /// <summary>
    /// Compiles <paramref name="member"/> as the only member of <c>public static partial class C</c> in
    /// <c>namespace Sample;</c> under the sample usings, and runs the analyzer over it, with
    /// <paramref name="exemption"/> as <see cref="ExemptionOption"/> when given and, when
    /// <paramref name="runInteropGenerators"/> is set, the interop generators run first. The result
    /// carries the member's span in the file, so a test can check every diagnostic lies inside it.
    /// </summary>
    public static async Task<SampleResult> AnalyzeMemberAsync(
        string member,
        CSharpCompilationOptions? options = null,
        string? exemption = null,
        bool runInteropGenerators = false)
    {
        var text = SampleText(member);
        var memberSpan = new TextSpan(SamplePrefix.Length, member.Length);
        var tree = Parse(SamplePath, text);
        var result = await AnalyzeCompilationAsync(Compile("Sample", [tree], options, references: null), exemption, runInteropGenerators, []);
        return new SampleResult(result.CompilerErrors, result.Diagnostics, result.Compilation, tree, memberSpan)
        {
            GeneratedTrees = result.GeneratedTrees,
        };
    }

    /// <summary>Parses each (path, text) file with <see cref="ParseOptions"/> and runs <see cref="AnalyzeTreesAsync"/>.</summary>
    public static Task<AnalysisResult> AnalyzeSourcesAsync(
        IReadOnlyList<(string Path, string Text)> files,
        CSharpCompilationOptions? options = null,
        IEnumerable<MetadataReference>? references = null,
        string? exemption = null,
        bool runInteropGenerators = false)
    {
        ArgumentNullException.ThrowIfNull(files);
        var trees = files.Select(f => Parse(f.Path, f.Text)).ToArray();
        return AnalyzeTreesAsync(trees, options, references, exemption, runInteropGenerators);
    }

    /// <summary>
    /// Compiles <paramref name="trees"/> into one library (default <see cref="SampleOptions"/> and
    /// <see cref="References"/>) and runs the analyzer over it, suppressed diagnostics included, with
    /// <paramref name="exemption"/> as <see cref="ExemptionOption"/> when given and, when
    /// <paramref name="runInteropGenerators"/> is set, the interop generators run first.
    /// </summary>
    public static Task<AnalysisResult> AnalyzeTreesAsync(
        IReadOnlyList<SyntaxTree> trees,
        CSharpCompilationOptions? options = null,
        IEnumerable<MetadataReference>? references = null,
        string? exemption = null,
        bool runInteropGenerators = false)
    {
        ArgumentNullException.ThrowIfNull(trees);
        return AnalyzeCompilationAsync(Compile("Sample", trees, options, references), exemption, runInteropGenerators, []);
    }

    /// <summary>
    /// Compiles an adapter project as the build does and runs the analyzer over it
    /// (contracts/engine-adapter.md#analyzer): the committed <c>*.cs</c> files of
    /// <paramref name="projectDirectory"/> (repo-relative, for example
    /// <c>src/MmoEngine.SimCore.Vehicles.Bepu</c>) with no <c>bin</c> or <c>obj</c> segment, in ordinal
    /// path order, into an assembly named after the directory, against <see cref="References"/>, the core
    /// and <paramref name="extraReferences"/>. The core is compiled in memory from
    /// <see cref="CoreSourceTrees"/> with <see cref="CoreReferences"/> and referenced through
    /// <see cref="Compilation.ToMetadataReference"/>, so no build output is read; its compiler errors are
    /// the result's too. The adapter compiles with <see cref="SampleOptions"/> and
    /// <paramref name="allowUnsafe"/>, the analyzer sees <paramref name="exemption"/> as
    /// <see cref="ExemptionOption"/> when given, and with <paramref name="runInteropGenerators"/> the
    /// interop generators run first and their trees are analyzed too.
    /// </summary>
    /// <exception cref="ArgumentException">The directory is not under the repository root.</exception>
    /// <exception cref="InvalidOperationException">The directory holds no committed <c>*.cs</c> file, so nothing would be analyzed.</exception>
    public static Task<AnalysisResult> AdapterCompilation(
        string projectDirectory,
        string? exemption,
        IEnumerable<MetadataReference> extraReferences,
        bool allowUnsafe,
        bool runInteropGenerators)
    {
        ArgumentException.ThrowIfNullOrEmpty(projectDirectory);
        ArgumentNullException.ThrowIfNull(extraReferences);
        var trees = SourceTrees(projectDirectory);
        if (trees.Count == 0)
        {
            throw new InvalidOperationException(
                $"{projectDirectory} holds no committed *.cs file outside bin and obj, so its backstop would analyze nothing.");
        }

        var core = CoreCompilationValue.Value;
        var references = References.Add(core.Reference).AddRange(extraReferences);
        var compilation = Compile(
            Path.GetFileName(Path.TrimEndingDirectorySeparator(projectDirectory)),
            trees,
            SampleOptions.WithAllowUnsafe(allowUnsafe),
            references);
        return AnalyzeCompilationAsync(compilation, exemption, runInteropGenerators, core.Errors);
    }

    /// <summary>
    /// Every <c>src/MmoEngine.SimCore/**/*.cs</c> file under <see cref="RepoRoot"/> with no <c>bin</c>
    /// or <c>obj</c> path segment, read with <see cref="FileAccess.Read"/>, in ordinal order of its
    /// repo-relative path (with <c>/</c> separators), and parsed under that path.
    /// </summary>
    public static IReadOnlyList<SyntaxTree> CoreSourceTrees() => SourceTrees(CoreDirectory);

    /// <summary>
    /// Every <c>*.cs</c> file under the repo-relative <paramref name="directory"/> with no <c>bin</c> or
    /// <c>obj</c> path segment, read with <see cref="FileAccess.Read"/>, in ordinal order of its
    /// repo-relative path (with <c>/</c> separators), and parsed under that path.
    /// </summary>
    /// <exception cref="ArgumentException">The directory is not under the repository root.</exception>
    public static IReadOnlyList<SyntaxTree> SourceTrees(string directory)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);
        return Directory.EnumerateFiles(RepoPath(directory), "*.cs", SearchOption.AllDirectories)
            .Select(full => Path.GetRelativePath(RepoRoot, full).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(relative => !relative.Split('/').Any(segment => segment is "bin" or "obj"))
            .Order(StringComparer.Ordinal)
            .Select(relative => Parse(relative, ReadRepoText(relative)))
            .ToArray();
    }

    /// <summary>Formats a diagnostic for a failure message: <c>path(line,col): ID message [suppressed]</c>.</summary>
    public static string Describe(Diagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        var span = diagnostic.Location.GetLineSpan();
        var start = span.StartLinePosition;
        var text = string.Create(
            CultureInfo.InvariantCulture,
            $"{span.Path}({start.Line + 1},{start.Character + 1}): {diagnostic.Id} {diagnostic.GetMessage(CultureInfo.InvariantCulture)}");
        return diagnostic.IsSuppressed ? text + " [suppressed]" : text;
    }

    /// <summary>Every diagnostic through <see cref="Describe(Diagnostic)"/>, one per line, or <c>(none)</c>.</summary>
    public static string Describe(IEnumerable<Diagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        var lines = diagnostics.Select(Describe).ToArray();
        return lines.Length == 0 ? "(none)" : string.Join(Environment.NewLine, lines);
    }

    private static SyntaxTree Parse(string path, string text) =>
        CSharpSyntaxTree.ParseText(SourceText.From(text, Encoding.UTF8), ParseOptions, path);

    private static CSharpCompilation Compile(
        string assemblyName,
        IReadOnlyList<SyntaxTree> trees,
        CSharpCompilationOptions? options,
        IEnumerable<MetadataReference>? references) =>
        CSharpCompilation.Create(
            assemblyName,
            trees,
            references ?? References,
            options ?? SampleOptions);

    /// <summary>
    /// Runs the interop generators when asked, then the analyzer over the (updated) compilation. The
    /// compiler errors are <paramref name="priorErrors"/>, the generators' errors (a generator that threw,
    /// CS8784 or CS8785, counts as one) and the updated compilation's errors.
    /// </summary>
    private static async Task<AnalysisResult> AnalyzeCompilationAsync(
        CSharpCompilation compilation,
        string? exemption,
        bool runInteropGenerators,
        IReadOnlyList<Diagnostic> priorErrors)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var optionsProvider = new HarnessOptionsProvider(exemption);
        var sourceTrees = compilation.SyntaxTrees.ToImmutableArray();
        Compilation analyzed = compilation;
        var generatorErrors = ImmutableArray<Diagnostic>.Empty;
        if (runInteropGenerators)
        {
            GeneratorDriver driver = CSharpGeneratorDriver.Create(
                InteropGenerators,
                additionalTexts: null,
                parseOptions: ParseOptions,
                optionsProvider: optionsProvider);
            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out analyzed, out var generatorDiagnostics, cancellationToken);
            generatorErrors = [.. generatorDiagnostics.Where(IsGeneratorError)];
        }

        var generatedTrees = analyzed.SyntaxTrees.Except(sourceTrees).ToImmutableArray();
        var errors = Ordered(priorErrors
            .Concat(generatorErrors)
            .Concat(analyzed.GetDiagnostics(cancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error)));
        var withAnalyzers = analyzed.WithAnalyzers(
            [new DeterminismAnalyzer()],
            new CompilationWithAnalyzersOptions(
                new AnalyzerOptions([], optionsProvider),
                null,
                concurrentAnalysis: true,
                logAnalyzerExecutionTime: false,
                reportSuppressedDiagnostics: true));
        var diagnostics = Ordered(await withAnalyzers.GetAnalyzerDiagnosticsAsync(cancellationToken));
        return new AnalysisResult(errors, diagnostics, analyzed)
        {
            SourceTrees = sourceTrees,
            GeneratedTrees = generatedTrees,
        };
    }

    /// <summary>A generator diagnostic that fails the row: an error, or a generator that threw (reported as a warning).</summary>
    private static bool IsGeneratorError(Diagnostic diagnostic) =>
        diagnostic.Severity == DiagnosticSeverity.Error || diagnostic.Id is "CS8784" or "CS8785";

    /// <summary>The core compiled in memory once, as a metadata reference, with its compiler errors.</summary>
    private static CoreCompilation CompileCore()
    {
        var compilation = Compile(CoreAssemblyName, CoreSourceTrees(), CoreOptions, CoreReferences);
        var errors = Ordered(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        return new CoreCompilation(compilation.ToMetadataReference(), errors);
    }

    private static ImmutableArray<ISourceGenerator> LoadInteropGenerators()
    {
        var directory = InteropGeneratorDirectory;
        if (!Directory.Exists(directory))
        {
            throw new DirectoryNotFoundException(
                $"The interop source generators were searched for in {directory}, which does not exist; it is the targeting pack of .NET {Environment.Version} under {DotnetRoot}.");
        }

        var loader = new GeneratorAssemblyLoader();
        var sourceGeneration = RequireFile(directory, SourceGenerationFile);
        loader.AddDependencyLocation(sourceGeneration);
        var generators = ImmutableArray.CreateBuilder<ISourceGenerator>();
        foreach (var file in new[] { LibraryImportGeneratorFile, JSImportGeneratorFile })
        {
            var reference = new AnalyzerFileReference(RequireFile(directory, file), loader);
            string? failure = null;
            reference.AnalyzerLoadFailed += (_, e) => failure = $"{e.ErrorCode}: {e.Message}";
            var loaded = reference.GetGenerators(LanguageNames.CSharp);
            if (failure is not null || loaded.IsDefaultOrEmpty)
            {
                throw new InvalidOperationException(
                    $"{reference.FullPath} gave no C# source generator{(failure is null ? string.Empty : $" ({failure})")}.");
            }

            generators.AddRange(loaded);
        }

        return generators.ToImmutable();
    }

    private static string RequireFile(string directory, string file)
    {
        var path = Path.Combine(directory, file);
        return File.Exists(path)
            ? path
            : throw new FileNotFoundException($"The interop source generator assembly {path} does not exist.", path);
    }

    private static string RepoPath(string relativePath)
    {
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(RepoRoot, relativePath)));
        if (!path.StartsWith(RepoRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal))
        {
            throw new ArgumentException($"{path} is not under the repository root {RepoRoot}.", nameof(relativePath));
        }

        return path;
    }

    /// <summary>Orders diagnostics by (file path, span start, ID), all ordinal.</summary>
    private static Diagnostic[] Ordered(IEnumerable<Diagnostic> diagnostics) =>
        [.. diagnostics
            .OrderBy(d => d.Location.SourceTree?.FilePath ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(d => d.Location.SourceSpan.Start)
            .ThenBy(d => d.Id, StringComparer.Ordinal)];

    private static string FindRoot()
    {
        var start = AppContext.BaseDirectory;
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, SolutionFile)))
            {
                return Path.TrimEndingDirectorySeparator(directory.FullName);
            }
        }

        throw new DirectoryNotFoundException($"No directory holding {SolutionFile} above {start}.");
    }

    /// <summary>The in-memory core: its metadata reference and its compiler errors.</summary>
    private sealed record CoreCompilation(MetadataReference Reference, IReadOnlyList<Diagnostic> Errors);

    /// <summary>
    /// The options the build gives the analyzer and the generators: the global option
    /// <see cref="ExemptionOption"/> when an exemption is given, and nothing for any tree or additional file.
    /// </summary>
    private sealed class HarnessOptionsProvider : AnalyzerConfigOptionsProvider
    {
        private static readonly HarnessOptions Empty = new(ImmutableDictionary<string, string>.Empty);

        public HarnessOptionsProvider(string? exemption)
        {
            var global = ImmutableDictionary.Create<string, string>(StringComparer.Ordinal);
            GlobalOptions = new HarnessOptions(exemption is null ? global : global.Add(ExemptionOption, exemption));
        }

        public override AnalyzerConfigOptions GlobalOptions { get; }

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => Empty;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => Empty;
    }

    private sealed class HarnessOptions(ImmutableDictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override IEnumerable<string> Keys => values.Keys;

        public override bool TryGetValue(string key, [NotNullWhen(true)] out string? value) => values.TryGetValue(key, out value);
    }

    /// <summary>
    /// Loads a generator assembly into the default context by path; its dependencies in the same
    /// directory (<see cref="SourceGenerationFile"/>) resolve from there, and Roslyn binds to the test
    /// process's own Microsoft.CodeAnalysis.
    /// </summary>
    private sealed class GeneratorAssemblyLoader : IAnalyzerAssemblyLoader
    {
        public void AddDependencyLocation(string fullPath) => Assembly.LoadFrom(fullPath);

        public Assembly LoadFromPath(string fullPath) => Assembly.LoadFrom(fullPath);
    }
}

/// <summary>
/// The outcome of one analyzer run: the compilation's errors (severity Error only, generator errors
/// included) and the analyzer's diagnostics, suppressed ones included, each ordered by (file path, span
/// start, ID). <see cref="Compilation"/> is the analyzed one, holding <see cref="SourceTrees"/> and,
/// when the interop generators ran, <see cref="GeneratedTrees"/>.
/// </summary>
internal sealed record AnalysisResult(
    IReadOnlyList<Diagnostic> CompilerErrors,
    IReadOnlyList<Diagnostic> Diagnostics,
    Compilation Compilation)
{
    /// <summary>The trees compiled from source files, before any generator ran.</summary>
    public IReadOnlyList<SyntaxTree> SourceTrees { get; init; } = [];

    /// <summary>The trees the interop generators added; empty when they did not run.</summary>
    public IReadOnlyList<SyntaxTree> GeneratedTrees { get; init; } = [];
}

/// <summary>
/// The outcome of analyzing one member sample: <see cref="AnalysisResult"/>'s lists, the sample's
/// tree, and the span of the member's own text in it.
/// </summary>
internal sealed record SampleResult(
    IReadOnlyList<Diagnostic> CompilerErrors,
    IReadOnlyList<Diagnostic> Diagnostics,
    Compilation Compilation,
    SyntaxTree Tree,
    TextSpan MemberSpan)
{
    /// <summary>The trees the interop generators added; empty when they did not run.</summary>
    public IReadOnlyList<SyntaxTree> GeneratedTrees { get; init; } = [];
}
