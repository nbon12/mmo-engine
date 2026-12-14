using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Server;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Rapier;

namespace MmoEngine.SimCore.Vehicles.Tests.FitCheck;

/// <summary>
/// Rapier's C# adapter over the shared byte ABI (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#native-abi,
/// #engine-settings; research.md R12, R13, R28; tasks.md T117): the adapter is committed and covered while Rapier's shim
/// is not built, so these tests drive <see cref="RapierEngine"/> through a fake of the adapter's own binding interface,
/// <c>MmoEngine.SimCore.Vehicles.Rapier.IVehicleEngineCalls</c>, and hold its marshalling to the contract byte for byte:
/// the load payload with the engine settings of Rapier's table, the settings equal to the committed pin file, 56-byte body
/// records whose floats cross as raw bits, the negative returns mapped to engine results, the binding the factory is given
/// as the only one it calls, and a shim of another identity refused at load.
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contracts, settled here (tasks.md T117, T118), in
/// <c>MmoEngine.SimCore.Vehicles.Rapier</c>: <c>IVehicleEngineCalls</c> with the contract's five members
/// (<c>int AbiVersion()</c>, <c>int Identity(Span&lt;byte&gt; output)</c>, and <c>Load</c>, <c>Begin</c> and <c>Step</c>,
/// each <c>int (ReadOnlySpan&lt;byte&gt; input, Span&lt;byte&gt; output)</c>); <c>RapierEngineFactory(IVehicleEngineCalls
/// calls, EngineIdentity identity)</c>, whose <c>Create()</c> returns a <see cref="RapierEngine"/>;
/// <c>RapierSettings.Rows</c>, the table's rows as an <c>IReadOnlyList&lt;(ushort Id, string Member, uint Bits)&gt;</c> in
/// ascending ID, <c>Member</c> the row's pin-file member and <c>Bits</c> its pinned value's <c>u32</c> encoding; and
/// <c>RapierSettings.NativeIdentity</c>, the shim identity string the adapter accepts, equal to the committed
/// <c>simcore/vehicles/engines/rapier.json</c>'s <c>nativeIdentity</c> member and starting with <c>rapier 0.36.1</c>,
/// as <c>jolt.json</c>'s starts with <c>jolt v5.7.0</c>. The adapter holds it as a constant for the reason it holds the
/// settings: the browser host has no pin file to read (contracts/engine-adapter.md#engine-settings).
/// </para>
/// <para>
/// The adapter's own rules these tests pin (contracts/engine-adapter.md#native-abi): a negative return from
/// <c>veh_load</c> or <c>veh_begin</c> is <see cref="EngineResultCode.LoadRefused"/> and one from <c>veh_step</c> is
/// <see cref="EngineResultCode.Faulted"/>, each with the returned code as <see cref="EngineResult.EngineDetail"/>, except
/// <c>veh_step</c>'s −4 (engine fault), whose detail is the <c>i32 engineCode</c> the shim wrote at the start of
/// <c>out</c>. Before its first load payload crosses, the adapter checks the shim as Jolt's checks its own against the
/// pin file's <c>nativeIdentity</c> (contracts/engine-adapter.md#native-abi, Server binding; Rapier's adapter "has the
/// same shape"): <c>veh_abi_version()</c> must be 1 and <c>veh_identity</c> must return exactly
/// <c>RapierSettings.NativeIdentity</c>, its length and every byte, compared ordinally. Any other shim is
/// <see cref="EngineResultCode.LoadRefused"/> and no payload reaches it.
/// </para>
/// <para>
/// The fake answers as the shim does: it records every call with a copy of its input, writes a UTF-8 message into
/// <c>out</c> with a negative return, and, unless a test scripts its step, checks a step's count and IDs against the last
/// <c>Begin</c> (−2 when they differ), refuses an <c>out</c> too small (−3), and otherwise writes back
/// <c>u32 count</c> and the records it was given, or the records a test sets. The vehicle configuration is the committed
/// <c>simcore/vehicles/config/default.json</c>, compiled at 30 Hz, read-only.
/// </para>
/// </remarks>
public sealed class RapierEngineTests
{
    /// <summary>The release Rapier's pin file pins (research R12).</summary>
    private const string Release = "0.36.1";

    private const ulong Fingerprint = 0x0123456789abcdefUL;

    /// <summary>Another engine's shim identity, Jolt's (contracts/engine-adapter.md#engine-identity).</summary>
    private const string JoltNativeIdentity = "jolt v5.7.0 cpd=1 blue=1 fpcontract=off obj16 emmalloc";

    private const int StepRateHz = 30;

    /// <summary>The header: <c>"VEHL"</c>, <c>u16</c> version, <c>u16</c> reserved.</summary>
    private const int HeaderLength = 8;

    /// <summary>The vehicle block: <c>u32 maxVehicles</c> and ten <c>f32</c>.</summary>
    private const int VehicleBlockLength = 44;

    /// <summary>One settings entry: <c>u16 id</c>, <c>u32 bits</c>.</summary>
    private const int SettingEntryLength = 6;

    /// <summary>One triangle: nine <c>f32</c> and a <c>u8</c> kind.</summary>
    private const int TriangleLength = 37;

    /// <summary>One body record: <c>u32 id</c> and 13 <c>f32</c> as raw bits.</summary>
    private const int BodyRecordLength = 56;

    /// <summary>A body record's <c>u32</c> words: the ID and the 13 floats.</summary>
    private const int BodyWords = 14;

    /// <summary><c>veh_step</c>'s engine fault, after which <c>out</c> holds <c>i32 engineCode</c>.</summary>
    private const int EngineFaultReturn = -4;

    /// <summary>The substep length every step test passes, about 1/120 s, as its bits.</summary>
    private const uint SubstepBits = 0x3C088889u;

    private static readonly EngineIdentity Identity = new(EngineCode.Rapier, Release, Fingerprint);

    private static readonly EngineResult Ok = new(EngineResultCode.Ok, 0);

    /// <summary>
    /// Rapier's table (contracts/engine-adapter.md#engine-settings): ID, pin-file member, type and the pinned value's
    /// <c>bits</c>.
    /// </summary>
    private static readonly (ushort Id, string Member, string Type, uint Bits)[] Table =
    [
        (1, "numSolverIterations", "u32", 0x00000004u),
        (2, "maxCcdSubsteps", "u32", 0x00000001u),
        (3, "ccdEnabled", "bool", 0x00000001u),
        (4, "canSleep", "bool", 0x00000000u),
        (5, "frictionCombineRule", "enum", 0x00000000u),
    ];

    /// <summary>Row 5's enum, by the number the table gives each value (not Rapier's own).</summary>
    private static readonly string[] FrictionCombineRules = ["Average", "Min", "Multiply", "Max"];

