using System;

namespace MmoEngine.SimCore.Vehicles.Bepu;

/// <summary>
/// Makes Bepu's engine instances (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#interface): every
/// world gets its own <see cref="BepuEngine"/>, with this factory's identity. It is built only by a host that knows its
/// platform: on the server by <c>EngineCatalog</c>, which runs Bepu's vector guard (<c>VectorWidthGuard.Require128()</c>,
/// research R8) first and reads the identity from <c>simcore/vehicles/engines/bepu.json</c>, and in the browser by
/// Bepu's WebAssembly host.
/// </summary>
public sealed class BepuEngineFactory : IVehicleEngineFactory
{
    /// <summary>A factory whose engines report <paramref name="identity"/>.</summary>
    /// <exception cref="ArgumentException"><paramref name="identity"/> is not Bepu's (<see cref="EngineCode.Bepu"/>, with a release).</exception>
    public BepuEngineFactory(EngineIdentity identity)
    {
        if (identity.Engine != EngineCode.Bepu || identity.Release is null)
        {
            throw new ArgumentException("Bepu's factory takes Bepu's identity: engine Bepu, with a release.", nameof(identity));
        }

        Identity = identity;
    }

    /// <summary>The identity every engine of this factory reports.</summary>
    public EngineIdentity Identity { get; }

    /// <summary>A new, unloaded Bepu engine for one world.</summary>
    public IVehicleEngine Create() => new BepuEngine(Identity);
}
