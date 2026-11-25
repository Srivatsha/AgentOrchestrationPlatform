// File: SqlProjectStatsReader.cs
// The concrete IProjectStatsReader: ONE parameterized command with three grouped SELECTs (workflows, members, runs), each filtered
// by the explicit tenant, over schemas this component does not own (registry, projects, execution). The same raw-SQL shape and
// reasoning as SqlProjectScopeReader. It groups by project inside the tenant instead of binding a list of project ids, so a
// caller who belongs to thousands of projects cannot hit the SQL parameter limit. No caller text is concatenated into SQL.

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

using Microsoft.Data.SqlClient;

using AgentPlatform.WebApiGateway.Application.Interfaces;

/// <summary>Counts workflows, members and recent runs per project for a tenant.</summary>
public sealed class SqlProjectStatsReader : IProjectStatsReader
{
    private const string Sql = @"
        SELECT ProjectId, COUNT(*) FROM registry.WorkflowDefinitions
        WHERE TenantId = @TenantId AND ProjectId IS NOT NULL AND DeletedAt IS NULL
        GROUP BY ProjectId;

        SELECT ProjectId, COUNT(*) FROM projects.ProjectMembers
        WHERE TenantId = @TenantId
        GROUP BY ProjectId;

        SELECT wd.ProjectId, COUNT(*)
        FROM execution.RunHistory r
        JOIN registry.WorkflowVersions wv ON wv.WorkflowVersionId = r.WorkflowVersionId
        JOIN registry.WorkflowDefinitions wd ON wd.WorkflowId = wv.WorkflowId
        WHERE r.TenantId = @TenantId AND wd.ProjectId IS NOT NULL AND r.StartedAt >= @Since
        GROUP BY wd.ProjectId;";

    private readonly string _connectionString;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    public SqlProjectStatsReader(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Open one connection and bind @TenantId and @Since as parameters.
    /// 2. Read the three result sets in order (workflows, members, runs) into three project-id keyed maps.
    /// 3. Merge the maps; a project missing from a map counts zero for it.
    /// </remarks>
    public async Task<IReadOnlyDictionary<Guid, ProjectStats>> GetForTenantAsync(Guid tenantId, DateTime runsSinceUtc, CancellationToken cancellationToken = default)
    {
        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new SqlCommand(Sql, connection);
        command.Parameters.AddWithValue("@TenantId", tenantId);
        command.Parameters.AddWithValue("@Since", runsSinceUtc);

        var workflows = new Dictionary<Guid, int>();
        var members = new Dictionary<Guid, int>();
        var runs = new Dictionary<Guid, int>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        foreach (var target in new[] { workflows, members, runs })
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                target[reader.GetGuid(0)] = reader.GetInt32(1);
            }

            await reader.NextResultAsync(cancellationToken).ConfigureAwait(false);
        }

        var result = new Dictionary<Guid, ProjectStats>();
        foreach (var id in workflows.Keys.Concat(members.Keys).Concat(runs.Keys).Distinct())
        {
            result[id] = new ProjectStats(
                workflows.GetValueOrDefault(id),
                members.GetValueOrDefault(id),
                runs.GetValueOrDefault(id));
        }

        return result;
    }
}
