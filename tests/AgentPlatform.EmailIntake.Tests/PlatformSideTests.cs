// File: PlatformSideTests.cs
// [DB] tests of the Platform API side of email intake: the dispatcher (EI-C36 exactly once, EI-C38 target re-verified, EI-C39 permission re-checked per message), the
// intake route service over the real SQL store with a stand-in caller (EI-C04, EI-C37, EI-C38, EI-C39), the dispatcher account seed (EI-C39), the artifact read
// rule and grants (EI-C27, Q1) and sender-address housekeeping (EI-C48). Route-level persona tests run in WebApiGateway.Tests.

using System.Collections.Concurrent;
using System.Data;
using AgentPlatform.EmailIntake.Application;
using AgentPlatform.EmailIntake.Domain;
using AgentPlatform.EmailIntake.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace AgentPlatform.EmailIntake.Tests;

/// <summary>Seeds Stored messages and builds the dispatcher.</summary>
internal static class Dispatch
{
    /// <summary>Inserts a Stored message for the harness intake.</summary>
    public static async Task<Guid> StoredAsync(IntakeHarness h, string? sender = "ap@supplier.example", int ageDays = 0, int storedMinutesAgo = 0)
    {
        var id = Guid.NewGuid();
        await IntakeHarness.ExecAsync(@"
INSERT INTO intake.Messages (MessageId, TenantId, ProjectId, IntakeId, UidValidity, Uid, State, ContentSha256, SenderAddress, SenderDomain, SizeBytes, PayloadJson, StoredAt, CreatedAt)
VALUES (@M, @T, @P, @I, 1, ABS(CHECKSUM(NEWID())), N'Stored', REPLICATE('a', 64), @S, N'supplier.example', 10, N'{""source"":""email"",""untrusted"":true}', DATEADD(MINUTE, -@Stored, SYSUTCDATETIME()), DATEADD(DAY, -@Age, SYSUTCDATETIME()));",
            c =>
            {
                c.Parameters.Add("@M", SqlDbType.UniqueIdentifier).Value = id;
                c.Parameters.Add("@T", SqlDbType.UniqueIdentifier).Value = h.TenantId;
                c.Parameters.Add("@P", SqlDbType.UniqueIdentifier).Value = h.ProjectId;
                c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = h.IntakeId;
                c.Parameters.Add("@S", SqlDbType.NVarChar, 320).Value = (object?)sender ?? DBNull.Value;
                c.Parameters.Add("@Age", SqlDbType.Int).Value = ageDays;
                c.Parameters.Add("@Stored", SqlDbType.Int).Value = storedMinutesAgo;
            });
        return id;
    }

    /// <summary>Points the harness intake at a new workflow of its project.</summary>
    public static async Task<Guid> UseWorkflowAsync(IntakeHarness h)
    {
        var workflow = Guid.NewGuid();
        await IntakeHarness.ExecAsync(@"
INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy, ProjectId) VALUES (@W, @T, CONCAT(N'wf-', @W), @U, @P);
UPDATE intake.Intakes SET TargetKind = N'Workflow', TargetQueueId = NULL, TargetWorkflowId = @W WHERE IntakeId = @I;", c =>
        {
            c.Parameters.Add("@W", SqlDbType.UniqueIdentifier).Value = workflow;
            c.Parameters.Add("@T", SqlDbType.UniqueIdentifier).Value = h.TenantId;
            c.Parameters.Add("@U", SqlDbType.UniqueIdentifier).Value = h.AuthorId;
            c.Parameters.Add("@P", SqlDbType.UniqueIdentifier).Value = h.ProjectId;
            c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = h.IntakeId;
        });
        return workflow;
    }

    /// <summary>Clears a message's backoff (as if its NextDispatchAt had passed).</summary>
    public static Task ResetBackoffAsync(Guid messageId) =>
        IntakeHarness.ExecAsync("UPDATE intake.Messages SET NextDispatchAt = NULL WHERE MessageId = @M;", c => c.Parameters.Add("@M", SqlDbType.UniqueIdentifier).Value = messageId);

    /// <summary>Reads a message's dispatch attempts and whether a backoff is pending ("attempts:deferred").</summary>
    public static Task<string> BackoffAsync(Guid messageId) => IntakeHarness.ScalarAsync<string>(
        "SELECT CONCAT(DispatchAttempts, N':', CASE WHEN NextDispatchAt > SYSUTCDATETIME() THEN N'deferred' ELSE N'due' END) FROM intake.Messages WHERE MessageId = @M;",
        c => c.Parameters.Add("@M", SqlDbType.UniqueIdentifier).Value = messageId);

    /// <summary>Reads a message's state and reason.</summary>
    public static Task<string> StateAsync(Guid messageId) =>
        IntakeHarness.ScalarAsync<string>("SELECT CONCAT(State, N':', ReasonCode) FROM intake.Messages WHERE MessageId = @M;", c => c.Parameters.Add("@M", SqlDbType.UniqueIdentifier).Value = messageId);

    /// <summary>Counts queue items with a reference.</summary>
    public static Task<int> ItemsAsync(Guid messageId) =>
        IntakeHarness.ScalarAsync<int>("SELECT COUNT(*) FROM queues.QueueItems WHERE Reference = @R;", c => c.Parameters.Add("@R", SqlDbType.NVarChar, 400).Value = IntakeDispatcherService.Reference(messageId));

    /// <summary>The dispatcher over the real store.</summary>
    public static IntakeDispatcherService Service(FakePermissions? permissions = null, FakeRunStarter? runs = null, IIntakeDispatchStore? store = null, RecordingAudit? audit = null, Microsoft.Extensions.Logging.ILogger<IntakeDispatcherService>? logger = null) => new(
        store ?? new SqlIntakeDispatchStore(() => IntakeHarness.ConnectionString), runs ?? new FakeRunStarter(), permissions ?? new FakePermissions(), audit ?? new RecordingAudit(), logger ?? NullLogger<IntakeDispatcherService>.Instance);

    /// <summary>Runs one pass with a held lease.</summary>
    public static Task<int> PassAsync(this IntakeDispatcherService service) => service.DispatchOnceAsync(500, _ => Task.FromResult(true), CancellationToken.None);
}

