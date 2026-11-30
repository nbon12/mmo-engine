using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Server.Checks;
using MmoEngine.SimCore.Vehicles.Tests.Support;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Vehicles.Tests.Checks;

/// <summary>
/// US1 scenario 11's check (FR-008; specs/016-vehicle-physics-selection/spec.md; tasks.md T059, T072): "Given a
/// vehicle command with an out-of-range value (unknown button bits, a pitch out of range, a weapon slot outside the
/// configured slots, or a sequence number that does not increase), When it is offered to the step, Then the check
/// passes only if the command is rejected with 015's reason code and the vehicle is stepped with the neutral input,
/// as a character is." Its denial is the fault table's <c>rejected-command-applied</c> (data-model.md, Fixture
/// engine and fault table): the check fails with <c>RejectionNotNeutral</c>, naming the stream and the step.
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contracts, settled here (tasks.md T059, T072), in
/// <c>MmoEngine.SimCore.Vehicles.Server.Checks</c>:
/// <c>RejectionCheck.Evaluate(string stream, ReadOnlySpan&lt;byte&gt; streamBytes, IReadOnlyList&lt;CollisionWorld&gt; worlds, IVehicleEngineFactory engines)</c>,
/// the shape of <c>RepeatRunCheck.Evaluate</c> (see <see cref="RepeatRunCheckTests"/>). It runs the stream on a
/// fresh engine instance and, at every step whose vehicle command 015's rules reject, compares the vehicle's
/// committed state with that of a second world, on another fresh instance, loaded with the committed state of the
/// step before (events cleared by <c>StateSerializer.ClearEvents</c>, the initial state for the first step) and
/// stepped once with the step's character commands and no command for the vehicle, the neutral input (no button,
/// <c>lastSequence</c> unchanged; data-model.md, Vehicle commands and World step order V1). Every instance it
/// creates is disposed once (contracts/engine-adapter.md#interface, Ownership). It returns a <c>CheckResult</c>
/// with <c>Scenario</c> <c>"US1.11"</c>; on a failure, a <c>CheckFailure</c> whose <c>Reason</c> is
/// <c>"RejectionNotNeutral"</c> (FR-037) and which carries that reason's details (contracts/selection-report.md,
/// <c>{stream, step}</c>): <c>Stream</c>, the stream's name, and <c>Step</c>, the first step, in order, whose
/// vehicle state is not the neutral input's.
/// </para>
/// <para>
/// The stream is the fixture's committed <c>simcore/vehicles/streams/fixture/rejected-commands.mmrs</c> (tasks.md
/// T074; data-model.md, Vehicle scenarios: one vehicle at 30 Hz, each of 015's four rejections between valid
/// commands), opened read-only through <see cref="VehicleRuns"/>, over the committed vehicle world. The tests find
/// the rejected commands as the core does: each vehicle's commands validated in order by
/// <see cref="InputValidator.Validate"/> against its last applied sequence (the initial state's
/// <c>lastSequence</c>, then each accepted command's) and the stream's <c>input.weaponSlots</c>, so they do not
/// depend on the catalog's step numbers. The vehicle state compared is the vehicle records' bytes of the canonical
/// state (contracts/vehicle-formats.md, Layout: offset P + 2, 112 bytes per vehicle), every field and
/// <c>lastSequence</c> included. The fault row runs the committed stream with its header's
/// <c>engineFingerprint</c> set to the faulted engine's, as <see cref="RepeatRunCheckTests"/> explains: the
/// stream's commands do not depend on the engine, and this check reads only a stream's commands and initial state.
/// </para>
/// </remarks>
public sealed class RejectionCheckTests
{
    private const string Engine = "fixture";
    private const string RejectedCommands = "rejected-commands";
    private const string Scenario = "US1.11";
    private const string RejectionNotNeutral = "RejectionNotNeutral";
    private const string RejectedCommandAppliedFault = "rejected-command-applied";

