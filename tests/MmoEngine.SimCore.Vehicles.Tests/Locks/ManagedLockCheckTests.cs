using System.Globalization;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using MmoEngine.SimCore.Cli.Commands;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Locks;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Server.Checks;
using MmoEngine.SimCore.Vehicles.Tests.Support;
using Serilog.Core;

namespace MmoEngine.SimCore.Vehicles.Tests.Locks;

/// <summary>
/// US1 scenario 12 on the managed path (FR-034; specs/016-vehicle-physics-selection/research.md R16; tasks.md T060,
/// T077): "Given a candidate's vehicle step on the server build, warmed up, When a further 1,000 steps run, Then the
/// check passes only if they take no lock." MMO1006 covers the core, the adapters and the fixture engine. For Bepu's
/// own assemblies, "the methods the step reaches" are the methods the step executes: every call site in
/// <c>BepuPhysics.dll</c> and <c>BepuUtilities.dll</c> to a member on MMO1006's blocking list is found with
/// Mono.Cecil, an instrumented copy counts each site, and the counted window runs on the copy. A counted lock is
/// <c>TakesLock</c>, naming the member and the method. The instrumentation is itself tested on an assembly that takes
/// one <c>lock</c> per step, and the static site list is evidence. The denial runs through the production window: an
/// engine whose step calls that assembly's instrumented copy is counted by <c>ManagedLockCount.Count</c>, the window
/// <c>vehicles lockcount</c> counts, and printed by <c>VehiclesCommand.WriteLockCount</c>, its output and exit code
/// (plan.md, the T060 review decision).
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contracts, settled here (tasks.md T060, T077), in
/// <c>MmoEngine.SimCore.Vehicles.Selection.Locks</c>:
/// <c>BepuLockSites.Scan(string assemblyPath)</c>, every call site in the assembly to an acquiring or blocking member
/// of MMO1006's blocking list (a <c>lock</c>'s <c>Monitor.Enter</c>, <c>SpinLock.Enter</c>,
/// <c>Thread.SpinWait</c>, <c>SpinWait.SpinOnce</c>, waits on tasks and events, and the rest of the list), as an
/// <c>IReadOnlyList&lt;LockSite&gt;</c> in metadata order; a release (<c>Monitor.Exit</c>, <c>SpinLock.Exit</c>)
/// takes no lock and is no site, so one <c>lock</c> statement is one site and one counted lock call per entry.
/// <c>LockSite</c> is a record with <c>Member</c>, the called member as <c>&lt;declaring type's full
/// name&gt;.&lt;member name&gt;</c> (<c>System.Threading.Monitor.Enter</c>), and <c>Method</c>, the calling method as
/// <c>&lt;namespace&gt;.&lt;type&gt;.&lt;method name&gt;</c>, nested types joined with <c>+</c>
/// (<c>BepuPhysics.IslandAwakener.AwakenSets</c>).
/// <c>LockSiteInstrumenter.Instrument(string assemblyPath, string outputDirectory)</c> writes an instrumented copy of
/// the assembly to <c>outputDirectory</c> under the same file name, with a call to <c>LockSiteCounter.Hit(int
/// site)</c> before each site, and returns an <c>InstrumentedAssembly</c> with its <c>Path</c> and its
/// <c>Sites</c>, <c>BepuLockSites.Scan</c>'s list for the assembly, the counter's slot i being <c>Sites[i]</c>.
/// <c>LockSiteCounter.Start(int siteCount)</c> starts counting on the calling thread, from zero, and
/// <c>LockSiteCounter.Stop()</c> stops it and returns each site's count as a <c>long[]</c>; a site that runs on
/// another thread, or outside the window, is not counted, as the native counter counts only the stepping thread
/// between its marks. <c>LockCountResult.FromCounts(string engine, string source, int warmupSteps, int steps, int
/// rejections, IReadOnlyList&lt;LockSite&gt; sites, IReadOnlyList&lt;long&gt; counts)</c> is the check's result:
/// <c>LockCalls</c>, the counts' sum; <c>Counted</c>, a <c>CountedLockSite</c> (<c>Member</c>, <c>Method</c>,
/// <c>Count</c>) per site that ran, in site order; <c>Verdict</c>, a <c>CheckVerdict</c>, <c>Pass</c> with no lock
/// call and else <c>Fail</c>; <c>Reason</c>, null on a pass and else <c>"TakesLock"</c>; and the window's
/// <c>WarmupSteps</c>, <c>Steps</c> and <c>Rejections</c>.
/// </para>
/// <para>
/// The commands: <c>simcore vehicles lockcount --engine &lt;engine&gt;</c> (contracts/vehicles-cli.md) steps the
/// steady-state source <c>steady-8</c> at 30 Hz, 300 warm-up steps and then exactly 1,000 counted steps, and prints
/// <c>&lt;engine&gt;: &lt;c&gt; lock calls over 1000 steps of steady-8 after 300 warm-up steps, &lt;r&gt; rejections</c>
/// and then one line per counted site, settled here as <c>&lt;member&gt; in &lt;method&gt;: &lt;count&gt;</c>, the
/// names as <c>LockSite</c> writes them. It exits 0 when no lock was counted, 1 when one was, and 2 when it cannot
/// run or a counted step had a rejection. Each runs in a child process from the repository root, whose pin files
/// it reads; Bepu's carries <c>DOTNET_PreferredVectorBitWidth=128</c>, its vector pin (FR-001, research R8). Whether
/// Bepu's step takes a lock is evidence the selection records, never a test assertion (tasks.md, "Real engines'
/// verdicts"), so Bepu's test asserts that the output and the exit code agree, whichever verdict they give.
/// </para>
/// </remarks>
public sealed partial class ManagedLockCheckTests
{
    private const int WarmupSteps = 300;
    private const int CountedSteps = 1000;
    private const string MonitorEnter = "System.Threading.Monitor.Enter";
    private const string SpinLockEnter = "System.Threading.SpinLock.Enter";
    private const string TakesLock = "TakesLock";
    private const int SteadyVehicles = 8;
    private const string SteadySource = "steady-8";

