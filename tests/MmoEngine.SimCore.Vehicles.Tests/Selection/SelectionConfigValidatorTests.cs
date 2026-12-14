using System.Globalization;
using System.Text;
using System.Text.Json;
using FluentValidation;
using MmoEngine.SimCore.Config;
using MmoEngine.SimCore.Tests.Support;
using MmoEngine.SimCore.Vehicles.Selection.Config;

namespace MmoEngine.SimCore.Vehicles.Tests.Selection;

/// <summary>
/// The selection configuration (FR-036, specs/016-vehicle-physics-selection/contracts/selection-config.md):
/// <c>SelectionConfigValidator</c> (FluentValidation) refuses an invalid file with one
/// <c>&lt;path&gt;: &lt;message&gt;</c> line per invalid field, in the rule table's order; every member is
/// required and an unknown member is refused; numbers are read as <see cref="decimal"/>; and
/// <c>SelectionConfigFingerprint</c> depends on the values only.
/// </summary>
/// <remarks>
/// <para>
/// The API these tests call: <c>SelectionConfigValidator.Check(string json)</c> binds and validates the
/// text of a file and returns a <c>SelectionConfigLoad(SelectionConfig? Config, IReadOnlyList&lt;ConfigError&gt; Errors)</c>,
/// with the configuration only when there is no error; <c>SelectionConfig</c> has <c>FormatVersion</c> and
/// one group property per JSON group (<c>Acceleration</c>, <c>Braking</c>, <c>Turning</c>, <c>Landing</c>,
/// <c>Collision</c>, <c>Divergence</c>, <c>Decision</c>), each with the PascalCase of its members, every
/// number a <see cref="decimal"/> (the two integer rules included, so a non-integer value reaches its rule's
/// message); <c>SelectionConfigFingerprint.Compute(SelectionConfig)</c> returns the 16 lowercase hex digits
/// the decision record stores. Committed files are read through <see cref="RepoPaths"/>, read-only.
/// </para>
/// <para>
/// The messages, one per rule kind of the contract's table (the contract names the rules, not their
/// wording, so these tests pin it in 015's vocabulary): <c>1</c> is <c>must be 1</c>; <c>a to b</c> and
/// <c>at least a, at most b</c> are <c>must be between a and b</c>; <c>greater than 0, at most b</c> is
/// <c>must be greater than 0 and at most b</c>; <c>an integer, a to b</c> is
/// <c>must be an integer between a and b</c>; <c>0 to &lt;field&gt;</c> is
/// <c>must be between 0 and &lt;field&gt; (&lt;its value&gt;)</c>; and
/// <c>greater than 0, below &lt;field&gt;</c> is <c>must be greater than 0 and below &lt;field&gt; (&lt;its value&gt;)</c>.
/// Bounds and values are written in the invariant culture with no trailing zeros. A bound that names
/// another field applies only when that field passes its own rule, so one invalid field gives one line. A
/// missing member is <c>&lt;path&gt;: is required</c> (015's wording) and an unknown one
/// <c>&lt;path&gt;: is not a known field</c>.
/// </para>
/// <para>
/// One step past a bound is 0.001 for a decimal rule and 1 for an integer rule.
/// </para>
/// </remarks>
public sealed class SelectionConfigValidatorTests
{
    /// <summary>One step past a decimal rule's bound.</summary>
    private const decimal DecimalStep = 0.001m;

    /// <summary>The committed selection configuration, repository-relative.</summary>
    private static readonly string[] CommittedFile = ["simcore", "vehicles", "selection.json"];

    /// <summary>
    /// The contract's groups in its file's order, each with its members in order; <c>formatVersion</c>,
    /// the one top-level leaf, comes first.
    /// </summary>
    private static readonly (string Name, string[] Members)[] Groups =
    [
        ("acceleration", ["durationSeconds", "minFractionOfTopSpeed", "maxOvershootFraction", "maxTiltDeg", "wheelContactAfterSeconds"]),
        ("braking", ["restSpeed", "maxDistanceFraction"]),
        ("turning", ["targetSpeed", "speedBand", "maxSeconds", "maxRadiusError"]),
        ("landing", ["settleSeconds", "lipAirborneWithinSteps"]),
        ("collision", ["withinSteps", "maxClosingSpeedFraction"]),
        ("divergence", ["windowSeconds", "maxPositionErrorMetres", "maxOrientationErrorDeg"]),
        ("decision", ["tieBand"]),
    ];

