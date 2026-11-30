namespace MmoEngine.SimCore.Vehicles.Fixture;

/// <summary>
/// The fault the fixture engine runs with (FR-035; specs/016-vehicle-physics-selection/research.md R22,
/// data-model.md, Fixture engine and fault table): <see cref="None"/>, the plain physics every check must
/// pass, or one of the fault table's model faults, each aimed at exactly one check or status row. The
/// fault in effect is the pin file's <c>fault</c> member or <c>--fault</c> (contracts/vehicles-cli.md,
/// Faults), named by its code in <see cref="FaultCodes"/>.
/// </summary>
/// <remarks>
/// Only <see cref="None"/> exists until the fault table's model faults are added (tasks.md T073), so every
/// other code is refused by <see cref="FaultCodes.TryParse"/>.
/// </remarks>
public enum FaultCode : byte
{
    /// <summary>No fault: the fixture's plain model (code <c>none</c>).</summary>
    None = 0,
}

/// <summary>The codes of <see cref="FaultCode"/>, as the pin file, the fault table and <c>--fault</c> write them.</summary>
public static class FaultCodes
{
    /// <summary>The code of <see cref="FaultCode.None"/>.</summary>
    public const string NoneCode = "none";

    /// <summary>
    /// The fault whose code is <paramref name="code"/>, matched ordinally; false, with
    /// <see cref="FaultCode.None"/>, for a code the fixture does not hold.
    /// </summary>
    public static bool TryParse(string? code, out FaultCode fault)
    {
        switch (code)
        {
            case NoneCode:
                fault = FaultCode.None;
                return true;
            default:
                fault = FaultCode.None;
                return false;
        }
    }

    /// <summary>The code of <paramref name="fault"/>.</summary>
    /// <exception cref="System.ArgumentOutOfRangeException"><paramref name="fault"/> is not a member of <see cref="FaultCode"/>.</exception>
    public static string Code(FaultCode fault) => fault switch
    {
        FaultCode.None => NoneCode,
        _ => throw new System.ArgumentOutOfRangeException(nameof(fault), fault, "Not a fixture fault."),
    };
}
