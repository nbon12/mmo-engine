using System.Collections.Immutable;
using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace MmoEngine.SimCore.Analyzers.Tests;

/// <summary>
/// The member allowlist of Bepu's adapter's exemption, <c>MMO1001:system-numerics</c> (FR-004,
/// specs/016-vehicle-physics-selection/contracts/engine-adapter.md#analyzer, tasks.md T030). The exemption
/// admits <c>System.Numerics.Vector3</c>, <c>Quaternion</c> and <c>Vector&lt;T&gt;</c> as types wherever they
/// appear, but admits their members only from a fixed list: the data-carrier members and the lane-wise exact
/// arithmetic. Every other member, a later runtime's new one included, still reports under the exemption.
/// Admitting the whole types let an adapter call members whose .NET 10 bodies reach
/// <c>MultiplyAddEstimate</c> (fused on x64 with FMA, unfused on WebAssembly) or platform trigonometry with no
/// diagnostic, because the analyzer sees only the call site.
/// </summary>
/// <remarks>
/// The IL scan (<see cref="EveryAllowlistedMemberIsLaneWiseInTheRunningRuntime"/>) reads every listed member's
/// body in the running <c>System.Private.CoreLib</c>, so a runtime bump that makes a listed member reach a
/// fused, estimated, transcendental, horizontal or float <c>Min</c>/<c>Max</c> operation fails here instead of
/// reopening the hole. The analyzer's own table is read by reflection, so the scan covers exactly what the
/// analyzer admits.
/// </remarks>
public sealed class NumericsAllowlistTests
{
    private const string NumericsExemption = "MMO1001:system-numerics";

    private const string Mmo1001 = "MMO1001";

    private const string Mmo1003 = "MMO1003";

    private const string Vector3Type = "System.Numerics.Vector3";

    private const string QuaternionType = "System.Numerics.Quaternion";

    private const string VectorOfTType = "System.Numerics.Vector`1";

    /// <summary>The contract's allowlist (contracts/engine-adapter.md#analyzer), by member key: type, <c>.</c>, member name.</summary>
    private static readonly string[] ContractAllowlist =
    [
        .. Keys(
            Vector3Type,
            ".ctor", "Create", "X", "Y", "Z", "Zero", "One", "UnitX", "UnitY", "UnitZ", "Item",
            "op_Addition", "op_Subtraction", "op_Multiply", "op_Division", "op_UnaryNegation", "op_UnaryPlus", "op_Equality", "op_Inequality",
            "Add", "Subtract", "Multiply", "Divide", "Negate", "Abs", "SquareRoot"),
        .. Keys(
            QuaternionType,
            ".ctor", "Create", "X", "Y", "Z", "W", "Zero", "Identity", "Item",
            "op_Addition", "op_Subtraction", "op_UnaryNegation", "op_Equality", "op_Inequality",
            "Add", "Subtract", "Negate", "Conjugate"),
        .. Keys(
            VectorOfTType,
            ".ctor", "Zero", "One", "AllBitsSet", "Count", "Item",
            "op_Addition", "op_Subtraction", "op_Multiply", "op_Division", "op_UnaryNegation", "op_UnaryPlus",
            "op_BitwiseAnd", "op_BitwiseOr", "op_ExclusiveOr", "op_OnesComplement", "op_Equality", "op_Inequality"),
    ];

