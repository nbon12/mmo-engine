using System;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Math;

namespace MmoEngine.SimCore.Vehicles.Fixture;

/// <summary>
/// The fixture's rigid-body model (FR-035; specs/016-vehicle-physics-selection/research.md R22): one chassis
/// box per vehicle, with the configured half-extents offset by <c>chassisOffsetY</c> above the centre of mass,
/// the configured mass and the compiled diagonal inertia, friction <c>chassisFriction</c> and restitution 0.
/// </summary>
/// <remarks>
/// <para>
/// One <see cref="Step"/> of length dt, every operation in float with the parenthesisation written here and
/// every loop bounded by the bodies, <see cref="InternalSubsteps"/> (at most 64), the eight corners, the query
/// buffer and <see cref="ContactIterations"/>:
/// </para>
/// <list type="number">
/// <item><description>Gravity, semi-implicit Euler: each body's linear velocity loses <c>gravity · dt</c> in y,
/// once, before any position moves, so a chassis the core's wheel model holds up with a suspension impulse of
/// exactly <c>gravity · dt</c> stays at rest.</description></item>
/// <item><description>Then <see cref="InternalSubsteps"/> internal substeps of h = dt / n, each: the chassis's
/// static contacts; the chassis-against-chassis contacts; <see cref="ContactIterations"/> sequential-impulse
/// passes over them, the static contacts first; and the integration of each pose over h.</description></item>
/// <item><description>Static contacts, body by body in ascending ID: the box's eight corners and where each would
/// be after h at its point velocity <c>v + ω × r</c>; the box query over their bounds (the fixture's grid of the
/// core's triangles, <see cref="QueryCandidates"/>); then for each corner the first candidate triangle met by the
/// corner's sweep (its segment over the internal substep, for continuous collision) or, when the sweep meets none,
/// by the segment from the box's centre to the corner's end (a corner that starts behind a surface). A triangle
/// counts only when the segment runs against its front: a heightfield triangle's front is up, a mesh triangle's is
/// the side the box's centre is on. The contact's normal is that front, and its gap the corner's signed distance
/// from the triangle's plane.</description></item>
/// <item><description>Each static contact is inelastic: its normal impulse, accumulated over the passes and never
/// negative, brings the corner's normal speed to at least −gap / h when the corner is in front (so it may close
/// the gap exactly and no more) and to <c>Min(depth · 0.2 / h, 1 m/s)</c> when it is behind (a bounded recovery);
/// its friction impulse cancels the corner's tangential speed along two fixed tangents, accumulated and clipped to
/// the Coulomb circle <c>chassisFriction · normal impulse</c>. An impulse J at arm r changes the velocities by
/// <c>J / m</c> and <c>I_w⁻¹ (r × J)</c>, with the compiled diagonal inertia rotated through the chassis
/// axes.</description></item>
/// <item><description>Chassis against chassis, each pair (lower ID, higher ID) whose bounding spheres can meet:
/// the core's oriented-box separating-axis test (<see cref="ChassisBox.Separation(Vec3, Quat, Vec3, Quat, Vec3, float, out Vec3)"/>)
/// gives the separation and its axis, and an inelastic normal impulse along the axis, at the centres of mass,
/// limits the closing speed to separation / h (or the bounded recovery when they overlap).</description></item>
/// <item><description>Integration: <c>x += v · h</c>, and <c>q += (h / 2) (ω ⊗ q)</c> with ω in the world frame,
/// then q normalised.</description></item>
/// </list>
/// <para>
/// Its static index and every scratch buffer are world-owned and allocated by the constructor, at <c>Load</c>, from
/// the static triangles and the configuration's <c>maxVehicles</c> (tasks.md T105): the per-body axes, eight corner
/// contacts per body and one contact per pair of bodies. <see cref="Begin"/> and a step allocate nothing, and every
/// buffer is written before it is read, so nothing survives from one step to the next.
/// </para>
/// <para>
/// The model faults of the fault table that need no history act here (data-model.md, Fixture engine and fault
/// table); the engine keeps the ones that do (<see cref="FixtureEngine"/>). Each is a function of the bodies a step
/// is given, so it changes no reload or reset, and each keeps to what only its target reaches, so it fails exactly
/// that check. After gravity, per body, with f, u its chassis forward and up axes and s = v·f its forward speed:
/// </para>
/// <list type="bullet">
/// <item><description><see cref="FaultCode.OvershootTopSpeed"/>: v gains f · (a · dt) · (Clamp((1.03 T − s) / B, 0, 1)
/// − Clamp((T − s) / B, 0, 1)), with a = <c>driveForce / massKg</c>, T the top speed and B its cut-back band
/// (<c>driveCutbackFraction · T</c>): added to the core's drive, that is the drive of a top speed 3% higher, which a
/// vehicle under throttle settles at, 3.0% over T.</description></item>
/// <item><description><see cref="FaultCode.WeakBrake"/>: for s in [0.8 T, 0.99 T), v gains f · Min(b · dt / 2, 0.99 T
/// − s), half the braking deceleration b given back. Only a vehicle braking from top speed (<c>brake-to-stop</c>)
/// slows through that band; one under throttle only gets there sooner and is never pushed past 0.99 T.</description></item>
/// <item><description><see cref="FaultCode.UnderSteer"/>: for s in [4, 6] m/s, the turning test's 5 ± 1 m/s, 15% of
/// the yaw rate ω·u is taken out of ω, so the circle widens while the governed speed stays in its band.</description></item>
/// <item><description><see cref="FaultCode.SinksOnSlopes"/>: at a forward speed of at least half the top speed, over a
/// heightfield triangle whose normal is not vertical (the surface a 4 m segment straight down from the centre of mass
/// meets first), v.y loses 4 · gravity · dt more, which the suspension cannot hold, so the wheels bottom out and sink
/// into the rolling terrain. Flat ground, where every other check drives, has a vertical normal, and the speed keeps
/// <c>ramp-jump</c>'s start from rest on the rolling terrain's fading edge out of it.</description></item>
/// <item><description><see cref="FaultCode.SticksToRamp"/>: over a mesh triangle that is neither level nor upright
/// (the ramp's top, the only sloped mesh face), v.x and v.z are set to 0, so the vehicle stays on the ramp and never
/// crosses its lip.</description></item>
/// <item><description><see cref="FaultCode.VehiclesPassThrough"/>: in a world of at most four vehicles (every named stream,
/// the collision streams among them), no chassis-against-chassis contact is made. In the generated streams' eight the
/// vehicles still collide, so the fault fails US1 scenario 6 alone: without collisions no generated vehicle tips onto
/// its side, and the coverage check's airborne condition, which those tips meet on the fixture, would fail too
/// (plan.md, the T092 decision).</description></item>
/// <item><description><see cref="FaultCode.NoContinuousCollision"/>: a corner's sweep and its centre segment meet only
/// the heightfield, and a mesh triangle is met only by a corner already behind it (the segment from the box's centre
/// to the corner) at a step's first internal substep, so a chassis at speed crosses the thin wall within one step
/// (on <c>thin-wall</c> its front corners end the step that reaches the wall past the far face). The heightfield's
/// contacts and the chassis-against-chassis contacts are unchanged.</description></item>
/// <item><description>In a world of more than four vehicles (the generated streams' eight; no named stream holds more
/// than four, so no check of US1 scenarios 1 to 11 sees them): <see cref="FaultCode.CoverageParked"/> sets every
/// velocity to 0 and moves nothing; <see cref="FaultCode.NonFiniteVelocity"/> reads vehicle 0's linear velocity y
/// back as NaN; <see cref="FaultCode.DrivesOutOfBounds"/> reads vehicle 0 back 1 m past the heightfield's +X edge,
/// so stage V4 faults <c>VehicleOutOfBounds</c> at <c>vehicles[0].position.x</c>.</description></item>
/// </list>
/// </remarks>
internal sealed class FixtureModel
{
    /// <summary>The most internal substeps one step divides its substep into.</summary>
    public const int MaxInternalSubsteps = 64;

