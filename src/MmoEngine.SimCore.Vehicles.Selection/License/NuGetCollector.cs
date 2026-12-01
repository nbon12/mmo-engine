using System.Collections.Immutable;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace MmoEngine.SimCore.Vehicles.Selection.License;

/// <summary>
/// One entry of the license overrides: a NuGet package of exactly this id and version whose nuspec declares no
/// expression (a file license or a bare URL), the expression its license text is, and the evidence for it.
/// </summary>
public sealed record LicenseOverride(string Package, string Version, string Expression, string Evidence);

/// <summary>
/// <c>simcore/vehicles/license/overrides.json</c> (contracts/license-scan.md, Collectors and API): <c>{ "formatVersion":
/// 1, "overrides": [ { "package", "version", "expression", "evidence" } ] }</c>, every member a non-empty string. An
/// override applies to the package of exactly that id and version, compared ordinally, whose nuspec declares no
/// expression; one whose nuspec declares an expression is never overridden.
/// </summary>
public sealed class LicenseOverrides
{
    /// <summary>The overrides file's format version.</summary>
    public const int FormatVersion = 1;

    private static readonly string[] Members = ["formatVersion", "overrides"];

    private static readonly string[] EntryMembers = ["evidence", "expression", "package", "version"];

    private LicenseOverrides(ImmutableArray<LicenseOverride> entries) => Entries = entries;

    /// <summary>Overrides that name nothing.</summary>
    public static LicenseOverrides Empty { get; } = new([]);

    /// <summary>The entries, in the file's order.</summary>
    public ImmutableArray<LicenseOverride> Entries { get; }

    /// <summary>Reads an overrides file's text.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="json"/> is null.</exception>
    /// <exception cref="InvalidDataException">The text is not an overrides file; the message names the member an entry lacks or leaves empty.</exception>
    public static LicenseOverrides Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            Inventory.ExpectMembers(root, Members, "the overrides");
            var version = root.GetProperty("formatVersion");
            if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number != FormatVersion)
            {
                throw new InvalidDataException($"formatVersion: {version.GetRawText()}; this reader supports version {FormatVersion}");
            }

            var list = root.GetProperty("overrides");
            if (list.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("overrides: not an array");
            }

            var entries = ImmutableArray.CreateBuilder<LicenseOverride>();
            var index = 0;
            foreach (var entry in list.EnumerateArray())
            {
                var path = $"overrides[{index}]";
                Inventory.ExpectMembers(entry, EntryMembers, path);
                entries.Add(new LicenseOverride(
                    Inventory.RequiredString(entry, "package", path + ".package"),
                    Inventory.RequiredString(entry, "version", path + ".version"),
                    Inventory.RequiredString(entry, "expression", path + ".expression"),
                    Inventory.RequiredString(entry, "evidence", path + ".evidence")));
                index++;
            }

            return new LicenseOverrides(entries.ToImmutable());
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"the text is not JSON: {ex.Message}", ex);
        }
    }

    /// <summary>The override of the package <paramref name="id"/> at <paramref name="version"/>, or null.</summary>
    public LicenseOverride? Find(string id, string version) =>
        Entries.FirstOrDefault(entry => string.Equals(entry.Package, id, StringComparison.Ordinal) && string.Equals(entry.Version, version, StringComparison.Ordinal));
}

