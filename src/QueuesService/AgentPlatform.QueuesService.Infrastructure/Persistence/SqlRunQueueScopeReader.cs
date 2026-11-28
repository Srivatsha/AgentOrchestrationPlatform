// File: SqlRunQueueScopeReader.cs
// The concrete IRunQueueScopeReader (build-queue-dispatch, threat note QD-C03 and QD-A08): raw parameterised SQL, one read for the run and one for the queue, each filtered by the
// token's TENANT in every join (execution.RunHistory.TenantId, registry.WorkflowDefinitions.TenantId, queues.WorkQueues.TenantId), so another tenant's run or queue is
// indistinguishable from a missing one. The run's status is read FRESH on every call, never from a cache (the Runner's 10-minute attribution cache is not a model for the server
// side). The run's pinned workflow VERSION (immutable once promoted) supplies the graph; only the nodes of the two queue step types are returned, with their pinned QueueId text.
// The reader never returns the graph's other properties, and nothing here logs a value.

using System.Text.Json;

using Microsoft.Data.SqlClient;

using AgentPlatform.QueuesService.Application.Dispatch;
using AgentPlatform.QueuesService.Application.Interfaces;

namespace AgentPlatform.QueuesService.Infrastructure.Persistence;

/// <summary>SQL-backed <see cref="IRunQueueScopeReader"/>.</summary>
public sealed class SqlRunQueueScopeReader : IRunQueueScopeReader
{
    private readonly string _connectionString;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">The platform database connection string (execution, registry and queues live in one database).</param>
    public SqlRunQueueScopeReader(string connectionString) => _connectionString = connectionString;

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Read the run with its status finality, its workflow's project and its pinned version's graph, all joins carrying the tenant; no row means the run is missing or foreign.
    /// 2. Read the queue's project by id and tenant; no row means the queue is missing or foreign.
    /// 3. Parse the graph and keep only the queue steps (node id, type, pinned QueueId text).
    /// </remarks>
    public async Task<RunQueueScope?> LoadAsync(Guid tenantId, Guid runId, Guid queueId, CancellationToken cancellationToken)
    {
        const string runSql = @"
SELECT r.Status, s.IsTerminal, d.ProjectId, d.WorkflowId, v.GraphDocument, r.WorkflowVersionId
FROM execution.RunHistory r
JOIN ref.RunStatusCodes s ON s.StatusCode = r.Status
JOIN registry.WorkflowVersions v ON v.WorkflowVersionId = r.WorkflowVersionId
JOIN registry.WorkflowDefinitions d ON d.WorkflowId = v.WorkflowId AND d.TenantId = r.TenantId
WHERE r.RunId = @RunId AND r.TenantId = @TenantId;";
        const string queueSql = "SELECT ProjectId FROM queues.WorkQueues WHERE QueueId = @QueueId AND TenantId = @TenantId;";

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        string status;
        bool terminal;
        Guid? projectId;
        Guid workflowId;
        string graph;
        Guid versionId;
        await using (var command = new SqlCommand(runSql, connection))
        {
            command.Parameters.AddWithValue("@RunId", runId);
            command.Parameters.AddWithValue("@TenantId", tenantId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            status = reader.GetString(0);
            terminal = reader.GetBoolean(1);
            projectId = reader.IsDBNull(2) ? null : reader.GetGuid(2);
            workflowId = reader.GetGuid(3);
            graph = reader.GetString(4);
            versionId = reader.GetGuid(5);
        }

        var queueExists = false;
        Guid? queueProject = null;
        await using (var command = new SqlCommand(queueSql, connection))
        {
            command.Parameters.AddWithValue("@QueueId", queueId);
            command.Parameters.AddWithValue("@TenantId", tenantId);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                queueExists = true;
                queueProject = reader.IsDBNull(0) ? null : reader.GetGuid(0);
            }
        }

        return new RunQueueScope(status, !terminal, projectId, workflowId, queueExists, queueProject, ParseQueueNodes(graph), versionId);
    }

    /// <summary>Keeps the queue steps of a graph document: node id, node type and the pinned QueueId text.</summary>
    /// <param name="graphJson">The persisted graph document.</param>
    /// <returns>The queue steps; empty when the document is unreadable.</returns>
    internal static IReadOnlyList<GraphQueueNode> ParseQueueNodes(string graphJson)
    {
        var nodes = new List<GraphQueueNode>();
        try
        {
            using var document = JsonDocument.Parse(graphJson);
            if (!TryGet(document.RootElement, "nodes", out var list) || list.ValueKind != JsonValueKind.Array)
            {
                return nodes;
            }

            foreach (var node in list.EnumerateArray())
            {
                if (!TryGet(node, "nodeType", out var type) || type.ValueKind != JsonValueKind.String
                    || type.GetString() is not { } nodeType
                    || (nodeType != RunQueueDispatchService.AddNodeType && nodeType != RunQueueDispatchService.ReadNodeType)
                    || !TryGet(node, "nodeId", out var id) || id.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                string? queueIdText = null;
                if (TryGet(node, "properties", out var properties) && properties.ValueKind == JsonValueKind.Object && TryGet(properties, "QueueId", out var queue) && queue.ValueKind == JsonValueKind.String)
                {
                    queueIdText = queue.GetString();
                }

                nodes.Add(new GraphQueueNode(id.GetString()!, nodeType, queueIdText));
            }
        }
        catch (JsonException)
        {
            return new List<GraphQueueNode>();
        }

        return nodes;
    }

    /// <summary>Case-insensitive property lookup on a JSON object.</summary>
    private static bool TryGet(JsonElement element, string name, out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }
}
