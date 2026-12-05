using System.Globalization;
using System.Text;
using System.Text.Json;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Vehicles.Selection.Orchestration;
using MmoEngine.SimCore.Vehicles.Selection.Report;

namespace MmoEngine.SimCore.Vehicles.Selection.Decision;

/// <summary>A mode's outcome in a committed record: the mode, <c>BitExact</c>, <c>NonExact</c> or <c>None</c>, and the winner or null.</summary>
public sealed record CommittedOutcome(string Mode, string Outcome, string? Winner);

/// <summary>
/// A committed decision record read back (specs/016-vehicle-physics-selection/contracts/decision-record.md#staleness-check
/// and #gate-plan): its outcomes, its provisional flag with the condition it carries, and its <c>fingerprint</c>. A record
/// that does not parse, has a <c>formatVersion</c> other than 1, or lacks a valid <c>outcomes</c>, <c>provisional</c> or
/// <c>fingerprint</c> is refused with an <see cref="InvalidDataException"/> naming the problem. Valid <c>outcomes</c> hold
/// one entry per mode, in the order <c>interp-prebuilt</c>, <c>interp-relinked</c>, <c>aot</c>, and <c>provisional.flag</c>
/// is true exactly when some outcome is NonExact (a flag of false counts as no flag), so the gate plan gates each mode
/// once and prints the flag a NonExact record carries.
/// </summary>
public sealed class CommittedDecisionRecord
{
    /// <summary>The largest record read: 16 MiB, the selection report's limit.</summary>
    public const int MaxFileLength = SelectionReportValidator.MaxFileLength;

    private static readonly string[] Outcomes = [nameof(DecisionOutcome.BitExact), nameof(DecisionOutcome.NonExact), nameof(DecisionOutcome.None)];

    private static readonly JsonDocumentOptions DocumentOptions = new() { AllowDuplicateProperties = false };

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private CommittedDecisionRecord(IReadOnlyList<CommittedOutcome> outcomes, string? provisionalCondition, InputFingerprint fingerprint)
    {
        ModeOutcomes = outcomes;
        ProvisionalCondition = provisionalCondition;
        Fingerprint = fingerprint;
    }

    /// <summary>The record's <c>outcomes</c>, in its mode order.</summary>
    public IReadOnlyList<CommittedOutcome> ModeOutcomes { get; }

    /// <summary>The record's <c>provisional.condition</c> when its flag is set, else null.</summary>
    public string? ProvisionalCondition { get; }

    /// <summary>Whether the record carries the provisional flag.</summary>
    public bool Provisional => ProvisionalCondition is not null;

    /// <summary>The record's <c>fingerprint</c>.</summary>
    public InputFingerprint Fingerprint { get; }

    /// <summary>Reads the record file at <paramref name="path"/>, at most <see cref="MaxFileLength"/> bytes, opened read-only.</summary>
    /// <exception cref="IOException">The file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file may not be read.</exception>
    /// <exception cref="InvalidDataException">The file is larger than the limit, or is not a valid record.</exception>
    public static CommittedDecisionRecord Read(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        byte[]? bytes;
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            bytes = BoundedRead.ReadAtMost(stream, MaxFileLength);
        }

