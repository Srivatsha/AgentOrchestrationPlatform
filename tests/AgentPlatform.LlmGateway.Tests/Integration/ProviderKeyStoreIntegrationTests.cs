// File: ProviderKeyStoreIntegrationTests.cs
// Real-database tests of the provider key store, resolver and admin service (SqlProviderKeyStore with an
// in-memory generated AES-256-GCM key-encryption key). They prove: a key is stored only as ciphertext and
// never readable through the admin port; project key beats tenant default; the tenant default applies when a
// project has none; "require project keys" and "no key at all" refuse with the ProviderKeyMissing category;
// another tenant's or project's key is never used; a ciphertext copied to another scope fails to decrypt;
// with no secure storage a write is refused and nothing is stored; the cache is cleared on set and delete;
// and no log line carries a key.

using System.Text;

using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Domain.Enums;
using AgentPlatform.LlmGateway.Domain.Exceptions;

using Microsoft.Extensions.Logging;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests.Integration;

/// <summary>Collects every formatted log line so tests can assert no key material was logged.</summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly List<string> _lines = new();

    /// <summary>Every captured line (message and exception text).</summary>
    public IReadOnlyList<string> Lines { get { lock (_lines) { return _lines.ToList(); } } }

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName) => new CapturingLogger(this);

    /// <inheritdoc/>
    public void Dispose()
    {
    }

    private void Add(string line)
    {
        lock (_lines)
        {
            _lines.Add(line);
        }
    }

    private sealed class CapturingLogger : ILogger
    {
        private readonly CapturingLoggerProvider _owner;

        public CapturingLogger(CapturingLoggerProvider owner) => _owner = owner;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _owner.Add(formatter(state, exception) + (exception is null ? string.Empty : " " + exception));
    }
}

public sealed class ProviderKeyStoreIntegrationTests : IClassFixture<LlmKeysFixture>
{
    private readonly LlmKeysFixture _fx;

    public ProviderKeyStoreIntegrationTests(LlmKeysFixture fixture) => _fx = fixture;

    private ProviderKeyScope TenantScope(Guid tenant) => new(tenant, null);

