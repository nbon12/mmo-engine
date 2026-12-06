using System.Globalization;
using System.Text.Json;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Config;
using MmoEngine.SimCore.Vehicles.Server;
using MmoEngine.SimCore.Vehicles.Tests.Support;

namespace MmoEngine.SimCore.Vehicles.Tests.Divergence;

/// <summary>
/// The windowed divergence measurement (US5 scenarios 2 to 5, FR-022; specs/016-vehicle-physics-selection/spec.md,
/// research R23; tasks.md T107, T108, T111). Scenario 3: "Given two record sets whose only difference is a known
/// offset of one vehicle (0.03 m in position and 0.5 degrees in orientation), When the divergence is measured, Then
/// the reported errors equal those offsets within 1e-4 m and 1e-3 degrees." Scenario 2: "Given the measurement's
/// results, When the report is written, Then it gives, for each stream, required build and build mode, the maximum
/// and p99 of each error, and the step and vehicle of each maximum." Scenario 4: "Given results in which every
/// window's maximum position error is at most 0.05 m and maximum orientation error at most 1 degree, on every stream
/// and required build of a build mode, When the bounds are applied, Then Bepu is within bounds in that mode. Given
/// one step beyond either bound, Then Bepu is beyond bounds in that mode, and the report names the stream, step,
/// vehicle and value. Linear velocity error is reported and not bounded." Scenario 5: "Given a candidate whose
/// browser and server records are identical, When its divergence is measured, Then every error is exactly 0."
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call beyond the contracts, settled here (tasks.md T107, T108, T111), in
/// <c>src/MmoEngine.SimCore.Vehicles.Server/DivergenceMeasurement.cs</c>, namespace
/// <c>MmoEngine.SimCore.Vehicles.Server</c>, tool code that computes in <see cref="double"/> (research R23):
/// </para>
/// <list type="bullet">
/// <item><c>DivergenceMeasurement.WindowSteps(decimal windowSeconds, int stepHz)</c>: the window
/// W = ⌈<c>windowSeconds</c> × <c>stepHz</c>⌉ steps, computed in <see cref="decimal"/> (FR-022).</item>
/// <item><c>DivergenceMeasurement.Errors(ReadOnlySpan&lt;byte&gt; serverRecords, ReadOnlySpan&lt;byte&gt; buildRecords)</c>:
/// both are a version 2 stream's step records in layout 2, back to back (contracts/vehicle-formats.md#step-record-version-2;
/// a build's windows, concatenated, are such records); it returns an <c>IReadOnlyList&lt;DivergenceSample&gt;</c>
/// with one sample per vehicle and step, in step order and then in the states' ascending vehicle ID order, each
/// pairing the build's record with the server's record of the same step and each vehicle with the server's
/// vehicle of the same ID.</item>
/// <item><c>public readonly record struct DivergenceSample(uint Step, uint Vehicle, double Position, double Orientation, double LinearVelocity)</c>:
/// <c>Vehicle</c> is the vehicle's ID; <c>Position</c> the Euclidean distance between the two centres of mass, m;
/// <c>Orientation</c> the angle of the rotation between the two orientations, degrees, with q and −q the same
/// orientation (research R23's 2·acos(min(1, |q₁·q₂|))); <c>LinearVelocity</c> the Euclidean distance between the
/// two linear velocities, m/s.</item>
/// <item><c>DivergenceMeasurement.Summarize(string mode, string build, string stream, int windowSteps, IReadOnlyList&lt;DivergenceSample&gt; samples, DivergenceSettings bounds)</c>
/// and <c>DivergenceMeasurement.Measure(string mode, string build, string stream, int windowSteps, ReadOnlySpan&lt;byte&gt; serverRecords, ReadOnlySpan&lt;byte&gt; buildRecords, DivergenceSettings bounds)</c>,
/// which is <c>Summarize</c> over <c>Errors(serverRecords, buildRecords)</c>: a <c>DivergenceResult</c> with
/// <c>Mode</c>, <c>Build</c>, <c>Stream</c> and <c>WindowSteps</c> as given, a <c>DivergenceStatistic</c> for each
/// of <c>Position</c>, <c>Orientation</c> and <c>LinearVelocity</c>, and <c>Verdict</c>, a
/// <c>DivergenceVerdict</c>: <c>WithinBounds</c> when every sample's position error is at most
/// <c>bounds.MaxPositionErrorMetres</c> and its orientation error at most <c>bounds.MaxOrientationErrorDeg</c>
/// (so every window's maximum is), else <c>BeyondBounds</c>; the linear velocity error is never bounded. These are
/// the members of a <c>divergence[]</c> entry of the selection report (contracts/selection-report.md:
/// <c>mode</c>, <c>build</c>, <c>stream</c>, <c>windowSteps</c>, <c>position</c>, <c>orientation</c>,
/// <c>linearVelocity</c>, <c>verdict</c>).</item>
/// <item><c>DivergenceStatistic</c> has <c>double Max</c>, <c>double P99</c>, <c>uint? Step</c> and
/// <c>uint? Vehicle</c>: the largest error, the nearest-rank p99 (the ⌈0.99 × n⌉-th smallest of the n samples,
/// zeros included), and the step and vehicle ID of a sample with the largest error, both null when the largest
/// error is 0 (as the report's example writes <c>"step": null, "vehicle": null</c> beside a <c>max</c> of 0).
/// A <c>BeyondBounds</c> result names the stream, step, vehicle and value through its <c>Stream</c> and the
/// exceeded quantity's <c>Step</c>, <c>Vehicle</c> and <c>Max</c>, as its report entry does.</item>
/// </list>
/// <para>
/// Scenario 5 asks for exactly 0, and the identical records of a real engine hold quaternions whose |q|² in
/// double is not 1: for a yaw of 90° in float, (0, 0.70710677, 0, 0.70710677), |q|² is 0.99999997 and
/// 2·acos(|q·q|) is 0.03°, and dividing by both norms still leaves 1.7e-6°. So
/// <see cref="IdenticalRecordsGiveExactlyZero"/>, <see cref="QAndMinusQAreTheSameOrientation"/> and
/// <see cref="AKnownOffsetIsReportedWithinItsTolerance"/> (whose other vehicles are identical, one of them that
/// yaw) hold the measurement to an orientation error that is exactly 0 for equal or sign-flipped quaternions.
/// 2·atan2(|v|, |w|) of conj(q₁) ⊗ q₂ equals R23's formula for unit quaternions, but it is exact only when
/// v's components are grouped so that each pair cancels: x = (w₁x₂ − w₂x₁) − (y₁z₂ − z₁y₂), and likewise
/// for y and z, gives v = 0 exactly for q₂ = ±q₁. Summed left to right, as the general Hamilton product is,
/// it leaves about 1e-15° for a general quaternion such as the known-offset pair's q_s. A check that the two
/// quaternions are bitwise equal or bitwise negated (−0 canonicalized) before any formula is exact too.
/// Every nonzero orientation these tests measure is checked against its nominal angle within 1e-3°, which
/// R23's formula, its normalised form and the grouped atan2 form all meet on these inputs.
/// </para>
/// <para>
/// Scenario 3 runs on the committed pair <c>simcore/vehicles/fixtures/divergence/known-offset.{server,browser}.records</c>,
/// opened read-only and written by <see cref="DivergenceFixtures.Write"/> (see its remarks). The other tests build
/// their records in process with <see cref="SyntheticTrajectories"/>, or run a committed stream of the fixture
/// engine and of Bepu (<see cref="VehicleRuns"/>), or give <c>Summarize</c> the samples themselves (scenario 4's
/// Given is results, and its When is the bounds applied to them). The bounds and the window are the committed
/// <c>simcore/vehicles/selection.json</c>'s: 0.05 m, 1° and 0.5 s.
/// </para>
/// </remarks>
public sealed class DivergenceMeasurementTests
{
    private const string Mode = "interp-prebuilt";
    private const string Build = "chromium-worker";

