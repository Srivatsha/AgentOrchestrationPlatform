// File: FakeLlmProviderClient.cs
// The real, deterministic ILlmProviderClient this environment's Gateway-level tests actually run
// against end to end - per this chunk's dispatch brief: "no real Anthropic/OpenAI/Azure OpenAI API
// key is configured in this environment. Build ILlmProviderClient as a real, correct interface,
// with a real fake/deterministic implementation for testing the Gateway's routing/rate-limiting/
// redaction/budget logic end to end - that's the part that matters and is fully testable without a
// live key." This is NOT a mock object (no test-framework mocking library involved) - it is a
// real, fully-functional implementation of the same public contract every real adapter implements,
// with deterministic, input-derived token counts/cost so assertions never depend on wall-clock or
// randomness, and configurable fault injection so the fallback-chain/circuit-breaker DoD tests can
// simulate a primary-provider outage deterministically.

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Domain.Enums;
using AgentPlatform.LlmGateway.Domain.Exceptions;

namespace AgentPlatform.LlmGateway.Infrastructure.ExternalServices;

/// <summary>
/// A real, deterministic <see cref="ILlmProviderClient"/> for exercising the Gateway's own
/// pipeline logic without any live provider. Every call is recorded in <see cref="ReceivedRequests"/>
/// so tests can assert exactly what reached "the network" (e.g. to prove redaction ran first).
/// </summary>
public sealed class FakeLlmProviderClient : ILlmProviderClient
{
    private readonly List<LlmRequest> _receivedRequests = new();
    private int _faultCallCount;

    /// <inheritdoc/>
    public string ProviderId { get; }

    /// <summary>The fake provider authenticates nothing, so the Gateway never resolves a key for it.</summary>
    public bool RequiresApiKey => false;

    /// <summary>The model id this fake reports back on every successful call.</summary>
    public string ModelId { get; }

    /// <summary>
    /// When set, the next <paramref name="FaultCountRemaining"/> calls to <see cref="CompleteAsync"/>
    /// throw an <see cref="LlmProviderCallException"/> instead of succeeding - used to simulate a
    /// primary-provider outage for the fallback-chain and circuit-breaker DoD tests.
    /// </summary>
    public int FaultCountRemaining { get; set; }

    /// <summary>Cache-read token count every successful response reports (a subset of the prompt tokens); 0 by default. Lets tests drive the cache-count path.</summary>
    public int ReportedCacheReadTokens { get; set; }

    /// <summary>Cache-write token count every successful response reports (a subset of the prompt tokens); 0 by default.</summary>
    public int ReportedCacheWriteTokens { get; set; }

    /// <summary>Whether a FAKE_TOOL_CALL: directive in the prompt is honoured (default false; tests and dev composition only).</summary>
    public bool AllowScriptedToolCalls { get; }

    /// <summary>Every request this fake has received, in call order - inspected by tests to prove content (e.g. redaction) at the point of the "outbound call."</summary>
    public IReadOnlyList<LlmRequest> ReceivedRequests => _receivedRequests;

    /// <summary>Creates the fake under a given provider id, so multiple instances can model distinct fallback-chain entries.</summary>
    /// <param name="providerId">The provider id this fake reports.</param>
    /// <param name="modelId">The model id this fake reports back on every successful call.</param>
    /// <param name="allowScriptedToolCalls">Honour FAKE_TOOL_CALL: prompt directives; false (default) ignores them and calls the first offered tool with placeholders.</param>
    public FakeLlmProviderClient(string providerId, string modelId = "fake-model-v1", bool allowScriptedToolCalls = false)
    {
        AllowScriptedToolCalls = allowScriptedToolCalls;
        ProviderId = providerId;
        ModelId = modelId;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Record the request as received, before anything else - this is what
    ///    RedactionOrderTests inspects to prove redaction already ran by this point.
    /// 2. If FaultCountRemaining is positive, decrement it and throw, simulating an outage.
    /// 3. When the request carries tool schemas, answer like a scripted tool-calling model - see
    ///    <see cref="ScriptedToolCalls"/>: emit one deterministic tool call until a tool result is in
    ///    the prompt, then a final answer. No tool schemas means no change from the plain behaviour.
    /// 4. Otherwise compute deterministic token counts from the request's content length (never
    ///    random, never wall-clock-derived) and return a normalized, successful response.
    /// </remarks>
    /// <exception cref="LlmProviderCallException">Thrown while <see cref="FaultCountRemaining"/> is positive, simulating a provider outage.</exception>
    public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        _receivedRequests.Add(request);

        if (FaultCountRemaining > 0)
        {
            FaultCountRemaining--;
            _faultCallCount++;
            throw new LlmProviderCallException(ProviderId, isRateLimitError: false, $"Simulated outage for provider {ProviderId} (fault #{_faultCallCount}).");
        }

        var promptTokens = request.Messages.Sum(m => m.Content.Length) / 4;
        var completionText = $"[fake-response to {request.Messages.Count} message(s)]";
        string? toolCallsJson = null;

        if (request.ToolSchemas is { Count: > 0 })
        {
            // Tools were offered: behave like a scripted tool-calling model. Requests with no tools
            // (every pre-existing caller) never reach this branch and behave exactly as before.
            var promptText = string.Join('\n', request.Messages.Select(m => m.Content));
            // A typed "tool" message (agent runs) counts as a tool result just like the older [tool-result] text marker.
            var hasToolMessage = request.Messages.Any(m => m.Role == LlmMessageRoles.Tool);
            var priorToolResults = request.Messages.Count(m => m.Role == LlmMessageRoles.Tool)
                + System.Text.RegularExpressions.Regex.Count(promptText, System.Text.RegularExpressions.Regex.Escape("[tool-result]"));
            toolCallsJson = ScriptedToolCalls.Build(promptText, request.ToolSchemas, AllowScriptedToolCalls, hasToolMessage, priorToolResults);
            completionText = toolCallsJson is null
                ? "[fake-final-answer after tool result]"
                : string.Empty;
        }

        var completionTokens = completionText.Length / 4;

        return Task.FromResult(new LlmResponse(
            ProviderId,
            ModelId,
            completionText,
            Math.Max(promptTokens, 1),
            Math.Max(completionTokens, 1),
            TimeSpan.FromMilliseconds(5),
            CostUsd: 0.0001m * Math.Max(promptTokens, 1),
            BudgetStatus.Ok,
            ToolCallsJson: toolCallsJson,
            CacheReadTokens: ReportedCacheReadTokens,
            CacheWriteTokens: ReportedCacheWriteTokens));
    }
}
