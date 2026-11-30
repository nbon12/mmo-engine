using System;

namespace MmoEngine.SimCore.Vehicles;

/// <summary>
/// One engine-neutral interface through which the one harness drives every candidate (FR-003,
/// specs/016-vehicle-physics-selection/contracts/engine-adapter.md#interface). The core owns the vehicle
/// model; an engine integrates rigid chassis bodies under gravity and resolves chassis-against-static and
/// chassis-against-chassis contacts, nothing else (FR-033). An instance belongs to one world, which is its
/// only caller, and it keeps every buffer it needs from <see cref="Load"/> and <see cref="Begin"/>.
/// </summary>
/// <remarks>
/// The caller of <see cref="IVehicleEngineFactory.Create"/> owns the instance: it disposes it once, after its
/// world's last call, on every path, a refused <see cref="Load"/> or <see cref="Begin"/> and a faulted step
/// included. <see cref="IDisposable.Dispose"/> releases what <see cref="Load"/> and <see cref="Begin"/> kept (an
/// engine library's world-owned native memory, which no finalizer frees), may be called more than once, is
/// never called from <see cref="Step"/>, and no other member is called after it.
/// </remarks>
public interface IVehicleEngine : IDisposable
{
    /// <summary>The engine's identity: its code, its pinned release and its fingerprint (FR-002).</summary>
    EngineIdentity Identity { get; }

    /// <summary>
    /// Once per world: the core's kept static triangles, in triangle-ID order, and the compiled vehicle
    /// configuration. May allocate. Discards any bodies, so a later <see cref="Step"/> needs a new
    /// <see cref="Begin"/>.
    /// </summary>
    EngineResult Load(ReadOnlySpan<StaticTriangle> triangles, CompiledVehicleConfig config);

    /// <summary>
    /// At the world's reset: its vehicle IDs, strictly ascending. May allocate. Every later
    /// <see cref="Step"/> passes bodies with exactly these IDs, in this order.
    /// </summary>
    EngineResult Begin(ReadOnlySpan<uint> vehicleIds);

    /// <summary>
    /// One substep (FR-009): <paramref name="bodiesIn"/>, in ascending vehicle ID, are written into the
    /// engine, integrated with gravity over <paramref name="substepLength"/> seconds, their contacts resolved,
    /// and read back into <paramref name="bodiesOut"/>, element for element. Runs on the calling thread,
    /// allocates nothing and takes no lock (FR-025, FR-034). <see cref="EngineResultCode.Faulted"/> stops the
    /// world step with <c>EngineFault</c>; the core still checks the bodies read back for non-finite values.
    /// </summary>
    EngineResult Step(ReadOnlySpan<VehicleBody> bodiesIn, Span<VehicleBody> bodiesOut, float substepLength);
}
