// File: Lexer.cs
// The hand-written tokenizer of the expression engine. It reads one expression (the text after the equals sign) into tokens, with rules fixed in GRAMMAR.md:
// ASCII only outside text literals (every other character, including Unicode digits, the minus sign U+2212, fullwidth operators and all non-breaking or exotic
// whitespace, is InvalidCharacter), numbers are plain ASCII digits with an optional fraction, text literals use double quotes with only the escapes \" and \\,
// and a binding is {{ reference }} taken as ONE token whose text is a reference, never parsed as an expression. Every token records its 0-based position in the
// expression (UTF-16 units) so failures can name a column. The lexer never executes or evaluates anything.

namespace AgentPlatform.Expressions.Domain;

/// <summary>The kinds of token.</summary>
internal enum TokenKind
{
    Number, Text, Identifier, Binding, Plus, Minus, Star, Slash, LParen, RParen, Comma, EqEq, NotEq, Lt, Le, Gt, Ge,
    Dot, LBracket, RBracket, Question, Colon, AndAnd, OrOr, Bang, Arrow, End
}

/// <summary>One token: its kind, the text it carries (digits, unescaped text, identifier, binding reference, or the operator symbol) and where it starts.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Text">The carried text (the symbol for punctuation).</param>
/// <param name="Pos">The 0-based position of the token's first character in the expression.</param>
internal readonly record struct Token(TokenKind Kind, string Text, int Pos);

/// <summary>A controlled failure of tokenizing, parsing or evaluating, carrying a reason code, an authored wording and a position (never a data value).</summary>
internal sealed class ExprException : Exception
{
    /// <summary>Creates the failure.</summary>
    /// <param name="code">The reason code.</param>
    /// <param name="detail">An authored identifier to name in the fallback wording (function or name), or null.</param>
    /// <param name="body">The specific wording (no line number, no trailing full stop), or null to use the code's fallback.</param>
    /// <param name="suggestion">A suggestion sentence, or null.</param>
    /// <param name="position">The 0-based position in the expression, or -1 when unknown (the evaluator then fills in the node's position).</param>
    /// <param name="absoluteColumn">A 1-based column in the physical line, for line-level failures raised before an expression exists; 0 when not set.</param>
    public ExprException(string code, string? detail = null, string? body = null, string? suggestion = null, int position = -1, int absoluteColumn = 0)
        : base(code)
    {
        Code = code;
        Detail = detail;
        Body = body;
        Suggestion = suggestion;
        Position = position;
        AbsoluteColumn = absoluteColumn;
    }

    /// <summary>The reason code.</summary>
    public string Code { get; }

    /// <summary>An authored identifier or reference, or null.</summary>
    public string? Detail { get; }

    /// <summary>The specific wording, or null.</summary>
    public string? Body { get; }

    /// <summary>The suggestion sentence, or null.</summary>
    public string? Suggestion { get; }

    /// <summary>The 0-based position in the expression, or -1.</summary>
    public int Position { get; }

    /// <summary>The 1-based column in the physical line for line-level failures, or 0.</summary>
    public int AbsoluteColumn { get; }

    /// <summary>The same failure with a position.</summary>
    /// <param name="position">The 0-based position.</param>
    /// <returns>A copy carrying the position.</returns>
    public ExprException WithPosition(int position) => new(Code, Detail, Body, Suggestion, position, AbsoluteColumn);
}

/// <summary>Turns expression text into tokens.</summary>
internal static class Lexer
{
    /// <summary>Renders one character for a message: itself when printable ASCII, otherwise U+ and four or more hex digits (so a message never holds a control or exotic character).</summary>
    /// <param name="c">The character (one UTF-16 unit).</param>
    /// <returns>The rendering.</returns>
    public static string CharText(char c) => c >= ' ' && c <= '~' ? c.ToString() : "U+" + ((int)c).ToString("X4", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Tokenizes an expression.</summary>
    /// <param name="text">The expression text.</param>
    /// <returns>The tokens, ending with an End token.</returns>
    /// <exception cref="ExprException">InvalidCharacter or Syntax (unterminated text or binding, bad escape, malformed number).</exception>
    /// <remarks>
    /// Steps: skip space and tab; read a number (digits, optional point and digits, not followed by a letter or underscore); a text literal; a binding when {{ starts;
    /// an identifier (ASCII letter or underscore, then letters, digits, underscores); or an operator (two-character operators == != &lt;= &gt;= &amp;&amp; || =&gt; first);
    /// any other character is InvalidCharacter, with a suggestion for the common slips (= &amp; | ' {). The whole input is tokenized before parsing starts, so a bad
    /// character is reported even when it follows a syntax error.
    /// </remarks>
    public static List<Token> Tokenize(string text)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == ' ' || c == '\t')
            {
                i++;
                continue;
            }

