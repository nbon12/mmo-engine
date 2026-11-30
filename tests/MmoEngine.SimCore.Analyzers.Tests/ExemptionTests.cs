using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace MmoEngine.SimCore.Analyzers.Tests;

/// <summary>
/// The per-assembly exemptions of FR-004 (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#analyzer).
/// An adapter project's <c>&lt;MmoDeterminismExemption&gt;</c> reaches the analyzer as the global option
/// <see cref="AnalyzerHarness.ExemptionOption"/>, as <c>&lt;CompilerVisibleProperty Include="MmoDeterminismExemption" /&gt;</c>
/// makes it visible in the build, and admits exactly the members its value names:
/// <list type="bullet">
/// <item><c>MMO1001:system-numerics</c> (Bepu's adapter): <c>System.Numerics.Vector3</c>, <c>Quaternion</c> and
/// <c>Vector&lt;T&gt;</c> as types, wherever they appear, the lanes of BepuUtilities' wide types included, and only
/// their listed members (the data carriers and the lane-wise arithmetic, <see cref="NumericsAllowlistTests"/>); no
/// other System.Numerics type and no System.Runtime.Intrinsics member.</item>
/// <item><c>MMO1008:interop</c> (Rapier's and Jolt's adapters): 015's native-code members of MMO1008 (every
/// <c>extern</c> declaration, <c>[LibraryImport]</c> declarations, <c>NativeLibrary</c> and <c>Marshal</c>), <c>[JSImport]</c>
/// declarations, and <c>Unsafe.SkipInit</c> only in the JSImport generator's own <c>JSImports.g.cs</c>. Every other
/// member of MMO1008 stays at Error: the platform queries, <c>#if</c>, <c>[Conditional]</c>, <c>[UnsafeAccessor]</c>,
/// reflection, <c>dynamic</c> and every other use of <c>Unsafe</c>.</item>
/// </list>
/// An exemption is not a suppression: every other rule stays at Error, MMO1006 is never exempt, and any other
/// value admits nothing. With no property, every sample reports as 015's analyzer reports it, a
/// <c>[JSImport]</c> declaration included (016 adds <c>JSImportAttribute</c> to MMO1008's platform-path attributes).
/// </summary>
public sealed class ExemptionTests
{
    /// <summary>Bepu's adapter's exemption (contracts/engine-adapter.md#analyzer).</summary>
    private const string NumericsExemption = "MMO1001:system-numerics";

    /// <summary>Rapier's and Jolt's adapters' exemption (contracts/engine-adapter.md#analyzer).</summary>
    private const string InteropExemption = "MMO1008:interop";

    private const string Mmo1001 = "MMO1001";

    private const string Mmo1005 = "MMO1005";

    private const string Mmo1006 = "MMO1006";

    private const string Mmo1007 = "MMO1007";

    private const string Mmo1008 = "MMO1008";

    /// <summary>
    /// The end of the path Roslyn gives the JSImport generator's output tree (the generator's assembly, its type
    /// and the hint name), the one tree in which <c>MMO1008:interop</c> admits <c>Unsafe.SkipInit</c>.
    /// </summary>
    private const string JSImportsSuffix = "Microsoft.Interop.JavaScript.JSImportGenerator/JSImports.g.cs";

    /// <summary>The end of the path Roslyn gives the LibraryImport generator's output tree.</summary>
    private const string LibraryImportsSuffix = "Microsoft.Interop.LibraryImportGenerator/LibraryImports.g.cs";

    private const string JSImportAttribute = "System.Runtime.InteropServices.JavaScript.JSImportAttribute";

    private const string LibraryImportAttribute = "System.Runtime.InteropServices.LibraryImportAttribute";

    private const string UnsafeType = "System.Runtime.CompilerServices.Unsafe";

    /// <summary>The local function the LibraryImport generator declares <c>extern</c> inside each stub.</summary>
    private const string PInvokeName = "__PInvoke";

    /// <summary>
    /// A bodiless <c>[LibraryImport]</c> partial over a <c>Span&lt;byte&gt;</c>, as Rapier's <c>RapierNative</c> declares
    /// its exports; the LibraryImport generator writes its body, with an <c>extern</c> <c>__PInvoke</c> local function.
    /// </summary>
    private const string LibraryImportMember =
        "[System.Runtime.InteropServices.LibraryImport(\"libmmo_vehicles_rapier\", EntryPoint = \"veh_step\")] private static partial int Step(Span<byte> buffer);";

