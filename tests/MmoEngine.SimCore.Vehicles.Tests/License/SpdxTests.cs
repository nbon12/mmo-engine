using MmoEngine.SimCore.Vehicles.Selection.License;

namespace MmoEngine.SimCore.Vehicles.Tests.License;

/// <summary>
/// The license classifier's expression rules (FR-031; specs/016-vehicle-physics-selection/contracts/license-scan.md#classifier;
/// research R18; tasks.md T084, T093): "Parse the expression: SPDX syntax with precedence WITH &gt; AND &gt; OR,
/// parentheses, and Cargo's legacy <c>A/B</c> read as <c>A OR B</c>. Evaluate: <c>MIT</c> and <c>Apache-2.0</c> pass;
/// <c>Apache-2.0 WITH LLVM-exception</c> passes as Apache-2.0; any other <c>WITH</c>, any other identifier, <c>+</c>, and
/// <c>LicenseRef-*</c> fail; <c>OR</c> passes when one side passes; <c>AND</c> passes when both pass. A null or empty
/// expression is <c>NoLicense</c>; one that does not parse is <c>UnparseableExpression</c>; one that evaluates to fail
/// is <c>LicenseNotAllowed</c>." The FR-031 rule itself: "An SPDX <c>OR</c> expression passes when one of its options
/// passes, and an <c>AND</c> expression passes only when every part passes."
/// </summary>
/// <remarks>
/// The API these tests call beyond the contract, settled here (tasks.md T084, T093), in
/// <c>MmoEngine.SimCore.Vehicles.Selection.License</c>: the enum <c>LicenseFailure</c> with exactly the license failure
/// codes of data-model.md (Reason and outcome codes), <c>LicenseNotAllowed</c>, <c>NoLicense</c> and
/// <c>UnparseableExpression</c>; and the class <c>SpdxExpression</c> with <c>TryParse(string text, out SpdxExpression?
/// expression)</c> (true with the parsed expression when <paramref name="text"/> is SPDX syntax under the contract's
/// rules), its <c>Passes</c> (the evaluation), and <c>Check(string? declared)</c>, the classifier's verdict on one
/// declared expression: null when it passes, else its <c>LicenseFailure</c>. Each test is pure and in process.
/// </remarks>
public sealed class SpdxTests
{
    /// <summary>The contract table's verdict for an expression that passes.</summary>
    private const string Pass = "pass";

    private const string LicenseNotAllowed = nameof(LicenseFailure.LicenseNotAllowed);
    private const string NoLicense = nameof(LicenseFailure.NoLicense);
    private const string UnparseableExpression = nameof(LicenseFailure.UnparseableExpression);

    /// <summary>contracts/license-scan.md#classifier's table, row for row, verbatim: the expression and its verdict.</summary>
    public static TheoryData<string?, string> ContractTable => new()
    {
        { "MIT AND Apache-2.0 WITH LLVM-exception AND (MIT OR Apache-2.0)", Pass },
        { "MIT/Apache-2.0", Pass },
        { "Zlib OR Apache-2.0 OR MIT", Pass },
        { "Unlicense OR MIT", Pass },
        { "MIT OR NCSA", Pass },
        { "MIT OR Apache-2.0 AND BSD-3-Clause", Pass },
        { "(MIT OR Apache-2.0) AND Unicode-3.0", LicenseNotAllowed },
        { "Zlib", LicenseNotAllowed },
        { "CC0-1.0", LicenseNotAllowed },
        { "SunPro", LicenseNotAllowed },
        { "GPL-3.0-only", LicenseNotAllowed },
        { "GPL-3.0-or-later WITH GCC-exception-3.1", LicenseNotAllowed },
        { "MIT AND (", UnparseableExpression },
        { string.Empty, NoLicense },
        { null, NoLicense },
    };

