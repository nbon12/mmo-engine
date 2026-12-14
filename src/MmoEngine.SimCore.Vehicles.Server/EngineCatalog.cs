using System.Collections.Immutable;
using MmoEngine.SimCore.Vehicles.Bepu;
using MmoEngine.SimCore.Vehicles.Fixture;

namespace MmoEngine.SimCore.Vehicles.Server;

/// <summary>
/// The server's engine catalog (specs/016-vehicle-physics-selection/contracts/engine-adapter.md and
/// contracts/vehicles-cli.md, Engines): the one place that maps an engine name (<c>bepu</c>, <c>jolt</c>,
/// <c>rapier</c>, <c>fixture</c>) to its <see cref="EngineCode"/>, its pin file
/// <c>simcore/vehicles/engines/&lt;engine&gt;.json</c>, its <see cref="EngineIdentity"/> and its server
/// factory. Every other shared file stays engine-neutral (FR-003), so this file may name every engine.
/// </summary>
/// <remarks>
/// <para>
/// An engine that has no server factory is refused with <see cref="EngineNotBuiltException"/>, whose
/// message a command prints on stderr before it exits 2: Rapier, while its fit check fails (research R12),
/// with <c>rapier: not built; its fit check failed criterion (c), see the selection report</c>; Jolt, in
/// slice 1, with <c>jolt: not built in this slice</c>. Bepu's factory is built only after its vector guard
/// (<see cref="VectorWidthGuard.Require128"/>, research R8) admits the process, so a process outside the pinned vector
/// state <c>DOTNET_PreferredVectorBitWidth=128</c> gives with hardware intrinsics on gets the guard's
/// <see cref="InvalidOperationException"/> and no Bepu world; it takes no fault. The fixture's factory runs with the fault in effect (the pin file's <c>fault</c> member
/// or <c>--fault</c>), which must be one of its <see cref="FaultCode"/>s: <c>none</c>, the plain model, or a model fault
/// of the fault table (kind <c>"model"</c>, the identity-preserving ones included). The table's input codes name committed inputs or stream
/// mutations, not anything the fixture runs, so they are refused like a code the table does not hold.
/// </para>
/// <para>
/// Names are matched ordinally: <c>Fixture</c> is not <c>fixture</c>.
/// </para>
/// </remarks>
public static class EngineCatalog
{
    /// <summary>BepuPhysics2.</summary>
    public const string Bepu = "bepu";

    /// <summary>Jolt Physics.</summary>
    public const string Jolt = "jolt";

    /// <summary>Rapier.</summary>
    public const string Rapier = "rapier";

    /// <summary>The engine-free fixture engine (FR-035).</summary>
    public const string Fixture = "fixture";

    /// <summary>The refusal of <see cref="Rapier"/> while its fit check fails criterion (c).</summary>
    public const string RapierNotBuilt = "rapier: not built; its fit check failed criterion (c), see the selection report";

    /// <summary>The refusal of <see cref="Jolt"/> in slice 1.</summary>
    public const string JoltNotBuilt = "jolt: not built in this slice";

    /// <summary>
    /// The vehicle streams' catalog, which holds one folder per engine, as a repository path. This file is the only
    /// <c>src/</c> file that names the folder: <c>streams record --engine</c>, <c>vehicles checks</c>,
    /// <c>agreement prepare --engine</c> and the selection library reach it through this constant or
    /// <see cref="StreamsFolder"/>, and only <c>StreamFiles</c> writes into it
    /// (<c>StreamWriterTests.TheVehicleStreamsFolderIsWrittenOnlyThroughStreamFiles</c>).
    /// </summary>
    public const string StreamsRoot = "simcore/vehicles/streams";

    /// <summary>The engine names <c>--engine</c> takes, in the contract's order.</summary>
    public static ImmutableArray<string> Names { get; } = [Bepu, Jolt, Rapier, Fixture];

    /// <summary>Whether <paramref name="engine"/> is one of <see cref="Names"/>.</summary>
    public static bool IsKnown(string? engine) => engine is not null && Names.Contains(engine, StringComparer.Ordinal);

    /// <summary>The stream header's code of <paramref name="engine"/>.</summary>
    /// <exception cref="ArgumentException"><paramref name="engine"/> is not one of <see cref="Names"/>.</exception>
    public static EngineCode Code(string engine) => engine switch
    {
        Bepu => EngineCode.Bepu,
        Jolt => EngineCode.Jolt,
        Rapier => EngineCode.Rapier,
        Fixture => EngineCode.Fixture,
        _ => throw Unknown(engine),
    };

    /// <summary>The path of <paramref name="engine"/>'s pin file under <paramref name="repositoryRoot"/>: <c>simcore/vehicles/engines/&lt;engine&gt;.json</c>.</summary>
    /// <exception cref="ArgumentException"><paramref name="engine"/> is not one of <see cref="Names"/>, or <paramref name="repositoryRoot"/> is null or empty.</exception>
    public static string PinFilePath(string engine, string repositoryRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(repositoryRoot);
        if (!IsKnown(engine))
        {
            throw Unknown(engine);
        }

        return Path.Combine(repositoryRoot, "simcore", "vehicles", "engines", engine + ".json");
    }

    /// <summary>
    /// The folder of <paramref name="engine"/>'s committed streams under <paramref name="repositoryRoot"/>:
    /// <see cref="StreamsRoot"/><c>/&lt;engine&gt;</c>.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="engine"/> is not one of <see cref="Names"/>, or <paramref name="repositoryRoot"/> is null or empty.</exception>
    public static string StreamsFolder(string engine, string repositoryRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(repositoryRoot);
        if (!IsKnown(engine))
        {
            throw Unknown(engine);
        }

        return Path.Combine(repositoryRoot, Path.Combine(StreamsRoot.Split('/')), engine);
    }

