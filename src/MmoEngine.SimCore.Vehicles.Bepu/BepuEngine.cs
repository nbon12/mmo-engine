using System;
using System.Numerics;
using BepuPhysics;
using BepuPhysics.Collidables;
using BepuUtilities;
using BepuUtilities.Memory;
using MmoEngine.SimCore.Geometry;

namespace MmoEngine.SimCore.Vehicles.Bepu;

/// <summary>
/// BepuPhysics2 behind <see cref="IVehicleEngine"/> (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#adapters;
/// research.md R4, R5, R7): one <see cref="Simulation"/> per world, stepped on the calling thread with no thread
/// dispatcher, holding the core's static triangles as one <see cref="Mesh"/> and one chassis body per vehicle.
/// </summary>
/// <remarks>
/// <para>
/// <b>Settings</b> (the pin file's <c>engineSettings</c>): <c>SolveDescription(velocityIterations 4, substeps 4)</c>;
/// <c>ContinuousDetection.Continuous</c> on each chassis; every contact's friction μ_c, spring <c>SpringSettings(30, 1)</c>
/// and maximum recovery velocity 2 m/s (<see cref="BepuNarrowPhaseCallbacks"/>); gravity and
/// <see cref="AngularIntegrationMode.Nonconserving"/> angular integration (<see cref="BepuPoseIntegratorCallbacks"/>);
/// a sleep threshold of −1, so no chassis ever sleeps; and <see cref="NoOpRefinementScheduler"/> for both broad-phase
/// trees.
/// </para>
/// <para>
/// <b>Statics</b> (research R4): every kept triangle of the core, in triangle-ID order, in one <see cref="Mesh"/> of scale
/// 1 at the origin with the identity orientation. Bepu's triangles are one-sided with their front opposite the
/// right-handed normal (B − A) × (C − A), so a heightfield triangle, whose (B − A) × (C − A) points up, is stored as
/// (A, C, B), and a double-sided mesh triangle twice, as (A, B, C) and then (A, C, B). Bepu stores the vertices bit for
/// bit. A world with no triangle has no static.
/// </para>
/// <para>
/// <b>Chassis</b>: a <see cref="Compound"/> with one unrounded <see cref="Box"/> child of the configured half-extents,
/// at (0, <c>chassisOffsetY</c>, 0) from the body origin with the identity orientation, so the body origin, which Bepu
/// integrates about, is exactly the centre of mass the core's state holds. Its inverse mass and diagonal inverse
/// inertia are the compiled configuration's, never the shape's.
/// </para>
/// <para>
/// <b>History-free mode</b> (research R5): before every <c>Timestep</c>, <see cref="Step"/> calls
/// <see cref="Simulation.Clear"/>, clears <c>Simulation.NarrowPhase.PairCache.Mapping</c> (which <c>Clear</c> leaves
/// pointing at removed constraints), re-adds the cached mesh and chassis shapes in a fixed order and the one static,
/// then the bodies in ascending vehicle ID with the poses and velocities it was given. Nothing a step computes
/// survives it but the buffers' capacities, so two instances given the same inputs give the same bits and a world
/// reloaded from its canonical state steps on as the original does. <see cref="BeforeTimestep"/>, when set, is called
/// once between the rebuild and the <c>Timestep</c>.
/// </para>
/// <para>
/// <b>Ownership</b> (contracts/engine-adapter.md#interface): the world-owned <see cref="BufferPool"/> and the
/// <see cref="Simulation"/> are made by <see cref="Load"/>, which first releases any earlier ones, so a reload starts
/// from nothing; <see cref="Dispose"/> disposes the simulation and clears the pool, whose native memory no finalizer
/// frees, and may be called more than once.
/// </para>
/// <para>
/// <b>Allocation</b> (FR-025, research R17, tasks.md T105): every buffer is sized at <see cref="Load"/>, from the
/// configuration's <c>maxVehicles</c> and the static triangles: the simulation's capacities (one body and one island per
/// vehicle, <see cref="ConstraintsPerVehicle"/> constraints per vehicle, one static and one shape per type), the mesh's
/// triangles, the chassis compound's child, the vehicle IDs and body handles, and the pool itself, which
/// <see cref="Load"/>'s sizing step fills: one <c>Timestep</c> of <c>maxVehicles</c> chassis packed so every neighbour
/// overlaps, then cleared. Bepu's pool grows its own managed block and free-slot tables whenever a step takes more of
/// a buffer size than any step before it, which a new pairing of solver batch and contact type does; after the sizing
/// step, the pool's free slots hold what a world of the configured vehicles takes. <see cref="Load"/> and
/// <see cref="Begin"/> may allocate; <see cref="Step"/> clears and rebuilds into those capacities and, once warmed up,
/// allocates no managed memory, which <c>VehicleStepAllocationTests</c> measures.
/// </para>
/// <para>
/// Refusals and faults carry the adapter's own detail codes: <see cref="EngineResultCode.LoadRefused"/> with
/// <see cref="NonFiniteTriangleDetail"/> from <see cref="Load"/>, and with <see cref="NotLoadedDetail"/>,
/// <see cref="TooManyVehiclesDetail"/> or <see cref="VehicleIdsDetail"/> from <see cref="Begin"/>; and
/// <see cref="EngineResultCode.Faulted"/> with <see cref="NotLoadedDetail"/>, <see cref="NotBegunDetail"/>,
/// <see cref="BodiesDetail"/> or <see cref="SubstepLengthDetail"/> from <see cref="Step"/>.
/// </para>
/// </remarks>
public sealed class BepuEngine : IVehicleEngine
{
    /// <summary><see cref="Load"/>: a triangle has a vertex that is not finite.</summary>
    public const int NonFiniteTriangleDetail = 1;

