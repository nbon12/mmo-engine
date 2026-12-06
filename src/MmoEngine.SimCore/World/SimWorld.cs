using System;
using MmoEngine.SimCore.Collision;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Formats;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Hashing;
using MmoEngine.SimCore.Hitboxes;
using MmoEngine.SimCore.Inputs;
using MmoEngine.SimCore.Movement;
using MmoEngine.SimCore.Projectiles;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.Weapons;

namespace MmoEngine.SimCore.World;

/// <summary>
/// One simulated world: one caller's characters and projectiles over one collision world and one compiled
/// configuration (specs/015-shared-simulation-core/data-model.md#world-simworld). <see cref="Step"/> runs
/// the seven stages of #world-step-order and commits the next state only when every stage succeeds, so a
/// fault leaves the previous state, step and hash as they were (FR-017). Every buffer is allocated once, in
/// the constructor, from the configured maxima and the collision world, so a step allocates nothing
/// (FR-032, SC-005).
/// </summary>
/// <remarks>
/// <para>
/// The world has one writer, its caller, and takes no locks. Characters join and leave only through
/// <see cref="Reset(ReadOnlySpan{byte}, ulong)"/>. Stage 1 validates the inputs, stage 2 steps movement,
/// stage 3 steps weapons, spawning each shot's projectile at the shooter's eye, stage 4 poses the hitboxes
/// from the post-movement characters, and stage 5 sweeps every projectile, the step's new ones included,
/// against the collision world and those hitboxes with <see cref="ProjectileStep.Step"/>.
/// </para>
/// <para>
/// A world created with a vehicle configuration and an engine (016,
/// specs/016-vehicle-physics-selection/data-model.md, World step order) also holds vehicles: after stages 1 to 5,
/// unchanged, it runs the vehicle stages V1 to V5 (<see cref="VehicleStep"/>), and its canonical state is
/// version 2, version 1's bytes followed by the vehicle part. A world created without them is 015's.
/// </para>
/// </remarks>
public sealed class SimWorld
{
    /// <summary>The capsules a character's hitboxes hold: head, torso and legs.</summary>
    private const int HitboxesPerCharacter = HitboxLayout.CapsuleCount;

    /// <summary>A weapon field's element index is the character index × this + the slot (<see cref="StateSerializer.FieldPath"/>).</summary>
    private const int WeaponPathStride = StateSerializer.MaxWeaponCount;

    private readonly int _weaponSlots;

    // The committed state, and the next state the stages compute; swapped at commit.
    private CharacterState[] _characters;
    private CharacterState[] _nextCharacters;
    private WeaponState[] _weapons;
    private WeaponState[] _nextWeapons;
    private Projectile[] _projectiles;
    private Projectile[] _nextProjectiles;
    private int _characterCount;
    private int _projectileCount;
    private int _nextProjectileCount;
    private uint _nextProjectileId;
    private uint _nextNextProjectileId;
    private uint _step;

    // Stage 1: one accepted or neutral input and one rejection reason per character.
    private readonly InputCommand[] _inputs;
    private readonly InputRejection[] _rejections;
    private int _inputCount;

    // Collision query output, sized for the widest box the configured capsule sweeps.
    private readonly int[] _candidates;

    // Stage 3: the projectiles this step's shots spawn, in ID order, which stage 5 appends.
    private readonly Projectile[] _spawned;
    private int _spawnCount;

    // Stage 4: each character's ID, three hitboxes and one bounding sphere, in index order, which stage 5
    // reads as its ProjectileTargets.
    private readonly uint[] _characterIds;
    private readonly Hitbox[] _hitboxes;
    private readonly HitboxBounds[] _bounds;

    // This step's six event lists.
    private readonly ShotEvent[] _shots;
    private readonly ProjectileHit[] _hits;
    private readonly ExpiryEvent[] _expiries;
    private readonly InputRejectionEvent[] _inputRejections;
    private readonly FireBlockEvent[] _fireBlocks;
    private readonly MovementOutcomeEvent[] _movementOutcomes;
    private int _shotCount;
    private int _hitCount;
    private int _expiryCount;
    private int _inputRejectionCount;
    private int _fireBlockCount;
    private int _movementOutcomeCount;

    // Stage 2's counters, summed over the characters (StepReport.Counters).
    private int _subMoves;
    private int _sweeps;
    private int _slideCapHits;

    // Stage 6: the canonical serialisation that is hashed and reported.
    private readonly byte[] _stateBuffer;

    // 016: the vehicle stages, the committed and next vehicles in ascending ID, and the engine's state.
    private readonly VehicleStep? _vehicleStep;
    private readonly uint[] _vehicleIds;
    private VehicleState[] _vehicles;
    private VehicleState[] _nextVehicles;
    private int _vehicleCount;
    private bool _engineBegun;
    private int _beginDetail;

    /// <summary>
    /// A world over <paramref name="collision"/> with <paramref name="config"/>, every buffer allocated from
    /// the maxima: the current and next characters, weapons (<c>maxCharacters × weaponSlots</c>) and
    /// projectiles; the inputs and rejection reasons; the candidate buffer
    /// <c>int[collision.MaxQueryCandidates((3f * capsuleRadius) + (2f * contactSkin))]</c>; the hitboxes
    /// (<c>maxCharacters × 3</c>), bounding spheres and character IDs; the spawn scratch
    /// (<c>Min(maxProjectiles, maxCharacters × MaxShotsPerStepMax)</c>, the most one step can spawn); the six
    /// event buffers; and the <c>byte[MaxStateLength]</c> state buffer. It starts empty: step 0, no
    /// characters, and <c>nextProjectileId</c> 1.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public SimWorld(CompiledConfig config, CollisionWorld collision)
        : this(config, collision, WidestBoxCandidates(config, collision))
    {
    }

    /// <summary>
    /// A world like the public constructor's, except that the candidate buffer holds
    /// <paramref name="candidateCapacity"/> triangle IDs: the tests' way to make a collision query overflow
    /// and see the step refused with <see cref="StepFaultCode.QueryCapacityExceeded"/>.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The capacity is negative.</exception>
    internal SimWorld(CompiledConfig config, CollisionWorld collision, int candidateCapacity)
        : this(config, collision, candidateCapacity, null, null)
    {
    }

    /// <summary>
    /// A world with vehicles (016, data-model.md#world-step-order-extends-015) over <paramref name="collision"/>
    /// with <paramref name="config"/>, <paramref name="vehicleConfig"/> and <paramref name="engine"/>, the one
    /// engine instance it steps: every buffer of the public constructor, the vehicle stages' buffers from
    /// <c>vehicles.maxVehicles</c>, and the <c>byte[MaxStateLengthV2(maxVehicles)]</c> state buffer. It calls the
    /// engine's <see cref="IVehicleEngine.Load"/> once, here, with every kept static triangle of the collision
    /// world (<see cref="CollisionWorld.CopyStaticTriangles"/>) and the compiled vehicle configuration. It
    /// starts empty: step 0, no characters, no vehicles. The world does not own the engine: the caller of
    /// <see cref="IVehicleEngineFactory.Create"/> disposes it after the world's last call, this constructor's
    /// refusal included.
    /// </summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">The vehicle configuration was compiled at another step rate.</exception>
    /// <exception cref="InvalidOperationException">The engine's <c>Load</c> did not return <see cref="EngineResultCode.Ok"/>.</exception>
    public SimWorld(CompiledConfig config, CollisionWorld collision, CompiledVehicleConfig vehicleConfig, IVehicleEngine engine)
        : this(config, collision, WidestBoxCandidates(config, collision), vehicleConfig ?? throw new ArgumentNullException(nameof(vehicleConfig)), engine ?? throw new ArgumentNullException(nameof(engine)))
    {
    }

