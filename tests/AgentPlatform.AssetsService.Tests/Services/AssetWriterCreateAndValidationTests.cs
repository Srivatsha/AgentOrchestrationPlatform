// File: AssetWriterCreateAndValidationTests.cs
// Added 2026-11-07 (build-console-module-fixes, G11 and G14). Unit proofs over the real
// AssetWriterService with fake store/permission/validator: Create* sends createOnly=true and Upsert*
// sends false; a blank name and blank credential parts throw AssetInvalidInputException (HTTP 400)
// rather than an unmapped ArgumentException; permission is still checked first on the create path.
// The atomic no-overwrite and scope-delete proofs live in the real-database Integration tests.

namespace AgentPlatform.AssetsService.Tests.Services;

using Microsoft.Extensions.Logging.Abstractions;

using AgentPlatform.AssetsService.Application.Services;
using AgentPlatform.AssetsService.Domain.Exceptions;
using AgentPlatform.AssetsService.Tests.Fakes;

using Xunit;

public sealed class AssetWriterCreateAndValidationTests
{
    /// <summary>Builds a writer over fakes; the permission fake grants everything unless told otherwise.</summary>
    private static (AssetWriterService Service, FakeAssetStore Store) Build(bool grant = true)
    {
        var store = new FakeAssetStore();
        var service = new AssetWriterService(
            store,
            new FakePermissionChecker { GrantAll = grant },
            new FakeProjectValidator { Exists = true },
            new FixedTenantContextAccessor(Guid.NewGuid()),
            new FixedCallerContextAccessor(Guid.NewGuid()),
            TimeProvider.System,
            NullLogger<AssetWriterService>.Instance);
        return (service, store);
    }

    /// <summary>Create sends the create-only flag; upsert does not.</summary>
    [Fact]
    public async Task CreateTextAsync_SendsCreateOnlyTrue_UpsertSendsFalse()
    {
        var (service, store) = Build();

        await service.CreateTextAsync("n", null, "v");
        Assert.True(store.LastCreateOnly);

        await service.UpsertTextAsync("n", null, "v");
        Assert.False(store.LastCreateOnly);
    }

    /// <summary>An unauthorized caller is refused on the create path too, before the store is touched.</summary>
    [Fact]
    public async Task CreateIntegerAsync_WithoutPermission_ThrowsAuthorizationAndNeverTouchesStore()
    {
        var (service, store) = Build(grant: false);

        await Assert.ThrowsAsync<AssetAuthorizationException>(() => service.CreateIntegerAsync("n", null, 1));
        Assert.Equal(0, store.UpsertCallCount);
    }

    /// <summary>Blank or whitespace names are invalid input on every write.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Writes_BlankName_ThrowAssetInvalidInput(string name)
    {
        var (service, store) = Build();

        await Assert.ThrowsAsync<AssetInvalidInputException>(() => service.UpsertTextAsync(name, null, "v"));
        await Assert.ThrowsAsync<AssetInvalidInputException>(() => service.CreateBoolAsync(name, null, true));
        Assert.Equal(0, store.UpsertCallCount);
    }

    /// <summary>Blank credential target or scope is invalid input, not an unmapped ArgumentException.</summary>
    [Theory]
    [InlineData("", "scope")]
    [InlineData("Database", "")]
    [InlineData("  ", "  ")]
    public async Task CredentialWrites_BlankParts_ThrowAssetInvalidInput(string targetType, string scopeName)
    {
        var (service, store) = Build();

        await Assert.ThrowsAsync<AssetInvalidInputException>(() => service.UpsertCredentialPointerAsync("c", null, targetType, scopeName));
        await Assert.ThrowsAsync<AssetInvalidInputException>(() => service.CreateCredentialPointerAsync("c", null, targetType, scopeName));
        Assert.Equal(0, store.UpsertCallCount);
    }
}
