// File: SqlRunStepUsageReader.cs
// Reads the LLM calls one run step made from observability.CostLedger: the rows of this run and
// tenant whose NodeKey is the step's node key and whose RecordedAt falls inside the step visit's
// time window. Read-only, parameterized ADO.NET like the other cross-schema readers in this
// project. The node key is derived with the one shared function (LlmGateway.Domain.NodeKey), the
// same one the Agent Runner used when it sent the call, so the two can never drift.
//
// Tenant scoping: TenantId is part of every predicate, taken from the caller's validated claims, so
// even a guessed run id of another tenant returns nothing. The reader also reports whether the run
// has rows with no node key (written before migration 0035); the service uses that to say "not
// recorded" instead of "no LLM calls".
//
// The listed calls are capped (a for-each could make thousands); the totals are computed over every
// matching row in SQL, so they stay correct when the list is cut.

using System.Data;
using AgentPlatform.LlmGateway.Domain;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Models;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

/// <summary>ADO.NET <see cref="IRunStepUsageReader"/> over <c>observability.CostLedger</c>.</summary>
public sealed class SqlRunStepUsageReader : IRunStepUsageReader
{
    /// <summary>The most calls listed for one step; totals still cover all of them.</summary>
    public const int MaxListedCalls = 100;

    private readonly string _connectionString;

    /// <summary>Creates the reader over the shared database connection string.</summary>
    /// <param name="connectionString">The platform database.</param>
    public SqlRunStepUsageReader(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Derive the node key from the node id with the shared NodeKey function.
    /// 2. In one round trip run three parameterized queries: the first MaxListedCalls matching rows oldest first,
    ///    the count and sums over all matching rows, and whether the run has any row with no node key.
    /// 3. Map the three result sets; times are read back as UTC.
    /// </remarks>
    public async Task<StepUsageLedger> ReadAsync(RunId runId, TenantId tenantId, string nodeId, DateTime from, DateTime? to, CancellationToken cancellationToken = default)
    {
        var nodeKey = NodeKey.FromNodeId(nodeId);
        var sql = $@"
            SELECT TOP ({MaxListedCalls}) Provider, Model, PromptTokens, CompletionTokens, CostUsd, RecordedAt, CacheReadTokens, CacheWriteTokens
            FROM observability.CostLedger
            WHERE RunId = @RunId AND TenantId = @TenantId AND NodeKey = @NodeKey
              AND RecordedAt >= @From AND (@To IS NULL OR RecordedAt <= @To)
            ORDER BY RecordedAt ASC;

            SELECT COUNT(*), ISNULL(SUM(CAST(PromptTokens AS BIGINT)), 0), ISNULL(SUM(CAST(CompletionTokens AS BIGINT)), 0), ISNULL(SUM(CostUsd), 0)
            FROM observability.CostLedger
            WHERE RunId = @RunId AND TenantId = @TenantId AND NodeKey = @NodeKey
              AND RecordedAt >= @From AND (@To IS NULL OR RecordedAt <= @To);

            SELECT CASE WHEN EXISTS (SELECT 1 FROM observability.CostLedger WHERE RunId = @RunId AND TenantId = @TenantId AND NodeKey IS NULL) THEN 1 ELSE 0 END;";

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@RunId", runId.Value);
        command.Parameters.AddWithValue("@TenantId", tenantId.Value);
        command.Parameters.AddWithValue("@NodeKey", nodeKey);
        command.Parameters.Add(new SqlParameter("@From", SqlDbType.DateTime2) { Value = from });
        command.Parameters.Add(new SqlParameter("@To", SqlDbType.DateTime2) { Value = (object?)to ?? DBNull.Value });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        var calls = new List<StepUsageCall>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            calls.Add(new StepUsageCall(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetInt32(3),
                reader.GetDecimal(4),
                DateTime.SpecifyKind(reader.GetDateTime(5), DateTimeKind.Utc),
                reader.GetInt32(6),
                reader.GetInt32(7)));
        }

        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var count = reader.GetInt32(0);
        var promptTokens = reader.GetInt64(1);
        var completionTokens = reader.GetInt64(2);
        var cost = reader.GetDecimal(3);

        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var unattributed = reader.GetInt32(0) == 1;

        return new StepUsageLedger(calls, count, promptTokens, completionTokens, cost, unattributed);
    }
}
