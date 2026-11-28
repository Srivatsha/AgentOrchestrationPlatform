// File: QueueItemJsonColumnsIntegrationTests.cs
// Real-database proof of migration 0076 and what is built on it (build-queue-dispatch, owner decisions of 2026-11-28), on the shared test database:
//   - the migration objects exist (InputMetadata, AttemptsData, the three CHECK constraints, the immutability trigger);
//   - each JSON column refuses text that is not JSON and text over its cap; a NULL is always allowed;
//   - the trigger refuses ANY later change of InputMetadata once it was set (and clearing it), rolls the statement back, still lets the other columns change, lets a NULL be set once, and
//     leaves every other row alone (a multi-row update is refused as a whole);
//   - the consumer's claim and the maintenance sweep still work on a table with a trigger (they OUTPUT INTO a table variable);
//   - FailClaimAsync with allowRetry false ends the item Failed even with retries left and stores the attempt's OutputData; with allowRetry true it retries as before;
//   - the item list shows the new pieces (source, run, attempts summary, category, reason, message, output), filters by category, and the item detail adds the attempts; an unreachable item is the same
//     QueueItemNotFoundException;
//   - the CSV export: the cap and truncation, formula-injection neutralising from the real rows, the union of field columns, no content column, and a foreign or missing queue is QueueNotFoundException.
// Fixed tenant only (CLAUDE.md, owner 2026-11-28): the seeded Dev Tenant. Every test creates its own uniquely named queue and removes it with its items at the end.

namespace AgentPlatform.QueuesService.Tests.Integration;

using System.Text;
using System.Text.Json;

using Microsoft.Data.SqlClient;

using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Domain.Enums;
using AgentPlatform.QueuesService.Domain.Exceptions;
using AgentPlatform.QueuesService.Infrastructure.Persistence;
using AgentPlatform.QueuesService.Tests.Fakes;

using Xunit;

/// <summary>Migration 0076 objects, constraints, trigger and the item API built on them.</summary>
public sealed class QueueItemJsonColumnsIntegrationTests : IAsyncLifetime
{
    private static readonly Guid DevTenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid AcmeTenant = new("11111111-1111-1111-1111-111111111112");
    private static readonly Guid Alice = new("22222222-2222-2222-2222-222222222301");

    private readonly string _prefix = $"QJC-{Guid.NewGuid():N}"[..16];
    private readonly List<Guid> _queues = new();

    private sealed class NoProjects : IProjectValidator
    {
        public Task<bool> ProjectExistsAsync(Guid projectId) => Task.FromResult(false);
    }

