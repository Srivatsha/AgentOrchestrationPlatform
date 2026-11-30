// File: ExpressionEngine.cs
// The public face of the expression engine: split a step's text into lines, parse and check it (Parse / Validate: per-line name, inferred output type and
// error), find the binding references it uses, and evaluate it against already-resolved bindings (Evaluate). PURE and deterministic: no clock, no I/O, no
// reflection, no dynamic code, no logging. A failure is a typed result naming the line and a reason code (see ReasonCodes); it never throws for bad input.
// The grammar, types, limits and the order in which errors are found are specified in src/Expressions/GRAMMAR.md, and the shared test vectors in
// src/Expressions/test-vectors/expression-vectors.json pin them for both this engine and the TypeScript port in Workflow Studio.
//
// A binding is a VALUE: the Runner resolves each {{reference}} before evaluation and hands the engine its value keyed by the reference text. The engine never
// scans a binding's text for expression syntax, so data that looks like an expression stays plain text.

using System.Numerics;

namespace AgentPlatform.Expressions.Domain;

/// <summary>A failure of a Calculate step: the line, the name of the value being defined (when known), a stable reason code and a plain message without values.</summary>
/// <param name="Line">The 1-based physical line number in the step's text.</param>
/// <param name="Name">The line's name, or null when it could not be read.</param>
/// <param name="Code">The reason code (see <see cref="ReasonCodes"/>).</param>
/// <param name="Message">A plain sentence naming the line and the reason; never contains a value.</param>
public sealed record ExpressionFailure(int Line, string? Name, string Code, string Message);

/// <summary>The static check of one line.</summary>
/// <param name="Line">The 1-based physical line number.</param>
/// <param name="Name">The name the line defines, or null when unreadable.</param>
/// <param name="OutputType">The type the line produces when it is known before a run (Any when only a run can tell); null when the line has an error.</param>
/// <param name="Error">The first error on the line, or null.</param>
public sealed record LineDiagnostic(int Line, string? Name, ExprType? OutputType, ExpressionFailure? Error);

/// <summary>A parsed step that can be evaluated any number of times. Immutable.</summary>
public sealed class ExpressionProgram
{
    internal ExpressionProgram(IReadOnlyList<ProgramLine> lines) => Lines = lines;

    internal IReadOnlyList<ProgramLine> Lines { get; }

    /// <summary>The names the program defines, in order.</summary>
    public IReadOnlyList<string> Names => Lines.Select(l => l.Name).ToList();
}

internal sealed record ProgramLine(int LineNumber, string Name, Node Root, ExprType Type);

/// <summary>The result of parsing: the diagnostics of every line, and the program when there were no errors.</summary>
/// <param name="Diagnostics">One entry per non-blank line (the line past the 50-line limit gets one TooManyLines entry).</param>
/// <param name="Program">The program, or null when any line has an error.</param>
public sealed record ParseResult(IReadOnlyList<LineDiagnostic> Diagnostics, ExpressionProgram? Program)
{
    /// <summary>True when every line is valid.</summary>
    public bool IsValid => Program is not null;

    /// <summary>The first error by line order, or null.</summary>
    public ExpressionFailure? FirstError => Diagnostics.Select(d => d.Error).FirstOrDefault(e => e is not null);
}

/// <summary>The result of an evaluation.</summary>
/// <param name="Values">The values in line order (empty on failure).</param>
/// <param name="Failure">The failure, or null on success.</param>
public sealed record EvaluationResult(IReadOnlyList<NamedValue> Values, ExpressionFailure? Failure)
{
    /// <summary>True when every line was evaluated.</summary>
    public bool Succeeded => Failure is null;
}

/// <summary>A binding reference found in a step's text.</summary>
/// <param name="Line">The 1-based physical line number.</param>
/// <param name="Reference">The reference text between the braces, trimmed (for example nodes.fetch.output.total).</param>
public sealed record BindingUse(int Line, string Reference);

