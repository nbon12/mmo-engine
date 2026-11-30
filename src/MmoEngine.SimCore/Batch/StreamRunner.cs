using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Hashing;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Batch;

/// <summary>
/// Runs a whole recorded stream and returns every step's record, packed back to back exactly as in a
/// <c>.records</c> file (specs/015-shared-simulation-core/contracts/wasm-api.md#streamrunner,
/// contracts/state-serialization.md#step-record): 015's layout 1 record, <c>u32 step | u32 stateLength |
/// state | u64 hash</c>, for a version 1 stream, and the layout 2 record, which adds <c>u64 v1PartHash</c>, for a
/// version 2 stream (016, specs/016-vehicle-physics-selection/contracts/vehicle-formats.md#step-record-version-2).
/// </summary>
/// <remarks>
/// <para>
/// A version 1 stream opens in the order of contracts/recorded-stream-format.md#opening-a-stream-to-run, so
/// every refusal happens before the first step: decode the stream (1), refuse another rules revision (2), find
/// the collision world it names by checksum (3), compile its configuration (4) and reset a world from its
/// initial state and match salt (5). An engine factory, if one is given, is not used: a version 1 stream has no
/// vehicle and names no engine.
/// </para>
/// <para>
/// A version 2 stream opens in the order of contracts/vehicle-formats.md#opening-a-version-2-stream-to-run: decode
/// (1); the rules revision (2) and the vehicle rules revision (3), each NotComparable when it is not the core's,
/// 0 included; an engine factory is supplied (4, else <see cref="FormatErrorCode.EngineMissing"/>, Refused) and
/// its identity is the stream's (else <see cref="FormatErrorCode.EngineIdentityMismatch"/>, NotComparable); the
/// collision world (5, at offset 84); the configuration (6); the vehicle configuration at the stream's rate (7);
/// and a world with one new engine instance from the factory, reset from the initial state (8). The collision
/// file overloads, the hosts' <c>RunStream</c> and <c>RunWindow</c>, decode the collision file after check 4, in
/// 015's order. The runner owns that engine instance and disposes it exactly once when the run ends, however
/// it ends: the records returned, a refusal after the instance was created (its <c>Load</c> or <c>Begin</c>,
/// the initial state, a window's arguments or start state) or a step fault. A configuration that does not
/// compile creates no instance.
/// </para>
/// <para>
/// Then each entry runs as one <see cref="SimWorld.Step(ReadOnlySpan{CharacterCommand}, ReadOnlySpan{VehicleCommand})"/>
/// with its commands; the characters and vehicles without one get the neutral input. Expected hashes are not
/// checked here; comparing is the caller's job. This is not tick-path code, so errors are exceptions and it may
/// allocate: a <see cref="CoreFormatException"/> for a format refusal, a <see cref="ConfigValidationException"/>
/// for an invalid configuration, and a <see cref="StepFaultException"/> when a step faults.
/// </para>
/// <para>
/// The one-ulp perturbation (015's SC-002 and 016's SC-004): with <c>perturbStep</c> a step number of the stream,
/// the step of that number commits, then <see cref="MathF.BitIncrement"/> is applied to the first vehicle's
/// <c>position.x</c> when the world has a vehicle, else to the first character's, and that step's record is
/// written from the perturbed state, recanonicalised, reserialised and rehashed (both hashes in a layout 2
/// record); later steps continue from it. It is a runtime parameter, never a patched build.
/// </para>
/// </remarks>
public static class StreamRunner
{
    /// <summary>The version 1 header's <c>collisionChecksum</c> offset.</summary>
    private const int CollisionChecksumOffset = 36;

    /// <summary>The version 2 header's <c>collisionChecksum</c> offset.</summary>
    private const int CollisionChecksumOffsetV2 = 84;

    /// <summary>The version 1 header's <c>configLength</c> offset; the initial state starts at 64 + configLength.</summary>
    private const int ConfigLengthOffset = 44;

