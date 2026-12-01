using System.Text.Json;
using MmoEngine.SimCore.Vehicles.Fixture;
using MmoEngine.SimCore.Vehicles.Selection.License;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Vehicles.Selection.Orchestration;

/// <summary>
/// A build-outcome status input's <c>build-mutation.json</c>, for the two NotBuilt rows that no failed or timed-out outcome
/// file can give (contracts/selection-report.md#how-the-report-is-produced): <c>unpublished</c> withholds the fixture
/// host's <c>outcome.json</c> of each of its <see cref="Modes"/> from the input's build-outcome phase, so each is
/// <c>ModeNotProduced</c> as a mode with no publish is (the <c>mode-not-produced</c> input), and <c>runner-not-run</c>
/// withholds <see cref="Build"/>'s runner from the input's agreement phase, so that build is <c>NotRun</c> and its mode
/// <c>BuildNotRun</c> (the <c>build-not-run</c> input).
/// </summary>
public sealed record BuildMutation(string Mutation, IReadOnlyList<string> Modes, string? Build)
{
    /// <summary>The input file's name.</summary>
    public const string FileName = "build-mutation.json";

    /// <summary>The <c>unpublished</c> mutation.</summary>
    public const string Unpublished = "unpublished";

    /// <summary>The <c>runner-not-run</c> mutation.</summary>
    public const string RunnerNotRun = "runner-not-run";

    /// <summary>Reads a <c>build-mutation.json</c>.</summary>
    /// <exception cref="InvalidDataException">The text is not a build mutation: a member is missing or of the wrong type, a mode or build is unknown, or the mutation is unknown.</exception>
    public static BuildMutation Parse(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = document.RootElement;
            var mutation = root.GetProperty("mutation").GetString();
            switch (mutation)
            {
                case Unpublished:
                    var modes = root.GetProperty("modes").EnumerateArray().Select(mode => mode.GetString()!).ToArray();
                    if (modes.Length == 0 || modes.Any(mode => !StatusTable.Modes.Contains(mode, StringComparer.Ordinal)))
                    {
                        throw new InvalidDataException($"{FileName}: modes must name one or more of {string.Join(", ", StatusTable.Modes)}");
                    }

                    return new BuildMutation(mutation, modes, null);
                case RunnerNotRun:
                    var build = root.GetProperty("build").GetString();
                    if (!StatusTable.Modes.Any(mode => StatusTable.RequiredBuilds(mode).Contains(build!, StringComparer.Ordinal)))
                    {
                        throw new InvalidDataException($"{FileName}: build {build} is not a required build of any mode");
                    }

                    return new BuildMutation(mutation, [], build);
                default:
                    throw new InvalidDataException($"{FileName}: mutation \"{mutation}\" is not {Unpublished} or {RunnerNotRun}");
            }
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidDataException($"{FileName}: {ex.Message}", ex);
        }
    }
}

/// <summary>
/// One status input of <c>--status-inputs</c> (contracts/selection-report.md#how-the-report-is-produced): its name (the
/// fault table's code, or <c>none</c>, or <c>takes-lock</c>), its folder, whether the run skips it, the fixture's
/// <c>--fault</c> for a model fault, and its declared stream or build mutation. The files an input holds replace the
/// run's: <c>engines/</c> and <c>publish/</c> overlay <c>--engines</c> and <c>--publish</c> file by file (a failed or
/// timed-out outcome file), and <c>license/&lt;target&gt;.inventory.json</c> replaces the target's scanned inventory.
/// </summary>
public sealed record StatusInput(string Name, string Folder, bool Skipped, string? Fault, StreamMutation? StreamMutation, BuildMutation? BuildMutation)
{
    /// <summary>The input with no fault, FR-037's last row, "None of the above" (Qualified).</summary>
    public const string NoneInput = "none";

    /// <summary>The <c>TakesLock</c> row's input, which the run skips: no analyzed fixture can take a lock (data-model.md).</summary>
    public const string TakesLockInput = "takes-lock";
}

/// <summary>Reads the status inputs of a <c>--status-inputs</c> folder.</summary>
public static class StatusInputs
{
    /// <summary>The fault table, under the repository.</summary>
    public const string FaultTablePath = "simcore/vehicles/fixtures/fault-table.json";

    /// <summary>The fault table's <c>targets</c> of the fit-check rows, whose inputs the run skips (Rapier's own phase 1).</summary>
    private const string FitCheckTargets = "FitCheckFailed";

