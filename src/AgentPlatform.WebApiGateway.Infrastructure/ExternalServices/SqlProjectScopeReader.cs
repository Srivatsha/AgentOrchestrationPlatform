// File: SqlProjectScopeReader.cs
// The concrete IProjectScopeReader: three tiny parameterized ADO.NET reads, each filtered by the explicit
// tenant, over schemas this component does not own (queues, hitl, studio). The same raw-SQL shape and
// reasoning as SqlWorkflowProjectReader. No caller text is ever concatenated into a statement.

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

using Microsoft.Data.SqlClient;

using AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Resolves the owning project of queues, approval tasks and Studio comments.</summary>
public sealed class SqlProjectScopeReader : IProjectScopeReader
{
    private readonly string _connectionString;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    public SqlProjectScopeReader(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc/>
    public Task<WorkflowProjectLookup> OfQueueAsync(Guid tenantId, Guid queueId, CancellationToken ct) =>
        QueryAsync(
            "SELECT ProjectId FROM queues.WorkQueues WHERE QueueId = @Id AND TenantId = @TenantId;",
            tenantId, queueId, ct);

    /// <inheritdoc/>
    public Task<WorkflowProjectLookup> OfApprovalTaskAsync(Guid tenantId, Guid taskId, CancellationToken ct) =>
        QueryAsync(
            @"SELECT wd.ProjectId
              FROM hitl.ApprovalTasks t
              JOIN execution.RunHistory r ON r.RunId = t.RunId
              LEFT JOIN registry.WorkflowVersions wv ON wv.WorkflowVersionId = r.WorkflowVersionId
              LEFT JOIN registry.WorkflowDefinitions wd ON wd.WorkflowId = wv.WorkflowId
              WHERE t.ApprovalTaskId = @Id AND r.TenantId = @TenantId;",
            tenantId, taskId, ct);

    /// <inheritdoc/>
    public Task<WorkflowProjectLookup> OfWorkflowCommentAsync(Guid tenantId, Guid commentId, CancellationToken ct) =>
        QueryAsync(
            @"SELECT wd.ProjectId
              FROM studio.WorkflowComments c
              LEFT JOIN registry.WorkflowDefinitions wd ON wd.WorkflowId = c.WorkflowId AND wd.TenantId = c.TenantId
              WHERE c.CommentId = @Id AND c.TenantId = @TenantId;",
            tenantId, commentId, ct);

    /// <summary>Runs one single-row, single-column project lookup.</summary>
    /// <param name="sql">A fixed statement taking @Id and @TenantId and selecting the project id column.</param>
    /// <param name="tenantId">The tenant.</param>
    /// <param name="id">The resource id.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Exists false when no row is returned; otherwise the project id (null when the column is NULL).</returns>
    /// <remarks>
    /// Steps:
    /// 1. Open a connection and bind @Id and @TenantId as parameters.
    /// 2. No row means the resource is missing in this tenant.
    /// 3. A row with a NULL project column means the resource has no project.
    /// </remarks>
    private async Task<WorkflowProjectLookup> QueryAsync(string sql, Guid tenantId, Guid id, CancellationToken ct)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@Id", id);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return new WorkflowProjectLookup(false, null);
        }

        return new WorkflowProjectLookup(true, reader.IsDBNull(0) ? null : reader.GetGuid(0));
    }
}