    /// <summary><see cref="Begin"/> or <see cref="Step"/> before any <see cref="Load"/>, or after <see cref="Dispose"/>.</summary>
    public const int NotLoadedDetail = 2;

    /// <summary><see cref="Begin"/>: more vehicles than the configuration's <c>maxVehicles</c>.</summary>
    public const int TooManyVehiclesDetail = 3;

    /// <summary><see cref="Begin"/>: the vehicle IDs are not strictly ascending in [1, 65535].</summary>
    public const int VehicleIdsDetail = 4;

    /// <summary><see cref="Step"/> before a <see cref="Begin"/> since the last <see cref="Load"/>.</summary>
    public const int NotBegunDetail = 5;

    /// <summary><see cref="Step"/>: the bodies' count or IDs differ from <see cref="Begin"/>'s, or the output's length from the input's.</summary>
    public const int BodiesDetail = 6;

    /// <summary><see cref="Step"/>: the substep length is not a positive finite number, which Bepu's <c>Timestep</c> refuses.</summary>
    public const int SubstepLengthDetail = 7;

    /// <summary>The solver's velocity iterations per solver substep (the pin file's <c>velocityIterations</c>).</summary>
    public const int VelocityIterations = 4;

    /// <summary>The solver's substeps per <c>Timestep</c> (the pin file's <c>substeps</c>).</summary>
    public const int SolverSubsteps = 4;

    /// <summary>The chassis's sleep threshold (the pin file's <c>sleepThreshold</c>): negative, so no chassis ever sleeps.</summary>
    public const float SleepThreshold = -1f;

    /// <summary>The highest vehicle ID (data-model.md, Conventions).</summary>
    private const uint MaxVehicleId = 65535;

    /// <summary>The constraints the simulation is first sized for per vehicle, the core's contact capacity per vehicle.</summary>
    private const int ConstraintsPerVehicle = 8;

    /// <summary>
    /// The sizing step's lattice spacing, in chassis half-extents per axis: 1.5, so neighbouring boxes 2 half-extents wide
    /// overlap by a quarter of their width on every axis.
    /// </summary>
    private const float SizingSpacing = 1.5f;

    private static readonly EngineResult Ok = new(EngineResultCode.Ok, 0);

    /// <summary>
    /// The sizing step's chassis orientations, in turn: the identity and 45 degrees about X, Y and Z, so packed boxes
    /// meet face to face, edge to face and corner to face and their manifolds take every contact count.
    /// </summary>
    private static readonly Quaternion[] SizingOrientations =
    [
        Quaternion.Identity,
        new(0.38268343f, 0f, 0f, 0.9238795f),
        new(0f, 0.38268343f, 0f, 0.9238795f),
        new(0f, 0f, 0.38268343f, 0.9238795f),
    ];

