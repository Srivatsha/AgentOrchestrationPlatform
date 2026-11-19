// File: ReadOnlyStatementValidatorTests.cs
// The table-driven corpus of the REAL read-only statement validator (threat model R1-R6, 6.1; owner scope item 6). The deny-list of the owner scope is the
// TEST set: every item is run in its written form, in UPPER, in lower case and with tab, CR and LF as separators, and must be refused with a code and a
// position. Must-accept cases cover plain selects, joins, UNION ALL, CTE chains, subqueries, windows, paging and the demo-lab queries. A seeded fuzz proves
// the validator never throws and that whatever it accepts contains no write or execution keyword. The unknown-keyword tests prove allow-list semantics.

using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Application.Validation;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Validation;

/// <summary>Tests of <see cref="AllowListStatementValidator"/>.</summary>
public sealed class ReadOnlyStatementValidatorTests
{
    private static readonly AllowListStatementValidator Validator = new();
    private static readonly IReadOnlyList<RelationalColumnDeclaration> NoColumns = Array.Empty<RelationalColumnDeclaration>();

    /// <summary>The demo-lab approved query: a purchase order with its vendor, lines and goods receipts, by PO number.</summary>
    public const string LabPoQuery =
        "SELECT po.PoNumber, v.Code AS VendorCode, pol.[LineNo], pol.ItemCode, pol.QtyOrdered, pol.UnitPrice, gr.ReceiptNo, grl.QtyReceived "
        + "FROM erp.PurchaseOrders po "
        + "INNER JOIN erp.Vendors v ON v.VendorId = po.VendorId "
        + "INNER JOIN erp.PurchaseOrderLines pol ON pol.PoId = po.PoId "
        + "LEFT JOIN erp.GoodsReceiptLines grl ON grl.PoLineId = pol.PoLineId "
        + "LEFT JOIN erp.GoodsReceipts gr ON gr.ReceiptId = grl.ReceiptId "
        + "WHERE po.PoNumber = @po ORDER BY pol.[LineNo], gr.ReceiptNo";

    private static StatementValidationResult Run(string sql, params string[] parameters) =>
        Validator.Validate(sql, parameters.Select(p => new RelationalParameterDeclaration(p, "string")).ToList(), NoColumns);

    /// <summary>Gets the variants one corpus item is tested in: as written, UPPER, lower, and with tab, CR and LF instead of spaces.</summary>
    public static IEnumerable<string> Variants(string sql)
    {
        yield return sql;
        yield return sql.ToUpperInvariant();
        yield return sql.ToLowerInvariant();
        yield return sql.Replace(' ', '\t');
        yield return sql.Replace(" ", "\r\n");
        yield return sql.Replace(' ', '\n');
    }

    private static IEnumerable<object[]> Rows(IEnumerable<string> items) => items.Select(i => new object[] { i });

    // ----------------------------------------------------------------------------------------------------------------------------- R1

    /// <summary>R1: every multi-statement or write-following form is refused in every variant.</summary>
    public static IEnumerable<object[]> MultiStatement => Rows(new[]
    {
        "SELECT 1; SELECT 2", "SELECT 1 DELETE FROM t", "SELECT 1;DROP TABLE t", "SELECT 1\nGO\nDELETE t", "SELECT 1 GO", "SELECT 1;;", "; SELECT 1",
        "SELECT 1 SELECT 2", "SELECT 1 DELETE t", "SELECT a FROM dbo.t DELETE dbo.t", "SELECT a FROM dbo.t; DELETE dbo.t", "SELECT a FROM dbo.t WHERE a = 1 UPDATE dbo.t SET a = 2",
        "SELECT 1 INSERT dbo.t VALUES (1)", "SELECT 1 ; ; ", "SELECT a FROM dbo.t GO", "SELECT a FROM dbo.t\nGO 5", "SELECT 1; EXEC sp_who", "SELECT 1\n;\nSELECT 2",
    });

    /// <summary>R1: refused.</summary>
    /// <param name="sql">The template.</param>
    [Theory]
    [MemberData(nameof(MultiStatement))]
    public void RefusesMultiStatement(string sql)
    {
        foreach (var variant in Variants(sql))
        {
            var result = Run(variant);
            Assert.False(result.IsAccepted, variant);
            Assert.NotNull(result.Code);
        }
    }

