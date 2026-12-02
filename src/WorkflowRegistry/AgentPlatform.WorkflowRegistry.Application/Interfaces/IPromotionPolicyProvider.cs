// File: IPromotionPolicyProvider.cs
// Backs IPromotionService's "configurable per tenant policy" requirement
// (component-technical-specification.md §4's PromoteAsync doc comment, Step 1). No table for a
// per-tenant policy setting exists in data-model-specification.md §4.2 as written - this is a
// genuine, small gap between the interface's stated requirement and the schema, resolved here
// (not escalated) the same way build-multitenancy-library's ledger entry resolved its own EF
// Core model-cache constraint: a real, additive, fully-documented fix that changes no already-
// fixed interface signature. See Infrastructure/Persistence/Records/TenantPromotionPolicyRecord.cs
// and the new registry.TenantPromotionPolicy table (0012_Registry_WorkflowRegistryExtensions.sql,
// mirrored into data-model-specification.md §4.2) for the concrete resolution. Reported to the
// Architect as a deviation worth recording, not silently introduced.

namespace AgentPlatform.WorkflowRegistry.Application.Interfaces;

/// <summary>Reads a tenant's configured maker-checker enforcement policy for promotions.</summary>
public interface IPromotionPolicyProvider
{
    /// <summary>
    /// Determines whether a promotion or rollback in the given environment must be approved by
    /// someone other than the version's author. Both the environment's configuration and the
    /// tenant's policy must ask for it.
    /// </summary>
    /// <param name="tenantId">The tenant whose policy is being checked (the raw
    /// <c>tenancy.Tenants.TenantId</c> GUID - see WorkflowDefinition.cs's file header for why
    /// Domain/Application stay at a raw Guid rather than MultiTenancy's own TenantId type).</param>
    /// <param name="environmentCode">The environment being promoted to or rolled back, as in <c>ref.EnvironmentCodes</c>.</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying read.</param>
    /// <returns><c>true</c> if separation is required here; defaults to <c>true</c> (the secure
    /// default) when no tenant policy row or no environment row exists.</returns>
    Task<bool> IsMakerCheckerRequiredAsync(Guid tenantId, string environmentCode, CancellationToken cancellationToken = default);

    /// <summary>
    /// build-simple-approvals: reads the ONE tenant setting "Require a second person" (tenancy.TenantApprovalSettings; the old per-tenant promotion value is folded into it by migration 0085).
    /// Used to mark a promotion the author gave to their own version as self-approved. A provider that does not read the setting reports "required".
    /// </summary>
    /// <param name="tenantId">The tenant (the raw GUID).</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying read.</param>
    /// <returns>True when the tenant requires a second person (also when it has no row).</returns>
    Task<bool> IsSecondPersonRequiredAsync(Guid tenantId, CancellationToken cancellationToken = default) => Task.FromResult(true);
}
