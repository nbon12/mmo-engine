using System;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Vehicles;

/// <summary>
/// Stage V5 of the vehicle step (FR-012; specs/016-vehicle-physics-selection/data-model.md, World step order;
/// contracts/vehicle-formats.md#vehicle-events): the vehicle contact events, derived by the core from the
/// canonical poses, never from an engine. A contact between two vehicles begins in a step when their chassis'
/// <see cref="ChassisBox.Separation(Vec3, Quat, Vec3, Quat, Vec3, float)"/> (from the positions, the orientations,
/// the configured half-extents and offset) is at most <c>vehicles.contactTolerance</c> at the end of the step and
/// was above it at the end of the step before.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Derive"/> tests every pair (i, j), i &lt; j, of the vehicles in ascending ID, i outer and j inner,
/// so the events are in ascending pair (lower ID, higher ID). Each pose is first tested against a bounding
/// sphere: along one of A's face axes the centres are at least <c>|T| / √3</c> apart and each box reaches at most
/// |h| from its centre, so a pair whose centres of mass are farther apart than
/// <c>√3 · ((2 · |h|) + tolerance) + 2 · |offsetY|</c> (widened by <see cref="RejectSlack"/>) has a separation
/// above the tolerance, and only the pairs inside it reach <see cref="ChassisBox"/>.
/// </para>
/// <para>
/// The stage keeps no pose between calls: the poses before are the ones it is given, which the world sets to
/// the loaded state's at <c>Reset</c>. Its event buffer of <see cref="Capacity"/> = 8 × <c>maxVehicles</c> is
/// allocated once, when the world creates it; one more begun contact faults the step with
/// <see cref="StepFaultCode.QueryCapacityExceeded"/> at <c>events.vehicleContacts.count</c>. A call allocates
/// nothing, and its loops are bounded by the number of vehicles.
/// </para>
/// </remarks>
public sealed class VehicleContacts
{
    /// <summary>The margin added to the bounding-sphere distance, so float rounding never rejects a pair <see cref="ChassisBox"/> would find within the tolerance.</summary>
    public const float RejectSlack = 0.0625f;

    /// <summary>√3, rounded up.</summary>
    private const float SqrtThree = 1.7320509f;

    private readonly Vec3 _halfExtents;
    private readonly float _offsetY;
    private readonly float _tolerance;
    private readonly float _rejectDistanceSquared;
    private readonly VehicleContactEvent[] _contacts;
    private int _count;

    /// <summary>The world-owned stage for <paramref name="config"/>; its event buffer is allocated here, once.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="config"/> is null.</exception>
    public VehicleContacts(CompiledVehicleConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _halfExtents = config.ChassisHalfExtents;
        _offsetY = config.ChassisOffsetY;
        _tolerance = config.ContactTolerance;
        var reject = ((SqrtThree * ((2f * Vec3.Length(_halfExtents)) + _tolerance)) + (2f * float.Abs(_offsetY))) + RejectSlack;
        _rejectDistanceSquared = reject * reject;
        Capacity = checked(StateSerializer.VehicleContactsPerVehicle * config.MaxVehicles);
        _contacts = new VehicleContactEvent[Capacity];
    }

    /// <summary>The most contacts that may begin in one step: 8 × <c>vehicles.maxVehicles</c>.</summary>
    public int Capacity { get; }

    /// <summary>The contacts the last <see cref="Derive"/> found begun, in ascending pair; empty after a fault.</summary>
    public ReadOnlySpan<VehicleContactEvent> Contacts => _contacts.AsSpan(0, _count);

    /// <summary>
    /// Derives the contacts that begin between <paramref name="previous"/>, the vehicles at the end of the step
    /// before (the loaded state's for the first step after a load), and <paramref name="next"/>, the same
    /// vehicles at the end of this step, both in ascending ID. Returns <c>default</c> (code
    /// <see cref="StepFaultCode.None"/>) with <see cref="Contacts"/> holding them, or, when more than
    /// <see cref="Capacity"/> begin, <see cref="StepFaultCode.QueryCapacityExceeded"/> at
    /// <c>events.vehicleContacts.count</c> with <see cref="Contacts"/> empty.
    /// </summary>
    /// <exception cref="ArgumentException">The two lists do not hold the same number of vehicles.</exception>
    public StepFault Derive(ReadOnlySpan<VehicleState> previous, ReadOnlySpan<VehicleState> next)
    {
        if (previous.Length != next.Length)
        {
            throw new ArgumentException("The vehicles before and after the step must be the same vehicles.", nameof(next));
        }

        _count = 0;
        var count = next.Length;
        for (var i = 0; i < count; i++)
        {
            ref readonly var a = ref next[i];
            for (var j = i + 1; j < count; j++)
            {
                ref readonly var b = ref next[j];
                if (!Within(a, b) || Within(previous[i], previous[j]))
                {
                    continue;
                }

                if (_count == _contacts.Length)
                {
                    _count = 0;
                    return new StepFault(StepFaultCode.QueryCapacityExceeded, StateSerializer.VehicleContactCountField, 0);
                }

                _contacts[_count] = new VehicleContactEvent { LowerId = a.Id, HigherId = b.Id };
                _count++;
            }
        }

        return default;
    }

    /// <summary>
    /// True when the two chassis' separation is at most the tolerance; a pair outside the bounding-sphere
    /// distance is not, without the separating-axis test.
    /// </summary>
    private bool Within(in VehicleState a, in VehicleState b)
    {
        var between = b.Position - a.Position;
        if (Vec3.LengthSquared(between) > _rejectDistanceSquared)
        {
            return false;
        }

        return ChassisBox.Separation(a.Position, a.Orientation, b.Position, b.Orientation, _halfExtents, _offsetY) <= _tolerance;
    }
}
