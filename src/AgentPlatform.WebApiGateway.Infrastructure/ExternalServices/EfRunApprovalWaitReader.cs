// File: EfRunApprovalWaitReader.cs
// Reads the pending hitl.ApprovalTasks row for a run so Studio can say WHO a paused run is waiting
// on and by WHEN. Same cross-schema, read-only, parameterized-ADO shape as EfApprovalTaskListReader,
// and tenant-scoped the same way: through the owning execution.RunHistory row, never by trusting
// the run id alone.

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Models;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

/// <summary>ADO.NET <see cref="IRunApprovalWaitReader"/>.</summary>
public sealed class EfRunApprovalWaitReader : IRunApprovalWaitReader
{
    private readonly string _connectionString;

    /// <summary>Creates the reader over the shared database connection string.</summary>
    public EfRunApprovalWaitReader(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc />
    public async Task<RunApprovalWait?> GetPendingAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default)
    {
        const string sql = @"
            SELECT TOP 1 t.ApprovalTaskId, t.NodeId, t.AssigneeRule, t.CreatedAt, t.SlaDeadline
            FROM hitl.ApprovalTasks t
            JOIN execution.RunHistory r ON r.RunId = t.RunId
            WHERE t.RunId = @RunId AND r.TenantId = @TenantId AND t.Status = 'Pending'
            ORDER BY t.CreatedAt ASC;";

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@RunId", runId.Value);
        command.Parameters.AddWithValue("@TenantId", tenantId.Value);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new RunApprovalWait(
            reader.GetGuid(0).ToString(),
            reader.GetString(1),
            reader.GetString(2),
            DateTime.SpecifyKind(reader.GetDateTime(3), DateTimeKind.Utc),
            DateTime.SpecifyKind(reader.GetDateTime(4), DateTimeKind.Utc));
    }
}
