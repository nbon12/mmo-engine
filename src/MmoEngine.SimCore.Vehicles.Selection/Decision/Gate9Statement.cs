namespace MmoEngine.SimCore.Vehicles.Selection.Decision;

/// <summary>
/// The record's <c>gate9</c> (FR-027; specs/016-vehicle-physics-selection/contracts/decision-record.md, <c>gate9</c>).
/// Gate 9's vehicle exit criterion is met only when every mode's outcome is BitExact, whatever each mode's winner, because
/// gate 9's WebAssembly build mode is still open. The statement names the BitExact modes in mode order, each followed by its
/// winner; then the NonExact modes, saying that a NonExact mode does not by itself meet the criterion; then the None
/// modes; then the verdict: met whichever mode gate 9 picks, not met but met once gate 9 picks one of the BitExact modes,
/// or not met.
/// </summary>
public static class Gate9Statement
{
    /// <summary>What the statement says when a mode is NonExact (FR-027, US3 scenario 4).</summary>
    public const string NotByItself = "does not by itself meet gate 9's vehicle exit criterion";

    /// <summary>The verdict when the criterion is not met (US3 scenario 5).</summary>
    public const string NotMet = "gate 9's vehicle exit criterion is not met";

    /// <summary>What the statement adds when some mode, not every mode, is BitExact.</summary>
    public const string WouldBeMet = "would be met once gate 9 picks";

    /// <summary>The verdict and statement for <paramref name="modes"/>, the rule's result per mode in mode order.</summary>
    /// <exception cref="ArgumentNullException">The modes are null.</exception>
    public static Gate9Verdict For(IReadOnlyList<ModeDecision> modes)
    {
        ArgumentNullException.ThrowIfNull(modes);
        var bitExact = modes.Where(mode => mode.Outcome == DecisionOutcome.BitExact).ToArray();
        var nonExact = modes.Where(mode => mode.Outcome == DecisionOutcome.NonExact).ToArray();
        var none = modes.Where(mode => mode.Outcome == DecisionOutcome.None).ToArray();
        var met = modes.Count > 0 && bitExact.Length == modes.Count;

        var parts = new List<string>();
        if (bitExact.Length > 0)
        {
            parts.Add($"BitExact in {Join(bitExact.Select(WithWinner), "and")}.");
        }

        if (nonExact.Length > 0)
        {
            parts.Add($"NonExact in {Join(nonExact.Select(WithWinner), "and")}: a NonExact mode {NotByItself}, and the record is provisional.");
        }

        if (none.Length > 0)
        {
            parts.Add($"None in {Join(none.Select(mode => mode.Mode), "and")}.");
        }

        if (met)
        {
            parts.Add("Every mode is BitExact, so gate 9's vehicle exit criterion is met whichever build mode gate 9 picks.");
        }
        else if (bitExact.Length > 0)
        {
            parts.Add($"Not every mode is BitExact, so {NotMet}; it {WouldBeMet} {Join(bitExact.Select(mode => mode.Mode), "or")} as its WebAssembly build mode.");
        }
        else if (none.Length == modes.Count)
        {
            parts.Add($"No mode has a winner, so {NotMet}.");
        }
        else
        {
            parts.Add($"No mode is BitExact, so {NotMet}.");
        }

        return new Gate9Verdict(met, string.Join(' ', parts));
    }

    private static string WithWinner(ModeDecision mode) => $"{mode.Mode} with {mode.Winner}";

    /// <summary><c>a</c>, <c>a and b</c>, <c>a, b and c</c> (or <paramref name="conjunction"/> in place of <c>and</c>).</summary>
    internal static string Join(IEnumerable<string> items, string conjunction)
    {
        var list = items.ToArray();
        return list.Length switch
        {
            0 => string.Empty,
            1 => list[0],
            _ => $"{string.Join(", ", list[..^1])} {conjunction} {list[^1]}",
        };
    }
}