    /// <summary>The label of the test engine whose step takes the lock, as the count and its output name it.</summary>
    private const string LockingEngine = "lockfixture";

    /// <summary>The in-memory test assembly: its name, its stepping type and the method whose <c>lock</c> is the one site.</summary>
    private const string FixtureAssembly = "LockSiteFixture";
    private const string StepperType = "LockSiteFixture.Stepper";
    private const string StepMethod = "LockSiteFixture.Stepper.Step";

    /// <summary>A type whose <c>Step</c> takes one uncontended <c>lock</c> per call and counts its calls.</summary>
    private const string StepperSource = """
        namespace LockSiteFixture
        {
            public sealed class Stepper
            {
                private readonly object _gate = new object();
                private long _steps;

                public long Steps => _steps;

                public void Step()
                {
                    lock (_gate)
                    {
                        _steps++;
                    }
                }
            }
        }
        """;

    /// <summary>Bepu's assemblies, next to the test binaries through the server library's Bepu adapter.</summary>
    private static readonly string[] BepuAssemblies = ["BepuPhysics.dll", "BepuUtilities.dll"];

    /// <summary>Bepu's server vector pin.</summary>
    private static readonly IReadOnlyDictionary<string, string?> VectorPin =
        new Dictionary<string, string?>(StringComparer.Ordinal) { ["DOTNET_PreferredVectorBitWidth"] = "128" };

    /// <summary>
    /// The instrumentation counts what runs: Given an assembly compiled in memory with Roslyn whose
    /// <c>Stepper.Step</c> takes one <c>lock</c> per step, scanned by <c>BepuLockSites</c> and instrumented by
    /// <c>LockSiteInstrumenter</c>, When its instrumented copy is loaded and stepped 300 warm-up steps and then 1,000
    /// counted steps, Then the copy still behaves as the original (1,300 steps counted by the type itself), exactly
    /// 1,000 lock calls are counted, all at the one site, <c>System.Threading.Monitor.Enter</c> in
    /// <c>LockSiteFixture.Stepper.Step</c>, and the check is Failed <c>TakesLock</c> naming that member and method.
    /// </summary>
    [Fact]
    public void InstrumentationCountsOneLockPerStepOnAFixtureAssembly()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var work = TempDirectories.Create("lock-site-fixture");
        var original = Compile(work.Combine("original"), cancellationToken);

