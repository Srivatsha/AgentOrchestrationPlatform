// File: EfApprovalTaskListReader.cs
// The concrete IApprovalTaskListReader. Raw parameterized ADO.NET against hitl.ApprovalTasks,
// joined through its real owning parent execution.RunHistory for tenant scope (the same
// through-the-filtered-parent pattern build-approvals-hitl's own EfApprovalTaskStore proved) -
// this component has no EF model over the hitl schema (it is not this component's own schema,
// per the Project structure convention's "one owning service per table" rule), so a hand-written
// query is the honest shape here, mirroring EfPlatformMetricsService.cs's identical reasoning for
// its own cross-schema reads.

namespace AgentPlatform.WebApiGateway.Infrastructure.ExternalServices;

using Microsoft.Data.SqlClient;

using AgentPlatform.WebApiGateway.Application.Interfaces;
using AgentPlatform.WebApiGateway.Domain.ValueObjects;

/// <summary>ADO.NET-backed <see cref="IApprovalTaskListReader"/>.</summary>
public sealed class EfApprovalTaskListReader : IApprovalTaskListReader
{
    private readonly string _connectionString;

    /// <summary>Creates the reader.</summary>
    /// <param name="connectionString">The same connection string this Gateway's own DbContext uses.</param>
    public EfApprovalTaskListReader(string connectionString)
    {
        _connectionString = connectionString;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ApprovalTaskListItem>> ListPendingAsync(TenantId tenantId)
    {
        const string sql = @"
            SELECT t.ApprovalTaskId, t.RunId, t.AssigneeRule, t.NodeId, t.Status, t.CreatedAt, t.SlaDeadline
            FROM hitl.ApprovalTasks t
            JOIN execution.RunHistory r ON r.RunId = t.RunId
            WHERE r.TenantId = @TenantId AND t.Status = 'Pending'
            ORDER BY t.SlaDeadline ASC;";

        await using var connection = new SqlConnection(_connectionString);
        await connection.OpenAsync().ConfigureAwait(false);

        await using var command = new SqlCommand(sql, connection);
        command.Parameters.AddWithValue("@TenantId", tenantId.Value);

        var items = new List<ApprovalTaskListItem>();
        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait(false);
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            items.Add(new ApprovalTaskListItem(
                reader.GetGuid(0).ToString(),
                reader.GetGuid(1).ToString(),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetDateTime(5),
                reader.GetDateTime(6)));
        }

        return items;
    }
}
