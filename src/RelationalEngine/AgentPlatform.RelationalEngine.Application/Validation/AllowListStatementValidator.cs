// File: AllowListStatementValidator.cs
// The real read-only statement validator (threat model 6.1 with its five conditions; R1-R6; owner scope item 6). It replaces FailClosedStatementValidator
// in AddRelationalEngine. It is a hand-built, conservative, FAIL-CLOSED recursive-descent parser over the tokens of SqlLexer; no third-party SQL parser,
// no database driver. The deny-list of the owner's scope is the TEST corpus, not the control. The control is that EVERY token must fit the allow-listed
// grammar below, so anything the authors of the lists forgot is refused:
//   statement  := [WITH cte (, cte)*] queryExpr [;] END         (WITH only here; every CTE body and the final statement start with SELECT)
//   queryExpr  := queryTerm ((UNION [ALL] | EXCEPT | INTERSECT) queryTerm)* [ORDER BY item (, item)* [OFFSET n ROWS [FETCH FIRST|NEXT n ROWS ONLY]]]
//   selectCore := SELECT [DISTINCT|ALL] [TOP n] items [FROM source (join | , source)*] [WHERE expr] [GROUP BY exprs] [HAVING expr]
//   expressions: AND/OR/NOT, comparisons, IS [NOT] NULL, [NOT] IN/BETWEEN/LIKE [ESCAPE], EXISTS, CASE, CAST/CONVERT, built-in functions only, OVER windows.
// Rules enforced here: comments and non-ASCII code are refused by the lexer; names have at most two parts; sys, INFORMATION_SCHEMA, sys* and spt_* objects are
// refused; SELECT * and t.* are refused (COUNT(*) is allowed); @name placeholders must match the declared parameters exactly and each must occur; keywords
// outside the allow-list, user-defined or table-valued functions, hints, OPTION, INTO, FOR, OUTPUT, APPLY, PIVOT, VALUES and every statement keyword are
// refused; nesting depth at most 32, at most 500 tokens, at most 8,000 characters, at most 50 parameters. A refusal carries a code and a POSITION, never text.
// The validator never throws for hostile input (any unexpected exception is a refusal).

using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;

namespace AgentPlatform.RelationalEngine.Application.Validation;

/// <summary>Validates approved query templates against the allow-list grammar.</summary>
public sealed class AllowListStatementValidator : IReadOnlyStatementValidator
{
    /// <summary>Refusal code: a @name in the template is not declared (R5).</summary>
    public const string ParameterNotDeclared = "PARAMETER_NOT_DECLARED";

    /// <summary>Refusal code: a declared parameter never occurs in the template (R5).</summary>
    public const string ParameterUnused = "PARAMETER_UNUSED";

    /// <summary>Most tokens of one template (threat model 6.2).</summary>
    public const int MaxTokens = 500;

    /// <summary>Revision cycle 1 (SE-B12 follow-up): the most distinct table and view names one statement may read. The provider resolves at most this many names before running, so a statement with more would
    /// run with names unchecked; it is therefore REFUSED (fail closed) here, in the accepted path every caller shares (check, save, test run, Runner load and run time), with the existing code QUERY_NOT_READ_ONLY
    /// (no new code, so the existing deny-corpus codes and positions are untouched).</summary>
    public const int MaxReadsFrom = 100;

