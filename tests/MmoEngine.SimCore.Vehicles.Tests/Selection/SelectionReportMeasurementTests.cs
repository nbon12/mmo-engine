using System.Collections.Concurrent;
using System.Text.Json;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Orchestration;
using MmoEngine.SimCore.Vehicles.Selection.Report;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Vehicles.Tests.Selection;

/// <summary>
/// The report's measurement members as the selection run writes them (specs/016-vehicle-physics-selection/contracts/selection-report.md,
/// Fields: <c>server</c>, <c>serverReason</c> and <c>browser[]</c>; FR-023, FR-024; tasks.md T106): <c>server</c> null
/// beside its <c>serverReason</c>, or <c>label: "measurement"</c> with its benchmarks and Bepu's <c>vectorPin</c> beside a
/// null <c>serverReason</c>; <c>browser[]</c> one entry per mode in mode order, a
/// produced mode with its numbers and its step costs to three decimals, an unmeasured one with its reason. The writer writes
/// a measurement as the result holds it, so <c>validate-report</c> finds a produced mode without its numbers; and until
/// tasks.md T170 adds the measurement phase, the run writes <c>server</c> null and every mode unmeasured with
/// <see cref="SelectionRun.MeasurementsNotBuilt"/>, or with the skip when its earlier phases decide every mode, the
/// agreement included, that reason also its <c>serverReason</c>. Each report is
/// read in memory; nothing is written under <c>simcore/</c>.
/// </summary>
public sealed class SelectionReportMeasurementTests
{
    private const string VectorPin = "DOTNET_PreferredVectorBitWidth=128: every vector in the server process is 128 bits wide";

    private const string AotFailed = "its browser-host aot build failed";

    /// <summary>
    /// Rows of <see cref="TheRunWritesNoServerAndEveryModeUnmeasuredWithItsReason"/>: the phases run over the fixture, the
    /// server checks child's answer (null when no child may be launched), and every mode's <c>browser[]</c> reason.
    /// </summary>
    public static TheoryData<string, SelectionPhases, int?, string> RunRows => new()
    {
        { "no phase", SelectionPhases.None, null, SelectionRun.MeasurementsNotBuilt },
        { "the server checks, whose child crashes", SelectionPhases.ServerChecks, 3, "skipped: NotBuilt decides every mode" },
        { "the agreement, whose prepare child crashes", SelectionPhases.Agreement, 3, "skipped: NotBuilt decides every mode" },
    };

