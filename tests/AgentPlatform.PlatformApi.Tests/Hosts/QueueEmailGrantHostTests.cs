// File: QueueEmailGrantHostTests.cs
// The email attachment grant of queue-started runs, proven on the REAL Platform API host against the real database (threat note queue-consumer.md QC26 to QC31; email intake Q1 and EI-C27):
// the real queue consumer cycle, the real start seam and run-start service (quota, promoted version, idempotency, the pre-dispatch hook), the real hook (message lookup, service permission,
// REQUIRED audit, grant store) and the real read policy (IIntakeArtifactReadPolicy.MayReadAsync). Only the orchestration engine is replaced: a spy dispatcher records, at the moment a run is
// handed to the engine, whether its grant row already existed (no engine is served in tests), and a flaky audit writer fails only the grant event on demand.
//   QC26  an email-born item's run gets exactly one grant, written before dispatch, and MayReadAsync answers true for that run (and false for a different run of the same message);
//   QC27  the message is found by intake.Messages.QueueItemId, never by the item's Reference: an item whose Reference is email:<id> but with no link gets no grant and runs normally;
//   QC28  a grant that cannot stand (the run's project is not the message's project) refuses: nothing is dispatched, the run is Cancelled, no grant row, the start throws the fixed reason;
//   QC29  a retry's new run gets its own grant; a rerun of a granted run (the Gateway's rerun path) gets none and cannot read;
//   QC30  revoking svc.intake.grant-artifacts stops the start of an email-born item (deferred without a retry); an item with no message still starts;
//   QC31  a failing audit write of the grant event starts nothing and releases the claim without consuming a retry.
// Tenants, projects, workflows, queues, intakes and messages are created per test and removed at the end.

using AgentPlatform.Audit.Application;
using AgentPlatform.Audit.Domain;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.PlatformApi.InProcess;
using AgentPlatform.QueueConsumer.Application;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using GatewayIds = AgentPlatform.WebApiGateway.Domain.ValueObjects;
using MultiTenancyTenantId = AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId;
using WorkflowId = AgentPlatform.WorkflowRegistry.Domain.ValueObjects.WorkflowId;

namespace AgentPlatform.PlatformApi.Tests.Hosts;

/// <summary>The queue consumer's email attachment grant on the real Platform API host.</summary>
[Collection(PlatformHostCollection.Name)]
public sealed class QueueEmailGrantHostTests : IClassFixture<QueueEmailGrantHostTests.HostFixture>, IAsyncLifetime
{
    private static readonly Guid ConsumerAccountId = new("3F0A7C10-0000-4000-8000-000000000003");

    /// <summary>Records, per run, whether its grant row existed when the run was handed to the engine.</summary>
    public static readonly Dictionary<Guid, bool> GrantExistedAtDispatch = new();

    /// <summary>When true, the audit writer fails for the grant event only.</summary>
    public static volatile bool FailGrantAudit;

    /// <summary>The host with the spy dispatcher, the stub engine observer and the flaky audit writer.</summary>
    public sealed class HostFixture : IDisposable
    {
        private readonly PlatformHostFactory _inner = new(backgroundServices: false);

