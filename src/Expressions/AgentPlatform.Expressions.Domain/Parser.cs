// File: Parser.cs
// The recursive-descent parser of the expression engine and the syntax tree it builds. The grammar and precedence are in GRAMMAR.md. Recursion is guarded by an
// explicit nesting counter (maximum 32 brackets, calls, ternaries, lambdas, method links and prefix operators), so no input can overflow the thread stack. Chains of
// binary operators (+ -, * /, and/&&, or/||) are held flat and parsed in loops, so a long chain adds no depth. The parser resolves names against earlier lines and
// checks function, method and argument rules, enforces the lambda rules (one simple expression over r.Field, no nesting, no aggregates inside), and infers the static
// type of each expression where that is known before a run (a lone binding is Any). Every node records the position of the token a failure should point at.
// It only ever builds a tree of known node kinds: there is no reflection, no dynamic dispatch and no user code.

namespace AgentPlatform.Expressions.Domain;

/// <summary>A node of the syntax tree.</summary>
internal abstract class Node
{
    /// <summary>The type known before a run (Any when only a run can tell).</summary>
    public ExprType StaticType { get; init; }

    /// <summary>The 0-based position in the expression that failures of this node point at (see GRAMMAR.md, column rules).</summary>
    public int Pos { get; init; }
}

/// <summary>A number literal.</summary>
internal sealed class NumberNode : Node
{
    public decimal Value { get; init; }
}

/// <summary>A text literal (a value; never re-parsed).</summary>
internal sealed class TextNode : Node
{
    public string Value { get; init; } = string.Empty;
}

/// <summary>true or false.</summary>
internal sealed class BoolNode : Node
{
    public bool Value { get; init; }
}

/// <summary>A binding reference, such as nodes.fetch.output.total.</summary>
internal sealed class BindingNode : Node
{
    public string Reference { get; init; } = string.Empty;
}

/// <summary>A reference to an earlier line's name.</summary>
internal sealed class NameNode : Node
{
    public string Name { get; init; } = string.Empty;
}

/// <summary>A call to a built-in function.</summary>
internal sealed class CallNode : Node
{
    public string Function { get; init; } = string.Empty;

    public IReadOnlyList<Node> Arguments { get; init; } = Array.Empty<Node>();
}

/// <summary>A call of one of the closed set of methods: receiver.Method(args), with an optional lambda body for Sum, Average, Any and All.</summary>
internal sealed class MethodNode : Node
{
    public Node Receiver { get; init; } = null!;

    public string Method { get; init; } = string.Empty;

    public IReadOnlyList<Node> Arguments { get; init; } = Array.Empty<Node>();

    /// <summary>The lambda body (an expression over r.Field), or null when the method takes no lambda.</summary>
    public Node? LambdaBody { get; init; }
}

/// <summary>A field of the current row inside a lambda body: r.Field.</summary>
internal sealed class RowFieldNode : Node
{
    public string Field { get; init; } = string.Empty;
}

/// <summary>One field of one row of a list: list[0].Field.</summary>
internal sealed class IndexFieldNode : Node
{
    public Node List { get; init; } = null!;

    public int Index { get; init; }

    public string Field { get; init; } = string.Empty;
}

/// <summary>cond ? a : b, or IF(cond, a, b): only the chosen branch is evaluated.</summary>
internal sealed class TernaryNode : Node
{
    public Node Condition { get; init; } = null!;

    public Node Then { get; init; } = null!;

    public Node Else { get; init; } = null!;
}

/// <summary>Prefix minus.</summary>
internal sealed class NegateNode : Node
{
    public Node Operand { get; init; } = null!;
}

/// <summary>Prefix not.</summary>
internal sealed class NotNode : Node
{
    public Node Operand { get; init; } = null!;
}

/// <summary>A flat chain of + - or * / operations, evaluated left to right.</summary>
internal sealed class ArithmeticNode : Node
{
    public Node First { get; init; } = null!;

    public IReadOnlyList<(char Operator, Node Operand, int OperatorPos)> Rest { get; init; } = Array.Empty<(char, Node, int)>();
}

/// <summary>A flat chain joined by and, or by or (never mixed in one node).</summary>
internal sealed class LogicNode : Node
{
    public bool IsAnd { get; init; }

    public IReadOnlyList<Node> Operands { get; init; } = Array.Empty<Node>();
}

/// <summary>One comparison.</summary>
internal sealed class CompareNode : Node
{
    public Node Left { get; init; } = null!;

    public CompareOp Operator { get; init; }

    public Node Right { get; init; } = null!;
}

/// <summary>The names, earlier-line names and binding references the parser may suggest and check against.</summary>
internal sealed class ParseScope
{
    /// <summary>The names defined by earlier lines, with their static types.</summary>
    public IReadOnlyDictionary<string, ExprType> Names { get; init; } = new Dictionary<string, ExprType>();

    /// <summary>The same names in definition order (suggestion candidates).</summary>
    public IReadOnlyList<string> NameOrder { get; init; } = Array.Empty<string>();

