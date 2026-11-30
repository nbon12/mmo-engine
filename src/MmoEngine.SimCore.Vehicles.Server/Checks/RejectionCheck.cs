using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Vehicles.Server.Checks;

/// <summary>
/// US1 scenario 11's check (FR-008; specs/016-vehicle-physics-selection/spec.md): "Given a vehicle command with an
/// out-of-range value (unknown button bits, a pitch out of range, a weapon slot outside the configured slots, or a
/// sequence number that does not increase), When it is offered to the step, Then the check passes only if the command
/// is rejected with 015's reason code and the vehicle is stepped with the neutral input, as a character is."
/// </summary>
/// <remarks>
/// It runs the stream on a fresh engine instance and finds the commands 015's rules reject as the core does: each
/// vehicle's commands validated in order by <see cref="InputValidator.Validate"/> against its last applied sequence
/// (the initial state's <c>lastSequence</c>, then each accepted command's) and the stream's <c>input.weaponSlots</c>.
/// At every step holding a rejected command it requires the step's <c>events.vehicleInputRejections</c> to hold each
/// rejected vehicle's ID with the rejection's code, and the committed vehicle records (offset P + 2, 112 bytes per
/// vehicle, <c>lastSequence</c> included) to equal those of a second world, on another fresh instance it disposes
/// once, loaded with the committed state of the step before (events cleared; the initial state for the first step)
/// and stepped once with the step's character commands and its accepted vehicle commands only, so each rejected vehicle
/// gets the neutral input. <c>differingSteps</c>, the steps that fail either, is at most <c>maxDifferingSteps</c>, 0;
/// a failure is <c>RejectionNotNeutral</c> <c>{stream, step}</c>, the first such step. A step fault in the run is
/// <c>StepFaulted</c>; one in a neutral world fails that step.
/// </remarks>
public static class RejectionCheck
{
    /// <summary>The scenario.</summary>
    public const string Scenario = "US1.11";

    /// <summary>A loaded or committed state's version: canonical state version 2.</summary>
    private const int StateVersion = 2;

    /// <summary>The <c>u16 vehicleCount</c> before the vehicle records.</summary>
    private const int VehicleCountLength = 2;

    /// <summary>A vehicle record's length.</summary>
    private const int VehicleLength = 112;

    /// <summary>The check's bound: no step differs.</summary>
    internal static CheckValues Bounds => CheckValues.Of(("maxDifferingSteps", 0.0));

    /// <summary>Runs the rejection check on <paramref name="streamBytes"/>, the stream <paramref name="stream"/>.</summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="CoreFormatException">The stream is refused.</exception>
    /// <exception cref="ConfigValidationException">The stream's configuration is invalid.</exception>
    /// <exception cref="InvalidOperationException">The engine refused <c>Load</c> or <c>Begin</c>.</exception>
    public static CheckResult Evaluate(string stream, ReadOnlySpan<byte> streamBytes, IReadOnlyList<CollisionWorld> worlds, IVehicleEngineFactory engines)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(worlds);
        ArgumentNullException.ThrowIfNull(engines);
        var decoded = RecordedStream.Decode(streamBytes);
        IReadOnlyList<RunRecord> run;
        try
        {
            run = CheckStates.ReadRecords(StreamRunner.Run(streamBytes, worlds, engines));
        }
        catch (StepFaultException ex)
        {
            return CheckResults.StepFaulted(Scenario, stream, ex, Bounds);
        }

        var config = CompiledConfig.Create(decoded.Config);
        var vehicles = CompiledVehicleConfig.Create(decoded.VehicleConfig ?? throw new ArgumentException($"{stream} is not a vehicle stream.", nameof(streamBytes)), decoded.StepHz);
        var collision = worlds.First(world => world is not null && world.Checksum == decoded.CollisionChecksum);
        var initial = CheckStates.Decode(decoded.InitialState.Span);
        var last = initial.Vehicles.Select(vehicle => vehicle.LastSequence).ToArray();

        var differing = 0;
        uint? firstDiffering = null;
        for (var i = 0; i < decoded.Steps.Count; i++)
        {
            var entry = decoded.Steps[i];
            var accepted = new List<VehicleCommand>();
            var rejected = new List<(int VehicleIndex, InputRejection Rejection)>();
            foreach (var command in entry.VehicleCommands)
            {
                var rejection = InputValidator.Validate(command.Command, last[command.VehicleIndex], config.WeaponSlots);
                if (rejection == InputRejection.None)
                {
                    last[command.VehicleIndex] = command.Command.Sequence;
                    accepted.Add(new VehicleCommand(command.VehicleIndex, command.Command));
                }
                else
                {
                    rejected.Add((command.VehicleIndex, rejection));
                }
            }

            if (rejected.Count == 0)
            {
                continue;
            }

            var before = i == 0 ? decoded.InitialState.ToArray() : run[i - 1].State;
            var committed = run[i].State;
            var events = CheckStates.Decode(committed);
            var beforeVehicles = CheckStates.Decode(before).Vehicles;
            var eventsHold = rejected.All(r => events.Rejections.Contains((beforeVehicles[r.VehicleIndex].Id, (byte)r.Rejection)));
            var characters = entry.Commands.Select(c => new CharacterCommand(c.CharacterIndex, c.Command)).ToArray();
            if (!eventsHold || !Neutral(config, collision, vehicles, engines, before, decoded.MatchSalt, characters, [.. accepted], committed))
            {
                differing++;
                firstDiffering ??= entry.Step;
            }
        }

        var failure = firstDiffering is null
            ? null
            : new CheckFailure { Reason = CheckReasons.RejectionNotNeutral, Stream = stream, Step = firstDiffering, Measured = differing, Bound = 0.0 };
        return CheckResults.Of(Scenario, CheckValues.Of(("differingSteps", differing)), Bounds, failure, stream);
    }

    /// <summary>
    /// Whether a world on a fresh instance, loaded with <paramref name="before"/> (events cleared) and stepped once with
    /// <paramref name="characters"/> and <paramref name="accepted"/>, commits the vehicle records <paramref name="committed"/> holds.
    /// </summary>
    private static bool Neutral(
        CompiledConfig config,
        CollisionWorld collision,
        CompiledVehicleConfig vehicles,
        IVehicleEngineFactory engines,
        byte[] before,
        ulong matchSalt,
        CharacterCommand[] characters,
        VehicleCommand[] accepted,
        byte[] committed)
    {
        using var engine = engines.Create();
        var world = new SimWorld(config, collision, vehicles, engine);
        world.Reset(StateSerializer.ClearEvents(before, StateVersion), matchSalt);
        var report = world.Step(characters, accepted);
        return report.Fault.Code == StepFaultCode.None && VehicleRecords(report.State).SequenceEqual(VehicleRecords(committed));
    }

    /// <summary>The vehicle records of a canonical version 2 state: offset P + 2, 112 bytes per vehicle.</summary>
    private static ReadOnlySpan<byte> VehicleRecords(ReadOnlySpan<byte> state)
    {
        var offset = StateSerializer.V1PartLength(state);
        int count = System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(state[offset..]);
        return state.Slice(offset + VehicleCountLength, VehicleLength * count);
    }
}
