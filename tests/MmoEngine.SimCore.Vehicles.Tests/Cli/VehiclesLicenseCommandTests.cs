using System.Text.Json;
using MmoEngine.SimCore.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Cli;

/// <summary>
/// <c>simcore vehicles license scan</c> and <c>simcore vehicles license classify</c> (FR-031;
/// specs/016-vehicle-physics-selection/contracts/vehicles-cli.md#vehicles-commands: <c>vehicles license scan --engine
/// &lt;engine&gt; --target server|browser --inputs &lt;dir&gt; --out &lt;inventory&gt;</c> "runs the collectors on a build's
/// outputs", exit 0 or 2; <c>vehicles license classify --inventory &lt;file&gt; [--boundary
/// simcore/vehicles/license/boundary.json]</c> "classifies an inventory; prints the license result", exit 0 Pass, 1
/// Blocked, 2; contracts/license-scan.md#output; tasks.md T086a).
/// </summary>
/// <remarks>
/// <para>
/// Every row runs <c>simcore</c> in process with the repository root as the repository it reads
/// (<see cref="SimcoreCli.RunInProcess(string[])"/>, tasks.md T134), so the default <c>--boundary</c> and the overrides
/// resolve there; every path a row passes is absolute, the committed files are only read, and every file a row writes
/// goes in its own temporary directory. The classified inventories are tasks.md T093's committed fixtures,
/// <c>all-allowed</c>, <c>gpl-transitive</c> and <c>os-toolchain-boundary</c> (the cases of <c>ClassifierGoldenTests</c>),
/// read here a second time as plain JSON so that the names a row expects come from the input, not from the command.
/// </para>
/// <para>
/// The scan's <c>--inputs</c> is a build's outputs (tasks.md T093 settles the layout with these rows): for the server
/// target the one <c>*.deps.json</c> directly in it, for the browser target its <c>project.assets.json</c> and the boot
/// manifest <c>wwwroot/_framework/dotnet.js</c>; package <c>.nuspec</c> files come from NuGet's global packages folder,
/// <c>NUGET_PACKAGES</c> when it is set, as NuGet itself reads it, and the overrides from
/// <c>simcore/vehicles/license/overrides.json</c>. The scan rows give the command the committed tree's <c>packages/</c>
/// (<c>NuGetCollectorTests</c>) as that folder, where the executable reads <c>NUGET_PACKAGES</c>
/// (<see cref="SimcoreCli.RunInProcessWithNuGetPackages"/>), so they read no package of the machine they run on. Its server inventory's
/// <c>nuget</c> components are therefore the tree's four packages; the scan may add the server target's
/// <c>runtime-pack</c> components, which are boundary components, and nothing else. Two of the four packages declare no
/// expression (a file license and a bare URL), so <c>classify</c> reads the written inventory as Blocked and exits 1.
/// A build's outputs need not lie in the repository (the selection job publishes under <c>$RUNNER_TEMP</c>): a
/// runtime-pack component's origin is written from <c>&lt;inputs&gt;</c>, the scanned folder, so the
/// <c>-outside-repository</c> rows scan a copy of the tree in a temporary folder and must write the very inventory the
/// in-repository scan writes.
/// </para>
/// </remarks>
public sealed class VehiclesLicenseCommandTests
{
    private const string ClassifyPrefix = "vehicles license classify: ";

    private const string ScanPrefix = "vehicles license scan: ";

    /// <summary>
    /// The start of the parse error <c>simcore</c> logs for a command, option or value it does not know (015's CLI,
    /// System.CommandLine's text). It also exits 2, so a refusal row asserts its stderr does not hold it: the refusal must
    /// be the command's own, of an option it declares.
    /// </summary>
    private const string UnknownArgument = "Unrecognized command or argument";

    /// <summary>The committed fixture inventories' folder, relative to the repository root.</summary>
    private const string Fixtures = "simcore/vehicles/fixtures/license";

    /// <summary>The committed NuGet tree of <c>NuGetCollectorTests</c>, relative to the repository root.</summary>
    private const string NuGetTreeRelative = Fixtures + "/nuget";

    /// <summary>The committed NuGet tree's absolute path.</summary>
    private static readonly string NuGetTree = RepoPaths.Combine([.. NuGetTreeRelative.Split('/')]);

