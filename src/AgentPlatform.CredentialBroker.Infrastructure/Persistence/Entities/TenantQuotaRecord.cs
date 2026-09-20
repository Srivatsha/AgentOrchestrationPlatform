// File: TenantQuotaRecord.cs
// The EF Core read-mapped shape of the one column this component needs from
// tenancy.TenantQuotas (data-model-specification.md §4.1) - only
// MaxCredentialLeasesPerHour; MaxActiveRuns/MaxTokensPerDay belong to other components'
// checks, not this one's, and are deliberately omitted.

namespace AgentPlatform.CredentialBroker.Infrastructure.Persistence.Entities;

/// <summary>Read-mapped shape of the column this component needs from <c>tenancy.TenantQuotas</c>.</summary>
public sealed class TenantQuotaRecord
{
    /// <summary>Primary key - the tenant this quota row belongs to.</summary>
    public Guid TenantId { get; set; }

    /// <summary>Maximum credential leases issuable per rolling hour.</summary>
    public int MaxCredentialLeasesPerHour { get; set; }
}
