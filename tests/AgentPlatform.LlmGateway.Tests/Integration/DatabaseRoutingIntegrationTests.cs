// File: DatabaseRoutingIntegrationTests.cs
// Real-database tests of the tenant routing table (spec section 9): the SQL route store and the database
// routing provider with its cache, driven through the routing admin service. They prove that switching the
// model behind an alias is one replace and the NEXT call uses it (cache cleared), that disabled entries are
// skipped, that an unknown alias is refused, that a tenant with no rows falls back to the appsettings
// behaviour unchanged, that tenants cannot see each other's routes, and that invalid chains are rejected.

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Application.Services;
using AgentPlatform.LlmGateway.Domain.Exceptions;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Tests.Fakes;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests.Integration;

public sealed class DatabaseRoutingIntegrationTests : IClassFixture<LlmKeysFixture>
{
    private readonly LlmKeysFixture _fx;

    public DatabaseRoutingIntegrationTests(LlmKeysFixture fixture) => _fx = fixture;

    private static RouteChainEntryInput Entry(string provider, string model, bool enabled = true, decimal? input = null, decimal? output = null) =>
        new(provider, model, null, input, output, enabled);

    private static async Task<Guid> NewTenantAsync()
    {
        var tenant = Guid.NewGuid();
        await LlmKeysFixture.ExecuteAsync(
            @"INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion, CreatedAt) VALUES (@p0, @p1, 'us-dev', SYSUTCDATETIME());
              INSERT INTO tenancy.TenantQuotas (TenantId, MaxActiveRuns, MaxTokensPerDay, MaxCredentialLeasesPerHour) VALUES (@p0, 50, 50000000, 500);",
            tenant, $"LlmKeys R {tenant:N}");
        return tenant;
    }

    /// <summary>Switching the model behind "standard" is one replace, and the very next call resolves the new model (the cache is cleared).</summary>
    [Fact]
    public async Task ReplaceChain_NextCallUsesTheNewModel()
    {
        var graph = _fx.BuildGraph();
        var tenant = await NewTenantAsync();
        await graph.RoutingAdmin.CreateAsync(tenant, "Alias", "standard", new[] { Entry("fake-provider", "model-one", input: 0.001m, output: 0.002m) }, LlmKeysFixture.DevUserId, CancellationToken.None);
        await graph.RoutingAdmin.CreateAsync(tenant, "ComplexityHint", "default", new[] { Entry("fake-provider", "hint-model") }, LlmKeysFixture.DevUserId, CancellationToken.None);

        var fake = new FakeLlmProviderClient("fake-provider");
        var policy = new DefaultModelRoutingPolicy(graph.Routing, new PassthroughCircuitBreakerGate(), new FixedProviderRegistry(fake), new ThrowingKeyResolver(), new FixedSettingsStore(false), NullLogger<DefaultModelRoutingPolicy>.Instance);
        LlmRequest AliasRequest() => new(null, tenant, Guid.NewGuid(), "classification", new[] { new LlmMessage("user", "x") }, ModelAlias: "standard");

        var before = await policy.ResolveAsync(AliasRequest());
        Assert.Equal("model-one", before.ModelId);
        Assert.Equal(0.001m, before.Entry!.InputPricePer1KUsd);

        await graph.RoutingAdmin.ReplaceChainAsync(tenant, "Alias", "standard", new[] { Entry("fake-provider", "model-two") }, LlmKeysFixture.DevUserId, CancellationToken.None);

        var after = await policy.ResolveAsync(AliasRequest());
        Assert.Equal("model-two", after.ModelId);
        Assert.Null(after.Entry!.InputPricePer1KUsd);

        // A complexity-hint request still uses the tenant's default hint route.
        var hinted = await policy.ResolveAsync(new LlmRequest(null, tenant, Guid.NewGuid(), "no-such-hint", new[] { new LlmMessage("user", "x") }));
        Assert.Equal("hint-model", hinted.ModelId);
    }

    /// <summary>A disabled entry is skipped, ordering is by position, and an unknown alias is refused.</summary>
    [Fact]
    public async Task Chain_SkipsDisabled_KeepsOrder_AndUnknownAliasIsRefused()
    {
        var graph = _fx.BuildGraph();
        var tenant = await NewTenantAsync();
        await graph.RoutingAdmin.CreateAsync(tenant, "Alias", "high-accuracy",
            new[] { Entry("openai", "disabled-first", enabled: false), Entry("anthropic", "second"), Entry("fake-provider", "third") },
            LlmKeysFixture.DevUserId, CancellationToken.None);

        var chain = await graph.Routing.GetAliasChainAsync(tenant, "high-accuracy");

        Assert.Equal(new[] { "second", "third" }, chain!.Select(e => e.ModelId));
        Assert.Null(await graph.Routing.GetAliasChainAsync(tenant, "unknown-alias"));

        var fake = new FakeLlmProviderClient("fake-provider");
        var policy = new DefaultModelRoutingPolicy(graph.Routing, new PassthroughCircuitBreakerGate(), new FixedProviderRegistry(fake), new ThrowingKeyResolver(), new FixedSettingsStore(false), NullLogger<DefaultModelRoutingPolicy>.Instance);
        await Assert.ThrowsAsync<NoAvailableLlmProviderException>(() =>
            policy.ResolveAsync(new LlmRequest(null, tenant, Guid.NewGuid(), "x", new[] { new LlmMessage("user", "x") }, ModelAlias: "unknown-alias")));
    }

