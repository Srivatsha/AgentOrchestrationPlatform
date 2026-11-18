// File: ICallerContextAccessor.cs
// A NEW ambient port this chunk introduces, deliberately modeled on
// AgentPlatform.MultiTenancy.Application.Interfaces.ITenantContextAccessor (populated once per
// request by whichever host authenticates the caller, read everywhere else via DI - never read
// from HttpContext.User claims directly outside that one population point).
//
// WHY THIS EXISTS - A GENUINE GAP IN A FIXED SIGNATURE, FLAGGED FOR ARCHITECT REVIEW.
// component-technical-specification.md §17's IAssetWriter.UpsertTextAsync(name, projectId, value)
// (and its Integer/Bool/Json/CredentialPointer/Delete siblings) carry no explicit "who is calling"
// parameter, yet §17's own Security checklist requires every mutation to be checked through
// IPermissionChecker.HasPermissionAsync(tenantId, userId, code) - which needs a userId this fixed
// signature does not supply. This is the SAME gap build-projects-service's own
// ICallerContextAccessor.cs already identified and closed for the structurally identical problem
// (IProjectService.CreateAsync/IProjectMembershipService's own fixed signatures), independently
// re-discovered here since the two chunks are built by separate, concurrent agent invocations with
// no shared kernel to carry a single resolution. The same two options were weighed, with the same
// outcome: widening the fixed §17 signatures would violate team-member.md's "do not improvise a
// different shape" rule for a contract Console's own future consumer already codes against in its
// literal form; an ambient accessor, symmetric with the Multi-Tenancy library's own TenantId slot,
// keeps every §17 signature byte-identical. This is a judgment call, not an Architect-pre-approved
// decision - it is called out explicitly in this chunk's completion report for confirmation.

namespace AgentPlatform.AssetsService.Application.Interfaces;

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