/// <summary>A permission stand-in.</summary>
internal sealed class FakePermissions : IIntakeServicePermission
{
    public bool Allow { get; set; } = true;

    public Task<bool> HasAsync(Guid tenantId, string permissionCode, CancellationToken cancellationToken) => Task.FromResult(Allow);
}

/// <summary>A run starter that behaves like the run row's unique index: one run per message. Tenants can be put "at quota" and messages made to fail.</summary>
internal sealed class FakeRunStarter : IIntakeRunStarter
{
    public ConcurrentDictionary<Guid, Guid> Runs { get; } = new();

    public HashSet<Guid> TenantsAtQuota { get; } = new();

    public HashSet<Guid> FailingMessages { get; } = new();

    public ConcurrentQueue<Guid> Calls { get; } = new();

    public int Starts;

    public Task<Guid> StartAsync(Guid tenantId, Guid workflowId, Guid messageId, string payloadJson, Guid runId, CancellationToken cancellationToken)
    {
        Calls.Enqueue(messageId);
        if (TenantsAtQuota.Contains(tenantId))
        {
            throw new IntakeDispatchWaitException(IntakeDispatcherService.RunQuotaWait);
        }

        if (FailingMessages.Contains(messageId))
        {
            throw new InvalidOperationException("transient start failure");
        }

        return Task.FromResult(Runs.GetOrAdd(messageId, _ =>
        {
            Interlocked.Increment(ref Starts);
            return runId;
        }));
    }
}

