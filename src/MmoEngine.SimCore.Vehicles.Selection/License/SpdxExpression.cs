using System.Diagnostics.CodeAnalysis;

namespace MmoEngine.SimCore.Vehicles.Selection.License;

/// <summary>
/// Why a component's license fails (FR-031; specs/016-vehicle-physics-selection/data-model.md, Reason and outcome codes;
/// contracts/license-scan.md#classifier): the classifier's three failure codes.
/// </summary>
public enum LicenseFailure
{
    /// <summary>The expression parses and evaluates to fail: a license FR-031 does not allow.</summary>
    LicenseNotAllowed,

    /// <summary>No expression is declared (null, empty or only whitespace).</summary>
    NoLicense,

    /// <summary>The expression is not SPDX syntax under the contract's rules.</summary>
    UnparseableExpression,
}

/// <summary>
/// A parsed SPDX license expression and its evaluation under FR-031 (contracts/license-scan.md#classifier; research R18):
/// SPDX syntax with precedence <c>WITH</c> &gt; <c>AND</c> &gt; <c>OR</c>, parentheses, and Cargo's legacy <c>A/B</c> read
/// as <c>A OR B</c>; <c>MIT</c> and <c>Apache-2.0</c> pass; <c>Apache-2.0 WITH LLVM-exception</c> passes as Apache-2.0;
/// any other <c>WITH</c>, any other identifier, a <c>+</c> suffix and <c>LicenseRef-*</c> fail; <c>OR</c> passes when
/// one side passes and <c>AND</c> when both do. Pure: no state, no I/O.
/// </summary>
/// <remarks>
/// The grammar, SPDX 2.3's Annex D with Cargo's slash: <c>or := and (("OR" | "/") and)*</c>; <c>and := with ("AND"
/// with)*</c>; <c>with := simple ["WITH" exception-id]</c> or a parenthesised <c>or</c>, which takes no <c>WITH</c>;
/// <c>simple := id ["+"]</c>. The operators are matched case-sensitively, as SPDX says; an identifier is a run of ASCII
/// letters, digits, <c>.</c>, <c>-</c> and <c>:</c> (for <c>DocumentRef-…:LicenseRef-…</c>), with an optional <c>+</c>
/// directly after it, and identifiers are compared case-insensitively, as SPDX matches them. Anything else, an operator
/// without an operand, two operands without an operator, or parentheses that do not balance, does not parse.
/// </remarks>
public abstract class SpdxExpression
{
    private const string Mit = "MIT";
    private const string Apache = "Apache-2.0";
    private const string LlvmException = "LLVM-exception";

    private SpdxExpression()
    {
    }

    /// <summary>Whether the expression passes FR-031's rules.</summary>
    public abstract bool Passes { get; }

    /// <summary>
    /// Parses <paramref name="text"/> under the contract's rules: true with the expression, or false with null when it is
    /// not SPDX syntax (an empty text does not parse).
    /// </summary>
    public static bool TryParse(string text, [NotNullWhen(true)] out SpdxExpression? expression)
    {
        ArgumentNullException.ThrowIfNull(text);
        expression = null;
        if (!Tokenize(text, out var tokens) || tokens.Count == 0)
        {
            return false;
        }

        var parser = new Parser(tokens);
        if (!parser.TryParseOr(out var parsed) || !parser.AtEnd)
        {
            return false;
        }

        expression = parsed;
        return true;
    }

    /// <summary>
    /// The classifier's verdict on one declared expression: null when it passes; <see cref="LicenseFailure.NoLicense"/>
    /// when none is declared (null, empty or whitespace); <see cref="LicenseFailure.UnparseableExpression"/> when it does
    /// not parse; <see cref="LicenseFailure.LicenseNotAllowed"/> when it evaluates to fail.
    /// </summary>
    public static LicenseFailure? Check(string? declared)
    {
        if (string.IsNullOrWhiteSpace(declared))
        {
            return LicenseFailure.NoLicense;
        }

        if (!TryParse(declared, out var expression))
        {
            return LicenseFailure.UnparseableExpression;
        }

        return expression.Passes ? null : LicenseFailure.LicenseNotAllowed;
    }

