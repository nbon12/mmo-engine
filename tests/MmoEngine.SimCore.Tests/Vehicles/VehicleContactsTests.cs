using MmoEngine.SimCore.Geometry;
using MmoEngine.SimCore.Tests.Vehicles.Config;
using MmoEngine.SimCore.Vehicles;
using MmoEngine.SimCore.World;

namespace MmoEngine.SimCore.Tests.Vehicles;

/// <summary>
/// <c>VehicleContacts</c>, stage V5 of the vehicle step (FR-012, specs/016-vehicle-physics-selection/data-model.md,
/// World step order; contracts/vehicle-formats.md#vehicle-events; tasks.md T020): the core derives vehicle
/// contact events from the canonical poses, never from the engine. A contact begins in a step when the pair's
/// oriented-box separation (<c>ChassisBox</c>, from the positions, orientations and the configured
/// half-extents and offset) is at most <c>vehicles.contactTolerance</c> at the end of the step and was above
/// it at the end of the step before, the loaded state's poses for the first step after a load. Contacts are
/// listed by ascending pair (lower ID, higher ID), and at most 8 × <c>vehicles.maxVehicles</c> begin in one
/// step; more fault the step with <c>QueryCapacityExceeded</c> at <c>events.vehicleContacts.count</c>.
/// </summary>
/// <remarks>
/// <para>
/// <c>new VehicleContacts(CompiledVehicleConfig config)</c> is the world-owned stage, with its event buffer of
/// <c>Capacity</c> = 8 × <c>maxVehicles</c> allocated once. <c>Derive(previous, next)</c> takes the vehicles at
/// the end of the step before and at the end of this step, the same vehicles in ascending ID, and returns
/// <c>default(StepFault)</c> (code <c>None</c>) or the fault; <c>Contacts</c> is then the begun contacts of
/// that call (empty after a fault), each a <c>VehicleContactEvent</c> with <c>LowerId</c> and
/// <c>HigherId</c>. The stage keeps no pose of its own between calls: the previous poses are the ones it is
/// given, which the world sets to the loaded state's on <c>Reset</c>.
/// </para>
/// <para>
/// Every chassis here has the contract's placeholders: half-extents (1.0, 0.75, 2.25) m, the box 0.25 m above
/// the centre of mass, and a contact tolerance of 0.03 m, except in the tie rows, which compile 0.03125 m, a
/// tolerance a separation can equal exactly. Two upright, unrotated chassis side by side along X with their
/// centres dx apart are separated by dx − 2.0 m.
/// </para>
/// </remarks>
public sealed class VehicleContactsTests
{
    private const int StepRateHz = 30;
    private const float CentreHeight = 0.85f;
    private const uint FirstId = 3;
    private const uint SecondId = 7;

    /// <summary>The placeholder contact tolerance, 0.03 m.</summary>
    private const float PlaceholderTolerance = 0.03f;

    /// <summary>
    /// A contact tolerance a separation can equal exactly: 0.03125 = 2⁻⁵ m. A second chassis at x = 2.03125 m is
    /// exactly that far from the first (|2.03125| − (1.0 + 1.0), every step exact), which no placement reaches
    /// with the placeholder's 0.03 m.
    /// </summary>
    private const float ExactTolerance = 0.03125f;

    /// <summary>The second chassis' centre x at which the separation is exactly <see cref="ExactTolerance"/>.</summary>
    private const float ExactlyAtX = 2.03125f;

