using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Report;

namespace MmoEngine.SimCore.Vehicles.Tests.Selection;

/// <summary>
/// The selection report's validator (FR-018, SC-001; specs/016-vehicle-physics-selection/contracts/selection-report.md,
/// Fields, Statuses and "What <c>validate-report</c> checks"; tasks.md T089, T094). FR-018: the report holds one status
/// per candidate and build mode, and one result per required build of that mode. SC-001's half that a report can hold:
/// every required build's result names the streams compared on it (<c>streams: {named, generated}</c>), and every
/// candidate and fixture has exactly one check verdict per US1 scenario 1 to 12. The US2 Independent Test's report half:
/// "Its report must hold one status for each candidate and build mode, from FR-037's table [...], each with its reason
/// codes. It must also hold one result for each required build of that mode: Match, Diverged or NotRun."
/// </summary>
/// <remarks>
/// <para>
/// The valid report is built here, in code (<see cref="ValidReport"/>), with the contract's fields and the shapes of its
/// example: the three candidates <c>bepu</c> (Diverged in <c>interp-prebuilt</c>, Qualified in <c>interp-relinked</c>,
/// NotBuilt in <c>aot</c> by a failed AOT publish), <c>jolt</c> (Qualified everywhere, with a boundary component and the
/// parallel-phase evidence made, <c>documented</c> false as research R27 has it) and <c>rapier</c> (NotTested everywhere,
/// <c>FitCheckFailed</c> <c>{criterion: "c"}</c> then <c>LicenseNotAllowed</c> foldhash, its checks <c>NotRun</c>, its builds
/// <c>BuildNotRun</c>, its parallel-phase evidence <c>documented</c> with R27's citation and not made); the fixtures
/// <c>fixture</c> (Qualified) and <c>fixture-perturbed</c> (Diverged, <c>RecordDiverged</c> at step 15 on every required
/// build); and two <c>fixtureInputs</c>, <c>browser-perturb-step-15</c> and <c>license-gpl-transitive</c>. Its numbers and
/// fingerprints are placeholders that are only consistent with each other; the validator never reads the repository.
/// tasks.md T104 adds the measurement members whose rules T106 adds (contracts/selection-report.md, Fields and
/// Measurements; FR-023, FR-024): <c>server</c>, <c>label: "measurement"</c> with one benchmark per vehicle count 1, 16, 64
/// and 256, Bepu's with its <c>vectorPin</c>, and null for Rapier, whose builds did not run, as the committed decision
/// fixture reports have it, beside its <c>serverReason</c> (null beside a measured <c>server</c>; Phase 6 review); and
/// <c>browser[]</c>, one entry per mode in mode order, either produced (its <c>download</c>
/// raw, Brotli and gzip bytes, its <c>startup</c> over 10 cold starts, and its <c>stepCost</c> in <c>chromium-worker</c> and
/// <c>node</c> at 1, 16 and 64 vehicles) or unmeasured (<c>produced</c> false with its <c>reason</c>, <c>download</c> and
/// <c>startup</c> null and <c>stepCost</c> empty: Bepu's <c>aot</c>, whose host publish failed, and Rapier's every mode).
/// tasks.md T113 adds <c>divergence[]</c> with its rules (contracts/selection-report.md, Fields and What
/// <c>validate-report</c> checks; US5): Bepu's holds four results, three in <c>interp-prebuilt</c> (one with no error, one
/// within bounds with a maximum at a step and vehicle in every quantity, one beyond bounds) and one in
/// <c>interp-relinked</c>, far fewer than the 64 streams each build compared, which is valid, since the decision rule
/// reads a build or stream with no result as not within bounds; <c>fixture-perturbed</c>'s holds one result with no error;
/// every other entry's is empty.
/// </para>
/// <para>
/// The API these tests call beyond the contract, settled here (tasks.md T089, T094): in
/// <c>MmoEngine.SimCore.Vehicles.Selection.Report</c>, <c>SelectionReportValidator.ValidateUtf8(ReadOnlySpan&lt;byte&gt;)</c>
/// returns the problems as <c>path: problem</c> lines in document order, an empty list for a valid report, as 015's
/// <c>MeasurementReportValidator.ValidateUtf8</c> does; and <c>simcore vehicles select validate-report &lt;file&gt;</c>
/// prints exactly those lines on stdout, one per problem, and exits 0 valid, 1 invalid (malformed JSON included, as
/// <c>$: is not valid JSON (…)</c>) and 2 when the file cannot be read or holds more than 16 MiB, with nothing on stdout.
/// </para>
/// <para>
/// Paths use 015's validator syntax: dot-separated member names and <c>[i]</c> indexes from the report's root, for
/// example <c>candidates[1].statuses[0].builds[2]</c>. Problems follow 015's wording (<c>is required</c>,
/// <c>is &lt;value&gt;; must be …</c>, <c>has no …</c>) and the contract's two examples
/// (<c>candidates[i].checks: missing US1.n</c>, <c>candidates[i].license.server: missing boundary</c>). A defect row asserts
/// that its line is among the problems: one defect can break a second rule (a candidate removed is also a candidate out
/// of place), and the valid report shows that no rule fires without a defect. Every report is written into its own
/// <see cref="TempDirectories"/> directory and the CLI runs in process; nothing is written under <c>simcore/</c>.
/// </para>
/// <para>
/// The measurement problems, settled here (tasks.md T104, for T106): a benchmark missing from <c>server.vehicleCounts</c>
/// is <c>&lt;path&gt;.server.vehicleCounts: has no benchmark at &lt;n&gt; vehicle(s)</c>; a mode missing from
/// <c>browser[]</c> is <c>&lt;path&gt;.browser: has no &lt;mode&gt; entry</c>; a produced mode without its <c>download</c>
/// or <c>startup</c> is <c>&lt;entry&gt;.download: is required when produced is true</c>; an unmeasured one without its
/// reason is <c>&lt;entry&gt;.reason: is required when produced is false</c>, as <c>parallelEvidence</c>'s <c>made</c>
/// rules read; a cost missing from a produced mode's <c>stepCost</c> is <c>&lt;entry&gt;.stepCost: has no &lt;runtime&gt;
/// cost at &lt;n&gt; vehicle(s)</c>; <c>startup.coldStarts</c> other than 10 is <c>is &lt;value&gt;; must be 10</c>; a
/// missing member is <c>is required</c>; and a cost or byte count below 0 is <c>&lt;path&gt;: is &lt;value&gt;; must be at
/// least 0</c> (contracts/selection-report.md, What <c>validate-report</c> checks).
/// </para>
/// </remarks>
public sealed partial class SelectionReportValidatorTests
{
    private const string BepuFingerprint = "eb60ee52c10d1405";
    private const string JoltFingerprint = "c0ffee0123456789";
    private const string RapierFingerprint = "5a1e0f3c9d2b4e67";
    private const string FixtureFingerprint = "0f1e2d3c4b5a6978";
    private const string VehicleConfigHash = "9a0b1c2d3e4f5061";
    private const string SelectionConfigHash = "3c1f0e9a7b2d4856";
    private const string VectorPin = "DOTNET_PreferredVectorBitWidth=128";
    private const string VectorPinEffect = "DOTNET_PreferredVectorBitWidth=128: every vector in the server process is 128 bits wide, the core's and every other library's included (research R8)";
    private const string NotBuiltYet = "the parallel-phase evidence run is not built yet";
    private const string RapierNotTested = "rapier is NotTested in every mode: its fit check failed criterion (c)";
    private const string BepuAotFailed = "its browser-host aot build failed";
    private const string JoltNotMeasured = "measure-vehicles: the chromium-worker step-cost run exited 1 before its first timed step";
    private const string JoltServerNotMeasured = "server benchmarks: the jolt benchmark process exited 134 before its first result";

    /// <summary>
    /// The start of the parse error <c>simcore</c> logs for a command, option or value it does not know (015's CLI,
    /// System.CommandLine's text), which also exits 2 and names every unknown token, the file's path included.
    /// </summary>
    private const string UnknownArgument = "Unrecognized command or argument";

    /// <summary>The report's size limit: 16 MiB (contracts/selection-report.md, What <c>validate-report</c> checks).</summary>
    private const int MaxReportBytes = 16 * 1024 * 1024;

    /// <summary>Writes strings with only the escapes JSON requires, so a value a problem line quotes reads as written.</summary>
    private static readonly JsonSerializerOptions Output = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The three build modes, in the report's order (FR-018).</summary>
    private static readonly string[] Modes = ["interp-prebuilt", "interp-relinked", "aot"];

    /// <summary>The required builds of each mode, in order (FR-018; contracts/vehicles-cli.md#build-names).</summary>
    private static readonly Dictionary<string, string[]> RequiredBuilds = new(StringComparer.Ordinal)
    {
        ["interp-prebuilt"] = ["node-interp", "node-interp-nojit", "chromium-worker"],
        ["interp-relinked"] = ["node-interp-relinked", "node-interp-relinked-nojit", "chromium-worker-relinked"],
        ["aot"] = ["node-aot", "chromium-worker-aot"],
    };

    /// <summary>The report's <c>checks[]</c> scenarios, in order: US1 scenarios 1 to 12.</summary>
    private static readonly string[] Scenarios = [.. Enumerable.Range(1, 12).Select(n => $"US1.{n}")];

    /// <summary>
    /// A measured <c>server</c>'s benchmarks, one per vehicle count of FR-023 in order (1, 16, 64, 256): the mean and p99 of
    /// one world step and of one vehicle step, in nanoseconds (contracts/selection-report.md, Example).
    /// </summary>
    private static readonly ServerBenchmark[] ServerBenchmarks =
    [
        new(1, 9800, 14700, 9800, 14700),
        new(16, 61250, 91875, 3828, 5742),
        new(64, 228500, 342750, 3570, 5355),
        new(256, 905000, 1357500, 3535, 5302),
    ];

    /// <summary>
    /// A produced mode's <c>stepCost[]</c>, one per runtime and vehicle count of FR-024 (<c>chromium-worker</c> then
    /// <c>node</c>, each at 1, 16 and 64 vehicles), in microseconds with at most three decimals.
    /// </summary>
    private static readonly StepCost[] StepCosts =
    [
        new("chromium-worker", 1, 36.5m, 68.438m),
        new("chromium-worker", 16, 346.75m, 650.156m),
        new("chromium-worker", 64, 1140.625m, 2138.672m),
        new("node", 1, 31.938m, 59.883m),
        new("node", 16, 303.406m, 568.887m),
        new("node", 64, 998.047m, 1871.338m),
    ];

    /// <summary>
    /// One missing measurement per row of tasks.md T104 (US4 scenario 5, FR-023, FR-024): the change made to
    /// <see cref="ValidReport"/> and every <c>path: problem</c> line it must give. <c>candidates[1]</c> is Jolt, measured in
    /// every mode (its <c>browser[0]</c> is <c>interp-prebuilt</c>, <c>[1]</c> <c>interp-relinked</c>, <c>[2]</c>
    /// <c>aot</c>); <c>candidates[0].browser[2]</c> is Bepu's <c>aot</c>, unmeasured with its reason.
    /// </summary>
    private static readonly Dictionary<string, MeasurementDefect> MissingMeasurements = new(StringComparer.Ordinal)
    {
        // The server benchmarks at 1, 16, 64 and 256 vehicles (FR-023), for every candidate and fixture measured.
        ["server-without-1-vehicle"] = new(
            r => RemoveEntries(r, "candidates[1].server.vehicleCounts", e => WholeNumber(e, "vehicles") == 1),
            ["candidates[1].server.vehicleCounts: has no benchmark at 1 vehicle"]),
        ["server-without-16-vehicles"] = new(
            r => RemoveEntries(r, "candidates[0].server.vehicleCounts", e => WholeNumber(e, "vehicles") == 16),
            ["candidates[0].server.vehicleCounts: has no benchmark at 16 vehicles"]),
        ["server-without-64-vehicles"] = new(
            r => RemoveEntries(r, "fixtures[0].server.vehicleCounts", e => WholeNumber(e, "vehicles") == 64),
            ["fixtures[0].server.vehicleCounts: has no benchmark at 64 vehicles"]),
        ["server-without-256-vehicles"] = new(
            r => RemoveEntries(r, "candidates[1].server.vehicleCounts", e => WholeNumber(e, "vehicles") == 256),
            ["candidates[1].server.vehicleCounts: has no benchmark at 256 vehicles"]),

        // A candidate whose server benchmarks did not run is named with its reason (FR-024): a null server without its
        // serverReason, or with that member null or absent, fails (contracts/selection-report.md, Fields: serverReason).
        ["server-null-without-a-reason"] = new(
            r => Set(r, "candidates[1].server", null),
            ["candidates[1].serverReason: is required when server is null"]),
        ["server-null-with-a-null-reason"] = new(
            r => Set(r, "candidates[2].serverReason", null),
            ["candidates[2].serverReason: is required when server is null"]),
        ["server-null-with-a-blank-reason"] = new(
            r => Set(r, "candidates[2].serverReason", " "),
            ["candidates[2].serverReason: is required when server is null"]),
        ["server-null-without-its-reason-member"] = new(
            r => Remove(r, "candidates[2].serverReason"),
            ["candidates[2].serverReason: is required"]),

        // A mode's browser entry missing: no entry at all, which names no reason, or produced true without its numbers.
        ["browser-mode-missing"] = new(
            r => RemoveEntries(r, "candidates[1].browser", e => StringOf(e, "mode") == "aot"),
            ["candidates[1].browser: has no aot entry"]),
        ["candidate-with-no-browser-entry"] = new(
            r => Set(r, "candidates[1].browser", new JsonArray()),
            ["candidates[1].browser: has no interp-prebuilt entry", "candidates[1].browser: has no interp-relinked entry", "candidates[1].browser: has no aot entry"]),
        ["candidate-without-browser"] = new(
            r => Remove(r, "candidates[1].browser"),
            ["candidates[1].browser: is required"]),
        ["fixture-without-browser"] = new(
            r => Remove(r, "fixtures[0].browser"),
            ["fixtures[0].browser: is required"]),
        ["produced-without-its-download"] = new(
            r => Set(r, "candidates[1].browser[1].download", null),
            ["candidates[1].browser[1].download: is required when produced is true"]),
        ["produced-without-its-startup"] = new(
            r => Set(r, "candidates[1].browser[1].startup", null),
            ["candidates[1].browser[1].startup: is required when produced is true"]),
        ["produced-without-its-step-costs"] = new(
            r => Set(r, "candidates[1].browser[1].stepCost", new JsonArray()),
            [.. StepCosts.Select(cost => $"candidates[1].browser[1].stepCost: has no {cost.Runtime} cost at {Vehicles(cost.Vehicles)}")]),

        // An unmeasured mode is named with its reason (FR-024): produced false without one fails.
        ["unmeasured-with-a-null-reason"] = new(
            r => Set(r, "candidates[0].browser[2].reason", null),
            ["candidates[0].browser[2].reason: is required when produced is false"]),
        ["unmeasured-without-a-reason"] = new(
            r => Remove(r, "candidates[0].browser[2].reason"),
            ["candidates[0].browser[2].reason: is required when produced is false"]),

        // A step cost missing a runtime (node, chromium-worker) or a vehicle count (1, 16, 64).
        ["step-cost-without-node"] = new(
            r => RemoveEntries(r, "candidates[1].browser[0].stepCost", e => StringOf(e, "runtime") == "node"),
            ["candidates[1].browser[0].stepCost: has no node cost at 1 vehicle", "candidates[1].browser[0].stepCost: has no node cost at 16 vehicles", "candidates[1].browser[0].stepCost: has no node cost at 64 vehicles"]),
        ["step-cost-without-chromium-worker"] = new(
            r => RemoveEntries(r, "candidates[1].browser[0].stepCost", e => StringOf(e, "runtime") == "chromium-worker"),
            ["candidates[1].browser[0].stepCost: has no chromium-worker cost at 1 vehicle", "candidates[1].browser[0].stepCost: has no chromium-worker cost at 16 vehicles", "candidates[1].browser[0].stepCost: has no chromium-worker cost at 64 vehicles"]),
        ["step-cost-without-1-vehicle"] = new(
            r => RemoveEntries(r, "candidates[1].browser[0].stepCost", e => WholeNumber(e, "vehicles") == 1),
            ["candidates[1].browser[0].stepCost: has no chromium-worker cost at 1 vehicle", "candidates[1].browser[0].stepCost: has no node cost at 1 vehicle"]),
        ["step-cost-without-16-vehicles"] = new(
            r => RemoveEntries(r, "candidates[1].browser[0].stepCost", e => WholeNumber(e, "vehicles") == 16),
            ["candidates[1].browser[0].stepCost: has no chromium-worker cost at 16 vehicles", "candidates[1].browser[0].stepCost: has no node cost at 16 vehicles"]),
        ["step-cost-without-64-vehicles"] = new(
            r => RemoveEntries(r, "candidates[1].browser[0].stepCost", e => WholeNumber(e, "vehicles") == 64),
            ["candidates[1].browser[0].stepCost: has no chromium-worker cost at 64 vehicles", "candidates[1].browser[0].stepCost: has no node cost at 64 vehicles"]),

        // Startup over exactly 10 cold starts.
        ["startup-without-cold-starts"] = new(
            r => Remove(r, "candidates[1].browser[0].startup.coldStarts"),
            ["candidates[1].browser[0].startup.coldStarts: is required"]),
        ["startup-over-9-cold-starts"] = new(
            r => Set(r, "candidates[1].browser[0].startup.coldStarts", 9),
            ["candidates[1].browser[0].startup.coldStarts: is 9; must be 10"]),

        // The download added: raw, Brotli and gzip bytes.
        ["download-without-raw-bytes"] = new(
            r => Remove(r, "candidates[1].browser[0].download.rawBytes"),
            ["candidates[1].browser[0].download.rawBytes: is required"]),
        ["download-without-brotli-bytes"] = new(
            r => Remove(r, "candidates[1].browser[0].download.brotliBytes"),
            ["candidates[1].browser[0].download.brotliBytes: is required"]),
        ["download-without-gzip-bytes"] = new(
            r => Remove(r, "candidates[1].browser[0].download.gzipBytes"),
            ["candidates[1].browser[0].download.gzipBytes: is required"]),

        // Every measurement labelled with the runner class, the build mode and the engine identity.
        ["measurement-without-its-runner-class"] = new(r => Remove(r, "runnerClass"), ["runnerClass: is required"]),
        ["measurement-without-its-build-mode"] = new(
            r => Remove(r, "candidates[1].browser[0].mode"),
            ["candidates[1].browser[0].mode: is required"]),
        ["measurement-without-its-engine-identity"] = new(r => Remove(r, "candidates[1].identity"), ["candidates[1].identity: is required"]),
    };