    /// <summary>The distinct binding references used anywhere in the step, in order of first appearance (suggestion candidates).</summary>
    public IReadOnlyList<string> References { get; init; } = Array.Empty<string>();
}

/// <summary>The built-in functions and their rules.</summary>
internal static class Functions
{
    /// <summary>The function names and their result types.</summary>
    public static readonly IReadOnlyDictionary<string, ExprType> ResultTypes = new Dictionary<string, ExprType>(StringComparer.Ordinal)
    {
        ["abs"] = ExprType.Number, ["round"] = ExprType.Number, ["min"] = ExprType.Number, ["max"] = ExprType.Number,
        ["sum"] = ExprType.Number, ["count"] = ExprType.Number, ["avg"] = ExprType.Number, ["days"] = ExprType.Number,
        ["join"] = ExprType.Text, ["date"] = ExprType.Date, ["if"] = ExprType.Any, ["string.Join"] = ExprType.Text
    };

    /// <summary>The functions in the fixed order used for suggestions.</summary>
    public static readonly IReadOnlyList<string> Catalog = new[] { "abs", "round", "min", "max", "sum", "count", "avg", "join", "days", "date", "if" };

    /// <summary>The Excel-style set, accepted in any letter case.</summary>
    public static readonly IReadOnlySet<string> ExcelSet = new HashSet<string>(StringComparer.Ordinal) { "if", "round", "abs", "min", "max", "sum" };

    /// <summary>The closed set of methods, in the fixed order used for suggestions.</summary>
    public static readonly IReadOnlyList<string> Methods = new[] { "Sum", "Count", "Average", "Any", "All", "ToUpper", "ToLower", "Trim", "ToString" };

    /// <summary>The Math members and the plain function each is an alias of, in suggestion order.</summary>
    public static readonly IReadOnlyList<(string Member, string Function)> MathMembers = new[] { ("Abs", "abs"), ("Round", "round"), ("Min", "min"), ("Max", "max") };

    /// <summary>Words that cannot be names: keywords, Math, string, function names, and the Excel set in any letter case.</summary>
    /// <param name="word">The word.</param>
    /// <returns>True when reserved.</returns>
    public static bool IsReserved(string word) =>
        word is "and" or "or" or "not" or "true" or "false" or "Math" or "string" || ResultTypes.ContainsKey(word) || ExcelSet.Contains(Suggestions.Lower(word));

    /// <summary>Resolves a written function name to its plain function: exact for the plain names, any letter case for the Excel set.</summary>
    /// <param name="word">The identifier as written.</param>
    /// <returns>The plain function name, or null when there is no such function.</returns>
    public static string? Resolve(string word)
    {
        if (word != "string.Join" && ResultTypes.ContainsKey(word))
        {
            return word;
        }

        var lower = Suggestions.Lower(word);
        return ExcelSet.Contains(lower) ? lower : null;
    }

    /// <summary>True when the argument count is allowed for the function.</summary>
    /// <param name="function">The function name.</param>
    /// <param name="count">The number of arguments.</param>
    /// <returns>True when allowed.</returns>
    public static bool ArityOk(string function, int count) => function switch
    {
        "abs" or "count" or "date" => count == 1,
        "round" or "sum" or "avg" or "days" => count == 2,
        "if" => count == 3,
        "min" or "max" => count >= 2 && count <= 50,
        "join" => count >= 1 && count <= 50,
        "string.Join" => count >= 2 && count <= 51,
        _ => false
    };

    /// <summary>The wording of the allowed argument count, for messages.</summary>
    /// <param name="function">The function name.</param>
    /// <returns>For example "2 arguments".</returns>
    public static string ArityText(string function) => function switch
    {
        "abs" or "count" or "date" => "1 argument",
        "round" or "sum" or "avg" or "days" => "2 arguments",
        "if" => "3 arguments",
        "min" or "max" => "2 to 50 arguments",
        "join" => "1 to 50 arguments",
        _ => "2 to 51 arguments"
    };
}

/// <summary>Parses one tokenized expression into a tree.</summary>
internal sealed class Parser
{
    private readonly List<Token> _tokens;
    private readonly ParseScope _scope;
    private int _position;
    private int _depth;
    private string? _lambdaParam;

    private Parser(List<Token> tokens, ParseScope scope)
    {
        _tokens = tokens;
        _scope = scope;
    }

    /// <summary>Parses an expression.</summary>
    /// <param name="tokens">The tokens, ending with End.</param>
    /// <param name="scope">The names defined by earlier lines and the references used in the step.</param>
    /// <returns>The root node.</returns>
    /// <exception cref="ExprException">Syntax, TooDeep, UnknownName, UnknownFunction, UnknownMethod, InvalidLambda, InvalidFormat, WrongArguments or NumberOutOfRange.</exception>
    /// <remarks>Steps: parse a ternary-level expression; require the End token (anything left over is Syntax).</remarks>
    public static Node Parse(List<Token> tokens, ParseScope scope)
    {
        var parser = new Parser(tokens, scope);
        var root = parser.ParseTernary();
        if (parser.Current.Kind != TokenKind.End)
        {
            throw parser.Unexpected(parser.Current, "the end of the expression");
        }

        return root;
    }

