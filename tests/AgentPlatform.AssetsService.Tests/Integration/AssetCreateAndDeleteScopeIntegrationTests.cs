// File: AssetCreateAndDeleteScopeIntegrationTests.cs
// Added 2026-11-07 (build-console-module-fixes, G11 and G12). Real-database proofs against the real
// EfAssetStore and AssetWriterService over the migrated assets.Assets table (never a fake):
//  - create-only never overwrites: a second create at the same (tenant, project, name) throws
//    AssetAlreadyExistsException and leaves the first value in place, at project and tenant level;
//  - the no-overwrite decision is atomic: parallel creates of one name yield exactly one winner,
//    all others AssetAlreadyExistsException (decided by UQ_Assets_Tenant_Project_Name, not a read);
//  - upsert (the Edit path) still replaces the value;
//  - scope delete: deleting a project-scoped asset by its own projectId cannot touch a same-named
//    tenant default, and deleting the tenant default cannot touch the project row.

namespace AgentPlatform.AssetsService.Tests.Integration;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.AssetsService.Application.Services;
using AgentPlatform.AssetsService.Domain.Exceptions;
using AgentPlatform.AssetsService.Infrastructure.Persistence;
using AgentPlatform.AssetsService.Tests.Fakes;

using Xunit;

public sealed class AssetCreateAndDeleteScopeIntegrationTests : IAsyncLifetime
{
    private TestTenantHold _hold = null!;

    /// <summary>Takes the exclusive hold on the Test Settings tenant and the Test Isolation tenant (the other tenant) for this test (strips persona grants, purges leftovers).</summary>
    /// <returns>A task that completes when the locks are held.</returns>
    public async Task InitializeAsync() => _hold = await TestTenantHold.AcquireAsync(withOther: true);

    /// <summary>Releases the hold: purges the workflow, run, approval and asset rows this test made and lets the lock reset restore the fixed state.</summary>
    /// <returns>A task that completes when the locks are released.</returns>
    public async Task DisposeAsync() => await _hold.DisposeAsync();

    /// <summary>Builds the real writer over a real EfAssetStore for one tenant; permission and project checks are fakes that allow.</summary>
    private static AssetWriterService BuildWriter(Guid tenantId)
    {
        var db = TestSupport.BuildTenantScopedContext(tenantId);
        return new AssetWriterService(
            new EfAssetStore(db),
            new FakePermissionChecker { GrantAll = true },
            new FakeProjectValidator { Exists = true },
            new FixedTenantContextAccessor(tenantId),
            new FixedCallerContextAccessor(Guid.NewGuid()),
            TimeProvider.System,
            NullLogger<AssetWriterService>.Instance);
    }

