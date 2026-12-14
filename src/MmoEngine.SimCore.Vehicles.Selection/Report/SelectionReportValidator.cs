using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using MmoEngine.SimCore.Vehicles.Selection.License;
using MmoEngine.SimCore.Vehicles.Selection.Orchestration;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Server.Checks;

namespace MmoEngine.SimCore.Vehicles.Selection.Report;

/// <summary>
/// The checks of <c>simcore vehicles select validate-report</c>
/// (specs/016-vehicle-physics-selection/contracts/selection-report.md, What <c>validate-report</c> checks; FR-018,
/// SC-001), with 015's <c>measure validate-report</c> conventions: one <c>path: problem</c> line per problem, paths of
/// dot-separated member names and <c>[i]</c> indexes from the root, strict UTF-8, repeated members refused, and malformed
/// JSON the one problem <c>$: is not valid JSON (…)</c>.
/// </summary>
/// <remarks>
/// <para>
/// The walk goes in the report's member order: the top-level members, <c>fingerprint</c>, each <c>candidates[]</c> entry,
/// each <c>fixtures[]</c> entry and each <c>fixtureInputs[]</c> entry, then the strings (no absolute path, no clock time).
/// It checks exactly the three candidates and the two fixtures in order, each with one status per mode; each status's
/// required builds exactly the mode's, each with one result and its <c>streams</c>; each status consistent with all its
/// reasons and results under FR-037's order (the reasons in row order and the first one's row the status's, a Qualified
/// status with every build and reset result <c>Match</c>, and each <c>Diverged</c> result and each <c>NotRun</c> build not
/// skipped with its reason naming the build); every reason's details for its code; Rapier's fit check with six criteria and every
/// other entry's null, and Rapier's statuses agreeing with its fit check (FR-030: with a criterion failed, every mode's
/// first reason <c>FitCheckFailed</c> naming the first failed criterion, no <c>FitCheckFailed</c> reason naming a
/// criterion that passed, and <c>builds[]</c> empty, since phase 2 does not run); one <c>checks[]</c> entry per US1
/// scenario 1 to 12 in order, a <c>NotRun</c> one with its reason; each <c>license</c> target's four members, or a null
/// target beside the <c>BuildNotRun</c> reason of its license scan in every mode; each <c>builds[]</c> entry's
/// <c>seconds</c>; <c>parallelEvidence</c> and <c>vectorPin</c>; the <c>fingerprint</c> against the top-level fingerprints
/// and each candidate's identity, its streams in path order; the <c>tieBand</c> the decision applies, from 0 to 1 as the
/// selection configuration allows it; <c>fixtureInputs[]</c> in name order; and every enumerated value. The measurements
/// (tasks.md T106; US4 scenario 5, FR-023, FR-024): a <c>server</c>, null or <c>label: "measurement"</c> with one
/// benchmark per vehicle count 1, 16, 64 and 256 and Bepu's <c>vectorPin</c>; its <c>serverReason</c>, the reason
/// beside a null <c>server</c> and null beside a measured one; and <c>browser[]</c>, required, one entry per mode in mode
/// order, a produced mode with its <c>download</c>, its <c>startup</c> over exactly 10 cold starts and a
/// <c>stepCost[]</c> entry per runtime and vehicle count, an unmeasured one with its <c>reason</c>; every step cost, step
/// time, startup time and download size from 0 to <see cref="decimal.MaxValue"/>, since the decision rule reads them as
/// <see cref="decimal"/>, and every download size a whole number. So every candidate and fixture either holds each
/// measurement or names why it does not (Phase 6 review).
/// The divergence results (tasks.md T113; US5): <c>divergence[]</c>, required, each result with a mode, a build required
/// in it, a stream, a positive whole <c>windowSteps</c>, each quantity's <c>max</c> and <c>p99</c> finite and at least 0
/// with <c>p99</c> at most <c>max</c> and its <c>step</c> and <c>vehicle</c> null exactly when <c>max</c> is 0, and a
/// verdict; each mode, build and stream once, and no build with results on more streams than its status compared. A build
/// may have fewer, or none: the decision rule reads a build or stream with no result as not within bounds.
/// No number is judged against a threshold (Principle VI).
/// </para>
/// <para>
/// A candidate's <c>identity.release</c> and <c>identity.fingerprint</c> are null when its pin file is not committed
/// (Jolt in slice 1), as its <c>fingerprint.engines[]</c> entry is.
/// </para>
/// </remarks>
public static partial class SelectionReportValidator
{
    /// <summary>The largest report <c>validate-report</c> reads: 16 MiB.</summary>
    public const int MaxFileLength = 16 * 1024 * 1024;

    private static readonly string[] Candidates = [EngineCatalog.Bepu, EngineCatalog.Jolt, EngineCatalog.Rapier];

    private static readonly string[] Fixtures = [EngineCatalog.Fixture, SelectionRunOptions.FixturePerturbed];

    private static readonly string[] Statuses = ["Qualified", "Diverged", "Failed", "NotBuilt", "NotTested", "LicenseBlocked"];

    private static readonly string[] PerBuildResults = ["Match", "Diverged", "NotRun"];

    private static readonly string[] CheckVerdicts = ["Pass", "Fail", "NotRun"];

    private static readonly string[] BuildOutcomes = ["Built", "BuildFailed", "BuildTimedOut", "BuildNotRun"];

    private static readonly string[] BuildTargets = ["server", "browser-module", "evidence-threaded", "browser-host"];

    private static readonly string[] LicenseVerdicts = ["Pass", "Blocked"];

    private static readonly string[] LicenseTargets = ["server", "browser"];

    private static readonly string[] LicenseMembers = ["verdict", "blocked", "boundary", "componentCount"];

    /// <summary>A <c>blocked[]</c> item's <c>reason</c>: the classifier's failures (license-scan.md, Output).</summary>
    private static readonly string[] LicenseFailures = System.Enum.GetNames<LicenseFailure>();

    /// <summary>A coverage miss's <c>condition</c>: <c>CoverageCheck</c>'s three conditions, in the misses' order.</summary>
    private static readonly string[] CoverageConditions =
        [CoverageCheck.PathCondition, CoverageCheck.ContactCondition, CoverageCheck.AirborneCondition];

    /// <summary>The largest seed a generated stream has (<c>--seeds</c> takes 1 to 999).</summary>
    private const int MaxSeed = 999;

    /// <summary>The start of the <c>BuildNotRun</c> reason a license scan that could not run gives (<c>license scan: …</c>).</summary>
    private const string LicenseScanReason = SelectionRun.LicensePhaseName + ": ";

    private static readonly string[] FitCheckOrder = ["c", "b", "d", "f", "a", "e"];

    /// <summary>A server benchmark's step times.</summary>
    private static readonly string[] StepTimes = ["worldStep", "vehicleStep"];

    /// <summary>A produced mode's download sizes.</summary>
    private static readonly string[] DownloadSizes = ["rawBytes", "brotliBytes", "gzipBytes"];

    /// <summary>The <c>browser[]</c> members an unmeasured mode has null.</summary>
    private static readonly string[] UnmeasuredNull = ["download", "startup"];

    /// <summary>A divergence result's quantities, each <c>{max, p99, step, vehicle}</c>.</summary>
    private static readonly string[] DivergenceQuantities = ["position", "orientation", "linearVelocity"];

    /// <summary>A divergence result's verdicts.</summary>
    private static readonly string[] DivergenceVerdicts = System.Enum.GetNames<DivergenceVerdict>();

    /// <summary>The members of a divergence statistic that name its maximum.</summary>
    private static readonly string[] MaximumPlace = ["step", "vehicle"];

    /// <summary>
    /// The problem of a measurement above <see cref="decimal.MaxValue"/>: the decision rule reads the report's numbers as
    /// <see cref="decimal"/> (research R25), so a measurement must be one it can hold.
    /// </summary>
    private static readonly string AboveDecimalRange = "must be at most " + decimal.MaxValue.ToString(CultureInfo.InvariantCulture);

    private static readonly string[] FitCheckVerdicts = ["pass", "fail"];

    private static readonly string[] Scenarios = [.. Enumerable.Range(1, 12).Select(n => string.Create(CultureInfo.InvariantCulture, $"US1.{n}"))];

    private static readonly JsonDocumentOptions DocumentOptions = new() { AllowDuplicateProperties = false };

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly JsonSerializerOptions CompactOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Every problem of the report file <paramref name="utf8"/>, as read from disk: a leading UTF-8 byte-order mark is
    /// skipped and the rest decoded strictly; bytes that are not UTF-8 are the one problem <c>$: is not valid JSON (…)</c>.
    /// </summary>
    public static IReadOnlyList<string> ValidateUtf8(ReadOnlySpan<byte> utf8)
    {
        if (utf8.StartsWith("﻿"u8))
        {
            utf8 = utf8[3..];
        }

        string json;
        try
        {
            json = StrictUtf8.GetString(utf8);
        }
        catch (DecoderFallbackException ex)
        {
            return [NotValidJson(ex.Message)];
        }

        return Validate(json);
    }

