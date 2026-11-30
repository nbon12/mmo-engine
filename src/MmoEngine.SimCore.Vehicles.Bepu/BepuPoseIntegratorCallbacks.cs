using System.Numerics;
using BepuPhysics;
using BepuUtilities;

namespace MmoEngine.SimCore.Vehicles.Bepu;

/// <summary>
/// Bepu's pose-integrator callbacks for the vehicle world (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#adapters):
/// gravity (0, −<c>gravity</c>, 0) and nothing else, with <see cref="AngularIntegrationMode.Nonconserving"/> angular
/// integration. No damping, since the core's vehicle model applies every force but gravity and the contacts.
/// </summary>
/// <remarks>
/// Unconstrained chassis (airborne, or touching nothing) are integrated over the solver's substeps like constrained
/// ones (<see cref="AllowSubstepsForUnconstrainedBodies"/> true), so every chassis follows one integration whatever its
/// contacts, and a chassis that meets the ground mid-step was integrated the same way up to that substep. Gravity is
/// added lane by lane, as the product of the broadcast −<c>gravity</c> and the substep's broadcast length, with the
/// lane-wise operators the numerics exemption admits.
/// </remarks>
internal struct BepuPoseIntegratorCallbacks : IPoseIntegratorCallbacks
{
    private readonly Vector<float> _gravityY;

    /// <summary>Callbacks that pull every chassis down at <paramref name="gravity"/> m/s², the configuration's <c>gravity</c>.</summary>
    public BepuPoseIntegratorCallbacks(float gravity)
    {
        _gravityY = new Vector<float>(-gravity);
    }

    /// <summary>The pin file's <c>angularIntegration</c>: <see cref="AngularIntegrationMode.Nonconserving"/>.</summary>
    public readonly AngularIntegrationMode AngularIntegrationMode => AngularIntegrationMode.Nonconserving;

    /// <summary>True: a chassis with no constraint is integrated over the solver's substeps too.</summary>
    public readonly bool AllowSubstepsForUnconstrainedBodies => true;

    /// <summary>False: the vehicle world has no kinematic body.</summary>
    public readonly bool IntegrateVelocityForKinematics => false;

    /// <summary>Nothing to set up: the callbacks read no simulation state.</summary>
    public readonly void Initialize(Simulation simulation)
    {
    }

    /// <summary>Nothing to prepare: gravity is scaled by each substep's own length in <see cref="IntegrateVelocity"/>.</summary>
    public readonly void PrepareForIntegration(float dt)
    {
    }

    /// <summary>Adds gravity over the substep to each lane's linear velocity.</summary>
    public readonly void IntegrateVelocity(
        Vector<int> bodyIndices,
        Vector3Wide position,
        QuaternionWide orientation,
        BodyInertiaWide localInertia,
        Vector<int> integrationMask,
        int workerIndex,
        Vector<float> dt,
        ref BodyVelocityWide velocity)
    {
        velocity.Linear.Y = velocity.Linear.Y + (_gravityY * dt);
    }
}
