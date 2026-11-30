using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace MmoEngine.SimCore.Analyzers;

/// <summary>
/// The data behind the determinism rules, per
/// specs/015-shared-simulation-core/contracts/analyzer-rules.md#allowlists-and-tables. Types are keyed
/// by their original definition's metadata name (<c>Namespace.Type`1+Nested</c>), members by that name
/// plus <c>.</c> and the member's metadata name, and single overloads by their documentation comment ID.
/// The tables live in the analyzer's source and every set is built once, so the core cannot widen its
/// own rules; <c>TableTests.EveryContractTableEntryIsEnforced</c> pins every entry.
/// </summary>
internal static class Tables
{
    // ---- MMO1001: vector and SIMD types -------------------------------------------------------

    /// <summary>The System.Numerics vector, quaternion, matrix and plane types, banned wherever they appear.</summary>
    public static readonly ImmutableHashSet<string> NumericsVectorTypes = Set(
        "System.Numerics.Vector`1",
        "System.Numerics.Vector",
        "System.Numerics.Vector2",
        "System.Numerics.Vector3",
        "System.Numerics.Vector4",
        "System.Numerics.Quaternion",
        "System.Numerics.Matrix3x2",
        "System.Numerics.Matrix4x4",
        "System.Numerics.Plane");

    /// <summary>The prefix of every type in System.Runtime.Intrinsics and its sub-namespaces (the ISA classes).</summary>
    public const string IntrinsicsPrefix = "System.Runtime.Intrinsics.";

    /// <summary>The static <c>Vector128</c> class, whose allowlisted members are lane-wise.</summary>
    public const string Vector128 = "System.Runtime.Intrinsics.Vector128";

    /// <summary><c>Vector128&lt;T&gt;</c>, allowed only with element type <c>float</c>.</summary>
    public const string Vector128OfT = "System.Runtime.Intrinsics.Vector128`1";

    /// <summary>
    /// The lane-wise <c>Vector128</c> and <c>Vector128&lt;T&gt;</c> members (contracts/analyzer-rules.md#vector128-allowlist-mmo1001).
    /// Everything else on these types, and every other type in System.Runtime.Intrinsics, is MMO1001.
    /// </summary>
    public static readonly ImmutableHashSet<string> Vector128Allowlist = Members(
            [Vector128],
            "Create",
            "CreateScalar",
            "Add",
            "Subtract",
            "Multiply",
            "Divide",
            "Negate",
            "Sqrt",
            "Abs",
            "BitwiseAnd",
            "BitwiseOr",
            "Xor",
            "AndNot",
            "OnesComplement",
            "ConditionalSelect",
            "Equals",
            "LessThan",
            "LessThanOrEqual",
            "GreaterThan",
            "GreaterThanOrEqual",
            "GetElement",
            "WithElement",
            "ToScalar",
            "CopyTo")
        .Union(Members(
            [Vector128OfT],
            "Zero",
            "One",
            "AllBitsSet",
            "Count",
            "Item",
            "op_Addition",
            "op_Subtraction",
            "op_Multiply",
            "op_Division",
            "op_UnaryNegation",
            "op_UnaryPlus",
            "op_BitwiseAnd",
            "op_BitwiseOr",
            "op_ExclusiveOr",
            "op_OnesComplement",
            "op_Equality",
            "op_Inequality"));

    // ---- MMO1003: fused multiply-add ----------------------------------------------------------

    /// <summary>The name prefix of a fused member on any type (<c>FusedMultiplyAdd</c> and its relatives).</summary>
    public const string FusedPrefix = "FusedMultiply";

    /// <summary>The other fused member names, on any type.</summary>
    public static readonly ImmutableHashSet<string> FusedMembers = Set("MultiplyAddEstimate");

    /// <summary>The x86 FMA intrinsics classes, every member of which is MMO1003.</summary>
    public static readonly ImmutableHashSet<string> FmaTypes = Set(
        "System.Runtime.Intrinsics.X86.Fma",
        "System.Runtime.Intrinsics.X86.Fma+X64");

    // ---- MMO1002: platform math ---------------------------------------------------------------

    /// <summary>The math host types whose static methods are MMO1002 unless allowlisted.</summary>
    public static readonly ImmutableHashSet<string> MathHostTypes = Set(
        "System.Math",
        "System.MathF",
        "System.Single",
        "System.Double",
        "System.Half",
        "System.Runtime.InteropServices.NFloat");