    /// <summary>
    /// The names of callees no listed member may reach: transcendental functions (with CoreLib's
    /// <c>VectorMath</c> spellings, <c>SinSingle</c> and the rest, matched by prefix below).
    /// </summary>
    private static readonly ImmutableHashSet<string> TranscendentalNames = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Sin", "Cos", "Tan", "SinCos", "Asin", "Acos", "Atan", "Atan2", "Sinh", "Cosh", "Tanh", "Asinh", "Acosh", "Atanh",
        "Exp", "Exp2", "Exp10", "ExpM1", "Exp2M1", "Exp10M1", "Log", "Log2", "Log10", "LogP1", "Log2P1", "Log10P1",
        "Pow", "Hypot", "Cbrt", "RootN", "SinPi", "CosPi", "SinCosPi", "TanPi", "AsinPi", "AcosPi", "AtanPi", "Atan2Pi");

    /// <summary>The horizontal reductions, whose summation order a JIT may choose (015 bans <c>Vector128.Sum</c> and <c>Dot</c>).</summary>
    private static readonly ImmutableHashSet<string> HorizontalNames = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Sum", "Dot", "DotProduct", "HorizontalAdd", "HorizontalSubtract", "AddPairwise", "AddPairwiseScalar", "AddAcross");

    /// <summary>The float minimum and maximum family, whose NaN result differs between x64 and WebAssembly (015's MMO1002 table).</summary>
    private static readonly ImmutableHashSet<string> MinMaxNames = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Min", "Max", "Clamp", "MinNative", "MaxNative", "ClampNative", "MinNumber", "MaxNumber",
        "MinMagnitude", "MaxMagnitude", "MinMagnitudeNumber", "MaxMagnitudeNumber", "MinScalar", "MaxScalar");

    private static readonly Lazy<(OpCode[] OneByte, OpCode[] TwoByte)> OpCodeTables = new(BuildOpCodeTables);

    /// <summary>
    /// One sample per group of listed members, with the MMO1001 count it gives with no exemption (015's
    /// analyzer). <see cref="TheAdmittedSamplesExerciseEveryListedMember"/> checks that together they reference
    /// every listed member.
    /// </summary>
    private static readonly (string Member, int Mmo1001WithoutExemption)[] Admitted =
    [
        // Vector3: constructors and Create, the fields, the constants and the indexer.
        ("public static float M(float x) => new Vector3(x, 0f, 0f).Y;", 1),
        ("public static float M(float x) => new Vector3(new ReadOnlySpan<float>([x, x, x])).X;", 1),
        ("public static float M(float x) => Vector3.Create(x).Z;", 1),
        ("public static float M(float x) => Vector3.Create(x, 1f, 2f).X;", 1),
        ("public static float M() => Vector3.Zero.X + Vector3.One.Y + Vector3.UnitX.X + Vector3.UnitY.Y + Vector3.UnitZ.Z;", 5),
        ("public static float M(float x) => new Vector3(x)[1];", 1),
        ("public static float M(float x) { var v = new Vector3(x); v[2] = 1f; return v.Z; }", 3),

        // Vector3: the lane-wise operators and their named forms.
        ("public static float M(float x) => (new Vector3(x) + Vector3.UnitX - Vector3.UnitY).X;", 1),
        ("public static float M(float x) => (new Vector3(x) * Vector3.One * 2f).X + (3f * Vector3.One).Y;", 2),
        ("public static float M(float x) => (new Vector3(x) / Vector3.One / 2f).X;", 1),
        ("public static float M(float x) => (-new Vector3(x)).X + (+new Vector3(x)).Y;", 2),
        ("public static bool M(float x) => new Vector3(x) == Vector3.One || new Vector3(x) != Vector3.Zero;", 2),
        ("public static float M(float x) => Vector3.Add(Vector3.Subtract(new Vector3(x), Vector3.One), Vector3.UnitX).X;", 1),
        ("public static float M(float x) => Vector3.Multiply(Vector3.Multiply(Vector3.Multiply(new Vector3(x), Vector3.One), 2f), 3f).X + Vector3.Multiply(2f, Vector3.One).Y;", 2),
        ("public static float M(float x) => Vector3.Divide(Vector3.Divide(new Vector3(x), Vector3.One), 2f).X;", 1),
        ("public static float M(float x) => Vector3.Negate(Vector3.Abs(Vector3.SquareRoot(new Vector3(x)))).X;", 1),

        // Quaternion: constructors and Create, the fields, the constants and the indexer.
        ("public static float M(float x) => new Quaternion(x, 0f, 0f, 1f).X + new Quaternion(Vector3.UnitY, x).W;", 2),
        ("public static float M(float x) => Quaternion.Create(x, 0f, 0f, 1f).Y + Quaternion.Create(Vector3.UnitY, x).Z;", 2),
        ("public static float M() => Quaternion.Zero.W + Quaternion.Identity.W;", 2),
        ("public static float M(float x) { var q = new Quaternion(x, 0f, 0f, 1f); q[3] = 1f; return q[0]; }", 3),

        // Quaternion: the lane-wise operators and their named forms, and the conjugate.
        ("public static float M(float x) => (new Quaternion(x, 0f, 0f, 1f) + Quaternion.Identity - Quaternion.Zero).W;", 1),
        ("public static float M(float x) => (-new Quaternion(x, 0f, 0f, 1f)).W;", 1),
        ("public static bool M(float x) => new Quaternion(x, 0f, 0f, 1f) == Quaternion.Identity || new Quaternion(x, 0f, 0f, 1f) != Quaternion.Zero;", 2),
        ("public static float M(float x) => Quaternion.Negate(Quaternion.Subtract(Quaternion.Add(new Quaternion(x, 0f, 0f, 1f), Quaternion.Identity), Quaternion.Zero)).W;", 1),
        ("public static float M(float x) => Quaternion.Conjugate(new Quaternion(x, 0f, 0f, 1f)).X;", 1),

        // Vector<T>: constructors, the constants, Count and the indexer, with float and int lanes.
        ("public static float M(float x) => new Vector<float>(x)[0];", 1),
        ("public static float M(float[] a) => new Vector<float>(a)[0] + new Vector<float>(a, 0)[1];", 2),
        ("public static float M(ReadOnlySpan<float> s, Span<float> t, ReadOnlySpan<byte> b) => new Vector<float>(s)[0] + new Vector<float>(t)[0] + new Vector<float>(b)[0];", 3),
        ("public static float M() => Vector<float>.Zero[0] + Vector<float>.One[0] + Vector<int>.AllBitsSet[0];", 3),
        ("public static int M() => Vector<float>.Count;", 1),

        // Vector<T>: the lane-wise operators.
        ("public static float M(float x) => (new Vector<float>(x) + Vector<float>.One - Vector<float>.Zero)[0];", 1),
        ("public static float M(float x) => (new Vector<float>(x) * Vector<float>.One * 2f)[0] + (3f * Vector<float>.One)[0];", 2),
        ("public static float M(float x) => (new Vector<float>(x) / Vector<float>.One / 2f)[0];", 1),
        ("public static float M(float x) => (-new Vector<float>(x))[0] + (+new Vector<float>(x))[0];", 2),
        ("public static int M(int x) => ((new Vector<int>(x) & Vector<int>.One) | (new Vector<int>(x) ^ ~Vector<int>.Zero))[0];", 1),
        ("public static bool M(float x) => new Vector<float>(x) == Vector<float>.One || new Vector<float>(x) != Vector<float>.Zero;", 2),
    ];

    /// <summary>The rows of <see cref="Admitted"/>.</summary>
    public static TheoryData<string, int> AdmittedRows
    {
        get
        {
            var rows = new TheoryData<string, int>();
            foreach (var (member, count) in Admitted)
            {
                rows.Add(member, count);
            }

            return rows;
        }
    }

    /// <summary>
    /// Members the exemption does not admit, each with the expression that uses it and the one rule it reports
    /// at that expression under the exemption: MMO1003 for a member 015 already reports as fused, MMO1001 for
    /// every other one, as without the exemption. They include every member the review measured reaching
    /// <c>MultiplyAddEstimate</c> or platform trigonometry, the horizontal ones, the float minimum and maximum,
    /// the instance <c>Equals</c>, <c>GetHashCode</c> and <c>ToString</c>, a member of an admitted type whose
    /// signature names a banned type, and members of other System.Numerics vector types.
    /// </summary>
    private static readonly (string Member, string Expression, string Rule)[] BannedSamples =
    [
        // Quaternion: the product, the quotient, the interpolations, the angle constructors and the horizontal members.
        Banned("public static float M(float x) => ({0}).W;", "new Quaternion(x, 0f, 0f, 1f) * Quaternion.Identity"),
        Banned("public static float M(float x) => {0}.W;", "Quaternion.Multiply(new Quaternion(x, 0f, 0f, 1f), Quaternion.Identity)"),
        Banned("public static float M(float x) => ({0}).W;", "Quaternion.Identity * x"),
        Banned("public static float M(float x) => {0}.W;", "Quaternion.Multiply(Quaternion.Identity, x)"),
        Banned("public static float M(float x) => {0}.W;", "Quaternion.Concatenate(new Quaternion(x, 0f, 0f, 1f), Quaternion.Identity)"),
        Banned("public static float M(float x) => {0}.W;", "Quaternion.Divide(new Quaternion(x, 0f, 0f, 1f), Quaternion.Identity)"),
        Banned("public static float M(float x) => ({0}).W;", "new Quaternion(x, 0f, 0f, 1f) / Quaternion.Identity"),
        Banned("public static float M(float x) => {0}.W;", "Quaternion.Lerp(Quaternion.Identity, Quaternion.Zero, x)"),
        Banned("public static float M(float x) => {0}.W;", "Quaternion.Slerp(Quaternion.Identity, Quaternion.Zero, x)"),
        Banned("public static float M(float x) => {0}.W;", "Quaternion.CreateFromAxisAngle(Vector3.UnitY, x)"),
        Banned("public static float M(float x) => {0}.W;", "Quaternion.CreateFromYawPitchRoll(x, 0f, 0f)"),
        Banned("public static float M(float x) => {0}.W;", "Quaternion.Normalize(new Quaternion(x, 0f, 0f, 1f))"),
        Banned("public static float M(float x) => {0}.W;", "Quaternion.Inverse(new Quaternion(x, 0f, 0f, 1f))"),
        Banned("public static float M(float x) => {0};", "Quaternion.Dot(new Quaternion(x, 0f, 0f, 1f), Quaternion.Identity)"),
        Banned("public static float M(float x) => {0};", "new Quaternion(x, 0f, 0f, 1f).Length()"),
        Banned("public static bool M(float x) => {0};", "new Quaternion(x, 0f, 0f, 1f).Equals(Quaternion.Identity)"),

        // Vector3: the transforms, the reflection and the interpolations, which reach MultiplyAddEstimate.
        Banned("public static float M(float x) => {0}.X;", "Vector3.Transform(new Vector3(x), Quaternion.Identity)"),
        Banned("public static float M(float x) => {0}.X;", "Vector3.Transform(new Vector3(x), Matrix4x4.Identity)"),
        Banned("public static float M(float x) => {0}.X;", "Vector3.TransformNormal(new Vector3(x), Matrix4x4.Identity)"),
        Banned("public static float M(float x) => {0}.X;", "Vector3.Reflect(new Vector3(x), Vector3.UnitY)"),
        Banned("public static float M(float x) => {0}.X;", "Vector3.Lerp(Vector3.Zero, Vector3.One, x)"),
        Banned("public static float M(float x) => {0}.X;", "Vector3.Lerp(Vector3.Zero, Vector3.One, new Vector3(x))"),

        // Vector3: the platform polynomials.
        Banned("public static float M(float x) => {0}.X;", "Vector3.Sin(new Vector3(x))"),
        Banned("public static float M(float x) => {0}.X;", "Vector3.Cos(new Vector3(x))"),
        Banned("public static float M(float x) => {0}.Sin.X;", "Vector3.SinCos(new Vector3(x))"),
        Banned("public static float M(float x) => {0}.X;", "Vector3.Exp(new Vector3(x))"),
        Banned("public static float M(float x) => {0}.X;", "Vector3.Log(new Vector3(x))"),
        Banned("public static float M(float x) => {0}.X;", "Vector3.Log2(new Vector3(x))"),
        Banned("public static float M(float x) => {0}.X;", "Vector3.Hypot(new Vector3(x), Vector3.One)"),

        // Vector3: the horizontal members, the float minimum and maximum, and the object members.
        Banned("public static float M(float x) => {0};", "Vector3.Dot(new Vector3(x), Vector3.UnitX)"),
        Banned("public static float M(float x) => {0}.X;", "Vector3.Cross(new Vector3(x), Vector3.UnitX)"),
        Banned("public static float M(float x) => {0};", "new Vector3(x).Length()"),
        Banned("public static float M(float x) => {0};", "new Vector3(x).LengthSquared()"),
        Banned("public static float M(float x) => {0}.X;", "Vector3.Normalize(new Vector3(x))"),
        Banned("public static float M(float x) => {0};", "Vector3.Distance(new Vector3(x), Vector3.One)"),
        Banned("public static float M(float x) => {0};", "Vector3.DistanceSquared(new Vector3(x), Vector3.One)"),
        Banned("public static float M(float x) => {0}.X;", "Vector3.Min(new Vector3(x), Vector3.One)"),
        Banned("public static float M(float x) => {0}.X;", "Vector3.Max(new Vector3(x), Vector3.One)"),
        Banned("public static float M(float x) => {0}.X;", "Vector3.Clamp(new Vector3(x), Vector3.Zero, Vector3.One)"),
        Banned("public static bool M(float x) => {0};", "new Vector3(x).Equals(Vector3.One)"),
        Banned("public static int M(float x) => {0};", "new Vector3(x).GetHashCode()"),
        Banned("public static string M(float x) => {0};", "new Vector3(x).ToString()"),

        // 015's fused members stay MMO1003.
        Banned("public static float M(float x) => {0}.X;", "Vector3.FusedMultiplyAdd(new Vector3(x), Vector3.One, Vector3.Zero)", Mmo1003),
        Banned("public static float M(float x) => {0}.X;", "Vector3.MultiplyAddEstimate(new Vector3(x), Vector3.One, Vector3.Zero)", Mmo1003),

        // An admitted member whose signature names a banned type, and Vector<T>'s unlisted members.
        Banned("public static float M(float x) => {0}.Z;", "new Vector3(Vector2.One, x)"),
        Banned("public static int M() => {0}[0];", "Vector<int>.Indices"),
        Banned("public static bool M() => {0};", "Vector<float>.IsSupported"),
        Banned("public static int M(int x) => ({0})[0];", "new Vector<int>(x) << 2"),
        Banned("public static bool M(float x) => {0};", "new Vector<float>(x).Equals(Vector<float>.One)"),
        Banned("public static float M(float x) => {0};", "Vector.Dot(new Vector<float>(x), Vector<float>.One)"),
    ];

    /// <summary>The rows of <see cref="BannedSamples"/>.</summary>
    public static TheoryData<string, string, string> BannedRows
    {
        get
        {
            var rows = new TheoryData<string, string, string>();
            foreach (var (member, expression, rule) in BannedSamples)
            {
                rows.Add(member, expression, rule);
            }

            return rows;
        }
    }

    /// <summary>
    /// The scan's own check (<see cref="TheScanFindsTheMembersTheReviewMeasured"/>): the 19 members whose bodies the
    /// review measured reaching <c>MultiplyAddEstimate</c>, platform trigonometry or polynomials, plus
    /// <c>Vector3.Dot</c> (horizontal) and <c>Vector3.Min</c> (a float minimum), by declaring type, name and
    /// parameter types.
    /// </summary>
    public static TheoryData<string, string, string> MeasuredUnsafeMembers => new()
    {
        { QuaternionType, "op_Multiply", "Quaternion,Quaternion" },
        { QuaternionType, "Concatenate", "Quaternion,Quaternion" },
        { QuaternionType, "op_Division", "Quaternion,Quaternion" },
        { QuaternionType, "Lerp", "Quaternion,Quaternion,Single" },
        { QuaternionType, "Slerp", "Quaternion,Quaternion,Single" },
        { QuaternionType, "CreateFromAxisAngle", "Vector3,Single" },
        { QuaternionType, "CreateFromYawPitchRoll", "Single,Single,Single" },
        { Vector3Type, "Transform", "Vector3,Quaternion" },
        { Vector3Type, "Transform", "Vector3,Matrix4x4" },
        { Vector3Type, "TransformNormal", "Vector3,Matrix4x4" },
        { Vector3Type, "Reflect", "Vector3,Vector3" },
        { Vector3Type, "Lerp", "Vector3,Vector3,Single" },
        { Vector3Type, "Sin", "Vector3" },
        { Vector3Type, "Cos", "Vector3" },
        { Vector3Type, "SinCos", "Vector3" },
        { Vector3Type, "Exp", "Vector3" },
        { Vector3Type, "Log", "Vector3" },
        { Vector3Type, "Log2", "Vector3" },
        { Vector3Type, "Hypot", "Vector3,Vector3" },
        { Vector3Type, "Dot", "Vector3,Vector3" },
        { Vector3Type, "Min", "Vector3,Vector3" },
    };

    /// <summary>
    /// FR-004 and contracts/engine-adapter.md#analyzer: the analyzer's table of admitted members is exactly the
    /// contract's list, entry for entry, so neither can widen without the other.
    /// </summary>
    [Fact]
    public void TheAnalyzersAllowlistIsTheContractsTable()
    {
        var table = AnalyzerAllowlist();
        var missing = ContractAllowlist.Except(table, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var extra = table.Except(ContractAllowlist, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        Assert.True(
            missing.Length == 0 && extra.Length == 0,
            $"Tables.SystemNumericsAdmittedMembers must be the contract's list; missing [{string.Join(", ", missing)}], not in the contract [{string.Join(", ", extra)}]");
        Assert.Equal(ContractAllowlist.Length, table.Count);
    }

    /// <summary>
    /// The allowlist admits under the exemption: a sample that uses only listed members of the three types reports
    /// nothing with <c>MMO1001:system-numerics</c>, and exactly <paramref name="mmo1001WithoutExemption"/>
    /// MMO1001 diagnostics, and nothing else, with no exemption (015's analyzer).
    /// </summary>
    [Theory]
    [MemberData(nameof(AdmittedRows))]
    public async Task AListedMemberReportsNothingUnderTheExemption(string member, int mmo1001WithoutExemption)
    {
        var admitted = await AnalyzerHarness.AnalyzeMemberAsync(member, exemption: NumericsExemption);
        var unexempt = await AnalyzerHarness.AnalyzeMemberAsync(member);
        Assert.True(
            admitted.CompilerErrors.Count == 0,
            $"the sample must compile:{Environment.NewLine}{AnalyzerHarness.Describe(admitted.CompilerErrors)}");

        Assert.True(
            admitted.Diagnostics.Count == 0,
            $"under {NumericsExemption} the sample must report nothing, got:{Environment.NewLine}{AnalyzerHarness.Describe(admitted.Diagnostics)}");
        Assert.True(
            Enumerable.Repeat(Mmo1001, mmo1001WithoutExemption).SequenceEqual(unexempt.Diagnostics.Select(d => d.Id)),
            $"with no exemption the sample must report {mmo1001WithoutExemption} x {Mmo1001}, got:{Environment.NewLine}{AnalyzerHarness.Describe(unexempt.Diagnostics)}");
    }

    /// <summary>
    /// The admitted samples reference every listed member at least once, so <see cref="AListedMemberReportsNothingUnderTheExemption"/>
    /// shows each entry admitted (the analyzer's match, not only the table's text).
    /// </summary>
    [Fact]
    public async Task TheAdmittedSamplesExerciseEveryListedMember()
    {
        var referenced = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (member, _) in Admitted)
        {
            var result = await AnalyzerHarness.AnalyzeMemberAsync(member, exemption: NumericsExemption);
            Assert.True(
                result.CompilerErrors.Count == 0,
                $"{member}: the sample must compile:{Environment.NewLine}{AnalyzerHarness.Describe(result.CompilerErrors)}");
            referenced.UnionWith(ReferencedNumericsMembers(result));
        }

        var unexercised = ContractAllowlist.Where(key => !referenced.Contains(key)).ToArray();
        Assert.True(
            unexercised.Length == 0,
            $"no admitted sample references [{string.Join(", ", unexercised)}]");
    }

    /// <summary>
    /// Every other member still reports under the exemption: the sample reports exactly one diagnostic with
    /// <c>MMO1001:system-numerics</c>, <paramref name="rule"/>, located at <paramref name="expression"/>, the use of
    /// the unlisted member. The listed members around it (the constructors, the constants, the fields) report
    /// nothing.
    /// </summary>
    [Theory]
    [MemberData(nameof(BannedRows))]
    public async Task EveryOtherMemberStillReportsUnderTheExemption(string member, string expression, string rule)
    {
        var result = await AnalyzerHarness.AnalyzeMemberAsync(member, exemption: NumericsExemption);
        Assert.True(
            result.CompilerErrors.Count == 0,
            $"the sample must compile:{Environment.NewLine}{AnalyzerHarness.Describe(result.CompilerErrors)}");

        var text = result.Tree.GetText(TestContext.Current.CancellationToken).ToString();
        var start = text.IndexOf(expression, result.MemberSpan.Start, StringComparison.Ordinal);
        Assert.True(start >= 0, $"the sample does not contain '{expression}'");
        var expected = new TextSpan(start, expression.Length);

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.True(
            diagnostic.Id == rule && diagnostic.Location.SourceSpan == expected && diagnostic.Severity == DiagnosticSeverity.Error,
            $"under {NumericsExemption} '{expression}' must report {rule} at {expected}, got {AnalyzerHarness.Describe(diagnostic)}");
    }

    /// <summary>
    /// The IL scan: every public member of <c>Vector3</c>, <c>Quaternion</c> and <c>Vector&lt;T&gt;</c> in the
    /// running runtime that the analyzer's table admits (every overload of a listed name) reaches no fused or
    /// estimated operation (<c>FusedMultiply*</c>, any <c>*Estimate*</c>, the X86 <c>Fma</c> classes, the
    /// <c>Reciprocal*</c> intrinsics), no transcendental function, no horizontal reduction and no float
    /// minimum or maximum, through the System.Numerics, System.Runtime.Intrinsics and math-type callees it
    /// calls. Every table entry names at least one public member of the running runtime.
    /// </summary>
    [Fact]
    public void EveryAllowlistedMemberIsLaneWiseInTheRunningRuntime()
    {
        var table = AnalyzerAllowlist();
        var matched = new HashSet<string>(StringComparer.Ordinal);
        var problems = new List<string>();
        foreach (var type in new[] { typeof(Vector3), typeof(Quaternion), typeof(Vector<>) })
        {
            foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                var key = type.FullName + "." + member.Name;
                if (!table.Contains(key))
                {
                    continue;
                }

                matched.Add(key);
                foreach (var body in Bodies(member))
                {
                    if (Reaches(body) is { } path)
                    {
                        problems.Add($"{Describe(body)} reaches {path}");
                    }
                }
            }
        }

        var unmatched = table.Where(key => !matched.Contains(key)).Order(StringComparer.Ordinal).ToArray();
        Assert.True(unmatched.Length == 0, $"these table entries name no public member of the running runtime: [{string.Join(", ", unmatched)}]");
        Assert.True(
            problems.Count == 0,
            $"{problems.Count} allowlisted members are not lane-wise in .NET {Environment.Version}:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
    }

    /// <summary>
    /// The scan is not vacuous: each member the review measured reaching <c>MultiplyAddEstimate</c>, platform
    /// trigonometry or polynomials, plus a horizontal and a minimum member, is found by the same scan.
    /// </summary>
    [Theory]
    [MemberData(nameof(MeasuredUnsafeMembers))]
    public void TheScanFindsTheMembersTheReviewMeasured(string typeName, string name, string parameters)
    {
        var type = typeName == Vector3Type ? typeof(Vector3) : typeof(Quaternion);
        var method = Assert.Single(
            type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly),
            m => m.Name == name && string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name)) == parameters);
        Assert.True(Reaches(method) is not null, $"the scan finds nothing banned in {Describe(method)}, which the review measured reaching a banned operation");
    }

    // ------------------------------------------------------------ the analyzer's table

    /// <summary><c>Tables.SystemNumericsAdmittedMembers</c>, read from the analyzer assembly.</summary>
    private static ImmutableHashSet<string> AnalyzerAllowlist()
    {
        var tables = typeof(DeterminismAnalyzer).Assembly.GetType("MmoEngine.SimCore.Analyzers.Tables", throwOnError: true)!;
        var field = tables.GetField("SystemNumericsAdmittedMembers", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(field);
        return Assert.IsType<ImmutableHashSet<string>>(field.GetValue(null));
    }

    private static IEnumerable<string> Keys(string type, params string[] members) => members.Select(member => type + "." + member);

    private static (string Member, string Expression, string Rule) Banned(string member, string expression, string rule = Mmo1001) =>
        (member.Replace("{0}", expression, StringComparison.Ordinal), expression, rule);

    /// <summary>
    /// The member keys of every member of the three types the sample references (fields, properties, methods,
    /// constructors and user-defined operators), in the analyzer's key format.
    /// </summary>
    private static IEnumerable<string> ReferencedNumericsMembers(SampleResult result)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var model = result.Compilation.GetSemanticModel(result.Tree);
        var keys = new List<string>();
        foreach (var node in result.Tree.GetRoot(cancellationToken).DescendantNodes(result.MemberSpan))
        {
            ISymbol? member = model.GetOperation(node, cancellationToken) switch
            {
                IInvocationOperation invocation => invocation.TargetMethod,
                IPropertyReferenceOperation property => property.Property,
                IFieldReferenceOperation field => field.Field,
                IObjectCreationOperation creation => creation.Constructor,
                IBinaryOperation binary => binary.OperatorMethod,
                IUnaryOperation unary => unary.OperatorMethod,
                _ => null,
            };
            if (member?.ContainingType is { } type)
            {
                var definition = type.OriginalDefinition;
                var typeName = definition.ContainingNamespace.ToDisplayString() + "." + definition.MetadataName;
                if (typeName is Vector3Type or QuaternionType or VectorOfTType)
                {
                    keys.Add(typeName + "." + member.OriginalDefinition.MetadataName);
                }
            }
        }

        return keys;
    }

    // ------------------------------------------------------------ the IL scan

    /// <summary>The method bodies behind a member: a method or constructor itself, a property's accessors; a field has none.</summary>
    private static IEnumerable<MethodBase> Bodies(MemberInfo member) => member switch
    {
        MethodBase method => [method],
        PropertyInfo property => new MethodBase?[] { property.GetMethod, property.SetMethod }.OfType<MethodBase>(),
        _ => [],
    };

    /// <summary>
    /// The call path to the first banned callee <paramref name="root"/> reaches, or null. The scan follows every
    /// <c>call</c>, <c>callvirt</c>, <c>newobj</c>, <c>ldftn</c> and <c>ldvirtftn</c> into CoreLib methods of
    /// System.Numerics, System.Runtime.Intrinsics and the math types, and checks every callee's name; a
    /// <c>calli</c> or a token it cannot resolve fails the scan, so nothing is skipped silently.
    /// </summary>
    private static string? Reaches(MethodBase root)
    {
        var seen = new HashSet<MethodBase> { root };
        var pending = new Stack<(MethodBase Method, string Path)>();
        pending.Push((root, Describe(root)));
        while (pending.Count > 0)
        {
            var (method, path) = pending.Pop();
            foreach (var callee in Callees(method))
            {
                if (callee is null)
                {
                    return path + " -> an indirect call or an unresolvable token";
                }

                var calleePath = path + " -> " + Describe(callee);
                if (BannedCallee(callee) is { } reason)
                {
                    return calleePath + " (" + reason + ")";
                }

                if (IsFollowed(callee) && seen.Add(callee))
                {
                    pending.Push((callee, calleePath));
                }
            }
        }

        return null;
    }

    /// <summary>Why <paramref name="callee"/> is banned for a listed member, or null.</summary>
    private static string? BannedCallee(MethodBase callee)
    {
        var name = callee.Name;
        var typeName = callee.DeclaringType?.FullName ?? string.Empty;
        if (name.StartsWith("FusedMultiply", StringComparison.Ordinal)
            || name.Contains("Estimate", StringComparison.Ordinal)
            || typeName.StartsWith("System.Runtime.Intrinsics.X86.Fma", StringComparison.Ordinal)
            || name.StartsWith("Reciprocal", StringComparison.Ordinal))
        {
            return "fused or estimated";
        }

        if (TranscendentalNames.Contains(name)
            || (name.EndsWith("Single", StringComparison.Ordinal) && TranscendentalNames.Contains(name[..^"Single".Length]))
            || (name.EndsWith("Double", StringComparison.Ordinal) && TranscendentalNames.Contains(name[..^"Double".Length])))
        {
            return "transcendental";
        }

        if (HorizontalNames.Contains(name))
        {
            return "horizontal";
        }

        return MinMaxNames.Contains(name) ? "float minimum or maximum" : null;
    }

    /// <summary>True for a CoreLib method of System.Numerics, System.Runtime.Intrinsics or a math type, whose body the scan reads too.</summary>
    private static bool IsFollowed(MethodBase method)
    {
        if (method.DeclaringType is not { } type || type.Assembly != typeof(object).Assembly)
        {
            return false;
        }

        var ns = type.Namespace ?? string.Empty;
        return ns.StartsWith("System.Numerics", StringComparison.Ordinal)
            || ns.StartsWith("System.Runtime.Intrinsics", StringComparison.Ordinal)
            || type == typeof(Math)
            || type == typeof(MathF)
            || type == typeof(float)
            || type == typeof(double)
            || type == typeof(Half);
    }

    /// <summary>
    /// The methods <paramref name="method"/>'s IL calls or loads, resolved in its generic context; null for a
    /// <c>calli</c> or a token that does not resolve. A method with no IL body has no callee.
    /// </summary>
    private static IEnumerable<MethodBase?> Callees(MethodBase method)
    {
        var il = method.GetMethodBody()?.GetILAsByteArray();
        if (il is null)
        {
            yield break;
        }

        var (oneByte, twoByte) = OpCodeTables.Value;
        var typeArguments = method.DeclaringType is { IsGenericType: true } declaring ? declaring.GetGenericArguments() : null;
        var methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;
        var offset = 0;
        while (offset < il.Length)
        {
            OpCode opCode;
            if (il[offset] == 0xFE)
            {
                opCode = twoByte[il[offset + 1]];
                offset += 2;
            }
            else
            {
                opCode = oneByte[il[offset]];
                offset += 1;
            }

            if (opCode == OpCodes.Calli)
            {
                yield return null;
            }

            if (opCode.OperandType == OperandType.InlineMethod)
            {
                yield return Resolve(method.Module, BitConverter.ToInt32(il, offset), typeArguments, methodArguments);
            }

            offset += OperandLength(opCode.OperandType, il, offset);
        }
    }

    private static MethodBase? Resolve(Module module, int token, Type[]? typeArguments, Type[]? methodArguments)
    {
        try
        {
            return module.ResolveMethod(token, typeArguments, methodArguments);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static int OperandLength(OperandType operandType, byte[] il, int offset) => operandType switch
    {
        OperandType.InlineNone => 0,
        OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
        OperandType.InlineVar => 2,
        OperandType.InlineI8 or OperandType.InlineR => 8,
        OperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, offset)),
        _ => 4,
    };

    private static (OpCode[] OneByte, OpCode[] TwoByte) BuildOpCodeTables()
    {
        var oneByte = new OpCode[0x100];
        var twoByte = new OpCode[0x100];
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var opCode = (OpCode)field.GetValue(null)!;
            var value = unchecked((ushort)opCode.Value);
            if (opCode.Size == 1)
            {
                oneByte[value] = opCode;
            }
            else
            {
                twoByte[value & 0xFF] = opCode;
            }
        }

        return (oneByte, twoByte);
    }

    private static string Describe(MethodBase method) =>
        $"{method.DeclaringType?.Name}.{method.Name}({string.Join(",", method.GetParameters().Select(p => p.ParameterType.Name))})";
}
