// File: LlmRequest.cs
// The normalized request type named (but not field-defined) in component-technical-specification.md
// §9's Core contracts block - every ILlmProviderClient.CompleteAsync and IModelRoutingPolicy.ResolveAsync
// accepts exactly this shape, per §9's LSP note ("every ILlmProviderClient must accept the same
// normalized LlmRequest ... the Gateway's retry logic works identically regardless of provider").
//
// Identity fields (RunId/TenantId/NodeId) are plain Guids, not the strong-typed RunId/TenantId/NodeId
// owned by AgentPlatform.Observability.Domain or AgentPlatform.MultiTenancy.Domain. This mirrors the
// same "awkward seam" build-workflow-registry's own ledger entry already documented: Domain's
// zero-ProjectReference rule means THIS project (Application, which references Domain only) cannot
// import another component's Domain types either, since Domain must stay reference-free and
// Application references Domain only. The real strong types are used at the one boundary that
// actually needs them - Infrastructure, where ObservabilityLlmCallTelemetryPublisherAdapter converts
// NodeId to Observability's NodeId and EfTenantTokenBudgetGuard converts TenantId to MultiTenancy's
// TenantId - never re-derived, always converted from the same Guid this DTO carries.
using AgentPlatform.LlmGateway.Domain.Enums;

namespace AgentPlatform.LlmGateway.Application.Dtos;