/// <summary>EI-C36, EI-C38, EI-C39: the dispatcher.</summary>
[Collection("Dispatcher")]
public sealed class IntakeDispatcherTests
{
    /// <summary>EI-C36: a previous attempt already inserted the item (Reference email:&lt;MessageId&gt;): the retry finds it, moves the message to Delivered, and no second item exists.</summary>
    [Fact]
    public async Task CrashAfterInsert_RetryReturnsSameItem()
    {
        var h = await IntakeHarness.SeedAsync();
        var message = await Dispatch.StoredAsync(h);
        var queue = await IntakeHarness.ScalarAsync<Guid>("SELECT TargetQueueId FROM intake.Intakes WHERE IntakeId = @I;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = h.IntakeId);
        var prior = Guid.NewGuid();
        await IntakeHarness.ExecAsync("INSERT INTO queues.QueueItems (ItemId, QueueId, StatusId, Priority, SpecificContent, Reference) VALUES (@Id, @Q, 1, 0, N'{}', @R);", c =>
        {
            c.Parameters.Add("@Id", SqlDbType.UniqueIdentifier).Value = prior;
            c.Parameters.Add("@Q", SqlDbType.UniqueIdentifier).Value = queue;
            c.Parameters.Add("@R", SqlDbType.NVarChar, 400).Value = IntakeDispatcherService.Reference(message);
        });
        await Dispatch.Service().PassAsync();
        Assert.Equal("Delivered:", await Dispatch.StateAsync(message));
        Assert.Equal(1, await Dispatch.ItemsAsync(message));
        Assert.Equal(prior, await IntakeHarness.ScalarAsync<Guid>("SELECT QueueItemId FROM intake.Messages WHERE MessageId = @M;", c => c.Parameters.Add("@M", SqlDbType.UniqueIdentifier).Value = message));
    }

    /// <summary>EI-C36, EI-R02: the run started but the bookkeeping was lost: the pass does not throw, the message stays Stored with a backoff and one attempt counted; once the
    /// backoff has passed the next pass finds the same run (no second start) and finishes Delivered.</summary>
    [Fact]
    public async Task CrashAfterRunStart_NoSecondRun()
    {
        var h = await IntakeHarness.SeedAsync();
        await Dispatch.UseWorkflowAsync(h);
        var message = await Dispatch.StoredAsync(h);
        var runs = new FakeRunStarter();
        await Dispatch.Service(runs: runs, store: new LosingDeliveredStore(h.IntakeId)).PassAsync();
        Assert.Equal("Stored:", await Dispatch.StateAsync(message));
        Assert.Equal("1:deferred", await Dispatch.BackoffAsync(message));
        await Dispatch.Service(runs: runs, store: new OneIntakeDispatchStore(h.IntakeId)).PassAsync();
        Assert.Equal("Stored:", await Dispatch.StateAsync(message));
        await Dispatch.ResetBackoffAsync(message);
        await Dispatch.Service(runs: runs, store: new OneIntakeDispatchStore(h.IntakeId)).PassAsync();
        Assert.Equal("Delivered:", await Dispatch.StateAsync(message));
        Assert.Equal(1, runs.Starts);
    }

    /// <summary>QA-B1: 60 older Stored messages of a STOPPED intake and one of a Running intake: one pass of 50 delivers the Running intake's message (the stopped intake's
    /// backlog is not listed, so it cannot fill the batch) and leaves the stopped intake's 60 Stored.</summary>
    [Fact]
    public async Task NonRunningBacklog_DoesNotStarveOthers()
    {
        await IntakeCleanup.StopAllAsync();
        var stopped = await IntakeHarness.SeedAsync();
        var backlog = new List<Guid>();
        for (var i = 0; i < 60; i++)
        {
            backlog.Add(await Dispatch.StoredAsync(stopped, storedMinutesAgo: 60 + i));
        }

        await IntakeHarness.ExecAsync("UPDATE intake.Intakes SET Status = N'Stopped' WHERE IntakeId = @I;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = stopped.IntakeId);
        var running = await IntakeHarness.SeedAsync();
        var message = await Dispatch.StoredAsync(running);

        var delivered = await Dispatch.Service().DispatchOnceAsync(50, _ => Task.FromResult(true), CancellationToken.None);

        Assert.Equal(1, delivered);
        Assert.Equal("Delivered:", await Dispatch.StateAsync(message));
        Assert.Equal(60, await stopped.CountAsync(IntakeMessageStates.Stored));
    }

    /// <summary>EI-R02: tenant A is at its run quota (a normal state), tenant B is not: one pass delivers B's message; A's messages stay Stored, deferred WITHOUT an
    /// attempt counted (a wait, not a failure), A's intake is not paused, and A's second and third messages are not even tried in that pass.</summary>
    [Fact]
    public async Task TenantAtRunQuota_OtherTenantStillDelivered()
    {
        var atQuota = await IntakeHarness.SeedAsync();
        var other = await IntakeHarness.SeedAsync();
        await Dispatch.UseWorkflowAsync(atQuota);
        await Dispatch.UseWorkflowAsync(other);
        var waiting = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            waiting.Add(await Dispatch.StoredAsync(atQuota, storedMinutesAgo: 10 + i));
        }

        var message = await Dispatch.StoredAsync(other);
        var runs = new FakeRunStarter();
        runs.TenantsAtQuota.Add(atQuota.TenantId);

        await Dispatch.Service(runs: runs, store: new DelegatingDispatchStore(atQuota.IntakeId, other.IntakeId)).PassAsync();

        Assert.Equal("Delivered:", await Dispatch.StateAsync(message));
        foreach (var m in waiting)
        {
            Assert.Equal("Stored:", await Dispatch.StateAsync(m));
            Assert.Equal("0:deferred", await Dispatch.BackoffAsync(m));
        }

        Assert.Equal(IntakeStatuses.Running, (await atQuota.IntakeAsync()).Status);
        Assert.Single(runs.Calls, c => waiting.Contains(c));
    }

    /// <summary>EI-R02: one message's run start fails transiently (an exception that is not a dispatch refusal): the pass carries on and delivers the next message; the failed
    /// one stays Stored with one attempt counted and a backoff, and its intake keeps running.</summary>
    [Fact]
    public async Task TransientFailure_MessageDeferred_PassContinues()
    {
        var h = await IntakeHarness.SeedAsync();
        await Dispatch.UseWorkflowAsync(h);
        var failing = await Dispatch.StoredAsync(h, storedMinutesAgo: 5);
        var next = await Dispatch.StoredAsync(h);
        var runs = new FakeRunStarter();
        runs.FailingMessages.Add(failing);
        var audit = new RecordingAudit();

        await Dispatch.Service(runs: runs, store: new OneIntakeDispatchStore(h.IntakeId), audit: audit).PassAsync();

        Assert.Equal("Delivered:", await Dispatch.StateAsync(next));
        Assert.Equal("Stored:", await Dispatch.StateAsync(failing));
        Assert.Equal("1:deferred", await Dispatch.BackoffAsync(failing));
        Assert.Equal(IntakeStatuses.Running, (await h.IntakeAsync()).Status);
        Assert.Contains(audit.Records, r => r.EventType == IntakeAuditEvents.MessageDelivered && r.Outcome == IntakeAuditEvents.Error && r.ReasonCode == IntakeDispatcherService.TransientFailure && (Guid?)r.Attributes["messageId"] == failing);
    }

    /// <summary>Security Low (review): intake.message.delivered Granted is written BEFORE delivery and names the queue item that is then created; a failed (required) write
    /// delivers nothing and the message stays Stored.</summary>
    [Fact]
    public async Task DeliveredAudit_WrittenBeforeDelivery()
    {
        var h = await IntakeHarness.SeedAsync();
        var message = await Dispatch.StoredAsync(h);
        await Dispatch.Service(store: new OneIntakeDispatchStore(h.IntakeId), audit: new RecordingAudit { FailRequired = true }).PassAsync();
        Assert.Equal("Stored:", await Dispatch.StateAsync(message));
        Assert.Equal(0, await Dispatch.ItemsAsync(message));

        await Dispatch.ResetBackoffAsync(message);
        var audit = new RecordingAudit();
        await Dispatch.Service(store: new OneIntakeDispatchStore(h.IntakeId), audit: audit).PassAsync();
        var item = await IntakeHarness.ScalarAsync<Guid>("SELECT QueueItemId FROM intake.Messages WHERE MessageId = @M;", c => c.Parameters.Add("@M", SqlDbType.UniqueIdentifier).Value = message);
        var granted = Assert.Single(audit.Records, r => r.EventType == IntakeAuditEvents.MessageDelivered && r.Outcome == IntakeAuditEvents.Granted);
        Assert.Equal(item, (Guid?)granted.Attributes["queueItemId"]);
    }

    /// <summary>QA-M2: the workflow target was deleted: the message fails TARGET_GONE, the intake is paused and nothing is started.</summary>
    [Fact]
    public async Task TargetGone_FailsAndPauses()
    {
        var h = await IntakeHarness.SeedAsync();
        var workflow = await Dispatch.UseWorkflowAsync(h);
        var message = await Dispatch.StoredAsync(h);
        await IntakeHarness.ExecAsync("UPDATE registry.WorkflowDefinitions SET DeletedAt = SYSUTCDATETIME() WHERE WorkflowId = @W;", c => c.Parameters.Add("@W", SqlDbType.UniqueIdentifier).Value = workflow);
        var runs = new FakeRunStarter();
        await Dispatch.Service(runs: runs, store: new OneIntakeDispatchStore(h.IntakeId)).PassAsync();
        Assert.Equal("Failed:" + IntakeReasonCodes.TargetGone, await Dispatch.StateAsync(message));
        Assert.Equal(IntakeStatuses.Paused, (await h.IntakeAsync()).Status);
        Assert.Empty(runs.Calls);
    }

    /// <summary>EI-C36: two dispatchers at once deliver each message exactly once.</summary>
    [Fact]
    public async Task TwoDispatchers_OneItem()
    {
        var h = await IntakeHarness.SeedAsync();
        var messages = new List<Guid>();
        for (var i = 0; i < 10; i++)
        {
            messages.Add(await Dispatch.StoredAsync(h));
        }

        await Task.WhenAll(Dispatch.Service().PassAsync(), Dispatch.Service().PassAsync());
        foreach (var m in messages)
        {
            Assert.Equal(1, await Dispatch.ItemsAsync(m));
            Assert.Equal("Delivered:", await Dispatch.StateAsync(m));
        }
    }

    /// <summary>EI-C38: the target queue moved to another project: the message fails TARGET_PROJECT_MISMATCH and the intake is paused; no item is created.</summary>
    [Fact]
    public async Task TargetMovedProject_FailsAndPauses()
    {
        var h = await IntakeHarness.SeedAsync();
        var message = await Dispatch.StoredAsync(h);
        var other = Guid.NewGuid();
        await IntakeHarness.ExecAsync(@"
INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@O, @T, N'Other project', 1, @U);
UPDATE q SET ProjectId = @O FROM queues.WorkQueues q JOIN intake.Intakes i ON i.TargetQueueId = q.QueueId WHERE i.IntakeId = @I;", c =>
        {
            c.Parameters.Add("@O", SqlDbType.UniqueIdentifier).Value = other;
            c.Parameters.Add("@T", SqlDbType.UniqueIdentifier).Value = h.TenantId;
            c.Parameters.Add("@U", SqlDbType.UniqueIdentifier).Value = h.AuthorId;
            c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = h.IntakeId;
        });
        await Dispatch.Service().PassAsync();
        Assert.Equal("Failed:" + IntakeReasonCodes.TargetProjectMismatch, await Dispatch.StateAsync(message));
        Assert.Equal(0, await Dispatch.ItemsAsync(message));
        Assert.Equal(IntakeStatuses.Paused, (await h.IntakeAsync()).Status);
    }

