using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using System.Text.Unicode;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Hashing;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Batch;

/// <summary>
/// The batched stepper the browser build calls (FR-025,
/// specs/015-shared-simulation-core/contracts/wasm-api.md#batchstepper): it owns one
/// <see cref="SimWorld"/>, a command buffer of <see cref="CommandCapacity"/> 17-byte input commands and a
/// report buffer, and <see cref="StepQueued"/> steps the world once per queued command, in order, writing
/// each committed step's record to the report. Only bytes cross the JavaScript boundary, so every call
/// returns a code and leaves its detail in the report buffer (#report-buffer-layouts, #return-codes).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="LoadConfig"/> is the browser configuration guard (FR-029,
/// contracts/config-rules.md#browser-guard): decode the binary block, run <see cref="ConfigGuard.Check"/>,
/// compile. Every load call discards the world, and a failed one also unloads what it was loading, so
/// <see cref="StepQueued"/> returns <see cref="StepError.NotReady"/> until the next <see cref="Reset"/>
/// returns <see cref="LoadResult.Ok"/>. This fails closed.
/// </para>
/// <para>
/// After construction and the load calls, <see cref="StepQueued"/> allocates nothing and throws nothing on
/// its committed path (FR-032): it decodes commands, steps the world and copies records into buffers it
/// already holds. Only an early stop formats text. Queued commands give the same records, byte for byte, as
/// the same commands stepped one call at a time (US2 scenario 6), because both are this one loop over
/// <see cref="SimWorld.Step"/>.
/// </para>
/// <para>
/// With vehicles (016, specs/016-vehicle-physics-selection/contracts/engine-adapter.md#browser-hosts): a stepper
/// built with an engine factory and given a vehicle configuration with <see cref="LoadVehicleConfig"/> (after
/// <see cref="LoadConfig"/>, whose step rate the guard checks the block at) builds a world with vehicles, so
/// <see cref="Reset"/> reads a version 2 state and <see cref="StepQueued"/> applies each queued command to the
/// first vehicle (the lowest ID), the neutral input to every other vehicle and character, and writes version 2
/// records (<c>u32 step | u32 stateLength | state | u64 hash | u64 v1PartHash</c>). With no vehicle configuration
/// it behaves exactly as in 015, and never calls the factory. <see cref="LoadConfig"/> discards a loaded vehicle
/// configuration, since that was checked at the previous configuration's rate.
/// </para>
/// <para>
/// The stepper owns the engine of each world it builds (contracts/engine-adapter.md#interface, Ownership): it
/// creates one with the factory when it builds a world with vehicles, disposes the previous one when it builds a
/// new world (and the new one when that world's constructor refuses it), and disposes the last in
/// <see cref="Dispose"/>. An engine that refuses <c>Load</c> or <c>Begin</c> makes <see cref="Reset"/> throw
/// <see cref="InvalidOperationException"/>, as <see cref="SimWorld"/> does, and leaves no world to step.
/// </para>
/// </remarks>
public sealed class BatchStepper : IDisposable
{
    /// <summary>The largest command capacity.</summary>
    public const int MaxCommandCapacity = 256;

    /// <summary>The report buffer a new stepper allocates, and the least <see cref="LoadConfig"/> sizes it to: 64 KiB.</summary>
    private const int MinimumReportLength = 65536;

    /// <summary>The <c>StepQueued</c> report header: <c>u32</c> record count and <c>u32</c> records length.</summary>
    private const int ReportHeaderLength = 8;

    /// <summary>A load call's report: the <c>u32</c> text length before the text.</summary>
    private const int TextLengthLength = 4;

    /// <summary>A stop entry's <c>i32</c> code, <c>u32</c> step and <c>u32</c> text length.</summary>
    private const int StopEntryHeadLength = 12;

    /// <summary>The longest stop-entry text, in bytes.</summary>
    private const int MaxStopTextLength = 1024;

    /// <summary>The command index <see cref="Run"/> is given when no field is injected.</summary>
    private const int NoInjection = -1;

    private readonly byte[] _commands;
    private readonly CharacterCommand[] _command;
    private readonly VehicleCommand[] _vehicleCommand;
    private readonly IVehicleEngineFactory? _engines;
    private byte[] _report;
    private CollisionWorld? _collision;
    private CompiledConfig? _config;
    private CompiledVehicleConfig? _vehicleConfig;

