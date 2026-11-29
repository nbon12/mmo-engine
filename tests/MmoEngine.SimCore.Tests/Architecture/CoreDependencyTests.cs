using System.Reflection;
using System.Xml.Linq;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles;

namespace MmoEngine.SimCore.Tests.Architecture;

/// <summary>
/// The shared simulation core depends on nothing but the base class library and System.IO.Hashing,
/// so the continent server and the browser build reuse it unchanged (plan.md, Structure Decision),
/// and its project keeps the settings the determinism rules rely on: trimmable and AOT-compatible, no
/// unsafe code, no implicit usings, and the determinism analyzer attached as an analyzer only
/// (contracts/analyzer-rules.md#wiring). Feature 016 adds the vehicle model, its configuration and the
/// engine interface to the core, in the <c>MmoEngine.SimCore.Vehicles</c> namespaces, without changing
/// those dependencies (specs/016-vehicle-physics-selection, FR-003 and FR-033).
/// </summary>
public sealed class CoreDependencyTests
{
    private const string HashingPackage = "System.IO.Hashing";

    private const string AnalyzerProject = @"..\MmoEngine.SimCore.Analyzers\MmoEngine.SimCore.Analyzers.csproj";

    /// <summary>The namespace of the engine interface (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#interface) and the root of the vehicle namespaces.</summary>
    private const string VehiclesNamespace = "MmoEngine.SimCore.Vehicles";

    /// <summary>Every member a vehicle type declares, of every visibility, static and instance.</summary>
    private const BindingFlags DeclaredMembers =
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private static readonly Assembly Core = typeof(SimCoreVersion).Assembly;

