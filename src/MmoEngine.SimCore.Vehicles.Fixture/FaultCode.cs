namespace MmoEngine.SimCore.Vehicles.Fixture;

/// <summary>
/// The fault the fixture engine runs with (FR-035; specs/016-vehicle-physics-selection/research.md R22,
/// data-model.md, Fixture engine and fault table): <see cref="None"/>, the plain physics every check must
/// pass, or one of the fault table's model faults, each aimed at exactly one check or status row. The
/// fault in effect is the pin file's <c>fault</c> member or <c>--fault</c> (contracts/vehicles-cli.md,
/// Faults), named by its code in <see cref="FaultCodes"/>.
/// </summary>
/// <remarks>
/// <para>
/// The members follow <c>simcore/vehicles/fixtures/fault-table.json</c>'s model rows, in table order; the table's
/// input rows (<c>stale-expected-hash</c>, <c>other-identity-stream</c>, the build, license and fit inputs) are
/// committed inputs or stream mutations, never a fault the fixture runs with, so they have no member here.
/// </para>
/// <para>
/// The engine sees only the chassis bodies (contracts/engine-adapter.md#interface), never a command, a wheel or a
/// stream's name, so each fault acts on what its target looks like from there, and where its target is a named
/// stream's alone it keeps to the speeds, surfaces or history only that stream reaches (the remarks of
/// <see cref="FixtureModel"/> and <see cref="FixtureEngine"/> give each rule).
/// </para>
/// </remarks>
public enum FaultCode : byte
{
    /// <summary>No fault: the fixture's plain model (code <c>none</c>).</summary>
    None = 0,

    /// <summary>
    /// <c>overshoot-top-speed</c> (US1.1): a drive that cuts back toward a top speed 3% above the configured one, so a
    /// vehicle under throttle settles 3.0% over it.
    /// </summary>
    OvershootTopSpeed = 1,

    /// <summary><c>weak-brake</c> (US1.2): half the braking deceleration given back above 80% of top speed.</summary>
    WeakBrake = 2,

    /// <summary><c>under-steer</c> (US1.3): 15% of each step's yaw rate taken away at the turning test's speeds.</summary>
    UnderSteer = 3,

    /// <summary><c>sinks-on-slopes</c> (US1.4): extra downward acceleration at speed over heightfield whose normal is not vertical.</summary>
    SinksOnSlopes = 4,

    /// <summary><c>sticks-to-ramp</c> (US1.5): the horizontal velocity cancelled over a sloped mesh face, so the vehicle never leaves the ramp.</summary>
    SticksToRamp = 5,

    /// <summary><c>vehicles-pass-through</c> (US1.6): no chassis-against-chassis contacts in a world of at most four vehicles.</summary>
    VehiclesPassThrough = 6,

    /// <summary><c>no-continuous-collision</c> (US1.7): no sweep against the meshes, which only a corner already behind one meets.</summary>
    NoContinuousCollision = 7,

    /// <summary><c>state-survives-reload</c> (US1.9): a step count kept across <c>Load</c>, which nudges every later load's bodies.</summary>
    StateSurvivesReload = 8,

    /// <summary><c>hidden-accumulator</c> (US1.10): the time since <c>Begin</c>, kept outside the canonical state, which nudges the bodies once it passes 2 s.</summary>
    HiddenAccumulator = 9,

    /// <summary><c>rejected-command-applied</c> (US1.11): a brake applied when the drive the core applied stops at low speed.</summary>
    RejectedCommandApplied = 10,

    /// <summary><c>non-finite-velocity</c> (FR-037's <c>StepFaulted</c> row): vehicle 0's linear velocity y read back as NaN in a generated stream.</summary>
    NonFiniteVelocity = 11,

    /// <summary><c>drives-out-of-bounds</c> (FR-037's <c>StepFaulted</c> row): vehicle 0 read back past the playable area's +X edge in a generated stream.</summary>
    DrivesOutOfBounds = 12,

    /// <summary><c>coverage-parked</c> (FR-037's <c>CoverageNotMet</c> row): every vehicle of a generated stream kept where it is.</summary>
    CoverageParked = 13,

    /// <summary><c>browser-perturb-step-15</c>: identity-preserving and inert on the server; it acts through the agreement manifest's <c>injectedFault</c>.</summary>
    BrowserPerturbStep15 = 14,

    /// <summary><c>browser-hidden-accumulator</c>: identity-preserving and inert on the server; it acts through the agreement manifest's <c>injectedFault</c>.</summary>
    BrowserHiddenAccumulator = 15,
}

/// <summary>The codes of <see cref="FaultCode"/>, as the pin file, the fault table and <c>--fault</c> write them.</summary>
public static class FaultCodes
{
    /// <summary>The code of <see cref="FaultCode.None"/>.</summary>
    public const string NoneCode = "none";

