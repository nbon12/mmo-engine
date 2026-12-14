using System.Collections.Immutable;
using System.IO.Hashing;
using System.Security.Cryptography;
using System.Text;

namespace MmoEngine.SimCore.Vehicles.Server;

/// <summary>
/// The engine identity's fingerprint (FR-002; specs/016-vehicle-physics-selection/contracts/engine-adapter.md#engine-identity;
/// data-model.md, Engine identity): XxHash64 (seed 0) over the pin file's canonical JSON
/// (<see cref="PinFile.CanonicalJson"/>: members in file order, no whitespace between tokens, numbers and
/// strings as the file writes them, then one LF) followed, for each path in <c>identityInputs</c> in order,
/// by the path's UTF-8 bytes, a zero byte and the file's SHA-256 (its 32 bytes). For the fixture, the
/// canonical JSON leaves out the pin file's <c>fault</c> member, and the fault in effect follows, as its
/// code's UTF-8 bytes and a zero byte, unless it is <c>none</c> or identity-preserving. The fault in effect is
/// the <c>--fault</c> value when one is given, else that member. So a model fault gives the fixture the same
/// new identity whether it comes from the pin file or from <c>--fault</c>, and an identity-preserving fault
/// keeps the unfaulted identity and its streams.
/// </summary>
public static class EngineIdentityFingerprint
{
    /// <summary>
    /// The identity-preserving faults (data-model.md, Fixture engine and fault table): the two browser-only
    /// faults, which act through the agreement manifest's <c>injectedFault</c> and are inert on the server.
    /// </summary>
    public static ImmutableArray<string> IdentityPreservingFaults { get; } = ["browser-perturb-step-15", "browser-hidden-accumulator"];

    /// <summary>
    /// The fingerprint of the pin file at <paramref name="pinFile"/>, whose identity inputs are read under
    /// <paramref name="inputRoot"/> (the repository root for a committed pin file), with
    /// <paramref name="fault"/> as the <c>--fault</c> value, or null for the pin file's own <c>fault</c> member.
    /// </summary>
    /// <exception cref="IOException">The pin file or an identity input cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The pin file or an identity input may not be read.</exception>
    /// <exception cref="InvalidDataException">The pin file is refused (<see cref="PinFile.Read"/>).</exception>
    /// <exception cref="ArgumentException"><paramref name="fault"/> is given for an engine other than the fixture, or is not a fault code (then not a model fault of the fault table, which the message says).</exception>
    public static ulong Compute(string pinFile, string inputRoot, string? fault = null) =>
        Compute(PinFile.Read(pinFile), inputRoot, fault);

    /// <summary>The fingerprint of <paramref name="pin"/>, as <see cref="Compute(string, string, string?)"/>.</summary>
    /// <exception cref="IOException">An identity input cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">An identity input may not be read.</exception>
    /// <exception cref="ArgumentException"><paramref name="fault"/> is given for an engine other than the fixture, or is not a fault code (then not a model fault of the fault table, which the message says).</exception>
    public static ulong Compute(PinFile pin, string inputRoot, string? fault = null)
    {
        ArgumentNullException.ThrowIfNull(pin);
        ArgumentException.ThrowIfNullOrEmpty(inputRoot);
        var inEffect = FaultInEffect(pin, fault);

        var hash = new XxHash64(0);
        hash.Append(pin.CanonicalJson);
        foreach (var input in pin.IdentityInputs)
        {
            hash.Append(Encoding.UTF8.GetBytes(input));
            hash.Append([0]);
            using var stream = new FileStream(Path.Combine(inputRoot, Path.Combine(input.Split('/'))), FileMode.Open, FileAccess.Read, FileShare.Read);
            hash.Append(SHA256.HashData(stream));
        }

        if (!PreservesIdentity(inEffect))
        {
            hash.Append(Encoding.UTF8.GetBytes(inEffect));
            hash.Append([0]);
        }

        return hash.GetCurrentHashAsUInt64();
    }

    /// <summary>
    /// The fault in effect for <paramref name="pin"/>: <paramref name="fault"/> when given, else the pin file's
    /// <c>fault</c> member, else <see cref="PinFile.NoFault"/> (every engine but the fixture).
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="fault"/> is given for an engine other than the fixture, or is not a fault code (then not a model fault of the fault table, which the message says).</exception>
    public static string FaultInEffect(PinFile pin, string? fault)
    {
        ArgumentNullException.ThrowIfNull(pin);
        if (fault is null)
        {
            return pin.Fault ?? PinFile.NoFault;
        }

        if (!string.Equals(pin.Engine, EngineCatalog.Fixture, StringComparison.Ordinal))
        {
            throw new ArgumentException($"--fault is for the {EngineCatalog.Fixture} engine only, not {pin.Engine}.");
        }

        if (!IsFaultCode(fault))
        {
            // Only the fixture reaches this line, and a code of another shape is never one of its fault table's model codes,
            // so the refusal is the table's own (contracts/vehicles-cli.md, Faults); the shape keeps the hashed bytes free of
            // a zero byte. No parameter name: the command prints this line after "--fault <code>: ".
            throw new ArgumentException($"\"{fault}\" is not a model fault of the {EngineCatalog.Fixture} engine's fault table; the {EngineCatalog.Fixture} engine runs only the table's model faults (kind \"model\")");
        }

        return fault;
    }

    /// <summary>Whether <paramref name="fault"/> leaves the identity as it is: <c>none</c>, or an identity-preserving fault.</summary>
    public static bool PreservesIdentity(string fault) =>
        string.Equals(fault, PinFile.NoFault, StringComparison.Ordinal)
        || IdentityPreservingFaults.Contains(fault, StringComparer.Ordinal);

    /// <summary>
    /// Whether <paramref name="code"/> has a fault code's shape: lowercase ASCII letters and digits in runs
    /// joined by single hyphens, such as <c>weak-brake</c> or <c>browser-perturb-step-15</c>. Which codes exist
    /// is the fault table's business; the shape keeps the hashed bytes free of a zero byte.
    /// </summary>
    public static bool IsFaultCode(string? code)
    {
        if (string.IsNullOrEmpty(code) || code[0] == '-' || code[^1] == '-')
        {
            return false;
        }

        for (var i = 0; i < code.Length; i++)
        {
            var c = code[i];
            var valid = c is (>= 'a' and <= 'z') or (>= '0' and <= '9') || (c == '-' && code[i - 1] != '-');
            if (!valid)
            {
                return false;
            }
        }

        return true;
    }
}
