// File: ICallerContextAccessor.cs
// A NEW ambient port this chunk introduces, deliberately modeled on
// AgentPlatform.MultiTenancy.Application.Interfaces.ITenantContextAccessor (populated once per
// request by whichever host authenticates the caller, read everywhere else via DI - never read
// from HttpContext.User claims directly outside that one population point).
//
// WHY THIS EXISTS - A GENUINE GAP IN A FIXED SIGNATURE, FLAGGED FOR ARCHITECT REVIEW.
// component-technical-specification.md §15's IProjectService.CreateAsync(name, description) and
// IProjectMembershipService.AddMemberAsync/RemoveMemberAsync(projectId, userId, ...) carry no
// explicit "who is calling" parameter - unlike build-approvals-hitl's own
// IApprovalTaskService.ResolveAsync(taskId, decision, resolver, comment), which threads the acting
// user explicitly. Yet this chunk's own Definition of Done requires a real caller identity for two
// things §15 itself demands: Project.CreatedBy on a new project, and the projects.manage
// permission check (IPermissionChecker.HasPermissionAsync(tenantId, userId, code) - note it also
// takes a userId) on every membership write.
//
// Two ways to close this gap were considered: (a) widen the fixed interfaces with an extra
// parameter, which team-member.md's "do not improvise a different shape" rule weighs against for a
// contract other chunks (and this chunk's own Console-facing consumer) already code against in its
// literal §15 form; (b) introduce an ambient accessor, symmetric with the TenantId one the
// Multi-Tenancy library already established as this platform's sanctioned mechanism for exactly
// this class of problem. (b) is what this file does - it keeps every §15 signature byte-identical.
// This is a judgment call, not an Architect-pre-approved decision; it is called out explicitly in
// this chunk's completion report for confirmation.

namespace AgentPlatform.ProjectsService.Application.Interfaces;

/// <summary>Populated once per request/orchestration by whichever host authenticates the caller;
/// read everywhere else this component needs to know who is acting.</summary>
public interface ICallerContextAccessor
{
    /// <summary>
    /// The user id of the caller for the current request or orchestration scope.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown if read before the hosting layer has
    /// populated it for this scope - there is no default caller to fall back to.</exception>
    Guid CurrentUserId { get; }
}
