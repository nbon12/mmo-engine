using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.License;

namespace MmoEngine.SimCore.Vehicles.Tests.License;

/// <summary>
/// The license scan's NuGet collector (FR-031; specs/016-vehicle-physics-selection/contracts/license-scan.md, Inventory
/// and Collectors; research R18; tasks.md T086): the server target takes the publish's <c>&lt;app&gt;.deps.json</c>
/// libraries of <c>"type": "package"</c>, each license from the package's <c>.nuspec</c> in the global packages folder;
/// the browser target takes the <c>project.assets.json</c> <c>targets["net10.0/browser-wasm"]</c> packages with runtime
/// assets whose assembly appears in the published boot manifest. A <c>.nuspec</c> with <c>&lt;license type="file"&gt;</c>
/// or only a <c>&lt;licenseUrl&gt;</c> has no expression (the classifier's <c>NoLicense</c>) unless
/// <c>simcore/vehicles/license/overrides.json</c> names the package, its version and its expression with the evidence.
/// The inventory is canonical JSON: UTF-8, LF, sorted keys, components sorted by (ecosystem, name, version, origin), no
/// timestamps and no absolute paths (paths relative to a named root, here <c>&lt;repo&gt;</c> and <c>&lt;nuget&gt;</c>).
/// </summary>
/// <remarks>
/// <para>
/// The committed tree <c>simcore/vehicles/fixtures/license/nuget/</c> stands for one build's outputs: the server
/// publish's <c>simcore.deps.json</c>; the browser host's restore output <c>project.assets.json</c> and its published
/// boot manifest <c>wwwroot/_framework/dotnet.js</c> (.NET 10 embeds the manifest in the loader between the
/// <c>/*json-start*/</c> and <c>/*json-end*/</c> markers, as 015's measurement reads it); and <c>packages/</c>, a global
/// packages folder laid out as NuGet lays it out, <c>&lt;id lowercased&gt;/&lt;version&gt;/&lt;id lowercased&gt;.nuspec</c>.
/// Its packages: <c>Fixture.Alpha</c> 1.0.0 (<c>MIT</c>) on both targets; <c>Fixture.Beta</c> 2.1.0 (<c>MIT OR
/// Apache-2.0</c>) on the server, and on the browser target with a runtime assembly the boot manifest does not list;
/// <c>Fixture.FileLicense</c> 1.0.0 (a file license) on both targets; <c>Fixture.UrlLicense</c> 3.0.0 (a bare license
/// URL) on the server only; <c>Fixture.BuildOnly</c> 1.0.0, a browser-target package with build assets only;
/// <c>Fixture.Gamma</c> 0.9.0, listed under the assets file's <c>net10.0</c> target only, although the boot manifest names an
/// assembly <c>Fixture.Gamma</c>; and the projects <c>simcore</c> and <c>MmoEngine.SimCore</c>, which are no packages. The
/// assets file's <c>packageFolders</c> holds a runner's absolute path, which must never reach an inventory. The runtime
/// packs the builds run on are the server publish's <c>simcore.runtimeconfig.json</c> framework
/// (<c>Microsoft.NETCore.App</c> 10.0.0) and the assets file's <c>downloadDependencies</c> entry
/// <c>Microsoft.NETCore.App.Runtime.Mono.browser-wasm</c> <c>[10.0.0, 10.0.0]</c>.
/// </para>
/// <para>
/// The API these tests call beyond the contract, settled here (tasks.md T093 implements it), in
/// <c>MmoEngine.SimCore.Vehicles.Selection.License</c>:
/// </para>
/// <list type="bullet">
/// <item><c>NuGetCollector.CollectServer(string candidate, string depsJsonPath, string packagesRoot, string
/// repositoryRoot, LicenseOverrides overrides)</c> and <c>NuGetCollector.CollectBrowser(string candidate, string
/// assetsJsonPath, string bootManifestPath, string packagesRoot, string repositoryRoot, LicenseOverrides overrides)</c>
/// return an <c>Inventory</c> of the <c>nuget</c> components (<c>target</c> <c>server</c> or <c>browser</c>). A component's
/// <c>name</c> and <c>version</c> are the package's as the deps or assets file writes them, its <c>expression</c> the
/// nuspec's <c>&lt;license type="expression"&gt;</c> text as declared (null for a file license or a bare URL), its
/// <c>basis</c> <c>nuspec-expression</c> (also when no expression was declared) or <c>nuspec-override</c> when an override
/// gave the expression, and its <c>origin</c> the nuspec it read, <c>&lt;nuget&gt;/&lt;id lowercased&gt;/&lt;version&gt;/&lt;id
/// lowercased&gt;.nuspec</c>. A path under <c>packagesRoot</c> is written from <c>&lt;nuget&gt;</c>, any other path under
/// <c>repositoryRoot</c> from <c>&lt;repo&gt;</c>. A browser package is taken when one of its runtime assets' file name,
/// without its extension, equals the file name without its extension of a <c>virtualPath</c> in the boot manifest's
/// <c>resources.assembly</c> or <c>resources.coreAssembly</c>.</item>
/// <item><c>Inventory.ToJson()</c> gives the canonical JSON text, ending with a line feed, and <c>Inventory.Parse(string
/// json)</c> reads one (an <c>InvalidDataException</c> for text that is not an inventory).</item>
/// <item><c>LicenseOverrides.Empty</c> names nothing, and <c>LicenseOverrides.Parse(string json)</c> reads an overrides file's
/// text, as <c>Inventory.Parse</c> and <c>Boundary.Parse</c> read theirs (<c>ClassifierGoldenTests</c>):
/// <c>{"formatVersion": 1, "overrides": [{"package", "version", "expression", "evidence"}]}</c>, every member a
/// non-empty string; an entry missing one, or with an empty one, is an <c>InvalidDataException</c> naming that member. An
/// override applies to the package of exactly that id and version whose nuspec declares no expression.</item>
/// </list>
/// </remarks>
public sealed partial class NuGetCollectorTests
{
    private const string Candidate = "fixture";
    private const string Nuget = "nuget";
    private const string NuspecExpression = "nuspec-expression";
    private const string NuspecOverride = "nuspec-override";

