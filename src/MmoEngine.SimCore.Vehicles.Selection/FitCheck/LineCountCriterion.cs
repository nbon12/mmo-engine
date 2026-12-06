using System.Globalization;
using System.Text;

namespace MmoEngine.SimCore.Vehicles.Selection.FitCheck;

/// <summary>
/// Fit-check criterion (f), the adapter's size (FR-030; contracts/selection-report.md#fit-check): the non-blank lines of
/// <c>src/MmoEngine.SimCore.Vehicles.Rapier/**</c> (C#, Rust, scripts, glue), at most <see cref="Bound"/>.
/// </summary>
/// <remarks>
/// Counted are the C# (<c>.cs</c>), Rust (<c>.rs</c>), script (<c>.sh</c>) and glue (<c>.mjs</c>, <c>.js</c>) files under
/// the adapter folder outside <c>bin</c>, <c>obj</c>, <c>target</c> and <c>node_modules</c>; a line is non-blank when it
/// holds a character other than white space, with LF or CRLF endings and a last line without one. Manifests, lock files,
/// project files and documents are not code and are not counted. Every file is opened read-only.
/// </remarks>
public static class LineCountCriterion
{
    /// <summary>The most non-blank lines the adapter may have (FR-030).</summary>
    public const int Bound = 1500;

    /// <summary>The counted files' extensions.</summary>
    private static readonly string[] Counted = [".cs", ".rs", ".sh", ".mjs", ".js"];

    /// <summary>The folders whose files are build outputs or packages, never counted.</summary>
    private static readonly string[] Skipped = ["bin", "obj", "target", "node_modules"];

    /// <summary>The non-blank lines of the counted files under <paramref name="adapterDirectory"/>; 0 when it does not exist.</summary>
    /// <exception cref="ArgumentException"><paramref name="adapterDirectory"/> is null or empty.</exception>
    public static int Count(string adapterDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(adapterDirectory);
        if (!Directory.Exists(adapterDirectory))
        {
            return 0;
        }

        var lines = 0;
        foreach (var file in Directory.GetFiles(adapterDirectory, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(adapterDirectory, file).Replace(Path.DirectorySeparatorChar, '/');
            if (relative.Split('/').SkipLast(1).Any(segment => Skipped.Contains(segment, StringComparer.Ordinal))
                || !Counted.Contains(Path.GetExtension(relative), StringComparer.Ordinal))
            {
                continue;
            }

            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            lines += reader.ReadToEnd().Split('\n').Count(line => !string.IsNullOrWhiteSpace(line));
        }

        return lines;
    }

    /// <summary>
    /// Evaluates criterion <c>"f"</c> on <paramref name="adapterDirectory"/>: always evaluated, a pass at <see cref="Bound"/>
    /// non-blank lines or fewer, its evidence naming the count and the bound.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="adapterDirectory"/> is null or empty.</exception>
    public static CriterionResult Evaluate(string adapterDirectory)
    {
        var count = Count(adapterDirectory);
        var passed = count <= Bound;
        return new CriterionResult(
            "f",
            passed,
            false,
            string.Create(
                CultureInfo.InvariantCulture,
                $"{count} non-blank lines of C#, Rust, scripts and glue in the adapter, {(passed ? "within" : "over")} the bound of {Bound}"));
    }
}
