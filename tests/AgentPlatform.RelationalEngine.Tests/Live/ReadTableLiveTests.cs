// File: ReadTableLiveTests.cs
// LIVE tests of read-table calls through the REAL provider on the scratch database (threat model R8, R9, R19, R24): typed filters, ordering and paging; startsWith
// escaping of %, _ and [ (a row that begins "500" must NOT match "50%"); the model cannot inject identifiers (nothing is sent: the resolver is never called); a
// renamed column, a missing object and a retyped column are SCHEMA_DRIFT before any row is read; a sensitive column is selected as a constant so its value never leaves
// the server; the row cap applies.

using AgentPlatform.RelationalEngine.Application.Login;
using AgentPlatform.RelationalEngine.Application.Provider;
using AgentPlatform.RelationalEngine.Domain;
using AgentPlatform.RelationalEngine.SqlServer;
using Xunit;

namespace AgentPlatform.RelationalEngine.Tests.Live;

/// <summary>Read-table behaviour on a real SQL Server.</summary>
[Collection(ScratchCollection.Name)]
public sealed class ReadTableLiveTests
{
    private static readonly RelationalColumnDeclaration[] Declared =
    {
        new("PoNumber", "varchar", false), new("Supplier", "nvarchar", false), new("Amount", "decimal", false), new("PoDate", "date", false), new("Notes", "nvarchar", false),
    };

    private readonly ScratchFixture _fixture;

    /// <summary>Creates the tests over the shared fixture.</summary>
    /// <param name="fixture">The scratch database.</param>
    public ReadTableLiveTests(ScratchFixture fixture) => _fixture = fixture;

    private static ReadTableOperation Op(
        string[]? select = null, ReadTableFilter[]? filters = null, ReadTableOrder[]? order = null, int offset = 0, RelationalColumnDeclaration[]? declared = null, string schema = "dbo", string name = "PurchaseOrders",
        string[]? keys = null) =>
        new(schema, name, declared ?? Declared, select ?? new[] { "PoNumber", "Supplier", "Amount" }, filters ?? Array.Empty<ReadTableFilter>(), order ?? Array.Empty<ReadTableOrder>(), keys ?? new[] { "PoNumber" }, offset);

    private async Task<RelationalReadResult> RunAsync(ReadTableOperation operation, RelationalExecutionLimits? limits = null, SqlServerRelationalProvider? provider = null)
    {
        using var login = _fixture.ReaderLogin();
        return await (provider ?? ScratchFixture.NewProvider()).ExecuteReadAsync(new RelationalReadRequest(_fixture.Context(login, limits), operation), default);
    }

    private static string[] Numbers(RelationalReadResult result) => result.Records.Select(r => r.GetProperty("PoNumber").GetString()!).ToArray();

    /// <summary>R9: every fixed operator works with typed values: eq, ne, lt, le, gt, ge, in, isNull, isNotNull.</summary>
    [LiveFact]
    public async Task FixedOperatorsWork()
    {
        ReadTableFilter F(string column, FilterOperator op, params object?[] values) => new(column, op, values);

        Assert.Equal(new[] { "PO-1" }, Numbers(await RunAsync(Op(filters: new[] { F("PoNumber", FilterOperator.Eq, "PO-1") }))));
        Assert.Equal(new[] { "PO-2", "PO-3", "PO-4" }, Numbers(await RunAsync(Op(filters: new[] { F("PoNumber", FilterOperator.Ne, "PO-1") }))));
        Assert.Equal(new[] { "PO-3", "PO-4" }, Numbers(await RunAsync(Op(filters: new[] { F("Amount", FilterOperator.Lt, 10m) }))));
        Assert.Equal(new[] { "PO-1", "PO-3", "PO-4" }, Numbers(await RunAsync(Op(filters: new[] { F("Amount", FilterOperator.Le, 100.5m) }))));
        Assert.Equal(new[] { "PO-2" }, Numbers(await RunAsync(Op(filters: new[] { F("Amount", FilterOperator.Gt, 100.5m) }))));
        Assert.Equal(new[] { "PO-1", "PO-2" }, Numbers(await RunAsync(Op(filters: new[] { F("Amount", FilterOperator.Ge, 100.5m) }))));
        Assert.Equal(new[] { "PO-1", "PO-3" }, Numbers(await RunAsync(Op(filters: new[] { F("PoNumber", FilterOperator.In, "PO-1", "PO-3", "PO-404") }))));
        Assert.Equal(new[] { "PO-2", "PO-3", "PO-4" }, Numbers(await RunAsync(Op(filters: new[] { F("Notes", FilterOperator.IsNull) }))));
        Assert.Equal(new[] { "PO-1" }, Numbers(await RunAsync(Op(filters: new[] { F("Notes", FilterOperator.IsNotNull) }))));
        Assert.Equal(new[] { "PO-1", "PO-2" }, Numbers(await RunAsync(Op(filters: new[] { F("PoDate", FilterOperator.Lt, new DateOnly(2026, 3, 1)) }))));
    }

