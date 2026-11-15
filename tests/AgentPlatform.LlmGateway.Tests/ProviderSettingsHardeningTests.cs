// File: ProviderSettingsHardeningTests.cs
// Unit tests for the security-review fixes of build-llm-provider-settings (revision cycle 1):
//   R2  the Anthropic and OpenAI HttpClients (the ones that carry the provider key header) log no headers,
//       even at Trace, so a captured log never holds the key;
//   R5  with the tenant's "require project keys" on, a chain entry skipped for a missing key is NOT replaced
//       by a key-free provider (refused with ProviderKeyMissing), while a later provider the project has its
//       own key for stays allowed, and with the setting off the fall-through to the key-free provider remains;
//   R6  a key resolve that started before an Invalidate (a concurrent delete or replace) cannot repopulate the
//       cache with the old key;
//   R8  the Vault path prefix must be a KV v2 data path (contain /data/), failing fast with a value-free message.
// All keys are obvious fakes.

using System.Net;
using System.Text;

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Application.Services;
using AgentPlatform.LlmGateway.Domain.Enums;
using AgentPlatform.LlmGateway.Domain.Exceptions;
using AgentPlatform.LlmGateway.Infrastructure.DependencyInjection;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Tests.Fakes;
using AgentPlatform.LlmGateway.Tests.Integration;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests;

public sealed class ProviderSettingsHardeningTests
{
    private const string FakeKey = "sk-test-hardening-0123456789ABCD";

    /// <summary>A key-requiring provider stub; its CompleteAsync is never reached by routing tests.</summary>
    private sealed class KeyedProviderStub : ILlmProviderClient
    {
        public KeyedProviderStub(string providerId) => ProviderId = providerId;

        public string ProviderId { get; }

        public bool RequiresApiKey => true;

