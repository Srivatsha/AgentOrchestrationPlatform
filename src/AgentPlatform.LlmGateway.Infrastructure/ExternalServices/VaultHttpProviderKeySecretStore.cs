// File: VaultHttpProviderKeySecretStore.cs
// HONEST VERIFICATION NOTE (same pattern as build-credential-broker's VaultHttpSecretBackend):
// this adapter targets the shape of HashiCorp Vault's real KV v2 secrets-engine HTTP API
// (https://developer.hashicorp.com/vault/api-docs/secret/kv/kv-v2#read-secret-version -
// GET {mount}/data/{path}, header X-Vault-Token). There is no Vault server reachable from this
// development machine - this class is verified ONLY by unit tests against a mocked
// HttpMessageHandler (VaultHttpProviderKeySecretStoreTests). It has NOT been integration-tested
// against a live Vault instance. Do not treat its unit tests as proof this adapter works against
// a real backend - only that it sends the request shape and parses the response shape it claims
// to, matching Vault's own documented KV v2 response envelope.
//
// Per this chunk's own IProviderKeySecretStore.cs header, this is the "Vault directly" path this
// chunk's Definition of Done explicitly allows as an alternative to routing through the
// Credential Broker (whose ICredentialBroker.RequestAsync is structurally scoped to per-run
// leases tied to a real execution.RunHistory row - the wrong shape for a system-level provider key).

namespace AgentPlatform.LlmGateway.Infrastructure.ExternalServices;

using System.Net.Http.Json;
using System.Text.Json.Serialization;

using AgentPlatform.LlmGateway.Application.Interfaces;

using Microsoft.Extensions.Logging;

/// <summary>
/// Adapter over Vault's KV v2 secrets-engine HTTP API for reading a provider's API key. See this
/// file's header for the (unit-only, not integration) verification status of this class.
/// </summary>
public sealed class VaultHttpProviderKeySecretStore : IProviderKeySecretStore
{
    private readonly HttpClient _httpClient;
    private readonly string _secretPathPrefix;
    private readonly ILogger<VaultHttpProviderKeySecretStore> _logger;

    /// <summary>Creates the adapter over an <see cref="HttpClient"/> pre-configured with Vault's base address and auth token header.</summary>
    /// <param name="httpClient">An HttpClient whose BaseAddress points at the Vault server and whose default headers carry a valid X-Vault-Token.</param>
    /// <param name="secretPathPrefix">The KV v2 mount and path prefix under which provider keys are stored (e.g. "secret/data/llm-gateway").</param>
    /// <param name="logger">Logs request failures - never logs the fetched key value itself.</param>
    public VaultHttpProviderKeySecretStore(HttpClient httpClient, string secretPathPrefix, ILogger<VaultHttpProviderKeySecretStore> logger)
    {
        _httpClient = httpClient;
        _secretPathPrefix = secretPathPrefix;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. GET Vault's KV v2 read path for this provider ({secretPathPrefix}/{providerId}).
    /// 2. Parse Vault's standard KV v2 response envelope (data.data.api_key).
    /// 3. Throw rather than return an empty/fabricated key if the response is missing, malformed,
    ///    or lacks the expected field - a failed fetch must fail closed, not silently disable
    ///    outbound calls to that provider by handing back an empty string that would just produce
    ///    a confusing 401 from the provider itself instead of a clear error here.
    /// </remarks>
    /// <exception cref="HttpRequestException">Thrown when Vault returns a non-success status or an unparseable response.</exception>
    /// <exception cref="KeyNotFoundException">Thrown when Vault's response does not contain an "api_key" field for this provider.</exception>
    public async Task<string> GetApiKeyAsync(string providerId, CancellationToken ct)
    {
        var requestUri = $"v1/{_secretPathPrefix}/{Uri.EscapeDataString(providerId)}";

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.GetAsync(requestUri, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Vault provider-key read failed for provider {ProviderId}.", providerId);
            throw;
        }

        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<VaultKvV2Envelope>(cancellationToken: ct).ConfigureAwait(false)
            ?? throw new HttpRequestException("Vault KV v2 response body could not be parsed.");

        var apiKey = body.Data?.Data?.ApiKey;
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new KeyNotFoundException($"Vault KV v2 response for provider '{providerId}' did not contain an api_key field.");
        }

        return apiKey;
    }

    /// <summary>
    /// Vault KV v2's real, documented response envelope shape - the secret's own fields sit two
    /// levels deep under "data.data", which is KV v2's own versioning wrapper, not a modeling
    /// choice made here.
    /// </summary>
    /// <param name="Data">The outer "data" wrapper Vault's KV v2 API always returns.</param>
    private sealed record VaultKvV2Envelope([property: JsonPropertyName("data")] VaultKvV2OuterData? Data);

    /// <summary>The outer data wrapper, itself containing the secret's own fields under a second "data" key.</summary>
    /// <param name="Data">The secret's own fields.</param>
    private sealed record VaultKvV2OuterData([property: JsonPropertyName("data")] VaultKvV2SecretFields? Data);

    /// <summary>The secret's own fields, as this adapter expects them to be named in Vault.</summary>
    /// <param name="ApiKey">The provider API key value, stored under the field name "api_key".</param>
    private sealed record VaultKvV2SecretFields([property: JsonPropertyName("api_key")] string? ApiKey);
}
