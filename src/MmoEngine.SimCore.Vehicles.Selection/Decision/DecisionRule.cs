using System.Globalization;
using System.Text.Json;
using MmoEngine.SimCore.Vehicles.Selection.Orchestration;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Vehicles.Selection.Decision;

/// <summary>
/// What <see cref="DecisionRule.Decide"/> gives: the record, or, when the report cannot be decided, its <c>path: problem</c>
/// lines and no record.
/// </summary>
public sealed record DecisionResult(DecisionRecord? Record, IReadOnlyList<string> Problems);

/// <summary>
/// The decision rule (FR-026; specs/016-vehicle-physics-selection/contracts/decision-record.md, "The rule, per mode"),
/// applied in each mode of a selection report that <c>SelectionReportValidator</c> accepted, and the record made from it
/// (FR-027).
/// </summary>
/// <remarks>
/// <para>
/// In mode m the rule reads each candidate's status, each Qualified candidate's cost c
/// (<c>browser[m].stepCost[chromium-worker, vehicles 1].meanMicros</c>) and added Brotli bytes d
/// (<c>browser[m].download.brotliBytes</c>), and Bepu's divergence verdicts, as <see cref="decimal"/> values, with the band
/// the report's <c>tieBand</c> (the selection configuration's <c>decision.tieBand</c> when the run started). x ties with the
/// lowest value L when x ≤ (1 + band) × L. Qualified candidates: the cost-tied set; one member wins; else the Brotli-tied
/// set within it; one member wins; else the lowest cost, then the fewest Brotli bytes, then the order Bepu, Jolt, Rapier
/// (rule step 1.4); BitExact. Otherwise Bepu wins NonExact when it is Diverged in m, every one of its divergence results in
/// m is <c>WithinBounds</c>, and on each of m's required builds it has a result for every stream that build compared (its
/// status's <c>streams.named</c> plus <c>streams.generated</c>), and at least one (FR-026's "within bounds on every stream
/// and required build": a build or a stream with no result measured has nothing within bounds). Otherwise None.
/// </para>
/// <para>
/// Only the real candidates take part (<c>candidates</c>); <c>fixtures</c> and <c>fixtureInputs</c> are never read, except
/// that with <c>fixtures</c> true the rule decides over the fixture pair instead, for the selection's fixture self-check,
/// in the pair's order and with no NonExact branch, which is Bepu's. The record copies the report's <c>fingerprint</c> and
/// never recomputes it; the evidence it states (each winner's US1 scenario 10 verdict, each candidate's
/// <c>parallelEvidence</c>, Bepu's <c>vectorPin</c>) is copied and never decides.
/// </para>
/// <para>
/// A report the rule cannot decide gives problems and no record: two or more Qualified candidates where one has no cost c,
/// or a cost-tied set of two or more where one has no Brotli bytes d; or a c or d the rule reads that it cannot compare,
/// one below 0 or outside <see cref="decimal"/>'s range, or a lowest value L whose threshold (1 + band) × L is outside it.
/// The rule never guesses a value a measurement did not give, and never throws on a report the validator accepted.
/// </para>
/// </remarks>
public static class DecisionRule
{
    /// <summary>The status that makes a candidate a qualifier.</summary>
    public const string QualifiedStatus = "Qualified";

    /// <summary>The status Bepu has in a mode the NonExact branch can win.</summary>
    public const string DivergedStatus = "Diverged";

    /// <summary>A divergence result's verdict within bounds.</summary>
    public const string WithinBounds = "WithinBounds";

    /// <summary>The runtime whose step cost decides (FR-026: Chromium Worker).</summary>
    public const string DecidingRuntime = "chromium-worker";

    /// <summary>The scenario whose verdict <c>evidence.winnerLoadsExactlyOnServer</c> states (server reset equivalence).</summary>
    public const string ServerResetScenario = "US1.10";

    /// <summary><c>tieBreak</c> when rule step 1.4's lower cost decided.</summary>
    public const string LowestCostTieBreak = "lowest cost";