    /// <summary>EI-C39: the account's permission revoked: the next message fails PERMISSION_REVOKED and the intake pauses.</summary>
    [Fact]
    public async Task PermissionRevoked_StopsAtNextMessage()
    {
        var h = await IntakeHarness.SeedAsync();
        var first = await Dispatch.StoredAsync(h);
        await Dispatch.Service().PassAsync();
        Assert.Equal("Delivered:", await Dispatch.StateAsync(first));
        var second = await Dispatch.StoredAsync(h);
        await Dispatch.Service(new FakePermissions { Allow = false }).PassAsync();
        Assert.Equal("Failed:" + IntakeReasonCodes.PermissionRevoked, await Dispatch.StateAsync(second));
        Assert.Equal(IntakeStatuses.Paused, (await h.IntakeAsync()).Status);
    }

    /// <summary>A stopped intake's messages wait (nothing is delivered while stopped).</summary>
    [Fact]
    public async Task StoppedIntake_MessagesWait()
    {
        var h = await IntakeHarness.SeedAsync();
        var message = await Dispatch.StoredAsync(h);
        await IntakeHarness.ExecAsync("UPDATE intake.Intakes SET Status = N'Stopped' WHERE IntakeId = @I;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = h.IntakeId);
        await Dispatch.Service().PassAsync();
        Assert.Equal("Stored:", await Dispatch.StateAsync(message));
    }

    /// <summary>A store that throws after the run started (bookkeeping lost).</summary>
    private sealed class LosingDeliveredStore : DelegatingDispatchStore
    {
        public LosingDeliveredStore(Guid intakeId)
            : base(intakeId)
        {
        }

        public override Task<bool> MarkDeliveredRunAsync(Guid messageId, Guid runId, CancellationToken cancellationToken) => throw new InvalidOperationException("crash after run start");
    }
}

/// <summary>Serialises dispatcher tests (they scan the shared outbox).</summary>
[CollectionDefinition("Dispatcher", DisableParallelization = true)]
public sealed class DispatcherCollection : ICollectionFixture<IntakeCleanup>
{
}

/// <summary>A caller stand-in for the route service.</summary>
internal sealed class FakeCaller : IIntakeCallerContext
{
    public FakeCaller(Guid tenantId, Guid userId, params Guid[] projects)
    {
        TenantId = tenantId;
        UserId = userId;
        Projects = projects.ToHashSet();
    }

    public Guid TenantId { get; }

    public Guid UserId { get; }

    public HashSet<Guid> Projects { get; }

    public HashSet<string> Permissions { get; } = new() { IntakeService.QueuesManage, IntakeService.RunsStart };

    public Task<bool> CanAccessProjectAsync(Guid projectId, CancellationToken cancellationToken) => Task.FromResult(Projects.Contains(projectId));