    /// <summary>The contract's placeholder values (contracts/selection-config.md#file), as the file spells them.</summary>
    private static readonly Dictionary<string, string> Placeholders = new(StringComparer.Ordinal)
    {
        ["formatVersion"] = "1",
        ["acceleration.durationSeconds"] = "10",
        ["acceleration.minFractionOfTopSpeed"] = "0.95",
        ["acceleration.maxOvershootFraction"] = "0.02",
        ["acceleration.maxTiltDeg"] = "10",
        ["acceleration.wheelContactAfterSeconds"] = "1",
        ["braking.restSpeed"] = "0.1",
        ["braking.maxDistanceFraction"] = "1.2",
        ["turning.targetSpeed"] = "5",
        ["turning.speedBand"] = "0.5",
        ["turning.maxSeconds"] = "15",
        ["turning.maxRadiusError"] = "0.35",
        ["landing.settleSeconds"] = "2",
        ["landing.lipAirborneWithinSteps"] = "4",
        ["collision.withinSteps"] = "3",
        ["collision.maxClosingSpeedFraction"] = "0.1",
        ["divergence.windowSeconds"] = "0.5",
        ["divergence.maxPositionErrorMetres"] = "0.05",
        ["divergence.maxOrientationErrorDeg"] = "1",
        ["decision.tieBand"] = "0.1",
    };

    /// <summary>
    /// The contract's rule table, verbatim and in its order (contracts/selection-config.md#rules): each
    /// path, its rule text, the kind the text is, its two bounds as the placeholders make them, and the
    /// message these tests pin for it.
    /// </summary>
    private static readonly SelectionRule[] Rules =
    [
        new("formatVersion", "1", RuleKind.ExactlyOne, "1", "1", "must be 1"),
        new("acceleration.durationSeconds", "1 to 120", RuleKind.Between, "1", "120", "must be between 1 and 120"),
        new("acceleration.minFractionOfTopSpeed", "greater than 0, at most 1", RuleKind.AboveZeroAtMost, "0", "1", "must be greater than 0 and at most 1"),
        new("acceleration.maxOvershootFraction", "0 to 1", RuleKind.Between, "0", "1", "must be between 0 and 1"),
        new("acceleration.maxTiltDeg", "greater than 0, at most 90", RuleKind.AboveZeroAtMost, "0", "90", "must be greater than 0 and at most 90"),
        new("acceleration.wheelContactAfterSeconds", "0 to `acceleration.durationSeconds`", RuleKind.Between, "0", "10", "must be between 0 and acceleration.durationSeconds (10)"),
        new("braking.restSpeed", "greater than 0, at most 5", RuleKind.AboveZeroAtMost, "0", "5", "must be greater than 0 and at most 5"),
        new("braking.maxDistanceFraction", "at least 1, at most 10", RuleKind.Between, "1", "10", "must be between 1 and 10"),
        new("turning.targetSpeed", "greater than 0, at most 50", RuleKind.AboveZeroAtMost, "0", "50", "must be greater than 0 and at most 50"),
        new("turning.speedBand", "greater than 0, below `turning.targetSpeed`", RuleKind.AboveZeroBelow, "0", "5", "must be greater than 0 and below turning.targetSpeed (5)"),
        new("turning.maxSeconds", "1 to 120", RuleKind.Between, "1", "120", "must be between 1 and 120"),
        new("turning.maxRadiusError", "greater than 0, at most 1", RuleKind.AboveZeroAtMost, "0", "1", "must be greater than 0 and at most 1"),
        new("landing.settleSeconds", "greater than 0, at most 30", RuleKind.AboveZeroAtMost, "0", "30", "must be greater than 0 and at most 30"),
        new("landing.lipAirborneWithinSteps", "an integer, 0 to 60", RuleKind.IntegerBetween, "0", "60", "must be an integer between 0 and 60"),
        new("collision.withinSteps", "an integer, 1 to 60", RuleKind.IntegerBetween, "1", "60", "must be an integer between 1 and 60"),
        new("collision.maxClosingSpeedFraction", "0 to 1", RuleKind.Between, "0", "1", "must be between 0 and 1"),
        new("divergence.windowSeconds", "greater than 0, at most 10", RuleKind.AboveZeroAtMost, "0", "10", "must be greater than 0 and at most 10"),
        new("divergence.maxPositionErrorMetres", "greater than 0, at most 10", RuleKind.AboveZeroAtMost, "0", "10", "must be greater than 0 and at most 10"),
        new("divergence.maxOrientationErrorDeg", "greater than 0, at most 180", RuleKind.AboveZeroAtMost, "0", "180", "must be greater than 0 and at most 180"),
        new("decision.tieBand", "0 to 1", RuleKind.Between, "0", "1", "must be between 0 and 1"),
    ];