    /// <summary><c>tieBreak</c> when rule step 1.4's fewer Brotli bytes decided.</summary>
    public const string FewestBrotliTieBreak = "fewest Brotli bytes";

    private const string Micros = " µs";

    /// <summary>Why the rule cannot compare a value below 0.</summary>
    private const string BelowZero = "it is below 0";

    /// <summary>Why the rule cannot compare a value outside <see cref="decimal"/>'s range.</summary>
    private const string OutsideRange = "it is outside System.Decimal's range";

    /// <summary>Why the rule cannot compare against a lowest value whose threshold is outside <see cref="decimal"/>'s range.</summary>
    private const string ThresholdOutsideRange = "(1 + tieBand) × it is outside System.Decimal's range";

    /// <summary>
    /// Applies the rule to <paramref name="report"/>, a selection report <c>SelectionReportValidator</c> accepted, over its
    /// real candidates, or over its fixture pair when <paramref name="fixtures"/> is true.
    /// </summary>
    /// <exception cref="ArgumentException">The report is not an object.</exception>
    public static DecisionResult Decide(JsonElement report, bool fixtures = false)
    {
        if (report.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("The report must be a JSON object.", nameof(report));
        }

        var band = report.GetProperty("tieBand").GetDecimal();
        var factor = 1m + band;
        var modes = report.GetProperty("modes").EnumerateArray().Select(mode => mode.GetString()!).ToArray();
        var member = fixtures ? "fixtures" : "candidates";
        var entries = report.GetProperty(member).EnumerateArray().Select((element, index) => new Entry(element.Clone(), $"{member}[{index}]")).ToArray();
        var bepu = report.GetProperty("candidates").EnumerateArray()
            .Select(element => new Entry(element.Clone(), "candidates"))
            .FirstOrDefault(entry => entry.Name == EngineCatalog.Bepu);
        var order = string.Join(", ", entries.Select(entry => entry.Name));

        var problems = new List<string>();
        var decisions = new List<ModeDecision>();
        foreach (var mode in modes)
        {
            var qualified = entries.Where(entry => entry.Status(mode) == QualifiedStatus).ToArray();
            if (qualified.Length > 0)
            {
                if (DecideQualified(mode, qualified, factor, order, problems) is { } decision)
                {
                    decisions.Add(decision);
                }

                continue;
            }

            decisions.Add(fixtures ? NoneForFixtures(mode) : DecideWithoutQualifier(mode, bepu));
        }

        if (problems.Count > 0)
        {
            return new DecisionResult(null, problems);
        }

        var record = new DecisionRecord
        {
            Modes = decisions,
            Candidates = [.. entries.Select(entry => new CandidateStatuses(
                entry.Name,
                [.. modes.Select(mode => new ModeStatusEntry(mode, entry.Status(mode) ?? string.Empty, entry.StatusElement(mode).GetProperty("reasons")))]))],
            DecidingNumbers = DecidingNumbers(modes, entries),
            Provenance = new DecisionProvenance(
                report.GetProperty("runnerClass").GetString()!,
                report.GetProperty("commit").GetString()!,
                report.GetProperty("ciRun").GetString()!,
                [.. entries.Select(entry => entry.Element.GetProperty("identity"))]),
            Fingerprint = report.GetProperty("fingerprint").Clone(),
            Evidence = Evidence(decisions, entries, bepu),
            Gate9 = Gate9Statement.For(decisions),
            AmendmentCandidates = AmendmentCandidates(modes, entries),
        };
        return new DecisionResult(record, []);
    }