    /// <summary>Splits <paramref name="text"/> into tokens, or false when a character belongs to no token.</summary>
    private static bool Tokenize(string text, out List<Token> tokens)
    {
        tokens = [];
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            switch (c)
            {
                case '(':
                    tokens.Add(new Token(TokenKind.Open, "("));
                    i++;
                    continue;
                case ')':
                    tokens.Add(new Token(TokenKind.Close, ")"));
                    i++;
                    continue;
                case '/':
                    tokens.Add(new Token(TokenKind.Or, "/"));
                    i++;
                    continue;
                default:
                    break;
            }

            var start = i;
            while (i < text.Length && IsIdChar(text[i]))
            {
                i++;
            }

            var plus = i < text.Length && text[i] == '+';
            if (i == start)
            {
                // A '+' with no identifier before it, or a character no token holds.
                return false;
            }

            var word = text[start..i];
            if (plus)
            {
                i++;
            }

            if (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] is not ('(' or ')' or '/'))
            {
                return false;
            }

            tokens.Add(plus
                ? new Token(TokenKind.Identifier, word, Plus: true)
                : word switch
                {
                    "AND" => new Token(TokenKind.And, word),
                    "OR" => new Token(TokenKind.Or, word),
                    "WITH" => new Token(TokenKind.With, word),
                    _ => new Token(TokenKind.Identifier, word),
                });
        }

        return true;
    }

    private static bool IsIdChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or ':';

    private static bool Is(string id, string name) => string.Equals(id, name, StringComparison.OrdinalIgnoreCase);

    private enum TokenKind
    {
        Identifier,
        And,
        Or,
        With,
        Open,
        Close,
    }

    private readonly record struct Token(TokenKind Kind, string Text, bool Plus = false);

    /// <summary>A license identifier, with or without a <c>+</c>: it passes only as <c>MIT</c> or <c>Apache-2.0</c> without one.</summary>
    private sealed class LicenseId(string id, bool plus) : SpdxExpression
    {
        public string Id { get; } = id;

        public bool Plus { get; } = plus;

        public override bool Passes => !Plus && (Is(Id, Mit) || Is(Id, Apache));
    }

    /// <summary>A license with an exception: only <c>Apache-2.0 WITH LLVM-exception</c> passes.</summary>
    private sealed class WithException(LicenseId license, string exception) : SpdxExpression
    {
        public override bool Passes => !license.Plus && Is(license.Id, Apache) && Is(exception, LlvmException);
    }

    /// <summary><c>left AND right</c>: passes when both do.</summary>
    private sealed class Conjunction(SpdxExpression left, SpdxExpression right) : SpdxExpression
    {
        public override bool Passes => left.Passes && right.Passes;
    }

    /// <summary><c>left OR right</c> (or <c>left/right</c>): passes when either does.</summary>
    private sealed class Disjunction(SpdxExpression left, SpdxExpression right) : SpdxExpression
    {
        public override bool Passes => left.Passes || right.Passes;
    }

    /// <summary>The recursive descent over the tokens, one method per precedence level.</summary>
    private sealed class Parser(List<Token> tokens)
    {
        private int _next;

        public bool AtEnd => _next == tokens.Count;

        public bool TryParseOr([NotNullWhen(true)] out SpdxExpression? expression)
        {
            if (!TryParseAnd(out expression))
            {
                return false;
            }

            while (Peek(TokenKind.Or))
            {
                _next++;
                if (!TryParseAnd(out var right))
                {
                    expression = null;
                    return false;
                }

                expression = new Disjunction(expression, right);
            }

            return true;
        }

        private bool TryParseAnd([NotNullWhen(true)] out SpdxExpression? expression)
        {
            if (!TryParseWith(out expression))
            {
                return false;
            }

            while (Peek(TokenKind.And))
            {
                _next++;
                if (!TryParseWith(out var right))
                {
                    expression = null;
                    return false;
                }

                expression = new Conjunction(expression, right);
            }

            return true;
        }

        private bool TryParseWith([NotNullWhen(true)] out SpdxExpression? expression)
        {
            expression = null;
            if (Peek(TokenKind.Open))
            {
                _next++;
                if (!TryParseOr(out var inner) || !Peek(TokenKind.Close))
                {
                    return false;
                }

                _next++;
                expression = inner;
                return true;
            }

            if (!Peek(TokenKind.Identifier))
            {
                return false;
            }

            var license = new LicenseId(tokens[_next].Text, tokens[_next].Plus);
            _next++;
            if (!Peek(TokenKind.With))
            {
                expression = license;
                return true;
            }

            _next++;
            if (!Peek(TokenKind.Identifier) || tokens[_next].Plus)
            {
                return false;
            }

            expression = new WithException(license, tokens[_next].Text);
            _next++;
            return true;
        }

        private bool Peek(TokenKind kind) => _next < tokens.Count && tokens[_next].Kind == kind;
    }
}