    /// <summary>R9: startsWith escapes %, _ and [, so "50%" matches only the supplier "50% off_[x]" and never "500 Big"; special characters match literally.</summary>
    [LiveFact]
    public async Task StartsWithEscapesWildcards()
    {
        ReadTableFilter Starts(string value) => new("Supplier", FilterOperator.StartsWith, new object?[] { value });

        Assert.Equal(new[] { "PO-3" }, Numbers(await RunAsync(Op(filters: new[] { Starts("50%") }))));
        Assert.Equal(new[] { "PO-3" }, Numbers(await RunAsync(Op(filters: new[] { Starts("50% off_[x") }))));
        Assert.Equal(new[] { "PO-3", "PO-4" }, Numbers(await RunAsync(Op(filters: new[] { Starts("50") }))));
        Assert.Empty((await RunAsync(Op(filters: new[] { Starts("_") }))).Records);
        Assert.Empty((await RunAsync(Op(filters: new[] { Starts("[") }))).Records);
        Assert.Empty((await RunAsync(Op(filters: new[] { Starts("%") }))).Records);
        Assert.Equal(new[] { "PO-1" }, Numbers(await RunAsync(Op(filters: new[] { Starts("Acme") }))));
    }

    /// <summary>R9: order columns and direction come from the declaration and an enum; paging uses bound OFFSET and FETCH over a deterministic order (the key is appended).</summary>
    [LiveFact]
    public async Task OrderingAndPagingAreDeterministic()
    {
        var descending = await RunAsync(Op(order: new[] { new ReadTableOrder("Amount", true) }));
        var page = await RunAsync(Op(order: new[] { new ReadTableOrder("PoNumber", false) }, offset: 1), new RelationalExecutionLimits(2, RelationalLimits.DefaultMaxBytes, 15));

        Assert.Equal(new[] { "PO-2", "PO-1", "PO-4", "PO-3" }, Numbers(descending));
        Assert.Equal(new[] { "PO-2", "PO-3" }, Numbers(page));
        Assert.True(page.Truncated);
        Assert.Equal("rows", page.TruncatedBy);
    }

    /// <summary>R9: without declared key columns the order falls back to every selected column, so paging stays stable.</summary>
    [LiveFact]
    public async Task WithoutKeysTheOrderUsesTheSelectedColumns()
    {
        var result = await RunAsync(Op(keys: Array.Empty<string>(), select: new[] { "PoNumber" }));

        Assert.Equal(new[] { "PO-1", "PO-2", "PO-3", "PO-4" }, Numbers(result));
    }

    /// <summary>R8: the model cannot inject identifiers: each hostile name is COLUMN_NOT_DECLARED before any connection (the resolver is never called) and the table is intact.</summary>
    [LiveFact]
    public async Task ModelCannotInjectIdentifiers()
    {
        var resolver = new CountingResolver(_ => new[] { System.Net.IPAddress.Loopback });
        var provider = ScratchFixture.NewProvider(null, resolver);
        var hostile = new[] { "x]; DROP TABLE dbo.PurchaseOrders--", "*", "name FROM sys.objects--", "Token", "PoNumber, Supplier", "[PoNumber]", "ponumber", "PoNumber\u0000" };

        foreach (var name in hostile)
        {
            var selected = await RunAsync(Op(select: new[] { name }), provider: provider);
            var filtered = await RunAsync(Op(filters: new[] { new ReadTableFilter(name, FilterOperator.Eq, new object?[] { "x" }) }), provider: provider);
            var ordered = await RunAsync(Op(order: new[] { new ReadTableOrder(name, false) }), provider: provider);

            Assert.Equal(RelationalErrorCodes.ColumnNotDeclared, selected.ErrorCode);
            Assert.Equal(RelationalErrorCodes.ColumnNotDeclared, filtered.ErrorCode);
            Assert.Equal(RelationalErrorCodes.ColumnNotDeclared, ordered.ErrorCode);
        }

        Assert.Equal(0, resolver.Calls);
        Assert.Equal(4, await LiveSql.ScalarAsync(LiveSql.ScratchDatabase, "SELECT COUNT(*) FROM dbo.PurchaseOrders;"));
    }