    // The engine of the last world built with vehicles, which the stepper owns: disposed when the next world is
    // built, and by Dispose. Null when the last world built has no vehicles, or none was built.
    private IVehicleEngine? _engine;
    private bool _disposed;

    // The world built for the current collision world and configuration, kept across Resets so a Reset
    // after the first allocates none of its buffers; every load call drops it. _world is the same object
    // while a Reset's state is loaded, and null otherwise.
    private SimWorld? _built;
    private SimWorld? _world;

    /// <summary>
    /// A stepper with room for <paramref name="commandCapacity"/> queued commands. It allocates the
    /// <c>commandCapacity × 17</c>-byte command buffer, which is never reallocated, a 65,536-byte report
    /// buffer, and the one-element commands it hands the world. Nothing is loaded. With
    /// <paramref name="engines"/> (016), <see cref="LoadVehicleConfig"/> can load a vehicle configuration and the
    /// stepper creates one engine per world it builds with vehicles; without, it is 015's stepper.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="commandCapacity"/> is outside [1, 256].</exception>
    public BatchStepper(int commandCapacity, IVehicleEngineFactory? engines = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(commandCapacity, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(commandCapacity, MaxCommandCapacity);
        CommandCapacity = commandCapacity;
        _engines = engines;
        _commands = new byte[commandCapacity * InputCodec.EncodedSize];
        _report = new byte[MinimumReportLength];
        _command = new CharacterCommand[1];
        _vehicleCommand = new VehicleCommand[1];
    }

    /// <summary>The most commands one <see cref="StepQueued"/> call steps.</summary>
    public int CommandCapacity { get; }

    /// <summary>The command buffer: <see cref="CommandCapacity"/> × 17 bytes, command <c>i</c> at <c>i × 17</c>.</summary>
    public ArraySegment<byte> CommandSegment => new(_commands);

    /// <summary>
    /// The report buffer, valid until the next call on the stepper. <see cref="LoadConfig"/> may replace it
    /// with a larger one, so a caller reads it again after each load call.
    /// </summary>
    public ArraySegment<byte> ReportSegment => new(_report);

    /// <summary>
    /// Decodes an <c>MMCD</c> file (<see cref="CollisionFile.Decode"/>) and keeps its collision world. Returns
    /// <see cref="LoadResult.Ok"/>, or <see cref="LoadResult.FormatRefused"/> with the format error's
    /// message, and then no collision world is loaded. Either way the world is discarded.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The stepper was disposed.</exception>
    public LoadResult LoadCollision(ReadOnlySpan<byte> collisionFile)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _world = null;
        _built = null;
        _collision = null;
        CollisionWorld collision;
        try
        {
            collision = CollisionFile.Decode(collisionFile);
        }
        catch (CoreFormatException refusal)
        {
            return Reported(LoadResult.FormatRefused, refusal.Message);
        }

        _collision = collision;
        return Accepted();
    }

    /// <summary>
    /// The browser guard (contracts/config-rules.md#browser-guard): decodes the standalone config block
    /// (<see cref="ConfigBlock.Decode(ReadOnlySpan{byte})"/>), runs <see cref="ConfigGuard.Check"/> and
    /// compiles it. Returns <see cref="LoadResult.FormatRefused"/> with the decode error's message,
    /// <see cref="LoadResult.ConfigInvalid"/> with every guard error as a <c>path: message</c> line in
    /// rule-table order joined by <c>\n</c>, or <see cref="LoadResult.Ok"/>; after a refusal no
    /// configuration is loaded. On <see cref="LoadResult.Ok"/> the report buffer grows to
    /// <c>max(65,536, 8 + CommandCapacity × MaxStepRecordLength + 12 + 1,024)</c> when that is larger than
    /// it is. Either way the world is discarded, and so is a loaded vehicle configuration (016), which was
    /// checked at the previous configuration's step rate: <see cref="LoadVehicleConfig"/> follows this call.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The stepper was disposed.</exception>
    public LoadResult LoadConfig(ReadOnlySpan<byte> configBlock)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _world = null;
        _built = null;
        _config = null;
        _vehicleConfig = null;
        SimConfig decoded;
        try
        {
            decoded = ConfigBlock.Decode(configBlock);
        }
        catch (CoreFormatException refusal)
        {
            return Reported(LoadResult.FormatRefused, refusal.Message);
        }