    /// <summary>
    /// The second vehicle's poses per row, in the order the steps reach them (index 0 is the loaded state), and
    /// the contact tolerance the row compiles with.
    /// </summary>
    private static readonly (string Name, Pose[] Frames, bool[] Begins, float Tolerance)[] CrossingRows =
    [
        ("apart-then-within", Gaps(0.5, 0.02), Steps(true), PlaceholderTolerance),
        ("apart-then-touching", Gaps(0.5, 0.0), Steps(true), PlaceholderTolerance),
        ("apart-then-overlapping", Gaps(0.5, -0.3), Steps(true), PlaceholderTolerance),
        ("just-outside-then-just-inside", Gaps(0.035, 0.025), Steps(true), PlaceholderTolerance),
        ("apart-then-just-outside", Gaps(0.5, 0.035), Steps(false), PlaceholderTolerance),
        ("apart-then-apart", Gaps(2.0, 1.0), Steps(false), PlaceholderTolerance),
        ("already-within", Gaps(0.02, 0.01), Steps(false), PlaceholderTolerance),
        ("already-overlapping", Gaps(-0.2, -0.25), Steps(false), PlaceholderTolerance),
        ("within-then-apart", Gaps(0.02, 0.5), Steps(false), PlaceholderTolerance),
        ("just-inside-then-just-outside", Gaps(0.025, 0.035), Steps(false), PlaceholderTolerance),
        ("leaves-and-comes-back", Gaps(0.5, 0.02, 0.01, 0.5, 0.02, -0.1), Steps(true, false, false, true, false), PlaceholderTolerance),
        ("yawed-90-apart-then-within", Yawed(3.75, 3.27), Steps(true), PlaceholderTolerance),
        ("yawed-90-overlaps-only-because-it-is-rotated", Yawed(4.0, 3.0), Steps(true), PlaceholderTolerance),
        ("roof-down-above-the-offset-is-applied", RoofDownAbove(3.85, 2.87), Steps(true), PlaceholderTolerance),

        // The tie, at a tolerance the separation can equal: "at most" the tolerance at the end of the step, and
        // "above" it at the end of the step before.
        ("apart-then-exactly-at-the-tolerance", [Beside(0.5), BesideAt(ExactlyAtX)], Steps(true), ExactTolerance),
        ("exactly-at-the-tolerance-then-within", [BesideAt(ExactlyAtX), Beside(0.02)], Steps(false), ExactTolerance),
        ("apart-then-one-ulp-past-the-tolerance", [Beside(0.5), BesideAt(float.BitIncrement(ExactlyAtX))], Steps(false), ExactTolerance),
        ("one-ulp-past-then-exactly-at-the-tolerance", [BesideAt(float.BitIncrement(ExactlyAtX)), BesideAt(ExactlyAtX)], Steps(true), ExactTolerance),
    ];

    /// <summary>The 2 × 2 grid of chassis whose neighbours, diagonals included, are 0.01 m apart.</summary>
    private static readonly Vec3[] GridSlots =
    [
        new(0f, CentreHeight, 0f),
        new(2.01f, CentreHeight, 0f),
        new(0f, CentreHeight, 4.51f),
        new(2.01f, CentreHeight, 4.51f),
    ];

    public static TheoryData<string> Crossings => [.. CrossingRows.Select(r => r.Name)];

    public static TheoryData<string> OrderCases => ["grid-in-id-order", "grid-in-reverse-id-order", "a-subset-begins", "all-four-stacked"];

    /// <summary>Rows <c>(name, maxVehicles, vehicles, pairs already in contact, faults)</c>.</summary>
    public static TheoryData<string, int, int, int, bool> CapacityCases => new()
    {
        { "seventeen-every-pair-is-exactly-eight-times-seventeen", 17, 17, 0, false },
        { "eighteen-at-capacity", 18, 18, 9, false },
        { "eighteen-one-over-capacity", 18, 18, 8, true },
        { "eighteen-every-pair", 18, 18, 0, true },
        { "placeholder-sixty-four-at-capacity", 64, 33, 16, false },
        { "placeholder-sixty-four-one-over-capacity", 64, 33, 15, true },
        { "two-hundred-fifty-six-at-capacity", 256, 65, 32, false },
        { "two-hundred-fifty-six-one-over-capacity", 256, 65, 31, true },
    };