    /// <summary>
    /// Expressions whose verdict depends on the grouping, each with its verdict under WITH &gt; AND &gt; OR and the
    /// grouping that gives it; read under any other precedence, or with the parentheses ignored, each gives another
    /// verdict (named in the row's grouping).
    /// </summary>
    public static TheoryData<string, string, string> PrecedenceRows => new()
    {
        // OR binds loosest: (MIT OR Apache-2.0) AND Zlib would fail.
        { "MIT OR Apache-2.0 AND Zlib", Pass, "MIT OR (Apache-2.0 AND Zlib), not (MIT OR Apache-2.0) AND Zlib" },

        // AND binds tighter than OR wherever it stands: Zlib AND (MIT OR Apache-2.0) would fail.
        { "Zlib AND MIT OR Apache-2.0", Pass, "(Zlib AND MIT) OR Apache-2.0, not Zlib AND (MIT OR Apache-2.0)" },

        // Parentheses override the precedence of the two rows above.
        { "(MIT OR Apache-2.0) AND Zlib", LicenseNotAllowed, "(MIT OR Apache-2.0) AND Zlib, not MIT OR (Apache-2.0 AND Zlib)" },
        { "Zlib AND (MIT OR Apache-2.0)", LicenseNotAllowed, "Zlib AND (MIT OR Apache-2.0), not (Zlib AND MIT) OR Apache-2.0" },

        // WITH binds tighter than AND: Apache-2.0 WITH (LLVM-exception AND MIT) is not a license with an exception.
        { "Apache-2.0 WITH LLVM-exception AND MIT", Pass, "(Apache-2.0 WITH LLVM-exception) AND MIT, not Apache-2.0 WITH (LLVM-exception AND MIT)" },
        { "MIT WITH LLVM-exception AND Apache-2.0", LicenseNotAllowed, "(MIT WITH LLVM-exception) AND Apache-2.0, not MIT WITH (LLVM-exception AND Apache-2.0)" },

        // WITH binds tighter than OR: (Zlib OR Apache-2.0) WITH LLVM-exception is not a license with an exception.
        { "Zlib OR Apache-2.0 WITH LLVM-exception", Pass, "Zlib OR (Apache-2.0 WITH LLVM-exception), not (Zlib OR Apache-2.0) WITH LLVM-exception" },
        { "MIT WITH LLVM-exception OR Zlib", LicenseNotAllowed, "(MIT WITH LLVM-exception) OR Zlib, not MIT WITH (LLVM-exception OR Zlib)" },

        // All three at once, and nested parentheses.
        { "Zlib OR MIT AND Apache-2.0 WITH LLVM-exception", Pass, "Zlib OR (MIT AND (Apache-2.0 WITH LLVM-exception))" },
        { "(Zlib OR MIT) AND (Apache-2.0 WITH LLVM-exception OR CC0-1.0)", Pass, "(Zlib OR MIT) AND ((Apache-2.0 WITH LLVM-exception) OR CC0-1.0)" },
        { "((MIT))", Pass, "MIT" },

        // Parentheses that do not balance, and an operator without its operand, do not parse.
        { "(MIT AND Apache-2.0", UnparseableExpression, "an unclosed parenthesis" },
        { "MIT AND Apache-2.0)", UnparseableExpression, "a closing parenthesis without its opening one" },
        { "MIT OR", UnparseableExpression, "OR without its right operand" },
        { "AND MIT", UnparseableExpression, "AND without its left operand" },
    };

    /// <summary>
    /// The contract's evaluation rule's other failing forms, which its table does not list: "<c>+</c>, and
    /// <c>LicenseRef-*</c> fail". Each row is the expression and its verdict; a failing form inside an <c>OR</c> leaves the
    /// other option to pass.
    /// </summary>
    public static TheoryData<string, string> OtherFailingForms => new()
    {
        { "GPL-2.0+", LicenseNotAllowed },
        { "MIT+", LicenseNotAllowed },
        { "LicenseRef-Proprietary", LicenseNotAllowed },
        { "MIT AND LicenseRef-Proprietary", LicenseNotAllowed },
        { "LicenseRef-Proprietary OR MIT", Pass },
    };

