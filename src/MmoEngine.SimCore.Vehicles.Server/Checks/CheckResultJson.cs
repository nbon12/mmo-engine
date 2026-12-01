using System.Globalization;
using System.Text;
using System.Text.Json;

namespace MmoEngine.SimCore.Vehicles.Server.Checks;

/// <summary>
/// The check results as JSON, the file <c>simcore vehicles checks --json &lt;file&gt;</c> writes and the selection run's
/// server-checks phase reads from its child process (specs/016-vehicle-physics-selection/contracts/vehicles-cli.md,
/// <c>vehicles checks</c>; tasks.md T078): <c>{ "checks": [ … ] }</c>, one entry per result in order, each the
/// selection report's <c>checks[]</c> entry (<c>scenario</c>, <c>stream</c>, <c>verdict</c>, <c>measured</c>,
/// <c>bounds</c>) with its failing clause as <c>failure</c> (null on a pass): <c>reason</c>, <c>condition</c>,
/// <c>measured</c>, <c>bound</c>, <c>step</c>, <c>stream</c>, <c>restartStep</c>, <c>fault</c>, <c>seed</c> and
/// <c>function</c>, each null where the failure has none, <c>reason</c>, why a <c>NotRun</c> check did not run (null
/// otherwise), and <c>misses</c>, the coverage check's misses as <c>{seed, condition}</c> in order (empty for every
/// other check, the selection report's <c>coverage.misses[]</c>). A value that is not finite is written as the string <c>NaN</c>, <c>Infinity</c> or <c>-Infinity</c>;
/// every other number in round-trip form, so reading the file gives the results bit for bit.
/// </summary>
public static class CheckResultJson
{
    /// <summary>The results as the file's UTF-8 text, with a final newline.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="results"/> is null.</exception>
    public static string Write(IReadOnlyList<CheckResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteStartArray("checks");
            foreach (var result in results)
            {
                writer.WriteStartObject();
                writer.WriteString("scenario", result.Scenario);
                writer.WriteString("stream", result.Stream);
                writer.WriteString("verdict", result.Verdict.ToString());
                WriteValues(writer, "measured", result.Measured);
                WriteValues(writer, "bounds", result.Bounds);
                if (result.Failure is { } failure)
                {
                    writer.WriteStartObject("failure");
                    writer.WriteString("reason", failure.Reason);
                    writer.WriteString("condition", failure.Condition);
                    WriteNumber(writer, "measured", failure.Measured);
                    WriteNumber(writer, "bound", failure.Bound);
                    WriteOptional(writer, "step", failure.Step);
                    writer.WriteString("stream", failure.Stream);
                    WriteOptional(writer, "restartStep", failure.RestartStep);
                    writer.WriteString("fault", failure.Fault);
                    if (failure.Seed is { } seed)
                    {
                        writer.WriteNumber("seed", seed);
                    }
                    else
                    {
                        writer.WriteNull("seed");
                    }

                    writer.WriteString("function", failure.Function);
                    writer.WriteEndObject();
                }
                else
                {
                    writer.WriteNull("failure");
                }

                writer.WriteString("reason", result.NotRunReason);
                writer.WriteStartArray("misses");
                foreach (var miss in result.Misses)
                {
                    writer.WriteStartObject();
                    writer.WriteNumber("seed", miss.Seed);
                    writer.WriteString("condition", miss.Condition);
                    writer.WriteEndObject();
                }

                writer.WriteEndArray();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    /// <summary>The results <paramref name="json"/> holds, in its order.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="json"/> is null.</exception>
    /// <exception cref="InvalidDataException">The text is not the file's shape; the message names the member.</exception>
    public static IReadOnlyList<CheckResult> Read(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using var document = JsonDocument.Parse(json);
            var checks = document.RootElement.GetProperty("checks");
            var results = new List<CheckResult>(checks.GetArrayLength());
            foreach (var entry in checks.EnumerateArray())
            {
                results.Add(new CheckResult
                {
                    Scenario = entry.GetProperty("scenario").GetString() ?? throw Missing("scenario"),
                    Stream = entry.GetProperty("stream").GetString(),
                    Verdict = Enum.Parse<CheckVerdict>(entry.GetProperty("verdict").GetString() ?? throw Missing("verdict"), ignoreCase: false),
                    Measured = ReadValues(entry.GetProperty("measured")),
                    Bounds = ReadValues(entry.GetProperty("bounds")),
                    Failure = entry.GetProperty("failure") is { ValueKind: JsonValueKind.Object } failure ? ReadFailure(failure) : null,
                    NotRunReason = entry.GetProperty("reason").GetString(),
                    Misses = [.. entry.GetProperty("misses").EnumerateArray().Select(ReadMiss)],
                });
            }

            return results;
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw new InvalidDataException($"the check results are not readable: {ex.Message}", ex);
        }
    }

    private static CoverageMiss ReadMiss(JsonElement miss) => new(
        miss.GetProperty("seed").GetInt32(),
        miss.GetProperty("condition").GetString() ?? throw Missing("misses[].condition"));

    private static CheckFailure ReadFailure(JsonElement failure) => new()
    {
        Reason = failure.GetProperty("reason").GetString() ?? throw Missing("failure.reason"),
        Condition = failure.GetProperty("condition").GetString(),
        Measured = ReadNumber(failure.GetProperty("measured")),
        Bound = ReadNumber(failure.GetProperty("bound")),
        Step = failure.GetProperty("step") is { ValueKind: JsonValueKind.Number } step ? step.GetUInt32() : null,
        Stream = failure.GetProperty("stream").GetString(),
        RestartStep = failure.GetProperty("restartStep") is { ValueKind: JsonValueKind.Number } restart ? restart.GetUInt32() : null,
        Fault = failure.GetProperty("fault").GetString(),
        Seed = failure.GetProperty("seed") is { ValueKind: JsonValueKind.Number } seed ? seed.GetInt32() : null,
        Function = failure.GetProperty("function").GetString(),
    };

    private static void WriteValues(Utf8JsonWriter writer, string name, IReadOnlyDictionary<string, double> values)
    {
        writer.WriteStartObject(name);
        foreach (var pair in values)
        {
            WriteNumber(writer, pair.Key, pair.Value);
        }

        writer.WriteEndObject();
    }

    private static CheckValues ReadValues(JsonElement values) =>
        CheckValues.Of([.. values.EnumerateObject().Select(property => (property.Name, ReadNumber(property.Value)))]);

    private static void WriteNumber(Utf8JsonWriter writer, string name, double value)
    {
        if (double.IsFinite(value))
        {
            writer.WriteNumber(name, value);
        }
        else
        {
            writer.WriteString(name, value.ToString(CultureInfo.InvariantCulture));
        }
    }

    private static double ReadNumber(JsonElement value) => value.ValueKind == JsonValueKind.String
        ? double.Parse(value.GetString()!, NumberStyles.Float, CultureInfo.InvariantCulture)
        : value.GetDouble();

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

    private static InvalidDataException Missing(string member) => new($"{member} is missing");
}
