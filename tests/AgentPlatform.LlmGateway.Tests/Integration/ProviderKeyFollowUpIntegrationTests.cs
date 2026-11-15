// File: ProviderKeyFollowUpIntegrationTests.cs
// Real-database tests of the provider-key follow-ups folded into build-opentelemetry (security controls V1, V2, V4, K2, K3,
// K4, K5). The store, resolver and rotation service are the real ones over the test database; the Vault is an in-memory fake
// that records every call and can be made to fail; every key-encryption key is generated at runtime and every API key is an
// obvious fake. Each test seeds its own tenant and projects, so runs never interfere.

using System.Security.Cryptography;

using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Application.Services;
using AgentPlatform.LlmGateway.Domain.Exceptions;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Infrastructure.Persistence;
using AgentPlatform.LlmGateway.Infrastructure.Security;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests.Integration;

/// <summary>Captures every log line with its level.</summary>
public sealed class LevelCapturingLoggerProvider : ILoggerProvider
{
    private readonly List<(LogLevel Level, string Text)> _lines = new();

    /// <summary>Every captured line (message and exception text).</summary>
    public IReadOnlyList<(LogLevel Level, string Text)> Lines { get { lock (_lines) { return _lines.ToList(); } } }

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName) => new Capture(this);

    /// <inheritdoc/>
    public void Dispose()
    {
    }

    private sealed class Capture : ILogger
    {
        private readonly LevelCapturingLoggerProvider _owner;

        /// <summary>Creates a logger that writes into its owning provider.</summary>
        public Capture(LevelCapturingLoggerProvider owner) => _owner = owner;

        /// <inheritdoc/>
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        /// <inheritdoc/>
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <inheritdoc/>
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_owner._lines)
            {
                _owner._lines.Add((logLevel, formatter(state, exception) + (exception is null ? string.Empty : " " + exception)));
            }
        }
    }
}

public sealed class ProviderKeyFollowUpIntegrationTests : IClassFixture<LlmKeysFixture>
{
    private const string KeyOne = "sk-test-followup-one-0123456789AB";
    private const string KeyTwo = "sk-test-followup-two-0123456789AB";
    private const string KeyDefault = "sk-test-followup-default-01234567";

    private readonly LlmKeysFixture _fx;

    /// <summary>Receives the shared database fixture.</summary>
    public ProviderKeyFollowUpIntegrationTests(LlmKeysFixture fixture) => _fx = fixture;

    /// <summary>An in-memory Vault with a changeable prefix that records writes and deletes and can fail deletes.</summary>
    private sealed class MemoryVault : IProviderKeyVault
    {
        public string Prefix { get; set; } = "secret/data/old";

        public Dictionary<string, string> Secrets { get; } = new();

        public List<string> Deleted { get; } = new();

        public List<string> Read { get; } = new();

        public bool FailDeletes { get; set; }

        public Func<string, Task>? OnDelete { get; set; }

        public List<string> PreviousPrefixes { get; } = new();

        public IReadOnlyCollection<string> DeletablePathPrefixes => PreviousPrefixes.Append(Prefix).ToArray();

        /// <inheritdoc/>
        public string BuildPath(Guid tenantId, Guid? projectId, string providerId) =>
            $"{Prefix}/tenants/{tenantId:D}/projects/{(projectId.HasValue ? projectId.Value.ToString("D") : "default")}/{Uri.EscapeDataString(providerId)}";

        /// <inheritdoc/>
        public Task WriteAsync(string path, string apiKey, CancellationToken ct)
        {
            Secrets[path] = apiKey;
            return Task.CompletedTask;
        }

        /// <inheritdoc/>
        public Task<string?> ReadAsync(string path, CancellationToken ct)
        {
            Read.Add(path);
            return Task.FromResult(Secrets.TryGetValue(path, out var v) ? v : null);
        }

        /// <inheritdoc/>
        public async Task DeleteAsync(string path, CancellationToken ct)
        {
            if (OnDelete is not null)
            {
                await OnDelete(path);
            }

            if (FailDeletes)
            {
                throw new HttpRequestException("vault unavailable");
            }

            Deleted.Add(path);
            Secrets.Remove(path);
        }
    }

