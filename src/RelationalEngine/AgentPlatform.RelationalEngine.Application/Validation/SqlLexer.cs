// File: SqlLexer.cs
// The hand-built, fail-closed lexer of the read-only statement validator (threat model 6.1, R3; owner scope item 6: no third-party SQL parser).
// It turns the template text into tokens and refuses everything it does not understand:
//   * comments (-- and /*) are refused outright with COMMENT_NOT_ALLOWED, which removes nested-comment and comment-versus-literal confusion as a class;
//   * outside string literals and delimited identifiers only printable ASCII and the ASCII whitespace characters space, tab, CR and LF are accepted;
//     bidi controls, zero-width characters, the BOM and control characters are refused EVERYWHERE, including inside literals and identifiers;
//   * string literals ('..' with '' escapes, optional N prefix) and delimited identifiers ([..] with ]] and ".." with "") are read to their exact end and
//     an unterminated one is refused, so a semicolon or keyword inside one is never seen as code;
//   * @name parameters (never @@, never a name over 64 characters), numbers (never hex, never a number glued to letters) and a fixed punctuation set;
//     everything else (# $ { } : \ backtick ~ & | ^ ! alone, [ or " outside a well-formed identifier) is refused.
// Token texts: Word as written, QuotedIdentifier and StringLiteral unescaped, Parameter without the @, Punct the operator. The lexer never throws for
// hostile input; it returns a refusal code and the position of the offending character (never the character).

using System.Text;

namespace AgentPlatform.RelationalEngine.Application.Validation;

/// <summary>The kind of a lexical token.</summary>
public enum SqlTokenKind
{
    /// <summary>A bare word: keyword, function name or identifier.</summary>
    Word = 0,

    /// <summary>A delimited identifier ([..] or "..") with its content unescaped.</summary>
    QuotedIdentifier = 1,

    /// <summary>A string literal with its content unescaped.</summary>
    StringLiteral = 2,

    /// <summary>A decimal number.</summary>
    Number = 3,

    /// <summary>A parameter placeholder; the text is the name without the @.</summary>
    Parameter = 4,

    /// <summary>An operator or punctuation token.</summary>
    Punct = 5,
}

/// <summary>One token and where it starts.</summary>
/// <param name="Kind">The kind.</param>
/// <param name="Text">The text (see the file header for what each kind holds).</param>
/// <param name="Position">Zero-based character position of the first character.</param>
public readonly record struct SqlToken(SqlTokenKind Kind, string Text, int Position);

/// <summary>The lexer's answer: tokens, or a refusal.</summary>
/// <param name="Tokens">The tokens when accepted (empty on refusal).</param>
/// <param name="Code">A refusal code (QUERY_NOT_READ_ONLY or COMMENT_NOT_ALLOWED), or null.</param>
/// <param name="Position">The position of the offending character, or null.</param>
public sealed record SqlLexResult(IReadOnlyList<SqlToken> Tokens, string? Code, int? Position)
{
    /// <summary>True when the text was tokenised completely.</summary>
    public bool IsOk => Code is null;
}

/// <summary>Tokenises a template under the R3 rules.</summary>
public static class SqlLexer
{
    /// <summary>The refusal code for any lexical or grammar violation.</summary>
    public const string NotReadOnly = "QUERY_NOT_READ_ONLY";

    /// <summary>The refusal code for a comment.</summary>
    public const string CommentNotAllowed = "COMMENT_NOT_ALLOWED";

    /// <summary>Most characters of a delimited identifier after unescaping.</summary>
    private const int MaxIdentifierLength = 128;

    /// <summary>Most characters of a parameter name.</summary>
    private const int MaxParameterNameLength = 64;