    private BufferPool? _pool;
    private Simulation? _simulation;
    private Mesh _mesh;
    private bool _hasMesh;
    private Box _chassis;
    private Compound _compound;
    private BodyInertia _inertia;
    private int _maxVehicles;
    private uint[] _ids = [];
    private BodyHandle[] _handles = [];
    private int _count;
    private bool _begun;

    /// <summary>An unloaded engine with <paramref name="identity"/>; <see cref="BepuEngineFactory"/> makes them.</summary>
    internal BepuEngine(EngineIdentity identity)
    {
        Identity = identity;
    }

    /// <summary>Bepu's identity: <see cref="EngineCode.Bepu"/>, its pin file's release and fingerprint.</summary>
    public EngineIdentity Identity { get; }

    /// <summary>
    /// Called by <see cref="Step"/> exactly once per call, after the history-free rebuild and immediately before
    /// <c>Simulation.Timestep</c>, with this engine's <see cref="Simulation"/>; null by default. <see cref="Load"/> and
    /// <see cref="Begin"/> never call it. It exists so tests can observe the rebuild (tasks.md T067).
    /// </summary>
    public Action<Simulation>? BeforeTimestep { get; set; }

    /// <summary>
    /// Releases any earlier simulation and pool, then builds this world's: a <see cref="BufferPool"/>, a
    /// <see cref="Simulation"/> sized for the configuration's <c>maxVehicles</c>, the static <see cref="Mesh"/> of
    /// <paramref name="triangles"/> (the core's kept triangles, in triangle-ID order), the chassis shape, and the vehicle
    /// IDs and body handles for <c>maxVehicles</c>; then sizes the pool with one step of <c>maxVehicles</c> packed chassis
    /// (the sizing step, tasks.md T105). Discards any bodies, so a later <see cref="Step"/> needs a new
    /// <see cref="Begin"/>.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="config"/> is null.</exception>
    public EngineResult Load(ReadOnlySpan<StaticTriangle> triangles, CompiledVehicleConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Release();
        var stored = 0;
        for (var i = 0; i < triangles.Length; i++)
        {
            ref readonly var triangle = ref triangles[i];
            if (!IsFinite(triangle.A) || !IsFinite(triangle.B) || !IsFinite(triangle.C))
            {
                return new EngineResult(EngineResultCode.LoadRefused, NonFiniteTriangleDetail);
            }

            stored += triangle.Kind == StaticTriangleKind.HeightfieldUp ? 1 : 2;
        }

        var maxVehicles = config.MaxVehicles;
        var pool = new BufferPool();
        var sizes = new SimulationAllocationSizes
        {
            Bodies = maxVehicles,
            Statics = 1,
            Islands = maxVehicles,
            ShapesPerType = 1,
            Constraints = maxVehicles * ConstraintsPerVehicle,
            ConstraintsPerTypeBatch = maxVehicles * ConstraintsPerVehicle,
            ConstraintCountPerBodyEstimate = ConstraintsPerVehicle,
        };
        var simulation = Simulation.Create(
            pool,
            new BepuNarrowPhaseCallbacks(config.ChassisFriction),
            new BepuPoseIntegratorCallbacks(config.Gravity),
            new SolveDescription(VelocityIterations, SolverSubsteps),
            null,
            sizes);
        simulation.BroadPhase.ActiveRefinementSchedule = NoOpRefinementScheduler.Schedule;
        simulation.BroadPhase.StaticRefinementSchedule = NoOpRefinementScheduler.Schedule;

        if (stored > 0)
        {
            pool.Take<Triangle>(stored, out var buffer);
            var next = 0;
            for (var i = 0; i < triangles.Length; i++)
            {
                ref readonly var triangle = ref triangles[i];
                var a = ToVector3(triangle.A);
                var b = ToVector3(triangle.B);
                var c = ToVector3(triangle.C);
                if (triangle.Kind == StaticTriangleKind.HeightfieldUp)
                {
                    buffer[next++] = new Triangle(a, c, b);
                }
                else
                {
                    buffer[next++] = new Triangle(a, b, c);
                    buffer[next++] = new Triangle(a, c, b);
                }
            }

            _mesh = new Mesh(buffer, new Vector3(1f, 1f, 1f), pool);
            _hasMesh = true;
        }

        var half = config.ChassisHalfExtents;
        _chassis = new Box { HalfWidth = half.X, HalfHeight = half.Y, HalfLength = half.Z };
        pool.Take<CompoundChild>(1, out var children);
        children[0] = new CompoundChild
        {
            LocalOrientation = Quaternion.Identity,
            LocalPosition = new Vector3(0f, config.ChassisOffsetY, 0f),
        };
        _compound = new Compound(children);

        var inverseInertia = config.InverseInertia;
        _inertia = new BodyInertia
        {
            InverseMass = 1f / config.MassKg,
            InverseInertiaTensor = new Symmetric3x3
            {
                XX = inverseInertia.X,
                YX = 0f,
                YY = inverseInertia.Y,
                ZX = 0f,
                ZY = 0f,
                ZZ = inverseInertia.Z,
            },
        };

        if (_ids.Length < maxVehicles)
        {
            _ids = new uint[maxVehicles];
            _handles = new BodyHandle[maxVehicles];
        }

        _maxVehicles = maxVehicles;
        _pool = pool;
        _simulation = simulation;
        SizePool(simulation, config);
        return Ok;
    }

