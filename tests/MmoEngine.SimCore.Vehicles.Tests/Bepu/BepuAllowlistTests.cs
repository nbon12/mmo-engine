using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Bepu;

namespace MmoEngine.SimCore.Vehicles.Tests.Bepu;

/// <summary>
/// Bepu's member allowlist (specs/016-vehicle-physics-selection/research.md R7; contracts/engine-adapter.md#adapters:
/// "Bepu's adapter passes angles only as vectors and quaternions and references only the Bepu members on its
/// committed allowlist"). MMO1001's exemption cannot see into Bepu's internals, so the adapter assembly's own
/// metadata is held to a committed list of every Bepu type and member it may reference, and the list may not hold
/// the members research R7 bans: the constraints that call <c>MathHelper.FastReciprocal</c> and
/// <c>FastReciprocalSquareRoot</c> (SSE <c>rcpps</c>/<c>rsqrtps</c> on x64, whose bits differ by CPU vendor), and the
/// BepuUtilities helpers that call <c>Math.Sin</c>, <c>Cos</c>, <c>Tan</c> or <c>Acos</c> in double.
/// </summary>
/// <remarks>
/// <para>
/// The list is <c>tests/MmoEngine.SimCore.Vehicles.Tests/Bepu/bepu-allowlist.txt</c> (committed with the adapter,
/// tasks.md T075), read-only through <see cref="RepoPaths"/>. One entry per line; a line that is empty after trimming,
/// or whose first non-blank character is <c>#</c>, is a comment. An entry is either a type, <c>&lt;type&gt;</c>, which
/// the adapter may name, or a member, <c>&lt;type&gt;::&lt;member&gt;</c>, which admits every overload of that member
/// on that type, every generic instantiation of either, and the type itself. A type is written as its metadata full
/// name: its namespace, <c>.</c> and its name with any generic arity suffix (<c>BepuPhysics.Simulation</c>,
/// <c>BepuUtilities.Memory.Buffer`1</c>), a nested type as its declaring type's name, <c>+</c> and its own. A member is
/// written as its metadata name (<c>.ctor</c>, <c>Create</c>,
/// <c>get_Bodies</c>, <c>set_MaximumSwingAngle</c>, <c>op_Implicit</c>, or a field's name). An entry with any other
/// shape fails the test that reads the list, naming its line.
/// </para>
/// <para>
/// The adapter is the built <c>MmoEngine.SimCore.Vehicles.Bepu.dll</c> the tests run against, located through
/// <see cref="BepuEngineFactory"/>, and read, never loaded for execution, with <c>System.Reflection.Metadata</c>: a
/// Bepu reference is a type reference whose resolution scope, through any declaring types, is the
/// <c>BepuPhysics</c> or <c>BepuUtilities</c> assembly reference, and a member reference whose parent is such a
/// type, directly or through a type specification (a generic instantiation, an array or a pointer of it). The
/// banned names are checked against Bepu's own assemblies, the <c>BepuPhysics.dll</c> and <c>BepuUtilities.dll</c>
/// next to the tests (T002's pinned 2.5.0-beta.33), so a ban that names nothing real fails.
/// </para>
/// </remarks>
public sealed class BepuAllowlistTests
{
    private const string BepuPhysics = "BepuPhysics";

    private const string BepuUtilities = "BepuUtilities";

    /// <summary>The namespace of the banned constraints.</summary>
    private const string ConstraintsNamespace = "BepuPhysics.Constraints";

    /// <summary>
    /// Research R7's banned constraints, by name in <see cref="ConstraintsNamespace"/>. Each one's companion types
    /// (its <c>PrestepData</c>, <c>Functions</c> and <c>TypeProcessor</c>, whose names start with the same stem) are
    /// banned with it, so the stems are what an entry's type name may not start with.
    /// </summary>
    private static readonly (string Type, string Stem)[] BannedConstraints =
    [
        ("CenterDistanceConstraint", "CenterDistance"),
        ("CenterDistanceLimit", "CenterDistanceLimit"),
        ("AreaConstraint", "AreaConstraint"),
        ("VolumeConstraint", "VolumeConstraint"),
    ];

