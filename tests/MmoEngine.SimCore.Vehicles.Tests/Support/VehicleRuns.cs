using MmoEngine.SimCore.Batch;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Support;

/// <summary>
/// Runs a vehicle stream through <see cref="StreamRunner"/> with an engine factory (tasks.md T012) and
/// returns its records and decoded states. A committed stream
/// (<c>simcore/vehicles/streams/&lt;engine&gt;/&lt;stream&gt;.mmrs</c>) and the committed vehicle world
/// (<c>simcore/vehicles/content/vehicle-world.mmcd</c>) are opened read-only through
/// <see cref="RepoPaths"/>; a stream a test built or copied (with <see cref="VehicleStreamBytes"/>, into a
/// <see cref="TempDirectories"/> directory) is run from its bytes or its path.
/// </summary>
/// <remarks>
/// The records are read with <c>StepRecord.TryRead</c> in layout 2 (24 + <c>stateLength</c> bytes each,
/// contracts/vehicle-formats.md#step-record-version-2); each state, and the stream's initial state, is
/// decoded with <see cref="VehicleStates.Decode"/>, the tests' own reading of the contract. Refusals and
/// step faults are the runner's exceptions (<see cref="CoreFormatException"/>,
/// <see cref="Config.ConfigValidationException"/>, <see cref="StepFaultException"/>), thrown to the test.
/// </remarks>
public static class VehicleRuns
{
    /// <summary>The record layout of a version 2 stream's steps.</summary>
    public const int RecordLayout = 2;

    /// <summary>The <c>perturbStep</c> that applies no perturbation.</summary>
    public const int NoPerturbation = -1;

    /// <summary>The committed vehicle streams of <paramref name="engine"/>: <c>simcore/vehicles/streams/&lt;engine&gt;</c>.</summary>
    public static string StreamsDirectory(string engine)
    {
        ArgumentException.ThrowIfNullOrEmpty(engine);
        return RepoPaths.Combine("simcore", "vehicles", "streams", engine);
    }

    /// <summary>The committed stream <c>simcore/vehicles/streams/&lt;engine&gt;/&lt;stream&gt;.mmrs</c>.</summary>
    public static string StreamPath(string engine, string stream)
    {
        ArgumentException.ThrowIfNullOrEmpty(engine);
        ArgumentException.ThrowIfNullOrEmpty(stream);
        return RepoPaths.Combine("simcore", "vehicles", "streams", engine, stream + ".mmrs");
    }

    /// <summary>The committed vehicle world: <c>simcore/vehicles/content/vehicle-world.mmcd</c>.</summary>
    public static string VehicleWorldPath => RepoPaths.Combine("simcore", "vehicles", "content", "vehicle-world.mmcd");

    /// <summary>The committed stream's bytes, read through <see cref="RepoPaths.ReadAllBytes"/>.</summary>
    public static byte[] ReadCommittedStream(string engine, string stream)
    {
        ArgumentException.ThrowIfNullOrEmpty(engine);
        ArgumentException.ThrowIfNullOrEmpty(stream);
        return RepoPaths.ReadAllBytes("simcore", "vehicles", "streams", engine, stream + ".mmrs");
    }

    /// <summary>The committed vehicle world's bytes, read through <see cref="RepoPaths.ReadAllBytes"/>.</summary>
    public static byte[] ReadVehicleWorld() => RepoPaths.ReadAllBytes("simcore", "vehicles", "content", "vehicle-world.mmcd");

    /// <summary>
    /// Runs the committed stream <paramref name="stream"/> of <paramref name="engine"/>'s folder over the
    /// committed vehicle world with <paramref name="engines"/> (null runs it with no engine, which a version 2
    /// stream refuses with <c>EngineMissing</c>).
    /// </summary>
    public static VehicleRun Run(string engine, string stream, IVehicleEngineFactory? engines, int perturbStep = NoPerturbation) =>
        Run(ReadCommittedStream(engine, stream), ReadVehicleWorld(), engines, perturbStep);

    /// <summary>Runs the stream file at <paramref name="streamPath"/> (opened read-only) over the committed vehicle world.</summary>
    public static VehicleRun RunFile(string streamPath, IVehicleEngineFactory? engines, int perturbStep = NoPerturbation) =>
        Run(ReadFile(streamPath), ReadVehicleWorld(), engines, perturbStep);