    /// <summary>R8 and R9: more than 100 in values, an offset above 100,000, a negative offset, an operator value of the wrong type and a startsWith on a number are refused before connecting.</summary>
    [LiveFact]
    public async Task OutOfBoundsRequestsAreRefusedBeforeConnecting()
    {
        var resolver = new CountingResolver(_ => new[] { System.Net.IPAddress.Loopback });
        var provider = ScratchFixture.NewProvider(null, resolver);
        var many = Enumerable.Range(0, 101).Select(i => (object?)("PO-" + i)).ToArray();
        var cases = new[]
        {
            Op(filters: new[] { new ReadTableFilter("PoNumber", FilterOperator.In, many) }),
            Op(filters: new[] { new ReadTableFilter("PoNumber", FilterOperator.In, Array.Empty<object?>()) }),
            Op(offset: 100_001),
            Op(offset: -1),
            Op(filters: new[] { new ReadTableFilter("Amount", FilterOperator.Eq, new object?[] { "ten" }) }),
            Op(filters: new[] { new ReadTableFilter("Amount", FilterOperator.StartsWith, new object?[] { "1" }) }),
            Op(filters: new[] { new ReadTableFilter("PoNumber", FilterOperator.Eq, new object?[] { null }) }),
            Op(filters: new[] { new ReadTableFilter("PoNumber", FilterOperator.IsNull, new object?[] { "x" }) }),
        };

        foreach (var operation in cases)
        {
            var result = await RunAsync(operation, provider: provider);

            Assert.Equal(RelationalErrorCodes.InvalidArguments, result.ErrorCode);
        }

        Assert.Equal(0, resolver.Calls);
        Assert.True((await RunAsync(Op(offset: 100_000), provider: provider)).IsOk);
    }

    /// <summary>R8: a renamed column, a missing object and a retyped column are SCHEMA_DRIFT and nothing is read; renaming back restores the call.</summary>
    [LiveFact]
    public async Task SchemaDriftRefused()
    {
        await LiveSql.ExecAsync(LiveSql.ScratchDatabase, "EXEC sp_rename N'dbo.PurchaseOrders.Supplier', N'SupplierX', N'COLUMN';");
        try
        {
            var renamed = await RunAsync(Op());

            Assert.Equal(RelationalErrorCodes.SchemaDrift, renamed.ErrorCode);
            Assert.Empty(renamed.Records);
        }
        finally
        {
            await LiveSql.ExecAsync(LiveSql.ScratchDatabase, "EXEC sp_rename N'dbo.PurchaseOrders.SupplierX', N'Supplier', N'COLUMN';");
        }

        var missing = await RunAsync(Op(name: "NoSuchObject"));
        var retyped = await RunAsync(Op(declared: Declared.Select(c => c.Name == "Amount" ? c with { SqlType = "int" } : c).ToArray()));
        var again = await RunAsync(Op());

        Assert.Equal(RelationalErrorCodes.SchemaDrift, missing.ErrorCode);
        Assert.Equal(RelationalErrorCodes.SchemaDrift, retyped.ErrorCode);
        Assert.True(again.IsOk, again.ErrorCode);
    }

    /// <summary>R24: a sensitive column is selected as the constant [redacted], so the real value never leaves the server, and the statement text proves it.</summary>
    [LiveFact]
    public async Task SensitiveColumnIsNeverSelected()
    {
        using var capture = new SqlStatementCapture();
        var declared = Declared.Select(c => c.Name == "Supplier" ? c with { Sensitive = true } : c).ToArray();

        var result = await RunAsync(Op(declared: declared, order: new[] { new ReadTableOrder("Supplier", false) }));

        Assert.True(result.IsOk, result.ErrorCode);
        Assert.All(result.Records, r => Assert.Equal("[redacted]", r.GetProperty("Supplier").GetString()));
        Assert.DoesNotContain("Acme", string.Join(' ', result.Records.Select(r => r.GetRawText())), StringComparison.Ordinal);
        var select = Assert.Single(capture.Statements, s => s.StartsWith("SELECT [PoNumber]", StringComparison.Ordinal));
        Assert.Contains("N'[redacted]' AS [Supplier]", select, StringComparison.Ordinal);
        Assert.Equal(new[] { "PO-1", "PO-2", "PO-3", "PO-4" }, Numbers(result).OrderBy(n => n).ToArray());
        Assert.Contains("ORDER BY [t].[Supplier] ASC", select, StringComparison.Ordinal);
    }

    /// <summary>R19: the row cap applies to read-table too (2 of 4 rows, truncated by rows).</summary>
    [LiveFact]
    public async Task RowCapApplies()
    {
        var result = await RunAsync(Op(), new RelationalExecutionLimits(2, RelationalLimits.DefaultMaxBytes, 15));

        Assert.Equal(2, result.Records.Count);
        Assert.True(result.Truncated);
    }

    /// <summary>R8: a hostile VALUE (the model's filter value) stays a value even on the write-capable login.</summary>
    [LiveFact]
    public async Task HostileFilterValueStaysAValue()
    {
        using var writer = _fixture.WriterLogin();
        var op = Op(filters: new[] { new ReadTableFilter("PoNumber", FilterOperator.Eq, new object?[] { "x'; DROP TABLE dbo.PurchaseOrders;--" }) });

        var result = await ScratchFixture.NewProvider().ExecuteReadAsync(new RelationalReadRequest(_fixture.Context(writer), op), default);

        Assert.True(result.IsOk, result.ErrorCode);
        Assert.Empty(result.Records);
        Assert.Equal(4, await LiveSql.ScalarAsync(LiveSql.ScratchDatabase, "SELECT COUNT(*) FROM dbo.PurchaseOrders;"));
    }
}
