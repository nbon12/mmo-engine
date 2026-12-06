using System.Globalization;
using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Vehicles.Selection.Config;
using MmoEngine.SimCore.Vehicles.Server.Checks;

namespace MmoEngine.SimCore.Vehicles.Server;

/// <summary>
/// The windowed divergence measurement (US5, FR-022; specs/016-vehicle-physics-selection/research.md R23; tasks.md
/// T111): per step and vehicle, the errors of a build's records against the server's records of the same step, and per
/// stream, build and mode their maxima, nearest-rank p99s and the bound verdict. Tool code: it computes in
/// <see cref="double"/> from the states' <see cref="float"/> values, which no stream or record depends on.
/// </summary>
/// <remarks>
/// <para>
/// Position and linear velocity errors are Euclidean distances, m and m/s. The orientation error is the angle of the
/// rotation between the two orientations, in degrees: the angle of conj(q₁) ⊗ q₂, 2·atan2(|v|, |w|), with v's components
/// grouped so each pair cancels (x = (w₁x₂ − w₂x₁) − (y₁z₂ − z₁y₂), likewise y and z; w = w₁w₂ + (x₁x₂ + y₁y₂ + z₁z₂)).
/// It equals research R23's 2·acos(min(1, |q₁·q₂|)) for unit quaternions, is unchanged by either quaternion's scale, and
/// gives exactly 0 for q₂ = q₁ and q₂ = −q₁ whatever their norm, because the product of two floats is exact in double
/// (plan.md, Decisions made during implementation, T107 and T108). So identical records give errors of exactly 0 (US5
/// scenario 5), and q and −q are the same orientation.
/// </para>
/// <para>
/// A statistic's maximum names the first sample, in sample order (step, then vehicle ID), that holds it, and names none
/// when the maximum is 0; its p99 is the nearest rank, the ⌈0.99 × n⌉-th smallest of the n samples, zeros included. The
/// verdict is <see cref="DivergenceVerdict.WithinBounds"/> when every position error is at most
/// <see cref="DivergenceSettings.MaxPositionErrorMetres"/> and every orientation error at most
/// <see cref="DivergenceSettings.MaxOrientationErrorDeg"/>, both bounds inclusive and read as the doubles nearest their
/// decimals; the linear velocity error is reported and never bounded (US5 scenario 4). A result needs at least one
/// sample: a measurement over no vehicle and step shows nothing, so <see cref="Summarize"/> refuses it rather than call
/// it within bounds.
/// </para>
/// </remarks>
public static class DivergenceMeasurement
{
    /// <summary>The step record layout of a version 2 stream's records and windows.</summary>
    private const int RecordLayout = 2;

    private const double DegreesPerRadian = 180.0 / System.Math.PI;

    /// <summary>
    /// The window W = ⌈<paramref name="windowSeconds"/> × <paramref name="stepHz"/>⌉ steps, computed in
    /// <see cref="decimal"/> (FR-022): 10, 15 and 30 at 20, 30 and 60 Hz for 0.5 s, and 13 at 25 Hz.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A value is not positive, or the window has more steps than an <see cref="int"/> holds.</exception>
    public static int WindowSteps(decimal windowSeconds, int stepHz)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(windowSeconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(stepHz);
        var steps = decimal.Ceiling(windowSeconds * stepHz);
        return steps <= int.MaxValue
            ? (int)steps
            : throw new ArgumentOutOfRangeException(nameof(windowSeconds), windowSeconds, "The window holds more steps than an Int32.");
    }