    /// <summary>
    /// FR-012 and US1 scenario 6 ("the vehicle contact event for the pair appears exactly at the first step at
    /// which their chassis' oriented-box separation ... is at most the contact tolerance"): Given two vehicles
    /// (IDs 3 and 7) whose poses at the end of each step are the row's, When each step's contacts are derived,
    /// Then the pair's contact begins exactly in the steps where the separation is ≤ the tolerance (the
    /// placeholder 0.03 m, or 0.03125 m in the tie rows) at the end of the step and was &gt; it at the end of
    /// the step before:
    /// <list type="bullet">
    /// <item><description>it begins when the separation crosses into the tolerance, whether the pair ends
    /// within it, touching or overlapping, and just across it (0.035 → 0.025 m);</description></item>
    /// <item><description>the tie counts as within: a separation of exactly the tolerance at the end of the
    /// step begins the contact (0.5 m → exactly 0.03125 m, and one ulp past it → exactly at it), a separation
    /// of exactly the tolerance at the end of the step before means the pair was already in contact (exactly
    /// 0.03125 m → 0.02 m begins nothing), and one ulp past the tolerance is outside it (0.5 m → one ulp past
    /// 0.03125 m begins nothing);</description></item>
    /// <item><description>a pair already in contact at the end of the step before begins nothing (0.02 → 0.01 m,
    /// overlapping → overlapping), nor does a pair that stays outside (0.5 → 0.035 m) or leaves; a pair that
    /// leaves and comes back begins again;</description></item>
    /// <item><description>the separation is the oriented boxes': a chassis yawed 90° is reached along its
    /// length, and one rolled onto its roof has its box below its centre of mass (the offset applied),
    /// 2 × chassisOffsetY = 0.5 m lower than an unrotated box, so at y = 2.87 it is 0.02 m from the chassis
    /// below and its contact begins, where an unrotated box would still be 0.52 m away;</description></item>
    /// <item><description>the first step after a load uses the loaded poses: the stage keeps nothing between
    /// calls, so a stage that has first derived an unrelated history (the pair crossing the other way) gives,
    /// from the loaded poses on, exactly the events of a fresh stage.</description></item>
    /// </list>
    /// Every call returns no fault.
    /// </summary>
    [Theory]
    [MemberData(nameof(Crossings))]
    public void AContactBeginsOnlyWhenTheSeparationCrossesTheTolerance(string caseName)
    {
        var row = CrossingRows.Single(r => r.Name == caseName);
        Assert.True(row.Frames.Length == row.Begins.Length + 1, $"{caseName}: the row has {row.Frames.Length} poses for {row.Begins.Length} steps");
        var config = Compiled(maxVehicles: 64, row.Tolerance);
        var fresh = new VehicleContacts(config);
        var withHistory = new VehicleContacts(config);

        // An unrelated history before the load: the pair crossing into contact if the loaded poses are apart,
        // and out of it if they are within the tolerance.
        var loadedWithin = row.Frames[0].Gap <= row.Tolerance;
        var historyBefore = Pair(loadedWithin ? Beside(0.02) : Beside(0.5));
        var historyAfter = Pair(loadedWithin ? Beside(0.5) : Beside(0.02));
        var historyStep = withHistory.Derive(historyBefore, historyAfter);
        Assert.True(historyStep.Code == StepFaultCode.None, $"{caseName}: the history step faulted with {historyStep.Code} at {historyStep.Path}");

        for (var step = 1; step < row.Frames.Length; step++)
        {
            var previous = Pair(row.Frames[step - 1]);
            var next = Pair(row.Frames[step]);
            var expected = row.Begins[step - 1] ? new[] { (FirstId, SecondId) } : Array.Empty<(uint, uint)>();
            var label = $"{caseName}, step {step} (the second chassis from {row.Frames[step - 1].Describe()} to {row.Frames[step].Describe()})";

            var fault = fresh.Derive(previous, next);
            Assert.True(fault.Code == StepFaultCode.None, $"{label}: Derive faulted with {fault.Code} at {fault.Path}");
            var contacts = Pairs(fresh.Contacts);
            Assert.True(
                contacts.SequenceEqual(expected),
                $"{label}: the begun contacts are [{string.Join(", ", contacts)}], expected [{string.Join(", ", expected)}]");

            var historyFault = withHistory.Derive(previous, next);
            Assert.True(historyFault.Code == StepFaultCode.None, $"{label}, after a history: Derive faulted with {historyFault.Code} at {historyFault.Path}");
            var afterHistory = Pairs(withHistory.Contacts);
            Assert.True(
                afterHistory.SequenceEqual(expected),
                $"{label}, after an unrelated history: the begun contacts are [{string.Join(", ", afterHistory)}], expected the loaded poses' [{string.Join(", ", expected)}]");
        }
    }