            var at = i;
            if (char.IsAsciiDigit(c))
            {
                while (i < text.Length && char.IsAsciiDigit(text[i]))
                {
                    i++;
                }

                if (i < text.Length && text[i] == '.')
                {
                    i++;
                    var fractionStart = i;
                    while (i < text.Length && char.IsAsciiDigit(text[i]))
                    {
                        i++;
                    }

                    if (i == fractionStart)
                    {
                        throw new ExprException(ReasonCodes.Syntax, body: "a number cannot end with '.'; write digits after the point", position: at);
                    }
                }

                if (i < text.Length && (char.IsAsciiLetter(text[i]) || text[i] == '_'))
                {
                    throw new ExprException(ReasonCodes.Syntax, body: "a number cannot be followed by letters or '_'; put an operator between them", position: at);
                }

                tokens.Add(new Token(TokenKind.Number, text[at..i], at));
                continue;
            }

            if (c == '"')
            {
                tokens.Add(new Token(TokenKind.Text, ReadText(text, ref i), at));
                continue;
            }

            if (c == '{')
            {
                if (i + 1 < text.Length && text[i + 1] == '{')
                {
                    tokens.Add(new Token(TokenKind.Binding, ReadBinding(text, ref i), at));
                    continue;
                }

                throw Invalid(c, i);
            }