    /// <summary>
    /// Research R7's banned BepuUtilities helpers and the <c>SwingLimit.MaximumSwingAngle</c> setter: (the declaring
    /// type's full name, the member's metadata name). <c>CreateFromYawPitchRoll</c>, <c>Slerp</c> and
    /// <c>GetAngleFromQuaternion</c> are banned on every type, the others on their own type.
    /// </summary>
    private static readonly (string Type, string Member, bool AnyType)[] BannedMembers =
    [
        ("BepuUtilities.Matrix3x3", "CreateFromAxisAngle", false),
        ("BepuUtilities.Matrix", "CreateFromAxisAngle", false),
        ("BepuUtilities.QuaternionEx", "CreateFromAxisAngle", false),
        ("BepuUtilities.QuaternionEx", "CreateFromYawPitchRoll", true),
        ("BepuUtilities.QuaternionEx", "Slerp", true),
        ("BepuUtilities.QuaternionEx", "GetAngleFromQuaternion", true),
        ("BepuPhysics.Constraints.SwingLimit", "set_MaximumSwingAngle", false),
    ];

    /// <summary>
    /// Research R7: Given the built Bepu adapter (its project's own build output, the assembly the tests load by full
    /// name), When its metadata's type and member references are read, Then it references Bepu (so the check is not vacuous), every Bepu type it references is on
    /// <c>bepu-allowlist.txt</c> (as a type or as the type of a member entry), every Bepu member it references is on
    /// the list as <c>&lt;type&gt;::&lt;member&gt;</c>, and none of them is banned. A failure lists every reference
    /// missing from the list.
    /// </summary>
    [Fact]
    public void TheAdapterReferencesOnlyAllowlistedBepuMembers()
    {
        var allowlist = Allowlist.Read();
        // The adapter project's own build output, not the copy beside the tests: coverlet.collector instruments that one
        // in place when the tests run with coverage, so it is not the adapter that ships (tasks.md T133a).
        var adapter = RepoPaths.BuildOutput("MmoEngine.SimCore.Vehicles.Bepu", "MmoEngine.SimCore.Vehicles.Bepu.dll");
        Assert.Equal(typeof(BepuEngineFactory).Assembly.FullName, AssemblyName.GetAssemblyName(adapter).FullName);

        var references = BepuReferences(adapter);

        Assert.True(references.Members.Count > 0, $"{adapter} references no Bepu member; the adapter steps BepuPhysics, so its metadata was not read.");
        var missingTypes = references.Types.Where(t => !allowlist.AdmitsType(t)).Order(StringComparer.Ordinal).ToArray();
        var missingMembers = references.Members.Where(m => !allowlist.Members.Contains(m)).Order(StringComparer.Ordinal).ToArray();
        Assert.True(
            missingTypes.Length == 0 && missingMembers.Length == 0,
            $"The Bepu adapter references Bepu types and members that bepu-allowlist.txt does not list:{Environment.NewLine}"
            + string.Join(Environment.NewLine, missingTypes.Select(t => $"  type {t}").Concat(missingMembers.Select(m => $"  member {m}"))));
        var banned = references.Types.Where(IsBannedType).Select(t => $"type {t}")
            .Concat(references.Members.Where(IsBannedMember).Select(m => $"member {m}"))
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.True(banned.Length == 0, $"The Bepu adapter references banned Bepu members (research R7):{Environment.NewLine}{string.Join(Environment.NewLine, banned)}");
    }