    /// <summary>The version 2 header's <c>configLength</c> offset.</summary>
    private const int ConfigLengthOffsetV2 = 92;

    /// <summary>The version 2 header's <c>vehicleConfigLength</c> offset; the initial state starts at 116 + both lengths.</summary>
    private const int VehicleConfigLengthOffsetV2 = 96;

    /// <summary>The stream header's <c>rulesRevision</c> offset, in both versions.</summary>
    private const int RulesRevisionOffset = 8;

    /// <summary>The version 2 header's <c>vehicleRulesRevision</c> offset.</summary>
    private const int VehicleRulesRevisionOffset = 12;

    /// <summary>The version 2 header's <c>engine</c> offset, where the engine identity starts.</summary>
    private const int EngineOffset = 22;

    /// <summary>The <c>perturbStep</c> that applies no perturbation.</summary>
    private const int NoPerturbation = -1;

    private const string Format = "stream";

    /// <summary>
    /// Runs <paramref name="stream"/> over the collision world <paramref name="collisionFile"/> decodes to, with
    /// no engine factory: a version 1 stream runs as in 015, and a version 2 stream is refused with
    /// <see cref="FormatErrorCode.EngineMissing"/>. The stream is decoded and its revisions checked first, then
    /// the collision file is decoded, then the stream's checksum is matched against the file's.
    /// </summary>
    /// <exception cref="CoreFormatException">The stream or the collision file is refused, or the file is not the collision data the stream names.</exception>
    /// <exception cref="ConfigValidationException">The stream's configuration is invalid.</exception>
    /// <exception cref="StepFaultException">A step faulted.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="perturbStep"/> is neither −1 nor one of the stream's step numbers.</exception>
    public static byte[] Run(ReadOnlySpan<byte> stream, ReadOnlySpan<byte> collisionFile, int perturbStep = NoPerturbation) =>
        Run(stream, collisionFile, null, perturbStep);

    /// <summary>
    /// Runs <paramref name="stream"/> over the first of <paramref name="collisionWorlds"/> whose
    /// <see cref="CollisionWorld.Checksum"/> is the stream's <c>collisionChecksum</c>, with no engine factory; an
    /// empty list refuses every stream.
    /// </summary>
    /// <exception cref="ArgumentNullException">The list is null.</exception>
    /// <exception cref="CoreFormatException">The stream is refused, or no supplied world is the collision data it names.</exception>
    /// <exception cref="ConfigValidationException">The stream's configuration is invalid.</exception>
    /// <exception cref="StepFaultException">A step faulted.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="perturbStep"/> is neither −1 nor one of the stream's step numbers.</exception>
    public static byte[] Run(ReadOnlySpan<byte> stream, IReadOnlyList<CollisionWorld> collisionWorlds, int perturbStep = NoPerturbation) =>
        Run(stream, collisionWorlds, null, perturbStep);

    /// <summary>
    /// The hosts' <c>RunStream</c> (016): runs <paramref name="stream"/> over the collision world
    /// <paramref name="collisionFile"/> decodes to, a version 2 stream with an engine from
    /// <paramref name="engines"/>. It decodes the stream and runs open checks 2 to 4 before it decodes the
    /// collision file, in 015's order, then check 5 against the decoded file.
    /// </summary>
    /// <exception cref="CoreFormatException">The stream or the collision file is refused, the file is not the collision data the stream names, or a version 2 stream's engine is missing or another.</exception>
    /// <exception cref="ConfigValidationException">The stream's configuration or vehicle configuration is invalid.</exception>
    /// <exception cref="InvalidOperationException">The engine refused <c>Load</c> or <c>Begin</c>.</exception>
    /// <exception cref="StepFaultException">A step faulted.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="perturbStep"/> is neither −1 nor one of the stream's step numbers.</exception>
    public static byte[] Run(ReadOnlySpan<byte> stream, ReadOnlySpan<byte> collisionFile, IVehicleEngineFactory? engines, int perturbStep = NoPerturbation)
    {
        var recorded = Decode(stream, engines);
        var collision = CollisionFile.Decode(collisionFile);
        var (world, engine) = Open(recorded, stream, [collision], engines);
        try
        {
            return RunWhole(world, recorded, perturbStep);
        }
        finally
        {
            engine?.Dispose();
        }
    }

