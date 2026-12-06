using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using MmoEngine.SimCore.Vehicles.Selection.License;
using MmoEngine.SimCore.Vehicles.Selection.Orchestration;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Server.Checks;

namespace MmoEngine.SimCore.Vehicles.Selection.Report;

/// <summary>
/// Writes a <see cref="SelectionReport"/> in the shape of specs/016-vehicle-physics-selection/contracts/selection-report.md
/// (Example and Fields): the top-level members in the example's order, each candidate's and fixture's entry
/// (<c>candidate</c>, <c>identity</c>, <c>fitCheck</c>, <c>builds</c>, <c>license</c>, <c>checks</c>, <c>lock</c>,
/// <c>allocation</c>, <c>coverage</c>, <c>statuses</c>, <c>divergence</c>, <c>server</c>, <c>serverReason</c>, <c>browser</c>,
/// <c>parallelEvidence</c>, <c>vectorPin</c>), and each status input as <c>{input, statuses}</c>. Each status is <see cref="StatusTable.Decide"/>'s
/// for the mode. UTF-8, two-space indentation, LF, a final line feed, strings with only the escapes JSON requires.
/// </summary>
/// <remarks>
/// <c>divergence</c> is the result's divergence results in order, each as <see cref="DivergenceResultJson"/> writes it
/// (tasks.md T113), and empty for a candidate whose windowed runs did not run. <c>fitCheck</c> is the result's
/// <see cref="CandidateResult.FitCheck"/> as <see cref="FitCheck.FitCheckResult.Write"/> writes it, which only Rapier has
/// (tasks.md T119), and null for every other entry. <c>browser[]</c> holds one entry per
/// mode, in mode order: the result's measurement of the mode, or the mode unmeasured with <see cref="NoBrowserResult"/>.
/// <c>serverReason</c> is null beside a measured <c>server</c>, and beside a null one the result's
/// <see cref="CandidateResult.ServerReason"/>, or <see cref="NoServerResult"/> when it names none.
/// </remarks>
public static class SelectionReportWriter
{
    /// <summary>The <c>reason</c> of a mode the result has no browser measurement of.</summary>
    public const string NoBrowserResult = "the measurement phase gave no result for this mode";

    /// <summary>The <c>serverReason</c> of a null <c>server</c> whose result names no reason.</summary>
    public const string NoServerResult = "the measurement phase gave no server result";