    /// <summary>
    /// Research R7: Given <c>bepu-allowlist.txt</c>, Then it lists no banned constraint or companion type
    /// (<c>CenterDistanceConstraint</c>, <c>CenterDistanceLimit</c>, <c>AreaConstraint</c>, <c>VolumeConstraint</c>),
    /// as a type or through any member of one, and no banned member (<c>Matrix3x3.CreateFromAxisAngle</c>,
    /// <c>Matrix.CreateFromAxisAngle</c>, <c>QuaternionEx.CreateFromAxisAngle</c>, <c>CreateFromYawPitchRoll</c>,
    /// <c>Slerp</c>, <c>GetAngleFromQuaternion</c>, the <c>SwingLimit.MaximumSwingAngle</c> setter); and each banned
    /// name is a real type or method of the pinned Bepu assemblies, so no ban is a misspelling that bans nothing.
    /// </summary>
    [Fact]
    public void BannedMembersAreNotOnTheList()
    {
        var allowlist = Allowlist.Read();
        Assert.NotEmpty(allowlist.Lines);

        var listed = allowlist.Lines
            .Where(line => IsBannedType(line.Type) || (line.Member is { } member && IsBannedMember($"{line.Type}::{member}")))
            .Select(line => $"line {line.Number}: {line.Text}")
            .ToArray();
        Assert.True(listed.Length == 0, $"bepu-allowlist.txt lists banned Bepu members (research R7):{Environment.NewLine}{string.Join(Environment.NewLine, listed)}");

        var definitions = BepuDefinitions();
        Assert.All(BannedConstraints, banned => Assert.True(
            definitions.ContainsKey($"{ConstraintsNamespace}.{banned.Type}"),
            $"The banned constraint {ConstraintsNamespace}.{banned.Type} is not a type of {BepuPhysics}.dll or {BepuUtilities}.dll."));
        Assert.All(BannedMembers, banned => Assert.True(
            definitions.TryGetValue(banned.Type, out var methods) && methods.Contains(banned.Member),
            $"The banned member {banned.Type}::{banned.Member} is not a method of {BepuPhysics}.dll or {BepuUtilities}.dll."));
    }

    /// <summary>Whether a Bepu type's full name is a banned constraint or one of its companion types.</summary>
    private static bool IsBannedType(string type)
    {
        var (space, name) = Split(type);
        return space == ConstraintsNamespace && BannedConstraints.Any(b => name.StartsWith(b.Stem, StringComparison.Ordinal));
    }

    /// <summary>Whether <c>&lt;type&gt;::&lt;member&gt;</c> is a banned member, or a member of a banned type.</summary>
    private static bool IsBannedMember(string entry)
    {
        var separator = entry.IndexOf("::", StringComparison.Ordinal);
        var type = entry[..separator];
        var member = entry[(separator + 2)..];
        return IsBannedType(type)
            || BannedMembers.Any(b => b.Member == member && (b.AnyType || b.Type == type));
    }

    /// <summary>A type's namespace and its name within it (a nested type's name keeps its declaring types).</summary>
    private static (string Namespace, string Name) Split(string type)
    {
        var outermost = type.Split('+')[0];
        var dot = outermost.LastIndexOf('.');
        return dot < 0 ? (string.Empty, type) : (type[..dot], type[(dot + 1)..]);
    }

    /// <summary>
    /// The Bepu types and members the assembly at <paramref name="path"/> references, read from its metadata:
    /// every type reference into <c>BepuPhysics</c> or <c>BepuUtilities</c>, and every member reference whose parent
    /// is one, as <c>&lt;type&gt;::&lt;member&gt;</c>.
    /// </summary>
    private static (HashSet<string> Types, HashSet<string> Members) BepuReferences(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var portable = new PEReader(file);
        var metadata = portable.GetMetadataReader();
        var types = new HashSet<string>(StringComparer.Ordinal);
        foreach (var handle in metadata.TypeReferences)
        {
            if (BepuType(metadata, handle) is { } type)
            {
                types.Add(type);
            }
        }

        var members = new HashSet<string>(StringComparer.Ordinal);
        foreach (var handle in metadata.MemberReferences)
        {
            var member = metadata.GetMemberReference(handle);
            var parent = member.Parent.Kind switch
            {
                HandleKind.TypeReference => BepuType(metadata, (TypeReferenceHandle)member.Parent),
                HandleKind.TypeSpecification => metadata.GetTypeSpecification((TypeSpecificationHandle)member.Parent).DecodeSignature(BepuTypeProvider.Instance, metadata),
                _ => null,
            };
            if (parent is not null)
            {
                members.Add($"{parent}::{metadata.GetString(member.Name)}");
            }
        }

        return (types, members);
    }

