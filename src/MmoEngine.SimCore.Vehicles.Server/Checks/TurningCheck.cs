using MmoEngine.SimCore.Vehicles.Selection.Config;

namespace MmoEngine.SimCore.Vehicles.Server.Checks;

/// <summary>
/// US1 scenario 3's oracle (FR-011; specs/016-vehicle-physics-selection/research.md R20): "Given a vehicle on flat
/// terrain at 5 m/s with full steering held, When it is stepped for up to 15 seconds, Then the check passes only if
/// four things hold: its heading turns in one direction only; it completes 360 degrees of heading change within the
/// 15 seconds; its speed stays within 5 ± 0.5 m/s; and the turn's radius is within 35% of the configured wheelbase
/// divided by the tangent of the configured maximum steering angle. The radius is that of the least-squares circle
/// through the chassis positions over that turn, in the horizontal plane."
/// </summary>
/// <remarks>
/// It reads only the canonical states, in <see cref="double"/> from their float bits, for vehicle 0 over the first
/// ⌈<c>turning.maxSeconds</c> × rate⌉ committed steps. The heading is the forward axis's angle in the horizontal
/// plane; each step's change from the state before it is wrapped to (−180°, 180°], and the turn's direction is the
/// sign of their sum. <c>headingReversals</c> counts the steps whose change has the other sign (at most
/// <c>maxHeadingReversals</c>, 0; a failure names the first); <c>headingChangeDeg</c> is the largest summed change in
/// the turn's direction (at least <c>minHeadingChangeDeg</c>, 360); <c>maxSpeedError</c> is the largest |horizontal
/// speed − <c>turning.targetSpeed</c>| (at most <c>speedBand</c>, inclusive; a failure names the first step outside
/// it); and <c>radiusError</c> is |r − ideal| / ideal for the least-squares circle's radius r through the positions'
/// (x, z) and the ideal <c>Wheelbase</c> / tan(<c>MaxSteerAngle</c>) (at most <c>maxRadiusError</c>; positions on one
/// line give no circle and the largest finite error). The clauses fail in that order, each <c>BehaviorCheckFailed</c>.
/// </remarks>
public static class TurningCheck
{
    /// <summary>The scenario.</summary>
    public const string Scenario = "US1.3";

    /// <summary>The heading change the turn must complete, degrees.</summary>
    private const double FullTurn = 360.0;

    /// <summary>Evaluates the run whose initial state and layout 2 records are given.</summary>
    /// <exception cref="ArgumentNullException">A configuration is null.</exception>
    /// <exception cref="ArgumentException">The states are not a version 2 run with a vehicle.</exception>
    public static CheckResult Evaluate(ReadOnlySpan<byte> initialState, ReadOnlySpan<byte> records, CompiledVehicleConfig vehicles, SelectionConfig selection)
    {
        ArgumentNullException.ThrowIfNull(vehicles);
        ArgumentNullException.ThrowIfNull(selection);
        var track = CheckStates.Read(initialState, records);
        if (track.Initial.Vehicles.Length == 0)
        {
            throw new ArgumentException("The run holds no vehicle.", nameof(initialState));
        }

        var settings = selection.Turning;
        var window = System.Math.Min(CheckGeometry.Steps(settings.MaxSeconds, vehicles.StepRateHz), track.Steps.Count);
        var target = (double)settings.TargetSpeed;
        var band = (double)settings.SpeedBand;
        var maxRadiusError = (double)settings.MaxRadiusError;

        // The heading changes, step by step, and the turn's direction.
        var changes = new double[window];
        var previous = CheckGeometry.HeadingDegrees(track.Initial.Vehicles[0].Orientation);
        var total = 0.0;
        for (var k = 0; k < window; k++)
        {
            var heading = CheckGeometry.HeadingDegrees(track.Steps[k].Vehicles[0].Orientation);
            changes[k] = Wrap(heading - previous);
            total += changes[k];
            previous = heading;
        }

        var direction = total >= 0.0 ? 1.0 : -1.0;
        var reversals = 0;
        uint? reversalStep = null;
        var turned = 0.0;
        var headingChange = 0.0;
        var speedError = 0.0;
        uint? speedStep = null;
        var points = new List<(double X, double Z)>(window);
        for (var k = 0; k < window; k++)
        {
            var frame = track.Steps[k];
            if (changes[k] * direction < 0.0)
            {
                reversals++;
                reversalStep ??= frame.Step;
            }

            turned += changes[k] * direction;
            headingChange = System.Math.Max(headingChange, turned);

            var vehicle = frame.Vehicles[0];
            var error = System.Math.Abs(CheckGeometry.HorizontalSpeed(vehicle) - target);
            speedError = System.Math.Max(speedError, error);
            if (speedStep is null && error > band)
            {
                speedStep = frame.Step;
            }

            points.Add((vehicle.Position.X, vehicle.Position.Z));
        }

        var ideal = (double)vehicles.Wheelbase / System.Math.Tan(vehicles.MaxSteerAngle);
        var (_, _, radius) = LeastSquaresCircle(points);
        var radiusError = System.Math.Abs(radius - ideal) / ideal;
        if (!double.IsFinite(radiusError))
        {
            radiusError = double.MaxValue;
        }

        var measured = CheckValues.Of(
            ("headingChangeDeg", headingChange),
            ("headingReversals", reversals),
            ("maxSpeedError", speedError),
            ("radiusError", radiusError));
        var bounds = Bounds(vehicles, selection);

        CheckFailure? failure = null;
        if (reversals > 0)
        {
            failure = CheckResults.Behavior("heading reversed", reversals, 0.0, reversalStep);
        }
        else if (headingChange < FullTurn)
        {
            failure = CheckResults.Behavior("heading change below 360 degrees", headingChange, FullTurn, null);
        }
        else if (speedError > band)
        {
            failure = CheckResults.Behavior("speed outside the band", speedError, band, speedStep);
        }
        else if (radiusError > maxRadiusError)
        {
            failure = CheckResults.Behavior("radius error above the bound", radiusError, maxRadiusError, null);
        }

        return CheckResults.Of(Scenario, measured, bounds, failure);
    }

