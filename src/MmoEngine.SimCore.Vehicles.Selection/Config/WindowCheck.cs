using System.Globalization;
using System.Text.Json;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Vehicles.Selection.Config;

/// <summary>
/// The window check (US5 scenario 6, FR-022; specs/016-vehicle-physics-selection/contracts/selection-config.md#window-check-us5-scenario-6-fr-022,
/// research R23; tasks.md T112): for every network profile and each tested step rate, the divergence window covers the
/// profile's reconciliation span. With W = ⌈<c>divergence.windowSeconds</c> × rate⌉
/// (<see cref="DivergenceMeasurement.WindowSteps"/>) and span = ⌈(<c>roundTripMs</c> + 2 × <c>jitterMs</c>) / 1000 ×
/// rate⌉ + 2 + (<c>lossPercent</c> &gt; 0 ? 1 : 0), every pair needs span ≤ W.
/// </summary>
/// <remarks>
/// The profiles are 014's network profiles (<c>harness/profiles/*.json</c>), of which the check reads <c>name</c>,
/// <c>roundTripMs</c>, <c>jitterMs</c> and <c>lossPercent</c>, each number as a <see cref="decimal"/> (research R25), so
/// Poor's 350 / 1000 × 20 is exactly 7. The window comes from the configuration, never a constant.
/// </remarks>
public static class WindowCheck
{
    /// <summary>The tested step rates, in order: 20, 30 and 60 Hz.</summary>
    public static IReadOnlyList<int> Rates { get; } = [20, 30, 60];

    private const string ProfilePattern = "*.json";

    /// <summary>
    /// Runs the check over every <c>*.json</c> directly in <paramref name="profilesDirectory"/>: one
    /// <see cref="WindowCheckPair"/> per profile and rate, the profiles in ordinal order of their file names, each at
    /// <see cref="Rates"/> in order; the failure line of each pair whose span is greater than its window, in pair order,
    /// <c>profile &lt;name&gt; at &lt;rate&gt; Hz: reconciliation span &lt;n&gt; steps, window &lt;w&gt; steps</c>.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// The check cannot run, the message naming the folder or file: the folder does not exist or holds no <c>*.json</c>
    /// (a check over no profile shows nothing, so it never passes), or a profile cannot be read, is not JSON, lacks one
    /// of the four members (a string <c>name</c> and three numbers), or gives a span too large to count.
    /// </exception>
    public static WindowCheckResult Run(SelectionConfig selectionConfig, string profilesDirectory)
    {
        ArgumentNullException.ThrowIfNull(selectionConfig);
        ArgumentException.ThrowIfNullOrEmpty(profilesDirectory);
        if (!Directory.Exists(profilesDirectory))
        {
            throw new InvalidDataException($"--profiles {profilesDirectory}: the directory does not exist");
        }

        string[] files;
        try
        {
            files = Directory.GetFiles(profilesDirectory, ProfilePattern, SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"--profiles {profilesDirectory}: the directory cannot be read ({ex.Message})", ex);
        }

        if (files.Length == 0)
        {
            throw new InvalidDataException($"--profiles {profilesDirectory}: the directory holds no {ProfilePattern} profile, so the check has nothing to cover");
        }

        Array.Sort(files, static (a, b) => string.CompareOrdinal(Path.GetFileName(a), Path.GetFileName(b)));
        var pairs = new List<WindowCheckPair>();
        var failures = new List<string>();
        foreach (var file in files)
        {
            var profile = ReadProfile(file);
            foreach (var hz in Rates)
            {
                var window = DivergenceMeasurement.WindowSteps(selectionConfig.Divergence.WindowSeconds, hz);
                var pair = new WindowCheckPair(profile.Name, hz, Span(profile, hz, file), window);
                pairs.Add(pair);
                if (pair.SpanSteps > pair.WindowSteps)
                {
                    failures.Add(string.Create(
                        CultureInfo.InvariantCulture,
                        $"profile {pair.Profile} at {pair.Hz} Hz: reconciliation span {pair.SpanSteps} steps, window {pair.WindowSteps} steps"));
                }
            }
        }

        return new WindowCheckResult(pairs, failures);
    }

    /// <summary>The reconciliation span of <paramref name="profile"/> at <paramref name="hz"/>, in exact decimal arithmetic.</summary>
    private static int Span(Profile profile, int hz, string file)
    {
        try
        {
            var steps = decimal.Ceiling((profile.RoundTripMs + (2m * profile.JitterMs)) / 1000m * hz);
            return checked((int)steps + 2 + (profile.LossPercent > 0m ? 1 : 0));
        }
        catch (OverflowException ex)
        {
            throw new InvalidDataException($"{file}: the reconciliation span at {hz} Hz is too large to count ({ex.Message})", ex);
        }
    }

    /// <summary>The four members the check reads from the profile at <paramref name="file"/>, opened read-only.</summary>
    private static Profile ReadProfile(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException($"{file}: the profile is not a JSON object");
            }

            var name = root.TryGetProperty("name", out var nameValue) && nameValue.ValueKind == JsonValueKind.String
                ? nameValue.GetString()!
                : throw new InvalidDataException($"{file}: the profile lacks name, a string");
            return new Profile(name, Number(root, "roundTripMs", file), Number(root, "jitterMs", file), Number(root, "lossPercent", file));
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{file}: the profile is not JSON ({ex.Message})", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"{file}: the profile cannot be read ({ex.Message})", ex);
        }
    }

    private static decimal Number(JsonElement root, string member, string file) =>
        root.TryGetProperty(member, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var number)
            ? number
            : throw new InvalidDataException($"{file}: the profile lacks {member}, a number");

    private sealed record Profile(string Name, decimal RoundTripMs, decimal JitterMs, decimal LossPercent);
}

/// <summary>One profile at one step rate: its reconciliation span and the window, in steps.</summary>
public sealed record WindowCheckPair(string Profile, int Hz, int SpanSteps, int WindowSteps);

/// <summary>
/// The window check's result: every <see cref="WindowCheckPair"/>, profile by profile and rate by rate; the failure line of
/// each pair the window does not cover, in pair order; and <see cref="Covered"/>, true when there is none.
/// </summary>
public sealed record WindowCheckResult(IReadOnlyList<WindowCheckPair> Pairs, IReadOnlyList<string> Failures)
{
    /// <summary>Whether the window covers every pair.</summary>
    public bool Covered => Failures.Count == 0;
}
