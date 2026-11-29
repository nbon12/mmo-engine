using System.Reflection;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using MmoEngine.SimCore.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Architecture;

/// <summary>
/// One engine-neutral harness (FR-003) and adapters that hold only engine calls and marshalling (FR-033):
/// the shared code names no candidate engine, and every type an adapter assembly declares is an engine, an
/// engine factory, an engine callback or a marshalling helper this test lists.
/// </summary>
public sealed class EngineNeutralityTests
{
    /// <summary>The candidate engines' names (spec.md, FR-001), matched in any letter case.</summary>
    private static readonly string[] EngineNames = ["Bepu", "Jolt", "Rapier"];

    /// <summary>
    /// The shared code FR-003 forbids an engine-specific branch in, repo-relative: the core (formats, the
    /// vehicle model and step, the engine interface), the behavior checks and the scenario catalog, the
    /// agreement comparison of the CLI, and the agreement suite's runners.
    /// </summary>
    private static readonly string[] SharedPaths =
    [
        "src/MmoEngine.SimCore",
        "src/MmoEngine.SimCore.Vehicles.Server/Checks",
        "src/MmoEngine.SimCore.Vehicles.Server/VehicleScenarioCatalog.cs",
        "src/MmoEngine.SimCore.Cli/Agreement",
        "tools/agreement/lib",
    ];

    /// <summary>
    /// The shared paths 015 already has, which the scan must find, so a mistyped path cannot make it pass
    /// unread. The checks and the scenario catalog arrive with their tasks and are scanned once they exist.
    /// </summary>
    private static readonly string[] PathsThatExist =
    [
        "src/MmoEngine.SimCore",
        "src/MmoEngine.SimCore.Cli/Agreement",
        "tools/agreement/lib",
    ];

    /// <summary>One file of each path in <see cref="PathsThatExist"/>, so the scan is shown to read each.</summary>
    private static readonly string[] FilesTheScanReads =
    [
        "src/MmoEngine.SimCore/SimCoreVersion.cs",
        "src/MmoEngine.SimCore.Cli/Agreement/BuildNames.cs",
        "tools/agreement/lib/runtime.mjs",
    ];

    /// <summary>
    /// The one shared file that may name the engines: <c>EngineCode</c>'s declaration, whose members are the
    /// engines' codes in the stream header (contracts/engine-adapter.md#interface). A use of
    /// <c>EngineCode.Bepu</c> elsewhere is an engine-specific branch.
    /// </summary>
    private const string EngineCodePath = "src/MmoEngine.SimCore/Vehicles/Engine/EngineCode.cs";

    /// <summary>The engine catalog, the one place that maps an engine name to its adapter; it may name every engine.</summary>
    private const string EngineCatalogFile = "EngineCatalog.cs";

    /// <summary>The MSBuild property an adapter project declares its exemption with (contracts/engine-adapter.md#analyzer).</summary>
    private const string ExemptionProperty = "MmoDeterminismExemption";

    /// <summary>
    /// The engine callback interfaces an adapter type may implement: the callbacks Bepu's <c>Simulation</c> calls
    /// (contracts/engine-adapter.md#adapters). Matched by full name, so this test references no engine.
    /// </summary>
    private static readonly string[] EngineCallbackInterfaces =
    [
        "BepuPhysics.CollisionDetection.INarrowPhaseCallbacks",
        "BepuPhysics.IPoseIntegratorCallbacks",
    ];

    /// <summary>
    /// Per adapter assembly, its types that are neither an engine, an engine factory nor an engine callback
    /// interface's implementation, by name, each an engine callback or a marshalling helper:
    /// <list type="bullet">
    /// <item>Bepu (tasks.md T075): <c>NoOpRefinementScheduler</c>, the broad phase's refinement-schedule callback
    /// (<c>BroadPhase.RefinementScheduler</c>, a delegate, so it implements no interface).</item>
    /// <item>Rapier (tasks.md T118): <c>IVehicleEngineCalls</c>, the adapter's own binding interface over the native
    /// ABI's exports, its two bindings <c>RapierNativeCalls</c> and <c>RapierJsCalls</c>, the <c>[LibraryImport]</c> and
    /// <c>[JSImport]</c> declarations <c>RapierNative</c> and <c>RapierJs</c>, and <c>RapierSettings</c>, the engine
    /// settings written into every load payload (contracts/engine-adapter.md#native-abi).</item>
    /// </list>
    /// Every adapter has a row; slice 2 adds Jolt's (tasks.md T150) with its adapter's reference.
    /// </summary>
    private static readonly Dictionary<string, string[]> ListedHelpers = new(StringComparer.Ordinal)
    {
        ["MmoEngine.SimCore.Vehicles.Bepu"] = ["NoOpRefinementScheduler"],
        ["MmoEngine.SimCore.Vehicles.Rapier"] = ["IVehicleEngineCalls", "RapierNativeCalls", "RapierJsCalls", "RapierNative", "RapierJs", "RapierSettings"],
    };