    /// <summary>
    /// The tie rows' premise: with identity orientations, the oriented-box separation of the second chassis at
    /// x = 2.03125 m is exactly 0.03125 m, bit for bit, and at the next float above it is strictly greater, so
    /// those rows test the tie itself and a later change to the box arithmetic that loses the exactness fails
    /// here rather than quietly weakening them.
    /// </summary>
    [Fact]
    public void TheTieRowsPosesSitExactlyAtAndOneUlpPastTheTolerance()
    {
        var config = Compiled(maxVehicles: 64, ExactTolerance);
        var origin = new Vec3(0f, CentreHeight, 0f);
        var atTie = ChassisBox.Separation(origin, Pose.Identity, BesideAt(ExactlyAtX).Position, Pose.Identity, config.ChassisHalfExtents, config.ChassisOffsetY);
        var pastTie = ChassisBox.Separation(origin, Pose.Identity, BesideAt(float.BitIncrement(ExactlyAtX)).Position, Pose.Identity, config.ChassisHalfExtents, config.ChassisOffsetY);

        Assert.True(
            BitConverter.SingleToUInt32Bits(config.ContactTolerance) == BitConverter.SingleToUInt32Bits(ExactTolerance),
            $"the compiled tolerance is {config.ContactTolerance:R}, expected {ExactTolerance:R}");
        Assert.True(
            BitConverter.SingleToUInt32Bits(atTie) == BitConverter.SingleToUInt32Bits(ExactTolerance),
            $"the separation at x = {ExactlyAtX:R} is {atTie:R} (0x{BitConverter.SingleToUInt32Bits(atTie):x8}), expected exactly {ExactTolerance:R}");
        Assert.True(pastTie > ExactTolerance, $"the separation one ulp past x = {ExactlyAtX:R} is {pastTie:R}, expected above {ExactTolerance:R}");
    }

    /// <summary>
    /// FR-012 ("Contacts are listed by ascending pair of vehicle IDs") and the spec's Edge Cases ("Several
    /// contacts that begin in the same step are listed in a fixed order"): Given four vehicles with IDs 2, 5,
    /// 9 and 11, all apart at the end of the step before, When they all end the step touching (a 2 × 2 grid
    /// 0.01 m apart, whichever vehicle takes which corner, or all four stacked on one spot), Then the begun
    /// contacts are exactly (2, 5), (2, 9), (2, 11), (5, 9), (5, 11), (9, 11) in that order; and When (2, 9) and
    /// (5, 11) were already touching, Then exactly (2, 5), (2, 11), (5, 9), (9, 11) begin, in that order.
    /// </summary>
    [Theory]
    [MemberData(nameof(OrderCases))]
    public void ContactsAreListedByAscendingPair(string caseName)
    {
        uint[] ids = [2, 5, 9, 11];
        var (previous, next, expected) = OrderCase(caseName, ids);

        var contacts = new VehicleContacts(Compiled(maxVehicles: 64));
        var fault = contacts.Derive(Vehicles(ids, previous), Vehicles(ids, next));

        Assert.True(fault.Code == StepFaultCode.None, $"{caseName}: Derive faulted with {fault.Code} at {fault.Path}");
        var actual = Pairs(contacts.Contacts);
        Assert.True(
            actual.SequenceEqual(expected),
            $"{caseName}: the begun contacts are [{string.Join(", ", actual)}], expected [{string.Join(", ", expected)}]");
    }