    /// <summary>
    /// A bodiless <c>[JSImport]</c> partial over a <c>MemoryView</c> span, as the adapters' browser bindings declare
    /// theirs (contracts/engine-adapter.md#native-abi); the JSImport generator writes its body.
    /// </summary>
    private const string JSImportMember =
        "[System.Runtime.InteropServices.JavaScript.JSImport(\"step\", \"mmo-vehicle-engine\")] " +
        "[return: System.Runtime.InteropServices.JavaScript.JSMarshalAs<System.Runtime.InteropServices.JavaScript.JSType.Number>] " +
        "private static partial int Step([System.Runtime.InteropServices.JavaScript.JSMarshalAs<System.Runtime.InteropServices.JavaScript.JSType.MemoryView>] Span<byte> buffer);";

    /// <summary>
    /// A stand-in for BepuUtilities' wide types, compiled in the test and referenced as metadata, as the Bepu
    /// adapter references BepuUtilities: structs whose lanes are <c>Vector&lt;float&gt;</c> fields. The wide types
    /// are not MMO1001 types themselves; reading a lane is a <c>Vector&lt;float&gt;</c> member.
    /// </summary>
    private const string WideLanesSource = """
        namespace BepuStyle
        {
            public struct Vector3Wide
            {
                public System.Numerics.Vector<float> X;
                public System.Numerics.Vector<float> Y;
                public System.Numerics.Vector<float> Z;
            }

            public struct QuaternionWide
            {
                public System.Numerics.Vector<float> X;
                public System.Numerics.Vector<float> Y;
                public System.Numerics.Vector<float> Z;
                public System.Numerics.Vector<float> W;
            }

            public struct BodyVelocityWide
            {
                public Vector3Wide Linear;
                public Vector3Wide Angular;
            }
        }
        """;

    /// <summary>
    /// The browser and native bindings of <see cref="InteropGeneratorOutputIsAdmittedOnlyUnderTheExemption"/>, as an
    /// adapter writes them (contracts/engine-adapter.md#native-abi): a <c>[SupportedOSPlatform("browser")]</c> partial
    /// class with two bodiless <c>[JSImport(..., "mmo-vehicle-engine")]</c> methods over
    /// <c>[JSMarshalAs&lt;JSType.MemoryView&gt;] Span&lt;byte&gt;</c>, and a bodiless <c>[LibraryImport]</c> partial over a
    /// <c>Span&lt;byte&gt;</c>.
    /// </summary>
    private const string ImportsSource = """
        using System;
        using System.Runtime.InteropServices;
        using System.Runtime.InteropServices.JavaScript;
        using System.Runtime.Versioning;

        namespace Sample;

        [SupportedOSPlatform("browser")]
        internal static partial class VehicleEngineJs
        {
            [JSImport("load", "mmo-vehicle-engine")]
            [return: JSMarshalAs<JSType.Number>]
            internal static partial int Load([JSMarshalAs<JSType.MemoryView>] Span<byte> buffer);

            [JSImport("step", "mmo-vehicle-engine")]
            [return: JSMarshalAs<JSType.Number>]
            internal static partial int Step([JSMarshalAs<JSType.MemoryView>] Span<byte> buffer);
        }

        internal static partial class VehicleEngineNative
        {
            [LibraryImport("libmmo_vehicles_rapier", EntryPoint = "veh_step")]
            internal static partial int Step(Span<byte> buffer);
        }

        """;

    /// <summary>A hand-written <c>Unsafe.SkipInit</c> call in the sample's own file, which no exemption admits.</summary>
    private const string HandwrittenSkipInitSource = """

        internal static class Handwritten
        {
            internal static int Zero()
            {
                System.Runtime.CompilerServices.Unsafe.SkipInit(out int value);
                value = 0;
                return value;
            }
        }

        """;

    /// <summary>
    /// Values that name a rule without its members, or a rule with another rule's members: each admits nothing
    /// (T030: "Any other value admits nothing").
    /// </summary>
    private static readonly string[] MismatchedValues = ["MMO1001", "MMO1008", "MMO1001:interop", "MMO1008:system-numerics"];

    /// <summary>Values that name MMO1006, which is never exempt, alone, with members of its own or with another exemption's.</summary>
    private static readonly string[] Mmo1006Values = ["MMO1006", "MMO1006:locks", "MMO1006:system-numerics", "MMO1006:interop"];