    /// <summary>
    /// Rule step 1 in <paramref name="mode"/>: the cost band, the Brotli band, then step 1.4; null, with its problems
    /// added, when a value it compares is missing or cannot be compared, or a threshold it states is outside
    /// <see cref="decimal"/>'s range.
    /// </summary>
    private static ModeDecision? DecideQualified(string mode, Entry[] qualified, decimal factor, string order, List<string> problems)
    {
        var names = qualified.Select(entry => entry.Name).ToArray();
        var steps = new List<string> { $"Qualified: {string.Join(", ", names)}" };
        var costMeasure = $"{mode} stepCost meanMicros for {DecidingRuntime} at 1 vehicle";
        if (qualified.Length == 1)
        {
            // A lone qualifier wins without its numbers; a cost it has is stated, so it must be one the rule can state.
            var only = qualified[0];
            if (only.Cost(mode) is null)
            {
                steps.Add($"{only.Name} is the one qualifier, so the cost-tied set holds {only.Name} alone");
                steps.Add($"{only.Name} wins");
                return new ModeDecision(mode, DecisionBranch.Qualified, DecisionOutcome.BitExact, only.Name, names, new CandidateValue(only.Name, null), [only.Name], null, null, null, steps);
            }

            if (Comparable(qualified, entry => entry.Cost(mode), costMeasure, "Qualified candidates", problems) is not { } alone
                || Threshold(only, alone, factor, costMeasure, problems) is not { } limit)
            {
                return null;
            }

            var c = alone[only.Name];
            steps.Add($"lowest cost {only.Name} {c.Text}{Micros}; ties up to {Format(limit)}{Micros}: {only.Name}");
            steps.Add($"{only.Name} wins");
            return new ModeDecision(mode, DecisionBranch.Qualified, DecisionOutcome.BitExact, only.Name, names, new CandidateValue(only.Name, c.Text), [only.Name], null, null, null, steps);
        }

        if (Comparable(qualified, entry => entry.Cost(mode), costMeasure, "Qualified candidates", problems) is not { } costs)
        {
            return null;
        }

        var lowestCost = costs.Values.Min(value => value.Value);
        var cheapest = qualified.First(entry => costs[entry.Name].Value == lowestCost);
        if (Threshold(cheapest, costs, factor, costMeasure, problems) is not { } costLimit)
        {
            return null;
        }

        var costTied = qualified.Where(entry => costs[entry.Name].Value <= costLimit).ToArray();
        var costTiedNames = costTied.Select(entry => entry.Name).ToArray();
        steps.Add($"lowest cost {cheapest.Name} {costs[cheapest.Name].Text}{Micros}; ties up to {Format(costLimit)}{Micros}: {string.Join(", ", costTiedNames)}");
        var lowestCostValue = new CandidateValue(cheapest.Name, costs[cheapest.Name].Text);
        if (costTied.Length == 1)
        {
            steps.Add($"{costTied[0].Name} wins");
            return new ModeDecision(mode, DecisionBranch.Qualified, DecisionOutcome.BitExact, costTied[0].Name, names, lowestCostValue, costTiedNames, null, null, null, steps);
        }

        var brotliMeasure = $"{mode} download.brotliBytes";
        if (Comparable(costTied, entry => entry.Brotli(mode), brotliMeasure, "cost-tied candidates", problems) is not { } bytes)
        {
            return null;
        }

        var lowestBrotli = bytes.Values.Min(value => value.Value);
        var smallest = costTied.First(entry => bytes[entry.Name].Value == lowestBrotli);
        if (Threshold(smallest, bytes, factor, brotliMeasure, problems) is not { } brotliLimit)
        {
            return null;
        }

        var brotliTied = costTied.Where(entry => bytes[entry.Name].Value <= brotliLimit).ToArray();
        var brotliTiedNames = brotliTied.Select(entry => entry.Name).ToArray();
        steps.Add($"fewest Brotli bytes {smallest.Name} {bytes[smallest.Name].Text}; ties up to {Format(brotliLimit)}: {string.Join(", ", brotliTiedNames)}");
        var lowestBrotliValue = new CandidateValue(smallest.Name, bytes[smallest.Name].Text);
        if (brotliTied.Length == 1)
        {
            steps.Add($"{brotliTied[0].Name} wins");
            return new ModeDecision(mode, DecisionBranch.Qualified, DecisionOutcome.BitExact, brotliTied[0].Name, names, lowestCostValue, costTiedNames, lowestBrotliValue, brotliTiedNames, null, steps);
        }

        // Rule step 1.4: the lowest cost, then the fewest Brotli bytes, then the order of the candidates decided over (Bepu,
        // Jolt, Rapier, or with --fixtures the pair's), which tieBreak names as "order <that order>".
        var minCost = brotliTied.Min(entry => costs[entry.Name].Value);
        var atMinCost = brotliTied.Where(entry => costs[entry.Name].Value == minCost).ToArray();
        Entry winner;
        string tieBreak;
        if (atMinCost.Length == 1)
        {
            winner = atMinCost[0];
            tieBreak = LowestCostTieBreak;
            steps.Add($"lowest cost among {string.Join(", ", brotliTiedNames)}: {winner.Name} {costs[winner.Name].Text}{Micros}");
        }
        else
        {
            var minBytes = atMinCost.Min(entry => bytes[entry.Name].Value);
            var atMinBytes = atMinCost.Where(entry => bytes[entry.Name].Value == minBytes).ToArray();
            var sameCost = $"{string.Join(", ", atMinCost.Select(entry => entry.Name))} at the same cost {costs[atMinCost[0].Name].Text}{Micros}";
            if (atMinBytes.Length == 1)
            {
                winner = atMinBytes[0];
                tieBreak = FewestBrotliTieBreak;
                steps.Add($"{sameCost}; fewest Brotli bytes {winner.Name} {bytes[winner.Name].Text}");
            }
            else
            {
                winner = atMinBytes[0];
                tieBreak = $"order {order}";
                steps.Add($"{string.Join(", ", atMinBytes.Select(entry => entry.Name))} at the same cost {costs[winner.Name].Text}{Micros} and the same Brotli bytes {bytes[winner.Name].Text}; the order {order} gives {winner.Name}");
            }
        }

        steps.Add($"{winner.Name} wins");
        return new ModeDecision(mode, DecisionBranch.Qualified, DecisionOutcome.BitExact, winner.Name, names, lowestCostValue, costTiedNames, lowestBrotliValue, brotliTiedNames, tieBreak, steps);
    }