    /// <summary>
    /// One measurement below 0 per row of tasks.md T104 and contracts/selection-report.md's rule "every <c>browser[]</c>
    /// measurement a produced mode gives at least 0": the change made to <see cref="ValidReport"/> and the line it gives.
    /// </summary>
    private static readonly Dictionary<string, MeasurementDefect> NegativeMeasurements = new(StringComparer.Ordinal)
    {
        ["step-cost-mean-micros"] = new(
            r => Set(r, "candidates[1].browser[0].stepCost[0].meanMicros", -36.5m),
            ["candidates[1].browser[0].stepCost[0].meanMicros: is -36.5; must be at least 0"]),
        ["step-cost-p99-micros"] = new(
            r => Set(r, "candidates[1].browser[1].stepCost[4].p99Micros", -0.125m),
            ["candidates[1].browser[1].stepCost[4].p99Micros: is -0.125; must be at least 0"]),
        ["download-brotli-bytes"] = new(
            r => Set(r, "candidates[1].browser[2].download.brotliBytes", -1),
            ["candidates[1].browser[2].download.brotliBytes: is -1; must be at least 0"]),
        ["download-raw-bytes"] = new(
            r => Set(r, "fixtures[0].browser[0].download.rawBytes", -1),
            ["fixtures[0].browser[0].download.rawBytes: is -1; must be at least 0"]),
        ["download-gzip-bytes"] = new(
            r => Set(r, "candidates[0].browser[1].download.gzipBytes", -1),
            ["candidates[0].browser[1].download.gzipBytes: is -1; must be at least 0"]),
        ["startup-median-ms"] = new(
            r => Set(r, "candidates[1].browser[0].startup.totalMs.median", -1),
            ["candidates[1].browser[0].startup.totalMs.median: is -1; must be at least 0"]),
        ["startup-p90-ms"] = new(
            r => Set(r, "fixtures[1].browser[2].startup.totalMs.p90", -0.5m),
            ["fixtures[1].browser[2].startup.totalMs.p90: is -0.5; must be at least 0"]),
        ["server-world-step-mean-ns"] = new(
            r => Set(r, "candidates[1].server.vehicleCounts[0].worldStep.meanNs", -1),
            ["candidates[1].server.vehicleCounts[0].worldStep.meanNs: is -1; must be at least 0"]),
        ["server-vehicle-step-p99-ns"] = new(
            r => Set(r, "fixtures[0].server.vehicleCounts[3].vehicleStep.p99Ns", -1),
            ["fixtures[0].server.vehicleCounts[3].vehicleStep.p99Ns: is -1; must be at least 0"]),
        ["step-cost-below-the-decimal-range"] = new(
            r => Set(r, "candidates[1].browser[2].stepCost[1].meanMicros", JsonNode.Parse("-1e30")),
            ["candidates[1].browser[2].stepCost[1].meanMicros: is -1e30; must be at least 0"]),
    };

    /// <summary>
    /// One defect per measurement rule of contracts/selection-report.md's "What <c>validate-report</c> checks" beyond the
    /// missing measurements and the values below 0 (tasks.md T106; the contract's Tests: "one Theory row per rule failing on
    /// a fixture with that defect"): every measurement member present with its type, every enumerated value known, each
    /// vehicle count, runtime and mode once and in order, <c>label: "measurement"</c>, Bepu's <c>server.vectorPin</c> and no
    /// other entry's, a null <c>serverReason</c> beside a measured <c>server</c>, a produced mode's <c>stepCost</c> present,
    /// and an unmeasured mode with no measurement beside its reason. The change made to <see cref="ValidReport"/> and every
    /// <c>path: problem</c> line it gives.
    /// </summary>
    private static readonly Dictionary<string, MeasurementDefect> MeasurementRules = new(StringComparer.Ordinal)
    {
        // server: present, null or an object; one that is an object is labelled "measurement" and has no serverReason.
        ["server-absent"] = new(r => Remove(r, "candidates[1].server"), ["candidates[1].server: is required"]),
        ["server-not-an-object"] = new(r => Set(r, "candidates[1].server", "measured"), ["candidates[1].server: must be an object or null"]),
        ["server-labelled-benchmark"] = new(
            r => Set(r, "candidates[1].server.label", "benchmark"),
            ["candidates[1].server.label: is \"benchmark\"; must be \"measurement\""]),
        ["server-measured-with-a-reason"] = new(
            r => Set(r, "candidates[1].serverReason", JoltServerNotMeasured),
            ["candidates[1].serverReason: must be null when server is measured"]),

        // Bepu's server measured under its vector pin (US4 scenario 1, research R8), and no other entry's.
        ["bepu-server-without-its-vector-pin"] = new(
            r => Remove(r, "candidates[0].server.vectorPin"),
            ["candidates[0].server.vectorPin: is required for bepu"]),
        ["bepu-server-with-a-null-vector-pin"] = new(
            r => Set(r, "candidates[0].server.vectorPin", null),
            ["candidates[0].server.vectorPin: is required for bepu"]),
        ["bepu-server-with-a-blank-vector-pin"] = new(
            r => Set(r, "candidates[0].server.vectorPin", " "),
            ["candidates[0].server.vectorPin: is \" \"; must be the pin the benchmarks ran with"]),
        ["jolt-server-with-a-vector-pin"] = new(
            r => Set(r, "candidates[1].server.vectorPin", VectorPin),
            [$"candidates[1].server.vectorPin: is \"{VectorPin}\"; must be absent or null for jolt"]),
        ["fixture-server-with-a-vector-pin"] = new(
            r => Set(r, "fixtures[0].server.vectorPin", VectorPin),
            [$"fixtures[0].server.vectorPin: is \"{VectorPin}\"; must be absent or null for fixture"]),

        // The server benchmarks: only the vehicle counts 1, 16, 64 and 256, each once.
        ["benchmark-twice"] = new(
            r => Node(r, "candidates[1].server.vehicleCounts").AsArray().Insert(2, Node(r, "candidates[1].server.vehicleCounts[1]").DeepClone()),
            ["candidates[1].server.vehicleCounts: holds benchmark at 16 vehicles twice"]),
        ["benchmark-at-32-vehicles"] = new(
            r => Set(r, "candidates[1].server.vehicleCounts[1].vehicles", 32),
            ["candidates[1].server.vehicleCounts[1].vehicles: is 32; must be 1, 16, 64 or 256", "candidates[1].server.vehicleCounts: has no benchmark at 16 vehicles"]),

        // browser[]: an array of the three modes, each once and in mode order, each with its mode and produced.
        ["browser-not-an-array"] = new(r => Set(r, "candidates[1].browser", "measured"), ["candidates[1].browser: must be an array"]),
        ["browser-modes-out-of-order"] = new(
            r => Swap(r, "candidates[1].browser", 0, 1),
            ["candidates[1].browser: interp-relinked comes before interp-prebuilt"]),
        ["browser-mode-twice"] = new(
            r => Node(r, "candidates[1].browser").AsArray().Insert(1, Node(r, "candidates[1].browser[0]").DeepClone()),
            ["candidates[1].browser: holds interp-prebuilt twice"]),
        ["browser-unknown-mode"] = new(
            r => Set(r, "candidates[1].browser[2].mode", "interp"),
            ["candidates[1].browser[2].mode: is \"interp\"; must be interp-prebuilt, interp-relinked or aot", "candidates[1].browser: has no aot entry"]),
        ["browser-without-produced"] = new(
            r => Remove(r, "candidates[1].browser[0].produced"),
            ["candidates[1].browser[0].produced: is required"]),

        // A produced mode's stepCost[]: present, only the runtimes chromium-worker and node and the counts 1, 16 and 64, each once.
        ["produced-with-a-null-step-cost"] = new(
            r => Set(r, "candidates[1].browser[1].stepCost", null),
            ["candidates[1].browser[1].stepCost: is required when produced is true"]),
        ["step-cost-unknown-runtime"] = new(
            r => Set(r, "candidates[1].browser[0].stepCost[0].runtime", "firefox"),
            ["candidates[1].browser[0].stepCost[0].runtime: is \"firefox\"; must be chromium-worker or node", "candidates[1].browser[0].stepCost: has no chromium-worker cost at 1 vehicle"]),
        ["step-cost-at-256-vehicles"] = new(
            r => Set(r, "candidates[1].browser[0].stepCost[5].vehicles", 256),
            ["candidates[1].browser[0].stepCost[5].vehicles: is 256; must be 1, 16 or 64", "candidates[1].browser[0].stepCost: has no node cost at 64 vehicles"]),
        ["step-cost-twice"] = new(
            r => Node(r, "candidates[1].browser[0].stepCost").AsArray().Add(Node(r, "candidates[1].browser[0].stepCost[3]").DeepClone()),
            ["candidates[1].browser[0].stepCost: holds node cost at 1 vehicle twice"]),

        // An unmeasured mode holds its reason and no measurement: download and startup null, stepCost empty or null.
        ["unmeasured-with-a-download"] = new(
            r => Set(r, "candidates[0].browser[2].download", Node(r, "candidates[0].browser[0].download").DeepClone()),
            ["candidates[0].browser[2].download: must be null when produced is false"]),
        ["unmeasured-with-a-startup"] = new(
            r => Set(r, "candidates[0].browser[2].startup", Node(r, "candidates[0].browser[0].startup").DeepClone()),
            ["candidates[0].browser[2].startup: must be null when produced is false"]),
        ["unmeasured-with-a-step-cost"] = new(
            r => Set(r, "candidates[0].browser[2].stepCost", Node(r, "candidates[0].browser[0].stepCost").DeepClone()),
            ["candidates[0].browser[2].stepCost: must be empty or null when produced is false"]),

        // Every member of a browser[] entry present (Phase 6 review): an unmeasured mode's download, startup and stepCost,
        // and a produced mode's reason, which is null.
        ["unmeasured-without-its-download-member"] = new(
            r => Remove(r, "candidates[0].browser[2].download"),
            ["candidates[0].browser[2].download: is required"]),
        ["unmeasured-without-its-startup-member"] = new(
            r => Remove(r, "candidates[0].browser[2].startup"),
            ["candidates[0].browser[2].startup: is required"]),
        ["unmeasured-without-its-step-cost-member"] = new(
            r => Remove(r, "candidates[0].browser[2].stepCost"),
            ["candidates[0].browser[2].stepCost: is required"]),
        ["produced-without-its-reason-member"] = new(
            r => Remove(r, "candidates[1].browser[0].reason"),
            ["candidates[1].browser[0].reason: is required"]),
        ["produced-with-a-reason"] = new(
            r => Set(r, "candidates[1].browser[0].reason", JoltNotMeasured),
            ["candidates[1].browser[0].reason: must be null when produced is true"]),

        // A step cost has at most three decimals (Fields: "meanMicros and p99Micros with three decimals"; Phase 6 review).
        ["step-cost-mean-with-five-decimals"] = new(
            r => Set(r, "candidates[1].browser[0].stepCost[0].meanMicros", 12.34567m),
            ["candidates[1].browser[0].stepCost[0].meanMicros: is 12.34567; must have at most three decimals"]),
        ["step-cost-p99-with-four-decimals"] = new(
            r => Set(r, "candidates[1].browser[1].stepCost[4].p99Micros", 77.5004m),
            ["candidates[1].browser[1].stepCost[4].p99Micros: is 77.5004; must have at most three decimals"]),

        // allocation (phase 6, FR-025): null, or {bytesPer1000Steps} at least 0, or {bytesPer1000Steps: null, reason}.
        ["allocation-not-an-object"] = new(
            r => Set(r, "candidates[1].allocation", 0),
            ["candidates[1].allocation: must be an object or null"]),
        ["allocation-without-its-count"] = new(
            r => Remove(r, "candidates[1].allocation.bytesPer1000Steps"),
            ["candidates[1].allocation.bytesPer1000Steps: is required"]),
        ["allocation-below-0"] = new(
            r => Set(r, "candidates[1].allocation.bytesPer1000Steps", -1),
            ["candidates[1].allocation.bytesPer1000Steps: is -1; must be at least 0, or null with a reason"]),
        ["allocation-null-without-a-reason"] = new(
            r => Remove(r, "candidates[0].allocation.reason"),
            ["candidates[0].allocation.reason: is required"]),
        ["allocation-null-with-an-empty-reason"] = new(
            r => Set(r, "candidates[0].allocation.reason", string.Empty),
            ["candidates[0].allocation.reason: is \"\"; must not be empty"]),

        // Every measurement a number System.Decimal holds, since the decision rule reads them as System.Decimal (research
        // R25), and every download size a whole number (Phase 6 review): a JSON number above decimal.MaxValue, 1e400 among
        // them, which is not even a finite double, and a byte count with a fraction.
        ["step-cost-above-the-decimal-range"] = new(
            r => Set(r, "candidates[1].browser[0].stepCost[0].meanMicros", JsonNode.Parse("1e30")),
            [$"candidates[1].browser[0].stepCost[0].meanMicros: is 1e30; must be at most {DecimalMaxValue}"]),
        ["step-cost-not-a-finite-number"] = new(
            r => Set(r, "candidates[1].browser[1].stepCost[4].p99Micros", JsonNode.Parse("1e400")),
            [$"candidates[1].browser[1].stepCost[4].p99Micros: is 1e400; must be at most {DecimalMaxValue}"]),
        ["download-bytes-above-the-decimal-range"] = new(
            r => Set(r, "candidates[1].browser[2].download.brotliBytes", JsonNode.Parse("1e30")),
            [$"candidates[1].browser[2].download.brotliBytes: is 1e30; must be at most {DecimalMaxValue}"]),
        ["download-bytes-with-a-fraction"] = new(
            r => Set(r, "candidates[1].browser[0].download.rawBytes", 1.5m),
            ["candidates[1].browser[0].download.rawBytes: is 1.5; must be a whole number"]),
        ["startup-above-the-decimal-range"] = new(
            r => Set(r, "fixtures[0].browser[1].startup.totalMs.median", JsonNode.Parse("79228162514264337593543950336")),
            [$"fixtures[0].browser[1].startup.totalMs.median: is 79228162514264337593543950336; must be at most {DecimalMaxValue}"]),
        ["server-step-time-not-a-finite-number"] = new(
            r => Set(r, "candidates[0].server.vehicleCounts[2].worldStep.meanNs", JsonNode.Parse("1e400")),
            [$"candidates[0].server.vehicleCounts[2].worldStep.meanNs: is 1e400; must be at most {DecimalMaxValue}"]),
    };

    /// <summary>System.Decimal's largest value, the largest measurement the decision rule can read (research R25).</summary>
    private const string DecimalMaxValue = "79228162514264337593543950335";

