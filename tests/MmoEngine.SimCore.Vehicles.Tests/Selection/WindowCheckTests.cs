using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Config;

namespace MmoEngine.SimCore.Vehicles.Tests.Selection;

/// <summary>
/// The window check (US5 scenario 6, FR-022; specs/016-vehicle-physics-selection/contracts/selection-config.md#window-check-us5-scenario-6-fr-022,
/// research R23; tasks.md T110): for every committed network profile (<c>harness/profiles/*.json</c>) and each tested
/// step rate, 20, 30 and 60 Hz, the selection configuration's divergence window covers the profile's reconciliation span,
/// <c>window = ceil(windowSeconds × rate)</c> and <c>span = ceil((roundTripMs + 2 × jitterMs) / 1000 × rate) + 2 +
/// (lossPercent &gt; 0 ? 1 : 0)</c>, span ≤ window; a pair the window does not cover fails, named as <c>profile &lt;name&gt;
/// at &lt;rate&gt; Hz: reconciliation span &lt;n&gt; steps, window &lt;w&gt; steps</c>. <c>simcore vehicles selection-config
/// check [&lt;file&gt;] [--profiles harness/profiles]</c> validates the configuration and runs the check
/// (contracts/vehicles-cli.md, <c>vehicles</c> commands): 0 valid and covered, 1 invalid or a profile not covered, 2 a file
/// it cannot check.
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call (<c>src/MmoEngine.SimCore.Vehicles.Selection/Config/WindowCheck.cs</c>, tasks.md T112):
/// <c>WindowCheck.Run(SelectionConfig selectionConfig, string profilesDirectory)</c> reads every <c>*.json</c> directly in
/// <paramref name="profilesDirectory"/> as one of 014's network profiles, of which it reads <c>name</c>,
/// <c>roundTripMs</c>, <c>jitterMs</c> and <c>lossPercent</c> (numbers read as <see cref="decimal"/>, as the selection
/// configuration's are, research R25, so Poor's 350 / 1000 × 20 is exactly 7), and returns a <c>WindowCheckResult</c>
/// with <c>Pairs</c>, one <c>WindowCheckPair</c> per profile and rate: the profiles in ordinal order of their file names,
/// each at 20, 30 and 60 Hz in that order, each pair with <c>Profile</c> (the profile's <c>name</c>), <c>Hz</c>,
/// <c>SpanSteps</c> and <c>WindowSteps</c> (each an <see cref="int"/>); <c>Failures</c>, the line of each pair whose span
/// is greater than its window, in <c>Pairs</c> order; and <c>Covered</c>, true when there is no failure. The window
/// comes from the configuration's <c>divergence.windowSeconds</c>, never a constant.
/// </para>
/// <para>
/// The command prints the configuration's <c>&lt;path&gt;: &lt;message&gt;</c> lines on stdout when it is invalid (the
/// window check does not run then, having no window), else the window check's failure lines on stdout, and nothing when
/// the configuration is valid and every pair is covered (quickstart.md, "Check the configurations": no output and exit
/// 0). A file it cannot check is a refused input, exit 2, with nothing on stdout and one <c>vehicles selection-config
/// check: </c> line on stderr naming it: a configuration file that does not exist, a profiles directory that does not
/// exist or holds no <c>*.json</c> (a check over no profile shows nothing, so it never passes), and a profile that is not
/// JSON or lacks one of the four members it reads. Its defaults, <c>simcore/vehicles/selection.json</c> and
/// <c>harness/profiles</c>, are read from the working directory, the repository root, as every <c>simcore</c> command's
/// are.
/// </para>
/// <para>
/// Committed files are opened read-only through <see cref="RepoPaths"/>; fixture profiles and configurations are written
/// to unique <see cref="TempDirectories"/> directories.
/// </para>
/// </remarks>
public sealed class WindowCheckTests
{
    /// <summary>The stderr prefix of the command's refusals.</summary>
    private const string CheckPrefix = "vehicles selection-config check: ";

    /// <summary>The jitter of every fixture profile, ms; it counts twice in the span.</summary>
    private const int FixtureJitterMs = 50;

    /// <summary>The fixture profile one step over the window at its row's rate.</summary>
    private const string OverProfile = "Over";

    /// <summary>The fixture profile exactly at the window at its row's rate.</summary>
    private const string ExactProfile = "Exact";