    /// <summary>Scenario 3's position tolerance, m.</summary>
    private const double PositionTolerance = 1e-4;

    /// <summary>Scenario 3's orientation tolerance, degrees; every nonzero orientation here is held to it.</summary>
    private const double OrientationTolerance = 1e-3;

    /// <summary>The committed <c>simcore/vehicles/selection.json</c>, checked.</summary>
    private static readonly Lazy<SelectionConfig> Thresholds = new(LoadSelection);

    /// <summary>The members of a written <c>divergence[]</c> entry, in order (contracts/selection-report.md).</summary>
    private static readonly string[] EntryMembers = ["mode", "build", "stream", "windowSteps", "position", "orientation", "linearVelocity", "verdict"];

    /// <summary>The members of each written quantity, in order.</summary>
    private static readonly string[] QuantityMembers = ["max", "p99", "step", "vehicle"];

    /// <summary>The quantities a sample and a result hold.</summary>
    private enum Quantity
    {
        Position,
        Orientation,
        LinearVelocity,
    }

    // ---------------------------------------------------------------- scenario 3 (T107)

    /// <summary>
    /// US5 scenario 3: Given the committed pair <c>known-offset</c>, whose only difference is vehicle 2 offset by
    /// 0.03 m in position and 0.5° in orientation at steps 16 to 30 (checked first, from the decoded states, to
    /// within 1e-6 m and 1e-5° of those offsets), When the divergence is measured, Then at vehicle 2 and every step
    /// of the offset the position error equals 0.03 within 1e-4 m and the orientation error 0.5 within 1e-3°, with
    /// no linear velocity error; every other vehicle and step has all three errors exactly 0; and the result
    /// reports those offsets as its position and orientation maximum and p99 at vehicle 2 and a step of the offset,
    /// no linear velocity error, and <c>WithinBounds</c>.
    /// </summary>
    [Fact]
    public void AKnownOffsetIsReportedWithinItsTolerance()
    {
        var serverRecords = DivergenceFixtures.ReadCommitted(DivergenceFixtures.ServerFile(DivergenceFixtures.KnownOffset));
        var browserRecords = DivergenceFixtures.ReadCommitted(DivergenceFixtures.BrowserFile(DivergenceFixtures.KnownOffset));
        AssertOnlyTheKnownOffsetDiffers(VehicleRuns.ReadRecords(serverRecords), VehicleRuns.ReadRecords(browserRecords));

        var samples = DivergenceMeasurement.Errors(serverRecords, browserRecords);

        AssertOneSamplePerVehicleAndStep(samples, 1, DivergenceFixtures.KnownOffsetStepCount, DivergenceFixtures.KnownOffsetVehicles);
        var offsetSamples = 0;
        foreach (var sample in samples)
        {
            if (sample.Vehicle == DivergenceFixtures.KnownOffsetVehicle && DivergenceFixtures.IsOffsetStep(sample.Step))
            {
                offsetSamples++;
                Assert.Equal(DivergenceFixtures.KnownOffsetPositionMetres, sample.Position, PositionTolerance);
                Assert.Equal(DivergenceFixtures.KnownOffsetOrientationDegrees, sample.Orientation, OrientationTolerance);
                Assert.Equal(0.0, sample.LinearVelocity);
            }
            else
            {
                AssertZero(sample);
            }
        }

        Assert.Equal((int)(DivergenceFixtures.KnownOffsetLastStep - DivergenceFixtures.KnownOffsetFirstStep + 1), offsetSamples);

        var window = DivergenceMeasurement.WindowSteps(Thresholds.Value.Divergence.WindowSeconds, DivergenceFixtures.KnownOffsetStepHz);
        var result = DivergenceMeasurement.Measure(
            Mode, Build, DivergenceFixtures.KnownOffset, window, serverRecords, browserRecords, Thresholds.Value.Divergence);

        Assert.Equal((Mode, Build, DivergenceFixtures.KnownOffset, 15), (result.Mode, result.Build, result.Stream, result.WindowSteps));
        AssertKnownOffsetStatistic(result.Position, DivergenceFixtures.KnownOffsetPositionMetres, PositionTolerance);
        AssertKnownOffsetStatistic(result.Orientation, DivergenceFixtures.KnownOffsetOrientationDegrees, OrientationTolerance);
        AssertNoError(result.LinearVelocity);
        Assert.Equal(DivergenceVerdict.WithinBounds, result.Verdict);
    }

    // ---------------------------------------------------------------- scenario 2 (T108)

    /// <summary>Rows for <see cref="MaximaAndP99NameTheirStepAndVehicle"/>, by name.</summary>
    public static TheoryData<string> MaximaCases => [.. MaximaRows.Select(row => row.Name)];

