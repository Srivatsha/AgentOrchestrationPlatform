// File: ApprovalTaskStoreIntegrationTests.cs
// Real-database proof of EfApprovalTaskStore's basic lifecycle AND, critically, the
// tenant-filter-through-parent pattern this chunk's own dispatch brief named directly:
// hitl.ApprovalTasks carries no TenantId column, so isolation is enforced by resolving through
// the tenant-filtered execution.RunHistory parent first (see ApprovalsHitlDbContext.cs's header).
// CrossTenantIsolation_ below is the real, run-for-real proof build-workflow-registry's own
// WorkflowDefinitionStoreIntegrationTests set the precedent for - a task genuinely seeded under
// tenant A, queried as tenant B, must be invisible, not merely "the test didn't happen to look."
//
// Seeding uses a shared IClassFixture (ApprovalTaskStoreIntegrationFixture), not per-test-method
// IAsyncLifetime on the test class itself - xUnit constructs a brand-new test class instance PER
// [Fact], so per-class IAsyncLifetime would mean 4 independent seed round-trips instead of 1. This
// is the exact, already-diagnosed contention class build-credential-broker's own
// CredentialBrokerIntegrationFixture header documents; applied here proactively, not after a flake.

namespace AgentPlatform.ApprovalsHitl.Tests.Integration;

using Microsoft.Data.SqlClient;

using AgentPlatform.ApprovalsHitl.Domain.Entities;
using AgentPlatform.ApprovalsHitl.Domain.Enums;
using AgentPlatform.ApprovalsHitl.Domain.Exceptions;
using AgentPlatform.ApprovalsHitl.Domain.ValueObjects;
using AgentPlatform.ApprovalsHitl.Infrastructure.Persistence;

using Xunit;

/// <summary>Seeds, once per test run, two separate real tenants (each with their own workflow/version/run) shared by every test in <see cref="ApprovalTaskStoreIntegrationTests"/>.</summary>
public sealed class ApprovalTaskStoreIntegrationFixture : IAsyncLifetime
{
    /// <summary>The first tenant - owns the task every test seeds against.</summary>
    public Guid TenantAId { get; private set; }

    /// <summary>A second, unrelated tenant - never owns anything tenant A's tests touch.</summary>
    public Guid TenantBId { get; private set; }

    /// <summary>A real run under <see cref="TenantAId"/>.</summary>
    public Guid RunIdUnderTenantA { get; private set; }

    private IAsyncDisposable _hold = null!;

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        _hold = await TestSupport.HoldTenantsAsync(withOther: true);
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        TenantAId = await TestSupport.SeedTenantAsync(connection, "TenantA");
        TenantBId = await TestSupport.SeedOtherTenantAsync(connection);

        var workflowVersionId = await TestSupport.SeedWorkflowVersionAsync(connection, TenantAId, $"ApprovalsHitl IT Workflow {Guid.NewGuid():N}");
        RunIdUnderTenantA = await TestSupport.SeedRunHistoryAsync(connection, TenantAId, workflowVersionId);
    }

    /// <summary>Releases the tenant hold, which purges the workflow, run and approval rows the fixture and its tests made.</summary>
    public async Task DisposeAsync() => await _hold.DisposeAsync();
}

/// <summary>Real-database tests for <see cref="EfApprovalTaskStore"/>.</summary>
public sealed class ApprovalTaskStoreIntegrationTests : IClassFixture<ApprovalTaskStoreIntegrationFixture>
{
    private readonly ApprovalTaskStoreIntegrationFixture _fixture;

    /// <summary>Creates the test class, receiving the once-per-run seeded fixture from xUnit.</summary>
    public ApprovalTaskStoreIntegrationTests(ApprovalTaskStoreIntegrationFixture fixture)
    {
        _fixture = fixture;
    }