    /// <summary>The shared-framework directory the runtime loads the BCL from.</summary>
    private static readonly string FrameworkDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location)!;

    /// <summary>
    /// Every assembly the core references loads from the shared framework, except exactly one,
    /// System.IO.Hashing; no reference is a project assembly; and the project file declares exactly
    /// one package reference, System.IO.Hashing.
    /// </summary>
    [Fact]
    public void CoreReferencesOnlyTheBclAndSystemIOHashing()
    {
        AssertCoreReferencesOnlyTheBclAndSystemIOHashing();
    }

    /// <summary>
    /// 016 (FR-003, FR-033): the vehicle step's engine-neutral parts live in the core, so the vehicle
    /// namespaces are part of the core assembly, and the core still depends on nothing but the BCL and
    /// System.IO.Hashing. The engine interface's types (contracts/engine-adapter.md#interface) are core
    /// types in <c>MmoEngine.SimCore.Vehicles</c>, and so are, in the vehicle namespaces, the compiled
    /// vehicle configuration <c>IVehicleEngine.Load</c> takes and the quaternion of
    /// <c>VehicleBody.Orientation</c>. Every type a vehicle type's declaration names (base type,
    /// interfaces, generic constraints, attributes, fields, properties, methods, constructors and events,
    /// through arrays, references and type arguments) comes from the core itself, the shared framework or
    /// System.IO.Hashing, never from an engine or another project. The assembly-level check of
    /// <see cref="CoreReferencesOnlyTheBclAndSystemIOHashing"/> still holds with the vehicle code in.
    /// </summary>
    [Fact]
    public void CoreStillReferencesOnlyTheBclAndSystemIOHashing()
    {
        Type[] engineInterface =
        [
            typeof(IVehicleEngineFactory),
            typeof(IVehicleEngine),
            typeof(EngineIdentity),
            typeof(EngineCode),
            typeof(VehicleBody),
            typeof(StaticTriangle),
            typeof(StaticTriangleKind),
            typeof(EngineResult),
            typeof(EngineResultCode),
        ];
        foreach (var type in engineInterface)
        {
            Assert.True(
                type.Assembly == Core && type.Namespace == VehiclesNamespace,
                $"{type.FullName} must be a type of {Core.GetName().Name} in {VehiclesNamespace}; it is in {type.Assembly.GetName().Name}, namespace {type.Namespace}");
        }

        var load = typeof(IVehicleEngine).GetMethod(nameof(IVehicleEngine.Load));
        Assert.NotNull(load);
        var compiledConfig = load.GetParameters()[^1].ParameterType;
        var orientation = typeof(VehicleBody).GetField(nameof(VehicleBody.Orientation));
        Assert.NotNull(orientation);
        foreach (var type in new[] { compiledConfig, orientation.FieldType })
        {
            Assert.True(
                type.Assembly == Core && IsVehicleNamespace(type.Namespace),
                $"{type.FullName} must be a type of {Core.GetName().Name} in the {VehiclesNamespace} namespaces; it is in {type.Assembly.GetName().Name}, namespace {type.Namespace}");
        }

        var vehicleTypes = Core.GetTypes().Where(t => IsVehicleNamespace(t.Namespace)).ToArray();
        foreach (var expected in engineInterface.Append(compiledConfig).Append(orientation.FieldType))
        {
            Assert.Contains(expected, vehicleTypes);
        }

        var outside = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var type in vehicleTypes)
        {
            foreach (var (site, named) in DeclaredTypeReferences(type))
            {
                foreach (var referenced in Constituents(named))
                {
                    var assembly = referenced.Assembly;
                    if (!IsCoreFrameworkOrHashing(assembly))
                    {
                        outside.Add($"{type.FullName} {site} names {referenced.FullName ?? referenced.Name} from {assembly.GetName().Name} ({assembly.Location})");
                    }
                }
            }
        }

        Assert.True(
            outside.Count == 0,
            $"Every type the {VehiclesNamespace} namespaces name must come from {Core.GetName().Name}, the shared framework {FrameworkDirectory} or {HashingPackage}:{Environment.NewLine}{string.Join(Environment.NewLine, outside)}");

        AssertCoreReferencesOnlyTheBclAndSystemIOHashing();
    }

    /// <summary>
    /// The core project is trimmable and AOT-compatible, allows no unsafe code, disables implicit
    /// usings, attaches the determinism analyzer privately as an analyzer only, and lets the tests see
    /// its internals.
    /// </summary>
    [Fact]
    public void CoreProjectKeepsTheDeterminismSettings()
    {
        var project = LoadCoreProject();

        AssertProperty(project, "IsTrimmable", "true");
        AssertProperty(project, "IsAotCompatible", "true");
        AssertProperty(project, "AllowUnsafeBlocks", "false");
        AssertProperty(project, "ImplicitUsings", "disable");

        var reference = Assert.Single(Items(project, "ProjectReference"));
        Assert.Equal(AnalyzerProject, (string?)reference.Attribute("Include"));
        Assert.Equal("Analyzer", (string?)reference.Attribute("OutputItemType"));
        Assert.Equal("false", (string?)reference.Attribute("ReferenceOutputAssembly"));
        Assert.Equal("all", (string?)reference.Attribute("PrivateAssets"));

        var internalsVisibleTo = Assert.Single(Items(project, "InternalsVisibleTo"));
        Assert.Equal("MmoEngine.SimCore.Tests", (string?)internalsVisibleTo.Attribute("Include"));
    }

    /// <summary>
    /// Every assembly the core references loads from the shared framework, except exactly one,
    /// System.IO.Hashing; no reference is a project assembly; and the project file declares exactly
    /// one package reference, System.IO.Hashing.
    /// </summary>
    private static void AssertCoreReferencesOnlyTheBclAndSystemIOHashing()
    {
        var references = Core.GetReferencedAssemblies();
        Assert.NotEmpty(references);

        // A System.* name is not enough: packages such as System.IO.Hashing use one too. A BCL
        // assembly loads from the shared framework, not from the application's own folder.
        var outsideFramework = new List<(string Name, string Location)>();
        foreach (var reference in references)
        {
            var loaded = Assembly.Load(reference);
            var directory = Path.GetDirectoryName(loaded.Location);
            if (!string.Equals(directory, FrameworkDirectory, StringComparison.Ordinal))
            {
                outsideFramework.Add((reference.Name ?? reference.FullName, loaded.Location));
            }
        }

        Assert.True(
            outsideFramework.Count == 1 && outsideFramework[0].Name == HashingPackage,
            $"{Core.GetName().Name} must load every reference from the shared framework {FrameworkDirectory} except exactly one, {HashingPackage}; outside the framework: [{string.Join("; ", outsideFramework.Select(r => $"{r.Name} from {r.Location}"))}]");

        var projectAssemblies = references
            .Select(r => r.Name ?? string.Empty)
            .Where(n => n.StartsWith("MmoEngine", StringComparison.Ordinal))
            .ToArray();
        Assert.True(projectAssemblies.Length == 0, $"{Core.GetName().Name} must not reference any project assembly: {string.Join(", ", projectAssemblies)}");

        var packages = Items(LoadCoreProject(), "PackageReference");
        var package = Assert.Single(packages);
        Assert.Equal(HashingPackage, (string?)package.Attribute("Include"));
    }

    /// <summary><c>MmoEngine.SimCore.Vehicles</c> or a namespace under it.</summary>
    private static bool IsVehicleNamespace(string? name) =>
        name is not null
        && (name == VehiclesNamespace || name.StartsWith(VehiclesNamespace + ".", StringComparison.Ordinal));

    /// <summary>The core itself, an assembly loaded from the shared framework, or System.IO.Hashing.</summary>
    private static bool IsCoreFrameworkOrHashing(Assembly assembly) =>
        assembly == Core
        || string.Equals(assembly.GetName().Name, HashingPackage, StringComparison.Ordinal)
        || string.Equals(Path.GetDirectoryName(assembly.Location), FrameworkDirectory, StringComparison.Ordinal);

    /// <summary>
    /// Every type <paramref name="type"/>'s declaration names, with the place it names it: its base type, interfaces,
    /// generic parameter constraints and attributes, and the types, parameters, return types and
    /// attributes of the fields, properties, methods, constructors and events it declares.
    /// </summary>
    private static IEnumerable<(string Site, Type Named)> DeclaredTypeReferences(Type type)
    {
        if (type.BaseType is { } baseType)
        {
            yield return ("base type", baseType);
        }

        foreach (var implemented in type.GetInterfaces())
        {
            yield return ("interface", implemented);
        }

        foreach (var parameter in type.IsGenericTypeDefinition ? type.GetGenericArguments() : Type.EmptyTypes)
        {
            foreach (var constraint in parameter.GetGenericParameterConstraints())
            {
                yield return ($"constraint on {parameter.Name}", constraint);
            }
        }

        foreach (var attribute in type.GetCustomAttributesData())
        {
            yield return ("attribute", attribute.AttributeType);
        }

        foreach (var field in type.GetFields(DeclaredMembers))
        {
            yield return ($"field {field.Name}", field.FieldType);
            foreach (var attribute in field.GetCustomAttributesData())
            {
                yield return ($"attribute of field {field.Name}", attribute.AttributeType);
            }
        }

        foreach (var property in type.GetProperties(DeclaredMembers))
        {
            yield return ($"property {property.Name}", property.PropertyType);
            foreach (var index in property.GetIndexParameters())
            {
                yield return ($"index parameter {index.Name} of {property.Name}", index.ParameterType);
            }
        }

        foreach (var method in type.GetMethods(DeclaredMembers))
        {
            yield return ($"return type of {method.Name}", method.ReturnType);
            foreach (var parameter in method.GetParameters())
            {
                yield return ($"parameter {parameter.Name} of {method.Name}", parameter.ParameterType);
            }

            foreach (var attribute in method.GetCustomAttributesData())
            {
                yield return ($"attribute of {method.Name}", attribute.AttributeType);
            }
        }

        foreach (var constructor in type.GetConstructors(DeclaredMembers))
        {
            foreach (var parameter in constructor.GetParameters())
            {
                yield return ($"constructor parameter {parameter.Name}", parameter.ParameterType);
            }
        }

        foreach (var @event in type.GetEvents(DeclaredMembers))
        {
            if (@event.EventHandlerType is { } handler)
            {
                yield return ($"event {@event.Name}", handler);
            }
        }
    }

    /// <summary>
    /// <paramref name="type"/> and the types it is built from: the element type of an array, pointer or
    /// reference, and the definition and type arguments of a constructed generic type. A generic
    /// parameter is its declaring type's, so it names nothing itself.
    /// </summary>
    private static IEnumerable<Type> Constituents(Type type)
    {
        if (type.IsGenericParameter)
        {
            yield break;
        }

        if (type.HasElementType && type.GetElementType() is { } element)
        {
            foreach (var inner in Constituents(element))
            {
                yield return inner;
            }

            yield break;
        }

        if (type.IsConstructedGenericType)
        {
            yield return type.GetGenericTypeDefinition();
            foreach (var argument in type.GetGenericArguments())
            {
                foreach (var inner in Constituents(argument))
                {
                    yield return inner;
                }
            }

            yield break;
        }

        yield return type;
    }

    private static XDocument LoadCoreProject()
    {
        using var stream = RepoPaths.OpenRead("src", "MmoEngine.SimCore", "MmoEngine.SimCore.csproj");
        return XDocument.Load(stream);
    }

    private static XElement[] Items(XDocument project, string item) =>
        project.Descendants().Where(e => e.Name.LocalName == item).ToArray();

    private static void AssertProperty(XDocument project, string name, string expected)
    {
        var values = Items(project, name).Select(e => e.Value.Trim()).ToArray();
        Assert.True(
            values.Length == 1 && values[0] == expected,
            $"src/MmoEngine.SimCore/MmoEngine.SimCore.csproj must set {name} to {expected} exactly once; found [{string.Join(", ", values)}]");
    }
}
