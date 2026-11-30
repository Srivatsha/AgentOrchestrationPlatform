// File: Parser.cs
// The recursive-descent parser of the expression engine and the syntax tree it builds. The grammar and precedence are in GRAMMAR.md. Recursion is guarded by an
// explicit nesting counter (maximum 32 brackets, calls and prefix operators), so no input can overflow the thread stack. Chains of binary operators (+ -, * /,
// and, or) are held flat and parsed in loops, so a long chain adds no depth. The parser resolves names against earlier lines and checks function names and
// argument counts, and it infers the static type of each expression where that is known before a run (a lone binding is Any).

namespace AgentPlatform.Expressions.Domain;

/// <summary>A node of the syntax tree.</summary>
internal abstract class Node
{
    /// <summary>The type known before a run (Any when only a run can tell).</summary>
    public ExprType StaticType { get; init; }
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

    public IReadOnlyList<(char Operator, Node Operand)> Rest { get; init; } = Array.Empty<(char, Node)>();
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

/// <summary>The built-in functions and their rules.</summary>
internal static class Functions
{
    /// <summary>The function names and their result types.</summary>
    public static readonly IReadOnlyDictionary<string, ExprType> ResultTypes = new Dictionary<string, ExprType>(StringComparer.Ordinal)
    {
        ["abs"] = ExprType.Number, ["round"] = ExprType.Number, ["min"] = ExprType.Number, ["max"] = ExprType.Number,
        ["sum"] = ExprType.Number, ["count"] = ExprType.Number, ["avg"] = ExprType.Number, ["days"] = ExprType.Number,
        ["join"] = ExprType.Text, ["date"] = ExprType.Date
    };

    /// <summary>Words that cannot be names: keywords and function names.</summary>
    /// <param name="word">The word.</param>
    /// <returns>True when reserved.</returns>
    public static bool IsReserved(string word) => word is "and" or "or" or "not" or "true" or "false" || ResultTypes.ContainsKey(word);

    /// <summary>True when the argument count is allowed for the function.</summary>
    /// <param name="function">The function name.</param>
    /// <param name="count">The number of arguments.</param>
    /// <returns>True when allowed.</returns>
    public static bool ArityOk(string function, int count) => function switch
    {
        "abs" or "count" or "date" => count == 1,
        "round" or "sum" or "avg" or "days" => count == 2,
        "min" or "max" => count >= 2 && count <= 50,
        "join" => count >= 1 && count <= 50,
        _ => false
    };
}

/// <summary>Parses one tokenized expression into a tree.</summary>
internal sealed class Parser
{
    private readonly List<Token> _tokens;
    private readonly IReadOnlyDictionary<string, ExprType> _names;
    private int _position;
    private int _depth;

    private Parser(List<Token> tokens, IReadOnlyDictionary<string, ExprType> names)
    {
        _tokens = tokens;
        _names = names;
    }

    /// <summary>Parses an expression.</summary>
    /// <param name="tokens">The tokens, ending with End.</param>
    /// <param name="names">The names defined by earlier lines, with their static types.</param>
    /// <returns>The root node.</returns>
    /// <exception cref="ExprException">Syntax, TooDeep, UnknownName, UnknownFunction, WrongArguments or NumberOutOfRange.</exception>
    /// <remarks>Steps: parse an or-expression; require the End token (anything left over is Syntax).</remarks>
    public static Node Parse(List<Token> tokens, IReadOnlyDictionary<string, ExprType> names)
    {
        var parser = new Parser(tokens, names);
        var root = parser.ParseOr();
        if (parser.Current.Kind != TokenKind.End)
        {
            throw new ExprException(ReasonCodes.Syntax);
        }

        return root;
    }

    /// <summary>The token being looked at.</summary>
    private Token Current => _tokens[_position];

