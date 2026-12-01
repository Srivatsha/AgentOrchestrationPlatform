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
        c.RequestedAt, wd.DeletedAt,
        " + KindSql + @", u.DisplayName, q.Name, ik.Name";

    /// <summary>
    /// The run's origin kind, derived once in SQL so the column and the filter always agree: a trigger decides it (Queue, Cron is Schedule, anything else Webhook);
    /// else an intake message makes it Email; else it is a person (including a re-run).
    /// </summary>
    private const string KindSql = @"CASE
            WHEN r.TriggerId IS NOT NULL THEN CASE t.TriggerType WHEN 'Queue' THEN 'Queue' WHEN 'Cron' THEN 'Schedule' ELSE 'Webhook' END
            WHEN r.IntakeMessageId IS NOT NULL THEN 'Email'
            ELSE 'Person' END";

    private const string FromAndJoins = @"
        FROM execution.RunHistory r
        LEFT JOIN registry.WorkflowVersions wv ON wv.WorkflowVersionId = r.WorkflowVersionId
        LEFT JOIN registry.WorkflowDefinitions wd ON wd.WorkflowId = wv.WorkflowId
        LEFT JOIN projects.Projects p ON p.ProjectId = wd.ProjectId
        LEFT JOIN registry.Triggers t ON t.TriggerId = r.TriggerId
        LEFT JOIN execution.RunCancellationRequests c ON c.RunId = r.RunId
        LEFT JOIN tenancy.Users u ON u.UserId = r.StartedByUserId
        LEFT JOIN queues.WorkQueues q ON q.TenantId = r.TenantId AND t.TriggerType = 'Queue'
            AND q.QueueId = TRY_CAST(JSON_VALUE(t.ConfigJson, '$.queueId') AS uniqueidentifier)
        LEFT JOIN intake.Messages im ON im.MessageId = r.IntakeMessageId AND im.TenantId = r.TenantId
        LEFT JOIN intake.Intakes ik ON ik.IntakeId = im.IntakeId AND ik.TenantId = r.TenantId";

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
        AppendWhere(sql, command, tenantId, filter);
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

        var input = reader.IsDBNull(18) ? null : reader.GetString(18);
        var details = ReadRow(reader, input).Details;
        await reader.CloseAsync().ConfigureAwait(false);

        // The run's host records (one row at start, one per resume): a second query for this one run, never one per list row.
        var (ranOn, resumedOn) = await ReadHostsAsync(connection, runId, tenantId, cancellationToken).ConfigureAwait(false);
        return details with { RanOn = ranOn, ResumedOn = resumedOn };
    }

    /// <summary>Reads a run's host records and derives where it ran and, when different, where it resumed.</summary>
    /// <param name="connection">An open connection.</param>
    /// <param name="runId">The run.</param>
    /// <param name="tenantId">The caller's tenant.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>RanOn (the first record) and ResumedOn (the last record when it is a resume on a different Runner); both null for a run with no records.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Select the run's rows by tenant and run, in sequence order.
    /// 2. RanOn is the first row. ResumedOn is the last row when its Runner ID differs from the first row's, with the kind of wait it followed.
    /// </remarks>
    private static async Task<(RunHost? RanOn, RunResumedHost? ResumedOn)> ReadHostsAsync(SqlConnection connection, RunId runId, TenantId tenantId, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT RunnerId, MachineName, RunAsAccount, WaitKind FROM execution.RunExecutionHosts WHERE RunId = @RunId AND TenantId = @TenantId ORDER BY Sequence;";
        command.Parameters.AddWithValue("@RunId", runId.Value);
        command.Parameters.AddWithValue("@TenantId", tenantId.Value);
        var rows = new List<(string RunnerId, string Machine, string RunAs, string? WaitKind)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.IsDBNull(3) ? null : reader.GetString(3)));
        }

        if (rows.Count == 0)
        {
            return (null, null);
        }

        var first = rows[0];
        var last = rows[^1];
        RunResumedHost? resumed = rows.Count > 1 && !string.Equals(last.RunnerId, first.RunnerId, StringComparison.Ordinal)
            ? new RunResumedHost(last.Machine, last.RunnerId, last.RunAs, (last.WaitKind ?? "approval").ToLowerInvariant())
            : null;
        return (new RunHost(first.Machine, first.RunnerId, first.RunAs), resumed);
    }

    private static void AppendWhere(StringBuilder sql, SqlCommand command, TenantId tenantId, RunListFilter filter)
    {
        sql.Append(" WHERE r.TenantId = @TenantId");
        command.Parameters.AddWithValue("@TenantId", tenantId.Value);

        if (filter.ProjectId is { } projectId)
        {
            sql.Append(" AND wd.ProjectId = @ProjectId");
            command.Parameters.AddWithValue("@ProjectId", projectId);
        }

        if (filter.AccessibleProjectIds is { } accessible)
        {
            // Project membership: the caller sees runs of workflows in their projects, or of workflows with no project.
            if (accessible.Count == 0)
            {
                sql.Append(" AND wd.ProjectId IS NULL");
            }
            else
            {
                // One JSON array parameter read by OPENJSON: never one parameter per project (2,100-parameter ceiling).
                command.Parameters.Add("@AccJson", System.Data.SqlDbType.NVarChar, -1).Value = System.Text.Json.JsonSerializer.Serialize(accessible);
                sql.Append(" AND (wd.ProjectId IS NULL OR wd.ProjectId IN (SELECT CAST([value] AS uniqueidentifier) FROM OPENJSON(@AccJson)))");
            }
        }

        if (filter.StartedByKind is { } startedByKind)
        {
            // The same derived kind the column shows (KindSql), compared as a parameter.
            sql.Append(" AND (" + KindSql + ") = @StartedByKind");
            command.Parameters.AddWithValue("@StartedByKind", startedByKind);
        }

        if (filter.Status is { } status)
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
            WorkflowDeleted: !reader.IsDBNull(13),
            StartedBy: RunOrigin.Build(
                reader.GetString(14),
                reader.IsDBNull(15) ? null : reader.GetString(15),
                reader.IsDBNull(16) ? null : reader.GetString(16),
                reader.IsDBNull(17) ? null : reader.GetString(17),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                !reader.IsDBNull(5)));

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
