// File: INodeExecutor.cs
// The port one node-type-specific executor implements. Its shape mirrors
// component-technical-specification.md §7's INodeExecutor exactly (CanHandle +
// ExecuteAsync only, per ISP - no node-type-specific members bloating this shared
// interface) so this chunk's implementations slot into the full Agent
// Runner/Executor build later without a signature change.

using System.Threading;
using System.Threading.Tasks;
using AgentPlatform.Skeleton.Application.Dtos;

namespace AgentPlatform.Skeleton.Application.Interfaces;

/// <summary>
/// Executes exactly one node type. In this skeleton, the concrete implementations
/// live in Infrastructure and are invoked from inside a Durable Task Framework
/// activity - this is the side-effecting boundary the orchestrator itself must
/// never cross directly.
/// </summary>
public interface INodeExecutor
{
    /// <summary>Reports whether this executor knows how to run nodes of the given type.</summary>
    /// <param name="nodeType">The node-type discriminator from the graph document.</param>
    /// <returns><c>true</c> if this executor should be used for <paramref name="nodeType"/>; otherwise <c>false</c>.</returns>
    bool CanHandle(string nodeType);

    /// <summary>Executes one node's real work.</summary>
    /// <param name="request">The node to execute and its configuration.</param>
    /// <param name="cancellationToken">Signaled if the host is shutting down mid-execution.</param>
    /// <returns>A <see cref="NodeExecutionResult"/> describing what happened - never lets an exception escape uncategorized.</returns>
    Task<NodeExecutionResult> ExecuteAsync(NodeExecutionRequest request, CancellationToken cancellationToken);
}