    /// <summary>The token being looked at.</summary>
    private Token Current => _tokens[_position];

    /// <summary>The token after the current one (End when there is none).</summary>
    private Token Next => _position + 1 < _tokens.Count ? _tokens[_position + 1] : _tokens[^1];

    /// <summary>Counts one more level of nesting and refuses the 33rd.</summary>
    /// <remarks>Steps: add one to the depth counter; when it passes the limit throw TooDeep, so recursion is bounded without relying on the thread stack.</remarks>
    private void Enter()
    {
        if (++_depth > ExpressionLimits.MaxDepth)
        {
            throw new ExprException(ReasonCodes.TooDeep, body: "the expression is nested more than 32 levels deep", position: Current.Pos);
        }
    }

    /// <summary>True when the current token is the identifier <paramref name="word"/> (used for the keywords and, or, not).</summary>
    /// <param name="word">The keyword.</param>
    /// <returns>True when it matches.</returns>
    private bool IsWord(string word) => Current.Kind == TokenKind.Identifier && Current.Text == word;

    /// <summary>Describes a token for a message.</summary>
    /// <param name="token">The token.</param>
    /// <returns>For example 'abc', the number '12', a text value, the end of the expression.</returns>
    private static string TokenName(Token token) => token.Kind switch
    {
        TokenKind.End => "the end of the expression",
        TokenKind.Number => $"the number '{token.Text}'",
        TokenKind.Text => "a text value",
        TokenKind.Binding => "a {{...}} value",
        _ => $"'{token.Text}'"
    };

    /// <summary>Builds the Syntax failure "expected X but found Y" for a token.</summary>
    /// <param name="found">The token found.</param>
    /// <param name="expected">What was expected.</param>
    /// <returns>The failure.</returns>
    private ExprException Unexpected(Token found, string expected) => new(
        ReasonCodes.Syntax,
        body: $"expected {expected} but found {TokenName(found)}",
        suggestion: found.Kind == TokenKind.Arrow ? "Use => only inside Sum, Average, Any or All, for example rows.Sum(r => r.Price)." : null,
        position: found.Pos);

    /// <summary>Parses <c>or [ "?" ternary ":" ternary ]</c> (right associative, lowest precedence).</summary>
    /// <returns>The node.</returns>
    /// <remarks>Steps: parse the condition (an or-expression); without a question mark return it; otherwise enter one level of nesting, parse the then-branch, require the colon, parse the else-branch (itself a ternary, so a chain nests to the right and each link counts a level), leave the level.</remarks>
    private Node ParseTernary()
    {
        var condition = ParseOr();
        if (Current.Kind != TokenKind.Question)
        {
            return condition;
        }

        var question = Current.Pos;
        _position++;
        Enter();
        var then = ParseTernary();
        if (Current.Kind != TokenKind.Colon)
        {
            throw Unexpected(Current, "':' to finish 'condition ? a : b'");
        }

        _position++;
        var otherwise = ParseTernary();
        _depth--;
        return new TernaryNode { Condition = condition, Then = then, Else = otherwise, Pos = question, StaticType = Unify(then.StaticType, otherwise.StaticType) };
    }

    /// <summary>The static type of a two-way choice: the common type when both branches agree and are known, otherwise Any.</summary>
    /// <param name="a">The first branch type.</param>
    /// <param name="b">The second branch type.</param>
    /// <returns>The type.</returns>
    private static ExprType Unify(ExprType a, ExprType b) => a == b && a != ExprType.Any ? a : ExprType.Any;

    /// <summary>Parses <c>and { ("or" | "||") and }</c>.</summary>
    /// <returns>The node (a flat logic node when there is more than one operand).</returns>
    /// <remarks>Steps: parse the first and-expression; while the next token is or / ||, parse another; return a flat chain.</remarks>
    private Node ParseOr()
    {
        var first = ParseAnd();
        if (!(IsWord("or") || Current.Kind == TokenKind.OrOr))
        {
            return first;
        }

        var operands = new List<Node> { first };
        while (IsWord("or") || Current.Kind == TokenKind.OrOr)
        {
            _position++;
            operands.Add(ParseAnd());
        }

        return new LogicNode { IsAnd = false, Operands = operands, Pos = first.Pos, StaticType = ExprType.Bool };
    }

    /// <summary>Parses <c>not { ("and" | "&amp;&amp;") not }</c>.</summary>
    /// <returns>The node (a flat logic node when there is more than one operand).</returns>
    /// <remarks>Steps: parse the first not-expression; while the next token is and / &amp;&amp;, parse another; return a flat chain.</remarks>
    private Node ParseAnd()
    {
        var first = ParseNot();
        if (!(IsWord("and") || Current.Kind == TokenKind.AndAnd))
        {
            return first;
        }

        var operands = new List<Node> { first };
        while (IsWord("and") || Current.Kind == TokenKind.AndAnd)
        {
            _position++;
            operands.Add(ParseNot());
        }

        return new LogicNode { IsAnd = true, Operands = operands, Pos = first.Pos, StaticType = ExprType.Bool };
    }

