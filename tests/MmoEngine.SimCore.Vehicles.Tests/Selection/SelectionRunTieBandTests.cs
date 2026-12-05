using System.Globalization;
using System.Text;
using System.Text.Json;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Config;
using MmoEngine.SimCore.Vehicles.Selection.Orchestration;
using MmoEngine.SimCore.Vehicles.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Selection;

/// <summary>
/// The report's <c>tieBand</c> as the selection run writes it (FR-026: "The factor is 1 plus the selection
/// configuration's tie band"; specs/016-vehicle-physics-selection/contracts/selection-report.md: the run copies
/// <c>decision.tieBand</c> of <c>simcore/vehicles/selection.json</c> into the report; contracts/decision-record.md: "band =
/// the report's <c>tieBand</c> [...] so <c>decide</c> reads the band from the report and never from the repository";
/// tasks.md T095, T096). <c>DecisionRuleTests.TheBandIsTheReportsTieBand</c> shows <c>decide</c> applies the report's band;
/// this class shows the band the run puts there is the repository's configured one, so the two halves meet.
/// </summary>
/// <remarks>
/// The run is given no candidate and no phase, so it only reads its inputs (the fingerprint, the tie band, the engines'
/// pin files) and assembles the report; nothing is launched. A row with another band runs in a repository copy
/// (<see cref="RepositoryCopies"/>) whose <c>selection.json</c> holds it; the committed files are only read.
/// </remarks>
public sealed class SelectionRunTieBandTests
{
    private const string SelectionConfig = "simcore/vehicles/selection.json";

    private const string CommittedTieBand = "\"tieBand\": 0.1";

    /// <summary>Rows <c>(given, the band selection.json holds, or null for the repository itself)</c>.</summary>
    public static TheoryData<string, string?> Bands => new()
    {
        { "the repository's selection.json (0.1)", null },
        { "a copy whose selection.json holds 0.125", "0.125" },
        { "a copy whose selection.json holds 0.05", "0.05" },
    };

    /// <summary>
    /// Given the row's repository, the committed one or a copy whose <c>simcore/vehicles/selection.json</c> holds the row's
    /// <c>decision.tieBand</c> (which validates), When the selection run runs there with no candidate and no phase, Then it
    /// exits 0 and its report's <c>TieBand</c> is exactly that configuration's <c>decision.tieBand</c>, read through
    /// <see cref="SelectionConfigValidator.Load"/>, and the row's literal (0.1 for the committed file); and the report's
    /// JSON, the text the run writes to <c>--out</c> and <c>decide</c> reads, holds <c>tieBand</c> with that literal's text.
    /// </summary>
    [Theory]
    [MemberData(nameof(Bands))]
    public void TheReportsTieBandIsTheSelectionConfigurations(string given, string? band)
    {
        using var copy = band is null ? null : RepositoryCopies.Create("selection-tie-band");
        var root = copy?.Path ?? RepoPaths.Root;
        var expected = band ?? "0.1";
        var config = Path.Combine(root, Path.Combine(RepositoryCopies.Split(SelectionConfig)));
        if (copy is not null)
        {
            var text = File.ReadAllText(config, Encoding.UTF8);
            Assert.True(
                text.Split(CommittedTieBand).Length == 2,
                $"{SelectionConfig} should hold {CommittedTieBand} once, so that the row's copy changes only the band");
            File.WriteAllText(config, text.Replace(CommittedTieBand, $"\"tieBand\": {band}", StringComparison.Ordinal), new UTF8Encoding(false));
        }

        var value = decimal.Parse(expected, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        var load = SelectionConfigValidator.Load(config);
        Assert.True(load.Errors.Count == 0, $"{given}: {SelectionConfig} should validate; {string.Join("; ", load.Errors.Select(e => $"{e.Path}: {e.Message}"))}");
        Assert.Equal(value, load.Config!.Decision!.TieBand);

        using var work = TempDirectories.Create("selection-tie-band-work");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var options = new SelectionRunOptions
        {
            RepositoryRoot = root,
            WorkDirectory = work.Combine("work"),
            RunnerClass = "vehicles-tests",
            Candidates = [],
            Phases = SelectionPhases.None,
        };

        var result = SelectionRun.Run(options, new ChildProcessLauncher(), stdout, stderr);

        Assert.True(result.ExitCode == 0, $"{given}: the run exited {result.ExitCode}, not 0\nstdout:\n{stdout}\nstderr:\n{stderr}");
        var report = Assert.IsType<MmoEngine.SimCore.Vehicles.Selection.Report.SelectionReport>(result.Report);
        Assert.Equal(value, report.TieBand);
        using var json = JsonDocument.Parse(report.ToJson());
        var tieBand = json.RootElement.GetProperty("tieBand");
        Assert.Equal(JsonValueKind.Number, tieBand.ValueKind);
        Assert.Equal(expected, tieBand.GetRawText());
    }
}
