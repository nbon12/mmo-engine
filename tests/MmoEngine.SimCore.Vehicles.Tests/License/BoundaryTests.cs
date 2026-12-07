using System.Diagnostics;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.License;

namespace MmoEngine.SimCore.Vehicles.Tests.License;

/// <summary>
/// The license scan's boundary (FR-031; specs/016-vehicle-physics-selection/contracts/license-scan.md, Boundary; research
/// R18; tasks.md T086): "<c>simcore/vehicles/license/boundary.json</c> lists what the core-only builds already load and
/// ship, by source package, each with its expression and evidence [...]. <c>BoundaryTests.TheCoreOnlyServerMapsTheBoundaryLibraries</c>
/// runs the core-only server build (<c>simcore streams verify</c> on one 015 stream) and reads its <c>/proc/self/maps</c>;
/// every shared library a candidate's shim NEEDs must be in that set, and one outside it is an added component. Boundary
/// components appear in the report under <c>boundary</c> and never block."
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contract, in <c>MmoEngine.SimCore.Vehicles.Selection.License</c>, is
/// <c>ClassifierGoldenTests</c>' (<c>Inventory.Parse</c>, <c>Boundary.Parse</c>, <c>LicenseClassifier.Classify</c> and its
/// <c>LicenseResult</c>) and two members settled here (tasks.md T093 implements them): <c>Boundary.ServerLibraries</c>, the
/// shared libraries of the boundary's server set by soname (<c>libc.so.6</c>, <c>libstdc++.so.6</c>, …), every one the
/// file says the core-only server process maps; and <c>Boundary.Empty</c>, a boundary that holds nothing, under which
/// every component is classified on its own expression.
/// </para>
/// <para>
/// The core-only server build is <c>dotnet &lt;<see cref="SimcoreCli.ShippedSimcore"/>&gt;</c>, the CLI project's own build
/// output, as <see cref="SimcoreCli"/> starts it, with no <c>--engine</c>, so no vehicle engine is loaded; never the copy
/// beside the tests, which <c>coverlet.collector</c> instruments in place when the tests run with coverage (tasks.md
/// T133a). The child's own <c>/proc/self/maps</c> is <c>/proc/&lt;pid&gt;/maps</c> seen from this process, which reads it while the child runs, from the moment the child's
/// command line is the <c>streams verify</c> it was given and its runtime (<c>libcoreclr.so</c>) is mapped until it exits,
/// about once a millisecond, and takes the libraries of every read together. A mapped file is named by its real file name, which
/// for a library installed with a versioned name is the soname followed by the version
/// (<c>libstdc++.so.6.0.33</c> for <c>libstdc++.so.6</c>), so a soname is mapped when a mapped file is named exactly it or
/// it followed by a dot.
/// </para>
/// </remarks>
public sealed class BoundaryTests
{
    /// <summary>The 015 stream the core-only build verifies.</summary>
    private const string Stream = "flat-run-30hz";

    /// <summary>The shared libraries contracts/license-scan.md's boundary table says the core-only server process maps.</summary>
    private static readonly string[] ContractLibraries = ["libc.so.6", "libm.so.6", "ld-linux-x86-64.so.2", "libgcc_s.so.1", "libstdc++.so.6"];

    /// <summary>How long the child may run before it is killed and the test fails.</summary>
    private static readonly TimeSpan ChildTimeout = TimeSpan.FromMinutes(5);