    /// <summary>Parses <c>("not" | "!") not | comparison</c>.</summary>
    /// <returns>The node.</returns>
    /// <remarks>Steps: for the word not or a bang, enter one level of nesting, parse the operand and leave the level; otherwise parse a comparison.</remarks>
    private Node ParseNot()
    {
        if (IsWord("not") || Current.Kind == TokenKind.Bang)
        {
            var pos = Current.Pos;
            _position++;
            Enter();
            var operand = ParseNot();
            _depth--;
            return new NotNode { Operand = operand, Pos = pos, StaticType = ExprType.Bool };
        }

        return ParseComparison();
    }

    /// <summary>Parses <c>additive [ comparison-operator additive ]</c>; a second comparison operator is left over and fails as Syntax.</summary>
    /// <returns>The node.</returns>
    /// <remarks>Steps: parse the left additive; if a comparison token follows, consume it and parse the right additive.</remarks>
    private Node ParseComparison()
    {
        var left = ParseAdditive();
        CompareOp op;
        switch (Current.Kind)
        {
            case TokenKind.EqEq: op = CompareOp.Eq; break;
            case TokenKind.NotEq: op = CompareOp.Ne; break;
            case TokenKind.Lt: op = CompareOp.Lt; break;
            case TokenKind.Le: op = CompareOp.Le; break;
            case TokenKind.Gt: op = CompareOp.Gt; break;
            case TokenKind.Ge: op = CompareOp.Ge; break;
            default: return left;
        }

        var pos = Current.Pos;
        _position++;
        var right = ParseAdditive();
        return new CompareNode { Left = left, Operator = op, Right = right, Pos = pos, StaticType = ExprType.Bool };
    }

    /// <summary>Parses <c>term { ("+" | "-") term }</c> as a flat left-to-right chain.</summary>
    /// <returns>The node.</returns>
    /// <remarks>Steps: parse a term; while + or - follows, consume it and parse another term (a loop, so a long chain adds no depth).</remarks>
    private Node ParseAdditive()
    {
        var first = ParseTerm();
        List<(char, Node, int)>? rest = null;
        while (Current.Kind is TokenKind.Plus or TokenKind.Minus)
        {
            var op = Current.Kind == TokenKind.Plus ? '+' : '-';
            var pos = Current.Pos;
            _position++;
            (rest ??= new List<(char, Node, int)>()).Add((op, ParseTerm(), pos));
        }

        return rest is null ? first : new ArithmeticNode { First = first, Rest = rest, Pos = first.Pos, StaticType = ExprType.Number };
    }

    /// <summary>Parses <c>unary { ("*" | "/") unary }</c> as a flat left-to-right chain.</summary>
    /// <returns>The node.</returns>
    /// <remarks>Steps: parse a unary; while * or / follows, consume it and parse another unary.</remarks>
    private Node ParseTerm()
    {
        var first = ParseUnary();
        List<(char, Node, int)>? rest = null;
        while (Current.Kind is TokenKind.Star or TokenKind.Slash)
        {
            var op = Current.Kind == TokenKind.Star ? '*' : '/';
            var pos = Current.Pos;
            _position++;
            (rest ??= new List<(char, Node, int)>()).Add((op, ParseUnary(), pos));
        }

        return rest is null ? first : new ArithmeticNode { First = first, Rest = rest, Pos = first.Pos, StaticType = ExprType.Number };
    }

    /// <summary>Parses <c>"-" unary | postfix</c>.</summary>
    /// <returns>The node.</returns>
    /// <remarks>Steps: for a minus, enter one level of nesting, parse the operand and leave the level; otherwise parse a postfix expression.</remarks>
    private Node ParseUnary()
    {
        if (Current.Kind == TokenKind.Minus)
        {
            var pos = Current.Pos;
            _position++;
            Enter();
            var operand = ParseUnary();
            _depth--;
            return new NegateNode { Operand = operand, Pos = pos, StaticType = ExprType.Number };
        }

        return ParsePostfix();
    }

    /// <summary>Parses <c>primary { "." method "(" ... ")" | "[" INT "]" "." FIELD }</c>.</summary>
    /// <returns>The node.</returns>
    /// <remarks>Steps: parse a primary; while a dot or an opening square bracket follows, parse the method call or the list[n].Field read and make it the new node. Each link counts one level of nesting while the chain is built (so a chain longer than 32 links is TooDeep) and the levels are released when the chain ends.</remarks>
    private Node ParsePostfix()
    {
        var node = ParsePrimary();
        var links = 0;
        while (Current.Kind is TokenKind.Dot or TokenKind.LBracket)
        {
            Enter();
            links++;
            node = Current.Kind == TokenKind.Dot ? ParseMethod(node) : ParseIndex(node);
        }

        _depth -= links;
        return node;
    }