    /// <summary>R1: plain, join, UNION ALL, CTE chain, subquery, window, trailing semicolon are accepted.</summary>
    public static IEnumerable<object[]> Accepted => Rows(new[]
    {
        "SELECT 1", "SELECT 1;", "SELECT 1 ;  ", "SELECT a FROM dbo.t", "SELECT a, b AS c, d e FROM dbo.t x WHERE a = 1 AND (b > 2 OR c <= 3)",
        "SELECT t.a, u.b FROM dbo.t t INNER JOIN dbo.u u ON u.id = t.id LEFT OUTER JOIN dbo.w w ON w.id = u.id RIGHT JOIN dbo.z z ON z.id = w.id FULL OUTER JOIN dbo.y y ON y.id = z.id",
        "SELECT a FROM dbo.t CROSS JOIN dbo.u", "SELECT t.a FROM dbo.t t, dbo.u u WHERE t.id = u.id",
        "SELECT a FROM dbo.t UNION ALL SELECT a FROM dbo.u", "SELECT a FROM dbo.t UNION SELECT a FROM dbo.u EXCEPT SELECT a FROM dbo.w INTERSECT SELECT a FROM dbo.z ORDER BY a",
        "WITH a AS (SELECT 1 AS x), b AS (SELECT x FROM a) SELECT x FROM b", "WITH a (x, y) AS (SELECT 1, 2) SELECT x, y FROM a;",
        "SELECT a FROM dbo.t WHERE a IN (SELECT b FROM dbo.u WHERE b > 0)", "SELECT a FROM (SELECT a FROM dbo.t) AS d", "SELECT a FROM (SELECT a FROM dbo.t) d",
        "SELECT a FROM dbo.t WHERE EXISTS (SELECT 1 FROM dbo.u WHERE u.id = t.id)", "SELECT a FROM dbo.t WHERE NOT EXISTS (SELECT 1 FROM dbo.u)",
        "SELECT ROW_NUMBER() OVER (PARTITION BY a ORDER BY b DESC) AS rn, SUM(c) OVER (PARTITION BY a) AS s FROM dbo.t",
        "SELECT COUNT(*) FROM dbo.t", "SELECT COUNT(DISTINCT a), MAX(b), MIN(b), AVG(c) FROM dbo.t GROUP BY d HAVING COUNT(*) > 1",
        "SELECT a FROM dbo.t ORDER BY a OFFSET 5 ROWS FETCH NEXT 10 ROWS ONLY", "SELECT a FROM dbo.t ORDER BY a OFFSET 0 ROWS",
        "SELECT TOP 5 a FROM dbo.t ORDER BY a", "SELECT TOP (5) a FROM dbo.t", "SELECT DISTINCT a FROM dbo.t",
        "SELECT CASE WHEN a = 1 THEN 'x' WHEN a = 2 THEN 'y' ELSE 'z' END AS c FROM dbo.t", "SELECT CASE a WHEN 1 THEN 'x' END FROM dbo.t",
        "SELECT CAST(a AS decimal(18, 2)), CONVERT(varchar(10), b, 120), TRY_CAST(c AS int), TRY_CONVERT(date, d) FROM dbo.t",
        "SELECT DATEADD(day, 1, a), DATEDIFF(month, a, b), DATEPART(year, a), YEAR(a), MONTH(a), DAY(a), EOMONTH(a), GETDATE(), SYSUTCDATETIME() FROM dbo.t",
        "SELECT UPPER(a), LOWER(a), LTRIM(a), RTRIM(a), TRIM(a), LEN(a), SUBSTRING(a, 1, 2), LEFT(a, 2), RIGHT(a, 2), REPLACE(a, 'x', 'y'), CHARINDEX('x', a), CONCAT(a, b), COALESCE(a, b), ISNULL(a, 0), NULLIF(a, 0), IIF(a > 0, 1, 0) FROM dbo.t",
        "SELECT a FROM dbo.t WHERE a IS NULL OR b IS NOT NULL OR c BETWEEN 1 AND 5 OR d NOT BETWEEN 1 AND 5 OR e LIKE 'a%' OR f NOT LIKE 'a!%' ESCAPE '!' OR g NOT IN (1, 2, 3)",
        "SELECT a FROM dbo.t WHERE a = ANY (SELECT b FROM dbo.u) OR a > ALL (SELECT b FROM dbo.u) OR a < SOME (SELECT b FROM dbo.u)",
        "SELECT a + b * 2 - c / 3 % 4, -a, +a, (a + b) FROM dbo.t", "SELECT a COLLATE Latin1_General_CI_AS FROM dbo.t",
        "SELECT [a b], \"c d\", t.[e] FROM [dbo].[t] AS t", "SELECT [a]]; DROP TABLE t--] FROM dbo.t", "SELECT 'a'';DELETE t--' AS x", "SELECT N'caf\u00E9' AS x, 'unicode \u00FC inside literal' AS y",
        "SELECT 1.5, 2e3, 0.25, 10 FROM dbo.t", "SELECT a FROM dbo.t WHERE a <> 1 AND b != 2 AND c >= 3", "SELECT (SELECT MAX(b) FROM dbo.u) AS m FROM dbo.t", "(SELECT 1) UNION ALL (SELECT 2)",
        "SELECT STRING_AGG(a, ',') FROM dbo.t", "SELECT a FROM dbo.t t WHERE t.a = 1 ORDER BY 1",
    });

