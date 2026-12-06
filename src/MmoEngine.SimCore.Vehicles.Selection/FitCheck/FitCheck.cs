using System.Globalization;
using MmoEngine.SimCore.Vehicles.Selection.License;

namespace MmoEngine.SimCore.Vehicles.Selection.FitCheck;

/// <summary>
/// Rapier's fit check (FR-030; contracts/selection-report.md#fit-check; research R12): the six criteria in the order c, b,
/// d, f, a, e. Criteria (b), (d) and (f) are read from the files under the repository root they are given
/// (<see cref="ManifestCriterion"/>, <see cref="IsolationCriterion"/>, <see cref="LineCountCriterion"/>), so a test can hand
/// them a copy; criteria (c), (a) and (e) take their evidence from a <see cref="FitCheckInput"/>, which the slice-2
/// collectors and builds write (tasks.md T175).
/// </summary>
/// <remarks>
/// Criterion (c) passes when neither target's license result is Blocked; its evidence names each blocked component with
/// its version, expression and target. Criteria (a) and (e) take the input's evidence when (c) passes, and are each a fail
/// with <c>notEvaluated</c> and their own reason when the input has none. When (c) fails they could not be evaluated
/// without linking a component (c) rejected, so each is a fail with <c>notEvaluated</c> and a reason naming
/// <c>(c)</c>, whatever the input says: never a pass.
/// </remarks>
public static class FitCheck
{
    /// <summary>Rapier's adapter, repository-relative with <c>/</c>, whose code criterion (f) counts.</summary>
    public const string AdapterDirectory = "src/MmoEngine.SimCore.Vehicles.Rapier";

    /// <summary>Rapier's manifest-only crate, repository-relative with <c>/</c>, which criterion (b) reads.</summary>
    public const string NativeDirectory = AdapterDirectory + "/native";

    /// <summary>The criteria in evaluation order (research R12).</summary>
    public static IReadOnlyList<string> Order { get; } = ["c", "b", "d", "f", "a", "e"];

    /// <summary>
    /// Evaluates the six criteria in <see cref="Order"/>: (c) from <paramref name="input"/>'s license results, (b), (d) and
    /// (f) from the files under <paramref name="repositoryRoot"/>, and (a) and (e) from <paramref name="input"/>'s evidence
    /// when (c) passes.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="repositoryRoot"/> is null or empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="input"/> is null.</exception>
    public static FitCheckResult Evaluate(string repositoryRoot, FitCheckInput input)
    {
        ArgumentException.ThrowIfNullOrEmpty(repositoryRoot);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.ServerLicense);
        ArgumentNullException.ThrowIfNull(input.BrowserLicense);
        var license = LicenseCriterion(input.ServerLicense, input.BrowserLicense);
        CriterionResult[] criteria =
        [
            license,
            ManifestCriterion.Evaluate(Under(repositoryRoot, NativeDirectory)),
            IsolationCriterion.Evaluate(repositoryRoot),
            LineCountCriterion.Evaluate(Under(repositoryRoot, AdapterDirectory)),
            Collected("a", license.Passed, input.PublishedInterfaces, "the shim's build against the crates.io API with every IVehicleEngine operation exported"),
            Collected("e", license.Passed, input.Builds, "the server and browser builds within 15 minutes with flat-accel-30hz run to completion"),
        ];
        return new FitCheckResult(criteria);
    }

    /// <summary>
    /// Criterion (c): passes when neither target's result is Blocked. Its evidence names every blocked component as
    /// <c>&lt;target&gt; blocks &lt;component&gt; &lt;version&gt; (&lt;expression&gt;, &lt;reason&gt;)</c>, or each target's
    /// verdict and component count when nothing is blocked.
    /// </summary>
    private static CriterionResult LicenseCriterion(LicenseResult server, LicenseResult browser)
    {
        var targets = new[] { (Target: BuildScan.ServerTarget, Result: server), (Target: BuildScan.BrowserTarget, Result: browser) };
        var blocked = targets
            .SelectMany(t => t.Result.Blocked.Select(b => string.Create(
                CultureInfo.InvariantCulture,
                $"{t.Target} blocks {b.Component} {b.Version} ({b.Expression ?? "no license declared"}, {b.Reason})")))
            .ToArray();
        var passed = targets.All(t => t.Result.Verdict != LicenseVerdict.Blocked);
        var evidence = passed
            ? string.Join(
                "; ",
                targets.Select(t => string.Create(CultureInfo.InvariantCulture, $"{t.Target} {t.Result.Verdict} with {t.Result.ComponentCount} components, none blocked")))
            : string.Join("; ", blocked);
        return new CriterionResult("c", passed, false, evidence);
    }

    /// <summary>
    /// Criterion (a) or (e): not evaluated with a reason naming (c) when (c) failed; not evaluated when no evidence was
    /// collected; else the evidence's verdict and text.
    /// </summary>
    private static CriterionResult Collected(string criterion, bool licensePassed, CriterionEvidence? evidence, string what)
    {
        if (!licensePassed)
        {
            return new CriterionResult(
                criterion,
                false,
                true,
                $"not evaluated: (c) blocked a component the shim links, so {what} was not attempted");
        }

        return evidence is null || string.IsNullOrWhiteSpace(evidence.Evidence)
            ? new CriterionResult(criterion, false, true, $"not evaluated: no evidence of {what} was collected")
            : new CriterionResult(criterion, evidence.Passed, false, evidence.Evidence);
    }

    /// <summary><paramref name="relative"/>, a repository-relative path with <c>/</c>, under <paramref name="root"/>.</summary>
    internal static string Under(string root, string relative) => Path.Combine([root, .. relative.Split('/')]);
}
