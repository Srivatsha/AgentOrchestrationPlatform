// File: DurableTaskRunTraceSource.cs
// IRunTraceSource over the Durable Task Framework client. History in DTF is keyed by
// (instance id, execution id) and the Gateway only knows the instance id (the RunId), so the
// latest execution id is read from the instance state first - the same client the dispatcher
// already holds. Both reads are plain SELECTs against the task hub schema, safe to poll.
//
// Sub-workflow children: the engine records a started child in the parent's history with an EMPTY InstanceId
// (verified against DurableTask.SqlServer), so the children are listed from the engine's own parent link,
// <schema>.Instances.ParentInstanceID. The schema name is the Gateway's configured DTF schema; it is validated
// against a strict identifier pattern and bracket-quoted (it cannot be a SQL parameter), and the parent id is
// always a SqlParameter.

using System.Text.RegularExpressions;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using DurableTask.Core;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

/// <summary>Reads a run's Durable Task history and, for a crashed orchestration, its failure text.</summary>
public sealed class DurableTaskRunTraceSource : IRunTraceSource
{
    private static readonly Regex SchemaPattern = new("^[A-Za-z_][A-Za-z0-9_]{0,63}$", RegexOptions.CultureInvariant | RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    private readonly TaskHubClient _taskHubClient;
    private readonly string _connectionString;
    private readonly string _schemaName;

    /// <summary>Creates the source over the Gateway's shared <see cref="TaskHubClient"/> and the database that holds the task hub tables.</summary>
    /// <param name="taskHubClient">The shared DTF client.</param>
    /// <param name="connectionString">The database holding the DTF schema.</param>
    /// <param name="schemaName">The configured DTF schema name (DurableTask:SchemaName).</param>
    public DurableTaskRunTraceSource(TaskHubClient taskHubClient, string connectionString, string schemaName)
    {
        _taskHubClient = taskHubClient;
        _connectionString = connectionString;
        _schemaName = schemaName;
    }

    /// <inheritdoc />
    public Task<RunTrace> GetTraceAsync(RunId runId, CancellationToken cancellationToken = default) =>
        GetInstanceTraceAsync(runId.ToString(), cancellationToken);

    /// <inheritdoc />
    public async Task<RunTrace> GetInstanceTraceAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        var state = await _taskHubClient.GetOrchestrationStateAsync(instanceId).ConfigureAwait(false);
        if (state?.OrchestrationInstance is null)
        {
            // Nothing in the engine yet (just dispatched, or no worker has touched it).
            return new RunTrace(null, null);
        }

        var history = await _taskHubClient.GetOrchestrationHistoryAsync(state.OrchestrationInstance).ConfigureAwait(false);
        var failure = state.OrchestrationStatus == OrchestrationStatus.Failed ? state.Output : null;
        var finished = state.OrchestrationStatus is OrchestrationStatus.Completed or OrchestrationStatus.Failed or OrchestrationStatus.Terminated or OrchestrationStatus.Canceled;
        return new RunTrace(
            history,
            failure,
            DateTime.SpecifyKind(state.CreatedTime, DateTimeKind.Utc),
            finished ? DateTime.SpecifyKind(state.CompletedTime, DateTimeKind.Utc) : null);
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Refuse (throw) an empty parent id or a schema name that is not a plain identifier: the caller fails closed.
    /// 2. Run one parameterized SELECT of InstanceID from the Instances table where ParentInstanceID equals the parent id.
    /// 3. Return the ids in a stable order.
    /// </remarks>
    public async Task<IReadOnlyList<string>> GetChildInstanceIdsAsync(string parentInstanceId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(parentInstanceId) || !SchemaPattern.IsMatch(_schemaName))
        {
            throw new InvalidOperationException("The sub-workflow instances cannot be listed: the parent id or the task hub schema is not valid.");
        }

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT InstanceID FROM [{_schemaName}].Instances WHERE ParentInstanceID = @parent ORDER BY CreatedTime, InstanceID;";
        command.Parameters.AddWithValue("@parent", parentInstanceId);

        var ids = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }
}