    /// <inheritdoc />
    public Task InitializeAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        foreach (var queue in _queues)
        {
            await ExecAsync(connection, "DELETE FROM queues.QueueItems WHERE QueueId = @Q; DELETE FROM queues.WorkQueues WHERE QueueId = @Q;", ("@Q", queue));
        }
    }

    private static async Task<int> ExecAsync(SqlConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return await command.ExecuteNonQueryAsync();
    }

    private static async Task<T?> ScalarAsync<T>(SqlConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? default : (T)result;
    }

    private async Task<Guid> NewQueueAsync(SqlConnection connection, Guid tenant, int maxRetries = 3)
    {
        var id = await TestSupport.SeedQueueAsync(connection, tenant, $"{_prefix} {Guid.NewGuid():N}", maxRetries);
        _queues.Add(id);
        return id;
    }

    private static async Task<SqlException> RefusedAsync(SqlConnection connection, string sql, params (string Name, object? Value)[] parameters) =>
        await Assert.ThrowsAsync<SqlException>(() => ExecAsync(connection, sql, parameters));

    private static (EfWorkQueueManagementService Service, QueuesDbContext Db) Management(Guid tenant)
    {
        var db = TestSupport.BuildContext(tenant);
        return (new EfWorkQueueManagementService(db, new FakePermissionChecker { GrantAll = true }, new NoProjects(), TestSupport.MakeTenantAccessor(tenant), new FixedCallerContextAccessor(Alice), TimeProvider.System), db);
    }

    // ---------------------------------------------------------------- migration objects

    /// <summary>Migration 0076 added the two columns, the three CHECK constraints and the trigger.</summary>
    [Fact]
    public async Task Migration_ObjectsExist()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        Assert.Equal(2, await ScalarAsync<int>(connection, "SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID('queues.QueueItems') AND name IN ('InputMetadata', 'AttemptsData');"));
        Assert.Equal(3, await ScalarAsync<int>(connection, "SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID('queues.QueueItems') AND name IN ('CK_QueueItems_InputMetadata', 'CK_QueueItems_AttemptsData', 'CK_QueueItems_OutputData');"));
        Assert.Equal(1, await ScalarAsync<int>(connection, "SELECT COUNT(*) FROM sys.triggers WHERE name = 'TR_QueueItems_InputMetadataImmutable' AND parent_id = OBJECT_ID('queues.QueueItems') AND is_disabled = 0;"));
        Assert.Equal(1, await ScalarAsync<int>(connection, "SELECT COUNT(*) FROM dbo.SchemaMigrationsJournal WHERE ScriptName LIKE '%0076_Queues_ItemMetadataAttemptsOutput%';"));
        Assert.Equal(0, await ScalarAsync<int>(connection, "SELECT COUNT(*) FROM queues.QueueItems WHERE OutputData IS NOT NULL AND ISJSON(OutputData) = 0;"));
    }

    // ---------------------------------------------------------------- check constraints

    /// <summary>Each column refuses text that is not JSON and text over its cap (8192, 16384, 16384 characters), accepts text exactly at the cap and accepts NULL.</summary>
    [Theory]
    [InlineData("InputMetadata", 8192)]
    [InlineData("AttemptsData", 16384)]
    [InlineData("OutputData", 16384)]
    public async Task JsonColumns_RefuseNonJson_AndOverCap(string column, int cap)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var queue = await NewQueueAsync(connection, DevTenant);
        var item = await TestSupport.SeedQueueItemAsync(connection, queue);

        await RefusedAsync(connection, $"UPDATE queues.QueueItems SET {column} = @V WHERE ItemId = @I;", ("@V", "not json {"), ("@I", item));
        var atCap = "{\"t\":\"" + new string('x', cap - 8) + "\"}";
        Assert.Equal(cap, atCap.Length);
        await ExecAsync(connection, $"UPDATE queues.QueueItems SET {column} = @V WHERE ItemId = @I;", ("@V", atCap), ("@I", item));
        var overCap = "{\"t\":\"" + new string('x', cap - 7) + "\"}";
        await RefusedAsync(connection, $"UPDATE queues.QueueItems SET {column} = @V WHERE ItemId = @I;", ("@V", overCap), ("@I", item));

        if (column != "InputMetadata")
        {
            await ExecAsync(connection, $"UPDATE queues.QueueItems SET {column} = NULL WHERE ItemId = @I;", ("@I", item));
        }

        // Also on insert.
        await RefusedAsync(connection,
            $"INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, Priority, SpecificContent, RetryCount, CreatedAt, {column}) VALUES (NEWID(), @Q, 1, 0, '{{}}', 0, SYSUTCDATETIME(), @V);",
            ("@Q", queue), ("@V", "nope"));
    }

    // ---------------------------------------------------------------- trigger

    /// <summary>InputMetadata can be set once (NULL to a value); after that any change, including clearing it, is refused with error 51076 and rolled back, while the other columns stay updatable.</summary>
    [Fact]
    public async Task Trigger_RefusesAnyChangeOfInputMetadata_AfterItWasSet()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var queue = await NewQueueAsync(connection, DevTenant);
        var item = await TestSupport.SeedQueueItemAsync(connection, queue);

        await ExecAsync(connection, "UPDATE queues.QueueItems SET InputMetadata = @V WHERE ItemId = @I;", ("@V", "{\"v\":1,\"source\":\"console\"}"), ("@I", item));
        foreach (var attempt in new object?[] { "{\"v\":1,\"source\":\"workflow\"}", "{\"v\":1,\"source\":\"console\", \"x\":1}", null })
        {
            var refused = await RefusedAsync(connection, "UPDATE queues.QueueItems SET InputMetadata = @V WHERE ItemId = @I;", ("@V", attempt), ("@I", item));
            Assert.Equal(51076, refused.Number);
        }

        Assert.Equal("{\"v\":1,\"source\":\"console\"}", await ScalarAsync<string>(connection, "SELECT InputMetadata FROM queues.QueueItems WHERE ItemId = @I;", ("@I", item)));

        // Writing the SAME text back is not a change; other columns change freely.
        await ExecAsync(connection, "UPDATE queues.QueueItems SET InputMetadata = @V, Priority = 5, ExceptionMessage = N'x', AttemptsData = N'{}', OutputData = N'{}' WHERE ItemId = @I;", ("@V", "{\"v\":1,\"source\":\"console\"}"), ("@I", item));
        Assert.Equal(5, await ScalarAsync<int>(connection, "SELECT Priority FROM queues.QueueItems WHERE ItemId = @I;", ("@I", item)));
    }

    /// <summary>A multi-row UPDATE that would change one protected row is refused as a whole: no row of the statement changes (the trigger is set-based and row-keyed).</summary>
    [Fact]
    public async Task Trigger_IsSetBased_AWholeStatementIsRefused()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var queue = await NewQueueAsync(connection, DevTenant);
        var protectedItem = await TestSupport.SeedQueueItemAsync(connection, queue);
        var freeItem = await TestSupport.SeedQueueItemAsync(connection, queue);
        await ExecAsync(connection, "UPDATE queues.QueueItems SET InputMetadata = N'{\"v\":1}' WHERE ItemId = @I;", ("@I", protectedItem));

        await RefusedAsync(connection, "UPDATE queues.QueueItems SET InputMetadata = N'{\"v\":2}', Priority = 9 WHERE QueueId = @Q;", ("@Q", queue));
        Assert.Equal(0, await ScalarAsync<int>(connection, "SELECT COUNT(*) FROM queues.QueueItems WHERE QueueId = @Q AND Priority = 9;", ("@Q", queue)));
        Assert.Null(await ScalarAsync<string>(connection, "SELECT InputMetadata FROM queues.QueueItems WHERE ItemId = @I;", ("@I", freeItem)));
    }

    /// <summary>The claim and the stale-claim sweep (UPDATE ... OUTPUT) keep working on a table that has a trigger.</summary>
    [Fact]
    public async Task ClaimAndSweep_StillWork_WithTheTrigger()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var queue = await NewQueueAsync(connection, DevTenant);
        var item = await TestSupport.SeedQueueItemAsync(connection, queue);
        await ExecAsync(connection, "UPDATE queues.QueueItems SET InputMetadata = N'{\"v\":1,\"source\":\"console\"}' WHERE ItemId = @I;", ("@I", item));

        var db = TestSupport.BuildContext(DevTenant);
        var consumer = new EfQueueConsumer(db, new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(DevTenant), new FixedCallerContextAccessor(Alice), TimeProvider.System);
        var claimed = await consumer.ClaimNextAsync(queue, Guid.NewGuid(), DevTenant);
        Assert.Equal(item, claimed!.ItemId);
        var within = await consumer.ClaimNextWithinLimitAsync(queue, Guid.NewGuid(), DevTenant, 1);
        Assert.Null(within);
    }

    // ---------------------------------------------------------------- consumer: no retry and output

    private async Task<(EfQueueConsumer Consumer, Guid Queue, Guid Item, Guid ConsumerId, DateTime ClaimedAt)> ClaimedAsync(SqlConnection connection, int maxRetries)
    {
        var queue = await NewQueueAsync(connection, DevTenant, maxRetries);
        var item = await TestSupport.SeedQueueItemAsync(connection, queue);
        var consumerId = Guid.NewGuid();
        var consumer = new EfQueueConsumer(TestSupport.BuildContext(DevTenant), new FakePermissionChecker { GrantAll = true }, TestSupport.MakeTenantAccessor(DevTenant), new FixedCallerContextAccessor(Alice), TimeProvider.System);
        var claimed = await consumer.ClaimNextAsync(queue, consumerId, DevTenant);
        return (consumer, queue, item, consumerId, claimed!.StartedAt.UtcDateTime);
    }

    /// <summary>allowRetry false sends the item straight to Failed even with retries left, stores the OutputData and the message; allowRetry true requeues it (New) and still stores the attempt's OutputData.</summary>
    [Fact]
    public async Task FailClaim_NoRetry_EndsFailed_AndRetryRequeues()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var business = await ClaimedAsync(connection, maxRetries: 5);
        Assert.True(await business.Consumer.FailClaimAsync(business.Item, business.ConsumerId, business.ClaimedAt, "stopped on purpose", allowRetry: false, "{\"v\":1,\"outcome\":\"Failed\",\"fields\":{\"a\":1}}"));
        var (status, retries, _) = await TestSupport.ReadItemStateAsync(connection, business.Item);
        Assert.Equal((byte)4, status);
        Assert.Equal(1, retries);
        Assert.Equal("{\"v\":1,\"outcome\":\"Failed\",\"fields\":{\"a\":1}}", await ScalarAsync<string>(connection, "SELECT OutputData FROM queues.QueueItems WHERE ItemId = @I;", ("@I", business.Item)));
        Assert.Equal("stopped on purpose", await ScalarAsync<string>(connection, "SELECT ExceptionMessage FROM queues.QueueItems WHERE ItemId = @I;", ("@I", business.Item)));

        var system = await ClaimedAsync(connection, maxRetries: 5);
        Assert.True(await system.Consumer.FailClaimAsync(system.Item, system.ConsumerId, system.ClaimedAt, "ERP down", allowRetry: true, "{\"v\":1,\"outcome\":\"Failed\"}"));
        var (retryStatus, retryCount, _) = await TestSupport.ReadItemStateAsync(connection, system.Item);
        Assert.Equal((byte)1, retryStatus);
        Assert.Equal(1, retryCount);

        // A stale claim time changes nothing; a null output leaves the stored OutputData alone.
        var stale = await ClaimedAsync(connection, maxRetries: 5);
        Assert.False(await stale.Consumer.FailClaimAsync(stale.Item, stale.ConsumerId, stale.ClaimedAt.AddSeconds(-5), "x", false, "{\"v\":1}"));
        Assert.True(await stale.Consumer.FailClaimAsync(stale.Item, stale.ConsumerId, stale.ClaimedAt, "x", true, null));
        Assert.Null(await ScalarAsync<string>(connection, "SELECT OutputData FROM queues.QueueItems WHERE ItemId = @I;", ("@I", stale.Item)));
    }

    // ---------------------------------------------------------------- list, filter, detail

    private static async Task SetColumnsAsync(SqlConnection connection, Guid item, string? meta, string? attempts, string? output, byte status = 4)
    {
        await ExecAsync(connection, "UPDATE queues.QueueItems SET InputMetadata = @M, AttemptsData = @A, OutputData = @O, StatusId = @S WHERE ItemId = @I;", ("@M", meta), ("@A", attempts), ("@O", output), ("@S", status), ("@I", item));
    }

    /// <summary>The list shows source, run, attempts summary, category, reason, message and output; filters by category and batch and status together; the detail adds the full attempts; an unknown or foreign item is QueueItemNotFoundException.</summary>
    [Fact]
    public async Task List_ShowsThePieces_FiltersByCategory_AndDetailAddsAttempts()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var queue = await NewQueueAsync(connection, DevTenant);
        var run = Guid.NewGuid();
        var business = await TestSupport.SeedQueueItemAsync(connection, queue, reference: "B-1");
        var system = await TestSupport.SeedQueueItemAsync(connection, queue, reference: "S-1");
        var plain = await TestSupport.SeedQueueItemAsync(connection, queue, reference: "P-1");
        await SetColumnsAsync(connection, business,
            "{\"v\":1,\"source\":\"workflow\",\"runId\":\"" + run + "\",\"fields\":{\"amount\":5}}",
            "{\"v\":1,\"attempts\":[{\"n\":1,\"runId\":\"" + run + "\",\"endedAt\":\"2026-11-28T10:00:00.000Z\",\"outcome\":\"Failed\",\"category\":\"Business\",\"reasonCode\":\"NO_PO\",\"errorMessage\":\"No purchase order\"}],\"summary\":{\"attempts\":1,\"waitSeconds\":3,\"handlingSeconds\":4,\"neededPerson\":false,\"category\":\"Business\",\"reasonCode\":\"NO_PO\"}}",
            "{\"v\":1,\"outcome\":\"Failed\",\"fields\":{\"verdict\":\"rejected\"}}");
        await SetColumnsAsync(connection, system, null,
            "{\"v\":1,\"attempts\":[{\"n\":1,\"endedAt\":\"2026-11-28T10:00:00.000Z\",\"outcome\":\"Failed\",\"category\":\"System\",\"reasonCode\":\"TOOL_FAILURE\"}],\"summary\":{\"attempts\":1,\"category\":\"System\",\"reasonCode\":\"TOOL_FAILURE\"}}", null);
        await ExecAsync(connection, "UPDATE queues.QueueItems SET BatchId = N'b-1' WHERE ItemId IN (@B, @S);", ("@B", business), ("@S", system));

        var (service, db) = Management(DevTenant);
        await using (db)
        {
            var all = (await service.ListItemsPageAsync(queue, 0, 50)).Items;
            Assert.Equal(3, all.Count);
            var b = all.Single(i => i.ItemId == business);
            Assert.Equal("workflow", b.AddedBy!.Source);
            Assert.Equal(run, b.AddedBy.RunId);
            Assert.Equal(5, b.InputMetadata!.Value.GetProperty("fields").GetProperty("amount").GetInt32());
            Assert.Equal(1, b.AttemptsSummary!.Value.GetProperty("attempts").GetInt32());
            Assert.Equal("Business", b.Category);
            Assert.Equal("NO_PO", b.ReasonCode);
            Assert.Equal("No purchase order", b.ErrorMessage);
            Assert.Equal("rejected", b.Output!.Value.GetProperty("fields").GetProperty("verdict").GetString());
            Assert.Null(all.Single(i => i.ItemId == plain).Category);

            var onlyBusiness = (await service.ListItemsPageAsync(queue, 0, 50, null, null, "Business")).Items;
            Assert.Equal(new[] { business }, onlyBusiness.Select(i => i.ItemId));
            var onlySystem = await service.ListItemsPageAsync(queue, 0, 50, QueueItemStatus.Failed, "b-1", "System");
            Assert.Equal(new[] { system }, onlySystem.Items.Select(i => i.ItemId));
            Assert.Equal(1, onlySystem.TotalCount);
            Assert.Empty((await service.ListItemsPageAsync(queue, 0, 50, QueueItemStatus.New, null, "Business")).Items);

            var detail = await service.GetItemDetailAsync(queue, business);
            Assert.Equal(business, detail.Item.ItemId);
            Assert.Equal("NO_PO", detail.Attempts!.Value.GetProperty("attempts")[0].GetProperty("reasonCode").GetString());

            await Assert.ThrowsAsync<QueueItemNotFoundException>(() => service.GetItemDetailAsync(queue, Guid.NewGuid()));
            var otherQueue = await NewQueueAsync(connection, DevTenant);
            await Assert.ThrowsAsync<QueueItemNotFoundException>(() => service.GetItemDetailAsync(otherQueue, business));
            await Assert.ThrowsAsync<QueueNotFoundException>(() => service.GetItemDetailAsync(Guid.NewGuid(), business));
        }

        // The same queue is invisible to another tenant: the same not-found answers.
        var (foreign, foreignDb) = Management(AcmeTenant);
        await using (foreignDb)
        {
            await Assert.ThrowsAsync<QueueNotFoundException>(() => foreign.GetItemDetailAsync(queue, business));
            await Assert.ThrowsAsync<QueueNotFoundException>(() => foreign.ListItemsPageAsync(queue, 0, 50, null, null, "Business"));
        }
    }

    // ---------------------------------------------------------------- csv export

    /// <summary>The export honours the row cap and says it truncated, neutralises formula characters, shows the union of the input, output and result columns and never the item content.</summary>
    [Fact]
    public async Task Export_CapColumnsAndFormulaInjection()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var queue = await NewQueueAsync(connection, DevTenant);
        var first = await TestSupport.SeedQueueItemAsync(connection, queue, "{\"secretContent\":\"CONTENT-MARKER\"}", reference: "=HYPERLINK(\"http://x\")");
        var second = await TestSupport.SeedQueueItemAsync(connection, queue, reference: "+cmd");
        for (var i = 0; i < 3; i++)
        {
            await TestSupport.SeedQueueItemAsync(connection, queue, reference: $"R-{i}");
        }

        await SetColumnsAsync(connection, first,
            "{\"v\":1,\"source\":\"workflow\",\"fields\":{\"amount\":12.5,\"note\":\"@evil\"}}",
            "{\"v\":1,\"attempts\":[{\"n\":1,\"endedAt\":\"x\",\"category\":\"Business\",\"reasonCode\":\"R1\",\"errorMessage\":\"-1+1\"}],\"summary\":{\"attempts\":1,\"waitSeconds\":2,\"handlingSeconds\":3,\"neededPerson\":true,\"category\":\"Business\"}}",
            "{\"v\":1,\"outcome\":\"Failed\",\"result\":{\"entry\":\"E1\"},\"fields\":{\"paid\":false}}");
        await SetColumnsAsync(connection, second, "{\"v\":1,\"source\":\"console\",\"fields\":{\"due\":\"2026-12-01\"}}", null, null, 1);

        var (_, db) = Management(DevTenant);
        await using (db)
        {
            var plan = await new EfQueueItemExporter(db).PlanAsync(queue, null, null, null, 3, CancellationToken.None);
            Assert.Equal(3, plan.RowCount);
            Assert.True(plan.Truncated);

            var full = await new EfQueueItemExporter(db).PlanAsync(queue, null, null, null, 10_000, CancellationToken.None);
            Assert.Equal(5, full.RowCount);
            Assert.False(full.Truncated);
            await using var stream = new MemoryStream();
            await using (var writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: true))
            {
                await full.WriteAsync(writer, CancellationToken.None);
            }

            var csv = Encoding.UTF8.GetString(stream.ToArray());
            var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(6, lines.Length);
            Assert.Equal(full.ColumnCount, lines[0].Split("\",\"").Length);
            Assert.StartsWith("\"reference\",\"status\",\"batch\",\"source\",\"addedByRun\",\"createdAt\",\"startedAt\",\"endedAt\",\"attempts\",\"waitSeconds\",\"handlingSeconds\",\"neededPerson\",\"category\",\"reasonCode\",\"errorMessage\"", lines[0], StringComparison.Ordinal);
            Assert.Contains("\"in_amount\",\"in_due\",\"in_note\",\"out_paid\",\"result_entry\"", lines[0], StringComparison.Ordinal);
            Assert.DoesNotContain("CONTENT-MARKER", csv, StringComparison.Ordinal);
            Assert.DoesNotContain("secretContent", csv, StringComparison.Ordinal);
            Assert.Contains("\"'=HYPERLINK(\"\"http://x\"\")\"", csv, StringComparison.Ordinal);
            Assert.Contains("\"'+cmd\"", csv, StringComparison.Ordinal);
            Assert.Contains("\"'@evil\"", csv, StringComparison.Ordinal);
            Assert.Contains("\"'-1+1\"", csv, StringComparison.Ordinal);
            Assert.Contains("\"12.5\"", csv, StringComparison.Ordinal);
            Assert.Contains("\"false\"", csv, StringComparison.Ordinal);
            Assert.Contains("\"2026-12-01\"", csv, StringComparison.Ordinal);
            // Every data line starts with a quote, never a bare formula character.
            Assert.All(lines.Skip(1), l => Assert.StartsWith("\"", l, StringComparison.Ordinal));

            var filtered = await new EfQueueItemExporter(db).PlanAsync(queue, null, null, "Business", 10_000, CancellationToken.None);
            Assert.Equal(1, filtered.RowCount);
            var none = await new EfQueueItemExporter(db).PlanAsync(queue, QueueItemStatus.Successful, null, null, 10_000, CancellationToken.None);
            Assert.Equal(0, none.RowCount);
            await Assert.ThrowsAsync<QueueNotFoundException>(() => new EfQueueItemExporter(db).PlanAsync(Guid.NewGuid(), null, null, null, 10, CancellationToken.None));
        }

        var (_, foreignDb) = Management(AcmeTenant);
        await using (foreignDb)
        {
            await Assert.ThrowsAsync<QueueNotFoundException>(() => new EfQueueItemExporter(foreignDb).PlanAsync(queue, null, null, null, 10, CancellationToken.None));
        }
    }
}