    /// <summary>
    /// Every input folder of <paramref name="folder"/>, in ordinal name order. An input named by a model fault of the fault
    /// table runs the fixture with that <c>--fault</c>; one named by an input code, or <c>none</c>, runs the plain fixture
    /// with its files; the fit-check inputs and <c>takes-lock</c> are skipped. A stream mutation is applied once to the
    /// fixture's committed base stream here, so one that changes nothing refuses the run before anything runs.
    /// </summary>
    /// <exception cref="InvalidDataException">The fault table cannot be read, an input is not named by a code of it, <c>none</c> or <c>takes-lock</c>, or its mutation file is refused or changes nothing.</exception>
    public static StatusInput[] Load(string folder, string repositoryRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        ArgumentException.ThrowIfNullOrEmpty(repositoryRoot);
        var table = FaultTable(repositoryRoot);
        var inputs = new List<StatusInput>();
        foreach (var directory in Directory.GetDirectories(folder).Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(directory);
            bool skipped;
            string? fault = null;
            if (name == StatusInput.NoneInput)
            {
                skipped = false;
            }
            else if (name == StatusInput.TakesLockInput)
            {
                skipped = true;
            }
            else if (table.TryGetValue(name, out var row))
            {
                skipped = row.Targets == FitCheckTargets;
                fault = row.Kind == "model" && FaultCodes.TryParse(name, out _) ? name : null;
            }
            else
            {
                throw new InvalidDataException($"--status-inputs: {name} is not a code of {FaultTablePath}, {StatusInput.NoneInput} or {StatusInput.TakesLockInput}");
            }

            StreamMutation? streamMutation = null;
            var streamFile = Path.Combine(directory, StreamMutation.FileName);
            if (File.Exists(streamFile))
            {
                streamMutation = Checked(name, StreamMutation.Parse(File.ReadAllText(streamFile)), repositoryRoot);
            }

            var buildFile = Path.Combine(directory, BuildMutation.FileName);
            var buildMutation = File.Exists(buildFile) ? BuildMutation.Parse(File.ReadAllText(buildFile)) : null;
            inputs.Add(new StatusInput(name, directory, skipped, fault, streamMutation, buildMutation));
        }

        return [.. inputs];
    }

    /// <summary>The fixture's committed stream a mutation starts from, under the repository.</summary>
    public static string BaseStreamPath(string repositoryRoot, string stream) =>
        Path.Combine(repositoryRoot, "simcore", "vehicles", "streams", EngineCatalog.Fixture, stream + ".mmrs");

    /// <summary>The mutation, once it has been applied to its base stream to show that it applies and changes something.</summary>
    private static StreamMutation Checked(string input, StreamMutation mutation, string repositoryRoot)
    {
        var path = BaseStreamPath(repositoryRoot, mutation.Base);
        if (!File.Exists(path))
        {
            throw new InvalidDataException($"--status-inputs: {input}: the fixture has no committed stream {mutation.Base}");
        }

        try
        {
            _ = mutation.Apply(File.ReadAllBytes(path));
        }
        catch (Exception ex) when (ex is InvalidDataException or Formats.CoreFormatException)
        {
            throw new InvalidDataException($"--status-inputs: {input}: {ex.Message}", ex);
        }

        return mutation;
    }

    /// <summary>The fault table's rows by code: each row's <c>kind</c> and <c>targets</c>.</summary>
    private static Dictionary<string, (string Kind, string Targets)> FaultTable(string repositoryRoot)
    {
        var path = Path.Combine(repositoryRoot, Path.Combine(FaultTablePath.Split('/')));
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            return document.RootElement.GetProperty("faults").EnumerateArray().ToDictionary(
                row => row.GetProperty("code").GetString()!,
                row => (row.GetProperty("kind").GetString()!, row.GetProperty("targets").GetString()!),
                StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            throw new InvalidDataException($"{FaultTablePath} cannot be read: {ex.Message}", ex);
        }
    }
}

/// <summary>The license phase's inputs: the boundary and the overrides under the repository, and NuGet's packages folder.</summary>
public sealed record LicenseInputs(Boundary Boundary, LicenseOverrides Overrides, string Packages)
{
    /// <summary>The boundary, under the repository.</summary>
    public const string BoundaryPath = "simcore/vehicles/license/boundary.json";

    /// <summary>The overrides, under the repository.</summary>
    public const string OverridesPath = "simcore/vehicles/license/overrides.json";

    /// <summary>Reads the boundary and the overrides under <paramref name="repositoryRoot"/>.</summary>
    /// <exception cref="InvalidDataException">Either cannot be read or is refused.</exception>
    public static LicenseInputs Load(string repositoryRoot)
    {
        try
        {
            return new LicenseInputs(
                Boundary.Parse(File.ReadAllText(Path.Combine(repositoryRoot, Path.Combine(BoundaryPath.Split('/'))))),
                LicenseOverrides.Parse(File.ReadAllText(Path.Combine(repositoryRoot, Path.Combine(OverridesPath.Split('/'))))),
                BuildScan.DefaultPackages());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidDataException($"the license boundary or overrides cannot be read: {ex.Message}", ex);
        }
    }
}
