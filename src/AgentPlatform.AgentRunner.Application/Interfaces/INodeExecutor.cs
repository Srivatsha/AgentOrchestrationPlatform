// File: INodeExecutor.cs
// Exact contract from component-technical-specification.md §7's Core contracts block: "Executes
// exactly one node type. Invoked as a DTF activity - side effects are safe to perform here." ISP:
// exactly CanHandle + ExecuteAsync, per §7's own ISP bullet - node-type-specific configuration
// lives in each node's own Properties bag (read by the executor itself), never bloating this
// shared interface.

using AgentPlatform.AgentRunner.Application.Models;

namespace AgentPlatform.AgentRunner.Application.Interfaces;

/// <summary>Executes exactly one node type. Invoked as a DTF activity - side effects are safe to perform here.</summary>
public interface INodeExecutor
{
    /// <summary>Reports whether this executor knows how to run nodes of the given type.</summary>
    /// <param name="nodeType">The node-type discriminator from the graph document.</param>
    /// <returns><c>true</c> if this executor should be used for <paramref name="nodeType"/>; otherwise <c>false</c>.</returns>
    bool CanHandle(string nodeType);

    /// <summary>
    /// Executes one node's real work.
    /// </summary>
    /// <param name="context">The node to execute, its configuration, and this run's execution-so-far state.</param>
    /// <param name="cancellationToken">Signaled if the host is shutting down mid-execution.</param>
    /// <returns>A <see cref="NodeResult"/> describing what happened - never lets an exception escape uncategorized.</returns>
    /// <remarks>
    /// Steps every real implementation follows:
    /// 1. Deserialize the node's typed options from <see cref="NodeContext.Properties"/>.
    /// 2. Perform the node's real work (call the Harness, call a Toolkit connector, etc.) - this
    ///    method IS the side-effecting boundary the orchestrator itself must never cross directly.
    /// 3. Wrap failures into a typed <see cref="NodeResult.Failed"/> with an error category
    ///    (Transient / ToolFailure / CredentialFailure / Validation / Unknown) so a future retry
    ///    policy can react appropriately - never let an exception escape uncategorized.
    /// </remarks>
    Task<NodeResult> ExecuteAsync(NodeContext context, CancellationToken cancellationToken);
}
