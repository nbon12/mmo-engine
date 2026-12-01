using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace MmoEngine.SimCore.Vehicles.Selection.Decision;

/// <summary>
/// Writes a <see cref="DecisionRecord"/> as canonical JSON (specs/016-vehicle-physics-selection/contracts/decision-record.md#record):
/// the members in the contract's order (<c>formatVersion</c>, <c>decision</c>, <c>gate</c>, <c>rule</c>, <c>outcomes</c>,
/// <c>conditional</c>, <c>conditionalOn</c>, <c>reasoning</c>, <c>candidates</c>, <c>decidingNumbers</c>, <c>provenance</c>,
/// <c>fingerprint</c>, <c>evidence</c>, <c>provisional</c>, <c>gate9</c>, <c>amendmentCandidates</c>), arrays in the
/// orders the contract states, every number the report gave written as the report wrote it, UTF-8, LF, two-space
/// indentation, strings with only the escapes JSON requires, a final line feed, and no clock time, so the same report
/// gives the same bytes.
/// </summary>
public static class DecisionRecordWriter
{
    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The record's text.</summary>
    /// <exception cref="ArgumentNullException">The record is null.</exception>
    public static string Write(DecisionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("formatVersion", DecisionRecord.FormatVersion);
            writer.WriteString("decision", DecisionRecord.DecisionName);
            writer.WriteNumber("gate", DecisionRecord.Gate);
            writer.WriteString("rule", DecisionRecord.Rule);
            WriteOutcomes(writer, record);
            writer.WriteBoolean("conditional", record.Conditional);
            writer.WriteString("conditionalOn", record.Conditional ? DecisionRecord.ConditionalOn : null);
            WriteReasoning(writer, record);
            WriteCandidates(writer, record);
            WriteDecidingNumbers(writer, record);
            WriteProvenance(writer, record.Provenance);
            writer.WritePropertyName("fingerprint");
            record.Fingerprint.WriteTo(writer);
            WriteEvidence(writer, record.Evidence);
            WriteProvisional(writer, record);
            writer.WriteStartObject("gate9");
            writer.WriteBoolean("vehicleExitCriterionMet", record.Gate9.VehicleExitCriterionMet);
            writer.WriteString("statement", record.Gate9.Statement);
            writer.WriteEndObject();
            WriteAmendmentCandidates(writer, record);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    private static void WriteOutcomes(Utf8JsonWriter writer, DecisionRecord record)
    {
        writer.WriteStartArray("outcomes");
        foreach (var mode in record.Modes)
        {
            writer.WriteStartObject();
            writer.WriteString("mode", mode.Mode);
            writer.WriteString("outcome", mode.Outcome.ToString());
            writer.WriteString("winner", mode.Winner);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteReasoning(Utf8JsonWriter writer, DecisionRecord record)
    {
        writer.WriteStartArray("reasoning");
        foreach (var mode in record.Modes)
        {
            writer.WriteStartObject();
            writer.WriteString("mode", mode.Mode);
            writer.WriteString("branch", BranchName(mode.Branch));
            WriteNames(writer, "qualified", mode.Qualified);
            WriteValue(writer, "lowestCost", mode.LowestCost, "meanMicros");
            WriteNames(writer, "costTied", mode.CostTied);
            WriteValue(writer, "lowestBrotli", mode.LowestBrotli, "brotliBytes");
            WriteNames(writer, "brotliTied", mode.BrotliTied);
            writer.WriteString("tieBreak", mode.TieBreak);
            WriteNames(writer, "steps", mode.Steps);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteCandidates(Utf8JsonWriter writer, DecisionRecord record)
    {
        writer.WriteStartArray("candidates");
        foreach (var candidate in record.Candidates)
        {
            writer.WriteStartObject();
            writer.WriteString("candidate", candidate.Candidate);
            writer.WriteStartArray("statuses");
            foreach (var status in candidate.Statuses)
            {
                writer.WriteStartObject();
                writer.WriteString("mode", status.Mode);
                writer.WriteString("status", status.Status);
                writer.WritePropertyName("reasons");
                status.Reasons.WriteTo(writer);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteDecidingNumbers(Utf8JsonWriter writer, DecisionRecord record)
    {
        writer.WriteStartArray("decidingNumbers");
        foreach (var number in record.DecidingNumbers)
        {
            writer.WriteStartObject();
            writer.WriteString("mode", number.Mode);
            writer.WriteString("candidate", number.Candidate);
            WriteRawNumber(writer, "meanMicros", number.MeanMicros);
            WriteRawNumber(writer, "brotliBytes", number.BrotliBytes);
            if (number.Divergence is { } divergence)
            {
                writer.WriteStartObject("divergence");
                WriteRawNumber(writer, "position", divergence.Position);
                WriteRawNumber(writer, "orientation", divergence.Orientation);
                WriteRawNumber(writer, "linearVelocity", divergence.LinearVelocity);
                writer.WriteEndObject();
            }
            else
            {
                writer.WriteNull("divergence");
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteProvenance(Utf8JsonWriter writer, DecisionProvenance provenance)
    {
        writer.WriteStartObject("provenance");
        writer.WriteString("runnerClass", provenance.RunnerClass);
        writer.WriteString("commit", provenance.Commit);
        writer.WriteString("ciRun", provenance.CiRun);
        writer.WriteStartArray("engines");
        foreach (var identity in provenance.Engines)
        {
            identity.WriteTo(writer);
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    /// <summary>
    /// <c>evidence</c>: each winner's server reset equivalence; each candidate's <c>parallelEvidence</c> member for member
    /// after its <c>candidate</c>, a run not made without <c>threads</c> or <c>sameHashes</c>; Bepu's vector pin.
    /// </summary>
    private static void WriteEvidence(Utf8JsonWriter writer, DecisionEvidence evidence)
    {
        writer.WriteStartObject("evidence");
        writer.WriteStartArray("winnerLoadsExactlyOnServer");
        foreach (var load in evidence.WinnerLoadsExactlyOnServer)
        {
            writer.WriteStartObject();
            writer.WriteString("candidate", load.Candidate);
            writer.WriteBoolean("serverResetEquivalent", load.ServerResetEquivalent);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("parallelPhases");
        foreach (var phase in evidence.ParallelPhases)
        {
            writer.WriteStartObject();
            writer.WriteString("candidate", phase.Candidate);
            var made = phase.ParallelEvidence.TryGetProperty("made", out var value) && value.ValueKind == JsonValueKind.True;
            foreach (var member in phase.ParallelEvidence.EnumerateObject())
            {
                if (member.NameEquals("candidate") || (!made && (member.NameEquals("threads") || member.NameEquals("sameHashes"))))
                {
                    continue;
                }

                member.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WritePropertyName("bepuVectorPin");
        if (evidence.BepuVectorPin.ValueKind == JsonValueKind.Undefined)
        {
            writer.WriteNullValue();
        }
        else
        {
            evidence.BepuVectorPin.WriteTo(writer);
        }

        writer.WriteEndObject();
    }

    private static void WriteProvisional(Utf8JsonWriter writer, DecisionRecord record)
    {
        if (!record.Provisional)
        {
            writer.WriteNull("provisional");
            return;
        }

        writer.WriteStartObject("provisional");
        writer.WriteBoolean("flag", true);
        writer.WriteString("condition", DecisionRecord.ProvisionalCondition);
        writer.WriteString("givesUp", DecisionRecord.ProvisionalGivesUp);
        writer.WriteEndObject();
    }

    private static void WriteAmendmentCandidates(Utf8JsonWriter writer, DecisionRecord record)
    {
        writer.WriteStartArray("amendmentCandidates");
        foreach (var candidate in record.AmendmentCandidates)
        {
            writer.WriteStartObject();
            writer.WriteString("component", candidate.Component);
            writer.WriteString("version", candidate.Version);
            writer.WriteString("expression", candidate.Expression);
            writer.WriteString("neededBy", candidate.NeededBy);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    /// <summary>A list of names, or null when the rule formed no such set.</summary>
    private static void WriteNames(Utf8JsonWriter writer, string name, IReadOnlyList<string>? names)
    {
        if (names is null)
        {
            writer.WriteNull(name);
            return;
        }

        writer.WriteStartArray(name);
        foreach (var item in names)
        {
            writer.WriteStringValue(item);
        }

        writer.WriteEndArray();
    }

    /// <summary><c>{candidate, &lt;member&gt;}</c>, the value as the report wrote it, or null when the rule formed no such value.</summary>
    private static void WriteValue(Utf8JsonWriter writer, string name, CandidateValue? value, string member)
    {
        if (value is null)
        {
            writer.WriteNull(name);
            return;
        }

        writer.WriteStartObject(name);
        writer.WriteString("candidate", value.Candidate);
        WriteRawNumber(writer, member, value.Value);
        writer.WriteEndObject();
    }

    /// <summary>A number as the report wrote it, or null.</summary>
    private static void WriteRawNumber(Utf8JsonWriter writer, string name, string? text)
    {
        writer.WritePropertyName(name);
        if (text is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            writer.WriteRawValue(text);
        }
    }

    private static string BranchName(DecisionBranch branch) => branch switch
    {
        DecisionBranch.Qualified => "qualified",
        DecisionBranch.NonExactBepu => "nonExactBepu",
        _ => "none",
    };
}
