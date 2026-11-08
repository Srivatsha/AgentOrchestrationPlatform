// File: ObservabilityRunTextRedactionFilterAdapter.cs
// The concrete IRunTextRedactionFilter - a pure pass-through onto the shared
// AgentPlatform.Observability.Application.Interfaces.IRedactionFilter, the same pattern as the LLM
// Gateway's ObservabilityPromptRedactorAdapter. It adds no pattern of its own (spec section 22,
// "Redaction": there is no second pattern list), so there is nothing here to drift from the real filter.

using AgentPlatform.WebApiGateway.Application.Interfaces;
using ObservabilityRedaction = AgentPlatform.Observability.Application.Interfaces.IRedactionFilter;

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

/// <summary>Delegates every call unchanged to the DI-registered shared <c>IRedactionFilter</c>.</summary>
public sealed class ObservabilityRunTextRedactionFilterAdapter : IRunTextRedactionFilter
{
    private readonly ObservabilityRedaction _inner;

    /// <summary>Creates the adapter over the shared filter registered by <c>AddObservability()</c>.</summary>
    /// <param name="inner">The real, shared redaction filter.</param>
    public ObservabilityRunTextRedactionFilterAdapter(ObservabilityRedaction inner)
    {
        _inner = inner;
    }

    /// <inheritdoc/>
    public string Redact(string content) => _inner.Redact(content);
}