    /// <summary>The sequential-impulse passes over the contacts per internal substep.</summary>
    public const int ContactIterations = 4;

    /// <summary>The fraction of a penetration's depth the recovery closes per internal substep.</summary>
    public const float RecoveryRate = 0.2f;

    /// <summary>The fastest a penetrating corner or pair is pushed apart, m/s.</summary>
    public const float MaxRecoveryVelocity = 1f;

    /// <summary>The most static-triangle candidates one chassis's box query may return.</summary>
    public const int QueryCandidates = 4096;

    /// <summary>The corners of a box.</summary>
    private const int CornerCount = 8;

    /// <summary>How far a query box is widened on every side, m, so float rounding only adds candidates.</summary>
    private const float QueryMargin = 1f / 64f;

    /// <summary>The smallest grid cell, m.</summary>
    private const float MinCellSize = 4f;

    /// <summary>The most grid cells along X or Z; a larger world gets larger cells.</summary>
    private const int MaxCellsPerAxis = 1024;

    /// <summary>A tangent is built from world up unless the normal is within about 26° of it, then from world X.</summary>
    private const float UpTangentLimit = 0.9f;

    /// <summary>The most vehicles a named stream holds (<c>pile-up</c>'s four); a generated stream holds eight.</summary>
    private const int NamedStreamMaxVehicles = 4;

    /// <summary><see cref="FaultCode.OvershootTopSpeed"/>: how far above the top speed its drive cuts back to.</summary>
    private const float OvershootFraction = 0.03f;

    /// <summary><see cref="FaultCode.WeakBrake"/>: the band of forward speed, as fractions of the top speed, and the share of the braking deceleration given back.</summary>
    private const float WeakBrakeFromFraction = 0.8f;

    private const float WeakBrakeToFraction = 0.99f;

    private const float WeakBrakeShare = 0.5f;

    /// <summary><see cref="FaultCode.UnderSteer"/>: the band of forward speed, m/s, and the share of the yaw rate taken out.</summary>
    private const float UnderSteerMinSpeed = 4f;

    private const float UnderSteerMaxSpeed = 6f;

    private const float UnderSteerShare = 0.15f;

    /// <summary><see cref="FaultCode.SinksOnSlopes"/>: the extra downward acceleration, in multiples of gravity.</summary>
    private const float SinkGravities = 4f;

    /// <summary><see cref="FaultCode.SinksOnSlopes"/>: the forward speed, as a fraction of the top speed, from which it acts.</summary>
    private const float SinkFromTopSpeedFraction = 0.5f;

    /// <summary>How far below the centre of mass the surface under a body is looked for, m.</summary>
    private const float SurfaceProbeDepth = 4f;

    /// <summary><see cref="FaultCode.DrivesOutOfBounds"/>: how far past the heightfield's +X edge vehicle 0 is read back, m.</summary>
    private const float OutOfBoundsMargin = 1f;

    // ---------------------------------------------------------------- the configuration

    private readonly float _gravity;
    private readonly float _mass;
    private readonly float _inverseMass;
    private readonly Vec3 _inverseInertia;
    private readonly Vec3 _halfExtents;
    private readonly float _offsetY;
    private readonly float _friction;
    private readonly float _tolerance;
    private readonly float _boundingRadius;
    private readonly FaultCode _fault;
    private readonly float _driveAcceleration;
    private readonly float _topSpeed;
    private readonly float _cutbackBand;
    private readonly float _brakeDeceleration;
    private readonly float _heightfieldMaxX;