    /// <summary>The name of the row that refuses every rule but two at once, in a file whose members are in reverse order.</summary>
    private const string EveryRuleButTwoReversed = "every rule but acceleration.durationSeconds and turning.targetSpeed refused, members in reverse order";

    /// <summary>Every row of <see cref="EachRuleAcceptsItsBoundsAndRefusesOnePastThem"/>, by name.</summary>
    private static readonly Dictionary<string, RuleCase> RuleCaseTable = BuildRuleCases();

    /// <summary>The rows of <see cref="EachRuleAcceptsItsBoundsAndRefusesOnePastThem"/>, in table order.</summary>
    public static TheoryData<string> RuleCases => [.. RuleCaseTable.Keys];

    /// <summary>Every leaf path in table order, then every group: the rows of <see cref="MissingMemberIsRefused"/>.</summary>
    public static TheoryData<string> MissingMembers => [.. Rules.Select(rule => rule.Path), .. Groups.Select(group => group.Name)];

    /// <summary>The rows of <see cref="UnknownMemberIsNotAKnownField"/>: an unknown member at the top level and inside a group.</summary>
    public static TheoryData<string> UnknownMembers => ["extra", "acceleration.extra", "decision.tieBandPercent"];

    /// <summary>The rows of <see cref="TieBandIsReadAsAnExactDecimal"/>: the committed file, and a value a binary64 read would round.</summary>
    public static TheoryData<string, string> TieBandValues => new()
    {
        { "committed", "0.1" },
        { "seventeen-significant-digits", "0.30000000000000001" },
    };

    /// <summary>The rows of <see cref="FingerprintIsStableUnderWhitespaceAndMemberOrder"/>, by name, with whether the fingerprint must be the committed file's.</summary>
    public static TheoryData<string, bool> FingerprintVariants
    {
        get
        {
            var data = new TheoryData<string, bool>
            {
                { "the committed file again", true },
                { "minified", true },
                { "tabs and CRLF line endings", true },
                { "members in reverse order", true },
                { "trailing zeros on every decimal", true },
                { "decision.tieBand=0.1000000000000000000000000001", false },
            };
            foreach (var (path, value) in ChangedValues)
            {
                data.Add($"{path}={value}", false);
            }

            return data;
        }
    }

    /// <summary>
    /// For each leaf but <c>formatVersion</c> (which has one valid value), another valid value: each row of
    /// <see cref="FingerprintVariants"/> with this change must give a different fingerprint.
    /// </summary>
    private static readonly (string Path, string Value)[] ChangedValues =
    [
        ("acceleration.durationSeconds", "11"),
        ("acceleration.minFractionOfTopSpeed", "0.96"),
        ("acceleration.maxOvershootFraction", "0.03"),
        ("acceleration.maxTiltDeg", "11"),
        ("acceleration.wheelContactAfterSeconds", "2"),
        ("braking.restSpeed", "0.2"),
        ("braking.maxDistanceFraction", "1.3"),
        ("turning.targetSpeed", "6"),
        ("turning.speedBand", "0.6"),
        ("turning.maxSeconds", "16"),
        ("turning.maxRadiusError", "0.3"),
        ("landing.settleSeconds", "3"),
        ("landing.lipAirborneWithinSteps", "5"),
        ("collision.withinSteps", "4"),
        ("collision.maxClosingSpeedFraction", "0.2"),
        ("divergence.windowSeconds", "0.6"),
        ("divergence.maxPositionErrorMetres", "0.06"),
        ("divergence.maxOrientationErrorDeg", "2"),
        ("decision.tieBand", "0.2"),
    ];

    private enum RuleKind
    {
        /// <summary><c>1</c>: exactly 1.</summary>
        ExactlyOne,

        /// <summary><c>a to b</c> or <c>at least a, at most b</c>: both inclusive (a bound may be another field's value).</summary>
        Between,

        /// <summary><c>greater than 0, at most b</c>: 0 exclusive, b inclusive.</summary>
        AboveZeroAtMost,

        /// <summary><c>greater than 0, below &lt;field&gt;</c>: both exclusive.</summary>
        AboveZeroBelow,

        /// <summary><c>an integer, a to b</c>: an integral value, both inclusive.</summary>
        IntegerBetween,
    }

    private enum Layout
    {
        /// <summary>Two-space indents, LF line endings and a final LF.</summary>
        Indented,

        /// <summary>No whitespace at all.</summary>
        Minified,

