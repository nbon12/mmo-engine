using System;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Vehicles;

/// <summary>
/// The vehicle stages V1 to V5 of a world step (FR-005, FR-008, FR-009, FR-012;
/// specs/016-vehicle-physics-selection/data-model.md, World step order), which <see cref="SimWorld"/> runs after
/// 015's stages 1 to 5 for a world created with a vehicle configuration and an engine:
/// </summary>
/// <remarks>
/// <list type="table">
/// <item><term>V1</term><description>Validates each vehicle's command with 015's
/// <see cref="InputValidator.Validate"/> against its <c>LastSequence</c> and <c>input.weaponSlots</c>, in
/// ascending vehicle ID. An accepted command's buttons drive the vehicle and its sequence becomes the
/// vehicle's <c>LastSequence</c>; a rejected one adds <c>{VehicleId, Reason}</c> to the vehicle input-rejection
/// events, and the vehicle, like one with no command, steps with the neutral input (no button).</description></item>
/// <item><term>V2, V3</term><description>For each of the K substeps: the <see cref="WheelModel"/> for every
/// vehicle in ascending ID, then one <see cref="IVehicleEngine.Step"/> call with the bodies in ascending ID and
/// the compiled substep length. A result other than <see cref="EngineResultCode.Ok"/> stops the step with
/// <see cref="StepFaultCode.EngineFault"/> and the engine's detail. Each body read back is checked: a NaN or an
/// infinity stops the step with <see cref="StepFaultCode.NonFinite"/> naming the field, such as
/// <c>vehicles[0].angularVelocity.y</c>. A world with no vehicle makes no engine call.</description></item>
/// <item><term>V4</term><description>After the last substep, each vehicle in index order, x, then z, then y: x or
/// z outside the heightfield's X–Z extent (015's playable area, its edges inside), or |y| above 8192 m, stops the
/// step with <see cref="StepFaultCode.VehicleOutOfBounds"/> naming <c>vehicles[i].position.x</c>, <c>.z</c> or
/// <c>.y</c>.</description></item>
/// <item><term>V5</term><description>The vehicle contacts that began, by <see cref="VehicleContacts"/>, from the
/// committed poses and the poses after the last substep.</description></item>
/// </list>
/// <para>
/// Every buffer is allocated once, in the constructor, from <c>vehicles.maxVehicles</c>; a step allocates
/// nothing, and its loops are bounded by the vehicles, K, the four wheels and <c>tireSolverIterations</c>.
/// </para>
/// </remarks>
internal sealed class VehicleStep
{
    private readonly CompiledVehicleConfig _config;
    private readonly IVehicleEngine _engine;
    private readonly WheelModel _wheelModel;
    private readonly VehicleContacts _contacts;
    private readonly int _weaponSlots;
    private readonly float _minX;
    private readonly float _maxX;
    private readonly float _minZ;
    private readonly float _maxZ;

    // V1: the buttons each vehicle steps with, and this step's rejections.
    private readonly Buttons[] _buttons;
    private readonly VehicleInputRejectionEvent[] _rejections;
    private int _rejectionCount;

    // V3: the bodies handed to the engine and read back.
    private readonly VehicleBody[] _bodiesIn;
    private readonly VehicleBody[] _bodiesOut;

