// File: PerProjectKeyPipelineTests.cs
// End-to-end tests of the LLM Gateway pipeline with the REAL key resolver, REAL SQL key store, REAL
// DefaultModelRoutingPolicy, REAL provider client (Anthropic) and REAL ProviderApiKeyDelegatingHandler, over
// the test database, with only the network replaced by a capturing HttpMessageHandler. They prove that two
// projects' calls go out with their OWN keys (including concurrently), that a missing key is refused with the
// ProviderKeyMissing category before any HTTP call (and falls through to a key-free candidate), that the
// cost ledger row carries project, user and key reference but never a key, and that a tenant's priced chain
// entry sets the cost.

using System.Net;
using System.Text;

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Application.Services;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Infrastructure.Persistence;
using AgentPlatform.LlmGateway.Tests.Fakes;
using AgentPlatform.MultiTenancy.Infrastructure.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests.Integration;

public sealed class PerProjectKeyPipelineTests : IClassFixture<LlmKeysFixture>
{
    private const string AnthropicReply = "{\"content\":[{\"type\":\"text\",\"text\":\"ok\"}],\"usage\":{\"input_tokens\":1000,\"output_tokens\":500}}";

    private readonly LlmKeysFixture _fx;

    public PerProjectKeyPipelineTests(LlmKeysFixture fixture) => _fx = fixture;

    /// <summary>Replaces the network: records the x-api-key header and the prompt of every request.</summary>
    private sealed class CapturingNetwork : HttpMessageHandler
    {
        private readonly List<(string? Key, string Body)> _seen = new();

        public IReadOnlyList<(string? Key, string Body)> Seen { get { lock (_seen) { return _seen.ToList(); } } }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var key = request.Headers.TryGetValues("x-api-key", out var values) ? values.Single() : null;
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            lock (_seen)
            {
                _seen.Add((key, body));
            }