    /// <summary>Parses <c>"[" INT "]" "." FIELD</c> after a list expression.</summary>
    /// <param name="list">The expression before the bracket.</param>
    /// <returns>The index-field node.</returns>
    /// <remarks>Steps: require a whole number from 0 to 9999, the closing bracket, a dot and an ASCII field name that is not called (a list row is only readable as list[n].Field).</remarks>
    private Node ParseIndex(Node list)
    {
        var open = Current;
        _position++;
        if (Current.Kind != TokenKind.Number || Current.Text.Contains('.'))
        {
            throw Unexpected(Current, "a whole row number such as [0]");
        }

        if (Current.Text.Length > 4)
        {
            throw new ExprException(ReasonCodes.Syntax, body: "a row number can be at most 9999", position: Current.Pos);
        }

        var index = int.Parse(Current.Text, System.Globalization.CultureInfo.InvariantCulture);
        _position++;
        if (Current.Kind != TokenKind.RBracket)
        {
            throw Unexpected(Current, "']'");
        }

        _position++;
        if (Current.Kind != TokenKind.Dot || Next.Kind != TokenKind.Identifier)
        {
            throw new ExprException(
                ReasonCodes.Syntax,
                body: "a row of a list cannot be used on its own",
                suggestion: $"Read one field of the row, for example list[{index}].Field.",
                position: Current.Pos);
        }

        _position++;
        var field = Current;
        _position++;
        if (Current.Kind == TokenKind.LParen)
        {
            throw new ExprException(ReasonCodes.Syntax, body: $"'{field.Text}' is a field, not a method", position: field.Pos);
        }

        return new IndexFieldNode { List = list, Index = index, Field = field.Text, Pos = open.Pos, StaticType = ExprType.Any };
    }

    /// <summary>Parses <c>"." method "(" args ")"</c> after a receiver, for the closed set of methods only.</summary>
    /// <param name="receiver">The receiver expression.</param>
    /// <returns>The method node.</returns>
    /// <remarks>
    /// Steps: require a method name; a name that is not followed by brackets is Syntax (a field can only be read as r.Field or list[n].Field); a name outside the closed
    /// set (Sum, Count, Average, Any, All, ToUpper, ToLower, Trim, ToString) is UnknownMethod before any argument is read. Sum, Average, Any and All take one lambda
    /// (refused when already inside a lambda); Count, ToUpper, ToLower and Trim take none; ToString takes none or one text-literal format that must be on the allow-list.
    /// </remarks>
    private Node ParseMethod(Node receiver)
    {
        _position++;
        if (Current.Kind != TokenKind.Identifier)
        {
            throw Unexpected(Current, "a method name after '.'");
        }

        var method = Current;
        _position++;
        if (Current.Kind != TokenKind.LParen)
        {
            throw new ExprException(
                ReasonCodes.Syntax,
                body: $"'.{method.Text}' is not a method call; fields can only be read as r.Field inside a lambda or as list[0].Field",
                position: method.Pos);
        }

        if (!Functions.Methods.Contains(method.Text))
        {
            throw new ExprException(
                ReasonCodes.UnknownMethod,
                body: $"unknown method '{method.Text}'",
                suggestion: Suggestions.Closest(method.Text, Functions.Methods.Select(m => new Candidate(m, m)).ToList()),
                position: method.Pos);
        }

        var isLambdaMethod = method.Text is "Sum" or "Average" or "Any" or "All";
        if (isLambdaMethod && _lambdaParam is not null)
        {
            throw AggregateInLambda(method.Pos);
        }

        _position++;
        Enter();
        var arguments = new List<Node>();
        Node? body = null;
        if (isLambdaMethod)
        {
            body = ParseLambda(method);
        }
        else if (Current.Kind != TokenKind.RParen)
        {
            arguments.Add(ParseTernary());
            while (Current.Kind == TokenKind.Comma)
            {
                _position++;
                arguments.Add(ParseTernary());
            }
        }

        if (Current.Kind != TokenKind.RParen)
        {
            throw Unexpected(Current, "')'");
        }

        _position++;
        _depth--;

        var maxArguments = method.Text == "ToString" ? 1 : 0;
        if (!isLambdaMethod && arguments.Count > maxArguments)
        {
            throw new ExprException(
                ReasonCodes.WrongArguments,
                body: $"'{method.Text}' expects {(maxArguments == 0 ? "no arguments" : "no argument or 1 argument")} but got {arguments.Count}",
                position: method.Pos);
        }

        if (method.Text == "ToString" && arguments.Count == 1)
        {
            if (arguments[0] is not TextNode format)
            {
                throw new ExprException(ReasonCodes.WrongArguments, body: "'ToString' needs a text literal format such as \"0.00\"", position: method.Pos);
            }

            if (!TextFormats.TryParse(format.Value, out _, out _))
            {
                throw InvalidFormat(format.Pos);
            }
        }

        var type = method.Text switch
        {
            "Sum" or "Count" or "Average" => ExprType.Number,
            "Any" or "All" => ExprType.Bool,
            _ => ExprType.Text
        };
        return new MethodNode { Receiver = receiver, Method = method.Text, Arguments = arguments, LambdaBody = body, Pos = method.Pos, StaticType = type };
    }