/// <summary>
/// The license scan's NuGet and runtime-pack collectors (FR-031; specs/016-vehicle-physics-selection/
/// contracts/license-scan.md, Collectors and API; research R18): the <c>nuget</c> components of a server publish's
/// <c>&lt;app&gt;.deps.json</c> or of a browser host's <c>project.assets.json</c> intersected with its boot manifest, each
/// license read from the package's <c>.nuspec</c> in NuGet's global packages folder; and the <c>runtime-pack</c>
/// components, which the boundary covers.
/// </summary>
/// <remarks>
/// <para>
/// A component's <c>name</c> and <c>version</c> are the package's as the deps or assets file writes them; its
/// <c>expression</c> is the nuspec's <c>&lt;license type="expression"&gt;</c> text as declared, or null for a file license
/// or a bare <c>&lt;licenseUrl&gt;</c>, unless an override names the package and version (then the override's expression,
/// basis <c>nuspec-override</c>); its <c>basis</c> is otherwise <c>nuspec-expression</c>; its <c>origin</c> is the nuspec,
/// <c>&lt;nuget&gt;/&lt;id lowercased&gt;/&lt;version lowercased&gt;/&lt;id lowercased&gt;.nuspec</c>, as NuGet lays the
/// folder out. A nuspec under the packages folder is written from <c>&lt;nuget&gt;</c> and any other path under the
/// repository from <c>&lt;repo&gt;</c>; a runtime-pack component's origin is the build-output file that names it, written
/// from <c>&lt;inputs&gt;</c>, the scanned outputs folder, wherever that folder lies (a CI publish is written outside the
/// repository). A path under none of its roots is refused, so no absolute path reaches an inventory. A package whose
/// nuspec is missing or unreadable is refused (<see cref="InvalidDataException"/>), never guessed.
/// </para>
/// <para>
/// A browser package counts when it is a <c>package</c> under the assets file's <c>targets["net10.0/browser-wasm"]</c>
/// and one of its runtime assets' file name, without its extension, equals that of a <c>virtualPath</c> in the boot
/// manifest's <c>resources.assembly</c> or <c>resources.coreAssembly</c> (.NET 10 embeds the manifest in
/// <c>dotnet.js</c> between <c>/*json-start*/</c> and <c>/*json-end*/</c>; a file that holds only the manifest is read
/// whole). The <c>_._</c> placeholder is no asset.
/// </para>
/// </remarks>
public static class NuGetCollector
{
    /// <summary>The assets file's target of the browser host.</summary>
    public const string BrowserTarget = "net10.0/browser-wasm";

    /// <summary>The runtime-pack components' expression: the .NET runtime's own license (MIT).</summary>
    public const string RuntimePackExpression = "MIT";

    private const string Ecosystem = "nuget";
    private const string RuntimePack = "runtime-pack";
    private const string NuspecExpression = "nuspec-expression";
    private const string NuspecOverride = "nuspec-override";
    private const string OwnerDefault = "owner-default";
    private const string Package = "package";
    private const string RuntimePackType = "runtimepack";
    private const string RuntimePackPrefix = "runtimepack.";
    private const string NuGetRoot = "<nuget>";
    private const string RepoRoot = "<repo>";
    private const string InputsRoot = "<inputs>";
    private const string JsonStart = "/*json-start*/";
    private const string JsonEnd = "/*json-end*/";
    private const string Placeholder = "_._";
    private const string RuntimeConfigSuffix = ".runtimeconfig.json";
    private const string DepsSuffix = ".deps.json";

    /// <summary>The server target's <c>nuget</c> components: the deps file's libraries of <c>"type": "package"</c>.</summary>
    /// <exception cref="ArgumentException">An argument is null or empty.</exception>
    /// <exception cref="InvalidDataException">A file is not of its shape, a nuspec is missing, or a path lies under neither root.</exception>
    /// <exception cref="IOException">A file cannot be read.</exception>
    public static Inventory CollectServer(string candidate, string depsJsonPath, string packagesRoot, string repositoryRoot, LicenseOverrides overrides)
    {
        Check(candidate, packagesRoot, repositoryRoot, overrides);
        ArgumentException.ThrowIfNullOrEmpty(depsJsonPath);
        using var deps = ReadJson(depsJsonPath);
        var components = Libraries(deps.RootElement, depsJsonPath)
            .Where(library => library.Type == Package)
            .Select(library => Component(library.Id, library.Version, packagesRoot, repositoryRoot, overrides))
            .ToList();
        return new Inventory(candidate, "server", components);
    }

    /// <summary>
    /// The browser target's <c>nuget</c> components: the assets file's <see cref="BrowserTarget"/> packages with a
    /// runtime asset whose assembly the boot manifest lists.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is null or empty.</exception>
    /// <exception cref="InvalidDataException">A file is not of its shape, a nuspec is missing, or a path lies under neither root.</exception>
    /// <exception cref="IOException">A file cannot be read.</exception>
    public static Inventory CollectBrowser(
        string candidate,
        string assetsJsonPath,
        string bootManifestPath,
        string packagesRoot,
        string repositoryRoot,
        LicenseOverrides overrides)
    {
        Check(candidate, packagesRoot, repositoryRoot, overrides);
        ArgumentException.ThrowIfNullOrEmpty(assetsJsonPath);
        ArgumentException.ThrowIfNullOrEmpty(bootManifestPath);
        var published = BootAssemblies(bootManifestPath);
        using var assets = ReadJson(assetsJsonPath);
        if (!assets.RootElement.TryGetProperty("targets", out var targets) || targets.ValueKind != JsonValueKind.Object
            || !targets.TryGetProperty(BrowserTarget, out var browser) || browser.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"{Path.GetFileName(assetsJsonPath)}: no targets[\"{BrowserTarget}\"]");
        }