    /// <summary>
    /// Each of <paramref name="entries"/>' values of <paramref name="measure"/> as the rule compares them, or null with one
    /// problem per entry, in their order, whose value is missing (<c>&lt;path&gt;.browser: has no &lt;measure&gt;, which the
    /// decision rule compares between &lt;between&gt;</c>), below 0 or outside <see cref="decimal"/>'s range
    /// (<see cref="CannotCompare"/>).
    /// </summary>
    private static Dictionary<string, Compared>? Comparable(Entry[] entries, Func<Entry, Number?> read, string measure, string between, List<string> problems)
    {
        var values = new Dictionary<string, Compared>(StringComparer.Ordinal);
        var refused = false;
        foreach (var entry in entries)
        {
            if (read(entry) is not { } number)
            {
                problems.Add($"{entry.Path}.browser: has no {measure}, which the decision rule compares between {between}");
                refused = true;
                continue;
            }

            if (number.Value is { } value && value >= 0m)
            {
                values[entry.Name] = new Compared(value, number.Text);
                continue;
            }

            problems.Add(CannotCompare(entry, measure, number.Text, number.Value is null ? OutsideRange : BelowZero));
            refused = true;
        }

        return refused ? null : values;
    }

    /// <summary>
    /// The threshold (1 + band) × L for <paramref name="lowest"/>'s value L, the lowest of <paramref name="values"/>, or
    /// null with its problem when it is outside <see cref="decimal"/>'s range.
    /// </summary>
    private static decimal? Threshold(Entry lowest, Dictionary<string, Compared> values, decimal factor, string measure, List<string> problems)
    {
        var value = values[lowest.Name];
        try
        {
            return factor * value.Value;
        }
        catch (OverflowException)
        {
            problems.Add(CannotCompare(lowest, measure, value.Text, ThresholdOutsideRange));
            return null;
        }
    }