    /// <summary>
    /// A measured candidate: Given Bepu's result with its server benchmarks at 1, 16, 64 and 256 vehicles and its vector pin,
    /// its <c>interp-prebuilt</c> browser build measured (download, startup over 10 cold starts, and costs in
    /// <c>chromium-worker</c> and <c>node</c> at 1, 16 and 64 vehicles of 41.25 and 77.5004 microseconds), no measurement of
    /// <c>interp-relinked</c>, and <c>aot</c> unmeasured with its reason, When the report is written, Then <c>server</c> is
    /// <c>label: "measurement"</c> with the four benchmarks in count order and the vector pin, and <c>serverReason</c> is
    /// null; <c>browser[]</c> holds the
    /// three modes in mode order: <c>interp-prebuilt</c> produced with a null reason, its download's bytes, its startup and
    /// six costs whose <c>meanMicros</c> and <c>p99Micros</c> read <c>41.250</c> and <c>77.500</c>; <c>interp-relinked</c>
    /// unmeasured with <see cref="SelectionReportWriter.NoBrowserResult"/>; <c>aot</c> unmeasured with its reason, each
    /// unmeasured mode with a null download and startup and no step cost; and validation finds no problem in Bepu's
    /// <c>server</c> or <c>browser</c>.
    /// </summary>
    [Fact]
    public void AMeasuredCandidateIsWrittenWithItsNumbersAndCostsToThreeDecimals()
    {
        var bepu = Result(EngineCatalog.Bepu) with
        {
            Server = new ServerMeasurement(
                [.. ServerMeasurement.Counts.Select(n => new ServerBenchmark(n, new StepTime(9800.0 * n, 14100.0 * n), new StepTime(9800, 14100)))],
                VectorPin),
            Browser =
            [
                new BrowserMeasurement(
                    "interp-prebuilt",
                    true,
                    null,
                    new DownloadSize(1612034, 402113, 530982),
                    new StartupTime(BrowserMeasurement.ColdStarts, 210.4m, 233.1m),
                    [.. BrowserMeasurement.Runtimes.SelectMany(runtime => BrowserMeasurement.Counts.Select(n => new StepCost(runtime, n, 41.25m, 77.5004m)))]),
                BrowserMeasurement.Unmeasured("aot", AotFailed),
            ],
        };

        var (json, problems) = Write(bepu);
        using (json)
        {
            var entry = json.RootElement.GetProperty("candidates")[0];
            var server = entry.GetProperty("server");
            Assert.Equal("measurement", server.GetProperty("label").GetString());
            var benchmarks = server.GetProperty("vehicleCounts").EnumerateArray().ToArray();
            Assert.Equal([1, 16, 64, 256], benchmarks.Select(b => b.GetProperty("vehicles").GetInt32()));
            Assert.Equal("156800", benchmarks[1].GetProperty("worldStep").GetProperty("meanNs").GetRawText());
            Assert.Equal("225600", benchmarks[1].GetProperty("worldStep").GetProperty("p99Ns").GetRawText());
            Assert.Equal("9800", benchmarks[1].GetProperty("vehicleStep").GetProperty("meanNs").GetRawText());
            Assert.Equal(VectorPin, server.GetProperty("vectorPin").GetString());
            Assert.Equal(JsonValueKind.Null, entry.GetProperty("serverReason").ValueKind);

            var browser = entry.GetProperty("browser").EnumerateArray().ToArray();
            Assert.Equal(StatusTable.Modes, browser.Select(b => b.GetProperty("mode").GetString()));
            var produced = browser[0];
            Assert.True(produced.GetProperty("produced").GetBoolean());
            Assert.Equal(JsonValueKind.Null, produced.GetProperty("reason").ValueKind);
            var download = produced.GetProperty("download");
            Assert.Equal(
                ["1612034", "402113", "530982"],
                new[] { "rawBytes", "brotliBytes", "gzipBytes" }.Select(size => download.GetProperty(size).GetRawText()));
            var startup = produced.GetProperty("startup");
            Assert.Equal(10, startup.GetProperty("coldStarts").GetInt32());
            Assert.Equal("210.4", startup.GetProperty("totalMs").GetProperty("median").GetRawText());
            Assert.Equal("233.1", startup.GetProperty("totalMs").GetProperty("p90").GetRawText());
            var costs = produced.GetProperty("stepCost").EnumerateArray().ToArray();
            Assert.Equal(
                ["chromium-worker 1", "chromium-worker 16", "chromium-worker 64", "node 1", "node 16", "node 64"],
                costs.Select(c => $"{c.GetProperty("runtime").GetString()} {c.GetProperty("vehicles").GetInt32()}"));
            Assert.All(costs, c => Assert.Equal(("41.250", "77.500"), (c.GetProperty("meanMicros").GetRawText(), c.GetProperty("p99Micros").GetRawText())));

            AssertUnmeasured(browser[1], SelectionReportWriter.NoBrowserResult);
            AssertUnmeasured(browser[2], AotFailed);
        }

        Assert.DoesNotContain(problems, p => p.StartsWith("candidates[0].server", StringComparison.Ordinal) || p.StartsWith("candidates[0].browser", StringComparison.Ordinal));
    }

    /// <summary>
    /// The writer hides no missing measurement: Given Bepu's result whose <c>interp-prebuilt</c> browser build is produced
    /// with no download, no startup and no step cost, When the report is written and validated, Then that entry is written
    /// produced with a null download and startup and an empty <c>stepCost</c>, and validation gives
    /// <c>candidates[0].browser[0].download: is required when produced is true</c>, the same for <c>startup</c>, and
    /// <c>candidates[0].browser[0].stepCost: has no chromium-worker cost at 1 vehicle</c>.
    /// </summary>
    [Fact]
    public void AProducedModeWithoutItsNumbersIsWrittenAsItIsAndFailsValidation()
    {
        var bepu = Result(EngineCatalog.Bepu) with
        {
            Browser = [new BrowserMeasurement("interp-prebuilt", true, null, null, null, [])],
            VectorPin = VectorPin,
        };

        var (json, problems) = Write(bepu);
        using (json)
        {
            var entry = json.RootElement.GetProperty("candidates")[0].GetProperty("browser")[0];
            Assert.True(entry.GetProperty("produced").GetBoolean());
            Assert.Equal(JsonValueKind.Null, entry.GetProperty("download").ValueKind);
            Assert.Equal(JsonValueKind.Null, entry.GetProperty("startup").ValueKind);
            Assert.Equal(0, entry.GetProperty("stepCost").GetArrayLength());
        }

        Assert.Contains("candidates[0].browser[0].download: is required when produced is true", problems);
        Assert.Contains("candidates[0].browser[0].startup: is required when produced is true", problems);
        Assert.Contains("candidates[0].browser[0].stepCost: has no chromium-worker cost at 1 vehicle", problems);
    }

