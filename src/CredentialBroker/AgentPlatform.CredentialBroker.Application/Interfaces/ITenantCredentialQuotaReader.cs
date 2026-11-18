// File: ITenantCredentialQuotaReader.cs
// A read port combining tenancy.TenantQuotas (the ceiling) with the real, insert-only
// security.CredentialAuditLog table this component itself owns (the current usage) - the
// policy evaluator's third check. See IRunHistoryReader.cs's header for why this is its own
// narrow interface.

namespace AgentPlatform.CredentialBroker.Application.Interfaces;

using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;

/// <summary>Read-only access to a tenant's configured quota and its current usage in a trailing window.</summary>
public interface ITenantCredentialQuotaReader
{
    /// <summary>
    /// Computes a tenant's quota ceiling and how many Allow decisions it has already used
    /// within the given window.
    /// </summary>
    /// <param name="tenantId">The tenant to evaluate.</param>
    /// <param name="windowStart">
    /// The start of the trailing window to count Allow decisions in (the caller passes
    /// <c>DateTimeOffset.UtcNow - 1 hour</c> for the "per hour" quota; kept as a parameter,
    /// not computed here, so tests can pin the window instead of racing wall-clock time).
    /// </param>
    Task<TenantCredentialQuotaStatus> GetQuotaStatusAsync(TenantId tenantId, DateTimeOffset windowStart);
}