/// <summary>
/// The normalized request every part of the Gateway pipeline (redaction, routing, rate limiting,
/// the provider call itself, budget enforcement, telemetry) operates on.
/// </summary>
/// <param name="RunId">The workflow run this call belongs to, or null when there is no real run -
/// Workflow Studio's authoring-time chat (WorkflowStudioChatController.cs) is the one caller that
/// passes null today, since a graph being edited has no execution. Never re-derived - the caller
/// (Agent Harness, for a real execution; Workflow Studio, for authoring-time chat) supplies it from
/// its own context, honestly, rather than a synthesized Guid standing in for "no run."</param>
/// <param name="TenantId">The tenant this call is billed and budgeted against.</param>
/// <param name="NodeId">The workflow graph node that triggered this call, attached to the emitted
/// telemetry span.</param>
/// <param name="ComplexityHint">
/// The calling node's declared complexity hint (e.g. "classification" vs "deep-reasoning"), read
/// by <see cref="Interfaces.IModelRoutingPolicy"/> to pick a cheap-vs-frontier model per
/// component-technical-specification.md §9's Step 1.
/// </param>
/// <param name="Messages">The normalized chat-shaped prompt, in order.</param>
/// <param name="MaxOutputTokens">An optional cap on completion length, passed through to whichever
/// provider is resolved. Null means "use the provider's own default."</param>
/// <param name="RunTokenBudgetTokens">
/// An optional, caller-supplied ceiling on total tokens (prompt + completion) this run may
/// accumulate across every LLM call it makes. There is no persisted per-run/per-workflow token
/// budget column in data-model-specification.md (only tenancy.TenantQuotas.MaxTokensPerDay exists,
/// which is tenant-wide, not run-scoped) - this field is the documented, non-schema-invasive
/// stand-in: whoever configures a run's budget (a workflow definition setting, a policy the
/// Harness applies) supplies it here, and <see cref="Interfaces.ITenantTokenBudgetGuard"/>
/// evaluates the run's own accumulated <c>observability.CostLedger</c> rows against it, the same
/// "caller supplies current usage, library evaluates" pattern
/// <c>AgentPlatform.MultiTenancy.Application.Interfaces.ITenantQuotaService</c> already established
/// for tenant-level quotas. Null means "no run-level ceiling; only the tenant's daily budget applies."
/// </param>
/// <param name="Metadata">Free-form key/value pairs a provider adapter or routing policy may read
/// for provider-specific hints. Never used to carry anything redaction-sensitive.</param>
/// <param name="ModelAlias">An optional logical model alias (for example <c>"reasoning"</c>) chosen by an agent definition. Routing resolves it to a provider and real model id; null means the tenant's default route for <paramref name="ComplexityHint"/>. Never a provider key or a real model id.</param>
/// <param name="ToolSchemas">Optional tool schemas (one JSON document each) the caller offers the model for this call. Null or empty means no tools, exactly as before.</param>
/// <param name="ProjectId">The project this call is attributed to, derived by the platform (the run's workflow project, or the Studio workflow's project), never a client value. Selects the project's provider key and is written to the cost ledger. Null when the call has no project.</param>
/// <param name="UserId">The user the call is attributed to (the run's starter, or the Studio author), from the validated token. Null for trigger-started runs.</param>
public sealed record LlmRequest(
    Guid? RunId,
    Guid TenantId,
    Guid NodeId,
    string ComplexityHint,
    IReadOnlyList<LlmMessage> Messages,
    int? MaxOutputTokens = null,
    long? RunTokenBudgetTokens = null,
    IReadOnlyDictionary<string, string>? Metadata = null,
    string? ModelAlias = null,
    IReadOnlyList<string>? ToolSchemas = null,
    Guid? ProjectId = null,
    Guid? UserId = null)
{
    /// <summary>
    /// The provider credential resolved for this call, set by <see cref="Services.LlmGatewayService"/> after routing
    /// and read by the provider client when it builds its HTTP request. Never supplied by a caller; its ToString is redacted.
    /// </summary>
    public ProviderCredential? Credential { get; init; }

    /// <summary>
    /// The typed tool definitions offered to the model for this call (spec section 9, amended 2026-11-12). Provider adapters
    /// read only this list to build their native tool schemas; <see cref="ToolSchemas"/> remains the older JSON form the
    /// scripted fake provider reads. Null or empty means no tools.
    /// </summary>
    public IReadOnlyList<LlmToolDefinition>? Tools { get; init; }

    /// <summary>
    /// Returns a copy of this request with every message's <see cref="LlmMessage.Content"/>
    /// replaced by <paramref name="redactedContents"/>, preserving role/order/sensitivity flags, and with the arguments of
    /// every assistant tool call passed through <paramref name="redactToolArguments"/>.
    /// Used by <see cref="Services.LlmGatewayService"/> to produce the redacted-outbound request
    /// without mutating the original (the original is never sent anywhere once this exists).
    /// </summary>
    /// <param name="redactedContents">Redacted content, one per message, in the same order as <see cref="Messages"/>.</param>
    /// <param name="redactToolArguments">Redacts one tool call's arguments JSON text and returns JSON text. Null leaves tool
    /// call arguments untouched, which is only correct for a request that has none; the Gateway always supplies it.</param>
    /// <returns>A new <see cref="LlmRequest"/> whose messages carry the redacted content and arguments.</returns>
    /// <exception cref="ArgumentException">Thrown when the count of <paramref name="redactedContents"/> does not match <see cref="Messages"/>.</exception>
    /// <remarks>
    /// Steps:
    /// 1. Require one redacted content per message.
    /// 2. Copy each message with its redacted content.
    /// 3. For an assistant message with tool calls, replace each call's arguments with the redacted arguments;
    ///    a message flagged sensitive has its call arguments replaced by an empty object (the hard mask).
    /// </remarks>
    public LlmRequest WithRedactedMessages(IReadOnlyList<string> redactedContents, Func<string, string>? redactToolArguments = null)
    {
        if (redactedContents.Count != Messages.Count)
        {
            throw new ArgumentException($"Expected {Messages.Count} redacted contents, got {redactedContents.Count}.", nameof(redactedContents));
        }

        var redactedMessages = new LlmMessage[Messages.Count];
        for (var i = 0; i < Messages.Count; i++)
        {
            var message = Messages[i] with { Content = redactedContents[i] };
            if (message.ToolCalls is { Count: > 0 } calls && redactToolArguments is not null)
            {
                message = message with
                {
                    ToolCalls = calls
                        .Select(c => c with { ArgumentsJson = Messages[i].IsSensitive ? "{}" : redactToolArguments(c.ArgumentsJson) })
                        .ToArray()
                };
            }

            redactedMessages[i] = message;
        }

        return this with { Messages = redactedMessages };
    }
}