    /// <summary>
    /// Runs <paramref name="stream"/> over the collision world <paramref name="collisionFile"/> decodes to,
    /// through <c>StreamRunner.Run(stream, collisionFile, engines, perturbStep)</c>, the hosts' overload.
    /// </summary>
    public static VehicleRun Run(byte[] stream, byte[] collisionFile, IVehicleEngineFactory? engines, int perturbStep = NoPerturbation)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(collisionFile);
        var records = StreamRunner.Run(stream, collisionFile, engines, perturbStep);
        return Result(stream, records);
    }

    /// <summary>
    /// Runs <paramref name="count"/> steps of the committed stream from <paramref name="startState"/> (a
    /// record's state at <paramref name="startStep"/>, events cleared) through <c>StreamRunner.RunWindow</c>
    /// over the committed vehicle world (the reset and divergence runs, research R23).
    /// </summary>
    public static VehicleRun RunWindow(
        string engine,
        string stream,
        IVehicleEngineFactory? engines,
        byte[] startState,
        uint startStep,
        int count,
        int perturbStep = NoPerturbation) =>
        RunWindow(ReadCommittedStream(engine, stream), ReadVehicleWorld(), engines, startState, startStep, count, perturbStep);

    /// <summary>
    /// Runs <paramref name="count"/> steps of <paramref name="stream"/> from <paramref name="startState"/> at
    /// <paramref name="startStep"/> through <c>StreamRunner.RunWindow</c>'s collision file overload.
    /// </summary>
    public static VehicleRun RunWindow(
        byte[] stream,
        byte[] collisionFile,
        IVehicleEngineFactory? engines,
        byte[] startState,
        uint startStep,
        int count,
        int perturbStep = NoPerturbation)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(collisionFile);
        ArgumentNullException.ThrowIfNull(startState);
        var records = StreamRunner.RunWindow(stream, collisionFile, engines, startState, startStep, count, perturbStep);
        return Result(stream, records);
    }

    /// <summary>
    /// Splits layout 2 records packed back to back into steps, each with its state decoded by
    /// <see cref="VehicleStates.Decode"/>.
    /// </summary>
    /// <exception cref="ArgumentException">A record runs past the end of <paramref name="records"/>.</exception>
    public static IReadOnlyList<VehicleRunStep> ReadRecords(ReadOnlySpan<byte> records)
    {
        var steps = new List<VehicleRunStep>();
        var offset = 0;
        while (offset < records.Length)
        {
            if (!StepRecord.TryRead(records[offset..], RecordLayout, out var step, out var state, out var hash, out var v1PartHash, out var length))
            {
                throw new ArgumentException(
                    $"The layout {RecordLayout} record at offset {offset} runs past the end of the {records.Length} bytes of records.",
                    nameof(records));
            }

            steps.Add(new VehicleRunStep(step, state.ToArray(), hash, v1PartHash, VehicleStates.Decode(state)));
            offset += length;
        }

        return steps;
    }

    private static VehicleRun Result(byte[] stream, byte[] records)
    {
        var decoded = RecordedStream.Decode(stream);
        return new VehicleRun(decoded, VehicleStates.Decode(decoded.InitialState.Span), records, ReadRecords(records));
    }

    private static byte[] ReadFile(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }
}

/// <summary>
/// A vehicle stream's run: the decoded stream, its initial state decoded, the records exactly as
/// <see cref="StreamRunner"/> returned them, and one <see cref="VehicleRunStep"/> per record, in order.
/// </summary>
public sealed record VehicleRun(RecordedStream Stream, VehicleStateRecord Initial, byte[] Records, IReadOnlyList<VehicleRunStep> Steps)
{
    /// <summary>The last step.</summary>
    public VehicleRunStep Last => Steps[^1];

    /// <summary>Every step's full state hash, in order.</summary>
    public IReadOnlyList<ulong> Hashes => [.. Steps.Select(s => s.Hash)];

    /// <summary>Every step's version 1 part hash, in order.</summary>
    public IReadOnlyList<ulong> V1PartHashes => [.. Steps.Select(s => s.V1PartHash)];
}

/// <summary>One record of a <see cref="VehicleRun"/>: its step, state and both hashes, and the state decoded.</summary>
public sealed record VehicleRunStep(uint Step, byte[] State, ulong Hash, ulong V1PartHash, VehicleStateRecord Decoded);