/// <summary>Parses, checks and evaluates Calculate steps.</summary>
public static class ExpressionEngine
{
    /// <summary>Splits a step's text into physical lines (on \n; a trailing \r is removed from each line).</summary>
    /// <param name="text">The step's text (null is treated as empty).</param>
    /// <returns>The lines; the line number of element i is i + 1.</returns>
    public static IReadOnlyList<string> SplitLines(string? text) =>
        string.IsNullOrEmpty(text) ? Array.Empty<string>() : text.Split('\n').Select(l => l.EndsWith('\r') ? l[..^1] : l).ToList();

    /// <summary>Parses and checks a step's text.</summary>
    /// <param name="text">The step's text.</param>
    /// <returns>The per-line diagnostics and, when valid, the program.</returns>
    public static ParseResult Parse(string? text) => Parse(SplitLines(text));

    /// <summary>Parses and checks a step's lines.</summary>
    /// <param name="lines">The physical lines.</param>
    /// <returns>The per-line diagnostics and, when valid, the program.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Walk the lines in order, skipping blank ones (only spaces and tabs). The 51st non-blank line gets TooManyLines and the walk stops.
    /// 2. For each line: find the first =, check the name (InvalidName, DuplicateName), check the expression (empty is Syntax; over 2,000 characters is
    ///    ExpressionTooLong), tokenize the whole expression, then parse it against the names defined so far.
    /// 3. A line with an error still defines its name (type Any) so later lines do not report a second, cascading error.
    /// 4. When no line has an error, return the program.
    /// </remarks>
    public static ParseResult Parse(IReadOnlyList<string> lines)
    {
        var diagnostics = new List<LineDiagnostic>();
        var programLines = new List<ProgramLine>();
        var names = new Dictionary<string, ExprType>(StringComparer.Ordinal);
        var failed = false;
        var nonBlank = 0;
        for (var index = 0; index < lines.Count; index++)
        {
            var raw = lines[index];
            if (IsBlank(raw))
            {
                continue;
            }

            var lineNumber = index + 1;
            if (++nonBlank > ExpressionLimits.MaxLines)
            {
                diagnostics.Add(new LineDiagnostic(lineNumber, null, null, Fail(lineNumber, null, new ExprException(ReasonCodes.TooManyLines))));
                failed = true;
                break;
            }

            string? name = null;
            try
            {
                var equals = raw.IndexOf('=');
                if (equals < 0)
                {
                    throw new ExprException(ReasonCodes.Syntax);
                }

                var namePart = raw[..equals].Trim(' ', '\t');
                if (!IsValidName(namePart))
                {
                    throw new ExprException(ReasonCodes.InvalidName);
                }

                name = namePart;
                if (names.ContainsKey(name))
                {
                    name = null;
                    throw new ExprException(ReasonCodes.DuplicateName);
                }

                var expression = raw[(equals + 1)..].Trim(' ', '\t');
                if (expression.Length == 0)
                {
                    throw new ExprException(ReasonCodes.Syntax);
                }

                if (expression.Length > ExpressionLimits.MaxExpressionLength)
                {
                    throw new ExprException(ReasonCodes.ExpressionTooLong);
                }

                var root = Parser.Parse(Lexer.Tokenize(expression), names);
                names[name] = root.StaticType;
                programLines.Add(new ProgramLine(lineNumber, name, root, root.StaticType));
                diagnostics.Add(new LineDiagnostic(lineNumber, name, root.StaticType, null));
            }
            catch (ExprException ex)
            {
                failed = true;
                if (name is not null)
                {
                    names[name] = ExprType.Any;
                }

                diagnostics.Add(new LineDiagnostic(lineNumber, name ?? TryReadName(raw), null, Fail(lineNumber, name ?? TryReadName(raw), ex)));
            }
        }

        return new ParseResult(diagnostics, failed ? null : new ExpressionProgram(programLines));
    }

