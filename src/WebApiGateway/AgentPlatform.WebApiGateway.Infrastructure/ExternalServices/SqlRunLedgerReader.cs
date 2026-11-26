// File: SqlRunLedgerReader.cs
// Reads a run's whole cost ledger from observability.CostLedger in one round trip, for the Steps tab
// (build-run-readability). The step drawer asks the ledger once per step (SqlRunStepUsageReader); a page of
// steps with header totals would do that dozens of times, so this reader returns the run's rows once and the
// service attributes them to visits by time window. Read-only, parameterized ADO.NET.
//
// Tenant scoping: TenantId is part of every predicate, taken from the caller's validated claims. Node keys
// are mapped back to node ids with the one shared function (LlmGateway.Domain.NodeKey) over the node ids the
// caller names, so a row whose key matches none of them stays unattributed (counted in the totals only).
// The listed rows are capped (a for-each could make thousands); the totals are computed over every row in SQL.

using AgentPlatform.LlmGateway.Domain;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Application.Models;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

/// <summary>ADO.NET <see cref="IRunLedgerReader"/> over <c>observability.CostLedger</c>.</summary>
public sealed class SqlRunLedgerReader : IRunLedgerReader
{
    /// <summary>The most rows returned for one run; totals still cover all of them.</summary>
    public const int MaxRows = 20_000;

    private readonly string _connectionString;

    /// <summary>Creates the reader over the shared database connection string.</summary>
    /// <param name="connectionString">The platform database.</param>
    public SqlRunLedgerReader(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Steps:
    /// 1. Derive each named node id's key with the shared NodeKey function.
    /// 2. In one round trip run three parameterized queries: the first MaxRows rows with a node key, oldest first; the count and cost over every row; and whether any row has no node key.
    /// 3. Map each row's key back to a node id (rows whose key is none of the named nodes are dropped from the list) and read times back as UTC.
    /// </remarks>
    public async Task<RunLedger> ReadRunAsync(RunId runId, TenantId tenantId, IReadOnlyCollection<string> nodeIds, CancellationToken cancellationToken = default)
    {
        var byKey = new Dictionary<Guid, string>();
        foreach (var id in nodeIds)
        {
            byKey[NodeKey.FromNodeId(id)] = id;
        }

        var sql = $@"
            SELECT TOP ({MaxRows}) NodeKey, PromptTokens, CompletionTokens, CostUsd, RecordedAt, CacheReadTokens, CacheWriteTokens
            FROM observability.CostLedger
            WHERE RunId = @RunId AND TenantId = @TenantId AND NodeKey IS NOT NULL
            ORDER BY RecordedAt ASC;

            SELECT COUNT(*), ISNULL(SUM(CostUsd), 0)
            FROM observability.CostLedger
            WHERE RunId = @RunId AND TenantId = @TenantId;

            SELECT CASE WHEN EXISTS (SELECT 1 FROM observability.CostLedger WHERE RunId = @RunId AND TenantId = @TenantId AND NodeKey IS NULL) THEN 1 ELSE 0 END;";

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@RunId", runId.Value);
        command.Parameters.AddWithValue("@TenantId", tenantId.Value);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        var rows = new List<RunLedgerRow>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (byKey.TryGetValue(reader.GetGuid(0), out var nodeId))
            {
                rows.Add(new RunLedgerRow(
                    nodeId,
                    DateTime.SpecifyKind(reader.GetDateTime(4), DateTimeKind.Utc),
                    reader.GetInt32(1),
                    reader.GetInt32(2),
                    reader.GetDecimal(3),
                    reader.GetInt32(5),
                    reader.GetInt32(6)));
            }
        }

        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var count = reader.GetInt32(0);
        var cost = reader.GetDecimal(1);

        await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        var unattributed = reader.GetInt32(0) == 1;

        return new RunLedger(rows, count, cost, unattributed);
    }
}
