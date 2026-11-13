// File: SqlWorkflowProjectReader.cs
// The concrete IWorkflowProjectReader: one parameterized read of registry.WorkflowDefinitions filtered by the
// explicit tenant id and the live-workflow flag. Raw ADO.NET because the registry schema belongs to the
// Workflow Registry and this is a narrow cross-schema read (same reason as EfTriggerCallerVerifier).

using AgentPlatform.WebApiGateway.Application.Interfaces;

using Microsoft.Data.SqlClient;

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

/// <summary>Reads the project of a tenant's live workflow.</summary>
public sealed class SqlWorkflowProjectReader : IWorkflowProjectReader
{
    private readonly string _connectionString;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    public SqlWorkflowProjectReader(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Select ProjectId of the workflow where TenantId matches and the workflow is not soft-deleted.
    /// 2. No row means the workflow is missing, deleted or another tenant's: all the same, Exists false.
    /// </remarks>
    public async Task<WorkflowProjectLookup> FindAsync(Guid tenantId, Guid workflowId, CancellationToken ct)
    {
        const string sql = "SELECT ProjectId FROM registry.WorkflowDefinitions WHERE WorkflowId = @WorkflowId AND TenantId = @TenantId AND DeletedAt IS NULL;";

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@WorkflowId", workflowId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return new WorkflowProjectLookup(false, null);
        }

        return new WorkflowProjectLookup(true, reader.IsDBNull(0) ? null : reader.GetGuid(0));
    }
}
