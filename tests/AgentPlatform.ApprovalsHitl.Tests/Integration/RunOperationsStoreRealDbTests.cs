// File: RunOperationsStoreRealDbTests.cs
// Real-implementation tests (architect rule 6a) for what run operations added or changed in the Approvals
// persistence layer, against the REAL classes and the real database (never a fake store):
//   - EfApprovalTaskStore.FindPendingForNodeAsync and the idempotent create built on it
//   - EfApprovalTaskQuery (GetByIdAsync, GetPendingForAssigneeAsync, GetClosedVisibleToAsync), including tenant scoping
// Tenant isolation is exercised the way production does it: the same rows read through a context whose ambient
// tenant is a different tenant.

namespace AgentPlatform.ApprovalsHitl.Tests.Integration;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;

using AgentPlatform.ApprovalsHitl.Application.Models;
using AgentPlatform.ApprovalsHitl.Tests.Fakes;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence;

using Xunit;

/// <summary>Two tenants and a few users, seeded once for the class.</summary>
public sealed class RunOperationsStoreFixture : IAsyncLifetime
{
    /// <summary>The tenant that owns every run these tests create.</summary>
    public Guid TenantA { get; private set; }

    /// <summary>An unrelated tenant.</summary>
    public Guid TenantB { get; private set; }

    /// <summary>A user of tenant A holding the Approver role.</summary>
    public Guid ApproverA { get; private set; }

    /// <summary>A user of tenant A holding only the Viewer role.</summary>
    public Guid ViewerA { get; private set; }

    /// <summary>A user of tenant A holding the Admin (override) role.</summary>
    public Guid AdminA { get; private set; }

    /// <summary>A user of tenant B holding the Approver role.</summary>
    public Guid ApproverB { get; private set; }

    /// <summary>The workflow version runs are created under (tenant A).</summary>
    public Guid WorkflowVersionA { get; private set; }

    private IAsyncDisposable _hold = null!;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        _hold = await TestSupport.HoldTenantsAsync(withOther: true);
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        TenantA = await TestSupport.SeedTenantAsync(connection, "RunOps Store A");
        TenantB = await TestSupport.SeedOtherTenantAsync(connection);
        ApproverA = await TestSupport.SeedUserAsync(connection, TenantA, "Approver A");
        ViewerA = await TestSupport.SeedUserAsync(connection, TenantA, "Viewer A");
        AdminA = await TestSupport.SeedUserAsync(connection, TenantA, "Admin A");
        ApproverB = await TestSupport.SeedUserAsync(connection, TenantB, "Approver B");
        await TestSupport.GrantRoleAsync(connection, TenantA, ApproverA, "Approver");
        await TestSupport.GrantRoleAsync(connection, TenantA, ViewerA, "Viewer");
        await TestSupport.GrantRoleAsync(connection, TenantA, AdminA, "Admin");
        await TestSupport.GrantRoleAsync(connection, TenantB, ApproverB, "Approver");
        WorkflowVersionA = await TestSupport.SeedWorkflowVersionAsync(connection, TenantA, $"RunOps Store Workflow {Guid.NewGuid():N}");
    }

    /// <summary>Creates a fresh run under tenant A.</summary>
    public async Task<Guid> NewRunAsync()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        return await TestSupport.SeedRunHistoryAsync(connection, TenantA, WorkflowVersionA);
    }

    /// <summary>Releases the tenant hold, which purges the runs and tasks these tests made.</summary>
    public async Task DisposeAsync() => await _hold.DisposeAsync();
}

/// <summary>Real-database tests for the run-operations behaviour of the Approvals store and query.</summary>
public sealed class RunOperationsStoreRealDbTests : IClassFixture<RunOperationsStoreFixture>
{
    private readonly RunOperationsStoreFixture _fx;

    /// <summary>Receives the seeded fixture.</summary>
    public RunOperationsStoreRealDbTests(RunOperationsStoreFixture fixture) => _fx = fixture;

    private static CreateApprovalTaskRequest Request(Guid runId, string nodeId, string rule = "role:Approver") =>
        new(new RunId(runId), nodeId, rule, TimeSpan.FromHours(1));