    /// <summary>Checks a step's text; the same as <see cref="Parse(string?)"/> (the live check and promotion use the diagnostics).</summary>
    /// <param name="text">The step's text.</param>
    /// <returns>The per-line diagnostics and the program when valid.</returns>
    public static ParseResult Validate(string? text) => Parse(text);

    /// <summary>Finds the binding references a step's text uses, so the caller can resolve them before evaluating.</summary>
    /// <param name="text">The step's text.</param>
    /// <returns>Each reference with its line, in order; text literals are skipped; lines that do not tokenize contribute nothing.</returns>
    public static IReadOnlyList<BindingUse> FindBindings(string? text)
    {
        var result = new List<BindingUse>();
        var lines = SplitLines(text);
        for (var index = 0; index < lines.Count; index++)
        {
            var equals = lines[index].IndexOf('=');
            if (equals < 0 || IsBlank(lines[index]))
            {
                continue;
            }

            var expression = lines[index][(equals + 1)..].Trim(' ', '\t');
            if (expression.Length > ExpressionLimits.MaxExpressionLength)
            {
                continue;
            }

            result.AddRange(Lexer.FindBindings(expression).Select(r => new BindingUse(index + 1, r)));
        }

        return result;
    }

    /// <summary>Parses and evaluates a step's text.</summary>
    /// <param name="text">The step's text.</param>
    /// <param name="bindings">The resolved bindings by reference text; a reference that is absent is a missing value.</param>
    /// <returns>The named values in line order, or the failure.</returns>
    public static EvaluationResult Evaluate(string? text, IReadOnlyDictionary<string, BindingValue> bindings)
    {
        var parsed = Parse(text);
        return parsed.Program is null
            ? new EvaluationResult(Array.Empty<NamedValue>(), parsed.FirstError)
            : Evaluate(parsed.Program, bindings);
    }

    /// <summary>Evaluates a parsed program.</summary>
    /// <param name="program">The program from <see cref="Parse(string?)"/>.</param>
    /// <param name="bindings">The resolved bindings by reference text.</param>
    /// <returns>The named values in line order, or the failure of the first line that fails.</returns>
    /// <remarks>
    /// Steps: evaluate the lines in order, each with the values of the earlier lines in scope; a line whose result is a list is refused (TypeMismatch);
    /// a failing line stops the evaluation with its line number and reason code. The result is deterministic for the same inputs.
    /// </remarks>
    public static EvaluationResult Evaluate(ExpressionProgram program, IReadOnlyDictionary<string, BindingValue> bindings)
    {
        var evaluator = new Evaluator(bindings);
        var values = new List<NamedValue>();
        var scope = new Dictionary<string, ExprValue>(StringComparer.Ordinal);
        foreach (var line in program.Lines)
        {
            try
            {
                var value = evaluator.Eval(line.Root, scope);
                if (value.Type == ExprType.List)
                {
                    throw new ExprException(ReasonCodes.TypeMismatch);
                }

                if (value.Type == ExprType.Text && value.TextValue!.Length > ExpressionLimits.MaxTextLength)
                {
                    throw new ExprException(ReasonCodes.TextTooLong);
                }

                scope[line.Name] = value;
                values.Add(new NamedValue(line.Name, value));
            }
            catch (ExprException ex)
            {
                return new EvaluationResult(Array.Empty<NamedValue>(), Fail(line.LineNumber, line.Name, ex));
            }
        }

        return new EvaluationResult(values, null);
    }

    /// <summary>True when a line holds only spaces and tabs.</summary>
    /// <param name="line">The line.</param>
    /// <returns>True when blank.</returns>
    private static bool IsBlank(string line) => line.All(c => c == ' ' || c == '\t');

    /// <summary>True when <paramref name="name"/> is 1 to 64 ASCII letters, digits or underscores, not starting with a digit, and not a reserved word or function name.</summary>
    /// <param name="name">The name.</param>
    /// <returns>True when allowed.</returns>
    private static bool IsValidName(string name)
    {
        if (name.Length == 0 || name.Length > ExpressionLimits.MaxNameLength || char.IsAsciiDigit(name[0]))
        {
            return false;
        }

        return name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_') && !Functions.IsReserved(name);
    }

