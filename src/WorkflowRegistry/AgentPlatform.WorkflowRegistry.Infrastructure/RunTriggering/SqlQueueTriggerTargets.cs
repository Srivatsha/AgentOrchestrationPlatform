// File: SqlQueueTriggerTargets.cs
// The IQueueTriggerTargets implementation: two narrow parameterized reads, one over queues.WorkQueues and one over tenancy.TenantQuotas. Raw ADO.NET because the queues and
// tenancy schemas belong to other components and this is a read of two columns (the same shape as SqlWorkflowTenantLookup beside it). The tenant is ALWAYS a parameter of the
// query: a queue of another tenant is simply not returned, so "missing" and "foreign" are the same answer by construction (threat note QC3).

using Microsoft.Data.SqlClient;

using AgentPlatform.WorkflowRegistry.Application.Interfaces;

namespace AgentPlatform.WorkflowRegistry.Infrastructure.RunTriggering;

/// <summary>ADO.NET-backed <see cref="IQueueTriggerTargets"/>.</summary>
public sealed class SqlQueueTriggerTargets : IQueueTriggerTargets
{
    private readonly string _connectionString;

    /// <summary>Creates the lookup over the platform database connection string.</summary>
    /// <param name="connectionString">The registry database connection string (queues and tenancy live in the same database).</param>
    public SqlQueueTriggerTargets(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Select the queue row WHERE QueueId and TenantId both match the arguments.
    /// 2. No row (missing or foreign) returns null; a row returns its project (which may be null for a tenant-level queue).
    /// </remarks>
    public async Task<QueueTarget?> FindQueueAsync(Guid tenantId, Guid queueId, CancellationToken cancellationToken = default)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT QueueId, ProjectId FROM queues.WorkQueues WHERE QueueId = @QueueId AND TenantId = @TenantId;";
        command.Parameters.AddWithValue("@QueueId", queueId);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        return new QueueTarget(reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetGuid(1));
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Select MaxQueueTriggerConcurrency of the tenant's quota row.
    /// 2. No row, or a value below 1, falls back to the default ceiling (the check constraint already keeps it at 1 or more).
    /// </remarks>
    public async Task<int> GetConcurrencyCeilingAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT MaxQueueTriggerConcurrency FROM tenancy.TenantQuotas WHERE TenantId = @TenantId;";
        command.Parameters.AddWithValue("@TenantId", tenantId);
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is int ceiling && ceiling >= 1 ? ceiling : IQueueTriggerTargets.DefaultConcurrencyCeiling;
    }
}