    /// <summary>
    /// One sample per step and vehicle of <paramref name="buildRecords"/>, in their order (step order, then the states'
    /// ascending vehicle ID order), each pairing the build's record with the server's record of the same step and each
    /// vehicle with the server's vehicle of the same ID. Both are a version 2 stream's step records in layout 2, back to
    /// back (a build's windows, concatenated, are such records).
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The bytes are not whole layout 2 records of canonical version 2 states; the server's records repeat a step; a
    /// build record's step has no server record; or a build state's vehicle IDs are not the server state's.
    /// </exception>
    public static IReadOnlyList<DivergenceSample> Errors(ReadOnlySpan<byte> serverRecords, ReadOnlySpan<byte> buildRecords)
    {
        var server = new Dictionary<uint, CheckFrame>();
        foreach (var frame in Frames(serverRecords, nameof(serverRecords)))
        {
            if (!server.TryAdd(frame.Step, frame))
            {
                throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"The server's records hold step {frame.Step} twice."), nameof(serverRecords));
            }
        }

        var samples = new List<DivergenceSample>();
        foreach (var build in Frames(buildRecords, nameof(buildRecords)))
        {
            if (!server.TryGetValue(build.Step, out var reference))
            {
                throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"The build's record of step {build.Step} has no server record of that step."), nameof(buildRecords));
            }

            if (!build.Vehicles.Select(v => v.Id).SequenceEqual(reference.Vehicles.Select(v => v.Id)))
            {
                throw new ArgumentException(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"At step {build.Step} the build's vehicles are [{string.Join(", ", build.Vehicles.Select(v => v.Id))}] and the server's [{string.Join(", ", reference.Vehicles.Select(v => v.Id))}]."),
                    nameof(buildRecords));
            }

            for (var v = 0; v < build.Vehicles.Length; v++)
            {
                var b = build.Vehicles[v];
                var s = reference.Vehicles[v];
                samples.Add(new DivergenceSample(
                    build.Step,
                    b.Id,
                    Distance(s.Position, b.Position),
                    OrientationDegrees(s.Orientation, b.Orientation),
                    Distance(s.LinearVelocity, b.LinearVelocity)));
            }
        }

        return samples;
    }

    /// <summary>
    /// The result of <paramref name="samples"/> for one stream, build and mode: each quantity's maximum, with the step and
    /// vehicle of the first sample that holds it (none when it is 0), and its nearest-rank p99; and the verdict under
    /// <paramref name="bounds"/>.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// A name is null or empty, <paramref name="windowSteps"/> is not positive, there is no sample (a measurement over no
    /// vehicle and step shows nothing, so it is never within bounds), or a sample's error is negative or not finite.
    /// </exception>
    public static DivergenceResult Summarize(string mode, string build, string stream, int windowSteps, IReadOnlyList<DivergenceSample> samples, DivergenceSettings bounds)
    {
        ArgumentException.ThrowIfNullOrEmpty(mode);
        ArgumentException.ThrowIfNullOrEmpty(build);
        ArgumentException.ThrowIfNullOrEmpty(stream);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(windowSteps);
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(bounds);
        if (samples.Count == 0)
        {
            throw new ArgumentException("There is no sample: a measurement over no vehicle and step shows nothing, so it is never within bounds.", nameof(samples));
        }

        foreach (var sample in samples)
        {
            if (!IsError(sample.Position) || !IsError(sample.Orientation) || !IsError(sample.LinearVelocity))
            {
                throw new ArgumentException(
                    string.Create(CultureInfo.InvariantCulture, $"The sample of step {sample.Step}, vehicle {sample.Vehicle} has an error that is negative or not finite."),
                    nameof(samples));
            }
        }

        var position = Statistic(samples, static sample => sample.Position);
        var orientation = Statistic(samples, static sample => sample.Orientation);
        var linearVelocity = Statistic(samples, static sample => sample.LinearVelocity);
        var within = position.Max <= Bound(bounds.MaxPositionErrorMetres) && orientation.Max <= Bound(bounds.MaxOrientationErrorDeg);
        return new DivergenceResult(
            mode,
            build,
            stream,
            windowSteps,
            position,
            orientation,
            linearVelocity,
            within ? DivergenceVerdict.WithinBounds : DivergenceVerdict.BeyondBounds);
    }

    /// <summary><see cref="Summarize"/> over <see cref="Errors"/> of <paramref name="serverRecords"/> and <paramref name="buildRecords"/>.</summary>
    /// <exception cref="ArgumentException">As <see cref="Errors"/> and <see cref="Summarize"/>.</exception>
    public static DivergenceResult Measure(
        string mode,
        string build,
        string stream,
        int windowSteps,
        ReadOnlySpan<byte> serverRecords,
        ReadOnlySpan<byte> buildRecords,
        DivergenceSettings bounds) =>
        Summarize(mode, build, stream, windowSteps, Errors(serverRecords, buildRecords), bounds);

    /// <summary>The decoded states of <paramref name="records"/>, in order.</summary>
    private static List<CheckFrame> Frames(ReadOnlySpan<byte> records, string parameter)
    {
        var frames = new List<CheckFrame>();
        var offset = 0;
        while (offset < records.Length)
        {
            if (!Batch.StepRecord.TryRead(records[offset..], RecordLayout, out var step, out var state, out _, out _, out var length))
            {
                throw new ArgumentException(
                    string.Create(CultureInfo.InvariantCulture, $"The layout {RecordLayout} record at byte {offset} runs past the end of the {records.Length} bytes of records."),
                    parameter);
            }

            CheckFrame frame;
            try
            {
                frame = CheckStates.Decode(state);
            }
            catch (ArgumentException ex)
            {
                throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"The state of step {step}, at byte {offset}: {ex.Message}"), parameter, ex);
            }

            if (frame.Step != step)
            {
                throw new ArgumentException(
                    string.Create(CultureInfo.InvariantCulture, $"The record at byte {offset} is step {step}, but its state is step {frame.Step}."),
                    parameter);
            }

            frames.Add(frame);
            offset += length;
        }

        return frames;
    }

    /// <summary>One quantity's statistic over <paramref name="samples"/>, of which <see cref="Summarize"/> has checked there is at least one.</summary>
    private static DivergenceStatistic Statistic(IReadOnlyList<DivergenceSample> samples, Func<DivergenceSample, double> error)
    {
        var values = new double[samples.Count];
        var max = 0.0;
        var at = -1;
        for (var i = 0; i < samples.Count; i++)
        {
            values[i] = error(samples[i]);
            if (values[i] > max)
            {
                max = values[i];
                at = i;
            }
        }

        Array.Sort(values);

        // Nearest rank: the ⌈0.99 × n⌉-th smallest, ⌈99n / 100⌉ in integers.
        var rank = (int)(((99L * values.Length) + 99L) / 100L);
        var p99 = values[rank - 1];
        return at < 0
            ? new DivergenceStatistic(max, p99, null, null)
            : new DivergenceStatistic(max, p99, samples[at].Step, samples[at].Vehicle);
    }

    private static bool IsError(double value) => double.IsFinite(value) && value >= 0.0;

    /// <summary>The double nearest the bound's decimal value, through its invariant text.</summary>
    private static double Bound(decimal bound) => double.Parse(bound.ToString(CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture);

    private static double Distance(Vec3 a, Vec3 b)
    {
        double dx = (double)b.X - a.X, dy = (double)b.Y - a.Y, dz = (double)b.Z - a.Z;
        return System.Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
    }

    /// <summary>
    /// The angle of the rotation from <paramref name="a"/> to <paramref name="b"/>, degrees: 2·atan2(|v|, |w|) of
    /// conj(a) ⊗ b, each component of v grouped so that its pairs cancel exactly when b is a or −a.
    /// </summary>
    private static double OrientationDegrees(Quat a, Quat b)
    {
        double x1 = a.X, y1 = a.Y, z1 = a.Z, w1 = a.W;
        double x2 = b.X, y2 = b.Y, z2 = b.Z, w2 = b.W;
        var x = ((w1 * x2) - (w2 * x1)) - ((y1 * z2) - (z1 * y2));
        var y = ((w1 * y2) - (w2 * y1)) - ((z1 * x2) - (x1 * z2));
        var z = ((w1 * z2) - (w2 * z1)) - ((x1 * y2) - (y1 * x2));
        var w = (w1 * w2) + ((x1 * x2) + (y1 * y2) + (z1 * z2));
        var v = System.Math.Sqrt((x * x) + (y * y) + (z * z));
        return 2.0 * System.Math.Atan2(v, System.Math.Abs(w)) * DegreesPerRadian;
    }
}