    /// <summary>Reads the name part of a line when it is a valid name, so diagnostics can show it even when the line has another error.</summary>
    /// <param name="raw">The physical line.</param>
    /// <returns>The name, or null when there is no equals sign or the name is not valid.</returns>
    private static string? TryReadName(string raw)
    {
        var equals = raw.IndexOf('=');
        if (equals < 0)
        {
            return null;
        }

        var name = raw[..equals].Trim(' ', '\t');
        return IsValidName(name) ? name : null;
    }

    /// <summary>Builds the failure for a line: its code, and a message that names the line, the name and the reason but never a value.</summary>
    /// <param name="line">The line number.</param>
    /// <param name="name">The line name, or null.</param>
    /// <param name="ex">The controlled failure.</param>
    /// <returns>The failure.</returns>
    private static ExpressionFailure Fail(int line, string? name, ExprException ex)
    {
        var who = name is null ? $"Line {line}" : $"Line {line} ({name})";
        var detail = ex.Detail is null ? string.Empty : $" '{ex.Detail}'";
        return new ExpressionFailure(line, name, ex.Code, $"{who} {ReasonCodes.Describe(ex.Code)}{detail}.");
    }
}

/// <summary>Evaluates a syntax tree against resolved bindings and earlier values.</summary>
internal sealed class Evaluator
{
    private readonly IReadOnlyDictionary<string, BindingValue> _bindings;
    private long _rowVisits;

    /// <summary>Creates an evaluator.</summary>
    /// <param name="bindings">The resolved bindings by reference text.</param>
    public Evaluator(IReadOnlyDictionary<string, BindingValue> bindings) => _bindings = bindings;

    /// <summary>Evaluates one node.</summary>
    /// <param name="node">The node.</param>
    /// <param name="scope">The values of the earlier lines by name.</param>
    /// <returns>The value.</returns>
    /// <exception cref="ExprException">A runtime reason code.</exception>
    /// <remarks>
    /// Steps: literals return themselves; a name reads the scope; a binding reads the resolved binding (missing is MissingValue, a list over the row limit is
    /// ListTooLarge); operands are evaluated left to right and type-checked afterwards, except and/or, which short-circuit; calls evaluate their arguments and
    /// then apply the function. Recursion depth is bounded by the parser's nesting limit, because operator chains are flat.
    /// </remarks>
    public ExprValue Eval(Node node, IReadOnlyDictionary<string, ExprValue> scope)
    {
        switch (node)
        {
            case NumberNode n:
                return ExprValue.FromNumber(n.Value);
            case TextNode t:
                return ExprValue.FromText(t.Value);
            case BoolNode b:
                return ExprValue.FromBool(b.Value);
            case NameNode name:
                return scope[name.Name];
            case BindingNode binding:
                return ReadBinding(binding.Reference);
            case NegateNode negate:
            {
                var operand = Number(Eval(negate.Operand, scope));
                return ExprValue.FromNumber(0m - operand);
            }

            case NotNode not:
            {
                var operand = Eval(not.Operand, scope);
                return operand.Type == ExprType.Bool ? ExprValue.FromBool(!operand.BoolValue) : throw new ExprException(ReasonCodes.TypeMismatch);
            }

            case LogicNode logic:
                foreach (var operand in logic.Operands)
                {
                    var value = Eval(operand, scope);
                    if (value.Type != ExprType.Bool)
                    {
                        throw new ExprException(ReasonCodes.TypeMismatch);
                    }

                    if (value.BoolValue != logic.IsAnd)
                    {
                        return ExprValue.FromBool(!logic.IsAnd);
                    }
                }

                return ExprValue.FromBool(logic.IsAnd);
            case CompareNode compare:
            {
                var left = Eval(compare.Left, scope);
                var right = Eval(compare.Right, scope);
                var result = ValueComparer.Compare(left, right, compare.Operator);
                return result.Ok ? ExprValue.FromBool(result.Value) : throw new ExprException(result.ErrorCode!);
            }

            case ArithmeticNode arithmetic:
                return EvalArithmetic(arithmetic, scope);
            case CallNode call:
                return EvalCall(call, scope);
            default:
                throw new ExprException(ReasonCodes.Syntax);
        }
    }