    /// <summary>
    /// A passing check per US1 scenario 1 to 12: its stream and its measured values and bounds under the contract's names
    /// (contracts/selection-report.md#check-values).
    /// </summary>
    private static readonly PassingCheck[] PassingValues =
    [
        new("US1.1", "flat-accel-30hz", [("fractionOfTopSpeed", 0.998), ("overshootFraction", 0.0), ("maxTiltDeg", 1.5), ("wheelsInContact", 4.0)], [("minFractionOfTopSpeed", 0.95), ("maxOvershootFraction", 0.02), ("maxTiltDeg", 10.0), ("minWheelsInContact", 4.0)]),
        new("US1.2", "brake-to-stop", [("distanceFraction", 1.0625), ("speedAtRest", 0.0), ("maxTiltDeg", 2.25)], [("maxDistanceFraction", 1.2), ("restSpeed", 0.1), ("maxTiltDeg", 10.0)]),
        new("US1.3", "turning-circle", [("headingChangeDeg", 362.5), ("headingReversals", 0.0), ("maxSpeedError", 0.125), ("radiusError", 0.0625)], [("minHeadingChangeDeg", 360.0), ("maxHeadingReversals", 0.0), ("speedBand", 0.5), ("maxRadiusError", 0.35)]),
        new("US1.4", "rolling-terrain", [("maxPenetration", 0.00390625), ("finalTiltDeg", 3.5)], [("contactTolerance", 0.03), ("maxTiltDeg", 10.0)]),
        new("US1.5", "ramp-jump", [("lipAirborneOffsetSteps", 2.0), ("landingPenetration", 0.0078125), ("settleSteps", 12.0), ("landingPastLipMetres", 6.5), ("airbornePhases", 1.0), ("landings", 1.0)], [("lipAirborneWithinSteps", 3.0), ("contactTolerance", 0.03), ("maxSettleSteps", 30.0), ("minAirbornePhases", 1.0), ("minLandings", 1.0)]),
        new("US1.6", "collide-head-on", [("contactEventOffsetSteps", 0.0), ("maxPenetration", 0.0078125), ("closingSpeedFraction", 0.0), ("contactPairs", 1.0)], [("contactEventOffsetSteps", 0.0), ("contactTolerance", 0.03), ("maxClosingSpeedFraction", 0.05), ("minContactPairs", 1.0)]),
        new("US1.7", "thin-wall", [("maxPastFarFace", 0.0)], [("maxPastFarFace", 0.0)]),
        new("US1.8", "flat-accel-30hz", [("differingSteps", 0.0), ("processes", 2.0)], [("maxDifferingSteps", 0.0)]),
        new("US1.9", "flat-accel-30hz", [("differingSteps", 0.0)], [("maxDifferingSteps", 0.0)]),
        new("US1.10", "rejected-commands", [("differingSteps", 0.0)], [("maxDifferingSteps", 0.0)]),
        new("US1.11", "rejected-commands", [("differingSteps", 0.0)], [("maxDifferingSteps", 0.0)]),
        new("US1.12", "steady-8", [("lockCalls", 0.0)], [("maxLockCalls", 0.0)]),
    ];

    /// <summary>
    /// One defect per <c>divergence[]</c> rule of contracts/selection-report.md's "What <c>validate-report</c> checks"
    /// (tasks.md T113): the member present on every candidate and fixture, an array of objects; each result's <c>mode</c>
    /// known and its <c>build</c> required in it; a non-empty <c>stream</c>; a positive whole <c>windowSteps</c>; each
    /// quantity present, its <c>max</c> and <c>p99</c> present, finite and at least 0, <c>p99</c> at most <c>max</c>, and
    /// its <c>step</c> and <c>vehicle</c> present, whole numbers from 0 to 4294967295 beside a maximum above 0 and null
    /// beside one of 0; a known <c>verdict</c>; each mode, build and stream once; and no build with results on more streams
    /// than its status compared. The change made to <see cref="ValidReport"/> and the <c>path: problem</c> line it must give.
    /// </summary>
    private static readonly Dictionary<string, Defect> DivergenceRules = new(StringComparer.Ordinal)
    {
        ["divergence-absent"] = new(r => Remove(r, "candidates[0].divergence"), "candidates[0].divergence: is required"),
        ["divergence-absent-from-a-fixture"] = new(r => Remove(r, "fixtures[0].divergence"), "fixtures[0].divergence: is required"),
        ["divergence-not-an-array"] = new(r => Set(r, "candidates[0].divergence", "none"), "candidates[0].divergence: must be an array"),
        ["result-not-an-object"] = new(r => Set(r, "candidates[0].divergence[0]", 1), "candidates[0].divergence[0]: must be an object"),
        ["unknown-mode"] = new(
            r => Set(r, "candidates[0].divergence[0].mode", "interp"),
            "candidates[0].divergence[0].mode: is \"interp\"; must be interp-prebuilt, interp-relinked or aot"),
        ["build-of-another-mode"] = new(
            r => Set(r, "candidates[0].divergence[1].build", "node-aot"),
            "candidates[0].divergence[1].build: is \"node-aot\"; must be node-interp, node-interp-nojit or chromium-worker"),
        ["stream-empty"] = new(r => Set(r, "candidates[0].divergence[1].stream", string.Empty), "candidates[0].divergence[1].stream: is \"\"; must not be empty"),
        ["window-steps-zero"] = new(r => Set(r, "candidates[0].divergence[1].windowSteps", 0), "candidates[0].divergence[1].windowSteps: is 0; must be a positive whole number"),
        ["window-steps-not-whole"] = new(r => Set(r, "candidates[0].divergence[1].windowSteps", 1.5), "candidates[0].divergence[1].windowSteps: is 1.5; must be a positive whole number"),
        ["quantity-absent"] = new(r => Remove(r, "candidates[0].divergence[1].orientation"), "candidates[0].divergence[1].orientation: is required"),
        ["max-below-0"] = new(
            r => Set(r, "candidates[0].divergence[1].position.max", -0.031),
            "candidates[0].divergence[1].position.max: is -0.031; must be a finite number at least 0"),
        ["max-not-finite"] = new(
            r => Set(r, "candidates[0].divergence[1].position.max", JsonNode.Parse("1e400")),
            "candidates[0].divergence[1].position.max: is 1e400; must be a finite number at least 0"),
        ["p99-absent"] = new(r => Remove(r, "candidates[0].divergence[1].linearVelocity.p99"), "candidates[0].divergence[1].linearVelocity.p99: is required"),
        ["p99-above-max"] = new(
            r => Set(r, "candidates[0].divergence[1].position.p99", 0.05),
            "candidates[0].divergence[1].position.p99: is 0.05; must be at most max, 0.031"),
        ["step-absent"] = new(r => Remove(r, "candidates[0].divergence[0].position.step"), "candidates[0].divergence[0].position.step: is required"),
        ["step-null-beside-a-maximum"] = new(
            r => Set(r, "candidates[0].divergence[1].position.step", null),
            "candidates[0].divergence[1].position.step: is required when max is above 0"),
        ["vehicle-null-beside-a-maximum"] = new(
            r => Set(r, "candidates[0].divergence[2].position.vehicle", null),
            "candidates[0].divergence[2].position.vehicle: is required when max is above 0"),
        ["vehicle-beside-a-zero-maximum"] = new(
            r => Set(r, "candidates[0].divergence[0].orientation.vehicle", 1),
            "candidates[0].divergence[0].orientation.vehicle: must be null when max is 0"),
        ["step-negative"] = new(
            r => Set(r, "candidates[0].divergence[1].linearVelocity.step", -1),
            "candidates[0].divergence[1].linearVelocity.step: is -1; must be a whole number from 0 to 4294967295, or null"),
        ["vehicle-not-whole"] = new(
            r => Set(r, "candidates[0].divergence[1].orientation.vehicle", 1.5),
            "candidates[0].divergence[1].orientation.vehicle: is 1.5; must be a whole number from 0 to 4294967295, or null"),
        ["unknown-verdict"] = new(
            r => Set(r, "candidates[0].divergence[2].verdict", "Beyond"),
            "candidates[0].divergence[2].verdict: is \"Beyond\"; must be WithinBounds or BeyondBounds"),
        ["unknown-verdict-on-a-fixture"] = new(
            r => Set(r, "fixtures[1].divergence[0].verdict", "Within"),
            "fixtures[1].divergence[0].verdict: is \"Within\"; must be WithinBounds or BeyondBounds"),
        ["result-repeated"] = new(
            r => Node(r, "candidates[0].divergence").AsArray().Add(Node(r, "candidates[0].divergence[1]").DeepClone()),
            "candidates[0].divergence[4]: repeats the result of interp-prebuilt chromium-worker flat-accel-30hz"),
        ["results-on-a-build-that-did-not-run"] = new(
            r => Node(r, "candidates[0].divergence").AsArray().Add(DivergenceResult("aot", "node-aot", "flat-accel-30hz", NoError(), NoError(), NoError(), "WithinBounds")),
            "candidates[0].divergence: has results on node-aot in aot for 1 stream; its status compared 0"),
        ["results-on-more-streams-than-compared"] = new(
            r => Set(r, "candidates[0].statuses[0].builds[2].streams", new JsonObject { ["named"] = 1, ["generated"] = 0 }),
            "candidates[0].divergence: has results on chromium-worker in interp-prebuilt for 2 streams; its status compared 1"),
    };

    /// <summary>
    /// One defect per shape rule of the report the rule rows leave out (tasks.md T134), by row name: a member that is not
    /// the JSON type the contract gives it, an entry or item that is not an object, a required member missing or null, a
    /// list that holds a mode or build twice or out of order, and a value of the wrong kind; each the change made to
    /// <see cref="ValidReport"/> and the <c>path: problem</c> line it must give.
    /// </summary>
    private static readonly Dictionary<string, Defect> ShapeDefects = new(StringComparer.Ordinal)
    {
        ["modes-not-the-three"] = new(r => Set(r, "modes", new JsonArray("aot")), "modes: is [\"aot\"]; must be [\"interp-prebuilt\",\"interp-relinked\",\"aot\"]"),
        ["candidates-not-an-array"] = new(r => Set(r, "candidates", new JsonObject()), "candidates: must be an array"),
        ["candidate-not-an-object"] = new(r => Set(r, "candidates[0]", 5), "candidates[0]: must be an object"),
        ["candidate-beyond-the-three"] = new(
            r => Node(r, "candidates").AsArray().Add(Node(r, "candidates[1]").DeepClone()),
            "candidates[3].candidate: is \"jolt\"; candidates holds exactly bepu, jolt and rapier"),
        ["fit-check-missing-for-rapier"] = new(r => Remove(r, "candidates[2].fitCheck"), "candidates[2].fitCheck: is required for rapier"),
        ["fit-check-for-bepu"] = new(r => Set(r, "candidates[0].fitCheck", new JsonObject()), "candidates[0].fitCheck: must be null for bepu"),
        ["fit-check-not-an-object"] = new(r => Set(r, "candidates[2].fitCheck", 5), "candidates[2].fitCheck: must be an object"),
        ["fit-check-order-not-the-criteria"] = new(r => Set(r, "candidates[2].fitCheck.order", new JsonArray("a")), "candidates[2].fitCheck.order: is [\"a\"]; must be [\"c\",\"b\",\"d\",\"f\",\"a\",\"e\"]"),
        ["fit-check-criteria-missing"] = new(r => Remove(r, "candidates[2].fitCheck.criteria"), "candidates[2].fitCheck.criteria: is required"),
        ["fit-check-criterion-not-an-object"] = new(r => Set(r, "candidates[2].fitCheck.criteria.c", 5), "candidates[2].fitCheck.criteria.c: must be an object"),
        ["builds-not-an-array"] = new(r => Set(r, "candidates[0].builds", new JsonObject()), "candidates[0].builds: must be an array"),
        ["build-not-an-object"] = new(r => Set(r, "candidates[0].builds[0]", 5), "candidates[0].builds[0]: must be an object"),
        ["build-mode-unknown"] = new(r => Set(r, "candidates[0].builds[0].mode", "wasm"), "candidates[0].builds[0].mode: is \"wasm\"; must be interp-prebuilt, interp-relinked or aot or null"),
        ["build-seconds-not-a-number"] = new(r => Set(r, "candidates[0].builds[0].seconds", "fast"), "candidates[0].builds[0].seconds: is \"fast\"; must be a number"),
        ["build-seconds-missing"] = new(r => Remove(r, "candidates[0].builds[0].seconds"), "candidates[0].builds[0].seconds: is required for a build that ran"),
        ["license-missing"] = new(r => Remove(r, "candidates[0].license"), "candidates[0].license: is required"),
        ["license-target-not-an-object"] = new(r => Set(r, "candidates[0].license.server", 5), "candidates[0].license.server: must be an object"),
        ["license-component-count-negative"] = new(r => Set(r, "candidates[0].license.server.componentCount", -1), "candidates[0].license.server.componentCount: is -1; must be a whole number of at least 0"),
        ["license-blocked-not-an-array"] = new(r => Set(r, "candidates[0].license.server.blocked", new JsonObject()), "candidates[0].license.server.blocked: must be an array"),
        ["license-blocked-item-not-an-object"] = new(r => Set(r, "candidates[0].license.server.blocked", new JsonArray(5)), "candidates[0].license.server.blocked[0]: must be an object"),
        ["checks-missing"] = new(r => Remove(r, "candidates[0].checks"), "candidates[0].checks: is required"),
        ["check-not-an-object"] = new(r => Set(r, "candidates[0].checks[0]", 5), "candidates[0].checks[0]: must be an object"),
        ["check-measured-not-a-number"] = new(r => Set(r, "candidates[0].checks[0].measured.fractionOfTopSpeed", "fast"), "candidates[0].checks[0].measured.fractionOfTopSpeed: is \"fast\"; must be a number"),
        ["statuses-missing"] = new(r => Remove(r, "candidates[0].statuses"), "candidates[0].statuses: is required"),
        ["status-not-an-object"] = new(r => Set(r, "candidates[1].statuses[0]", 5), "candidates[1].statuses[0]: must be an object"),
        ["status-mode-twice"] = new(r => Set(r, "candidates[1].statuses[2].mode", "interp-relinked"), "candidates[1].statuses: holds interp-relinked twice"),
        ["status-modes-out-of-order"] = new(r => Swap(r, "candidates[1].statuses", 0, 1), "candidates[1].statuses: interp-relinked comes before interp-prebuilt"),
        ["reasons-not-an-array"] = new(r => Set(r, "candidates[0].statuses[0].reasons", new JsonObject()), "candidates[0].statuses[0].reasons: must be an array"),
        ["reason-not-an-object"] = new(r => Set(r, "candidates[0].statuses[0].reasons[0]", 5), "candidates[0].statuses[0].reasons[0]: must be an object"),
        ["status-builds-not-an-array"] = new(r => Set(r, "candidates[1].statuses[0].builds", new JsonObject()), "candidates[1].statuses[0].builds: must be an array"),
        ["status-build-not-an-object"] = new(r => Set(r, "candidates[1].statuses[0].builds[0]", 5), "candidates[1].statuses[0].builds[0]: must be an object"),
        ["status-build-twice"] = new(r => Set(r, "candidates[1].statuses[0].builds[1].build", "node-interp"), "candidates[1].statuses[0].builds: holds node-interp twice"),
        ["parallel-evidence-not-an-object"] = new(r => Set(r, "candidates[0].parallelEvidence", 5), "candidates[0].parallelEvidence: must be an object"),
        ["vector-pin-blank"] = new(r => Set(r, "candidates[0].vectorPin", " "), "candidates[0].vectorPin: is \" \"; must be the pin and its server-wide effect"),
        ["vector-pin-missing-for-bepu"] = new(r => Remove(r, "candidates[0].vectorPin"), "candidates[0].vectorPin: is required for bepu"),
        ["fingerprint-engine-not-an-object"] = new(r => Set(r, "fingerprint.engines[0]", 5), "fingerprint.engines[0]: must be an object"),
        ["fingerprint-engines-out-of-order"] = new(r => Swap(r, "fingerprint.engines", 0, 1), "fingerprint.engines: must be bepu, jolt and rapier, in that order"),
        ["fingerprint-streams-not-an-array"] = new(r => Set(r, "fingerprint.streams", new JsonObject()), "fingerprint.streams: must be an array"),
        ["fingerprint-stream-not-an-object"] = new(r => Set(r, "fingerprint.streams[0]", 5), "fingerprint.streams[0]: must be an object"),
        ["fingerprint-selection-config-missing"] = new(r => Remove(r, "fingerprint.selectionConfig"), "fingerprint.selectionConfig: is required"),
        ["fixture-inputs-not-an-array"] = new(r => Set(r, "fixtureInputs", new JsonObject()), "fixtureInputs: must be an array"),
        ["fixture-input-not-an-object"] = new(r => Set(r, "fixtureInputs[0]", 5), "fixtureInputs[0]: must be an object"),
        ["runner-class-not-a-string"] = new(r => Set(r, "runnerClass", 5), "runnerClass: is 5; must be a string"),
        ["made-not-a-boolean"] = new(r => Set(r, "candidates[0].parallelEvidence.made", "no"), "candidates[0].parallelEvidence.made: is \"no\"; must be true or false"),
        ["divergence-entry-not-an-object"] = new(r => Set(r, "candidates[0].divergence[0]", 5), "candidates[0].divergence[0]: must be an object"),
        ["server-not-an-object"] = new(r => Set(r, "candidates[1].server", 5), "candidates[1].server: must be an object or null"),
    };

