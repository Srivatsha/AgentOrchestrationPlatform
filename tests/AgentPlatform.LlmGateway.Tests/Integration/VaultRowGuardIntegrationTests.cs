// File: VaultRowGuardIntegrationTests.cs
// Real-database tests of the Vault-row guards in SqlProviderKeyStore (revision cycle 1 of
// build-llm-provider-settings): a Vault row whose stored VaultPath differs from the path rebuilt from the
// row's own tenant, project and provider is refused on read and on delete (fail closed, value-free message,
// no Vault call made with the tampered path), and deleting a Vault row on a host with no Vault configured is
// refused with the KeyStorageNotConfigured category so the secret is never orphaned (the row stays).
// The Vault itself is an in-memory fake; the keys are obvious fakes.

using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Domain.Exceptions;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Infrastructure.Persistence;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests.Integration;

public sealed class VaultRowGuardIntegrationTests : IClassFixture<LlmKeysFixture>
{
    private const string FakeKey = "sk-test-vault-guard-0123456789AB";
    private readonly LlmKeysFixture _fx;

    public VaultRowGuardIntegrationTests(LlmKeysFixture fixture) => _fx = fixture;

    /// <summary>An in-memory Vault that records every path it is asked to read or delete.</summary>
    private sealed class MemoryVault : IProviderKeyVault
    {
        public Dictionary<string, string> Secrets { get; } = new();

        public List<string> TouchedPaths { get; } = new();

        public IReadOnlyCollection<string> DeletablePathPrefixes => new[] { "secret/data/test" };

        public string BuildPath(Guid tenantId, Guid? projectId, string providerId) =>
            $"secret/data/test/tenants/{tenantId:D}/projects/{(projectId.HasValue ? projectId.Value.ToString("D") : "default")}/{providerId}";

        public Task WriteAsync(string path, string apiKey, CancellationToken ct)
        {
            Secrets[path] = apiKey;
            return Task.CompletedTask;
        }

        public Task<string?> ReadAsync(string path, CancellationToken ct)
        {
            TouchedPaths.Add(path);
            return Task.FromResult(Secrets.TryGetValue(path, out var v) ? v : null);
        }

        public Task DeleteAsync(string path, CancellationToken ct)
        {
            TouchedPaths.Add(path);
            Secrets.Remove(path);
            return Task.CompletedTask;
        }
    }

    private SqlProviderKeyStore NewStore(IProviderKeyVault? vault) =>
        new(_fx.BuildGraph().Factory, TimeProvider.System, NullLogger<SqlProviderKeyStore>.Instance, cipher: null, vault);

    private static async Task<(Guid Tenant, Guid Project)> SeedAsync()
    {
        var tenant = Guid.NewGuid();
        var project = Guid.NewGuid();
        await LlmKeysFixture.ExecuteAsync(
            @"INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion, CreatedAt) VALUES (@p0, @p1, 'us-dev', SYSUTCDATETIME());
              INSERT INTO projects.Projects (ProjectId, TenantId, Name, Description, StatusId, CreatedBy, CreatedAt)
              VALUES (@p2, @p0, @p3, 'vault guard', 1, @p4, SYSUTCDATETIME());",
            tenant, $"VaultGuard {tenant:N}", project, $"VG {project:N}", LlmKeysFixture.DevUserId);
        return (tenant, project);
    }

    /// <summary>A Vault row whose stored path was altered is refused on read, and Vault is never asked for the altered path.</summary>
    [Fact]
    public async Task Read_VaultRowWithTamperedPath_IsRefused_AndVaultNotCalled()
    {
        var (tenant, project) = await SeedAsync();
        var vault = new MemoryVault();
        var store = NewStore(vault);
        var scope = new ProviderKeyScope(tenant, project);
        await store.SaveAsync(scope, "anthropic", FakeKey, LlmKeysFixture.DevUserId, CancellationToken.None);
        var otherPath = vault.BuildPath(tenant, null, "anthropic");
        vault.Secrets[otherPath] = "sk-test-the-tenant-default-key-01";
        await LlmKeysFixture.ExecuteAsync("UPDATE llm.ProjectProviderKeys SET VaultPath = @p0 WHERE TenantId = @p1 AND ProjectId = @p2 AND ProviderId = 'anthropic'", otherPath, tenant, project);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadAsync(scope, "anthropic", CancellationToken.None));

        Assert.Empty(vault.TouchedPaths);
        Assert.DoesNotContain(FakeKeyOrPath(otherPath), ex.Message);
        Assert.DoesNotContain(FakeKey, ex.Message);
    }

    /// <summary>A Vault row whose stored path was altered is refused on delete too: nothing is deleted anywhere, the row stays.</summary>
    [Fact]
    public async Task Delete_VaultRowWithTamperedPath_IsRefused_AndRowStays()
    {
        var (tenant, project) = await SeedAsync();
        var vault = new MemoryVault();
        var store = NewStore(vault);
        var scope = new ProviderKeyScope(tenant, project);
        await store.SaveAsync(scope, "anthropic", FakeKey, LlmKeysFixture.DevUserId, CancellationToken.None);
        var otherPath = vault.BuildPath(tenant, null, "anthropic");
        await LlmKeysFixture.ExecuteAsync("UPDATE llm.ProjectProviderKeys SET VaultPath = @p0 WHERE TenantId = @p1 AND ProjectId = @p2 AND ProviderId = 'anthropic'", otherPath, tenant, project);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.DeleteAsync(scope, "anthropic", CancellationToken.None));

        Assert.Empty(vault.TouchedPaths);
        Assert.NotNull(await store.GetMetadataAsync(scope, "anthropic", CancellationToken.None));
    }

    /// <summary>An untampered Vault row reads back through the rebuilt path.</summary>
    [Fact]
    public async Task Read_VaultRowWithExpectedPath_Works()
    {
        var (tenant, project) = await SeedAsync();
        var vault = new MemoryVault();
        var store = NewStore(vault);
        var scope = new ProviderKeyScope(tenant, project);
        await store.SaveAsync(scope, "anthropic", FakeKey, LlmKeysFixture.DevUserId, CancellationToken.None);

        var credential = await store.ReadAsync(scope, "anthropic", CancellationToken.None);

        Assert.Equal(FakeKey, credential!.Reveal());
    }

    /// <summary>Deleting a Vault row on a host without Vault is refused with the KeyStorageNotConfigured category and the row stays.</summary>
    [Fact]
    public async Task Delete_VaultRowWithoutVaultConfigured_IsRefused_AndRowStays()
    {
        var (tenant, project) = await SeedAsync();
        var vault = new MemoryVault();
        var scope = new ProviderKeyScope(tenant, project);
        await NewStore(vault).SaveAsync(scope, "anthropic", FakeKey, LlmKeysFixture.DevUserId, CancellationToken.None);
        var noVaultStore = NewStore(vault: null);

        var ex = await Assert.ThrowsAsync<ProviderKeyStorageNotConfiguredException>(() => noVaultStore.DeleteAsync(scope, "anthropic", CancellationToken.None));

        Assert.StartsWith(ProviderKeyStorageNotConfiguredException.Category, ex.Message);
        Assert.DoesNotContain(FakeKey, ex.Message);
        Assert.NotNull(await noVaultStore.GetMetadataAsync(scope, "anthropic", CancellationToken.None));
        Assert.Single(vault.Secrets);
    }

    private static string FakeKeyOrPath(string path) => path;
}
