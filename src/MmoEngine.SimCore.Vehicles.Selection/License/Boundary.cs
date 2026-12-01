using System.Collections.Immutable;
using System.Text.Json;

namespace MmoEngine.SimCore.Vehicles.Selection.License;

/// <summary>
/// One package of the boundary (contracts/license-scan.md#boundary): what the core-only builds already load and ship,
/// by source package (<c>glibc</c>, <c>gcc-N</c>, the .NET runtime packs), with its expression, the evidence that the
/// core-only builds carry it, the components it covers by ecosystem and name, and the shared libraries of it that the
/// core-only server process maps.
/// </summary>
public sealed record BoundaryPackage(
    string Package,
    string Expression,
    string Evidence,
    ImmutableArray<BoundaryMatch> Components,
    ImmutableArray<string> ServerLibraries);

/// <summary>
/// A component name pattern of a boundary package, in one ecosystem: the name exactly, where each <c>*</c> stands for
/// any run of characters (so <c>libgcc-*-dev</c> covers each GCC version's <c>libgcc-N-dev</c>, the keying research R18
/// asks for).
/// </summary>
public sealed record BoundaryMatch(string Ecosystem, string Name)
{
    /// <summary>Whether <paramref name="component"/> is in this ecosystem and its name fits the pattern, ordinally.</summary>
    public bool Covers(InventoryComponent component)
    {
        ArgumentNullException.ThrowIfNull(component);
        return string.Equals(component.Ecosystem, Ecosystem, StringComparison.Ordinal) && Fits(component.Name, Name);
    }

    private static bool Fits(string name, string pattern)
    {
        var parts = pattern.Split('*');
        if (parts.Length == 1)
        {
            return string.Equals(name, pattern, StringComparison.Ordinal);
        }

        if (!name.StartsWith(parts[0], StringComparison.Ordinal) || !name.EndsWith(parts[^1], StringComparison.Ordinal)
            || name.Length < parts[0].Length + parts[^1].Length)
        {
            return false;
        }

        var at = parts[0].Length;
        var end = name.Length - parts[^1].Length;
        for (var i = 1; i < parts.Length - 1; i++)
        {
            var found = name.IndexOf(parts[i], at, end - at, StringComparison.Ordinal);
            if (found < 0)
            {
                return false;
            }

            at = found + parts[i].Length;
        }

        return true;
    }
}

/// <summary>
/// The license scan's boundary, <c>simcore/vehicles/license/boundary.json</c> (contracts/license-scan.md#boundary;
/// research R18): the components the core-only builds already have, which the classifier lists under <c>boundary</c>
/// and never blocks. A component is in the boundary when a package's <see cref="BoundaryPackage.Components"/> covers
/// it; the first such package in the file's order gives its evidence.
/// </summary>
/// <remarks>
/// The file is <c>{ "formatVersion": 1, "packages": [ { "package", "expression", "evidence", "components": [ {
/// "ecosystem", "name" } ], "serverLibraries": [ soname ] } ] }</c>: every string non-empty, every package covering at
/// least one component, each ecosystem one of <see cref="Inventory.Ecosystems"/>.
/// </remarks>
public sealed class Boundary
{
    /// <summary>The boundary file's format version.</summary>
    public const int FormatVersion = 1;

    private static readonly string[] Members = ["formatVersion", "packages"];

    private static readonly string[] PackageMembers = ["components", "evidence", "expression", "package", "serverLibraries"];

    private static readonly string[] MatchMembers = ["ecosystem", "name"];

    private Boundary(ImmutableArray<BoundaryPackage> packages) => Packages = packages;

    /// <summary>A boundary that holds nothing: every component is classified on its own expression.</summary>
    public static Boundary Empty { get; } = new([]);

    /// <summary>The packages, in the file's order.</summary>
    public ImmutableArray<BoundaryPackage> Packages { get; }

    /// <summary>
    /// The boundary's server set by soname (<c>libc.so.6</c>, <c>libm.so.6</c>, <c>ld-linux-x86-64.so.2</c>,
    /// <c>libgcc_s.so.1</c>, <c>libstdc++.so.6</c>, …): every shared library the file says the core-only server process
    /// maps, in the file's order, each once.
    /// </summary>
    public IEnumerable<string> ServerLibraries => Packages.SelectMany(package => package.ServerLibraries).Distinct(StringComparer.Ordinal);

    /// <summary>Reads a boundary file's text.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="json"/> is null.</exception>
    /// <exception cref="InvalidDataException">The text is not a boundary file; the message names the member.</exception>
    public static Boundary Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            Inventory.ExpectMembers(root, Members, "the boundary");
            var version = root.GetProperty("formatVersion");
            if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number != FormatVersion)
            {
                throw new InvalidDataException($"formatVersion: {version.GetRawText()}; this reader supports version {FormatVersion}");
            }

            var packages = ImmutableArray.CreateBuilder<BoundaryPackage>();
            var index = 0;
            foreach (var element in Array(root, "packages", "packages"))
            {
                var path = $"packages[{index}]";
                Inventory.ExpectMembers(element, PackageMembers, path);
                var matches = ImmutableArray.CreateBuilder<BoundaryMatch>();
                var m = 0;
                foreach (var match in Array(element, "components", path + ".components"))
                {
                    var matchPath = $"{path}.components[{m}]";
                    Inventory.ExpectMembers(match, MatchMembers, matchPath);
                    var ecosystem = Inventory.RequiredString(match, "ecosystem", matchPath + ".ecosystem");
                    if (!Inventory.Ecosystems.Contains(ecosystem, StringComparer.Ordinal))
                    {
                        throw new InvalidDataException($"{matchPath}.ecosystem: \"{ecosystem}\" is not one of {string.Join(", ", Inventory.Ecosystems)}");
                    }

                    matches.Add(new BoundaryMatch(ecosystem, Inventory.RequiredString(match, "name", matchPath + ".name")));
                    m++;
                }

                if (matches.Count == 0)
                {
                    throw new InvalidDataException($"{path}.components: the package covers no component");
                }

                var libraries = ImmutableArray.CreateBuilder<string>();
                var l = 0;
                foreach (var library in Array(element, "serverLibraries", path + ".serverLibraries"))
                {
                    if (library.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(library.GetString()))
                    {
                        throw new InvalidDataException($"{path}.serverLibraries[{l}]: not a non-empty string");
                    }

                    libraries.Add(library.GetString()!);
                    l++;
                }

                packages.Add(new BoundaryPackage(
                    Inventory.RequiredString(element, "package", path + ".package"),
                    Inventory.RequiredString(element, "expression", path + ".expression"),
                    Inventory.RequiredString(element, "evidence", path + ".evidence"),
                    matches.ToImmutable(),
                    libraries.ToImmutable()));
                index++;
            }

            return new Boundary(packages.ToImmutable());
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"the text is not JSON: {ex.Message}", ex);
        }
    }

    /// <summary>The first package that covers <paramref name="component"/>, or null when it is outside the boundary.</summary>
    public BoundaryPackage? PackageOf(InventoryComponent component)
    {
        ArgumentNullException.ThrowIfNull(component);
        foreach (var package in Packages)
        {
            if (package.Components.Any(match => match.Covers(component)))
            {
                return package;
            }
        }

        return null;
    }

    private static JsonElement.ArrayEnumerator Array(JsonElement element, string member, string path)
    {
        var value = element.GetProperty(member);
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"{path}: not an array");
        }

        return value.EnumerateArray();
    }
}
