// File: AssetOverrideIntegrationTests.cs
// The real-database proof for this chunk's own Definition of Done: "Override test: a project-level
// Text asset shadows a tenant-level one of the same name; a sibling project without its own
// override still reads the tenant-level value" and "Type-mismatch test." Uses the real
// EfAssetStore/AssetReaderService/AssetsDbContext stack against the real, DbUp-migrated
// assets.Assets table - never a fake or an EnsureCreated throwaway schema. Rows are seeded directly
// via SQL (TestSupport.SeedTextAssetAsync), bypassing this component's own writer, so these tests
// never trust the same code path they are verifying.

namespace AgentPlatform.AssetsService.Tests.Integration;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.AssetsService.Application.Services;
using AgentPlatform.AssetsService.Domain.Exceptions;
using AgentPlatform.AssetsService.Infrastructure.Persistence;
using AgentPlatform.AssetsService.Tests.Fakes;

using Xunit;

public sealed class AssetOverrideIntegrationTests : IAsyncLifetime
{
    private TestTenantHold _hold = null!;

    /// <summary>Takes the exclusive hold on the Test Settings tenant and the Test Isolation tenant (the other tenant) for this test (strips persona grants, purges leftovers).</summary>
    /// <returns>A task that completes when the locks are held.</returns>
    public async Task InitializeAsync() => _hold = await TestTenantHold.AcquireAsync(withOther: true);

    /// <summary>Releases the hold: purges the workflow, run, approval and asset rows this test made and lets the lock reset restore the fixed state.</summary>
    /// <returns>A task that completes when the locks are released.</returns>
    public async Task DisposeAsync() => await _hold.DisposeAsync();

    [Fact]
    public async Task GetTextAsync_ProjectLevelRowExists_ShadowsRealTenantLevelRow()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"AssetsService IT Override {Guid.NewGuid():N}");
        var userId = await TestSupport.SeedUserAsync(connection, tenantId, "Tenant User");
        var projectWithOverride = await TestSupport.SeedProjectAsync(connection, tenantId, userId, $"Project With Override {Guid.NewGuid():N}");
        var siblingProjectWithoutOverride = await TestSupport.SeedProjectAsync(connection, tenantId, userId, $"Sibling Project {Guid.NewGuid():N}");

        const string assetName = "greeting";
        await TestSupport.SeedTextAssetAsync(connection, tenantId, null, assetName, "tenant-default");
        await TestSupport.SeedTextAssetAsync(connection, tenantId, projectWithOverride, assetName, "project-override");

        await using var db = TestSupport.BuildTenantScopedContext(tenantId);
        var reader = BuildReader(db);

        var overriddenValue = await reader.GetTextAsync(assetName, projectWithOverride);
        var fallbackValue = await reader.GetTextAsync(assetName, siblingProjectWithoutOverride);
        var directTenantValue = await reader.GetTextAsync(assetName, null);

        Assert.Equal("project-override", overriddenValue);
        Assert.Equal("tenant-default", fallbackValue);
        Assert.Equal("tenant-default", directTenantValue);
    }

    [Fact]
    public async Task GetTextAsync_NeitherScopeHasARow_ThrowsAssetNotFoundException()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"AssetsService IT NotFound {Guid.NewGuid():N}");

        await using var db = TestSupport.BuildTenantScopedContext(tenantId);
        var reader = BuildReader(db);

        await Assert.ThrowsAsync<AssetNotFoundException>(() => reader.GetTextAsync("never-created", Guid.NewGuid()));
    }

    [Fact]
    public async Task GetIntegerAsync_OnRealTextTypedRow_ThrowsAssetTypeMismatchException()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantId = await TestSupport.SeedTenantAsync(connection, $"AssetsService IT TypeMismatch {Guid.NewGuid():N}");
        await TestSupport.SeedTextAssetAsync(connection, tenantId, null, "greeting", "hello");

        await using var db = TestSupport.BuildTenantScopedContext(tenantId);
        var reader = BuildReader(db);

        var ex = await Assert.ThrowsAsync<AssetTypeMismatchException>(() => reader.GetIntegerAsync("greeting", null));

        Assert.Equal(Domain.Enums.AssetType.Text, ex.StoredType);
        Assert.Equal(Domain.Enums.AssetType.Integer, ex.RequestedType);
    }

    [Fact]
    public async Task GetTextAsync_AnotherTenantsRealAsset_IsNeverVisible_IndistinguishableFromNonexistent()
    {
        await using var connection = new SqlConnection(TestSupport.ConnectionString);
        await connection.OpenAsync();

        var tenantAId = await TestSupport.SeedTenantAsync(connection, $"AssetsService IT Isolation A {Guid.NewGuid():N}");
        await TestSupport.SeedTextAssetAsync(connection, tenantAId, null, "shared-name", "tenant-a-secret-ish-value");

        var tenantBId = await TestSupport.SeedOtherTenantAsync(connection);

        await using var dbAsTenantB = TestSupport.BuildTenantScopedContext(tenantBId);
        var readerAsTenantB = BuildReader(dbAsTenantB);

        await Assert.ThrowsAsync<AssetNotFoundException>(() => readerAsTenantB.GetTextAsync("shared-name", null));
    }

    private static AssetReaderService BuildReader(AssetsDbContext db) =>
        new(new EfAssetStore(db), new FakeCredentialBrokerClient(), FixedTenantContextAccessorFor(db), NullLogger<AssetReaderService>.Instance);

    /// <summary>Reuses the same ambient tenant the real <see cref="AssetsDbContext"/> was built against, by reading it back off the context's own accessor - avoids constructing a second, independent accessor that could silently drift from the one baked into the context's query filter.</summary>
    private static AgentPlatform.MultiTenancy.Application.Interfaces.ITenantContextAccessor FixedTenantContextAccessorFor(AssetsDbContext db) =>
        db.TenantContextAccessor;
}
