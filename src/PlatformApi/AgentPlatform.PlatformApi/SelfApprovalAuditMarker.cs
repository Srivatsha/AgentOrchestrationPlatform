// File: SelfApprovalAuditMarker.cs
// build-simple-approvals: puts the "selfApproved" flag on the audit record of a request in which a maker approved, published or promoted their OWN item (the tenant setting "Require a second person" is off).
// The approval services (agent, tool, definition, connection revision, promotion) mark a per-request SelfApprovalNote when the one approval rule answers SelfApproved; this middleware sits just inside
// the request audit, and after the endpoint finished successfully it copies that mark onto the request's audit facts, so the [Audited] record the pipeline writes carries selfApproved = true (an
// attribute the event type declares). Connection approvals and project link approvals write their own records and carry the flag themselves. A refused or failed request is never marked. Nothing
// but a flag is recorded: no identity, no item name, no free text.

using AgentPlatform.AgentCatalog.Domain.Rules;
using AgentPlatform.Audit.AspNetCore;

namespace AgentPlatform.PlatformApi;

/// <summary>Registers the self-approval audit marker in the request pipeline.</summary>
public static class SelfApprovalAuditMarkerExtensions
{
    /// <summary>Adds the marker. Place it directly after UseRequestAudit, so it runs inside the audit's own wrapper.</summary>
    /// <param name="app">The application builder.</param>
    /// <returns>The same builder, for chaining.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Let the rest of the pipeline (authentication, authorization and the endpoint) run first.
    /// 2. If the request ended below 400 and its scoped self-approval note was marked, set the "selfApproved" fact; the audit middleware reads the facts after this returns.
    /// </remarks>
    public static IApplicationBuilder UseSelfApprovalAuditMarker(this IApplicationBuilder app) =>
        app.Use(async (context, next) =>
        {
            await next().ConfigureAwait(false);
            if (context.Response.StatusCode < 400 && context.RequestServices.GetService<SelfApprovalNote>() is { IsSelfApproved: true })
            {
                context.AuditFacts().Set(ApprovalRule.SelfApprovedAttribute, true);
            }
        });
}