    /// <summary>
    /// The bodies the step tests send, as their <c>u32</c> words: ID, position x, y, z, orientation x, y, z, w, linear
    /// velocity x, y, z, angular velocity x, y, z. Quiet NaNs with payloads, a signalling NaN, −0, infinities, a
    /// subnormal and the largest finite float sit beside ordinary values, so any conversion of a float shows.
    /// </summary>
    private static readonly uint[][] BodiesIn =
    [
        [3u, 0x42C80000u, 0x80000000u, 0x41E00000u, 0x00000000u, 0x80000000u, 0x00000000u, 0x3F800000u, 0x7FC00001u, 0x00000001u, 0xC1200000u, 0xFFC12345u, 0x7F800001u, 0x7F7FFFFFu],
        [9u, 0x7F800000u, 0xFF800000u, 0x3DCCCCCDu, 0x3F3504F3u, 0x00000000u, 0x00000000u, 0x3F3504F3u, 0x7FFFFFFFu, 0x80000001u, 0x40490FDBu, 0x00800000u, 0xFF7FFFFFu, 0x80000000u],
    ];

    /// <summary>The bodies the fake writes back for <see cref="BodiesIn"/>: other bits, the same IDs.</summary>
    private static readonly uint[][] BodiesOut =
    [
        [3u, 0x7FC0BEEFu, 0x80000000u, 0x41E00001u, 0x80000000u, 0x7F800001u, 0x00000002u, 0x3F7FFFFFu, 0xFFFFFFFFu, 0x007FFFFFu, 0xC1200001u, 0x80000000u, 0x00000000u, 0x7FA00000u],
        [9u, 0x3F800000u, 0xFFC00000u, 0x80000000u, 0x3F3504F2u, 0x80000001u, 0x7F800000u, 0x3F3504F4u, 0x00000000u, 0x7FC00002u, 0x40490FDAu, 0xFF800000u, 0x7F7FFFFEu, 0x80800000u],
    ];

    /// <summary>
    /// Rows <c>(the call, its negative return, the i32 engineCode the shim writes for −4, the expected code, the expected
    /// detail)</c>. The rows named <c>step-…-from-begin</c> script nothing: the fake answers −2 as the shim does when the
    /// step's count or IDs differ from <c>Begin</c>'s.
    /// </summary>
    public static TheoryData<string, int, int, EngineResultCode, int> NegativeReturns => new()
    {
        { "load", -1, 0, EngineResultCode.LoadRefused, -1 },
        { "load", -2, 0, EngineResultCode.LoadRefused, -2 },
        { "load", -3, 0, EngineResultCode.LoadRefused, -3 },
        { "begin", -1, 0, EngineResultCode.LoadRefused, -1 },
        { "begin", -2, 0, EngineResultCode.LoadRefused, -2 },
        { "step", -1, 0, EngineResultCode.Faulted, -1 },
        { "step", -2, 0, EngineResultCode.Faulted, -2 },
        { "step", -3, 0, EngineResultCode.Faulted, -3 },
        { "step", EngineFaultReturn, 7031, EngineResultCode.Faulted, 7031 },
        { "step", EngineFaultReturn, -12, EngineResultCode.Faulted, -12 },
        { "step-ids-differ-from-begin", 0, 0, EngineResultCode.Faulted, -2 },
        { "step-count-differs-from-begin", 0, 0, EngineResultCode.Faulted, -2 },
    };

    /// <summary>
    /// Rows <c>(name, the shim's ABI version, whether the adapter loads it, the refusal's detail)</c>; the test derives the
    /// shim's identity string from the pin file's <c>nativeIdentity</c> by the row's name. The ABI version is checked
    /// first, so a shim of another ABI version is refused for it whatever its identity.
    /// </summary>
    public static TheoryData<string, int, bool, int> NativeIdentities => new()
    {
        { "pinned", 1, true, 0 },
        { "pinned-and-a-flag", 1, false, RapierEngine.NativeIdentityDetail },
        { "pinned-less-its-last-byte", 1, false, RapierEngine.NativeIdentityDetail },
        { "pinned-and-4-KiB", 1, false, RapierEngine.NativeIdentityDetail },
        { "pinned-upper-case", 1, false, RapierEngine.NativeIdentityDetail },
        { "other-release", 1, false, RapierEngine.NativeIdentityDetail },
        { "other-engine", 1, false, RapierEngine.NativeIdentityDetail },
        { "empty", 1, false, RapierEngine.NativeIdentityDetail },
        { "abi-version-2", 2, false, RapierEngine.AbiVersionDetail },
        { "abi-version-0", 0, false, RapierEngine.AbiVersionDetail },
    };

    /// <summary>
    /// Rows <c>(the adapter's own refusal, the expected detail)</c>: a step with no successful load before it
    /// (<see cref="RapierEngine.NotLoadedDetail"/>), bodies the step buffers cannot carry
    /// (<see cref="RapierEngine.BodiesDetail"/>), and a reply that is not one record per body sent with the same IDs
    /// (<see cref="RapierEngine.ReplyDetail"/>).
    /// </summary>
    public static TheoryData<string, int> AdapterRefusals => new()
    {
        { "step-before-any-load", RapierEngine.NotLoadedDetail },
        { "step-after-a-refused-reload", RapierEngine.NotLoadedDetail },
        { "step-after-an-identity-refusal", RapierEngine.NotLoadedDetail },
        { "more-bodies-than-max-vehicles", RapierEngine.BodiesDetail },
        { "bodies-out-shorter", RapierEngine.BodiesDetail },
        { "bodies-out-longer", RapierEngine.BodiesDetail },
        { "reply-second-id-other", RapierEngine.ReplyDetail },
        { "reply-ids-swapped", RapierEngine.ReplyDetail },
        { "reply-count-one-less", RapierEngine.ReplyDetail },
        { "reply-one-record-short", RapierEngine.ReplyDetail },
        { "reply-one-byte-short", RapierEngine.ReplyDetail },
        { "reply-empty", RapierEngine.ReplyDetail },
    };