    /// <summary>
    /// Every sample with its exact diagnostic IDs (in report order) in the sample file: with no property, under
    /// <see cref="NumericsExemption"/> and under <see cref="InteropExemption"/>. Counts with no property are 015's
    /// (<c>RuleTests</c> and <c>TableTests</c> rows, where a row is reused).
    /// </summary>
    private static readonly Sample[] Samples =
    [
        // MMO1001:system-numerics admits Vector3, Quaternion and Vector<T> wherever they appear, the lanes of a
        // BepuUtilities-style wide struct included (the struct itself is not an MMO1001 type), and their listed
        // members only (NumericsAllowlistTests): a constructor, a constant, a lane-wise operator and a field are
        // admitted, Dot, a horizontal member, still reports.
        new("public static float M(float x) => (new Vector3(x) + Vector3.UnitX).X;", [Mmo1001], [], [Mmo1001]),
        new("public static float M(float x) => Vector3.Dot(new Vector3(x), Vector3.UnitX);", [Mmo1001], [Mmo1001], [Mmo1001]),
        new("public static object M() => new List<Quaternion>();", [Mmo1001], [], [Mmo1001]),
        new("public static int M() => Vector<float>.Count;", [Mmo1001], [], [Mmo1001]),
        new("public static float M(in BepuStyle.Vector3Wide w) => w.X[0];", [Mmo1001], [], [Mmo1001]),
        new("public static float M(in BepuStyle.QuaternionWide q) => q.W[0];", [Mmo1001], [], [Mmo1001]),
        new("public static float M(in BepuStyle.BodyVelocityWide v) => v.Angular.Y[0];", [Mmo1001], [], [Mmo1001]),

        // No other System.Numerics type and no System.Runtime.Intrinsics member: Vector4, Matrix4x4 and
        // Vector256<float> still report, so do Vector2 and a horizontal Vector128 member, and a Vector4 beside an
        // admitted Vector3 in one signature still reports once.
        new("public static event Action<Vector4>? E;", [Mmo1001], [Mmo1001], [Mmo1001]),
        new("public static void M() { var v = Matrix4x4.Identity; }", [Mmo1001], [Mmo1001], [Mmo1001]),
        new(
            "public static System.Runtime.Intrinsics.Vector256<float> M(System.Runtime.Intrinsics.Vector256<float> a) => a;",
            [Mmo1001, Mmo1001],
            [Mmo1001, Mmo1001],
            [Mmo1001, Mmo1001]),
        new("public static int M((Vector3, Vector4) t) => 0;", [Mmo1001], [Mmo1001], [Mmo1001]),
        new("public static Vector2 P { get; }", [Mmo1001], [Mmo1001], [Mmo1001]),
        new("public static float M(Vector128<float> a) => Vector128.Sum(a);", [Mmo1001], [Mmo1001], [Mmo1001]),

        // Every other rule stays at Error under either exemption: locks and Monitor (MMO1006), the clock
        // (MMO1005) and double arithmetic (MMO1007).
        new("private static readonly object Gate = new(); public static void M() { lock (Gate) { } }", [Mmo1006], [Mmo1006], [Mmo1006]),
        new("public static void M() => Monitor.Enter(typeof(C));", [Mmo1006], [Mmo1006], [Mmo1006]),
        new("public static long M() => DateTime.UtcNow.Ticks;", [Mmo1005], [Mmo1005], [Mmo1005]),
        new("public static float M(float x) => (float)(x * 0.5);", [Mmo1007], [Mmo1007], [Mmo1007]),

        // MMO1008:interop admits the native-code members: a [LibraryImport] and a [JSImport] declaration (both
        // compiled through the interop generators, which write their bodies), NativeLibrary, Marshal, and extern
        // declarations ([DllImport] methods and local functions, InternalCall, an extern accessor). NativeLibrary.Load
        // returns nint, which MMO1007 still reports once MMO1008 admits the call: the exemption admits one rule only.
        new(LibraryImportMember, [Mmo1008], [Mmo1008], [], Generators: true),
        new(JSImportMember, [Mmo1008], [Mmo1008], [], Generators: true),
        new("public static void M() => System.Runtime.InteropServices.NativeLibrary.Load(\"libmmo_vehicles_rapier\");", [Mmo1008], [Mmo1008], [Mmo1007]),
        new("public static bool M(string s) => System.Runtime.InteropServices.NativeLibrary.TryLoad(s, out _);", [Mmo1008], [Mmo1008], []),
        new("public static int M() => System.Runtime.InteropServices.Marshal.SizeOf<int>();", [Mmo1008], [Mmo1008], []),
        new("[System.Runtime.InteropServices.DllImport(\"libmmo_vehicles_rapier\")] private static extern int VehAbiVersion();", [Mmo1008], [Mmo1008], []),
        new(
            "public static int M() { return VehAbiVersion(); [System.Runtime.InteropServices.DllImport(\"libmmo_vehicles_rapier\")] static extern int VehAbiVersion(); }",
            [Mmo1008],
            [Mmo1008],
            []),
        new("[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.InternalCall)] public static extern float S(float x);", [Mmo1008], [Mmo1008], []),
        new("public static extern int P { get; }", [Mmo1008], [Mmo1008], []),

        // Every other member of 015's MMO1008 table still reports under MMO1008:interop (FR-004: "Every other member
        // of MMO1008 stays at Error"): directives, [Conditional], Debug, Trace, Contract, the platform and runtime
        // queries (OperatingSystem among them, which the hosts answer instead), Environment, the pointer size,
        // endianness, Type, Reflection, Activator, dynamic, [UnsafeAccessor] (an extern declaration, but its own row
        // of 015's table, not native code), every Unsafe member outside the JSImport generator's tree, a referenced
        // [Conditional] method, Debugger and AppContext.
        new("public static int M()\n    {\n#if DEBUG\n        return 1;\n#else\n        return 0;\n#endif\n    }", [Mmo1008], [Mmo1008], [Mmo1008]),
        new("public static int M()\n    {\n#if MMO_A\n        return 1;\n#elif MMO_B\n        return 2;\n#endif\n        return 0;\n    }", [Mmo1008, Mmo1008], [Mmo1008, Mmo1008], [Mmo1008, Mmo1008]),
        new("[Conditional(\"MMO_SAMPLE\")] public static void M() { }", [Mmo1008], [Mmo1008], [Mmo1008]),
        new("public static void M() { Log(); [Conditional(\"MMO_SAMPLE\")] static void Log() { } }", [Mmo1008], [Mmo1008], [Mmo1008]),
        new("public static void M(bool b) => Debug.Assert(b);", [Mmo1008], [Mmo1008], [Mmo1008]),
        new("public static void M(string s) => Trace.WriteLine(s);", [Mmo1008], [Mmo1008], [Mmo1008]),
        new("public static bool M(int[] a) => System.Diagnostics.Contracts.Contract.ForAll(a, x => x > 0);", [Mmo1008], [Mmo1008], [Mmo1008]),
        new("public static bool M() => OperatingSystem.IsBrowser();", [Mmo1008], [Mmo1008], [Mmo1008]),
        new(
            "public static System.Runtime.InteropServices.Architecture M() => System.Runtime.InteropServices.RuntimeInformation.OSArchitecture;",
            [Mmo1008],
            [Mmo1008],
            [Mmo1008]),
        new("public static bool M() => System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported;", [Mmo1008], [Mmo1008], [Mmo1008]),
        new("public static int M() => Environment.ProcessorCount;", [Mmo1008], [Mmo1008], [Mmo1008]),
        new("public static int M() => IntPtr.Size;", [Mmo1008], [Mmo1008], [Mmo1008]),
        new("public static int M() => UIntPtr.Size;", [Mmo1008], [Mmo1008], [Mmo1008]),
        new("public static bool M() => BitConverter.IsLittleEndian;", [Mmo1008], [Mmo1008], [Mmo1008]),
        new("public static bool M() => typeof(int).IsValueType;", [Mmo1008], [Mmo1008], [Mmo1008]),
        new("public static object M() => System.Reflection.Assembly.GetExecutingAssembly();", [Mmo1008], [Mmo1008], [Mmo1008]),
        new("public static T M<T>() where T : new() => Activator.CreateInstance<T>();", [Mmo1008], [Mmo1008], [Mmo1008]),
        new("public static object M(dynamic d) => d.Foo();", [Mmo1008], [Mmo1008], [Mmo1008]),
        new("public static object M(dynamic d) => d.Foo;", [Mmo1008], [Mmo1008], [Mmo1008]),
        new("public static object M(dynamic d) => new List<int>(d);", [Mmo1008], [Mmo1008], [Mmo1008]),
        new("public static object M(dynamic d) => d[0];", [Mmo1008], [Mmo1008], [Mmo1008]),
        new(
            "[System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = \"M\")] public static extern void Call(object o);",
            [Mmo1008],
            [Mmo1008],
            [Mmo1008]),
        new(
            "public static void M(object o) { Call(o); [System.Runtime.CompilerServices.UnsafeAccessor(System.Runtime.CompilerServices.UnsafeAccessorKind.Method, Name = \"M\")] static extern void Call(object o); }",
            [Mmo1008],
            [Mmo1008],
            [Mmo1008]),
        new("public static int M() => System.Runtime.CompilerServices.Unsafe.SizeOf<object>();", [Mmo1008], [Mmo1008], [Mmo1008]),
        new("public static int M() { System.Runtime.CompilerServices.Unsafe.SkipInit(out int value); value = 0; return value; }", [Mmo1008], [Mmo1008], [Mmo1008]),
        new("public static void M(TraceSource t) => t.TraceInformation(\"x\");", [Mmo1008], [Mmo1008], [Mmo1008]),
        new("public static bool M() => Debugger.IsAttached;", [Mmo1008], [Mmo1008], [Mmo1008]),
        new("public static bool M() => AppContext.TryGetSwitch(\"x\", out var b) && b;", [Mmo1008], [Mmo1008], [Mmo1008]),
    ];