    private sealed record Seeded(Guid Tenant, Guid[] Projects);

    /// <summary>
    /// Seeds a tenant with the requested number of projects and returns their ids.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Insert the tenant.
    /// 2. Insert each project under it.
    /// 3. Return the ids.
    /// </remarks>
    private static async Task<Seeded> SeedAsync(int projects)
    {
        var tenant = Guid.NewGuid();
        await LlmKeysFixture.ExecuteAsync(
            "INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion, CreatedAt) VALUES (@p0, @p1, 'us-dev', SYSUTCDATETIME());",
            tenant, $"FollowUp {tenant:N}");
        var ids = new List<Guid>();
        for (var i = 0; i < projects; i++)
        {
            var project = Guid.NewGuid();
            await LlmKeysFixture.ExecuteAsync(
                @"INSERT INTO projects.Projects (ProjectId, TenantId, Name, Description, StatusId, CreatedBy, CreatedAt)
                  VALUES (@p0, @p1, @p2, 'follow-up', 1, @p3, SYSUTCDATETIME());",
                project, tenant, $"FU {project:N}", LlmKeysFixture.DevUserId);
            ids.Add(project);
        }

        return new Seeded(tenant, ids.ToArray());
    }

    /// <summary>Builds a key store over the test database with the given cipher and vault.</summary>
    private SqlProviderKeyStore Store(AesGcmProviderKeyCipher? cipher, IProviderKeyVault? vault, ILoggerFactory? logs = null) =>
        new(new TestLlmSettingsFactory(), TimeProvider.System, (logs ?? NullLoggerFactory.Instance).CreateLogger<SqlProviderKeyStore>(), cipher, vault);

    /// <summary>Builds a cipher with a random key under the given key id.</summary>
    private static AesGcmProviderKeyCipher Cipher(string id) => new(RandomNumberGenerator.GetBytes(32), id);

    /// <summary>Builds a two-key ring (old and new) whose current key is the new one, to model a key-encryption-key rotation.</summary>
    private static AesGcmProviderKeyCipher Ring(string oldId, byte[] oldKey, string newId, byte[]? newKey = null) =>
        new(new Dictionary<string, byte[]> { [oldId] = (byte[])oldKey.Clone(), [newId] = newKey ?? RandomNumberGenerator.GetBytes(32) }, newId);

    /// <summary>Builds a resolver over the store with a zero-lifetime cache, so every call reads through.</summary>
    private ProviderKeyResolver Resolver(SqlProviderKeyStore store) =>
        new(store, new ProviderKeyCache(TimeProvider.System, TimeSpan.Zero), NullLogger<ProviderKeyResolver>.Instance);

    /// <summary>Reads the key-encryption-key id stored on the tenant default row or the project row.</summary>
    private static Task<string?> RowKekId(Guid tenant, Guid? project, string provider) =>
        project is null
            ? LlmKeysFixture.ScalarAsync<string>("SELECT KekId FROM llm.TenantProviderKeys WHERE TenantId = @p0 AND ProviderId = @p1", tenant, provider)
            : LlmKeysFixture.ScalarAsync<string>("SELECT KekId FROM llm.ProjectProviderKeys WHERE TenantId = @p0 AND ProjectId = @p1 AND ProviderId = @p2", tenant, project, provider);

    // ---------------------------------------------------------------- V1