    /// <summary>A tenant with no routing rows keeps today's appsettings behaviour (alias and hint chains).</summary>
    [Fact]
    public async Task TenantWithNoRows_FallsBackToAppSettings()
    {
        var graph = _fx.BuildGraph();

        var alias = await graph.Routing.GetAliasChainAsync(_fx.TenantNoRows, "standard");
        var hint = await graph.Routing.GetFallbackChainAsync(_fx.TenantNoRows, "anything");

        Assert.Equal("appsettings-standard", alias!.Single().ModelId);
        Assert.Equal("appsettings-model", hint.Single().ModelId);
        Assert.Null(await graph.Routing.GetAliasChainAsync(_fx.TenantNoRows, "not-configured"));
    }

    /// <summary>One tenant's routes are invisible to another, in the store and in the provider.</summary>
    [Fact]
    public async Task Routes_AreTenantScoped()
    {
        var graph = _fx.BuildGraph();
        var tenantOne = await NewTenantAsync();
        var tenantTwo = await NewTenantAsync();
        await graph.RoutingAdmin.CreateAsync(tenantOne, "Alias", "secret-alias", new[] { Entry("anthropic", "only-for-one") }, LlmKeysFixture.DevUserId, CancellationToken.None);

        Assert.Empty(await graph.RoutingAdmin.ListAsync(tenantTwo, CancellationToken.None));
        Assert.Single(await graph.RoutingAdmin.ListAsync(tenantOne, CancellationToken.None));
        await Assert.ThrowsAsync<RouteNotFoundException>(() =>
            graph.RoutingAdmin.ReplaceChainAsync(tenantTwo, "Alias", "secret-alias", new[] { Entry("anthropic", "hijack") }, LlmKeysFixture.DevUserId, CancellationToken.None));
        Assert.False(await graph.RoutingAdmin.DeleteAsync(tenantTwo, "Alias", "secret-alias", LlmKeysFixture.DevUserId, CancellationToken.None));
        Assert.Equal("only-for-one", (await graph.Routing.GetAliasChainAsync(tenantOne, "secret-alias"))!.Single().ModelId);
    }

    /// <summary>Invalid chains are rejected with a field-naming message; duplicates conflict; delete removes.</summary>
    [Fact]
    public async Task Validation_Conflict_AndDelete()
    {
        var graph = _fx.BuildGraph();
        var tenant = await NewTenantAsync();
        var actor = LlmKeysFixture.DevUserId;

        await Assert.ThrowsAsync<RoutingValidationException>(() => graph.RoutingAdmin.CreateAsync(tenant, "Alias", "a", Array.Empty<RouteChainEntryInput>(), actor, CancellationToken.None));
        await Assert.ThrowsAsync<RoutingValidationException>(() => graph.RoutingAdmin.CreateAsync(tenant, "Alias", "a", new[] { Entry("not-a-provider", "m") }, actor, CancellationToken.None));
        await Assert.ThrowsAsync<RoutingValidationException>(() => graph.RoutingAdmin.CreateAsync(tenant, "Alias", "a", new[] { Entry("anthropic", "  ") }, actor, CancellationToken.None));
        await Assert.ThrowsAsync<RoutingValidationException>(() => graph.RoutingAdmin.CreateAsync(tenant, "Alias", "a", new[] { Entry("anthropic", "m", input: -0.1m, output: 0m) }, actor, CancellationToken.None));
        await Assert.ThrowsAsync<RoutingValidationException>(() => graph.RoutingAdmin.CreateAsync(tenant, "Alias", "a", new[] { Entry("anthropic", "m", enabled: false) }, actor, CancellationToken.None));
        await Assert.ThrowsAsync<RoutingValidationException>(() => graph.RoutingAdmin.CreateAsync(tenant, "Other", "a", new[] { Entry("anthropic", "m") }, actor, CancellationToken.None));
        await Assert.ThrowsAsync<RoutingValidationException>(() => graph.RoutingAdmin.CreateAsync(tenant, "Alias", "bad key!", new[] { Entry("anthropic", "m") }, actor, CancellationToken.None));
        Assert.Empty(await graph.RoutingAdmin.ListAsync(tenant, CancellationToken.None));

        var created = await graph.RoutingAdmin.CreateAsync(tenant, "Alias", "a", new[] { Entry("anthropic", "m1"), Entry("openai", "m2") }, actor, CancellationToken.None);
        Assert.Equal(new[] { "m1", "m2" }, created.Chain.Select(c => c.ModelId));
        await Assert.ThrowsAsync<RouteAlreadyExistsException>(() => graph.RoutingAdmin.CreateAsync(tenant, "Alias", "a", new[] { Entry("anthropic", "m3") }, actor, CancellationToken.None));

        Assert.True(await graph.RoutingAdmin.DeleteAsync(tenant, "Alias", "a", actor, CancellationToken.None));
        Assert.Empty(await graph.RoutingAdmin.ListAsync(tenant, CancellationToken.None));
    }
}
