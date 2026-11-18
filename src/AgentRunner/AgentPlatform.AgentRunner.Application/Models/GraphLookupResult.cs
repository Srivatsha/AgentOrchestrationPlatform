// File: GraphLookupResult.cs
// The result of IWorkflowGraphSource.GetGraphAsync - added beyond the interface's original,
// graph-only return shape because the Gateway's fixed wire contract (WorkflowRunInput, in
// Infrastructure/Orchestration) carries only WorkflowVersionId, never a TenantId (see that type's
// own file header - it must match AgentPlatform.WebApiGateway.Infrastructure.ExternalServices.
// WorkflowRunOrchestrationInput field-for-field, which itself carries no tenant). Per OWASP A01,
// NodeContext.TenantId must still come from a validated source, never a request parameter - so
// this component resolves it itself, server-side, from the promoted version's own owning
// WorkflowDefinition row at the same moment it fetches the graph (both come from the same
// registry.WorkflowVersions/WorkflowDefinitions read - see
// Infrastructure/ExternalServices/RegistryWorkflowGraphSource.cs), rather than trusting a tenant
// id a caller could otherwise have smuggled through the orchestration input.
namespace AgentPlatform.AgentRunner.Application.Models;

using AgentPlatform.AgentRunner.Domain.Entities;

/// <summary>The graph document for a requested workflow version, plus the tenant that owns it.</summary>
/// <param name="TenantId">
/// The tenant that owns the requested workflow version - resolved server-side from the same
/// registry lookup that fetched the graph, never carried through the orchestration input.
/// </param>
/// <param name="Graph">The validated graph document to execute.</param>
/// <param name="WorkflowId">
/// The owning workflow definition's id. Lets the orchestrator reject a sub-workflow node that
/// targets the very workflow it is running inside (direct recursion) at runtime, backing up Studio's
/// authoring-time check. Optional/last so existing positional constructions keep compiling.
/// </param>
public sealed record GraphLookupResult(Guid TenantId, WorkflowGraphDocument Graph, Guid? WorkflowId = null);
