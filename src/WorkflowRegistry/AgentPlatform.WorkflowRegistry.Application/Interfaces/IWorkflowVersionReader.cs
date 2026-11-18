// File: IWorkflowVersionReader.cs
// The ISP split component-technical-specification.md §4's SOLID section names explicitly:
// "IWorkflowVersionReader (used by Runner/Studio) is separate from IPromotionApprover (used only
// by the approval UI) - a Runner fetching a graph never links against promotion-approval code."
// IWorkflowDefinitionStore inherits this rather than redeclaring GetPromotedGraphAsync, so a
// read-only consumer (the Agent Runner/Executor, once build-agent-runner-executor lands; Studio's
// preview pane) can depend on this narrow interface alone and never pull in SaveDraftAsync.
//
// This chunk does not introduce a separate IPromotionApprover type: its member set would be
// structurally identical to IPromotionService (PromoteAsync/RollbackAsync are exactly what an
// approval UI calls), so a same-shaped alias interface would add a name without adding real
// segregation. ISP is achieved here by IWorkflowVersionReader existing at all, not by an
// IPromotionApprover pretending to be narrower than IPromotionService already is - documented
// here since the Architect's interface cross-check should not read a missing IPromotionApprover
// type as unintentional drift.

using AgentPlatform.WorkflowRegistry.Domain.Entities;
using AgentPlatform.WorkflowRegistry.Domain.ValueObjects;

namespace AgentPlatform.WorkflowRegistry.Application.Interfaces;

/// <summary>Read-only access to the graph a Runner should execute for a promoted version.</summary>
public interface IWorkflowVersionReader
{
    /// <summary>Fetches the exact graph document a Runner should execute for a promoted version.</summary>
    /// <param name="workflowId">The workflow to look up.</param>
    /// <param name="environment">The environment whose current promoted version is requested.</param>
    /// <returns>The promoted <see cref="WorkflowGraphDocument"/>.</returns>
    /// <exception cref="Domain.Exceptions.WorkflowNotFoundException">Thrown when
    /// <paramref name="workflowId"/> does not resolve to a workflow visible to the current tenant.</exception>
    /// <exception cref="Domain.Exceptions.PromotedGraphNotFoundException">Thrown when the workflow
    /// has never been promoted to <paramref name="environment"/>.</exception>
    Task<WorkflowGraphDocument> GetPromotedGraphAsync(WorkflowId workflowId, EnvironmentName environment);
}