    /// <summary>
    /// US5 scenario 2: Given a pair built for the row's stream, build and mode whose only differences are errors
    /// placed at known steps and vehicles (exact dyadic position and linear velocity offsets, and rotations of a
    /// stated angle from the identity), When the divergence is measured and the report is written, Then the result
    /// carries the row's mode, build, stream and window, and for position, orientation and linear velocity the maximum
    /// with the step and vehicle of the sample that holds it and the nearest-rank p99 over every vehicle and step; and
    /// the entry <see cref="DivergenceResultJson"/> writes for it (the selection report's <c>divergence[]</c> entry and
    /// <c>report/divergence.json</c>'s), read back as JSON, gives the same: its members in the contract's order, the
    /// row's mode, build, stream and <c>windowSteps</c>, and each quantity's <c>max</c>, <c>p99</c>, <c>step</c> and
    /// <c>vehicle</c> (the vehicle's ID). The first row has 4 vehicles × 45 steps = 180 samples, so p99 is the 179th
    /// smallest, the second largest error; the second has 5 vehicles × 60 steps from step 101 = 300 samples, so p99 is
    /// exactly the 297th smallest, the fourth largest; so a p99 written as the maximum, or the maximum as the p99, fails.
    /// Position and linear velocity are exact; orientation is within 1e-3°.
    /// </summary>
    [Theory]
    [MemberData(nameof(MaximaCases))]
    public void MaximaAndP99NameTheirStepAndVehicle(string name)
    {
        var row = MaximaRows.Single(candidate => candidate.Name == name);
        var (serverRecords, buildRecords) = PlacedPair(row);

        var samples = DivergenceMeasurement.Errors(serverRecords, buildRecords);
        AssertOneSamplePerVehicleAndStep(samples, row.InitialStep + 1, row.StepCount, [.. Enumerable.Range(1, row.VehicleCount).Select(id => (uint)id)]);

        var result = DivergenceMeasurement.Measure(
            row.Mode, row.Build, row.Stream, row.WindowSteps, serverRecords, buildRecords, Thresholds.Value.Divergence);

        Assert.Equal((row.Mode, row.Build, row.Stream, row.WindowSteps), (result.Mode, result.Build, result.Stream, result.WindowSteps));
        AssertStatistic(row.Position, result.Position, tolerance: 0.0);
        AssertStatistic(row.Orientation, result.Orientation, OrientationTolerance);
        AssertStatistic(row.LinearVelocity, result.LinearVelocity, tolerance: 0.0);

        // Each row's largest position error is above 0.05 m.
        Assert.Equal(DivergenceVerdict.BeyondBounds, result.Verdict);

        // The report is written: the entry gives the same, read as JSON rather than through DivergenceResultJson.Read.
        using var written = WrittenEntry(result);
        var entry = written.RootElement;
        Assert.Equal(
            (row.Mode, row.Build, row.Stream, row.WindowSteps, "BeyondBounds"),
            (entry.GetProperty("mode").GetString(), entry.GetProperty("build").GetString(), entry.GetProperty("stream").GetString(), entry.GetProperty("windowSteps").GetInt32(), entry.GetProperty("verdict").GetString()));
        AssertWrittenStatistic(row.Position, entry.GetProperty("position"), tolerance: 0.0);
        AssertWrittenStatistic(row.Orientation, entry.GetProperty("orientation"), OrientationTolerance);
        AssertWrittenStatistic(row.LinearVelocity, entry.GetProperty("linearVelocity"), tolerance: 0.0);
    }

    // ---------------------------------------------------------------- scenario 4 (T108)

    /// <summary>Rows for <see cref="BoundsGiveWithinOrBeyond"/>, by name.</summary>
    public static TheoryData<string> BoundsCases => [.. BoundsRows.Select(row => row.Name)];

    /// <summary>
    /// US5 scenario 4: Given results for one stream and build of a mode (2 vehicles × 45 steps at 30 Hz, three
    /// 15-step windows) in which every window's maximum position error is exactly 0.05 m and maximum orientation
    /// error exactly 1° (checked first) and every other sample is 0.01 m, 0.25° and 0.1 m/s, plus the row's one
    /// edited sample, When the committed bounds (0.05 m, 1°) are applied, Then: with no edit the verdict is
    /// <c>WithinBounds</c>; with one step at 0.0500001 m or at 1.00001° it is <c>BeyondBounds</c>, and the result
    /// names the stream, that step, that vehicle and that value; with a linear velocity error of 250 m/s alone it is
    /// <c>WithinBounds</c>, the error reported as the linear velocity maximum at its step and vehicle. A quantity no
    /// edit touches keeps its maximum exactly at its bound, named at one of the samples that hold it. And the report
    /// names them too: the entry <see cref="DivergenceResultJson"/> writes for the result, read back as JSON, gives the
    /// verdict, the stream, and the edited quantity's <c>max</c> (the edited value exactly), <c>step</c> and
    /// <c>vehicle</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(BoundsCases))]
    public void BoundsGiveWithinOrBeyond(string name)
    {
        var row = BoundsRows.Single(candidate => candidate.Name == name);
        var bounds = Thresholds.Value.Divergence;
        Assert.Equal(0.05m, bounds.MaxPositionErrorMetres);
        Assert.Equal(1m, bounds.MaxOrientationErrorDeg);

        var atTheBounds = BoundsSamples(edit: null);
        foreach (var window in atTheBounds.GroupBy(sample => (sample.Step - 1) / BoundsWindowSteps))
        {
            Assert.Equal(0.05, window.Max(sample => sample.Position));
            Assert.Equal(1.0, window.Max(sample => sample.Orientation));
        }

        var result = DivergenceMeasurement.Summarize(BoundsMode, BoundsBuild, BoundsStream, BoundsWindowSteps, BoundsSamples(row.Edit), bounds);

        Assert.Equal(row.Verdict, result.Verdict);
        Assert.Equal((BoundsMode, BoundsBuild, BoundsStream, BoundsWindowSteps), (result.Mode, result.Build, result.Stream, result.WindowSteps));
        using var written = WrittenEntry(result);
        var entry = written.RootElement;
        Assert.Equal((BoundsStream, row.Verdict.ToString()), (entry.GetProperty("stream").GetString(), entry.GetProperty("verdict").GetString()));
        if (row.Edit is { } edit)
        {
            var named = Statistic(result, edit.Quantity);
            Assert.Equal(edit.Value, named.Max);
            Assert.Equal(edit.Step, Assert.NotNull(named.Step));
            Assert.Equal(edit.Vehicle, Assert.NotNull(named.Vehicle));

            var namedEntry = entry.GetProperty(edit.Quantity switch
            {
                Quantity.Position => "position",
                Quantity.Orientation => "orientation",
                _ => "linearVelocity",
            });
            Assert.Equal(edit.Value, namedEntry.GetProperty("max").GetDouble());
            Assert.Equal(edit.Step, namedEntry.GetProperty("step").GetUInt32());
            Assert.Equal(edit.Vehicle, namedEntry.GetProperty("vehicle").GetUInt32());
        }

        if (row.Edit?.Quantity is not Quantity.Position)
        {
            Assert.Equal(0.05, result.Position.Max);
            Assert.Contains((Assert.NotNull(result.Position.Step), Assert.NotNull(result.Position.Vehicle)), PositionAtTheBound);
        }

        if (row.Edit?.Quantity is not Quantity.Orientation)
        {
            Assert.Equal(1.0, result.Orientation.Max);
            Assert.Contains((Assert.NotNull(result.Orientation.Step), Assert.NotNull(result.Orientation.Vehicle)), OrientationAtTheBound);
        }
    }

