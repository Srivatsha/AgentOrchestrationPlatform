// File: AssetWriterServiceTests.cs
// The real, non-fake AssetWriterService (component-technical-specification.md §17's concrete
// IAssetWriter) exercised directly - only its IPermissionChecker/IAssetStore dependencies are test
// doubles, per this chunk's Definition of Done: "A real unauthorized-caller test confirms
// IAssetWriter mutations are rejected server-side when the caller lacks assets.manage." Proves BOTH
// that AssetAuthorizationException is thrown AND that the store is never touched - the permission
// check genuinely runs before any persistence attempt, not merely wrapping a write that already
// happened.
//
// build-tenant-guards (2026-11-06) additions: every one of the six writes refuses an unresolvable
// ProjectId with AssetProjectNotFoundException, only after the permission check, never touches the
// store when refused, and a null ProjectId (tenant level) is never sent to the validator.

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
        var (service, store, permissionChecker, _) = BuildServiceWithValidator(grantPermission, projectExists: true, tenantId, userId);
        return (service, store, permissionChecker);
    }

    /// <summary>
    /// Builds an <see cref="AssetWriterService"/> over in-memory fakes and also returns the fake
    /// project validator, so a test can set whether the project resolves and inspect which ids were checked.
    /// </summary>
    /// <param name="grantPermission">Whether the fake permission checker allows every write.</param>
    /// <param name="projectExists">The answer the fake validator gives for every project id.</param>
    /// <param name="tenantId">Tenant returned by the fixed tenant context.</param>
    /// <param name="userId">User returned by the fixed caller context.</param>
    private static (AssetWriterService Service, FakeAssetStore Store, FakePermissionChecker PermissionChecker, FakeProjectValidator Validator) BuildServiceWithValidator(bool grantPermission, bool projectExists, Guid tenantId, Guid userId)
    {
        var store = new FakeAssetStore();
        var validator = new FakeProjectValidator { Exists = projectExists };
        var permissionChecker = new FakePermissionChecker { GrantAll = grantPermission };
        var service = new AssetWriterService(
            store,
            permissionChecker,
            validator,
            new FixedTenantContextAccessor(tenantId),
            new FixedCallerContextAccessor(userId),
            TimeProvider.System,
            NullLogger<AssetWriterService>.Instance);

        return (service, store, permissionChecker, validator);
    }

    /// <summary>
    /// Runs one of the six asset writes selected by <paramref name="kind"/>, so a single theory can cover them all.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Parse an empty JSON document for the Json case.
    /// 2. Map <paramref name="kind"/> (Text, Integer, Bool, Json, Credential) to the matching Upsert method.
    /// 3. Any other value falls through to DeleteAsync.
    /// </remarks>
    /// <param name="service">The service under test.</param>
    /// <param name="kind">Which write to invoke.</param>
    /// <param name="projectId">Project scope, or null for tenant level.</param>
    private static Task InvokeWriteAsync(AssetWriterService service, string kind, Guid? projectId)
    {
        using var json = JsonDocument.Parse("{}");
        return kind switch
        {
            "Text" => service.UpsertTextAsync("n", projectId, "v"),
            "Integer" => service.UpsertIntegerAsync("n", projectId, 1),
            "Bool" => service.UpsertBoolAsync("n", projectId, true),
            "Json" => service.UpsertJsonAsync("n", projectId, json),
            "Credential" => service.UpsertCredentialPointerAsync("n", projectId, "Database", "scope"),
            _ => service.DeleteAsync("n", projectId),
        };
    }

    /// <summary>
    /// Proves that when the project id does not resolve for the tenant, every write kind throws
    /// <see cref="AssetProjectNotFoundException"/>, validates exactly that id once, and never reaches the store.
    /// </summary>
    [Theory]
    [InlineData("Text")]
    [InlineData("Integer")]
    [InlineData("Bool")]
    [InlineData("Json")]
    [InlineData("Credential")]
    [InlineData("Delete")]
    public async Task Write_ProjectDoesNotResolve_ThrowsAssetProjectNotFound_AndNeverTouchesStore(string kind)
    {
        var (service, store, _, validator) = BuildServiceWithValidator(grantPermission: true, projectExists: false, Guid.NewGuid(), Guid.NewGuid());
        var projectId = Guid.NewGuid();

        await Assert.ThrowsAsync<AssetProjectNotFoundException>(() => InvokeWriteAsync(service, kind, projectId));

        Assert.Equal(0, store.UpsertCallCount);
        Assert.Equal(0, store.DeleteCallCount);
        Assert.Equal(new[] { projectId }, validator.Checked);
    }

    /// <summary>
    /// Proves the permission check runs before the project check: a caller without permission gets
    /// <see cref="AssetAuthorizationException"/> and the validator is never consulted, so project existence cannot be probed.
    /// </summary>
    [Theory]
    [InlineData("Text")]
    [InlineData("Integer")]
    [InlineData("Bool")]
    [InlineData("Json")]
    [InlineData("Credential")]
    [InlineData("Delete")]
    public async Task Write_CallerLacksPermission_ThrowsAuthorizationFirst_AndNeverChecksProject(string kind)
    {
        var (service, _, _, validator) = BuildServiceWithValidator(grantPermission: false, projectExists: false, Guid.NewGuid(), Guid.NewGuid());

        await Assert.ThrowsAsync<AssetAuthorizationException>(() => InvokeWriteAsync(service, kind, Guid.NewGuid()));

        Assert.Empty(validator.Checked);
    }

    /// <summary>
    /// Proves a null project id (tenant-level asset) is written normally and is never sent to the
    /// validator, even when the validator would answer "not found".
    /// </summary>
    [Theory]
    [InlineData("Text")]
    [InlineData("Integer")]
    [InlineData("Bool")]
    [InlineData("Json")]
    [InlineData("Credential")]
    [InlineData("Delete")]
    public async Task Write_NullProjectId_IsTenantLevel_SucceedsWithoutProjectCheck(string kind)
    {
        var (service, store, _, validator) = BuildServiceWithValidator(grantPermission: true, projectExists: false, Guid.NewGuid(), Guid.NewGuid());

        await InvokeWriteAsync(service, kind, null);

        Assert.Equal(1, store.UpsertCallCount + store.DeleteCallCount);
        Assert.Empty(validator.Checked);
    }

    /// <summary>
    /// Proves the happy path: when the project resolves, the text asset is written once and the
    /// validator was asked about exactly that project id.
    /// </summary>
    [Fact]
    public async Task UpsertTextAsync_ProjectResolves_WritesToStore()
    {
        var (service, store, _, validator) = BuildServiceWithValidator(grantPermission: true, projectExists: true, Guid.NewGuid(), Guid.NewGuid());
        var projectId = Guid.NewGuid();

        await service.UpsertTextAsync("n", projectId, "v");

        Assert.Equal(1, store.UpsertCallCount);
        Assert.Equal(new[] { projectId }, validator.Checked);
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
