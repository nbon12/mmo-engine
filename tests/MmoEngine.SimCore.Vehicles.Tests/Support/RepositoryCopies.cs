using System.Text;
using System.Text.Json;
using MmoEngine.SimCore.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Support;

/// <summary>
/// Temporary repository copies for tests that run a command over the inputs <c>InputFingerprint.Compute</c> and the
/// selection run read: <c>simcore/vehicles/</c> and each committed pin file's <c>identityInputs</c>, copied from the
/// repository opened read-only, with no decision record at the default path. Each copy is its own
/// <see cref="TempDirectories"/> directory, so tests stay parallel-safe and rerun-safe.
/// </summary>
internal static class RepositoryCopies
{
    /// <summary>The committed record's default path, which a copy never holds.</summary>
    public const string DefaultRecord = "simcore/vehicles/selection/decision.json";

    private const string VehiclesFolder = "simcore/vehicles";
    private const string EnginesFolder = "simcore/vehicles/engines";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>A new copy, named after <paramref name="prefix"/>.</summary>
    public static TempDirectory Create(string prefix)
    {
        var copy = TempDirectories.Create(prefix);
        try
        {
            CopyFromRepository(copy, VehiclesFolder);
            var pinFiles = Directory.GetFiles(copy.Combine(Split(EnginesFolder)), "*.json");
            Array.Sort(pinFiles, StringComparer.Ordinal);
            foreach (var pinFile in pinFiles)
            {
                foreach (var input in IdentityInputs(pinFile))
                {
                    CopyFromRepository(copy, input);
                }
            }

            var committedRecord = copy.Combine(Split(DefaultRecord));
            if (File.Exists(committedRecord))
            {
                File.Delete(committedRecord);
            }
        }
        catch
        {
            copy.Dispose();
            throw;
        }

        return copy;
    }

    /// <summary>The <c>identityInputs</c> of the pin file at <paramref name="pinFile"/>, repository-relative.</summary>
    public static string[] IdentityInputs(string pinFile)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(pinFile, Utf8));
        return [.. document.RootElement.GetProperty("identityInputs").EnumerateArray().Select(input => input.GetString()!)];
    }

    /// <summary>A repository-relative path's segments, for <see cref="TempDirectory.Combine"/> and <see cref="RepoPaths.Combine"/>.</summary>
    public static string[] Split(string relative) => relative.Split('/');

    /// <summary>Copies the repository file or folder at <paramref name="relative"/> to the same place under the copy.</summary>
    private static void CopyFromRepository(TempDirectory copy, string relative)
    {
        var source = RepoPaths.Combine(Split(relative));
        string[] files = Directory.Exists(source) ? Directory.GetFiles(source, "*", SearchOption.AllDirectories) : [source];
        Array.Sort(files, StringComparer.Ordinal);
        foreach (var file in files)
        {
            var target = Path.Combine(copy.Path, Path.GetRelativePath(RepoPaths.Root, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
            input.CopyTo(output);
        }
    }
}