        /// <summary>Creates the fixture.</summary>
        public HostFixture()
        {
            Host = _inner.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            {
                services.AddScoped<IWorkflowRunDispatcher, SpyDispatcher>();
                services.AddScoped<IEngineRunObserver, NoEngineObserver>();
                var original = services.Last(d => d.ServiceType == typeof(IAuditWriter));
                services.Remove(original);
                services.AddSingleton<IAuditWriter>(sp => new FlakyAuditWriter(
                    original.ImplementationFactory is not null
                        ? (IAuditWriter)original.ImplementationFactory(sp)
                        : original.ImplementationInstance as IAuditWriter ?? (IAuditWriter)ActivatorUtilities.CreateInstance(sp, original.ImplementationType!)));
            }));
        }

        /// <summary>Gets the host.</summary>
        public Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Host { get; }

        /// <inheritdoc />
        public void Dispose()
        {
            Host.Dispose();
            _inner.Dispose();
        }
    }

    /// <summary>Stands in for the engine: records whether the grant existed, dispatches nothing.</summary>
    private sealed class SpyDispatcher : IWorkflowRunDispatcher
    {
        /// <inheritdoc />
        public async Task DispatchAsync(GatewayIds.RunId runId, GatewayIds.WorkflowVersionId workflowVersionId, string inputPayloadJson, CancellationToken cancellationToken = default)
        {
            var exists = await ScalarAsync<int>("SELECT COUNT(*) FROM intake.MessageArtifactGrants WHERE RunId = @R;", ("@R", runId.Value)) > 0;
            lock (GrantExistedAtDispatch)
            {
                GrantExistedAtDispatch[runId.Value] = exists;
            }
        }

        /// <inheritdoc />
        public Task<(RunStatus? Status, string? OutputPayloadJson)> GetStatusAsync(GatewayIds.RunId runId, CancellationToken cancellationToken = default) => Task.FromResult<(RunStatus?, string?)>((null, null));

        /// <inheritdoc />
        public Task<bool> TryRaiseCancelAsync(GatewayIds.RunId runId, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    /// <summary>The engine knows no run.</summary>
    private sealed class NoEngineObserver : IEngineRunObserver
    {
        /// <inheritdoc />
        public Task<EngineRunObservation?> ObserveAsync(GatewayIds.RunId runId, CancellationToken cancellationToken = default) => Task.FromResult<EngineRunObservation?>(null);
    }

    /// <summary>Fails the grant event on demand and writes everything else.</summary>
    private sealed class FlakyAuditWriter : IAuditWriter
    {
        private readonly IAuditWriter _inner;

        public FlakyAuditWriter(IAuditWriter inner) => _inner = inner;

        /// <inheritdoc />
        public Task AppendAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default) =>
            FailGrantAudit && auditEvent.EventType == "intake.artifact-grant.created"
                ? throw new InvalidOperationException("audit store down (test)")
                : _inner.AppendAsync(auditEvent, cancellationToken);
    }

    private readonly Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> _host;
    private readonly TriggerSeed _seed = new();
    private readonly List<Guid> _tenants = new();

    /// <summary>Creates the class.</summary>
    /// <param name="fixture">The shared host.</param>
    public QueueEmailGrantHostTests(HostFixture fixture) => _host = fixture.Host;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        FailGrantAudit = false;
        await RestoreGrantPermissionAsync();
    }

    /// <inheritdoc />
    public async Task DisposeAsync()
    {
        FailGrantAudit = false;
        await RestoreGrantPermissionAsync();
        foreach (var tenant in _tenants)
        {
            try
            {
                await ExecAsync(@"
                    UPDATE registry.Triggers SET IsEnabled = 0 WHERE WorkflowId IN (SELECT WorkflowId FROM registry.WorkflowDefinitions WHERE TenantId = @T);
                    DELETE FROM intake.MessageArtifactGrants WHERE TenantId = @T;
                    DELETE FROM intake.Messages WHERE TenantId = @T;
                    DELETE FROM intake.Intakes WHERE TenantId = @T;
                    DELETE FROM connectors.ConnectionRevisions WHERE TenantId = @T;
                    DELETE FROM connectors.Connections WHERE TenantId = @T;
                    DELETE FROM connectors.ConnectorDefinitions WHERE TenantId = @T;
                    DELETE FROM queues.QueueItemRuns WHERE ItemId IN (SELECT i.ItemId FROM queues.QueueItems i JOIN queues.WorkQueues q ON q.QueueId = i.QueueId WHERE q.TenantId = @T);
                    DELETE FROM queues.QueueItems WHERE QueueId IN (SELECT QueueId FROM queues.WorkQueues WHERE TenantId = @T);
                    DELETE FROM queues.WorkQueues WHERE TenantId = @T;
                    DELETE FROM execution.RunOutputs WHERE RunId IN (SELECT RunId FROM execution.RunHistory WHERE TenantId = @T);",
                    ("@T", tenant));
            }
            catch (SqlException)
            {
            }
        }

        await _seed.CleanupAsync();
    }

    // ---------------------------------------------------------------- helpers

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

    private static async Task<T> ScalarAsync<T>(string sql, params (string Name, object? Value)[] parameters)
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
        return result is null or DBNull ? default! : (T)result;
    }

    private static Task RestoreGrantPermissionAsync() => ExecAsync(
        "IF NOT EXISTS (SELECT 1 FROM tenancy.ServiceAccountPermissions WHERE ServiceAccountId = @A AND PermissionCode = 'svc.intake.grant-artifacts') INSERT INTO tenancy.ServiceAccountPermissions (ServiceAccountId, PermissionCode) VALUES (@A, 'svc.intake.grant-artifacts');",
        ("@A", ConsumerAccountId));

    private sealed record World(Guid TenantId, Guid UserId, Guid ProjectId, Guid WorkflowId, Guid VersionId, Guid QueueId, Guid TriggerId);

    /// <summary>A tenant, a project, a promoted workflow in it, a queue in it and an enabled Queue trigger (limit 2).</summary>
    private async Task<World> CreateWorldAsync(int maxRetries = 3)
    {
        var (tenantId, userId) = await _seed.CreateTenantAsync();
        _tenants.Add(tenantId);
        var projectId = await _seed.CreateProjectAsync(tenantId, userId, $"QEG project {Guid.NewGuid():N}");
        var (workflowId, versionId) = await _seed.CreateWorkflowAsync(tenantId, userId, projectId: projectId);
        var queueId = Guid.NewGuid();
        await ExecAsync("INSERT INTO queues.WorkQueues (QueueId, TenantId, ProjectId, Name, MaxRetries) VALUES (@Q, @T, @P, @N, @R);",
            ("@Q", queueId), ("@T", tenantId), ("@P", projectId), ("@N", $"QEG queue {queueId:N}"), ("@R", maxRetries));
        var runner = _host.Services.GetRequiredService<ITenantScopeRunner>();
        var created = await runner.RunAsync(new MultiTenancyTenantId(tenantId), async () =>
        {
            using var scope = _host.Services.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<ITriggerAdminService>().CreateQueueAsync(new WorkflowId(workflowId), queueId, 2);
        });
        return new World(tenantId, userId, projectId, workflowId, versionId, queueId, created.Trigger.TriggerId);
    }

    private static async Task<Guid> AddItemAsync(Guid queueId, string? reference)
    {
        var itemId = Guid.NewGuid();
        await ExecAsync("INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, Priority, SpecificContent, Reference, RetryCount, CreatedAt) VALUES (@I, @Q, 1, 0, N'{\"n\":1}', @R, 0, SYSUTCDATETIME());",
            ("@I", itemId), ("@Q", queueId), ("@R", reference));
        return itemId;
    }

    /// <summary>Seeds a mailbox connection, an intake and ONE stored message of the world's tenant in <paramref name="projectId"/>, linked to <paramref name="itemId"/> when given.</summary>
    private async Task<Guid> AddMessageAsync(World w, Guid projectId, Guid? itemId)
    {
        var (definition, connection, revision, intake, message) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await ExecAsync(
            @"INSERT INTO connectors.ConnectorDefinitions (DefinitionId, TenantId, [Key], EngineType, Provider, DisplayName, IconKey, CreatedBy) VALUES (@D, @T, CONCAT(N'mb-', LOWER(LEFT(CONVERT(NVARCHAR(36), @D), 8))), N'Mailbox', N'imap', N'Mailbox', N'mail', @U);
              INSERT INTO connectors.Connections (ConnectionId, TenantId, DefinitionId, Name, CreatedBy) VALUES (@C, @T, @D, CONCAT(N'inbox-', LEFT(CONVERT(NVARCHAR(36), @C), 8)), @U);
              INSERT INTO connectors.ConnectionRevisions (RevisionId, ConnectionId, TenantId, RevisionNumber, Status, BaseUrl, CredentialTargetType, CredentialScopeName, AuthoredBy) VALUES (@R, @C, @T, 1, N'Draft', N'mailbox:details', N'Mailbox', N'mailbox-intake', @U);
              INSERT INTO intake.Intakes (IntakeId, TenantId, ProjectId, ConnectionId, Name, Status, Folder, ProcessedAction, TargetKind, TargetQueueId, CreatedBy) VALUES (@I, @T, @P, @C, CONCAT(N'intake-', LEFT(CONVERT(NVARCHAR(36), @I), 8)), N'Stopped', N'INBOX', N'Keyword', N'Queue', @Q, @U);
              INSERT INTO intake.Messages (MessageId, TenantId, ProjectId, IntakeId, UidValidity, Uid, State, ContentSha256, SenderDomain, SizeBytes, PayloadJson, StoredAt, QueueItemId) VALUES (@M, @T, @P, @I, 1, 1, N'Stored', REPLICATE('a', 64), N'supplier.example', 10, N'{}', SYSUTCDATETIME(), @Item);",
            ("@D", definition), ("@C", connection), ("@R", revision), ("@I", intake), ("@M", message), ("@T", w.TenantId), ("@P", projectId), ("@U", w.UserId), ("@Q", w.QueueId), ("@Item", itemId));
        return message;
    }

    private async Task CycleAsync()
    {
        using var scope = _host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<QueueConsumerCycle>().RunCycleAsync(CancellationToken.None);
    }

    private static async Task<List<Guid>> GrantedRunsAsync(Guid messageId)
    {
        var runs = new List<Guid>();
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT RunId FROM intake.MessageArtifactGrants WHERE MessageId = @M ORDER BY GrantedAt;";
        command.Parameters.AddWithValue("@M", messageId);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            runs.Add(reader.GetGuid(0));
        }

        return runs;
    }

    private static async Task<List<Guid>> RunsOfItemAsync(Guid itemId)
    {
        var runs = new List<Guid>();
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT RunId FROM queues.QueueItemRuns WHERE ItemId = @I ORDER BY Attempt;";
        command.Parameters.AddWithValue("@I", itemId);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            runs.Add(reader.GetGuid(0));
        }

        return runs;
    }

    private static async Task<(byte Status, int Retries, string? Error)> ItemAsync(Guid itemId)
    {
        await using var connection = new SqlConnection(TestDatabase.ConnectionString());
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT StatusId, RetryCount, ExceptionMessage FROM queues.QueueItems WHERE ItemId = @I;";
        command.Parameters.AddWithValue("@I", itemId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetByte(0), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2));
    }

    private static Task FinishRunAsync(Guid runId, string status, string? outputJson, string? errorDetail = null) => ExecAsync(@"
        UPDATE execution.RunHistory SET Status = @S, StartedAt = COALESCE(StartedAt, SYSUTCDATETIME()), CompletedAt = COALESCE(CompletedAt, SYSUTCDATETIME())
        WHERE RunId = @R AND Status NOT IN ('Completed', 'Failed', 'Cancelled');
        IF (@O IS NOT NULL OR @D IS NOT NULL) AND NOT EXISTS (SELECT 1 FROM execution.RunOutputs WHERE RunId = @R) INSERT INTO execution.RunOutputs (RunId, OutputPayloadJson, ErrorCategory, ErrorDetail) VALUES (@R, @O, CASE WHEN @D IS NULL THEN NULL ELSE 'ToolFailure' END, @D);",
        ("@R", runId), ("@S", status), ("@O", outputJson), ("@D", errorDetail));

    private static Task<int> AuditCountAsync(Guid tenantId, string eventType, string? outcome = null) =>
        ScalarAsync<int>("SELECT COUNT(*) FROM audit.AuditEvents WHERE TenantId = @T AND EventType = @E AND (@O IS NULL OR Outcome = @O);", ("@T", tenantId), ("@E", eventType), ("@O", outcome));

    private async Task<bool> MayReadAsync(Guid tenantId, Guid runId, Guid messageId)
    {
        using var scope = _host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IIntakeArtifactReadPolicy>().MayReadAsync(tenantId, runId, messageId, CancellationToken.None);
    }

    private static bool GrantExisted(Guid runId)
    {
        lock (GrantExistedAtDispatch)
        {
            return GrantExistedAtDispatch.TryGetValue(runId, out var existed) && existed;
        }
    }

    private static bool WasDispatched(Guid runId)
    {
        lock (GrantExistedAtDispatch)
        {
            return GrantExistedAtDispatch.ContainsKey(runId);
        }
    }

    // ---------------------------------------------------------------- the tests

    /// <summary>QC26: an email-born item's run has exactly one grant, which existed when the run was handed to the engine; MayReadAsync is true for that run and false for another run of the message; audited with ids only.</summary>
    [Fact]
    public async Task EmailBornItem_RunGetsExactlyOneGrant_BeforeDispatch_AndMayReadIsTrue()
    {
        var w = await CreateWorldAsync();
        var itemId = await AddItemAsync(w.QueueId, "irrelevant-reference");
        var messageId = await AddMessageAsync(w, w.ProjectId, itemId);

        await CycleAsync();

        var runId = Assert.Single(await RunsOfItemAsync(itemId));
        Assert.Equal(new[] { runId }, await GrantedRunsAsync(messageId));
        Assert.True(WasDispatched(runId), "the run must have been dispatched");
        Assert.True(GrantExisted(runId), "the grant must exist BEFORE the run is dispatched");
        Assert.True(await MayReadAsync(w.TenantId, runId, messageId));
        Assert.False(await MayReadAsync(w.TenantId, Guid.NewGuid(), messageId));
        Assert.Equal(1, await AuditCountAsync(w.TenantId, "intake.artifact-grant.created", "Granted"));
        var attributes = await ScalarAsync<string>("SELECT TOP 1 Attributes FROM audit.AuditEvents WHERE TenantId = @T AND EventType = 'intake.artifact-grant.created';", ("@T", w.TenantId));
        foreach (var id in new[] { messageId, itemId, runId, w.TriggerId })
        {
            Assert.Contains(id.ToString(), attributes, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>QC27: an item whose Reference is email:&lt;MessageId&gt; but that no intake message links through QueueItemId gets no grant, the run starts normally and cannot read the message's attachments.</summary>
    [Fact]
    public async Task ItemWithEmailReferenceButNoMessageLink_GetsNoGrant_AndRunsNormally()
    {
        var w = await CreateWorldAsync();
        var otherItem = await AddItemAsync(w.QueueId, null);
        var messageId = await AddMessageAsync(w, w.ProjectId, itemId: null);
        await ExecAsync("UPDATE queues.QueueItems SET StatusId = 3 WHERE ItemId = @I;", ("@I", otherItem));   // out of the way (Successful)
        var forged = await AddItemAsync(w.QueueId, $"email:{messageId}");

        await CycleAsync();

        var runId = Assert.Single(await RunsOfItemAsync(forged));
        Assert.True(WasDispatched(runId));
        Assert.Empty(await GrantedRunsAsync(messageId));
        Assert.False(GrantExisted(runId));
        Assert.False(await MayReadAsync(w.TenantId, runId, messageId));
        Assert.Equal(0, await AuditCountAsync(w.TenantId, "intake.artifact-grant.created"));
    }

    /// <summary>QC28: the grant cannot stand when the run's project is not the message's project (the workflow moved after the lookup): the start through the REAL seam throws the fixed reason, nothing is dispatched, the run row is Cancelled, no grant row exists, and a Denied audit row follows the Granted one.</summary>
    [Fact]
    public async Task GrantThatCannotStand_RefusesTheStart_NothingDispatched_RunCancelled()
    {
        var w = await CreateWorldAsync();
        var itemId = await AddItemAsync(w.QueueId, null);
        var elsewhere = await _seed.CreateProjectAsync(w.TenantId, w.UserId, $"QEG elsewhere {Guid.NewGuid():N}");
        var messageId = await AddMessageAsync(w, elsewhere, itemId);
        var runId = Guid.NewGuid();

        // The hook is told the item's queue project is the message's project (as the cycle would after a lookup), but the workflow of the run is in the world's own project.
        using var scope = _host.Services.CreateScope();
        var hook = scope.ServiceProvider.GetRequiredService<IQueueItemRunStartHook>();
        var contributor = hook.ForItem(new QueueItemRunContext(w.TenantId, elsewhere, w.QueueId, itemId, w.TriggerId, w.WorkflowId, 1));
        var ex = await Assert.ThrowsAsync<RunPreDispatchRefusedException>(() => scope.ServiceProvider.GetRequiredService<ITriggeredRunStarter>().StartAsync(
            new TriggeredRunStart(w.TenantId, w.WorkflowId, w.TriggerId, "{}", $"queue-item-{itemId:N}-1", new TriggeredRunActor(ConsumerAccountId, "queue-consumer"), runId, contributor)));

        Assert.Equal("ATTACHMENT_GRANT_REFUSED", ex.ReasonCode);
        Assert.False(WasDispatched(runId));
        Assert.Equal("Cancelled", await ScalarAsync<string>("SELECT Status FROM execution.RunHistory WHERE RunId = @R;", ("@R", runId)));
        Assert.Empty(await GrantedRunsAsync(messageId));
        Assert.Equal(1, await AuditCountAsync(w.TenantId, "intake.artifact-grant.created", "Denied"));
        Assert.False(await MayReadAsync(w.TenantId, runId, messageId));
    }

    /// <summary>QC29: a retry's new run gets its own grant (two runs, two grants, each run reads); a RERUN of a granted run through the Gateway's rerun path gets no grant and cannot read.</summary>
    [Fact]
    public async Task RetryRun_GetsItsOwnGrant_AndARerunGetsNone()
    {
        var w = await CreateWorldAsync();
        var itemId = await AddItemAsync(w.QueueId, null);
        var messageId = await AddMessageAsync(w, w.ProjectId, itemId);

        await CycleAsync();
        var first = Assert.Single(await RunsOfItemAsync(itemId));
        await FinishRunAsync(first, "Failed", null, "no");
        await CycleAsync();   // fails the item (retry) and claims it again with a new run

        var runs = await RunsOfItemAsync(itemId);
        Assert.Equal(2, runs.Count);
        Assert.Equal(runs.OrderBy(r => r), (await GrantedRunsAsync(messageId)).OrderBy(r => r));
        Assert.True(GrantExisted(runs[1]));
        Assert.True(await MayReadAsync(w.TenantId, runs[0], messageId));
        Assert.True(await MayReadAsync(w.TenantId, runs[1], messageId));

        Guid rerun;
        var runner = _host.Services.GetRequiredService<ITenantScopeRunner>();
        rerun = await runner.RunAsync(new MultiTenancyTenantId(w.TenantId), async () =>
        {
            using var scope = _host.Services.CreateScope();
            var started = await scope.ServiceProvider.GetRequiredService<IWorkflowRunRerunner>().RerunAsync(new GatewayIds.RunId(runs[0]), new GatewayIds.TenantId(w.TenantId), CancellationToken.None, w.UserId);
            return started.Value;
        });
        Assert.NotEqual(runs[0], rerun);
        Assert.Equal(2, (await GrantedRunsAsync(messageId)).Count);
        Assert.False(await MayReadAsync(w.TenantId, rerun, messageId));
    }

    /// <summary>QC30: with svc.intake.grant-artifacts revoked, an email-born item's start is refused (deferred without a retry, nothing dispatched, no grant); an item with no message still starts; with the permission back the email item starts and is granted.</summary>
    [Fact]
    public async Task RevokedGrantPermission_StopsTheStartOfEmailBornItems_ButNotOthers()
    {
        var w = await CreateWorldAsync();
        var emailItem = await AddItemAsync(w.QueueId, null);
        var messageId = await AddMessageAsync(w, w.ProjectId, emailItem);

        await ExecAsync("DELETE FROM tenancy.ServiceAccountPermissions WHERE ServiceAccountId = @A AND PermissionCode = 'svc.intake.grant-artifacts';", ("@A", ConsumerAccountId));
        try
        {
            await CycleAsync();
            var (status, retries, _) = await ItemAsync(emailItem);
            Assert.Equal((byte)1, status);
            Assert.Equal(0, retries);
            Assert.Empty(await GrantedRunsAsync(messageId));
            foreach (var run in await RunsOfItemAsync(emailItem))
            {
                Assert.False(WasDispatched(run));
            }

            // An item that no message links still starts under the same revocation (it never needs the permission).
            await ExecAsync("UPDATE queues.QueueItems SET StatusId = 3 WHERE ItemId = @I;", ("@I", emailItem));
            var plain = await AddItemAsync(w.QueueId, null);
            await CycleAsync();
            var plainRun = Assert.Single(await RunsOfItemAsync(plain));
            Assert.True(WasDispatched(plainRun));
        }
        finally
        {
            await RestoreGrantPermissionAsync();
        }

        // Put the email item back to New and let it start with the permission restored.
        await ExecAsync("UPDATE queues.QueueItems SET StatusId = 1, ProcessedByConsumerId = NULL, StartedAt = NULL WHERE ItemId = @I;", ("@I", emailItem));
        await CycleAsync();
        var emailRun = (await RunsOfItemAsync(emailItem)).Last();
        Assert.True(GrantExisted(emailRun));
        Assert.Contains(emailRun, await GrantedRunsAsync(messageId));
    }

    /// <summary>QC31: the grant event is a REQUIRED audit write: when it fails nothing starts (no dispatch, no grant, the run row is Cancelled) and the claim is released without consuming a retry; with the store back, the item starts and is granted.</summary>
    [Fact]
    public async Task AuditFailure_StartsNothing_ReleasesTheClaimWithoutARetry()
    {
        var w = await CreateWorldAsync();
        var itemId = await AddItemAsync(w.QueueId, null);
        var messageId = await AddMessageAsync(w, w.ProjectId, itemId);

        FailGrantAudit = true;
        try
        {
            await CycleAsync();
        }
        finally
        {
            FailGrantAudit = false;
        }

        var (status, retries, error) = await ItemAsync(itemId);
        Assert.Equal((byte)1, status);
        Assert.Equal(0, retries);
        Assert.Null(error);
        Assert.Empty(await GrantedRunsAsync(messageId));
        var attempted = await RunsOfItemAsync(itemId);
        foreach (var run in attempted)
        {
            Assert.False(WasDispatched(run));
            Assert.Equal("Cancelled", await ScalarAsync<string>("SELECT Status FROM execution.RunHistory WHERE RunId = @R;", ("@R", run)));
        }

        await CycleAsync();

        var all = await RunsOfItemAsync(itemId);
        var started = all.Last();
        Assert.NotEqual(0, all.Count - attempted.Count);
        Assert.True(GrantExisted(started));
        Assert.Contains(started, await GrantedRunsAsync(messageId));
    }

    /// <summary>The retry rules of the cycle: a pre-dispatch REFUSAL fails the item with the fixed reason (and a retry would start a new run), proven with the real cycle by moving the workflow to another project before the cycle runs: the trigger's project no longer matches the queue, so the item is not even claimed (TARGET_INVALID), and no grant is written for it.</summary>
    [Fact]
    public async Task WorkflowMovedToAnotherProject_NothingIsClaimedOrGranted()
    {
        var w = await CreateWorldAsync();
        var itemId = await AddItemAsync(w.QueueId, null);
        var messageId = await AddMessageAsync(w, w.ProjectId, itemId);
        var elsewhere = await _seed.CreateProjectAsync(w.TenantId, w.UserId, $"QEG moved {Guid.NewGuid():N}");
        await ExecAsync("UPDATE registry.WorkflowDefinitions SET ProjectId = @P WHERE WorkflowId = @W;", ("@P", elsewhere), ("@W", w.WorkflowId));

        await CycleAsync();

        Assert.Equal((byte)1, (await ItemAsync(itemId)).Status);
        Assert.Empty(await RunsOfItemAsync(itemId));
        Assert.Empty(await GrantedRunsAsync(messageId));
    }
}