    /// <summary>Deepest nesting of parentheses, subqueries and operators (threat model 6.2).</summary>
    public const int MaxDepth = 32;

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Refuse an empty or over-long template and a malformed parameter declaration.
    /// 2. Lex (comments, non-ASCII code, hidden characters, bad literals are refused there); refuse more than 500 tokens.
    /// 3. Parse the allow-listed grammar; any deviation throws an internal refusal carrying the token position.
    /// 4. Every declared parameter must have occurred; any unexpected exception is also a refusal (fail closed).
    /// </remarks>
    public StatementValidationResult Validate(string template, IReadOnlyList<RelationalParameterDeclaration> declaredParameters, IReadOnlyList<RelationalColumnDeclaration> declaredColumns)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(template))
            {
                return StatementValidationResult.Refused(SqlLexer.NotReadOnly, 0);
            }

            if (template.Length > RelationalLimits.MaxTemplateCharacters)
            {
                return StatementValidationResult.Refused(SqlLexer.NotReadOnly, RelationalLimits.MaxTemplateCharacters);
            }

            var declared = new HashSet<string>(StringComparer.Ordinal);
            foreach (var parameter in declaredParameters ?? Array.Empty<RelationalParameterDeclaration>())
            {
                if (!IsValidParameterName(parameter.Name) || !declared.Add(parameter.Name) || declared.Count > RelationalLimits.MaxParameters)
                {
                    return StatementValidationResult.Refused(ParameterNotDeclared);
                }
            }

            var lexed = SqlLexer.Lex(template);
            if (!lexed.IsOk)
            {
                return StatementValidationResult.Refused(lexed.Code!, lexed.Position);
            }

            if (lexed.Tokens.Count > MaxTokens)
            {
                return StatementValidationResult.Refused(SqlLexer.NotReadOnly, lexed.Tokens[MaxTokens].Position);
            }

            var parser = new Parser(lexed.Tokens, declared);
            parser.ParseStatement();
            if (parser.UnusedParameter())
            {
                return StatementValidationResult.Refused(ParameterUnused);
            }

            var reads = parser.ReadsFrom();
            return reads.Count > MaxReadsFrom
                ? StatementValidationResult.Refused(SqlLexer.NotReadOnly)
                : StatementValidationResult.AcceptedReading(reads);
        }
        catch (Refusal refusal)
        {
            return StatementValidationResult.Refused(refusal.Code, refusal.Position);
        }
        catch (Exception)
        {
            // Fail closed: nothing about a hostile template is allowed to surface as an exception.
            return StatementValidationResult.Refused(SqlLexer.NotReadOnly);
        }
    }

    /// <summary>SE-B13: finds the @names a template uses, from the lexer's Parameter tokens only (an @x inside a string literal is a StringLiteral token and is not an input). Pure; no grammar check.</summary>
    /// <param name="template">The template text.</param>
    /// <returns>Distinct names without the @, in order of first use; empty when the text cannot be lexed.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Refuse empty or over-long text with an empty list.
    /// 2. Lex; a lexer refusal gives an empty list.
    /// 3. Collect Parameter token texts, distinct, ordinal.
    /// </remarks>
    public static IReadOnlyList<string> FindInputNames(string template)
    {
        if (string.IsNullOrWhiteSpace(template) || template.Length > RelationalLimits.MaxTemplateCharacters)
        {
            return Array.Empty<string>();
        }

        var lexed = SqlLexer.Lex(template);
        if (!lexed.IsOk)
        {
            return Array.Empty<string>();
        }

        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var token in lexed.Tokens)
        {
            if (token.Kind == SqlTokenKind.Parameter && seen.Add(token.Text))
            {
                names.Add(token.Text);
            }
        }

        return names;
    }

    /// <summary>Checks a declared parameter name against ^[A-Za-z][A-Za-z0-9_]{0,63}$.</summary>
    /// <param name="name">The name.</param>
    /// <returns>True when well formed.</returns>
    private static bool IsValidParameterName(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length <= 64 && (name[0] is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z'))
        && name.All(c => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_');

    /// <summary>A refusal found while parsing: a code and the position of the offending token.</summary>
    private sealed class Refusal : Exception
    {
        /// <summary>Creates the refusal.</summary>
        /// <param name="code">The code.</param>
        /// <param name="position">The token position.</param>
        public Refusal(string code, int position)
            : base(code)
        {
            Code = code;
            Position = position;
        }

        /// <summary>The refusal code.</summary>
        public string Code { get; }

        /// <summary>The position of the offending token.</summary>
        public int Position { get; }
    }

    /// <summary>The recursive-descent parser over the token list.</summary>
    private sealed class Parser
    {
        private readonly IReadOnlyList<SqlToken> _tokens;
        private readonly HashSet<string> _declared;
        private readonly HashSet<string> _used = new(StringComparer.Ordinal);
        private int _index;
        private int _depth;
        private readonly List<string> _reads = new();
        private readonly HashSet<string> _readsSeen = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _cteNames = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Creates the parser.</summary>
        /// <param name="tokens">The lexed tokens.</param>
        /// <param name="declared">The declared parameter names.</param>
        public Parser(IReadOnlyList<SqlToken> tokens, HashSet<string> declared)
        {
            _tokens = tokens;
            _declared = declared;
        }

        /// <summary>Gets whether a declared parameter never occurred.</summary>
        /// <returns>True when at least one declared parameter is unused.</returns>
        public bool UnusedParameter() => _declared.Any(d => !_used.Contains(d));

        /// <summary>SE-B13: the table and view names read, as written, without CTE names, deduplicated. NOT capped here: the caller refuses a statement with more than <see cref="MaxReadsFrom"/> names.</summary>
        /// <returns>The names in order of first appearance.</returns>
        public IReadOnlyList<string> ReadsFrom() => _reads.Where(n => n.Contains('.') || !_cteNames.Contains(n)).ToList();

        /// <summary>Parses the whole statement: optional CTE list, one query expression, optional final semicolon, end.</summary>
        public void ParseStatement()
        {
            if (IsWord(Peek(), "WITH"))
            {
                Next();
                do
                {
                    ParseCte();
                }
                while (TryPunct(","));
            }

            ParseQueryExpr();
            TryPunct(";");
            if (_index < _tokens.Count)
            {
                throw Fail(_tokens[_index]);
            }
        }

        /// <summary>Parses "name [(columns)] AS (SELECT ...)".</summary>
        private void ParseCte()
        {
            _cteNames.Add(_tokens[_index].Text);
            ParseSimpleIdentifier();
            if (TryPunct("("))
            {
                do
                {
                    ParseSimpleIdentifier();
                }
                while (TryPunct(","));
                ExpectPunct(")");
            }

            ExpectWord("AS");
            ExpectPunct("(");
            if (!IsWord(Peek(), "SELECT"))
            {
                throw Fail(Peek());
            }

            ParseQueryExpr();
            ExpectPunct(")");
        }

        /// <summary>Parses terms joined by UNION, EXCEPT or INTERSECT, then an optional ORDER BY with paging.</summary>
        private void ParseQueryExpr()
        {
            Enter();
            ParseQueryTerm();
            while (IsWord(Peek(), "UNION") || IsWord(Peek(), "EXCEPT") || IsWord(Peek(), "INTERSECT"))
            {
                var isUnion = IsWord(Next(), "UNION");
                if (isUnion && IsWord(Peek(), "ALL"))
                {
                    Next();
                }

                ParseQueryTerm();
            }

            if (IsWord(Peek(), "ORDER"))
            {
                Next();
                ExpectWord("BY");
                ParseOrderItems();
                if (IsWord(Peek(), "OFFSET"))
                {
                    Next();
                    ParseAdditive();
                    ExpectOneOfWords("ROW", "ROWS");
                    if (IsWord(Peek(), "FETCH"))
                    {
                        Next();
                        ExpectOneOfWords("FIRST", "NEXT");
                        ParseAdditive();
                        ExpectOneOfWords("ROW", "ROWS");
                        ExpectWord("ONLY");
                    }
                }
            }

            Leave();
        }

        /// <summary>Parses one SELECT core or a parenthesised query expression.</summary>
        private void ParseQueryTerm()
        {
            if (TryPunct("("))
            {
                ParseQueryExpr();
                ExpectPunct(")");
                return;
            }

            ParseSelectCore();
        }

        /// <summary>Parses SELECT ... up to (not including) ORDER BY, set operators, a closing parenthesis or the end.</summary>
        private void ParseSelectCore()
        {
            ExpectWord("SELECT");
            if (IsWord(Peek(), "DISTINCT") || IsWord(Peek(), "ALL"))
            {
                Next();
            }

            if (IsWord(Peek(), "TOP"))
            {
                Next();
                var t = Peek();
                if (TryPunct("("))
                {
                    ParseExpr();
                    ExpectPunct(")");
                }
                else if (t.Kind is SqlTokenKind.Number or SqlTokenKind.Parameter)
                {
                    ParsePrimaryLiteralOrParameter();
                }
                else
                {
                    throw Fail(t);
                }
            }

            do
            {
                ParseSelectItem();
            }
            while (TryPunct(","));

            if (IsWord(Peek(), "FROM"))
            {
                Next();
                ParseTableSource();
                while (true)
                {
                    if (TryPunct(","))
                    {
                        ParseTableSource();
                    }
                    else if (IsJoinStart(Peek()))
                    {
                        ParseJoin();
                    }
                    else
                    {
                        break;
                    }
                }
            }

            if (IsWord(Peek(), "WHERE"))
            {
                Next();
                ParseExpr();
            }

            if (IsWord(Peek(), "GROUP"))
            {
                Next();
                ExpectWord("BY");
                do
                {
                    ParseExpr();
                }
                while (TryPunct(","));
            }

            if (IsWord(Peek(), "HAVING"))
            {
                Next();
                ParseExpr();
            }
        }

        /// <summary>Parses one select-list item: an expression with an optional alias; a star is refused (R6).</summary>
        private void ParseSelectItem()
        {
            if (IsPunct(Peek(), "*"))
            {
                throw Fail(Peek());
            }

            // "alias = expression" and "@variable = expression" are T-SQL assignment forms the grammar does not know; refuse them.
            if (Peek().Kind is SqlTokenKind.Word or SqlTokenKind.QuotedIdentifier or SqlTokenKind.Parameter && IsPunct(Peek(1), "="))
            {
                throw Fail(Peek());
            }

            ParseExpr();
            ParseOptionalAlias();
        }

        /// <summary>Parses an optional alias: "AS name", or a bare name that is not a keyword.</summary>
        private void ParseOptionalAlias()
        {
            var t = Peek();
            if (IsWord(t, "AS"))
            {
                Next();
                ParseSimpleIdentifier();
            }
            else if (t.Kind == SqlTokenKind.QuotedIdentifier || (t.Kind == SqlTokenKind.Word && !SqlWordLists.IsNeverIdentifier(t.Text)))
            {
                Next();
            }
        }

        /// <summary>Gets whether a token starts a join clause.</summary>
        private static bool IsJoinStart(SqlToken t) =>
            t.Kind == SqlTokenKind.Word && (IsWord(t, "JOIN") || IsWord(t, "INNER") || IsWord(t, "LEFT") || IsWord(t, "RIGHT") || IsWord(t, "FULL") || IsWord(t, "CROSS"));

        /// <summary>Parses [INNER | LEFT|RIGHT|FULL [OUTER] | CROSS] JOIN source [ON expr] (ON is required except for CROSS).</summary>
        private void ParseJoin()
        {
            var cross = false;
            if (IsWord(Peek(), "INNER"))
            {
                Next();
            }
            else if (IsWord(Peek(), "LEFT") || IsWord(Peek(), "RIGHT") || IsWord(Peek(), "FULL"))
            {
                Next();
                if (IsWord(Peek(), "OUTER"))
                {
                    Next();
                }
            }
            else if (IsWord(Peek(), "CROSS"))
            {
                Next();
                cross = true;
            }

            ExpectWord("JOIN");
            ParseTableSource();
            if (!cross)
            {
                ExpectWord("ON");
                ParseExpr();
            }
        }

        /// <summary>Parses a table source: a (sub)query with a required alias, or a one- or two-part table name with an optional alias.</summary>
        private void ParseTableSource()
        {
            if (TryPunct("("))
            {
                if (!IsWord(Peek(), "SELECT"))
                {
                    throw Fail(Peek());
                }

                ParseQueryExpr();
                ExpectPunct(")");
                if (IsWord(Peek(), "AS"))
                {
                    Next();
                }

                ParseSimpleIdentifier();
                return;
            }

            var readName = ParseName(isTable: true);
            if (_readsSeen.Add(readName))
            {
                _reads.Add(readName);
            }

            if (IsPunct(Peek(), "("))
            {
                // A table-valued function (or table hint syntax): never allowed.
                throw Fail(Peek());
            }

            ParseOptionalAlias();
        }

        /// <summary>Parses an expression (boolean or value; the server judges semantics, the grammar only fixes which tokens may appear and where).</summary>
        private void ParseExpr()
        {
            Enter();
            ParseAnd();
            while (IsWord(Peek(), "OR"))
            {
                Next();
                ParseAnd();
            }

            Leave();
        }

        /// <summary>Parses terms joined by AND.</summary>
        private void ParseAnd()
        {
            ParseNot();
            while (IsWord(Peek(), "AND"))
            {
                Next();
                ParseNot();
            }
        }

        /// <summary>Parses an optional NOT and a predicate.</summary>
        private void ParseNot()
        {
            if (IsWord(Peek(), "NOT"))
            {
                Next();
                Enter();
                ParseNot();
                Leave();
                return;
            }

            ParsePredicate();
        }

        /// <summary>Parses EXISTS, or an additive expression with an optional comparison, IS NULL, IN, BETWEEN or LIKE tail.</summary>
        private void ParsePredicate()
        {
            if (IsWord(Peek(), "EXISTS"))
            {
                Next();
                ExpectPunct("(");
                if (!IsWord(Peek(), "SELECT"))
                {
                    throw Fail(Peek());
                }

                ParseQueryExpr();
                ExpectPunct(")");
                return;
            }

            ParseAdditive();
            var t = Peek();
            if (t.Kind == SqlTokenKind.Punct && t.Text is "=" or "<" or ">" or "<=" or ">=" or "<>" or "!=")
            {
                Next();
                if (IsWord(Peek(), "ANY") || IsWord(Peek(), "SOME") || IsWord(Peek(), "ALL"))
                {
                    Next();
                    ExpectPunct("(");
                    if (!IsWord(Peek(), "SELECT"))
                    {
                        throw Fail(Peek());
                    }

                    ParseQueryExpr();
                    ExpectPunct(")");
                }
                else
                {
                    ParseAdditive();
                }

                return;
            }

            if (IsWord(t, "IS"))
            {
                Next();
                if (IsWord(Peek(), "NOT"))
                {
                    Next();
                }

                ExpectWord("NULL");
                return;
            }

            if (IsWord(t, "NOT") && (IsWord(Peek(1), "IN") || IsWord(Peek(1), "LIKE") || IsWord(Peek(1), "BETWEEN")))
            {
                Next();
                t = Peek();
            }

            if (IsWord(t, "IN"))
            {
                Next();
                ExpectPunct("(");
                if (IsWord(Peek(), "SELECT"))
                {
                    ParseQueryExpr();
                }
                else
                {
                    do
                    {
                        ParseExpr();
                    }
                    while (TryPunct(","));
                }

                ExpectPunct(")");
            }
            else if (IsWord(t, "BETWEEN"))
            {
                Next();
                ParseAdditive();
                ExpectWord("AND");
                ParseAdditive();
            }
            else if (IsWord(t, "LIKE"))
            {
                Next();
                ParseAdditive();
                if (IsWord(Peek(), "ESCAPE"))
                {
                    Next();
                    ParseAdditive();
                }
            }
        }

        /// <summary>Parses terms joined by + or -.</summary>
        private void ParseAdditive()
        {
            ParseMultiplicative();
            while (IsPunct(Peek(), "+") || IsPunct(Peek(), "-"))
            {
                Next();
                ParseMultiplicative();
            }
        }

        /// <summary>Parses terms joined by *, / or % (a star after an operand is multiplication; a star where an operand belongs is refused by <see cref="ParsePrimary"/>).</summary>
        private void ParseMultiplicative()
        {
            ParseUnary();
            while (IsPunct(Peek(), "*") || IsPunct(Peek(), "/") || IsPunct(Peek(), "%"))
            {
                Next();
                ParseUnary();
            }
        }

        /// <summary>Parses an optional sign and a primary with an optional COLLATE.</summary>
        private void ParseUnary()
        {
            if (IsPunct(Peek(), "+") || IsPunct(Peek(), "-"))
            {
                Next();
                Enter();
                ParseUnary();
                Leave();
                return;
            }

            ParsePrimary();
            if (IsWord(Peek(), "COLLATE"))
            {
                Next();
                var t = Next();
                if (t.Kind != SqlTokenKind.Word || !IsCollationShaped(t.Text))
                {
                    throw Fail(t);
                }
            }
        }

        /// <summary>Gets whether a word is shaped like a collation name: an ASCII letter then ASCII letters, digits or underscores (Q1).</summary>
        /// <param name="word">The word after COLLATE.</param>
        /// <returns>True when collation-shaped.</returns>
        private static bool IsCollationShaped(string word) =>
            word.Length > 0
            && char.IsAsciiLetter(word[0])
            && word.All(ch => char.IsAsciiLetterOrDigit(ch) || ch == '_');

        /// <summary>Gets whether an identifier part names a system catalog, comparing after TrimEnd and ignoring case (Q1).</summary>
        /// <param name="text">The identifier part.</param>
        /// <returns>True for sys or INFORMATION_SCHEMA.</returns>
        private static bool IsSystemSchemaName(string text)
        {
            return SystemObjectRule.IsSystemSchema(text);
        }

        /// <summary>Parses a literal, parameter, NULL, CASE, CAST, CONVERT, parenthesised expression or subquery, built-in function call, or a column name.</summary>
        private void ParsePrimary()
        {
            var t = Peek();
            switch (t.Kind)
            {
                case SqlTokenKind.Number:
                case SqlTokenKind.StringLiteral:
                case SqlTokenKind.Parameter:
                    ParsePrimaryLiteralOrParameter();
                    return;
                case SqlTokenKind.QuotedIdentifier:
                    ParseName(isTable: false);
                    RefuseCallAfterName();
                    return;
                case SqlTokenKind.Punct when t.Text == "(":
                    Next();
                    if (IsWord(Peek(), "SELECT"))
                    {
                        ParseQueryExpr();
                    }
                    else
                    {
                        ParseExpr();
                    }

                    ExpectPunct(")");
                    return;
                case SqlTokenKind.Word:
                    ParseWordPrimary(t);
                    return;
                default:
                    throw Fail(t);
            }
        }

        /// <summary>Parses a word in operand position.</summary>
        /// <param name="t">The word token (not yet consumed).</param>
        private void ParseWordPrimary(SqlToken t)
        {
            if (IsWord(t, "NULL"))
            {
                Next();
                return;
            }

            if (IsWord(t, "CASE"))
            {
                ParseCase();
                return;
            }

            if (IsWord(t, "CAST") || IsWord(t, "TRY_CAST"))
            {
                Next();
                ExpectPunct("(");
                ParseExpr();
                ExpectWord("AS");
                ParseType();
                ExpectPunct(")");
                return;
            }

            if (IsWord(t, "CONVERT") || IsWord(t, "TRY_CONVERT"))
            {
                Next();
                ExpectPunct("(");
                ParseType();
                ExpectPunct(",");
                ParseExpr();
                if (TryPunct(","))
                {
                    var style = Next();
                    if (style.Kind != SqlTokenKind.Number)
                    {
                        throw Fail(style);
                    }
                }

                ExpectPunct(")");
                return;
            }

            if (IsPunct(Peek(1), "("))
            {
                if (!SqlWordLists.BuiltInFunctions.Contains(t.Text))
                {
                    throw Fail(t);
                }

                ParseFunction(t);
                return;
            }

            ParseName(isTable: false);
            RefuseCallAfterName();
        }

        /// <summary>Refuses "(" right after a name (a user-defined function call such as dbo.f(1) or [f](1)).</summary>
        private void RefuseCallAfterName()
        {
            if (IsPunct(Peek(), "("))
            {
                throw Fail(Peek());
            }
        }

        /// <summary>Parses a built-in function call with its arguments, special COUNT(*), date-part first argument and OVER clause.</summary>
        /// <param name="nameToken">The function name token (not yet consumed).</param>
        private void ParseFunction(SqlToken nameToken)
        {
            Next();
            ExpectPunct("(");
            var name = nameToken.Text;
            if (SqlWordLists.DatePartFunctions.Contains(name))
            {
                var part = Next();
                if (part.Kind != SqlTokenKind.Word || !SqlWordLists.DateParts.Contains(part.Text))
                {
                    throw Fail(part);
                }

                ExpectPunct(",");
            }

            if (IsPunct(Peek(), "*"))
            {
                if (!string.Equals(name, "COUNT", StringComparison.OrdinalIgnoreCase) && !string.Equals(name, "COUNT_BIG", StringComparison.OrdinalIgnoreCase))
                {
                    throw Fail(Peek());
                }

                Next();
            }
            else if (!IsPunct(Peek(), ")"))
            {
                if (SqlWordLists.AggregateFunctions.Contains(name) && IsWord(Peek(), "DISTINCT"))
                {
                    Next();
                }

                do
                {
                    ParseExpr();
                }
                while (TryPunct(","));
            }

            ExpectPunct(")");
            if (IsWord(Peek(), "OVER"))
            {
                if (!SqlWordLists.AggregateFunctions.Contains(name) && !SqlWordLists.WindowOnlyFunctions.Contains(name))
                {
                    throw Fail(Peek());
                }

                Next();
                ExpectPunct("(");
                if (IsWord(Peek(), "PARTITION"))
                {
                    Next();
                    ExpectWord("BY");
                    do
                    {
                        ParseExpr();
                    }
                    while (TryPunct(","));
                }

                if (IsWord(Peek(), "ORDER"))
                {
                    Next();
                    ExpectWord("BY");
                    ParseOrderItems();
                }

                ExpectPunct(")");
            }
            else if (SqlWordLists.WindowOnlyFunctions.Contains(name))
            {
                throw Fail(nameToken);
            }
        }

        /// <summary>Parses CASE [operand] WHEN ... THEN ... [ELSE ...] END.</summary>
        private void ParseCase()
        {
            ExpectWord("CASE");
            Enter();
            if (!IsWord(Peek(), "WHEN"))
            {
                ParseExpr();
            }

            do
            {
                ExpectWord("WHEN");
                ParseExpr();
                ExpectWord("THEN");
                ParseExpr();
            }
            while (IsWord(Peek(), "WHEN"));
            if (IsWord(Peek(), "ELSE"))
            {
                Next();
                ParseExpr();
            }

            ExpectWord("END");
            Leave();
        }

        /// <summary>Parses an allow-listed data type name with optional length, MAX, precision and scale.</summary>
        private void ParseType()
        {
            var t = Next();
            if (t.Kind != SqlTokenKind.Word || !SqlWordLists.AllowedTypes.Contains(t.Text))
            {
                throw Fail(t);
            }

            if (TryPunct("("))
            {
                var size = Next();
                if (!(size.Kind == SqlTokenKind.Number || (size.Kind == SqlTokenKind.Word && string.Equals(size.Text, "MAX", StringComparison.OrdinalIgnoreCase))))
                {
                    throw Fail(size);
                }

                if (TryPunct(","))
                {
                    var scale = Next();
                    if (scale.Kind != SqlTokenKind.Number)
                    {
                        throw Fail(scale);
                    }
                }

                ExpectPunct(")");
            }
        }

        /// <summary>Parses "expr [ASC|DESC] (, expr [ASC|DESC])*".</summary>
        private void ParseOrderItems()
        {
            do
            {
                ParseExpr();
                if (IsWord(Peek(), "ASC") || IsWord(Peek(), "DESC"))
                {
                    Next();
                }
            }
            while (TryPunct(","));
        }

        /// <summary>Consumes a number, string literal or parameter; a parameter must be declared (R5).</summary>
        private void ParsePrimaryLiteralOrParameter()
        {
            var t = Next();
            if (t.Kind == SqlTokenKind.Parameter)
            {
                if (!_declared.Contains(t.Text))
                {
                    throw new Refusal(ParameterNotDeclared, t.Position);
                }

                _used.Add(t.Text);
            }
        }

        /// <summary>Parses a one- or two-part name (R4); star after a dot is refused (R6), a third part is refused.</summary>
        /// <param name="isTable">True for a table or view reference (adds the sys, INFORMATION_SCHEMA, sys* and spt_* object refusals).</param>
        /// <returns>The name as written: the part texts joined by a dot.</returns>
        private string ParseName(bool isTable)
        {
            var parts = new List<SqlToken>();
            parts.Add(ParseNamePart());
            while (IsPunct(Peek(), "."))
            {
                var dot = Next();
                if (IsPunct(Peek(), "*"))
                {
                    throw Fail(Peek());
                }

                parts.Add(ParseNamePart());
                if (parts.Count > 2)
                {
                    throw Fail(dot);
                }
            }

            foreach (var part in parts)
            {
                if (IsSystemSchemaName(part.Text))
                {
                    throw Fail(part);
                }
            }

            if (isTable)
            {
                if (SystemObjectRule.HasSystemObjectPrefix(parts[^1].Text))
                {
                    throw Fail(parts[^1]);
                }
            }

            return string.Join('.', parts.Select(p => p.Text));
        }

        /// <summary>Parses one name part: a delimited identifier, or a bare word that is not reserved, a keyword or dangerous.</summary>
        /// <returns>The part token.</returns>
        private SqlToken ParseNamePart()
        {
            var t = Next();
            if (t.Kind == SqlTokenKind.QuotedIdentifier || (t.Kind == SqlTokenKind.Word && !SqlWordLists.IsNeverIdentifier(t.Text)))
            {
                return t;
            }

            throw Fail(t);
        }

        /// <summary>Parses a bare or delimited identifier used as an alias, CTE or column-list name.</summary>
        private void ParseSimpleIdentifier()
        {
            var t = Next();
            if (!(t.Kind == SqlTokenKind.QuotedIdentifier || (t.Kind == SqlTokenKind.Word && !SqlWordLists.IsNeverIdentifier(t.Text))))
            {
                throw Fail(t);
            }

            if (IsSystemSchemaName(t.Text))
            {
                throw Fail(t);
            }
        }

        /// <summary>Raises the nesting depth and refuses past the maximum.</summary>
        private void Enter()
        {
            if (++_depth > MaxDepth)
            {
                throw Fail(_index < _tokens.Count ? _tokens[_index] : _tokens[^1]);
            }
        }

        /// <summary>Lowers the nesting depth.</summary>
        private void Leave() => _depth--;

        /// <summary>Gets the token <paramref name="offset"/> places ahead, or an end marker past the end.</summary>
        /// <param name="offset">Zero for the next token.</param>
        /// <returns>The token; at the end a Punct token with empty text at the end position.</returns>
        private SqlToken Peek(int offset = 0) =>
            _index + offset < _tokens.Count ? _tokens[_index + offset] : new SqlToken(SqlTokenKind.Punct, string.Empty, _tokens.Count == 0 ? 0 : _tokens[^1].Position + 1);

        /// <summary>Consumes and returns the next token; at the end it refuses.</summary>
        private SqlToken Next()
        {
            if (_index >= _tokens.Count)
            {
                throw Fail(Peek());
            }

            return _tokens[_index++];
        }

        /// <summary>Consumes the next token when it is the given punctuation.</summary>
        /// <param name="text">The punctuation.</param>
        /// <returns>True when consumed.</returns>
        private bool TryPunct(string text)
        {
            if (!IsPunct(Peek(), text))
            {
                return false;
            }

            _index++;
            return true;
        }

        /// <summary>Consumes the given punctuation or refuses.</summary>
        /// <param name="text">The punctuation.</param>
        private void ExpectPunct(string text)
        {
            if (!TryPunct(text))
            {
                throw Fail(Peek());
            }
        }

        /// <summary>Consumes the given keyword or refuses.</summary>
        /// <param name="word">The keyword.</param>
        private void ExpectWord(string word)
        {
            if (!IsWord(Peek(), word))
            {
                throw Fail(Peek());
            }

            _index++;
        }

        /// <summary>Consumes one of two keywords or refuses.</summary>
        /// <param name="a">First keyword.</param>
        /// <param name="b">Second keyword.</param>
        private void ExpectOneOfWords(string a, string b)
        {
            if (!IsWord(Peek(), a) && !IsWord(Peek(), b))
            {
                throw Fail(Peek());
            }

            _index++;
        }

        /// <summary>Gets whether a token is the given bare word (case-insensitive).</summary>
        private static bool IsWord(SqlToken t, string word) => t.Kind == SqlTokenKind.Word && string.Equals(t.Text, word, StringComparison.OrdinalIgnoreCase);

        /// <summary>Gets whether a token is the given punctuation.</summary>
        private static bool IsPunct(SqlToken t, string text) => t.Kind == SqlTokenKind.Punct && string.Equals(t.Text, text, StringComparison.Ordinal);

        /// <summary>Builds the refusal for an unexpected token.</summary>
        private static Refusal Fail(SqlToken t) => new(SqlLexer.NotReadOnly, t.Position);
    }
}