    /// <summary>Tokenises the text.</summary>
    /// <param name="text">The template.</param>
    /// <returns>All tokens, or the first refusal.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Scan every character: control characters (except tab, CR, LF), bidi, zero-width and BOM characters are refused wherever they are.
    /// 2. Walk the text; skip ASCII whitespace; refuse "--" and "/*"; read literals and delimited identifiers to their exact end.
    /// 3. Read words, numbers, @parameters and the fixed punctuation; refuse every other character.
    /// </remarks>
    public static SqlLexResult Lex(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        for (var i = 0; i < text.Length; i++)
        {
            if (IsForbiddenEverywhere(text[i]))
            {
                return Refuse(NotReadOnly, i);
            }
        }

        var tokens = new List<SqlToken>();
        var p = 0;
        while (p < text.Length)
        {
            var c = text[p];
            if (c is ' ' or '\t' or '\r' or '\n')
            {
                p++;
                continue;
            }

            if ((c == '-' && Peek(text, p + 1) == '-') || (c == '/' && Peek(text, p + 1) == '*'))
            {
                return Refuse(CommentNotAllowed, p);
            }

            if (c > 0x7e)
            {
                return Refuse(NotReadOnly, p);
            }

            if (c == '\'')
            {
                if (!TryReadDelimited(text, ref p, '\'', int.MaxValue, out var literal, out var literalStart))
                {
                    return Refuse(NotReadOnly, literalStart);
                }

                tokens.Add(new SqlToken(SqlTokenKind.StringLiteral, literal, literalStart));
                continue;
            }

            if (c == '[' || c == '"')
            {
                var close = c == '[' ? ']' : '"';
                if (!TryReadDelimited(text, ref p, close, MaxIdentifierLength, out var identifier, out var identifierStart) || !IsSafeDelimitedIdentifier(identifier))
                {
                    return Refuse(NotReadOnly, identifierStart);
                }

                tokens.Add(new SqlToken(SqlTokenKind.QuotedIdentifier, identifier, identifierStart));
                continue;
            }

            if (IsWordStart(c))
            {
                var start = p;
                while (p < text.Length && IsWordPart(text[p]))
                {
                    p++;
                }

                var word = text[start..p];
                if ((word == "N" || word == "n") && Peek(text, p) == '\'')
                {
                    // The N prefix of a Unicode literal: the literal itself is read next.
                    if (!TryReadDelimited(text, ref p, '\'', int.MaxValue, out var national, out _))
                    {
                        return Refuse(NotReadOnly, start);
                    }

                    tokens.Add(new SqlToken(SqlTokenKind.StringLiteral, national, start));
                    continue;
                }

                tokens.Add(new SqlToken(SqlTokenKind.Word, word, start));
                continue;
            }

            if (c is >= '0' and <= '9')
            {
                var start = p;
                while (p < text.Length && text[p] is >= '0' and <= '9')
                {
                    p++;
                }

                if (Peek(text, p) == '.' && Peek(text, p + 1) is >= '0' and <= '9')
                {
                    p++;
                    while (p < text.Length && text[p] is >= '0' and <= '9')
                    {
                        p++;
                    }
                }

                if (Peek(text, p) is 'e' or 'E')
                {
                    var q = p + 1;
                    if (Peek(text, q) is '+' or '-')
                    {
                        q++;
                    }

                    if (Peek(text, q) is >= '0' and <= '9')
                    {
                        while (q < text.Length && text[q] is >= '0' and <= '9')
                        {
                            q++;
                        }

                        p = q;
                    }
                }

                // A number glued to a letter or underscore (0x1F, 1e, 12abc) is not a number this grammar knows.
                if (p < text.Length && IsWordPart(text[p]))
                {
                    return Refuse(NotReadOnly, start);
                }

                tokens.Add(new SqlToken(SqlTokenKind.Number, text[start..p], start));
                continue;
            }

            if (c == '@')
            {
                var start = p;
                p++;
                if (p >= text.Length || !((text[p] is >= 'A' and <= 'Z') || (text[p] is >= 'a' and <= 'z')))
                {
                    return Refuse(NotReadOnly, start);
                }

                var nameStart = p;
                while (p < text.Length && IsWordPart(text[p]))
                {
                    p++;
                }

                if (p - nameStart > MaxParameterNameLength)
                {
                    return Refuse(NotReadOnly, start);
                }

                tokens.Add(new SqlToken(SqlTokenKind.Parameter, text[nameStart..p], start));
                continue;
            }

            var punct = ReadPunctuation(text, p);
            if (punct is null)
            {
                return Refuse(NotReadOnly, p);
            }

            tokens.Add(new SqlToken(SqlTokenKind.Punct, punct, p));
            p += punct.Length;
        }

        return new SqlLexResult(tokens, null, null);
    }

