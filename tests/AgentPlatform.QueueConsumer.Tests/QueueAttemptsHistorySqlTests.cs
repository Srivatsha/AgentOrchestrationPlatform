// File: QueueAttemptsHistorySqlTests.cs
// Real-SQL proof (AGENTPLATFORM_TEST_DATABASE) of the item attempts history and the outcome write order (build-queue-dispatch, owner decisions of 2026-11-28), with the REAL
// SqlQueueItemHistoryStore, SqlQueueRunFactsReader, SqlQueueRunLinkStore and EfQueueConsumer inside the REAL QueueConsumerCycle:
//   - parallel UpdateAsync calls for 2 to 5 distinct run ids on one item lose no entry (the row lock serialises them);
//   - crash replay: an end entry already recorded, the outcome written afterwards, the cycle running again leaves ONE ended entry and a correct summary; an outcome write that fails
//     records no ended entry until it succeeds;
//   - the OutputData of a later attempt replaces the output of an earlier failed attempt;
//   - a stale-claim outcome (the item's claim moved on) leaves the item's state, RetryCount and OutputData untouched and records NO ended entry (the history is written only after
//     the claim-guarded update succeeded);
//   - tenant isolation: another tenant's item or run is never written (false) or read (null).
// Fixed tenants and users only (CLAUDE.md, owner 2026-11-28): the seeded Dev Tenant and Acme Corp and Alice. Every test creates its own uniquely named workflow, trigger, queue, items and
// runs inside Dev Tenant and removes them at the end. The cycle runs against a link store filtered to this test's own items, so it never touches another test's rows.

using System.Text.Json;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;
using AgentPlatform.QueueConsumer.Application;
using AgentPlatform.QueueConsumer.Infrastructure;
using AgentPlatform.QueuesService.Application.Interfaces;
using AgentPlatform.QueuesService.Application.Models;
using AgentPlatform.QueuesService.Domain.Enums;
using AgentPlatform.QueuesService.Infrastructure.Persistence;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using AgentPlatform.WorkflowRegistry.Application.Models;

using Xunit;

namespace AgentPlatform.QueueConsumer.Tests;

/// <summary>Attempts history, outcome write order and tenant isolation over real SQL.</summary>
[Collection(SweepCollection.Name)]
public sealed class QueueAttemptsHistorySqlTests : IAsyncLifetime
{
    private const string GraphJson = "{\"startNodeId\":\"start\",\"nodes\":[{\"nodeId\":\"start\",\"nodeType\":\"terminal\",\"displayName\":\"Start\",\"properties\":{}}],\"edges\":[]}";

    private static readonly Guid DevTenant = new("11111111-1111-1111-1111-111111111111");
    private static readonly Guid AcmeTenant = new("11111111-1111-1111-1111-111111111112");
    private static readonly Guid Alice = new("22222222-2222-2222-2222-222222222301");

    private readonly string _prefix = $"QAH-{Guid.NewGuid():N}"[..16];
    private readonly Guid _workflowId = Guid.NewGuid();
    private readonly Guid _versionId = Guid.NewGuid();
    private readonly Guid _triggerId = Guid.NewGuid();
    private readonly Guid _queueId = Guid.NewGuid();
    private readonly List<Guid> _items = new();
    private readonly List<Guid> _runs = new();

    // ---------------------------------------------------------------- database helpers

    private static async Task ExecAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private static async Task<T?> ScalarAsync<T>(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? default : (T)result;
    }