    /// <summary>
    /// contracts/engine-adapter.md#native-abi, Load payload. Given a fake binding and three triangles whose vertices hold
    /// −0, a subnormal and ordinary values, When the engine loads them with the committed configuration, Then the one
    /// <c>veh_load</c> input is exactly: <c>"VEHL"</c>, <c>u16</c> version 1, <c>u16</c> reserved 0; the vehicle block
    /// (<c>u32 maxVehicles</c>, then <c>f32</c> gravity, mass, the three inertia diagonals, the three half-extents,
    /// <c>chassisOffsetY</c> and <c>chassisFriction</c>, each the compiled configuration's bits); <c>u16 count</c> 5 and the
    /// entries <c>{1, 0x00000004}</c>, <c>{2, 0x00000001}</c>, <c>{3, 0x00000001}</c>, <c>{4, 0x00000000}</c>,
    /// <c>{5, 0x00000000}</c> in ascending ID; <c>u32 triangleCount</c> 3; and each triangle as its nine vertex
    /// components' bits and a <c>u8</c> kind, little-endian with no padding. The load returns Ok.
    /// </summary>
    [Fact]
    public void LoadPayloadMatchesTheAbi()
    {
        var fake = new FakeCalls();
        var triangles = Triangles();
        var config = Compile();
        using var engine = new RapierEngineFactory(fake, Identity).Create();

        var result = engine.Load(triangles, config);

        Assert.Equal(Ok, result);
        var payload = fake.Single("load");
        var expected = ExpectedLoadPayload(triangles, config);
        Assert.True(
            payload.AsSpan().SequenceEqual(expected),
            $"The load payload ({payload.Length} bytes) differs from the contract's ({expected.Length} bytes): {FirstDifference(expected, payload)}");

        var settingsAt = HeaderLength + VehicleBlockLength;
        Assert.Equal((ushort)5, BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(settingsAt)));
        Assert.Equal(
            new (ushort Id, uint Bits)[] { (1, 0x00000004u), (2, 0x00000001u), (3, 0x00000001u), (4, 0x00000000u), (5, 0x00000000u) },
            DecodeSettings(payload));
        var trianglesAt = settingsAt + 2 + (5 * SettingEntryLength);
        Assert.Equal((uint)triangles.Length, BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(trianglesAt)));
        Assert.Equal(trianglesAt + 4 + (triangles.Length * TriangleLength), payload.Length);
    }

    /// <summary>
    /// contracts/engine-adapter.md#engine-settings ("The adapter holds the same table and values as constants in its own
    /// namespace … a test holds the constants equal to the committed pin file"); plan.md, pre-implementation analysis.
    /// Given <c>RapierSettings</c> and the committed <c>simcore/vehicles/engines/rapier.json</c>, read-only, Then
    /// <c>RapierSettings.Rows</c> is exactly the table's five rows (ID, pin-file member, bits) in ascending ID; every member
    /// of the pin file's <c>engineSettings</c> has a row and every row a member, each value of the row's type (a
    /// <c>u32</c> as its value, a <c>bool</c> as 0 or 1, the enum as the table's number); the members encoded through the
    /// table give exactly the table's entries and <c>RapierSettings</c>'; and a load payload carries exactly those entries.
    /// </summary>
    [Fact]
    public void SettingsAreTheTableAndEqualThePinFile()
    {
        var rows = RapierSettings.Rows;
        Assert.Equal(Table.Select(r => (r.Id, r.Member, r.Bits)), rows);

        const string path = "simcore/vehicles/engines/rapier.json";
        using var document = JsonDocument.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "engines", "rapier.json"));
        Assert.True(document.RootElement.TryGetProperty("engineSettings", out var settings), $"{path} has no engineSettings");
        Assert.True(settings.ValueKind == JsonValueKind.Object, $"{path}'s engineSettings is a {settings.ValueKind}, not an object");

        var members = new List<string>();
        var encoded = new List<(ushort Id, uint Bits)>();
        foreach (var member in settings.EnumerateObject())
        {
            Assert.False(members.Contains(member.Name, StringComparer.Ordinal), $"{path}'s engineSettings names {member.Name} twice");
            members.Add(member.Name);
            var matching = Table.Where(r => string.Equals(r.Member, member.Name, StringComparison.Ordinal)).ToArray();
            Assert.True(matching.Length == 1, $"{path}'s engineSettings member {member.Name} has no row in Rapier's table");
            encoded.Add((matching[0].Id, Encode(path, matching[0], member.Value)));
        }

        foreach (var row in Table)
        {
            Assert.True(members.Contains(row.Member, StringComparer.Ordinal), $"Rapier's table row {row.Id} ({row.Member}) has no member in {path}'s engineSettings");
        }

        var fromPin = encoded.OrderBy(e => e.Id).ToArray();
        Assert.Equal(Table.Select(r => (r.Id, r.Bits)), fromPin);
        Assert.Equal(rows.Select(r => (r.Id, r.Bits)), fromPin);

        var fake = new FakeCalls();
        using var engine = new RapierEngineFactory(fake, Identity).Create();
        Assert.Equal(Ok, engine.Load(Triangles(), Compile()));
        Assert.Equal(fromPin, DecodeSettings(fake.Single("load")));
    }

    /// <summary>
    /// contracts/engine-adapter.md#native-abi, Body record ("<c>u32 id</c>, then 13 <c>f32</c> as raw bits … no float is
    /// converted"). Given an engine loaded and begun with vehicles 3 and 9, When it steps two bodies whose floats include
    /// NaN payloads (quiet and signalling), −0, infinities and subnormals, and the fake writes back two other such records,
    /// Then <c>veh_begin</c>'s input is <c>u32 count</c> 2 and the IDs 3 and 9; <c>veh_step</c>'s input is <c>u32
    /// substepLengthBits</c> (the substep length's bits), <c>u32 count</c> 2 and two 56-byte records holding exactly the
    /// bodies' bits in the contract's field order; the step returns Ok; and the bodies read back hold exactly the bits the
    /// fake wrote, field for field.
    /// </summary>
    [Fact]
    public void BodiesCrossAsFiftySixByteRecordsWithRawBits()
    {
        var fake = new FakeCalls();
        using var engine = new RapierEngineFactory(fake, Identity).Create();
        Assert.Equal(Ok, engine.Load(Triangles(), Compile()));
        Assert.Equal(Ok, engine.Begin([3u, 9u]));
        Assert.Equal(Ids(3u, 9u), fake.Single("begin"));

        fake.StepReply = StepReply(BodiesOut);
        VehicleBody[] bodiesIn = [Body(BodiesIn[0]), Body(BodiesIn[1])];
        var bodiesOut = new VehicleBody[2];

        var result = engine.Step(bodiesIn, bodiesOut, BitConverter.UInt32BitsToSingle(SubstepBits));

        Assert.Equal(Ok, result);
        var input = fake.Single("step");
        Assert.Equal(8 + (2 * BodyRecordLength), input.Length);
        Assert.Equal(SubstepBits, BinaryPrimitives.ReadUInt32LittleEndian(input.AsSpan(0)));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(input.AsSpan(4)));
        for (var body = 0; body < 2; body++)
        {
            for (var word = 0; word < BodyWords; word++)
            {
                var sent = BinaryPrimitives.ReadUInt32LittleEndian(input.AsSpan(8 + (body * BodyRecordLength) + (word * 4)));
                Assert.True(
                    sent == BodiesIn[body][word],
                    $"step input body {body} word {word} ({WordName(word)}) is 0x{sent:X8}, not the body's 0x{BodiesIn[body][word]:X8}");
            }

            var read = Words(bodiesOut[body]);
            for (var word = 0; word < BodyWords; word++)
            {
                Assert.True(
                    read[word] == BodiesOut[body][word],
                    $"body {body} read back {WordName(word)} 0x{read[word]:X8}, not the 0x{BodiesOut[body][word]:X8} the shim wrote");
            }
        }
    }

    /// <summary>
    /// contracts/engine-adapter.md#native-abi, the return column. Given a fake whose <c>veh_load</c>, <c>veh_begin</c> or
    /// <c>veh_step</c> returns the row's negative code (for −4, after writing the row's <c>i32 engineCode</c> at the start
    /// of <c>out</c>), or a step whose count or IDs differ from <c>Begin</c>'s, which the shim answers with −2, When that
    /// call is made after the calls before it succeeded, Then a load or begin refusal is LoadRefused with the code as its
    /// detail, and a step refusal is Faulted with the code as its detail, or, for −4, with the shim's
    /// <c>engineCode</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(NegativeReturns))]
    public void NegativeReturnsMapToEngineResults(string call, int returned, int engineCode, EngineResultCode expectedCode, int expectedDetail)
    {
        var label = $"{call} returning {returned} (engineCode {engineCode})";
        var fake = new FakeCalls();
        using var engine = new RapierEngineFactory(fake, Identity).Create();
        var expected = new EngineResult(expectedCode, expectedDetail);

        if (call == "load")
        {
            fake.LoadResult = returned;
            Assert.True(engine.Load(Triangles(), Compile()) == expected, $"{label}: Load did not return {expected}");
            return;
        }

        Assert.Equal(Ok, engine.Load(Triangles(), Compile()));
        if (call == "begin")
        {
            fake.BeginResult = returned;
            Assert.True(engine.Begin([4u, 5u]) == expected, $"{label}: Begin did not return {expected}");
            return;
        }

        Assert.Equal(Ok, engine.Begin([4u, 5u]));
        VehicleBody[] bodies = call switch
        {
            "step" => [Body(4u), Body(5u)],
            "step-ids-differ-from-begin" => [Body(4u), Body(6u)],
            "step-count-differs-from-begin" => [Body(4u)],
            _ => throw new ArgumentOutOfRangeException(nameof(call), call, "Unknown call."),
        };
        if (call == "step")
        {
            fake.StepResult = returned;
            fake.StepEngineCode = engineCode;
        }

        var result = engine.Step(bodies, new VehicleBody[bodies.Length], BitConverter.UInt32BitsToSingle(SubstepBits));

        Assert.True(result == expected, $"{label}: Step returned {result}, not {expected}");
    }

    /// <summary>
    /// contracts/engine-adapter.md#native-abi, Binding choice ("<c>RapierEngineFactory(IVehicleEngineCalls calls,
    /// EngineIdentity identity)</c> takes its binding from the host that builds it"), and #interface, Ownership (the native
    /// adapters release nothing: the shim keeps no handle). Given two factories, each built with its own fake binding,
    /// When an engine of each loads, begins (vehicle 4, and vehicles 5 and 6) and steps, Then each factory and its engine
    /// report the factory's identity, each engine is a <see cref="RapierEngine"/>, every <c>Load</c>, <c>Begin</c> and
    /// <c>Step</c> of an engine reaches its own factory's binding and none reaches the other's (the begin and step inputs
    /// name that engine's vehicles), and disposing an engine, twice, makes no call on its binding. The adapter makes no
    /// platform query; <c>AdapterBackstopTests.EachAdapterHasNoDiagnosticOutsideItsExemption</c>' Rapier row holds that,
    /// since <c>OperatingSystem</c> stays at Error under <c>MMO1008:interop</c>.
    /// </summary>
    [Fact]
    public void TheFactoryCallsOnlyTheBindingItIsGiven()
    {
        var first = new FakeCalls();
        var second = new FakeCalls();
        var secondIdentity = Identity with { Fingerprint = 0xfedcba9876543210UL };
        var firstFactory = new RapierEngineFactory(first, Identity);
        var secondFactory = new RapierEngineFactory(second, secondIdentity);
        Assert.Equal(Identity, firstFactory.Identity);
        Assert.Equal(secondIdentity, secondFactory.Identity);

        var firstEngine = firstFactory.Create();
        var secondEngine = secondFactory.Create();
        Assert.IsType<RapierEngine>(firstEngine);
        Assert.IsType<RapierEngine>(secondEngine);
        Assert.Equal(Identity, firstEngine.Identity);
        Assert.Equal(secondIdentity, secondEngine.Identity);

        Assert.Equal(Ok, firstEngine.Load(Triangles(), Compile()));
        Assert.Equal(Ok, secondEngine.Load(Triangles(), Compile()));
        Assert.Equal(Ok, firstEngine.Begin([4u]));
        Assert.Equal(Ok, secondEngine.Begin([5u, 6u]));
        var substep = BitConverter.UInt32BitsToSingle(SubstepBits);
        Assert.Equal(Ok, firstEngine.Step([Body(4u)], new VehicleBody[1], substep));
        Assert.Equal(Ok, secondEngine.Step([Body(5u), Body(6u)], new VehicleBody[2], substep));

        Assert.Equal(Ids(4u), first.Single("begin"));
        Assert.Equal(Ids(5u, 6u), second.Single("begin"));
        Assert.Equal(1u, BinaryPrimitives.ReadUInt32LittleEndian(first.Single("step").AsSpan(4)));
        Assert.Equal(4u, BinaryPrimitives.ReadUInt32LittleEndian(first.Single("step").AsSpan(8)));
        Assert.Equal(2u, BinaryPrimitives.ReadUInt32LittleEndian(second.Single("step").AsSpan(4)));
        Assert.Equal(5u, BinaryPrimitives.ReadUInt32LittleEndian(second.Single("step").AsSpan(8)));
        Assert.Equal(6u, BinaryPrimitives.ReadUInt32LittleEndian(second.Single("step").AsSpan(8 + BodyRecordLength)));
        Assert.True(first.Single("load").AsSpan().SequenceEqual(second.Single("load")), "the two engines sent different load payloads for the same triangles and configuration");

        var firstCalls = first.Calls.Count;
        var secondCalls = second.Calls.Count;
        firstEngine.Dispose();
        firstEngine.Dispose();
        secondEngine.Dispose();
        Assert.True(first.Calls.Count == firstCalls, $"disposing the first engine made {first.Calls.Count - firstCalls} calls on its binding: {string.Join(", ", first.Calls.Skip(firstCalls).Select(c => c.Call))}");
        Assert.True(second.Calls.Count == secondCalls, $"disposing the second engine made {second.Calls.Count - secondCalls} calls on its binding: {string.Join(", ", second.Calls.Skip(secondCalls).Select(c => c.Call))}");
    }

    /// <summary>
    /// contracts/engine-adapter.md#native-abi (the engine checks <c>veh_abi_version()</c> and <c>veh_identity</c> "and
    /// refuses a mismatch with <c>LoadRefused</c>"), and the rule this class's remarks state. Given the committed
    /// <c>simcore/vehicles/engines/rapier.json</c>, read-only, whose <c>nativeIdentity</c> starts with
    /// <c>rapier 0.36.1</c> and equals <c>RapierSettings.NativeIdentity</c>, and a fake shim reporting the row's identity
    /// string and ABI version, When an engine of a factory with Rapier's identity loads, Then the shim reporting ABI
    /// version 1 and exactly the pinned identity loads (Ok, one payload sent), and any other shim (the pinned identity
    /// with a flag more, a byte less or 4 KiB more, in upper case, with another release, another engine's, an empty one,
    /// or another ABI version) is LoadRefused with no load payload sent to it, its detail
    /// <see cref="RapierEngine.NativeIdentityDetail"/> for another identity and <see cref="RapierEngine.AbiVersionDetail"/>
    /// for another ABI version (whose identity is not asked for). A shim that passed is not asked again: a second load of
    /// the pinned one sends its payload with no second ABI version or identity call.
    /// </summary>
    [Theory]
    [MemberData(nameof(NativeIdentities))]
    public void IdentityMismatchIsLoadRefused(string row, int abiVersion, bool loads, int detail)
    {
        const string path = "simcore/vehicles/engines/rapier.json";
        using var document = JsonDocument.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "engines", "rapier.json"));
        Assert.True(
            document.RootElement.TryGetProperty("nativeIdentity", out var member) && member.ValueKind == JsonValueKind.String,
            $"{path} has no nativeIdentity string");
        var pinned = member.GetString() ?? string.Empty;
        Assert.True(pinned.StartsWith("rapier " + Release, StringComparison.Ordinal), $"{path}'s nativeIdentity \"{pinned}\" does not start with \"rapier {Release}\"");
        Assert.True(
            pinned.Length == ("rapier " + Release).Length || pinned[("rapier " + Release).Length] == ' ',
            $"{path}'s nativeIdentity \"{pinned}\" does not end, or go on with a space, after its release");
        Assert.True(
            string.Equals(RapierSettings.NativeIdentity, pinned, StringComparison.Ordinal),
            $"RapierSettings.NativeIdentity \"{RapierSettings.NativeIdentity}\" is not {path}'s nativeIdentity \"{pinned}\"");

        var nativeIdentity = row switch
        {
            "pinned" or "abi-version-2" or "abi-version-0" => pinned,
            "pinned-and-a-flag" => pinned + " simd8",
            "pinned-less-its-last-byte" => pinned[..^1],
            "pinned-and-4-KiB" => pinned + " " + new string('x', 4096),
            "pinned-upper-case" => pinned.ToUpperInvariant(),
            "other-release" => "rapier 0.36.0" + pinned[("rapier " + Release).Length..],
            "other-engine" => JoltNativeIdentity,
            "empty" => string.Empty,
            _ => throw new ArgumentOutOfRangeException(nameof(row), row, "Unknown row."),
        };
        var fake = new FakeCalls { NativeIdentity = nativeIdentity, AbiVersionResult = abiVersion };
        using var engine = new RapierEngineFactory(fake, Identity).Create();

        var result = engine.Load(Triangles(), Compile());

        var shown = nativeIdentity.Length > 80 ? nativeIdentity[..80] + "…" : nativeIdentity;
        var loadCalls = fake.Calls.Count(c => c.Call == "load");
        if (loads)
        {
            Assert.True(result == Ok, $"{row}: the shim \"{shown}\" (ABI {abiVersion}) is the pinned one, but Load returned {result}");
            Assert.True(loadCalls == 1, $"{row}: {loadCalls} load payloads reached the shim, not 1");

            Assert.Equal(Ok, engine.Load(Triangles(), Compile()));
            Assert.Equal(2, fake.Calls.Count(c => c.Call == "load"));
            Assert.Equal(1, fake.Calls.Count(c => c.Call == "abiVersion"));
            Assert.Equal(1, fake.Calls.Count(c => c.Call == "identity"));
        }
        else
        {
            var expected = new EngineResult(EngineResultCode.LoadRefused, detail);
            Assert.True(result == expected, $"{row}: the shim \"{shown}\" (ABI {abiVersion}) is not the pinned \"{pinned}\" (ABI 1), but Load returned {result}, not {expected}");
            Assert.True(loadCalls == 0, $"{row}: a load payload reached a shim of another identity");
            if (detail == RapierEngine.AbiVersionDetail)
            {
                Assert.DoesNotContain(fake.Calls, c => c.Call == "identity");
            }
        }
    }

    /// <summary>
    /// contracts/engine-adapter.md#native-abi and the adapter's own refusals (this class's remarks; plan.md, T118: "besides
    /// the shim's negative codes, <c>RapierEngine</c> gives its own details"). Given an engine over a fake binding in the
    /// row's state, When it steps, Then the result is exactly <c>Faulted</c> with the row's detail and
    /// <paramref name="bodiesOut"/> keeps every word it held: a step before any load, after a successful load and begin
    /// followed by a reload the shim refuses, or after a load refused for the shim's identity, is
    /// <see cref="RapierEngine.NotLoadedDetail"/> with no <c>veh_step</c> call; 65 bodies with <c>default.json</c>'s
    /// <c>maxVehicles</c> 64, or two bodies with a <c>bodiesOut</c> of one or three, is
    /// <see cref="RapierEngine.BodiesDetail"/> with no <c>veh_step</c> call; and a reply whose second ID is another
    /// vehicle's, whose IDs are swapped, whose <c>u32 count</c> is one less at the same length, that holds one record less,
    /// that is one byte short, or that is empty, is <see cref="RapierEngine.ReplyDetail"/> after the one <c>veh_step</c>
    /// call. The shim's own −2 for a step whose count or IDs differ from <c>Begin</c>'s is
    /// <c>NegativeReturnsMapToEngineResults</c>'.
    /// </summary>
    [Theory]
    [MemberData(nameof(AdapterRefusals))]
    public void AdapterRefusalsHaveTheirOwnDetails(string row, int detail)
    {
        var fake = new FakeCalls { NativeIdentity = row == "step-after-an-identity-refusal" ? JoltNativeIdentity : RapierSettings.NativeIdentity };
        using var engine = new RapierEngineFactory(fake, Identity).Create();
        var substep = BitConverter.UInt32BitsToSingle(SubstepBits);
        VehicleBody[] bodiesIn = [Body(BodiesIn[0]), Body(BodiesIn[1])];
        var outputs = 2;
        switch (row)
        {
            case "step-before-any-load":
                break;
            case "step-after-a-refused-reload":
                Assert.Equal(Ok, engine.Load(Triangles(), Compile()));
                Assert.Equal(Ok, engine.Begin([3u, 9u]));
                fake.LoadResult = -1;
                Assert.Equal(new EngineResult(EngineResultCode.LoadRefused, -1), engine.Load(Triangles(), Compile()));
                break;
            case "step-after-an-identity-refusal":
                Assert.Equal(new EngineResult(EngineResultCode.LoadRefused, RapierEngine.NativeIdentityDetail), engine.Load(Triangles(), Compile()));
                break;
            case "more-bodies-than-max-vehicles":
                var maxVehicles = Compile().MaxVehicles;
                Assert.Equal(64, maxVehicles);
                bodiesIn = [.. Enumerable.Range(1, maxVehicles + 1).Select(id => Body((uint)id))];
                outputs = bodiesIn.Length;
                Assert.Equal(Ok, engine.Load(Triangles(), Compile()));
                Assert.Equal(Ok, engine.Begin([.. bodiesIn.Select(body => body.Id)]));
                break;
            case "bodies-out-shorter" or "bodies-out-longer":
                outputs = row == "bodies-out-shorter" ? 1 : 3;
                Assert.Equal(Ok, engine.Load(Triangles(), Compile()));
                Assert.Equal(Ok, engine.Begin([3u, 9u]));
                break;
            default:
                Assert.Equal(Ok, engine.Load(Triangles(), Compile()));
                Assert.Equal(Ok, engine.Begin([3u, 9u]));
                fake.StepReply = row switch
                {
                    "reply-second-id-other" => StepReply([BodiesOut[0], [10u, .. BodiesOut[1][1..]]]),
                    "reply-ids-swapped" => StepReply([BodiesOut[1], BodiesOut[0]]),
                    "reply-count-one-less" => WithCount(StepReply(BodiesOut), 1u),
                    "reply-one-record-short" => StepReply([BodiesOut[0]]),
                    "reply-one-byte-short" => StepReply(BodiesOut)[..^1],
                    "reply-empty" => [],
                    _ => throw new ArgumentOutOfRangeException(nameof(row), row, "Unknown row."),
                };
                break;
        }

        var sentinel = Body([0xFFFFFFFFu, 0x7FC0DEADu, 0x80000000u, 0x00000001u, 0x3F800000u, 0x7F800000u, 0xFF800000u, 0x12345678u, 0x7FFFFFFFu, 0xFFFFFFFFu, 0x00800000u, 0x80800000u, 0x7F7FFFFFu, 0xDEADBEEFu]);
        var bodiesOut = Enumerable.Repeat(sentinel, outputs).ToArray();
        var stepsBefore = fake.Calls.Count(c => c.Call == "step");

        var result = engine.Step(bodiesIn, bodiesOut, substep);

        var expected = new EngineResult(EngineResultCode.Faulted, detail);
        Assert.True(result == expected, $"{row}: Step returned {result}, not {expected}");
        var steps = fake.Calls.Count(c => c.Call == "step") - stepsBefore;
        var expectedSteps = detail == RapierEngine.ReplyDetail ? 1 : 0;
        Assert.True(steps == expectedSteps, $"{row}: the step made {steps} veh_step calls, not {expectedSteps}");
        for (var body = 0; body < bodiesOut.Length; body++)
        {
            Assert.True(
                Words(bodiesOut[body]).SequenceEqual(Words(sentinel)),
                $"{row}: bodiesOut[{body}] was written although the step was refused");
        }
    }

    // ------------------------------------------------------------ inputs

    /// <summary>The committed <c>simcore/vehicles/config/default.json</c>'s vehicle section, compiled at 30 Hz.</summary>
    private static CompiledVehicleConfig Compile()
    {
        var load = SimConfigJson.Parse(RepoPaths.ReadAllText("simcore", "vehicles", "config", "default.json"));
        Assert.Empty(load.Errors);
        return CompiledVehicleConfig.Create(Assert.IsType<VehicleConfig>(load.VehicleConfig), StepRateHz);
    }

    /// <summary>Three triangles of both kinds, with −0, a subnormal, a small and a large value among their vertices.</summary>
    private static StaticTriangle[] Triangles() =>
    [
        new(new Vec3(0f, 0f, 0f), new Vec3(0f, 0f, 1f), new Vec3(1f, 0f, 0f), StaticTriangleKind.HeightfieldUp),
        new(
            new Vec3(BitConverter.UInt32BitsToSingle(0x80000000u), 2.5f, 1e-7f),
            new Vec3(3.25f, -1.5f, 100000.125f),
            new Vec3(-7f, 0.1f, float.Epsilon),
            StaticTriangleKind.MeshDoubleSided),
        new(new Vec3(512f, -0.375f, 1024f), new Vec3(512f, 0.625f, 1025f), new Vec3(513f, -0.125f, 1024f), StaticTriangleKind.HeightfieldUp),
    ];

    /// <summary>A body from its 14 words (<see cref="BodiesIn"/>' layout).</summary>
    private static VehicleBody Body(uint[] words) => new()
    {
        Id = words[0],
        Position = new Vec3(F(words[1]), F(words[2]), F(words[3])),
        Orientation = new Quat(F(words[4]), F(words[5]), F(words[6]), F(words[7])),
        LinearVelocity = new Vec3(F(words[8]), F(words[9]), F(words[10])),
        AngularVelocity = new Vec3(F(words[11]), F(words[12]), F(words[13])),
    };

    /// <summary>A body with <paramref name="id"/> resting at (100, 1, 28) with the identity orientation.</summary>
    private static VehicleBody Body(uint id) => new()
    {
        Id = id,
        Position = new Vec3(100f, 1f, 28f),
        Orientation = Quat.Identity,
        LinearVelocity = new Vec3(0f, 0f, 0f),
        AngularVelocity = new Vec3(0f, 0f, 0f),
    };

    /// <summary>A body's 14 words, read as bits.</summary>
    private static uint[] Words(VehicleBody body) =>
    [
        body.Id,
        B(body.Position.X), B(body.Position.Y), B(body.Position.Z),
        B(body.Orientation.X), B(body.Orientation.Y), B(body.Orientation.Z), B(body.Orientation.W),
        B(body.LinearVelocity.X), B(body.LinearVelocity.Y), B(body.LinearVelocity.Z),
        B(body.AngularVelocity.X), B(body.AngularVelocity.Y), B(body.AngularVelocity.Z),
    ];

    private static string WordName(int word) => word switch
    {
        0 => "id",
        1 => "position.x",
        2 => "position.y",
        3 => "position.z",
        4 => "orientation.x",
        5 => "orientation.y",
        6 => "orientation.z",
        7 => "orientation.w",
        8 => "linearVelocity.x",
        9 => "linearVelocity.y",
        10 => "linearVelocity.z",
        11 => "angularVelocity.x",
        12 => "angularVelocity.y",
        _ => "angularVelocity.z",
    };

    private static float F(uint bits) => BitConverter.UInt32BitsToSingle(bits);

    private static uint B(float value) => BitConverter.SingleToUInt32Bits(value);

    // ------------------------------------------------------------ the contract's bytes

    /// <summary>The load payload the contract gives for <paramref name="triangles"/> and <paramref name="config"/>.</summary>
    private static byte[] ExpectedLoadPayload(StaticTriangle[] triangles, CompiledVehicleConfig config)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write("VEHL"u8);
            writer.Write((ushort)1);
            writer.Write((ushort)0);
            writer.Write((uint)config.MaxVehicles);
            foreach (var value in new[]
            {
                config.Gravity, config.MassKg,
                config.Inertia.X, config.Inertia.Y, config.Inertia.Z,
                config.ChassisHalfExtents.X, config.ChassisHalfExtents.Y, config.ChassisHalfExtents.Z,
                config.ChassisOffsetY, config.ChassisFriction,
            })
            {
                writer.Write(B(value));
            }

            writer.Write((ushort)Table.Length);
            foreach (var row in Table)
            {
                writer.Write(row.Id);
                writer.Write(row.Bits);
            }

            writer.Write((uint)triangles.Length);
            foreach (var triangle in triangles)
            {
                foreach (var vertex in new[] { triangle.A, triangle.B, triangle.C })
                {
                    writer.Write(B(vertex.X));
                    writer.Write(B(vertex.Y));
                    writer.Write(B(vertex.Z));
                }

                writer.Write((byte)triangle.Kind);
            }
        }

        return stream.ToArray();
    }

    /// <summary>A <c>veh_begin</c> input: <c>u32 count</c>, then each ID.</summary>
    private static byte[] Ids(params uint[] ids)
    {
        var bytes = new byte[4 + (ids.Length * 4)];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)ids.Length);
        for (var i = 0; i < ids.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4 + (i * 4)), ids[i]);
        }

        return bytes;
    }

    /// <summary>A <c>veh_step</c> output: <c>u32 count</c>, then each body's 56-byte record from its words.</summary>
    private static byte[] StepReply(uint[][] bodies)
    {
        var bytes = new byte[4 + (bodies.Length * BodyRecordLength)];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)bodies.Length);
        for (var body = 0; body < bodies.Length; body++)
        {
            for (var word = 0; word < BodyWords; word++)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4 + (body * BodyRecordLength) + (word * 4)), bodies[body][word]);
            }
        }

        return bytes;
    }

    /// <summary>A copy of a <c>veh_step</c> output with its <c>u32 count</c> set to <paramref name="count"/>.</summary>
    private static byte[] WithCount(byte[] reply, uint count)
    {
        var copy = reply.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(copy, count);
        return copy;
    }

    /// <summary>The settings entries of a load payload, read at the contract's offset.</summary>
    private static (ushort Id, uint Bits)[] DecodeSettings(byte[] payload)
    {
        var at = HeaderLength + VehicleBlockLength;
        var count = BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(at));
        var entries = new (ushort Id, uint Bits)[count];
        for (var i = 0; i < count; i++)
        {
            var entry = at + 2 + (i * SettingEntryLength);
            entries[i] = (BinaryPrimitives.ReadUInt16LittleEndian(payload.AsSpan(entry)), BinaryPrimitives.ReadUInt32LittleEndian(payload.AsSpan(entry + 2)));
        }

        return entries;
    }

    /// <summary>A pin-file member's value encoded as its row's type says (contracts/engine-adapter.md#engine-settings).</summary>
    private static uint Encode(string path, (ushort Id, string Member, string Type, uint Bits) row, JsonElement value)
    {
        switch (row.Type)
        {
            case "u32":
                Assert.True(value.ValueKind == JsonValueKind.Number && value.TryGetUInt32(out _), $"{path}'s {row.Member} is not a u32: {value.GetRawText()}");
                return value.GetUInt32();
            case "bool":
                Assert.True(value.ValueKind is JsonValueKind.True or JsonValueKind.False, $"{path}'s {row.Member} is not a boolean: {value.GetRawText()}");
                return value.GetBoolean() ? 1u : 0u;
            case "enum":
                Assert.True(value.ValueKind == JsonValueKind.String, $"{path}'s {row.Member} is not a string: {value.GetRawText()}");
                var index = Array.IndexOf(FrictionCombineRules, value.GetString());
                Assert.True(index >= 0, $"{path}'s {row.Member} is {value.GetRawText()}, not one of {string.Join(", ", FrictionCombineRules)}");
                return (uint)index;
            default:
                throw new ArgumentOutOfRangeException(nameof(row), row.Type, "Unknown type.");
        }
    }

    /// <summary>Where <paramref name="actual"/> first differs from <paramref name="expected"/>, named by the payload's part.</summary>
    private static string FirstDifference(byte[] expected, byte[] actual)
    {
        var settingsAt = HeaderLength + VehicleBlockLength;
        var trianglesAt = settingsAt + 2 + (Table.Length * SettingEntryLength);
        var length = System.Math.Min(expected.Length, actual.Length);
        var at = 0;
        while (at < length && expected[at] == actual[at])
        {
            at++;
        }

        if (at == length)
        {
            return string.Create(CultureInfo.InvariantCulture, $"the payloads agree on their first {length} bytes and then one ends");
        }

        var part = at switch
        {
            < 4 => "the magic",
            < 6 => "the version",
            < HeaderLength => "the reserved field",
            < HeaderLength + 4 => "maxVehicles",
            _ when at < settingsAt => $"the vehicle block's f32 {(at - HeaderLength - 4) / 4} (gravity, mass, inertia x, y, z, half-extents x, y, z, chassisOffsetY, chassisFriction)",
            _ when at < settingsAt + 2 => "the settings count",
            _ when at < trianglesAt => $"settings entry {(at - settingsAt - 2) / SettingEntryLength}",
            _ when at < trianglesAt + 4 => "the triangle count",
            _ => $"triangle {(at - trianglesAt - 4) / TriangleLength}, byte {(at - trianglesAt - 4) % TriangleLength}",
        };
        return string.Create(CultureInfo.InvariantCulture, $"first difference at byte {at}, in {part}: 0x{actual[at]:X2}, expected 0x{expected[at]:X2}");
    }

    /// <summary>
    /// A fake of Rapier's binding that answers as the shim does (this class's remarks), recording each call's name and a copy
    /// of its input.
    /// </summary>
    /// <summary>
    /// Rows of <see cref="TheFactoryTakesOnlyRapiersIdentity"/>: an identity of another engine, and Rapier's without a
    /// release.
    /// </summary>
    public static TheoryData<string> RefusedIdentities => ["another-engine", "no-release"];

    /// <summary>
    /// contracts/engine-adapter.md#native-abi, Binding choice (<c>RapierEngineFactory(IVehicleEngineCalls calls,
    /// EngineIdentity identity)</c>): Given a binding and an identity that is not Rapier's, one of the fixture or one of
    /// Rapier with no release (the default identity given Rapier's code), When the factory is constructed, Then it throws <see cref="ArgumentException"/> for
    /// <c>identity</c> with the message <c>Rapier's factory takes Rapier's identity: engine Rapier, with a release.</c>; and
    /// a null binding throws <see cref="ArgumentNullException"/> for <c>calls</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(RefusedIdentities))]
    public void TheFactoryTakesOnlyRapiersIdentity(string row)
    {
        // EngineIdentity refuses a null release when constructed, so a release-less one is the default value given Rapier's code.
        var identity = row == "another-engine"
            ? new EngineIdentity(EngineCode.Fixture, "fixture-1", Fingerprint)
            : default(EngineIdentity) with { Engine = EngineCode.Rapier };

        var refused = Assert.Throws<ArgumentException>(() => new RapierEngineFactory(new FakeCalls(), identity));

        Assert.Equal("identity", refused.ParamName);
        Assert.StartsWith("Rapier's factory takes Rapier's identity: engine Rapier, with a release.", refused.Message, StringComparison.Ordinal);
        Assert.Equal("calls", Assert.Throws<ArgumentNullException>(() => new RapierEngineFactory(null!, Identity)).ParamName);
    }

    /// <summary>
    /// The two bindings Rapier's hosts would pass (contracts/engine-adapter.md#native-abi, Binding choice), on this server
    /// build, where Rapier is not built (its fit check fails criterion (c), research R12): Given
    /// <see cref="RapierNativeCalls"/>, When each of its five members is called, Then each throws
    /// <see cref="DllNotFoundException"/>, since <c>libmmo_vehicles_rapier</c> is not built; and Given the browser binding
    /// <see cref="RapierJsCalls"/>, made by reflection as the browser host would make it, When each member is called on
    /// this platform, Then each throws <see cref="PlatformNotSupportedException"/>, the JavaScript interop that exists only in
    /// the browser. No member returns a value.
    /// </summary>
    [Fact]
    public void TheBindingsRefuseOnAServerWhereRapierIsNotBuilt()
    {
        var input = new byte[16];
        var output = new byte[16];
        var native = new RapierNativeCalls();
        AssertEveryMemberThrows<DllNotFoundException>(native, input, output);

        // The browser binding is SupportedOSPlatform("browser"); the host is what constructs it, so the test does too,
        // through the interface it would pass to the factory.
        var browser = (IVehicleEngineCalls)Activator.CreateInstance(typeof(RapierNativeCalls).Assembly.GetType("MmoEngine.SimCore.Vehicles.Rapier.RapierJsCalls", throwOnError: true)!)!;
        AssertEveryMemberThrows<PlatformNotSupportedException>(browser, input, output);
    }

    private static void AssertEveryMemberThrows<TException>(IVehicleEngineCalls calls, byte[] input, byte[] output)
        where TException : Exception
    {
        Assert.Throws<TException>(() => calls.AbiVersion());
        Assert.Throws<TException>(() => calls.Identity(output));
        Assert.Throws<TException>(() => calls.Load(input, output));
        Assert.Throws<TException>(() => calls.Begin(input, output));
        Assert.Throws<TException>(() => calls.Step(input, output));
    }

    private sealed class FakeCalls : IVehicleEngineCalls
    {
        private uint[] _begun = [];

        public int AbiVersionResult { get; init; } = 1;

        public string NativeIdentity { get; init; } = RapierSettings.NativeIdentity;

        public int LoadResult { get; set; }

        public int BeginResult { get; set; }

        /// <summary>A negative return a test scripts for <c>veh_step</c>; 0 answers as the shim does.</summary>
        public int StepResult { get; set; }

        /// <summary>The <c>i32 engineCode</c> written with a scripted −4.</summary>
        public int StepEngineCode { get; set; }

        /// <summary>What a successful step writes back; null echoes the records it was given.</summary>
        public byte[]? StepReply { get; set; }

        public List<(string Call, byte[] Input)> Calls { get; } = [];

        /// <summary>The input of the one call named <paramref name="call"/>.</summary>
        public byte[] Single(string call)
        {
            var inputs = Calls.Where(c => c.Call == call).Select(c => c.Input).ToArray();
            Assert.True(inputs.Length == 1, $"the binding saw {inputs.Length} {call} calls, not 1 (calls: {string.Join(", ", Calls.Select(c => c.Call))})");
            return inputs[0];
        }

        public int AbiVersion()
        {
            Calls.Add(("abiVersion", []));
            return AbiVersionResult;
        }

        public int Identity(Span<byte> output)
        {
            Calls.Add(("identity", []));
            var bytes = Encoding.UTF8.GetBytes(NativeIdentity);
            bytes.AsSpan(0, System.Math.Min(bytes.Length, output.Length)).CopyTo(output);
            return bytes.Length;
        }

        public int Load(ReadOnlySpan<byte> input, Span<byte> output)
        {
            Calls.Add(("load", input.ToArray()));
            _begun = [];
            return Refuse(LoadResult, output, "load refused");
        }

        public int Begin(ReadOnlySpan<byte> input, Span<byte> output)
        {
            Calls.Add(("begin", input.ToArray()));
            if (BeginResult < 0)
            {
                return Refuse(BeginResult, output, "begin refused");
            }

            var count = BinaryPrimitives.ReadUInt32LittleEndian(input);
            var ids = new uint[count];
            for (var i = 0; i < ids.Length; i++)
            {
                ids[i] = BinaryPrimitives.ReadUInt32LittleEndian(input[(4 + (i * 4))..]);
            }

            _begun = ids;
            return 0;
        }

        public int Step(ReadOnlySpan<byte> input, Span<byte> output)
        {
            Calls.Add(("step", input.ToArray()));
            if (StepResult == EngineFaultReturn)
            {
                BinaryPrimitives.WriteInt32LittleEndian(output, StepEngineCode);
                return EngineFaultReturn;
            }

            if (StepResult < 0)
            {
                return Refuse(StepResult, output, "step refused");
            }

            var count = BinaryPrimitives.ReadUInt32LittleEndian(input[4..]);
            if (count != (uint)_begun.Length || input.Length != 8 + (_begun.Length * BodyRecordLength))
            {
                return Refuse(-2, output, "count differs from begin");
            }

            for (var i = 0; i < _begun.Length; i++)
            {
                if (BinaryPrimitives.ReadUInt32LittleEndian(input[(8 + (i * BodyRecordLength))..]) != _begun[i])
                {
                    return Refuse(-2, output, "ids differ from begin");
                }
            }

            var reply = StepReply ?? [.. BitConverter.GetBytes(count), .. input[8..]];
            if (reply.Length > output.Length)
            {
                return Refuse(-3, output, "out too small");
            }

            reply.CopyTo(output);
            return reply.Length;
        }

        /// <summary>Writes <paramref name="message"/> into <paramref name="output"/> as far as it fits, with a negative <paramref name="code"/>.</summary>
        private static int Refuse(int code, Span<byte> output, string message)
        {
            if (code < 0)
            {
                var bytes = Encoding.UTF8.GetBytes(message);
                bytes.AsSpan(0, System.Math.Min(bytes.Length, output.Length)).CopyTo(output);
            }

            return code;
        }
    }
}