    /// <summary>
    /// The samples of <see cref="MMO1006IsNeverExempt"/> with their exact diagnostic IDs: 015's lock and blocking
    /// rows (MMO1006), and one row each that the real exemptions admit (Vector3, Marshal, NativeLibrary), which a
    /// value naming MMO1006 must not admit either.
    /// </summary>
    private static readonly NeverExemptSample[] NeverExemptSamples =
    [
        new("private static readonly object Gate = new(); public static void M() { lock (Gate) { } }", [Mmo1006]),
        new("private static readonly Lock L = new();", [Mmo1006]),
        new("public static void M() => Monitor.Enter(typeof(C));", [Mmo1006]),
        new("public static void M() => Thread.Sleep(1);", [Mmo1006]),
        new("public static void M(Task t) => t.Wait();", [Mmo1006]),
        new("[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.Synchronized)] public static void M() { }", [Mmo1006]),
        new("public static float M(float x) => (new Vector3(x) + Vector3.UnitX).X;", [Mmo1001]),
        new("public static int M() => System.Runtime.InteropServices.Marshal.SizeOf<int>();", [Mmo1008]),
        new("public static bool M(string s) => System.Runtime.InteropServices.NativeLibrary.TryLoad(s, out _);", [Mmo1008]),
    ];

    /// <summary>The wide-lane library of <see cref="WideLanesSource"/>, compiled once and referenced by every row.</summary>
    private static readonly Lazy<MetadataReference> WideLanes = new(CompileWideLanes);

