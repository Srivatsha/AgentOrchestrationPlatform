// File: AuthorizationPolicyNames.cs
// Named AuthorizationPolicy constants, per component-technical-specification.md §3's Security
// checklist: "Policy-based authorization per endpoint ([Authorize(Policy = "CanPromoteWorkflow")]),
// no role checks inlined in controller bodies." New authorization rules are added here as a new
// named policy registration (Program.cs), never as an inline role check in a controller action -
// OCP, per §3's own SOLID text ("new authorization rules are added as named AuthorizationPolicy
// registrations, not by editing existing controller action filters").

namespace AgentPlatform.WebApiGateway.Api.Auth;

/// <summary>Named authorization policies this component registers and enforces per endpoint.</summary>
public static class AuthorizationPolicyNames
{
    /// <summary>Required to call <c>POST /api/v1/runs</c> - an Operator or Admin role claim.</summary>
    public const string CanStartRun = "CanStartRun";

    /// <summary>Required to call <c>GET /api/v1/runs/{'{'}runId{'}'}</c> - any authenticated role (Operator, Viewer, Approver, Admin).</summary>
    public const string CanReadRun = "CanReadRun";

    /// <summary>Cancelling a run (section 22). Operator and Admin for now; <c>runs.cancel</c> is seeded for Admin, Project Owner and Author so build-identity-provider can move this onto IPermissionChecker.</summary>
    public const string CanCancelRun = "CanCancelRun";

    /// <summary>Required to call <c>POST /api/v1/approvals/{'{'}taskId{'}'}/resolve</c> - an Approver or Admin role claim.</summary>
    public const string CanResolveApproval = "CanResolveApproval";

    /// <summary>
    /// Required to call <c>GET /api/v1/connector-catalog</c> - any authenticated role (Operator,
    /// Viewer, Approver, Admin). Kept as its own named policy, distinct from
    /// <see cref="CanReadRun"/>, even though the current role set is identical - the catalog is a
    /// different resource (Studio's node palette, not a run), so a future narrowing of either
    /// policy's role set never accidentally couples to the other (OCP).
    /// </summary>
    public const string CanReadConnectorCatalog = "CanReadConnectorCatalog";
}