        var components = new List<InventoryComponent>();
        foreach (var entry in browser.EnumerateObject())
        {
            var (id, version) = SplitKey(entry.Name, assetsJsonPath);
            if (entry.Value.ValueKind != JsonValueKind.Object
                || !entry.Value.TryGetProperty("type", out var type)
                || !string.Equals(type.GetString(), Package, StringComparison.Ordinal))
            {
                continue;
            }

            var runtime = entry.Value.TryGetProperty("runtime", out var assetsOfRuntime) && assetsOfRuntime.ValueKind == JsonValueKind.Object
                ? assetsOfRuntime.EnumerateObject().Select(asset => asset.Name).Where(name => !string.Equals(Path.GetFileName(name), Placeholder, StringComparison.Ordinal))
                : [];
            if (runtime.Any(asset => published.Contains(Path.GetFileNameWithoutExtension(asset))))
            {
                components.Add(Component(id, version, packagesRoot, repositoryRoot, overrides));
            }
        }

        return new Inventory(candidate, "browser", components);
    }

    /// <summary>
    /// The server target's <c>runtime-pack</c> components: each framework the publish's <c>&lt;app&gt;.runtimeconfig.json</c>
    /// beside <paramref name="depsJsonPath"/> runs on (a framework-dependent publish), and each deps file library of
    /// <c>"type": "runtimepack"</c> (a self-contained one), by name and version, each <c>MIT</c> with basis
    /// <c>owner-default</c> and the file that names it as origin, <c>&lt;inputs&gt;/&lt;path under
    /// <paramref name="inputsRoot"/>&gt;</c>.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is null or empty.</exception>
    /// <exception cref="InvalidDataException">A file is not of its shape, or lies outside <paramref name="inputsRoot"/>.</exception>
    /// <exception cref="IOException">A file cannot be read.</exception>
    public static IReadOnlyList<InventoryComponent> CollectServerRuntimePacks(string depsJsonPath, string inputsRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(depsJsonPath);
        ArgumentException.ThrowIfNullOrEmpty(inputsRoot);
        var components = new List<InventoryComponent>();
        var depsOrigin = InputsOrigin(depsJsonPath, inputsRoot);
        using (var deps = ReadJson(depsJsonPath))
        {
            foreach (var library in Libraries(deps.RootElement, depsJsonPath).Where(library => library.Type == RuntimePackType))
            {
                var name = library.Id.StartsWith(RuntimePackPrefix, StringComparison.Ordinal) ? library.Id[RuntimePackPrefix.Length..] : library.Id;
                components.Add(new InventoryComponent(RuntimePack, name, library.Version, RuntimePackExpression, OwnerDefault, depsOrigin));
            }
        }

        var name0 = Path.GetFileName(depsJsonPath);
        if (name0.EndsWith(DepsSuffix, StringComparison.Ordinal))
        {
            var runtimeConfig = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(depsJsonPath))!, name0[..^DepsSuffix.Length] + RuntimeConfigSuffix);
            if (File.Exists(runtimeConfig))
            {
                var origin = InputsOrigin(runtimeConfig, inputsRoot);
                using var config = ReadJson(runtimeConfig);
                foreach (var (name, version) in Frameworks(config.RootElement, runtimeConfig))
                {
                    components.Add(new InventoryComponent(RuntimePack, name, version, RuntimePackExpression, OwnerDefault, origin));
                }
            }
        }

        return components;
    }

    /// <summary>
    /// The browser target's <c>runtime-pack</c> components: the assets file's <c>project.frameworks[*].downloadDependencies</c>
    /// whose name starts <c>Microsoft.NETCore.App.Runtime.</c> (the WebAssembly runtime pack the host ships), each with
    /// the lower bound of its range (NuGet pins a pack as <c>[v, v]</c>), <c>MIT</c>, basis <c>owner-default</c>, origin
    /// the assets file, <c>&lt;inputs&gt;/&lt;path under <paramref name="inputsRoot"/>&gt;</c>.
    /// </summary>
    /// <exception cref="ArgumentException">An argument is null or empty.</exception>
    /// <exception cref="InvalidDataException">The file is not of its shape, or lies outside <paramref name="inputsRoot"/>.</exception>
    /// <exception cref="IOException">The file cannot be read.</exception>
    public static IReadOnlyList<InventoryComponent> CollectBrowserRuntimePacks(string assetsJsonPath, string inputsRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(assetsJsonPath);
        ArgumentException.ThrowIfNullOrEmpty(inputsRoot);
        var origin = InputsOrigin(assetsJsonPath, inputsRoot);
        using var assets = ReadJson(assetsJsonPath);
        var components = new List<InventoryComponent>();
        if (assets.RootElement.TryGetProperty("project", out var project) && project.ValueKind == JsonValueKind.Object
            && project.TryGetProperty("frameworks", out var frameworks) && frameworks.ValueKind == JsonValueKind.Object)
        {
            foreach (var framework in frameworks.EnumerateObject())
            {
                if (framework.Value.ValueKind != JsonValueKind.Object
                    || !framework.Value.TryGetProperty("downloadDependencies", out var downloads) || downloads.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var download in downloads.EnumerateArray())
                {
                    var name = download.TryGetProperty("name", out var n) ? n.GetString() : null;
                    var range = download.TryGetProperty("version", out var v) ? v.GetString() : null;
                    if (name is null || range is null || !name.StartsWith("Microsoft.NETCore.App.Runtime.", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    // NuGet writes an exact pin as "[10.0.0, 10.0.0]" (or "[10.0.0]"): its lower bound is the version.
                    var version = range.Trim('[', ']', '(', ')', ' ').Split(',')[0].Trim();
                    components.Add(new InventoryComponent(RuntimePack, name, version, RuntimePackExpression, OwnerDefault, origin));
                }
            }
        }

        return components;
    }

    /// <summary>
    /// <paramref name="path"/> relative to a named root: <c>&lt;nuget&gt;</c> when it lies under
    /// <paramref name="packagesRoot"/>, else <c>&lt;repo&gt;</c> when it lies under <paramref name="repositoryRoot"/>.
    /// </summary>
    /// <exception cref="InvalidDataException">The path lies under neither.</exception>
    internal static string Origin(string path, string packagesRoot, string repositoryRoot) =>
        Inventory.Relative(path, (NuGetRoot, packagesRoot), (RepoRoot, repositoryRoot))
            ?? throw new InvalidDataException($"{Path.GetFileName(path)} lies under neither the packages folder nor the repository, so it has no origin relative to a named root");

    /// <summary><paramref name="path"/> relative to <c>&lt;inputs&gt;</c>, the scanned outputs folder <paramref name="inputsRoot"/>.</summary>
    /// <exception cref="InvalidDataException">The path lies outside the folder.</exception>
    internal static string InputsOrigin(string path, string inputsRoot) =>
        Inventory.Relative(path, (InputsRoot, inputsRoot))
            ?? throw new InvalidDataException($"{Path.GetFileName(path)} lies outside the scanned inputs, so it has no origin relative to {InputsRoot}");

    private static void Check(string candidate, string packagesRoot, string repositoryRoot, LicenseOverrides overrides)
    {
        ArgumentException.ThrowIfNullOrEmpty(candidate);
        ArgumentException.ThrowIfNullOrEmpty(packagesRoot);
        ArgumentException.ThrowIfNullOrEmpty(repositoryRoot);
        ArgumentNullException.ThrowIfNull(overrides);
    }

    /// <summary>One package's component, its license read from its nuspec.</summary>
    private static InventoryComponent Component(string id, string version, string packagesRoot, string repositoryRoot, LicenseOverrides overrides)
    {
        var lowerId = id.ToLowerInvariant();
        var nuspec = Path.Combine(packagesRoot, lowerId, version.ToLowerInvariant(), lowerId + ".nuspec");
        var origin = Origin(nuspec, packagesRoot, repositoryRoot);
        var expression = DeclaredExpression(nuspec, origin);
        if (expression is null && overrides.Find(id, version) is { } entry)
        {
            return new InventoryComponent(Ecosystem, id, version, entry.Expression, NuspecOverride, origin);
        }

        return new InventoryComponent(Ecosystem, id, version, expression, NuspecExpression, origin);
    }

    /// <summary>The nuspec's <c>&lt;license type="expression"&gt;</c> text, or null for a file license, a bare URL or none.</summary>
    private static string? DeclaredExpression(string nuspec, string origin)
    {
        if (!File.Exists(nuspec))
        {
            throw new InvalidDataException($"{origin}: the package's nuspec is missing");
        }

        XDocument document;
        try
        {
            using var stream = new FileStream(nuspec, FileMode.Open, FileAccess.Read, FileShare.Read);
            document = XDocument.Load(stream);
        }
        catch (XmlException ex)
        {
            throw new InvalidDataException($"{origin}: the nuspec is not XML ({ex.Message})", ex);
        }

        var metadata = document.Root?.Elements().FirstOrDefault(element => element.Name.LocalName == "metadata")
            ?? throw new InvalidDataException($"{origin}: the nuspec has no metadata");
        var license = metadata.Elements().FirstOrDefault(element => element.Name.LocalName == "license");
        return license is not null && string.Equals((string?)license.Attribute("type"), "expression", StringComparison.Ordinal)
            ? license.Value.Trim()
            : null;
    }

    /// <summary>The assembly names, without their extension, of the boot manifest's <c>resources.assembly</c> and <c>resources.coreAssembly</c>.</summary>
    private static HashSet<string> BootAssemblies(string bootManifestPath)
    {
        var text = File.ReadAllText(bootManifestPath);
        var from = text.IndexOf(JsonStart, StringComparison.Ordinal);
        if (from >= 0)
        {
            from += JsonStart.Length;
            var to = text.IndexOf(JsonEnd, from, StringComparison.Ordinal);
            if (to < 0)
            {
                throw new InvalidDataException($"{Path.GetFileName(bootManifestPath)}: {JsonStart} has no {JsonEnd}");
            }

            text = text[from..to];
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            using var manifest = JsonDocument.Parse(text);
            if (!manifest.RootElement.TryGetProperty("resources", out var resources) || resources.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"{Path.GetFileName(bootManifestPath)}: the boot manifest has no resources");
            }

            foreach (var member in new[] { "assembly", "coreAssembly" })
            {
                if (!resources.TryGetProperty(member, out var list) || list.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var resource in list.EnumerateArray())
                {
                    if (resource.ValueKind == JsonValueKind.Object && resource.TryGetProperty("virtualPath", out var path) && path.GetString() is { } virtualPath)
                    {
                        names.Add(Path.GetFileNameWithoutExtension(virtualPath));
                    }
                }
            }
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{Path.GetFileName(bootManifestPath)}: the boot manifest is not JSON ({ex.Message})", ex);
        }

        return names;
    }

    /// <summary>The deps file's <c>libraries</c>: each key's id and version and its <c>type</c>.</summary>
    private static List<(string Id, string Version, string? Type)> Libraries(JsonElement deps, string path)
    {
        if (!deps.TryGetProperty("libraries", out var libraries) || libraries.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)}: no libraries object");
        }

        var list = new List<(string, string, string?)>();
        foreach (var library in libraries.EnumerateObject())
        {
            var (id, version) = SplitKey(library.Name, path);
            var type = library.Value.ValueKind == JsonValueKind.Object && library.Value.TryGetProperty("type", out var t) ? t.GetString() : null;
            list.Add((id, version, type));
        }

        return list;
    }

    /// <summary>The frameworks of a runtimeconfig file: <c>runtimeOptions.framework</c> and each of <c>runtimeOptions.frameworks</c>.</summary>
    private static List<(string Name, string Version)> Frameworks(JsonElement config, string path)
    {
        var list = new List<(string, string)>();
        if (!config.TryGetProperty("runtimeOptions", out var options) || options.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)}: no runtimeOptions object");
        }

        IEnumerable<JsonElement> frameworks = options.TryGetProperty("frameworks", out var many) && many.ValueKind == JsonValueKind.Array
            ? many.EnumerateArray()
            : options.TryGetProperty("framework", out var one) ? [one] : [];
        foreach (var framework in frameworks)
        {
            var name = framework.ValueKind == JsonValueKind.Object && framework.TryGetProperty("name", out var n) ? n.GetString() : null;
            var version = framework.ValueKind == JsonValueKind.Object && framework.TryGetProperty("version", out var v) ? v.GetString() : null;
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(version))
            {
                throw new InvalidDataException($"{Path.GetFileName(path)}: a framework without its name or version");
            }

            list.Add((name, version));
        }

        return list;
    }

    /// <summary>A deps or assets key, <c>&lt;id&gt;/&lt;version&gt;</c>.</summary>
    private static (string Id, string Version) SplitKey(string key, string path)
    {
        var slash = key.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0 || slash == key.Length - 1 || key.IndexOf('/', slash + 1) >= 0)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)}: \"{key}\" is not <id>/<version>");
        }

        return (key[..slash], key[(slash + 1)..]);
    }

    private static JsonDocument ReadJson(string path)
    {
        try
        {
            return JsonDocument.Parse(File.ReadAllText(path));
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)}: not JSON ({ex.Message})", ex);
        }
    }
}