        var sites = BepuLockSites.Scan(original);
        Assert.Contains(sites, site => site.Member == MonitorEnter && site.Method == StepMethod);

        var instrumentedDirectory = work.Combine("instrumented");
        Directory.CreateDirectory(instrumentedDirectory);
        var instrumented = LockSiteInstrumenter.Instrument(original, instrumentedDirectory);
        Assert.Equal(Path.Combine(instrumentedDirectory, FixtureAssembly + ".dll"), instrumented.Path);
        Assert.Equal(sites, instrumented.Sites);

        long[] counts;
        long stepsTaken;
        var context = new AssemblyLoadContext($"{FixtureAssembly}-{Guid.NewGuid():N}", isCollectible: true);
        try
        {
            var assembly = context.LoadFromAssemblyPath(instrumented.Path);
            var type = assembly.GetType(StepperType, throwOnError: true)!;
            var stepper = Activator.CreateInstance(type)!;
            var step = type.GetMethod("Step")!.CreateDelegate<Action>(stepper);
            for (var k = 0; k < WarmupSteps; k++)
            {
                step();
            }

            LockSiteCounter.Start(instrumented.Sites.Count);
            try
            {
                for (var k = 0; k < CountedSteps; k++)
                {
                    step();
                }
            }
            finally
            {
                counts = LockSiteCounter.Stop();
            }

            stepsTaken = (long)type.GetProperty("Steps")!.GetValue(stepper)!;
        }
        finally
        {
            context.Unload();
        }

        Assert.Equal(WarmupSteps + CountedSteps, stepsTaken);
        Assert.Equal(instrumented.Sites.Count, counts.Length);
        Assert.Equal(CountedSteps, counts.Sum());

