using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Vehicles;

namespace MmoEngine.SimCore.Tests.Support;

/// <summary>
/// An <see cref="IVehicleEngine"/> for the core's vehicle tests
/// (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#interface): it integrates gravity only,
/// with no contact of any kind, records every <see cref="Load"/>, <see cref="Begin"/> and <see cref="Step"/>
/// call, and returns a scripted <see cref="EngineResult"/> per call (<see cref="ScriptLoad"/>,
/// <see cref="ScriptBegin"/>, <see cref="ScriptStep"/>; <see cref="EngineResultCode.Ok"/> otherwise).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Step"/> reads each body, subtracts <c>gravity · substepLength</c> from its linear velocity's
/// Y, then adds <c>linearVelocity · substepLength</c> to its position (semi-implicit Euler, in float); the
/// orientation and angular velocity pass through unchanged. <see cref="EditBodies"/>, when set, then
/// rewrites the bodies read back, so a test can return a non-finite field, a −0, a rolled-over orientation
/// or a position outside the playable area. Gravity is the compiled configuration's, from the last
/// <see cref="Load"/>.
/// </para>
/// <para>
/// The fake holds the core to the interface's call contract and throws
/// <see cref="InvalidOperationException"/> when it is broken: <see cref="Begin"/> before a successful
/// <see cref="Load"/> or with IDs not strictly ascending, <see cref="Step"/> before a successful
/// <see cref="Begin"/>, with spans of different lengths, or with bodies whose IDs are not exactly the
/// ones <see cref="Begin"/> was given, in that order, and <see cref="Load"/>, <see cref="Begin"/> or
/// <see cref="Step"/> after <see cref="Dispose"/>. <see cref="DisposeCount"/> counts the
/// <see cref="Dispose"/> calls, so an owner's test can assert each engine it created is disposed once.
/// </para>
/// <para>
/// Recording copies every call's inputs and outputs, which allocates. An allocation test creates the
/// fake with <c>recordCalls: false</c>: it then keeps only the call counts, and <see cref="Step"/>
/// allocates nothing (the script lookup and <see cref="EditBodies"/> included).
/// </para>
/// </remarks>
public sealed class FakeVehicleEngine : IVehicleEngine
{
    private readonly List<FakeEngineCallKind> _calls = [];
    private readonly List<FakeLoadCall> _loads = [];
    private readonly List<FakeBeginCall> _begins = [];
    private readonly List<FakeStepCall> _steps = [];
    private readonly Dictionary<int, EngineResult> _loadScript = new();
    private readonly Dictionary<int, EngineResult> _beginScript = new();
    private readonly Dictionary<int, EngineResult> _stepScript = new();
    private uint[] _vehicleIds = [];
    private bool _loaded;
    private bool _begun;
    private float _gravity;

    /// <summary>A fake with <paramref name="identity"/> (default <see cref="DefaultIdentity"/>) that records its calls unless <paramref name="recordCalls"/> is false.</summary>
    public FakeVehicleEngine(EngineIdentity? identity = null, bool recordCalls = true)
    {
        Identity = identity ?? DefaultIdentity;
        RecordsCalls = recordCalls;
    }

    /// <summary>The identity every fake has unless it is given another: engine <see cref="EngineCode.Fixture"/>, release <c>fake-1</c>.</summary>
    public static EngineIdentity DefaultIdentity { get; } = new(EngineCode.Fixture, "fake-1", 0x00000000FA4E0001UL);

    /// <inheritdoc />
    public EngineIdentity Identity { get; }

    /// <summary>Whether the calls' inputs and outputs are copied into <see cref="Calls"/>, <see cref="Loads"/>, <see cref="Begins"/> and <see cref="Steps"/>.</summary>
    public bool RecordsCalls { get; }

    /// <summary>
    /// Called after each <see cref="Step"/> has integrated, with the step call's index (from 0) and the
    /// bodies read back, which it may rewrite. Invoking it allocates nothing.
    /// </summary>
    public FakeBodyEdit? EditBodies { get; set; }

    /// <summary>The kind of every call in the order made; empty when not recording.</summary>
    public IReadOnlyList<FakeEngineCallKind> Calls => _calls;

    /// <summary>Every <see cref="Load"/> call in order; empty when not recording.</summary>
    public IReadOnlyList<FakeLoadCall> Loads => _loads;

    /// <summary>Every <see cref="Begin"/> call in order; empty when not recording.</summary>
    public IReadOnlyList<FakeBeginCall> Begins => _begins;