    /// <summary>The committed selection configuration, repository-relative.</summary>
    private static readonly string[] CommittedConfig = ["simcore", "vehicles", "selection.json"];

    /// <summary>The committed network profiles, repository-relative.</summary>
    private static readonly string[] CommittedProfiles = ["harness", "profiles"];

    /// <summary>
    /// Rows <c>(hz, Poor's span, window)</c> at the committed 0.5 s window: Poor (250 ms, 50 ms, 3%) needs 7 + 2 + 1 = 10 of
    /// 10 steps at 20 Hz, exactly the window, 11 + 2 + 1 = 14 of 15 at 30 Hz and 21 + 2 + 1 = 24 of 30 at 60 Hz.
    /// </summary>
    public static TheoryData<int, int, int> CommittedRates => new()
    {
        { 20, 10, 10 },
        { 30, 14, 15 },
        { 60, 24, 30 },
    };

    /// <summary>
    /// Rows <c>(hz, lossPercent, roundTripMs of Over, roundTripMs of Exact, window)</c>, both profiles with a jitter of
    /// 50 ms, at the committed 0.5 s window. At its row's rate Over's span is the window plus one and Exact's the window:
    /// lossy, 20 Hz: 375 ms → ceil(7.5) + 3 = 11 and 325 ms → ceil(6.5) + 3 = 10; 30 Hz: 420 ms → ceil(12.6) + 3 = 16 and
    /// 380 ms → ceil(11.4) + 3 = 15; 60 Hz: 460 ms → ceil(27.6) + 3 = 31 and 440 ms → ceil(26.4) + 3 = 30; lossless,
    /// 20 Hz: 425 ms → ceil(8.5) + 2 = 11 and 375 ms → ceil(7.5) + 2 = 10; 30 Hz: 450 ms → ceil(13.5) + 2 = 16 and
    /// 420 ms → ceil(12.6) + 2 = 15; 60 Hz: 475 ms → ceil(28.5) + 2 = 31 and 460 ms → ceil(27.6) + 2 = 30 (the round trip
    /// plus twice the jitter, so a jitter counted once, or a lost-update step added without loss, covers Over). No product
    /// is a whole number, so the ceiling is the same in any arithmetic.
    /// </summary>
    public static TheoryData<int, int, int, int, int> OverRows => new()
    {
        { 20, 1, 275, 225, 10 },
        { 30, 1, 320, 280, 15 },
        { 60, 1, 360, 340, 30 },
        { 20, 0, 325, 275, 10 },
        { 30, 0, 350, 320, 15 },
        { 60, 0, 375, 360, 30 },
    };

    /// <summary>
    /// Rows of <see cref="SelectionConfigCheckExitCodes"/>: <c>committed</c> (the committed files, given explicitly),
    /// <c>defaults</c> (no file and no <c>--profiles</c>, from the repository root), <c>invalid-config</c>
    /// (<c>divergence.windowSeconds</c> 0), <c>profile-not-covered</c> (the committed configuration over a folder holding a
    /// profile one step over the window at 20 Hz), <c>window-too-short</c> (a valid configuration whose window is 0.45 s,
    /// over the committed profiles), <c>config-at-the-limit</c> and <c>config-over-the-limit</c> (the committed configuration
    /// padded with trailing spaces to exactly <see cref="SelectionConfigValidator.MaxFileLength"/> bytes, 1 MiB, and to one
    /// byte more), <c>missing-config</c>, <c>missing-profiles</c>, <c>empty-profiles</c>, <c>profile-not-json</c> and
    /// <c>profile-without-jitter</c>.
    /// </summary>
    public static TheoryData<string> ExitCodeCases =>
    [
        "committed",
        "defaults",
        "invalid-config",
        "profile-not-covered",
        "window-too-short",
        "config-at-the-limit",
        "config-over-the-limit",
        "missing-config",
        "missing-profiles",
        "empty-profiles",
        "profile-not-json",
        "profile-without-jitter",
    ];

