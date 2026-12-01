using System.Text;

namespace MmoEngine.SimCore.Cli;

/// <summary>
/// Writes files atomically (specs/015-shared-simulation-core/contracts/simcore-cli.md#settings-output-and-exit-codes):
/// the content goes to <c>&lt;name&gt;.&lt;guid&gt;.tmp</c> in the target's directory, is flushed, and
/// the temporary file is then renamed over the target, so an interrupted run never leaves a half-written
/// file. On any exception the temporary file is deleted and the exception rethrown, and the target keeps
/// what it held before.
/// </summary>
internal static class AtomicFile
{
    /// <summary>Creates or replaces <paramref name="path"/> with exactly <paramref name="bytes"/>.</summary>
    public static void WriteAllBytes(string path, byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        Write(path, stream => stream.Write(bytes));
    }

    /// <summary>Creates or replaces <paramref name="path"/> with <paramref name="text"/> as UTF-8, without a byte order mark.</summary>
    public static void WriteAllText(string path, string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        WriteAllBytes(path, Encoding.UTF8.GetBytes(text));
    }

    /// <summary>
    /// Creates or replaces <paramref name="path"/> with what <paramref name="write"/> writes to the
    /// stream it is given. The stream is a new temporary file beside the target.
    /// </summary>
    public static void Write(string path, Action<Stream> write)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(write);
        var target = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(target)
            ?? throw new ArgumentException($"'{path}' names no file in a directory.", nameof(path));
        var temp = Path.Combine(directory, $"{Path.GetFileName(target)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, target, overwrite: true);
        }
        catch
        {
            DeleteQuietly(temp);
            throw;
        }
    }

    /// <summary>
    /// Writes <paramref name="bytes"/> to a temporary file beside <paramref name="path"/> and flushes it, without touching
    /// the target: the first half of a write that must land together with others (016's <c>vehicles checks</c>, whose
    /// <c>--out</c> and <c>--json</c> are both written or neither). <see cref="Staged.Commit"/> renames it over the target;
    /// disposing a staged file that was not committed deletes it, so a caller that stages every file first and commits
    /// only once all are staged leaves every target as it was when any staging fails. A target that is a directory is
    /// refused here, before anything is committed, since the rename would refuse it.
    /// </summary>
    /// <exception cref="IOException">The temporary file cannot be written, or the target is a directory.</exception>
    /// <exception cref="UnauthorizedAccessException">The temporary file may not be written.</exception>
    public static Staged Stage(string path, byte[] bytes)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(bytes);
        var target = Path.GetFullPath(path);
        if (Directory.Exists(target))
        {
            throw new IOException($"'{path}' is a directory.");
        }

        var directory = Path.GetDirectoryName(target)
            ?? throw new ArgumentException($"'{path}' names no file in a directory.", nameof(path));
        var temp = Path.Combine(directory, $"{Path.GetFileName(target)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }
        catch
        {
            DeleteQuietly(temp);
            throw;
        }

        return new Staged(temp, target);
    }

    /// <summary>Deletes the temporary file if it exists; a failure to delete must not hide the write's exception.</summary>
    private static void DeleteQuietly(string temp)
    {
        try
        {
            File.Delete(temp);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The original exception is the one the caller needs; a leftover .tmp file is harmless.
        }
    }

    /// <summary>A file <see cref="Stage"/> wrote beside its target, renamed over it by <see cref="Commit"/>.</summary>
    public sealed class Staged : IDisposable
    {
        private readonly string temp;
        private readonly string target;
        private bool done;

        internal Staged(string temp, string target)
        {
            this.temp = temp;
            this.target = target;
        }

        /// <summary>Renames the staged file over its target. On failure the staged file is deleted and the target keeps what it held.</summary>
        public void Commit()
        {
            ObjectDisposedException.ThrowIf(done, this);
            done = true;
            try
            {
                File.Move(temp, target, overwrite: true);
            }
            catch
            {
                DeleteQuietly(temp);
                throw;
            }
        }

        /// <summary>Deletes the staged file unless it was committed.</summary>
        public void Dispose()
        {
            if (!done)
            {
                done = true;
                DeleteQuietly(temp);
            }
        }
    }
}