    /// <summary>V1: replacing a Vault-held key on a host without Vault is refused (KeyStorageNotConfigured) and the row and secret are unchanged.</summary>
    [Fact]
    public async Task V1_ReplaceVaultKeyWithoutVault_IsRefused_RowUnchanged()
    {
        var seeded = await SeedAsync(1);
        var scope = new ProviderKeyScope(seeded.Tenant, seeded.Projects[0]);
        var vault = new MemoryVault();
        await Store(null, vault).SaveAsync(scope, "openai", KeyOne, LlmKeysFixture.DevUserId, CancellationToken.None);
        var pathBefore = await LlmKeysFixture.ScalarAsync<string>("SELECT VaultPath FROM llm.ProjectProviderKeys WHERE TenantId = @p0 AND ProjectId = @p1", seeded.Tenant, seeded.Projects[0]);

        var cipherOnly = Store(Cipher("kek-v1"), null);
        var ex = await Assert.ThrowsAsync<ProviderKeyStorageNotConfiguredException>(() =>
            cipherOnly.SaveAsync(scope, "openai", KeyTwo, LlmKeysFixture.DevUserId, CancellationToken.None));

        Assert.Contains(ProviderKeyStorageNotConfiguredException.Category, ex.Message);
        Assert.Equal("Vault", await LlmKeysFixture.ScalarAsync<string>("SELECT StorageKind FROM llm.ProjectProviderKeys WHERE TenantId = @p0 AND ProjectId = @p1", seeded.Tenant, seeded.Projects[0]));
        Assert.Equal(pathBefore, await LlmKeysFixture.ScalarAsync<string>("SELECT VaultPath FROM llm.ProjectProviderKeys WHERE TenantId = @p0 AND ProjectId = @p1", seeded.Tenant, seeded.Projects[0]));
        Assert.Null(await LlmKeysFixture.ScalarAsync<byte[]>("SELECT Ciphertext FROM llm.ProjectProviderKeys WHERE TenantId = @p0 AND ProjectId = @p1", seeded.Tenant, seeded.Projects[0]));
        Assert.Equal(KeyOne, vault.Secrets[pathBefore!]);
    }

    // ---------------------------------------------------------------- V2

    /// <summary>V2: after a prefix change a replace writes the new path, commits the row, and only then deletes the old path, exactly once.</summary>
    [Fact]
    public async Task V2_ReplaceAfterPrefixChange_WritesNew_CommitsRow_ThenDeletesOldOnce()
    {
        var seeded = await SeedAsync(1);
        var scope = new ProviderKeyScope(seeded.Tenant, seeded.Projects[0]);
        var vault = new MemoryVault { Prefix = "secret/data/old" };
        var store = Store(null, vault);
        await store.SaveAsync(scope, "openai", KeyOne, LlmKeysFixture.DevUserId, CancellationToken.None);
        var oldPath = vault.BuildPath(seeded.Tenant, seeded.Projects[0], "openai");

        vault.Prefix = "secret/data/new"; vault.PreviousPrefixes.Add("secret/data/old");
        var newPath = vault.BuildPath(seeded.Tenant, seeded.Projects[0], "openai");
        string? rowPathWhenOldDeleted = null;
        vault.OnDelete = async _ => rowPathWhenOldDeleted = await LlmKeysFixture.ScalarAsync<string>(
            "SELECT VaultPath FROM llm.ProjectProviderKeys WHERE TenantId = @p0 AND ProjectId = @p1", seeded.Tenant, seeded.Projects[0]);
        await store.SaveAsync(scope, "openai", KeyTwo, LlmKeysFixture.DevUserId, CancellationToken.None);

        Assert.Equal(new[] { oldPath }, vault.Deleted);
        Assert.Equal(newPath, rowPathWhenOldDeleted);
        Assert.Equal(KeyTwo, vault.Secrets[newPath]);
        Assert.False(vault.Secrets.ContainsKey(oldPath));
    }

