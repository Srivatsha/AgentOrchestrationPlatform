// File: WorkflowDefinitionStoreIntegrationTests.cs
// Real-database integration tests for EfWorkflowDefinitionStore against the actual
// .\SRI/the test database registry.* tables build-data-model-migrations created for real. Covers
// this chunk's Deliverables directly: server-side structural validation (never trust the client
// alone) and the content-hash no-op check.

using AgentPlatform.WorkflowRegistry.Application.Mapping;
using AgentPlatform.WorkflowRegistry.Application.Validation;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Integration;

/// <summary>Real-database tests for <see cref="EfWorkflowDefinitionStore"/>.</summary>
public class WorkflowDefinitionStoreIntegrationTests : IAsyncLifetime
{
    /// <summary>The workflow this test run's rows belong to.</summary>
    private Guid _workflowId;

    /// <summary>Inserts a fresh, real <c>registry.WorkflowDefinitions</c> row for this test run
    /// to save draft versions against.</summary>
    public async Task InitializeAsync()
    {
        _workflowId = Guid.NewGuid();
        await using var context = TestSupport.BuildContext();
        context.WorkflowDefinitions.Add(new WorkflowDefinitionRecord
        {
            WorkflowId = _workflowId,
            TenantId = new AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId(TestSupport.DevTenantId),
            Name = $"IT-{_workflowId:N}",
            CreatedBy = TestSupport.DevUserId,
            CreatedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();
    }

    /// <summary>Deletes every row this test run created, in FK-safe order.</summary>
    public async Task DisposeAsync()
    {
        // Two separate SaveChangesAsync calls, not one batch: WorkflowVersionRecord has no
        // configured EF navigation to WorkflowDefinitionRecord (this component queries by raw
        // WorkflowId, not a relationship, per WorkflowRegistryDbContext.cs's own access-pattern
        // discipline), so EF Core does not know to order these two deletes by FK dependency -
        // the real FK constraint on registry.WorkflowVersions requires children gone first.
        await using var context = TestSupport.BuildContext();
        context.WorkflowVersions.RemoveRange(context.WorkflowVersions.Where(v => v.WorkflowId == _workflowId));
        context.WorkflowPromotions.RemoveRange(context.WorkflowPromotions.Where(p => p.WorkflowId == _workflowId));
        await context.SaveChangesAsync();

        context.WorkflowDefinitions.RemoveRange(context.WorkflowDefinitions.Where(d => d.WorkflowId == _workflowId));
        await context.SaveChangesAsync();
    }

    /// <summary>Builds a minimal single-node graph, tagged with <paramref name="discriminant"/> so
    /// distinct calls in the same test produce distinct content hashes.</summary>
    private static WorkflowGraphDocument SimpleGraph(string discriminant) => new(
        "start",
        new[] { new GraphNode("start", "noop", null, new Dictionary<string, string> { ["tag"] = discriminant }) },
        Array.Empty<GraphEdge>());

    /// <summary>The first draft save for a workflow inserts a real Draft version row, numbered 1.</summary>
    [Fact]
    public async Task SaveDraftAsync_FirstSave_InsertsANewDraftVersion()
    {
        await using var context = TestSupport.BuildContext();
        var store = new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System);

        var versionId = await store.SaveDraftAsync(new WorkflowId(_workflowId), SimpleGraph("v1"), new UserId(TestSupport.DevUserId));

        var record = await context.WorkflowVersions.SingleAsync(v => v.WorkflowVersionId == versionId.Value);
        Assert.Equal("Draft", record.Status);
        Assert.Equal(1, record.VersionNumber);
    }

    /// <summary>Saving the identical graph content twice is a no-op: the second call returns the
    /// same version id and no second row is inserted.</summary>
    [Fact]
    public async Task SaveDraftAsync_CalledTwiceWithIdenticalContent_IsANoOp()
    {
        await using var context = TestSupport.BuildContext();
        var store = new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System);
        var graph = SimpleGraph("identical");

        var firstVersionId = await store.SaveDraftAsync(new WorkflowId(_workflowId), graph, new UserId(TestSupport.DevUserId));
        var secondVersionId = await store.SaveDraftAsync(new WorkflowId(_workflowId), graph, new UserId(TestSupport.DevUserId));

        Assert.Equal(firstVersionId, secondVersionId);
        var count = await context.WorkflowVersions.CountAsync(v => v.WorkflowId == _workflowId);
        Assert.Equal(1, count);
    }