    public Task<bool> HasPermissionAsync(string permissionCode, CancellationToken cancellationToken) => Task.FromResult(Permissions.Contains(permissionCode));
}

/// <summary>EI-C04, EI-C37, EI-C38, EI-C39: the route service.</summary>
[Collection("Dispatcher")]
public sealed class IntakeHttpTests
{
    private static async Task<(IntakeHarness H, Guid Queue)> SeedAsync()
    {
        var h = await IntakeHarness.SeedAsync();
        var queue = await IntakeHarness.ScalarAsync<Guid>("SELECT TargetQueueId FROM intake.Intakes WHERE IntakeId = @I;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = h.IntakeId);
        return (h, queue);
    }

    private static IntakeService Service(IIntakeCallerContext caller, RecordingAudit? audit = null) => new(new SqlIntakeApiStore(() => IntakeHarness.ConnectionString), caller, audit ?? new RecordingAudit());

    private static IntakeWriteRequest Request(Guid connection, Guid queue, string name = "Second intake") =>
        new(name, connection, "INBOX", IntakeProcessedActions.Keyword, null, null, null, false, 120, 50, new[] { "pdf" }, IntakeTargetKinds.Queue, queue, null);

    /// <summary>EI-C37: another tenant's caller gets the same 404 for the intake and for the project.</summary>
    [Fact]
    public async Task ForeignTenant_404()
    {
        var (h, _) = await SeedAsync();
        var foreign = Service(new FakeCaller(Guid.NewGuid(), Guid.NewGuid(), h.ProjectId));
        await Assert.ThrowsAsync<IntakeNotFoundException>(() => foreign.GetAsync(h.ProjectId, h.IntakeId, CancellationToken.None));
        Assert.Empty(await foreign.ListAsync(h.ProjectId, CancellationToken.None));
    }

    /// <summary>EI-C37: a caller who cannot reach the project gets 404, identical to a missing intake.</summary>
    [Fact]
    public async Task NonMemberProject_404()
    {
        var (h, _) = await SeedAsync();
        var outsider = Service(new FakeCaller(h.TenantId, Guid.NewGuid()));
        await Assert.ThrowsAsync<IntakeNotFoundException>(() => outsider.GetAsync(h.ProjectId, h.IntakeId, CancellationToken.None));
        await Assert.ThrowsAsync<IntakeNotFoundException>(() => outsider.ListAsync(h.ProjectId, CancellationToken.None));
        var member = Service(new FakeCaller(h.TenantId, h.AuthorId, h.ProjectId));
        await Assert.ThrowsAsync<IntakeNotFoundException>(() => member.GetAsync(h.ProjectId, Guid.NewGuid(), CancellationToken.None));
        await Assert.ThrowsAsync<IntakeNotFoundException>(() => member.GetAsync(Guid.NewGuid(), h.IntakeId, CancellationToken.None));
    }

    /// <summary>EI-C37: the tenant comes from the caller only: an intake created by tenant A's caller lands in tenant A even though nothing in the body names a tenant,
    /// and tenant B's caller cannot see it through A's project id.</summary>
    [Fact]
    public async Task ClientTenantIgnored()
    {
        var (h, queue) = await SeedAsync();
        var created = await Service(new FakeCaller(h.TenantId, h.AuthorId, h.ProjectId)).CreateAsync(h.ProjectId, Request(h.ConnectionId, queue, "Tenant check " + Guid.NewGuid().ToString("N")[..6]), CancellationToken.None);
        Assert.Equal(h.TenantId, await IntakeHarness.ScalarAsync<Guid>("SELECT TenantId FROM intake.Intakes WHERE IntakeId = @I;", c => c.Parameters.Add("@I", SqlDbType.UniqueIdentifier).Value = created.IntakeId));
        await Assert.ThrowsAsync<IntakeNotFoundException>(() => Service(new FakeCaller(Guid.NewGuid(), Guid.NewGuid(), h.ProjectId)).GetAsync(h.ProjectId, created.IntakeId, CancellationToken.None));
    }

    /// <summary>EI-C38: a queue of another project is refused.</summary>
    [Fact]
    public async Task QueueOtherProject_Refused()
    {
        var (h, _) = await SeedAsync();
        var other = Guid.NewGuid();
        var otherQueue = Guid.NewGuid();
        await IntakeHarness.ExecAsync(@"
INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@O, @T, N'Other', 1, @U);
INSERT INTO queues.WorkQueues (QueueId, TenantId, ProjectId, Name) VALUES (@Q, @T, @O, CONCAT(N'other-', @Q));", c =>
        {
            c.Parameters.Add("@O", SqlDbType.UniqueIdentifier).Value = other;
            c.Parameters.Add("@T", SqlDbType.UniqueIdentifier).Value = h.TenantId;
            c.Parameters.Add("@U", SqlDbType.UniqueIdentifier).Value = h.AuthorId;
            c.Parameters.Add("@Q", SqlDbType.UniqueIdentifier).Value = otherQueue;
        });
        var ex = await Assert.ThrowsAsync<IntakeValidationException>(() => Service(new FakeCaller(h.TenantId, h.AuthorId, h.ProjectId)).CreateAsync(h.ProjectId, Request(h.ConnectionId, otherQueue), CancellationToken.None));
        Assert.Contains(ex.Problems, p => p.Code == "TARGET_NOT_IN_PROJECT");
    }

    /// <summary>EI-C38: a tenant-shared queue (no project) is refused.</summary>
    [Fact]
    public async Task SharedQueue_Refused()
    {
        var (h, _) = await SeedAsync();
        var shared = Guid.NewGuid();
        await IntakeHarness.ExecAsync("INSERT INTO queues.WorkQueues (QueueId, TenantId, ProjectId, Name) VALUES (@Q, @T, NULL, CONCAT(N'shared-', @Q));", c =>
        {
            c.Parameters.Add("@Q", SqlDbType.UniqueIdentifier).Value = shared;
            c.Parameters.Add("@T", SqlDbType.UniqueIdentifier).Value = h.TenantId;
        });
        var ex = await Assert.ThrowsAsync<IntakeValidationException>(() => Service(new FakeCaller(h.TenantId, h.AuthorId, h.ProjectId)).CreateAsync(h.ProjectId, Request(h.ConnectionId, shared), CancellationToken.None));
        Assert.Contains(ex.Problems, p => p.Code == "TARGET_SHARED_NOT_ALLOWED");
    }

