using System;
using System.Threading;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Math;

namespace MmoEngine.SimCore.Vehicles.Fixture;

/// <summary>
/// The engine-free fixture engine (FR-035; specs/016-vehicle-physics-selection/research.md R22,
/// contracts/engine-adapter.md#adapters): a small rigid-body model behind <see cref="IVehicleEngine"/> that
/// the checks, the statuses, the divergence measurement and the orchestration are proven on, independent of
/// which real engine passes. It never takes part in a real decision.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Load"/> indexes the core's static triangles, derives <see cref="InternalSubsteps"/> from the
/// configured top speed and contact tolerance, and sizes every per-vehicle and contact buffer from the
/// configuration's <c>maxVehicles</c> (tasks.md T105); <see cref="Begin"/> takes the world's vehicle IDs into those
/// buffers; <see cref="Step"/> runs <see cref="FixtureModel"/> over the bodies it is given. Nothing a
/// <see cref="Step"/> computes survives it: the bodies cross in and out whole and every buffer is rewritten
/// before it is read, so the fixture is stateless by construction (its history-free mode, research R5) and two
/// instances given the same inputs give the same bits. Only the three faults below keep state, which is what each
/// of them exists to show.
/// </para>
/// <para>
/// The fault table's model faults that need history act here, before the model's step (data-model.md, Fixture
/// engine and fault table); the others act in <see cref="FixtureModel"/>:
/// </para>
/// <list type="bullet">
/// <item><description><see cref="FaultCode.StateSurvivesReload"/>: the count of steps this instance has run is kept
/// across <see cref="Load"/>, and after a <see cref="Load"/> that finds it nonzero every step adds
/// <see cref="ReloadNudge"/> m/s to each body's linear velocity x. A fresh instance never shows it, so only US1
/// scenario 9, which loads one instance twice, sees its second run differ.</description></item>
/// <item><description><see cref="FaultCode.HiddenAccumulator"/>: the seconds stepped since <see cref="Begin"/>, kept
/// outside the canonical state; once they pass <see cref="AccumulatorSeconds"/>, every step lowers each body's linear
/// velocity y by <see cref="AccumulatorNudge"/> m/s. A world reloaded at a window start counts from 0 again, so US1
/// scenario 10 sees it differ; the 2 s keeps it out of <c>rejected-commands</c>' rejected steps (the last at step 40,
/// 1.33 s), so US1 scenario 11's one-step worlds do not.</description></item>
/// <item><description><see cref="FaultCode.RejectedCommandApplied"/>: the engine sees no command, so it acts on what a
/// rejected command's step looks like from the bodies: the drive the core applied stops. Per body it keeps the
/// velocity the last step read back and that step's drive, the change of the body's velocity along its forward axis
/// between the last step's output and the next step's input (the core's tire impulses in between). When the last
/// step's drive was at least half the drive's <c>driveForce / massKg · dt</c> and this step's is under a quarter of
/// it either way, at a forward speed between <see cref="ReleaseMinSpeed"/> and <see cref="ReleaseMaxSpeed"/> m/s, it
/// applies the rejected command's <c>Back</c>: the forward speed loses <c>brakeDeceleration · dt</c>, down to 0. A
/// world loaded at that step has no history and steps the neutral input, which US1 scenario 11 compares against. It
/// needs two steps of history, and no named stream releases the drive in that speed band but
/// <c>rejected-commands</c>, at its rejected steps 10, 20, 30 and 40, none of which is one or two steps after a
/// window start, so US1 scenario 10's reloaded worlds see what the first world does.</description></item>
/// </list>
/// <para>
/// <see cref="FaultCode.BrowserPerturbStep15"/> and <see cref="FaultCode.BrowserHiddenAccumulator"/> are inert here:
/// they act only through the agreement manifest's <c>injectedFault</c>.
/// </para>
/// <para>
/// A step runs on the calling thread, allocates nothing and takes no lock (FR-025, FR-034). The only ambient
/// value it reads is the calling thread's ID, kept in <see cref="LastStepThreadId"/> for the test that holds
/// it to the calling thread; no result depends on it.
/// </para>
/// <para>
/// Refusals and faults carry the fixture's own detail codes: <see cref="EngineResultCode.LoadRefused"/> with
/// <see cref="NonFiniteTriangleDetail"/> from <see cref="Load"/>, and with <see cref="NotLoadedDetail"/>,
/// <see cref="TooManyVehiclesDetail"/> or <see cref="VehicleIdsDetail"/> from <see cref="Begin"/>; and
/// <see cref="EngineResultCode.Faulted"/> with <see cref="NotBegunDetail"/>, <see cref="BodiesDetail"/> or
/// <see cref="QueryCapacityDetail"/> from <see cref="Step"/>.
/// </para>
/// </remarks>
public sealed class FixtureEngine : IVehicleEngine
{
    /// <summary>The most internal substeps one <see cref="Step"/> divides its substep into.</summary>
    public const int MaxInternalSubsteps = FixtureModel.MaxInternalSubsteps;

    /// <summary><see cref="Load"/>: a triangle has a vertex that is not finite.</summary>
    public const int NonFiniteTriangleDetail = 1;