    /// <summary>The check's bounds, each its configured value.</summary>
    internal static CheckValues Bounds(CompiledVehicleConfig vehicles, SelectionConfig selection)
    {
        ArgumentNullException.ThrowIfNull(vehicles);
        ArgumentNullException.ThrowIfNull(selection);
        return CheckValues.Of(
            ("minHeadingChangeDeg", FullTurn),
            ("maxHeadingReversals", 0.0),
            ("speedBand", (double)selection.Turning.SpeedBand),
            ("maxRadiusError", (double)selection.Turning.MaxRadiusError));
    }

    /// <summary>
    /// The least-squares circle through <paramref name="points"/> (the algebraic fit minimising
    /// Σ (x² + z² + Dx + Ez + F)², about the points' mean for conditioning), as its centre and radius. Fewer than three
    /// points, or points on one line, give a radius of positive infinity.
    /// </summary>
    /// <exception cref="ArgumentNullException"><paramref name="points"/> is null.</exception>
    public static (double CentreX, double CentreZ, double Radius) LeastSquaresCircle(IReadOnlyList<(double X, double Z)> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        var n = points.Count;
        if (n < 3)
        {
            return (double.NaN, double.NaN, double.PositiveInfinity);
        }

        double meanX = 0.0, meanZ = 0.0;
        foreach (var (x, z) in points)
        {
            meanX += x;
            meanZ += z;
        }

        meanX /= n;
        meanZ /= n;
        double suu = 0.0, svv = 0.0, suv = 0.0, suuu = 0.0, svvv = 0.0, suvv = 0.0, svuu = 0.0;
        foreach (var (x, z) in points)
        {
            var u = x - meanX;
            var v = z - meanZ;
            suu += u * u;
            svv += v * v;
            suv += u * v;
            suuu += u * u * u;
            svvv += v * v * v;
            suvv += u * v * v;
            svuu += v * u * u;
        }

        var determinant = (suu * svv) - (suv * suv);
        if (determinant == 0.0)
        {
            return (double.NaN, double.NaN, double.PositiveInfinity);
        }

        var right1 = (suuu + suvv) / 2.0;
        var right2 = (svvv + svuu) / 2.0;
        var centreU = ((right1 * svv) - (right2 * suv)) / determinant;
        var centreV = ((suu * right2) - (suv * right1)) / determinant;
        var radius = System.Math.Sqrt((centreU * centreU) + (centreV * centreV) + ((suu + svv) / n));
        return (centreU + meanX, centreV + meanZ, radius);
    }

    /// <summary><paramref name="degrees"/> wrapped to (−180, 180].</summary>
    private static double Wrap(double degrees)
    {
        while (degrees > 180.0)
        {
            degrees -= 360.0;
        }

        while (degrees <= -180.0)
        {
            degrees += 360.0;
        }

        return degrees;
    }
}
