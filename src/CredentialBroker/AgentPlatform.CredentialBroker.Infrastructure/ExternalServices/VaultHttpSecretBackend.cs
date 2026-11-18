// File: VaultHttpSecretBackend.cs
// HONEST VERIFICATION NOTE: this adapter targets the shape of HashiCorp Vault's dynamic-secrets
// HTTP API (https://developer.hashicorp.com/vault/api-docs/secret/databases and
// /v1/sys/leases/revoke), chosen as "whichever the org already runs" per this chunk's own
// SKILL.md, since no CyberArk API reference is available in this repository's planning docs.
// There is no Vault server reachable from this development machine (no Docker daemon, no
// native Vault binary) - this class is therefore verified ONLY by unit tests against a mocked
// HttpMessageHandler (VaultHttpSecretBackendTests, in the test project). It has NOT been
// integration-tested against a live Vault instance, and its request/response shape should be
// re-verified against a real Vault server (or the org's actual CyberArk API) before any real
// deployment - do not treat the unit tests below as proof this adapter works against a real
// backend, only that it sends the request shape and parses the response shape it claims to.
//
// Per component-technical-specification.md §11's Do-not list ("do not let application code
// call the Vault/CyberArk SDK directly anywhere outside this service's ISecretBackend
// adapter"), this is the ONLY class in the solution that constructs Vault-shaped HTTP requests.

namespace AgentPlatform.CredentialBroker.Infrastructure.ExternalServices;

using System.Net.Http.Json;
using System.Text.Json.Serialization;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Domain.Entities;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;

using Microsoft.Extensions.Logging;

/// <summary>
/// Adapter over Vault's dynamic-secrets HTTP API. See this file's header for the (unit-only,
/// not integration) verification status of this class.
/// </summary>
public sealed class VaultHttpSecretBackend : ISecretBackend
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<VaultHttpSecretBackend> _logger;

    /// <summary>Creates the adapter over an <see cref="HttpClient"/> pre-configured with Vault's base address and auth token header.</summary>
    /// <param name="httpClient">An HttpClient whose BaseAddress points at the Vault server and whose default headers carry a valid X-Vault-Token.</param>
    /// <param name="logger">Logs request failures - never logs the issued secret value itself.</param>
    public VaultHttpSecretBackend(HttpClient httpClient, ILogger<VaultHttpSecretBackend> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. POST to Vault's dynamic-secret issuance path for this scope's role
    ///    (v1/database/creds/{ScopeName}, using ScopeName as the pre-configured Vault role
    ///    name - TargetType selects which Vault mount, not modeled further here since this
    ///    adapter has never been run against a real multi-mount Vault to validate that mapping).
    /// 2. Parse Vault's standard response envelope for lease_id and lease_duration.
    /// 3. Clamp the returned lease_duration to the caller's requested ttl if Vault granted a
    ///    longer one than asked for - the caller-requested ttl is still an upper bound this
    ///    adapter itself enforces, on top of whatever CredentialBrokerService already clamped.
    /// 4. Wrap the result in a Domain CredentialLease (RunId left unset, per CredentialLease.cs's header).
    /// </remarks>
    /// <exception cref="HttpRequestException">Thrown when Vault returns a non-success status or an unparseable response - never swallowed, since a failed issuance must fail closed, not silently return a fabricated lease.</exception>
    public async Task<CredentialLease> IssueAsync(CredentialScope scope, TimeSpan ttl)
    {
        var requestUri = $"v1/database/creds/{Uri.EscapeDataString(scope.ScopeName)}";

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.PostAsync(requestUri, content: null).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Vault issuance request failed for scope {Scope}.", scope);
            throw;
        }

        response.EnsureSuccessStatusCode();

        var body = await response.Content.ReadFromJsonAsync<VaultLeaseResponse>().ConfigureAwait(false)
            ?? throw new HttpRequestException("Vault issuance response body could not be parsed.");

        if (string.IsNullOrWhiteSpace(body.LeaseId))
        {
            throw new HttpRequestException("Vault issuance response did not include a lease_id.");
        }

        var grantedTtl = TimeSpan.FromSeconds(body.LeaseDurationSeconds);
        var effectiveTtl = grantedTtl < ttl ? grantedTtl : ttl;

        var issuedAt = DateTimeOffset.UtcNow;
        return new CredentialLease(
            leaseId: Guid.NewGuid(),
            scope: scope,
            backendLeaseId: body.LeaseId,
            issuedAt: issuedAt,
            expiresAt: issuedAt + effectiveTtl);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. POST the lease's BackendLeaseId to Vault's /v1/sys/leases/revoke endpoint.
    /// 2. Throw if Vault reports failure - CredentialBrokerService.RevokeAsync is the layer
    ///    that decides this is non-fatal (defense in depth via the TTL backstop); this adapter
    ///    itself reports the true outcome rather than swallowing it.
    /// </remarks>
    /// <exception cref="HttpRequestException">Thrown when Vault returns a non-success status.</exception>
    public async Task RevokeAsync(CredentialLease lease)
    {
        var request = new VaultRevokeRequest(lease.BackendLeaseId);
        HttpResponseMessage response;
        try
        {
            response = await _httpClient.PostAsJsonAsync("v1/sys/leases/revoke", request).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogError(ex, "Vault revocation request failed for backend lease {BackendLeaseId}.", lease.BackendLeaseId);
            throw;
        }

        response.EnsureSuccessStatusCode();
    }

    /// <summary>
    /// Minimal shape of Vault's lease-issuance response envelope this adapter reads. Property
    /// names are Vault's real, documented snake_case JSON field names
    /// (https://developer.hashicorp.com/vault/api-docs/secret/databases#generate-credentials) -
    /// mapped explicitly rather than relying on case-insensitive matching, since Vault's naming
    /// convention (snake_case) differs structurally from .NET's (PascalCase), not just by case.
    /// </summary>
    /// <param name="LeaseId">Vault's own lease identifier.</param>
    /// <param name="LeaseDurationSeconds">Vault's granted TTL, in seconds.</param>
    private sealed record VaultLeaseResponse(
        [property: JsonPropertyName("lease_id")] string? LeaseId,
        [property: JsonPropertyName("lease_duration")] int LeaseDurationSeconds);

    /// <summary>Request body for Vault's /v1/sys/leases/revoke endpoint.</summary>
    /// <param name="LeaseId">The lease to revoke.</param>
    private sealed record VaultRevokeRequest([property: JsonPropertyName("lease_id")] string LeaseId);
}
