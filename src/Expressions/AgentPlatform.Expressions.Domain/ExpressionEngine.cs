// File: ExpressionEngine.cs
// The public face of the expression engine: split a step's text into lines, parse and check it (Parse / Validate: per-line name, inferred output type and
// error), find the binding references it uses, and evaluate it against already-resolved bindings (Evaluate). PURE and deterministic: no clock, no I/O, no
// reflection, no dynamic code, no logging. A failure is a typed result naming the line, the column, a reason code, a plain message and (when obvious) a suggestion;
// it never throws for bad input. The grammar, types, limits, message wording, suggestion rule and the order in which errors are found are specified in
// src/Expressions/GRAMMAR.md, and the shared test vectors in src/Expressions/test-vectors/expression-vectors.json pin them for both this engine and the
// TypeScript port in Workflow Studio.
//
// A binding is a VALUE: the Runner resolves each {{reference}} before evaluation and hands the engine its value keyed by the reference text. The engine never
// scans a binding's text for expression syntax, so data that looks like an expression stays plain text. Messages name lines, columns and authored names only,
// never a bound value.

using System.Numerics;

namespace AgentPlatform.Expressions.Domain;

/// <summary>A failure of a Calculate step: the line, the name of the value being defined (when known), a stable reason code, a plain message without values, the column and a suggestion.</summary>
/// <param name="Line">The 1-based physical line number in the step's text.</param>
/// <param name="Name">The line's name, or null when it could not be read.</param>
/// <param name="Code">The reason code (see <see cref="ReasonCodes"/>).</param>
/// <param name="Message">A plain sentence "Line n: reason." plus the suggestion when there is one; never contains a value.</param>
/// <param name="Column">The 1-based column in the physical line the failure points at (UTF-16 units).</param>
/// <param name="Suggestion">A "Did you mean ...?" or "Use ..." sentence, or null; it is also the last sentence of <paramref name="Message"/>.</param>
public sealed record ExpressionFailure(int Line, string? Name, string Code, string Message, int Column = 1, string? Suggestion = null);

/// <summary>The static check of one line.</summary>
/// <param name="Line">The 1-based physical line number.</param>
/// <param name="Name">The name the line defines, or null when unreadable.</param>
/// <param name="OutputType">The type the line produces when it is known before a run (Any when only a run can tell); null when the line has an error.</param>
/// <param name="Error">The first error on the line (with its column and suggestion), or null.</param>
public sealed record LineDiagnostic(int Line, string? Name, ExprType? OutputType, ExpressionFailure? Error);

/// <summary>A parsed step that can be evaluated any number of times. Immutable.</summary>
public sealed class ExpressionProgram
{
    internal ExpressionProgram(IReadOnlyList<ProgramLine> lines) => Lines = lines;

    internal IReadOnlyList<ProgramLine> Lines { get; }

    /// <summary>The names the program defines, in order.</summary>
    public IReadOnlyList<string> Names => Lines.Select(l => l.Name).ToList();
}