        /// <summary>Tab indents, CRLF line endings and a final CRLF.</summary>
        TabsAndCrlf,
    }

    /// <summary>
    /// FR-036 and contracts/selection-config.md#rules, over the rule table verbatim. Given the contract's
    /// placeholders with one field set to its bound (accepted) or one step past it (refused), When the text
    /// is checked, Then an accepted row gives no error and a configuration, and a refused row exactly one
    /// <c>&lt;path&gt;: &lt;message&gt;</c> line and no configuration. An exclusive bound (<c>greater than
    /// 0</c>, <c>below</c>) is refused at the bound itself and accepted one step inside it, an integer rule
    /// also refuses a non-integer between its bounds, and a bound that names another field takes that
    /// field's placeholder (<c>acceleration.durationSeconds</c> 10, <c>turning.targetSpeed</c> 5). Two rows
    /// move a field a bound names: <c>turning.targetSpeed</c> 0.001 is accepted with
    /// <c>turning.speedBand</c> 0.0005 below it, and <c>acceleration.durationSeconds</c> 0.999 and
    /// <c>turning.targetSpeed</c> 0 give their own line only, because a bound that names an invalid field is
    /// not applied. The last row refuses every rule but those two at once in a file whose members are in
    /// reverse order at every level, Then the 18 lines come in the table's order, not the file's.
    /// </summary>
    [Theory]
    [MemberData(nameof(RuleCases))]
    public void EachRuleAcceptsItsBoundsAndRefusesOnePastThem(string caseName)
    {
        var row = RuleCaseTable[caseName];
        var values = new Dictionary<string, string>(Placeholders, StringComparer.Ordinal);
        foreach (var (path, value) in row.Overrides)
        {
            values[path] = value;
        }

        var load = SelectionConfigValidator.Check(Render(values, reversed: row.Reversed));

        Assert.Equal(row.Expected, Lines(load.Errors));
        if (row.Expected.Length == 0)
        {
            Assert.NotNull(load.Config);
        }
        else
        {
            Assert.Null(load.Config);
        }
    }

    /// <summary>
    /// contracts/selection-config.md#rules, "Every member is required". Given the contract's placeholders
    /// with one leaf, or one whole group, left out, When the text is checked, Then there is no
    /// configuration and exactly one line, <c>&lt;path&gt;: is required</c>, naming the leaf or the group,
    /// never the group's leaves one by one, and no rule that names a missing field is applied.
    /// </summary>
    [Theory]
    [MemberData(nameof(MissingMembers))]
    public void MissingMemberIsRefused(string path)
    {
        var load = SelectionConfigValidator.Check(Render(Placeholders, omit: path));

        string[] expected = [$"{path}: is required"];
        Assert.Equal(expected, Lines(load.Errors));
        Assert.Null(load.Config);
    }

    /// <summary>
    /// contracts/selection-config.md#rules, "unknown members are refused (<c>is not a known field</c>)".
    /// Given the contract's placeholders with one member added, at the top level or inside a group, When
    /// the text is checked, Then there is no configuration and exactly one line,
    /// <c>&lt;path&gt;: is not a known field</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(UnknownMembers))]
    public void UnknownMemberIsNotAKnownField(string path)
    {
        var load = SelectionConfigValidator.Check(Render(Placeholders, extra: path));

        string[] expected = [$"{path}: is not a known field"];
        Assert.Equal(expected, Lines(load.Errors));
        Assert.Null(load.Config);
    }