    /// <summary>
    /// A null <c>server</c> is never written without its reason (FR-024; contracts/selection-report.md, Fields:
    /// <c>serverReason</c>): Given Bepu's result with no server benchmarks and the server reason <c>server benchmarks: …</c>,
    /// Jolt's with no server benchmarks and no server reason, and the fixture's with its benchmarks measured beside a server
    /// reason left from before they ran, When the report is written, Then Bepu's <c>server</c> is null beside that reason,
    /// Jolt's null beside <see cref="SelectionReportWriter.NoServerResult"/>, the fixture's an object beside a null
    /// <c>serverReason</c>, and validation finds no problem in any of their <c>server</c> or <c>serverReason</c> members.
    /// </summary>
    [Fact]
    public void ANullServerIsWrittenWithItsReason()
    {
        const string BenchmarksFailed = "server benchmarks: the benchmark process exited 134 before its first result";
        var bepu = Result(EngineCatalog.Bepu) with { ServerReason = BenchmarksFailed, VectorPin = VectorPin };
        var jolt = Result(EngineCatalog.Jolt);
        var fixture = Result(EngineCatalog.Fixture) with
        {
            Server = new ServerMeasurement(
                [.. ServerMeasurement.Counts.Select(n => new ServerBenchmark(n, new StepTime(9800.0 * n, 14100.0 * n), new StepTime(9800, 14100)))],
                null),
            ServerReason = SelectionRun.MeasurementsNotBuilt,
        };

        var (json, problems) = Write(bepu, jolt, fixture);
        using (json)
        {
            var candidates = json.RootElement.GetProperty("candidates");
            Assert.Equal(JsonValueKind.Null, candidates[0].GetProperty("server").ValueKind);
            Assert.Equal(BenchmarksFailed, candidates[0].GetProperty("serverReason").GetString());
            Assert.Equal(JsonValueKind.Null, candidates[1].GetProperty("server").ValueKind);
            Assert.Equal(SelectionReportWriter.NoServerResult, candidates[1].GetProperty("serverReason").GetString());
            var measured = json.RootElement.GetProperty("fixtures")[0];
            Assert.Equal(JsonValueKind.Object, measured.GetProperty("server").ValueKind);
            Assert.Equal(JsonValueKind.Null, measured.GetProperty("serverReason").ValueKind);
        }

        string[] members = ["candidates[0].server", "candidates[1].server", "fixtures[0].server"];
        Assert.DoesNotContain(problems, p => members.Any(member => p.StartsWith(member, StringComparison.Ordinal)));
    }