    /// <summary>The rate <c>rejected-commands</c> is recorded at (data-model.md, Vehicle scenarios).</summary>
    private const int StreamHz = 30;

    /// <summary>A loaded or committed state's version: canonical state version 2.</summary>
    private const int StateVersion = 2;

    /// <summary>The <c>u16 vehicleCount</c> before the vehicle records.</summary>
    private const int VehicleCountLength = 2;

    /// <summary>The committed vehicle world's bytes, read once.</summary>
    private static readonly Lazy<byte[]> WorldFile = new(VehicleRuns.ReadVehicleWorld);

    /// <summary>The committed vehicle world, decoded once: the collision worlds the check is given.</summary>
    private static readonly Lazy<IReadOnlyList<CollisionWorld>> Worlds = new(() => [CollisionFile.Decode(WorldFile.Value)]);

    /// <summary>One row per invalid command of US1 scenario 11, in the scenario's order.</summary>
    public static TheoryData<string> Rejections =>
    [
        "unknown button bits",
        "pitch out of range",
        "weapon slot outside input.weaponSlots",
        "sequence that does not increase",
    ];

    /// <summary>
    /// US1 scenario 11 on the fixture, per invalid command: Given the committed <c>rejected-commands</c> stream and
    /// the fixture engine with no fault, When every step whose vehicle command 015's rules reject with the row's
    /// code is stepped, Then that step's <c>events.vehicleInputRejections</c> holds exactly the vehicle's ID and the
    /// code (015's <c>InputRejection</c>, 1 to 4), the vehicle's <c>lastSequence</c> is the one it had before the
    /// step, and its committed state equals that of a world loaded with the state before the step and stepped with
    /// the neutral input; and <c>RejectionCheck.Evaluate</c> passes.
    /// </summary>
    [Theory]
    [MemberData(nameof(Rejections))]
    public void EachInvalidCommandIsRejectedWithItsReasonAndStepsTheNeutralInput(string row)
    {
        var kind = Kind(row);
        var factory = EngineCatalog.Create(Engine, RepoPaths.Root);
        var bytes = VehicleRuns.ReadCommittedStream(Engine, RejectedCommands);
        var stream = RecordedStream.Decode(bytes);
        Assert.Equal(StreamHz, stream.StepHz);
        var run = VehicleRuns.Run(bytes, WorldFile.Value, factory);
        Assert.Single(run.Initial.Vehicles);

        var rejected = Validate(stream, run.Initial).Where(v => v.Rejection == kind).ToList();
        Assert.True(rejected.Count > 0, $"{RejectedCommands} holds no vehicle command that 015's rules reject with {kind} ({row})");
        foreach (var command in rejected)
        {
            var index = command.StepIndex;
            var step = run.Steps[index];
            var label = $"{RejectedCommands} step {step.Step}, {row}";
            Assert.Equal(stream.Steps[index].Step, step.Step);
            var before = index == 0 ? run.Initial : run.Steps[index - 1].Decoded;
            var vehicle = before.Vehicles[command.VehicleIndex];

            Assert.Equal(new[] { new VehicleRejectionRecord(vehicle.Id, (byte)kind) }, step.Decoded.Rejections);
            Assert.True(
                step.Decoded.Vehicles[command.VehicleIndex].LastSequence == vehicle.LastSequence,
                $"{label}: lastSequence is {step.Decoded.Vehicles[command.VehicleIndex].LastSequence}, not the {vehicle.LastSequence} it had before the step");

            var neutral = NeutralStep(stream, StateBefore(stream, run, index), stream.Steps[index], factory);
            AssertSameVehicles(neutral, step.State, label);
        }

        var result = RejectionCheck.Evaluate(RejectedCommands, bytes, Worlds.Value, factory);
        Assert.Equal(Scenario, result.Scenario);
        Assert.True(result.Verdict == CheckVerdict.Pass, $"{row}: the verdict is {result.Verdict} ({result.Failure}), not Pass");
        Assert.Null(result.Failure);
    }

