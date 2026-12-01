using System.Globalization;

namespace MmoEngine.SimCore.Vehicles.Selection.License;

/// <summary>
/// The slice-1 collectors run on one build's outputs (contracts/license-scan.md#api, <c>vehicles license scan</c>'s
/// <c>--inputs</c>): for <c>server</c> the one <c>*.deps.json</c> directly in the folder, with the
/// <c>&lt;app&gt;.runtimeconfig.json</c> beside it when there is one; for <c>browser</c> its <c>project.assets.json</c> and
/// <c>wwwroot/_framework/dotnet.js</c>. The inventory is the NuGet collector's components, then the runtime-pack
/// collector's, whose origins are written from <c>&lt;inputs&gt;</c>, the folder scanned, so the inventory is the same
/// wherever the build's outputs lie. <c>vehicles license scan</c> and the selection run's license phase both use it.
/// </summary>
public static class BuildScan
{
    /// <summary>The server target.</summary>
    public const string ServerTarget = "server";

    /// <summary>The browser target.</summary>
    public const string BrowserTarget = "browser";

    /// <summary>Whether <paramref name="inputs"/> holds a server build's deps file to scan.</summary>
    public static bool HasServerInputs(string inputs) =>
        Directory.Exists(inputs) && Directory.EnumerateFiles(inputs, "*.deps.json").Any(p => p.EndsWith(".deps.json", StringComparison.Ordinal));

    /// <summary>Whether <paramref name="inputs"/> holds a browser build's assets file and boot manifest to scan.</summary>
    public static bool HasBrowserInputs(string inputs) =>
        File.Exists(Path.Combine(inputs, "project.assets.json")) && File.Exists(Path.Combine(inputs, "wwwroot", "_framework", "dotnet.js"));

    /// <summary>The server target's inventory: the one deps file's packages, then its runtime packs.</summary>
    /// <exception cref="InvalidDataException">The folder does not hold exactly one deps file, or a collector refuses an input.</exception>
    public static Inventory Server(string candidate, string inputs, string packages, string repository, LicenseOverrides overrides)
    {
        var deps = Directory.GetFiles(inputs, "*.deps.json").Where(p => p.EndsWith(".deps.json", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        if (deps.Length != 1)
        {
            throw new InvalidDataException(string.Create(
                CultureInfo.InvariantCulture,
                $"--inputs {inputs} holds {deps.Length} *.deps.json files directly in it; the server scan reads exactly one"));
        }

        var collected = NuGetCollector.CollectServer(candidate, deps[0], packages, repository, overrides);
        return new Inventory(candidate, collected.Target, [.. collected.Components, .. NuGetCollector.CollectServerRuntimePacks(deps[0], inputs)]);
    }

    /// <summary>The browser target's inventory: the assets file's published packages, then its runtime packs.</summary>
    /// <exception cref="InvalidDataException">The folder lacks the assets file or the boot manifest, or a collector refuses an input.</exception>
    public static Inventory Browser(string candidate, string inputs, string packages, string repository, LicenseOverrides overrides)
    {
        var assets = Path.Combine(inputs, "project.assets.json");
        var boot = Path.Combine(inputs, "wwwroot", "_framework", "dotnet.js");
        foreach (var required in new[] { assets, boot })
        {
            if (!File.Exists(required))
            {
                throw new InvalidDataException($"--inputs {inputs} holds no {Path.GetRelativePath(inputs, required).Replace(Path.DirectorySeparatorChar, '/')}");
            }
        }

        var collected = NuGetCollector.CollectBrowser(candidate, assets, boot, packages, repository, overrides);
        return new Inventory(candidate, collected.Target, [.. collected.Components, .. NuGetCollector.CollectBrowserRuntimePacks(assets, inputs)]);
    }

    /// <summary>NuGet's global packages folder: <c>NUGET_PACKAGES</c> when it is set, else <c>~/.nuget/packages</c>.</summary>
    public static string DefaultPackages() =>
        Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } configured
            ? configured
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
}
