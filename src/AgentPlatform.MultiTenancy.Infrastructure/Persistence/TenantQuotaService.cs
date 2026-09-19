// File: TenantQuotaService.cs
// The concrete implementation of ITenantQuotaService, reading tenancy.TenantQuotas through
// TenantQuotaDbContext. Evaluation methods (HasActiveRunCapacityAsync etc.) take the caller's
// current-usage figure rather than counting it themselves - this library has no visibility into
// execution.RunHistory, observability.CostLedger, or the Broker's lease ledger, per this
// chunk's Do-not list.

using Microsoft.EntityFrameworkCore;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Application.Models;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.MultiTenancy.Infrastructure.Persistence;

/// <summary>
/// Reads tenant quota configuration from <c>tenancy.TenantQuotas</c> and evaluates
/// caller-supplied usage figures against it.
/// </summary>
public sealed class TenantQuotaService : ITenantQuotaService
{
    private readonly TenantQuotaDbContext _dbContext;

    /// <summary>
    /// Creates the service over the given quota-reading DbContext.
    /// </summary>
    /// <param name="dbContext">The scoped <see cref="TenantQuotaDbContext"/> to read from.</param>
    public TenantQuotaService(TenantQuotaDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the tenant's row from tenancy.TenantQuotas with no tracking (this is a pure read).
    /// 2. Throw if no row exists - every provisioned tenant must have one; there is no default.
    /// 3. Project the persistence record into the Application-level TenantQuota view model.
    /// </remarks>
    public async Task<TenantQuota> GetQuotaAsync(TenantId tenantId, CancellationToken cancellationToken = default)
    {
        var record = await _dbContext.TenantQuotas
            .AsNoTracking()
            .FirstOrDefaultAsync(q => q.TenantId == tenantId.Value, cancellationToken)
            .ConfigureAwait(false);

        if (record is null)
        {
            throw new KeyNotFoundException($"No tenancy.TenantQuotas row exists for tenant {tenantId}.");
        }

        return new TenantQuota(tenantId, record.MaxActiveRuns, record.MaxTokensPerDay, record.MaxCredentialLeasesPerHour);
    }

    /// <inheritdoc />
    public async Task<bool> HasActiveRunCapacityAsync(TenantId tenantId, int currentActiveRunCount, CancellationToken cancellationToken = default)
    {
        var quota = await GetQuotaAsync(tenantId, cancellationToken).ConfigureAwait(false);
        return currentActiveRunCount < quota.MaxActiveRuns;
    }

    /// <inheritdoc />
    public async Task<bool> HasDailyTokenBudgetAsync(TenantId tenantId, long tokensConsumedToday, CancellationToken cancellationToken = default)
    {
        var quota = await GetQuotaAsync(tenantId, cancellationToken).ConfigureAwait(false);
        return tokensConsumedToday < quota.MaxTokensPerDay;
    }

    /// <inheritdoc />
    public async Task<bool> HasCredentialLeaseCapacityAsync(TenantId tenantId, int leasesIssuedInLastHour, CancellationToken cancellationToken = default)
    {
        var quota = await GetQuotaAsync(tenantId, cancellationToken).ConfigureAwait(false);
        return leasesIssuedInLastHour < quota.MaxCredentialLeasesPerHour;
    }
}
