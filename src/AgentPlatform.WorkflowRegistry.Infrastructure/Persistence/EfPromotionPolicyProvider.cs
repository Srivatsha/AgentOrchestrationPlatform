// File: EfPromotionPolicyProvider.cs
// EF Core-backed IPromotionPolicyProvider, reading registry.TenantPromotionPolicy (this
// component's own additive table - see IPromotionPolicyProvider.cs's file header for why it
// exists). Queried with IgnoreQueryFilters(): this read happens on behalf of a specific
// caller-supplied tenantId (the version author's/approver's tenant), not the ambient
// ITenantContextAccessor.Current, so the normal global filter (which compares against the
// ambient tenant) is not the right tool here - it would either coincidentally match or wrongly
// return nothing depending on which tenant is "current," neither of which is what this lookup
// means. Per AgentPlatform.MultiTenancy's own established convention
// (IgnoreQueryFiltersConventionTests), an explicit override is marked with a comment rather than
// silently bypassing isolation.

using Microsoft.EntityFrameworkCore;
using AgentPlatform.WorkflowRegistry.Application.Interfaces;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.Persistence;

/// <summary>EF Core-backed <see cref="IPromotionPolicyProvider"/>.</summary>
public sealed class EfPromotionPolicyProvider : IPromotionPolicyProvider
{
    private readonly WorkflowRegistryDbContext _db;

    /// <summary>Creates the provider.</summary>
    /// <param name="db">The EF Core context <c>registry.TenantPromotionPolicy</c> is read through.</param>
    public EfPromotionPolicyProvider(WorkflowRegistryDbContext db)
    {
        _db = db;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Look up the policy row for the given tenant, explicitly bypassing the ambient tenant
    ///    filter - see this file's header for why.
    ///    TENANT-ISOLATION-OVERRIDE: this method is looking up a specific, caller-supplied
    ///    tenantId (never the current request's own tenant by coincidence), so filtering by the
    ///    ambient ITenantContextAccessor.Current would be the wrong comparison, not a stronger one.
    /// 2. If no row exists, default to true (require maker-checker) - the secure default per this
    ///    component's own checklist ("Maker-checker enforced server-side, not just hidden in the
    ///    UI"), so a tenant that has never configured this setting is not silently exempted.
    /// </remarks>
    public async Task<bool> IsMakerCheckerRequiredAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var policy = await _db.TenantPromotionPolicies
            .IgnoreQueryFilters()
            .SingleOrDefaultAsync(p => p.TenantId.Value == tenantId, cancellationToken)
            .ConfigureAwait(false);

        return policy?.RequireMakerChecker ?? true;
    }
}