    /// <summary>EI-C39: a creator without the target's permission (queues.manage for a queue target) is refused, audited Denied, and nothing is created.</summary>
    [Fact]
    public async Task CreatorWithoutRunsStart_Refused()
    {
        var (h, queue) = await SeedAsync();
        var caller = new FakeCaller(h.TenantId, h.AuthorId, h.ProjectId);
        caller.Permissions.Clear();
        var audit = new RecordingAudit();
        await Assert.ThrowsAsync<IntakeForbiddenException>(() => Service(caller, audit).CreateAsync(h.ProjectId, Request(h.ConnectionId, queue, "No permission"), CancellationToken.None));
        Assert.Contains(audit.Records, r => r.EventType == IntakeAuditEvents.Created && r.Outcome == IntakeAuditEvents.Denied && r.UserActor);
        Assert.Single(await Service(new FakeCaller(h.TenantId, h.AuthorId, h.ProjectId)).ListAsync(h.ProjectId, CancellationToken.None));
    }

    /// <summary>EI-C04: start refuses a connection with no Active revision (a Draft only), audited Denied.</summary>
    [Fact]
    public async Task IntakeLifecycleTests_Start_DraftConnection_Refused()
    {
        var (h, _) = await SeedAsync();
        await IntakeHarness.ExecAsync("UPDATE connectors.Connections SET ActiveRevisionId = NULL WHERE ConnectionId = @C;", c => c.Parameters.Add("@C", SqlDbType.UniqueIdentifier).Value = h.ConnectionId);
        var audit = new RecordingAudit();
        var ex = await Assert.ThrowsAsync<IntakeConflictException>(() => Service(new FakeCaller(h.TenantId, h.AuthorId, h.ProjectId), audit).StartAsync(h.ProjectId, h.IntakeId, CancellationToken.None));
        Assert.Equal(IntakeReasonCodes.ConnectionNotActive, ex.Code);
        Assert.Contains(audit.Records, r => r.EventType == IntakeAuditEvents.Started && r.Outcome == IntakeAuditEvents.Denied);
    }

    /// <summary>EI-C42, EI-C15: settings below the floor or with a wildcard folder are refused at save.</summary>
    [Fact]
    public async Task Settings_Refused()
    {
        var (h, queue) = await SeedAsync();
        var bad = Request(h.ConnectionId, queue) with { PollIntervalSeconds = 10, Folder = "INBOX/*" };
        var ex = await Assert.ThrowsAsync<IntakeValidationException>(() => Service(new FakeCaller(h.TenantId, h.AuthorId, h.ProjectId)).CreateAsync(h.ProjectId, bad, CancellationToken.None));
        Assert.Contains(ex.Problems, p => p.Code == "POLL_INTERVAL_INVALID");
        Assert.Contains(ex.Problems, p => p.Code == "FOLDER_INVALID");
    }

    /// <summary>Recent messages carry states and codes only; no subject or body member exists on the view.</summary>
    [Fact]
    public async Task RecentMessages_NoContent()
    {
        var (h, _) = await SeedAsync();
        await Dispatch.StoredAsync(h);
        var list = await Service(new FakeCaller(h.TenantId, h.AuthorId, h.ProjectId)).ListMessagesAsync(h.ProjectId, h.IntakeId, null, 10, CancellationToken.None);
        Assert.Single(list);
        Assert.DoesNotContain(typeof(IntakeMessageView).GetProperties(), p => p.Name is "Subject" or "Body" or "BodyText" or "SenderAddress" or "FileName");
    }

    /// <summary>EI-R04: a details save writes connectors.mailbox-details.saved Granted (user caller, the Draft revision, protocol and host) BEFORE the write; a failed
    /// required write saves nothing; invalid details and a connection without a Draft are audited Denied with the code.</summary>
    [Fact]
    public async Task MailboxDetailsSave_AuditedBeforeWrite_DeniedOnRefusal()
    {
        var (h, _) = await SeedAsync();
        var caller = new FakeCaller(h.TenantId, h.AuthorId, h.ProjectId);
        var audit = new RecordingAudit();
        await Assert.ThrowsAsync<IntakeNotFoundException>(() => Service(caller, audit).PutDraftDetailsAsync(h.ConnectionId, new MailboxDetails("imap", "imap.example.test", 993, "implicitTls", null), CancellationToken.None));
        Assert.Contains(audit.Records, r => r.EventType == IntakeAuditEvents.MailboxDetailsSaved && r.Outcome == IntakeAuditEvents.Denied && r.ReasonCode == "NOT_FOUND" && r.UserActor);

        var draft = await MailboxJobs.AddDraftAsync(h, "imap.first.example.test");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(caller, new RecordingAudit { FailRequired = true }).PutDraftDetailsAsync(h.ConnectionId, new MailboxDetails("imap", "imap.second.example.test", 993, "implicitTls", null), CancellationToken.None));
        Assert.Equal("imap.first.example.test", (await new SqlIntakeApiStore(() => IntakeHarness.ConnectionString).GetDetailsAsync(h.TenantId, h.ConnectionId, draft, CancellationToken.None))!.Server);

