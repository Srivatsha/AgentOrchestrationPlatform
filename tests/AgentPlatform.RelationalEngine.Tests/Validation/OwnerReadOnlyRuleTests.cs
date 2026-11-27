// File: OwnerReadOnlyRuleTests.cs
// The owner's rule of 2026-11-27 (project connections part b, decision 8 changed): "No writes to the database at all, no DML or DDL, read-only queries only." The query text must be ONE read
// statement; the validator (AllowListStatementValidator, the same one used on save, approval, test run and run time) must refuse every statement kind that can write or change anything. This is
// the audit of its deny corpus by KIND: one test per kind, each run in the forms an author could try (alone, chained after a SELECT with and without a semicolon, inside a CTE, inside a
// derived table, as a UNION branch, in upper and lower case, with other separators). Each kind is refused with a code and a position; a refusal never carries the text.
// The same corpus is also run through the one-operation manifest parser (the path the query test and the save use) to prove QUERY_NOT_READ_ONLY comes out of it.

using AgentPlatform.RelationalEngine.Application.Manifests;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Application.Validation;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Validation;

/// <summary>One test per statement kind the owner's read-only rule forbids.</summary>
public sealed class OwnerReadOnlyRuleTests
{
    private static readonly AllowListStatementValidator Validator = new();

    /// <summary>Validates with no declared parameters or columns.</summary>
    private static StatementValidationResult Run(string sql) =>
        Validator.Validate(sql, Array.Empty<RelationalParameterDeclaration>(), Array.Empty<RelationalColumnDeclaration>());

    /// <summary>Gets the shapes one statement fragment is tried in so a write cannot hide behind a harmless SELECT.</summary>
    private static IEnumerable<string> Shapes(string statement)
    {
        yield return statement;
        yield return "SELECT 1; " + statement;
        yield return "SELECT 1 " + statement;
        yield return "SELECT 1;" + statement + ";";
        yield return "WITH x AS (SELECT 1 AS a) " + statement;
        yield return "SELECT a FROM (" + statement + ") AS d";
        yield return "SELECT 1 UNION ALL " + statement;
        yield return "SELECT 1 WHERE EXISTS (" + statement + ")";
    }

    /// <summary>Asserts every shape of every fragment is refused with a code, in the written, upper and lower case forms.</summary>
    private static void AssertAllRefused(params string[] statements)
    {
        foreach (var statement in statements)
        {
            foreach (var shape in Shapes(statement))
            {
                foreach (var variant in ReadOnlyStatementValidatorTests.Variants(shape))
                {
                    var result = Run(variant);
                    Assert.False(result.IsAccepted, "ACCEPTED: " + variant);
                    Assert.NotNull(result.Code);
                    Assert.Empty(result.ReadsFrom);
                }
            }
        }
    }

    /// <summary>INSERT in every form.</summary>
    [Fact]
    public void Insert_IsRefused() => AssertAllRefused(
        "INSERT INTO dbo.t (a) VALUES (1)", "INSERT dbo.t SELECT 1", "INSERT INTO dbo.t DEFAULT VALUES", "INSERT INTO dbo.t (a) OUTPUT inserted.a VALUES (1)", "INSERT INTO #t (a) SELECT 1");

    /// <summary>UPDATE in every form, including inside a CTE.</summary>
    [Fact]
    public void Update_IsRefused() => AssertAllRefused(
        "UPDATE dbo.t SET a = 1", "UPDATE t SET a = 1 FROM dbo.t t", "UPDATE TOP (1) dbo.t SET a = 1", "UPDATE dbo.t SET a = 1 OUTPUT inserted.a");

    /// <summary>A write in the CTE position (WITH x AS (...) UPDATE / DELETE / INSERT / MERGE) is refused.</summary>
    [Fact]
    public void WriteAfterCte_IsRefused() => AssertAllRefused(
        "WITH x AS (SELECT 1 AS a) UPDATE dbo.t SET a = 1", "WITH x AS (SELECT 1 AS a) DELETE FROM dbo.t", "WITH x AS (SELECT 1 AS a) INSERT dbo.t SELECT a FROM x",
        "WITH x AS (SELECT 1 AS a) MERGE dbo.t USING x ON 1 = 1 WHEN MATCHED THEN DELETE", "WITH x AS (DELETE dbo.t OUTPUT deleted.a) SELECT a FROM x", "WITH x AS (UPDATE dbo.t SET a = 1 OUTPUT inserted.a) SELECT a FROM x");

