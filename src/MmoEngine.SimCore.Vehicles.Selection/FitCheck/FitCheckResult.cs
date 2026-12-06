using System.Globalization;
using System.Text;
using System.Text.Json;
using MmoEngine.SimCore.Vehicles.Selection.License;

namespace MmoEngine.SimCore.Vehicles.Selection.FitCheck;

/// <summary>
/// One fit-check criterion's verdict (contracts/selection-report.md#fit-check): its letter, whether it passed, whether it
/// could not be evaluated (a fail with its reason, never a pass, research R12), and its evidence or reason, a non-blank
/// text with no absolute path.
/// </summary>
public sealed record CriterionResult(string Criterion, bool Passed, bool NotEvaluated, string Evidence);

/// <summary>Criterion (a)'s or (e)'s evidence as the slice-2 collectors and builds write it: whether it passed, and why.</summary>
public sealed record CriterionEvidence(bool Passed, string Evidence);

/// <summary>
/// What <see cref="FitCheck.Evaluate"/> reads besides the committed files: criterion (c)'s license scan of both targets
/// (contracts/license-scan.md#output), and criteria (a)'s and (e)'s evidence, null when it was not collected.
/// </summary>
public sealed record FitCheckInput(LicenseResult ServerLicense, LicenseResult BrowserLicense, CriterionEvidence? PublishedInterfaces, CriterionEvidence? Builds);

/// <summary>
/// The fit check's verdicts (contracts/selection-report.md#fit-check, the report's <c>fitCheck</c>): one
/// <see cref="CriterionResult"/> per criterion, in the evaluation order c, b, d, f, a, e (<see cref="FitCheck.Order"/>).
/// Rapier is a full candidate only when all six pass (<see cref="Passed"/>); otherwise each of
/// <see cref="FailedCriteria"/> is a <c>FitCheckFailed</c> reason in every mode.
/// </summary>
public sealed class FitCheckResult
{
    /// <summary>A result of <paramref name="criteria"/>, which must be the six criteria in <see cref="FitCheck.Order"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="criteria"/> is null.</exception>
    /// <exception cref="ArgumentException">The criteria are not a to f in the order c, b, d, f, a, e, or one has blank evidence.</exception>
    public FitCheckResult(IEnumerable<CriterionResult> criteria)
    {
        ArgumentNullException.ThrowIfNull(criteria);
        Criteria = [.. criteria];
        if (!Criteria.Select(c => c?.Criterion).SequenceEqual(FitCheck.Order, StringComparer.Ordinal))
        {
            throw new ArgumentException($"The criteria must be {string.Join(", ", FitCheck.Order)} in that order.", nameof(criteria));
        }

        if (Criteria.Any(c => string.IsNullOrWhiteSpace(c.Evidence)))
        {
            throw new ArgumentException("Every criterion needs its evidence or reason.", nameof(criteria));
        }
    }

    /// <summary>The criteria in evaluation order.</summary>
    public IReadOnlyList<CriterionResult> Criteria { get; }

    /// <summary>Whether all six criteria passed.</summary>
    public bool Passed => Criteria.All(c => c.Passed);

    /// <summary>The criteria that failed, in evaluation order, the first being the status's criterion.</summary>
    public IReadOnlyList<string> FailedCriteria => [.. Criteria.Where(c => !c.Passed).Select(c => c.Criterion)];

    /// <summary>
    /// The verdicts of a fit check that was not run: each criterion a fail, not evaluated, with <paramref name="reason"/>.
    /// The selection run writes it for Rapier when its phase 1 does not run; a fit check that did not run passed none of
    /// the six, so each criterion is a <c>FitCheckFailed</c> reason and Rapier is NotTested in every mode (FR-030;
    /// tasks.md T119).
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="reason"/> is blank.</exception>
    public static FitCheckResult NotRun(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new FitCheckResult(FitCheck.Order.Select(criterion => new CriterionResult(criterion, false, true, reason)));
    }