    /// <summary>
    /// One defect per rule of contracts/selection-report.md's "What <c>validate-report</c> checks" that tasks.md T089 lists,
    /// by row name: the change made to <see cref="ValidReport"/> and the <c>path: problem</c> line it must give.
    /// </summary>
    private static readonly Dictionary<string, Defect> Defects = new(StringComparer.Ordinal)
    {
        // Exactly one status per mode, for each candidate and fixture.
        ["mode-missing"] = new(r => Remove(r, "candidates[1].statuses[2]"), "candidates[1].statuses: has no aot status"),

        // Exactly the three candidates and the two fixtures, in order.
        ["candidate-missing"] = new(r => Remove(r, "candidates[1]"), "candidates: has no jolt candidate"),
        ["candidate-out-of-order"] = new(r => Swap(r, "candidates", 0, 1), "candidates[0].candidate: is \"jolt\"; must be \"bepu\""),
        ["fixture-missing"] = new(r => Remove(r, "fixtures[1]"), "fixtures: has no fixture-perturbed fixture"),
        ["fixture-out-of-order"] = new(r => Swap(r, "fixtures", 0, 1), "fixtures[0].candidate: is \"fixture-perturbed\"; must be \"fixture\""),

        // Each status's required builds exactly the mode's (FR-018), each with one result.
        ["required-build-missing"] = new(r => Remove(r, "candidates[1].statuses[0].builds[2]"), "candidates[1].statuses[0].builds: has no chromium-worker result"),
        ["required-build-extra"] = new(
            r => Node(r, "candidates[1].statuses[0].builds").AsArray().Add(Result("node-aot", "Match", 14, 50)),
            "candidates[1].statuses[0].builds[3].build: is \"node-aot\"; must be node-interp, node-interp-nojit or chromium-worker"),

        // Each status consistent with its reasons under the table's order.
        ["qualified-with-a-reason"] = new(
            r => Node(r, "candidates[1].statuses[0].reasons").AsArray().Add(RecordDiverged("chromium-worker", "vseed-001", 40)),
            "candidates[1].statuses[0].reasons: must be empty when the status is Qualified"),
        ["status-not-its-first-reasons-row"] = new(
            r => Set(r, "fixtures[1].statuses[0].status", "Failed"),
            "fixtures[1].statuses[0].status: is \"Failed\"; its first reason RecordDiverged gives Diverged"),
        ["status-not-its-first-reasons-row-in-table-order"] = new(
            r => Set(r, "candidates[2].statuses[1].status", "LicenseBlocked"),
            "candidates[2].statuses[1].status: is \"LicenseBlocked\"; its first reason FitCheckFailed gives NotTested"),
        ["status-without-a-reason"] = new(
            r => Set(r, "candidates[0].statuses[0].reasons", new JsonArray()),
            "candidates[0].statuses[0].reasons: must not be empty when the status is Diverged"),
        ["reasons-out-of-table-order"] = new(
            r => Node(r, "candidates[0].statuses[0].reasons").AsArray().Add(BehaviorCheckFailed()),
            "candidates[0].statuses[0].reasons[1].code: is BehaviorCheckFailed, which FR-037's table lists before RecordDiverged (reasons[0]); reasons are in the table's row order"),
        ["qualified-with-a-diverged-build"] = new(
            r => Set(r, "candidates[1].statuses[0].builds[2].result", "Diverged"),
            "candidates[1].statuses[0].builds[2].result: is \"Diverged\"; must be Match when the status is Qualified (FR-019)"),
        ["qualified-with-a-diverged-reset"] = new(
            r => Set(r, "candidates[1].statuses[1].reset[0].result", "Diverged"),
            "candidates[1].statuses[1].reset[0].result: is \"Diverged\"; must be Match when the status is Qualified (FR-019)"),
        ["diverged-build-without-its-reason"] = new(
            r => Remove(r, "fixtures[1].statuses[0].reasons[2]"),
            "fixtures[1].statuses[0].builds[2]: is Diverged, but no RecordDiverged reason names build \"chromium-worker\""),
        ["diverged-reset-without-its-reason"] = new(
            r => Set(r, "candidates[0].statuses[0].reset[0].result", "Diverged"),
            "candidates[0].statuses[0].reset[0]: is Diverged, but no ResetDiverged reason names build \"node-interp\""),
        ["notrun-build-without-buildnotrun"] = new(
            r => Remove(r, "candidates[0].statuses[2].reasons[2]"),
            "candidates[0].statuses[2].builds[1]: is NotRun and not skipped, but no BuildNotRun reason names build \"chromium-worker-aot\""),

        // Every reason's details present for its code.
        ["reason-missing-a-detail"] = new(
            r => Remove(r, "fixtures[1].statuses[0].reasons[0].details.fields"),
            "fixtures[1].statuses[0].reasons[0].details.fields: is required for RecordDiverged"),
        ["license-reason-missing-a-detail"] = new(
            r => Remove(r, "candidates[2].statuses[0].reasons[1].details.expression"),
            "candidates[2].statuses[0].reasons[1].details.expression: is required for LicenseNotAllowed"),
        ["build-reason-missing-a-detail"] = new(
            r => Remove(r, "candidates[0].statuses[2].reasons[0].details.lastLines"),
            "candidates[0].statuses[2].reasons[0].details.lastLines: is required for BuildFailed"),

        // The fit check present for Rapier with six criteria.
        ["rapier-with-five-criteria"] = new(r => Remove(r, "candidates[2].fitCheck.criteria.e"), "candidates[2].fitCheck.criteria: has no criterion e"),
        ["rapier-without-a-fit-check"] = new(r => Set(r, "candidates[2].fitCheck", null), "candidates[2].fitCheck: is required for rapier"),

        // Rapier's statuses agree with its fit check (FR-030: a full candidate only when all six criteria pass).
        ["rapier-qualified-with-a-failed-criterion"] = new(
            r =>
            {
                Set(r, "candidates[2].statuses[1].status", "Qualified");
                Set(r, "candidates[2].statuses[1].reasons", new JsonArray());
            },
            "candidates[2].statuses[1].reasons: must start with FitCheckFailed naming criterion \"c\", the first criterion fitCheck fails (FR-030)"),
        ["rapier-first-reason-not-its-first-failed-criterion"] = new(
            r => Set(r, "candidates[2].fitCheck.criteria.c", Criterion("pass", notEvaluated: false, "no component blocked on server or browser")),
            "candidates[2].statuses[0].reasons: must start with FitCheckFailed naming criterion \"a\", the first criterion fitCheck fails (FR-030)"),
        ["rapier-fit-check-reason-for-a-passing-criterion"] = new(
            r => Node(r, "candidates[2].statuses[2].reasons").AsArray().Insert(1, Reason("FitCheckFailed", new JsonObject { ["criterion"] = "b" })),
            "candidates[2].statuses[2].reasons[1].details.criterion: is \"b\"; must name a criterion fitCheck fails"),
        ["rapier-build-outcome-with-a-failed-criterion"] = new(
            r => Node(r, "candidates[2].builds").AsArray().Add(NotRunBuild("server", null, RapierNotTested)),
            "candidates[2].builds: must be empty when fitCheck fails a criterion: phase 1 decides every mode, so phase 2 does not run (FR-030)"),

        // parallelEvidence for every candidate and fixture (FR-027).
        ["candidate-without-parallel-evidence"] = new(r => Remove(r, "candidates[0].parallelEvidence"), "candidates[0].parallelEvidence: is required"),
        ["fixture-without-parallel-evidence"] = new(r => Remove(r, "fixtures[1].parallelEvidence"), "fixtures[1].parallelEvidence: is required"),
        ["made-with-threads-not-1-and-4"] = new(
            r => Set(r, "candidates[1].parallelEvidence.threads", new JsonArray(1, 2)),
            "candidates[1].parallelEvidence.threads: is [1,2]; must be [1,4]"),
        ["made-without-threads"] = new(
            r => Remove(r, "candidates[1].parallelEvidence.threads"),
            "candidates[1].parallelEvidence.threads: is required when made is true"),
        ["made-without-same-hashes"] = new(
            r => Remove(r, "candidates[1].parallelEvidence.sameHashes"),
            "candidates[1].parallelEvidence.sameHashes: is required when made is true"),
        ["not-made-without-a-reason"] = new(
            r => Remove(r, "candidates[0].parallelEvidence.reason"),
            "candidates[0].parallelEvidence.reason: is required when made is false"),
        ["documented-with-a-null-citation"] = new(
            r => Set(r, "candidates[2].parallelEvidence.citation", null),
            "candidates[2].parallelEvidence.citation: is required when documented is true"),
        ["documented-without-a-citation"] = new(
            r => Remove(r, "candidates[2].parallelEvidence.citation"),
            "candidates[2].parallelEvidence.citation: is required when documented is true"),

        // Bepu's top-level vectorPin, null for every other candidate and the fixtures (research R8).
        ["bepu-without-its-vector-pin"] = new(r => Remove(r, "candidates[0].vectorPin"), "candidates[0].vectorPin: is required for bepu"),
        ["bepu-with-a-null-vector-pin"] = new(r => Set(r, "candidates[0].vectorPin", null), "candidates[0].vectorPin: is required for bepu"),
        ["jolt-with-a-vector-pin"] = new(
            r => Set(r, "candidates[1].vectorPin", VectorPin),
            $"candidates[1].vectorPin: is \"{VectorPin}\"; must be null for jolt"),
        ["fixture-with-a-vector-pin"] = new(
            r => Set(r, "fixtures[0].vectorPin", VectorPin),
            $"fixtures[0].vectorPin: is \"{VectorPin}\"; must be null for fixture"),

        // Exactly one checks[] entry per US1 scenario 1 to 12, in order, a NotRun one with its reason.
        ["check-missing"] = new(r => Remove(r, "candidates[0].checks[2]"), "candidates[0].checks: missing US1.3"),
        ["fixture-check-missing"] = new(r => Remove(r, "fixtures[0].checks[11]"), "fixtures[0].checks: missing US1.12"),
        ["check-twice"] = new(
            r => Node(r, "candidates[1].checks").AsArray().Insert(3, Node(r, "candidates[1].checks[2]").DeepClone()),
            "candidates[1].checks: holds US1.3 twice"),
        ["check-out-of-order"] = new(r => Swap(r, "candidates[1].checks", 2, 3), "candidates[1].checks: US1.4 comes before US1.3"),
        ["not-run-check-without-a-reason"] = new(
            r => Remove(r, "candidates[2].checks[0].reason"),
            "candidates[2].checks[0].reason: is required when the verdict is NotRun"),

        // streams on every required build's result (SC-001).
        ["result-without-streams"] = new(
            r => Remove(r, "candidates[1].statuses[0].builds[0].streams"),
            "candidates[1].statuses[0].builds[0].streams: is required"),
        ["not-run-result-without-streams"] = new(
            r => Remove(r, "fixtureInputs[1].statuses[0].builds[0].streams"),
            "fixtureInputs[1].statuses[0].builds[0].streams: is required"),

        // Every license target with verdict, blocked[], boundary[] and componentCount.
        ["license-with-a-boundary-count"] = new(
            r =>
            {
                Remove(r, "candidates[1].license.server.boundary");
                Node(r, "candidates[1].license.server").AsObject()["boundaryCount"] = 1;
            },
            "candidates[1].license.server: missing boundary"),
        ["license-without-a-verdict"] = new(r => Remove(r, "candidates[1].license.browser.verdict"), "candidates[1].license.browser: missing verdict"),
        ["license-without-blocked"] = new(r => Remove(r, "candidates[2].license.server.blocked"), "candidates[2].license.server: missing blocked"),
        ["license-without-a-component-count"] = new(r => Remove(r, "fixtures[0].license.server.componentCount"), "fixtures[0].license.server: missing componentCount"),
        ["license-without-a-target"] = new(r => Remove(r, "candidates[0].license.browser"), "candidates[0].license: missing browser"),

        // A null license target only beside its license scan's BuildNotRun reason in every mode.
        ["license-target-null-without-its-reason"] = new(
            r => Set(r, "candidates[1].license.server", null),
            NullTargetProblem("candidates[1].license.server", "server")),
        ["license-target-null-with-its-reason-in-two-modes"] = new(
            r =>
            {
                Set(r, "fixtures[0]", FixtureWithAServerScanThatCouldNotRun());
                Set(r, "fixtures[0].statuses[2].reasons[0].details.build", "browser");
            },
            NullTargetProblem("fixtures[0].license.server", "server")),
        ["license-target-null-with-another-reason"] = new(
            r =>
            {
                Set(r, "fixtures[0]", FixtureWithAServerScanThatCouldNotRun());
                Set(r, "fixtures[0].statuses[1].reasons[0].details.reason", "server checks: simcore vehicles checks exited 134: Aborted");
            },
            NullTargetProblem("fixtures[0].license.server", "server")),

        // A non-negative seconds on every builds[] entry that ran, and null on one that did not.
        ["ran-with-negative-seconds"] = new(r => Set(r, "candidates[1].builds[0].seconds", -1), "candidates[1].builds[0].seconds: is -1; must be at least 0"),
        ["ran-without-seconds"] = new(r => Remove(r, "candidates[1].builds[0].seconds"), "candidates[1].builds[0].seconds: is required for a build that ran"),
        ["failed-with-null-seconds"] = new(r => Set(r, "candidates[0].builds[2].seconds", null), "candidates[0].builds[2].seconds: is required for a build that ran"),
        ["not-run-with-seconds"] = new(
            r =>
            {
                Set(r, "candidates[0].builds[2]", NotRunBuild("browser-host", "aot", BepuAotFailed));
                Set(r, "candidates[0].builds[2].seconds", 3.5);
            },
            "candidates[0].builds[2].seconds: is 3.5; must be null for a build that did not run"),

        // fingerprint present, consistent with the top-level fingerprints and each candidate's identity, streams in path order.
        ["no-fingerprint"] = new(r => Remove(r, "fingerprint"), "fingerprint: is required"),
        ["fingerprint-vehicle-rules-revision"] = new(
            r => Set(r, "fingerprint.vehicleRulesRevision", 2),
            "fingerprint.vehicleRulesRevision: is 2; must equal vehicleRulesRevision 1"),
        ["fingerprint-vehicle-config"] = new(
            r => Set(r, "fingerprint.vehicleConfig", "0000000000000000"),
            $"fingerprint.vehicleConfig: is \"0000000000000000\"; must equal vehicleConfigFingerprint \"{VehicleConfigHash}\""),
        ["fingerprint-selection-config"] = new(
            r => Set(r, "fingerprint.selectionConfig", "0000000000000000"),
            $"fingerprint.selectionConfig: is \"0000000000000000\"; must equal selectionConfigFingerprint \"{SelectionConfigHash}\""),
        ["fingerprint-engine"] = new(
            r => Set(r, "fingerprint.engines[1].fingerprint", "0000000000000000"),
            $"fingerprint.engines[1].fingerprint: is \"0000000000000000\"; must equal candidates[1].identity.fingerprint \"{JoltFingerprint}\""),
        ["fingerprint-streams-out-of-path-order"] = new(
            r => Swap(r, "fingerprint.streams", 0, 1),
            "fingerprint.streams: simcore/vehicles/streams/bepu/flat-accel-30hz.mmrs comes before simcore/vehicles/streams/bepu/brake-to-stop.mmrs"),

        // The tie band the decision applies, from 0 to 1 as the selection configuration allows it (plan.md, the T101 decision).
        ["no-tie-band"] = new(r => Remove(r, "tieBand"), "tieBand: is required"),
        ["tie-band-above-one"] = new(r => Set(r, "tieBand", 1.5m), "tieBand: is 1.5; must be a number from 0 to 1"),
        ["tie-band-not-a-number"] = new(r => Set(r, "tieBand", "0.1"), "tieBand: is \"0.1\"; must be a number from 0 to 1"),

        // fixtureInputs[] in name order, each with one status per mode.
        ["fixture-inputs-out-of-name-order"] = new(r => Swap(r, "fixtureInputs", 0, 1), "fixtureInputs: license-gpl-transitive comes before browser-perturb-step-15"),
        ["fixture-input-mode-missing"] = new(r => Remove(r, "fixtureInputs[0].statuses[1]"), "fixtureInputs[0].statuses: has no interp-relinked status"),

        // No absolute path and no clock time in any string.
        ["absolute-path"] = new(
            r => Set(r, "candidates[0].statuses[2].reasons[0].details.lastLines[49]", "/home/runner/work/mmo-engine/src/Host.cs(12,5): error CS0103"),
            "candidates[0].statuses[2].reasons[0].details.lastLines[49]: holds an absolute path"),
        ["absolute-windows-path"] = new(
            r => Set(r, "candidates[2].checks[0].reason", "not run: its log is C:\\runner\\work\\select.log"),
            "candidates[2].checks[0].reason: holds an absolute path"),
        ["clock-time"] = new(
            r => Set(r, "candidates[2].checks[1].reason", "not run: the run stopped at 2026-12-01T03:33:07Z"),
            "candidates[2].checks[1].reason: holds a clock time"),
        ["time-of-day"] = new(
            r => Set(r, "fixtures[0].parallelEvidence.reason", "not made: the run stopped at 03:33:07"),
            "fixtures[0].parallelEvidence.reason: holds a clock time"),

        // Every enumerated value known.
        ["unknown-status"] = new(
            r => Set(r, "candidates[1].statuses[0].status", "Pending"),
            "candidates[1].statuses[0].status: is \"Pending\"; must be Qualified, Diverged, Failed, NotBuilt, NotTested or LicenseBlocked"),
        ["unknown-reason-code"] = new(
            r => Set(r, "fixtures[1].statuses[0].reasons[0].code", "Exploded"),
            "fixtures[1].statuses[0].reasons[0].code: is \"Exploded\"; must be a reason code of FR-037"),
        ["unknown-build-result"] = new(
            r => Set(r, "candidates[1].statuses[0].builds[0].result", "Skipped"),
            "candidates[1].statuses[0].builds[0].result: is \"Skipped\"; must be Match, Diverged or NotRun"),
        ["unknown-check-verdict"] = new(
            r => Set(r, "candidates[1].checks[0].verdict", "Skipped"),
            "candidates[1].checks[0].verdict: is \"Skipped\"; must be Pass, Fail or NotRun"),
        ["unknown-build-outcome"] = new(
            r => Set(r, "candidates[1].builds[0].outcome", "Cancelled"),
            "candidates[1].builds[0].outcome: is \"Cancelled\"; must be Built, BuildFailed, BuildTimedOut or BuildNotRun"),
        ["unknown-license-verdict"] = new(
            r => Set(r, "candidates[1].license.server.verdict", "Unknown"),
            "candidates[1].license.server.verdict: is \"Unknown\"; must be Pass or Blocked"),
        ["unknown-license-failure"] = new(
            r => Set(r, "candidates[2].license.server.blocked[0].reason", "Whatever"),
            "candidates[2].license.server.blocked[0].reason: is \"Whatever\"; must be LicenseNotAllowed, NoLicense or UnparseableExpression"),
        ["unknown-coverage-condition"] = new(
            r => Set(r, "candidates[0].coverage", CoverageFailed(3, "Whatever")),
            "candidates[0].coverage.misses[0].condition: is \"Whatever\"; must be every vehicle travels at least 50 m, at least one vehicle contact event or at least one seed has a vehicle with all four wheels out of contact"),
        ["coverage-miss-seed-not-a-whole-number"] = new(
            r => Set(r, "candidates[0].coverage", CoverageFailed(0.5, "at least one vehicle contact event")),
            "candidates[0].coverage.misses[0].seed: is 0.5; must be a whole number from 1 to 999"),
        ["unknown-mode"] = new(
            r => Set(r, "candidates[1].statuses[0].mode", "interp"),
            "candidates[1].statuses[0].mode: is \"interp\"; must be interp-prebuilt, interp-relinked or aot"),
    };