        public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct) => throw new NotSupportedException();
    }

    /// <summary>A resolver that throws ProviderKeyMissing for some providers and returns a fake key for the rest.</summary>
    private sealed class PerProviderResolver : IProviderKeyResolver
    {
        private readonly HashSet<string> _missing;
        private readonly bool _projectKeyRequired;

        public PerProviderResolver(bool projectKeyRequired, params string[] missing)
        {
            _projectKeyRequired = projectKeyRequired;
            _missing = missing.ToHashSet();
        }

        /// <summary>Throws ProviderKeyMissing for the providers listed as missing; returns a project-scoped key for the rest.</summary>
        public Task<ResolvedProviderKey> ResolveAsync(Guid tenantId, Guid? projectId, string providerId, bool requireProjectKeys, CancellationToken ct) =>
            _missing.Contains(providerId)
                ? throw new ProviderKeyMissingException(providerId, _projectKeyRequired)
                : Task.FromResult(new ResolvedProviderKey(new ProviderCredential(Guid.NewGuid(), FakeKey), ProviderKeyScopeKind.Project));
    }

    private static LlmRequest Request() => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "classification", new[] { new LlmMessage("user", "hi") });

    /// <summary>Builds the routing policy over the given clients and resolver with the switch fixed to the given value.</summary>
    private static DefaultModelRoutingPolicy Policy(IProviderKeyResolver resolver, bool requireProjectKeys, params ILlmProviderClient[] clients) =>
        new(
            new FixedRoutingTableProvider(clients.Select(c => new RoutingTableEntry(c.ProviderId, "model-x")).ToArray()),
            new ConfigurableCircuitBreakerGate(),
            new FixedProviderRegistry(clients),
            resolver,
            new FixedSettingsStore(requireProjectKeys),
            NullLogger<DefaultModelRoutingPolicy>.Instance);

    /// <summary>R5: RequireProjectKeys on, the keyed provider has no project key: the key-free fake is refused with ProviderKeyMissing.</summary>
    [Fact]
    public async Task Routing_RequireProjectKeysOn_MissingKey_DoesNotFallThroughToFakeProvider()
    {
        var policy = Policy(new PerProviderResolver(projectKeyRequired: true, "anthropic"), true, new KeyedProviderStub("anthropic"), new FakeLlmProviderClient("fake-provider"));

        var ex = await Assert.ThrowsAsync<ProviderKeyMissingException>(() => policy.ResolveAsync(Request()));

        Assert.True(ex.ProjectKeyRequired);
        Assert.Equal("anthropic", ex.ProviderId);
    }

    /// <summary>R5: RequireProjectKeys on, but the next keyed provider has the project's own key: it is still used.</summary>
    [Fact]
    public async Task Routing_RequireProjectKeysOn_FallsThroughToAnotherProviderWithItsOwnKey()
    {
        var other = new KeyedProviderStub("openai");
        var policy = Policy(new PerProviderResolver(projectKeyRequired: true, "anthropic"), true, new KeyedProviderStub("anthropic"), other, new FakeLlmProviderClient("fake-provider"));

        var route = await policy.ResolveAsync(Request());

        Assert.Same(other, route.Client);
        Assert.NotNull(route.Key);
    }

    /// <summary>R5: RequireProjectKeys off keeps the existing behavior: a missing key falls through to the key-free provider.</summary>
    [Fact]
    public async Task Routing_RequireProjectKeysOff_MissingKey_FallsThroughToFakeProvider()
    {
        var fake = new FakeLlmProviderClient("fake-provider");
        var policy = Policy(new PerProviderResolver(projectKeyRequired: false, "anthropic"), false, new KeyedProviderStub("anthropic"), fake);

        var route = await policy.ResolveAsync(Request());

        Assert.Same(fake, route.Client);
        Assert.Null(route.Key);
    }

    /// <summary>A reader whose read of the old key waits until the test releases it.</summary>
    private sealed class GatedReader : IProviderKeySecretReader
    {
        private readonly TaskCompletionSource _readStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task ReadStarted => _readStarted.Task;

        public void Release() => _release.TrySetResult();

        public async Task<ProviderCredential?> ReadAsync(ProviderKeyScope scope, string providerId, CancellationToken ct)
        {
            _readStarted.TrySetResult();
            await _release.Task.ConfigureAwait(false);
            return new ProviderCredential(Guid.NewGuid(), FakeKey);
        }
    }

    /// <summary>A reader that holds only a tenant default key (no project key anywhere).</summary>
    private sealed class TenantDefaultOnlyReader : IProviderKeySecretReader
    {
        /// <summary>Returns a credential for the tenant default scope only; a project scope has none.</summary>
        public Task<ProviderCredential?> ReadAsync(ProviderKeyScope scope, string providerId, CancellationToken ct) =>
            Task.FromResult<ProviderCredential?>(scope.ProjectId is null ? new ProviderCredential(Guid.NewGuid(), FakeKey) : null);
    }

    /// <summary>A settings store whose switch reads ON the first time and OFF every time after (a flip between reads).</summary>
    private sealed class FlippingSettingsStore : ITenantLlmSettingsStore
    {
        public int Reads { get; private set; }

        /// <summary>Returns true on the first read and false on every read after it.</summary>
        public Task<bool> GetRequireProjectKeysAsync(Guid tenantId, CancellationToken ct) => Task.FromResult(++Reads == 1);

        /// <summary>Ignores writes: this store only models reads that flip.</summary>
        public Task SetRequireProjectKeysAsync(Guid tenantId, bool requireProjectKeys, Guid actorUserId, CancellationToken ct) => Task.CompletedTask;
    }

    /// <summary>NB-8b: told the switch is ON, the resolver refuses the tenant default key (it has no setting store to ask again); told OFF, it serves it.</summary>
    [Fact]
    public async Task NB8b_Resolver_SwitchOnFromCaller_RefusesTenantDefault_WithoutAnySettingsRead()
    {
        var resolver = new ProviderKeyResolver(new TenantDefaultOnlyReader(), new ProviderKeyCache(TimeProvider.System, TimeSpan.FromSeconds(30)), NullLogger<ProviderKeyResolver>.Instance);

        var ex = await Assert.ThrowsAsync<ProviderKeyMissingException>(() => resolver.ResolveAsync(Guid.NewGuid(), Guid.NewGuid(), "anthropic", true, CancellationToken.None));
        var allowed = await resolver.ResolveAsync(Guid.NewGuid(), Guid.NewGuid(), "anthropic", false, CancellationToken.None);

        Assert.True(ex.ProjectKeyRequired);
        Assert.Equal(ProviderKeyScopeKind.TenantDefault, allowed.Scope);
    }

    /// <summary>NB-8b: the policy reads the switch once; with it read as ON, a switch that flips to OFF afterwards cannot make the call use the tenant default key.</summary>
    [Fact]
    public async Task NB8b_Policy_SwitchReadOnOnce_FlipAfterwardsDoesNotLeakTenantDefault()
    {
        var store = new FlippingSettingsStore();
        var resolver = new ProviderKeyResolver(new TenantDefaultOnlyReader(), new ProviderKeyCache(TimeProvider.System, TimeSpan.FromSeconds(30)), NullLogger<ProviderKeyResolver>.Instance);
        var client = new KeyedProviderStub("anthropic");
        var policy = new DefaultModelRoutingPolicy(
            new FixedRoutingTableProvider(new[] { new RoutingTableEntry("anthropic", "model-x") }),
            new ConfigurableCircuitBreakerGate(),
            new FixedProviderRegistry(new ILlmProviderClient[] { client }),
            resolver,
            store,
            NullLogger<DefaultModelRoutingPolicy>.Instance);

        var ex = await Assert.ThrowsAsync<ProviderKeyMissingException>(() => policy.ResolveAsync(Request()));

        Assert.True(ex.ProjectKeyRequired);
        Assert.Equal(1, store.Reads);
    }

    /// <summary>
    /// N-1: a cached tenant-default key (put there while the switch was off, possibly by another process) is refused when the caller says the switch
    /// is ON, and served when it says OFF.
    /// </summary>
    /// <remarks>
    /// Steps:
    /// 1. Seed a TenantDefault entry for (tenant, project, provider) directly in the cache.
    /// 2. Resolve with requireProjectKeys true: expect the project-key-required refusal.
    /// 3. Resolve with false: expect the cached tenant default.
    /// </remarks>
    [Fact]
    public async Task N1_Resolver_CachedTenantDefault_RefusedWhenSwitchOn_ServedWhenOff()
    {
        var cache = new ProviderKeyCache(TimeProvider.System, TimeSpan.FromSeconds(30));
        var tenant = Guid.NewGuid();
        var project = Guid.NewGuid();
        var seeded = new ResolvedProviderKey(new ProviderCredential(Guid.NewGuid(), FakeKey), ProviderKeyScopeKind.TenantDefault);
        Assert.True(cache.Set(tenant, project, "anthropic", seeded, cache.Generation));
        var resolver = new ProviderKeyResolver(new TenantDefaultOnlyReader(), cache, NullLogger<ProviderKeyResolver>.Instance);

        var ex = await Assert.ThrowsAsync<ProviderKeyMissingException>(() => resolver.ResolveAsync(tenant, project, "anthropic", true, CancellationToken.None));
        var served = await resolver.ResolveAsync(tenant, project, "anthropic", false, CancellationToken.None);

        Assert.True(ex.ProjectKeyRequired);
        Assert.Same(seeded, served);
    }

    /// <summary>R6: a resolve that read the old key before Invalidate returns it but does not cache it.</summary>
    [Fact]
    public async Task Resolver_InvalidateDuringRead_DoesNotRepopulateCache()
    {
        var cache = new ProviderKeyCache(TimeProvider.System, TimeSpan.FromSeconds(30));
        var reader = new GatedReader();
        var resolver = new ProviderKeyResolver(reader, cache, NullLogger<ProviderKeyResolver>.Instance);
        var tenant = Guid.NewGuid();
        var project = Guid.NewGuid();

        var pending = resolver.ResolveAsync(tenant, project, "anthropic", false, CancellationToken.None);
        await reader.ReadStarted;
        cache.Invalidate(tenant, "anthropic");
        reader.Release();
        var resolved = await pending;

        Assert.NotNull(resolved);
        Assert.Null(cache.TryGet(tenant, project, "anthropic"));
    }

    /// <summary>R6: with no invalidation in between, the resolved key is cached as before.</summary>
    [Fact]
    public async Task Resolver_NoInvalidation_CachesTheKey()
    {
        var cache = new ProviderKeyCache(TimeProvider.System, TimeSpan.FromSeconds(30));
        var reader = new GatedReader();
        reader.Release();
        var resolver = new ProviderKeyResolver(reader, cache, NullLogger<ProviderKeyResolver>.Instance);
        var tenant = Guid.NewGuid();
        var project = Guid.NewGuid();

        await resolver.ResolveAsync(tenant, project, "anthropic", false, CancellationToken.None);

        Assert.NotNull(cache.TryGet(tenant, project, "anthropic"));
    }

    /// <summary>R6: the cache itself refuses a Set made under a stale generation and accepts one under the current generation.</summary>
    [Fact]
    public void Cache_Set_WithStaleGeneration_IsDropped()
    {
        var cache = new ProviderKeyCache(TimeProvider.System, TimeSpan.FromSeconds(30));
        var key = new ResolvedProviderKey(new ProviderCredential(Guid.NewGuid(), FakeKey), ProviderKeyScopeKind.Project);
        var tenant = Guid.NewGuid();
        var before = cache.Generation;

        cache.Invalidate(tenant, null);

        Assert.False(cache.Set(tenant, null, "openai", key, before));
        Assert.Null(cache.TryGet(tenant, null, "openai"));
        Assert.True(cache.Set(tenant, null, "openai", key, cache.Generation));
        Assert.NotNull(cache.TryGet(tenant, null, "openai"));
    }

    /// <summary>R8: a prefix with no /data/ segment is refused by the Vault client, with a message that names the setting and not the value.</summary>
    [Theory]
    [InlineData("secret/llm-gateway-sentinel")]
    [InlineData("")]
    public void Vault_PrefixWithoutDataSegment_FailsFast_ValueFree(string prefix)
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            new VaultHttpProviderKeyVault(new HttpClient(), prefix, NullLogger<VaultHttpProviderKeyVault>.Instance));

        Assert.Contains("LlmGateway:Vault:SecretPathPrefix", ex.Message);
        Assert.DoesNotContain("sentinel", ex.Message);
    }

    /// <summary>R8: a KV v2 prefix is accepted, including a bare "mount/data".</summary>
    [Theory]
    [InlineData("secret/data/llm-gateway")]
    [InlineData("/secret/data/llm-gateway/")]
    [InlineData("secret/data")]
    public void Vault_PrefixWithDataSegment_IsAccepted(string prefix)
    {
        _ = new VaultHttpProviderKeyVault(new HttpClient(), prefix, NullLogger<VaultHttpProviderKeyVault>.Instance);
    }

    /// <summary>R8: host registration fails at startup (not at the first delete) for a Vault prefix with no /data/ segment.</summary>
    [Fact]
    public void AddLlmGateway_VaultPrefixWithoutData_FailsAtRegistration()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["LlmGateway:Vault:Address"] = "http://127.0.0.1:8200",
            ["LlmGateway:Vault:Token"] = "test-token-not-real",
            ["LlmGateway:Vault:SecretPathPrefix"] = "secret/llm-gateway"
        }).Build();

        var ex = Assert.Throws<InvalidOperationException>(() => new ServiceCollection().AddLlmGateway(configuration, "Server=unused;Database=unused"));

        Assert.Contains("SecretPathPrefix", ex.Message);
        Assert.DoesNotContain("test-token-not-real", ex.Message);
    }

    /// <summary>A network stand-in that returns a fixed Anthropic and OpenAI shaped reply.</summary>
    private sealed class OkNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            const string body = "{\"content\":[{\"type\":\"text\",\"text\":\"ok\"}],\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"ok\"}}],\"usage\":{\"input_tokens\":1,\"output_tokens\":1,\"prompt_tokens\":1,\"completion_tokens\":1}}";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    /// <summary>R2: a real call through each provider's HttpClient, with logging at Trace, leaves the fake key in no log line.</summary>
    [Fact]
    public async Task ProviderHttpClients_LogNoHeaders_EvenAtTrace()
    {
        var logs = new CapturingLoggerProvider();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(logs).SetMinimumLevel(LogLevel.Trace));
        services.AddAnthropicProviderClient();
        services.AddOpenAiProviderClient();
        services.AddHttpClient<AnthropicMessagesLlmProviderClient>().ConfigurePrimaryHttpMessageHandler(() => new OkNetwork());
        services.AddHttpClient<OpenAiChatCompletionsLlmProviderClient>().ConfigurePrimaryHttpMessageHandler(() => new OkNetwork());
        await using var provider = services.BuildServiceProvider();
        var credential = new ProviderCredential(Guid.NewGuid(), FakeKey);
        var request = new LlmRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "classification", new[] { new LlmMessage("user", "hi") }) { Credential = credential };

        await provider.GetRequiredService<AnthropicMessagesLlmProviderClient>().CompleteAsync(request, CancellationToken.None);
        await provider.GetRequiredService<OpenAiChatCompletionsLlmProviderClient>().CompleteAsync(request, CancellationToken.None);

        Assert.DoesNotContain(logs.Lines, line => line.Contains(FakeKey, StringComparison.Ordinal));
        Assert.DoesNotContain(logs.Lines, line => line.Contains("x-api-key", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(logs.Lines, line => line.Contains("Authorization", StringComparison.OrdinalIgnoreCase));
    }
}