    /// <summary>
    /// contracts/license-scan.md, Boundary. Given the committed <c>simcore/vehicles/license/boundary.json</c>, whose server
    /// set lists at least the five shared libraries of the contract's table (<c>libc.so.6</c>, <c>libm.so.6</c>,
    /// <c>ld-linux-x86-64.so.2</c>, <c>libgcc_s.so.1</c>, <c>libstdc++.so.6</c>), When the core-only server build runs
    /// <c>simcore streams verify</c> on a copy of 015's <c>flat-run-30hz</c> in a child process and its maps are read while
    /// it runs, Then the child exits 0 with 015's one-stream summary <c>streams verify: 1 streams, 1 match, 0 diverged, 0 not
    /// comparable, 0 refused</c>, its maps were read at least once with its runtime loaded, and every library of the
    /// boundary's server set is mapped.
    /// </summary>
    [Fact]
    public async Task TheCoreOnlyServerMapsTheBoundaryLibraries()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var boundary = Boundary.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "license", "boundary.json"));
        var server = boundary.ServerLibraries.ToArray();
        Assert.All(ContractLibraries, library => Assert.True(
            server.Contains(library, StringComparer.Ordinal),
            $"boundary.json's server set does not list {library}, which contracts/license-scan.md's boundary table names; it lists {string.Join(", ", server)}"));

        using var streams = TempDirectories.Create("boundary-core-only");
        using (var input = RepoPaths.OpenRead("simcore", "streams", Stream + ".mmrs"))
        using (var output = new FileStream(streams.Combine(Stream + ".mmrs"), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            input.CopyTo(output);
        }

        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = RepoPaths.Root,
        };
        var dll = SimcoreCli.ShippedSimcore;
        foreach (var argument in new[] { dll, "streams", "verify", "--dir", streams.Path, "--content", RepoPaths.Combine("simcore", "content") })
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment[SimEnvironment.VariableName] = "Test";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("simcore streams verify did not start.");
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        var maps = $"/proc/{process.Id}/maps";
        var cmdline = $"/proc/{process.Id}/cmdline";
        var mapped = new SortedSet<string>(StringComparer.Ordinal);
        var snapshots = 0;
        var clock = Stopwatch.StartNew();
        while (!process.HasExited)
        {
            if (clock.Elapsed > ChildTimeout)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
                Assert.Fail($"simcore streams verify did not exit within {ChildTimeout.TotalMinutes} minutes and was killed.");
            }

            if (TryRead(cmdline, out var arguments) && arguments.Split('\0').Contains("verify", StringComparer.Ordinal)
                && TryRead(maps, out var lines) && lines.Contains("/libcoreclr.so", StringComparison.Ordinal))
            {
                snapshots++;
                foreach (var line in lines.Split('\n'))
                {
                    var slash = line.IndexOf('/', StringComparison.Ordinal);
                    if (slash >= 0)
                    {
                        mapped.Add(Path.GetFileName(line[slash..].TrimEnd()));
                    }
                }
            }

            await Task.Delay(1, cancellationToken);
        }

        await process.WaitForExitAsync(cancellationToken);
        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        Assert.True(process.ExitCode == 0, $"simcore streams verify exited {process.ExitCode}; stdout: {stdout}; stderr: {stderr}");
        Assert.EndsWith("streams verify: 1 streams, 1 match, 0 diverged, 0 not comparable, 0 refused\n", stdout, StringComparison.Ordinal);
        Assert.True(snapshots > 0, "the child's maps were never read while its runtime was loaded");
        Assert.All(server, library => Assert.True(
            mapped.Any(file => file == library || file.StartsWith(library + ".", StringComparison.Ordinal)),
            $"the core-only server process did not map {library}, which boundary.json's server set lists; it mapped {string.Join(", ", mapped)}"));
    }

    /// <summary>
    /// contracts/license-scan.md, Boundary ("Boundary components appear in the report under <c>boundary</c> and never
    /// block") and Output. Given a server inventory holding the OS-toolchain components <c>libc6</c>
    /// (<c>LGPL-2.1-or-later</c>), <c>libgcc-s1</c> and <c>libstdc++6</c> (each <c>GPL-3.0-or-later WITH
    /// GCC-exception-3.1</c>), none of which the classifier allows on its own, and one MIT Jolt source file, When it is
    /// classified with the committed boundary, Then the verdict is <c>Pass</c>, nothing is blocked, and the three are listed
    /// under <c>boundary</c>, each with an expression and its evidence; and When the same inventory is classified with an
    /// empty boundary, Then the verdict is <c>Blocked</c> and exactly those three are blocked, each <c>LicenseNotAllowed</c>
    /// with its version and expression, so it is the boundary that keeps them from blocking.
    /// </summary>
    [Fact]
    public void BoundaryComponentsNeverBlock()
    {
        const string Gcc = "GPL-3.0-or-later WITH GCC-exception-3.1";
        var inventory = Inventory.Parse($$"""
            {
              "candidate": "jolt",
              "components": [
                { "basis": "package-copyright", "ecosystem": "os-toolchain", "expression": "LGPL-2.1-or-later", "name": "libc6", "origin": "<os>/usr/lib/x86_64-linux-gnu/crti.o", "version": "2.39-0ubuntu8.6" },
                { "basis": "package-copyright", "ecosystem": "os-toolchain", "expression": "{{Gcc}}", "name": "libgcc-s1", "origin": "<os>/usr/lib/x86_64-linux-gnu/libgcc_s.so.1", "version": "14.2.0-4ubuntu2~24.04" },
                { "basis": "package-copyright", "ecosystem": "os-toolchain", "expression": "{{Gcc}}", "name": "libstdc++6", "origin": "<os>/usr/lib/x86_64-linux-gnu/libstdc++.so.6", "version": "14.2.0-4ubuntu2~24.04" },
                { "basis": "spdx-header", "ecosystem": "source", "expression": "MIT", "name": "Jolt/Physics/PhysicsSystem.cpp", "origin": "<jolt>/Jolt/Physics/PhysicsSystem.cpp", "version": "v5.7.0" }
              ],
              "formatVersion": 1,
              "target": "server"
            }

            """);
        (string Name, string Version, string Expression)[] toolchain =
        [
            ("libc6", "2.39-0ubuntu8.6", "LGPL-2.1-or-later"),
            ("libgcc-s1", "14.2.0-4ubuntu2~24.04", Gcc),
            ("libstdc++6", "14.2.0-4ubuntu2~24.04", Gcc),
        ];
        var boundary = Boundary.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "license", "boundary.json"));

        var within = LicenseClassifier.Classify(inventory, boundary);

        Assert.Equal("Pass", within.Verdict.ToString());
        Assert.Empty(within.Blocked);
        Assert.Equal(toolchain.Select(c => c.Name).ToArray(), within.Boundary.Select(b => b.Component).Order(StringComparer.Ordinal).ToArray());
        Assert.All(within.Boundary, entry =>
        {
            Assert.False(string.IsNullOrEmpty(entry.Expression), $"the boundary component {entry.Component} has no expression");
            Assert.False(string.IsNullOrEmpty(entry.Evidence), $"the boundary component {entry.Component} has no evidence");
        });

        var without = LicenseClassifier.Classify(inventory, Boundary.Empty);

        Assert.Equal("Blocked", without.Verdict.ToString());
        Assert.Empty(without.Boundary);
        Assert.Equal(
            toolchain.Select(c => $"{c.Name} {c.Version} {c.Expression} LicenseNotAllowed").ToArray(),
            without.Blocked.Select(b => $"{b.Component} {b.Version} {b.Expression} {b.Reason}").Order(StringComparer.Ordinal).ToArray());
    }

    /// <summary>Reads <paramref name="path"/> whole, or false when it cannot be read (the process has gone).</summary>
    private static bool TryRead(string path, out string text)
    {
        try
        {
            text = File.ReadAllText(path);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            text = string.Empty;
            return false;
        }
    }
}
