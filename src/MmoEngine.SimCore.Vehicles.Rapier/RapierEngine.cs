using System;
using System.Buffers.Binary;
using System.Text;
using MmoEngine.SimCore.Geometry;

namespace MmoEngine.SimCore.Vehicles.Rapier;

/// <summary>
/// Rapier behind <see cref="IVehicleEngine"/> (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#native-abi;
/// research.md R12, R13): the marshalling of the shared byte ABI over the binding its factory was given, the same code in
/// the server and browser builds. Rapier's shim is not built while its fit check fails criterion (c), so no host
/// constructs this engine; it is covered through a fake binding (research R28).
/// </summary>
/// <remarks>
/// <para>
/// <b>Identity</b>: before its first load payload crosses, the engine checks the shim: <c>veh_abi_version()</c> must be
/// <see cref="SupportedAbiVersion"/> and <c>veh_identity</c> must return exactly <see cref="RapierSettings.NativeIdentity"/>,
/// its length and every byte, compared ordinally. Any other shim is <see cref="EngineResultCode.LoadRefused"/>
/// (<see cref="AbiVersionDetail"/> or <see cref="NativeIdentityDetail"/>) and no payload reaches it. A shim that passed is
/// not asked again.
/// </para>
/// <para>
/// <b>Load</b>: <c>"VEHL"</c>, <c>u16</c> version 1, <c>u16</c> reserved 0; the vehicle block (<c>u32 maxVehicles</c>, then
/// <c>f32</c> gravity, mass, the three inertia diagonals, the three half-extents, <c>chassisOffsetY</c>,
/// <c>chassisFriction</c>); <c>u16 count</c> and <see cref="RapierSettings.Rows"/> as <c>{u16 id, u32 bits}</c> entries in
/// ascending ID; <c>u32 triangleCount</c>; then each triangle as its nine vertex components and a <c>u8</c> kind. Every
/// value is little-endian with no padding, and every float crosses as its raw bits.
/// </para>
/// <para>
/// <b>Begin</b>: <c>u32 count</c>, then each vehicle ID. <b>Step</b>: <c>u32 substepLengthBits</c>, <c>u32 count</c>, then
/// one 56-byte record per body (<c>u32 id</c>, then position, orientation x, y, z, w, linear and angular velocity as 13
/// <c>f32</c> raw bits, written and read with <see cref="BinaryPrimitives"/>, so no float is converted); the shim writes
/// back <c>u32 count</c> and the records.
/// </para>
/// <para>
/// <b>Returns</b>: a negative return from <c>veh_load</c> or <c>veh_begin</c> is <see cref="EngineResultCode.LoadRefused"/>
/// and one from <c>veh_step</c> is <see cref="EngineResultCode.Faulted"/>, each with the returned code as
/// <see cref="EngineResult.EngineDetail"/>, except <c>veh_step</c>'s −4 (engine fault), whose detail is the <c>i32
/// engineCode</c> the shim wrote at the start of <c>out</c>. The adapter's own refusals carry positive details:
/// <see cref="AbiVersionDetail"/>, <see cref="NativeIdentityDetail"/>, <see cref="NotLoadedDetail"/>,
/// <see cref="BodiesDetail"/> and <see cref="ReplyDetail"/>.
/// </para>
/// <para>
/// <b>Allocation</b> (FR-025): <see cref="Load"/> and <see cref="Begin"/> may allocate; <see cref="Load"/> sizes the step
/// buffers for the configuration's <c>maxVehicles</c>, so <see cref="Step"/> allocates nothing.
/// <b>Ownership</b> (contracts/engine-adapter.md#interface): the shim keeps no handle and its next <c>veh_load</c> replaces
/// the loaded world, so <see cref="Dispose"/> releases nothing and makes no call.
/// </para>
/// </remarks>
public sealed class RapierEngine : IVehicleEngine
{
    /// <summary>The ABI version this adapter speaks (<c>veh_abi_version()</c>).</summary>
    public const int SupportedAbiVersion = 1;

    /// <summary><see cref="Load"/>: the shim's ABI version is not <see cref="SupportedAbiVersion"/>.</summary>
    public const int AbiVersionDetail = 1;

    /// <summary><see cref="Load"/>: the shim's identity is not <see cref="RapierSettings.NativeIdentity"/>.</summary>
    public const int NativeIdentityDetail = 2;

    /// <summary><see cref="Step"/> before a <see cref="Load"/> succeeded.</summary>
    public const int NotLoadedDetail = 3;

