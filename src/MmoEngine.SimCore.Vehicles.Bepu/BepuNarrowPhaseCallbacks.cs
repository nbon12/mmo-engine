using BepuPhysics;
using BepuPhysics.Collidables;
using BepuPhysics.CollisionDetection;
using BepuPhysics.Constraints;

namespace MmoEngine.SimCore.Vehicles.Bepu;

/// <summary>
/// Bepu's narrow-phase callbacks for the vehicle world (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#adapters):
/// every pair with a chassis in it makes contacts, and every contact gets the chassis friction μ_c, Bepu's contact
/// spring <c>SpringSettings(30, 1)</c> and a maximum recovery velocity of 2 m/s. Bepu's contacts are springs with no
/// restitution term, so restitution is 0, as for every engine. The friction is the compiled configuration's
/// <c>chassisFriction</c>, set when the adapter creates its <see cref="Simulation"/> at <c>Load</c>; the callbacks keep
/// nothing else and change nothing while stepping.
/// </summary>
internal struct BepuNarrowPhaseCallbacks : INarrowPhaseCallbacks
{
    /// <summary>Bepu's contact spring frequency, Hz (the pin file's <c>contactSpringFrequency</c>).</summary>
    public const float ContactSpringFrequency = 30f;

    /// <summary>Bepu's contact spring damping ratio (the pin file's <c>contactSpringDampingRatio</c>).</summary>
    public const float ContactSpringDampingRatio = 1f;

    /// <summary>The fastest a contact pushes penetrating bodies apart, m/s (the pin file's <c>maximumRecoveryVelocity</c>).</summary>
    public const float MaximumRecoveryVelocity = 2f;

    private readonly float _friction;

    /// <summary>Callbacks that give every contact the friction <paramref name="friction"/>, the configuration's μ_c.</summary>
    public BepuNarrowPhaseCallbacks(float friction)
    {
        _friction = friction;
    }

    /// <summary>Nothing to set up: the callbacks read no simulation state.</summary>
    public readonly void Initialize(Simulation simulation)
    {
    }

    /// <summary>A pair makes contacts when either side is a chassis; the one static never meets itself.</summary>
    public readonly bool AllowContactGeneration(int workerIndex, CollidableReference a, CollidableReference b, ref float speculativeMargin) =>
        a.Mobility == CollidableMobility.Dynamic || b.Mobility == CollidableMobility.Dynamic;

    /// <summary>Every contact gets μ_c, the contact spring and the maximum recovery velocity, and is kept.</summary>
    public readonly bool ConfigureContactManifold<TManifold>(int workerIndex, CollidablePair pair, ref TManifold manifold, out PairMaterialProperties pairMaterial)
        where TManifold : unmanaged, IContactManifold<TManifold>
    {
        pairMaterial = new PairMaterialProperties(
            _friction,
            MaximumRecoveryVelocity,
            new SpringSettings(ContactSpringFrequency, ContactSpringDampingRatio));
        return true;
    }

    /// <summary>Every child pair of a compound or mesh pair makes contacts.</summary>
    public readonly bool AllowContactGeneration(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB) => true;

    /// <summary>Every child manifold is kept; the pair's material comes from the outer callback.</summary>
    public readonly bool ConfigureContactManifold(int workerIndex, CollidablePair pair, int childIndexA, int childIndexB, ref ConvexContactManifold manifold) => true;

    /// <summary>Nothing to release.</summary>
    public readonly void Dispose()
    {
    }
}