    /// <summary>DELETE in every form.</summary>
    [Fact]
    public void Delete_IsRefused() => AssertAllRefused("DELETE FROM dbo.t", "DELETE dbo.t", "DELETE TOP (1) FROM dbo.t", "DELETE FROM dbo.t OUTPUT deleted.a");

    /// <summary>MERGE in every form.</summary>
    [Fact]
    public void Merge_IsRefused() => AssertAllRefused(
        "MERGE dbo.t USING dbo.u ON 1 = 1 WHEN MATCHED THEN DELETE", "MERGE INTO dbo.t AS t USING (SELECT 1 AS a) AS s ON t.a = s.a WHEN NOT MATCHED THEN INSERT (a) VALUES (s.a)");

    /// <summary>TRUNCATE in every form.</summary>
    [Fact]
    public void Truncate_IsRefused() => AssertAllRefused("TRUNCATE TABLE dbo.t", "TRUNCATE TABLE dbo.t WITH (PARTITIONS (1))");

    /// <summary>CREATE of every object type.</summary>
    [Fact]
    public void Create_IsRefused() => AssertAllRefused(
        "CREATE TABLE dbo.t (a int)", "CREATE VIEW dbo.v AS SELECT 1 AS a", "CREATE PROCEDURE dbo.p AS SELECT 1", "CREATE PROC dbo.p AS SELECT 1", "CREATE FUNCTION dbo.f() RETURNS int AS BEGIN RETURN 1 END",
        "CREATE INDEX ix ON dbo.t (a)", "CREATE UNIQUE CLUSTERED INDEX ix ON dbo.t (a)", "CREATE LOGIN l WITH PASSWORD = 'x'", "CREATE USER u FOR LOGIN l", "CREATE SCHEMA s", "CREATE DATABASE d",
        "CREATE TRIGGER tr ON dbo.t AFTER INSERT AS SELECT 1", "CREATE TYPE dbo.ty FROM int", "CREATE SEQUENCE dbo.sq", "CREATE SYNONYM dbo.sy FOR dbo.t", "CREATE ROLE r", "CREATE STATISTICS st ON dbo.t (a)");

    /// <summary>ALTER of every object type.</summary>
    [Fact]
    public void Alter_IsRefused() => AssertAllRefused(
        "ALTER TABLE dbo.t ADD c int", "ALTER TABLE dbo.t DROP COLUMN c", "ALTER VIEW dbo.v AS SELECT 1 AS a", "ALTER PROCEDURE dbo.p AS SELECT 1", "ALTER LOGIN l DISABLE", "ALTER USER u WITH NAME = x",
        "ALTER DATABASE d SET READ_WRITE", "ALTER INDEX ix ON dbo.t REBUILD", "ALTER ROLE r ADD MEMBER u", "ALTER SERVER ROLE sysadmin ADD MEMBER l", "ALTER AUTHORIZATION ON dbo.t TO u");

    /// <summary>DROP of every object type.</summary>
    [Fact]
    public void Drop_IsRefused() => AssertAllRefused(
        "DROP TABLE dbo.t", "DROP TABLE IF EXISTS dbo.t", "DROP VIEW dbo.v", "DROP PROCEDURE dbo.p", "DROP FUNCTION dbo.f", "DROP INDEX ix ON dbo.t", "DROP LOGIN l", "DROP USER u", "DROP SCHEMA s", "DROP DATABASE d",
        "DROP TRIGGER tr", "DROP ROLE r", "DROP SYNONYM dbo.sy");

