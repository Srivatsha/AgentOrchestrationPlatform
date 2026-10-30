// File: ICallerContextAccessor.cs
// A NEW ambient port this chunk introduces, deliberately modeled on
// AgentPlatform.MultiTenancy.Application.Interfaces.ITenantContextAccessor (populated once per
// request by whichever host authenticates the caller, read everywhere else via DI - never read
// from HttpContext.User claims directly outside that one population point) - the SAME judgment call
// build-projects-service's own ICallerContextAccessor.cs already made and flagged for Architect
// review, for the identical kind of genuine gap.
//
// WHY THIS EXISTS - A GENUINE GAP IN A FIXED SIGNATURE, FLAGGED FOR ARCHITECT REVIEW.
// component-technical-specification.md §18's IPersonaAssignmentService.AssignAsync/RevokeAsync(
// tenantId, userId, personaRoleId) carry no separate "who is calling" parameter - `userId` here is
// the SUBJECT of the grant (the user receiving or losing a persona), not necessarily the acting
// caller (e.g. a tenant Admin granting the Approver persona to a different teammate). Yet this
// chunk's own Security checklist requires exactly that distinct identity: "AssignAsync/RevokeAsync
// themselves require the CALLER to hold personas.manage" - a different person than `userId` in the
// general case.
//
// Two ways to close this gap were considered: (a) widen the fixed interface with an extra
// parameter, which team-member.md's "do not improvise a different shape" rule weighs against for a
// contract other chunks already code against in its literal §18 form; (b) introduce an ambient
// accessor, symmetric with the TenantId one Multi-Tenancy already established as this platform's
// sanctioned mechanism for exactly this class of problem - and already reused once, identically, by
// build-projects-service. (b) is what this file does - it keeps §18's signatures byte-identical.
// This is a judgment call, not an Architect-pre-approved decision; it is called out explicitly in
// this chunk's completion report for confirmation, same as its sibling's own instance of it.

namespace AgentPlatform.IdentityAccess.Application.Interfaces;

/// <summary>Populated once per request/orchestration by whichever host authenticates the caller;
/// read everywhere else this component needs to know who is acting (distinct from the `userId`
/// parameter of a grant, which names the SUBJECT, not necessarily the actor).</summary>
public interface ICallerContextAccessor
{
    /// <summary>
    /// The user id of the caller for the current request or orchestration scope.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown if read before the hosting layer has
    /// populated it for this scope - there is no default caller to fall back to.</exception>
    Guid CurrentUserId { get; }
}