    /// <summary>
    /// Runs <paramref name="stream"/> over the first of <paramref name="collisionWorlds"/> whose checksum is the
    /// stream's, a version 2 stream with an engine from <paramref name="engines"/> (016).
    /// </summary>
    /// <exception cref="ArgumentNullException">The list is null.</exception>
    /// <exception cref="CoreFormatException">The stream is refused, no supplied world is the collision data it names, or a version 2 stream's engine is missing or another.</exception>
    /// <exception cref="ConfigValidationException">The stream's configuration or vehicle configuration is invalid.</exception>
    /// <exception cref="InvalidOperationException">The engine refused <c>Load</c> or <c>Begin</c>.</exception>
    /// <exception cref="StepFaultException">A step faulted.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="perturbStep"/> is neither −1 nor one of the stream's step numbers.</exception>
    public static byte[] Run(ReadOnlySpan<byte> stream, IReadOnlyList<CollisionWorld> collisionWorlds, IVehicleEngineFactory? engines, int perturbStep = NoPerturbation)
    {
        ArgumentNullException.ThrowIfNull(collisionWorlds);
        var recorded = Decode(stream, engines);
        var (world, engine) = Open(recorded, stream, collisionWorlds, engines);
        try
        {
            return RunWhole(world, recorded, perturbStep);
        }
        finally
        {
            engine?.Dispose();
        }
    }

    /// <summary>
    /// The hosts' <c>RunWindow</c> (016, research R23): opens <paramref name="stream"/> as <see cref="Run(ReadOnlySpan{byte}, ReadOnlySpan{byte}, IVehicleEngineFactory?, int)"/>
    /// does, in the same order, then resets the world from <paramref name="startState"/> (a committed record's
    /// state at <paramref name="startStep"/> with its events cleared, or the initial state at S₀) and runs the
    /// <paramref name="count"/> entries after <paramref name="startStep"/>, returning their records. With
    /// <paramref name="perturbStep"/> one of the stream's step numbers, the perturbation applies after that step
    /// commits when the window runs it, and nothing otherwise.
    /// </summary>
    /// <exception cref="CoreFormatException">The stream, the collision file or the start state is refused (the start state as format <c>state</c>), or the stream's engine is missing or another.</exception>
    /// <exception cref="ConfigValidationException">The stream's configuration or vehicle configuration is invalid.</exception>
    /// <exception cref="InvalidOperationException">The engine refused <c>Load</c> or <c>Begin</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="startStep"/> is neither the initial state's step nor a step of the stream before its last,
    /// <paramref name="count"/> is not between 1 and the entries left after <paramref name="startStep"/>, or
    /// <paramref name="perturbStep"/> is neither −1 nor one of the stream's step numbers.
    /// </exception>
    /// <exception cref="ArgumentException">The start state is at another step than <paramref name="startStep"/>.</exception>
    /// <exception cref="StepFaultException">A step faulted.</exception>
    public static byte[] RunWindow(
        ReadOnlySpan<byte> stream,
        ReadOnlySpan<byte> collisionFile,
        IVehicleEngineFactory? engines,
        ReadOnlySpan<byte> startState,
        uint startStep,
        int count,
        int perturbStep = NoPerturbation)
    {
        var recorded = Decode(stream, engines);
        var collision = CollisionFile.Decode(collisionFile);
        var (world, engine) = Open(recorded, stream, [collision], engines);
        try
        {
            return RunFrom(world, recorded, startState, startStep, count, perturbStep);
        }
        finally
        {
            engine?.Dispose();
        }
    }

