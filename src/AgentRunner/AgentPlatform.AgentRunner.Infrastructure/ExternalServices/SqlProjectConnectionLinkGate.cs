// File: SqlProjectConnectionLinkGate.cs
// The real IProjectConnectionLinkGate (build-project-connections D4, D9 SE-P13): read-only, parameterised SQL over connectors.ProjectConnectionLinks, ProjectConnectionLinkRevisions,
// ProjectConnectionLinkOperations, connectors.Connections and connectors.ConnectionRevisions. The link read is FRESH on every call (nothing is cached: a removed link, a withdrawn approval or a
// replaced login refuses the very next call); only the run's project, which cannot change once the run exists, comes from the cached IRunAttributionReader.
//   * the project is the run's (null outside a project): a null project matches ONLY the link whose ProjectId IS NULL, never "any link";
//   * no live link, or its ApprovedRevisionId revision is not Approved: NotLinked (a Pending first request is not a link);
//   * a Selected revision must list the pinned operation key (compared ordinally in code, the table's collation is not trusted): otherwise OperationNotAllowed, also when the tool pins no key;
//   * SE-P07: a link whose frozen pair equals the pair of a Superseded or Discarded revision of the same connection and differs from the Active pair, or a link with no login on a connection whose
//     Active revision has a credential pair, is LoginInvalid;
//   * build-project-connections-b L2 (owner revision 2026-11-27, defence in depth): for a RELATIONAL connection only (its Active revision has relational details), the newest Completed LinkLoginCheck job of this link whose stored
//     TestedTargetSha256 equals WriteRightsTarget.Hash(the approved revision's pair, the connection's Active server, port and database) decides: a can-write verdict (LoginWriteRights.Judge) is WritableLogin
//     (WRITABLE_LOGIN_NOT_ALLOWED). No evidence (including carried-over links), a read-only or unknown result, or evidence for another pair or destination keeps the call going exactly as before;
//   * any failure to read (run unknown for the tenant, SQL error) is NotLinked: fail closed, never Allowed. Nothing here logs a pair, a username or a vault path.
// The check runs inside a node-execution activity (DefinitionToolRuntime.RunAsync), never in orchestration code, so it is replay-safe and changes no orchestration step.

namespace AgentPlatform.AgentRunner.Infrastructure.ExternalServices;

using System.Data;

using AgentPlatform.AgentRunner.Application.Interfaces;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

/// <summary>Reads the run's project link to a connection from the platform database, fresh on every call.</summary>
public sealed class SqlProjectConnectionLinkGate : IProjectConnectionLinkGate
{
    private readonly string _connectionString;
    private readonly IRunAttributionReader _runs;
    private readonly ILogger<SqlProjectConnectionLinkGate> _logger;