    /// <summary>
    /// FR-031 and contracts/license-scan.md#classifier, the table row by row: Given the row's declared expression, When
    /// the classifier checks it, Then its verdict is the table's: <c>pass</c> (no failure) for the six that pass,
    /// <c>LicenseNotAllowed</c> for the six that evaluate to fail, <c>UnparseableExpression</c> for <c>MIT AND (</c> and
    /// <c>NoLicense</c> for the empty and the null expression. An expression that passes or is not allowed parses, and
    /// its evaluation passes exactly when its verdict is <c>pass</c>; the unparseable one does not parse.
    /// </summary>
    [Theory]
    [MemberData(nameof(ContractTable))]
    public void EachExpressionGivesItsVerdict(string? expression, string verdict) => AssertVerdict(expression, verdict, "the contract's row");

    /// <summary>
    /// contracts/license-scan.md#classifier, "SPDX syntax with precedence WITH &gt; AND &gt; OR, parentheses": Given an
    /// expression whose verdict depends on how it groups, When the classifier checks it, Then its verdict is the one the
    /// grouping under WITH &gt; AND &gt; OR gives (or, with parentheses, the grouping they force), never the one another
    /// precedence would give; parentheses that do not balance, and an operator without an operand, are
    /// <c>UnparseableExpression</c>.
    /// </summary>
    [Theory]
    [MemberData(nameof(PrecedenceRows))]
    public void PrecedenceIsWithThenAndThenOr(string expression, string verdict, string grouping) => AssertVerdict(expression, verdict, grouping);

    /// <summary>
    /// contracts/license-scan.md#classifier, step 2 ("any other <c>WITH</c>, any other identifier, <c>+</c>, and
    /// <c>LicenseRef-*</c> fail; <c>OR</c> passes when one side passes; <c>AND</c> passes when both pass"): Given an
    /// expression with a <c>+</c> suffix (even on <c>MIT</c>) or a <c>LicenseRef-</c> identifier, When the classifier checks
    /// it, Then it parses and is <c>LicenseNotAllowed</c>, and inside an <c>OR</c> with <c>MIT</c> it passes.
    /// </summary>
    [Theory]
    [MemberData(nameof(OtherFailingForms))]
    public void PlusAndLicenseRefFail(string expression, string verdict) => AssertVerdict(expression, verdict, "a + suffix or a LicenseRef- identifier");

    /// <summary>
    /// <paramref name="expression"/>'s verdict through <c>SpdxExpression.Check</c> is <paramref name="verdict"/>; a
    /// verdict of <c>pass</c> or <c>LicenseNotAllowed</c> also parses with <c>TryParse</c>, whose evaluation passes
    /// exactly for <c>pass</c>, and <c>UnparseableExpression</c> does not parse.
    /// </summary>
    private static void AssertVerdict(string? expression, string verdict, string reading)
    {
        var label = expression is null ? "the null expression" : $"\"{expression}\" ({reading})";
        var failure = SpdxExpression.Check(expression);
        var actual = failure is { } code ? code.ToString() : Pass;
        Assert.True(actual == verdict, $"{label}: the verdict is {actual}, not {verdict}");

        switch (verdict)
        {
            case Pass or LicenseNotAllowed:
                Assert.NotNull(expression);
                Assert.True(SpdxExpression.TryParse(expression, out var parsed), $"{label} does not parse, though its verdict is {verdict}");
                Assert.NotNull(parsed);
                Assert.True(parsed.Passes == (verdict == Pass), $"{label}: the parsed expression's evaluation {(parsed.Passes ? "passes" : "fails")}, so its verdict is not {verdict}");
                break;
            case UnparseableExpression:
                Assert.NotNull(expression);
                Assert.False(SpdxExpression.TryParse(expression, out _), $"{label} parses, though it is not SPDX syntax");
                break;
            default:
                Assert.Equal(NoLicense, verdict);
                Assert.True(string.IsNullOrEmpty(expression), $"{label}: only a null or empty expression is {NoLicense}");
                break;
        }
    }
}
