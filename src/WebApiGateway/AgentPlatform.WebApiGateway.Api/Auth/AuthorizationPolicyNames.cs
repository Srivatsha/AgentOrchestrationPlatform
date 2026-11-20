// File: AuthorizationPolicyNames.cs
// Named authorization policies of the Gateway controllers, per component-technical-specification.md section 3's
// Security checklist (no role checks inlined in controller bodies). Since build-platform-api-consolidation every policy
// name is a CALLER POLICY: it names the principal kind (these are all person routes, so "user") and the permission, for
// example "user:runs.view". One handler (CallerAuthorizationHandler in AgentPlatform.PlatformApi.Security) serves all of
// them, answering from database personas for a user principal and refusing a service principal outright.
// The constant NAMES are kept so controllers read as before; the VALUES are the encoded declarations the
// route-enumeration test reads back from the endpoint metadata.

namespace AgentPlatform.WebApiGateway.Api.Auth;

using AgentPlatform.PlatformApi.Security.Authorization;

/// <summary>Named authorization policies this component enforces per endpoint (all user routes).</summary>
public static class AuthorizationPolicyNames
{
    private const string User = "user:";

    /// <summary>Starting a run: the <c>runs.start</c> permission (a person). Trigger-fired runs start in process, not here.</summary>
    public const string CanStartRun = User + PermissionCodes.RunsStart;

    /// <summary>Reading runs: the <c>runs.view</c> permission.</summary>
    public const string CanReadRun = User + PermissionCodes.RunsView;

    /// <summary>Cancelling a run (section 22): the <c>runs.cancel</c> permission.</summary>
    public const string CanCancelRun = User + PermissionCodes.RunsCancel;

    /// <summary>Resolving or listing approvals: the <c>approvals.resolve</c> permission.</summary>
    public const string CanResolveApproval = User + PermissionCodes.ApprovalsResolve;

    /// <summary>The connector catalog (Studio's node palette): the <c>workflows.view</c> permission, kept as its own named policy.</summary>
    public const string CanReadConnectorCatalog = User + PermissionCodes.WorkflowsView;

    /// <summary>Re-running a run: the <c>runs.start</c> permission.</summary>
    public const string CanRerunRun = User + PermissionCodes.RunsStart;

    /// <summary>Reading Workflow Studio data: <c>workflows.view</c>.</summary>
    public const string CanViewWorkflow = User + PermissionCodes.WorkflowsView;

    /// <summary>Changing Workflow Studio data: <c>workflows.author</c>.</summary>
    public const string CanAuthorWorkflow = User + PermissionCodes.WorkflowsAuthor;

    /// <summary>Reading agents, tools and versions (section 21): <c>agents.view</c>.</summary>
    public const string CanViewAgent = User + PermissionCodes.AgentsView;

    /// <summary>Creating and editing agents (section 21): <c>agents.manage</c>.</summary>
    public const string CanManageAgent = User + PermissionCodes.AgentsManage;

    /// <summary>Publishing an agent version (section 21): <c>agents.publish</c>.</summary>
    public const string CanPublishAgent = User + PermissionCodes.AgentsPublish;

    /// <summary>Creating and editing tools (section 21): <c>tools.manage</c>.</summary>
    public const string CanManageTool = User + PermissionCodes.ToolsManage;

    /// <summary>Publishing a tool version (section 21): <c>tools.publish</c>.</summary>
    public const string CanPublishTool = User + PermissionCodes.ToolsPublish;

    /// <summary>Archiving and unarchiving a tool (section 21, owner decision 2026-11-13): <c>tools.archive</c>.</summary>
    public const string CanArchiveTool = User + PermissionCodes.ToolsArchive;

    /// <summary>Connector definitions and connections: create, edit, import, deprecate, archive, test request (build-connector-framework): <c>connectors.manage</c>.</summary>
    public const string CanManageConnectors = User + PermissionCodes.ConnectorsManage;

    /// <summary>Email intakes: create, edit, delete, start, stop (build-email-intake EI-C39): <c>intake.manage</c>.</summary>
    public const string CanManageIntakes = User + PermissionCodes.IntakeManage;

    /// <summary>Adding, approving and removing the allowed hosts of a credential scope (build-connection-wizard): <c>credentials.hosts.manage</c> (Admin only).</summary>
    public const string CanManageCredentialHosts = User + PermissionCodes.CredentialHostsManage;

    /// <summary>Publishing a connector definition version and activating a connection revision: <c>connectors.publish</c>.</summary>
    public const string CanPublishConnectors = User + PermissionCodes.ConnectorsPublish;

    /// <summary>Downloading the raw content of a result artifact (build-connector-framework, D10): <c>artifacts.download</c>; project access is checked inside the controller.</summary>
    public const string CanDownloadArtifact = User + PermissionCodes.ArtifactsDownload;

    /// <summary>Tenant routing, require-project-keys and provider keys: <c>llm.settings.manage</c>.</summary>
    public const string CanManageLlmSettings = User + PermissionCodes.LlmSettingsManage;

    /// <summary>The LLM usage report: <c>usage.view</c>.</summary>
    public const string CanViewUsage = User + PermissionCodes.UsageView;

    /// <summary>The Admin-only user directory: <c>personas.manage</c>.</summary>
    public const string CanManagePersonas = User + PermissionCodes.PersonasManage;

    /// <summary>Project and member writes: <c>projects.manage</c> (Admin and Project Owner).</summary>
    public const string CanManageProjects = User + PermissionCodes.ProjectsManage;

    /// <summary>Queue and queue-item writes: <c>queues.manage</c> (Admin, Project Owner, Author).</summary>
    public const string CanManageQueues = User + PermissionCodes.QueuesManage;

    /// <summary>Asset writes: <c>assets.manage</c> (Admin, Project Owner, Author).</summary>
    public const string CanManageAssets = User + PermissionCodes.AssetsManage;
}
