// File: SqlIntakeArtifactAccess.cs
// SQL side of the intake artifact read rule and grants (Q1; EI-C27). MayReadAsync: the message must be of the run's tenant AND the run's project, and either the run row
// names the message (IntakeMessageId) or a grant row links them. GrantAsync: inserts (idempotently) only when the message and the run share tenant and project;
// project-less runs never get a grant (an intake always has a project).

using System.Data;
using AgentPlatform.EmailIntake.Application;
using Microsoft.Data.SqlClient;

namespace AgentPlatform.EmailIntake.Infrastructure;

/// <summary>The SQL intake artifact read policy and grant store.</summary>
public sealed class SqlIntakeArtifactAccess : IIntakeArtifactReadPolicy, IMessageArtifactGrantStore, IQueueItemMessageLookup
{
    private readonly Func<string> _connectionString;

    /// <summary>Creates the store.</summary>
    /// <param name="connectionString">The platform connection string.</param>
    public SqlIntakeArtifactAccess(Func<string> connectionString) => _connectionString = connectionString;

    /// <inheritdoc/>
    public async Task<bool> MayReadAsync(Guid tenantId, Guid runId, Guid messageId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT 1
FROM execution.RunHistory r
JOIN registry.WorkflowVersions v ON v.WorkflowVersionId = r.WorkflowVersionId
JOIN registry.WorkflowDefinitions w ON w.WorkflowId = v.WorkflowId AND w.TenantId = r.TenantId
JOIN intake.Messages m ON m.MessageId = @M AND m.TenantId = r.TenantId AND m.ProjectId = w.ProjectId
WHERE r.RunId = @R AND r.TenantId = @T
  AND (r.IntakeMessageId = @M OR EXISTS (SELECT 1 FROM intake.MessageArtifactGrants g WHERE g.MessageId = @M AND g.RunId = @R AND g.TenantId = @T));";
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@R", SqlDbType.UniqueIdentifier, runId);
        command.Add("@M", SqlDbType.UniqueIdentifier, messageId);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }

    /// <inheritdoc/>
    /// <remarks>Steps: a parameterised query on intake.Messages by QueueItemId, tenant AND project (a NULL project makes "ProjectId = @P" unknown, so it never matches; an empty one is refused before the query); TOP 2 so a second claimant is detected.</remarks>
    public async Task<Guid?> FindMessageIdAsync(Guid tenantId, Guid? projectId, Guid queueItemId, CancellationToken cancellationToken)
    {
        if (projectId is null || projectId == Guid.Empty || tenantId == Guid.Empty || queueItemId == Guid.Empty)
        {
            return null;
        }

        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT TOP 2 MessageId FROM intake.Messages WHERE QueueItemId = @I AND TenantId = @T AND ProjectId = @P;";
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@P", SqlDbType.UniqueIdentifier, projectId.Value);
        command.Add("@I", SqlDbType.UniqueIdentifier, queueItemId);
        var found = new List<Guid>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            found.Add(reader.GetGuid(0));
        }

        return found.Count switch
        {
            0 => null,
            1 => found[0],
            _ => throw new InvalidOperationException("More than one intake message claims the queue item."),
        };
    }

    /// <inheritdoc/>
    public async Task<bool> GrantAsync(Guid tenantId, Guid messageId, Guid runId, CancellationToken cancellationToken)
    {
        await using var connection = await Sql.OpenAsync(_connectionString, cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
IF EXISTS (
    SELECT 1 FROM execution.RunHistory r
    JOIN registry.WorkflowVersions v ON v.WorkflowVersionId = r.WorkflowVersionId
    JOIN registry.WorkflowDefinitions w ON w.WorkflowId = v.WorkflowId AND w.TenantId = r.TenantId
    JOIN intake.Messages m ON m.MessageId = @M AND m.TenantId = r.TenantId AND m.ProjectId = w.ProjectId
    WHERE r.RunId = @R AND r.TenantId = @T)
BEGIN
    IF NOT EXISTS (SELECT 1 FROM intake.MessageArtifactGrants WHERE MessageId = @M AND RunId = @R)
        INSERT INTO intake.MessageArtifactGrants (TenantId, MessageId, RunId) VALUES (@T, @M, @R);
    SELECT 1;
END
ELSE
    SELECT 0;";
        command.Add("@T", SqlDbType.UniqueIdentifier, tenantId);
        command.Add("@R", SqlDbType.UniqueIdentifier, runId);
        command.Add("@M", SqlDbType.UniqueIdentifier, messageId);
        try
        {
            return Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), System.Globalization.CultureInfo.InvariantCulture) == 1;
        }
        catch (SqlException ex) when (Sql.IsDuplicateKey(ex))
        {
            return true;
        }
    }
}