    /// <summary>The committed tree, under the repository root.</summary>
    private static readonly string[] Tree = ["simcore", "vehicles", "fixtures", "license", "nuget"];

    /// <summary>The members of every inventory component (contracts/license-scan.md#inventory), in sorted order.</summary>
    private static readonly string[] ComponentMembers = ["basis", "ecosystem", "expression", "name", "origin", "version"];

    /// <summary>The members of an inventory, in sorted order.</summary>
    private static readonly string[] InventoryMembers = ["candidate", "components", "formatVersion", "target"];

    private static readonly Component Alpha =
        new(Nuget, "Fixture.Alpha", "1.0.0", "MIT", NuspecExpression, "<nuget>/fixture.alpha/1.0.0/fixture.alpha.nuspec");

    private static readonly Component Beta =
        new(Nuget, "Fixture.Beta", "2.1.0", "MIT OR Apache-2.0", NuspecExpression, "<nuget>/fixture.beta/2.1.0/fixture.beta.nuspec");

    private static readonly Component FileLicense =
        new(Nuget, "Fixture.FileLicense", "1.0.0", null, NuspecExpression, "<nuget>/fixture.filelicense/1.0.0/fixture.filelicense.nuspec");

    private static readonly Component UrlLicense =
        new(Nuget, "Fixture.UrlLicense", "3.0.0", null, NuspecExpression, "<nuget>/fixture.urllicense/3.0.0/fixture.urllicense.nuspec");

    /// <summary>The two targets.</summary>
    private static readonly string[] Targets = ["server", "browser"];

