// File: WorkflowSummary.cs
// Added 2026-10-30 (flat project scoping): the read-model row IWorkflowDefinitionStore.ListAsync
// returns - just enough to render a Workflows tab (name, which project, when created) without
// handing back the full WorkflowDefinition aggregate or a graph document a list view has no use for.

namespace AgentPlatform.WorkflowRegistry.Application.Models;

/// <summary>One row in a workflow-definition listing.</summary>
/// <param name="WorkflowId">The workflow's identity.</param>
/// <param name="Name">Display name.</param>
/// <param name="Description">Optional description.</param>
/// <param name="ProjectId">The owning project, or null if ungrouped.</param>
/// <param name="CreatedAtUtc">Creation timestamp, in UTC.</param>
public sealed record WorkflowSummary(Guid WorkflowId, string Name, string? Description, Guid? ProjectId, DateTime CreatedAtUtc);