    /// <summary>The namespace of the generic-math interfaces, whose static members are math hosts too (<c>T.Cos(x)</c>).</summary>
    public const string GenericMathNamespace = "System.Numerics";

    /// <summary>The generic-math <c>%</c> operator's interface, whose <c>op_Modulus</c> a type parameter's <c>%</c> and <c>%=</c> call.</summary>
    public const string ModulusOperatorsInterface = "System.Numerics.IModulusOperators`3";

    /// <summary>
    /// The generic-math interface no floating-point type implements: a type parameter constrained to it
    /// is never bound to a float, so its <c>%</c> and an integer <c>Create*</c> from it are allowed.
    /// </summary>
    public const string BinaryIntegerInterface = "System.Numerics.IBinaryInteger`1";

    /// <summary>The exact or correctly rounded members, and the bit and exponent operations, allowed with <c>float</c> operands.</summary>
    public static readonly ImmutableHashSet<string> FloatOperandMath = Members(
        ["System.Math", "System.MathF", "System.Single"],
        "Sqrt",
        "Abs",
        "CopySign",
        "Floor",
        "Ceiling",
        "Truncate",
        "BitIncrement",
        "BitDecrement",
        "ScaleB",
        "ILogB");

    /// <summary>
    /// The two allowed <c>Round</c> overloads (ties to even, or an explicit <see cref="MidpointRounding"/>),
    /// by documentation comment ID, so <c>Round(x, digits)</c> is not allowed. <c>System.Math</c> has no
    /// <c>float</c> <c>Round</c>.
    /// </summary>
    public static readonly ImmutableHashSet<string> RoundOverloads = Set(
        "M:System.MathF.Round(System.Single)",
        "M:System.MathF.Round(System.Single,System.MidpointRounding)",
        "M:System.Single.Round(System.Single)",
        "M:System.Single.Round(System.Single,System.MidpointRounding)");

    /// <summary>The host of the <c>float.Is*</c> predicates, every one of which is allowed.</summary>
    public const string PredicateHost = "System.Single";

    /// <summary>The name prefix of the <c>float.Is*</c> predicates (<c>IsNaN</c>, <c>IsFinite</c> and the rest).</summary>
    public const string PredicatePrefix = "Is";

    /// <summary>The <c>System.Math</c> members allowed with integer operands, everywhere.</summary>
    public static readonly ImmutableHashSet<string> IntegerOperandMath = Members(
        ["System.Math"],
        "Min",
        "Max",
        "Abs",
        "Clamp",
        "BigMul",
        "DivRem");

    /// <summary>The float members allowed only inside <see cref="SimMathType"/>.</summary>
    public static readonly ImmutableHashSet<string> SimMathOnlyMath = Members(
        ["System.Math", "System.Single"],
        "Clamp");

    /// <summary>The core's own math class, the one place a float <c>Clamp</c> is allowed.</summary>
    public const string SimMathType = "MmoEngine.SimCore.Math.SimMath";