    /// <summary>
    /// FR-003: no file under the shared paths mentions <c>Bepu</c>, <c>Jolt</c> or <c>Rapier</c>, in any letter case,
    /// in code, a string or a comment, except <c>EngineCode</c>'s declaration and an <c>EngineCatalog.cs</c>. Each
    /// mention is reported with its file, line and text.
    /// </summary>
    [Fact]
    public void NoSharedFileHasAnEngineSpecificBranch()
    {
        foreach (var path in PathsThatExist)
        {
            Assert.True(Directory.Exists(RepoPaths.Combine(path)), $"{path} must exist: the engine-neutrality scan reads it.");
        }

        var files = SharedFiles();
        foreach (var file in FilesTheScanReads)
        {
            Assert.Contains(file, files);
        }

        var mentions = new List<string>();
        foreach (var file in files.Where(f => !MayNameTheEngines(f)))
        {
            var lines = RepoPaths.ReadAllText(file).Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                foreach (var name in EngineNames.Where(n => lines[i].Contains(n, StringComparison.OrdinalIgnoreCase)))
                {
                    mentions.Add($"{file}:{i + 1}: mentions {name}: {lines[i].Trim()}");
                }
            }
        }

        Assert.True(
            mentions.Count == 0,
            $"The shared code must not name a candidate engine (FR-003); only {EngineCodePath} and {EngineCatalogFile} may:{Environment.NewLine}{string.Join(Environment.NewLine, mentions)}");
    }

    /// <summary>
    /// FR-033: "An adapter MUST hold only calls into its engine and the marshalling of state and commands across
    /// that boundary." The adapters are exactly the projects that declare an analyzer exemption
    /// (contracts/engine-adapter.md#analyzer), each loaded by its assembly name, and each has a row in
    /// <see cref="ListedHelpers"/>. Every public and internal type an adapter assembly declares, compiler-generated
    /// types aside, implements <see cref="IVehicleEngine"/> or <see cref="IVehicleEngineFactory"/>, implements one of
    /// <see cref="EngineCallbackInterfaces"/>, or is listed for its adapter. The fixture engine is not an adapter:
    /// it is the engine itself (FR-035), and declares no exemption.
    /// </summary>
    [Fact]
    public void AdaptersHoldOnlyEngineCallsAndMarshalling()
    {
        var adapters = AdapterAssemblyNames();
        Assert.NotEmpty(adapters);
        Assert.True(
            adapters.SequenceEqual(ListedHelpers.Keys.Order(StringComparer.Ordinal)),
            $"The adapters (the projects declaring {ExemptionProperty}) are [{string.Join(", ", adapters)}]; this test lists helpers for [{string.Join(", ", ListedHelpers.Keys.Order(StringComparer.Ordinal))}]. Give every adapter a row.");

        var problems = new List<string>();
        foreach (var adapter in adapters)
        {
            var assembly = Assembly.Load(new AssemblyName(adapter));
            var listed = ListedHelpers[adapter];
            foreach (var type in DeclaredTypes(assembly).Where(t => !IsEngineFactoryOrCallback(t) && !listed.Any(name => string.Equals(name, t.Name, StringComparison.Ordinal))))
            {
                problems.Add($"{adapter}: {type.FullName} is not an IVehicleEngine, an IVehicleEngineFactory, an engine callback ({string.Join(", ", EngineCallbackInterfaces)}) or a listed engine callback or marshalling helper ({string.Join(", ", listed)})");
            }
        }

        Assert.True(
            problems.Count == 0,
            $"An adapter holds only engine calls and marshalling (FR-033); vehicle logic belongs in the core:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
    }

    /// <summary>
    /// Every file under <see cref="SharedPaths"/> (a directory recursively, or the file itself), with no
    /// <c>bin</c>, <c>obj</c> or <c>node_modules</c> path segment, repo-relative with <c>/</c> separators, in
    /// ordinal order. A shared path that does not exist yet contributes nothing.
    /// </summary>
    private static string[] SharedFiles()
    {
        var files = new List<string>();
        foreach (var path in SharedPaths)
        {
            var full = RepoPaths.Combine(path);
            if (File.Exists(full))
            {
                files.Add(full);
            }
            else if (Directory.Exists(full))
            {
                files.AddRange(Directory.EnumerateFiles(full, "*", SearchOption.AllDirectories));
            }
        }

        return
        [
            .. files
                .Select(f => Path.GetRelativePath(RepoPaths.Root, f).Replace(Path.DirectorySeparatorChar, '/'))
                .Where(f => !f.Split('/').Any(segment => segment is "bin" or "obj" or "node_modules"))
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal),
        ];
    }

    /// <summary><c>EngineCode</c>'s declaration, or a file named <see cref="EngineCatalogFile"/>.</summary>
    private static bool MayNameTheEngines(string file) =>
        string.Equals(file, EngineCodePath, StringComparison.Ordinal)
        || string.Equals(Path.GetFileName(file), EngineCatalogFile, StringComparison.Ordinal);

    /// <summary>
    /// The assembly name of every <c>src/**/*.csproj</c> (no <c>bin</c> or <c>obj</c> segment) that declares
    /// <see cref="ExemptionProperty"/>: its <c>AssemblyName</c> when it sets one, else its file name, in ordinal order.
    /// </summary>
    private static string[] AdapterAssemblyNames()
    {
        var names = new List<string>();
        foreach (var project in Directory.EnumerateFiles(RepoPaths.Combine("src"), "*.csproj", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(RepoPaths.Root, project).Replace(Path.DirectorySeparatorChar, '/');
            if (relative.Split('/').Any(segment => segment is "bin" or "obj"))
            {
                continue;
            }

            XDocument document;
            using (var stream = RepoPaths.OpenRead(relative))
            {
                document = XDocument.Load(stream);
            }

            var elements = document.Descendants().ToArray();
            if (!elements.Any(e => e.Name.LocalName == ExemptionProperty))
            {
                continue;
            }

            var assemblyName = elements.LastOrDefault(e => e.Name.LocalName == "AssemblyName")?.Value.Trim();
            names.Add(string.IsNullOrEmpty(assemblyName) ? Path.GetFileNameWithoutExtension(project) : assemblyName);
        }

        return [.. names.Order(StringComparer.Ordinal)];
    }

    /// <summary>
    /// Every public and internal type <paramref name="assembly"/> declares, nested public, internal and protected
    /// internal types included, without the compiler's own (<see cref="CompilerGeneratedAttribute"/>: the embedded
    /// attributes, <c>&lt;PrivateImplementationDetails&gt;</c>, closures).
    /// </summary>
    private static Type[] DeclaredTypes(Assembly assembly)
    {
        Type[] types;
        try
        {
            types = assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            throw new InvalidOperationException(
                $"{assembly.GetName().Name}'s types must load: {string.Join("; ", e.LoaderExceptions.Select(x => x?.Message))}",
                e);
        }

        return
        [
            .. types.Where(t =>
                !t.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false)
                && !t.Name.StartsWith('<')
                && (t.IsPublic || t.IsNotPublic || t.IsNestedPublic || t.IsNestedAssembly || t.IsNestedFamORAssem)),
        ];
    }

    /// <summary>An <see cref="IVehicleEngine"/>, an <see cref="IVehicleEngineFactory"/>, or an implementation of one of <see cref="EngineCallbackInterfaces"/>.</summary>
    private static bool IsEngineFactoryOrCallback(Type type) =>
        typeof(IVehicleEngine).IsAssignableFrom(type)
        || typeof(IVehicleEngineFactory).IsAssignableFrom(type)
        || type.GetInterfaces().Any(implemented =>
        {
            var name = (implemented.IsGenericType ? implemented.GetGenericTypeDefinition() : implemented).FullName;
            return EngineCallbackInterfaces.Any(callback => string.Equals(callback, name, StringComparison.Ordinal));
        });
}
