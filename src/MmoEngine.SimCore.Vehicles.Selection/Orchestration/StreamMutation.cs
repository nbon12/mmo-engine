using System.Globalization;
using System.Text.Json;
using MmoEngine.SimCore.Formats;

namespace MmoEngine.SimCore.Vehicles.Selection.Orchestration;

/// <summary>
/// A stream-fault status input's <c>stream-mutation.json</c> (contracts/selection-report.md#how-the-report-is-produced):
/// the committed fixture stream it starts from (<see cref="Base"/>) and the one change it makes, either
/// <c>expected-hash</c> (<c>steps[stepIndex]</c>'s expected full hash with its lowest bit flipped, the
/// <c>stale-expected-hash</c> input) or <c>engine-fingerprint</c> (the header's engine fingerprint replaced, the
/// <c>other-identity-stream</c> input). <see cref="Apply"/> rewrites the stream with its trailer recomputed, so no committed
/// input holds stream bytes or depends on a fingerprint: a revision or identity change re-records the fixture's stream
/// and the input follows it.
/// </summary>
public sealed record StreamMutation(string Base, string Mutation, int? StepIndex, string? Fingerprint)
{
    /// <summary>The input file's name.</summary>
    public const string FileName = "stream-mutation.json";

    /// <summary>The <c>expected-hash</c> mutation.</summary>
    public const string ExpectedHash = "expected-hash";

    /// <summary>The <c>engine-fingerprint</c> mutation.</summary>
    public const string EngineFingerprint = "engine-fingerprint";

    /// <summary>Reads a <c>stream-mutation.json</c>.</summary>
    /// <exception cref="InvalidDataException">The text is not a stream mutation: a member is missing, of the wrong type, or the mutation is unknown.</exception>
    public static StreamMutation Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = document.RootElement;
            var stream = root.GetProperty("base").GetString() ?? throw new InvalidDataException("base: is required");
            var mutation = root.GetProperty("mutation").GetString();
            return mutation switch
            {
                ExpectedHash => new StreamMutation(stream, mutation, root.GetProperty("stepIndex").GetInt32(), null),
                EngineFingerprint => new StreamMutation(stream, mutation, null, root.GetProperty("fingerprint").GetString()),
                _ => throw new InvalidDataException($"mutation: \"{mutation}\" is not {ExpectedHash} or {EngineFingerprint}"),
            };
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException($"{FileName}: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// <paramref name="stream"/> with the mutation applied and its trailer recomputed. A mutation that changes nothing (a
    /// declared fingerprint equal to the stream's) is refused, as the contract's exit 2.
    /// </summary>
    /// <exception cref="InvalidDataException">The mutation changes nothing, or names a step the stream does not have, or a fingerprint that is not 16 hex digits.</exception>
    /// <exception cref="CoreFormatException">The stream itself is refused.</exception>
    public byte[] Apply(ReadOnlySpan<byte> stream)
    {
        var recorded = RecordedStream.Decode(stream);
        var engine = recorded.Engine;
        var steps = recorded.Steps.ToList();
        if (Mutation == ExpectedHash)
        {
            var index = StepIndex ?? -1;
            if (index < 0 || index >= steps.Count)
            {
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"{FileName}: stepIndex {index} is not a step of {Base}, which has {steps.Count}"));
            }

            steps[index] = steps[index] with { ExpectedHash = steps[index].ExpectedHash ^ 1UL };
        }
        else
        {
            if (Fingerprint is null || Fingerprint.Length != 16 || !ulong.TryParse(Fingerprint, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var fingerprint))
            {
                throw new InvalidDataException($"{FileName}: fingerprint {Fingerprint ?? "null"} is not 16 hex digits");
            }

            if (fingerprint == engine.Fingerprint)
            {
                throw new InvalidDataException($"{FileName}: fingerprint {Fingerprint} is {Base}'s own, so the mutation changes nothing");
            }

            engine = engine with { Fingerprint = fingerprint };
        }

        return new RecordedStream(
            recorded.RulesRevision,
            recorded.VehicleRulesRevision,
            engine,
            recorded.StepHz,
            recorded.Seed,
            recorded.MatchSalt,
            recorded.CollisionChecksum,
            recorded.Config,
            recorded.VehicleConfig!,
            recorded.InitialState,
            steps).Encode();
    }
}