    /// <summary>Every problem of the report <paramref name="json"/>; empty when it is valid.</summary>
    /// <exception cref="ArgumentNullException">The text is null.</exception>
    public static IReadOnlyList<string> Validate(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, DocumentOptions);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return [NotValidJson(ex.Message)];
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return ["$: must be an object"];
            }

            var walk = new Walk();
            try
            {
                walk.Report(root);
            }
            catch (InvalidOperationException ex)
            {
                // A string whose escapes leave an unpaired surrogate cannot be read.
                return [NotValidJson(ex.Message)];
            }

            return walk.Problems;
        }
    }

    private static string NotValidJson(string reason) => $"$: is not valid JSON ({reason})";

    /// <summary><paramref name="names"/> as <c>a, b or c</c>.</summary>
    private static string OneOf(IReadOnlyList<string> names) =>
        names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " or " + names[^1];

    /// <summary>A value as the problem shows it: its compact JSON text.</summary>
    private static string Shown(JsonElement value) => JsonSerializer.Serialize(value, CompactOptions);

    [GeneratedRegex("^[0-9a-f]{16}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Hex16();

    [GeneratedRegex("^[0-9a-f]{40}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Commit();

    [GeneratedRegex("^[0-9]+\\z", RegexOptions.CultureInvariant)]
    private static partial Regex CiRun();

    /// <summary>One validation pass, collecting its problems in order.</summary>
    private sealed class Walk
    {
        private readonly Dictionary<string, string?> _identities = new(StringComparer.Ordinal);

        public List<string> Problems { get; } = [];

        public void Report(JsonElement root)
        {
            Number(root, "formatVersion", "formatVersion", v => v == SelectionReport.FormatVersion, "must be 1");
            Text(root, "runnerClass", "runnerClass", v => v.Trim().Length > 0, "must not be empty");
            Text(root, "commit", "commit", v => v == SelectionReport.Local || Commit().IsMatch(v), "must be 40 lowercase hex digits or local");
            Text(root, "ciRun", "ciRun", v => v == SelectionReport.Local || CiRun().IsMatch(v), "must be a run number or local");
            Number(root, "vehicleRulesRevision", "vehicleRulesRevision", v => v >= 1, "must be a positive whole number");
            Text(root, "selectionConfigFingerprint", "selectionConfigFingerprint", Hex16().IsMatch, "must be 16 lowercase hex digits");
            Text(root, "vehicleConfigFingerprint", "vehicleConfigFingerprint", Hex16().IsMatch, "must be 16 lowercase hex digits");
            if (Member(root, "tieBand", "tieBand") is { } band
                && (band.ValueKind != JsonValueKind.Number || !band.TryGetDecimal(out var value) || value < 0m || value > 1m))
            {
                Problems.Add($"tieBand: is {Shown(band)}; must be a number from 0 to 1");
            }

            if (Member(root, "modes", "modes") is { } modes
                && (modes.ValueKind != JsonValueKind.Array || !modes.EnumerateArray().Select(m => m.ValueKind == JsonValueKind.String ? m.GetString() : null).SequenceEqual(StatusTable.Modes)))
            {
                Problems.Add($"modes: is {Shown(modes)}; must be [\"interp-prebuilt\",\"interp-relinked\",\"aot\"]");
            }

            Entries(root, "candidates", Candidates, "candidate");
            Entries(root, "fixtures", Fixtures, "fixture");
            Fingerprint(root);
            FixtureInputs(root);
            Strings(root, string.Empty);
        }

        /// <summary><c>candidates</c> or <c>fixtures</c>: exactly <paramref name="expected"/>, in order, each entry checked.</summary>
        private void Entries(JsonElement root, string member, string[] expected, string kind)
        {
            if (ArrayOf(root, member, member) is not { } entries)
            {
                return;
            }

            var names = new List<string?>();
            var index = 0;
            foreach (var entry in entries.EnumerateArray())
            {
                var path = Index(member, index);
                string? name = null;
                if (entry.ValueKind != JsonValueKind.Object)
                {
                    Problems.Add($"{path}: must be an object");
                }
                else if (Text(entry, "candidate", path + ".candidate", _ => true, string.Empty) is { } found)
                {
                    name = found;
                    if (index >= expected.Length)
                    {
                        Problems.Add($"{path}.candidate: is {Quoted(found)}; {member} holds exactly {OneOf(expected).Replace(" or ", " and ", StringComparison.Ordinal)}");
                    }
                    else if (!string.Equals(found, expected[index], StringComparison.Ordinal))
                    {
                        Problems.Add($"{path}.candidate: is {Quoted(found)}; must be {Quoted(expected[index])}");
                    }

                    Entry(entry, path, found);
                }

                names.Add(name);
                index++;
            }

            foreach (var name in expected.Where(name => !names.Contains(name)))
            {
                Problems.Add($"{member}: has no {name} {kind}");
            }
        }

        /// <summary>One candidate's or fixture's entry.</summary>
        private void Entry(JsonElement entry, string path, string name)
        {
            var engine = name == SelectionRunOptions.FixturePerturbed ? EngineCatalog.Fixture : name;
            Identity(entry, path, name, engine);
            FitCheck(entry, path, name);
            Builds(entry, path);
            License(entry, path);
            Checks(entry, path);
            Nullable(entry, "lock", path + ".lock", value => LockEvidence(value, path + ".lock"));
            Nullable(entry, "allocation", path + ".allocation", value => Allocation(value, path + ".allocation"));
            Nullable(entry, "coverage", path + ".coverage", value => Coverage(value, path + ".coverage"));
            if (ArrayOf(entry, "statuses", path + ".statuses") is { } statuses)
            {
                ModeStatuses(statuses, path + ".statuses");
            }

            Divergence(entry, path);

            Nullable(entry, "server", path + ".server", value => Server(value, path + ".server", name));
            ServerReason(entry, path);
            if (Member(entry, "browser", path + ".browser") is { } browser)
            {
                Browser(browser, path + ".browser");
            }

            ParallelEvidence(entry, path);
            VectorPin(entry, path, name);
        }

        private void Identity(JsonElement entry, string path, string name, string engine)
        {
            if (Object(entry, "identity", path + ".identity") is not { } identity)
            {
                return;
            }

            var at = path + ".identity";
            Text(identity, "engine", at + ".engine", v => v == engine, $"must be {Quoted(engine)}");
            NullableText(identity, "release", at + ".release", v => v.Length > 0, "must not be empty");
            var fingerprint = NullableText(identity, "fingerprint", at + ".fingerprint", Hex16().IsMatch, "must be 16 lowercase hex digits or null");
            _identities[name] = fingerprint;
        }

        private void FitCheck(JsonElement entry, string path, string name)
        {
            var at = path + ".fitCheck";
            var present = entry.TryGetProperty("fitCheck", out var fitCheck);
            if (name != EngineCatalog.Rapier)
            {
                if (!present)
                {
                    Problems.Add($"{at}: is required");
                }
                else if (fitCheck.ValueKind != JsonValueKind.Null)
                {
                    Problems.Add($"{at}: must be null for {name}");
                }

                return;
            }

            if (!present || fitCheck.ValueKind == JsonValueKind.Null)
            {
                Problems.Add($"{at}: is required for {EngineCatalog.Rapier}");
                return;
            }

            if (fitCheck.ValueKind != JsonValueKind.Object)
            {
                Problems.Add($"{at}: must be an object");
                return;
            }

            if (Member(fitCheck, "order", at + ".order") is { } order
                && (order.ValueKind != JsonValueKind.Array || !order.EnumerateArray().Select(c => c.ValueKind == JsonValueKind.String ? c.GetString() : null).SequenceEqual(FitCheckOrder)))
            {
                Problems.Add($"{at}.order: is {Shown(order)}; must be [\"c\",\"b\",\"d\",\"f\",\"a\",\"e\"]");
            }

            if (Object(fitCheck, "criteria", at + ".criteria") is not { } criteria)
            {
                return;
            }

            foreach (var criterion in FitCheckOrder.Order(StringComparer.Ordinal))
            {
                if (!criteria.TryGetProperty(criterion, out var value))
                {
                    Problems.Add($"{at}.criteria: has no criterion {criterion}");
                    continue;
                }

                var c = $"{at}.criteria.{criterion}";
                if (value.ValueKind != JsonValueKind.Object)
                {
                    Problems.Add($"{c}: must be an object");
                    continue;
                }

                Enum(value, "verdict", c + ".verdict", FitCheckVerdicts);
                Boolean(value, "notEvaluated", c + ".notEvaluated");
                Text(value, "evidence", c + ".evidence", v => v.Length > 0, "must not be empty");
            }

            var failed = new List<string>();
            foreach (var criterion in FitCheckOrder)
            {
                if (!criteria.TryGetProperty(criterion, out var value)
                    || value.ValueKind != JsonValueKind.Object
                    || !value.TryGetProperty("verdict", out var verdict)
                    || verdict.ValueKind != JsonValueKind.String
                    || Array.IndexOf(FitCheckVerdicts, verdict.GetString()) < 0)
                {
                    // A criterion with no verdict is its own problem above; the statuses cannot be held to it.
                    return;
                }

                if (verdict.GetString() == "fail")
                {
                    failed.Add(criterion);
                }
            }

            FitCheckStatuses(entry, path, failed);
            if (failed.Count > 0
                && entry.TryGetProperty("builds", out var builds)
                && builds.ValueKind == JsonValueKind.Array
                && builds.GetArrayLength() > 0)
            {
                Problems.Add($"{path}.builds: must be empty when fitCheck fails a criterion: phase 1 decides every mode, so phase 2 does not run (FR-030)");
            }
        }

        /// <summary>
        /// FR-030's gate on Rapier's statuses: Rapier is a full candidate only when all six criteria pass, so with
        /// <paramref name="failed"/> not empty every mode's first reason is <c>FitCheckFailed</c> naming its first criterion
        /// (the status is then NotTested), and no <c>FitCheckFailed</c> reason names a criterion the fit check does not fail.
        /// A status or reason that cannot be read is its own problem elsewhere.
        /// </summary>
        private void FitCheckStatuses(JsonElement entry, string path, List<string> failed)
        {
            if (!entry.TryGetProperty("statuses", out var statuses) || statuses.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            var index = 0;
            foreach (var status in statuses.EnumerateArray())
            {
                var at = Index(path + ".statuses", index++);
                if (status.ValueKind != JsonValueKind.Object || !status.TryGetProperty("reasons", out var reasons) || reasons.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var named = reasons.EnumerateArray().Select(FitCheckCriterion).ToArray();
                if (failed.Count > 0 && (named.Length == 0 || named[0] != failed[0]))
                {
                    Problems.Add($"{at}.reasons: must start with {StatusTable.FitCheckFailed} naming criterion {Quoted(failed[0])}, the first criterion fitCheck fails (FR-030)");
                }

                for (var i = 0; i < named.Length; i++)
                {
                    if (named[i] is { } criterion && !failed.Contains(criterion, StringComparer.Ordinal))
                    {
                        Problems.Add($"{Index(at + ".reasons", i)}.details.criterion: is {Quoted(criterion)}; must name a criterion fitCheck fails");
                    }
                }
            }
        }

        /// <summary>The criterion a <c>FitCheckFailed</c> reason names; null for any other reason, or one without a criterion.</summary>
        private static string? FitCheckCriterion(JsonElement reason) =>
            reason.ValueKind == JsonValueKind.Object
            && reason.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String && code.GetString() == StatusTable.FitCheckFailed
            && reason.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Object
            && details.TryGetProperty("criterion", out var criterion) && criterion.ValueKind == JsonValueKind.String
                ? criterion.GetString()
                : null;

        private void Builds(JsonElement entry, string path)
        {
            if (ArrayOf(entry, "builds", path + ".builds") is not { } builds)
            {
                return;
            }

            var index = 0;
            foreach (var build in builds.EnumerateArray())
            {
                var at = Index(path + ".builds", index++);
                if (build.ValueKind != JsonValueKind.Object)
                {
                    Problems.Add($"{at}: must be an object");
                    continue;
                }

                Enum(build, "target", at + ".target", BuildTargets);
                if (Member(build, "mode", at + ".mode") is { } mode && mode.ValueKind != JsonValueKind.Null
                    && (mode.ValueKind != JsonValueKind.String || !StatusTable.Modes.Contains(mode.GetString()!, StringComparer.Ordinal)))
                {
                    Problems.Add($"{at}.mode: is {Shown(mode)}; must be {OneOf(StatusTable.Modes)} or null");
                }

                var outcome = Enum(build, "outcome", at + ".outcome", BuildOutcomes);
                if (outcome is null)
                {
                    continue;
                }

                var ran = outcome != nameof(BuildOutcomeKind.BuildNotRun);
                var hasSeconds = build.TryGetProperty("seconds", out var seconds);
                if (ran)
                {
                    if (!hasSeconds || seconds.ValueKind == JsonValueKind.Null)
                    {
                        Problems.Add($"{at}.seconds: is required for a build that ran");
                    }
                    else if (seconds.ValueKind != JsonValueKind.Number)
                    {
                        Problems.Add($"{at}.seconds: is {Shown(seconds)}; must be a number");
                    }
                    else if (seconds.GetDouble() < 0)
                    {
                        Problems.Add($"{at}.seconds: is {seconds.GetRawText()}; must be at least 0");
                    }
                }
                else
                {
                    if (hasSeconds && seconds.ValueKind != JsonValueKind.Null)
                    {
                        Problems.Add($"{at}.seconds: is {Shown(seconds)}; must be null for a build that did not run");
                    }
                    else if (!hasSeconds)
                    {
                        Problems.Add($"{at}.seconds: is required");
                    }

                    Text(build, "reason", at + ".reason", v => v.Length > 0, "must not be empty");
                }
            }
        }

        private void License(JsonElement entry, string path)
        {
            var at = path + ".license";
            if (Object(entry, "license", at) is not { } license)
            {
                return;
            }

            foreach (var target in LicenseTargets)
            {
                if (!license.TryGetProperty(target, out var result))
                {
                    Problems.Add($"{at}: missing {target}");
                    continue;
                }

                var t = $"{at}.{target}";
                if (result.ValueKind == JsonValueKind.Null)
                {
                    if (!LicenseScanNotRunInEveryMode(entry, target))
                    {
                        Problems.Add($"{t}: is null, but not every mode has a BuildNotRun reason with build \"{target}\" and a reason starting \"{LicenseScanReason}\"");
                    }

                    continue;
                }

                if (result.ValueKind != JsonValueKind.Object)
                {
                    Problems.Add($"{t}: must be an object");
                    continue;
                }

                foreach (var member in LicenseMembers.Where(member => !result.TryGetProperty(member, out _)))
                {
                    Problems.Add($"{t}: missing {member}");
                }

                if (result.TryGetProperty("verdict", out _))
                {
                    Enum(result, "verdict", t + ".verdict", LicenseVerdicts);
                }

                if (result.TryGetProperty("blocked", out var blocked))
                {
                    Items(blocked, t + ".blocked", ["component", "version", "expression", "reason"], (item, at) =>
                    {
                        if (item.TryGetProperty("reason", out _))
                        {
                            Enum(item, "reason", at + ".reason", LicenseFailures);
                        }
                    });
                }

                if (result.TryGetProperty("boundary", out var boundary))
                {
                    Items(boundary, t + ".boundary", ["component", "expression", "evidence"]);
                }

                if (result.TryGetProperty("componentCount", out var count)
                    && (count.ValueKind != JsonValueKind.Number || !count.TryGetInt32(out var n) || n < 0))
                {
                    Problems.Add($"{t}.componentCount: is {Shown(count)}; must be a whole number of at least 0");
                }
            }
        }

        /// <summary>
        /// Whether every status of <paramref name="entry"/> (one per mode, and at least one) has a <c>BuildNotRun</c> reason
        /// whose <c>build</c> is <paramref name="target"/> and whose <c>reason</c> starts <see cref="LicenseScanReason"/>:
        /// the reason a license scan that could not run gives in every mode, beside its null target.
        /// </summary>
        private static bool LicenseScanNotRunInEveryMode(JsonElement entry, string target)
        {
            if (!entry.TryGetProperty("statuses", out var statuses) || statuses.ValueKind != JsonValueKind.Array || statuses.GetArrayLength() == 0)
            {
                return false;
            }

            return statuses.EnumerateArray().All(status =>
                status.ValueKind == JsonValueKind.Object
                && status.TryGetProperty("reasons", out var reasons)
                && reasons.ValueKind == JsonValueKind.Array
                && reasons.EnumerateArray().Any(reason =>
                    reason.ValueKind == JsonValueKind.Object
                    && reason.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String && code.GetString() == StatusTable.BuildNotRun
                    && reason.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Object
                    && details.TryGetProperty("build", out var build) && build.ValueKind == JsonValueKind.String && build.GetString() == target
                    && details.TryGetProperty("reason", out var text) && text.ValueKind == JsonValueKind.String
                    && text.GetString()!.StartsWith(LicenseScanReason, StringComparison.Ordinal)));
        }

        /// <summary>
        /// The array <paramref name="array"/> of objects, each with every member of <paramref name="members"/>; then
        /// <paramref name="each"/>, when given, on each object item and its path, for the rules of its values.
        /// </summary>
        private void Items(JsonElement array, string path, string[] members, Action<JsonElement, string>? each = null)
        {
            if (array.ValueKind != JsonValueKind.Array)
            {
                Problems.Add($"{path}: must be an array");
                return;
            }

            var index = 0;
            foreach (var item in array.EnumerateArray())
            {
                var at = Index(path, index++);
                if (item.ValueKind != JsonValueKind.Object)
                {
                    Problems.Add($"{at}: must be an object");
                    continue;
                }

                foreach (var member in members.Where(member => !item.TryGetProperty(member, out _)))
                {
                    Problems.Add($"{at}.{member}: is required");
                }

                each?.Invoke(item, at);
            }
        }

        private void Checks(JsonElement entry, string path)
        {
            var at = path + ".checks";
            if (ArrayOf(entry, "checks", at) is not { } checks)
            {
                return;
            }

            var found = new List<string>();
            var index = 0;
            foreach (var check in checks.EnumerateArray())
            {
                var c = Index(at, index++);
                if (check.ValueKind != JsonValueKind.Object)
                {
                    Problems.Add($"{c}: must be an object");
                    continue;
                }

                if (Text(check, "scenario", c + ".scenario", v => Scenarios.Contains(v, StringComparer.Ordinal), "must be US1.1 to US1.12") is { } scenario
                    && Scenarios.Contains(scenario, StringComparer.Ordinal))
                {
                    found.Add(scenario);
                }

                var verdict = Enum(check, "verdict", c + ".verdict", CheckVerdicts);
                Values(check, "measured", c + ".measured");
                Values(check, "bounds", c + ".bounds");
                if (verdict == "NotRun"
                    && (!check.TryGetProperty("reason", out var reason) || reason.ValueKind != JsonValueKind.String || reason.GetString()!.Trim().Length == 0))
                {
                    Problems.Add($"{c}.reason: is required when the verdict is NotRun");
                }
            }

            foreach (var scenario in Scenarios.Where(scenario => found.Count(f => f == scenario) > 1))
            {
                Problems.Add($"{at}: holds {scenario} twice");
            }

            foreach (var scenario in Scenarios.Where(scenario => !found.Contains(scenario)))
            {
                Problems.Add($"{at}: missing {scenario}");
            }

            for (var i = 1; i < found.Count; i++)
            {
                if (Array.IndexOf(Scenarios, found[i - 1]) > Array.IndexOf(Scenarios, found[i]))
                {
                    Problems.Add($"{at}: {found[i - 1]} comes before {found[i]}");
                    break;
                }
            }
        }

        /// <summary>A <c>measured</c> or <c>bounds</c> object: every member a number.</summary>
        private void Values(JsonElement check, string name, string path)
        {
            if (Object(check, name, path) is not { } values)
            {
                return;
            }

            foreach (var value in values.EnumerateObject().Where(value => value.Value.ValueKind != JsonValueKind.Number))
            {
                Problems.Add($"{path}.{value.Name}: is {Shown(value.Value)}; must be a number");
            }
        }

        private void LockEvidence(JsonElement value, string path)
        {
            Enum(value, "verdict", path + ".verdict", CheckVerdicts[..2]);
            ArrayOf(value, "counted", path + ".counted");
            ArrayOf(value, "linkedLockSymbols", path + ".linkedLockSymbols");
            Number(value, "nativeAllocations", path + ".nativeAllocations", v => v >= 0, "must be at least 0");
        }

        private void Allocation(JsonElement value, string path)
        {
            if (Member(value, "bytesPer1000Steps", path + ".bytesPer1000Steps") is not { } bytes)
            {
                return;
            }

            if (bytes.ValueKind == JsonValueKind.Null)
            {
                Text(value, "reason", path + ".reason", v => v.Length > 0, "must not be empty");
            }
            else if (bytes.ValueKind != JsonValueKind.Number || bytes.GetDouble() < 0)
            {
                Problems.Add($"{path}.bytesPer1000Steps: is {Shown(bytes)}; must be at least 0, or null with a reason");
            }
        }

        private void Coverage(JsonElement value, string path)
        {
            Enum(value, "verdict", path + ".verdict", CheckVerdicts[..2]);
            if (ArrayOf(value, "misses", path + ".misses") is { } misses)
            {
                Items(misses, path + ".misses", ["seed", "condition"], (item, at) =>
                {
                    if (item.TryGetProperty("seed", out var seed)
                        && (seed.ValueKind != JsonValueKind.Number || !seed.TryGetInt32(out var n) || n < 1 || n > MaxSeed))
                    {
                        Problems.Add(string.Create(CultureInfo.InvariantCulture, $"{at}.seed: is {Shown(seed)}; must be a whole number from 1 to {MaxSeed}"));
                    }

                    if (item.TryGetProperty("condition", out _))
                    {
                        Enum(item, "condition", at + ".condition", CoverageConditions);
                    }
                });
            }
        }

        /// <summary>
        /// One status per mode, in mode order; each status, its reasons, its build results and its reset results, and each
        /// status held to all its reasons and results (contracts/selection-report.md, What <c>validate-report</c> checks):
        /// the reasons in FR-037's row order, so the first reason's row gives the status, the first in precedence order
        /// over every reason; a Qualified status with no reason and every build and reset result <c>Match</c> (FR-019);
        /// every <c>Diverged</c> build or reset result with its <c>RecordDiverged</c> or <c>ResetDiverged</c> reason naming
        /// the build; and every <c>NotRun</c> build whose reason does not start <c>skipped: </c> with its <c>BuildNotRun</c>.
        /// </summary>
        private void ModeStatuses(JsonElement statuses, string path)
        {
            var modes = new List<string>();
            var index = 0;
            foreach (var status in statuses.EnumerateArray())
            {
                var at = Index(path, index++);
                if (status.ValueKind != JsonValueKind.Object)
                {
                    Problems.Add($"{at}: must be an object");
                    continue;
                }

                var mode = Enum(status, "mode", at + ".mode", StatusTable.Modes);
                if (mode is not null)
                {
                    modes.Add(mode);
                }

                var value = Enum(status, "status", at + ".status", Statuses);
                var known = Reasons(status, at);
                if (value is not null && status.TryGetProperty("reasons", out var reasons) && reasons.ValueKind == JsonValueKind.Array)
                {
                    if (value == "Qualified" && reasons.GetArrayLength() > 0)
                    {
                        Problems.Add($"{at}.reasons: must be empty when the status is Qualified");
                    }
                    else if (value != "Qualified" && reasons.GetArrayLength() == 0)
                    {
                        Problems.Add($"{at}.reasons: must not be empty when the status is {value}");
                    }
                    else if (known is [{ Index: 0, Code: var firstCode }, ..] && StatusTable.StatusOf(firstCode).ToString() != value)
                    {
                        Problems.Add($"{at}.status: is {Quoted(value)}; its first reason {firstCode} gives {StatusTable.StatusOf(firstCode)}");
                    }
                }

                if (known is not null)
                {
                    ReasonOrder(known, at);
                }

                var builds = BuildResults(status, "builds", at, mode, requireStreams: true);
                var resets = BuildResults(status, "reset", at, mode, requireStreams: false);
                if (value == "Qualified")
                {
                    MatchWhenQualified(builds, at + ".builds");
                    MatchWhenQualified(resets, at + ".reset");
                }

                if (known is not null)
                {
                    ResultsHaveTheirReasons(builds, known, at + ".builds", PerBuild.Builds);
                    ResultsHaveTheirReasons(resets, known, at + ".reset", PerBuild.Reset);
                }
            }

            foreach (var mode in StatusTable.Modes)
            {
                var count = modes.Count(m => m == mode);
                if (count == 0)
                {
                    Problems.Add($"{path}: has no {mode} status");
                }
                else if (count > 1)
                {
                    Problems.Add($"{path}: holds {mode} twice");
                }
            }

            for (var i = 1; i < modes.Count; i++)
            {
                if (StatusTable.Modes.IndexOf(modes[i - 1]) > StatusTable.Modes.IndexOf(modes[i]))
                {
                    Problems.Add($"{path}: {modes[i - 1]} comes before {modes[i]}");
                    break;
                }
            }
        }

        /// <summary>
        /// The reasons in FR-037's row order (<see cref="StatusTable.RowOf"/>, the order <see cref="StatusTable.Decide"/>
        /// lists them; a row's reasons in any order): the first reason listed before the one ahead of it, if any.
        /// </summary>
        private void ReasonOrder(IReadOnlyList<KnownReason> known, string path)
        {
            for (var k = 1; k < known.Count; k++)
            {
                var previous = known[k - 1];
                var current = known[k];
                if (StatusTable.RowOf(current.Code) < StatusTable.RowOf(previous.Code))
                {
                    Problems.Add(string.Create(
                        CultureInfo.InvariantCulture,
                        $"{Index(path + ".reasons", current.Index)}.code: is {current.Code}, which FR-037's table lists before {previous.Code} (reasons[{previous.Index}]); reasons are in the table's row order"));
                    return;
                }
            }
        }

        /// <summary>A Qualified status's build or reset results: each <c>Match</c> (FR-019).</summary>
        private void MatchWhenQualified(IReadOnlyList<ParsedResult> results, string path)
        {
            foreach (var result in results.Where(r => r.Result is not null && r.Result != "Match"))
            {
                Problems.Add($"{Index(path, result.Index)}.result: is {Quoted(result.Result!)}; must be Match when the status is Qualified (FR-019)");
            }
        }

        /// <summary>
        /// Each <c>Diverged</c> build result with a <c>RecordDiverged</c> reason naming its build, each <c>Diverged</c> reset
        /// result with a <c>ResetDiverged</c> one, and each <c>NotRun</c> build result whose reason does not start
        /// <see cref="StatusTable.SkippedReasonStart"/> with a <c>BuildNotRun</c> one (contracts/selection-report.md#statuses).
        /// </summary>
        private void ResultsHaveTheirReasons(IReadOnlyList<ParsedResult> results, IReadOnlyList<KnownReason> known, string path, PerBuild member)
        {
            foreach (var result in results)
            {
                if (result.Build is not { } build)
                {
                    continue;
                }

                var code = (member, result.Result) switch
                {
                    (PerBuild.Builds, "Diverged") => StatusTable.RecordDiverged,
                    (PerBuild.Reset, "Diverged") => StatusTable.ResetDiverged,
                    (PerBuild.Builds, "NotRun") when result.Reason is { } reason && !reason.StartsWith(StatusTable.SkippedReasonStart, StringComparison.Ordinal) => StatusTable.BuildNotRun,
                    _ => null,
                };
                if (code is not null && !known.Any(reason => reason.Code == code && reason.Build == build))
                {
                    var skipped = code == StatusTable.BuildNotRun ? " and not skipped" : string.Empty;
                    Problems.Add($"{Index(path, result.Index)}: is {result.Result}{skipped}, but no {code} reason names build {Quoted(build)}");
                }
            }
        }

        /// <summary>
        /// A status's reasons: each code one of FR-037's, with its details' members. Returns each reason with a known code,
        /// in order, with its place and the build its details name, or null when <c>reasons</c> is not an array.
        /// </summary>
        private List<KnownReason>? Reasons(JsonElement status, string path)
        {
            if (ArrayOf(status, "reasons", path + ".reasons") is not { } reasons)
            {
                return null;
            }

            var known = new List<KnownReason>();
            var index = 0;
            foreach (var reason in reasons.EnumerateArray())
            {
                var at = Index(path + ".reasons", index);
                if (reason.ValueKind != JsonValueKind.Object)
                {
                    Problems.Add($"{at}: must be an object");
                    index++;
                    continue;
                }

                string? code = null;
                if (Member(reason, "code", at + ".code") is { } codeValue)
                {
                    if (codeValue.ValueKind == JsonValueKind.String && StatusTable.IsReasonCode(codeValue.GetString()))
                    {
                        code = codeValue.GetString();
                    }
                    else
                    {
                        Problems.Add($"{at}.code: is {Shown(codeValue)}; must be a reason code of FR-037");
                    }
                }

                string? build = null;
                if (Object(reason, "details", at + ".details") is { } details && code is not null)
                {
                    foreach (var member in StatusTable.DetailMembers(code).Where(member => !details.TryGetProperty(member, out _)))
                    {
                        Problems.Add($"{at}.details.{member}: is required for {code}");
                    }

                    if (details.TryGetProperty("build", out var buildValue) && buildValue.ValueKind == JsonValueKind.String)
                    {
                        build = buildValue.GetString();
                    }
                }

                if (code is not null)
                {
                    known.Add(new KnownReason(index, code, build));
                }

                index++;
            }

            return known;
        }

        /// <summary>
        /// A status's <c>builds</c> or <c>reset</c>: one result per required build of its mode. Returns each result object
        /// with its place, its build, its result and its reason, each null when absent or not a string.
        /// </summary>
        private List<ParsedResult> BuildResults(JsonElement status, string member, string path, string? mode, bool requireStreams)
        {
            var at = $"{path}.{member}";
            var parsed = new List<ParsedResult>();
            if (ArrayOf(status, member, at) is not { } results)
            {
                return parsed;
            }

            var required = mode is null ? (IReadOnlyList<string>?)null : StatusTable.RequiredBuilds(mode);
            var builds = new List<string>();
            var index = 0;
            foreach (var result in results.EnumerateArray())
            {
                var place = index++;
                var r = Index(at, place);
                if (result.ValueKind != JsonValueKind.Object)
                {
                    Problems.Add($"{r}: must be an object");
                    continue;
                }

                var build = Text(result, "build", r + ".build", _ => true, string.Empty);
                if (build is not null)
                {
                    if (required is not null && !required.Contains(build, StringComparer.Ordinal))
                    {
                        Problems.Add($"{r}.build: is {Quoted(build)}; must be {OneOf(required)}");
                    }

                    builds.Add(build);
                }

                var outcome = Enum(result, "result", r + ".result", PerBuildResults);
                string? reason = null;
                if (outcome == "NotRun")
                {
                    reason = Text(result, "reason", r + ".reason", v => v.Trim().Length > 0, "must not be empty");
                }

                if (requireStreams && Object(result, "streams", r + ".streams") is { } streams)
                {
                    Number(streams, "named", r + ".streams.named", v => v >= 0, "must be at least 0");
                    Number(streams, "generated", r + ".streams.generated", v => v >= 0, "must be at least 0");
                }

                parsed.Add(new ParsedResult(place, build, outcome, reason));
            }

            if (required is null)
            {
                return parsed;
            }

            foreach (var build in required)
            {
                var count = builds.Count(b => b == build);
                if (count == 0)
                {
                    Problems.Add($"{at}: has no {build} result");
                }
                else if (count > 1)
                {
                    Problems.Add($"{at}: holds {build} twice");
                }
            }

            return parsed;
        }

        /// <summary>
        /// <c>divergence[]</c> (contracts/selection-report.md, Fields and What <c>validate-report</c> checks; tasks.md T113):
        /// an array of results, each an object with its <c>mode</c>, a <c>build</c> required in that mode, a non-empty
        /// <c>stream</c>, a positive whole <c>windowSteps</c>, each quantity (<see cref="DivergenceStatistic"/>) and a
        /// <c>verdict</c>; each mode, build and stream at most once; and no build with results on more streams than its
        /// status's <c>streams.named</c> plus <c>streams.generated</c>. Fewer is valid: a mode whose <c>vehicles divergence</c>
        /// child failed has none, and the decision rule reads a build or stream with no result as not within bounds.
        /// </summary>
        private void Divergence(JsonElement entry, string path)
        {
            var at = path + ".divergence";
            if (ArrayOf(entry, "divergence", at) is not { } results)
            {
                return;
            }

            var seen = new HashSet<(string Mode, string Build, string Stream)>();
            var measured = new Dictionary<(string Mode, string Build), int>();
            var index = 0;
            foreach (var result in results.EnumerateArray())
            {
                var r = Index(at, index++);
                if (result.ValueKind != JsonValueKind.Object)
                {
                    Problems.Add($"{r}: must be an object");
                    continue;
                }

                var mode = Enum(result, "mode", r + ".mode", StatusTable.Modes);
                var build = Text(result, "build", r + ".build", _ => true, string.Empty);
                var required = build is not null && mode is not null && StatusTable.RequiredBuilds(mode).Contains(build, StringComparer.Ordinal);
                if (build is not null && mode is not null && !required)
                {
                    Problems.Add($"{r}.build: is {Quoted(build)}; must be {OneOf(StatusTable.RequiredBuilds(mode))}");
                }

                var stream = Text(result, "stream", r + ".stream", v => v.Length > 0, "must not be empty");
                if (Member(result, "windowSteps", r + ".windowSteps") is { } windowSteps
                    && (windowSteps.ValueKind != JsonValueKind.Number || !windowSteps.TryGetInt32(out var steps) || steps < 1))
                {
                    Problems.Add($"{r}.windowSteps: is {Shown(windowSteps)}; must be a positive whole number");
                }

                foreach (var quantity in DivergenceQuantities)
                {
                    if (Object(result, quantity, $"{r}.{quantity}") is { } statistic)
                    {
                        DivergenceStatistic(statistic, $"{r}.{quantity}");
                    }
                }

                Enum(result, "verdict", r + ".verdict", DivergenceVerdicts);
                if (required && stream is { Length: > 0 })
                {
                    if (!seen.Add((mode!, build!, stream)))
                    {
                        Problems.Add($"{r}: repeats the result of {mode} {build} {stream}");
                    }
                    else
                    {
                        measured[(mode!, build!)] = measured.GetValueOrDefault((mode!, build!)) + 1;
                    }
                }
            }

            var compared = StreamsCompared(entry);
            foreach (var mode in StatusTable.Modes)
            {
                foreach (var build in StatusTable.RequiredBuilds(mode))
                {
                    var count = measured.GetValueOrDefault((mode, build));
                    var streams = compared.GetValueOrDefault((mode, build));
                    if (count > streams)
                    {
                        Problems.Add(string.Create(
                            CultureInfo.InvariantCulture,
                            $"{at}: has results on {build} in {mode} for {count} {(count == 1 ? "stream" : "streams")}; its status compared {streams}"));
                    }
                }
            }
        }

        /// <summary>
        /// One divergence quantity, <c>{max, p99, step, vehicle}</c>: <c>max</c> and <c>p99</c> finite numbers at least 0,
        /// <c>p99</c> at most <c>max</c> (a nearest-rank p99 is one of the samples), and <c>step</c> and <c>vehicle</c> whole
        /// numbers from 0 to <see cref="uint.MaxValue"/> naming the maximum, or null exactly when <c>max</c> is 0, which names
        /// no sample.
        /// </summary>
        private void DivergenceStatistic(JsonElement statistic, string path)
        {
            var max = Error(statistic, "max", path + ".max");
            var p99 = Error(statistic, "p99", path + ".p99");
            if (max is { } maximum && p99 is { } percentile && percentile > maximum)
            {
                Problems.Add($"{path}.p99: is {statistic.GetProperty("p99").GetRawText()}; must be at most max, {statistic.GetProperty("max").GetRawText()}");
            }

            foreach (var member in MaximumPlace)
            {
                var at = $"{path}.{member}";
                if (Member(statistic, member, at) is not { } value)
                {
                    continue;
                }

                if (value.ValueKind == JsonValueKind.Null)
                {
                    if (max > 0)
                    {
                        Problems.Add($"{at}: is required when max is above 0");
                    }
                }
                else if (value.ValueKind != JsonValueKind.Number || !value.TryGetUInt32(out _))
                {
                    Problems.Add(string.Create(CultureInfo.InvariantCulture, $"{at}: is {Shown(value)}; must be a whole number from 0 to {uint.MaxValue}, or null"));
                }
                else if (max == 0)
                {
                    Problems.Add($"{at}: must be null when max is 0");
                }
            }
        }

        /// <summary>A divergence error: a finite number at least 0, or null with its problem.</summary>
        private double? Error(JsonElement parent, string name, string path)
        {
            if (Member(parent, name, path) is not { } value)
            {
                return null;
            }

            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var error) && double.IsFinite(error) && error >= 0)
            {
                return error;
            }

            Problems.Add($"{path}: is {Shown(value)}; must be a finite number at least 0");
            return null;
        }

        /// <summary>
        /// The streams each required build compared, by mode and build: its status's <c>streams.named</c> plus
        /// <c>streams.generated</c>, from the well-formed parts of <c>statuses[]</c> (the status rules report the rest).
        /// </summary>
        private static Dictionary<(string Mode, string Build), int> StreamsCompared(JsonElement entry)
        {
            var compared = new Dictionary<(string Mode, string Build), int>();
            if (!entry.TryGetProperty("statuses", out var statuses) || statuses.ValueKind != JsonValueKind.Array)
            {
                return compared;
            }

            foreach (var status in statuses.EnumerateArray())
            {
                if (status.ValueKind != JsonValueKind.Object
                    || !status.TryGetProperty("mode", out var mode) || mode.ValueKind != JsonValueKind.String
                    || !status.TryGetProperty("builds", out var builds) || builds.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (var build in builds.EnumerateArray())
                {
                    if (build.ValueKind == JsonValueKind.Object
                        && build.TryGetProperty("build", out var name) && name.ValueKind == JsonValueKind.String
                        && build.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Object)
                    {
                        compared[(mode.GetString()!, name.GetString()!)] = Count(streams, "named") + Count(streams, "generated");
                    }
                }
            }

            return compared;

            static int Count(JsonElement streams, string member) =>
                streams.TryGetProperty(member, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count) && count > 0
                    ? count
                    : 0;
        }

        /// <summary>
        /// A <c>server</c> that is not null: <c>label: "measurement"</c>, one benchmark per vehicle count of FR-023 (1, 16, 64
        /// and 256), each a world step's and a vehicle step's mean and p99 of at least 0, and Bepu's <c>vectorPin</c>.
        /// </summary>
        private void Server(JsonElement server, string path, string name)
        {
            Text(server, "label", path + ".label", v => v == ServerMeasurement.Label, $"must be {Quoted(ServerMeasurement.Label)}");
            if (ArrayOf(server, "vehicleCounts", path + ".vehicleCounts") is { } benchmarks)
            {
                var counts = new List<int>();
                Items(benchmarks, path + ".vehicleCounts", ["vehicles", "worldStep", "vehicleStep"], (item, at) =>
                {
                    if (VehicleCount(item, at, ServerMeasurement.Counts) is { } count)
                    {
                        counts.Add(count);
                    }

                    foreach (var step in StepTimes)
                    {
                        if (item.TryGetProperty(step, out _) && Object(item, step, $"{at}.{step}") is { } time)
                        {
                            Measurement(time, "meanNs", $"{at}.{step}.meanNs");
                            Measurement(time, "p99Ns", $"{at}.{step}.p99Ns");
                        }
                    }
                });
                Each(counts, ServerMeasurement.Counts, path + ".vehicleCounts", count => $"benchmark at {Vehicles(count)}");
            }

            var hasPin = server.TryGetProperty("vectorPin", out var pin) && pin.ValueKind != JsonValueKind.Null;
            if (name == EngineCatalog.Bepu)
            {
                if (!hasPin)
                {
                    Problems.Add($"{path}.vectorPin: is required for {EngineCatalog.Bepu}");
                }
                else if (pin.ValueKind != JsonValueKind.String || pin.GetString()!.Trim().Length == 0)
                {
                    Problems.Add($"{path}.vectorPin: is {Shown(pin)}; must be the pin the benchmarks ran with");
                }
            }
            else if (hasPin)
            {
                Problems.Add($"{path}.vectorPin: is {Shown(pin)}; must be absent or null for {name}");
            }
        }

        /// <summary>
        /// <c>serverReason</c>, present: beside a null <c>server</c>, why the benchmarks did not run, a string that is not
        /// blank (FR-024: a candidate that could not be measured is named with the reason); beside a measured one, null.
        /// </summary>
        private void ServerReason(JsonElement entry, string path)
        {
            var at = path + ".serverReason";
            if (Member(entry, "serverReason", at) is not { } reason || !entry.TryGetProperty("server", out var server))
            {
                return;
            }

            if (server.ValueKind == JsonValueKind.Null
                && (reason.ValueKind != JsonValueKind.String || reason.GetString()!.Trim().Length == 0))
            {
                Problems.Add($"{at}: is required when server is null");
            }
            else if (server.ValueKind == JsonValueKind.Object && reason.ValueKind != JsonValueKind.Null)
            {
                Problems.Add($"{at}: must be null when server is measured");
            }
        }

        /// <summary>
        /// <c>browser[]</c>: one entry per mode, in mode order, each with its <c>mode</c> and <c>produced</c>. A produced mode
        /// has its <c>download</c> (raw, Brotli and gzip bytes, each at least 0), its <c>startup</c> over exactly 10 cold
        /// starts, and one <c>stepCost[]</c> entry per runtime and vehicle count, each <c>meanMicros</c> and <c>p99Micros</c>
        /// at least 0; an unmeasured one has its <c>reason</c>, a null <c>download</c> and <c>startup</c>, and no step cost.
        /// </summary>
        private void Browser(JsonElement browser, string path)
        {
            if (browser.ValueKind != JsonValueKind.Array)
            {
                Problems.Add($"{path}: must be an array");
                return;
            }

            var modes = new List<string>();
            var index = 0;
            foreach (var entry in browser.EnumerateArray())
            {
                var at = Index(path, index++);
                if (entry.ValueKind != JsonValueKind.Object)
                {
                    Problems.Add($"{at}: must be an object");
                    continue;
                }

                if (Enum(entry, "mode", at + ".mode", StatusTable.Modes) is { } mode)
                {
                    modes.Add(mode);
                }

                switch (Boolean(entry, "produced", at + ".produced"))
                {
                    case true:
                        Produced(entry, at);
                        break;
                    case false:
                        Unmeasured(entry, at);
                        break;
                    default:
                        break;
                }
            }

            foreach (var mode in StatusTable.Modes)
            {
                var count = modes.Count(m => m == mode);
                if (count == 0)
                {
                    Problems.Add($"{path}: has no {mode} entry");
                }
                else if (count > 1)
                {
                    Problems.Add($"{path}: holds {mode} twice");
                }
            }

            for (var i = 1; i < modes.Count; i++)
            {
                if (StatusTable.Modes.IndexOf(modes[i - 1]) > StatusTable.Modes.IndexOf(modes[i]))
                {
                    Problems.Add($"{path}: {modes[i - 1]} comes before {modes[i]}");
                    break;
                }
            }
        }

        /// <summary>
        /// A produced mode's null <c>reason</c>, its <c>download</c>, <c>startup</c> and <c>stepCost[]</c>: <c>&lt;entry&gt;.reason:
        /// is required</c> when the member is missing and <c>must be null when produced is true</c> when it holds a value.
        /// </summary>
        private void Produced(JsonElement entry, string path)
        {
            if (Member(entry, "reason", path + ".reason") is { ValueKind: not JsonValueKind.Null })
            {
                Problems.Add($"{path}.reason: must be null when produced is true");
            }

            if (RequiredWhenProduced(entry, "download", path) is { } download)
            {
                foreach (var size in DownloadSizes)
                {
                    Measurement(download, size, $"{path}.download.{size}", whole: true);
                }
            }

            if (RequiredWhenProduced(entry, "startup", path) is { } startup)
            {
                Number(startup, "coldStarts", path + ".startup.coldStarts", v => v == BrowserMeasurement.ColdStarts, "must be 10");
                if (Object(startup, "totalMs", path + ".startup.totalMs") is { } total)
                {
                    Measurement(total, "median", path + ".startup.totalMs.median");
                    Measurement(total, "p90", path + ".startup.totalMs.p90");
                }
            }

            if (!entry.TryGetProperty("stepCost", out var costs) || costs.ValueKind == JsonValueKind.Null)
            {
                Problems.Add($"{path}.stepCost: is required when produced is true");
                return;
            }

            var found = new List<(string Runtime, int Vehicles)>();
            Items(costs, path + ".stepCost", ["runtime", "vehicles", "meanMicros", "p99Micros"], (item, at) =>
            {
                var runtime = item.TryGetProperty("runtime", out _) ? Enum(item, "runtime", at + ".runtime", BrowserMeasurement.Runtimes) : null;
                var vehicles = VehicleCount(item, at, BrowserMeasurement.Counts);
                if (runtime is not null && vehicles is { } count)
                {
                    found.Add((runtime, count));
                }

                if (item.TryGetProperty("meanMicros", out _))
                {
                    Measurement(item, "meanMicros", at + ".meanMicros", thousandths: true);
                }

                if (item.TryGetProperty("p99Micros", out _))
                {
                    Measurement(item, "p99Micros", at + ".p99Micros", thousandths: true);
                }
            });
            if (costs.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var runtime in BrowserMeasurement.Runtimes)
            {
                Each(
                    [.. found.Where(cost => cost.Runtime == runtime).Select(cost => cost.Vehicles)],
                    BrowserMeasurement.Counts,
                    path + ".stepCost",
                    count => $"{runtime} cost at {Vehicles(count)}");
            }
        }

        /// <summary>
        /// An unmeasured mode's <c>reason</c>, and no measurement beside it: <c>download</c> and <c>startup</c> present and
        /// null, <c>stepCost</c> present and empty or null. A missing member is <c>&lt;entry&gt;.&lt;member&gt;: is required</c>,
        /// as every field of the contract is present (Phase 6 review).
        /// </summary>
        private void Unmeasured(JsonElement entry, string path)
        {
            if (!entry.TryGetProperty("reason", out var reason) || reason.ValueKind != JsonValueKind.String || reason.GetString()!.Trim().Length == 0)
            {
                Problems.Add($"{path}.reason: is required when produced is false");
            }

            foreach (var member in UnmeasuredNull)
            {
                if (Member(entry, member, $"{path}.{member}") is { ValueKind: not JsonValueKind.Null })
                {
                    Problems.Add($"{path}.{member}: must be null when produced is false");
                }
            }

            if (Member(entry, "stepCost", path + ".stepCost") is { ValueKind: not JsonValueKind.Null } costs
                && (costs.ValueKind != JsonValueKind.Array || costs.GetArrayLength() > 0))
            {
                Problems.Add($"{path}.stepCost: must be empty or null when produced is false");
            }
        }

        /// <summary>A produced mode's <paramref name="member"/> object, or null with <c>is required when produced is true</c>.</summary>
        private JsonElement? RequiredWhenProduced(JsonElement entry, string member, string path)
        {
            if (!entry.TryGetProperty(member, out var value) || value.ValueKind == JsonValueKind.Null)
            {
                Problems.Add($"{path}.{member}: is required when produced is true");
                return null;
            }

            if (value.ValueKind != JsonValueKind.Object)
            {
                Problems.Add($"{path}.{member}: must be an object");
                return null;
            }

            return value;
        }

        /// <summary>An item's <c>vehicles</c>: one of <paramref name="counts"/>; returns it, or null.</summary>
        private int? VehicleCount(JsonElement item, string path, IReadOnlyList<int> counts)
        {
            if (!item.TryGetProperty("vehicles", out var vehicles))
            {
                return null;
            }

            if (vehicles.ValueKind == JsonValueKind.Number && vehicles.TryGetInt32(out var count) && counts.Contains(count))
            {
                return count;
            }

            Problems.Add($"{path}.vehicles: is {Shown(vehicles)}; must be {OneOf([.. counts.Select(c => c.ToString(CultureInfo.InvariantCulture))])}");
            return null;
        }

        /// <summary>
        /// Every value of <paramref name="expected"/> once in <paramref name="found"/>: <c>has no &lt;what&gt;</c> for one
        /// missing and <c>holds &lt;what&gt; twice</c> for one repeated, at <paramref name="path"/>, in expected order.
        /// </summary>
        private void Each(IReadOnlyList<int> found, IReadOnlyList<int> expected, string path, Func<int, string> what)
        {
            foreach (var value in expected)
            {
                var count = found.Count(f => f == value);
                if (count == 0)
                {
                    Problems.Add($"{path}: has no {what(value)}");
                }
                else if (count > 1)
                {
                    Problems.Add($"{path}: holds {what(value)} twice");
                }
            }
        }

        /// <summary>
        /// A measurement: a number from 0 to <see cref="decimal.MaxValue"/>, since the decision rule reads the report's
        /// numbers as <see cref="decimal"/> (research R25), a whole number when <paramref name="whole"/> (a byte count), and
        /// one with at most three decimals when <paramref name="thousandths"/> (a step cost in microseconds).
        /// <c>is required</c> when absent; else <c>is &lt;value&gt;; must be at least 0</c> for a value below 0 or one that is
        /// not a number, <c>must be at most 79228162514264337593543950335</c> for one above that range (a JSON number such
        /// as <c>1e30</c>, or <c>1e400</c>, which is not even a finite double), <c>must be a whole number</c> for a byte
        /// count with a fraction, and <c>must have at most three decimals</c> for a step cost with a finer fraction. The
        /// decimals are the value's, not its text's, so a cost written <c>7.9e28</c> or <c>41.2500</c> has none beyond three.
        /// </summary>
        private void Measurement(JsonElement parent, string name, string path, bool whole = false, bool thousandths = false)
        {
            if (Member(parent, name, path) is not { } value)
            {
                return;
            }

            string problem;
            if (value.ValueKind != JsonValueKind.Number)
            {
                problem = "must be at least 0";
            }
            else if (!value.TryGetDecimal(out var number))
            {
                problem = value.GetRawText().StartsWith('-') ? "must be at least 0" : AboveDecimalRange;
            }
            else if (number < 0)
            {
                problem = "must be at least 0";
            }
            else if (whole && number != decimal.Truncate(number))
            {
                problem = "must be a whole number";
            }
            else if (thousandths && number != decimal.Round(number, 3))
            {
                problem = "must have at most three decimals";
            }
            else
            {
                return;
            }

            Problems.Add($"{path}: is {Shown(value)}; {problem}");
        }

        /// <summary><paramref name="count"/> vehicles as a problem names them: <c>1 vehicle</c>, <c>16 vehicles</c>.</summary>
        private static string Vehicles(int count) =>
            count == 1 ? "1 vehicle" : string.Create(CultureInfo.InvariantCulture, $"{count} vehicles");

        private void ParallelEvidence(JsonElement entry, string path)
        {
            var at = path + ".parallelEvidence";
            if (!entry.TryGetProperty("parallelEvidence", out var evidence) || evidence.ValueKind == JsonValueKind.Null)
            {
                Problems.Add($"{at}: is required");
                return;
            }

            if (evidence.ValueKind != JsonValueKind.Object)
            {
                Problems.Add($"{at}: must be an object");
                return;
            }

            if (Boolean(evidence, "documented", at + ".documented") == true
                && (!evidence.TryGetProperty("citation", out var citation) || citation.ValueKind != JsonValueKind.String || citation.GetString()!.Trim().Length == 0))
            {
                Problems.Add($"{at}.citation: is required when documented is true");
            }

            switch (Boolean(evidence, "made", at + ".made"))
            {
                case true:
                    if (!evidence.TryGetProperty("threads", out var threads) || threads.ValueKind == JsonValueKind.Null)
                    {
                        Problems.Add($"{at}.threads: is required when made is true");
                    }
                    else if (Shown(threads) != "[1,4]")
                    {
                        Problems.Add($"{at}.threads: is {Shown(threads)}; must be [1,4]");
                    }

                    if (!evidence.TryGetProperty("sameHashes", out var same) || same.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        Problems.Add($"{at}.sameHashes: is required when made is true");
                    }

                    break;
                case false:
                    if (!evidence.TryGetProperty("reason", out var reason) || reason.ValueKind != JsonValueKind.String || reason.GetString()!.Trim().Length == 0)
                    {
                        Problems.Add($"{at}.reason: is required when made is false");
                    }

                    break;
                default:
                    break;
            }
        }

        private void VectorPin(JsonElement entry, string path, string name)
        {
            var at = path + ".vectorPin";
            var present = entry.TryGetProperty("vectorPin", out var pin);
            if (name == EngineCatalog.Bepu)
            {
                if (!present || pin.ValueKind == JsonValueKind.Null)
                {
                    Problems.Add($"{at}: is required for {EngineCatalog.Bepu}");
                }
                else if (pin.ValueKind != JsonValueKind.String || pin.GetString()!.Trim().Length == 0)
                {
                    Problems.Add($"{at}: is {Shown(pin)}; must be the pin and its server-wide effect");
                }

                return;
            }

            if (!present)
            {
                Problems.Add($"{at}: is required");
            }
            else if (pin.ValueKind != JsonValueKind.Null)
            {
                Problems.Add($"{at}: is {Shown(pin)}; must be null for {name}");
            }
        }

        /// <summary><c>fingerprint</c>: present, agreeing with the top-level fingerprints and each candidate's identity, its streams in path order.</summary>
        private void Fingerprint(JsonElement root)
        {
            if (Object(root, "fingerprint", "fingerprint") is not { } fingerprint)
            {
                return;
            }

            if (ArrayOf(fingerprint, "engines", "fingerprint.engines") is { } engines)
            {
                var names = new List<string>();
                var index = 0;
                foreach (var engine in engines.EnumerateArray())
                {
                    var at = Index("fingerprint.engines", index);
                    if (engine.ValueKind != JsonValueKind.Object)
                    {
                        Problems.Add($"{at}: must be an object");
                        index++;
                        continue;
                    }

                    var name = Text(engine, "engine", at + ".engine", v => Candidates.Contains(v, StringComparer.Ordinal), $"must be {OneOf(Candidates)}");
                    var value = NullableText(engine, "fingerprint", at + ".fingerprint", Hex16().IsMatch, "must be 16 lowercase hex digits or null");
                    if (name is not null)
                    {
                        names.Add(name);
                        var candidateIndex = Array.IndexOf(Candidates, name);
                        if (_identities.TryGetValue(name, out var identity) && !string.Equals(identity, value, StringComparison.Ordinal)
                            && engine.TryGetProperty("fingerprint", out var raw))
                        {
                            Problems.Add($"{at}.fingerprint: is {Shown(raw)}; must equal candidates[{candidateIndex}].identity.fingerprint {(identity is null ? "null" : Quoted(identity))}");
                        }
                    }

                    index++;
                }

                if (!names.SequenceEqual(Candidates))
                {
                    Problems.Add($"fingerprint.engines: must be bepu, jolt and rapier, in that order");
                }
            }

            Same(root, fingerprint, "vehicleRulesRevision", "vehicleRulesRevision");
            Same(root, fingerprint, "vehicleConfig", "vehicleConfigFingerprint");
            Same(root, fingerprint, "selectionConfig", "selectionConfigFingerprint");
            if (ArrayOf(fingerprint, "streams", "fingerprint.streams") is not { } streams)
            {
                return;
            }

            var paths = new List<string>();
            var i = 0;
            foreach (var stream in streams.EnumerateArray())
            {
                var at = Index("fingerprint.streams", i++);
                if (stream.ValueKind != JsonValueKind.Object)
                {
                    Problems.Add($"{at}: must be an object");
                    continue;
                }

                if (Text(stream, "path", at + ".path", v => v.StartsWith(InputFingerprint.StreamsFolder + "/", StringComparison.Ordinal) && v.EndsWith(".mmrs", StringComparison.Ordinal), "must be a stream under simcore/vehicles/streams/") is { } p)
                {
                    paths.Add(p);
                }

                Text(stream, "checksum", at + ".checksum", Hex16().IsMatch, "must be 16 lowercase hex digits");
            }

            for (var j = 1; j < paths.Count; j++)
            {
                if (string.CompareOrdinal(paths[j - 1], paths[j]) >= 0)
                {
                    Problems.Add($"fingerprint.streams: {paths[j - 1]} comes before {paths[j]}");
                    break;
                }
            }
        }

        /// <summary><c>fingerprint.&lt;member&gt;</c> equals the top-level <paramref name="topLevel"/>.</summary>
        private void Same(JsonElement root, JsonElement fingerprint, string member, string topLevel)
        {
            if (Member(fingerprint, member, "fingerprint." + member) is not { } value || !root.TryGetProperty(topLevel, out var top))
            {
                return;
            }

            if (Shown(value) != Shown(top))
            {
                Problems.Add($"fingerprint.{member}: is {Shown(value)}; must equal {topLevel} {Shown(top)}");
            }
        }

        /// <summary><c>fixtureInputs[]</c>: <c>{input, statuses}</c> entries in name order, each with one status per mode.</summary>
        private void FixtureInputs(JsonElement root)
        {
            if (ArrayOf(root, "fixtureInputs", "fixtureInputs") is not { } inputs)
            {
                return;
            }

            var names = new List<string>();
            var index = 0;
            foreach (var input in inputs.EnumerateArray())
            {
                var at = Index("fixtureInputs", index++);
                if (input.ValueKind != JsonValueKind.Object)
                {
                    Problems.Add($"{at}: must be an object");
                    continue;
                }

                if (Text(input, "input", at + ".input", v => v.Length > 0, "must not be empty") is { } name)
                {
                    names.Add(name);
                }

                if (ArrayOf(input, "statuses", at + ".statuses") is { } statuses)
                {
                    ModeStatuses(statuses, at + ".statuses");
                }
            }

            for (var i = 1; i < names.Count; i++)
            {
                if (string.CompareOrdinal(names[i - 1], names[i]) >= 0)
                {
                    Problems.Add($"fixtureInputs: {names[i - 1]} comes before {names[i]}");
                    break;
                }
            }
        }

        /// <summary>Every string under <paramref name="element"/>: no absolute path and no clock time.</summary>
        private void Strings(JsonElement element, string path)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var member in element.EnumerateObject())
                    {
                        Strings(member.Value, path.Length == 0 ? member.Name : $"{path}.{member.Name}");
                    }

                    break;
                case JsonValueKind.Array:
                    var index = 0;
                    foreach (var item in element.EnumerateArray())
                    {
                        Strings(item, Index(path, index++));
                    }

                    break;
                case JsonValueKind.String:
                    var text = element.GetString()!;
                    if (ReportText.AbsolutePath().IsMatch(text))
                    {
                        Problems.Add($"{path}: holds an absolute path");
                    }

                    if (ReportText.ClockTime().IsMatch(text))
                    {
                        Problems.Add($"{path}: holds a clock time");
                    }

                    break;
                default:
                    break;
            }
        }

        // ------------------------------------------------------------------ member helpers

        /// <summary>The member, or null with <c>is required</c> when it is missing.</summary>
        private JsonElement? Member(JsonElement parent, string name, string path)
        {
            if (parent.TryGetProperty(name, out var value))
            {
                return value;
            }

            Problems.Add($"{path}: is required");
            return null;
        }

        private JsonElement? Object(JsonElement parent, string name, string path)
        {
            if (Member(parent, name, path) is not { } value)
            {
                return null;
            }

            if (value.ValueKind == JsonValueKind.Null)
            {
                Problems.Add($"{path}: is required");
                return null;
            }

            if (value.ValueKind != JsonValueKind.Object)
            {
                Problems.Add($"{path}: must be an object");
                return null;
            }

            return value;
        }

        private JsonElement? ArrayOf(JsonElement parent, string name, string path)
        {
            if (Member(parent, name, path) is not { } value)
            {
                return null;
            }

            if (value.ValueKind != JsonValueKind.Array)
            {
                Problems.Add($"{path}: must be an array");
                return null;
            }

            return value;
        }

        /// <summary>A member that is null or an object, the object checked by <paramref name="check"/>.</summary>
        private void Nullable(JsonElement parent, string name, string path, Action<JsonElement> check)
        {
            if (Member(parent, name, path) is not { } value || value.ValueKind == JsonValueKind.Null)
            {
                return;
            }

            if (value.ValueKind != JsonValueKind.Object)
            {
                Problems.Add($"{path}: must be an object or null");
                return;
            }

            check(value);
        }

        /// <summary>A string member that satisfies <paramref name="rule"/>; returns it, or null.</summary>
        private string? Text(JsonElement parent, string name, string path, Func<string, bool> rule, string problem)
        {
            if (Member(parent, name, path) is not { } value)
            {
                return null;
            }

            if (value.ValueKind != JsonValueKind.String)
            {
                Problems.Add($"{path}: is {Shown(value)}; must be a string");
                return null;
            }

            var text = value.GetString()!;
            if (!rule(text))
            {
                Problems.Add($"{path}: is {Shown(value)}; {problem}");
            }

            return text;
        }

        /// <summary>A member that is null or a string satisfying <paramref name="rule"/>; returns the string, or null.</summary>
        private string? NullableText(JsonElement parent, string name, string path, Func<string, bool> rule, string problem)
        {
            if (Member(parent, name, path) is not { } value || value.ValueKind == JsonValueKind.Null)
            {
                return null;
            }

            if (value.ValueKind != JsonValueKind.String || !rule(value.GetString()!))
            {
                Problems.Add($"{path}: is {Shown(value)}; {problem}");
                return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            }

            return value.GetString();
        }

        /// <summary>A string member that is one of <paramref name="values"/>; returns it, or null.</summary>
        private string? Enum(JsonElement parent, string name, string path, IReadOnlyList<string> values)
        {
            if (Member(parent, name, path) is not { } value)
            {
                return null;
            }

            if (value.ValueKind == JsonValueKind.String && values.Contains(value.GetString()!, StringComparer.Ordinal))
            {
                return value.GetString();
            }

            Problems.Add($"{path}: is {Shown(value)}; must be {OneOf(values)}");
            return null;
        }

        private bool? Boolean(JsonElement parent, string name, string path)
        {
            if (Member(parent, name, path) is not { } value)
            {
                return null;
            }

            if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                return value.GetBoolean();
            }

            Problems.Add($"{path}: is {Shown(value)}; must be true or false");
            return null;
        }

        private void Number(JsonElement parent, string name, string path, Func<double, bool> rule, string problem)
        {
            if (Member(parent, name, path) is not { } value)
            {
                return;
            }

            if (value.ValueKind != JsonValueKind.Number || !rule(value.GetDouble()))
            {
                Problems.Add($"{path}: is {Shown(value)}; {problem}");
            }
        }

        private static string Index(string path, int index) => string.Create(CultureInfo.InvariantCulture, $"{path}[{index}]");

        private static string Quoted(string text) => JsonSerializer.Serialize(text, CompactOptions);

        /// <summary>A reason with a code of FR-037: its place in <c>reasons</c>, its code and the build its details name, if any.</summary>
        private sealed record KnownReason(int Index, string Code, string? Build);

        /// <summary>A build or reset result object: its place, and its build, result and reason, each null when absent or not a string.</summary>
        private sealed record ParsedResult(int Index, string? Build, string? Result, string? Reason);

        /// <summary>Which member of a status a result belongs to.</summary>
        private enum PerBuild
        {
            /// <summary><c>builds</c>: the agreement's result per required build.</summary>
            Builds,

            /// <summary><c>reset</c>: the browser reset's result per required build.</summary>
            Reset,
        }
    }
}