    /// <summary>
    /// US5 scenario 6 and FR-022: Given the committed network profiles (<c>harness/profiles/*.json</c>) and the committed
    /// selection configuration's window (0.5 s), When the window check runs, Then at the row's rate every profile's pair
    /// is the span <c>ceil((roundTripMs + 2 × jitterMs) / 1000 × rate) + 2 + (lossPercent &gt; 0 ? 1 : 0)</c> and the window
    /// <c>ceil(0.5 × rate)</c> (10, 15 and 30 steps), computed here in <see cref="decimal"/> from each file, and the span is
    /// at most the window; Poor's pair is exactly the row's (10 of 10 steps at 20 Hz, exactly the window; 14 of 15 at
    /// 30 Hz; 24 of 30 at 60 Hz); the result's pairs are every profile in ordinal order of its file name, each at 20, 30
    /// and 60 Hz; and it has no failure and is covered.
    /// </summary>
    [Theory]
    [MemberData(nameof(CommittedRates))]
    public void TheWindowCoversEveryCommittedProfile(int hz, int poorSpan, int window)
    {
        var config = CommittedSelectionConfig();
        var profilesDirectory = RepoPaths.Combine(CommittedProfiles);
        var profiles = ReadProfiles(profilesDirectory);
        Assert.Contains(profiles, profile => profile.Name == "Poor");

        var result = WindowCheck.Run(config, profilesDirectory);

        Assert.Equal(
            profiles.SelectMany(profile => TestRates.Hz.Select(rate => (Profile: profile.Name, Hz: rate))),
            result.Pairs.Select(pair => (pair.Profile, pair.Hz)));
        var expected = profiles
            .Select(profile => (
                Profile: profile.Name,
                Hz: hz,
                SpanSteps: ReconciliationSpan(profile, hz),
                WindowSteps: WindowSteps(config.Divergence.WindowSeconds, hz)))
            .ToArray();
        var atRate = result.Pairs
            .Where(pair => pair.Hz == hz)
            .Select(pair => (pair.Profile, pair.Hz, pair.SpanSteps, pair.WindowSteps))
            .ToArray();
        Assert.Equal(expected, atRate);
        Assert.All(atRate, pair => Assert.True(
            pair.SpanSteps <= pair.WindowSteps,
            string.Create(CultureInfo.InvariantCulture, $"profile {pair.Profile} at {hz} Hz: reconciliation span {pair.SpanSteps} steps, window {pair.WindowSteps} steps")));
        Assert.All(atRate, pair => Assert.Equal(window, pair.WindowSteps));
        var poor = Assert.Single(atRate, pair => pair.Profile == "Poor");
        Assert.Equal(poorSpan, poor.SpanSteps);
        Assert.Equal(window, poor.WindowSteps);
        Assert.Empty(result.Failures);
        Assert.True(result.Covered, $"the window check over the committed profiles is not covered: {string.Join("; ", result.Failures)}");
    }

    /// <summary>
    /// US5 scenario 6 ("A profile or rate that the window does not cover fails the check, naming the profile, the step
    /// rate and both spans"): Given a profiles folder holding two fixture profiles, <c>Over</c>, whose span at the row's
    /// rate is one step over the committed window, and <c>Exact</c>, whose span there is exactly the window, When the window
    /// check runs, Then it is not covered; its failures hold exactly one line for the row's rate,
    /// <c>profile Over at &lt;rate&gt; Hz: reconciliation span &lt;window + 1&gt; steps, window &lt;window&gt; steps</c>, and no
    /// line for <c>Exact</c> at that rate; Over's pair there is that span and window and Exact's is the window twice; and its
    /// failures are exactly the lines of its uncovered pairs, in pair order, each naming its profile, rate and both spans.
    /// </summary>
    [Theory]
    [MemberData(nameof(OverRows))]
    public void AProfileOneStepOverTheWindowFailsNamingProfileRateAndSpans(int hz, int lossPercent, int overRoundTripMs, int exactRoundTripMs, int window)
    {
        using var directory = TempDirectories.Create($"window-check-over-{hz}-{lossPercent}");
        var profilesDirectory = directory.Combine("profiles");
        Directory.CreateDirectory(profilesDirectory);
        File.WriteAllText(Path.Combine(profilesDirectory, "over.json"), ProfileJson(OverProfile, overRoundTripMs, FixtureJitterMs, lossPercent));
        File.WriteAllText(Path.Combine(profilesDirectory, "exact.json"), ProfileJson(ExactProfile, exactRoundTripMs, FixtureJitterMs, lossPercent));

        var result = WindowCheck.Run(CommittedSelectionConfig(), profilesDirectory);

        Assert.False(result.Covered, $"{OverProfile} at {hz} Hz is one step over the window, yet the check is covered");
        var overLine = string.Create(CultureInfo.InvariantCulture, $"profile {OverProfile} at {hz} Hz: reconciliation span {window + 1} steps, window {window} steps");
        Assert.Equal(overLine, Assert.Single(result.Failures, line => line.StartsWith(string.Create(CultureInfo.InvariantCulture, $"profile {OverProfile} at {hz} Hz: "), StringComparison.Ordinal)));
        Assert.DoesNotContain(result.Failures, line => line.StartsWith(string.Create(CultureInfo.InvariantCulture, $"profile {ExactProfile} at {hz} Hz: "), StringComparison.Ordinal));
        var over = Assert.Single(result.Pairs, pair => pair.Profile == OverProfile && pair.Hz == hz);
        Assert.Equal((window + 1, window), (over.SpanSteps, over.WindowSteps));
        var exact = Assert.Single(result.Pairs, pair => pair.Profile == ExactProfile && pair.Hz == hz);
        Assert.Equal((window, window), (exact.SpanSteps, exact.WindowSteps));
        Assert.Equal(
            result.Pairs
                .Where(pair => pair.SpanSteps > pair.WindowSteps)
                .Select(pair => string.Create(CultureInfo.InvariantCulture, $"profile {pair.Profile} at {pair.Hz} Hz: reconciliation span {pair.SpanSteps} steps, window {pair.WindowSteps} steps")),
            result.Failures);
    }

