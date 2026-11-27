// File: ReadsFromAndInputNamesTests.cs
// SE-B13 (project connections part b): the additive outputs of AllowListStatementValidator. An ACCEPTED statement carries ReadsFrom (the table and view names collected only where a table
// source is parsed, so every nesting is covered: CTE bodies, derived tables, EXISTS / IN / ANY / scalar subqueries and every UNION / EXCEPT / INTERSECT branch; CTE names left out
// case-insensitively; names as written; deduplicated; a refused statement carries none). FindInputNames finds @names from the lexer's Parameter tokens only, so an @x inside a string
// literal is not an input. The grammar is unchanged: the full deny corpus stays in ReadOnlyStatementValidatorTests, run together with this file.

using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Application.Validation;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Validation;

/// <summary>Tests of ReadsFrom and FindInputNames.</summary>
public sealed class ReadsFromAndInputNamesTests
{
    private static readonly AllowListStatementValidator Validator = new();

    /// <summary>Test helper: run.</summary>
    private static StatementValidationResult Run(string sql, params string[] parameters) =>
        Validator.Validate(sql, parameters.Select(p => new RelationalParameterDeclaration(p, "string")).ToList(), Array.Empty<RelationalColumnDeclaration>());

    /// <summary>Every nesting of a table source is collected, in order of appearance, with names as written.</summary>
    [Theory]
    [InlineData("SELECT a FROM erp.Orders", "erp.Orders")]
    [InlineData("SELECT o.a FROM erp.Orders o INNER JOIN erp.Vendors v ON v.Id = o.VendorId LEFT JOIN dbo.Lines l ON l.OrderId = o.Id", "erp.Orders|erp.Vendors|dbo.Lines")]
    [InlineData("SELECT a FROM Orders", "Orders")]
    [InlineData("SELECT a FROM [erp].[Order Lines]", "erp.Order Lines")]
    [InlineData("WITH c AS (SELECT a FROM dbo.T1) SELECT a FROM c", "dbo.T1")]
    [InlineData("WITH c AS (SELECT a FROM dbo.T1), d AS (SELECT a FROM c JOIN dbo.T2 ON c.a = T2.a) SELECT a FROM d", "dbo.T1|dbo.T2")]
    [InlineData("SELECT x.a FROM (SELECT a FROM dbo.T2) x", "dbo.T2")]
    [InlineData("SELECT a FROM dbo.T1 WHERE EXISTS (SELECT 1 FROM dbo.T3 WHERE T3.k = T1.k)", "dbo.T1|dbo.T3")]
    [InlineData("SELECT a FROM dbo.T1 WHERE a IN (SELECT a FROM dbo.T4)", "dbo.T1|dbo.T4")]
    [InlineData("SELECT a FROM dbo.T1 WHERE a > ANY (SELECT a FROM dbo.T6)", "dbo.T1|dbo.T6")]
    [InlineData("SELECT (SELECT TOP 1 b FROM dbo.T5) AS b FROM dbo.T1", "dbo.T5|dbo.T1")]
    [InlineData("SELECT a FROM dbo.T1 UNION ALL SELECT a FROM dbo.T2 UNION SELECT a FROM dbo.T3", "dbo.T1|dbo.T2|dbo.T3")]
    [InlineData("SELECT a FROM dbo.T1 EXCEPT SELECT a FROM dbo.T2", "dbo.T1|dbo.T2")]
    [InlineData("SELECT a FROM dbo.T1 INTERSECT SELECT a FROM dbo.T2", "dbo.T1|dbo.T2")]
    public void ReadsFrom_CollectsEveryNesting(string sql, string expected)
    {
        var result = Run(sql);

        Assert.True(result.IsAccepted, result.Code);
        Assert.Equal(expected.Split('|'), result.ReadsFrom);
    }

