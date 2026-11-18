// File: EfTenantCredentialQuotaReader.cs
// The real implementation of ITenantCredentialQuotaReader - combines the ceiling from
// tenancy.TenantQuotas with the current usage counted from this component's own,
// real, insert-only security.CredentialAuditLog table. This is the one reader that touches
// two schemas in a single query (an explicit join, not two round-trips into application code
// that would then have to reconcile them itself).

namespace AgentPlatform.CredentialBroker.Infrastructure.Persistence.Readers;

using AgentPlatform.CredentialBroker.Application.Interfaces;
using AgentPlatform.CredentialBroker.Application.Models;
using AgentPlatform.CredentialBroker.Domain.ValueObjects;

using Microsoft.EntityFrameworkCore;

/// <summary>
/// Computes quota status by joining the real <c>tenancy.TenantQuotas</c> ceiling against a
/// live count from the real <c>security.CredentialAuditLog</c> table.
/// </summary>
public sealed class EfTenantCredentialQuotaReader : ITenantCredentialQuotaReader
{
    private readonly CredentialBrokerDbContext _dbContext;

    /// <summary>Creates the reader over the given <see cref="CredentialBrokerDbContext"/>.</summary>
    /// <param name="dbContext">The narrow DbContext mapped to this component's four tables.</param>
    public EfTenantCredentialQuotaReader(CredentialBrokerDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Look up the tenant's configured MaxCredentialLeasesPerHour from tenancy.TenantQuotas.
    ///    A missing row is represented as a null ceiling (fail-closed - see
    ///    PolicyEvaluatorService's own handling of a null MaxLeasesPerHour).
    /// 2. Count real "Allow"-decision rows in security.CredentialAuditLog whose RunId belongs
    ///    to this tenant (via a join to execution.RunHistory, since the audit table itself
    ///    doesn't carry TenantId directly - see data-model-specification.md §4.5) and whose
    ///    IssuedAt falls within the caller-supplied window.
    /// 3. Return both numbers together so PolicyEvaluatorService can compare them without
    ///    knowing how either was computed.
    /// </remarks>
    public async Task<TenantCredentialQuotaStatus> GetQuotaStatusAsync(TenantId tenantId, DateTimeOffset windowStart)
    {
        var quotaRecord = await _dbContext.TenantQuotas
            .AsNoTracking()
            .FirstOrDefaultAsync(q => q.TenantId == tenantId.Value)
            .ConfigureAwait(false);

        var windowStartUtc = windowStart.UtcDateTime;

        var currentCount = await (
            from audit in _dbContext.CredentialAuditLog.AsNoTracking()
            join run in _dbContext.RunHistory.AsNoTracking() on audit.RunId equals run.RunId
            where run.TenantId == tenantId.Value
                  && audit.Decision == "Allow"
                  && audit.IssuedAt != null
                  && audit.IssuedAt >= windowStartUtc
            select audit.AuditId
        ).CountAsync().ConfigureAwait(false);

        return new TenantCredentialQuotaStatus(quotaRecord?.MaxCredentialLeasesPerHour, currentCount);
    }
}