internal sealed record ProgramLine(int LineNumber, string Name, Node Root, ExprType Type, int ExpressionOffset);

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
    /// 1. Collect the distinct binding references used anywhere in the (first 50 non-blank) lines, in order of first appearance; they are suggestion candidates.
    /// 2. Walk the lines in order, skipping blank ones (only spaces and tabs). The 51st non-blank line gets TooManyLines and the walk stops.
    /// 3. For each line: find the first =, check the name (InvalidName, DuplicateName), check the expression (empty is Syntax; over 2,000 characters is
    ///    ExpressionTooLong), tokenize the whole expression, count its new distinct references against the limit of 64 (TooManyReferences), then parse it against the names defined so far.
    /// 4. A line with an error still defines its name (type Any) so later lines do not report a second, cascading error.
    /// 5. When no line has an error, return the program.
    /// </remarks>
    public static ParseResult Parse(IReadOnlyList<string> lines)
    {
        var diagnostics = new List<LineDiagnostic>();
        var programLines = new List<ProgramLine>();
        var names = new Dictionary<string, ExprType>(StringComparer.Ordinal);
        var nameOrder = new List<string>();
        var references = CollectReferences(lines);
        var distinctReferences = new HashSet<string>(StringComparer.Ordinal);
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
            var firstColumn = FirstNonBlank(raw) + 1;
            if (++nonBlank > ExpressionLimits.MaxLines)
            {
                var tooMany = new ExprException(ReasonCodes.TooManyLines, body: "there are more than 50 lines; at most 50 are allowed", absoluteColumn: firstColumn);
                diagnostics.Add(new LineDiagnostic(lineNumber, null, null, Fail(lineNumber, null, tooMany, 0)));
                failed = true;
                break;
            }

            string? name = null;
            var expressionOffset = 0;
            try
            {
                var equals = raw.IndexOf('=');
                if (equals < 0)
                {
                    throw new ExprException(ReasonCodes.Syntax, body: "this line has no '='; write each line as name = expression", absoluteColumn: firstColumn);
                }

                var namePart = raw[..equals].Trim(' ', '\t');
                if (!IsValidName(namePart))
                {
                    throw new ExprException(
                        ReasonCodes.InvalidName,
                        body: IsNameShape(namePart)
                            ? $"'{namePart}' is a keyword or function name and cannot be used as a name"
                            : "the name before '=' is not valid; use 1 to 64 letters, digits or underscores, not starting with a digit",
                        absoluteColumn: firstColumn);
                }

                name = namePart;
                if (names.ContainsKey(name))
                {
                    var duplicate = name;
                    name = null;
                    throw new ExprException(ReasonCodes.DuplicateName, body: $"'{duplicate}' is already defined on an earlier line", absoluteColumn: firstColumn);
                }

                var rest = raw[(equals + 1)..];
                expressionOffset = equals + 1 + (rest.Length - rest.TrimStart(' ', '\t').Length);
                var expression = rest.Trim(' ', '\t');
                if (expression.Length == 0)
                {
                    throw new ExprException(ReasonCodes.Syntax, body: "there is nothing after '='; write the expression to calculate", absoluteColumn: equals + 1);
                }

                if (expression.Length > ExpressionLimits.MaxExpressionLength)
                {
                    throw new ExprException(ReasonCodes.ExpressionTooLong, body: "the expression is longer than 2000 characters", absoluteColumn: expressionOffset + 1);
                }

                var scope = new ParseScope { Names = names, NameOrder = nameOrder, References = references };
                var tokens = Lexer.Tokenize(expression);
                CheckReferenceLimit(tokens, distinctReferences, expressionOffset);
                var root = Parser.Parse(tokens, scope);
                names[name] = root.StaticType;
                nameOrder.Add(name);
                programLines.Add(new ProgramLine(lineNumber, name, root, root.StaticType, expressionOffset));
                diagnostics.Add(new LineDiagnostic(lineNumber, name, root.StaticType, null));
            }
            catch (ExprException ex)
            {
                failed = true;
                if (name is not null)
                {
                    names[name] = ExprType.Any;
                    nameOrder.Add(name);
                }

                diagnostics.Add(new LineDiagnostic(lineNumber, name ?? TryReadName(raw), null, Fail(lineNumber, name ?? TryReadName(raw), ex, expressionOffset)));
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
    /// <param name="cancellationToken">A host deadline or cancellation, checked every 1,024 work units; when it fires the evaluation fails with TimedOut at the running line (a cancellation the host wants to propagate is the host's to re-check).</param>
    /// <returns>The named values in line order, or the failure of the first line that fails.</returns>
    /// <remarks>
    /// Steps: evaluate the lines in order, each with the values of the earlier lines in scope; a line whose result is a list is refused (TypeMismatch);
    /// a failing line stops the evaluation with its line number, column and reason code (including TooMuchWork when the work budget of the whole evaluation is spent,
    /// and TimedOut when the token fires). The result is deterministic for the same inputs apart from the host's token.
    /// </remarks>
    public static EvaluationResult Evaluate(ExpressionProgram program, IReadOnlyDictionary<string, BindingValue> bindings, CancellationToken cancellationToken = default)
    {
        var evaluator = new Evaluator(bindings, cancellationToken);
        var values = new List<NamedValue>();
        var scope = new Dictionary<string, ExprValue>(StringComparer.Ordinal);
        foreach (var line in program.Lines)
        {
            try
            {
                var value = evaluator.Eval(line.Root, scope);
                if (value.Type == ExprType.List)
                {
                    throw line.Root is BindingNode
                        ? Evaluator.ListUsed(line.Root)
                        : new ExprException(ReasonCodes.TypeMismatch, body: "a line's result cannot be a list", position: line.Root.Pos);
                }

                if (value.Type == ExprType.Text && value.TextValue!.Length > ExpressionLimits.MaxTextLength)
                {
                    throw new ExprException(ReasonCodes.TextTooLong, body: "the text is longer than 65536 characters", position: line.Root.Pos);
                }

                scope[line.Name] = value;
                values.Add(new NamedValue(line.Name, value));
            }
            catch (ExprException ex)
            {
                return new EvaluationResult(Array.Empty<NamedValue>(), Fail(line.LineNumber, line.Name, ex, line.ExpressionOffset));
            }
            catch (OperationCanceledException)
            {
                return new EvaluationResult(Array.Empty<NamedValue>(), Fail(line.LineNumber, line.Name, new ExprException(ReasonCodes.TimedOut, body: "the calculation took too long and was stopped"), line.ExpressionOffset));
            }
        }

        return new EvaluationResult(values, null);
    }

    /// <summary>Collects the distinct binding references used in the first 50 non-blank lines, in order of first appearance.</summary>
    /// <param name="lines">The physical lines.</param>
    /// <returns>The references (suggestion candidates).</returns>
    private static IReadOnlyList<string> CollectReferences(IReadOnlyList<string> lines)
    {
        var references = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var counted = 0;
        foreach (var raw in lines)
        {
            if (IsBlank(raw))
            {
                continue;
            }

            if (++counted > ExpressionLimits.MaxLines)
            {
                break;
            }

            var equals = raw.IndexOf('=');
            if (equals < 0)
            {
                continue;
            }

            var expression = raw[(equals + 1)..].Trim(' ', '\t');
            if (expression.Length > ExpressionLimits.MaxExpressionLength)
            {
                continue;
            }

            foreach (var reference in Lexer.FindBindings(expression))
            {
                if (seen.Add(reference))
                {
                    references.Add(reference);
                }
            }
        }

        return references;
    }

    /// <summary>Counts a line's distinct binding references against the per-step limit (security review N1).</summary>
    /// <param name="tokens">The line's tokens.</param>
    /// <param name="distinct">The distinct reference texts seen so far in this step (case-sensitive, as written); updated here.</param>
    /// <param name="expressionOffset">The 0-based column of the expression in the physical line.</param>
    /// <remarks>
    /// Steps: for each binding token in text order, ignore a reference already seen; otherwise, when 64 are already counted, fail with TooManyReferences at that reference
    /// (its line, and the column of its opening braces); else remember it. Only references of lines that tokenized, within the first 50 non-blank lines, count; a reference past
    /// the limit is not remembered, so every later new reference fails the same way.
    /// </remarks>
    private static void CheckReferenceLimit(List<Token> tokens, HashSet<string> distinct, int expressionOffset)
    {
        foreach (var token in tokens)
        {
            if (token.Kind != TokenKind.Binding || distinct.Contains(token.Text))
            {
                continue;
            }

            if (distinct.Count >= ExpressionLimits.MaxReferences)
            {
                throw new ExprException(
                    ReasonCodes.TooManyReferences,
                    body: $"this step uses more than {ExpressionLimits.MaxReferences} different values from the run",
                    absoluteColumn: expressionOffset + token.Pos + 1);
            }

            distinct.Add(token.Text);
        }
    }

    /// <summary>The 0-based index of the first character that is not a space or tab.</summary>
    /// <param name="line">The line (not blank).</param>
    /// <returns>The index.</returns>
    private static int FirstNonBlank(string line)
    {
        var i = 0;
        while (i < line.Length && (line[i] == ' ' || line[i] == '\t'))
        {
            i++;
        }

        return i;
    }

    /// <summary>True when a line holds only spaces and tabs.</summary>
    /// <param name="line">The line.</param>
    /// <returns>True when blank.</returns>
    private static bool IsBlank(string line) => line.All(c => c == ' ' || c == '\t');

    /// <summary>True when <paramref name="name"/> is 1 to 64 ASCII letters, digits or underscores, not starting with a digit (whatever it is called).</summary>
    /// <param name="name">The name.</param>
    /// <returns>True when the shape is right.</returns>
    private static bool IsNameShape(string name) =>
        name.Length != 0 && name.Length <= ExpressionLimits.MaxNameLength && !char.IsAsciiDigit(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    /// <summary>True when <paramref name="name"/> has the right shape and is not a reserved word or function name.</summary>
    /// <param name="name">The name.</param>
    /// <returns>True when allowed.</returns>
    private static bool IsValidName(string name) => IsNameShape(name) && !Functions.IsReserved(name);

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

    /// <summary>Builds the failure for a line: its code, column and suggestion, and a message "Line n: reason." plus the suggestion, never a value.</summary>
    /// <param name="line">The line number.</param>
    /// <param name="name">The line name, or null.</param>
    /// <param name="ex">The controlled failure.</param>
    /// <param name="expressionOffset">The 0-based index of the expression's first character in the physical line.</param>
    /// <returns>The failure.</returns>
    /// <remarks>Steps: the column is the failure's absolute column when set, else the expression offset plus the failure's position plus 1 (the expression's first column when there is no position); the body is the specific wording or the code's fallback (with the authored detail); the message is "Line n: body." then a space and the suggestion when there is one.</remarks>
    private static ExpressionFailure Fail(int line, string? name, ExprException ex, int expressionOffset)
    {
        var column = ex.AbsoluteColumn > 0 ? ex.AbsoluteColumn : expressionOffset + Math.Max(ex.Position, 0) + 1;
        var body = ex.Body ?? (ReasonCodes.Describe(ex.Code) + (ex.Detail is null ? string.Empty : $" ('{ex.Detail}')"));
        var message = $"Line {line}: {body}." + (ex.Suggestion is null ? string.Empty : " " + ex.Suggestion);
        return new ExpressionFailure(line, name, ex.Code, message, column, ex.Suggestion);
    }
}

/// <summary>Evaluates a syntax tree against resolved bindings and earlier values.</summary>
internal sealed class Evaluator
{
    private readonly IReadOnlyDictionary<string, BindingValue> _bindings;
    private readonly CancellationToken _cancellation;
    private long _rowVisits;
    private long _work;
    private long _nextCancellationCheck = CancellationCheckEvery;
    private IReadOnlyDictionary<string, ExprValue>? _row;

    private const long CancellationCheckEvery = 1024;

    /// <summary>Creates an evaluator.</summary>
    /// <param name="bindings">The resolved bindings by reference text.</param>
    /// <param name="cancellation">The host's deadline or cancellation, checked every 1,024 work units.</param>
    public Evaluator(IReadOnlyDictionary<string, BindingValue> bindings, CancellationToken cancellation = default)
    {
        _bindings = bindings;
        _cancellation = cancellation;
    }

    /// <summary>The work units for a text operation over <paramref name="characters"/> characters: ceil(characters / 64).</summary>
    /// <param name="characters">The number of characters processed.</param>
    /// <returns>The units (0 for no characters).</returns>
    public static long TextUnits(int characters) => (characters + (ExpressionLimits.WorkTextChars - 1)) / ExpressionLimits.WorkTextChars;

    /// <summary>Charges work units against the evaluation's budget and honours the host's cancellation.</summary>
    /// <param name="units">The units to add (0 or more).</param>
    /// <param name="position">The 0-based position the failure points at, or -1 to let the node being evaluated supply its own.</param>
    /// <exception cref="ExprException">TooMuchWork when the evaluation's total passes 5,000,000 units.</exception>
    /// <exception cref="OperationCanceledException">When the host's token has fired (checked each time 1,024 more units have been charged).</exception>
    /// <remarks>Steps: add the units; past the budget raise TooMuchWork; when 1,024 units have passed since the last check, throw if the token is cancelled.</remarks>
    private void Charge(long units, int position = -1)
    {
        _work += units;
        if (_work > ExpressionLimits.MaxWorkUnits)
        {
            throw new ExprException(ReasonCodes.TooMuchWork, body: "the calculation would do more than 5000000 units of work", position: position);
        }

        if (_work >= _nextCancellationCheck)
        {
            _nextCancellationCheck = _work + CancellationCheckEvery;
            _cancellation.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Builds the failure for a list used where a single value is needed, with the list-specific suggestion when the list came straight from a binding.</summary>
    /// <param name="node">The node that produced the list.</param>
    /// <returns>The failure.</returns>
    public static ExprException ListUsed(Node node)
    {
        if (node is BindingNode binding)
        {
            var reference = "{{" + binding.Reference + "}}";
            return new ExprException(
                ReasonCodes.TypeMismatch,
                body: $"'{reference}' is a list, not a single value",
                suggestion: $"Use {reference}.Sum(r => r.Field) to add a field, {reference}.Count() to count rows, or {reference}[0].Field to read one row.",
                position: node.Pos);
        }

        return new ExprException(ReasonCodes.TypeMismatch, body: "a list cannot be used as a single value", position: node.Pos);
    }

    /// <summary>Evaluates one node, giving a failure without a position the position of the node.</summary>
    /// <param name="node">The node.</param>
    /// <param name="scope">The values of the earlier lines by name.</param>
    /// <returns>The value.</returns>
    /// <exception cref="ExprException">A runtime reason code.</exception>
    /// <remarks>Steps: charge one work unit for the node (inside the try, so a budget failure points at this node); evaluate it; a failure that has no position yet (the innermost node that failed is reached first) takes this node's position and is rethrown.</remarks>
    public ExprValue Eval(Node node, IReadOnlyDictionary<string, ExprValue> scope)
    {
        try
        {
            Charge(1);
            return EvalCore(node, scope);
        }
        catch (ExprException ex) when (ex.Position < 0)
        {
            throw ex.WithPosition(node.Pos);
        }
    }

    /// <summary>Evaluates one node.</summary>
    /// <param name="node">The node.</param>
    /// <param name="scope">The values of the earlier lines by name.</param>
    /// <returns>The value.</returns>
    /// <remarks>
    /// Steps: literals return themselves; a name reads the scope; a binding reads the resolved binding (missing is MissingValue, a list over the row limit is
    /// ListTooLarge); operands are evaluated left to right and type-checked afterwards, except and/or and the ternary, which short-circuit (only the chosen branch of
    /// a ternary or IF is evaluated); calls and methods evaluate their arguments and then apply the function. Recursion depth is bounded by the parser's nesting
    /// limit, because operator chains are flat and postfix chains are depth-counted.
    /// </remarks>
    private ExprValue EvalCore(Node node, IReadOnlyDictionary<string, ExprValue> scope)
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
            case RowFieldNode rowField:
                return ReadRowField(rowField.Field);
            case NegateNode negate:
            {
                var operand = Number(negate.Operand, Eval(negate.Operand, scope));
                return ExprValue.FromNumber(0m - operand);
            }

            case NotNode not:
                return ExprValue.FromBool(!Bool(not.Operand, Eval(not.Operand, scope)));
            case TernaryNode ternary:
            {
                var condition = Bool(ternary.Condition, Eval(ternary.Condition, scope));
                return Eval(condition ? ternary.Then : ternary.Else, scope);
            }

            case LogicNode logic:
                foreach (var operand in logic.Operands)
                {
                    if (Bool(operand, Eval(operand, scope)) != logic.IsAnd)
                    {
                        return ExprValue.FromBool(!logic.IsAnd);
                    }
                }

                return ExprValue.FromBool(logic.IsAnd);
            case CompareNode compare:
            {
                var left = Scalar(compare.Left, Eval(compare.Left, scope));
                var right = Scalar(compare.Right, Eval(compare.Right, scope));
                Charge(left.Type == ExprType.Text && right.Type == ExprType.Text ? TextUnits(left.TextValue!.Length + right.TextValue!.Length) : 0);
                var result = ValueComparer.Compare(left, right, compare.Operator);
                if (result.Ok)
                {
                    return ExprValue.FromBool(result.Value);
                }

                throw result.ErrorCode == ReasonCodes.TypeMismatch
                    ? new ExprException(ReasonCodes.TypeMismatch, body: $"cannot compare {ExprValue.TypeName(left.Type)} with {ExprValue.TypeName(right.Type)}")
                    : new ExprException(result.ErrorCode!);
            }

            case ArithmeticNode arithmetic:
                return EvalArithmetic(arithmetic, scope);
            case CallNode call:
                return EvalCall(call, scope);
            case MethodNode method:
                return EvalMethod(method, scope);
            case IndexFieldNode index:
                return EvalIndexField(index, scope);
            default:
                throw new ExprException(ReasonCodes.Syntax);
        }
    }

    /// <summary>Evaluates a flat chain of + - * / left to right with exact decimal arithmetic.</summary>
    /// <param name="node">The chain.</param>
    /// <param name="scope">The values of earlier lines.</param>
    /// <returns>The result.</returns>
    /// <remarks>Steps: evaluate the first operand; for each step evaluate the next operand, then require both to be numbers (TypeMismatch, pointing at the operand), refuse division by zero, compute exactly, and map a result that does not fit to Overflow (both pointing at the operator).</remarks>
    private ExprValue EvalArithmetic(ArithmeticNode node, IReadOnlyDictionary<string, ExprValue> scope)
    {
        var accumulator = Eval(node.First, scope);
        var accumulatorNode = node.First;
        foreach (var (op, operandNode, operatorPos) in node.Rest)
        {
            var right = Eval(operandNode, scope);
            var a = Number(accumulatorNode, accumulator);
            var b = Number(operandNode, right);
            Charge(op == '/' ? ExpressionLimits.DivisionWorkUnits : 1, operatorPos);
            decimal result;
            var ok = op switch
            {
                '+' => DecimalMath.TryAdd(a, b, out result),
                '-' => DecimalMath.TrySubtract(a, b, out result),
                '*' => DecimalMath.TryMultiply(a, b, out result),
                _ => b == 0m ? throw new ExprException(ReasonCodes.DivisionByZero, body: "cannot divide by zero", position: operatorPos) : DecimalMath.TryDivide(a, b, out result)
            };
            if (!ok)
            {
                throw new ExprException(ReasonCodes.Overflow, body: "the result is too large or too precise to hold exactly", position: operatorPos);
            }

            accumulator = ExprValue.FromNumber(result);
            accumulatorNode = operandNode;
        }

        return accumulator;
    }

    /// <summary>Evaluates a call to one of the built-in functions.</summary>
    /// <param name="call">The call.</param>
    /// <param name="scope">The values of earlier lines.</param>
    /// <returns>The result.</returns>
    /// <remarks>Steps: sum, avg and count evaluate their list (a list is required), count the rows read against the work limit and add exactly; join, string.Join, days and date have their own argument rules; the rest (abs, round, min, max) require number arguments.</remarks>
    private ExprValue EvalCall(CallNode call, IReadOnlyDictionary<string, ExprValue> scope)
    {
        switch (call.Function)
        {
            case "sum":
            case "avg":
            case "count":
            {
                var rows = ListRows(call.Arguments[0], Eval(call.Arguments[0], scope));
                if (call.Function == "count")
                {
                    return ExprValue.FromNumber(rows.Count);
                }

                var field = ((TextNode)call.Arguments[1]).Value;
                var total = 0m;
                foreach (var row in rows)
                {
                    CountRow();
                    Charge(1);
                    if (!row.TryGetValue(field, out var cell))
                    {
                        throw new ExprException(ReasonCodes.MissingValue, body: $"a row has no value for field '{field}'");
                    }

                    if (!DecimalMath.TryAdd(total, Number(call.Arguments[1], cell), out total))
                    {
                        throw new ExprException(ReasonCodes.Overflow, body: "the result is too large or too precise to hold exactly");
                    }
                }

                return call.Function == "sum" ? ExprValue.FromNumber(total) : Average(total, rows.Count);
            }

            case "join":
            {
                var values = call.Arguments.Select(a => (Node: a, Value: Eval(a, scope))).ToList();
                var builder = new System.Text.StringBuilder();
                foreach (var (node, value) in values)
                {
                    builder.Append(Scalar(node, value).ToCanonicalString());
                    CheckLength(builder);
                }

                Charge(TextUnits(builder.Length));
                return ExprValue.FromText(builder.ToString());
            }

            case "string.Join":
            {
                var values = call.Arguments.Select(a => (Node: a, Value: Eval(a, scope))).ToList();
                var separator = Text(values[0].Node, values[0].Value);
                var builder = new System.Text.StringBuilder();
                for (var i = 1; i < values.Count; i++)
                {
                    if (i > 1)
                    {
                        builder.Append(separator);
                    }

                    builder.Append(Scalar(values[i].Node, values[i].Value).ToCanonicalString());
                    CheckLength(builder);
                }

                Charge(TextUnits(builder.Length));
                return ExprValue.FromText(builder.ToString());
            }

            case "days":
            {
                var first = Eval(call.Arguments[0], scope);
                var second = Eval(call.Arguments[1], scope);
                Charge(DateTextUnits(first) + DateTextUnits(second));
                var days = IsoDates.DaysBetween(AsDate(call.Arguments[0], first), AsDate(call.Arguments[1], second));
                return DecimalMath.TryMake(new BigInteger(days), 0, out var daysNumber)
                    ? ExprValue.FromNumber(daysNumber)
                    : throw new ExprException(ReasonCodes.Overflow, body: "the result is too large or too precise to hold exactly");
            }

            case "date":
            {
                var argument = Eval(call.Arguments[0], scope);
                Charge(DateTextUnits(argument));
                return ExprValue.FromDate(AsDate(call.Arguments[0], argument));
            }
        }

        var args = call.Arguments.Select(a => (Node: a, Value: Eval(a, scope))).ToList();
        var numbers = args.Select(a => Number(a.Node, a.Value)).ToList();
        switch (call.Function)
        {
            case "abs":
                return ExprValue.FromNumber(Math.Abs(numbers[0]));
            case "round":
            {
                var digits = numbers[1];
                if (digits != Math.Truncate(digits) || digits < 0 || digits > 10)
                {
                    throw new ExprException(ReasonCodes.InvalidArgument, body: "the digits of round must be a whole number from 0 to 10", position: call.Arguments[1].Pos);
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

    /// <summary>Evaluates a method call: Count, Sum, Average, Any, All, ToUpper, ToLower, Trim or ToString.</summary>
    /// <param name="method">The method node.</param>
    /// <param name="scope">The values of earlier lines.</param>
    /// <returns>The result.</returns>
    /// <remarks>
    /// Steps: evaluate the receiver. Count needs a list. Sum, Average, Any and All need a list and run the lambda body once per row with that row bound to the
    /// parameter (each row read counts toward the row-read limit; Any and All stop at the first deciding row; Sum and Average need number results, Any and All
    /// yes/no results; Sum of no rows is 0, Average of no rows is EmptyList, Any of none is false, All of none is true). ToUpper, ToLower and Trim need text and map
    /// ASCII letters only (Trim removes space, tab, CR, LF). ToString() gives the canonical text; ToString(format) needs a number with a numeric format or a date with
    /// yyyy-MM-dd. A receiver of the wrong type is TypeMismatch.
    /// </remarks>
    private ExprValue EvalMethod(MethodNode method, IReadOnlyDictionary<string, ExprValue> scope)
    {
        var receiver = Eval(method.Receiver, scope);
        switch (method.Method)
        {
            case "Count":
                return ExprValue.FromNumber(ListRows(method.Receiver, receiver).Count);
            case "Sum":
            case "Average":
            case "Any":
            case "All":
                return EvalLambdaMethod(method, ListRows(method.Receiver, receiver), scope);
            case "ToUpper":
                return ExprValue.FromText(TextFormats.ToUpperAscii(ChargedText(method.Receiver, receiver)));
            case "ToLower":
                return ExprValue.FromText(TextFormats.ToLowerAscii(ChargedText(method.Receiver, receiver)));
            case "Trim":
                return ExprValue.FromText(TextFormats.TrimAscii(ChargedText(method.Receiver, receiver)));
            case "ToString":
            {
                var value = Scalar(method.Receiver, receiver);
                if (method.Arguments.Count == 0)
                {
                    var canonical = value.ToCanonicalString();
                    Charge(TextUnits(canonical.Length));
                    return ExprValue.FromText(canonical);
                }

                var formatNode = (TextNode)method.Arguments[0];
                TextFormats.TryParse(formatNode.Value, out var isDate, out var numeric);
                if (value.Type != ExprType.Number && value.Type != ExprType.Date)
                {
                    throw new ExprException(ReasonCodes.TypeMismatch, body: $"ToString with a format needs a number or a date but found {ExprValue.TypeName(value.Type)}", position: method.Receiver.Pos);
                }

                if (isDate)
                {
                    Charge(1);
                    return value.Type == ExprType.Date
                        ? ExprValue.FromText(TextFormats.FormatDate(value.DateValue))
                        : throw new ExprException(ReasonCodes.InvalidFormat, body: "the format yyyy-MM-dd is for dates but the value is a number", position: formatNode.Pos);
                }

                Charge(1);
                return value.Type == ExprType.Number
                    ? ExprValue.FromText(TextFormats.FormatNumber(value.NumberValue, numeric!))
                    : throw new ExprException(ReasonCodes.InvalidFormat, body: "a numeric format needs a number but the value is a date", position: formatNode.Pos);
            }

            default:
                throw new ExprException(ReasonCodes.UnknownMethod, method.Method);
        }
    }

    /// <summary>Runs Sum, Average, Any or All over the rows of a list.</summary>
    /// <param name="method">The method node (its LambdaBody is the per-row expression).</param>
    /// <param name="rows">The rows.</param>
    /// <param name="scope">The values of earlier lines (readable inside the body as plain names).</param>
    /// <returns>The result.</returns>
    /// <remarks>Steps: for each row count one row read (TooMuchWork past 1,000,000), bind the row, evaluate the body, then add (Sum, Average) or test (Any, All); the row binding is always cleared afterwards.</remarks>
    private ExprValue EvalLambdaMethod(MethodNode method, IReadOnlyList<IReadOnlyDictionary<string, ExprValue>> rows, IReadOnlyDictionary<string, ExprValue> scope)
    {
        var body = method.LambdaBody!;
        var total = 0m;
        var previous = _row;
        try
        {
            foreach (var row in rows)
            {
                CountRow();
                Charge(1);
                _row = row;
                var value = Eval(body, scope);
                switch (method.Method)
                {
                    case "Sum":
                    case "Average":
                        if (!DecimalMath.TryAdd(total, Number(body, value), out total))
                        {
                            throw new ExprException(ReasonCodes.Overflow, body: "the result is too large or too precise to hold exactly");
                        }

                        break;
                    case "Any":
                        if (Bool(body, value))
                        {
                            return ExprValue.FromBool(true);
                        }

                        break;
                    default:
                        if (!Bool(body, value))
                        {
                            return ExprValue.FromBool(false);
                        }

                        break;
                }
            }
        }
        finally
        {
            _row = previous;
        }

        return method.Method switch
        {
            "Sum" => ExprValue.FromNumber(total),
            "Average" => Average(total, rows.Count),
            "Any" => ExprValue.FromBool(false),
            _ => ExprValue.FromBool(true)
        };
    }

    /// <summary>Reads list[n].Field.</summary>
    /// <param name="node">The node.</param>
    /// <param name="scope">The values of earlier lines.</param>
    /// <returns>The field value.</returns>
    /// <remarks>Steps: the receiver must be a list; an index past the last row is IndexOutOfRange; a row without the field is MissingValue.</remarks>
    private ExprValue EvalIndexField(IndexFieldNode node, IReadOnlyDictionary<string, ExprValue> scope)
    {
        var rows = ListRows(node.List, Eval(node.List, scope));
        if (node.Index >= rows.Count)
        {
            throw new ExprException(ReasonCodes.IndexOutOfRange, body: $"the list has no row at index {node.Index}");
        }

        return rows[node.Index].TryGetValue(node.Field, out var cell)
            ? cell
            : throw new ExprException(ReasonCodes.MissingValue, body: $"row {node.Index} has no value for field '{node.Field}'");
    }

    /// <summary>Reads a field of the current lambda row.</summary>
    /// <param name="field">The field name.</param>
    /// <returns>The value.</returns>
    private ExprValue ReadRowField(string field) =>
        _row is not null && _row.TryGetValue(field, out var cell)
            ? cell
            : throw new ExprException(ReasonCodes.MissingValue, body: $"a row has no value for field '{field}'");

    /// <summary>Requires text and charges the text operation that is about to read it.</summary>
    /// <param name="node">The node that produced the value.</param>
    /// <param name="value">The value.</param>
    /// <returns>The text.</returns>
    /// <remarks>Steps: require text (TypeMismatch otherwise); charge ceil(length / 64) work units.</remarks>
    private string ChargedText(Node node, ExprValue value)
    {
        var text = Text(node, value);
        Charge(TextUnits(text.Length));
        return text;
    }

    /// <summary>The work units for reading a date argument: the text units of its text, or 0 when it is already a date.</summary>
    /// <param name="value">The argument value.</param>
    /// <returns>The units.</returns>
    private static long DateTextUnits(ExprValue value) => value.Type == ExprType.Text ? TextUnits(value.TextValue!.Length) : 0;

    /// <summary>Counts one list row read against the row limit (the separate work budget is charged by the caller).</summary>
    /// <remarks>Steps: add one; past 1,000,000 in one evaluation the failure is TooMuchWork.</remarks>
    private void CountRow()
    {
        if (++_rowVisits > ExpressionLimits.MaxRowVisits)
        {
            throw new ExprException(ReasonCodes.TooMuchWork, body: "more than 1000000 list rows would be read");
        }
    }

    /// <summary>The average of a total over a row count.</summary>
    /// <param name="total">The sum.</param>
    /// <param name="count">The number of rows.</param>
    /// <returns>The average (EmptyList when there are no rows).</returns>
    private static ExprValue Average(decimal total, int count)
    {
        if (count == 0)
        {
            throw new ExprException(ReasonCodes.EmptyList, body: "cannot average a list with no rows");
        }

        return DecimalMath.TryDivide(total, count, out var average)
            ? ExprValue.FromNumber(average)
            : throw new ExprException(ReasonCodes.Overflow, body: "the result is too large or too precise to hold exactly");
    }

    /// <summary>Refuses text longer than the text limit.</summary>
    /// <param name="builder">The text so far.</param>
    private static void CheckLength(System.Text.StringBuilder builder)
    {
        if (builder.Length > ExpressionLimits.MaxTextLength)
        {
            throw new ExprException(ReasonCodes.TextTooLong, body: "the text is longer than 65536 characters");
        }
    }

    /// <summary>Reads a resolved binding as a value.</summary>
    /// <param name="reference">The reference text.</param>
    /// <returns>The value.</returns>
    /// <remarks>Steps: an absent binding is MissingValue; a binding that failed carries its code; a list over 10,000 rows is ListTooLarge; a text over 65,536 characters is TextTooLong.</remarks>
    private ExprValue ReadBinding(string reference)
    {
        var shown = "{{" + reference + "}}";
        if (!_bindings.TryGetValue(reference, out var binding))
        {
            throw new ExprException(ReasonCodes.MissingValue, shown, $"'{shown}' has no value");
        }

        if (binding.ErrorCode is not null)
        {
            throw new ExprException(binding.ErrorCode, shown, $"{ReasonCodes.Describe(binding.ErrorCode)} (in '{shown}')");
        }

        var value = binding.Value ?? throw new ExprException(ReasonCodes.MissingValue, shown, $"'{shown}' has no value");
        if (value.Type == ExprType.List && value.Rows!.Count > ExpressionLimits.MaxListRows)
        {
            throw new ExprException(ReasonCodes.ListTooLarge, body: "the list has more than 10000 rows");
        }

        if (value.Type == ExprType.Text && value.TextValue!.Length > ExpressionLimits.MaxTextLength)
        {
            throw new ExprException(ReasonCodes.TextTooLong, body: "the text is longer than 65536 characters");
        }

        return value;
    }

    /// <summary>Requires a single value (not a list).</summary>
    /// <param name="node">The node that produced the value.</param>
    /// <param name="value">The value.</param>
    /// <returns>The value.</returns>
    private static ExprValue Scalar(Node node, ExprValue value) => value.Type == ExprType.List ? throw ListUsed(node) : value;

    /// <summary>Requires a number.</summary>
    /// <param name="node">The node that produced the value (its position is the failure's position).</param>
    /// <param name="value">The value.</param>
    /// <returns>The number.</returns>
    private static decimal Number(Node node, ExprValue value) =>
        Scalar(node, value).Type == ExprType.Number
            ? value.NumberValue
            : throw new ExprException(ReasonCodes.TypeMismatch, body: $"expected a number but found {ExprValue.TypeName(value.Type)}", position: node.Pos);

    /// <summary>Requires text.</summary>
    /// <param name="node">The node that produced the value.</param>
    /// <param name="value">The value.</param>
    /// <returns>The text.</returns>
    private static string Text(Node node, ExprValue value) =>
        Scalar(node, value).Type == ExprType.Text
            ? value.TextValue!
            : throw new ExprException(ReasonCodes.TypeMismatch, body: $"expected text but found {ExprValue.TypeName(value.Type)}", position: node.Pos);

    /// <summary>Requires a yes/no value.</summary>
    /// <param name="node">The node that produced the value.</param>
    /// <param name="value">The value.</param>
    /// <returns>The boolean.</returns>
    private static bool Bool(Node node, ExprValue value) =>
        Scalar(node, value).Type == ExprType.Bool
            ? value.BoolValue
            : throw new ExprException(ReasonCodes.TypeMismatch, body: $"expected true or false but found {ExprValue.TypeName(value.Type)}", position: node.Pos);

    /// <summary>Requires a list.</summary>
    /// <param name="node">The node that produced the value.</param>
    /// <param name="value">The value.</param>
    /// <returns>The rows.</returns>
    private static IReadOnlyList<IReadOnlyDictionary<string, ExprValue>> ListRows(Node node, ExprValue value) =>
        value.Type == ExprType.List
            ? value.Rows!
            : throw new ExprException(ReasonCodes.TypeMismatch, body: $"expected a list but found {ExprValue.TypeName(value.Type)}", position: node.Pos);

    /// <summary>Reads a date argument: a date value, or text in an accepted ISO 8601 form.</summary>
    /// <param name="node">The node that produced the value.</param>
    /// <param name="value">The value.</param>
    /// <returns>The instant in UTC.</returns>
    /// <remarks>Steps: a date is returned as is; text is parsed strictly (InvalidDate when it is not a date); any other type is TypeMismatch.</remarks>
    private static DateTime AsDate(Node node, ExprValue value)
    {
        if (value.Type == ExprType.Date)
        {
            return value.DateValue;
        }

        if (Scalar(node, value).Type != ExprType.Text)
        {
            throw new ExprException(ReasonCodes.TypeMismatch, body: $"expected a date or ISO date text but found {ExprValue.TypeName(value.Type)}", position: node.Pos);
        }

        return IsoDates.TryParse(value.TextValue!, out var parsed)
            ? parsed
            : throw new ExprException(ReasonCodes.InvalidDate, body: "the text is not a valid ISO 8601 date; use yyyy-MM-dd or yyyy-MM-ddTHH:mm:ssZ", position: node.Pos);
    }
}
