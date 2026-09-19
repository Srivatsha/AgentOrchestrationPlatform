// File: TenantQuotaRecord.cs
// The EF Core persistence-shape mirror of tenancy.TenantQuotas (data-model-specification.md §4),
// kept separate from Application.Models.TenantQuota so this table's exact column shape can
// evolve without changing the interface every caller of ITenantQuotaService depends on. This is
// the only entity this library persists against - Do-not: "don't let this become a service with
// its own database calls beyond reading tenancy.*."

namespace AgentPlatform.MultiTenancy.Infrastructure.Persistence;

/// <summary>
/// Read-mapped shape of one row in <c>tenancy.TenantQuotas</c>.
/// </summary>
public sealed class TenantQuotaRecord
{
    /// <summary>The tenant this quota row belongs to (primary key, FK to tenancy.Tenants).</summary>
    public Guid TenantId { get; set; }

    /// <summary>Maximum concurrently active workflow runs.</summary>
    public int MaxActiveRuns { get; set; }

    /// <summary>Maximum LLM tokens consumable per rolling day.</summary>
    public long MaxTokensPerDay { get; set; }

    /// <summary>Maximum credential leases issuable per rolling hour.</summary>
    public int MaxCredentialLeasesPerHour { get; set; }
}