    /// <summary>
    /// <see cref="RunWindow(ReadOnlySpan{byte}, ReadOnlySpan{byte}, IVehicleEngineFactory?, ReadOnlySpan{byte}, uint, int, int)"/>
    /// over the first of <paramref name="collisionWorlds"/> whose checksum is the stream's.
    /// </summary>
    /// <exception cref="ArgumentNullException">The list is null.</exception>
    /// <exception cref="CoreFormatException">The stream or the start state is refused, no supplied world is the collision data it names, or the stream's engine is missing or another.</exception>
    /// <exception cref="ConfigValidationException">The stream's configuration or vehicle configuration is invalid.</exception>
    /// <exception cref="InvalidOperationException">The engine refused <c>Load</c> or <c>Begin</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="startStep"/>, <paramref name="count"/> or <paramref name="perturbStep"/> is outside the stream.</exception>
    /// <exception cref="ArgumentException">The start state is at another step than <paramref name="startStep"/>.</exception>
    /// <exception cref="StepFaultException">A step faulted.</exception>
    public static byte[] RunWindow(
        ReadOnlySpan<byte> stream,
        IReadOnlyList<CollisionWorld> collisionWorlds,
        IVehicleEngineFactory? engines,
        ReadOnlySpan<byte> startState,
        uint startStep,
        int count,
        int perturbStep = NoPerturbation)
    {
        ArgumentNullException.ThrowIfNull(collisionWorlds);
        var recorded = Decode(stream, engines);
        var (world, engine) = Open(recorded, stream, collisionWorlds, engines);
        try
        {
            return RunFrom(world, recorded, startState, startStep, count, perturbStep);
        }
        finally
        {
            engine?.Dispose();
        }
    }

    // ------------------------------------------------------------------------------- opening

    /// <summary>
    /// Open check 1, the decoder, then the checks that need only the decoded stream: the rules revision (2) and,
    /// for a version 2 stream, the vehicle rules revision (3) and the engine (4).
    /// </summary>
    private static RecordedStream Decode(ReadOnlySpan<byte> stream, IVehicleEngineFactory? engines)
    {
        var recorded = RecordedStream.Decode(stream);
        CheckRulesRevision(recorded);
        if (recorded.Version != RecordedStream.FormatVersionV1)
        {
            CheckVehicleRulesRevision(recorded);
            CheckEngine(recorded, engines);
        }

        return recorded;
    }

    /// <summary>
    /// Open check 2: a stream recorded under another rules revision is refused with
    /// <see cref="FormatErrorCode.RulesRevisionMismatch"/> at offset 8, naming both revisions, so its
    /// expected hashes are never compared against these rules (reported as NotComparable).
    /// </summary>
    private static void CheckRulesRevision(RecordedStream stream)
    {
        if (stream.RulesRevision != SimCoreVersion.RulesRevision)
        {
            throw new CoreFormatException(new FormatError(
                Format,
                FormatErrorCode.RulesRevisionMismatch,
                RulesRevisionOffset,
                "rulesRevision",
                string.Create(CultureInfo.InvariantCulture, $"rules revision {stream.RulesRevision} in the stream; this core implements rules revision {SimCoreVersion.RulesRevision}")));
        }
    }

    /// <summary>
    /// Open check 3 of a version 2 stream: another vehicle rules revision, 0 included, is refused with
    /// <see cref="FormatErrorCode.VehicleRulesRevisionMismatch"/> at offset 12, naming both (NotComparable).
    /// </summary>
    private static void CheckVehicleRulesRevision(RecordedStream stream)
    {
        if (stream.VehicleRulesRevision != SimCoreVersion.VehicleRulesRevision)
        {
            throw new CoreFormatException(new FormatError(
                Format,
                FormatErrorCode.VehicleRulesRevisionMismatch,
                VehicleRulesRevisionOffset,
                "vehicleRulesRevision",
                string.Create(CultureInfo.InvariantCulture, $"vehicle rules revision {stream.VehicleRulesRevision} in the stream; this core implements vehicle rules revision {SimCoreVersion.VehicleRulesRevision}")));
        }
    }