/// <summary>A divergence result's bound verdict (US5 scenario 4).</summary>
public enum DivergenceVerdict
{
    /// <summary>Every position and orientation error is within its bound.</summary>
    WithinBounds,

    /// <summary>A position or orientation error is beyond its bound.</summary>
    BeyondBounds,
}

/// <summary>
/// One vehicle's errors at one step: <see cref="Vehicle"/> is its ID; <see cref="Position"/> the distance between the
/// two centres of mass, m; <see cref="Orientation"/> the angle between the two orientations, degrees, q and −q being the
/// same; <see cref="LinearVelocity"/> the distance between the two linear velocities, m/s.
/// </summary>
public readonly record struct DivergenceSample(uint Step, uint Vehicle, double Position, double Orientation, double LinearVelocity);

/// <summary>
/// One quantity of a result: the largest error, its nearest-rank p99, and the step and vehicle ID of the first sample
/// holding the largest error, both null when it is 0.
/// </summary>
public sealed record DivergenceStatistic(double Max, double P99, uint? Step, uint? Vehicle);

/// <summary>
/// One stream's divergence on one required build in one mode: the selection report's <c>divergence[]</c> entry
/// (specs/016-vehicle-physics-selection/contracts/selection-report.md), members in its order. A
/// <see cref="DivergenceVerdict.BeyondBounds"/> result names the stream, step, vehicle and value through
/// <see cref="Stream"/> and the exceeded quantity's <see cref="DivergenceStatistic.Step"/>,
/// <see cref="DivergenceStatistic.Vehicle"/> and <see cref="DivergenceStatistic.Max"/>.
/// </summary>
public sealed record DivergenceResult(
    string Mode,
    string Build,
    string Stream,
    int WindowSteps,
    DivergenceStatistic Position,
    DivergenceStatistic Orientation,
    DivergenceStatistic LinearVelocity,
    DivergenceVerdict Verdict);
