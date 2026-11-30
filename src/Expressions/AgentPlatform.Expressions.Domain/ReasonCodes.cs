// File: ReasonCodes.cs
// The stable reason codes the engine reports (named in GRAMMAR.md), the limits it enforces, and plain-language wording for each code. Codes are part of the
// shared test vectors, so the TypeScript port uses the identical strings. Wording never contains an expression's values.

namespace AgentPlatform.Expressions.Domain;

/// <summary>The stable reason codes of expression failures. All are Validation failures (never retried).</summary>
public static class ReasonCodes
{
    /// <summary>A character or token the grammar does not allow (including any non-ASCII character outside a text literal).</summary>
    public const string InvalidCharacter = "InvalidCharacter";

    /// <summary>The line or expression is not valid by the grammar (missing =, unbalanced brackets, a stray token, bad escape, unterminated text).</summary>
    public const string Syntax = "Syntax";

    /// <summary>A line name that is not 1 to 64 ASCII letters, digits or underscores starting with a letter or underscore, or that is a reserved word or function name.</summary>
    public const string InvalidName = "InvalidName";

    /// <summary>Two lines define the same name.</summary>
    public const string DuplicateName = "DuplicateName";

    /// <summary>An expression uses a name no earlier line defines.</summary>
    public const string UnknownName = "UnknownName";

    /// <summary>A call to a function that does not exist.</summary>
    public const string UnknownFunction = "UnknownFunction";

    /// <summary>A function called with the wrong number of arguments or a non-literal field name.</summary>
    public const string WrongArguments = "WrongArguments";

    /// <summary>A number literal or value outside what the engine can hold exactly.</summary>
    public const string NumberOutOfRange = "NumberOutOfRange";

    /// <summary>A date that is not ISO 8601 in the accepted forms, or not a real date.</summary>
    public const string InvalidDate = "InvalidDate";

    /// <summary>A function argument outside its allowed range (for example round digits outside 0 to 10).</summary>
    public const string InvalidArgument = "InvalidArgument";

    /// <summary>A binding or earlier value that has no value (missing, null, or a row without the field).</summary>
    public const string MissingValue = "MissingValue";

    /// <summary>Operands of the wrong type, for example text in arithmetic or comparing a number with text.</summary>
    public const string TypeMismatch = "TypeMismatch";

    /// <summary>Division by zero.</summary>
    public const string DivisionByZero = "DivisionByZero";

    /// <summary>A result that cannot be held exactly (more than 28 significant digits or beyond the number range).</summary>
    public const string Overflow = "Overflow";

    /// <summary>avg over a list with no rows.</summary>
    public const string EmptyList = "EmptyList";

    /// <summary>An expression longer than <see cref="ExpressionLimits.MaxExpressionLength"/>.</summary>
    public const string ExpressionTooLong = "ExpressionTooLong";

    /// <summary>More than <see cref="ExpressionLimits.MaxLines"/> lines.</summary>
    public const string TooManyLines = "TooManyLines";

    /// <summary>Nesting deeper than <see cref="ExpressionLimits.MaxDepth"/>.</summary>
    public const string TooDeep = "TooDeep";

    /// <summary>A list with more than <see cref="ExpressionLimits.MaxListRows"/> rows.</summary>
    public const string ListTooLarge = "ListTooLarge";

    /// <summary>A text value longer than <see cref="ExpressionLimits.MaxTextLength"/>.</summary>
    public const string TextTooLong = "TextTooLong";

    /// <summary>More list rows visited than <see cref="ExpressionLimits.MaxRowVisits"/> in one evaluation.</summary>
    public const string TooMuchWork = "TooMuchWork";

    /// <summary>Plain-language wording for a code. Never includes values.</summary>
    /// <param name="code">The reason code.</param>
    /// <returns>A short sentence fragment.</returns>
    public static string Describe(string code) => code switch
    {
        InvalidCharacter => "contains a character that is not allowed here",
        Syntax => "is not written correctly",
        InvalidName => "has a name that is not allowed",
        DuplicateName => "uses a name that an earlier line already defines",
        UnknownName => "uses a name that no earlier line defines",
        UnknownFunction => "calls a function that does not exist",
        WrongArguments => "gives a function the wrong arguments",
        NumberOutOfRange => "has a number that is too large or too precise",
        InvalidDate => "has a date that is not a valid ISO 8601 date",
        InvalidArgument => "gives a function an argument outside its allowed range",
        MissingValue => "needs a value that is missing",
        TypeMismatch => "mixes values of types that cannot be combined",
        DivisionByZero => "divides by zero",
        Overflow => "produces a number that is too large or too precise",
        EmptyList => "averages a list with no rows",
        ExpressionTooLong => "is longer than the expression limit",
        TooManyLines => "is past the limit on the number of lines",
        TooDeep => "is nested too deeply",
        ListTooLarge => "uses a list with too many rows",
        TextTooLong => "makes text that is too long",
        TooMuchWork => "would read too many list rows",
        _ => "failed"
    };
}

/// <summary>The size limits of the engine (GRAMMAR.md, Limits).</summary>
public static class ExpressionLimits
{
    /// <summary>Longest expression (the text after the equals sign, trimmed), in characters.</summary>
    public const int MaxExpressionLength = 2000;

    /// <summary>Most non-blank lines in one step.</summary>
    public const int MaxLines = 50;

    /// <summary>Deepest nesting of brackets, calls and prefix operators.</summary>
    public const int MaxDepth = 32;

    /// <summary>Most rows in one list value.</summary>
    public const int MaxListRows = 10_000;

    /// <summary>Longest name, in characters.</summary>
    public const int MaxNameLength = 64;

    /// <summary>Longest text value, in characters.</summary>
    public const int MaxTextLength = 65_536;

    /// <summary>Longest binding reference text, in characters.</summary>
    public const int MaxBindingLength = 500;

    /// <summary>Most list rows visited by aggregates in one evaluation.</summary>
    public const int MaxRowVisits = 1_000_000;

    /// <summary>Most significant digits of a number, and most digits after the point.</summary>
    public const int MaxNumberDigits = 28;

    /// <summary>Decimal places a division is rounded to (half away from zero).</summary>
    public const int DivisionScale = 10;
}