    /// <summary>Takes the world's vehicle IDs, strictly ascending in [1, 65535], at most <c>maxVehicles</c> of them.</summary>
    public EngineResult Begin(ReadOnlySpan<uint> vehicleIds)
    {
        _begun = false;
        if (_simulation is null)
        {
            return new EngineResult(EngineResultCode.LoadRefused, NotLoadedDetail);
        }

        if (vehicleIds.Length > _maxVehicles)
        {
            return new EngineResult(EngineResultCode.LoadRefused, TooManyVehiclesDetail);
        }

        var previous = 0u;
        for (var i = 0; i < vehicleIds.Length; i++)
        {
            var id = vehicleIds[i];
            if (id <= previous || id > MaxVehicleId)
            {
                return new EngineResult(EngineResultCode.LoadRefused, VehicleIdsDetail);
            }

            previous = id;
        }

        // Load sized the IDs and handles for maxVehicles, which the count was checked against.
        vehicleIds.CopyTo(_ids);
        _count = vehicleIds.Length;
        _begun = true;
        return Ok;
    }

    /// <summary>
    /// One substep: the simulation is cleared and rebuilt from <paramref name="bodiesIn"/> (the history-free mode),
    /// <see cref="BeforeTimestep"/> is called, Bepu steps <paramref name="substepLength"/> seconds, and each chassis's
    /// pose and velocity are read back into <paramref name="bodiesOut"/>, element for element. Runs on the calling
    /// thread.
    /// </summary>
    public EngineResult Step(ReadOnlySpan<VehicleBody> bodiesIn, Span<VehicleBody> bodiesOut, float substepLength)
    {
        var simulation = _simulation;
        if (simulation is null)
        {
            return new EngineResult(EngineResultCode.Faulted, NotLoadedDetail);
        }

        if (!_begun)
        {
            return new EngineResult(EngineResultCode.Faulted, NotBegunDetail);
        }

        if (bodiesIn.Length != _count || bodiesOut.Length != _count)
        {
            return new EngineResult(EngineResultCode.Faulted, BodiesDetail);
        }

        for (var i = 0; i < _count; i++)
        {
            if (bodiesIn[i].Id != _ids[i])
            {
                return new EngineResult(EngineResultCode.Faulted, BodiesDetail);
            }
        }

        if (!(substepLength > 0f) || !float.IsFinite(substepLength))
        {
            return new EngineResult(EngineResultCode.Faulted, SubstepLengthDetail);
        }

        Rebuild(simulation, bodiesIn);
        BeforeTimestep?.Invoke(simulation);
        simulation.Timestep(substepLength);

        for (var i = 0; i < _count; i++)
        {
            var body = simulation.Bodies[_handles[i]];
            ref var pose = ref body.Pose;
            ref var velocity = ref body.Velocity;
            bodiesOut[i] = new VehicleBody
            {
                Id = _ids[i],
                Position = ToVec3(pose.Position),
                Orientation = new Quat(pose.Orientation.X, pose.Orientation.Y, pose.Orientation.Z, pose.Orientation.W),
                LinearVelocity = ToVec3(velocity.Linear),
                AngularVelocity = ToVec3(velocity.Angular),
            };
        }

        return Ok;
    }

    /// <summary>Disposes the simulation and clears the world-owned pool. May be called more than once.</summary>
    public void Dispose() => Release();