    /// <summary>
    /// Every sample with no property, with each declared exemption, and, for every sample an exemption admits,
    /// with each of <see cref="MismatchedValues"/>, which admit nothing.
    /// </summary>
    public static TheoryData<string?, string, string[], bool> ExemptionRows
    {
        get
        {
            var rows = new TheoryData<string?, string, string[], bool>();
            foreach (var sample in Samples)
            {
                rows.Add(null, sample.Member, sample.WithoutProperty, sample.Generators);
                rows.Add(NumericsExemption, sample.Member, sample.UnderNumerics, sample.Generators);
                rows.Add(InteropExemption, sample.Member, sample.UnderInterop, sample.Generators);
            }

            foreach (var sample in Samples.Where(s => s.IsAdmittedByAnExemption))
            {
                foreach (var value in MismatchedValues)
                {
                    rows.Add(value, sample.Member, sample.WithoutProperty, sample.Generators);
                }
            }

            return rows;
        }
    }

    /// <summary>Each value of <see cref="Mmo1006Values"/> with each of <see cref="NeverExemptSamples"/>.</summary>
    public static TheoryData<string, string, string[]> NeverExemptRows
    {
        get
        {
            var rows = new TheoryData<string, string, string[]>();
            foreach (var value in Mmo1006Values)
            {
                foreach (var sample in NeverExemptSamples)
                {
                    rows.Add(value, sample.Member, sample.Expected);
                }
            }

            return rows;
        }
    }