    // ---------------------------------------------------------------- the static index

    private readonly Face[] _faces;
    private readonly float _originX;
    private readonly float _originZ;
    private readonly float _cellSize;
    private readonly int _cellsX;
    private readonly int _cellsZ;
    private readonly int[] _cellStart;
    private readonly int[] _cellFaces;

    // ---------------------------------------------------------------- scratch

    private readonly int[] _candidates = new int[QueryCandidates];
    private readonly Vec3[] _corners = new Vec3[CornerCount];
    private readonly Vec3[] _ends = new Vec3[CornerCount];
    private readonly Vec3[] _right;
    private readonly Vec3[] _up;
    private readonly Vec3[] _forward;
    private readonly StaticContact[] _staticContacts;
    private readonly PairContact[] _pairContacts;
    private int _staticCount;
    private int _pairCount;
    private int _bodyCount;

    /// <summary>
    /// The model for <paramref name="config"/> over <paramref name="triangles"/>, the core's kept triangles in
    /// triangle-ID order, running with <paramref name="fault"/> (only the model faults this class's remarks list act
    /// here; any other runs the plain model).
    /// </summary>
    public FixtureModel(ReadOnlySpan<StaticTriangle> triangles, CompiledVehicleConfig config, FaultCode fault)
    {
        ArgumentNullException.ThrowIfNull(config);
        _fault = fault;
        _driveAcceleration = config.DriveForce / config.MassKg;
        _topSpeed = config.TopSpeed;
        _cutbackBand = config.DriveCutbackFraction * config.TopSpeed;
        _brakeDeceleration = config.BrakeDeceleration;
        _gravity = config.Gravity;
        _mass = config.MassKg;
        _inverseMass = 1f / config.MassKg;
        _inverseInertia = config.InverseInertia;
        _halfExtents = config.ChassisHalfExtents;
        _offsetY = config.ChassisOffsetY;
        _friction = config.ChassisFriction;
        _tolerance = config.ContactTolerance;
        var half = config.ChassisHalfExtents;
        var reachY = MathF.Abs(config.ChassisOffsetY) + half.Y;
        _boundingRadius = SimMath.Sqrt(((half.X * half.X) + (reachY * reachY)) + (half.Z * half.Z));
        MaxVehicles = config.MaxVehicles;
        InternalSubsteps = InternalSubstepsFor(config);

        // The per-body buffers, for the most bodies a world holds: three axes and eight corner contacts per body, and
        // one contact per pair (256 vehicles, the configuration's ceiling, give 32,640 pairs).
        var maxVehicles = config.MaxVehicles;
        _right = new Vec3[maxVehicles];
        _up = new Vec3[maxVehicles];
        _forward = new Vec3[maxVehicles];
        _staticContacts = new StaticContact[checked(maxVehicles * CornerCount)];
        _pairContacts = new PairContact[checked((maxVehicles * (maxVehicles - 1)) / 2)];

        _faces = new Face[triangles.Length];
        var minX = float.PositiveInfinity;
        var minZ = float.PositiveInfinity;
        var maxX = float.NegativeInfinity;
        var maxZ = float.NegativeInfinity;
        var heightfieldMaxX = float.NegativeInfinity;
        for (var i = 0; i < triangles.Length; i++)
        {
            ref readonly var triangle = ref triangles[i];
            var face = Face.Create(triangle);
            _faces[i] = face;
            if (!face.Usable)
            {
                continue;
            }

            if (!face.DoubleSided)
            {
                heightfieldMaxX = SimMath.Max(heightfieldMaxX, face.Max.X);
            }

            minX = SimMath.Min(minX, face.Min.X);
            minZ = SimMath.Min(minZ, face.Min.Z);
            maxX = SimMath.Max(maxX, face.Max.X);
            maxZ = SimMath.Max(maxZ, face.Max.Z);
        }

        if (!(minX <= maxX))
        {
            minX = 0f;
            minZ = 0f;
            maxX = 0f;
            maxZ = 0f;
        }

        // The playable area is the heightfield's extent; a world of meshes only falls back to theirs.
        _heightfieldMaxX = heightfieldMaxX > float.NegativeInfinity ? heightfieldMaxX : maxX;

        _originX = minX;
        _originZ = minZ;
        var spanX = maxX - minX;
        var spanZ = maxZ - minZ;
        _cellSize = SimMath.Max(MinCellSize, SimMath.Max(spanX, spanZ) / MaxCellsPerAxis);
        _cellsX = System.Math.Min(SimMath.FloorToInt(spanX / _cellSize) + 1, MaxCellsPerAxis + 1);
        _cellsZ = System.Math.Min(SimMath.FloorToInt(spanZ / _cellSize) + 1, MaxCellsPerAxis + 1);

        // Two passes: count each cell's faces (into the next cell's slot), then the prefix sum and the fill.
        _cellStart = new int[(_cellsX * _cellsZ) + 1];
        for (var i = 0; i < _faces.Length; i++)
        {
            ref readonly var face = ref _faces[i];
            if (!face.Usable)
            {
                continue;
            }

            for (var cz = CellZ(face.Min.Z); cz <= CellZ(face.Max.Z); cz++)
            {
                for (var cx = CellX(face.Min.X); cx <= CellX(face.Max.X); cx++)
                {
                    _cellStart[(cz * _cellsX) + cx + 1]++;
                }
            }
        }

        for (var c = 1; c < _cellStart.Length; c++)
        {
            _cellStart[c] = checked(_cellStart[c] + _cellStart[c - 1]);
        }

        _cellFaces = new int[_cellStart[^1]];
        var cursor = new int[_cellsX * _cellsZ];
        Array.Copy(_cellStart, cursor, cursor.Length);
        for (var i = 0; i < _faces.Length; i++)
        {
            ref readonly var face = ref _faces[i];
            if (!face.Usable)
            {
                continue;
            }

            for (var cz = CellZ(face.Min.Z); cz <= CellZ(face.Max.Z); cz++)
            {
                for (var cx = CellX(face.Min.X); cx <= CellX(face.Max.X); cx++)
                {
                    var cell = (cz * _cellsX) + cx;
                    _cellFaces[cursor[cell]] = i;
                    cursor[cell]++;
                }
            }
        }
    }