    /// <summary>Creates the gate.</summary>
    /// <param name="connectionString">The platform database connection string.</param>
    /// <param name="runs">Reads the run's project (cached per run: it cannot change).</param>
    /// <param name="logger">Logs ids and exception types only.</param>
    public SqlProjectConnectionLinkGate(string connectionString, IRunAttributionReader runs, ILogger<SqlProjectConnectionLinkGate> logger)
    {
        _connectionString = connectionString;
        _runs = runs;
        _logger = logger;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Steps:
    /// 1. Read the run's project from the run (unknown run or a failure: NotLinked).
    /// 2. In one connection, read the connection's name and Active pair, then the live link of (tenant, connection, project) with its Approved revision and the replaced-pair flag.
    /// 3. No link: NotLinked. A login that is gone or replaced: LoginInvalid. A Selected link without the pinned key: OperationNotAllowed. Otherwise Allowed.
    /// </remarks>
    public async Task<ProjectLinkGateDecision> CheckAsync(Guid tenantId, Guid runId, Guid connectionId, string? operationKey, CancellationToken cancellationToken)
    {
        Guid? projectId;
        try
        {
            projectId = (await _runs.GetAsync(tenantId, runId, cancellationToken).ConfigureAwait(false)).ProjectId;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Project link gate for run {RunId}: the run's project could not be read ({FailureType}); refused.", runId, ex.GetType().Name);
            return new ProjectLinkGateDecision(ProjectLinkGateResult.NotLinked, null, null);
        }

        try
        {
            await using var connection = new SqlConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            string? connectionName = null;
            string? activeType = null;
            string? activeScope = null;
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = @"
SELECT c.Name, r.CredentialTargetType, r.CredentialScopeName
FROM connectors.Connections c
LEFT JOIN connectors.ConnectionRevisions r ON r.ConnectionId = c.ConnectionId AND r.RevisionId = c.ActiveRevisionId
WHERE c.TenantId = @TenantId AND c.ConnectionId = @ConnectionId;";
                command.Parameters.Add(new SqlParameter("@TenantId", SqlDbType.UniqueIdentifier) { Value = tenantId });
                command.Parameters.Add(new SqlParameter("@ConnectionId", SqlDbType.UniqueIdentifier) { Value = connectionId });
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    connectionName = reader.GetString(0);
                    activeType = reader.IsDBNull(1) ? null : reader.GetString(1);
                    activeScope = reader.IsDBNull(2) ? null : reader.GetString(2);
                }
            }

            Guid? linkId = null;
            Guid? revisionId = null;
            string? dataScope = null;
            string? linkType = null;
            string? linkScope = null;
            var replaced = false;
            var allowSend = false;
            await using (var command = connection.CreateCommand())
            {
                // A null project is a different WHERE, never a parameter compared with NULL: the NULL-project link is the only match for a run outside a project.
                command.CommandText = @"
SELECT lr.RevisionId, lr.DataScope, lr.CredentialTargetType, lr.CredentialScopeName,
       lr.AllowSend,
       CAST(CASE WHEN EXISTS (
           SELECT 1 FROM connectors.ConnectionRevisions o
           WHERE o.TenantId = l.TenantId AND o.ConnectionId = l.ConnectionId AND o.Status IN (N'Superseded', N'Discarded')
             AND o.CredentialTargetType COLLATE Latin1_General_CI_AS = lr.CredentialTargetType AND o.CredentialScopeName COLLATE Latin1_General_CI_AS = lr.CredentialScopeName) THEN 1 ELSE 0 END AS BIT), l.LinkId
FROM connectors.ProjectConnectionLinks l
JOIN connectors.ProjectConnectionLinkRevisions lr ON lr.TenantId = l.TenantId AND lr.LinkId = l.LinkId AND lr.RevisionId = l.ApprovedRevisionId AND lr.Status = N'Approved'
WHERE l.TenantId = @TenantId AND l.ConnectionId = @ConnectionId AND l.RemovedAt IS NULL AND " + (projectId is null ? "l.ProjectId IS NULL;" : "l.ProjectId = @ProjectId;");
                command.Parameters.Add(new SqlParameter("@TenantId", SqlDbType.UniqueIdentifier) { Value = tenantId });
                command.Parameters.Add(new SqlParameter("@ConnectionId", SqlDbType.UniqueIdentifier) { Value = connectionId });
                if (projectId is { } project)
                {
                    command.Parameters.Add(new SqlParameter("@ProjectId", SqlDbType.UniqueIdentifier) { Value = project });
                }

                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    revisionId = reader.GetGuid(0);
                    dataScope = reader.GetString(1);
                    linkType = reader.IsDBNull(2) ? null : reader.GetString(2);
                    linkScope = reader.IsDBNull(3) ? null : reader.GetString(3);
                    allowSend = reader.GetBoolean(4);
                    replaced = !reader.IsDBNull(5) && reader.GetBoolean(5);
                    linkId = reader.GetGuid(6);
                }
            }

            if (revisionId is null)
            {
                return new ProjectLinkGateDecision(ProjectLinkGateResult.NotLinked, connectionName, projectId);
            }

            var connectionHasLogin = activeType is not null && activeScope is not null;
            var linkHasLogin = linkType is not null && linkScope is not null;
            var isActivePair = connectionHasLogin && linkHasLogin
                && string.Equals(linkType, activeType, StringComparison.OrdinalIgnoreCase) && string.Equals(linkScope, activeScope, StringComparison.OrdinalIgnoreCase);
            if ((connectionHasLogin && !linkHasLogin) || (replaced && !isActivePair))
            {
                return new ProjectLinkGateDecision(ProjectLinkGateResult.LoginInvalid, connectionName, projectId);
            }

            // build-send-email-step: sending is its own permission of the link (the email.send operation), whatever the data scope; a Selected list never covers it.
            var isSend = string.Equals(operationKey, AgentPlatform.CredentialHosts.Domain.MailboxOperationKeys.Send, StringComparison.Ordinal);
            if (isSend && !allowSend)
            {
                return new ProjectLinkGateDecision(ProjectLinkGateResult.SendNotAllowed, connectionName, projectId);
            }

