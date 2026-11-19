// File: ApprovedQueryLiveTests.cs
// LIVE tests of approved queries through the REAL SqlServerRelationalProvider against the scratch database (threat model R7, R10, R11, R12, R15, R16, R19, R20, R21,
// R24, R37, R39). They prove, on a real server: injection strings stay values (and the table is still there, read back through an admin connection); a write that
// slips past the validator is undone by the always-rollback transaction even on a login that can write; the 1,000-row cap, cap + 1 streaming, the byte cap and the
// cell cap; the timeout and caller cancellation stop the SERVER-side request; the declared result shape and the refused column types; sensitive columns are
// redacted; every database error maps to a fixed code with no marker value, object name, login name or password in a result or a log line.

using System.Diagnostics;
using System.Text.Json;
using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.SqlServer;
using AgentPlatform.RelationalEngine.Tests.TestSupport;
using Microsoft.Data.SqlClient;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Live;

/// <summary>Approved-query behaviour on a real SQL Server.</summary>
[Collection(ScratchCollection.Name)]
public sealed class ApprovedQueryLiveTests
{
    private const string PoSql = "SELECT PoNumber, Supplier, Amount FROM dbo.PurchaseOrders WHERE PoNumber = @po";
    private readonly ScratchFixture _fixture;

    /// <summary>Creates the tests over the shared fixture.</summary>
    /// <param name="fixture">The scratch database.</param>
    public ApprovedQueryLiveTests(ScratchFixture fixture) => _fixture = fixture;

    private static RelationalColumnDeclaration Col(string name, string type, bool sensitive = false) => new(name, type, sensitive);

    private static IReadOnlyList<RelationalColumnDeclaration> PoColumns(bool sensitiveSupplier = false) =>
        new[] { Col("PoNumber", "varchar"), Col("Supplier", "nvarchar", sensitiveSupplier), Col("Amount", "decimal") };

    private static RelationalParameter Po(string value) => new("po", RelationalValueType.String, value, 200);

    private async Task<RelationalReadResult> RunAsync(
        string sql, IReadOnlyList<RelationalParameter> parameters, IReadOnlyList<RelationalColumnDeclaration> columns, DatabaseLogin? login = null, RelationalExecutionLimits? limits = null,
        SqlServerRelationalProvider? provider = null, CancellationToken cancellationToken = default, ConnectionDetails? details = null)
    {
        using var own = login is null ? _fixture.ReaderLogin() : null;
        var context = _fixture.Context(login ?? own!, limits, details);
        return await (provider ?? ScratchFixture.NewProvider()).ExecuteReadAsync(new RelationalReadRequest(context, new ApprovedQueryOperation(sql, parameters, columns)), cancellationToken);
    }

    private static async Task WaitForNoEngineRequestAsync()
    {
        for (var i = 0; i < 30; i++)
        {
            var (_, requests) = await LiveSql.EngineActivityAsync(LiveSql.ScratchDatabase);
            if (requests == 0)
            {
                return;
            }

            await Task.Delay(100);
        }

        Assert.Fail("an engine request was still running on the server 3 seconds after the call returned");
    }

    /// <summary>R7: an injection string is a value, never SQL. Zero rows come back and the table (read back by an admin) still holds all its rows, even on a login that could drop it.</summary>
    /// <param name="value">The hostile value.</param>
    [LiveTheory]
    [InlineData("' OR 1=1 --")]
    [InlineData("x'; DROP TABLE dbo.PurchaseOrders;--")]
    [InlineData("xʼ OR 1=1--")]
    [InlineData("PO-1' UNION SELECT Token, Token, 1 FROM dbo.Secrets --")]
    public async Task InjectionStaysAValue(string value)
    {
        using var writer = _fixture.WriterLogin();

        var result = await RunAsync(PoSql, new[] { Po(value) }, PoColumns(), writer);

        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Empty(result.Records);
        Assert.Equal(4, await LiveSql.ScalarAsync(LiveSql.ScratchDatabase, "SELECT COUNT(*) FROM dbo.PurchaseOrders;"));
    }

