// File: LlmGatewayServiceTests.cs
// Pure unit tests of LlmGatewayService's own orchestration logic, isolated from every real
// collaborator via the hand-written fakes in Fakes/FakePipelineCollaborators.cs. These prove the
// Steps documented on ILlmGateway.CompleteAsync happen in the right order and produce the right
// caller-visible outcome, independent of Polly/EF/Observability/MultiTenancy - those real
// collaborators get their own dedicated test files (PollyCircuitBreakerGateTests,
// TokenBucketRateLimiterTests, Integration/CostLedgerRealDbIntegrationTests, etc.) and the
// FallbackChainTests file wires everything together end to end for the DoD's specific requirement.

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Services;
using AgentPlatform.LlmGateway.Domain.Enums;
using AgentPlatform.LlmGateway.Domain.Exceptions;
using AgentPlatform.LlmGateway.Infrastructure.ExternalServices;
using AgentPlatform.LlmGateway.Tests.Fakes;

using Microsoft.Extensions.Logging.Abstractions;

using Xunit;

namespace AgentPlatform.LlmGateway.Tests;

public sealed class LlmGatewayServiceTests
{
    /// <summary>Builds a minimal normalized request with one user message per supplied content string.</summary>
    /// <param name="messageContents">One or more message bodies, each becoming a "user"-role message.</param>
    /// <returns>The constructed <see cref="LlmRequest"/>.</returns>
    private static LlmRequest BuildRequest(params string[] messageContents) => new(
        RunId: Guid.NewGuid(),
        TenantId: Guid.NewGuid(),
        NodeId: Guid.NewGuid(),
        ComplexityHint: "classification",
        Messages: messageContents.Select(c => new LlmMessage("user", c)).ToArray());

    /// <summary>
    /// Proves Step 1 (redact) happens before Step 4 (the provider call): the fake provider client
    /// only ever sees the redactor's marked output, never the raw content this test supplied.
    /// </summary>
    [Fact]
    public async Task CompleteAsync_RedactsEveryMessage_BeforeTheProviderEverSeesTheRequest()
    {
        var redactor = new MarkingPromptRedactor();
        var providerClient = new FakeLlmProviderClient("fake-primary");
        var gateway = new LlmGatewayService(
            redactor,
            new FixedModelRoutingPolicy(_ => new ResolvedRoute(providerClient, "fake-model-v1")),
            new FixedRateLimiter(acquires: true),
            new PassthroughCircuitBreakerGate(),
            new FixedTenantTokenBudgetGuard(BudgetStatus.Ok),
            new RecordingTelemetryPublisher(),
            TimeSpan.FromSeconds(1),
            NullLogger<LlmGatewayService>.Instance);

        var request = BuildRequest("my secret is topsecret123456");
        await gateway.CompleteAsync(request, CancellationToken.None);

        Assert.Single(redactor.ReceivedContents);
        Assert.Equal("my secret is topsecret123456", redactor.ReceivedContents[0]);
        Assert.Single(providerClient.ReceivedRequests);
        Assert.Equal("[REDACTED]my secret is topsecret123456", providerClient.ReceivedRequests[0].Messages[0].Content);
    }

    /// <summary>
    /// Security review fix (blocking finding B2): the routing policy's resolved ModelId is what
    /// actually reaches the provider client, via the bound Metadata["model"] key - and it OVERWRITES
    /// any model a caller tried to request directly, so a tenant's configured routing/model-pinning
    /// decision cannot be bypassed by a caller simply setting its own Metadata["model"].
    /// </summary>
    [Fact]
    public async Task CompleteAsync_ResolvedRouteModelId_OverwritesAnyCallerSuppliedModelInMetadata()
    {
        var providerClient = new FakeLlmProviderClient("fake-primary");
        var gateway = new LlmGatewayService(
            new MarkingPromptRedactor(),
            new FixedModelRoutingPolicy(_ => new ResolvedRoute(providerClient, "tenant-pinned-model")),
            new FixedRateLimiter(acquires: true),
            new PassthroughCircuitBreakerGate(),
            new FixedTenantTokenBudgetGuard(BudgetStatus.Ok),
            new RecordingTelemetryPublisher(),
            TimeSpan.FromSeconds(1),
            NullLogger<LlmGatewayService>.Instance);

        var request = new LlmRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "classification",
            new[] { new LlmMessage("user", "hello") },
            Metadata: new Dictionary<string, string> { ["model"] = "caller-requested-expensive-model" });

        await gateway.CompleteAsync(request, CancellationToken.None);