    /// <summary>Builds the InvalidFormat failure for a ToString format that is not on the allow-list.</summary>
    /// <param name="position">The format literal's position.</param>
    /// <returns>The failure.</returns>
    private static ExprException InvalidFormat(int position) => new(
        ReasonCodes.InvalidFormat,
        body: "that ToString format is not allowed",
        suggestion: "Use only the characters 0 # . and , (for example \"0.00\" or \"#,##0.00\"), or \"yyyy-MM-dd\" for a date.",
        position: position);

    /// <summary>Builds the InvalidLambda failure for an aggregate used inside a lambda body.</summary>
    /// <param name="position">The position of the aggregate.</param>
    /// <returns>The failure.</returns>
    private static ExprException AggregateInLambda(int position) => new(
        ReasonCodes.InvalidLambda,
        body: "a lambda body cannot contain Sum, Average, Any, All, sum or avg",
        suggestion: "Calculate the inner value on an earlier line and use its name here.",
        position: position);

    /// <summary>Parses the single lambda argument <c>name "=&gt;" expression</c> of Sum, Average, Any or All.</summary>
    /// <param name="method">The method name token.</param>
    /// <returns>The lambda body.</returns>
    /// <remarks>
    /// Steps: no argument is WrongArguments; anything that is not an identifier followed by => is InvalidLambda; the parameter may not be a keyword, function name, Math,
    /// string or an earlier-line name; the body is ONE expression parsed with the parameter in scope (only as r.Field), counted as one level of nesting. Inside the body
    /// no aggregate or lambda is allowed, and = is not even a token (assignment is InvalidCharacter).
    /// </remarks>
    private Node ParseLambda(Token method)
    {
        if (Current.Kind == TokenKind.RParen)
        {
            throw new ExprException(ReasonCodes.WrongArguments, body: $"'{method.Text}' expects 1 argument (a lambda such as r => r.Field) but got 0", position: method.Pos);
        }

        if (Current.Kind != TokenKind.Identifier || Next.Kind != TokenKind.Arrow)
        {
            throw new ExprException(
                ReasonCodes.InvalidLambda,
                body: $"'{method.Text}' needs a lambda such as r => r.Field as its argument",
                suggestion: "Write the row name, then =>, then one expression, for example r => r.Price * r.Quantity.",
                position: Current.Pos);
        }

        var parameter = Current;
        if (Functions.IsReserved(parameter.Text) || _scope.Names.ContainsKey(parameter.Text))
        {
            throw new ExprException(
                ReasonCodes.InvalidLambda,
                body: $"the lambda parameter '{parameter.Text}' is a keyword, a function name or the name of an earlier line",
                suggestion: "Use a short new name such as r.",
                position: parameter.Pos);
        }

        _position += 2;
        _lambdaParam = parameter.Text;
        Enter();
        var body = ParseTernary();
        _depth--;
        _lambdaParam = null;
        return body;
    }

    /// <summary>Parses a number, text, binding, bracketed expression, name or call.</summary>
    /// <returns>The node.</returns>
    /// <remarks>Steps: switch on the token; a number is parsed exactly (NumberOutOfRange when it does not fit); a bracket enters one level of nesting; an identifier goes to <see cref="ParseIdentifier"/>; anything else is Syntax.</remarks>
    private Node ParsePrimary()
    {
        var token = Current;
        switch (token.Kind)
        {
            case TokenKind.Number:
                _position++;
                if (!DecimalMath.TryParse(token.Text, allowSignAndExponent: false, out var number))
                {
                    throw new ExprException(ReasonCodes.NumberOutOfRange, body: "the number is too large or too precise to hold exactly", position: token.Pos);
                }

                return new NumberNode { Value = number, Pos = token.Pos, StaticType = ExprType.Number };
            case TokenKind.Text:
                _position++;
                return new TextNode { Value = token.Text, Pos = token.Pos, StaticType = ExprType.Text };
            case TokenKind.Binding:
                _position++;
                return new BindingNode { Reference = token.Text, Pos = token.Pos, StaticType = ExprType.Any };
            case TokenKind.LParen:
            {
                _position++;
                Enter();
                var inner = ParseTernary();
                if (Current.Kind != TokenKind.RParen)
                {
                    throw Unexpected(Current, "')'");
                }

                _position++;
                _depth--;
                return inner;
            }

            case TokenKind.Identifier:
                return ParseIdentifier(token);
            default:
                throw Unexpected(token, "a value");
        }
    }