    /// <summary>
    /// The problem for a value the rule reads but cannot compare: <c>&lt;path&gt;.browser: has &lt;measure&gt; &lt;value&gt;,
    /// which the decision rule cannot compare: &lt;why&gt;</c>.
    /// </summary>
    private static string CannotCompare(Entry entry, string measure, string text, string why) =>
        $"{entry.Path}.browser: has {measure} {text}, which the decision rule cannot compare: {why}";

    /// <summary>Rule steps 2 and 3 in <paramref name="mode"/>, over the real candidates.</summary>
    private static ModeDecision DecideWithoutQualifier(string mode, Entry? bepu)
    {
        var steps = new List<string> { "no candidate is Qualified" };
        var status = bepu?.Status(mode);
        if (bepu is null || status != DivergedStatus)
        {
            steps.Add($"{EngineCatalog.Bepu} is {status ?? "not a candidate"}, not {DivergedStatus}");
            return NoneDecision(mode, steps);
        }

        steps.Add($"{EngineCatalog.Bepu} is {DivergedStatus}: each of its reasons is {StatusTable.RecordDiverged} or {StatusTable.ResetDiverged}, so it passed every server-side check");
        var results = bepu.Divergence(mode);
        if (results.Length == 0)
        {
            steps.Add($"the report holds no divergence result of {EngineCatalog.Bepu} in {mode}, so none is within bounds");
            return NoneDecision(mode, steps);
        }

        var beyond = results.FirstOrDefault(result => Text(result, "verdict") != WithinBounds);
        if (beyond.ValueKind != JsonValueKind.Undefined)
        {
            steps.Add($"{EngineCatalog.Bepu}'s divergence is {Text(beyond, "verdict")} on {Text(beyond, "stream")} ({Text(beyond, "build")})");
            return NoneDecision(mode, steps);
        }

        steps.Add($"every divergence result of {EngineCatalog.Bepu} in {mode} is {WithinBounds}");

        // FR-026: within bounds "on every stream and required build of that mode". Each required build needs a result for
        // every stream it compared (its status's streams, named and generated); a build or a stream with none has nothing
        // within bounds.
        var covered = new List<string>();
        foreach (var build in StatusTable.RequiredBuilds(mode))
        {
            var measured = results
                .Where(result => Text(result, "build") == build)
                .Select(result => Text(result, "stream"))
                .Distinct(StringComparer.Ordinal)
                .Count();
            var compared = bepu.StreamsCompared(mode, build);
            if (measured == 0)
            {
                steps.Add($"{EngineCatalog.Bepu} has no divergence result on {build} in {mode}, so its divergence is not within bounds on every required build");
                return NoneDecision(mode, steps);
            }

            if (measured < compared)
            {
                steps.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{EngineCatalog.Bepu} has divergence results on {build} in {mode} for {measured} of the {compared} streams compared there, so its divergence is not within bounds on every stream"));
                return NoneDecision(mode, steps);
            }

            covered.Add(string.Create(CultureInfo.InvariantCulture, $"{build} {measured}"));
        }

        steps.Add($"{EngineCatalog.Bepu}'s divergence results in {mode} cover every stream compared on each required build: {string.Join(", ", covered)}");
        steps.Add($"{EngineCatalog.Bepu} wins with {DecisionOutcome.NonExact}");
        return new ModeDecision(mode, DecisionBranch.NonExactBepu, DecisionOutcome.NonExact, EngineCatalog.Bepu, [], null, null, null, null, null, steps);
    }

    /// <summary>Rule step 3 for the fixture pair, which has no NonExact branch (it is Bepu's).</summary>
    private static ModeDecision NoneForFixtures(string mode) => NoneDecision(
        mode,
        ["no candidate is Qualified", $"the NonExact branch is {EngineCatalog.Bepu}'s, and the fixture pair is decided without it"]);

    private static ModeDecision NoneDecision(string mode, List<string> steps)
    {
        steps.Add("no winner");
        return new ModeDecision(mode, DecisionBranch.None, DecisionOutcome.None, null, [], null, null, null, null, null, steps);
    }