    /// <summary>Reads the stored text of one row straight from SQL, or null when no row exists.</summary>
    private static async Task<string?> ReadTextAsync(SqlConnection connection, Guid tenantId, Guid? projectId, string name)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT TextValue FROM assets.Assets WHERE TenantId = @T AND Name = @N AND ((ProjectId IS NULL AND @P IS NULL) OR ProjectId = @P);";
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@N", name);
        command.Parameters.AddWithValue("@P", (object?)projectId ?? DBNull.Value);
        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? null : (string)result;
    }

    /// <summary>Seeds a tenant, a user and a project, returning an open connection the caller disposes.</summary>
    private static async Task<(SqlConnection Connection, Guid TenantId, Guid ProjectId)> SeedAsync(string label)
    {
        var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var tenantId = await TestSupport.SeedTenantAsync(connection, $"AssetsService IT {label} {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Tenant User");
        var projectId = await TestSupport.SeedProjectAsync(connection, tenantId, userId, $"Project {Guid.NewGuid():N}");
        return (connection, tenantId, projectId);
    }

    /// <summary>A second create at a project scope is refused and keeps the first value.</summary>
    [Fact]
    public async Task CreateTextAsync_ProjectScopeNameTaken_ThrowsAlreadyExistsAndKeepsFirstValue()
    {
        var (connection, tenantId, projectId) = await SeedAsync("CreateProject");
        await using var conn = connection;

        await BuildWriter(tenantId).CreateTextAsync("greeting", projectId, "first");
        await Assert.ThrowsAsync<AssetAlreadyExistsException>(() => BuildWriter(tenantId).CreateTextAsync("greeting", projectId, "second"));

        Assert.Equal("first", await ReadTextAsync(connection, tenantId, projectId, "greeting"));
    }

    /// <summary>The tenant level (null project) is covered by the same unique constraint.</summary>
    [Fact]
    public async Task CreateTextAsync_TenantLevelNameTaken_ThrowsAlreadyExistsAndKeepsFirstValue()
    {
        var (connection, tenantId, _) = await SeedAsync("CreateTenant");
        await using var conn = connection;

        await BuildWriter(tenantId).CreateTextAsync("greeting", null, "first");
        await Assert.ThrowsAsync<AssetAlreadyExistsException>(() => BuildWriter(tenantId).CreateTextAsync("greeting", null, "second"));

        Assert.Equal("first", await ReadTextAsync(connection, tenantId, null, "greeting"));
    }

    /// <summary>The same name at a different scope is not a conflict.</summary>
    [Fact]
    public async Task CreateTextAsync_SameNameAtOtherScope_Succeeds()
    {
        var (connection, tenantId, projectId) = await SeedAsync("CreateOtherScope");
        await using var conn = connection;

        await BuildWriter(tenantId).CreateTextAsync("greeting", null, "tenant");
        await BuildWriter(tenantId).CreateTextAsync("greeting", projectId, "project");

        Assert.Equal("tenant", await ReadTextAsync(connection, tenantId, null, "greeting"));
        Assert.Equal("project", await ReadTextAsync(connection, tenantId, projectId, "greeting"));
    }

    /// <summary>Parallel creates of one name: exactly one wins, the rest are AssetAlreadyExists, never an overwrite.</summary>
    [Fact]
    public async Task CreateTextAsync_ParallelCreatesOfOneName_ExactlyOneWins()
    {
        var (connection, tenantId, projectId) = await SeedAsync("CreateRace");
        await using var conn = connection;

        var attempts = Enumerable.Range(0, 8).Select(async i =>
        {
            try
            {
                await BuildWriter(tenantId).CreateTextAsync("raced", projectId, $"v{i}");
                return true;
            }
            catch (AssetAlreadyExistsException)
            {
                return false;
            }
        });
        var results = await Task.WhenAll(attempts);

        Assert.Equal(1, results.Count(won => won));
        Assert.NotNull(await ReadTextAsync(connection, tenantId, projectId, "raced"));
    }

    /// <summary>The Edit path (upsert) still replaces an existing value.</summary>
    [Fact]
    public async Task UpsertTextAsync_ExistingRow_ReplacesValue()
    {
        var (connection, tenantId, projectId) = await SeedAsync("Upsert");
        await using var conn = connection;

        await BuildWriter(tenantId).CreateTextAsync("greeting", projectId, "first");
        await BuildWriter(tenantId).UpsertTextAsync("greeting", projectId, "edited");

        Assert.Equal("edited", await ReadTextAsync(connection, tenantId, projectId, "greeting"));
    }

    /// <summary>Deleting a project asset with its own projectId never touches the same-named tenant default.</summary>
    [Fact]
    public async Task DeleteAsync_ProjectScopedRow_DoesNotTouchSameNamedTenantDefault()
    {
        var (connection, tenantId, projectId) = await SeedAsync("DeleteProject");
        await using var conn = connection;
        await TestSupport.SeedTextAssetAsync(connection, tenantId, null, "greeting", "tenant-default");
        await TestSupport.SeedTextAssetAsync(connection, tenantId, projectId, "greeting", "project-override");

        await BuildWriter(tenantId).DeleteAsync("greeting", projectId);

        Assert.Null(await ReadTextAsync(connection, tenantId, projectId, "greeting"));
        Assert.Equal("tenant-default", await ReadTextAsync(connection, tenantId, null, "greeting"));
    }

    /// <summary>Deleting the tenant default (null project) never touches the project row.</summary>
    [Fact]
    public async Task DeleteAsync_TenantDefault_DoesNotTouchSameNamedProjectRow()
    {
        var (connection, tenantId, projectId) = await SeedAsync("DeleteTenant");
        await using var conn = connection;
        await TestSupport.SeedTextAssetAsync(connection, tenantId, null, "greeting", "tenant-default");
        await TestSupport.SeedTextAssetAsync(connection, tenantId, projectId, "greeting", "project-override");

        await BuildWriter(tenantId).DeleteAsync("greeting", null);

        Assert.Null(await ReadTextAsync(connection, tenantId, null, "greeting"));
        Assert.Equal("project-override", await ReadTextAsync(connection, tenantId, projectId, "greeting"));
    }
}