    /// <summary>The last member of <see cref="FaultCode"/>; the members run from <see cref="FaultCode.None"/> to it without a gap.</summary>
    private const FaultCode Last = FaultCode.BrowserHiddenAccumulator;

    /// <summary>The code of <see cref="FaultCode.OvershootTopSpeed"/>.</summary>
    public const string OvershootTopSpeedCode = "overshoot-top-speed";

    /// <summary>The code of <see cref="FaultCode.WeakBrake"/>.</summary>
    public const string WeakBrakeCode = "weak-brake";

    /// <summary>The code of <see cref="FaultCode.UnderSteer"/>.</summary>
    public const string UnderSteerCode = "under-steer";

    /// <summary>The code of <see cref="FaultCode.SinksOnSlopes"/>.</summary>
    public const string SinksOnSlopesCode = "sinks-on-slopes";

    /// <summary>The code of <see cref="FaultCode.SticksToRamp"/>.</summary>
    public const string SticksToRampCode = "sticks-to-ramp";

    /// <summary>The code of <see cref="FaultCode.VehiclesPassThrough"/>.</summary>
    public const string VehiclesPassThroughCode = "vehicles-pass-through";

    /// <summary>The code of <see cref="FaultCode.NoContinuousCollision"/>.</summary>
    public const string NoContinuousCollisionCode = "no-continuous-collision";

    /// <summary>The code of <see cref="FaultCode.StateSurvivesReload"/>.</summary>
    public const string StateSurvivesReloadCode = "state-survives-reload";

    /// <summary>The code of <see cref="FaultCode.HiddenAccumulator"/>.</summary>
    public const string HiddenAccumulatorCode = "hidden-accumulator";

    /// <summary>The code of <see cref="FaultCode.RejectedCommandApplied"/>.</summary>
    public const string RejectedCommandAppliedCode = "rejected-command-applied";

    /// <summary>The code of <see cref="FaultCode.NonFiniteVelocity"/>.</summary>
    public const string NonFiniteVelocityCode = "non-finite-velocity";

    /// <summary>The code of <see cref="FaultCode.DrivesOutOfBounds"/>.</summary>
    public const string DrivesOutOfBoundsCode = "drives-out-of-bounds";

    /// <summary>The code of <see cref="FaultCode.CoverageParked"/>.</summary>
    public const string CoverageParkedCode = "coverage-parked";

    /// <summary>The code of <see cref="FaultCode.BrowserPerturbStep15"/>.</summary>
    public const string BrowserPerturbStep15Code = "browser-perturb-step-15";

    /// <summary>The code of <see cref="FaultCode.BrowserHiddenAccumulator"/>.</summary>
    public const string BrowserHiddenAccumulatorCode = "browser-hidden-accumulator";

    /// <summary>
    /// The fault whose code is <paramref name="code"/>, matched ordinally; false, with
    /// <see cref="FaultCode.None"/>, for a code the fixture does not hold.
    /// </summary>
    public static bool TryParse(string? code, out FaultCode fault)
    {
        for (var candidate = FaultCode.None; candidate <= Last; candidate++)
        {
            if (string.Equals(Code(candidate), code, System.StringComparison.Ordinal))
            {
                fault = candidate;
                return true;
            }
        }

        fault = FaultCode.None;
        return false;
    }

    /// <summary>The code of <paramref name="fault"/>.</summary>
    /// <exception cref="System.ArgumentOutOfRangeException"><paramref name="fault"/> is not a member of <see cref="FaultCode"/>.</exception>
    public static string Code(FaultCode fault) => fault switch
    {
        FaultCode.None => NoneCode,
        FaultCode.OvershootTopSpeed => OvershootTopSpeedCode,
        FaultCode.WeakBrake => WeakBrakeCode,
        FaultCode.UnderSteer => UnderSteerCode,
        FaultCode.SinksOnSlopes => SinksOnSlopesCode,
        FaultCode.SticksToRamp => SticksToRampCode,
        FaultCode.VehiclesPassThrough => VehiclesPassThroughCode,
        FaultCode.NoContinuousCollision => NoContinuousCollisionCode,
        FaultCode.StateSurvivesReload => StateSurvivesReloadCode,
        FaultCode.HiddenAccumulator => HiddenAccumulatorCode,
        FaultCode.RejectedCommandApplied => RejectedCommandAppliedCode,
        FaultCode.NonFiniteVelocity => NonFiniteVelocityCode,
        FaultCode.DrivesOutOfBounds => DrivesOutOfBoundsCode,
        FaultCode.CoverageParked => CoverageParkedCode,
        FaultCode.BrowserPerturbStep15 => BrowserPerturbStep15Code,
        FaultCode.BrowserHiddenAccumulator => BrowserHiddenAccumulatorCode,
        _ => throw new System.ArgumentOutOfRangeException(nameof(fault), fault, "Not a fixture fault."),
    };
}