    /// <summary>Counts one more level of nesting (a bracket, a call or a prefix operator) and refuses the 33rd.</summary>
    /// <remarks>Steps: add one to the depth counter; when it passes the limit throw TooDeep, so recursion is bounded without relying on the thread stack.</remarks>
    private void Enter()
    {
        if (++_depth > ExpressionLimits.MaxDepth)
        {
            throw new ExprException(ReasonCodes.TooDeep);
        }
    }

    /// <summary>True when the current token is the identifier <paramref name="word"/> (used for the keywords and, or, not).</summary>
    /// <param name="word">The keyword.</param>
    /// <returns>True when it matches.</returns>
    private bool IsWord(string word) => Current.Kind == TokenKind.Identifier && Current.Text == word;

    /// <summary>Parses <c>and { "or" and }</c>.</summary>
    /// <returns>The node (a flat logic node when there is more than one operand).</returns>
    /// <remarks>Steps: parse the first and-expression; while the next word is or, parse another; return a flat chain.</remarks>
    private Node ParseOr()
    {
        var first = ParseAnd();
        if (!IsWord("or"))
        {
            return first;
        }

        var operands = new List<Node> { first };
        while (IsWord("or"))
        {
            _position++;
            operands.Add(ParseAnd());
        }

        return new LogicNode { IsAnd = false, Operands = operands, StaticType = ExprType.Bool };
    }

    /// <summary>Parses <c>not { "and" not }</c>.</summary>
    /// <returns>The node (a flat logic node when there is more than one operand).</returns>
    /// <remarks>Steps: parse the first not-expression; while the next word is and, parse another; return a flat chain.</remarks>
    private Node ParseAnd()
    {
        var first = ParseNot();
        if (!IsWord("and"))
        {
            return first;
        }

        var operands = new List<Node> { first };
        while (IsWord("and"))
        {
            _position++;
            operands.Add(ParseNot());
        }

        return new LogicNode { IsAnd = true, Operands = operands, StaticType = ExprType.Bool };
    }

    /// <summary>Parses <c>"not" not | comparison</c>.</summary>
    /// <returns>The node.</returns>
    /// <remarks>Steps: for the word not, enter one level of nesting, parse the operand and leave the level; otherwise parse a comparison.</remarks>
    private Node ParseNot()
    {
        if (IsWord("not"))
        {
            _position++;
            Enter();
            var operand = ParseNot();
            _depth--;
            return new NotNode { Operand = operand, StaticType = ExprType.Bool };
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

        _position++;
        var right = ParseAdditive();
        return new CompareNode { Left = left, Operator = op, Right = right, StaticType = ExprType.Bool };
    }

    /// <summary>Parses <c>term { ("+" | "-") term }</c> as a flat left-to-right chain.</summary>
    /// <returns>The node.</returns>
    /// <remarks>Steps: parse a term; while + or - follows, consume it and parse another term (a loop, so a long chain adds no depth).</remarks>
    private Node ParseAdditive()
    {
        var first = ParseTerm();
        List<(char, Node)>? rest = null;
        while (Current.Kind is TokenKind.Plus or TokenKind.Minus)
        {
            var op = Current.Kind == TokenKind.Plus ? '+' : '-';
            _position++;
            (rest ??= new List<(char, Node)>()).Add((op, ParseTerm()));
        }

        return rest is null ? first : new ArithmeticNode { First = first, Rest = rest, StaticType = ExprType.Number };
    }

    /// <summary>Parses <c>unary { ("*" | "/") unary }</c> as a flat left-to-right chain.</summary>
    /// <returns>The node.</returns>
    /// <remarks>Steps: parse a unary; while * or / follows, consume it and parse another unary.</remarks>
    private Node ParseTerm()
    {
        var first = ParseUnary();
        List<(char, Node)>? rest = null;
        while (Current.Kind is TokenKind.Star or TokenKind.Slash)
        {
            var op = Current.Kind == TokenKind.Star ? '*' : '/';
            _position++;
            (rest ??= new List<(char, Node)>()).Add((op, ParseUnary()));
        }

        return rest is null ? first : new ArithmeticNode { First = first, Rest = rest, StaticType = ExprType.Number };
    }

    /// <summary>Parses <c>"-" unary | primary</c>.</summary>
    /// <returns>The node.</returns>
    /// <remarks>Steps: for a minus, enter one level of nesting, parse the operand and leave the level; otherwise parse a primary.</remarks>
    private Node ParseUnary()
    {
        if (Current.Kind == TokenKind.Minus)
        {
            _position++;
            Enter();
            var operand = ParseUnary();
            _depth--;
            return new NegateNode { Operand = operand, StaticType = ExprType.Number };
        }

        return ParsePrimary();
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
                    throw new ExprException(ReasonCodes.NumberOutOfRange);
                }

                return new NumberNode { Value = number, StaticType = ExprType.Number };
            case TokenKind.Text:
                _position++;
                return new TextNode { Value = token.Text, StaticType = ExprType.Text };
            case TokenKind.Binding:
                _position++;
                return new BindingNode { Reference = token.Text, StaticType = ExprType.Any };
            case TokenKind.LParen:
            {
                _position++;
                Enter();
                var inner = ParseOr();
                Expect(TokenKind.RParen);
                _depth--;
                return inner;
            }

            case TokenKind.Identifier:
                return ParseIdentifier(token.Text);
            default:
                throw new ExprException(ReasonCodes.Syntax);
        }
    }

