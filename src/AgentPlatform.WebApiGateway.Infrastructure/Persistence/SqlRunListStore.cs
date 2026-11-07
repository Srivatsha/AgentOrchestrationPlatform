// File: SqlRunListStore.cs
// The concrete IRunListStore: hand-written, parameterized ADO.NET joining execution.RunHistory to the
// registry and projects schemas this component does not own (the same shape and reasoning as
// EfApprovalTaskListReader and EfPlatformMetricsService - there is no EF model over those schemas
// here, and one joined SELECT is the honest way to return workflow names and version numbers).
//
// Every query filters on the caller's tenant explicitly, because registry.Triggers and
// projects.Projects are not behind this context's tenant query filter. Every filter value is a SQL
// parameter; no caller-supplied text is ever concatenated into the statement (OWASP A03). The only
// dynamic SQL is the fixed set of WHERE fragments this class itself appends.

namespace AgentPlatform.WebApiGateway.Infrastructure.Persistence;

using System.Text;

using Microsoft.Data.SqlClient;

using AgentPlatform.WebApiGateway.Application.Dtos;
using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.Enums;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

/// <summary>Reads run rows with workflow names, filters and the cancellation-requested fact.</summary>
public sealed class SqlRunListStore : IRunListStore
{
    private const string SelectColumns = @"
        r.RunId, r.Status, r.WorkflowVersionId, r.StartedAt, r.CompletedAt, r.RerunOfRunId,
        wd.WorkflowId, wd.Name, wv.VersionNumber, wd.ProjectId, p.Name,
        CASE WHEN r.TriggerId IS NULL THEN 'Manual' ELSE COALESCE(t.TriggerType, 'Trigger') END,
        c.RequestedAt, wd.DeletedAt";

    private const string FromAndJoins = @"
        FROM execution.RunHistory r
        LEFT JOIN registry.WorkflowVersions wv ON wv.WorkflowVersionId = r.WorkflowVersionId
        LEFT JOIN registry.WorkflowDefinitions wd ON wd.WorkflowId = wv.WorkflowId
        LEFT JOIN projects.Projects p ON p.ProjectId = wd.ProjectId
        LEFT JOIN registry.Triggers t ON t.TriggerId = r.TriggerId
        LEFT JOIN execution.RunCancellationRequests c ON c.RunId = r.RunId";

    private const string NonFinalPredicate = " AND r.Status NOT IN ('Completed','Failed','Cancelled')";

    private readonly string _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The platform database (the Gateway and Registry share it).</param>
    public SqlRunListStore(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RunListRow>> ListAsync(TenantId tenantId, RunListFilter filter, int pageSize, int offset, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();

        var sql = new StringBuilder("SELECT ").Append(SelectColumns).Append(FromAndJoins);
        AppendWhere(sql, command, tenantId, filter, includeStatus: true);
        sql.Append(" ORDER BY COALESCE(r.StartedAt, '9999-12-31') DESC, r.RunId DESC OFFSET @Offset ROWS FETCH NEXT @Take ROWS ONLY;");
        command.CommandText = sql.ToString();
        command.Parameters.AddWithValue("@Offset", Math.Max(0, offset));
        command.Parameters.AddWithValue("@Take", Math.Clamp(pageSize, 1, 200));

        var rows = new List<RunListRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(ReadRow(reader, inputPayloadJson: null));
        }

        return rows;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<RunId>> ListNonTerminalRunIdsAsync(TenantId tenantId, RunListFilter filter, int max, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();

        var sql = new StringBuilder("SELECT TOP (@Max) r.RunId").Append(FromAndJoins);
        AppendWhere(sql, command, tenantId, filter, includeStatus: false);
        sql.Append(NonFinalPredicate).Append(" ORDER BY COALESCE(r.StartedAt, '9999-12-31') DESC, r.RunId DESC;");
        command.CommandText = sql.ToString();
        command.Parameters.AddWithValue("@Max", Math.Clamp(max, 1, 500));

        var ids = new List<RunId>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            ids.Add(new RunId(reader.GetGuid(0)));
        }

        return ids;
    }

    /// <inheritdoc />
    public async Task<RunDetails?> GetDetailsAsync(RunId runId, TenantId tenantId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT " + SelectColumns + ", i.InputPayloadJson" + FromAndJoins
            + " LEFT JOIN execution.RunInputs i ON i.RunId = r.RunId WHERE r.RunId = @RunId AND r.TenantId = @TenantId;";
        command.Parameters.AddWithValue("@RunId", runId.Value);
        command.Parameters.AddWithValue("@TenantId", tenantId.Value);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        var input = reader.IsDBNull(14) ? null : reader.GetString(14);
        return ReadRow(reader, input).Details;
    }

    private static void AppendWhere(StringBuilder sql, SqlCommand command, TenantId tenantId, RunListFilter filter, bool includeStatus)
    {
        sql.Append(" WHERE r.TenantId = @TenantId");
        command.Parameters.AddWithValue("@TenantId", tenantId.Value);

        if (filter.ProjectId is { } projectId)
        {
            sql.Append(" AND wd.ProjectId = @ProjectId");
            command.Parameters.AddWithValue("@ProjectId", projectId);
        }

        if (includeStatus && filter.Status is { } status)
        {
            sql.Append(" AND r.Status = @Status");
            command.Parameters.AddWithValue("@Status", status.ToString());
        }

        if (filter.WorkflowId is { } workflowId)
        {
            sql.Append(" AND wd.WorkflowId = @WorkflowId");
            command.Parameters.AddWithValue("@WorkflowId", workflowId);
        }

        if (filter.FromUtc is { } from)
        {
            sql.Append(" AND COALESCE(r.StartedAt, SYSUTCDATETIME()) >= @From");
            command.Parameters.AddWithValue("@From", from);
        }

        if (filter.ToUtc is { } to)
        {
            sql.Append(" AND COALESCE(r.StartedAt, SYSUTCDATETIME()) < @To");
            command.Parameters.AddWithValue("@To", to);
        }
    }

    private static RunListRow ReadRow(SqlDataReader reader, string? inputPayloadJson)
    {
        var details = new RunDetails(
            WorkflowId: reader.IsDBNull(6) ? null : reader.GetGuid(6),
            WorkflowName: reader.IsDBNull(7) ? null : reader.GetString(7),
            WorkflowVersionNumber: reader.IsDBNull(8) ? null : reader.GetInt32(8),
            ProjectId: reader.IsDBNull(9) ? null : reader.GetGuid(9),
            ProjectName: reader.IsDBNull(10) ? null : reader.GetString(10),
            TriggerType: reader.GetString(11),
            RerunOfRunId: reader.IsDBNull(5) ? null : reader.GetGuid(5),
            CancellationRequested: !reader.IsDBNull(12),
            CancellationRequestedAt: reader.IsDBNull(12) ? null : DateTime.SpecifyKind(reader.GetDateTime(12), DateTimeKind.Utc),
            InputPayloadJson: inputPayloadJson,
            WorkflowDeleted: !reader.IsDBNull(13));

        return new RunListRow(
            new RunId(reader.GetGuid(0)),
            Enum.Parse<RunStatus>(reader.GetString(1)),
            new WorkflowVersionId(reader.GetGuid(2)),
            reader.IsDBNull(3) ? null : DateTime.SpecifyKind(reader.GetDateTime(3), DateTimeKind.Utc),
            reader.IsDBNull(4) ? null : DateTime.SpecifyKind(reader.GetDateTime(4), DateTimeKind.Utc),
            details);
    }

    private async Task<SqlConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }
}