    /// <summary>
    /// A result over no sample (contracts/vehicles-cli.md, <c>vehicles divergence</c>: an empty pair is never within
    /// bounds): Given no sample, as windows that hold no vehicle and step would give, When the bounds are applied, Then
    /// <c>Summarize</c> refuses with an <see cref="ArgumentException"/> on <c>samples</c> rather than a
    /// <c>WithinBounds</c> result of maxima 0, since a measurement over nothing shows nothing.
    /// </summary>
    [Fact]
    public void NoSampleIsNeverWithinBounds()
    {
        var thrown = Assert.Throws<ArgumentException>(() => DivergenceMeasurement.Summarize(
            BoundsMode, BoundsBuild, BoundsStream, BoundsWindowSteps, [], Thresholds.Value.Divergence));

        Assert.Equal("samples", thrown.ParamName);
    }

    // ---------------------------------------------------------------- scenario 5 (T108)

    /// <summary>
    /// Rows for <see cref="IdenticalRecordsGiveExactlyZero"/>: the fixture engine's run of its committed
    /// <c>pile-up</c> (four vehicles that collide), Bepu's run of its committed <c>turning-circle</c> (an orientation
    /// that turns at every step), and a synthetic set whose quaternions' |q|² in double are below and above 1.
    /// </summary>
    public static TheoryData<string> IdenticalCases => [FixturePileUp, BepuTurningCircle, NonUnitQuaternions];

    /// <summary>
    /// US5 scenario 5: Given a candidate whose browser and server records are identical (the row's records and a
    /// byte-for-byte copy of them), When its divergence is measured, Then there is one sample per vehicle and step
    /// of the records and every error of every sample is exactly 0.0, and the result's position, orientation and
    /// linear velocity maxima and p99s are exactly 0.0 with no step or vehicle named, <c>WithinBounds</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(IdenticalCases))]
    public void IdenticalRecordsGiveExactlyZero(string source)
    {
        var (stream, stepHz, records) = IdenticalRecords(source);
        var steps = VehicleRuns.ReadRecords(records);
        var copy = records.ToArray();

        var samples = DivergenceMeasurement.Errors(records, copy);

        Assert.NotEmpty(samples);
        Assert.Equal(steps.Sum(step => step.Decoded.Vehicles.Count), samples.Count);
        Assert.All(samples, AssertZero);

        var window = DivergenceMeasurement.WindowSteps(Thresholds.Value.Divergence.WindowSeconds, stepHz);
        var result = DivergenceMeasurement.Measure(Mode, Build, stream, window, records, copy, Thresholds.Value.Divergence);

        AssertNoError(result.Position);
        AssertNoError(result.Orientation);
        AssertNoError(result.LinearVelocity);
        Assert.Equal(DivergenceVerdict.WithinBounds, result.Verdict);
    }

    /// <summary>Rows for <see cref="QAndMinusQAreTheSameOrientation"/>, by name.</summary>
    public static TheoryData<string> SignFlipCases => [.. SignFlipRows.Select(row => row.Name)];

    /// <summary>
    /// Research R23 (q and −q are the same orientation): Given one vehicle at the row's orientation q in the server
    /// records and, with every other byte the same, at −q in the build's records (each component negated, −0
    /// written as +0), When the divergence is measured, Then every orientation error is exactly 0, as are the
    /// position and linear velocity errors. And Given the build at −(q ⊗ r) instead, r a 2° yaw, Then every
    /// orientation error is 2° within 1e-3°, not 358°: the sign of the quaternion never adds a turn. The rows
    /// include quaternions whose |q|² in double is exactly 1, below 1 and above 1.
    /// </summary>
    [Theory]
    [MemberData(nameof(SignFlipCases))]
    public void QAndMinusQAreTheSameOrientation(string name)
    {
        var q = SignFlipRows.Single(row => row.Name == name).Orientation;
        var server = OneVehicle(q);

        var flipped = OneVehicle(Negate(q));
        var flippedSamples = DivergenceMeasurement.Errors(server, flipped);
        Assert.Equal(SignFlipSteps, flippedSamples.Count);
        Assert.All(flippedSamples, AssertZero);

        var turned = OneVehicle(Negate(SyntheticTrajectories.Multiply(q, SyntheticTrajectories.AxisAngle(0.0, 1.0, 0.0, 2.0))));
        var turnedSamples = DivergenceMeasurement.Errors(server, turned);
        Assert.Equal(SignFlipSteps, turnedSamples.Count);
        Assert.All(turnedSamples, sample =>
        {
            Assert.Equal(2.0, sample.Orientation, OrientationTolerance);
            Assert.Equal(0.0, sample.Position);
            Assert.Equal(0.0, sample.LinearVelocity);
        });
    }

    // ---------------------------------------------------------------- the window (T108)

