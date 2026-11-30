// File: ProjectCreationIntegrationTests.cs
// Real-database proof of EfProjectStore.InsertAsync (post-completion review #1, R1) - until now every
// test reference to IProjectStore.InsertAsync was FakeProjectStore, so the real EF insert path to
// projects.Projects, including the TenantId value converter and the SqlException 2627/2601 ->
// ProjectNameAlreadyExistsException translation (see EfProjectStore.cs's header), had never run
// against SQL Server. Both tests here exercise that path through the real, public
// ProjectService.CreateAsync composed over the real EfProjectStore, rather than calling the store
// directly, so the ambient-CreatedBy path is also proven against the real tenancy.Users FK.

namespace AgentPlatform.ProjectsService.Tests.Integration;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.ProjectsService.Application.Services;
using AgentPlatform.ProjectsService.Domain.Enums;
using AgentPlatform.ProjectsService.Domain.Exceptions;
using AgentPlatform.ProjectsService.Infrastructure.Persistence;
using AgentPlatform.ProjectsService.Tests.Fakes;

using Xunit;

/// <summary>Real-database proof of the <see cref="EfProjectStore"/> insert path. See this file's header.</summary>
public sealed class ProjectCreationIntegrationTests
{
    /// <summary>A successful CreateAsync, composed over the real EfProjectStore, persists a real row readable back via a direct ADO command (never through this component's own reader), with every field - TenantId/Name/Description/StatusId=Active/CreatedBy/CreatedAt - matching what was requested.</summary>
    [Fact]
    public async Task CreateAsync_ComposedOverRealEfProjectStore_PersistsARealRow_ReadableDirectlyViaAdo()
    {
        await using var rows = await TestSupport.OpenRowsAsync();
        var connection = rows.Connection;

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"ProjectsService IT Create {Guid.NewGuid():N}");
        var callerId = await TestSupport.SeedUserAsync(connection, tenantId, "Create Test Caller");
        var projectName = $"Real Insert Target {Guid.NewGuid():N}";
        var beforeCreate = DateTime.UtcNow.AddSeconds(-5);

        await using var db = TestSupport.BuildTenantScopedContext(tenantId);
        var store = new EfProjectStore(db);
        var service = new ProjectService(
            store,
            new FakePermissionChecker { GrantAll = true },
            TestSupport.AccessPolicy(grantAll: true),
            new FixedTenantContextAccessor(tenantId),
            new FixedCallerContextAccessor(callerId),
            TimeProvider.System,
            NullLogger<ProjectService>.Instance);

        var projectId = await service.CreateAsync(projectName, "A real description");
        TestSupport.TrackProject(connection, projectId);

        // Read the real row back directly - never through this component's own reader, so the
        // assertion never trusts the same code path it is verifying.
        await using var verifyCommand = connection.CreateCommand();
        verifyCommand.CommandText = "SELECT TenantId, Name, Description, StatusId, CreatedBy, CreatedAt FROM projects.Projects WHERE ProjectId = @ProjectId;";
        verifyCommand.Parameters.AddWithValue("@ProjectId", projectId);
        await using var reader = await verifyCommand.ExecuteReaderAsync();

        Assert.True(await reader.ReadAsync());
        Assert.Equal(tenantId, reader.GetGuid(0));
        Assert.Equal(projectName, reader.GetString(1));
        Assert.Equal("A real description", reader.GetString(2));
        Assert.Equal(ProjectStatus.Active.ToStatusId(), reader.GetByte(3));
        Assert.Equal(callerId, reader.GetGuid(4));
        Assert.True(reader.GetDateTime(5) >= beforeCreate, "CreatedAt should be a real, current timestamp.");
    }

    /// <summary>A second CreateAsync for the same (TenantId, Name) genuinely raises ProjectNameAlreadyExistsException from the real UQ_Projects_Tenant_Name constraint, not a pre-check - and only one row ends up persisted.</summary>
    [Fact]
    public async Task CreateAsync_DuplicateNameInSameTenant_ThrowsProjectNameAlreadyExistsException_FromTheRealUniqueConstraint()
    {
        await using var rows = await TestSupport.OpenRowsAsync();
        var connection = rows.Connection;

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"ProjectsService IT CreateDup {Guid.NewGuid():N}");
        var callerId = await TestSupport.SeedUserAsync(connection, tenantId, "Create Dup Caller");
        var projectName = $"Duplicate Target {Guid.NewGuid():N}";

        await using var dbFirst = TestSupport.BuildTenantScopedContext(tenantId);
        var serviceFirst = new ProjectService(
            new EfProjectStore(dbFirst),
            new FakePermissionChecker { GrantAll = true },
            TestSupport.AccessPolicy(grantAll: true),
            new FixedTenantContextAccessor(tenantId),
            new FixedCallerContextAccessor(callerId),
            TimeProvider.System,
            NullLogger<ProjectService>.Instance);
        TestSupport.TrackProject(connection, await serviceFirst.CreateAsync(projectName, "First"));

        // A second, independent DbContext/store/service - mirroring two separate requests, never
        // reusing the first insert's own change-tracked context.
        await using var dbSecond = TestSupport.BuildTenantScopedContext(tenantId);
        var serviceSecond = new ProjectService(
            new EfProjectStore(dbSecond),
            new FakePermissionChecker { GrantAll = true },
            TestSupport.AccessPolicy(grantAll: true),
            new FixedTenantContextAccessor(tenantId),
            new FixedCallerContextAccessor(callerId),
            TimeProvider.System,
            NullLogger<ProjectService>.Instance);

        var ex = await Assert.ThrowsAsync<ProjectNameAlreadyExistsException>(
            () => serviceSecond.CreateAsync(projectName, "Second"));

        Assert.Equal(tenantId, ex.TenantId);
        Assert.Equal(projectName, ex.Name);

        await using var countCommand = connection.CreateCommand();
        countCommand.CommandText = "SELECT COUNT(*) FROM projects.Projects WHERE TenantId = @TenantId AND Name = @Name;";
        countCommand.Parameters.AddWithValue("@TenantId", tenantId);
        countCommand.Parameters.AddWithValue("@Name", projectName);
        var rowCount = (int)(await countCommand.ExecuteScalarAsync())!;
        Assert.Equal(1, rowCount);
    }
}
