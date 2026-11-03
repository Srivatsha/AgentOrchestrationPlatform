// File: RegistryWorkflowGraphSource.cs
// The real IWorkflowGraphSource - the ONE class in this component that reads
// registry.WorkflowVersions/registry.WorkflowDefinitions directly, via a narrow, read-only,
// parameterized SQL query rather than the real, already-Approved
// AgentPlatform.WorkflowRegistry.Application.Interfaces.IWorkflowVersionReader.
//
// WHY NOT IWorkflowVersionReader (a genuine, disclosed integration gap found while building this
// chunk, resolved the same documented way build-web-api-gateway's own
// EfPromotedWorkflowVersionResolver.cs already resolved the mirror-image gap): that interface's
// only read method, GetPromotedGraphAsync(WorkflowId, EnvironmentName), returns whatever graph is
// CURRENTLY promoted for an (workflow, environment) pair - it has no way to fetch the graph for a
// SPECIFIC, already-resolved WorkflowVersionId. But that is exactly what this component's own
// IWorkflowGraphSource contract requires (see that interface's own header: "the Gateway's dispatch
// contract passes this specifically so a Runner always fetches a fresh copy... rather than
// trusting a stale one" - fresh copy of THAT version, not whatever is promoted NOW, which could
// have changed by the time this Runner picks the work item up). Since the Registry's own
// Application layer exposes no "get graph by version id" port, this class reads
// registry.WorkflowVersions/WorkflowDefinitions directly - the identical "component may read
// another component's table read-only, but never write to it, when the owning component's own
// port does not expose what is needed" pattern EfPromotedWorkflowVersionResolver.cs's own header
// documents for the mirror-image problem (resolving a version id FROM a promotion, instead of a
// graph FROM a version id). Plain parameterized ADO.NET, not a second EF Core model, for the same
// reason that file gives: one narrow, single-purpose SELECT does not justify a whole second
// DbContext.
//
// The persisted GraphDocument JSON is parsed via the Registry's own real, already-Approved
// AgentPlatform.WorkflowRegistry.Application.Mapping.GraphDocumentJsonMapper.FromJson (a public
// static Application-layer method - referencing it is not the same gap as referencing an internal
// implementation detail), then re-mapped node-for-node into this component's OWN Domain graph
// model (GraphNode/GraphEdge/WorkflowGraphDocument, EdgeConditionType) - Domain takes zero
// ProjectReferences, so the Registry's own Domain types can never cross that boundary directly;
// this is the same translation-at-the-seam pattern GraphDocumentMapper already establishes for the
// DTF-activity boundary.
namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using AgentPlatform.AgentRunner.Application.Interfaces;
using AgentPlatform.AgentRunner.Application.Models;
using AgentPlatform.AgentRunner.Domain.Entities;
using RunnerEdgeConditionType = AgentPlatform.AgentRunner.Domain.Enums.EdgeConditionType;
using RegistryMapping = AgentPlatform.WorkflowRegistry.Application.Mapping.GraphDocumentJsonMapper;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

/// <summary>The real <see cref="IWorkflowGraphSource"/> - reads a specific promoted version's graph document directly from <c>registry.WorkflowVersions</c>.</summary>
public sealed class RegistryWorkflowGraphSource : IWorkflowGraphSource
{
    private readonly string _registryConnectionString;
    private readonly ILogger<RegistryWorkflowGraphSource> _logger;

