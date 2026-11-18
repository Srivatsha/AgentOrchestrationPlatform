// File: ITenantQuotaService.cs
// The quota-check port named in this chunk's Deliverables ("Quota-check helpers reading
// tenancy.TenantQuotas: active-run count, daily token count, credential-lease rate"). This
// library only reads tenancy.TenantQuotas for the configured limits - it deliberately does not
// own or count a tenant's actual current usage (active runs live in execution.RunHistory, token
// spend in observability.CostLedger, credential leases in the Broker's own tables), per this
// chunk's Do-not list ("don't let this become a service with its own database calls beyond
// reading tenancy.*"). Callers supply their own current-usage figure; this service answers
// whether that figure is within the tenant's configured limit.

using AgentPlatform.MultiTenancy.Application.Models;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.MultiTenancy.Application.Interfaces;

/// <summary>
/// Reads a tenant's configured quotas from <c>tenancy.TenantQuotas</c> and evaluates a
/// caller-supplied current-usage figure against them.
/// </summary>
public interface ITenantQuotaService
{
    /// <summary>
    /// Retrieves the full set of configured quotas for a tenant.
    /// </summary>
    /// <param name="tenantId">The tenant to look up.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying read.</param>
    /// <returns>The tenant's configured <see cref="TenantQuota"/>.</returns>
    /// <exception cref="KeyNotFoundException">Thrown when no quota row exists for
    /// <paramref name="tenantId"/> - every provisioned tenant must have one; a missing row is
    /// a provisioning bug, not a "use the default" case.</exception>
    Task<TenantQuota> GetQuotaAsync(TenantId tenantId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Evaluates whether a tenant has room for one more active run.
    /// </summary>
    /// <param name="tenantId">The tenant to check.</param>
    /// <param name="currentActiveRunCount">The tenant's current count of active runs, as counted
    /// by the caller (this library does not itself count rows in <c>execution.RunHistory</c>).</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying read.</param>
    /// <returns><c>true</c> if <paramref name="currentActiveRunCount"/> is strictly less than the
    /// tenant's <see cref="TenantQuota.MaxActiveRuns"/>; <c>false</c> otherwise.</returns>
    Task<bool> HasActiveRunCapacityAsync(TenantId tenantId, int currentActiveRunCount, CancellationToken cancellationToken = default);

    /// <summary>
    /// Evaluates whether a tenant still has daily token budget remaining.
    /// </summary>
    /// <param name="tenantId">The tenant to check.</param>
    /// <param name="tokensConsumedToday">Tokens already consumed today, as counted by the caller
    /// (typically from <c>observability.CostLedger</c>).</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying read.</param>
    /// <returns><c>true</c> if <paramref name="tokensConsumedToday"/> is strictly less than the
    /// tenant's <see cref="TenantQuota.MaxTokensPerDay"/>; <c>false</c> otherwise.</returns>
    Task<bool> HasDailyTokenBudgetAsync(TenantId tenantId, long tokensConsumedToday, CancellationToken cancellationToken = default);

    /// <summary>
    /// Evaluates whether a tenant may be issued one more credential lease this hour.
    /// </summary>
    /// <param name="tenantId">The tenant to check.</param>
    /// <param name="leasesIssuedInLastHour">Leases already issued in the trailing hour, as
    /// counted by the caller (the Credential Broker).</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying read.</param>
    /// <returns><c>true</c> if <paramref name="leasesIssuedInLastHour"/> is strictly less than
    /// the tenant's <see cref="TenantQuota.MaxCredentialLeasesPerHour"/>; <c>false</c> otherwise.</returns>
    Task<bool> HasCredentialLeaseCapacityAsync(TenantId tenantId, int leasesIssuedInLastHour, CancellationToken cancellationToken = default);
}
