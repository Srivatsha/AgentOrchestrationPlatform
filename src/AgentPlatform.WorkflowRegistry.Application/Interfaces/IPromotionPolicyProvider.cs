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
    /// Determines whether the given tenant requires the promotion/rollback approver to differ
    /// from the version's author.
    /// </summary>
    /// <param name="tenantId">The tenant whose policy is being checked (the raw
    /// <c>tenancy.Tenants.TenantId</c> GUID - see WorkflowDefinition.cs's file header for why
    /// Domain/Application stay at a raw Guid rather than MultiTenancy's own TenantId type).</param>
    /// <param name="cancellationToken">Propagates cancellation of the underlying read.</param>
    /// <returns><c>true</c> if maker-checker separation is required for this tenant; defaults to
    /// <c>true</c> (the secure default) when no explicit policy row exists.</returns>
    Task<bool> IsMakerCheckerRequiredAsync(Guid tenantId, CancellationToken cancellationToken = default);
}