    /// <summary>
    /// Open check 4 of a version 2 stream: no engine factory is <see cref="FormatErrorCode.EngineMissing"/>
    /// (Refused, a missing input like <see cref="FormatErrorCode.CollisionDataMissing"/>), and a factory of
    /// another identity is <see cref="FormatErrorCode.EngineIdentityMismatch"/> (NotComparable), each at offset
    /// 22, field <c>engine</c>, naming the identities as <c>&lt;engine&gt; &lt;release&gt; &lt;fingerprint&gt;</c>.
    /// </summary>
    private static void CheckEngine(RecordedStream stream, IVehicleEngineFactory? engines)
    {
        if (engines is null)
        {
            throw new CoreFormatException(new FormatError(
                Format,
                FormatErrorCode.EngineMissing,
                EngineOffset,
                "engine",
                string.Create(CultureInfo.InvariantCulture, $"engine {Describe(stream.Engine)} in the stream; no engine was supplied")));
        }

        var identity = engines.Identity;
        if (identity != stream.Engine)
        {
            throw new CoreFormatException(new FormatError(
                Format,
                FormatErrorCode.EngineIdentityMismatch,
                EngineOffset,
                "engine",
                string.Create(CultureInfo.InvariantCulture, $"engine {Describe(stream.Engine)} in the stream; this build is {Describe(identity)}")));
        }
    }

    /// <summary>
    /// An identity as the refusals name it: the engine's name (its <see cref="EngineCode"/> member in lower case,
    /// as <c>simcore</c> names engines), the release and the fingerprint as 16 lowercase hex digits.
    /// </summary>
    private static string Describe(EngineIdentity identity) =>
        string.Create(CultureInfo.InvariantCulture, $"{identity.Engine.ToString().ToLowerInvariant()} {identity.Release} {identity.Fingerprint:x16}");

    /// <summary>
    /// The open checks after the decoded stream's own: for a version 1 stream 015's 3 to 5 (the collision world,
    /// the configuration, the world reset from the initial state); for a version 2 stream 5 to 8 (the collision
    /// world, the configuration, the vehicle configuration at the stream's rate, and a world with a new engine
    /// instance reset from the initial state). Returns the world, at the initial state, and the engine instance
    /// it steps (null for a version 1 stream), which the caller owns and disposes once the run ends. The engine
    /// is created only after the vehicle configuration compiles, and a refusal after it is created (the
    /// engine's <c>Load</c> or <c>Begin</c>, or the initial state) disposes it before the exception leaves.
    /// </summary>
    private static (SimWorld World, IVehicleEngine? Engine) Open(RecordedStream stream, ReadOnlySpan<byte> bytes, IReadOnlyList<CollisionWorld> collisionWorlds, IVehicleEngineFactory? engines)
    {
        if (stream.Version == RecordedStream.FormatVersionV1)
        {
            // 3: the collision world the stream names, matched by checksum, never by name.
            var collision = Find(collisionWorlds, stream.CollisionChecksum, CollisionChecksumOffset);

            // 4: the configuration; a guard failure throws ConfigValidationException.
            var config = CompiledConfig.Create(stream.Config);
            var world = new SimWorld(config, collision);

            // 5: the initial state, with the checks that need the configuration and the world.
            var initialStateOffset = RecordedStream.HeaderLength + (long)BinaryPrimitives.ReadUInt32LittleEndian(bytes[ConfigLengthOffset..]);
            world.Reset(stream.InitialState.Span, stream.MatchSalt, StateErrorContext.StreamInitialState(initialStateOffset));
            return (world, null);
        }

        // 5: the collision world; 6: the configuration; 7: the vehicle configuration, whose VR07 and substep
        // length need the rate; then the engine instance this world steps.
        var vehicleCollision = Find(collisionWorlds, stream.CollisionChecksum, CollisionChecksumOffsetV2);
        var vehicleWorldConfig = CompiledConfig.Create(stream.Config);
        var vehicleConfig = CompiledVehicleConfig.Create(stream.VehicleConfig!, vehicleWorldConfig.StepRateHz);
        var engine = engines!.Create();
        try
        {
            var world = new SimWorld(vehicleWorldConfig, vehicleCollision, vehicleConfig, engine);

            // 8: the initial state, with the checks that need the configuration and the world.
            var initialStateOffset = RecordedStream.HeaderLengthV2
                + (long)BinaryPrimitives.ReadUInt32LittleEndian(bytes[ConfigLengthOffsetV2..])
                + BinaryPrimitives.ReadUInt32LittleEndian(bytes[VehicleConfigLengthOffsetV2..]);
            world.Reset(stream.InitialState.Span, stream.MatchSalt, StateErrorContext.StreamInitialState(initialStateOffset));
            return (world, engine);
        }
        catch
        {
            engine.Dispose();
            throw;
        }
    }