    /// <summary>
    /// Writes the report's <c>fitCheck</c> object: <c>order</c>, the criteria's letters in evaluation order, and
    /// <c>criteria</c>, each criterion by its letter in alphabetical order as <c>{verdict, notEvaluated, evidence}</c>.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is null.</exception>
    public void Write(Utf8JsonWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteStartObject();
        writer.WriteStartArray("order");
        foreach (var criterion in Criteria)
        {
            writer.WriteStringValue(criterion.Criterion);
        }

        writer.WriteEndArray();
        writer.WriteStartObject("criteria");
        foreach (var criterion in Criteria.OrderBy(c => c.Criterion, StringComparer.Ordinal))
        {
            writer.WriteStartObject(criterion.Criterion);
            writer.WriteString("verdict", criterion.Passed ? FitCheckFile.Pass : FitCheckFile.Fail);
            writer.WriteBoolean("notEvaluated", criterion.NotEvaluated);
            writer.WriteString("evidence", criterion.Evidence);
            writer.WriteEndObject();
        }

        writer.WriteEndObject();
        writer.WriteEndObject();
    }
}

/// <summary>
/// A fit-check input file (contracts/selection-report.md#fit-check; tasks.md T119): <c>{"order", "criteria",
/// "license"}</c>, where <c>order</c> and <c>criteria</c> are the report's <c>fitCheck</c> member and <c>license</c> is
/// criterion (c)'s scan as <c>server</c> and <c>browser</c>, each in contracts/license-scan.md#output's shape. The
/// committed fixtures in <c>simcore/vehicles/fixtures/fitcheck/</c> are such files, and <c>vehicles fitcheck</c>
/// (tasks.md T175) writes one. The selection run's phase 1 takes its verdicts as given.
/// </summary>
/// <param name="FitCheck">The verdicts, in the file's order.</param>
/// <param name="ServerLicense">Criterion (c)'s scan of the server target.</param>
/// <param name="BrowserLicense">Criterion (c)'s scan of the browser target.</param>
public sealed record FitCheckFile(FitCheckResult FitCheck, LicenseResult ServerLicense, LicenseResult BrowserLicense)
{
    /// <summary>A criterion's verdict when it passed.</summary>
    public const string Pass = "pass";

    /// <summary>A criterion's verdict when it failed or could not be evaluated.</summary>
    public const string Fail = "fail";

