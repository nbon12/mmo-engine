using System;
using System.Threading;
using MmoEngine.SimCore.Geometry;

namespace MmoEngine.SimCore.Vehicles.Fixture;

/// <summary>
/// The engine-free fixture engine (FR-035; specs/016-vehicle-physics-selection/research.md R22,
/// contracts/engine-adapter.md#adapters): a small rigid-body model behind <see cref="IVehicleEngine"/> that
/// the checks, the statuses, the divergence measurement and the orchestration are proven on, independent of
/// which real engine passes. It never takes part in a real decision.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Load"/> indexes the core's static triangles and derives <see cref="InternalSubsteps"/> from the
/// configured top speed and contact tolerance; <see cref="Begin"/> takes the world's vehicle IDs and sizes the
/// contact buffers; <see cref="Step"/> runs <see cref="FixtureModel"/> over the bodies it is given. Nothing a
/// <see cref="Step"/> computes survives it: the bodies cross in and out whole and every buffer is rewritten
/// before it is read, so the fixture is stateless by construction (its history-free mode, research R5) and two
/// instances given the same inputs give the same bits.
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

    /// <summary>The highest vehicle ID (data-model.md, Conventions).</summary>
    private const uint MaxVehicleId = 65535;

    private static readonly EngineResult Ok = new(EngineResultCode.Ok, 0);

    private FixtureModel? _model;
    private uint[] _ids = [];
    private int _count;
    private bool _begun;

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
    /// Indexes <paramref name="triangles"/> (the core's kept triangles, in triangle-ID order) and derives the
    /// internal substep count from <paramref name="config"/>. Discards any bodies, so a later <see cref="Step"/>
    /// needs a new <see cref="Begin"/>.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="config"/> is null.</exception>
    public EngineResult Load(ReadOnlySpan<StaticTriangle> triangles, CompiledVehicleConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _begun = false;
        _count = 0;
        _model = null;
        for (var i = 0; i < triangles.Length; i++)
        {
            ref readonly var triangle = ref triangles[i];
            if (!IsFinite(triangle.A) || !IsFinite(triangle.B) || !IsFinite(triangle.C))
            {
                return new EngineResult(EngineResultCode.LoadRefused, NonFiniteTriangleDetail);
            }
        }

        _model = new FixtureModel(triangles, config);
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

        if (_ids.Length < vehicleIds.Length)
        {
            _ids = new uint[vehicleIds.Length];
        }

        vehicleIds.CopyTo(_ids);
        _count = vehicleIds.Length;
        model.Begin(_count);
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
        return model.Step(bodiesOut, substepLength) ? Ok : new EngineResult(EngineResultCode.Faulted, QueryCapacityDetail);
    }

    private static bool IsFinite(Vec3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}