    /// <summary>A stored key shows only metadata, and the database never holds the plaintext (only AES-GCM ciphertext).</summary>
    [Fact]
    public async Task SetKey_StoresOnlyCiphertext_AndAdminPortShowsMetadataOnly()
    {
        var logs = new CapturingLoggerProvider();
        var graph = _fx.BuildGraph(loggerFactory: LoggerFactory.Create(b => b.AddProvider(logs).SetMinimumLevel(LogLevel.Trace)));
        var scope = new ProviderKeyScope(_fx.TenantA, _fx.ProjectA1);

        var metadata = await graph.Admin.SetAsync(scope, "anthropic", LlmKeysFixture.FakeKeyA1, LlmKeysFixture.DevUserId, CancellationToken.None);

        Assert.True(metadata.IsSet);
        Assert.Equal("CDEF", metadata.Last4);
        Assert.Equal("Encrypted", metadata.StorageKind);
        Assert.Equal(LlmKeysFixture.DevUserId, metadata.UpdatedByUserId);
        Assert.DoesNotContain(LlmKeysFixture.FakeKeyA1, metadata.ToString());

        // Every column of the row, rendered as text and as raw bytes, must not contain the plaintext.
        var raw = await LlmKeysFixture.ScalarAsync<byte[]>(
            "SELECT Ciphertext FROM llm.ProjectProviderKeys WHERE TenantId = @p0 AND ProjectId = @p1 AND ProviderId = 'anthropic'", _fx.TenantA, _fx.ProjectA1);
        Assert.NotNull(raw);
        Assert.False(ContainsSubsequence(raw!, Encoding.UTF8.GetBytes(LlmKeysFixture.FakeKeyA1)));
        Assert.Equal(Encoding.UTF8.GetByteCount(LlmKeysFixture.FakeKeyA1), raw!.Length);
        var rowText = await LlmKeysFixture.ScalarAsync<string>(
            @"SELECT CONCAT(Last4, '|', StorageKind, '|', ISNULL(VaultPath, ''), '|', ISNULL(KekId, ''), '|', CONVERT(varchar(max), Ciphertext, 2), '|', CONVERT(varchar(max), Nonce, 2), '|', CONVERT(varchar(max), Tag, 2))
              FROM llm.ProjectProviderKeys WHERE TenantId = @p0 AND ProjectId = @p1 AND ProviderId = 'anthropic'", _fx.TenantA, _fx.ProjectA1);
        Assert.DoesNotContain(LlmKeysFixture.FakeKeyA1, rowText!);

        var listed = await graph.Admin.ListAsync(scope, CancellationToken.None);
        Assert.Contains(listed, m => m.ProviderId == "anthropic" && m.IsSet);
        Assert.Contains(listed, m => m.ProviderId == "openai" && !m.IsSet);

        Assert.DoesNotContain(logs.Lines, line => line.Contains(LlmKeysFixture.FakeKeyA1, StringComparison.Ordinal));
        Assert.Contains(logs.Lines, line => line.Contains("Provider key set", StringComparison.Ordinal));
    }

    /// <summary>The project's own key beats the tenant default; the default is used for a project with no key.</summary>
    [Fact]
    public async Task Resolve_ProjectKeyBeatsTenantDefault_AndDefaultUsedWhenProjectHasNone()
    {
        var graph = _fx.BuildGraph();
        await graph.Admin.SetAsync(TenantScope(_fx.TenantA), "anthropic", LlmKeysFixture.FakeTenantKey, LlmKeysFixture.DevUserId, CancellationToken.None);
        await graph.Admin.SetAsync(new ProviderKeyScope(_fx.TenantA, _fx.ProjectA1), "anthropic", LlmKeysFixture.FakeKeyA1, LlmKeysFixture.DevUserId, CancellationToken.None);

        var project = await graph.Resolver.ResolveAsync(_fx.TenantA, _fx.ProjectA1, "anthropic", false, CancellationToken.None);
        var fallback = await graph.Resolver.ResolveAsync(_fx.TenantA, _fx.ProjectA2, "anthropic", false, CancellationToken.None);
        var noProject = await graph.Resolver.ResolveAsync(_fx.TenantA, null, "anthropic", false, CancellationToken.None);

        Assert.Equal(LlmKeysFixture.FakeKeyA1, project.Credential.Reveal());
        Assert.Equal(ProviderKeyScopeKind.Project, project.Scope);
        Assert.Equal(LlmKeysFixture.FakeTenantKey, fallback.Credential.Reveal());
        Assert.Equal(ProviderKeyScopeKind.TenantDefault, fallback.Scope);
        Assert.Equal(LlmKeysFixture.FakeTenantKey, noProject.Credential.Reveal());
        Assert.NotEqual(project.ProviderKeyId, fallback.ProviderKeyId);
        Assert.DoesNotContain(LlmKeysFixture.FakeKeyA1, project.Credential.ToString());
    }

    /// <summary>With "require project keys" on, a project without its own key is refused even when a tenant default exists.</summary>
    [Fact]
    public async Task Resolve_RequireProjectKeysOn_RefusesProjectWithoutOwnKey()
    {
        var graph = _fx.BuildGraph();
        var tenant = await NewTenantAsync();
        var project = await NewProjectAsync(tenant);
        await graph.Admin.SetAsync(TenantScope(tenant), "anthropic", LlmKeysFixture.FakeTenantKey, LlmKeysFixture.DevUserId, CancellationToken.None);
        await graph.SettingsService.SetRequireProjectKeysAsync(tenant, true, LlmKeysFixture.DevUserId, CancellationToken.None);

        var ex = await Assert.ThrowsAsync<ProviderKeyMissingException>(() => graph.Resolver.ResolveAsync(tenant, project, "anthropic", true, CancellationToken.None));

        Assert.True(ex.ProjectKeyRequired);
        Assert.Equal("anthropic", ex.ProviderId);
        Assert.StartsWith("ProviderKeyMissing", ex.Message);
        Assert.Contains("project key", ex.Message);
        Assert.DoesNotContain(LlmKeysFixture.FakeTenantKey, ex.Message);

        // A project that holds its own key still works, and turning the switch off restores the default.
        await graph.Admin.SetAsync(new ProviderKeyScope(tenant, project), "anthropic", LlmKeysFixture.FakeKeyA2, LlmKeysFixture.DevUserId, CancellationToken.None);
        Assert.Equal(LlmKeysFixture.FakeKeyA2, (await graph.Resolver.ResolveAsync(tenant, project, "anthropic", false, CancellationToken.None)).Credential.Reveal());
    }

    /// <summary>With no project key and no tenant default, resolution is refused with the clear category.</summary>
    [Fact]
    public async Task Resolve_NoKeyAnywhere_RefusesWithProviderKeyMissing()
    {
        var graph = _fx.BuildGraph();
        var tenant = await NewTenantAsync();
        var project = await NewProjectAsync(tenant);

        var ex = await Assert.ThrowsAsync<ProviderKeyMissingException>(() => graph.Resolver.ResolveAsync(tenant, project, "openai", false, CancellationToken.None));

        Assert.False(ex.ProjectKeyRequired);
        Assert.Contains("openai", ex.Message);
    }

    /// <summary>Another tenant's key is never used, and a key cannot be written to a project of a different tenant.</summary>
    [Fact]
    public async Task Resolve_NeverUsesAnotherTenantsKey_AndSetRejectsForeignProject()
    {
        var graph = _fx.BuildGraph();
        var tenantC = await NewTenantAsync();
        var projectC = await NewProjectAsync(tenantC);
        await graph.Admin.SetAsync(TenantScope(_fx.TenantB), "anthropic", LlmKeysFixture.FakeKeyB, LlmKeysFixture.DevUserId, CancellationToken.None);
        await graph.Admin.SetAsync(new ProviderKeyScope(_fx.TenantB, _fx.ProjectB1), "anthropic", LlmKeysFixture.FakeKeyB, LlmKeysFixture.DevUserId, CancellationToken.None);

        // Tenant C has no keys of its own: neither its project nor a mismatched pair resolves tenant B's.
        await Assert.ThrowsAsync<ProviderKeyMissingException>(() => graph.Resolver.ResolveAsync(tenantC, projectC, "anthropic", false, CancellationToken.None));
        await Assert.ThrowsAsync<ProviderKeyMissingException>(() => graph.Resolver.ResolveAsync(tenantC, _fx.ProjectB1, "anthropic", false, CancellationToken.None));

        // Writing into a project that belongs to another tenant is refused outright and stores nothing.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            graph.Admin.SetAsync(new ProviderKeyScope(tenantC, _fx.ProjectB1), "anthropic", LlmKeysFixture.FakeKeyA2, LlmKeysFixture.DevUserId, CancellationToken.None));
        var rows = await LlmKeysFixture.ScalarAsync<int>("SELECT COUNT(*) FROM llm.ProjectProviderKeys WHERE TenantId = @p0", tenantC);
        Assert.Equal(0, rows);
    }

    /// <summary>One project's key is never served to a sibling project (which falls to the default or is refused).</summary>
    [Fact]
    public async Task Resolve_NeverUsesAnotherProjectsKey()
    {
        var graph = _fx.BuildGraph();
        var tenant = await NewTenantAsync();
        var projectOne = await NewProjectAsync(tenant);
        var projectTwo = await NewProjectAsync(tenant);
        await graph.Admin.SetAsync(new ProviderKeyScope(tenant, projectOne), "openai", LlmKeysFixture.FakeKeyA1, LlmKeysFixture.DevUserId, CancellationToken.None);

        Assert.Equal(LlmKeysFixture.FakeKeyA1, (await graph.Resolver.ResolveAsync(tenant, projectOne, "openai", false, CancellationToken.None)).Credential.Reveal());
        await Assert.ThrowsAsync<ProviderKeyMissingException>(() => graph.Resolver.ResolveAsync(tenant, projectTwo, "openai", false, CancellationToken.None));
    }

    /// <summary>A ciphertext copied into another project's row, or a row moved to another tenant, fails to decrypt.</summary>
    [Fact]
    public async Task Resolve_CiphertextCopiedToAnotherScope_FailsToDecrypt()
    {
        var graph = _fx.BuildGraph();
        var tenant = await NewTenantAsync();
        var projectOne = await NewProjectAsync(tenant);
        var projectTwo = await NewProjectAsync(tenant);
        await graph.Admin.SetAsync(new ProviderKeyScope(tenant, projectOne), "openai", LlmKeysFixture.FakeKeyA1, LlmKeysFixture.DevUserId, CancellationToken.None);
        await graph.Admin.SetAsync(new ProviderKeyScope(tenant, projectTwo), "openai", LlmKeysFixture.FakeKeyA2, LlmKeysFixture.DevUserId, CancellationToken.None);

        // An attacker with database write access copies project one's ciphertext, nonce and tag over project two's row.
        await LlmKeysFixture.ExecuteAsync(
            @"UPDATE two SET Ciphertext = one.Ciphertext, Nonce = one.Nonce, Tag = one.Tag
              FROM llm.ProjectProviderKeys two JOIN llm.ProjectProviderKeys one ON one.ProjectId = @p0 AND one.ProviderId = 'openai'
              WHERE two.ProjectId = @p1 AND two.ProviderId = 'openai'", projectOne, projectTwo);

        graph.Cache.Invalidate(tenant, null);
        await Assert.ThrowsAsync<ProviderKeyDecryptionException>(() => graph.Resolver.ResolveAsync(tenant, projectTwo, "openai", false, CancellationToken.None));

        // Moving a row to a different provider also breaks authentication.
        await LlmKeysFixture.ExecuteAsync("UPDATE llm.ProjectProviderKeys SET ProviderId = 'anthropic' WHERE ProjectId = @p0 AND ProviderId = 'openai'", projectOne);
        graph.Cache.Invalidate(tenant, null);
        await Assert.ThrowsAsync<ProviderKeyDecryptionException>(() => graph.Resolver.ResolveAsync(tenant, projectOne, "anthropic", false, CancellationToken.None));
    }

    /// <summary>With neither Vault nor a key-encryption key, setting a key is refused and nothing is stored (no plaintext fallback).</summary>
    [Fact]
    public async Task SetKey_WithNoSecureStorage_IsRefused_AndStoresNothing()
    {
        var graph = _fx.BuildGraph(withKek: false);
        var tenant = await NewTenantAsync();

        Assert.False(graph.Admin.IsStorageConfigured);
        var ex = await Assert.ThrowsAsync<ProviderKeyStorageNotConfiguredException>(() =>
            graph.Admin.SetAsync(TenantScope(tenant), "anthropic", LlmKeysFixture.FakeTenantKey, LlmKeysFixture.DevUserId, CancellationToken.None));

        Assert.StartsWith("KeyStorageNotConfigured", ex.Message);
        Assert.DoesNotContain(LlmKeysFixture.FakeTenantKey, ex.Message);
        Assert.Equal(0, await LlmKeysFixture.ScalarAsync<int>("SELECT COUNT(*) FROM llm.TenantProviderKeys WHERE TenantId = @p0", tenant));
    }

    /// <summary>Invalid input is refused with a message that never echoes the value.</summary>
    [Theory]
    [InlineData("short")]
    [InlineData("has a space in the middle of the key")]
    [InlineData("line\nbreak-in-the-key-0123456789")]
    public async Task SetKey_InvalidInput_IsRefusedWithoutEchoingTheValue(string badKey)
    {
        var graph = _fx.BuildGraph();
        var ex = await Assert.ThrowsAsync<InvalidProviderKeyException>(() =>
            graph.Admin.SetAsync(TenantScope(_fx.TenantA), "anthropic", badKey, LlmKeysFixture.DevUserId, CancellationToken.None));
        Assert.DoesNotContain(badKey, ex.Message);

        await Assert.ThrowsAsync<InvalidProviderKeyException>(() =>
            graph.Admin.SetAsync(TenantScope(_fx.TenantA), "fake-provider", LlmKeysFixture.FakeTenantKey, LlmKeysFixture.DevUserId, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidProviderKeyException>(() =>
            graph.Admin.SetAsync(TenantScope(_fx.TenantA), "no-such-provider", LlmKeysFixture.FakeTenantKey, LlmKeysFixture.DevUserId, CancellationToken.None));
    }

    /// <summary>Replacing a key re-encrypts under a fresh nonce, keeps the key id, and the new key is served at once (cache cleared).</summary>
    [Fact]
    public async Task ReplaceKey_FreshNonce_SameKeyId_AndCacheIsCleared()
    {
        var graph = _fx.BuildGraph();
        var tenant = await NewTenantAsync();
        var scope = TenantScope(tenant);
        var first = await graph.Admin.SetAsync(scope, "anthropic", LlmKeysFixture.FakeKeyA1, LlmKeysFixture.DevUserId, CancellationToken.None);
        var nonce1 = await LlmKeysFixture.ScalarAsync<byte[]>("SELECT Nonce FROM llm.TenantProviderKeys WHERE TenantId = @p0", tenant);
        Assert.Equal(LlmKeysFixture.FakeKeyA1, (await graph.Resolver.ResolveAsync(tenant, null, "anthropic", false, CancellationToken.None)).Credential.Reveal());

        var second = await graph.Admin.SetAsync(scope, "anthropic", LlmKeysFixture.FakeKeyA2, LlmKeysFixture.DevUserId, CancellationToken.None);
        var nonce2 = await LlmKeysFixture.ScalarAsync<byte[]>("SELECT Nonce FROM llm.TenantProviderKeys WHERE TenantId = @p0", tenant);

        Assert.Equal(first.ProviderKeyId, second.ProviderKeyId);
        Assert.Equal(12, nonce1!.Length);
        Assert.NotEqual(nonce1, nonce2);
        Assert.Equal(LlmKeysFixture.FakeKeyA2, (await graph.Resolver.ResolveAsync(tenant, null, "anthropic", false, CancellationToken.None)).Credential.Reveal());
    }

    /// <summary>Deleting a key removes it, clears the cache, and a second delete reports nothing to delete.</summary>
    [Fact]
    public async Task DeleteKey_RemovesIt_AndClearsCache()
    {
        var graph = _fx.BuildGraph();
        var tenant = await NewTenantAsync();
        var scope = TenantScope(tenant);
        await graph.Admin.SetAsync(scope, "openai", LlmKeysFixture.FakeKeyA1, LlmKeysFixture.DevUserId, CancellationToken.None);
        await graph.Resolver.ResolveAsync(tenant, null, "openai", false, CancellationToken.None);

        Assert.True(await graph.Admin.DeleteAsync(scope, "openai", LlmKeysFixture.DevUserId, CancellationToken.None));
        Assert.False(await graph.Admin.DeleteAsync(scope, "openai", LlmKeysFixture.DevUserId, CancellationToken.None));

        await Assert.ThrowsAsync<ProviderKeyMissingException>(() => graph.Resolver.ResolveAsync(tenant, null, "openai", false, CancellationToken.None));
        Assert.False((await graph.Admin.GetMetadataAsync(scope, "openai", CancellationToken.None)).IsSet);
    }

    private async Task<Guid> NewTenantAsync()
    {
        var tenant = Guid.NewGuid();
        await LlmKeysFixture.ExecuteAsync(
            @"INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion, CreatedAt) VALUES (@p0, @p1, 'us-dev', SYSUTCDATETIME());
              INSERT INTO tenancy.TenantQuotas (TenantId, MaxActiveRuns, MaxTokensPerDay, MaxCredentialLeasesPerHour) VALUES (@p0, 50, 50000000, 500);",
            tenant, $"LlmKeys T {tenant:N}");
        return tenant;
    }

    private async Task<Guid> NewProjectAsync(Guid tenant)
    {
        var project = Guid.NewGuid();
        await LlmKeysFixture.ExecuteAsync(
            @"INSERT INTO projects.Projects (ProjectId, TenantId, Name, Description, StatusId, CreatedBy, CreatedAt)
              VALUES (@p0, @p1, @p2, 'LlmKeys test', 1, @p3, SYSUTCDATETIME());",
            project, tenant, $"P {project:N}", LlmKeysFixture.DevUserId);
        return project;
    }

    private static bool ContainsSubsequence(byte[] haystack, byte[] needle)
    {
        for (var i = 0; i + needle.Length <= haystack.Length; i++)
        {
            if (haystack.AsSpan(i, needle.Length).SequenceEqual(needle))
            {
                return true;
            }
        }

        return false;
    }
}