        await Service(caller, audit).PutDraftDetailsAsync(h.ConnectionId, new MailboxDetails("imap", "imap.second.example.test", 993, "implicitTls", null), CancellationToken.None);
        var granted = Assert.Single(audit.Records, r => r.EventType == IntakeAuditEvents.MailboxDetailsSaved && r.Outcome == IntakeAuditEvents.Granted);
        Assert.Equal(draft, (Guid?)granted.Attributes["revisionId"]);
        Assert.Equal("imap.second.example.test:993", granted.Attributes["host"]);
        Assert.True(granted.UserActor);

        await Assert.ThrowsAsync<IntakeValidationException>(() => Service(caller, audit).PutDraftDetailsAsync(h.ConnectionId, new MailboxDetails("imap", "imap.second.example.test", 993, "plaintext", null), CancellationToken.None));
        Assert.Contains(audit.Records, r => r.EventType == IntakeAuditEvents.MailboxDetailsSaved && r.Outcome == IntakeAuditEvents.Denied && r.ReasonCode is not null && r.ReasonCode != "NOT_FOUND");
    }

    /// <summary>EI-R04: a Test or Discover request writes connectors.test.requested (kind MailboxTest / MailboxDiscover, the job id as testId, the revision and its state)
    /// Granted BEFORE the job row; a failed required write creates no job; an unknown kind is audited Denied KIND_INVALID.</summary>
    [Fact]
    public async Task MailboxJobRequest_AuditedBeforeInsert()
    {
        var (h, _) = await SeedAsync();
        var caller = new FakeCaller(h.TenantId, h.AuthorId, h.ProjectId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Service(caller, new RecordingAudit { FailRequired = true }).RequestJobAsync(h.ConnectionId, "test", CancellationToken.None));
        Assert.Equal(0, await IntakeHarness.ScalarAsync<int>("SELECT COUNT(*) FROM intake.MailboxJobs WHERE ConnectionId = @C;", c => c.Parameters.Add("@C", SqlDbType.UniqueIdentifier).Value = h.ConnectionId));

        var audit = new RecordingAudit();
        var job = await Service(caller, audit).RequestJobAsync(h.ConnectionId, "discover", CancellationToken.None);
        var granted = Assert.Single(audit.Records, r => r.EventType == IntakeAuditEvents.TestRequested && r.Outcome == IntakeAuditEvents.Granted);
        Assert.Equal(("MailboxDiscover", "Active", job.JobId), ((string?)granted.Attributes["kind"], (string?)granted.Attributes["revisionState"], (Guid?)granted.Attributes["testId"]));
        Assert.True(granted.UserActor);

        await Assert.ThrowsAsync<IntakeValidationException>(() => Service(caller, audit).RequestJobAsync(h.ConnectionId, "purge", CancellationToken.None));
        Assert.Contains(audit.Records, r => r.EventType == IntakeAuditEvents.TestRequested && r.Outcome == IntakeAuditEvents.Denied && r.ReasonCode == "KIND_INVALID");
    }
}