    /// <summary>
    /// The history-free rebuild: clear everything, clear the pair cache's mapping, re-add the mesh, the chassis box and
    /// the chassis compound (in that order, so each gets the same index every substep), the one static, then the bodies
    /// in ascending vehicle ID.
    /// </summary>
    private void Rebuild(Simulation simulation, ReadOnlySpan<VehicleBody> bodies)
    {
        var collidable = ClearAndAddShapes(simulation);
        var activity = new BodyActivityDescription(SleepThreshold);
        for (var i = 0; i < _count; i++)
        {
            ref readonly var body = ref bodies[i];
            var description = BodyDescription.CreateDynamic(
                new RigidPose(ToVector3(body.Position), ToQuaternion(body.Orientation)),
                new BodyVelocity(ToVector3(body.LinearVelocity), ToVector3(body.AngularVelocity)),
                _inertia,
                collidable,
                activity);
            _handles[i] = simulation.Bodies.Add(description);
        }
    }

    /// <summary>
    /// The first half of every rebuild: clear the simulation and the pair cache's mapping, then re-add the mesh and its
    /// static, the chassis box and the chassis compound, and return the chassis's collidable.
    /// </summary>
    private CollidableDescription ClearAndAddShapes(Simulation simulation)
    {
        simulation.Clear();
        simulation.NarrowPhase.PairCache.Mapping.Clear();

        var shapes = simulation.Shapes;
        if (_hasMesh)
        {
            var meshIndex = shapes.Add(_mesh);
            simulation.Statics.Add(new StaticDescription(new Vector3(0f, 0f, 0f), Quaternion.Identity, meshIndex));
        }

        _compound.Children[0].ShapeIndex = shapes.Add(_chassis);
        var chassisIndex = shapes.Add(_compound);
        return new CollidableDescription(chassisIndex, ContinuousDetection.Continuous());
    }

    /// <summary>
    /// The sizing step (FR-025, research R17, tasks.md T105): one <c>Timestep</c> of <c>maxVehicles</c> chassis packed in
    /// a lattice of <see cref="SizingSpacing"/> times their half-extents, so each overlaps every neighbour (face, edge and
    /// corner), in <see cref="SizingOrientations"/>, from the mesh's origin up; then everything is cleared. The pool keeps
    /// what that step took, the type batches of every contact count in as many solver batches as a packed vehicle has
    /// neighbours, so a step of the world's vehicles takes its buffers from the pool's free slots and never grows it.
    /// Nothing else survives: every <see cref="Step"/> clears and rebuilds first.
    /// </summary>
    private void SizePool(Simulation simulation, CompiledVehicleConfig config)
    {
        var collidable = ClearAndAddShapes(simulation);
        var activity = new BodyActivityDescription(SleepThreshold);
        var maxVehicles = config.MaxVehicles;
        var side = 1;
        while (side * side * side < maxVehicles)
        {
            side++;
        }

        var half = config.ChassisHalfExtents;
        var spacing = new Vector3(half.X * SizingSpacing, half.Y * SizingSpacing, half.Z * SizingSpacing);
        var orientations = SizingOrientations;
        for (var k = 0; k < maxVehicles; k++)
        {
            var position = new Vector3(k % side * spacing.X, k / side % side * spacing.Y, k / (side * side) * spacing.Z);
            var description = BodyDescription.CreateDynamic(
                new RigidPose(position, orientations[k % orientations.Length]),
                default(BodyVelocity),
                _inertia,
                collidable,
                activity);
            simulation.Bodies.Add(description);
        }

        simulation.Timestep(config.SubstepLength);
        simulation.Clear();
        simulation.NarrowPhase.PairCache.Mapping.Clear();
    }

    /// <summary>Disposes any simulation, clears any pool and forgets the shapes and bodies built from them.</summary>
    private void Release()
    {
        _begun = false;
        _count = 0;
        _simulation?.Dispose();
        _simulation = null;
        _pool?.Clear();
        _pool = null;
        _mesh = default;
        _hasMesh = false;
        _compound = default;
    }

    private static Vector3 ToVector3(Vec3 v) => new(v.X, v.Y, v.Z);

    private static Quaternion ToQuaternion(Quat q) => new(q.X, q.Y, q.Z, q.W);

    private static Vec3 ToVec3(Vector3 v) => new(v.X, v.Y, v.Z);

    private static bool IsFinite(Vec3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