    /// <summary>Evaluates a flat chain of + - * / left to right with exact decimal arithmetic.</summary>
    /// <param name="node">The chain.</param>
    /// <param name="scope">The values of earlier lines.</param>
    /// <returns>The result.</returns>
    /// <remarks>Steps: evaluate the first operand; for each step evaluate the next operand, then require both to be numbers (TypeMismatch), refuse division by zero, compute exactly, and map a result that does not fit to Overflow.</remarks>
    private ExprValue EvalArithmetic(ArithmeticNode node, IReadOnlyDictionary<string, ExprValue> scope)
    {
        var accumulator = Eval(node.First, scope);
        foreach (var (op, operandNode) in node.Rest)
        {
            var right = Eval(operandNode, scope);
            var a = Number(accumulator);
            var b = Number(right);
            decimal result;
            var ok = op switch
            {
                '+' => DecimalMath.TryAdd(a, b, out result),
                '-' => DecimalMath.TrySubtract(a, b, out result),
                '*' => DecimalMath.TryMultiply(a, b, out result),
                _ => b == 0m ? throw new ExprException(ReasonCodes.DivisionByZero) : DecimalMath.TryDivide(a, b, out result)
            };
            if (!ok)
            {
                throw new ExprException(ReasonCodes.Overflow);
            }

            accumulator = ExprValue.FromNumber(result);
        }

        return accumulator;
    }

    /// <summary>Evaluates a call to one of the built-in functions.</summary>
    /// <param name="call">The call.</param>
    /// <param name="scope">The values of earlier lines.</param>
    /// <returns>The result.</returns>
    /// <remarks>Steps: sum, avg and count evaluate their list (a list is required), count the rows read against the work limit and add exactly; join, days and date have their own argument rules; the rest (abs, round, min, max) require number arguments.</remarks>
    private ExprValue EvalCall(CallNode call, IReadOnlyDictionary<string, ExprValue> scope)
    {
        switch (call.Function)
        {
            case "sum":
            case "avg":
            case "count":
            {
                var list = Eval(call.Arguments[0], scope);
                if (list.Type != ExprType.List)
                {
                    throw new ExprException(ReasonCodes.TypeMismatch);
                }

                var rows = list.Rows!;
                if (call.Function == "count")
                {
                    return ExprValue.FromNumber(rows.Count);
                }

                var field = ((TextNode)call.Arguments[1]).Value;
                var total = 0m;
                foreach (var row in rows)
                {
                    if (++_rowVisits > ExpressionLimits.MaxRowVisits)
                    {
                        throw new ExprException(ReasonCodes.TooMuchWork);
                    }

                    if (!row.TryGetValue(field, out var cell))
                    {
                        throw new ExprException(ReasonCodes.MissingValue);
                    }

                    if (!DecimalMath.TryAdd(total, Number(cell), out total))
                    {
                        throw new ExprException(ReasonCodes.Overflow);
                    }
                }

                if (call.Function == "sum")
                {
                    return ExprValue.FromNumber(total);
                }

                if (rows.Count == 0)
                {
                    throw new ExprException(ReasonCodes.EmptyList);
                }

                return DecimalMath.TryDivide(total, rows.Count, out var average)
                    ? ExprValue.FromNumber(average)
                    : throw new ExprException(ReasonCodes.Overflow);
            }

            case "join":
            {
                var builder = new System.Text.StringBuilder();
                var values = call.Arguments.Select(a => Eval(a, scope)).ToList();
                foreach (var value in values)
                {
                    if (value.Type == ExprType.List)
                    {
                        throw new ExprException(ReasonCodes.TypeMismatch);
                    }

                    builder.Append(value.ToCanonicalString());
                    if (builder.Length > ExpressionLimits.MaxTextLength)
                    {
                        throw new ExprException(ReasonCodes.TextTooLong);
                    }
                }

                return ExprValue.FromText(builder.ToString());
            }

            case "days":
            {
                var first = Eval(call.Arguments[0], scope);
                var second = Eval(call.Arguments[1], scope);
                var days = IsoDates.DaysBetween(AsDate(first), AsDate(second));
                return DecimalMath.TryMake(new BigInteger(days), 0, out var daysNumber) ? ExprValue.FromNumber(daysNumber) : throw new ExprException(ReasonCodes.Overflow);
            }

            case "date":
                return ExprValue.FromDate(AsDate(Eval(call.Arguments[0], scope)));
        }

        var args = call.Arguments.Select(a => Eval(a, scope)).ToList();
        var numbers = args.Select(Number).ToList();
        switch (call.Function)
        {
            case "abs":
                return ExprValue.FromNumber(Math.Abs(numbers[0]));
            case "round":
            {
                var digits = numbers[1];
                if (digits != Math.Truncate(digits) || digits < 0 || digits > 10)
                {
                    throw new ExprException(ReasonCodes.InvalidArgument);
                }

                return ExprValue.FromNumber(DecimalMath.Round(numbers[0], (int)digits));
            }

            case "min":
                return ExprValue.FromNumber(numbers.Min());
            case "max":
                return ExprValue.FromNumber(numbers.Max());
            default:
                throw new ExprException(ReasonCodes.UnknownFunction, call.Function);
        }
    }