    /// <summary>
    /// Reads <paramref name="engine"/>'s pin file under <paramref name="repositoryRoot"/> and checks that it
    /// names that engine.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="engine"/> is not one of <see cref="Names"/>.</exception>
    /// <exception cref="IOException">The pin file cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The pin file may not be read.</exception>
    /// <exception cref="InvalidDataException">The pin file is refused, or names another engine.</exception>
    public static PinFile ReadPinFile(string engine, string repositoryRoot)
    {
        var path = PinFilePath(engine, repositoryRoot);
        var pin = PinFile.Read(path);
        if (!string.Equals(pin.Engine, engine, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"{path}: engine: \"{pin.Engine}\" is not {engine}, the engine the file is named for");
        }

        return pin;
    }

    /// <summary>
    /// <paramref name="engine"/>'s identity: its code, its pin file's release, and the fingerprint of its pin
    /// file and identity inputs under <paramref name="repositoryRoot"/> with <paramref name="fault"/> as the
    /// <c>--fault</c> value (the fixture only), or null for the pin file's own fault.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="engine"/> is not one of <see cref="Names"/>, or <paramref name="fault"/> is refused.</exception>
    /// <exception cref="IOException">The pin file or an identity input cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The pin file or an identity input may not be read.</exception>
    /// <exception cref="InvalidDataException">The pin file is refused, or names another engine.</exception>
    public static EngineIdentity Identity(string engine, string repositoryRoot, string? fault = null)
    {
        var pin = ReadPinFile(engine, repositoryRoot);
        return new EngineIdentity(Code(engine), pin.Release, EngineIdentityFingerprint.Compute(pin, repositoryRoot, fault));
    }

    /// <summary>
    /// The server factory of <paramref name="engine"/>, with the identity <see cref="Identity"/> gives for
    /// <paramref name="repositoryRoot"/> and <paramref name="fault"/>.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="engine"/> is not one of <see cref="Names"/>, or <paramref name="fault"/> is refused.</exception>
    /// <exception cref="EngineNotBuiltException">The engine has no server factory; the message says why.</exception>
    /// <exception cref="InvalidOperationException">The engine is Bepu and the process does not run with its vector pin (<see cref="VectorWidthGuard.Require128"/>); the message names the variable.</exception>
    /// <exception cref="IOException">The pin file or an identity input cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The pin file or an identity input may not be read.</exception>
    /// <exception cref="InvalidDataException">The pin file is refused, or names another engine.</exception>
    public static IVehicleEngineFactory Create(string engine, string repositoryRoot, string? fault = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(repositoryRoot);
        return engine switch
        {
            Rapier => throw new EngineNotBuiltException(RapierNotBuilt),
            Jolt => throw new EngineNotBuiltException(JoltNotBuilt),

            Fixture => CreateFixture(repositoryRoot, fault),
            Bepu => CreateBepu(repositoryRoot, fault),
            _ => throw Unknown(engine),
        };
    }

    /// <summary>
    /// The fixture's factory: its identity, as <see cref="Identity"/> gives it, and the fault in effect
    /// (<paramref name="fault"/>, else the pin file's <c>fault</c> member), which must be one of the fixture's
    /// <see cref="FaultCode"/>s: <c>none</c>, the plain model, or one of the fault table's model faults.
    /// </summary>
    /// <exception cref="ArgumentException">The fault in effect is not a fault code, or not a model fault of the fault table.</exception>
    private static FixtureEngineFactory CreateFixture(string repositoryRoot, string? fault)
    {
        var pin = ReadPinFile(Fixture, repositoryRoot);
        var inEffect = EngineIdentityFingerprint.FaultInEffect(pin, fault);
        if (!FaultCodes.TryParse(inEffect, out var code))
        {
            // No parameter name: the command prints this line after "--fault <code>: " (contracts/vehicles-cli.md, Faults).
            throw new ArgumentException($"\"{inEffect}\" is not a model fault of the {Fixture} engine's fault table; the {Fixture} engine runs only the table's model faults (kind \"model\")");
        }

        var identity = new EngineIdentity(EngineCode.Fixture, pin.Release, EngineIdentityFingerprint.Compute(pin, repositoryRoot, fault));
        return new FixtureEngineFactory(identity, code);
    }

    /// <summary>
    /// Bepu's factory: the vector guard first (research R8), then its identity, as <see cref="Identity"/> gives it.
    /// Bepu takes no fault, so <paramref name="fault"/> must be null.
    /// </summary>
    /// <exception cref="InvalidOperationException">The process does not run with Bepu's vector pin.</exception>
    /// <exception cref="ArgumentException"><paramref name="fault"/> is given.</exception>
    private static BepuEngineFactory CreateBepu(string repositoryRoot, string? fault)
    {
        VectorWidthGuard.Require128();
        return new BepuEngineFactory(Identity(Bepu, repositoryRoot, fault));
    }

    private static ArgumentException Unknown(string? engine) =>
        new($"\"{engine}\" is not an engine; --engine takes {string.Join(", ", Names)}.", nameof(engine));
}

/// <summary>
/// Thrown by <see cref="EngineCatalog.Create"/> for an engine that has no server factory. Its message is the
/// line a command prints on stderr before it exits 2, such as
/// <c>rapier: not built; its fit check failed criterion (c), see the selection report</c>.
/// </summary>
public sealed class EngineNotBuiltException : InvalidOperationException
{
    /// <summary>An exception whose message is <paramref name="reason"/>.</summary>
    public EngineNotBuiltException(string reason)
        : base(reason)
    {
    }
}