    /// <inheritdoc />
    public async Task InitializeAsync() => await ExecAsync(@"
        INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, Description, CreatedBy, CreatedAt) VALUES (@W, @T, @WN, 'attempts history test', @U, SYSUTCDATETIME());
        INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId, CreatedAt)
            VALUES (@V, @W, 1, @G, HASHBYTES('SHA2_256', @G), 'Draft', @U, SYSUTCDATETIME());
        INSERT INTO queues.WorkQueues (QueueId, TenantId, Name, MaxRetries) VALUES (@Q, @T, @QN, 3);
        INSERT INTO registry.Triggers (TriggerId, WorkflowId, TriggerType, ConfigJson, IsEnabled) VALUES (@Trg, @W, 'Queue', @C, 0);",
        ("@W", _workflowId), ("@T", DevTenant), ("@WN", $"{_prefix} wf"), ("@U", Alice), ("@V", _versionId), ("@G", GraphJson), ("@Q", _queueId), ("@QN", $"{_prefix} queue"),
        ("@Trg", _triggerId), ("@C", new QueueTriggerConfig(_queueId, 2).ToJson()));

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        async Task Try(string sql)
        {
            try
            {
                await ExecAsync(sql, ("@Q", _queueId), ("@W", _workflowId));
            }
            catch (SqlException)
            {
            }
        }

        await Try("DELETE FROM queues.QueueItemRuns WHERE ItemId IN (SELECT ItemId FROM queues.QueueItems WHERE QueueId = @Q);");
        await Try("DELETE FROM queues.QueueItems WHERE QueueId = @Q;");
        await Try("DELETE FROM queues.WorkQueues WHERE QueueId = @Q;");
        await Try("DELETE FROM execution.RunOutputs WHERE RunId IN (SELECT r.RunId FROM execution.RunHistory r JOIN registry.WorkflowVersions v ON v.WorkflowVersionId = r.WorkflowVersionId WHERE v.WorkflowId = @W);");
        await Try("DELETE FROM execution.RunHistory WHERE WorkflowVersionId IN (SELECT WorkflowVersionId FROM registry.WorkflowVersions WHERE WorkflowId = @W);");
        await Try("DELETE FROM registry.Triggers WHERE WorkflowId = @W;");
        await Try("DELETE FROM registry.WorkflowVersions WHERE WorkflowId = @W;");
        await Try("DELETE FROM registry.WorkflowDefinitions WHERE WorkflowId = @W;");
    }

    /// <summary>Inserts an InProgress item claimed by this test's trigger and returns its id and claim time.</summary>
    private async Task<(Guid ItemId, DateTime ClaimedAt)> NewClaimedItemAsync()
    {
        var itemId = Guid.NewGuid();
        await ExecAsync(
            "INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, Priority, SpecificContent, RetryCount, ProcessedByConsumerId, CreatedAt, StartedAt) VALUES (@I, @Q, 2, 0, N'{\"n\":1}', 0, @Trg, DATEADD(MINUTE, -10, SYSUTCDATETIME()), DATEADD(MINUTE, -5, SYSUTCDATETIME()));",
            ("@I", itemId), ("@Q", _queueId), ("@Trg", _triggerId));
        _items.Add(itemId);
        return (itemId, await ScalarAsync<DateTime>("SELECT StartedAt FROM queues.QueueItems WHERE ItemId = @I;", ("@I", itemId)));
    }

    private async Task<Guid> NewRunAsync(string status, string? outputJson = null, string? errorCategory = null, string? errorDetail = null)
    {
        var runId = Guid.NewGuid();
        await ExecAsync(@"
            INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, TriggerId, Status, DtfInstanceId, StartedAt, CompletedAt)
            VALUES (@R, @T, @V, @Trg, @S, @R2, SYSUTCDATETIME(), CASE WHEN @S IN ('Completed','Failed','Cancelled') THEN SYSUTCDATETIME() END);
            IF @O IS NOT NULL OR @EC IS NOT NULL INSERT INTO execution.RunOutputs (RunId, OutputPayloadJson, ErrorCategory, ErrorDetail) VALUES (@R, @O, @EC, @ED);",
            ("@R", runId), ("@R2", runId.ToString()), ("@T", DevTenant), ("@V", _versionId), ("@Trg", _triggerId), ("@S", status), ("@O", outputJson), ("@EC", errorCategory), ("@ED", errorDetail));
        _runs.Add(runId);
        return runId;
    }

    private static IQueueRunLinkStore RealLinks() => new SqlQueueRunLinkStore(TestDatabase.ConnectionString(), TimeProvider.System);

    private static SqlQueueItemHistoryStore History() => new(TestDatabase.ConnectionString());

    private static string RunOutput(string lastNodeOutput, bool succeeded = true) =>
        JsonSerializer.Serialize(new { FinalNodeId = "end", Succeeded = succeeded, OutputSummary = "done", OutputPayloadJson = lastNodeOutput });

    private Task RecordClaimAsync(Guid itemId, int attempt, Guid runId, DateTime claimedAt) =>
        History().UpdateAsync(DevTenant, itemId, (current, created) => QueueAttemptsDocument.AddClaim(current, created, attempt, runId, _versionId, claimedAt), default);

    private static async Task<(byte Status, int Retries, string? Output, string? Attempts)> ItemAsync(Guid itemId)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT StatusId, RetryCount, OutputData, AttemptsData FROM queues.QueueItems WHERE ItemId = @I;";
        command.Parameters.AddWithValue("@I", itemId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetByte(0), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3));
    }

    private static JsonElement[] Entries(string? attemptsData)
    {
        Assert.NotNull(attemptsData);
        return JsonDocument.Parse(attemptsData!).RootElement.GetProperty("attempts").EnumerateArray().Select(e => e.Clone()).ToArray();
    }

    private static int SummaryAttempts(string? attemptsData) => JsonDocument.Parse(attemptsData!).RootElement.GetProperty("summary").GetProperty("attempts").GetInt32();

    // ---------------------------------------------------------------- cycle plumbing

    private static QueuesDbContext Context(Guid tenantId) =>
        new(new DbContextOptionsBuilder<QueuesDbContext>().UseSqlServer(TestDatabase.ConnectionString()).UseTenantAwareModelCaching().Options, new FixedTenant(tenantId));

    private sealed class FixedTenant(Guid tenantId) : ITenantContextAccessor
    {
        public TenantId Current { get; } = new(tenantId);
    }

    private sealed class Caller : ICallerContextAccessor
    {
        public Guid CurrentUserId => QueueConsumerAccount.Id;
    }

    private sealed class AllowAll : IPermissionChecker
    {
        public Task<bool> HasPermissionAsync(Guid tenantId, Guid userId, string permissionCode) => Task.FromResult(true);
    }

    /// <summary>A scope that builds the REAL EfQueueConsumer per call; the first <paramref name="failFirst"/> calls throw instead (a transient outcome-write failure or a crash).</summary>
    private sealed class Scope(int failFirst = 0) : IQueueConsumerScope
    {
        private int _calls;

        public async Task<T> RunAsync<T>(Guid tenantId, Func<QueueConsumerServices, Task<T>> work, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _calls) <= failFirst)
            {
                throw new InvalidOperationException("The outcome write failed (test).");
            }

            await using var db = Context(tenantId);
            var consumer = new EfQueueConsumer(db, new AllowAll(), new FixedTenant(tenantId), new Caller(), TimeProvider.System);
            return await work(new QueueConsumerServices(consumer, consumer));
        }
    }

    /// <summary>The real link store, but the finished list is limited to this test's items (or replaced by a scripted list) and the active list is empty.</summary>
    private sealed class FilteredLinks(IQueueRunLinkStore inner, Func<FinishedItemRun, bool> keep, IReadOnlyList<FinishedItemRun>? scripted = null) : IQueueRunLinkStore
    {
        public Task<int> ReserveAttemptAsync(Guid itemId, Guid triggerId, DateTime claimedAtUtc, Guid runId, CancellationToken ct) => inner.ReserveAttemptAsync(itemId, triggerId, claimedAtUtc, runId, ct);

        public Task DiscardUnstartedAsync(Guid runId, CancellationToken ct) => inner.DiscardUnstartedAsync(runId, ct);

        public async Task<IReadOnlyList<FinishedItemRun>> ListFinishedAsync(int max, CancellationToken ct) =>
            scripted ?? (await inner.ListFinishedAsync(100000, ct)).Where(keep).ToList();

        public Task<IReadOnlyList<ActiveItemRun>> ListActiveRunsToCheckAsync(DateTime a, DateTime b, int max, CancellationToken ct) => Task.FromResult<IReadOnlyList<ActiveItemRun>>(Array.Empty<ActiveItemRun>());

        public Task MarkCheckedAsync(Guid runId, DateTime at, CancellationToken ct) => Task.CompletedTask;

        public Task<bool> IsRunStillQueuedAsync(Guid runId, CancellationToken ct) => Task.FromResult(false);

        public Task<bool> FailUndispatchedRunAsync(Guid runId, string c, string d, CancellationToken ct) => Task.FromResult(false);
    }

    private sealed class NoRecovery : IQueueStaleClaimRecovery
    {
        public Task<IReadOnlyList<RecoveredQueueItem>> RecoverAsync(TimeSpan staleThreshold) => Task.FromResult<IReadOnlyList<RecoveredQueueItem>>(Array.Empty<RecoveredQueueItem>());
    }

    private sealed class NoTriggers : IQueueTriggerSource
    {
        public Task<IReadOnlyList<QueueTriggerInfo>> ListEnabledAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<QueueTriggerInfo>>(Array.Empty<QueueTriggerInfo>());
    }

    private sealed class NoStarts : ITriggeredRunStarter
    {
        public Task<TriggeredRunStartResult> StartAsync(TriggeredRunStart start, CancellationToken ct) => throw new InvalidOperationException("no run may be started here");
    }

    private sealed class NoTargets : IQueueTriggerTargets
    {
        public Task<QueueTarget?> FindQueueAsync(Guid tenantId, Guid queueId, CancellationToken ct = default) => Task.FromResult<QueueTarget?>(null);

        public Task<int> GetConcurrencyCeilingAsync(Guid tenantId, CancellationToken ct = default) => Task.FromResult(5);
    }

    private sealed class QuietEngine : IRunEngineRecovery
    {
        public Task<EngineRecoveryOutcome> TryFinalizeAsync(Guid runId, Guid tenantId, string storedStatus, CancellationToken ct) => Task.FromResult(EngineRecoveryOutcome.StillActive);
    }

    private sealed class Audit : IQueueConsumerAudit
    {
        public Task RecordAsync(QueueItemAuditRecord record, CancellationToken ct) => Task.CompletedTask;
    }

    private QueueConsumerCycle Cycle(IQueueRunLinkStore links, IQueueConsumerScope? scope = null) => new(
        new NoTriggers(), scope ?? new Scope(), links, new NoRecovery(), new NoTargets(), new NoStarts(), new QuietEngine(), new Audit(), TimeProvider.System,
        new QueueConsumerOptions { MaxOutcomesPerCycle = 10000, MaxEngineChecksPerCycle = 10000 }, NullLogger<QueueConsumerCycle>.Instance,
        facts: new SqlQueueRunFactsReader(TestDatabase.ConnectionString()), history: History());

    private IQueueRunLinkStore OwnLinks() => new FilteredLinks(RealLinks(), f => _items.Contains(f.ItemId));

    // ---------------------------------------------------------------- tests

    /// <summary>2 to 5 parallel UpdateAsync calls for distinct run ids on one item (released together) keep every entry: no lost update, and the summary counts every attempt.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public async Task Store_ParallelUpdates_OfDistinctRuns_LoseNoEntry(int parallel)
    {
        var (itemId, claimedAt) = await NewClaimedItemAsync();
        var runIds = Enumerable.Range(1, parallel).Select(_ => Guid.NewGuid()).ToArray();
        var gate = new Barrier(parallel);
        await Task.WhenAll(runIds.Select((runId, i) => Task.Run(() =>
        {
            gate.SignalAndWait();
            return RecordClaimAsync(itemId, i + 1, runId, claimedAt.AddSeconds(i));
        })));

        var item = await ItemAsync(itemId);
        var entries = Entries(item.Attempts);
        Assert.Equal(parallel, entries.Length);
        Assert.Equal(runIds.OrderBy(g => g).ToArray(), entries.Select(e => e.GetProperty("runId").GetGuid()).OrderBy(g => g).ToArray());
        Assert.Equal(parallel, SummaryAttempts(item.Attempts));
        Assert.Equal(parallel, entries.Select(e => e.GetProperty("n").GetInt32()).Distinct().Count());
    }

    /// <summary>Crash replay: the end entry was already recorded (a crash right after it), the outcome is written by the next cycle, and the cycle's own record of the same run changes nothing: ONE ended entry, handling time counted once, the item completed.</summary>
    [Fact]
    public async Task Replay_EndRecordedBeforeTheOutcome_LeavesOneEndedEntryAndACorrectSummary()
    {
        var (itemId, claimedAt) = await NewClaimedItemAsync();
        var runId = await NewRunAsync("Completed", RunOutput("{\"queueDeclared\":true,\"queueItemResult\":{\"entry\":\"E1\"}}"));
        await RealLinks().ReserveAttemptAsync(itemId, _triggerId, claimedAt, runId, default);
        await RecordClaimAsync(itemId, 1, runId, claimedAt);
        var earlierEnd = new QueueAttemptEnd(runId, _versionId, claimedAt, claimedAt.AddSeconds(90), "Successful", null, null, null, "end", 0, 0);
        await History().UpdateAsync(DevTenant, itemId, (current, created) => QueueAttemptsDocument.CompleteAttempt(current, created, 1, earlierEnd), default);
        var beforeCycle = Entries((await ItemAsync(itemId)).Attempts);
        Assert.Equal(90, JsonDocument.Parse((await ItemAsync(itemId)).Attempts!).RootElement.GetProperty("summary").GetProperty("handlingSeconds").GetInt64());

        var cycle = Cycle(OwnLinks());
        await cycle.RunCycleAsync(default);
        await cycle.RunCycleAsync(default);

        var item = await ItemAsync(itemId);
        Assert.Equal((byte)3, item.Status);
        var entries = Entries(item.Attempts);
        var entry = Assert.Single(entries);
        Assert.Equal(runId, entry.GetProperty("runId").GetGuid());
        Assert.Equal(beforeCycle[0].GetProperty("endedAt").GetString(), entry.GetProperty("endedAt").GetString());
        Assert.Equal("Successful", entry.GetProperty("outcome").GetString());
        var summary = JsonDocument.Parse(item.Attempts!).RootElement.GetProperty("summary");
        Assert.Equal(1, summary.GetProperty("attempts").GetInt32());
        Assert.Equal(90, summary.GetProperty("handlingSeconds").GetInt64());
    }

    /// <summary>An outcome write that fails (the first scope call throws) records NO ended entry; the next cycle writes the outcome and then the single ended entry.</summary>
    [Fact]
    public async Task Replay_FailedOutcomeWrite_RecordsNoEndedEntry_UntilTheOutcomeIsWritten()
    {
        var (itemId, claimedAt) = await NewClaimedItemAsync();
        var runId = await NewRunAsync("Completed", RunOutput("{\"queueDeclared\":true,\"queueItemResult\":{\"entry\":\"E1\"}}"));
        await RealLinks().ReserveAttemptAsync(itemId, _triggerId, claimedAt, runId, default);
        await RecordClaimAsync(itemId, 1, runId, claimedAt);
        var cycle = Cycle(OwnLinks(), new Scope(failFirst: 1));

        await cycle.RunCycleAsync(default);
        var afterFailure = await ItemAsync(itemId);
        Assert.Equal((byte)2, afterFailure.Status);
        Assert.Null(afterFailure.Output);
        Assert.False(Assert.Single(Entries(afterFailure.Attempts)).TryGetProperty("endedAt", out _));

        await cycle.RunCycleAsync(default);
        var done = await ItemAsync(itemId);
        Assert.Equal((byte)3, done.Status);
        var entry = Assert.Single(Entries(done.Attempts));
        Assert.True(entry.TryGetProperty("endedAt", out _));
        Assert.Equal("Successful", entry.GetProperty("outcome").GetString());
        Assert.Equal(1, SummaryAttempts(done.Attempts));
    }

    /// <summary>The OutputData of a later attempt replaces the output of an earlier failed attempt: attempt 1 fails with a System error (retried, its failed output stored), attempt 2 succeeds with a result, and the item then holds only the second output while its history keeps both attempts.</summary>
    [Fact]
    public async Task OutputData_OfALaterAttempt_ReplacesTheEarlierFailedAttemptsOutput()
    {
        var (itemId, firstClaim) = await NewClaimedItemAsync();
        var firstRun = await NewRunAsync("Failed", errorCategory: "ToolFailure", errorDetail: "ERP said no");
        await RealLinks().ReserveAttemptAsync(itemId, _triggerId, firstClaim, firstRun, default);
        await RecordClaimAsync(itemId, 1, firstRun, firstClaim);
        var cycle = Cycle(OwnLinks());

        await cycle.RunCycleAsync(default);
        var afterFirst = await ItemAsync(itemId);
        Assert.Equal((byte)1, afterFirst.Status);
        Assert.Equal(1, afterFirst.Retries);
        Assert.NotNull(afterFirst.Output);
        Assert.Equal("Failed", JsonDocument.Parse(afterFirst.Output!).RootElement.GetProperty("outcome").GetString());

        await ExecAsync("UPDATE queues.QueueItems SET StatusId = 2, ProcessedByConsumerId = @Trg, StartedAt = SYSUTCDATETIME() WHERE ItemId = @I;", ("@Trg", _triggerId), ("@I", itemId));
        var secondClaim = await ScalarAsync<DateTime>("SELECT StartedAt FROM queues.QueueItems WHERE ItemId = @I;", ("@I", itemId));
        var secondRun = await NewRunAsync("Completed", RunOutput("{\"queueDeclared\":true,\"queueItemResult\":{\"entry\":\"E2\"}}"));
        Assert.Equal(2, await RealLinks().ReserveAttemptAsync(itemId, _triggerId, secondClaim, secondRun, default));
        await RecordClaimAsync(itemId, 2, secondRun, secondClaim);

        await cycle.RunCycleAsync(default);
        var done = await ItemAsync(itemId);
        Assert.Equal((byte)3, done.Status);
        var output = JsonDocument.Parse(done.Output!).RootElement;
        Assert.Equal("Successful", output.GetProperty("outcome").GetString());
        Assert.Equal("E2", output.GetProperty("result").GetProperty("entry").GetString());
        Assert.DoesNotContain("ERP said no", done.Output!, StringComparison.Ordinal);
        var entries = Entries(done.Attempts);
        Assert.Equal(2, entries.Length);
        Assert.All(entries, e => Assert.True(e.TryGetProperty("endedAt", out _)));
        Assert.Equal(new[] { "Failed", "Successful" }, entries.OrderBy(e => e.GetProperty("n").GetInt32()).Select(e => e.GetProperty("outcome").GetString()!).ToArray());
        Assert.Equal(2, SummaryAttempts(done.Attempts));
    }

    /// <summary>A stale-claim outcome (the finished run belongs to a claim the item no longer holds), success or failure, leaves the item's status, RetryCount and OutputData untouched and records NO ended entry.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StaleClaimOutcome_LeavesTheItemUntouched_AndRecordsNoEndedEntry(bool succeeded)
    {
        var (itemId, currentClaim) = await NewClaimedItemAsync();
        var staleClaim = currentClaim.AddMinutes(-3);
        var runId = await NewRunAsync(succeeded ? "Completed" : "Failed");
        await RecordClaimAsync(itemId, 1, runId, staleClaim);
        var before = await ItemAsync(itemId);
        var scripted = new[]
        {
            new FinishedItemRun(itemId, _queueId, DevTenant, null, _triggerId, _workflowId, 1, runId, succeeded ? "Completed" : "Failed",
                succeeded ? RunOutput("{\"queueDeclared\":true,\"queueItemResult\":{\"entry\":\"STALE\"}}") : null, succeeded ? null : "ToolFailure", succeeded ? null : "stale failure", staleClaim),
        };

        await Cycle(new FilteredLinks(RealLinks(), _ => true, scripted)).RunCycleAsync(default);

        var after = await ItemAsync(itemId);
        Assert.Equal((byte)2, after.Status);
        Assert.Equal(before.Retries, after.Retries);
        Assert.Null(after.Output);
        Assert.Equal(before.Attempts, after.Attempts);
        Assert.False(Assert.Single(Entries(after.Attempts)).TryGetProperty("endedAt", out _));
    }

    /// <summary>The history store writes only an item of its own tenant: another tenant's id changes nothing, does not call the update and answers false; the owning tenant writes.</summary>
    [Fact]
    public async Task HistoryStore_IsTenantIsolated()
    {
        var (itemId, claimedAt) = await NewClaimedItemAsync();
        var calls = 0;

        var foreign = await History().UpdateAsync(AcmeTenant, itemId, (current, created) =>
        {
            Interlocked.Increment(ref calls);
            return QueueAttemptsDocument.AddClaim(current, created, 1, Guid.NewGuid(), _versionId, claimedAt);
        }, default);

        Assert.False(foreign);
        Assert.Equal(0, calls);
        Assert.Null((await ItemAsync(itemId)).Attempts);
        Assert.True(await History().UpdateAsync(DevTenant, itemId, (current, created) => QueueAttemptsDocument.AddClaim(current, created, 1, Guid.NewGuid(), _versionId, claimedAt), default));
        Assert.Single(Entries((await ItemAsync(itemId)).Attempts));
    }

    /// <summary>The run facts reader answers only for a run of the asked tenant: another tenant's run id is null, the owning tenant gets the version and the approval counts.</summary>
    [Fact]
    public async Task RunFactsReader_IsTenantIsolated()
    {
        var runId = await NewRunAsync("Completed");
        var reader = new SqlQueueRunFactsReader(TestDatabase.ConnectionString());

        Assert.Null(await reader.ReadAsync(AcmeTenant, runId, default));
        Assert.Null(await reader.ReadAsync(DevTenant, Guid.NewGuid(), default));
        var facts = await reader.ReadAsync(DevTenant, runId, default);
        Assert.NotNull(facts);
        Assert.Equal(_versionId, facts!.WorkflowVersionId);
        Assert.Equal(0, facts.ApprovalCount);
    }
}