    /// <summary>
    /// contracts/license-scan.md, Collectors, the <c>nuget</c> row's server target. Given the committed tree's
    /// <c>simcore.deps.json</c>, whose libraries are four packages and two projects, and its packages folder, When the
    /// server collector runs with no override, Then the inventory is <c>formatVersion</c> 1, <c>candidate</c>
    /// <c>fixture</c>, <c>target</c> <c>server</c>, with exactly the members of the contract, and its components are exactly
    /// the four packages, each with the contract's six members: <c>Fixture.Alpha</c> 1.0.0 <c>MIT</c> and
    /// <c>Fixture.Beta</c> 2.1.0 <c>MIT OR Apache-2.0</c> (their nuspecs' expressions as declared), and
    /// <c>Fixture.FileLicense</c> 1.0.0 and <c>Fixture.UrlLicense</c> 3.0.0 with a null expression (a file license and a bare
    /// URL), each with basis <c>nuspec-expression</c> and its nuspec as origin; neither project is a component.
    /// </summary>
    [Fact]
    public void ServerCollectorReadsDepsJsonPackagesAndTheirNuspecLicenses()
    {
        var inventory = Collect("server", TreePath(), RepoPaths.Root, LicenseOverrides.Empty);

        var json = ParseInventory(inventory.ToJson(), "server");
        Assert.Equal([Alpha, Beta, FileLicense, UrlLicense], Components(json));
    }

    /// <summary>
    /// contracts/license-scan.md, Collectors, the <c>nuget</c> row's browser target ("<c>project.assets.json</c>
    /// <c>targets["net10.0/browser-wasm"]</c> packages with runtime assets whose assembly appears in the published boot
    /// manifest"). Given the committed tree's <c>project.assets.json</c> and <c>wwwroot/_framework/dotnet.js</c>, When the
    /// browser collector runs with no override, Then the inventory is <c>candidate</c> <c>fixture</c>, <c>target</c>
    /// <c>browser</c>, and its components are exactly <c>Fixture.Alpha</c> 1.0.0 <c>MIT</c> and <c>Fixture.FileLicense</c>
    /// 1.0.0 with a null expression: not <c>Fixture.Beta</c> (its runtime assembly is not in the boot manifest), not
    /// <c>Fixture.BuildOnly</c> (no runtime asset), not <c>Fixture.Gamma</c> (only under the <c>net10.0</c> target), not the
    /// <c>MmoEngine.SimCore</c> project, and not <c>Fixture.UrlLicense</c> (a server package only).
    /// </summary>
    [Fact]
    public void BrowserCollectorReadsAssetsWithRuntimeAssembliesInTheBootManifest()
    {
        var inventory = Collect("browser", TreePath(), RepoPaths.Root, LicenseOverrides.Empty);

        var json = ParseInventory(inventory.ToJson(), "browser");
        Assert.Equal([Alpha, FileLicense], Components(json));
    }

    /// <summary>
    /// contracts/license-scan.md#inventory ("Canonical JSON: UTF-8, LF, sorted keys, components sorted by (ecosystem, name,
    /// version, origin), no timestamps, no absolute paths (paths are relative to a named root)"). Given the committed tree
    /// and two copies of it placed at the same relative path under two other temporary roots, the second with its deps
    /// file's libraries and targets, its assets file's targets and libraries, and its boot manifest's assemblies written in
    /// reverse order, When each target is collected from all three, Then the three texts are byte for byte equal; the text
    /// has no carriage return and no byte order mark and ends with a line feed; every object's keys are in ordinal order;
    /// the components are in (ecosystem, name, version, origin) order; no string is a rooted path, a Windows drive path,
    /// holds any of the three roots, the temporary folder or the runner path of the assets file's <c>packageFolders</c>, or
    /// holds a clock time; every origin starts with <c>&lt;nuget&gt;/</c> or <c>&lt;repo&gt;/</c>; and
    /// <c>Inventory.Parse</c> of the text writes it back unchanged.
    /// </summary>
    [Fact]
    public void InventoryIsCanonical()
    {
        using var plain = TempDirectories.Create("nuget-canonical-plain");
        using var reordered = TempDirectories.Create("nuget-canonical-reordered");
        var plainTree = CopyTree(plain.Path);
        var reorderedTree = CopyTree(reordered.Path);
        Reorder(reorderedTree);

        foreach (var target in Targets)
        {
            var committed = Collect(target, TreePath(), RepoPaths.Root, LicenseOverrides.Empty).ToJson();
            var fromPlain = Collect(target, plainTree, plain.Path, LicenseOverrides.Empty).ToJson();
            var fromReordered = Collect(target, reorderedTree, reordered.Path, LicenseOverrides.Empty).ToJson();

            Assert.Equal(committed, fromPlain);
            Assert.Equal(committed, fromReordered);
            AssertCanonical(target, committed, [RepoPaths.Root, plain.Path, reordered.Path, TempDirectories.SystemTemp, "/home/runner"]);
            Assert.Equal(committed, Inventory.Parse(committed).ToJson());
        }
    }