    /// <summary>Parses an identifier: true, false, Math.X, string.Join, the lambda row, a call, or a name of an earlier line.</summary>
    /// <param name="token">The identifier token.</param>
    /// <returns>The node.</returns>
    /// <remarks>Steps: true/false are literals; and/or/not here are Syntax; Math and string go to their member parsers; the lambda parameter goes to the row-field rule; an identifier followed by => is an out-of-place lambda; a following ( makes it a call; otherwise it must be a name defined on an earlier line (UnknownName, with a suggestion).</remarks>
    private Node ParseIdentifier(Token token)
    {
        var word = token.Text;
        _position++;
        if (word == "true" || word == "false")
        {
            return new BoolNode { Value = word == "true", Pos = token.Pos, StaticType = ExprType.Bool };
        }

        if (word is "and" or "or" or "not")
        {
            throw Unexpected(token, "a value");
        }

        if (word == "Math")
        {
            return ParseMath(token);
        }

        if (word == "string")
        {
            return ParseStringStatic(token);
        }

        if (_lambdaParam == word)
        {
            return ParseRowField(token);
        }

        if (Current.Kind == TokenKind.Arrow)
        {
            throw new ExprException(
                ReasonCodes.InvalidLambda,
                body: "a lambda (=>) is only allowed as the argument of Sum, Average, Any or All",
                suggestion: "For example rows.Sum(r => r.Price).",
                position: token.Pos);
        }

        if (Current.Kind == TokenKind.LParen)
        {
            return ParseCall(token);
        }

        if (Functions.Resolve(word) is not null)
        {
            throw new ExprException(
                ReasonCodes.UnknownName,
                detail: word,
                body: $"unknown name '{word}'",
                suggestion: $"'{word}' is a function; call it like {word}(...).",
                position: token.Pos);
        }

        if (!_scope.Names.TryGetValue(word, out var type))
        {
            var candidates = new List<Candidate>();
            candidates.AddRange(_scope.NameOrder.Select(n => new Candidate(n, n)));
            candidates.AddRange(Functions.Catalog.Select(f => new Candidate(f, f + "(...)")));
            candidates.AddRange(_scope.References.Select(r => new Candidate(r[(r.LastIndexOf('.') + 1)..], "{{" + r + "}}")));
            throw new ExprException(
                ReasonCodes.UnknownName,
                detail: word,
                body: $"unknown name '{word}'",
                suggestion: Suggestions.Closest(word, candidates),
                position: token.Pos);
        }

        return new NameNode { Name = word, Pos = token.Pos, StaticType = type };
    }

    /// <summary>Parses <c>r.Field</c>, the only way the lambda parameter may be used.</summary>
    /// <param name="token">The parameter token.</param>
    /// <returns>The row-field node.</returns>
    /// <remarks>Steps: the parameter must be followed by a dot and an identifier (an ASCII field name by the tokenizer); anything that follows directly (another dot, a call, an index) is InvalidLambda, so r.a.b, r.Field(...) and r[0] are refused.</remarks>
    private Node ParseRowField(Token token)
    {
        if (Current.Kind != TokenKind.Dot)
        {
            throw new ExprException(
                ReasonCodes.InvalidLambda,
                body: $"'{token.Text}' is a row and cannot be used on its own; read a field as {token.Text}.Field",
                position: token.Pos);
        }

        _position++;
        if (Current.Kind != TokenKind.Identifier)
        {
            throw Unexpected(Current, "a field name after '.'");
        }

        var field = Current;
        _position++;
        if (Current.Kind is TokenKind.Dot or TokenKind.LParen or TokenKind.LBracket)
        {
            throw new ExprException(
                ReasonCodes.InvalidLambda,
                body: $"'{token.Text}.{field.Text}' must be used as a plain field; nothing may follow it directly",
                suggestion: Current.Kind == TokenKind.Dot ? $"To call a method on a field, wrap it in brackets, for example ({token.Text}.{field.Text}).Trim()." : null,
                position: token.Pos);
        }

        return new RowFieldNode { Field = field.Text, Pos = token.Pos, StaticType = ExprType.Any };
    }

    /// <summary>Parses <c>Math.Abs | Round | Min | Max "(" args ")"</c>.</summary>
    /// <param name="token">The Math token.</param>
    /// <returns>The call node (the same node as the plain function).</returns>
    /// <remarks>Steps: require a dot and a member; a member other than Abs, Round, Min or Max is UnknownFunction with a suggestion; require brackets and parse the arguments with the plain function's rules.</remarks>
    private Node ParseMath(Token token)
    {
        if (Current.Kind != TokenKind.Dot)
        {
            throw new ExprException(ReasonCodes.Syntax, body: "'Math' must be followed by a member, for example Math.Abs(x)", position: token.Pos);
        }

        _position++;
        if (Current.Kind != TokenKind.Identifier)
        {
            throw Unexpected(Current, "a Math member such as Abs");
        }

        var member = Current;
        _position++;
        var map = Functions.MathMembers.FirstOrDefault(m => m.Member == member.Text);
        if (map.Function is null)
        {
            throw new ExprException(
                ReasonCodes.UnknownFunction,
                body: $"unknown function 'Math.{member.Text}'",
                suggestion: Suggestions.Closest(member.Text, Functions.MathMembers.Select(m => new Candidate(m.Member, "Math." + m.Member)).ToList()),
                position: token.Pos);
        }

        if (Current.Kind != TokenKind.LParen)
        {
            throw Unexpected(Current, $"'(' after Math.{member.Text}");
        }

        return ParseCallArguments(map.Function, "Math." + member.Text, token.Pos);
    }