        Assert.Single(providerClient.ReceivedRequests);
        Assert.Equal("tenant-pinned-model", providerClient.ReceivedRequests[0].Metadata!["model"]);
    }

    /// <summary>Step 3: a rate limiter that never acquires produces a graceful error response, never a raw thrown exception out of CompleteAsync.</summary>
    [Fact]
    public async Task CompleteAsync_RateLimitNeverAcquired_ReturnsErrorResponse_DoesNotThrow()
    {
        var providerClient = new FakeLlmProviderClient("fake-primary");
        var gateway = new LlmGatewayService(
            new MarkingPromptRedactor(),
            new FixedModelRoutingPolicy(_ => new ResolvedRoute(providerClient, "fake-model-v1")),
            new FixedRateLimiter(acquires: false),
            new PassthroughCircuitBreakerGate(),
            new FixedTenantTokenBudgetGuard(BudgetStatus.Ok),
            new RecordingTelemetryPublisher(),
            TimeSpan.FromMilliseconds(1),
            NullLogger<LlmGatewayService>.Instance);

        var response = await gateway.CompleteAsync(BuildRequest("hello"), CancellationToken.None);

        Assert.True(response.IsError);
        Assert.NotNull(response.ErrorMessage);
        Assert.Empty(providerClient.ReceivedRequests); // never reached the provider at all
    }

    /// <summary>No available provider (every fallback candidate circuit-broken) is also a graceful error response, not a raw exception escaping CompleteAsync.</summary>
    [Fact]
    public async Task CompleteAsync_NoAvailableProvider_ReturnsErrorResponse_DoesNotThrow()
    {
        var gateway = new LlmGatewayService(
            new MarkingPromptRedactor(),
            new FixedModelRoutingPolicy(_ => throw new NoAvailableLlmProviderException(new[] { "anthropic", "openai" })),
            new FixedRateLimiter(acquires: true),
            new PassthroughCircuitBreakerGate(),
            new FixedTenantTokenBudgetGuard(BudgetStatus.Ok),
            new RecordingTelemetryPublisher(),
            TimeSpan.FromSeconds(1),
            NullLogger<LlmGatewayService>.Instance);

        var response = await gateway.CompleteAsync(BuildRequest("hello"), CancellationToken.None);

        Assert.True(response.IsError);
        Assert.Contains("anthropic", response.ErrorMessage);
    }

    /// <summary>
    /// DoD: "A run's token budget being exceeded produces a result the caller can halt gracefully
    /// on, not a raw exception." The call's own content is still returned - only BudgetStatus signals the ceiling was hit.
    /// </summary>
    [Theory]
    [InlineData(BudgetStatus.TenantDailyBudgetExceeded)]
    [InlineData(BudgetStatus.RunBudgetExceeded)]
    public async Task CompleteAsync_BudgetExceeded_ReturnsContentWithStatusSet_NotAnException(BudgetStatus exceededStatus)
    {
        var providerClient = new FakeLlmProviderClient("fake-primary");
        var gateway = new LlmGatewayService(
            new MarkingPromptRedactor(),
            new FixedModelRoutingPolicy(_ => new ResolvedRoute(providerClient, "fake-model-v1")),
            new FixedRateLimiter(acquires: true),
            new PassthroughCircuitBreakerGate(),
            new FixedTenantTokenBudgetGuard(exceededStatus),
            new RecordingTelemetryPublisher(),
            TimeSpan.FromSeconds(1),
            NullLogger<LlmGatewayService>.Instance);

        var response = await gateway.CompleteAsync(BuildRequest("hello"), CancellationToken.None);

        Assert.False(response.IsError);
        Assert.Equal(exceededStatus, response.BudgetStatus);
        Assert.NotEmpty(response.CompletionText); // the call's own content is still returned
    }

    /// <summary>Step 6: telemetry is published on both the success path and every error path, per "regardless of success/failure."</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CompleteAsync_PublishesTelemetry_OnBothSuccessAndFailurePaths(bool simulateFailure)
    {
        var telemetryPublisher = new RecordingTelemetryPublisher();
        var providerClient = new FakeLlmProviderClient("fake-primary") { FaultCountRemaining = simulateFailure ? 1 : 0 };
        var gateway = new LlmGatewayService(
            new MarkingPromptRedactor(),
            new FixedModelRoutingPolicy(_ => new ResolvedRoute(providerClient, "fake-model-v1")),
            new FixedRateLimiter(acquires: true),
            new PassthroughCircuitBreakerGate(),
            new FixedTenantTokenBudgetGuard(BudgetStatus.Ok),
            telemetryPublisher,
            TimeSpan.FromSeconds(1),
            NullLogger<LlmGatewayService>.Instance);

        var response = await gateway.CompleteAsync(BuildRequest("hello"), CancellationToken.None);

        Assert.Equal(simulateFailure, response.IsError);
        Assert.Single(telemetryPublisher.PublishedCalls);
        Assert.Equal(response.IsError, telemetryPublisher.PublishedCalls[0].Response.IsError);
    }

    /// <summary>The request's node Guid is handed to the cost recording step, so the ledger row can carry it.</summary>
    [Fact]
    public async Task CompleteAsync_SuccessfulCall_PassesTheRequestNodeKeyToTheBudgetGuard()
    {
        var budgetGuard = new FixedTenantTokenBudgetGuard(BudgetStatus.Ok);
        var providerClient = new FakeLlmProviderClient("fake-primary");
        var gateway = new LlmGatewayService(
            new MarkingPromptRedactor(),
            new FixedModelRoutingPolicy(_ => new ResolvedRoute(providerClient, "fake-model-v1")),
            new FixedRateLimiter(acquires: true),
            new PassthroughCircuitBreakerGate(),
            budgetGuard,
            new RecordingTelemetryPublisher(),
            TimeSpan.FromSeconds(1),
            NullLogger<LlmGatewayService>.Instance);
        var request = BuildRequest("hello");

        await gateway.CompleteAsync(request, CancellationToken.None);

        Assert.Equal(new Guid?[] { request.NodeId }, budgetGuard.RecordedNodeKeys);
    }

    /// <summary>The budget guard is never consulted at all when the provider call itself fails - there is no successful call's tokens to record.</summary>
    [Fact]
    public async Task CompleteAsync_ProviderCallFails_NeverRecordsBudget()
    {
        var budgetGuard = new FixedTenantTokenBudgetGuard(BudgetStatus.Ok);
        var providerClient = new FakeLlmProviderClient("fake-primary") { FaultCountRemaining = 1 };
        var gateway = new LlmGatewayService(
            new MarkingPromptRedactor(),
            new FixedModelRoutingPolicy(_ => new ResolvedRoute(providerClient, "fake-model-v1")),
            new FixedRateLimiter(acquires: true),
            new PassthroughCircuitBreakerGate(),
            budgetGuard,
            new RecordingTelemetryPublisher(),
            TimeSpan.FromSeconds(1),
            NullLogger<LlmGatewayService>.Instance);

        var response = await gateway.CompleteAsync(BuildRequest("hello"), CancellationToken.None);

        Assert.True(response.IsError);
        Assert.Empty(budgetGuard.RecordedCalls);
    }

    /// <summary>
    /// Security review fix (blocking finding B5): a tenant/run already exhausted from prior calls
    /// is refused BEFORE any routing/rate-limiting/provider call is attempted - the provider client
    /// is never invoked at all, proving this is a genuine pre-call denial, not merely a post-call
    /// label on a call that still happened and was still billed.
    /// </summary>
    [Fact]
    public async Task CompleteAsync_AlreadyOverBudget_RefusesBeforeAnyProviderCall()
    {
        var providerClient = new FakeLlmProviderClient("fake-primary");
        var budgetGuard = new FixedTenantTokenBudgetGuard(checkStatus: BudgetStatus.TenantDailyBudgetExceeded, recordStatus: BudgetStatus.Ok);
        var telemetryPublisher = new RecordingTelemetryPublisher();
        var gateway = new LlmGatewayService(
            new MarkingPromptRedactor(),
            new FixedModelRoutingPolicy(_ => new ResolvedRoute(providerClient, "fake-model-v1")),
            new FixedRateLimiter(acquires: true),
            new PassthroughCircuitBreakerGate(),
            budgetGuard,
            telemetryPublisher,
            TimeSpan.FromSeconds(1),
            NullLogger<LlmGatewayService>.Instance);

        var response = await gateway.CompleteAsync(BuildRequest("hello"), CancellationToken.None);

        Assert.False(response.IsError); // a budget refusal is a graceful result, not an error
        Assert.Equal(BudgetStatus.TenantDailyBudgetExceeded, response.BudgetStatus);
        Assert.Empty(providerClient.ReceivedRequests); // the provider was never called - no cost was incurred
        Assert.Empty(budgetGuard.RecordedCalls); // RecordAndEvaluateAsync never ran either - nothing to record for a call that never happened
        Assert.Single(budgetGuard.CheckedCalls); // but the pre-call check WAS consulted
        Assert.Single(telemetryPublisher.PublishedCalls); // still observable via telemetry
    }
}