    /// <summary>
    /// contracts/license-scan.md, Collectors ("A <c>.nuspec</c> with <c>&lt;license type="file"&gt;</c> or only a
    /// <c>&lt;licenseUrl&gt;</c> is <c>NoLicense</c> unless <c>simcore/vehicles/license/overrides.json</c> names the package,
    /// its version and its expression with the evidence"). Given the committed overrides file, Then it is
    /// <c>formatVersion</c> 1 with an <c>overrides</c> list whose every entry has exactly <c>package</c>, <c>version</c>,
    /// <c>expression</c> and <c>evidence</c>, each a non-empty string, and <c>LicenseOverrides.Parse</c> reads it. Given an
    /// overrides file naming <c>Fixture.FileLicense</c> 1.0.0 as <c>MIT</c> and <c>Fixture.UrlLicense</c> at 2.0.0 (the tree
    /// has 3.0.0), each with its evidence, When both targets are collected with it, Then <c>Fixture.FileLicense</c> has the
    /// expression <c>MIT</c> with basis <c>nuspec-override</c> and its nuspec as origin on both targets,
    /// <c>Fixture.UrlLicense</c> keeps a null expression with basis <c>nuspec-expression</c> (another version is not named),
    /// and every other component is unchanged. And an overrides entry missing any one of the four members, or with an
    /// empty <c>evidence</c>, is refused by <c>LicenseOverrides.Parse</c> with an <c>InvalidDataException</c> naming that
    /// member.
    /// </summary>
    [Fact]
    public void OverridesNameThePackageVersionExpressionAndEvidence()
    {
        // The committed overrides: every entry names the package, version, expression and evidence.
        var committedText = RepoPaths.ReadAllText("simcore", "vehicles", "license", "overrides.json");
        using (var committed = JsonDocument.Parse(committedText))
        {
            var root = committed.RootElement;
            Assert.Equal(JsonValueKind.Object, root.ValueKind);
            Assert.Equal(["formatVersion", "overrides"], root.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
            Assert.Equal(1, root.GetProperty("formatVersion").GetInt32());
            Assert.Equal(JsonValueKind.Array, root.GetProperty("overrides").ValueKind);
            Assert.All(root.GetProperty("overrides").EnumerateArray(), entry =>
            {
                Assert.Equal(["evidence", "expression", "package", "version"], entry.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
                Assert.All(entry.EnumerateObject(), member => Assert.False(
                    member.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(member.Value.GetString()),
                    $"overrides.json: {entry}: {member.Name} must be a non-empty string"));
            });
        }

        _ = LicenseOverrides.Parse(committedText);

        // An override applies to exactly its package and version.
        var overrides = LicenseOverrides.Parse("""
            {
              "formatVersion": 1,
              "overrides": [
                {
                  "evidence": "LICENSE.txt in Fixture.FileLicense 1.0.0 is the MIT License text, word for word",
                  "expression": "MIT",
                  "package": "Fixture.FileLicense",
                  "version": "1.0.0"
                },
                {
                  "evidence": "the license URL of Fixture.UrlLicense 2.0.0 serves the MIT License text",
                  "expression": "MIT",
                  "package": "Fixture.UrlLicense",
                  "version": "2.0.0"
                }
              ]
            }

            """);
        var overridden = FileLicense with { Expression = "MIT", Basis = NuspecOverride };

        var server = ParseInventory(Collect("server", TreePath(), RepoPaths.Root, overrides).ToJson(), "server");
        Assert.Equal([Alpha, Beta, overridden, UrlLicense], Components(server));
        var browser = ParseInventory(Collect("browser", TreePath(), RepoPaths.Root, overrides).ToJson(), "browser");
        Assert.Equal([Alpha, overridden], Components(browser));

        // An entry that does not name all four is refused, naming what it lacks.
        string[] members = ["package", "version", "expression", "evidence"];
        foreach (var missing in members)
        {
            var entry = new JsonObject();
            foreach (var member in members.Where(m => m != missing))
            {
                entry[member] = member == "expression" ? "MIT" : member == "package" ? "Fixture.FileLicense" : member == "version" ? "1.0.0" : "the license text is MIT";
            }

            var text = new JsonObject { ["formatVersion"] = 1, ["overrides"] = new JsonArray(entry) }.ToJsonString() + "\n";
            var refused = Assert.Throws<InvalidDataException>(() => LicenseOverrides.Parse(text));
            Assert.Contains(missing, refused.Message, StringComparison.Ordinal);
        }

        const string EmptyEvidence = """
            {"formatVersion": 1, "overrides": [{"evidence": "", "expression": "MIT", "package": "Fixture.FileLicense", "version": "1.0.0"}]}

            """;
        var refusedEmpty = Assert.Throws<InvalidDataException>(() => LicenseOverrides.Parse(EmptyEvidence));
        Assert.Contains("evidence", refusedEmpty.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// contracts/license-scan.md#api, the runtime-pack collectors, and the scan's <c>--inputs</c>, a build's outputs
    /// wherever they lie (the selection job publishes under <c>$RUNNER_TEMP</c>, contracts/ci-jobs.md; tasks.md T093's
    /// review fix). Given the committed tree, and a copy of it in a temporary folder outside the repository, When
    /// <c>BuildScan.Server</c> and <c>BuildScan.Browser</c> scan each (the repository root the same, the packages folder
    /// each tree's own), Then neither refuses, and for each target the copy's inventory text equals the committed tree's
    /// byte for byte; the server's <c>runtime-pack</c> components are exactly <c>Microsoft.NETCore.App</c> 10.0.0
    /// <c>MIT</c>, basis <c>owner-default</c>, origin <c>&lt;inputs&gt;/simcore.runtimeconfig.json</c>; the browser's exactly
    /// <c>Microsoft.NETCore.App.Runtime.Mono.browser-wasm</c> 10.0.0 <c>MIT</c>, basis <c>owner-default</c>, origin
    /// <c>&lt;inputs&gt;/project.assets.json</c>; the <c>nuget</c> components are the collectors' (four on the server, two on
    /// the browser); and no string of either text holds the temporary folder or the repository's path.
    /// </summary>
    [Fact]
    public void RuntimePacksAreWrittenFromTheScannedInputsWhereverTheyLie()
    {
        using var outside = TempDirectories.CopyOf(TreePath(), "nuget-outside-repository");
        Assert.True(
            Path.GetRelativePath(RepoPaths.Root, outside.Path).StartsWith("..", StringComparison.Ordinal),
            $"the copy {outside.Path} must lie outside the repository {RepoPaths.Root}");

        var inRepository = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["server"] = BuildScan.Server(Candidate, TreePath(), TreePath("packages"), RepoPaths.Root, LicenseOverrides.Empty).ToJson(),
            ["browser"] = BuildScan.Browser(Candidate, TreePath(), TreePath("packages"), RepoPaths.Root, LicenseOverrides.Empty).ToJson(),
        };
        var copied = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["server"] = BuildScan.Server(Candidate, outside.Path, outside.Combine("packages"), RepoPaths.Root, LicenseOverrides.Empty).ToJson(),
            ["browser"] = BuildScan.Browser(Candidate, outside.Path, outside.Combine("packages"), RepoPaths.Root, LicenseOverrides.Empty).ToJson(),
        };

        var runtimePacks = new Dictionary<string, Component>(StringComparer.Ordinal)
        {
            ["server"] = new("runtime-pack", "Microsoft.NETCore.App", "10.0.0", "MIT", "owner-default", "<inputs>/simcore.runtimeconfig.json"),
            ["browser"] = new("runtime-pack", "Microsoft.NETCore.App.Runtime.Mono.browser-wasm", "10.0.0", "MIT", "owner-default", "<inputs>/project.assets.json"),
        };
        var packages = new Dictionary<string, Component[]>(StringComparer.Ordinal)
        {
            ["server"] = [Alpha, Beta, FileLicense, UrlLicense],
            ["browser"] = [Alpha, FileLicense],
        };
        foreach (var target in Targets)
        {
            Assert.Equal(inRepository[target], copied[target]);
            var components = Components(ParseInventory(copied[target], target));
            Assert.Equal(packages[target], components.Where(c => c.Ecosystem == Nuget).ToArray());
            Assert.Equal([runtimePacks[target]], components.Where(c => c.Ecosystem != Nuget).ToArray());
            Assert.DoesNotContain(Path.TrimEndingDirectorySeparator(outside.Path), copied[target], StringComparison.Ordinal);
            Assert.DoesNotContain(Path.TrimEndingDirectorySeparator(RepoPaths.Root), copied[target], StringComparison.Ordinal);
        }
    }

    /// <summary>A path in the committed tree.</summary>
    private static string TreePath(params string[] parts) => RepoPaths.Combine([.. Tree, .. parts]);

    /// <summary>Runs <paramref name="target"/>'s collector over the tree at <paramref name="tree"/>.</summary>
    private static Inventory Collect(string target, string tree, string repositoryRoot, LicenseOverrides overrides)
    {
        var packages = Path.Combine(tree, "packages");
        return target switch
        {
            "server" => NuGetCollector.CollectServer(Candidate, Path.Combine(tree, "simcore.deps.json"), packages, repositoryRoot, overrides),
            "browser" => NuGetCollector.CollectBrowser(
                Candidate,
                Path.Combine(tree, "project.assets.json"),
                Path.Combine(tree, "wwwroot", "_framework", "dotnet.js"),
                packages,
                repositoryRoot,
                overrides),
            _ => throw new ArgumentOutOfRangeException(nameof(target), target, "Not a license scan target."),
        };
    }

    /// <summary>
    /// The inventory text parsed, held to the contract's top level: exactly its four members, <c>formatVersion</c> 1, this
    /// test's candidate and <paramref name="target"/>.
    /// </summary>
    private static JsonObject ParseInventory(string text, string target)
    {
        var json = Assert.IsType<JsonObject>(JsonNode.Parse(text));
        Assert.Equal(InventoryMembers, json.Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(1, json["formatVersion"]!.GetValue<int>());
        Assert.Equal(Candidate, json["candidate"]!.GetValue<string>());
        Assert.Equal(target, json["target"]!.GetValue<string>());
        return json;
    }

    /// <summary>The inventory's components, each held to the contract's six members.</summary>
    private static Component[] Components(JsonObject inventory) =>
    [
        .. Assert.IsType<JsonArray>(inventory["components"]).Select(node =>
        {
            var component = Assert.IsType<JsonObject>(node);
            Assert.Equal(ComponentMembers, component.Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
            return new Component(
                component["ecosystem"]!.GetValue<string>(),
                component["name"]!.GetValue<string>(),
                component["version"]!.GetValue<string>(),
                component["expression"]?.GetValue<string>(),
                component["basis"]!.GetValue<string>(),
                component["origin"]!.GetValue<string>());
        }),
    ];

    /// <summary>Holds <paramref name="text"/> to the contract's canonical form, with none of <paramref name="forbidden"/> in it.</summary>
    private static void AssertCanonical(string target, string text, string[] forbidden)
    {
        Assert.False(text.Contains('\r', StringComparison.Ordinal), $"{target}: the inventory has a carriage return");
        Assert.False(text.StartsWith('\uFEFF'), $"{target}: the inventory starts with a byte order mark");
        Assert.True(text.EndsWith('\n'), $"{target}: the inventory does not end with a line feed");

        using var document = JsonDocument.Parse(text);
        AssertSortedKeys(document.RootElement, "$");
        var keys = document.RootElement.GetProperty("components").EnumerateArray()
            .Select(c => (c.GetProperty("ecosystem").GetString()!, c.GetProperty("name").GetString()!, c.GetProperty("version").GetString()!, c.GetProperty("origin").GetString()!))
            .ToArray();
        var sorted = keys.Order(ComponentOrder.Instance).ToArray();
        Assert.Equal(sorted, keys);

        foreach (var value in Strings(document.RootElement))
        {
            Assert.False(Path.IsPathRooted(value), $"{target}: \"{value}\" is an absolute path");
            Assert.False(DrivePath().IsMatch(value), $"{target}: \"{value}\" is a drive path");
            Assert.False(ClockTime().IsMatch(value), $"{target}: \"{value}\" holds a clock time");
            foreach (var root in forbidden)
            {
                var trimmed = Path.TrimEndingDirectorySeparator(root);
                Assert.False(value.Contains(trimmed, StringComparison.Ordinal), $"{target}: \"{value}\" holds the path {trimmed}");
            }
        }

        Assert.All(document.RootElement.GetProperty("components").EnumerateArray(), c =>
        {
            var origin = c.GetProperty("origin").GetString()!;
            Assert.True(
                origin.StartsWith("<nuget>/", StringComparison.Ordinal) || origin.StartsWith("<repo>/", StringComparison.Ordinal),
                $"{target}: origin \"{origin}\" is not relative to <nuget> or <repo>");
        });
    }

    /// <summary>Every object's property names under <paramref name="element"/> are in strictly ascending ordinal order.</summary>
    private static void AssertSortedKeys(JsonElement element, string path)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                var names = element.EnumerateObject().Select(p => p.Name).ToArray();
                for (var i = 1; i < names.Length; i++)
                {
                    Assert.True(
                        string.CompareOrdinal(names[i - 1], names[i]) < 0,
                        $"{path}: the key \"{names[i]}\" follows \"{names[i - 1]}\"; keys must be in ordinal order");
                }

                foreach (var property in element.EnumerateObject())
                {
                    AssertSortedKeys(property.Value, $"{path}.{property.Name}");
                }

                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                {
                    AssertSortedKeys(item, $"{path}[{index++}]");
                }

                break;
            default:
                break;
        }
    }

    /// <summary>Every string value under <paramref name="element"/>.</summary>
    private static IEnumerable<string> Strings(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                yield return element.GetString()!;
                break;
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    foreach (var value in Strings(property.Value))
                    {
                        yield return value;
                    }
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    foreach (var value in Strings(item))
                    {
                        yield return value;
                    }
                }

                break;
            default:
                break;
        }
    }

