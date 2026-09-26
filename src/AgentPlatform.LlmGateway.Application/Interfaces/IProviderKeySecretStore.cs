// File: IProviderKeySecretStore.cs
// This chunk's Definition of Done: "Provider API keys are fetched via the Credential Broker or
// Vault directly - never in appsettings or an environment variable committed anywhere." The
// Credential Broker's own ICredentialBroker.RequestAsync(CredentialRequest) is structurally the
// wrong shape for this: it requires a RunId that must already exist as a row in
// execution.RunHistory (security.CredentialAuditLog.RunId is a real, enforced NOT NULL FOREIGN
// KEY - see that chunk's own ledger entry), because it was designed for per-run leases against
// target systems a workflow acts on (Salesforce, a mainframe, a database) - not for a
// system-level secret like an LLM provider's API key, which this Gateway needs before any run
// even exists yet (e.g. at host startup, to build a provider's HttpClient) and which is shared
// across every run and tenant, not scoped to one. The DoD text's own wording ("... or Vault
// directly") already anticipates this: this port and its VaultHttpProviderKeySecretStore adapter
// are the "Vault directly" path, exactly parallel to how build-credential-broker's own
// VaultHttpSecretBackend is the direct-Vault path for per-run dynamic secrets. This is a design
// decision documented here, not a silent deviation from routing everything through the Broker.

namespace AgentPlatform.LlmGateway.Application.Interfaces;

/// <summary>
/// Fetches a provider's API key from a secret store. Never appsettings, never an environment
/// variable committed anywhere - see this file's header for why this is a direct-Vault path
/// rather than routing through <c>ICredentialBroker</c>.
/// </summary>
public interface IProviderKeySecretStore
{
    /// <summary>
    /// Retrieves the current API key for the given provider.
    /// </summary>
    /// <param name="providerId">The provider id (e.g. "anthropic", "openai") whose key to fetch.</param>
    /// <param name="ct">Propagates cancellation of the underlying secret-store call.</param>
    /// <returns>The provider's current API key. Never logged or included in any exception message by any caller of this method.</returns>
    /// <exception cref="KeyNotFoundException">Thrown when no key is configured for <paramref name="providerId"/>.</exception>
    Task<string> GetApiKeyAsync(string providerId, CancellationToken ct);
}