        if (bytes is null)
        {
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"the file holds more than {MaxFileLength} bytes, the limit for a decision record"));
        }

        return Parse(bytes);
    }

    /// <summary>Parses and checks the record <paramref name="utf8"/>.</summary>
    /// <exception cref="InvalidDataException">The bytes are not a valid record; the message names the problem.</exception>
    public static CommittedDecisionRecord Parse(ReadOnlySpan<byte> utf8)
    {
        string json;
        try
        {
            json = StrictUtf8.GetString(utf8.StartsWith("﻿"u8) ? utf8[3..] : utf8);
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException($"the record is not UTF-8 ({ex.Message})", ex);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, DocumentOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"the record is not valid JSON ({ex.Message})", ex);
        }

        using (document)
        {
            try
            {
                return FromRoot(document.RootElement);
            }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException or KeyNotFoundException)
            {
                throw new InvalidDataException($"the record is not a decision record ({ex.Message})", ex);
            }
        }
    }

    private static CommittedDecisionRecord FromRoot(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("the record must be a JSON object");
        }

        if (!root.TryGetProperty("formatVersion", out var version) || version.ValueKind != JsonValueKind.Number
            || !version.TryGetInt32(out var number) || number != DecisionRecord.FormatVersion)
        {
            throw new InvalidDataException($"formatVersion: is {Shown(root, "formatVersion")}; must be {DecisionRecord.FormatVersion}");
        }

        var outcomes = new List<CommittedOutcome>();
        foreach (var outcome in Array(root, "outcomes"))
        {
            var mode = String(outcome, "outcomes[].mode");
            if (!StatusTable.Modes.Contains(mode, StringComparer.Ordinal))
            {
                throw new InvalidDataException($"outcomes[].mode: is \"{mode}\"; must be {string.Join(", ", StatusTable.Modes)}");
            }

            var value = String(outcome, "outcomes[].outcome", "outcome");
            if (!Outcomes.Contains(value, StringComparer.Ordinal))
            {
                throw new InvalidDataException($"outcomes[].outcome: is \"{value}\"; must be {string.Join(", ", Outcomes)}");
            }

            var winner = outcome.TryGetProperty("winner", out var w) && w.ValueKind == JsonValueKind.String ? w.GetString() : null;
            if ((winner is null) != (value == nameof(DecisionOutcome.None)))
            {
                throw new InvalidDataException($"outcomes[].winner: a {value} mode {(winner is null ? "has no winner" : "has a winner")}");
            }

            outcomes.Add(new CommittedOutcome(mode, value, winner));
        }

        // One outcome per mode, in the modes' order (FR-018), so the gate plan gates every mode exactly once.
        if (!outcomes.Select(outcome => outcome.Mode).SequenceEqual(StatusTable.Modes, StringComparer.Ordinal))
        {
            var modes = outcomes.Count == 0 ? "none" : string.Join(", ", outcomes.Select(outcome => outcome.Mode));
            throw new InvalidDataException($"outcomes: modes are {modes}; must be {string.Join(", ", StatusTable.Modes)}, each once, in that order");
        }

        string? condition = null;
        if (!root.TryGetProperty("provisional", out var provisional))
        {
            throw new InvalidDataException("provisional: is required");
        }

        if (provisional.ValueKind == JsonValueKind.Object)
        {
            if (!provisional.TryGetProperty("flag", out var flag) || flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw new InvalidDataException("provisional.flag: must be true or false");
            }

            if (flag.GetBoolean())
            {
                condition = String(provisional, "provisional.condition", "condition");
            }
        }
        else if (provisional.ValueKind != JsonValueKind.Null)
        {
            throw new InvalidDataException("provisional: must be an object or null");
        }

        // FR-027: the record is provisional exactly when a mode is NonExact.
        var nonExact = outcomes.FirstOrDefault(outcome => outcome.Outcome == nameof(DecisionOutcome.NonExact));
        if ((condition is not null) != (nonExact is not null))
        {
            throw new InvalidDataException(nonExact is null
                ? "provisional.flag: is true; must be false or provisional null, since no mode is NonExact"
                : $"provisional.flag: is {(provisional.ValueKind == JsonValueKind.Null ? "missing (provisional is null)" : "false")}; must be true, since {nonExact.Mode} is NonExact");
        }

        if (!root.TryGetProperty("fingerprint", out var fingerprint) || fingerprint.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("fingerprint: is required");
        }

        return new CommittedDecisionRecord(outcomes, condition, ReadFingerprint(fingerprint));
    }

    /// <summary>The record's <c>fingerprint</c> as an <see cref="InputFingerprint"/>.</summary>
    private static InputFingerprint ReadFingerprint(JsonElement fingerprint)
    {
        var engines = new List<EngineFingerprint>();
        foreach (var engine in Array(fingerprint, "engines", "fingerprint.engines"))
        {
            var name = String(engine, "fingerprint.engines[].engine", "engine");
            if (!engine.TryGetProperty("fingerprint", out var value) || value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))
            {
                throw new InvalidDataException($"fingerprint.engines[].fingerprint: {name} has no fingerprint or null");
            }

            engines.Add(new EngineFingerprint(name, value.ValueKind == JsonValueKind.String ? value.GetString() : null));
        }

        if (!fingerprint.TryGetProperty("vehicleRulesRevision", out var revision) || revision.ValueKind != JsonValueKind.Number
            || !revision.TryGetUInt32(out var rulesRevision))
        {
            throw new InvalidDataException("fingerprint.vehicleRulesRevision: must be a whole number");
        }

        var streams = new List<StreamChecksum>();
        foreach (var stream in Array(fingerprint, "streams", "fingerprint.streams"))
        {
            streams.Add(new StreamChecksum(String(stream, "fingerprint.streams[].path", "path"), String(stream, "fingerprint.streams[].checksum", "checksum")));
        }

        return new InputFingerprint(
            engines,
            rulesRevision,
            String(fingerprint, "fingerprint.vehicleConfig", "vehicleConfig"),
            String(fingerprint, "fingerprint.selectionConfig", "selectionConfig"),
            streams);
    }

    private static JsonElement[] Array(JsonElement parent, string member, string? path = null)
    {
        if (!parent.TryGetProperty(member, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException($"{path ?? member}: must be an array");
        }

        var items = value.EnumerateArray().ToArray();
        if (items.Any(item => item.ValueKind != JsonValueKind.Object))
        {
            throw new InvalidDataException($"{path ?? member}: every entry must be an object");
        }

        return items;
    }

    private static string String(JsonElement parent, string path, string? member = null)
    {
        member ??= path[(path.LastIndexOf('.') + 1)..];
        if (!parent.TryGetProperty(member, out var value) || value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidDataException($"{path}: must be a string");
        }

        return value.GetString()!;
    }

    private static string Shown(JsonElement parent, string member) =>
        parent.TryGetProperty(member, out var value) ? value.GetRawText() : "missing";
}