    /// <summary>The coverage check's scenario name among a candidate's additional checks.</summary>
    private const string CoverageScenario = "coverage";

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = true,
        IndentSize = 2,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The report's text.</summary>
    /// <exception cref="ArgumentNullException">The report is null.</exception>
    public static string Write(SelectionReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
        {
            writer.WriteStartObject();
            writer.WriteNumber("formatVersion", SelectionReport.FormatVersion);
            writer.WriteString("runnerClass", report.RunnerClass);
            writer.WriteString("commit", report.Commit);
            writer.WriteString("ciRun", report.CiRun);
            writer.WriteNumber("vehicleRulesRevision", report.Fingerprint.VehicleRulesRevision);
            writer.WriteString("selectionConfigFingerprint", report.Fingerprint.SelectionConfig);
            writer.WriteString("vehicleConfigFingerprint", report.Fingerprint.VehicleConfig);
            writer.WriteNumber("tieBand", report.TieBand);
            writer.WriteStartArray("modes");
            foreach (var mode in StatusTable.Modes)
            {
                writer.WriteStringValue(mode);
            }

            writer.WriteEndArray();
            writer.WritePropertyName("fingerprint");
            report.Fingerprint.Write(writer);
            writer.WriteStartArray("candidates");
            foreach (var candidate in report.Candidates)
            {
                WriteEntry(writer, candidate);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("fixtures");
            foreach (var fixture in report.Fixtures)
            {
                WriteEntry(writer, fixture);
            }

            writer.WriteEndArray();
            writer.WriteStartArray("fixtureInputs");
            foreach (var input in report.FixtureInputs)
            {
                writer.WriteStartObject();
                writer.WriteString("input", input.Input);
                WriteStatuses(writer, input.Result);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    /// <summary>One <c>candidates[]</c> or <c>fixtures[]</c> entry.</summary>
    private static void WriteEntry(Utf8JsonWriter writer, CandidateResult result)
    {
        writer.WriteStartObject();
        writer.WriteString("candidate", result.Candidate);
        writer.WriteStartObject("identity");
        writer.WriteString("engine", result.Identity?.Engine ?? result.Engine);
        writer.WriteString("release", result.Identity?.Release);
        writer.WriteString("fingerprint", result.Identity?.Fingerprint);
        writer.WriteEndObject();
        if (result.FitCheck is { } fitCheck)
        {
            writer.WritePropertyName("fitCheck");
            fitCheck.Write(writer);
        }
        else
        {
            writer.WriteNull("fitCheck");
        }

        WriteBuilds(writer, result);
        WriteLicense(writer, result);
        WriteChecks(writer, result);
        WriteLock(writer, result);
        WriteAllocation(writer, result);
        WriteCoverage(writer, result);
        WriteStatuses(writer, result);
        DivergenceResultJson.WriteArray(writer, result.Divergence);
        WriteServer(writer, result.Server);
        writer.WriteString("serverReason", result.Server is null ? result.ServerReason ?? NoServerResult : null);
        WriteBrowser(writer, result);
        WriteParallelEvidence(writer, result.ParallelEvidence);
        writer.WriteString("vectorPin", result.VectorPin);
        writer.WriteEndObject();
    }

    /// <summary><c>builds[]</c>: each outcome, then each unproduced mode's host build as a build that did not run.</summary>
    private static void WriteBuilds(Utf8JsonWriter writer, CandidateResult result)
    {
        writer.WriteStartArray("builds");
        foreach (var build in result.Builds)
        {
            writer.WriteStartObject();
            writer.WriteString("target", build.Target);
            writer.WriteString("mode", build.Mode);
            writer.WriteString("outcome", build.Outcome.ToString());
            if (build.Outcome == BuildOutcomeKind.BuildNotRun || build.Seconds is not { } seconds)
            {
                writer.WriteNull("seconds");
            }
            else
            {
                writer.WriteNumber("seconds", seconds);
            }

            if (build.Outcome == BuildOutcomeKind.BuildNotRun)
            {
                writer.WriteString("reason", build.Reason);
            }

            writer.WriteEndObject();
        }

        foreach (var unproduced in result.UnproducedModes)
        {
            writer.WriteStartObject();
            writer.WriteString("target", SelectionRun.BrowserHostTarget);
            writer.WriteString("mode", unproduced.Mode);
            writer.WriteString("outcome", nameof(BuildOutcomeKind.BuildNotRun));
            writer.WriteNull("seconds");
            writer.WriteString("reason", unproduced.Reason);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    /// <summary>
    /// <c>license</c>: <c>server</c> then <c>browser</c>, each the classifier's result; null for a target the run did not
    /// scan, which in a full run is a target whose scan could not run, beside its <c>BuildNotRun</c> reason
    /// <c>license scan: …</c> in every mode (contracts/selection-report.md, License), so the decision never reads a result
    /// that was not made.
    /// </summary>
    private static void WriteLicense(Utf8JsonWriter writer, CandidateResult result)
    {
        writer.WriteStartObject("license");
        foreach (var target in Inventory.Targets)
        {
            writer.WritePropertyName(target);
            if (result.License.TryGetValue(target, out var license))
            {
                using var document = JsonDocument.Parse(license.ToJson());
                document.RootElement.WriteTo(writer);
            }
            else
            {
                writer.WriteNullValue();
            }
        }

        writer.WriteEndObject();
    }

    /// <summary><c>checks[]</c>: one per US1 scenario 1 to 12, a check that did not run with its reason.</summary>
    private static void WriteChecks(Utf8JsonWriter writer, CandidateResult result)
    {
        writer.WriteStartArray("checks");
        foreach (var check in result.Checks)
        {
            writer.WriteStartObject();
            writer.WriteString("scenario", check.Scenario);
            writer.WriteString("stream", check.Stream);
            writer.WriteString("verdict", check.Verdict.ToString());
            WriteValues(writer, "measured", check.Measured);
            WriteValues(writer, "bounds", check.Bounds);
            if (check.Verdict == CheckVerdict.NotRun)
            {
                writer.WriteString("reason", check.NotRunReason ?? "the check did not run");
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteValues(Utf8JsonWriter writer, string name, IReadOnlyDictionary<string, double> values)
    {
        writer.WriteStartObject(name);
        foreach (var (key, value) in values)
        {
            writer.WriteNumber(key, value);
        }

        writer.WriteEndObject();
    }

    /// <summary><c>lock</c>: the lock test's verdict and counted sites, or null when it did not run to its count.</summary>
    private static void WriteLock(Utf8JsonWriter writer, CandidateResult result)
    {
        if (result.Lock is not { } counted)
        {
            writer.WriteNull("lock");
            return;
        }

        writer.WriteStartObject("lock");
        writer.WriteString("verdict", counted.Verdict.ToString());
        writer.WriteStartArray("counted");
        foreach (var site in counted.Counted)
        {
            writer.WriteStartObject();
            writer.WriteString("function", site.Function);
            writer.WriteNumber("count", site.Count);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("linkedLockSymbols");
        writer.WriteEndArray();
        writer.WriteNumber("nativeAllocations", 0);
        writer.WriteEndObject();
    }

    /// <summary><c>allocation</c>: the bytes per 1,000 warmed steps, or null with the reason; null when the phase did not run.</summary>
    private static void WriteAllocation(Utf8JsonWriter writer, CandidateResult result)
    {
        if (result.Allocation is not { } allocation)
        {
            writer.WriteNull("allocation");
            return;
        }

        writer.WriteStartObject("allocation");
        if (allocation.BytesPer1000Steps is { } bytes)
        {
            writer.WriteNumber("bytesPer1000Steps", bytes);
        }
        else
        {
            writer.WriteNull("bytesPer1000Steps");
            writer.WriteString("reason", allocation.Reason);
        }

        writer.WriteEndObject();
    }

    /// <summary><c>coverage</c>: the generated streams' coverage check, its verdict and misses; null when it did not run.</summary>
    private static void WriteCoverage(Utf8JsonWriter writer, CandidateResult result)
    {
        var coverage = result.AdditionalChecks.FirstOrDefault(check => string.Equals(check.Scenario, CoverageScenario, StringComparison.Ordinal));
        if (coverage is null || coverage.Verdict == CheckVerdict.NotRun)
        {
            writer.WriteNull("coverage");
            return;
        }

        writer.WriteStartObject("coverage");
        writer.WriteString("verdict", coverage.Verdict.ToString());
        writer.WriteStartArray("misses");
        foreach (var miss in coverage.Misses)
        {
            writer.WriteStartObject();
            writer.WriteNumber("seed", miss.Seed);
            writer.WriteString("condition", miss.Condition);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    /// <summary><c>statuses[]</c>: per mode, <see cref="StatusTable.Decide"/>'s status, reasons, build results and reset results.</summary>
    private static void WriteStatuses(Utf8JsonWriter writer, CandidateResult result)
    {
        writer.WriteStartArray("statuses");
        foreach (var mode in StatusTable.Modes)
        {
            var status = StatusTable.Decide(result, mode);
            writer.WriteStartObject();
            writer.WriteString("mode", status.Mode);
            writer.WriteString("status", status.Status.ToString());
            writer.WriteStartArray("reasons");
            foreach (var reason in status.Reasons)
            {
                writer.WriteStartObject();
                writer.WriteString("code", reason.Code);
                writer.WritePropertyName("details");
                WriteNode(writer, reason.Details);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("builds");
            foreach (var build in status.Builds)
            {
                writer.WriteStartObject();
                writer.WriteString("build", build.Build);
                writer.WriteString("result", build.Result.ToString());
                if (build.Result == PerBuildResult.NotRun)
                {
                    writer.WriteString("reason", build.Reason);
                }

                writer.WriteStartObject("streams");
                writer.WriteNumber("named", build.Streams.Named);
                writer.WriteNumber("generated", build.Streams.Generated);
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteStartArray("reset");
            foreach (var reset in status.Reset)
            {
                writer.WriteStartObject();
                writer.WriteString("build", reset.Build);
                writer.WriteString("result", reset.Result.ToString());
                if (reset.Result == PerBuildResult.NotRun)
                {
                    writer.WriteString("reason", reset.Reason);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    /// <summary>
    /// <c>server</c>: <c>label: "measurement"</c> and the benchmarks in count order, with Bepu's <c>vectorPin</c>; null when
    /// the benchmarks did not run.
    /// </summary>
    private static void WriteServer(Utf8JsonWriter writer, ServerMeasurement? server)
    {
        if (server is null)
        {
            writer.WriteNull("server");
            return;
        }

        writer.WriteStartObject("server");
        writer.WriteString("label", ServerMeasurement.Label);
        writer.WriteStartArray("vehicleCounts");
        foreach (var benchmark in server.VehicleCounts)
        {
            writer.WriteStartObject();
            writer.WriteNumber("vehicles", benchmark.Vehicles);
            WriteStepTime(writer, "worldStep", benchmark.WorldStep);
            WriteStepTime(writer, "vehicleStep", benchmark.VehicleStep);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        if (server.VectorPin is { } pin)
        {
            writer.WriteString("vectorPin", pin);
        }

        writer.WriteEndObject();
    }

    private static void WriteStepTime(Utf8JsonWriter writer, string name, StepTime time)
    {
        writer.WriteStartObject(name);
        writer.WriteNumber("meanNs", time.MeanNs);
        writer.WriteNumber("p99Ns", time.P99Ns);
        writer.WriteEndObject();
    }

    /// <summary>
    /// <c>browser[]</c>: one entry per mode, in mode order, as the result holds it, so that <c>validate-report</c> finds a
    /// produced mode without its numbers or an unmeasured one without its reason: <c>produced</c>, <c>reason</c>,
    /// <c>download</c> and <c>startup</c> (null when absent), and <c>stepCost[]</c>, each cost in microseconds with three
    /// decimals. A mode the result has no measurement of is unmeasured with <see cref="NoBrowserResult"/>.
    /// </summary>
    private static void WriteBrowser(Utf8JsonWriter writer, CandidateResult result)
    {
        writer.WriteStartArray("browser");
        foreach (var mode in StatusTable.Modes)
        {
            var measurement = result.Browser.FirstOrDefault(entry => string.Equals(entry.Mode, mode, StringComparison.Ordinal))
                ?? BrowserMeasurement.Unmeasured(mode, NoBrowserResult);
            writer.WriteStartObject();
            writer.WriteString("mode", mode);
            writer.WriteBoolean("produced", measurement.Produced);
            writer.WriteString("reason", measurement.Reason);
            if (measurement.Download is { } download)
            {
                writer.WriteStartObject("download");
                writer.WriteNumber("rawBytes", download.RawBytes);
                writer.WriteNumber("brotliBytes", download.BrotliBytes);
                writer.WriteNumber("gzipBytes", download.GzipBytes);
                writer.WriteEndObject();
            }
            else
            {
                writer.WriteNull("download");
            }

            if (measurement.Startup is { } startup)
            {
                writer.WriteStartObject("startup");
                writer.WriteNumber("coldStarts", startup.ColdStarts);
                writer.WriteStartObject("totalMs");
                writer.WriteNumber("median", startup.MedianMs);
                writer.WriteNumber("p90", startup.P90Ms);
                writer.WriteEndObject();
                writer.WriteEndObject();
            }
            else
            {
                writer.WriteNull("startup");
            }

            writer.WriteStartArray("stepCost");
            foreach (var cost in measurement.StepCosts)
            {
                writer.WriteStartObject();
                writer.WriteString("runtime", cost.Runtime);
                writer.WriteNumber("vehicles", cost.Vehicles);
                WriteMicros(writer, "meanMicros", cost.MeanMicros);
                WriteMicros(writer, "p99Micros", cost.P99Micros);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    /// <summary>A step cost in microseconds with exactly three decimals, rounded half away from zero (<c>41.250</c>).</summary>
    private static void WriteMicros(Utf8JsonWriter writer, string name, decimal micros)
    {
        writer.WritePropertyName(name);
        writer.WriteRawValue(decimal.Round(micros, 3, MidpointRounding.AwayFromZero).ToString("0.000", CultureInfo.InvariantCulture));
    }

    /// <summary><c>parallelEvidence</c>: FR-027's evidence, or null when the run recorded none.</summary>
    private static void WriteParallelEvidence(Utf8JsonWriter writer, ParallelEvidence? evidence)
    {
        if (evidence is null)
        {
            writer.WriteNull("parallelEvidence");
            return;
        }

        writer.WriteStartObject("parallelEvidence");
        writer.WriteBoolean("documented", evidence.Documented);
        writer.WriteString("citation", evidence.Citation);
        writer.WriteBoolean("made", evidence.Made);
        if (evidence.Made)
        {
            writer.WriteStartArray("threads");
            foreach (var threads in evidence.Threads ?? [])
            {
                writer.WriteNumberValue(threads);
            }

            writer.WriteEndArray();
            if (evidence.SameHashes is { } same)
            {
                writer.WriteBoolean("sameHashes", same);
            }
            else
            {
                writer.WriteNull("sameHashes");
            }
        }
        else
        {
            writer.WriteString("reason", evidence.Reason);
        }

        writer.WriteEndObject();
    }

    /// <summary>Writes a reason's details through a JSON document, so numbers keep the text the details hold.</summary>
    private static void WriteNode(Utf8JsonWriter writer, JsonNode node)
    {
        using var document = JsonDocument.Parse(node.ToJsonString());
        document.RootElement.WriteTo(writer);
    }
}