    /// <summary>
    /// The run's own measurements until tasks.md T170: Given a selection run over the unfaulted fixture with the row's
    /// phases (none, so every mode stays undecided; the server checks, whose child crashes, so the candidate is NotBuilt
    /// in every mode and its later phases are skipped; or the agreement alone, whose <c>agreement prepare</c> child crashes,
    /// so every required build is not run and the agreement itself makes the candidate NotBuilt in every mode, and the
    /// measurement phase after it is skipped; Phase 6 review), When the run ends, Then it exits 0, the fixture's result has no
    /// server measurement, the row's reason as its server reason and one unmeasured browser measurement per mode with that
    /// reason, and its report's <c>fixtures[0]</c> has <c>server</c> null beside <c>serverReason</c> the row's reason and
    /// <c>browser[]</c> the three modes in mode order, each unmeasured with that reason, with no validation problem in
    /// <c>server</c>, <c>serverReason</c> or <c>browser</c> (FR-024: "A mode or candidate that could not be measured MUST be
    /// named with the reason").
    /// </summary>
    [Theory]
    [MemberData(nameof(RunRows))]
    public void TheRunWritesNoServerAndEveryModeUnmeasuredWithItsReason(string given, SelectionPhases phases, int? childExit, string reason)
    {
        using var work = TempDirectories.Create("selection-measurements");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var launcher = new ScriptedLauncher(childExit);
        var options = new SelectionRunOptions
        {
            RepositoryRoot = RepoPaths.Root,
            WorkDirectory = work.Path,
            RunnerClass = "vehicles-tests",
            Candidates = [new SelectionCandidate(EngineCatalog.Fixture, EngineCatalog.Fixture)],
            Phases = phases,
        };

        var result = SelectionRun.Run(options, launcher, stdout, stderr);

        Assert.True(result.ExitCode == 0, $"{given}: the run exited {result.ExitCode}, not 0\nstdout:\n{stdout}\nstderr:\n{stderr}");
        Assert.True(childExit is not null || launcher.Requests.IsEmpty, $"{given}: the run launched a child");
        var fixture = Assert.Single(result.Candidates);
        Assert.Null(fixture.Server);
        Assert.Equal(reason, fixture.ServerReason);
        Assert.Equal(StatusTable.Modes, fixture.Browser.Select(measurement => measurement.Mode));
        Assert.All(fixture.Browser, measurement =>
        {
            Assert.False(measurement.Produced);
            Assert.Equal(reason, measurement.Reason);
            Assert.Null(measurement.Download);
            Assert.Null(measurement.Startup);
            Assert.Empty(measurement.StepCosts);
        });

        var report = Assert.IsType<SelectionReport>(result.Report);
        var text = report.ToJson();
        using var json = JsonDocument.Parse(text);
        var entry = json.RootElement.GetProperty("fixtures")[0];
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("server").ValueKind);
        Assert.Equal(reason, entry.GetProperty("serverReason").GetString());
        var browser = entry.GetProperty("browser").EnumerateArray().ToArray();
        Assert.Equal(StatusTable.Modes, browser.Select(b => b.GetProperty("mode").GetString()));
        Assert.All(browser, b => AssertUnmeasured(b, reason));
        var problems = SelectionReportValidator.Validate(text);
        Assert.DoesNotContain(problems, p => p.StartsWith("fixtures[0].server", StringComparison.Ordinal) || p.StartsWith("fixtures[0].browser", StringComparison.Ordinal));
    }

    /// <summary>Asserts that a written <c>browser[]</c> entry is unmeasured with <paramref name="reason"/>: null download and startup, no step cost.</summary>
    private static void AssertUnmeasured(JsonElement entry, string reason)
    {
        Assert.False(entry.GetProperty("produced").GetBoolean());
        Assert.Equal(reason, entry.GetProperty("reason").GetString());
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("download").ValueKind);
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("startup").ValueKind);
        Assert.Equal(0, entry.GetProperty("stepCost").GetArrayLength());
    }

    /// <summary>A result of <paramref name="engine"/> with no phase run.</summary>
    private static CandidateResult Result(string engine) => new()
    {
        Candidate = engine,
        Engine = engine,
        Checks = [],
    };

    /// <summary>
    /// The report holding only <paramref name="results"/>, with the fingerprint a run with no candidate computes over the
    /// repository, written and parsed, and its validation problems.
    /// </summary>
    private static (JsonDocument Json, IReadOnlyList<string> Problems) Write(params CandidateResult[] results)
    {
        using var work = TempDirectories.Create("selection-measurements-fingerprint");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var options = new SelectionRunOptions
        {
            RepositoryRoot = RepoPaths.Root,
            WorkDirectory = work.Path,
            RunnerClass = "vehicles-tests",
            Candidates = [],
            Phases = SelectionPhases.None,
        };
        var empty = Assert.IsType<SelectionReport>(SelectionRun.Run(options, new ScriptedLauncher(null), stdout, stderr).Report);
        var report = new SelectionReport
        {
            RunnerClass = empty.RunnerClass,
            Fingerprint = empty.Fingerprint,
            TieBand = empty.TieBand,
            Results = results,
        };

        var text = report.ToJson();
        return (JsonDocument.Parse(text), SelectionReportValidator.Validate(text));
    }

    /// <summary>
    /// A launcher that records every request and answers it with exit <c>exit</c> and a crash on stderr; with no exit,
    /// any request fails the test, because the run may launch nothing.
    /// </summary>
    private sealed class ScriptedLauncher(int? exit) : IChildProcessLauncher
    {
        public ConcurrentQueue<ChildProcessRequest> Requests { get; } = new();

        public ChildProcessResult Run(ChildProcessRequest request)
        {
            Requests.Enqueue(request);
            Assert.True(exit is not null, $"the run launched {string.Join(' ', request.Arguments)}, which it should not");
            return new ChildProcessResult(exit.Value, string.Empty, "Unhandled exception: boom\n", TimedOut: false);
        }
    }
}