    private SimWorld(CompiledConfig config, CollisionWorld collision, int candidateCapacity, CompiledVehicleConfig? vehicleConfig, IVehicleEngine? engine)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(collision);
        ArgumentOutOfRangeException.ThrowIfNegative(candidateCapacity);
        Config = config;
        Collision = collision;
        _weaponSlots = config.WeaponSlots;
        var maxCharacters = config.MaxCharacters;
        var maxProjectiles = config.MaxProjectiles;

        _characters = new CharacterState[maxCharacters];
        _nextCharacters = new CharacterState[maxCharacters];
        _weapons = new WeaponState[maxCharacters * _weaponSlots];
        _nextWeapons = new WeaponState[maxCharacters * _weaponSlots];
        _projectiles = new Projectile[maxProjectiles];
        _nextProjectiles = new Projectile[maxProjectiles];
        _inputs = new InputCommand[maxCharacters];
        _rejections = new InputRejection[maxCharacters];
        _candidates = new int[candidateCapacity];
        _spawned = new Projectile[System.Math.Min(maxProjectiles, maxCharacters * config.MaxShotsPerStepMax)];
        _characterIds = new uint[maxCharacters];
        _hitboxes = new Hitbox[maxCharacters * HitboxesPerCharacter];
        _bounds = new HitboxBounds[maxCharacters];
        _shots = new ShotEvent[maxCharacters * config.MaxShotsPerStepMax];
        _hits = new ProjectileHit[maxProjectiles];
        _expiries = new ExpiryEvent[maxProjectiles];
        _inputRejections = new InputRejectionEvent[maxCharacters];
        _fireBlocks = new FireBlockEvent[maxCharacters];
        _movementOutcomes = new MovementOutcomeEvent[maxCharacters];
        _nextProjectileId = 1;
        if (vehicleConfig is null || engine is null)
        {
            _stateBuffer = new byte[config.MaxStateLength];
            _vehicleIds = [];
            _vehicles = [];
            _nextVehicles = [];
            return;
        }

        if (vehicleConfig.StepRateHz != config.StepRateHz)
        {
            throw new ArgumentException(
                FormattableString.Invariant($"The vehicle configuration was compiled at {vehicleConfig.StepRateHz} Hz, the world steps at {config.StepRateHz} Hz."),
                nameof(vehicleConfig));
        }

        var maxVehicles = vehicleConfig.MaxVehicles;
        VehicleConfig = vehicleConfig;
        Engine = engine;
        _stateBuffer = new byte[config.MaxStateLengthV2(maxVehicles)];
        _vehicleStep = new VehicleStep(vehicleConfig, collision, engine, _weaponSlots);
        _vehicleIds = new uint[maxVehicles];
        _vehicles = new VehicleState[maxVehicles];
        _nextVehicles = new VehicleState[maxVehicles];

