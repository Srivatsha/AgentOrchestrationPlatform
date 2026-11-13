// File: ProjectUpdateIntegrationTests.cs
// Added 2026-11-01 (Edit Project UX gap). Real-database proof of EfProjectStore.UpdateAsync,
// composed over the real ProjectService.UpdateAsync - mirroring ProjectCreationIntegrationTests.cs's
// own precedent for proving the UNIQUE constraint collision is a genuine database-level rejection,
// never a client-side pre-check, plus the projects.manage authorization gate real end to end.

namespace AgentPlatform.ProjectsService.Tests.Integration;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.ProjectsService.Application.Services;
using AgentPlatform.ProjectsService.Domain.Exceptions;
using AgentPlatform.ProjectsService.Infrastructure.Persistence;
using AgentPlatform.ProjectsService.Tests.Fakes;

using Xunit;

/// <summary>Real-database proof of the <see cref="EfProjectStore"/> update (rename) path. See this file's header.</summary>
public sealed class ProjectUpdateIntegrationTests
{
    /// <summary>A successful UpdateAsync, composed over the real EfProjectStore, persists the new Name/Description to a real row - read back directly via a direct ADO command, never through this component's own reader.</summary>
    [Fact]
    public async Task UpdateAsync_ComposedOverRealEfProjectStore_PersistsNewNameAndDescription_ReadableDirectlyViaAdo()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"ProjectsService IT Update {Guid.NewGuid():N}");
        var callerId = await TestSupport.SeedUserAsync(connection, tenantId, "Update Test Caller");
        var projectId = await TestSupport.SeedProjectAsync(connection, tenantId, callerId, $"Original Name {Guid.NewGuid():N}");
        var newName = $"Renamed Target {Guid.NewGuid():N}";

        await using var db = TestSupport.BuildTenantScopedContext(tenantId);
        var service = new ProjectService(
            new EfProjectStore(db),
            new FakePermissionChecker { GrantAll = true },
            TestSupport.AccessPolicy(grantAll: true),
            new FixedTenantContextAccessor(tenantId),
            new FixedCallerContextAccessor(callerId),
            TimeProvider.System,
            NullLogger<ProjectService>.Instance);

        await service.UpdateAsync(projectId, newName, "A real updated description");

        await using var verifyCommand = connection.CreateCommand();
        verifyCommand.CommandText = "SELECT Name, Description FROM projects.Projects WHERE ProjectId = @ProjectId;";
        verifyCommand.Parameters.AddWithValue("@ProjectId", projectId);
        await using var reader = await verifyCommand.ExecuteReaderAsync();

        Assert.True(await reader.ReadAsync());
        Assert.Equal(newName, reader.GetString(0));
        Assert.Equal("A real updated description", reader.GetString(1));
    }

    /// <summary>Renaming a project to a name already taken by a DIFFERENT project in the same tenant genuinely raises ProjectNameAlreadyExistsException from the real UQ_Projects_Tenant_Name constraint, not a pre-check - and the target project's own row is left untouched.</summary>
    [Fact]
    public async Task UpdateAsync_RenameToNameAlreadyTakenInSameTenant_ThrowsProjectNameAlreadyExistsException_FromTheRealUniqueConstraint()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"ProjectsService IT UpdateDup {Guid.NewGuid():N}");
        var callerId = await TestSupport.SeedUserAsync(connection, tenantId, "Update Dup Caller");
        var takenName = $"Already Taken {Guid.NewGuid():N}";
        await TestSupport.SeedProjectAsync(connection, tenantId, callerId, takenName);
        var originalName = $"Target Before Rename {Guid.NewGuid():N}";
        var targetProjectId = await TestSupport.SeedProjectAsync(connection, tenantId, callerId, originalName);

        await using var db = TestSupport.BuildTenantScopedContext(tenantId);
        var service = new ProjectService(
            new EfProjectStore(db),
            new FakePermissionChecker { GrantAll = true },
            TestSupport.AccessPolicy(grantAll: true),
            new FixedTenantContextAccessor(tenantId),
            new FixedCallerContextAccessor(callerId),
            TimeProvider.System,
            NullLogger<ProjectService>.Instance);

        var ex = await Assert.ThrowsAsync<ProjectNameAlreadyExistsException>(
            () => service.UpdateAsync(targetProjectId, takenName, "Should never apply"));

        Assert.Equal(tenantId, ex.TenantId);
        Assert.Equal(takenName, ex.Name);

        await using var verifyCommand = connection.CreateCommand();
        verifyCommand.CommandText = "SELECT Name FROM projects.Projects WHERE ProjectId = @ProjectId;";
        verifyCommand.Parameters.AddWithValue("@ProjectId", targetProjectId);
        var nameAfterFailedRename = (string)(await verifyCommand.ExecuteScalarAsync())!;
        Assert.Equal(originalName, nameAfterFailedRename);
    }

    /// <summary>Post-completion escalation E1's gate applies to UpdateAsync too: a caller lacking projects.manage is rejected before the real store/database is ever touched, and the project's row is left genuinely untouched.</summary>
    [Fact]
    public async Task UpdateAsync_CallerLacksProjectsManage_ThrowsProjectAuthorizationException_AndNeverTouchesTheRealRow()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"ProjectsService IT UpdateAuth {Guid.NewGuid():N}");
        var ownerId = await TestSupport.SeedUserAsync(connection, tenantId, "Update Auth Owner");
        var originalName = $"Unauthorized Target {Guid.NewGuid():N}";
        var projectId = await TestSupport.SeedProjectAsync(connection, tenantId, ownerId, originalName);
        var nonManagerId = await TestSupport.SeedUserAsync(connection, tenantId, "Update Auth Non-Manager");

        await using var db = TestSupport.BuildTenantScopedContext(tenantId);
        var service = new ProjectService(
            new EfProjectStore(db),
            new FakePermissionChecker { GrantAll = false },
            TestSupport.AccessPolicy(grantAll: false),
            new FixedTenantContextAccessor(tenantId),
            new FixedCallerContextAccessor(nonManagerId),
            TimeProvider.System,
            NullLogger<ProjectService>.Instance);

        await Assert.ThrowsAsync<ProjectAuthorizationException>(
            () => service.UpdateAsync(projectId, "Should Never Apply", null));

        await using var verifyCommand = connection.CreateCommand();
        verifyCommand.CommandText = "SELECT Name FROM projects.Projects WHERE ProjectId = @ProjectId;";
        verifyCommand.Parameters.AddWithValue("@ProjectId", projectId);
        var nameAfterDeniedAttempt = (string)(await verifyCommand.ExecuteScalarAsync())!;
        Assert.Equal(originalName, nameAfterDeniedAttempt);
    }
}