    /// <summary>
    /// contracts/vehicle-formats.md#vehicle-events (<c>events.vehicleContacts</c>: capacity "8 ×
    /// <c>vehicles.maxVehicles</c>; more begun contacts in one step fault the step with
    /// <c>QueryCapacityExceeded</c> at <c>events.vehicleContacts.count</c>"): Given a configuration with the
    /// row's <c>maxVehicles</c> (17, 18, the placeholder 64 and the maximum 256), the stage's capacity is 8 ×
    /// that. Given the row's vehicles all apart at the end of the step before, except the row's disjoint pairs,
    /// already touching, When every vehicle ends the step overlapping every other, Then every other pair begins:
    /// when that is at most the capacity (exactly 8 × 17, 144, 512 and 2,048 included), Derive returns no fault
    /// and lists them all in ascending pair; when it is one or more past it (145, 153, 513 and 2,049), Derive
    /// returns <c>QueryCapacityExceeded</c> at <c>events.vehicleContacts.count</c> and lists no contact.
    /// </summary>
    [Theory]
    [MemberData(nameof(CapacityCases))]
    public void MoreThanEightTimesMaxVehiclesBegunContactsFaultTheStep(string caseName, int maxVehicles, int vehicleCount, int pairsInContact, bool faults)
    {
        var contacts = new VehicleContacts(Compiled(maxVehicles));
        Assert.True(
            contacts.Capacity == 8 * maxVehicles,
            $"{caseName}: Capacity is {contacts.Capacity}, expected 8 × maxVehicles {maxVehicles} = {8 * maxVehicles}");

        var ids = Enumerable.Range(0, vehicleCount).Select(k => (uint)((2 * k) + 1)).ToArray();
        var previous = new Vec3[vehicleCount];
        for (var k = 0; k < vehicleCount; k++)
        {
            // Disjoint pairs (0, 1), (2, 3), ... touching, 0.01 m apart; every other vehicle 20 m from any other.
            var inPair = k < 2 * pairsInContact;
            var x = inPair ? (20f * (k / 2)) + (k % 2 == 0 ? 0f : 2.01f) : 20f * (pairsInContact + (k - (2 * pairsInContact)));
            previous[k] = new Vec3(x, CentreHeight, inPair ? 0f : 100f);
        }

        var next = Enumerable.Range(0, vehicleCount).Select(k => new Vec3(0.01f * k, CentreHeight, 0f)).ToArray();
        var expected = AllPairs(ids)
            .Where(p => !IsPairInContact(ids, p, pairsInContact))
            .ToArray();
        var total = (vehicleCount * (vehicleCount - 1) / 2) - pairsInContact;
        Assert.True(expected.Length == total, $"{caseName}: this test expects {expected.Length} begun contacts, {total} by count");
        Assert.True(
            faults == (total > 8 * maxVehicles),
            $"{caseName}: the row says faults {faults} for {total} begun contacts and a capacity of {8 * maxVehicles}");

        var fault = contacts.Derive(Vehicles(ids, previous), Vehicles(ids, next));

        if (faults)
        {
            Assert.True(
                fault.Code == StepFaultCode.QueryCapacityExceeded,
                $"{caseName}: {total} begun contacts past the capacity {8 * maxVehicles} gave {fault.Code}, expected QueryCapacityExceeded");
            Assert.Equal("events.vehicleContacts.count", fault.Path);
            Assert.True(contacts.Contacts.IsEmpty, $"{caseName}: a faulted derivation lists {contacts.Contacts.Length} contacts, expected none");
        }
        else
        {
            Assert.True(fault.Code == StepFaultCode.None, $"{caseName}: {total} begun contacts within the capacity faulted with {fault.Code} at {fault.Path}");
            var actual = Pairs(contacts.Contacts);
            Assert.True(
                actual.SequenceEqual(expected),
                $"{caseName}: {actual.Length} contacts listed, expected the {expected.Length} pairs not already in contact in ascending order; "
                    + $"the first listed: [{string.Join(", ", actual.Take(8))}]");
        }
    }

