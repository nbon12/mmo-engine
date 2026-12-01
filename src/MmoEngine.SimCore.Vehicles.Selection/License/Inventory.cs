using System.Collections.Immutable;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace MmoEngine.SimCore.Vehicles.Selection.License;

/// <summary>
/// One component a collector found (specs/016-vehicle-physics-selection/contracts/license-scan.md#inventory): its
/// ecosystem, name, version, declared SPDX expression (null when none is declared), the basis the expression was read
/// from, and its origin, a path relative to a named root (<c>&lt;repo&gt;</c>, <c>&lt;nuget&gt;</c>, <c>&lt;inputs&gt;</c>, …).
/// </summary>
public sealed record InventoryComponent(string Ecosystem, string Name, string Version, string? Expression, string Basis, string Origin);

/// <summary>
/// A collector's output and the classifier's input (contracts/license-scan.md#inventory; research R18): the candidate,
/// the target (<c>server</c> or <c>browser</c>) and the components. <see cref="ToJson"/> is the canonical text: UTF-8,
/// LF, two-space indentation, keys in ordinal order, components sorted by (ecosystem, name, version, origin), a final
/// line feed, no timestamps and no absolute paths.
/// </summary>
public sealed class Inventory
{
    /// <summary>The inventory format's version.</summary>
    public const int FormatVersion = 1;

    /// <summary>The two scan targets.</summary>
    public static ImmutableArray<string> Targets { get; } = ["server", "browser"];

    /// <summary>The ecosystems a component may belong to.</summary>
    public static ImmutableArray<string> Ecosystems { get; } = ["nuget", "runtime-pack", "cargo", "rust-sysroot", "source", "emscripten", "os-toolchain"];

    /// <summary>The bases an expression may be read from.</summary>
    public static ImmutableArray<string> Bases { get; } = ["nuspec-expression", "nuspec-override", "cargo-license", "spdx-header", "notice", "owner-default", "package-copyright"];

    /// <summary>
    /// The named roots an origin is relative to: <c>&lt;inputs&gt;</c> is the scanned build's outputs folder (the scan's
    /// <c>--inputs</c>), wherever it lies, so a build written outside the repository has an inventory too.
    /// </summary>
    public static ImmutableArray<string> Roots { get; } = ["<repo>", "<nuget>", "<inputs>", "<cargo>", "<sysroot>", "<jolt>", "<emsdk>", "<os>"];

    /// <summary>The canonical writer's options: indented by two spaces, LF, and no escaping of <c>&lt;</c>, <c>&gt;</c> or <c>+</c>.</summary>
    internal static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly string[] Members = ["candidate", "components", "formatVersion", "target"];

    private static readonly string[] ComponentMembers = ["basis", "ecosystem", "expression", "name", "origin", "version"];

    /// <summary>An inventory of <paramref name="components"/>, which it keeps in canonical order.</summary>
    /// <exception cref="ArgumentException">A value is outside the contract's sets, empty, or an origin is not relative to a named root.</exception>
    public Inventory(string candidate, string target, IEnumerable<InventoryComponent> components)
    {
        ArgumentException.ThrowIfNullOrEmpty(candidate);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(components);
        if (!Targets.Contains(target, StringComparer.Ordinal))
        {
            throw new ArgumentException($"The target \"{target}\" is not one of {string.Join(", ", Targets)}.", nameof(target));
        }

        var list = components.ToList();
        for (var i = 0; i < list.Count; i++)
        {
            if (Problem(list[i]) is { } problem)
            {
                throw new ArgumentException($"components[{i}]: {problem}", nameof(components));
            }
        }

        Candidate = candidate;
        Target = target;
        Components = list.Order(ComponentOrder.Instance).ToImmutableArray();
    }

    /// <summary>The candidate the inventory is of.</summary>
    public string Candidate { get; }

    /// <summary>The target, <c>server</c> or <c>browser</c>.</summary>
    public string Target { get; }

    /// <summary>The components, sorted by (ecosystem, name, version, origin), each ordinally.</summary>
    public IReadOnlyList<InventoryComponent> Components { get; }