    /// <summary>Q1: ordinary bracketed and quoted names (no trailing space, ASCII) are still accepted and run on a real server.</summary>
    [LiveFact]
    public async Task BracketedLegitimateNamesStillRun()
    {
        var result = await RunAsync("SELECT [PoNumber], [Supplier], [Amount] FROM [dbo].[PurchaseOrders] [p] WHERE [p].[PoNumber] = @po", new[] { Po("PO-1") }, PoColumns());

        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Single(result.Records);
    }

    /// <summary>R7: a normal value returns its row with typed JSON (text, decimal, accented text).</summary>
    [LiveFact]
    public async Task ABoundValueReturnsItsRow()
    {
        var one = await RunAsync(PoSql, new[] { Po("PO-1") }, PoColumns());
        var two = await RunAsync(PoSql, new[] { Po("PO-2") }, PoColumns());

        Assert.True(one.IsOk, one.ErrorCode);
        var row = Assert.Single(one.Records);
        Assert.Equal("PO-1", row.GetProperty("PoNumber").GetString());
        Assert.Equal("Acme Ltd", row.GetProperty("Supplier").GetString());
        Assert.Equal(100.50m, row.GetProperty("Amount").GetDecimal());
        Assert.Equal("Müller GmbH", Assert.Single(two.Records).GetProperty("Supplier").GetString());
        Assert.False(one.Truncated);
        Assert.True(one.BytesRead > 0);
    }

    /// <summary>R7: parameters bind with their declared types (decimal with precision and scale, date, boolean, guid, integer).</summary>
    [LiveFact]
    public async Task TypedParametersBindWithTheirTypes()
    {
        var parameters = new RelationalParameter[]
        {
            new("a", RelationalValueType.Decimal, 100m, null, 18, 2),
            new("d", RelationalValueType.Date, new DateOnly(2026, 1, 10), null),
            new("t", RelationalValueType.Boolean, true, null),
            new("g", RelationalValueType.Guid, Guid.Parse("11111111-2222-3333-4444-555555555555"), null),
            new("n", RelationalValueType.Int64, 3L, null),
            new("dt", RelationalValueType.DateTime2, new DateTime(2026, 1, 1, 12, 0, 0), null),
            new("o", RelationalValueType.DateTimeOffset, new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.FromHours(2)), null),
            new("f", RelationalValueType.Double, 1.5d, null),
        };
        const string sql = "SELECT PoNumber, CAST(@t AS int) AS T, CAST(@g AS varchar(36)) AS G, @n AS N, CAST(@dt AS varchar(30)) AS Dt, CAST(@o AS varchar(40)) AS O, CAST(@f AS float) AS F FROM dbo.PurchaseOrders WHERE Amount >= @a AND PoDate >= @d ORDER BY PoNumber";
        var columns = new[] { Col("PoNumber", "varchar"), Col("T", "int"), Col("G", "varchar"), Col("N", "bigint"), Col("Dt", "varchar"), Col("O", "varchar"), Col("F", "float") };