    /// <summary>The internal substeps one step divides its substep into.</summary>
    public int InternalSubsteps { get; }

    /// <summary>The configuration's <c>maxVehicles</c>, the most bodies <see cref="Begin"/> takes.</summary>
    public int MaxVehicles { get; }

    /// <summary>
    /// The internal substep count for <paramref name="config"/>: the fewest in which a body at the configured top
    /// speed moves at most the contact tolerance per internal substep, <c>Ceiling((topSpeed · substepLength) /
    /// contactTolerance)</c>, at least 1 and bounded at <see cref="MaxInternalSubsteps"/>.
    /// </summary>
    public static int InternalSubstepsFor(CompiledVehicleConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var ratio = (config.TopSpeed * config.SubstepLength) / config.ContactTolerance;
        if (!(ratio < MaxInternalSubsteps))
        {
            return MaxInternalSubsteps;
        }

        var count = SimMath.TruncateToInt(MathF.Ceiling(ratio));
        return count < 1 ? 1 : count;
    }

    /// <summary>
    /// Takes the world's body count, at most <see cref="MaxVehicles"/>, which the constructor's buffers already hold, so it
    /// allocates nothing.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative or above <see cref="MaxVehicles"/>.</exception>
    public void Begin(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, MaxVehicles);
        _bodyCount = count;
    }

    /// <summary>
    /// Integrates <paramref name="bodies"/>, in ascending ID, over <paramref name="substepLength"/> seconds in
    /// place. False when a chassis's box query overflowed <see cref="QueryCandidates"/>; the bodies are then
    /// partly stepped and the caller faults the step.
    /// </summary>
    public bool Step(Span<VehicleBody> bodies, float substepLength)
    {
        var count = bodies.Length;
        var generated = _bodyCount > NamedStreamMaxVehicles;
        if (generated && _fault == FaultCode.CoverageParked)
        {
            for (var i = 0; i < count; i++)
            {
                bodies[i].LinearVelocity = default;
                bodies[i].AngularVelocity = default;
            }

            return true;
        }

        var h = substepLength / InternalSubsteps;
        var fall = _gravity * substepLength;
        for (var i = 0; i < count; i++)
        {
            ref var body = ref bodies[i];
            var v = body.LinearVelocity;
            body.LinearVelocity = new Vec3(v.X, v.Y - fall, v.Z);
            VelocityFault(ref body, substepLength);
        }

        for (var n = 0; n < InternalSubsteps; n++)
        {
            _staticCount = 0;
            _pairCount = 0;
            for (var i = 0; i < count; i++)
            {
                if (!StaticContacts(i, in bodies[i], h, n == 0))
                {
                    return false;
                }
            }

            if (_fault != FaultCode.VehiclesPassThrough || generated)
            {
                PairContacts(bodies, h);
            }

            for (var pass = 0; pass < ContactIterations; pass++)
            {
                for (var c = 0; c < _staticCount; c++)
                {
                    SolveStatic(ref _staticContacts[c], bodies);
                }

                for (var p = 0; p < _pairCount; p++)
                {
                    SolvePair(ref _pairContacts[p], bodies);
                }
            }

            for (var i = 0; i < count; i++)
            {
                Integrate(ref bodies[i], h);
            }
        }

        if (generated && count > 0)
        {
            ref var first = ref bodies[0];
            if (_fault == FaultCode.NonFiniteVelocity)
            {
                var v = first.LinearVelocity;
                first.LinearVelocity = new Vec3(v.X, float.NaN, v.Z);
            }
            else if (_fault == FaultCode.DrivesOutOfBounds)
            {
                var p = first.Position;
                first.Position = new Vec3(_heightfieldMaxX + OutOfBoundsMargin, p.Y, p.Z);
            }
        }

        return true;
    }

    // ---------------------------------------------------------------- the faults that act on a body's velocities

    /// <summary>
    /// The velocity faults of this class's remarks (<see cref="FaultCode.OvershootTopSpeed"/> to
    /// <see cref="FaultCode.SticksToRamp"/>) on <paramref name="body"/>, after gravity, for a step of
    /// <paramref name="dt"/> seconds; nothing for any other fault.
    /// </summary>
    private void VelocityFault(ref VehicleBody body, float dt)
    {
        if (_fault is < FaultCode.OvershootTopSpeed or > FaultCode.SticksToRamp)
        {
            return;
        }

        Quat.Axes(body.Orientation, out _, out var up, out var forward);
        var v = body.LinearVelocity;
        var speed = Vec3.Dot(v, forward);
        switch (_fault)
        {
            case FaultCode.OvershootTopSpeed:
                {
                    var faulted = SimMath.Clamp(((_topSpeed + (_topSpeed * OvershootFraction)) - speed) / _cutbackBand, 0f, 1f);
                    var plain = SimMath.Clamp((_topSpeed - speed) / _cutbackBand, 0f, 1f);
                    body.LinearVelocity = v + (forward * ((_driveAcceleration * dt) * (faulted - plain)));
                    break;
                }

            case FaultCode.WeakBrake:
                {
                    var ceiling = _topSpeed * WeakBrakeToFraction;
                    if (speed >= _topSpeed * WeakBrakeFromFraction && speed < ceiling)
                    {
                        var given = SimMath.Min((_brakeDeceleration * dt) * WeakBrakeShare, ceiling - speed);
                        body.LinearVelocity = v + (forward * given);
                    }

                    break;
                }

            case FaultCode.UnderSteer:
                if (speed >= UnderSteerMinSpeed && speed <= UnderSteerMaxSpeed)
                {
                    var w = body.AngularVelocity;
                    body.AngularVelocity = w - (up * (Vec3.Dot(w, up) * UnderSteerShare));
                }

                break;

            case FaultCode.SinksOnSlopes:
                if (speed >= _topSpeed * SinkFromTopSpeedFraction
                    && SurfaceBelow(body.Position, out var ground)
                    && !_faces[ground].DoubleSided
                    && !IsLevel(_faces[ground].Normal))
                {
                    body.LinearVelocity = new Vec3(v.X, v.Y - ((SinkGravities * _gravity) * dt), v.Z);
                }

                break;

            case FaultCode.SticksToRamp:
                if (SurfaceBelow(body.Position, out var surface) && _faces[surface].DoubleSided && IsSloped(_faces[surface].Normal))
                {
                    body.LinearVelocity = new Vec3(0f, v.Y, 0f);
                }

                break;

            default:
                break;
        }
    }

    /// <summary>
    /// The usable triangle that the segment from <paramref name="point"/> straight down <see cref="SurfaceProbeDepth"/>
    /// meets first (the lower index on a tie), from either side; false when it meets none or the query overflows.
    /// </summary>
    private bool SurfaceBelow(Vec3 point, out int faceIndex)
    {
        faceIndex = -1;
        var found = Query(
            point.X - QueryMargin,
            point.Y - SurfaceProbeDepth,
            point.Z - QueryMargin,
            point.X + QueryMargin,
            point.Y,
            point.Z + QueryMargin);
        var down = new Vec3(0f, -SurfaceProbeDepth, 0f);
        var bestT = 0f;
        for (var c = 0; c < found; c++)
        {
            var id = _candidates[c];
            ref readonly var face = ref _faces[id];
            if (!SegmentTriangle(point, down, in face, out var t))
            {
                continue;
            }

            if (faceIndex < 0 || t < bestT)
            {
                faceIndex = id;
                bestT = t;
            }
        }

        return faceIndex >= 0;
    }

    /// <summary>
    /// The surfaces a corner's sweep and its centre segment meet: both, or with
    /// <see cref="FaultCode.NoContinuousCollision"/> the heightfield only, its meshes being met only by a corner already
    /// behind one at the first internal substep.
    /// </summary>
    private Surfaces Swept => _fault == FaultCode.NoContinuousCollision ? Surfaces.Heightfield : Surfaces.All;

    /// <summary>Whether unit <paramref name="normal"/> is vertical, so its triangle is level.</summary>
    private static bool IsLevel(Vec3 normal) => normal.X == 0f && normal.Z == 0f;

    /// <summary>Whether unit <paramref name="normal"/> is neither vertical nor horizontal, so its triangle is a slope.</summary>
    private static bool IsSloped(Vec3 normal) => !IsLevel(normal) && normal.Y != 0f;

    // ---------------------------------------------------------------- chassis against the static world

    /// <summary>Finds body <paramref name="index"/>'s static contacts for an internal substep of <paramref name="h"/>; false when its box query overflowed.</summary>
    private bool StaticContacts(int index, in VehicleBody body, float h, bool firstInternalSubstep)
    {
        Quat.Axes(body.Orientation, out var right, out var up, out var forward);
        _right[index] = right;
        _up[index] = up;
        _forward[index] = forward;
        var position = body.Position;
        var linear = body.LinearVelocity;
        var angular = body.AngularVelocity;
        var centre = position + (up * _offsetY);
        var min = centre;
        var max = centre;
        for (var k = 0; k < CornerCount; k++)
        {
            var sx = (k & 1) == 0 ? -_halfExtents.X : _halfExtents.X;
            var sy = (k & 2) == 0 ? -_halfExtents.Y : _halfExtents.Y;
            var sz = (k & 4) == 0 ? -_halfExtents.Z : _halfExtents.Z;
            var corner = ((centre + (right * sx)) + (up * sy)) + (forward * sz);
            var pointVelocity = linear + Vec3.Cross(angular, corner - position);
            var end = corner + (pointVelocity * h);
            _corners[k] = corner;
            _ends[k] = end;
            min = Min(Min(min, corner), end);
            max = Max(Max(max, corner), end);
        }

        var found = Query(
            min.X - QueryMargin,
            min.Y - QueryMargin,
            min.Z - QueryMargin,
            max.X + QueryMargin,
            max.Y + QueryMargin,
            max.Z + QueryMargin);
        if (found < 0)
        {
            return false;
        }

        for (var k = 0; k < CornerCount; k++)
        {
            var corner = _corners[k];
            var end = _ends[k];
            if (!FirstHit(corner, end, centre, found, Swept, out var faceIndex, out var normal)
                && !FirstHit(centre, end, centre, found, Swept, out faceIndex, out normal)
                && !(_fault == FaultCode.NoContinuousCollision
                    && firstInternalSubstep
                    && FirstHit(centre, corner, centre, found, Surfaces.Meshes, out faceIndex, out normal)))
            {
                continue;
            }

            var arm = corner - position;
            var gap = Vec3.Dot(corner - _faces[faceIndex].A, normal);
            ref var contact = ref _staticContacts[_staticCount];
            _staticCount++;
            Tangents(normal, out var tangent1, out var tangent2);
            contact.Body = index;
            contact.Arm = arm;
            contact.Normal = normal;
            contact.Tangent1 = tangent1;
            contact.Tangent2 = tangent2;
            contact.NormalMass = EffectiveMass(arm, normal, right, up, forward);
            contact.Tangent1Mass = EffectiveMass(arm, tangent1, right, up, forward);
            contact.Tangent2Mass = EffectiveMass(arm, tangent2, right, up, forward);
            contact.Bias = gap >= 0f ? -(gap / h) : SimMath.Min((-gap * RecoveryRate) / h, MaxRecoveryVelocity);
            contact.NormalImpulse = 0f;
            contact.Tangent1Impulse = 0f;
            contact.Tangent2Impulse = 0f;
        }

        return true;
    }

    /// <summary>
    /// The first of the <paramref name="found"/> candidates that segment <paramref name="from"/> →
    /// <paramref name="to"/> meets while running against its front (up for a heightfield triangle, toward
    /// <paramref name="centre"/> for a mesh triangle): the earliest along the segment, the lower index on a tie.
    /// </summary>
    private bool FirstHit(Vec3 from, Vec3 to, Vec3 centre, int found, Surfaces surfaces, out int faceIndex, out Vec3 normal)
    {
        var along = to - from;
        faceIndex = -1;
        normal = default;
        var bestT = 0f;
        for (var c = 0; c < found; c++)
        {
            var id = _candidates[c];
            ref readonly var face = ref _faces[id];
            if ((surfaces & (face.DoubleSided ? Surfaces.Meshes : Surfaces.Heightfield)) == 0)
            {
                continue;
            }

            var front = face.Normal;
            if (face.DoubleSided && Vec3.Dot(centre - face.A, front) < 0f)
            {
                front = new Vec3(-front.X, -front.Y, -front.Z);
            }

            if (!(Vec3.Dot(along, front) < 0f) || !SegmentTriangle(from, along, in face, out var t))
            {
                continue;
            }

            if (faceIndex < 0 || t < bestT)
            {
                faceIndex = id;
                bestT = t;
                normal = front;
            }
        }

        return faceIndex >= 0;
    }

    /// <summary>
    /// Whether segment <paramref name="p"/> → p + <paramref name="pq"/> meets <paramref name="face"/>'s triangle (A, B, C)
    /// from either side, inclusive of its edges, and the fraction t at which it meets its plane: the signed volumes of
    /// the core's segment query (Ericson, §5.3.4) from the segment's start, and t = (n·pa) / (n·pq), kept in [0, 1], with n
    /// the face's <see cref="Face.Plane"/>. It returns as soon as the volumes found so far rule the triangle out (two of
    /// strictly opposite signs, or any sign mix once all three are known), before the work only a hit needs, so it gives
    /// the same answer and the same t for every segment as computing everything first would (plan.md, T133a).
    /// </summary>
    private static bool SegmentTriangle(Vec3 p, Vec3 pq, in Face face, out float t)
    {
        t = 0f;
        var pa = face.A - p;
        var pb = face.B - p;
        var pc = face.C - p;
        var u = Vec3.Dot(pq, Vec3.Cross(pc, pb));
        var v = Vec3.Dot(pq, Vec3.Cross(pa, pc));
        if ((u > 0f && v < 0f) || (u < 0f && v > 0f))
        {
            return false;
        }

        var w = Vec3.Dot(pq, Vec3.Cross(pb, pa));
        var inside = (u >= 0f && v >= 0f && w >= 0f) || (u <= 0f && v <= 0f && w <= 0f);
        if (!inside || (u == 0f && v == 0f && w == 0f))
        {
            return false;
        }

        var denominator = Vec3.Dot(face.Plane, pq);
        if (denominator == 0f)
        {
            return false;
        }

        t = Vec3.Dot(face.Plane, pa) / denominator;
        return t >= 0f && t <= 1f;
    }

    /// <summary>
    /// Writes into the candidate buffer the faces whose bounds overlap the box (inclusive), ascending and
    /// without duplicates, each kept only in the grid cell that holds (max(face.minX, minX), max(face.minZ,
    /// minZ)), as the core's box query does; returns the count, or −1 when they do not fit.
    /// </summary>
    private int Query(float minX, float minY, float minZ, float maxX, float maxY, float maxZ)
    {
        var count = 0;
        var cx0 = CellX(minX);
        var cx1 = CellX(maxX);
        var cz0 = CellZ(minZ);
        var cz1 = CellZ(maxZ);
        for (var cz = cz0; cz <= cz1; cz++)
        {
            for (var cx = cx0; cx <= cx1; cx++)
            {
                var cell = (cz * _cellsX) + cx;
                for (var k = _cellStart[cell]; k < _cellStart[cell + 1]; k++)
                {
                    var id = _cellFaces[k];
                    ref readonly var face = ref _faces[id];
                    if (face.Min.X > maxX || face.Max.X < minX
                        || face.Min.Y > maxY || face.Max.Y < minY
                        || face.Min.Z > maxZ || face.Max.Z < minZ)
                    {
                        continue;
                    }

                    if (CellX(SimMath.Max(face.Min.X, minX)) != cx || CellZ(SimMath.Max(face.Min.Z, minZ)) != cz)
                    {
                        continue;
                    }

                    if (count == _candidates.Length)
                    {
                        return -1;
                    }

                    var at = count;
                    while (at > 0 && _candidates[at - 1] > id)
                    {
                        _candidates[at] = _candidates[at - 1];
                        at--;
                    }

                    _candidates[at] = id;
                    count++;
                }
            }
        }

        return count;
    }

    private int CellX(float x) => System.Math.Clamp(SimMath.FloorToInt((x - _originX) / _cellSize), 0, _cellsX - 1);

    private int CellZ(float z) => System.Math.Clamp(SimMath.FloorToInt((z - _originZ) / _cellSize), 0, _cellsZ - 1);

    /// <summary>One pass of a static contact's inelastic normal impulse, then its Coulomb friction.</summary>
    private void SolveStatic(ref StaticContact contact, Span<VehicleBody> bodies)
    {
        ref var body = ref bodies[contact.Body];
        var right = _right[contact.Body];
        var up = _up[contact.Body];
        var forward = _forward[contact.Body];

        var speed = Vec3.Dot(body.LinearVelocity + Vec3.Cross(body.AngularVelocity, contact.Arm), contact.Normal);
        var impulse = contact.NormalImpulse + ((contact.Bias - speed) * contact.NormalMass);
        if (!(impulse > 0f))
        {
            impulse = 0f;
        }

        var change = impulse - contact.NormalImpulse;
        contact.NormalImpulse = impulse;
        Apply(ref body, contact.Arm, contact.Normal * change, right, up, forward);

        var velocity = body.LinearVelocity + Vec3.Cross(body.AngularVelocity, contact.Arm);
        var first = contact.Tangent1Impulse - (Vec3.Dot(velocity, contact.Tangent1) * contact.Tangent1Mass);
        var second = contact.Tangent2Impulse - (Vec3.Dot(velocity, contact.Tangent2) * contact.Tangent2Mass);
        var limit = _friction * contact.NormalImpulse;
        var lengthSquared = (first * first) + (second * second);
        if (lengthSquared > limit * limit)
        {
            var scale = limit / SimMath.Sqrt(lengthSquared);
            first *= scale;
            second *= scale;
        }

        var friction = (contact.Tangent1 * (first - contact.Tangent1Impulse)) + (contact.Tangent2 * (second - contact.Tangent2Impulse));
        contact.Tangent1Impulse = first;
        contact.Tangent2Impulse = second;
        Apply(ref body, contact.Arm, friction, right, up, forward);
    }

    // ---------------------------------------------------------------- chassis against chassis

    /// <summary>Finds the pairs (lower ID, higher ID) whose boxes are within reach of each other in an internal substep of <paramref name="h"/>.</summary>
    private void PairContacts(Span<VehicleBody> bodies, float h)
    {
        var count = bodies.Length;
        var reachBase = (2f * _boundingRadius) + _tolerance;
        for (var i = 0; i < count; i++)
        {
            ref readonly var a = ref bodies[i];
            for (var j = i + 1; j < count; j++)
            {
                ref readonly var b = ref bodies[j];
                var travel = Vec3.Length(a.LinearVelocity - b.LinearVelocity) * h;
                var reach = reachBase + travel;
                if (Vec3.LengthSquared(b.Position - a.Position) > reach * reach)
                {
                    continue;
                }

                var separation = ChassisBox.Separation(a.Position, a.Orientation, b.Position, b.Orientation, _halfExtents, _offsetY, out var axis);
                if (separation > _tolerance + travel)
                {
                    continue;
                }

                ref var contact = ref _pairContacts[_pairCount];
                _pairCount++;
                contact.A = i;
                contact.B = j;
                contact.Axis = axis;
                contact.MaxClosing = separation >= 0f
                    ? separation / h
                    : -SimMath.Min((-separation * RecoveryRate) / h, MaxRecoveryVelocity);
                contact.Mass = _mass * 0.5f;
                contact.Impulse = 0f;
            }
        }
    }

    /// <summary>One pass of a pair's inelastic normal impulse along its axis, at the centres of mass.</summary>
    private void SolvePair(ref PairContact contact, Span<VehicleBody> bodies)
    {
        ref var a = ref bodies[contact.A];
        ref var b = ref bodies[contact.B];
        var closing = Vec3.Dot(a.LinearVelocity - b.LinearVelocity, contact.Axis);
        var impulse = contact.Impulse + ((closing - contact.MaxClosing) * contact.Mass);
        if (!(impulse > 0f))
        {
            impulse = 0f;
        }

        var change = (impulse - contact.Impulse) * _inverseMass;
        contact.Impulse = impulse;
        var delta = contact.Axis * change;
        a.LinearVelocity = a.LinearVelocity - delta;
        b.LinearVelocity = b.LinearVelocity + delta;
    }

    // ---------------------------------------------------------------- the rigid body

    /// <summary>Applies impulse <paramref name="impulse"/> at arm <paramref name="arm"/> to <paramref name="body"/>, whose axes are given.</summary>
    private void Apply(ref VehicleBody body, Vec3 arm, Vec3 impulse, Vec3 right, Vec3 up, Vec3 forward)
    {
        body.LinearVelocity = body.LinearVelocity + (impulse * _inverseMass);
        body.AngularVelocity = body.AngularVelocity + InverseInertiaWorld(Vec3.Cross(arm, impulse), right, up, forward);
    }

    /// <summary>The effective mass of an impulse along unit <paramref name="direction"/> at <paramref name="arm"/>: <c>1 / (1/m + (r × d)·I_w⁻¹(r × d))</c>.</summary>
    private float EffectiveMass(Vec3 arm, Vec3 direction, Vec3 right, Vec3 up, Vec3 forward)
    {
        var turn = Vec3.Cross(arm, direction);
        var inverse = _inverseMass + Vec3.Dot(turn, InverseInertiaWorld(turn, right, up, forward));
        return inverse > 0f ? 1f / inverse : 0f;
    }

    /// <summary>The compiled inverse inertia rotated into the world frame, applied to <paramref name="x"/>: <c>R diag(I⁻¹) Rᵀ x</c>.</summary>
    private Vec3 InverseInertiaWorld(Vec3 x, Vec3 right, Vec3 up, Vec3 forward) =>
        ((right * (_inverseInertia.X * Vec3.Dot(right, x))) + (up * (_inverseInertia.Y * Vec3.Dot(up, x))))
        + (forward * (_inverseInertia.Z * Vec3.Dot(forward, x)));

    /// <summary>Semi-implicit Euler over <paramref name="h"/>: the position by the velocity, the orientation by <c>(h / 2) (ω ⊗ q)</c>, normalised.</summary>
    private static void Integrate(ref VehicleBody body, float h)
    {
        body.Position = body.Position + (body.LinearVelocity * h);
        var q = body.Orientation;
        var w = body.AngularVelocity;
        var half = 0.5f * h;
        var x = q.X + (half * (((w.X * q.W) + (w.Y * q.Z)) - (w.Z * q.Y)));
        var y = q.Y + (half * (((w.Y * q.W) + (w.Z * q.X)) - (w.X * q.Z)));
        var z = q.Z + (half * (((w.Z * q.W) + (w.X * q.Y)) - (w.Y * q.X)));
        var s = q.W - (half * (((w.X * q.X) + (w.Y * q.Y)) + (w.Z * q.Z)));
        var lengthSquared = (((x * x) + (y * y)) + (z * z)) + (s * s);
        if (!(lengthSquared > 0f) || !float.IsFinite(lengthSquared))
        {
            return;
        }

        var inverse = 1f / SimMath.Sqrt(lengthSquared);
        body.Orientation = new Quat(x * inverse, y * inverse, z * inverse, s * inverse);
    }

    /// <summary>Two unit tangents of unit <paramref name="normal"/>: t1 = normalised(n × a) with a world up, or world X when n is near up; t2 = n × t1.</summary>
    private static void Tangents(Vec3 normal, out Vec3 tangent1, out Vec3 tangent2)
    {
        var reference = MathF.Abs(normal.Y) < UpTangentLimit ? new Vec3(0f, 1f, 0f) : new Vec3(1f, 0f, 0f);
        var cross = Vec3.Cross(normal, reference);
        var length = Vec3.Length(cross);
        tangent1 = new Vec3(cross.X / length, cross.Y / length, cross.Z / length);
        tangent2 = Vec3.Cross(normal, tangent1);
    }

    private static Vec3 Min(Vec3 a, Vec3 b) => new(SimMath.Min(a.X, b.X), SimMath.Min(a.Y, b.Y), SimMath.Min(a.Z, b.Z));

    private static Vec3 Max(Vec3 a, Vec3 b) => new(SimMath.Max(a.X, b.X), SimMath.Max(a.Y, b.Y), SimMath.Max(a.Z, b.Z));

    /// <summary>One static triangle as the model collides with it: its vertices, unit normal and bounds.</summary>
    private readonly struct Face
    {
        private Face(StaticTriangle triangle, Vec3 plane, Vec3 normal, bool usable)
        {
            A = triangle.A;
            B = triangle.B;
            C = triangle.C;
            Plane = plane;
            Normal = normal;
            DoubleSided = triangle.Kind == StaticTriangleKind.MeshDoubleSided;
            Usable = usable;
            Min = FixtureModel.Min(FixtureModel.Min(triangle.A, triangle.B), triangle.C);
            Max = FixtureModel.Max(FixtureModel.Max(triangle.A, triangle.B), triangle.C);
        }

        public Vec3 A { get; }

        public Vec3 B { get; }

        public Vec3 C { get; }

        /// <summary>
        /// (B − A) × (C − A), not normalised: the plane normal <see cref="SegmentTriangle"/> measures t against, computed
        /// once here rather than at every segment test.
        /// </summary>
        public Vec3 Plane { get; }

        /// <summary>The unit normal of (B − A) × (C − A): up for a heightfield triangle.</summary>
        public Vec3 Normal { get; }

        public Vec3 Min { get; }

        public Vec3 Max { get; }

        /// <summary>A mesh triangle, which collides from both sides; a heightfield triangle collides from above only.</summary>
        public bool DoubleSided { get; }

        /// <summary>False for a triangle with no normal, which is never indexed (the core drops degenerate triangles first).</summary>
        public bool Usable { get; }

        public static Face Create(in StaticTriangle triangle)
        {
            var cross = Vec3.Cross(triangle.B - triangle.A, triangle.C - triangle.A);
            var lengthSquared = Vec3.LengthSquared(cross);
            if (!(lengthSquared > 0f) || !float.IsFinite(lengthSquared))
            {
                return new Face(triangle, cross, default, false);
            }

            var length = SimMath.Sqrt(lengthSquared);
            return new Face(triangle, cross, new Vec3(cross.X / length, cross.Y / length, cross.Z / length), true);
        }
    }

    /// <summary>Which kinds of static triangle a segment test considers.</summary>
    [Flags]
    private enum Surfaces
    {
        /// <summary>The heightfield's triangles.</summary>
        Heightfield = 1,

        /// <summary>The meshes' triangles.</summary>
        Meshes = 2,

        /// <summary>Every triangle.</summary>
        All = Heightfield | Meshes,
    }

    /// <summary>A corner's contact with a static triangle, for one internal substep.</summary>
    private struct StaticContact
    {
        public int Body;
        public Vec3 Arm;
        public Vec3 Normal;
        public Vec3 Tangent1;
        public Vec3 Tangent2;
        public float NormalMass;
        public float Tangent1Mass;
        public float Tangent2Mass;
        public float Bias;
        public float NormalImpulse;
        public float Tangent1Impulse;
        public float Tangent2Impulse;
    }

    /// <summary>Two chassis's contact along their separating axis, for one internal substep.</summary>
    private struct PairContact
    {
        public int A;
        public int B;
        public Vec3 Axis;
        public float MaxClosing;
        public float Mass;
        public float Impulse;
    }
}