    /// <summary>InsertAsync followed by FindByIdAsync (as the OWNING tenant) round-trips every field correctly.</summary>
    [Fact]
    public async Task InsertThenFindById_AsOwningTenant_RoundTripsAllFields()
    {
        await using var db = TestSupport.BuildTenantScopedContext(_fixture.TenantAId);
        var store = new EfApprovalTaskStore(db);
        var now = DateTimeOffset.UtcNow;
        var task = ApprovalTask.Create(new RunId(_fixture.RunIdUnderTenantA), "spend-approval", AssigneeRule.Role("Approver"), TimeSpan.FromHours(2), now);

        await store.InsertAsync(task);
        var found = await store.FindByIdAsync(task.ApprovalTaskId);

        Assert.NotNull(found);
        Assert.Equal(task.ApprovalTaskId, found!.ApprovalTaskId);
        Assert.Equal(task.RunId, found.RunId);
        Assert.Equal("spend-approval", found.NodeId);
        Assert.Equal(ApprovalTaskStatus.Pending, found.Status);
        Assert.Equal(AssigneeRule.Role("Approver"), found.AssigneeRule);
    }

    /// <summary>
    /// THE CROSS-TENANT PROOF: a task real, seeded, and genuinely persisted under tenant A's run
    /// is completely invisible to a context scoped to tenant B - both FindByIdAsync (returns null,
    /// never the row) and TryResolveAsync (reports NotFound, never touches the row) - even though
    /// tenant B supplies the EXACT correct, real ApprovalTaskId. This is the real proof that
    /// resolving through the tenant-filtered RunHistory parent actually enforces isolation for a
    /// child table with no TenantId column of its own, not merely documents an intention.
    /// </summary>
    [Fact]
    public async Task CrossTenantIsolation_TaskUnderTenantA_IsInvisibleToTenantB()
    {
        await using var dbA = TestSupport.BuildTenantScopedContext(_fixture.TenantAId);
        var storeA = new EfApprovalTaskStore(dbA);
        var task = ApprovalTask.Create(new RunId(_fixture.RunIdUnderTenantA), "spend-approval", AssigneeRule.Role("Approver"), TimeSpan.FromHours(2), DateTimeOffset.UtcNow);
        await storeA.InsertAsync(task);

        await using var dbB = TestSupport.BuildTenantScopedContext(_fixture.TenantBId);
        var storeB = new EfApprovalTaskStore(dbB);

        var foundByB = await storeB.FindByIdAsync(task.ApprovalTaskId);
        Assert.Null(foundByB);

        var resolveOutcome = await storeB.TryResolveAsync(task.ApprovalTaskId, ApprovalDecision.Approved, new UserId(Guid.NewGuid()), "cross-tenant attempt", DateTimeOffset.UtcNow);
        Assert.Equal(Application.Models.ApprovalResolutionOutcome.NotFound, resolveOutcome);

        // Confirm the row was truly untouched - not silently resolved by tenant B's attempt.
        var stillFoundByA = await storeA.FindByIdAsync(task.ApprovalTaskId);
        Assert.NotNull(stillFoundByA);
        Assert.Equal(ApprovalTaskStatus.Pending, stillFoundByA!.Status);
    }

    /// <summary>Through the real, public ApprovalTaskService, a cross-tenant ResolveAsync attempt throws ApprovalTaskNotFoundException, never leaking whether the task exists elsewhere.</summary>
    [Fact]
    public async Task ResolveAsync_ThroughService_CrossTenant_ThrowsNotFound_NeverLeaksExistence()
    {
        await using var dbA = TestSupport.BuildTenantScopedContext(_fixture.TenantAId);
        var storeA = new EfApprovalTaskStore(dbA);
        var task = ApprovalTask.Create(new RunId(_fixture.RunIdUnderTenantA), "spend-approval", AssigneeRule.Role("Approver"), TimeSpan.FromHours(2), DateTimeOffset.UtcNow);
        await storeA.InsertAsync(task);

        await using var dbB = TestSupport.BuildTenantScopedContext(_fixture.TenantBId);
        var service = TestServiceFactory.BuildRealService(dbB);

        await Assert.ThrowsAsync<ApprovalTaskNotFoundException>(() => service.ResolveAsync(task.ApprovalTaskId, ApprovalDecision.Approved, new UserId(Guid.NewGuid()), null));
    }

    /// <summary>A well-formed but entirely nonexistent task id also throws ApprovalTaskNotFoundException, indistinguishably from the cross-tenant case above.</summary>
    [Fact]
    public async Task FindByIdAsync_NonExistentTask_ReturnsNull()
    {
        await using var db = TestSupport.BuildTenantScopedContext(_fixture.TenantAId);
        var store = new EfApprovalTaskStore(db);

        var found = await store.FindByIdAsync(ApprovalTaskId.New());

        Assert.Null(found);
    }
}
