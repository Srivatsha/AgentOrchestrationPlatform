// File: EfTriggerCallerVerifier.cs
// The concrete ITriggerCallerVerifier: one parameterized read over registry.Triggers joined to
// registry.WorkflowDefinitions, filtered by the explicit tenant id, the live-workflow flag and (when asked) the workflow id (never an ambient or client one).
// Raw ADO.NET for the same reason EfSessionProfileReader is: the registry schema is owned by the
// Workflow Registry, and this is a narrow cross-schema read.

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

using Microsoft.Data.SqlClient;

using AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>ADO.NET-backed <see cref="ITriggerCallerVerifier"/>.</summary>
public sealed class EfTriggerCallerVerifier : ITriggerCallerVerifier
{
    private readonly string _connectionString;

    /// <summary>Creates the verifier.</summary>
    /// <param name="connectionString">The Gateway's connection string; registry.* lives in the same database.</param>
    public EfTriggerCallerVerifier(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Look for a registry.Triggers row with this id that is enabled.
    /// 2. Join to its workflow and require the workflow's TenantId to equal the caller's tenant and
    ///    the workflow to be live (DeletedAt is null).
    /// 3. When a workflow id is given, also require the trigger's WorkflowId to equal it.
    /// 4. When allowed trigger types are given, require the trigger's type to be one of them (parameterized, never concatenated); an empty list matches nothing.
    /// 5. Return whether a row exists; anything else is false (fail closed).
    /// </remarks>
    public async Task<bool> IsEnabledTriggerAsync(Guid tenantId, Guid subjectId, Guid? workflowId, CancellationToken ct, IReadOnlyCollection<string>? allowedTriggerTypes = null)
    {
        var typeNames = allowedTriggerTypes?.ToArray();
        var typeFilter = typeNames is null ? string.Empty : typeNames.Length == 0 ? " AND 1 = 0" : $" AND t.TriggerType IN ({string.Join(", ", typeNames.Select((_, i) => "@Type" + i))})";
        var sql = @"
            SELECT CASE WHEN EXISTS (
                SELECT 1
                FROM registry.Triggers t
                JOIN registry.WorkflowDefinitions w ON w.WorkflowId = t.WorkflowId
                WHERE t.TriggerId = @SubjectId AND t.IsEnabled = 1 AND t.DeletedAt IS NULL AND w.TenantId = @TenantId AND w.DeletedAt IS NULL
                  AND (@WorkflowId IS NULL OR t.WorkflowId = @WorkflowId)" + typeFilter + @") THEN 1 ELSE 0 END;";

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        for (var i = 0; typeNames is not null && i < typeNames.Length; i++)
        {
            command.Parameters.AddWithValue("@Type" + i, typeNames[i]);
        }

        command.Parameters.AddWithValue("@SubjectId", subjectId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.Add("@WorkflowId", System.Data.SqlDbType.UniqueIdentifier).Value = workflowId.HasValue ? workflowId.Value : DBNull.Value;
        var result = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is int flag && flag == 1;
    }
}