    /// <summary>
    /// FR-036 and contracts/selection-config.md#file. Given the committed
    /// <c>simcore/vehicles/selection.json</c>, When it is read as plain JSON, Then it holds exactly the
    /// contract's 20 leaves, each equal to its placeholder; and When it is checked, Then there is no error,
    /// and the configuration holds every placeholder value. The validator is FluentValidation's
    /// (<see cref="AbstractValidator{T}"/> of <c>SelectionConfig</c>), as the contract states.
    /// </summary>
    [Fact]
    public void CommittedFilePasses()
    {
        var text = RepoPaths.ReadAllText(CommittedFile);

        var leaves = ReadLeaves(text);
        Assert.Equal(Rules.Select(rule => rule.Path).Order(StringComparer.Ordinal), leaves.Keys.Order(StringComparer.Ordinal));
        foreach (var rule in Rules)
        {
            Assert.True(
                leaves[rule.Path] == Parse(Placeholders[rule.Path]),
                $"simcore/vehicles/selection.json {rule.Path} is {leaves[rule.Path]}, not the contract's placeholder {Placeholders[rule.Path]}");
        }

        var load = SelectionConfigValidator.Check(text);

        Assert.Empty(Lines(load.Errors));
        var config = Assert.IsType<SelectionConfig>(load.Config);
        Assert.Equal(1m, config.FormatVersion);
        var acceleration = config.Acceleration!;
        Assert.Equal(10m, acceleration.DurationSeconds);
        Assert.Equal(0.95m, acceleration.MinFractionOfTopSpeed);
        Assert.Equal(0.02m, acceleration.MaxOvershootFraction);
        Assert.Equal(10m, acceleration.MaxTiltDeg);
        Assert.Equal(1m, acceleration.WheelContactAfterSeconds);
        var braking = config.Braking!;
        Assert.Equal(0.1m, braking.RestSpeed);
        Assert.Equal(1.2m, braking.MaxDistanceFraction);
        var turning = config.Turning!;
        Assert.Equal(5m, turning.TargetSpeed);
        Assert.Equal(0.5m, turning.SpeedBand);
        Assert.Equal(15m, turning.MaxSeconds);
        Assert.Equal(0.35m, turning.MaxRadiusError);
        var landing = config.Landing!;
        Assert.Equal(2m, landing.SettleSeconds);
        Assert.Equal(4m, landing.LipAirborneWithinSteps);
        var collision = config.Collision!;
        Assert.Equal(3m, collision.WithinSteps);
        Assert.Equal(0.1m, collision.MaxClosingSpeedFraction);
        var divergence = config.Divergence!;
        Assert.Equal(0.5m, divergence.WindowSeconds);
        Assert.Equal(0.05m, divergence.MaxPositionErrorMetres);
        Assert.Equal(1m, divergence.MaxOrientationErrorDeg);
        Assert.Equal(0.1m, config.Decision!.TieBand);

        Assert.True(
            typeof(AbstractValidator<SelectionConfig>).IsAssignableFrom(typeof(SelectionConfigValidator)),
            "SelectionConfigValidator is not a FluentValidation AbstractValidator<SelectionConfig>");
    }

    /// <summary>
    /// contracts/selection-config.md#rules, "Numbers are read as System.Decimal
    /// (<c>Utf8JsonReader.GetDecimal</c>), so <c>tieBand</c> 0.1 is exactly one tenth" (research R25).
    /// Given the committed file (<c>tieBand</c> 0.1), and the placeholders with <c>tieBand</c>
    /// 0.30000000000000001, which a binary64 read rounds to 0.3, When each is checked, Then
    /// <c>Decision.TieBand</c> is a <see cref="decimal"/> equal to the literal, with the literal's own
    /// mantissa and scale (<see cref="decimal.GetBits(decimal)"/>): 0.1m for the committed file, and not the
    /// value a <see cref="double"/> read would give for the second.
    /// </summary>
    [Theory]
    [MemberData(nameof(TieBandValues))]
    public void TieBandIsReadAsAnExactDecimal(string source, string literal)
    {
        var text = source == "committed"
            ? RepoPaths.ReadAllText(CommittedFile)
            : Render(With(Placeholders, "decision.tieBand", literal));
        var expected = Parse(literal);

        var load = SelectionConfigValidator.Check(text);

        Assert.Empty(Lines(load.Errors));
        var config = Assert.IsType<SelectionConfig>(load.Config);
        decimal tieBand = config.Decision!.TieBand;
        Assert.Equal(expected, tieBand);
        Assert.Equal(decimal.GetBits(expected), decimal.GetBits(tieBand));
        if (source == "committed")
        {
            Assert.Equal(0.1m, tieBand);
        }
        else
        {
            var throughDouble = (decimal)double.Parse(literal, NumberStyles.Float, CultureInfo.InvariantCulture);
            Assert.True(throughDouble != expected, $"the row's literal {literal} reads the same through a double ({throughDouble}), so it shows nothing");
        }
    }

    /// <summary>
    /// contracts/selection-config.md#fingerprint: XxHash64 of the file's canonical JSON (members in the
    /// contract's order, decimals with no trailing zeros, no whitespace), as 16 lowercase hex digits. Given
    /// the committed file and a variant of it, When both are checked and fingerprinted, Then each
    /// fingerprint is 16 lowercase hex digits; the variants that change only whitespace (minified; tabs and
    /// CRLF), member order (reversed at every level) or a decimal's trailing zeros give the committed file's
    /// fingerprint; and changing any one value, by as little as 10⁻²⁸ in <c>tieBand</c>, gives another.
    /// </summary>
    [Theory]
    [MemberData(nameof(FingerprintVariants))]
    public void FingerprintIsStableUnderWhitespaceAndMemberOrder(string variant, bool sameAsCommitted)
    {
        var committed = Fingerprint(RepoPaths.ReadAllText(CommittedFile), "the committed file");

        var fingerprint = Fingerprint(VariantText(variant), variant);

        Assert.Matches("^[0-9a-f]{16}$", committed);
        Assert.Matches("^[0-9a-f]{16}$", fingerprint);
        if (sameAsCommitted)
        {
            Assert.Equal(committed, fingerprint);
        }
        else
        {
            Assert.NotEqual(committed, fingerprint);
        }
    }

