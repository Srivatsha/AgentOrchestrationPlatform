// File: AuthorizationPolicyNames.cs
// Named AuthorizationPolicy constants (each backed by PermissionAuthorizationHandler), per component-technical-specification.md §3's Security
// checklist: "Policy-based authorization per endpoint ([Authorize(Policy = "CanPromoteWorkflow")]),
// no role checks inlined in controller bodies." New authorization rules are added here as a new
// named policy registration (Program.cs), never as an inline role check in a controller action -
// OCP, per §3's own SOLID text ("new authorization rules are added as named AuthorizationPolicy
// registrations, not by editing existing controller action filters").

namespace AgentPlatform.WebApiGateway.Api.Auth;

/// <summary>Named authorization policies this component registers and enforces per endpoint.</summary>
public static class AuthorizationPolicyNames
{
    /// <summary>Required to call <c>POST /api/v1/runs</c> - the <c>runs.start</c> permission.</summary>
    public const string CanStartRun = "CanStartRun";

    /// <summary>Required to call <c>GET /api/v1/runs/{'{'}runId{'}'}</c> - the <c>runs.view</c> permission.</summary>
    public const string CanReadRun = "CanReadRun";

    /// <summary>Cancelling a run (section 22). the <c>runs.cancel</c> permission (seeded for Admin, Project Owner and Author).</summary>
    public const string CanCancelRun = "CanCancelRun";

    /// <summary>Required to call <c>POST /api/v1/approvals/{'{'}taskId{'}'}/resolve</c> - the <c>approvals.resolve</c> permission.</summary>
    public const string CanResolveApproval = "CanResolveApproval";

    /// <summary>
    /// Required to call <c>GET /api/v1/connector-catalog</c> - the <c>workflows.view</c> permission.
    /// Kept as its own named policy, distinct from <see cref="CanReadRun"/>, because the catalog is a
    /// different resource (Studio's node palette, not a run), so narrowing either never couples to the other.
    /// </summary>
    public const string CanReadConnectorCatalog = "CanReadConnectorCatalog";

    /// <summary>Re-running a run: the <c>runs.start</c> permission, with NO trigger-caller fallback (a trigger may only start its own workflow).</summary>
    public const string CanRerunRun = "CanRerunRun";

    /// <summary>Reading Workflow Studio data (layouts, chat sessions, comments, audit feed, member directory): <c>workflows.view</c>.</summary>
    public const string CanViewWorkflow = "CanViewWorkflow";

    /// <summary>Changing Workflow Studio data (chat turns, chat session writes, layouts): <c>workflows.author</c>.</summary>
    public const string CanAuthorWorkflow = "CanAuthorWorkflow";

    /// <summary>Reading agents, tools and versions (section 21): <c>agents.view</c>.</summary>
    public const string CanViewAgent = "CanViewAgent";

    /// <summary>Creating and editing agents, saving drafts, archiving (section 21): <c>agents.manage</c>.</summary>
    public const string CanManageAgent = "CanManageAgent";

    /// <summary>Publishing an agent version (section 21): <c>agents.publish</c>. The service re-checks it and applies maker-checker.</summary>
    public const string CanPublishAgent = "CanPublishAgent";

    /// <summary>Creating and editing tools and saving drafts (section 21): <c>tools.manage</c>.</summary>
    public const string CanManageTool = "CanManageTool";

    /// <summary>Publishing a tool version (section 21): <c>tools.publish</c>. The service re-checks it and applies maker-checker.</summary>
    public const string CanPublishTool = "CanPublishTool";

    /// <summary>llm.settings.manage: tenant routing, require-project-keys and provider keys (controllers add the administrator or project-owner rule).</summary>
    public const string CanManageLlmSettings = "CanManageLlmSettings";

    /// <summary>usage.view: the LLM usage report (the controller limits a Project Owner to their projects).</summary>
    public const string CanViewUsage = "CanViewUsage";

    /// <summary>Policy for the Admin-only user directory: requires personas.manage.</summary>
    public const string CanManagePersonas = "CanManagePersonas";
}