    /// <summary>A CTE name is left out whatever its case at the reference; a real table of the same one-part name as written elsewhere stays out only when it is the CTE's.</summary>
    [Fact]
    public void ReadsFrom_ExcludesCteNames_CaseInsensitively()
    {
        var result = Run("WITH Recent AS (SELECT a FROM dbo.T1) SELECT r.a FROM RECENT r JOIN recent s ON s.a = r.a");

        Assert.True(result.IsAccepted, result.Code);
        Assert.Equal(new[] { "dbo.T1" }, result.ReadsFrom);
    }

    /// <summary>A name used twice (even in another case or alias) is listed once.</summary>
    [Fact]
    public void ReadsFrom_IsDeduplicated()
    {
        var result = Run("SELECT a.x FROM dbo.T1 a JOIN dbo.T1 b ON a.x = b.x JOIN DBO.t1 c ON c.x = a.x");

        Assert.True(result.IsAccepted, result.Code);
        Assert.Equal(new[] { "dbo.T1" }, result.ReadsFrom);
    }

    /// <summary>Revision cycle 1: exactly 100 distinct names are accepted and all are listed; 101 distinct names are refused QUERY_NOT_READ_ONLY (fail closed, the provider checks at most 100); duplicates do not count twice.</summary>
    [Fact]
    public void ReadsFrom_MoreThanOneHundredDistinctNames_IsRefused()
    {
        string From(int count) => "SELECT a FROM " + string.Join(", ", Enumerable.Range(0, count).Select(i => "dbo.T" + i));

        var atTheCap = Run(From(100));
        var overTheCap = Run(From(101));
        var duplicated = Run(From(100) + ", DBO.t0, dbo.T1");

        Assert.True(atTheCap.IsAccepted, atTheCap.Code);
        Assert.Equal(100, atTheCap.ReadsFrom.Count);
        Assert.False(overTheCap.IsAccepted);
        Assert.Equal("QUERY_NOT_READ_ONLY", overTheCap.Code);
        Assert.Empty(overTheCap.ReadsFrom);
        Assert.True(duplicated.IsAccepted, duplicated.Code);
        Assert.Equal(100, duplicated.ReadsFrom.Count);
    }

    /// <summary>A refused statement returns no ReadsFrom (nothing about a refused text is reported).</summary>
    [Theory]
    [InlineData("SELECT * FROM dbo.T1")]
    [InlineData("SELECT a FROM dbo.T1; DELETE FROM dbo.T2")]
    [InlineData("SELECT a FROM sys.objects")]
    [InlineData("SELECT a FROM dbo.T1 WHERE a = @undeclared")]
    public void ReadsFrom_EmptyWhenRefused(string sql)
    {
        var result = Run(sql);

        Assert.False(result.IsAccepted);
        Assert.Empty(result.ReadsFrom);
    }

    /// <summary>A declared parameter that never occurs is a refusal, and a refusal carries no ReadsFrom.</summary>
    [Fact]
    public void ReadsFrom_EmptyWhenParameterUnused()
    {
        var result = Run("SELECT a FROM dbo.T1", "unused");

        Assert.False(result.IsAccepted);
        Assert.Empty(result.ReadsFrom);
    }

    /// <summary>The finder uses Parameter tokens only: an @x inside a string literal is not an input; repeats are listed once in order of first use.</summary>
    [Fact]
    public void FindInputNames_UsesLexerParameterTokensOnly()
    {
        var names = AllowListStatementValidator.FindInputNames("SELECT a FROM dbo.T1 WHERE b = '@fake' AND c = @po AND d = '@other' OR e = @supplier OR f = @po");

        Assert.Equal(new[] { "po", "supplier" }, names);
    }

    /// <summary>A template the lexer refuses (a comment, empty text) gives no names, and text without parameters gives none.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("SELECT a FROM dbo.T1 -- @po")]
    [InlineData("SELECT a FROM dbo.T1")]
    public void FindInputNames_EmptyWhenNothingToFind(string sql) => Assert.Empty(AllowListStatementValidator.FindInputNames(sql));
}
