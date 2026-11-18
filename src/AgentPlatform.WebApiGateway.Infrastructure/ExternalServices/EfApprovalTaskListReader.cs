// File: EfApprovalTaskListReader.cs
// The concrete IApprovalTaskListReader. Raw parameterized ADO.NET joining hitl.ApprovalTasks to its
// owning execution.RunHistory (the tenant scope - the same through-the-filtered-parent pattern
// build-approvals-hitl's own store uses), the workflow registry (names and version numbers) and
// tenancy.Users (display names). This component has no EF model over those schemas, so a
// hand-written query is the honest shape, mirroring EfPlatformMetricsService.
//
// Section 22: this used to list EVERY pending task of the tenant and echo a caller-supplied
// "assignee" query parameter back as the assignee column (the origin of the "dev-approver"
// placeholder). It now enriches only the ids the Approvals service said the caller may see, and shows
// the real assignee from the task's own rule: the role name, or the user's display name.
//
// Every id is a SQL parameter (p0..pn); nothing caller-supplied is concatenated into the statement.

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

using System.Text.Json;

using Microsoft.Data.SqlClient;

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

/// <summary>Enriches approval task ids with workflow, node and person names.</summary>
public sealed class EfApprovalTaskListReader : IApprovalTaskListReader
{
    private const int MaxIds = 200;

    private readonly string _connectionString;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">The platform database.</param>
    public EfApprovalTaskListReader(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ApprovalTaskView>> GetAsync(TenantId tenantId, IReadOnlyList<Guid> taskIds, CancellationToken cancellationToken = default, IReadOnlyCollection<Guid>? accessibleProjectIds = null)
    {
        if (taskIds.Count == 0)
        {
            return Array.Empty<ApprovalTaskView>();
        }

        var ids = taskIds.Take(MaxIds).ToList();
        var placeholders = string.Join(",", ids.Select((_, i) => "@p" + i));

        // Project membership (build-admin-users): null means unrestricted (tenant Admin); otherwise only tasks of
        // workflows in the caller's projects, or of workflows with no project, are returned.
        var projectFilter = string.Empty;
        if (accessibleProjectIds is not null)
        {
            projectFilter = accessibleProjectIds.Count == 0
                ? " AND wd.ProjectId IS NULL"
                : " AND (wd.ProjectId IS NULL OR wd.ProjectId IN (SELECT CAST([value] AS uniqueidentifier) FROM OPENJSON(@AccJson)))";
        }

        var sql = $@"
            SELECT t.ApprovalTaskId, t.RunId, t.NodeId, t.AssigneeRule, t.Status, t.CreatedAt, t.SlaDeadline,
                   t.ResolvedBy, ru.DisplayName, t.Decision, t.Comment, t.ResolvedAt,
                   wd.WorkflowId, wd.Name, wv.VersionNumber, CAST(wv.GraphDocument AS NVARCHAR(MAX)),
                   au.DisplayName, wd.ProjectId
            FROM hitl.ApprovalTasks t
            JOIN execution.RunHistory r ON r.RunId = t.RunId
            LEFT JOIN registry.WorkflowVersions wv ON wv.WorkflowVersionId = r.WorkflowVersionId
            LEFT JOIN registry.WorkflowDefinitions wd ON wd.WorkflowId = wv.WorkflowId
            LEFT JOIN tenancy.Users ru ON ru.UserId = t.ResolvedBy
            LEFT JOIN tenancy.Users au ON au.UserId = TRY_CAST(CASE WHEN t.AssigneeRule LIKE 'user:%' THEN SUBSTRING(t.AssigneeRule, 6, 64) END AS UNIQUEIDENTIFIER)
            WHERE r.TenantId = @TenantId AND t.ApprovalTaskId IN ({placeholders}){projectFilter};";

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@TenantId", tenantId.Value);
        if (accessibleProjectIds is not null)
        {
            // One JSON array parameter read by OPENJSON: never one parameter per project (2,100-parameter ceiling).
            command.Parameters.Add("@AccJson", System.Data.SqlDbType.NVarChar, -1).Value = System.Text.Json.JsonSerializer.Serialize(accessibleProjectIds);
        }

        for (var i = 0; i < ids.Count; i++)
        {
            command.Parameters.AddWithValue("@p" + i, ids[i]);
        }

        var byId = new Dictionary<Guid, ApprovalTaskView>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var nodeId = reader.GetString(2);
            var rule = reader.GetString(3);
            var (kind, assignee) = DescribeAssignee(rule, reader.IsDBNull(16) ? null : reader.GetString(16));
            var view = new ApprovalTaskView(
                reader.GetGuid(0),
                reader.GetGuid(1),
                nodeId,
                NodeDisplayName(reader.IsDBNull(15) ? null : reader.GetString(15), nodeId),
                kind,
                assignee,
                reader.GetString(4),
                DateTime.SpecifyKind(reader.GetDateTime(5), DateTimeKind.Utc),
                DateTime.SpecifyKind(reader.GetDateTime(6), DateTimeKind.Utc),
                reader.IsDBNull(12) ? null : reader.GetGuid(12),
                reader.IsDBNull(13) ? null : reader.GetString(13),
                reader.IsDBNull(14) ? null : reader.GetInt32(14),
                reader.IsDBNull(7) ? null : reader.GetGuid(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : reader.GetString(9),
                reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.IsDBNull(11) ? null : DateTime.SpecifyKind(reader.GetDateTime(11), DateTimeKind.Utc),
                reader.IsDBNull(17) ? null : reader.GetGuid(17));
            byId[view.TaskId] = view;
        }

        return ids.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
    }

    /// <inheritdoc />
    public async Task<string?> GetRunInputAsync(Guid runId, TenantId tenantId, CancellationToken cancellationToken = default)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(
            "SELECT i.InputPayloadJson FROM execution.RunInputs i JOIN execution.RunHistory r ON r.RunId = i.RunId WHERE i.RunId = @RunId AND r.TenantId = @TenantId;",
            connection);
        command.Parameters.AddWithValue("@RunId", runId);
        command.Parameters.AddWithValue("@TenantId", tenantId.Value);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value as string;
    }

    /// <summary>Turns a stored assignee rule into what a person reads: the role's name, or the user's display name.</summary>
    private static (string Kind, string Assignee) DescribeAssignee(string rule, string? userDisplayName)
    {
        var separator = rule.IndexOf(':');
        var kind = separator > 0 ? rule[..separator].ToLowerInvariant() : "role";
        var identifier = separator > 0 ? rule[(separator + 1)..] : rule;
        return kind == "user" ? ("user", userDisplayName ?? "A removed user") : ("role", identifier);
    }

    /// <summary>Finds a node's display name in the stored graph document; falls back to the node id.</summary>
    private static string NodeDisplayName(string? graphJson, string nodeId)
    {
        if (!string.IsNullOrWhiteSpace(graphJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(graphJson);
                if (TryGet(doc.RootElement, "Nodes", out var nodes) && nodes.ValueKind == JsonValueKind.Array)
                {
                    foreach (var node in nodes.EnumerateArray())
                    {
                        if (TryGet(node, "NodeId", out var id) && id.GetString() == nodeId
                            && TryGet(node, "DisplayName", out var name) && name.ValueKind == JsonValueKind.String
                            && !string.IsNullOrWhiteSpace(name.GetString()))
                        {
                            return name.GetString()!;
                        }
                    }
                }
            }
            catch (JsonException)
            {
            }
        }

        return nodeId;
    }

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
