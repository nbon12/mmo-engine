using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using MmoEngine.SimCore.Vehicles.Selection.Orchestration;

namespace MmoEngine.SimCore.Vehicles.Selection.Decision;

/// <summary>
/// The vehicle agreement job's plan (FR-029; specs/016-vehicle-physics-selection/contracts/decision-record.md#gate-plan):
/// one JSON line, <c>{"gate":…,"legs":[{"mode":…,"engine":…,"outcome":…,"require":…}],"provisional":…}</c>, with no
/// whitespace and its members in that order. With no committed record the gate is <see cref="NoRecord"/> and there are no
/// legs. Otherwise there is one leg per mode the record names a winner for, in the record's mode order: its <c>engine</c>
/// that mode's own winner and its <c>outcome</c> that mode's own outcome, <c>BitExact</c> or <c>NonExact</c>, so a
/// conditional record gates each mode's winner in that mode by that mode's outcome (a BitExact leg fails on any divergent
/// step, a NonExact leg runs the NonExact gate), and its <c>require</c> that mode's required builds (FR-018), comma-joined.
/// The top-level <c>gate</c> only summarizes the legs: <c>NonExact</c> when any mode is NonExact (the record is
/// provisional, and the plan job prints the flag), else <c>BitExact</c> when any mode is BitExact, else <c>None</c>;
/// <c>provisional</c> is the record's flag.
/// </summary>
public static class GatePlan
{
    /// <summary>The gate when no record is committed.</summary>
    public const string NoRecord = "NoRecord";

    private static readonly JsonWriterOptions WriterOptions = new() { Indented = false, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The plan line for <paramref name="record"/>, or for no record when it is null, without its line feed.</summary>
    public static string Line(CommittedDecisionRecord? record)
    {
        var outcomes = record?.ModeOutcomes ?? [];
        var gate = record is null
            ? NoRecord
            : outcomes.Any(outcome => outcome.Outcome == nameof(DecisionOutcome.NonExact))
                ? nameof(DecisionOutcome.NonExact)
                : outcomes.Any(outcome => outcome.Outcome == nameof(DecisionOutcome.BitExact))
                    ? nameof(DecisionOutcome.BitExact)
                    : nameof(DecisionOutcome.None);

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteString("gate", gate);
            writer.WriteStartArray("legs");
            foreach (var outcome in outcomes.Where(outcome => outcome.Winner is not null))
            {
                writer.WriteStartObject();
                writer.WriteString("mode", outcome.Mode);
                writer.WriteString("engine", outcome.Winner);
                writer.WriteString("outcome", outcome.Outcome);
                writer.WriteString("require", string.Join(",", StatusTable.RequiredBuilds(outcome.Mode)));
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteBoolean("provisional", record?.Provisional ?? false);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
