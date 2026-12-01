using MmoEngine.SimCore.Vehicles.Selection.Report;

namespace MmoEngine.SimCore.Vehicles.Tests.Selection;

/// <summary>
/// The cleaning the selection run gives every string it copies into its report from an outcome file, a child process or
/// an exception (specs/016-vehicle-physics-selection/contracts/selection-report.md#build-outcome-files and What
/// <c>validate-report</c> checks: "no absolute path and no clock time in any string"; tasks.md T095's review fix):
/// <c>ReportText.Scrub(text, roots)</c> writes each named folder by its name, longest first and only where the folder's
/// path stands whole, masks every other absolute path as <c>&lt;path&gt;</c> and every clock time as <c>&lt;time&gt;</c>,
/// and leaves a string with none of them unchanged. Its output passes the validator's own two tests,
/// <c>ReportText.AbsolutePath()</c> and <c>ReportText.ClockTime()</c>, which <c>SelectionReportValidator</c> applies to every
/// string of a report.
/// </summary>
public sealed class ReportTextTests
{
    /// <summary>
    /// The run's named folders as a run on a CI runner has them: <c>--work</c>, <c>--engines</c>, <c>--publish</c>,
    /// <c>--status-inputs</c> (inside the repository), NuGet's packages folder and the repository, the repository listed
    /// last so that the longest-first rule, not the order given, decides the nested status inputs.
    /// </summary>
    private static readonly (string Path, string Name)[] Roots =
    [
        ("/home/runner/work/_temp/selection", "<work>"),
        ("/home/runner/work/_temp/engines", "<engines>"),
        ("/home/runner/work/_temp/vehicle-publish", "<publish>"),
        ("/home/runner/work/mmo-engine/mmo-engine", "<repository>"),
        ("/home/runner/work/mmo-engine/mmo-engine/simcore/vehicles/fixtures/statuses", "<status-inputs>"),
        ("/home/runner/.nuget/packages", "<nuget>"),
    ];

    /// <summary>One row per kind of string: its text and what the report holds.</summary>
    public static TheoryData<string, string, string> Rows => new()
    {
        { "unchanged", "dotnet publish interp-prebuilt output line 117 of 120", "dotnet publish interp-prebuilt output line 117 of 120" },
        { "relative-paths-unchanged", "--publish holds no Fixture/aot/outcome.json, so the mode was not published", "--publish holds no Fixture/aot/outcome.json, so the mode was not published" },
        { "named-root", "--engines /home/runner/work/_temp/engines/jolt/outcomes.json cannot be read", "--engines <engines>/jolt/outcomes.json cannot be read" },
        { "quoted-named-root", "Could not find file '/home/runner/work/_temp/vehicle-publish/Jolt/aot/outcome.json'.", "Could not find file '<publish>/Jolt/aot/outcome.json'." },
        { "repository", "/home/runner/work/mmo-engine/mmo-engine/src/Host/Program.cs(3,1): error CS1002: ; expected", "<repository>/src/Host/Program.cs(3,1): error CS1002: ; expected" },
        { "nested-roots-longest-first", "/home/runner/work/mmo-engine/mmo-engine/simcore/vehicles/fixtures/statuses/build-failed/publish under /home/runner/work/mmo-engine/mmo-engine", "<status-inputs>/build-failed/publish under <repository>" },
        { "root-prefix-of-another-name", "/home/runner/work/_temp/engines-old/jolt/outcomes.json", "<path>" },
        { "other-absolute-path", "/build/agent-7/src/MmoEngine.SimCore.Vehicles.Fixture.Host/Program.cs(3,1): error CS1002: ; expected", "<path>(3,1): error CS1002: ; expected" },
        { "path-after-equals", "  OutputPath=/opt/hostedtoolcache/dotnet/sdk/10.0.100/Sdks", "  OutputPath=<path>" },
        { "path-inside-brackets", "[/usr/share/dotnet/sdk/10.0.100/Microsoft.Common.targets]", "[<path>]" },
        { "path-resumed-after-a-bracket", "at /a/b(/c/d.cs)", "at <path>(<path>)" },
        { "windows-path", @"error MSB3073: C:\runner\work\select.log exited with code 1", "error MSB3073: <path> exited with code 1" },
        { "time-elapsed", "Time Elapsed 00:00:41.23", "Time Elapsed <time>" },
        { "iso-timestamp", "the run stopped at 2026-12-01T03:33:07.125Z on the runner", "the run stopped at <time> on the runner" },
        { "time-of-day", "[03:33:07 INF] Build started", "[<time> INF] Build started" },
        { "not-a-time", "version 1.2.3 and ratio 10:3", "version 1.2.3 and ratio 10:3" },
    };

    /// <summary>
    /// contracts/selection-report.md#build-outcome-files: Given the row's string and the run's named folders, When it is
    /// scrubbed, Then it reads as the row's report text, and neither of the validator's tests matches it: no absolute path
    /// and no clock time is left.
    /// </summary>
    [Theory]
    [MemberData(nameof(Rows))]
    public void EachStringReadsAsTheReportHoldsIt(string row, string text, string expected)
    {
        var scrubbed = ReportText.Scrub(text, Roots);

        Assert.True(string.Equals(expected, scrubbed, StringComparison.Ordinal), $"{row}: \"{text}\" was written \"{scrubbed}\", not \"{expected}\"");
        Assert.False(ReportText.AbsolutePath().IsMatch(scrubbed), $"{row}: \"{scrubbed}\" still holds an absolute path");
        Assert.False(ReportText.ClockTime().IsMatch(scrubbed), $"{row}: \"{scrubbed}\" still holds a clock time");
    }
}
