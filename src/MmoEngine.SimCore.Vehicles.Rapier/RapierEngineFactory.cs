using System;

namespace MmoEngine.SimCore.Vehicles.Rapier;

/// <summary>
/// Makes Rapier's engine instances (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#native-abi, Binding
/// choice): every world gets its own <see cref="RapierEngine"/>, with this factory's identity, over the binding this factory
/// was given. The adapter makes no platform query (<c>OperatingSystem</c> stays at Error under MMO1008): the host that
/// builds the factory knows its platform and passes <see cref="RapierNativeCalls"/> on the server or
/// <see cref="RapierJsCalls"/> in the browser. While Rapier is not built (its fit check fails criterion (c), research R12),
/// no host constructs it.
/// </summary>
public sealed class RapierEngineFactory : IVehicleEngineFactory
{
    private readonly IVehicleEngineCalls _calls;

    /// <summary>A factory whose engines report <paramref name="identity"/> and call only <paramref name="calls"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="calls"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="identity"/> is not Rapier's (<see cref="EngineCode.Rapier"/>, with a release).</exception>
    public RapierEngineFactory(IVehicleEngineCalls calls, EngineIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(calls);
        if (identity.Engine != EngineCode.Rapier || identity.Release is null)
        {
            throw new ArgumentException("Rapier's factory takes Rapier's identity: engine Rapier, with a release.", nameof(identity));
        }

        _calls = calls;
        Identity = identity;
    }

    /// <summary>The identity every engine of this factory reports.</summary>
    public EngineIdentity Identity { get; }

    /// <summary>A new, unloaded Rapier engine for one world, over this factory's binding.</summary>
    public IVehicleEngine Create() => new RapierEngine(_calls, Identity);
}
