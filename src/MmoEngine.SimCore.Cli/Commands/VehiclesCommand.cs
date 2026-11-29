using System.Buffers.Binary;
using System.CommandLine;
using System.Globalization;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.Vehicles.Server;
using Serilog;

namespace MmoEngine.SimCore.Cli.Commands;

/// <summary>
/// <c>vehicles</c> (specs/016-vehicle-physics-selection/contracts/vehicles-cli.md#vehicles-commands): the
/// vehicle selection's own commands. Each reads the repository it runs in, so it runs from the repository
/// root, as every <c>simcore</c> command does.
/// </summary>
/// <remarks>
/// <para>
/// <c>vehicles content generate [--out simcore/vehicles/content/vehicle-world.mmcd]</c> encodes
/// <see cref="VehicleWorldGenerator.Generate"/> as <c>MMCD</c> v1, writes it through <see cref="AtomicFile"/> and
/// prints <c>&lt;path&gt;: &lt;bytes&gt; bytes, checksum &lt;x16&gt;</c>, the checksum being the file's XxHash64
/// trailer, as 015's <c>content generate</c> does for the test world (FR-007). When the file cannot be written,
/// it prints <c>vehicles content generate: &lt;path&gt;: the file cannot be written (&lt;reason&gt;)</c>, writes
/// nothing and exits 2.
/// </para>
/// <para>
/// <c>vehicles identity --engine &lt;engine&gt;</c> prints <c>&lt;engine&gt; &lt;release&gt; &lt;fingerprint&gt;</c>
/// (16 lowercase hex digits) from <c>simcore/vehicles/engines/&lt;engine&gt;.json</c> and its identity inputs
/// (<see cref="EngineCatalog.Identity"/>) and exits 0. <c>--engine</c> takes one of
/// <see cref="EngineCatalog.Names"/>, matched ordinally; another value, or none, is a usage error (exit 2)
/// that names the value. A pin file or an identity input that cannot be read, or a refused pin file, prints
/// <c>vehicles identity: &lt;engine&gt;: &lt;reason&gt;</c> on stderr and exits 2 (Jolt's and Rapier's pin files
/// land with their adapters).
/// </para>
/// </remarks>
internal static class VehiclesCommand
{
    /// <summary>The <c>vehicles</c> command with its subcommands.</summary>
    public static Command Create(TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(stdout);
        ArgumentNullException.ThrowIfNull(stderr);
        ArgumentNullException.ThrowIfNull(logger);
        return new Command("vehicles", "The vehicle physics selection's commands (specs/016-vehicle-physics-selection/contracts/vehicles-cli.md).")
        {
            CreateContent(stdout, stderr, logger),
            CreateIdentity(stdout, stderr, logger),
        };
    }

    /// <summary>An <c>--engine</c> option that takes one of <see cref="EngineCatalog.Names"/>.</summary>
    internal static Option<string> EngineOption(bool required)
    {
        var option = new Option<string>("--engine")
        {
            Description = $"The engine: {string.Join(", ", EngineCatalog.Names)}.",
            Required = required,
        };
        option.AcceptOnlyFromAmong([.. EngineCatalog.Names]);
        return option;
    }

    /// <summary>Where the vehicle world is written when <c>--out</c> is not given.</summary>
    public const string DefaultWorldOut = "simcore/vehicles/content/vehicle-world.mmcd";

    private static Command CreateContent(TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        var output = PathOptions.RequireNonEmpty(new Option<string>("--out")
        {
            Description = "The collision file to write.",
            DefaultValueFactory = _ => DefaultWorldOut,
        });
        var generate = new Command("generate", "Writes the deterministic vehicle test world.") { output };
        generate.SetAction(parse => GenerateWorld(parse.GetValue(output)!, stdout, stderr, logger));
        return new Command("content", "The vehicle test world.") { generate };
    }

    /// <summary>Writes the vehicle world to <paramref name="path"/> and returns the exit code.</summary>
    internal static int GenerateWorld(string path, TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        var bytes = CollisionFile.Encode(VehicleWorldGenerator.Generate());
        var checksum = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(bytes.Length - sizeof(ulong)));
        try
        {
            AtomicFile.WriteAllBytes(path, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            stderr.Write($"vehicles content generate: {path}: the file cannot be written ({ex.Message})\n");
            return CliExitCodes.Usage;
        }

        stdout.Write(string.Create(CultureInfo.InvariantCulture, $"{path}: {bytes.Length} bytes, checksum {checksum:x16}\n"));
        logger.Information("Wrote the vehicle world {Path}: {Length} bytes, checksum {Checksum:x16}", path, bytes.Length, checksum);
        return CliExitCodes.Success;
    }

    private static Command CreateIdentity(TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        var engine = EngineOption(required: true);
        var identity = new Command("identity", "Prints the engine's identity from its pin file and identity inputs.") { engine };
        identity.SetAction(parse => Identity(parse.GetValue(engine)!, stdout, stderr, logger));
        return identity;
    }

    /// <summary>Prints <paramref name="engine"/>'s identity from the repository in the working directory and returns the exit code.</summary>
    internal static int Identity(string engine, TextWriter stdout, TextWriter stderr, ILogger logger)
    {
        EngineIdentity identity;
        try
        {
            identity = EngineCatalog.Identity(engine, Directory.GetCurrentDirectory());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            stderr.Write($"vehicles identity: {engine}: {ex.Message}\n");
            return CliExitCodes.Usage;
        }

        stdout.Write(string.Create(CultureInfo.InvariantCulture, $"{engine} {identity.Release} {identity.Fingerprint:x16}\n"));
        logger.Information("Engine {Engine}: release {Release}, fingerprint {Fingerprint:x16}", engine, identity.Release, identity.Fingerprint);
        return CliExitCodes.Success;
    }
}