    /// <summary>Parses an identifier: true, false, a call, or a name of an earlier line.</summary>
    /// <param name="word">The identifier text.</param>
    /// <returns>The node.</returns>
    /// <remarks>Steps: true/false are literals; and/or/not here are Syntax; a following ( makes it a call; otherwise it must be a name defined on an earlier line (UnknownName).</remarks>
    private Node ParseIdentifier(string word)
    {
        _position++;
        if (word == "true" || word == "false")
        {
            return new BoolNode { Value = word == "true", StaticType = ExprType.Bool };
        }

        if (word is "and" or "or" or "not")
        {
            throw new ExprException(ReasonCodes.Syntax);
        }

        if (Current.Kind == TokenKind.LParen)
        {
            return ParseCall(word);
        }

        if (!_names.TryGetValue(word, out var type))
        {
            throw new ExprException(ReasonCodes.UnknownName, word);
        }

        return new NameNode { Name = word, StaticType = type };
    }

    /// <summary>Parses a call's argument list and checks the function name and argument count.</summary>
    /// <param name="function">The function name.</param>
    /// <returns>The call node.</returns>
    /// <remarks>Steps: an unknown function is UnknownFunction before any argument is read; enter one level of nesting; parse comma-separated expressions up to the closing bracket; check the count (and that sum/avg get a text literal field) after the closing bracket, else WrongArguments.</remarks>
    private Node ParseCall(string function)
    {
        if (!Functions.ResultTypes.TryGetValue(function, out var resultType))
        {
            throw new ExprException(ReasonCodes.UnknownFunction, function);
        }

        _position++;
        Enter();
        var arguments = new List<Node>();
        if (Current.Kind != TokenKind.RParen)
        {
            arguments.Add(ParseOr());
            while (Current.Kind == TokenKind.Comma)
            {
                _position++;
                arguments.Add(ParseOr());
            }
        }

        Expect(TokenKind.RParen);
        _depth--;

        if (!Functions.ArityOk(function, arguments.Count) || (function is "sum" or "avg" && arguments[1] is not TextNode))
        {
            throw new ExprException(ReasonCodes.WrongArguments, function);
        }

        return new CallNode { Function = function, Arguments = arguments, StaticType = resultType };
    }

    /// <summary>Consumes the current token when it is <paramref name="kind"/>, else fails as Syntax.</summary>
    /// <param name="kind">The expected kind.</param>
    private void Expect(TokenKind kind)
    {
        if (Current.Kind != kind)
        {
            throw new ExprException(ReasonCodes.Syntax);
        }

        _position++;
    }
}