    // ---------------------------------------------------------------- rows

    private static Dictionary<string, RuleCase> BuildRuleCases()
    {
        var cases = new Dictionary<string, RuleCase>(StringComparer.Ordinal);
        foreach (var rule in Rules)
        {
            foreach (var row in CasesOf(rule))
            {
                cases.Add(row.Name, row);
            }
        }

        var reversed = Rules
            .Where(rule => rule.Path is not "acceleration.durationSeconds" and not "turning.targetSpeed")
            .Select(rule => (rule.Path, Value: OnePast(rule)))
            .ToArray();
        cases.Add(
            EveryRuleButTwoReversed,
            new RuleCase(
                EveryRuleButTwoReversed,
                reversed,
                [.. reversed.Select(change => $"{change.Path}: {Rules.Single(rule => rule.Path == change.Path).Message}")],
                Reversed: true));
        return cases;
    }

    /// <summary>The accepted and refused rows of one rule.</summary>
    private static IEnumerable<RuleCase> CasesOf(SelectionRule rule)
    {
        var low = Parse(rule.Low);
        var high = Parse(rule.High);
        switch (rule.Kind)
        {
            case RuleKind.ExactlyOne:
                yield return Accept(rule, "1");
                yield return Refuse(rule, "0");
                yield return Refuse(rule, "2");
                break;
            case RuleKind.Between:
                yield return Accept(rule, Format(low));
                yield return Accept(rule, Format(high));
                yield return Refuse(rule, Format(low - DecimalStep));
                yield return Refuse(rule, Format(high + DecimalStep));
                break;
            case RuleKind.AboveZeroAtMost:
                yield return Refuse(rule, "0");
                yield return rule.Path == "turning.targetSpeed"
                    ? Accept(rule, Format(DecimalStep), ("turning.speedBand", "0.0005"))
                    : Accept(rule, Format(DecimalStep));
                yield return Accept(rule, Format(high));
                yield return Refuse(rule, Format(high + DecimalStep));
                break;
            case RuleKind.AboveZeroBelow:
                yield return Refuse(rule, "0");
                yield return Accept(rule, Format(DecimalStep));
                yield return Accept(rule, Format(high - DecimalStep));
                yield return Refuse(rule, Format(high));
                break;
            case RuleKind.IntegerBetween:
                yield return Accept(rule, Format(low));
                yield return Accept(rule, Format(high));
                yield return Refuse(rule, Format(low - 1m));
                yield return Refuse(rule, Format(high + 1m));
                yield return Refuse(rule, Format(low + 0.5m));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(rule), rule.Kind, "Unknown rule kind.");
        }
    }

    /// <summary>
    /// A refused value of the rule for the reversed-order row: 2 for the exactly-1 rule, the excluded 0 of a
    /// <c>greater than 0</c> rule, the excluded bound of a <c>below</c> rule, and one step past the high bound
    /// of the others.
    /// </summary>
    private static string OnePast(SelectionRule rule) => rule.Kind switch
    {
        RuleKind.ExactlyOne => "2",
        RuleKind.AboveZeroAtMost => "0",
        RuleKind.AboveZeroBelow => rule.High,
        RuleKind.IntegerBetween => Format(Parse(rule.High) + 1m),
        _ => Format(Parse(rule.High) + DecimalStep),
    };

    private static RuleCase Accept(SelectionRule rule, string value, params (string Path, string Value)[] companions) =>
        new(Name(rule.Path, value, companions), [(rule.Path, value), .. companions], [], Reversed: false);

    private static RuleCase Refuse(SelectionRule rule, string value) =>
        new(Name(rule.Path, value, []), [(rule.Path, value)], [$"{rule.Path}: {rule.Message}"], Reversed: false);

    private static string Name(string path, string value, (string Path, string Value)[] companions) =>
        companions.Length == 0
            ? $"{path}={value}"
            : $"{path}={value}; {string.Join("; ", companions.Select(c => $"{c.Path}={c.Value}"))}";

    // ---------------------------------------------------------------- variants and rendering

    /// <summary>The text of a <see cref="FingerprintVariants"/> row.</summary>
    private static string VariantText(string variant)
    {
        switch (variant)
        {
            case "the committed file again":
                return RepoPaths.ReadAllText(CommittedFile);
            case "minified":
                return Render(Placeholders, Layout.Minified);
            case "tabs and CRLF line endings":
                return Render(Placeholders, Layout.TabsAndCrlf);
            case "members in reverse order":
                return Render(Placeholders, reversed: true);
            case "trailing zeros on every decimal":
                return Render(Placeholders.ToDictionary(
                    pair => pair.Key,
                    pair => IsIntegerRule(pair.Key) ? pair.Value : WithTrailingZeros(pair.Value),
                    StringComparer.Ordinal));
            default:
                var separator = variant.IndexOf('=', StringComparison.Ordinal);
                Assert.True(separator > 0, $"unknown variant {variant}");
                return Render(With(Placeholders, variant[..separator], variant[(separator + 1)..]));
        }
    }

    /// <summary>
    /// The selection configuration JSON for <paramref name="values"/> (leaf path → the number as written),
    /// with the contract's members in order, or reversed at every level; <paramref name="omit"/> leaves out
    /// one leaf or one group, and <paramref name="extra"/> adds the member <c>1</c> at that path.
    /// </summary>
    private static string Render(
        IReadOnlyDictionary<string, string> values,
        Layout layout = Layout.Indented,
        bool reversed = false,
        string? omit = null,
        string? extra = null)
    {
        var newline = layout switch { Layout.Minified => string.Empty, Layout.TabsAndCrlf => "\r\n", _ => "\n" };
        var indent = layout switch { Layout.Minified => string.Empty, Layout.TabsAndCrlf => "\t", _ => "  " };
        var colon = layout == Layout.Minified ? ":" : ": ";

        var top = new List<string>();
        if (omit != "formatVersion")
        {
            top.Add($"{indent}\"formatVersion\"{colon}{values["formatVersion"]}");
        }

        foreach (var (group, members) in Groups)
        {
            if (omit == group)
            {
                continue;
            }

            var inner = new List<string>();
            foreach (var member in members)
            {
                var path = $"{group}.{member}";
                if (omit != path)
                {
                    inner.Add($"{indent}{indent}\"{member}\"{colon}{values[path]}");
                }
            }

            if (extra is not null && extra.StartsWith(group + ".", StringComparison.Ordinal))
            {
                inner.Add($"{indent}{indent}\"{extra[(group.Length + 1)..]}\"{colon}1");
            }

            if (reversed)
            {
                inner.Reverse();
            }

            top.Add($"{indent}\"{group}\"{colon}{{{newline}{string.Join("," + newline, inner)}{newline}{indent}}}");
        }

        if (extra is not null && !extra.Contains('.', StringComparison.Ordinal))
        {
            top.Add($"{indent}\"{extra}\"{colon}1");
        }

        if (reversed)
        {
            top.Reverse();
        }

        var text = new StringBuilder();
        text.Append('{').Append(newline);
        text.Append(string.Join("," + newline, top));
        text.Append(newline).Append('}').Append(newline);
        return text.ToString();
    }

    /// <summary>A copy of <paramref name="values"/> with <paramref name="path"/> set to <paramref name="value"/>.</summary>
    private static Dictionary<string, string> With(IReadOnlyDictionary<string, string> values, string path, string value)
    {
        Assert.True(values.ContainsKey(path), $"{path} is not a leaf of the selection configuration");
        return new Dictionary<string, string>(values, StringComparer.Ordinal) { [path] = value };
    }

    /// <summary>Every leaf of a selection configuration JSON text, by path, read with <see cref="JsonElement.GetDecimal"/>.</summary>
    private static Dictionary<string, decimal> ReadLeaves(string json)
    {
        using var document = JsonDocument.Parse(json);
        var leaves = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var member in document.RootElement.EnumerateObject())
        {
            if (member.Value.ValueKind == JsonValueKind.Object)
            {
                foreach (var inner in member.Value.EnumerateObject())
                {
                    leaves.Add($"{member.Name}.{inner.Name}", inner.Value.GetDecimal());
                }
            }
            else
            {
                leaves.Add(member.Name, member.Value.GetDecimal());
            }
        }

        return leaves;
    }

    /// <summary>The fingerprint of a text that must check with no error.</summary>
    private static string Fingerprint(string text, string label)
    {
        var load = SelectionConfigValidator.Check(text);
        Assert.True(load.Errors.Count == 0, $"{label} is refused: {string.Join("; ", Lines(load.Errors))}");
        return SelectionConfigFingerprint.Compute(Assert.IsType<SelectionConfig>(load.Config));
    }

    private static string[] Lines(IEnumerable<ConfigError> errors) =>
        [.. errors.Select(error => $"{error.Path}: {error.Message}")];

    private static bool IsIntegerRule(string path) =>
        path == "formatVersion" || Rules.Single(rule => rule.Path == path).Kind == RuleKind.IntegerBetween;

    /// <summary>The literal with a trailing zero after its last digit: <c>10</c> becomes <c>10.0</c>, <c>0.95</c> <c>0.950</c>.</summary>
    private static string WithTrailingZeros(string literal) =>
        literal.Contains('.', StringComparison.Ordinal) ? literal + "0" : literal + ".0";

    private static decimal Parse(string literal) => decimal.Parse(literal, NumberStyles.Float, CultureInfo.InvariantCulture);

    private static string Format(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>A row of the contract's rule table.</summary>
    private sealed record SelectionRule(string Path, string RuleText, RuleKind Kind, string Low, string High, string Message);

    /// <summary>A row of <see cref="EachRuleAcceptsItsBoundsAndRefusesOnePastThem"/>: the leaves it changes, the lines it expects, and whether the members are reversed.</summary>
    private sealed record RuleCase(string Name, (string Path, string Value)[] Overrides, string[] Expected, bool Reversed);

    /// <summary>
    /// Rows <c>(text, the one error's path, its message, exactly or as its start when it ends with <c>…</c>)</c> of
    /// <see cref="TextThatDoesNotBindIsOneErrorAtItsPath"/>.
    /// </summary>
    public static TheoryData<string, string, string> UnboundTexts => new()
    {
        { "[1]", "config", "must be a JSON object" },
        { "{\"formatVersion\": 1, \"formatVersion\": 1}", "formatVersion", "appears more than once" },
        { "{\"acceleration\": 5}", "acceleration", "must be a JSON object" },
        { "{\"braking\": {\"restSpeed\": 0.1, \"restSpeed\": 0.2}}", "braking.restSpeed", "appears more than once" },
        { "{\"braking\": {\"restSpeed\": \"slow\"}}", "braking.restSpeed", "must be a number" },
        { "{\"braking\": {\"restSpeed\": 1e40}}", "braking.restSpeed", "must be a number within the decimal range" },
        { "{\"braking\": ", "config", "…" },
    };

    /// <summary>
    /// contracts/selection-report.md#selection-configuration (the file is one JSON object of groups, each member once, each
    /// leaf a decimal number; tasks.md T134): Given the row's text, When it is checked, Then it does not bind, and among its
    /// errors is the row's path with the row's message.
    /// </summary>
    [Theory]
    [MemberData(nameof(UnboundTexts))]
    public void TextThatDoesNotBindIsOneErrorAtItsPath(string text, string path, string message)
    {
        var load = SelectionConfigValidator.Check(text);

        Assert.Null(load.Config);
        if (message == "…")
        {
            Assert.Equal(path, Assert.Single(load.Errors).Path);
        }
        else
        {
            Assert.Contains(load.Errors, error => error.Path == path && error.Message == message);
        }
    }

    /// <summary>
    /// <c>SelectionConfigValidator.Load</c> (a file that cannot be read is one <c>config</c> error): Given a path that does
    /// not exist, and a file of 1 MiB and one byte, When each is loaded, Then the one error is <c>config: file '&lt;path&gt;'
    /// does not exist</c> and <c>config: the file holds more than 1048576 bytes; the limit is 1048576</c>.
    /// </summary>
    [Fact]
    public void AFileThatCannotBeReadIsOneConfigError()
    {
        using var directory = TempDirectories.Create("selection-config-load");
        var missing = directory.Combine("missing.json");
        var large = directory.Combine("large.json");
        File.WriteAllBytes(large, new byte[SelectionConfigValidator.MaxFileLength + 1]);

        var notThere = SelectionConfigValidator.Load(missing);
        var tooLarge = SelectionConfigValidator.Load(large);

        Assert.Null(notThere.Config);
        Assert.Equal(new ConfigError("config", $"file '{missing}' does not exist"), Assert.Single(notThere.Errors));
        Assert.Null(tooLarge.Config);
        Assert.Equal(new ConfigError("config", "the file holds more than 1048576 bytes; the limit is 1048576"), Assert.Single(tooLarge.Errors));
    }
}