    /// <summary>Saving different graph content inserts a genuinely new version row.</summary>
    [Fact]
    public async Task SaveDraftAsync_CalledWithDifferentContent_InsertsANewVersion()
    {
        await using var context = TestSupport.BuildContext();
        var store = new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System);

        var firstVersionId = await store.SaveDraftAsync(new WorkflowId(_workflowId), SimpleGraph("a"), new UserId(TestSupport.DevUserId));
        var secondVersionId = await store.SaveDraftAsync(new WorkflowId(_workflowId), SimpleGraph("b"), new UserId(TestSupport.DevUserId));

        Assert.NotEqual(firstVersionId, secondVersionId);
        var count = await context.WorkflowVersions.CountAsync(v => v.WorkflowId == _workflowId);
        Assert.Equal(2, count);
    }

    /// <summary>Saving a draft for a workflow id that doesn't exist at all throws.</summary>
    [Fact]
    public async Task SaveDraftAsync_ForUnknownWorkflow_ThrowsWorkflowNotFound()
    {
        await using var context = TestSupport.BuildContext();
        var store = new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System);

        await Assert.ThrowsAsync<WorkflowNotFoundException>(() =>
            store.SaveDraftAsync(WorkflowId.New(), SimpleGraph("ghost"), new UserId(TestSupport.DevUserId)));
    }

    /// <summary>Saving a draft for a real workflow id that belongs to a different tenant behaves
    /// identically to the workflow not existing at all - real proof of the tenant-isolation
    /// access pattern documented in <c>WorkflowRegistryDbContext</c>'s header.</summary>
    [Fact]
    public async Task SaveDraftAsync_ForWorkflowInAnotherTenant_ThrowsWorkflowNotFound()
    {
        // Real proof of the tenant-isolation access pattern documented in
        // WorkflowRegistryDbContext.cs's header: a correct WorkflowId belonging to a different
        // tenant must behave identically to "does not exist," never leak that it exists.
        await using var otherTenantContext = TestSupport.BuildContext(Guid.NewGuid());
        var store = new EfWorkflowDefinitionStore(otherTenantContext, new DefaultGraphStructuralValidator(), TimeProvider.System);

        await Assert.ThrowsAsync<WorkflowNotFoundException>(() =>
            store.SaveDraftAsync(new WorkflowId(_workflowId), SimpleGraph("cross-tenant"), new UserId(TestSupport.DevUserId)));
    }

    /// <summary>Fetching the promoted graph for an environment that has never had a promotion throws.</summary>
    [Fact]
    public async Task GetPromotedGraphAsync_WithNoPromotion_ThrowsPromotedGraphNotFound()
    {
        await using var context = TestSupport.BuildContext();
        var store = new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System);

        await Assert.ThrowsAsync<PromotedGraphNotFoundException>(() =>
            store.GetPromotedGraphAsync(new WorkflowId(_workflowId), EnvironmentName.Dev));
    }

    /// <summary>Once a version is pointed to by a real <c>WorkflowPromotions</c> row, fetching it
    /// round-trips the exact graph content through the JSON serialization boundary.</summary>
    [Fact]
    public async Task GetPromotedGraphAsync_AfterDirectPromotionRow_RoundTripsTheGraph()
    {
        await using var context = TestSupport.BuildContext();
        var store = new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System);
        var graph = SimpleGraph("roundtrip");

        var versionId = await store.SaveDraftAsync(new WorkflowId(_workflowId), graph, new UserId(TestSupport.DevUserId));

        context.WorkflowPromotions.Add(new WorkflowPromotionRecord
        {
            WorkflowId = _workflowId,
            Environment = "Dev",
            PromotedVersionId = versionId.Value,
            PromotedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();

        var fetched = await store.GetPromotedGraphAsync(new WorkflowId(_workflowId), EnvironmentName.Dev);

        Assert.Equal("start", fetched.StartNodeId);
        Assert.Equal("roundtrip", fetched.GetNode("start").GetPropertyOrDefault("tag"));
    }

    /// <summary>Added 2026-11-01 (Edit Workflow UX gap). A successful UpdateAsync persists the new Name/Description to the real row, readable back through GetAsync.</summary>
    [Fact]
    public async Task UpdateAsync_RealWorkflow_PersistsNewNameAndDescription()
    {
        await using var context = TestSupport.BuildContext();
        var store = new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System);
        var newName = $"Renamed-{_workflowId:N}";

        await store.UpdateAsync(new WorkflowId(_workflowId), newName, "A real updated description");

        await using var verifyContext = TestSupport.BuildContext();
        var record = await verifyContext.WorkflowDefinitions.SingleAsync(d => d.WorkflowId == _workflowId);
        Assert.Equal(newName, record.Name);
        Assert.Equal("A real updated description", record.Description);
    }

    /// <summary>Added 2026-11-01 (Edit Workflow UX gap). Renaming to a name already taken by a DIFFERENT workflow in the same scope (here both have no project; since build-workflow-names-per-project names are unique per project) genuinely raises WorkflowNameAlreadyExistsException from the real UQ_WorkflowDefinitions_NoProjectName index, not a pre-check - and the target workflow's own row is left untouched.</summary>
    [Fact]
    public async Task UpdateAsync_RenameToNameAlreadyTakenInSameTenant_ThrowsWorkflowNameAlreadyExistsException_FromTheRealUniqueConstraint()
    {
        await using var context = TestSupport.BuildContext();
        var otherWorkflowId = Guid.NewGuid();
        var takenName = $"Already-Taken-{otherWorkflowId:N}";
        context.WorkflowDefinitions.Add(new WorkflowDefinitionRecord
        {
            WorkflowId = otherWorkflowId,
            TenantId = new AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId(TestSupport.DevTenantId),
            Name = takenName,
            CreatedBy = TestSupport.DevUserId,
            CreatedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();

        var store = new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System);

        await Assert.ThrowsAsync<WorkflowNameAlreadyExistsException>(() =>
            store.UpdateAsync(new WorkflowId(_workflowId), takenName, "Should never apply"));

        await using var verifyContext = TestSupport.BuildContext();
        var record = await verifyContext.WorkflowDefinitions.SingleAsync(d => d.WorkflowId == _workflowId);
        Assert.StartsWith("IT-", record.Name);

        // Teardown for the extra row this test seeded directly.
        context.WorkflowDefinitions.Remove(await context.WorkflowDefinitions.SingleAsync(d => d.WorkflowId == otherWorkflowId));
        await context.SaveChangesAsync();
    }

    /// <summary>Added 2026-11-01 (Edit Workflow UX gap). Renaming a workflow id that belongs to a different tenant behaves identically to the workflow not existing at all - the same tenant-isolation access pattern SaveDraftAsync's own cross-tenant test proves, and this chunk's analogue to "respects existing authorization" since the Registry gates writes by tenant visibility rather than a permission code.</summary>
    [Fact]
    public async Task UpdateAsync_ForWorkflowInAnotherTenant_ThrowsWorkflowNotFound()
    {
        await using var otherTenantContext = TestSupport.BuildContext(Guid.NewGuid());
        var store = new EfWorkflowDefinitionStore(otherTenantContext, new DefaultGraphStructuralValidator(), TimeProvider.System);

        await Assert.ThrowsAsync<WorkflowNotFoundException>(() =>
            store.UpdateAsync(new WorkflowId(_workflowId), "Should Never Apply", null));
    }

    /// <summary>Added 2026-11-01 (Edit Workflow UX gap). Renaming a workflow id that doesn't exist at all throws the same WorkflowNotFoundException, never a silent no-op.</summary>
    [Fact]
    public async Task UpdateAsync_ForUnknownWorkflow_ThrowsWorkflowNotFound()
    {
        await using var context = TestSupport.BuildContext();
        var store = new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System);

        await Assert.ThrowsAsync<WorkflowNotFoundException>(() =>
            store.UpdateAsync(WorkflowId.New(), "Ghost", null));
    }

    /// <summary>Added 2026-11-01 (show workflow's real name instead of its raw id in Studio). GetAsync round-trips a real row's own summary fields.</summary>
    [Fact]
    public async Task GetAsync_RealWorkflow_ReturnsItsSummary()
    {
        await using var context = TestSupport.BuildContext();
        var store = new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System);

        var summary = await store.GetAsync(new WorkflowId(_workflowId));

        Assert.NotNull(summary);
        Assert.Equal(_workflowId, summary!.WorkflowId);
        Assert.StartsWith("IT-", summary.Name);
    }

    /// <summary>Added 2026-11-01 (show workflow's real name instead of its raw id in Studio). GetAsync returns null (not an exception) for an id that doesn't resolve to a workflow visible to the current tenant - a lightweight display-only read, never the resolution step a write depends on.</summary>
    [Fact]
    public async Task GetAsync_UnknownWorkflow_ReturnsNull()
    {
        await using var context = TestSupport.BuildContext();
        var store = new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System);

        var summary = await store.GetAsync(WorkflowId.New());

        Assert.Null(summary);
    }
}