    /// <summary>
    /// FR-004: with <paramref name="exemption"/> as <see cref="AnalyzerHarness.ExemptionOption"/> (none when null),
    /// the sample compiles (through the interop generators when <paramref name="runInteropGenerators"/> is set) and
    /// its own file reports exactly <paramref name="expected"/>, in report order, every diagnostic at Error, none
    /// suppressed, inside the sample member. The generators' output reports nothing under
    /// <see cref="InteropExemption"/>, and otherwise exactly 015's MMO1008 at each <c>Unsafe.SkipInit</c> call of
    /// <c>JSImports.g.cs</c> and each <c>extern</c> local function of <c>LibraryImports.g.cs</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(ExemptionRows))]
    public async Task DeclaredExemptionAdmitsOnlyItsRuleAndMembers(string? exemption, string member, string[] expected, bool runInteropGenerators)
    {
        var text = AnalyzerHarness.SampleText(member);
        var result = await AnalyzerHarness.AnalyzeSourcesAsync(
            [(AnalyzerHarness.SamplePath, text)],
            references: AnalyzerHarness.References.Add(WideLanes.Value),
            exemption: exemption,
            runInteropGenerators: runInteropGenerators);
        var label = Label(exemption);
        Assert.True(
            result.CompilerErrors.Count == 0,
            $"{label}: the sample must compile:{Environment.NewLine}{AnalyzerHarness.Describe(result.CompilerErrors)}");

        var sampleTree = Assert.Single(result.SourceTrees);
        var memberSpan = new TextSpan(text.IndexOf(member, StringComparison.Ordinal), member.Length);
        var inSample = result.Diagnostics.Where(d => d.Location.SourceTree == sampleTree).ToArray();
        var elsewhere = result.Diagnostics.Where(d => d.Location.SourceTree != sampleTree).ToArray();

        Assert.True(
            expected.SequenceEqual(inSample.Select(d => d.Id)),
            $"{label}: expected [{string.Join(", ", expected)}] in the sample, got:{Environment.NewLine}{AnalyzerHarness.Describe(inSample)}");
        Assert.All(result.Diagnostics, d =>
        {
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.False(d.IsSuppressed, $"{label}: {AnalyzerHarness.Describe(d)} must not be suppressed.");
        });
        Assert.All(
            inSample,
            d => Assert.True(
                memberSpan.Contains(d.Location.SourceSpan),
                $"{label}: {AnalyzerHarness.Describe(d)} lies outside the sample member {memberSpan}."));

        if (runInteropGenerators)
        {
            Assert.Contains(result.GeneratedTrees, tree => IsInteropOutput(tree));
        }

        string[] expectedGenerated = exemption == InteropExemption
            ? []
            : Sites(GeneratedInteropSites(result), Mmo1008);
        Assert.Equal(expectedGenerated, elsewhere.Select(d => Site(d)).ToArray());
    }