    /// <summary>
    /// US1 scenario 11's denial: Given the committed <c>rejected-commands</c> stream and the fixture engine with
    /// <c>rejected-command-applied</c>, whose vehicle at a rejected command's step does not end where the neutral
    /// input leaves it, When <c>RejectionCheck.Evaluate</c> runs, Then the verdict is <c>Fail</c> with
    /// <c>RejectionNotNeutral</c> naming the stream and the first rejected command's step whose vehicle state is not
    /// the neutral input's, the step the test finds by stepping the neutral input itself.
    /// </summary>
    [Fact]
    public void RejectedCommandApplied()
    {
        var factory = EngineCatalog.Create(Engine, RepoPaths.Root, RejectedCommandAppliedFault);
        var committed = VehicleRuns.ReadCommittedStream(Engine, RejectedCommands);
        Assert.True(
            VehicleStreamBytes.EngineFingerprint(committed) != factory.Identity.Fingerprint,
            $"the model fault {RejectedCommandAppliedFault} should enter the fixture's identity (contracts/vehicles-cli.md, Faults)");
        var bytes = VehicleStreamBytes.WithEngineFingerprint(committed, factory.Identity.Fingerprint);
        var stream = RecordedStream.Decode(bytes);
        var run = VehicleRuns.Run(bytes, WorldFile.Value, factory);

        uint? expected = null;
        foreach (var command in Validate(stream, run.Initial).Where(v => v.Rejection != InputRejection.None))
        {
            var index = command.StepIndex;
            var neutral = NeutralStep(stream, StateBefore(stream, run, index), stream.Steps[index], factory);
            if (!VehicleRecords(neutral).AsSpan().SequenceEqual(VehicleRecords(run.Steps[index].State)))
            {
                expected = run.Steps[index].Step;
                break;
            }
        }

        Assert.True(expected is not null, $"with {RejectedCommandAppliedFault}, every rejected command's step of {RejectedCommands} still ends where the neutral input leaves the vehicle");
        var result = RejectionCheck.Evaluate(RejectedCommands, bytes, Worlds.Value, factory);

        Assert.Equal(Scenario, result.Scenario);
        Assert.True(result.Verdict == CheckVerdict.Fail, $"the verdict is {result.Verdict}, not Fail");
        var failure = Assert.IsType<CheckFailure>(result.Failure);
        Assert.Equal(RejectionNotNeutral, failure.Reason);
        Assert.Equal(RejectedCommands, failure.Stream);
        Assert.Equal(expected, failure.Step);
    }

    // ---------------------------------------------------------------- helpers

    private static InputRejection Kind(string row) => row switch
    {
        "unknown button bits" => InputRejection.UnknownButtons,
        "pitch out of range" => InputRejection.PitchOutOfRange,
        "weapon slot outside input.weaponSlots" => InputRejection.UnknownWeaponSlot,
        "sequence that does not increase" => InputRejection.SequenceNotIncreasing,
        _ => throw new ArgumentOutOfRangeException(nameof(row), row, "Not a row of Rejections."),
    };