    /// <summary>
    /// FR-022, US5 scenario 1's window: Given the committed <c>divergence.windowSeconds</c> of 0.5 s, When the window
    /// is computed at a step rate, Then it is ⌈0.5 × rate⌉ steps: 10, 15 and 30 at 20, 30 and 60 Hz; and 13 at 25 Hz
    /// and 23 at 45 Hz, where half a second is not a whole number of steps and the ceiling rounds up.
    /// </summary>
    [Theory]
    [InlineData(20, 10)]
    [InlineData(30, 15)]
    [InlineData(60, 30)]
    [InlineData(25, 13)]
    [InlineData(45, 23)]
    public void WindowStepsAreTheCeilingOfHalfASecondTimesTheRate(int stepHz, int expected)
    {
        var windowSeconds = Thresholds.Value.Divergence.WindowSeconds;
        Assert.Equal(0.5m, windowSeconds);

        Assert.Equal(expected, DivergenceMeasurement.WindowSteps(windowSeconds, stepHz));
    }

    // ---------------------------------------------------------------- scenario 2's rows

    /// <summary>
    /// The rows of <see cref="MaximaAndP99NameTheirStepAndVehicle"/>. Every vehicle of both sets is upright (the
    /// identity orientation) at (8 × ID, 0.5, 0.125 × k) m moving at (0, 0, 3.75) m/s, k the frame; a placement
    /// changes the build's vehicle at its step: a position or linear velocity offset (the expected error its exact
    /// length), or an orientation rotated by its angle about its axis. The expected statistics are the largest
    /// placement of each quantity, at its step and vehicle, and the placement at the p99 rank.
    /// </summary>
    private static readonly MaximaRow[] MaximaRows =
    [
        new(
            Name: "30hz-four-vehicles",
            Mode: "interp-prebuilt",
            Build: "node-interp",
            Stream: "flat-accel-30hz",
            StepHz: 30,
            InitialStep: 0,
            StepCount: 45,
            VehicleCount: 4,
            WindowSteps: 15,
            Placements:
            [
                new(38, 3, Quantity.Position, 0.1875, 0.0, 0.25),
                new(7, 1, Quantity.Position, 0.0, 0.0, 0.125),
                new(21, 4, Quantity.Position, 0.0625, 0.0, 0.0),
                new(12, 2, Quantity.Orientation, 0.0, 1.0, 0.0, Degrees: 3.0),
                new(30, 4, Quantity.Orientation, 1.0, 0.0, 0.0, Degrees: 2.0),
                new(44, 1, Quantity.Orientation, 1.0, 1.0, 1.0, Degrees: 1.5),
                new(25, 1, Quantity.LinearVelocity, 0.75, 0.0, 1.0),
                new(3, 3, Quantity.LinearVelocity, 0.0, 0.5, 0.0),
                new(41, 2, Quantity.LinearVelocity, 0.0, 0.0, 0.25),
            ],
            Position: new(Max: 0.3125, P99: 0.125, Step: 38, Vehicle: 3),
            Orientation: new(Max: 3.0, P99: 2.0, Step: 12, Vehicle: 2),
            LinearVelocity: new(Max: 1.25, P99: 0.5, Step: 25, Vehicle: 1)),
        new(
            Name: "20hz-five-vehicles-from-step-101",
            Mode: "aot",
            Build: "chromium-worker-aot",
            Stream: "vseed-007",
            StepHz: 20,
            InitialStep: 100,
            StepCount: 60,
            VehicleCount: 5,
            WindowSteps: 10,
            Placements:
            [
                new(159, 5, Quantity.Position, 0.375, 0.0, 0.5),
                new(102, 1, Quantity.Position, 0.0, 0.5, 0.0),
                new(133, 2, Quantity.Position, 0.0, 0.0, 0.375),
                new(110, 4, Quantity.Position, 0.25, 0.0, 0.0),
                new(147, 3, Quantity.Position, 0.0, 0.0, 0.125),
                new(101, 3, Quantity.Orientation, 1.0, 2.0, 3.0, Degrees: 5.0),
                new(120, 5, Quantity.Orientation, 0.0, 0.0, 1.0, Degrees: 4.0),
                new(140, 1, Quantity.Orientation, 2.0, 1.0, 2.0, Degrees: 3.0),
                new(160, 2, Quantity.Orientation, 0.0, 1.0, 0.0, Degrees: 2.0),
                new(115, 4, Quantity.Orientation, 1.0, 0.0, 0.0, Degrees: 1.5),
                new(130, 4, Quantity.LinearVelocity, 1.5, 0.0, 2.0),
                new(131, 4, Quantity.LinearVelocity, 0.0, 2.0, 0.0),
                new(132, 4, Quantity.LinearVelocity, 0.0, 0.0, 1.5),
                new(105, 5, Quantity.LinearVelocity, 0.75, 0.0, 1.0),
                new(150, 1, Quantity.LinearVelocity, 0.5, 0.0, 0.0),
            ],
            Position: new(Max: 0.625, P99: 0.25, Step: 159, Vehicle: 5),
            Orientation: new(Max: 5.0, P99: 2.0, Step: 101, Vehicle: 3),
            LinearVelocity: new(Max: 2.5, P99: 1.25, Step: 130, Vehicle: 4)),
    ];

    // ---------------------------------------------------------------- scenario 4's rows

    private const string BoundsMode = "interp-relinked";
    private const string BoundsBuild = "chromium-worker-relinked";
    private const string BoundsStream = "vseed-007";
    private const int BoundsWindowSteps = 15;
    private const int BoundsStepCount = 45;

    /// <summary>The samples at exactly 0.05 m, one in each window: (step, vehicle).</summary>
    private static readonly (uint Step, uint Vehicle)[] PositionAtTheBound = [(4, 1), (20, 2), (33, 1)];

    /// <summary>The samples at exactly 1°, one in each window: (step, vehicle).</summary>
    private static readonly (uint Step, uint Vehicle)[] OrientationAtTheBound = [(9, 2), (27, 1), (45, 2)];

    private static readonly BoundsRow[] BoundsRows =
    [
        new("every-window-at-the-bounds", DivergenceVerdict.WithinBounds, Edit: null),
        new("one-step-beyond-the-position-bound", DivergenceVerdict.BeyondBounds, new Edit(27, 2, Quantity.Position, 0.0500001)),
        new("one-step-beyond-the-orientation-bound", DivergenceVerdict.BeyondBounds, new Edit(12, 1, Quantity.Orientation, 1.00001)),
        new("a-large-linear-velocity-error-alone", DivergenceVerdict.WithinBounds, new Edit(40, 1, Quantity.LinearVelocity, 250.0)),
    ];