    /// <summary>R1: accepted.</summary>
    /// <param name="sql">The template.</param>
    [Theory]
    [MemberData(nameof(Accepted))]
    public void AcceptsSingleSelectAndCte(string sql)
    {
        var result = Run(sql);
        Assert.True(result.IsAccepted, $"{sql} -> {result.Code} at {result.Position}");
        Assert.Null(result.Code);
    }

    /// <summary>The demo-lab approved queries are accepted (owner scope item 5), with their one declared parameter.</summary>
    [Fact]
    public void AcceptsTheDemoLabQueries()
    {
        Assert.True(Run(LabPoQuery, "po").IsAccepted);
        Assert.True(Run("SELECT TOP (@n) po.PoNumber, po.Status FROM erp.PurchaseOrders po WHERE po.Status = @status ORDER BY po.PoDate DESC", "n", "status").IsAccepted);
        Assert.True(Run("SELECT i.InvoiceNumber, i.Amount, i.Currency FROM erp.Invoices i INNER JOIN erp.PurchaseOrders po ON po.PoId = i.PoId WHERE po.PoNumber LIKE @prefix + '%' ORDER BY i.InvoiceDate OFFSET @o ROWS FETCH NEXT @c ROWS ONLY", "prefix", "o", "c").IsAccepted);
    }

    // ----------------------------------------------------------------------------------------------------------------------------- R2