    /// <summary>Creates the source over the connection string to the same physical database the Workflow Registry's own DbContext uses.</summary>
    /// <param name="registryConnectionString">Connection string to the shared <c>.\SRI\AgentPlatformDev</c> database - see this file's own header for why a narrow ADO.NET read, not the Registry's own DbContext, is used here.</param>
    /// <param name="logger">Structured logger for lookup outcomes.</param>
    public RegistryWorkflowGraphSource(string registryConnectionString, ILogger<RegistryWorkflowGraphSource> logger)
    {
        _registryConnectionString = registryConnectionString;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">Thrown when <paramref name="workflowVersionId"/> does not resolve to any row - a Gateway-dispatched run naming a version that no longer exists is a hard failure, never silently skipped.</exception>
    /// <remarks>
    /// Steps:
    /// 1. SELECT the version's GraphDocument JSON and its owning WorkflowDefinition's TenantId in
    ///    one parameterized query, joining on WorkflowId - both come from the same read so they
    ///    are guaranteed consistent with each other.
    /// 2. Parse the JSON via the Registry's own real GraphDocumentJsonMapper.FromJson, which
    ///    itself re-validates structure through the Registry's own WorkflowGraphDocument
    ///    constructor - a row that somehow persisted invalid JSON is caught here, not silently
    ///    trusted.
    /// 3. Re-map every node/edge into this component's own Domain graph model, which re-validates
    ///    structure a second time through ITS OWN WorkflowGraphDocument constructor - this
    ///    component never trusts an upstream invariant it cannot itself verify (the same
    ///    reasoning WorkflowGraphDocument.cs's own header documents).
    /// </remarks>
    public async Task<GraphLookupResult> GetGraphAsync(Guid workflowVersionId, CancellationToken cancellationToken)
    {
        await using var connection = new SqlConnection(_registryConnectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT wv.GraphDocument, wd.TenantId, wd.WorkflowId " +
            "FROM registry.WorkflowVersions wv " +
            "JOIN registry.WorkflowDefinitions wd ON wv.WorkflowId = wd.WorkflowId " +
            "WHERE wv.WorkflowVersionId = @WorkflowVersionId;";
        command.Parameters.AddWithValue("@WorkflowVersionId", workflowVersionId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException($"No registry.WorkflowVersions row exists for WorkflowVersionId '{workflowVersionId}'.");
        }

        var graphDocumentJson = reader.GetString(0);
        var tenantId = reader.GetGuid(1);
        var workflowId = reader.GetGuid(2);

        _logger.LogInformation("Loaded graph document for workflow version {WorkflowVersionId} (tenant {TenantId}).", workflowVersionId, tenantId);

        var registryGraph = RegistryMapping.FromJson(graphDocumentJson);

        var nodes = registryGraph.Nodes
            .Select(n => new GraphNode(n.NodeId, n.NodeType, n.DisplayName, n.Properties))
            .ToList();
        var edges = registryGraph.Edges
            .Select(e => new GraphEdge(e.EdgeId, e.FromNodeId, e.ToNodeId, MapConditionType(e.ConditionType)))
            .ToList();

        var graph = new WorkflowGraphDocument(registryGraph.StartNodeId, nodes, edges);
        return new GraphLookupResult(tenantId, graph, workflowId);
    }

    /// <summary>Translates the Registry's own <c>EdgeConditionType</c> enum value into this component's identically-shaped, independently-owned one.</summary>
    /// <param name="registryValue">The Registry-side enum value, read off a parsed <c>GraphEdge</c>.</param>
    /// <returns>The equivalent value in this component's own <see cref="RunnerEdgeConditionType"/>.</returns>
    private static RunnerEdgeConditionType MapConditionType(AgentPlatform.WorkflowRegistry.Domain.Enums.EdgeConditionType registryValue) => registryValue switch
    {
        AgentPlatform.WorkflowRegistry.Domain.Enums.EdgeConditionType.Always => RunnerEdgeConditionType.Always,
        AgentPlatform.WorkflowRegistry.Domain.Enums.EdgeConditionType.OnSuccess => RunnerEdgeConditionType.OnSuccess,
        AgentPlatform.WorkflowRegistry.Domain.Enums.EdgeConditionType.OnFailure => RunnerEdgeConditionType.OnFailure,
        _ => throw new ArgumentOutOfRangeException(nameof(registryValue), registryValue, "Unhandled Registry EdgeConditionType value.")
    };
}
