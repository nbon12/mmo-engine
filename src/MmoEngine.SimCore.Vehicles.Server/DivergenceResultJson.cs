using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MmoEngine.SimCore.Vehicles.Server;

/// <summary>
/// Divergence results as JSON (specs/016-vehicle-physics-selection/contracts/selection-report.md, the <c>divergence[]</c>
/// field; contracts/vehicles-cli.md, <c>vehicles divergence</c>; tasks.md T111, T113): each entry is
/// <c>mode</c>, <c>build</c>, <c>stream</c>, <c>windowSteps</c>, then <c>position</c>, <c>orientation</c> and
/// <c>linearVelocity</c>, each <c>{ max, p99, step, vehicle }</c> (<c>step</c> and <c>vehicle</c> null when <c>max</c> is
/// 0), and <c>verdict</c>, members in that order. <c>report/divergence.json</c> is <c>{ "divergence": [ … ] }</c>, which
/// the selection run reads back and copies into the report's <c>divergence[]</c>. Numbers are written in round-trip
/// form, so reading the file gives the results bit for bit.
/// </summary>
public static class DivergenceResultJson
{
    /// <summary>The file's one member, and the report's.</summary>
    public const string Member = "divergence";

    /// <summary>The file <c>vehicles divergence</c> writes, relative to the work directory, <c>/</c>-separated.</summary>
    public const string WorkFile = "report/divergence.json";

    private static readonly string[] Quantities = ["position", "orientation", "linearVelocity"];

    /// <summary><c>{ "divergence": [ … ] }</c> as UTF-8 text, indented, with a final newline.</summary>
    public static string Write(IReadOnlyList<DivergenceResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            WriteArray(writer, results);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    /// <summary>Writes <c>"divergence": [ … ]</c>, one entry per result in order, as a member of the open object.</summary>
    public static void WriteArray(Utf8JsonWriter writer, IReadOnlyList<DivergenceResult> results)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(results);
        writer.WriteStartArray(Member);
        foreach (var result in results)
        {
            WriteEntry(writer, result);
        }

        writer.WriteEndArray();
    }

    /// <summary>Writes one entry, an object, as the next value.</summary>
    public static void WriteEntry(Utf8JsonWriter writer, DivergenceResult result)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(result);
        writer.WriteStartObject();
        writer.WriteString("mode", result.Mode);
        writer.WriteString("build", result.Build);
        writer.WriteString("stream", result.Stream);
        writer.WriteNumber("windowSteps", result.WindowSteps);
        WriteStatistic(writer, "position", result.Position);
        WriteStatistic(writer, "orientation", result.Orientation);
        WriteStatistic(writer, "linearVelocity", result.LinearVelocity);
        writer.WriteString("verdict", result.Verdict.ToString());
        writer.WriteEndObject();
    }

    /// <summary>The results of a <c>{ "divergence": [ … ] }</c> document, in order.</summary>
    /// <exception cref="InvalidDataException">The text is not JSON, or a member is missing or of the wrong kind; the message names it.</exception>
    public static IReadOnlyList<DivergenceResult> Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty(Member, out var array)
                || array.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException($"$.{Member}: is required, an array");
            }

            var results = new List<DivergenceResult>();
            var index = 0;
            foreach (var entry in array.EnumerateArray())
            {
                results.Add(ReadEntry(entry, string.Create(CultureInfo.InvariantCulture, $"$.{Member}[{index++}]")));
            }

            return results;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"the file is not JSON ({ex.Message})", ex);
        }
    }

    private static DivergenceResult ReadEntry(JsonElement entry, string path)
    {
        if (entry.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"{path}: must be an object");
        }

        var statistics = new DivergenceStatistic[Quantities.Length];
        for (var i = 0; i < Quantities.Length; i++)
        {
            statistics[i] = ReadStatistic(Required(entry, Quantities[i], path, JsonValueKind.Object), $"{path}.{Quantities[i]}");
        }

        var verdictText = Required(entry, "verdict", path, JsonValueKind.String).GetString()!;
        if (!Enum.TryParse<DivergenceVerdict>(verdictText, ignoreCase: false, out var verdict) || !Enum.IsDefined(verdict) || verdictText != verdict.ToString())
        {
            throw new InvalidDataException($"{path}.verdict: {verdictText} is not {DivergenceVerdict.WithinBounds} or {DivergenceVerdict.BeyondBounds}");
        }

        var windowSteps = Required(entry, "windowSteps", path, JsonValueKind.Number);
        return new DivergenceResult(
            Required(entry, "mode", path, JsonValueKind.String).GetString()!,
            Required(entry, "build", path, JsonValueKind.String).GetString()!,
            Required(entry, "stream", path, JsonValueKind.String).GetString()!,
            windowSteps.TryGetInt32(out var steps) && steps > 0 ? steps : throw new InvalidDataException($"{path}.windowSteps: must be a positive whole number"),
            statistics[0],
            statistics[1],
            statistics[2],
            verdict);
    }

    private static DivergenceStatistic ReadStatistic(JsonElement value, string path)
    {
        var max = Required(value, "max", path, JsonValueKind.Number).GetDouble();
        var p99 = Required(value, "p99", path, JsonValueKind.Number).GetDouble();
        return new DivergenceStatistic(max, p99, OptionalUInt(value, "step", path), OptionalUInt(value, "vehicle", path));
    }

    private static uint? OptionalUInt(JsonElement value, string name, string path)
    {
        if (!value.TryGetProperty(name, out var member))
        {
            throw new InvalidDataException($"{path}.{name}: is required");
        }

        return member.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.Number when member.TryGetUInt32(out var number) => number,
            _ => throw new InvalidDataException($"{path}.{name}: must be null or a whole number from 0 to {uint.MaxValue}"),
        };
    }

    private static JsonElement Required(JsonElement value, string name, string path, JsonValueKind kind) =>
        value.TryGetProperty(name, out var member) && member.ValueKind == kind
            ? member
            : throw new InvalidDataException($"{path}.{name}: is required, a {kind.ToString().ToLowerInvariant()}");

    private static void WriteStatistic(Utf8JsonWriter writer, string name, DivergenceStatistic statistic)
    {
        writer.WriteStartObject(name);
        writer.WriteNumber("max", statistic.Max);
        writer.WriteNumber("p99", statistic.P99);
        WriteOptional(writer, "step", statistic.Step);
        WriteOptional(writer, "vehicle", statistic.Vehicle);
        writer.WriteEndObject();
    }

    private static void WriteOptional(Utf8JsonWriter writer, string name, uint? value)
    {
        if (value is { } number)
        {
            writer.WriteNumber(name, number);
        }
        else
        {
            writer.WriteNull(name);
        }
    }
}
