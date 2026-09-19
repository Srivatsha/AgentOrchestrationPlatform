// File: ClaimBasedTenantResolutionStrategy.cs
// The mandatory first (and, today, only-registered) strategy in the resolution pipeline, per
// this chunk's Deliverables ("at least the claim-based ITenantResolutionStrategy") and the
// Security checklist's requirement that resolution order be fixed and documented. It reads the
// tenant identity from a validated authentication claim - never from a request parameter or
// header a caller could forge - which is what OWASP A01 (Broken Access Control) requires:
// authorization-relevant identity comes from validated claims, never client-supplied input.

using System.Security.Claims;

using Microsoft.AspNetCore.Http;

using AgentPlatform.MultiTenancy.Application.Interfaces;
using AgentPlatform.MultiTenancy.Domain.ValueObjects;

namespace AgentPlatform.MultiTenancy.Infrastructure.Resolution;

/// <summary>
/// Resolves the current tenant from a <c>tenant_id</c> claim on the authenticated user
/// principal. Returns null (never throws) when the claim is absent or malformed, so the
/// resolution pipeline can fall through to the next configured strategy, if any.
/// </summary>
public sealed class ClaimBasedTenantResolutionStrategy : ITenantResolutionStrategy
{
    /// <summary>The claim type this strategy reads the tenant identity from.</summary>
    public const string TenantIdClaimType = "tenant_id";

    /// <summary>
    /// Attempts to resolve a tenant from the <c>tenant_id</c> claim on
    /// <see cref="HttpContext.User"/>.
    /// </summary>
    /// <param name="context">The current request's <see cref="HttpContext"/>.</param>
    /// <returns>The resolved tenant if the claim is present and well-formed; otherwise null.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the tenant_id claim off the authenticated principal, if any.
    /// 2. Parse it as a TenantId, rejecting a missing, malformed, or empty-GUID value the same
    ///    way (return null) rather than throwing - this is a resolution miss, not an error, and
    ///    lets the pipeline try the next strategy uniformly (LSP, per §12's SOLID application).
    /// </remarks>
    public Task<TenantId?> TryResolveAsync(HttpContext context)
    {
        var claimValue = context.User?.FindFirst(TenantIdClaimType)?.Value;

        return Task.FromResult(
            TenantId.TryParse(claimValue, out var tenantId)
                ? tenantId
                : (TenantId?)null);
    }
}