    /// <summary>One row per defect, by name.</summary>
    public static TheoryData<string> DefectRows => [.. Defects.Keys];

    /// <summary>The rows of <see cref="EachShapeDefectFailsWithItsPathAndProblem"/>.</summary>
    public static TheoryData<string> ShapeDefectRows => [.. ShapeDefects.Keys];

    /// <summary>One row per missing measurement, by name.</summary>
    public static TheoryData<string> MissingMeasurementRows => [.. MissingMeasurements.Keys];

    /// <summary>One row per measurement below 0, by name.</summary>
    public static TheoryData<string> NegativeMeasurementRows => [.. NegativeMeasurements.Keys];

    /// <summary>One row per measurement rule beyond the missing measurements and the values below 0, by name.</summary>
    public static TheoryData<string> MeasurementRuleRows => [.. MeasurementRules.Keys];

    /// <summary>One row per <c>divergence[]</c> rule, by name.</summary>
    public static TheoryData<string> DivergenceRuleRows => [.. DivergenceRules.Keys];

    /// <summary>
    /// FR-018, SC-001 and the contract's "a valid fixture report passing": Given the valid report of this class (three
    /// candidates and two fixtures, each with one status per mode, one result with its <c>streams</c> per required build,
    /// one check per US1 scenario 1 to 12, its license per target, its <c>server</c> benchmarks and <c>browser[]</c>
    /// measurements per mode, each mode measured or unmeasured with its reason, its <c>parallelEvidence</c> and
    /// <c>vectorPin</c>; a <c>fingerprint</c> that agrees with the top-level fingerprints and each candidate's identity; two
    /// status inputs in name order), When it is validated, Then <c>SelectionReportValidator.ValidateUtf8</c> gives no problem
    /// and <c>simcore vehicles select validate-report</c> exits 0 with nothing on stdout.
    /// </summary>
    [Fact]
    public void AValidFixtureReportPasses()
    {
        using var directory = TempDirectories.Create("selection-report-valid");
        var path = Write(directory, ValidReport());

        var problems = SelectionReportValidator.ValidateUtf8(File.ReadAllBytes(path));
        var (exit, stdout, stderr) = SimcoreCli.Run("vehicles", "select", "validate-report", path);

        Assert.True(problems.Count == 0, $"the valid report has problems:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
        Assert.True(exit == 0, $"validate-report on the valid report exited {exit}, not 0; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(string.Empty, stdout);
    }

    /// <summary>
    /// contracts/selection-report.md, Fields (<c>license</c>) and License: "A scan that cannot run is <c>BuildNotRun</c>
    /// naming the target, with the reason <c>license scan: &lt;what happened&gt;</c>", its target written null. Given the
    /// valid report with <c>fixture</c> replaced by a fixture whose server scan could not run (its <c>license.server</c>
    /// null, <c>license.browser</c> a Pass result, NotBuilt in every mode with the one reason <c>BuildNotRun</c>
    /// <c>{build: "server", reason: "license scan: simcore.deps.json: not JSON (…)"}</c>, its later phases skipped), When it
    /// is validated, Then <c>SelectionReportValidator.ValidateUtf8</c> gives no problem and <c>simcore vehicles select
    /// validate-report</c> exits 0 with nothing on stdout. The defect rows <c>license-target-null-…</c> hold the other side:
    /// a null target without that reason in every mode is a problem.
    /// </summary>
    [Fact]
    public void ALicenseTargetWhoseScanCouldNotRunIsNullBesideItsBuildNotRunReason()
    {
        var report = ValidReport();
        Set(report, "fixtures[0]", FixtureWithAServerScanThatCouldNotRun());
        using var directory = TempDirectories.Create("selection-report-null-license");
        var path = Write(directory, report);

        var problems = SelectionReportValidator.ValidateUtf8(File.ReadAllBytes(path));
        var (exit, stdout, stderr) = SimcoreCli.Run("vehicles", "select", "validate-report", path);

        Assert.True(problems.Count == 0, $"the report has problems:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
        Assert.True(exit == 0, $"validate-report exited {exit}, not 0; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(string.Empty, stdout);
    }

    /// <summary>
    /// Every rule of contracts/selection-report.md's "What <c>validate-report</c> checks" that tasks.md T089 lists, one row
    /// per defect: Given the valid report with the row's one defect (a mode missing for a candidate; a candidate or
    /// fixture missing or out of order; a status with a required build missing or extra; a Qualified status with a
    /// reason; a status not matching its first reason's row; reasons out of FR-037's row order (a Diverged status with a
    /// <c>BehaviorCheckFailed</c> after its <c>RecordDiverged</c>); a Qualified status with a <c>Diverged</c> build or
    /// reset result (FR-019); a <c>Diverged</c> build or reset result with no <c>RecordDiverged</c> or
    /// <c>ResetDiverged</c> reason naming its build; a <c>NotRun</c> build not skipped with no <c>BuildNotRun</c> reason
    /// naming it; a reason missing a detail; Rapier without six fit-check
    /// criteria, or with statuses that disagree with them (a mode Qualified though a criterion failed, a first reason not
    /// <c>FitCheckFailed</c> naming the first failed criterion, a <c>FitCheckFailed</c> reason naming a criterion that
    /// passed, a <c>builds[]</c> entry though a criterion failed; FR-030); a candidate or fixture without <c>parallelEvidence</c>; <c>made</c> true without <c>threads</c> [1, 4] or
    /// <c>sameHashes</c>, or false without a <c>reason</c>; <c>documented</c> true without a <c>citation</c>; Bepu without its
    /// <c>vectorPin</c>, or another candidate or a fixture with one; <c>checks[]</c> missing a scenario, holding one twice or
    /// out of order, or a <c>NotRun</c> check without a <c>reason</c>; a required build's result without <c>streams</c>; a
    /// <c>license</c> target without <c>boundary</c> (a <c>boundaryCount</c> in its place), <c>verdict</c>, <c>blocked</c>
    /// or <c>componentCount</c>; a <c>builds[]</c> entry that ran without a non-negative <c>seconds</c>, or one that did not
    /// run with one; no <c>fingerprint</c>, or one whose revision, configuration fingerprints or engine disagree with the
    /// report, or whose streams are out of path order; <c>fixtureInputs</c> out of name order or without one status per
    /// mode; an absolute path or a clock time in a string; an unknown enumerated value, a license <c>blocked[]</c> item's
    /// <c>reason</c> and a coverage miss's <c>condition</c> among them; a coverage miss whose <c>seed</c> is not a whole
    /// number from 1 to 999; a null <c>license</c> target without its license scan's <c>BuildNotRun</c> reason in every
    /// mode), When it is validated, Then
    /// <c>simcore vehicles select validate-report</c> exits 1, every line it prints is a <c>path: problem</c> line, the
    /// row's line is among them, and <c>SelectionReportValidator.ValidateUtf8</c> gives exactly the lines the command
    /// printed.
    /// </summary>
    [Theory]
    [MemberData(nameof(DefectRows))]
    public void EachDefectFailsWithItsPathAndProblem(string row)
    {
        var defect = Defects[row];
        var report = ValidReport();
        defect.Mutate(report);
        using var directory = TempDirectories.Create("selection-report-defect");
        var path = Write(directory, report);

        var (exit, stdout, stderr) = SimcoreCli.Run("vehicles", "select", "validate-report", path);
        var problems = SelectionReportValidator.ValidateUtf8(File.ReadAllBytes(path));

        Assert.True(exit == 1, $"{row}: validate-report exited {exit}, not 1; stdout: {stdout}; stderr: {stderr}");
        var lines = Lines(stdout);
        Assert.All(lines, line => Assert.Matches(ProblemLine(), line));
        Assert.True(
            Array.IndexOf(lines, defect.Line) >= 0,
            $"{row}: the problems do not include{Environment.NewLine}  {defect.Line}{Environment.NewLine}they are:{Environment.NewLine}  {string.Join(Environment.NewLine + "  ", lines)}");
        Assert.Equal(lines, problems);
    }

    /// <summary>
    /// contracts/selection-report.md, What <c>validate-report</c> checks (every member the contract types, each problem one
    /// <c>path: problem</c> line; tasks.md T134): Given the valid report with the row's shape defect, When it is validated,
    /// Then the problems include the row's line exactly, and the command prints exactly the validator's lines and exits 1.
    /// </summary>
    [Theory]
    [MemberData(nameof(ShapeDefectRows))]
    public void EachShapeDefectFailsWithItsPathAndProblem(string row)
    {
        var defect = ShapeDefects[row];
        var report = ValidReport();
        defect.Mutate(report);
        using var directory = TempDirectories.Create("selection-report-shape");
        var path = Write(directory, report);

        var (exit, stdout, stderr) = SimcoreCli.Run("vehicles", "select", "validate-report", path);
        var problems = SelectionReportValidator.ValidateUtf8(File.ReadAllBytes(path));

        Assert.True(exit == 1, $"{row}: validate-report exited {exit}, not 1; stdout: {stdout}; stderr: {stderr}");
        var lines = Lines(stdout);
        Assert.True(
            Array.IndexOf(lines, defect.Line) >= 0,
            $"{row}: the problems do not include{Environment.NewLine}  {defect.Line}{Environment.NewLine}they are:{Environment.NewLine}  {string.Join(Environment.NewLine + "  ", lines)}");
        Assert.Equal(lines, problems);
    }

    /// <summary>
    /// Rows of <see cref="ABodyThatIsNotAReportIsOneProblem"/>: the bytes, and the one problem, exactly, or its start when it
    /// ends with <c>…</c>.
    /// </summary>
    public static TheoryData<byte[], string> NotAReport => new()
    {
        { "[]"u8.ToArray(), "$: must be an object" },
        { [0x7B, 0xFF, 0x7D], "$: is not valid JSON (…" },
        { "{\"runnerClass\": \"\\ud800\"}"u8.ToArray(), "$: is not valid JSON (…" },
    };

    /// <summary>
    /// contracts/selection-report.md (a report is one UTF-8 JSON object): Given a top-level array, bytes that are not UTF-8,
    /// or a string whose escape leaves an unpaired surrogate, When validated, Then the one problem is the row's; and Given the
    /// valid report after a UTF-8 byte order mark, Then there is no problem.
    /// </summary>
    [Theory]
    [MemberData(nameof(NotAReport))]
    public void ABodyThatIsNotAReportIsOneProblem(byte[] bytes, string problem)
    {
        var only = Assert.Single(SelectionReportValidator.ValidateUtf8(bytes));

        if (problem.EndsWith('…'))
        {
            Assert.StartsWith(problem[..^1], only, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(problem, only);
        }

        Assert.Empty(SelectionReportValidator.ValidateUtf8([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(ValidReport().ToJsonString())]));
    }

    /// <summary>
    /// <c>simcore vehicles select validate-report &lt;file&gt;</c>'s exit codes (contracts/vehicles-cli.md#vehicles-commands;
    /// contracts/selection-report.md, What <c>validate-report</c> checks; FR-037: "It exits 1 when its report fails
    /// validation"): Given the row's file, When the command runs, Then it exits with the row's code: <c>valid</c>, the
    /// valid report, 0 with nothing on stdout; <c>two-problems</c>, the valid report without Bepu's
    /// <c>parallelEvidence</c> and with a <c>vectorPin</c> on <c>fixture</c>, 1 with exactly those two <c>path: problem</c>
    /// lines in document order; <c>malformed</c>, truncated JSON, 1 with exactly one <c>$: is not valid JSON (…)</c> line;
    /// <c>missing</c>, a path with no file, 2 with nothing on stdout and the path on stderr; <c>exactly-16-mib</c>, the valid
    /// report padded with spaces to exactly 16 MiB, 0 (the limit admits it); and <c>over-16-mib</c>, one byte more, 2 with
    /// nothing on stdout and the path on stderr, read no further than the limit (<c>BoundedRead.ReadAtMost</c>). A refusal
    /// (exit 2) is the command's own, never 015's parse error, which also exits 2 naming the path.
    /// </summary>
    [Theory]
    [InlineData("valid", 0)]
    [InlineData("two-problems", 1)]
    [InlineData("malformed", 1)]
    [InlineData("missing", 2)]
    [InlineData("exactly-16-mib", 0)]
    [InlineData("over-16-mib", 2)]
    public void ValidateReportExitCodes(string row, int expectedExit)
    {
        using var directory = TempDirectories.Create("selection-report-exit");
        string path;
        switch (row)
        {
            case "valid":
                path = Write(directory, ValidReport());
                break;
            case "two-problems":
                var report = ValidReport();
                Remove(report, "candidates[0].parallelEvidence");
                Set(report, "fixtures[0].vectorPin", VectorPin);
                path = Write(directory, report);
                break;
            case "malformed":
                path = WriteText(directory, "{\"formatVersion\": 1,");
                break;
            case "missing":
                path = directory.Combine("report.json");
                break;
            case "exactly-16-mib":
                path = WriteText(directory, Padded(ValidReport(), MaxReportBytes));
                break;
            case "over-16-mib":
                path = WriteText(directory, Padded(ValidReport(), MaxReportBytes + 1));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(row), row, "not a row of this theory");
        }

        var (exit, stdout, stderr) = SimcoreCli.Run("vehicles", "select", "validate-report", path);

        Assert.True(exit == expectedExit, $"{row}: validate-report exited {exit}, not {expectedExit}; stdout: {stdout}; stderr: {stderr}");
        switch (row)
        {
            case "valid" or "exactly-16-mib":
                Assert.Equal(string.Empty, stdout);
                break;
            case "two-problems":
                Assert.Equal(
                    $"candidates[0].parallelEvidence: is required\nfixtures[0].vectorPin: is \"{VectorPin}\"; must be null for fixture\n",
                    stdout);
                break;
            case "malformed":
                var line = Assert.Single(Lines(stdout));
                Assert.StartsWith("$: is not valid JSON (", line, StringComparison.Ordinal);
                Assert.EndsWith(")", line, StringComparison.Ordinal);
                break;
            default:
                Assert.Equal(string.Empty, stdout);
                Assert.Contains(path, stderr, StringComparison.Ordinal);

                // The refusal is the command's own: 015's parser also exits 2 and names the path, as an argument it does not know.
                Assert.DoesNotContain(UnknownArgument, stderr, StringComparison.Ordinal);
                break;
        }
    }

    /// <summary>
    /// US4 scenario 5 (FR-023, FR-024; contracts/selection-report.md, What <c>validate-report</c> checks: "every measurement
    /// labelled with the runner class, the build mode and the engine identity; a missing measurement has a reason"): "Given a
    /// candidate or build mode that could not be built or measured, When the report is written, Then it names the candidate
    /// and mode and gives the reason, and validation fails on a candidate or mode that is missing without one." Given the
    /// valid report with the row's measurement missing and no reason given for it (a server benchmark at 1, 16, 64 or 256
    /// vehicles; the server benchmarks, a null <c>server</c> whose <c>serverReason</c> is null, blank or absent; a mode's
    /// <c>browser[]</c> entry, every mode's entry of a candidate, or a candidate's or fixture's <c>browser</c> member; a
    /// produced mode's <c>download</c>, <c>startup</c> or every step cost; an unmeasured mode's <c>reason</c>, null or absent; the step costs of one runtime,
    /// <c>node</c> or <c>chromium-worker</c>, or of one vehicle count, 1, 16 or 64; startup's <c>coldStarts</c>, absent or 9
    /// rather than 10; the download's raw, Brotli or gzip bytes; the runner class, a measurement's build mode or its
    /// candidate's engine identity), When it is validated, Then <c>simcore vehicles select validate-report</c> exits 1, every
    /// line it prints is a <c>path: problem</c> line, each of the row's lines is among them, and
    /// <c>SelectionReportValidator.ValidateUtf8</c> gives exactly the lines the command printed.
    /// </summary>
    [Theory]
    [MemberData(nameof(MissingMeasurementRows))]
    public void AMissingMeasurementWithoutAReasonFails(string row)
    {
        var defect = MissingMeasurements[row];
        var report = ValidReport();
        defect.Mutate(report);

        AssertFailsWith(row, report, defect.Lines);
    }

    /// <summary>
    /// US4 scenario 5's other half (FR-024: "A mode or candidate that could not be measured MUST be named with the reason";
    /// contracts/selection-report.md, Measurements: "A mode or candidate that could not be measured has <c>produced:
    /// false</c> and its reason", and Fields: a null <c>server</c> with its <c>serverReason</c>): Given the valid report, whose
    /// Bepu <c>aot</c> (its host publish failed) and Rapier's every mode (NotTested) are unmeasured, with Jolt's
    /// <c>interp-relinked</c>, a Qualified mode, unmeasured too, each <c>produced</c> false with its <c>reason</c>,
    /// <c>download</c> and <c>startup</c> null and <c>stepCost</c> empty, and whose Rapier and Jolt have no server benchmarks,
    /// each <c>server</c> null with its <c>serverReason</c>, When it is validated, Then
    /// <c>SelectionReportValidator.ValidateUtf8</c> gives no problem and <c>simcore vehicles select validate-report</c> exits
    /// 0 with nothing on stdout.
    /// </summary>
    [Fact]
    public void AnUnmeasuredModeWithItsReasonPasses()
    {
        var report = ValidReport();
        Set(report, "candidates[1].browser[1]", UnmeasuredMode("interp-relinked", JoltNotMeasured));
        Set(report, "candidates[1].server", null);
        Set(report, "candidates[1].serverReason", JoltServerNotMeasured);
        AssertUnmeasured(report, "candidates[1].browser[1]", "interp-relinked", JoltNotMeasured);
        AssertServerUnmeasured(report, "candidates[1]", JoltServerNotMeasured);
        AssertServerUnmeasured(report, "candidates[2]", RapierNotTested);
        AssertUnmeasured(report, "candidates[0].browser[2]", "aot", BepuAotFailed);
        for (var i = 0; i < Modes.Length; i++)
        {
            AssertUnmeasured(report, $"candidates[2].browser[{i}]", Modes[i], RapierNotTested);
        }

        using var directory = TempDirectories.Create("selection-report-unmeasured");
        var path = Write(directory, report);

        var problems = SelectionReportValidator.ValidateUtf8(File.ReadAllBytes(path));
        var (exit, stdout, stderr) = SimcoreCli.Run("vehicles", "select", "validate-report", path);

        Assert.True(problems.Count == 0, $"the report has problems:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
        Assert.True(exit == 0, $"validate-report exited {exit}, not 0; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(string.Empty, stdout);
    }

    /// <summary>
    /// contracts/selection-report.md, What <c>validate-report</c> checks: "every <c>browser[]</c> measurement a produced mode
    /// gives at least 0: each <c>stepCost[]</c> entry's <c>meanMicros</c> and <c>p99Micros</c>, <c>download.rawBytes</c>,
    /// <c>brotliBytes</c> and <c>gzipBytes</c>, and <c>startup.totalMs.median</c> and <c>p90</c>", and "each benchmark's
    /// <c>worldStep</c> and <c>vehicleStep</c> <c>meanNs</c> and <c>p99Ns</c> at least 0" (tasks.md T104, T106). Given the
    /// valid report with the row's one measurement below 0 (a <c>stepCost[]</c> <c>meanMicros</c> or <c>p99Micros</c>, the
    /// download's Brotli, raw or gzip bytes, startup's median or p90, a server benchmark's world-step mean or vehicle-step
    /// p99), When it is validated, Then <c>simcore vehicles select validate-report</c> exits
    /// 1, every line it prints is a <c>path: problem</c> line, the row's <c>&lt;path&gt;: is &lt;value&gt;; must be at least
    /// 0</c> line is among them, and <c>SelectionReportValidator.ValidateUtf8</c> gives exactly the lines the command printed.
    /// </summary>
    [Theory]
    [MemberData(nameof(NegativeMeasurementRows))]
    public void ANegativeMeasurementFails(string row)
    {
        var defect = NegativeMeasurements[row];
        var report = ValidReport();
        defect.Mutate(report);

        AssertFailsWith(row, report, defect.Lines);
    }

    /// <summary>
    /// contracts/selection-report.md, What <c>validate-report</c> checks: "every field above present with its type and unit,
    /// and every enumerated value known", and the measurement rules tasks.md T106 adds beyond T104's rows (US4 scenarios 1
    /// to 3 and 5; FR-023, FR-024): <c>server</c> present, null or an object labelled <c>"measurement"</c>, with a null
    /// <c>serverReason</c> beside it; Bepu's <c>server.vectorPin</c>, absent or null for every other entry; a benchmark at each
    /// of 1, 16, 64 and 256 vehicles and no other count, each once; <c>browser[]</c> an array with every mode once, in mode
    /// order, each with a known <c>mode</c> and its <c>produced</c>; a produced mode's <c>stepCost</c> present, with only the
    /// runtimes <c>chromium-worker</c> and <c>node</c> and the counts 1, 16 and 64, each once; a produced mode's
    /// <c>reason</c> present and null; an unmeasured mode with its <c>download</c> and <c>startup</c> present and null and its
    /// <c>stepCost</c> present and empty; every measurement a number System.Decimal holds, every download size a whole
    /// number and every step cost at most three decimals; and <c>allocation</c> null, or an object whose
    /// <c>bytesPer1000Steps</c> is at least 0, or null beside a non-empty <c>reason</c>. Given the valid report with the row's one defect (<c>server</c> absent or a string; its
    /// <c>label</c> <c>"benchmark"</c>; a <c>serverReason</c> beside a measured <c>server</c>; Bepu's <c>server.vectorPin</c>
    /// absent, null or blank, or Jolt's or <c>fixture</c>'s set; the 16-vehicle benchmark twice, or one at 32 vehicles;
    /// <c>browser</c> a string, its first two modes swapped, a mode twice, an unknown mode or a mode without
    /// <c>produced</c>; a produced mode's <c>stepCost</c> null, a cost in <c>firefox</c>, at 256 vehicles or twice; Bepu's
    /// unmeasured <c>aot</c> with a download, a startup or step costs, or without its <c>download</c>, <c>startup</c> or
    /// <c>stepCost</c> member; Jolt's produced <c>interp-prebuilt</c> without its <c>reason</c> member or with a reason; a
    /// step cost, a download size, a startup time or a server step time above System.Decimal's range, <c>1e400</c> among
    /// them; a download size of 1.5 bytes; a step cost of 12.34567 or 77.5004 microseconds, more than three decimals; an
    /// <c>allocation</c> that is a number, without its <c>bytesPer1000Steps</c>, at -1 bytes, or null without its
    /// <c>reason</c> member or with an empty one), When it is validated, Then <c>simcore vehicles select
    /// validate-report</c> exits 1, every line it prints is a <c>path: problem</c> line, each of the row's lines is among them,
    /// and <c>SelectionReportValidator.ValidateUtf8</c> gives exactly the lines the command printed.
    /// </summary>
    [Theory]
    [MemberData(nameof(MeasurementRuleRows))]
    public void AMeasurementRuleFails(string row)
    {
        var defect = MeasurementRules[row];
        var report = ValidReport();
        defect.Mutate(report);

        AssertFailsWith(row, report, defect.Lines);
    }

    /// <summary>
    /// The <c>divergence[]</c> rules (contracts/selection-report.md, What <c>validate-report</c> checks; tasks.md T113; US5
    /// scenario 2: "it gives, for each stream, required build and build mode, the maximum and p99 of each error, and the
    /// step and vehicle of each maximum"), one row per defect: Given the valid report with the row's one defect
    /// (<c>divergence</c> absent from a candidate or a fixture, or not an array; a result that is not an object; an unknown
    /// <c>mode</c>; a <c>build</c> another mode requires; an empty <c>stream</c>; a <c>windowSteps</c> of 0 or 1.5; a quantity
    /// or its <c>p99</c> or <c>step</c> absent; a <c>max</c> of -0.031 or <c>1e400</c>; a <c>p99</c> above its <c>max</c>; a
    /// null <c>step</c> or <c>vehicle</c> beside a maximum above 0, or a <c>vehicle</c> beside a maximum of 0; a <c>step</c>
    /// of -1 or a <c>vehicle</c> of 1.5; an unknown <c>verdict</c> on a candidate or a fixture; a mode, build and stream
    /// twice; a result on a build that did not run; or results on more streams than the build's status compared), When it
    /// is validated, Then <c>simcore vehicles select validate-report</c> exits 1, every line it prints is a <c>path:
    /// problem</c> line, the row's line is among them, and <c>SelectionReportValidator.ValidateUtf8</c> gives exactly the
    /// lines the command printed.
    /// </summary>
    [Theory]
    [MemberData(nameof(DivergenceRuleRows))]
    public void ADivergenceRuleFails(string row)
    {
        var defect = DivergenceRules[row];
        var report = ValidReport();
        defect.Mutate(report);

        AssertFailsWith(row, report, [defect.Line]);
    }

    /// <summary>
    /// contracts/selection-report.md, What <c>validate-report</c> checks: "A build may have fewer, or none" divergence
    /// results than the streams it compared, since the decision rule reads a build or stream with no result as not within
    /// bounds (contracts/decision-record.md#the-rule-per-mode; tasks.md T113). Given the valid report with one
    /// <c>divergence[]</c> result for Jolt, on <c>chromium-worker-aot</c> in <c>aot</c>, where that build compared 64
    /// streams and <c>node-aot</c> compared 64 and has none, and Bepu's four results on two of the 64 streams its builds
    /// compared, When it is validated, Then <c>SelectionReportValidator.ValidateUtf8</c> gives no problem and <c>simcore
    /// vehicles select validate-report</c> exits 0 with nothing on stdout.
    /// </summary>
    [Fact]
    public void DivergenceResultsMayCoverFewerStreamsThanABuildCompared()
    {
        var report = ValidReport();
        Set(report, "candidates[1].divergence", new JsonArray(DivergenceResult(
            "aot",
            "chromium-worker-aot",
            "vseed-001",
            Statistic(0.0125, 0.00625, 33, 2),
            NoError(),
            NoError(),
            "WithinBounds")));
        using var directory = TempDirectories.Create("selection-report-fewer-divergence");
        var path = Write(directory, report);

        var problems = SelectionReportValidator.ValidateUtf8(File.ReadAllBytes(path));
        var (exit, stdout, stderr) = SimcoreCli.Run("vehicles", "select", "validate-report", path);

        Assert.True(problems.Count == 0, $"the report has problems:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
        Assert.True(exit == 0, $"validate-report exited {exit}, not 0; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(string.Empty, stdout);
    }

    /// <summary>
    /// Writes <paramref name="report"/> and asserts that <c>validate-report</c> exits 1 printing only <c>path: problem</c>
    /// lines, among them every line of <paramref name="expected"/>, and that <c>ValidateUtf8</c> gives exactly those lines.
    /// </summary>
    private static void AssertFailsWith(string row, JsonNode report, string[] expected)
    {
        using var directory = TempDirectories.Create("selection-report-measurement");
        var path = Write(directory, report);

        var (exit, stdout, stderr) = SimcoreCli.Run("vehicles", "select", "validate-report", path);
        var problems = SelectionReportValidator.ValidateUtf8(File.ReadAllBytes(path));

        Assert.True(exit == 1, $"{row}: validate-report exited {exit}, not 1; stdout: {stdout}; stderr: {stderr}");
        var lines = Lines(stdout);
        Assert.All(lines, line => Assert.Matches(ProblemLine(), line));
        foreach (var line in expected)
        {
            Assert.True(
                Array.IndexOf(lines, line) >= 0,
                $"{row}: the problems do not include{Environment.NewLine}  {line}{Environment.NewLine}they are:{Environment.NewLine}  {string.Join(Environment.NewLine + "  ", lines)}");
        }

        Assert.Equal(lines, problems);
    }

    /// <summary>
    /// Asserts that the <c>browser[]</c> entry at <paramref name="path"/> is <paramref name="mode"/>'s, unmeasured:
    /// <c>produced</c> false with <paramref name="reason"/>, <c>download</c> and <c>startup</c> present and null, and
    /// <c>stepCost</c> empty.
    /// </summary>
    private static void AssertUnmeasured(JsonNode report, string path, string mode, string reason)
    {
        var entry = Node(report, path).AsObject();
        Assert.Equal(mode, StringOf(entry, "mode"));
        Assert.False(entry["produced"]!.GetValue<bool>(), $"{path}: should be unmeasured, produced false");
        Assert.Equal(reason, StringOf(entry, "reason"));
        Assert.True(entry.ContainsKey("download") && entry["download"] is null, $"{path}.download: should be null");
        Assert.True(entry.ContainsKey("startup") && entry["startup"] is null, $"{path}.startup: should be null");
        Assert.Empty(entry["stepCost"]!.AsArray());
    }

    /// <summary>
    /// Asserts that the entry at <paramref name="path"/> has no server benchmarks and names why: <c>server</c> present and
    /// null, <c>serverReason</c> <paramref name="reason"/>.
    /// </summary>
    private static void AssertServerUnmeasured(JsonNode report, string path, string reason)
    {
        var entry = Node(report, path).AsObject();
        Assert.True(entry.ContainsKey("server") && entry["server"] is null, $"{path}.server: should be null");
        Assert.Equal(reason, StringOf(entry, "serverReason"));
    }

    /// <summary>
    /// The valid report: three candidates and two fixtures with every member the contract's Fields table and example give
    /// them in this slice (Phase 4, and Phase 6's <c>server</c> and <c>browser[]</c>), and two status inputs, all consistent
    /// with each other.
    /// </summary>
    private static JsonObject ValidReport() => new()
    {
        ["formatVersion"] = 1,
        ["runnerClass"] = "vehicles-tests",
        ["commit"] = "local",
        ["ciRun"] = "local",
        ["vehicleRulesRevision"] = 1,
        ["selectionConfigFingerprint"] = SelectionConfigHash,
        ["vehicleConfigFingerprint"] = VehicleConfigHash,
        ["tieBand"] = 0.1m,
        ["modes"] = new JsonArray("interp-prebuilt", "interp-relinked", "aot"),
        ["fingerprint"] = new JsonObject
        {
            ["engines"] = new JsonArray(EngineFingerprint("bepu", BepuFingerprint), EngineFingerprint("jolt", JoltFingerprint), EngineFingerprint("rapier", RapierFingerprint)),
            ["vehicleRulesRevision"] = 1,
            ["vehicleConfig"] = VehicleConfigHash,
            ["selectionConfig"] = SelectionConfigHash,
            ["streams"] = new JsonArray(
                StreamChecksum("simcore/vehicles/streams/bepu/brake-to-stop.mmrs", "1f2e3d4c5b6a7980"),
                StreamChecksum("simcore/vehicles/streams/bepu/flat-accel-30hz.mmrs", "2a3b4c5d6e7f8091"),
                StreamChecksum("simcore/vehicles/streams/fixture/flat-accel-30hz.mmrs", "3b4c5d6e7f8091a2")),
        },
        ["candidates"] = new JsonArray(Bepu(), Jolt(), Rapier()),
        ["fixtures"] = new JsonArray(Fixture(), FixturePerturbed()),
        ["fixtureInputs"] = new JsonArray(PerturbedInput(), LicenseInput()),
    };

    /// <summary>
    /// Bepu: Diverged in <c>interp-prebuilt</c> (one build's record differed), Qualified in <c>interp-relinked</c>, NotBuilt in
    /// <c>aot</c> (its AOT publish failed, so the mode's required builds did not run); its vector pin, its server benchmarks
    /// measured under it, and its <c>aot</c> browser build unmeasured with its reason.
    /// </summary>
    private static JsonObject Bepu() => Entry(
        "bepu",
        "2.5.0-beta.33",
        BepuFingerprint,
        fitCheck: null,
        builds: [HostBuild("interp-prebuilt", "Built", 64.5), HostBuild("interp-relinked", "Built", 70.25), HostBuild("aot", "BuildFailed", 15.5)],
        license: License(Target("Pass", [], [], 2), Target("Pass", [], [], 2)),
        checks: PassingChecks(),
        lockEvidence: LockPassed(),
        allocation: new JsonObject { ["bytesPer1000Steps"] = null, ["reason"] = "the allocation evidence run is not built yet" },
        coverage: CoveragePassed(),
        statuses:
        [
            Status(
                "interp-prebuilt",
                "Diverged",
                [RecordDiverged("chromium-worker", "vseed-001", 40)],
                [Result("node-interp", "Match", 14, 50), Result("node-interp-nojit", "Match", 14, 50), Result("chromium-worker", "Diverged", 14, 50)],
                Resets("interp-prebuilt", "Match")),
            Qualified("interp-relinked", 14, 50),
            Status(
                "aot",
                "NotBuilt",
                [
                    Reason("BuildFailed", new JsonObject { ["build"] = "browser-host aot", ["step"] = "dotnet publish", ["lastLines"] = Lines50("mono-aot-cross output line") }),
                    Reason("BuildNotRun", new JsonObject { ["build"] = "node-aot", ["reason"] = BepuAotFailed }),
                    Reason("BuildNotRun", new JsonObject { ["build"] = "chromium-worker-aot", ["reason"] = BepuAotFailed }),
                ],
                NotRunResults("aot", BepuAotFailed),
                NotRunResets("aot", BepuAotFailed)),
        ],
        divergence: BepuDivergence(),
        server: MeasuredServer(VectorPin),
        serverReason: null,
        browser: [MeasuredMode("interp-prebuilt"), MeasuredMode("interp-relinked"), UnmeasuredMode("aot", BepuAotFailed)],
        parallelEvidence: NotMade(NotBuiltYet),
        vectorPin: VectorPinEffect);

    /// <summary>
    /// Jolt: Qualified in every mode, its native builds and hosts built, a boundary component, measured on the server and in
    /// every mode, the evidence made.
    /// </summary>
    private static JsonObject Jolt() => Entry(
        "jolt",
        "v5.7.0",
        JoltFingerprint,
        fitCheck: null,
        builds:
        [
            NativeBuild("server", "Built", 41.25),
            NativeBuild("browser-module", "Built", 38.0),
            HostBuild("interp-prebuilt", "Built", 71.5),
            HostBuild("interp-relinked", "Built", 73.0),
            HostBuild("aot", "Built", 95.25),
        ],
        license: License(
            Target(
                "Pass",
                [],
                [new JsonObject { ["component"] = "libstdc++6", ["expression"] = "GPL-3.0-or-later WITH GCC-exception-3.1", ["evidence"] = "mapped by the core-only server process" }],
                440),
            Target("Pass", [], [], 211)),
        checks: PassingChecks(),
        lockEvidence: LockPassed(),
        allocation: new JsonObject { ["bytesPer1000Steps"] = 0 },
        coverage: CoveragePassed(),
        statuses: [Qualified("interp-prebuilt", 14, 50), Qualified("interp-relinked", 14, 50), Qualified("aot", 14, 50)],
        divergence: [],
        server: MeasuredServer(vectorPin: null),
        serverReason: null,
        browser: MeasuredInEveryMode(),
        parallelEvidence: new JsonObject
        {
            // research R27: Jolt documents determinism, not thread-count independence; the run shows the shape after T183a.
            ["documented"] = false,
            ["citation"] = null,
            ["made"] = true,
            ["threads"] = new JsonArray(1, 4),
            ["sameHashes"] = true,
        },
        vectorPin: null);

    /// <summary>
    /// Rapier: NotTested in every mode, <c>FitCheckFailed</c> <c>{criterion: "c"}</c> then <c>LicenseNotAllowed</c> for the
    /// component criterion (c)'s scan blocked on both targets; no build, check, agreement or measurement ran, so its
    /// <c>builds[]</c> is empty (phase 2 did not run for it), its <c>server</c> is null and every mode's browser build is
    /// unmeasured with its reason.
    /// </summary>
    private static JsonObject Rapier() => Entry(
        "rapier",
        "0.36.1",
        RapierFingerprint,
        fitCheck: new JsonObject
        {
            ["order"] = new JsonArray("c", "b", "d", "f", "a", "e"),
            ["criteria"] = new JsonObject
            {
                ["a"] = Criterion("fail", notEvaluated: true, "not evaluated: criterion (c) failed"),
                ["b"] = Criterion("pass", notEvaluated: false, "rapier3d =0.36.1 with enhanced-determinism, simd8 off, no patch, every crate checksummed, every build command --locked"),
                ["c"] = Criterion("fail", notEvaluated: false, "foldhash 0.2.0 is Zlib on server and browser"),
                ["d"] = Criterion("pass", notEvaluated: false, "no shared file names the Rapier library, namespace or adapter types"),
                ["e"] = Criterion("fail", notEvaluated: true, "not evaluated: criterion (c) failed"),
                ["f"] = Criterion("pass", notEvaluated: false, "412 non-blank lines"),
            },
        },
        builds: [],
        license: License(Target("Blocked", [Foldhash()], [], 49), Target("Blocked", [Foldhash()], [], 41)),
        checks: NotRunChecks(RapierNotTested),
        lockEvidence: null,
        allocation: null,
        coverage: null,
        statuses: [.. Modes.Select(mode => (JsonNode)Status(
            mode,
            "NotTested",
            [
                Reason("FitCheckFailed", new JsonObject { ["criterion"] = "c" }),
                Reason("LicenseNotAllowed", new JsonObject { ["component"] = "foldhash", ["version"] = "0.2.0", ["expression"] = "Zlib" }),
            ],
            NotRunResults(mode, "skipped: NotTested decides every mode"),
            NotRunResets(mode, "skipped: NotTested decides every mode")))],
        divergence: [],
        server: null,
        serverReason: RapierNotTested,
        browser: [.. Modes.Select(mode => (JsonNode)UnmeasuredMode(mode, RapierNotTested))],
        parallelEvidence: new JsonObject
        {
            ["documented"] = true,
            ["citation"] = "research.md R27: Rapier documents bitwise-identical results for any thread-pool size with enhanced-determinism and parallel",
            ["made"] = false,
            ["reason"] = RapierNotTested,
        },
        vectorPin: null);

    /// <summary>The fixture with no fault: Qualified in every mode, measured on the server and in every mode.</summary>
    private static JsonObject Fixture() => Entry(
        "fixture",
        "fixture-1",
        FixtureFingerprint,
        fitCheck: null,
        builds: [HostBuild("interp-prebuilt", "Built", 52.5), HostBuild("interp-relinked", "Built", 55.0), HostBuild("aot", "Built", 80.75)],
        license: License(Target("Pass", [], [], 0), Target("Pass", [], [], 0)),
        checks: PassingChecks(),
        lockEvidence: LockPassed(),
        allocation: new JsonObject { ["bytesPer1000Steps"] = 0 },
        coverage: CoveragePassed(),
        statuses: [Qualified("interp-prebuilt", 14, 50), Qualified("interp-relinked", 14, 50), Qualified("aot", 14, 50)],
        divergence: [],
        server: MeasuredServer(vectorPin: null),
        serverReason: null,
        browser: MeasuredInEveryMode(),
        parallelEvidence: NotMade("the fixture engine steps single-threaded and has no parallel phase"),
        vectorPin: null);

    /// <summary>
    /// The fixture whose server license scan could not run (contracts/selection-report.md, License): its
    /// <c>license.server</c> null, NotBuilt in every mode with the one reason <c>BuildNotRun</c> <c>{build: "server",
    /// reason: "license scan: …"}</c>, so its server-side, agreement and measurement phases were skipped (its <c>server</c>
    /// null and every mode's browser build unmeasured with the skip as its reason).
    /// </summary>
    private static JsonObject FixtureWithAServerScanThatCouldNotRun()
    {
        const string ScanReason = "license scan: simcore.deps.json: not JSON ('}' is an invalid start of a value. LineNumber: 0 | BytePositionInLine: 0.)";
        const string Skipped = "skipped: NotBuilt decides every mode";
        var entry = Entry(
            "fixture",
            "fixture-1",
            FixtureFingerprint,
            fitCheck: null,
            builds: [HostBuild("interp-prebuilt", "Built", 52.5), HostBuild("interp-relinked", "Built", 55.0), HostBuild("aot", "Built", 80.75)],
            license: License(Target("Pass", [], [], 0), Target("Pass", [], [], 0)),
            checks: NotRunChecks(Skipped),
            lockEvidence: null,
            allocation: null,
            coverage: null,
            statuses: [.. Modes.Select(mode => (JsonNode)Status(
                mode,
                "NotBuilt",
                [Reason("BuildNotRun", new JsonObject { ["build"] = "server", ["reason"] = ScanReason })],
                NotRunResults(mode, Skipped),
                NotRunResets(mode, Skipped)))],
            divergence: [],
            server: null,
            serverReason: Skipped,
            browser: [.. Modes.Select(mode => (JsonNode)UnmeasuredMode(mode, Skipped))],
            parallelEvidence: NotMade("the fixture engine steps single-threaded and has no parallel phase"),
            vectorPin: null);
        entry["license"]!.AsObject()["server"] = null;
        return entry;
    }

    /// <summary>The problem a null <c>license</c> target gives without its license scan's <c>BuildNotRun</c> reason in every mode.</summary>
    private static string NullTargetProblem(string path, string target) =>
        $"{path}: is null, but not every mode has a BuildNotRun reason with build \"{target}\" and a reason starting \"license scan: \"";

    /// <summary>
    /// The fixture with <c>browser-perturb-step-15</c>: Diverged in every mode, <c>RecordDiverged</c> at step 15 of
    /// <c>flat-accel-30hz</c> on every required build, naming <c>vehicles[0].position.x</c> (US2 scenario 9).
    /// </summary>
    private static JsonObject FixturePerturbed() => Entry(
        "fixture-perturbed",
        "fixture-1",
        FixtureFingerprint,
        fitCheck: null,
        builds: [HostBuild("interp-prebuilt", "Built", 52.5), HostBuild("interp-relinked", "Built", 55.0), HostBuild("aot", "Built", 80.75)],
        license: License(Target("Pass", [], [], 0), Target("Pass", [], [], 0)),
        checks: PassingChecks(),
        lockEvidence: LockPassed(),
        allocation: new JsonObject { ["bytesPer1000Steps"] = 0 },
        coverage: CoveragePassed(),
        statuses: [.. Modes.Select(mode => (JsonNode)Perturbed(mode, 14, 50))],
        divergence: [DivergenceResult("interp-prebuilt", "chromium-worker", "flat-accel-30hz", NoError(), NoError(), NoError(), "WithinBounds")],
        server: MeasuredServer(vectorPin: null),
        serverReason: null,
        browser: MeasuredInEveryMode(),
        parallelEvidence: NotMade("the fixture engine steps single-threaded and has no parallel phase"),
        vectorPin: null);

    /// <summary>The <c>browser-perturb-step-15</c> status input: Diverged in every mode, its agreement on <c>flat-accel-30hz</c> only.</summary>
    private static JsonObject PerturbedInput() => new()
    {
        ["input"] = "browser-perturb-step-15",
        ["statuses"] = new JsonArray([.. Modes.Select(mode => (JsonNode)Perturbed(mode, 1, 0))]),
    };

    /// <summary>
    /// The <c>license-gpl-transitive</c> status input: LicenseBlocked in every mode, its agreement phase skipped, each
    /// required build <c>NotRun</c> with the skip as its reason and no <c>BuildNotRun</c> (contracts/selection-report.md#statuses).
    /// </summary>
    private static JsonObject LicenseInput() => new()
    {
        ["input"] = "license-gpl-transitive",
        ["statuses"] = new JsonArray([.. Modes.Select(mode => (JsonNode)Status(
            mode,
            "LicenseBlocked",
            [Reason("LicenseNotAllowed", new JsonObject { ["component"] = "copyleft-dependency", ["version"] = "1.0.0", ["expression"] = "GPL-3.0-only" })],
            NotRunResults(mode, "skipped: LicenseBlocked decides every mode"),
            NotRunResets(mode, "skipped: LicenseBlocked decides every mode")))]),
    };

    /// <summary>A candidate's or fixture's entry, its members in the contract example's order.</summary>
    private static JsonObject Entry(
        string candidate,
        string release,
        string fingerprint,
        JsonNode? fitCheck,
        JsonNode[] builds,
        JsonObject license,
        JsonArray checks,
        JsonNode? lockEvidence,
        JsonNode? allocation,
        JsonNode? coverage,
        JsonNode[] statuses,
        JsonNode[] divergence,
        JsonNode? server,
        string? serverReason,
        JsonNode[] browser,
        JsonObject parallelEvidence,
        string? vectorPin) => new()
        {
            ["candidate"] = candidate,
            ["identity"] = new JsonObject { ["engine"] = candidate.StartsWith("fixture", StringComparison.Ordinal) ? "fixture" : candidate, ["release"] = release, ["fingerprint"] = fingerprint },
            ["fitCheck"] = fitCheck,
            ["builds"] = new JsonArray(builds),
            ["license"] = license,
            ["checks"] = checks,
            ["lock"] = lockEvidence,
            ["allocation"] = allocation,
            ["coverage"] = coverage,
            ["statuses"] = new JsonArray(statuses),
            ["divergence"] = new JsonArray(divergence),
            ["server"] = server,
            ["serverReason"] = serverReason,
            ["browser"] = new JsonArray(browser),
            ["parallelEvidence"] = parallelEvidence,
            ["vectorPin"] = vectorPin,
        };

    /// <summary>
    /// Bepu's <c>divergence[]</c> (US5; tasks.md T113): in <c>interp-prebuilt</c>, <c>node-interp</c> on
    /// <c>flat-accel-30hz</c> with no error, <c>chromium-worker</c> on <c>flat-accel-30hz</c> within bounds with each
    /// quantity's maximum at a step and vehicle, and <c>chromium-worker</c> on <c>vseed-001</c> beyond bounds; in
    /// <c>interp-relinked</c>, <c>chromium-worker-relinked</c> on <c>flat-accel-30hz</c> with no error. Two of the 64 streams
    /// each build compared, and none in <c>aot</c>, whose builds did not run.
    /// </summary>
    private static JsonNode[] BepuDivergence() =>
    [
        DivergenceResult("interp-prebuilt", "node-interp", "flat-accel-30hz", NoError(), NoError(), NoError(), "WithinBounds"),
        DivergenceResult(
            "interp-prebuilt",
            "chromium-worker",
            "flat-accel-30hz",
            Statistic(0.031, 0.0125, 40, 1),
            Statistic(0.5, 0.25, 40, 1),
            Statistic(0.75, 0.5, 41, 2),
            "WithinBounds"),
        DivergenceResult("interp-prebuilt", "chromium-worker", "vseed-001", Statistic(0.0625, 0.03125, 52, 3), NoError(), NoError(), "BeyondBounds"),
        DivergenceResult("interp-relinked", "chromium-worker-relinked", "flat-accel-30hz", NoError(), NoError(), NoError(), "WithinBounds"),
    ];

    /// <summary>One <c>divergence[]</c> result, its members in the contract example's order, over 15 steps (30 Hz).</summary>
    private static JsonObject DivergenceResult(string mode, string build, string stream, JsonObject position, JsonObject orientation, JsonObject linearVelocity, string verdict) => new()
    {
        ["mode"] = mode,
        ["build"] = build,
        ["stream"] = stream,
        ["windowSteps"] = 15,
        ["position"] = position,
        ["orientation"] = orientation,
        ["linearVelocity"] = linearVelocity,
        ["verdict"] = verdict,
    };

    /// <summary>A divergence quantity whose maximum is above 0, at <paramref name="step"/> and <paramref name="vehicle"/>.</summary>
    private static JsonObject Statistic(double max, double p99, int step, int vehicle) => new()
    {
        ["max"] = max,
        ["p99"] = p99,
        ["step"] = step,
        ["vehicle"] = vehicle,
    };

    /// <summary>A divergence quantity with no error: <c>max</c> and <c>p99</c> 0, naming no step or vehicle.</summary>
    private static JsonObject NoError() => new()
    {
        ["max"] = 0.0,
        ["p99"] = 0.0,
        ["step"] = null,
        ["vehicle"] = null,
    };

    /// <summary>
    /// A measured <c>server</c> (FR-023; contracts/selection-report.md, Fields and Example): <c>label: "measurement"</c> and
    /// one benchmark per vehicle count, 1, 16, 64 and 256, each the mean and p99 of a world step and of a vehicle step; Bepu's
    /// also carries its <c>vectorPin</c> (US4 scenario 1, research R8).
    /// </summary>
    private static JsonObject MeasuredServer(string? vectorPin)
    {
        var server = new JsonObject
        {
            ["label"] = "measurement",
            ["vehicleCounts"] = new JsonArray([.. ServerBenchmarks.Select(benchmark => (JsonNode)new JsonObject
            {
                ["vehicles"] = benchmark.Vehicles,
                ["worldStep"] = new JsonObject { ["meanNs"] = benchmark.WorldMeanNs, ["p99Ns"] = benchmark.WorldP99Ns },
                ["vehicleStep"] = new JsonObject { ["meanNs"] = benchmark.VehicleMeanNs, ["p99Ns"] = benchmark.VehicleP99Ns },
            })]),
        };
        if (vectorPin is not null)
        {
            server["vectorPin"] = vectorPin;
        }

        return server;
    }

    /// <summary>A measured browser build in every mode, in mode order.</summary>
    private static JsonNode[] MeasuredInEveryMode() => [.. Modes.Select(mode => (JsonNode)MeasuredMode(mode))];

    /// <summary>
    /// A produced mode's <c>browser[]</c> entry (FR-024; contracts/selection-report.md, Fields and Example): <c>produced</c>
    /// true with a null <c>reason</c>, the download added (raw, Brotli and gzip bytes), startup over 10 cold starts, and the
    /// step cost in <c>chromium-worker</c> and <c>node</c> at 1, 16 and 64 vehicles.
    /// </summary>
    private static JsonObject MeasuredMode(string mode) => new()
    {
        ["mode"] = mode,
        ["produced"] = true,
        ["reason"] = null,
        ["download"] = new JsonObject { ["rawBytes"] = 2060345, ["brotliBytes"] = 512000, ["gzipBytes"] = 665600 },
        ["startup"] = new JsonObject { ["coldStarts"] = 10, ["totalMs"] = new JsonObject { ["median"] = 210.4m, ["p90"] = 233.1m } },
        ["stepCost"] = new JsonArray([.. StepCosts.Select(cost => (JsonNode)new JsonObject
        {
            ["runtime"] = cost.Runtime,
            ["vehicles"] = cost.Vehicles,
            ["meanMicros"] = cost.MeanMicros,
            ["p99Micros"] = cost.P99Micros,
        })]),
    };

    /// <summary>
    /// An unmeasured mode's <c>browser[]</c> entry (FR-024: named with its reason): <c>produced</c> false with
    /// <paramref name="reason"/>, <c>download</c> and <c>startup</c> null, no step cost.
    /// </summary>
    private static JsonObject UnmeasuredMode(string mode, string reason) => new()
    {
        ["mode"] = mode,
        ["produced"] = false,
        ["reason"] = reason,
        ["download"] = null,
        ["startup"] = null,
        ["stepCost"] = new JsonArray(),
    };

    /// <summary><paramref name="count"/> vehicles as a problem line names them: <c>1 vehicle</c>, <c>16 vehicles</c>.</summary>
    private static string Vehicles(int count) =>
        count == 1 ? "1 vehicle" : string.Create(CultureInfo.InvariantCulture, $"{count} vehicles");

    private static JsonObject EngineFingerprint(string engine, string fingerprint) => new() { ["engine"] = engine, ["fingerprint"] = fingerprint };

    private static JsonObject StreamChecksum(string path, string checksum) => new() { ["path"] = path, ["checksum"] = checksum };

    /// <summary>A browser host's publish outcome in one mode (<c>builds[]</c>).</summary>
    private static JsonObject HostBuild(string mode, string outcome, double seconds) => new()
    {
        ["target"] = "browser-host",
        ["mode"] = mode,
        ["outcome"] = outcome,
        ["seconds"] = seconds,
    };

    /// <summary>A native build's outcome, which has no mode (<c>builds[]</c>).</summary>
    private static JsonObject NativeBuild(string target, string outcome, double seconds) => new()
    {
        ["target"] = target,
        ["mode"] = null,
        ["outcome"] = outcome,
        ["seconds"] = seconds,
    };

    /// <summary>A build that did not run: <c>BuildNotRun</c> with <paramref name="reason"/> and <c>seconds</c> null.</summary>
    private static JsonObject NotRunBuild(string target, string? mode, string reason) => new()
    {
        ["target"] = target,
        ["mode"] = mode,
        ["outcome"] = "BuildNotRun",
        ["seconds"] = null,
        ["reason"] = reason,
    };

    private static JsonObject License(JsonObject server, JsonObject browser) => new() { ["server"] = server, ["browser"] = browser };

    /// <summary>One target's license result, in the shape of contracts/license-scan.md#output.</summary>
    private static JsonObject Target(string verdict, JsonNode[] blocked, JsonNode[] boundary, int componentCount) => new()
    {
        ["verdict"] = verdict,
        ["blocked"] = new JsonArray(blocked),
        ["boundary"] = new JsonArray(boundary),
        ["componentCount"] = componentCount,
    };

    private static JsonObject Foldhash() => new()
    {
        ["component"] = "foldhash",
        ["version"] = "0.2.0",
        ["expression"] = "Zlib",
        ["reason"] = "LicenseNotAllowed",
    };

    private static JsonObject Criterion(string verdict, bool notEvaluated, string evidence) => new()
    {
        ["verdict"] = verdict,
        ["notEvaluated"] = notEvaluated,
        ["evidence"] = evidence,
    };

    /// <summary>One passing check per US1 scenario 1 to 12, in order.</summary>
    private static JsonArray PassingChecks() => new JsonArray([.. PassingValues.Select(check => (JsonNode)new JsonObject
    {
        ["scenario"] = check.Scenario,
        ["stream"] = check.Stream,
        ["verdict"] = "Pass",
        ["measured"] = Values(check.Measured),
        ["bounds"] = Values(check.Bounds),
    })]);

    /// <summary>One check per US1 scenario 1 to 12 that did not run, each with <paramref name="reason"/>.</summary>
    private static JsonArray NotRunChecks(string reason) => new JsonArray([.. Scenarios.Select(scenario => (JsonNode)new JsonObject
    {
        ["scenario"] = scenario,
        ["stream"] = null,
        ["verdict"] = "NotRun",
        ["measured"] = new JsonObject(),
        ["bounds"] = new JsonObject(),
        ["reason"] = reason,
    })]);

    private static JsonObject Values((string Name, double Value)[] values)
    {
        var members = new JsonObject();
        foreach (var (name, value) in values)
        {
            members[name] = value;
        }

        return members;
    }

    private static JsonObject LockPassed() => new()
    {
        ["verdict"] = "Pass",
        ["counted"] = new JsonArray(),
        ["linkedLockSymbols"] = new JsonArray(),
        ["nativeAllocations"] = 0,
    };

    private static JsonObject CoveragePassed() => new() { ["verdict"] = "Pass", ["misses"] = new JsonArray() };

    /// <summary>A failed coverage check with one miss, <paramref name="seed"/> and <paramref name="condition"/>.</summary>
    private static JsonObject CoverageFailed(double seed, string condition) => new()
    {
        ["verdict"] = "Fail",
        ["misses"] = new JsonArray(new JsonObject { ["seed"] = seed, ["condition"] = condition }),
    };

    /// <summary>Parallel-phase evidence not documented and not made, with <paramref name="reason"/>.</summary>
    private static JsonObject NotMade(string reason) => new()
    {
        ["documented"] = false,
        ["citation"] = null,
        ["made"] = false,
        ["reason"] = reason,
    };

    /// <summary>A status in one mode.</summary>
    private static JsonObject Status(string mode, string status, JsonNode[] reasons, JsonNode[] builds, JsonNode[] reset) => new()
    {
        ["mode"] = mode,
        ["status"] = status,
        ["reasons"] = new JsonArray(reasons),
        ["builds"] = new JsonArray(builds),
        ["reset"] = new JsonArray(reset),
    };

    /// <summary>A Qualified status: every required build Match on the given streams, every reset Match, no reason.</summary>
    private static JsonObject Qualified(string mode, int named, int generated) => Status(
        mode,
        "Qualified",
        [],
        [.. RequiredBuilds[mode].Select(build => (JsonNode)Result(build, "Match", named, generated))],
        Resets(mode, "Match"));

    /// <summary>
    /// The perturbed fixture's status in one mode: Diverged, <c>RecordDiverged</c> at step 15 of <c>flat-accel-30hz</c> on
    /// every required build, the resets Match (the full runs are perturbed, the windows are not).
    /// </summary>
    private static JsonObject Perturbed(string mode, int named, int generated) => Status(
        mode,
        "Diverged",
        [.. RequiredBuilds[mode].Select(build => (JsonNode)RecordDiverged(build, "flat-accel-30hz", 15))],
        [.. RequiredBuilds[mode].Select(build => (JsonNode)Result(build, "Diverged", named, generated))],
        Resets(mode, "Match"));

    /// <summary>A required build's result that ran, with the streams compared on it (SC-001).</summary>
    private static JsonObject Result(string build, string result, int named, int generated) => new()
    {
        ["build"] = build,
        ["result"] = result,
        ["streams"] = new JsonObject { ["named"] = named, ["generated"] = generated },
    };

    /// <summary>Every required build of <paramref name="mode"/> <c>NotRun</c> with <paramref name="reason"/>, no stream compared.</summary>
    private static JsonNode[] NotRunResults(string mode, string reason) =>
    [
        .. RequiredBuilds[mode].Select(build => (JsonNode)new JsonObject
        {
            ["build"] = build,
            ["result"] = "NotRun",
            ["reason"] = reason,
            ["streams"] = new JsonObject { ["named"] = 0, ["generated"] = 0 },
        }),
    ];

    private static JsonNode[] Resets(string mode, string result) =>
        [.. RequiredBuilds[mode].Select(build => (JsonNode)new JsonObject { ["build"] = build, ["result"] = result })];

    private static JsonNode[] NotRunResets(string mode, string reason) =>
        [.. RequiredBuilds[mode].Select(build => (JsonNode)new JsonObject { ["build"] = build, ["result"] = "NotRun", ["reason"] = reason })];

    private static JsonObject Reason(string code, JsonObject details) => new() { ["code"] = code, ["details"] = details };

    /// <summary>A <c>BehaviorCheckFailed</c> reason: US1 scenario 2's stopping distance beyond its bound.</summary>
    private static JsonObject BehaviorCheckFailed() => Reason(
        "BehaviorCheckFailed",
        new JsonObject
        {
            ["scenario"] = "US1.2",
            ["measured"] = new JsonObject { ["distanceFraction"] = 1.31 },
            ["bound"] = new JsonObject { ["maxDistanceFraction"] = 1.2 },
        });

    private static JsonObject RecordDiverged(string build, string stream, int step) => Reason(
        "RecordDiverged",
        new JsonObject { ["build"] = build, ["stream"] = stream, ["step"] = step, ["fields"] = new JsonArray("vehicles[0].position.x") });

    /// <summary>Fifty numbered lines, as a failed build's <c>lastLines</c>.</summary>
    private static JsonArray Lines50(string prefix) =>
        new JsonArray([.. Enumerable.Range(71, 50).Select(n => (JsonNode)string.Create(CultureInfo.InvariantCulture, $"{prefix} {n} of 120"))]);

    /// <summary>The node at <paramref name="path"/> (015's validator syntax).</summary>
    /// <exception cref="ArgumentException">The path names no node of the report.</exception>
    private static JsonNode Node(JsonNode root, string path)
    {
        var current = root;
        foreach (var step in Steps(path))
        {
            current = Child(current, step, path);
        }

        return current;
    }

    /// <summary>Sets the member or element at <paramref name="path"/>, adding a member the object does not have.</summary>
    private static void Set(JsonNode root, string path, JsonNode? value)
    {
        var steps = Steps(path);
        var parent = root;
        foreach (var step in steps.Take(steps.Count - 1))
        {
            parent = Child(parent, step, path);
        }

        if (steps[^1].Member is { } name)
        {
            parent.AsObject()[name] = value;
        }
        else
        {
            parent.AsArray()[steps[^1].Index] = value;
        }
    }

    /// <summary>Removes the member or element at <paramref name="path"/>.</summary>
    private static void Remove(JsonNode root, string path)
    {
        var steps = Steps(path);
        var parent = root;
        foreach (var step in steps.Take(steps.Count - 1))
        {
            parent = Child(parent, step, path);
        }

        if (steps[^1].Member is { } name)
        {
            if (!parent.AsObject().Remove(name))
            {
                throw new ArgumentException($"\"{path}\" is not a path in the report.", nameof(path));
            }
        }
        else
        {
            parent.AsArray().RemoveAt(steps[^1].Index);
        }
    }

    /// <summary>Swaps the elements <paramref name="i"/> and <paramref name="j"/> of the array at <paramref name="path"/>.</summary>
    private static void Swap(JsonNode root, string path, int i, int j)
    {
        var array = Node(root, path).AsArray();
        var first = array[i]!.DeepClone();
        var second = array[j]!.DeepClone();
        array[i] = second;
        array[j] = first;
    }

    /// <summary>Removes every object of the array at <paramref name="path"/> that <paramref name="match"/> selects.</summary>
    /// <exception cref="ArgumentException">No object of the array is selected, so the row would change nothing.</exception>
    private static void RemoveEntries(JsonNode root, string path, Func<JsonObject, bool> match)
    {
        var array = Node(root, path).AsArray();
        var indexes = Enumerable.Range(0, array.Count).Where(i => array[i] is JsonObject entry && match(entry)).ToList();
        if (indexes.Count == 0)
        {
            throw new ArgumentException($"\"{path}\" holds no entry to remove.", nameof(path));
        }

        for (var k = indexes.Count - 1; k >= 0; k--)
        {
            array.RemoveAt(indexes[k]);
        }
    }

    /// <summary>The whole number at <paramref name="member"/> of <paramref name="entry"/>, or null when it holds none.</summary>
    private static int? WholeNumber(JsonObject entry, string member) =>
        entry[member] is JsonValue value && value.TryGetValue<int>(out var number) ? number : null;

    /// <summary>The string at <paramref name="member"/> of <paramref name="entry"/>, or null when it holds none.</summary>
    private static string? StringOf(JsonObject entry, string member) =>
        entry[member] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    private static JsonNode Child(JsonNode node, PathStep step, string path) =>
        (step.Member is { } name ? node.AsObject()[name] : node.AsArray()[step.Index])
        ?? throw new ArgumentException($"\"{path}\" is not a path in the report.", nameof(path));

    /// <summary>The steps of a path: each dot-separated member name, then its <c>[i]</c> indexes.</summary>
    private static List<PathStep> Steps(string path)
    {
        var steps = new List<PathStep>();
        foreach (var segment in path.Split('.'))
        {
            var bracket = segment.IndexOf('[', StringComparison.Ordinal);
            steps.Add(new PathStep(bracket < 0 ? segment : segment[..bracket], 0));
            while (bracket >= 0)
            {
                var close = segment.IndexOf(']', bracket);
                steps.Add(new PathStep(null, int.Parse(segment[(bracket + 1)..close], NumberStyles.None, CultureInfo.InvariantCulture)));
                bracket = segment.IndexOf('[', close);
            }
        }

        return steps;
    }

    /// <summary>Writes <paramref name="report"/> as compact UTF-8 JSON with no byte order mark and returns its path.</summary>
    private static string Write(TempDirectory directory, JsonNode report) => WriteText(directory, report.ToJsonString(Output));

    private static string WriteText(TempDirectory directory, string text)
    {
        var path = directory.Combine("report.json");
        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return path;
    }

    /// <summary><paramref name="report"/>'s JSON followed by spaces, so the file is exactly <paramref name="bytes"/> bytes long.</summary>
    private static string Padded(JsonNode report, int bytes)
    {
        var json = report.ToJsonString(Output);
        var length = Encoding.UTF8.GetByteCount(json);
        Assert.True(length < bytes, $"the valid report is {length} bytes, not under {bytes}");
        return json + new string(' ', bytes - length);
    }

    private static string[] Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>A <c>path: problem</c> line: a path with no space, a colon, a space and the problem.</summary>
    [GeneratedRegex(@"^\S+: \S.*$", RegexOptions.CultureInvariant)]
    private static partial Regex ProblemLine();

    /// <summary>One step of a path: a member name, or an array index when <see cref="Member"/> is null.</summary>
    private readonly record struct PathStep(string? Member, int Index);

    /// <summary>A defect row: the change made to the valid report and the <c>path: problem</c> line it must give.</summary>
    private sealed record Defect(Action<JsonNode> Mutate, string Line);

    /// <summary>A passing check: its scenario, the stream its values come from, and its measured values and bounds by name.</summary>
    private sealed record PassingCheck(string Scenario, string Stream, (string Name, double Value)[] Measured, (string Name, double Value)[] Bounds);

    /// <summary>
    /// A measurement row: the change made to the valid report and every <c>path: problem</c> line it must give, one per
    /// measurement it leaves missing.
    /// </summary>
    private sealed record MeasurementDefect(Action<JsonNode> Mutate, string[] Lines);

    /// <summary>One server benchmark: its vehicle count and the world step's and the vehicle step's mean and p99, in nanoseconds.</summary>
    private sealed record ServerBenchmark(int Vehicles, int WorldMeanNs, int WorldP99Ns, int VehicleMeanNs, int VehicleP99Ns);

    /// <summary>One step cost of a produced mode: its runtime, its vehicle count, and its mean and p99 in microseconds.</summary>
    private sealed record StepCost(string Runtime, int Vehicles, decimal MeanMicros, decimal P99Micros);
}