    /// <summary>
    /// The order row's poses of vehicles 2, 5, 9 and 11 at the end of the step before and of this step, and
    /// the contacts that begin: the grid with each vehicle in its ID's corner, or in the reverse corner, after
    /// the same grid spread five times wider; the grid after (2, 9) and (5, 11) were already touching, 40 m
    /// apart; or all four stacked 0.1 m apart after the wide grid.
    /// </summary>
    private static (Vec3[] Previous, Vec3[] Next, (uint, uint)[] Expected) OrderCase(string caseName, uint[] ids)
    {
        var wide = Scaled(GridSlots, 5f);
        switch (caseName)
        {
            case "grid-in-id-order":
                return (wide, GridSlots, AllPairs(ids));
            case "grid-in-reverse-id-order":
                return (Reversed(wide), Reversed(GridSlots), AllPairs(ids));
            case "a-subset-begins":
                var apart = new[]
                {
                    new Vec3(0f, CentreHeight, 0f),
                    new Vec3(0f, CentreHeight, 40f),
                    new Vec3(2.01f, CentreHeight, 0f),
                    new Vec3(2.01f, CentreHeight, 40f),
                };
                var grid = new[] { GridSlots[0], GridSlots[2], GridSlots[1], GridSlots[3] };
                return (apart, grid, new[] { (2u, 5u), (2u, 11u), (5u, 9u), (9u, 11u) });
            case "all-four-stacked":
                var stacked = new[]
                {
                    new Vec3(0f, CentreHeight, 0f),
                    new Vec3(0.1f, CentreHeight, 0f),
                    new Vec3(0.2f, CentreHeight, 0f),
                    new Vec3(0.3f, CentreHeight, 0f),
                };
                return (wide, stacked, AllPairs(ids));
            default:
                throw new ArgumentOutOfRangeException(nameof(caseName), caseName, "Unknown case.");
        }
    }

    private static bool[] Steps(params bool[] begins) => begins;

    private static Vec3[] Reversed(Vec3[] slots) => [slots[3], slots[2], slots[1], slots[0]];

    /// <summary>The placeholders with <paramref name="maxVehicles"/> and <paramref name="contactTolerance"/>, compiled at 30 Hz.</summary>
    private static CompiledVehicleConfig Compiled(int maxVehicles, float contactTolerance = PlaceholderTolerance)
    {
        var vehicles = VehicleConfigRuleTableTests.Placeholders();
        vehicles.MaxVehicles = maxVehicles;
        vehicles.ContactTolerance = contactTolerance;
        return CompiledVehicleConfig.Create(vehicles, StepRateHz);
    }

    /// <summary>The first vehicle upright at the origin and the second at <paramref name="pose"/>.</summary>
    private static VehicleState[] Pair(Pose pose) =>
    [
        Vehicle(FirstId, new Vec3(0f, CentreHeight, 0f), Pose.Identity),
        Vehicle(SecondId, pose.Position, pose.Orientation),
    ];

    private static VehicleState[] Vehicles(uint[] ids, Vec3[] positions) =>
        [.. ids.Select((id, k) => Vehicle(id, positions[k], Pose.Identity))];

    /// <summary>A vehicle at rest with the default wheels: only its ID and pose matter to the contacts.</summary>
    private static VehicleState Vehicle(uint id, Vec3 position, Quat orientation) => new()
    {
        Id = id,
        Position = position,
        Orientation = orientation,
    };

    /// <summary>The second chassis upright and unrotated beside the first along +X, <paramref name="gap"/> m from it.</summary>
    private static Pose Beside(double gap) => new(new Vec3((float)(2.0 + gap), CentreHeight, 0f), Pose.Identity, gap, "upright");

    private static Pose[] Gaps(params double[] gaps) => [.. gaps.Select(Beside)];