    /// <summary>Per mode, each candidate with a cost, Brotli bytes or divergence maxima there, in the report's order.</summary>
    private static DecidingNumber[] DecidingNumbers(string[] modes, Entry[] entries)
    {
        var numbers = new List<DecidingNumber>();
        foreach (var mode in modes)
        {
            foreach (var entry in entries)
            {
                var cost = entry.Cost(mode)?.Text;
                var bytes = entry.Brotli(mode)?.Text;
                var results = entry.Divergence(mode);
                var divergence = results.Length == 0
                    ? null
                    : new DivergenceMaxima(Largest(results, "position"), Largest(results, "orientation"), Largest(results, "linearVelocity"));
                if (cost is not null || bytes is not null || divergence is not null)
                {
                    numbers.Add(new DecidingNumber(mode, entry.Name, cost, bytes, divergence));
                }
            }
        }

        return [.. numbers];
    }

    /// <summary>
    /// The largest <c>&lt;quantity&gt;.max</c> among <paramref name="results"/>, as the report writes it, or null. The maxima
    /// are compared as <see cref="double"/>, the type the measurement wrote them in: validation admits any finite error at
    /// least 0 (tasks.md T113), and one beyond <see cref="decimal"/>'s range, from a build that blew up, is still the largest.
    /// </summary>
    private static string? Largest(JsonElement[] results, string quantity)
    {
        string? text = null;
        var largest = double.MinValue;
        foreach (var result in results)
        {
            if (result.TryGetProperty(quantity, out var value) && value.ValueKind == JsonValueKind.Object
                && value.TryGetProperty("max", out var max) && max.ValueKind == JsonValueKind.Number
                && max.TryGetDouble(out var number) && (text is null || number > largest))
            {
                largest = number;
                text = max.GetRawText();
            }
        }

        return text;
    }

    /// <summary>The evidence (FR-027): each distinct winner's US1 scenario 10 verdict, each candidate's parallel-phase evidence, Bepu's vector pin.</summary>
    private static DecisionEvidence Evidence(List<ModeDecision> decisions, Entry[] entries, Entry? bepu)
    {
        var winners = decisions.Select(decision => decision.Winner).OfType<string>().Distinct(StringComparer.Ordinal);
        var loads = winners
            .Select(winner => entries.First(entry => entry.Name == winner))
            .Select(entry => new WinnerLoad(entry.Name, entry.CheckVerdict(ServerResetScenario) == "Pass"))
            .ToArray();
        var phases = entries.Select(entry => new ParallelPhase(entry.Name, entry.Element.GetProperty("parallelEvidence"))).ToArray();
        var pin = bepu is not null && bepu.Element.TryGetProperty("vectorPin", out var vectorPin) ? vectorPin : default;
        return new DecisionEvidence(loads, phases, pin);
    }

    /// <summary>Every <c>LicenseNotAllowed</c> reason of any candidate in any mode, once per component, version, expression and candidate.</summary>
    private static AmendmentCandidate[] AmendmentCandidates(string[] modes, Entry[] entries)
    {
        var found = new List<AmendmentCandidate>();
        foreach (var entry in entries)
        {
            foreach (var mode in modes)
            {
                foreach (var reason in entry.StatusElement(mode).GetProperty("reasons").EnumerateArray())
                {
                    if (Text(reason, "code") != StatusTable.LicenseNotAllowed || !reason.TryGetProperty("details", out var details))
                    {
                        continue;
                    }

                    var candidate = new AmendmentCandidate(Text(details, "component"), Text(details, "version"), Text(details, "expression"), entry.Name);
                    if (!found.Contains(candidate))
                    {
                        found.Add(candidate);
                    }
                }
            }
        }

        return [.. found];
    }

    /// <summary>A decimal as a step writes a threshold: invariant, no exponent, no trailing zero.</summary>
    internal static string Format(decimal value) => value.ToString("0.############################", CultureInfo.InvariantCulture);