    /// <summary><see cref="Step"/>: more bodies than the configuration's <c>maxVehicles</c>, or an output of another length than the input.</summary>
    public const int BodiesDetail = 4;

    /// <summary><see cref="Step"/>: the shim wrote back something other than one record per body sent, with the same IDs.</summary>
    public const int ReplyDetail = 5;

    /// <summary><c>veh_step</c>'s engine fault, after which <c>out</c> holds <c>i32 engineCode</c>.</summary>
    private const int EngineFaultReturn = -4;

    /// <summary>The load payload's format version.</summary>
    private const ushort LoadPayloadVersion = 1;

    /// <summary>
    /// <c>"VEHL"</c> read as a little-endian <c>u32</c>. Written as a number, not a UTF-8 literal, whose data the compiler
    /// would put in a generated type that is neither engine call nor marshalling (FR-033, <c>EngineNeutralityTests</c>).
    /// </summary>
    private const uint LoadPayloadMagic = 0x4C484556;

    /// <summary>The header: <c>"VEHL"</c>, <c>u16</c> version, <c>u16</c> reserved.</summary>
    private const int HeaderLength = 8;

    /// <summary>The vehicle block: <c>u32 maxVehicles</c> and ten <c>f32</c>.</summary>
    private const int VehicleBlockLength = 44;

    /// <summary>One settings entry: <c>u16 id</c>, <c>u32 bits</c>.</summary>
    private const int SettingEntryLength = 6;

    /// <summary>One triangle: nine <c>f32</c> and a <c>u8</c> kind.</summary>
    private const int TriangleLength = 37;

    /// <summary>One body record: <c>u32 id</c> and 13 <c>f32</c>.</summary>
    private const int BodyRecordLength = 56;

    /// <summary>A step input's head: <c>u32 substepLengthBits</c>, <c>u32 count</c>.</summary>
    private const int StepInputHeadLength = 8;

    /// <summary>A step output's head: <c>u32 count</c>.</summary>
    private const int StepOutputHeadLength = 4;

    /// <summary>The room given to a load or begin call's error message.</summary>
    private const int MessageCapacity = 1024;

    private static readonly EngineResult Ok = new(EngineResultCode.Ok, 0);

    /// <summary><see cref="RapierSettings.NativeIdentity"/> as the UTF-8 bytes <c>veh_identity</c> must return.</summary>
    private static readonly byte[] NativeIdentityBytes = Encoding.UTF8.GetBytes(RapierSettings.NativeIdentity);

    private readonly IVehicleEngineCalls _calls;

    /// <summary>Where a load or begin call writes its error message, which the adapter does not read.</summary>
    private readonly byte[] _message = new byte[MessageCapacity];

    private bool _shimChecked;

    private int _maxVehicles;

    private byte[]? _stepInput;

    private byte[]? _stepOutput;

    /// <summary>An unloaded engine over <paramref name="calls"/>, reporting <paramref name="identity"/>.</summary>
    internal RapierEngine(IVehicleEngineCalls calls, EngineIdentity identity)
    {
        _calls = calls;
        Identity = identity;
    }

    /// <inheritdoc />
    public EngineIdentity Identity { get; }

    /// <summary>
    /// Checks the shim once, then sends the load payload; on any refusal the step buffers are dropped, so a step before
    /// the next successful load is <see cref="NotLoadedDetail"/>.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="config"/> is null.</exception>
    public EngineResult Load(ReadOnlySpan<StaticTriangle> triangles, CompiledVehicleConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        _stepInput = null;
        _stepOutput = null;
        if (!_shimChecked)
        {
            if (_calls.AbiVersion() != SupportedAbiVersion)
            {
                return new EngineResult(EngineResultCode.LoadRefused, AbiVersionDetail);
            }

            var identity = new byte[NativeIdentityBytes.Length + 1];
            var length = _calls.Identity(identity);
            if (length != NativeIdentityBytes.Length || !identity.AsSpan(0, length).SequenceEqual(NativeIdentityBytes))
            {
                return new EngineResult(EngineResultCode.LoadRefused, NativeIdentityDetail);
            }

            _shimChecked = true;
        }

        var payload = LoadPayload(triangles, config);
        var returned = _calls.Load(payload, _message);
        if (returned != 0)
        {
            return new EngineResult(EngineResultCode.LoadRefused, returned);
        }

        _maxVehicles = config.MaxVehicles;
        _stepInput = new byte[checked(StepInputHeadLength + (_maxVehicles * BodyRecordLength))];
        _stepOutput = new byte[checked(StepOutputHeadLength + (_maxVehicles * BodyRecordLength))];
        return Ok;
    }