    /// <summary>
    /// The second chassis upright and unrotated beside the first along +X with its centre at exactly
    /// <paramref name="x"/>, with no rounding through double; its separation is x − 2.0 m.
    /// </summary>
    private static Pose BesideAt(float x) => new(new Vec3(x, CentreHeight, 0f), Pose.Identity, (double)x - 2.0, "upright");

    /// <summary>
    /// The second chassis yawed 90° about Y at x = <paramref name="xs"/>: its length lies along X, so the gap is
    /// x − h_x − h_z = x − 3.25 m.
    /// </summary>
    private static Pose[] Yawed(params double[] xs) =>
        [.. xs.Select(x => new Pose(new Vec3((float)x, CentreHeight, 0f), Pose.AboutY(90.0), x - 3.25, "yawed 90°"))];

    /// <summary>
    /// The second chassis rolled 180° about Z, its centre of mass at y = <paramref name="ys"/> straight above the
    /// first's: its box is 0.25 m below its centre, so its bottom face is at y − 1.0 and the gap to the first
    /// box's top (0.85 + 0.25 + 0.75 = 1.85) is y − 2.85 m (an unrotated box would leave y − 2.35 m).
    /// </summary>
    private static Pose[] RoofDownAbove(params double[] ys) =>
        [.. ys.Select(y => new Pose(new Vec3(0f, (float)y, 0f), Pose.AboutZ(180.0), y - 2.85, "roof down"))];

    private static Vec3[] Scaled(Vec3[] slots, float factor) => [.. slots.Select(s => new Vec3(s.X * factor, s.Y, s.Z * factor))];

    /// <summary>Every pair (lower ID, higher ID) of the ascending IDs, in ascending pair order.</summary>
    private static (uint, uint)[] AllPairs(uint[] ids)
    {
        var pairs = new List<(uint, uint)>();
        for (var i = 0; i < ids.Length; i++)
        {
            for (var j = i + 1; j < ids.Length; j++)
            {
                pairs.Add((ids[i], ids[j]));
            }
        }

        return [.. pairs];
    }

    /// <summary>True when <paramref name="pair"/> is one of the first <paramref name="pairsInContact"/> disjoint pairs (ids[0], ids[1]), (ids[2], ids[3]), ....</summary>
    private static bool IsPairInContact(uint[] ids, (uint Lower, uint Higher) pair, int pairsInContact)
    {
        for (var p = 0; p < pairsInContact; p++)
        {
            if (pair.Lower == ids[2 * p] && pair.Higher == ids[(2 * p) + 1])
            {
                return true;
            }
        }

        return false;
    }

    private static (uint, uint)[] Pairs(ReadOnlySpan<VehicleContactEvent> contacts)
    {
        var pairs = new (uint, uint)[contacts.Length];
        for (var k = 0; k < contacts.Length; k++)
        {
            pairs[k] = (contacts[k].LowerId, contacts[k].HigherId);
        }

        return pairs;
    }

    /// <summary>A chassis pose with the separation from the first chassis it was placed at, for messages and the history choice.</summary>
    private sealed record Pose(Vec3 Position, Quat Orientation, double Gap, string Kind)
    {
        public static Quat Identity { get; } = new(0f, 0f, 0f, 1f);

        /// <summary>The unit quaternion of <paramref name="degrees"/> about +Y, from double.</summary>
        public static Quat AboutY(double degrees)
        {
            var half = degrees * System.Math.PI / 360.0;
            return new Quat(0f, (float)System.Math.Sin(half), 0f, (float)System.Math.Cos(half));
        }

        /// <summary>The unit quaternion of <paramref name="degrees"/> about +Z, from double.</summary>
        public static Quat AboutZ(double degrees)
        {
            var half = degrees * System.Math.PI / 360.0;
            return new Quat(0f, 0f, (float)System.Math.Sin(half), (float)System.Math.Cos(half));
        }

        public string Describe() => $"{Kind} at {Position}, separation {Gap:R} m";
    }
}