    /// <summary>Every <see cref="Step"/> call in order; empty when not recording.</summary>
    public IReadOnlyList<FakeStepCall> Steps => _steps;

    /// <summary>The number of <see cref="Load"/> calls, recorded or not.</summary>
    public int LoadCount { get; private set; }

    /// <summary>The number of <see cref="Begin"/> calls, recorded or not.</summary>
    public int BeginCount { get; private set; }

    /// <summary>The number of <see cref="Step"/> calls, recorded or not.</summary>
    public int StepCount { get; private set; }

    /// <summary>The number of <see cref="Dispose"/> calls, recorded or not.</summary>
    public int DisposeCount { get; private set; }

    /// <summary>The number of static triangles the last <see cref="Load"/> was given, recorded or not.</summary>
    public int TriangleCount { get; private set; }

    /// <summary>The configuration the last <see cref="Load"/> was given, or null before the first.</summary>
    public CompiledVehicleConfig? Config { get; private set; }

    /// <summary>Makes <see cref="Load"/> call <paramref name="callIndex"/> (from 0) return <paramref name="result"/>.</summary>
    public FakeVehicleEngine ScriptLoad(int callIndex, EngineResult result) => Script(_loadScript, callIndex, result);

    /// <summary>Makes <see cref="Begin"/> call <paramref name="callIndex"/> (from 0) return <paramref name="result"/>.</summary>
    public FakeVehicleEngine ScriptBegin(int callIndex, EngineResult result) => Script(_beginScript, callIndex, result);

    /// <summary>
    /// Makes <see cref="Step"/> call <paramref name="callIndex"/> (from 0, counting every substep's call)
    /// return <paramref name="result"/>; the bodies are still integrated and written.
    /// </summary>
    public FakeVehicleEngine ScriptStep(int callIndex, EngineResult result) => Script(_stepScript, callIndex, result);

    /// <inheritdoc />
    /// <remarks>Discards any bodies; a later <see cref="Step"/> needs a new <see cref="Begin"/>.</remarks>
    public EngineResult Load(ReadOnlySpan<StaticTriangle> triangles, CompiledVehicleConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        ThrowIfDisposed(nameof(Load));
        var index = LoadCount++;
        if (RecordsCalls)
        {
            _calls.Add(FakeEngineCallKind.Load);
            _loads.Add(new FakeLoadCall(triangles.ToArray(), config));
        }

        TriangleCount = triangles.Length;
        Config = config;
        _gravity = config.Gravity;
        _vehicleIds = [];
        _begun = false;
        var result = Result(_loadScript, index);
        _loaded = result.Code == EngineResultCode.Ok;
        return result;
    }

    /// <inheritdoc />
    public EngineResult Begin(ReadOnlySpan<uint> vehicleIds)
    {
        ThrowIfDisposed(nameof(Begin));
        var index = BeginCount++;
        if (!_loaded)
        {
            throw new InvalidOperationException($"Begin call {index} came before a successful Load.");
        }

        for (var i = 1; i < vehicleIds.Length; i++)
        {
            if (vehicleIds[i] <= vehicleIds[i - 1])
            {
                throw new InvalidOperationException(
                    $"Begin call {index} gave vehicle ID {vehicleIds[i]} at index {i} after {vehicleIds[i - 1]}; the IDs must be strictly ascending.");
            }
        }

        if (RecordsCalls)
        {
            _calls.Add(FakeEngineCallKind.Begin);
            _begins.Add(new FakeBeginCall(vehicleIds.ToArray()));
        }

        _vehicleIds = vehicleIds.ToArray();
        var result = Result(_beginScript, index);
        _begun = result.Code == EngineResultCode.Ok;
        return result;
    }

    /// <inheritdoc />
    public EngineResult Step(ReadOnlySpan<VehicleBody> bodiesIn, Span<VehicleBody> bodiesOut, float substepLength)
    {
        ThrowIfDisposed(nameof(Step));
        var index = StepCount++;
        CheckStep(index, bodiesIn, bodiesOut);
        for (var i = 0; i < bodiesIn.Length; i++)
        {
            var body = bodiesIn[i];
            var velocity = body.LinearVelocity;
            body.LinearVelocity = new Vec3(velocity.X, velocity.Y - (_gravity * substepLength), velocity.Z);
            body.Position = body.Position + (body.LinearVelocity * substepLength);
            bodiesOut[i] = body;
        }

        EditBodies?.Invoke(index, bodiesOut);
        if (RecordsCalls)
        {
            _calls.Add(FakeEngineCallKind.Step);
            _steps.Add(new FakeStepCall(bodiesIn.ToArray(), bodiesOut.ToArray(), substepLength));
        }

        return Result(_stepScript, index);
    }

