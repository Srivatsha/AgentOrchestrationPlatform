// File: ImmutabilityGuardIntegrationTests.cs
// Real-database proof of this chunk's headline Definition of Done item: "A promoted version's
// GraphDocument cannot be mutated through this service's API... this service must refuse the
// request itself, first." Tests WorkflowRegistryDbContext.SaveChangesAsync's own pre-commit guard
// directly (by attempting the exact mutation this component's own API structurally has no method
// to perform) and confirms the database trigger from build-data-model-migrations is still there
// as the independent backstop, both against the real .\SRI/the test database database.

using AgentPlatform.WorkflowRegistry.Application.Validation;
using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.Exceptions;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;
using AgentPlatform.WorkflowRegistry.Infrastructure.Persistence.Records;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace AgentPlatform.WorkflowRegistry.Tests.Integration;

/// <summary>Real-database tests for the promoted-version immutability guard - both the
/// application-level guard and the database trigger backstop.</summary>
public class ImmutabilityGuardIntegrationTests : IAsyncLifetime
{
    /// <summary>The workflow this test run's rows belong to.</summary>
    private Guid _workflowId;

    /// <summary>Inserts a fresh, real <c>registry.WorkflowDefinitions</c> row for this test run.</summary>
    public async Task InitializeAsync()
    {
        _workflowId = Guid.NewGuid();
        await using var context = TestSupport.BuildContext();
        context.WorkflowDefinitions.Add(new WorkflowDefinitionRecord
        {
            WorkflowId = _workflowId,
            TenantId = new AgentPlatform.MultiTenancy.Domain.ValueObjects.TenantId(TestSupport.DevTenantId),
            Name = $"IT-Immutable-{_workflowId:N}",
            CreatedBy = TestSupport.DevUserId,
            CreatedAt = DateTime.UtcNow
        });
        await context.SaveChangesAsync();
    }

    /// <summary>Deletes every row this test run created, in FK-safe order.</summary>
    public async Task DisposeAsync()
    {
        await using var context = TestSupport.BuildContext();
        context.WorkflowVersions.RemoveRange(context.WorkflowVersions.Where(v => v.WorkflowId == _workflowId));
        await context.SaveChangesAsync();

        context.WorkflowDefinitions.RemoveRange(context.WorkflowDefinitions.Where(d => d.WorkflowId == _workflowId));
        await context.SaveChangesAsync();
    }

    /// <summary>Saves a minimal draft version and immediately flips its Status to Promoted
    /// directly on the record (bypassing <c>IPromotionService</c>, since these tests target the
    /// DbContext-level guard specifically, not the promotion workflow).</summary>
    private async Task<WorkflowVersionId> SaveDraftAndPromoteAsync(WorkflowRegistryDbContext context)
    {
        var store = new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System);
        var graph = new WorkflowGraphDocument("start", new[] { new GraphNode("start", "noop", null, null) }, Array.Empty<GraphEdge>());
        var versionId = await store.SaveDraftAsync(new WorkflowId(_workflowId), graph, new UserId(TestSupport.DevUserId));

        var record = await context.WorkflowVersions.SingleAsync(v => v.WorkflowVersionId == versionId.Value);
        record.Status = "Promoted";
        await context.SaveChangesAsync();

        return versionId;
    }

    /// <summary>Attempting to mutate <c>GraphDocument</c> on a Promoted version throws before any
    /// statement reaches SQL Server - this is the primary, application-level guard.</summary>
    [Fact]
    public async Task SaveChangesAsync_MutatingGraphDocumentOnAPromotedVersion_ThrowsBeforeReachingTheDatabase()
    {
        await using var context = TestSupport.BuildContext();
        var versionId = await SaveDraftAndPromoteAsync(context);

        var record = await context.WorkflowVersions.SingleAsync(v => v.WorkflowVersionId == versionId.Value);
        record.GraphDocument = "{\"tampered\":true}";

        // This is the primary guard this chunk's Definition of Done requires - the application
        // itself refuses the request, in-process, before a single UPDATE statement is sent to
        // SQL Server (so the database trigger below is never even invoked for this attempt).
        await Assert.ThrowsAsync<PromotedVersionImmutableException>(() => context.SaveChangesAsync());
    }

    /// <summary>A Status-only change on a Promoted version (exactly what promotion/rollback/
    /// archival do) is not blocked by the GraphDocument-specific guard.</summary>
    [Fact]
    public async Task SaveChangesAsync_MutatingStatusOnlyOnAPromotedVersion_Succeeds()
    {
        // The guard is scoped to GraphDocument specifically - a Status-only transition (exactly
        // what promotion/rollback/archival are) must not be blocked by the same check.
        await using var context = TestSupport.BuildContext();
        var versionId = await SaveDraftAndPromoteAsync(context);

        var record = await context.WorkflowVersions.SingleAsync(v => v.WorkflowVersionId == versionId.Value);
        record.Status = "Archived";

        var exception = await Record.ExceptionAsync(() => context.SaveChangesAsync());

        Assert.Null(exception);
    }

    /// <summary>Mutating <c>GraphDocument</c> on a still-Draft version is allowed - the guard is
    /// scoped to non-Draft rows only.</summary>
    [Fact]
    public async Task SaveChangesAsync_MutatingGraphDocumentOnADraftVersion_Succeeds()
    {
        await using var context = TestSupport.BuildContext();
        var store = new EfWorkflowDefinitionStore(context, new DefaultGraphStructuralValidator(), TimeProvider.System);
        var graph = new WorkflowGraphDocument("start", new[] { new GraphNode("start", "noop", null, null) }, Array.Empty<GraphEdge>());
        var versionId = await store.SaveDraftAsync(new WorkflowId(_workflowId), graph, new UserId(TestSupport.DevUserId));

        var record = await context.WorkflowVersions.SingleAsync(v => v.WorkflowVersionId == versionId.Value);
        record.GraphDocument = "{\"edited\":true}";

        var exception = await Record.ExceptionAsync(() => context.SaveChangesAsync());

        Assert.Null(exception);
    }

    /// <summary>A raw SQL UPDATE that bypasses <c>WorkflowRegistryDbContext</c> entirely is still
    /// rejected by the real database trigger - the independent backstop.</summary>
    [Fact]
    public async Task DatabaseTrigger_StillRejectsADirectUpdateThatBypassesTheApplicationGuard()
    {
        // Proves the DB trigger from build-data-model-migrations (0010_Integrity_
        // ImmutabilityTrigger.sql) is still the real, independent backstop this chunk's
        // Definition of Done requires "on top of, not instead of" - a raw SQL UPDATE bypasses
        // WorkflowRegistryDbContext entirely, so only the trigger can catch it.
        await using var context = TestSupport.BuildContext();
        var versionId = await SaveDraftAndPromoteAsync(context);

        var ex = await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() =>
            context.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE registry.WorkflowVersions SET GraphDocument = '{{}}' WHERE WorkflowVersionId = {versionId.Value}"));

        Assert.Contains("cannot be modified", ex.Message, StringComparison.OrdinalIgnoreCase);
    }
}