    /// <summary>V2: when deleting the old secret fails, the replace still succeeds and a Warning with the ProviderKeyId is logged.</summary>
    [Fact]
    public async Task V2_OldDeleteFailure_StillSucceeds_AndLogsWarning()
    {
        var seeded = await SeedAsync(1);
        var scope = new ProviderKeyScope(seeded.Tenant, seeded.Projects[0]);
        var vault = new MemoryVault { Prefix = "secret/data/old" };
        var logs = new LevelCapturingLoggerProvider();
        var store = Store(null, vault, LoggerFactory.Create(b => b.AddProvider(logs).SetMinimumLevel(LogLevel.Trace)));
        var first = await store.SaveAsync(scope, "openai", KeyOne, LlmKeysFixture.DevUserId, CancellationToken.None);

        vault.Prefix = "secret/data/new"; vault.PreviousPrefixes.Add("secret/data/old");
        vault.FailDeletes = true;
        var second = await store.SaveAsync(scope, "openai", KeyTwo, LlmKeysFixture.DevUserId, CancellationToken.None);

        Assert.Equal(first.ProviderKeyId, second.ProviderKeyId);
        Assert.Equal(vault.BuildPath(seeded.Tenant, seeded.Projects[0], "openai"),
            await LlmKeysFixture.ScalarAsync<string>("SELECT VaultPath FROM llm.ProjectProviderKeys WHERE TenantId = @p0 AND ProjectId = @p1", seeded.Tenant, seeded.Projects[0]));
        Assert.Contains(logs.Lines, l => l.Level == LogLevel.Warning && l.Text.Contains(first.ProviderKeyId!.Value.ToString(), StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(logs.Lines, l => l.Text.Contains(KeyOne, StringComparison.Ordinal) || l.Text.Contains(KeyTwo, StringComparison.Ordinal));
    }

    /// <summary>V2: a tampered old VaultPath (another tenant's, or one with ../) is never deleted on replace.</summary>
    [Theory]
    [InlineData("wrong-tenant")]
    [InlineData("traversal")]
    [InlineData("other-mount")]
    [InlineData("unlisted-prefix")]
    public async Task V2_TamperedOldPath_IsNotDeleted(string tamper)
    {
        var seeded = await SeedAsync(1);
        var scope = new ProviderKeyScope(seeded.Tenant, seeded.Projects[0]);
        var vault = new MemoryVault { Prefix = "secret/data/old" };
        var store = Store(null, vault);
        await store.SaveAsync(scope, "openai", KeyOne, LlmKeysFixture.DevUserId, CancellationToken.None);

        var own = $"tenants/{seeded.Tenant:D}/projects/{seeded.Projects[0]:D}/openai";
        var tampered = tamper switch
        {
            "wrong-tenant" => $"secret/data/old/tenants/{Guid.NewGuid():D}/projects/{seeded.Projects[0]:D}/openai",
            "other-mount" => $"othermount/data/old/{own}",
            "unlisted-prefix" => $"secret/data/unlisted/{own}",
            _ => $"secret/data/old/../victim/{own}",
        };
        vault.PreviousPrefixes.Add("secret/data/old");
        await LlmKeysFixture.ExecuteAsync("UPDATE llm.ProjectProviderKeys SET VaultPath = @p2 WHERE TenantId = @p0 AND ProjectId = @p1", seeded.Tenant, seeded.Projects[0], tampered);

        vault.Prefix = "secret/data/new";
        await store.SaveAsync(scope, "openai", KeyTwo, LlmKeysFixture.DevUserId, CancellationToken.None);

        Assert.Empty(vault.Deleted);
        Assert.Equal(vault.BuildPath(seeded.Tenant, seeded.Projects[0], "openai"),
            await LlmKeysFixture.ScalarAsync<string>("SELECT VaultPath FROM llm.ProjectProviderKeys WHERE TenantId = @p0 AND ProjectId = @p1", seeded.Tenant, seeded.Projects[0]));
    }

    // ---------------------------------------------------------------- V4

    /// <summary>V4: a project row whose Vault secret is gone raises an error; the tenant default key is NOT used instead.</summary>
    [Fact]
    public async Task V4_ExistingRowWithMissingVaultSecret_Errors_NoFallbackToTenantDefault()
    {
        var seeded = await SeedAsync(1);
        var vault = new MemoryVault();
        var store = Store(null, vault);
        await store.SaveAsync(new ProviderKeyScope(seeded.Tenant, null), "openai", KeyDefault, LlmKeysFixture.DevUserId, CancellationToken.None);
        await store.SaveAsync(new ProviderKeyScope(seeded.Tenant, seeded.Projects[0]), "openai", KeyOne, LlmKeysFixture.DevUserId, CancellationToken.None);
        vault.Secrets.Remove(vault.BuildPath(seeded.Tenant, seeded.Projects[0], "openai"));
        var defaultPath = vault.BuildPath(seeded.Tenant, null, "openai");

        await Assert.ThrowsAsync<ProviderKeySecretMissingException>(() =>
            Resolver(store).ResolveAsync(seeded.Tenant, seeded.Projects[0], "openai", false, CancellationToken.None));

        Assert.DoesNotContain(defaultPath, vault.Read);
    }

    // ---------------------------------------------------------------- K2 / K3

    /// <summary>K2: rotation moves tenant and project rows to the active key; every value still resolves, nonces are fresh, nothing else changes.</summary>
    [Fact]
    public async Task K2_Rotation_ReencryptsBothTables_AndValuesSurvive()
    {
        var seeded = await SeedAsync(2);
        var oldKey = RandomNumberGenerator.GetBytes(32);
        var oldId = "k2-old-" + Guid.NewGuid().ToString("N")[..8];
        var newId = "k2-new-" + Guid.NewGuid().ToString("N")[..8];
        using var oldCipher = new AesGcmProviderKeyCipher((byte[])oldKey.Clone(), oldId);
        using var ring = Ring(oldId, oldKey, newId);
        var oldStore = Store(oldCipher, null);
        await oldStore.SaveAsync(new ProviderKeyScope(seeded.Tenant, null), "openai", KeyDefault, LlmKeysFixture.DevUserId, CancellationToken.None);
        await oldStore.SaveAsync(new ProviderKeyScope(seeded.Tenant, seeded.Projects[0]), "openai", KeyOne, LlmKeysFixture.DevUserId, CancellationToken.None);
        await oldStore.SaveAsync(new ProviderKeyScope(seeded.Tenant, seeded.Projects[1]), "anthropic", KeyTwo, LlmKeysFixture.DevUserId, CancellationToken.None);
        var nonceBefore = await LlmKeysFixture.ScalarAsync<byte[]>("SELECT Nonce FROM llm.ProjectProviderKeys WHERE TenantId = @p0 AND ProjectId = @p1", seeded.Tenant, seeded.Projects[0]);
        var logs = new LevelCapturingLoggerProvider();
        var service = new SqlProviderKeyRotationService(new TestLlmSettingsFactory(), LoggerFactory.Create(b => b.AddProvider(logs)).CreateLogger<SqlProviderKeyRotationService>(), ring);

        var result = await service.RotateAsync(null, CancellationToken.None);

        Assert.True(result.Rotated >= 3);
        Assert.Equal(newId, await RowKekId(seeded.Tenant, null, "openai"));
        Assert.Equal(newId, await RowKekId(seeded.Tenant, seeded.Projects[0], "openai"));
        Assert.Equal(newId, await RowKekId(seeded.Tenant, seeded.Projects[1], "anthropic"));
        Assert.NotEqual(nonceBefore, await LlmKeysFixture.ScalarAsync<byte[]>("SELECT Nonce FROM llm.ProjectProviderKeys WHERE TenantId = @p0 AND ProjectId = @p1", seeded.Tenant, seeded.Projects[0]));
        var rotatedStore = Store(ring, null);
        Assert.Equal(KeyDefault, (await rotatedStore.ReadAsync(new ProviderKeyScope(seeded.Tenant, null), "openai", CancellationToken.None))!.Reveal());
        Assert.Equal(KeyOne, (await rotatedStore.ReadAsync(new ProviderKeyScope(seeded.Tenant, seeded.Projects[0]), "openai", CancellationToken.None))!.Reveal());
        Assert.Equal(KeyTwo, (await rotatedStore.ReadAsync(new ProviderKeyScope(seeded.Tenant, seeded.Projects[1]), "anthropic", CancellationToken.None))!.Reveal());
        Assert.DoesNotContain(logs.Lines, l => l.Text.Contains(KeyOne, StringComparison.Ordinal) || l.Text.Contains(KeyTwo, StringComparison.Ordinal) || l.Text.Contains(KeyDefault, StringComparison.Ordinal));
        Assert.Contains(logs.Lines, l => l.Level == LogLevel.Information && l.Text.Contains("rotation finished", StringComparison.Ordinal));
    }

    /// <summary>K2: a replace that lands between the rotation's read and its write wins: the compare-and-swap skips the row.</summary>
    [Fact]
    public async Task K2_ConcurrentReplaceDuringRotation_ReplacementSurvives()
    {
        var seeded = await SeedAsync(1);
        var scope = new ProviderKeyScope(seeded.Tenant, seeded.Projects[0]);
        var oldKey = RandomNumberGenerator.GetBytes(32);
        var oldId = "k2c-old-" + Guid.NewGuid().ToString("N")[..8];
        var newId = "k2c-new-" + Guid.NewGuid().ToString("N")[..8];
        using var oldCipher = new AesGcmProviderKeyCipher((byte[])oldKey.Clone(), oldId);
        using var ring = Ring(oldId, oldKey, newId);
        await Store(oldCipher, null).SaveAsync(scope, "openai", KeyOne, LlmKeysFixture.DevUserId, CancellationToken.None);
        var rowId = (await Store(ring, null).GetMetadataAsync(scope, "openai", CancellationToken.None))!.ProviderKeyId;
        var replacer = Store(ring, null);
        var service = new SqlProviderKeyRotationService(new TestLlmSettingsFactory(), NullLogger<SqlProviderKeyRotationService>.Instance, ring,
            beforeWrite: async (id, ct) =>
            {
                if (id == rowId)
                {
                    await replacer.SaveAsync(scope, "openai", KeyTwo, LlmKeysFixture.DevUserId, ct);
                }
            });

        var result = await service.RotateAsync(null, CancellationToken.None);

        Assert.True(result.SkippedConcurrent >= 1);
        Assert.Equal(KeyTwo, (await replacer.ReadAsync(scope, "openai", CancellationToken.None))!.Reveal());
    }

    /// <summary>K2: a row deleted between the rotation's read and its write is not brought back.</summary>
    [Fact]
    public async Task K2_RowDeletedDuringRotation_IsNotRecreated()
    {
        var seeded = await SeedAsync(1);
        var scope = new ProviderKeyScope(seeded.Tenant, seeded.Projects[0]);
        var oldKey = RandomNumberGenerator.GetBytes(32);
        var oldId = "k2d-old-" + Guid.NewGuid().ToString("N")[..8];
        var newId = "k2d-new-" + Guid.NewGuid().ToString("N")[..8];
        using var oldCipher = new AesGcmProviderKeyCipher((byte[])oldKey.Clone(), oldId);
        using var ring = Ring(oldId, oldKey, newId);
        var meta = await Store(oldCipher, null).SaveAsync(scope, "openai", KeyOne, LlmKeysFixture.DevUserId, CancellationToken.None);
        var service = new SqlProviderKeyRotationService(new TestLlmSettingsFactory(), NullLogger<SqlProviderKeyRotationService>.Instance, ring,
            beforeWrite: async (id, ct) =>
            {
                if (id == meta.ProviderKeyId)
                {
                    await LlmKeysFixture.ExecuteAsync("DELETE FROM llm.ProjectProviderKeys WHERE ProviderKeyId = @p0", id);
                }
            });

        await service.RotateAsync(null, CancellationToken.None);

        Assert.Equal(0, await LlmKeysFixture.ScalarAsync<int>("SELECT COUNT(*) FROM llm.ProjectProviderKeys WHERE ProviderKeyId = @p0", meta.ProviderKeyId!.Value));
    }

    /// <summary>K2: a rotated row copied to another project or tenant still fails to decrypt (associated data is rebuilt from the row's own columns).</summary>
    [Fact]
    public async Task K2_RotatedRowMovedToAnotherProjectOrTenant_FailsToDecrypt()
    {
        var seeded = await SeedAsync(2);
        var other = await SeedAsync(1);
        var oldKey = RandomNumberGenerator.GetBytes(32);
        var oldId = "k2m-old-" + Guid.NewGuid().ToString("N")[..8];
        var newId = "k2m-new-" + Guid.NewGuid().ToString("N")[..8];
        using var oldCipher = new AesGcmProviderKeyCipher((byte[])oldKey.Clone(), oldId);
        using var ring = Ring(oldId, oldKey, newId);
        await Store(oldCipher, null).SaveAsync(new ProviderKeyScope(seeded.Tenant, seeded.Projects[0]), "openai", KeyOne, LlmKeysFixture.DevUserId, CancellationToken.None);
        await new SqlProviderKeyRotationService(new TestLlmSettingsFactory(), NullLogger<SqlProviderKeyRotationService>.Instance, ring).RotateAsync(null, CancellationToken.None);
        var rotated = Store(ring, null);
        Assert.Equal(newId, await RowKekId(seeded.Tenant, seeded.Projects[0], "openai"));

        await LlmKeysFixture.ExecuteAsync("UPDATE llm.ProjectProviderKeys SET ProjectId = @p2 WHERE TenantId = @p0 AND ProjectId = @p1", seeded.Tenant, seeded.Projects[0], seeded.Projects[1]);
        await Assert.ThrowsAsync<ProviderKeyDecryptionException>(() => rotated.ReadAsync(new ProviderKeyScope(seeded.Tenant, seeded.Projects[1]), "openai", CancellationToken.None));

        await LlmKeysFixture.ExecuteAsync("UPDATE llm.ProjectProviderKeys SET TenantId = @p2, ProjectId = @p3 WHERE TenantId = @p0 AND ProjectId = @p1 AND ProviderId = 'openai'", seeded.Tenant, seeded.Projects[1], other.Tenant, other.Projects[0]);
        await Assert.ThrowsAsync<ProviderKeyDecryptionException>(() => rotated.ReadAsync(new ProviderKeyScope(other.Tenant, other.Projects[0]), "openai", CancellationToken.None));
    }

    /// <summary>K3: a rotation stopped after N rows is a valid mixed state; rerunning finishes every row; a further run changes nothing.</summary>
    [Fact]
    public async Task K3_StopAfterN_Rerun_EveryRowEndsOnActiveKey_AndIsIdempotent()
    {
        var seeded = await SeedAsync(3);
        var oldKey = RandomNumberGenerator.GetBytes(32);
        var oldId = "k3-old-" + Guid.NewGuid().ToString("N")[..8];
        var newId = "k3-new-" + Guid.NewGuid().ToString("N")[..8];
        using var oldCipher = new AesGcmProviderKeyCipher((byte[])oldKey.Clone(), oldId);
        using var ring = Ring(oldId, oldKey, newId);
        var oldStore = Store(oldCipher, null);
        foreach (var project in seeded.Projects)
        {
            await oldStore.SaveAsync(new ProviderKeyScope(seeded.Tenant, project), "openai", KeyOne, LlmKeysFixture.DevUserId, CancellationToken.None);
        }

        var service = new SqlProviderKeyRotationService(new TestLlmSettingsFactory(), NullLogger<SqlProviderKeyRotationService>.Instance, ring);
        var partial = await service.RotateAsync(2, CancellationToken.None);

        Assert.Equal(2, partial.Rotated);
        var kekIds = new List<string?>();
        foreach (var project in seeded.Projects)
        {
            kekIds.Add(await RowKekId(seeded.Tenant, project, "openai"));
        }

        Assert.Equal(2, kekIds.Count(k => k == newId));
        Assert.Equal(1, kekIds.Count(k => k == oldId));
        var mixed = Store(ring, null);
        foreach (var project in seeded.Projects)
        {
            Assert.Equal(KeyOne, (await mixed.ReadAsync(new ProviderKeyScope(seeded.Tenant, project), "openai", CancellationToken.None))!.Reveal());
        }

        await service.RotateAsync(null, CancellationToken.None);
        foreach (var project in seeded.Projects)
        {
            Assert.Equal(newId, await RowKekId(seeded.Tenant, project, "openai"));
        }

        var nonceAfterFinish = await LlmKeysFixture.ScalarAsync<byte[]>("SELECT Nonce FROM llm.ProjectProviderKeys WHERE TenantId = @p0 AND ProjectId = @p1", seeded.Tenant, seeded.Projects[0]);
        await service.RotateAsync(null, CancellationToken.None);
        Assert.Equal(nonceAfterFinish, await LlmKeysFixture.ScalarAsync<byte[]>("SELECT Nonce FROM llm.ProjectProviderKeys WHERE TenantId = @p0 AND ProjectId = @p1", seeded.Tenant, seeded.Projects[0]));
    }

    // ---------------------------------------------------------------- K4

    /// <summary>K4: a project row under a key id this host does not hold is a decryption error; the tenant default is not used instead.</summary>
    [Fact]
    public async Task K4_ProjectRowUnderUnconfiguredKek_Errors_NoFallbackToTenantDefault()
    {
        var seeded = await SeedAsync(1);
        var lost = Store(Cipher("k4-lost-" + Guid.NewGuid().ToString("N")[..8]), null);
        var hostCipher = Cipher("k4-host-" + Guid.NewGuid().ToString("N")[..8]);
        var host = Store(hostCipher, null);
        await host.SaveAsync(new ProviderKeyScope(seeded.Tenant, null), "openai", KeyDefault, LlmKeysFixture.DevUserId, CancellationToken.None);
        await lost.SaveAsync(new ProviderKeyScope(seeded.Tenant, seeded.Projects[0]), "openai", KeyOne, LlmKeysFixture.DevUserId, CancellationToken.None);

        var ex = await Assert.ThrowsAsync<ProviderKeyDecryptionException>(() =>
            Resolver(host).ResolveAsync(seeded.Tenant, seeded.Projects[0], "openai", false, CancellationToken.None));

        Assert.DoesNotContain(KeyOne, ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(KeyDefault, ex.Message, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- K5

    /// <summary>K5: the per-key-id count reports unconfigured ids, and the startup check logs one Error per such id with the id and count only.</summary>
    [Fact]
    public async Task K5_StartupCheck_LogsErrorPerUnconfiguredKekId_WithCounts()
    {
        var seeded = await SeedAsync(2);
        var goneId = "k5-gone-" + Guid.NewGuid().ToString("N")[..8];
        var hostId = "k5-host-" + Guid.NewGuid().ToString("N")[..8];
        var gone = Store(Cipher(goneId), null);
        using var hostCipher = Cipher(hostId);
        var host = Store(hostCipher, null);
        await gone.SaveAsync(new ProviderKeyScope(seeded.Tenant, seeded.Projects[0]), "openai", KeyOne, LlmKeysFixture.DevUserId, CancellationToken.None);
        await gone.SaveAsync(new ProviderKeyScope(seeded.Tenant, null), "openai", KeyTwo, LlmKeysFixture.DevUserId, CancellationToken.None);
        await host.SaveAsync(new ProviderKeyScope(seeded.Tenant, seeded.Projects[1]), "openai", KeyDefault, LlmKeysFixture.DevUserId, CancellationToken.None);
        var service = new SqlProviderKeyRotationService(new TestLlmSettingsFactory(), NullLogger<SqlProviderKeyRotationService>.Instance, hostCipher);
        var logs = new LevelCapturingLoggerProvider();
        var check = new ProviderKeyKekStartupCheck(service, LoggerFactory.Create(b => b.AddProvider(logs)).CreateLogger<ProviderKeyKekStartupCheck>());

        var counts = await service.CountByKekAsync(CancellationToken.None);
        await check.CheckAsync(CancellationToken.None);

        Assert.Contains(counts, c => c.KekId == goneId && c.Rows == 2 && !c.Configured);
        Assert.Contains(counts, c => c.KekId == hostId && c.Rows == 1 && c.Configured);
        Assert.Contains(logs.Lines, l => l.Level == LogLevel.Error && l.Text.Contains(goneId, StringComparison.Ordinal) && l.Text.Contains("2 provider-key rows", StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Lines, l => l.Text.Contains(hostId, StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Lines, l => l.Text.Contains(KeyOne, StringComparison.Ordinal) || l.Text.Contains(KeyTwo, StringComparison.Ordinal) || l.Text.Contains(KeyDefault, StringComparison.Ordinal));
    }
}
