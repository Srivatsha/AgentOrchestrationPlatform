// File: AssetReaderServiceTests.cs
// Fast, pure unit tests for the real, non-fake AssetReaderService's own lookup/dispatch logic
// (project-overrides-tenant order, AssetNotFoundException, and GetCredentialAsync's delegation to
// ICredentialBrokerClient) - only IAssetStore/ICredentialBrokerClient are test doubles. The real,
// against-a-real-database proof of the override behavior (and the real Broker proof for
// GetCredentialAsync) lives in Integration/ - see this chunk's own Definition of Done.

namespace AgentPlatform.AssetsService.Tests.Services;

using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.AssetsService.Application.Models;
using AgentPlatform.AssetsService.Application.Services;
using AgentPlatform.AssetsService.Domain.Entities;
using AgentPlatform.AssetsService.Domain.Enums;
using AgentPlatform.AssetsService.Domain.Exceptions;
using AgentPlatform.AssetsService.Domain.ValueObjects;
using AgentPlatform.AssetsService.Tests.Fakes;

using Xunit;

public sealed class AssetReaderServiceTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static (AssetReaderService Service, FakeAssetStore Store, FakeCredentialBrokerClient Broker) BuildService()
    {
        var store = new FakeAssetStore();
        var broker = new FakeCredentialBrokerClient();
        var service = new AssetReaderService(store, broker, new FixedTenantContextAccessor(TenantId), NullLogger<AssetReaderService>.Instance);
        return (service, store, broker);
    }

    [Fact]
    public async Task GetTextAsync_ProjectLevelRowExists_ShadowsTenantLevelRow()
    {
        var (service, store, _) = BuildService();
        var projectId = Guid.NewGuid();

        store.Rows[(projectId, "greeting")] = new Asset(AssetId.New(), TenantId, projectId, "greeting", AssetType.Text, "project-value", null, null, null, null, null, Now, Now);
        store.Rows[(null, "greeting")] = new Asset(AssetId.New(), TenantId, null, "greeting", AssetType.Text, "tenant-value", null, null, null, null, null, Now, Now);

        var result = await service.GetTextAsync("greeting", projectId);

        Assert.Equal("project-value", result);
    }

    [Fact]
    public async Task GetTextAsync_SiblingProjectWithNoOwnOverride_SeesTenantLevelValue()
    {
        var (service, store, _) = BuildService();
        var projectWithOverride = Guid.NewGuid();
        var siblingProjectWithoutOverride = Guid.NewGuid();

        store.Rows[(projectWithOverride, "greeting")] = new Asset(AssetId.New(), TenantId, projectWithOverride, "greeting", AssetType.Text, "project-value", null, null, null, null, null, Now, Now);
        store.Rows[(null, "greeting")] = new Asset(AssetId.New(), TenantId, null, "greeting", AssetType.Text, "tenant-value", null, null, null, null, null, Now, Now);

        var result = await service.GetTextAsync("greeting", siblingProjectWithoutOverride);

        Assert.Equal("tenant-value", result);
    }

    [Fact]
    public async Task GetTextAsync_NoProjectIdSupplied_ReadsTenantLevelDirectly()
    {
        var (service, store, _) = BuildService();
        store.Rows[(null, "greeting")] = new Asset(AssetId.New(), TenantId, null, "greeting", AssetType.Text, "tenant-value", null, null, null, null, null, Now, Now);

        var result = await service.GetTextAsync("greeting", null);

        Assert.Equal("tenant-value", result);
    }

    [Fact]
    public async Task GetTextAsync_NeitherScopeHasARow_ThrowsAssetNotFoundException()
    {
        var (service, _, _) = BuildService();

        var ex = await Assert.ThrowsAsync<AssetNotFoundException>(() => service.GetTextAsync("missing", Guid.NewGuid()));

        Assert.Equal(TenantId, ex.TenantId);
        Assert.Equal("missing", ex.Name);
    }

    [Fact]
    public async Task GetIntegerAsync_OnTextTypedAsset_ThrowsAssetTypeMismatchException()
    {
        var (service, store, _) = BuildService();
        store.NextFindResult = new Asset(AssetId.New(), TenantId, null, "greeting", AssetType.Text, "hello", null, null, null, null, null, Now, Now);

        var ex = await Assert.ThrowsAsync<AssetTypeMismatchException>(() => service.GetIntegerAsync("greeting", null));

        Assert.Equal(AssetType.Text, ex.StoredType);
        Assert.Equal(AssetType.Integer, ex.RequestedType);
    }

    [Fact]
    public async Task GetCredentialAsync_DelegatesToBroker_AndReturnsLeaseUnchanged()
    {
        var (service, store, broker) = BuildService();
        store.NextFindResult = new Asset(AssetId.New(), TenantId, null, "db-conn", AssetType.Credential, null, null, null, null, "sql-server", "connect", Now, Now);

        var runId = Guid.NewGuid();
        var expectedLease = new CredentialLease(Guid.NewGuid(), runId, new CredentialScope("sql-server", "connect"), "backend-lease-1", Now, Now.AddMinutes(15));
        broker.NextLease = expectedLease;

        var result = await service.GetCredentialAsync("db-conn", null, runId);

        Assert.Same(expectedLease, result);
        Assert.NotNull(broker.LastRequest);
        Assert.Equal(runId, broker.LastRequest!.RunId);
        Assert.Equal("sql-server", broker.LastRequest.Scope.TargetType);
        Assert.Equal("connect", broker.LastRequest.Scope.ScopeName);
        Assert.Null(broker.LastRequest.RequestedTtl);
    }

    [Fact]
    public async Task GetCredentialAsync_BrokerDenies_PropagatesCredentialCheckoutDeniedException()
    {
        var (service, store, broker) = BuildService();
        store.NextFindResult = new Asset(AssetId.New(), TenantId, null, "db-conn", AssetType.Credential, null, null, null, null, "sql-server", "connect", Now, Now);
        broker.Deny = true;

        await Assert.ThrowsAsync<CredentialCheckoutDeniedException>(() => service.GetCredentialAsync("db-conn", null, Guid.NewGuid()));
    }
}
