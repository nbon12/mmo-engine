using System.Collections.Generic;

namespace MmoEngine.SimCore.Vehicles.Rapier;

/// <summary>
/// Rapier's engine settings (specs/016-vehicle-physics-selection/contracts/engine-adapter.md#engine-settings), the table's
/// five rows as constants, and the shim identity the adapter accepts. The adapter holds them here, in its own namespace,
/// because the browser host has no pin file to read; <c>RapierEngineTests.SettingsAreTheTableAndEqualThePinFile</c> and
/// <c>IdentityMismatchIsLoadRefused</c> hold them equal to the committed <c>simcore/vehicles/engines/rapier.json</c>'s
/// <c>engineSettings</c> and <c>nativeIdentity</c>. Every load payload carries <see cref="Rows"/>, in ascending ID; the
/// shim applies every entry and hardcodes none.
/// </summary>
public static class RapierSettings
{
    /// <summary>
    /// The shim identity <c>veh_identity</c> must return, exactly (ordinal, every byte), before a load payload crosses:
    /// the pin file's <c>nativeIdentity</c>, which starts with the pinned release, <c>rapier 0.36.1</c>.
    /// </summary>
    public const string NativeIdentity = "rapier 0.36.1 enhanced-determinism=1 simd=off f32 libm=0.2.16";

    /// <summary>Row 1's ID: <c>IntegrationParameters::num_solver_iterations</c>.</summary>
    public const ushort NumSolverIterationsId = 1;

    /// <summary>Row 2's ID: <c>IntegrationParameters::max_ccd_substeps</c>.</summary>
    public const ushort MaxCcdSubstepsId = 2;

    /// <summary>Row 3's ID: each chassis's <c>RigidBodyBuilder::ccd_enabled</c>.</summary>
    public const ushort CcdEnabledId = 3;

    /// <summary>Row 4's ID: each chassis's <c>RigidBodyBuilder::can_sleep</c>.</summary>
    public const ushort CanSleepId = 4;

    /// <summary>Row 5's ID: each collider's <c>friction_combine_rule</c>.</summary>
    public const ushort FrictionCombineRuleId = 5;

    /// <summary>Row 1, <c>numSolverIterations</c>: 4 (a <c>u32</c>, its value).</summary>
    public const uint NumSolverIterations = 4;

    /// <summary>Row 2, <c>maxCcdSubsteps</c>: 1 (a <c>u32</c>, its value).</summary>
    public const uint MaxCcdSubsteps = 1;

    /// <summary>Row 3, <c>ccdEnabled</c>: true (a <c>bool</c>, 1).</summary>
    public const uint CcdEnabled = 1;

    /// <summary>Row 4, <c>canSleep</c>: false (a <c>bool</c>, 0).</summary>
    public const uint CanSleep = 0;

    /// <summary>
    /// Row 5, <c>frictionCombineRule</c>: <c>Average</c>, by the number the table gives it (<c>Average</c> 0, <c>Min</c> 1,
    /// <c>Multiply</c> 2, <c>Max</c> 3), which is not Rapier's own.
    /// </summary>
    public const uint FrictionCombineRuleAverage = 0;

    /// <summary>
    /// The table's rows in ascending ID: the ID, the row's pin-file member and its pinned value's <c>u32</c> encoding
    /// (<c>bits</c>), as the load payload's <c>{u16 id, u32 bits}</c> entries carry them.
    /// </summary>
    public static IReadOnlyList<(ushort Id, string Member, uint Bits)> Rows { get; } =
    [
        (NumSolverIterationsId, "numSolverIterations", NumSolverIterations),
        (MaxCcdSubstepsId, "maxCcdSubsteps", MaxCcdSubsteps),
        (CcdEnabledId, "ccdEnabled", CcdEnabled),
        (CanSleepId, "canSleep", CanSleep),
        (FrictionCombineRuleId, "frictionCombineRule", FrictionCombineRuleAverage),
    ];
}
