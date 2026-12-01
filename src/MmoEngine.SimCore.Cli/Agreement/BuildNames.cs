using System.Collections.ObjectModel;

namespace MmoEngine.SimCore.Cli.Agreement;

/// <summary>
/// The agreement suite's build names (specs/015-shared-simulation-core/contracts/simcore-cli.md#build-names):
/// the seven WebAssembly builds <c>agreement compare</c> knows, in contract order, and the default
/// <c>--require</c>. <c>server</c> is the reference every build is compared with, so it is not one of them.
/// </summary>
/// <remarks>
/// 016 (specs/016-vehicle-physics-selection/contracts/vehicles-cli.md#build-names) adds the build modes and each
/// mode's required builds, <see cref="VehicleRequired"/>, three of them new. They belong to manifest version 2 work
/// directories only: <see cref="Known"/> stays 015's seven, which a version 1 work directory reports.
/// </remarks>
internal static class BuildNames
{
    /// <summary>The prebuilt-runtime interpreter mode.</summary>
    public const string InterpPrebuilt = "interp-prebuilt";

    /// <summary>The relinked-runtime interpreter mode.</summary>
    public const string InterpRelinked = "interp-relinked";

    /// <summary>The ahead-of-time mode.</summary>
    public const string Aot = "aot";

    /// <summary>The server build's folder in a work directory, the reference.</summary>
    public const string Server = "server";

    /// <summary>The default <c>--require</c> of <c>agreement compare</c>.</summary>
    public const string DefaultRequire = "node-interp,node-interp-nojit,chromium-worker";

    /// <summary>The known builds, in contract order: the order <c>agreement compare</c> reports them in.</summary>
    public static IReadOnlyList<string> Known { get; } = Array.AsReadOnly(
    [
        "node-interp",
        "node-interp-nojit",
        "chromium-worker",
        "firefox-worker",
        "webkit-worker",
        "node-interp-relinked",
        "node-aot",
    ]);

    /// <summary>The build modes, in the contract's order: <c>agreement prepare --modes</c>' default and the order modes are listed in.</summary>
    public static IReadOnlyList<string> Modes { get; } = Array.AsReadOnly([InterpPrebuilt, InterpRelinked, Aot]);

    /// <summary>
    /// Each mode's required builds (FR-018), in <see cref="Modes"/>' order and each mode's builds in the contract's
    /// order: <c>interp-prebuilt</c> <c>node-interp,node-interp-nojit,chromium-worker</c>; <c>interp-relinked</c>
    /// <c>node-interp-relinked,node-interp-relinked-nojit,chromium-worker-relinked</c>; <c>aot</c>
    /// <c>node-aot,chromium-worker-aot</c>.
    /// </summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> VehicleRequired { get; } =
        new ReadOnlyDictionary<string, IReadOnlyList<string>>(new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
        {
            [InterpPrebuilt] = Array.AsReadOnly(["node-interp", "node-interp-nojit", "chromium-worker"]),
            [InterpRelinked] = Array.AsReadOnly(["node-interp-relinked", "node-interp-relinked-nojit", "chromium-worker-relinked"]),
            [Aot] = Array.AsReadOnly(["node-aot", "chromium-worker-aot"]),
        });

    /// <summary>The required builds of <paramref name="modes"/>, in the modes' order: what <c>compare</c> reports for a manifest version 2 work directory.</summary>
    /// <exception cref="KeyNotFoundException">A mode is not one of <see cref="Modes"/>.</exception>
    public static IReadOnlyList<string> RequiredFor(IEnumerable<string> modes)
    {
        ArgumentNullException.ThrowIfNull(modes);
        return [.. modes.SelectMany(mode => VehicleRequired[mode])];
    }

    /// <summary>
    /// Parses <c>agreement prepare --modes</c>: a comma-separated, non-empty list of <see cref="Modes"/>, each once
    /// and in <see cref="Modes"/>' order. True with the modes; false otherwise.
    /// </summary>
    public static bool TryParseModes(string text, out IReadOnlyList<string> modes)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parsed = new List<string>();
        var last = -1;
        foreach (var name in text.Split(','))
        {
            var index = IndexOf(Modes, name);
            if (index <= last)
            {
                modes = [];
                return false;
            }

            parsed.Add(name);
            last = index;
        }

        modes = parsed;
        return true;
    }

    /// <summary>
    /// Parses a comma-separated <c>--require</c> list. True with the builds in the order given, each once,
    /// when every name is a known build; false with the first name that is not (an empty entry included).
    /// </summary>
    public static bool TryParseRequire(string require, out IReadOnlyList<string> builds, out string unknown) =>
        TryParseRequire(require, Known, out builds, out unknown);

    /// <summary>
    /// <see cref="TryParseRequire(string, out IReadOnlyList{string}, out string)"/> against <paramref name="known"/>:
    /// a manifest version 2 work directory's builds are its modes' required builds.
    /// </summary>
    public static bool TryParseRequire(string require, IReadOnlyList<string> known, out IReadOnlyList<string> builds, out string unknown)
    {
        ArgumentNullException.ThrowIfNull(require);
        ArgumentNullException.ThrowIfNull(known);
        var parsed = new List<string>();
        foreach (var name in require.Split(','))
        {
            if (!known.Contains(name, StringComparer.Ordinal))
            {
                builds = [];
                unknown = name;
                return false;
            }

            if (!parsed.Contains(name, StringComparer.Ordinal))
            {
                parsed.Add(name);
            }
        }

        builds = parsed;
        unknown = string.Empty;
        return true;
    }

    private static int IndexOf(IReadOnlyList<string> names, string name)
    {
        for (var i = 0; i < names.Count; i++)
        {
            if (string.Equals(names[i], name, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }
}