    /// <summary>The tree's packages, by name and version, that a server scan of it lists as <c>nuget</c> components.</summary>
    private static readonly string[] TreeServerPackages = ["Fixture.Alpha 1.0.0", "Fixture.Beta 2.1.0", "Fixture.FileLicense 1.0.0", "Fixture.UrlLicense 3.0.0"];

    /// <summary>The tree's packages, by name and version, that a browser scan of it lists as <c>nuget</c> components.</summary>
    private static readonly string[] TreeBrowserPackages = ["Fixture.Alpha 1.0.0", "Fixture.FileLicense 1.0.0"];

    /// <summary>One row per case of tasks.md T086a, by name.</summary>
    public static TheoryData<string> Rows =>
    [
        "classify-all-allowed",
        "classify-gpl-transitive",
        "classify-os-toolchain-boundary",
        "classify-missing-inventory",
        "classify-not-an-inventory",
        "classify-missing-boundary",
        "scan-server",
        "scan-browser",
        "scan-server-outside-repository",
        "scan-browser-outside-repository",
        "scan-unknown-target",
        "scan-missing-inputs",
        "scan-empty-out",
    ];

    /// <summary>
    /// FR-031 and contracts/vehicles-cli.md's exit codes, row by row. <c>classify-all-allowed</c>: Given
    /// <c>all-allowed.inventory.json</c>, When <c>vehicles license classify --inventory</c> runs with the default boundary,
    /// Then it exits 0 and prints <c>Pass</c>, not <c>Blocked</c>. <c>classify-gpl-transitive</c> (US2 scenario 10's input):
    /// it exits 1 and prints <c>Blocked</c>, the name of the inventory's one <c>GPL-3.0-only</c> component and
    /// <c>GPL-3.0-only</c>. <c>classify-os-toolchain-boundary</c>: it exits 0, prints <c>Pass</c> and lists every
    /// <c>os-toolchain</c> component of the inventory. <c>classify-missing-inventory</c>, <c>classify-not-an-inventory</c>
    /// (a JSON object that is not an inventory) and <c>classify-missing-boundary</c> (an existing inventory with a
    /// <c>--boundary</c> that does not exist): each exits 2 with a <c>vehicles license classify: </c> line on stderr and
    /// prints nothing on stdout. <c>scan-server</c>: Given the committed NuGet tree, When <c>vehicles license scan --engine
    /// fixture --target server --inputs simcore/vehicles/fixtures/license/nuget --out &lt;tmp&gt;/server.inventory.json</c>
    /// runs, Then it exits 0 and writes an inventory (<c>formatVersion</c> 1, <c>candidate</c> <c>fixture</c>,
    /// <c>target</c> <c>server</c>, no absolute path) whose <c>nuget</c> components are exactly the tree's four packages
    /// and whose other components are <c>runtime-pack</c> ones; and <c>classify</c> reads it, exiting 1 with
    /// <c>Blocked</c> naming <c>Fixture.FileLicense</c> and <c>Fixture.UrlLicense</c>, which declare no expression.
    /// <c>scan-browser</c>: the same with <c>--target browser</c>, an inventory of <c>target</c> <c>browser</c> whose
    /// <c>nuget</c> components are exactly <c>Fixture.Alpha</c> 1.0.0 and <c>Fixture.FileLicense</c> 1.0.0 and whose one
    /// other component is the runtime pack <c>Microsoft.NETCore.App.Runtime.Mono.browser-wasm</c> with origin
    /// <c>&lt;inputs&gt;/project.assets.json</c>. <c>scan-server-outside-repository</c> and
    /// <c>scan-browser-outside-repository</c>: Given a copy of the committed tree in a temporary folder outside the
    /// repository, When the scan runs with that copy as <c>--inputs</c>, Then it exits 0 and writes exactly the inventory
    /// the scan of the committed tree writes, byte for byte, its runtime-pack origin <c>&lt;inputs&gt;/simcore.runtimeconfig.json</c>
    /// or <c>&lt;inputs&gt;/project.assets.json</c>, and no string holds the copy's path.
    /// <c>scan-unknown-target</c> (<c>--target wasm</c>), <c>scan-missing-inputs</c> (an <c>--inputs</c> that does not
    /// exist) and <c>scan-empty-out</c> (<c>--out ""</c>): each exits 2 with the command's own refusal on stderr (a
    /// <c>vehicles license scan: </c> line, or for the empty <c>--out</c> 015's empty-path usage error naming
    /// <c>--out</c>) and no unknown-argument parse error, prints nothing on stdout and writes nothing.
    /// </summary>
    [Theory]
    [MemberData(nameof(Rows))]
    public void ScanAndClassifyExitCodes(string row)
    {
        using var work = TempDirectories.Create("license-command");
        switch (row)
        {
            case "classify-all-allowed":
                {
                    var (exit, stdout, stderr) = Classify("--inventory", Inventory("all-allowed"));
                    Assert.True(exit == 0, Log(row, exit, stdout, stderr));
                    Assert.Contains("Pass", stdout, StringComparison.Ordinal);
                    Assert.DoesNotContain("Blocked", stdout, StringComparison.Ordinal);
                    break;
                }

            case "classify-gpl-transitive":
                {
                    var gpl = Assert.Single(ReadComponents(Inventory("gpl-transitive")), c => c.Expression == "GPL-3.0-only");
                    var (exit, stdout, stderr) = Classify("--inventory", Inventory("gpl-transitive"));
                    Assert.True(exit == 1, Log(row, exit, stdout, stderr));
                    Assert.Contains("Blocked", stdout, StringComparison.Ordinal);
                    Assert.Contains(gpl.Name, stdout, StringComparison.Ordinal);
                    Assert.Contains("GPL-3.0-only", stdout, StringComparison.Ordinal);
                    break;
                }

            case "classify-os-toolchain-boundary":
                {
                    var toolchain = ReadComponents(Inventory("os-toolchain-boundary")).Where(c => c.Ecosystem == "os-toolchain").ToArray();
                    Assert.NotEmpty(toolchain);
                    var (exit, stdout, stderr) = Classify("--inventory", Inventory("os-toolchain-boundary"));
                    Assert.True(exit == 0, Log(row, exit, stdout, stderr));
                    Assert.Contains("Pass", stdout, StringComparison.Ordinal);
                    Assert.DoesNotContain("Blocked", stdout, StringComparison.Ordinal);
                    Assert.All(toolchain, c => Assert.Contains(c.Name, stdout, StringComparison.Ordinal));
                    break;
                }

            case "classify-missing-inventory":
                AssertClassifyRefused(row, Classify("--inventory", work.Combine("no-such.inventory.json")));
                break;

            case "classify-not-an-inventory":
                {
                    var notAnInventory = work.Combine("not-an-inventory.json");
                    File.WriteAllText(notAnInventory, "{\n  \"formatVersion\": 1,\n  \"faults\": []\n}\n");
                    AssertClassifyRefused(row, Classify("--inventory", notAnInventory));
                    break;
                }

            case "classify-missing-boundary":
                AssertClassifyRefused(row, Classify("--inventory", Inventory("all-allowed"), "--boundary", work.Combine("no-such-boundary.json")));
                break;

            case "scan-server":
                {
                    var output = work.Combine("server.inventory.json");
                    var (exit, stdout, stderr) = Scan("--engine", "fixture", "--target", "server", "--inputs", NuGetTree, "--out", output);
                    Assert.True(exit == 0, Log(row, exit, stdout, stderr));
                    Assert.True(File.Exists(output), $"{row}: the scan exited 0 and wrote no {output}");

                    var text = File.ReadAllText(output);
                    using (var document = JsonDocument.Parse(text))
                    {
                        var root = document.RootElement;
                        Assert.Equal(1, root.GetProperty("formatVersion").GetInt32());
                        Assert.Equal("fixture", root.GetProperty("candidate").GetString());
                        Assert.Equal("server", root.GetProperty("target").GetString());
                    }

                    Assert.DoesNotContain(RepoPaths.Root, text, StringComparison.Ordinal);
                    Assert.DoesNotContain(work.Path, text, StringComparison.Ordinal);
                    var components = ReadComponents(output);
                    Assert.Equal(
                        TreeServerPackages,
                        components.Where(c => c.Ecosystem == "nuget").Select(c => $"{c.Name} {c.Version}").Order(StringComparer.Ordinal).ToArray());
                    Assert.All(components.Where(c => c.Ecosystem != "nuget"), c => Assert.Equal("runtime-pack", c.Ecosystem));

                    var (classified, classifiedOut, classifiedErr) = Classify("--inventory", output);
                    Assert.True(classified == 1, Log(row + " classify", classified, classifiedOut, classifiedErr));
                    Assert.Contains("Blocked", classifiedOut, StringComparison.Ordinal);
                    Assert.Contains("Fixture.FileLicense", classifiedOut, StringComparison.Ordinal);
                    Assert.Contains("Fixture.UrlLicense", classifiedOut, StringComparison.Ordinal);
                    break;
                }

            case "scan-browser":
                {
                    var output = work.Combine("browser.inventory.json");
                    var (exit, stdout, stderr) = Scan("--engine", "fixture", "--target", "browser", "--inputs", NuGetTree, "--out", output);
                    Assert.True(exit == 0, Log(row, exit, stdout, stderr));
                    var components = ReadComponents(output);
                    Assert.Equal(
                        TreeBrowserPackages,
                        components.Where(c => c.Ecosystem == "nuget").Select(c => $"{c.Name} {c.Version}").Order(StringComparer.Ordinal).ToArray());
                    var pack = Assert.Single(components, c => c.Ecosystem != "nuget");
                    Assert.Equal(new Entry("runtime-pack", "Microsoft.NETCore.App.Runtime.Mono.browser-wasm", "10.0.0", "MIT", "<inputs>/project.assets.json"), pack);
                    break;
                }

            case "scan-server-outside-repository" or "scan-browser-outside-repository":
                {
                    var target = row.StartsWith("scan-server", StringComparison.Ordinal) ? "server" : "browser";
                    using var copy = TempDirectories.CopyOf(NuGetTree, "license-command-outside");
                    Assert.True(
                        Path.GetRelativePath(RepoPaths.Root, copy.Path).StartsWith("..", StringComparison.Ordinal),
                        $"{row}: the copy {copy.Path} must lie outside the repository {RepoPaths.Root}");
                    var inside = work.Combine("inside.inventory.json");
                    var outside = work.Combine("outside.inventory.json");

                    var scannedInside = Scan("--engine", "fixture", "--target", target, "--inputs", NuGetTree, "--out", inside);
                    var scannedOutside = Scan("--engine", "fixture", "--target", target, "--inputs", copy.Path, "--out", outside);

                    Assert.True(scannedInside.Exit == 0, Log(row + " inside", scannedInside.Exit, scannedInside.Stdout, scannedInside.Stderr));
                    Assert.True(scannedOutside.Exit == 0, Log(row, scannedOutside.Exit, scannedOutside.Stdout, scannedOutside.Stderr));
                    var text = File.ReadAllText(outside);
                    Assert.Equal(File.ReadAllText(inside), text);
                    Assert.DoesNotContain(copy.Path, text, StringComparison.Ordinal);
                    var pack = Assert.Single(ReadComponents(outside), c => c.Ecosystem == "runtime-pack");
                    Assert.Equal(target == "server" ? "<inputs>/simcore.runtimeconfig.json" : "<inputs>/project.assets.json", pack.Origin);
                    break;
                }

            case "scan-unknown-target":
                AssertScanRefused(row, work, Scan("--engine", "fixture", "--target", "wasm", "--inputs", NuGetTree, "--out", work.Combine("wasm.inventory.json")));
                break;

            case "scan-missing-inputs":
                AssertScanRefused(row, work, Scan("--engine", "fixture", "--target", "server", "--inputs", work.Combine("no-such-inputs"), "--out", work.Combine("server.inventory.json")));
                break;

            case "scan-empty-out":
                AssertScanRefused(row, work, Scan("--engine", "fixture", "--target", "server", "--inputs", NuGetTree, "--out", string.Empty), emptyPathOption: "--out");
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(row), row, "Unknown row.");
        }
    }

    /// <summary>A committed fixture inventory's absolute path.</summary>
    private static string Inventory(string name) => RepoPaths.Combine([.. $"{Fixtures}/{name}.inventory.json".Split('/')]);

    /// <summary>Runs <c>simcore vehicles license classify &lt;arguments&gt;</c> in process, in the repository.</summary>
    private static (int Exit, string Stdout, string Stderr) Classify(params string[] arguments) =>
        SimcoreCli.RunInProcess(["vehicles", "license", "classify", .. arguments]);

    /// <summary>
    /// Runs <c>simcore vehicles license scan &lt;arguments&gt;</c> in process, in the repository, with NuGet's global
    /// packages folder the committed tree's <c>packages/</c>.
    /// </summary>
    private static (int Exit, string Stdout, string Stderr) Scan(params string[] arguments) =>
        SimcoreCli.RunInProcessWithNuGetPackages(
            RepoPaths.Combine("simcore", "vehicles", "fixtures", "license", "nuget", "packages"),
            ["vehicles", "license", "scan", .. arguments]);

    /// <summary>Exit 2, a <c>vehicles license classify: </c> line on stderr, no parse error and nothing on stdout.</summary>
    private static void AssertClassifyRefused(string row, (int Exit, string Stdout, string Stderr) run)
    {
        Assert.True(run.Exit == 2, Log(row, run.Exit, run.Stdout, run.Stderr));
        Assert.Equal(string.Empty, run.Stdout);
        Assert.True(
            run.Stderr.Split('\n').Any(line => line.StartsWith(ClassifyPrefix, StringComparison.Ordinal)),
            $"{row}: stderr has no \"{ClassifyPrefix}\" line: {run.Stderr}");
        Assert.DoesNotContain("Exception", run.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(UnknownArgument, run.Stderr, StringComparison.Ordinal);
    }

    /// <summary>
    /// Exit 2, nothing on stdout, nothing written in <paramref name="work"/>, and the command's own refusal on stderr, not
    /// 015's parse error of an unknown command or option, which also exits 2: a <c>vehicles license scan: </c> line, or,
    /// for an empty <paramref name="emptyPathOption"/>, 015's empty-path usage error for that option, which every path
    /// option of every command gives when the command line is parsed (<c>--out: the path must not be empty or
    /// whitespace</c>; specs/015-shared-simulation-core/contracts/simcore-cli.md#settings-output-and-exit-codes).
    /// </summary>
    private static void AssertScanRefused(string row, TempDirectory work, (int Exit, string Stdout, string Stderr) run, string? emptyPathOption = null)
    {
        Assert.True(run.Exit == 2, Log(row, run.Exit, run.Stdout, run.Stderr));
        Assert.Equal(string.Empty, run.Stdout);
        if (emptyPathOption is null)
        {
            Assert.True(
                run.Stderr.Split('\n').Any(line => line.StartsWith(ScanPrefix, StringComparison.Ordinal)),
                $"{row}: stderr has no \"{ScanPrefix}\" line: {run.Stderr}");
        }
        else
        {
            Assert.Contains($"{emptyPathOption}: the path must not be empty or whitespace", run.Stderr, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("Exception", run.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain(UnknownArgument, run.Stderr, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateFileSystemEntries(work.Path));
    }

    /// <summary>An inventory's components as plain JSON (contracts/license-scan.md#inventory), from a path under the repository root or an absolute one.</summary>
    private static Entry[] ReadComponents(string path)
    {
        var text = Path.IsPathRooted(path) ? File.ReadAllText(path) : RepoPaths.ReadAllText([.. path.Split('/')]);
        using var document = JsonDocument.Parse(text);
        return
        [
            .. document.RootElement.GetProperty("components").EnumerateArray().Select(c => new Entry(
                c.GetProperty("ecosystem").GetString()!,
                c.GetProperty("name").GetString()!,
                c.GetProperty("version").GetString()!,
                c.GetProperty("expression").ValueKind == JsonValueKind.Null ? null : c.GetProperty("expression").GetString(),
                c.GetProperty("origin").GetString()!)),
        ];
    }

    private static string Log(string row, int exit, string stdout, string stderr) =>
        $"{row}: exited {exit}; stdout: {stdout}; stderr: {stderr}";

    /// <summary>One inventory component as this class reads it.</summary>
    private sealed record Entry(string Ecosystem, string Name, string Version, string? Expression, string Origin);
}
