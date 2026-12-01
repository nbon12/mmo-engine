using MmoEngine.SimCore.Vehicles.Server.Checks;

namespace MmoEngine.SimCore.Vehicles.Selection.Locks;

/// <summary>One site that ran in the counted window: the called member, the calling method and its count.</summary>
public sealed record CountedLockSite(string Member, string Method, long Count)
{
    /// <summary>
    /// The site as <c>simcore vehicles lockcount</c> prints it and the selection report names its function:
    /// <c>&lt;member&gt; in &lt;method&gt;</c>, or a native function's name alone (an empty <see cref="Method"/>).
    /// </summary>
    public string Function => Method.Length == 0 ? Member : $"{Member} in {Method}";
}

/// <summary>
/// The lock check's result (US1 scenario 12, FR-034; research R16; tasks.md T060, T077): what the counted window of
/// <c>simcore vehicles lockcount</c> took. <see cref="LockCalls"/> is the counts' sum; <see cref="Counted"/> one entry
/// per site that ran, in site order; <see cref="Verdict"/> <see cref="CheckVerdict.Pass"/> with no lock call and else
/// <see cref="CheckVerdict.Fail"/>, whose <see cref="Reason"/> is <c>TakesLock</c> (null on a pass); and the window's
/// source, warm-up steps, counted steps and rejections.
/// </summary>
public sealed record LockCountResult
{
    /// <summary>FR-037's reason for a lock taken: <c>TakesLock</c> <c>{function}</c>.</summary>
    public const string TakesLock = CheckReasons.TakesLock;

    /// <summary>The engine the window stepped.</summary>
    public required string Engine { get; init; }

    /// <summary>The stepping source, <c>steady-&lt;n&gt;</c>.</summary>
    public required string Source { get; init; }

    /// <summary>The warm-up steps before the counted window.</summary>
    public required int WarmupSteps { get; init; }

    /// <summary>The counted steps.</summary>
    public required int Steps { get; init; }

    /// <summary>
    /// The <c>vehicleInputRejections</c> events of the counted steps, one per rejected vehicle command (the
    /// <c>&lt;r&gt; rejections</c> of <c>vehicles lockcount</c>'s line); any nonzero value means a counted step was not the
    /// steady state's, which the command exits 2 for.
    /// </summary>
    public required int Rejections { get; init; }

    /// <summary>The lock calls counted, every site's count summed.</summary>
    public required long LockCalls { get; init; }

    /// <summary>Each site that ran, in site order.</summary>
    public required IReadOnlyList<CountedLockSite> Counted { get; init; }

    /// <summary><see cref="CheckVerdict.Pass"/> when no lock was counted, else <see cref="CheckVerdict.Fail"/>.</summary>
    public CheckVerdict Verdict => LockCalls == 0 ? CheckVerdict.Pass : CheckVerdict.Fail;

    /// <summary>Null on a pass, else <see cref="TakesLock"/>.</summary>
    public string? Reason => LockCalls == 0 ? null : TakesLock;

    /// <summary>
    /// The result of a counted window over <paramref name="sites"/>, whose slot i counted <paramref name="counts"/>[i].
    /// </summary>
    /// <exception cref="ArgumentException">An argument is null or empty, or the counts do not match the sites.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A step count, the rejections or a count is negative.</exception>
    public static LockCountResult FromCounts(
        string engine,
        string source,
        int warmupSteps,
        int steps,
        int rejections,
        IReadOnlyList<LockSite> sites,
        IReadOnlyList<long> counts)
    {
        ArgumentException.ThrowIfNullOrEmpty(engine);
        ArgumentException.ThrowIfNullOrEmpty(source);
        ArgumentOutOfRangeException.ThrowIfNegative(warmupSteps);
        ArgumentOutOfRangeException.ThrowIfNegative(steps);
        ArgumentOutOfRangeException.ThrowIfNegative(rejections);
        ArgumentNullException.ThrowIfNull(sites);
        ArgumentNullException.ThrowIfNull(counts);
        if (sites.Count != counts.Count)
        {
            throw new ArgumentException($"{counts.Count} counts for {sites.Count} sites; each site has one slot.", nameof(counts));
        }

        var counted = new List<CountedLockSite>();
        long total = 0;
        for (var i = 0; i < sites.Count; i++)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(counts[i]);
            if (counts[i] > 0)
            {
                counted.Add(new CountedLockSite(sites[i].Member, sites[i].Method, counts[i]));
                total = checked(total + counts[i]);
            }
        }

        return new LockCountResult
        {
            Engine = engine,
            Source = source,
            WarmupSteps = warmupSteps,
            Steps = steps,
            Rejections = rejections,
            LockCalls = total,
            Counted = counted,
        };
    }
}