    /// <summary>
    /// contracts/vehicles-cli.md, <c>vehicles selection-config check [&lt;file&gt;] [--profiles harness/profiles]</c>
    /// ("validates the selection configuration and runs the window check | 0 valid; 1 invalid or a profile not covered;
    /// 2"): Given the row's configuration and profiles, When the command runs (in process with absolute paths; the
    /// <c>defaults</c> row in a fresh process whose working directory is the repository root, with no file and no
    /// <c>--profiles</c>), Then <c>committed</c> and <c>defaults</c> exit 0 with nothing on stdout; <c>invalid-config</c>
    /// exits 1 and stdout is exactly <c>divergence.windowSeconds: must be greater than 0 and at most 10</c>;
    /// <c>profile-not-covered</c> exits 1 and stdout is exactly <c>profile Over at 20 Hz: reconciliation span 11 steps,
    /// window 10 steps</c>; <c>window-too-short</c> (0.45 s, so 9, 14 and 27 steps) exits 1 and stdout is exactly
    /// <c>profile Poor at 20 Hz: reconciliation span 10 steps, window 9 steps</c>; <c>config-at-the-limit</c>, a valid
    /// configuration of exactly 1 MiB, exits 0 with nothing on stdout; and each file it cannot check exits 2 with nothing on
    /// stdout and a <c>vehicles selection-config check: </c> line on stderr naming the file or folder, among them
    /// <c>config-over-the-limit</c>, the same valid content one byte over 1 MiB, whose line says it holds more than
    /// 1048576 bytes (so the size bound, not validation, refused it: an invalid configuration exits 1).
    /// </summary>
    [Theory]
    [MemberData(nameof(ExitCodeCases))]
    public void SelectionConfigCheckExitCodes(string caseName)
    {
        using var directory = TempDirectories.Create($"selection-config-check-{caseName}");
        var committedConfig = RepoPaths.Combine(CommittedConfig);
        var committedProfiles = RepoPaths.Combine(CommittedProfiles);
        string[] options;
        int expectedExit;
        string expectedStdout;
        string? named = null;
        string? because = null;
        switch (caseName)
        {
            case "committed":
                options = [committedConfig, "--profiles", committedProfiles];
                (expectedExit, expectedStdout) = (0, string.Empty);
                break;
            case "defaults":
                options = [];
                (expectedExit, expectedStdout) = (0, string.Empty);
                break;
            case "invalid-config":
                options = [WriteConfig(directory, windowSeconds: 0m), "--profiles", committedProfiles];
                (expectedExit, expectedStdout) = (1, "divergence.windowSeconds: must be greater than 0 and at most 10\n");
                break;
            case "profile-not-covered":
                {
                    var profiles = ProfilesFolder(directory);
                    File.WriteAllText(Path.Combine(profiles, "over.json"), ProfileJson(OverProfile, 275, FixtureJitterMs, 1));
                    options = [committedConfig, "--profiles", profiles];
                    (expectedExit, expectedStdout) = (1, "profile Over at 20 Hz: reconciliation span 11 steps, window 10 steps\n");
                    break;
                }

            case "window-too-short":
                options = [WriteConfig(directory, windowSeconds: 0.45m), "--profiles", committedProfiles];
                (expectedExit, expectedStdout) = (1, "profile Poor at 20 Hz: reconciliation span 10 steps, window 9 steps\n");
                break;
            case "config-at-the-limit":
                options = [PaddedConfig(directory, SelectionConfigValidator.MaxFileLength), "--profiles", committedProfiles];
                (expectedExit, expectedStdout) = (0, string.Empty);
                break;
            case "config-over-the-limit":
                named = PaddedConfig(directory, SelectionConfigValidator.MaxFileLength + 1);
                because = string.Create(CultureInfo.InvariantCulture, $"the file holds more than {SelectionConfigValidator.MaxFileLength} bytes");
                options = [named, "--profiles", committedProfiles];
                (expectedExit, expectedStdout) = (2, string.Empty);
                break;
            case "missing-config":
                named = directory.Combine("absent-selection.json");
                options = [named, "--profiles", committedProfiles];
                (expectedExit, expectedStdout) = (2, string.Empty);
                break;
            case "missing-profiles":
                named = directory.Combine("absent-profiles");
                options = [committedConfig, "--profiles", named];
                (expectedExit, expectedStdout) = (2, string.Empty);
                break;
            case "empty-profiles":
                named = ProfilesFolder(directory);
                options = [committedConfig, "--profiles", named];
                (expectedExit, expectedStdout) = (2, string.Empty);
                break;
            case "profile-not-json":
                {
                    var profiles = CopyOfCommittedProfiles(directory);
                    named = Path.Combine(profiles, "broken.json");
                    File.WriteAllText(named, "{");
                    options = [committedConfig, "--profiles", profiles];
                    (expectedExit, expectedStdout) = (2, string.Empty);
                    break;
                }

            case "profile-without-jitter":
                {
                    var profiles = CopyOfCommittedProfiles(directory);
                    named = Path.Combine(profiles, "no-jitter.json");
                    var profile = JsonNode.Parse(ProfileJson("No jitter", 80, 10, 0))!.AsObject();
                    Assert.True(profile.Remove("jitterMs"), "the fixture profile has no jitterMs to remove");
                    File.WriteAllText(named, profile.ToJsonString());
                    options = [committedConfig, "--profiles", profiles];
                    (expectedExit, expectedStdout) = (2, string.Empty);
                    break;
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown row.");
        }

        string[] args = ["vehicles", "selection-config", "check", .. options];
        var (exit, stdout, stderr) = caseName == "defaults"
            ? SimcoreCli.RunInFreshProcess(args)
            : SimcoreCli.Run(args);

        var label = $"{caseName}: simcore {string.Join(' ', args)} (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == expectedExit, $"{label}: exit {exit}, not {expectedExit}");
        Assert.Equal(expectedStdout, stdout);
        Assert.DoesNotContain("Unhandled exception", stderr, StringComparison.Ordinal);
        if (named is not null)
        {
            Assert.True(
                Lines(stderr).Any(line => line.StartsWith(CheckPrefix, StringComparison.Ordinal) && line.Contains(named, StringComparison.Ordinal)
                    && (because is null || line.Contains(because, StringComparison.Ordinal))),
                $"{label}: stderr has no \"{CheckPrefix}\" line naming {named}{(because is null ? string.Empty : " and saying " + because)}");
        }
    }

    /// <summary>
    /// Writes the committed selection configuration's bytes, read-only, followed by trailing spaces to exactly
    /// <paramref name="length"/> bytes, so the content stays valid and in range, and returns its path.
    /// </summary>
    private static string PaddedConfig(TempDirectory directory, int length)
    {
        var committed = RepoPaths.ReadAllBytes(CommittedConfig);
        Assert.True(committed.Length < length, $"the committed configuration holds {committed.Length} bytes, not fewer than {length}");
        var padded = new byte[length];
        committed.CopyTo(padded, 0);
        padded.AsSpan(committed.Length).Fill((byte)' ');
        var path = directory.Combine("padded-selection.json");
        File.WriteAllBytes(path, padded);
        Assert.Equal(length, new FileInfo(path).Length);
        return path;
    }

    /// <summary>The committed selection configuration, which must validate.</summary>
    private static SelectionConfig CommittedSelectionConfig()
    {
        var load = SelectionConfigValidator.Load(RepoPaths.Combine(CommittedConfig));
        Assert.Empty(load.Errors);
        return Assert.IsType<SelectionConfig>(load.Config);
    }

    /// <summary>
    /// Every <c>*.json</c> directly in <paramref name="directory"/>, in ordinal order of its file name, with the four
    /// members the check reads, each number read as a <see cref="decimal"/>; each file opened read-only.
    /// </summary>
    private static (string Name, decimal RoundTripMs, decimal JitterMs, decimal LossPercent)[] ReadProfiles(string directory)
    {
        var files = Directory.GetFiles(directory, "*.json", SearchOption.TopDirectoryOnly);
        Array.Sort(files, (a, b) => string.CompareOrdinal(Path.GetFileName(a), Path.GetFileName(b)));
        Assert.NotEmpty(files);
        return
        [
            .. files.Select(file =>
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var profile = JsonDocument.Parse(stream);
                var root = profile.RootElement;
                return (
                    root.GetProperty("name").GetString()!,
                    root.GetProperty("roundTripMs").GetDecimal(),
                    root.GetProperty("jitterMs").GetDecimal(),
                    root.GetProperty("lossPercent").GetDecimal());
            }),
        ];
    }