    private EfApprovalTaskQuery BuildQuery(ApprovalsHitlDbContext db) =>
        new(db, new EfAssigneeResolutionService(db), new FakeApprovalProjectAccess { Administrators = { _fx.AdminA } });

    private static async Task<int> CountRowsAsync(Guid runId, string nodeId)
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM hitl.ApprovalTasks WHERE RunId = @RunId AND NodeId = @NodeId;";
        command.Parameters.AddWithValue("@RunId", runId);
        command.Parameters.AddWithValue("@NodeId", nodeId);
        return (int)(await command.ExecuteScalarAsync())!;
    }

    // ------------------------------------------------------------------ FindPendingForNodeAsync + idempotent create

    /// <summary>The same gate created twice (an activity redelivery) yields one task and the same id.</summary>
    [Fact]
    public async Task CreateTheSameGateTwice_ReturnsTheSameTaskId_AndStoresOneRow()
    {
        var runId = await _fx.NewRunAsync();
        await using var db = TestSupport.BuildTenantScopedContext(_fx.TenantA);
        var service = TestServiceFactory.BuildRealService(db);

        var first = await service.CreateAsync(Request(runId, "gate"));
        var second = await service.CreateAsync(Request(runId, "gate"));

        Assert.Equal(first, second);
        Assert.Equal(1, await CountRowsAsync(runId, "gate"));
    }

    /// <summary>Two different gates of one run each get their own task.</summary>
    [Fact]
    public async Task CreateDifferentGatesOfOneRun_CreatesDistinctTasks()
    {
        var runId = await _fx.NewRunAsync();
        await using var db = TestSupport.BuildTenantScopedContext(_fx.TenantA);
        var service = TestServiceFactory.BuildRealService(db);

        var one = await service.CreateAsync(Request(runId, "gate-1"));
        var two = await service.CreateAsync(Request(runId, "gate-2"));

        Assert.NotEqual(one, two);
    }

    /// <summary>FindPendingForNodeAsync returns the pending task for its own tenant.</summary>
    [Fact]
    public async Task FindPendingForNode_OwnTenant_ReturnsThePendingTask()
    {
        var runId = await _fx.NewRunAsync();
        await using var db = TestSupport.BuildTenantScopedContext(_fx.TenantA);
        var created = await TestServiceFactory.BuildRealService(db).CreateAsync(Request(runId, "gate"));

        var found = await new EfApprovalTaskStore(db).FindPendingForNodeAsync(new RunId(runId), "gate");

        Assert.NotNull(found);
        Assert.Equal(created, found!.ApprovalTaskId);
        Assert.Equal(ApprovalTaskStatus.Pending, found.Status);
    }

    /// <summary>Another tenant cannot see the pending task: the lookup is null, exactly as for a task that does not exist.</summary>
    [Fact]
    public async Task FindPendingForNode_OtherTenant_ReturnsNull()
    {
        var runId = await _fx.NewRunAsync();
        await using var dbA = TestSupport.BuildTenantScopedContext(_fx.TenantA);
        await TestServiceFactory.BuildRealService(dbA).CreateAsync(Request(runId, "gate"));

        await using var dbB = TestSupport.BuildTenantScopedContext(_fx.TenantB);
        var found = await new EfApprovalTaskStore(dbB).FindPendingForNodeAsync(new RunId(runId), "gate");

        Assert.Null(found);
    }

    /// <summary>A closed (cancelled) task is not returned as pending, and creating the gate again makes a NEW task.</summary>
    [Fact]
    public async Task FindPendingForNode_ClosedTask_ReturnsNull_AndCreateMakesANewTask()
    {
        var runId = await _fx.NewRunAsync();
        await using var db = TestSupport.BuildTenantScopedContext(_fx.TenantA);
        var store = new EfApprovalTaskStore(db);
        var service = TestServiceFactory.BuildRealService(db);
        var first = await service.CreateAsync(Request(runId, "gate"));

        Assert.Equal(1, await store.CancelPendingForRunAsync(new RunId(runId), DateTimeOffset.UtcNow));

        Assert.Null(await store.FindPendingForNodeAsync(new RunId(runId), "gate"));
        var second = await service.CreateAsync(Request(runId, "gate"));
        Assert.NotEqual(first, second);
        Assert.Equal(2, await CountRowsAsync(runId, "gate"));
    }

    /// <summary>A resolved task is closed too: it is not pending, so a revisit of the node gets a fresh task.</summary>
    [Fact]
    public async Task FindPendingForNode_ResolvedTask_ReturnsNull()
    {
        var runId = await _fx.NewRunAsync();
        await using var db = TestSupport.BuildTenantScopedContext(_fx.TenantA);
        var store = new EfApprovalTaskStore(db);
        var id = await TestServiceFactory.BuildRealService(db).CreateAsync(Request(runId, "gate"));

        var outcome = await store.TryResolveAsync(id, ApprovalDecision.Approved, new UserId(_fx.ApproverA), null, DateTimeOffset.UtcNow);

        Assert.Equal(ApprovalResolutionOutcome.Resolved, outcome);
        Assert.Null(await store.FindPendingForNodeAsync(new RunId(runId), "gate"));
    }

    // ------------------------------------------------------------------ EfApprovalTaskQuery

    /// <summary>GetByIdAsync returns the task to its own tenant and null to another.</summary>
    [Fact]
    public async Task Query_GetById_IsTenantScoped()
    {
        var runId = await _fx.NewRunAsync();
        await using var dbA = TestSupport.BuildTenantScopedContext(_fx.TenantA);
        var id = await TestServiceFactory.BuildRealService(dbA).CreateAsync(Request(runId, "gate"));

        var own = await BuildQuery(dbA).GetByIdAsync(id);
        await using var dbB = TestSupport.BuildTenantScopedContext(_fx.TenantB);
        var other = await BuildQuery(dbB).GetByIdAsync(id);

        Assert.NotNull(own);
        Assert.Equal(runId, own!.RunId.Value);
        Assert.Equal("gate", own.NodeId);
        Assert.Null(other);
    }

    /// <summary>The pending list shows a task to a user its rule matches and to the override role, not to a Viewer, and not across tenants.</summary>
    [Fact]
    public async Task Query_GetPendingForAssignee_MatchesRule_AndIsTenantScoped()
    {
        var runId = await _fx.NewRunAsync();
        await using var dbA = TestSupport.BuildTenantScopedContext(_fx.TenantA);
        var id = await TestServiceFactory.BuildRealService(dbA).CreateAsync(Request(runId, "gate"));
        var query = BuildQuery(dbA);

        var forApprover = await query.GetPendingForAssigneeAsync(new UserId(_fx.ApproverA));
        var forAdmin = await query.GetPendingForAssigneeAsync(new UserId(_fx.AdminA));
        var forViewer = await query.GetPendingForAssigneeAsync(new UserId(_fx.ViewerA));

        await using var dbB = TestSupport.BuildTenantScopedContext(_fx.TenantB);
        var forOtherTenant = await BuildQuery(dbB).GetPendingForAssigneeAsync(new UserId(_fx.ApproverB));

        Assert.Contains(forApprover, t => t.ApprovalTaskId == id);
        Assert.Contains(forAdmin, t => t.ApprovalTaskId == id);
        Assert.DoesNotContain(forViewer, t => t.ApprovalTaskId == id);
        Assert.DoesNotContain(forOtherTenant, t => t.ApprovalTaskId == id);
    }

    /// <summary>The closed list shows a cancelled task to the matching user and the override role, never to a Viewer or another tenant.</summary>
    [Fact]
    public async Task Query_GetClosedVisibleTo_ShowsCancelledTask_ByRule_AndIsTenantScoped()
    {
        var runId = await _fx.NewRunAsync();
        await using var dbA = TestSupport.BuildTenantScopedContext(_fx.TenantA);
        var id = await TestServiceFactory.BuildRealService(dbA).CreateAsync(Request(runId, "gate"));
        await new EfApprovalTaskStore(dbA).CancelPendingForRunAsync(new RunId(runId), DateTimeOffset.UtcNow);
        // A fresh context for the reads: ExecuteUpdate bypasses the change tracker, so reading through the
        // context that created the row would hand back its stale tracked copy. Each request has its own context.
        await using var readDb = TestSupport.BuildTenantScopedContext(_fx.TenantA);
        var query = BuildQuery(readDb);

        var forApprover = await query.GetClosedVisibleToAsync(new UserId(_fx.ApproverA), 200);
        var forAdmin = await query.GetClosedVisibleToAsync(new UserId(_fx.AdminA), 200);
        var forViewer = await query.GetClosedVisibleToAsync(new UserId(_fx.ViewerA), 200);

        await using var dbB = TestSupport.BuildTenantScopedContext(_fx.TenantB);
        var forOtherTenant = await BuildQuery(dbB).GetClosedVisibleToAsync(new UserId(_fx.ApproverB), 200);

        var shown = Assert.Single(forApprover, t => t.ApprovalTaskId == id);
        Assert.Equal(ApprovalTaskStatus.Cancelled, shown.Status);
        Assert.Contains(forAdmin, t => t.ApprovalTaskId == id);
        Assert.DoesNotContain(forViewer, t => t.ApprovalTaskId == id);
        Assert.DoesNotContain(forOtherTenant, t => t.ApprovalTaskId == id);
    }

    /// <summary>A pending task is not in the closed list.</summary>
    [Fact]
    public async Task Query_GetClosedVisibleTo_ExcludesPendingTasks()
    {
        var runId = await _fx.NewRunAsync();
        await using var db = TestSupport.BuildTenantScopedContext(_fx.TenantA);
        var id = await TestServiceFactory.BuildRealService(db).CreateAsync(Request(runId, "gate"));

        var closed = await BuildQuery(db).GetClosedVisibleToAsync(new UserId(_fx.AdminA), 200);

        Assert.DoesNotContain(closed, t => t.ApprovalTaskId == id);
    }

    // ------------------------------------------------------------------ GetByIdVisibleToAsync (security N1)

    /// <summary>Visible to the assignee role, the override role, and (after closing) its resolver; hidden from a Viewer, another tenant and a missing id alike.</summary>
    [Fact]
    public async Task Query_GetByIdVisibleTo_AppliesTheClosedListRule()
    {
        var runId = await _fx.NewRunAsync();
        await using var dbA = TestSupport.BuildTenantScopedContext(_fx.TenantA);
        var id = await TestServiceFactory.BuildRealService(dbA).CreateAsync(Request(runId, "gate"));

        await using var readA = TestSupport.BuildTenantScopedContext(_fx.TenantA);
        var query = BuildQuery(readA);
        await using var readB = TestSupport.BuildTenantScopedContext(_fx.TenantB);

        Assert.NotNull(await query.GetByIdVisibleToAsync(id, new UserId(_fx.ApproverA)));
        Assert.NotNull(await query.GetByIdVisibleToAsync(id, new UserId(_fx.AdminA)));
        Assert.Null(await query.GetByIdVisibleToAsync(id, new UserId(_fx.ViewerA)));
        Assert.Null(await query.GetByIdVisibleToAsync(new ApprovalTaskId(Guid.NewGuid()), new UserId(_fx.AdminA)));
        Assert.Null(await BuildQuery(readB).GetByIdVisibleToAsync(id, new UserId(_fx.ApproverB)));
    }

    /// <summary>A user who resolved the task keeps seeing it even though no rule or override role matches them.</summary>
    [Fact]
    public async Task Query_GetByIdVisibleTo_ShowsTheTaskToItsResolver()
    {
        var runId = await _fx.NewRunAsync();
        await using var db = TestSupport.BuildTenantScopedContext(_fx.TenantA);
        var id = await TestServiceFactory.BuildRealService(db).CreateAsync(Request(runId, "gate"));
        await using (var connection = new SqlConnection(TestSupport.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "UPDATE hitl.ApprovalTasks SET Status = 'Resolved', Decision = 'Approved', ResolvedBy = @U, ResolvedAt = SYSUTCDATETIME() WHERE ApprovalTaskId = @Id;";
            command.Parameters.AddWithValue("@U", _fx.ViewerA);
            command.Parameters.AddWithValue("@Id", id.Value);
            await command.ExecuteNonQueryAsync();
        }

        await using var read = TestSupport.BuildTenantScopedContext(_fx.TenantA);
        var detail = await BuildQuery(read).GetByIdVisibleToAsync(id, new UserId(_fx.ViewerA));

        Assert.NotNull(detail);
        Assert.Equal(_fx.ViewerA, detail!.ResolvedBy!.Value.Value);
    }
}
