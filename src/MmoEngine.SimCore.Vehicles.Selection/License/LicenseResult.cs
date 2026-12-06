using System.Collections.Immutable;
using System.Text;
using System.Text.Json;

namespace MmoEngine.SimCore.Vehicles.Selection.License;

/// <summary>A target's license verdict (contracts/license-scan.md#output).</summary>
public enum LicenseVerdict
{
    /// <summary>No component outside the boundary fails.</summary>
    Pass,

    /// <summary>At least one component outside the boundary fails; the candidate is LicenseBlocked in every mode.</summary>
    Blocked,
}

/// <summary>A component the classifier blocks: its name, version, declared expression (null when none) and failure.</summary>
public sealed record BlockedComponent(string Component, string Version, string? Expression, LicenseFailure Reason);

/// <summary>A boundary component the target's builds use: its name, its expression and the boundary's evidence.</summary>
public sealed record BoundaryComponent(string Component, string Expression, string Evidence);

/// <summary>
/// The report's <c>license</c> member for one candidate and target (contracts/license-scan.md#output;
/// contracts/selection-report.md, <c>license</c>): the verdict, the blocked components, every boundary component listed
/// with its evidence (never only counted, research R18), and the count of every component of the inventory, the
/// boundary's included. <see cref="ToJson"/> is the member as canonical JSON: keys in ordinal order, two-space
/// indentation, LF and a final line feed.
/// </summary>
public sealed class LicenseResult
{
    /// <summary>A result of these parts, its lists as given.</summary>
    public LicenseResult(LicenseVerdict verdict, IEnumerable<BlockedComponent> blocked, IEnumerable<BoundaryComponent> boundary, int componentCount)
    {
        ArgumentNullException.ThrowIfNull(blocked);
        ArgumentNullException.ThrowIfNull(boundary);
        ArgumentOutOfRangeException.ThrowIfNegative(componentCount);
        Verdict = verdict;
        Blocked = blocked.ToImmutableArray();
        Boundary = boundary.ToImmutableArray();
        ComponentCount = componentCount;
    }

    /// <summary><see cref="LicenseVerdict.Blocked"/> exactly when <see cref="Blocked"/> is not empty.</summary>
    public LicenseVerdict Verdict { get; }

    /// <summary>The blocked components, sorted by (component, version, expression, reason).</summary>
    public IReadOnlyList<BlockedComponent> Blocked { get; }

    /// <summary>The boundary components, sorted by (component, expression, evidence), each once.</summary>
    public IReadOnlyList<BoundaryComponent> Boundary { get; }

    /// <summary>Every component of the inventory, the boundary's included.</summary>
    public int ComponentCount { get; }

    /// <summary>
    /// Reads a result in the shape <see cref="ToJson"/> writes (contracts/license-scan.md#output): exactly
    /// <c>blocked[]</c> (<c>{component, expression, reason, version}</c>, the expression a string or null and the reason a
    /// <see cref="LicenseFailure"/> name), <c>boundary[]</c> (<c>{component, evidence, expression}</c>),
    /// <c>componentCount</c> and <c>verdict</c>, which is <c>Blocked</c> exactly when <c>blocked[]</c> is not empty; the
    /// lists are kept in their order, so writing the result again gives the same members and values. The fit check's input
    /// carries criterion (c)'s scan of each target this way (tasks.md T119).
    /// </summary>
    /// <exception cref="InvalidDataException">The element is not such a result; the message names the member at fault.</exception>
    public static LicenseResult FromJson(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("must be a license result object");
        }

        string[] members = ["blocked", "boundary", "componentCount", "verdict"];
        foreach (var property in element.EnumerateObject())
        {
            if (System.Array.IndexOf(members, property.Name) < 0)
            {
                throw new InvalidDataException($"{property.Name}: is not a member of a license result");
            }
        }

        var blocked = new List<BlockedComponent>();
        var index = 0;
        foreach (var item in Items(element, "blocked"))
        {
            var at = $"blocked[{index++}]";
            Only(item, at, "component", "expression", "reason", "version");
            var reasonText = Text(item, "reason", at);
            var names = System.Enum.GetNames<LicenseFailure>();
            if (System.Array.IndexOf(names, reasonText) < 0)
            {
                throw new InvalidDataException($"{at}.reason: \"{reasonText}\" is not one of {string.Join(", ", names)}");
            }

            var reason = System.Enum.Parse<LicenseFailure>(reasonText);

            var expression = item.GetProperty("expression");
            if (expression.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            {
                throw new InvalidDataException($"{at}.expression: must be a string or null");
            }

            blocked.Add(new BlockedComponent(Text(item, "component", at), Text(item, "version", at), expression.GetString(), reason));
        }

        var boundary = new List<BoundaryComponent>();
        index = 0;
        foreach (var item in Items(element, "boundary"))
        {
            var at = $"boundary[{index++}]";
            Only(item, at, "component", "evidence", "expression");
            boundary.Add(new BoundaryComponent(Text(item, "component", at), Text(item, "expression", at), Text(item, "evidence", at)));
        }

        if (!element.TryGetProperty("componentCount", out var count) || count.ValueKind != JsonValueKind.Number
            || !count.TryGetInt32(out var componentCount) || componentCount < 0)
        {
            throw new InvalidDataException("componentCount: must be an integer of at least 0");
        }

        var verdictText = Text(element, "verdict", string.Empty);
        var verdict = verdictText switch
        {
            nameof(LicenseVerdict.Pass) => LicenseVerdict.Pass,
            nameof(LicenseVerdict.Blocked) => LicenseVerdict.Blocked,
            _ => throw new InvalidDataException($"verdict: \"{verdictText}\" is not Pass or Blocked"),
        };
        if ((verdict == LicenseVerdict.Blocked) != (blocked.Count > 0))
        {
            throw new InvalidDataException($"verdict: is {verdictText} with {blocked.Count} blocked components; it is Blocked exactly when one is blocked");
        }

        return new LicenseResult(verdict, blocked, boundary, componentCount);

        static JsonElement.ArrayEnumerator Items(JsonElement parent, string name) =>
            parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array
                ? value.EnumerateArray()
                : throw new InvalidDataException($"{name}: must be an array");

        static void Only(JsonElement item, string at, params string[] names)
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"{at}: must be an object");
            }

            foreach (var name in names)
            {
                if (!item.TryGetProperty(name, out _))
                {
                    throw new InvalidDataException($"{at}: missing {name}");
                }
            }

            foreach (var property in item.EnumerateObject())
            {
                if (System.Array.IndexOf(names, property.Name) < 0)
                {
                    throw new InvalidDataException($"{at}.{property.Name}: is not a member");
                }
            }
        }

        static string Text(JsonElement parent, string name, string at) =>
            parent.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text
                ? text
                : throw new InvalidDataException($"{(at.Length == 0 ? name : at + "." + name)}: must be a non-empty string");
    }

    /// <summary>The member as canonical JSON text, ending with a line feed.</summary>
    public string ToJson()
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, Inventory.WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("blocked");
            foreach (var entry in Blocked)
            {
                writer.WriteStartObject();
                writer.WriteString("component", entry.Component);
                writer.WriteString("expression", entry.Expression);
                writer.WriteString("reason", entry.Reason.ToString());
                writer.WriteString("version", entry.Version);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("boundary");
            foreach (var entry in Boundary)
            {
                writer.WriteStartObject();
                writer.WriteString("component", entry.Component);
                writer.WriteString("evidence", entry.Evidence);
                writer.WriteString("expression", entry.Expression);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteNumber("componentCount", ComponentCount);
            writer.WriteString("verdict", Verdict.ToString());
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }
}