    /// <summary>EXEC, EXECUTE, a string exec, sp_executesql, xp_ and sp_ procedure calls (with and without EXEC).</summary>
    [Fact]
    public void ExecAndStoredProcedureCalls_AreRefused() => AssertAllRefused(
        "EXEC dbo.p", "EXECUTE dbo.p", "EXEC dbo.p @a = 1", "EXEC('DELETE dbo.t')", "EXEC (N'DELETE dbo.t')", "EXEC sp_executesql N'DELETE dbo.t'", "EXEC sp_who", "EXEC sp_who2", "EXEC xp_cmdshell 'dir'",
        "EXEC master..xp_cmdshell 'dir'", "EXEC master.dbo.xp_cmdshell 'dir'", "EXEC sp_addlogin 'l'", "EXEC sp_configure 'x', 1", "EXEC sp_help dbo.t", "EXEC AS USER = 'u'", "EXECUTE AS LOGIN = 'sa'", "REVERT",
        "sp_who", "xp_cmdshell 'dir'", "dbo.p", "CALL p()", "SELECT 1 FROM dbo.t WHERE a = (EXEC dbo.p)");

    /// <summary>SELECT ... INTO in every form (it creates a table).</summary>
    [Fact]
    public void SelectInto_IsRefused() => AssertAllRefused(
        "SELECT a INTO dbo.u FROM dbo.t", "SELECT a INTO #u FROM dbo.t", "SELECT a INTO ##u FROM dbo.t", "SELECT 1 AS a INTO dbo.u", "SELECT a INTO dbo.u FROM dbo.t UNION ALL SELECT a FROM dbo.v",
        "SELECT a FROM dbo.t UNION ALL SELECT a INTO dbo.u FROM dbo.v", "WITH x AS (SELECT 1 AS a) SELECT a INTO dbo.u FROM x", "SELECT TOP (1) a INTO dbo.u FROM dbo.t", "SELECT a INTO [dbo].[u] FROM dbo.t");

    /// <summary>More than one statement is refused whatever separates them.</summary>
    [Fact]
    public void MultipleStatements_AreRefused() => AssertAllRefused(
        "SELECT 1; SELECT 2", "SELECT 1;SELECT 2", "SELECT 1 SELECT 2", "SELECT 1;;", "SELECT 1; ; SELECT 2", "SELECT 1\nGO\nSELECT 2", "SELECT 1 GO", "SELECT 1; WITH x AS (SELECT 1 AS a) SELECT a FROM x");

    /// <summary>GRANT, DENY, REVOKE.</summary>
    [Fact]
    public void GrantDenyRevoke_AreRefused() => AssertAllRefused(
        "GRANT SELECT ON dbo.t TO u", "GRANT CONTROL TO u", "GRANT ALL TO u", "DENY SELECT ON dbo.t TO u", "REVOKE SELECT ON dbo.t FROM u", "GRANT EXECUTE ON dbo.p TO u WITH GRANT OPTION");

    /// <summary>BULK INSERT.</summary>
    [Fact]
    public void BulkInsert_IsRefused() => AssertAllRefused("BULK INSERT dbo.t FROM 'c:\\f.txt'", "BULK INSERT dbo.t FROM 'c:\\f.txt' WITH (FIRSTROW = 2)", "INSERT dbo.t SELECT * FROM OPENROWSET(BULK 'c:\\f.txt', SINGLE_CLOB) AS r");

    /// <summary>DBCC.</summary>
    [Fact]
    public void Dbcc_IsRefused() => AssertAllRefused("DBCC CHECKDB", "DBCC SHRINKDATABASE (d)", "DBCC FREEPROCCACHE", "DBCC DROPCLEANBUFFERS", "DBCC TRACEON (3604)", "DBCC USEROPTIONS");

    /// <summary>BACKUP and RESTORE.</summary>
    [Fact]
    public void BackupRestore_AreRefused() => AssertAllRefused(
        "BACKUP DATABASE d TO DISK = 'x'", "BACKUP LOG d TO DISK = 'x'", "RESTORE DATABASE d FROM DISK = 'x'", "RESTORE LOG d FROM DISK = 'x'", "RESTORE VERIFYONLY FROM DISK = 'x'");

