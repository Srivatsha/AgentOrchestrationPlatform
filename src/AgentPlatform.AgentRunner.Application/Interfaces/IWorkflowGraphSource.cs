// File: IWorkflowGraphSource.cs
// This component's own DIP seam onto the Workflow Registry, mirroring the same "each side of a
// Tier-2-to-Tier-2(.5) boundary owns its own port, shaped to match" resolution already used
// without escalation by build-agent-harness's ILlmClient/IToolInvoker (see that component's own
// file headers) and recorded in this chunk's own ledger entry. Application depends on this
// abstraction only; the concrete adapter over build-workflow-registry's real
// IWorkflowVersionReader lives in Infrastructure/ExternalServices/RegistryWorkflowGraphSource.cs,
// per the Project structure convention. Per §7 Step 1, fetching the graph is real I/O (an
// out-of-process, eventually a cross-service, lookup) and therefore belongs behind a DTF activity
// (LoadGraphActivity), never called directly from the orchestrator body.

using AgentPlatform.AgentRunner.Application.Models;

namespace AgentPlatform.AgentRunner.Application.Interfaces;

/// <summary>Fetches the exact, already-promoted graph document a run should execute for a given workflow version.</summary>
public interface IWorkflowGraphSource
{
    /// <summary>
    /// Fetches and validates the graph document for the given promoted workflow version, plus the
    /// tenant that owns it.
    /// </summary>
    /// <param name="workflowVersionId">
    /// The promoted version to execute - the Gateway's dispatch contract passes this as part of
    /// the orchestration input specifically so a Runner always fetches a fresh copy here rather
    /// than trusting a stale one carried through the queue (see
    /// <c>AgentPlatform.WebApiGateway.Application.Interfaces.IWorkflowRunDispatcher</c>'s own file header).
    /// </param>
    /// <param name="cancellationToken">Cancellation for the underlying lookup.</param>
    /// <returns>
    /// The validated graph document, mapped into this component's own graph model, and the
    /// TenantId that owns it - resolved here, server-side, rather than trusted from any request
    /// parameter (see <see cref="GraphLookupResult"/>'s own header, OWASP A01).
    /// </returns>
    Task<GraphLookupResult> GetGraphAsync(Guid workflowVersionId, CancellationToken cancellationToken);
}