    // ---------------------------------------------------------------- scenario 5's and the sign rows

    private const string FixturePileUp = "fixture/pile-up";
    private const string BepuTurningCircle = "bepu/turning-circle";
    private const string NonUnitQuaternions = "synthetic/non-unit-quaternions";
    private const int SignFlipSteps = 10;

    /// <summary>
    /// The orientations of <see cref="QAndMinusQAreTheSameOrientation"/>: the identity (|q|² exactly 1); a yaw of
    /// 90° in float, each nonzero component <c>(float)Math.Sqrt(0.5)</c> (|q|² 0.99999997); a pitch with components
    /// 0.6f and 0.8f (|q|² 1.00000005); and (1, 2, 3, 4)/√30 in float (|q|² 0.999999999).
    /// </summary>
    private static readonly SignFlipRow[] SignFlipRows =
    [
        new("identity", SyntheticTrajectories.Identity),
        new("yaw-90-in-float", (0f, (float)System.Math.Sqrt(0.5), 0f, (float)System.Math.Sqrt(0.5))),
        new("pitch-0.6-0.8", (0.6f, 0f, 0f, 0.8f)),
        new("general-1-2-3-4", (0.18257418f, 0.36514837f, 0.5477226f, 0.73029674f)),
    ];

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// Checks <c>known-offset</c>'s Given from the decoded records: the same steps, 1 to 45; at every step outside
    /// the offset the same state bytes; at every step of the offset the same state bytes once vehicle 2's position
    /// and orientation (bytes 4 to 31 of its record) are the server's, and there vehicle 2's position 0.03 m from
    /// the server's within 1e-6 m and its orientation 0.5° from the server's within 1e-5°, computed here in double
    /// as the Euclidean distance and as 2·atan2(|v|, |w|) of conj(q_s) ⊗ q_b.
    /// </summary>
    private static void AssertOnlyTheKnownOffsetDiffers(IReadOnlyList<VehicleRunStep> server, IReadOnlyList<VehicleRunStep> browser)
    {
        var expectedSteps = Enumerable.Range(1, DivergenceFixtures.KnownOffsetStepCount).Select(step => (uint)step).ToArray();
        Assert.Equal(expectedSteps, server.Select(step => step.Step));
        Assert.Equal(expectedSteps, browser.Select(step => step.Step));
        for (var i = 0; i < server.Count; i++)
        {
            var step = server[i].Step;
            if (!DivergenceFixtures.IsOffsetStep(step))
            {
                Assert.Equal(server[i].State, browser[i].State);
                continue;
            }

            var index = server[i].Decoded.Vehicles.ToList().FindIndex(vehicle => vehicle.Id == DivergenceFixtures.KnownOffsetVehicle);
            Assert.True(index >= 0, string.Create(CultureInfo.InvariantCulture, $"step {step}: no vehicle {DivergenceFixtures.KnownOffsetVehicle}"));
            var poseStart = VehicleStates.VehicleOffset(server[i].Decoded.V1PartLength, index) + VehicleStates.PositionOffset;
            var poseEnd = VehicleStates.VehicleOffset(server[i].Decoded.V1PartLength, index) + VehicleStates.LinearVelocityOffset;
            var masked = browser[i].State.ToArray();
            server[i].State.AsSpan(poseStart, poseEnd - poseStart).CopyTo(masked.AsSpan(poseStart));
            Assert.Equal(server[i].State, masked);

            var s = server[i].Decoded.Vehicles[index];
            var b = browser[i].Decoded.Vehicles[index];
            Assert.Equal(DivergenceFixtures.KnownOffsetPositionMetres, Distance(s.Position, b.Position), 1e-6);
            Assert.Equal(DivergenceFixtures.KnownOffsetOrientationDegrees, RotationDegrees(s.Orientation, b.Orientation), 1e-5);
        }
    }

    /// <summary>One sample per vehicle and step, in step order and then in <paramref name="vehicles"/>' order.</summary>
    private static void AssertOneSamplePerVehicleAndStep(IReadOnlyList<DivergenceSample> samples, uint firstStep, int stepCount, IReadOnlyList<uint> vehicles)
    {
        var expected = new List<(uint Step, uint Vehicle)>();
        for (var k = 0; k < stepCount; k++)
        {
            expected.AddRange(vehicles.Select(vehicle => (firstStep + (uint)k, vehicle)));
        }

        Assert.Equal(expected, samples.Select(sample => (sample.Step, sample.Vehicle)));
    }

    /// <summary>All three errors of <paramref name="sample"/> exactly 0.0.</summary>
    private static void AssertZero(DivergenceSample sample)
    {
        Assert.Equal(0.0, sample.Position);
        Assert.Equal(0.0, sample.Orientation);
        Assert.Equal(0.0, sample.LinearVelocity);
    }

    /// <summary>A statistic of no error: maximum and p99 exactly 0.0, no step and no vehicle.</summary>
    private static void AssertNoError(DivergenceStatistic statistic)
    {
        Assert.Equal(0.0, statistic.Max);
        Assert.Equal(0.0, statistic.P99);
        Assert.Null(statistic.Step);
        Assert.Null(statistic.Vehicle);
    }

    /// <summary><c>known-offset</c>'s statistic: maximum and p99 the offset within the tolerance, at vehicle 2 and a step of the offset.</summary>
    private static void AssertKnownOffsetStatistic(DivergenceStatistic statistic, double offset, double tolerance)
    {
        Assert.Equal(offset, statistic.Max, tolerance);
        Assert.Equal(offset, statistic.P99, tolerance);
        Assert.Equal(DivergenceFixtures.KnownOffsetVehicle, Assert.NotNull(statistic.Vehicle));
        Assert.InRange(Assert.NotNull(statistic.Step), DivergenceFixtures.KnownOffsetFirstStep, DivergenceFixtures.KnownOffsetLastStep);
    }