    /// <inheritdoc />
    /// <remarks>Counted in <see cref="DisposeCount"/> and recorded as <see cref="FakeEngineCallKind.Dispose"/>; a second call is counted too.</remarks>
    public void Dispose()
    {
        DisposeCount++;
        if (RecordsCalls)
        {
            _calls.Add(FakeEngineCallKind.Dispose);
        }
    }

    private void ThrowIfDisposed(string member)
    {
        if (DisposeCount > 0)
        {
            throw new InvalidOperationException($"{member} was called after Dispose.");
        }
    }

    private static EngineResult Result(Dictionary<int, EngineResult> script, int index) =>
        script.TryGetValue(index, out var result) ? result : new EngineResult(EngineResultCode.Ok, 0);

    private FakeVehicleEngine Script(Dictionary<int, EngineResult> script, int callIndex, EngineResult result)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(callIndex);
        script[callIndex] = result;
        return this;
    }

    private void CheckStep(int index, ReadOnlySpan<VehicleBody> bodiesIn, Span<VehicleBody> bodiesOut)
    {
        if (!_begun)
        {
            throw new InvalidOperationException($"Step call {index} came before a successful Begin.");
        }

        if (bodiesIn.Length != _vehicleIds.Length || bodiesOut.Length != bodiesIn.Length)
        {
            throw new InvalidOperationException(
                $"Step call {index} passed {bodiesIn.Length} bodies in and {bodiesOut.Length} out; Begin gave {_vehicleIds.Length} vehicle IDs.");
        }

        for (var i = 0; i < bodiesIn.Length; i++)
        {
            if (bodiesIn[i].Id != _vehicleIds[i])
            {
                throw new InvalidOperationException(
                    $"Step call {index} passed vehicle ID {bodiesIn[i].Id} at index {i}; Begin gave {_vehicleIds[i]} there.");
            }
        }
    }
}

/// <summary>Rewrites the bodies a <see cref="FakeVehicleEngine.Step"/> call reads back; <paramref name="stepCallIndex"/> counts from 0.</summary>
public delegate void FakeBodyEdit(int stepCallIndex, Span<VehicleBody> bodiesOut);

/// <summary>Which <see cref="IVehicleEngine"/> member a recorded call was.</summary>
public enum FakeEngineCallKind
{
    Load,
    Begin,
    Step,
    Dispose,
}

/// <summary>A recorded <see cref="FakeVehicleEngine.Load"/> call: a copy of the static triangles and the configuration.</summary>
public sealed record FakeLoadCall(StaticTriangle[] Triangles, CompiledVehicleConfig Config);

/// <summary>A recorded <see cref="FakeVehicleEngine.Begin"/> call: a copy of the vehicle IDs.</summary>
public sealed record FakeBeginCall(uint[] VehicleIds);

/// <summary>
/// A recorded <see cref="FakeVehicleEngine.Step"/> call: copies of the bodies passed in and of the bodies
/// read back (after <see cref="FakeVehicleEngine.EditBodies"/>), and the substep length.
/// </summary>
public sealed record FakeStepCall(VehicleBody[] BodiesIn, VehicleBody[] BodiesOut, float SubstepLength);

/// <summary>
/// An <see cref="IVehicleEngineFactory"/> of <see cref="FakeVehicleEngine"/>s, for the worlds and batch
/// steppers that take a factory. Each <see cref="Create"/> makes a new fake with the factory's identity
/// and recording choice, passes it to <c>configure</c> (to script it or set
/// <see cref="FakeVehicleEngine.EditBodies"/>) and keeps it in <see cref="Created"/>.
/// </summary>
public sealed class FakeVehicleEngineFactory(
    EngineIdentity? identity = null,
    bool recordCalls = true,
    Action<FakeVehicleEngine>? configure = null) : IVehicleEngineFactory
{
    private readonly List<FakeVehicleEngine> _created = [];

    /// <inheritdoc />
    public EngineIdentity Identity { get; } = identity ?? FakeVehicleEngine.DefaultIdentity;

    /// <summary>Every engine <see cref="Create"/> made, in order.</summary>
    public IReadOnlyList<FakeVehicleEngine> Created => _created;

    /// <inheritdoc />
    public IVehicleEngine Create()
    {
        var engine = new FakeVehicleEngine(Identity, recordCalls);
        configure?.Invoke(engine);
        _created.Add(engine);
        return engine;
    }
}
