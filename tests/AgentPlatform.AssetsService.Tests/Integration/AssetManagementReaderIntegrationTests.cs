// File: AssetManagementReaderIntegrationTests.cs
// Real-class, real-SQL-Server proof for EfAssetManagementReader (build-console-module-tests, gap G18).
// Rows are seeded directly with SQL so the assertions never trust the writer. Covers what
// AssetSecretIntegrationTests does not: every non-secret asset type's preview projection, the
// Credential pointer shape (never a value), the project filter, newest-first ordering, tenant
// isolation of the unfiltered and the project-filtered list, and an empty tenant. Secret Text
// withholding is already proven in AssetSecretIntegrationTests and is not repeated here.

namespace AgentPlatform.AssetsService.Tests.Integration;

using Microsoft.Data.SqlClient;

using AgentPlatform.AssetsService.Infrastructure.Persistence;

using Xunit;

/// <summary>EfAssetManagementReader list behaviour against the real database.</summary>
public sealed class AssetManagementReaderIntegrationTests
{
    private static EfAssetManagementReader BuildReader(Guid tenantId) => new(TestSupport.BuildTenantScopedContext(tenantId));

    /// <summary>Seeds a tenant, a user and a project; returns the open connection and ids.</summary>
    private static async Task<(SqlConnection Connection, Guid TenantId, Guid UserId, Guid ProjectId)> SeedAsync(string label)
    {
        var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();
        var tenantId = await TestSupport.SeedTenantAsync(connection, $"AssetsService IT reader {label} {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Reader User");
        var projectId = await TestSupport.SeedProjectAsync(connection, tenantId, userId, $"Project {Guid.NewGuid():N}");
        return (connection, tenantId, userId, projectId);
    }