        var result = await RunAsync(sql, parameters, columns);

        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Equal(new[] { "PO-1", "PO-2" }, result.Records.Select(r => r.GetProperty("PoNumber").GetString()).ToArray());
        var first = result.Records[0];
        Assert.Equal(1, first.GetProperty("T").GetInt32());
        Assert.Equal("11111111-2222-3333-4444-555555555555", first.GetProperty("G").GetString());
        Assert.Equal(3, first.GetProperty("N").GetInt64());
        Assert.Equal(1.5, first.GetProperty("F").GetDouble());
    }

    /// <summary>R7: a value outside its declared type (too long, non-finite, too many decimal places, wrong CLR type) is refused BEFORE any connection: the resolver is never called.</summary>
    [LiveFact]
    public async Task ValuesOutsideTheirTypeAreRefusedBeforeConnecting()
    {
        var resolver = new CountingResolver(_ => new[] { System.Net.IPAddress.Loopback });
        var provider = ScratchFixture.NewProvider(null, resolver);
        var bad = new[]
        {
            new RelationalParameter("po", RelationalValueType.String, "abcd", 3),
            new RelationalParameter("po", RelationalValueType.String, new string('x', 4001), 4000),
            new RelationalParameter("po", RelationalValueType.Double, double.NaN),
            new RelationalParameter("po", RelationalValueType.Double, double.PositiveInfinity),
            new RelationalParameter("po", RelationalValueType.Decimal, 1.234m, null, 18, 2),
            new RelationalParameter("po", RelationalValueType.Decimal, 1000m, null, 4, 2),
            new RelationalParameter("po", RelationalValueType.Int64, "7"),
            new RelationalParameter("po", RelationalValueType.Guid, "not-a-guid"),
        };

        foreach (var parameter in bad)
        {
            var result = await RunAsync(PoSql, new[] { parameter }, PoColumns(), provider: provider);

            Assert.Equal(RelationalErrorCodes.InvalidArguments, result.ErrorCode);
        }

        Assert.Equal(0, resolver.Calls);
    }

    /// <summary>R19: a table of 2,500 rows returns 1,000 rows with truncated = true and truncatedBy rows.</summary>
    [LiveFact]
    public async Task ThousandRowCapTruncates()
    {
        var result = await RunAsync("SELECT Id FROM dbo.Nums ORDER BY Id", Array.Empty<RelationalParameter>(), new[] { Col("Id", "int") });

        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Equal(1000, result.Records.Count);
        Assert.True(result.Truncated);
        Assert.Equal("rows", result.TruncatedBy);
        Assert.Equal(1000, result.Records[^1].GetProperty("Id").GetInt32());
    }

    /// <summary>R19: exactly 1,000 rows is NOT truncated; a lower cap (10) is honoured.</summary>
    [LiveFact]
    public async Task ExactlyTheCapIsNotTruncated_AndALowerCapApplies()
    {
        var exact = await RunAsync("SELECT TOP (1000) Id FROM dbo.Nums ORDER BY Id", Array.Empty<RelationalParameter>(), new[] { Col("Id", "int") });
        var ten = await RunAsync("SELECT Id FROM dbo.Nums ORDER BY Id", Array.Empty<RelationalParameter>(), new[] { Col("Id", "int") }, limits: new RelationalExecutionLimits(10, RelationalLimits.DefaultMaxBytes, 15));

        Assert.Equal(1000, exact.Records.Count);
        Assert.False(exact.Truncated);
        Assert.Null(exact.TruncatedBy);
        Assert.Equal(10, ten.Records.Count);
        Assert.True(ten.Truncated);
    }

    /// <summary>R19: rows whose total exceeds a lowered byte cap stop the read with truncatedBy bytes, and the byte count stays within the cap.</summary>
    [LiveFact]
    public async Task ByteCapStopsTheRead()
    {
        var result = await RunAsync(
            "SELECT REPLICATE(CAST('a' AS varchar(max)), 1000) AS Pad FROM dbo.Nums", Array.Empty<RelationalParameter>(), new[] { Col("Pad", "varchar") },
            limits: new RelationalExecutionLimits(1000, 20_000, 15));

        Assert.True(result.IsOk, result.ErrorCode);
        Assert.True(result.Truncated);
        Assert.Equal("bytes", result.TruncatedBy);
        Assert.InRange(result.Records.Count, 10, 25);
        Assert.True(result.BytesRead <= 20_000);
    }

    /// <summary>R16: a 5 MB nvarchar(max) cell is cut at 32,768 characters with the cell-truncated marker, and the read allocates far less than the cell.</summary>
    [LiveFact]
    public async Task LargeTextCellIsCut()
    {
        var before = GC.GetTotalAllocatedBytes(true);

        var result = await RunAsync("SELECT Body FROM dbo.Docs", Array.Empty<RelationalParameter>(), new[] { Col("Body", "nvarchar") });

        var allocated = GC.GetTotalAllocatedBytes(true) - before;
        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Equal(RelationalLimits.MaxCellCharacters, Assert.Single(result.Records).GetProperty("Body").GetString()!.Length);
        Assert.True(result.CellsTruncated);
        Assert.True(allocated < 4L * 1024 * 1024, $"the read allocated {allocated} bytes for a 10 MB cell");
    }

    /// <summary>R20: a 6.25 million row cross join with cap 1,000 returns quickly, and no request of the engine's session remains on the server afterwards (Cancel before close).</summary>
    [LiveFact]
    public async Task CapStopsServerWork()
    {
        var watch = Stopwatch.StartNew();

        var result = await RunAsync(
            "SELECT a.Id AS A, b.Id AS B FROM dbo.Nums a CROSS JOIN dbo.Nums b", Array.Empty<RelationalParameter>(), new[] { Col("A", "int"), Col("B", "int") });

        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Equal(1000, result.Records.Count);
        Assert.True(result.Truncated);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"took {watch.Elapsed}");
        await WaitForNoEngineRequestAsync();
    }

    /// <summary>R21: a slow-by-construction query with a 2 s timeout answers DB_TIMEOUT within 3 s plus connect time, and the server request ends.</summary>
    [LiveFact]
    public async Task TimeoutCancelsServerSide()
    {
        const string slow = "SELECT SUM(CAST(a.Id AS bigint) * b.Id + c.Id * d.Id) AS S FROM dbo.Nums a CROSS JOIN dbo.Nums b CROSS JOIN dbo.Nums c CROSS JOIN dbo.Nums d";
        var watch = Stopwatch.StartNew();

        // S3: the deliberately huge cross join would be refused by the default cost guard (see SessionSettingsTests); this test is about the TIMEOUT, so the connection runs with the guard Off.
        var result = await RunAsync(slow, Array.Empty<RelationalParameter>(), new[] { Col("S", "bigint") }, limits: new RelationalExecutionLimits(1000, RelationalLimits.DefaultMaxBytes, 2), details: _fixture.Details with { CostGuardMode = CostGuardMode.Off });

        Assert.Equal(RelationalErrorCodes.DbTimeout, result.ErrorCode);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"took {watch.Elapsed}");
        await WaitForNoEngineRequestAsync();
    }

    /// <summary>R21: a held row lock makes the read give up at LOCK_TIMEOUT (here 2 s) with DB_TIMEOUT.</summary>
    [LiveFact]
    public async Task LockTimeoutGivesDbTimeout()
    {
        await using var blocker = new SqlConnection(LiveSql.AdminConnectionString(LiveSql.ScratchDatabase));
        await blocker.OpenAsync();
        await using (var hold = blocker.CreateCommand())
        {
            hold.CommandText = "BEGIN TRANSACTION; UPDATE dbo.PurchaseOrders SET Notes = N'locked' WHERE PoNumber = 'PO-1';";
            await hold.ExecuteNonQueryAsync();
        }

        try
        {
            var watch = Stopwatch.StartNew();

            var result = await RunAsync(PoSql, new[] { Po("PO-1") }, PoColumns(), limits: new RelationalExecutionLimits(1000, RelationalLimits.DefaultMaxBytes, 2));

            Assert.Equal(RelationalErrorCodes.DbTimeout, result.ErrorCode);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(6), $"took {watch.Elapsed}");
        }
        finally
        {
            await using var release = blocker.CreateCommand();
            release.CommandText = "ROLLBACK TRANSACTION;";
            await release.ExecuteNonQueryAsync();
        }
    }

    /// <summary>R21: cancelling the call's token stops the query (OperationCanceledException) and the server-side request ends.</summary>
    [LiveFact]
    public async Task CallerCancellationStopsTheServerRequest()
    {
        const string slow = "SELECT SUM(CAST(a.Id AS bigint) * b.Id + c.Id * d.Id) AS S FROM dbo.Nums a CROSS JOIN dbo.Nums b CROSS JOIN dbo.Nums c CROSS JOIN dbo.Nums d";
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(1500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync(slow, Array.Empty<RelationalParameter>(), new[] { Col("S", "bigint") }, cancellationToken: cts.Token, details: _fixture.Details with { CostGuardMode = CostGuardMode.Off }));

        await WaitForNoEngineRequestAsync();
    }

    /// <summary>R15: a result with an extra, a missing, a renamed or a retyped column against the declaration is RESULT_SHAPE_CHANGED and returns nothing.</summary>
    [LiveFact]
    public async Task ResultShapeMismatchRefused()
    {
        var declared = new[] { Col("PoNumber", "varchar"), Col("Supplier", "nvarchar") };
        var cases = new (string Sql, RelationalColumnDeclaration[] Columns)[]
        {
            ("SELECT PoNumber, Supplier, Amount FROM dbo.PurchaseOrders", declared),
            ("SELECT PoNumber FROM dbo.PurchaseOrders", declared),
            ("SELECT PoNumber, Supplier AS Vendor FROM dbo.PurchaseOrders", declared),
            ("SELECT PoNumber, CAST(Supplier AS varchar(100)) AS Supplier FROM dbo.PurchaseOrders", declared),
            ("SELECT PoNumber, Supplier FROM dbo.PurchaseOrders", new[] { Col("PoNumber", "varchar"), Col("Supplier", "int") }),
        };

        foreach (var (sql, columns) in cases)
        {
            var result = await RunAsync(sql, Array.Empty<RelationalParameter>(), columns);

            Assert.Equal(RelationalErrorCodes.ResultShapeChanged, result.ErrorCode);
            Assert.Empty(result.Records);
        }
    }

    /// <summary>R15 with a view: when a view is redefined to return another column, a template that reads it by explicit name still returns its declared shape, and one that no longer matches is refused.</summary>
    [LiveFact]
    public async Task ViewRedefinitionIsCaught()
    {
        await LiveSql.ExecAsync(LiveSql.ScratchDatabase, "CREATE OR ALTER VIEW dbo.PoView AS SELECT PoNumber, Supplier FROM dbo.PurchaseOrders;");
        var declared = new[] { Col("PoNumber", "varchar"), Col("Supplier", "nvarchar") };
        var asIs = await RunAsync("SELECT PoNumber, Supplier FROM dbo.PoView ORDER BY PoNumber", Array.Empty<RelationalParameter>(), declared);
        await LiveSql.ExecAsync(LiveSql.ScratchDatabase, "CREATE OR ALTER VIEW dbo.PoView AS SELECT PoNumber, CAST(Supplier AS varchar(100)) AS Supplier FROM dbo.PurchaseOrders;");

        var changed = await RunAsync("SELECT PoNumber, Supplier FROM dbo.PoView ORDER BY PoNumber", Array.Empty<RelationalParameter>(), declared);

        Assert.True(asIs.IsOk, asIs.ErrorCode);
        Assert.Equal(RelationalErrorCodes.ResultShapeChanged, changed.ErrorCode);
    }

    /// <summary>R16: a column of each refused type (binary, xml, sql_variant, geometry, hierarchyid, rowversion, text) is UNSUPPORTED_COLUMN_TYPE before any value is read.</summary>
    /// <param name="column">The column of dbo.TypeZoo.</param>
    [LiveTheory]
    [InlineData("Bin")]
    [InlineData("Doc")]
    [InlineData("V")]
    [InlineData("Geo")]
    [InlineData("Hier")]
    [InlineData("Ts")]
    [InlineData("Tx")]
    public async Task UnsupportedTypesRefused(string column)
    {
        var result = await RunAsync($"SELECT Id, {column} FROM dbo.TypeZoo", Array.Empty<RelationalParameter>(), new[] { Col("Id", "int"), Col(column, "varchar") });

        Assert.Equal(RelationalErrorCodes.UnsupportedColumnType, result.ErrorCode);
        Assert.Empty(result.Records);
    }

    /// <summary>R16: a CAST in the template lets an author read a refused type as an allowed one.</summary>
    [LiveFact]
    public async Task ACastMakesARefusedTypeReadable()
    {
        var result = await RunAsync("SELECT Id, CAST(Doc AS nvarchar(max)) AS Doc FROM dbo.TypeZoo", Array.Empty<RelationalParameter>(), new[] { Col("Id", "int"), Col("Doc", "nvarchar") });

        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Equal("<a/>", Assert.Single(result.Records).GetProperty("Doc").GetString());
    }

    /// <summary>R24: a sensitive column is replaced by "[redacted]" in the provider output and its value is never read; no other column is affected.</summary>
    [LiveFact]
    public async Task SensitiveColumnIsRedactedInProviderOutput()
    {
        var result = await RunAsync(PoSql, new[] { Po("PO-1") }, PoColumns(sensitiveSupplier: true));

        var row = Assert.Single(result.Records);
        Assert.Equal("[redacted]", row.GetProperty("Supplier").GetString());
        Assert.Equal("PO-1", row.GetProperty("PoNumber").GetString());
        Assert.DoesNotContain("Acme", row.GetRawText(), StringComparison.Ordinal);
    }

    /// <summary>R11: the engine sets the fixed session options before the command, and the command runs inside one open transaction.</summary>
    [LiveFact]
    public async Task EngineSetsSessionOptions()
    {
        const string probe = "SELECT @@OPTIONS & 512 AS NoCount, @@OPTIONS & 16384 AS XactAbort, @@OPTIONS & 2 AS ImplicitTx, @@OPTIONS & 256 AS QuotedId, @@OPTIONS & 32 AS AnsiNulls, @@TRANCOUNT AS OpenTx, CAST(@@LOCK_TIMEOUT AS int) AS Lock, "
            + "(SELECT transaction_isolation_level FROM sys.dm_exec_sessions WHERE session_id = @@SPID) AS Isolation";
        var columns = new[] { "NoCount", "XactAbort", "ImplicitTx", "QuotedId", "AnsiNulls", "OpenTx", "Lock", "Isolation" }.Select(n => Col(n, n == "Isolation" ? "smallint" : "int")).ToArray();

        var fifteen = await RunAsync(probe, Array.Empty<RelationalParameter>(), columns);
        var two = await RunAsync(probe, Array.Empty<RelationalParameter>(), columns, limits: new RelationalExecutionLimits(1000, RelationalLimits.DefaultMaxBytes, 2));

        Assert.True(fifteen.IsOk, fifteen.ErrorCode);
        var row = Assert.Single(fifteen.Records);
        Assert.Equal(512, row.GetProperty("NoCount").GetInt32());
        Assert.Equal(16384, row.GetProperty("XactAbort").GetInt32());
        Assert.Equal(0, row.GetProperty("ImplicitTx").GetInt32());
        Assert.Equal(256, row.GetProperty("QuotedId").GetInt32());
        Assert.Equal(32, row.GetProperty("AnsiNulls").GetInt32());
        Assert.Equal(1, row.GetProperty("OpenTx").GetInt32());
        Assert.Equal(5000, row.GetProperty("Lock").GetInt32());
        Assert.Equal(2, row.GetProperty("Isolation").GetInt32());
        Assert.Equal(2000, Assert.Single(two.Records).GetProperty("Lock").GetInt32());
    }

    /// <summary>R12 [RW]: a write that slips past the validator (the provider runs whatever text it is given) is UNDONE: the insert ran (its row is read back inside the transaction) and is absent afterwards.</summary>
    [LiveFact]
    public async Task WriteThatSlipsPastTheValidatorIsUndone()
    {
        using var writer = _fixture.WriterLogin();
        await LiveSql.ExecAsync(LiveSql.ScratchDatabase, "DELETE FROM dbo.Probe; INSERT dbo.Probe (Val) VALUES (99);");

        var insert = await RunAsync("INSERT dbo.Probe (Val) VALUES (41); SELECT Val FROM dbo.Probe ORDER BY Val", Array.Empty<RelationalParameter>(), new[] { Col("Val", "int") }, writer);
        var delete = await RunAsync("DELETE FROM dbo.Probe; SELECT COUNT(*) AS N FROM dbo.Probe", Array.Empty<RelationalParameter>(), new[] { Col("N", "int") }, writer);
        var update = await RunAsync("UPDATE dbo.PurchaseOrders SET Amount = 1 WHERE PoNumber = 'PO-1'; SELECT Amount FROM dbo.PurchaseOrders WHERE PoNumber = 'PO-1'", Array.Empty<RelationalParameter>(), new[] { Col("Amount", "decimal") }, writer);
        var ddl = await RunAsync("CREATE TABLE dbo.ShouldNotExist (a int); SELECT OBJECT_ID(N'dbo.ShouldNotExist') AS Oid", Array.Empty<RelationalParameter>(), new[] { Col("Oid", "int") }, writer);

        Assert.Equal(new[] { 41, 99 }, insert.Records.Select(r => r.GetProperty("Val").GetInt32()).ToArray());
        Assert.Equal(0, Assert.Single(delete.Records).GetProperty("N").GetInt32());
        Assert.Equal(1m, Assert.Single(update.Records).GetProperty("Amount").GetDecimal());
        Assert.NotEqual(JsonValueKind.Null, Assert.Single(ddl.Records).GetProperty("Oid").ValueKind);
        Assert.Equal(1, await LiveSql.ScalarAsync(LiveSql.ScratchDatabase, "SELECT COUNT(*) FROM dbo.Probe;"));
        Assert.Equal(99, await LiveSql.ScalarAsync(LiveSql.ScratchDatabase, "SELECT Val FROM dbo.Probe;"));
        Assert.Equal(10050, await LiveSql.ScalarAsync(LiveSql.ScratchDatabase, "SELECT CAST(Amount * 100 AS bigint) FROM dbo.PurchaseOrders WHERE PoNumber = 'PO-1';"));
        Assert.Equal(0, await LiveSql.ScalarAsync(LiveSql.ScratchDatabase, "SELECT COUNT(*) FROM sys.objects WHERE name = N'ShouldNotExist';"));
    }

    /// <summary>R12 and R10: the read-only login simply cannot write (DB_PERMISSION_DENIED), and nothing changed.</summary>
    [LiveFact]
    public async Task TheReadOnlyLoginCannotWrite()
    {
        await LiveSql.ExecAsync(LiveSql.ScratchDatabase, "DELETE FROM dbo.Probe;");

        var result = await RunAsync("INSERT dbo.Probe (Val) VALUES (1); SELECT Val FROM dbo.Probe", Array.Empty<RelationalParameter>(), new[] { Col("Val", "int") });

        Assert.Equal(RelationalErrorCodes.DbPermissionDenied, result.ErrorCode);
        Assert.Equal(0, await LiveSql.ScalarAsync(LiveSql.ScratchDatabase, "SELECT COUNT(*) FROM dbo.Probe;"));
    }

    /// <summary>R10: database errors map to fixed codes, and the marker value, the object name, the login name and the password appear in no result and no log line.</summary>
    [LiveFact]
    public async Task ErrorsAreSanitised()
    {
        var logger = new CapturingLogger<SqlServerRelationalProvider>();
        var provider = ScratchFixture.NewProvider(logger);
        const string marker = "MARKER-7f3a";

        var conversion = await RunAsync("SELECT CAST(@v AS int) AS N", new[] { new RelationalParameter("v", RelationalValueType.String, marker, 40) }, new[] { Col("N", "int") }, provider: provider);
        var missing = await RunAsync("SELECT Id FROM dbo.NoSuchTable_MARKER9", Array.Empty<RelationalParameter>(), new[] { Col("Id", "int") }, provider: provider);
        using var wrong = _fixture.WrongPasswordLogin();
        var login = await RunAsync(PoSql, new[] { Po("PO-1") }, PoColumns(), wrong, provider: provider);
        var syntax = await RunAsync("SELECT FROM WHERE", Array.Empty<RelationalParameter>(), new[] { Col("Id", "int") }, provider: provider);

        Assert.Equal(RelationalErrorCodes.DbConversionFailed, conversion.ErrorCode);
        Assert.Equal(RelationalErrorCodes.DbObjectNotFound, missing.ErrorCode);
        Assert.Equal(RelationalErrorCodes.DbLoginFailed, login.ErrorCode);
        Assert.Equal(RelationalErrorCodes.DbQueryFailed, syntax.ErrorCode);
        var everything = string.Join('\n', logger.Lines) + JsonSerializer.Serialize(new[] { conversion.ErrorCode, missing.ErrorCode, login.ErrorCode, syntax.ErrorCode });
        foreach (var secret in new[] { marker, "NoSuchTable_MARKER9", ScratchFixture.ReaderUser, _fixture.ReaderPasswordForLeakChecks, "Conversion failed", "Invalid object name", "Login failed", @"localhost\SRI" })
        {
            Assert.DoesNotContain(secret, everything, StringComparison.OrdinalIgnoreCase);
        }
    }
}