    /// <summary>Gets whether a character is refused wherever it appears: controls other than tab, CR and LF, bidi controls, zero-width characters and the BOM.</summary>
    /// <param name="c">The character.</param>
    /// <returns>True when it must be refused.</returns>
    public static bool IsForbiddenEverywhere(char c) =>
        (char.IsControl(c) && c is not ('\t' or '\r' or '\n'))
        || (c >= '\u202A' && c <= '\u202E')   // bidi embedding and override
        || (c >= '\u2066' && c <= '\u2069')   // bidi isolates
        || (c >= '\u200B' && c <= '\u200F')   // zero-width space, joiners, LRM, RLM
        || c is '\u2060' or '\uFEFF' or '\u061C' or '\u00AD' or '\u2028' or '\u2029' or '\u180E';

    /// <summary>Reads the fixed punctuation set at a position.</summary>
    /// <param name="text">The text.</param>
    /// <param name="p">The position.</param>
    /// <returns>The operator text, or null for a character outside the set.</returns>
    private static string? ReadPunctuation(string text, int p)
    {
        var c = text[p];
        var next = Peek(text, p + 1);
        switch (c)
        {
            case '(' or ')' or ',' or '.' or '*' or '+' or '-' or '/' or '%' or '=' or ';':
                return c.ToString();
            case '<':
                return next == '=' ? "<=" : next == '>' ? "<>" : "<";
            case '>':
                return next == '=' ? ">=" : ">";
            case '!':
                return next == '=' ? "!=" : null;
            default:
                return null;
        }
    }

    /// <summary>Reads a delimited run (literal or identifier) whose opening delimiter is at <paramref name="p"/>, handling the doubled-closer escape.</summary>
    /// <param name="text">The text.</param>
    /// <param name="p">On entry the position of the opening delimiter; on success the position after the closer.</param>
    /// <param name="close">The closing delimiter (the opener of ' and " is the same character; for [ it is ]).</param>
    /// <param name="maxLength">Longest unescaped content.</param>
    /// <param name="content">The unescaped content.</param>
    /// <param name="start">The position of the opening delimiter (for error reporting).</param>
    /// <returns>False when unterminated or too long.</returns>
    private static bool TryReadDelimited(string text, ref int p, char close, int maxLength, out string content, out int start)
    {
        start = p;
        var builder = new StringBuilder();
        var i = p + 1;
        while (i < text.Length)
        {
            var c = text[i];
            if (c == close)
            {
                if (Peek(text, i + 1) == close)
                {
                    builder.Append(close);
                    i += 2;
                    continue;
                }

                p = i + 1;
                content = builder.ToString();
                return content.Length <= maxLength;
            }

            builder.Append(c);
            i++;
            if (builder.Length > maxLength && maxLength != int.MaxValue)
            {
                break;
            }
        }

        content = string.Empty;
        return false;
    }

    /// <summary>Gets whether a character may start a bare word.</summary>
    private static bool IsWordStart(char c) => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '_';

    /// <summary>Gets whether a character may continue a bare word.</summary>
    private static bool IsWordPart(char c) => IsWordStart(c) || c is >= '0' and <= '9';

    /// <summary>Gets whether a delimited identifier is safe to compare as written (Q1: SQL Server ignores trailing spaces and is width-insensitive).</summary>
    /// <param name="identifier">The unescaped identifier text.</param>
    /// <returns>True when it is non-empty, pure ASCII, has no control character and no leading or trailing whitespace.</returns>
    private static bool IsSafeDelimitedIdentifier(string identifier) =>
        identifier.Length > 0
        && identifier.All(ch => ch >= 0x20 && ch <= 0x7e)
        && identifier[0] != ' '
        && identifier[^1] != ' ';

    /// <summary>Gets the character at a position, or NUL past the end.</summary>
    private static char Peek(string text, int p) => p < text.Length ? text[p] : '\0';

    /// <summary>Builds a refusal.</summary>
    private static SqlLexResult Refuse(string code, int position) => new(Array.Empty<SqlToken>(), code, position);
}