/// <summary>An input whose fingerprint differs: its name and the record's and the repository's values.</summary>
public sealed record StaleInput(string Input, string Recorded, string Repository)
{
    /// <summary>The check's line: <c>stale: &lt;input&gt;: record &lt;old&gt;, repository &lt;new&gt;</c>.</summary>
    public string Line => $"stale: {Input}: record {Recorded}, repository {Repository}";
}

/// <summary>
/// The decision record's staleness check (FR-028; specs/016-vehicle-physics-selection/contracts/decision-record.md#staleness-check):
/// the record's <c>fingerprint</c> against the one <c>InputFingerprint.Compute</c> gives for the repository, the
/// computation the selection run made for the report. Each changed input is named in the fingerprint's order: the engines
/// in the record's order (then any only the repository names), <c>vehicleRulesRevision</c>, <c>vehicleConfig</c>,
/// <c>selectionConfig</c>, then each stream in ordinal path order, a stream added or removed included; a value is written
/// as the fingerprint writes it, and <see cref="Absent"/> for a null engine fingerprint or a stream on one side only.
/// </summary>
public static class StalenessCheck
{
    /// <summary>The value of an input on one side only, or of a null engine fingerprint.</summary>
    public const string Absent = "none";

    /// <summary>The verdict when no input changed.</summary>
    public const string Current = "decision record: current";

    /// <summary>The verdict when an input changed.</summary>
    public const string Stale = "decision record: stale";

    /// <summary>The verdict when no record is committed at the default path.</summary>
    public const string NoRecord = "decision record: none";

    /// <summary>Every input whose value in <paramref name="record"/> differs from <paramref name="repository"/>'s, in the fingerprint's order.</summary>
    /// <exception cref="ArgumentNullException">A fingerprint is null.</exception>
    public static IReadOnlyList<StaleInput> Compare(InputFingerprint record, InputFingerprint repository)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(repository);
        var stale = new List<StaleInput>();
        var engines = record.Engines.Select(engine => engine.Engine)
            .Concat(repository.Engines.Select(engine => engine.Engine))
            .Distinct(StringComparer.Ordinal);
        foreach (var engine in engines)
        {
            Add(stale, "engine " + engine, EngineValue(record, engine), EngineValue(repository, engine));
        }

        Add(
            stale,
            "vehicleRulesRevision",
            record.VehicleRulesRevision.ToString(CultureInfo.InvariantCulture),
            repository.VehicleRulesRevision.ToString(CultureInfo.InvariantCulture));
        Add(stale, "vehicleConfig", record.VehicleConfig, repository.VehicleConfig);
        Add(stale, "selectionConfig", record.SelectionConfig, repository.SelectionConfig);
        var paths = record.Streams.Select(stream => stream.Path)
            .Concat(repository.Streams.Select(stream => stream.Path))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            Add(stale, "stream " + path, StreamValue(record, path), StreamValue(repository, path));
        }

        return stale;
    }

    private static void Add(List<StaleInput> stale, string input, string recorded, string recomputed)
    {
        if (!string.Equals(recorded, recomputed, StringComparison.Ordinal))
        {
            stale.Add(new StaleInput(input, recorded, recomputed));
        }
    }

    private static string EngineValue(InputFingerprint fingerprint, string engine) =>
        fingerprint.Engines.FirstOrDefault(e => string.Equals(e.Engine, engine, StringComparison.Ordinal))?.Fingerprint ?? Absent;

    private static string StreamValue(InputFingerprint fingerprint, string path) =>
        fingerprint.Streams.FirstOrDefault(s => string.Equals(s.Path, path, StringComparison.Ordinal))?.Checksum ?? Absent;
}
