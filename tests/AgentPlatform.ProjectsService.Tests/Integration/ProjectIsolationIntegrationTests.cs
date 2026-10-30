// File: ProjectIsolationIntegrationTests.cs
// THE security-critical proof for this chunk (security-agent is a mandatory additional reviewer
// for exactly this behavior): a genuine, real-database demonstration that
// EfProjectReader.FindAsync collapses "belongs to a different tenant" and "does not exist at all"
// into the identical result (null), per component-technical-specification.md §15's exact remarks.
// Uses the real EfProjectReader/ProjectsDbContext stack against the real, DbUp-migrated
// projects.Projects table - never a fake or an EnsureCreated throwaway schema.

namespace AgentPlatform.ProjectsService.Tests.Integration;

using Microsoft.Data.SqlClient;

using AgentPlatform.ProjectsService.Infrastructure.Persistence;

using Xunit;

/// <summary>Real-database proof that <see cref="EfProjectReader"/> collapses "belongs to a different tenant" and "does not exist at all" into the identical null result. See this file's header.</summary>
public sealed class ProjectIsolationIntegrationTests
{
    /// <summary>A tenant resolving its own real project id gets the full ProjectSummary back, with the expected ProjectId/TenantId.</summary>
    [Fact]
    public async Task FindAsync_TenantAOwnProject_ResolvesSuccessfully()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantAId = await TestSupport.SeedTenantAsync(connection, $"ProjectsService IT Isolation A {Guid.NewGuid():N}");
        var userAId = await TestSupport.SeedUserAsync(connection, tenantAId, "Tenant A User");
        var projectId = await TestSupport.SeedProjectAsync(connection, tenantAId, userAId, $"Tenant A Project {Guid.NewGuid():N}");

        await using var dbAsTenantA = TestSupport.BuildTenantScopedContext(tenantAId);
        var readerAsTenantA = new EfProjectReader(dbAsTenantA);

        var result = await readerAsTenantA.FindAsync(projectId);

        Assert.NotNull(result);
        Assert.Equal(projectId, result!.ProjectId);
        Assert.Equal(tenantAId, result.TenantId);
    }

    /// <summary>Tenant B probing tenant A's real ProjectId and tenant B probing a genuinely nonexistent ProjectId both return null - the two cases are structurally indistinguishable from the caller's point of view.</summary>
    [Fact]
    public async Task FindAsync_AnotherTenantsRealProjectId_ReturnsNull_IndistinguishableFromNonexistent()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantAId = await TestSupport.SeedTenantAsync(connection, $"ProjectsService IT Isolation A {Guid.NewGuid():N}");
        var userAId = await TestSupport.SeedUserAsync(connection, tenantAId, "Tenant A User");
        var realProjectIdOwnedByTenantA = await TestSupport.SeedProjectAsync(connection, tenantAId, userAId, $"Tenant A Project {Guid.NewGuid():N}");

        var tenantBId = await TestSupport.SeedTenantAsync(connection, $"ProjectsService IT Isolation B {Guid.NewGuid():N}");

        await using var dbAsTenantB = TestSupport.BuildTenantScopedContext(tenantBId);
        var readerAsTenantB = new EfProjectReader(dbAsTenantB);

        // Tenant B probing tenant A's REAL project id.
        var crossTenantResult = await readerAsTenantB.FindAsync(realProjectIdOwnedByTenantA);

        // Tenant B probing a GENUINELY nonexistent project id.
        var nonexistentResult = await readerAsTenantB.FindAsync(Guid.NewGuid());

        Assert.Null(crossTenantResult);
        Assert.Null(nonexistentResult);
    }

    /// <summary>A tenant's active-project listing includes its own projects and never includes another tenant's, even though both are seeded in the same shared database.</summary>
    [Fact]
    public async Task ListForTenantAsync_NeverReturnsAnotherTenantsProjects()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantAId = await TestSupport.SeedTenantAsync(connection, $"ProjectsService IT List A {Guid.NewGuid():N}");
        var userAId = await TestSupport.SeedUserAsync(connection, tenantAId, "Tenant A User");
        var tenantAProjectName = $"Tenant A Listed Project {Guid.NewGuid():N}";
        await TestSupport.SeedProjectAsync(connection, tenantAId, userAId, tenantAProjectName);

        var tenantBId = await TestSupport.SeedTenantAsync(connection, $"ProjectsService IT List B {Guid.NewGuid():N}");
        var userBId = await TestSupport.SeedUserAsync(connection, tenantBId, "Tenant B User");
        var tenantBProjectName = $"Tenant B Listed Project {Guid.NewGuid():N}";
        await TestSupport.SeedProjectAsync(connection, tenantBId, userBId, tenantBProjectName);

        await using var dbAsTenantA = TestSupport.BuildTenantScopedContext(tenantAId);
        var readerAsTenantA = new EfProjectReader(dbAsTenantA);

        var tenantAList = await readerAsTenantA.ListForTenantAsync();

        Assert.Contains(tenantAList, p => p.Name == tenantAProjectName);
        Assert.DoesNotContain(tenantAList, p => p.Name == tenantBProjectName);
    }
}
