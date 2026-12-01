using System.Text.RegularExpressions;

namespace MmoEngine.SimCore.Vehicles.Selection.Report;

/// <summary>
/// The selection report's string rule (specs/016-vehicle-physics-selection/contracts/selection-report.md, What
/// <c>validate-report</c> checks: "no absolute path and no clock time in any string") and the cleaning that keeps the
/// run's own strings to it (#build-outcome-files). <see cref="AbsolutePath"/> and <see cref="ClockTime"/> are the
/// validator's tests; <see cref="Scrub"/> is what the selection run passes every string through that it copies into a
/// result from an outcome file, a child process or an exception: a failed build's last lines, a phase's reason.
/// </summary>
public static partial class ReportText
{
    /// <summary>What an absolute path left after the named roots is written as.</summary>
    public const string PathMark = "<path>";

    /// <summary>What a clock time is written as.</summary>
    public const string TimeMark = "<time>";

    /// <summary>
    /// <paramref name="text"/> with no absolute path and no clock time: first each of <paramref name="roots"/>, longest
    /// path first, written as its name (<c>&lt;work&gt;</c>, <c>&lt;engines&gt;</c>, <c>&lt;publish&gt;</c>,
    /// <c>&lt;repository&gt;</c>, …) wherever the path stands whole (followed by a separator, the end or a character no
    /// file name continues with); then every absolute path still left, as far as the next space, quote, bracket, colon,
    /// comma or semicolon, written as <see cref="PathMark"/>, so a compiler line keeps its position and message
    /// (<c>&lt;path&gt;(3,1): error CS1002: ; expected</c>); then every clock time, an ISO 8601 date and time or a time of
    /// day with seconds and any fraction, written as <see cref="TimeMark"/> (<c>Time Elapsed &lt;time&gt;</c>). A string
    /// with none of these is returned unchanged.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public static string Scrub(string text, IEnumerable<(string Path, string Name)> roots)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(roots);
        foreach (var (path, name) in roots.Where(root => !string.IsNullOrEmpty(root.Path)).OrderByDescending(root => root.Path.Length))
        {
            text = ReplaceWhole(text, Path.TrimEndingDirectorySeparator(path), name);
        }

        // Each pass replaces a path that starts with a slash by a mark that holds none, so the passes end; a later pass
        // finds a path that began right after a mark, such as the "(/c" of "/a/b(/c)".
        while (AbsolutePath().IsMatch(text))
        {
            var masked = PathToken().Replace(text, PathMark);
            if (string.Equals(masked, text, StringComparison.Ordinal))
            {
                break;
            }

            text = masked;
        }

        return ClockTime().Replace(TimeToken().Replace(text, TimeMark), TimeMark);
    }

    /// <summary>
    /// The validator's absolute path: a <c>/</c> at the start or after a space, quote, opening bracket, <c>=</c>,
    /// <c>,</c> or <c>;</c>, followed by a character that is neither a space nor a slash; or a Windows drive path.
    /// </summary>
    [GeneratedRegex(@"(?:^|[\s""'(\[=,;])/[^\s/]|(?<![A-Za-z0-9])[A-Za-z]:\\", RegexOptions.CultureInvariant)]
    public static partial Regex AbsolutePath();

    /// <summary>The validator's clock time: an ISO 8601 date and time, or a time of day with seconds, inside a string.</summary>
    [GeneratedRegex(@"[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}|(?<![0-9])[0-9]{1,2}:[0-9]{2}:[0-9]{2}(?![0-9])", RegexOptions.CultureInvariant)]
    public static partial Regex ClockTime();

    /// <summary><paramref name="path"/> replaced by <paramref name="name"/> where it stands whole.</summary>
    private static string ReplaceWhole(string text, string path, string name)
    {
        if (path.Length == 0)
        {
            return text;
        }

        var from = 0;
        var builder = (System.Text.StringBuilder?)null;
        int at;
        while ((at = text.IndexOf(path, from, StringComparison.Ordinal)) >= 0)
        {
            var end = at + path.Length;
            if (end < text.Length && IsNameCharacter(text[end]))
            {
                builder ??= new System.Text.StringBuilder(text.Length);
                builder.Append(text, from, end - from);
                from = end;
                continue;
            }

            builder ??= new System.Text.StringBuilder(text.Length);
            builder.Append(text, from, at - from).Append(name);
            from = end;
        }

        return builder is null ? text : builder.Append(text, from, text.Length - from).ToString();
    }

    /// <summary>Whether <paramref name="c"/> continues a file name, so a root followed by it is part of a longer name.</summary>
    private static bool IsNameCharacter(char c) => char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or '+' or '~';

    /// <summary>
    /// An absolute path where <see cref="AbsolutePath"/> finds one, from its slash (or drive letter) to the next space,
    /// quote, bracket, colon, comma or semicolon.
    /// </summary>
    [GeneratedRegex(@"(?<=^|[\s""'(\[=,;])/[^\s/][^\s""'()\[\]:,;]*|(?<![A-Za-z0-9])[A-Za-z]:\\[^\s""'()\[\]:,;]*", RegexOptions.CultureInvariant)]
    private static partial Regex PathToken();

    /// <summary>A clock time with what follows it: an ISO 8601 date and time with its seconds, fraction and offset, or a time of day with its fraction.</summary>
    [GeneratedRegex(@"[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}(?::[0-9]{2}(?:\.[0-9]+)?)?(?:Z|[+-][0-9]{2}:?[0-9]{2})?|(?<![0-9])[0-9]{1,2}:[0-9]{2}:[0-9]{2}(?:\.[0-9]+)?(?![0-9])", RegexOptions.CultureInvariant)]
    private static partial Regex TimeToken();
}
