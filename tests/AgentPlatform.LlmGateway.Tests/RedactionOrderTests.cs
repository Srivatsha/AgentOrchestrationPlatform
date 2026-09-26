// File: RedactionOrderTests.cs
// This chunk's Definition of Done, verified literally: "Redaction filter tested against a fixture
// list of known-sensitive field patterns, and proven to run before the outbound call (not just
// before logging)." Uses the REAL, shared AgentPlatform.Observability.Application.Services.
// DefaultRedactionFilter (via the real ObservabilityPromptRedactorAdapter - never a re-implemented
// copy, per this chunk's Do-not list) and proves the fixture's sensitive substrings never reach
// FakeLlmProviderClient.ReceivedRequests - the exact point a real HTTP adapter would build its
// outbound request body from, i.e. "before the outbound call," not merely before some later log line.

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Services;
using AgentPlatform.LlmGateway.Domain.Enums;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Tests.Fakes;

using AgentPlatform.Observability.Application.Services;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests;

public sealed class RedactionOrderTests
{
    /// <summary>The fixture list of known-sensitive field patterns this test proves are masked - one representative of each pattern DefaultRedactionFilter documents handling.</summary>
    public static IEnumerable<object[]> SensitiveFixtures => new[]
    {
        new object[] { "contact me at jane.doe@example.com for details", "jane.doe@example.com" },
        new object[] { "api_key: sk-liveSecretValue123", "sk-liveSecretValue123" },
        new object[] { "card number 4111 1111 1111 1111 was charged", "4111 1111 1111 1111" }
    };

    /// <summary>Every fixture's sensitive substring is masked by the real DefaultRedactionFilter before FakeLlmProviderClient ever sees the request - the point a real adapter would build its outbound HTTP body from.</summary>
    /// <param name="messageContent">The raw message content, containing one known-sensitive substring.</param>
    /// <param name="sensitiveSubstring">The substring that must never reach the provider client unredacted.</param>
    [Theory]
    [MemberData(nameof(SensitiveFixtures))]
    public async Task CompleteAsync_SensitiveContent_NeverReachesProviderClient_RedactedBeforeOutboundCall(string messageContent, string sensitiveSubstring)
    {
        var providerClient = new FakeLlmProviderClient("fake-primary");
        var gateway = new LlmGatewayService(
            new AgentPlatform.LlmGateway.Infrastructure.ExternalServices.ObservabilityPromptRedactorAdapter(new DefaultRedactionFilter()),
            new FixedModelRoutingPolicy(_ => new ResolvedRoute(providerClient, "fake-model-v1")),
            new FixedRateLimiter(acquires: true),
            new PassthroughCircuitBreakerGate(),
            new FixedTenantTokenBudgetGuard(BudgetStatus.Ok),
            new RecordingTelemetryPublisher(),
            TimeSpan.FromSeconds(1),
            NullLogger<LlmGatewayService>.Instance);

        var request = new LlmRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "classification", new[] { new LlmMessage("user", messageContent) });
        await gateway.CompleteAsync(request, CancellationToken.None);

        Assert.Single(providerClient.ReceivedRequests);
        var contentTheProviderActuallyReceived = providerClient.ReceivedRequests[0].Messages[0].Content;
        Assert.DoesNotContain(sensitiveSubstring, contentTheProviderActuallyReceived);
    }

    /// <summary>
    /// Security review fix (blocking finding B1): a message flagged IsSensitive is hard-masked even
    /// when its content matches none of DefaultRedactionFilter's own patterns (unlike the fixture
    /// list above, which happens to match a pattern) - proving the IsSensitive flag is a genuine,
    /// independent guarantee, not merely decorative.
    /// </summary>
    [Fact]
    public async Task CompleteAsync_IsSensitiveFlaggedContent_IsHardMasked_EvenWithNoMatchingRedactionPattern()
    {
        var providerClient = new FakeLlmProviderClient("fake-primary");
        var gateway = new LlmGatewayService(
            new AgentPlatform.LlmGateway.Infrastructure.ExternalServices.ObservabilityPromptRedactorAdapter(new DefaultRedactionFilter()),
            new FixedModelRoutingPolicy(_ => new ResolvedRoute(providerClient, "fake-model-v1")),
            new FixedRateLimiter(acquires: true),
            new PassthroughCircuitBreakerGate(),
            new FixedTenantTokenBudgetGuard(BudgetStatus.Ok),
            new RecordingTelemetryPublisher(),
            TimeSpan.FromSeconds(1),
            NullLogger<LlmGatewayService>.Instance);

        const string mainframeScreenScrape = "ACCT 00412 BAL 91,204.18 HOLDER MARGARET OKONKWO 41 PARKSIDE RD";
        var request = new LlmRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "classification",
            new[] { new LlmMessage("user", mainframeScreenScrape, IsSensitive: true) });
        await gateway.CompleteAsync(request, CancellationToken.None);

        Assert.Single(providerClient.ReceivedRequests);
        var contentTheProviderActuallyReceived = providerClient.ReceivedRequests[0].Messages[0].Content;
        Assert.DoesNotContain("MARGARET OKONKWO", contentTheProviderActuallyReceived);
        Assert.DoesNotContain("91,204.18", contentTheProviderActuallyReceived);
    }

    /// <summary>Redaction is idempotent and content-preserving for text with nothing sensitive in it - proves the filter doesn't over-redact ordinary prose.</summary>
    [Fact]
    public async Task CompleteAsync_NonSensitiveContent_ReachesProviderClient_Unchanged()
    {
        var providerClient = new FakeLlmProviderClient("fake-primary");
        var gateway = new LlmGatewayService(
            new AgentPlatform.LlmGateway.Infrastructure.ExternalServices.ObservabilityPromptRedactorAdapter(new DefaultRedactionFilter()),
            new FixedModelRoutingPolicy(_ => new ResolvedRoute(providerClient, "fake-model-v1")),
            new FixedRateLimiter(acquires: true),
            new PassthroughCircuitBreakerGate(),
            new FixedTenantTokenBudgetGuard(BudgetStatus.Ok),
            new RecordingTelemetryPublisher(),
            TimeSpan.FromSeconds(1),
            NullLogger<LlmGatewayService>.Instance);

        var request = new LlmRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "classification", new[] { new LlmMessage("user", "please summarize the quarterly report") });
        await gateway.CompleteAsync(request, CancellationToken.None);

        Assert.Equal("please summarize the quarterly report", providerClient.ReceivedRequests[0].Messages[0].Content);
    }
}
