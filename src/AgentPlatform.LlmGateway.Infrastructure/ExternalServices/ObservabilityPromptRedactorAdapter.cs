// File: ObservabilityPromptRedactorAdapter.cs
// The concrete IPromptRedactor - a pure pass-through onto the real, shared
// AgentPlatform.Observability.Application.Interfaces.IRedactionFilter. See
// Application/Interfaces/IPromptRedactor.cs's header for why this indirection exists (Application
// cannot reference another component's Application project). This class adds zero redaction
// logic of its own - satisfying this chunk's Do-not list ("build-observability-library needs the
// same filter, not a second copy of it") by construction: there is nothing here to drift from the
// real implementation, because there is no second implementation.

using AgentPlatform.LlmGateway.Application.Interfaces;
using ObservabilityRedaction = AgentPlatform.Observability.Application.Interfaces.IRedactionFilter;

namespace AgentPlatform.LlmGateway.Infrastructure.ExternalServices;

/// <summary>
/// Delegates every call unchanged to the real, DI-registered <see cref="ObservabilityRedaction"/>.
/// </summary>
public sealed class ObservabilityPromptRedactorAdapter : IPromptRedactor
{
    private readonly ObservabilityRedaction _inner;

    /// <summary>Creates the adapter over the real, shared redaction filter.</summary>
    /// <param name="inner">
    /// The <c>IRedactionFilter</c> registered by <c>AddObservability()</c> - this Gateway's own
    /// <c>AddLlmGateway</c> requires that call to have already run on the same service collection,
    /// documented in <see cref="DependencyInjection.LlmGatewayServiceCollectionExtensions"/>.
    /// </param>
    public ObservabilityPromptRedactorAdapter(ObservabilityRedaction inner)
    {
        _inner = inner;
    }

    /// <inheritdoc/>
    public string Redact(string content) => _inner.Redact(content);
}