    /// <summary>
    /// A type reference's full name when it resolves, through any declaring types, to the <c>BepuPhysics</c> or
    /// <c>BepuUtilities</c> assembly reference; null for any other type.
    /// </summary>
    private static string? BepuType(MetadataReader metadata, TypeReferenceHandle handle)
    {
        var reference = metadata.GetTypeReference(handle);
        var name = metadata.GetString(reference.Name);
        switch (reference.ResolutionScope.Kind)
        {
            case HandleKind.TypeReference:
                return BepuType(metadata, (TypeReferenceHandle)reference.ResolutionScope) is { } declaring ? $"{declaring}+{name}" : null;
            case HandleKind.AssemblyReference:
                var assembly = metadata.GetString(metadata.GetAssemblyReference((AssemblyReferenceHandle)reference.ResolutionScope).Name);
                if (assembly is not (BepuPhysics or BepuUtilities))
                {
                    return null;
                }

                var space = metadata.GetString(reference.Namespace);
                return space.Length == 0 ? name : $"{space}.{name}";
            default:
                return null;
        }
    }

    /// <summary>
    /// Every type defined in Bepu's pinned assemblies next to the tests, by full name, with the names of its methods.
    /// </summary>
    private static Dictionary<string, HashSet<string>> BepuDefinitions()
    {
        var definitions = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var assembly in new[] { BepuPhysics, BepuUtilities })
        {
            var path = Path.Combine(AppContext.BaseDirectory, assembly + ".dll");
            Assert.True(File.Exists(path), $"{path} should be copied next to the tests with the adapter.");
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var portable = new PEReader(file);
            var metadata = portable.GetMetadataReader();
            foreach (var handle in metadata.TypeDefinitions)
            {
                var name = DefinitionName(metadata, handle);
                if (!definitions.TryGetValue(name, out var methods))
                {
                    methods = new HashSet<string>(StringComparer.Ordinal);
                    definitions.Add(name, methods);
                }

                foreach (var method in metadata.GetTypeDefinition(handle).GetMethods())
                {
                    methods.Add(metadata.GetString(metadata.GetMethodDefinition(method).Name));
                }
            }
        }