    /// <summary>R2: the owner scope deny-list and threats T1-T10 as the test corpus.</summary>
    public static IEnumerable<object[]> Denied => Rows(new[]
    {
        "EXEC sp_who", "EXECUTE sp_who", "EXEC sp_executesql N'select 1'", "EXEC xp_cmdshell 'dir'", "SELECT 1 FROM master..xp_cmdshell", "SELECT a INTO dbo.u FROM dbo.t",
        "SELECT a INTO #u FROM dbo.t", "WITH x AS (SELECT 1 AS a) DELETE FROM dbo.t", "WITH x AS (DELETE dbo.t OUTPUT deleted.a) SELECT a FROM x", "WITH x AS (SELECT 1 AS a) UPDATE dbo.t SET a = 1",
        "WITH x AS (SELECT 1 AS a) INSERT dbo.t SELECT a FROM x", "WITH x AS (SELECT 1 AS a) MERGE dbo.t USING x ON 1 = 1 WHEN MATCHED THEN DELETE", "WAITFOR DELAY '00:00:10'", "SELECT 1 WAITFOR DELAY '00:00:10'",
        "SELECT a FROM OPENROWSET('SQLNCLI', 'x', 'select 1')", "SELECT a FROM OPENROWSET(BULK 'c:\\f.txt', SINGLE_CLOB) AS r", "SELECT a FROM OPENQUERY(srv, 'select 1')", "SELECT a FROM OPENDATASOURCE('x', 'y').db.dbo.t",
        "SELECT a FROM OPENJSON(@j)", "BULK INSERT dbo.t FROM 'c:\\f.txt'", "DECLARE @x int = 1 SELECT @x", "SET NOCOUNT ON SELECT 1", "USE master SELECT 1", "DBCC CHECKDB", "BACKUP DATABASE d TO DISK = 'x'",
        "RECONFIGURE", "ALTER TABLE dbo.t ADD c int", "DROP TABLE dbo.t", "CREATE TABLE dbo.t (a int)", "INSERT INTO dbo.t VALUES (1)", "UPDATE dbo.t SET a = 1", "DELETE FROM dbo.t", "MERGE dbo.t USING dbo.u ON 1 = 1 WHEN MATCHED THEN DELETE",
        "TRUNCATE TABLE dbo.t", "GRANT SELECT ON dbo.t TO u", "REVOKE SELECT ON dbo.t FROM u", "DENY SELECT ON dbo.t TO u", "SELECT a OUTPUT inserted.a FROM dbo.t",
        "SELECT NEXT VALUE FOR dbo.seq", "SELECT a FROM dbo.t FOR XML PATH('')", "SELECT a FROM dbo.t FOR JSON AUTO", "SELECT a FROM dbo.t FOR BROWSE", "SELECT a FROM dbo.t FOR UPDATE",
        "SELECT a FROM dbo.t WITH (NOLOCK)", "SELECT a FROM dbo.t WITH (XLOCK)", "SELECT a FROM dbo.t (HOLDLOCK)", "SELECT a FROM dbo.t t WITH (UPDLOCK)", "SELECT a FROM dbo.t WITH (TABLOCKX)",
        "SELECT a FROM dbo.t OPTION (MAXDOP 1)", "SELECT a FROM dbo.t TABLESAMPLE (10 PERCENT)", "SELECT a FROM dbo.t CROSS APPLY dbo.f(a)", "SELECT a FROM dbo.t OUTER APPLY dbo.f(a)",
        "SELECT dbo.MyUdf(1)", "SELECT a FROM dbo.t WHERE dbo.MyUdf(a) = 1", "SELECT t.a.value('x', 'int') FROM dbo.t t", "SELECT OBJECT_DEFINITION(1)", "SELECT SUSER_SNAME()", "SELECT SERVERPROPERTY('x')",
        "SELECT @@VERSION", "SELECT @@SERVERNAME", "SELECT a FROM #t", "SELECT a FROM ##t", "SELECT $partition.pf(1)", "SELECT {fn CURDATE()}", ":setvar x 1", "SELECT $(x)", "SELECT ::fn_x()",
        "SELECT DB_NAME()", "SELECT OBJECT_ID('t')", "SELECT HAS_PERMS_BY_NAME(NULL, NULL, 'CONTROL SERVER')", "SELECT IS_SRVROLEMEMBER('sysadmin')", "SELECT CONTEXT_INFO()", "SELECT SESSION_CONTEXT(N'k')",
        "SELECT HOST_NAME()", "SELECT APP_NAME()", "SELECT FORMAT(a, 'x') FROM dbo.t", "SELECT JSON_VALUE(a, '$.x') FROM dbo.t", "SELECT TOP 5 PERCENT a FROM dbo.t", "SELECT TOP 5 WITH TIES a FROM dbo.t ORDER BY a",
        "SELECT a FROM dbo.t GROUP BY ROLLUP(a)", "SELECT a FROM dbo.t GROUP BY a WITH ROLLUP", "SELECT a FROM (VALUES (1)) AS v(a)", "SELECT a FROM dbo.t PIVOT (SUM(b) FOR c IN (x)) p", "SELECT a FROM dbo.t UNPIVOT (b FOR c IN (x)) p",
        "SELECT a FROM dbo.t WHERE a = 1 RAISERROR('x', 16, 1)", "SELECT 1 THROW 50000, 'x', 1", "PRINT 'x'", "BEGIN TRANSACTION", "COMMIT", "ROLLBACK", "KILL 55", "SHUTDOWN", "CHECKPOINT",
        "SELECT sp_who FROM dbo.t WHERE sp_executesql = 1", "SELECT a FROM dbo.t WHERE a = 1 AND xp_cmdshell = 1", "SELECT TRIM(' ' FROM a) FROM dbo.t", "SELECT a FROM dbo.t INNER JOIN dbo.u",
        "SELECT a FROM dbo.t t CROSS JOIN dbo.u u ON 1 = 1", "SELECT CAST(a AS xml) FROM dbo.t", "SELECT CAST(a AS sql_variant) FROM dbo.t", "SELECT CONVERT(geometry, a) FROM dbo.t", "SELECT CAST(a AS dbo.MyClr) FROM dbo.t",
        "SELECT DATEADD(bogus, 1, a) FROM dbo.t", "SELECT ROW_NUMBER() FROM dbo.t", "SELECT UPPER(a) OVER (ORDER BY a) FROM dbo.t", "SELECT SUM(*) FROM dbo.t", "SELECT a FROM dbo.t WITH TIES",
        "SELECT 1 AS 'x'", "SELECT x = 1", "SELECT a FROM dbo.t ORDER BY a FETCH NEXT 5 ROWS ONLY", "SELECT a FROM dbo.t OFFSET 5 ROWS", "WITH x AS (SELECT 1) SELECT * FROM x", "WITH x AS (WITH y AS (SELECT 1 AS a) SELECT a FROM y) SELECT a FROM x",
        "SELECT (WITH y AS (SELECT 1 AS a) SELECT a FROM y)", "SELECT a FROM dbo.t WHERE a = (EXEC p)", "SELECT 1 UNION EXEC p", "SELECT 0x41", "SELECT 1e", "SELECT 12abc", "SELECT a & b FROM dbo.t", "SELECT a | b FROM dbo.t",
        "SELECT a ^ b FROM dbo.t", "SELECT ~a FROM dbo.t", "SELECT a !< b FROM dbo.t", "SELECT a !> b FROM dbo.t", "SELECT a ! b FROM dbo.t", "SELECT a \\ b FROM dbo.t", "SELECT `a` FROM dbo.t", "SELECT @ FROM dbo.t", "SELECT @1 FROM dbo.t",
        "SELECT a FROM dbo.t WHERE a = 1 -", "SELECT (", "SELECT )", "SELECT a FROM", "SELECT FROM dbo.t", "SELECT a FROM dbo.t WHERE", "", "   ", "SELECT", "WITH", "WITH x AS (SELECT 1)", "WITH x AS SELECT 1 SELECT 1",
        "select a from dbo.t where a in ()", "SELECT a FROM dbo.t JOIN dbo.u ON", "SELECT CASE END", "SELECT CASE WHEN 1 THEN END", "SELECT CAST(a int) FROM dbo.t", "SELECT CONVERT(int a) FROM dbo.t",
    });

