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

    /// <summary>More than <see cref="ExpressionLimits.MaxReferences"/> different {{references}} in one step (security review N1).</summary>
    public const string TooManyReferences = "TooManyReferences";

    /// <summary>Nesting deeper than <see cref="ExpressionLimits.MaxDepth"/>.</summary>
    public const string TooDeep = "TooDeep";

    /// <summary>A list with more than <see cref="ExpressionLimits.MaxListRows"/> rows.</summary>
    public const string ListTooLarge = "ListTooLarge";

    /// <summary>A text value longer than <see cref="ExpressionLimits.MaxTextLength"/>.</summary>
    public const string TextTooLong = "TextTooLong";

    /// <summary>More list rows visited than <see cref="ExpressionLimits.MaxRowVisits"/>, or more work units than <see cref="ExpressionLimits.MaxWorkUnits"/>, in one evaluation.</summary>
    public const string TooMuchWork = "TooMuchWork";

    /// <summary>A method that is not one of the closed set of methods (Sum, Count, Average, Any, All, ToUpper, ToLower, Trim, ToString).</summary>
    public const string UnknownMethod = "UnknownMethod";

    /// <summary>A lambda (x =&gt; ...) that breaks the lambda rules: not the argument of Sum, Average, Any or All, nested, assigning, using the row variable other than as r.Field, or holding an aggregate.</summary>
    public const string InvalidLambda = "InvalidLambda";

    /// <summary>A ToString format that is not on the allow-list, or a format that does not fit the value (a date format for a number).</summary>
    public const string InvalidFormat = "InvalidFormat";

    /// <summary>A list index past the last row.</summary>
    public const string IndexOutOfRange = "IndexOutOfRange";

    /// <summary>The evaluation ran past its wall-clock deadline and was stopped (raised by the host through the cancellation token, never by the pure engine's own rules).</summary>
    public const string TimedOut = "TimedOut";

    /// <summary>A bound text value that is not well-formed Unicode (it holds a lone UTF-16 surrogate, which JSON allows as an escape but no text can hold).</summary>
    public const string InvalidText = "InvalidText";

    /// <summary>An unexpected internal failure, caught so nothing is thrown; its message never carries the exception's text.</summary>
    public const string InternalError = "InternalError";

    /// <summary>Plain-language fallback wording for a code, a standalone sentence fragment (no line number, no values). Most failures carry a more specific wording.</summary>
    /// <param name="code">The reason code.</param>
    /// <returns>A short sentence fragment.</returns>
    public static string Describe(string code) => code switch
    {
        InvalidCharacter => "a character that is not allowed here was found",
        Syntax => "the expression is not written correctly",
        InvalidName => "the name before '=' is not allowed",
        DuplicateName => "the name is already defined on an earlier line",
        UnknownName => "the name is not defined on an earlier line",
        UnknownFunction => "the function does not exist",
        UnknownMethod => "the method does not exist",
        InvalidLambda => "the lambda is not allowed here",
        InvalidFormat => "the format is not allowed",
        IndexOutOfRange => "the list has no row at that index",
        WrongArguments => "a function was given the wrong arguments",
        NumberOutOfRange => "the number is too large or too precise to hold exactly",
        InvalidDate => "the value is not a valid ISO 8601 date",
        InvalidArgument => "an argument is outside its allowed range",
        MissingValue => "a value is missing",
        TypeMismatch => "values of types that cannot be combined were used together",
        DivisionByZero => "cannot divide by zero",
        Overflow => "the result is too large or too precise to hold exactly",
        EmptyList => "cannot average a list with no rows",
        ExpressionTooLong => "the expression is longer than the expression limit",
        TooManyLines => "there are more lines than the limit allows",
        TooManyReferences => "the step uses more different values from the run than the limit allows",
        TooDeep => "the expression is nested too deeply",
        ListTooLarge => "the list has more rows than the limit allows",
        TextTooLong => "the text is longer than the limit allows",
        TooMuchWork => "more list rows would be read, or more work would be done, than the limit allows",
        TimedOut => "the calculation took too long and was stopped",
        InvalidText => "the text is not valid Unicode (it holds a lone surrogate)",
        InternalError => "the calculation failed unexpectedly",
        _ => "the calculation failed"
    };
}

/// <summary>The size limits of the engine (GRAMMAR.md, Limits).</summary>
public static class ExpressionLimits
{
    /// <summary>Longest expression (the text after the equals sign, trimmed), in characters.</summary>
    public const int MaxExpressionLength = 2000;

    /// <summary>Most non-blank lines in one step.</summary>
    public const int MaxLines = 50;

    /// <summary>Most different {{references}} (distinct reference texts, case-sensitive as written) in one step; matches the binding template limit of 64 (security review N1).</summary>
    public const int MaxReferences = 64;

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

    /// <summary>
    /// Most work units in one evaluation (security review S1). One unit is charged for each expression node evaluated, one for each list row read, one for each +, - or *
    /// step, <see cref="DivisionWorkUnits"/> for each division, and ceil(characters / <see cref="WorkTextChars"/>) for each text operation (see GRAMMAR.md section 9).
    /// </summary>
    public const int MaxWorkUnits = 5_000_000;

    /// <summary>Work units charged for one division step.</summary>
    public const int DivisionWorkUnits = 8;

    /// <summary>Characters per work unit for text operations (ToUpper, ToLower, Trim, ToString, join, string.Join, text comparison, date text).</summary>
    public const int WorkTextChars = 64;

    /// <summary>Longest number text accepted by the number parser (literal or JSON), in characters.</summary>
    public const int MaxNumberTextLength = 400;

    /// <summary>Most significant digits of a number, and most digits after the point.</summary>
    public const int MaxNumberDigits = 28;

    /// <summary>Decimal places a division is rounded to (half away from zero).</summary>
    public const int DivisionScale = 10;
}
