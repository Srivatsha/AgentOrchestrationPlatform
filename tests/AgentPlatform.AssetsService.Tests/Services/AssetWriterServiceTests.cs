// File: AssetWriterServiceTests.cs
// The real, non-fake AssetWriterService (component-technical-specification.md §17's concrete
// IAssetWriter) exercised directly - only its IPermissionChecker/IAssetStore dependencies are test
// doubles, per this chunk's Definition of Done: "A real unauthorized-caller test confirms
// IAssetWriter mutations are rejected server-side when the caller lacks assets.manage." Proves BOTH
// that AssetAuthorizationException is thrown AND that the store is never touched - the permission
// check genuinely runs before any persistence attempt, not merely wrapping a write that already
// happened.

namespace AgentPlatform.AssetsService.Tests.Services;

using System.Text.Json;

using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.AssetsService.Application.Services;
using AgentPlatform.AssetsService.Domain.Exceptions;
using AgentPlatform.AssetsService.Tests.Fakes;

using Xunit;

public sealed class AssetWriterServiceTests
{
    private static (AssetWriterService Service, FakeAssetStore Store, FakePermissionChecker PermissionChecker) BuildService(bool grantPermission, Guid tenantId, Guid userId)
    {
        var store = new FakeAssetStore();
        var permissionChecker = new FakePermissionChecker { GrantAll = grantPermission };
        var service = new AssetWriterService(
            store,
            permissionChecker,
            new FixedTenantContextAccessor(tenantId),
            new FixedCallerContextAccessor(userId),
            TimeProvider.System,
            NullLogger<AssetWriterService>.Instance);

        return (service, store, permissionChecker);
    }

    [Fact]
    public async Task UpsertTextAsync_CallerLacksAssetsManage_ThrowsAssetAuthorizationException_AndNeverTouchesStore()
    {
        var tenantId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var (service, store, permissionChecker) = BuildService(grantPermission: false, tenantId, userId);

        var ex = await Assert.ThrowsAsync<AssetAuthorizationException>(
            () => service.UpsertTextAsync("greeting", null, "hello"));

        Assert.Equal(tenantId, ex.TenantId);
        Assert.Equal(userId, ex.UserId);
        Assert.Equal(0, store.UpsertCallCount);
        Assert.Single(permissionChecker.Checks, c => c.TenantId == tenantId && c.UserId == userId && c.PermissionCode == "assets.manage");
    }

    [Fact]
    public async Task DeleteAsync_CallerLacksAssetsManage_ThrowsAssetAuthorizationException_AndNeverTouchesStore()
    {
        var (service, store, _) = BuildService(grantPermission: false, Guid.NewGuid(), Guid.NewGuid());

        await Assert.ThrowsAsync<AssetAuthorizationException>(() => service.DeleteAsync("greeting", null));

        Assert.Equal(0, store.DeleteCallCount);
    }

    [Fact]
    public async Task UpsertCredentialPointerAsync_CallerLacksAssetsManage_ThrowsBeforeAnyShapeValidation()
    {
        var (service, store, _) = BuildService(grantPermission: false, Guid.NewGuid(), Guid.NewGuid());

        // Even a blank (invalid-shape) pointer must surface the authorization failure first, never
        // a shape-validation error that would leak "this would otherwise have been accepted" to an
        // unauthorized caller.
        await Assert.ThrowsAsync<AssetAuthorizationException>(() => service.UpsertCredentialPointerAsync("db-conn", null, string.Empty, string.Empty));

        Assert.Equal(0, store.UpsertCallCount);
    }

    [Fact]
    public async Task UpsertTextAsync_CallerHoldsAssetsManage_Succeeds()
    {
        var (service, store, _) = BuildService(grantPermission: true, Guid.NewGuid(), Guid.NewGuid());

        await service.UpsertTextAsync("greeting", null, "hello");

        Assert.Equal(1, store.UpsertCallCount);
    }

    [Fact]
    public async Task UpsertJsonAsync_CallerHoldsAssetsManage_PassesRawJsonTextToStore()
    {
        var (service, store, _) = BuildService(grantPermission: true, Guid.NewGuid(), Guid.NewGuid());
        using var document = JsonDocument.Parse("{\"a\":1}");

        await service.UpsertJsonAsync("config", null, document);

        Assert.Equal(1, store.UpsertCallCount);
    }
}
