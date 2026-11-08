// File: PermissionCodes.cs
// The permission codes the Gateway's policies check. They match the codes seeded in
// tenancy.Permissions (migrations 0015, 0030 and 0031); a typo here fails to compile rather than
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
}