    /// <summary>
    /// Copies the committed tree to <c>&lt;root&gt;/simcore/vehicles/fixtures/license/nuget</c>, the same path relative to
    /// <paramref name="root"/> as the committed tree's to the repository root, opening each source file for reading only,
    /// and returns the copy's path.
    /// </summary>
    private static string CopyTree(string root)
    {
        var target = Path.Combine([root, .. Tree]);
        Copy(TreePath(), target);
        return target;

        static void Copy(string source, string destination)
        {
            Directory.CreateDirectory(destination);
            foreach (var file in Directory.GetFiles(source).Order(StringComparer.Ordinal))
            {
                using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var output = new FileStream(Path.Combine(destination, Path.GetFileName(file)), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                input.CopyTo(output);
            }

            foreach (var directory in Directory.GetDirectories(source).Order(StringComparer.Ordinal))
            {
                Copy(directory, Path.Combine(destination, Path.GetFileName(directory)));
            }
        }
    }

    /// <summary>
    /// Rewrites the copy at <paramref name="tree"/> with the same content in another order: the deps file's libraries and
    /// target entries, the assets file's targets' entries and libraries, and the boot manifest's assemblies, each reversed.
    /// </summary>
    private static void Reorder(string tree)
    {
        var depsPath = Path.Combine(tree, "simcore.deps.json");
        var deps = JsonNode.Parse(File.ReadAllText(depsPath))!.AsObject();
        Reverse(deps["libraries"]!.AsObject());
        foreach (var entry in deps["targets"]!.AsObject())
        {
            Reverse(entry.Value!.AsObject());
        }

        File.WriteAllText(depsPath, deps.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");

        var assetsPath = Path.Combine(tree, "project.assets.json");
        var assets = JsonNode.Parse(File.ReadAllText(assetsPath))!.AsObject();
        Reverse(assets["libraries"]!.AsObject());
        foreach (var entry in assets["targets"]!.AsObject())
        {
            Reverse(entry.Value!.AsObject());
        }

        File.WriteAllText(assetsPath, assets.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");

        const string Start = "/*json-start*/";
        const string End = "/*json-end*/";
        var bootPath = Path.Combine(tree, "wwwroot", "_framework", "dotnet.js");
        var loader = File.ReadAllText(bootPath);
        var from = loader.IndexOf(Start, StringComparison.Ordinal) + Start.Length;
        var to = loader.IndexOf(End, from, StringComparison.Ordinal);
        Assert.True(from >= Start.Length && to > from, "the boot manifest's markers were not found in the copy");
        var manifest = JsonNode.Parse(loader[from..to])!.AsObject();
        var assemblies = manifest["resources"]!["assembly"]!.AsArray();
        var reversed = assemblies.Select(a => a!.DeepClone()).Reverse().ToArray();
        assemblies.Clear();
        foreach (var assembly in reversed)
        {
            assemblies.Add(assembly);
        }

        File.WriteAllText(bootPath, string.Concat(loader.AsSpan(0, from), manifest.ToJsonString(), loader.AsSpan(to)));
    }

    /// <summary>Rewrites <paramref name="json"/>'s members in reverse order.</summary>
    private static void Reverse(JsonObject json)
    {
        var members = json.Select(p => (p.Key, Value: p.Value?.DeepClone())).Reverse().ToArray();
        json.Clear();
        foreach (var (key, value) in members)
        {
            json[key] = value;
        }
    }

    /// <summary>A Windows drive path, such as <c>C:\</c> or <c>C:/</c>.</summary>
    [GeneratedRegex(@"\b[A-Za-z]:[\\/]", RegexOptions.CultureInvariant)]
    private static partial Regex DrivePath();

    /// <summary>A clock time, as an ISO 8601 date and time or a time of day.</summary>
    [GeneratedRegex(@"\d{4}-\d{2}-\d{2}[T ]\d{2}:\d{2}|\b\d{2}:\d{2}:\d{2}\b", RegexOptions.CultureInvariant)]
    private static partial Regex ClockTime();

    /// <summary>One inventory component, member for member (contracts/license-scan.md#inventory).</summary>
    private sealed record Component(string Ecosystem, string Name, string Version, string? Expression, string Basis, string Origin);

    /// <summary>(ecosystem, name, version, origin), each compared ordinally, in that order.</summary>
    private sealed class ComponentOrder : IComparer<(string Ecosystem, string Name, string Version, string Origin)>
    {
        public static ComponentOrder Instance { get; } = new();

        public int Compare((string Ecosystem, string Name, string Version, string Origin) x, (string Ecosystem, string Name, string Version, string Origin) y)
        {
            var order = string.CompareOrdinal(x.Ecosystem, y.Ecosystem);
            order = order != 0 ? order : string.CompareOrdinal(x.Name, y.Name);
            order = order != 0 ? order : string.CompareOrdinal(x.Version, y.Version);
            return order != 0 ? order : string.CompareOrdinal(x.Origin, y.Origin);
        }
    }
}
