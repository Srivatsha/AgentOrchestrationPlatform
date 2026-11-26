// File: LlmGatewayService.cs
// The real ILlmGateway implementation - the single choke point described by
// component-technical-specification.md §9's Responsibility paragraph. Every dependency here is an
// Application-level port (IPromptRedactor, IModelRoutingPolicy, IRateLimiter, ICircuitBreakerGate,
// ITenantTokenBudgetGuard, ILlmCallTelemetryPublisher) - concrete wiring (Observability's real
// IRedactionFilter/ILlmSpanEmitter, MultiTenancy's real ITenantQuotaService, Polly, HTTP clients)
// lives entirely in Infrastructure and is never imported here, per the Project structure
// convention's "Services/ ... never a concrete Infrastructure type" rule.

using System.Diagnostics;

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Domain.Enums;
using AgentPlatform.LlmGateway.Domain.Exceptions;

using Microsoft.Extensions.Logging;

namespace AgentPlatform.LlmGateway.Application.Services;

/// <summary>
/// Composes redaction, routing, rate limiting, the circuit-broken provider call, budget
/// enforcement, and telemetry into the single pipeline every LLM call in the platform passes
/// through.
/// </summary>
public sealed class LlmGatewayService : ILlmGateway
{
    private readonly IPromptRedactor _redactor;
    private readonly IModelRoutingPolicy _routingPolicy;
    private readonly IRateLimiter _rateLimiter;
    private readonly ICircuitBreakerGate _circuitBreakerGate;
    private readonly ITenantTokenBudgetGuard _budgetGuard;
    private readonly ILlmCallTelemetryPublisher _telemetryPublisher;
    private readonly TimeSpan _maxRateLimitWait;
    private readonly ILogger<LlmGatewayService> _logger;

    /// <summary>Creates the Gateway over its full set of pipeline collaborators.</summary>
    /// <param name="redactor">Redacts outbound/inbound content.</param>
    /// <param name="routingPolicy">Resolves which provider/model to call.</param>
    /// <param name="rateLimiter">Enforces per-provider token-bucket limits.</param>
    /// <param name="circuitBreakerGate">Wraps the actual provider call with breaker state tracking.</param>
    /// <param name="budgetGuard">Records cost/tokens and evaluates budget ceilings.</param>
    /// <param name="telemetryPublisher">Publishes the OpenInference-shaped call span.</param>
    /// <param name="maxRateLimitWait">The configured maximum queued-backoff wait before a rate-limit acquisition is treated as a failure.</param>
    /// <param name="logger">Logs pipeline-level failures.</param>
    public LlmGatewayService(
        IPromptRedactor redactor,
        IModelRoutingPolicy routingPolicy,
        IRateLimiter rateLimiter,
        ICircuitBreakerGate circuitBreakerGate,
        ITenantTokenBudgetGuard budgetGuard,
        ILlmCallTelemetryPublisher telemetryPublisher,
        TimeSpan maxRateLimitWait,
        ILogger<LlmGatewayService> logger)
    {
        _redactor = redactor;
        _routingPolicy = routingPolicy;
        _rateLimiter = rateLimiter;
        _circuitBreakerGate = circuitBreakerGate;
        _budgetGuard = budgetGuard;
        _telemetryPublisher = telemetryPublisher;
        _maxRateLimitWait = maxRateLimitWait;
        _logger = logger;
    }

    /// <summary>The <see cref="LlmResponse.ErrorCategory"/> for a request refused because an offered tool name is invalid or repeated.</summary>
    public const string InvalidToolDefinitionCategory = "InvalidToolDefinition";

    /// <summary>Fixed placeholder substituted for any message an upstream caller has flagged <see cref="LlmMessage.IsSensitive"/>, regardless of whether it matches any of IRedactionFilter's own patterns.</summary>
    private const string HardMaskedPlaceholder = "[REDACTED_SENSITIVE_FIELD]";