    /// <summary>Sends <c>u32 count</c> and the vehicle IDs; a refusal is <see cref="EngineResultCode.LoadRefused"/> with the shim's code.</summary>
    public EngineResult Begin(ReadOnlySpan<uint> vehicleIds)
    {
        var input = new byte[checked(4 + (vehicleIds.Length * 4))];
        BinaryPrimitives.WriteUInt32LittleEndian(input, (uint)vehicleIds.Length);
        for (var i = 0; i < vehicleIds.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(input.AsSpan(4 + (i * 4)), vehicleIds[i]);
        }

        var returned = _calls.Begin(input, _message);
        return returned == 0 ? Ok : new EngineResult(EngineResultCode.LoadRefused, returned);
    }

    /// <summary>
    /// One substep: the bodies' records and the substep length's bits out, the shim's records back into
    /// <paramref name="bodiesOut"/>, in the buffers <see cref="Load"/> sized.
    /// </summary>
    public EngineResult Step(ReadOnlySpan<VehicleBody> bodiesIn, Span<VehicleBody> bodiesOut, float substepLength)
    {
        if (_stepInput is null || _stepOutput is null)
        {
            return new EngineResult(EngineResultCode.Faulted, NotLoadedDetail);
        }

        var count = bodiesIn.Length;
        if (count > _maxVehicles || bodiesOut.Length != count)
        {
            return new EngineResult(EngineResultCode.Faulted, BodiesDetail);
        }

        var input = _stepInput.AsSpan(0, StepInputHeadLength + (count * BodyRecordLength));
        BinaryPrimitives.WriteUInt32LittleEndian(input, BitConverter.SingleToUInt32Bits(substepLength));
        BinaryPrimitives.WriteUInt32LittleEndian(input[4..], (uint)count);
        for (var i = 0; i < count; i++)
        {
            WriteBody(input.Slice(StepInputHeadLength + (i * BodyRecordLength), BodyRecordLength), bodiesIn[i]);
        }

        var output = _stepOutput.AsSpan(0, StepOutputHeadLength + (count * BodyRecordLength));
        var returned = _calls.Step(input, output);
        if (returned == EngineFaultReturn)
        {
            return new EngineResult(EngineResultCode.Faulted, BinaryPrimitives.ReadInt32LittleEndian(output));
        }

        if (returned < 0)
        {
            return new EngineResult(EngineResultCode.Faulted, returned);
        }

        if (returned != output.Length || BinaryPrimitives.ReadUInt32LittleEndian(output) != (uint)count)
        {
            return new EngineResult(EngineResultCode.Faulted, ReplyDetail);
        }

        for (var i = 0; i < count; i++)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(output[(StepOutputHeadLength + (i * BodyRecordLength))..]) != bodiesIn[i].Id)
            {
                return new EngineResult(EngineResultCode.Faulted, ReplyDetail);
            }
        }

        for (var i = 0; i < count; i++)
        {
            bodiesOut[i] = ReadBody(output.Slice(StepOutputHeadLength + (i * BodyRecordLength), BodyRecordLength));
        }

        return Ok;
    }

    /// <summary>Releases nothing: the shim keeps no handle, and the adapter's buffers are managed memory.</summary>
    public void Dispose()
    {
    }

    /// <summary>The load payload of contracts/engine-adapter.md#native-abi for <paramref name="triangles"/> and <paramref name="config"/>.</summary>
    private static byte[] LoadPayload(ReadOnlySpan<StaticTriangle> triangles, CompiledVehicleConfig config)
    {
        var rows = RapierSettings.Rows;
        var settingsAt = HeaderLength + VehicleBlockLength;
        var trianglesAt = settingsAt + 2 + (rows.Count * SettingEntryLength);
        var payload = new byte[checked(trianglesAt + 4 + (triangles.Length * TriangleLength))];
        var span = payload.AsSpan();

        BinaryPrimitives.WriteUInt32LittleEndian(span, LoadPayloadMagic);
        BinaryPrimitives.WriteUInt16LittleEndian(span[4..], LoadPayloadVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(span[6..], 0);

        BinaryPrimitives.WriteUInt32LittleEndian(span[HeaderLength..], (uint)config.MaxVehicles);
        var at = HeaderLength + 4;
        at = WriteFloat(span, at, config.Gravity);
        at = WriteFloat(span, at, config.MassKg);
        at = WriteFloat(span, at, config.Inertia.X);
        at = WriteFloat(span, at, config.Inertia.Y);
        at = WriteFloat(span, at, config.Inertia.Z);
        at = WriteFloat(span, at, config.ChassisHalfExtents.X);
        at = WriteFloat(span, at, config.ChassisHalfExtents.Y);
        at = WriteFloat(span, at, config.ChassisHalfExtents.Z);
        at = WriteFloat(span, at, config.ChassisOffsetY);
        WriteFloat(span, at, config.ChassisFriction);

        BinaryPrimitives.WriteUInt16LittleEndian(span[settingsAt..], (ushort)rows.Count);
        for (var i = 0; i < rows.Count; i++)
        {
            var entry = span[(settingsAt + 2 + (i * SettingEntryLength))..];
            BinaryPrimitives.WriteUInt16LittleEndian(entry, rows[i].Id);
            BinaryPrimitives.WriteUInt32LittleEndian(entry[2..], rows[i].Bits);
        }

        BinaryPrimitives.WriteUInt32LittleEndian(span[trianglesAt..], (uint)triangles.Length);
        for (var i = 0; i < triangles.Length; i++)
        {
            var triangle = triangles[i];
            var t = trianglesAt + 4 + (i * TriangleLength);
            t = WriteFloat(span, t, triangle.A.X);
            t = WriteFloat(span, t, triangle.A.Y);
            t = WriteFloat(span, t, triangle.A.Z);
            t = WriteFloat(span, t, triangle.B.X);
            t = WriteFloat(span, t, triangle.B.Y);
            t = WriteFloat(span, t, triangle.B.Z);
            t = WriteFloat(span, t, triangle.C.X);
            t = WriteFloat(span, t, triangle.C.Y);
            t = WriteFloat(span, t, triangle.C.Z);
            span[t] = (byte)triangle.Kind;
        }

        return payload;
    }

    /// <summary>Writes <paramref name="value"/>'s raw bits at <paramref name="at"/> and returns the offset after them.</summary>
    private static int WriteFloat(Span<byte> span, int at, float value)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(span[at..], BitConverter.SingleToUInt32Bits(value));
        return at + 4;
    }

    /// <summary>Reads the raw bits at <paramref name="at"/> as a float, unconverted.</summary>
    private static float ReadFloat(ReadOnlySpan<byte> span, int at) =>
        BitConverter.UInt32BitsToSingle(BinaryPrimitives.ReadUInt32LittleEndian(span[at..]));

    /// <summary>One body as its 56-byte record.</summary>
    private static void WriteBody(Span<byte> record, in VehicleBody body)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(record, body.Id);
        var at = WriteFloat(record, 4, body.Position.X);
        at = WriteFloat(record, at, body.Position.Y);
        at = WriteFloat(record, at, body.Position.Z);
        at = WriteFloat(record, at, body.Orientation.X);
        at = WriteFloat(record, at, body.Orientation.Y);
        at = WriteFloat(record, at, body.Orientation.Z);
        at = WriteFloat(record, at, body.Orientation.W);
        at = WriteFloat(record, at, body.LinearVelocity.X);
        at = WriteFloat(record, at, body.LinearVelocity.Y);
        at = WriteFloat(record, at, body.LinearVelocity.Z);
        at = WriteFloat(record, at, body.AngularVelocity.X);
        at = WriteFloat(record, at, body.AngularVelocity.Y);
        WriteFloat(record, at, body.AngularVelocity.Z);
    }

    /// <summary>One 56-byte record as a body.</summary>
    private static VehicleBody ReadBody(ReadOnlySpan<byte> record) => new()
    {
        Id = BinaryPrimitives.ReadUInt32LittleEndian(record),
        Position = new Vec3(ReadFloat(record, 4), ReadFloat(record, 8), ReadFloat(record, 12)),
        Orientation = new Quat(ReadFloat(record, 16), ReadFloat(record, 20), ReadFloat(record, 24), ReadFloat(record, 28)),
        LinearVelocity = new Vec3(ReadFloat(record, 32), ReadFloat(record, 36), ReadFloat(record, 40)),
        AngularVelocity = new Vec3(ReadFloat(record, 44), ReadFloat(record, 48), ReadFloat(record, 52)),
    };
}
