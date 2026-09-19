// File: TenantQuota.cs
// The application-level view of one tenant's configured limits, projected from
// tenancy.TenantQuotas. It lives in Models/ (not Dtos/) because it is an internal computed view
// this library's own ITenantQuotaService returns to callers - not a wire-format shape owned by
// some Api layer, and not a persistence entity (that is Infrastructure/Persistence's
// TenantQuotaRecord, which this type is deliberately kept separate from so a schema-shape
// change in the persistence record doesn't ripple into every caller of this interface).

using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.MultiTenancy.Application.Models;

/// <summary>
/// A tenant's configured resource limits, as read from <c>tenancy.TenantQuotas</c>.
/// </summary>
/// <param name="TenantId">The tenant these limits apply to.</param>
/// <param name="MaxActiveRuns">The maximum number of concurrently active workflow runs allowed.</param>
/// <param name="MaxTokensPerDay">The maximum number of LLM tokens this tenant may consume per
/// rolling day.</param>
/// <param name="MaxCredentialLeasesPerHour">The maximum number of credential leases the Broker
/// may issue to this tenant per rolling hour.</param>
public sealed record TenantQuota(
    TenantId TenantId,
    int MaxActiveRuns,
    long MaxTokensPerDay,
    int MaxCredentialLeasesPerHour);
