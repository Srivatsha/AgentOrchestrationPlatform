// File: Lexer.cs
// The hand-written tokenizer of the expression engine. It reads one expression (the text after the equals sign) into tokens, with rules fixed in GRAMMAR.md:
// ASCII only outside text literals (every other character, including Unicode digits, the minus sign U+2212, fullwidth operators and all non-breaking or exotic
// whitespace, is InvalidCharacter), numbers are plain ASCII digits with an optional fraction, text literals use double quotes with only the escapes \" and \\,
// and a binding is {{ reference }} taken as ONE token whose text is a reference, never parsed as an expression. The lexer never executes or evaluates anything.

namespace AgentPlatform.Expressions.Domain;

/// <summary>The kinds of token.</summary>
internal enum TokenKind
{
    Number, Text, Identifier, Binding, Plus, Minus, Star, Slash, LParen, RParen, Comma, EqEq, NotEq, Lt, Le, Gt, Ge, End
}

/// <summary>One token: its kind and the text it carries (digits, unescaped text, identifier or binding reference).</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Text">The carried text (empty for punctuation).</param>
internal readonly record struct Token(TokenKind Kind, string Text);

/// <summary>A controlled failure of tokenizing, parsing or evaluating, carrying a reason code (and an optional authored identifier, never a data value).</summary>
internal sealed class ExprException : Exception
{
    /// <summary>Creates the failure.</summary>
    /// <param name="code">The reason code.</param>
    /// <param name="detail">An authored identifier to name in the message (function or name), or null.</param>
    public ExprException(string code, string? detail = null)
        : base(code)
    {
        Code = code;
        Detail = detail;
    }

    /// <summary>The reason code.</summary>
    public string Code { get; }

    /// <summary>An authored identifier or reference, or null.</summary>
    public string? Detail { get; }
}

/// <summary>Turns expression text into tokens.</summary>
internal static class Lexer
{
    /// <summary>Tokenizes an expression.</summary>
    /// <param name="text">The expression text.</param>
    /// <returns>The tokens, ending with an End token.</returns>
    /// <exception cref="ExprException">InvalidCharacter or Syntax (unterminated text or binding, bad escape, malformed number).</exception>
    /// <remarks>
    /// Steps: skip space and tab; read a number (digits, optional point and digits, not followed by a letter or underscore or digit-like character);
    /// a text literal; a binding when {{ starts; an identifier (ASCII letter or underscore, then letters, digits, underscores); or an operator; any other
    /// character is InvalidCharacter. Whole input is tokenized before parsing starts, so a bad character is reported even when it follows a syntax error.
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

            if (char.IsAsciiDigit(c))
            {
                var start = i;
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
                        throw new ExprException(ReasonCodes.Syntax);
                    }
                }

                if (i < text.Length && (char.IsAsciiLetter(text[i]) || text[i] == '_'))
                {
                    throw new ExprException(ReasonCodes.Syntax);
                }

                tokens.Add(new Token(TokenKind.Number, text[start..i]));
                continue;
            }

            if (c == '"')
            {
                tokens.Add(new Token(TokenKind.Text, ReadText(text, ref i)));
                continue;
            }

            if (c == '{')
            {
                if (i + 1 < text.Length && text[i + 1] == '{')
                {
                    tokens.Add(new Token(TokenKind.Binding, ReadBinding(text, ref i)));
                    continue;
                }

                throw new ExprException(ReasonCodes.InvalidCharacter);
            }

            if (char.IsAsciiLetter(c) || c == '_')
            {
                var start = i;
                while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] == '_'))
                {
                    i++;
                }

                tokens.Add(new Token(TokenKind.Identifier, text[start..i]));
                continue;
            }

            var next = i + 1 < text.Length ? text[i + 1] : '\0';
            switch (c)
            {
                case '+': tokens.Add(new Token(TokenKind.Plus, string.Empty)); i++; break;
                case '-': tokens.Add(new Token(TokenKind.Minus, string.Empty)); i++; break;
                case '*': tokens.Add(new Token(TokenKind.Star, string.Empty)); i++; break;
                case '/': tokens.Add(new Token(TokenKind.Slash, string.Empty)); i++; break;
                case '(': tokens.Add(new Token(TokenKind.LParen, string.Empty)); i++; break;
                case ')': tokens.Add(new Token(TokenKind.RParen, string.Empty)); i++; break;
                case ',': tokens.Add(new Token(TokenKind.Comma, string.Empty)); i++; break;
                case '=' when next == '=': tokens.Add(new Token(TokenKind.EqEq, string.Empty)); i += 2; break;
                case '!' when next == '=': tokens.Add(new Token(TokenKind.NotEq, string.Empty)); i += 2; break;
                case '<' when next == '=': tokens.Add(new Token(TokenKind.Le, string.Empty)); i += 2; break;
                case '>' when next == '=': tokens.Add(new Token(TokenKind.Ge, string.Empty)); i += 2; break;
                case '<': tokens.Add(new Token(TokenKind.Lt, string.Empty)); i++; break;
                case '>': tokens.Add(new Token(TokenKind.Gt, string.Empty)); i++; break;
                default: throw new ExprException(ReasonCodes.InvalidCharacter);
            }
        }

        tokens.Add(new Token(TokenKind.End, string.Empty));
        return tokens;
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
    /// <remarks>Steps: read characters until the closing quote; only the escapes \" and \\ are allowed (else Syntax); control characters are InvalidCharacter; running out of input is Syntax.</remarks>
    private static string ReadText(string text, ref int i)
    {
        i++;
        var builder = new System.Text.StringBuilder();
        while (true)
        {
            if (i >= text.Length)
            {
                throw new ExprException(ReasonCodes.Syntax);
            }

            var c = text[i++];
            if (c == '"')
            {
                return builder.ToString();
            }

            if (c < ' ' || c == '\u007f')
            {
                throw new ExprException(ReasonCodes.InvalidCharacter);
            }

            if (c == '\\')
            {
                if (i >= text.Length || (text[i] != '"' && text[i] != '\\'))
                {
                    throw new ExprException(ReasonCodes.Syntax);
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
        i += 2;
        var start = i;
        while (true)
        {
            if (i >= text.Length)
            {
                throw new ExprException(ReasonCodes.Syntax);
            }

            var c = text[i];
            if (c == '}')
            {
                if (i + 1 < text.Length && text[i + 1] == '}')
                {
                    break;
                }

                throw new ExprException(ReasonCodes.Syntax);
            }

            if (c == '{' || c < ' ' || c == '\u007f')
            {
                throw new ExprException(ReasonCodes.Syntax);
            }

            i++;
        }

        var reference = text[start..i].Trim(' ', '\t');
        i += 2;
        if (reference.Length == 0 || reference.Length > ExpressionLimits.MaxBindingLength)
        {
            throw new ExprException(ReasonCodes.Syntax);
        }

        return reference;
    }
}