    /// <summary><see cref="Begin"/> or <see cref="Step"/> before any <see cref="Load"/>.</summary>
    public const int NotLoadedDetail = 2;

    /// <summary><see cref="Begin"/>: more vehicles than the configuration's <c>maxVehicles</c>.</summary>
    public const int TooManyVehiclesDetail = 3;

    /// <summary><see cref="Begin"/>: the vehicle IDs are not strictly ascending in [1, 65535].</summary>
    public const int VehicleIdsDetail = 4;

    /// <summary><see cref="Step"/> before a <see cref="Begin"/> since the last <see cref="Load"/>.</summary>
    public const int NotBegunDetail = 5;

    /// <summary><see cref="Step"/>: the bodies' count or IDs differ from <see cref="Begin"/>'s, or the output's length from the input's.</summary>
    public const int BodiesDetail = 6;

    /// <summary><see cref="Step"/>: a chassis's static-triangle candidates did not fit the fixture's query buffer.</summary>
    public const int QueryCapacityDetail = 7;

    /// <summary><see cref="FaultCode.StateSurvivesReload"/>: what each step of a reloaded instance adds to every body's linear velocity x, m/s.</summary>
    public const float ReloadNudge = 1f / 1024f;

    /// <summary><see cref="FaultCode.HiddenAccumulator"/>: the seconds since <see cref="Begin"/> after which it acts.</summary>
    public const float AccumulatorSeconds = 2f;

    /// <summary><see cref="FaultCode.HiddenAccumulator"/>: what each later step takes from every body's linear velocity y, m/s.</summary>
    public const float AccumulatorNudge = 1f / 1048576f;

    /// <summary><see cref="FaultCode.RejectedCommandApplied"/>: the band of forward speed, m/s, in which a released drive is braked.</summary>
    public const float ReleaseMinSpeed = 0.5f;

    /// <summary>The top of <see cref="ReleaseMinSpeed"/>'s band, below the turning test's governed 5 m/s.</summary>
    public const float ReleaseMaxSpeed = 4.5f;

    /// <summary>The highest vehicle ID (data-model.md, Conventions).</summary>
    private const uint MaxVehicleId = 65535;

    /// <summary>The steps of history <see cref="FaultCode.RejectedCommandApplied"/> needs: the last step's drive, and this one's.</summary>
    private const int ReleaseHistory = 2;

    private static readonly EngineResult Ok = new(EngineResultCode.Ok, 0);

    private FixtureModel? _model;
    private uint[] _ids = [];
    private int _count;
    private bool _begun;

    // The faults' state (this class's remarks): the steps run, kept across Load; whether the last Load found it
    // nonzero; the seconds since Begin; and per body the velocity read back and the drive of the last step, with the
    // steps of that history since Begin.
    private long _stepsRun;
    private bool _reloaded;
    private float _elapsed;
    private float _driveAcceleration;
    private float _brakeDeceleration;
    private Vec3[] _lastVelocity = [];
    private float[] _lastDrive = [];
    private int _history;

    /// <summary>An unloaded engine with <paramref name="identity"/> and <paramref name="fault"/>; <see cref="FixtureEngineFactory"/> makes them.</summary>
    internal FixtureEngine(EngineIdentity identity, FaultCode fault)
    {
        Identity = identity;
        Fault = fault;
    }

    /// <summary>The fixture's identity: <see cref="EngineCode.Fixture"/>, its pin file's release and fingerprint.</summary>
    public EngineIdentity Identity { get; }

    /// <summary>
    /// Releases nothing: every buffer the fixture keeps is managed memory, which the collector frees with the
    /// instance. It exists because the interface's owner disposes every engine it creates.
    /// </summary>
    public void Dispose()
    {
    }

    /// <summary>The fault this instance runs with.</summary>
    public FaultCode Fault { get; }

    /// <summary>
    /// The internal substeps one <see cref="Step"/> divides its substep into, derived by the last
    /// <see cref="Load"/> from the configuration (<see cref="FixtureModel.InternalSubstepsFor"/>); 0 before it.
    /// </summary>
    public int InternalSubsteps => _model?.InternalSubsteps ?? 0;

    /// <summary>The managed thread ID that ran the last <see cref="Step"/>'s integration; 0 before the first.</summary>
    public int LastStepThreadId { get; private set; }

    /// <summary>
    /// Indexes <paramref name="triangles"/> (the core's kept triangles, in triangle-ID order), derives the
    /// internal substep count from <paramref name="config"/> and sizes the per-vehicle buffers for its
    /// <c>maxVehicles</c>. Discards any bodies, so a later <see cref="Step"/> needs a new <see cref="Begin"/>.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="config"/> is null.</exception>
    public EngineResult Load(ReadOnlySpan<StaticTriangle> triangles, CompiledVehicleConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _begun = false;
        _count = 0;
        _model = null;
        _reloaded = _stepsRun != 0;
        _elapsed = 0f;
        _history = 0;
        for (var i = 0; i < triangles.Length; i++)
        {
            ref readonly var triangle = ref triangles[i];
            if (!IsFinite(triangle.A) || !IsFinite(triangle.B) || !IsFinite(triangle.C))
            {
                return new EngineResult(EngineResultCode.LoadRefused, NonFiniteTriangleDetail);
            }
        }

        _model = new FixtureModel(triangles, config, Fault);
        var maxVehicles = config.MaxVehicles;
        if (_ids.Length < maxVehicles)
        {
            _ids = new uint[maxVehicles];
            _lastVelocity = new Vec3[maxVehicles];
            _lastDrive = new float[maxVehicles];
        }

        _driveAcceleration = config.DriveForce / config.MassKg;
        _brakeDeceleration = config.BrakeDeceleration;
        return Ok;
    }

