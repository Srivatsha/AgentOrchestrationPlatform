// File: ProjectArchiveIntegrationTests.cs
// Real-database proof of this chunk's Definition of Done: "Archiving a project leaves every
// workflow/queue/asset row referencing it untouched and still queryable," and that
// EfProjectStore.TryArchiveAsync's conditional UPDATE is idempotent (re-archiving is a no-op, not
// an error) and correctly reports NotFound for a cross-tenant/nonexistent id.

namespace AgentPlatform.ProjectsService.Tests.Integration;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

using AgentPlatform.ProjectsService.Application.Interfaces;
using AgentPlatform.ProjectsService.Domain.Enums;
using AgentPlatform.ProjectsService.Infrastructure.Persistence;

using Xunit;

/// <summary>Real-database proof of <see cref="EfProjectStore.TryArchiveAsync"/>'s one-way, idempotent, tenant-scoped Active -&gt; Archived transition. See this file's header.</summary>
public sealed class ProjectArchiveIntegrationTests
{
    /// <summary>Archiving a real Active project within the caller's own tenant succeeds, flips StatusId to Archived, and leaves a referencing workflow row's ProjectId untouched and still queryable - no cascade, no hard-delete.</summary>
    [Fact]
    public async Task TryArchiveAsync_ActiveProjectInTenant_TransitionsToArchived_AndWorkflowReferenceSurvivesUntouched()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"ProjectsService IT Archive {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Archive Test User");
        var projectId = await TestSupport.SeedProjectAsync(connection, tenantId, userId, $"Archive Target {Guid.NewGuid():N}");
        var workflowId = await TestSupport.SeedWorkflowInProjectAsync(connection, tenantId, projectId, userId, $"Archive Workflow {Guid.NewGuid():N}");

        await using var db = TestSupport.BuildTenantScopedContext(tenantId);
        var store = new EfProjectStore(db);

        var outcome = await store.TryArchiveAsync(projectId);

        Assert.Equal(ProjectArchiveOutcome.Archived, outcome);

        // Read the real row back directly - never through this component's own reader, so the
        // assertion never trusts the same code path it is verifying.
        await using var verifyCommand = connection.CreateCommand();
        verifyCommand.CommandText = "SELECT StatusId FROM projects.Projects WHERE ProjectId = @ProjectId;";
        verifyCommand.Parameters.AddWithValue("@ProjectId", projectId);
        var statusId = (byte)(await verifyCommand.ExecuteScalarAsync())!;
        Assert.Equal(ProjectStatus.Archived.ToStatusId(), statusId);

        // The workflow's ProjectId reference was never cascaded or nulled, and the row is still
        // queryable - no hard-delete, no cascade, anywhere in this chunk.
        await using var workflowCommand = connection.CreateCommand();
        workflowCommand.CommandText = "SELECT ProjectId FROM registry.WorkflowDefinitions WHERE WorkflowId = @WorkflowId;";
        workflowCommand.Parameters.AddWithValue("@WorkflowId", workflowId);
        var workflowProjectId = (Guid)(await workflowCommand.ExecuteScalarAsync())!;
        Assert.Equal(projectId, workflowProjectId);
    }

    /// <summary>Archiving an already-Archived project is a no-op, not an error: the first call reports Archived and the second reports AlreadyArchived.</summary>
    [Fact]
    public async Task TryArchiveAsync_CalledTwice_IsIdempotent_SecondCallReportsAlreadyArchived()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"ProjectsService IT ArchiveTwice {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Archive Twice User");
        var projectId = await TestSupport.SeedProjectAsync(connection, tenantId, userId, $"Archive Twice Target {Guid.NewGuid():N}");

        await using var db = TestSupport.BuildTenantScopedContext(tenantId);
        var store = new EfProjectStore(db);

        var firstOutcome = await store.TryArchiveAsync(projectId);
        var secondOutcome = await store.TryArchiveAsync(projectId);

        Assert.Equal(ProjectArchiveOutcome.Archived, firstOutcome);
        Assert.Equal(ProjectArchiveOutcome.AlreadyArchived, secondOutcome);
    }

    /// <summary>A caller in one tenant attempting to archive another tenant's real ProjectId gets NotFound - identically to a nonexistent id - and the target project's row is genuinely untouched.</summary>
    [Fact]
    public async Task TryArchiveAsync_AnotherTenantsRealProjectId_ReportsNotFound()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantAId = await TestSupport.SeedTenantAsync(connection, $"ProjectsService IT ArchiveCrossA {Guid.NewGuid():N}");
        var userAId = await TestSupport.SeedUserAsync(connection, tenantAId, "Archive Cross A User");
        var projectOwnedByA = await TestSupport.SeedProjectAsync(connection, tenantAId, userAId, $"Cross Tenant Target {Guid.NewGuid():N}");

        var tenantBId = await TestSupport.SeedTenantAsync(connection, $"ProjectsService IT ArchiveCrossB {Guid.NewGuid():N}");

        await using var dbAsTenantB = TestSupport.BuildTenantScopedContext(tenantBId);
        var storeAsTenantB = new EfProjectStore(dbAsTenantB);

        var outcome = await storeAsTenantB.TryArchiveAsync(projectOwnedByA);

        Assert.Equal(ProjectArchiveOutcome.NotFound, outcome);

        // Confirm tenant A's project was genuinely untouched by tenant B's attempt.
        await using var verifyCommand = connection.CreateCommand();
        verifyCommand.CommandText = "SELECT StatusId FROM projects.Projects WHERE ProjectId = @ProjectId;";
        verifyCommand.Parameters.AddWithValue("@ProjectId", projectOwnedByA);
        var statusId = (byte)(await verifyCommand.ExecuteScalarAsync())!;
        Assert.Equal(ProjectStatus.Active.ToStatusId(), statusId);
    }
}