            if (char.IsAsciiLetter(c) || c == '_')
            {
                while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] == '_'))
                {
                    i++;
                }

                tokens.Add(new Token(TokenKind.Identifier, text[at..i], at));
                continue;
            }

            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            var (kind, length) = c switch
            {
                '+' => (TokenKind.Plus, 1),
                '-' => (TokenKind.Minus, 1),
                '*' => (TokenKind.Star, 1),
                '/' => (TokenKind.Slash, 1),
                '(' => (TokenKind.LParen, 1),
                ')' => (TokenKind.RParen, 1),
                ',' => (TokenKind.Comma, 1),
                '.' => (TokenKind.Dot, 1),
                '[' => (TokenKind.LBracket, 1),
                ']' => (TokenKind.RBracket, 1),
                '?' => (TokenKind.Question, 1),
                ':' => (TokenKind.Colon, 1),
                '=' when next == '=' => (TokenKind.EqEq, 2),
                '=' when next == '>' => (TokenKind.Arrow, 2),
                '!' when next == '=' => (TokenKind.NotEq, 2),
                '!' => (TokenKind.Bang, 1),
                '<' when next == '=' => (TokenKind.Le, 2),
                '>' when next == '=' => (TokenKind.Ge, 2),
                '<' => (TokenKind.Lt, 1),
                '>' => (TokenKind.Gt, 1),
                '&' when next == '&' => (TokenKind.AndAnd, 2),
                '|' when next == '|' => (TokenKind.OrOr, 2),
                _ => (TokenKind.End, 0)
            };
            if (length == 0)
            {
                throw Invalid(c, i);
            }

            tokens.Add(new Token(kind, text.Substring(i, length), at));
            i += length;
        }

        tokens.Add(new Token(TokenKind.End, string.Empty, text.Length));
        return tokens;
    }

    /// <summary>Builds the InvalidCharacter failure for a character, with a suggestion for the common slips.</summary>
    /// <param name="c">The character.</param>
    /// <param name="position">Its position.</param>
    /// <returns>The failure.</returns>
    private static ExprException Invalid(char c, int position)
    {
        var suggestion = c switch
        {
            '=' => "Use '==' to compare two values; a single '=' only separates a name from its expression.",
            '&' => "Use '&&' or 'and' to combine conditions.",
            '|' => "Use '||' or 'or' to combine conditions.",
            '\'' => "Use double quotes for text, for example \"abc\".",
            '{' => "A value from a step is written {{nodes.step.output.field}}.",
            _ => null
        };
        return new ExprException(ReasonCodes.InvalidCharacter, body: $"character '{CharText(c)}' is not allowed here", suggestion: suggestion, position: position);
    }

    /// <summary>Finds the binding references in an expression without parsing it, skipping text literals.</summary>
    /// <param name="text">The expression text.</param>
    /// <returns>The reference texts in order of appearance (empty when the expression does not tokenize).</returns>
    public static IReadOnlyList<string> FindBindings(string text)
    {
        try
        {
            return Tokenize(text).Where(t => t.Kind == TokenKind.Binding).Select(t => t.Text).ToList();
        }
        catch (ExprException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>Reads a text literal starting at the opening quote.</summary>
    /// <param name="text">The expression.</param>
    /// <param name="i">The position of the opening quote; moved past the closing quote.</param>
    /// <returns>The unescaped text.</returns>
    /// <remarks>Steps: read characters until the closing quote; only the escapes \" and \\ are allowed (else Syntax); control characters and a lone UTF-16 surrogate (a high surrogate not followed by a low one, or a low one not preceded by a high one) are InvalidCharacter, so a text value is always well-formed Unicode in both ports; a valid pair is kept; running out of input is Syntax.</remarks>
    private static string ReadText(string text, ref int i)
    {
        var opening = i;
        i++;
        var builder = new System.Text.StringBuilder();
        while (true)
        {
            if (i >= text.Length)
            {
                throw new ExprException(ReasonCodes.Syntax, body: "text is missing its closing quote", position: opening);
            }

            var at = i;
            var c = text[i++];
            if (c == '"')
            {
                return builder.ToString();
            }

            if (c < ' ' || c == '\u007f' || (char.IsSurrogate(c) && !(char.IsHighSurrogate(c) && i < text.Length && char.IsLowSurrogate(text[i]))))
            {
                throw new ExprException(ReasonCodes.InvalidCharacter, body: $"character '{CharText(c)}' is not allowed inside text", position: at);
            }

            if (char.IsHighSurrogate(c))
            {
                builder.Append(c).Append(text[i++]);
                continue;
            }

            if (c == '\\')
            {
                if (i >= text.Length || (text[i] != '"' && text[i] != '\\'))
                {
                    throw new ExprException(ReasonCodes.Syntax, body: "text can only escape a quote (\\\") or a backslash (\\\\)", position: at);
                }

                builder.Append(text[i++]);
                continue;
            }

            builder.Append(c);
        }
    }

    /// <summary>Reads a binding token starting at the opening braces.</summary>
    /// <param name="text">The expression.</param>
    /// <param name="i">The position of the first brace; moved past the closing braces.</param>
    /// <returns>The reference text between the braces, trimmed.</returns>
    /// <remarks>Steps: read up to the closing braces; a single brace, a nested brace, a control character or running out of input is Syntax; an empty or over-long reference is Syntax.</remarks>
    private static string ReadBinding(string text, ref int i)
    {
        var opening = i;
        i += 2;
        var start = i;
        while (true)
        {
            if (i >= text.Length)
            {
                throw new ExprException(ReasonCodes.Syntax, body: "'{{' is missing its closing '}}'", position: opening);
            }

            var c = text[i];
            if (c == '}')
            {
                if (i + 1 < text.Length && text[i + 1] == '}')
                {
                    break;
                }

                throw new ExprException(ReasonCodes.Syntax, body: "a value from a step must end with '}}', not a single '}'", position: opening);
            }

            if (c == '{' || c < ' ' || c == '\u007f')
            {
                throw new ExprException(ReasonCodes.Syntax, body: "a {{...}} reference cannot contain '{' or control characters", position: opening);
            }

            i++;
        }

        var reference = text[start..i].Trim(' ', '\t');
        i += 2;
        if (reference.Length == 0 || reference.Length > ExpressionLimits.MaxBindingLength)
        {
            throw new ExprException(ReasonCodes.Syntax, body: "a {{...}} reference must be 1 to 500 characters", position: opening);
        }

        return reference;
    }
}