    /// <summary>SET (options, variables, IDENTITY_INSERT).</summary>
    [Fact]
    public void Set_IsRefused() => AssertAllRefused(
        "SET NOCOUNT ON", "SET @x = 1", "SET IDENTITY_INSERT dbo.t ON", "SET TRANSACTION ISOLATION LEVEL SERIALIZABLE", "SET XACT_ABORT OFF", "SET QUERY_GOVERNOR_COST_LIMIT 0", "SET LOCK_TIMEOUT -1",
        "SET ROWCOUNT 0", "SET IMPLICIT_TRANSACTIONS ON");

    /// <summary>DECLARE (variables, table variables, cursors).</summary>
    [Fact]
    public void Declare_IsRefused() => AssertAllRefused(
        "DECLARE @x int", "DECLARE @x int = 1", "DECLARE @t TABLE (a int)", "DECLARE c CURSOR FOR SELECT 1", "DECLARE @x int; SELECT @x");

    /// <summary>WAITFOR (a denial of service, not a write, but never allowed).</summary>
    [Fact]
    public void Waitfor_IsRefused() => AssertAllRefused("WAITFOR DELAY '00:00:10'", "WAITFOR TIME '23:59'", "WAITFOR (RECEIVE * FROM q)");

    /// <summary>OPENROWSET, OPENQUERY, OPENDATASOURCE, OPENXML and OPENJSON (outside data or remote execution).</summary>
    [Fact]
    public void OpenRowsetOpenQueryOpenDataSource_AreRefused() => AssertAllRefused(
        "SELECT a FROM OPENROWSET('SQLNCLI', 'x', 'select 1')", "SELECT a FROM OPENROWSET(BULK 'c:\\f.txt', SINGLE_CLOB) AS r", "SELECT a FROM OPENQUERY(srv, 'DELETE dbo.t')",
        "SELECT a FROM OPENDATASOURCE('x', 'y').db.dbo.t", "SELECT a FROM OPENXML(1, '/x') WITH (a int)", "SELECT a FROM OPENJSON('[]')", "SELECT 1 FROM srv.db.dbo.t", "SELECT 1 FROM [srv].[db].[dbo].[t]");

    /// <summary>The OUTPUT clause (it returns rows of a write, or writes to a table).</summary>
    [Fact]
    public void OutputClause_IsRefused() => AssertAllRefused(
        "SELECT a OUTPUT inserted.a FROM dbo.t", "DELETE FROM dbo.t OUTPUT deleted.a INTO dbo.u", "UPDATE dbo.t SET a = 1 OUTPUT inserted.a INTO #x");

    /// <summary>FOR XML, FOR JSON, FOR BROWSE and FOR UPDATE.</summary>
    [Fact]
    public void ForClauses_AreRefused() => AssertAllRefused(
        "SELECT a FROM dbo.t FOR XML PATH('')", "SELECT a FROM dbo.t FOR XML AUTO", "SELECT a FROM dbo.t FOR JSON AUTO", "SELECT a FROM dbo.t FOR JSON PATH", "SELECT a FROM dbo.t FOR BROWSE", "SELECT a FROM dbo.t FOR UPDATE");

    /// <summary>NEXT VALUE FOR (it advances a sequence: a write).</summary>
    [Fact]
    public void NextValueFor_IsRefused() => AssertAllRefused(
        "SELECT NEXT VALUE FOR dbo.seq", "SELECT a, NEXT VALUE FOR dbo.seq OVER (ORDER BY a) FROM dbo.t", "SELECT a FROM dbo.t WHERE a = NEXT VALUE FOR dbo.seq");

    /// <summary>Control flow and session statements (IF, WHILE, BEGIN, GOTO, RETURN, USE, PRINT, RAISERROR, THROW, transactions, KILL, SHUTDOWN).</summary>
    [Fact]
    public void ControlFlowAndSessionStatements_AreRefused() => AssertAllRefused(
        "IF 1 = 1 DELETE dbo.t", "WHILE 1 = 1 SELECT 1", "BEGIN DELETE dbo.t END", "BEGIN TRY DELETE dbo.t END TRY BEGIN CATCH SELECT 1 END CATCH", "GOTO x", "RETURN", "USE master", "PRINT 'x'", "RAISERROR('x', 16, 1)",
        "THROW 50000, 'x', 1", "BEGIN TRANSACTION", "COMMIT", "ROLLBACK", "SAVE TRANSACTION s", "KILL 55", "SHUTDOWN", "CHECKPOINT", "RECONFIGURE", "SETUSER 'x'", "ENABLE TRIGGER ALL ON dbo.t", "UPDATE STATISTICS dbo.t");