        var triangles = new StaticTriangle[collision.StaticTriangleCount];
        collision.CopyStaticTriangles(triangles);
        var load = engine.Load(triangles, vehicleConfig);
        if (load.Code != EngineResultCode.Ok)
        {
            throw new InvalidOperationException(FormattableString.Invariant(
                $"Engine {engine.Identity.Engine} {engine.Identity.Release} refused Load with {load.Code}, detail {load.EngineDetail}."));
        }
    }

    /// <summary>The compiled configuration, fixed for the world's life.</summary>
    public CompiledConfig Config { get; }

    /// <summary>The collision world, fixed for the world's life.</summary>
    public CollisionWorld Collision { get; }

    /// <summary>The compiled vehicle configuration of a world with vehicles (016); null for 015's world.</summary>
    public CompiledVehicleConfig? VehicleConfig { get; }

    /// <summary>The engine a world with vehicles steps (016); null for 015's world.</summary>
    public IVehicleEngine? Engine { get; }

    /// <summary>The canonical state version the world reads and writes: 2 with vehicles (016), else 1.</summary>
    public int StateVersion => _vehicleStep is null ? 1 : 2;

    /// <summary>The match salt set with the state at <see cref="Reset(ReadOnlySpan{byte}, ulong)"/>; an input to every shot's spread.</summary>
    public ulong MatchSalt { get; private set; }

    /// <summary>The step number of the committed state.</summary>
    public uint CurrentStep => _step;

    /// <summary>The inputs stage 1 gave each character in the last step, by character index.</summary>
    internal ReadOnlySpan<InputCommand> LastStepInputs => _inputs.AsSpan(0, _inputCount);

    /// <summary>The committed characters in index order: what the last committed step or <c>Reset</c> left.</summary>
    internal ReadOnlySpan<CharacterState> CommittedCharacters => _characters.AsSpan(0, _characterCount);

    /// <summary>The committed projectiles in ascending ID order.</summary>
    internal ReadOnlySpan<Projectile> CommittedProjectiles => _projectiles.AsSpan(0, _projectileCount);

    /// <summary>The committed vehicles in ascending ID order (016); empty for 015's world.</summary>
    internal ReadOnlySpan<VehicleState> CommittedVehicles => _vehicles.AsSpan(0, _vehicleCount);

    /// <summary>The candidate buffer's capacity.</summary>
    internal int CandidateCapacity => _candidates.Length;

    /// <summary>The state buffer's length: the configuration's <c>MaxStateLength</c>.</summary>
    internal int StateBufferLength => _stateBuffer.Length;

    /// <summary>The shot event buffer's capacity: <c>maxCharacters × MaxShotsPerStepMax</c>.</summary>
    internal int ShotCapacity => _shots.Length;

    /// <summary>The hit event buffer's capacity: <c>maxProjectiles</c>.</summary>
    internal int HitCapacity => _hits.Length;

    /// <summary>The expiry event buffer's capacity: <c>maxProjectiles</c>.</summary>
    internal int ExpiryCapacity => _expiries.Length;

    /// <summary>The input rejection event buffer's capacity: <c>maxCharacters</c>.</summary>
    internal int InputRejectionCapacity => _inputRejections.Length;

    /// <summary>The fire block event buffer's capacity: <c>maxCharacters</c>.</summary>
    internal int FireBlockCapacity => _fireBlocks.Length;

    /// <summary>The movement outcome event buffer's capacity: <c>maxCharacters</c>.</summary>
    internal int MovementOutcomeCapacity => _movementOutcomes.Length;

    /// <summary>
    /// Loads a canonical state with no events, and the match salt that travels beside it
    /// (contracts/state-serialization.md#loading-a-state). It runs the byte-only checks
    /// (<see cref="StateSerializer.ReadLoaded(ReadOnlySpan{byte}, in StateErrorContext)"/>, format <c>state</c>),
    /// then the checks that need the configuration and the collision world, and only then copies the state in.
    /// A world with vehicles (016) reads canonical state version 2, with the vehicle part's checks of
    /// contracts/vehicle-formats.md#canonicalisation-hashes-and-loading, and then calls the engine's
    /// <see cref="IVehicleEngine.Begin"/> with the vehicle IDs in ascending order.
    /// </summary>
    /// <exception cref="CoreFormatException">The state is refused; the world keeps what it had.</exception>
    /// <exception cref="InvalidOperationException">
    /// The engine's <c>Begin</c> did not return <see cref="EngineResultCode.Ok"/>; the world keeps what it had,
    /// and a later step with vehicles is refused with <see cref="StepFaultCode.EngineFault"/> and Begin's detail.
    /// </exception>
    public void Reset(ReadOnlySpan<byte> canonicalState, ulong matchSalt) =>
        Reset(canonicalState, matchSalt, StateErrorContext.State);

    /// <summary>
    /// <see cref="Reset(ReadOnlySpan{byte}, ulong)"/> with the caller's error context, which both the
    /// byte-only checks and the configuration and world checks use for the error's format, base offset and
    /// field prefix: <c>StreamRunner</c> passes a stream's initial state context.
    /// </summary>
    /// <exception cref="CoreFormatException">The state is refused; the world keeps what it had.</exception>
    internal void Reset(ReadOnlySpan<byte> canonicalState, ulong matchSalt, in StateErrorContext context)
    {
        var snapshot = _vehicleStep is null
            ? StateSerializer.ReadLoaded(canonicalState, context)
            : StateSerializer.ReadLoaded(canonicalState, context, 2);
        CheckFits(snapshot, context);
        if (_vehicleStep is not null)
        {
            CheckVehicleFits(snapshot, StateSerializer.V1PartLength(canonicalState), context);
            BeginEngine(snapshot);
        }

        var characters = snapshot.Characters;
        var weapons = snapshot.Weapons;
        var projectiles = snapshot.Projectiles;
        for (var i = 0; i < characters.Count; i++)
        {
            _characters[i] = characters[i];
        }

        // Every character has weaponSlots weapons, so record order is character index × weaponSlots + slot.
        for (var w = 0; w < weapons.Count; w++)
        {
            _weapons[w] = weapons[w];
        }

        for (var j = 0; j < projectiles.Count; j++)
        {
            _projectiles[j] = projectiles[j];
        }

        var vehicles = snapshot.Vehicles;
        for (var v = 0; v < vehicles.Count; v++)
        {
            _vehicles[v] = vehicles[v];
        }

        _characterCount = characters.Count;
        _projectileCount = projectiles.Count;
        _vehicleCount = vehicles.Count;
        _nextProjectileId = snapshot.NextProjectileId;
        _step = snapshot.Step;
        MatchSalt = matchSalt;
        _inputCount = 0;
    }

    /// <summary>
    /// Computes step n = <see cref="CurrentStep"/> + 1 from <paramref name="commands"/> (ascending character
    /// index, at most one per character): stage 1 validates the commands and merges them with the
    /// characters, stages 2 to 5 step movement, weapons, hitboxes and projectiles, stage 6 canonicalises,
    /// checks, serialises and hashes the next state, and stage 7 commits it. A fault (a collision query
    /// that overflows the candidate buffer in stage 2, or a non-finite float in stage 6) commits nothing
    /// and reports hash 0 with the previous step. It allocates nothing and throws nothing for any commands.
    /// For a world with vehicles it is <see cref="Step(ReadOnlySpan{CharacterCommand}, ReadOnlySpan{VehicleCommand})"/>
    /// with no vehicle command.
    /// </summary>
    public StepReport Step(ReadOnlySpan<CharacterCommand> commands) => Step(commands, []);

    /// <summary>
    /// <see cref="Step(ReadOnlySpan{CharacterCommand})"/> with <paramref name="vehicleCommands"/> (016, ascending
    /// vehicle index, at most one per vehicle) for a world with vehicles: after 015's stages 1 to 5, unchanged,
    /// the vehicle stages V1 to V5 (<see cref="VehicleStep"/>) run, and stage 6 covers canonical state version 2.
    /// A fault at any stage, an engine fault included, commits nothing. A world without vehicles ignores the
    /// vehicle commands and steps exactly as 015's. The step length is always the configured rate's: no
    /// overload takes a measured frame time (FR-009).
    /// </summary>
    public StepReport Step(ReadOnlySpan<CharacterCommand> commands, ReadOnlySpan<VehicleCommand> vehicleCommands)
    {
        var fault = RunStages(commands, vehicleCommands);
        return fault.Code == StepFaultCode.None ? SerialiseAndCommit(unchecked(_step + 1u)) : Refused(fault);
    }

    /// <summary>
    /// <see cref="Step"/> with <paramref name="bits"/> written into one field of the next state after stage
    /// 5 (and, for a world with vehicles, after the vehicle stages V1 to V5), before stage 6 checks and
    /// serialises it: the canonicalisation and finite-check tests' way to reach stage 6 with a value no stage
    /// produces. The field is a character, weapon or projectile record field, or (016) a wheel field, named as
    /// <see cref="StateSerializer.FieldPath"/> names it: a wheel's element index is the vehicle index × 4 + the
    /// wheel, below the vehicle count × 4. A wheel's floats are the core's own state and never cross to the
    /// engine, so no engine can put a value there (contracts/engine-adapter.md#interface).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The field is not a character, weapon, projectile or wheel field of a present element.</exception>
    internal StepReport StepWithInjectedBits(ReadOnlySpan<CharacterCommand> commands, int fieldOrdinal, int elementIndex, uint bits)
    {
        CheckInjectable(fieldOrdinal, elementIndex);
        var fault = RunStages(commands, []);
        if (fault.Code != StepFaultCode.None)
        {
            return Refused(fault);
        }

        Inject(fieldOrdinal, elementIndex, bits);
        return SerialiseAndCommit(unchecked(_step + 1u));
    }

    /// <summary>
    /// The one-ulp perturbation of SC-002 (contracts/wasm-api.md#streamrunner): applies
    /// <see cref="MathF.BitIncrement"/> to the committed <c>position.x</c> of character index 0, then re-runs
    /// stage 6 on that state with the committed step's events (canonicalise, finite check, serialise, hash)
    /// and recommits it under the same step number. Later steps continue from the perturbed state. A fault
    /// (a position that becomes non-finite) commits nothing and reports hash 0 with the committed step.
    /// </summary>
    /// <exception cref="InvalidOperationException">The world has no character.</exception>
    internal StepReport PerturbFirstCharacterPositionX()
    {
        if (_characterCount == 0)
        {
            throw new InvalidOperationException("The world has no character to perturb.");
        }

        // The committed state becomes the next state, unchanged but for the one field; the event buffers
        // still hold the committed step's events, because only the next step's BeginStep empties them.
        _characters.AsSpan(0, _characterCount).CopyTo(_nextCharacters);
        _weapons.AsSpan(0, _characterCount * _weaponSlots).CopyTo(_nextWeapons);
        _projectiles.AsSpan(0, _projectileCount).CopyTo(_nextProjectiles);
        _vehicles.AsSpan(0, _vehicleCount).CopyTo(_nextVehicles);
        _nextProjectileCount = _projectileCount;
        _nextNextProjectileId = _nextProjectileId;
        ref var first = ref _nextCharacters[0];
        var position = first.Position;
        first.Position = new Vec3(MathF.BitIncrement(position.X), position.Y, position.Z);
        return SerialiseAndCommit(_step);
    }

    /// <summary>
    /// The one-ulp perturbation of a version 2 stream with vehicles (016, SC-004,
    /// specs/016-vehicle-physics-selection/contracts/vehicle-formats.md#step-record-version-2): applies
    /// <see cref="MathF.BitIncrement"/> to the committed <c>position.x</c> of vehicle index 0, then re-runs stage 6
    /// on that state with the committed step's events (recanonicalise, finite check, reserialise, and the hash;
    /// the caller hashes the version 1 part from the state) and recommits it under the same step number. Later
    /// steps continue from the perturbed state. A fault (a position that becomes non-finite) commits nothing and
    /// reports hash 0 with the committed step.
    /// </summary>
    /// <exception cref="InvalidOperationException">The world has no vehicle.</exception>
    internal StepReport PerturbFirstVehiclePositionX()
    {
        if (_vehicleCount == 0)
        {
            throw new InvalidOperationException("The world has no vehicle to perturb.");
        }

        // As PerturbFirstCharacterPositionX: the committed state becomes the next state, unchanged but for the
        // one field, and the event buffers, the vehicle stages' included, still hold the committed step's events.
        _characters.AsSpan(0, _characterCount).CopyTo(_nextCharacters);
        _weapons.AsSpan(0, _characterCount * _weaponSlots).CopyTo(_nextWeapons);
        _projectiles.AsSpan(0, _projectileCount).CopyTo(_nextProjectiles);
        _vehicles.AsSpan(0, _vehicleCount).CopyTo(_nextVehicles);
        _nextProjectileCount = _projectileCount;
        _nextNextProjectileId = _nextProjectileId;
        ref var first = ref _nextVehicles[0];
        var position = first.Position;
        first.Position = new Vec3(MathF.BitIncrement(position.X), position.Y, position.Z);
        return SerialiseAndCommit(_step);
    }

    private static int WidestBoxCandidates(CompiledConfig config, CollisionWorld collision)
    {
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(collision);
        return collision.MaxQueryCandidates((3f * config.CapsuleRadius) + (2f * config.ContactSkin));
    }

    // ---------------------------------------------------------------- the stages

    /// <summary>
    /// Stages 1 to 5, then, for a world with vehicles, V1 to V5. A stage that faults stops the step there and
    /// returns its fault. A world whose engine's <c>Begin</c> was refused faults a step with vehicles with
    /// <see cref="StepFaultCode.EngineFault"/> and Begin's detail.
    /// </summary>
    private StepFault RunStages(ReadOnlySpan<CharacterCommand> commands, ReadOnlySpan<VehicleCommand> vehicleCommands)
    {
        var fault = RunStagesOneToFive(commands);
        if (fault.Code != StepFaultCode.None || _vehicleStep is null)
        {
            return fault;
        }

        if (_vehicleCount > 0 && !_engineBegun)
        {
            return StepFault.Engine(_beginDetail);
        }

        return _vehicleStep.Run(_vehicles.AsSpan(0, _vehicleCount), _nextVehicles, vehicleCommands);
    }

    /// <summary>Stages 1 to 5. A stage that faults stops the step there and returns its fault.</summary>
    private StepFault RunStagesOneToFive(ReadOnlySpan<CharacterCommand> commands)
    {
        BeginStep();
        MergeInputs(commands);
        var fault = StepMovement();
        if (fault.Code != StepFaultCode.None)
        {
            return fault;
        }

        var step = unchecked(_step + 1u);
        StepWeapons(step);
        BuildHitboxes();
        StepProjectiles(step);
        return default;
    }

    /// <summary>Empties this step's event lists and counters, so a refused step reports only its own work.</summary>
    private void BeginStep()
    {
        _shotCount = 0;
        _spawnCount = 0;
        _hitCount = 0;
        _expiryCount = 0;
        _inputRejectionCount = 0;
        _fireBlockCount = 0;
        _movementOutcomeCount = 0;
        _subMoves = 0;
        _sweeps = 0;
        _slideCapHits = 0;
    }

    /// <summary>
    /// Stage 1: merges the ascending commands with the characters, taking at most one per character, and
    /// validates each supplied command against its character with <see cref="InputValidator.Validate"/>
    /// (the character's <c>LastSequence</c> and <c>input.weaponSlots</c>). An accepted command is the
    /// character's input, so stage 2 sets its <c>AimYaw</c>, <c>AimPitch</c> and <c>LastSequence</c> from
    /// it. A rejected command adds <c>{CharacterId, Reason}</c> to the input rejection events, in ascending
    /// character ID, and the character, like one with no command, gets the neutral input. Only the first
    /// <c>characterCount</c> commands are read, a command whose index is below the character being merged
    /// is skipped, and one whose index is past the last character is ignored.
    /// </summary>
    private void MergeInputs(ReadOnlySpan<CharacterCommand> commands)
    {
        var count = _characterCount;
        var limit = commands.Length < count ? commands.Length : count;
        var k = 0;
        for (var i = 0; i < count; i++)
        {
            while (k < limit && commands[k].CharacterIndex < i)
            {
                k++;
            }

            ref readonly var character = ref _characters[i];
            var reason = InputRejection.None;
            if (k < limit && commands[k].CharacterIndex == i)
            {
                var command = commands[k].Command;
                k++;
                reason = InputValidator.Validate(in command, character.LastSequence, _weaponSlots);
                _inputs[i] = reason == InputRejection.None ? command : Neutral(in character);
                if (reason != InputRejection.None)
                {
                    _inputRejections[_inputRejectionCount] = new InputRejectionEvent { CharacterId = character.Id, Reason = reason };
                    _inputRejectionCount++;
                }
            }
            else
            {
                _inputs[i] = Neutral(in character);
            }

            _rejections[i] = reason;
        }

        _inputCount = count;
    }

    /// <summary>No buttons, the character's aim and active slot, and its <c>LastSequence</c>.</summary>
    private static InputCommand Neutral(in CharacterState character) =>
        new(character.LastSequence, 0, 0, character.AimYaw, character.AimPitch, character.ActiveSlot);

    /// <summary>
    /// Stage 2: movement, in ascending character ID. Each next-state character is stepped by
    /// <see cref="MovementStep.Step"/> with its stage 1 input and the world's candidate buffer; a non-zero
    /// outcome adds <c>{CharacterId, Flags}</c> to the movement outcome events, and the sub-moves, sweeps and
    /// slide-cap hits are summed into the step's counters. A collision query that overflows the candidate
    /// buffer stops the stage with <see cref="StepFaultCode.QueryCapacityExceeded"/>, naming the character
    /// by its <c>id</c> field and element index, and the step commits nothing.
    /// </summary>
    private StepFault StepMovement()
    {
        var count = _characterCount;
        _characters.AsSpan(0, count).CopyTo(_nextCharacters);
        for (var i = 0; i < count; i++)
        {
            ref var character = ref _nextCharacters[i];
            var result = MovementStep.Step(ref character, in _inputs[i], Config, Collision, _candidates);
            _subMoves += result.SubMoves;
            _sweeps += result.Sweeps;
            _slideCapHits += result.SlideCapHits;
            if (result.Fault != StepFaultCode.None)
            {
                return new StepFault(result.Fault, StateSerializer.CharacterIdField, i);
            }

            if (result.Outcome != MovementOutcome.None)
            {
                _movementOutcomes[_movementOutcomeCount] = new MovementOutcomeEvent { CharacterId = character.Id, Flags = result.Outcome };
                _movementOutcomeCount++;
            }
        }

        return default;
    }

    /// <summary>
    /// Stage 3: weapons, in ascending character ID (data-model.md#world-step-order). Each character's
    /// current weapons are copied into its next-state slice and stepped by <see cref="WeaponStep.Step"/>
    /// with the world's configuration and match salt, <paramref name="step"/>, the post-movement next
    /// character and its stage 1 input. Its projectile count is the committed projectiles plus those spawned
    /// so far this step, and it writes from the next free index of the spawn scratch and the shot events, so
    /// new projectiles are in ID order and shots in ascending character ID, then firing order. A blocked
    /// trigger adds <c>{CharacterId, Reason}</c> to the fire-block events, which the report's fire-block
    /// counter counts. The fire loop's limits keep every write inside the buffers: a character fires at most
    /// <c>MaxShotsPerStep</c> shots, and never past <c>maxProjectiles</c> projectiles in all.
    /// </summary>
    private void StepWeapons(uint step)
    {
        var slots = _weaponSlots;
        _weapons.AsSpan(0, _characterCount * slots).CopyTo(_nextWeapons);
        _nextNextProjectileId = _nextProjectileId;
        for (var i = 0; i < _characterCount; i++)
        {
            ref var character = ref _nextCharacters[i];
            var fired = WeaponStep.Step(
                Config,
                MatchSalt,
                step,
                ref character,
                _nextWeapons.AsSpan(i * slots, slots),
                in _inputs[i],
                _projectileCount + _spawnCount,
                ref _nextNextProjectileId,
                _spawned.AsSpan(_spawnCount),
                _shots.AsSpan(_shotCount),
                out var block);
            _spawnCount += fired;
            _shotCount += fired;
            if (block != FireBlock.None)
            {
                _fireBlocks[_fireBlockCount] = new FireBlockEvent { CharacterId = character.Id, Reason = block };
                _fireBlockCount++;
            }
        }
    }

    /// <summary>
    /// Stage 4: each next character's ID, hitboxes and bounding sphere, from its post-movement position, aim
    /// yaw and stance, in index order.
    /// </summary>
    private void BuildHitboxes()
    {
        var layouts = Config.HitboxLayouts;
        for (var i = 0; i < _characterCount; i++)
        {
            ref readonly var character = ref _nextCharacters[i];
            _characterIds[i] = character.Id;
            _bounds[i] = HitboxBuilder.Build(
                layouts[(int)character.Stance],
                character.Position,
                character.AimYaw,
                _hitboxes.AsSpan(i * HitboxesPerCharacter, HitboxesPerCharacter));
        }
    }

    /// <summary>
    /// Stage 5: projectiles, in ascending projectile ID (data-model.md#world-step-order). The next projectile
    /// list is the committed projectiles carried forward, then stage 3's spawns, whose IDs exceed every live
    /// one, so the list is ascending. Each is stepped by <see cref="ProjectileStep.Step"/> in world step
    /// <paramref name="step"/> over the collision world and a <see cref="ProjectileTargets"/> over stage 4's
    /// hitbox scratch, so a projectile fired this step is swept from its origin in this step. A projectile
    /// that flies on is compacted in place, keeping ascending ID; one that hits adds its hit event and one
    /// that expires its expiry event, each in ascending projectile ID, and leaves the state.
    /// <c>nextProjectileId</c> is stage 3's.
    /// </summary>
    private void StepProjectiles(uint step)
    {
        _projectiles.AsSpan(0, _projectileCount).CopyTo(_nextProjectiles);
        _spawned.AsSpan(0, _spawnCount).CopyTo(_nextProjectiles.AsSpan(_projectileCount));
        var total = _projectileCount + _spawnCount;
        var characters = _characterCount;
        var targets = new ProjectileTargets(
            _characterIds.AsSpan(0, characters),
            _hitboxes.AsSpan(0, characters * HitboxesPerCharacter),
            _bounds.AsSpan(0, characters));
        var kept = 0;
        _hitCount = 0;
        _expiryCount = 0;
        for (var i = 0; i < total; i++)
        {
            var projectile = _nextProjectiles[i];
            switch (ProjectileStep.Step(ref projectile, step, Config, Collision, targets, out var hit, out var expiry))
            {
                case ProjectileOutcome.Hit:
                    _hits[_hitCount] = hit;
                    _hitCount++;
                    break;
                case ProjectileOutcome.Expired:
                    _expiries[_expiryCount] = new ExpiryEvent { ProjectileId = projectile.Id, Reason = expiry };
                    _expiryCount++;
                    break;
                default:
                    _nextProjectiles[kept] = projectile;
                    kept++;
                    break;
            }
        }

        _nextProjectileCount = kept;
    }

    /// <summary>
    /// Stage 6 canonicalises, checks and serialises the next state with its events, and hashes it; stage 7
    /// swaps the next state in and sets the step to <paramref name="step"/>: the step after the committed
    /// one, or the committed one itself when <see cref="PerturbFirstCharacterPositionX"/> recommits it. A
    /// non-finite float stops at stage 6 and commits nothing.
    /// </summary>
    private StepReport SerialiseAndCommit(uint step)
    {
        if (_vehicleStep is not null)
        {
            return SerialiseAndCommitVehicles(step, _vehicleStep);
        }

        var fault = StateSerializer.Write(
            step,
            _nextNextProjectileId,
            _weaponSlots,
            _nextCharacters.AsSpan(0, _characterCount),
            _nextWeapons.AsSpan(0, _characterCount * _weaponSlots),
            _nextProjectiles.AsSpan(0, _nextProjectileCount),
            _shots.AsSpan(0, _shotCount),
            _hits.AsSpan(0, _hitCount),
            _expiries.AsSpan(0, _expiryCount),
            _inputRejections.AsSpan(0, _inputRejectionCount),
            _fireBlocks.AsSpan(0, _fireBlockCount),
            _movementOutcomes.AsSpan(0, _movementOutcomeCount),
            _stateBuffer,
            out var length);
        if (fault.Code != StepFaultCode.None)
        {
            return Refused(fault);
        }

        var state = new ReadOnlySpan<byte>(_stateBuffer, 0, length);
        var hash = StateHash.Compute(state);

        // Stage 7: commit.
        (_characters, _nextCharacters) = (_nextCharacters, _characters);
        (_weapons, _nextWeapons) = (_nextWeapons, _weapons);
        (_projectiles, _nextProjectiles) = (_nextProjectiles, _projectiles);
        _projectileCount = _nextProjectileCount;
        _nextProjectileId = _nextNextProjectileId;
        _step = step;

        var events = new StepEvents(
            _shots.AsSpan(0, _shotCount),
            _hits.AsSpan(0, _hitCount),
            _expiries.AsSpan(0, _expiryCount),
            _inputRejections.AsSpan(0, _inputRejectionCount),
            _fireBlocks.AsSpan(0, _fireBlockCount),
            _movementOutcomes.AsSpan(0, _movementOutcomeCount));
        return new StepReport(step, default, hash, state, events, Counters());
    }

    /// <summary>
    /// Stages 6 and 7 for a world with vehicles: canonical state version 2, version 1's part from the next
    /// characters, weapons, projectiles and their events, then the next vehicles and the vehicle events, every
    /// float canonicalised and checked in layout order; then the commit, which also swaps the vehicles in.
    /// </summary>
    private StepReport SerialiseAndCommitVehicles(uint step, VehicleStep vehicleStep)
    {
        var contacts = vehicleStep.Contacts;
        var rejections = vehicleStep.Rejections;
        var fault = StateSerializer.Write(
            step,
            _nextNextProjectileId,
            _weaponSlots,
            _nextCharacters.AsSpan(0, _characterCount),
            _nextWeapons.AsSpan(0, _characterCount * _weaponSlots),
            _nextProjectiles.AsSpan(0, _nextProjectileCount),
            _shots.AsSpan(0, _shotCount),
            _hits.AsSpan(0, _hitCount),
            _expiries.AsSpan(0, _expiryCount),
            _inputRejections.AsSpan(0, _inputRejectionCount),
            _fireBlocks.AsSpan(0, _fireBlockCount),
            _movementOutcomes.AsSpan(0, _movementOutcomeCount),
            _nextVehicles.AsSpan(0, _vehicleCount),
            contacts,
            rejections,
            _stateBuffer,
            out var length,
            out _);
        if (fault.Code != StepFaultCode.None)
        {
            return Refused(fault);
        }

        var state = new ReadOnlySpan<byte>(_stateBuffer, 0, length);
        var hash = StateHash.Compute(state);

        // Stage 7: commit.
        (_characters, _nextCharacters) = (_nextCharacters, _characters);
        (_weapons, _nextWeapons) = (_nextWeapons, _weapons);
        (_projectiles, _nextProjectiles) = (_nextProjectiles, _projectiles);
        (_vehicles, _nextVehicles) = (_nextVehicles, _vehicles);
        _projectileCount = _nextProjectileCount;
        _nextProjectileId = _nextNextProjectileId;
        _step = step;

        var events = new StepEvents(
            _shots.AsSpan(0, _shotCount),
            _hits.AsSpan(0, _hitCount),
            _expiries.AsSpan(0, _expiryCount),
            _inputRejections.AsSpan(0, _inputRejectionCount),
            _fireBlocks.AsSpan(0, _fireBlockCount),
            _movementOutcomes.AsSpan(0, _movementOutcomeCount),
            contacts,
            rejections);
        return new StepReport(step, default, hash, state, events, Counters());
    }

    /// <summary>A refused step's report: the previous step number, the fault, hash 0, no state and no events.</summary>
    private StepReport Refused(StepFault fault) =>
        new(_step, fault, 0, ReadOnlySpan<byte>.Empty, default, Counters());

    /// <summary>The work this step did so far: stage 2's sums and stage 3's fire blocks.</summary>
    private StepCounters Counters() => new()
    {
        SubMoves = _subMoves,
        Sweeps = _sweeps,
        SlideCapHits = _slideCapHits,
        FireBlocks = _fireBlockCount,
    };

    // ---------------------------------------------------------------- the configuration and world checks

    /// <summary>
    /// The checks of contracts/state-serialization.md#loading-a-state that need the compiled configuration
    /// and the collision world, in layout order: the counts against the maxima; then each character's
    /// position inside the playable area, its ground normal (grounded: y ≥ <c>CosSlopeLimit</c>; airborne:
    /// exactly (0, 1, 0)), its <c>weaponCount</c> against <c>input.weaponSlots</c>, and each weapon (a
    /// holstered weapon is Ready or Overheated, <c>phaseSteps</c> in its phase's range,
    /// 0 ≤ <c>fireWait</c> &lt; <c>ShotCost</c>, <c>magazine</c> ≤ <c>magazineSize</c>, <c>heat</c> below
    /// the overheat threshold, plus one shot's heat while Overheated, and the recoil bounds); then each
    /// projectile's class.
    /// </summary>
    private void CheckFits(StateSnapshot snapshot, in StateErrorContext context)
    {
        var characters = snapshot.Characters;
        var weapons = snapshot.Weapons;
        var projectiles = snapshot.Projectiles;
        if (characters.Count > Config.MaxCharacters)
        {
            throw Refusal(context, FormatErrorCode.Oversized, StateSerializer.CharacterCountField, 0, 4, Text($"{characters.Count} is above world.maxCharacters {Config.MaxCharacters}"));
        }

        if (projectiles.Count > Config.MaxProjectiles)
        {
            throw Refusal(context, FormatErrorCode.Oversized, StateSerializer.ProjectileCountField, 0, 6, Text($"{projectiles.Count} is above world.maxProjectiles {Config.MaxProjectiles}"));
        }

        var heightfield = Collision.Heightfield;
        var offset = StateSerializer.HeaderLength;
        var weapon = 0;
        for (var i = 0; i < characters.Count; i++)
        {
            var character = characters[i];
            var position = character.Position;
            if (position.X < heightfield.MinX || position.X > heightfield.MaxX)
            {
                throw OutsideArea(context, StateSerializer.PositionXField, i, offset + 4, position.X, heightfield.MinX, heightfield.MaxX);
            }

            if (position.Z < heightfield.MinZ || position.Z > heightfield.MaxZ)
            {
                throw OutsideArea(context, StateSerializer.PositionXField + 2, i, offset + 12, position.Z, heightfield.MinZ, heightfield.MaxZ);
            }

            var normal = character.GroundNormal;
            if ((character.Flags & CharacterFlags.Grounded) != 0)
            {
                if (normal.Y < Config.CosSlopeLimit)
                {
                    throw Refusal(context, FormatErrorCode.OutOfRange, StateSerializer.GroundNormalXField + 1, i, offset + 32, Text($"{normal.Y} is below CosSlopeLimit {Config.CosSlopeLimit}, so the ground is not walkable"));
                }
            }
            else if (normal.X != 0f || normal.Y != 1f || normal.Z != 0f)
            {
                throw Refusal(context, FormatErrorCode.Inconsistent, StateSerializer.GroundNormalXField, i, offset + 28, Text($"an airborne character's ground normal is {normal}, not (0, 1, 0)"));
            }

            if (character.WeaponCount != _weaponSlots)
            {
                throw Refusal(context, FormatErrorCode.Inconsistent, StateSerializer.WeaponCountField, i, offset + 51, Text($"{character.WeaponCount} is not input.weaponSlots {_weaponSlots}"));
            }

            var record = offset + StateSerializer.CharacterFixedLength;
            for (var s = 0; s < _weaponSlots; s++)
            {
                CheckWeapon(weapons[weapon], Config.Weapons[s], s != character.ActiveSlot, (i * WeaponPathStride) + s, record, context);
                weapon++;
                record += StateSerializer.WeaponLength;
            }

            offset = record;
        }

        for (var j = 0; j < projectiles.Count; j++)
        {
            var projectileClass = projectiles[j].Class;
            if (projectileClass >= Config.ProjectileClassCount)
            {
                throw Refusal(context, FormatErrorCode.OutOfRange, StateSerializer.ClassField, j, offset + 8, Text($"{projectileClass} is not below the {Config.ProjectileClassCount} projectile classes"));
            }

            offset += StateSerializer.ProjectileLength;
        }
    }

    /// <summary>
    /// The vehicle part's checks of contracts/vehicle-formats.md#canonicalisation-hashes-and-loading that need the
    /// vehicle configuration and the collision world, in layout order (016): <c>vehicleCount</c> against
    /// <c>vehicles.maxVehicles</c> (<c>Oversized</c>); then each vehicle's position inside the playable area, x
    /// then z, and each wheel's <c>steeringAngle</c> within ±<c>MaxSteerAngle</c> (0 on the rear wheels) and its
    /// <c>compression</c> at most <c>suspensionTravel</c> (<c>OutOfRange</c>). <paramref name="v1PartLength"/> is P,
    /// where the vehicle part starts.
    /// </summary>
    private void CheckVehicleFits(StateSnapshot snapshot, int v1PartLength, in StateErrorContext context)
    {
        var vehicleConfig = VehicleConfig!;
        var vehicles = snapshot.Vehicles;
        if (vehicles.Count > vehicleConfig.MaxVehicles)
        {
            throw Refusal(context, FormatErrorCode.Oversized, StateSerializer.VehicleCountField, 0, v1PartLength, Text($"{vehicles.Count} is above vehicles.maxVehicles {vehicleConfig.MaxVehicles}"));
        }

        var heightfield = Collision.Heightfield;
        var maxSteer = vehicleConfig.MaxSteerAngle;
        var travel = vehicleConfig.SuspensionTravel;
        for (var v = 0; v < vehicles.Count; v++)
        {
            var vehicle = vehicles[v];
            var record = v1PartLength + 2 + (StateSerializer.VehicleLength * v);
            var position = vehicle.Position;
            if (position.X < heightfield.MinX || position.X > heightfield.MaxX)
            {
                throw OutsideArea(context, StateSerializer.VehiclePositionXField, v, record + 4, position.X, heightfield.MinX, heightfield.MaxX);
            }

            if (position.Z < heightfield.MinZ || position.Z > heightfield.MaxZ)
            {
                throw OutsideArea(context, StateSerializer.VehiclePositionXField + 2, v, record + 12, position.Z, heightfield.MinZ, heightfield.MaxZ);
            }

            var wheels = vehicle.Wheels;
            for (var w = 0; w < VehicleWheels.WheelCount; w++)
            {
                var wheel = wheels[w];
                var element = (v * VehicleWheels.WheelCount) + w;
                var wheelRecord = record + StateSerializer.VehicleWheelsOffset + (StateSerializer.WheelLength * w);
                // A rear wheel's range is [0, 0]: its lower bound is +0, not the −0 that negating 0 gives, so the
                // refusal's message names [0, 0].
                var lower = w < 2 ? -maxSteer : 0f;
                var upper = w < 2 ? maxSteer : 0f;
                if (wheel.SteeringAngle < lower || wheel.SteeringAngle > upper)
                {
                    throw OutsideArea(context, StateSerializer.SteeringAngleField, element, wheelRecord, wheel.SteeringAngle, lower, upper);
                }

                if (wheel.Compression > travel)
                {
                    throw OutsideArea(context, StateSerializer.CompressionField, element, wheelRecord + 8, wheel.Compression, 0f, travel);
                }
            }
        }
    }

    /// <summary>
    /// Calls the engine's <c>Begin</c> with the loaded vehicles' IDs, ascending. A refusal leaves the world as it
    /// was, except that a step with vehicles then faults with <see cref="StepFaultCode.EngineFault"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">Begin did not return <see cref="EngineResultCode.Ok"/>.</exception>
    private void BeginEngine(StateSnapshot snapshot)
    {
        var vehicles = snapshot.Vehicles;
        for (var v = 0; v < vehicles.Count; v++)
        {
            _vehicleIds[v] = vehicles[v].Id;
        }

        _engineBegun = false;
        var engine = Engine!;
        var begin = engine.Begin(_vehicleIds.AsSpan(0, vehicles.Count));
        if (begin.Code != EngineResultCode.Ok)
        {
            _beginDetail = begin.EngineDetail;
            throw new InvalidOperationException(FormattableString.Invariant(
                $"Engine {engine.Identity.Engine} {engine.Identity.Release} refused Begin with {begin.Code}, detail {begin.EngineDetail}."));
        }

        _engineBegun = true;
    }

    /// <summary>
    /// The weapon record's rules, in layout order: phase (a holstered weapon is Ready or Overheated),
    /// phaseSteps (the range its phase allows, <see cref="PhaseStepsRange"/>), fireWait, magazine, heat
    /// (the limit its phase allows, <see cref="HeatLimit"/>), recoilPitch and recoilYaw.
    /// </summary>
    private void CheckWeapon(WeaponState state, CompiledWeapon weapon, bool holstered, int index, int offset, in StateErrorContext context)
    {
        if (holstered && state.Phase is not (WeaponPhase.Ready or WeaponPhase.Overheated))
        {
            throw Refusal(context, FormatErrorCode.Inconsistent, StateSerializer.PhaseField, index, offset, Text($"a holstered weapon is Ready or Overheated, not {state.Phase}"));
        }

        var (minSteps, maxSteps) = PhaseStepsRange(state.Phase, holstered, weapon);
        if (state.PhaseSteps < minSteps || state.PhaseSteps > maxSteps)
        {
            var which = holstered ? "a holstered" : "an active";
            throw Refusal(context, FormatErrorCode.OutOfRange, StateSerializer.PhaseStepsField, index, offset + 2, Text($"{state.PhaseSteps} is outside [{minSteps}, {maxSteps}] for {which} {state.Phase} weapon"));
        }

        if (state.FireWait < 0 || state.FireWait >= Config.ShotCost)
        {
            throw Refusal(context, FormatErrorCode.OutOfRange, StateSerializer.FireWaitField, index, offset + 4, Text($"{state.FireWait} is outside [0, {Config.ShotCost - 1}]"));
        }

        if (state.Magazine > weapon.MagazineSize)
        {
            throw Refusal(context, FormatErrorCode.OutOfRange, StateSerializer.MagazineField, index, offset + 12, Text($"{state.Magazine} is above magazineSize {weapon.MagazineSize}"));
        }

        var heatLimit = HeatLimit(state.Phase, weapon);
        if (state.Heat >= heatLimit)
        {
            var which = holstered ? "a holstered" : "an active";
            var limit = state.Phase == WeaponPhase.Overheated ? "the overheat threshold plus one shot's heat" : "the overheat threshold";
            throw Refusal(context, FormatErrorCode.OutOfRange, StateSerializer.HeatField, index, offset + 16, Text($"{state.Heat} is not below {limit}, {heatLimit}, for {which} {state.Phase} weapon"));
        }

        if (state.RecoilPitch < 0 || state.RecoilPitch > weapon.RecoilMaxPitchUnits)
        {
            throw Refusal(context, FormatErrorCode.OutOfRange, StateSerializer.RecoilPitchField, index, offset + 22, Text($"{state.RecoilPitch} is outside [0, {weapon.RecoilMaxPitchUnits}]"));
        }

        if (state.RecoilYaw < -weapon.RecoilMaxYawUnits || state.RecoilYaw > weapon.RecoilMaxYawUnits)
        {
            throw Refusal(context, FormatErrorCode.OutOfRange, StateSerializer.RecoilYawField, index, offset + 26, Text($"{state.RecoilYaw} is outside [{-weapon.RecoilMaxYawUnits}, {weapon.RecoilMaxYawUnits}]"));
        }
    }

    /// <summary>
    /// The <c>phaseSteps</c> a committed state can hold in each phase (data-model.md#weapon-phases): 0 in
    /// Ready and Firing; [1, <c>EquipSteps</c>] in Switching and [1, <c>ReloadSteps</c>] in Reloading,
    /// because reaching 0 completes them and a duration of 0 completes at entry; [0, <c>EquipSteps</c>]
    /// for the active weapon while Overheated (the equip time still owed); and 0 for a holstered
    /// Overheated weapon, because switching away clears it and only the active weapon counts down.
    /// </summary>
    private static (int Min, int Max) PhaseStepsRange(WeaponPhase phase, bool holstered, CompiledWeapon weapon) => phase switch
    {
        WeaponPhase.Switching => (1, weapon.EquipSteps),
        WeaponPhase.Reloading => (1, weapon.ReloadSteps),
        WeaponPhase.Overheated => (0, holstered ? 0 : weapon.EquipSteps),
        _ => (0, 0),
    };

    /// <summary>
    /// The <c>heat</c> a committed state can hold in each phase (data-model.md#weaponstate): below
    /// <c>OverheatThresholdScaled + HeatPerShotScaled</c> while Overheated, because the shot that reaches
    /// the threshold adds at most one shot's heat; and below <c>OverheatThresholdScaled</c> in every other
    /// phase, because a shot reaching the threshold makes the weapon Overheated, and Overheated exits only
    /// at <c>HeatRecoveryScaled</c>, below the threshold (R12). Refusing a weapon outside Overheated at the
    /// threshold keeps the rule closed under the step: such a weapon would fire once more and commit heat
    /// at the Overheated limit, which this check refuses. Both terms are at most 6 × 10⁸
    /// (contracts/config-rules.md), so the sum fits in a uint.
    /// </summary>
    private static uint HeatLimit(WeaponPhase phase, CompiledWeapon weapon) => phase == WeaponPhase.Overheated
        ? weapon.OverheatThresholdScaled + weapon.HeatPerShotScaled
        : weapon.OverheatThresholdScaled;

    private static CoreFormatException OutsideArea(in StateErrorContext context, int ordinal, int index, int offset, float value, float min, float max) =>
        new(new FormatError(
            context.Format,
            FormatErrorCode.OutOfRange,
            context.BaseOffset + offset,
            context.FieldPrefix + StateSerializer.FieldPath(ordinal, index),
            FormatDetail.OutOfRangeFloat,
            BitConverter.SingleToUInt32Bits(value),
            BitConverter.SingleToUInt32Bits(min),
            BitConverter.SingleToUInt32Bits(max)));

    private static CoreFormatException Refusal(in StateErrorContext context, FormatErrorCode code, int ordinal, int index, int offset, string detail) =>
        new(new FormatError(context.Format, code, context.BaseOffset + offset, context.FieldPrefix + StateSerializer.FieldPath(ordinal, index), detail));

    private static string Text(FormattableString text) => FormattableString.Invariant(text);

    // ---------------------------------------------------------------- field injection (tests only)

    private void CheckInjectable(int fieldOrdinal, int elementIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(fieldOrdinal);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(fieldOrdinal, StateSerializer.Layout.Length);
        ArgumentOutOfRangeException.ThrowIfNegative(elementIndex);
        switch (StateSerializer.Layout[fieldOrdinal].Record)
        {
            case StateRecordKind.Character:
                ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(elementIndex, _characterCount);
                break;
            case StateRecordKind.Weapon:
                ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(elementIndex / WeaponPathStride, _characterCount);
                ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(elementIndex % WeaponPathStride, _weaponSlots);
                break;
            case StateRecordKind.Projectile:
                ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(elementIndex, _projectileCount);
                break;
            case StateRecordKind.Wheel:
                ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(elementIndex, _vehicleCount * VehicleWheels.WheelCount);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(fieldOrdinal), fieldOrdinal, "Only character, weapon, projectile and wheel fields can be injected.");
        }
    }

    private void Inject(int fieldOrdinal, int elementIndex, uint bits)
    {
        switch (StateSerializer.Layout[fieldOrdinal].Record)
        {
            case StateRecordKind.Character:
                InjectCharacter(ref _nextCharacters[elementIndex], fieldOrdinal, bits);
                break;
            case StateRecordKind.Weapon:
                var flat = ((elementIndex / WeaponPathStride) * _weaponSlots) + (elementIndex % WeaponPathStride);
                InjectWeapon(ref _nextWeapons[flat], fieldOrdinal, bits);
                break;
            case StateRecordKind.Projectile:
                InjectProjectile(ref _nextProjectiles[elementIndex], fieldOrdinal, bits);
                break;
            default:
                InjectWheel(ref _nextVehicles[elementIndex / VehicleWheels.WheelCount], elementIndex % VehicleWheels.WheelCount, fieldOrdinal, bits);
                break;
        }
    }

    private static void InjectCharacter(ref CharacterState c, int ordinal, uint bits)
    {
        switch (ordinal)
        {
            case StateSerializer.CharacterIdField:
                c.Id = bits;
                break;
            case >= StateSerializer.PositionXField and < StateSerializer.VelocityXField:
                c.Position = WithComponent(c.Position, ordinal - StateSerializer.PositionXField, bits);
                break;
            case >= StateSerializer.VelocityXField and < StateSerializer.GroundNormalXField:
                c.Velocity = WithComponent(c.Velocity, ordinal - StateSerializer.VelocityXField, bits);
                break;
            case >= StateSerializer.GroundNormalXField and < StateSerializer.AimYawField:
                c.GroundNormal = WithComponent(c.GroundNormal, ordinal - StateSerializer.GroundNormalXField, bits);
                break;
            case StateSerializer.AimYawField:
                c.AimYaw = (ushort)bits;
                break;
            case StateSerializer.AimPitchField:
                c.AimPitch = (short)(ushort)bits;
                break;
            case StateSerializer.StanceField:
                c.Stance = (Stance)(byte)bits;
                break;
            case StateSerializer.CharacterFlagsField:
                c.Flags = (CharacterFlags)(byte)bits;
                break;
            case StateSerializer.LastSequenceField:
                c.LastSequence = bits;
                break;
            case StateSerializer.ActiveSlotField:
                c.ActiveSlot = (byte)bits;
                break;
            default:
                c.WeaponCount = (byte)bits;
                break;
        }
    }

    private static void InjectWeapon(ref WeaponState w, int ordinal, uint bits)
    {
        switch (ordinal)
        {
            case StateSerializer.PhaseField:
                w.Phase = (WeaponPhase)(byte)bits;
                break;
            case StateSerializer.WeaponFlagsField:
                w.Flags = (WeaponFlags)(byte)bits;
                break;
            case StateSerializer.PhaseStepsField:
                w.PhaseSteps = (ushort)bits;
                break;
            case StateSerializer.FireWaitField:
                w.FireWait = unchecked((int)bits);
                break;
            case StateSerializer.ShotCounterField:
                w.ShotCounter = bits;
                break;
            case StateSerializer.MagazineField:
                w.Magazine = (ushort)bits;
                break;
            case StateSerializer.ReserveField:
                w.Reserve = (ushort)bits;
                break;
            case StateSerializer.HeatField:
                w.Heat = bits;
                break;
            case StateSerializer.StepsSinceShotField:
                w.StepsSinceShot = (ushort)bits;
                break;
            case StateSerializer.RecoilPitchField:
                w.RecoilPitch = unchecked((int)bits);
                break;
            default:
                w.RecoilYaw = unchecked((int)bits);
                break;
        }
    }

    private static void InjectProjectile(ref Projectile p, int ordinal, uint bits)
    {
        switch (ordinal)
        {
            case StateSerializer.ProjectileIdField:
                p.Id = bits;
                break;
            case StateSerializer.OwnerIdField:
                p.OwnerId = bits;
                break;
            case StateSerializer.ClassField:
                p.Class = (byte)bits;
                break;
            case StateSerializer.LaunchStepField:
                p.LaunchStep = bits;
                break;
            case >= StateSerializer.OriginXField and < StateSerializer.LaunchVelocityXField:
                p.Origin = WithComponent(p.Origin, ordinal - StateSerializer.OriginXField, bits);
                break;
            case >= StateSerializer.LaunchVelocityXField and < StateSerializer.ProjectilePositionXField:
                p.LaunchVelocity = WithComponent(p.LaunchVelocity, ordinal - StateSerializer.LaunchVelocityXField, bits);
                break;
            default:
                p.Position = WithComponent(p.Position, ordinal - StateSerializer.ProjectilePositionXField, bits);
                break;
        }
    }

    /// <summary>Writes <paramref name="bits"/> into one field of wheel <paramref name="wheel"/> (0 to 3) of <paramref name="vehicle"/>.</summary>
    private static void InjectWheel(ref VehicleState vehicle, int wheel, int ordinal, uint bits)
    {
        var wheels = vehicle.Wheels;
        var state = wheels[wheel];
        switch (ordinal)
        {
            case StateSerializer.SteeringAngleField:
                state.SteeringAngle = BitConverter.UInt32BitsToSingle(bits);
                break;
            case StateSerializer.SpinField:
                state.Spin = BitConverter.UInt32BitsToSingle(bits);
                break;
            case StateSerializer.CompressionField:
                state.Compression = BitConverter.UInt32BitsToSingle(bits);
                break;
            default:
                state.Contact = (byte)bits;
                break;
        }

        wheels[wheel] = state;
        vehicle.Wheels = wheels;
    }

    /// <summary>The vector with component <paramref name="axis"/> (0 x, 1 y, 2 z) replaced by the float with <paramref name="bits"/>.</summary>
    private static Vec3 WithComponent(Vec3 vector, int axis, uint bits)
    {
        var value = BitConverter.UInt32BitsToSingle(bits);
        return axis switch
        {
            0 => new Vec3(value, vector.Y, vector.Z),
            1 => new Vec3(vector.X, value, vector.Z),
            _ => new Vec3(vector.X, vector.Y, value),
        };
    }
}
