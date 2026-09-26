// File: ProviderApiKeyDelegatingHandler.cs
// Fetches this provider's API key via IProviderKeySecretStore (Vault-direct or the in-memory
// dev/test store - see that interface's header for why this bypasses ICredentialBroker) and
// attaches it to every outbound request, per-request rather than baked once into a long-lived
// HttpClient's default headers. Per-request fetching means a rotated key (Vault issuing a new
// value) takes effect on the very next call with no need to rebuild or restart the HttpClient -
// and it is the one place in this component that ever holds a raw key value in memory, for the
// shortest possible scope (one request), which is the A02 (Cryptographic Failures)/least-exposure
// discipline this platform's security-agent review checks for.

using AgentPlatform.LlmGateway.Application.Interfaces;

namespace AgentPlatform.LlmGateway.Infrastructure.ExternalServices;

/// <summary>
/// Attaches a provider's API key to every outbound request via a caller-supplied header-shaping
/// delegate, fetching the key fresh from <see cref="IProviderKeySecretStore"/> on each request.
/// </summary>
public sealed class ProviderApiKeyDelegatingHandler : DelegatingHandler
{
    private readonly IProviderKeySecretStore _keySecretStore;
    private readonly string _providerId;
    private readonly Action<HttpRequestMessage, string> _applyKey;

    /// <summary>Creates the handler for one specific provider.</summary>
    /// <param name="keySecretStore">Where the provider's API key is fetched from.</param>
    /// <param name="providerId">The provider id to fetch a key for.</param>
    /// <param name="applyKey">How to attach the fetched key to a request (e.g. an "x-api-key" header, or an "Authorization: Bearer" header) - provider-specific header shape stays a caller concern, not duplicated per provider inside this handler.</param>
    public ProviderApiKeyDelegatingHandler(IProviderKeySecretStore keySecretStore, string providerId, Action<HttpRequestMessage, string> applyKey)
    {
        _keySecretStore = keySecretStore;
        _providerId = providerId;
        _applyKey = applyKey;
    }

    /// <summary>
    /// Fetches this provider's current API key and applies it to <paramref name="request"/> before
    /// letting the request continue down the handler pipeline.
    /// </summary>
    /// <param name="request">The outbound request.</param>
    /// <param name="cancellationToken">Propagates cancellation of the key fetch and the request itself.</param>
    /// <returns>The inner handler's response.</returns>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var apiKey = await _keySecretStore.GetApiKeyAsync(_providerId, cancellationToken).ConfigureAwait(false);
        _applyKey(request, apiKey);
        return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }
}
