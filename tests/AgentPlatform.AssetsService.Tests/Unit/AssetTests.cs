// File: AssetTests.cs
// Pure unit tests for the Domain Asset entity - no database, no HTTP, no DI container. Proves the
// "exactly one slot populated" shape invariant and the "every typed getter throws the same
// AssetTypeMismatchException shape" LSP rule in isolation, per this chunk's Deliverables.

namespace AgentPlatform.AssetsService.Tests.Unit;

using System.Text.Json;

using AgentPlatform.AssetsService.Domain.Entities;
using AgentPlatform.AssetsService.Domain.Enums;
using AgentPlatform.AssetsService.Domain.Exceptions;
using AgentPlatform.AssetsService.Domain.ValueObjects;

using Xunit;

public sealed class AssetTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    [Fact]
    public void AsText_OnTextAsset_ReturnsValue()
    {
        var asset = new Asset(AssetId.New(), TenantId, null, "greeting", AssetType.Text, "hello", null, null, null, null, null, Now, Now);

        Assert.Equal("hello", asset.AsText());
    }

    [Fact]
    public void AsInteger_OnTextAsset_ThrowsAssetTypeMismatchException_NamingBothTypes()
    {
        var asset = new Asset(AssetId.New(), TenantId, null, "greeting", AssetType.Text, "hello", null, null, null, null, null, Now, Now);

        var ex = Assert.Throws<AssetTypeMismatchException>(() => asset.AsInteger());

        Assert.Equal(AssetType.Text, ex.StoredType);
        Assert.Equal(AssetType.Integer, ex.RequestedType);
        Assert.Equal("greeting", ex.Name);
    }

    [Fact]
    public void AsBool_OnIntegerAsset_ThrowsAssetTypeMismatchException()
    {
        var asset = new Asset(AssetId.New(), TenantId, null, "retry-count", AssetType.Integer, null, 3, null, null, null, null, Now, Now);

        var ex = Assert.Throws<AssetTypeMismatchException>(() => asset.AsBool());

        Assert.Equal(AssetType.Integer, ex.StoredType);
        Assert.Equal(AssetType.Bool, ex.RequestedType);
    }

    [Fact]
    public void AsJson_OnJsonAsset_ReturnsRawText_ParseableAsJsonDocument()
    {
        var asset = new Asset(AssetId.New(), TenantId, null, "config", AssetType.Json, null, null, null, "{\"a\":1}", null, null, Now, Now);

        using var parsed = JsonDocument.Parse(asset.AsJson());

        Assert.Equal(1, parsed.RootElement.GetProperty("a").GetInt32());
    }

    [Fact]
    public void AsCredentialScope_OnCredentialAsset_ReturnsStoredPair()
    {
        var asset = new Asset(AssetId.New(), TenantId, null, "db-conn", AssetType.Credential, null, null, null, null, "sql-server", "connect", Now, Now);

        var scope = asset.AsCredentialScope();

        Assert.Equal("sql-server", scope.TargetType);
        Assert.Equal("connect", scope.ScopeName);
    }

    [Fact]
    public void AsText_OnCredentialAsset_ThrowsAssetTypeMismatchException_NeverLeaksCredentialColumns()
    {
        var asset = new Asset(AssetId.New(), TenantId, null, "db-conn", AssetType.Credential, null, null, null, null, "sql-server", "connect", Now, Now);

        var ex = Assert.Throws<AssetTypeMismatchException>(() => asset.AsText());

        Assert.Equal(AssetType.Credential, ex.StoredType);
        Assert.Equal(AssetType.Text, ex.RequestedType);
    }

    [Fact]
    public void Constructor_MultipleValueSlotsPopulated_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() =>
            new Asset(AssetId.New(), TenantId, null, "bad-row", AssetType.Text, "hello", 5, null, null, null, null, Now, Now));
    }

    [Fact]
    public void Constructor_NoValueSlotPopulated_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() =>
            new Asset(AssetId.New(), TenantId, null, "bad-row", AssetType.Text, null, null, null, null, null, null, Now, Now));
    }

    [Fact]
    public void Constructor_CredentialTypeWithOnlyOnePointerColumnPopulated_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() =>
            new Asset(AssetId.New(), TenantId, null, "db-conn", AssetType.Credential, null, null, null, null, "sql-server", null, Now, Now));
    }

    [Fact]
    public void Constructor_EmptyTenantId_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() =>
            new Asset(AssetId.New(), Guid.Empty, null, "x", AssetType.Text, "hello", null, null, null, null, null, Now, Now));
    }

    [Theory]
    [InlineData(AssetType.Text, 1)]
    [InlineData(AssetType.Integer, 2)]
    [InlineData(AssetType.Bool, 3)]
    [InlineData(AssetType.Json, 4)]
    [InlineData(AssetType.Credential, 5)]
    public void AssetTypeExtensions_RoundTripsThroughTypeId(AssetType type, byte expectedTypeId)
    {
        Assert.Equal(expectedTypeId, type.ToTypeId());
        Assert.Equal(type, AssetTypeExtensions.ParseTypeId(expectedTypeId));
    }

    [Fact]
    public void CredentialScope_BlankTargetType_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => new CredentialScope("  ", "connect"));
    }
}
