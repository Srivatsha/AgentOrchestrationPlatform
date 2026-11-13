// File: SqlUsageQueryService.cs
// The usage report over observability.CostLedger (the denormalized projection that carries ProjectId, UserId
// and ProviderKeyRef since migration 0037). One parameterised GROUP BY query, always filtered by TenantId and
// the date range (served by IX_CostLedger_Tenant_Recorded_Usage). The grouping columns are chosen from a fixed
// allowlist (project, user, provider and model, day); no caller text is ever concatenated into the SQL, and
// the optional project filters are bound as parameters. Project and user names come from LEFT JOINs.

using System.Text;

using AgentPlatform.LlmGateway.Application.Interfaces;
using AgentPlatform.LlmGateway.Application.Models;
using AgentPlatform.LlmGateway.Domain.Enums;

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace AgentPlatform.LlmGateway.Infrastructure.Persistence;

/// <summary>Aggregates the cost ledger into usage rows.</summary>
public sealed class SqlUsageQueryService : IUsageQueryService
{
    private const int MaxAllowedProjects = 1000;

    private readonly CostLedgerDbContext _db;

    /// <summary>Creates the service.</summary>
    /// <param name="db">The cost ledger context.</param>
    public SqlUsageQueryService(CostLedgerDbContext db)
    {
        _db = db;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. An empty allowed-project list (a Project Owner of no projects) returns an empty result without querying.
    /// 2. Build the SELECT and GROUP BY from the allowlisted dimensions the caller asked for.
    /// 3. Bind tenant, the half-open date range (From inclusive, To+1 day exclusive) and the project filters as parameters.
    /// 4. Run the query and sum the totals from the rows.
    /// </remarks>
    public async Task<UsageResult> QueryAsync(UsageQuery query, CancellationToken ct)
    {
        if (query.AllowedProjectIds is { Count: 0 })
        {
            return new UsageResult(Array.Empty<UsageRow>(), 0, 0, 0m, 0);
        }

        if (query.AllowedProjectIds is { Count: > MaxAllowedProjects })
        {
            throw new ArgumentException($"At most {MaxAllowedProjects} projects may be filtered at once.", nameof(query));
        }

        var groupProject = query.GroupBy.HasFlag(UsageGroupBy.Project);
        var groupUser = query.GroupBy.HasFlag(UsageGroupBy.User);
        var groupModel = query.GroupBy.HasFlag(UsageGroupBy.Model);
        var groupDay = query.GroupBy.HasFlag(UsageGroupBy.Day);

        var select = new List<string>
        {
            groupProject ? "c.ProjectId AS ProjectId" : "CAST(NULL AS uniqueidentifier) AS ProjectId",
            groupProject ? "MAX(p.Name) AS ProjectName" : "CAST(NULL AS nvarchar(200)) AS ProjectName",
            groupUser ? "c.UserId AS UserId" : "CAST(NULL AS uniqueidentifier) AS UserId",
            groupUser ? "MAX(u.DisplayName) AS UserDisplayName" : "CAST(NULL AS nvarchar(200)) AS UserDisplayName",
            groupModel ? "c.Provider AS Provider" : "CAST(NULL AS nvarchar(50)) AS Provider",
            groupModel ? "c.Model AS Model" : "CAST(NULL AS nvarchar(100)) AS Model",
            groupDay ? "CAST(c.RecordedAt AS date) AS Day" : "CAST(NULL AS date) AS Day",
            "CAST(SUM(CAST(c.PromptTokens AS bigint)) AS bigint) AS PromptTokens",
            "CAST(SUM(CAST(c.CompletionTokens AS bigint)) AS bigint) AS CompletionTokens",
            "SUM(c.CostUsd) AS CostUsd",
            "COUNT(*) AS CallCount"
        };

        var groupBy = new List<string>();
        if (groupProject) { groupBy.Add("c.ProjectId"); }
        if (groupUser) { groupBy.Add("c.UserId"); }
        if (groupModel) { groupBy.Add("c.Provider"); groupBy.Add("c.Model"); }
        if (groupDay) { groupBy.Add("CAST(c.RecordedAt AS date)"); }

        var parameters = new List<SqlParameter>
        {
            new("@tenant", query.TenantId),
            new("@from", query.FromDate.ToDateTime(TimeOnly.MinValue)),
            new("@toExclusive", query.ToDate.AddDays(1).ToDateTime(TimeOnly.MinValue))
        };

        var sql = new StringBuilder();
        sql.Append("SELECT ").Append(string.Join(", ", select));
        sql.Append(" FROM observability.CostLedger c");
        sql.Append(" LEFT JOIN projects.Projects p ON p.ProjectId = c.ProjectId AND p.TenantId = c.TenantId");
        sql.Append(" LEFT JOIN tenancy.Users u ON u.UserId = c.UserId");
        sql.Append(" WHERE c.TenantId = @tenant AND c.RecordedAt >= @from AND c.RecordedAt < @toExclusive");

        if (query.ProjectId is { } projectId)
        {
            sql.Append(" AND c.ProjectId = @project");
            parameters.Add(new SqlParameter("@project", projectId));
        }

        if (query.AllowedProjectIds is { } allowed)
        {
            var names = new List<string>();
            var index = 0;
            foreach (var id in allowed)
            {
                var name = "@allowed" + index++;
                names.Add(name);
                parameters.Add(new SqlParameter(name, id));
            }

            sql.Append(" AND c.ProjectId IN (").Append(string.Join(", ", names)).Append(')');
        }

        if (groupBy.Count > 0)
        {
            sql.Append(" GROUP BY ").Append(string.Join(", ", groupBy));
            sql.Append(" ORDER BY ").Append(string.Join(", ", groupBy.Select(g => g + (g.StartsWith("CAST", StringComparison.Ordinal) ? " DESC" : string.Empty))));
        }

        var records = await _db.Database
            .SqlQueryRaw<UsageRowRecord>(sql.ToString(), parameters.Cast<object>().ToArray())
            .ToListAsync(ct).ConfigureAwait(false);

        var rows = records.Select(r => new UsageRow(
            r.ProjectId,
            r.ProjectName,
            r.UserId,
            r.UserDisplayName,
            r.Provider,
            r.Model,
            r.Day is { } day ? DateOnly.FromDateTime(day) : null,
            r.PromptTokens,
            r.CompletionTokens,
            r.CostUsd,
            r.CallCount)).ToList();

        return new UsageResult(rows, rows.Sum(r => r.PromptTokens), rows.Sum(r => r.CompletionTokens), rows.Sum(r => r.CostUsd), rows.Sum(r => r.CallCount));
    }

    /// <summary>The raw shape of one aggregated row; column names match the SELECT aliases above.</summary>
    private sealed class UsageRowRecord
    {
        public Guid? ProjectId { get; set; }

        public string? ProjectName { get; set; }

        public Guid? UserId { get; set; }

        public string? UserDisplayName { get; set; }

        public string? Provider { get; set; }

        public string? Model { get; set; }

        public DateTime? Day { get; set; }

        public long PromptTokens { get; set; }

        public long CompletionTokens { get; set; }

        public decimal CostUsd { get; set; }

        public int CallCount { get; set; }
    }
}