    /// <summary>
    /// FR-004 and contracts/engine-adapter.md#analyzer: "MMO1006 (locks) is never exempt". A value naming MMO1006,
    /// alone, with members, or with a real exemption's members, exempts nothing: the sample reports exactly
    /// <paramref name="expected"/>, and exactly what it reports with no property, diagnostic for diagnostic.
    /// </summary>
    [Theory]
    [MemberData(nameof(NeverExemptRows))]
    public async Task MMO1006IsNeverExempt(string exemption, string member, string[] expected)
    {
        var named = await AnalyzerHarness.AnalyzeMemberAsync(member, exemption: exemption);
        var unnamed = await AnalyzerHarness.AnalyzeMemberAsync(member);
        Assert.True(
            named.CompilerErrors.Count == 0 && unnamed.CompilerErrors.Count == 0,
            $"{exemption}: the sample must compile:{Environment.NewLine}{AnalyzerHarness.Describe(named.CompilerErrors.Concat(unnamed.CompilerErrors))}");

        Assert.True(
            expected.SequenceEqual(named.Diagnostics.Select(d => d.Id)),
            $"{exemption}: expected [{string.Join(", ", expected)}], got:{Environment.NewLine}{AnalyzerHarness.Describe(named.Diagnostics)}");
        Assert.All(named.Diagnostics, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.Equal(
            unnamed.Diagnostics.Select(d => AnalyzerHarness.Describe(d)).ToArray(),
            named.Diagnostics.Select(d => AnalyzerHarness.Describe(d)).ToArray());
    }

    /// <summary>
    /// FR-004's "the interop code their generator emits", over a real browser binding and native binding compiled
    /// with unsafe code allowed and the interop generators run (T012a's harness); no row has a compiler error.
    /// Under <see cref="InteropExemption"/>, nothing reports in <c>JSImports.g.cs</c>, <c>LibraryImports.g.cs</c> or the
    /// sample, although the JSImport output calls <c>Unsafe.SkipInit</c>. With no property, MMO1008 reports at every
    /// <c>Unsafe.SkipInit</c> call of <c>JSImports.g.cs</c>, at the generated <c>__PInvoke</c> extern and at each
    /// <c>[JSImport]</c> and <c>[LibraryImport]</c> declaration, and nothing else reports. When the sample's own file
    /// calls <c>Unsafe.SkipInit</c> too (<paramref name="handwrittenSkipInit"/>), that call reports MMO1008 under the
    /// exemption as without it: the admission holds only in the generator's tree.
    /// </summary>
    [Theory]
    [InlineData(InteropExemption, false)]
    [InlineData(null, false)]
    [InlineData(InteropExemption, true)]
    [InlineData(null, true)]
    public async Task InteropGeneratorOutputIsAdmittedOnlyUnderTheExemption(string? exemption, bool handwrittenSkipInit)
    {
        var text = handwrittenSkipInit ? ImportsSource + HandwrittenSkipInitSource : ImportsSource;
        var result = await AnalyzerHarness.AnalyzeSourcesAsync(
            [(AnalyzerHarness.SamplePath, text)],
            options: AnalyzerHarness.SampleOptions.WithAllowUnsafe(true),
            exemption: exemption,
            runInteropGenerators: true);
        var label = Label(exemption);
        Assert.True(
            result.CompilerErrors.Count == 0,
            $"{label}: the bindings must compile:{Environment.NewLine}{AnalyzerHarness.Describe(result.CompilerErrors)}");

        var sample = Assert.Single(result.SourceTrees);
        var jsImports = Assert.Single(result.GeneratedTrees, t => NormalizedPath(t).EndsWith(JSImportsSuffix, StringComparison.Ordinal));
        var libraryImports = Assert.Single(result.GeneratedTrees, t => NormalizedPath(t).EndsWith(LibraryImportsSuffix, StringComparison.Ordinal));

        var generatedSkipInits = SkipInitCalls(result.Compilation, jsImports);
        Assert.True(
            generatedSkipInits.Length > 0,
            $"{label}: the JSImport generator's {jsImports.FilePath} must call {UnsafeType}.SkipInit, or this test admits nothing.");
        var pInvoke = Assert.Single(ExternLocalFunctions(libraryImports));
        Assert.Equal(PInvokeName, pInvoke.Identifier.Text);

        var model = result.Compilation.GetSemanticModel(sample);
        var jsImportDeclarations = DeclarationsWith(model, sample, JSImportAttribute);
        var libraryImportDeclaration = Assert.Single(DeclarationsWith(model, sample, LibraryImportAttribute));
        Assert.Equal(2, jsImportDeclarations.Length);
        var handwritten = SkipInitCalls(result.Compilation, sample);
        Assert.True(
            handwritten.Length == (handwrittenSkipInit ? 1 : 0),
            $"{label}: the sample's own file must call {UnsafeType}.SkipInit {(handwrittenSkipInit ? "once" : "nowhere")}; it does {handwritten.Length} times.");

        var expected = new List<(SyntaxTree Tree, TextSpan Span)>();
        if (exemption is null)
        {
            expected.AddRange(generatedSkipInits.Select(call => (Tree: jsImports, call.Span)));
            expected.Add((Tree: libraryImports, pInvoke.Identifier.Span));
            expected.AddRange(jsImportDeclarations.Select(method => (Tree: sample, method.Identifier.Span)));
            expected.Add((Tree: sample, libraryImportDeclaration.Identifier.Span));
        }

        expected.AddRange(handwritten.Select(call => (Tree: sample, call.Span)));

        Assert.Equal(Sites(expected, Mmo1008), result.Diagnostics.Select(d => Site(d)).ToArray());
    }

    /// <summary>
    /// The sites 015's analyzer reports MMO1008 at in the interop generators' output, which only
    /// <see cref="InteropExemption"/> admits: every <c>Unsafe.SkipInit</c> call of a tree whose path ends
    /// <see cref="JSImportsSuffix"/>, and the identifier of every <c>extern</c> local function of a tree whose path ends
    /// <see cref="LibraryImportsSuffix"/>.
    /// </summary>
    private static List<(SyntaxTree Tree, TextSpan Span)> GeneratedInteropSites(AnalysisResult result)
    {
        var sites = new List<(SyntaxTree Tree, TextSpan Span)>();
        foreach (var tree in result.GeneratedTrees)
        {
            var path = NormalizedPath(tree);
            if (path.EndsWith(JSImportsSuffix, StringComparison.Ordinal))
            {
                sites.AddRange(SkipInitCalls(result.Compilation, tree).Select(call => (Tree: tree, call.Span)));
            }
            else if (path.EndsWith(LibraryImportsSuffix, StringComparison.Ordinal))
            {
                sites.AddRange(ExternLocalFunctions(tree).Select(function => (Tree: tree, function.Identifier.Span)));
            }
        }

        return sites;
    }

    /// <summary>Every invocation in <paramref name="tree"/> that binds to <c>System.Runtime.CompilerServices.Unsafe.SkipInit</c>.</summary>
    private static InvocationExpressionSyntax[] SkipInitCalls(Compilation compilation, SyntaxTree tree)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var model = compilation.GetSemanticModel(tree);
        return
        [
            .. tree.GetRoot(cancellationToken)
                .DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
                .Where(invocation => model.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol { Name: "SkipInit", ContainingType: { } type }
                    && type.ToDisplayString() == UnsafeType),
        ];
    }