    private static string? Text(JsonElement element, string member) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(member, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>A number of the report: its JSON text, and its value, null when it is outside <see cref="decimal"/>'s range.</summary>
    private readonly record struct Number(decimal? Value, string Text);

    /// <summary>A value the rule compares: a number of the report at least 0 and inside <see cref="decimal"/>'s range.</summary>
    private readonly record struct Compared(decimal Value, string Text);

    /// <summary>One <c>candidates[]</c> or <c>fixtures[]</c> entry of the report, read.</summary>
    private sealed class Entry(JsonElement element, string path)
    {
        public JsonElement Element { get; } = element;

        public string Path { get; } = path;

        public string Name { get; } = element.GetProperty("candidate").GetString()!;

        public JsonElement StatusElement(string mode) =>
            Element.GetProperty("statuses").EnumerateArray().First(status => Text(status, "mode") == mode);

        public string? Status(string mode) => Text(StatusElement(mode), "status");

        /// <summary>c: <c>browser[m].stepCost[chromium-worker, vehicles 1].meanMicros</c>, or null.</summary>
        public Number? Cost(string mode)
        {
            if (Browser(mode) is not { } entry || !entry.TryGetProperty("stepCost", out var costs) || costs.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var cost in costs.EnumerateArray())
            {
                if (Text(cost, "runtime") == DecidingRuntime
                    && cost.TryGetProperty("vehicles", out var vehicles) && vehicles.ValueKind == JsonValueKind.Number
                    && vehicles.TryGetInt32(out var count) && count == 1)
                {
                    return NumberOf(cost, "meanMicros");
                }
            }

            return null;
        }

        /// <summary>d: <c>browser[m].download.brotliBytes</c>, or null.</summary>
        public Number? Brotli(string mode) =>
            Browser(mode) is { } entry && entry.TryGetProperty("download", out var download) && download.ValueKind == JsonValueKind.Object
                ? NumberOf(download, "brotliBytes")
                : null;

        /// <summary>
        /// The streams <paramref name="build"/> compared in <paramref name="mode"/>: its result's <c>streams.named</c> plus
        /// <c>streams.generated</c> in the candidate's status, 0 where the report gives none.
        /// </summary>
        public int StreamsCompared(string mode, string build)
        {
            if (!StatusElement(mode).TryGetProperty("builds", out var builds) || builds.ValueKind != JsonValueKind.Array)
            {
                return 0;
            }

            foreach (var entry in builds.EnumerateArray())
            {
                if (Text(entry, "build") == build && entry.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Object)
                {
                    return Count(streams, "named") + Count(streams, "generated");
                }
            }

            return 0;
        }

        /// <summary>The candidate's <c>divergence[]</c> results in <paramref name="mode"/>, in the report's order.</summary>
        public JsonElement[] Divergence(string mode) =>
            Element.TryGetProperty("divergence", out var divergence) && divergence.ValueKind == JsonValueKind.Array
                ? [.. divergence.EnumerateArray().Where(result => Text(result, "mode") == mode)]
                : [];

        public string? CheckVerdict(string scenario) =>
            Element.TryGetProperty("checks", out var checks) && checks.ValueKind == JsonValueKind.Array
                ? checks.EnumerateArray().Where(check => Text(check, "scenario") == scenario).Select(check => Text(check, "verdict")).FirstOrDefault()
                : null;

        private JsonElement? Browser(string mode)
        {
            if (!Element.TryGetProperty("browser", out var browser) || browser.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var entry in browser.EnumerateArray())
            {
                if (Text(entry, "mode") == mode)
                {
                    return entry;
                }
            }

            return null;
        }

        private static int Count(JsonElement parent, string member) =>
            parent.TryGetProperty(member, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count) && count > 0
                ? count
                : 0;

        private static Number? NumberOf(JsonElement parent, string member) =>
            parent.TryGetProperty(member, out var value) && value.ValueKind == JsonValueKind.Number
                ? new Number(value.TryGetDecimal(out var number) ? number : null, value.GetRawText())
                : null;
    }
}
