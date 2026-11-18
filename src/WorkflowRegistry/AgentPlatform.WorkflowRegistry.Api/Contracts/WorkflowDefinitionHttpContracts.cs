// File: WorkflowDefinitionHttpContracts.cs
// Added 2026-10-30 (flat project scoping). Wire-level request/response DTOs for
// POST /api/v1/workflows and GET /api/v1/workflows - mapped to/from Application types at the Api
// boundary, same rule SaveDraftHttpRequest.cs's own header states.

namespace AgentPlatform.WorkflowRegistry.Api.Contracts;

/// <summary>Request body for <c>POST /api/v1/workflows</c>.</summary>
public sealed class CreateWorkflowHttpRequest
{
    /// <summary>Display name, unique within its project (or among workflows with no project).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Optional description.</summary>
    public string? Description { get; set; }

    /// <summary>The owning project, or null to leave this workflow ungrouped.</summary>
    public Guid? ProjectId { get; set; }

    /// <summary>The creating user.</summary>
    public Guid CreatedBy { get; set; }
}

/// <summary>Response body for <c>POST /api/v1/workflows</c>.</summary>
/// <param name="WorkflowId">The newly created workflow's identity.</param>
public sealed record CreateWorkflowHttpResponse(Guid WorkflowId);

/// <summary>Added 2026-11-01 (Edit Workflow UX gap). Request body for
/// <c>PUT /api/v1/workflows/{workflowId}</c>.</summary>
public sealed class UpdateWorkflowHttpRequest
{
    /// <summary>The workflow's new display name, unique within its project (or among workflows with no project).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The workflow's new optional description.</summary>
    public string? Description { get; set; }
}

/// <summary>One row in the <c>GET /api/v1/workflows</c> response.</summary>
/// <param name="WorkflowId">The workflow's identity.</param>
/// <param name="Name">Display name.</param>
/// <param name="Description">Optional description.</param>
/// <param name="ProjectId">The owning project, or null if ungrouped.</param>
/// <param name="CreatedAtUtc">Creation timestamp, in UTC.</param>
/// <param name="ProjectName">Added by build-workflow-names-per-project: the owning project's name, so a list that spans projects can show it next to a workflow name (names are unique per project, not per tenant). Null when the workflow has no project or the caller cannot reach it.</param>
public sealed record WorkflowSummaryHttpDto(Guid WorkflowId, string Name, string? Description, Guid? ProjectId, DateTime CreatedAtUtc, string? ProjectName = null);
