// File: EfPromotionPolicyProvider.cs
// EF Core-backed IPromotionPolicyProvider.
// build-simple-approvals (2026-12-02): the tenant answer now comes from the ONE setting "Require a second person" (tenancy.TenantApprovalSettings, migration 0085); the old per-tenant
// registry.TenantPromotionPolicy value was folded into it by that migration (if either the old value or the new default said "require", it requires) and is no longer read.
// The rest of this header is the history of the original read, which used registry.TenantPromotionPolicy (this
// component's own additive table - see IPromotionPolicyProvider.cs's file header for why it
// exists). Queried with IgnoreQueryFilters(): this read happens on behalf of a specific
// caller-supplied tenantId (the version author's/approver's tenant), not the ambient
// ITenantContextAccessor.Current, so the normal global filter (which compares against the
// ambient tenant) is not the right tool here - it would either coincidentally match or wrongly
// return nothing depending on which tenant is "current," neither of which is what this lookup
// means. Per AgentPlatform.MultiTenancy's own established convention
// (IgnoreQueryFiltersConventionTests), an explicit override is marked with a comment rather than
// silently bypassing isolation.
//
// CROSS-CHUNK FIX (by build-web-api-gateway, against this already-Approved build-workflow-registry
// chunk - see build-web-api-gateway's own ledger entry and completion report for the full
// account): IsMakerCheckerRequiredAsync's query originally compared `p.TenantId.Value == tenantId`
// - reaching into the value-converted TenantId property's own .Value member inside the LINQ
// predicate, which EF Core cannot translate to SQL (it throws InvalidOperationException:
// "could not be translated" for EVERY call, regardless of whether a matching row exists - this is
// a query-shape failure, not a data-dependent one). This was never caught by
// build-workflow-registry's own "Approved" test suite because
// tests/AgentPlatform.WorkflowRegistry.Tests/Integration/PromotionServiceIntegrationTests.cs
// constructs EfPromotionService directly against a FAKE IPromotionPolicyProvider double
// (AlwaysRequireMakerCheckerPolicyProvider/NeverRequireMakerCheckerPolicyProvider) in every one of
// its test cases - the REAL EfPromotionPolicyProvider was never exercised against a real database
// by any test in this solution before build-web-api-gateway's own real-DI-container integration
// tests (which resolve the genuine IPromotionService/IPromotionPolicyProvider exactly as
// production does) hit it for the first time. Left unfixed, this means EVERY real call to
// IPromotionService.PromoteAsync in production throws for every tenant (there is no code path
// anywhere in the platform that inserts a registry.TenantPromotionPolicy row, so this method is
// ALWAYS reached) - a platform-breaking defect, not a narrow edge case. The fix compares the
// whole converted property (`p.TenantId == new TenantId(tenantId)`), which EF Core's SQL Server
// provider translates correctly via the property's own configured HasConversion - confirmed by
// this exact fix making build-web-api-gateway's real-database integration tests pass. Flagged to
// the Architect for independent re-verification against build-workflow-registry's own Definition
// of Done, per this fix's cross-chunk nature.

using Microsoft.EntityFrameworkCore;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;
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
    /// 1. Read the tenant's "Require a second person" setting (see <see cref="IsSecondPersonRequiredAsync"/>): off means no separation anywhere, whatever an environment asks for.
    /// 2. If the tenant has no row, the setting is on (require maker-checker) - the secure default, so a tenant that has never configured it is not silently exempted.
    /// 3. A tenant that requires separation still only gets it where the environment asks for it,
    ///    read from ref.EnvironmentCodes (0028_Ref_EnvironmentPromotionReview.sql) so the rule can
    ///    change without a deployment. An environment with no row is treated as requiring it.
    /// </remarks>
    public async Task<bool> IsMakerCheckerRequiredAsync(Guid tenantId, string environmentCode, CancellationToken cancellationToken = default)
    {
        // build-simple-approvals: the tenant answer is the ONE setting "Require a second person" (migration 0085 folded the old per-tenant promotion value into it).
        if (!await IsSecondPersonRequiredAsync(tenantId, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        var environment = await _db.Database
            .SqlQuery<bool>($"SELECT RequiresSeparateApprover AS Value FROM ref.EnvironmentCodes WHERE EnvironmentCode = {environmentCode}")
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        return environment.Count == 0 || environment[0];
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the tenant's row of tenancy.TenantApprovalSettings by the caller-supplied tenant id (a parameterized query; the same explicit-tenant reasoning as the file header).
    /// 2. No row means "required" (fail closed); a row with RequireSecondPerson = 0 is the only way to turn it off.
    /// </remarks>
    public async Task<bool> IsSecondPersonRequiredAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        var rows = await _db.Database
            .SqlQuery<bool>($"SELECT RequireSecondPerson AS Value FROM tenancy.TenantApprovalSettings WHERE TenantId = {tenantId}")
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Count == 0 || rows[0];
    }
}