/// <summary>EI-C39: the dispatcher account seed.</summary>
public sealed class ServicePermissionSeedTests
{
    /// <summary>EI-C39: email-intake holds exactly svc.queues.add-for-intake and svc.runs.start-for-intake, and no user persona carries a svc code.</summary>
    [Fact]
    public async Task EmailIntakeAccountHasOnlyItsCodes()
    {
        var codes = await IntakeHarness.ScalarAsync<string>(@"
SELECT STRING_AGG(p.PermissionCode, N',') WITHIN GROUP (ORDER BY p.PermissionCode)
FROM tenancy.ServiceAccountPermissions p JOIN tenancy.ServiceAccounts a ON a.ServiceAccountId = p.ServiceAccountId WHERE a.ClientId = N'email-intake';");
        Assert.Equal("svc.queues.add-for-intake,svc.runs.start-for-intake", codes);
        var manage = await IntakeHarness.ScalarAsync<string>(@"
SELECT STRING_AGG(r.Name, N',') FROM tenancy.RolePermissions rp JOIN tenancy.Roles r ON r.RoleId = rp.RoleId JOIN tenancy.Permissions p ON p.PermissionId = rp.PermissionId WHERE p.Code = N'intake.manage';");
        Assert.Equal("Admin", manage);
    }
}

/// <summary>EI-C27 (Q1): artifact read rule and grants.</summary>
[Collection("Dispatcher")]
public sealed partial class IntakeArtifactTests
{
    /// <summary>EI-C27: a run started for the message may read; another run of the same tenant may not until granted; a run of another project never.</summary>
    [Fact]
    public async Task OtherRunSameTenant_CannotRead_OtherProject_CannotRead()
    {
        var h = await IntakeHarness.SeedAsync();
        var message = await Dispatch.StoredAsync(h);
        var ownRun = await RunAsync(h, h.ProjectId, message);
        var otherRun = await RunAsync(h, h.ProjectId, null);
        var otherProject = Guid.NewGuid();
        await IntakeHarness.ExecAsync("INSERT INTO projects.Projects (ProjectId, TenantId, Name, StatusId, CreatedBy) VALUES (@O, @T, N'Elsewhere', 1, @U);", c =>
        {
            c.Parameters.Add("@O", SqlDbType.UniqueIdentifier).Value = otherProject;
            c.Parameters.Add("@T", SqlDbType.UniqueIdentifier).Value = h.TenantId;
            c.Parameters.Add("@U", SqlDbType.UniqueIdentifier).Value = h.AuthorId;
        });
        var foreignProjectRun = await RunAsync(h, otherProject, null);
        var access = new SqlIntakeArtifactAccess(() => IntakeHarness.ConnectionString);
        Assert.True(await access.MayReadAsync(h.TenantId, ownRun, message, CancellationToken.None));
        Assert.False(await access.MayReadAsync(h.TenantId, otherRun, message, CancellationToken.None));
        Assert.False(await access.MayReadAsync(Guid.NewGuid(), ownRun, message, CancellationToken.None));
        Assert.True(await access.GrantAsync(h.TenantId, message, otherRun, CancellationToken.None));
        Assert.True(await access.GrantAsync(h.TenantId, message, otherRun, CancellationToken.None));
        Assert.True(await access.MayReadAsync(h.TenantId, otherRun, message, CancellationToken.None));
        Assert.False(await access.GrantAsync(h.TenantId, message, foreignProjectRun, CancellationToken.None));
        Assert.False(await access.MayReadAsync(h.TenantId, foreignProjectRun, message, CancellationToken.None));
    }

    /// <summary>Seeds a workflow, version and run in a project, optionally started for a message.</summary>
    private static async Task<Guid> RunAsync(IntakeHarness h, Guid projectId, Guid? messageId)
    {
        var workflow = Guid.NewGuid();
        var version = Guid.NewGuid();
        var run = Guid.NewGuid();
        await IntakeHarness.ExecAsync(@"
INSERT INTO registry.WorkflowDefinitions (WorkflowId, TenantId, Name, CreatedBy, ProjectId) VALUES (@W, @T, CONCAT(N'wf-', @W), @U, @P);
INSERT INTO registry.WorkflowVersions (WorkflowVersionId, WorkflowId, VersionNumber, GraphDocument, ContentHash, Status, AuthorId) VALUES (@V, @W, 1, N'{}', HASHBYTES('SHA2_256', CONVERT(NVARCHAR(36), @V)), N'Draft', @U);
INSERT INTO execution.RunHistory (RunId, TenantId, WorkflowVersionId, Status, DtfInstanceId, IntakeMessageId) VALUES (@R, @T, @V, N'Queued', CONCAT(N'dtf-', @R), @M);", c =>
        {
            c.Parameters.Add("@W", SqlDbType.UniqueIdentifier).Value = workflow;
            c.Parameters.Add("@V", SqlDbType.UniqueIdentifier).Value = version;
            c.Parameters.Add("@R", SqlDbType.UniqueIdentifier).Value = run;
            c.Parameters.Add("@T", SqlDbType.UniqueIdentifier).Value = h.TenantId;
            c.Parameters.Add("@U", SqlDbType.UniqueIdentifier).Value = h.AuthorId;
            c.Parameters.Add("@P", SqlDbType.UniqueIdentifier).Value = projectId;
            c.Parameters.Add("@M", SqlDbType.UniqueIdentifier).Value = (object?)messageId ?? DBNull.Value;
        });
        return run;
    }
}

/// <summary>EI-C48: sender address retention.</summary>
[Collection("Dispatcher")]
public sealed class IntakeHousekeepingTests
{
    /// <summary>EI-C48: sender addresses older than the retention are nulled; newer ones are kept.</summary>
    [Fact]
    public async Task SenderAddressPurged()
    {
        var h = await IntakeHarness.SeedAsync();
        var old = await Dispatch.StoredAsync(h, ageDays: 40);
        var fresh = await Dispatch.StoredAsync(h, ageDays: 1);
        await new IntakeHousekeeping(() => IntakeHarness.ConnectionString).PurgeSenderAddressesAsync(30, CancellationToken.None);
        Assert.Equal(0, await IntakeHarness.ScalarAsync<int>("SELECT COUNT(*) FROM intake.Messages WHERE MessageId = @M AND SenderAddress IS NOT NULL;", c => c.Parameters.Add("@M", SqlDbType.UniqueIdentifier).Value = old));
        Assert.Equal(1, await IntakeHarness.ScalarAsync<int>("SELECT COUNT(*) FROM intake.Messages WHERE MessageId = @M AND SenderAddress IS NOT NULL;", c => c.Parameters.Add("@M", SqlDbType.UniqueIdentifier).Value = fresh));
    }
}

/// <summary>EI-C08, EI-C42: worker and options rules.</summary>
public sealed class WorkerAndOptionsTests
{
    /// <summary>EI-C08: the Development pin or the loopback switch outside Development fails validation (the host does not start); a malformed pin fails everywhere.</summary>
    [Fact]
    public void EmailIntakeOptionsValidatorTests_PinOutsideDevelopment_HostFails()
    {
        var options = new EmailIntakeOptions();
        options.Development.PinnedSpkiSha256 = new string('a', 64);
        Assert.True(new EmailIntakeOptionsValidator("Production").Validate(null, options).Failed);
        Assert.True(new EmailIntakeOptionsValidator("development").Validate(null, options).Failed);
        Assert.False(new EmailIntakeOptionsValidator("Development").Validate(null, options).Failed);
        options.Development.PinnedSpkiSha256 = "xyz";
        Assert.True(new EmailIntakeOptionsValidator("Development").Validate(null, options).Failed);
        var loop = new EmailIntakeOptions();
        loop.Development.AllowLoopback = true;
        Assert.True(new EmailIntakeOptionsValidator("Staging").Validate(null, loop).Failed);
    }

    /// <summary>EI-C42: an intake polled 30 s ago is not due even with a 10 s interval (floor 60 s); never-polled is due.</summary>
    [Fact]
    public void EmailIntakeWorkerTests_NeverPollsFasterThanFloor()
    {
        var now = DateTime.UtcNow;
        var intake = new RunnerIntake(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), IntakeStatuses.Running,
            new IntakeSettings("INBOX", IntakeProcessedActions.Keyword, null, null, null, false, 10, 50), null, now.AddSeconds(-30));
        Assert.False(EmailIntakeWorker.IsDue(intake, now));
        Assert.True(EmailIntakeWorker.IsDue(intake with { LastCycleAt = now.AddSeconds(-61) }, now));
        Assert.True(EmailIntakeWorker.IsDue(intake with { LastCycleAt = null }, now));
    }
}
