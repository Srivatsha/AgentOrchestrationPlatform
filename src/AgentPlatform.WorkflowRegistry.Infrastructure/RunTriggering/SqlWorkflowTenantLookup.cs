// File: SqlWorkflowTenantLookup.cs
// Resolves the tenant that owns a workflow for the background scheduler, which has no ambient
// tenant (so the tenant-filtered WorkflowRegistryDbContext cannot be used - it would throw
// TenantContextNotSetException). One narrow parameterized read of registry.WorkflowDefinitions,
// the same read-only raw-ADO pattern the Gateway uses for its own cross-component lookups.
// This is the only place a trigger's tenant is decided: it is derived from the workflow that owns
// the trigger, never from anything a caller or the trigger row asserts.

using Microsoft.Data.SqlClient;

using AgentPlatform.WorkflowRegistry.Application.Interfaces;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.RunTriggering;

/// <summary>ADO.NET <see cref="IWorkflowTenantLookup"/>.</summary>
public sealed class SqlWorkflowTenantLookup : IWorkflowTenantLookup
{
    private readonly string _connectionString;

    /// <summary>Creates the lookup over the registry database connection string.</summary>
    public SqlWorkflowTenantLookup(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc />
    public async Task<Guid?> GetTenantIdAsync(Guid workflowId, CancellationToken cancellationToken = default)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT TenantId FROM registry.WorkflowDefinitions WHERE WorkflowId = @WorkflowId;";
        command.Parameters.AddWithValue("@WorkflowId", workflowId);
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is Guid tenantId ? tenantId : null;
    }
}