    /// <summary>Every local function in <paramref name="tree"/> declared <c>extern</c>.</summary>
    private static LocalFunctionStatementSyntax[] ExternLocalFunctions(SyntaxTree tree) =>
    [
        .. tree.GetRoot(TestContext.Current.CancellationToken)
            .DescendantNodes()
            .OfType<LocalFunctionStatementSyntax>()
            .Where(function => function.Modifiers.Any(SyntaxKind.ExternKeyword)),
    ];

    /// <summary>Every method declaration in <paramref name="tree"/> whose symbol carries the attribute named <paramref name="attribute"/>.</summary>
    private static MethodDeclarationSyntax[] DeclarationsWith(SemanticModel model, SyntaxTree tree, string attribute)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        return
        [
            .. tree.GetRoot(cancellationToken)
                .DescendantNodes()
                .OfType<MethodDeclarationSyntax>()
                .Where(method => model.GetDeclaredSymbol(method, cancellationToken) is { } symbol
                    && symbol.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == attribute)),
        ];
    }

    /// <summary>True for a tree the LibraryImport or JSImport generator wrote.</summary>
    private static bool IsInteropOutput(SyntaxTree tree)
    {
        var path = NormalizedPath(tree);
        return path.EndsWith(JSImportsSuffix, StringComparison.Ordinal) || path.EndsWith(LibraryImportsSuffix, StringComparison.Ordinal);
    }

    /// <summary>
    /// <paramref name="sites"/> as <see cref="Site(Diagnostic)"/> writes a diagnostic with ID <paramref name="id"/>, in
    /// the harness's report order: by tree path (ordinal), then span start.
    /// </summary>
    private static string[] Sites(IEnumerable<(SyntaxTree Tree, TextSpan Span)> sites, string id) =>
    [
        .. sites
            .OrderBy(s => s.Tree.FilePath, StringComparer.Ordinal)
            .ThenBy(s => s.Span.Start)
            .Select(s => Site(s.Tree, s.Span, id)),
    ];

    private static string Site(Diagnostic diagnostic) =>
        Site(diagnostic.Location.SourceTree, diagnostic.Location.SourceSpan, diagnostic.Id);

    private static string Site(SyntaxTree? tree, TextSpan span, string id) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{(tree is null ? "(no tree)" : NormalizedPath(tree))}[{span.Start}..{span.End}): {id}");

    /// <summary>A tree's path with <c>/</c> separators, as the exemption's tree rule reads it.</summary>
    private static string NormalizedPath(SyntaxTree tree) => tree.FilePath.Replace('\\', '/');

    private static string Label(string? exemption) => exemption is null ? "no exemption" : $"exemption '{exemption}'";

    private static MetadataReference CompileWideLanes()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var library = CSharpCompilation.Create(
            "BepuStyle",
            [CSharpSyntaxTree.ParseText(WideLanesSource, AnalyzerHarness.ParseOptions, cancellationToken: cancellationToken)],
            AnalyzerHarness.References,
            AnalyzerHarness.SampleOptions);
        using var image = new MemoryStream();
        var emitted = library.Emit(image, cancellationToken: cancellationToken);
        return emitted.Success
            ? MetadataReference.CreateFromImage(image.ToArray())
            : throw new InvalidOperationException(
                $"The wide-lane library must compile:{Environment.NewLine}{AnalyzerHarness.Describe(emitted.Diagnostics)}");
    }

    /// <summary>
    /// One sample member with its exact diagnostic IDs in the sample file with no property, under
    /// <see cref="NumericsExemption"/> and under <see cref="InteropExemption"/>; <see cref="Generators"/> runs the
    /// interop generators first, for a bodiless <c>[LibraryImport]</c> or <c>[JSImport]</c> partial.
    /// </summary>
    private sealed record Sample(string Member, string[] WithoutProperty, string[] UnderNumerics, string[] UnderInterop, bool Generators = false)
    {
        /// <summary>True when either exemption admits something in the sample, so a mismatched value must not.</summary>
        public bool IsAdmittedByAnExemption =>
            !UnderNumerics.SequenceEqual(WithoutProperty) || !UnderInterop.SequenceEqual(WithoutProperty);
    }

    /// <summary>One sample of <see cref="MMO1006IsNeverExempt"/> with its exact diagnostic IDs.</summary>
    private sealed record NeverExemptSample(string Member, string[] Expected);
}