    /// <summary>
    /// Every vehicle command of <paramref name="stream"/> with 015's verdict, in step order: each vehicle's commands
    /// validated in order against its last applied sequence (from <paramref name="initial"/>, then each accepted
    /// command's) and the stream's <c>input.weaponSlots</c>, at most one command per vehicle and step.
    /// </summary>
    private static IReadOnlyList<ValidatedCommand> Validate(RecordedStream stream, VehicleStateRecord initial)
    {
        var weaponSlots = Assert.IsType<InputConfig>(stream.Config.Input).WeaponSlots;
        var last = initial.Vehicles.Select(v => v.LastSequence).ToArray();
        var verdicts = new List<ValidatedCommand>();
        for (var i = 0; i < stream.Steps.Count; i++)
        {
            var commands = stream.Steps[i].VehicleCommands;
            foreach (var command in commands)
            {
                Assert.True(command.VehicleIndex < last.Length, $"step {stream.Steps[i].Step}: a command to vehicle index {command.VehicleIndex}, beyond the stream's {last.Length} vehicles");
                Assert.True(
                    commands.Count(c => c.VehicleIndex == command.VehicleIndex) == 1,
                    $"step {stream.Steps[i].Step}: more than one command to vehicle index {command.VehicleIndex}");
                var rejection = InputValidator.Validate(command.Command, last[command.VehicleIndex], weaponSlots);
                verdicts.Add(new ValidatedCommand(i, command.VehicleIndex, rejection));
                if (rejection == InputRejection.None)
                {
                    last[command.VehicleIndex] = command.Command.Sequence;
                }
            }
        }

        return verdicts;
    }

    /// <summary>The committed state the step at <paramref name="index"/> starts from: the initial state for the first.</summary>
    private static byte[] StateBefore(RecordedStream stream, VehicleRun run, int index) =>
        index == 0 ? stream.InitialState.ToArray() : run.Steps[index - 1].State;

    /// <summary>
    /// The state of a world on a fresh instance of <paramref name="factory"/>, loaded with <paramref name="before"/>
    /// (events cleared) and stepped once with <paramref name="step"/>'s character commands and no vehicle command:
    /// the neutral input.
    /// </summary>
    private static byte[] NeutralStep(RecordedStream stream, byte[] before, RecordedStep step, IVehicleEngineFactory factory)
    {
        var config = CompiledConfig.Create(stream.Config);
        var vehicles = CompiledVehicleConfig.Create(Assert.IsType<VehicleConfig>(stream.VehicleConfig), stream.StepHz);
        CharacterCommand[] characters = [.. step.Commands.Select(c => new CharacterCommand(c.CharacterIndex, c.Command))];
        using var engine = factory.Create();
        var world = new SimWorld(config, Worlds.Value[0], vehicles, engine);
        world.Reset(StateSerializer.ClearEvents(before, StateVersion), stream.MatchSalt);
        var report = world.Step(characters, ReadOnlySpan<VehicleCommand>.Empty);
        Assert.True(report.Fault.Code == StepFaultCode.None, $"the neutral input's step {step.Step} faulted: {report.Fault.Code} at {report.Fault.Path}");
        Assert.Equal(step.Step, report.Step);
        return report.State.ToArray();
    }

    /// <summary>The vehicle records of a canonical version 2 state: offset P + 2, 112 bytes per vehicle.</summary>
    private static byte[] VehicleRecords(byte[] state)
    {
        var decoded = VehicleStates.Decode(state);
        return state.AsSpan(decoded.V1PartLength + VehicleCountLength, VehicleStates.VehicleLength * decoded.Vehicles.Count).ToArray();
    }

    /// <summary>Fails, naming the vehicle and the byte of its record, unless both states' vehicle records are the same bytes.</summary>
    private static void AssertSameVehicles(byte[] expected, byte[] actual, string label)
    {
        var want = VehicleRecords(expected);
        var got = VehicleRecords(actual);
        Assert.True(want.Length == got.Length, $"{label}: the neutral input's world has {want.Length / VehicleStates.VehicleLength} vehicles; the stream's has {got.Length / VehicleStates.VehicleLength}");
        var at = want.AsSpan().CommonPrefixLength(got);
        Assert.True(
            at == want.Length,
            $"{label}: the vehicle state is not the neutral input's; vehicle {at / VehicleStates.VehicleLength} first differs at byte {at % VehicleStates.VehicleLength} of its record");
    }

    /// <summary>One vehicle command: its step's index in the stream, the vehicle index, and 015's verdict on it.</summary>
    private sealed record ValidatedCommand(int StepIndex, int VehicleIndex, InputRejection Rejection);
}
