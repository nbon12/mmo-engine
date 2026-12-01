using System.Text;
using System.Text.Json;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.License;

namespace MmoEngine.SimCore.Vehicles.Tests.License;

/// <summary>
/// The license classifier on committed inventories (FR-031; US2 scenario 10; specs/016-vehicle-physics-selection/
/// contracts/license-scan.md, Classifier, Output and Tests; research R18; tasks.md T085, T093): "<c>ClassifierGoldenTests</c>:
/// committed <c>simcore/vehicles/fixtures/license/&lt;case&gt;.inventory.json</c> in, <c>&lt;case&gt;.expected.json</c>
/// compared byte for byte: all allowed (Pass); a transitive dependency licensed <c>GPL-3.0-only</c> (Blocked, naming the
/// component and the expression; US2 scenario 10); <c>dlmalloc</c> as <c>CC0-1.0</c>; a Sun-notice musl member as
/// <c>SunPro</c>; foldhash as <c>Zlib</c>; an unmapped member (<c>NoLicense</c>); an OS-toolchain component (boundary, not
/// blocking); a NuGet license by file or bare URL (<c>NoLicense</c>)." US2 scenario 10: "Given a fixture license input in
/// which a candidate's added components include a transitive dependency licensed GPL-3.0-only, When the selection runs,
/// Then that candidate is LicenseBlocked (<c>LicenseNotAllowed</c>) [...]. The reason names the component and its license
/// expression." This class holds the classifier's half: the result names the component and the expression; the
/// selection's half is <c>SelectionRunInputTests.AGplTransitiveDependencyIsLicenseBlockedInEveryMode</c> (tasks.md T088).
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contract, settled here (tasks.md T085, T093), in
/// <c>MmoEngine.SimCore.Vehicles.Selection.License</c>: <c>Inventory.Parse(string json)</c> and
/// <c>Boundary.Parse(string json)</c>, which read an inventory (the contract's Inventory) and
/// <c>simcore/vehicles/license/boundary.json</c>; the contract's pure <c>LicenseClassifier.Classify(Inventory inventory,
/// Boundary boundary)</c>; and its <c>LicenseResult</c>, the report's <c>license</c> member for one candidate and target
/// (contracts/license-scan.md#output): <c>Verdict</c> (the enum <c>LicenseVerdict</c>, <c>Pass</c> or <c>Blocked</c>),
/// <c>Blocked</c> (each a <c>BlockedComponent</c> with <c>Component</c>, <c>Version</c>, <c>Expression</c>, null when none
/// is declared, and <c>Reason</c>, a <c>LicenseFailure</c> of <c>SpdxTests</c>), <c>Boundary</c> (each a
/// <c>BoundaryComponent</c> with <c>Component</c>, <c>Expression</c> and <c>Evidence</c>), <c>ComponentCount</c> (every
/// component of the inventory, the boundary's included) and <c>ToJson()</c>, the member as canonical JSON text, which
/// the committed <c>&lt;case&gt;.expected.json</c> holds byte for byte as UTF-8 with LF line ends and no byte order mark.
/// </para>
/// <para>
/// tasks.md T093 commits the inventories, the expected results and the boundary. Each case's inventory is read here a
/// second time, as plain JSON, so the expectations come from the input and not from the classifier: a blocked case's
/// inventory holds exactly one component outside the boundary with the row's expression (none declared for
/// <c>NoLicense</c>) in the row's ecosystem where the row names one, and the result blocks exactly that component, by its
/// name and version, with the row's reason. Boundary components never block. Every file is opened read-only through
/// <see cref="RepoPaths"/>, and no test writes a file.
/// </para>
/// </remarks>
public sealed class ClassifierGoldenTests
{
    private const string Pass = "Pass";
    private const string Blocked = "Blocked";
    private const string LicenseNotAllowed = nameof(LicenseFailure.LicenseNotAllowed);
    private const string NoLicense = nameof(LicenseFailure.NoLicense);

    /// <summary>The members of the report's <c>license</c> member for one target (contracts/license-scan.md#output).</summary>
    private static readonly string[] ResultMembers = ["blocked", "boundary", "componentCount", "verdict"];

    /// <summary>The members of a <c>blocked[]</c> entry.</summary>
    private static readonly string[] BlockedMembers = ["component", "expression", "reason", "version"];

    /// <summary>The members of a <c>boundary[]</c> entry.</summary>
    private static readonly string[] BoundaryMembers = ["component", "evidence", "expression"];