    /// <summary>Reads a resolved binding as a value.</summary>
    /// <param name="reference">The reference text.</param>
    /// <returns>The value.</returns>
    /// <remarks>Steps: an absent binding is MissingValue; a binding that failed carries its code; a list over 10,000 rows is ListTooLarge; a text over 65,536 characters is TextTooLong.</remarks>
    private ExprValue ReadBinding(string reference)
    {
        if (!_bindings.TryGetValue(reference, out var binding))
        {
            throw new ExprException(ReasonCodes.MissingValue, "{{" + reference + "}}");
        }

        if (binding.ErrorCode is not null)
        {
            throw new ExprException(binding.ErrorCode, "{{" + reference + "}}");
        }

        var value = binding.Value ?? throw new ExprException(ReasonCodes.MissingValue, "{{" + reference + "}}");
        if (value.Type == ExprType.List && value.Rows!.Count > ExpressionLimits.MaxListRows)
        {
            throw new ExprException(ReasonCodes.ListTooLarge);
        }

        if (value.Type == ExprType.Text && value.TextValue!.Length > ExpressionLimits.MaxTextLength)
        {
            throw new ExprException(ReasonCodes.TextTooLong);
        }

        return value;
    }

    /// <summary>Requires a number.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The number.</returns>
    private static decimal Number(ExprValue value) =>
        value.Type == ExprType.Number ? value.NumberValue : throw new ExprException(ReasonCodes.TypeMismatch);

    /// <summary>Reads a date argument: a date value, or text in an accepted ISO 8601 form.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The instant in UTC.</returns>
    /// <remarks>Steps: a date is returned as is; text is parsed strictly (InvalidDate when it is not a date); any other type is TypeMismatch.</remarks>
    private static DateTime AsDate(ExprValue value)
    {
        if (value.Type == ExprType.Date)
        {
            return value.DateValue;
        }

        if (value.Type != ExprType.Text)
        {
            throw new ExprException(ReasonCodes.TypeMismatch);
        }

        return IsoDates.TryParse(value.TextValue!, out var parsed) ? parsed : throw new ExprException(ReasonCodes.InvalidDate);
    }
}
