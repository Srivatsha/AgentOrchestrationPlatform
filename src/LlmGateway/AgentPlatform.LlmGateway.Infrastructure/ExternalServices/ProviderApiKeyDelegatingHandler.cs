// File: ProviderApiKeyDelegatingHandler.cs
// Attaches the provider API key to ONE outbound request, taken from the credential the LLM Gateway resolved
// for this call (tenant, project, provider) and which the provider client placed on the request's Options.
// It never reads a key from a store, a startup fetch, DefaultRequestHeaders or any captured singleton value,
// so two projects calling at the same moment can never share a key. A request that arrives with no
// credential is refused (fail closed) rather than sent unauthenticated or with some other key.
//
// This replaces the old handler that fetched one platform-wide key per provider from IProviderKeySecretStore.
// The handler holds a key in memory only for the duration of building the request header (the one place
// plaintext is revealed), which is the least-exposure discipline the platform's security review checks for.

using System.Text.Json;

using AgentPlatform.LlmGateway.Application.Dtos;
using AgentPlatform.LlmGateway.Domain.Exceptions;

namespace AgentPlatform.LlmGateway.Infrastructure.ExternalServices;

/// <summary>The request-options key a provider client uses to hand the resolved credential to the HTTP handler.</summary>
public static class ProviderCredentialRequestOption
{
    /// <summary>The option key carrying the per-call credential.</summary>
    public static readonly HttpRequestOptionsKey<ProviderCredential> Key = new("AgentPlatform.LlmGateway.ProviderCredential");

    /// <summary>The JSON options provider clients serialize their request bodies with (web defaults, as PostAsJsonAsync used).</summary>
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}

/// <summary>Adds the per-request provider key header from the request's credential option.</summary>
public sealed class ProviderApiKeyDelegatingHandler : DelegatingHandler
{
    private readonly string _providerId;
    private readonly Action<HttpRequestMessage, string> _applyKey;

    /// <summary>Creates the handler for one provider.</summary>
    /// <param name="providerId">The provider id, used in the refusal error.</param>
    /// <param name="applyKey">Writes the provider-specific auth header (and version header) from the key.</param>
    public ProviderApiKeyDelegatingHandler(string providerId, Action<HttpRequestMessage, string> applyKey)
    {
        _providerId = providerId;
        _applyKey = applyKey;
    }

    /// <summary>Attaches the credential of this request and sends it.</summary>
    /// <param name="request">The outbound request.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The provider's response.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the credential from request.Options; refuse the request when there is none.
    /// 2. Reveal the key once and write the provider's auth header(s) on THIS request only.
    /// 3. Send.
    /// </remarks>
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!request.Options.TryGetValue(ProviderCredentialRequestOption.Key, out var credential))
        {
            throw new LlmProviderCallException(_providerId, isRateLimitError: false,
                $"No provider credential was attached to the {_providerId} request; refusing to send it unauthenticated.");
        }

        _applyKey(request, credential.Reveal());
        return base.SendAsync(request, cancellationToken);
    }
}