        return definitions;
    }

    /// <summary>A type definition's full name; a nested type's is its declaring type's name, <c>+</c> and its own.</summary>
    private static string DefinitionName(MetadataReader metadata, TypeDefinitionHandle handle)
    {
        var definition = metadata.GetTypeDefinition(handle);
        var name = metadata.GetString(definition.Name);
        var declaring = definition.GetDeclaringType();
        if (!declaring.IsNil)
        {
            return $"{DefinitionName(metadata, declaring)}+{name}";
        }

        var space = metadata.GetString(definition.Namespace);
        return space.Length == 0 ? name : $"{space}.{name}";
    }

    /// <summary>
    /// Decodes a type specification to the Bepu type it is built on: a generic instantiation's generic type, an
    /// array's, pointer's or by-reference type's element type, and a modified type's unmodified type; null when that
    /// type is not Bepu's (a primitive, a generic parameter, a function pointer or a type of another assembly).
    /// </summary>
    private sealed class BepuTypeProvider : ISignatureTypeProvider<string?, MetadataReader>
    {
        public static readonly BepuTypeProvider Instance = new();

        public string? GetArrayType(string? elementType, ArrayShape shape) => elementType;

        public string? GetByReferenceType(string? elementType) => elementType;

        public string? GetFunctionPointerType(MethodSignature<string?> signature) => null;

        public string? GetGenericInstantiation(string? genericType, ImmutableArray<string?> typeArguments) => genericType;

        public string? GetGenericMethodParameter(MetadataReader genericContext, int index) => null;

        public string? GetGenericTypeParameter(MetadataReader genericContext, int index) => null;

        public string? GetModifiedType(string? modifier, string? unmodifiedType, bool isRequired) => unmodifiedType;

        public string? GetPinnedType(string? elementType) => elementType;

        public string? GetPointerType(string? elementType) => elementType;

        public string? GetPrimitiveType(PrimitiveTypeCode typeCode) => null;

        public string? GetSZArrayType(string? elementType) => elementType;

        public string? GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => null;

        public string? GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => BepuType(reader, handle);

        public string? GetTypeFromSpecification(MetadataReader reader, MetadataReader genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
            reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
    }

    /// <summary>One entry of the list: its line number (from 1), its text, its type and, for a member entry, the member.</summary>
    private sealed record Entry(int Number, string Text, string Type, string? Member);

    /// <summary>The committed allowlist, parsed.</summary>
    private sealed class Allowlist
    {
        private Allowlist(IReadOnlyList<Entry> lines)
        {
            Lines = lines;
            Types = lines.Select(l => l.Type).ToHashSet(StringComparer.Ordinal);
            Members = lines.Where(l => l.Member is not null).Select(l => $"{l.Type}::{l.Member}").ToHashSet(StringComparer.Ordinal);
        }

        /// <summary>Every entry, in file order.</summary>
        public IReadOnlyList<Entry> Lines { get; }

        /// <summary>Every type the list names, as a type entry or as a member entry's type.</summary>
        public HashSet<string> Types { get; }

        /// <summary>Every member entry, as <c>&lt;type&gt;::&lt;member&gt;</c>.</summary>
        public HashSet<string> Members { get; }

        /// <summary>Reads and parses <c>tests/MmoEngine.SimCore.Vehicles.Tests/Bepu/bepu-allowlist.txt</c>, failing on a malformed line.</summary>
        public static Allowlist Read()
        {
            var text = RepoPaths.ReadAllText("tests", "MmoEngine.SimCore.Vehicles.Tests", "Bepu", "bepu-allowlist.txt");
            var entries = new List<Entry>();
            var lines = text.ReplaceLineEndings("\n").Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (line.Length == 0 || line[0] == '#')
                {
                    continue;
                }

                var separator = line.IndexOf("::", StringComparison.Ordinal);
                var type = separator < 0 ? line : line[..separator];
                var member = separator < 0 ? null : line[(separator + 2)..];
                Assert.True(
                    IsTypeName(type) && (member is null || IsMemberName(member)),
                    $"bepu-allowlist.txt line {i + 1}, \"{lines[i]}\", is neither <type> nor <type>::<member> with a Bepu type's full name.");
                entries.Add(new Entry(i + 1, line, type, member));
            }

            return new Allowlist(entries);
        }

        /// <summary>Whether the list admits the Bepu type <paramref name="type"/>.</summary>
        public bool AdmitsType(string type) => Types.Contains(type);

        /// <summary>A Bepu type's full name: in the <c>BepuPhysics</c> or <c>BepuUtilities</c> namespaces, no blank, no member separator.</summary>
        private static bool IsTypeName(string type) =>
            (type.StartsWith(BepuPhysics + ".", StringComparison.Ordinal) || type.StartsWith(BepuUtilities + ".", StringComparison.Ordinal))
            && !type.Any(char.IsWhiteSpace)
            && !type.Contains(':', StringComparison.Ordinal)
            && !type.EndsWith('.')
            && !type.EndsWith('+');

        /// <summary>A member's metadata name: non-empty, no blank, no separator.</summary>
        private static bool IsMemberName(string member) =>
            member.Length > 0 && !member.Any(char.IsWhiteSpace) && !member.Contains(':', StringComparison.Ordinal);
    }
}