    /// <summary>Redacts one tool call's arguments and keeps the result a JSON object so every adapter can still send it.</summary>
    /// <param name="argumentsJson">The arguments JSON text the model produced.</param>
    /// <returns>The redacted arguments: the filtered text when it is still a JSON object, otherwise an object wrapping the filtered text.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Run the same pattern filter used for message content over the text.
    /// 2. If the result is still a JSON object, use it; a match that cut through the JSON is wrapped as
    ///    {"redacted_arguments": "..."} so the outbound request stays well formed and the secret never leaves.
    /// </remarks>
    private string RedactToolArguments(string argumentsJson)
    {
        var redacted = _redactor.Redact(argumentsJson);
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(redacted);
            if (document.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                return redacted;
            }
        }
        catch (System.Text.Json.JsonException)
        {
            // Falls through to the wrapped form below.
        }

        return System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, string> { ["redacted_arguments"] = redacted });
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps (revised per a security review of this chunk - see the inline comments below for what
    /// changed and why; the fixed component-technical-specification.md §9 Steps text describes the
    /// core shape, this adds a pre-call budget check and route-binding the same text does not rule out):
    /// 0. (Added 2026-11-12) Refuse, with no provider call and no cost, a request whose offered tools have an invalid
    ///    or repeated name (category InvalidToolDefinition).
    /// 1. Run IRedactionFilter over the outbound prompt, masking any
    ///    field tagged sensitive by the calling context (e.g. data
    ///    pulled from a mainframe screen in this run).
    /// 2. Pre-call budget check: refuse before any cost is incurred if the tenant/run is already
    ///    exhausted from prior calls - see ITenantTokenBudgetGuard.CheckBudgetAsync's own doc for
    ///    why this was added (the checklist's "not left to after-the-fact billing review" text).
    /// 3. Resolve a route via IModelRoutingPolicy (which also resolves the per-call provider key; a key refusal
    ///    becomes an error response with category ProviderKeyMissing).
    /// 4. Bind the resolved model into the outbound request's Metadata, overwriting anything the
    ///    caller supplied - see the inline comment at the call site for why this must overwrite,
    ///    not merely default.
    /// 5. Acquire a rate-limit token via IRateLimiter for the resolved
    ///    provider; if unavailable, queue with backoff rather than fail
    ///    immediately, up to a configured max wait.
    /// 6. Call the resolved ILlmProviderClient inside a circuit breaker.
    /// 7. Record token counts and cost against the run's budget; if the
    ///    run's per-workflow token budget is now exceeded, mark the
    ///    result accordingly so the caller can halt gracefully.
    /// 8. Emit an OpenInference-shaped span via ILlmSpanEmitter, tagged
    ///    with RunId, NodeId, and TenantId, regardless of success/failure.
    /// 9. Return the (possibly redacted-on-the-way-back) response.
    /// </remarks>
    public async Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken ct)
    {
        // Step 0 (amended 2026-11-12, tool calling): refuse an invalid tool definition before anything else happens, so no
        // routing, budget row, key resolution or provider call is ever made for it. Every provider rejects a tool name
        // outside the shared pattern, and a model must never be offered a name that was silently changed.
        if (request.Tools is { Count: > 0 } offered)
        {
            var invalid = offered.FirstOrDefault(t => !LlmToolDefinition.IsValidName(t.Name))
                ?? offered.GroupBy(t => t.Name, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.First()).FirstOrDefault();
            if (invalid is not null)
            {
                _logger.LogWarning(
                    "LLM call for run {RunId}, tenant {TenantId} refused before dispatch: an offered tool name is invalid or repeated (name length {Length}).",
                    request.RunId, request.TenantId, invalid.Name.Length);
                return new LlmResponse(ProviderId: "none", ModelId: "unknown", CompletionText: string.Empty,
                    PromptTokens: 0, CompletionTokens: 0, Latency: TimeSpan.Zero, CostUsd: 0m,
                    BudgetStatus: BudgetStatus.Ok, IsError: true,
                    ErrorMessage: $"A tool name must match {LlmToolDefinition.NamePattern} and be unique; the request was not sent to any provider.",
                    ErrorCategory: InvalidToolDefinitionCategory);
            }
        }

        // Step 1: redact before anything leaves this process. This happens unconditionally,
        // before routing/rate-limiting even run, so redaction is provably "before the network
        // call," not a step that could be skipped by an early return further down.
        //
        // SECURITY REVIEW FIX (blocking finding B1): a message the caller flagged IsSensitive is
        // hard-masked to a fixed placeholder rather than merely run through the pattern-based
        // filter - the filter alone cannot be relied on to catch content it has no pattern for
        // (e.g. a mainframe screen scrape with no email/secret/card-number shape), and
        // LlmMessage.IsSensitive's own doc comment promises exactly this stronger guarantee.
        var redactedContents = request.Messages
            .Select(m => m.IsSensitive ? HardMaskedPlaceholder : _redactor.Redact(m.Content))
            .ToArray();
        // Typed roles (amended 2026-11-12): the arguments of every assistant tool call are redacted too, and a
        // tool message's content is just another message content, so a tool result passes through the same filter.
        var redactedRequest = request.WithRedactedMessages(redactedContents, RedactToolArguments);

        // Step 2: pre-call budget check (SECURITY REVIEW FIX, blocking finding B5). Checked before
        // routing/rate-limiting/the provider call itself, so an already-exhausted tenant or run is
        // refused without incurring one more billable call - RecordAndEvaluateAsync below still
        // runs after a call that WAS allowed, to catch the call that itself tips the budget over.
        var preCallStatus = await _budgetGuard.CheckBudgetAsync(request.TenantId, request.RunId, request.RunTokenBudgetTokens, ct).ConfigureAwait(false);
        if (preCallStatus != BudgetStatus.Ok)
        {
            _logger.LogWarning(
                "LLM call for run {RunId}, tenant {TenantId} refused before dispatch: budget already exceeded ({BudgetStatus}).",
                request.RunId, request.TenantId, preCallStatus);
            var refusedResponse = new LlmResponse(ProviderId: "none", ModelId: "unknown", CompletionText: string.Empty,
                PromptTokens: 0, CompletionTokens: 0, Latency: TimeSpan.Zero, CostUsd: 0m,
                BudgetStatus: preCallStatus, IsError: false, ErrorMessage: null);
            _telemetryPublisher.Publish(redactedRequest, refusedResponse);
            return refusedResponse;
        }

        LlmResponse response;
        try
        {
            // Step 3: resolve a route. A NoAvailableLlmProviderException here is a real,
            // caller-visible failure - it propagates rather than being swallowed into a fake
            // "Ok" response, since the Gateway genuinely could not attempt this call at all.
            var route = await _routingPolicy.ResolveAsync(redactedRequest).ConfigureAwait(false);

            // Step 4 (SECURITY REVIEW FIX, blocking finding B2): bind the resolved model into the
            // outbound Metadata, OVERWRITING any caller-supplied "model" key rather than only
            // defaulting when absent. Without this, IModelRoutingPolicy's own resolved ModelId was
            // computed and then silently discarded - a tenant's configured model pin never took
            // effect, and any caller could set Metadata["model"] to bypass the tenant's routing
            // table entirely (with cost mis-recorded against a default rate card for good measure).
            // Binding here, in the one place every call passes through, makes the routing table
            // authoritative regardless of what a caller's LlmRequest happened to carry.
            var boundMetadata = new Dictionary<string, string>(redactedRequest.Metadata ?? new Dictionary<string, string>())
            {
                ["model"] = route.ModelId
            };
            // Per-call key: the credential resolved for THIS request's tenant and project travels on the request
            // object only (never on a shared client), so concurrent calls for different projects cannot share it.
            var routedRequest = redactedRequest with { Metadata = boundMetadata, Credential = route.Key?.Credential };

            // Step 5: rate limit, queued up to the configured max wait rather than failing immediately.
            var acquired = await _rateLimiter.TryAcquireAsync(route.Client.ProviderId, _maxRateLimitWait, ct).ConfigureAwait(false);
            if (!acquired)
            {
                throw new LlmProviderCallException(route.Client.ProviderId, isRateLimitError: true,
                    $"Rate limit for provider {route.Client.ProviderId} was not acquired within {_maxRateLimitWait}.");
            }

            // Step 6: call through the circuit breaker.
            var stopwatch = Stopwatch.StartNew();
            var providerResponse = await _circuitBreakerGate.ExecuteAsync(
                route.Client.ProviderId,
                innerCt => route.Client.CompleteAsync(routedRequest, innerCt),
                ct).ConfigureAwait(false);
            stopwatch.Stop();

            // Cost: when the chosen chain entry carries prices, they are authoritative (the tenant's own table);
            // otherwise the provider client's rate-card cost stands.
            if (route.Entry is { HasPrices: true } priced)
            {
                providerResponse = providerResponse with
                {
                    CostUsd = (providerResponse.PromptTokens * priced.InputPricePer1KUsd!.Value
                               + providerResponse.CompletionTokens * priced.OutputPricePer1KUsd!.Value) / 1000m
                };
            }

            // Step 7: record cost/tokens and evaluate budget ceilings.
            var budgetStatus = await _budgetGuard.RecordAndEvaluateAsync(
                request.TenantId,
                request.RunId,
                providerResponse.ProviderId,
                providerResponse.ModelId,
                providerResponse.PromptTokens,
                providerResponse.CompletionTokens,
                providerResponse.CostUsd,
                request.RunTokenBudgetTokens,
                request.NodeId,
                ct,
                projectId: request.ProjectId,
                userId: request.UserId,
                providerKeyRef: route.Key?.ProviderKeyId,
                cacheReadTokens: providerResponse.CacheReadTokens,
                cacheWriteTokens: providerResponse.CacheWriteTokens).ConfigureAwait(false);

            response = providerResponse with { Latency = stopwatch.Elapsed, BudgetStatus = budgetStatus, ProviderKeyRef = route.Key?.ProviderKeyId };
        }
        catch (LlmProviderCallException ex)
        {
            // SECURITY REVIEW HARDENING (H3): route the logged message through the same redactor
            // used outbound, since an inner exception (e.g. a JSON parse failure over a provider
            // response body) could in principle echo request/response content back into ex.Message.
            _logger.LogError(ex, "LLM call failed for run {RunId}, tenant {TenantId}: {Message}", request.RunId, request.TenantId, _redactor.Redact(ex.Message));
            response = new LlmResponse(ex.ProviderId, ModelId: "unknown", CompletionText: string.Empty,
                PromptTokens: 0, CompletionTokens: 0, Latency: TimeSpan.Zero, CostUsd: 0m,
                BudgetStatus: BudgetStatus.Ok, IsError: true, ErrorMessage: ex.Message);
        }
        catch (ProviderKeyMissingException ex)
        {
            // A distinct, actionable category: the caller (and the Console) can tell "set a key" from "provider down".
            // The message names the provider and, when relevant, the project-key requirement; it carries no key material.
            _logger.LogWarning(
                "LLM call refused, provider key missing: run {RunId}, tenant {TenantId}, project {ProjectId}, provider {ProviderId}.",
                request.RunId, request.TenantId, request.ProjectId, ex.ProviderId);
            response = new LlmResponse(ex.ProviderId, ModelId: "unknown", CompletionText: string.Empty,
                PromptTokens: 0, CompletionTokens: 0, Latency: TimeSpan.Zero, CostUsd: 0m,
                BudgetStatus: BudgetStatus.Ok, IsError: true, ErrorMessage: ex.Message,
                ErrorCategory: ProviderKeyMissingException.Category);
        }
        catch (NoAvailableLlmProviderException ex)
        {
            _logger.LogError(ex, "No available LLM provider for run {RunId}, tenant {TenantId}.", request.RunId, request.TenantId);
            response = new LlmResponse(ProviderId: "none", ModelId: "unknown", CompletionText: string.Empty,
                PromptTokens: 0, CompletionTokens: 0, Latency: TimeSpan.Zero, CostUsd: 0m,
                BudgetStatus: BudgetStatus.Ok, IsError: true, ErrorMessage: ex.Message);
        }

        // Step 8: emit telemetry regardless of success/failure - the publisher itself never throws.
        _telemetryPublisher.Publish(redactedRequest, response);

        // Step 9: return the (redacted) response.
        return response;
    }
}