    /// <summary>A row's expected statistic: maximum and p99 within <paramref name="tolerance"/> (0 for exact), step and vehicle exactly.</summary>
    private static void AssertStatistic(ExpectedStatistic expected, DivergenceStatistic actual, double tolerance)
    {
        if (tolerance == 0.0)
        {
            Assert.Equal(expected.Max, actual.Max);
            Assert.Equal(expected.P99, actual.P99);
        }
        else
        {
            Assert.Equal(expected.Max, actual.Max, tolerance);
            Assert.Equal(expected.P99, actual.P99, tolerance);
        }

        Assert.Equal(expected.Step, Assert.NotNull(actual.Step));
        Assert.Equal(expected.Vehicle, Assert.NotNull(actual.Vehicle));
    }

    /// <summary>
    /// The one entry of <see cref="DivergenceResultJson.Write"/> over <paramref name="result"/>, parsed with
    /// <see cref="JsonDocument"/>: the document is <c>{ "divergence": [ entry ] }</c>, and the entry's members, and each
    /// quantity's, are in the contract's order. The caller disposes the returned document, whose root is the entry.
    /// </summary>
    private static JsonDocument WrittenEntry(DivergenceResult result)
    {
        using var document = JsonDocument.Parse(DivergenceResultJson.Write([result]));
        Assert.Equal(["divergence"], document.RootElement.EnumerateObject().Select(member => member.Name));
        var entry = Assert.Single(document.RootElement.GetProperty("divergence").EnumerateArray());
        Assert.Equal(EntryMembers, entry.EnumerateObject().Select(member => member.Name));
        foreach (var quantity in new[] { "position", "orientation", "linearVelocity" })
        {
            Assert.Equal(QuantityMembers, entry.GetProperty(quantity).EnumerateObject().Select(member => member.Name));
        }

        return JsonDocument.Parse(entry.GetRawText());
    }

    /// <summary>A written quantity: <c>max</c> and <c>p99</c> within <paramref name="tolerance"/> (0 for exact), <c>step</c> and <c>vehicle</c> exactly.</summary>
    private static void AssertWrittenStatistic(ExpectedStatistic expected, JsonElement written, double tolerance)
    {
        if (tolerance == 0.0)
        {
            Assert.Equal(expected.Max, written.GetProperty("max").GetDouble());
            Assert.Equal(expected.P99, written.GetProperty("p99").GetDouble());
        }
        else
        {
            Assert.Equal(expected.Max, written.GetProperty("max").GetDouble(), tolerance);
            Assert.Equal(expected.P99, written.GetProperty("p99").GetDouble(), tolerance);
        }

        Assert.Equal(expected.Step, written.GetProperty("step").GetUInt32());
        Assert.Equal(expected.Vehicle, written.GetProperty("vehicle").GetUInt32());
    }

    private static DivergenceStatistic Statistic(DivergenceResult result, Quantity quantity) => quantity switch
    {
        Quantity.Position => result.Position,
        Quantity.Orientation => result.Orientation,
        _ => result.LinearVelocity,
    };

    /// <summary>A row's server and build records: the same vehicles, the build's changed by the row's placements.</summary>
    private static (byte[] Server, byte[] Build) PlacedPair(MaximaRow row)
    {
        var server = SyntheticTrajectories.Build(row.StepHz, row.StepCount, k => PlacedVehicles(row, k, placed: false), row.InitialStep);
        var build = SyntheticTrajectories.Build(row.StepHz, row.StepCount, k => PlacedVehicles(row, k, placed: true), row.InitialStep);
        return (server.Records, build.Records);
    }

    private static IReadOnlyList<VehicleRecord> PlacedVehicles(MaximaRow row, int k, bool placed)
    {
        var step = row.InitialStep + (uint)k;
        var vehicles = new List<VehicleRecord>();
        for (var id = 1u; id <= row.VehicleCount; id++)
        {
            var position = (X: 8.0 * id, Y: 0.5, Z: 0.125 * k);
            var orientation = SyntheticTrajectories.Identity;
            var velocity = (X: 0.0, Y: 0.0, Z: 3.75);
            foreach (var placement in row.Placements.Where(p => placed && p.Step == step && p.Vehicle == id))
            {
                switch (placement.Quantity)
                {
                    case Quantity.Position:
                        position = (position.X + placement.X, position.Y + placement.Y, position.Z + placement.Z);
                        break;
                    case Quantity.Orientation:
                        orientation = SyntheticTrajectories.AxisAngle(placement.X, placement.Y, placement.Z, placement.Degrees);
                        break;
                    default:
                        velocity = (velocity.X + placement.X, velocity.Y + placement.Y, velocity.Z + placement.Z);
                        break;
                }
            }

            vehicles.Add(new VehicleRecord
            {
                Id = id,
                Position = ((float)position.X, (float)position.Y, (float)position.Z),
                Orientation = orientation,
                LinearVelocity = ((float)velocity.X, (float)velocity.Y, (float)velocity.Z),
                Wheels = SyntheticTrajectories.Wheels(contact: 1),
                LastSequence = (uint)k,
            });
        }

        return vehicles;
    }

    /// <summary>
    /// Scenario 4's samples: steps 1 to 45 and vehicles 1 and 2; 0.01 m, 0.25° and 0.1 m/s, but 0.05 m at
    /// <see cref="PositionAtTheBound"/> and 1° at <see cref="OrientationAtTheBound"/>; then <paramref name="edit"/>.
    /// </summary>
    private static List<DivergenceSample> BoundsSamples(Edit? edit)
    {
        var samples = new List<DivergenceSample>();
        for (var step = 1u; step <= BoundsStepCount; step++)
        {
            for (var vehicle = 1u; vehicle <= 2u; vehicle++)
            {
                var position = PositionAtTheBound.Contains((step, vehicle)) ? 0.05 : 0.01;
                var orientation = OrientationAtTheBound.Contains((step, vehicle)) ? 1.0 : 0.25;
                var velocity = 0.1;
                if (edit is not null && edit.Step == step && edit.Vehicle == vehicle)
                {
                    switch (edit.Quantity)
                    {
                        case Quantity.Position:
                            position = edit.Value;
                            break;
                        case Quantity.Orientation:
                            orientation = edit.Value;
                            break;
                        default:
                            velocity = edit.Value;
                            break;
                    }
                }

                samples.Add(new DivergenceSample(step, vehicle, position, orientation, velocity));
            }
        }

        return samples;
    }