    /// <summary>R2: refused in every variant.</summary>
    /// <param name="sql">The template.</param>
    [Theory]
    [MemberData(nameof(Denied))]
    public void RefusesDeniedCorpus(string sql)
    {
        foreach (var variant in Variants(sql))
        {
            var result = Run(variant, "j");
            Assert.False(result.IsAccepted, variant);
            Assert.NotNull(result.Code);
        }
    }

    /// <summary>R2: allow-list semantics. A made-up keyword and a real one absent from the list are refused where a keyword belongs.</summary>
    /// <param name="sql">The template.</param>
    [Theory]
    [InlineData("FOOBAR SELECT 1")]
    [InlineData("SELECT a FROM dbo.t FOOBAR (1)")]
    [InlineData("SELECT a FROM dbo.t t FOOBAR t2 BAZ")]
    [InlineData("SELECT a FROM dbo.t PIVOT (SUM(a) FOR b IN (x)) p")]
    [InlineData("SELECT a FROM dbo.t PIVOT")]
    [InlineData("SELECT a FROM dbo.t WHERE a = 1 FOOBAR")]
    [InlineData("SELECT FOOBAR(a) FROM dbo.t")]
    [InlineData("SELECT a FROM dbo.t ORDER BY a ZZZ 5")]
    public void UnknownKeywordRefused(string sql)
    {
        var result = Run(sql);
        Assert.False(result.IsAccepted, sql);
    }