    /// <summary>Inserts one non-Text asset row of the given type with an explicit UpdatedAt.</summary>
    private static async Task SeedTypedAsync(SqlConnection connection, Guid tenantId, Guid? projectId, string name, byte typeId, int? integer, bool? boolean, string? json, DateTime updatedAtUtc)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, IntegerValue, BoolValue, JsonValue, CreatedAt, UpdatedAt)
            VALUES (NEWID(), @T, @P, @N, @Type, @I, @B, @J, @U, @U);";
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@P", (object?)projectId ?? DBNull.Value);
        command.Parameters.AddWithValue("@N", name);
        command.Parameters.AddWithValue("@Type", typeId);
        command.Parameters.AddWithValue("@I", (object?)integer ?? DBNull.Value);
        command.Parameters.AddWithValue("@B", (object?)boolean ?? DBNull.Value);
        command.Parameters.AddWithValue("@J", (object?)json ?? DBNull.Value);
        command.Parameters.AddWithValue("@U", updatedAtUtc);
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Each type projects its own preview; a Credential shows only target type and scope name, never a value.</summary>
    [Fact]
    public async Task ListAssetsAsync_ProjectsEachTypesPreview_AndCredentialNeverCarriesAValue()
    {
        var (connection, tenantId, _, projectId) = await SeedAsync("Types");
        await using var conn = connection;
        var now = DateTime.UtcNow;
        await TestSupport.SeedTextAssetAsync(connection, tenantId, projectId, "Plain", "hello");
        await SeedTypedAsync(connection, tenantId, projectId, "Count", 2, 42, null, null, now);
        await SeedTypedAsync(connection, tenantId, projectId, "Flag", 3, null, true, null, now);
        await SeedTypedAsync(connection, tenantId, projectId, "Doc", 4, null, null, "{\"a\":1}", now);
        await TestSupport.SeedCredentialAssetAsync(connection, tenantId, projectId, "Cred", "Database", "orders-db");

        var list = await BuildReader(tenantId).ListAssetsAsync(projectId);

        Assert.Equal(5, list.Count);
        Assert.Equal("Text", list.Single(a => a.Name == "Plain").AssetTypeName);
        Assert.Equal("hello", list.Single(a => a.Name == "Plain").ValuePreview);
        Assert.Equal("42", list.Single(a => a.Name == "Count").ValuePreview);
        Assert.Equal("True", list.Single(a => a.Name == "Flag").ValuePreview);
        Assert.Equal("{\"a\":1}", list.Single(a => a.Name == "Doc").ValuePreview);
        Assert.All(list.Where(a => a.Name != "Cred"), a => Assert.Null(a.CredentialTargetType));

        var cred = list.Single(a => a.Name == "Cred");
        Assert.Equal("Credential", cred.AssetTypeName);
        Assert.Null(cred.ValuePreview);
        Assert.Equal("Database", cred.CredentialTargetType);
        Assert.Equal("orders-db", cred.CredentialScopeName);
        Assert.False(cred.ValueWithheld);
        Assert.All(list, a => Assert.Equal(projectId, a.ProjectId));
    }

    /// <summary>The project filter returns only that project's rows; the unfiltered list also includes tenant-level rows and other projects.</summary>
    [Fact]
    public async Task ListAssetsAsync_ProjectFilter_NarrowsTheList_AndUnfilteredReturnsAll()
    {
        var (connection, tenantId, userId, projectA) = await SeedAsync("Filter");
        await using var conn = connection;
        var projectB = await TestSupport.SeedProjectAsync(connection, tenantId, userId, $"Project B {Guid.NewGuid():N}");
        await TestSupport.SeedTextAssetAsync(connection, tenantId, projectA, "InA", "a");
        await TestSupport.SeedTextAssetAsync(connection, tenantId, projectB, "InB", "b");
        await TestSupport.SeedTextAssetAsync(connection, tenantId, null, "TenantLevel", "t");

        var reader = BuildReader(tenantId);
        var a = await reader.ListAssetsAsync(projectA);
        var all = await reader.ListAssetsAsync();
        var unknown = await reader.ListAssetsAsync(Guid.NewGuid());

        Assert.Equal(new[] { "InA" }, a.Select(x => x.Name).ToArray());
        Assert.Equal(new[] { "InA", "InB", "TenantLevel" }, all.Select(x => x.Name).OrderBy(n => n).ToArray());
        Assert.Empty(unknown);
    }

    /// <summary>Rows come back newest-updated first, with a UTC timestamp.</summary>
    [Fact]
    public async Task ListAssetsAsync_OrdersByUpdatedAtDescending()
    {
        var (connection, tenantId, _, projectId) = await SeedAsync("Order");
        await using var conn = connection;
        var t = DateTime.UtcNow.AddHours(-3);
        await SeedTypedAsync(connection, tenantId, projectId, "Oldest", 2, 1, null, null, t);
        await SeedTypedAsync(connection, tenantId, projectId, "Newest", 2, 3, null, null, t.AddHours(2));
        await SeedTypedAsync(connection, tenantId, projectId, "Middle", 2, 2, null, null, t.AddHours(1));

        var list = await BuildReader(tenantId).ListAssetsAsync(projectId);

        Assert.Equal(new[] { "Newest", "Middle", "Oldest" }, list.Select(a => a.Name).ToArray());
        Assert.Equal(TimeSpan.Zero, list[0].UpdatedAt.Offset);
    }

    /// <summary>Another tenant sees none of the rows, filtered by the first tenant's project id or not; a tenant with no assets gets an empty list.</summary>
    [Fact]
    public async Task ListAssetsAsync_IsTenantIsolated_AndEmptyTenantGetsEmptyList()
    {
        var (connection, tenantId, _, projectId) = await SeedAsync("Isolation");
        await using var conn = connection;
        var otherTenantId = await TestSupport.SeedTenantAsync(connection, $"AssetsService IT reader other {Guid.NewGuid():N}");
        await TestSupport.SeedTextAssetAsync(connection, tenantId, projectId, "Mine", "x");
        await TestSupport.SeedCredentialAssetAsync(connection, tenantId, null, "MyCred", "Database", "s");

        Assert.Empty(await BuildReader(otherTenantId).ListAssetsAsync());
        Assert.Empty(await BuildReader(otherTenantId).ListAssetsAsync(projectId));
        Assert.Equal(2, (await BuildReader(tenantId).ListAssetsAsync()).Count);
    }
}