    /// <summary>Takes the world's vehicle IDs, strictly ascending in [1, 65535], at most <c>maxVehicles</c> of them.</summary>
    public EngineResult Begin(ReadOnlySpan<uint> vehicleIds)
    {
        _begun = false;
        var model = _model;
        if (model is null)
        {
            return new EngineResult(EngineResultCode.LoadRefused, NotLoadedDetail);
        }

        if (vehicleIds.Length > model.MaxVehicles)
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

        // Load sized the buffers for maxVehicles, which the count was checked against, so Begin allocates nothing.
        vehicleIds.CopyTo(_ids);
        _count = vehicleIds.Length;
        model.Begin(_count);
        _elapsed = 0f;
        _history = 0;
        _begun = true;
        return Ok;
    }

    /// <summary>
    /// One substep: <paramref name="bodiesIn"/> are copied into <paramref name="bodiesOut"/>, which
    /// <see cref="FixtureModel.Step"/> integrates over <paramref name="substepLength"/> seconds with gravity and
    /// the chassis contacts. Runs on the calling thread and allocates nothing.
    /// </summary>
    public EngineResult Step(ReadOnlySpan<VehicleBody> bodiesIn, Span<VehicleBody> bodiesOut, float substepLength)
    {
        var model = _model;
        if (model is null)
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

        LastStepThreadId = Thread.CurrentThread.ManagedThreadId;
        bodiesIn.CopyTo(bodiesOut);
        HistoryFault(bodiesIn, bodiesOut, substepLength);
        var stepped = model.Step(bodiesOut, substepLength);
        if (Fault == FaultCode.RejectedCommandApplied)
        {
            Remember(bodiesIn, bodiesOut);
        }

        _stepsRun++;
        return stepped ? Ok : new EngineResult(EngineResultCode.Faulted, QueryCapacityDetail);
    }

    /// <summary>The faults that keep state (this class's remarks), on <paramref name="bodies"/> before the model's step.</summary>
    private void HistoryFault(ReadOnlySpan<VehicleBody> bodiesIn, Span<VehicleBody> bodies, float dt)
    {
        switch (Fault)
        {
            case FaultCode.StateSurvivesReload when _reloaded:
                for (var i = 0; i < _count; i++)
                {
                    var v = bodies[i].LinearVelocity;
                    bodies[i].LinearVelocity = new Vec3(v.X + ReloadNudge, v.Y, v.Z);
                }

                break;

            case FaultCode.HiddenAccumulator:
                _elapsed += dt;
                if (_elapsed > AccumulatorSeconds)
                {
                    for (var i = 0; i < _count; i++)
                    {
                        var v = bodies[i].LinearVelocity;
                        bodies[i].LinearVelocity = new Vec3(v.X, v.Y - AccumulatorNudge, v.Z);
                    }
                }

                break;

            case FaultCode.RejectedCommandApplied when _history >= ReleaseHistory:
                {
                    var impulse = _driveAcceleration * dt;
                    for (var i = 0; i < _count; i++)
                    {
                        Quat.Axes(bodiesIn[i].Orientation, out _, out _, out var forward);
                        var velocity = bodiesIn[i].LinearVelocity;
                        var drive = Vec3.Dot(velocity - _lastVelocity[i], forward);
                        var speed = Vec3.Dot(velocity, forward);
                        if (_lastDrive[i] >= impulse * 0.5f
                            && MathF.Abs(drive) < impulse * 0.25f
                            && speed > ReleaseMinSpeed
                            && speed < ReleaseMaxSpeed)
                        {
                            bodies[i].LinearVelocity = velocity - (forward * SimMath.Min(_brakeDeceleration * dt, speed));
                        }
                    }

                    break;
                }

            default:
                break;
        }
    }

    /// <summary><see cref="FaultCode.RejectedCommandApplied"/>'s history: each body's drive this step, and the velocity it read back.</summary>
    private void Remember(ReadOnlySpan<VehicleBody> bodiesIn, ReadOnlySpan<VehicleBody> bodiesOut)
    {
        for (var i = 0; i < _count; i++)
        {
            Quat.Axes(bodiesIn[i].Orientation, out _, out _, out var forward);
            _lastDrive[i] = _history > 0 ? Vec3.Dot(bodiesIn[i].LinearVelocity - _lastVelocity[i], forward) : 0f;
            _lastVelocity[i] = bodiesOut[i].LinearVelocity;
        }

        _history = System.Math.Min(_history + 1, ReleaseHistory);
    }

    private static bool IsFinite(Vec3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