    private static CollisionWorld Find(IReadOnlyList<CollisionWorld> collisionWorlds, ulong checksum, int offset)
    {
        for (var i = 0; i < collisionWorlds.Count; i++)
        {
            var candidate = collisionWorlds[i];
            if (candidate is not null && candidate.Checksum == checksum)
            {
                return candidate;
            }
        }

        throw new CoreFormatException(new FormatError(
            Format,
            FormatErrorCode.CollisionDataMissing,
            offset,
            "collisionChecksum",
            string.Create(CultureInfo.InvariantCulture, $"collision data {checksum:x16} was not supplied")));
    }

    // ------------------------------------------------------------------------------- running

    /// <summary>Every entry of the stream from the initial state, with the perturbation at <paramref name="perturbStep"/>.</summary>
    private static byte[] RunWhole(SimWorld world, RecordedStream stream, int perturbStep)
    {
        var perturbIndex = PerturbIndex(stream, perturbStep);
        return RunSteps(world, stream, 0, stream.Steps.Count, perturbIndex);
    }

    /// <summary>
    /// The window: checks <paramref name="startStep"/>, <paramref name="count"/> and <paramref name="perturbStep"/>
    /// against the stream, resets the world from <paramref name="startState"/> (format <c>state</c>, since the
    /// state is the caller's, not the stream's), checks it is at <paramref name="startStep"/>, and runs the
    /// <paramref name="count"/> entries after it.
    /// </summary>
    private static byte[] RunFrom(SimWorld world, RecordedStream stream, ReadOnlySpan<byte> startState, uint startStep, int count, int perturbStep)
    {
        var steps = stream.Steps;
        var initialStep = world.CurrentStep;
        var first = -1;
        if (startStep == initialStep)
        {
            first = 0;
        }
        else
        {
            for (var i = 0; i < steps.Count - 1; i++)
            {
                if (steps[i].Step == startStep)
                {
                    first = i + 1;
                    break;
                }
            }
        }

        if (first < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(startStep),
                startStep,
                string.Create(CultureInfo.InvariantCulture, $"startStep must be the initial state's step {initialStep} or a step of the stream before its last."));
        }

        var left = steps.Count - first;
        if (count < 1 || count > left)
        {
            throw new ArgumentOutOfRangeException(
                nameof(count),
                count,
                string.Create(CultureInfo.InvariantCulture, $"count must be between 1 and the {left} entries after step {startStep}."));
        }