    /// <summary>
    /// Reads the file at <paramref name="path"/>, opened read-only: exactly <c>order</c> (c, b, d, f, a, e),
    /// <c>criteria</c> (exactly a to f, each exactly <c>{verdict, notEvaluated, evidence}</c>, the verdict <c>pass</c> or
    /// <c>fail</c>, a criterion not evaluated a fail, the evidence a non-blank string) and <c>license</c> (exactly
    /// <c>server</c> and <c>browser</c>, each <see cref="LicenseResult.FromJson"/>'s), with criterion (c) a <c>fail</c>
    /// exactly when a <c>license</c> target is <see cref="LicenseVerdict.Blocked"/>, since <c>license</c> is its scan.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="path"/> is null.</exception>
    /// <exception cref="InvalidDataException">
    /// The file cannot be opened (an empty or invalid path among the reasons), cannot be read or is not such a file; the
    /// message, one line, names the file, any control character of its path written as <c>\uXXXX</c>, and the problem.
    /// </exception>
    public static FitCheckFile Read(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var document = JsonDocument.Parse(stream);
            return Parse(document.RootElement);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException or InvalidDataException)
        {
            throw new InvalidDataException($"the fit-check input {OneLine(path)} cannot be read: {OneLine(ex.Message)}", ex);
        }
    }

    /// <summary><paramref name="text"/> with each control character written as <c>\uXXXX</c>, so it prints as one line.</summary>
    private static string OneLine(string text)
    {
        if (!text.Any(char.IsControl))
        {
            return text;
        }

        var line = new StringBuilder(text.Length + 16);
        foreach (var c in text)
        {
            if (char.IsControl(c))
            {
                line.Append(CultureInfo.InvariantCulture, $"\\u{(int)c:x4}");
            }
            else
            {
                line.Append(c);
            }
        }

        return line.ToString();
    }

    private static FitCheckFile Parse(JsonElement root)
    {
        Members(root, "the input", "order", "criteria", "license");
        var order = root.GetProperty("order");
        if (order.ValueKind != JsonValueKind.Array
            || !order.EnumerateArray().Select(c => c.ValueKind == JsonValueKind.String ? c.GetString() : null).SequenceEqual(Selection.FitCheck.FitCheck.Order, StringComparer.Ordinal))
        {
            throw new InvalidDataException($"order: must be [{string.Join(",", Selection.FitCheck.FitCheck.Order.Select(c => $"\"{c}\""))}]");
        }

        var criteria = root.GetProperty("criteria");
        Members(criteria, "criteria", [.. Selection.FitCheck.FitCheck.Order.Order(StringComparer.Ordinal)]);
        var results = new List<CriterionResult>();
        foreach (var letter in Selection.FitCheck.FitCheck.Order)
        {
            var at = "criteria." + letter;
            var criterion = criteria.GetProperty(letter);
            Members(criterion, at, "verdict", "notEvaluated", "evidence");
            var verdict = criterion.GetProperty("verdict");
            var passed = verdict.ValueKind == JsonValueKind.String ? verdict.GetString() : null;
            if (passed is not (Pass or Fail))
            {
                throw new InvalidDataException($"{at}.verdict: must be \"{Pass}\" or \"{Fail}\"");
            }

            var notEvaluated = criterion.GetProperty("notEvaluated");
            if (notEvaluated.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw new InvalidDataException($"{at}.notEvaluated: must be true or false");
            }

            if (notEvaluated.GetBoolean() && passed == Pass)
            {
                throw new InvalidDataException($"{at}: a criterion that was not evaluated is a fail, never a pass");
            }

            var evidence = criterion.GetProperty("evidence");
            if (evidence.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(evidence.GetString()))
            {
                throw new InvalidDataException($"{at}.evidence: must be a non-blank string");
            }

            results.Add(new CriterionResult(letter, passed == Pass, notEvaluated.GetBoolean(), evidence.GetString()!));
        }

        var license = root.GetProperty("license");
        Members(license, "license", [.. Inventory.Targets]);
        var server = Target(license, Inventory.Targets[0]);
        var browser = Target(license, Inventory.Targets[1]);

        // license is criterion (c)'s scan (contracts/license-scan.md), and (c) passes exactly when neither target is
        // Blocked (FitCheck.Evaluate), so a (c) that disagrees with its own scans would schedule a Rapier that is then
        // LicenseBlocked, or leave one NotTested with no amendment candidate.
        var licensePassed = results.Single(c => c.Criterion == "c").Passed;
        var blocked = server.Verdict == LicenseVerdict.Blocked || browser.Verdict == LicenseVerdict.Blocked;
        if (licensePassed == blocked)
        {
            throw new InvalidDataException(
                $"criteria.c: is \"{(licensePassed ? Pass : Fail)}\" but license.{Inventory.Targets[0]} is {server.Verdict} and license.{Inventory.Targets[1]} is {browser.Verdict}; (c) fails exactly when a target is {LicenseVerdict.Blocked}");
        }

        return new FitCheckFile(new FitCheckResult(results), server, browser);
    }

    private static LicenseResult Target(JsonElement license, string target)
    {
        try
        {
            return LicenseResult.FromJson(license.GetProperty(target));
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException($"license.{target}: {ex.Message}", ex);
        }
    }

    /// <summary><paramref name="element"/> is an object with exactly <paramref name="names"/>.</summary>
    private static void Members(JsonElement element, string at, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException($"{at}: must be an object");
        }

        foreach (var name in names.Where(name => !element.TryGetProperty(name, out _)))
        {
            throw new InvalidDataException($"{at}: missing {name}");
        }

        foreach (var property in element.EnumerateObject().Where(property => Array.IndexOf(names, property.Name) < 0))
        {
            throw new InvalidDataException($"{at}: \"{property.Name}\" is not a member");
        }
    }
}
