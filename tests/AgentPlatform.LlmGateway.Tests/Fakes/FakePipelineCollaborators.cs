// File: FakePipelineCollaborators.cs
// Lightweight, hand-written test doubles (no mocking framework dependency) for
// LlmGatewayServiceTests - each fake lets one test isolate exactly one pipeline concern
// (redaction, routing, rate limiting, circuit breaking, budget, telemetry) without needing the
// real Observability/MultiTenancy/Polly/EF machinery those concerns are backed by in production.
// Grouped in one file since each is a handful of lines with a single, obvious job - splitting them
// into six near-empty files would work against readability, not for it.

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Domain.Enums;

namespace AgentPlatform.LlmGateway.Tests.Fakes;

/// <summary>A redactor that deterministically marks every message it processes, so a test can prove where in the pipeline a given piece of content has (or hasn't) passed through it.</summary>
public sealed class MarkingPromptRedactor : IPromptRedactor
{
    /// <summary>Every piece of content this redactor has been asked to redact, in call order.</summary>
    public List<string> ReceivedContents { get; } = new();

    /// <inheritdoc/>
    public string Redact(string content)
    {
        ReceivedContents.Add(content);
        return $"[REDACTED]{content}";
    }
}

/// <summary>A routing policy that always resolves to a caller-supplied fixed route, or throws a caller-supplied exception.</summary>
public sealed class FixedModelRoutingPolicy : IModelRoutingPolicy
{
    private readonly Func<LlmRequest, ResolvedRoute> _resolve;

    /// <summary>Creates the fake over a resolution function - pass one that throws to simulate <see cref="AgentPlatform.LlmGateway.Domain.Exceptions.NoAvailableLlmProviderException"/>.</summary>
    public FixedModelRoutingPolicy(Func<LlmRequest, ResolvedRoute> resolve) => _resolve = resolve;

    /// <inheritdoc/>
    public Task<ResolvedRoute> ResolveAsync(LlmRequest request) => Task.FromResult(_resolve(request));
}

/// <summary>A rate limiter whose acquisition outcome is fixed per test.</summary>
public sealed class FixedRateLimiter : IRateLimiter
{
    private readonly bool _acquires;

    /// <summary>Creates the fake with a fixed acquisition outcome.</summary>
    public FixedRateLimiter(bool acquires) => _acquires = acquires;

    /// <inheritdoc/>
    public Task<bool> TryAcquireAsync(string providerId, TimeSpan maxWait, CancellationToken ct) => Task.FromResult(_acquires);
}

/// <summary>A circuit breaker gate that always executes the given action directly - no breaker state tracked.</summary>
public sealed class PassthroughCircuitBreakerGate : ICircuitBreakerGate
{
    /// <inheritdoc/>
    public bool IsOpen(string providerId) => false;

    /// <inheritdoc/>
    public Task<T> ExecuteAsync<T>(string providerId, Func<CancellationToken, Task<T>> action, CancellationToken ct) => action(ct);
}

/// <summary>
/// A budget guard that returns caller-supplied fixed statuses without touching any database -
/// one for the pre-call <see cref="CheckBudgetAsync"/> check, one for the post-call
/// <see cref="RecordAndEvaluateAsync"/> record+evaluate, so a test can model "this call is what
/// tips the budget over" (check=Ok, record=exceeded) separately from "this tenant/run was already
/// over budget before this call even started" (check=exceeded).
/// </summary>
public sealed class FixedTenantTokenBudgetGuard : ITenantTokenBudgetGuard
{
    private readonly BudgetStatus _checkStatus;
    private readonly BudgetStatus _recordStatus;

    /// <summary>Every call this guard has recorded, for assertions on what the Gateway reported.</summary>
    public List<(Guid TenantId, Guid? RunId, int PromptTokens, int CompletionTokens)> RecordedCalls { get; } = new();
    /// <summary>The node key each recorded call carried, in call order.</summary>
    public List<Guid?> RecordedNodeKeys { get; } = new();

    /// <summary>Every pre-call check this guard has answered, for assertions on whether the Gateway consulted it.</summary>
    public List<(Guid TenantId, Guid? RunId)> CheckedCalls { get; } = new();

    /// <summary>Creates the fake, using the same status for both the pre-call check and the post-call record+evaluate (the common case: nothing is exceeded until this test's own scripted outcome, whichever call site produces it).</summary>
    /// <param name="status">The status both <see cref="CheckBudgetAsync"/> and <see cref="RecordAndEvaluateAsync"/> return.</param>
    public FixedTenantTokenBudgetGuard(BudgetStatus status) : this(BudgetStatus.Ok, status)
    {
    }

    /// <summary>Creates the fake with independently fixed pre-call and post-call statuses.</summary>
    /// <param name="checkStatus">The status <see cref="CheckBudgetAsync"/> returns.</param>
    /// <param name="recordStatus">The status <see cref="RecordAndEvaluateAsync"/> returns.</param>
    public FixedTenantTokenBudgetGuard(BudgetStatus checkStatus, BudgetStatus recordStatus)
    {
        _checkStatus = checkStatus;
        _recordStatus = recordStatus;
    }

    /// <inheritdoc/>
    public Task<BudgetStatus> CheckBudgetAsync(Guid tenantId, Guid? runId, long? runTokenBudgetTokens, CancellationToken ct)
    {
        CheckedCalls.Add((tenantId, runId));
        return Task.FromResult(_checkStatus);
    }

    /// <inheritdoc/>
    public Task<BudgetStatus> RecordAndEvaluateAsync(Guid tenantId, Guid? runId, string provider, string model, int promptTokens, int completionTokens, decimal costUsd, long? runTokenBudgetTokens, Guid? nodeKey, CancellationToken ct, Guid? projectId = null, Guid? userId = null, Guid? providerKeyRef = null, int cacheReadTokens = 0, int cacheWriteTokens = 0)
    {
        RecordedCalls.Add((tenantId, runId, promptTokens, completionTokens));
        RecordedNodeKeys.Add(nodeKey);
        return Task.FromResult(_recordStatus);
    }
}

/// <summary>A telemetry publisher that records every call instead of emitting a real span.</summary>
public sealed class RecordingTelemetryPublisher : ILlmCallTelemetryPublisher
{
    /// <summary>Every (request, response) pair this publisher has been asked to publish, in call order.</summary>
    public List<(LlmRequest Request, LlmResponse Response)> PublishedCalls { get; } = new();

    /// <inheritdoc/>
    public void Publish(LlmRequest request, LlmResponse response) => PublishedCalls.Add((request, response));
}