        var result = LockCountResult.FromCounts(FixtureAssembly, StepperType, WarmupSteps, CountedSteps, 0, instrumented.Sites, counts);
        Assert.Equal(CountedSteps, result.LockCalls);
        var counted = Assert.Single(result.Counted);
        Assert.Equal(MonitorEnter, counted.Member);
        Assert.Equal(StepMethod, counted.Method);
        Assert.Equal(CountedSteps, counted.Count);
        Assert.Equal(CheckVerdict.Fail, result.Verdict);
        Assert.Equal(TakesLock, result.Reason);
        Assert.Equal(WarmupSteps, result.WarmupSteps);
        Assert.Equal(CountedSteps, result.Steps);
        Assert.Equal(0, result.Rejections);
    }

    /// <summary>
    /// US1 scenario 12's denial through the production lock count: Given an engine whose every <c>Step</c> call steps
    /// the fixture engine and calls, once, the instrumented copy of the Roslyn-compiled <c>LockSiteFixture.Stepper.Step</c>
    /// (one <c>lock</c> per call), When <c>ManagedLockCount.Count</c>, the window <c>vehicles lockcount</c> counts, steps
    /// <c>steady-8</c> at 30 Hz on the committed vehicle configuration and world, 300 warm-up steps and then 1,000 counted
    /// steps, Then the engine's <c>Step</c> ran (300 + 1,000) × <c>substeps</c> times and took a lock in each; exactly
    /// 1,000 × <c>substeps</c> lock calls are counted, so the warm-up's are not; the one counted site is
    /// <c>System.Threading.Monitor.Enter</c> in <c>LockSiteFixture.Stepper.Step</c>; the check is Failed
    /// <c>TakesLock</c> over a window of 1,000 steps of <c>steady-8</c> after 300 warm-up steps with no rejection; and
    /// <c>VehiclesCommand.WriteLockCount</c>, the command's output, prints the summary line and the site line
    /// <c>System.Threading.Monitor.Enter in LockSiteFixture.Stepper.Step: &lt;n&gt;</c>, nothing on stderr, and exits 1.
    /// </summary>
    [Fact]
    public void AnEngineWhoseStepTakesALockIsFailedTakesLockByTheLockCount()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var work = TempDirectories.Create("lock-site-engine");
        var original = Compile(work.Combine("original"), cancellationToken);
        var instrumentedDirectory = work.Combine("instrumented");
        Directory.CreateDirectory(instrumentedDirectory);
        var instrumented = LockSiteInstrumenter.Instrument(original, instrumentedDirectory);
        var (config, vehicleConfig) = CommittedConfig();
        var world = CollisionFile.Decode(VehicleRuns.ReadVehicleWorld());
        long substeps = CompiledVehicleConfig.Create(vehicleConfig.Clone(), ManagedLockCount.StepRateHz).Substeps;

        LockCountRun run;
        long engineSteps;
        long locksTaken;
        var context = new AssemblyLoadContext($"{FixtureAssembly}-{Guid.NewGuid():N}", isCollectible: true);
        try
        {
            var assembly = context.LoadFromAssemblyPath(instrumented.Path);
            var type = assembly.GetType(StepperType, throwOnError: true)!;
            var stepper = Activator.CreateInstance(type)!;
            var takeLock = type.GetMethod("Step")!.CreateDelegate<Action>(stepper);
            var factory = new LockingEngineFactory(EngineCatalog.Create(EngineCatalog.Fixture, RepoPaths.Root), takeLock);

            run = ManagedLockCount.Count(LockingEngine, factory, instrumented.Sites, SteadyVehicles, WarmupSteps, CountedSteps, config, vehicleConfig, world);

            engineSteps = factory.StepCalls;
            locksTaken = (long)type.GetProperty("Steps")!.GetValue(stepper)!;
        }
        finally
        {
            context.Unload();
        }

        Assert.True(run.Result is not null, $"the count stopped at {run.Source} step {run.FaultedStep}: {run.Fault}");
        Assert.Equal((WarmupSteps + CountedSteps) * substeps, engineSteps);
        Assert.Equal(engineSteps, locksTaken);

        var result = run.Result;
        var counted = CountedSteps * substeps;
        Assert.Equal(SteadySource, run.Source);
        Assert.Equal(counted, result.LockCalls);
        var site = Assert.Single(result.Counted);
        Assert.Equal(MonitorEnter, site.Member);
        Assert.Equal(StepMethod, site.Method);
        Assert.Equal(counted, site.Count);
        Assert.Equal(CheckVerdict.Fail, result.Verdict);
        Assert.Equal(TakesLock, result.Reason);
        Assert.Equal(LockingEngine, result.Engine);
        Assert.Equal(SteadySource, result.Source);
        Assert.Equal(WarmupSteps, result.WarmupSteps);
        Assert.Equal(CountedSteps, result.Steps);
        Assert.Equal(0, result.Rejections);

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = VehiclesCommand.WriteLockCount(LockingEngine, run, stdout, stderr, Logger.None);

        Assert.Equal(1, exit);
        Assert.Equal(
            [
                string.Create(CultureInfo.InvariantCulture, $"{LockingEngine}: {counted} lock calls over 1000 steps of steady-8 after 300 warm-up steps, 0 rejections"),
                string.Create(CultureInfo.InvariantCulture, $"{MonitorEnter} in {StepMethod}: {counted}"),
            ],
            Lines(stdout.ToString()));
        Assert.Equal(string.Empty, stderr.ToString());
    }

    /// <summary>
    /// US1 scenario 12 on the fixture engine: Given the fixture with no fault, When <c>simcore vehicles lockcount
    /// --engine fixture</c> runs in a child process, Then it exits 0 and prints exactly one line, <c>fixture: 0 lock
    /// calls over 1000 steps of steady-8 after 300 warm-up steps, 0 rejections</c>: the counted window was exactly
    /// 1,000 valid steps of <c>steady-8</c> after 300 warm-up steps, and no lock was counted.
    /// </summary>
    [Fact]
    public void TheFixtureEngineTakesNoLockOver1000Steps()
    {
        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess("vehicles", "lockcount", "--engine", "fixture");

        Assert.True(exit == 0, $"vehicles lockcount --engine fixture exited {exit}, not 0; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal("fixture: 0 lock calls over 1000 steps of steady-8 after 300 warm-up steps, 0 rejections", Assert.Single(Lines(stdout)));
    }

    /// <summary>
    /// Rows of <see cref="LockcountRunsInProcess"/>: the arguments after <c>vehicles lockcount</c>, the exit code, the
    /// exact stdout lines, and the one stderr line the row's refusal prints (empty for none).
    /// </summary>
    public static TheoryData<string[], int, string[], string> InProcessRuns => new()
    {
        {
            ["--engine", "fixture", "--steps", "10", "--warmup", "5", "--vehicles", "1"],
            0, ["fixture: 0 lock calls over 10 steps of steady-1 after 5 warm-up steps, 0 rejections"], string.Empty
        },
        {
            ["--engine", "fixture", "--fault", "non-finite-velocity", "--steps", "10", "--warmup", "5"],
            1, ["fixture: steady-8 step 1 faulted: NonFinite at vehicles[0].linearVelocity.y"], string.Empty
        },
        {
            ["--engine", "fixture", "--fault", "non-finite-velocity", "--steps", "10", "--warmup", "0"],
            1, ["fixture: steady-8 step 1 faulted: NonFinite at vehicles[0].linearVelocity.y"], string.Empty
        },
        {
            ["--engine", "fixture", "--steps", "0"],
            2, [], "vehicles lockcount: --steps 0, --warmup 300, --vehicles 8: the counted steps and the vehicles must be at least 1 and the warm-up steps at least 0"
        },
        {
            ["--engine", "fixture", "--vehicles", "65"],
            2, [], "vehicles lockcount: --vehicles 65: more than vehicles.maxVehicles (64)"
        },
        { ["--engine", "rapier"], 2, [], EngineCatalog.RapierNotBuilt },
        { ["--engine", "jolt"], 2, [], EngineCatalog.JoltNotBuilt },
    };

    /// <summary>
    /// <c>simcore vehicles lockcount</c> run in process with the repository root as its repository (tasks.md T134), the
    /// window <see cref="TheFixtureEngineTakesNoLockOver1000Steps"/> counts in a child process, here short: Given the
    /// fixture, When the command runs with the row's arguments, Then it exits with the row's code and prints exactly the
    /// row's lines: a window of 10 counted steps of <c>steady-1</c> after 5 warm-up steps with no lock (exit 0); with
    /// <c>--fault non-finite-velocity</c>, whose first step of <c>steady-8</c> faults, the faulted step's line and no count,
    /// whether the fault comes in the warm-up or, with no warm-up, in the counted window (exit 1); and, with nothing on
    /// stdout, the refusal of a counted window under 1 step, of more vehicles than the committed
    /// <c>vehicles.maxVehicles</c>, and of an engine that is not built (exit 2).
    /// </summary>
    [Theory]
    [MemberData(nameof(InProcessRuns))]
    public void LockcountRunsInProcess(string[] options, int expectedExit, string[] expectedStdout, string expectedStderr)
    {
        string[] args = ["vehicles", "lockcount", .. options];

        var (exit, stdout, stderr) = SimcoreCli.RunInProcess(args);

        var label = $"simcore {string.Join(' ', args)} (exit {exit}; stdout: {stdout}; stderr: {stderr})";
        Assert.True(exit == expectedExit, $"{label}: exit {exit}, not {expectedExit}");
        Assert.Equal(expectedStdout, Lines(stdout));
        if (expectedStderr.Length > 0)
        {
            Assert.Contains(expectedStderr, stderr.Split('\n'));
        }

        Assert.DoesNotContain("Exception", stderr, StringComparison.Ordinal);
    }

    /// <summary>
    /// A pin file the command cannot read (tasks.md T134): Given a copy of the repository without
    /// <c>simcore/vehicles/engines/fixture.json</c>, When <c>simcore vehicles lockcount --engine fixture</c> runs in process
    /// in that copy, Then it exits 2, prints nothing on stdout, and stderr has one <c>vehicles lockcount: fixture: </c> line
    /// naming the pin file's path.
    /// </summary>
    [Fact]
    public void LockcountWithoutAPinFileExitsTwo()
    {
        using var copy = RepositoryCopies.Create("lockcount-no-pin");
        var pin = copy.Combine("simcore", "vehicles", "engines", "fixture.json");
        File.Delete(pin);

        var (exit, stdout, stderr) = SimcoreCli.RunInProcessAt(copy.Path, "vehicles", "lockcount", "--engine", "fixture");

        Assert.True(exit == 2, $"vehicles lockcount --engine fixture without a pin file exited {exit}, not 2; stdout: {stdout}; stderr: {stderr}");
        Assert.Equal(string.Empty, stdout);
        var line = Assert.Single(stderr.Split('\n'), l => l.StartsWith("vehicles lockcount: fixture: ", StringComparison.Ordinal));
        Assert.Contains(pin, line, StringComparison.Ordinal);
    }

    /// <summary>
    /// The static site list, the evidence beside Bepu's counted window: Given Bepu's pinned <c>BepuPhysics.dll</c> and
    /// <c>BepuUtilities.dll</c>, When <c>BepuLockSites</c> scans them, Then the list names the <c>lock</c> in
    /// <c>ConstraintRemover.RemoveConstraintsFromTypeBatch</c> (<c>System.Threading.Monitor.Enter</c>, in
    /// <c>BepuPhysics.CollisionDetection</c>) and <c>IslandAwakener</c>'s <c>System.Threading.SpinLock.Enter</c>, the two
    /// sites research R16 found reachable from <c>Timestep</c>, which is why a static reachability scan would fail
    /// Bepu by construction.
    /// </summary>
    [Fact]
    public void StaticSiteListIsReportedAsEvidence()
    {
        var sites = BepuSites();

        Assert.Contains(
            sites,
            site => site.Member == MonitorEnter
                && site.Method.StartsWith("BepuPhysics.CollisionDetection.ConstraintRemover", StringComparison.Ordinal)
                && site.Method.Contains("RemoveConstraintsFromTypeBatch", StringComparison.Ordinal));
        Assert.Contains(
            sites,
            site => site.Member == SpinLockEnter
                && (site.Method.StartsWith("BepuPhysics.IslandAwakener.", StringComparison.Ordinal)
                    || site.Method.StartsWith("BepuPhysics.IslandAwakener+", StringComparison.Ordinal)));
    }

    /// <summary>
    /// US1 scenario 12 on Bepu's server build, recorded whichever verdict it gives: Given Bepu with its vector pin,
    /// When <c>simcore vehicles lockcount --engine bepu</c> runs in a child process, Then it exits 0 or 1, never 2 (a
    /// command that cannot run, or a counted step with a rejection, is a harness defect); its first line reports a
    /// counted window of exactly 1,000 steps of <c>steady-8</c> after 300 warm-up steps with 0 rejections; and the
    /// output matches the exit code: exit 0 with 0 lock calls and no site line, or exit 1 with a positive count and
    /// one line per executed site, each naming a member and method of the static site list once, whose counts sum to
    /// the lock calls.
    /// </summary>
    [Fact]
    public void LockcountRecordsAVerdictForBepu()
    {
        var (exit, stdout, stderr) = SimcoreCli.RunInFreshProcess(RepoPaths.Root, VectorPin, "vehicles", "lockcount", "--engine", "bepu");

        Assert.True(exit is 0 or 1, $"vehicles lockcount --engine bepu exited {exit}, so it recorded no verdict; stdout: {stdout}; stderr: {stderr}");
        var lines = Lines(stdout);
        Assert.NotEmpty(lines);
        var summary = BepuSummary().Match(lines[0]);
        Assert.True(summary.Success, $"the first line is \"{lines[0]}\", not Bepu's summary over 1000 steps of steady-8 after 300 warm-up steps with 0 rejections");
        var lockCalls = long.Parse(summary.Groups["calls"].Value, CultureInfo.InvariantCulture);

        var staticSites = BepuSites();
        var executed = new HashSet<(string Member, string Method)>();
        long counted = 0;
        foreach (var line in lines.Skip(1))
        {
            var site = SiteLine().Match(line);
            Assert.True(site.Success, $"\"{line}\" is not a counted site line, <member> in <method>: <count>");
            var member = site.Groups["member"].Value;
            var method = site.Groups["method"].Value;
            var count = long.Parse(site.Groups["count"].Value, CultureInfo.InvariantCulture);
            Assert.True(count > 0, $"{member} in {method} is listed with no call");
            Assert.True(executed.Add((member, method)), $"{member} in {method} is listed twice");
            Assert.Contains(staticSites, s => s.Member == member && s.Method == method);
            counted += count;
        }

        if (exit == 0)
        {
            Assert.Equal(0, lockCalls);
            Assert.Empty(executed);
        }
        else
        {
            Assert.True(lockCalls > 0, "exit 1, a lock taken, with 0 lock calls counted");
            Assert.NotEmpty(executed);
            Assert.Equal(lockCalls, counted);
        }
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>The static site list of Bepu's two assemblies, in assembly order.</summary>
    private static List<LockSite> BepuSites()
    {
        var sites = new List<LockSite>();
        foreach (var name in BepuAssemblies)
        {
            var path = Path.Combine(AppContext.BaseDirectory, name);
            Assert.True(File.Exists(path), $"{path} should be next to the tests");
            sites.AddRange(BepuLockSites.Scan(path));
        }

        return sites;
    }

    /// <summary>
    /// <see cref="StepperSource"/> compiled with Roslyn in memory against the .NET 10 reference assemblies, then
    /// written as <c>LockSiteFixture.dll</c> in <paramref name="directory"/>, which it creates; returns the file's path.
    /// </summary>
    private static string Compile(string directory, CancellationToken cancellationToken)
    {
        MetadataReference[] references = [.. Basic.Reference.Assemblies.Net100.References.All];
        var tree = CSharpSyntaxTree.ParseText(StepperSource, new CSharpParseOptions(LanguageVersion.Latest), cancellationToken: cancellationToken);
        var compilation = CSharpCompilation.Create(
            FixtureAssembly,
            [tree],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, deterministic: true));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image, cancellationToken: cancellationToken);
        Assert.True(emitted.Success, $"the lock-site fixture must compile: {string.Join(Environment.NewLine, emitted.Diagnostics)}");

        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, FixtureAssembly + ".dll");
        File.WriteAllBytes(path, image.ToArray());
        return path;
    }

    /// <summary>The committed <c>simcore/vehicles/config/default.json</c> and its <c>vehicles</c> section, as read.</summary>
    private static (SimConfig Config, VehicleConfig Vehicles) CommittedConfig()
    {
        var load = SimConfigJson.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "config", "default.json"));
        Assert.Empty(load.Errors);
        return (Assert.IsType<SimConfig>(load.Config), Assert.IsType<VehicleConfig>(load.VehicleConfig));
    }

    /// <summary>The non-empty lines of <paramref name="text"/>, without line ends.</summary>
    private static string[] Lines(string text) =>
        [.. text.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0)];

    /// <summary>Bepu's <c>vehicles lockcount</c> summary line over the contract's window.</summary>
    [GeneratedRegex(@"^bepu: (?<calls>[0-9]+) lock calls over 1000 steps of steady-8 after 300 warm-up steps, 0 rejections$")]
    private static partial Regex BepuSummary();

    /// <summary>A counted site line: <c>&lt;member&gt; in &lt;method&gt;: &lt;count&gt;</c>.</summary>
    [GeneratedRegex(@"^(?<member>[^\s:]+) in (?<method>[^\s:]+): (?<count>[0-9]+)$")]
    private static partial Regex SiteLine();

    /// <summary>
    /// Engines of <paramref name="inner"/> whose every <c>Step</c> call first calls <paramref name="takeLock"/>, the
    /// instrumented <c>LockSiteFixture.Stepper.Step</c>, which takes one <c>lock</c>; <see cref="StepCalls"/> counts the
    /// calls over every engine it made.
    /// </summary>
    private sealed class LockingEngineFactory(IVehicleEngineFactory inner, Action takeLock) : IVehicleEngineFactory
    {
        private long _stepCalls;

        public EngineIdentity Identity => inner.Identity;

        public long StepCalls => Interlocked.Read(ref _stepCalls);

        public IVehicleEngine Create() => new LockingEngine(inner.Create(), this);

        private void Stepped()
        {
            takeLock();
            Interlocked.Increment(ref _stepCalls);
        }

        private sealed class LockingEngine(IVehicleEngine inner, LockingEngineFactory factory) : IVehicleEngine
        {
            public EngineIdentity Identity => inner.Identity;

            public EngineResult Load(ReadOnlySpan<StaticTriangle> triangles, CompiledVehicleConfig config) => inner.Load(triangles, config);

            public EngineResult Begin(ReadOnlySpan<uint> vehicleIds) => inner.Begin(vehicleIds);

            public EngineResult Step(ReadOnlySpan<VehicleBody> bodiesIn, Span<VehicleBody> bodiesOut, float substepLength)
            {
                factory.Stepped();
                return inner.Step(bodiesIn, bodiesOut, substepLength);
            }

            public void Dispose() => inner.Dispose();
        }
    }
}