    /// <summary>The reconciliation span of US5 scenario 6 and FR-022, in exact <see cref="decimal"/> arithmetic.</summary>
    private static int ReconciliationSpan((string Name, decimal RoundTripMs, decimal JitterMs, decimal LossPercent) profile, int hz) =>
        (int)decimal.Ceiling((profile.RoundTripMs + (2m * profile.JitterMs)) / 1000m * hz) + 2 + (profile.LossPercent > 0m ? 1 : 0);

    /// <summary>The window's steps at <paramref name="hz"/>: <c>ceil(windowSeconds × rate)</c>.</summary>
    private static int WindowSteps(decimal windowSeconds, int hz) => (int)decimal.Ceiling(windowSeconds * hz);

    /// <summary>A network profile of 014's shape (contracts/network-profile.md) with the given targets and no calibration.</summary>
    private static string ProfileJson(string name, int roundTripMs, int jitterMs, int lossPercent) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $$"""
            {
              "name": "{{name}}",
              "version": 1,
              "roundTripMs": {{roundTripMs}},
              "jitterMs": {{jitterMs}},
              "lossPercent": {{lossPercent}},
              "allowReordering": false,
              "tolerances": { "relativeFraction": 0.1, "absoluteMs": null, "lossPoints": 0.25 },
              "calibrated": null
            }

            """);

    /// <summary>
    /// Writes a copy of the committed selection configuration with <c>divergence.windowSeconds</c> set to
    /// <paramref name="windowSeconds"/> and returns its path.
    /// </summary>
    private static string WriteConfig(TempDirectory directory, decimal windowSeconds)
    {
        var config = JsonNode.Parse(RepoPaths.ReadAllText(CommittedConfig))!.AsObject();
        config["divergence"]!["windowSeconds"] = windowSeconds;
        var path = directory.Combine("selection.json");
        File.WriteAllText(path, config.ToJsonString());
        return path;
    }

    /// <summary>A new, empty <c>profiles</c> folder in <paramref name="directory"/>.</summary>
    private static string ProfilesFolder(TempDirectory directory)
    {
        var profiles = directory.Combine("profiles");
        Directory.CreateDirectory(profiles);
        return profiles;
    }

    /// <summary>A <c>profiles</c> folder in <paramref name="directory"/> holding a copy of every committed profile, each read-only.</summary>
    private static string CopyOfCommittedProfiles(TempDirectory directory)
    {
        var profiles = ProfilesFolder(directory);
        foreach (var file in Directory.GetFiles(RepoPaths.Combine(CommittedProfiles), "*.json", SearchOption.TopDirectoryOnly))
        {
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var output = new FileStream(Path.Combine(profiles, Path.GetFileName(file)), FileMode.CreateNew, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
        }

        return profiles;
    }

    private static string[] Lines(string text) => text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
}