            await Task.Delay(Random.Shared.Next(1, 15), cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(AnthropicReply, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class IdentityRedactor : IPromptRedactor
    {
        public string Redact(string content) => content;
    }

    private static AnthropicMessagesLlmProviderClient BuildAnthropic(CapturingNetwork network)
    {
        var handler = new ProviderApiKeyDelegatingHandler("anthropic", (request, key) =>
        {
            request.Headers.Add("x-api-key", key);
            request.Headers.Add("anthropic-version", "2023-06-01");
        })
        { InnerHandler = network };
        return new AnthropicMessagesLlmProviderClient(new HttpClient(handler) { BaseAddress = new Uri("https://api.anthropic.com") }, NullLogger<AnthropicMessagesLlmProviderClient>.Instance);
    }

    /// <summary>Builds a gateway with the real resolver, policy and (optionally real) ledger guard. One per call: the guard's DbContext is not thread-safe.</summary>
    private LlmGatewayService BuildGateway(LlmKeysGraph graph, ITenantRoutingTableProvider routing, ILlmProviderClient[] clients, bool realLedger)
    {
        ITenantTokenBudgetGuard guard;
        if (realLedger)
        {
            var ledgerOptions = new DbContextOptionsBuilder<CostLedgerDbContext>().UseSqlServer(LlmKeysFixture.ConnectionString).Options;
            var quotaOptions = new DbContextOptionsBuilder<TenantQuotaDbContext>().UseSqlServer(LlmKeysFixture.ConnectionString).Options;
            guard = new EfTenantTokenBudgetGuard(new CostLedgerDbContext(ledgerOptions), new TenantQuotaService(new TenantQuotaDbContext(quotaOptions)), TimeProvider.System);
        }
        else
        {
            guard = new FixedTenantTokenBudgetGuard(AgentPlatform.LlmGateway.Domain.Enums.BudgetStatus.Ok);
        }

        var policy = new DefaultModelRoutingPolicy(routing, new PassthroughCircuitBreakerGate(), new FixedProviderRegistry(clients), graph.Resolver, graph.Settings, NullLogger<DefaultModelRoutingPolicy>.Instance);
        return new LlmGatewayService(new IdentityRedactor(), policy, new FixedRateLimiter(true), new PassthroughCircuitBreakerGate(), guard,
            new RecordingTelemetryPublisher(), TimeSpan.FromSeconds(1), NullLogger<LlmGatewayService>.Instance);
    }

    private static LlmRequest Request(Guid tenant, Guid? project, Guid? user, string label) =>
        new(null, tenant, Guid.NewGuid(), "classification", new[] { new LlmMessage("user", label) }, ProjectId: project, UserId: user);

    /// <summary>Two projects, each with its own key, call concurrently: every request carries exactly its own project's key.</summary>
    [Fact]
    public async Task TwoProjectsCallingConcurrently_EachCallGoesOutWithItsOwnKey()
    {
        var graph = _fx.BuildGraph();
        var tenant = Guid.NewGuid();
        await LlmKeysFixture.ExecuteAsync(
            @"INSERT INTO tenancy.Tenants (TenantId, Name, DataResidencyRegion, CreatedAt) VALUES (@p0, @p1, 'us-dev', SYSUTCDATETIME());
              INSERT INTO tenancy.TenantQuotas (TenantId, MaxActiveRuns, MaxTokensPerDay, MaxCredentialLeasesPerHour) VALUES (@p0, 50, 50000000, 500);",
            tenant, $"LlmKeys Pipe {tenant:N}");
        var projectOne = Guid.NewGuid();
        var projectTwo = Guid.NewGuid();
        foreach (var project in new[] { projectOne, projectTwo })
        {
            await LlmKeysFixture.ExecuteAsync(
                "INSERT INTO projects.Projects (ProjectId, TenantId, Name, Description, StatusId, CreatedBy, CreatedAt) VALUES (@p0, @p1, @p2, 'pipe', 1, @p3, SYSUTCDATETIME())",
                project, tenant, $"P {project:N}", LlmKeysFixture.DevUserId);
        }

        var keyOne = await graph.Admin.SetAsync(new ProviderKeyScope(tenant, projectOne), "anthropic", LlmKeysFixture.FakeKeyA1, LlmKeysFixture.DevUserId, CancellationToken.None);
        var keyTwo = await graph.Admin.SetAsync(new ProviderKeyScope(tenant, projectTwo), "anthropic", LlmKeysFixture.FakeKeyA2, LlmKeysFixture.DevUserId, CancellationToken.None);

        var network = new CapturingNetwork();
        var anthropic = BuildAnthropic(network);
        var routing = new FixedRoutingTableProvider(new RoutingTableEntry("anthropic", "claude-sonnet-5-5"));

        var tasks = Enumerable.Range(0, 40).Select(i => Task.Run(async () =>
        {
            var useOne = i % 2 == 0;
            var gateway = BuildGateway(graph, routing, new ILlmProviderClient[] { anthropic }, realLedger: true);
            var response = await gateway.CompleteAsync(
                Request(tenant, useOne ? projectOne : projectTwo, LlmKeysFixture.DevUserId, useOne ? $"label-one-{i}" : $"label-two-{i}"), CancellationToken.None);
            return (useOne, response);
        })).ToArray();
        var results = await Task.WhenAll(tasks);

        Assert.All(results, r => Assert.False(r.response.IsError, r.response.ErrorMessage));
        Assert.Equal(40, network.Seen.Count);
        foreach (var (key, body) in network.Seen)
        {
            if (body.Contains("label-one-", StringComparison.Ordinal))
            {
                Assert.Equal(LlmKeysFixture.FakeKeyA1, key);
            }
            else
            {
                Assert.Contains("label-two-", body);
                Assert.Equal(LlmKeysFixture.FakeKeyA2, key);
            }
        }

        Assert.All(results.Where(r => r.useOne), r => Assert.Equal(keyOne.ProviderKeyId, r.response.ProviderKeyRef));
        Assert.All(results.Where(r => !r.useOne), r => Assert.Equal(keyTwo.ProviderKeyId, r.response.ProviderKeyRef));

        // The ledger rows carry project, user and the opaque key reference, never a key.
        Assert.Equal(20, await LlmKeysFixture.ScalarAsync<int>(
            "SELECT COUNT(*) FROM observability.CostLedger WHERE TenantId = @p0 AND ProjectId = @p1 AND UserId = @p2 AND ProviderKeyRef = @p3", tenant, projectOne, LlmKeysFixture.DevUserId, keyOne.ProviderKeyId!.Value));
        Assert.Equal(20, await LlmKeysFixture.ScalarAsync<int>(
            "SELECT COUNT(*) FROM observability.CostLedger WHERE TenantId = @p0 AND ProjectId = @p1 AND UserId = @p2 AND ProviderKeyRef = @p3", tenant, projectTwo, LlmKeysFixture.DevUserId, keyTwo.ProviderKeyId!.Value));
    }

    /// <summary>No key anywhere: the call is refused with category ProviderKeyMissing and nothing goes over the network.</summary>
    [Fact]
    public async Task NoKey_RefusesWithCategory_AndMakesNoHttpCall()
    {
        var graph = _fx.BuildGraph();
        var network = new CapturingNetwork();
        var gateway = BuildGateway(graph, new FixedRoutingTableProvider(new RoutingTableEntry("anthropic", "claude-sonnet-5-5")), new ILlmProviderClient[] { BuildAnthropic(network) }, realLedger: false);

        var response = await gateway.CompleteAsync(Request(Guid.NewGuid(), Guid.NewGuid(), null, "hello"), CancellationToken.None);

        Assert.True(response.IsError);
        Assert.Equal("ProviderKeyMissing", response.ErrorCategory);
        Assert.Contains("anthropic", response.ErrorMessage);
        Assert.Empty(network.Seen);
    }

    /// <summary>Decision: a missing key on one chain entry makes it unavailable and the next entry is tried; the call is refused only when no entry is usable.</summary>
    [Fact]
    public async Task MissingKeyOnFirstEntry_FallsThroughToKeyFreeCandidate()
    {
        var graph = _fx.BuildGraph();
        var network = new CapturingNetwork();
        var fake = new FakeLlmProviderClient("fake-provider");
        var gateway = BuildGateway(
            graph,
            new FixedRoutingTableProvider(new RoutingTableEntry("anthropic", "claude-sonnet-5-5"), new RoutingTableEntry("fake-provider", "fake-model-v1")),
            new ILlmProviderClient[] { BuildAnthropic(network), fake },
            realLedger: false);

        var response = await gateway.CompleteAsync(Request(Guid.NewGuid(), null, null, "hello"), CancellationToken.None);

        Assert.False(response.IsError);
        Assert.Equal("fake-provider", response.ProviderId);
        Assert.Null(response.ProviderKeyRef);
        Assert.Empty(network.Seen);
        Assert.Single(fake.ReceivedRequests);
        Assert.Null(fake.ReceivedRequests[0].Credential);
    }

    /// <summary>A chain entry with prices sets the cost from the tenant's own table (per 1,000 tokens), not the client rate card.</summary>
    [Fact]
    public async Task PricedChainEntry_ComputesCostFromTheTenantTable()
    {
        var graph = _fx.BuildGraph();
        var tenant = _fx.TenantA;
        await graph.Admin.SetAsync(new ProviderKeyScope(tenant, null), "anthropic", LlmKeysFixture.FakeTenantKey, LlmKeysFixture.DevUserId, CancellationToken.None);
        var network = new CapturingNetwork();
        var gateway = BuildGateway(
            graph,
            new FixedRoutingTableProvider(new RoutingTableEntry("anthropic", "claude-sonnet-5-5", null, 0.002m, 0.01m)),
            new ILlmProviderClient[] { BuildAnthropic(network) },
            realLedger: false);

        var response = await gateway.CompleteAsync(Request(tenant, null, null, "price me"), CancellationToken.None);

        // 1000 input tokens * 0.002 / 1000 + 500 output tokens * 0.01 / 1000 = 0.002 + 0.005
        Assert.Equal(0.007m, response.CostUsd);
        Assert.Equal(LlmKeysFixture.FakeTenantKey, network.Seen.Single().Key);
    }

    /// <summary>The handler refuses to send a request that carries no credential (never unauthenticated, never another key).</summary>
    [Fact]
    public async Task Handler_WithoutCredential_RefusesToSend()
    {
        var network = new CapturingNetwork();
        var handler = new ProviderApiKeyDelegatingHandler("anthropic", (r, k) => r.Headers.Add("x-api-key", k)) { InnerHandler = network };
        using var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.anthropic.com") };

        await Assert.ThrowsAsync<AgentPlatform.LlmGateway.Domain.Exceptions.LlmProviderCallException>(() => client.PostAsync("v1/messages", new StringContent("{}")));

        Assert.Empty(network.Seen);
    }

    /// <summary>A request's ToString never prints the credential.</summary>
    [Fact]
    public void Request_ToString_DoesNotPrintTheCredential()
    {
        var request = Request(Guid.NewGuid(), Guid.NewGuid(), null, "hi") with { Credential = new ProviderCredential(Guid.NewGuid(), LlmKeysFixture.FakeKeyA1) };

        Assert.DoesNotContain(LlmKeysFixture.FakeKeyA1, request.ToString());
    }
}