    /// <summary>The stages for <paramref name="config"/> over <paramref name="collision"/>, stepping <paramref name="engine"/>.</summary>
    public VehicleStep(CompiledVehicleConfig config, CollisionWorld collision, IVehicleEngine engine, int weaponSlots)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(collision);
        ArgumentNullException.ThrowIfNull(engine);
        _config = config;
        _engine = engine;
        _weaponSlots = weaponSlots;
        _wheelModel = new WheelModel(config, collision);
        _contacts = new VehicleContacts(config);
        var heightfield = collision.Heightfield;
        _minX = heightfield.MinX;
        _maxX = heightfield.MaxX;
        _minZ = heightfield.MinZ;
        _maxZ = heightfield.MaxZ;
        var maxVehicles = config.MaxVehicles;
        _buttons = new Buttons[maxVehicles];
        _rejections = new VehicleInputRejectionEvent[maxVehicles];
        _bodiesIn = new VehicleBody[maxVehicles];
        _bodiesOut = new VehicleBody[maxVehicles];
    }

    /// <summary>The vehicle contacts the last step that reached V5 found begun, in ascending pair.</summary>
    public ReadOnlySpan<VehicleContactEvent> Contacts => _contacts.Contacts;

    /// <summary>The vehicle input rejections of the last step, in ascending vehicle ID.</summary>
    public ReadOnlySpan<VehicleInputRejectionEvent> Rejections => _rejections.AsSpan(0, _rejectionCount);

    /// <summary>The event buffers' capacities: the contacts' and the rejections'.</summary>
    internal (int Contacts, int Rejections) Capacities => (_contacts.Capacity, _rejections.Length);

    /// <summary>
    /// Runs V1 to V5: <paramref name="next"/> starts as a copy of <paramref name="committed"/> and ends as the
    /// next state's vehicles. Returns <c>default</c> when every stage succeeds, or the first fault.
    /// </summary>
    public StepFault Run(ReadOnlySpan<VehicleState> committed, Span<VehicleState> next, ReadOnlySpan<VehicleCommand> commands)
    {
        var count = committed.Length;
        committed.CopyTo(next);
        var vehicles = next[..count];
        MergeInputs(vehicles, commands);

        if (count > 0)
        {
            var fault = Substeps(vehicles);
            if (fault.Code != StepFaultCode.None)
            {
                return fault;
            }

            fault = Bounds(vehicles);
            if (fault.Code != StepFaultCode.None)
            {
                return fault;
            }
        }

        return _contacts.Derive(committed, vehicles);
    }

    /// <summary>
    /// V1, as 015's stage 1 merges character commands: at most one command per vehicle, ascending index; a
    /// command whose index is below the vehicle being merged is skipped, one past the last vehicle ignored.
    /// </summary>
    private void MergeInputs(Span<VehicleState> vehicles, ReadOnlySpan<VehicleCommand> commands)
    {
        _rejectionCount = 0;
        var count = vehicles.Length;
        var limit = commands.Length < count ? commands.Length : count;
        var k = 0;
        for (var i = 0; i < count; i++)
        {
            while (k < limit && commands[k].VehicleIndex < i)
            {
                k++;
            }

            ref var vehicle = ref vehicles[i];
            _buttons[i] = 0;
            if (k >= limit || commands[k].VehicleIndex != i)
            {
                continue;
            }

            var command = commands[k].Command;
            k++;
            var reason = InputValidator.Validate(in command, vehicle.LastSequence, _weaponSlots);
            if (reason == InputRejection.None)
            {
                _buttons[i] = command.Buttons;
                vehicle.LastSequence = command.Sequence;
                continue;
            }

            _rejections[_rejectionCount] = new VehicleInputRejectionEvent { VehicleId = vehicle.Id, Reason = reason };
            _rejectionCount++;
        }
    }

    /// <summary>V2 and V3: K substeps of the wheel model and one engine call each.</summary>
    private StepFault Substeps(Span<VehicleState> vehicles)
    {
        var count = vehicles.Length;
        var bodiesIn = _bodiesIn.AsSpan(0, count);
        var bodiesOut = _bodiesOut.AsSpan(0, count);
        var substepLength = _config.SubstepLength;
        for (var k = 0; k < _config.Substeps; k++)
        {
            for (var i = 0; i < count; i++)
            {
                ref var vehicle = ref vehicles[i];
                _wheelModel.Substep(ref vehicle, _buttons[i]);
                bodiesIn[i] = new VehicleBody
                {
                    Id = vehicle.Id,
                    Position = vehicle.Position,
                    Orientation = vehicle.Orientation,
                    LinearVelocity = vehicle.LinearVelocity,
                    AngularVelocity = vehicle.AngularVelocity,
                };
            }

            var result = _engine.Step(bodiesIn, bodiesOut, substepLength);
            if (result.Code != EngineResultCode.Ok)
            {
                return StepFault.Engine(result.EngineDetail);
            }

            for (var i = 0; i < count; i++)
            {
                ref readonly var body = ref bodiesOut[i];
                var bad = FirstNonFinite(in body);
                if (bad >= 0)
                {
                    return new StepFault(StepFaultCode.NonFinite, bad, i);
                }

                ref var vehicle = ref vehicles[i];
                vehicle.Position = body.Position;
                vehicle.Orientation = body.Orientation;
                vehicle.LinearVelocity = body.LinearVelocity;
                vehicle.AngularVelocity = body.AngularVelocity;
            }
        }

        return default;
    }

    /// <summary>V4: the playable area in X and Z, edges inside, and ±8192 m in Y; x, then z, then y, lowest index first.</summary>
    private StepFault Bounds(ReadOnlySpan<VehicleState> vehicles)
    {
        for (var i = 0; i < vehicles.Length; i++)
        {
            var position = vehicles[i].Position;
            if (position.X < _minX || position.X > _maxX)
            {
                return new StepFault(StepFaultCode.VehicleOutOfBounds, StateSerializer.VehiclePositionXField, i);
            }

            if (position.Z < _minZ || position.Z > _maxZ)
            {
                return new StepFault(StepFaultCode.VehicleOutOfBounds, StateSerializer.VehiclePositionXField + 2, i);
            }

            if (position.Y < -StateSerializer.MaxCoordinate || position.Y > StateSerializer.MaxCoordinate)
            {
                return new StepFault(StepFaultCode.VehicleOutOfBounds, StateSerializer.VehiclePositionXField + 1, i);
            }
        }

        return default;
    }

    /// <summary>The ordinal of the body's first non-finite float in layout order, or −1 when every one is finite.</summary>
    private static int FirstNonFinite(in VehicleBody body)
    {
        var position = FirstNonFinite(body.Position, StateSerializer.VehiclePositionXField);
        if (position >= 0)
        {
            return position;
        }

        var q = body.Orientation;
        if (!float.IsFinite(q.X))
        {
            return StateSerializer.OrientationXField;
        }

        if (!float.IsFinite(q.Y))
        {
            return StateSerializer.OrientationXField + 1;
        }

        if (!float.IsFinite(q.Z))
        {
            return StateSerializer.OrientationXField + 2;
        }

        if (!float.IsFinite(q.W))
        {
            return StateSerializer.OrientationXField + 3;
        }

        var linear = FirstNonFinite(body.LinearVelocity, StateSerializer.LinearVelocityXField);
        return linear >= 0 ? linear : FirstNonFinite(body.AngularVelocity, StateSerializer.AngularVelocityXField);
    }

    private static int FirstNonFinite(Vec3 vector, int firstOrdinal)
    {
        if (!float.IsFinite(vector.X))
        {
            return firstOrdinal;
        }

        if (!float.IsFinite(vector.Y))
        {
            return firstOrdinal + 1;
        }

        return float.IsFinite(vector.Z) ? -1 : firstOrdinal + 2;
    }
}
