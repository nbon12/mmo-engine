using System;

namespace MmoEngine.SimCore.Vehicles;

/// <summary>
/// Which engine build a world steps with (specs/016-vehicle-physics-selection/data-model.md#engine-identity,
/// contracts/engine-adapter.md#engine-identity): the engine's code, its pinned release and the fingerprint of
/// its pin file and listed build inputs. Every vehicle stream carries the identity it was recorded with, and
/// a stream whose identity differs from the build's is NotComparable (FR-014). Two identities are equal when
/// all three members are (the release compared ordinally).
/// </summary>
/// <remarks>
/// The release is checked at construction, and by <c>with</c>: 1 to <see cref="MaxReleaseLength"/> printable
/// ASCII characters (0x21 to 0x7E), so it always fits the version 2 stream header's release field
/// (contracts/vehicle-formats.md, <c>releaseLength</c> in [1, 32]) and its byte count is its length. The
/// <c>default</c> identity, which a version 1 stream decodes with, has a null release.
/// </remarks>
/// <param name="Engine">The engine's code.</param>
/// <param name="Release">The pinned release, for example <c>v5.7.0</c> or <c>fixture-1</c>.</param>
/// <param name="Fingerprint">XxHash64 over the pin file and its listed build inputs.</param>
public readonly record struct EngineIdentity(EngineCode Engine, string Release, ulong Fingerprint)
{
    /// <summary>The longest release, in bytes (and characters, since it is ASCII).</summary>
    public const int MaxReleaseLength = 32;

    /// <summary>The lowest character a release may hold: <c>!</c>.</summary>
    private const char FirstPrintable = '!';

    /// <summary>The highest character a release may hold: <c>~</c>.</summary>
    private const char LastPrintable = '~';

    private readonly string _release = CheckRelease(Release);

    /// <summary>The pinned release: 1 to 32 printable ASCII characters (0x21 to 0x7E).</summary>
    /// <exception cref="ArgumentNullException">The release is null.</exception>
    /// <exception cref="ArgumentException">The release is empty, longer than 32 characters, or holds a character outside 0x21 to 0x7E.</exception>
    public string Release
    {
        get => _release;
        init => _release = CheckRelease(value);
    }

    private static string CheckRelease(string release)
    {
        ArgumentNullException.ThrowIfNull(release, nameof(Release));
        if (release.Length < 1 || release.Length > MaxReleaseLength)
        {
            throw new ArgumentException("A release is 1 to 32 printable ASCII characters (0x21 to 0x7E).", nameof(Release));
        }

        foreach (var c in release)
        {
            if (c < FirstPrintable || c > LastPrintable)
            {
                throw new ArgumentException("A release is 1 to 32 printable ASCII characters (0x21 to 0x7E).", nameof(Release));
            }
        }

        return release;
    }
}