    /// <summary>Scenario 5's records: the stream's name, its rate, and the records of the row's run or trajectory.</summary>
    private static (string Stream, int StepHz, byte[] Records) IdenticalRecords(string source) => source switch
    {
        FixturePileUp => EngineRun(EngineCatalog.Fixture, "pile-up"),
        BepuTurningCircle => EngineRun(EngineCatalog.Bepu, "turning-circle"),
        _ => NonUnitQuaternionRecords(),
    };

    /// <summary>
    /// 20 steps at 30 Hz of two vehicles: one at a yaw of 90° in float (|q|² below 1 in double), one at a pitch of
    /// components 0.6f and 0.8f (|q|² above 1), both checked here.
    /// </summary>
    private static (string Stream, int StepHz, byte[] Records) NonUnitQuaternionRecords()
    {
        var below = (0f, (float)System.Math.Sqrt(0.5), 0f, (float)System.Math.Sqrt(0.5));
        var above = (0.6f, 0f, 0f, 0.8f);
        Assert.True(Norm2(below) < 1.0, "the yaw of 90° in float has |q|² below 1 in double");
        Assert.True(Norm2(above) > 1.0, "the pitch of components 0.6f and 0.8f has |q|² above 1 in double");
        var trajectory = SyntheticTrajectories.Build(30, 20, k => new VehicleRecord[]
        {
            new() { Id = 1, Position = ((float)(0.125 * k), 0.5f, 4f), Orientation = below, LinearVelocity = (3.75f, 0f, 0f) },
            new() { Id = 2, Position = (-4f, 0.5f, (float)(0.125 * k)), Orientation = above, LinearVelocity = (0f, 0f, 3.75f) },
        });
        return (NonUnitQuaternions, 30, trajectory.Records);
    }

    /// <summary>The engine's run of its committed stream over the committed vehicle world (<see cref="VehicleRuns.Run(string, string, IVehicleEngineFactory?, int)"/>).</summary>
    private static (string Stream, int StepHz, byte[] Records) EngineRun(string engine, string stream)
    {
        var run = VehicleRuns.Run(engine, stream, EngineCatalog.Create(engine, RepoPaths.Root));
        Assert.Contains(run.Steps, step => step.Decoded.Vehicles.Count > 0);
        return (stream, run.Stream.StepHz, run.Records);
    }

    /// <summary><see cref="SignFlipSteps"/> steps at 30 Hz of one vehicle at <paramref name="orientation"/>, driving along +Z.</summary>
    private static byte[] OneVehicle((float X, float Y, float Z, float W) orientation) =>
        SyntheticTrajectories.Build(30, SignFlipSteps, k => new VehicleRecord
        {
            Id = 1,
            Position = (2f, 0.5f, (float)(0.125 * k)),
            Orientation = orientation,
            LinearVelocity = (0f, 0f, 3.75f),
        }).Records;

    /// <summary>Every component negated, −0 written as +0 (the canonical state's rule).</summary>
    private static (float X, float Y, float Z, float W) Negate((float X, float Y, float Z, float W) q) =>
        (0f - q.X, 0f - q.Y, 0f - q.Z, 0f - q.W);

    private static double Norm2((float X, float Y, float Z, float W) q) =>
        ((double)q.X * q.X) + ((double)q.Y * q.Y) + ((double)q.Z * q.Z) + ((double)q.W * q.W);

    private static double Distance((float X, float Y, float Z) a, (float X, float Y, float Z) b)
    {
        double dx = (double)b.X - a.X, dy = (double)b.Y - a.Y, dz = (double)b.Z - a.Z;
        return System.Math.Sqrt((dx * dx) + (dy * dy) + (dz * dz));
    }

    /// <summary>The angle of conj(<paramref name="a"/>) ⊗ <paramref name="b"/>, degrees: 2·atan2(|v|, |w|), in double.</summary>
    private static double RotationDegrees((float X, float Y, float Z, float W) a, (float X, float Y, float Z, float W) b)
    {
        double ax = -a.X, ay = -a.Y, az = -a.Z, aw = a.W, bx = b.X, by = b.Y, bz = b.Z, bw = b.W;
        var x = (aw * bx) + (ax * bw) + (ay * bz) - (az * by);
        var y = (aw * by) - (ax * bz) + (ay * bw) + (az * bx);
        var z = (aw * bz) + (ax * by) - (ay * bx) + (az * bw);
        var w = (aw * bw) - (ax * bx) - (ay * by) - (az * bz);
        return 2.0 * System.Math.Atan2(System.Math.Sqrt((x * x) + (y * y) + (z * z)), System.Math.Abs(w)) * 180.0 / System.Math.PI;
    }

    /// <summary>The committed <c>simcore/vehicles/selection.json</c>, checked.</summary>
    private static SelectionConfig LoadSelection()
    {
        var load = SelectionConfigValidator.Check(RepoPaths.ReadAllText("simcore", "vehicles", "selection.json"));
        Assert.Empty(load.Errors);
        return Assert.IsType<SelectionConfig>(load.Config);
    }

    /// <summary>
    /// A change to the build's vehicle <paramref name="Vehicle"/> at <paramref name="Step"/>: for position and linear
    /// velocity the offset (<paramref name="X"/>, <paramref name="Y"/>, <paramref name="Z"/>); for orientation a
    /// rotation of <paramref name="Degrees"/> about that axis from the identity.
    /// </summary>
    private sealed record Placement(uint Step, uint Vehicle, Quantity Quantity, double X, double Y, double Z, double Degrees = 0.0);

    /// <summary>An expected statistic: the maximum, the p99, and the step and vehicle of the maximum.</summary>
    private sealed record ExpectedStatistic(double Max, double P99, uint Step, uint Vehicle);

    private sealed record MaximaRow(
        string Name,
        string Mode,
        string Build,
        string Stream,
        int StepHz,
        uint InitialStep,
        int StepCount,
        int VehicleCount,
        int WindowSteps,
        Placement[] Placements,
        ExpectedStatistic Position,
        ExpectedStatistic Orientation,
        ExpectedStatistic LinearVelocity);

    /// <summary>One sample of scenario 4's results set to <paramref name="Value"/> in <paramref name="Quantity"/>.</summary>
    private sealed record Edit(uint Step, uint Vehicle, Quantity Quantity, double Value);

    private sealed record BoundsRow(string Name, DivergenceVerdict Verdict, Edit? Edit);

    private sealed record SignFlipRow(string Name, (float X, float Y, float Z, float W) Orientation);
}