    /// <summary>The committed boundary, <c>simcore/vehicles/license/boundary.json</c>, read once.</summary>
    private static readonly Lazy<Boundary> CommittedBoundary = new(() => Boundary.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "license", "boundary.json")));

    /// <summary>
    /// The cases of contracts/license-scan.md, Tests, each with the verdict it gives and, for a blocked case, the
    /// offending component's ecosystem (null where the contract names none), declared expression (null for none) and
    /// reason, and its name and version where the contract names them (foldhash 0.2.0, contracts/license-scan.md#output).
    /// </summary>
    private static readonly LicenseCase[] ExpectedCases =
    [
        new("all-allowed", Pass, null, null, null),
        new("gpl-transitive", Blocked, null, "GPL-3.0-only", LicenseNotAllowed),
        new("dlmalloc-cc0", Blocked, "emscripten", "CC0-1.0", LicenseNotAllowed),
        new("musl-sunpro", Blocked, "emscripten", "SunPro", LicenseNotAllowed),
        new("foldhash-zlib", Blocked, "cargo", "Zlib", LicenseNotAllowed) { Component = "foldhash", Version = "0.2.0" },
        new("unmapped-member", Blocked, "emscripten", null, NoLicense),
        new("os-toolchain-boundary", Pass, null, null, null) { ListsTheOsToolchain = true },
        new("nuget-license-file", Blocked, "nuget", null, NoLicense),
        new("nuget-license-url", Blocked, "nuget", null, NoLicense),
    ];

    /// <summary>One row per case, by name.</summary>
    public static TheoryData<string> Cases => [.. ExpectedCases.Select(c => c.Name)];

    /// <summary>
    /// FR-031, US2 scenario 10 and contracts/license-scan.md, case by case: Given the committed
    /// <c>&lt;case&gt;.inventory.json</c> and the committed boundary, When <c>LicenseClassifier.Classify</c> classifies it,
    /// Then <c>ToJson()</c> gives the committed <c>&lt;case&gt;.expected.json</c> byte for byte; and the result is the
    /// case's: <c>all-allowed</c> Pass with nothing blocked; <c>gpl-transitive</c> Blocked, naming the inventory's
    /// <c>GPL-3.0-only</c> component by name and version with <c>GPL-3.0-only</c> and <c>LicenseNotAllowed</c>;
    /// <c>dlmalloc-cc0</c>, <c>musl-sunpro</c> and <c>foldhash-zlib</c> Blocked with <c>CC0-1.0</c>, <c>SunPro</c> and
    /// <c>Zlib</c> (foldhash 0.2.0), each <c>LicenseNotAllowed</c>; <c>unmapped-member</c>, <c>nuget-license-file</c> and
    /// <c>nuget-license-url</c> Blocked with no expression and <c>NoLicense</c>; and <c>os-toolchain-boundary</c> Pass with
    /// its OS-toolchain components listed under <c>boundary</c>, each with its evidence, and nothing blocked. No boundary
    /// component is blocked, the component count is the inventory's, and the expected file holds exactly the contract's
    /// members with these values.
    /// </summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public void EachInventoryGivesItsExpectedResult(string name)
    {
        var row = Assert.Single(ExpectedCases, c => c.Name == name);
        var inventoryJson = RepoPaths.ReadAllText("simcore", "vehicles", "fixtures", "license", name + ".inventory.json");
        var expectedBytes = RepoPaths.ReadAllBytes("simcore", "vehicles", "fixtures", "license", name + ".expected.json");
        var components = ReadComponents(inventoryJson, name);

        var result = LicenseClassifier.Classify(Inventory.Parse(inventoryJson), CommittedBoundary.Value);

        // The golden: the result's JSON is the committed expected file, byte for byte.
        var actualBytes = Encoding.UTF8.GetBytes(result.ToJson());
        Assert.False(expectedBytes is [0xEF, 0xBB, 0xBF, ..], $"{name}.expected.json starts with a byte order mark");
        Assert.True(Array.IndexOf(expectedBytes, (byte)'\r') < 0, $"{name}.expected.json holds a carriage return; it is LF only");
        var differs = 0;
        while (differs < expectedBytes.Length && differs < actualBytes.Length && expectedBytes[differs] == actualBytes[differs])
        {
            differs++;
        }

        Assert.True(
            differs == expectedBytes.Length && differs == actualBytes.Length,
            $"{name}: the classifier's result ({actualBytes.Length} bytes) and {name}.expected.json ({expectedBytes.Length} bytes) first differ at byte {differs}:\n"
            + $"classifier:\n{Encoding.UTF8.GetString(actualBytes)}\nexpected:\n{Encoding.UTF8.GetString(expectedBytes)}");

        // The result is the case's, with the expectations read from the inventory.
        Assert.Equal(row.Verdict, result.Verdict.ToString());
        Assert.Equal(components.Count, result.ComponentCount);
        var boundaryNames = result.Boundary.Select(b => b.Component).ToHashSet(StringComparer.Ordinal);
        Assert.All(result.Blocked, entry => Assert.False(
            boundaryNames.Contains(entry.Component),
            $"{name}: {entry.Component} is listed under boundary and blocked; boundary components never block"));
        Assert.All(result.Boundary, entry => Assert.False(string.IsNullOrEmpty(entry.Evidence), $"{name}: the boundary component {entry.Component} has no evidence"));

        if (row.Verdict == Pass)
        {
            Assert.Empty(result.Blocked);
        }
        else
        {
            var offending = components
                .Where(c => !boundaryNames.Contains(c.Name))
                .Where(c => row.Ecosystem is null || c.Ecosystem == row.Ecosystem)
                .Where(c => row.Expression is null ? string.IsNullOrEmpty(c.Expression) : c.Expression == row.Expression)
                .ToArray();
            Assert.True(
                offending.Length == 1,
                $"{name}: the inventory holds {offending.Length} components outside the boundary{(row.Ecosystem is null ? string.Empty : " in " + row.Ecosystem)} "
                + $"with {(row.Expression is null ? "no expression" : row.Expression)}, not exactly the one the case blocks");
            var component = offending[0];
            if (row.Component is not null)
            {
                Assert.Equal(row.Component, component.Name);
                Assert.Equal(row.Version, component.Version);
            }

            var blocked = Assert.Single(result.Blocked);
            Assert.Equal(component.Name, blocked.Component);
            Assert.Equal(component.Version, blocked.Version);
            Assert.Equal(row.Expression, blocked.Expression);
            Assert.Equal(row.Reason, blocked.Reason.ToString());
        }

        if (row.ListsTheOsToolchain)
        {
            var toolchain = components.Where(c => c.Ecosystem == "os-toolchain").ToArray();
            Assert.True(toolchain.Length > 0, $"{name}: the inventory holds no os-toolchain component");
            Assert.All(toolchain, c => Assert.True(boundaryNames.Contains(c.Name), $"{name}: the os-toolchain component {c.Name} is not listed under boundary"));
        }

        // The committed file holds exactly the contract's members, with the result's values.
        using var expected = JsonDocument.Parse(expectedBytes);
        var root = expected.RootElement;
        Assert.Equal(ResultMembers, Members(root));
        Assert.Equal(row.Verdict, root.GetProperty("verdict").GetString());
        Assert.Equal(components.Count, root.GetProperty("componentCount").GetInt32());
        var blockedEntries = root.GetProperty("blocked").EnumerateArray().ToArray();
        Assert.Equal(result.Blocked.Count, blockedEntries.Length);
        for (var i = 0; i < blockedEntries.Length; i++)
        {
            var entry = blockedEntries[i];
            Assert.Equal(BlockedMembers, Members(entry));
            Assert.Equal(result.Blocked[i].Component, entry.GetProperty("component").GetString());
            Assert.Equal(result.Blocked[i].Version, entry.GetProperty("version").GetString());
            Assert.Equal(result.Blocked[i].Expression, StringOrNull(entry.GetProperty("expression")));
            Assert.Equal(result.Blocked[i].Reason.ToString(), entry.GetProperty("reason").GetString());
        }

        var boundaryEntries = root.GetProperty("boundary").EnumerateArray().ToArray();
        Assert.Equal(result.Boundary.Count, boundaryEntries.Length);
        for (var i = 0; i < boundaryEntries.Length; i++)
        {
            var entry = boundaryEntries[i];
            Assert.Equal(BoundaryMembers, Members(entry));
            Assert.Equal(result.Boundary[i].Component, entry.GetProperty("component").GetString());
            Assert.Equal(result.Boundary[i].Expression, StringOrNull(entry.GetProperty("expression")));
            Assert.Equal(result.Boundary[i].Evidence, entry.GetProperty("evidence").GetString());
        }
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// The inventory's components, read as plain JSON (contracts/license-scan.md#inventory): each one's
    /// <c>ecosystem</c>, <c>name</c>, <c>version</c> and declared <c>expression</c> (null when none is declared).
    /// </summary>
    private static List<InventoryEntry> ReadComponents(string json, string name)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal(JsonValueKind.Object, root.ValueKind);
        Assert.Equal(1, root.GetProperty("formatVersion").GetInt32());
        var components = new List<InventoryEntry>();
        foreach (var component in root.GetProperty("components").EnumerateArray())
        {
            components.Add(new InventoryEntry(
                Text(component, "ecosystem", name),
                Text(component, "name", name),
                Text(component, "version", name),
                StringOrNull(component.GetProperty("expression"))));
        }

        return components;
    }

    private static string Text(JsonElement element, string member, string name)
    {
        var value = element.GetProperty(member).GetString();
        Assert.NotNull(value);
        Assert.True(value.Length > 0, $"{name}.inventory.json: a component has an empty {member}");
        return value;
    }

    private static string? StringOrNull(JsonElement element) => element.ValueKind == JsonValueKind.Null ? null : element.GetString();

    /// <summary>The object's member names, in ordinal order.</summary>
    private static string[] Members(JsonElement element)
    {
        Assert.Equal(JsonValueKind.Object, element.ValueKind);
        return [.. element.EnumerateObject().Select(member => member.Name).Order(StringComparer.Ordinal)];
    }

    /// <summary>One inventory component as this class reads it.</summary>
    private sealed record InventoryEntry(string Ecosystem, string Name, string Version, string? Expression);

    /// <summary>
    /// One case: its name, its verdict, and for a blocked case the offending component's ecosystem (null: any), declared
    /// expression (null: none) and reason, with its name and version where the contract names them; and whether its
    /// OS-toolchain components must be listed under <c>boundary</c>.
    /// </summary>
    private sealed record LicenseCase(string Name, string Verdict, string? Ecosystem, string? Expression, string? Reason)
    {
        public string? Component { get; init; }

        public string? Version { get; init; }

        public bool ListsTheOsToolchain { get; init; }
    }
}