    /// <summary>
    /// Reads an inventory's text: an object of exactly <c>formatVersion</c> (1), <c>candidate</c>, <c>target</c> and
    /// <c>components</c>, each component of exactly the contract's six members, in any order and layout.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="json"/> is null.</exception>
    /// <exception cref="InvalidDataException">The text is not an inventory; the message names the member.</exception>
    public static Inventory Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            ExpectMembers(root, Members, "the inventory");
            var version = root.GetProperty("formatVersion");
            if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number != FormatVersion)
            {
                throw new InvalidDataException($"formatVersion: {version.GetRawText()}; this reader supports version {FormatVersion}");
            }

            var candidate = RequiredString(root, "candidate", "candidate");
            var target = RequiredString(root, "target", "target");
            if (!Targets.Contains(target, StringComparer.Ordinal))
            {
                throw new InvalidDataException($"target: \"{target}\" is not one of {string.Join(", ", Targets)}");
            }

            var componentsElement = root.GetProperty("components");
            if (componentsElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("components: not an array");
            }

            var components = new List<InventoryComponent>();
            var index = 0;
            foreach (var element in componentsElement.EnumerateArray())
            {
                var path = $"components[{index}]";
                ExpectMembers(element, ComponentMembers, path);
                var expression = element.GetProperty("expression");
                var component = new InventoryComponent(
                    RequiredString(element, "ecosystem", path + ".ecosystem"),
                    RequiredString(element, "name", path + ".name"),
                    RequiredString(element, "version", path + ".version"),
                    expression.ValueKind switch
                    {
                        JsonValueKind.Null => null,
                        JsonValueKind.String => expression.GetString(),
                        _ => throw new InvalidDataException($"{path}.expression: neither a string nor null"),
                    },
                    RequiredString(element, "basis", path + ".basis"),
                    RequiredString(element, "origin", path + ".origin"));
                if (Problem(component) is { } problem)
                {
                    throw new InvalidDataException($"{path}: {problem}");
                }

                components.Add(component);
                index++;
            }

            return new Inventory(candidate, target, components);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"the text is not JSON: {ex.Message}", ex);
        }
    }

    /// <summary>The canonical text (contracts/license-scan.md#inventory), ending with a line feed.</summary>
    public string ToJson()
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("candidate", Candidate);
            writer.WriteStartArray("components");
            foreach (var component in Components)
            {
                writer.WriteStartObject();
                writer.WriteString("basis", component.Basis);
                writer.WriteString("ecosystem", component.Ecosystem);
                writer.WriteString("expression", component.Expression);
                writer.WriteString("name", component.Name);
                writer.WriteString("origin", component.Origin);
                writer.WriteString("version", component.Version);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteNumber("formatVersion", FormatVersion);
            writer.WriteString("target", Target);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    /// <summary>
    /// <paramref name="path"/> written from the first of <paramref name="roots"/> it lies under, as
    /// <c>&lt;name&gt;/&lt;relative path with / separators&gt;</c>, or null when it lies under none.
    /// </summary>
    internal static string? Relative(string path, params (string Name, string Directory)[] roots)
    {
        var full = Path.GetFullPath(path);
        foreach (var (name, directory) in roots)
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            var relative = Path.GetRelativePath(root, full);
            if (relative != "." && !relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative))
            {
                return string.Concat(name, "/", relative.Replace(Path.DirectorySeparatorChar, '/'));
            }
        }

        return null;
    }

    /// <summary>Why <paramref name="component"/> breaks the contract's field rules, or null.</summary>
    private static string? Problem(InventoryComponent component)
    {
        if (!Ecosystems.Contains(component.Ecosystem, StringComparer.Ordinal))
        {
            return $"ecosystem \"{component.Ecosystem}\" is not one of {string.Join(", ", Ecosystems)}";
        }

        if (!Bases.Contains(component.Basis, StringComparer.Ordinal))
        {
            return $"basis \"{component.Basis}\" is not one of {string.Join(", ", Bases)}";
        }

        if (string.IsNullOrEmpty(component.Name) || string.IsNullOrEmpty(component.Version))
        {
            return "name and version must be non-empty";
        }

        var origin = component.Origin;
        if (string.IsNullOrEmpty(origin)
            || !Roots.Any(root => origin == root || origin.StartsWith(root + "/", StringComparison.Ordinal))
            || origin.Contains('\\', StringComparison.Ordinal)
            || origin.Split('/').Skip(1).Any(part => part is "" or "." or ".."))
        {
            return $"origin \"{origin}\" is not a path relative to one of {string.Join(", ", Roots)}";
        }

        return null;
    }

    /// <summary>Holds <paramref name="element"/> to an object of exactly <paramref name="members"/>.</summary>
    internal static void ExpectMembers(JsonElement element, string[] members, string what)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"{what}: not an object");
        }

        var names = element.EnumerateObject().Select(property => property.Name).ToArray();
        foreach (var member in members)
        {
            if (!names.Contains(member, StringComparer.Ordinal))
            {
                throw new InvalidDataException($"{what}: {member} is missing");
            }
        }

        foreach (var name in names)
        {
            if (!members.Contains(name, StringComparer.Ordinal))
            {
                throw new InvalidDataException($"{what}: {name} is not a member of it");
            }
        }

        if (names.Length != names.Distinct(StringComparer.Ordinal).Count())
        {
            throw new InvalidDataException($"{what}: a member is given twice");
        }
    }

    /// <summary><paramref name="element"/>'s <paramref name="member"/>, a non-empty string.</summary>
    internal static string RequiredString(JsonElement element, string member, string path)
    {
        var value = element.GetProperty(member);
        if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new InvalidDataException($"{path}: not a non-empty string");
        }

        return value.GetString()!;
    }

    /// <summary>(ecosystem, name, version, origin), each compared ordinally, in that order.</summary>
    private sealed class ComponentOrder : IComparer<InventoryComponent>
    {
        public static ComponentOrder Instance { get; } = new();

        public int Compare(InventoryComponent? x, InventoryComponent? y)
        {
            ArgumentNullException.ThrowIfNull(x);
            ArgumentNullException.ThrowIfNull(y);
            var order = string.CompareOrdinal(x.Ecosystem, y.Ecosystem);
            order = order != 0 ? order : string.CompareOrdinal(x.Name, y.Name);
            order = order != 0 ? order : string.CompareOrdinal(x.Version, y.Version);
            return order != 0 ? order : string.CompareOrdinal(x.Origin, y.Origin);
        }
    }
}