        var perturbIndex = PerturbIndex(stream, perturbStep);
        world.Reset(startState, stream.MatchSalt);
        if (world.CurrentStep != startStep)
        {
            throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"The start state is at step {world.CurrentStep}, not at startStep {startStep}."),
                nameof(startState));
        }

        return RunSteps(world, stream, first, count, perturbIndex);
    }

    /// <summary>
    /// The index of the entry whose step number is <paramref name="perturbStep"/>, or −1 for no perturbation.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="perturbStep"/> is neither −1 nor one of the stream's step numbers.</exception>
    private static int PerturbIndex(RecordedStream stream, int perturbStep)
    {
        if (perturbStep == NoPerturbation)
        {
            return -1;
        }

        if (perturbStep >= 0)
        {
            var steps = stream.Steps;
            for (var i = 0; i < steps.Count; i++)
            {
                if (steps[i].Step == (uint)perturbStep)
                {
                    return i;
                }
            }
        }

        throw new ArgumentOutOfRangeException(nameof(perturbStep), perturbStep, "perturbStep must be -1 or one of the stream's step numbers.");
    }

    /// <summary>
    /// One <see cref="SimWorld.Step(ReadOnlySpan{CharacterCommand}, ReadOnlySpan{VehicleCommand})"/> per entry from
    /// <paramref name="first"/>, <paramref name="count"/> entries, each record appended through
    /// <see cref="StepRecord"/> in the stream's layout; at entry <paramref name="perturbIndex"/> the record is the
    /// perturbed state's.
    /// </summary>
    private static byte[] RunSteps(SimWorld world, RecordedStream stream, int first, int count, int perturbIndex)
    {
        var steps = stream.Steps;
        var layoutTwo = stream.Version != RecordedStream.FormatVersionV1;
        var widest = 0;
        var widestVehicles = 0;
        for (var i = first; i < first + count; i++)
        {
            widest = System.Math.Max(widest, steps[i].Commands.Length);
            widestVehicles = System.Math.Max(widestVehicles, steps[i].VehicleCommands.Length);
        }

        var commands = new CharacterCommand[widest];
        var vehicleCommands = new VehicleCommand[widestVehicles];
        var records = new ArrayBufferWriter<byte>();
        for (var i = first; i < first + count; i++)
        {
            var entry = steps[i].Commands;
            for (var c = 0; c < entry.Length; c++)
            {
                commands[c] = new CharacterCommand(entry[c].CharacterIndex, entry[c].Command);
            }

            var vehicleEntry = steps[i].VehicleCommands;
            for (var v = 0; v < vehicleEntry.Length; v++)
            {
                vehicleCommands[v] = new VehicleCommand(vehicleEntry[v].VehicleIndex, vehicleEntry[v].Command);
            }

            var report = world.Step(commands.AsSpan(0, entry.Length), vehicleCommands.AsSpan(0, vehicleEntry.Length));
            if (report.Fault.Code != StepFaultCode.None)
            {
                throw new StepFaultException(unchecked(report.Step + 1u), report.Fault);
            }

            if (i == perturbIndex)
            {
                // The step committed; its record is written from the perturbed state instead. A refusal here
                // reports the committed step itself, the one whose perturbed state did not commit.
                report = world.CommittedVehicles.Length > 0 ? world.PerturbFirstVehiclePositionX() : world.PerturbFirstCharacterPositionX();
                if (report.Fault.Code != StepFaultCode.None)
                {
                    throw new StepFaultException(report.Step, report.Fault);
                }
            }

            var state = report.State;
            if (layoutTwo)
            {
                var v1PartHash = StateHash.Compute(state[..StateSerializer.V1PartLength(state)]);
                var destination = records.GetSpan(StepRecord.OverheadLengthV2 + state.Length);
                StepRecord.Write(report.Step, state, report.Hash, v1PartHash, destination, out var written);
                records.Advance(written);
            }
            else
            {
                var destination = records.GetSpan(StepRecord.OverheadLength + state.Length);
                StepRecord.Write(report.Step, state, report.Hash, destination, out var written);
                records.Advance(written);
            }
        }

        return records.WrittenSpan.ToArray();
    }
}