    /// <summary>Parses <c>string.Join "(" separator, a, b, ... ")"</c>.</summary>
    /// <param name="token">The string token.</param>
    /// <returns>The call node.</returns>
    /// <remarks>Steps: require a dot and the member Join (any other member is UnknownFunction); require brackets and parse 2 to 51 arguments.</remarks>
    private Node ParseStringStatic(Token token)
    {
        if (Current.Kind != TokenKind.Dot)
        {
            throw new ExprException(ReasonCodes.Syntax, body: "'string' must be followed by .Join(separator, a, b, ...)", position: token.Pos);
        }

        _position++;
        if (Current.Kind != TokenKind.Identifier)
        {
            throw Unexpected(Current, "Join after 'string.'");
        }

        var member = Current;
        _position++;
        if (member.Text != "Join")
        {
            throw new ExprException(
                ReasonCodes.UnknownFunction,
                body: $"unknown function 'string.{member.Text}'",
                suggestion: Suggestions.Closest(member.Text, new[] { new Candidate("Join", "string.Join") }),
                position: token.Pos);
        }

        if (Current.Kind != TokenKind.LParen)
        {
            throw Unexpected(Current, "'(' after string.Join");
        }

        return ParseCallArguments("string.Join", "string.Join", token.Pos);
    }

    /// <summary>Parses a call to a plain or Excel-style function.</summary>
    /// <param name="token">The function name token.</param>
    /// <returns>The call node (or a ternary node for IF).</returns>
    /// <remarks>Steps: an unknown function is UnknownFunction before any argument is read (plain names are case-sensitive; if, round, abs, min, max and sum are accepted in any letter case); sum and avg inside a lambda are refused; then the argument rules.</remarks>
    private Node ParseCall(Token token)
    {
        var function = Functions.Resolve(token.Text);
        if (function is null)
        {
            throw new ExprException(
                ReasonCodes.UnknownFunction,
                detail: token.Text,
                body: $"unknown function '{token.Text}'",
                suggestion: Suggestions.Closest(token.Text, Functions.Catalog.Select(f => new Candidate(f, f)).ToList()),
                position: token.Pos);
        }

        if (_lambdaParam is not null && function is "sum" or "avg")
        {
            throw AggregateInLambda(token.Pos);
        }

        return ParseCallArguments(function, token.Text, token.Pos);
    }

    /// <summary>Parses a call's argument list (the current token is the opening bracket) and checks the argument rules.</summary>
    /// <param name="function">The plain function name.</param>
    /// <param name="written">The name as written, for messages.</param>
    /// <param name="position">The position the function name started at.</param>
    /// <returns>The call node, or a ternary node for if.</returns>
    /// <remarks>Steps: enter one level of nesting; parse comma-separated expressions up to the closing bracket; check the count (and that sum/avg get a text literal field) after the closing bracket, else WrongArguments; if(c, a, b) becomes the ternary node.</remarks>
    private Node ParseCallArguments(string function, string written, int position)
    {
        _position++;
        Enter();
        var arguments = new List<Node>();
        if (Current.Kind != TokenKind.RParen)
        {
            arguments.Add(ParseTernary());
            while (Current.Kind == TokenKind.Comma)
            {
                _position++;
                arguments.Add(ParseTernary());
            }
        }

        if (Current.Kind != TokenKind.RParen)
        {
            throw Unexpected(Current, "',' or ')'");
        }

        _position++;
        _depth--;

        if (!Functions.ArityOk(function, arguments.Count))
        {
            throw new ExprException(
                ReasonCodes.WrongArguments,
                detail: written,
                body: $"'{written}' expects {Functions.ArityText(function)} but got {arguments.Count}",
                position: position);
        }

        if (function is "sum" or "avg" && arguments[1] is not TextNode)
        {
            throw new ExprException(
                ReasonCodes.WrongArguments,
                detail: written,
                body: $"'{written}' needs a text literal such as \"Field\" as its second argument",
                suggestion: "To add a computed value per row use list.Sum(r => r.Field * 2).",
                position: position);
        }

        if (function == "if")
        {
            return new TernaryNode
            {
                Condition = arguments[0],
                Then = arguments[1],
                Else = arguments[2],
                Pos = position,
                StaticType = Unify(arguments[1].StaticType, arguments[2].StaticType)
            };
        }

        return new CallNode { Function = function, Arguments = arguments, Pos = position, StaticType = Functions.ResultTypes[function] };
    }
}
