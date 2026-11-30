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
public sealed class AssetManagementReaderIntegrationTests : IAsyncLifetime
{
    private TestTenantHold _hold = null!;

    /// <summary>Takes the exclusive hold on the Test Settings tenant and the Test Isolation tenant (the other tenant) for this test (strips persona grants, purges leftovers).</summary>
    /// <returns>A task that completes when the locks are held.</returns>
    public async Task InitializeAsync() => _hold = await TestTenantHold.AcquireAsync(withOther: true);

    /// <summary>Releases the hold: purges the workflow, run, approval and asset rows this test made and lets the lock reset restore the fixed state.</summary>
    /// <returns>A task that completes when the locks are released.</returns>
    public async Task DisposeAsync() => await _hold.DisposeAsync();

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
        var otherTenantId = await TestSupport.SeedOtherTenantAsync(connection);
        await TestSupport.SeedTextAssetAsync(connection, tenantId, projectId, "Mine", "x");
        await TestSupport.SeedCredentialAssetAsync(connection, tenantId, null, "MyCred", "Database", "s");

        Assert.Empty(await BuildReader(otherTenantId).ListAssetsAsync());
        Assert.Empty(await BuildReader(otherTenantId).ListAssetsAsync(projectId));
        Assert.Equal(2, (await BuildReader(tenantId).ListAssetsAsync()).Count);
    }

    /// <summary>Query-level paging: page 2 of size 25 is 25 rows of the total, the access filter applies before the count, the size is capped at 100.</summary>
    /// <remarks>
    /// Steps:
    /// 1. Seed 150 assets in project A, 40 in project B and 10 tenant-wide, with spread-out UpdatedAt, in set-based statements.
    /// 2. A caller who may reach only project A: total 160 (A plus tenant-wide), page 2 is 25 rows, newest first and without overlap.
    /// 3. An unrestricted caller (null filter): total 200. The size 1000 is capped at 100 rows.
    /// 4. A project filter combined with the access filter: project B for the A-only caller is empty with total 0.
    /// </remarks>
    [Fact]
    public async Task ListAssetsPageAsync_Page2Size25_Returns25Rows_AccessFilterBeforeCount_CapsAt100()
    {
        var (connection, tenantId, userId, projectA) = await SeedAsync("Paging");
        await using var conn = connection;
        var projectB = await TestSupport.SeedProjectAsync(connection, tenantId, userId, $"Project B {Guid.NewGuid():N}");
        await SeedBulkAsync(connection, tenantId, projectA, 150, "a");
        await SeedBulkAsync(connection, tenantId, projectB, 40, "b");
        await SeedBulkAsync(connection, tenantId, null, 10, "t");
        var reader = BuildReader(tenantId);
        var onlyA = new[] { projectA };

        var page1 = await reader.ListAssetsPageAsync(null, false, onlyA, 1, 25);
        var page2 = await reader.ListAssetsPageAsync(null, false, onlyA, 2, 25);
        var unrestricted = await reader.ListAssetsPageAsync(null, false, null, 1, 1000);
        var wrongProject = await reader.ListAssetsPageAsync(projectB, false, onlyA, 1, 25);
        var sharedOnly = await reader.ListAssetsPageAsync(null, true, onlyA, 1, 25);

        Assert.Equal(25, page2.Items.Count);
        Assert.Equal(160, page2.TotalCount);
        Assert.Equal(160, page1.TotalCount);
        Assert.Empty(page1.Items.Select(a => (a.Name, a.ProjectId)).Intersect(page2.Items.Select(a => (a.Name, a.ProjectId))));
        Assert.True(page1.Items[^1].UpdatedAt >= page2.Items[0].UpdatedAt, "newest-updated first across pages");
        Assert.DoesNotContain(page1.Items.Concat(page2.Items), a => a.ProjectId == projectB);
        Assert.Equal(200, unrestricted.TotalCount);
        Assert.Equal(100, unrestricted.Items.Count);
        Assert.Empty(wrongProject.Items);
        Assert.Equal(0, wrongProject.TotalCount);
        Assert.Equal(10, sharedOnly.TotalCount);
        Assert.All(sharedOnly.Items, a => Assert.Null(a.ProjectId));
    }

    /// <summary>Inserts <paramref name="count"/> text assets in one set-based statement with spread-out UpdatedAt.</summary>
    private static async Task SeedBulkAsync(SqlConnection connection, Guid tenantId, Guid? projectId, int count, string prefix)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            INSERT INTO assets.Assets (AssetId, TenantId, ProjectId, Name, AssetTypeId, TextValue, CreatedAt, UpdatedAt)
            SELECT NEWID(), @T, @P, CONCAT(@Prefix, '-', n), 1, 'v', SYSUTCDATETIME(), DATEADD(second, -n, SYSUTCDATETIME())
            FROM (SELECT TOP (@Count) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n FROM sys.all_objects a CROSS JOIN sys.all_objects b) nums;";
        command.Parameters.AddWithValue("@T", tenantId);
        command.Parameters.AddWithValue("@P", (object?)projectId ?? DBNull.Value);
        command.Parameters.AddWithValue("@Prefix", prefix);
        command.Parameters.AddWithValue("@Count", count);
        await command.ExecuteNonQueryAsync();
    }
}