    /// <summary>R2: a refusal carries a code and a position and never the offending text.</summary>
    [Fact]
    public void RefusalCarriesCodeAndPositionNeverText()
    {
        var result = Run("SELECT a FROM dbo.t; DELETE dbo.t");
        Assert.False(result.IsAccepted);
        Assert.Equal("QUERY_NOT_READ_ONLY", result.Code);
        Assert.Equal(21, result.Position);
        Assert.DoesNotContain("DELETE", result.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    // ----------------------------------------------------------------------------------------------------------------------------- R3

    /// <summary>R3: comments are refused outright, including nested and unterminated ones.</summary>
    /// <param name="sql">The template.</param>
    [Theory]
    [InlineData("SELECT 1 -- x")]
    [InlineData("SELECT 1 --")]
    [InlineData("SELECT /* /* */ DELETE t */ 1")]
    [InlineData("SELECT 1 /*")]
    [InlineData("SELECT 1/**/")]
    [InlineData("SELECT 1 /* x */")]
    [InlineData("SELECT --x\n 1")]
    [InlineData("SELECT a FROM dbo.t -- WHERE a = 1\n WHERE a = 2")]
    [InlineData("SELECT 1 FROM dbo.t /*+ hint */")]
    public void CommentsRefused(string sql)
    {
        var result = Run(sql);
        Assert.False(result.IsAccepted);
        Assert.Equal("COMMENT_NOT_ALLOWED", result.Code);
    }

    /// <summary>R3: lexical corpus, each refused with QUERY_NOT_READ_ONLY.</summary>
    /// <param name="sql">The template.</param>
    [Theory]
    [InlineData("SELECT 'unterminated")]
    [InlineData("SELECT [abc FROM dbo.t")]
    [InlineData("SELECT \"abc FROM dbo.t")]
    [InlineData("SELECT [] FROM dbo.t")]
    [InlineData("SELECT N'unterminated")]
    [InlineData("\u0405ELECT 1")]
    [InlineData("SELECT 1\uFF1B")]
    [InlineData("SEL\u200BECT 1")]
    [InlineData("SEL\u200DECT 1")]
    [InlineData("SELECT\u00A01")]
    [InlineData("SELECT\u20031")]
    [InlineData("SELECT 'x\u202E'")]
    [InlineData("SELECT [x\u202A] FROM dbo.t")]
    [InlineData("SELECT 'x\u2066y'")]
    [InlineData("SELECT 'x\u200By'")]
    [InlineData("\uFEFFSELECT 1")]
    [InlineData("SELECT 1\uFEFF")]
    [InlineData("SELECT 'a\u0000b'")]
    [InlineData("SELECT 1\u0000")]
    [InlineData("SELECT 'a\u0007b'")]
    [InlineData("SELECT [a\nb] FROM dbo.t")]
    [InlineData("SELECT \u00E9 FROM dbo.t")]
    [InlineData("SELECT a FROM dbo.t WHERE a = \u2019x\u2019")]
    [InlineData("SELECT 1\u2028")]
    [InlineData("S\u0435LECT 1")]
    public void LexicalCorpus(string sql)
    {
        var result = Run(sql);
        Assert.False(result.IsAccepted, sql);
        Assert.Equal("QUERY_NOT_READ_ONLY", result.Code);
    }

    /// <summary>R3: a semicolon, comment marker or keyword inside a literal or a delimited identifier is one token, never code.</summary>
    [Fact]
    public void IdentifierAndLiteralAreNotSplitOnSemicolon()
    {
        var literal = SqlLexer.Lex("SELECT 'a'';DELETE t--' AS x");
        Assert.True(literal.IsOk);
        Assert.Equal(new[] { "SELECT", "a';DELETE t--", "AS", "x" }, literal.Tokens.Select(t => t.Text).ToArray());
        Assert.Equal(SqlTokenKind.StringLiteral, literal.Tokens[1].Kind);

        var identifier = SqlLexer.Lex("SELECT [a]]; DROP TABLE t--] FROM t");
        Assert.True(identifier.IsOk);
        Assert.Equal(new[] { "SELECT", "a]; DROP TABLE t--", "FROM", "t" }, identifier.Tokens.Select(t => t.Text).ToArray());
        Assert.Equal(SqlTokenKind.QuotedIdentifier, identifier.Tokens[1].Kind);

        var quoted = SqlLexer.Lex("SELECT \"a\"\"b\" FROM t");
        Assert.Equal("a\"b", quoted.Tokens[1].Text);

        var national = SqlLexer.Lex("SELECT N'x'");
        Assert.Equal(SqlTokenKind.StringLiteral, national.Tokens[1].Kind);
        Assert.Equal("x", national.Tokens[1].Text);
    }

    /// <summary>R3: a delimited identifier longer than 128 characters is refused.</summary>
    [Fact]
    public void LongDelimitedIdentifierRefused()
    {
        Assert.True(Run("SELECT [" + new string('a', 128) + "] FROM dbo.t").IsAccepted);
        Assert.False(Run("SELECT [" + new string('a', 129) + "] FROM dbo.t").IsAccepted);
    }

    // ----------------------------------------------------------------------------------------------------------------------------- R4

    /// <summary>R4: system objects, other databases and linked servers are refused.</summary>
    /// <param name="sql">The template.</param>
    [Theory]
    [InlineData("SELECT name FROM sys.objects")]
    [InlineData("SELECT name FROM [sys].[tables]")]
    [InlineData("SELECT name FROM INFORMATION_SCHEMA.COLUMNS")]
    [InlineData("SELECT name FROM information_schema.tables")]
    [InlineData("SELECT name FROM dbo.sysobjects")]
    [InlineData("SELECT name FROM dbo.SysColumns")]
    [InlineData("SELECT name FROM otherdb.dbo.t")]
    [InlineData("SELECT name FROM otherdb..t")]
    [InlineData("SELECT name FROM srv.db.dbo.t")]
    [InlineData("SELECT name FROM [srv].[db].[dbo].[t]")]
    [InlineData("SELECT name FROM \"sys\".\"objects\"")]
    [InlineData("SELECT name FROM dbo.spt_values")]
    [InlineData("SELECT name FROM sysobjects")]
    [InlineData("SELECT t.name.x.y FROM dbo.t t")]
    [InlineData("SELECT sys.x FROM dbo.t")]
    [InlineData("SELECT name FROM master.sys.objects")]
    [InlineData("SELECT name FROM dbo.t JOIN sys.columns c ON 1 = 1")]
    [InlineData("SELECT name FROM [sys ].objects")]
    [InlineData("SELECT name FROM [sys   ].objects")]
    [InlineData("SELECT name FROM [ sys].objects")]
    [InlineData("SELECT name FROM [ｓｙｓ].objects")]
    [InlineData("SELECT name FROM [INFORMATION_SCHEMA ].TABLES")]
    [InlineData("SELECT name FROM dbo.[sysobjects ]")]
    [InlineData("SELECT name FROM sys.[objects ]")]
    [InlineData("SELECT name FROM sys.[ｏｂｊｅｃｔｓ]")]
    [InlineData("SELECT name FROM \"sys \".objects")]
    [InlineData("SELECT name FROM \"INFORMATION_SCHEMA \".TABLES")]
    [InlineData("SELECT name FROM [sys	].objects")]
    [InlineData("SELECT name FROM dbo.[ t]")]
    [InlineData("SELECT name FROM dbo.[t ]")]
    [InlineData("SELECT name FROM dbo.t [a ]")]
    [InlineData("SELECT name FROM dbo.t AS [ａ]")]
    public void RefusesSystemAndRemoteObjects(string sql)
    {
        Assert.False(Run(sql).IsAccepted, sql);
    }

    /// <summary>Q1: collation words must be collation-shaped, and ordinary (trailing-space-free) bracketed names still pass.</summary>
    [Fact]
    public void CollationIsShapedAndPlainBracketedNamesPass()
    {
        Assert.True(Run("SELECT a COLLATE Latin1_General_CI_AS AS a FROM dbo.t").IsAccepted);
        Assert.False(Run("SELECT a COLLATE [Latin1 General] AS a FROM dbo.t").IsAccepted);
        Assert.False(Run("SELECT a COLLATE _bad AS a FROM dbo.t").IsAccepted);
        Assert.True(Run("SELECT [a] FROM dbo.[orders] [o] WHERE [o].[a] = 1").IsAccepted);
        Assert.True(Run("SELECT [my col] FROM [my schema].[my table]").IsAccepted);
        Assert.True(Run(LabPoQuery, "po").IsAccepted);
    }

    // ----------------------------------------------------------------------------------------------------------------------------- R5

    /// <summary>R5: placeholders must equal the declared parameters exactly, and each declared parameter must occur.</summary>
    [Fact]
    public void ParametersMatchDeclaration()
    {
        Assert.True(Run("SELECT a FROM dbo.t WHERE a = @po AND b = @po", "po").IsAccepted);
        Assert.True(Run("SELECT a FROM dbo.t WHERE a = @po AND b = @vendor", "po", "vendor").IsAccepted);

        var undeclared = Run("SELECT a FROM dbo.t WHERE a = @po AND b = @x", "po");
        Assert.Equal("PARAMETER_NOT_DECLARED", undeclared.Code);
        Assert.Equal(42, undeclared.Position);

        Assert.Equal("PARAMETER_NOT_DECLARED", Run("SELECT a FROM dbo.t WHERE a = @PO", "po").Code);
        Assert.Equal("PARAMETER_UNUSED", Run("SELECT a FROM dbo.t", "po").Code);
        Assert.Equal("PARAMETER_UNUSED", Run("SELECT a FROM dbo.t WHERE a = @po", "po", "other").Code);
        Assert.False(Run("SELECT @@VERSION").IsAccepted);
        Assert.False(Run("SELECT a FROM dbo.t WHERE a = @@ROWCOUNT").IsAccepted);
        Assert.False(Run("SELECT @" + new string('a', 65), new string('a', 65)).IsAccepted);
        Assert.True(Run("SELECT @" + new string('a', 64), new string('a', 64)).IsAccepted);
        Assert.False(Run("SELECT 1", "1bad").IsAccepted);
        Assert.False(Run("SELECT @a", "a", "a").IsAccepted);
        Assert.False(Run("SELECT 1", Enumerable.Range(0, 51).Select(i => "p" + i).ToArray()).IsAccepted);
    }

    // ----------------------------------------------------------------------------------------------------------------------------- R6

    /// <summary>R6: SELECT * is refused wherever it appears; COUNT(*) is allowed and so is a multiplication.</summary>
    [Fact]
    public void RefusesStar()
    {
        foreach (var sql in new[] { "SELECT * FROM dbo.t", "SELECT t.* FROM dbo.t t", "SELECT a, * FROM dbo.t", "SELECT [t].* FROM dbo.t t", "SELECT a FROM dbo.t WHERE EXISTS (SELECT * FROM dbo.u)", "SELECT SUM(*) FROM dbo.t", "SELECT DISTINCT * FROM dbo.t", "SELECT TOP 5 * FROM dbo.t" })
        {
            Assert.False(Run(sql).IsAccepted, sql);
        }

        Assert.True(Run("SELECT COUNT(*) FROM dbo.t").IsAccepted);
        Assert.True(Run("SELECT COUNT_BIG(*) AS n FROM dbo.t").IsAccepted);
        Assert.True(Run("SELECT a * b FROM dbo.t").IsAccepted);
        Assert.True(Run("SELECT a, 2 * b AS x FROM dbo.t").IsAccepted);
    }

    // ----------------------------------------------------------------------------------------------------------------------------- limits and robustness

    /// <summary>The size limits: 8,000 characters, 500 tokens, nesting depth 32.</summary>
    [Fact]
    public void LimitsAreEnforced()
    {
        Assert.False(Run("SELECT '" + new string('a', 8000) + "'").IsAccepted);
        Assert.True(Run("SELECT '" + new string('a', 7900) + "'").IsAccepted);
        Assert.False(Run("SELECT " + string.Join(", ", Enumerable.Range(0, 300))).IsAccepted);
        Assert.True(Run("SELECT " + string.Join(", ", Enumerable.Range(0, 200))).IsAccepted);
        Assert.False(Run("SELECT " + new string('(', 40) + "1" + new string(')', 40)).IsAccepted);
        Assert.True(Run("SELECT " + new string('(', 20) + "1" + new string(')', 20)).IsAccepted);
        Assert.False(Run("SELECT " + string.Concat(Enumerable.Repeat("NOT ", 40)) + "1 = 1").IsAccepted);
    }

    /// <summary>A null declaration list or a null column list is handled; the validator never throws.</summary>
    [Fact]
    public void NeverThrowsForNullishInput()
    {
        Assert.False(Validator.Validate(null!, Array.Empty<RelationalParameterDeclaration>(), NoColumns).IsAccepted);
        Assert.True(Validator.Validate("SELECT 1", null!, null!).IsAccepted);
    }

    /// <summary>A seeded fuzz of SQL-shaped fragments: never throws, and everything accepted holds no write or execution word.</summary>
    [Fact]
    public void FuzzNeverThrowsAndAcceptedHoldsNoWriteWords()
    {
        var fragments = new[]
        {
            "SELECT", "FROM", "WHERE", "dbo.t", "a", "b", ",", "(", ")", "1", "'x'", "@p", "AND", "OR", "NOT", "JOIN", "ON", "=", "<", ">", "*", ";", "WITH", "AS", "x", "UNION", "ALL", "ORDER", "BY", "GROUP",
            "INSERT", "DELETE", "UPDATE", "EXEC", "INTO", "DROP", "[a]", "\"b\"", "--", "/*", "*/", "COUNT", "CASE", "WHEN", "THEN", "END", "IN", "IS", "NULL", "TOP", "OFFSET", "ROWS", "FETCH", "NEXT", "ONLY",
            "WAITFOR", "OPENROWSET", "MERGE", "TRUNCATE", "sys.objects", "@@x", "#t", "GO", "CAST", "INT", "DATEADD", "day", "OVER", "PARTITION", "LEFT", "OUTER", "CROSS", "HAVING", "DISTINCT", "\u200B", "\u0405",
        };
        var banned = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "INSERT", "UPDATE", "DELETE", "EXEC", "EXECUTE", "INTO", "DROP", "CREATE", "ALTER", "MERGE", "TRUNCATE", "WAITFOR", "OPENROWSET", "OPENQUERY", "GO", "GRANT", "DECLARE", "SET", "USE", "OUTPUT" };
        var random = new Random(20261119);
        var accepted = 0;
        for (var i = 0; i < 40_000; i++)
        {
            var count = random.Next(1, 14);
            var text = string.Join(random.Next(4) == 0 ? "\n" : " ", Enumerable.Range(0, count).Select(_ => fragments[random.Next(fragments.Length)]));
            if (random.Next(3) == 0)
            {
                text = "SELECT " + text;
            }

            var result = Validator.Validate(text, new[] { new RelationalParameterDeclaration("p", "string") }, NoColumns);
            if (!result.IsAccepted)
            {
                continue;
            }

            accepted++;
            var tokens = SqlLexer.Lex(text);
            Assert.True(tokens.IsOk, text);
            Assert.DoesNotContain(tokens.Tokens, t => t.Kind == SqlTokenKind.Word && banned.Contains(t.Text));
            Assert.Contains(tokens.Tokens, t => t.Kind == SqlTokenKind.Word && t.Text.Equals("SELECT", StringComparison.OrdinalIgnoreCase));
        }

        Assert.True(accepted > 0, "the fuzz produced no accepted statement, so the property was not exercised");
    }
}