        var errors = ConfigGuard.Check(decoded);
        if (errors.Count != 0)
        {
            return Reported(LoadResult.ConfigInvalid, Lines(errors));
        }

        var config = CompiledConfig.Create(decoded);
        GrowReport(config.MaxStepRecordLength);
        _config = config;
        return Accepted();
    }

    /// <summary>
    /// The browser guard for vehicles (016, specs/016-vehicle-physics-selection/contracts/vehicle-config.md#where-the-guard-runs):
    /// decodes the standalone vehicle config block (<see cref="VehicleConfigBlock.Decode(ReadOnlySpan{byte})"/>),
    /// runs <see cref="VehicleConfigGuard.Check"/> at the loaded configuration's step rate and compiles it, so the
    /// next <see cref="Reset"/> builds a world with vehicles and reads a version 2 state. Returns
    /// <see cref="LoadResult.NotReady"/> with text length 0 when the stepper has no engine factory or no
    /// configuration is loaded (the guard needs its rate), <see cref="LoadResult.FormatRefused"/> with the decode
    /// error's message, <see cref="LoadResult.ConfigInvalid"/> with every guard error as a <c>path: message</c>
    /// line in rule-table then relation order joined by <c>\n</c>, as <see cref="LoadConfig"/> reports its own, or
    /// <see cref="LoadResult.Ok"/>; after anything but <see cref="LoadResult.Ok"/> no vehicle configuration is
    /// loaded. On <see cref="LoadResult.Ok"/> the report buffer grows to
    /// <c>max(65,536, 8 + CommandCapacity × MaxStepRecordLengthV2(maxVehicles) + 12 + 1,024)</c> when that is
    /// larger than it is. Either way the world is discarded.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The stepper was disposed.</exception>
    public LoadResult LoadVehicleConfig(ReadOnlySpan<byte> vehicleConfigBlock)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _world = null;
        _built = null;
        _vehicleConfig = null;
        var config = _config;
        if (_engines is null || config is null)
        {
            return Reported(LoadResult.NotReady, string.Empty);
        }

        VehicleConfig decoded;
        try
        {
            decoded = VehicleConfigBlock.Decode(vehicleConfigBlock);
        }
        catch (CoreFormatException refusal)
        {
            return Reported(LoadResult.FormatRefused, refusal.Message);
        }

        var errors = VehicleConfigGuard.Check(decoded, config.StepRateHz);
        if (errors.Count != 0)
        {
            return Reported(LoadResult.ConfigInvalid, Lines(errors));
        }

        var vehicleConfig = CompiledVehicleConfig.Create(decoded, config.StepRateHz);
        GrowReport(config.MaxStepRecordLengthV2(vehicleConfig.MaxVehicles));
        _vehicleConfig = vehicleConfig;
        return Accepted();
    }

    /// <summary>
    /// Creates the world at <paramref name="initialState"/>, a canonical state with no events, with
    /// <paramref name="matchSalt"/>: <see cref="SimWorld.Reset(ReadOnlySpan{byte}, ulong)"/> on the
    /// <see cref="SimWorld"/> over the loaded collision world and configuration. That world is constructed
    /// by the first Reset after the load calls and reused by later ones, because a Reset loads the whole
    /// state and a new world would allocate every buffer again. Returns <see cref="LoadResult.NotReady"/>
    /// with text length 0 unless both are loaded, <see cref="LoadResult.FormatRefused"/> with the reset's
    /// message when the state is malformed or does not fit the configuration, or
    /// <see cref="LoadResult.Ok"/>. Only <see cref="LoadResult.Ok"/> leaves a world to step. With a vehicle
    /// configuration loaded (016) the world has vehicles, steps an engine the stepper creates with its factory
    /// (disposing the previous world's), and reads a version 2 state.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The stepper was disposed.</exception>
    /// <exception cref="InvalidOperationException">The engine refused <c>Load</c> or <c>Begin</c>; no world is left to step.</exception>
    public LoadResult Reset(ReadOnlySpan<byte> initialState, ulong matchSalt)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _world = null;
        if (_collision is null || _config is null)
        {
            return Reported(LoadResult.NotReady, string.Empty);
        }

        var world = _built ??= Build(_config, _collision);
        try
        {
            world.Reset(initialState, matchSalt);
        }
        catch (CoreFormatException refusal)
        {
            return Reported(LoadResult.FormatRefused, refusal.Message);
        }

        _world = world;
        return Accepted();
    }

    /// <summary>
    /// Disposes the engine of the last world built (contracts/engine-adapter.md#interface, Ownership) and unloads
    /// everything, so <see cref="StepQueued"/> returns <see cref="StepError.NotReady"/> and the load calls throw
    /// <see cref="ObjectDisposedException"/>. A second call does nothing.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _world = null;
        _built = null;
        _collision = null;
        _config = null;
        _vehicleConfig = null;
        ReleaseEngine();
    }

    /// <summary>
    /// The world for the loaded collision world and configuration: 015's, or with a vehicle configuration loaded
    /// a world with vehicles over a new engine from the factory. The previous world's engine is disposed first,
    /// and the new one if the world's constructor refuses it (its <c>Load</c>), before the exception leaves.
    /// </summary>
    private SimWorld Build(CompiledConfig config, CollisionWorld collision)
    {
        ReleaseEngine();
        var vehicleConfig = _vehicleConfig;
        if (vehicleConfig is null || _engines is null)
        {
            return new SimWorld(config, collision);
        }

        var engine = _engines.Create();
        try
        {
            var world = new SimWorld(config, collision, vehicleConfig, engine);
            _engine = engine;
            return world;
        }
        catch
        {
            engine.Dispose();
            throw;
        }
    }

    /// <summary>Disposes the engine the stepper owns, if any.</summary>
    private void ReleaseEngine()
    {
        var engine = _engine;
        _engine = null;
        engine?.Dispose();
    }

    /// <summary>
    /// Steps the world once for each of the first <paramref name="count"/> queued commands, in order
    /// (contracts/wasm-api.md#batchstepper). A count outside [0, <see cref="CommandCapacity"/>] returns
    /// <see cref="StepError.CountOutOfRange"/>, checked first; no world returns
    /// <see cref="StepError.NotReady"/>; both write a zero header and run no step. Otherwise each command is
    /// decoded (<see cref="InputCodec.TryDecode"/>) and applied to the state's first character, every other
    /// character getting the neutral input, and each committed step's record is written after the 8-byte
    /// header. A world with vehicles (016) applies each command to the first vehicle (the lowest ID) instead,
    /// every other vehicle and every character getting the neutral input, and writes version 2 records. A command that does not decode stops the batch with <see cref="StepError.CommandRefused"/>, and
    /// a step fault with <see cref="StepError.StepFault"/>; the stop entry follows the records. Returns the
    /// number of steps that committed.
    /// </summary>
    public int StepQueued(int count) => Run(count, NoInjection, 0, 0, 0);

    /// <summary>
    /// <see cref="StepQueued"/> with <paramref name="bits"/> written into one field of the next state when
    /// command <paramref name="commandIndex"/> steps, through <see cref="SimWorld.StepWithInjectedBits"/>:
    /// the tests' way to reach the stop path with a fault no command produces. It shares the same loop, and
    /// injects only into a world without vehicles: a world with vehicles steps its queued commands unchanged.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The field is not a character, weapon or projectile field of a present element.</exception>
    internal int StepQueuedWithInjectedBits(int count, int commandIndex, int fieldOrdinal, int elementIndex, uint bits) =>
        Run(count, commandIndex, fieldOrdinal, elementIndex, bits);

    /// <summary>The <see cref="StepQueued"/> loop; <paramref name="injectAt"/> is the command whose step gets the injected bits, or −1.</summary>
    private int Run(int count, int injectAt, int fieldOrdinal, int elementIndex, uint bits)
    {
        var report = _report.AsSpan();
        if (count < 0 || count > CommandCapacity)
        {
            report[..ReportHeaderLength].Clear();
            return (int)StepError.CountOutOfRange;
        }

        var world = _world;
        if (world is null)
        {
            report[..ReportHeaderLength].Clear();
            return (int)StepError.NotReady;
        }

        // The report buffer holds CommandCapacity records of the configured maximum length after the header,
        // and the world's state never exceeds that maximum, so every committed record fits. A world with vehicles
        // (state version 2) drives its first vehicle and writes layout 2 records.
        var layoutTwo = world.StateVersion == 2;
        var offset = ReportHeaderLength;
        for (var i = 0; i < count; i++)
        {
            var source = new ReadOnlySpan<byte>(_commands, i * InputCodec.EncodedSize, InputCodec.EncodedSize);
            if (!InputCodec.TryDecode(source, out var command, out var error))
            {
                return Stopped(i, offset, StepError.CommandRefused, unchecked(world.CurrentStep + 1u), error.ToString());
            }

            StepReport stepped;
            if (layoutTwo)
            {
                _vehicleCommand[0] = new VehicleCommand(0, command);
                stepped = world.Step([], _vehicleCommand);
            }
            else
            {
                _command[0] = new CharacterCommand(0, command);
                stepped = i == injectAt
                    ? world.StepWithInjectedBits(_command, fieldOrdinal, elementIndex, bits)
                    : world.Step(_command);
            }

            if (stepped.Fault.Code != StepFaultCode.None)
            {
                return Stopped(i, offset, StepError.StepFault, unchecked(world.CurrentStep + 1u), StepFaultException.Describe(stepped.Fault));
            }

            int written;
            if (layoutTwo)
            {
                var state = stepped.State;
                var v1PartHash = StateHash.Compute(state[..StateSerializer.V1PartLength(state)]);
                StepRecord.Write(stepped.Step, state, stepped.Hash, v1PartHash, report[offset..], out written);
            }
            else
            {
                StepRecord.Write(stepped.Step, stepped.State, stepped.Hash, report[offset..], out written);
            }

            offset += written;
        }

        WriteHeader(report, count, offset);
        return count;
    }

    /// <summary>
    /// Ends a batch early after <paramref name="committed"/> steps: the header, then the stop entry at
    /// 8 + L (<c>i32</c> code, <c>u32</c> the step that did not commit, <c>u32</c> text length at most 1,024,
    /// the UTF-8 text). Returns <paramref name="committed"/>.
    /// </summary>
    private int Stopped(int committed, int offset, StepError code, uint step, string text)
    {
        var report = _report.AsSpan();
        WriteHeader(report, committed, offset);
        var stop = report[offset..];
        BinaryPrimitives.WriteInt32LittleEndian(stop, (int)code);
        BinaryPrimitives.WriteUInt32LittleEndian(stop[4..], step);
        WriteText(stop[8..], text, MaxStopTextLength);
        return committed;
    }

    private static void WriteHeader(Span<byte> report, int count, int end)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(report, (uint)count);
        BinaryPrimitives.WriteUInt32LittleEndian(report[4..], (uint)(end - ReportHeaderLength));
    }

    /// <summary>A load call that succeeded: text length 0.</summary>
    private LoadResult Accepted() => Reported(LoadResult.Ok, string.Empty);

    /// <summary>A load call's result with <paramref name="text"/> in the report: its <c>u32</c> byte length at 0, the UTF-8 at 4.</summary>
    private LoadResult Reported(LoadResult result, string text)
    {
        WriteText(_report, text, _report.Length - TextLengthLength);
        return result;
    }

    /// <summary>
    /// Writes <paramref name="text"/> as UTF-8 after a <c>u32</c> byte length at the start of
    /// <paramref name="destination"/>, keeping at most <paramref name="maxBytes"/> bytes of whole characters.
    /// </summary>
    private static void WriteText(Span<byte> destination, string text, int maxBytes)
    {
        var room = destination.Slice(TextLengthLength, System.Math.Min(maxBytes, destination.Length - TextLengthLength));
        Utf8.FromUtf16(text, room, out _, out var written);
        BinaryPrimitives.WriteUInt32LittleEndian(destination, (uint)written);
    }

    /// <summary>The guard's errors, one <c>path: message</c> line each, joined by <c>\n</c>.</summary>
    private static string Lines(IReadOnlyList<ConfigError> errors)
    {
        var text = new StringBuilder();
        for (var i = 0; i < errors.Count; i++)
        {
            if (i != 0)
            {
                text.Append('\n');
            }

            text.Append(errors[i].Path).Append(": ").Append(errors[i].Message);
        }

        return text.ToString();
    }

    /// <summary>
    /// Grows the report buffer to <c>max(65,536, 8 + CommandCapacity × maxStepRecordLength + 12 + 1,024)</c>
    /// when that is larger than it is; it never shrinks.
    /// </summary>
    private void GrowReport(int maxStepRecordLength)
    {
        var needed = checked((int)(ReportHeaderLength + ((long)CommandCapacity * maxStepRecordLength) + StopEntryHeadLength + MaxStopTextLength));
        if (needed > _report.Length)
        {
            _report = new byte[needed];
        }
    }
}
