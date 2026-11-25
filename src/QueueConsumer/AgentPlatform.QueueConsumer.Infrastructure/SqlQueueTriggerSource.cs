// File: SqlQueueTriggerSource.cs
// The IQueueTriggerSource implementation: ONE parameterless read over registry.Triggers joined to registry.WorkflowDefinitions. It is a system-level, cross-tenant read on purpose
// (the worker serves every tenant's Queue triggers, exactly as the trigger scheduler reads every tenant's cron triggers); the tenant and project of each trigger come from the
// WORKFLOW row that owns it, never from the trigger's own configuration. Disabled triggers, soft-deleted triggers and triggers of soft-deleted workflows are not returned.

using Microsoft.Data.SqlClient;

using AgentPlatform.QueueConsumer.Application;

namespace AgentPlatform.QueueConsumer.Infrastructure;

/// <summary>SQL-backed <see cref="IQueueTriggerSource"/>.</summary>
public sealed class SqlQueueTriggerSource : IQueueTriggerSource
{
    private readonly string _connectionString;

    /// <summary>Creates the source over the platform database connection string.</summary>
    /// <param name="connectionString">The connection string (registry lives in the platform database).</param>
    public SqlQueueTriggerSource(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Select enabled Queue triggers that are not deleted, joined to their live workflow, for its tenant and project.
    /// 2. Return them in a stable order.
    /// </remarks>
    public async Task<IReadOnlyList<QueueTriggerInfo>> ListEnabledAsync(CancellationToken cancellationToken)
    {
        const string sql = @"
SELECT t.TriggerId, t.WorkflowId, w.TenantId, w.ProjectId, t.ConfigJson
FROM registry.Triggers t
JOIN registry.WorkflowDefinitions w ON w.WorkflowId = t.WorkflowId
WHERE t.TriggerType = 'Queue' AND t.IsEnabled = 1 AND t.DeletedAt IS NULL AND w.DeletedAt IS NULL
ORDER BY t.TriggerId;";

        var rows = new List<QueueTriggerInfo>();
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new QueueTriggerInfo(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2), reader.IsDBNull(3) ? null : reader.GetGuid(3), reader.GetString(4)));
        }

        return rows;
    }
}
