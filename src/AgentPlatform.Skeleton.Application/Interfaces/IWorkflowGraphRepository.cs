// File: IWorkflowGraphRepository.cs
// The port standing in for the real Workflow Registry (build-workflow-registry is
// a later, separate chunk). This is deliberately the minimal read-only slice the
// walking skeleton needs - "give me the graph document to execute for this
// workflow id" - so Infrastructure's stub implementation can later be swapped for
// a real IWorkflowDefinitionStore-backed one without touching any caller.

using System.Threading;
using System.Threading.Tasks;
using AgentPlatform.Skeleton.Domain.Entities;

namespace AgentPlatform.Skeleton.Application.Interfaces;

/// <summary>Read-only access to the (promoted) workflow graph document a run should execute.</summary>
public interface IWorkflowGraphRepository
{
    /// <summary>Fetches the graph document for the given workflow id.</summary>
    /// <param name="workflowId">The workflow whose graph should be fetched.</param>
    /// <param name="cancellationToken">Signaled if the caller gives up waiting.</param>
    /// <returns>The <see cref="WorkflowGraphDocument"/> to execute.</returns>
    /// <exception cref="Exceptions.WorkflowNotFoundException">Thrown when no graph is registered under <paramref name="workflowId"/>.</exception>
    Task<WorkflowGraphDocument> GetGraphAsync(string workflowId, CancellationToken cancellationToken);
}