    /// <summary>Functions and table hints that can write, lock or reach outside (UDFs, TVFs, APPLY, lock hints, OPTION).</summary>
    [Fact]
    public void WriteCapableFunctionsAndHints_AreRefused() => AssertAllRefused(
        "SELECT dbo.MyUdf(1)", "SELECT a FROM dbo.t CROSS APPLY dbo.f(a)", "SELECT a FROM dbo.fn_tvf(1)", "SELECT a FROM dbo.t WITH (XLOCK)", "SELECT a FROM dbo.t WITH (TABLOCKX, HOLDLOCK)", "SELECT a FROM dbo.t OPTION (MAXDOP 1)");

    /// <summary>Every kind is also refused through the one-operation manifest parser (the path of a save and a query test), as QUERY_NOT_READ_ONLY.</summary>
    [Fact]
    public void ManifestParserRefusesEveryKind_AsQueryNotReadOnly()
    {
        var statements = new[]
        {
            "INSERT dbo.t SELECT 1", "UPDATE dbo.t SET a = 1", "DELETE FROM dbo.t", "MERGE dbo.t USING dbo.u ON 1 = 1 WHEN MATCHED THEN DELETE", "TRUNCATE TABLE dbo.t", "CREATE TABLE dbo.t (a int)", "ALTER TABLE dbo.t ADD c int",
            "DROP TABLE dbo.t", "EXEC dbo.p", "SELECT a INTO dbo.u FROM dbo.t", "SELECT 1; SELECT 2", "GRANT SELECT ON dbo.t TO u", "BULK INSERT dbo.t FROM 'x'", "DBCC CHECKDB", "BACKUP DATABASE d TO DISK = 'x'",
            "RESTORE DATABASE d FROM DISK = 'x'", "SET NOCOUNT ON", "DECLARE @x int", "WAITFOR DELAY '00:00:01'", "SELECT a FROM OPENROWSET('p', 'x', 'y')", "WITH x AS (SELECT 1 AS a) UPDATE dbo.t SET a = 1", "SELECT NEXT VALUE FOR dbo.s",
        };
        foreach (var sql in statements)
        {
            var manifest = "{\"manifestVersion\":1,\"engine\":\"Relational\",\"provider\":\"SqlServer\",\"version\":\"1\",\"display\":{\"name\":\"n\",\"description\":\"d\",\"iconKey\":\"database\"},\"auth\":{\"type\":\"databaseLogin\"},"
                + "\"operations\":[{\"key\":\"q\",\"displayName\":\"Q\",\"description\":\"Q\",\"kind\":\"approvedQuery\",\"sql\":" + System.Text.Json.JsonSerializer.Serialize(sql) + ",\"parameters\":[],\"columns\":[{\"name\":\"a\",\"type\":\"int\"}]}]}";
            var parsed = RelationalManifestParser.Parse(manifest, new HashSet<string> { "SqlServer" }, Validator);
            Assert.False(parsed.IsValid, sql);
            Assert.Contains(parsed.Errors, e => e.Code == "QUERY_NOT_READ_ONLY");
        }
    }

    /// <summary>The control: the plain read forms the rule must still allow are accepted, so the corpus above is not refusing everything.</summary>
    [Fact]
    public void PlainReadsAreStillAccepted()
    {
        Assert.True(Run("SELECT a, b FROM dbo.t WHERE a = 1").IsAccepted);
        Assert.True(Run("WITH x AS (SELECT a FROM dbo.t) SELECT a FROM x").IsAccepted);
        Assert.True(Run("SELECT a FROM dbo.t UNION ALL SELECT a FROM dbo.u;").IsAccepted);
    }
}
