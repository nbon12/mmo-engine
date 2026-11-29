using System.Globalization;
using System.Text.RegularExpressions;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Server;

namespace MmoEngine.SimCore.Vehicles.Tests.Cli;

/// <summary>
/// <c>simcore vehicles identity --engine &lt;engine&gt;</c> (specs/016-vehicle-physics-selection/contracts/vehicles-cli.md,
/// <c>vehicles</c> commands; contracts/engine-adapter.md#engine-identity; tasks.md T025): it prints
/// <c>&lt;engine&gt; &lt;release&gt; &lt;fingerprint&gt;</c> from the committed pin file and its inputs and exits 0,
/// and an engine it does not know is a usage error, exit 2.
/// </summary>
/// <remarks>
/// The command reads <c>simcore/vehicles/engines/&lt;engine&gt;.json</c> and its identity inputs from the
/// repository it runs in, so it runs in a fresh child process whose working directory is
/// <see cref="RepoPaths.Root"/> (<see cref="SimcoreCli.RunInFreshProcess(string[])"/>); the files are only read.
/// The fingerprint it prints is compared with <c>EngineIdentityFingerprint.Compute</c> over the same committed
/// files, the computation <c>EngineIdentityFingerprintTests</c> pins byte for byte.
/// </remarks>
public sealed partial class VehiclesIdentityCommandTests
{
    /// <summary>Rows <c>(engine, the release its pin file pins)</c>: the engines whose pin files Phase 2 commits.</summary>
    public static TheoryData<string, string> Engines => new()
    {
        { "fixture", "fixture-1" },
        { "bepu", "2.5.0-beta.33" },
    };

    /// <summary>
    /// Rows: the arguments after <c>vehicles identity</c>, and the text stderr must name (empty for none): an
    /// unknown engine, an engine name in another case, an empty name, and no <c>--engine</c>.
    /// </summary>
    public static TheoryData<string[], string> UsageErrors => new()
    {
        { ["--engine", "warp"], "warp" },
        { ["--engine", "Fixture"], "Fixture" },
        { ["--engine", ""], string.Empty },
        { [], string.Empty },
    };

    /// <summary>
    /// contracts/vehicles-cli.md, <c>vehicles identity --engine &lt;engine&gt;</c> ("prints <c>&lt;engine&gt;
    /// &lt;release&gt; &lt;fingerprint&gt;</c> from the pin file and its inputs", exit 0). Given the committed
    /// pin file, When <c>simcore vehicles identity --engine fixture</c> (and <c>bepu</c>) runs from the
    /// repository root, Then it exits 0 and stdout is exactly one line, <c>fixture fixture-1 &lt;16 lowercase hex
    /// digits&gt;</c>, whose fingerprint is <c>EngineIdentityFingerprint.Compute</c> of that pin file with no
    /// <c>--fault</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(Engines))]
    public void IdentityPrintsEngineReleaseAndFingerprint(string engine, string release)
    {
        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess("vehicles", "identity", "--engine", engine);

        Assert.True(exit == 0, $"simcore vehicles identity --engine {engine} exited {exit}; stdout: {stdout}; stderr: {stderr}");
        Assert.Matches(IdentityLine(), stdout);
        var fingerprint = EngineIdentityFingerprint.Compute(
            RepoPaths.Combine("simcore", "vehicles", "engines", engine + ".json"),
            RepoPaths.Root);
        Assert.Equal(string.Create(CultureInfo.InvariantCulture, $"{engine} {release} {fingerprint:x16}\n"), stdout);
    }

    /// <summary>
    /// contracts/vehicles-cli.md ("<c>--engine</c> takes <c>bepu</c>, <c>jolt</c>, <c>rapier</c> or
    /// <c>fixture</c>"; exit 2 for a usage error). Given an engine name that is none of those (an unknown name, a
    /// known one in another case, an empty one) or no <c>--engine</c> at all, When <c>simcore vehicles
    /// identity</c> runs, Then it exits 2, prints no identity line, gives its reason on stderr (naming the
    /// unknown engine) and no exception.
    /// </summary>
    [Theory]
    [MemberData(nameof(UsageErrors))]
    public void UnknownEngineIsAUsageError(string[] arguments, string named)
    {
        var args = new[] { "vehicles", "identity" }.Concat(arguments).ToArray();

        var (exit, stdout, stderr) = SimcoreCli.Run(args);

        var command = string.Join(' ', args);
        Assert.True(exit == 2, $"simcore {command} exited {exit}, expected 2; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(string.Empty, stdout);
        Assert.False(string.IsNullOrWhiteSpace(stderr), $"simcore {command} gave no reason on stderr");
        Assert.Contains(named, stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("Exception", stderr, StringComparison.Ordinal);
    }

    /// <summary>One identity line: an engine name, a release of 1 to 32 printable ASCII bytes and 16 lowercase hex digits.</summary>
    [GeneratedRegex(@"\A[a-z]+ [!-~]{1,32} [0-9a-f]{16}\n\z", RegexOptions.CultureInvariant)]
    private static partial Regex IdentityLine();
}