            if (!isSend && string.Equals(dataScope, "Selected", StringComparison.Ordinal))
            {
                var listed = false;
                if (!string.IsNullOrEmpty(operationKey))
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText = "SELECT OperationKey FROM connectors.ProjectConnectionLinkOperations WHERE TenantId = @TenantId AND RevisionId = @RevisionId;";
                    command.Parameters.Add(new SqlParameter("@TenantId", SqlDbType.UniqueIdentifier) { Value = tenantId });
                    command.Parameters.Add(new SqlParameter("@RevisionId", SqlDbType.UniqueIdentifier) { Value = revisionId.Value });
                    await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        if (string.Equals(reader.GetString(0), operationKey, StringComparison.Ordinal))
                        {
                            listed = true;
                            break;
                        }
                    }
                }

                if (!listed)
                {
                    return new ProjectLinkGateDecision(ProjectLinkGateResult.OperationNotAllowed, connectionName, projectId);
                }
            }

            // build-project-connections-b L2 (defence in depth, Relational connections only): the newest completed write-rights check of THIS link's login against the connection's Active destination
            // decides. No evidence keeps running exactly as before (carried-over links have none).
            if (linkHasLogin && linkId is { } checkedLinkId && await IsWritableLoginAsync(connection, tenantId, connectionId, checkedLinkId, linkType!, linkScope!, cancellationToken).ConfigureAwait(false))
            {
                return new ProjectLinkGateDecision(ProjectLinkGateResult.WritableLogin, connectionName, projectId);
            }

            return new ProjectLinkGateDecision(ProjectLinkGateResult.Allowed, connectionName, projectId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning("Project link gate for run {RunId}: the link could not be read ({FailureType}); refused.", runId, ex.GetType().Name);
            return new ProjectLinkGateDecision(ProjectLinkGateResult.NotLinked, null, projectId);
        }
    }

    /// <summary>Tells whether the newest matching write-rights check of a link's login says it can change data (Relational connections only).</summary>
    /// <param name="connection">The open platform database connection.</param>
    /// <param name="tenantId">The run's tenant.</param>
    /// <param name="connectionId">The connection.</param>
    /// <param name="linkId">The link.</param>
    /// <param name="linkType">The approved link revision's frozen target type.</param>
    /// <param name="linkScope">The approved link revision's frozen scope name.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>True only when a completed OK check of exactly (the approved pair, the connection's current Active destination) reported a can-write code. Anything else, including no Relational details and no evidence, is false.</returns>
    /// <remarks>
    /// Steps:
    /// 1. Read the Active revision's relational details (server, port, database). None means this is not a Relational connection: false, nothing else is read (HTTP and Browser are untouched).
    /// 2. Compute the expected hash with <see cref="AgentPlatform.RelationalEngine.Domain.WriteRightsTarget.Hash"/> over the approved revision's pair and that destination.
    /// 3. Read the newest Completed LinkLoginCheck job of ANY revision of this link whose stored hash equals the expected one (evidence for another pair or destination never matches).
    /// 4. Decide with the shared pure function <see cref="AgentPlatform.RelationalEngine.Domain.LoginWriteRights.Judge"/>; CanWrite is true, everything else false.
    /// </remarks>
    private static async Task<bool> IsWritableLoginAsync(SqlConnection connection, Guid tenantId, Guid connectionId, Guid linkId, string linkType, string linkScope, CancellationToken cancellationToken)
    {
        string? server = null;
        int port = 0;
        string? database = null;
        await using (var details = connection.CreateCommand())
        {
            details.CommandText = @"
SELECT d.ServerName, d.Port, d.DatabaseName
FROM connectors.Connections c
JOIN connectors.RelationalConnectionDetails d ON d.TenantId = c.TenantId AND d.ConnectionId = c.ConnectionId AND d.RevisionId = c.ActiveRevisionId
WHERE c.TenantId = @TenantId AND c.ConnectionId = @ConnectionId;";
            details.Parameters.Add(new SqlParameter("@TenantId", SqlDbType.UniqueIdentifier) { Value = tenantId });
            details.Parameters.Add(new SqlParameter("@ConnectionId", SqlDbType.UniqueIdentifier) { Value = connectionId });
            await using var reader = await details.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                server = reader.GetString(0);
                port = reader.GetInt32(1);
                database = reader.GetString(2);
            }
        }

        if (server is null || database is null)
        {
            return false;
        }

        var expected = AgentPlatform.RelationalEngine.Domain.WriteRightsTarget.Hash(linkType, linkScope, server, port, database);
        await using var command = connection.CreateCommand();
        command.CommandText = @"
SELECT TOP (1) j.[Status], j.OutcomeCode, j.WarningCodes, j.TestedTargetSha256
FROM connectors.RelationalIntrospectionJobs j
JOIN connectors.ProjectConnectionLinkRevisions r ON r.TenantId = j.TenantId AND r.RevisionId = j.LinkRevisionId
WHERE j.TenantId = @TenantId AND j.JobKind = N'LinkLoginCheck' AND j.[Status] = N'Completed' AND j.TestedTargetSha256 = @Hash AND r.LinkId = @LinkId
ORDER BY j.CompletedAt DESC, j.RequestedAt DESC;";
        command.Parameters.Add(new SqlParameter("@TenantId", SqlDbType.UniqueIdentifier) { Value = tenantId });
        command.Parameters.Add(new SqlParameter("@LinkId", SqlDbType.UniqueIdentifier) { Value = linkId });
        command.Parameters.Add(new SqlParameter("@Hash", SqlDbType.Char, 64) { Value = expected });
        await using var evidence = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await evidence.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        var verdict = AgentPlatform.RelationalEngine.Domain.LoginWriteRights.Judge(
            evidence.GetString(0), evidence.IsDBNull(1) ? null : evidence.GetString(1), evidence.IsDBNull(2) ? null : evidence.GetString(2), evidence.IsDBNull(3) ? null : evidence.GetString(3), expected);
        return verdict == AgentPlatform.RelationalEngine.Domain.LoginRightsVerdict.CanWrite;
    }
}