    /// <summary>
    /// What MMO1002's message offers instead of a banned member, by member name
    /// (contracts/analyzer-rules.md#replacement-map-mmo1002-messages). A member that is not here gets
    /// <see cref="MathFallback"/>.
    /// </summary>
    public static readonly ImmutableDictionary<string, string> MathReplacements = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Sin"] = "'SimMath.Sin'",
        ["Cos"] = "'SimMath.Cos'",
        ["Tan"] = "'SimMath.Tan'",
        ["SinCos"] = "'SimMath.SinCos'",
        ["Asin"] = "'SimMath.Asin'",
        ["Acos"] = "'SimMath.Acos'",
        ["Atan"] = "'SimMath.Atan'",
        ["Atan2"] = "'SimMath.Atan2'",
        ["SinPi"] = "'SimMath.SinCosBinaryAngle' for binary angles",
        ["CosPi"] = "'SimMath.SinCosBinaryAngle' for binary angles",
        ["SinCosPi"] = "'SimMath.SinCosBinaryAngle' for binary angles",
        ["Min"] = "'SimMath.Min'",
        ["MinMagnitude"] = "'SimMath.Min'",
        ["MinNumber"] = "'SimMath.Min'",
        ["Max"] = "'SimMath.Max'",
        ["MaxMagnitude"] = "'SimMath.Max'",
        ["MaxNumber"] = "'SimMath.Max'",
        ["Clamp"] = "'SimMath.Clamp'",
        ["ReciprocalEstimate"] = "'1f / x'",
        ["ReciprocalSqrtEstimate"] = "'1f / SimMath.Sqrt(x)'",
        ["Round"] = "'MathF.Round(x)' on a scaled value, or 'SimMath.RoundToInt'",
        ["Lerp"] = "'a + ((b - a) * t)' written as separate float operations",
        ["DegreesToRadians"] = "a multiplication by a float constant",
        ["RadiansToDegrees"] = "a multiplication by a float constant",
    }.ToImmutableDictionary(StringComparer.Ordinal);

    /// <summary>MMO1002's replacement for every other banned member, and for float <c>%</c> and <c>%=</c>.</summary>
    public const string MathFallback = "scalar float arithmetic, or add a core function with a documented error bound";

    // ---- MMO1004: hash-ordered collections ----------------------------------------------------

    /// <summary>
    /// The hash-ordered collections (contracts/analyzer-rules.md#hash-ordered-collections-mmo1004). A
    /// class deriving from one of the classes is hash-ordered too; an interface counts only as the
    /// static type itself, so <c>SortedDictionary</c>, which implements <c>IDictionary</c>, is not.
    /// </summary>
    public static readonly ImmutableHashSet<string> HashOrderedTypes = Set(
        "System.Collections.Generic.Dictionary`2",
        "System.Collections.Generic.Dictionary`2+KeyCollection",
        "System.Collections.Generic.Dictionary`2+ValueCollection",
        "System.Collections.Generic.HashSet`1",
        "System.Collections.Hashtable",
        "System.Collections.Concurrent.ConcurrentDictionary`2",
        "System.Collections.Concurrent.ConcurrentBag`1",
        "System.Collections.Immutable.ImmutableDictionary`2",
        "System.Collections.Immutable.ImmutableDictionary`2+Builder",
        "System.Collections.Immutable.ImmutableHashSet`1",
        "System.Collections.Immutable.ImmutableHashSet`1+Builder",
        "System.Collections.Frozen.FrozenDictionary`2",
        "System.Collections.Frozen.FrozenSet`1",
        "System.Collections.ObjectModel.ReadOnlyDictionary`2",
        "System.Collections.ObjectModel.ReadOnlyDictionary`2+KeyCollection",
        "System.Collections.ObjectModel.ReadOnlyDictionary`2+ValueCollection",
        "System.Collections.Specialized.HybridDictionary",
        "System.Collections.Specialized.StringDictionary",
        "System.Runtime.CompilerServices.ConditionalWeakTable`2",
        "System.Collections.Generic.IDictionary`2",
        "System.Collections.Generic.IReadOnlyDictionary`2",
        "System.Collections.Generic.ISet`1",
        "System.Collections.Generic.IReadOnlySet`1",
        "System.Collections.IDictionary");

    /// <summary>The instance methods of a hash-ordered collection that enumerate it or copy it out in hash order.</summary>
    public static readonly ImmutableHashSet<string> EnumeratingMethods = Set("GetEnumerator", "CopyTo", "ToArray");

    /// <summary>
    /// The views of a hash-ordered collection (<c>Keys</c>, <c>Values</c>, and <c>FrozenSet&lt;T&gt;.Items</c>,
    /// an array in hash order), reported only when their own type is not hash-ordered.
    /// </summary>
    public static readonly ImmutableHashSet<string> EnumeratingProperties = Set("Keys", "Values", "Items");

    /// <summary>
    /// The set operations that take another collection and whose result does not depend on its order.
    /// A hash-ordered collection passed to one of them, declared on a listed type, is not enumerated in
    /// a way the step can observe (contracts/analyzer-rules.md#hash-ordered-collections-mmo1004).
    /// </summary>
    public static readonly ImmutableHashSet<string> OrderInsensitiveSinkMethods = Set(
        "UnionWith",
        "IntersectWith",
        "ExceptWith",
        "SymmetricExceptWith",
        "SetEquals",
        "Overlaps",
        "IsSubsetOf",
        "IsSupersetOf",
        "IsProperSubsetOf",
        "IsProperSupersetOf",
        "Union",
        "Intersect",
        "Except",
        "SymmetricExcept");

    // ---- MMO1005: ambient time, randomness and hash seeds -------------------------------------

    /// <summary>
    /// The clocks, timers, random sources and per-process hash seeds every member and constructor of
    /// which is MMO1005 (contracts/analyzer-rules.md#ambient-time-randomness-and-hash-seeds-mmo1005).
    /// A class derived from one counts too.
    /// </summary>
    public static readonly ImmutableHashSet<string> AmbientTypes = Set(
        "System.Diagnostics.Stopwatch",
        "System.TimeProvider",
        "System.Random",
        "System.Security.Cryptography.RandomNumberGenerator",
        "System.HashCode",
        "System.Threading.Timer",
        "System.Threading.PeriodicTimer",
        "System.Timers.Timer");

    /// <summary>
    /// The single members that read a clock, draw a random value or hash with a per-process seed.
    /// <c>object.GetHashCode</c> and <c>ValueType.GetHashCode</c> are here because Roslyn binds a
    /// <c>GetHashCode</c> call to the receiver type's own override when it has one, so a call that still
    /// targets one of these two is on a type that does not override it. The <c>ValueTuple</c> overrides
    /// of two to eight elements combine their elements through <c>HashCode</c>, so <c>(1, 2).GetHashCode()</c>
    /// differs between processes [measured]; the one-element override returns its element's own hash.
    /// </summary>
    public static readonly ImmutableHashSet<string> AmbientMembers = Set(
        "System.DateTime.Now",
        "System.DateTime.UtcNow",
        "System.DateTime.Today",
        "System.DateTimeOffset.Now",
        "System.DateTimeOffset.UtcNow",
        "System.Environment.TickCount",
        "System.Environment.TickCount64",
        "System.Guid.NewGuid",
        "System.Guid.CreateVersion7",
        "System.String.GetHashCode",
        "System.Object.GetHashCode",
        "System.ValueType.GetHashCode",
        "System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode",
        "System.ValueTuple`2.GetHashCode",
        "System.ValueTuple`3.GetHashCode",
        "System.ValueTuple`4.GetHashCode",
        "System.ValueTuple`5.GetHashCode",
        "System.ValueTuple`6.GetHashCode",
        "System.ValueTuple`7.GetHashCode",
        "System.ValueTuple`8.GetHashCode",
        "System.Threading.Tasks.Task.Delay");

    // ---- MMO1006: locks and blocking ----------------------------------------------------------

    /// <summary>
    /// The locks, wait handles, spin primitives, blocking collections, parallel loops and PLINQ every
    /// use and declaration of which is MMO1006 (contracts/analyzer-rules.md#locks-and-blocking-mmo1006).
    /// A class derived from one counts too, so the non-generic PLINQ <c>ParallelQuery</c> also covers
    /// <c>ParallelQuery&lt;T&gt;</c> and <c>OrderedParallelQuery&lt;T&gt;</c>.
    /// </summary>
    public static readonly ImmutableHashSet<string> BlockingTypes = Set(
        "System.Threading.Monitor",
        "System.Threading.Lock",
        "System.Threading.Mutex",
        "System.Threading.Semaphore",
        "System.Threading.SemaphoreSlim",
        "System.Threading.ReaderWriterLock",
        "System.Threading.ReaderWriterLockSlim",
        "System.Threading.SpinLock",
        "System.Threading.SpinWait",
        "System.Threading.ManualResetEvent",
        "System.Threading.ManualResetEventSlim",
        "System.Threading.AutoResetEvent",
        "System.Threading.EventWaitHandle",
        "System.Threading.WaitHandle",
        "System.Threading.CountdownEvent",
        "System.Threading.Barrier",
        "System.Collections.Concurrent.BlockingCollection`1",
        "System.Threading.Tasks.Parallel",
        "System.Linq.ParallelEnumerable",
        "System.Linq.ParallelQuery");

    /// <summary>The single members that block: thread sleeps and joins, task waits and results, and every awaiter's <c>GetResult</c>.</summary>
    public static readonly ImmutableHashSet<string> BlockingMembers = Set(
        "System.Threading.Thread.Sleep",
        "System.Threading.Thread.Join",
        "System.Threading.Thread.SpinWait",
        "System.Threading.Thread.Yield",
        "System.Threading.Tasks.Task.Wait",
        "System.Threading.Tasks.Task.WaitAll",
        "System.Threading.Tasks.Task.WaitAny",
        "System.Threading.Tasks.Task.RunSynchronously",
        "System.Threading.Tasks.Task`1.Result",
        "System.Threading.Tasks.ValueTask`1.Result",
        "System.Runtime.CompilerServices.TaskAwaiter.GetResult",
        "System.Runtime.CompilerServices.TaskAwaiter`1.GetResult",
        "System.Runtime.CompilerServices.ValueTaskAwaiter.GetResult",
        "System.Runtime.CompilerServices.ValueTaskAwaiter`1.GetResult",
        "System.Runtime.CompilerServices.ConfiguredTaskAwaitable+ConfiguredTaskAwaiter.GetResult",
        "System.Runtime.CompilerServices.ConfiguredTaskAwaitable`1+ConfiguredTaskAwaiter.GetResult",
        "System.Runtime.CompilerServices.ConfiguredValueTaskAwaitable+ConfiguredValueTaskAwaiter.GetResult",
        "System.Runtime.CompilerServices.ConfiguredValueTaskAwaitable`1+ConfiguredValueTaskAwaiter.GetResult");

    // ---- MMO1007: numeric types ---------------------------------------------------------------

    /// <summary>
    /// The numeric types the core may not declare or compute in, besides <c>double</c>, <c>nint</c>
    /// and <c>nuint</c>, which are matched by their special type
    /// (contracts/analyzer-rules.md#numeric-types-mmo1007).
    /// </summary>
    public static readonly ImmutableHashSet<string> BannedNumericTypes = Set(
        "System.Half",
        "System.Runtime.InteropServices.NFloat");

    // ---- MMO1008: platform queries, conditional compilation and reflection --------------------

    /// <summary>
    /// The types every member of which is MMO1008: <c>Debug</c> and <c>Trace</c>; <c>Contract</c>, whose
    /// members either drop out of builds without <c>CONTRACTS_FULL</c> or need a build-time rewriter;
    /// <c>Debugger</c>; the platform and runtime queries, <c>AppContext</c>'s switches and data among
    /// them; <c>Environment</c> (except its two clocks, which are MMO1005); <c>System.Type</c>;
    /// <c>Activator</c>; the native-code routes <c>NativeLibrary</c> and <c>Marshal</c>; and
    /// <c>Unsafe</c>, whose <c>SizeOf</c> and byte offsets depend on the pointer size. A call to any
    /// other <c>[Conditional]</c> method is MMO1008 by its attribute.
    /// </summary>
    public static readonly ImmutableHashSet<string> PlatformPathTypes = Set(
        "System.Diagnostics.Debug",
        "System.Diagnostics.Trace",
        "System.Diagnostics.Contracts.Contract",
        "System.Diagnostics.Debugger",
        "System.AppContext",
        "System.OperatingSystem",
        "System.Runtime.InteropServices.RuntimeInformation",
        "System.Runtime.CompilerServices.RuntimeFeature",
        "System.Environment",
        "System.Type",
        "System.Activator",
        "System.Runtime.InteropServices.NativeLibrary",
        "System.Runtime.InteropServices.Marshal",
        "System.Runtime.CompilerServices.Unsafe");

    /// <summary>The prefix of every type in System.Reflection and its sub-namespaces, every member of which is MMO1008.</summary>
    public const string ReflectionPrefix = "System.Reflection.";

    /// <summary>The single members that ask which platform the build runs on.</summary>
    public static readonly ImmutableHashSet<string> PlatformPathMembers = Set(
        "System.IntPtr.Size",
        "System.UIntPtr.Size",
        "System.BitConverter.IsLittleEndian");

    /// <summary>The <see cref="PlatformPathTypes"/> members that are clocks, which MMO1005 reports instead.</summary>
    public static readonly ImmutableHashSet<string> PlatformPathExemptions = Set(
        "System.Environment.TickCount",
        "System.Environment.TickCount64");

    /// <summary>
    /// The attributes whose declarations are MMO1008: a call that some builds drop, an accessor that
    /// reaches private members, and a source-generated P/Invoke or JavaScript import, whose partial
    /// declaration is not <c>extern</c> (016 added <c>[JSImport]</c>, FR-004; the core declares none).
    /// Every <c>extern</c> declaration (<c>[DllImport]</c>, <c>InternalCall</c>, <c>[UnsafeAccessor]</c>)
    /// is MMO1008 by itself. A call to a <c>[Conditional]</c> method another assembly declares is MMO1008
    /// too (<see cref="ConditionalAttribute"/>).
    /// </summary>
    public static readonly ImmutableHashSet<string> PlatformPathAttributes = Set(
        ConditionalAttribute,
        "System.Runtime.CompilerServices.UnsafeAccessorAttribute",
        LibraryImportAttribute,
        JSImportAttribute);

    /// <summary>The source-generated P/Invoke's attribute, MMO1008 unless <see cref="InteropExemption"/> admits it.</summary>
    public const string LibraryImportAttribute = "System.Runtime.InteropServices.LibraryImportAttribute";

    /// <summary>The source-generated JavaScript import's attribute, MMO1008 unless <see cref="InteropExemption"/> admits it.</summary>
    public const string JSImportAttribute = "System.Runtime.InteropServices.JavaScript.JSImportAttribute";

    /// <summary>
    /// The attribute whose methods some builds drop at every call. A call to one, or to an override of
    /// one, which C# makes conditional without the attribute, is MMO1008 when another assembly declares
    /// it; a call to one this compilation declares is covered by that declaration's own diagnostic.
    /// </summary>
    public const string ConditionalAttribute = "System.Diagnostics.ConditionalAttribute";

    // ---- Per-assembly exemptions (016, FR-004) ------------------------------------------------

    /// <summary>
    /// The global analyzer option an adapter project's <c>&lt;MmoDeterminismExemption&gt;</c> becomes
    /// through its <c>&lt;CompilerVisibleProperty Include="MmoDeterminismExemption" /&gt;</c> item
    /// (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#analyzer). Only
    /// <see cref="SystemNumericsExemption"/> and <see cref="InteropExemption"/>, matched exactly, admit
    /// anything; any other value, one naming MMO1006 among them, admits nothing.
    /// </summary>
    public const string ExemptionOption = "build_property.MmoDeterminismExemption";

    /// <summary>
    /// Bepu's adapter's exemption: MMO1001 for <see cref="SystemNumericsAdmittedTypes"/> as types, and for
    /// their <see cref="SystemNumericsAdmittedMembers"/> only.
    /// </summary>
    public const string SystemNumericsExemption = "MMO1001:system-numerics";

    /// <summary>
    /// Rapier's and Jolt's adapters' exemption: MMO1008 for the native-interop members only, every
    /// <c>extern</c> declaration but an <c>[UnsafeAccessor]</c> one, <see cref="InteropAdmittedAttributes"/>,
    /// <see cref="InteropAdmittedTypes"/>, and <see cref="InteropGeneratorMembers"/> in the JSImport
    /// generator's own tree (<see cref="JSImportGeneratorTreeSuffix"/>).
    /// </summary>
    public const string InteropExemption = "MMO1008:interop";

    /// <summary>
    /// The System.Numerics vector types Bepu's API and callbacks use, which <see cref="SystemNumericsExemption"/>
    /// admits as types wherever they appear (a signature, a local, a field, a type argument, a
    /// <c>default</c> or a <c>typeof</c>), so the <c>Vector&lt;T&gt;</c> lanes of BepuUtilities' wide types
    /// (<c>Vector3Wide</c>, <c>QuaternionWide</c>, <c>BodyVelocityWide</c>) are admitted too. Their own
    /// members are admitted only when listed in <see cref="SystemNumericsAdmittedMembers"/>. The wide types
    /// are not MMO1001 types themselves, and every other <see cref="NumericsVectorTypes"/> entry and every
    /// System.Runtime.Intrinsics member stays MMO1001.
    /// </summary>
    public static readonly ImmutableHashSet<string> SystemNumericsAdmittedTypes = Set(
        "System.Numerics.Vector3",
        "System.Numerics.Quaternion",
        "System.Numerics.Vector`1");

    /// <summary>
    /// The members of <see cref="SystemNumericsAdmittedTypes"/> that <see cref="SystemNumericsExemption"/>
    /// admits, by <see cref="MemberKey"/>, every overload included: the data-carrier members (constructors,
    /// <c>Create</c>, the component fields, the constant properties and the indexer) and the lane-wise exact
    /// arithmetic, mirroring the Vector128 allowlist (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#analyzer).
    /// Every other member of these types stays MMO1001 under the exemption, as without it. That includes
    /// the horizontal ones (<c>Dot</c>, <c>Length</c>, <c>Normalize</c>, <c>Distance</c>, <c>Cross</c>), the
    /// float <c>Min</c>, <c>Max</c> and <c>Clamp</c>, the ones whose .NET 10 bodies reach
    /// <c>MultiplyAddEstimate</c> (<c>Quaternion</c>'s quaternion product, <c>Concatenate</c>, <c>Divide</c>
    /// and <c>Lerp</c>; <c>Vector3.Transform</c>, <c>TransformNormal</c>, <c>Reflect</c> and <c>Lerp</c>), the
    /// ones that reach platform trigonometry or polynomials (<c>Slerp</c>, <c>CreateFromAxisAngle</c>,
    /// <c>CreateFromYawPitchRoll</c>, <c>Vector3.Sin</c>, <c>Cos</c>, <c>SinCos</c>, <c>Exp</c>, <c>Log</c>,
    /// <c>Log2</c>, <c>Hypot</c>), and the instance <c>Equals</c>, <c>GetHashCode</c> and <c>ToString</c>.
    /// <c>Quaternion</c>'s <c>*</c> and <c>Multiply</c> are not listed at all, because their quaternion
    /// overloads reach <c>MultiplyAddEstimate</c>. <c>Vector&lt;T&gt;.Count</c> is listed because Bepu's
    /// vector pin fixes it at 4 in every build (research R8). <c>NumericsAllowlistTests</c> scans each listed
    /// member's body in the running runtime and fails if it reaches a fused, estimated, transcendental,
    /// horizontal or float <c>Min</c>/<c>Max</c> operation.
    /// </summary>
    public static readonly ImmutableHashSet<string> SystemNumericsAdmittedMembers = Members(
            ["System.Numerics.Vector3"],
            ".ctor",
            "Create",
            "X",
            "Y",
            "Z",
            "Zero",
            "One",
            "UnitX",
            "UnitY",
            "UnitZ",
            "Item",
            "op_Addition",
            "op_Subtraction",
            "op_Multiply",
            "op_Division",
            "op_UnaryNegation",
            "op_UnaryPlus",
            "op_Equality",
            "op_Inequality",
            "Add",
            "Subtract",
            "Multiply",
            "Divide",
            "Negate",
            "Abs",
            "SquareRoot")
        .Union(Members(
            ["System.Numerics.Quaternion"],
            ".ctor",
            "Create",
            "X",
            "Y",
            "Z",
            "W",
            "Zero",
            "Identity",
            "Item",
            "op_Addition",
            "op_Subtraction",
            "op_UnaryNegation",
            "op_Equality",
            "op_Inequality",
            "Add",
            "Subtract",
            "Negate",
            "Conjugate"))
        .Union(Members(
            ["System.Numerics.Vector`1"],
            ".ctor",
            "Zero",
            "One",
            "AllBitsSet",
            "Count",
            "Item",
            "op_Addition",
            "op_Subtraction",
            "op_Multiply",
            "op_Division",
            "op_UnaryNegation",
            "op_UnaryPlus",
            "op_BitwiseAnd",
            "op_BitwiseOr",
            "op_ExclusiveOr",
            "op_OnesComplement",
            "op_Equality",
            "op_Inequality"));

    /// <summary>The native-code routes of <see cref="PlatformPathTypes"/> every member of which <see cref="InteropExemption"/> admits.</summary>
    public static readonly ImmutableHashSet<string> InteropAdmittedTypes = Set(
        "System.Runtime.InteropServices.NativeLibrary",
        "System.Runtime.InteropServices.Marshal");

    /// <summary>The <see cref="PlatformPathAttributes"/> whose declarations <see cref="InteropExemption"/> admits.</summary>
    public static readonly ImmutableHashSet<string> InteropAdmittedAttributes = Set(LibraryImportAttribute, JSImportAttribute);

    /// <summary>
    /// The <c>Unsafe</c> members the JSImport generator's output calls, which <see cref="InteropExemption"/>
    /// admits only in the tree whose path ends <see cref="JSImportGeneratorTreeSuffix"/>; every other
    /// <c>Unsafe</c> member, and these in any other tree, stays MMO1008.
    /// </summary>
    public static readonly ImmutableHashSet<string> InteropGeneratorMembers = Set("System.Runtime.CompilerServices.Unsafe.SkipInit");

    /// <summary>
    /// The end of the path Roslyn gives the JSImport generator's output tree, with <c>/</c> separators: the
    /// generator's assembly, then its type and the hint name (<c>…/Microsoft.Interop.JavaScript.JSImportGenerator/JSImports.g.cs</c>).
    /// </summary>
    public const string JSImportGeneratorTreeSuffix = "Microsoft.Interop.JavaScript.JSImportGenerator/JSImports.g.cs";

    // ---- MMO1009: float-to-integer and ulong-to-float conversions -----------------------------

    /// <summary>
    /// The <c>MmoEngine.SimCore.Math.SimMath</c> methods in whose bodies a float-to-integer conversion
    /// is allowed, because they saturate first, by documentation comment ID: another overload, and a
    /// local function or lambda inside them, which has no ID, are not exempt.
    /// </summary>
    public static readonly ImmutableHashSet<string> SimMathIntegerHelpers = Set(
        "M:MmoEngine.SimCore.Math.SimMath.FloorToInt(System.Single)",
        "M:MmoEngine.SimCore.Math.SimMath.RoundToInt(System.Single)",
        "M:MmoEngine.SimCore.Math.SimMath.TruncateToInt(System.Single)");

    /// <summary><c>System.Convert</c>, every member of which is MMO1009.</summary>
    public const string ConvertType = "System.Convert";

    /// <summary>The span types a collection expression can target, whose element type is their one type argument.</summary>
    public static readonly ImmutableHashSet<string> SpanTypes = Set("System.Span`1", "System.ReadOnlySpan`1");

    /// <summary>The 128-bit integer types, which a float conversion reaches through a user-defined operator.</summary>
    public static readonly ImmutableHashSet<string> WideIntegerTypes = Set("System.Int128", "System.UInt128");

    /// <summary>
    /// The <c>Create*</c> methods of the integer types, MMO1009 when their <c>TOther</c> is one of
    /// <see cref="FloatingPointTypes"/>, or a type parameter not constrained to
    /// <see cref="BinaryIntegerInterface"/>: CoreLib implements them with the raw conversion.
    /// </summary>
    public static readonly ImmutableHashSet<string> IntegerCreateMethods = Members(
        [
            "System.SByte",
            "System.Byte",
            "System.Int16",
            "System.UInt16",
            "System.Int32",
            "System.UInt32",
            "System.Int64",
            "System.UInt64",
            "System.Char",
            "System.Int128",
            "System.UInt128",
        ],
        "CreateTruncating",
        "CreateSaturating",
        "CreateChecked");

    /// <summary>The floating-point types an integer <c>Create*</c> may not convert from.</summary>
    public static readonly ImmutableHashSet<string> FloatingPointTypes = Set(
        "System.Single",
        "System.Double",
        "System.Half",
        "System.Runtime.InteropServices.NFloat");

    /// <summary>MMO1009's <c>{1}</c> for a float-to-integer or float-to-enum conversion, an integer <c>Create*</c> from a float, or <c>System.Convert</c>.</summary>
    public const string FloatToIntegerReason =
        "converts a floating-point value to an integer, which gives different results between builds for NaN and out-of-range values; use 'SimMath.FloorToInt', 'SimMath.RoundToInt' or 'SimMath.TruncateToInt', which saturate first";

    /// <summary>MMO1009's <c>{1}</c> for a <c>ulong</c>-to-<c>float</c> conversion.</summary>
    public const string UlongToFloatReason =
        "converts a 'ulong' to 'float', which the WebAssembly build rounds through 'double' and so can differ by one ulp; narrow it to 'uint' or 'long' first";

    // ---- Matching -----------------------------------------------------------------------------

    /// <summary>
    /// The metadata name of <paramref name="type"/>'s original definition: <c>Namespace.Type`1</c>, with
    /// <c>+</c> before each nested type's name (<c>System.Collections.Generic.Dictionary`2+KeyCollection</c>).
    /// </summary>
    public static string FullName(INamedTypeSymbol type)
    {
        var definition = type.OriginalDefinition;
        if (definition.ContainingType is { } outer)
        {
            return FullName(outer) + "+" + definition.MetadataName;
        }

        var ns = definition.ContainingNamespace;
        return ns is null || ns.IsGlobalNamespace ? definition.MetadataName : ns.ToDisplayString() + "." + definition.MetadataName;
    }

    /// <summary>The table key of a member: its containing type's <see cref="FullName"/>, <c>.</c> and the member's metadata name.</summary>
    public static string MemberKey(ISymbol member) =>
        member.ContainingType is { } type ? FullName(type) + "." + member.OriginalDefinition.MetadataName : member.MetadataName;

    private static ImmutableHashSet<string> Set(params string[] items) => ImmutableHashSet.Create(StringComparer.Ordinal, items);

    private static ImmutableHashSet<string> Members(string[] types, params string[] members) =>
        ImmutableHashSet.CreateRange(StringComparer.Ordinal, types.SelectMany(type => members.Select(member => type + "." + member)));
}
