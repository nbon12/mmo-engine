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
