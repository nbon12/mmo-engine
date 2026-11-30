using System;

namespace MmoEngine.SimCore.Vehicles.Fixture;

/// <summary>
/// Makes the fixture's engine instances (FR-035; specs/016-vehicle-physics-selection/contracts/engine-adapter.md#interface):
/// every world gets its own <see cref="FixtureEngine"/>, with this factory's identity and fault. The server
/// builds it through <c>EngineCatalog</c>, which reads the identity from
/// <c>simcore/vehicles/engines/fixture.json</c> and the fault in effect (contracts/engine-adapter.md#engine-identity).
/// </summary>
public sealed class FixtureEngineFactory : IVehicleEngineFactory
{
    /// <summary>A factory whose engines report <paramref name="identity"/> and run with <paramref name="fault"/>.</summary>
    /// <exception cref="ArgumentException"><paramref name="identity"/> is not the fixture's (<see cref="EngineCode.Fixture"/>, with a release).</exception>
    public FixtureEngineFactory(EngineIdentity identity, FaultCode fault)
    {
        if (identity.Engine != EngineCode.Fixture || identity.Release is null)
        {
            throw new ArgumentException("The fixture's factory takes the fixture's identity: engine Fixture, with a release.", nameof(identity));
        }

        Identity = identity;
        Fault = fault;
    }

    /// <summary>The identity every engine of this factory reports.</summary>
    public EngineIdentity Identity { get; }

    /// <summary>The fault every engine of this factory runs with.</summary>
    public FaultCode Fault { get; }

    /// <summary>A new, unloaded fixture engine for one world.</summary>
    public IVehicleEngine Create() => new FixtureEngine(Identity, Fault);
}
