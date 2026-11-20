// File: PermissionCodes.cs
// The permission codes the Gateway's policies check. They match the codes seeded in
// tenancy.Permissions (migrations 0015, 0030, 0031, 0033 and 0037); a typo here fails to compile rather than
// creating a policy nobody can satisfy.

namespace AgentPlatform.WebApiGateway.Api.Auth;

/// <summary>Permission code constants used by the Gateway's named policies.</summary>
public static class PermissionCodes
{
    /// <summary>Start (and re-run) a workflow run.</summary>
    public const string RunsStart = "runs.start";

    /// <summary>Read runs, run timelines, the dashboard and project metrics.</summary>
    public const string RunsView = "runs.view";

    /// <summary>Cancel a run.</summary>
    public const string RunsCancel = "runs.cancel";

    /// <summary>Resolve (and read the inbox of) approval tasks.</summary>
    public const string ApprovalsResolve = "approvals.resolve";

    /// <summary>Read workflows, including the connector catalog that feeds Studio's palette.</summary>
    public const string WorkflowsView = "workflows.view";
    /// <summary>Author workflows in Studio (edit, layouts, chat).</summary>
    public const string WorkflowsAuthor = "workflows.author";

    /// <summary>Read agents, tools and their versions (every persona).</summary>
    public const string AgentsView = "agents.view";
    /// <summary>Create and edit agents, save drafts, archive.</summary>
    public const string AgentsManage = "agents.manage";
    /// <summary>Publish an agent version.</summary>
    public const string AgentsPublish = "agents.publish";
    /// <summary>Create and edit tools and save their drafts (not publish).</summary>
    public const string ToolsManage = "tools.manage";
    /// <summary>Publish a tool version (Admin, Project Owner, Approver).</summary>
    public const string ToolsPublish = "tools.publish";
    /// <summary>Archive and unarchive a tool (migration 0042; Admin only).</summary>
    public const string ToolsArchive = "tools.archive";
    /// <summary>Create, edit, import, deprecate and archive connector definitions and connections; request a connection test (migration 0045; Admin).</summary>
    public const string ConnectorsManage = "connectors.manage";
    /// <summary>Publish a connector definition version and activate a connection revision (migration 0045; Admin; never the author).</summary>
    public const string ConnectorsPublish = "connectors.publish";
    /// <summary>Add, approve and remove the allowed hosts of a credential scope (migration 0053; Admin only; build-connection-wizard).</summary>
    public const string CredentialHostsManage = "credentials.hosts.manage";
    /// <summary>Create, edit, delete, start and stop email intakes (migration 0056; Admin only, threat model email-intake.md Q3).</summary>
    public const string IntakeManage = "intake.manage";
    /// <summary>Download the raw content of a result artifact (migration 0045; Admin, Project Owner, Author).</summary>
    public const string ArtifactsDownload = "artifacts.download";

    /// <summary>Manage the LLM routing table, the require-project-keys setting and provider keys (migration 0037; Admin and Project Owner, the latter only for their own projects).</summary>
    public const string LlmSettingsManage = "llm.settings.manage";
    /// <summary>View LLM usage (migration 0037; Admin tenant-wide, Project Owner for their own projects).</summary>
    public const string UsageView = "usage.view";

    /// <summary>Tenant administration of personas and users (held only by the Admin persona).</summary>
    public const string PersonasManage = "personas.manage";

    /// <summary>Creating, editing, archiving and restoring projects and managing their members (the same code ProjectService checks inside).</summary>
    public const string ProjectsManage = "projects.manage";

    /// <summary>Creating queues, adding items and re-queueing (the same code the Queues service checks inside).</summary>
    public const string QueuesManage = "queues.manage";

    /// <summary>Creating, replacing and deleting assets (the same code AssetWriterService checks inside).</summary>
    public const string AssetsManage = "assets.manage";
}
